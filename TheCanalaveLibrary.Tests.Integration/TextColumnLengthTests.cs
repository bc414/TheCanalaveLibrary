using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write refuses a caller's text past its column's length with a validation error (a 400), and never lets
/// the database answer it with a 500. That was fixed one column at a time (a conversation's subject, the story
/// overlays, the reader's font name) while other writes still held the mistake, so every bounded text column
/// of the model is in one of the two tables here: <see cref="Writes"/> drives the writes that store a caller's
/// text, and <see cref="NotCallerText"/> names the columns no write stores a caller's free text in. A new
/// bounded column fails the inventory until it is placed. The same writes are sent what a plain text cannot hold, and
/// one with nothing visible in it. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class TextColumnLengthTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _userId;  // the active user: author, group admin and moderator
    private int _otherId; // the target, recipient and recommender
    private int _storyId;
    private int _recommendationId;
    private int _groupId;
    private int _settingTagId;
    private int _genreTagId;
    private int _characterTagId;

    private delegate Task Write(TextColumnLengthTests t, IServiceProvider services, string text);

    /// <summary>Keyed "column · write". A write whose length check runs before its lookups needs no row to act on.</summary>
    private static readonly Dictionary<string, Write> Writes = new()
    {
        ["User.Tagline · UpdateProfile"] = (_, s, text) => Get<IUserSettingsService>(s).UpdateProfileAsync(new(text, null)),

        ["StoryListing.StoryTitle · CreateStory"] = (t, s, text) => t.CreateStoryAsync(s, d => d.Title = text),
        ["StoryListing.StoryTitle · UpdateStory"] = (_, s, text) =>
            Get<IStoryWriteService>(s).UpdateStoryAsync(new() { Title = text }),
        ["StoryListing.ShortDescription · CreateStory"] = (t, s, text) => t.CreateStoryAsync(s, d => d.ShortDescription = text),
        ["StoryListing.ShortDescription · UpdateStory"] = (_, s, text) =>
            Get<IStoryWriteService>(s).UpdateStoryAsync(new() { ShortDescription = text }),
        ["StoryTag.CustomName · CreateStory"] = (t, s, text) => t.CreateStoryAsync(s, d => d.StoryTags[0].CustomName = text),
        ["StoryTag.Nuance · CreateStory"] = (t, s, text) => t.CreateStoryAsync(s, d => d.StoryTags[0].Nuance = text),
        ["StoryCharacter.CustomName · CreateStory"] = (t, s, text) =>
            t.CreateStoryAsync(s, d => d.StoryCharacters.Add(new() { CharacterTagId = t._characterTagId, IsOc = true, CustomName = text })),
        ["StoryCharacter.Nuance · CreateStory"] = (t, s, text) =>
            t.CreateStoryAsync(s, d => d.StoryCharacters.Add(new() { CharacterTagId = t._characterTagId, Nuance = text })),
        ["StoryExternalLink.Url · CreateStory"] = (t, s, text) =>
            t.CreateStoryAsync(s, d => d.ExternalLinks.Add(new() { ExternalPlatformId = 1, Url = $"https://archiveofourown.org/{text}" })),
        ["StoryExternalLink.RejectionReason · RejectLink"] = (_, s, text) =>
            Get<IExternalVerificationWriteService>(s).RejectLinkVerificationAsync(0, text),
        ["StoryArc.Title · CreateArc"] = (t, s, text) => Get<IStoryArcWriteService>(s).CreateArcAsync(new(t._storyId, text, 1, 1, [])),
        ["Chapter.Title · CreateChapter"] = (t, s, text) => Get<IChapterWriteService>(s)
            .CreateChapterAsync(new() { StoryId = t._storyId, ChapterText = "<p>text</p>", Title = text }),
        ["ChapterContent.VersionName · CreateChapter"] = (t, s, text) => Get<IChapterWriteService>(s)
            .CreateChapterAsync(new() { StoryId = t._storyId, ChapterText = "<p>text</p>", VersionName = text }),
        ["Recommendation.RevisionRequestNote · RequestRevision"] = (t, s, text) =>
            Get<IRecommendationWriteService>(s).RequestRevisionAsync(t._recommendationId, text, SeededRecommendation),

        ["UserExternalIdentity.ProfileUrl · SubmitAccount"] = (_, s, text) => Get<IExternalVerificationWriteService>(s)
            .SubmitAccountForVerificationAsync(new(1, $"https://archiveofourown.org/{text}", "handle", null)),
        ["UserExternalIdentity.Handle · SubmitAccount"] = (_, s, text) => Get<IExternalVerificationWriteService>(s)
            .SubmitAccountForVerificationAsync(new(1, "https://archiveofourown.org/", text, null)),
        ["UserExternalIdentity.RejectionReason · RejectAccount"] = (_, s, text) =>
            Get<IExternalVerificationWriteService>(s).RejectAccountVerificationAsync(0, new("https://a.test/", "handle"), text),

        ["Report.Notes · SubmitReport"] = (t, s, text) => Get<IReportSubmissionService>(s)
            .SubmitReportAsync(new(ReportedEntityType.User, t._otherId, 1, text)),
        ["Report.ActionTaken · ResolveNoAction"] = (_, s, text) => Get<IModerationWriteService>(s).ResolveNoActionAsync(0, text),
        ["Report.ActionTaken · ResolveWithRemoval"] = Remove,
        ["Report.ActionTaken · ApplyAccountAction"] = (_, s, text) =>
            Get<IModerationWriteService>(s).ApplyAccountActionAsync(0, ModeratorActionType.WarnUser, text),
        ["Report.ActionTaken · ApplyAccountActionToUser"] = (t, s, text) => Get<IModerationWriteService>(s)
            .ApplyAccountActionToUserAsync(t._otherId, 1, ModeratorActionType.WarnUser, text),
        ["Report.ActionTaken · ReinstateUser"] = (t, s, text) => Get<IModerationWriteService>(s).ReinstateUserAsync(t._otherId, text),
        ["Report.ActionTaken · AssignGroupAdmin"] = (t, s, text) =>
            Get<IModerationWriteService>(s).AssignGroupAdminAsync(t._groupId, t._otherId, text),
        ["Report.ActionTaken · SetCanAutoApprove"] = (t, s, text) =>
            Get<IModerationWriteService>(s).SetCanAutoApproveAsync(t._otherId, false, 1, text),
        ["Story.TakedownReason · RejectStory"] = (_, s, text) => Get<IModerationWriteService>(s).RejectStoryAsync(0, text),
        ["Story.TakedownReason · ResolveWithRemoval"] = Remove,
        ["BaseComment.TakedownReason · ResolveWithRemoval"] = Remove,
        ["BaseBlogPost.TakedownReason · ResolveWithRemoval"] = Remove,
        ["Recommendation.TakedownReason · ResolveWithRemoval"] = Remove,

        ["BaseBlogPost.Title · CreateProfileBlogPost"] = (_, s, text) => Get<IBlogPostWriteService>(s)
            .CreateProfileBlogPostAsync(new() { Title = text, Content = "<p>text</p>" }),
        ["BasePoll.PollName · CreateSitePoll"] = (_, s, text) => CreatePollAsync(s, p => p.PollName = text),
        ["BasePoll.Description · CreateSitePoll"] = (_, s, text) => CreatePollAsync(s, p => p.Description = text),
        ["PollOption.Text · CreateSitePoll"] = (_, s, text) => CreatePollAsync(s, p => p.Options.Add(new(null, text))),
        ["CustomList.ListName · CreateList"] = (_, s, text) => Get<ICustomListWriteService>(s).CreateListAsync(text, false),
        ["Conversation.Subject · StartConversation"] = (t, s, text) =>
            Get<IMessagingWriteService>(s).StartConversationAsync(new(t._otherId, text, "<p>text</p>")),
        ["Series.Name · CreateSeries"] = (_, s, text) => Get<ISeriesWriteService>(s).CreateSeriesAsync(new() { Name = text }),
        ["SavedTagSelection.Nickname · Create"] = (t, s, text) =>
            Get<ISavedTagSelectionWriteService>(s).CreateAsync(new(text, null, false, [t._genreTagId], [])),
        ["SavedTagSelection.Description · Create"] = (t, s, text) =>
            Get<ISavedTagSelectionWriteService>(s).CreateAsync(new("described", text, false, [t._genreTagId], [])),

        ["Group.GroupName · CreateGroup"] = (_, s, text) => Get<IGroupWriteService>(s).CreateGroupAsync(new() { GroupName = text }),
        ["Group.Description · CreateGroup"] = (_, s, text) => Get<IGroupWriteService>(s)
            .CreateGroupAsync(new() { GroupName = "Described", Description = text }),
        ["Group.Description · UpdateGroup"] = (t, s, text) => Get<IGroupWriteService>(s)
            .UpdateGroupAsync(new() { GroupId = t._groupId, GroupName = "Described", Description = text }),
        ["GroupFolder.Name · CreateFolder"] = (t, s, text) => Get<IGroupWriteService>(s)
            .CreateFolderAsync(new() { GroupId = t._groupId, Name = text }),

        ["Tag.TagName · CreateTag"] = (_, s, text) => Get<ITagWriteService>(s)
            .CreateTagAsync(new() { TagName = text, TagTypeId = TagTypeEnum.Genre }),
        ["Tag.Description · CreateTag"] = (_, s, text) => Get<ITagWriteService>(s)
            .CreateTagAsync(new() { TagName = "Described", TagTypeId = TagTypeEnum.Genre, Description = text }),
        ["Tag.SpriteIdentifier · CreateTag"] = (_, s, text) => Get<ITagWriteService>(s)
            .CreateTagAsync(new() { TagName = "Drawn", TagTypeId = TagTypeEnum.Genre, SpriteIdentifier = text }),
        ["FanonLink.NormalizedName · LinkGroup"] = (_, s, text) => Get<IFanonWriteService>(s).LinkGroupAsync(new(text, 0, 0)),
    };

    private static readonly string[] NotCallerText =
    [
        // Lookup rows, which only migrations write.
        "AcknowledgmentRole.RoleName", "ApplicationRole.Name", "ApplicationRole.NormalizedName",
        "Badge.BadgeKey", "Badge.DisplayName", "Badge.Description", "Badge.IconBaseUrl",
        "DefaultUserStoryInteractionFilterSetting.SearchModeKey",
        "DefaultUserStoryInteractionFilterSetting.UserStoryInteractionFilterKey",
        "ExternalPlatform.Name", "ExternalPlatform.DomainPattern", "ExternalPlatform.PlacementInstructions",
        "NotificationCategory.CategoryName", "NotificationCategory.Description",
        "NotificationType.NotificationKey", "NotificationType.DisplayName", "NotificationType.Description",
        "RecommendationStatus.StatusName", "RecommendationStatus.Description",
        "ReportReason.ReasonName", "ReportReason.Description", "ReportStatus.StatusName",
        "SearchMode.SearchModeKey", "SearchMode.Name", "SearchMode.Description",
        "StoryLineageType.TypeName", "StoryStatus.StatusName", "StoryStatus.Description", "TagType.TypeName",
        "Theme.Name", "Theme.Slug", "Theme.Description",
        "UserStoryInteractionFilterType.UserStoryInteractionFilterKey",
        "UserStoryInteractionFilterType.Name", "UserStoryInteractionFilterType.Description",

        // Keys the write checks against their lookup or catalog.
        "SiteSetting.SettingKey",
        "UserStoryInteractionFilterSetting.SearchModeKey", "UserStoryInteractionFilterSetting.UserStoryInteractionFilterKey",

        // The account pages' input models bound these (AccountInputLengthTests, Unit).
        "User.UserName", "User.NormalizedUserName", "User.Email", "User.NormalizedEmail", "User.PhoneNumber",

        // Made by the server, or by the framework from a sign-in provider's or its own values.
        "CreateAnswer.RequestHash", "CreateAnswer.ContentType", "SiteSetting.Value", "StoryDetail.Slug", "StoryListing.CoverArtRelativeUrl",
        "User.ProfilePictureRelativeUrl", "User.VerificationCode", "UserBadge.BadgeKey",
        "IdentityUserLogin`1.LoginProvider", "IdentityUserLogin`1.ProviderKey",
        "IdentityUserToken`1.LoginProvider", "IdentityUserToken`1.Name",

        // No write stores one yet.
        "SpotlightSlot.PaymentId",
    ];

    public static TheoryData<string> WriteNames => new(Writes.Keys);

    /// <summary>The writes that find no row here to store their text in, or one that needs no such change.</summary>
    private static readonly string[] StoringNothing =
    [
        "UpdateStory", "RejectLink", "RejectAccount", "ResolveNoAction", "ResolveWithRemoval", "ApplyAccountAction",
        "ReinstateUser", "AssignGroupAdmin", "RejectStory", "LinkGroup",
    ];

    public static TheoryData<string> StoringWriteNames =>
        new(Writes.Keys.Where(name => !StoringNothing.Contains(name.Split(" · ")[1])));

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _userId = await SeedUserAsync("author");
        _otherId = await SeedUserAsync("other");
        _storyId = await SeedStoryAsync(_userId);
        _recommendationId = await SeedRecommendationAsync(_otherId, _storyId);
        SetActiveUser(FakeActiveUserContext.Moderator(_userId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Tag setting = new() { TagName = "Setting", TagTypeId = TagTypeEnum.Setting, AllowCustomName = true };
        Tag genre = new() { TagName = "Genre", TagTypeId = TagTypeEnum.Genre };
        Tag character = new() { TagName = "Character", TagTypeId = TagTypeEnum.Character, AllowCustomName = true };
        db.Tags.AddRange(setting, genre, character);
        await db.SaveChangesAsync();
        (_settingTagId, _genreTagId, _characterTagId) = (setting.TagId, genre.TagId, character.TagId);
        _groupId = await Get<IGroupWriteService>(scope.ServiceProvider).CreateGroupAsync(new() { GroupName = "Group" });
    }

    [Theory]
    [MemberData(nameof(WriteNames))]
    public async Task TextOnePastItsColumn_IsRefusedForItsLength(string name)
    {
        int max = BoundedColumns()[ColumnOf(name)];

        IReadOnlyList<string> tooLong = await ErrorsAsync(name, new string('a', max + 1));
        IReadOnlyList<string> fitting = await ErrorsAsync(name, "aa");

        tooLong.Except(fitting).Should().ContainSingle("the length is what the write refuses, and it says so once");
    }

    /// <summary>What a plain text cannot hold is left out by every write here that stores its text: a null character
    /// fails none, and no mark that forces a direction is stored.</summary>
    [Theory]
    [MemberData(nameof(StoringWriteNames))]
    public async Task TextWithANullCharacterAndADirectionMark_IsStoredWithoutThem(string name)
    {
        (await ErrorsAsync(name, "a\0\u202Ea")).Should().BeEmpty();

        (await StoredAsync(ColumnOf(name))).Should().Contain(text => text.Contains("aa"))
            .And.NotContain(text => text.Contains('\u202E'));
    }

    /// <summary>Refused, or stored as none: .NET does not count a zero-width space as white space, so a check for that
    /// alone lets it through, and a group was stored with a name nobody could see. What each says is
    /// <see cref="PlainTextStorageTests"/>'.</summary>
    [Theory]
    [MemberData(nameof(StoringWriteNames))]
    public async Task TextWithNothingVisibleInIt_IsNeverStored(string name)
    {
        await ErrorsAsync(name, "\u200B");

        (await StoredAsync(ColumnOf(name))).Should().NotContain("\u200B");
    }

    private async Task<List<string>> StoredAsync(string columnName)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IEntityType table = db.Model.GetEntityTypes().Single(e => e.ClrType.Name == columnName.Split('.')[0]);
        string column = table.FindProperty(columnName.Split('.')[1])!.GetColumnName();
        string sql = $"SELECT {column} AS \"Value\" FROM \"{table.GetTableName()}\" WHERE {column} IS NOT NULL";
        return await db.Database.SqlQueryRaw<string>(sql).ToListAsync();
    }

    [Fact]
    public void EveryBoundedTextColumn_IsInOneTable() =>
        Writes.Keys.Select(ColumnOf).Distinct().Concat(NotCallerText)
            .Should().BeEquivalentTo(BoundedColumns().Keys);

    private static string ColumnOf(string writeName) => writeName.Split(" · ")[0];

    private Dictionary<string, int> BoundedColumns()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Model.GetEntityTypes()
            .SelectMany(e => e.GetDeclaredProperties())
            .Where(p => p.ClrType == typeof(string) && p.GetMaxLength() is not null)
            .ToDictionary(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}", p => p.GetMaxLength()!.Value);
    }

    /// <summary>The write's refusal, empty when it accepted the text or got as far as a row that is not there.
    /// A database error is neither, and fails the test.</summary>
    private async Task<IReadOnlyList<string>> ErrorsAsync(string name, string text)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        try
        {
            await Writes[name](this, scope.ServiceProvider, text);
            return [];
        }
        catch (CanalaveValidationException ex)
        {
            return ex.Errors;
        }
        catch (KeyNotFoundException)
        {
            return [];
        }
    }

    private static T Get<T>(IServiceProvider services) where T : notnull => services.GetRequiredService<T>();

    private static Task Remove(TextColumnLengthTests t, IServiceProvider services, string text) =>
        Get<IModerationWriteService>(services).ResolveWithRemovalAsync(0, text);

    private Task CreateStoryAsync(IServiceProvider services, Action<CreateStoryDTO> change)
    {
        CreateStoryDTO dto = new()
        {
            Title = "Title", ShortDescription = "short", LongDescription = "<p>long</p>",
            StoryTags =
            [
                new StoryTagDTO { TagId = _settingTagId, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary },
                new StoryTagDTO { TagId = _genreTagId, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary },
            ],
        };
        change(dto);
        return Get<IStoryWriteService>(services).CreateStoryAsync(dto);
    }

    private static Task CreatePollAsync(IServiceProvider services, Action<PollEditDto> change)
    {
        PollEditDto dto = new() { PollName = "Poll", Options = [new(null, "Yes"), new(null, "No")] };
        change(dto);
        return Get<IPollWriteService>(services).CreateSitePollAsync(dto);
    }
}
