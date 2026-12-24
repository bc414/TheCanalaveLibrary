namespace TheCanalaveLibrary.Core;

/// <summary>
/// Full display DTO for the group page (<c>/group/{GroupId}/{*Slug}</c>).
/// <see cref="CreatorDisplayName"/> is nullable (creator may be deleted — SET NULL on User delete).
/// <see cref="FolderTree"/> is the root-level folders; each folder carries its own nested children.
/// <see cref="Stories"/> carries the group's stories, each with its <see cref="GroupStoryDto.GroupStoryId"/>,
/// for every viewer (only the group/folder write actions are gated). Another author's unpublished story and
/// a taken-down one are left out, here and in the folders; one that only the viewer's mature setting hides
/// is not, for the page's count line.
/// <see cref="AdminCount"/> is how many members hold <see cref="GroupRole.Admin"/>: 0 is the admin-less
/// waiting state (owner ruling) that shows a moderator the rescue panel, and 1 makes that
/// admin's Leave warn first (WU-UserDeletion, 2026-10-13).
/// </summary>
public record GroupDetailDto(
    int GroupId,
    string GroupName,
    string? Description,
    GroupAudienceType AudienceType,
    Rating MaxContentRating,
    int? CreatorId,
    string? CreatorDisplayName,
    int MemberCount,
    DateTime DateCreated,
    IReadOnlyList<GroupFolderDto> FolderTree,
    IReadOnlyList<GroupStoryDto> Stories,
    int AdminCount);
