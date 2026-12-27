using Bunit;
using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="PollEditorForm"/>'s refusal surface (the WU-ErrorHandling2 follow-up, built by
/// WU-TrackerFixes 2026-10-13): the page's errors render through <see cref="ErrorAlert"/>, with Sign
/// in only when the page says the session expired; and the UTC stamp on its dates. Shared by
/// <c>PollsPage</c> and <c>BlogPostEditorPage</c>. No @inject — no DI setup beyond ErrorAlert's
/// NavigationManager.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class PollEditorFormTests : BunitContext
{
    public PollEditorFormTests() => JSInterop.Mode = JSRuntimeMode.Loose; // SaveHold calls the browser

    private static PollEditDto NewModel() => new()
    {
        Options = [new PollOptionEditDto(null, "Yes"), new PollOptionEditDto(null, "No")],
    };

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Errors_RenderThroughErrorAlert_WithSignInOnlyForAnExpiredSession(bool sessionExpired, int signInLinks)
    {
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p
            .Add(c => c.Model, NewModel())
            .Add(c => c.Errors, ["The poll could not be saved."])
            .Add(c => c.ErrorsIsSessionExpired, sessionExpired));

        cut.Find("[role='alert']").TextContent.Should().Contain("The poll could not be saved.");
        cut.SignInLinks().Should().Be(signInLinks);
    }

    [Fact]
    public void NoErrors_RenderNoAlert()
    {
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p
            .Add(c => c.Model, NewModel())
            .Add(c => c.ErrorsIsSessionExpired, true));

        cut.FindAll("[role='alert']").Should().BeEmpty("ErrorAlert self-hides with no message");
        cut.SignInLinks().Should().Be(0);
    }

    // datetime-local yields Kind=Unspecified, which Npgsql refuses for timestamptz: both hosts
    // rely on the form's stamp, so a page's save sees UTC dates.
    [Fact]
    public void Submit_StampsTheEnteredDatesUtc_BeforeRaisingOnSubmit()
    {
        PollEditDto model = NewModel();
        model.DateOpened = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Unspecified);
        model.DateClosed = new DateTime(2026, 12, 8, 9, 0, 0, DateTimeKind.Unspecified);
        DateTimeKind? openedKind = null, closedKind = null;

        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p
            .Add(c => c.Model, model)
            .Add(c => c.SubmitLabel, "Create Poll")
            .Add(c => c.OnSubmit, () => { openedKind = model.DateOpened?.Kind; closedKind = model.DateClosed?.Kind; }));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Create Poll").Click();

        openedKind.Should().Be(DateTimeKind.Utc);
        closedKind.Should().Be(DateTimeKind.Utc);
        model.DateOpened.Should().Be(new DateTime(2026, 12, 1, 9, 0, 0), "the stamp keeps the entered value");
    }

    [Fact]
    public void RemovingAnOption_NamesItAsRemoved_WhenItIsStored()
    {
        PollEditDto model = new()
        {
            Options = [new(70, "Sinnoh"), new(71, "Johto"), new(72, "Kanto"), new(null, "Hoenn")],
        };
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p.Add(c => c.Model, model));

        cut.FindAll("button[title='Remove option']")[3].Click();
        cut.FindAll("button[title='Remove option']")[1].Click();

        model.Options.Select(o => o.PollOptionId).Should().Equal(70, 72);
        model.RemovedOptionVotes.Keys.Should().Equal(71);
    }

    [Fact]
    public void TwoBlankOptions_AreRowsOfTheirOwn()
    {
        PollEditDto model = PollEditorForm.NewModel();
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p.Add(c => c.Model, model));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "+ Add option").Click();
        cut.FindAll("input[placeholder^='Option']")[1].Change("Johto");
        cut.FindAll("button[title='Remove option']")[0].Click();

        model.Options.Select(o => o.Text).Should().Equal("Johto", "");
    }
}
