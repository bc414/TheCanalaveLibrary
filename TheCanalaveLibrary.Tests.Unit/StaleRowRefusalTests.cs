using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A SharedUI handler that re-reads what it shows after an accepted write re-reads it after a refusal too: the
/// refusal may mean the row is gone or already handled, and a list left as it was offers the refused action again.
/// A stale lineage row's Reject would have revoked the approval another tab had just made (2026-09-30), and the
/// same mistake was then fixed one page at a time while the others kept it. The scan reads text: it sees a handler
/// whose <c>try</c> writes and then re-reads, itself or through a method of the component, and asks that a
/// <c>catch</c> of that <c>try</c> re-reads as well. It does not see which refusals that catch takes, nor a write
/// handed to another method as a lambda or followed by no re-read, nor one whose name says it creates something, though
/// what it creates may belong to a listed row. Tier: Unit.
/// </summary>
public class StaleRowRefusalTests
{
    // Handlers whose write never refuses because a listed row is gone or already handled, each with why.
    private static readonly Dictionary<string, string> NoRowToGoStale = new()
    {
        ["ChapterEditorPage.razor SetAsPrimaryAsync"] = "acts on the version the page edits, not on a listed one",
        ["ChapterEditorPage.razor SetPublishedAsync"] = "acts on the chapter the page edits, not on a listed one",
        ["ChapterEditorPage.razor HandleValidSubmit"] = "saves the version the page edits, not a listed one",
        ["ChapterEditorPage.razor AddAlternateAsync"] = "adds to the chapter the page edits, not to a listed one",
        ["ChapterEditorPage.razor AddImportAsVersionAsync"] = "adds to the chapter the page edits, not to a listed one",
        ["CustomListPage.razor AddPickedStoryAsync"] = "only the picked story or the page's own list can be gone",
        ["CustomListPage.razor RemoveStoryAsync"] = "a story already removed is accepted; only the page's own list can be gone",
        ["TagAdoptionsPage.razor UndismissAsync"] = "only a deleted tag is refused, and a listed one, which a fanon link names, cannot be",
        ["GroupPage.razor HandleLeaveAsync"] = "a group already left is accepted",
        ["MyAcknowledgmentsPage.razor HandleRequestAsync"] = "asks for a new credit from the form's picks",
        ["MyStoryLineagesPage.razor HandleRequestAsync"] = "asks for a new link from the form's picks",
        ["MessagesPage.razor LoadThreadAsync"] = "a first load, whose refusal is the thread's own",
        ["MessagesPage.razor HandleToggleArchiveAsync"] = "a member's place in a conversation goes only with their account",
        ["ModReportsPage.razor ClaimAsync"] = "a report already claimed or resolved is accepted",
        ["ModUsersPage.razor ConfirmAutoApproveChangeAsync"] = "a standing another moderator already set is accepted",
        ["NotificationsPage.razor MarkAllReadAsync"] = "the write refuses nothing",
        ["ProfilePage.razor HandleRemoveVouchAsync"] = "a vouch already removed is accepted",
        ["MyStoryLineagesPage.razor HandleRemoveAsync"] = "a link already removed is accepted",
    };

    [Fact]
    public void EveryHandlerThatReReadsAfterAWriteReReadsAfterItsRefusal() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => StaleHandlers(f.Text).Select(handler => $"{f.Name} {handler}"))
            .Should().BeEquivalentTo(NoRowToGoStale.Keys, "a refused row stops offering what was refused");

    [Theory]
    [InlineData("try { await Things.DeleteAsync(1); await LoadAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.DeleteAsync(1); _all = await Things.GetAllAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.AddAsync(1); await LoadAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await DeleteAndLoadAsync(); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.DeleteAsync(1); await Loader.ReloadAsync(LoadAsync); } catch (Exception ex) { Show(ex); }", true)]
    [InlineData("try { await Things.DeleteAsync(1); await LoadAsync(); } catch (Exception ex) { Show(ex); } finally { await LoadAsync(); }", true)]
    [InlineData("try { await Things.DeleteAsync(1); await LoadAsync(); } catch (KeyNotFoundException) { await LoadAsync(); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await Things.DeleteAsync(1); await LoadAsync(); } catch (Exception ex) { Show(ex); _all = await Things.GetAllAsync(); }", false)]
    [InlineData("try { await Things.DeleteAsync(1); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await Things.CreateAsync(1); await LoadAsync(); } catch (Exception ex) { Show(ex); }", false)]
    [InlineData("try { await LoadAsync(); } catch (Exception ex) { Show(ex); }", false)]
    public void TheScanSeesAListLeftStale(string body, bool found)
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

                private async Task LoadAsync()
                {
                    _all = await Things.GetAllAsync();
                }
            }
            """;

        StaleHandlers(component).Any().Should().Be(found);
    }

    /// <summary>The methods of a component whose <c>try</c> writes and then re-reads while no <c>catch</c> of it re-reads.</summary>
    private static IEnumerable<string> StaleHandlers(string source)
    {
        (_, string services, List<(string Name, string Body)> methods) = UncaughtRefusalTests.Component(source);
        Regex read = Reaching(methods, $@"\b(?:{services})\.Get\w+\(");
        // A write that creates something seldom acts on a listed row.
        Regex write = Reaching(methods,
            $@"\b(?:{services})\.(?!Get|Search|Find|Invoke|Create|Grant|Join|Post|Send)\w+Async\(");

        foreach ((string name, string body) in methods)
            foreach (Match start in Regex.Matches(body, @"\btry\s*\{"))
            {
                int tryEnd = UncaughtRefusalTests.BlockEnd(body, start.Index + start.Length - 1), end = tryEnd;
                Regex clause = new(@"\G\s*catch\b[^{]*\{");
                for (Match m = clause.Match(body, end); m.Success; m = clause.Match(body, end))
                    end = UncaughtRefusalTests.BlockEnd(body, m.Index + m.Length - 1);

                string attempt = body[start.Index..tryEnd];
                if (write.Match(attempt) is { Success: true } first && read.IsMatch(attempt, first.Index)
                    && !read.IsMatch(body[tryEnd..end]))
                    yield return name;
            }
    }

    /// <summary>Matches <paramref name="call"/> and a call of any method that makes it, through another or itself.</summary>
    internal static Regex Reaching(List<(string Name, string Body)> methods, string call)
    {
        List<string> names = [];
        Regex reaching = new(call);
        while (methods.Where(m => !names.Contains(m.Name) && reaching.IsMatch(m.Body)).Select(m => m.Name).ToList() is { Count: > 0 } more)
        {
            names.AddRange(more);
            reaching = new Regex($@"{call}|\b(?:{string.Join('|', names)})\b");
        }
        return reaching;
    }
}
