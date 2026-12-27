using Bunit;
using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Regression test for a bug found live during WU-AccountEnforcement's browser verification
/// (2026-07-30). The <c>datetime-local</c> input backing the suspension date produces a
/// <see cref="DateTime"/> with <c>Kind=Unspecified</c>; passed straight through to
/// <c>ApplyAccountActionAsync</c>, Npgsql rejected it (<c>ArgumentException: Cannot write DateTime
/// with Kind=Unspecified to PostgreSQL type 'timestamp with time zone'</c>) — that path had only
/// ever been exercised via direct psql/fixture dates before, never through the real form.
///
/// <para>Retargeted from <c>ModUsersPageTests</c> onto <c>AccountActionPanel</c> at
/// WU-UserModeration (2026-08-01), when <c>/mod/reports</c> gained Suspend and the panel was
/// extracted so both hosts share one implementation of this fix. Testing the panel rather than
/// either host is the point: a second inline copy is what this test now structurally prevents.</para>
///
/// Tier: RazorComponents (bUnit).
/// </summary>
public class AccountActionPanelTests : BunitContext
{
    public AccountActionPanelTests() => JSInterop.Mode = JSRuntimeMode.Loose; // SaveHold calls the browser

    [Fact]
    public async Task Suspend_SubmitsUtcKindDateTime()
    {
        AccountActionPanel.Submission? submitted = null;

        IRenderedComponent<AccountActionPanel> cut = Render<AccountActionPanel>(p => p
            .Add(c => c.TargetLabel, "SomeUser")
            .Add(c => c.Action, ModeratorActionType.SuspendUser)
            .Add(c => c.OnConfirm, s => submitted = s));

        cut.Find("input[type=datetime-local]").Change("2026-08-20T00:00:00");
        cut.Find("textarea").Change("Regression test for the Kind=Unspecified bug.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        submitted.Should().NotBeNull();
        submitted!.SuspendedUntilUtc.Should().NotBeNull();
        submitted.SuspendedUntilUtc!.Value.Kind.Should().Be(DateTimeKind.Utc,
            "an Unspecified-kind DateTime crashes Npgsql's write to a timestamptz column — " +
            "the panel must tag it before handing it to the host");
        submitted.SuspendedUntilUtc.Value.Should().Be(new DateTime(2026, 8, 20, 0, 0, 0, DateTimeKind.Utc),
            "the label reads '(UTC)' — the moderator's entered clock value must pass through unshifted, only re-tagged");
    }

    [Fact]
    public async Task Warn_RendersNoSuspensionDate_AndSubmitsNullUntil()
    {
        AccountActionPanel.Submission? submitted = null;

        IRenderedComponent<AccountActionPanel> cut = Render<AccountActionPanel>(p => p
            .Add(c => c.TargetLabel, "SomeUser")
            .Add(c => c.Action, ModeratorActionType.WarnUser)
            .Add(c => c.OnConfirm, s => submitted = s));

        cut.FindAll("input[type=datetime-local]").Should().BeEmpty(
            "only Suspend is time-bounded; Warn and Ban have no end date");

        cut.Find("textarea").Change("Please keep it civil.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        submitted.Should().NotBeNull();
        submitted!.SuspendedUntilUtc.Should().BeNull();
        submitted.Reason.Should().Be("Please keep it civil.");
    }

    [Fact]
    public async Task Confirm_WithoutReason_DoesNotSubmit_AndShowsError()
    {
        bool submitted = false;

        IRenderedComponent<AccountActionPanel> cut = Render<AccountActionPanel>(p => p
            .Add(c => c.TargetLabel, "SomeUser")
            .Add(c => c.Action, ModeratorActionType.BanUser)
            .Add(c => c.OnConfirm, _ => submitted = true));

        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        submitted.Should().BeFalse("an account action always carries a reason — it becomes the audit record's ActionTaken");
        cut.Markup.Should().Contain("A reason is required.");
    }

    [Fact]
    public async Task Suspend_WithoutEndDate_DoesNotSubmit_AndShowsError()
    {
        bool submitted = false;

        IRenderedComponent<AccountActionPanel> cut = Render<AccountActionPanel>(p => p
            .Add(c => c.TargetLabel, "SomeUser")
            .Add(c => c.Action, ModeratorActionType.SuspendUser)
            .Add(c => c.OnConfirm, _ => submitted = true));

        cut.Find("textarea").Change("Reason given, date omitted.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        submitted.Should().BeFalse("a suspension with no end date would be an unbounded ban by accident");
        cut.Markup.Should().Contain("Suspension end date is required.");
    }

    [Fact]
    public async Task Reinstate_ShowsItsVerb_NoDateField_AndANonDestructiveConfirm()
    {
        // WU-ModerationIntegrity (service §2.1.3): Reinstate reuses the panel — reason only, no end
        // date, and it restores an account, so its Confirm must not wear the sanctions' danger recipe.
        AccountActionPanel.Submission? submitted = null;

        IRenderedComponent<AccountActionPanel> cut = Render<AccountActionPanel>(p => p
            .Add(c => c.TargetLabel, "SomeUser")
            .Add(c => c.Action, ModeratorActionType.ReinstateUser)
            .Add(c => c.OnConfirm, s => submitted = s));

        cut.Find("h2").TextContent.Should().Contain("Reinstate on SomeUser",
            "the verb must name the action, not fall through to the enum name");
        cut.FindAll("input[type=datetime-local]").Should().BeEmpty("only Suspend is time-bounded");
        cut.FindButton("Confirm").ClassList.Should().NotContain("bg-danger");

        cut.Find("textarea").Change("Appeal upheld.");
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        submitted.Should().NotBeNull();
        submitted!.Reason.Should().Be("Appeal upheld.");
        submitted.SuspendedUntilUtc.Should().BeNull();
    }

    [Fact]
    public async Task ANewAction_StartsWithNoReason_NoDate_AndNoError_WhileTheSameActionKeepsThem()
    {
        // ModUsersPage keeps one panel instance while the moderator moves between its action buttons.
        AccountActionPanel.Submission? submitted = null;
        IRenderedComponent<AccountActionPanel> cut = Render<AccountActionPanel>(p => p
            .Add(c => c.TargetLabel, "SomeUser")
            .Add(c => c.Action, ModeratorActionType.SuspendUser)
            .Add(c => c.OnConfirm, s => submitted = s));
        cut.Find("input[type=datetime-local]").Change("2026-08-20T00:00:00");
        cut.Find("textarea").Change("Typed for the suspension.");

        cut.Render(p => p.Add(c => c.Action, ModeratorActionType.ReinstateUser));
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        submitted.Should().BeNull("the suspension's reason must not reach the reinstatement's audit row");
        cut.Markup.Should().Contain("A reason is required.");

        cut.Render(p => p.Add(c => c.Action, ModeratorActionType.SuspendUser));
        cut.Markup.Should().NotContain("A reason is required.", "the new action starts with no error of the last one");
        cut.Find("textarea").Change("A new reason.");
        cut.Render(p => p.Add(c => c.ErrorMessage, null)); // a host render on the same action keeps what was typed
        await cut.FindButton("Confirm").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        submitted.Should().BeNull("the earlier suspension's date is gone too");
        cut.Markup.Should().Contain("Suspension end date is required."); // the reason check runs first, so the typed reason survived
    }

    [Fact]
    public async Task ALocalValidationMessage_NeverShowsTheParentsSignIn()
    {
        // The parent's ErrorIsSessionExpired describes the parent's message; while the panel shows its
        // own "A reason is required." the Sign in link must not ride along (WU-TrackerFixes).
        IRenderedComponent<AccountActionPanel> cut = Render<AccountActionPanel>(p => p
            .Add(c => c.TargetLabel, "SomeUser")
            .Add(c => c.Action, ModeratorActionType.WarnUser)
            .Add(c => c.ErrorMessage, "Your session has expired — sign in again to continue.")
            .Add(c => c.ErrorIsSessionExpired, true)
            .Add(c => c.OnConfirm, _ => { }));
        cut.SignInLinks().Should().Be(1,
            "the parent's own expired-session message offers Sign in");

        await cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Confirm"))
            .ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.Markup.Should().Contain("A reason is required.");
        cut.SignInLinks().Should().Be(0);
    }
}
