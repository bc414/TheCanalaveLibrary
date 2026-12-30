using FluentAssertions;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// Unit tests for <see cref="PollEditDto.CanSave"/> — tier-2 validation, mirrors
/// <see cref="BlogPostValidationsTests"/>. Tier: Unit.
/// </summary>
public class PollEditDtoTests
{
    private static readonly DateTime Now = new(2026, 7, 12, 12, 0, 0, DateTimeKind.Utc);

    private static PollEditDto Valid() => new()
    {
        PollName = "Favorite starter?",
        Options = [new PollOptionEditDto(null, "Turtwig"), new PollOptionEditDto(null, "Chimchar")],
    };

    [Fact]
    public void CanSave_ValidDto_NoErrors() => Valid().CanSave(Now).Should().BeEmpty();

    [Fact]
    public void CanSave_MissingName_Errors()
    {
        PollEditDto dto = Valid();
        dto.PollName = "  ";
        dto.CanSave(Now).Should().ContainSingle(e => e.Contains("name"));
    }

    [Fact]
    public void CanSave_NameTooLong_Errors()
    {
        PollEditDto dto = Valid();
        dto.PollName = new string('x', 257);
        dto.CanSave(Now).Should().NotBeEmpty();
    }

    [Fact]
    public void CanSave_FewerThanTwoOptions_Errors()
    {
        PollEditDto dto = Valid();
        dto.Options.RemoveAt(1);
        dto.CanSave(Now).Should().Contain(e => e.Contains("two options"));
    }

    [Fact]
    public void CanSave_BlankOption_Errors()
    {
        PollEditDto dto = Valid();
        dto.Options.Add(new PollOptionEditDto(null, "   "));
        dto.CanSave(Now).Should().Contain(e => e.Contains("blank"));
    }

    [Fact]
    public void CanSave_DuplicateOptions_Errors()
    {
        PollEditDto dto = Valid();
        dto.Options.Add(new PollOptionEditDto(null, "Turtwig"));
        dto.CanSave(Now).Should().Contain(e => e.Contains("unique"));
    }

    [Fact]
    public void CanSave_CloseBeforeOpen_Errors()
    {
        PollEditDto dto = Valid();
        dto.DateOpened = Now.AddHours(3);
        dto.DateClosed = Now.AddHours(2);
        dto.CanSave(Now).Should().Equal("The close date must be after the open date.");
    }

    [Theory]
    [InlineData(null, -1)]
    [InlineData(null, 0)]  // a poll is closed from its closing time on
    [InlineData(-3, -1)]
    [InlineData(-1, -3)]   // before the open date too
    [InlineData(3, -1)]
    public void CanSave_ClosingTimePassed_SaysThatItIsInUtc(int? openedInHours, int closedInHours)
    {
        PollEditDto dto = Valid();
        dto.DateOpened = openedInHours is int hours ? Now.AddHours(hours) : null;
        dto.DateClosed = Now.AddHours(closedInHours);
        dto.CanSave(Now).Should().Equal("The closing time has already passed. It is in UTC, where it is now Jul 12, 2026 12:00.");
    }

    [Fact]
    public void CanSave_ClosingTimeToCome_IsValid()
    {
        PollEditDto dto = Valid();
        dto.DateClosed = Now.AddMinutes(1);
        dto.CanSave(Now).Should().BeEmpty();
        dto.DateOpened = Now.AddHours(-1);
        dto.CanSave(Now).Should().BeEmpty();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(7)]
    public void CanSave_UndefinedModes_NamesEach(short value)
    {
        PollEditDto dto = Valid();
        dto.ResultsVisibility = (PollResultsVisibility)value;
        dto.AnonymityMode = (PollAnonymityMode)value;
        dto.CanSave(Now).Should().Equal(
            "Choose a valid setting for when results are visible.", "Choose a valid setting for voter names.");
    }

    [Fact]
    public void CanSave_NullDates_IsValid()
    {
        // Null open = "immediately"; null close = indefinite (settled 2026-07-12).
        PollEditDto dto = Valid();
        dto.DateOpened = null;
        dto.DateClosed = null;
        dto.CanSave(Now).Should().BeEmpty();
    }
}
