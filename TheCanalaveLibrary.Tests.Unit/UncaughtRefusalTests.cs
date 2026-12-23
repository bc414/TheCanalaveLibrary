using System.Text.RegularExpressions;
using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Every handler of a SharedUI component catches whatever a service call behind a sign-in throws. An expired
/// session refuses such a call, and a refusal or a fault nothing catches reaches the page's error boundary, which
/// replaces the page. That was fixed one component at a time (the interaction panel, the follow button, the
/// report dialog, the tag-selection flyout) while seven more still did it. The gated service methods are read
/// off the server's endpoint files, so a new endpoint is covered without a list here. The scan reads text: it
/// sees a component's private handlers its markup names and its <c>public async Task</c> methods, which a host
/// calls. A page's own first load is not a handler: a page that cannot load belongs to the boundary. Tier: Unit.
/// </summary>
public class UncaughtRefusalTests
{
    // A filter lets the rest through: one that names types an expired session, and IsUserFacing a server fault.
    private static readonly Regex CatchesARefusal = new(@"catch\s*\(Exception(?: \w+)?\)\s*\{");

    [Fact]
    public void NoHandlerCallsAServiceBehindASignInUncaught()
    {
        HashSet<string> gated = [.. Sources("TheCanalaveLibrary.Server", "*Endpoints.cs").SelectMany(f => GatedMethods(f.Text))];
        gated.Should().Contain(
            [nameof(ICustomListReadService.GetMyListMembershipsAsync), nameof(IContentRevealService.GetMyRevealsAsync)],
            "one is gated on its own route and one by its route group");

        string.Join(", ", Sources("TheCanalaveLibrary.SharedUI", "*.razor")
                .SelectMany(f => UncaughtHandlers(f.Text, gated).Select(handler => $"{f.Name} {handler}")))
            .Should().BeEmpty("a refused call shows its message beside the control that made it");
    }

    [Theory]
    [InlineData("await Things.GetMineAsync();", true)]
    [InlineData("await LoadAsync();", true)]
    [InlineData("try { await LoadAsync(); } catch (ImportException) { }", true)]
    [InlineData("try { await LoadAsync(); } catch (Exception ex) when (ex is ImportException or UnauthorizedAccessException) { }", true)]
    [InlineData("await RunNarrowlyAsync(LoadAsync);", true)]
    [InlineData("await Others.GetMineAsync();", true)]
    [InlineData("try { await LoadAsync(); } finally { }", true)]
    [InlineData("try { } catch (Exception) { await LoadAsync(); }", true)]
    [InlineData("try { await LoadAsync(); } catch (ImportException) { } catch (Exception ex) { }", false)]
    [InlineData("try { await LoadAsync(); } catch (Exception ex) when (IsUserFacing(ex)) { }", true)]
    [InlineData("await RunAsync(async () => { await Things.GetMineAsync(); });", false)]
    [InlineData("await RunAsync(LoadAsync);", false)]
    [InlineData("await Loader.ShowAsync(LoadAsync);", true)]
    [InlineData("await Loader.ReloadAsync(LoadAsync);", false)]
    [InlineData("await Things.GetPublicAsync(); // unlike Things.GetMineAsync()", false)]
    public void TheScanSeesAnUncaughtCall(string body, bool found)
    {
        const string endpoints = """
            group.MapGet("/", (IThings things) => things.GetPublicAsync());
            group.MapGet("/mine", (IThings things) => things.GetMineAsync()).RequireAuthorization();
            """;
        string component = $$"""
            @inject IThings Things
            <button @onclick="Handle">Go</button>
            @code {
                [Inject] private IThings Others { get; set; } = default!;
                private PageLoader Loader => field ??= new(Logger, "things", () => []);

                private async Task Handle()
                {
                    {{body}}
                }

                private async Task LoadAsync()
                {
                    await Things.GetMineAsync();
                }

                private async Task RunAsync(Func<Task> action)
                {
                    try { await action(); }
                    catch (Exception ex) { Show(ex); }
                }

                private async Task RunNarrowlyAsync(Func<Task> action)
                {
                    try { await action(); }
                    catch (Exception ex) when (ex is ImportException) { Show(ex); }
                }
            }
            """;

        UncaughtHandlers(component, [.. GatedMethods(endpoints)]).Any().Should().Be(found);
    }

    /// <summary>The service methods an endpoint file calls behind <c>RequireAuthorization</c>, on the route or its group.</summary>
    private static IEnumerable<string> GatedMethods(string source)
    {
        source = WithoutComments(source);
        HashSet<string> gatedGroups = [.. Regex.Matches(source, @"(\w+)\s*=\s*\w+\s*\.MapGroup\([^;]*RequireAuthorization")
            .Select(m => m.Groups[1].Value)];
        return Regex.Split(source, @"(?=\b\w+\s*\.Map(?:Get|Post|Put|Delete)\()").Skip(1)
            .Where(route => route.Contains(".RequireAuthorization(") || gatedGroups.Contains(Regex.Match(route, @"\w+").Value))
            .SelectMany(route => Regex.Matches(route, @"\b\w+\.(\w+Async)\(").Select(m => m.Groups[1].Value));
    }

    /// <summary>The handlers of a component from which a call of a <paramref name="gated"/> method, its own or a helper's, can throw.</summary>
    private static IEnumerable<string> UncaughtHandlers(string source, HashSet<string> gated)
    {
        (string markup, string services, List<(string Name, string Body)> methods) = Component(source);
        // A typeahead catches what its search method throws (CanalaveTypeahead.HandleInputAsync).
        markup = Regex.Replace(markup, @"(?s)@\*.*?\*@|SearchMethod=""\w+""", "");
        HashSet<string> catching = Catching(methods);
        HashSet<string> throwing = Throwing(methods, services, gated.Contains, catching);

        // A [JSInvokable] method's exception goes back to the script, so its body starts with the attribute and is no match.
        return methods.Where(m => throwing.Contains(m.Name)
                && (Regex.IsMatch(markup, $@"\b{m.Name}\b") || Regex.IsMatch(m.Body, @"^\s*public async Task\b")))
            .Select(m => m.Name);
    }

    /// <summary>The methods that catch a refusal somewhere in them.</summary>
    internal static HashSet<string> Catching(List<(string Name, string Body)> methods) =>
        [.. methods.Where(m => CatchesARefusal.IsMatch(m.Body)).Select(m => m.Name)];

    /// <summary>The methods from which a service call <paramref name="counts"/> names, their own or a helper's, can throw.</summary>
    internal static HashSet<string> Throwing(
        List<(string Name, string Body)> methods, string services, Func<string, bool> counts, HashSet<string> catching)
    {
        HashSet<string> throwing = [.. methods
            .Where(m => Regex.Matches(m.Body, $@"\b(?:{services})\.(\w+)")
                .Any(call => counts(call.Groups[1].Value) && !IsCaught(m.Body, call.Index, catching)))
            .Select(m => m.Name)];
        while (methods.FirstOrDefault(m => !throwing.Contains(m.Name) && throwing.Any(helper =>
                   Regex.Matches(m.Body, $@"\b{helper}\b").Any(call => !IsCaught(m.Body, call.Index, catching)))) is { Name: { } name })
            throwing.Add(name);
        return throwing;
    }

    /// <summary>A component's markup, the services it injects, as alternatives of a regex, and the methods of its
    /// <c>@code</c> block, which are none when it injects no service.</summary>
    internal static (string Markup, string Services, List<(string Name, string Body)> Methods) Component(string source)
    {
        Match codeBlock = Regex.Match(source, "(?m)^@code");
        string services = string.Join('|', Regex.Matches(source, @"(?m)^(?:@inject|\s*\[Inject\][^;{]*?)\s+I\w+\s+(\w+)").Select(m => m.Groups[1].Value));
        if (!codeBlock.Success || services.Length == 0) return (source, services, []);

        string code = WithoutComments(source[codeBlock.Index..]);
        // Fields and properties count too, so that none is read as the end of the method above it.
        MatchCollection heads = Regex.Matches(code, @"(?m)^(?:    \[JSInvokable\]\s*?\n)?    (?:private|public|protected|internal)[^\n;=]*?\b(\w+)\s*(?:[(=;{]|$)");
        List<(string Name, string Body)> methods = [.. heads.Select((head, i) =>
            (head.Groups[1].Value, code[head.Index..(i + 1 < heads.Count ? heads[i + 1].Index : code.Length)]))];
        // A PageLoader's reload catches what the read handed to it throws; its ShowAsync hands it on.
        if (code.Contains("PageLoader "))
            methods.Add(("ReloadAsync", "    public async Task ReloadAsync(Func<Task<Action>> read) { try { await read(); } catch (Exception ex) { } }"));
        return (source[..codeBlock.Index], services, methods);
    }

    /// <summary>Whether the call at <paramref name="at"/> sits in a <c>try</c> that catches a refusal, or is
    /// handed to a method of the component that does.</summary>
    internal static bool IsCaught(string body, int at, HashSet<string> catching)
    {
        int braces = 0, parens = 0;
        for (int i = at - 1; i >= 0; i--)
        {
            switch (body[i])
            {
                case '}': braces++; break;
                case '{' when braces > 0: braces--; break;
                case '{' when Regex.IsMatch(body[..i], @"\btry\s*$") && ACatchTakesARefusal(body, BlockEnd(body, i)): return true;
                case ')': parens++; break;
                case '(' when parens > 0: parens--; break;
                case '(' when catching.Contains(Regex.Match(body[..i], @"\w*$").Value): return true;
            }
        }
        return false;
    }

    private static bool ACatchTakesARefusal(string body, int tryEnd)
    {
        Regex clause = new(@"\G\s*catch\b[^{]*\{");
        for (Match m = clause.Match(body, tryEnd); m.Success; m = clause.Match(body, BlockEnd(body, m.Index + m.Length - 1)))
            if (CatchesARefusal.IsMatch(m.Value)) return true;
        return false;
    }

    internal static int BlockEnd(string body, int open)
    {
        int depth = 0;
        for (int i = open; i < body.Length; i++)
        {
            if (body[i] == '{') depth++;
            else if (body[i] == '}' && --depth == 0) return i + 1;
        }
        return body.Length;
    }

    internal static string WithoutComments(string source) => Regex.Replace(source, "(?<!:)//.*", "");

    internal static IEnumerable<(string Name, string Text)> Sources(string project, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(BareTransactionTests.RepoRoot(), project), pattern, SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));
}
