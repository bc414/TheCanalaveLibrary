using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// The "warm" table. Contains projection data needed for displaying
/// stories in lists (search results, author pages, etc.).
/// This is a 1-to-1 vertical partition from Story.
/// </summary>
public class StoryListing
{
    [Key]
    [ForeignKey("Story")]
    public int StoryId { get; set; }

    // --- "Warm" Properties (for Projections) ---

    [Required]
    [MaxLength(StoryValidations.MaxTitleLength)]
    public string StoryTitle { get; set; } = null!;

    [MaxLength(StoryValidations.MaxShortDescriptionLength)]
    public string? ShortDescription { get; set; }

    [MaxLength(512)] public string? CoverArtRelativeUrl { get; set; }

    // --- Navigation Property ---
    public virtual Core.Story Story { get; set; } = null!;
}