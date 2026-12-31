using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The router keeps a page for the next address of its kind, and on a circuit the browser shows the last one's buttons, and
/// takes a press on them, until it has the answer to the link. A handler that went by the page's address, or by what the
/// page held by then, carried the press out on what was opened since: a new series' name was stored on another series, and
/// `Adopt on all` adopted another tag (2026-12-30), after an editor's text and the on/off buttons had been corrected for
/// the same reason. The scan reads text: of each button that a page with a parameter in its address draws, it asks that the
/// press names something the markup named while it drew the button. A <c>ConfirmDialog</c> without a <c>@key</c> stands for
/// the next thing it asks about, so that a yes about one saved tag selection deleted another (2026-12-30): each has a key or is
/// listed. The scan sees neither what the handler then goes by, nor what a key names, nor a panel that one page opens for one
/// row after another, as a report's; the RazorComponents tier's <c>LatePressTests</c> holds those that have been wrong. Tier:
/// Unit.
/// </summary>
public class LatePressTests
{
    private const string ItsOwnChapter = "goes by the chapter its page has loaded: another chapter's page is another one, and this button goes with its own";

    private static readonly Dictionary<string, string> NamingNothing = new()
    {
        ["BlogPostEditorPage.razor StartPollCreate"] = "stores nothing: it opens a form, on a page made anew for another post",
        ["ChapterEditorPage.razor AddAlternateAsync"] = ItsOwnChapter,
        ["ChapterEditorPage.razor AddImportAsVersionAsync"] = ItsOwnChapter,
        ["ChapterEditorPage.razor ApplyImportToEditorAsync"] = "stores nothing: it fills the editor, which a move takes away",
        ["ChapterEditorPage.razor CancelImport"] = "stores nothing: it drops the imported text",
        ["ChapterEditorPage.razor PublishAsync"] = ItsOwnChapter,
        ["ChapterEditorPage.razor SetAsPrimaryAsync"] = ItsOwnChapter,
        ["ChapterEditorPage.razor UnpublishAsync"] = ItsOwnChapter,
        ["GroupFolderManagementPage.razor HandleCreateAsync"] = "no link leads from one group's folders to another's, and a move empties the name, without which nothing is made",
        ["GroupPage.razor ToggleAddStory"] = "stores nothing: it opens and closes the search",
        ["MessagesPage.razor HandleNewConversation"] = "is about no conversation: it opens the form of a new message",
        ["MessagesPage.razor () => SetTabAsync(MessageTab.Archived)"] = "is about no conversation: it turns the list",
        ["MessagesPage.razor () => SetTabAsync(MessageTab.Inbox)"] = "is about no conversation: it turns the list",
        ["ModUsersPage.razor () => { _autoApproveReasonBox.Drop(); CancelAutoApproveChange(); }"] = "closes the form, which a move has closed already",
        ["ModUsersPage.razor ConfirmAutoApproveChangeAsync"] = "a move closes its form, and with none open it does nothing",
        ["SearchPage.razor HandleLoadMoreAsync"] = "stores nothing: it reads more stories",
        ["StoryEditorPage.razor OpenDeleteDialog"] = "stores nothing: it opens a dialog, on a page made anew for another story",
    };

    // Each asks about the one thing that its page or component stands for, and has closed before that is another.
    private static readonly string[] AskingAboutOneThing =
    [
        "BlogPostPage.razor Spoiler warning",
        "CommentItem.razor Spoiler warning",
        "CustomListPage.razor Delete list?",
        "GroupPage.razor Leave as the only admin?",
        "KeptTextNotice.razor Go back to the saved text?",
        "PollEditorForm.razor Discard your changes?",
        "PollEditorForm.razor Remove options with votes?",
        "PollView.razor Close poll?",
        "PollView.razor Delete poll?",
        "RecommendationSection.razor Delete recommendation",
        "SeriesCreateEditPage.razor Delete series",
        "StoryChapterImport.razor Discard your changes?",
        "StoryLifecyclePanel.razor Unpublish this story?",
        "StoryPropertiesForm.razor Remove cover?",
        "VouchButton.razor Remove vouch?",
        "VouchButton.razor Vouch for this user",
    ];

    [Fact]
    public void EveryButtonOfAPageThatStaysNamesWhatItWasDrawnForOrIsListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => PressesNamingNothing(f.Text).Select(press => $"{f.Name} {press}")).Distinct()
            .Should().BeEquivalentTo(NamingNothing.Keys, "a press is for what was open where it was made");

    [Theory]
    [InlineData("<button @onclick=\"SaveAsync\">Save</button>", true)]
    [InlineData("<button @onclick=\"() => _open = true\">Open</button>", true)]
    [InlineData("<button @onclick=\"() => SaveAsync(Thing.Id)\">Save</button>", true)]
    [InlineData("<button @onclick=\"() => SaveAsync(ThingKind.Large)\">Save</button>", true)]
    [InlineData("<button @onclick=\"() => SaveAsync(thingId)\">Save</button>", false)]
    [InlineData("<button @onclick=\"() => _open = thingId == ThingId\">Open</button>", false)]
    [InlineData("<Child OnSave=\"SaveAsync\" />", false)]
    public void TheScanSeesAPressThatNamesNothing(string markup, bool found)
    {
        PressesNamingNothing($"@page \"/things/{{ThingId:int}}\"\n{markup}").Any().Should().Be(found);
        PressesNamingNothing($"@page \"/things\"\n{markup}").Should().BeEmpty("another address opens another page");
    }

    [Fact]
    public void EveryQuestionHasAKeyOrIsListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .SelectMany(f => UnkeyedQuestions(f.Text).Select(title => $"{f.Name} {title}"))
            .Should().BeEquivalentTo(AskingAboutOneThing, "a yes is for the thing it was asked about");

    [Theory]
    [InlineData("<ConfirmDialog IsOpen=\"@(_deleting is not null)\"\n    Title=\"Delete?\" />", true)]
    [InlineData("<ConfirmDialog IsOpenChanged=\"v => _open = v\" Message=\"@($\"Delete \\\"{_deleting}\\\"?\")\" Title=\"Delete?\">", true)]
    [InlineData("<ConfirmDialog @key=\"_deleting\" IsOpen=\"@(_deleting is not null)\" Title=\"Delete?\" />", false)]
    public void TheScanSeesAQuestionWithoutAKey(string markup, bool found) =>
        UnkeyedQuestions(markup).Should().Equal(found ? ["Delete?"] : []);

    private static IEnumerable<string> UnkeyedQuestions(string source) =>
        Regex.Matches(source, @"(?s)<ConfirmDialog\b(?:[^>""]|""[^""]*"")*>").Select(d => d.Value).Where(d => !d.Contains("@key="))
            .Select(d => Regex.Match(d, @"\bTitle=""([^""]*)""").Groups[1].Value);

    private static IEnumerable<string> PressesNamingNothing(string source) =>
        !Regex.IsMatch(source, @"(?m)^@page ""[^""]*\{") ? []
            : Regex.Matches(source, @"(?s)<button\b(?:[^>""]|""[^""]*"")*?@onclick=""([^""]*)""").Select(b => b.Groups[1].Value)
                // A field or a parameter is read when the press comes; a name of the markup's own is what the button was drawn with.
                .Where(press => !Regex.IsMatch(press, @"(?<![\w.])(?!(?:true|false|null|if|is|not|async|await)\b)[a-z]\w*(?![\w(])"));

    /// <summary>The names, as a pattern's alternatives, under which a page's markup copies the id in its own address, as
    /// <c>int groupId = Group.GroupId;</c> does. A press that hands on that alone says which page it was made on, and nothing
    /// of what the page held: the other scans take it for one that hands on nothing.</summary>
    internal static string OwnIds(string source)
    {
        string ids = string.Join('|', Regex.Matches(source, @"(?m)^@page .*").SelectMany(page => Regex.Matches(page.Value, @"\{(\w+):int\??\}")).Select(id => id.Groups[1].Value).Append("(?!)"));
        return string.Join('|', Regex.Matches(source, $@"\bint (\w+) = (?:\w+\.)?(?:{ids});").Select(copy => copy.Groups[1].Value).Append("(?!)"));
    }
}
