using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A page that runs on the server ends with the session's cookie, though its circuit never sees that: within the half hour
/// of the change that ends the session, however late in it the page was opened, and not where the session has changed the
/// password itself; and at once where its browser has logged out. The circuit is stood in for by what it has of the sign-in.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class CircuitSessionTests(PostgresFixture postgres, EndedSessionTests.CookieHost host)
    : IntegrationTestBase(postgres), IClassFixture<EndedSessionTests.CookieHost>
{
    [Theory]
    [InlineData(1)]
    [InlineData(-1)] // it came due between the page's connection and its circuit
    public async Task ABannedMembersPage_OpenedLongAfterItsCookiesLastCheck_EndsWhenTheCookiesNextIsDue_AndSavesNothingMore(
        int secondsUntilDue)
    {
        int userId = await SeedUserAsync("banned");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            User member = (await users.FindByIdAsync(userId.ToString()))!;
            member.AccountStatus = AccountStatusEnum.Banned;
            (await users.UpdateSecurityStampAsync(member)).Succeeded.Should().BeTrue();
        }

        using Page page = Open(browser.Session(), browser, secondsUntilDue);
        page.Member.RequireUserId().Should().Be(userId);

        await page.EndedAsync();

        FluentActions.Invoking(() => page.Member.RequireUserId()).Should().Throw<SessionExpiredException>();
        page.Answers.Should().Be(0, "a browser that never answers must not keep a banned member's page longer");
    }

    [Fact]
    public async Task ANewPassword_LeavesTheOpenPagesOfItsOwnSession_AndEndsThoseOfAnother_AndOfACopyOfItsCookie()
    {
        int userId = await SeedUserAsync("renewing");
        using SessionRenewalTests.Browser own = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using SessionRenewalTests.Browser other = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using SessionRenewalTests.Browser copy = SessionRenewalTests.Open(host.Factory);
        copy.Cookies.Container.Add(own.Client.BaseAddress!, own.Cookies.Container.GetCookies(own.Client.BaseAddress!));
        ClaimsPrincipal before = own.Session();
        SetActiveUser(userId);
        (await RefusedAccountChangeTests.SubmitAsync(own.Client, "/Account/Manage/ChangePassword", "change-password", new()
        {
            ["Input.OldPassword"] = "Password123!", ["Input.NewPassword"] = "Password456!", ["Input.ConfirmPassword"] = "Password456!",
        })).Headers.Location!.AbsolutePath.Should().Be("/Account/Manage/ChangePassword");
        using Page ownPage = Open(before, own, losesTheFirstQuestion: true),
            othersPage = Open(other.Session(), other),
            copysPage = Open(copy.Session(), copy);

        await othersPage.EndedAsync();
        await copysPage.EndedAsync();
        await ownPage.AnsweredAsync();

        // It was asked for the second time when the others were, so by now it would have ended with them, or been asked again
        // were its next check not half an hour away.
        await Task.Delay(1500);
        ownPage.Member.RequireUserId().Should().Be(userId);
        ownPage.Answers.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // without a log-out before
    public async Task ALogOut_HasTheOpenPagesOfItsBrowserRefuseAtOnce_AndSignsThemOutAsTheyAreLeft_AndNoOtherBrowsers(bool bySomeoneElsesLogin)
    {
        int userId = await SeedUserAsync("leaving");
        int nextId = await SeedUserAsync("next");
        using SessionRenewalTests.Browser own = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using SessionRenewalTests.Browser other = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        // It is one session, however often its claims are made anew.
        using Page first = Open(own.Session(), own, secondsUntilDue: 600);
        string? claimsMadeAt = own.Claim(ApplicationUserClaimsPrincipalFactory.MadeAt);
        (await RefusedAccountChangeTests.SubmitAsync(own.Client, "/Account/Manage", "profile", new() { ["Input.PhoneNumber"] = "" })).Dispose();
        own.Claim(ApplicationUserClaimsPrincipalFactory.MadeAt).Should().NotBe(claimsMadeAt);
        using Page renewed = Open(own.Session(), own, secondsUntilDue: 600);
        await PassTheStampCheckAsync(own);
        using Page rechecked = Open(own.Session(), own, secondsUntilDue: 600);
        await SessionRenewalTests.LogInAsync(own, userId);
        using Page again = Open(own.Session(), own, secondsUntilDue: 600), others = Open(other.Session(), other, secondsUntilDue: 600);
        using SessionRenewalTests.Browser givenUp = SessionRenewalTests.Open(host.Factory);
        givenUp.Cookies.Container.Add(own.Client.BaseAddress!, own.Cookies.Container.GetCookies(own.Client.BaseAddress!));
        Page[] pages = [first, renewed, rechecked, again];
        pages.Should().AllSatisfy(page => page.Member.RequireUserId().Should().Be(userId));

        if (bySomeoneElsesLogin) await SessionRenewalTests.LogInAsync(own, nextId);
        else (await RefusedAccountChangeTests.SubmitAsync(own.Client, "/Account/Manage", null, new() { ["returnUrl"] = "" }, sendTo: "/Account/Logout")).Dispose();

        foreach (Page page in pages)
        {
            FluentActions.Invoking(() => page.Member.RequireUserId()).Should().Throw<SessionExpiredException>();
            page.IsSignedOut.Should().BeFalse("what is typed in it would go with it");
            page.GoOn();
            page.IsSignedOut.Should().BeTrue();
            page.Member.SessionEnded.Should().BeTrue();
        }
        others.GoOn();
        others.IsSignedOut.Should().BeFalse();
        others.Member.RequireUserId().Should().Be(userId);

        // One that was still connecting, and that nobody touches.
        using Page late = Open(givenUp.Session(), own);
        late.Member.SessionEnded.Should().BeTrue();
        await late.EndedAsync();
        late.Answers.Should().Be(0);

        (await givenUp.Client.GetStringAsync("/Account/SessionStamp")).Should().BeEmpty("the cookie is still sent where the answer was dropped");
        (await other.Client.GetStringAsync("/Account/SessionStamp")).Should().NotBeEmpty();
    }

    [Fact]
    public async Task WhatOnlyAnAuthorMayOpenOrChange_SaysThatTheSessionHasEnded_NotThatItIsNotTheirs()
    {
        int userId = await SeedUserAsync("author");
        int storyId = await SeedStoryAsync(userId);
        int postId = await SeedProfileBlogPostAsync(userId);
        SetActiveUser(userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        IServiceProvider services = scope.ServiceProvider;
        int chapterId = await services.GetRequiredService<IChapterWriteService>()
            .CreateChapterAsync(new() { StoryId = storyId, ChapterText = "<p>A draft.</p>" });
        long contentId = await services.GetRequiredService<ApplicationDbContext>().ChapterContents
            .Where(c => c.ChapterId == chapterId).Select(c => c.ChapterContentId).SingleAsync();
        IStoryReadService stories = services.GetRequiredService<IStoryReadService>();
        IStoryWriteService storyWrites = services.GetRequiredService<IStoryWriteService>();
        IPollWriteService polls = services.GetRequiredService<IPollWriteService>();
        int pollId = await polls.CreateBlogPostPollAsync(postId, new() { PollName = "Which?", Options = [new(null, "This"), new(null, "That")] });
        StoryEditDTO edit = (await stories.GetStoryForEditAsync(storyId))!;
        edit.StoryTags = [new StoryTagDTO { TagTypeEnum = TagTypeEnum.Setting }, new StoryTagDTO { TagTypeEnum = TagTypeEnum.Genre }];

        SetActiveUser(FakeActiveUserContext.Anonymous());
        Factory.Services.GetRequiredService<FakeActiveUserContext>().SessionEnded = true;

        foreach (Func<Task> act in new Func<Task>[]
                 {
                     () => stories.GetStoryForEditAsync(storyId),
                     () => stories.GetListingsByIdsAsync([storyId], personalScope: true),
                     () => services.GetRequiredService<IChapterReadService>().GetChapterForEditAsync(contentId),
                     () => services.GetRequiredService<IBlogPostReadService>().GetForEditAsync(postId),
                     () => storyWrites.UpdateStoryAsync(edit),
                     () => storyWrites.RemoveCoverArtAsync(storyId),
                     () => polls.ClosePollAsync(pollId),
                 })
            await act.Should().ThrowAsync<SessionExpiredException>();
    }

    [Fact]
    public async Task WhatAMemberHas_IsNotSaidToBeNoneOrGone_OnAPageStillOpen_AndAStrangerIsToldAsBefore()
    {
        SetActiveUser(await SeedUserAsync("owner"));
        using IServiceScope scope = Factory.Services.CreateScope();
        IServiceProvider services = scope.ServiceProvider;
        ICustomListWriteService lists = services.GetRequiredService<ICustomListWriteService>();
        int listId = await lists.CreateListAsync("Mine", isPublic: false);
        int publicListId = await lists.CreateListAsync("For all", isPublic: true);
        INotificationReadService notifications = services.GetRequiredService<INotificationReadService>();
        ISavedTagSelectionReadService selections = services.GetRequiredService<ISavedTagSelectionReadService>();
        IExternalVerificationReadService accounts = services.GetRequiredService<IExternalVerificationReadService>();
        Func<Task>[] reads =
        [
            () => notifications.GetFeedAsync(1, 10, NotificationFeedOrder.OldestUnreadFirst),
            () => lists.GetMyListMembershipsAsync(1),
            () => lists.GetListDetailAsync(listId),
            () => lists.GetListStoryIdsAsync(listId, CustomListSortEnum.TitleAsc),
            () => selections.GetMySelectionsAsync(SavedTagSelectionSortEnum.NicknameAsc),
            () => selections.GetSelectionDetailAsync(1),
            () => accounts.GetMyExternalAccountsAsync(),
        ];

        SetActiveUser(FakeActiveUserContext.Anonymous());
        foreach (Func<Task> read in reads) await read.Should().NotThrowAsync();

        Factory.Services.GetRequiredService<FakeActiveUserContext>().SessionEnded = true;
        foreach (Func<Task> read in reads) await read.Should().ThrowAsync<SessionExpiredException>();
        (await lists.GetListDetailAsync(publicListId)).Should().NotBeNull();
    }

    [Fact]
    public async Task APrivateProfile_IsNotReadForAPageThatStillTakesItsViewerForTheOwner()
    {
        int userId = await SeedUserAsync("private");
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext writeDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await writeDb.Users.FindAsync(userId))!.PrivacySettings.ProfileVisibility = ProfileVisibility.Private;
        await writeDb.SaveChangesAsync();
        IUserProfileReadService profiles = scope.ServiceProvider.GetRequiredService<IUserProfileReadService>();

        SetActiveUser(userId);
        (await profiles.GetProfileHeaderAsync(userId, includePrivate: true)).Should().NotBeNull();
        SetActiveUser(FakeActiveUserContext.Anonymous());
        (await profiles.GetProfileHeaderAsync(userId, includePrivate: true)).Should().BeNull();
    }

    /// <summary>Has the site check the browser's cookie, as it does half an hour after the last time.</summary>
    private static async Task PassTheStampCheckAsync(SessionRenewalTests.Browser browser)
    {
        CookieAuthenticationOptions options = browser.Factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        Cookie held = browser.Cookies.Container.GetCookies(browser.Client.BaseAddress!)[options.Cookie.Name!]!;
        AuthenticationTicket ticket = options.TicketDataFormat.Unprotect(held.Value)!;
        ticket.Properties.IssuedUtc = DateTimeOffset.UtcNow.AddMinutes(-31);
        held.Value = options.TicketDataFormat.Protect(ticket);
        string? before = browser.Claim(ApplicationUserClaimsPrincipalFactory.MadeAt);
        (await browser.Client.GetAsync("/")).Dispose();
        browser.Claim(ApplicationUserClaimsPrincipalFactory.MadeAt).Should().NotBe(before);
    }

    /// <summary>A page in <paramref name="browser"/> whose circuit was given <paramref name="session"/> as it opened, some
    /// seconds before the cookie of that is due to be checked, or after.</summary>
    private Page Open(
        ClaimsPrincipal session, SessionRenewalTests.Browser browser, int secondsUntilDue = 1, bool losesTheFirstQuestion = false)
    {
        ClaimsIdentity signIn = (ClaimsIdentity)session.Identity!;
        Claim madeAt = signIn.FindFirst(ApplicationUserClaimsPrincipalFactory.MadeAt)!;
        DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(madeAt.Value)).Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
        signIn.RemoveClaim(madeAt);
        signIn.AddClaim(new(madeAt.Type, DateTimeOffset.UtcNow.AddSeconds(secondsUntilDue).AddMinutes(-30).ToUnixTimeMilliseconds().ToString()));
        return new(host.Factory.Services.CreateScope(), session, new(browser.Client, losesTheFirstQuestion));
    }

    private sealed class Page : IDisposable
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

        private readonly IServiceScope _circuit;
        private readonly AuthenticationStateProvider _signIn;
        private readonly BrowserCalls _browser;
        private readonly TaskCompletionSource _ended = new();
        private readonly Address _address = new();

        public Page(IServiceScope circuit, ClaimsPrincipal session, BrowserCalls browser)
        {
            _circuit = circuit;
            _browser = browser;
            IServiceProvider services = circuit.ServiceProvider;
            _signIn = (AuthenticationStateProvider)ActivatorUtilities.CreateInstance(
                services, services.GetRequiredService<AuthenticationStateProvider>().GetType(), browser);
            // The request a circuit is connected by stays with it for as long as the connection does.
            HttpContextAccessor connection = new() { HttpContext = new DefaultHttpContext { User = session } };
            Member = new ServerActiveUserContext(
                connection, _signIn, services.GetRequiredService<SavedClaims>(), services.GetRequiredService<IMemoryCache>());
            ((IHostEnvironmentAuthenticationStateProvider)_signIn).SetAuthenticationState(Task.FromResult(new AuthenticationState(session)));
            _signIn.AuthenticationStateChanged += state =>
            {
                if (state.Result.User.Identity?.IsAuthenticated is not true) _ended.SetResult();
            };
            Type following = services.GetServices<CircuitHandler>().OfType<EndedSessionCircuitHandler>().Single().GetType();
            ((CircuitHandler)ActivatorUtilities.CreateInstance(services, following, _signIn, _address)).OnCircuitOpenedAsync(null!, default);
        }

        /// <summary>Whom the page's services save for.</summary>
        public IActiveUserContext Member { get; }

        public Task EndedAsync() => _ended.Task.WaitAsync(Limit);

        public bool IsSignedOut => _ended.Task.IsCompleted;

        /// <summary>Follows a link on the page.</summary>
        public void GoOn() => _address.NavigateTo("/groups");

        public Task AnsweredAsync() => _browser.Answered.Task.WaitAsync(Limit);

        /// <summary>How often the page's browser has said which session it holds.</summary>
        public int Answers => _browser.Answers;

        public void Dispose()
        {
            ((IDisposable)_signIn).Dispose();
            _circuit.Dispose();
        }
    }

    private sealed class Address : NavigationManager
    {
        public Address() => Initialize("https://localhost/", "https://localhost/");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Uri = ToAbsoluteUri(uri).ToString();
            NotifyLocationChanged(isInterceptedLink: false);
        }
    }

    /// <summary>What a circuit has its browser do: ask the site for something, with the cookie the browser holds by then.</summary>
    private sealed class BrowserCalls(HttpClient browser, bool losesTheFirst) : IJSRuntime
    {
        private bool _loses = losesTheFirst;

        public TaskCompletionSource Answered { get; } = new();

        public int Answers { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            identifier.Should().Be("fetch");
            if (_loses)
            {
                _loses = false;
                throw new TaskCanceledException();
            }
            return new((TValue)(object)new Response(this, (string)args![0]!));
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new NotSupportedException();

        private async Task<string> ReadAsync(string address)
        {
            string text = await browser.GetStringAsync(address);
            Answers++;
            Answered.TrySetResult();
            return text;
        }

        private sealed class Response(BrowserCalls calls, string address) : IJSObjectReference
        {
            public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            {
                identifier.Should().Be("text");
                return (TValue)(object)await calls.ReadAsync(address);
            }

            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
                throw new NotSupportedException();

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
