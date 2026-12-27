using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// An outside sign-in that registers stores its account with the sign-in attached, or says why it stored none.
/// Tier: Integration.
/// </summary>
[Collection("Postgres")]
public sealed class ExternalLoginRegistrationTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    [Fact]
    public async Task TheFormSentAgain_AsItWas_IsAnsweredAsTheFirstTime()
    {
        using HttpClient client = AccountUserNameTests.OutsideSignInClient(Factory, "outside@test.invalid");
        string token = await AccountUserNameTests.OpenOutsideFormAsync(client);
        using HttpResponseMessage first =
            await AccountUserNameTests.SendOutsideFormAsync(client, token, "Outside_Reader", "outside@test.invalid");

        using HttpResponseMessage second =
            await AccountUserNameTests.SendOutsideFormAsync(client, token, "Outside_Reader", "outside@test.invalid");

        SentAgainTests.Tell(second).Should().Be(SentAgainTests.Tell(first)).And.Contain("/Account/RegisterConfirmation");
        (await StoredAsync()).Should().Equal(("Outside_Reader", "outside-key"));
    }

    [Fact]
    public async Task TheFormSentAgain_Corrected_SaysTheSignInHasAnAccount_AndMakesNoSecondOne()
    {
        using HttpClient client = AccountUserNameTests.OutsideSignInClient(Factory, "mistyped@test.invalid");
        string token = await AccountUserNameTests.OpenOutsideFormAsync(client);
        using HttpResponseMessage first =
            await AccountUserNameTests.SendOutsideFormAsync(client, token, "Outside_First", "mistyped@test.invalid");
        first.StatusCode.Should().Be(HttpStatusCode.Redirect);

        using HttpResponseMessage second =
            await AccountUserNameTests.SendOutsideFormAsync(client, token, "Outside_Second", "corrected@test.invalid");

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        (await second.Content.ReadAsStringAsync()).Should()
            .Contain("Your Outside account is already connected to an account here, so no new one was made.");
        (await StoredAsync()).Should().Equal(("Outside_First", "outside-key"));
    }

    [Theory]
    [InlineData("""INSERT INTO "AspNetUserLogins" """,
        """INSERT INTO "AspNetUserLogins" (login_provider, provider_key, user_id) SELECT 'Outside', 'outside-key', id FROM "AspNetUsers" """,
        nameof(IdentityErrorDescriber.LoginAlreadyAssociated), "outside-key")]
    [InlineData("""INSERT INTO "AspNetUsers" """,
        """UPDATE "AspNetUsers" SET normalized_user_name = 'OUTSIDE_READER'""",
        nameof(IdentityErrorDescriber.DuplicateUserName), null)]
    [InlineData("""INSERT INTO "AspNetUsers" """,
        """UPDATE "AspNetUsers" SET normalized_email = 'OUTSIDE@TEST.INVALID'""",
        nameof(IdentityErrorDescriber.DuplicateEmail), null)]
    [InlineData("""INSERT INTO "AspNetUsers" """, // the first of two clicks on Register
        """
        UPDATE "AspNetUsers" SET normalized_user_name = 'OUTSIDE_READER', normalized_email = 'OUTSIDE@TEST.INVALID';
        INSERT INTO "AspNetUserLogins" (login_provider, provider_key, user_id) SELECT 'Outside', 'outside-key', id FROM "AspNetUsers"
        """,
        nameof(IdentityErrorDescriber.LoginAlreadyAssociated), "outside-key")]
    public async Task WhatAnotherAccountTakesBetweenTheCheckAndTheSave_IsRefusedByName_AndNoAccountIsStored(
        string beforeCommand, string taking, string refusal, string? takenKey)
    {
        await SeedUserAsync("taker");
        (string? UserName, string?) taker = (await StoredAsync()).Single();
        InterleavingCommandInterceptor interceptor =
            new(ConnectionString, beforeCommand, taking, interceptReaders: true);

        using IServiceScope scope = Factory.Services.CreateScope();
        (CanalaveUserStore store, ApplicationDbContext writeDb) =
            InterleavingCommandInterceptor.CreateService<CanalaveUserStore>(scope, ConnectionString, interceptor);
        await using (writeDb)
        {
            UserManager<User> users = ActivatorUtilities.CreateInstance<UserManager<User>>(scope.ServiceProvider, store);
            (IdentityResult result, User? user) = await new ExternalLoginRegistrationService(writeDb, users)
                .RegisterAsync("Outside_Reader", "outside@test.invalid", new UserLoginInfo("Outside", "outside-key", "Outside"));

            interceptor.Fired.Should().BeTrue("the marker must match the insert, or this test proves nothing");
            user.Should().BeNull();
            result.Errors.Should().ContainSingle().Which.Code.Should().Be(refusal);
        }
        (await StoredAsync()).Should().Equal((taker.UserName, takenKey));
    }

    /// <summary>Every stored account's username, with the key of the outside sign-in attached to it.</summary>
    private async Task<List<(string? UserName, string? Key)>> StoredAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (await db.Users
                .Select(u => new { u.UserName, Key = db.UserLogins.Where(l => l.UserId == u.Id).Select(l => l.ProviderKey).SingleOrDefault() })
                .ToListAsync())
            .ConvertAll(u => (u.UserName, u.Key));
    }
}
