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
/// page says. Tier: Unit.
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
    public void TheScanSeesAReloadInTheWritesCatch(string body, bool found)
    {
        string component = $$"""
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

        HandlersReadingAsRefused(component).Any().Should().Be(found);
    }

    /// <summary>The methods of a component whose <c>try</c> writes and then re-reads with no nearer <c>catch</c>.</summary>
    private static IEnumerable<string> HandlersReadingAsRefused(string source)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        HashSet<string> catching = UncaughtRefusalTests.Catching(methods);
        Regex write = StaleRowRefusalTests.Reaching(methods, $@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\(");
        HashSet<string> reading = UncaughtRefusalTests.Throwing(methods, services, call => call.StartsWith("Get"), catching);
        Regex read = new($@"\b(?:{services})\.Get\w+\(|\b(?:{string.Join('|', reading.Append("(?!)"))})\b");

        // A block handed to a method that catches for it, first or after other arguments, is a try of that method's.
        Regex caught = new($@"\btry\s*\{{|\b(?:{string.Join('|', catching.Append("(?!)"))})\([^;{{}}]*?\basync \(\) =>\s*\{{");

        foreach ((string name, string body) in methods)
            foreach (Match start in caught.Matches(body))
            {
                int open = start.Index + start.Length;
                string attempt = body[open..UncaughtRefusalTests.BlockEnd(body, open - 1)];
                if (write.Match(attempt) is { Success: true } first
                    && read.Matches(attempt, first.Index).Any(r => !UncaughtRefusalTests.IsCaught(attempt, r.Index, catching)))
                    yield return name;
            }
    }
}
