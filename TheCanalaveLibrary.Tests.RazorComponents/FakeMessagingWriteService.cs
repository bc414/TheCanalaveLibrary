using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// In-memory stand-in for <see cref="IMessagingWriteService"/> (which extends
/// <see cref="IMessagingReadService"/>) used by <see cref="MessagesPageTests"/>. Records the
/// calls tests assert on, without needing a host or database.
/// <para>
/// Unlike most fakes here, this one keeps a real conversation <em>store</em> rather than a single
/// canned result: <see cref="GetConversationsAsync"/> honours <see cref="ConversationScope"/> by
/// filtering that store, <see cref="SetArchivedAsync"/> moves rows between scopes, and
/// <see cref="MarkConversationReadAsync"/> zeroes the unread count. That is deliberate —
/// MessagesPage's Inbox|Archived split and its refresh-after-read flows are exactly tests of
/// whether those signals thread through correctly, so a fake that ignored them would render the
/// page tests meaningless. The archived flag lives beside the DTO (not on it) because
/// <see cref="ConversationSummaryDto"/> deliberately carries none — scope implies it.
/// </para>
/// </summary>
public class FakeMessagingWriteService : IMessagingWriteService
{
    // ── Store ─────────────────────────────────────────────────────────────────────

    private sealed class StoredConversation(ConversationSummaryDto dto, bool archived)
    {
        public ConversationSummaryDto Dto { get; set; } = dto;
        public bool Archived { get; set; } = archived;
    }

    private readonly List<StoredConversation> _conversations = [];
    private ConversationThreadDto? _thread;

    /// <summary>Seeds the conversation store the read methods project from.</summary>
    public void SetConversations(params (ConversationSummaryDto Dto, bool Archived)[] conversations)
    {
        _conversations.Clear();
        _conversations.AddRange(conversations.Select(c => new StoredConversation(c.Dto, c.Archived)));
    }

    /// <summary>Seeds the thread returned by <see cref="GetConversationThreadAsync"/>.</summary>
    public void SetThread(ConversationThreadDto thread) => _thread = thread;

    // ── Read tracking ─────────────────────────────────────────────────────────────

    public List<ConversationScope> GetConversationsCalls { get; } = [];

    /// <summary>When set, the archived-scope read throws this (a refused Archived tab).</summary>
    public Exception? ArchivedListException { get; set; }

    public Task<IReadOnlyList<ConversationSummaryDto>> GetConversationsAsync(
        ConversationScope scope = ConversationScope.Active)
    {
        GetConversationsCalls.Add(scope);
        if (scope == ConversationScope.Archived && ArchivedListException is not null)
            return Task.FromException<IReadOnlyList<ConversationSummaryDto>>(ArchivedListException);

        // Mirrors ServerMessagingReadService: scopes are disjoint slices of the store.
        bool archived = scope == ConversationScope.Archived;
        IReadOnlyList<ConversationSummaryDto> result = _conversations
            .Where(c => c.Archived == archived)
            .Select(c => c.Dto)
            .ToList();

        return Task.FromResult(result);
    }

    public Task<ConversationThreadDto> GetConversationThreadAsync(
        int conversationId, int page, int pageSize)
    {
        if (_thread is null)
            throw new KeyNotFoundException($"Conversation {conversationId} not found.");

        return Task.FromResult(_thread);
    }

    public Task<int> GetUnreadConversationCountAsync() => Task.FromResult(0);

    public Task<MessagingParticipantDto?> FindUserByUsernameAsync(string username)
        => Task.FromResult<MessagingParticipantDto?>(null);

    // ── Write tracking ────────────────────────────────────────────────────────────

    public List<(int ConversationId, string MessageHtml)> SendMessageCalls { get; } = [];
    public List<(int ConversationId, long NewestMessageId)> MarkReadCalls { get; } = [];
    public List<(int ConversationId, bool Archived)> SetArchivedCalls { get; } = [];

    public Task<int> StartConversationAsync(StartConversationDto dto) => Task.FromResult(99);

    /// <summary>When set, <see cref="SendMessageAsync"/> records the call and then throws this (a refused send).</summary>
    public Exception? SendMessageException { get; set; }

    public Task<MessageDto> SendMessageAsync(int conversationId, string messageHtml)
    {
        SendMessageCalls.Add((conversationId, messageHtml));
        if (SendMessageException is not null)
            return Task.FromException<MessageDto>(SendMessageException);
        return Task.FromResult(new MessageDto(
            MessageId: 1,
            ConversationId: conversationId,
            SenderUserId: 1,
            SenderUsername: "TestUser",
            SenderAvatarUrl: "/img/default-avatar.svg",
            MessageText: messageHtml,
            DateSent: DateTime.UtcNow,
            IsOwnMessage: true));
    }

    public Task MarkConversationReadAsync(int conversationId, long newestMessageId)
    {
        MarkReadCalls.Add((conversationId, newestMessageId));

        // Mirror the real service: advancing LastReadTimestamp zeroes the unread count, so a
        // follow-up GetConversationsAsync reflects the read. Without this, tests of the
        // sidebar-refresh-after-read flow would assert against a fake that can't change.
        foreach (StoredConversation stored in _conversations)
        {
            if (stored.Dto.ConversationId == conversationId)
                stored.Dto = stored.Dto with { UnreadCount = 0 };
        }

        return Task.CompletedTask;
    }

    /// <summary>When set, <see cref="SetArchivedAsync"/> records the call and then throws this (a refused archive).</summary>
    public Exception? SetArchivedException { get; set; }

    public Task SetArchivedAsync(int conversationId, bool archived)
    {
        SetArchivedCalls.Add((conversationId, archived));
        if (SetArchivedException is not null)
            return Task.FromException(SetArchivedException);

        // Mutate the store so a follow-up GetConversationsAsync reflects the change, the same
        // way the real service would.
        foreach (StoredConversation stored in _conversations)
        {
            if (stored.Dto.ConversationId == conversationId)
                stored.Archived = archived;
        }

        if (_thread is not null && _thread.ConversationId == conversationId)
            _thread = _thread with { IsArchived = archived };

        return Task.CompletedTask;
    }

    // ── New-message email preference (owner ruling) ────────────────────────────────

    /// <summary>The stored preference <see cref="GetMyNewMessageEmailEnabledAsync"/> returns (default on,
    /// like <c>User.EmailOnNewMessage</c>).</summary>
    public bool NewMessageEmailEnabled { get; set; } = true;

    /// <summary>Every <see cref="SetMyNewMessageEmailEnabledAsync"/> call, in order.</summary>
    public List<bool> SetNewMessageEmailCalls { get; } = [];

    /// <summary>When set, <see cref="SetMyNewMessageEmailEnabledAsync"/> records the call and then
    /// throws this instead of storing the value (a refused write).</summary>
    public Exception? SetNewMessageEmailException { get; set; }

    /// <summary>When set, <see cref="SetMyNewMessageEmailEnabledAsync"/> awaits it before answering, so a
    /// test can observe the page while the write is in flight.</summary>
    public TaskCompletionSource? SetNewMessageEmailGate { get; set; }

    public int GetNewMessageEmailCalls { get; private set; }

    public Task<bool> GetMyNewMessageEmailEnabledAsync()
    {
        GetNewMessageEmailCalls++;
        return Task.FromResult(NewMessageEmailEnabled);
    }

    public async Task SetMyNewMessageEmailEnabledAsync(bool enabled)
    {
        SetNewMessageEmailCalls.Add(enabled);
        if (SetNewMessageEmailGate is not null)
            await SetNewMessageEmailGate.Task;
        if (SetNewMessageEmailException is not null)
            throw SetNewMessageEmailException;
        NewMessageEmailEnabled = enabled;
    }
}
