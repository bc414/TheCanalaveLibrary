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

    private static string ComponentWith(string body) => $$"""
            @inject IThings Things
            <button @onclick="Handle">Go</button>
            @code {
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
                    _all = await Things.GetAllAsync();
                }
            }
            """;

    private static IEnumerable<string> HandlersReadingAsRefused(string source) =>
        HandlersCatchingBoth(source, @"(?!Get|Search|Find|Invoke)\w+Async", @"Get\w+");

    private static IEnumerable<string> HandlersOfferingTheCreateAgain(string source) =>
        // A call to the device's store or to a component can fail as well as a service's; DraftAutosave catches its own.
        HandlersCatchingBoth(source, $@"(?:{Creates})\w*Async", $@"(?!Get|Search|Find|Invoke|{Creates})\w+Async", @"|DeviceStore|_(?!autosave\b)\w+");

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
