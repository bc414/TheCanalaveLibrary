using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="CustomListPage"/>: the page hydrates its cards Personal-plane for the
/// list's owner only, so a mature-off owner sees their own list's M entries as cards while any
/// other viewer's cards stay rating-filtered; and moving in place to another list titles it.
/// </summary>
public class CustomListPageTests : BunitContext
{
    private const int OwnerId = 5;
    private readonly FakeStoryReadService _stories = new();
    private readonly FakeCustomListWriteService _lists = new()
    {
        Detail = new CustomListDetailDto(1, "Shelf", true, DateTime.UtcNow, OwnerId, "owner", 0)
    };
    private readonly BunitAuthorizationContext _auth;

    public CustomListPageTests()
    {
        Services.AddScoped<ICustomListWriteService>(_ => _lists);
        Services.AddScoped<IStoryReadService>(_ => _stories);
        Services.AddScoped<IUserStoryInteractionReadService>(_ => new FakeInteractionReadService());
        Services.AddScoped<IToastService>(_ => new FakeToastService());
        JSInterop.Mode = JSRuntimeMode.Loose;
        _auth = this.AddAuthorization();
    }

    [Theory]
    [InlineData(OwnerId, true)]
    [InlineData(OwnerId + 1, false)]
    public void Cards_HydratePersonalPlane_OnlyForTheOwner(int viewerId, bool personalScope)
    {
        _auth.SignInAs(viewerId);

        Render<CustomListPage>(p => p.Add(c => c.ListId, 1));

        _stories.LastByIdsPersonalScope.Should().Be(personalScope);
    }

    // A clone navigates in place to the new list: the head outlet renders the old title fragment
    // after the reload has started, so the page keeps a model the title can read.
    [Fact]
    public void MovingToAnotherList_TitlesTheNewList_WithoutThrowing()
    {
        _auth.SignInAs(OwnerId + 1);
        var host = Render<InPlaceNavigationHost>(p => p.Add(h => h.Page, ListPage(1)));
        host.WaitForAssertion(() => host.Find("title").TextContent.Should().Be("Shelf — Lists"));

        _lists.Detail = new CustomListDetailDto(2, "Other", true, DateTime.UtcNow, OwnerId, "owner", 0);
        _lists.DetailYields = true;
        host.Render(p => p.Add(h => h.Page, ListPage(2)));

        host.WaitForAssertion(() => host.Find("title").TextContent.Should().Be("Other — Lists"));
    }

    private static RenderFragment ListPage(int listId) => builder =>
    {
        builder.OpenComponent<CustomListPage>(0);
        builder.AddComponentParameter(1, nameof(CustomListPage.ListId), listId);
        builder.CloseComponent();
    };
}
