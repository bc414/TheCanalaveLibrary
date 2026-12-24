using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI handler that shows its write's refusal clears the message there before the write: left from an earlier
/// click, it stays beside an action the server accepted and reads as that one's refusal. That was fixed on the report
/// queue, the submissions page and the lists page (2026-12-19 to 2026-12-22) while Like on comments and
/// recommendations kept it. The scan reads text: it sees a method that writes and then shows a message, itself or
/// through a method of the component, and asks for a clear above the write. It sees neither which message is cleared,
/// nor a write handed over as a lambda or made in a method that shows nothing, nor a message a panel's reload shows
/// when its host calls it after an accepted write. Tier: Unit.
/// </summary>
public class EarlierRefusalTests
{
    [Fact]
    public void EveryHandlerClearsTheEarlierRefusalBeforeItsWrite() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => HandlersKeepingAnEarlierRefusal(f.Text).Select(handler => $"{f.Name} {handler}"))
            .Should().Equal(["CustomListPage.razor DeleteConfirmedAsync", "TagDirectoryPage.razor ConfirmDeleteAsync"],
                "an accepted action leaves no refusal on the page: the first leaves the page itself, the other's refusal is in a notice its reader closes");

    [Theory]
    [InlineData("try { await Things.LikeAsync(1); } catch (Exception ex) { _error = Logger.UserMessageFor(ex, \"\"); }", true)]
    [InlineData("try { await Things.LikeAsync(1); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.LikeAsync(1); _error = null; } catch (Exception ex) { Show(ex); ClearErrors(); }", true)]
    [InlineData("_error = null; try { await Things.LikeAsync(1); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("(_error, _errorIsSessionExpired) = (null, false); try { await Things.LikeAsync(1); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("ClearErrors(); try { await Things.LikeAsync(1); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("_errors.Clear(); try { await Things.LikeAsync(1); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("_errors.Remove(Tab.Stories); try { await Things.LikeAsync(1); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("_errors.Add(\"\"); try { await Things.LikeAsync(1); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.LikeAsync(1); } catch (Exception ex) { _viewModel.ShowServerError(ex); }", true)]
    [InlineData("_viewModel.ClearServerErrors(); try { await Things.LikeAsync(1); } catch (Exception ex) { _viewModel.ShowServerError(ex); }", false)]
    [InlineData("try { await Things.LikeAsync(1); } catch (Exception ex) { Log(ex); }", false)]
    [InlineData("try { await Things.GetAllAsync(); } catch (Exception ex) { Show(ex); }", false)]
    public void TheScanSeesAnEarlierRefusalKept(string body, bool found) =>
        HandlersKeepingAnEarlierRefusal($$"""
            @inject IThings Things
            <button @onclick="Handle">Go</button>
            @code {
                private readonly List<string> _errors = [];

                private async Task Handle()
                {
                    {{body}}
                }

                private void Show(Exception ex)
                {
                    _error = Logger.UserMessageFor(ex, "");
                }

                private void ClearErrors()
                {
                    _error = null;
                }
            }
            """).Any().Should().Be(found);

    /// <summary>The methods of a component that write and then show a message with no clear of one above the write.</summary>
    private static IEnumerable<string> HandlersKeepingAnEarlierRefusal(string source)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex write = new($@"\b(?:{services})\.(?!Get|Search|Find|Invoke)\w+Async\(");
        // An editor's form model shows and clears its own message (EditorFormViewModel).
        Regex show = StaleRowRefusalTests.Reaching(methods, @"\b(?:UserMessageFor|GetUserMessages?|ShowServerError)\(");
        // Without the fields: one that starts empty would make any mention of it a clear.
        Regex clear = StaleRowRefusalTests.Reaching([.. methods.Where(m => m.Body.Contains($"{m.Name}("))],
            @"\b\w*(?:rror|essage)s?(?:\s*=\s*(?:null|\[\])|, \w+\)\s*=\s*\(null\b|\.(?:Clear|Remove)\()|\bClearServerErrors\(");

        foreach ((string name, string body) in methods)
            if (write.Match(body) is { Success: true } call && show.IsMatch(body, call.Index)
                // A method that clears only further down is a match by its own name, in its declaration.
                && clear.Matches(body[..call.Index]).All(c => c.Value == name))
                yield return name;
    }
}
