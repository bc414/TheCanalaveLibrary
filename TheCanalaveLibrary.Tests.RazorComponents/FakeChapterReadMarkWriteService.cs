using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory stand-in for <see cref="IChapterReadMarkWriteService"/> (WU45) used by
/// <see cref="ChapterListTests"/> and the Story landing composites' tests. Records each manual
/// mark call so tests can assert what the toggle/mark-all dispatched without a host or database.
/// </summary>
public class FakeChapterReadMarkWriteService : IChapterReadMarkWriteService
{
    public List<(int ChapterId, bool IsRead)> SetChapterReadCalls { get; } = [];
    public List<(int StoryId, IReadOnlyList<int> Listed, bool IsRead)> SetAllCalls { get; } = [];

    /// <summary>When set, a single chapter's mark is refused with it.</summary>
    public Exception? ChapterRefusal { get; set; }

    public Task SetChapterReadAsync(int chapterId, bool isRead)
    {
        SetChapterReadCalls.Add((chapterId, isRead));
        return ChapterRefusal is null ? Task.CompletedTask : Task.FromException(ChapterRefusal);
    }

    public Task SetAllChaptersReadAsync(int storyId, IReadOnlyList<int> listedChapterIds, bool isRead)
    {
        SetAllCalls.Add((storyId, listedChapterIds, isRead));
        return Task.CompletedTask;
    }
}
