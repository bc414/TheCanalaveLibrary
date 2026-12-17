using FluentAssertions;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// <see cref="Paging"/>, the one paging step every offset-paged and caller-sized read goes through:
/// no page or size a request sends gives a negative offset or limit or passes the ceiling, and tied
/// rows keep one order across pages. Over an in-memory queryable, since the arithmetic is the
/// step's own; the Integration tier drives it through every read's route.
/// </summary>
public sealed class PagingTests
{
    // Ten rows tied in pairs on Group, so only the Id tie-break orders each pair.
    private static readonly (int Id, int Group)[] Rows =
        [.. Enumerable.Range(1, 10).Reverse().Select(id => (id, (id - 1) / 2))];

    private static int[] PageIds(int page, int pageSize) =>
        [.. Rows.AsQueryable().OrderBy(r => r.Group).Page(r => r.Id, page, pageSize).Select(r => r.Id)];

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(int.MinValue)]
    public void Page_BelowOne_IsPageOne(int page) =>
        PageIds(page, 3).Should().Equal(PageIds(1, 3));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Page_SizeBelowOne_IsEmpty(int pageSize) =>
        PageIds(1, pageSize).Should().BeEmpty();

    [Fact]
    public void Page_PastIntRange_IsEmptyAndDoesNotOverflow() =>
        PageIds(int.MaxValue, int.MaxValue).Should().BeEmpty();

    [Fact]
    public void Page_TiedRows_EndInTheUniqueKey_SoPagesNeitherSkipNorRepeat()
    {
        int[] walked = [.. PageIds(1, 3), .. PageIds(2, 3), .. PageIds(3, 3), .. PageIds(4, 3)];

        walked.Should().Equal(1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(0, 0)]
    [InlineData(30, 30)]
    [InlineData(Paging.MaxSize, Paging.MaxSize)]
    [InlineData(Paging.MaxSize + 1, Paging.MaxSize)]
    [InlineData(int.MaxValue, Paging.MaxSize)]
    public void Size_ClampsToZeroThroughTheCeiling(int requested, int expected) =>
        Paging.Size(requested).Should().Be(expected);

    [Fact]
    public void Page_OversizedPage_HoldsAtMostTheCeiling() =>
        Enumerable.Range(1, Paging.MaxSize + 50).AsQueryable().OrderBy(i => 0).Page(i => i, 1, 10_000)
            .Should().HaveCount(Paging.MaxSize);
}
