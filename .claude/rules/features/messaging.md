---
paths:
  - TheCanalaveLibrary.Core/Messaging/**
  - TheCanalaveLibrary.Server/Messaging/**
  - TheCanalaveLibrary.Server/Email/**
  - TheCanalaveLibrary.Core/Notifications/**
  - TheCanalaveLibrary.Server/Notifications/**
  - TheCanalaveLibrary.Core/Lookups/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.SharedUI/Notifications/**
  - TheCanalaveLibrary.SharedUI/Messaging/**
  - TheCanalaveLibrary.Client/Messaging/**
  - TheCanalaveLibrary.Core/Identity/*User.cs
---

# Messaging

Why private-message email belongs to Messaging and not to Notifications, why messaging is never real-time, why starting a conversation is one save, and where a conversation preview's `Substring` must sit.

## Who may start a conversation

- **A member takes private messages from everyone who is signed in, only from the people they follow, or from nobody,**
  for the reason in `comments.md` on the profile's wall (chosen 2026-12-31).

## Private-message email

- **Ratify the absence in the notification catalogue — PMs never produce `Notification` rows and never take a `NotificationTypeEnum` value. Messaging owns private-message email end-to-end; the only thing shared with Notifications is the mail transport.** The email itself gets built (the audit is right that it is the highest-value email on the site); what is rejected is routing it through the notification cluster. (chosen 2026-08-07)
- It is rejected because `NotificationType` (`Core/Notifications/NotificationType.cs`) is already doing two jobs that are coextensive only by accident: it is the **FK discriminator for `Notification` rows** *and* the **catalogue of things a user can be told about and can mute**. A PM entry would be the first row where those come apart, and it would make three currently-true statements false — the `Notifications` navigation collection permanently empty for a row nothing enforces as empty, `DefaultCollapsed` meaningless (Collapsed is a panel-display concern and there is no panel row), and the enricher/presenter/cleanup sweep over the catalogue no longer safe to reason from. A tacit invariant weakened by one special case, with the exception living only in prose. (chosen 2026-08-07)
- *The governing distinction: sharing a transport is not coupling two features; sharing an identity is.* Depending on `IMailTransport` and the buffer/worker is two domains depending on a shared lower-level service — no cycle, no shared vocabulary, no invariant either can falsify. Putting a Messaging row in the Notifications catalogue is Messaging depending on another domain's identity, and it requires weakening that domain's meaning to fit. Record this as the general rule for any future `feature X wants email` question, not just this one. (chosen 2026-08-07)
- *What a `Notification` row means, restated so the boundary is checkable.* An event you may not have seen, surfaced in a feed, pruned by `NotificationCleanupWorker` at 60 days. A PM is durable correspondence with its own inbox, its own read model, and no expiry. Different things that want the same pipe. (chosen 2026-08-07)
- *Why not the notification-row shape (the option this replaces).* `MarkConversationReadAsync` (`ServerMessagingWriteService.cs:154`) stamps `LastReadTimestamp` and nothing else, so a notification-backed PM email would mail the recipient about a message they had already read, and the bell and messages badges would disagree permanently. Fixable only by syncing two read states across a domain boundary — the exact unification the doctrine forbids — plus a `RelatedEntityKind.Conversation` arm, a presenter arm, and a new Messaging→Notifications DAG edge. Note for anyone re-opening this: the create-core's `(type, source, related, unread)` dedup (`ServerNotificationWriteService.cs:425-438`) *would* have given correct anti-flood behaviour for free with `source = sender`, `related = conversationId`. That mechanism was not the problem; the identity coupling was. (chosen 2026-08-07)
- *Why not a nudge sweeper.* Rejected on product grounds: a recurring reminder about standing unread state is a workplace-tool mechanism, wrong for a community-entertainment site. It is also degenerate under D4 — a system-sourced nudge carries `related: 0`, so dedup collapses it to one unread row per user until read, meaning it either fires once (a worse notification) or needs a re-fire timer (the mechanism being rejected). The deferred send in the suppression rule above is not this: it fires once per unread run and is then silent forever. (chosen 2026-08-07)
- *The one user-visible cost, resolved at the UI layer.* Separation splits `email preferences` across two domains, and users will look in one place. The notification settings **page** renders a second section for messaging email, sourced from Messaging's own service — a page is a composition surface, not a domain artifact, and may read two sources. Standing rider: every outbound non-transactional email must appear on that page. Enforced by review, deliberately not by a shared registry — a shared registry is precisely the coupling this ruling rejects. (chosen 2026-08-07)

## SignalR permanently ruled out for private messaging

- messaging will never use SignalR — Discord already serves the real-time-chat need, and this site's private messaging is deliberately for substantive, async, long-form conversation, the same reasoning that already kept group conversations off-site. (chosen 2026-07-07)

## Conversations

- A crash between two saves was a second, undesigned producer; `StartConversationAsync` is one save, which closed it. (incident 2026-10-13: a crash between `StartConversationAsync`'s two saves could leave a conversation with no participants)
- **Where the preview `Substring` sits is measured, not stylistic — do not `simplify` it.** Write it in the **outer projection**, applied to a scalar subquery result: `…PrivateMessages.OrderByDescending(m => m.DateSent).ThenByDescending(m => m.MessageId).Select(m => m.MessageText).FirstOrDefault()!.Substring(0, N)`. Two things follow from that exact shape (`ToQueryString` + PerfBaseline + `EXPLAIN (ANALYZE, BUFFERS)` on a 400-conversation / 8.5k-message / 28 MB inbox). EF emits a **correlated `ORDER BY … LIMIT 1` subquery** (an index seek on `ix_private_messages_conversation_id_date_sent`), *not* a `ROW_NUMBER()` window over the whole `private_messages` table. Selecting multiple columns in one `FirstOrDefault` projection is what triggers the window form — splitting date and text into two scalar subqueries is what avoids it. Putting the `Substring` **inside** the `FirstOrDefault` projection pushes it into that window, where Postgres evaluates it on **every** message row before row elimination — forcing a detoast per row. Measured cost of that mistake: hydration 2.53 ms → 10.55 ms (`WindowAgg` 0.88 ms → 5.96 ms); the whole listing went from a 45 % improvement to an 88 % regression versus the pre-rework single query. This exact regression shipped once and was caught only by measuring. (incident 2026-07-26: a `Substring` inside the `FirstOrDefault` projection shipped and turned the conversation listing's improvement into an 88 % regression)
