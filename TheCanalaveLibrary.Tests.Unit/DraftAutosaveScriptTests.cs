using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// What was last typed in a long form went with its page at a Log out, a reload or a step back past the document, which Blazor
/// does not hear of (2026-12-27). <c>draft-autosave.js</c> has it backed up soon after it is typed, and has the browser ask
/// where it is not. Tier: Unit.
/// </summary>
public class DraftAutosaveScriptTests
{
    [Fact]
    public Task TheScriptKeepsTheFormOrHasTheBrowserAsk() => SingleClickTests.ScriptTestPasses("draft-autosave.test.mjs");

    /// <summary>The script takes the <c>SaveHold</c> around the component for its form: outside one it hears of no change.</summary>
    [Fact]
    public void EveryDraftAutosaveStandsInTheSaveHoldOfItsForm()
    {
        (string Name, string Text)[] hosts = [.. UncaughtRefusalTests.Sources("TheCanalaveLibrary.SharedUI", "*.razor").Where(f => f.Text.Contains("<DraftAutosave "))];
        hosts.Should().NotBeEmpty();
        hosts.Where(f => Regex.Replace(f.Text, "(?s)<SaveHold .*?</SaveHold>", "").Contains("<DraftAutosave ")).Select(f => f.Name).Should().BeEmpty();
    }
}
