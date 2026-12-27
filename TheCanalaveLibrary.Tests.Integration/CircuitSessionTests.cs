using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A page that runs on the server ends with the session's cookie, though its circuit never sees that: within the half hour
/// of the change that ends the session, however late in it the page was opened, and not where the session has changed the
/// password itself. The circuit is stood in for by what it has of the sign-in. Tier: Integration.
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
                     () => services.GetRequiredService<IChapterReadService>().GetChapterForEditAsync(contentId),
                     () => services.GetRequiredService<IBlogPostReadService>().GetForEditAsync(postId),
                     () => storyWrites.UpdateStoryAsync(edit),
                     () => storyWrites.RemoveCoverArtAsync(storyId),
                     () => polls.ClosePollAsync(pollId),
                 })
            await act.Should().ThrowAsync<SessionExpiredException>();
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

        public Page(IServiceScope circuit, ClaimsPrincipal session, BrowserCalls browser)
        {
            _circuit = circuit;
            _browser = browser;
            IServiceProvider services = circuit.ServiceProvider;
            _signIn = (AuthenticationStateProvider)ActivatorUtilities.CreateInstance(
                services, services.GetRequiredService<AuthenticationStateProvider>().GetType(), browser);
            // The request a circuit is connected by stays with it for as long as the connection does.
            HttpContextAccessor connection = new() { HttpContext = new DefaultHttpContext { User = session } };
            Member = new ServerActiveUserContext(connection, _signIn, services.GetRequiredService<SavedClaims>());
            ((IHostEnvironmentAuthenticationStateProvider)_signIn).SetAuthenticationState(Task.FromResult(new AuthenticationState(session)));
            _signIn.AuthenticationStateChanged += state =>
            {
                if (state.Result.User.Identity?.IsAuthenticated is not true) _ended.SetResult();
            };
        }

        /// <summary>Whom the page's services save for.</summary>
        public IActiveUserContext Member { get; }

        public Task EndedAsync() => _ended.Task.WaitAsync(Limit);

        public Task AnsweredAsync() => _browser.Answered.Task.WaitAsync(Limit);

        /// <summary>How often the page's browser has said which session it holds.</summary>
        public int Answers => _browser.Answers;

        public void Dispose()
        {
            ((IDisposable)_signIn).Dispose();
            _circuit.Dispose();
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
