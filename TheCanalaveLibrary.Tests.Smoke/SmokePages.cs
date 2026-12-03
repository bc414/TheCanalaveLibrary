namespace TheCanalaveLibrary.Tests.Smoke;

/// <summary>
/// Every routable page, by its <c>@page</c> route, with the URL a visit loads where the route has
/// parameters; <see cref="PageTable"/> fails until a new route joins a table here. URL tokens such as
/// <c>{story}</c> name rows <see cref="SmokeHost"/> seeded. A page's signed-in visit is as the viewer it is
/// meant for: <c>TestUser</c> for any member, <c>AuthorAlpha</c> where the page edits or lists the seeded
/// story, blog post, group, series or OC, <c>ModUser</c> for a page gated on the Moderator role,
/// and <see cref="TwoFactor"/> as well for a page the site offers only to a member with two-factor sign-in on.
/// </summary>
public static class SmokePages
{
    private const string Member = "TestUser", Owner = "AuthorAlpha", Moderator = "ModUser";

    /// <summary>The seeded member <see cref="SmokeHost"/> turns two-factor sign-in on for.</summary>
    public const string TwoFactor = "ReaderGamma";

    public static readonly string[] Viewers = [Member, Owner, Moderator, TwoFactor];

    /// <summary>The pages a two-factor sign-in passes through, visited once more mid-sign-in.</summary>
    public static readonly string[] TwoFactorSignIn = ["/Account/LoginWith2fa", "/Account/LoginWithRecoveryCode"];

    private sealed record InteractivePage(string Route, string SignedInAs, bool Public, string? Url = null);

    private static readonly InteractivePage[] Interactive =
    [
        new("/", Member, true),
        new("/welcome", Member, true),
        new("/not-found", Member, true),
        new("/news", Member, true),
        new("/news/new", Moderator, false),
        new("/news/{BlogPostId:int}/edit", Moderator, false, "/news/{announcement}/edit"),
        new("/polls", Member, true),
        new("/blog/new", Member, false),
        new("/blog/{BlogPostId:int}/{*Slug}", Member, true, "/blog/{blogPost}"),
        new("/blog/{BlogPostId:int}/edit", Owner, false, "/blog/{blogPost}/edit"),
        new("/bookshelves/{Tab?}", Member, false, "/bookshelves"),
        new("/story/new", Member, false),
        new("/story/{StoryId:int}/{*StorySlug}", Member, true, "/story/{story}"),
        new("/story/{StoryId:int}/edit", Owner, false, "/story/{story}/edit"),
        new("/story/{StoryId:int}/{ChapterNumber:int}", Member, true, "/story/{story}/1"),
        new("/story/{StoryId:int}/{ChapterNumber:int}/{VersionOrder:int}", Member, true, "/story/{story}/3/2"),
        new("/story/{StoryId:int}/chapter/new", Owner, false, "/story/{story}/chapter/new"),
        new("/story/{StoryId:int}/chapter/{ChapterNumber:int}/edit", Owner, false, "/story/{story}/chapter/1/edit"),
        new("/story/{StoryId:int}/chapter/{ChapterNumber:int}/{VersionOrder:int}/edit", Owner, false,
            "/story/{story}/chapter/3/2/edit"),
        new("/acknowledgments", Member, false),
        new("/story-lineages", Owner, false),
        new("/series", Owner, false),
        new("/series/new", Owner, false),
        new("/series/{SeriesId:int}/{*Slug}", Member, true, "/series/{series}"),
        new("/series/{SeriesId:int}/edit", Owner, false, "/series/{series}/edit"),
        new("/my-lists", Member, false),
        new("/lists/{ListId:int}", Member, true, "/lists/{list}"),
        new("/discover", Member, true),
        new("/discover/selection/{SelectionId:int}/{*Slug}", Member, true, "/discover/selection/{selection}"),
        new("/discover/me", Member, true),
        new("/discover/story/{StoryId:int}", Member, true, "/discover/story/{story}"),
        new("/discover/user/{UserId:int}", Member, true, "/discover/user/{author}"),
        new("/tags", Member, true),
        new("/fanon", Member, true),
        new("/fanon/{AxisSlug}", Member, true, "/fanon/characters"),
        new("/tag-adoptions", Owner, false),
        new("/tag-adoptions/{TagId:int}", Owner, false, "/tag-adoptions/{fanonTag}"),
        new("/groups", Member, true),
        new("/group/new", Member, false),
        new("/group/{GroupId:int}/{*GroupSlug}", Member, true, "/group/{group}"),
        new("/group/{GroupId:int}/edit", Owner, false, "/group/{group}/edit"),
        new("/group/{GroupId:int}/folders", Owner, false, "/group/{group}/folders"),
        new("/group/{GroupId:int}/blog/new", Owner, false, "/group/{group}/blog/new"),
        new("/user/{UserId:int}/{*Tab}", Member, true, "/user/{author}"),
        new("/settings", Member, false),
        new("/messages/{ConversationId:int?}", Member, false, "/messages/{conversation}"),
        new("/notifications", Member, false),
        new("/notifications/settings", Member, false),
        new("/spotlight", Member, false),
        new("/mod/reports", Moderator, false),
        new("/mod/stats", Moderator, false),
        new("/mod/submissions", Moderator, false),
        new("/mod/users/{UserId:int?}", Moderator, false, "/mod/users/{testUser}"),
        new("/mod/spotlight", Moderator, false),
        new("/dev/design-gallery", Member, true),
        new("/dev/error-playground", Member, true),
    ];

    private sealed record StaticPage(string Route, int Anonymous = 200, int SignedIn = 200, string[]? SignedInAs = null, string? Url = null);

    private static readonly StaticPage[] Static =
    [
        new("/Account/Login"),
        new("/Account/Register"),
        new("/Account/RegisterConfirmation"),
        new("/Account/ConfirmEmail"),
        new("/Account/ConfirmEmailChange"),
        new("/Account/ResendEmailConfirmation"),
        new("/Account/ForgotPassword"),
        new("/Account/ForgotPasswordConfirmation"),
        new("/Account/ResetPassword"),
        new("/Account/ResetPasswordConfirmation"),
        new("/Account/InvalidPasswordReset"),
        new("/Account/InvalidUser"),
        new("/Account/Lockout"),
        new("/Account/LoginWith2fa"),
        new("/Account/LoginWithRecoveryCode"),
        new("/Account/ExternalLogin"),
        new("/Account/AccountDeleted"),
        new("/Account/Manage", 401),
        new("/Account/Manage/ChangePassword", 401),
        new("/Account/Manage/DeletePersonalData", 401),
        new("/Account/Manage/Disable2fa", 401, SignedInAs: [Member, TwoFactor]),
        new("/Account/Manage/Email", 401),
        new("/Account/Manage/EnableAuthenticator", 401),
        new("/Account/Manage/ExternalLogins", 401),
        new("/Account/Manage/GenerateRecoveryCodes", 401, SignedInAs: [Member, TwoFactor]),
        new("/Account/Manage/Passkeys", 401),
        new("/Account/Manage/RenamePasskey/{Id}", 401, Url: "/Account/Manage/RenamePasskey/{passkey}"),
        new("/Account/Manage/PersonalData", 401),
        new("/Account/Manage/ResetAuthenticator", 401),
        new("/Account/Manage/SetPassword", 401),
        new("/Account/Manage/TwoFactorAuthentication", 401),
        new("/Error"),
        new("/status-code/{Code:int}", 404, 404, Url: "/status-code/404"),
    ];

    public static IEnumerable<string> InteractiveRoutes => Interactive.Select(p => p.Route);

    public static IEnumerable<string> Routes => InteractiveRoutes.Concat(Static.Select(p => p.Route));

    public static TheoryData<string, string> InteractiveVisits()
    {
        TheoryData<string, string> visits = [];
        foreach (InteractivePage page in Interactive)
        {
            if (page.Public) visits.Add(page.Url ?? page.Route, SmokeHost.Anonymous);
            visits.Add(page.Url ?? page.Route, page.SignedInAs);
        }
        return visits;
    }

    public static TheoryData<string, string, int> StaticVisits()
    {
        TheoryData<string, string, int> visits = [];
        foreach (StaticPage page in Static)
        {
            visits.Add(page.Url ?? page.Route, SmokeHost.Anonymous, page.Anonymous);
            foreach (string viewer in page.SignedInAs ?? [Member])
                visits.Add(page.Url ?? page.Route, viewer, page.SignedIn);
        }
        // A signed-out visit to a gated page gets the server-rendered sign-in-required page, with a 401.
        foreach (InteractivePage page in Interactive.Where(p => !p.Public))
            visits.Add(page.Url ?? page.Route, SmokeHost.Anonymous, 401);
        return visits;
    }
}
