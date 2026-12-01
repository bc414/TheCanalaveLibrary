# Defaults: Claude's standing choices, waiting for Brian

Claude, standing: defaults Claude reasoned out and built because no ruling of Brian's covered them.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

In The Canalave Library: Brian rules on these after his hands-on pass of the running site, or in
the abstract.

next id: DF-0011

## Entries

### DF-0001 · convention · What counts as the code a full check already passed on
- default: every file git tracks or would track, as it is on disk, and the .NET SDK's version, except Markdown files and `workplan/next-id` and `workplan/order`, which no build, test or code gate reads; a file of any other kind counts as code
- why: listing what does not count makes a new kind of file count as code until someone lists it, so a wrong list costs an extra full run, never a skipped check; a test or gate that starts reading a Markdown file must take that kind off the list
- code: scripts/check.mjs
- taken: 2026-11-28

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
- default: `ServerActiveUserContext` and `WasmActiveUserContext` read every claim the same way with matching anonymous defaults, and a change to one lands on both; the only differences are the values nothing in WASM consumes, the anonymous prefs cookie and the verified-crawler flag, which stay constant there
- why: any other difference makes the prerendered and the hydrated render of the same page diverge, and nothing ties the two together but a comment on the WASM side
- code: TheCanalaveLibrary.Server/Identity/ServerActiveUserContext.cs, TheCanalaveLibrary.Client/Identity/WasmActiveUserContext.cs
- taken: 2026-12-01

### DF-0005 · convention · Which writes take the Spotlight booking lock
- default: every transaction that books a spotlight placement against block capacity or the per-story cooldown, or releases a placement's slot ahead of the story delete that cascades the placement, takes the one shared `SpotlightLocks.BookingLockSql` advisory lock first
- why: block capacity and the cooldown are count-then-insert checks no database constraint can hold, so only this lock serializes them, and nothing fails when a new writer forgets to take it
- code: TheCanalaveLibrary.Server/Spotlight/SpotlightLocks.cs, TheCanalaveLibrary.Server/Spotlight/ServerSpotlightWriteService.cs, TheCanalaveLibrary.Server/Spotlight/SpotlightPlacementRelease.cs
- taken: 2026-12-01

### DF-0006 · convention · Who holds a story's interaction bits when the interaction panel and other components show them
- default: the host that renders a `UserStoryInteractionPanel` holds the one copy of the viewer's interaction state: it updates that copy from the panel's `OnStateSaved` after every flush the server accepted, re-reads it and passes the panel the new `State` after another component writes one of the panel's bits, and every sibling that derives from those bits reads the host's copy and never latches its own copy of a bit the panel can change
- why: the panel flushes all six bits at once, so a copy kept anywhere else either shows a bit the panel has since changed or, handed back to the panel, writes the old value over a newer save, and nothing fails when a new host or sibling keeps its own copy
- code: TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor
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
