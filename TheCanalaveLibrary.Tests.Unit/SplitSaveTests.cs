using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A form is stored whole or not at all: no server method commits twice, no page sends a write from a loop, and a
/// method that sets several properties of a loaded row from a form locks the row first, since a save stores only what
/// differs from what it read. An import that stored its chapters one by one was fixed (2026-12-24) while the profile
/// form still stored its tagline and then its bio, the spotlight settings were sent one by one and a story moved to
/// another folder was filed in the new one before it left the old; and the story's edit took the lock while a group's,
/// a series' and a chapter's did not. A chapter's read mark, whose story was started and completed by another service's
/// commits, and a fanon link's invitations were still split after that: the scan did not follow a call. Not seen: a
/// commit that <c>UserManager</c>, a service given by its class or by an interface not named for it, a method handed
/// over or an endpoint's call makes; one made again in a server's loop; the server's own <c>.razor</c> account pages; a
/// page's two writes one after the other; a form whose type is not named <c>Dto</c>; or a lock taken after the load.
/// Tier: Unit.
/// </summary>
public class SplitSaveTests
{
    // Methods the scan finds and accepts, each with why.
    private static readonly Dictionary<string, string> Accepted = new()
    {
        ["ServerBadgeWriteService.cs AwardAsync"] = "it stores either a count or a new badge",
        ["ServerDiscoveryFilterSettingsService.cs SetOverrideAsync"] = "it either deletes the row or stores it",
        ["NotificationSettingUpsert.cs UnsubscribeAsync"] = "it either stores the row or clears it",
        ["ServerRecommendationWriteService.cs RecordSuccessAsync"] = "it either records the success or tidies up after one recorded before",
        ["ServerModerationWriteService.cs SubmitReportAsync"] = "the second save is the first again, once that was refused",
        ["ServerModerationWriteService.cs AssignGroupAdminAsync"] = "the second save is the first again, once that was refused",
        ["ServerUserStoryInteractionWriteService.cs SetStateOnceAsync"] = "the row it makes first and the one it takes away last hold nothing, and no page shows them",
        ["ServerUserStoryInteractionWriteService.cs SetReadItLaterOnceAsync"] = "the row it makes first holds nothing, and no page shows it",
        ["ServerUserStoryInteractionWriteService.cs StoreStartAsync"] = "the row it makes first holds nothing, and no page shows it",
        ["ServerUserStoryInteractionWriteService.cs StoreCompletionAsync"] = "the row it makes first holds nothing, and no page shows it",
        ["ServerPollWriteService.cs ApplyEditAsync"] = "it runs in its caller's WriteTransaction",
        ["ServerModerationWriteService.cs AdjustActiveReportCountAsync"] = "it moves the counter of one kind of target",
        ["ServerChapterReadMarkWriteService.cs SetChapterReadAsync"] = "it either takes the mark away or makes it",
        ["ServerChapterReadMarkWriteService.cs SetAllChaptersReadAsync"] = "it either takes the marks away or makes them",
        ["ServerBlogPostWriteService.cs CreateSiteBlogPostAsync"] = "the second notes that the announcement was sent, and its failure is logged",
        ["ServerBlogPostWriteService.cs UpdateSiteBlogPostAsync"] = "the second notes that the announcement was sent, and its failure is logged",
        ["ServerStoryAcknowledgmentWriteService.cs AcceptAsync"] = "the second is the badge, and its failure is logged",
        ["ServerNotificationWriteService.cs NotifyNewGroupStoryAsync"] = "each stores one kind of notification, and its caller logs a failure",
        ["ServerNotificationWriteService.cs NotifyNewProfileBlogPostAsync"] = "each stores one kind of notification, and its caller logs a failure",
        ["ServerExternalVerificationWriteService.cs SubmitAccountForVerificationAsync"] = "the code it makes first is the member's for every request",
        ["ApplicationDbContext.cs SaveChangesAsync"] = "it saves either in its caller's transaction or in its own",
        ["NotificationSettingsPage.razor HandleToggleAsync"] = "each turn is a click's own save",
        ["SettingsPage.razor HandleToggleDiscoveryFilterAsync"] = "each turn is a click's own save",
        ["StoryChapterImport.razor HandleFilesSelected"] = "it reads the files and stores nothing",
    };

    [Fact]
    public void NoPressIsStoredInTwoCommits() =>
        CommittingTwice(UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs").Where(f => f.Name != "DataSeeder.cs"))
            .Concat(UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
                .SelectMany(f => WritingInALoop(f.Text).Select(method => $"{f.Name} {method}")))
            .Should().BeEquivalentTo(Accepted.Keys, "a failure between two commits is told as a refusal of what is half stored");

    [Fact]
    public void AFormSavedIntoALoadedRow_LocksItFirst() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs")
            .SelectMany(f => SavingAFormUnlocked(f.Text).Select(method => $"{f.Name} {method}"))
            .Should().BeEquivalentTo(
            [
                "ServerStoryWriteService.cs StoreNewStoryAsync", // it stores a new story
            ], "of two saves at once, each would leave a part");

    [Theory]
    [InlineData("await db.SaveChangesAsync(); await WriteTransaction.RunAsync(db, () => db.Rows.ExecuteDeleteAsync());", true)]
    [InlineData("await db.Rows.ExecuteUpdateAsync(s => s); await db.SaveChangesAsync();", true)]
    [InlineData("await WriteTransaction.RunAsync(db, async () => { await db.SaveChangesAsync(); await db.SaveChangesAsync(); });", false)]
    [InlineData("await db.SaveChangesAsync(); await PostCommitCounter.MoveAsync(log, \"n\", 1, () => db.Rows.ExecuteUpdateAsync(s => s));", false)]
    [InlineData("await db.SaveChangesAsync(); // then SaveChangesAsync() again", false)]
    [InlineData("await OtherAsync(db); await OtherAsync(db);", true)]
    [InlineData("await db.SaveChangesAsync(); await boxes.FillAsync(1);", true)]
    [InlineData("await db.SaveChangesAsync(); await ServerBoxWriteService.StoreAsync(db);", true)]
    [InlineData("await db.SaveChangesAsync(); await boxes.CountAsync(1);", false)]
    [InlineData("await WriteTransaction.RunAsync(db, async () => { await OtherAsync(db); await ServerBoxWriteService.StoreAsync(db); });", false)]
    public void TheScanSeesASecondCommit(string body, bool found) =>
        CommittingTwice(
        [
            ("Things.cs", $$"""
                class Things(Db db, IBoxWriteService boxes)
                {
                    public async Task<(int A, int B)> FirstAsync()
                    {
                        {{body}}
                    }

                    private static Task OtherAsync(Db db) => db.SaveChangesAsync();
                }
                """),
            ("ServerBoxWriteService.cs", """
                class ServerBoxWriteService(Db db) : IBoxWriteService
                {
                    public Task FillAsync(int id) => StoreAsync(db);

                    internal static Task StoreAsync(Db db) => db.SaveChangesAsync();

                    public Task<int> CountAsync(int id) => db.Boxes.CountAsync();
                }
                """),
        ]).Should().BeEquivalentTo(found ? ["Things.cs FirstAsync"] : Array.Empty<string>());

    [Theory]
    [InlineData("thing.Name = dto.Name;\nif (changed) thing!.Kind = dto.Kind;", true)]
    [InlineData("await db.Database.ExecuteSqlAsync($\"SELECT 1 FROM things FOR NO KEY UPDATE\");\nthing.Name = dto.Name;\nthing.Kind = dto.Kind;", false)]
    [InlineData("Thing thing = await LockThingAsync(dto.Id);\nthing.Name = dto.Name;\nthing.Kind = dto.Kind;", false)]
    [InlineData("dto.Name = dto.Name.Trim();\nthing.Name = dto.Name;", false)]
    public void TheScanSeesAFormSavedWithoutALock(string body, bool found) =>
        SavingAFormUnlocked($$"""
            class Things
            {
                public Task UpdateAsync(ThingDto dto) => WriteTransaction.RunAsync(db, async () =>
                {
                    {{body}}
                    await db.SaveChangesAsync();
                });
            }
            """).Should().BeEquivalentTo(found ? ["UpdateAsync"] : Array.Empty<string>());

    [Theory]
    [InlineData("foreach (int id in _ids) await Things.SetAsync(id);", true)]
    [InlineData("foreach ((int id, int to) in _ids)\n{\n    if (id != to)\n        await Things.SetAsync(id);\n}", true)]
    [InlineData("while (_queue.TryDequeue(out int id)) { try { await Things.SetAsync(id); } finally { } }", true)]
    [InlineData("foreach (int id in _ids) _all.Add(await Things.GetAsync(id));", false)]
    [InlineData("foreach (int id in _ids) { _all.Add(id); } await Things.SetAsync(_all);", false)]
    public void TheScanSeesAWriteInALoop(string body, bool found) =>
        WritingInALoop($$"""
            @inject IThings Things
            @code {
                private async Task Handle()
                {
                    {{body}}
                }
            }
            """).Any().Should().Be(found);

    // A call's parentheses and all that is in them.
    private const string Arguments = @"\((?>[^()]+|(?<open>\()|(?<-open>\)))*(?(open)(?!))\)";

    /// <summary>The methods that commit more than once, the commits of the methods they call counted: one of their own
    /// class, of a class called by its name, or of a service whose interface their class is given.</summary>
    private static List<string> CommittingTwice(IEnumerable<(string Name, string Text)> sources)
    {
        List<(string Method, int Commits, string[] Calls)> methods = [];
        foreach ((string file, string text) in sources)
        {
            // A counter follows its commit by design, and a transaction is one commit whatever is in it.
            string source = Regex.Replace(UncaughtRefusalTests.WithoutComments(text), @"PostCommitCounter\.\w+" + Arguments, "");
            source = Regex.Replace(source, @"WriteTransaction\.\w+" + Arguments, ".SaveChangesAsync()");
            Dictionary<string, string> given = Regex.Matches(source, @"\bI([A-Z]\w+) (\w+)[,)]")
                .DistinctBy(m => m.Groups[2].Value).ToDictionary(m => m.Groups[2].Value, m => $"Server{m.Groups[1].Value}.cs");
            methods.AddRange(Methods(source).Select(method => ($"{file} {method.Name}",
                Regex.Count(method.Body, @"\.(?:SaveChanges|ExecuteUpdate|ExecuteDelete)Async\("),
                // One method of an endpoints file maps many requests, each with a call of its own.
                file.EndsWith("Endpoints.cs") ? [] : Regex.Matches(method.Body, @"(?<![\w.])(?:(\w+)\.)?(\w+)\(").Where(call => call.Groups[2].Value != method.Name)
                    .Select(call => (call.Groups[1].Value is { Length: > 0 } on ? given.GetValueOrDefault(on, $"{on}.cs") : file) + $" {call.Groups[2].Value}")
                    .ToArray())));
        }

        HashSet<string> committing = [];
        int before;
        do
        {
            before = committing.Count;
            committing.UnionWith(methods.Where(m => m.Commits > 0 || m.Calls.Any(committing.Contains)).Select(m => m.Method).ToList());
        } while (committing.Count > before);
        return [.. methods.Where(m => m.Commits + m.Calls.Count(committing.Contains) > 1).Select(m => m.Method)];
    }

    private static IEnumerable<string> SavingAFormUnlocked(string source) =>
        MethodsWhere(UncaughtRefusalTests.WithoutComments(source), method =>
            Regex.IsMatch(method, @"\A[^{]*?\w+D(?:to|TO) \w+[,)]")
            && method.Contains(".SaveChangesAsync(")
            && Regex.Matches(method, @"(?m)^\s*(?:if \(.*\) )?(?!\w*(?:dto|DTO)\.)[a-z]\w*!?\.[A-Z][\w!.]*\s*=(?![=>])").Count > 1
            && !Regex.IsMatch(method, @"FOR NO KEY UPDATE|\bLock\w+Async\("));

    /// <summary>The names of the source's methods whose text the condition holds for.</summary>
    internal static IEnumerable<string> MethodsWhere(string source, Func<string, bool> condition) =>
        Methods(source).Where(method => condition(method.Body)).Select(method => method.Name);

    private static IEnumerable<(string Name, string Body)> Methods(string source) =>
        Regex.Split(source, @"(?m)^(?=    (?:public|private|protected|internal)\b[^\n=;]*\()")
            .Select(method => (Regex.Match(method, @"(\w+)(?:<\w+>)?\(").Groups[1].Value, method));

    private static IEnumerable<string> WritingInALoop(string source)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex write = new($@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\(");
        return methods.Where(m => Regex.Matches(m.Body, @"\b(?:foreach|for|while)\s*" + Arguments + @"\s*(\{)?")
                .Any(loop => write.IsMatch(m.Body[(loop.Index + loop.Length)..(loop.Groups[1].Success
                    ? UncaughtRefusalTests.BlockEnd(m.Body, loop.Groups[1].Index)
                    : m.Body.IndexOf(';', loop.Index + loop.Length))])))
            .Select(m => m.Name);
    }
}
