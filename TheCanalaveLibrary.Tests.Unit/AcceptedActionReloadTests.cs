using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI handler that re-reads what it shows after an accepted write catches the re-read's failure apart from
/// the write's. In one <c>catch</c> a reload that fails reads as if the action had been refused, so a reply already
/// posted invites a second one, or its message goes to a panel the accepted action has closed. That was fixed on
/// the report queue (2026-12-22) while two dozen more components still did it. The scan reads text: it sees a
/// handler whose <c>try</c> writes and then re-reads, itself or through a method of the component, with nothing
/// nearer to catch the re-read. It does not see what that catch says, a re-read made by a host the component calls
/// back, one made by the method a write is handed to, nor a write handed over without a block of its own
/// (<c>() => DeleteAndLoadAsync()</c>). The RazorComponents tier's <c>AcceptedActionReloadTests</c> holds what each
/// page says.
/// <para>
/// What follows a create, a second write or a call to the browser, is caught apart from it for the same reason: read as
/// the create's refusal, its own left the create form up over what was already stored, and the next Create stored a
/// second story, the next Post a second comment (2026-12-22). The scan goes by the names in <see cref="Creates"/>, and
/// sees neither a second create, nor one repeated in a loop, as an import's is, nor a nearer catch that leaves the
/// create on offer.
/// </para>
/// <para>
/// The re-read also leaves an action's refusal where it is: two actions can be on their way at once, and a list that
/// cleared the page's messages before it was read again took the other one's refusal with it. That was fixed on the
/// group and message pages while five more did it (2026-12-22). The scan goes by the names of the messages: one that
/// says Error or Refusal is an action's, unless it is named for a load, as <c>_reloadError</c> and <c>_listError</c> are,
/// which a load clears for itself. It does not see a refusal that goes with a panel the action closes.
/// </para>
/// <para>
/// Nor does a failed re-read's own message take that place: it is added to what stands there, or has a place of its own.
/// That was fixed on the group and comment pages while ten more wrote it over a refusal shown meanwhile, and a reply's
/// over the word that its text was still in the box (2026-12-23). The scan sees a message made by <c>ReloadMessageFor</c>
/// and assigned to a field named for an action, or shown by <c>ShowServerError</c>, not one a method returns or hands on.
/// </para>
/// <para>
/// Nor does the re-read take what is typed or picked on the page and not yet saved: another control's action set a new
/// folder's rating back to the group's, the spotlight's settings to the stored ones and a poll's ticks to the vote sent,
/// and dropped a story's new links and its other arcs' edits (2026-12-22). The scan sees a field the component itself
/// binds to a control. It does not see a property bound through another object, as an arc's row and a poll's ticks are,
/// nor what a child component edits, as the links are.
/// </para>
/// Tier: Unit.
/// </summary>
public class AcceptedActionReloadTests
{
    // Handlers the scan finds and accepts, each with why.
    private static readonly Dictionary<string, string> Accepted = new()
    {
        ["MessagesPage.razor LoadThreadAsync"] = "opening a conversation is the page's own load, which marks it read on the way",
    };

    [Fact]
    public void NoHandlerShowsAFailedReloadAsTheActionsRefusal() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => HandlersReadingAsRefused(f.Text).Select(handler => $"{f.Name} {handler}"))
            .Should().BeEquivalentTo(Accepted.Keys, "a page says an accepted action went through, whatever its reload does");

    [Theory]
    [InlineData("try { await Things.DeleteAsync(1); await LoadAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.CreateAsync(1); _all = await Things.GetAllAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await DeleteAndLoadAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.DeleteAsync(1); try { await LoadAsync(); } finally { } } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("await GuardAsync(async () => { await Things.DeleteAsync(1); await LoadAsync(); });", true)]
    [InlineData("await GuardAsync(\n    async () =>\n    { await Things.DeleteAsync(1); await LoadAsync(); });", true)]
    [InlineData("await GuardAsync(\"Deleting (for good)\", async () => { await Things.DeleteAsync(1); await LoadAsync(); });", true)]
    [InlineData("try { await Things.DeleteAsync(1); await Loader.ShowAsync(LoadAsync); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.DeleteAsync(1); await Loader.ReloadAsync(LoadAsync); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("await GuardAsync(async () => { await Things.DeleteAsync(1); await ReloadAsync(); });", false)]
    [InlineData("try { await Things.DeleteAsync(1); await ReloadAsync(); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await Things.DeleteAsync(1); await GuardAsync(LoadAsync); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await Things.DeleteAsync(1); try { await LoadAsync(); } catch (Exception ex) { Say(ex); } } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await Things.DeleteAsync(1); } catch (Exception ex) { Show(ex); return; } await ReloadAsync();", false)]
    [InlineData("try { await LoadAsync(); await Things.DeleteAsync(1); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await LoadAsync(); } catch (Exception ex) { Show(ex); }", false)]
    public void TheScanSeesAReloadInTheWritesCatch(string body, bool found) =>
        HandlersReadingAsRefused(ComponentWith(body)).Any().Should().Be(found);

    // What the site calls a write that makes something new, which a second one would make again.
    private const string Creates = "Create|Post|Send|Start|Submit|Copy|Clone|Redeem|Request";

    [Fact]
    public void NoHandlerOffersACreateAgainForItsSecondStepsRefusal() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => HandlersOfferingTheCreateAgain(f.Text).Select(handler => $"{f.Name} {handler}"))
            .Should().BeEquivalentTo(["ChapterEditorPage.razor HandleValidSubmit", "TagDirectoryPage.razor HandleEditorSaveAsync"],
                "these two create or save, never both");

    [Theory]
    [InlineData("try { await Things.CreateAsync(1); await Things.AddAsync(1); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.CreateAsync(1); await DeleteAndLoadAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { int a = 1; await AddToAsync(await Things.CreateAsync(a)); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.PostAsync(1); await _composer.ClearAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.PostAsync(1); await _autosave.ClearAsync(); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await Things.CreateAsync(1); await GuardAsync(() => Things.AddAsync(1)); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await Things.CreateAsync(1); } catch (Exception ex) { Show(ex); return; } await Things.AddAsync(1);", false)]
    [InlineData("try { await Things.CreateAsync(1); await LoadAsync(); } catch (Exception ex) { Show(ex); }", false)]
    public void TheScanSeesASecondWriteInTheCreatesCatch(string body, bool found) =>
        HandlersOfferingTheCreateAgain(ComponentWith(body)).Any().Should().Be(found);

    [Fact]
    public void NoReloadTakesAnActionsRefusalAway() =>
        string.Join(", ", UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
                .SelectMany(f => ReloadsClearingARefusal(f.Text).Select(load => $"{f.Name} {load}")))
            .Should().BeEmpty("a refusal shown while an action is on its way outlasts the reload after it");

    [Theory]
    [InlineData("_error = null;", true)]
    [InlineData("(_error, _errorIsSessionExpired) = (null, false);", true)]
    [InlineData("_errors = [];", true)]
    [InlineData("_errors.Clear();", true)]
    [InlineData("_rescueRefusal = null;", true)]
    [InlineData("ClearErrors();", true)]
    [InlineData("_reloadError = null;", false)]
    [InlineData("(_loadError, _loadErrorIsSessionExpired) = (null, false);", false)]
    [InlineData("_loading = true;", false)]
    public void TheScanSeesARefusalAReloadClears(string first, bool found)
    {
        ReloadsClearingARefusal(ComponentWith("await DeleteAndLoadAsync();", first)).Any().Should().Be(found);
        ReloadsClearingARefusal(ComponentWith(DeletesAndHandsTheLoadOn, first)).Any().Should().Be(found);
        ReloadsClearingARefusal(ComponentWith("await LoadAsync();", first).Replace("Things.DeleteAsync(1)", "Task.Yield()"))
            .Should().BeEmpty("a load no write leads to is a click's own");
    }

    // Still to be corrected: another action can be refused in that place while the reload is on its way. A page that gets
    // its own place for the message, or adds it, leaves this list, and none joins it.
    private static readonly string[] ReplacingAnActionsMessage =
    [
        "ChapterEditorPage.razor ReloadVersionsAfterActionAsync", "TagAdoptionDetailPage.razor ReloadAfterActionAsync",
        "TagAdoptionsPage.razor ReloadAfterActionAsync", "ModSubmissionsPage.razor ReloadAfterActionAsync",
        "NotificationsPage.razor ReloadAfterMarkAllReadAsync", "ProfilePage.razor ReloadVouchesAfterRemovalAsync",
        "SettingsPage.razor ReloadExternalAccountsAsync", "StoryEditorPage.razor ReloadLinkStatusAfterRequestAsync",
    ];

    // These take no other action of that place while one is on its way, so nothing stands there.
    private static readonly string[] ReplacingNothing =
    [
        "ModSpotlightPage.razor ReloadAfterActionAsync", "PollView.razor ReloadAfterActionAsync",
        "ReadItLaterRecommendationCard.razor RaiseSavedAsync", "RecommendationSection.razor ReloadMarksAfterReadItLaterAsync",
        "SeriesCreateEditPage.razor ReloadMembersAfterActionAsync", "SpotlightRedemptionPage.razor ReloadAfterActionAsync",
    ];

    [Fact]
    public void NoFailedReloadsMessageReplacesAnActions() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => ReloadMessagesReplacingAnActions(f.Text).Select(method => $"{f.Name} {method}"))
            .Should().BeEquivalentTo([.. ReplacingAnActionsMessage, .. ReplacingNothing],
                "a refusal shown meanwhile stays, beside the word that what is shown is out of date");

    [Theory]
    [InlineData("_error = \"It went through. \" + Logger.ReloadMessageFor(ex, \"\");", true)]
    [InlineData("_errorMessage = \"It went through. \"\n                + Logger.ReloadMessageFor(ex, \"\");", true)]
    [InlineData("_errors = [\"It went through. \" + Logger.ReloadMessageFor(ex, \"\")];", true)]
    [InlineData("(_error, _errorIsSessionExpired) = (Logger.ReloadMessageFor(ex, \"\"), true);", true)]
    [InlineData("_viewModel.ShowServerError(ex, \"It went through. \" + Logger.ReloadMessageFor(ex, \"\"));", true)]
    [InlineData("_error = $\"{_error} It went through. \" + Logger.ReloadMessageFor(ex, \"\");", false)]
    [InlineData("_error = null; _reloadError = \"It went through. \" + Logger.ReloadMessageFor(ex, \"\");", false)]
    [InlineData("_errors.Add(Logger.ReloadMessageFor(ex, \"\"));", false)]
    [InlineData("_error = Logger.UserMessageFor(ex, \"\");", false)]
    public void TheScanSeesAReloadsMessageReplacingAnActions(string shows, bool found) =>
        ReloadMessagesReplacingAnActions(ComponentWith($"try {{ await LoadAsync(); }} catch (Exception ex) {{ {shows} }}")).Any().Should().Be(found);

    [Fact]
    public void NoReloadTakesWhatIsTypedAway() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => ReloadsReplacingInput(f.Text).Select(load => $"{f.Name} {load}"))
            .Should().BeEquivalentTo(AcceptedForInput.Keys, "what is typed and not yet saved outlasts the reload after another control's action");

    private static readonly Dictionary<string, string> AcceptedForInput = new()
    {
        ["GroupFolderManagementPage.razor ShowGroup"] = "it changes only a rating the group no longer allows and a parent that is gone",
        ["GroupAdminRescuePanel.razor LoadMembersAsync"] = "it clears only a member who has left",
        ["ModUsersPage.razor LoadHistoryAsync"] = "it picks a reason only with the first list of them",
    };

    [Theory]
    [InlineData("_typed = 1;", true)]
    [InlineData("(_all, _typed) = (all, 1);", true)]
    [InlineData("Show();", true)]
    [InlineData("_all = all;", false)]
    [InlineData("if (_typed == 1) return;", false)]
    public void TheScanSeesInputAReloadReplaces(string first, bool found)
    {
        ReloadsReplacingInput(ComponentWith("await DeleteAndLoadAsync();", first)).Any().Should().Be(found);
        ReloadsReplacingInput(ComponentWith(DeletesAndHandsTheLoadOn, first)).Any().Should().Be(found);
        ReloadsReplacingInput(ComponentWith("await LoadAsync();", first).Replace("Things.DeleteAsync(1)", "Task.Yield()"))
            .Should().BeEmpty("a load no write leads to is the page's own");
    }

    // To a PageLoader, which runs it.
    private const string DeletesAndHandsTheLoadOn = "await Things.DeleteAsync(1); await Loader.ReloadAsync(LoadAsync);";

    private static string ComponentWith(string body, string load = "") => $$"""
            @inject IThings Things
            <input @bind="_typed" />
            <button @onclick="Handle">Go</button>
            @code {
                private PageLoader Loader => field ??= new(Logger, "things", () => []);

                private async Task Handle()
                {
                    {{body}}
                }

                private async Task DeleteAndLoadAsync()
                {
                    await Things.DeleteAsync(1);
                    await LoadAsync();
                }

                private async Task AddToAsync(int thing)
                {
                    await Things.AddAsync(thing);
                }

                private async Task ReloadAsync()
                {
                    try { await LoadAsync(); }
                    catch (Exception ex) { Say(ex); }
                }

                private async Task GuardAsync(Func<Task> load)
                {
                    try { await load(); }
                    catch (Exception ex) { Say(ex); }
                }

                private async Task LoadAsync()
                {
                    {{load}}
                    _all = await Things.GetAllAsync();
                }

                private void ClearErrors()
                {
                    _error = null;
                }

                private void Show()
                {
                    _typed = 1;
                }
            }
            """;

    private static IEnumerable<string> HandlersReadingAsRefused(string source) =>
        HandlersCatchingBoth(source, @"(?!Get|Search|Find|Invoke)\w+Async", @"Get\w+");

    private static IEnumerable<string> HandlersOfferingTheCreateAgain(string source) =>
        // A call to the device's store or to a component can fail as well as a service's; DraftAutosave catches its own.
        HandlersCatchingBoth(source, $@"(?:{Creates})\w*Async", $@"(?!Get|Search|Find|Invoke|{Creates})\w+Async", @"|DeviceStore|_(?!autosave\b)\w+");

    /// <summary>The methods of a component that read a service, clear an action's message, themselves or through a
    /// method that only does that, and are run, directly or not, by a method that writes.</summary>
    private static IEnumerable<string> ReloadsClearingARefusal(string source)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex clear = new(@"\b_(?!(?:re)?load|list)\w*(?:[Ee]rror|[Rr]efusal)\w*(?:\.Clear\(\)| = (?:null|\[\]);|, \w+\) = \(null\b)");
        string clearing = string.Join('|', methods.Where(m => clear.IsMatch(m.Body) && !m.Body.Contains("await ")).Select(m => m.Name).Append("(?!)"));
        HashSet<string> run = RunByAWrite(services, methods);
        return methods.Where(m => run.Contains(m.Name) && Regex.IsMatch(m.Body, $@"\b(?:{services})\.Get\w+\(")
                && (clear.IsMatch(m.Body) || Regex.IsMatch(m.Body, $@"\b(?:{clearing})\(\)")))
            .Select(m => m.Name);
    }

    /// <summary>The methods of a component that put a failed reload's message in an action's place and leave out what
    /// stood there.</summary>
    private static IEnumerable<string> ReloadMessagesReplacingAnActions(string source) =>
        UncaughtRefusalTests.Component(source).Methods
            .Where(m => Regex.IsMatch(m.Body, @"\bShowServerError\([^;]*\bReloadMessageFor\(")
                || Regex.Matches(m.Body, @"\b(_\w*(?:[Ee]rror|[Rr]efusal)(?:s|Message)?)(?:, \w+\))? = ([^;]*)\bReloadMessageFor\(").Any(set =>
                    !Regex.IsMatch(set.Groups[1].Value, "(?i)load|list") && !Regex.IsMatch(set.Groups[2].Value, $@"\b{set.Groups[1].Value}\b")))
            .Select(m => m.Name);

    /// <summary>The methods of a component that assign a field it binds to a control, and read a service or are run by
    /// one that does, where a method that writes runs that one, directly or not.</summary>
    private static IEnumerable<string> ReloadsReplacingInput(string source)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        string bound = string.Join('|', Regex.Matches(source, @"@bind(?:-Value)?=""@?(_\w+)").Select(m => m.Groups[1].Value).Append("(?!)"));
        HashSet<string> run = RunByAWrite(services, methods);
        List<(string Name, string Body)> reads = methods.FindAll(m => run.Contains(m.Name) && Regex.IsMatch(m.Body, $@"\b(?:{services})\.Get\w+\("));
        HashSet<string> reloading = [.. reads.Select(m => m.Name), .. RunBy(reads, methods)];
        return methods.Where(m => reloading.Contains(m.Name) && Regex.IsMatch(PastItsName(m), $@"\b(?:{bound})(?:, \w+)*\)? = ")).Select(m => m.Name);
    }

    private static HashSet<string> RunByAWrite(string services, List<(string Name, string Body)> methods) =>
        RunBy(methods.Where(m => Regex.IsMatch(m.Body, $@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\(")), methods);

    private static HashSet<string> RunBy(IEnumerable<(string Name, string Body)> callers, List<(string Name, string Body)> methods)
    {
        List<string> bodies = [.. callers.Select(PastItsName)];
        HashSet<string> run = [];
        while (methods.FirstOrDefault(m => !run.Contains(m.Name) && bodies.Any(b => Regex.IsMatch(b, $@"\b{m.Name}\b"))) is { Name: { } name } next)
        {
            run.Add(name);
            bodies.Add(PastItsName(next));
        }

        return run;
    }

    private static string PastItsName((string Name, string Body) method) => method.Body[(method.Body.IndexOf(method.Name) + method.Name.Length)..];

    /// <summary>The methods of a component whose <c>try</c> makes a service call named <paramref name="first"/> and
    /// then one named <paramref name="then"/>, a service's or one of <paramref name="others"/>, with no nearer
    /// <c>catch</c>.</summary>
    private static IEnumerable<string> HandlersCatchingBoth(string source, string first, string then, string others = "")
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        HashSet<string> catching = UncaughtRefusalTests.Catching(methods);
        Regex accepted = StaleRowRefusalTests.Reaching(methods, $@"\b(?:{services})\.{first}\(");
        HashSet<string> throwing = UncaughtRefusalTests.Throwing(methods, services + others, call => Regex.IsMatch(call, $"^{then}$"), catching);
        Regex next = new($@"\b(?:{services}{others})\.{then}\(|\b(?:{string.Join('|', throwing.Append("(?!)"))})\b");

        // A block handed to a method that catches for it, first or after other arguments, is a try of that method's.
        Regex caught = new($@"\btry\s*\{{|\b(?:{string.Join('|', catching.Append("(?!)"))})\([^;{{}}]*?\basync \(\) =>\s*\{{");

        foreach ((string name, string body) in methods)
            foreach (Match start in caught.Matches(body))
            {
                int open = start.Index + start.Length;
                string attempt = body[open..UncaughtRefusalTests.BlockEnd(body, open - 1)];
                // From the start of its statement, since the write may be an argument of what comes after it.
                if (accepted.Match(attempt) is { Success: true } call
                    && next.Matches(attempt, attempt.LastIndexOf(';', call.Index) + 1).Any(r => !UncaughtRefusalTests.IsCaught(attempt, r.Index, catching)))
                    yield return name;
            }
    }
}
