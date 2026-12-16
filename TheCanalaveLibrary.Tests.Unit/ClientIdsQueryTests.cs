using System.Net;
using FluentAssertions;
using TheCanalaveLibrary.Client;
using static TheCanalaveLibrary.Tests.Unit.HttpTestSupport;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// The id-list queries that share a URL with another part: an empty part leaves no stray
/// <c>&amp;</c>. Tier: Unit.
/// </summary>
public class ClientIdsQueryTests
{
    [Theory]
    [InlineData(new[] { 3, 4 }, "/api/polls/5/vote?optionIds=3&optionIds=4&voteAnonymously=True")]
    [InlineData(new int[0], "/api/polls/5/vote?voteAnonymously=True")]
    public async Task VoteAsync_PutsTheOptionIdsBeforeTheAnonymityFlag(int[] optionIds, string expected)
    {
        CannedHandler handler = new(HttpStatusCode.OK, "");

        await new ClientPollWriteService(NewClient(handler)).VoteAsync(5, optionIds, voteAnonymously: true);

        handler.LastRequest!.RequestUri!.PathAndQuery.Should().Be(expected);
    }

    [Theory]
    [InlineData(new[] { 1, 2 }, new[] { 7 }, "/api/manual-tree-search/node-displays?storyIds=1&storyIds=2&userIds=7")]
    [InlineData(new int[0], new[] { 7 }, "/api/manual-tree-search/node-displays?userIds=7")]
    [InlineData(new[] { 1 }, new int[0], "/api/manual-tree-search/node-displays?storyIds=1")]
    public async Task GetNodeDisplaysAsync_JoinsOnlyTheNonEmptyLists(int[] storyIds, int[] userIds, string expected)
    {
        CannedHandler handler = new(HttpStatusCode.OK, """{"stories":[],"users":[]}""");

        await new ClientManualTreeSearchReadService(NewClient(handler)).GetNodeDisplaysAsync(storyIds, userIds);

        handler.LastRequest!.RequestUri!.PathAndQuery.Should().Be(expected);
    }
}
