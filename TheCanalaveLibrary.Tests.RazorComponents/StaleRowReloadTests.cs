using System.Security.Claims;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// A refused action on a row another tab or moderator already removed or handled keeps its message and reloads what
/// the component shows, so the row stops offering the action. Each test renders a component over one row, takes the
/// row away on the server, and acts on it; with <c>reloadFails</c> the reload is refused too, and its message is
/// added after the first. The group, story and profile pages, the submission queue, the story editor and the
/// recommendation cards are tested in their own classes; the Unit tier's <c>StaleRowRefusalTests</c> finds the handler that forgets. Tier: RazorComponents (bUnit).
/// </summary>
public class StaleRowReloadTests : BunitContext
{
    private const string Refused = "Refused by the server.";
    private static readonly string Gone = ExceptionPresenter.NotFoundMessage;
    private static readonly TagChipDto Tag = new() { TagId = 4, TagName = "Lucario", TagTypeId = TagTypeEnum.Character };

    private Exception? _reloadFailure;

    public StaleRowReloadTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        this.AddAuthorization().SetAuthorized("viewer").SetRoles("Moderator").SetClaims(new Claim(ClaimTypes.NameIdentifier, "3"));
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        Services.AddSingleton<IStoryReadService>(new FakeStoryReadService());
        Services.AddSingleton<IToastService>(new ToastService());
    }

    private ScriptedProxy Script<T>() where T : class
    {
        Services.AddSingleton(ScriptedProxy.Create<T>(out ScriptedProxy script));
        return script;
    }

    /// <summary>A scripted read: the value as it stands, or the reload's failure.</summary>
    private Func<object?[], object?> Read<T>(Func<T> value) =>
        _ => _reloadFailure is null ? Task.FromResult(value()) : Task.FromException<T>(_reloadFailure);

    private static Func<object?[], object?> Refuse(Exception refusal) => _ => Task.FromException(refusal);

    /// <summary>From here on a read is refused as an expired session, if <paramref name="reloadFails"/>.</summary>
    private void FailReloads(bool reloadFails) => _reloadFailure = reloadFails ? new SessionExpiredException() : null;

    private static void AssertShown<T>(IRenderedComponent<T> cut, string refusal, bool reloadFails) where T : IComponent
    {
        cut.Markup.Should().Contain(refusal, "the refusal is kept").And.NotContain("Loading…");
        cut.SignInLinks().Should().Be(reloadFails ? 1 : 0);
        if (reloadFails) cut.Markup.Should().Contain(new SessionExpiredException().Message, "a failed reload is added after it");
    }

    private static Task ClickAsync<T>(IRenderedComponent<T> cut, string text) where T : IComponent =>
        cut.FindButton(text).ClickAsync(new());

    [Theory]
    [InlineData("Accept", false)]
    [InlineData("Accept", true)]
    [InlineData("Decline", false)]
    [InlineData("Decline", true)]
    [InlineData("Revoke", false)]
    [InlineData("Revoke", true)]
    public async Task ACreditAnotherTabAnsweredOrItsStoryTookAway(string button, bool reloadFails)
    {
        StoryAcknowledgmentManageDto shown = new(
            [new StoryAcknowledgmentOutgoingDto(8, "Mine", 5, "Beta", 1, "Beta Reader", StoryAcknowledgmentStatus.Pending, DateTime.UtcNow)],
            [new StoryAcknowledgmentIncomingRequestDto(9, "Theirs", "Author", 1, "Beta Reader")]);
        Script<IStoryAcknowledgmentWriteService>()
            .On(nameof(IStoryAcknowledgmentReadService.GetManageDataForUserAsync), Read(() => shown))
            .On(nameof(IStoryAcknowledgmentReadService.GetAcknowledgmentRolesAsync), Read<IReadOnlyList<AcknowledgmentRoleDto>>(() => []))
            .On(nameof(IStoryAcknowledgmentWriteService.AcceptAsync), Refuse(new StoryAcknowledgmentValidationException([Refused])))
            .On(nameof(IStoryAcknowledgmentWriteService.DeclineAsync), Refuse(new KeyNotFoundException()))
            .On(nameof(IStoryAcknowledgmentWriteService.RevokeAsync), Refuse(new UnauthorizedAccessException()));
        IRenderedComponent<MyAcknowledgmentsPage> cut = Render<MyAcknowledgmentsPage>();
        shown = new([], []);
        FailReloads(reloadFails);

        await ClickAsync(cut, button);

        AssertShown(cut, button switch { "Accept" => Refused, "Decline" => Gone, _ => ExceptionPresenter.PermissionMessage }, reloadFails);
        cut.FindAll("li").Should().HaveCount(reloadFails ? 2 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListAnotherTabDeleted(bool reloadFails)
    {
        List<CustomListSummaryDto> lists = [new(1, "Comfort", false, DateTime.UtcNow, 2)];
        Script<ICustomListWriteService>()
            .On(nameof(ICustomListReadService.GetMyListsAsync), Read(() => lists))
            .On(nameof(ICustomListWriteService.DeleteListAsync), Refuse(new KeyNotFoundException()));
        IRenderedComponent<MyListsPage> cut = Render<MyListsPage>();
        await cut.Find("[aria-label='Delete list Comfort']").ClickAsync(new());
        lists = [];
        FailReloads(reloadFails);

        await cut.FindComponent<ConfirmDialog>().FindAll("button")[1].ClickAsync(new());

        AssertShown(cut, Gone, reloadFails);
        cut.FindAll("[aria-label='Delete list Comfort']").Should().HaveCount(reloadFails ? 1 : 0);
    }

    // The page is the list's own: once it is gone, or private again, nothing on it can be acted on.
    [Theory]
    [InlineData("Clone to my lists", true, false)]
    [InlineData("Clone to my lists", true, true)]
    [InlineData("Clone to my lists", false, false)] // the viewer has as many lists as a member may
    [InlineData("Rename", true, false)]
    [InlineData("Make private", true, false)]
    [InlineData("Delete", true, false)]
    [InlineData("Delete", true, true)]
    [InlineData("Add", true, false)]
    [InlineData("Add", false, false)] // the picked story is what is gone
    [InlineData("✕ Remove", true, false)]
    public async Task AListGone_OnItsOwnPage(string action, bool gone, bool reloadFails)
    {
        bool clone = action == "Clone to my lists";
        CustomListDetailDto? list = new(7, "Shelf", true, DateTime.UtcNow, clone ? 4 : 3, "owner", 1);
        Exception refusal = clone ? new CustomListValidationException([Refused]) : new KeyNotFoundException();
        Script<ICustomListWriteService>()
            .On(nameof(ICustomListReadService.GetListDetailAsync), Read(() => list))
            .On(nameof(ICustomListReadService.GetListHiddenMatureAsync), _ => Task.FromResult<IReadOnlyList<GatedMetadataDto>>([]))
            .On(nameof(ICustomListReadService.GetListStoryIdsAsync), _ => Task.FromResult<IReadOnlyList<int>>([1]))
            .On(nameof(ICustomListWriteService.RenameListAsync), Refuse(refusal))
            .On(nameof(ICustomListWriteService.SetListVisibilityAsync), Refuse(refusal))
            .On(nameof(ICustomListWriteService.DeleteListAsync), Refuse(refusal))
            .On(nameof(ICustomListWriteService.AddStoryAsync), Refuse(refusal))
            .On(nameof(ICustomListWriteService.RemoveStoryAsync), Refuse(refusal))
            .On(nameof(ICustomListWriteService.CloneListAsync), _ => Task.FromException<int>(refusal));
        Script<IStoryReadService>().On(nameof(IStoryReadService.GetListingsByIdsAsync), args => Task.FromResult(
            ((IReadOnlyList<int>)args[0]!).Select(id => StoryListingTestSupport.MakeStory(id)).ToArray()));
        Services.AddSingleton<IUserStoryInteractionReadService>(new FakeInteractionReadService());
        Services.AddSingleton<IUserStoryInteractionWriteService>(new FakeUserStoryInteractionWriteService());
        IRenderedComponent<CustomListPage> cut = Render<CustomListPage>(p => p.Add(c => c.ListId, 7));
        bool notFound = false;
        Services.GetRequiredService<NavigationManager>().OnNotFound += (_, _) => notFound = true;
        if (gone) list = null;
        FailReloads(reloadFails);

        if (action == "Add")
            await cut.InvokeAsync(() => cut.FindComponent<StoryTitlePicker>().Instance.OnStorySelected.InvokeAsync(new(9, "Picked", "author")));
        else await ClickAsync(cut, action);
        if (action == "Rename") await ClickAsync(cut, "Save");
        if (action == "Delete") await cut.FindComponent<ConfirmDialog>().FindAll("button")[1].ClickAsync(new());

        AssertShown(cut, clone ? Refused : Gone, reloadFails);
        if (action == "Rename") await ClickAsync(cut, "Close"); // the notice that gives the name back
        notFound.Should().BeFalse("it would take the refusal away");
        cut.FindAll("h1").Should().HaveCount(gone && !reloadFails ? 0 : 1);
        if (gone && !reloadFails) cut.FindAll("button, select, input").Should().BeEmpty("nothing is offered on a list that is gone");
        else cut.FindAll("button").Should().Contain(b => b.TextContent.Trim() == (clone ? action : "Rename"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListAnotherTabDeleted_InAStoryCardsMenu(bool reloadFails)
    {
        List<CustomListMembershipDto> memberships = [new(7, "Shelf", false)];
        Script<ICustomListWriteService>()
            .On(nameof(ICustomListReadService.GetMyListMembershipsAsync), Read(() => memberships))
            .On(nameof(ICustomListWriteService.AddStoryAsync), Refuse(new KeyNotFoundException()));
        IRenderedComponent<AddToCustomListMenu> cut = Render<AddToCustomListMenu>(p => p.Add(c => c.StoryId, 42));
        await cut.Find("[aria-label='Add to list']").ClickAsync(new());
        memberships = [];
        FailReloads(reloadFails);

        await cut.Find("[aria-label='Toggle list Shelf']").ClickAsync(new());

        AssertShown(cut, Gone, reloadFails);
        cut.FindAll("[aria-label='Toggle list Shelf']").Should().HaveCount(reloadFails ? 1 : 0);
    }

    [Theory]
    [InlineData("Apply", false)]
    [InlineData("Make public", false)]
    [InlineData("Save", true)]
    [InlineData("Delete", false)]
    [InlineData("Delete", true)]
    public async Task ASavedSelectionAnotherTabDeleted(string action, bool reloadFails)
    {
        List<SavedTagSelectionSummaryDto> selections = [new(1, "Fluff", null, false, DateTime.UtcNow, 1, 0)];
        ISavedTagSelectionReadService reads = ScriptedProxy.Create<ISavedTagSelectionReadService>(out ScriptedProxy script);
        script
            .On(nameof(ISavedTagSelectionReadService.GetMySelectionsAsync), Read(() => selections))
            .On(nameof(ISavedTagSelectionReadService.GetSelectionDetailAsync), _ => Task.FromResult<SavedTagSelectionDetailDto?>(null));
        Services.AddSingleton(reads);
        Services.AddSingleton<IUserSettingsService>(new FakeUserSettingsService());
        Script<ISavedTagSelectionWriteService>()
            .On(nameof(ISavedTagSelectionWriteService.UpdateAsync), Refuse(new KeyNotFoundException()))
            .On(nameof(ISavedTagSelectionWriteService.DeleteAsync), Refuse(new KeyNotFoundException()));
        IRenderedComponent<SavedTagSelectionLoadFlyout> cut = Render<SavedTagSelectionLoadFlyout>();
        await cut.Find("button").ClickAsync(new());
        if (action != "Apply") await cut.Find("[aria-label='More actions']").ClickAsync(new());
        if (action == "Delete") await ClickAsync(cut, "Delete");
        if (action == "Save") await ClickAsync(cut, "Rename / edit note");
        selections = [];
        FailReloads(reloadFails);

        await (action == "Delete" ? cut.Find("button.bg-danger").ClickAsync(new()) : ClickAsync(cut, action));

        AssertShown(cut, Gone, reloadFails);
        cut.FindAll("[aria-label='More actions']").Should().HaveCount(reloadFails ? 1 : 0);
        cut.FindAll("textarea").Should().BeEmpty("the rename box closes with its selection");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ATagAnotherModeratorDeleted(bool delete, bool reloadFails)
    {
        List<TagDirectoryGroupDto> directory =
            [new() { TagType = TagTypeEnum.Character, Nodes = [new() { Tag = Tag, Children = [] }] }];
        Script<ITagReadService>().On(nameof(ITagReadService.GetTagDirectoryAsync), Read(() => directory));
        Script<ITagWriteService>()
            .On(nameof(ITagWriteService.UpdateTagAsync), _ => Task.FromException<string?>(new KeyNotFoundException()))
            .On(nameof(ITagWriteService.DeleteTagAsync), Refuse(new KeyNotFoundException()));
        IRenderedComponent<TagDirectoryPage> cut = Render<TagDirectoryPage>();
        await cut.Find($"[title='{(delete ? "Delete" : "Edit")} Lucario']").ClickAsync(new());
        directory = [new() { TagType = TagTypeEnum.Character, Nodes = [] }];
        FailReloads(reloadFails);

        if (delete) await cut.FindComponent<ConfirmDialog>().FindAll("button")[1].ClickAsync(new());
        else await cut.Find("form").SubmitAsync();

        AssertShown(cut, Gone, reloadFails);
        cut.FindAll("[title='Edit Lucario']").Should().HaveCount(reloadFails ? 1 : 0);
        cut.FindAll("form").Should().HaveCount(delete ? 0 : 1, "a refused delete opens no form");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASlotBookedOrRevokedMeanwhile(bool reloadFails)
    {
        SpotlightSlotAdminDto grant = new(1, 42, "Holder", SpotlightSlotSource.ModAward, SpotlightSlotStatus.Available, DateTime.UtcNow);
        Script<ISpotlightSlotAllocator>()
            .On(nameof(ISpotlightSlotAllocator.GetRemainingMonthlyGrantCapacityAsync), Read(() => 5))
            .On(nameof(ISpotlightSlotAllocator.GetRecentGrantsAsync), Read<IReadOnlyList<SpotlightSlotAdminDto>>(() => [grant]))
            .On(nameof(ISpotlightSlotAllocator.RevokeSlotAsync), Refuse(new SpotlightValidationException(Refused)));
        Script<ISiteSettingsWriteService>().On(nameof(ISiteSettingsReadService.GetIntAsync), _ => Task.FromResult(1));
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        IRenderedComponent<ModSpotlightPage> cut = Render<ModSpotlightPage>();
        grant = grant with { Status = SpotlightSlotStatus.Redeemed };
        FailReloads(reloadFails);

        await ClickAsync(cut, "Revoke");

        AssertShown(cut, Refused, reloadFails);
        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Revoke").Should().Be(reloadFails ? 1 : 0);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AWeekThatFilledUp_OrASlotUsedMeanwhile(bool slotUsed, bool reloadFails)
    {
        DateTime week = SpotlightBlocks.Epoch.AddDays(700);
        int booked = 0;
        List<SpotlightSlotDto> slots = [new(1, SpotlightSlotSource.ModAward, DateTime.UtcNow)];
        Script<ISpotlightWriteService>()
            .On(nameof(ISpotlightReadService.GetMyAvailableSlotsAsync), Read<IReadOnlyList<SpotlightSlotDto>>(() => slots))
            .On(nameof(ISpotlightReadService.GetMyBookingsAsync), Read<IReadOnlyList<SpotlightBookingDto>>(() => []))
            .On(nameof(ISpotlightReadService.GetMyPickCandidatesAsync), Read<IReadOnlyList<SpotlightPickCandidateDto>>(
                () => [new(5, 7, "Candidate", "Other", IsHiddenGem: false, DateTime.UtcNow)]))
            .On(nameof(ISpotlightReadService.GetBlockAvailabilityAsync), Read<IReadOnlyList<SpotlightBlockDto>>(
                () => [new(week, week.AddDays(7), booked, 3)]))
            .On(nameof(ISpotlightWriteService.RedeemSlotAsync), Refuse(new SpotlightValidationException(Refused)));
        Script<IRecommendationReadService>()
            .On(nameof(IRecommendationReadService.GetForStoryAsync), _ => Task.FromResult(new List<RecommendationDto>()));
        IRenderedComponent<SpotlightRedemptionPage> cut = Render<SpotlightRedemptionPage>();
        await cut.FindAll("button").First(b => b.TextContent.Contains("Candidate")).ClickAsync(new());
        await cut.Find("input[name='spotlight-block']").ChangeAsync(new());
        if (slotUsed) slots = [];
        else booked = 3;
        FailReloads(reloadFails);

        await ClickAsync(cut, "Book the spotlight");

        AssertShown(cut, Refused, reloadFails);
        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Book the spotlight" && !b.HasAttribute("disabled"))
            .Should().Be(reloadFails ? 1 : 0, "the full week, or the used slot, is not offered again");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecommendationPickedForASpotlight_GoneMeanwhile(bool reloadFails)
    {
        DateTime week = SpotlightBlocks.Epoch.AddDays(700);
        List<RecommendationDto> recs = [ManualTreeTestSupport.MakeRec(5, 7, new UserCardDto(9, "Beta", null, null, []))];
        Script<ISpotlightWriteService>()
            .On(nameof(ISpotlightReadService.GetMyAvailableSlotsAsync), _ => Task.FromResult<IReadOnlyList<SpotlightSlotDto>>(
                [new(1, SpotlightSlotSource.ModAward, DateTime.UtcNow)]))
            .On(nameof(ISpotlightReadService.GetMyBookingsAsync), _ => Task.FromResult<IReadOnlyList<SpotlightBookingDto>>([]))
            .On(nameof(ISpotlightReadService.GetMyPickCandidatesAsync), _ => Task.FromResult<IReadOnlyList<SpotlightPickCandidateDto>>(
                [new(5, 7, "Candidate", "Other", IsHiddenGem: false, DateTime.UtcNow)]))
            .On(nameof(ISpotlightReadService.GetBlockAvailabilityAsync), _ => Task.FromResult<IReadOnlyList<SpotlightBlockDto>>(
                [new(week, week.AddDays(7), 0, 3)]))
            .On(nameof(ISpotlightWriteService.RedeemSlotAsync), Refuse(new SpotlightValidationException(Refused)));
        Script<IRecommendationReadService>().On(nameof(IRecommendationReadService.GetForStoryAsync), Read(() => recs));
        IRenderedComponent<SpotlightRedemptionPage> cut = Render<SpotlightRedemptionPage>();
        await cut.FindAll("button").First(b => b.TextContent.Contains("Candidate")).ClickAsync(new());
        await cut.Find("input[name='spotlight-block']").ChangeAsync(new());
        cut.Markup.Should().Contain("by Beta");
        recs = [];
        FailReloads(reloadFails);

        await ClickAsync(cut, "Book the spotlight");

        AssertShown(cut, Refused, reloadFails);
        cut.FindAll("input[name='spotlight-rec']").Should().HaveCount(reloadFails ? 2 : 0, "the gone recommendation is not offered again");
        cut.Find("input[name='spotlight-block']").HasAttribute("checked").Should().BeTrue("the week is still open");
    }

    // The page stays on screen while it is read again, with its radio buttons open to a click.
    [Fact]
    public async Task AWeekAndARecommendationPickedWhileARefusedBookingIsReadAgain_StayPicked()
    {
        DateTime week = SpotlightBlocks.Epoch.AddDays(700);
        IReadOnlyList<SpotlightBookingDto> none = [];
        Task<IReadOnlyList<SpotlightBookingDto>> bookings = Task.FromResult(none);
        TaskCompletionSource<IReadOnlyList<SpotlightBookingDto>> again = new();
        Script<ISpotlightWriteService>()
            .On(nameof(ISpotlightReadService.GetMyAvailableSlotsAsync), _ => Task.FromResult<IReadOnlyList<SpotlightSlotDto>>(
                [new(1, SpotlightSlotSource.ModAward, DateTime.UtcNow)]))
            .On(nameof(ISpotlightReadService.GetMyBookingsAsync), _ => bookings)
            .On(nameof(ISpotlightReadService.GetMyPickCandidatesAsync), _ => Task.FromResult<IReadOnlyList<SpotlightPickCandidateDto>>(
                [new(5, 7, "Candidate", "Other", IsHiddenGem: false, DateTime.UtcNow)]))
            .On(nameof(ISpotlightReadService.GetBlockAvailabilityAsync), _ => Task.FromResult<IReadOnlyList<SpotlightBlockDto>>(
                [new(week, week.AddDays(7), 0, 3), new(week.AddDays(7), week.AddDays(14), 0, 3)]))
            .On(nameof(ISpotlightWriteService.RedeemSlotAsync), Refuse(new SpotlightValidationException(Refused)));
        Script<IRecommendationReadService>().On(nameof(IRecommendationReadService.GetForStoryAsync), Read<List<RecommendationDto>>(
            () => [.. new[] { 5, 6 }.Select(id => ManualTreeTestSupport.MakeRec(id, 7, new UserCardDto(9, "Beta", null, null, [])))]));
        IRenderedComponent<SpotlightRedemptionPage> cut = Render<SpotlightRedemptionPage>();
        await cut.FindAll("button").First(b => b.TextContent.Contains("Candidate")).ClickAsync(new());
        await cut.FindAll("input[name='spotlight-block']")[0].ChangeAsync(new());
        bookings = again.Task;

        Task booking = ClickAsync(cut, "Book the spotlight");
        await cut.FindAll("input[name='spotlight-block']")[1].ChangeAsync(new());
        await cut.FindAll("input[name='spotlight-rec']")[2].ChangeAsync(new());
        again.SetResult(none);
        await booking;

        AssertShown(cut, Refused, reloadFails: false);
        cut.FindAll("input[name='spotlight-block']").Select(i => i.HasAttribute("checked")).Should().Equal(false, true);
        cut.FindAll("input[name='spotlight-rec']").Select(i => i.HasAttribute("checked")).Should().Equal(false, false, true);
    }

    [Fact]
    public async Task ASelectionItsOwnerDeleted_OnItsPermalink()
    {
        Script<ISavedTagSelectionWriteService>().On(nameof(ISavedTagSelectionWriteService.CopyPublicSelectionAsync),
            _ => Task.FromException<int>(new SavedTagSelectionValidationException([Refused])));
        IRenderedComponent<SelectionAdoptButton> cut = Render<SelectionAdoptButton>(p => p.Add(c => c.SelectionId, 5));

        await ClickAsync(cut, "Add to my filters");

        AssertShown(cut, Refused, reloadFails: false);
        cut.FindAll("button").Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AFanonGroupAnotherModeratorLinked_OrWhoseLinkWent(bool linked, bool reloadFails)
    {
        FanonGroupDto unlinked = new("Riley", Tag, 3, 3, LinkedTargetTag: null, 0, 0);
        FanonGroupDto withLink = unlinked with { LinkedTargetTag = Tag, UnnotifiedAuthorCount = 2 };
        FanonGroupDto group = linked ? unlinked : withLink;
        Script<IFanonReadService>()
            .On(nameof(IFanonReadService.GetGroupsAsync), Read<IReadOnlyList<FanonGroupDto>>(() => [group]))
            .On(nameof(IFanonReadService.GetGroupCountAsync), Read(() => 1));
        Script<ITagReadService>();
        object? link = null;
        Script<IFanonWriteService>()
            .On(nameof(IFanonWriteService.LinkGroupAsync), args =>
            {
                link = args[0];
                return Task.FromException<int>(new TagValidationException(Refused));
            })
            .On(nameof(IFanonWriteService.NotifyNewAuthorsAsync), _ => Task.FromException<int>(new KeyNotFoundException()));
        IRenderedComponent<FanonAxisPage> cut = Render<FanonAxisPage>(p => p.Add(c => c.AxisSlug, "characters"));
        if (linked)
        {
            await ClickAsync(cut, "Link to tag…");
            await cut.Find("input[placeholder='New tag name']").ChangeAsync(new() { Value = "Riley" });
        }
        group = linked ? withLink : unlinked;
        FailReloads(reloadFails);

        await ClickAsync(cut, linked ? "Create “Riley” and notify" : "Notify 2 new authors");

        AssertShown(cut, linked ? Refused : Gone, reloadFails);
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Should()
            .Contain(linked == reloadFails ? (linked ? "Create “Riley” and notify" : "Link to tag…") : "Notify 2 new authors",
                "the row offers what the server's state allows, once it is read");
        if (linked)
            link.Should().Be(new FanonLinkCreateDto("Riley", Tag.TagId, null, "Riley"), "the server makes the tag with its link, or neither");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAdoptionWhoseLinkWent(bool reloadFails)
    {
        TagAdoptionPageDto? page = new(Tag, false, [new TagAdoptionRowDto(6, "My Story", "Trainer", "lucario", null, false)]);
        Script<IFanonReadService>().On(nameof(IFanonReadService.GetMyAdoptionPageAsync), Read(() => page));
        Script<IFanonWriteService>()
            .On(nameof(IFanonWriteService.AdoptAsync), _ => Task.FromException<AdoptResultDto>(new KeyNotFoundException()));
        IRenderedComponent<TagAdoptionDetailPage> cut = Render<TagAdoptionDetailPage>(p => p.Add(c => c.TagId, Tag.TagId));
        page = null;
        FailReloads(reloadFails);

        await ClickAsync(cut, "Adopt");

        AssertShown(cut, Gone, reloadFails);
        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Adopt").Should().Be(reloadFails ? 1 : 0);
    }

    [Theory]
    [InlineData("No action", true, false)]
    [InlineData("Hide content", true, false)]
    [InlineData("Ban user", true, false)]
    [InlineData("No action", true, true)]
    [InlineData("Hide content", false, false)]
    [InlineData("Ban user", false, false)]
    public async Task AReportAnotherModeratorResolved_OrStillOpen(string action, bool resolved, bool reloadFails)
    {
        ReportQueueItemDto report = new(1, ReportedEntityType.Story, 42, "A Story", null, "Spam", null, ReportStatusEnum.UnderReview,
            "Reporter", 3, null, DateTime.UtcNow, null, 1);
        Func<object?[], object?> refuse = Refuse(new ModerationValidationException([Refused]));
        Script<IModerationWriteService>()
            .On(nameof(IModerationReadService.GetReportQueueAsync), Read<ReportQueueItemDto[]>(() => [report]))
            .On(nameof(IModerationWriteService.ResolveNoActionAsync), refuse)
            .On(nameof(IModerationWriteService.ResolveWithRemovalAsync), refuse)
            .On(nameof(IModerationWriteService.ApplyAccountActionAsync), refuse);
        IRenderedComponent<ModReportsPage> cut = Render<ModReportsPage>();
        await ClickAsync(cut, "Act");
        if (action == "Ban user") await ClickAsync(cut, action);
        await cut.Find("textarea").ChangeAsync(new() { Value = "Spam." });
        if (resolved) report = report with { Status = ReportStatusEnum.ResolvedNoAction };
        FailReloads(reloadFails);

        await (action == "Ban user"
            ? cut.FindComponent<AccountActionPanel>().FindAll("button")[0].ClickAsync(new())
            : ClickAsync(cut, action));

        AssertShown(cut, Refused, reloadFails);
        bool stillOffered = !resolved || reloadFails;
        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Act").Should().Be(stillOffered ? 1 : 0);
        cut.FindAll("textarea").Select(t => t.GetAttribute("value")).Should().Equal(
            stillOffered ? ["Spam."] : [], "the panel closes with its report, and else keeps what was typed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAccountAnotherModeratorBanned(bool reloadFails)
    {
        UserModerationHistoryDto history = new(42, "SomeUser", null, AccountStatusEnum.Active, null, 0, []);
        Script<IModerationReadService>()
            .On(nameof(IModerationReadService.GetReportQueueAsync), Read(() => Array.Empty<ReportQueueItemDto>()))
            .On(nameof(IModerationReadService.GetUserModerationHistoryAsync), Read<UserModerationHistoryDto?>(() => history));
        Script<IModerationWriteService>()
            .On(nameof(IModerationWriteService.ApplyAccountActionToUserAsync), Refuse(new ModerationValidationException([Refused])));
        Services.AddSingleton<IReportSubmissionService>(new FakeReportSubmissionService { Reasons = [new ReportReasonDto(4, "Harassment", null)] });
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        await ClickAsync(cut, "Ban");
        await cut.Find("textarea").ChangeAsync(new() { Value = "Spam." });
        history = history with { AccountStatus = AccountStatusEnum.Banned };
        FailReloads(reloadFails);

        await cut.FindComponent<AccountActionPanel>().FindAll("button")[0].ClickAsync(new());

        AssertShown(cut, Refused, reloadFails);
        cut.FindAll("button").Count(b => b.TextContent.Trim() == "Reinstate").Should().Be(reloadFails ? 0 : 1, "the page shows the ban");
        cut.Find("textarea").GetAttribute("value").Should().Be("Spam.", "the open panel keeps the typed reason");
    }

    // Another moderator suspends the account while the panel is open. A press names the standing it was drawn beside, one
    // made before the browser had the new standing included.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAccountsStanding_ThatAnotherModeratorChanged_IsNamedOnceItIsShown(bool byReport)
    {
        AccountStatusDto standing = new(AccountStatusEnum.Active, null);
        List<AccountStatusDto> named = [];
        Func<object?[], object?> refuse = args =>
        {
            named.Add(args.OfType<AccountStatusDto>().Single());
            return Task.FromException(new ModerationValidationException([Refused]));
        };
        ReportQueueItemDto[] queue() => [new(1, ReportedEntityType.Story, 42, "A Story", null, "Spam", null, ReportStatusEnum.UnderReview,
            "Reporter", 3, null, DateTime.UtcNow, null, 1, standing)];
        Func<object?[], object?> history = Read<UserModerationHistoryDto?>(
            () => new(42, "SomeUser", null, standing.Status, standing.SuspendedUntilUtc, 0, []));
        Script<IModerationReadService>()
            .On(nameof(IModerationReadService.GetReportQueueAsync), Read(queue))
            .On(nameof(IModerationReadService.GetUserModerationHistoryAsync), history);
        Script<IModerationWriteService>()
            .On(nameof(IModerationReadService.GetReportQueueAsync), Read(queue))
            .On(nameof(IModerationWriteService.ApplyAccountActionAsync), refuse)
            .On(nameof(IModerationWriteService.ApplyAccountActionToUserAsync), refuse);
        Services.AddSingleton<IReportSubmissionService>(new FakeReportSubmissionService { Reasons = [new ReportReasonDto(4, "Harassment", null)] });
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        IRenderedComponent<DynamicComponent> cut = Render<DynamicComponent>(p => p
            .Add(c => c.Type, byReport ? typeof(ModReportsPage) : typeof(ModUsersPage))
            .Add(c => c.Parameters, byReport ? new Dictionary<string, object>() : new() { ["UserId"] = 42 }));
        if (byReport) await ClickAsync(cut, "Act");
        await ClickAsync(cut, byReport ? "Warn user" : "Warn");
        await cut.Find("textarea").ChangeAsync(new() { Value = "Spam." });
        AccountStatusDto before = standing;
        standing = new(AccountStatusEnum.Suspended, new(2099, 1, 31, 12, 0, 0, DateTimeKind.Utc));
        Func<Task> press = cut.FindButton("Confirm").AsDrawn();

        await press();
        await press();
        cut.FindComponent<AccountActionPanel>().Markup.Should().Contain(Refused).And.Contain("Suspended until 2099-01-31 12:00 UTC");
        cut.Find("textarea").GetAttribute("value").Should().Be("Spam.");
        await ClickAsync(cut, "Confirm");

        named.Should().Equal(before, before, standing);
    }

    // The page still shows the first request as pending, or not at all. The refusal has the page read again, so that the
    // next press asks over the refusal it shows.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALinkRejectedSince_IsAskedForAgain_OnceTheRejectionIsShown(bool reloadFails)
    {
        DateTime asked = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        StoryLineageOutgoingDto link = new(1, "Mine", 2, "Theirs", 1, "Prequel", StoryLineageStatus.Pending, asked);
        List<DateTime?> named = [];
        Script<IStoryLineageWriteService>()
            .On(nameof(IStoryLineageReadService.GetManageDataForUserAsync), Read(() => new StoryLineageManageDto([link], [])))
            .On(nameof(IStoryLineageReadService.GetLineageTypesAsync), Read<IReadOnlyList<StoryLineageTypeDto>>(() => [new(1, "Prequel")]))
            .On(nameof(IStoryLineageWriteService.RequestLineageAsync), args =>
            {
                named.Add(((CreateStoryLineageDto)args[0]!).RefusedRequestDate);
                return Task.FromException(new StoryLineageValidationException([Refused]));
            });
        OwnOneStory();
        IRenderedComponent<MyStoryLineagesPage> cut = Render<MyStoryLineagesPage>();
        await cut.Find("#lineage-source-story").ChangeAsync(new() { Value = "1" });
        await cut.Find("#lineage-type").ChangeAsync(new() { Value = "1" });
        await cut.InvokeAsync(() => cut.FindComponent<StoryTitlePicker>().Instance.OnStorySelected.InvokeAsync(new(2, "Theirs", null)));
        link = link with { Status = StoryLineageStatus.Rejected };
        FailReloads(reloadFails);

        await ClickAsync(cut, "Request Link");
        AssertShown(cut, Refused, reloadFails);
        cut.Find("li").TextContent.Should().Contain(reloadFails ? "Pending" : "Rejected");
        await ClickAsync(cut, "Request Link");

        named.Should().Equal(null, reloadFails ? null : asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACreditDeclinedSince_IsSentAgain_OnceTheDeclineIsShown(bool reloadFails)
    {
        DateTime asked = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        StoryAcknowledgmentOutgoingDto credit = new(1, "Mine", 5, "Beta", 1, "Beta Reader", StoryAcknowledgmentStatus.Pending, asked);
        List<DateTime?> named = [];
        Script<IStoryAcknowledgmentWriteService>()
            .On(nameof(IStoryAcknowledgmentReadService.GetManageDataForUserAsync), Read(() => new StoryAcknowledgmentManageDto([credit], [])))
            .On(nameof(IStoryAcknowledgmentReadService.GetAcknowledgmentRolesAsync),
                Read<IReadOnlyList<AcknowledgmentRoleDto>>(() => [new(1, "Beta Reader")]))
            .On(nameof(IStoryAcknowledgmentWriteService.RequestAcknowledgmentAsync), args =>
            {
                named.Add(((CreateStoryAcknowledgmentDto)args[0]!).RefusedRequestDate);
                return Task.FromException(new StoryAcknowledgmentValidationException([Refused]));
            });
        OwnOneStory();
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        IRenderedComponent<MyAcknowledgmentsPage> cut = Render<MyAcknowledgmentsPage>();
        await cut.Find("#ack-story").ChangeAsync(new() { Value = "1" });
        await cut.Find("#ack-role").ChangeAsync(new() { Value = "1" });
        await cut.InvokeAsync(() => cut.FindComponent<UserPicker>().Instance.OnUserSelected.InvokeAsync(new(5, "Beta", null, null, [])));
        credit = credit with { Status = StoryAcknowledgmentStatus.Declined };
        FailReloads(reloadFails);

        await ClickAsync(cut, "Send Credit");
        AssertShown(cut, Refused, reloadFails);
        cut.Find("li").TextContent.Should().Contain(reloadFails ? "Pending" : "Declined");
        await ClickAsync(cut, "Send Credit");

        named.Should().Equal(null, reloadFails ? null : asked);
    }

    private void OwnOneStory() => Script<IStoryReadService>()
        .On(nameof(IStoryReadService.GetStoryIdsByAuthorAsync), _ => Task.FromResult<IReadOnlyList<int>>([1]))
        .On(nameof(IStoryReadService.GetListingsByIdsAsync), _ => Task.FromResult(new[] { StoryListingTestSupport.MakeStory(1) }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStandingAnotherModeratorRevoked(bool reloadFails)
    {
        UserModerationHistoryDto history = new(42, "SomeUser", null, AccountStatusEnum.Active, null, 0, []);
        List<bool> sent = [];
        Script<IModerationReadService>()
            .On(nameof(IModerationReadService.GetReportQueueAsync), Read(() => Array.Empty<ReportQueueItemDto>()))
            .On(nameof(IModerationReadService.GetUserModerationHistoryAsync), Read<UserModerationHistoryDto?>(() => history));
        Script<IModerationWriteService>().On(nameof(IModerationWriteService.SetCanAutoApproveAsync), args =>
        {
            sent.Add((bool)args[1]!);
            return Task.FromException(new ModerationValidationException([Refused]));
        });
        Services.AddSingleton<IReportSubmissionService>(new FakeReportSubmissionService { Reasons = [new ReportReasonDto(4, "Harassment", null)] });
        Services.AddSingleton<IUserProfileReadService>(new FakeUserProfileReadService());
        IRenderedComponent<ModUsersPage> cut = Render<ModUsersPage>(p => p.Add(c => c.UserId, 42));
        await ClickAsync(cut, "Revoke auto-approve");
        await cut.Find("#auto-approve-reason").ChangeAsync(new() { Value = "Spam." });
        history = history with { CanAutoApprove = false };
        FailReloads(reloadFails);

        await ClickAsync(cut, "Confirm");

        AssertShown(cut, Refused, reloadFails);
        cut.Find("[data-testid='trust-line']").TextContent.Should().Contain(reloadFails ? "auto-approve on" : "auto-approve off");
        cut.Find("#auto-approve-reason").GetAttribute("value").Should().Be("Spam.", "the open form keeps the typed reason");
        cut.Find("label[for='auto-approve-reason']").TextContent.Should().Contain("revoking");

        await ClickAsync(cut, "Confirm");

        sent.Should().Equal([false, false], "the reason was typed for a revoke, and never restores");
    }

    [Theory]
    [InlineData("Move down", false)]
    [InlineData("Move down", true)]
    [InlineData("Add", false)]
    [InlineData("Add", true)]
    public async Task ASeriesAnotherTabChanged(string action, bool reloadFails)
    {
        List<int> members = [1, 2];
        List<int> mine = [1, 2, 3];
        Script<ISeriesWriteService>()
            .On(nameof(ISeriesReadService.GetSeriesByIdAsync), Read<SeriesDetailDto?>(
                () => new(5, "Saga", null, 3, "viewer", DateTime.UtcNow, members)))
            .On(nameof(ISeriesWriteService.SwapStoriesAsync), Refuse(new SeriesValidationException([Refused])))
            .On(nameof(ISeriesWriteService.AddStoryAsync), Refuse(new KeyNotFoundException()));
        Script<IStoryReadService>()
            .On(nameof(IStoryReadService.GetStoryIdsByAuthorAsync), _ => Task.FromResult<IReadOnlyList<int>>(mine))
            .On(nameof(IStoryReadService.GetListingsByIdsAsync), args => Task.FromResult(
                ((IReadOnlyList<int>)args[0]!).Select(id => StoryListingTestSupport.MakeStory(id)).ToArray()));
        IRenderedComponent<SeriesCreateEditPage> cut = Render<SeriesCreateEditPage>(p => p.Add(c => c.SeriesId, 5));
        if (action == "Add") await cut.Find("#series-add-story").ChangeAsync(new() { Value = "3" });
        members = [1];
        mine = [1, 2];
        FailReloads(reloadFails);

        await (action == "Add" ? ClickAsync(cut, "Add") : cut.Find("[aria-label='Move down']").ClickAsync(new()));

        AssertShown(cut, action == "Add" ? Gone : Refused, reloadFails);
        cut.FindAll("ol li").Should().HaveCount(reloadFails ? 2 : 1);
        cut.FindAll("#series-add-story option[value='3']").Should().HaveCount(reloadFails ? 1 : 0, "the picked story is gone");
        if (!reloadFails) cut.FindButton("Add").HasAttribute("disabled").Should().BeTrue("no story is picked any more");
    }

    // An edit was answered as a post that is not the author's, whose message took the place of the form.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AStoryDeletedWhileAPostThatLinksItWasWritten(bool isNew, bool reloadFails)
    {
        List<int> mine = [1, 2];
        List<(string Title, int? StoryId)> sent = [];
        Task<int> Save(string title, int? storyId)
        {
            sent.Add((title, storyId));
            return sent.Count == 1 ? Task.FromException<int>(LinkedStoryRefused) : Task.FromResult(9);
        }
        IRenderedComponent<BlogPostEditorPage> cut = OpenAPost(isNew ? null : 9, () => mine, Save);
        if (isNew) await cut.Find("#blogpost-linked-story").ChangeAsync(new() { Value = "2" });
        await cut.Find("#blogpost-title").ChangeAsync(new() { Value = "Typed" });
        mine = [1];
        FailReloads(reloadFails);

        await cut.Find("form").SubmitAsync();

        AssertShown(cut, "its linked story, Story 2, is no longer one of yours", reloadFails);
        if (reloadFails) cut.Find("form [role='alert']").TextContent.Should().MatchRegex("(?s)no longer one of yours.*The list of stories to link is out of date");
        cut.FindAll("#blogpost-linked-story option[value='2']").Should().HaveCount(reloadFails ? 1 : 0);
        await cut.Find("form").SubmitAsync();
        sent.Should().Equal([("Typed", 2), ("Typed", null)], "the form keeps all but the link");
    }

    // Backed up, this tab's text would be offered as an unsaved draft once another tab has stored a newer one. A link
    // picked in place of the stored one is a change of the author's.
    [Theory]
    [InlineData(2, false)]
    [InlineData(1, true)]
    public async Task ALinkedStoryThePageLetGo_IsBackedUp_OnlyWhereTheAuthorHadPickedIt(int linked, bool backedUp)
    {
        IRenderedComponent<BlogPostEditorPage> cut = OpenAPost(9, () => [1, 2], (_, _) => Task.FromException<int>(LinkedStoryRefused));
        await cut.Find("#blogpost-linked-story").ChangeAsync(new() { Value = $"{linked}" });
        await cut.Find("form").SubmitAsync();
        cut.Markup.Should().Contain($"Story {linked}, is no longer one of yours");

        await cut.BackUpDraftAsync();

        JSInterop.Invocations["canalaveDeviceStore.save"].Should().HaveCount(backedUp ? 1 : 0);
    }

    private static BlogPostValidationException LinkedStoryRefused => new([BlogPostValidations.LinkedStoryRefusal]);

    /// <summary>Opens a new post, or the stored post 9, which links story 2.</summary>
    private IRenderedComponent<BlogPostEditorPage> OpenAPost(int? blogPostId, Func<IReadOnlyList<int>> mine, Func<string, int?, Task<int>> save)
    {
        Script<IStoryReadService>()
            .On(nameof(IStoryReadService.GetStoryIdsByAuthorAsync), Read(mine))
            .On(nameof(IStoryReadService.GetListingsByIdsAsync), args => Task.FromResult(
                ((IReadOnlyList<int>)args[0]!).Select(id => StoryListingTestSupport.MakeStory(id, $"Story {id}")).ToArray()));
        Script<IPollWriteService>().On(nameof(IPollReadService.GetPollsForBlogPostAsync), _ => Task.FromResult<PollDto[]>([]));
        Script<IBlogPostWriteService>()
            .On(nameof(IBlogPostWriteService.GetForEditAsync), _ => Task.FromResult<BlogPostEditDto?>(
                new BlogPostEditDto(9, 3, "A post", "<p>Body.</p>", Rating.E, HasSpoilers: false, StoryId: 2, IsPublished: true)))
            .On(nameof(IBlogPostWriteService.UpdateBlogPostAsync), args => args[0] is UpdateBlogPostDto dto ? save(dto.Title, dto.StoryId) : null)
            .On(nameof(IBlogPostWriteService.CreateProfileBlogPostAsync), args => args[0] is CreateProfileBlogPostDto dto ? save(dto.Title, dto.StoryId) : null);
        Services.AddScoped<DeviceStore>();
        return Render<BlogPostEditorPage>(p => p.Add(c => c.BlogPostId, blogPostId));
    }

    private static CommentDto Comment(long id) =>
        new(id, null, 3, "viewer", null, $"<p>Comment {id}</p>", DateTime.UtcNow, 0, false, false, null);

    [Theory]
    [InlineData("Like", false)]
    [InlineData("Edit", false)]
    [InlineData("Edit", true)]
    [InlineData("Delete", false)]
    [InlineData("Delete", true)]
    public async Task ACommentDeletedOrRemovedMeanwhile(string action, bool reloadFails)
    {
        CommentPageDto page = new([Comment(1), Comment(2)], 2);
        Script<ICommentWriteService>()
            .On(nameof(ICommentReadService.GetChapterCommentsAsync), Read(() => page))
            .On(nameof(ICommentWriteService.SetLikeAsync), _ => Task.FromException<LikeResultDto>(new KeyNotFoundException()))
            .On(nameof(ICommentWriteService.EditCommentAsync), Refuse(new KeyNotFoundException()))
            .On(nameof(ICommentWriteService.DeleteCommentAsync), Refuse(new KeyNotFoundException()));
        Services.AddSingleton<IReportSubmissionService>(new FakeReportSubmissionService());
        IRenderedComponent<CommentSection> cut = Render<CommentSection>(p => p.Add(c => c.ChapterId, 1).Add(c => c.CurrentUserId, 3));
        if (action != "Like") await cut.Find($"[aria-label='{action} comment']").ClickAsync(new());
        page = new([Comment(2)], 1);
        FailReloads(reloadFails);

        await (action switch
        {
            "Like" => cut.Find("[aria-label='Like comment']"),
            "Edit" => cut.Find("[aria-label='Save']"),
            _ => cut.FindComponent<ConfirmDialog>().FindAll("button")[1],
        }).ClickAsync(new());

        AssertShown(cut, Gone, reloadFails);
        cut.FindAll("[aria-label='Delete comment']").Should().HaveCount(reloadFails ? 2 : 1);
        cut.FindAll("[aria-label='Save']").Should().BeEmpty("there is nothing left to save the edit to");
        cut.Markup.Should().Contain("Comment 2");
    }

    [Fact]
    public async Task AReplyToACommentDeletedMeanwhile_IsGivenBack_AndTheCommentGoes()
    {
        JSInterop.Setup<string>("canalaveEditor.getHtml", _ => true).SetResult("<p>Typed reply</p>");
        CommentPageDto page = new([Comment(1)], 1);
        Script<ICommentWriteService>()
            .On(nameof(ICommentReadService.GetChapterCommentsAsync), Read(() => page))
            .On(nameof(ICommentWriteService.PostChapterCommentAsync), _ => Task.FromException<long>(new KeyNotFoundException()));
        Services.AddSingleton<IReportSubmissionService>(new FakeReportSubmissionService());
        IRenderedComponent<CommentSection> cut = Render<CommentSection>(p => p.Add(c => c.ChapterId, 1).Add(c => c.CurrentUserId, 3));
        await cut.Find("[aria-label='Reply to comment']").ClickAsync(new());
        page = new([], 0);

        await cut.Find("[aria-label='Reply']").ClickAsync(new());

        AssertShown(cut, Gone, reloadFails: false);
        cut.FindAll("[aria-label='Reply to comment']").Should().BeEmpty("the comment is gone");
        cut.Find("[role=dialog]").TextContent.Should().Contain("Typed reply", "it goes with its comment, so it is given back");
    }

    private static PollDto Poll(PollStatus status) => new(
        PollId: 7, PollName: "Favorite region", Description: null, DateOpened: DateTime.UtcNow.AddDays(-1), DateClosed: null,
        AllowMultiple: false, ResultsVisibility: PollResultsVisibility.Always, AnonymityMode: PollAnonymityMode.Public,
        OwnerId: 3, OwnerUserName: "viewer", IsArchived: false, BlogPostId: null, Status: status, ResultsVisibleToViewer: true,
        ConfigLocked: false, ViewerVotedOptionIds: [], ViewerVotedAnonymously: false, TotalVoterCount: 0,
        Options: [new PollOptionResultDto(70, "Sinnoh", 0, 0, []), new PollOptionResultDto(71, "Johto", 1, 0, [])]);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task APollAnotherModeratorClosedOrDeleted(bool deleted, bool reloadFails)
    {
        PollDto? stored = Poll(PollStatus.Open);
        Script<IPollWriteService>()
            .On(nameof(IPollReadService.GetSitePollsAsync), Read<PollDto[]>(() => [stored!]))
            .On(nameof(IPollReadService.GetPollAsync), Read(() => stored))
            .On(nameof(IPollWriteService.ClosePollAsync),
                Refuse(deleted ? new KeyNotFoundException() : new PollValidationException(Refused)));
        IRenderedComponent<PollsPage> cut = Render<PollsPage>();
        stored = deleted ? null : Poll(PollStatus.Closed);
        FailReloads(reloadFails);

        await ClickAsync(cut, "Close now");
        await ClickAsync(cut, "Close poll");

        AssertShown(cut, deleted ? Gone : Refused, reloadFails);
        cut.Markup.Should().Contain("Favorite region");
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Where(t => t is "Close now" or "Delete")
            .Should().HaveCount(reloadFails ? 2 : deleted ? 0 : 1, "a closed poll can still be deleted and a gone one offers nothing");
    }

    [Fact]
    public async Task APollAnotherModeratorClosedAndArchived_KeepsTheRefusalWhereItWas()
    {
        PollDto stored = Poll(PollStatus.Open);
        Script<IPollWriteService>()
            .On(nameof(IPollReadService.GetSitePollsAsync), Read<PollDto[]>(() => [stored]))
            .On(nameof(IPollReadService.GetPollAsync), Read<PollDto?>(() => stored))
            .On(nameof(IPollWriteService.ClosePollAsync), Refuse(new PollValidationException(Refused)));
        IRenderedComponent<PollsPage> cut = Render<PollsPage>();
        stored = Poll(PollStatus.Closed) with { IsArchived = true };

        await ClickAsync(cut, "Close now");
        await ClickAsync(cut, "Close poll");

        AssertShown(cut, Refused, reloadFails: false);
        cut.FindAll("details").Should().BeEmpty("moving the poll among the archived ones would take the refusal with it");
        cut.FindAll("button").Select(b => b.TextContent.Trim()).Should().Equal("New Site Poll");
    }

    [Fact]
    public async Task ALateVoteOnTheHomePage_KeepsTheClosedPollWithItsRefusal()
    {
        IRenderedComponent<HomePage> cut = await VoteOnTheHomePageAsync(
            Task.FromException<PollDto?>(new PollValidationException(Refused)), after: Poll(PollStatus.Closed));

        AssertShown(cut, Refused, reloadFails: false);
        cut.Markup.Should().Contain("Favorite region").And.NotContain("The next poll");
        cut.FindAll("button").Should().BeEmpty("a closed poll takes no vote");
    }

    [Fact]
    public async Task APollDeletedRightAfterAVoteOnTheHomePage_IsNotLeftThere()
    {
        IRenderedComponent<HomePage> cut = await VoteOnTheHomePageAsync(Task.FromResult<PollDto?>(null), after: null);

        cut.Markup.Should().NotContain("Favorite region").And.NotContain("The next poll");
        cut.FindAll("[role=alert]").Should().BeEmpty("the vote was stored");
    }

    private async Task<IRenderedComponent<HomePage>> VoteOnTheHomePageAsync(Task<PollDto?> answer, PollDto? after)
    {
        PollDto? stored = Poll(PollStatus.Open);
        IPollWriteService polls = ScriptedProxy.Create<IPollWriteService>(out ScriptedProxy script);
        script
            .On(nameof(IPollReadService.GetSitePollsAsync),
                _ => Task.FromResult<PollDto[]>([stored!, Poll(PollStatus.Open) with { PollId = 8, PollName = "The next poll" }]))
            .On(nameof(IPollReadService.GetPollAsync), _ => Task.FromResult(stored))
            .On(nameof(IPollWriteService.VoteAsync), _ => answer);
        Services.AddSingleton(polls);
        Services.AddSingleton<IPollReadService>(polls);
        Services.AddSingleton<IPublicUrlProvider>(new PublicUrlProvider("https://test.local"));
        ComponentFactories.AddStub<DevLoginBar>();
        ComponentFactories.AddStub<CommunitySpotlightDisplay>();
        IRenderedComponent<HomePage> cut = Render<HomePage>();
        await cut.FindAll("input[type=radio]")[0].ChangeAsync(new());
        stored = after;

        await ClickAsync(cut, "Vote");
        return cut;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task APollClosedWhileItWasEdited(bool inABlogPost, bool reloadFails)
    {
        PollDto stored = Poll(PollStatus.Open);
        Script<IPollWriteService>()
            .On(nameof(IPollReadService.GetSitePollsAsync), Read<PollDto[]>(() => [stored]))
            .On(nameof(IPollReadService.GetPollsForBlogPostAsync), Read<PollDto[]>(() => [stored]))
            .On(nameof(IPollWriteService.UpdatePollAsync), Refuse(new PollValidationException(Refused)));

        if (inABlogPost)
        {
            Script<IBlogPostWriteService>().On(nameof(IBlogPostWriteService.GetForEditAsync), _ => Task.FromResult<BlogPostEditDto?>(
                new BlogPostEditDto(9, 3, "A post", "<p>Body.</p>", Rating.E, HasSpoilers: false, StoryId: null, IsPublished: true)));
            Services.AddScoped<DeviceStore>();
            await SaveAsync(Render<BlogPostEditorPage>(p => p.Add(c => c.BlogPostId, 9)));
        }
        else
        {
            await SaveAsync(Render<PollsPage>());
        }

        async Task SaveAsync<T>(IRenderedComponent<T> cut) where T : class, IComponent
        {
            await ClickAsync(cut, "Edit");
            stored = Poll(PollStatus.Closed);
            FailReloads(reloadFails);

            await cut.FindComponent<PollEditorForm>().FindAll("button")
                .First(b => b.TextContent.Trim() == "Save Changes").ClickAsync(new());

            AssertShown(cut, Refused, reloadFails);
            cut.FindComponent<PollEditorForm>().Should().NotBeNull("the editor keeps what was typed");
            cut.FindAll("button").Count(b => b.TextContent.Trim() == "Edit").Should().Be(reloadFails ? 1 : 0);
        }
    }

    // The editor went on sending the setting that a vote had locked, or the option that was gone, and was refused each time.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task APollVotedOn_OrLackingAnOption_WhileItWasEdited(bool inABlogPost, bool votedOn)
    {
        PollOptionResultDto[] options = [new(70, "Sinnoh", 0, 0, []), new(71, "Johto", 1, 0, []), new(72, "Kanto", 2, 0, [])];
        PollDto stored = Poll(PollStatus.Open) with { Options = options };
        List<PollEditDto> sent = [];
        Script<IPollWriteService>()
            .On(nameof(IPollReadService.GetSitePollsAsync), Read<PollDto[]>(() => [stored]))
            .On(nameof(IPollReadService.GetPollsForBlogPostAsync), Read<PollDto[]>(() => [stored]))
            .On(nameof(IPollWriteService.UpdatePollAsync), args =>
            {
                sent.Add((PollEditDto)args[1]!);
                return sent.Count == 1 ? Task.FromException(new PollValidationException(Refused)) : Task.CompletedTask;
            });
        Script<IBlogPostWriteService>().On(nameof(IBlogPostWriteService.GetForEditAsync), _ => Task.FromResult<BlogPostEditDto?>(
            new BlogPostEditDto(9, 3, "A post", "<p>Body.</p>", Rating.E, HasSpoilers: false, StoryId: null, IsPublished: true)));
        Services.AddScoped<DeviceStore>();
        IRenderedComponent<DynamicComponent> cut = Render<DynamicComponent>(p => p
            .Add(c => c.Type, inABlogPost ? typeof(BlogPostEditorPage) : typeof(PollsPage))
            .Add(c => c.Parameters, inABlogPost ? new Dictionary<string, object> { ["BlogPostId"] = 9 } : null));
        await ClickAsync(cut, "Edit");
        IRenderedComponent<PollEditorForm> form = cut.FindComponent<PollEditorForm>();
        await form.Find("input[maxlength='256']").ChangeAsync(new() { Value = "Typed" });
        await form.FindAll("select")[1].ChangeAsync(new() { Value = "AfterClose" });
        stored = votedOn ? stored with { ConfigLocked = true } : stored with { Options = options[..2] };

        await ClickAsync(form, "Save Changes");

        AssertShown(cut, Refused, reloadFails: false);
        form.FindAll("select")[1].HasAttribute("disabled").Should().Be(votedOn);
        await ClickAsync(form, "Save Changes");
        sent.Should().HaveCount(2);
        sent[1].PollName.Should().Be("Typed");
        sent[1].ResultsVisibility.Should().Be(votedOn ? PollResultsVisibility.Always : PollResultsVisibility.AfterClose, "only a vote locks it");
        sent[1].Options.Select(o => o.PollOptionId).Should().Equal(votedOn ? [70, 71, 72] : [70, 71]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheVotesOfARemovedOption_AreAskedAboutBeforeTheSave_AlsoThoseCastSince(bool inABlogPost)
    {
        PollOptionResultDto sinnoh = new(70, "Sinnoh", 0, 0, []), johto = new(71, "Johto", 1, 0, []), kanto = new(72, "Kanto", 2, 1, []),
            hoenn = new(73, "Hoenn", 3, 0, []);
        PollDto stored = Poll(PollStatus.Open) with { Options = [sinnoh, johto, kanto, hoenn] }, other = Poll(PollStatus.Open) with { PollId = 8 };
        List<Dictionary<int, int>> sent = [];
        Script<IPollWriteService>()
            .On(nameof(IPollReadService.GetSitePollsAsync), Read<PollDto[]>(() => [stored, other]))
            .On(nameof(IPollReadService.GetPollsForBlogPostAsync), Read<PollDto[]>(() => [stored, other]))
            .On(nameof(IPollWriteService.UpdatePollAsync), args =>
            {
                sent.Add(new(((PollEditDto)args[1]!).RemovedOptionVotes));
                return sent.Count < 3 ? Task.FromException(new PollValidationException(Refused)) : Task.CompletedTask;
            });
        Script<IBlogPostWriteService>().On(nameof(IBlogPostWriteService.GetForEditAsync), _ => Task.FromResult<BlogPostEditDto?>(
            new BlogPostEditDto(9, 3, "A post", "<p>Body.</p>", Rating.E, HasSpoilers: false, StoryId: null, IsPublished: true)));
        Services.AddScoped<DeviceStore>();
        IRenderedComponent<DynamicComponent> cut = Render<DynamicComponent>(p => p
            .Add(c => c.Type, inABlogPost ? typeof(BlogPostEditorPage) : typeof(PollsPage))
            .Add(c => c.Parameters, inABlogPost ? new Dictionary<string, object> { ["BlogPostId"] = 9 } : null));
        async Task<IRenderedComponent<PollEditorForm>> SaveWithoutTwoAsync()
        {
            await ClickAsync(cut, "Edit");
            IRenderedComponent<PollEditorForm> opened = cut.FindComponent<PollEditorForm>();
            await opened.FindAll("button[title='Remove option']")[2].ClickAsync(new());
            await opened.FindAll("button[title='Remove option']")[1].ClickAsync(new());
            await ClickAsync(opened, "Save Changes");
            return opened;
        }

        IRenderedComponent<PollEditorForm> form = await SaveWithoutTwoAsync();
        form.Find("[role=dialog] p").TextContent.Should().Be("\"Kanto\" and its 1 vote will be deleted. This cannot be undone.");
        await cut.FindAll("button").Last(b => b.TextContent.Trim() == "Edit").ClickAsync(new());
        cut.FindAll("[role=dialog]").Should().ContainSingle("the question about the save makes way for the one about the form");
        await ClickAsync(form, "Discard");
        cut.FindAll("[role=dialog]").Should().BeEmpty("the other poll's editor asks nothing about this one's votes");

        form = await SaveWithoutTwoAsync();
        await form.FindAll("[role=dialog] button")[0].ClickAsync(new()); // Cancel
        form.FindAll("[role=dialog]").Should().BeEmpty();
        sent.Should().BeEmpty("the save was not agreed to");

        stored = stored with { Options = [sinnoh, johto with { VoteCount = 2 }, kanto, hoenn] };
        await ClickAsync(form, "Save Changes");
        await ClickAsync(form, "Remove and save");
        AssertShown(cut, Refused, reloadFails: false);
        await ClickAsync(form, "Save Changes");
        form.Find("[role=dialog] p").TextContent.Should().StartWith("\"Johto\" and its 2 votes, \"Kanto\" and its 1 vote will be deleted.");
        stored = stored with { Options = [sinnoh, johto, kanto with { VoteCount = 0 }, hoenn] };
        await ClickAsync(form, "Remove and save");
        await ClickAsync(form, "Save Changes");

        sent.Should().BeEquivalentTo([new Dictionary<int, int> { [71] = 0, [72] = 1 }, new() { [71] = 2, [72] = 1 }, new() { [71] = 0, [72] = 0 }],
            "the votes withdrawn since the refused save were not agreed to for the next");
        cut.FindComponents<PollEditorForm>().Should().BeEmpty("the third save was accepted");
    }
}
