using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Story Arcs (WU45). Author-gated CRUD with the
/// WU45 range rules enforced here (deliberately business logic, not DB constraints): Start ≥ 1,
/// Start ≤ End, no overlap with any other arc of the same story, unique title per story. An arc
/// range MAY extend past the story's current last chapter (authors plan future volumes); the
/// reader-facing segmenter simply skips arcs that cover no visible chapter. A save whose numbers were
/// picked from a chapter list that no longer holds is refused. Mirrors
/// <see cref="ServerSeriesWriteService"/>'s gate/validation shape.
/// </summary>
public class ServerStoryArcWriteService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    IWriteRateLimitService rateLimit)
    : ServerStoryArcReadService(readDbFactory, activeUser), IStoryArcWriteService
{
    public async Task<int> CreateArcAsync(CreateStoryArcDto dto)
    {
        int userId = ActiveUser.RequireUserId();

        // Write-context lookups see ground truth (no named query filters on ApplicationDbContext).
        Story? story = await writeDb.Stories.FirstOrDefaultAsync(s => s.StoryId == dto.StoryId);
        if (story is null) throw new KeyNotFoundException($"Story {dto.StoryId} not found.");
        if (story.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");

        bool charged = false; // once, though the write may start over
        return await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await ServerChapterWriteService.LockChapterNumbersAsync(writeDb, dto.StoryId);
            // Deleted after its check, so the lock found no row to hold: the same answer as a missing one.
            if (!await writeDb.Stories.AnyAsync(s => s.StoryId == dto.StoryId))
                throw new KeyNotFoundException($"Story {dto.StoryId} not found.");

            string title = PlainText.Clean(dto.Title)?.Trim() ?? string.Empty;
            List<string> errors = await ValidateAsync(
                dto.StoryId, excludeArcId: null, title, dto.StartChapterNumber, dto.EndChapterNumber, dto.ChapterIds);
            if (errors.Count > 0) throw new StoryArcValidationException(errors);

            if (!charged) rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);
            charged = true;

            StoryArc arc = new()
            {
                StoryId            = dto.StoryId,
                Title              = title,
                StartChapterNumber = dto.StartChapterNumber,
                EndChapterNumber   = dto.EndChapterNumber
            };
            writeDb.StoryArcs.Add(arc);
            await writeDb.SaveChangesAsync();
            return arc.StoryArcId;
        });
    }

    public async Task UpdateArcAsync(UpdateStoryArcDto dto)
    {
        int userId = ActiveUser.RequireUserId();

        // A projection: the arc is loaded inside the delegate, whose tracker starts empty.
        var gate = await writeDb.StoryArcs
            .Where(a => a.StoryArcId == dto.StoryArcId)
            .Select(a => new { a.StoryId, a.Story.AuthorId })
            .FirstOrDefaultAsync();
        if (gate is null) throw new KeyNotFoundException($"Story arc {dto.StoryArcId} not found.");
        if (gate.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await ServerChapterWriteService.LockChapterNumbersAsync(writeDb, gate.StoryId);
            // Gone since the gate: a chapter move or delete that emptied it removes it.
            StoryArc arc = await writeDb.StoryArcs.FirstOrDefaultAsync(a => a.StoryArcId == dto.StoryArcId)
                ?? throw new KeyNotFoundException($"Story arc {dto.StoryArcId} not found.");

            string title = PlainText.Clean(dto.Title)?.Trim() ?? string.Empty;
            List<string> errors = await ValidateAsync(
                arc.StoryId, excludeArcId: arc.StoryArcId, title, dto.StartChapterNumber, dto.EndChapterNumber, dto.ChapterIds);
            if (errors.Count > 0) throw new StoryArcValidationException(errors);

            arc.Title              = title;
            arc.StartChapterNumber = dto.StartChapterNumber;
            arc.EndChapterNumber   = dto.EndChapterNumber;
            await writeDb.SaveChangesAsync();
        });
    }

    public async Task DeleteArcAsync(int storyArcId)
    {
        int userId = ActiveUser.RequireUserId();

        StoryArc? arc = await writeDb.StoryArcs
            .Include(a => a.Story)
            .FirstOrDefaultAsync(a => a.StoryArcId == storyArcId);
        if (arc is null) throw new KeyNotFoundException($"Story arc {storyArcId} not found.");
        if (arc.Story.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");

        // The covered chapters simply become arc-less (gap) chapters — nothing else to touch.
        writeDb.StoryArcs.Remove(arc);
        await writeDb.SaveChangesAsync();
    }

    // ── Validation core (WU45 range rules) ────────────────────────────────────────

    private async Task<List<string>> ValidateAsync(
        int storyId, int? excludeArcId, string title, int start, int end, IReadOnlyList<int> listedChapterIds)
    {
        // First: on other numbers the range names other chapters, and so does every rule below. Chapters
        // added after the listed ones renumber nothing.
        List<int> current = await writeDb.Chapters
            .Where(c => c.StoryId == storyId)
            .OrderBy(c => c.ChapterNumber)
            .Select(c => c.ChapterId)
            .ToListAsync();
        if (!current.Take(listedChapterIds.Count).SequenceEqual(listedChapterIds))
            return ["The chapters were renumbered after this list loaded, so the arc was not saved. Set it again from the updated list."];

        List<string> errors = [];

        if (PlainTextContent.IsBlank(title)) errors.Add("Arc title is required.");
        if (title.Length > 255) errors.Add("Arc title must be 255 characters or fewer.");
        if (start < 1) errors.Add("Start chapter must be 1 or greater.");
        if (end < start) errors.Add("End chapter must not be before the start chapter.");

        if (errors.Count > 0) return errors; // range checks below assume a sane range

        // Friendly pre-checks for the two rules the service owns (title uniqueness is also backed
        // by the unique (story_id, title) index as a race backstop).
        List<StoryArc> siblings = await writeDb.StoryArcs
            .Where(a => a.StoryId == storyId
                     && (excludeArcId == null || a.StoryArcId != excludeArcId))
            .ToListAsync();

        if (siblings.Any(a => a.Title.ToLowerInvariant() == title.ToLowerInvariant()))
            errors.Add($"This story already has an arc named \"{title}\".");

        StoryArc? overlap = siblings.FirstOrDefault(a =>
            start <= a.EndChapterNumber && end >= a.StartChapterNumber);
        if (overlap is not null)
            errors.Add($"Chapters {start}–{end} overlap the arc \"{overlap.Title}\" " +
                       $"(chapters {overlap.StartChapterNumber}–{overlap.EndChapterNumber}). " +
                       "Arcs cannot overlap.");

        return errors;
    }

}
