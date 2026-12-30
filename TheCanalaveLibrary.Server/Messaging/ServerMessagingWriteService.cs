using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side write implementation of <see cref="IMessagingWriteService"/>.
/// Inherits <see cref="ServerMessagingReadService"/> for read methods (CQRS-lite pattern).
/// Uses <see cref="ApplicationDbContext"/> for all mutations (tracked, write-primary DbContext).
/// Message HTML is sanitized once on save (sanitize-once-on-save convention).
///
/// <para><b>New-message email (owner ruling, WU-PrivateMessageEmail 2026-10-13).</b> Both sends
/// enqueue the new message's id on the shared <see cref="OutboundEmailBuffer"/> after their own commit;
/// <see cref="PrivateMessageEmailComposer"/> decides at drain time who is mailed (one email per unread
/// run). The message row is the contract and mail is the side channel, so enqueueing never fails a
/// send. No <c>INotificationProducer</c> is injected — private messages never create
/// <c>Notification</c> rows (<c>cross-cutting.md</c> §"Two unread systems").</para>
/// </summary>
public class ServerMessagingWriteService(
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    ApplicationDbContext writeDb,
    IActiveUserContext activeUser,
    IHtmlSanitizationService sanitizer,
    IWriteRateLimitService rateLimit,
    OutboundEmailBuffer emailBuffer,
    ILogger<ServerMessagingWriteService> logger)
    : ServerMessagingReadService(readDbFactory, activeUser), IMessagingWriteService
{
    // -----------------------------------------------------------------------
    // IMessagingWriteService
    // -----------------------------------------------------------------------

    public async Task<int> StartConversationAsync(StartConversationDto dto)
    {
        int senderId = RequireAuthenticatedUser();

        // Tier-3 domain validation (empty subject / body / self-message).
        List<string> errors = dto.Validate(senderId);
        if (errors.Count > 0)
            throw new MessagingValidationException(errors);

        // Load the recipient — needed for the AllowPrivateMessages gate.
        // Write-side read (Case 1: constraint check for consistency).
        User? recipient = await writeDb.Users.FindAsync(dto.RecipientUserId);
        if (recipient is null)
            throw new KeyNotFoundException($"Recipient user {dto.RecipientUserId} not found.");

        // AllowPrivateMessages gate — enforced on StartConversation only (settled WU35).
        // Gate is NOT re-checked on replies to an existing thread.
        // See layer2-services.md "AllowPrivateMessages Gate".
        await EnforcePrivacyGateAsync(
            dto.RecipientUserId,
            senderId,
            recipient.PrivacySettings.AllowPrivateMessages);

        rateLimit.EnsureAllowed(WriteActionKind.Message, senderId);

        // Sanitize-once-on-save: raw EditorView HTML → allowed-list HTML via IHtmlSanitizationService.
        string sanitizedMessage = sanitizer.Sanitize(dto.MessageHtml);

        // Conversation + two ConversationParticipant rows + first PrivateMessage, as ONE unit of
        // work (WU-NotificationCorrectness, 2026-10-12). The children ride the navigations, and EF's
        // fixup assigns their ConversationId inside the single SaveChangesAsync below, which runs in
        // one transaction — so a failure leaves nothing behind. (Two saves used to commit a bare,
        // participant-less conversation first, orphaning it if the second save failed.)
        // One timestamp for all three, so the sender's read watermark is never behind their own
        // first message.
        DateTime now = DateTime.UtcNow;
        var conversation = new Conversation
        {
            Subject = dto.Subject.Trim(),
            DateCreated = now
        };
        conversation.ConversationParticipants.Add(new ConversationParticipant
        {
            UserId = senderId,
            LastReadTimestamp = now   // sender has "read" their own first message
        });
        conversation.ConversationParticipants.Add(new ConversationParticipant
        {
            UserId = dto.RecipientUserId
            // LastReadTimestamp = null → recipient has unread from the start
        });
        var firstMessage = new PrivateMessage
        {
            SenderUserId = senderId,
            MessageText = sanitizedMessage,
            DateSent = now
        };
        conversation.PrivateMessages.Add(firstMessage);
        writeDb.Conversations.Add(conversation);

        try
        {
            await writeDb.SaveChangesAsync();
        }
        // The recipient's account was deleted after the load: the same answer as a missing one.
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_conversation_participants_users_user_id"))
        {
            throw new KeyNotFoundException($"Recipient user {dto.RecipientUserId} not found.");
        }
        EnqueueNewMessageEmail(firstMessage.MessageId);

        logger.LogInformation(
            "Conversation {ConversationId} started by user {SenderId} with recipient {RecipientId}.",
            conversation.ConversationId, senderId, dto.RecipientUserId);

        return conversation.ConversationId;
    }

    public async Task<MessageDto> SendMessageAsync(int conversationId, string messageHtml)
    {
        int senderId = RequireAuthenticatedUser();

        // Validate body.
        List<string> errors = MessagingValidations.ValidateMessageBody(messageHtml);
        if (errors.Count > 0)
            throw new MessagingValidationException(errors);

        // Checked again under the lock below: here so that a refused reply is not charged.
        await RequireParticipantAsync(conversationId, senderId);
        rateLimit.EnsureAllowed(WriteActionKind.Message, senderId);

        // Sanitize-once-on-save.
        string sanitizedMessage = sanitizer.Sanitize(messageHtml);

        // Shown beside the sent message. Before the write: failing after it, this read would have the sender send it twice.
        var sender = await writeDb.Users
            .Where(u => u.Id == senderId)
            .Select(u => new { u.UserName, u.ProfilePictureRelativeUrl })
            .SingleOrDefaultAsync();

        PrivateMessage message = await WriteTransaction.RunAsync(writeDb, async () =>
        {
            // A conversation's messages are stored one after the other, each given its id and its time under the lock: a read
            // mark goes up to the newest one shown, so one stored after that with a lower id or an earlier time would be
            // marked read unseen. The sender's account first, as its deletion locks it before its conversations.
            await writeDb.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "AspNetUsers" WHERE id = {senderId} FOR KEY SHARE;
                SELECT 1 FROM conversations WHERE conversation_id = {conversationId} FOR NO KEY UPDATE
                """);

            await RequireParticipantAsync(conversationId, senderId);

            PrivateMessage stored = new()
            {
                ConversationId = conversationId,
                SenderUserId = senderId,
                MessageText = sanitizedMessage,
                DateSent = DateTime.UtcNow
            };
            // The sender's own read mark stays: their own messages never count as unread, and one from the other party that
            // came in since they opened the conversation has not been shown to them.
            writeDb.PrivateMessages.Add(stored);
            await writeDb.SaveChangesAsync();
            return stored;
        });
        EnqueueNewMessageEmail(message.MessageId);

        return new MessageDto(
            message.MessageId,
            conversationId,
            senderId,
            sender?.UserName ?? ServerMessagingReadService.DeletedUserLabel,
            sender?.ProfilePictureRelativeUrl ?? ImageDefaults.AvatarUrl,
            sanitizedMessage,
            message.DateSent,
            IsOwnMessage: true);
    }

    /// <summary>Refuses a reply to a conversation its sender is not in, as one to a conversation that is gone.</summary>
    private async Task RequireParticipantAsync(int conversationId, int userId)
    {
        if (!await writeDb.ConversationParticipants.AnyAsync(cp => cp.ConversationId == conversationId && cp.UserId == userId))
            throw new KeyNotFoundException($"Conversation {conversationId} not found.");
    }

    public async Task MarkConversationReadAsync(int conversationId, long newestMessageId)
    {
        int? viewerId = ActiveUser.UserId;
        if (viewerId is null) return;   // anonymous — no-op

        // The other party's alone, which are all that is ever unread. All of theirs up to that id were stored before it
        // was shown (SendMessageAsync's lock).
        DateTime? newestShown = await writeDb.PrivateMessages
            .Where(m => m.ConversationId == conversationId && m.SenderUserId != viewerId && m.MessageId <= newestMessageId)
            .MaxAsync(m => (DateTime?)m.DateSent);

        // Set-based: not a participant, or one whose account goes at that moment, is a no-op. Never backwards:
        // another tab may have shown more.
        await writeDb.ConversationParticipants
            .Where(cp => cp.ConversationId == conversationId && cp.UserId == viewerId
                         && (cp.LastReadTimestamp == null || cp.LastReadTimestamp < newestShown))
            .ExecuteUpdateAsync(set => set.SetProperty(cp => cp.LastReadTimestamp, newestShown));
    }

    public async Task SetArchivedAsync(int conversationId, bool archived)
    {
        int viewerId = RequireAuthenticatedUser();

        ConversationParticipant? participant = await writeDb.ConversationParticipants
            .FirstOrDefaultAsync(cp => cp.ConversationId == conversationId && cp.UserId == viewerId);

        if (participant is null)
            throw new KeyNotFoundException($"Conversation {conversationId} not found.");

        participant.IsArchived = archived;
        await writeDb.SaveChangesAsync();
    }

    public async Task SetMyNewMessageEmailEnabledAsync(bool enabled)
    {
        int userId = RequireAuthenticatedUser();

        // One column, set-based (owner ruling: Messaging owns this preference).
        int updated = await writeDb.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.EmailOnNewMessage, enabled));
        if (updated == 0)
            throw new KeyNotFoundException($"User {userId} not found.");

        logger.LogInformation(
            "User {UserId} turned new-message emails {EmailState}.", userId, enabled ? "on" : "off");
    }

    // -----------------------------------------------------------------------
    // New-message email hand-off
    // -----------------------------------------------------------------------

    /// <summary>
    /// Queues a just-committed message for new-message email (owner ruling). After the commit, so
    /// the id names a durable row. An in-memory append that cannot fail the send; a full buffer is
    /// logged and counted, never silent (layer2-services.md §"Outbound email pipeline").
    /// </summary>
    private void EnqueueNewMessageEmail(long messageId)
    {
        int dropped = emailBuffer.Enqueue([new OutboundEmailWork(OutboundEmailKind.PrivateMessage, messageId)]);
        if (dropped > 0)
        {
            logger.LogError(
                "Outbound email buffer at capacity ({MaxDepth}); dropped the new-message email for message {MessageId} without sending. The drain has stalled.",
                OutboundEmailBuffer.MaxDepth, messageId);
        }
    }

    // -----------------------------------------------------------------------
    // Gate enforcement
    // -----------------------------------------------------------------------

    /// <summary>
    /// Enforces the recipient's <see cref="SocialInteractionPermission.AllowPrivateMessages"/> gate.
    /// Throws <see cref="MessagingPermissionException"/> when the gate blocks the sender.
    /// Called only from <see cref="StartConversationAsync"/> — not re-checked on replies.
    /// </summary>
    private async Task EnforcePrivacyGateAsync(
        int recipientId,
        int senderId,
        SocialInteractionPermission gate)
    {
        switch (gate)
        {
            case SocialInteractionPermission.Public:
            case SocialInteractionPermission.UsersOnly:
                // Any authenticated user may send. (Authentication is guaranteed by
                // RequireAuthenticatedUser() already called by the caller.)
                return;

            case SocialInteractionPermission.Following:
                // Recipient must follow the sender.
                // Write-side existence check (Case 1 — constraint check, writeDb for consistency).
                bool recipientFollowsSender = await writeDb.FollowedUsers
                    .AnyAsync(f => f.UserId == recipientId && f.FollowedUserId == senderId);

                if (!recipientFollowsSender)
                    throw new MessagingPermissionException(
                        "This user only accepts messages from people they follow.");
                return;

            case SocialInteractionPermission.Nobody:
                throw new MessagingPermissionException();

            default:
                // Unknown future tier — fail closed.
                throw new MessagingPermissionException();
        }
    }
}
