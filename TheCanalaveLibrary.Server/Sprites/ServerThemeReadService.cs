using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Returns the seeded theme list for the Appearance settings control (WU30).
/// Themes are small and change only via migrations, so the full list is projected in one query.
/// </summary>
public class ServerThemeReadService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory) : IThemeReadService
{
    public async Task<IReadOnlyList<ThemeDto>> GetThemesAsync()
    {
        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        return await readDb.Themes
            .OrderBy(t => t.ThemeId)
            .Select(t => new ThemeDto(t.ThemeId, t.Name, t.Slug))
            .ToListAsync();
    }
}
