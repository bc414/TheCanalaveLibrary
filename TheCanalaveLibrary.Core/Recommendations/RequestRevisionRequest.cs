namespace TheCanalaveLibrary.Core;

/// <summary>Body of <c>POST /api/recommendations/{id}/request-revision</c>.</summary>
public record RequestRevisionRequest(string Note, string BodyShown);
