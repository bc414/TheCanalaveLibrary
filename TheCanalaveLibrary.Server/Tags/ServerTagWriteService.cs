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

        Tag tag = await NewTagAsync(writeDb, dto);
        writeDb.Tags.Add(tag);
        await writeDb.SaveChangesAsync();
        // Broad invalidation — ANY tag write, not just ParentTagId changes. Tag writes are rare
        // moderator actions, so the narrow trigger's only reward is a subtle way to be wrong.
        // After commit, never before: pre-commit
        // invalidation lets a concurrent reader re-cache the old rows.
        tagHierarchyCache.Invalidate();

        string? warning = await BuildSpriteWarningAsync(dto.SpriteIdentifier?.Trim());
        return new TagSaveResult(tag.TagId, warning);
    }

    public async Task<string?> UpdateTagAsync(UpdateTagDto dto)
    {
        activeUser.RequireModerator();

        var tag = await writeDb.Tags.FindAsync(dto.TagId)
            ?? throw new KeyNotFoundException($"Tag {dto.TagId} not found.");

        bool nameExists = await writeDb.Tags
            .AnyAsync(t => t.TagId != dto.TagId
                           && t.TagName.ToLower() == dto.TagName.ToLower()
                           && t.TagTypeId == dto.TagTypeId);

        Tag? parentTag = dto.ParentTagId is null
            ? null
            : await writeDb.Tags.FindAsync(dto.ParentTagId.Value);

        TagValidations.ValidateUpdate(dto, nameExists, parentTag);

        tag.TagName = dto.TagName.Trim();
        tag.TagTypeId = dto.TagTypeId;
        tag.Description = dto.Description?.Trim();
        tag.SpriteIdentifier = dto.SpriteIdentifier?.Trim();
        tag.IsFanon = dto.IsFanon;
        // Mod judgment, any type (WU-TagFanon) — no type coercion.
        tag.AllowCustomName = dto.AllowCustomName;
        tag.ParentTagId = dto.ParentTagId;

        await writeDb.SaveChangesAsync();
        tagHierarchyCache.Invalidate();

        return await BuildSpriteWarningAsync(dto.SpriteIdentifier?.Trim());
    }

    public async Task DeleteTagAsync(int tagId)
    {
        activeUser.RequireModerator();

        var tag = await writeDb.Tags.FindAsync(tagId)
            ?? throw new KeyNotFoundException($"Tag {tagId} not found.");

        // Block deletion if the tag is referenced anywhere — prevents Restrict FK violations.
        // StoryCharacters included (WU-TagFanon fix): a Character tag used only as an OC base
        // previously passed this pre-check and hit the Restrict FK as a raw DbUpdateException.
        int storyTagCount = await writeDb.StoryTags.CountAsync(st => st.TagId == tagId);
        int storyCharacterCount = await writeDb.StoryCharacters.CountAsync(sc => sc.CharacterTagId == tagId);
        int selectionEntryCount = await writeDb.SavedTagSelectionEntries.CountAsync(e => e.TagId == tagId);
        int childCount = await writeDb.Tags.CountAsync(t => t.ParentTagId == tagId);

        int totalReferences = storyTagCount + storyCharacterCount + selectionEntryCount + childCount;
        if (totalReferences > 0)
        {
            List<string> parts = [];
            if (storyTagCount > 0) parts.Add($"{storyTagCount} {(storyTagCount == 1 ? "story" : "stories")}");
            if (storyCharacterCount > 0) parts.Add($"{storyCharacterCount} story character{(storyCharacterCount == 1 ? "" : "s")}");
            if (selectionEntryCount > 0) parts.Add($"{selectionEntryCount} saved selection{(selectionEntryCount == 1 ? "" : "s")}");
            if (childCount > 0) parts.Add($"{childCount} child tag{(childCount == 1 ? "" : "s")}");
            throw new TagValidationException(
                $"Cannot delete \"{tag.TagName}\" — it is referenced by {string.Join(", ", parts)}.");
        }

        writeDb.Tags.Remove(tag);
        await writeDb.SaveChangesAsync();
        tagHierarchyCache.Invalidate();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>The checked tag a create stores, not yet added, so that a caller can store what names it in the same
    /// save. That caller drops the <see cref="ServerTagHierarchyCache"/> after the save, as every tag write does.</summary>
    internal static async Task<Tag> NewTagAsync(ApplicationDbContext writeDb, CreateTagDto dto)
    {
        bool nameExists = await writeDb.Tags
            .AnyAsync(t => t.TagName.ToLower() == dto.TagName.ToLower() && t.TagTypeId == dto.TagTypeId);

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
