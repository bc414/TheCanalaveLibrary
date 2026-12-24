using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.SharedUI;
using Route = System.Collections.Generic.Dictionary<string, object?>;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Which blog-post editors offer <see cref="BlogPostPropertiesForm"/>'s Publish choice: only the one whose save keeps it.
/// A new profile post is always stored as a draft and a new group post always published, so their forms offer none and
/// say which it is. Tier: RazorComponents (bUnit).
/// </summary>
public class BlogPostPublishChoiceTests
{
    [Theory]
    [InlineData(typeof(BlogPostEditorPage), "BlogPostId", null, "saved as a draft")]
    [InlineData(typeof(GroupBlogPostEditorPage), "GroupId", 5, "published as soon as it is created")]
    public async Task ANewPost_OffersNoPublishChoice_AndSaysWhatItsSaveDoes(Type page, string idName, int? id, string said)
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(page, new Route { [idName] = id });
        await desk.SettleAsync();

        cut.FindAll("#is-published").Should().BeEmpty("the save takes no choice");
        cut.Find("form").TextContent.Should().Contain(said);
        IElement submit = cut.Find("button[type='submit']");
        submit.GetAttribute("aria-label").Should().Be(submit.TextContent.Trim(), "a screen reader hears what the button says it does");
    }

    [Fact]
    public async Task AStoredProfilePost_KeepsItsPublishChoice()
    {
        await using AnswerDesk desk = new();
        IRenderedComponent<DynamicComponent> cut = desk.Open(typeof(BlogPostEditorPage), new Route { ["BlogPostId"] = 9 });
        await desk.SettleAsync();

        cut.FindAll("#is-published").Should().ContainSingle();
    }
}
