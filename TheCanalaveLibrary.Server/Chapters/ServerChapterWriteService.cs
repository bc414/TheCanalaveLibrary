using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

public class ServerChapterWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IHtmlSanitizationService sanitizer,
    IWriteRateLimitService rateLimit,
    INotificationProducer notifications,
    ILogger<ServerChapterWriteService> logger)
    : ServerChapterReadService(readDbFactory, activeUser), IChapterWriteService
{
    public async Task<int> CreateChapterAsync(CreateChapterDto dto)
    {
        int userId = ActiveUser.RequireUserId();
        // Checked again under the lock below: here so that a refused form is not charged.
        List<string> errors = dto.CanSave(await RequireOwnStoryAsync(dto.StoryId, userId), isPrimary: true);
        if (errors.Count > 0) throw new ChapterValidationException(errors);

        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);
        return (await InsertChaptersAsync(dto.StoryId, userId, [dto])).Single();
    }

    public async Task<int> CreateImportedChaptersAsync(ImportChaptersDto dto)
    {
        int userId = ActiveUser.RequireUserId();
        await RequireOwnStoryAsync(dto.StoryId, userId);

        if (dto.Drafts.Count > ImportLimits.MaxChaptersPerImport)
            throw new ChapterValidationException(
                [$"An import creates at most {ImportLimits.MaxChaptersPerImport} chapters at once. Remove or merge some of them."]);

        List<CreateChapterDto> chapters = [];
        List<string> errors = [];
        for (int i = 0; i < dto.Drafts.Count; i++)
        {
            ImportedChapterDraft draft = dto.Drafts[i];
            if (draft.WordCount == 0) continue; // empty shells never become chapters

            // No rating: each inherits the story's.
            CreateChapterDto chapter = new() { StoryId = dto.StoryId, Title = draft.Title, ChapterText = draft.Html };
            errors.AddRange(chapter.CanSave().Select(error => $"Number {i + 1} on the list: {error}"));
            chapters.Add(chapter);
        }
        if (errors.Count > 0) throw new ChapterValidationException(errors);

        // Once for the whole import: charged by the chapter, one longer than the bucket could never be stored.
        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);
        return (await InsertChaptersAsync(dto.StoryId, userId, chapters)).Count;
    }

    /// <summary>The author gate of a chapter's creation (identity-and-authorization.md "Security vs affordance" —
    /// only the story's author may add chapters to it), which answers the story's rating.</summary>
    private async Task<Rating> RequireOwnStoryAsync(int storyId, int userId)
    {
        var story = await writeDb.Stories
            .Where(s => s.StoryId == storyId)
            .Select(s => new { s.AuthorId, s.Rating })
            .FirstOrDefaultAsync();
        if (story is null) throw new KeyNotFoundException($"Story {storyId} not found.");
        if (story.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");
        return story.Rating;
    }

    /// <summary>Checks the chapters and stores them as the story's last, in their order, all of them or none, and returns
    /// their ids.</summary>
    private async Task<List<int>> InsertChaptersAsync(int storyId, int userId, IReadOnlyList<CreateChapterDto> dtos)
    {
        // Sanitize all user HTML before persisting (layer2-services.md §"User HTML Is Sanitized
        // Once, On Save"). Word count is on the sanitized text (never raw editor output).
        var sanitized = dtos.Select(dto =>
        {
            string text = sanitizer.Sanitize(dto.ChapterText);
            return new
            {
                Text = text,
                WordCount = ChapterText.CountWords(text),
                Top = RichTextContent.NullIfBlank(sanitizer.Sanitize(dto.TopAuthorsNote)),
                Bottom = RichTextContent.NullIfBlank(sanitizer.Sanitize(dto.BottomAuthorsNote))
            };
        }).ToList();

        // One transaction for the number read, every insert and the primary pointers. The two saves
        // used to commit separately, so a failure between them left a chapter
        // whose PrimaryContentId stayed NULL for good. The throttle charge stays outside the delegate, so an
        // execution-strategy retry never charges twice.
        List<int> chapterIds = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await LockChapterNumbersAsync(writeDb, storyId);

            // Under the lock, since the story may be rated anew until then: a first version is its chapter's default.
            Rating storyRating = await RequireOwnStoryAsync(storyId, userId);
            List<string> errors = [.. dtos.SelectMany(dto => dto.CanSave(storyRating, isPrimary: true))];
            if (errors.Count > 0) throw new ChapterValidationException(errors);

            // Number on from the story's last chapter (from 1 if it has none yet).
            int lastChapterNumber = await writeDb.Chapters
                .Where(c => c.StoryId == storyId)
                .Select(c => (int?)c.ChapterNumber)
                .MaxAsync() ?? 0;

            // Build the connected graph inside the delegate, so a retry builds fresh entities.
            // Chapter.PrimaryContentId is a Restrict FK to ChapterContent and the two rows point at
            // each other, so:
            // 1. Insert the Chapter with PrimaryContentId = null (the column is nullable, which
            //    breaks the cycle), cascade-inserting the first ChapterContent (SortOrder = 0)
            //    through the ChapterContents navigation.
            // 2. With both keys generated, point PrimaryContentId at the version and save again.
            // Both saves sit in this transaction, so the null pointer is never committed.
            List<Chapter> chapters = dtos.Select((dto, i) => new Chapter
            {
                StoryId          = storyId,
                ChapterNumber    = lastChapterNumber + 1 + i,
                Title            = TitleOrDefault(dto.Title, lastChapterNumber + 1 + i),
                PrimaryContentId = null,  // set by the second save below
                IsPublished      = false, // author explicitly publishes via SetPublishedAsync
                VersionCount     = 1,
                ChapterContents  =
                [
                    new ChapterContent
                    {
                        AuthorId         = userId,
                        SortOrder        = 0,
                        ChapterText      = sanitized[i].Text,
                        TopAuthorsNote   = sanitized[i].Top,
                        BottomAuthorsNote = sanitized[i].Bottom,
                        WordCount        = sanitized[i].WordCount,
                        Rating           = dto.Rating,
                        VersionName      = VersionNameOrNone(dto.VersionName),
                        // Null: the chapter is created unpublished (above), so this version isn't publicly
                        // readable yet. SetPublishedAsync stamps it on the chapter's first publish (owner ruling).
                        PublishDate      = null
                    }
                ]
            }).ToList();

            // graph-tracked Add: each Chapter + ChapterContent inserted in one SaveChanges,
            // same as the Stories pattern (ServerStoryWriteService / WU12 lesson — no Attach()).
            writeDb.Chapters.AddRange(chapters);
            await writeDb.SaveChangesAsync();

            foreach (Chapter chapter in chapters)
                chapter.PrimaryContentId = chapter.ChapterContents.Single().ChapterContentId;
            await writeDb.SaveChangesAsync();

            return chapters.ConvertAll(c => c.ChapterId);
        });

        // Recompute Story.WordCount (published primary versions only — a new chapter is a draft, so
        // this is delta 0 until SetPublishedAsync). Post-commit, the owner-ruled posture.
        await RefreshStoryWordCountAsync(storyId);

        return chapterIds;
    }

    /// <summary>The title a chapter is stored with. A blank one is the default the form names (spec: nullable title).</summary>
    private static string TitleOrDefault(string? title, int chapterNumber) =>
        string.IsNullOrWhiteSpace(title) ? $"Chapter {chapterNumber}" : title;

    /// <summary>The name a version is stored with. A blank one is none: the pages then call it "Primary" or "Version N".</summary>
    private static string? VersionNameOrNone(string? name) => string.IsNullOrWhiteSpace(name) ? null : name;

    public async Task<long> AddAlternateVersionAsync(int chapterId, CreateChapterDto dto)
    {
        int userId = ActiveUser.RequireUserId();

        // Load story rating + author for the floor invariant (alternate versions are not primary —
        // no primary invariant) and the author gate.
        var storyInfo = await writeDb.Chapters
            .Where(c => c.ChapterId == chapterId)
            .Select(c => new { c.Story.AuthorId, c.Story.Rating })
            .FirstOrDefaultAsync();
        if (storyInfo is null) throw new KeyNotFoundException($"Chapter {chapterId} not found.");
        if (storyInfo.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");
        Rating? storyRating = storyInfo.Rating;

        List<string> errors = dto.CanSave(storyRating, isPrimary: false);
        if (errors.Count > 0) throw new ChapterValidationException(errors);

        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, userId);

        string sanitizedText    = sanitizer.Sanitize(dto.ChapterText);
        string? sanitizedTop    = RichTextContent.NullIfBlank(sanitizer.Sanitize(dto.TopAuthorsNote));
        string? sanitizedBottom = RichTextContent.NullIfBlank(sanitizer.Sanitize(dto.BottomAuthorsNote));
        int wordCount           = ChapterText.CountWords(sanitizedText);

        long altVersionId = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // The MAX + 1 read below races a concurrent add of the same chapter at Read Committed, so the
            // chapter row is locked first: the next add waits here, then reads the number after this one.
            await writeDb.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM chapters WHERE chapter_id = {chapterId} FOR NO KEY UPDATE");

            Chapter? chapter = await writeDb.Chapters
                .FirstOrDefaultAsync(c => c.ChapterId == chapterId);
            if (chapter is null) throw new KeyNotFoundException($"Chapter {chapterId} not found.");

            // Next SortOrder = max existing + 1 (unique (ChapterId, SortOrder) index).
            int nextSortOrder = await writeDb.ChapterContents
                .Where(cc => cc.ChapterId == chapterId)
                .Select(cc => (int?)cc.SortOrder)
                .MaxAsync() ?? -1;
            nextSortOrder++;

            ChapterContent altVersion = new()
            {
                ChapterId        = chapterId,
                AuthorId         = userId,
                SortOrder        = nextSortOrder,
                ChapterText      = sanitizedText,
                TopAuthorsNote   = sanitizedTop,
                BottomAuthorsNote = sanitizedBottom,
                WordCount        = wordCount,
                Rating           = dto.Rating,
                VersionName      = VersionNameOrNone(dto.VersionName),
                // Per-version provenance (owner ruling): an alternate of an already-published chapter is publicly
                // readable at once (ServerChapterReadService serves every version of a published
                // chapter), so it is stamped now; one on an unpublished chapter waits for its first
                // publish. Never touches Chapter.FirstPublishedDate — adding a version is an update.
                PublishDate      = chapter.IsPublished ? DateTime.UtcNow : null
            };

            writeDb.ChapterContents.Add(altVersion);
            await writeDb.SaveChangesAsync();
            return altVersion.ChapterContentId;
        });

        // VersionCount was the codebase's last tracked `++` — a read-modify-write that loses one of two
        // concurrent increments. Atomic and post-commit like every sibling counter (owner ruling;
        // layer2-services.md §"Counter mutation rule"). The tracked `chapter` keeps its stale value,
        // which nothing saves: EF writes only modified properties.
        await PostCommitCounter.MoveAsync(logger, nameof(Chapter.VersionCount), chapterId, () => writeDb.Chapters
            .Where(c => c.ChapterId == chapterId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.VersionCount, c => c.VersionCount + 1)));

        return altVersionId;
    }

    public async Task UpdateChapterContentAsync(UpdateChapterContentDto dto)
    {
        int storyId = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // The story is locked until the commit, before anything is read: a second save waits, then replaces all that
            // the first stored, the chapter's title among it. Its rating, the default version and a version's rating all
            // change under this lock, and a delete of the chapter takes it first too.
            await writeDb.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM stories WHERE story_id = (
                    SELECT c.story_id FROM chapter_contents cc JOIN chapters c ON c.chapter_id = cc.chapter_id
                    WHERE cc.chapter_content_id = {dto.ChapterContentId}) FOR NO KEY UPDATE
                """);
            ChapterContent? content = await writeDb.ChapterContents
                .Include(cc => cc.Chapter)
                    .ThenInclude(c => c.Story)
                .FirstOrDefaultAsync(cc => cc.ChapterContentId == dto.ChapterContentId);
            if (content is null)
                throw new KeyNotFoundException($"ChapterContent {dto.ChapterContentId} not found.");

            int userId = ActiveUser.RequireUserId();
            if (content.Chapter.Story.AuthorId != userId)
                throw new UnauthorizedAccessException("You must be the author of this story.");

            bool isPrimary = content.ChapterContentId == content.Chapter.PrimaryContentId;
            Rating storyRating = content.Chapter.Story.Rating;
            List<string> errors = dto.CanSave(storyRating, isPrimary);
            if (errors.Count > 0) throw new ChapterValidationException(errors);

            string sanitizedText    = sanitizer.Sanitize(dto.ChapterText);
            string? sanitizedTop    = RichTextContent.NullIfBlank(sanitizer.Sanitize(dto.TopAuthorsNote));
            string? sanitizedBottom = RichTextContent.NullIfBlank(sanitizer.Sanitize(dto.BottomAuthorsNote));

            content.ChapterText      = sanitizedText;
            content.TopAuthorsNote   = sanitizedTop;
            content.BottomAuthorsNote = sanitizedBottom;
            content.WordCount        = ChapterText.CountWords(sanitizedText);
            content.Rating           = dto.Rating;
            content.VersionName      = VersionNameOrNone(dto.VersionName);
            content.Chapter.Title    = TitleOrDefault(dto.Title, content.Chapter.ChapterNumber);

            await writeDb.SaveChangesAsync();
            return content.Chapter.StoryId;
        });

        // Recompute Story.WordCount (published primary versions — editing a draft moves nothing).
        await RefreshStoryWordCountAsync(storyId);
    }

    public async Task SetPrimaryVersionAsync(int chapterId, long chapterContentId)
    {
        int storyId = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // The story is locked as UpdateChapterContentAsync locks it, before the ratings below are read.
            await writeDb.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM stories WHERE story_id = (SELECT story_id FROM chapters WHERE chapter_id = {chapterId}) FOR NO KEY UPDATE");
            Chapter? chapter = await writeDb.Chapters
                .Include(c => c.Story)
                .FirstOrDefaultAsync(c => c.ChapterId == chapterId);
            if (chapter is null) throw new KeyNotFoundException($"Chapter {chapterId} not found.");

            int userId = ActiveUser.RequireUserId();
            if (chapter.Story.AuthorId != userId)
                throw new UnauthorizedAccessException("You must be the author of this story.");

            ChapterContent? targetContent = await writeDb.ChapterContents
                .FirstOrDefaultAsync(cc => cc.ChapterContentId == chapterContentId && cc.ChapterId == chapterId);
            if (targetContent is null)
                throw new KeyNotFoundException(
                    $"ChapterContent {chapterContentId} does not belong to chapter {chapterId}.");

            // A rating that the story's was raised past since goes back to inheriting it: no save takes one below the story's.
            Rating storyRating = chapter.Story.Rating;
            if (targetContent.Rating < storyRating) targetContent.Rating = null;

            // Primary invariant: effective rating of the new primary must equal story rating.
            Rating effectiveRating = targetContent.Rating ?? storyRating;
            if (effectiveRating != storyRating)
                throw new ChapterValidationException(
                    [$"To make this the default version, the story must be rated {effectiveRating} first, or change the version's rating to inherit/match the story's rating ({storyRating}) and save it."]);

            // Deliberately touches NO date (owner ruling): promoting a version is an update, never a
            // publish event. The chapter's publish anchor is Chapter.FirstPublishedDate, which the read
            // side now uses instead of the primary version's PublishDate — that swap is what closed the
            // "promote an alternate → chapter looks newly published" bump vector.
            chapter.PrimaryContentId = chapterContentId;
            await writeDb.SaveChangesAsync();
            return chapter.StoryId;
        });

        // Recompute Story.WordCount — the published primary versions' total may now differ.
        await RefreshStoryWordCountAsync(storyId);
    }

    public async Task SetPublishedAsync(int chapterId, bool isPublished)
    {
        int userId = ActiveUser.RequireUserId();

        (Chapter stored, bool isFirst) = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // Locked until the commit, before it is read, as AddAlternateVersionAsync locks it: of two publishes at
            // once the second finds the chapter published, and a version added meanwhile is stamped with the others. The
            // story comes before it, as in a version's save, which changes the version and then the chapter.
            await writeDb.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM stories WHERE story_id = (SELECT story_id FROM chapters WHERE chapter_id = {chapterId}) FOR NO KEY UPDATE;
                SELECT 1 FROM chapters WHERE chapter_id = {chapterId} FOR NO KEY UPDATE
                """);
            Chapter? chapter = await writeDb.Chapters
                .Include(c => c.Story)
                .FirstOrDefaultAsync(c => c.ChapterId == chapterId);
            if (chapter is null) throw new KeyNotFoundException($"Chapter {chapterId} not found.");

            if (chapter.Story.AuthorId != userId)
                throw new UnauthorizedAccessException("You must be the author of this story.");

            // The new-chapter fan-out fires on the chapter's FIRST publication only — exactly the call
            // that performs the FirstPublishedDate null→non-null stamp below (the anchor and the anti-bump
            // rider, owner rulings: first publication only, permanently, per artifact). Republish never qualifies.
            bool firstPublication = isPublished && !chapter.IsPublished && chapter.FirstPublishedDate is null;

            if (isPublished && !chapter.IsPublished)
            {
                // Chapter anchor (owner ruling): stamped on the FIRST publish only and never moved — unpublish and
                // republish both keep it (??=). Every version still unstamped becomes publicly readable
                // at this moment, so each gets its per-version provenance date too — tracked, so the
                // stamps commit in the same SaveChanges as the flag. Unpublish touches no date.
                DateTime now = DateTime.UtcNow;
                chapter.FirstPublishedDate ??= now;
                // A new chapter updates its story; a republished one is not new.
                if (firstPublication) chapter.Story.LastUpdatedDate = now;
                List<ChapterContent> unstamped = await writeDb.ChapterContents
                    .Where(cc => cc.ChapterId == chapterId && cc.PublishDate == null)
                    .ToListAsync();
                foreach (ChapterContent version in unstamped)
                    version.PublishDate = now;
            }

            chapter.IsPublished = isPublished;
            await writeDb.SaveChangesAsync();
            return (chapter, firstPublication);
        });

        // Story.WordCount counts published chapters only, so the publish and
        // unpublish transitions are where a chapter's words enter and leave it — and the author's
        // WordsWritten by the same delta. Idempotent: a no-change call refreshes to delta 0.
        // (Story.ChapterCount is not a stored column — projections compute it from
        // Chapters.Count(IsPublished) — so there is no chapter count to maintain.)
        await RefreshStoryWordCountAsync(stored.StoryId);

        // New-chapter fan-out (type 10), best-effort post-commit. Default, not an owner ruling:
        // only while the story itself is publicly published — the explicit status
        // predicate, NOT StoryVisibilityGuard, whose author clause would call a Draft "visible" to the
        // publishing author. A chapter first-published while its story is unpublished therefore never
        // notifies: its anchor is already stamped when the story later goes live.
        if (isFirst
            && StoryLifecycle.IsPublished(stored.Story.StoryStatusId)
            && !stored.Story.IsTakenDown)
        {
            try
            {
                await notifications.NotifyNewChapterAsync(stored.StoryId, chapterId, userId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "NewChapterOnFollowedStory notification failed for chapter {ChapterId} of story {StoryId}",
                    chapterId, stored.StoryId);
            }
        }
    }

    public async Task MoveChapterAsync(int chapterId, int fromNumber, int toChapterId, int toNumber)
    {
        int userId = ActiveUser.RequireUserId();
        if (fromNumber == toNumber) return;

        var gate = await writeDb.Chapters
            .Where(c => c.ChapterId == chapterId)
            .Select(c => new { c.StoryId, c.Story.AuthorId })
            .FirstOrDefaultAsync();
        if (gate is null) throw new KeyNotFoundException($"Chapter {chapterId} not found.");
        if (gate.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");

        int storyId = gate.StoryId; // stable: a chapter never changes story

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await LockChapterNumbersAsync(writeDb, storyId);

            int lo = Math.Min(fromNumber, toNumber);
            int hi = Math.Max(fromNumber, toNumber);
            List<Chapter> affected = await writeDb.Chapters
                .Where(c => c.StoryId == storyId && c.ChapterNumber >= lo && c.ChapterNumber <= hi)
                .ToListAsync();
            // Both chapters were picked from an order that no longer holds, so the author picks again. This
            // also bounds toNumber: a number outside the story is held by no chapter.
            bool Holds(int id, int number) => affected.Any(c => c.ChapterId == id && c.ChapterNumber == number);
            if (!Holds(chapterId, fromNumber) || !Holds(toChapterId, toNumber))
                throw new ChapterValidationException(
                    ["The chapters were renumbered after this list loaded, so nothing was moved. Move the chapter again from the updated list."]);

            // Compute final numbers, then land them via a negative pass. The unique
            // (story_id, chapter_number) index is checked per-row inside a single UPDATE too, so
            // a direct ±1 range shift can transiently collide; negating the affected range first
            // frees every positive slot, then each row lands on its final number conflict-free.
            Dictionary<int, int> finalByChapterId = affected.ToDictionary(
                c => c.ChapterId,
                c => c.ChapterNumber == fromNumber
                    ? toNumber
                    : toNumber < fromNumber ? c.ChapterNumber + 1 : c.ChapterNumber - 1);

            foreach (Chapter c in affected) c.ChapterNumber = -c.ChapterNumber;
            await writeDb.SaveChangesAsync();
            foreach (Chapter c in affected) c.ChapterNumber = finalByChapterId[c.ChapterId];
            await writeDb.SaveChangesAsync();

            await ShiftArcsForMoveAsync(storyId, fromNumber, toNumber);
        });
    }

    public async Task DeleteChapterAsync(int chapterId)
    {
        int userId = ActiveUser.RequireUserId();

        // The gate is a projection: the chapter entity is loaded inside the delegate, whose tracker
        // starts empty.
        var gate = await writeDb.Chapters
            .Where(c => c.ChapterId == chapterId)
            .Select(c => new { c.StoryId, c.Story.AuthorId })
            .FirstOrDefaultAsync();
        if (gate is null) throw new KeyNotFoundException($"Chapter {chapterId} not found.");
        if (gate.AuthorId != userId)
            throw new UnauthorizedAccessException("You must be the author of this story.");

        int storyId = gate.StoryId; // stable: a chapter never changes story

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await LockChapterNumbersAsync(writeDb, storyId);

            // The chapter's comments go first, through their base rows (owner ruling): no cascade
            // from chapters can reach base_comments, and chapter_comments.chapter_id is RESTRICT, so
            // the chapter delete below would fail while any comment remains. One set-based statement;
            // replies are ChapterComments of the same chapter, so the set is closed (TptDelete's doc).
            // It locks the chapter first, so it runs before the chapter is read.
            await TptDelete.ChapterCommentsAsync(writeDb, chapterId);

            // Gone since the gate → a concurrent delete won; answer as a sequential re-delete would.
            Chapter chapter = await writeDb.Chapters.FirstOrDefaultAsync(c => c.ChapterId == chapterId)
                ?? throw new KeyNotFoundException($"Chapter {chapterId} not found.");
            int deletedNumber = chapter.ChapterNumber; // read here: a reorder may land after the gate

            // Release the Restrict FK before the row delete (mirror of the two-step create),
            // then let the delete cascade to contents / read state.
            chapter.PrimaryContentId = null;
            await writeDb.SaveChangesAsync();
            writeDb.Chapters.Remove(chapter);
            await writeDb.SaveChangesAsync();

            // Shift later chapters down. Same negative-pass discipline as MoveChapterAsync —
            // a direct "-1 everything above D" UPDATE can transiently collide per-row.
            List<Chapter> later = await writeDb.Chapters
                .Where(c => c.StoryId == storyId && c.ChapterNumber > deletedNumber)
                .ToListAsync();
            if (later.Count > 0)
            {
                foreach (Chapter c in later) c.ChapterNumber = -c.ChapterNumber;
                await writeDb.SaveChangesAsync();
                foreach (Chapter c in later) c.ChapterNumber = -c.ChapterNumber - 1;
                await writeDb.SaveChangesAsync();
            }

            // Arc bounds shrink: Start moves when the deletion was before it, End when at/before.
            // An arc reduced to Start > End covered only the deleted chapter — auto-delete (WU45).
            List<StoryArc> arcs = await writeDb.StoryArcs
                .Where(a => a.StoryId == storyId)
                .ToListAsync();
            foreach (StoryArc arc in arcs)
            {
                if (deletedNumber < arc.StartChapterNumber) arc.StartChapterNumber--;
                if (deletedNumber <= arc.EndChapterNumber) arc.EndChapterNumber--;
                if (arc.StartChapterNumber > arc.EndChapterNumber)
                    writeDb.StoryArcs.Remove(arc);
            }
            await writeDb.SaveChangesAsync();
        });

        await RefreshStoryWordCountAsync(storyId);
    }

    /// <summary>
    /// First in every transaction that reads the story's chapter numbers and then writes some, an arc's
    /// range (<see cref="ServerStoryArcWriteService"/>) included. At Read
    /// Committed the transaction alone does not keep another create, move or delete from changing them in
    /// between: the later writes would undo its renumbering, or meet the unique (story_id, chapter_number)
    /// index as a 500. Locking the story row makes the next one wait here until this one commits, then
    /// read the numbers it left. The index stays the guarantee.
    /// </summary>
    internal static Task LockChapterNumbersAsync(ApplicationDbContext writeDb, int storyId) =>
        writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM stories WHERE story_id = {storyId} FOR NO KEY UPDATE");

    /// <summary>
    /// Applies a P→Q move to the story's arcs. An arc that holds both places keeps its range: the same
    /// chapters fill it in another order. Every other arc takes the remove-at-P + insert-at-Q composition
    /// (WU45 settled rule — Start/End each move independently by whether the change point falls
    /// at/before them). Either way no two arcs come to overlap or change order.
    /// An arc emptied by the removal step (its only chapter was moved away) is auto-deleted.
    /// </summary>
    private async Task ShiftArcsForMoveAsync(int storyId, int fromNumber, int toNumber)
    {
        List<StoryArc> arcs = await writeDb.StoryArcs
            .Where(a => a.StoryId == storyId)
            .ToListAsync();

        foreach (StoryArc arc in arcs)
        {
            int s = arc.StartChapterNumber;
            int e = arc.EndChapterNumber;

            // Taken out and put back, a chapter that lands on its own arc's first or last place would count as outside it.
            if (s <= Math.Min(fromNumber, toNumber) && Math.Max(fromNumber, toNumber) <= e) continue;

            // Remove at fromNumber…
            if (fromNumber < s) s--;
            if (fromNumber <= e) e--;
            if (s > e) { writeDb.StoryArcs.Remove(arc); continue; } // single-chapter arc vacated

            // …then insert at toNumber (same composition verified in the WU45 deliberation:
            // moving a chapter INTO an arc's span grows it; moving one out shrinks it; arcs
            // wholly before/after the affected range are untouched).
            if (toNumber <= s) s++;
            if (toNumber <= e) e++;

            arc.StartChapterNumber = s;
            arc.EndChapterNumber   = e;
        }
        await writeDb.SaveChangesAsync();
    }

    // Recomputes Story.WordCount as the sum of the primary ChapterContent's WordCount over the
    // story's PUBLISHED chapters (WU-CounterSymmetry — drafts contribute 0).
    // Called after any operation that may change that total: publish/unpublish, and a create, edit,
    // primary switch or delete (each a delta 0 for a draft). An absolute recompute, not a ±delta, so
    // it has no lost update to lose (layer2-services.md §"Counter mutation rule"). Also moves the
    // author's WordsWritten by the delta (layer2-services.md §"UserStats Updates"). The same
    // expression is ContentCounterRecalculator's stories.word_count spec. Set-based, so a failure leaves no
    // tracked change for the save of the notification that follows to run into.
    private Task RefreshStoryWordCountAsync(int storyId) =>
        PostCommitCounter.MoveAsync(logger, nameof(Story.WordCount), storyId, async () =>
        {
            // Chapters with null PrimaryContentId (brief create window) contribute 0.
            int totalWords = await writeDb.Chapters
                .Where(c => c.StoryId == storyId && c.IsPublished && c.PrimaryContentId != null)
                .SumAsync(c => c.PrimaryContent!.WordCount);

            var story = await writeDb.Stories
                .Where(s => s.StoryId == storyId)
                .Select(s => new { s.AuthorId, s.WordCount })
                .FirstOrDefaultAsync();
            if (story is null || story.WordCount == totalWords) return;

            // No row: the story was deleted since the read above, and its count with it.
            if (await writeDb.Stories
                    .Where(s => s.StoryId == storyId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.WordCount, totalWords)) == 0) return;

            // Update the author's WordsWritten counter by the word-count delta, as a move of its own, so that
            // its failure is not logged as the story's.
            int wordDelta = totalWords - story.WordCount;
            if (story.AuthorId is int authorId)
                await PostCommitCounter.MoveAsync(logger, nameof(UserStat.WordsWritten), authorId, () => writeDb.UserStats
                    .Where(us => us.UserId == authorId)
                    .ExecuteUpdateAsync(s => s.SetProperty(us => us.WordsWritten, us => us.WordsWritten + wordDelta)));
        });
}
