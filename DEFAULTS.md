# Defaults: Claude's standing choices, waiting for Brian

Claude, standing: defaults Claude reasoned out and built because no ruling of Brian's covered them.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

In The Canalave Library: Brian rules on these after his hands-on pass of the running site, or in
the abstract.

next id: DF-0079

## Entries

### DF-0001 · convention · What counts as the code a full check already passed on
- default: every file git tracks or would track, as it is on disk, and the .NET SDK's version, except Markdown files, `workplan/next-id` and `workplan/order`, everything under `.claude/` and the run workflow's test, which no build, test tier or code gate reads; a file of any other kind counts as code, and the scripts' own tests run every time
- why: listing what does not count makes a new kind of file count as code until someone lists it, so a wrong list costs an extra full run, never a skipped check; a test or gate that starts reading one of these must take it off the list
- code: scripts/check.mjs
- taken: 2026-12-22

### DF-0002 · convention · Who applies the rating ceiling when child data is shown outside its parent page
- default: any new UI surface that composes Class-B child data (comments, arcs, TOCs, group children) outside its gated parent page applies the viewer's effective rating ceiling itself, and review checks this whenever a widget, preview or dashboard renders child content
- why: the JSON APIs serving Class-B child data are deliberately ungated by rating, so M-safety of child data is enforced only at page level and nothing fails when a new surface skips the ceiling
- code: TheCanalaveLibrary.Server/Stories/StoryVisibilityGuard.cs, TheCanalaveLibrary.Server/Groups/GroupVisibilityGuard.cs
- taken: 2026-12-01

### DF-0003 · convention · Where a development-only endpoint is mapped
- default: every development-only diagnostic route goes in `DevDiagnosticsEndpoints.cs`, mapped once inside `Program.cs`'s `IsDevelopment()` block, never in a feature's endpoints file or inline in `Program.cs`
- why: one file is the single auditable place to check what dev-only backdoors exist, and nothing fails when a route that calls a service directly is mapped outside the Development gate, where production would serve it
- code: TheCanalaveLibrary.Server/Diagnostics/DevDiagnosticsEndpoints.cs, TheCanalaveLibrary.Server/Program.cs
- taken: 2026-12-01

### DF-0004 · convention · Whether the server and WASM active-user contexts may resolve the viewer differently
- default: `ServerActiveUserContext` and `WasmActiveUserContext` read every claim the same way with matching anonymous defaults, and a change to one lands on both; the only differences are the values nothing in WASM consumes, the anonymous prefs cookie, the verified-crawler flag and a mature-content choice saved since the sign-in was read, which stay constant there
- why: any other difference makes the prerendered and the hydrated render of the same page diverge, and nothing ties the two together but a comment on the WASM side
- code: TheCanalaveLibrary.Server/Identity/ServerActiveUserContext.cs, TheCanalaveLibrary.Client/Identity/WasmActiveUserContext.cs
- taken: 2026-12-26

### DF-0005 · convention · Which writes take the Spotlight booking lock
- default: every transaction that books a spotlight placement against block capacity or the per-story cooldown, releases a placement's slot ahead of the story delete that cascades the placement, or revokes a slot takes the one shared `SpotlightLocks.BookingLockSql` advisory lock first
- why: block capacity and the cooldown are count-then-insert checks no database constraint can hold, and a slot being booked must not be revoked, so only this lock serializes them, and nothing fails when a new writer forgets to take it
- code: TheCanalaveLibrary.Server/Spotlight/SpotlightLocks.cs, TheCanalaveLibrary.Server/Spotlight/ServerSpotlightWriteService.cs, TheCanalaveLibrary.Server/Spotlight/SpotlightPlacementRelease.cs, TheCanalaveLibrary.Server/Spotlight/ServerSpotlightSlotAllocator.cs
- taken: 2026-12-24

### DF-0006 · convention · Who holds a story's interaction bits when the interaction panel and other components show them
- default: the host that renders a `UserStoryInteractionPanel` holds the one copy of the viewer's interaction state: it updates that copy from the panel's `OnStateSaved` after every flush the server accepted, re-reads it and passes the panel the new `State` after another component writes one of the panel's bits, and every sibling that derives from those bits reads the host's copy and never latches its own copy of a bit the panel can change
- why: the panel shows and reports back the state its host hands it, so a copy kept anywhere else shows a bit the panel has since changed, or, handed back to the panel, hides a newer save, and nothing fails when a new host or sibling keeps its own copy
- code: TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor
- taken: 2026-12-01

### DF-0007 · convention · Who keeps an anonymous viewer from calling a durable write whose service treats an anonymous call as a no-op
- default: a durable write whose service contract makes an anonymous call a silent no-op keeps `RequireAuthorization()` on its endpoint, since it is a write, and every caller checks for a signed-in viewer before calling it; an anonymous-tolerant endpoint (no `RequireAuthorization()`, 2xx for an anonymous caller) is reserved for buffered signal pings
- why: over HTTP the endpoint's gate answers 401 before the service runs, so the WASM client throws `SessionExpiredException` at a reader who never had a session, while the circuit and the interface's own `anonymous is ignored` contract give a new caller no sign of the check it owes
- code: TheCanalaveLibrary.Core/UserStoryInteractions/IUserStoryInteractionWriteService.cs, TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor, TheCanalaveLibrary.Core/Chapters/IReadingProgressWriteService.cs
- taken: 2026-12-01

### DF-0008 · convention · Whether the columns the signal-buffer flushes update may be indexed
- default: `user_chapter_interactions` and `daily_story_stats` keep every column their signal-buffer flushes update unindexed, so those updates stay HOT and the tables' `fillfactor = 90` page room is used; indexing one, such as `read_progress`, `last_interaction_date` or `view_count`, is a new decision that re-weighs the storage tuning
- why: an index on a hot-updated column re-imposes full index maintenance on every flush of the two highest-UPDATE tables and leaves the reserved page room wasted, and nothing fails when a configuration or a migration adds one
- code: TheCanalaveLibrary.Server/Data/Configurations/ChapterConfigurations.cs, TheCanalaveLibrary.Server/Chapters/ReadingProgressFlusher.cs, TheCanalaveLibrary.Server/Stories/ViewCountFlusher.cs, TheCanalaveLibrary.Server/Migrations/20261019210447_InitialSchema.cs
- taken: 2026-12-01

### DF-0009 · convention · Whether a user-reachable write may ship with neither a throttle bucket nor a recorded reason for having none
- default: every user-reachable write either calls `IWriteRateLimitService.EnsureAllowed` under a `WriteActionKind`, or is listed in the conventions skill's unthrottled-write enumeration (`security.md`) with the bound that actually holds, in the change that adds it
- why: a write is throttled only where its service remembers to spend a bucket, nothing fails when a new write does neither, and the enumeration is the one place where each exemption's reason is checked against the method
- code: TheCanalaveLibrary.Core/Security/IWriteRateLimitService.cs, TheCanalaveLibrary.Server/Security/ServerWriteRateLimitService.cs, .claude/skills/canalave-conventions/security.md
- taken: 2026-12-01

### DF-0010 · convention · Whether a stateful singleton in the server host is reset between integration tests
- default: every stateful singleton registered in `Program.cs` is reset in `IntegrationTestBase.ResetSharedHostState`, in the change that registers it
- why: the integration suite runs every test on one shared host, so a singleton left out carries one test's state into the next, failing tests order-dependently or passing them on stale data, and nothing in `Program.cs` shows the obligation
- code: TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.Tests.Integration/IntegrationTestBase.cs
- taken: 2026-12-01

### DF-0011 · unseen · Whether a Spotlight slot grant's notification carries the moderator who granted it
- default: `SpotlightSlotGranted` (90) keeps the granting moderator as its source, so their id and username reach the awardee through the notification API, while every surface's copy names no one
- why: the moderation-band de-identification ruling stops at types 70–82, so the source was kept pending whether a reward from a moderator is a moderation act, and only the copy was made actor-free (was roadmap row 19)
- code: TheCanalaveLibrary.Server/Notifications/ServerNotificationWriteService.cs, TheCanalaveLibrary.Server/Spotlight/ServerSpotlightSlotAllocator.cs, TheCanalaveLibrary.Server/Notifications/INotificationProducer.cs, TheCanalaveLibrary.Tests.Unit/NotificationPresenterTests.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-01

### DF-0012 · unseen · Whether a save may overwrite an edit saved after its editor loaded
- default: every edit surface (story details, chapter text, blog posts, comments) is last-write-wins: a save replaces the stored row with what its editor holds, whatever was saved to that row since the editor loaded, with no conflict check
- why: nearly every row has one editor, its author, so a conflict needs one author saving from two tabs or devices, too rare to pay for a concurrency token and a conflict screen on every edit; the cost is that the older editor's save silently drops the newer text (was worksheet D30, tracker F9 item 4)
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Comments
- taken: 2026-12-01

### DF-0013 · convention · Where the methods only server code calls live
- default: a method only server code calls in-process, such as the badge `AwardAsync` and the reads only another server service or the dev diagnostics use, stays on its shared interface and its WASM client implementation throws `NotSupportedException`, unless a service's server-only methods outnumber its reader-facing ones, as the notification-minting `Notify*` methods do, when they move to a server-only interface in Server, here `INotificationProducer`, which no client implements; no component calls either kind and no endpoint maps one
- why: a lone server-only method costs one stub, less than a second interface, at the price that a component calling one works on the circuit and throws on WASM with nothing but the client classes' comments to say so; a set that outnumbers the reader-facing methods spares a throwing client stub and a fake no-op for each and puts them out of every SharedUI and WASM component's reach at compile time; an endpoint mapped for a read no WASM component calls is surface nothing uses, and one mapped for a generation method would let any WASM caller mint notifications or badges (was worksheet D37)
- code: TheCanalaveLibrary.Server/Notifications/INotificationProducer.cs, TheCanalaveLibrary.Core/Badges/IBadgeWriteService.cs, TheCanalaveLibrary.Client/Badges/ClientBadgeWriteService.cs, TheCanalaveLibrary.Client/Chapters/ClientChapterReadService.cs, TheCanalaveLibrary.Client/Stories/ClientStoryReadService.cs, TheCanalaveLibrary.Client/Discovery/ClientTreeSearchReadService.cs, TheCanalaveLibrary.Client/Recommendations/ClientRecommendationReadService.cs, TheCanalaveLibrary.Server/Program.cs
- taken: 2026-12-07

### DF-0014 · unseen · What keeps another site from acting through a signed-in member's cookie
- default: the auth cookie's `SameSite=Lax` is the only cross-site request forgery control for the cookie-authenticated JSON API and for the upload and form endpoints that disable antiforgery; no endpoint changes data on a GET on the strength of the cookie alone, a GET that writes (the email confirmations) carrying a single-use token in its link, but for the first opening of the two-factor setup page, which stores the key it shows and touches nothing else; and the cookie is never set looser than `Lax`
- why: under `Lax` a browser sends the cookie with another site's request only on a top-level GET, so every state change is covered without a token on each API call; a GET that writes, or a looser cookie, would let any site act as the signed-in member; the setup page's key does nothing until a code made from it is sent back in a form (was worksheet D38)
- code: TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.Server/Stories/StoryEndpoints.cs, TheCanalaveLibrary.Server/Import/ContentImportEndpoints.cs, TheCanalaveLibrary.Server/Profiles/UserSettingsEndpoints.cs, TheCanalaveLibrary.Server/Identity/Pages/Manage/EnableAuthenticator.razor
- taken: 2026-12-26

### DF-0015 · convention · Which text-search configuration a full-text query over the story search vector uses
- default: every full-text match or rank over a story's search vector parses its query with the same text-search configuration the generated column is built with, `english` today, and a change of configuration changes the column and every query site in the same change
- why: the generated column and the two query sites each spell the configuration on their own and no test exercises stemming, so a site changed alone, or a new one under another configuration, silently stops matching words the column stemmed (was worksheet D28)
- code: TheCanalaveLibrary.Server/Data/Configurations/StoryConfigurations.cs, TheCanalaveLibrary.Server/Stories/StoryFilterPredicates.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- taken: 2026-12-01

### DF-0017 · unseen · Whether account deletion clears a deleted account's id from the columns that name it without a foreign key
- default: account deletion leaves the deleted account's bare user id where a polymorphic id column holds it, a `User`-type report's reported entity id and the related entity id of other members' follower, voucher and Hidden Gem notifications, and clears only the columns that reference the account by foreign key
- why: neither column ties the id to anything the account wrote, every content link being cleared, so the no-retained-mapping rule holds as written; the cost is that the old id stays in the moderation ledger for good and in those notifications until the cleanup prunes them (was tracker F19)
- code: TheCanalaveLibrary.Server/Identity/UserDeletionService.cs, TheCanalaveLibrary.Server/Moderation/ReportLedger.cs, TheCanalaveLibrary.Server/Notifications/NotificationCleanupWorker.cs, .claude/skills/canalave-conventions/cross-cutting.md
- taken: 2026-12-01

### DF-0018 · unseen · Whether an author may edit their own content after a moderator takes it down
- default: the story, chapter, comment, blog-post and recommendation edits check ownership only, so an author's edit of their own taken-down item is saved over the text the moderator took down while the takedown keeps it hidden; only a taken-down story's status is frozen, and its editor opens delete-only
- why: the takedown notice tells the author why so they can fix it, and a freeze needs a guard on every edit ahead of a reversal path; the cost is that the text a moderator acted on survives only in what its report recorded (was roadmap row 29, tracker F26, tracker F24)
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs
- taken: 2026-12-01

### DF-0019 · unseen · Which Playwright MCP tools agents may call without a permission prompt
- default: every tool of the session's two Playwright MCP servers and of the two that each browser agent type starts for itself runs without a prompt, but `browser_run_code_unsafe`, which is denied outright on all six
- why: an unattended session or agent cannot answer prompts, and that one tool runs code in the server's own process on this machine, beyond the shell deny rules; the cost is that an agent may take the browser to any site and upload any local file to it unasked
- code: .claude/settings.json, .mcp.json, .claude/agents/browser-agent.md, .claude/agents/run-browser-agent.md
- taken: 2026-12-22

### DF-0020 · convention · What marks a part of a page that failed and shows a message in its place, so the smoke tier sees it
- default: it carries a `data-error-boundary` attribute: a new boundary is a `CanalaveErrorBoundary`, a custom `ErrorContent` carries the attribute itself, and a message in the place of what a page or a part could not read is an `ErrorAlert` with `OnRetry`, which carries it too
- why: in server mode such a fault shows only there and in the server log, so the smoke tier finds it by that attribute alone, and nothing fails when a message lacks it
- code: TheCanalaveLibrary.SharedUI/Errors/CanalaveErrorBoundary.razor, TheCanalaveLibrary.SharedUI/Errors/ErrorAlert.razor, TheCanalaveLibrary.Tests.Smoke/PageLoad.cs
- taken: 2026-12-23

### DF-0021 · convention · How a read pages or sizes itself by a caller's numbers
- default: every offset-paged read pages through `Paging.Page`, naming the unique key that ends its order, and every read whose row count a caller supplies takes that count through `Paging.Size`; no read spells its own `Skip` or `Take` on a number a request sent
- why: a caller's page and size reach Postgres as OFFSET and LIMIT, which answer a negative number with a 500, an unclamped size lets one request load a whole table, and an order with ties lets offset pages skip or repeat rows; nothing fails when a new read pages on its own
- code: TheCanalaveLibrary.Server/Data/Paging.cs
- taken: 2026-12-17

### DF-0022 · convention · How an id list a request sends is bounded
- default: a whole id set the server built that a page sends back (a bookshelf tab, a profile tab, a group's or a series' stories, the chapters an arc's range was picked from) rides a JSON body, a read-only POST's or that of the write it belongs to, bounded only by the body ceiling and never cut; any other id list a read takes rides its URL's query string, bounded by Kestrel's request line at its default, and any list the circuit carries is bounded by SignalR's receive limit, raised to the body ceiling so the circuit takes what a body may; an id list a user builds in a body has a count cap of its own, which a read cuts the list to, a write refuses past with an error naming it, and every page that builds the list holds to
- why: a whole id set in the URL passed the 8 KB request line at a few hundred stories and the WASM page answered 414, while a cut drops stories silently; nothing fails when a new page sends a server-built set in a URL or a user-built list in a body without a cap
- code: TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.Server/Stories/StoryEndpoints.cs, TheCanalaveLibrary.Client/Stories/ClientStoryReadService.cs, TheCanalaveLibrary.Server/UserStoryInteractions/UserStoryInteractionEndpoints.cs, TheCanalaveLibrary.Client/UserStoryInteractions/ClientUserStoryInteractionReadService.cs, TheCanalaveLibrary.Core/Stories/StoryArcDtos.cs, TheCanalaveLibrary.Core/Discovery/StoryFilterDto.cs, TheCanalaveLibrary.Core/Stories/StoryValidations.cs, TheCanalaveLibrary.Core/Tags/SavedTagSelectionValidations.cs, TheCanalaveLibrary.Tests.Integration/RequestBodyLimitsTests.cs
- taken: 2026-12-22

### DF-0023 · convention · Who passes a chapter change between the story editor's panels that each hold the chapter list
- default: `StoryEditorPage` is the one place a chapter change made in one of its panels reaches the others: every write in a panel that adds, deletes or renumbers the story's chapters raises a callback to the page once it completes, and the page reloads every other panel that holds the chapter list or the arc ranges
- why: the chapter manager, the arcs panel and the import each load their own list, so a write that skips the page leaves the others on numbers the server has shifted, where an arc saved or a chapter moved from them is refused, and nothing fails when a new chapter write or panel skips it
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterManagerPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor
- taken: 2026-12-17

### DF-0024 · convention · Where a moderator's typed text travels in a request
- default: every moderator write that carries text the moderator typed, a reason or notes, sends it as the request's JSON body, never in the URL's path or query string; ids, enums, flags and dates may ride the query
- why: proxies and access logs record a URL and not a body, and such text can name a member or quote reported content; nothing fails when a new endpoint binds a bare string, which minimal APIs take from the query by default
- code: TheCanalaveLibrary.Server/Moderation/ModerationEndpoints.cs, TheCanalaveLibrary.Server/Stories/ExternalVerificationEndpoints.cs, TheCanalaveLibrary.Client/Moderation/ClientModerationWriteService.cs, TheCanalaveLibrary.Client/Stories/ClientExternalVerificationWriteService.cs
- taken: 2026-12-17

### DF-0025 · convention · How a write answers a lookup id that does not exist
- default: every lookup id a request carries in its body, query or route, such as a report reason, a theme, an external platform, a tag type, a notification type or a discovery filter, is checked against its lookup table before the write and refused with the feature's validation exception (400) naming the field, never answered 404, a 204 that saved nothing or the foreign key's 500
- why: the foreign key keeps the data whole but answers a hand-made request with a 500 and an Error line, while a validation error names the wrong field; each write checks for itself, so nothing fails when a new one takes a lookup id without the check
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs, TheCanalaveLibrary.Server/Stories/ServerExternalVerificationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Core/Tags/TagValidations.cs, TheCanalaveLibrary.Server/Notifications/NotificationSettingUpsert.cs, TheCanalaveLibrary.Server/Discovery/ServerDiscoveryFilterSettingsService.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-21

### DF-0026 · convention · Which shuffle the pages of one Random-sorted browse draw from
- default: a Random-sorted paged story listing orders by the `RandomSeed` its `StoryFilterDto` drew when the browse began; a page turn derives its filter from the current one with `with`, and only a new browse (an Apply, a tab or mode change) builds a fresh `StoryFilterDto`, whose initializer draws a new seed; the server holds no browse state
- why: a page turn that builds a fresh filter, from URL or snapshot state or any round-trip that drops the seed, reshuffles and repeats and skips stories with no error, and no test covers a page's page turn
- code: TheCanalaveLibrary.Core/Discovery/StoryFilterDto.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.SharedUI/Bookshelves/BookshelvesPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor
- taken: 2026-12-21

### DF-0027 · convention · How an endpoint redirects to a return address a request sent
- default: every `LocalRedirect` to an address a request carries, in a form field or the query, takes it through `ContentGateEndpoints.Sanitize`, which sends home any address the redirect would refuse; no endpoint hands such an address to `LocalRedirect` as it came
- why: `LocalRedirect` throws on an address its local check refuses and Kestrel on a `Location` outside ASCII, so a hand-made address answers 500; nothing fails when a new endpoint redirects to a raw return address, as the consent routes and sign-out each did
- code: TheCanalaveLibrary.Server/ContentGate/ContentGateEndpoints.cs, TheCanalaveLibrary.Server/Identity/IdentityComponentsEndpointRouteBuilderExtensions.cs
- taken: 2026-12-21

### DF-0028 · convention · Which writes lock the story before they change its chapter numbers or an arc's range
- default: every transaction that reads a story's chapter numbers and then writes some, an arc's range included, locks the story's row (`FOR NO KEY UPDATE`) before that read, as the chapter create, move and delete and the arc saves do through `LockChapterNumbersAsync`
- why: a write that read its numbers before another's renumbering committed puts the old order back, which the unique index does not refuse, or stores an arc over other chapters, and nothing fails when a new writer forgets the lock
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryArcWriteService.cs
- taken: 2026-12-22

### DF-0029 · convention · How a write answers text longer than its column
- default: text a caller sends that would be stored past its column's length is refused by name, with the feature's validation exception (400) or in the account page's own form, never cut and never left to the database; where storing can lengthen the text (the sanitizer's entities, Identity's normalized email) the stored form is measured too; only text the server derives (a slug, a copy's name, a sibling report's note) is cut to fit
- why: the database answers an overrun with a 500 and an Error line, and a silent cut loses what someone wrote; `TextColumnLengthTests` catches a new column but not a new write to a column it already lists
- code: TheCanalaveLibrary.Tests.Integration/TextColumnLengthTests.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Identity/StoredEmailLengthAttribute.cs
- taken: 2026-12-22

### DF-0030 · convention · What a control that saves itself sends about the values stored beside its own
- default: a click that saves itself never sends the page's old copy of what is stored beside the value the user changed: it names the change alone, and the server leaves the rest as it is stored; in an ordered list the change is the two neighbours that trade places, refused when they no longer stand so; only a form saved with a button sends every field it shows
- why: a page's copy of the values beside the clicked one is old once another tab, another component or an email's unsubscribe link has written, so sending it undoes that change, as the story buttons, the notification settings and the series and group folder moves each did, and nothing fails when a new control sends its page's copy
- code: TheCanalaveLibrary.Core/UserStoryInteractions/UserStoryInteractionStateUpdate.cs, TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor, TheCanalaveLibrary.Core/Notifications/INotificationWriteService.cs, TheCanalaveLibrary.SharedUI/Notifications/NotificationSettingsPage.razor, TheCanalaveLibrary.Core/Series/ISeriesWriteService.cs, TheCanalaveLibrary.Core/Groups/IGroupWriteService.cs
- taken: 2026-12-22

### DF-0031 · convention · What a component does with an answer that comes after it has moved on
- default: an answer is used only where what it was asked about is still shown: a load that a move, a page turn, a sort, a filter or another click can overtake stores what it read, answers not found or navigates only while no later one has begun, and never takes off the page what was saved while it was on its way; a write's answer changes the page, closes an editor or leaves the page only while what was written to is still the one shown, and closes or clears a box only while it holds what was sent and has not been opened anew, since what was typed or picked in it meanwhile is still to be sent; a rich text that the answer closes or clears, and an editor whose accepted save leaves its page, take no typing instead, from the press that saves them to the answer, or until the page has gone, and a refused save gives them back, while a form of several fields either does the same or is compared with what was sent; an answer about something else that is still on screen, a sidebar's list or a tree node's own children, is still taken; a failure that comes later than that is told where DF-0032 says a refused save is, or where the page has a place for it outside what was left, and is otherwise logged and goes no further
- why: a page's instance is reused from one entity to the next and requests do not answer in order, so an answer stored unasked puts one entity's text, marks or like on another's page, where the next save stores it, brings back a list just deleted or loses the note typed for the next row; the text of a rich text is known to the browser alone, and half a form typed on has no place once its page is left; `OvertakenLoadTests` finds only a page with a route parameter and the loads its moves start, `UncountedReadTests` of the unit tests only an answer assigned straight to a field, and `SaveHoldTests` of the unit tests a form or a text of several lines that stands in no `SaveHold`, so nothing fails when a new write, or a load a click starts that keeps its answer in a local first, skips the question, when a new box of one line is emptied whatever it holds, nor when the button of a new form that is held has no `data-saves`, which leaves its fields open for a round trip of a circuit
- code: TheCanalaveLibrary.SharedUI/Errors/CatchSiteLogging.cs, TheCanalaveLibrary.SharedUI/Controls/SaveHold.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/save-hold.js, TheCanalaveLibrary.Tests.RazorComponents/OvertakenLoadTests.cs, TheCanalaveLibrary.Tests.RazorComponents/LateAnswerTests.cs, TheCanalaveLibrary.Tests.RazorComponents/LaterClickTests.cs, TheCanalaveLibrary.Tests.RazorComponents/SaveHoldTests.cs, TheCanalaveLibrary.Tests.Unit/UncountedReadTests.cs, TheCanalaveLibrary.Tests.Unit/SaveHoldTests.cs, .claude/skills/canalave-conventions/layer3-logic.md
- taken: 2026-12-27

### DF-0032 · unseen · Whether a member who has moved on is told that a save was refused, and gets back what they typed
- default: a save refused once its dialog or panel is closed, or open for something else, is told to the member with what was not saved and why, at once or, where the panel keeps its message, when it is opened next, and so is a reply refused once its conversation has been left, while Messages is still open; what was typed there and went with it is given back with that, to copy, also where the browser handed it over too late to be sent; one refused once its page shows something else is otherwise logged, in WebAssembly to the browser's console alone, and the member is told nothing
- why: on what shows by then a refusal reads as that one's own unless it says what it is about, and a member who closed a dialog is still where they saved and goes on as if it had worked, as one who opens the next conversation is, whose reply the other person would never get; without its text a long message that an ended session refused had to be written again, and one that came too late is given back and not sent, since the member may have written it anew meanwhile; the cost is that a change the member believes saved when they left its page is not, with no word of it
- code: TheCanalaveLibrary.SharedUI/Dialogs/NoticeDialog.razor, TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.Tests.Unit/ClosedDialogTests.cs, TheCanalaveLibrary.Tests.RazorComponents/ClosedDialogTests.cs, TheCanalaveLibrary.Tests.RazorComponents/LateTextTests.cs, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionSaveDialogInner.razor, TheCanalaveLibrary.SharedUI/Moderation/ReportDialog.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor, TheCanalaveLibrary.SharedUI/Messaging/ComposeConversationModal.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionDetailPage.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor
- taken: 2026-12-27

### DF-0033 · convention · How a write answers a parent deleted between its check and its insert
- default: a write that stores a row naming a story, a chapter, a post, a comment, an account or any other row the site deletes answers one deleted after its check as the same call does once it is gone, never with the foreign key's 500: it catches that key's failure by the constraint's name, or looks for the parent again under the lock it took on it first, or, where it takes a set of them, locks those still there (`FOR KEY SHARE` or stronger) before it inserts and leaves the others out
- why: the foreign key keeps the data whole but answers with a 500 and an Error line, and takes back the rows written beside it; `ParentDeletedMidWriteTests` catches a new foreign key but not a new write through a key it already lists
- code: TheCanalaveLibrary.Tests.Integration/ParentDeletedMidWriteTests.cs, TheCanalaveLibrary.Server/Data/DbErrors.cs, TheCanalaveLibrary.Server/Stories/ServerStoryArcWriteService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterReadMarkWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-26

### DF-0034 · convention · Whether text typed in a plain text box is ever treated as HTML
- default: text typed in a plain text box never passes through the HTML sanitizer and is stored with its signs unencoded, and every surface prints it as text, never as markup (`RichTextView`, `MarkupString`) and never through a step that reads it as HTML, such as `SocialDescriptionHelper.Clean`; only rich text, written in an `EditorView` or converted by an import, is sanitized on save and rendered as markup
- why: the sanitizer stores an ampersand as an entity, which the page then shows, and drops what it takes for a tag with the text after it, while plain text rendered as markup would run whatever its author typed in every reader's browser; nothing fails when a new field or a new surface mixes the two
- code: TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Series/ServerSeriesWriteService.cs, TheCanalaveLibrary.SharedUI/Series/SeriesPage.razor, TheCanalaveLibrary.Core/Seo/SocialDescriptionHelper.cs, TheCanalaveLibrary.Tests.Integration/PlainTextFieldPageTests.cs
- taken: 2026-12-22

### DF-0035 · convention · What a page says when an action was accepted and the reload after it fails
- default: the reload has a catch of its own, apart from the action's: the page says, once, that the action went through and that what it shows is out of date, with the failure's message from `ReloadMessageFor`, which never says to try again, and Sign in for an expired session; a success message of the action's own, such as a toast, comes only when the reload has worked, and where one that stays on screen has come already, the reload's says only that what is shown is out of date; it says so where it is still drawn once the accepted action has closed its panel or dialog, beside a refusal already shown there and never instead of it, and keeps what it had on screen; a reload takes away an earlier reload's message and never a refusal, since another action may have been refused while it was on its way; a result known without the reload is shown instead
- why: read as the action's refusal, a failed reload has a member post, book or add the same thing a second time; `AcceptedActionReloadTests` of the unit tests finds a write and a re-read under one catch, a re-read that clears a refusal, and a failed re-read's message written over one, but not what a catch says, where it says it, whether the action was confirmed already, a message one method hands to another, or a re-read made by a host the component calls back
- code: TheCanalaveLibrary.SharedUI/Errors/CatchSiteLogging.cs, TheCanalaveLibrary.Tests.Unit/AcceptedActionReloadTests.cs, TheCanalaveLibrary.Tests.RazorComponents/AcceptedActionReloadTests.cs, .claude/skills/canalave-conventions/logging.md
- taken: 2026-12-23

### DF-0036 · convention · What a page does when a create is stored and a step after it fails
- default: whatever follows a create, another write, a file's upload or a call to the browser, has a catch of its own, and its failure never reads as the create's refusal nor leaves the same thing to be created again unawares: the page goes on from what was stored, opening it or showing it where it was created, with the failure's message, or says that it went through; a failure that changes nothing the user sees, such as a draft backup left on the device, is only logged; a second step the first has no use without, as a fanon tag made for its link, is stored by the server in one save with it, so that a refusal leaves neither
- why: read as the create's refusal, it has a member create, post or send the same thing a second time; `AcceptedActionReloadTests` of the unit tests finds a later step under the create's catch, by the names the site gives its creates, but not a second create, one repeated in a loop, or what the later step's own catch leaves on the page
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Drafts/DraftAutosave.razor, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, TheCanalaveLibrary.Tests.Unit/AcceptedActionReloadTests.cs
- taken: 2026-12-22

### DF-0037 · convention · When a control's refusal goes once another control has saved the same thing
- default: where two controls on a page can save the same thing, as a story's own buttons and a recommendation card's Read It Later can, a refusal of either goes as soon as the other has saved it, or, where the other tells of its saves only once it has closed (DF-0060), as soon as it has, and one that is answered only after that is logged and not shown; two controls of one component clear each other's message when pressed, and neither takes a press while the other's is on its way
- why: a control clears its message on its own press, so left alone it stays over what another has saved and reads as if it had not been; `SecondPressTests` of the unit tests finds a handler that takes a second press of its own control, not two controls that save one thing
- code: TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/ReadItLaterRecommendationCard.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.Tests.Unit/SecondPressTests.cs, TheCanalaveLibrary.Tests.RazorComponents/SecondPressTests.cs
- taken: 2026-12-24

### DF-0038 · unseen · Whether a typed email shows a stranger that it has an account with a passkey
- default: the passkey sign-in answers whoever sends an email with the ids of its account's passkeys, so a stranger can learn that the address has an account here and a passkey; an email with no account gets the empty list an empty field gets
- why: the browser needs the ids to ask for a passkey the device cannot list by itself, such as one on an older security key; registration already says when an address is taken, and the limit that requests for passkey options have of their own slows a search through many
- code: TheCanalaveLibrary.Server/Identity/IdentityComponentsEndpointRouteBuilderExtensions.cs, TheCanalaveLibrary.Server/Identity/Shared/PasskeySubmit.razor.js, TheCanalaveLibrary.Server/Program.cs
- taken: 2026-12-22

### DF-0039 · convention · What a reload after an action does with what is typed or picked on the page and not yet saved
- default: the reload stores what it was made for and never replaces what the user has typed, picked, added or removed elsewhere on the page and not yet saved: a list read again keeps a row that holds an unsaved edit, and a field the user has changed takes the stored value only once its own save is accepted, while one left alone may follow what is stored; an unsaved edit goes only where what it names is gone, now names something else or can no longer be saved, as a deleted arc's row does, every unsaved arc row once the story's chapters are renumbered, a poll's tick for an option since removed, a new folder's deleted parent, a rating the group or the story no longer allows, and in a poll's editor an option since removed and a setting that a vote has locked
- why: a page's one read brings the stored value of everything it shows, so storing all of it drops an edit without a word or has another value saved in its place, as the story editor's links and arcs, the spotlight settings, a new folder's rating and a poll's ticks each did, while an edit that can no longer be saved is refused on every press for as long as the form sends it; `AcceptedActionReloadTests` of the unit tests finds a field the component itself binds to a control, not a property bound through another object, as an arc's row and a poll's ticks are, nor what a child component edits
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/Spotlight/ModSpotlightPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollsPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.Tests.Unit/AcceptedActionReloadTests.cs, .claude/skills/canalave-conventions/error-handling.md
- taken: 2026-12-23

### DF-0040 · convention · Which writes lock an account before they decide on its status or its auto-approve standing
- default: every transaction that reads an account's status, suspension end or auto-approve standing and then writes one of them locks the account's row (`FOR NO KEY UPDATE`) before that read, as the moderator's actions do through `LockTargetUserAsync`
- why: a warning decided before another moderator's ban committed would lift the ban, and nothing fails when a new writer forgets the lock
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs
- taken: 2026-12-23

### DF-0041 · convention · Which rows keep a tag from being given another type
- default: a moderator's change of a tag's type is refused, naming what holds it, while a row rests on the type: a child tag, a fanon link's base or target, a story's character, or, for a change to character, one of a story's other tags; those rows are never changed along with the tag; a story's other tags hold no change among the types that are not character; a new kind of row that rests on a tag's type joins that check
- why: a row it is refused for would itself be wrong, a setting stored as a story's character or the reverse, a child or a linked name of another type than its parent or its target, with only its removal to put it right, while a genre made a content warning leaves the story's row right and at most has its author's next save ask for the genre the story now lacks; nothing fails when a new kind of row is left out of the check
- code: TheCanalaveLibrary.Server/Tags/ServerTagWriteService.cs, TheCanalaveLibrary.Server/Data/Configurations/TagConfigurations.cs
- taken: 2026-12-23

### DF-0042 · convention · Which writes lock a tag before they decide on its type, its parent or its deletion
- default: every transaction that stores a row resting on a tag's type or on its having no parent, such as a fanon link, a child tag or a story's character or other tag, locks the tag's row (`FOR KEY SHARE`) before it reads either, unless a fanon link already stored keeps the tag at its type, as one does for the rows an adoption changes; one that changes a tag's type or parent, or deletes the tag, locks that tag's row (`FOR UPDATE`) before it looks for the rows that name it, and the parent's only as a child being stored does (`FOR KEY SHARE`)
- why: without its lock a row is checked against a type the tag has just lost, since the change that took it found no such row, and is then stored wrong, as a child tag would be, or refused by the foreign key's 500 where the database holds the type, as it does for a fanon link and a story's rows; a delete without its lock misses a use being stored, which its foreign key answers with a 500 or, for a child tag, by clearing the child's parent; a stronger lock on the parent deadlocks with a link or a story's save that names both tags; nothing fails when a new writer forgets the lock
- code: TheCanalaveLibrary.Server/Tags/ServerTagWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs
- taken: 2026-12-23

### DF-0043 · convention · What a saved form's list does with a stored item the page never listed
- default: where someone or something other than the form's user can add to the stored list while the form is open, as the site awards a badge and another moderator adds a poll's option, the save names what the user took off, and an item it does not name stays as it is stored, after those it lists; a list only its owner adds to, such as a story's tags and links or a saved tag selection's tags, is replaced by what the form holds, as every other edit is
- why: a save that takes off whatever it does not name takes off what its user never saw, a badge just earned or a poll's option with the votes members have cast on it, and nothing fails when a new form sends only what it keeps
- code: TheCanalaveLibrary.Core/Badges/BadgeDisplayDto.cs, TheCanalaveLibrary.Server/Badges/ServerBadgeWriteService.cs, TheCanalaveLibrary.Core/BlogPosts/PollEditDto.cs, TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs
- taken: 2026-12-23

### DF-0044 · convention · How a save answers a row it changes that was deleted after it was read
- default: as the same call does once that row is gone, never with an internal error nor as if it had saved: an edit or a delete of the record itself is refused as not found, by the write context for a tracked save (`RowDeletedException`) and by its row count for an `ExecuteUpdate`, unless the call accepts work already done; a write that changes other rows beside its record goes on with those still there or gives a refusal of its own; and an edit that rebuilds the rows its record owns locks the record before it reads them, while one that only adds a row answers as DF-0033 says
- why: a write that reads such rows outside its transaction refuses, as not found, work it could still do; an edit that rebuilds them without the lock meets their foreign key or a unique index with a 500 when another edit or a delete lands first; and an `ExecuteUpdate` answers that it saved when nothing was there; no test sees a new write that does any of these
- code: TheCanalaveLibrary.Server/Data/RowDeletedException.cs, TheCanalaveLibrary.Server/Data/ApplicationDbContext.cs, TheCanalaveLibrary.Server/Data/WriteTransaction.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs, TheCanalaveLibrary.Tests.Integration/ParentDeletedMidWriteTests.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-23

### DF-0045 · convention · How a component calls the browser, which a circuit may never answer
- default: a read or a load that a press asks for is tried once, and its failure is said where the press was made, with what was typed kept, or, where the editor it was to read has left the page by then other than by its Cancel, told as DF-0032 says, with the text; what a page starts in the browser, and what `DeviceStore` reads or keeps, is made again until the browser answers, so its script does no harm when it runs twice, and a page shows what it has before it awaits one; a call that would do harm made twice, as a map's zoom would, or that only ends what is being left, is let go when lost; no call takes a `CancellationToken`
- why: a circuit loses a call when the connection drops with it on its way and ends it after a minute as a cancellation, which Blazor drops without a word, and one given a token never; `BrowserCallTests` of the unit tests finds a call made straight through `IJSRuntime`, not a press whose call is made again in silence, a script that cannot run twice, a page that shows nothing until a call is answered, or a host that can close an editor before its text has come, other than by its Cancel, and wires no `OnUnread`, and use shows these only where a circuit loses one
- code: TheCanalaveLibrary.SharedUI/BrowserCalls/BrowserCalls.cs, TheCanalaveLibrary.SharedUI/DeviceStorage/DeviceStore.cs, TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/Messaging/MessageComposer.razor, TheCanalaveLibrary.SharedUI/Comments/CommentEditor.razor, TheCanalaveLibrary.Tests.Unit/BrowserCallTests.cs, TheCanalaveLibrary.Tests.RazorComponents/LostBrowserCallTests.cs, .claude/skills/canalave-conventions/error-handling.md
- taken: 2026-12-27

### DF-0047 · convention · Who cleans a typed plain text where the write context's save does not see it as it is stored
- default: the code that handles it: a write that stores typed text without a tracked save, or in a list, calls `PlainText.Stored` on it before it validates it; and a check that compares typed text with other text, typed or stored, compares what `PlainText.Clean` makes of it, unless its service answers the unique index that refuses the repeat
- why: the write context cleans every other text it saves, and nothing fails when a new set-based write stores a mark that turns a sentence around, or when a new comparison takes a repeated name for a new one or an unchanged text for an edit
- code: TheCanalaveLibrary.Server/Data/PlainText.cs, TheCanalaveLibrary.Server/Data/ApplicationDbContext.cs, TheCanalaveLibrary.Tests.Integration/PlainTextStorageTests.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-23

### DF-0048 · convention · Which text columns keep the marks that force a direction
- default: only those that hold rich text, each named in `PlainText`; a text column that is not named there is plain, and its marks are left out as it is saved
- why: right-to-left writing in rich text sets a foreign word apart with them, the context cannot tell a rich column from a plain one, and nothing fails when a new rich column loses its marks
- code: TheCanalaveLibrary.Server/Data/PlainText.cs, TheCanalaveLibrary.Tests.Integration/PlainTextStorageTests.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-23

### DF-0049 · convention · How a write answers an enum value its type does not define
- default: a write that stores an enum a request sent refuses a value its type does not define with the feature's validation exception (400) naming the field, before it stores anything; a content reveal, a form post that sends the browser on to a page, skips the value and sends it on
- why: an enum binds from any integer, and where the write lets it through, the column's check or lookup key answers with a 500 and an Error line; `SchemaConstraintTests` fails for a new enum column that has neither, but nothing fails for a new write that skips the refusal
- code: TheCanalaveLibrary.Core/BlogPosts/BlogPostValidations.cs, TheCanalaveLibrary.Core/BlogPosts/PollEditDto.cs, TheCanalaveLibrary.Core/Chapters/ChapterValidations.cs, TheCanalaveLibrary.Core/Groups/CreateGroupDto.cs, TheCanalaveLibrary.Core/Profiles/UserSettingsValidations.cs, TheCanalaveLibrary.Core/Stories/StoryValidations.cs, TheCanalaveLibrary.Core/Tags/TagValidations.cs, TheCanalaveLibrary.Server/ContentGate/ContentRevealRecorder.cs, TheCanalaveLibrary.Server/ContentGate/ContentGateEndpoints.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Notifications/NotificationSettingUpsert.cs, TheCanalaveLibrary.Server/Spotlight/ServerSpotlightSlotAllocator.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Tests.Integration/SchemaConstraintTests.cs
- taken: 2026-12-23

### DF-0050 · convention · Which message an editor's Cancel takes away
- default: an editor's Cancel takes away the message of its own refused save and no other action's, and opening the editor anew takes it away too, also one that came after the Cancel, but for one told in a notice (DF-0032), which stays until the member closes it; a component whose message shows outside the editor therefore tells it from the others, by a place of its own or by what was refused
- why: kept, it goes on refusing a text that has been given up, and cleared with the rest it takes away a refusal of another action that nobody has read yet; `CancelledEditorTests` of the unit tests finds a Cancel that clears no message, not one that clears another action's, an editor opened under an old message, or a confirm dialog that its host keeps open with the refusal
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.Tests.Unit/CancelledEditorTests.cs, TheCanalaveLibrary.Tests.RazorComponents/CancelledEditorTests.cs, .claude/skills/canalave-conventions/error-handling.md
- taken: 2026-12-27

### DF-0051 · convention · What a page does once a refusal says that something it read is no longer so
- default: what the refusal contradicts is read again beside the refusal, whatever it is, a story's rating or a group's as much as a row of a list; and a page whose own subject turns out to be gone, or no longer the viewer's to see, says so in place, with the refusal, and offers nothing that needs it, while `NotFound()` answers only a page opened on, or moved to, what is not there
- why: left as it was read, the page offers and refuses the same action on every click, and `NotFound()` puts the Not Found page in place of the refusal, so the member never learns what became of the action; `StaleRowRefusalTests` of the unit tests finds a handler that reads again after an accepted write and not after a refused one, not one that never reads again, as a list's new name, nor a `NotFound()` after a refusal
- code: TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.Tests.Unit/StaleRowRefusalTests.cs, TheCanalaveLibrary.Tests.RazorComponents/StaleRowReloadTests.cs, .claude/skills/canalave-conventions/error-handling.md
- taken: 2026-12-23

### DF-0052 · convention · What a message that an account page passes to the next one may say
- default: a message passed on by a redirect (`RedirectToWithStatus`) never repeats text the request's address carried
- why: its cookie is sent on a visit that began on another site, as the return from an outside sign-in does, so a link anywhere could have the sign-in page show a stranger's words as the site's; nothing fails when a new message repeats a query value
- code: TheCanalaveLibrary.Server/Identity/IdentityRedirectManager.cs, TheCanalaveLibrary.Server/Identity/Pages/ExternalLogin.razor
- taken: 2026-12-23

### DF-0053 · convention · What a control shows when its write found the change already made and left what is stored as it was
- default: what is stored, never the values its own write would have given: the write answers with them, or the page reads itself again after it; where that leaves out text the user typed, reading again is not enough: the write says so, by its answer or by a refusal, and the control tells the user and keeps the text while it is open
- why: another tab or another moderator may have made the change first, with values of its own, so a control that takes every accepted write for its own shows a setting that is not stored or drops what was typed without a word, as the follow and vouch buttons and a moderator's auto-approve change did, and nothing fails when a new write of this kind answers nothing
- code: TheCanalaveLibrary.Core/Following/IFollowingWriteService.cs, TheCanalaveLibrary.Server/Following/ServerFollowingWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.SharedUI/Following/FollowButton.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor
- taken: 2026-12-23

### DF-0054 · convention · Where a first read's failure shows when something could be typed or picked while it was on its way
- default: no error boundary holds, with the part that was read, something a reader may have typed, picked or switched meanwhile: a part that loads for itself has a boundary of its own around it, and a read made beside such a thing, the page's own or a component's, is caught where it is made and said where what it read would be, with Try again, which reads it anew; once what the reader has asked for since stands there, the failure is only logged
- why: a request is given up on after 100 seconds and a connection can be lost at any time, by when the page is in use, and a boundary puts its message in place of what was typed; `FirstReadTests` of the component tests finds a page's field that such a failure takes away, not what was typed in a box a press opened, a read made for what the device keeps, or a message that offers no Try again
- code: TheCanalaveLibrary.SharedUI/Errors/ErrorAlert.razor, TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor, TheCanalaveLibrary.SharedUI/Discovery/DeepDiveTab.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.Tests.RazorComponents/FirstReadTests.cs, .claude/skills/canalave-conventions/error-handling.md
- taken: 2026-12-23

### DF-0055 · convention · Where a page keeps what it holds about one row of a list that can lose or move rows
- default: on the row, or by an id that no two of its rows share, never by the row's index; rows that may share their id are objects of their own, each its own key; what has to name rows by their place, as a story's pairings name their members, is renumbered in the code that takes a row off
- why: held by its index, it passes to the next row when one before it goes, as the characters picked for a pairing did, so that the story was saved with a pairing nobody chose; `UnkeyedRowTests` of the unit tests finds a row that keeps something of its own and has no key on its outermost element, not what the page holds about it by its index
- code: TheCanalaveLibrary.SharedUI/Stories/StoryCharacterRow.cs, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/PairingBuilder.razor, TheCanalaveLibrary.Tests.Unit/UnkeyedRowTests.cs, .claude/skills/canalave-conventions/layer3.5-structure.md
- taken: 2026-12-24

### DF-0056 · convention · Which address a link to a chapter's editor has
- default: a link to the editor of one version names that version's number, the default version's too; only a link to the chapter as a whole, such as its row in a chapter list, names none and opens whichever version is the default when it is followed
- why: an address without a number means the version that is the default by then, so an author who has made another version the default, on that page or in another tab, edits and saves that one instead of the one the link stood for; nothing fails when a new link leaves the number out
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterManagerPanel.razor, .claude/skills/canalave-conventions/layer3.5-structure.md
- taken: 2026-12-24

### DF-0057 · convention · How a page holds a long word that a person wrote
- default: a run of characters with no place to break, in text shown whole, breaks inside its own column, so neither the page nor a box on it scrolls sideways for it: words break at their line's end on the whole site, and what would stay as wide as its longest word, as an item of a flex row that does not wrap, a grid's track, a box that shrinks to its text or a table's cell does, is let go where it stands, never by a rule that lets every label break at any letter
- why: one web address in a group's description made its page nineteen times as wide as the window, while a rule that breaks every text anywhere squeezes the short label beside a long text to a few letters; `LongWordTests` of the unit tests finds such a row where the row and its text are in one file, not one spread over two files or that is a row only on a wide window, an item kept whole by `shrink-0`, a grid, a column's item, a cell or classes made in code
- code: TheCanalaveLibrary.Server/Styles/app.css, TheCanalaveLibrary.Tests.Unit/LongWordTests.cs, TheCanalaveLibrary.SharedUI/RichText/RichTextView.razor, TheCanalaveLibrary.SharedUI/Tags/TagChip.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor, .claude/skills/canalave-conventions/layer4-style.md
- taken: 2026-12-24

### DF-0058 · convention · How a write answers when a step after its commit fails
- default: as accepted: a step that follows the commit and that the answer does not wait for, a counter, a notification, a badge or a cleanup, has its failure caught and logged as a warning, and a read that only such a step needs is made under the same catch or before the write
- why: answered as a refusal, it has the caller make a stored write a second time; `PostCommitCounterTests` of the unit tests finds a counter moved by an amount outside `PostCommitCounter.MoveAsync`, but not one set to a new total, a read made after the write, or any other step
- code: TheCanalaveLibrary.Server/Data/PostCommitCounter.cs, TheCanalaveLibrary.Tests.Unit/PostCommitCounterTests.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-24

### DF-0059 · convention · What keeps a place that a link scrolls to clear of the sticky top bar
- default: a scroll margin on the place itself, sized to the bar at its tallest, as on the main content and the sections of /tags; never a scroll padding on the page
- why: the bar is sticky, so a padding on the page moves it up each time the keyboard's focus reaches a link or button of the bar; nothing fails when a new place that a link scrolls to has no margin, and its heading stops under the bar
- code: TheCanalaveLibrary.SharedUI/Layout/MainLayout.razor, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/in-page-link.js
- taken: 2026-12-24

### DF-0060 · convention · How a control tells another part of the screen, which reads for itself, what it has saved
- default: where one component holds what both show and hands it down, as a story's page holds the interaction state, the save goes to it by a callback; where each part reads for itself, as the header and a page do, or a card's Add to list and the list's page around it, the control announces the save through `SaveBroadcast` once the write is accepted, saying what is stored now, and the other part takes it up; a control that the other part would move or take off the screen for it, as that menu, announces it only once it has closed, so that the focus stays where it is and nothing typed, on its way or refused in it is lost
- why: each such part went on showing what it had read, so the header's bell counted what the notifications page had marked read, the messages badge the conversation being read, and a list's page kept a story that its own card had taken off; `SaveBroadcastTests` of the component tests holds these pairs, and nothing fails when a new control marks a notification or a conversation read, or changes a list, without announcing it
- code: TheCanalaveLibrary.SharedUI/Layout/SaveBroadcast.cs, TheCanalaveLibrary.SharedUI/Layout/MainLayout.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesNavLink.razor, TheCanalaveLibrary.SharedUI/Following/FollowButton.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.Tests.RazorComponents/SaveBroadcastTests.cs, .claude/skills/canalave-conventions/render-and-layout.md
- taken: 2026-12-27

### DF-0061 · convention · When a save that a second press would store as a new thing, have refused or do to something else takes a press again
- default: once it has been refused, never once it was accepted: a create that opens what it made stays busy until the page has gone, and one that closes its form or panel, or shows that it is done, asks for that itself; the button of a save whose refusal has the page read again what it was for, so that a second press would be accepted for something else than the first, has the mark `data-single-click`; a move in a list names the two rows its button was drawn between, never their place, where another pair stands once it is saved; a save that a second press only stores again as it is may take one
- why: the old page can still be pressed while the next one loads, and on a circuit for as long as the answer takes to reach the browser, and that press creates the same thing a second time, puts a refusal over what the first did or undoes a move; after a refusal, a double click's second one would store what the refusal tells of before anybody has read it, such as an account approved under a handle nobody has looked at or a chapter without the rating picked for it; `SecondPressTests` of the component tests holds it for the saves it lists, `SingleClickTests` of the unit tests finds a save without the mark, but not one whose press hands something on, a button of a form or a dialog whose save is its host's, nor a page that reads again by code of its own, without `refused: true`, and nothing fails when a new page takes presses again in a `finally`
- code: TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/MyListsPage.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionDetailPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupAdminRescuePanel.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Spotlight/ModSpotlightPage.razor, TheCanalaveLibrary.SharedUI/Spotlight/SpotlightRedemptionPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupBlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Discovery/SelectionAdoptButton.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/single-click.js, TheCanalaveLibrary.Tests.RazorComponents/SecondPressTests.cs, TheCanalaveLibrary.Tests.Unit/SingleClickTests.cs
- taken: 2026-12-26

### DF-0062 · convention · Where an editor's text goes when something else has been opened before the browser has handed it over
- default: to what was open when its button was pressed: a page whose address names what it edits, or that it makes something new, keeps that before it asks for the text, and a host that can open another conversation or another comment's box meanwhile gives each editor a callback that already names its own one, and any flag beside the text, or, as the dialog for a new message does, takes no change of whom the text is for until it has come
- why: on a circuit the text comes a round trip after the press, and a handler that asked only then what is open sent a private message to another person, saved one comment's text over another's and stored a post's edit as a new post; `LateTextTests` of the unit tests finds a component that reads its own parameter after the text has come, not a property that reads one, nor a host whose editor hands it the text
- code: TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Messaging/ComposeConversationModal.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupBlogPostEditorPage.razor, TheCanalaveLibrary.Tests.Unit/LateTextTests.cs, TheCanalaveLibrary.Tests.RazorComponents/LateTextTests.cs, .claude/skills/canalave-conventions/layer3.5-structure.md
- taken: 2026-12-24

### DF-0063 · convention · What a button that puts an editor's text before readers does with what its form holds and has not saved
- default: a button that publishes the text, submits it or makes it the version readers get saves the form first where the user has changed anything in it since the page loaded it or last saved it, as the form's own button does and with the same last write wins (DF-0012), and puts nothing out where that save is refused; a form nobody changed it leaves unsaved and puts out what is stored, and what the page itself changed in the form is no change; one that takes the text back from readers saves nothing
- why: a button that sends its own change alone puts out the text the author has just replaced while the editor shows the new one, and one that saves an untouched form stores an older tab's text over a newer one from another, as the chapter's Publish and `Set as default` and the story's `Submit for publication` each did both, and nothing fails when a new such button does either
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/RichText/EditorView.razor
- taken: 2026-12-24

### DF-0064 · convention · In what order a list comes back that its author puts in order, such as a story's tags, characters, pairings and links
- default: in the author's order, by a key that every read of the list names, never in the order the table gives, and by a place of its own that the save stores where the rows' ids can stand in another
- why: a read that names no order gives the rows as the last write of one of them left the table, and a save can give the ids in another order than the list's, so the main character came back third and a corrected link last, and nothing fails when a new read leaves the order out
- code: TheCanalaveLibrary.Core/Stories/StoryMappers.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionReadService.cs
- taken: 2026-12-24

### DF-0065 · convention · What a mark that takes in all of a list or a thread names
- default: it names what the page has shown, and never leaves the server to take whatever there is by then: the ids the page's list holds, or, where the page holds only a part of the list, the newest there was when it was read, and in a conversation the other party's newest message shown; what came in since stays as it is
- why: what came in between the reading and the press was stored as read though nobody had been shown it, and nothing told of it; a new mark of this kind that names only the member, the story or the conversation compiles and passes every test
- code: TheCanalaveLibrary.Core/Notifications/INotificationWriteService.cs, TheCanalaveLibrary.Core/Notifications/NotificationFeedDto.cs, TheCanalaveLibrary.Core/Chapters/IChapterReadMarkWriteService.cs, TheCanalaveLibrary.Core/Messaging/IMessagingWriteService.cs
- taken: 2026-12-24

### DF-0066 · convention · Which writes lock a poll, and a voter's account, before they decide on its votes
- default: a member's own vote, cast, changed or taken back, locks the member's account (`FOR NO KEY UPDATE`) and then the poll (`FOR SHARE`) before it reads either; an edit that changes a poll's options or settings by the votes it has, and a delete that reads the poll first, lock the poll (`FOR NO KEY UPDATE`) before that read
- why: a vote that skips the account's lock is mixed with another of the same member, one that skips the poll's is deleted uncounted with an option an edit removes, or deadlocks with the poll's delete, and the account comes first because its deletion takes it before the polls it owns; `UnlockedReplacementTests` finds a method that takes votes away and adds others without any lock, not one that only adds or that takes the wrong one
- code: TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs, TheCanalaveLibrary.Tests.Unit/UnlockedReplacementTests.cs
- taken: 2026-12-24

### DF-0067 · convention · Which content of a page may be used before the page is interactive
- default: every field and button of a page that will be interactive is held until it is, and only content shown in place of the whole page, whose forms post to an endpoint by themselves, as the mature-content gate's do, may release them; a form that posts by itself beside other controls, as a Log out does, never releases them
- why: what is typed or picked before then is lost, and a save stores the loaded values in its place; a release frees every control of the page, and `PrerenderedControlsTests` loads one page with a form and the gate, so a release on another page that has a form brings the loss back there and fails no test
- code: TheCanalaveLibrary.SharedUI/Layout/HeldControls.razor, TheCanalaveLibrary.SharedUI/Layout/MainLayout.razor, TheCanalaveLibrary.SharedUI/ContentGate/ContentGateInterstitial.razor, TheCanalaveLibrary.Tests.Integration/PrerenderedControlsTests.cs, .claude/skills/canalave-conventions/render-and-layout.md
- taken: 2026-12-25

### DF-0068 · convention · How a write answers a name or a row that another request stores after it looked for it
- default: as it does when the other came first, never with the unique key's 500: its look and its save run in one `WriteTransaction.RunAsync`, which starts the write over when a unique key refuses it, or it looks under a lock that every write to those rows takes first, or it catches the key by its name; a row that is only to be there once is stored by its statement (`ON CONFLICT`); and the look, that for the next free name among them, compares as the key does, so that the next attempt finds the row: a name stored as typed that a query looks for whatever its case is put in lower case by the database on both sides, over a unique index on the column in lower case
- why: the key keeps the data whole but answers with a 500 and an Error line, and a look that compares otherwise than its key misses the row on every attempt, or lets two names that differ only in case both be stored; `UniqueKeyTakenMidWriteTests` catches a new key but not a new write to one it already lists
- code: TheCanalaveLibrary.Server/Data/WriteTransaction.cs, TheCanalaveLibrary.Server/Data/DbErrors.cs, TheCanalaveLibrary.Server/Data/Configurations/TagConfigurations.cs, TheCanalaveLibrary.Server/Tags/ServerTagWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionWriteService.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListWriteService.cs, TheCanalaveLibrary.Server/Series/ServerSeriesWriteService.cs, TheCanalaveLibrary.Tests.Integration/UniqueKeyTakenMidWriteTests.cs, .claude/skills/canalave-conventions/layer2-services.md
- taken: 2026-12-25

### DF-0069 · convention · What a moderator's word that a member's claim is true, or an act that somebody else's setting puts a member's name on, holds for
- default: only for the claim or the setting the page showed: the request names it, as an outside account's address and handle or the setting under which a poll shows its voters' names, and its own statement or lock holds to it; where it has changed since, nothing is stored or sent and the refusal says so. The address of a story's outside link needs no naming, since another address is another row, nor does the account that link was compared with, since a link once verified stays so when its author gives another account
- why: named by its id alone, a claim is decided on as it is by then, so a moderator verified an account nobody had looked at, and a vote was stored under a name its voter had been told would not show; a new one that names only the id compiles and passes every test
- code: TheCanalaveLibrary.Core/Stories/IExternalVerificationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerExternalVerificationWriteService.cs, TheCanalaveLibrary.Core/BlogPosts/IPollWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs
- taken: 2026-12-26

### DF-0070 · convention · What keeps a second press, by a double click or by a key, off what the first one brought under the pointer or the focus: the next row, a dialog, another page
- default: in a list that stays on the screen, a row that the answer to its button, accepted or refused, takes off the list or out of its place has a `@key` that no other row there shares, or the button itself has one, and the press names the row or its id, never its index; and every press, in a row or not, does what it does on its click, never on `mousedown`
- why: an unkeyed list hands the button on to the next row, with the pointer over it and the keyboard's focus on it, so a second press published a story, verified an account nobody had looked at and adopted a tag for another story; disabling the button while the press is on its way does not stop a key held down, since on a circuit it can be enabled again, in the next row, before the browser has let the focus go; an index names another row once the first press is answered, which a circuit's browser learns a round trip later; `single-click.js` drops the second click on what the first one's answer brought there, on every page, but takes a button that is handed on for the one pressed, lets a key's press through where the button lacks the mark `data-single-click`, and hears no click on what goes away before it; of the unit tests `SingleClickTests` asks for that mark, by which a double click, and a key pressed twice or held down, counts once, on a row's button that writes, and `UnkeyedRowTests` for a key on the row of a marked button, their headers say which they pass over, and nothing finds a press answered on `mousedown`
- code: TheCanalaveLibrary.SharedUI/wwwroot/js/single-click.js, TheCanalaveLibrary.Server/Components/App.razor, TheCanalaveLibrary.SharedUI/Controls/CanalaveTypeahead.razor, TheCanalaveLibrary.Tests.Unit/SingleClickTests.cs, TheCanalaveLibrary.Tests.Unit/UnkeyedRowTests.cs, TheCanalaveLibrary.Tests.Unit/single-click.test.mjs, .claude/skills/canalave-conventions/layer3.5-structure.md
- taken: 2026-12-26

### DF-0071 · convention · Which writes lock the story before they change its rating, a version's or a default version, or change a chapter with its versions
- default: every save that changes the rating of a stored story or version, stores a chapter's first version or makes a version the default locks the story's row (`FOR NO KEY UPDATE`) before it reads the ratings it goes by; so does, before it locks the chapter or a version, every other write that changes or deletes a chapter together with versions it has, as a first publish and the deletes of a chapter and a story do; adding another version takes the chapter's lock alone, since no save can make it the default before it is stored
- why: a rating read before another save's commit leaves a default version rated above its story, whose text then stands behind the mature gate on a story rated below it, and a chapter locked before its story deadlocks with a save; `UnlockedDecisionTests` finds a rating or a default version set on a loaded row without any lock, not one that takes the wrong one or takes them in another order
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Data/TptDelete.cs, TheCanalaveLibrary.Tests.Unit/UnlockedDecisionTests.cs
- taken: 2026-12-26

### DF-0072 · convention · What a write does that changes an account setting the sign-in carries a copy of
- default: once it is committed it calls `SavedClaims.KeepAsync` for the member, whichever of the settings that `SavedClaims.ReadAsync` reads it changed: the mature-content choice, the theme, the moving sprites and any added there
- why: a save on a circuit has no response to renew the cookie in, so a write that skips the call leaves every session of the member on the old value until the framework's half-hourly stamp check, and an open circuit until its page is loaded anew; nothing fails when a new write leaves it out
- code: TheCanalaveLibrary.Server/Identity/SavedClaims.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs, TheCanalaveLibrary.Server/ContentGate/ContentGateEndpoints.cs, .claude/skills/canalave-conventions/identity-and-authorization.md
- taken: 2026-12-26

### DF-0073 · convention · What a press on a button that turns something on or off does
- default: what the button said as it was drawn, which the markup hands on with the press: a second press on it as it still stands leaves what the first one did, and no handler turns over what the component holds by the time the press comes
- why: on a circuit the browser shows an answer a round trip late, so the second of two quick clicks on Follow took the follow back without a word, and on a list's Make public it would have it private again; `OnOffButtonTests` of the unit tests finds a button that says one of two things and whose press hands on nothing that the markup has named, not a handler that is given the value or the row and turns over another, nor a button that says it by its color alone, and `SecondPressTests` of the component tests holds it for the buttons it lists
- code: TheCanalaveLibrary.SharedUI/Following/FollowButton.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationCard.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Stories/PairingBuilder.razor, TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionButton.razor, TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor, TheCanalaveLibrary.Tests.Unit/OnOffButtonTests.cs, TheCanalaveLibrary.Tests.RazorComponents/SecondPressTests.cs, .claude/skills/canalave-conventions/layer3.5-structure.md
- taken: 2026-12-26

### DF-0074 · convention · In what order a transaction locks accounts and conversations
- default: accounts come before conversations, also where a row to be stored only names the account, as a message names its sender (`FOR KEY SHARE`); and a transaction that changes several accounts or several conversations, or locks them as a change does (`FOR NO KEY UPDATE` or stronger), takes them by id
- why: a notification holds its recipients' accounts, taken by id, until it is stored, and an account's deletion holds the account and then takes its conversations by id, so a write that takes them in another order deadlocks with either; nothing fails when a new write takes them in another
- code: TheCanalaveLibrary.Server/Notifications/ServerNotificationWriteService.cs, TheCanalaveLibrary.Server/Messaging/ServerMessagingWriteService.cs, TheCanalaveLibrary.Server/Identity/UserActivityFlusher.cs, TheCanalaveLibrary.Server/Identity/UserDeletionService.cs
- taken: 2026-12-26

### DF-0075 · convention · Which presses ask before they take away something stored
- default: one that takes away what cannot be put back from the page: a text, a selection or a picture its owner made, what other members gave, a way to sign in; it asks in a dialog that says what goes, and where only some rows hold such a thing, as a vouch may hold a note, the server leaves the row until its loss is agreed to. What the page gives back goes at one press, as a vouch without a note or a link to an outside login does, and so does a credit or a lineage link, which the other member can be asked to approve again; so do the rows of a form not saved yet, and what a page keeps on the device of its view alone, such as the tree of a search
- why: a question before every removal is soon answered unread, and none before the others lost a vouch's note and a story arc at one press; nothing fails when a new button takes something away unasked
- code: TheCanalaveLibrary.SharedUI/Dialogs/ConfirmDialog.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor
- taken: 2026-12-26

### DF-0076 · convention · When a hard delete lowers the counts on members' profiles
- default: right after its commit, whoever deletes: every row that goes comes off the count of each member it stood in, as `DeletedContentCounters` does, and only what the counter ruling lets fall without code, and a counter that nothing but the daily recompute fills, waits for that recompute
- why: until then a profile counts what is gone, beside a list without it; `UncountedWriteTests` finds a method that adds or deletes a counted row and moves no count, but not one that moves only some of them
- code: TheCanalaveLibrary.Server/Profiles/DeletedContentCounters.cs, TheCanalaveLibrary.Server/Data/TptDelete.cs, TheCanalaveLibrary.Server/Identity/UserDeletionService.cs, TheCanalaveLibrary.Tests.Unit/UncountedWriteTests.cs
- taken: 2026-12-27

### DF-0077 · unseen · Whether a page is left though what is typed in its long form could not be kept on the device
- default: by a link or a step back it is, with a line in the log and no word to the member; a press that stores something and leads away without saving the form stores nothing and stays, and says why
- why: a device that refuses one backup refuses the next, so a page that waited for one would hold its author there at every link, while such a press can be made again once the form is saved; the cost is that on such a device, or on a circuit whose browser does not answer in time, what was typed and not saved goes with the page and nobody is told
- code: TheCanalaveLibrary.SharedUI/Drafts/DraftAutosave.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, .claude/skills/canalave-conventions/error-handling.md
- taken: 2026-12-27

### DF-0078 · convention · What becomes of a card whose menu is open when a read of its page would take it away
- default: the card stays until its menu closes, with what is typed there, whatever the read was made for, an action, a filter, a sort or a page turn: `StoryDeck` holds a card whose story is no longer listed, a page draws the one deck whatever a read brings, an emptied list, another sort or a failure in the stories' place, and a page that a read finds gone, as a deleted list's, stays as it was until the menu has closed; a move to another page or tab takes the card with the rest
- why: what is typed in a card's Add to list is about the story, not about the list it was found on, and an answer that comes late, or a read the page makes by itself, takes the card from under a member who pressed nothing for it; `OpenCardMenuTests` of the component tests and those it names hold the pages there are, and nothing fails when a new page draws its deck in two branches, takes an emptied one away or gives way itself
- code: TheCanalaveLibrary.SharedUI/Stories/StoryDeck.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/RelatedStoriesSection.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.Tests.RazorComponents/OpenCardMenuTests.cs, .claude/skills/canalave-conventions/layer3.5-structure.md
- taken: 2026-12-27
