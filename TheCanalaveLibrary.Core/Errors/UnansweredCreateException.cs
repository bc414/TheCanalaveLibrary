namespace TheCanalaveLibrary.Core;

/// <summary>
/// Thrown client-side (<c>ServerFaultHandler</c>) when a create was sent and no answer of the server's came back, so
/// nobody can tell whether it was stored: the connection dropped, the time limit passed, or a proxy answered in the
/// server's place. Its message never says that the create failed. A sentence put before it says
/// <see cref="ExceptionPresenter.WasNot"/>.
/// </summary>
/// <param name="recognized">Whether the same create sent again from the page is recognized as this one. It is not where,
/// while it was on its way, the page was left, something of its kind was deleted or undone, or an account action's account
/// was given another standing.</param>
public sealed class UnansweredCreateException(bool recognized, Exception? inner = null)
    : Exception("No answer came back from the site, so this may have been saved all the same. "
        + (recognized
            ? "Pressing again before you leave this page does not save it twice, unless you change it first."
            : "Look for it before you send it again."), inner)
{
    /// <summary>The request header that names a create by a key of its own, and after it, with commas, the unanswered
    /// ones it may repeat. In the answer it names the one that this answer was first given to.</summary>
    public const string KeyHeader = "X-Create-Key";
}
