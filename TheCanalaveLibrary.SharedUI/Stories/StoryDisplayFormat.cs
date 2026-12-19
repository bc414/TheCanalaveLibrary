using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// The single source for story display formatting — word-count string, status label, rating
/// label. Replaces the switch tables formerly triplicated across
/// StoryCard/StoryDesktop/StoryMobile; the badge CLASS half of those tables already lives in
/// <see cref="StatusBadges"/> (labels here, tint recipes there).
/// </summary>
public static class StoryDisplayFormat
{
    public static string WordCount(int wordCount) => wordCount switch
    {
        < 1_000   => $"{wordCount} words",
        // 999,500 and up round to 1000K under F0, so they read in millions.
        < 999_500 => $"{wordCount / 1000.0:F0}K words",
        _         => $"{wordCount / 1_000_000.0:F1}M words"
    };

    public static string StatusLabel(StoryStatusEnum status) => status switch
    {
        StoryStatusEnum.Draft           => "Draft",
        StoryStatusEnum.PendingApproval => "Pending Approval",
        StoryStatusEnum.InProgress      => "In Progress",
        StoryStatusEnum.Completed       => "Complete",
        StoryStatusEnum.OnHiatus        => "On Hiatus",
        StoryStatusEnum.Cancelled       => "Cancelled",
        StoryStatusEnum.Rewriting       => "Rewriting",
        StoryStatusEnum.OpenBeta        => "Open Beta",
        StoryStatusEnum.Rejected        => "Rejected",
        _                               => "Unknown"
    };

    public static string RatingLabel(Rating rating) => rating switch
    {
        Rating.E => "Everyone",
        Rating.T => "Teen",
        Rating.M => "Mature",
        _        => "Unknown"
    };
}
