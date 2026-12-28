using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Every handler of a SharedUI component catches whatever a service call throws. An expired session, a lost connection
/// or a server fault fails it, and a failure nothing catches reaches the page's error boundary, which replaces the page
/// and what is typed on it. That was fixed one component at a time (the interaction panel, the follow button, the
/// report dialog, the tag-selection flyout) while seven more still did it, and then for the calls behind a sign-in
/// alone while a page turn, a filter or a search still did (2026-12-28). The scan reads text: it sees a component's
/// private handlers its markup names and its <c>public async Task</c> methods, which a host calls. A handler that is
/// only handed to a child which catches what it throws, as a pager does a page turn, needs no catch of its own. It
/// does not see a call that the markup itself makes, nor one to the browser (<see cref="BrowserCallTests"/>). A page's
/// own first load is not a handler: a page that cannot load belongs to the boundary. Tier: Unit.
/// </summary>
public class UncaughtRefusalTests
{
    // A filter lets the rest through: one that names types an expired session, and IsUserFacing a server fault.
    private static readonly Regex CatchesARefusal = new(@"catch\s*\(Exception(?: \w+)?\)\s*\{");

    [Fact]
    public void NoHandlerCallsAServiceUncaught()
    {
        Dictionary<string, string> components = Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .ToDictionary(f => Path.GetFileNameWithoutExtension(f.Name), f => f.Text);
        ChildCatches(components, "StoryDeck", "OnPageChanged").Should().BeTrue("the pager it hands the turn to does");
        ChildCatches(components, "StoryCard", "OnReport").Should().BeFalse();

        string.Join(", ", components.SelectMany(c => UncaughtHandlers(c.Value, components).Select(handler => $"{c.Key} {handler}")))
            .Should().BeEmpty("a failed call shows its message beside the control that made it");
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
    [InlineData("await _failure.CatchAsync(LoadAsync);", false)]
    [InlineData("try { await Things.GetMineAsync(); } catch (Exception ex) { Show(ex); throw; }", true)]
    [InlineData("Things.Forget(); // unlike Things.GetMineAsync()", false)]
    public void TheScanSeesAnUncaughtCall(string body, bool found)
    {
        string component = $$"""
            @inject IThings Things
            <button @onclick="Handle">Go</button>
            @code {
                [Inject] private IThings Others { get; set; } = default!;
                private PageLoader Loader => field ??= new(Logger, "things", () => []);
                private ReadFailure _failure = null!;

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

        UncaughtHandlers(component, new Dictionary<string, string>()).Any().Should().Be(found);
    }

    [Theory]
    [InlineData("await OnAsked.InvokeAsync(1);", false)]
    [InlineData("await _failure.CatchAsync(() => OnAsked.InvokeAsync(1));", true)]
    [InlineData("try { await OnAsked.InvokeAsync(1); } catch (Exception ex) { }", true)]
    public void AHandlerHandedToAChildNeedsNoCatchOnlyWhereTheChildCatches(string ask, bool catches)
    {
        Dictionary<string, string> components = new()
        {
            ["Asker"] = $$"""
                <button @onclick="Ask">Go</button>
                @code {
                    [Parameter] public EventCallback<int> OnAsked { get; set; }
                    private ReadFailure _failure = null!;

                    private async Task Ask()
                    {
                        {{ask}}
                    }
                }
                """,
            ["Between"] = """<Asker OnAsked="@OnAsked" />""",
        };
        const string host = """
            @inject IThings Things
            <Between Shown="@(1 > 0)" OnAsked="@Load" />
            @code {
                private async Task Load()
                {
                    await Things.GetMineAsync();
                }
            }
            """;

        UncaughtHandlers(host, components).Any().Should().Be(!catches);
    }

    /// <summary>Whether everything the component named <paramref name="tag"/> does with its parameter
    /// <paramref name="callback"/> catches what that throws: its own calls of it, and the children it hands it on to.</summary>
    private static bool ChildCatches(IReadOnlyDictionary<string, string> components, string tag, string callback)
    {
        if (!components.TryGetValue(tag, out string? source)) return false;
        (string markup, _, List<(string Name, string Body)> methods) = Component("@inject INothing Nothing\n" + source);
        markup = WithoutRazorComments(markup);
        (string Tag, string Name)[] handedTo = [.. Regex.Matches(markup, $@"(\w+)=""@?{callback}""").Select(m => (TagAt(markup, m.Index), m.Groups[1].Value))];
        string calls = $@"\b{callback}(?:\.InvokeAsync)?\(";
        bool calledHere = methods.Any(m => Regex.IsMatch(m.Body, calls));
        if (Regex.IsMatch(markup, calls) || (!calledHere && handedTo.Length == 0)) return false;

        HashSet<string> catching = Catching(methods), throwing = [];
        foreach ((string name, string body) in methods)
            if (Regex.Matches(body, calls).Any(call => !IsCaught(body, call.Index, catching))) throwing.Add(name);
        return throwing.Count == 0 && handedTo.All(h => ChildCatches(components, h.Tag, h.Name));
    }

    private static string TagAt(string markup, int at) => Regex.Match(markup[..at], @"<([A-Za-z]\w*)\b", RegexOptions.RightToLeft).Groups[1].Value;

    private static string WithoutRazorComments(string source) => Regex.Replace(source, @"(?s)@\*.*?\*@", "");

    /// <summary>The handlers of a component from which a service call, its own or a helper's, can throw, but for those only
    /// handed to one of the <paramref name="components"/> that catches it.</summary>
    private static IEnumerable<string> UncaughtHandlers(string source, IReadOnlyDictionary<string, string> components)
    {
        source = WithoutRazorComments(source);
        source = Regex.Replace(source, @"(?<= )(\w+)=""(?:@?\w+|@\((?:\(\) => )?\w+(?:\([^()""]*\))?\))""",
            m => ChildCatches(components, TagAt(source, m.Index), m.Groups[1].Value) ? "" : m.Value);
        (string markup, string services, List<(string Name, string Body)> methods) = Component(source);
        HashSet<string> catching = Catching(methods);
        HashSet<string> throwing = Throwing(methods, services, call => call.EndsWith("Async") && !call.StartsWith("Invoke"), catching);

        // A [JSInvokable] method's exception goes back to the script, so its body starts with the attribute and is no match.
        return methods.Where(m => throwing.Contains(m.Name)
                && (Regex.IsMatch(markup, $@"\b{m.Name}\b") || Regex.IsMatch(m.Body, @"^\s*public async Task\b")))
            .Select(m => m.Name);
    }

    /// <summary>The methods that catch a refusal somewhere in them.</summary>
    internal static HashSet<string> Catching(List<(string Name, string Body)> methods) =>
        [.. methods.Where(m => CatchesARefusal.Matches(m.Body).Any(clause => !ThrowsOn(m.Body, clause))).Select(m => m.Name)];

    // A clause that throws what it has caught catches it for no caller.
    private static bool ThrowsOn(string body, Match clause) =>
        body[clause.Index..BlockEnd(body, clause.Index + clause.Length - 1)].Contains("throw;");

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
        if (code.Contains("ReadFailure"))
            methods.Add(("CatchAsync", "    public async Task CatchAsync(Func<Task> read) { try { await read(); } catch (Exception ex) { } }"));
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
            if (CatchesARefusal.IsMatch(m.Value) && !ThrowsOn(body, m)) return true;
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
