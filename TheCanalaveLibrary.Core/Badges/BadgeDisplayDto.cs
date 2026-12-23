namespace TheCanalaveLibrary.Core;

/// <summary>
/// What the badge settings form saves. It names the badges it hides as well as those it shows, so that one
/// earned since the page was opened, which is in neither list, is not taken for hidden.
/// </summary>
/// <param name="OrderedVisibleKeys">The badges to show, in display order.</param>
/// <param name="HiddenKeys">The badges to hide.</param>
public record BadgeDisplayDto(IReadOnlyList<string> OrderedVisibleKeys, IReadOnlyList<string> HiddenKeys);
