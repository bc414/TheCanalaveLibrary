using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory stand-in for <see cref="ICommentWriteService"/> (which extends
/// <see cref="ICommentReadService"/>) used by <see cref="CommentEditorTests"/>,
/// <see cref="CommentItemTests"/>, and <see cref="CommentSectionTests"/>. Records the calls
/// tests assert on, without needing a host or database.
/// </summary>
public class FakeCommentWriteService : ICommentWriteService
{
    // ── Read tracking ─────────────────────────────────────────────────────────────

    public List<(int ChapterId, int Page, int PageSize)> GetChapterCommentsCalls { get; } = [];
    public List<(int GroupId, int Page, int PageSize)> GetGroupCommentsCalls { get; } = [];

    private CommentPageDto _getResult = new([], 0);

    public void SetGetResult(CommentPageDto result) => _getResult = result;

    public Task<CommentPageDto> GetChapterCommentsAsync(int chapterId, int page, int pageSize)
    {
        GetChapterCommentsCalls.Add((chapterId, page, pageSize));
        return Task.FromResult(_getResult);
    }

    public Task<CommentPageDto> GetBlogPostCommentsAsync(int blogPostId, int page, int pageSize) =>
        Task.FromResult(_getResult);

    public Task<CommentPageDto> GetGroupCommentsAsync(int groupId, int page, int pageSize)
    {
        GetGroupCommentsCalls.Add((groupId, page, pageSize));
        return Task.FromResult(_getResult);
    }

    public Task<CommentPageDto> GetUserProfileCommentsAsync(int profileUserId, int page, int pageSize) =>
        Task.FromResult(_getResult);

    // ── Write tracking ────────────────────────────────────────────────────────────

    public List<PostChapterCommentDto> PostCalls { get; } = [];
    public List<PostGroupCommentDto> PostGroupCalls { get; } = [];
    public List<UpdateCommentDto> EditCalls { get; } = [];
    public List<(long Id, DateTime? DateEditedShown)> DeleteCalls { get; } = [];
    public Exception? DeleteThrows { get; set; }
    public List<(long Id, bool IsLiked)> SetLikeCalls { get; } = [];

    private LikeResultDto _likeResult = new(0, false);

    public void SetLikeResult(LikeResultDto result) => _likeResult = result;

    /// <summary>What <see cref="SetLikeAsync"/> answers in place of the set result: pending to hold it, faulted to refuse it.</summary>
    public Task<LikeResultDto>? LikeWrite { get; set; }

    public Task<long> PostChapterCommentAsync(PostChapterCommentDto dto)
    {
        PostCalls.Add(dto);
        return Task.FromResult(1L);
    }

    public Task<long> PostBlogPostCommentAsync(PostBlogPostCommentDto dto) => Task.FromResult(2L);

    public Task<long> PostGroupCommentAsync(PostGroupCommentDto dto)
    {
        PostGroupCalls.Add(dto);
        return Task.FromResult(3L);
    }

    public Task<long> PostUserProfileCommentAsync(PostUserProfileCommentDto dto) => Task.FromResult(4L);

    public Task EditCommentAsync(UpdateCommentDto dto)
    {
        EditCalls.Add(dto);
        return Task.CompletedTask;
    }

    public Task DeleteCommentAsync(long commentId, DateTime? dateEditedShown)
    {
        DeleteCalls.Add((commentId, dateEditedShown));
        return DeleteThrows is null ? Task.CompletedTask : Task.FromException(DeleteThrows);
    }

    public Task<LikeResultDto> SetLikeAsync(long commentId, bool isLiked)
    {
        SetLikeCalls.Add((commentId, isLiked));
        return LikeWrite ?? Task.FromResult(_likeResult);
    }
}
