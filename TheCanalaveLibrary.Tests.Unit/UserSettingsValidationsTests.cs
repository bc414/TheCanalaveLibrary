using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="UserSettingsValidations"/>: every settings field with a fixed domain is refused outside it,
/// the refusal naming the field, and accepted at its bounds. Tier: Unit.
/// </summary>
public class UserSettingsValidationsTests
{
    private static readonly ReaderSettingsDto Reader =
        new("Georgia", 16, 1.5f, 800, false, true, 20, DefaultSortOrder.DatePublished);

    private static readonly PrivacySettingsDto Privacy = new(
        ProfileVisibility.Public, true, SocialInteractionPermission.Public, SocialInteractionPermission.UsersOnly,
        true, false, false);

    public static TheoryData<ReaderSettingsDto, string> ReaderOutOfDomain => new()
    {
        { Reader with { FontName = new string('a', 101) }, "font name" },
        { Reader with { FontSize = 11 }, "font size" },
        { Reader with { FontSize = 33 }, "font size" },
        { Reader with { LineHeight = 0.9f }, "line height" },
        { Reader with { LineHeight = 3.1f }, "line height" },
        { Reader with { LineHeight = float.NaN }, "line height" },
        { Reader with { TextWidth = 399 }, "text width" },
        { Reader with { TextWidth = 1401 }, "text width" },
        { Reader with { DefaultSearchSort = (DefaultSortOrder)99 }, "default search sort" },
        { Reader with { DefaultSearchSort = DefaultSortOrder.Relevance }, "default search sort" },
        { Reader with { DefaultSearchSort = DefaultSortOrder.Score }, "default search sort" },
        { Reader with { DefaultSearchSort = DefaultSortOrder.RecentlyRead }, "default search sort" },
        { Reader with { ReadingBackground = (ReadingBackgroundEnum)99 }, "reading background" },
        { Reader with { SavedTagSelectionSort = (SavedTagSelectionSortEnum)99 }, "saved tag selections sort" },
    };

    [Theory]
    [MemberData(nameof(ReaderOutOfDomain))]
    public void Reader_AValueOutsideItsDomain_IsRefusedByName(ReaderSettingsDto dto, string field) =>
        dto.CanSave().Should().ContainSingle().Which.Should().Contain(field);

    [Fact]
    public void Reader_TheBoundsThemselves_AreAccepted()
    {
        (Reader with { FontName = new string('a', 100), FontSize = 12, LineHeight = 1f, TextWidth = 400 })
            .CanSave().Should().BeEmpty();
        (Reader with { FontSize = 32, LineHeight = 3f, TextWidth = 1400 }).CanSave().Should().BeEmpty();
        (Reader with { DefaultSearchSort = DefaultSortOrder.Random }).CanSave().Should().BeEmpty();
    }

    public static TheoryData<PrivacySettingsDto, string> PrivacyOutOfDomain => new()
    {
        { Privacy with { ProfileVisibility = (ProfileVisibility)99 }, "profile visibility" },
        { Privacy with { AllowProfileComments = (SocialInteractionPermission)99 }, "comment wall" },
        { Privacy with { AllowPrivateMessages = (SocialInteractionPermission)99 }, "private messages" },
    };

    [Theory]
    [MemberData(nameof(PrivacyOutOfDomain))]
    public void Privacy_AValueOutsideItsEnum_IsRefusedByName(PrivacySettingsDto dto, string field) =>
        dto.CanSave().Should().ContainSingle().Which.Should().Contain(field);

    [Fact]
    public void Author_ARatingOutsideItsEnum_IsRefusedByName()
    {
        new AuthorSettingsDto((Rating)99).CanSave().Should().ContainSingle().Which.Should().Contain("story rating");
        new AuthorSettingsDto(Rating.M).CanSave().Should().BeEmpty();
    }

    [Fact]
    public void Profile_ATaglinePastItsLength_IsRefusedByName_AndMeasuredTrimmed()
    {
        new UpdateProfileDto(new string('a', 257), null).CanSave().Should().ContainSingle().Which.Should().Contain("tagline");
        new UpdateProfileDto($"  {new string('a', 256)}  ", null).CanSave().Should().BeEmpty();
        new UpdateProfileDto(null, null).CanSave().Should().BeEmpty();
    }
}
