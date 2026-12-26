using System.Buffers.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;
using Testcontainers.PostgreSql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Smoke;

/// <summary>
/// The real server on a real port, once per test run, shared by every smoke test class: the app's own
/// <c>Program</c> in Development, browsed at <c>localhost</c> (Chrome takes the auth cookie's
/// <c>Secure</c> flag over plain http there), against a throwaway Postgres container that the dev
/// seeder's Full mode fills at startup. The host lives until the test process exits, and Testcontainers'
/// reaper then removes the container.
/// </summary>
public sealed class SmokeHost
{
    public const string Anonymous = "anonymous";

    private static readonly Lazy<Task<SmokeHost>> Shared = new(StartAsync);

    public static Task<SmokeHost> GetAsync() => Shared.Value;

    private SmokeHost(string baseUrl, Dictionary<string, string> ids)
    {
        BaseUrl = baseUrl;
        Ids = ids;
    }

    public string BaseUrl { get; }

    /// <summary>The seeded rows a page path names by token, e.g. <c>{story}</c>.</summary>
    private Dictionary<string, string> Ids { get; }

    public Dictionary<string, Cookie[]> Cookies { get; } = new() { [Anonymous] = [] };

    /// <summary>
    /// The localStorage entry Blazor's Auto mode reads: present and current, a full load waits for
    /// WebAssembly; absent, it starts a server circuit at once.
    /// </summary>
    public (string Key, string Value) ResourceHash { get; private set; }

    public string Url(string path) =>
        BaseUrl + Regex.Replace(path, @"\{(\w+)\}", m => Ids[m.Groups[1].Value]);

    private static async Task<SmokeHost> StartAsync()
    {
        PostgreSqlContainer database = new PostgreSqlBuilder("postgres:18-alpine")
            .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
            .Build();
        await database.StartAsync();
        string connectionString = database.GetConnectionString();

        SmokeAppFactory factory = new(connectionString);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(factory.WebRoot, recursive: true); }
            catch (IOException) { } // a stray locked file is not worth failing the run over
        };
        factory.UseKestrel(0);
        factory.StartServer();

        SmokeHost host = new($"http://localhost:{factory.ClientOptions.BaseAddress.Port}",
            await SeedAsync(factory.Services, connectionString));
        await host.SignInAsync(SmokePages.Viewers);
        return host;
    }

    /// <summary>
    /// Finds the rows the dev seeder made and adds the few it does not, so every parameterized route has
    /// a real target and every page a viewer it is meant for.
    /// </summary>
    private static async Task<Dictionary<string, string>> SeedAsync(IServiceProvider services, string connectionString)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // The dev settings name Brian's own database; Program.cs must have taken the container's instead.
        // Checked after startup, so a failed override has at most migrated that database and seeded it if
        // empty, as the dev server does on its own next start; no page load reaches it.
        if (db.Database.GetConnectionString() != connectionString)
            throw new InvalidOperationException("The smoke host's database is not the test container; refusing to run.");

        Dictionary<string, int> users = await db.Users.ToDictionaryAsync(u => u.UserName!, u => u.Id);
        Story flagship = await db.Stories.SingleAsync(s => s.StoryDetail!.Slug == "seed-story-1");
        DateTime now = DateTime.UtcNow;

        CustomList list = new() { UserId = users["TestUser"], ListName = "Smoke list", IsPublic = true, DateCreated = now };
        Series series = new() { AuthorId = users["AuthorAlpha"], Name = "Smoke series", DateCreated = now };
        SavedTagSelection selection = new()
            { UserId = users["TestUser"], Nickname = "Smoke selection", IsPublic = true, DateCreated = now };
        SiteBlogPost announcement = new()
        {
            AuthorId = users["AdminUser"], Title = "Smoke announcement", Content = "<p>Smoke announcement.</p>",
            IsPublished = true, DateCreated = now, LastUpdatedDate = now, Rating = Rating.E,
        };
        Tag saura = await db.Tags.SingleAsync(t => t.TagName == "Saura (Silver Resistance)");
        (await db.Users.SingleAsync(u => u.UserName == SmokePages.TwoFactor)).TwoFactorEnabled = true;
        db.AddRange(list, series, selection, announcement);
        db.FanonLinks.Add(new FanonLink
            { NormalizedName = "saura", BaseTagId = saura.ParentTagId!.Value, TargetTagId = saura.TagId, DateLinked = now });
        await db.SaveChangesAsync();

        UserManager<User> userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        byte[] credentialId = [1, 2, 3, 4];
        IdentityResult passkey = await userManager.AddOrUpdatePasskeyAsync((await userManager.FindByNameAsync("TestUser"))!,
            new UserPasskeyInfo(credentialId, [5], DateTimeOffset.UtcNow, 0, null, true, false, false, [6], [7]) { Name = "Smoke passkey" });
        if (!passkey.Succeeded) throw new InvalidOperationException($"Seeding a passkey failed: {passkey.Errors.First().Description}");

        // The discovery marts, which the app's mart worker builds at startup; tree search reads them.
        await scope.ServiceProvider.GetRequiredService<DiscoveryMartRebuilder>().RebuildAllAsync(CancellationToken.None);

        return new Dictionary<string, string>
        {
            ["story"] = flagship.StoryId.ToString(),
            ["author"] = users["AuthorAlpha"].ToString(),
            ["testUser"] = users["TestUser"].ToString(),
            ["blogPost"] = (await db.ProfileBlogPosts.SingleAsync(p => p.Title == "Seed Blog Post: Published, Linked Story")).BlogPostId.ToString(),
            ["group"] = (await db.Groups.SingleAsync(g => g.GroupName == "Seed Group: Standard")).GroupId.ToString(),
            ["conversation"] = (await db.ConversationParticipants.FirstAsync(p => p.UserId == users["TestUser"])).ConversationId.ToString(),
            ["list"] = list.CustomListId.ToString(),
            ["series"] = series.SeriesId.ToString(),
            ["selection"] = selection.SavedTagSelectionId.ToString(),
            ["announcement"] = announcement.BlogPostId.ToString(),
            ["fanonTag"] = saura.TagId.ToString(),
            ["passkey"] = Base64Url.EncodeToString(credentialId),
        };
    }

    private async Task SignInAsync(IEnumerable<string> viewers)
    {
        using IPlaywright playwright = await Playwright.CreateAsync();
        await using IBrowser browser = await SmokeBrowser.LaunchAsync(playwright);
        foreach (string viewer in viewers)
        {
            await using IBrowserContext context = await browser.NewContextAsync();
            IPage page = await context.NewPageAsync();
            IResponse? response = await SmokeBrowser.GotoAsync(page, $"{BaseUrl}/dev/wu12/login-as/{viewer}");
            if (response?.Status != 200) throw new InvalidOperationException($"Signing in as {viewer} answered {response?.Status}.");
            Cookies[viewer] = (await context.CookiesAsync()).Select(c => new Cookie
            {
                Name = c.Name, Value = c.Value, Domain = c.Domain, Path = c.Path, Expires = c.Expires,
                HttpOnly = c.HttpOnly, Secure = c.Secure, SameSite = c.SameSite,
            }).ToArray();

            if (ResourceHash.Key is null)
            {
                // The first visit's background download writes the entry once the bundle is in.
                string[] entry = (await (await page.WaitForFunctionAsync(
                    "() => { const k = Object.keys(localStorage).find(k => k.startsWith('blazor-resource-hash:')); return k && [k, localStorage.getItem(k)]; }",
                    null, new() { Timeout = SmokeBrowser.StartTimeout })).JsonValueAsync<string[]>())!;
                ResourceHash = (entry[0], entry[1]);
            }
        }
    }

    /// <summary>
    /// The app as it runs locally, against the container, with a web root of its own, so nothing it
    /// writes or sweeps there is Brian's, and without its timer-driven hosted services, which race the
    /// seeding and which no page load needs.
    /// </summary>
    private sealed class SmokeAppFactory(string connectionString) : WebApplicationFactory<Program>
    {
        public string WebRoot { get; } = Directory.CreateTempSubdirectory("canalave-smoke-").FullName;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Development);
            builder.UseWebRoot(WebRoot);
            // Host settings reach the builder before Program.cs reads the connection string eagerly.
            builder.UseSetting("ConnectionStrings:canalavedb", connectionString);
            builder.ConfigureServices(services =>
            {
                foreach (ServiceDescriptor worker in services
                             .Where(d => d.ServiceType == typeof(IHostedService)
                                         && d.ImplementationType?.Assembly == typeof(Program).Assembly)
                             .ToList())
                    services.Remove(worker);
            });
        }
    }
}
