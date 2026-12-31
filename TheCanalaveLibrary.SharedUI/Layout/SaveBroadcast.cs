namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// How a control tells the rest of the screen what it has saved, where each part reads for itself what it shows: the
/// header's bell and the notifications page, or a story card's Add to list and the list's page the card is on. Where one
/// component holds what the parts show and hands it down, it is told by a callback instead.
/// <see cref="MainLayout"/> cascades it once the page is interactive.
/// </summary>
public sealed class SaveBroadcast
{
    /// <summary>Raised after an accepted write, or as a notification is pressed, with the component where it was and one of
    /// the records below.</summary>
    public event EventHandler<object>? Saved;

    public void Announce(object sender, object save) => Saved?.Invoke(sender, save);
}

/// <summary>The viewer's notification was marked read, or with <paramref name="AndOlder"/> it and all before it.</summary>
public sealed record NotificationRead(long NotificationId, bool AndOlder = false)
{
    /// <summary>Whether what <paramref name="other"/> marks is read once this one is accepted.</summary>
    public bool Covers(NotificationRead other) => AndOlder ? other.NotificationId <= NotificationId : other == this;
}

/// <summary>A notification was pressed: one pressed before it, in the bell or on the page, no longer opens once it is marked.</summary>
public sealed record NotificationPressed;

/// <summary>One of the viewer's conversations was read, or the list of them is read again after an action.</summary>
public sealed record ConversationRead;

/// <summary>A story was put on one of the viewer's lists, or taken off it.</summary>
public sealed record ListEntrySaved(int ListId, int StoryId, bool OnList);
