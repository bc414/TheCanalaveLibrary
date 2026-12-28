using Microsoft.AspNetCore.Components;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>How a page goes on by itself once a save is accepted.</summary>
public static class ResultNavigation
{
    /// <summary>
    /// Opens what an accepted save leads to, in place. The entry it makes in the browser's history has a state of its own,
    /// by which the header's bell knows the site's move from the reader's: a notification pressed after the save still opens.
    /// </summary>
    public static void GoOnTo(this NavigationManager nav, string address) =>
        nav.NavigateTo(address, new NavigationOptions { HistoryEntryState = $"result {Guid.NewGuid()}" });
}
