using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Minimal in-memory fakes shared by the tier's page and component tests. All methods not needed
/// for the specific tests return empty/null defaults; the configurable ones expose public setters.
/// </summary>

// ── Profile ───────────────────────────────────────────────────────────────────────────────────

internal sealed class FakeUserProfileReadService : IUserProfileReadService
{
    public ProfileHeaderDto? Header { get; set; }
    public string? BioHtml { get; set; }

    /// <summary>Yield before answering the header read, as a real read does (render-order tests).</summary>
    public bool HeaderYields { get; set; }

    public FakeUserProfileReadService(ProfileHeaderDto header) => Header = header;

    /// <summary>For pages that only need the user search and never read a profile header.</summary>
    public FakeUserProfileReadService() => Header = null;

    /// <summary>The includePrivate the last header read received (TreeSearchPageTests).</summary>
    public bool? LastIncludePrivate { get; private set; }

    public async Task<ProfileHeaderDto?> GetProfileHeaderAsync(int userId, bool includePrivate)
    {
        LastIncludePrivate = includePrivate;
        if (HeaderYields) await Task.Yield();
        return Header;
    }

    public Task<string?> GetProfileTextAsync(int userId) =>
        Task.FromResult(BioHtml);

    public Task<ProfileAccessState> GetProfileAccessStateAsync(int userId) =>
        Task.FromResult(ProfileAccessState.Visible);

    public Task<IReadOnlyList<UserCardDto>> SearchUsersByNameAsync(string term) =>
        Task.FromResult<IReadOnlyList<UserCardDto>>([]);
}

// ── Story ─────────────────────────────────────────────────────────────────────────────────────

internal sealed class FakeStoryReadService : IStoryReadService
{
    public Task<StoryDetailsDTO?> GetStoryByIdAsync(int storyId) => Task.FromResult<StoryDetailsDTO?>(null);
    public Task<GatedMetadataDto?> GetStoryGateAsync(int storyId) => Task.FromResult<GatedMetadataDto?>(null);
    /// <summary>Configurable knob for editor-page tests (StoryEditorPageTests). Default null
    /// preserves the original no-op behavior.</summary>
    public StoryEditDTO? EditDto { get; set; }
    /// <summary>When set, the edit read throws it instead (the editors' load-refusal tests).</summary>
    public Exception? EditFailure { get; set; }
    public Task<StoryEditDTO?> GetStoryForEditAsync(int storyId) =>
        EditFailure is null ? Task.FromResult(EditDto) : Task.FromException<StoryEditDTO?>(EditFailure);
    /// <summary>The personalScope the last <see cref="GetListingsByIdsAsync"/> call received (CustomListPageTests).</summary>
    public bool? LastByIdsPersonalScope { get; private set; }
    public Task<StoryListingDto[]> GetListingsByIdsAsync(IReadOnlyList<int> storyIds, bool personalScope = false)
    {
        LastByIdsPersonalScope = personalScope;
        return Task.FromResult(Array.Empty<StoryListingDto>());
    }

    /// <summary>Configurable knob for page tests whose listings load through the filter path
    /// (BookshelvesPageTests). Default empty preserves the original no-op behavior.</summary>
    public (StoryListingDto[] Items, int TotalCount) ListingsResult { get; set; } = ([], 0);

    /// <summary>When set, listings are pages of these in place of <see cref="ListingsResult"/>.</summary>
    public StoryListingDto[]? Library { get; set; }

    /// <summary>The filter the last <see cref="GetListingsAsync"/> call received (the
    /// page-size tests check the dispatcher's resolved <c>PageSize</c> reaches the read).</summary>
    public StoryFilterDto? LastListingsFilter { get; private set; }
    /// <summary>The personalScope the last <see cref="GetListingsAsync"/> call received (ProfilePageTests).</summary>
    public bool? LastListingsPersonalScope { get; private set; }

    public Task<(StoryListingDto[] Items, int TotalCount)> GetListingsAsync(StoryFilterDto filter, IReadOnlyCollection<int>? restrictToStoryIds = null, bool personalScope = false)
    {
        LastListingsFilter = filter;
        LastListingsPersonalScope = personalScope;
        return Task.FromResult(Library is null ? ListingsResult
            : ([.. Library.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize)], Library.Length));
    }
    public Task<IReadOnlyList<GatedMetadataDto>> GetGatedCardsAsync(IReadOnlyCollection<int> storyIds) => Task.FromResult<IReadOnlyList<GatedMetadataDto>>([]);
    public Task<IReadOnlyList<GatedMetadataDto>> GetGatedStoriesByAuthorAsync(int authorId) => Task.FromResult<IReadOnlyList<GatedMetadataDto>>([]);

    /// <summary>Configurable knob for random-mode discovery tests (SearchPageTests).
    /// Default empty preserves the original no-op behavior.</summary>
    public StoryListingDto[] RandomBatch { get; set; } = [];

    /// <summary>The next draws' answers in turn, in place of <see cref="RandomBatch"/>, for a test that holds them.</summary>
    public Queue<Task<StoryListingDto[]>> Draws { get; } = [];

    /// <summary>Captures the caller's requested batch size (WU-DiscoveryOverrideUI): verifies
    /// SearchPage passes the viewer's DefaultPaginationSize instead of a hardcoded constant.</summary>
    public int? LastRequestedBatchSize { get; private set; }

    public Task<StoryListingDto[]> GetRandomBatchAsync(StoryFilterDto filter, int batchSize)
    {
        LastRequestedBatchSize = batchSize;
        return Draws.TryDequeue(out Task<StoryListingDto[]>? draw) ? draw : Task.FromResult(RandomBatch);
    }
    public Task<IReadOnlyList<int>> FilterCandidateIdsAsync(IReadOnlyCollection<int> candidateIds, StoryFilterDto filter) => Task.FromResult<IReadOnlyList<int>>([.. candidateIds]);
    public Task<IReadOnlyList<int>> GetStoryIdsByAuthorAsync(int authorId) => Task.FromResult<IReadOnlyList<int>>([]);
    public Task<IReadOnlyList<StoryTitleSearchDto>> SearchStoriesByTitleAsync(string term) => Task.FromResult<IReadOnlyList<StoryTitleSearchDto>>([]);

    /// <summary>Configurable knob for StoryViewStats tests (on-demand reveal).</summary>
    public long TotalViews { get; set; }
    public Task<long> GetStoryTotalViewsAsync(int storyId) => Task.FromResult(TotalViews);

    /// <summary>Seeded-lookup mirror for the story form's "Also posted on" dropdown (WU38d).</summary>
    public Task<IReadOnlyList<ExternalPlatformDto>> GetExternalPlatformsAsync() =>
        Task.FromResult<IReadOnlyList<ExternalPlatformDto>>(
        [
            new ExternalPlatformDto(1, "Archive of Our Own", "archiveofourown.org", true),
            new ExternalPlatformDto(2, "FanFiction.Net", "fanfiction.net", true),
            new ExternalPlatformDto(7, "Other", null, false)
        ]);
}

// ── Interaction (read) ────────────────────────────────────────────────────────────────────────

internal sealed class FakeInteractionReadService : IUserStoryInteractionReadService
{
    public Task<UserStoryInteractionStateDto> GetStateAsync(int storyId) => Task.FromResult(UserStoryInteractionStateDto.AllFalse(storyId));
    /// <summary>When set, <see cref="GetStatesByStoryIdsAsync"/> throws it: a WASM tab whose cookie expired
    /// after prerender (the listing pages' interaction-mark read is best-effort — WU-TrackerFixes browser
    /// pass, 2026-10-13).</summary>
    public Exception? StatesException { get; set; }

    public Task<IReadOnlyDictionary<int, UserStoryInteractionStateDto>> GetStatesByStoryIdsAsync(IReadOnlyList<int> storyIds) =>
        StatesException is null
            ? Task.FromResult<IReadOnlyDictionary<int, UserStoryInteractionStateDto>>(new Dictionary<int, UserStoryInteractionStateDto>())
            : throw StatesException;
    public Task<IReadOnlyList<int>> GetBookshelfStoryIdsAsync(BookshelfTab tab) => Task.FromResult<IReadOnlyList<int>>([]);
    public Task<IReadOnlyList<int>> GetFavoriteStoryIdsAsync(int userId) => Task.FromResult<IReadOnlyList<int>>([]);
}

// ── Recommendation (read) ─────────────────────────────────────────────────────────────────────

internal sealed class FakeRecommendationReadService : IRecommendationReadService
{
    public Task<List<RecommendationDto>> GetForStoryAsync(int storyId) => Task.FromResult(new List<RecommendationDto>());
    public Task<RecommendationDto?> GetByIdAsync(int recommendationId) => Task.FromResult<RecommendationDto?>(null);
    public Task<IReadOnlyList<int>> GetRecommendedStoryIdsAsync() => Task.FromResult<IReadOnlyList<int>>([]);
    public Task<IReadOnlyList<int>> GetHiddenGemStoryIdsAsync() => Task.FromResult<IReadOnlyList<int>>([]);
    public Task<RecommendationDto?> GetHelpfulPromptAsync(int storyId) => Task.FromResult<RecommendationDto?>(null);
    public Task<IReadOnlyList<int>> GetRecommendedStoryIdsByUserAsync(int userId) => Task.FromResult<IReadOnlyList<int>>([]);
    public Task<List<RecommendationDto>> GetMyRecommendationsNeedingAttentionAsync() => Task.FromResult(new List<RecommendationDto>());
}

// ── Blog post (read) ──────────────────────────────────────────────────────────────────────────

internal sealed class FakeBlogPostReadService : IBlogPostReadService
{
    public (BlogPostListingDto[] Items, int TotalCount) AuthorResult { get; set; } = ([], 0);

    public Task<BlogPostDto?> GetByIdAsync(int blogPostId) => Task.FromResult<BlogPostDto?>(null);
    public Task<GatedMetadataDto?> GetBlogPostGateAsync(int blogPostId) => Task.FromResult<GatedMetadataDto?>(null);
    public Task<(BlogPostListingDto[] Items, int TotalCount)> GetByAuthorAsync(int authorId, int page, int pageSize, bool includeUnpublished = false) =>
        Task.FromResult(AuthorResult);
    public Task<BlogPostEditDto?> GetForEditAsync(int blogPostId) => Task.FromResult<BlogPostEditDto?>(null);
    /// <summary>Configurable knob for GroupPageTests' blog section. Default empty.</summary>
    public (BlogPostListingDto[] Items, int TotalCount) GroupResult { get; set; } = ([], 0);
    public Task<(BlogPostListingDto[] Items, int TotalCount)> GetByGroupAsync(int groupId, int page, int pageSize) =>
        Task.FromResult(GroupResult);
    public Task<(BlogPostListingDto[] Items, int TotalCount)> GetSiteAnnouncementsAsync(int page, int pageSize, bool includeUnpublished = false) =>
        Task.FromResult((Array.Empty<BlogPostListingDto>(), 0));
    public Task<SiteAnnouncementEditDto?> GetSiteAnnouncementForEditAsync(int blogPostId) => Task.FromResult<SiteAnnouncementEditDto?>(null);
}

// ── Series (WU41) ─────────────────────────────────────────────────────────────────────────────

internal sealed class FakeSeriesReadService : ISeriesReadService
{
    public Task<SeriesDetailDto?> GetSeriesByIdAsync(int seriesId) => Task.FromResult<SeriesDetailDto?>(null);
    public Task<IReadOnlyList<SeriesListingDto>> GetSeriesByAuthorAsync(int authorId) => Task.FromResult<IReadOnlyList<SeriesListingDto>>([]);
    public Task<IReadOnlyList<StorySeriesMembershipDto>> GetMembershipsForStoryAsync(int storyId) => Task.FromResult<IReadOnlyList<StorySeriesMembershipDto>>([]);
}

// Saved Tag Selections (WU43) fakes — FakeSavedTagSelectionReadService/WriteService — live in
// FakeSavedTagSelectionTestServices.cs (richer, configurable versions shared with
// SavedTagSelectionLoadFlyoutTests/SaveDialogTests/TagFilterTests). ProfilePageTests registers
// those same classes.
