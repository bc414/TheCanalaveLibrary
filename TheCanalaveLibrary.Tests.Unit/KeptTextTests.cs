using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// What is typed in a text editor or in a plain box of several lines is kept somewhere until it is sent: by its page's draft, or by
/// the browser tab under a name (<c>EditorView.KeepAs</c>, <c>KeptBox</c>). A reply in Messages was gone once another conversation was
/// opened (2026-12-27), and a comment, a recommendation, a new message, a vouch's note, an edit of About me and every description,
/// note and reason typed in a plain box went on being so (2026-12-30). The scan reads text: it sees an editor, or a component that
/// wraps one for its host, that is given no name, and a plain box that stands in no <c>KeptBox</c>. It does not see a host that does not
/// tell the browser of a send or a Cancel, nor what a name holds; the RazorComponents tier's <c>KeptTextTests</c> holds those
/// there are. Tier: Unit.
/// </summary>
public class KeptTextTests
{
    private static readonly Dictionary<string, string> KeptOtherwise = new()
    {
        ["BlogPostPropertiesForm.razor"] = "its page's draft",
        ["ChapterPropertiesForm.razor"] = "its page's draft",
        ["SiteAnnouncementPropertiesForm.razor"] = "its page's draft",
        ["StoryPropertiesForm.razor"] = "its page's draft",
        ["DesignGalleryPage.razor"] = "nowhere: a page of the developers', whose text is sent nowhere",
    };

    [Fact]
    public void EveryEditorKeepsItsText_OrIsListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .Where(f => Nameless(f.Text).Any()).Select(f => f.Name)
            .Should().BeEquivalentTo(KeptOtherwise.Keys, "a link or a step back takes the box away with what is typed in it");

    private static readonly Dictionary<string, string> PlainKeptOtherwise = new()
    {
        ["CharacterEntry.razor"] = "the draft of the story's page",
        ["FlatTagOverlayEntry.razor"] = "the draft of the story's page",
        ["StoryPropertiesForm.razor"] = "its page's draft",
    };

    [Fact]
    public void EveryPlainBoxOfSeveralLinesIsKept_OrIsListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .Where(f => HasUnkeptBox(f.Text)).Select(f => f.Name)
            .Should().BeEquivalentTo(PlainKeptOtherwise.Keys, "a link or a step back takes the box away with what is typed in it");

    [Theory]
    [InlineData("<textarea @bind=\"_text\"></textarea>", true)]
    [InlineData("<InputTextArea @bind-Value=\"_text\" />", true)]
    [InlineData("<KeptBox Name=\"@Name\"><label><textarea @bind=\"_text\"></textarea></label></KeptBox>", false)]
    [InlineData("<KeptBox Name=\"@Name\"><textarea></textarea></KeptBox><textarea></textarea>", true)]
    [InlineData("@* a <textarea> *@", false)]
    public void TheScanSeesAnUnkeptBox(string markup, bool found) => HasUnkeptBox(markup).Should().Be(found);

    private static bool HasUnkeptBox(string source) =>
        Regex.IsMatch(Regex.Replace(source, @"(?s)@\*.*?\*@|<KeptBox\s.*?</KeptBox>|@code\s*\{.*", ""), "<(?:textarea|InputTextArea)\\b");

    [Theory]
    [InlineData("<EditorView @ref=\"_editor\" Placeholder=\"@($\"At least {Min} letters\")\" />", true)]
    [InlineData("<CommentEditor OnSave=\"html => SaveAsync(html)\" />", true)]
    [InlineData("<CommentEditor OnSave=\"html => SaveAsync(html)\"\n    KeepAs=\"@Name\" />", false)]
    [InlineData("@inject ILogger<EditorView> Logger", false)]
    public void TheScanSeesAnEditorWithoutAName(string markup, bool found) => Nameless(markup).Any().Should().Be(found);

    private static IEnumerable<string> Nameless(string source) =>
        Regex.Matches(source, @"<(?:EditorView|CommentEditor|RecommendationEditor|MessageComposer)\s(?:[^>""]|""[^""]*"")*>")
            .Select(tag => tag.Value).Where(tag => !Regex.IsMatch(tag, @"\sKeepAs="""));
}
