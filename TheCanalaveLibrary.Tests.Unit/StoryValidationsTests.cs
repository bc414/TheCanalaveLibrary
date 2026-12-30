using System.Globalization;
using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

public class StoryValidationsTests
{
    private static CreateStoryDTO MakeValidDto() => new()
    {
        Title = "Valid Title",
        ShortDescription = "Valid short description",
        LongDescription = "Valid long description",
        StoryTags =
        [
            new StoryTagDTO { TagId = 1, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary },
            new StoryTagDTO { TagId = 2, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary }
        ]
    };

    [Fact]
    public void CanSave_WithAllRequiredFieldsAndTags_ReturnsNoErrors()
    {
        MakeValidDto().CanSave().Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "Title is required")]
    public void CanSave_MissingTitle_ReturnsError(string title, string expectedError)
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.Title = title;

        dto.CanSave().Should().Contain(expectedError);
    }

    [Fact]
    public void CanSave_MissingShortDescription_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.ShortDescription = "";

        dto.CanSave().Should().Contain("Short description is required");
    }

    [Fact]
    public void CanSave_TitleAndShortDescriptionPastTheirLengths_AreRefusedByName_AndAcceptedAtThem()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.Title = new string('t', 256);
        dto.ShortDescription = new string('s', 501);

        dto.CanSave().Should().Equal(
            "Title must be 255 characters or fewer.", "Short description must be 500 characters or fewer.");

        dto.Title = new string('t', 255);
        dto.ShortDescription = new string('s', 500);

        dto.CanSave().Should().BeEmpty();
    }

    [Fact]
    public void CanSave_MissingLongDescription_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.LongDescription = "";

        dto.CanSave().Should().Contain("Long description is required");
    }

    [Fact]
    public void CanSave_WithNoSettingTag_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.StoryTags = [new StoryTagDTO { TagId = 2, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary }];

        dto.CanSave().Should().Contain("Your story must have at least one Setting tag selected.");
    }

    [Fact]
    public void CanSave_WithNoGenreTag_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.StoryTags = [new StoryTagDTO { TagId = 1, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary }];

        dto.CanSave().Should().Contain("Your story must have at least one Genre tag selected.");
    }

    [Fact]
    public void CanSave_WithMoreThanFivePrimaryCharacterTags_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        for (int i = 0; i < 6; i++)
        {
            dto.StoryCharacters.Add(new StoryCharacterDto { CharacterTagId = 100 + i, Priority = TagPriority.Primary });
        }

        dto.CanSave().Should().Contain("Your story cannot have more than 5 Primary Character tags");
    }

    [Fact]
    public void CanSave_WithMoreThanTwoPrimaryGenreTags_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.StoryTags.Add(new StoryTagDTO { TagId = 200, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary });
        dto.StoryTags.Add(new StoryTagDTO { TagId = 201, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary });

        dto.CanSave().Should().Contain("Your story cannot have more than 2 Primary Genre tags");
    }

    // ── Enum binding (WU-StoryLifecycle, D1 defect (d)) ─────────────────────────────

    [Fact]
    public void CanSave_UndefinedPostApprovalStatus_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.PostApprovalStatus = (StoryStatusEnum)99;

        dto.CanSave().Should().Contain("Choose a valid status for when the story is published.");
    }

    [Fact]
    public void CanSave_UndefinedRating_ReturnsError()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.Rating = (Rating)7;

        dto.CanSave().Should().Contain("Choose a valid rating.");
    }

    [Theory]
    [InlineData(StoryStatusEnum.Draft)]
    [InlineData(StoryStatusEnum.OnHiatus)]   // a legacy published story's value — must still save
    [InlineData(StoryStatusEnum.Cancelled)]
    [InlineData(StoryStatusEnum.Rejected)]
    public void CanSave_AcceptsAnyDefinedPostApprovalStatus(StoryStatusEnum postApprovalStatus)
    {
        // Entry-set membership is checked only at submit and at approve, never at save.
        CreateStoryDTO dto = MakeValidDto();
        dto.PostApprovalStatus = postApprovalStatus;

        dto.CanSave().Should().BeEmpty();
    }

    // ── Tag, character and pairing rows ─────────────────────────────────────────────

    public static TheoryData<string, Action<CreateStoryDTO>, string> OutOfDomainRows => new()
    {
        { "tag priority", d => d.StoryTags.Add(new StoryTagDTO { TagId = 3, TagTypeEnum = TagTypeEnum.Genre, Priority = (TagPriority)7 }),
          "Choose a valid priority for every tag, character and pairing." },
        { "character priority", d => d.StoryCharacters.Add(new StoryCharacterDto { CharacterTagId = 10, Priority = (TagPriority)7 }),
          "Choose a valid priority for every tag, character and pairing." },
        { "pairing priority", d => d.StoryCharacterPairings.Add(new StoryCharacterPairingDto { Priority = (TagPriority)7 }),
          "Choose a valid priority for every tag, character and pairing." },
        { "pairing type", d => d.StoryCharacterPairings.Add(new StoryCharacterPairingDto { PairingType = (CharacterPairingType)7 }),
          "Choose a valid type for every pairing." },
        { "tag custom name", d => d.StoryTags[0].CustomName = new string('n', TagValidations.MaxCustomNameLength + 1),
          "A custom name must be 128 characters or fewer." },
        { "character custom name", d => d.StoryCharacters.Add(new StoryCharacterDto { CharacterTagId = 10, IsOc = true, CustomName = new string('n', TagValidations.MaxCustomNameLength + 1) }),
          "A custom name must be 128 characters or fewer." },
        { "tag note", d => d.StoryTags[0].Nuance = new string('n', TagValidations.MaxNuanceLength + 1),
          "A note must be 2048 characters or fewer." },
        { "character note", d => d.StoryCharacters.Add(new StoryCharacterDto { CharacterTagId = 10, Nuance = new string('n', TagValidations.MaxNuanceLength + 1) }),
          "A note must be 2048 characters or fewer." },
    };

    [Theory]
    [MemberData(nameof(OutOfDomainRows))]
    public void CanSave_RowValueOutsideItsDomain_ReturnsError(string row, Action<CreateStoryDTO> breakRow, string expectedError)
    {
        CreateStoryDTO dto = MakeValidDto();
        breakRow(dto);

        dto.CanSave().Should().ContainSingle(row).Which.Should().Be(expectedError);
    }

    [Fact]
    public void CanSave_CustomNamesAndNotesAtTheirBounds_ReturnsNoErrors()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.StoryTags[0].CustomName = new string('n', TagValidations.MaxCustomNameLength);
        dto.StoryTags[0].Nuance = new string('n', TagValidations.MaxNuanceLength);
        dto.StoryCharacters.Add(new StoryCharacterDto
        {
            CharacterTagId = 10, IsOc = true,
            CustomName = new string('n', TagValidations.MaxCustomNameLength),
            Nuance = new string('n', TagValidations.MaxNuanceLength)
        });

        dto.CanSave().Should().BeEmpty();
    }

    [Fact]
    public void CanSave_ListsPastTheirCeiling_ReturnsAnErrorNamingTheLimitForEach()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.StoryTags.AddRange(Enumerable.Range(3, StoryValidations.MaxRowsPerList - 1)
            .Select(id => new StoryTagDTO { TagId = id, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Supporting }));
        dto.StoryCharacters = [.. Enumerable.Range(1, StoryValidations.MaxRowsPerList + 1)
            .Select(id => new StoryCharacterDto { CharacterTagId = id, Priority = TagPriority.Supporting })];
        dto.StoryCharacterPairings = [.. Enumerable.Range(1, StoryValidations.MaxRowsPerList + 1)
            .Select(_ => new StoryCharacterPairingDto())];

        dto.CanSave().Should().Equal(
            "A story can carry at most 100 tags.",
            "A story can carry at most 100 characters.",
            "A story can carry at most 100 pairings.");
    }

    [Fact]
    public void CanSave_ListsAtTheirCeiling_ReturnsNoErrors()
    {
        CreateStoryDTO dto = MakeValidDto();
        dto.StoryTags.AddRange(Enumerable.Range(3, StoryValidations.MaxRowsPerList - 2)
            .Select(id => new StoryTagDTO { TagId = id, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Supporting }));
        dto.StoryCharacters = [.. Enumerable.Range(1, StoryValidations.MaxRowsPerList)
            .Select(id => new StoryCharacterDto { CharacterTagId = id, Priority = TagPriority.Supporting })];

        dto.CanSave().Should().BeEmpty();
    }

    [Theory]
    [InlineData("2009-05-17", "2009-05-16", false)]
    [InlineData("2009-05-17", "2009-05-17", true)]
    [InlineData("2009-05-17", "2014-11-02", true)]
    [InlineData("2009-05-17", null, true)]
    [InlineData(null, "2009-05-16", true)]
    [InlineData(null, null, true)]
    public void CheckOriginalDates_RefusesOnlyALastUpdateBeforeTheFirstPublication(string? published, string? lastUpdated, bool passes)
    {
        List<string> errors = StoryValidations.CheckOriginalDates(Day(published), Day(lastUpdated));

        errors.Should().Equal(passes ? [] : new[] { "The original last update can't be before the story was originally published." });

        static DateOnly? Day(string? text) => text is null ? null : DateOnly.Parse(text, CultureInfo.InvariantCulture);
    }
}
