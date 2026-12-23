using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Unit tests for <see cref="ChapterValidations"/>' check of a version's rating against its enum. The floor and
/// the default version's rule are covered through the service (<c>ChapterWriteServiceTests</c>, Integration).
/// Tier: Unit (directly constructed, Core-only types).
/// </summary>
public class ChapterValidationsTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(7)]
    public void UndefinedRating_IsTheOneError(short value)
    {
        Rating rating = (Rating)value;

        new CreateChapterDto { StoryId = 1, ChapterText = "<p>text</p>", Rating = rating }
            .CanSave(Rating.T, isPrimary: true).Should().Equal("Choose a valid rating for the version.");
        new UpdateChapterContentDto { ChapterContentId = 1, ChapterText = "<p>text</p>", Rating = rating }
            .CanSave().Should().Equal("Choose a valid rating for the version.");
    }
}
