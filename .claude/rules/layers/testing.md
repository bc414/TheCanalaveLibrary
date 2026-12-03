---
paths:
  - TheCanalaveLibrary.Tests.Unit/**
  - TheCanalaveLibrary.Tests.Integration/**
  - TheCanalaveLibrary.Tests.RazorComponents/**
  - TheCanalaveLibrary.Tests.Smoke/**
  - TheCanalaveLibrary.SharedUI/wwwroot/js/**
  - scripts/**
---

# Testing

Which test tiers and gates exist and what was refused beside them, what a bUnit test asserts, what a seed must satisfy, how counter tests prove convergence, what the tiers cannot see, and how a fix is mutation-checked.

## The smoke tier

A fourth tier, chosen after the accessibility section below refused one for accessibility; that section's choice of bUnit and the gates over axe-core and Lighthouse stands.

- **The smoke tier loads every routable page in a real browser and checks only that it loads without an error:** in server and WebAssembly mode, on a first visit and on a cached revisit, signed out and signed in, each role-gated page under its role, with no timing assert and no check on what a page shows. (chosen 2026-11-27)

## Accessibility scope/depth

- **No fourth test tier** — extend the existing bUnit `RazorComponents` tier + add mechanical gates (`scripts/check-a11y.ps1`) instead of axe-core/Lighthouse-CI. (chosen 2026-07-31)

## What belongs in RazorComponents (bUnit)

- **The deciding criterion — silent-regression + coverage, on semantic output.** A bUnit test earns its keep when a *plausible silent regression* in the component's user-observable behavior would **not** be caught by any of: the Razor/C# compiler, another automated tier (Unit / Integration), or the `check-design-tokens.ps1` CI script — **and** the assertion is on **semantic output** (rendered text, presence/absence of an element, one-element-per-item, a computed or interpolated value, an EventCallback argument, a service-call id), **not** on style. **Why not `can you read it in the .razor?`** That older heuristic was a *leaky* proxy and it over-cut. *All* code is readable from source; we test it anyway because reading it doesn't stop it from regressing. A bare-parameter `@if` can silently invert via a refactor, a rename, or a change to a shared child component — and still compile. `Readable now` is not `safe from regression.` The criterion is whether *some mechanism* catches the regression, not whether the current source is easy to read. (incident 2026-07-18: the older `can you read it in the .razor?` heuristic over-cut bUnit tests)

## Integration test setup: seed FK parents before testing a write

- When a service writes to a table that has FK constraints, all parent rows must exist before the call. In the real application, prior user activity creates them (e.g. a reader marks a story Read It Later — creating its `UserStoryInteraction` row — before `RecordSuccessAsync` can ever consume that story's attribution row). In integration tests, that prior activity does not run. (the old example claimed that opening a story creates a USI row before an attribution write — a production path that never existed, and the reason the attribution write FK-failed in practice.) (incident 2026-09-30: the seeding example named a production path that never existed, the same false belief that left the attribution write failing its FK)
- **An inline seed must satisfy the table's CHECK constraints too** (the list is `SchemaConstraintTests.DocumentedChecks`). The one that bites most: a `Chapter` seeded with `IsPublished = true` also sets `FirstPublishedDate` (`ck_chapters_first_published_date`), as the production publish path does. Adding the constraint broke 94 tests in 12 classes that skipped it. A story seeded in a published status needs a `PublishedDate`; `SeedStoryAsync` already does this. The same goes for composite FKs: an inline `PollVote` seed sets `PollId` and the poll's `AllowMultiple` beside `PollOptionId`. A seed that sets only the option leaves `PollId` at 0 and fails 23503. A raw insert names `poll_id` and `allow_multiple`, and never `single_choice_poll_id`, which is generated (428C9). Four seeds in three classes needed this. (incident 2026-10-13: a new CHECK constraint and the poll vote's composite FK broke the inline seeds that did not satisfy them)

## Counter convergence: after a wired op, the reconciler corrects nothing

- The regression that matters for a denormalized counter is the wired path drifting away from its recompute (`layer2-services.md` §`Recalculation worker — mirror the wired formula` → `Direction of authority`). So a test that drives counter-moving wired ops **sequentially** asserts the expected value **and** convergence: run the reconciler (`UserStatRecalculator.RecalculateAllAsync` or `ContentCounterRecalculator.RecalculateAllAsync`) and assert that it corrected **0** and that the column is unchanged. A pass that corrects something means the two formulas have diverged. That is how D24's `GroupsJoined` oscillation would have been caught. (incident 2026-10-01: creating a group skipped the `GroupsJoined` increment that leaving it undid, so the wired path and its recompute disagreed and no counter test noticed)

## What the three tiers structurally can't see

- They also can't see **render modes**. bUnit renders every component with no render mode at all, so it never runs the framework's render-mode inference and cannot distinguish `renders fine statically` from `throws when the framework tries to infer a render mode.` That blind spot let a bug ship: `[PersistentState]` on two `MainLayout` chrome components made every `/Account/*` page return a raw 500 for 18 days while `NotificationBellTests` stayed green throughout. Anything whose correctness depends on *which render mode a page resolved to* belongs in **Integration**, where a real `TestAppFactory` request exercises the actual endpoint — `StaticSsrPageRenderTests` is the standing example (and `scripts/check-render-modes.ps1` catches the same class statically, before anything runs). See `layer5-wasm.md` §`Components that ALSO render on static-SSR pages`. (incident 2026-07-31: `[PersistentState]` on two layout chrome components made every `/Account/*` page a raw 500 while the bUnit tests stayed green)
- Browser JavaScript is outside the three tiers too: `sprite-fallback.js` looped on a missing sprite forever while every tier stayed green. (incident 2026-10-13: the sprite fallback script re-requested a missing sprite endlessly, unseen by every test tier)
- Nor do they see **the HTTP binding** unless a test goes through it. Integration pinned `GetListingsAsync`'s null-versus-empty restrict set at the service, while the `/query` endpoint bound an absent array key as an empty one: every unrestricted WASM listing came back empty, with every tier green, until the browser pass (`layer5-wasm.md`, the absent-array gotcha). A read whose parameters mean different things null and empty is tested through the real client service over `Factory.CreateClient()` (`StoryEndpointsTests`' `Query_*`). (incident 2026-10-13: the service tests pinned null and empty apart while the endpoint bound both as empty, so every unrestricted WASM listing came back empty)
- Once browser debugging isolates such a bug to a mechanism the Integration tier *can* express, pin it there. Precedent: the circuit-concurrency crash reproduced as `resolve two services from one scope, Task.WhenAll their reads` — `ConcurrentReadAccessTests` now guards that shape without a browser (see `layer2-services.md` §`Read-Context Concurrency: Factory Per Method`). The browser finds the bug class; the tier keeps it fixed. (incident 2026-07-01: a circuit-concurrency crash that only a browser had shown was pinned as an Integration test so it stays fixed)

## Mutation-checking a fix: restore with a fresh timestamp

- A new test is checked by reverting its fix and watching it fail. Restore the source with a fresh modification time. A copy that keeps the backup's old timestamp (`cp -p`, Python's `shutil.copy2`) looks older than the mutant's build output, so MSBuild skips that project and the next build still carries the mutant: a later batch then fails, or passes, for the wrong reason. Touch the restored files, or build with `--no-incremental`, before the next run, and always before the final green run. (incident 2026-10-13: a restored source kept its backup's old timestamp, so MSBuild skipped the rebuild and later test batches ran against the mutant)
