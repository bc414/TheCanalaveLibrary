using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render and interaction tests for <see cref="CharacterEntry"/> (WU37 Phase 5, updated WU38).
/// CharacterEntry injects ISpriteReadService for sprite URL resolution.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class CharacterEntryTests : BunitContext
{
    public CharacterEntryTests()
    {
        // CharacterEntry injects ISpriteReadService for sprite URL resolution.
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
    }

    private static TagChipDto MakeChip(bool allowOc = false) => new()
    {
        TagId = 1,
        TagName = "Pikachu",
        TagTypeId = TagTypeEnum.Character,
        AllowCustomName = allowOc
    };

    private static StoryCharacterDto MakeDto(bool isOc = false) => new()
    {
        CharacterTagId = 1,
        Priority = TagPriority.Primary,
        IsOc = isOc,
        CustomName = isOc ? "Volt" : null,
        Nuance = isOc ? "Friendly Pikachu" : null
    };

    [Fact]
    public void CharacterEntry_Renders_ChipName()
    {
        IRenderedComponent<CharacterEntry> cut = Render<CharacterEntry>(p =>
        {
            p.Add(c => c.Chip, MakeChip());
            p.Add(c => c.Dto, MakeDto());
        });

        cut.Markup.Should().Contain("Pikachu");
    }

    [Fact]
    public void CharacterEntry_OcToggle_Shown_WhenAllowOcDetailsTrue()
    {
        IRenderedComponent<CharacterEntry> cut = Render<CharacterEntry>(p =>
        {
            p.Add(c => c.Chip, MakeChip(allowOc: true));
            p.Add(c => c.Dto, MakeDto());
        });

        cut.FindAll("input[type='checkbox']").Should().NotBeEmpty("OC checkbox must be shown when AllowCustomName=true");
    }

    [Fact]
    public void CharacterEntry_OcFields_Shown_WhenIsOcTrue()
    {
        IRenderedComponent<CharacterEntry> cut = Render<CharacterEntry>(p =>
        {
            p.Add(c => c.Chip, MakeChip(allowOc: true));
            p.Add(c => c.Dto, MakeDto(isOc: true));
        });

        cut.Markup.Should().Contain("OC name", "OC name input must be shown when IsOc=true");
        cut.Markup.Should().Contain("Volt", "current CustomName value must be rendered");
    }

    [Fact]
    public async Task CharacterEntry_RemoveButton_FiresOnRemoved()
    {
        bool fired = false;
        IRenderedComponent<CharacterEntry> cut = Render<CharacterEntry>(p =>
        {
            p.Add(c => c.Chip, MakeChip());
            p.Add(c => c.Dto, MakeDto());
            p.Add(c => c.OnRemoved, Microsoft.AspNetCore.Components.EventCallback.Factory.Create(this, () => fired = true));
        });

        await cut.Find("button").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        fired.Should().BeTrue("clicking Remove must fire OnRemoved");
    }

    [Fact]
    public async Task CharacterEntry_PriorityChange_FiresOnChangedWithNewPriority()
    {
        StoryCharacterDto? received = null;
        IRenderedComponent<CharacterEntry> cut = Render<CharacterEntry>(p =>
        {
            p.Add(c => c.Chip, MakeChip());
            p.Add(c => c.Dto, MakeDto());
            p.Add(c => c.OnChanged, Microsoft.AspNetCore.Components.EventCallback.Factory.Create<StoryCharacterDto>(this, dto => received = dto));
        });

        await cut.Find("select").ChangeAsync(new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "Supporting" });

        received.Should().NotBeNull();
        received!.Priority.Should().Be(TagPriority.Supporting);
    }

    /// <summary>As white space is. The save would refuse it, which the author could not see the cause of.</summary>
    [Fact]
    public void ANameOrANote_OfNothingVisible_IsNone_ForACharacterAndForAnyOtherTag()
    {
        StoryCharacterDto character = MakeDto(isOc: true);
        IRenderedComponent<CharacterEntry> row = null!;
        row = Render<CharacterEntry>(p => p
            .Add(c => c.Chip, MakeChip(allowOc: true))
            .Add(c => c.Dto, character)
            .Add(c => c.OnChanged, (StoryCharacterDto dto) => row.Render(q => q.Add(c => c.Dto, character = dto))));
        row.Find("input[type='text']").Change("\u200B");
        row.Find("textarea").Change("\u200B");
        (character.CustomName, character.Nuance).Should().Be((null, null));

        (string? CustomName, string? Nuance) setting = ("Hearthome", "A note");
        IRenderedComponent<FlatTagOverlayEntry> overlay = Render<FlatTagOverlayEntry>(p => p
            .Add(c => c.Chip, MakeChip(allowOc: true))
            .Add(c => c.CustomName, setting.CustomName)
            .Add(c => c.Nuance, setting.Nuance)
            .Add(c => c.OnOverlayChanged, ((string?, string?) typed) => setting = typed));
        overlay.Find("input").Change("\u200B");
        setting.Should().Be((null, "A note"));
        overlay.Find("textarea").Change("\u200B");
        setting.Should().Be(("Hearthome", null));
    }

    [Fact]
    public async Task ANamesLookup_AnsweredOnceAnotherIsTyped_LeavesTheOfferToThatOne()
    {
        Dictionary<string, TaskCompletionSource<TagChipDto?>> lookups = new() { ["Lucas"] = new(), ["Dawn"] = new() };
        IRenderedComponent<CharacterEntry> cut = null!;
        cut = Render<CharacterEntry>(p => p
            .Add(c => c.Chip, MakeChip(allowOc: true))
            .Add(c => c.Dto, MakeDto(isOc: true))
            .Add(c => c.OfficialNameLookup, name => lookups[name].Task)
            .Add(c => c.OnChanged, (StoryCharacterDto dto) => cut.Render(q => q.Add(c => c.Dto, dto))));
        Task answer(string name) => cut.InvokeAsync(() => lookups[name].SetResult(new TagChipDto { TagId = 2, TagName = name }));

        cut.Find("input[type='text']").Change("Lucas");
        cut.Find("input[type='text']").Change("Dawn");
        await answer("Lucas");
        cut.Markup.Should().NotContain("Use it instead", "Lucas is no longer the name");
        await answer("Dawn");

        cut.Markup.Should().Contain("“Dawn” is an official tag");
    }

    /// <summary>
    /// The sprite's last fallback follows <c>Sprites:BaseUrl</c> like the rest of the chain
    /// (WU-ParityAndRemaining review fixes, 2026-10-13; it was a hardcoded <c>/sprites/themes/…</c>).
    /// </summary>
    [Fact]
    public void CharacterEntry_UnderAConfiguredSpriteRoot_TheUnknownFallbackUsesIt()
    {
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("https://cdn.example/sprites"));
        TagChipDto chip = MakeChip();
        chip.SpriteIdentifier = "pikachu";

        IRenderedComponent<CharacterEntry> cut = Render<CharacterEntry>(p => p
            .Add(c => c.Chip, chip)
            .Add(c => c.Dto, MakeDto())
            .AddCascadingValue(new ThemeContext("pokemon", false)));

        cut.Find("img").GetAttribute("data-unknown").Should().Be("https://cdn.example/sprites/pokemon/unknown.png");
    }
}
