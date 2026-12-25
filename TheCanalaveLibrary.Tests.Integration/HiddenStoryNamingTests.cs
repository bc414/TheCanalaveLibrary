using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A read that lists stories by their relation to something else, a group, a profile or a request, names no
/// story its viewer cannot open: neither the id nor the title of another author's unpublished story or of one
/// taken down. That was fixed one read at a time (lineage, spotlights, custom lists, notifications) while a
/// group's data, a profile's lists and the credit and lineage requests still held the mistake, so every
/// service read whose answer can name a story is in one of the two tables here: <see cref="Reads"/> drives it
/// for a story hidden after it was related to everything, and <see cref="NotDriven"/> says why a read is not. A
/// new read fails the inventory until it is placed. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public partial class HiddenStoryNamingTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    // Found in an answer's text without a chance match, so set by hand.
    private const int StoryId = 913_700_001;
    private const string Title = "The Hidden Harbour";
    private const string CustomName = "moss";

    private int _authorId; // of the story, its series and the post about it
    private int _ownerId;  // whose profile, list and group name the story
    private int _viewerId; // the active user
    private int _viewersStoryId;
    private int _groupId;
    private int _postId;
    private int _listId;
    private int _recommendationId;
    private int _tagId;

    private delegate Task<object?> Read(HiddenStoryNamingTests t, IServiceProvider services);

    private static readonly Dictionary<string, Read> Reads = new()
    {
        ["IGroupReadService.GetByIdAsync"] = async (t, s) => await Get<IGroupReadService>(s).GetByIdAsync(t._groupId),
        ["IBlogPostReadService.GetByIdAsync"] = async (t, s) => await Get<IBlogPostReadService>(s).GetByIdAsync(t._postId),
        ["IUserStoryInteractionReadService.GetFavoriteStoryIdsAsync"] = async (t, s) =>
            await Get<IUserStoryInteractionReadService>(s).GetFavoriteStoryIdsAsync(t._ownerId),
        ["ICustomListReadService.GetListStoryIdsAsync"] = async (t, s) =>
            await Get<ICustomListReadService>(s).GetListStoryIdsAsync(t._listId, CustomListSortEnum.DateAddedDesc),

        ["IRecommendationReadService.GetRecommendedStoryIdsByUserAsync"] = async (t, s) =>
            await Get<IRecommendationReadService>(s).GetRecommendedStoryIdsByUserAsync(t._ownerId),
        ["IRecommendationReadService.GetByIdAsync"] = async (t, s) =>
            await Get<IRecommendationReadService>(s).GetByIdAsync(t._recommendationId),
        ["IRecommendationReadService.GetForStoryAsync"] = async (_, s) =>
            await Get<IRecommendationReadService>(s).GetForStoryAsync(StoryId),
        ["IRecommendationReadService.GetHelpfulPromptAsync"] = async (_, s) =>
            await Get<IRecommendationReadService>(s).GetHelpfulPromptAsync(StoryId),

        ["IStoryAcknowledgmentReadService.GetManageDataForUserAsync"] = async (_, s) =>
            await Get<IStoryAcknowledgmentReadService>(s).GetManageDataForUserAsync(),
        ["IStoryLineageReadService.GetManageDataForUserAsync"] = async (_, s) =>
            await Get<IStoryLineageReadService>(s).GetManageDataForUserAsync(),
        ["IStoryLineageReadService.GetLineageForStoryAsync"] = async (t, s) =>
            await Get<IStoryLineageReadService>(s).GetLineageForStoryAsync(t._viewersStoryId),

        ["ISpotlightReadService.GetActiveSpotlightsAsync"] = async (_, s) =>
            await Get<ISpotlightReadService>(s).GetActiveSpotlightsAsync(),
        ["ISpotlightReadService.GetMyBookingsAsync"] = async (_, s) => await Get<ISpotlightReadService>(s).GetMyBookingsAsync(),
        ["ISpotlightReadService.GetMyPickCandidatesAsync"] = async (_, s) =>
            await Get<ISpotlightReadService>(s).GetMyPickCandidatesAsync(),

        ["IManualTreeSearchReadService.GetUserNeighborsAsync"] = async (t, s) => new[]
        {
            await Get<IManualTreeSearchReadService>(s).GetUserNeighborsAsync(new() { UserId = t._authorId, IncludeAuthored = false }), // the pin alone
            await Get<IManualTreeSearchReadService>(s).GetUserNeighborsAsync(new() { UserId = t._ownerId }),
        },
        ["IManualTreeSearchReadService.GetStoryNeighborsAsync"] = async (_, s) =>
            await Get<IManualTreeSearchReadService>(s).GetStoryNeighborsAsync(new() { StoryId = StoryId }),
        ["IManualTreeSearchReadService.GetNodeDisplaysAsync"] = async (_, s) =>
            await Get<IManualTreeSearchReadService>(s).GetNodeDisplaysAsync([StoryId], []),
        // A story reached directly; one that stands between two others is ATreePath's. TraverseAsync, whose
        // raw path keeps such an id, has no route.
        ["ITreeSearchReadService.TraverseAsync"] = async (t, s) =>
            await Get<ITreeSearchReadService>(s).TraverseAsync(t.FavoritesOfTheOwner()),
        ["ITreeSearchReadService.SearchAsync"] = async (t, s) =>
            await Get<ITreeSearchReadService>(s).SearchAsync(t.FavoritesOfTheOwner(), new()),
        ["ICoOccurrenceReadService.GetAlsoFavoritedAsync"] = async (t, s) =>
            await Get<ICoOccurrenceReadService>(s).GetAlsoFavoritedAsync(t._viewersStoryId),
        ["ICoOccurrenceReadService.GetAlsoRecommendedAsync"] = async (t, s) =>
            await Get<ICoOccurrenceReadService>(s).GetAlsoRecommendedAsync(t._viewersStoryId),
        ["IFanonReadService.GetGroupStoriesAsync"] = async (t, s) =>
            await Get<IFanonReadService>(s).GetGroupStoriesAsync(TagTypeEnum.Genre, t._tagId, CustomName),

        ["IStoryReadService.GetListingsAsync"] = async (_, s) => (await Get<IStoryReadService>(s).GetListingsAsync(new())).Items,
        ["IStoryReadService.GetListingsByIdsAsync"] = async (_, s) =>
            await Get<IStoryReadService>(s).GetListingsByIdsAsync([StoryId], personalScope: true),
        ["IStoryReadService.GetRandomBatchAsync"] = async (_, s) => await Get<IStoryReadService>(s).GetRandomBatchAsync(new(), 10),
        ["IStoryReadService.FilterCandidateIdsAsync"] = async (_, s) =>
            await Get<IStoryReadService>(s).FilterCandidateIdsAsync([StoryId], new()),
        ["IStoryReadService.GetStoryIdsByAuthorAsync"] = async (t, s) =>
            await Get<IStoryReadService>(s).GetStoryIdsByAuthorAsync(t._authorId),
        ["IStoryReadService.SearchStoriesByTitleAsync"] = async (_, s) =>
            await Get<IStoryReadService>(s).SearchStoriesByTitleAsync(Title),
        ["IStoryReadService.GetStoryByIdAsync"] = async (_, s) => await Get<IStoryReadService>(s).GetStoryByIdAsync(StoryId),
        ["IStoryReadService.GetStoryGateAsync"] = async (_, s) => await Get<IStoryReadService>(s).GetStoryGateAsync(StoryId),
        ["IStoryReadService.GetGatedCardsAsync"] = async (_, s) => await Get<IStoryReadService>(s).GetGatedCardsAsync([StoryId]),
        ["IStoryReadService.GetGatedStoriesByAuthorAsync"] = async (t, s) =>
            await Get<IStoryReadService>(s).GetGatedStoriesByAuthorAsync(t._authorId),
        ["ICustomListReadService.GetListHiddenMatureAsync"] = async (t, s) =>
            await Get<ICustomListReadService>(s).GetListHiddenMatureAsync(t._listId),
        ["ISeriesReadService.GetMembershipsForStoryAsync"] = async (t, s) =>
            await Get<ISeriesReadService>(s).GetMembershipsForStoryAsync(t._viewersStoryId),
        ["IContentRevealService.GetMyRevealsAsync"] = async (_, s) => await Get<IContentRevealService>(s).GetMyRevealsAsync(),
        ["INotificationReadService.GetNotificationsAsync"] = async (_, s) =>
            await Get<INotificationReadService>(s).GetNotificationsAsync(1, 10),
        ["INotificationReadService.GetFeedAsync"] = async (_, s) =>
            await Get<INotificationReadService>(s).GetFeedAsync(1, 10, NotificationFeedOrder.NewestFirst),
    };

    /// <summary>
    /// Asked with mature content off, which hides the M-rated story from the page and never from these: the
    /// count line is made from the ids, and the viewer's own requests, reveals and notifications are not
    /// rating-filtered.
    /// </summary>
    private static readonly HashSet<string> WithMatureOff =
    [
        "IGroupReadService.GetByIdAsync", "IBlogPostReadService.GetByIdAsync",
        "IUserStoryInteractionReadService.GetFavoriteStoryIdsAsync", "IRecommendationReadService.GetRecommendedStoryIdsByUserAsync",
        "IStoryAcknowledgmentReadService.GetManageDataForUserAsync", "IStoryLineageReadService.GetManageDataForUserAsync",
        "IStoryReadService.GetStoryGateAsync", "IStoryReadService.GetGatedCardsAsync", "IStoryReadService.GetGatedStoriesByAuthorAsync",
        "ICustomListReadService.GetListHiddenMatureAsync", "IContentRevealService.GetMyRevealsAsync",
        "INotificationReadService.GetNotificationsAsync", "INotificationReadService.GetFeedAsync",
    ];

    /// <summary>A request is answered, and a reveal removed, by the story's id, so these keep it and lose the title alone.</summary>
    private static readonly HashSet<string> KeepTheId =
    [
        "IStoryAcknowledgmentReadService.GetManageDataForUserAsync", "IStoryLineageReadService.GetManageDataForUserAsync",
        "IContentRevealService.GetMyRevealsAsync",
    ];

    private static readonly Dictionary<string, string[]> NotDriven = new()
    {
        ["the raw entries, by owner ruling"] = ["ISeriesReadService.GetSeriesByIdAsync"],
        ["the story's own chapters, asked for by its id"] =
            ["IChapterReadService.GetChapterForReadingAsync", "IChapterReadService.GetChapterGateAsync"],
        ["its author's alone"] =
        [
            "IStoryReadService.GetStoryForEditAsync", "IChapterReadService.GetChapterForEditAsync", "IBlogPostReadService.GetForEditAsync",
            "IUserSettingsService.GetMySettingsAsync", "IFanonReadService.GetMyAdoptionPageAsync",
        ],
        ["the viewer's own rows, made while they could open the story"] =
        [
            "IUserStoryInteractionReadService.GetStateAsync", "IUserStoryInteractionReadService.GetStatesByStoryIdsAsync",
            "IUserStoryInteractionReadService.GetBookshelfStoryIdsAsync",
            "IRecommendationReadService.GetMyRecommendationsNeedingAttentionAsync",
            "IRecommendationReadService.GetRecommendedStoryIdsAsync", "IRecommendationReadService.GetHiddenGemStoryIdsAsync",
        ],
        ["a moderator's work"] =
        [
            "IModerationReadService.GetReportQueueAsync", "IModerationReadService.GetPendingSubmissionsAsync",
            "IModerationReadService.GetUserModerationHistoryAsync", "IExternalVerificationReadService.GetPendingLinkVerificationsAsync",
        ],
        ["the gate of a post or a group"] = ["IBlogPostReadService.GetBlogPostGateAsync", "IGroupReadService.GetGroupGateAsync"],
    };

    [Theory]
    [InlineData(Hiding.None)]
    [InlineData(Hiding.Draft)]
    [InlineData(Hiding.PendingApproval)]
    [InlineData(Hiding.Rejected)]
    [InlineData(Hiding.TakenDown)]
    public async Task ARead_NamesTheStory_OnlyWhileItsViewerCanOpenIt(Hiding hiding)
    {
        await SeedRelationsAsync();
        await HideAsync(StoryId, hiding);

        using IServiceScope scope = Factory.Services.CreateScope();
        using AssertionScope all = new();
        foreach ((string name, Read read) in Reads)
        {
            SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_viewerId, showMatureContent: !WithMatureOff.Contains(name)));
            string answer = JsonSerializer.Serialize(await read(this, scope.ServiceProvider), WithTuples);
            bool named = answer.Contains(Title) || (answer.Contains($"{StoryId}") && !KeepTheId.Contains(name));
            named.Should().Be(hiding == Hiding.None, "{0} answered {1}", name, answer);
        }
    }

    [Fact]
    public async Task ADraft_IsStillNamedToItsAuthor()
    {
        await SeedRelationsAsync();
        await HideAsync(StoryId, Hiding.Draft);
        SetActiveUser(_authorId);

        using IServiceScope scope = Factory.Services.CreateScope();
        GroupDetailDto? group = await Get<IGroupReadService>(scope.ServiceProvider).GetByIdAsync(_groupId);
        group!.Stories.Should().ContainSingle(s => s.StoryId == StoryId);
        group.FolderTree.Should().ContainSingle().Which.Stories.Should().ContainSingle(s => s.StoryId == StoryId);
        (await Get<IBlogPostReadService>(scope.ServiceProvider).GetByIdAsync(_postId))!.StoryId.Should().Be(StoryId);
    }

    /// <summary>The story still stands in the mart the path is read from, and a search shows no trace of a mature one.</summary>
    [Theory]
    [InlineData(Hiding.None, true)]
    [InlineData(Hiding.None, false)]
    [InlineData(Hiding.Draft, true)]
    [InlineData(Hiding.PendingApproval, true)]
    [InlineData(Hiding.Rejected, true)]
    [InlineData(Hiding.TakenDown, true)]
    public async Task ATreePath_OverAStoryItsViewerCannotSee_CarriesNoIdOfIt(Hiding hiding, bool showMature)
    {
        await SeedRelationsAsync();
        await HideAsync(StoryId, hiding);
        SetActiveUser(FakeActiveUserContext.AuthenticatedUser(_viewerId, showMatureContent: showMature));
        TreeSearchRequest request = new()
        {
            RootUserId = _viewerId, MaxDegrees = 3, EdgeTypes = [TreeSearchEdgeType.HiddenGem], IncludePaths = true,
        };

        using IServiceScope scope = Factory.Services.CreateScope();
        TreeSearchListingResultDto result = await Get<ITreeSearchReadService>(scope.ServiceProvider).SearchAsync(request, new());

        bool seen = hiding == Hiding.None && showMature;
        TreeSearchListingItemDto item = result.Items.Should().ContainSingle(i => i.Story.StoryId == _viewersStoryId).Subject;
        item.PathHops!.Select(h => (h.IsStory, h.Id)).Should().Equal(
            (false, _viewerId), (true, seen ? StoryId : null), (false, _ownerId), (true, _viewersStoryId));
        item.PathHops![1].Label.Should().Be(seen ? Title : null);
        (item.Path is not null).Should().Be(seen);
    }

    [Fact]
    public void EveryReadThatCanNameAStory_IsInOneTable()
    {
        IEnumerable<string> reads = typeof(Story).Assembly.GetTypes()
            .Where(t => t.IsInterface && t.Name.EndsWith("Service"))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.ReturnType.IsGenericType
                        && (m.ReturnType == typeof(Task<IReadOnlyList<int>>) || CanNameAStory(m.ReturnType, [])))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}");

        Reads.Keys.Concat(NotDriven.Values.SelectMany(names => names)).Should().BeEquivalentTo(reads);
    }

    private static readonly JsonSerializerOptions WithTuples = new() { IncludeFields = true };

    private static T Get<T>(IServiceProvider services) where T : notnull => services.GetRequiredService<T>();

    [GeneratedRegex("(Story|Entity|RevealTarget)Ids?$|StoryTitle$")]
    private static partial Regex StoryName();

    private static bool CanNameAStory(Type type, HashSet<Type> seen) =>
        type.IsArray
            ? CanNameAStory(type.GetElementType()!, seen)
            : type.GetGenericArguments().Any(a => CanNameAStory(a, seen))
              || (type.Assembly == typeof(Story).Assembly && seen.Add(type)
                  && type.GetProperties().Any(p => StoryName().IsMatch(p.Name) || CanNameAStory(p.PropertyType, seen)));

    private TreeSearchRequest FavoritesOfTheOwner() =>
        new() { RootUserId = _ownerId, MaxDegrees = 1, EdgeTypes = [TreeSearchEdgeType.Favorite] };

    /// <summary>The story while it is public, related to every row a read reaches it by.</summary>
    private async Task SeedRelationsAsync()
    {
        _authorId = await SeedUserAsync("hidden-author");
        _ownerId = await SeedUserAsync("hidden-owner");
        _viewerId = await SeedUserAsync("hidden-viewer");
        _viewersStoryId = await SeedStoryAsync(_viewerId);
        DateTime now = DateTime.UtcNow;

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Get<ApplicationDbContext>(scope.ServiceProvider);
        Tag tag = new() { TagName = "Hidden Genre", TagTypeId = TagTypeEnum.Genre, AllowCustomName = true };
        Story story = new()
        {
            StoryId = StoryId, AuthorId = _authorId, Rating = Rating.M, StoryStatusId = StoryStatusEnum.InProgress,
            PublishedDate = now, LastUpdatedDate = now,
            StoryListing = new() { StoryTitle = Title }, StoryDetail = new(),
            StoryTags = [new() { Tag = tag, CustomName = CustomName }],
        };
        GroupStory filed = new() { Story = story, DateAdded = now };
        Core.Group group = new()
        {
            GroupName = "Hidden Group", CreatorId = _ownerId, AudienceRating = Rating.E, MaxContentRating = Rating.M, DateCreated = now,
            GroupStories = [filed],
            GroupFolders = [new() { Name = "Folder", MaxRating = Rating.M, GroupStories = [filed] }],
        };
        ProfileBlogPost post = new()
        {
            AuthorId = _authorId, Title = "About it", Content = "<p>text</p>", IsPublished = true, DateCreated = now, LastUpdatedDate = now,
            Story = story,
        };
        CustomList list = new()
        {
            UserId = _ownerId, ListName = "Public", IsPublic = true, DateCreated = now,
            CustomListEntries = [new() { Story = story, DateAdded = now }],
        };
        Series series = new()
        {
            AuthorId = _authorId, Name = "Series", DateCreated = now,
            SeriesEntries = [new() { Story = story }, new() { StoryId = _viewersStoryId, OrderIndex = 1 }],
        };
        db.AddRange(group, post, list, series);
        db.AddRange(
            new StoryAcknowledgment
            {
                Story = story, AcknowledgedUserId = _viewerId, AcknowledgmentRoleId = 1, StatusId = StoryAcknowledgmentStatus.Pending,
                DateAcknowledged = now,
            },
            new StoryLineage
            {
                SourceStory = story, TargetStoryId = _viewersStoryId, RelationshipTypeId = 1, StatusId = StoryLineageStatus.Pending,
                DateCreated = now,
            },
            new StoryLineage
            {
                SourceStoryId = _viewersStoryId, TargetStory = story, RelationshipTypeId = 2, StatusId = StoryLineageStatus.Approved,
                DateCreated = now,
            },
            new CommunitySpotlight
            {
                Story = story, SponsoringUserId = _viewerId, StartDate = now.AddDays(-1), EndDate = now.AddDays(1), DateCreated = now,
                Slot = new() { GrantedToUserId = _viewerId, Status = SpotlightSlotStatus.Redeemed, MaxStoryRating = Rating.M, GrantedUtc = now },
            },
            new UserContentReveal { UserId = _viewerId, EntityType = RevealedEntityType.Story, EntityId = StoryId, DateRevealed = now },
            new Notification
            {
                RecipientUserId = _viewerId, SourceUserId = _authorId, NotificationTypeId = NotificationTypeEnum.NewStoryAcknowledgement,
                RelatedEntityId = StoryId, DateCreated = now,
            });
        await db.SaveChangesAsync();
        await db.Users.Where(u => u.Id == _authorId).ExecuteUpdateAsync(u => u.SetProperty(x => x.PinnedStoryId, StoryId));
        (_groupId, _postId, _listId, _tagId) = (group.GroupId, post.BlogPostId, list.CustomListId, tag.TagId);

        await FavoriteAsync(_ownerId, StoryId);
        await FavoriteAsync(_ownerId, _viewersStoryId);
        _recommendationId = await SeedRecommendationAsync(_ownerId, StoryId, isHiddenGem: true);
        await SeedRecommendationAsync(_ownerId, _viewersStoryId, isHiddenGem: true);
        await SeedRecommendationAsync(_viewerId, StoryId, isHiddenGem: true);
        await SeedAttributionAsync(_viewerId, StoryId, _recommendationId);
        await RebuildMartsAsync();
    }
}
