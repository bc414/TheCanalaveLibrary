using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Server;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.Unit;

/// <summary>
/// A page takes what its address carries as text and parses it itself: the framework throws where a typed
/// query parameter does not parse, so an altered address answered the error page on the tree search and the
/// two-factor sign-in (2026-12-22). Tier: Unit.
/// </summary>
public class QueryParameterTests
{
    [Fact]
    public void EveryQueryParameter_IsText()
    {
        Type[] types = [.. new[] { typeof(Login), typeof(TreeSearchPage), typeof(WasmClientAssemblyIdentifier) }
            .SelectMany(type => type.Assembly.GetTypes())];

        types.Where(type => QueryParameters(type).Any()).Should().Contain([typeof(LoginWith2fa), typeof(TreeSearchPage)], "the check still sees them");
        types.SelectMany(TypedQueryParameters).Should().BeEmpty();
    }

    [Fact]
    public void TheCheckSeesATypedParameter() =>
        TypedQueryParameters(typeof(APage)).Should().Equal("APage.Degrees", "APage.RememberMe");

    private class APage
    {
        [SupplyParameterFromQuery] public string? Sort { get; set; }
        [SupplyParameterFromQuery(Name = "degrees")] public int? Degrees { get; set; }
        [SupplyParameterFromQuery] private bool RememberMe { get; set; }
        [Parameter] public int StoryId { get; set; }
    }

    private static IEnumerable<string> TypedQueryParameters(Type type) =>
        QueryParameters(type).Where(property => property.PropertyType != typeof(string)).Select(property => $"{type.Name}.{property.Name}");

    private static IEnumerable<PropertyInfo> QueryParameters(Type type) =>
        type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(property => property.IsDefined(typeof(SupplyParameterFromQueryAttribute)));
}
