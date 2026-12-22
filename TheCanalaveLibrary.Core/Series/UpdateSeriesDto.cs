using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// Data required to update an existing <see cref="Series"/>. Owner-only; the write service enforces
/// <c>Series.AuthorId == ActiveUser.UserId</c>. <see cref="Description"/> is plain text, stored as typed.
/// </summary>
public class UpdateSeriesDto
{
    public int SeriesId { get; set; }

    [Required]
    [MaxLength(SeriesConstants.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(SeriesConstants.MaxDescriptionLength)]
    public string? Description { get; set; }
}

public static class UpdateSeriesDtoValidations
{
    /// <summary>Returns validation errors, or an empty list when valid.</summary>
    public static List<string> CanSave(this UpdateSeriesDto dto) =>
        CreateSeriesDtoValidations.NameAndDescriptionErrors(dto.Name, dto.Description);
}
