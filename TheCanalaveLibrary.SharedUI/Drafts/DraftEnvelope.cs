namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// One saved draft: when it was captured and the editor's named field values, a choice written as text like the rest
/// (raw user input; sanitization stays where it always was, server-side on submit).
/// <paramref name="Others"/> are the drafts kept under the same key beside it: those still on offer when it was saved.
/// </summary>
public sealed record DraftEnvelope(DateTime SavedAtUtc, Dictionary<string, string?> Fields, List<DraftEnvelope>? Others = null);
