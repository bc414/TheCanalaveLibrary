using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// Data required to update an existing <see cref="Group"/>. Admin-only; the write service enforces
/// the ownership check. <see cref="AudienceType"/> drives the rating pair via
/// <see cref="GroupAudienceTypeMapper.ToRatings"/>. <see cref="Description"/> is plain text, stored as typed.
/// </summary>
public class UpdateGroupDto
{
    public int GroupId { get; set; }

    [Required]
    [MaxLength(GroupConstants.MaxGroupNameLength)]
    public string GroupName { get; set; } = string.Empty;

    [MaxLength(GroupConstants.MaxDescriptionLength)]
    public string? Description { get; set; }

    public GroupAudienceType AudienceType { get; set; }
}

public static class UpdateGroupDtoValidations
{
    /// <summary>Returns validation errors, or an empty list when valid.</summary>
    public static List<string> CanSave(this UpdateGroupDto dto) =>
        CreateGroupDtoValidations.GroupErrors(dto.GroupName, dto.Description, dto.AudienceType);
}
