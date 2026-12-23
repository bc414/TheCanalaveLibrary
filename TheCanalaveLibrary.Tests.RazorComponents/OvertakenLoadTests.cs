using System.Text.RegularExpressions;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// The router reuses a page's instance for a move to another entity it serves, so an answer the page is still
/// waiting for when it moves on arrives at a page that shows something else. Pages storing such an answer were found
/// three times (2026-12-17, 2026-12-21, 2026-12-22), and each fix covered the pages at hand. This test finds every
/// page with a parameter in its route by itself, and moves each on in the middle of a load, once for every call the
/// load makes: the late answer sends the page nowhere, and leaves it as a visit straight to the route would. A page
/// is moved on from its first load too, and from an entity that is not there. The reads are made up by
/// <see cref="AnswerDesk"/>. It does not see a load that a click starts within one entity, nor a write's answer:
/// <see cref="LateAnswerTests"/> holds those one by one. Tier: RazorComponents (bUnit).
/// </summary>
public class OvertakenLoadTests
{
    private const int LeftBehind = 6, Shown = 7;

    // A text parameter's value on the page left and on the page shown; a page not here is given none, as for the
    // decorative slug most of them ignore.
    private static readonly Dictionary<string, (string? Left, string? Shown)[]> TextValues = new()
    {
        [nameof(BookshelvesPage)] = [("recommendations", "favorites"), ("favorites", "my-stories")],
        [nameof(ProfilePage)] =
        [
            ("profile", "favorites"), ("favorites", "authored"), ("authored", "favorites"), ("blog", "series"),
            ("series", "blog"), ("tag-selections", "lists"), ("lists", "tag-selections"), ("favorites", "profile"),
        ],
        [nameof(FanonAxisPage)] = [("characters", "settings")],
    };

    public sealed record PageMove(Type Page, IReadOnlyDictionary<string, object?> Left, IReadOnlyDictionary<string, object?> Shown)
    {
        public override string ToString() => $"{Page.Name} {Text(Left)} -> {Text(Shown)}";
        private static string Text(IReadOnlyDictionary<string, object?> route) =>
            string.Join("/", route.Select(p => $"{p.Key}={p.Value ?? "none"}"));
    }

    [Theory]
    [MemberData(nameof(Moves), DisableDiscoveryEnumeration = true)]
    public async Task AnAnswerThatComesAfterTheMove_ChangesNothing(PageMove move)
    {
        await using AnswerDesk undisturbed = new();
        IRenderedComponent<DynamicComponent> direct = undisturbed.Open(move.Page, move.Shown);
        await undisturbed.SettleAsync();
        string expected = AnswerDesk.Shows(direct);

        int held = 0;
        foreach (LateAnswer answer in Enum.GetValues<LateAnswer>())
            foreach (bool firstLoad in new[] { false, true })
            {
                // A first load also reads what the page needs on any route, whose fault is the page's own, and a
                // fault in a document on its way out goes with it.
                if (answer == LateAnswer.Fault && (firstLoad || ReloadsTheDocument(move.Page))) continue;
                for (int call = 1; await HoldsAsync(move, call, answer, firstLoad, expected); call++) held++;
            }
        if (move.Left.Values.Any(v => v is not null)) held.Should().BePositive("the page left loads its entity");
    }

    private enum LateAnswer { Data, NothingThere, Fault }

    /// <summary>Moves on while the load's <paramref name="call"/>th call is held, and gives its answer out after.
    /// False when the load makes fewer calls.</summary>
    private static async Task<bool> HoldsAsync(PageMove move, int call, LateAnswer answer, bool firstLoad, string expected)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent>? cut = null;
        if (!firstLoad)
        {
            cut = desk.Open(move.Page, move.Shown);
            await desk.SettleAsync();
        }

        desk.HoldCall(call, answer == LateAnswer.Fault ? new InvalidOperationException("A fault.") : null);
        desk.NothingThere = answer == LateAnswer.NothingThere;
        if (cut is null) cut = desk.Open(move.Page, move.Left);
        else AnswerDesk.Move(cut, move.Left);
        await desk.SettleAsync();
        if (desk.Held is null) return false;
        // A section of the page left is gone by the time its own read fails, which the page cannot catch for it.
        if (answer == LateAnswer.Fault && desk.HeldBy != move.Page) return true;

        desk.NothingThere = false;
        AnswerDesk.Move(cut, move.Shown);
        await desk.SettleAsync();
        if (ReloadsTheDocument(move.Page))
        {
            desk.Navigation.History.First().Options.ForceLoad.Should().BeTrue("the move starts a new document");
            expected = AnswerDesk.Shows(cut);
            expected.Should().Contain("Loading…").And.NotContain("<form", "until it unloads, nothing is left to save");
        }
        int notFounds = desk.NotFounds;

        string because = $"{desk.Held} (call {call}, {answer}{(firstLoad ? ", first load" : "")}) was asked for the page that was left";
        await desk.Awaiting(d => d.ReleaseAsync()).Should().NotThrowAsync(because);

        AnswerDesk.Shows(cut).Should().Be(expected, because);
        desk.NotFounds.Should().Be(notFounds, because);
        return true;
    }

    public static TheoryData<PageMove> Moves()
    {
        TheoryData<PageMove> moves = [];
        foreach (Type page in typeof(StoryPage).Assembly.GetTypes().OrderBy(t => t.Name))
        {
            string[] routes = [.. page.GetCustomAttributes(typeof(RouteAttribute), false).Cast<RouteAttribute>().Select(r => r.Template)];
            if (!routes.Any(r => r.Contains('{'))) continue;

            foreach (string left in routes)
                foreach (string shown in routes)
                    foreach ((string? leftText, string? shownText) in TextValues.GetValueOrDefault(page.Name, [(null, null)]))
                    {
                        Dictionary<string, object?> shownRoute = Values(routes, shown, Shown, shownText);
                        // Another entity, and where the route names a tab beside it, another tab of the same one.
                        int[] leftIds = leftText is not null && shownRoute.Values.Any(v => v is int) ? [LeftBehind, Shown] : [LeftBehind];
                        foreach (Dictionary<string, object?> leftRoute in leftIds.Select(id => Values(routes, left, id, leftText)))
                            if (!leftRoute.SequenceEqual(shownRoute)) moves.Add(new PageMove(page, leftRoute, shownRoute));
                    }
        }
        return moves;
    }

    /// <summary>What <paramref name="route"/> gives the page's parameters: none for one that only another of its routes has.</summary>
    private static Dictionary<string, object?> Values(string[] routes, string route, int id, string? text)
    {
        Dictionary<string, object?> values = [];
        foreach (Match m in routes.SelectMany(r => Regex.Matches(r, @"\{\*?(\w+)(:int)?\??\}")))
            values[m.Groups[1].Value] = !route.Contains(m.Value) ? null : m.Groups[2].Success ? id : text;
        return values;
    }

    // The Quill-hosting editors and Discover start a new document for a move, where the others reload in place.
    private static bool ReloadsTheDocument(Type page) => page.Name
        is nameof(StoryEditorPage) or nameof(ChapterEditorPage) or nameof(BlogPostEditorPage)
        or nameof(SiteAnnouncementEditorPage) or nameof(GroupBlogPostEditorPage) or nameof(SearchPage);
}
