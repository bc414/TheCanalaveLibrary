using System.Text.RegularExpressions;
using FluentAssertions;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A server method that adds or hard-deletes a row which <c>UserStatRecalculator</c> counts for a member moves a count,
/// itself or by a method of its own file. Creating a group had been made to count its founder as joining (2026-10-01)
/// while a group's or the site's blog post was still counted for nobody, and a story, a recommendation or an account that
/// was deleted, and what a moderator hard-deleted, stayed in the counts until the daily pass.
/// Not seen: a method that moves some of its counts only, which <c>DeletedContentCounterTests</c> (Integration) asks of
/// each delete there is; a row that counts by what it holds, such as a reader's mark on a story. Tier: Unit.
/// </summary>
public class UncountedWriteTests
{
    [Fact]
    public void AWriteOfACountedRow_MovesACount() =>
        UncaughtRefusalTests.Sources("TheCanalaveLibrary.Server", "*.cs")
            // The seed is no member's write, and TptDelete hands its callers what they take off.
            .Where(f => f.Name is not ("DataSeeder.cs" or "TptDelete.cs"))
            .SelectMany(f => Uncounted(f.Text).Select(method => $"{f.Name} {method}"))
            .Should().BeEquivalentTo(
            [
                "ServerStoryWriteService.cs StoreNewStoryAsync", // its caller counts the story once it is committed
                "ServerStoryWriteService.cs StoreStoryEditAsync", // what it removes is a link to another site
            ], "until the daily recompute a profile counts what is gone, or does not count what is there");

    [Theory]
    [InlineData("db.GroupBlogPosts.Add(post);", true)]
    [InlineData("db.Recommendations.Remove(rec);", true)]
    [InlineData("await db.Stories.Where(s => s.StoryId == id)\n            .ExecuteDeleteAsync();", true)]
    [InlineData("await TptDelete.BlogPostAsync(db, id);", true)]
    [InlineData("writeDb.Remove((object)entity);", true)]
    [InlineData("await db.Database.ExecuteSqlAsync($\"INSERT INTO followed_users (user_id) VALUES ({id})\");", true)]
    [InlineData("db.GroupBlogPosts.Add(post);\n        await PostCommitCounter.MoveAsync(log, \"n\", id, () => MoveAsync());", false)]
    [InlineData("await TptDelete.BlogPostAsync(db, id);\n        await DeletedContentCounters.BlogPostAsync(log, db, id, 1, []);", false)]
    [InlineData("db.GroupBlogPosts.Add(post);\n        await CountAsync(id);", false)]
    [InlineData("db.GroupBlogPosts.Add(post);\n        await OtherAsync(id);", true)]
    [InlineData("db.GroupStories.Remove(link); // not db.Stories.Remove(story)", false)]
    public void TheScanSeesAWriteThatMovesNoCount(string body, bool found) =>
        Uncounted($$"""
            class Things
            {
                public async Task WriteAsync(int id)
                {
                    {{body}}
                }

                private Task CountAsync(int id) => PostCommitCounter.MoveAsync(log, "n", id, () => MoveAsync());

                private Task OtherAsync(int id) => db.SaveChangesAsync();
            }
            """).Should().BeEquivalentTo(found ? ["WriteAsync"] : Array.Empty<string>());

    private const string Rows =
        @"\.(?:Stories|\w*Comments|Recommendations|\w*BlogPosts|FollowedUsers|GroupMembers|RecommendationSuccesses|Users)\b";

    private static IEnumerable<string> Uncounted(string source)
    {
        source = UncaughtRefusalTests.WithoutComments(source);
        const string move = @"(?:PostCommitCounter|DeletedContentCounters)\.\w+";
        string moves = string.Join('|', SplitSaveTests.MethodsWhere(source, m => Regex.IsMatch(m, $@"\b{move}\(")).Prepend(move));
        return SplitSaveTests.MethodsWhere(source, m =>
            Regex.IsMatch(m, $@"{Rows}\.(?:Add|Remove)(?:Range)?\(|{Rows}[^;{{}}]*\.ExecuteDeleteAsync\(|\bTptDelete\.\w+\(|\bwriteDb\.(?:Add|Remove)(?:Range)?\(|\bINSERT INTO (?:followed_users|group_members|recommendation_successes)\b")
            && !Regex.IsMatch(m, $@"\b(?:{moves})\("));
    }
}
