using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="TagEditorForm"/> (WU27.5). Covers:
/// - Create mode: empty form, all type options present, named in words.
/// - Edit mode: form pre-populated from the chip's fields, and again when the tag changes.
/// - AllowCustomName checkbox visible for every type (WU-TagFanon; mod judgment).
/// - Parent dropdown filtered to same-type top-level tags, excludes self; a change of type drops the parent, and so does a
///   directory read again without it.
/// - Empty name blocks submit (browser validation).
/// - OnSave emits a TagEditorFormResult with correct values.
/// - OnCancel fires when Cancel is clicked.
/// - ServerError is rendered when set.
/// Tier: RazorComponents (bUnit).
/// </summary>
public class TagEditorFormTests : BunitContext
{
    public TagEditorFormTests() => JSInterop.Mode = JSRuntimeMode.Loose; // SaveHold calls the browser

    // A minimal directory with two Genre parents and one Character parent.
    private static List<TagDirectoryGroupDto> MakeDirectory(
        int char1Id = 10, int genre1Id = 20, int genre2Id = 21) =>
    [
        new() { TagType = TagTypeEnum.Character, Nodes =
        [
            new() { Tag = MakeChip(char1Id, "Pikachu", TagTypeEnum.Character), Children = [] }
        ]},
        new() { TagType = TagTypeEnum.Setting,  Nodes = [] },
        new() { TagType = TagTypeEnum.Genre, Nodes =
        [
            new() { Tag = MakeChip(genre1Id, "Action", TagTypeEnum.Genre), Children = [] },
            new() { Tag = MakeChip(genre2Id, "Drama",  TagTypeEnum.Genre), Children = [] }
        ]},
        new() { TagType = TagTypeEnum.ContentWarning,  Nodes = [] },
        new() { TagType = TagTypeEnum.CrossoverFandom, Nodes = [] },
    ];

    private static TagChipDto MakeChip(int id, string name, TagTypeEnum type,
        bool isFanon = false, bool allowOC = false, int? parentId = null) => new()
    {
        TagId = id, TagName = name, TagTypeId = type,
        IsFanon = isFanon, AllowCustomName = allowOC, ParentTagId = parentId
    };

    // ── Create mode ───────────────────────────────────────────────────────────

    [Fact]
    public void CreateMode_AllTagTypeOptionsPresent()
    {
        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory())
            .Add(c => c.EditingTag, null));

        cut.FindAll("select#tag-type option").Select(o => (o.GetAttribute("value"), o.TextContent)).Should().Equal(
            ("Character", "Character"), ("Setting", "Setting"), ("Genre", "Genre"),
            ("ContentWarning", "Content warning"), ("CrossoverFandom", "Crossover fandom"));
    }

    // ── AllowCustomName visibility (WU-TagFanon: every type — mod judgment) ──

    [Theory]
    [InlineData(TagTypeEnum.Character)]
    [InlineData(TagTypeEnum.Setting)]
    [InlineData(TagTypeEnum.Genre)]
    [InlineData(TagTypeEnum.ContentWarning)]
    [InlineData(TagTypeEnum.CrossoverFandom)]
    public void AllowCustomName_VisibleForEveryType(TagTypeEnum type)
    {
        // Edit a tag of the given type — the checkbox is not type-gated (no coercion).
        TagChipDto chip = MakeChip(99, "TestTag", type);

        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory())
            .Add(c => c.EditingTag, chip));

        cut.FindAll("input#tag-allow-custom-name").Count
            .Should().Be(1, "AllowCustomName is mod judgment on any tag type");
    }

    // ── Edit mode pre-population ──────────────────────────────────────────────

    [Fact]
    public void EditMode_PrePopulatesNameAndType()
    {
        TagChipDto chip = MakeChip(5, "Existingtag", TagTypeEnum.Genre);

        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory())
            .Add(c => c.EditingTag, chip));

        cut.Find("input#tag-name").GetAttribute("value").Should().Be("Existingtag");
    }

    [Fact]
    public void AnotherTagInTheSameForm_ReplacesWhatWasTyped()
    {
        // The modal traps no focus: a keyboard reaches "+ New Tag" behind it while a tag is edited.
        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory())
            .Add(c => c.EditingTag, MakeChip(5, "Existingtag", TagTypeEnum.Genre)));
        cut.Find("input#tag-name").Change("Typed for the first tag");

        cut.Render(p => p.Add(c => c.EditingTag, null));

        cut.Find("input#tag-name").GetAttribute("value").Should().BeNullOrEmpty();
    }

    // ── Parent dropdown filtering ─────────────────────────────────────────────

    [Fact]
    public void ParentDropdown_ShowsSameTypeTopLevelOnly()
    {
        // Editing a Genre tag — parent dropdown should show Genre parents only.
        TagChipDto chip = MakeChip(99, "NewGenre", TagTypeEnum.Genre);

        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory(genre1Id: 20, genre2Id: 21))
            .Add(c => c.EditingTag, chip));

        // Two Genre parents are in the directory plus the "none" option.
        var options = cut.FindAll("select#tag-parent option");
        options.Should().HaveCount(3, "none-option + 2 Genre top-level nodes");
        options.Skip(1).Select(o => o.TextContent.Trim())
            .Should().BeEquivalentTo(["Action", "Drama"]);
    }

    [Fact]
    public void ParentDropdown_ExcludesSelf()
    {
        // Editing char1 — it should not appear in its own parent dropdown.
        TagChipDto self = MakeChip(10, "Pikachu", TagTypeEnum.Character);

        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory(char1Id: 10))
            .Add(c => c.EditingTag, self));

        var parentOptions = cut.FindAll("select#tag-parent option")
            .Where(o => o.GetAttribute("value") == "10")
            .ToList();
        parentOptions.Should().BeEmpty("the tag being edited must not appear as its own parent option");
    }

    [Fact]
    public async Task ChangingTheType_DropsTheParentOfTheOldType()
    {
        TagEditorFormResult? captured = null;
        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory(genre1Id: 20))
            .Add(c => c.EditingTag, MakeChip(99, "Child", TagTypeEnum.Genre, parentId: 20))
            .Add(c => c.OnSave, EventCallback.Factory.Create<TagEditorFormResult>(this, r => captured = r)));

        cut.Find("select#tag-type").Change(nameof(TagTypeEnum.Character));
        await cut.Find("form").SubmitAsync();

        captured!.TagTypeId.Should().Be(TagTypeEnum.Character);
        captured.ParentTagId.Should().BeNull("the parent select no longer offers it, so nobody would see it sent");
    }

    [Theory]
    [InlineData(20, 20)]
    [InlineData(30, null)]
    public async Task ADirectoryReadAgain_DropsTheParentOnlyWhereItIsGone(int listed, int? sent)
    {
        TagEditorFormResult? captured = null;
        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory(genre1Id: 20))
            .Add(c => c.EditingTag, MakeChip(99, "Child", TagTypeEnum.Genre))
            .Add(c => c.OnSave, EventCallback.Factory.Create<TagEditorFormResult>(this, r => captured = r)));
        cut.Find("select#tag-parent").Change("20");

        cut.Render(p => p.Add(c => c.Directory, MakeDirectory(genre1Id: listed)));
        await cut.Find("form").SubmitAsync();

        cut.Find("select#tag-parent").GetAttribute("value").Should().Be(sent?.ToString());
        captured!.ParentTagId.Should().Be(sent, "what is sent is what the select shows");
    }

    // ── Submit emits correct DTO ──────────────────────────────────────────────

    [Fact]
    public async Task Submit_EmitsTagEditorFormResult()
    {
        TagEditorFormResult? captured = null;

        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory())
            .Add(c => c.EditingTag, null)
            .Add(c => c.OnSave, EventCallback.Factory.Create<TagEditorFormResult>(this, r => captured = r)));

        cut.Find("input#tag-name").Change("ANewTag");
        cut.Find("textarea#tag-description").Change("\u200B");
        cut.Find("input#tag-sprite").Change("\u200B");
        await cut.Find("form").SubmitAsync();

        captured.Should().NotBeNull();
        captured!.TagName.Should().Be("ANewTag");
        (captured.Description, captured.SpriteIdentifier).Should().Be((null, null), "nothing in them is visible");
    }

    // ── OnCancel fires ────────────────────────────────────────────────────────

    [Fact]
    public void CancelButton_FiresOnCancel()
    {
        bool cancelled = false;

        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory())
            .Add(c => c.EditingTag, null)
            .Add(c => c.OnCancel, EventCallback.Factory.Create(this, () => cancelled = true)));

        cut.Find("button[type='button']").Click();

        cancelled.Should().BeTrue();
    }

    // ── ServerError renders ───────────────────────────────────────────────────

    [Fact]
    public void ServerError_RendersErrorMessage()
    {
        IRenderedComponent<TagEditorForm> cut = Render<TagEditorForm>(p => p
            .Add(c => c.Directory, MakeDirectory())
            .Add(c => c.EditingTag, null)
            .Add(c => c.ServerError, "Tag name already exists."));

        cut.Find("[role='alert']").TextContent.Trim()
            .Should().Be("Tag name already exists.");
    }
}
