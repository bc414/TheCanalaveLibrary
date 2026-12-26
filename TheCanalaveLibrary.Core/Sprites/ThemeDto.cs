namespace TheCanalaveLibrary.Core;

/// <summary>
/// Render-ready theme record for the Appearance settings control.
/// <see cref="ThemeId"/> is the FK stored on <see cref="User.ThemeId"/>; <see cref="Name"/> is
/// the display label in the theme <c>&lt;select&gt;</c>; <see cref="Slug"/> is what the sprites
/// go by once the choice is saved (<see cref="ThemeContext"/>).
/// </summary>
public record ThemeDto(int ThemeId, string Name, string Slug);
