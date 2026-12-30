using Microsoft.AspNetCore.Components;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// Has a page made anew at each address it serves, as when another page is left for it. The router otherwise keeps the page
/// there is and hands it the new address's parameters, and of a long form that would have to be emptied field by field,
/// something typed for one story could be saved as another's.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class NewAtEachAddressAttribute : Attribute
{
    /// <summary>What <c>MainLayout</c> keys the page at <paramref name="route"/> on.</summary>
    public static object KeyOf(RouteData route) =>
        !route.PageType.IsDefined(typeof(NewAtEachAddressAttribute), false) ? route.PageType
        : (route.PageType, string.Join('/', route.RouteValues.Select(value => $"{value.Key}={value.Value}")));
}
