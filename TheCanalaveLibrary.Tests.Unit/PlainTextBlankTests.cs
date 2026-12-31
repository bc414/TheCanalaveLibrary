using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="PlainTextContent.IsBlank"/> and every validation of a required plain text, which refuses one with nothing
/// visible in it as it refuses an empty one. They asked for white space alone, which .NET does not count a zero-width
/// space or a direction mark as, so a group was stored with a name nobody could see. What a service checks for itself,
/// and what its save refuses, is <c>PlainTextStorageTests</c>' (Integration). Tier: Unit (Core-only).
/// </summary>
public class PlainTextBlankTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\n\u00A0\u3000")]
    [InlineData("\0\u0001")]
    [InlineData("\u200B\u200C\u200D\u2060\uFEFF")] // of no width
    [InlineData("\u200E \u200F\u061C\u202E\u2069")] // the direction marks
    [InlineData("\u00AD\u034F\u180E\uFE0F")]
    [InlineData("\u3164\u115F\uFFA0\u2800")] // the fillers and the blank pattern, as wide as a letter
    [InlineData("\U000E0041\U0001D173")]
    public void ATextThatShowsNothing_IsBlank(string? text) => PlainTextContent.IsBlank(text).Should().BeTrue();

    [Theory]
    [InlineData("a")]
    [InlineData("\u200Ba")]
    [InlineData("\u200F\u05D0")]
    [InlineData("\u2764\uFE0F")] // a heart, with the mark that has it drawn in color
    [InlineData("\U0001F469\u200D\U0001F680")]
    [InlineData("\u06DD")] // an Arabic sign, which Unicode puts among the format characters and a font draws
    [InlineData("-")]
    public void ATextThatShowsSomething_IsNotBlank(string text) => PlainTextContent.IsBlank(text).Should().BeFalse();

    public static TheoryData<string, Func<string, List<string>>> RequiredPlainTexts => new()
    {
        { "blog post's title", t => new CreateProfileBlogPostDto { Title = t, Content = "<p>text</p>" }.CanSave() },
        { "poll's name", t => new PollEditDto { PollName = t, Options = [new(null, "a"), new(null, "b")] }.CanSave(DateTime.UtcNow) },
        { "poll's option", t => new PollEditDto { PollName = "Poll", Options = [new(null, t), new(null, "b")] }.CanSave(DateTime.UtcNow) },
        { "list's name", t => CustomListValidations.ValidateListName(t, nameExists: false) },
        { "group's name", t => new CreateGroupDto { GroupName = t }.CanSave() },
        { "folder's name", GroupFolderValidations.NameErrors },
        { "conversation's subject", t => new StartConversationDto(2, t, "<p>text</p>").Validate(senderId: 1) },
        { "series' name", t => new CreateSeriesDto { Name = t }.CanSave() },
        { "story's title", t => Story(t, "short").CanSave() },
        { "story's short description", t => Story("Title", t).CanSave() },
        { "saved selection's nickname", t => new SavedTagSelectionInput(t, null, false, [1], []).CanSave(nicknameExists: false) },
        { "tag's name", TagErrors },
    };

    [Theory]
    [MemberData(nameof(RequiredPlainTexts))]
    public void ARequiredText_OfNothingVisible_IsRefusedAsAnEmptyOne(string field, Func<string, List<string>> validate)
    {
        validate("").Should().ContainSingle(because: $"the {field} is required");
        validate("\u200B").Should().Equal(validate(""));
        validate("\u200Ba").Should().BeEmpty(because: $"the {field} shows something, and the fixture is otherwise valid");
    }

    private static CreateStoryDTO Story(string title, string shortDescription) => new()
    {
        Title = title,
        ShortDescription = shortDescription,
        LongDescription = "<p>long</p>",
        StoryTags =
        [
            new StoryTagDTO { TagId = 1, TagTypeEnum = TagTypeEnum.Setting },
            new StoryTagDTO { TagId = 2, TagTypeEnum = TagTypeEnum.Genre },
        ],
    };

    private static List<string> TagErrors(string name)
    {
        try
        {
            TagValidations.ValidateCreate(new() { TagName = name, TagTypeId = TagTypeEnum.Genre }, nameExistsInType: false, parentTag: null);
            return [];
        }
        catch (TagValidationException ex)
        {
            return [.. ex.Errors];
        }
    }
}
