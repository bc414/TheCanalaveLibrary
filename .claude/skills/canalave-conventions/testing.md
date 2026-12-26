# Testing — All Layers

Conventions for automated tests across the project. "Tier" below refers to test kind
(unit vs. integration vs. component render) — distinct from the architecture's numbered
*Layers* (data model, services, logic, structure, style, WASM, indexes, data marts); a test tier
can exercise code from several of those layers.

## The test tiers (organized by kind, not by production project)

The fundamental axis is **does the test need a real host or DB** — not which production
project the type-under-test lives in.

| Tier | Project | What it can `new` / spin up | Targets |
|---|---|---|---|
| **Unit** | `TheCanalaveLibrary.Tests.Unit` (references Core, Server, **and** Client) | Any type constructed directly — no `WebApplicationFactory`, no Testcontainers, no `DbContext` | Pure logic: `StoryValidations`, `StoryMappers`, `StorySlug.Slugify`; host-free Server services: `ServerHtmlSanitizationService` (no deps), Core's `OptimisticSpriteReadService` (no env dep); **and** `Client{Feature}Service` HTTP impls over a canned `HttpMessageHandler` (`ClientTagServiceTests`) |
| **Integration** | `TheCanalaveLibrary.Tests.Integration` (references Server) | `WebApplicationFactory<Program>` + Testcontainers Postgres | `Server{Feature}{Read,Write}Service` impls, content-rating query filter, EF projections, unique indexes, `IImageStorageService`, `UserDeletionService`; **L5 `{Feature}Endpoints` via `Factory.CreateClient()`** (routing, binding, exception→status mapping — see `TagEndpointsTests`) |
| **RazorComponents** | `TheCanalaveLibrary.Tests.RazorComponents` (references SharedUI **and** Client) | bUnit `BunitContext` (v2 API: `Render<T>()`, re-render via `cut.Render(p => …)`, auth via `AddAuthorization()`) — renders Razor components without a real host or DB | **L3 `@code` logic only:** EventCallback invocations with correct arg values, service method calls triggered by interaction, non-trivial computed state. Not L3.5 markup structure or L4 style. |
| **Smoke** | `TheCanalaveLibrary.Tests.Smoke` (references Server) | The real `Program` on Kestrel under `WebApplicationFactory`, a Testcontainers Postgres the dev seeder fills, Google Chrome through Microsoft.Playwright | Every routable page loading without an error, in both render modes, on a first visit and a cached revisit, signed out and in, and an in-app move to a gated page by a viewer it denies; never what a page shows. A new route joins `SmokePages`, which `PageTable` enforces. Load a page with `SmokeBrowser.GotoAsync`, never `page.GotoAsync`: a load that Chrome gives up then says what Chrome logged. Never wait with `WaitForURLAsync`, `WaitForLoadStateAsync` or `WaitForNavigationAsync`: they listen in the .NET client and can miss the event; `Assertions.Expect` and locators wait in Playwright's server. |

**The placement rule is behavioral, not by production project.** If you can `new` the
type (or small fakes of its deps) and assert without a real host or DB, it is a Unit test
— even if the type lives in `TheCanalaveLibrary.Server` (sanitizer, sprite-resolver).

**One guardrail: no `DbContext` in Unit.** The Unit project references Server, so EF
types are transitively available — keep them out of Unit tests by convention. If the
test needs a `DbContext`, it needs a real Postgres container → it belongs in Integration.

**Don't mock `DbContext`/`DbSet`** to force DB-touching logic into Unit or RazorComponents.
The invariants worth protecting are Postgres-specific; mocked LINQ isn't evidence.

## Unit tests that measure process-wide state, or guard against a hang

Unit test classes run in parallel (the Integration tier's assembly-wide
`DisableTestParallelization` does not apply here). Two shapes need more than the default:
- **Process-wide measurements** (`GC.GetTotalAllocatedBytes`, anything else other classes add to
  while they run) join `[Collection(AllocationSensitiveCollection.Name)]`. That collection is
  declared with `DisableParallelization = true`, so xUnit runs it alone, after the parallel
  collections finish, and the measured delta is the test's own. Reuse the collection; don't declare
  a second one. Precedent: `ImageUploadProcessorAdvisoryTests`' ICC allocation bound.
- **Hang regressions** (a payload that loops forever if a guard is removed) run the call inside
  `Task.Run(...)` and await it through `.WaitAsync(deadline)`, so a regression fails with a
  `TimeoutException` instead of stalling the run. The deadline is a minute, however soon a healthy call
  returns, since a loaded machine keeps one waiting for seconds; assert the expected exception,
  so the timeout is never the passing outcome. Precedent: `ImageUploadProcessorAdvisoryTests`'
  BigTIFF test.
- **Span emitters.** An `ActivityListener` is process-wide too, and `ImageStorageTelemetryTests`
  asserts exactly one `ImageStorage.*` span per call. Another Unit class that calls
  `LocalImageStorageService.SaveAsync` or `DeleteAsync` while it runs breaks that count, so keep those
  calls out of other Unit classes and round-trip saves in Integration instead (the enumeration tests
  write their files directly for this reason; `EnumerateAsync` emits no span).

## Integration tests run against real Postgres — never InMemory/SQLite

The invariants this project most needs protected are **Postgres-specific EF behaviors**, not
generic LINQ:
- The `"ContentRating"` named query filter (`ReadOnlyApplicationDbContext.OnModelCreating`; the write
  context carries no filters) — whether
  it *translates to SQL* against the real provider, not just evaluates in LINQ.
- The slug unique-filtered index (`StoryConfigurations.cs`,
  `HasFilter("\"slug\" IS NOT NULL")`).
- `EFCore.NamingConventions`' snake_case translation.
- The FTS `SearchVector` generated column + GIN index (once a test needs it).
- Restrict-vs-Cascade FK conflicts (e.g. `UserDeletionService`) — only real Postgres enforces
  the constraint and can prove the manual cleanup order is correct.

EF Core's InMemory provider executes no SQL at all — a query filter "passes" there whether or
not it would ever translate against Postgres. SQLite has different filter/index/type semantics.
Either gives **false confidence on exactly the things worth testing**. Integration tests use
**`Testcontainers.PostgreSql`**: a real, ephemeral Postgres container per test run, migrated
(`Database.MigrateAsync()`, not `EnsureCreated()` —
`EnsureCreated` skips migrations entirely and would silently let a broken migration pass).

## Driving the content-rating filter: fake `IActiveUserContext`, not real auth

`ReadOnlyApplicationDbContext`'s query filters close over an injected `IActiveUserContext` (see
`content-safety.md` "Content Rating Filtering" / `identity-and-authorization.md` "Active-User
Context"). Integration tests need
to flip `ShowMatureContent`/`UserId`/role flags per-test without a real sign-in flow, cookies,
or `SecurityStampValidator`. `TestAppFactory` replaces `IActiveUserContext` with
`FakeActiveUserContext` (the settable test double).

Its re-registration of both `DbContext`s mirrors production's shapes (`layer2-services.md`
§"Read-Context Concurrency: Factory Per Method"). `ConfigureAppConfiguration` is **not** sufficient
here: `Program.cs` reads `builder.Configuration.GetConnectionString("canalavedb")` before the
`WebApplicationFactory`'s callback fires (a `WebApplicationBuilder` timing quirk), so the
in-memory override is too late. Replace the `DbContextOptions` descriptors directly
in `ConfigureServices` — that fires after the builder is fully constructed. Unlike the connection
string, the seeder reads `IConfiguration` lazily at run time, so a plain `ConfigureAppConfiguration`
in-memory override works for `DevSeed`.

## Integration test host is shared collection-wide

The whole integration suite is one serial collection (`[assembly: CollectionBehavior(
DisableTestParallelization = true)]`), so it uses **one** `TestAppFactory`, built **once per run**
and owned by `PostgresFixture` (`PostgresFixture.Factory`). `IntegrationTestBase.Factory` returns
it; no test builds its own host by default. This is what makes the tier fast — booting the real
`Program.cs` host ~730 times (once per `[Fact]`) was the dominant cost.

**Per-test isolation is Respawn's job, not the factory's.** Do not conflate "new host per test"
with "clean state per test":
- **DB rows** — reset by `PostgresFixture.ResetAsync()` (Respawn) before every test. This is the
  load-bearing isolation that licenses absolute assertions.
- **In-memory host state** — reset by `IntegrationTestBase.ResetSharedHostState()` before every
  test. A new stateful singleton: `DEFAULTS.md` DF-0010 (a missed one fails order-dependently with
  `ObjectDisposedException`).

  `ServerTagHierarchyCache` needs the reset for a reason the signal buffers don't share: most
  integration tests insert `Tag` rows directly via `ApplicationDbContext` rather than through
  `ITagWriteService`, so the cache's own write-invalidation never fires for them. Without the reset,
  a snapshot warmed by an early test would silently disable roll-up for every later test that seeds
  a fresh parent/child pair — order-dependent false negatives, not a crash, which makes it the
  quieter failure mode of the two. A test that inserts or re-parents a `Tag` row directly *after*
  already performing a filtered story read in the same method needs one more manual call —
  `Factory.Services.GetRequiredService<ServerTagHierarchyCache>().Invalidate()` — since the
  per-test reset only covers the boundary *between* tests.

- **The upload folder is NOT reset.** The shared host's `WebRootPath` (a temp folder per run,
  `TestAppFactory.WebRootPath`) accumulates every file any test uploads; Respawn resets rows only.
  A test whose result depends on *which files exist* (an enumeration, the orphan sweep, a delete
  cap) constructs its own `LocalImageStorageService` over a per-test temp root (the `TempBlobStore`
  helper in `BlobTestSupport.cs`, beside `ThrowingDeleteImageStorageService` for the storage-down
  fault) and passes it to the service under test, via
  `ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider, storage, …)` (`ImageOrphanSweeperTests`).
  A test that only checks its own uploaded path (exists, gone, 404) may use the shared host's storage.

**A test that needs its own host builds its own `TestAppFactory`** (never disposes or mutates the
shared one — that poisons the rest of the run). `WriteThrottleTests` re-registers the *real*
`ServerWriteRateLimitService` (the shared host uses the pass-through fake). A new throttled surface
adds a test there that fills the bucket and asserts the refused call's `Kind`; when the call sits
anywhere but method entry (the `RepeatRequest` exception, `security.md`), it also proves the
placement — failed validation spends nothing, and a refusal leaves no tracked mutation for the
scope's next save (`AThrottledReRequest_LeavesNoDirtyRowForTheScopesNextSave`). An edge
**concurrency** limiter is pinned by endpoint metadata (`EnableRateLimitingAttribute.PolicyName` off
`EndpointDataSource`, `ExportServiceTests`), never by racing requests — that is timing-dependent.

## What stays manual (out of scope for automated tests)

`SecurityStampValidator` timing relative to `IActiveUserContext`'s lazy resolution, and SignalR
circuit init, are genuinely host/middleware-timing concerns that a fake `IActiveUserContext`
deliberately sidesteps rather than exercises. These remain manual (or a future Playwright pass) — don't
try to force them into the integration tier by removing the fake; that would reintroduce the timing
fragility the lazy-read pattern in `ServerActiveUserContext` exists to avoid.

What the session cookie's claims say, and what a page shows by them, is not among these. It is tested in a
host of the class's own whose requests are the cookie's member's: the real `ServerActiveUserContext`, and the
cookie's scheme as the default one, with members signed in on the login page (`SavedClaimsTests.SiteHost`,
`SessionRenewalTests.SignInAsync`). Everything else keeps the fake.

## What belongs in RazorComponents (bUnit)

**The deciding criterion — silent-regression + coverage, on semantic output** — and why the older
"can you read it in the `.razor`?" heuristic was dropped: `.claude/rules/layers/testing.md`
§"What belongs in RazorComponents (bUnit)".

**Browser-pass dependency (read this before cutting anything).** The systemic net for render output
is meant to be a real-browser pass — but one achieved *autonomously* (Claude driving a browser) is
**not** human-verified coverage and must **not** be treated as a reason to drop a bUnit assertion.
Until a feature's render output is verified by a **human**, its behavior-level bUnit tests are
frequently the *only* automated guard on that output (the compiler does not see an inverted
condition or a wrong string). When in doubt, **keep** the behavior assertion.

**Test these — nothing else automatically guards them:**
- EventCallback invocations with the correct argument values (e.g. `OnRemoveVouch` fires with
  the vouched user's id — the caller must pick the right field from the DTO).
- Service method calls triggered by interaction (e.g. `FollowAsync(targetUserId)` called on
  click — the component must resolve the right id from its parameters).
- `disabled` or other state computed in `@code` from a non-trivial condition.
- **Conditional visibility and data-driven output** — an element that appears only when
  `@if(SomeCondition)`, a `@foreach` rendering one row per item, an interpolated/computed value
  ("N more", an unread count). These are *user-observable behavior*, and with the browser pass not
  yet human-verified, bUnit is their only automated net. Prefer **one behavior-level test** that
  renders with realistic params and asserts the meaningful composite, over many one-line asserts.

**Never test these:**
- **Any CSS/Tailwind class presence** — e.g. `border-(--color-action-ink)`, `bg-(--color-*)`,
  `flex-row-reverse`. bUnit does not apply CSS, so a class-string assertion is **not evidence the
  styling works** — it only checks that a substring appears in the markup. Style is owned by
  `check-design-tokens.ps1` (token correctness, in CI) and the human visual pass. This is a hard
  rule: no class-presence assertions, ever. **Not the same rule:** semantic attributes (`role=`,
  `aria-*`, `for=`/`id=`, `alt=`) are semantic *output*, not styling, and asserting their presence
  is in scope — `ChapterNavigationTests.cs` and `ModalTests` do exactly this. The
  distinguishing case is `class="sr-only"`: that's a class, and asserting its presence is still
  banned — assert the ARIA attribute it exists to satisfy instead.
- **Redundant restatements** — the inverse half of a `ShowsX` / `NoX` pair on the same bare
  parameter (keep one); the same computed attribute (`disabled="@Busy"`) asserted three times;
  a mobile test file that only re-asserts a desktop file's identical computed mappings (Layer-4
  layout deltas are the human/visual concern, not a second copy of the same `@code` test).
- **"Present" half transitively covered by the click/interaction test** (cut the presence-only assert).
- **Static-copy change-detectors** — an always-present heading or label with no condition behind
  it. Its only failure mode is an intentional copy edit, so the test detects *changes*, not *bugs*.

**Note on AngleSharp CSS selector fragility:** bUnit uses AngleSharp, which silently ignores
compound selectors when the qualifier is a hyphenated class name (`.text-danger`) or an
attribute-value filter (`[attr^='...']`) — it falls back to matching only the element-type
prefix. Use markup string assertions (`cut.Markup.Contains(...)`) or direct index access
(`cut.FindAll("button")[n]`) instead of compound CSS selectors. Prefer `[aria-label]` presence
selectors or element-type-only selectors when finding elements to click.

**BlazoredTextEditor button collision:** Components that embed `EditorView` /
`BlazoredTextEditor` have an extra risk — the editor package renders its own buttons into the same
DOM subtree (toolbar buttons with empty text, and potentially others). Both index-based (`[n]`) and
text-content-based (`First(b => b.TextContent.Trim() == "Save")`) selection can hit editor-package
buttons instead of the host component's buttons. Those editor buttons have no Blazor `@onclick`
binding, so any click test targeting them will throw `MissingEventHandlerException`, and any
attribute check (`HasAttribute("disabled")`) returns false. **Rule: any button on a component that
wraps `EditorView` MUST carry a unique `aria-label` attribute; tests find it with
`cut.Find("button[aria-label='…']")`** — this is the only collision-free selector in that subtree.
(See `CommentEditor.razor` for the pattern: `aria-label="@SaveLabel"` on the save button,
`aria-label="Cancel"` on the cancel button.)

**A late answer is tested through `AnswerDesk`**, which stands in for every service at once: it answers
each call with data made up from the result type and the ids asked for, gives the answers out one at a
time on the renderer's dispatcher, and can hold one back to give it out last. `OvertakenLoadTests` finds
every page with a route parameter itself; a page that reads a text value from its route, such as a tab,
adds its values to `TextValues`. A write, or a load a click starts, adds a line to `LateAnswerTests`; a re-read of the
same thing, or a box that an accepted save closes or clears, adds one to `LaterClickTests`.
`FirstReadTests` finds every page by itself too, with the same `TextValues`, and has each read it opens with fail
once the page is in use; a component that only a press opens has its own test there.

**A call to the browser that is lost is tested over `CircuitJSRuntime`**, which never answers it, as the
browser does. Never by having bUnit's stand-in throw a cancellation: a call given a `CancellationToken`
never ends so on a circuit, and a test that told it to passed over a page that waited for good, while a call
that is made again until it is answered never comes to an end under one.

**No component or unit test rests on how fast the machine is.**
- An event or a `cut.InvokeAsync` returns once its handler has run up to its first wait: `WaitingEvents`, which
  the compiler takes over bUnit's own methods in this namespace. An event it lacks is added there, and
  `WaitingEventsTests` fails until it is.
- A component test's wait names no time of its own: bUnit's `WaitFor…` lasts for `BunitContext.DefaultWaitTimeout`,
  a minute, which `WaitingEvents` sets, and a loop or a `SpinUntil` takes that too. A time given to `WaitForState` or
  `WaitForAssertion` does not compile.
- Steps that a component must meet within a time (a debounce, a toast's stay) are made in one turn of the
  dispatcher, `await cut.InvokeAsync(() => { … })`, since its timer's handler waits for that turn to end
  (`UserStoryInteractionPanelTests.PendingToggle_*`). A component that compares times itself takes the time as a
  parameter (`PollView.DoubleClickTime`).
- What a test looks at stays until it has seen it, as a browser call is lost from `CircuitJSRuntime.Lose` until the
  test's own `Answer`.

**Does not belong here:** full auth flows, real service calls, or anything requiring a real
server circuit (SignalR). Keep components thin (push pure logic down to Core so Unit covers it).

## Integration tests reset between every test (Respawn)

Each integration test starts from an identical known baseline — the schema produced by the
migration plus lookup-table rows seeded by EF's `OnModelCreating HasData` (status enums,
notification types, ASP.NET role rows). **No application rows survive from one test to the
next.** `PostgresFixture.ResetAsync` runs `Respawner`'s TRUNCATE between tests once it holds every
table, so it waits out any other connection's read instead of deadlocking with it; the lookup
tables listed in `TablesToIgnore` are never wiped.

Because of this reset, **every test must seed the identities and rows it needs.** Use the
helpers on `IntegrationTestBase`:
- `SeedUserAsync` — creates a GUID-suffixed user via `UserManager`, returns the new `UserId`.
  Never query by username (`"TestUser"`) or by `OrderBy(u => u.Id).Take(2)` or hardcode
  `userId: 1` — `DataSeeder`'s `TestUser`/`AdminUser` may exist in the DB but no test may rely on
  them; Respawn wipes them before each test and their IDs are non-deterministic.
- `SeedStoryAsync` — creates a minimal story, returns the new `StoryId`.
- `SeedChapterAsync(storyId, chapterNumber = 1, isPublished = true, title = null)` — inserts a bare
  chapter row (no `ChapterContent`), `FirstPublishedDate` set when published; do not add a private
  copy.
- `SeedProfileBlogPostAsync(authorId)` and `SeedSiteBlogPostAsync(authorId)` — insert a published,
  E-rated profile post or site announcement and return its `BlogPostId`; do not add a private copy.
- `SeedUserStatAsync(int userId, Action<UserStat>? configure = null)` — inserts the user's
  `UserStat` row, optionally pre-setting counters (`s => s.StoriesWritten = n`). No production path
  creates the row at registration, so every counter producer (an `ExecuteUpdateAsync`) silently
  no-ops without it. One shared helper — do not add a private copy; wrap it when a test needs a
  computed value.
- `SetProfileVisibilityAsync(userId, visibility)` and `SetAccountStatusAsync(userId, status,
  suspendedUntilUtc = null)` — set those columns on a seeded user; do not add a private copy.
- `SeedFollowAsync(followerId, followedId, receiveAlerts = true)` — inserts the `FollowedUser` row
  of one user following another; do not add a private copy.
- `SeedVouchAsync(vouchingUserId, vouchedUserId)` — inserts the `Vouch` row of one user vouching
  for another, with no vouch text; do not add a private copy.
- `FavoriteAsync(userId, storyId, hidden = false)` — inserts the user's `UserStoryInteraction` row
  favoriting the story, a hidden favorite when `hidden`; do not add a private copy.
- `RebuildMartsAsync()` — rebuilds every discovery mart through `DiscoveryMartRebuilder`; the
  hosted worker is removed in tests, so a test that reads a mart calls it after its own seeding.
- `SeedAttributionAsync(userId, storyId, recId)` — the reader's Read It Later USI row (inserted, or
  set on an existing row) plus the sources row naming the recommendation; do not add a private copy.
- `SeedRecommendationAsync(recommenderId, storyId, isHiddenGem = false, isHighlightedByAuthor =
  false)` — inserts an Approved recommendation with its detail row and returns its id (a null
  recommender is an anonymized one); call it with named arguments; do not add a private copy.
- `SeedReportAsync(type, entityId, reporterId, reportedUserId = null)` — inserts an Open report with
  the first reason by id and returns its id; no target counter moves and no submission check runs.
  Do not add a private copy; wrap it when a test needs the counter.
- `SetActiveUser(FakeActiveUserContext value)` — swaps the `IActiveUserContext` singleton
  for this test's factory.
- `ReadNullableAsync<T>(response)` — reads an endpoint's nullable JSON body, an empty 200 or `null`
  being `default`; do not add a private copy.

Because tests reset cleanly, **absolute assertions are allowed and expected**: exact counts,
ordering from empty, "must be the only row", reject-at-limit. Write the natural test — call
the service N times to reach the limit, then assert the (N+1)th call throws. No top-up logic,
no precondition-seeding-via-DB workaround.

**An ordering test pins its timestamps; it never sleeps between writes.** Two saves can land in the
same clock tick, and a `Task.Delay` only makes the tie rarer. Set the `DateCreated` (or whichever
column orders) through `ApplicationDbContext` after the writes — `NotificationServiceTests.
SetNotificationDateCreatedAsync`, `SiteAnnouncementServiceTests.SetBlogPostDateCreatedAsync`.

**The DB is shared within a single run (one container, one `PostgresFixture`)**, so tests must
still run serially. This is enforced by `[assembly: CollectionBehavior(DisableTestParallelization
= true)]` — do not remove.

## Integration test setup: seed FK parents before testing a write

When a service writes to a table that has FK constraints, all parent rows must exist before the
call; why, with its example and the false example it replaced, is in
`.claude/rules/layers/testing.md` §"Integration test setup: seed FK parents before testing a write".

**For every integration test that exercises a service write:**
1. Map every FK on the target table (check the EF configuration file for the cluster).
2. Determine whether the parent row is produced by `SeedUserAsync` / `SeedStoryAsync` /
   a prior step in the same test. If not, seed it explicitly via `ApplicationDbContext`.
3. Add a brief comment on the seed: what real-world flow creates this row and why the test
   must supply it.

Respawn wipes all rows between tests — each test is self-contained in its FK setup; nothing
can be assumed to survive from a previous test.

**An inline seed must satisfy the table's CHECK constraints too**, and the same goes for composite
FKs: the cases that bite are in `.claude/rules/layers/testing.md` (same section).

**A CHECK, FK or unique index is pinned with one raw statement.** Write the row a writer that skipped
the service would write, on its own `NpgsqlConnection`, and assert the `PostgresException`'s
`SqlState` (23514 check, 23505 unique, 23503 FK) and its exact `ConstraintName`:
`IntegrationTestBase.ExpectViolationAsync(sql, sqlState, constraintName)` does both, and its
`ExecuteAsync(sql)` runs a setup statement the same way; do not add a private copy. Add each new CHECK to
`SchemaConstraintTests`' catalog inventory, which compares `pg_constraint` (`contype = 'c'`, `conrelid
<> 0`, schema `public`) with the documented set. Then a regeneration that loses a constraint, or an
undocumented one, fails a test.

## Asserting a TPT delete left no base row: raw SQL, ids captured first

A content-parent delete that forgets its TPT children leaves **orphaned base rows** (a
`base_comments` row with no child row — `layer1-data-model.md` §"Hard-deleting a content parent").
An EF query over the base set (`db.BaseComments…`) *throws* when it materializes such a row, so a test
asserting "no orphan" through EF fails with an unreadable materialization error instead of a count.
Capture the ids before the delete and count with raw SQL, which `IntegrationTestBase.CountAsync`
runs in a fresh scope: `CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM base_comments WHERE comment_id = ANY({ids})")`.
To pin an FK's delete posture rather than the service code, delete the parent with raw SQL while a
child exists and assert the `PostgresException`: an `ON DELETE RESTRICT` refusal is `SqlState`
**23001** (`PostgresErrorCodes.RestrictViolation` — 23503 is NO ACTION's) plus the expected
`ConstraintName`. Reference: `TptHardDeleteTests`.

## Testing a check-then-act guard: interleave, don't race

A write that pre-reads a row, checks it, then writes with a conditional `WHERE` (the lifecycle and
approve/reject writes — `layer2-services.md` §"Story Lifecycle" "Guard shape") has **two** guards,
and the conditional `WHERE` is the one that matters under concurrency. Two *sequential* calls
("approve twice", "approve after withdraw") never reach it — the pre-read already sees the new state
and refuses first — so deleting the `WHERE` predicate leaves such tests green. Two *racing* calls
(`Task.WhenAll`) leave it to timing which guard fires, so they can't prove the predicate either.

To test the conditional write itself, make the competing write land **between** the read and the
write, deterministically: `InterleavingCommandInterceptor` (Integration project) runs one SQL
statement on a separate autocommit connection immediately before the first command whose text
contains a marker (`"UPDATE stories"`), or throws in its place (to prove a transaction rolls back).
Build the service under test over a context carrying it with
`InterleavingCommandInterceptor.CreateService<TService>(scope, ConnectionString, interceptor)` — every
other dependency resolves from the shared host, so it's the production service — and always assert
`interceptor.Fired`, so a marker that stops matching fails loudly instead of passing vacuously.
Precedent: `ModerationServiceTests.ApproveStoryAsync_StatusChangesBetweenReadAndWrite_*`,
`…_TrustRecordWriteFails_RollsBackTheStatusFlip`, `StoryLifecycleTests.Transition_*BetweenReadAndWrite_*`.
By default it watches only non-query commands
(`ExecuteUpdate`/`ExecuteDelete`); pass `interceptReaders: true` to also watch reader commands — a
`SaveChangesAsync` INSERT runs as one (`INSERT … RETURNING`), so a unique-index race needs it
(`ModerationIntegrityTests.ADuplicateLandingBetweenTheCheckAndTheInsert_*`). The `Task.WhenAll`
racing shape stays right for
contention a lock serializes (e.g. `SpotlightServiceTests.Redeem_TwoRacersOneOpening_ExactlyOneWins`),
where "exactly one wins" is the whole claim.

An `INSERT … ON CONFLICT DO NOTHING` upsert (`layer2-services.md` §"Check-then-act posture") is
tested the same way: the interleaved SQL inserts the competing row just before the service's own
`INSERT INTO <table>`. Pass `interceptReaders: true`, so the marker also matches the old shape (an EF
`SaveChangesAsync` insert). That makes the test fail against the pre-fix `AnyAsync`-then-`Add` code
instead of skipping it. Precedent: `CounterSymmetryTests`.
When the command to interleave before has the same text as an earlier one (the ensure-row re-read
repeats the initial load's `SELECT`), pass `fireOnMatch: 2` so the interceptor fires on the second
match. Precedent: `CounterSymmetryTests.SetState_TheEnsuredRowDeletedBeforeItsReRead_*`.

A parent looked up in the same statement as the insert (a flush's join) leaves no command to interleave
before: `WhileUncommittedAsync` holds the delete, or any other change, uncommitted while the write starts,
and commits it once the write waits on it. Precedent: `ViewCountFlushTests.ViewsOfAStoryBeingDeleted_*`.

**A service with a second dependency on the write context can't use `CreateService` as is.** It resolves
every dependency but the context from the scope, so a scoped collaborator that takes
`ApplicationDbContext` (e.g. `SpotlightPlacementRelease` under `ServerStoryWriteService`) gets the
scope's own context: its statements run on another connection, outside the transaction under test. Build
the service by hand over the intercepted context and pass the collaborator constructed over that same
context (`ActivatorUtilities.CreateInstance<T>(sp, writeDb, new Collaborator(writeDb))`), as production DI
shares the scoped one. To prove a transaction-scoped advisory lock is held at a given statement, make the
interleaved SQL a `DO` block that raises when `pg_try_advisory_lock(...)` succeeds from the second
connection. Precedent: `StoryDeletionTests.TheStoryRowIsDeleted_WhileTheSpotlightBookingLockIsHeld`.

**Proving a row lock makes a concurrent write wait.** When the interleaved write would block on the
lock under test, the interceptor's synchronous call would wait on the very transaction it interrupts.
Wrap it in a `DO` block that sets a short `lock_timeout` (`PERFORM set_config('lock_timeout', '1s', true)`)
and catches `lock_not_available`. With the lock, the write times out and the service under test goes on;
without it, the write lands, and the test fails on what that write breaks. Precedent:
`StoryDeletionTests.ACommentPostedWhileTheDeleteRuns_WaitsOnTheLockedChapter_AndTheDeleteSucceeds`.

**Simulating a lost commit acknowledgement.** A `DbTransactionInterceptor` whose
`TransactionCommittedAsync` throws a transient error once (an `NpgsqlException` wrapping an
`IOException`) lets the commit land and then tells the execution strategy it failed — what a connection
dropped after the commit looks like. It proves that the write asks how its transaction ended
instead of replaying it. Precedent: `StoryDeletionTests.ACommitWhoseAcknowledgementIsLost_IsNotReplayedIntoA404`.

**A re-entry test must not await the second call before asserting it was refused.** When a gated fake
makes a call wait (a `TaskCompletionSource` the test releases later), a second call that the guard failed
to stop waits on the same gate, so awaiting it hangs the run instead of failing the test. Start it, assert
the fake's call log, then release the gate and await both. Precedent:
`StoryEditorPageTests.WhileADeleteRuns_TheOtherWritesAreDisabled_AndNoneStarts`.

## Counter convergence: after a wired op, the reconciler corrects nothing

A test that drives counter-moving wired ops sequentially asserts the expected value and
convergence; the rule and its reason are in `.claude/rules/layers/testing.md` §"Counter
convergence: after a wired op, the reconciler corrects nothing".
- **Interleaved race tests are exempt.** Their competing row is raw SQL that skips the counter on
  purpose, and the flip-delta double count under true concurrency is accepted
  (`.claude/rules/layers/services.md` §"Check-then-act posture per family"). A reconciler pass would
  correct both by design. Such a test asserts the counter value only.
- **Seed `UserStat` rows first** (`IntegrationTestBase.SeedUserStatAsync`). `SeedUserAsync` never
  creates one, and the real-time `ExecuteUpdateAsync` silently no-ops without it, so a counter test
  that skips the seed asserts 0 == 0.
  Seed a row for every user whose counter the test reads, plus every user the op touches, so that
  `CountersCorrected == 0` is not polluted by the recalculator's own missing-row inserts. Seed it
  with the ground truth the test's direct inserts already created: a `SeedStoryAsync` story bypasses
  `CreateStoryAsync`'s `+1`, so its author's row needs `StoriesWritten` = their story count.
- Assert `UserStatRecalcResult.RowsInserted == 0` too when every user was seeded: it proves the
  convergence assertion compared real rows.

## Unit of work, partial sends, drains and tiebreaks

- **"One save" is asserted, and so is the rollback.** Resolve the `ApplicationDbContext` and the
  service from **one** scope, count `db.SavedChanges` events around the call, and assert exactly one
  (`MessagingWriteServiceTests.StartConversation_CommitsTheWholeGraphInOneSave`). Pair it with an
  `InterleavingCommandInterceptor` `failWith` on a child table's insert marker
  (`interceptReaders: true`) and assert that no parent row survives — the observable consequence the
  count only implies.
- **A mid-batch transport failure** is driven with `RecordingMailTransport.FailAfter(n, inner)`: it
  records the first `n` messages and throws `MailBatchInterruptedException(n, inner)`. Assert what was
  sent, what was restored to the buffer, and that the next flush sends the rest with no duplicate.
  `FailNextBatchWith` stays the "no progress reported" case. `Clear()` resets both.
- **A mailbox that keeps deferring** (a 4xx to its recipient) is `RecordingMailTransport.DeferUser(id)`:
  every message to that user comes back in the deferred list until `AcceptUser(id)` or `Clear()`. Key
  it by user, not by batch index, because the flusher's compose order is unordered. To put a deferral
  inside an aborted batch's processed prefix, make `FailAfter(n, …)` cover the whole batch. Assert the
  requeue and the deferral count with `OutboundEmailBuffer.DeferralsOf(item)` (an `OutboundEmailWork`),
  and loop `FlushAsync` `MaxDeferrals` times for the drop.
- **The SMTP transport itself is Unit-tested over the wire** against an in-process loopback stub
  (`SmtpMailTransportClassificationTests.StubSmtpServer`: a `TcpListener` on port 0, one connection,
  no extensions advertised, a per-recipient `RCPT TO` reply). It drives the real MailKit client with
  no host, container or database, so it stays in the Unit tier. Run each call under a deadline token
  plus `WaitAsync`, so a protocol mismatch fails instead of hanging.
- **Shutdown drains** are driven through `OutboundEmailFlusher.DrainAllAsync(budget)`, never the
  worker (it is removed from the test host, like every timer worker). To put a real notification
  past the first batch, enqueue ids no row has first (they drain as ineligible); pass an
  already-cancelled token for the expired-budget case.
- **A tiebreak test must make the tie bite without it.** Pin two rows to the same sort value, and pin
  the **newer** row first: the `UPDATE` writes a new tuple, which puts that row ahead in the heap and
  in the index's equal-key order, so a query with no unique final key returns it first (or on both
  pages). Then page with size 1 and assert distinct ids in key order
  (`NotificationServiceTests.GetNotificationsAsync_OldestUnreadFirst_TiesOnTimestamp_*`). Pinned in
  insertion order, the tie happens to come back in id order and the test passes either way.
- **The shared outbound email flusher is Unit-tested; the composers are Integration-tested.**
  `OutboundEmailFlusher` takes `IOutboundEmailComposer`s and an
  `IMailTransport`, so its routing, unroutable-kind and after-send rules run over stub composers and a
  stub transport with no host (`OutboundEmailFlusherTests`; `FakeLogger` for the Error lines). Each
  composer's eligibility query needs Postgres: `NotificationEmailFanOutTests`,
  `PrivateMessageEmailTests`.
- **A "never mailed again" test re-enqueues; it does not just flush twice.** A second flush of an
  empty buffer proves nothing. Put the already-mailed item back
  (`Buffer.Enqueue([new OutboundEmailWork(OutboundEmailKind.PrivateMessage, messageId)])`) and assert
  the flush sends 0 — that exercises the run predicate itself
  (`PrivateMessageEmailTests.AStandingUnreadState_IsNeverMailedAgain`). Assert the stamp on the
  participant row (`LastNotifiedTimestamp`), and that it stays NULL after a failed send.
- **A mutated row in an ignored table is restored in `finally`.** `notification_types` (and the other
  seeded lookup tables) is in Respawn's `TablesToIgnore`, so a test that flips a type's default
  (`ExecuteUpdateAsync`) restores it in a `finally`, or every later test inherits the change.

## Integration test helper pitfall: async methods that create a scope must `await` the call inside it

Any helper method that opens a `using IServiceScope scope` and calls a service **must be `async` and
must `await` the service call** — do not return the bare `Task<T>`:

```csharp
// WRONG — scope disposed before the query finishes streaming
private Task<ChapterReadingDto?> GetForReadingAsync(int storyId, int chapterNumber)
{
    using IServiceScope scope = _factory.Services.CreateScope();
    IChapterReadService svc = scope.ServiceProvider.GetRequiredService<IChapterReadService>();
    return svc.GetChapterForReadingAsync(storyId, chapterNumber); // scope tears down here!
}

// CORRECT
private async Task<ChapterReadingDto?> GetForReadingAsync(int storyId, int chapterNumber)
{
    using IServiceScope scope = _factory.Services.CreateScope();
    IChapterReadService svc = scope.ServiceProvider.GetRequiredService<IChapterReadService>();
    return await svc.GetChapterForReadingAsync(storyId, chapterNumber);
}
```

When the bare `Task` is returned, the C# compiler exits the method body (and therefore the `using`
block) at the `return` statement — before any `await` suspends execution and before the async
database query runs. The `IServiceScope` is disposed, which disposes the `DbContext`, which closes
the Postgres connection. Npgsql then throws `InvalidOperationException: The reader is closed` when
the deferred query eventually tries to stream results. The symptom looks like a data or type error,
not a lifetime error, which makes it easy to misdiagnose.

This applies to any async method with a `using`-scoped resource: `IServiceScope`, `HttpClient`, or
any other `IDisposable` that owns resources the async operation needs.

## What the three tiers structurally can't see

Each tier trades away some slice of runtime realism on purpose — that's what makes it fast and
deterministic. Unit has no host or `DbContext` at all. Integration runs through a real `DbContext`
scope, but one test typically drives one call path through it. RazorComponents fakes services and
never opens a real server circuit. None of the three, by design, runs a live circuit — real
component-initialization interleaving, real circuit/SignalR timing, real auth-cookie behavior stay
invisible to all three regardless of how comprehensive the suite is or how green `dotnet test`
comes back. A green suite means the tiers' own realism trade-offs held, not that every runtime
behavior was exercised.

The tiers also can't see **reachability**: a leaf or composite isn't done until a page composes it
(`.claude/rules/layers/components.md` §"What the three tiers structurally can't see"). The systemic
catch for this whole gap class is real-browser verification (`run-server/SKILL.md` "Browser-based
debugging & verification" has the mechanics).

They also can't see **render modes** or **browser JavaScript**, nor **the HTTP binding** unless a
test goes through it: what each blind spot let ship, and where its test belongs, is in
`.claude/rules/layers/testing.md` §"What the three tiers structurally can't see".

Nor do they see **the WASM runtime**. Each of the three runs on the multi-threaded runtime, where a
blocking wait on a task succeeds; the browser's single-threaded runtime throws on the same wait.
The guard and the failure behind it: `.claude/rules/layers/api-boundary.md` §"Client Service
Implementations".

A restored `[PersistentState]` value is different: bUnit *can* see it, but only when the test asks.
By default bUnit restores nothing, so components take their fetch path.
`PersistentStateTestSupport.RestoreDeclarativeStateAsync<T>` performs a full load's restore through
the framework's own supplier, with the snapshot stored under the key the framework computes. Use it
when the behavior under test depends on the restored value: what the interactive pass renders, or the
.NET 10 defect that hands the snapshot back on the next parameter set (`layer3-logic.md`
§"State Persistence"). `MessagesPageTests` has both cases, the first as a guard that the restore is
real.

When a hypothesis depends on that kind of real-circuit behavior, don't keep guessing against the
automated tiers — reach for browser-based debugging instead (`run-server/SKILL.md` "Browser-based
debugging & verification"; methodology in `canalave-conventions/debugging.md`). Once it isolates
such a bug to a mechanism the Integration tier can express, pin it there
(`.claude/rules/layers/testing.md`, same section).

## Mutation-checking a fix: restore with a fresh timestamp

A new test is checked by reverting its fix and watching it fail; how to restore the source so the
next build does not still carry the mutant: `.claude/rules/layers/testing.md` §"Mutation-checking a
fix: restore with a fresh timestamp".

## Dev-diagnostics endpoints are probes, not the regression net

`DevDiagnosticsEndpoints.cs` (`MapDevDiagnosticsEndpoints`, see `run-server/SKILL.md` "Dev
diagnostics endpoints") is for **interactive, one-off exploration** during local verification —
it's `Development`-only, and the endpoints themselves assert nothing; a human reads the JSON and
judges. The one use a test makes of them is the Smoke tier's sign-in through `/dev/wu12/login-as`. Once a behavior has an asserted test, the test is the source of truth
for that behavior — a dev endpoint can stay as a debugging convenience, but its output is not
proof of correctness on its own. Don't remove a standing dev-diagnostics endpoint or its
fixtures without checking recorded intent, as CLAUDE.md's `Surprising is not broken` says, for a
reason they were deliberately kept.

## Fixtures duplicated across tiers

- `TestImages` (Tests.Integration) / `TestImages` (Tests.Unit) — small fixture classes with identical PNG and WebP builders; each tier keeps only the builders its tests call. Collapsing requires a shared test-utility project (new csproj, solution wiring) for a few small builders. **Classification: false economy — named and rejected.**
- `FakeActiveUserContext` (Integration) / `StubActiveUserContext` (Unit) — same shape, different defaults; same shared-project economics as above. **False economy to merge.**
