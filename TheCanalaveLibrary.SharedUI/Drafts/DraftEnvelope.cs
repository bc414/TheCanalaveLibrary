namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// One saved draft: when it was captured and the editor's named field values (plain text/HTML —
/// raw user input; sanitization stays where it always was, server-side on submit).
/// </summary>
public sealed record DraftEnvelope(DateTime SavedAtUtc, Dictionary<string, string?> Fields);
