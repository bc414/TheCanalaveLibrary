namespace TheCanalaveLibrary.Core;

/// <summary>
/// The catalog of <see cref="SiteSetting"/> keys: each key constant is paired with its default so
/// the EF seed (<c>SiteSettingsConfigurations</c>) and the read-service fallback reference the
/// same value — one source of truth; a missing or unparseable row degrades to the default
/// instead of throwing. Add a key here + its <see cref="All"/> entry when a feature mints a new knob.
/// </summary>
public static class SiteSettingKeys
{
    // ── Community Spotlight (WU-Spotlight) ─────────

    /// <summary>Days per booking block on the spotlight calendar grid.</summary>
    public const string SpotlightBlockDurationDays = "Spotlight.BlockDurationDays";
    public const int SpotlightBlockDurationDaysDefault = 7;

    /// <summary>Concurrent homepage spotlight positions (block capacity). Mod-set now; the
    /// activity/cost-scaled formula is deferred with the donation pipeline.</summary>
    public const string SpotlightPositionCount = "Spotlight.PositionCount";
    public const int SpotlightPositionCountDefault = 3;

    /// <summary>Days after a spotlight ends (and before one starts) during which the same story
    /// cannot be spotlighted again.</summary>
    public const string SpotlightCooldownDays = "Spotlight.CooldownDays";
    public const int SpotlightCooldownDaysDefault = 90;

    /// <summary>How far ahead (days from now) a slot holder may book a block.</summary>
    public const string SpotlightBookingHorizonDays = "Spotlight.BookingHorizonDays";
    public const int SpotlightBookingHorizonDaysDefault = 60;

    /// <summary>Maximum slot grants per calendar (UTC) month — models "donations are capped for
    /// the month by actual site costs, so slots stay meaningful and proportional."</summary>
    public const string SpotlightMonthlyGrantCap = "Spotlight.MonthlyGrantCap";
    public const int SpotlightMonthlyGrantCapDefault = 12;

    // ── Fanonization (WU-TagFanon) ─────────────────────────────────

    /// <summary>Minimum distinct-author reach for a custom-name group to appear on the /fanon
    /// dashboard. Applies identically to public and moderator views — a group not significant
    /// enough for the community is not significant for moderators either.</summary>
    public const string FanonMinAuthorReach = "Fanon.MinAuthorReach";
    public const int FanonMinAuthorReachDefault = 2;

    /// <summary>The settings <c>/mod/spotlight</c> edits, in the order it shows them. The day ceilings keep
    /// the booking dates in range; the position ceiling bounds what the homepage loads.</summary>
    public static readonly IReadOnlyList<SiteSettingDefinition> Spotlight =
    [
        new(SpotlightBlockDurationDays, "Block duration (days)", SpotlightBlockDurationDaysDefault, 1, 365),
        new(SpotlightPositionCount, "Homepage positions", SpotlightPositionCountDefault, 1, 50),
        new(SpotlightCooldownDays, "Story cooldown (days)", SpotlightCooldownDaysDefault, 0, 3650),
        new(SpotlightBookingHorizonDays, "Booking horizon (days)", SpotlightBookingHorizonDaysDefault, 1, 365),
        new(SpotlightMonthlyGrantCap, "Monthly grant cap", SpotlightMonthlyGrantCapDefault, 0, 1000),
    ];

    /// <summary>Every setting: the EF <c>HasData</c> seed, the values the write service accepts and the
    /// column's CHECK.</summary>
    public static readonly IReadOnlyList<SiteSettingDefinition> All =
    [
        .. Spotlight,
        new(FanonMinAuthorReach, "Minimum author reach", FanonMinAuthorReachDefault, 1, 1000),
    ];
}
