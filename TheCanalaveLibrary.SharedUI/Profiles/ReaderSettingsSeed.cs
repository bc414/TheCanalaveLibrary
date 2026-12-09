using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>The listing pages' read of the viewer's reader settings, the source of their seeds.</summary>
public static class ReaderSettingsSeed
{
    /// <summary>
    /// The signed-in viewer's reader settings, or null: for an anonymous viewer (the WASM settings
    /// read requires auth), and after a Warning when the read fails (a WASM tab whose cookie expired
    /// after prerender answers 401). A preference must never take down the page around it, so the
    /// page keeps its defaults.
    /// </summary>
    public static async Task<ReaderSettingsDto?> GetViewerReaderSettingsAsync(
        this IUserSettingsService settings, int? viewerId, ILogger logger)
    {
        if (viewerId is null) return null;
        try
        {
            return (await settings.GetMySettingsAsync()).Reader;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Reader settings read failed for viewer {UserId} — keeping the defaults", viewerId);
            return null;
        }
    }
}
