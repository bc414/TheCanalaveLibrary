using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// One character on the story form. What belongs to it is held by the row itself, never by its place, which changes when
/// another is taken off, nor by its tag, which several rows may share.
/// </summary>
public sealed class StoryCharacterRow(TagChipDto chip, StoryCharacterDto dto)
{
    /// <summary>No other row holds the same one: the tag selector tells the rows of one species apart by it, and a read
    /// answers a repeated species with one chip.</summary>
    public TagChipDto Chip { get; set; } = chip.Copy();

    public StoryCharacterDto Dto { get; set; } = dto;

    /// <summary>Picked as a member of the pairing being made.</summary>
    public bool IsPicked { get; set; }

    public string Name => Dto.CustomName is { Length: > 0 } name ? name : Chip.TagName;
}
