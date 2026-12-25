using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation for Groups (WU32). Inherits the read path via primary-constructor
/// chaining. Enforces the three-tier content-rating waterfall on story adds (see
/// <c>layer2-services.md</c> §"Group Rating Waterfall"). Admin-gated methods throw
/// <see cref="UnauthorizedAccessException"/> for non-admins.
/// </summary>
public class ServerGroupWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    INotificationProducer notifications,
    IWriteRateLimitService rateLimit,
    ILogger<ServerGroupWriteService> logger)
    : ServerGroupReadService(readDbFactory, activeUser), IGroupWriteService
{
    // Database names the race backstops match on (GroupConfigurations.cs pins each index's), so any other
    // 23505/23503 stays a genuine fault. layer2-services.md §"Group Folder Integrity".
    private const string GroupStoryIndex = "ix_group_stories_group_id_story_id";
    private const string FolderNameIndex = "ix_group_folders_group_id_parent_folder_id_name";
    private const string FolderParentForeignKey = "fk_group_folders_group_folders_parent_folder_id";
    // Cut to Postgres' 63 characters.
    private const string FiledFolderForeignKey = "fk_group_folder_group_story_group_folders_group_folders_group_";
    private const string GroupNameIndex = "ix_groups_group_name";

    /// <summary>The refusal for a name another group already holds (byte-wise, the index's
    /// comparison).</summary>
    internal static string GroupNameTakenMessage(string name) => $"A group named “{name}” already exists.";

    // ── Group CRUD ────────────────────────────────────────────────────────────────

    public async Task<int> CreateGroupAsync(CreateGroupDto dto)
    {
        if (ActiveUser.UserId is not int creatorId)
            throw new InvalidOperationException("Creating a group requires an authenticated user.");

        // Group creation makes content every user sees on /groups — the exact "abuse-prone
        // create" shape security.md's throttle rule covers.
        rateLimit.EnsureAllowed(WriteActionKind.ContentCreate, creatorId);

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new GroupValidationException(errors);

        (Rating audienceRating, Rating maxContentRating) = GroupAudienceTypeMapper.ToRatings(dto.AudienceType);

        // A taken name is a refusal, not the unique index's raw 500. `==` is
        // Postgres `=`, byte-wise — exactly ix_groups_group_name's comparison (layer2-services.md
        // §"Group Rating Waterfall" → "Group names are unique").
        string name = dto.GroupName.Trim();
        if (await writeDb.Groups.AnyAsync(g => g.GroupName == name))
            throw new GroupValidationException([GroupNameTakenMessage(name)]);

        DateTime now = DateTime.UtcNow;
        Group group = new()
        {
            CreatorId       = creatorId,
            GroupName       = name,
            Description     = dto.Description,
            AudienceRating  = audienceRating,
            MaxContentRating = maxContentRating,
            DateCreated     = now
        };
        // The creator is the first Admin member, added through the navigation so the group and its
        // admin commit in ONE SaveChanges (one implicit transaction). Two saves left an admin-less
        // group behind when the second failed.
        GroupMember creatorMembership = new()
        {
            UserId     = creatorId,
            Role       = GroupRole.Admin,
            DateJoined = now
        };
        group.GroupMembers.Add(creatorMembership);
        writeDb.Groups.Add(group);

        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, GroupNameIndex))
        {
            // A concurrent create took the name after the pre-check. Same refusal.
            throw new GroupValidationException([GroupNameTakenMessage(name)]);
        }

        // Creating a group counts as joining it (owner ruling): the creator's row IS a
        // group_members row, and the recompute (COUNT(*) FROM group_members) counts it. Without this
        // +1, create-then-leave drove GroupsJoined to −1. Post-commit, after the member row saves
        // (owner ruling; layer2-services.md §"UserStats Updates").
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.GroupsJoined), creatorId, () => writeDb.UserStats
            .Where(us => us.UserId == creatorId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.GroupsJoined, us => us.GroupsJoined + 1)));

        return group.GroupId;
    }

    public Task UpdateGroupAsync(UpdateGroupDto dto) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();
        await RequireAdminAsync(dto.GroupId, userId);

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new GroupValidationException(errors);

        // Locked until the commit, before it is read: a second save waits, then replaces all that the first stored.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM groups WHERE group_id = {dto.GroupId} FOR NO KEY UPDATE");
        Group? group = await writeDb.Groups.FirstOrDefaultAsync(g => g.GroupId == dto.GroupId);
        if (group is null) throw new KeyNotFoundException($"Group {dto.GroupId} not found.");

        (Rating audienceRating, Rating maxContentRating) = GroupAudienceTypeMapper.ToRatings(dto.AudienceType);

        // Renaming onto another group's name: the same refusal as create, instead of a raw 500. Keeping
        // its own name is not a clash.
        string name = dto.GroupName.Trim();
        if (await writeDb.Groups.AnyAsync(g => g.GroupName == name && g.GroupId != dto.GroupId))
            throw new GroupValidationException([GroupNameTakenMessage(name)]);

        group.GroupName       = name;
        group.Description     = dto.Description;
        group.AudienceRating  = audienceRating;
        group.MaxContentRating = maxContentRating;

        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, GroupNameIndex))
        {
            // A concurrent create or rename took the name after the pre-check. Same refusal.
            throw new GroupValidationException([GroupNameTakenMessage(name)]);
        }
    });

    // ── Membership ────────────────────────────────────────────────────────────────

    public async Task JoinAsync(int groupId)
    {
        int userId = ActiveUser.RequireUserId();

        // CORRECTION (WU-ParentVisibility): this check used to carry a comment claiming "the audience
        // filter is active on writeDb too." It is not — GroupAudience is declared on
        // ReadOnlyApplicationDbContext only, as this same file states correctly twice below. The false
        // comment described a control that did not exist, and it was load-bearing: a user with mature
        // content off could join an M-audience group, which then unlocked the membership-gated writes
        // (CreateGroupBlogPostAsync, AddStoryAsync) and enrolled them in NewGroupStory/NewGroupBlogPost
        // fan-out for mature content they had explicitly opted out of.
        bool groupExists = await writeDb.Groups.AnyAsync(g => g.GroupId == groupId);
        if (!groupExists) throw new KeyNotFoundException($"Group {groupId} not found.");

        // Kind (g): you cannot join what you cannot see — now actually enforced.
        await using (ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync())
        {
            if (!await GroupVisibilityGuard.IsGroupVisibleAsync(readDb, ActiveUser, groupId))
                throw new KeyNotFoundException($"Group {groupId} not found.");
        }

        // Idempotent — no-op if already a member. One declarative upsert (owner ruling): the old
        // AnyAsync-then-Add let two concurrent joins both pass the check, and the loser's insert hit
        // pk_group_members as a raw 500. The column values come from a C#-built entity so its
        // initializers stay the single source of defaults; the columns have no DB default except
        // date_joined, so all of them are listed (layer2-services.md §"Check-then-act posture").
        GroupMember member = new()
        {
            GroupId    = groupId,
            UserId     = userId,
            Role       = GroupRole.Member,
            DateJoined = DateTime.UtcNow
        };
        int inserted = await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
            INSERT INTO group_members (user_id, group_id, role, notify_for_new_story, notify_for_new_blog_post, date_joined)
            VALUES ({member.UserId}, {member.GroupId}, {(short)member.Role}, {member.NotifyForNewStory}, {member.NotifyForNewBlogPost}, {member.DateJoined})
            ON CONFLICT (user_id, group_id) DO NOTHING
            """));

        // The counter moves only for the insert that landed a row, so a concurrent double join
        // counts once (layer2-services.md §"UserStats Updates").
        if (inserted == 0) return;
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.GroupsJoined), userId, () => writeDb.UserStats
            .Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.GroupsJoined, us => us.GroupsJoined + 1)));
    }

    public async Task LeaveAsync(int groupId)
    {
        int userId = ActiveUser.RequireUserId();

        // Idempotent — no-op if not a member. Set-based, so a concurrent double leave's loser deletes
        // 0 rows instead of a 500, and only the delete that landed moves the counter.
        int deleted = await WriteTransaction.RunAsync(writeDb, () => writeDb.GroupMembers
            .Where(m => m.GroupId == groupId && m.UserId == userId)
            .ExecuteDeleteAsync());
        if (deleted == 0) return;

        // Decrement GroupsJoined counter (layer2-services.md §"UserStats Updates").
        await PostCommitCounter.MoveAsync(logger, nameof(UserStat.GroupsJoined), userId, () => writeDb.UserStats
            .Where(us => us.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(us => us.GroupsJoined, us => us.GroupsJoined - 1)));
    }

    // ── Story management ──────────────────────────────────────────────────────────

    public async Task AddStoryAsync(AddGroupStoryDto dto)
    {
        int userId = ActiveUser.RequireUserId();
        // Naming a folder files the story, which is an admin's action as in AssignStoryToFolderAsync.
        if (dto.GroupFolderId is null)
            await RequireMemberAsync(dto.GroupId, userId);
        else
            await RequireAdminAsync(dto.GroupId, userId);

        // Write context is unfiltered — loads the group and story regardless of audience rating or
        // content rating, so a member can always act on their group and any story. The tier-2 check
        // below enforces the group's MaxContentRating ceiling on the loaded story.
        Group? group = await writeDb.Groups
            .FirstOrDefaultAsync(g => g.GroupId == dto.GroupId);
        if (group is null) throw new KeyNotFoundException($"Group {dto.GroupId} not found.");

        Story? story = await writeDb.Stories
            .FirstOrDefaultAsync(s => s.StoryId == dto.StoryId);
        if (story is null) throw new KeyNotFoundException($"Story {dto.StoryId} not found.");

        // Kind (g), CONFIDENTIALITY axis only. The rating axis here belongs to the tier-2
        // MaxContentRating waterfall below, which is group policy rather than a viewer check and
        // reports its own ContentRatingExceededException (AddStory_Tier2_StoryRatingExceedsGroupMax_
        // Throws asserts that specific type — a viewer-ceiling guard would pre-empt it with a
        // not-found and lose the diagnostic). What the waterfall never asked is whether the story is
        // published at all: a Draft, PendingApproval, Rejected or taken-down story could be filed
        // into a group and its author notified via NotifyNewGroupStoryAsync.
        // Not closed for the story's own author: the guard reads the StoryStatus filter, which exempts
        // the author, so an author can still file their own unpublished story (WU-DocCorrections found
        // it). The members' 60s do not name such a story: the notification enricher drops the story
        // title for every recipient but its author while it is unpublished or taken down
        // (WU-D21Confidentiality).
        await using (ReadOnlyApplicationDbContext readDb = await ReadDbFactory.CreateDbContextAsync())
        {
            if (!await StoryVisibilityGuard.IsStoryPublishedAsync(readDb, ActiveUser, dto.StoryId))
                throw new KeyNotFoundException($"Story {dto.StoryId} not found.");
        }

        // Tier 2: group MaxContentRating ceiling.
        if (story.Rating > group.MaxContentRating)
            throw new ContentRatingExceededException(
                $"Story rating {story.Rating} exceeds this group's maximum content rating {group.MaxContentRating}.");

        // A group's stories are a set (owner ruling). This check is the fast path for the common
        // re-add; the unique index ix_group_stories_group_id_story_id is the backstop for the concurrent
        // double add that passes it (caught below). Either way an already-added story is a no-op.
        bool alreadyAdded = await writeDb.GroupStories
            .AnyAsync(gs => gs.GroupId == dto.GroupId && gs.StoryId == dto.StoryId);
        if (alreadyAdded) return;

        GroupStory groupStory = new()
        {
            GroupId      = dto.GroupId,
            StoryId      = dto.StoryId,
            AddedByUserId = userId,
            DateAdded    = DateTime.UtcNow
        };
        // Tier 3: optional folder assignment, saved with the add, so a folder that refuses the story leaves
        // it out of the group too.
        if (dto.GroupFolderId is int folderId)
            groupStory.GroupFolders.Add(await RequireFolderForStoryAsync(folderId, story.Rating, dto.GroupId));
        writeDb.GroupStories.Add(groupStory);
        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, GroupStoryIndex))
        {
            // Another request added this story between the check and the insert: the add happened,
            // once. No folder assignment and no second fan-out.
            return;
        }
        // The story or the folder was deleted after its check: the same answer as a missing one.
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_group_stories_stories_story_id"))
        {
            throw new KeyNotFoundException($"Story {dto.StoryId} not found.");
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, FiledFolderForeignKey))
        {
            throw new KeyNotFoundException($"Folder {dto.GroupFolderId} not found.");
        }

        // Notifications (best-effort post-commit) — only on a real add. Before the early returns above,
        // any member could re-add an already-added story and re-fire the whole fan-out. An authorless
        // story still notifies members; only the author's own type 25 needs an author. Both types
        // anchor on the GroupStory row (owner ruling).
        try
        {
            await notifications.NotifyNewGroupStoryAsync(
                dto.GroupId, groupStory.GroupStoryId, story.AuthorId, userId);
        }
        catch (Exception ex)
        {
            // Best-effort — notification failure must not roll back the primary action.
            logger.LogWarning(ex,
                "NewGroupStory notification failed for story {StoryId} added to group {GroupId}",
                dto.StoryId, dto.GroupId);
        }
    }

    public async Task RemoveStoryAsync(int groupStoryId)
    {
        int userId = ActiveUser.RequireUserId();

        GroupStory? gs = await writeDb.GroupStories
            .FirstOrDefaultAsync(gs => gs.GroupStoryId == groupStoryId);
        if (gs is null) throw new KeyNotFoundException($"GroupStory {groupStoryId} not found.");

        await RequireAdminAsync(gs.GroupId, userId);

        // Folder assignments cascade in the database, so one gone since is no failure.
        writeDb.GroupStories.Remove(gs);
        await writeDb.SaveChangesAsync();
    }

    // The load runs in the transaction too: a story taken out of the old folder meanwhile starts it over.
    public Task AssignStoryToFolderAsync(int groupStoryId, int groupFolderId, int? fromFolderId = null) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();

        // The group is locked before the story's folders are read: a second move waits, then goes by where the first left it.
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM groups WHERE group_id = (SELECT group_id FROM group_stories WHERE group_story_id = {groupStoryId}) FOR NO KEY UPDATE");
        GroupStory? gs = await writeDb.GroupStories
            .Include(gs => gs.Story)
            .Include(gs => gs.GroupFolders)
            .FirstOrDefaultAsync(gs => gs.GroupStoryId == groupStoryId);
        if (gs is null) throw new KeyNotFoundException($"GroupStory {groupStoryId} not found.");

        await RequireAdminAsync(gs.GroupId, userId);

        GroupFolder folder = await RequireFolderForStoryAsync(groupFolderId, gs.Story?.Rating ?? Rating.E, gs.GroupId);

        if (gs.GroupFolders.FirstOrDefault(f => f.GroupFolderId == fromFolderId && f.GroupFolderId != groupFolderId) is GroupFolder from)
            gs.GroupFolders.Remove(from);

        // Idempotent — no-op if already in this folder.
        if (gs.GroupFolders.All(f => f.GroupFolderId != groupFolderId))
            gs.GroupFolders.Add(folder);

        try
        {
            await writeDb.SaveChangesAsync();
        }
        // The folder, or the story's place in the group, was deleted after its check: the same answer
        // as a missing one.
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, FiledFolderForeignKey))
        {
            throw new KeyNotFoundException($"Folder {groupFolderId} not found.");
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation,
                                               "fk_group_folder_group_story_group_stories_group_stories_group_"))
        {
            throw new KeyNotFoundException($"GroupStory {groupStoryId} not found.");
        }
    });

    // The load runs in the transaction too: a story taken out of the folder meanwhile starts it over, and nothing is
    // left to take out.
    public Task UnassignStoryFromFolderAsync(int groupStoryId, int groupFolderId) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();

        GroupStory? gs = await writeDb.GroupStories
            .Include(gs => gs.GroupFolders.Where(f => f.GroupFolderId == groupFolderId))
            .FirstOrDefaultAsync(gs => gs.GroupStoryId == groupStoryId);
        if (gs is null) throw new KeyNotFoundException($"GroupStory {groupStoryId} not found.");

        await RequireAdminAsync(gs.GroupId, userId);

        GroupFolder? folder = gs.GroupFolders.FirstOrDefault();
        if (folder is not null)
            gs.GroupFolders.Remove(folder);

        await writeDb.SaveChangesAsync();
    });

    // ── Folder management ─────────────────────────────────────────────────────────

    // Folder rules (WU-SchemaHardening): names are validated
    // and unique among siblings byte-wise, a parent is in the same group, and a delete moves the
    // sub-folders to the top level. layer2-services.md §"Group Folder Integrity".

    public Task<int> CreateFolderAsync(CreateFolderDto dto) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();
        await RequireAdminAsync(dto.GroupId, userId);

        List<string> errors = GroupFolderValidations.NameErrors(dto.Name);

        // Validate MaxRating ≤ group cap.
        Rating groupCap = await writeDb.Groups
            .Where(g => g.GroupId == dto.GroupId)
            .Select(g => g.MaxContentRating)
            .FirstOrDefaultAsync();
        if (!Enum.IsDefined(dto.MaxRating))
            errors.Add("Choose a valid max rating for the folder.");
        else if (dto.MaxRating > groupCap)
            errors.Add($"Folder MaxRating ({dto.MaxRating}) cannot exceed the group's MaxContentRating ({groupCap}).");

        if (errors.Count > 0) throw new GroupValidationException(errors);
        string name = dto.Name.Trim();

        // The group is locked before its folders are read, so this one is last after what a delete at that moment moves up.
        await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM groups WHERE group_id = {dto.GroupId} FOR NO KEY UPDATE");

        // The parent must be a folder of this group. A nonexistent id and another group's id get the same
        // answer (the shape in RequireFolderForStoryAsync), so the response never discloses
        // that the id exists elsewhere. Before WU-SchemaHardening any id was stored unchecked.
        if (dto.ParentFolderId is int parentId
            && !await writeDb.GroupFolders.AnyAsync(f => f.GroupFolderId == parentId && f.GroupId == dto.GroupId))
            throw new KeyNotFoundException($"Folder {parentId} not found.");

        if (await SiblingNameTakenAsync(dto.GroupId, dto.ParentFolderId, name, exceptFolderId: null))
            throw new GroupValidationException([GroupFolderValidations.DuplicateName(name)]);

        // Last: above every sibling's value, which a count of them is not once an earlier folder is deleted.
        int lastSortOrder = await writeDb.GroupFolders
            .Where(f => f.GroupId == dto.GroupId && f.ParentFolderId == dto.ParentFolderId)
            .MaxAsync(f => (int?)f.SortOrder) ?? -1;

        GroupFolder folder = new()
        {
            GroupId        = dto.GroupId,
            ParentFolderId = dto.ParentFolderId,
            Name           = name,
            MaxRating      = dto.MaxRating,
            SortOrder      = lastSortOrder + 1
        };

        writeDb.GroupFolders.Add(folder);
        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, FolderNameIndex))
        {
            // A sibling was given this name after the check, by a rename, which takes no lock: the same answer as the check.
            throw new GroupValidationException([GroupFolderValidations.DuplicateName(name)]);
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, FolderParentForeignKey))
        {
            // The parent was deleted after the check: the same answer as a missing parent.
            throw new KeyNotFoundException($"Folder {dto.ParentFolderId} not found.");
        }
        return folder.GroupFolderId;
    });

    public async Task RenameFolderAsync(int groupFolderId, string newName)
    {
        int userId = ActiveUser.RequireUserId();

        GroupFolder? folder = await writeDb.GroupFolders
            .FirstOrDefaultAsync(f => f.GroupFolderId == groupFolderId);
        if (folder is null) throw new KeyNotFoundException($"Folder {groupFolderId} not found.");

        await RequireAdminAsync(folder.GroupId, userId);

        List<string> errors = GroupFolderValidations.NameErrors(newName);
        if (errors.Count > 0) throw new GroupValidationException(errors);
        string name = newName.Trim();

        // Renaming a folder to its own name changes nothing.
        if (name == folder.Name) return;

        if (await SiblingNameTakenAsync(folder.GroupId, folder.ParentFolderId, name, exceptFolderId: folder.GroupFolderId))
            throw new GroupValidationException([GroupFolderValidations.DuplicateName(name)]);

        folder.Name = name;
        try
        {
            await writeDb.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, FolderNameIndex))
        {
            throw new GroupValidationException([GroupFolderValidations.DuplicateName(name)]);
        }
    }

    public async Task DeleteFolderAsync(int groupFolderId)
    {
        int userId = ActiveUser.RequireUserId();

        var folder = await writeDb.GroupFolders
            .Where(f => f.GroupFolderId == groupFolderId)
            .Select(f => new { f.GroupId, f.Name })
            .FirstOrDefaultAsync();
        if (folder is null) throw new KeyNotFoundException($"Folder {groupFolderId} not found.");

        await RequireAdminAsync(folder.GroupId, userId);

        // The sub-folders move to the top level (the self-FK's ON DELETE SET NULL; spec §Group Tables).
        // Top-level names are unique, so a sub-folder named like an existing top-level folder would make
        // the database refuse the whole delete. Refuse it here first, naming each clash, and delete
        // nothing. Refusing rather than renaming is a default, not an owner ruling.
        async Task<(List<int> ChildIds, List<string> Collisions, int NextTopLevelSortOrder)> CheckPromotionAsync()
        {
            var children = await writeDb.GroupFolders
                .Where(f => f.ParentFolderId == groupFolderId)
                .OrderBy(f => f.SortOrder).ThenBy(f => f.GroupFolderId)
                .Select(f => new { f.GroupFolderId, f.Name })
                .ToListAsync();
            var topLevel = await writeDb.GroupFolders
                .Where(f => f.GroupId == folder.GroupId && f.ParentFolderId == null && f.GroupFolderId != groupFolderId)
                .Select(f => new { f.Name, f.SortOrder })
                .ToListAsync();
            // Ordinal: the unique index compares byte-wise.
            HashSet<string> topLevelNames = topLevel.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            List<string> collisions = children
                .Where(c => topLevelNames.Contains(c.Name))
                .Select(c => GroupFolderValidations.DeleteWouldDuplicate(folder.Name, c.Name))
                .ToList();
            return ([.. children.Select(c => c.GroupFolderId)], collisions, topLevel.Count == 0 ? 0 : topLevel.Max(f => f.SortOrder) + 1);
        }

        try
        {
            await WriteTransaction.RunAsync(writeDb, async () =>
            {
                // The group is locked before its folders are read, so this goes by the order that a move or another
                // delete at that moment leaves.
                await writeDb.Database.ExecuteSqlAsync($"SELECT 1 FROM groups WHERE group_id = {folder.GroupId} FOR NO KEY UPDATE");
                (List<int> childIds, List<string> collisions, int nextSortOrder) = await CheckPromotionAsync();
                if (collisions.Count > 0) throw new GroupValidationException(collisions);

                // Promoted sub-folders sort after the existing top-level folders, in their own order,
                // instead of tie-sorting against them.
                for (int i = 0; i < childIds.Count; i++)
                {
                    int childId = childIds[i];
                    int sortOrder = nextSortOrder + i;
                    await writeDb.GroupFolders
                        .Where(f => f.GroupFolderId == childId)
                        .ExecuteUpdateAsync(s => s.SetProperty(f => f.SortOrder, sortOrder));
                }

                // Set-based, so the database's SET NULL moves the sub-folders up after this row is gone:
                // a sub-folder that shares its deleted parent's name takes the parent's top-level name
                // without tripping the unique index. The join rows (story assignments) cascade; the
                // stories stay in the group. A 0-row delete is a lost race with another delete.
                int deleted = await writeDb.GroupFolders
                    .Where(f => f.GroupFolderId == groupFolderId)
                    .ExecuteDeleteAsync();
                if (deleted == 0) throw new KeyNotFoundException($"Folder {groupFolderId} not found.");
            });
        }
        catch (Exception ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, FolderNameIndex))
        {
            // A top-level folder was given a promoted sub-folder's name after the check, by a rename. The
            // transaction rolled back; answer as the check would have.
            (_, List<string> late, _) = await CheckPromotionAsync();
            throw new GroupValidationException(late.Count > 0 ? late : [GroupFolderValidations.DeleteWouldDuplicateAny(folder.Name)]);
        }
    }

    // The load runs in the transaction too: the renumbering names every sibling it read, so one deleted meanwhile
    // starts it over.
    public Task SwapFoldersAsync(int upperFolderId, int lowerFolderId) => WriteTransaction.RunAsync(writeDb, async () =>
    {
        int userId = ActiveUser.RequireUserId();

        // The group is locked before its folders are read: a second move waits, then goes by the order the first left.
        await writeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM groups WHERE group_id = (SELECT group_id FROM group_folders WHERE group_folder_id = {upperFolderId}) FOR NO KEY UPDATE");
        var folder = await writeDb.GroupFolders
            .Where(f => f.GroupFolderId == upperFolderId)
            .Select(f => new { f.GroupId, f.ParentFolderId })
            .FirstOrDefaultAsync();
        if (folder is null) throw new KeyNotFoundException($"Folder {upperFolderId} not found.");

        await RequireAdminAsync(folder.GroupId, userId);

        // In the order BuildFolderTreeAsync lists them.
        List<GroupFolder> siblings = await writeDb.GroupFolders
            .Where(f => f.GroupId == folder.GroupId && f.ParentFolderId == folder.ParentFolderId)
            .OrderBy(f => f.SortOrder).ThenBy(f => f.GroupFolderId)
            .ToListAsync();
        int lower = siblings.FindIndex(f => f.GroupFolderId == lowerFolderId);
        // The pair was picked from an order that no longer holds, so the admin picks again.
        if (lower < 1 || siblings[lower - 1].GroupFolderId != upperFolderId)
            throw new GroupValidationException(
                ["The folders were changed after this list loaded, so nothing was moved. Move the folder again from the updated list."]);

        // Renumbered whole, so two siblings that hold one value change places too.
        (siblings[lower - 1], siblings[lower]) = (siblings[lower], siblings[lower - 1]);
        for (int i = 0; i < siblings.Count; i++)
            siblings[i].SortOrder = i;
        await writeDb.SaveChangesAsync();
    });

    // ── Private helpers ───────────────────────────────────────────────────────────

    /// <summary>
    /// True when a sibling of the proposed folder already has <paramref name="name"/>: same group, same
    /// parent (null = the top level, which EF's null semantics compare as equal). <c>==</c> translates to
    /// Postgres <c>=</c>, the byte-wise comparison the unique index makes, so the check and the index
    /// agree exactly.
    /// </summary>
    private Task<bool> SiblingNameTakenAsync(int groupId, int? parentFolderId, string name, int? exceptFolderId) =>
        writeDb.GroupFolders.AnyAsync(f => f.GroupId == groupId
                                           && f.ParentFolderId == parentFolderId
                                           && f.Name == name
                                           && f.GroupFolderId != exceptFolderId);

    private async Task RequireMemberAsync(int groupId, int userId)
    {
        bool isMember = await writeDb.GroupMembers
            .AnyAsync(m => m.GroupId == groupId && m.UserId == userId);
        if (!isMember)
            throw new UnauthorizedAccessException("You must be a member of this group.");
    }

    private async Task RequireAdminAsync(int groupId, int userId)
    {
        GroupRole? role = await writeDb.GroupMembers
            .Where(m => m.GroupId == groupId && m.UserId == userId)
            .Select(m => (GroupRole?)m.Role)
            .FirstOrDefaultAsync();

        if (role is not GroupRole.Admin)
            throw new UnauthorizedAccessException("You must be an Admin of this group.");
    }

    /// <summary>The folder, once it is known to take a story of this rating; throws the refusal otherwise.</summary>
    private async Task<GroupFolder> RequireFolderForStoryAsync(int groupFolderId, Rating storyRating, int expectedGroupId)
    {
        GroupFolder? folder = await writeDb.GroupFolders
            .FirstOrDefaultAsync(f => f.GroupFolderId == groupFolderId);
        if (folder is null) throw new KeyNotFoundException($"Folder {groupFolderId} not found.");

        // A folder id from a DIFFERENT group must be rejected exactly like a
        // nonexistent one — same exception, same message shape — so the response never discloses
        // whether the id exists in another group. Without this, an admin of Group A could file
        // Group A's story into Group B's folder just by knowing/guessing its id (2026-07-24).
        if (folder.GroupId != expectedGroupId)
            throw new KeyNotFoundException($"Folder {groupFolderId} not found.");

        // Tier 3: folder MaxRating ceiling.
        if (storyRating > folder.MaxRating)
            throw new ContentRatingExceededException(
                $"Story rating {storyRating} exceeds folder MaxRating {folder.MaxRating}.");

        return folder;
    }
}
