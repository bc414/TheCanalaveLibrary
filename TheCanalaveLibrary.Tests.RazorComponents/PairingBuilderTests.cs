using Bunit;
using FluentAssertions;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render and interaction tests for <see cref="PairingBuilder"/> (WU37 Phase 5).
/// No @inject — no DI setup needed.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class PairingBuilderTests : BunitContext
{
    private static IReadOnlyList<StoryCharacterRow> TwoCharacters() =>
    [
        new(new TagChipDto { TagId = 1, TagName = "Pikachu", TagTypeId = TagTypeEnum.Character }, new StoryCharacterDto { CharacterTagId = 1 }),
        new(new TagChipDto { TagId = 2, TagName = "Eevee",   TagTypeId = TagTypeEnum.Character }, new StoryCharacterDto { CharacterTagId = 2 })
    ];

    /// <summary>The add UI needs two characters; exactly one shows the hint instead, and none shows
    /// neither (merged from three per-count tests, H7).</summary>
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(2, true, false)]
    public void PairingBuilder_AddUiAppearsAtTwoCharacters(int characterCount, bool showsAddUi, bool showsHint)
    {
        IRenderedComponent<PairingBuilder> cut = Render<PairingBuilder>(p =>
        {
            p.Add(c => c.Characters, [.. TwoCharacters().Take(characterCount)]);
            p.Add(c => c.Pairings, []);
        });

        if (showsAddUi)
            cut.Markup.Should().Contain("Add Pairing", "add UI must appear when 2+ characters present");
        else
            cut.Markup.Should().NotContain("Add Pairing", "add UI must be hidden when fewer than 2 characters");

        if (showsHint)
            cut.Markup.Should().Contain("at least 2 characters", "hint text must appear with only 1 character");
        else
            cut.Markup.Should().NotContain("at least 2 characters");
    }

    [Fact]
    public void PairingBuilder_WithExistingPairing_RendersMemberNames()
    {
        IReadOnlyList<StoryCharacterPairingDto> pairings =
        [
            new StoryCharacterPairingDto
            {
                PairingType = CharacterPairingType.Romantic,
                Priority = TagPriority.Primary,
                MemberIndexes = [0, 1]
            }
        ];

        IRenderedComponent<PairingBuilder> cut = Render<PairingBuilder>(p =>
        {
            p.Add(c => c.Characters, TwoCharacters());
            p.Add(c => c.Pairings, pairings);
        });

        cut.Markup.Should().Contain("Pikachu", "first member name must be shown");
        cut.Markup.Should().Contain("Eevee", "second member name must be shown");
    }

    [Fact]
    public async Task PairingBuilder_RemovePairing_FiresOnPairingsChangedWithFewerPairings()
    {
        List<StoryCharacterPairingDto>? received = null;
        IReadOnlyList<StoryCharacterPairingDto> pairings =
        [
            new StoryCharacterPairingDto
            {
                PairingType = CharacterPairingType.Romantic,
                MemberIndexes = [0, 1]
            }
        ];

        IRenderedComponent<PairingBuilder> cut = Render<PairingBuilder>(p =>
        {
            p.Add(c => c.Characters, TwoCharacters());
            p.Add(c => c.Pairings, pairings);
            p.Add(c => c.OnPairingsChanged,
                Microsoft.AspNetCore.Components.EventCallback.Factory.Create<List<StoryCharacterPairingDto>>(
                    this, list => received = list));
        });

        await cut.Find("button").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        received.Should().NotBeNull();
        received!.Should().BeEmpty("removing the only pairing must result in an empty list");
    }

    [Fact]
    public void PairingBuilder_AddButton_DisabledWhenNoMembersSelected()
    {
        IRenderedComponent<PairingBuilder> cut = Render<PairingBuilder>(p =>
        {
            p.Add(c => c.Characters, TwoCharacters());
            p.Add(c => c.Pairings, []);
        });

        // The "Add Pairing" submit button (last button) should be disabled initially
        var buttons = cut.FindAll("button");
        var addButton = buttons.Last(b => b.TextContent.Contains("Add Pairing"));
        addButton.HasAttribute("disabled").Should().BeTrue("Add Pairing must be disabled until ≥2 members selected");
    }
}
