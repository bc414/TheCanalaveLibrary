namespace TheCanalaveLibrary.Core;

/// <summary>
/// Write side of the Custom Lists service contract (WU-CustomLists). Every method
/// requires an authenticated user; mutations of an existing list additionally require ownership,
/// another user's list throwing the same <see cref="KeyNotFoundException"/> as a missing one so a
/// private list's existence is unobservable. Domain failures throw
/// <see cref="CustomListValidationException"/>. Adds are silent by design — no notification is sent
/// to a story's author when their story is filed into a personal list (deliberately unlike
/// <c>GroupStory</c> adds; part of the feature's private-shelf appeal). Creates — a new list and a
/// clone — spend a <see cref="WriteActionKind.ContentCreate"/> token (owner ruling,
/// WU-ThrottleCoverage); <see cref="CustomListValidations.MaxListsPerUser"/> still caps the total.
/// </summary>
public interface ICustomListWriteService : ICustomListReadService
{
    /// <summary>
    /// Creates a list owned by the active user. Name is required, unique per user
    /// (case-insensitive), max <see cref="CustomListValidations.MaxListNameLength"/> chars; the
    /// <see cref="CustomListValidations.MaxListsPerUser"/> cap applies. Returns the new list id.
    /// Throws <see cref="WriteRateLimitExceededException"/> (<see cref="WriteActionKind.ContentCreate"/>)
    /// when the caller's bucket is empty.
    /// </summary>
    Task<int> CreateListAsync(string listName, bool isPublic);

    /// <summary>Renames a list. Owner-only; same name rules as create (cap not re-checked).</summary>
    Task RenameListAsync(int listId, string newListName);

    /// <summary>Sets a list public/private. Owner-only. Idempotent.</summary>
    Task SetListVisibilityAsync(int listId, bool isPublic);

    /// <summary>Deletes a list (entries cascade). Owner-only.</summary>
    Task DeleteListAsync(int listId);

    /// <summary>
    /// Adds a story to a list the active user owns. Idempotent — a story already in the list is a
    /// no-op (composite PK <c>(ListId, StoryId)</c>). Throws <see cref="KeyNotFoundException"/>
    /// when the story doesn't exist.
    /// </summary>
    Task AddStoryAsync(int listId, int storyId);

    /// <summary>Removes a story from a list the active user owns. Idempotent.</summary>
    Task RemoveStoryAsync(int listId, int storyId);

    /// <summary>
    /// View + optional clone (the settled sharing model): creates a new list owned by the active
    /// user, copying the source's entries. The copy contains <b>only entries whose story is visible
    /// to the cloner</b> (content-rating/takedown filters — never smuggles hidden content into
    /// their account); starts <c>IsPublic=false</c> regardless of the source's (sharing is not
    /// transitive — same rule as <c>CopyPublicSelectionAsync</c>); name disambiguated via
    /// <see cref="CopyNames.Disambiguate"/> on collision; entry
    /// <c>DateAdded</c> stamps are the clone time, not the source's, and both date sorts show the copy
    /// in the source's order. Self-cloning is allowed.
    /// Throws <see cref="CustomListValidationException"/> when the source is not one
    /// <see cref="ICustomListReadService.GetListDetailAsync"/> returns the caller (missing, another
    /// user's private list or on a profile hidden from them, all with one message), or when the
    /// cloner is at the list cap. A clone is a
    /// list create: it throws <see cref="WriteRateLimitExceededException"/>
    /// (<see cref="WriteActionKind.ContentCreate"/>) when the caller's bucket is empty.
    /// </summary>
    Task<int> CloneListAsync(int sourceListId);
}
