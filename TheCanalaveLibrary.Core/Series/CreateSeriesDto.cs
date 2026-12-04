using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// Data required to create a new <see cref="Series"/>. <c>AuthorId</c> is server-stamped from
/// <see cref="IActiveUserContext.UserId"/>; absent here. <see cref="Description"/> is sanitized
/// server-side before persisting (layer2-services.md §"User HTML Is Sanitized Once, On Save").
/// </summary>
public class CreateSeriesDto
{
    [Required]
    [MaxLength(SeriesConstants.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(SeriesConstants.MaxDescriptionLength)]
    public string? Description { get; set; }
}

public static class CreateSeriesDtoValidations
{
    /// <summary>Returns validation errors, or an empty list when valid.</summary>
    public static List<string> CanSave(this CreateSeriesDto dto) =>
        NameAndDescriptionErrors(dto.Name, dto.Description);

    /// <summary>The name and description checks both series DTOs' <c>CanSave</c> run.</summary>
    internal static List<string> NameAndDescriptionErrors(string name, string? description)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(name))
            errors.Add("Series name must not be empty.");
        else if (name.Trim().Length > SeriesConstants.MaxNameLength)
            errors.Add($"Series name must be {SeriesConstants.MaxNameLength} characters or fewer.");
        if (description is { Length: > SeriesConstants.MaxDescriptionLength })
            errors.Add($"Description must be {SeriesConstants.MaxDescriptionLength} characters or fewer.");
        return errors;
    }
}
