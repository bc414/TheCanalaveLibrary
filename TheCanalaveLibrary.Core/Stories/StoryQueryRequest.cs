namespace TheCanalaveLibrary.Core;

/// <summary>
/// HTTP-boundary request shape for <see cref="IStoryReadService.GetListingsAsync"/>, its restrict set
/// in the body. A body can say null (unrestricted) and empty (narrow to nothing) apart, so both keep
/// the service's meaning.
/// </summary>
public sealed record StoryQueryRequest(StoryFilterDto Filter, IReadOnlyCollection<int>? RestrictToStoryIds);
