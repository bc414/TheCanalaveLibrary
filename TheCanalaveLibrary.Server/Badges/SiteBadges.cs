using System.Linq.Expressions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Catalogue key constants. No-tiers model (WU-StatBadgeProducers, 2026-07-30 —
/// supersedes WU36's Bronze/Silver tiers, which had no design provenance). A badge is earned at ≥1 and
/// displays its <c>UserBadge.EarnedCount</c> — there is no silver/bronze split.
/// </summary>
public static class SiteBadges
{
    public const string Patron = "Patron";

    /// <summary>Auto-awarded at ≥1 reader confirming a recommendation was genuinely helpful.</summary>
    public const string Recommender = "Recommender";

    /// <summary>Auto-awarded at ≥1 accepted <c>StoryAcknowledgment</c> credit (role Beta Reader).</summary>
    public const string BetaReader = "BetaReader";

    public const string Architect = "Architect";
    public const string Artist = "Artist";

    /// <summary>
    /// Counter-backed badge key → the <c>user_stats</c> column its <c>UserBadge.EarnedCount</c> mirrors.
    /// The single source for its readers: the award, <c>UserStatRecalculator</c>'s badge sync and the display
    /// filter (<see cref="CounterBackedKeys"/>). Patron/Architect/Artist are manual grants — the grant
    /// row is the fact, with no counter behind it — and are deliberately absent (owner ruling).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> CounterColumnByBadge = new Dictionary<string, string>
    {
        [Recommender] = "recommendation_successes_earned",
        [BetaReader] = "acknowledged_as_beta_reader_count",
    };

    /// <summary>
    /// The keys of <see cref="CounterColumnByBadge"/>, as an array EF translates to <c>= ANY</c>.
    /// Display projections drop a counter-backed badge whose <c>EarnedCount</c> is 0 — under the
    /// no-tiers model a badge is a number, and 0 is incoherent — while a manual grant
    /// (<c>EarnedCount = 0</c> by design) always shows. The recalc never deletes the row (owner ruling: hide at
    /// display, keep the row as a diagnostic), and the owner's curation read still returns it.
    /// </summary>
    public static readonly string[] CounterBackedKeys = [.. CounterColumnByBadge.Keys];

    /// <summary>
    /// The one display predicate every <c>UserCardBadgeDto</c> projection applies, as
    /// <c>UserBadges.AsQueryable().Where(SiteBadges.IsDisplayed)</c>: curated visible
    /// (<c>DisplayOrder &gt; 0</c>), and not a zero-count counter-backed badge (owner ruling). EF
    /// inlines the expression and translates the key test to <c>= ANY</c>. A shared expression, not a
    /// lambda re-typed at each site, so the display sites cannot drift apart (WU-CounterSymmetry
    /// review fixes).
    /// </summary>
    public static readonly Expression<Func<UserBadge, bool>> IsDisplayed =
        ub => ub.DisplayOrder > 0 && (ub.EarnedCount > 0 || !CounterBackedKeys.Contains(ub.BadgeKey));

    /// <summary>
    /// The one <c>UserCardBadgeDto</c> projection, applied after <see cref="IsDisplayed"/> and the
    /// <c>DisplayOrder</c> sort, so every card, nested ones included, shows a badge the same way.
    /// </summary>
    internal static readonly Expression<Func<UserBadge, UserCardBadgeDto>> ToCardBadge =
        ub => new UserCardBadgeDto(ub.BadgeKeyNavigation.IconBaseUrl, ub.BadgeKeyNavigation.DisplayName, ub.EarnedCount);
}
