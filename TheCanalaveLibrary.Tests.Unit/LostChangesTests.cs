using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.JSInterop;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// What was typed in a field as a circuit's connection dropped stayed on the page and was left out of the next save
/// (2026-12-27). <c>lost-changes.js</c> sends such a change again once the connection is back, or, where the change is itself
/// the save, puts the control back to what is stored. Tier: Unit.
/// </summary>
public class LostChangesTests
{
    [Fact]
    public Task TheScriptSendsALostChangeAgain() => SingleClickTests.ScriptTestPasses("lost-changes.test.mjs");

    [Fact]
    public Task APageThatNobodyUsesDoesNotRenewItsSession() => SingleClickTests.ScriptTestPasses("reconnect-modal.test.mjs");

    /// <summary>Without it what was typed is lost as before, and nothing else fails.</summary>
    [Fact]
    public void EveryPageHasIt() => Read("TheCanalaveLibrary.Client/Routes.razor").Should().Contain("<LostChanges />");

    /// <summary>Each script calls these by name and lets a call go that fails, as one to a circuit that is gone does.</summary>
    [Theory]
    [InlineData("lost-changes.js", typeof(LostChanges))]
    [InlineData("draft-autosave.js", typeof(DraftAutosave))]
    public void TheComponentHasWhatTheScriptCalls(string script, Type component) =>
        Regex.Matches(Read($"TheCanalaveLibrary.SharedUI/wwwroot/js/{script}"), @"invokeMethodAsync\('(\w+)'").Select(m => m.Groups[1].Value)
            .Should().NotBeEmpty().And.BeSubsetOf(component.GetMethods()
                .Where(m => m.IsDefined(typeof(JSInvokableAttribute), false)).Select(m => m.Name));

    /// <summary>
    /// One without the mark would store what was picked by itself once the connection is back, over what was stored
    /// meanwhile. It holds for the controls listed: nothing finds a new one that stores at its change. What the mark says is
    /// stored, the component tests of these pages have.
    /// <c>StoryEditorPageTests</c> of the component tests has the cover of a story, which only a stored one's stores.
    /// </summary>
    [Theory]
    [InlineData("Notifications/NotificationSettingsPage.razor", "HandleToggleAsync")]
    [InlineData("Notifications/NotificationSettingsPage.razor", "HandleNewMessageEmailToggleAsync")]
    [InlineData("Profiles/DiscoverySettingsForm.razor", "HandleToggleAsync")]
    [InlineData("Profiles/ProfileSettingsForm.razor", "HandlePictureSelected")]
    [InlineData("Groups/GroupPage.razor", "HandleFolderAssignmentChangedAsync")]
    public void AControlThatStoresAtItsChangeSaysSo(string file, string handler) =>
        Regex.Matches(Read($"TheCanalaveLibrary.SharedUI/{file}"), @"<(?:input|select|InputFile)\b[^<]*").Select(m => m.Value)
            .Where(control => control.Contains(handler))
            .Should().NotBeEmpty().And.OnlyContain(control => control.Contains("data-stores-at-once"));

    private static string Read(string file) => File.ReadAllText(Path.Combine(BareTransactionTests.RepoRoot(), file));
}
