using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// Data required to create a new <see cref="Group"/>.
/// <see cref="AudienceType"/> drives the <c>(AudienceRating, MaxContentRating)</c> pair via
/// <see cref="GroupAudienceTypeMapper.ToRatings"/> — not stored directly.
/// <c>CreatorId</c> is server-stamped from <see cref="IActiveUserContext.UserId"/>; absent here.
/// <see cref="Description"/> is plain text, stored as typed.
/// </summary>
public class CreateGroupDto
{
    [Required]
    [MaxLength(GroupConstants.MaxGroupNameLength)]
    public string GroupName { get; set; } = string.Empty;

    [MaxLength(GroupConstants.MaxDescriptionLength)]
    public string? Description { get; set; }

    public GroupAudienceType AudienceType { get; set; } = GroupAudienceType.Standard;
}

public static class CreateGroupDtoValidations
{
    /// <summary>Returns validation errors, or an empty list when valid.</summary>
    public static List<string> CanSave(this CreateGroupDto dto) =>
        GroupErrors(dto.GroupName, dto.Description, dto.AudienceType);

    /// <summary>The checks both group DTOs' <c>CanSave</c> run.</summary>
    internal static List<string> GroupErrors(string groupName, string? description, GroupAudienceType audienceType)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(groupName))
            errors.Add("Group name must not be empty.");
        else if (groupName.Trim().Length > GroupConstants.MaxGroupNameLength)
            errors.Add($"Group name must be {GroupConstants.MaxGroupNameLength} characters or fewer.");
        if (description is { Length: > GroupConstants.MaxDescriptionLength })
            errors.Add($"Description must be {GroupConstants.MaxDescriptionLength} characters or fewer.");
        if (!Enum.IsDefined(audienceType))
            errors.Add("Choose a valid audience type.");
        return errors;
    }
}
