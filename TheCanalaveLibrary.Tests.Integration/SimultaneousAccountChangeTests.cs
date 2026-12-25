using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Two changes to one account saved at the same moment both hold where they set different things. Each write here
/// meets the other change before it is committed, and saves once it is.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class SimultaneousAccountChangeTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private const string Password = "Password123!"; // SeedUserAsync's

    private int _userId;
    private int _moderatorId;
    private long _reportId; // open, on the member

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _userId = await SeedUserAsync("member");
        _moderatorId = await SeedUserAsync("mod");
        SetActiveUser(FakeActiveUserContext.Moderator(_moderatorId));
        using IServiceScope scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IReportSubmissionService>()
            .SubmitReportAsync(new(ReportedEntityType.User, _userId, 1, null));
        _reportId = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Reports.Select(r => r.ReportId).SingleAsync();
    }

    private static readonly Dictionary<string, (Func<UserManager<User>, User, Task<bool>> Write, Func<User, User, bool> Holds)> IdentityWrites = new()
    {
        ["password"] = (async (users, user) => (await users.ChangePasswordAsync(user, Password, "Password456!")).Succeeded,
            (before, after) => after.PasswordHash != before.PasswordHash),
        ["phone number"] = (async (users, user) => (await users.SetPhoneNumberAsync(user, "555")).Succeeded, (_, after) => after.PhoneNumber == "555"),
        ["two-factor sign-in"] = (async (users, user) => (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded, (_, after) => after.TwoFactorEnabled),
        ["recovery codes"] = (async (users, user) => await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10) is not null
            && await users.CountRecoveryCodesAsync(user) == 10, (_, _) => true),
        ["security stamp"] = (async (users, user) => (await users.UpdateSecurityStampAsync(user)).Succeeded,
            (before, after) => after.SecurityStamp != before.SecurityStamp),
        ["a wrong password"] = (async (users, user) => (await users.AccessFailedAsync(user)).Succeeded, (_, after) => after.AccessFailedCount == 1),
    };

    public static TheoryData<string> IdentityWriteNames => new(IdentityWrites.Keys);

    [Theory]
    [MemberData(nameof(IdentityWriteNames))]
    public async Task AnIdentityWrite_LeavesWhatItDoesNotSetAsTheDatabaseHoldsIt(string name)
    {
        User before = await StoredAsync();
        using IServiceScope scope = Factory.Services.CreateScope();
        UserManager<User> users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        User read = (await users.FindByIdAsync(_userId.ToString()))!;

        await WhileUncommittedAsync($$"""
            UPDATE "AspNetUsers" SET account_status = {{(short)AccountStatusEnum.Banned}}, tagline = 'theirs', show_mature_content = true,
                email_on_new_message = false, active_report_count = 7,
                privacy_settings = jsonb_set(privacy_settings, '{ShowUserStats}', 'false')
            WHERE id = {{_userId}}
            """, async () => (await IdentityWrites[name].Write(users, read)).Should().BeTrue());

        User after = await StoredAsync();
        IdentityWrites[name].Holds(before, after).Should().BeTrue();
        HoldsTheOthers(after).Should().BeTrue("the other change is not undone");
        HoldsTheOthers(read).Should().BeTrue("the session is renewed from this copy");

        static bool HoldsTheOthers(User user) => user is
        {
            AccountStatus: AccountStatusEnum.Banned, Tagline: "theirs", ShowMatureContent: true, EmailOnNewMessage: false,
            ActiveReportCount: 7, PrivacySettings.ShowUserStats: false,
        };
    }

    [Fact]
    public async Task ABanRightAfterASignInsSave_IsNotTakenIntoTheSession()
    {
        // The second read of the account is the one after the save.
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "FROM \"AspNetUsers\"", $"""
            UPDATE "AspNetUsers" SET account_status = {(short)AccountStatusEnum.Banned}, security_stamp = 'theirs', concurrency_stamp = 'theirs'
            WHERE id = {_userId}
            """, interceptReaders: true, fireOnMatch: 2);
        using IServiceScope scope = Factory.Services.CreateScope();
        (CanalaveUserStore store, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<CanalaveUserStore>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            User signingIn = (await store.FindByIdAsync(_userId.ToString()))!;
            string? stamp = signingIn.SecurityStamp;
            signingIn.AccessFailedCount = 1;

            (await store.UpdateAsync(signingIn)).Succeeded.Should().BeTrue();

            interceptor.Fired.Should().BeTrue();
            signingIn.SecurityStamp.Should().Be(stamp, "the session is made from this copy, and the ban's stamp would keep it open");
            (await store.UpdateAsync(signingIn)).Succeeded.Should().BeFalse("the account has changed since this copy was read");
        }

        (await StoredAsync()).Should().Match<User>(u =>
            u.AccessFailedCount == 1 && u.AccountStatus == AccountStatusEnum.Banned && u.SecurityStamp == "theirs");
    }

    [Fact]
    public async Task AVerificationCode_AskedForTwiceAtOnce_IsTheOneStored()
    {
        SetActiveUser(_userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        string shown = "";

        await WhileUncommittedAsync($"UPDATE \"AspNetUsers\" SET verification_code = 'TCL-Verify-THEIRS' WHERE id = {_userId}",
            async () => shown = await scope.ServiceProvider.GetRequiredService<IExternalVerificationWriteService>().EnsureMyVerificationCodeAsync());

        shown.Should().Be("TCL-Verify-THEIRS");
        (await StoredAsync()).VerificationCode.Should().Be(shown);
    }

    [Fact]
    public async Task AFirstBio_SavedTwiceAtOnce_IsTheOneSavedLast()
    {
        SetActiveUser(_userId);
        using IServiceScope scope = Factory.Services.CreateScope();

        await WhileUncommittedAsync($"INSERT INTO user_profiles (user_id, text) VALUES ({_userId}, '<p>theirs</p>')",
            () => Settings(scope.ServiceProvider).UpdateProfileAsync(new("mine", "<p>mine</p>")));

        (await StoredProfileAsync()).Should().Be(("mine", "<p>mine</p>"));
    }

    [Fact]
    public async Task AProfileWhoseBioCannotBeStored_KeepsItsTagline()
    {
        SetActiveUser(_userId);
        using IServiceScope scope = Factory.Services.CreateScope();
        await Settings(scope.ServiceProvider).UpdateProfileAsync(new("before", "<p>before</p>"));
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "INSERT INTO user_profiles", failWith: new InvalidDataException());
        (ServerUserSettingsService failing, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<ServerUserSettingsService>(scope, ConnectionString, interceptor);

        await using (writeDb)
            await FluentActions.Awaiting(() => failing.UpdateProfileAsync(new("after", "<p>after</p>"))).Should().ThrowAsync<InvalidDataException>();

        (await StoredProfileAsync()).Should().Be(("before", "<p>before</p>"));
    }

    private static readonly Dictionary<string, (bool ByModerator, Func<SimultaneousAccountChangeTests, IServiceProvider, Task> Write, Func<User, bool> Holds)> OtherWrites = new()
    {
        ["profile"] = (false, (_, s) => Settings(s).UpdateProfileAsync(new("mine", null)), u => u.Tagline == "mine"),
        ["reader settings"] = (false, (_, s) => Settings(s).UpdateReaderSettingsAsync(
            new("Georgia", 22, 1.5f, 800, false, true, 20, DefaultSortOrder.DatePublished)), u => u.ReaderSettings.FontSize == 22),
        ["privacy settings"] = (false, (_, s) => Settings(s).UpdatePrivacySettingsAsync(new(ProfileVisibility.Private, true,
            SocialInteractionPermission.Public, SocialInteractionPermission.UsersOnly, true, false, true)),
            u => u is { PrivacySettings.ProfileVisibility: ProfileVisibility.Private, AllowDiscoveryFromHiddenFavorites: true }),
        ["author settings"] = (false, (_, s) => Settings(s).UpdateAuthorSettingsAsync(new(Rating.M)), u => u.AuthorSettings.DefaultStoryRating == Rating.M),
        ["verification code"] = (false, (_, s) => s.GetRequiredService<IExternalVerificationWriteService>().EnsureMyVerificationCodeAsync(),
            u => u.VerificationCode is not null),
        ["ban"] = (true, (t, s) => Moderation(s).ApplyAccountActionToUserAsync(t._userId, 1, ModeratorActionType.BanUser, "spam"),
            u => u.AccountStatus == AccountStatusEnum.Banned && u.SecurityStamp != "theirs"),
        ["ban by a report"] = (true, (t, s) => Moderation(s).ApplyAccountActionAsync(t._reportId, ModeratorActionType.BanUser, "spam"),
            u => u is { AccountStatus: AccountStatusEnum.Banned, ActiveReportCount: 0 } && u.SecurityStamp != "theirs"),
        ["auto-approve"] = (true, (t, s) => Moderation(s).SetCanAutoApproveAsync(t._userId, false, 1, "spam"), u => !u.CanAutoApprove),
    };

    public static TheoryData<string> OtherWriteNames => new(OtherWrites.Keys);

    [Theory]
    [MemberData(nameof(OtherWriteNames))]
    public async Task AnotherSaveOfTheAccount_IsNotRefusedForAnIdentityWrite(string name)
    {
        (bool byModerator, Func<SimultaneousAccountChangeTests, IServiceProvider, Task> write, Func<User, bool> holds) = OtherWrites[name];
        if (!byModerator) SetActiveUser(_userId);
        using IServiceScope scope = Factory.Services.CreateScope();

        await WhileUncommittedAsync(
            $"UPDATE \"AspNetUsers\" SET concurrency_stamp = 'theirs', security_stamp = 'theirs', phone_number = '555' WHERE id = {_userId}",
            () => write(this, scope.ServiceProvider));

        User after = await StoredAsync();
        holds(after).Should().BeTrue();
        after.PhoneNumber.Should().Be("555");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWarning_DecidedWhileAnotherModeratorBans_DoesNotLiftTheBan(bool byReport)
    {
        using IServiceScope scope = Factory.Services.CreateScope();

        await WhileUncommittedAsync(
            $"UPDATE \"AspNetUsers\" SET account_status = {(short)AccountStatusEnum.Banned} WHERE id = {_userId}",
            () => FluentActions.Awaiting(() => byReport
                    ? Moderation(scope.ServiceProvider).ApplyAccountActionAsync(_reportId, ModeratorActionType.WarnUser, "spam")
                    : Moderation(scope.ServiceProvider).ApplyAccountActionToUserAsync(_userId, 1, ModeratorActionType.WarnUser, "spam"))
                .Should().ThrowAsync<ModerationValidationException>());

        (await StoredAsync()).AccountStatus.Should().Be(AccountStatusEnum.Banned);
    }

    [Fact]
    public async Task ABan_HoldsTheAccountUntilItsSessionsAreEnded()
    {
        string before = (await StoredAsync()).SecurityStamp!;
        InterleavingCommandInterceptor interceptor = new(ConnectionString, "security_stamp = ", $"""
            DO $$
            BEGIN
                PERFORM set_config('lock_timeout', '1s', true);
                UPDATE "AspNetUsers" SET concurrency_stamp = 'theirs' WHERE id = {_userId};
            EXCEPTION WHEN lock_not_available THEN
                NULL; -- the ban holds the account, so the other write waited
            END $$;
            """, interceptReaders: true);
        using IServiceScope scope = Factory.Services.CreateScope();
        (CanalaveUserStore store, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<CanalaveUserStore>(scope, ConnectionString, interceptor);
        await using (writeDb)
            await ActivatorUtilities.CreateInstance<ServerModerationWriteService>(scope.ServiceProvider, writeDb,
                    ActivatorUtilities.CreateInstance<UserManager<User>>(scope.ServiceProvider, store))
                .ApplyAccountActionToUserAsync(_userId, 1, ModeratorActionType.BanUser, "spam");

        interceptor.Fired.Should().BeTrue();
        (await StoredAsync()).SecurityStamp.Should().NotBe(before, "a stamp refused for the other write would leave the sessions open");
    }

    private static IUserSettingsService Settings(IServiceProvider services) => services.GetRequiredService<IUserSettingsService>();
    private static IModerationWriteService Moderation(IServiceProvider services) => services.GetRequiredService<IModerationWriteService>();

    private async Task<User> StoredAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == _userId);
    }

    private async Task<(string? Tagline, string? Bio)> StoredProfileAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return ((await StoredAsync()).Tagline, (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .UserProfiles.AsNoTracking().SingleAsync(p => p.UserId == _userId)).Text);
    }
}
