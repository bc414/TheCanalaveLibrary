using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;
using static TheCanalaveLibrary.Tests.RazorComponents.LateAnswerTests;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="PollEditorForm"/>'s refusal surface (the WU-ErrorHandling2 follow-up, built by
/// WU-TrackerFixes 2026-10-13): the page's errors render through <see cref="ErrorAlert"/>, with Sign
/// in only when the page says the session expired; the UTC stamp on its dates; and when it asks before another poll's form
/// takes its place. Shared by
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

    // Edit on another poll took the place of the form that was open, with the question, the options and the dates typed there.
    [Theory]
    [InlineData(typeof(PollsPage))]
    [InlineData(typeof(BlogPostEditorPage))]
    public async Task EditOnAnotherPoll_AsksBeforeItTakesThePlaceOfAFormThatHoldsAChange(Type page)
    {
        Action<IRenderedComponent<DynamicComponent>>[] changes =
        [
            cut => cut.Find(Question).Change("Typed"),
            cut => cut.Find("input[placeholder='Option 2']").Change("Typed"),
            cut => cut.FindAll("input[type='datetime-local']")[1].Change("2027-02-01T09:00:00"),
            cut => cut.FindComponent<PollEditorForm>().FindAll("select")[0].Change("multiple"),
            cut => cut.FindComponent<PollEditorForm>().FindAll("select")[2].Change(nameof(PollAnonymityMode.VoterChoice)),
            cut =>
            {
                Press("+ Add option")(cut);
                cut.Find("input[placeholder='Option 3']").Change("Typed");
                cut.FindAll("button[title='Remove option']")[0].Click();
            },
        ];
        foreach (Action<IRenderedComponent<DynamicComponent>> change in changes)
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page);
            (string first, string second) = (cut.FindComponents<PollView>()[0].Instance.Poll.PollName, cut.FindComponents<PollView>()[1].Instance.Poll.PollName);
            PressNth("Edit", 0)(cut);
            change(cut);
            string typed = Fields(cut);

            PressNth("Edit", 1)(cut);
            cut.Find("[role=dialog] p").TextContent.Should().Be($"Your unsaved changes to \"{first}\" will be lost, except for its description.");
            Press("Keep editing")(cut);
            cut.FindAll("[role=dialog]").Should().BeEmpty();
            Fields(cut).Should().Be(typed);

            PressNth("Edit", 1)(cut);
            Press("Discard")(cut);
            cut.FindAll("[role=dialog]").Should().BeEmpty();
            cut.Find(Question).GetAttribute("value").Should().Be(second);
        }
    }

    [Theory]
    [InlineData(typeof(PollsPage), "New Site Poll")]
    [InlineData(typeof(BlogPostEditorPage), "Add Poll")]
    public async Task ANewPollsForm_IsAskedAboutToo(Type page, string open)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page);
        Press(open)(cut);
        cut.Find(Question).Change("Typed");

        PressNth("Edit", 0)(cut);

        cut.Find("[role=dialog] p").TextContent.Should().Be("Your unsaved changes to the new poll will be lost, except for its description.");
        cut.Find(Question).GetAttribute("value").Should().Be("Typed");
    }

    [Theory]
    [InlineData(typeof(PollsPage))]
    [InlineData(typeof(BlogPostEditorPage))]
    public async Task AFormWithNothingToLose_MakesWayAtOnce(Type page)
    {
        Action<IRenderedComponent<DynamicComponent>>[] untouched =
        [
            _ => { },
            cut => cut.Find("textarea[maxlength='2048']").Change("Its box keeps it"),
            cut => { string? was = cut.Find(Question).GetAttribute("value"); cut.Find(Question).Change("Typed"); cut.Find(Question).Change(was); },
            Press("+ Add option"),
        ];
        foreach (Action<IRenderedComponent<DynamicComponent>> leave in untouched)
        {
            await using AnswerDesk desk = new();
            IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page);
            PressNth("Edit", 0)(cut);
            leave(cut);

            PressNth("Edit", 1)(cut);

            cut.FindAll("[role=dialog]").Should().BeEmpty();
            cut.Find(Question).GetAttribute("value").Should().Be(cut.FindComponents<PollView>()[1].Instance.Poll.PollName);
        }
    }

    [Fact]
    public async Task WhatThePageItselfTakesOutOfTheForm_IsNoChangeToAskAbout()
    {
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p.Add(c => c.Model, PollEditorForm.ModelFor(Region)));

        cut.Instance.DropRefused(Region with { ConfigLocked = true, AllowMultiple = true, Options = Region.Options[..2] });

        (await MakesWayAsync(cut)).Should().BeTrue();
        cut.Find(Question).Change("Typed");
        cut.Instance.DropRefused(Region with { Options = Region.Options[..1] });
        (await MakesWayAsync(cut)).Should().BeFalse("what was typed is still there");
    }

    // Its box keeps a description for the next time the form is opened, which a poll that is gone never is.
    [Fact]
    public async Task TheDescriptionOfAPollThatIsGone_IsAskedAbout()
    {
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p.Add(c => c.Model, NewModel()).Add(c => c.Gone, "This poll has been deleted."));
        (await MakesWayAsync(cut)).Should().BeTrue();
        cut.Find("textarea").Change("Typed");

        (await MakesWayAsync(cut)).Should().BeFalse();

        cut.Find("[role=dialog] p").TextContent.Should().EndWith("will be lost.");
    }

    // Its Save was pressed before the browser showed the question.
    [Fact]
    public async Task AFormBeingSaved_NeitherAsksNorMakesWay()
    {
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p.Add(c => c.Model, NewModel()));
        cut.Find(Question).Change("Typed");
        (await MakesWayAsync(cut)).Should().BeFalse();
        cut.FindAll("[role=dialog]").Should().ContainSingle();

        cut.FindButton("Save").Click();
        cut.Render(p => p.Add(c => c.IsBusy, true));

        cut.FindAll("[role=dialog]").Should().BeEmpty();
        (await MakesWayAsync(cut)).Should().BeFalse("a refusal is said in it");
        cut.FindAll("[role=dialog]").Should().BeEmpty();
    }

    [Fact]
    public async Task ASavePressedWhileTheQuestionIsOpen_AsksOnlyAboutTheVotes()
    {
        PollDto voted = Region with { Options = [.. Region.Options.Select(o => o with { VoteCount = 1 })] };
        IRenderedComponent<PollEditorForm> cut = Render<PollEditorForm>(p => p.Add(c => c.Model, PollEditorForm.ModelFor(voted)).Add(c => c.Stored, voted));
        cut.FindAll("button[title='Remove option']")[2].Click();
        await MakesWayAsync(cut);

        cut.FindButton("Save").Click();

        cut.FindAll("[role=dialog]").Should().ContainSingle().Which.GetAttribute("aria-label").Should().Be("Remove options with votes?");
    }

    [Theory]
    [InlineData(typeof(PollsPage))]
    [InlineData(typeof(BlogPostEditorPage))]
    public async Task APollVotedOnWhileTheQuestionIsOpen_IsOpenedAsThePageShowsItByThen(Type page)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = await OpenAsync(desk, page);
        PressNth("Edit", 0)(cut);
        cut.Find(Question).Change("Typed");
        RaiseNth<PollView>(1, v => v.OnPollChanged.InvokeAsync(new(v.Poll, v.Poll with { ConfigLocked = false })))(cut);
        PressNth("Edit", 1)(cut);

        RaiseNth<PollView>(1, v => v.OnPollChanged.InvokeAsync(new(v.Poll, v.Poll with { ConfigLocked = true })))(cut);
        Press("Discard")(cut);

        cut.FindComponent<PollEditorForm>().FindAll("select").Should().OnlyContain(s => s.HasAttribute("disabled"));
    }

    private static readonly PollDto Region = new(7, "Region", null, DateTime.UtcNow, null, false, PollResultsVisibility.Always, PollAnonymityMode.Public, 3, "mod", false,
        null, PollStatus.Open, true, false, [], false, 0, [new(70, "Sinnoh", 0, 0, []), new(71, "Johto", 1, 0, []), new(72, "Kanto", 2, 0, [])]);

    private const string Question = "input[maxlength='256']";

    private static async Task<IRenderedComponent<DynamicComponent>> OpenAsync(AnswerDesk desk, Type page)
    {
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, page == typeof(PollsPage) ? [] : new Dictionary<string, object?> { ["BlogPostId"] = 7 });
        await desk.SettleAsync();
        return cut;
    }

    private static string Fields(IRenderedComponent<DynamicComponent> cut) =>
        string.Join('\n', cut.FindComponent<PollEditorForm>().FindAll("input, textarea, select").Select(f => f.GetAttribute("value")));

    private async Task<bool> MakesWayAsync(IRenderedComponent<PollEditorForm> cut)
    {
        bool madeWay = false;
        await cut.InvokeAsync(() => cut.Instance.MakeWayAsync(EventCallback.Factory.Create(this, () => madeWay = true)));
        cut.Render();
        return madeWay;
    }
}
