using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

public class ServerStoryWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IImageStorageService imageStorage,
    IWriteRateLimitService rateLimit,
    IHtmlSanitizationService sanitizer,
    ILogger<ServerStoryWriteService> logger,
    ITagHierarchyReadService tagHierarchy,
    SpotlightPlacementRelease spotlightRelease)
    : ServerStoryReadService(readDbFactory, activeUser, tagHierarchy), IStoryWriteService
{
    public async Task<int> CreateStoryAsync(CreateStoryDTO newStoryDTO)
    {
        // AuthorId is always server-stamped; CreateStoryDTO intentionally has no AuthorId property.
        int authorId = ActiveUser.RequireUserId();

        CleanTyped(newStoryDTO, newStoryDTO.ExternalLinks);
        List<string> validationErrors = newStoryDTO.CanSave();
        validationErrors.AddRange(StoryValidations.CheckOriginalDates(newStoryDTO.OriginalPublishedDate, newStoryDTO.OriginalLastUpdatedDate));
        if (validationErrors.Any())
            throw new StoryValidationException(validationErrors);

        bool charged = false; // once, though the write may start over
        int storyId = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            await ValidateStructuredTagGatesAsync(newStoryDTO, writeDb);
            await ValidateExternalLinksAsync(newStoryDTO.ExternalLinks, writeDb);
            if (!charged) rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, authorId);
            charged = true;

            return await StoreNewStoryAsync(newStoryDTO, authorId);
        });

        // Increment StoriesWritten counter for the author (layer2-services.md §"UserStats Updates").
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.StoriesWritten), authorId, () => writeDb.UserStats
            .Where(us => us.UserId == authorId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.StoriesWritten, us => us.StoriesWritten + 1)));

        return storyId;
    }

    /// <summary>The checked story a create stores. Its caller runs it in its <see cref="WriteTransaction"/>, which holds
    /// the tags' locks.</summary>
    private async Task<int> StoreNewStoryAsync(CreateStoryDTO newStoryDTO, int authorId)
    {
        Story newStoryDB = newStoryDTO.ToStory();
        newStoryDB.AuthorId = authorId;
        // A new story is always Draft, server-stamped like AuthorId (WU-StoryLifecycle, owner ruling) — status
        // is not on the DTO; lifecycle moves go through TransitionStatusAsync.
        newStoryDB.StoryStatusId = StoryStatusEnum.Draft;
        // Sanitize all user HTML before persisting, once, on save (layer2-services.md §"User HTML
        // Is Sanitized Once, On Save" — same rule ServerSeriesWriteService already follows for
        // Series.Description).
        newStoryDB.StoryDetail.LongDescription = newStoryDTO.LongDescription is not null
            ? sanitizer.Sanitize(newStoryDTO.LongDescription)
            : null;
        // Server-stamped like AuthorId — the mapper deliberately covers only IEditableStoryProperties,
        // so without this the entity default (DateTime.MinValue → Postgres "-infinity") reached the
        // DB (browser pass 2026-07-01). PublishedDate is deliberately NOT stamped here: a new story is
        // a Draft, and NULL means "never published on this site" (owner ruling). It is stamped
        // only on the first move into the published set (TransitionStatusAsync / moderator approve).
        newStoryDB.LastUpdatedDate = DateTime.UtcNow;
        // "Also posted on" links + original dates (External Story Links & Verification reframe, WU38d) — outside the
        // IEditableStoryProperties mapper on purpose (links are child rows, not story properties).
        // OriginalPublishedDate is display-only provenance and never backdates PublishedDate (owner ruling).
        newStoryDB.OriginalPublishedDate = newStoryDTO.OriginalPublishedDate;
        newStoryDB.OriginalLastUpdatedDate = newStoryDTO.OriginalLastUpdatedDate;
        foreach (StoryExternalLinkEditDto link in DedupedLinks(newStoryDTO.ExternalLinks))
        {
            newStoryDB.ExternalLinks.Add(new StoryExternalLink
            {
                ExternalPlatformId = link.ExternalPlatformId,
                Url = link.Url.Trim(),
                SortOrder = newStoryDB.ExternalLinks.Count,
                VerificationStatus = VerificationStatusEnum.Unverified,
                DateAdded = DateTime.UtcNow
            });
        }
        // Slug is server-only and never client-editable (not on CreateStoryDTO at all) — settled WU12.
        newStoryDB.StoryDetail.Slug = await GenerateUniqueSlugAsync(newStoryDTO.Title);

        // Story.StoryListing/StoryDetail are reachable navigations on a connected object graph — Add()
        // tracks the whole graph as Added, so no separate Attach() is needed. The original code's
        // Attach() calls were a real bug, not just redundant: Attach marks an entity Unchanged, which
        // would make SaveChangesAsync skip inserting the listing/detail rows entirely (fixed WU12,
        // alongside the ToStory() NRE this depended on — see StoryMappers.cs).
        writeDb.Stories.Add(newStoryDB);
        await writeDb.SaveChangesAsync();

        return newStoryDB.StoryId;
    }

    public async Task UpdateStoryAsync(StoryUpdateDTO dto)
    {
        CleanTyped(dto, dto.ExternalLinks);
        List<string> validationErrors = dto.CanSave();
        validationErrors.AddRange(StoryValidations.CheckOriginalDates(dto.OriginalPublishedDate, dto.OriginalLastUpdatedDate));
        if (validationErrors.Any())
            throw new StoryValidationException(validationErrors);

        await WriteTransaction.RunAsync(writeDb, () => StoreStoryEditAsync(dto));
    }

    /// <summary>The checked edit of a story. Its caller runs it in its <see cref="WriteTransaction"/>, which holds the
    /// tags' locks.</summary>
    private async Task StoreStoryEditAsync(StoryUpdateDTO dto)
    {
        await ValidateExternalLinksAsync(dto.ExternalLinks, writeDb);

        // Locked until the commit, before it is read: a story deleted meanwhile answers as a missing one, never by
        // the foreign key of a row this adds, and a second edit, or a tag adoption, waits, then takes what the first stored.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM stories WHERE story_id = {dto.StoryId} FOR NO KEY UPDATE");
        Story? storyToUpdate = await writeDb.Stories
            .Include(s => s.StoryListing)
            .Include(s => s.StoryDetail)
            .Include(s => s.StoryTags)
            .Include(s => s.StoryCharacters)
            .Include(s => s.StoryCharacterPairings).ThenInclude(scp => scp.Members)
            .Include(s => s.ExternalLinks)
            .FirstOrDefaultAsync(s => s.StoryId == dto.StoryId);

        if (storyToUpdate is null)
            throw new KeyNotFoundException($"Story with ID {dto.StoryId} not found.");

        // Author-only gate (identity-and-authorization.md "Security vs affordance"). Moderation actions (WU34) use
        // a separate admin service path — they do NOT OR into this ownership check.
        if (storyToUpdate.AuthorId != ActiveUser.RequireUserId())
            throw new UnauthorizedAccessException("You can only edit your own stories.");

        await ValidateStructuredTagGatesAsync(dto, writeDb);

        // A default version is never rated above its story: every save that rates one, or makes one the default, takes
        // the story's lock too.
        if (dto.Rating < storyToUpdate.Rating)
        {
            var above = await writeDb.Chapters
                .Where(c => c.StoryId == dto.StoryId && c.PrimaryContent!.Rating > dto.Rating)
                .OrderBy(c => c.ChapterNumber)
                .Select(c => new { c.ChapterNumber, c.Title, c.PrimaryContent!.Rating })
                .ToListAsync();
            if (above.Count > 0)
                throw new StoryValidationException([.. above.Select(c =>
                    $"The default version of chapter {c.ChapterNumber}, \"{c.Title}\", is rated {c.Rating}. Before the story can be rated {dto.Rating}, "
                    + "set that version's rating to \"Same as story\" or make another version the default.")]);
        }

        // Never changes status (WU-StoryLifecycle, owner ruling): the mapper does not copy StoryStatusId, and
        // the write DTO carries none (StoryEditDTO's is a read echo). An in-queue (PendingApproval) edit is
        // allowed and stays PendingApproval — the moderator approves the row as it stands (owner rec).
        // Never touches the cover either (owner ruling): it is on neither the DTO nor the mapper,
        // so a property edit cannot set, clear or delete it. UploadCoverArtAsync and
        // RemoveCoverArtAsync own the cover and its blob.
        storyToUpdate.UpdateStoryEditableProperties(dto);
        // Sanitize on save, same as CreateStoryAsync above.
        storyToUpdate.StoryDetail.LongDescription = dto.LongDescription is not null
            ? sanitizer.Sanitize(dto.LongDescription)
            : null;
        // Server-stamped on every successful property edit (same rationale as the create stamp above).
        storyToUpdate.LastUpdatedDate = DateTime.UtcNow;

        // "Also posted on" sync (External Story Links & Verification reframe, WU38d): match on (platform, URL) — unchanged
        // rows keep their VerificationStatus; rows missing from the DTO are deleted; new rows start
        // Unverified. Editing a verified link's URL is therefore delete+add → Unverified again
        // (settled: verification is per exact link).
        storyToUpdate.OriginalPublishedDate = dto.OriginalPublishedDate;
        storyToUpdate.OriginalLastUpdatedDate = dto.OriginalLastUpdatedDate;
        List<StoryExternalLinkEditDto> desired = DedupedLinks(dto.ExternalLinks);
        List<StoryExternalLink> removed = storyToUpdate.ExternalLinks
            .Where(existing => !desired.Any(d =>
                d.ExternalPlatformId == existing.ExternalPlatformId &&
                d.Url.Trim() == existing.Url))
            .ToList();
        foreach (StoryExternalLink link in removed)
        {
            storyToUpdate.ExternalLinks.Remove(link);
            writeDb.Remove(link);
        }
        foreach ((int place, StoryExternalLinkEditDto link) in desired.Index())
        {
            StoryExternalLink? stored = storyToUpdate.ExternalLinks.FirstOrDefault(existing =>
                existing.ExternalPlatformId == link.ExternalPlatformId &&
                existing.Url == link.Url.Trim());
            if (stored is null)
            {
                stored = new StoryExternalLink
                {
                    ExternalPlatformId = link.ExternalPlatformId,
                    Url = link.Url.Trim(),
                    VerificationStatus = VerificationStatusEnum.Unverified,
                    DateAdded = DateTime.UtcNow
                };
                storyToUpdate.ExternalLinks.Add(stored);
            }
            stored.SortOrder = place;
        }

        await writeDb.SaveChangesAsync();
    }

    public async Task<StoryStatusEnum> TransitionStatusAsync(int storyId, StoryStatusEnum targetStatus, StoryStatusEnum statusShown, string? rejectionReasonShown)
    {
        int userId = ActiveUser.RequireUserId();

        if (!Enum.IsDefined(targetStatus) || !Enum.IsDefined(statusShown))
            throw new StoryValidationException(["That isn't a valid story status."]);

        var story = await writeDb.Stories
            .Where(s => s.StoryId == storyId)
            .Select(s => new
            {
                s.AuthorId,
                s.StoryStatusId,
                s.IsTakenDown,
                s.TakedownReason,
                PostApprovalStatus = s.StoryDetail.PostApprovalStatus,
                ApprovedStorySubmissions = s.Author != null ? s.Author.ApprovedStorySubmissions : 0,
                CanAutoApprove = s.Author != null && s.Author.CanAutoApprove,
                HasPublishedChapter = s.Chapters.Any(c => c.IsPublished),
            })
            .FirstOrDefaultAsync();

        if (story is null)
            throw new KeyNotFoundException($"Story with ID {storyId} not found.");

        // Author-only gate — same as UpdateStoryAsync. Moderator transitions (approve/reject) are a
        // separate path in ServerModerationWriteService and never OR into this check.
        if (story.AuthorId != userId)
            throw new UnauthorizedAccessException("You can only change the status of your own stories.");

        // A taken-down story's status is frozen until a moderator reverses the takedown. Without
        // this an author could unpublish it over the API, resubmit it, and put it back in front of a
        // moderator — the takedown/rejection overlap the owner ruling confines rejection to pre-publication
        // to avoid (layer2-services.md §"Story Lifecycle"). The editor can't load such a story anyway.
        if (story.IsTakenDown)
            throw new StoryValidationException(
                ["This story was taken down by a moderator, so its status can't change unless the takedown is reversed."]);

        StoryStatusEnum current = story.StoryStatusId;
        // Withdraw and Return to draft ask nothing, so one pressed on a page from before the story was published, or sent again,
        // would take it from the readers who can find it, or from the queue, unasked. One rejected since goes by its reason, below.
        // Before the table, whose refusal of a Submit made as late would name the two statuses and not what has happened.
        string? movedOn = StoryLifecycle.IsPublished(current) ? "published"
            : current == StoryStatusEnum.PendingApproval ? "submitted for review" : null;
        if (movedOn is not null && targetStatus != current && statusShown != current && !StoryLifecycle.IsPublished(statusShown))
            throw new StoryValidationException(
                [$"This story has been {movedOn} since you last saw it here, so its status was not changed."]);

        bool trusted = story.ApprovedStorySubmissions >= 1 && story.CanAutoApprove;
        StoryTransitionResult resolved = StoryLifecycle.ResolveAuthorTransition(
            current, targetStatus, story.PostApprovalStatus, trusted, story.HasPublishedChapter);
        if (!resolved.IsAllowed)
            throw new StoryValidationException([.. resolved.Errors]);

        StoryStatusEnum result = resolved.ResultingStatus;
        if (result == current)
            return current; // no-op: same-status request writes nothing
        // The reason is shown only while the story is Rejected, so a Withdraw pressed since would hide it unread.
        if (current == StoryStatusEnum.Rejected && story.TakedownReason != rejectionReasonShown)
            throw new StoryValidationException(
                ["A moderator has reviewed this story since you last saw it here and didn't approve it, so nothing was changed. Read the reason, then return it to draft."]);

        // ONE conditional update, guarded on the status just read — a concurrent change (a
        // moderator's approve/reject, the author's other tab) makes it affect 0 rows instead of
        // silently overwriting (lost-update guard; layer2-services.md §"Story Lifecycle").
        // !IsTakenDown rides the same WHERE, so a takedown landing between the read and this write
        // affects 0 rows too, and the reason rides it for a story rejected anew in between, for another one.
        // Deliberately untouched: LastUpdatedDate (a status move is not a content
        // update — touching it would reopen the unpublish/republish bump vector) and IsTakenDown
        // itself (read, never written).
        DateTime now = DateTime.UtcNow;
        IQueryable<Story> guarded = writeDb.Stories
            .Where(s => s.StoryId == storyId && s.StoryStatusId == current && !s.IsTakenDown
                        && (current != StoryStatusEnum.Rejected || s.TakedownReason == rejectionReasonShown));

        int affected = await WriteTransaction.RunAsync(writeDb, () =>
        {
            if (StoryLifecycle.IsPublished(result))
            {
                // Owner ruling: stamp on first publication only — COALESCE keeps an earlier stamp, so a
                // republished story keeps its original date (republication is not a publication event).
                return guarded.ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.StoryStatusId, result)
                    .SetProperty(s => s.PublishedDate, s => s.PublishedDate ?? now));
            }
            if (result == StoryStatusEnum.PendingApproval)
            {
                return guarded.ExecuteUpdateAsync(u => u
                    .SetProperty(s => s.StoryStatusId, result)
                    .SetProperty(s => s.SubmittedDate, now));
            }
            return guarded.ExecuteUpdateAsync(u => u
                .SetProperty(s => s.StoryStatusId, result));
        });

        if (affected == 0)
            throw new StoryValidationException(
                ["This story's status just changed — reload the page and try again."]);

        return result;
    }

    public async Task<string> UploadCoverArtAsync(Stream content, string contentType, int storyId)
    {
        Story story = await LoadStoryForCoverChangeAsync(storyId, "You can only upload a cover for your own story.");

        // Write blob → persist column → best-effort delete the old blob; never delete first (owner
        // ruling; ServerUserSettingsService.UploadProfilePictureAsync has the same shape). A failed
        // save leaves the new blob orphaned: no compensating delete, because that is the orphan sweep's
        // class.
        string? oldPath = story.StoryListing.CoverArtRelativeUrl;
        string newPath = await imageStorage.SaveAsync(content, contentType, ImageKind.Cover, storyId);

        story.StoryListing.CoverArtRelativeUrl = newPath;
        // Stamped like every successful property edit (UpdateStoryAsync) — a derived choice.
        story.LastUpdatedDate = DateTime.UtcNow;
        await writeDb.SaveChangesAsync();

        if (oldPath is not null && oldPath != newPath)
            await DeleteReplacedCoverAsync(oldPath, storyId);

        return newPath;
    }

    public async Task RemoveCoverArtAsync(int storyId)
    {
        Story story = await LoadStoryForCoverChangeAsync(storyId, "You can only remove the cover of your own story.");

        string? oldPath = story.StoryListing.CoverArtRelativeUrl;
        if (oldPath is null)
            return; // nothing to clear — no write, no stamp

        // Persist first, then delete the blob (owner ruling): a failed delete leaves an orphan, never a row
        // naming a missing blob.
        story.StoryListing.CoverArtRelativeUrl = null;
        story.LastUpdatedDate = DateTime.UtcNow;
        await writeDb.SaveChangesAsync();

        await DeleteReplacedCoverAsync(oldPath, storyId);
    }

    public async Task DeleteStoryAsync(int storyId)
    {
        // Owner ruling (WU-AuthorStoryDelete): a true hard delete by the primary author, under any
        // moderation state. Order and rationale: layer2-services.md §"Author story deletion". No
        // IWriteRateLimitService call — deletes are unthrottled (security.md §"Write Throttling").
        int userId = ActiveUser.RequireUserId();

        // The gate is a projection on the unfiltered write context, so a taken-down, pending or
        // reported story passes it: the owner ruling adds no moderation gate. A NULL author (the account was
        // deleted) matches nobody — int? != int is true for null.
        var gate = await writeDb.Stories
            .Where(s => s.StoryId == storyId)
            .Select(s => new { s.AuthorId })
            .FirstOrDefaultAsync();
        if (gate is null)
            throw new KeyNotFoundException($"Story with ID {storyId} not found.");
        if (gate.AuthorId != userId)
            throw new UnauthorizedAccessException("You can only delete your own stories.");

        string? coverPath = null;
        int slotsReturned = 0;
        DeletedStory story = await WriteTransaction.RunAsync(writeDb,
            async () =>
            {
                // Captured inside the transaction, before the row delete (owner ruling): the
                // cascade removes the listing row that names the cover. Only a rolled-back attempt is
                // retried, so a retry recaptures the same path.
                coverPath = await writeDb.StoryListings
                    .Where(l => l.StoryId == storyId)
                    .Select(l => l.CoverArtRelativeUrl)
                    .FirstOrDefaultAsync();

                // Every chapter comment and reply of the story, one statement through base_comments (owner
                // ruling, at story scope), after locking the story's chapters so no comment can land before the
                // story delete. chapter_comments.chapter_id is RESTRICT, so the story delete below would
                // fail while one remained.
                DeletedStory removed = await TptDelete.StoryCommentsAsync(writeDb, storyId);

                // Before the delete, because the cascade removes the placement rows that name the slots.
                slotsReturned = await spotlightRelease.ReleaseUnstartedForStoryAsync(storyId, DateTime.UtcNow);

                // Story is not TPT, so the LINQ set delete is legal. Everything else cascades at the
                // database (owner ruling: no hand-enumeration), daily_story_stats included through its raw-DDL FK.
                // The author predicate rides the WHERE, and 0 rows means another delete won the race:
                // throw inside the delegate so the transaction rolls back and this call answers as a
                // sequential re-delete does.
                int deleted = await writeDb.Stories
                    .Where(s => s.StoryId == storyId && s.AuthorId == userId)
                    .ExecuteDeleteAsync();
                if (deleted == 0)
                    throw new KeyNotFoundException($"Story with ID {storyId} not found.");
                return removed;
            });

        // ApprovedStorySubmissions stays: a monotonic record of a decision, not a counter (owner ruling).
        await DeletedContentCounters.StoryAsync(logger, writeDb, storyId, userId, story);

        // After the strategy returns, never inside the retried delegate (owner ruling): best-effort, and the
        // orphan sweep collects a blob this misses.
        if (coverPath is not null)
        {
            try { await imageStorage.DeleteAsync(coverPath); }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Best-effort delete of deleted story {StoryId}'s cover {ImagePath} failed — blob orphaned; the orphan sweep collects it",
                    storyId, coverPath);
            }
        }

        // The durable trace of an irreversible user act.
        logger.LogInformation(
            "Story {StoryId} deleted by its author {UserId}; {SlotsReturned} unstarted Spotlight slot(s) returned to their sponsors",
            storyId, userId, slotsReturned);
    }

    /// <summary>
    /// The shared load and gate of the two cover operations: a tracked load with the listing (the cover
    /// column lives there), <see cref="KeyNotFoundException"/> when the story does not exist and
    /// <see cref="UnauthorizedAccessException"/> unless the caller is its author. An authorless story
    /// (its author deleted their account) is therefore 403, not 404: the old <c>(int?)</c> projection
    /// read a NULL author as "not found" (closed WU-BlobCleanup). Moderation
    /// actions never call this path.
    /// </summary>
    private async Task<Story> LoadStoryForCoverChangeAsync(int storyId, string notAuthorMessage)
    {
        Story? story = await writeDb.Stories
            .Include(s => s.StoryListing)
            .FirstOrDefaultAsync(s => s.StoryId == storyId);

        if (story is null)
            throw new KeyNotFoundException($"Story with ID {storyId} not found.");

        if (story.AuthorId != ActiveUser.RequireUserId())
            throw new UnauthorizedAccessException(notAuthorMessage);

        return story;
    }

    /// <summary>Best-effort delete of a cover blob no row names any more. The cover change already
    /// committed, so a failure is logged and swallowed; the orphan sweep collects the blob.</summary>
    private async Task DeleteReplacedCoverAsync(string oldPath, int storyId)
    {
        try { await imageStorage.DeleteAsync(oldPath); }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Best-effort delete of replaced cover {ImagePath} failed for story {StoryId} — blob orphaned; the orphan sweep collects it",
                oldPath, storyId);
        }
    }

    /// <summary>Cleans what a save compares or derives from before the context cleans it: a link's address, matched with
    /// the stored one, which keeps its verification, and the title, which makes the slug.</summary>
    private static void CleanTyped(IEditableStoryProperties story, List<StoryExternalLinkEditDto> links)
    {
        story.Title = PlainText.Clean(story.Title);
        foreach (StoryExternalLinkEditDto link in links) link.Url = PlainText.Clean(link.Url);
    }

    /// <summary>
    /// "Also posted on" link validation: every row needs an absolute http/https URL within its column's
    /// length, on a platform the site lists (a missing platform id reached the database as a raw FK 500),
    /// and on that platform's own site where it has one. An address stands once in a story, whatever its platform.
    /// Rows with an empty URL are tolerated here and dropped by <see cref="DedupedLinks"/> —
    /// the form's blank add-row shouldn't block saving.
    /// </summary>
    private static async Task ValidateExternalLinksAsync(
        List<StoryExternalLinkEditDto> links, ApplicationDbContext writeDb)
    {
        List<short> platformIds = links.Where(l => l.Url.Trim().Length > 0)
            .Select(l => l.ExternalPlatformId).Distinct().ToList();
        if (platformIds.Count == 0)
            return;
        var platforms = await writeDb.ExternalPlatforms
            .Where(p => platformIds.Contains(p.ExternalPlatformId))
            .Select(p => new { p.ExternalPlatformId, p.Name, p.DomainPattern })
            .ToDictionaryAsync(p => p.ExternalPlatformId);

        List<string> errors = [];
        foreach (StoryExternalLinkEditDto link in links)
        {
            string url = link.Url.Trim();
            if (url.Length == 0)
            {
                continue;
            }
            if (url.Length > StoryValidations.MaxExternalLinkUrlLength)
            {
                errors.Add($"A link's web address must be {StoryValidations.MaxExternalLinkUrlLength} characters or fewer.");
            }
            else if (!SafeUri.TryCreate(url, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                errors.Add($"\"{url}\" isn't a valid web address (must start with http:// or https://).");
            }
            else if (platforms.GetValueOrDefault(link.ExternalPlatformId) is { DomainPattern: { } domain } platform &&
                !ExternalPlatformSite.Contains(domain, uri))
            {
                errors.Add($"\"{url}\" isn't on {domain}, {platform.Name}'s site. Correct the address, or choose another platform for it.");
            }
        }

        List<short> missing = platformIds.Except(platforms.Keys).Order().ToList();
        if (missing.Count > 0)
            errors.Add($"Link platform(s) {string.Join(", ", missing)} don't exist.");

        errors.AddRange(DedupedLinks(links).GroupBy(l => l.Url.Trim()).Where(g => g.Count() > 1)
            .Select(g => $"\"{g.Key}\" is listed twice, under different platforms. Keep one of them."));

        if (errors.Count > 0)
            throw new StoryValidationException(errors);
    }

    /// <summary>Drops blank rows and duplicate (platform, URL) pairs from the form's link list.</summary>
    private static List<StoryExternalLinkEditDto> DedupedLinks(List<StoryExternalLinkEditDto> links) =>
        links
            .Where(l => l.Url.Trim().Length > 0)
            .GroupBy(l => (l.ExternalPlatformId, Url: l.Url.Trim()))
            .Select(g => g.First())
            .ToList();

    /// <summary>The refusal for a pairing that lists one character more than once.</summary>
    internal const string DuplicatePairingMemberMessage = "A pairing can't list the same character twice.";

    /// <summary>
    /// Server-side gate checks that require DB reads.
    /// CanSave() handles client-verifiable rules; this handles rules that trust only server Tag state.
    /// The first block makes the DTO's tag types the database's (WU-ParityAndRemaining, 2026-10-13):
    /// <c>CanSave</c> ran on the DTO's declared <c>TagTypeEnum</c>, so a forged
    /// type passed its required Setting/Genre rule and Primary-Genre cap, and a missing id reached the
    /// database as a raw FK 500. Once this passes, <c>CanSave</c>'s type rules and the mapper's
    /// ContentWarning coercion were applied to the true types, and stay so until the commit of the
    /// <see cref="WriteTransaction"/> its caller runs it in, which holds the tags' locks.
    /// </summary>
    private static async Task ValidateStructuredTagGatesAsync(
        IEditableStoryProperties dto, ApplicationDbContext writeDb)
    {
        List<string> errors = [];

        // ── Tag existence and type (trust only Tag rows) ─────────────────────────────────
        // Projected BEFORE materializing: ToDictionaryAsync's selectors run in memory, so without the
        // Select it would load and track whole Tag entities this gate only reads. A scalar projection
        // is untracked and always fresh (WU-ParityAndRemaining review fixes, 2026-10-13).
        List<int> referencedIds = dto.StoryTags.Select(st => st.TagId)
            .Concat(dto.StoryCharacters.Select(sc => sc.CharacterTagId))
            .Distinct().ToList();
        // Locked until the commit as the rows' own FK check locks them, before they are read: no tag is deleted or
        // changes type in between.
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM tags WHERE tag_id = ANY({referencedIds}) ORDER BY tag_id FOR KEY SHARE");
        Dictionary<int, TagTypeEnum> storedTypes = referencedIds.Count == 0
            ? []
            : await writeDb.Tags
                .Where(t => referencedIds.Contains(t.TagId))
                .Select(t => new { t.TagId, t.TagTypeId })
                .ToDictionaryAsync(t => t.TagId, t => t.TagTypeId);

        List<int> missing = referencedIds.Where(id => !storedTypes.ContainsKey(id)).Order().ToList();
        if (missing.Count > 0)
            errors.Add($"Tag(s) {string.Join(", ", missing)} don't exist.");

        // Flat rows: a Character tag never belongs here (it lives in StoryCharacters); any other tag's
        // declared type must be its stored type.
        List<int> characterInFlat = dto.StoryTags
            .Where(st => storedTypes.TryGetValue(st.TagId, out TagTypeEnum t) && t == TagTypeEnum.Character)
            .Select(st => st.TagId).Distinct().Order().ToList();
        if (characterInFlat.Count > 0)
            errors.Add($"Tag(s) {string.Join(", ", characterInFlat)} are character tags — add them as characters, not as tags.");

        List<int> mistyped = dto.StoryTags
            .Where(st => storedTypes.TryGetValue(st.TagId, out TagTypeEnum t)
                         && t != TagTypeEnum.Character && t != st.TagTypeEnum)
            .Select(st => st.TagId).Distinct().Order().ToList();
        if (mistyped.Count > 0)
            errors.Add($"Tag(s) {string.Join(", ", mistyped)} don't match their stored type — remove and re-add them.");

        // The flat rows' key is (story, tag): EF refuses a second row of one with an InvalidOperationException, a 401.
        List<int> repeated = dto.StoryTags.GroupBy(st => st.TagId).Where(g => g.Count() > 1).Select(g => g.Key).Order().ToList();
        if (repeated.Count > 0)
            errors.Add($"Tag(s) {string.Join(", ", repeated)} are listed more than once.");

        List<int> notCharacters = dto.StoryCharacters
            .Where(sc => storedTypes.TryGetValue(sc.CharacterTagId, out TagTypeEnum t) && t != TagTypeEnum.Character)
            .Select(sc => sc.CharacterTagId).Distinct().Order().ToList();
        if (notCharacters.Count > 0)
            errors.Add($"Tag(s) {string.Join(", ", notCharacters)} aren't character tags.");

        // ── Custom-name gate (WU-TagFanon; replaced the OC/SettingDetail gates) ──────────
        // Custom naming (IsOc on characters; CustomName on either table) requires
        // Tag.AllowCustomName. Nuance is NEVER gated — any tag, any type.

        // Character rule 1: a non-null CustomName requires IsOc.
        if (dto.StoryCharacters.Any(sc => sc.CustomName != null && !sc.IsOc))
            errors.Add("A character custom name requires the OC flag.");

        // Character rule 2: IsOc requires the tag's AllowCustomName.
        List<int> ocCharTagIds = dto.StoryCharacters
            .Where(sc => sc.IsOc)
            .Select(sc => sc.CharacterTagId).Distinct().ToList();
        if (ocCharTagIds.Count > 0)
        {
            List<int> disallowed = await writeDb.Tags
                .Where(t => ocCharTagIds.Contains(t.TagId) && !t.AllowCustomName)
                .Select(t => t.TagId).ToListAsync();
            if (disallowed.Count > 0)
                errors.Add($"Character tag(s) {string.Join(", ", disallowed)} do not allow custom-named characters.");
        }

        // Flat rule: a StoryTag CustomName requires the tag's AllowCustomName.
        List<int> namedFlatTagIds = dto.StoryTags
            .Where(st => st.CustomName != null)
            .Select(st => st.TagId).Distinct().ToList();
        if (namedFlatTagIds.Count > 0)
        {
            List<int> disallowed = await writeDb.Tags
                .Where(t => namedFlatTagIds.Contains(t.TagId) && !t.AllowCustomName)
                .Select(t => t.TagId).ToListAsync();
            if (disallowed.Count > 0)
                errors.Add($"Tag(s) {string.Join(", ", disallowed)} do not allow custom names.");
        }

        // Duplicate-character rule: (CharacterTagId, CustomName) must be unique within the story
        // (nulls collide too — at most one unnamed row per tag), mirroring the DB unique index so
        // the violation surfaces as a friendly message, not a DbUpdateException.
        //
        // Compared CASE-INSENSITIVELY, deliberately stricter than the DB index (Postgres btree on
        // text is case-sensitive). "Saura" and "saura" on one tag are the same character to every
        // other part of the system — the fanon group key normalizes case, so two case-variant rows
        // in one story would both match one link and adoption would map both to
        // (story, target, NULL), violating the unique index as a raw DbUpdateException. Rejecting
        // them at write time is the root fix; AdoptCoreAsync additionally skips any story that
        // already carries such a pair from before this rule existed.
        bool duplicateCharacters = dto.StoryCharacters
            .GroupBy(sc => (sc.CharacterTagId, Name: PlainText.Clean(sc.CustomName)?.Trim().ToLowerInvariant()))
            .Any(g => g.Count() > 1);
        if (duplicateCharacters)
            errors.Add("Two characters on the same tag need distinct custom names.");

        // Pairing member count: each pairing needs ≥2 distinct members.
        if (dto.StoryCharacterPairings.Any(p => p.MemberIndexes.Distinct().Count() < 2))
            errors.Add("Each character pairing must include at least 2 distinct members.");

        // A member listed twice ([0, 0, 1] passes the rule above) would make the mapper add two
        // members with one primary key — a raw 500 (WU-ParityAndRemaining).
        if (dto.StoryCharacterPairings.Any(p => p.MemberIndexes.Count != p.MemberIndexes.Distinct().Count()))
            errors.Add(DuplicatePairingMemberMessage);

        // Pairing members are indexes into the story's character list — must all be in range.
        int characterCount = dto.StoryCharacters.Count;
        bool orphanedMembers = dto.StoryCharacterPairings
            .SelectMany(p => p.MemberIndexes)
            .Any(i => i < 0 || i >= characterCount);
        if (orphanedMembers)
            errors.Add("Pairing members must all be in the story's character list.");

        if (errors.Count > 0) throw new StoryValidationException(errors);
    }

    /// <summary>The slug column's 255 characters, less the room of the longest suffix ("-" and ten digits).</summary>
    private const int MaxBaseSlugLength = 244;

    // Tier-3 (cross-row, server set-based) uniqueness check per spec §3.7 — the unique-filtered index
    // on StoryDetail.Slug is the backstop, not the primary mechanism. Settled WU12. The pure text
    // transform lives in Core (StorySlug.Slugify, unit-tested there); only the DB scan stays here.
    private async Task<string> GenerateUniqueSlugAsync(string title)
    {
        string baseSlug = StorySlug.Slugify(title);
        if (baseSlug.Length == 0) baseSlug = "story";
        if (baseSlug.Length > MaxBaseSlugLength) baseSlug = baseSlug[..MaxBaseSlugLength].TrimEnd('-');

        HashSet<string> existingSlugs = (await writeDb.StoryDetails
                .Where(d => d.Slug != null && (d.Slug == baseSlug || d.Slug.StartsWith(baseSlug + "-")))
                .Select(d => d.Slug!)
                .ToListAsync())
            .ToHashSet();

        // A slug equal to an app route segment ("edit", or a number) would make the story's
        // canonical URL open the editor or a chapter instead — treat it as taken, so it gets the
        // usual suffix ("edit-2", "1984-2"). StorySlug.IsReservedRouteSegment.
        if (StorySlug.IsReservedRouteSegment(baseSlug)) existingSlugs.Add(baseSlug);

        if (!existingSlugs.Contains(baseSlug)) return baseSlug;

        int suffix = 2;
        while (existingSlugs.Contains($"{baseSlug}-{suffix}")) suffix++;
        return $"{baseSlug}-{suffix}";
    }
}
