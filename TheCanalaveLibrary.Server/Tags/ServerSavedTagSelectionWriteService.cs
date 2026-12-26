using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Saved Tag Selections (WU43). Inherits the read
/// path via primary-constructor chaining, mirroring <see cref="ServerSeriesWriteService"/>. Every
/// mutation requires an authenticated user; update/delete additionally require ownership. No per-user
/// cap (deliberate).
/// </summary>
public class ServerSavedTagSelectionWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser)
    : ServerSavedTagSelectionReadService(readDbFactory, activeUser), ISavedTagSelectionWriteService
{
    public async Task<int> CreateAsync(SavedTagSelectionInput input)
    {
        int userId = ActiveUser.RequireUserId();

        return await WriteTransaction.RunAsync(writeDb, async () =>
        {
            bool nicknameExists = await NicknameExistsAsync(userId, input.Nickname, excludeId: null);
            List<string> errors = input.CanSave(nicknameExists);
            if (errors.Count > 0) throw new SavedTagSelectionValidationException(errors);

            SavedTagSelection selection = new()
            {
                UserId = userId,
                Nickname = input.Nickname.Trim(),
                Description = NormalizeDescription(input.Description),
                IsPublic = input.IsPublic,
                DateCreated = DateTime.UtcNow,
                Entries = await BuildEntriesAsync(input)
            };

            writeDb.SavedTagSelections.Add(selection);
            await writeDb.SaveChangesAsync();

            return selection.SavedTagSelectionId;
        });
    }

    public async Task UpdateAsync(int id, SavedTagSelectionUpdate update)
    {
        int userId = ActiveUser.RequireUserId();

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // Two changes of one selection at once: the later waits here, then builds on what the first stored.
            // Unlocked, two overwrites delete the same entries, and the later fails on finding them gone.
            await writeDb.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM saved_tag_selections WHERE saved_tag_selection_id = {id} FOR NO KEY UPDATE");

            SavedTagSelection selection = await writeDb.SavedTagSelections
                .Include(s => s.Entries.OrderBy(e => e.SavedTagSelectionEntryId))
                .FirstOrDefaultAsync(s => s.SavedTagSelectionId == id && s.UserId == userId)
                ?? throw NotFound(id);

            // The selection as this change leaves it, for the same check a create passes.
            SavedTagSelectionInput changed = new(
                update.Nickname ?? selection.Nickname,
                update.Description ?? selection.Description,
                update.IsPublic ?? selection.IsPublic,
                update.IncludedTagIds ?? [.. selection.Entries.Where(e => !e.IsExcluded).Select(e => e.TagId)],
                update.ExcludedTagIds ?? [.. selection.Entries.Where(e => e.IsExcluded).Select(e => e.TagId)]);

            bool nicknameExists = await NicknameExistsAsync(userId, changed.Nickname, excludeId: id);
            List<string> errors = changed.CanSave(nicknameExists);
            if (errors.Count > 0) throw new SavedTagSelectionValidationException(errors);

            selection.Nickname = changed.Nickname.Trim();
            selection.Description = NormalizeDescription(changed.Description);
            selection.IsPublic = changed.IsPublic;

            if (update.IncludedTagIds is not null || update.ExcludedTagIds is not null)
            {
                writeDb.SavedTagSelectionEntries.RemoveRange(selection.Entries);
                selection.Entries = await BuildEntriesAsync(changed);
            }

            await writeDb.SaveChangesAsync();
        });
    }

    public async Task DeleteAsync(int id)
    {
        int userId = ActiveUser.RequireUserId();

        SavedTagSelection selection = await writeDb.SavedTagSelections
            .FirstOrDefaultAsync(s => s.SavedTagSelectionId == id && s.UserId == userId)
            ?? throw NotFound(id);

        // Entries cascade (SavedTagSelectionConfiguration).
        writeDb.SavedTagSelections.Remove(selection);
        await writeDb.SaveChangesAsync();
    }

    public async Task<int> CopyPublicSelectionAsync(int sourceId)
    {
        int userId = ActiveUser.RequireUserId();
        return await WriteTransaction.RunAsync(writeDb, () => StoreCopyAsync(sourceId, userId));
    }

    /// <summary><see cref="CopyPublicSelectionAsync"/>'s work, inside its transaction.</summary>
    private async Task<int> StoreCopyAsync(int sourceId, int userId)
    {
        // Locked until the commit, before it is read: a source deleted meanwhile answers as a missing one, and a tag
        // taken out of it, which can then be deleted, is not copied.
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM saved_tag_selections WHERE saved_tag_selection_id = {sourceId} FOR SHARE");

        // The by-id detail read's gate, so a missing, private or hidden-profile source refuses alike.
        SavedTagSelectionDetailDto? source = await GetSelectionDetailAsync(sourceId);
        if (source is null)
            throw new SavedTagSelectionValidationException(
                ["The saved selection you're copying no longer exists."]);

        // Each candidate is looked for in the database, as any other nickname is: .NET puts some letters in lower case otherwise.
        HashSet<string> taken = [];
        string nickname = source.Nickname;
        while (await NicknameExistsAsync(userId, nickname, excludeId: null))
        {
            taken.Add(nickname);
            nickname = CopyNames.Disambiguate(source.Nickname, taken, SavedTagSelectionValidations.MaxNicknameLength);
        }

        SavedTagSelection copy = new()
        {
            UserId = userId,
            Nickname = nickname,
            Description = source.Description,
            IsPublic = false, // sharing is not transitive — see ISavedTagSelectionWriteService docs.
            DateCreated = DateTime.UtcNow,
            Entries =
            [
                .. source.IncludedTags.Select(t => new SavedTagSelectionEntry { TagId = t.TagId, IsExcluded = false }),
                .. source.ExcludedTags.Select(t => new SavedTagSelectionEntry { TagId = t.TagId, IsExcluded = true })
            ]
        };

        writeDb.SavedTagSelections.Add(copy);
        await writeDb.SaveChangesAsync();

        return copy.SavedTagSelectionId;
    }

    // ── Private helpers ───────────────────────────────────────────────────────────


    // Another user's selection answers as a missing one, so a private one's existence is unobservable.
    private static KeyNotFoundException NotFound(int id) => new($"Saved tag selection {id} not found.");

    /// <summary>Compares as the unique index does: the nickname as it is stored, both put in lower case by the database.</summary>
    private async Task<bool> NicknameExistsAsync(int userId, string nickname, int? excludeId)
    {
        string trimmed = PlainText.Clean(nickname).Trim();
        return await writeDb.SavedTagSelections.AnyAsync(s =>
            s.UserId == userId &&
            (excludeId == null || s.SavedTagSelectionId != excludeId) &&
            s.Nickname.ToLower() == EF.Parameter(trimmed).ToLower());
    }

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    /// <summary>
    /// Builds the entry set from an input DTO. Defensive dedup: a tag can only appear once per
    /// selection (unique <c>(SavedTagSelectionId, TagId)</c> index) — <c>TagFilter</c>'s cross-dedup
    /// already guarantees included/excluded never overlap, but included wins here if a caller ever
    /// violates that. Refuses a tag that does not exist, and runs in its caller's <see cref="WriteTransaction"/>, which
    /// holds the others' locks.
    /// </summary>
    private async Task<List<SavedTagSelectionEntry>> BuildEntriesAsync(SavedTagSelectionInput input)
    {
        HashSet<int> includedIds = [.. input.IncludedTagIds];

        // Locked until the commit as the entries' own FK check locks them: none is deleted before they are stored.
        int[] tagIds = [.. input.IncludedTagIds, .. input.ExcludedTagIds];
        List<int> present = await writeDb.Database.SqlQuery<int>($"""
            SELECT tag_id AS "Value" FROM tags WHERE tag_id = ANY({tagIds}) ORDER BY tag_id FOR KEY SHARE
            """).ToListAsync();
        List<int> missing = tagIds.Except(present).Order().ToList();
        if (missing.Count > 0)
            throw new SavedTagSelectionValidationException([$"Tag(s) {string.Join(", ", missing)} don't exist."]);

        List<SavedTagSelectionEntry> entries =
        [
            .. includedIds.Select(tagId => new SavedTagSelectionEntry { TagId = tagId, IsExcluded = false }),
            .. input.ExcludedTagIds.Distinct().Where(id => !includedIds.Contains(id))
                .Select(tagId => new SavedTagSelectionEntry { TagId = tagId, IsExcluded = true })
        ];

        return entries;
    }
}
