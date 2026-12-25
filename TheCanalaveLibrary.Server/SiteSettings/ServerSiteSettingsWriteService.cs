using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server write implementation for the SiteSettings cluster. Mod-gating is enforced here with the
/// shared <c>ActiveUser.RequireModerator()</c> guard (anonymous → 401, non-moderator → 403) — mod-page
/// <c>[Authorize]</c> attributes are affordance, not the gate.
/// </summary>
public class ServerSiteSettingsWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser)
    : ServerSiteSettingsReadService(readDbFactory), ISiteSettingsWriteService
{
    public async Task SetIntsAsync(Dictionary<string, int> values)
    {
        activeUser.RequireModerator();

        // A key outside the catalog would store a row nothing reads, or overrun the key's column.
        if (values.Keys.Except(SiteSettingKeys.All.Select(s => s.Key)).Any())
            throw new SiteSettingValidationException(["That site setting doesn't exist."]);
        List<string> errors = [.. SiteSettingKeys.All.Where(s => values.ContainsKey(s.Key))
            .Select(s => s.RangeError(values[s.Key])).OfType<string>()];
        if (errors.Count > 0) throw new SiteSettingValidationException(errors);

        // Every value sent is written, also one that stands as sent, so of two saves at once the later is stored
        // whole; by key, so that two never deadlock.
        await WriteTransaction.RunAsync(writeDb, () => writeDb.Database.ExecuteSqlAsync($"""
            INSERT INTO site_settings (setting_key, value)
            SELECT setting_key, value::text FROM unnest({values.Keys.ToArray()}, {values.Values.ToArray()}) AS sent (setting_key, value)
            ORDER BY setting_key
            ON CONFLICT (setting_key) DO UPDATE SET value = EXCLUDED.value
            """));
    }
}
