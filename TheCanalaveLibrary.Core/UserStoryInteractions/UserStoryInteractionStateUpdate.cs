namespace TheCanalaveLibrary.Core;

/// <summary>
/// The panel-managed bits one save changes, sent to
/// <see cref="IUserStoryInteractionWriteService.SetUserStoryInteractionStateAsync"/>. A null bit keeps its
/// stored value: the sender names only what the user changed, since any other bit may have been set
/// elsewhere after its page read them.
/// HasStarted is deliberately absent — only the reading path (WU26) sets it, and the write service
/// preserves whatever value is already stored.
/// </summary>
public record UserStoryInteractionStateUpdate(
    bool? IsFavorite = null,
    bool? IsHiddenFavorite = null,
    bool? IsFollowed = null,
    bool? IsCompleted = null,
    bool? IsReadItLater = null,
    bool? IsIgnored = null);
