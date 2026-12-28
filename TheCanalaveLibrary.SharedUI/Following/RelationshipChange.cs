using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// What a press of Follow or Vouch made of the relationship, for the host that holds it: what to change in it, and the
/// button's own message where the press was refused, null once it was accepted. The host says it when the read that
/// follows finds the profile gone, since the button goes with it.
/// </summary>
/// <param name="Note">The note of a vouch refused because the profile is gone, which goes with the button too.</param>
public sealed record RelationshipChange(Func<UserRelationshipStateDto, UserRelationshipStateDto> Apply, string? Refusal, string? Note = null);
