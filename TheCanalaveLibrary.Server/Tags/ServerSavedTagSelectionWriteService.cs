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
            Entries = BuildEntries(input)
        };

        writeDb.SavedTagSelections.Add(selection);
        await writeDb.SaveChangesAsync();

        return selection.SavedTagSelectionId;
    }

    public async Task UpdateAsync(int id, SavedTagSelectionInput input)
    {
        int userId = ActiveUser.RequireUserId();

        SavedTagSelection selection = await writeDb.SavedTagSelections
            .Include(s => s.Entries)
            .FirstOrDefaultAsync(s => s.SavedTagSelectionId == id && s.UserId == userId)
            ?? throw NotFound(id);

        bool nicknameExists = await NicknameExistsAsync(userId, input.Nickname, excludeId: id);
        List<string> errors = input.CanSave(nicknameExists);
        if (errors.Count > 0) throw new SavedTagSelectionValidationException(errors);

        selection.Nickname = input.Nickname.Trim();
        selection.Description = NormalizeDescription(input.Description);
        selection.IsPublic = input.IsPublic;

        // Replace entries wholesale, not a merge — see ISavedTagSelectionWriteService.UpdateAsync doc.
        writeDb.SavedTagSelectionEntries.RemoveRange(selection.Entries);
        selection.Entries = BuildEntries(input);

        await writeDb.SaveChangesAsync();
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

        // The by-id detail read's gate, so a missing, private or hidden-profile source refuses alike.
        SavedTagSelectionDetailDto? source = await GetSelectionDetailAsync(sourceId);
        if (source is null)
            throw new SavedTagSelectionValidationException(
                ["The saved selection you're copying no longer exists."]);

        HashSet<string> existingNicknames = (await writeDb.SavedTagSelections
                .Where(s => s.UserId == userId)
                .Select(s => s.Nickname)
                .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string nickname = existingNicknames.Contains(source.Nickname)
            ? CopyNames.Disambiguate(source.Nickname, existingNicknames, SavedTagSelectionValidations.MaxNicknameLength)
            : source.Nickname;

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

    private async Task<bool> NicknameExistsAsync(int userId, string nickname, int? excludeId)
    {
        string trimmed = nickname.Trim();
        return await writeDb.SavedTagSelections.AnyAsync(s =>
            s.UserId == userId &&
            (excludeId == null || s.SavedTagSelectionId != excludeId) &&
            s.Nickname.ToLower() == trimmed.ToLower());
    }

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    /// <summary>
    /// Builds the entry set from an input DTO. Defensive dedup: a tag can only appear once per
    /// selection (unique <c>(SavedTagSelectionId, TagId)</c> index) — <c>TagFilter</c>'s cross-dedup
    /// already guarantees included/excluded never overlap, but included wins here if a caller ever
    /// violates that.
    /// </summary>
    private static List<SavedTagSelectionEntry> BuildEntries(SavedTagSelectionInput input)
    {
        HashSet<int> includedIds = [.. input.IncludedTagIds];

        List<SavedTagSelectionEntry> entries =
        [
            .. includedIds.Select(tagId => new SavedTagSelectionEntry { TagId = tagId, IsExcluded = false }),
            .. input.ExcludedTagIds.Distinct().Where(id => !includedIds.Contains(id))
                .Select(tagId => new SavedTagSelectionEntry { TagId = tagId, IsExcluded = true })
        ];

        return entries;
    }
}
