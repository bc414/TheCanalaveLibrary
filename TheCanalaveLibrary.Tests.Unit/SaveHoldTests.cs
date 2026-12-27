using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// An accepted save empties or closes its form or leaves its page, and what was typed in it since the press is gone with
/// it. The plain boxes that a save empties were corrected first, each by comparing what it holds with what was sent
/// (2026-12-24), while the rich text boxes, the forms of several fields and the long-form editors still lost it
/// (2026-12-27): those take no typing from the press on, which <c>SaveHold</c> sees to. The scan reads text: it sees a
/// component that a text of several lines or a form is typed in and that neither stands in a <c>SaveHold</c> nor is listed
/// with its reason. It does not see a box of one line, a list or a picker, nor whether the flag handed to a
/// <c>SaveHold</c> lasts until the answer, nor whether the button that saves has its <c>data-saves</c>, which the
/// RazorComponents tier's <c>SaveHoldTests</c> holds for the forms it lists. Tier: Unit.
/// </summary>
public class SaveHoldTests
{
    private static readonly Dictionary<string, string> NotHeld = new()
    {
        ["BlogPostPropertiesForm.razor"] = "its pages hold it",
        ["ChapterPropertiesForm.razor"] = "its page holds it",
        ["CharacterEntry.razor"] = "a part of the story's form, which its page holds",
        ["DesignGalleryPage.razor"] = "a sample, which saves nothing",
        ["EditorView.razor"] = "the box itself, which its form holds",
        ["FlatTagOverlayEntry.razor"] = "a part of the story's form, which its page holds",
        ["GroupAdminRescuePanel.razor"] = "once an admin is assigned there is nothing left to give notes for",
        ["GroupCreateEditPage.razor"] = "still wrong: the page leaves with what is typed",
        ["ModUsersPage.razor"] = "the auto-approve reason is compared with the one sent",
        ["ProfileSettingsForm.razor"] = "it stays as it is, with what is typed",
        ["RecommendationSection.razor"] = "the revision note is compared with the one sent",
        ["RejectReasonPanel.razor"] = "still wrong: it closes over what is typed",
        ["SavedTagSelectionLoadFlyoutInner.razor"] = "a rename is compared with the one sent",
        ["SeriesCreateEditPage.razor"] = "still wrong for a new series, whose page becomes its editor over what is typed",
        ["SiteAnnouncementPropertiesForm.razor"] = "its page holds it",
        ["StoryPropertiesForm.razor"] = "its page holds it",
    };

    [Fact]
    public void EveryFormTextIsTypedInIsHeldWhileItIsSavedOrListed() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor")
            .Where(f => IsTypedInUnheld(f.Text)).Select(f => f.Name)
            .Should().BeEquivalentTo(NotHeld.Keys, "what is typed while the save is on its way goes with its answer");

    [Theory]
    [InlineData("<textarea @bind=\"_text\"></textarea>", true)]
    [InlineData("<EditForm Model=\"_model\">", true)]
    [InlineData("<EditorView @ref=\"_editor\" />", true)]
    [InlineData("<SaveHold Held=\"@_saving\"><textarea @bind=\"_text\"></textarea></SaveHold>", false)]
    [InlineData("<SaveHold Held=\"@_saving\"><EditorView /></SaveHold><textarea @bind=\"_note\"></textarea>", true)]
    [InlineData("<EditForm Model=\"_model\"><SaveHold Held=\"@_saving\"><InputText /></SaveHold></EditForm>", false)]
    [InlineData("@* <EditorView /> *@", false)]
    public void TheScanSeesAnUnheldForm(string markup, bool found) => IsTypedInUnheld(markup).Should().Be(found);

    private static bool IsTypedInUnheld(string source)
    {
        string markup = Regex.Replace(source, @"(?s)@\*.*?\*@|@code\s*\{.*", "");
        string unheld = Regex.Replace(markup, "(?s)<SaveHold .*?</SaveHold>", "");
        bool holdsSome = unheld != markup; // an EditForm may stand around its SaveHold
        return Regex.IsMatch(unheld, holdsSome ? "<(?:textarea|EditorView)\\b" : "<(?:textarea|EditForm|EditorView)\\b");
    }

    [Fact]
    public Task TheScriptHoldsTheFieldsAtThePress() => SingleClickTests.ScriptTestPasses("save-hold.test.mjs");
}
