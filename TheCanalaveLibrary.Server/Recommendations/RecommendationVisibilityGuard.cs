using Microsoft.EntityFrameworkCore;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Shared recommendation-visibility predicate, for the writes that name a recommendation by its id alone
/// (a like, a report) — conditionality kind (g) (<c>identity-and-authorization.md</c>
/// §"Parent-visibility guards"). The rule is that of the story's list
/// (<see cref="ServerRecommendationReadService.GetForStoryAsync"/>): the story is visible, and the
/// recommendation is Approved or the viewer is its recommender or the story's author. A hidden, a
/// taken-down and an absent one all answer false (non-disclosure).
/// </summary>
public static class RecommendationVisibilityGuard
{
    /// <param name="liftTakedown">The report submission's alone, on the recommendation and on its story.</param>
    public static async Task<bool> IsRecommendationVisibleAsync(
        ReadOnlyApplicationDbContext readDb, IActiveUserContext viewer, int recommendationId, bool liftTakedown = false)
    {
        string[] lifted = liftTakedown ? ["IsTakenDown"] : []; // elevated read: only when asked for

        var rec = await readDb.Recommendations.IgnoreQueryFilters(lifted)
            .Where(r => r.RecommendationId == recommendationId)
            .Select(r => new { r.StoryId, r.StatusId, r.RecommenderId })
            .FirstOrDefaultAsync();

        if (rec is null || !await StoryVisibilityGuard.IsStoryVisibleAsync(readDb, viewer, rec.StoryId, liftTakedown))
            return false;

        return rec.StatusId == (short)RecommendationStatusEnum.Approved
            || (viewer.UserId is int uid && (rec.RecommenderId == uid
                || await readDb.Stories
                    .IgnoreQueryFilters(["ContentRating", .. lifted]) // elevated read: ownership probe; the story passed above
                    .AnyAsync(s => s.StoryId == rec.StoryId && s.AuthorId == uid)));
    }
}
