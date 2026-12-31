using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Custom Lists (WU-CustomLists). Inherits the
/// read path via primary-constructor chaining, mirroring
/// <see cref="ServerSavedTagSelectionWriteService"/>. Every mutation requires an authenticated
/// user; mutations of an existing list additionally require ownership. Adds are silent by design —
/// no author notification (see <see cref="ICustomListWriteService"/>). The write context is
/// unfiltered (sees ground truth), so story lookups here load regardless of the caller's rating
/// settings; where viewer-visibility matters — a story's add, clone's source gate and entry copying —
/// the check deliberately goes through the filtered READ context instead.
/// </summary>
public class ServerCustomListWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    IWriteRateLimitService rateLimit)
    : ServerCustomListReadService(readDbFactory, activeUser), ICustomListWriteService
{
    public async Task<int> CreateListAsync(string listName, bool isPublic)
    {
        int userId = ActiveUser.RequireUserId();

        bool charged = false; // once, though the write may start over
        return await WriteTransaction.RunAsync(writeDb, async () =>
        {
            bool nameExists = await ListNameExistsAsync(userId, listName, excludeListId: null);
            int listCount = await writeDb.CustomLists.CountAsync(l => l.UserId == userId);
            List<string> errors = CustomListValidations.ValidateListName(listName, nameExists, listCount);
            if (errors.Count > 0) throw new CustomListValidationException(errors);

            if (!charged) rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);
            charged = true;

            CustomList list = new()
            {
                UserId = userId,
                ListName = listName.Trim(),
                IsPublic = isPublic,
                DateCreated = DateTime.UtcNow
            };

            writeDb.CustomLists.Add(list);
            await writeDb.SaveChangesAsync();

            return list.CustomListId;
        });
    }

    public Task RenameListAsync(int listId, string newListName) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();
        CustomList list = await RequireOwnedListAsync(listId, userId);

        bool nameExists = await ListNameExistsAsync(userId, newListName, excludeListId: listId);
        List<string> errors = CustomListValidations.ValidateListName(newListName, nameExists);
        if (errors.Count > 0) throw new CustomListValidationException(errors);

        list.ListName = newListName.Trim();
        await writeDb.SaveChangesAsync();
    });

    public async Task SetListVisibilityAsync(int listId, bool isPublic)
    {
        int userId = ActiveUser.RequireUserId();
        CustomList list = await RequireOwnedListAsync(listId, userId);

        list.IsPublic = isPublic;
        await writeDb.SaveChangesAsync();
    }

    public async Task DeleteListAsync(int listId)
    {
        int userId = ActiveUser.RequireUserId();
        CustomList list = await RequireOwnedListAsync(listId, userId);

        // Entries cascade (CustomListConfiguration).
        writeDb.CustomLists.Remove(list);
        await writeDb.SaveChangesAsync();
    }

    public async Task AddStoryAsync(int listId, int storyId)
    {
        int userId = ActiveUser.RequireUserId();
        await RequireOwnedListAsync(listId, userId);

        // CORRECTION (WU-ParentVisibility): this used to justify skipping any check with "a user adds
        // from a story page they could open" — an assumption the code never verified, on a route that
        // is reachable directly. The not-found-vs-success distinction was an oracle over the whole
        // Stories keyspace including drafts, and a public list could then enumerate hidden story ids
        // to every other viewer.
        //
        // Kind (g), CONFIDENTIALITY axis only. The rating half of that old comment is genuinely
        // settled and stays: AddStoryAsync_MRatedStory_MatureOffOwner_StillAdds asserts an owner with
        // mature content off may still list an M-rated story. Draft/PendingApproval/Rejected and
        // taken-down stories were never part of that decision.
        bool storyExists = await writeDb.Stories.AnyAsync(s => s.StoryId == storyId);
        if (!storyExists) throw new KeyNotFoundException($"Story {storyId} not found.");

        await using (ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync())
        {
            if (!await StoryVisibilityGuard.IsStoryPublishedAsync(readDb, ActiveUser, storyId))
                throw new KeyNotFoundException($"Story {storyId} not found.");
        }

        // Idempotent on the composite PK (ListId, StoryId), in the statement: a concurrent double add's
        // loser lands 0 rows instead of a 500.
        try
        {
            await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO custom_list_entries (list_id, story_id, date_added) VALUES ({listId}, {storyId}, {DateTime.UtcNow})
                ON CONFLICT (list_id, story_id) DO NOTHING
                """));
        }
        // The story or the list was deleted after its check: the same answer as a missing one.
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_custom_list_entries_stories_story_id"))
        {
            throw new KeyNotFoundException($"Story {storyId} not found.");
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_custom_list_entries_custom_lists_list_id"))
        {
            throw new KeyNotFoundException($"Custom list {listId} not found.");
        }
    }

    public async Task RemoveStoryAsync(int listId, int storyId)
    {
        int userId = ActiveUser.RequireUserId();
        await RequireOwnedListAsync(listId, userId);

        // Idempotent and set-based: a concurrent double removal's loser deletes 0 rows instead of a 500.
        await writeDb.CustomListEntries
            .Where(e => e.ListId == listId && e.StoryId == storyId)
            .ExecuteDeleteAsync();
    }

    public async Task<int> CloneListAsync(int sourceListId)
    {
        int userId = ActiveUser.RequireUserId();

        // The by-id detail read's gate, so a missing, private or hidden-profile source refuses alike.
        CustomListDetailDto? source = await GetListDetailAsync(sourceListId);
        if (source is null)
            throw new CustomListValidationException(["The list you're cloning no longer exists."]);

        int listCount = await writeDb.CustomLists.CountAsync(l => l.UserId == userId);
        if (listCount >= CustomListValidations.MaxListsPerUser)
            throw new CustomListValidationException(
                [$"You can have at most {CustomListValidations.MaxListsPerUser} lists."]);

        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId); // a clone is a list create (owner ruling)

        DateTime now = DateTime.UtcNow;

        // Clone copies only cloner-VISIBLE entries (settled 2026-07-13): the filtered READ context
        // applies the rating/takedown filters for this viewer, so hidden stories never enter their
        // account. Deliberately not writeDb (which sees ground truth).
        Dictionary<int, DateTime> stamps;
        await using (ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync())
        {
            var visible = await (
                from e in readDb.CustomListEntries
                join s in readDb.Stories on e.StoryId equals s.StoryId
                where e.ListId == sourceListId
                orderby e.DateAdded
                select new { e.StoryId, e.DateAdded }).ToListAsync();

            // Entry stamps are the clone time, not the source's, with a microsecond, the column's smallest step, from
            // one date of the source to the next: both date sorts then show its order, where its dates are alike too.
            stamps = visible.GroupBy(e => e.DateAdded)
                .SelectMany((sameDate, i) => sameDate.Select(e => (e.StoryId, now.AddMicroseconds(i))))
                .ToDictionary();
        }
        int[] visibleStoryIds = [.. stamps.Keys];

        return await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // Each candidate is looked for in the database, as any other name is: .NET puts some letters in lower case otherwise.
            HashSet<string> taken = [];
            string cloneName = source.ListName;
            while (await ListNameExistsAsync(userId, cloneName, excludeListId: null))
            {
                taken.Add(cloneName);
                cloneName = CopyNames.Disambiguate(source.ListName, taken, CustomListValidations.MaxListNameLength);
            }

            // Only the stories still there, locked until the commit as the entries' own FK check locks them:
            // one deleted since the read above is left out instead of failing the whole clone.
            List<int> storyIds = await writeDb.Database.SqlQuery<int>($"""
                SELECT story_id AS "Value" FROM stories WHERE story_id = ANY({visibleStoryIds}) ORDER BY story_id FOR KEY SHARE
                """).ToListAsync();

            CustomList clone = new()
            {
                UserId = userId,
                ListName = cloneName,
                IsPublic = false, // sharing is not transitive — see ICustomListWriteService docs.
                DateCreated = now,
                CustomListEntries = [.. storyIds.Select(id => new CustomListEntry
                {
                    StoryId = id,
                    DateAdded = stamps[id]
                })]
            };

            writeDb.CustomLists.Add(clone);
            await writeDb.SaveChangesAsync();

            return clone.CustomListId;
        });
    }

    // ── Private helpers ───────────────────────────────────────────────────────────


    /// <summary>Loads the caller's list by id, or throws <see cref="KeyNotFoundException"/> when it
    /// doesn't exist or isn't the caller's: another user's list answers as a missing one, so a
    /// private list's existence is unobservable.</summary>
    private async Task<CustomList> RequireOwnedListAsync(int listId, int userId) =>
        await writeDb.CustomLists.FirstOrDefaultAsync(l => l.CustomListId == listId && l.UserId == userId)
        ?? throw new KeyNotFoundException($"Custom list {listId} not found.");

    /// <summary>Compares as the unique index does: the name as it is stored, both put in lower case by the database.</summary>
    private async Task<bool> ListNameExistsAsync(int userId, string listName, int? excludeListId)
    {
        string trimmed = PlainText.Clean(listName)?.Trim() ?? string.Empty;
        return await writeDb.CustomLists.AnyAsync(l =>
            l.UserId == userId &&
            (excludeListId == null || l.CustomListId != excludeListId) &&
            l.ListName.ToLower() == EF.Parameter(trimmed).ToLower());
    }
}
