namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the Groups service contract. Inherits the read interface (CQRS-lite).
/// <para>
/// <b>Membership:</b> open join, permanent — no kicking (settled WU32).
/// <b>Roles:</b> Member and Admin only. Creator is auto-added as Admin on group creation.
/// Admin-gated methods throw <see cref="UnauthorizedAccessException"/> for non-admins.
/// </para>
/// <para>
/// <b>Content-rating waterfall</b> on <see cref="AddStoryAsync"/> — see
/// <c>layer2-services.md</c> §"Group Rating Waterfall".
/// </para>
/// </summary>
public interface IGroupWriteService : IGroupReadService
{
    // ── Group CRUD ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a new group. The caller is automatically added as an Admin member, and the creator's
    /// <c>UserStats.GroupsJoined</c> moves +1 — creating counts as joining (owner ruling).
    /// <c>CreatorId</c> is server-stamped from <see cref="IActiveUserContext.UserId"/>.
    /// </summary>
    /// <returns>The new <c>GroupId</c>.</returns>
    /// <exception cref="GroupValidationException">Name/description validation fails.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task<int> CreateGroupAsync(CreateGroupDto dto);

    /// <summary>
    /// Updates an existing group's name, description, and audience type. Admin-only.
    /// </summary>
    /// <exception cref="GroupValidationException">Validation fails.</exception>
    /// <exception cref="KeyNotFoundException">Group not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin of this group.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task UpdateGroupAsync(UpdateGroupDto dto);

    // ── Membership ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Adds the current user to the group as a Member. Idempotent — no-op when already a member,
    /// including under a concurrent double join (an <c>ON CONFLICT DO NOTHING</c> insert; the
    /// <c>GroupsJoined</c> +1 runs only for the insert that landed — owner ruling).
    /// Only callable if the group is visible to the current user (audience filter).
    /// </summary>
    /// <exception cref="KeyNotFoundException">Group not found (or not visible to current user).</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task JoinAsync(int groupId);

    /// <summary>
    /// Removes the current user from the group. Idempotent — no-op when not a member. The last admin may
    /// leave: the group then waits admin-less until a site moderator assigns one (owner ruling
    /// — <c>IModerationWriteService.AssignGroupAdminAsync</c>); nothing here auto-promotes. The group
    /// page warns the sole admin first.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Group not found.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task LeaveAsync(int groupId);

    // ── Story management ──────────────────────────────────────────────────────────

    /// <summary>
    /// Adds a story to the group (member action; admin-only when <c>dto.GroupFolderId</c> is set, since
    /// that files the story too). Enforces the content-rating waterfall:
    /// tier 2 (<c>story.Rating &gt; group.MaxContentRating</c>) and optionally tier 3
    /// (<c>story.Rating &gt; folder.MaxRating</c>) when <c>dto.GroupFolderId</c> is set. Idempotent: a
    /// group's stories are a set (unique <c>(GroupId, StoryId)</c>, owner ruling), so adding a story
    /// already in the group, including a concurrent double add, does nothing (no folder assignment, no
    /// notification).
    /// </summary>
    /// <exception cref="ContentRatingExceededException">Story rating exceeds group or folder ceiling.</exception>
    /// <exception cref="KeyNotFoundException">Group, story, or folder not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not a member of this group or, with a
    /// folder named, not an Admin of it.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task AddStoryAsync(AddGroupStoryDto dto);

    /// <summary>
    /// Removes a <see cref="GroupStory"/> from the group. Admin-only.
    /// Also removes any folder assignments for the story.
    /// </summary>
    /// <exception cref="KeyNotFoundException">GroupStory not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin of this group.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task RemoveStoryAsync(int groupStoryId);

    /// <summary>
    /// Assigns an existing <see cref="GroupStory"/> to a folder within the same group (admin), and in the same
    /// save takes it out of <paramref name="fromFolderId"/> when one is given and it is still there.
    /// Validates <c>folder.MaxRating ≥ story.Rating</c>.
    /// </summary>
    /// <exception cref="ContentRatingExceededException">Story rating exceeds folder ceiling.</exception>
    /// <exception cref="KeyNotFoundException">GroupStory or folder not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin of this group.</exception>
    Task AssignStoryToFolderAsync(int groupStoryId, int groupFolderId, int? fromFolderId = null);

    /// <summary>Removes a <see cref="GroupStory"/> from a folder (admin). Does not remove the story from the group.</summary>
    /// <exception cref="KeyNotFoundException">GroupStory or folder not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin of this group.</exception>
    Task UnassignStoryFromFolderAsync(int groupStoryId, int groupFolderId);

    // ── Folder management (admin-only) ────────────────────────────────────────────

    /// <summary>
    /// Creates a new folder in the group, last among its siblings. Admin-only. <c>dto.MaxRating</c> must be ≤ the group's
    /// <see cref="Group.MaxContentRating"/>. The trimmed name is required, at most
    /// <see cref="GroupConstants.MaxFolderNameLength"/> characters, and unique among its siblings (same
    /// parent; the top level is one sibling set), compared byte-wise. A <c>dto.ParentFolderId</c> must
    /// name a folder in the same group. Rules: <c>layer2-services.md</c> §"Group Folder Integrity".
    /// </summary>
    /// <exception cref="GroupValidationException">Name missing, too long or taken; or MaxRating exceeds the group cap.</exception>
    /// <exception cref="KeyNotFoundException">The parent folder does not exist or belongs to another group
    /// (one answer for both, so the response never discloses another group's folder).</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin.</exception>
    /// <exception cref="InvalidOperationException">Caller is not authenticated.</exception>
    Task<int> CreateFolderAsync(CreateFolderDto dto);

    /// <summary>Renames a folder (admin). The same name rules as create; renaming a folder to its own
    /// name is a no-op.</summary>
    /// <exception cref="GroupValidationException">Name missing, too long or taken by a sibling.</exception>
    /// <exception cref="KeyNotFoundException">Folder not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin.</exception>
    Task RenameFolderAsync(int groupFolderId, string newName);

    /// <summary>
    /// Hard-deletes a folder (admin). Its sub-folders move to the top level, after the existing top-level
    /// folders and in their own order. Stories stay in the group; only their assignments to this folder
    /// go. Refused, with nothing deleted, when a sub-folder's name equals an existing top-level name.
    /// </summary>
    /// <exception cref="GroupValidationException">A sub-folder would duplicate a top-level folder's name.</exception>
    /// <exception cref="KeyNotFoundException">Folder not found.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin.</exception>
    Task DeleteFolderAsync(int groupFolderId);

    /// <summary>
    /// Exchanges the places of two sibling folders, one listed right below the other (admin). The caller
    /// names only the pair, never the order values its page holds, which another admin's move may have
    /// changed since.
    /// </summary>
    /// <exception cref="GroupValidationException">The pair no longer stands so; nothing is moved.</exception>
    /// <exception cref="KeyNotFoundException">The upper folder does not exist.</exception>
    /// <exception cref="UnauthorizedAccessException">Caller is not an Admin.</exception>
    Task SwapFoldersAsync(int upperFolderId, int lowerFolderId);
}
