using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

public class ServerTagWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    ISpriteAssetProbe spriteProbe,
    ServerTagHierarchyCache tagHierarchyCache)
    : ServerTagReadService(readDbFactory), ITagWriteService
{
    public async Task<TagSaveResult> CreateTagAsync(CreateTagDto dto)
    {
        activeUser.RequireModerator();
        // Before the write, so a probe that fails refuses a tag that is not stored.
        string? warning = await BuildSpriteWarningAsync(dto.SpriteIdentifier?.Trim());

        Tag tag = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            Tag created = await NewTagAsync(writeDb, dto);
            writeDb.Tags.Add(created);
            await writeDb.SaveChangesAsync();
            return created;
        });
        // Broad invalidation — ANY tag write, not just ParentTagId changes. Tag writes are rare
        // moderator actions, so the narrow trigger's only reward is a subtle way to be wrong.
        // After commit, never before: pre-commit
        // invalidation lets a concurrent reader re-cache the old rows.
        tagHierarchyCache.Invalidate();

        return new TagSaveResult(tag.TagId, warning);
    }

    public async Task<string?> UpdateTagAsync(UpdateTagDto dto)
    {
        activeUser.RequireModerator();
        // Stored set-based below, which the context's cleaning does not see.
        dto = dto with
        {
            TagName = PlainText.Stored(dto.TagName, "Tag name"),
            Description = PlainText.Stored(dto.Description, "Description"),
            SpriteIdentifier = PlainText.Stored(dto.SpriteIdentifier, "Sprite identifier"),
        };
        string? warning = await BuildSpriteWarningAsync(dto.SpriteIdentifier?.Trim()); // before the write, as in CreateTagAsync

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // Locked until the commit, before anything is read: a link, a child tag or a story being stored takes a lock
            // on the tag before it reads it, so it is either found below or checked against what the tag has become. The
            // parent only as NewTagAsync locks it: a stronger lock would deadlock with a link or a story that names both tags.
            await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM tags WHERE tag_id = {dto.TagId} FOR UPDATE");
            await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM tags WHERE tag_id = {dto.ParentTagId} FOR KEY SHARE");

            var tag = await writeDb.Tags.Where(t => t.TagId == dto.TagId)
                    .Select(t => new { t.TagName, t.TagTypeId }).SingleOrDefaultAsync()
                ?? throw new KeyNotFoundException($"Tag {dto.TagId} not found.");

            bool nameExists = await NameExistsAsync(writeDb, dto.TagName, dto.TagTypeId, exceptTagId: dto.TagId);

            Tag? parentTag = dto.ParentTagId is null
                ? null
                : await writeDb.Tags.FindAsync(dto.ParentTagId.Value);

            TagValidations.ValidateUpdate(dto, nameExists, parentTag);

            bool hasChildren = await writeDb.Tags.AnyAsync(t => t.ParentTagId == dto.TagId);
            if (hasChildren && dto.ParentTagId is not null)
                throw new TagValidationException(
                    $"\"{tag.TagName}\" has child tags, so it cannot have a parent. Tag hierarchy is limited to one level deep.");
            if (dto.TagTypeId != tag.TagTypeId && await TypeHeldByAsync(dto, hasChildren) is string holder)
                throw new TagValidationException($"Cannot change the type of \"{tag.TagName}\": {holder}.");

            // Set-based, since EF holds the type, half of a key, read-only once saved.
            await writeDb.Tags.Where(t => t.TagId == dto.TagId).ExecuteUpdateAsync(set => set
                .SetProperty(t => t.TagName, dto.TagName.Trim())
                .SetProperty(t => t.TagTypeId, dto.TagTypeId)
                .SetProperty(t => t.Description, dto.Description?.Trim())
                .SetProperty(t => t.SpriteIdentifier, dto.SpriteIdentifier?.Trim())
                .SetProperty(t => t.IsFanon, dto.IsFanon)
                // Mod judgment, any type (WU-TagFanon) — no type coercion.
                .SetProperty(t => t.AllowCustomName, dto.AllowCustomName)
                .SetProperty(t => t.ParentTagId, dto.ParentTagId));
        });
        tagHierarchyCache.Invalidate();

        return warning;
    }

    public async Task DeleteTagAsync(int tagId)
    {
        activeUser.RequireModerator();

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // Locked until the commit, before anything is read: a row being stored that names the tag is either counted
            // below or finds the tag gone.
            await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM tags WHERE tag_id = {tagId} FOR UPDATE");

            var tag = await writeDb.Tags.FindAsync(tagId)
                ?? throw new KeyNotFoundException($"Tag {tagId} not found.");

            // Block deletion if the tag is referenced anywhere — prevents Restrict FK violations.
            // StoryCharacters included (WU-TagFanon fix): a Character tag used only as an OC base
            // previously passed this pre-check and hit the Restrict FK as a raw DbUpdateException.
            int storyTagCount = await writeDb.StoryTags.CountAsync(st => st.TagId == tagId);
            int storyCharacterCount = await writeDb.StoryCharacters.CountAsync(sc => sc.CharacterTagId == tagId);
            int selectionEntryCount = await writeDb.SavedTagSelectionEntries.CountAsync(e => e.TagId == tagId);
            int childCount = await writeDb.Tags.CountAsync(t => t.ParentTagId == tagId);
            int linkCount = await writeDb.FanonLinks.CountAsync(l => l.BaseTagId == tagId || l.TargetTagId == tagId);

            int totalReferences = storyTagCount + storyCharacterCount + selectionEntryCount + childCount + linkCount;
            if (totalReferences > 0)
            {
                List<string> parts = [];
                if (storyTagCount > 0) parts.Add($"{storyTagCount} {(storyTagCount == 1 ? "story" : "stories")}");
                if (storyCharacterCount > 0) parts.Add($"{storyCharacterCount} story character{(storyCharacterCount == 1 ? "" : "s")}");
                if (selectionEntryCount > 0) parts.Add($"{selectionEntryCount} saved selection{(selectionEntryCount == 1 ? "" : "s")}");
                if (childCount > 0) parts.Add($"{childCount} child tag{(childCount == 1 ? "" : "s")}");
                if (linkCount > 0) parts.Add($"{linkCount} linked custom name{(linkCount == 1 ? "" : "s")}");
                throw new TagValidationException(
                    $"Cannot delete \"{tag.TagName}\" — it is referenced by {string.Join(", ", parts)}.");
            }

            writeDb.Tags.Remove(tag);
            await writeDb.SaveChangesAsync();
        });
        tagHierarchyCache.Invalidate();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>The rows that rest on the type a tag has and so keep it from the type <paramref name="dto"/> gives it, or
    /// null. A story's characters are stored apart from its other tags, whose types may change among themselves.</summary>
    private async Task<string?> TypeHeldByAsync(UpdateTagDto dto, bool hasChildren) =>
        hasChildren ? "it has child tags, which are of its type"
        : await writeDb.FanonLinks.AnyAsync(l => l.BaseTagId == dto.TagId || l.TargetTagId == dto.TagId)
            ? "a linked custom name joins it to another tag of its type"
        : await writeDb.StoryCharacters.AnyAsync(sc => sc.CharacterTagId == dto.TagId)
            ? "stories have it as a character"
        : dto.TagTypeId == TagTypeEnum.Character && await writeDb.StoryTags.AnyAsync(st => st.TagId == dto.TagId)
            ? "stories have it as a tag that is not a character"
        : null;

    /// <summary>The checked tag a create stores, not yet added, so that a caller can store what names it in the same
    /// save. That caller runs it in its <see cref="WriteTransaction"/>, which holds the parent's lock, and drops the
    /// <see cref="ServerTagHierarchyCache"/> after the save, as every tag write does.</summary>
    internal static async Task<Tag> NewTagAsync(ApplicationDbContext writeDb, CreateTagDto dto)
    {
        // Locked until the commit as the tag's own FK check locks it, before it is read: the parent is not deleted,
        // given a parent or another type in between.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM tags WHERE tag_id = {dto.ParentTagId} FOR KEY SHARE");

        bool nameExists = await NameExistsAsync(writeDb, dto.TagName, dto.TagTypeId, exceptTagId: null);

        Tag? parentTag = dto.ParentTagId is null
            ? null
            : await writeDb.Tags.FindAsync(dto.ParentTagId.Value);

        TagValidations.ValidateCreate(dto, nameExists, parentTag);

        return new Tag
        {
            TagName = dto.TagName.Trim(),
            TagTypeId = dto.TagTypeId,
            Description = dto.Description?.Trim(),
            SpriteIdentifier = dto.SpriteIdentifier?.Trim(),
            IsFanon = dto.IsFanon,
            // Mod judgment, any type (WU-TagFanon) — no type coercion.
            AllowCustomName = dto.AllowCustomName,
            ParentTagId = dto.ParentTagId
        };
    }

    /// <summary>Compares as the unique index does: the name as it is stored, both put in lower case by the database.</summary>
    private static Task<bool> NameExistsAsync(ApplicationDbContext writeDb, string name, TagTypeEnum type, int? exceptTagId)
    {
        string stored = PlainText.Clean(name)?.Trim() ?? string.Empty;
        return writeDb.Tags.AnyAsync(t => t.TagId != exceptTagId && t.TagTypeId == type
            && t.TagName.ToLower() == EF.Parameter(stored).ToLower());
    }

    /// <summary>
    /// Probes for the sprite asset and returns an advisory warning string if it doesn't exist.
    /// Returns <c>null</c> when <paramref name="spriteIdentifier"/> is null/empty (no sprite
    /// set) or when the asset exists. Non-blocking — callers surface the warning but still
    /// treat the save as successful.
    /// </summary>
    private async Task<string?> BuildSpriteWarningAsync(string? spriteIdentifier)
    {
        if (string.IsNullOrWhiteSpace(spriteIdentifier)) return null;

        // Probe against the default theme slug ("pokemon"). All fandom-agnostic assets must
        // exist in the default theme; fandom-specific themes are out-of-band provisioned.
        bool exists = await spriteProbe.ExistsAsync("pokemon", spriteIdentifier);
        return exists
            ? null
            : $"No sprite asset found for \"{spriteIdentifier}\" in theme \"pokemon\" — " +
              $"the sprite URL will show unknown.png until the asset is provisioned.";
    }
}
