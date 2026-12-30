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
/// of the change that ends the session, however late in it the page was opened, or of the browser losing it, and not where the
/// session has changed the password itself; and at once where its browser has logged out. It goes on once that browser is
/// signed in as the same member again. The circuit is stood in for by what
/// it has of the sign-in.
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
        using Page ownPage = Open(before, own, failures: () => throw new TaskCanceledException()),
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

    [Fact]
    public async Task APageWhoseBrowserHoldsItsSessionNoMore_EndsAtItsCheck_AndNoOther()
    {
        int userId = await SeedUserAsync("away");
        int nextId = await SeedUserAsync("next");
        using SessionRenewalTests.Browser holding = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            cleared = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            runOut = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            anothers = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            backAgain = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        ClaimsPrincipal[] opened = [.. new[] { holding, cleared, runOut, anothers, backAgain }.Select(browser => browser.Session())];
        foreach (SessionRenewalTests.Browser browser in new[] { cleared, anothers, backAgain })
            foreach (Cookie cookie in browser.Cookies.Container.GetCookies(browser.Client.BaseAddress!))
                cookie.Expired = true;
        TimesOf(runOut, times => times.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1));
        await SessionRenewalTests.LogInAsync(anothers, nextId);
        await SessionRenewalTests.LogInAsync(backAgain, userId);

        using Page holdingPage = Open(opened[0], holding), clearedPage = Open(opened[1], cleared), runOutPage = Open(opened[2], runOut),
            anothersPage = Open(opened[3], anothers), backAgainPage = Open(opened[4], backAgain);
        foreach (Page page in new[] { clearedPage, runOutPage, anothersPage })
        {
            await page.EndedAsync();
            page.Member.SessionEnded.Should().BeTrue();
        }

        await Task.Delay(1500);
        foreach (Page page in new[] { holdingPage, backAgainPage })
        {
            page.Member.RequireUserId().Should().Be(userId);
            page.Answers.Should().Be(1);
        }
    }

    [Fact]
    public async Task APageWhoseBrowserCannotSay_StaysAsItIs_UnlessTheAccountHasANewPassword()
    {
        int userId = await SeedUserAsync("unheard");
        int renewedId = await SeedUserAsync("renewed");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            renewed = await SessionRenewalTests.SignInAsync(host.Factory, renewedId);
        using IServiceScope scope = host.Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        (await users.UpdateSecurityStampAsync((await users.FindByIdAsync(renewedId.ToString()))!)).Succeeded.Should().BeTrue();
        InvalidOperationException prerendering = (await FluentActions
            .Awaiting(() => scope.ServiceProvider.GetRequiredService<IJSRuntime>().InvokeVoidAsync("fetch").AsTask())
            .Should().ThrowAsync<InvalidOperationException>()).Which;
        TaskCompletionSource askedForTheLastTime = new();
        Func<HttpResponseMessage?>[] failures =
        [
            () => throw prerendering,
            () => throw new TaskCanceledException(),
            () => new(HttpStatusCode.BadGateway) { Content = new StringContent("Bad gateway") },
            () => null, // whoever has the page can make its fetch answer anything
        ];

        using Page page = Open(browser.Session(), browser, failures:
            [.. failures[..3], () => { askedForTheLastTime.SetResult(); return failures[3](); }]);
        using Page renewedPage = Open(renewed.Session(), renewed, failures: failures);

        await renewedPage.EndedAsync();
        renewedPage.Answers.Should().Be(0);
        await askedForTheLastTime.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(500);
        page.IsSignedOut.Should().BeFalse();
        page.Member.RequireUserId().Should().Be(userId);
    }

    [Fact]
    public async Task APageWhoseCheckTheDatabaseDoesNotAnswer_StaysAsItIs_AndIsCheckedAgainSoon()
    {
        int userId = await SeedUserAsync("staying");
        int bannedId = await SeedUserAsync("banned");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            banned = await SessionRenewalTests.SignInAsync(host.Factory, bannedId);
        using IServiceScope scope = host.Factory.Services.CreateScope();
        ApplicationDbContext writeDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await writeDb.Users.FindAsync(bannedId))!.AccountStatus = AccountStatusEnum.Banned;
        await writeDb.SaveChangesAsync();
        TaskCompletionSource failed = new();

        using Page page = Open(browser.Session(), browser, databaseFailures: [() => throw new TimeoutException()]);
        using Page bannedPage = Open(banned.Session(), banned, databaseFailures:
            [() => { failed.SetResult(); throw new TaskCanceledException(); }]); // what the framework's own end of a check looks like

        await failed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(500);
        bannedPage.IsSignedOut.Should().BeFalse();
        await bannedPage.EndedAsync();
        await page.AnsweredAsync();
        await Task.Delay(500);
        page.IsSignedOut.Should().BeFalse();
        page.Member.RequireUserId().Should().Be(userId);
    }

    [Fact]
    public async Task ACheckThatFailsOnceAnotherSignInHasTakenItsPlace_LeavesThatOne()
    {
        int userId = await SeedUserAsync("connecting");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        ClaimsPrincipal session = browser.Session(), later = browser.Session();
        TaskCompletionSource failed = new();
        Page page = null!;
        using Page opened = page = Open(session, browser, databaseFailures:
        [
            () =>
            {
                page.ConnectAnew(later);
                failed.SetResult();
                throw new TimeoutException();
            },
        ]);

        await failed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(500);
        page.IsSignedOut.Should().BeFalse();
    }

    [Theory]
    [InlineData("GET", "/Account/SessionStamp", "empty", HttpStatusCode.OK, "/", "document")]
    [InlineData("POST", "/_blazor/negotiate?negotiateVersion=1", "empty", HttpStatusCode.OK, "/Account/SessionStamp?used", "empty")]
    // What it is drawn anew with once its connection is back.
    [InlineData("GET", "/fonts/mulish-italic-var.woff2", "font", HttpStatusCode.OK, "/", null)]
    [InlineData("GET", "/sprites/themes/pokemon/animated/missing.webp", "image", HttpStatusCode.NotFound, "/api/notifications/unread-count", "empty")]
    public async Task WhatAnOpenPageSendsByItself_DoesNotKeepTheSessionFromRunningOut_AndWhatSomebodyDoesThereDoes(
        string method, string byItself, string wantedFor, HttpStatusCode answer, string bySomebody, string? wantedForThem)
    {
        int userId = await SeedUserAsync("idle");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        // Past the half of its time, and due for the stamp check: a request renews it for either.
        TimesOf(browser, times =>
        {
            times.IssuedUtc = DateTimeOffset.UtcNow.AddDays(-8);
            times.ExpiresUtc = DateTimeOffset.UtcNow.AddDays(6);
        });
        DateTimeOffset? runsOut = TimesOf(browser).ExpiresUtc;

        using (HttpResponseMessage sent = await SendAsync(method, byItself, wantedFor))
        {
            sent.StatusCode.Should().Be(answer);
            (await sent.Content.ReadAsStringAsync()).Should().NotBeEmpty();
        }
        TimesOf(browser).ExpiresUtc.Should().Be(runsOut);

        (await SendAsync("GET", bySomebody, wantedForThem)).Dispose();
        TimesOf(browser).ExpiresUtc.Should().BeAfter(runsOut!.Value.AddDays(7));

        Task<HttpResponseMessage> SendAsync(string method, string path, string? destination)
        {
            HttpRequestMessage request = new(new(method), path);
            if (destination is not null) request.Headers.Add("Sec-Fetch-Dest", destination);
            return browser.Client.SendAsync(request);
        }
    }

    [Theory]
    [InlineData("POST", "/_blazor/negotiate?negotiateVersion=1")]
    [InlineData("GET", "/Account/SessionStamp?used")] // or it would renew the session
    public async Task AnOpenPageWithAnOldStamp_IsRefusedOnceItsCheckIsDue(string method, string path)
    {
        int userId = await SeedUserAsync("stale");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        TimesOf(browser, times => times.IssuedUtc = DateTimeOffset.UtcNow.AddMinutes(-31));
        using (IServiceScope scope = host.Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            (await users.UpdateSecurityStampAsync((await users.FindByIdAsync(userId.ToString()))!)).Succeeded.Should().BeTrue();
        }

        (await browser.Client.SendAsync(new(new(method), path))).Dispose();
        (await browser.Client.GetStringAsync("/Account/SessionStamp")).Should().BeEmpty("the refusal takes the cookie away");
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
        else await LogOutAsync(own);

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
    public async Task APageWhoseSessionHasEnded_GoesOnOnceItsBrowserIsSignedInAsTheSameMemberAgain_AndNoOthersPageDoes()
    {
        int userId = await SeedUserAsync("returning");
        int nextId = await SeedUserAsync("next");
        using SessionRenewalTests.Browser own = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using SessionRenewalTests.Browser away = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using SessionRenewalTests.Browser copy = SessionRenewalTests.Open(host.Factory);
        copy.Cookies.Container.Add(own.Client.BaseAddress!, own.Cookies.Container.GetCookies(own.Client.BaseAddress!));
        string stamp = await own.Client.GetStringAsync("/Account/SessionStamp"),
            anEarlierAnswer = await away.Client.GetStringAsync("/Account/SessionStamp?question=earlier");
        anEarlierAnswer.Should().NotBeEmpty();
        using Page open = Open(own.Session(), own, secondsUntilDue: 600), left = Open(own.Session(), own, secondsUntilDue: 600),
            copys = Open(own.Session(), copy, secondsUntilDue: 600),
            // Whoever has a page can have its browser answer with whatever they know.
            forging = Open(own.Session(), copy, secondsUntilDue: 600, failures:
                [() => new() { Content = new StringContent(stamp) }, () => new() { Content = new StringContent(anEarlierAnswer) }]);
        await LogOutAsync(own);
        left.GoOn();
        left.IsSignedOut.Should().BeTrue();

        await SessionRenewalTests.LogInAsync(own, nextId);
        await Task.Delay(500);
        open.Answers.Should().Be(0, "nothing is asked for another member's sign-in");
        open.Member.SessionEnded.Should().BeTrue();

        await SessionRenewalTests.LogInAsync(own, userId);
        foreach (Page page in new[] { open, left })
        {
            await page.SignedInAgainAsync();
            page.Member.RequireUserId().Should().Be(userId);
            page.Member.SessionEnded.Should().BeFalse();
            page.ReadForAtTheLastSignIn.Should().Be(userId, "the page reads as it hears of the sign-in");
        }
        open.IsSignedOut.Should().BeFalse("what is typed in it would have gone with it");
        await AskedAsync(copys, times: 2);
        await AskedAsync(forging, times: 2);
        await Task.Delay(500);
        copys.Member.SessionEnded.Should().BeTrue();
        forging.Member.SessionEnded.Should().BeTrue();

        // The page is of the new session now.
        await LogOutAsync(own);
        open.Member.SessionEnded.Should().BeTrue();
    }

    [Fact]
    public async Task APageThatANewPasswordElsewhereHasEnded_GoesOnOnceItsBrowserIsSignedInAgain_AndNotByASessionFromBeforeIt()
    {
        int userId = await SeedUserAsync("renewed");
        using SessionRenewalTests.Browser own = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            old = await SessionRenewalTests.SignInAsync(host.Factory, userId),
            slow = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using (IServiceScope scope = host.Factory.Services.CreateScope())
        {
            UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            (await users.UpdateSecurityStampAsync((await users.FindByIdAsync(userId.ToString()))!)).Succeeded.Should().BeTrue();
        }
        using Page page = Open(own.Session(), own), oldPage = Open(old.Session(), old), slowPage = Open(slow.Session(), slow);
        foreach (Page each in new[] { page, oldPage, slowPage }) await each.EndedAsync();
        int asked = oldPage.Answers, slowAsked = slowPage.Answers;

        foreach (Cookie cookie in own.Cookies.Container.GetCookies(own.Client.BaseAddress!)) cookie.Expired = true;
        await SessionRenewalTests.LogInAsync(own, userId);

        await page.SignedInAgainAsync();
        page.Member.RequireUserId().Should().Be(userId);

        // The new cookie can still be on its way at the first question.
        await AskedAsync(slowPage, slowAsked + 1);
        slow.Cookies.Container.Add(own.Client.BaseAddress!, own.Cookies.Container.GetCookies(own.Client.BaseAddress!));
        await slowPage.SignedInAgainAsync();
        slowPage.Member.RequireUserId().Should().Be(userId);

        await AskedAsync(oldPage, asked + 2);
        await Task.Delay(500);
        oldPage.Member.SessionEnded.Should().BeTrue("its browser still sends a session from before the new password");
    }

    [Fact]
    public async Task APage_GoesOnOnceTheLoginWhoseAnswerWasLostIsSentAgain()
    {
        int userId = await SeedUserAsync("unanswered");
        using SessionRenewalTests.Browser own = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using Page page = Open(own.Session(), own, secondsUntilDue: 600);
        await LogOutAsync(own);
        string email;
        using (IServiceScope scope = Factory.Services.CreateScope())
            email = (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.FindAsync(userId))!.Email!;
        SentAgainTests.Press logIn = await SentAgainTests.FillAsync(own, "/Account/Login", "login",
            new() { ["Input.Email"] = email, ["Input.Password"] = SessionRenewalTests.Password });
        using (SessionRenewalTests.Browser givenUp = SessionRenewalTests.Open(host.Factory))
        {
            givenUp.Cookies.Container.Add(own.Client.BaseAddress!, own.Cookies.Container.GetCookies(own.Client.BaseAddress!));
            (await logIn(givenUp.Client)).Dispose();
        }
        await AskedAsync(page, times: 2);
        page.Member.SessionEnded.Should().BeTrue("the browser has no session yet");

        (await logIn(own.Client)).Dispose();

        await page.SignedInAgainAsync();
        page.Member.RequireUserId().Should().Be(userId);
    }

    [Fact]
    public async Task APageOpenedSignedOut_ReadsForTheMemberOnceItsBrowserConnectsAgainSignedIn()
    {
        int userId = await SeedUserAsync("arriving");
        using SessionRenewalTests.Browser browser = await SessionRenewalTests.SignInAsync(host.Factory, userId);
        using Page page = new(host.Factory.Services.CreateScope(), new(new ClaimsIdentity()), new(browser.Client, new()), new());
        page.Member.IsAuthenticated.Should().BeFalse();

        page.ConnectAnew(browser.Session());

        page.ReadForAtTheLastSignIn.Should().Be(userId);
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

    /// <summary>Waits for the second question too, which comes five seconds after the first.</summary>
    private static async Task AskedAsync(Page page, int times) =>
        (await WaitUntilAsync(() => Task.FromResult(page.Answers == times))).Should().BeTrue("the browser is asked {0} times, not {1}", times, page.Answers);

    private static async Task LogOutAsync(SessionRenewalTests.Browser browser) =>
        (await RefusedAccountChangeTests.SubmitAsync(browser.Client, "/Account/Manage", null, new() { ["returnUrl"] = "" }, sendTo: "/Account/Logout")).Dispose();

    /// <summary>Has the site check the browser's cookie, as it does half an hour after the last time.</summary>
    private static async Task PassTheStampCheckAsync(SessionRenewalTests.Browser browser)
    {
        TimesOf(browser, times => times.IssuedUtc = DateTimeOffset.UtcNow.AddMinutes(-31));
        string? before = browser.Claim(ApplicationUserClaimsPrincipalFactory.MadeAt);
        (await browser.Client.GetAsync("/")).Dispose();
        browser.Claim(ApplicationUserClaimsPrincipalFactory.MadeAt).Should().NotBe(before);
    }

    /// <summary>When the session cookie that the browser holds was given and when it runs out, once changed as asked.</summary>
    private static AuthenticationProperties TimesOf(SessionRenewalTests.Browser browser, Action<AuthenticationProperties>? change = null)
    {
        CookieAuthenticationOptions options = browser.Factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        Cookie held = browser.Cookies.Container.GetCookies(browser.Client.BaseAddress!)[options.Cookie.Name!]!;
        AuthenticationTicket ticket = options.TicketDataFormat.Unprotect(held.Value)!;
        change?.Invoke(ticket.Properties);
        held.Value = options.TicketDataFormat.Protect(ticket);
        return ticket.Properties;
    }

    /// <summary>A page in <paramref name="browser"/> whose circuit was given <paramref name="session"/> as it opened, some
    /// seconds before the cookie of that is due to be checked, or after. Its first questions of the browser end as
    /// <paramref name="failures"/> do, and its first of the database as <paramref name="databaseFailures"/>.</summary>
    private Page Open(
        ClaimsPrincipal session, SessionRenewalTests.Browser browser, int secondsUntilDue = 1,
        Action[]? databaseFailures = null, params Func<HttpResponseMessage?>[] failures)
    {
        ClaimsIdentity signIn = (ClaimsIdentity)session.Identity!;
        Claim madeAt = signIn.FindFirst(ApplicationUserClaimsPrincipalFactory.MadeAt)!;
        DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(madeAt.Value)).Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2));
        signIn.RemoveClaim(madeAt);
        signIn.AddClaim(new(madeAt.Type, DateTimeOffset.UtcNow.AddSeconds(secondsUntilDue).AddMinutes(-30).ToUnixTimeMilliseconds().ToString()));
        return new(host.Factory.Services.CreateScope(), session, new(browser.Client, new(failures)), new(databaseFailures ?? []));
    }

    private sealed class Page : IDisposable
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

        private readonly IServiceScope _circuit;
        private readonly AuthenticationStateProvider _signIn;
        private readonly BrowserCalls _browser;
        private readonly TaskCompletionSource _ended = new();
        private readonly TaskCompletionSource _signedInAgain = new();
        private readonly Address _address = new();
        private readonly CircuitHandler _handler;

        public Page(IServiceScope circuit, ClaimsPrincipal session, BrowserCalls browser, Queue<Action> databaseFailures)
        {
            _circuit = circuit;
            _browser = browser;
            IServiceProvider services = circuit.ServiceProvider;
            _signIn = (AuthenticationStateProvider)ActivatorUtilities.CreateInstance(
                services, services.GetRequiredService<AuthenticationStateProvider>().GetType(), browser,
                new Scopes(services.GetRequiredService<IServiceScopeFactory>(), databaseFailures));
            // The page's components follow the sign-in from before its services are made.
            _signIn.AuthenticationStateChanged += _ => ReadForAtTheLastSignIn = Member?.UserId;
            // The request a circuit is connected by stays with it for as long as the connection does.
            HttpContextAccessor connection = new() { HttpContext = new DefaultHttpContext { User = session } };
            Member = new ServerActiveUserContext(
                connection, _signIn, services.GetRequiredService<SavedClaims>(), services.GetRequiredService<IMemoryCache>());
            ConnectAnew(session);
            _signIn.AuthenticationStateChanged += state =>
            {
                if (state.Result.User.Identity?.IsAuthenticated is not true) _ended.SetResult();
                else _signedInAgain.TrySetResult();
            };
            Type following = services.GetServices<CircuitHandler>().OfType<EndedSessionCircuitHandler>().Single().GetType();
            _handler = (CircuitHandler)ActivatorUtilities.CreateInstance(services, following, _signIn, Member, _address);
            _handler.OnCircuitOpenedAsync(null!, default);
        }

        /// <summary>Whom the page's services save for.</summary>
        public IActiveUserContext Member { get; }

        /// <summary>Whom what the page read as it heard of its last sign-in was read for.</summary>
        public int? ReadForAtTheLastSignIn { get; private set; }

        /// <summary>Gives the circuit the sign-in of a connection.</summary>
        public void ConnectAnew(ClaimsPrincipal session) =>
            ((IHostEnvironmentAuthenticationStateProvider)_signIn).SetAuthenticationState(Task.FromResult(new AuthenticationState(session)));

        public Task EndedAsync() => _ended.Task.WaitAsync(Limit);

        public Task SignedInAgainAsync() => _signedInAgain.Task.WaitAsync(Limit);

        public bool IsSignedOut => _ended.Task.IsCompleted;

        /// <summary>Follows a link on the page.</summary>
        public void GoOn() => _address.NavigateTo("/groups");

        public Task AnsweredAsync() => _browser.Answered.Task.WaitAsync(Limit);

        /// <summary>How often the page's browser has said which session it holds.</summary>
        public int Answers => _browser.Answers;

        public void Dispose()
        {
            _handler.OnCircuitClosedAsync(null!, default);
            ((IDisposable)_signIn).Dispose();
            _circuit.Dispose();
        }
    }

    /// <summary>What a check reads the account through, whose first reads end as <paramref name="failures"/> do.</summary>
    private sealed class Scopes(IServiceScopeFactory scopes, Queue<Action> failures) : IServiceScopeFactory
    {
        public IServiceScope CreateScope()
        {
            if (failures.TryDequeue(out Action? fail)) fail();
            return scopes.CreateScope();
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
    private sealed class BrowserCalls(HttpClient browser, Queue<Func<HttpResponseMessage?>> failures) : IJSRuntime
    {
        public TaskCompletionSource Answered { get; } = new();

        public int Answers { get; private set; }

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            identifier.Should().Be("fetch");
            HttpResponseMessage? response =
                failures.TryDequeue(out Func<HttpResponseMessage?>? fail) ? fail() : await browser.GetAsync((string)args![0]!);
            return (TValue)(object)(response is null ? null : new Response(this, response))!;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new NotSupportedException();

        private sealed class Response(BrowserCalls calls, HttpResponseMessage response) : IJSObjectReference
        {
            public ValueTask<TValue> GetValueAsync<TValue>(string identifier)
            {
                identifier.Should().Be("ok");
                return new((TValue)(object)response.IsSuccessStatusCode);
            }

            public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            {
                identifier.Should().Be("text");
                string text = await response.Content.ReadAsStringAsync();
                calls.Answers++;
                calls.Answered.TrySetResult();
                return (TValue)(object)text;
            }

            public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
                throw new NotSupportedException();

            public ValueTask DisposeAsync()
            {
                response.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
