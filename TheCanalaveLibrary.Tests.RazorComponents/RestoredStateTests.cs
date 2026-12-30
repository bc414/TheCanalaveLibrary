using System.Reflection;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// After a full load .NET 10 supplies a restored value a second time with the component's next parameters, over what an
/// action has put there since: an archived conversation came back to the Inbox (2026-10-13), a recommendation just
/// submitted went from its story (2026-12-24). <see cref="RestoringComponentBase"/> holds it off for every component,
/// shown here with the framework's own supplier. Tier: RazorComponents (bUnit).
/// </summary>
public class RestoredStateTests : BunitContext
{
    [Fact]
    public async Task WhatAComponentPutsInARestoredValuesPlace_StaysWhateverParametersComeNext()
    {
        await this.RestoreDeclarativeStateAsync<Keeper>((nameof(Keeper.Text), "restored"), (nameof(Keeper.Emptied), "restored"),
            (nameof(Keeper.Count), 3), (nameof(Keeper.ChangedAsItOpens), "restored"));
        IRenderedComponent<Keeper> cut = Render<Keeper>();
        cut.Markup.Should().Be("restored restored 3 restored, changed");

        (cut.Instance.Text, cut.Instance.Emptied, cut.Instance.Count) = ("newer", null, 0);
        for (int turn = 1; turn <= 2; turn++)
        {
            cut.Render(p => p.Add(c => c.Turn, turn));
            cut.Markup.Should().Be("newer  0 restored, changed");
        }
    }

    // `@inherits` in _Imports.razor gives it to a component that names no base of its own.
    [Fact]
    public void EveryComponentWithPersistedState_HasTheBaseThatTakesItOnce()
    {
        Type[] keeping = [.. typeof(StoryPage).Assembly.GetTypes()
            .Where(t => t.GetProperties().Any(p => p.IsDefined(typeof(PersistentStateAttribute))))];

        keeping.Should().HaveCountGreaterThan(40).And.OnlyContain(t => t.IsAssignableTo(typeof(RestoringComponentBase)));
    }

    private sealed class Keeper : RestoringComponentBase
    {
        [Parameter] public int Turn { get; set; }

        [PersistentState] public string? Text { get; set; }
        [PersistentState] public string? Emptied { get; set; }
        [PersistentState] public int Count { get; set; }
        [PersistentState] public string? ChangedAsItOpens { get; set; }

        protected override void OnInitialized() => ChangedAsItOpens += ", changed";

        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            builder.AddContent(0, $"{Text} {Emptied} {Count} {ChangedAsItOpens}");
    }
}
