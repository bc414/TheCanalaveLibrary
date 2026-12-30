using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Series (WU41). Inherits the read path via
/// primary-constructor chaining, mirroring <see cref="ServerGroupWriteService"/>. A series holds only
/// the owner's own stories — every membership mutation checks
/// <c>Story.AuthorId == Series.AuthorId == ActiveUser.UserId</c> (WU41 settled decision, owner ruling).
/// </summary>
public class ServerSeriesWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    IWriteRateLimitService rateLimit)
    : ServerSeriesReadService(readDbFactory, activeUser), ISeriesWriteService
{
    // ── Series CRUD ───────────────────────────────────────────────────────────────

    public async Task<int> CreateSeriesAsync(CreateSeriesDto dto)
    {
        int creatorId = ActiveUser.RequireUserId();

        bool charged = false; // once, though the write may start over
        return await WriteTransaction.RunAsync(writeDb, async () =>
        {
            dto.Name = PlainText.Clean(dto.Name); // looked for below as it is stored
            List<string> errors = dto.CanSave();

            string trimmedName = dto.Name.Trim();
            if (await NameExistsAsync(creatorId, trimmedName, exceptSeriesId: null))
                errors.Add($"You already have a series named \"{trimmedName}\".");

            if (errors.Count > 0) throw new SeriesValidationException(errors);

            if (!charged) rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, creatorId);
            charged = true;

            Series series = new()
            {
                AuthorId    = creatorId,
                Name        = trimmedName,
                Description = dto.Description,
                DateCreated = DateTime.UtcNow
            };

            writeDb.Series.Add(series);
            await writeDb.SaveChangesAsync();

            return series.SeriesId;
        });
    }

    public Task UpdateSeriesAsync(UpdateSeriesDto dto) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();

        // Locked until the commit, before it is read: a second save waits, then replaces all that the first stored.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM series WHERE series_id = {dto.SeriesId} FOR NO KEY UPDATE");
        Series? series = await writeDb.Series.FirstOrDefaultAsync(s => s.SeriesId == dto.SeriesId);
        if (series is null) throw new KeyNotFoundException($"Series {dto.SeriesId} not found.");
        RequireOwner(series, userId);

        dto.Name = PlainText.Clean(dto.Name); // looked for below as it is stored
        List<string> errors = dto.CanSave();

        string trimmedName = dto.Name.Trim();
        if (await NameExistsAsync(userId, trimmedName, exceptSeriesId: dto.SeriesId))
            errors.Add($"You already have a series named \"{trimmedName}\".");

        if (errors.Count > 0) throw new SeriesValidationException(errors);

        series.Name        = trimmedName;
        series.Description = dto.Description;

        await writeDb.SaveChangesAsync();
    });

    public async Task DeleteSeriesAsync(int seriesId)
    {
        int userId = ActiveUser.RequireUserId();

        Series? series = await writeDb.Series.FirstOrDefaultAsync(s => s.SeriesId == seriesId);
        if (series is null) throw new KeyNotFoundException($"Series {seriesId} not found.");
        RequireOwner(series, userId);

        // SeriesEntry rows cascade from Series (StoryConfigurations.SeriesConfiguration); member
        // stories themselves are untouched — only the grouping is removed.
        writeDb.Series.Remove(series);
        await writeDb.SaveChangesAsync();
    }

    // ── Membership ────────────────────────────────────────────────────────────────

    public async Task AddStoryAsync(int seriesId, int storyId)
    {
        int userId = ActiveUser.RequireUserId();

        Series? series = await writeDb.Series.FirstOrDefaultAsync(s => s.SeriesId == seriesId);
        if (series is null) throw new KeyNotFoundException($"Series {seriesId} not found.");
        RequireOwner(series, userId);

        Story? story = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == storyId);
        if (story is null) throw new KeyNotFoundException($"Story {storyId} not found.");

        // A series holds only the owner's own stories (WU41 settled decision).
        if (story.AuthorId != userId)
            throw new UnauthorizedAccessException("You can only add your own stories to a series.");

        // Next OrderIndex = max existing + 1 (append to the end).
        int nextIndex = await writeDb.SeriesEntries
            .Where(se => se.SeriesId == seriesId)
            .Select(se => (int?)se.OrderIndex)
            .MaxAsync() ?? -1;
        nextIndex++;

        // Idempotent on the composite PK, in the statement: re-adding a member, or the loser of a
        // concurrent double add, lands 0 rows instead of a 500.
        try
        {
            await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO series_entries (series_id, story_id, order_index) VALUES ({seriesId}, {storyId}, {nextIndex})
                ON CONFLICT (series_id, story_id) DO NOTHING
                """));
        }
        // The story or the series was deleted after its check: the same answer as a missing one.
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_series_entries_stories_story_id"))
        {
            throw new KeyNotFoundException($"Story {storyId} not found.");
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_series_entries_series_series_id"))
        {
            throw new KeyNotFoundException($"Series {seriesId} not found.");
        }
    }

    public async Task RemoveStoryAsync(int seriesId, int storyId)
    {
        int userId = ActiveUser.RequireUserId();

        Series? series = await writeDb.Series.FirstOrDefaultAsync(s => s.SeriesId == seriesId);
        if (series is null) throw new KeyNotFoundException($"Series {seriesId} not found.");
        RequireOwner(series, userId);

        // Idempotent — no-op if not a member. Set-based, so a concurrent double removal's loser deletes
        // 0 rows instead of a 500.
        await writeDb.SeriesEntries
            .Where(se => se.SeriesId == seriesId && se.StoryId == storyId)
            .ExecuteDeleteAsync();
    }

    // The load runs in the transaction too: the renumbering names every member it read, so one that left the series
    // meanwhile starts it over.
    public Task SwapStoriesAsync(int seriesId, int upperStoryId, int lowerStoryId) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();

        // The series is locked before its stories are read: a second move waits, then goes by the order the first left.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM series WHERE series_id = {seriesId} FOR NO KEY UPDATE");
        Series? series = await writeDb.Series.FirstOrDefaultAsync(s => s.SeriesId == seriesId);
        if (series is null) throw new KeyNotFoundException($"Series {seriesId} not found.");
        RequireOwner(series, userId);

        // In the order GetSeriesByIdAsync lists them.
        var members = await writeDb.SeriesEntries
            .Where(se => se.SeriesId == seriesId)
            .OrderBy(se => se.OrderIndex).ThenBy(se => se.StoryId)
            .Select(se => new { Entry = se, se.Story.IsTakenDown })
            .ToListAsync();
        int upper = members.FindIndex(m => m.Entry.StoryId == upperStoryId);
        int lower = members.FindIndex(m => m.Entry.StoryId == lowerStoryId);
        // The pair was picked from an order that no longer holds, so the owner picks again. The owner's
        // list hides a taken-down story, so one between the two does not part them.
        if (upper < 0 || lower <= upper || members[(upper + 1)..lower].Exists(m => !m.IsTakenDown))
            throw new SeriesValidationException(
                ["The stories were reordered after this list loaded, so nothing was moved. Move the story again from the updated list."]);

        // Renumbered whole, so two entries that hold one value (two adds at once) change places too.
        (members[upper], members[lower]) = (members[lower], members[upper]);
        for (int i = 0; i < members.Count; i++)
            members[i].Entry.OrderIndex = i;

        await writeDb.SaveChangesAsync();
    });

    // ── Private helpers ───────────────────────────────────────────────────────────

    /// <summary>Compares as the unique index does: both names put in lower case by the database.</summary>
    private Task<bool> NameExistsAsync(int authorId, string name, int? exceptSeriesId) =>
        writeDb.Series.AnyAsync(s => s.SeriesId != exceptSeriesId && s.AuthorId == authorId
            && s.Name.ToLower() == EF.Parameter(name).ToLower());

    private static void RequireOwner(Series series, int userId)
    {
        if (series.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the owner of this series.");
    }
}
