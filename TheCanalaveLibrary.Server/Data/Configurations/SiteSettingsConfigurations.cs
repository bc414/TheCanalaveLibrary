using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server.Data.Configurations;

/// <summary>
/// SiteSettings cross-cutting cluster — DB-backed mod-editable runtime knobs. Seeded from
/// <see cref="SiteSettingKeys.All"/> so the defaults live in exactly one place (Core), shared
/// with the read-service fallback. See <c>layer2-services.md</c> §"Site Settings".
/// </summary>
public sealed class SiteSettingConfiguration : IEntityTypeConfiguration<SiteSetting>
{
    public void Configure(EntityTypeBuilder<SiteSetting> builder)
    {
        builder.HasData(SiteSettingKeys.All.Select(s => new { SettingKey = s.Key, Value = s.Default.ToString() }));

        // Each setting's value stays inside its own range, the one the write service refuses past.
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_site_settings_value",
            "CASE setting_key"
            + string.Concat(SiteSettingKeys.All.Select(s => $" WHEN '{s.Key}' THEN value::int BETWEEN {s.Min} AND {s.Max}"))
            + " END"));
    }
}
