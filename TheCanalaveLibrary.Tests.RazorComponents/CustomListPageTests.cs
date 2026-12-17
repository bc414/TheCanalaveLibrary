using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Render tests for <see cref="CustomListPage"/>: the page hydrates its cards Personal-plane for the
/// list's owner only, so a mature-off owner sees their own list's M entries as cards while any
/// other viewer's cards stay rating-filtered.
/// </summary>
public class CustomListPageTests : BunitContext
{
    private const int OwnerId = 5;
    private readonly FakeStoryReadService _stories = new();
    private readonly BunitAuthorizationContext _auth;

    public CustomListPageTests()
    {
        Services.AddScoped<ICustomListWriteService>(_ => new FakeCustomListWriteService
        {
            Detail = new CustomListDetailDto(1, "Shelf", true, DateTime.UtcNow, OwnerId, "owner", 0)
        });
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
}
