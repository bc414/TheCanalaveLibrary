---
paths:
  - TheCanalaveLibrary.Core/Notifications/**
  - TheCanalaveLibrary.Server/Notifications/**
  - TheCanalaveLibrary.Server/Moderation/**
  - TheCanalaveLibrary.SharedUI/Notifications/**
  - TheCanalaveLibrary.Server/Groups/**
  - TheCanalaveLibrary.Server/Comments/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.Core/Discovery/**
  - TheCanalaveLibrary.Server/Discovery/**
  - TheCanalaveLibrary.Server/Email/**
  - TheCanalaveLibrary.Server/UserStoryInteractions/**
  - TheCanalaveLibrary.Core/Moderation/*IModerationWriteService.cs
  - TheCanalaveLibrary.Core/Moderation/*IReportSubmissionService.cs
  - TheCanalaveLibrary.Server/BlogPosts/*PollEditNotificationSweeper.cs
  - TheCanalaveLibrary.Server/BlogPosts/*ServerBlogPostWriteService.cs
  - TheCanalaveLibrary.Server/Chapters/*ServerChapterWriteService.cs
  - TheCanalaveLibrary.Server/Collaboration/*ServerStoryAcknowledgmentWriteService.cs
  - TheCanalaveLibrary.Server/Following/*ServerFollowingWriteService.cs
  - TheCanalaveLibrary.Server/Recommendations/*ServerRecommendationWriteService.cs
  - TheCanalaveLibrary.Server/Spotlight/*ServerSpotlightSlotAllocator.cs
  - TheCanalaveLibrary.Server/Spotlight/*SpotlightGoLiveSweeper.cs
  - TheCanalaveLibrary.Server/Stories/*ServerExternalVerificationWriteService.cs
  - TheCanalaveLibrary.Server/Stories/*ServerStoryLineageWriteService.cs
  - TheCanalaveLibrary.Server/Tags/*ServerFanonWriteService.cs
---

# Notifications

What a notification row may say and who receives it, and why.

## System/self-sourced notifications

- The invariant exists to suppress `you did this` echoes; a notification with no actor has no self to echo. (chosen 2026-08-04)
- *Two different nulls now share one column, and the row cannot tell them apart.* Disambiguate by notification **type** at display time, never by the column. `Someone banned your account` must not be reachable. (chosen 2026-08-04)
- *Guardrail — a null source is not a convenience.* Drop-self was silently protecting call sites from self-notification; null-sourcing removes that protection, so a type with a real actor must always pass it. Concretely: `ApplyAccountActionToUserAsync` (the moderator-initiated path, marked by `ReporterUserId == ModeratorUserId`) must **not** be wired to the restored receipt — drop-self would previously have suppressed it; under this ruling it would deliver, mailing moderators receipts for their own actions. (chosen 2026-08-04)
- *`RelatedEntityId` stays non-nullable; 0 remains `no related entity.`* It carries no FK, is interpreted per type, and 0 is never a valid id in this schema — NULL would buy only a second nullable dedup component and a null branch in every enricher lookup. (chosen 2026-08-04)
- **70, 80, 81, 82 carry the report id.** Globally unique across reported-entity kinds. Carrying the *reported entity* id instead would falsely collapse a report on story 5 with a report on comment 5 under one type. (chosen 2026-08-04)

## De-identify moderation notifications

- **Null-source them. The acting moderator's identity is never disclosed to the sanctioned or reporting user through a notification.** The `Report` row remains the audit ledger and keeps the real `ModeratorUserId` — accountability is preserved internally; only outward attribution is removed. Mechanism is D4's nullable source. (chosen 2026-08-04)
- *Threat model.* A user reading `ModeratorName banned your account` has a named target with a public profile, a comment surface, a PM inbox, and usually an off-site identity. Moderation here is volunteer labour and retaliation is the standard failure mode. The name buys the recipient nothing actionable — an appeal goes through a channel, not a person. (chosen 2026-08-04)
- *Suppressing it at the presenter is not a fix.* The id ships in `NotificationDto` over a WASM-reachable endpoint, so it is client-visible whether or not any UI renders it. The row must not carry it. Type-level enforcement: every `NotifyX(..., int moderatorSourceId)` on `INotificationWriteService` loses that parameter, so no future call site can reintroduce the leak. (chosen 2026-08-04)
- *Scope: all of 70–82, including the good news.* `StoryApproved` (75), `ExternalAccountVerified` (76) and `ExternalLinkVerified` (78) are de-identified too. If only sanctions were anonymous, the presence of a name would itself signal `you're fine` and its absence `you're in trouble` — the band would leak by inference. Uniformity is the mechanism, not tidiness. (chosen 2026-08-04)
- *Consequences, accepted.* A moderator can be neither thanked nor contacted through the notification — correct; appeals belong on a dedicated channel. And the notification row alone cannot answer `which moderator did this`; the `Report` join answers it. That separation is the point. (chosen 2026-08-04)

## Group fan-out RelatedEntityId

- *The general rule this establishes* (the reason the answer is not `storyId`). `RelatedEntityId` names the **single most specific entity of the event** — the node from which every other entity the display needs is reachable by FK join. If an event appears to need two entities, the pairing *is* an entity: point at the junction row, and give it a surrogate PK if it lacks one. Genuinely polymorphic targets anchor on a TPT root (`BaseComments`, `BlogPosts` — the `BlogPostDirect` precedent from WU-B2), never on a discriminator column. **A second id column is never added to `notifications`.** A type that cannot name one anchor is a type that has not been designed yet. (chosen 2026-08-07)
- Nothing structural would have stopped a widened column at two rather than three — the stop has to be a stated rule, because the cost curve is silent: each extra id column means another `KindFor` arm per type, a second `BatchLoadEntitiesAsync` pass, a ruling on whether it joins the dedup key, a NULL-semantics answer per type, and a presenter phrasing per *combination* of resolved targets (2 ids → 4 branches per arm, 3 → 8). `NotificationEnricher`'s own docstring already forbids forking its switch; a second column is that fork. (chosen 2026-08-07)

## Hidden-favorite fan-out membership

- *The principle, stated generally because D17 is one instance of it.* **A hidden favorite suppresses public-plane consequences only; it never suppresses personal-plane ones.** Spec §5.7 enumerates what the flag withholds — public profile display, the public favorite count, tree-search/Also-Favorited edges absent `AllowDiscoveryFromHiddenFavorites` — and every item on that list is something *other people* see. A type-15 notification is delivered to the favoriter and to no one else; the author never sees a recipient list, and the type's `DefaultEmailEnabled = false` means not even an outbound message is implied. Withholding it leaks nothing and buys nothing — it just gives the privacy-conscious user a worse product as the price of choosing privacy. (chosen 2026-08-07)
- *Mirror ruling, decided here to stop it being re-opened.* `NewStoryFavorite` (20 — `Someone favorited one of your stories`) is **author-plane**, so a hidden favorite must **not** fire it. That producer does not exist yet (the type is seeded, enriched, and presentable; nothing in `ServerNotificationWriteService` creates one — only `SeedGraph`), so the rule is recorded before the producer rather than discovered after. Same principle, opposite outcome; the plane, not the flag, decides. (chosen 2026-08-07)
- What the ruling supplies is the answer if that build widens membership to favoriters: it would take `IsFavorite || IsHiddenFavorite`, never the bare `IsFavorite`. (chosen 2026-08-07)

## Blog-post targets by recipient

- **`BlogPostDirect`** — the followed-content blog types (13–16) and `PollUpdated` (100), whose recipients are never the author (drop-self removes the author; 100's source is the poll owner). It drops a post the recipient could no longer open: an unpublished post of any subtype, and a profile post whose author's `ProfileVisibility` is `Private`. `UsersOnly` needs no check, because every recipient is signed in. A dropped post is a miss: no title, no link. Before the split, a notification minted while the author was visible kept showing the post's current title, and a title edited after the author went Private, beside a link that 404'd; `PollUpdated`'s copy was held title-free until it was fixed. (incident 2026-10-13: blog-post notifications kept naming a post after its author went Private, beside a link that 404'd)

## Group-comment notifications are replies-only

- A group wall has no single comment-owner and no `NotifyForNewComment` membership flag; top-level group comments generate no notification — only `CommentReply` (34) to the parent-comment author fires. (chosen 2026-07-25)

## Notification email fan-out

- **Write-behind, not inline (revised 2026-07-31; Brian-ratified).** This **supersedes** the 2026-07-06 wording, which said to `build the inline version first and measure before` adding a worker. The measurement is not needed: ~22 of the seeded types carry `DefaultEmailEnabled = true` (`Server/Data/Configurations/NotificationConfigurations.cs`), and several of those — `NewChapterOnFollowedStory`, `NewStoryFollower`, `NewStoryFavorite`, `NewStoryComment` — fan out to every follower of a story or author. Inline means N × (connect → auth → send → disconnect) inside a SignalR circuit write path. That is a known-shape latency and provider-rate-limit problem, not an open empirical question. (chosen 2026-07-31)

## UserNotificationSetting granularity

- Explicitly *not* taken: a three-state `default / on / off` control that would let a user pin a value against future default changes (see the accepted cost below). (chosen 2026-08-07)
- The general form, which is what goes in the doc: **a sparse-override row must be sparse at the granularity at which the user actually expresses preferences.** Two independently settable fields sharing one row's existence is a category error. `IDiscoveryFilterSettingsService`'s mirror-of-this-contract ([IDiscoveryFilterSettingsService.cs:33-36](TheCanalaveLibrary.Core/Discovery/IDiscoveryFilterSettingsService.cs#L33-L36)) is **correct as-is and stays row-level** — its rows carry one settable field, so row-level *is* per-field there. That is the distinction, not a second exception. (chosen 2026-08-07)
- *Accepted cost, recorded so it is not re-litigated as a defect.* Under this rule `explicitly chose the value that happens to be today's default` is stored as NULL — identical to `never chose.` A user who deliberately wants email on for a type whose default later flips to off loses it silently. That is the price of not building the three-state control, and it is the right trade at this scale: the pinning affordance costs UI, vocabulary, and test surface to serve a case that a `SiteAnnouncement` about the default change covers adequately. (chosen 2026-08-07)

## A new story by someone followed

- **A follower is told when a person they follow publishes a new story,** which is what most people follow an author for
  (typed 2026-12-24: "2 and 3 are clear things that should be made.").
- **What the settings offer is sent:** a new recommendation by a person followed, a new favorite and a new follower of
  one's story, and one's recommendation highlighted or found helpful are built like the new story, not taken off the
  settings for being unbuilt (typed 2026-12-31: "those seem like gaps in implementation").
