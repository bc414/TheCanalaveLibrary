using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Write side of the fanonization pipeline (WU-TagFanon Groups 7+8).
///
/// <para><b>Moderator half:</b> <see cref="LinkGroupAsync"/> points a custom-name group at an
/// official tag (fanon or canon) and invites the affected authors; <see cref="NotifyNewAuthorsAsync"/>
/// re-invites newly-arrived authors. The never-twice-per-(author, tag) rule is enforced here via
/// <see cref="TagAdoptionState.DateNotified"/> — deliberately NOT via notification unread-dedup,
/// which would re-fire on anyone who had read and moved on.</para>
///
/// <para><b>Author half:</b> adoption is always opt-in, never automatic. It mutates rows in
/// place — naming moves to the tag (IsOc→false, CustomName→null), Nuance and priority survive,
/// and a character row keeps its stable StoryCharacterId so pairings survive. A story that would
/// carry the target tag twice skips with an explanation (merging would re-point pairing members).
/// Notification is fired best-effort post-commit (layer2-services.md §"Notification Generation").</para>
/// </summary>
public class ServerFanonWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    ISiteSettingsReadService siteSettings,
    INotificationProducer notifications,
    ServerTagHierarchyCache tagHierarchyCache,
    ILogger<ServerFanonWriteService> logger)
    : ServerFanonReadService(readDbFactory, activeUser, siteSettings), IFanonWriteService
{
    public async Task<int> LinkGroupAsync(FanonLinkCreateDto dto)
    {
        ActiveUser.RequireModerator();

        string normalized = Normalize(dto.Name);
        if (normalized.Length == 0)
            throw new TagValidationException("A fanon link needs a non-empty group name.");
        if (normalized.Length > TagValidations.MaxCustomNameLength)
            throw new TagValidationException(
                $"A fanon link's group name must be {TagValidations.MaxCustomNameLength} characters or fewer.");

        if ((dto.TargetTagId is null) == (dto.NewTargetTagName is null))
            throw new TagValidationException("A fanon link names either an existing tag or a new one.");

        (FanonLink link, List<int> invited) = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // Locked until the commit as the link's own FK check locks them, before they are read: neither tag is
            // deleted or changes type in between.
            await writeDb.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM tags WHERE tag_id IN ({dto.BaseTagId}, {dto.TargetTagId}) ORDER BY tag_id FOR KEY SHARE");

            Tag baseTag = await writeDb.Tags.FindAsync(dto.BaseTagId)
                ?? throw new KeyNotFoundException($"Base tag {dto.BaseTagId} not found.");

            bool exists = await writeDb.FanonLinks
                .AnyAsync(l => l.NormalizedName == normalized && l.BaseTagId == dto.BaseTagId);
            if (exists)
                throw new TagValidationException($"“{dto.Name}” on {baseTag.TagName} is already linked.");

            Tag targetTag = dto.NewTargetTagName is null
                ? await writeDb.Tags.FindAsync(dto.TargetTagId)
                    ?? throw new KeyNotFoundException($"Target tag {dto.TargetTagId} not found.")
                // Fanon, a child beside or under the group's base tag, and no custom names: a fanonized
                // character or setting is a specific entity.
                : await ServerTagWriteService.NewTagAsync(writeDb, new CreateTagDto
                {
                    TagName = dto.NewTargetTagName,
                    TagTypeId = baseTag.TagTypeId,
                    IsFanon = true,
                    ParentTagId = baseTag.ParentTagId ?? baseTag.TagId
                });
            if (baseTag.TagId == targetTag.TagId)
                throw new TagValidationException("A group cannot be linked to its own base tag.");
            if (baseTag.TagTypeId != targetTag.TagTypeId)
                throw new TagValidationException(
                    $"“{dto.Name}” cannot be linked to {targetTag.TagName}: it is a {targetTag.TagTypeId} tag, and {baseTag.TagName} is a {baseTag.TagTypeId} tag.");

            FanonLink created = new()
            {
                NormalizedName = normalized,
                BaseTag = baseTag,
                TargetTag = targetTag, // a new one is stored by this same save, so a refused link leaves no tag behind
                LinkedByUserId = ActiveUser.UserId,
                DateLinked = DateTime.UtcNow
            };
            writeDb.FanonLinks.Add(created);
            await writeDb.SaveChangesAsync();
            return (created, await InviteNewAuthorsAsync(created, created.TagTypeId));
        });
        if (dto.NewTargetTagName is not null) tagHierarchyCache.Invalidate();

        await NotifyInvitedAsync(link, invited);
        return invited.Count;
    }

    public async Task<int> NotifyNewAuthorsAsync(string name, int baseTagId)
    {
        ActiveUser.RequireModerator();

        string normalized = Normalize(name);
        FanonLink link = await writeDb.FanonLinks
                             .Include(l => l.BaseTag)
                             .FirstOrDefaultAsync(l => l.NormalizedName == normalized && l.BaseTagId == baseTagId)
                         ?? throw new KeyNotFoundException($"No fanon link exists for “{name}”.");

        List<int> invited = await WriteTransaction.RunAsync(writeDb, () => InviteNewAuthorsAsync(link, link.BaseTag.TagTypeId));
        await NotifyInvitedAsync(link, invited);
        return invited.Count;
    }

    public async Task<AdoptResultDto> AdoptAsync(int targetTagId, int storyId)
    {
        if (ActiveUser.UserId is not int authorId)
            throw new InvalidOperationException("Adopting a tag requires an authenticated user.");
        return await WriteTransaction.RunAsync(writeDb, () => AdoptCoreAsync(targetTagId, authorId, storyId));
    }

    public async Task<AdoptResultDto> AdoptAllAsync(int targetTagId)
    {
        if (ActiveUser.UserId is not int authorId)
            throw new InvalidOperationException("Adopting a tag requires an authenticated user.");
        return await WriteTransaction.RunAsync(writeDb, () => AdoptCoreAsync(targetTagId, authorId, storyId: null));
    }

    public async Task SetDismissedAsync(int targetTagId, bool dismissed)
    {
        if (ActiveUser.UserId is not int authorId)
            throw new InvalidOperationException("Dismissing a tag adoption requires an authenticated user.");

        try
        {
            await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
                INSERT INTO tag_adoption_states (user_id, target_tag_id, is_dismissed) VALUES ({authorId}, {targetTagId}, {dismissed})
                ON CONFLICT (user_id, target_tag_id) DO UPDATE SET is_dismissed = EXCLUDED.is_dismissed
                """));
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_tag_adoption_states_tags_target_tag_id"))
        {
            throw new KeyNotFoundException($"Tag {targetTagId} not found.");
        }
    }

    // ── Internals ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Invite every author of the group's matching rows who has never been told about the target
    /// tag. Drafts count for notification (personal plane) though not for public reach; taken-down
    /// stories are excluded; rows with no author are skipped. The write context carries no query
    /// filters (layer2-services.md §"Scalar projections" → "The write context carries no query
    /// filters"), so the takedown exclusion is the explicit <c>!IsTakenDown</c> below. This doc used to
    /// claim an "IsTakenDown filter" stayed active; there was none, and moderator-removed stories drew
    /// adoption invites (fixed WU-ParityAndRemaining, 2026-10-13).
    /// <para>Runs inside its caller's <see cref="WriteTransaction"/> and returns the authors invited, for
    /// <see cref="NotifyInvitedAsync"/> once it has committed.</para>
    /// </summary>
    private async Task<List<int>> InviteNewAuthorsAsync(FanonLink link, TagTypeEnum axis)
    {
        List<int> authorIds = axis == TagTypeEnum.Character
            ? await writeDb.StoryCharacters
                .Where(sc => sc.CharacterTagId == link.BaseTagId
                    && sc.CustomName != null
                    && sc.CustomName!.ToLower().Trim() == link.NormalizedName
                    && sc.Story.AuthorId != null
                    && !sc.Story.IsTakenDown)
                .Select(sc => sc.Story.AuthorId!.Value)
                .Distinct()
                .ToListAsync()
            : await writeDb.StoryTags
                .Where(st => st.TagId == link.BaseTagId
                    && st.CustomName != null
                    && st.CustomName!.ToLower().Trim() == link.NormalizedName
                    && st.Story.AuthorId != null
                    && !st.Story.IsTakenDown)
                .Select(st => st.Story.AuthorId!.Value)
                .Distinct()
                .ToListAsync();

        if (authorIds.Count == 0) return [];

        // Never notify the same author twice for the same tag — DateNotified is the record.
        HashSet<int> alreadyTold = (await writeDb.TagAdoptionStates
                .Where(s => s.TargetTagId == link.TargetTagId && s.DateNotified != null
                            && authorIds.Contains(s.UserId))
                .Select(s => s.UserId)
                .ToListAsync())
            .ToHashSet();
        List<int> fresh = authorIds.Where(a => !alreadyTold.Contains(a)).ToList();
        if (fresh.Count == 0) return [];

        DateTime now = DateTime.UtcNow;
        // Only the authors still there, locked until the commit as the rows' own FK check locks them: one
        // whose account is deleted meanwhile is left out instead of failing every author's invitation.
        List<int> present = await writeDb.Database.SqlQuery<int>($"""
            SELECT id AS "Value" FROM "AspNetUsers" WHERE id = ANY({fresh.ToArray()}) ORDER BY id FOR KEY SHARE
            """).ToListAsync();
        Dictionary<int, TagAdoptionState> existing = await writeDb.TagAdoptionStates
            .Where(s => s.TargetTagId == link.TargetTagId && present.Contains(s.UserId))
            .ToDictionaryAsync(s => s.UserId);
        foreach (int authorId in present)
        {
            if (existing.TryGetValue(authorId, out TagAdoptionState? state))
                state.DateNotified = now;
            else
                writeDb.TagAdoptionStates.Add(new TagAdoptionState
                {
                    UserId = authorId, TargetTagId = link.TargetTagId, DateNotified = now
                });
        }
        await writeDb.SaveChangesAsync();
        return present;
    }

    /// <summary>Best-effort post-commit (layer2-services.md §"Notification Generation").</summary>
    private async Task NotifyInvitedAsync(FanonLink link, List<int> invited)
    {
        try
        {
            // Null-sourced: the invitation is a moderation act, so the moderator is not named (owner ruling). A
            // null source drops no one, so the acting moderator — when they used the name themselves —
            // is left out explicitly: no invitation about their own act (layer2-services.md, the owner-ruled
            // guardrail's general rule). Their adoption state is still stamped above, as before the
            // de-identification ruling.
            List<int> recipients = invited.Where(a => a != ActiveUser.UserId).ToList();
            if (recipients.Count > 0)
                await notifications.NotifyTagAdoptionSuggestedAsync(recipients, link.TargetTagId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Tag-adoption notification failed for link {FanonLinkId} (target tag {TargetTagId})",
                link.FanonLinkId, link.TargetTagId);
        }
    }

    /// <summary>
    /// The adoption mutation. In-place on <c>StoryCharacter</c> (stable id → pairings survive);
    /// delete+insert on <c>StoryTag</c> (composite PK cannot be updated) with the overlay carried
    /// across minus the custom name. Collisions skip, never merge. Runs inside its caller's
    /// <see cref="WriteTransaction"/>.
    /// </summary>
    private async Task<AdoptResultDto> AdoptCoreAsync(int targetTagId, int authorId, int? storyId)
    {
        // Locked until the commit as a story's save locks it, before anything is read: a story deleted, saved or
        // adopted meanwhile is taken as that left it, instead of failing the adoption of the author's others.
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM stories WHERE author_id = {authorId} ORDER BY story_id FOR NO KEY UPDATE");

        var links = await writeDb.FanonLinks
            .Where(l => l.TargetTagId == targetTagId)
            .Select(l => new { l.NormalizedName, l.BaseTagId, BaseTypeId = l.BaseTag.TagTypeId })
            .ToListAsync();
        if (links.Count == 0)
            throw new KeyNotFoundException($"No fanon link targets tag {targetTagId}.");

        // Every link's rows before any is changed: two links can each find a row of the same story.
        List<StoryCharacter> characters = [];
        List<StoryTag> tags = [];
        foreach (var link in links)
        {
            if (link.BaseTypeId == TagTypeEnum.Character)
                characters.AddRange(await writeDb.StoryCharacters
                    .Where(sc => sc.Story.AuthorId == authorId
                        && sc.CharacterTagId == link.BaseTagId
                        && sc.CustomName != null
                        && sc.CustomName!.ToLower().Trim() == link.NormalizedName
                        && (storyId == null || sc.StoryId == storyId))
                    .ToListAsync());
            else
                tags.AddRange(await writeDb.StoryTags
                    .Where(st => st.Story.AuthorId == authorId
                        && st.TagId == link.BaseTagId
                        && st.CustomName != null
                        && st.CustomName!.ToLower().Trim() == link.NormalizedName
                        && (storyId == null || st.StoryId == storyId))
                    .ToListAsync());
        }

        int adopted = 0;

        List<int> storyIds = characters.Select(c => c.StoryId).ToList();
        HashSet<int> colliding = CollidingStories(storyIds, await writeDb.StoryCharacters
            .Where(sc => storyIds.Contains(sc.StoryId) && sc.CharacterTagId == targetTagId)
            .Select(sc => sc.StoryId)
            .ToListAsync());
        foreach (StoryCharacter row in characters.Where(c => !colliding.Contains(c.StoryId)))
        {
            // Naming moves to the tag; the note and priority survive; the row id is
            // stable so pairing memberships survive (WU-TagFanon 8.6).
            row.CharacterTagId = targetTagId;
            row.IsOc = false;
            row.CustomName = null;
            adopted++;
        }

        storyIds = tags.Select(t => t.StoryId).ToList();
        colliding = CollidingStories(storyIds, await writeDb.StoryTags
            .Where(st => storyIds.Contains(st.StoryId) && st.TagId == targetTagId)
            .Select(st => st.StoryId)
            .ToListAsync());
        foreach (StoryTag row in tags.Where(t => !colliding.Contains(t.StoryId)))
        {
            writeDb.StoryTags.Remove(row);
            writeDb.StoryTags.Add(new StoryTag
            {
                StoryId = row.StoryId,
                TagId = targetTagId,
                Priority = row.Priority,
                SortOrder = row.SortOrder,
                CustomName = null,
                Nuance = row.Nuance
            });
            adopted++;
        }

        await writeDb.SaveChangesAsync();
        return new AdoptResultDto(adopted, characters.Count + tags.Count - adopted);
    }
}
