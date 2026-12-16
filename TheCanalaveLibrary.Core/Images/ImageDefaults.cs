namespace TheCanalaveLibrary.Core;

/// <summary>
/// In-page placeholder images, declared once so the server projections and the SharedUI
/// components that fall back to them cannot drift apart (compare <see cref="SeoDefaults"/>).
/// </summary>
public static class ImageDefaults
{
    /// <summary>The avatar shown for a user with no profile picture, or one that fails to load.</summary>
    public const string AvatarUrl = "/img/default-avatar.svg";
}
