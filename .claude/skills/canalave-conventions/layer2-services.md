# Layer 2 — Services

The service layer is the firewall between UI and EF Core. Interfaces and DTOs live in **Core**;
server impls in **Server**; HTTP impls in **Client**.

The layer is also defined by what it does **not** have, and these absences are decisions, not
gaps. A future session should not "add" any of these without a first-principles case: no
repository layer (the service *is* the repository boundary), no MediatR/CQRS bus, no AutoMapper
(projections are hand-written `.Select()`s — the perf and clarity win is real), no DTO
inheritance, no generic `CreateAsync` notification escape hatch, no caching outside the
four-conditions doctrine, no triggers.

## CQRS-Lite with Inheritance

Every feature cluster gets two interfaces in Core. The write interface inherits the read interface
(`IStoryWriteService : IStoryReadService` is the pattern).

Razor components inject the *narrowest* applicable interface: a story viewer injects
`IStoryReadService`; the story editor injects `IStoryWriteService`. Least-privilege at the type level.

### Registering an inherited pair: forward, never register the class twice

When one concrete class serves both interfaces (the write impl inherits the read impl), register the
class **once** and forward the other interface to it. Registering the same class against both
interfaces mints **two instances per scope** — two `ApplicationDbContext`-holding services where the
code reads as one, and any per-scope state one of them accumulates is invisible to the other.

Where the concrete class serves an interface it does *not* inherit through the read/write pair,
register the concrete class once and forward **every** interface to it — the same shape
`ServerTagHierarchyCache` uses. Two separate classes (Story, Chapter, Comment, …) keep the plain
two-line registration: there is no shared instance to preserve. A class that reaches the write context
is registered once by `AddGatedScoped<IWrite, TImpl>()`, which serves the write interface behind the
scope's `WriteGate` (§"Read-Context Concurrency: Factory Per Method"); an inherited read interface
forwards to that write interface, and an interface it does not inherit wraps the class,
`sp.GetRequiredService<WriteGate>().Wrap<I>(sp.GetRequiredService<TImpl>())`. `Program.cs` is the
reference.

- **Assembly-scanning/convention-based DI registration** in place of the explicit `AddScoped`/`Map*Endpoints` lines in the two Program.cs files: the explicit lists are load-bearing documentation (the client-registration audit, the "deliberate structural exclusions" trailing comment, per-line rationale comments) and greppable; scanning would save lines and cost that visibility. Rejected.

## Server Implementation — Compile-Time DbContext Safety

The read service's read context is private, invisible to derived classes. The write service inherits
the read service, forwards the read side to the base without storing it, and holds `writeDb` as its
only DbContext field (`ServerStoryWriteService : ServerStoryReadService` is the pattern).

Read methods can't accidentally use the write context; write methods can't accidentally hit the
read replica. Misuse requires a visible, reviewable act.

### CS9107/CS9124: shared constructor parameters in inherited primary-constructor pairs

When the read and write service use C# primary constructors and the write service passes a shared
parameter (e.g. `IActiveUserContext activeUser`) to the base constructor, the compiler emits
CS9107 ("parameter captured in the derived class is also passed to the base constructor") and
CS9124 (if the base class also captures it in both a field/property and the constructor itself).
The fix is a `protected` property on the base class initialised from the constructor parameter
(`ServerChapterReadService.ActiveUser` is the pattern); an initialiser-only property breaks the
double-capture, so the compiler sees one owner.

The rule is: **the base class owns the shared dep via its property; the derived class uses the
property, never the constructor parameter.** Referencing `activeUser.X` in the derived class body
re-triggers CS9107 because `activeUser` is now captured in two scopes.

### DbContext Registration: Plain `AddDbContext`, Never `AddNpgsqlDbContext`/Pooled

Register both DbContexts with the plain EF Core API (`Program.cs`; the read context registers a
**scoped factory**, the next section), never the `Aspire.Npgsql.EntityFrameworkCore.PostgreSQL`
package's `AddNpgsqlDbContext<T>` helper.

**Why:** `AddNpgsqlDbContext<T>` always registers via EF Core's `DbContextPool` — its settings type has
no pooling opt-out (confirmed against the package source). Pooled contexts are constructed from the
*root* service provider (instances are rented/returned across scopes, not built per-scope), so they
cannot take a Scoped constructor dependency. `ApplicationDbContext` takes `IActiveUserContext` (Scoped)
for the content-rating filter — pooling and that dependency are simply incompatible, and this also
contradicts spec §6.6's resolved "plain `AddScoped<>`, DI manages DbContext lifetime" decision (pooling
is a *stronger*, different lifetime model than "one instance per scope"). `EnableRetryOnFailure()` is
written explicitly to preserve the resilience behavior the Aspire helper used to provide for free (a
retrying-execution-strategy/manual-transaction interaction `UserDeletionService` has to account for —
retries are relied upon, not optional).

This is unrelated to the Aspire *orchestration* question (AppHost) — that's
genuinely additive/swappable dev infra; this is a composition-root lifetime choice every
DbContext-consuming service is written against, architectural in the same sense `IActiveUserContext`
is. It's also unrelated to the Postgres primary/read-replica axis: which connection string a context
points at is orthogonal to whether the .NET-side object is pooled.

### Read-Context Concurrency: Factory Per Method

**Every read-service method creates its own short-lived `ReadOnlyApplicationDbContext` from a
scoped `IDbContextFactory<ReadOnlyApplicationDbContext>` — never holds one for the service's
lifetime** (the rule and its reason: `.claude/rules/layers/services.md`, Read-context concurrency;
regression net: `Tests.Integration/ConcurrentReadAccessTests.cs`). Each method opens it with
`await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();`
(`ServerStoryReadService` is the pattern).

Why not spec §6.6's direct injection ("Why Direct DbContext Injection over IDbContextFactory"): §6.6's
claim that "with scoped registration the thread-safety concern doesn't apply" is true for
per-request scopes and false for per-circuit scopes — the app is `InteractiveServer`, so circuits
are the operative model. What §6.6 actually valued survives intact:
- **Compile-time read/write separation** — write services still hold only `writeDb`; read access
  is a method-local `await using` variable.
- **Scoped dependencies** — `ServiceLifetime.Scoped` on the factory (NOT the default Singleton)
  makes factory-created contexts resolve the circuit's scoped `IActiveUserContext` for the named
  query filters. This is the same scoped-deps constraint that rules out pooling above.

Mechanics:
- **Local name stays `readDb`** so method bodies read identically to the old pattern.
- **Expression-bodied query methods become block-bodied** — returning a bare `Task` would dispose
  the context before the query streams (same lifetime pitfall as `testing.md` §"async methods that
  create a scope must await the call inside it").
- **Private/protected helpers that query take the context as a parameter** when called inside a
  method that already opened one (`BatchLoadEntitiesAsync`, `BatchLoadTargetsAsync`), or open
  their own when standalone (`BuildFolderTreeAsync`).
- **Base/derived (CS9107):** the base read service exposes
  `protected IDbContextFactory<ReadOnlyApplicationDbContext> ReadDbFactory { get; }`; derived
  write services use it for their read-side lookups.
- **The write context stays plain `AddDbContext` (scoped), and every call that reaches it goes through
  the scope's `WriteGate`** (`Server/Data/WriteGate.cs`, which says what the gate does and why). Every
  Core interface whose server implementation reaches `ApplicationDbContext` is registered with
  `AddGatedScoped<IService, TImpl>()`, or the gate's `Wrap` for another interface of the same class
  (§"Registering an inherited pair"), and returns `Task` or `Task<T>` from every member; `WriteGateTests`
  fails otherwise. An HTTP request's scope is served ungated, so a request may mix Identity's
  `UserManager` with these services. On a circuit the gate runs a scope's calls one at a time, parallel
  loads included, which still start together on WebAssembly and in the prerender. An Integration test of
  a sequence on one circuit makes every call through **one** scope (one scope models the circuit). A
  page with more than one independent write still disables each control while another is in flight
  (`StoryEditorPage`: its immediate-commit cover calls, the save, the status change and the delete), since
  one that leaves the page by loading a document, as the delete does, aborts the other call, and the later
  of two refusals takes the earlier's place where both show in one list.
- **Set-based writes leave a call's tracked copies stale.** `ExecuteUpdateAsync` and
  `ExecuteDeleteAsync` bypass the change tracker, so within one call an entity tracked before a
  set-based write keeps its old values: a later tracking query hands back that instance (identity
  resolution never refreshes it), and re-`Add`ing a **natural-keyed** row the call deleted set-based
  throws "another instance with the same key value … is already being tracked". Within a call, detach
  what the set-based write touched, or never track it; the gate's clear ends the staleness with the call.
  A write from **another** scope (an HTTP request, another user's circuit) between a call's load and its
  save is not seen at all. A tracked save writes only the columns it changed, so what the other one set
  elsewhere stays, which is right for a write of one value and wrong for a form's (§"Command Path"); a
  full-row write (`DbContext.Update`) silently undoes the other one, so never make one
  (`FullRowWriteTests`). Which writes lock an account before they decide on its status or its
  auto-approve standing: `DEFAULTS.md`.
  **A gate that only reads another entity's values projects them; it never tracks the entity**
  (`.claude/rules/layers/services.md`, Gates project what they read).
- **Non-circuit consumers may still inject `ReadOnlyApplicationDbContext` directly** (a request scope, no
  concurrency): `AddDbContextFactory` also registers the context type itself as a scoped service.
- Component-side corollary: `Task.WhenAll` parallel loading in pages/components is *sanctioned* by
  this pattern — do not sequentialize awaits to dodge context sharing.

### Content-Rating Filtering Lives on the Read DbContext, Not in Each Service

Read services do **not** add a `.Where(s => s.Rating <= ...)` clause themselves. The ceiling is a global
EF Core named query filter on `Story` (and `GroupAudience` on `Group`, `IsTakenDown` on the takedown roots),
sourced from `IActiveUserContext` and registered in `ReadOnlyApplicationDbContext.OnModelCreating` only
(the write context is unfiltered by design). See `content-safety.md` "Content Rating
Filtering" for the principle and mechanism (model invariant vs. per-method
vigilance). A read service projecting `Story` rows gets the filter automatically; it never re-derives
it. The two cases where a service deliberately bypasses it:
1. **Mod/admin/author read paths** that must surface content regardless of rating — call
   `.IgnoreQueryFilters(["ContentRating"])` explicitly.
2. **Any write-service entity lookup by ID** — e.g. `AddStoryAsync`, `SubmitAsync` (Recommendation).
   A user should be able to recommend or add an M-rated story to a group even if their own
   `ShowMatureContent` is false. The *caller's viewer settings* must not prevent the service from
   confirming the entity exists; the downstream business rule (rating-ceiling check, "story not found"
   error) applies after the lookup. *The same principle governs clears under a hidden parent*:
   see `.claude/rules/layers/services.md`, Visibility gating: raises vs clears.

## Scalar projections on nullable FK columns — use anonymous-type, not `(int?)`

When a write service needs to read a single nullable FK column from a row (e.g. `Story.AuthorId`
to gate a counter update) and also wants to distinguish "row exists, column is null" from "row does
not exist at all", **project to an anonymous reference type**, not to `(int?)`:

```csharp
// WRONG — FirstOrDefault<int?> returns null for both "row not found" and "AuthorId IS NULL".
int? authorId = await writeDb.Stories
    .Where(s => s.StoryId == id)
    .Select(s => (int?)s.AuthorId)
    .FirstOrDefaultAsync();
if (authorId is null) throw new KeyNotFoundException(...); // fires even for authorless stories!

// CORRECT — reference-type result is null only when no row exists.
var row = await writeDb.Stories
    .Where(s => s.StoryId == id)
    .Select(s => new { s.AuthorId })
    .FirstOrDefaultAsync();
if (row is null) throw new KeyNotFoundException(...);
int? authorId = row.AuthorId; // may still be null (authorless story) — guard before .Value
```

**The write context carries no query filters**, so `.IgnoreQueryFilters([...])` on `writeDb` is a
no-op: `.claude/rules/layers/services.md`, The write context carries no query filters.

Also guard any downstream `.Value` access on `authorId` — authorless stories are valid (`AuthorId`
may be null even when the story exists).

## The DTO Firewall (Non-Negotiable)

UI (Razor components) **NEVER** sees full EF Core model classes — only DTOs and service interfaces.

- DTOs and ViewModels live in **Core** so both server and client share them.
- The boundary is the service method signature: entities behind the service, DTOs out.
- No DTO inheritance. Write and read DTOs are separate classes.

## Query Path (Reads)

Use `ReadOnlyApplicationDbContext` (`NoTracking`) and project straight to DTOs with `.Select()`.

**Avoid:** materializing entities then mapping, or returning entities and projecting in the component.

## Command Path (Writes)

Use `ApplicationDbContext` with tracked entities. Load → mutate → save.

A write that needs several statements to commit together runs through `WriteTransaction.RunAsync`
(`Server/Data/WriteTransaction.cs`, whose doc comment says why), and so does a write of one statement: every
raw `ExecuteSqlAsync`, and an `ExecuteUpdateAsync`, `ExecuteDeleteAsync` or returned row that decides what
follows, a refusal, a counter or a notification (`LoneStatementTests` holds this). A lone `SaveChangesAsync`
needs no wrapping: the write context runs it the same way.

What a write answers with, and every other step after its commit: `DEFAULTS.md`, how a write answers when a step after
its commit fails. `PostCommitReadTests` finds a bare read after a `WriteTransaction`.

A form is saved by a call that commits once, never by a page's loop of calls, so that a refusal has stored none of
it. Where it sets several fields of a loaded row, the save locks that row before it loads it
(`SELECT 1 … FOR NO KEY UPDATE`, inside `WriteTransaction.RunAsync`): a tracked save writes only what differs from
what it read, so of two saves at once without the lock a part of each would be stored. `SplitSaveTests` finds a
method that commits twice, by itself or through what it calls, a page's loop and a form's save without the lock. A save that takes rows away and adds
others by those it has read, as a story's move between folders does, or numbers them anew, as a series' move does,
takes the lock before it reads them, on a row all such saves share: where the rows hang on a person alone, as a vote
does before the first one, on their account. `UnlockedReplacementTests` finds one that takes none.

Durable user intent — including Favorite/Follow/Ignore toggles — always takes this direct path
(the old "Redis write-behind for interactions" plan was a SQL-Server-era artifact: its
protect-reads-from-write-locks rationale is void under Postgres MVCC, and the 2s client debounce
already absorbs the churn). Only **loss-tolerant, coalescable signals** are buffered — see
"Signal Buffering" below.

Writes hot+cold partition via `Add` (not `Attach`): `Attach` marks the graph Unchanged and silently
skips inserting the listing/detail rows (`CreateStoryAsync`'s lesson, which the recommendation
`SubmitAsync` heeds).

## Hard deletes of content parents

The ruling is `.claude/rules/layers/data-model.md`, TPT FK posture. A content parent that owns TPT
children (a chapter, a blog post, a story via its chapters, a profile wall) is deleted in this order,
inside **one** `WriteTransaction.RunAsync`:
1. **`TptDelete` first** (`Server/Data/TptDelete.cs`) — the base rows of every TPT child, set-based raw
   SQL.
2. **Then the parent**, by EF `Remove` on a loaded entity or by the helper's own base-row `DELETE`
   (`TptDelete.BlogPostAsync` deletes the post through `base_blog_posts`). **A parent whose rows name a
   blob** (a story's cover, on its `StoryListing`) has that path captured *before* this step, because
   the cascade removes the row that names it.
3. **Commit, then `UserStats` counters, notifications and blob deletes** — outside the retried delegate
   (`.claude/rules/layers/services.md`, Counter transactionality wording), so a retry never
   double-counts, double-notifies or re-deletes. The one exception is the
   moderation resolve's `ActiveReportCount` move, which runs inside its transaction because the report
   row lock needs one (§"Resolve paths — lock, guard, then transition"); `ApplyHardDeleteAsync` sits
   inside that transaction and hands its caller the `UserStats` moves to make after the commit
   (§"What a hard delete takes off"). The captured blob is deleted best-effort in
   its own `try` (a failed notification must not skip the erasure, nor the reverse): §"Image Storage —
   blob ownership and cleanup", rule 2.

Why the order is forced, and why the FKs are RESTRICT: `layer1-data-model.md` §"Hard-deleting a content
parent". Skip step 1 and the delete fails with 23001 (`restrict_violation` — Postgres reports an
`ON DELETE RESTRICT` refusal as 23001, not the 23503 a NO ACTION FK gives); the database refuses the
partial delete.
- **The helper's SQL runs immediately; EF's `Remove` waits for `SaveChangesAsync`.** Both must be in
  the same transaction, or a failure between them leaves the children gone and the parent standing.
- **A delegate that `Remove`s the parent through EF loads it inside the delegate, on the tracker
  `RunAsync` has emptied** (the existence/owner gate before the delegate is a projection). The `WriteGate`
  empties the context between calls, not within one, so without that a TPT child the call tracked before
  the delegate would still be tracked; the raw `DELETE` never reaches the tracker, and EF refuses to
  delete a principal while a tracked dependent of a RESTRICT relationship remains
  (`InvalidOperationException`, "the association … has been severed").
- **Never `Include` the TPT children on a delete path** — the same refusal, from the delete's own load.
- **A 0-row base delete is a lost race, not a success.** Two deletes of one post can both pass the
  owner probe; `TptDelete.BlogPostAsync` returns null to the loser, which throws
  `KeyNotFoundException` inside the delegate, so it rolls back and never reaches the counters —
  they move only on the actual delete.
- **A child posted mid-delete** waits. Each `TptDelete` scope locks its parent `FOR UPDATE` before deleting
  the children (the story's chapters, the chapter, the blog post), and `UserDeletionService` locks the
  user row first, which also holds off its non-TPT RESTRICT edges. A child insert's FK check then waits
  and fails once the parent is gone, instead of landing between the helper and the parent delete and
  failing that with 23001.
- A comment, poll or recommendation delete removes a loaded entity of its own and needs no helper.

**Blog-post lifecycle methods are per subtype.** Each subtype has its own methods with its own gate:
profile posts update and delete (author-only), group posts delete (author-only, no membership recheck
— the author-owns-own-row precedent of `EditCommentAsync`), site posts update and delete
(moderator-gated). Each method **keys its existence-and-owner probe on its
own child set** (`writeDb.ProfileBlogPosts…Select(p => new { p.AuthorId })`), never on the base set: an
id of another subtype is `KeyNotFoundException`, never a half-applied base-table update. An authorless
post (`AuthorId` NULL after account deletion) is owned by nobody — `UnauthorizedAccessException`.

## Author story deletion

The ruling is `.claude/rules/features/stories.md`, Author story deletion (archive permanence).

**The order** — one `WriteTransaction.RunAsync`, never a loop of `DeleteChapterAsync` (that would renumber
and refresh word counts for a parent that is going away, in O(chapters) transactions).
`ServerStoryWriteService.DeleteStoryAsync` holds the steps; the reasons a change to them must keep:
- The cover path is captured inside the transaction, before the row delete. Only a rolled-back attempt
  is retried, so a retry recaptures the same path.
- After the commit, one `LogInformation` records the deletion — the durable trace of an irreversible
  user act.

**Everything else cascades at the database; no hand-enumeration in service code.**
**`daily_story_stats` cascades too**, through the `REFERENCES
stories ON DELETE CASCADE` its raw DDL carries (`layer1-data-model.md` §"Migrations" → the re-append
list), so the site aggregator stops counting the story's views without an explicit delete. The ruling's text
said that table had no FK and needed a raw `DELETE`; the premise was false and the redundant statement
is not written.

**Accepted dangles — never swept.** `notifications.related_entity_id` naming the story has no
FK: the enricher drops a miss, the presenter renders a null title as the type's generic text, and both
click sites guard a null `TargetUrl`, so a dangling row is inert and never throws. The same class:
`user_content_reveals.entity_id` (no FK; serial ids are never reused) and the L8 marts, whose readers
join `stories`.

**A taken-down story keeps its delete.** `GetStoryForEditAsync` lifts the `"IsTakenDown"` filter beside
`"ContentRating"`. The lift is for the author only: anyone else gets `null` for a taken-down story, the
answer a missing id gets, never the 403 that would confirm a hidden id. `StoryEditorPage` then renders
**delete-only**.

## Signal Buffering — in-process write buffers for loss-tolerant signals

The L2 body pattern for **high-frequency · loss-tolerant · coalescable** writes (reading-progress
pings, view pings, `User.LastActiveUtc` stamps — see `layer8-data-marts.md` §`site_daily_stats`).
All three criteria must hold — durable intent (interactions, comments, content) never buffers. The signal lands in an in-process coalescing store instead of the
database; a worker batch-flushes on a fixed cadence. Behavior is identical to direct writes
within the loss window (one flush interval; hard crash loses at most that).

**The four pieces per signal** (canonical pair: `ReadingProgress*` in `Server/Chapters/`,
`ViewCount*` in `Server/Stories/`):

1. **Buffer** — singleton `ConcurrentDictionary` keyed per signal identity, merged O(1) in
   `Record(...)` (max+latest for progress and last-active; sum for views). `Drain()` removes-and-returns all
   entries (a racing ping lands in this batch or the next — never lost); `Restore(batch)` merges
   a failed flush back for retry; `Clear()` is test-only. The constructor registers a buffer-depth
   `ObservableGauge` on the feature's `CanalaveTelemetry` meter.
2. **Flusher** — singleton deriving from `SignalFlusher<TEntry>` (`Server/SignalBuffering/`), handed
   the buffer's `Drain`/`Restore`, its telemetry and `IServiceScopeFactory` (fresh scope per flush —
   never capture a scoped DbContext in a singleton); it writes only its batch. One batched raw-SQL upsert:
   `unnest(@arrays…) … ON CONFLICT DO UPDATE` — the Postgres replacement for SQL-Server TVP+MERGE
   (`MERGE` itself would demand PG 15+; `unnest`+`ON CONFLICT` needs nothing). Join each batch to its
   FK parents and lock them (`FOR KEY SHARE OF`, by id), so a parent deleted before the flush or during
   it can't fail the batch; a `WHERE EXISTS` misses a delete not yet committed. Prefer
   idempotent merge functions (`GREATEST`, `OR`) so a batch that landed but lost its reply is safely
   written again once restored; an additive `+=` (view counts) accepts a rare over-count there — say so in
   a comment.
3. **Worker** — the one generic `SignalFlushWorker<TFlusher>` (`Server/SignalBuffering/`),
   registered once per flusher, which implements `ISignalFlusher`: `PeriodicTimer` (5 s), delegating
   to the flusher; catches and logs so the loop survives a failed cycle; **drains once more after
   cancellation** (graceful shutdown must not eat the loss window). A flusher whose batch is
   **bounded** (the outbound email flusher's 200) must instead **drain to empty within a budget** —
   one more flush moves only one batch — and log what it strands (§"Outbound email pipeline"), so it
   keeps a worker of its own. Singleton-worker discipline: exactly one per flusher per process.
4. **Scoped write service** — the unchanged `I{Feature}WriteService` body becomes
   `buffer.Record(...)`. The interface doc states the honest contract: *eventually-durable,
   may lose the last flush interval, not read-your-own-write*.

**Testing** (`testing.md` tiers): the buffer's merge semantics are Unit tests (direct
construction). The flush path is Integration — `TestAppFactory` **removes the timer workers**
(they'd race the Respawn reset); tests call `flusher.FlushAsync()` deterministically. Never
assert on timer behavior.

**N≥2 seam:** at more than one web node, each in-process buffer swaps for a shared RESP store
behind the same interface — body swap only, no interface/caller/UI/schema change. Until that day,
the in-process body is strictly better (no network hop, no dependency). Full detail (why a shared
store is needed, what it swaps to, load-balancer session affinity, why no SignalR backplane is
needed): `horizontal-scaling.md`.

## DTO Strategy: Partition-Anchored

Default: one DTO record per vertical-partition table. `StoryListingDto` ≈ columns of `StoryListing`.

For cross-partition needs (a card needing `StoryListing` fields + `IsFavorite`):
separate fetches, merge in C# at the call site. A dedicated composite DTO is a deliberate exception.

| Return / param shape | Use |
|---|---|
| Read operation result | **DTO** (record) |
| Simple write (1–2 params) | **Primitives** — `UpdateTitleAsync(int storyId, string newTitle)` |
| Complex write (3+ params) | **DTO** |
| 2–3 property read return | **ValueTuple** acceptable — `Task<(int Words, int Chapters)>` |

Prefer `record` types for DTOs (value equality, concise, immutable).

### Id-Batch Parameters Use `IReadOnlyList<T>`, Never `List<T>`

When a parameter is a read-only batch of ids (or any opaque values the method will only enumerate/`.Contains()`-check, never
mutate or grow), declare it `IReadOnlyList<T>` — not `List<T>`, not `T[]`.

- **Never `List<T>` in a public signature.** Microsoft's Framework Design Guidelines say this flatly,
  not as a preference: `List<T>` is a concrete, mutable implementation type. Requiring it forces every
  caller to materialize that *specific* class even when they're holding an array, a `Span`, or any other
  `IEnumerable<T>` — and it exposes `Add`/`Remove`/`Capacity` the method has no business calling.
- **`IReadOnlyList<T>` beats `T[]` too**, for the same reason one level up: an array is still one
  concrete type. `IReadOnlyList<T>` accepts an array, a `List<T>`, an `ImmutableArray<T>` — anything —
  with zero copying at the call site, while still giving the method `Count`/indexed access. It says
  exactly what's true ("read-only, indexable, known count") and nothing more.
- EF Core translates `someParam.Contains(x)` (via `Enumerable.Contains`) into a SQL `IN (...)` the same
  way regardless of the parameter's declared collection-interface type — this costs nothing in the
  `.Where(s => storyIds.Contains(s.StoryId))` pattern.
- The natural *producer* of an id batch is usually `.Select(x => x.Id).ToArrayAsync()` — that array
  satisfies `IReadOnlyList<T>` with no allocation, so this rule never costs a caller anything.
- Batch id reads return their rows reordered to the input ids' order (the reorder-to-input-order
  convention; `IStoryReadService.GetListingsByIdsAsync`'s doc is the pattern).

### Sprite URLs Are Resolved At Render Time, In the Component

Display DTOs that include a sprite (`TagChipDto.SpriteIdentifier`, and any future sprite-bearing DTO)
carry the **raw `SpriteIdentifier` key** — not a resolved URL. Resolution happens **in the rendering
component** via two injected/cascaded values:

1. **`[CascadingParameter] ThemeContext`**, cascaded from a root `ThemeContextProvider` component (see
   `render-and-layout.md` "ThemeContext Cascading Provider"). The provider reads its claims off the
   cascaded `ClaimsPrincipal`; those claims are present in both the prerender and
   interactive passes, so the resolved `<img src>` is byte-identical across the SSR→interactive
   handoff — **no flicker**.
2. **`@inject ISpriteReadService`** — a render-pure URL builder (`GetSpriteUrl`, and
   `GetUnknownSpriteUrl` for the fallback chain's last step). Every URL in the
   chain comes from this service; no component spells the root. **SharedUI components may inject
   `ISpriteReadService`** — it is not `IActiveUserContext`. `ISpriteReadService` is implemented in
   Core (no server/host dependency), registered on both server and client; the
   `IActiveUserContext`-never-in-SharedUI rule is unchanged.

Components resolve: `id is null ? null : Sprites.GetSpriteUrl(ctx.Slug, id, ctx.PrefersAnimated)` and
render `<img src>` with the `data-sprite-fallback` chain (`webp → static .png → unknown.png`; markup and
the chain's rules in `layer4-style.md` §"Out-of-Band Asset Images Always Carry an onerror Fallback").

**`ISpriteAssetProbe` is server-only** (`Core/Sprites/ISpriteAssetProbe.cs`, `ExistsAsync(slug, id)`)
— used only in `ServerTagWriteService` to validate a sprite identifier exists on disk/R2 at mod-write
time, returning a **non-blocking warning** (the save still succeeds). It is **never injected** by render
components. Render-time misses are handled by the `onerror` chain, not the probe.

**Why DTOs carry the identifier, not the resolved URL:** the resolved URL depends on the requesting
viewer's theme and animation preference. Carrying `SpriteIdentifier` keeps the DTO per-content (the
same DTO is valid for all viewers with the same content), and places the per-viewer computation at the
correct layer (render time). The DTO is therefore freely cacheable across users of the same content.

### Saved Tag Selections Persist Only the Tag Axis

A `SavedTagSelection` (`Core/Tags/`) exists solely to populate the tag include/exclude axis of a
discovery filter — it is **not** a saved query. It deliberately excludes everything else
`StoryFilterDto` carries:

- **Free-text search / sort order** — transient viewer intent for a single visit, not something worth
  naming and reusing.
- **Interaction exclusions** — already have their own persistence mechanism,
  `UserStoryInteractionFilterSetting` (a sparse per-`(User × SearchMode × filter-kind)` override of
  `DefaultUserStoryInteractionFilterSetting`, merged into `StoryFilterDto.ExcludedInteractions` by
  `IDiscoveryDefaultsReadService`). Duplicating that into Saved Tag Selections would create two
  competing sources of truth for the same per-user setting.
- **AND/OR include-mode** — a per-request toggle on the include axis (`TagFilter.AllowIncludeModeToggle`),
  not part of the saved combination.

**One unified selection spans every tag type.** `TagFilter` renders one `TagSelector` per
`TagTypeEnum` purely as a type-scoped typeahead input surface — that per-type split is not a data
boundary. Its `EmitAsync` already flattens every type's picks into one pair of id-lists
(`TagFilterSelection.IncludedTagIds`/`ExcludedTagIds`), and `StoryFilterDto` carries no per-type
grouping. `SavedTagSelectionEntry` is correspondingly a **flat `(TagId, IsExcluded)` row** — each tag's
type is recovered from its own `Tag` row when hydrating chips for display/apply. A per-type saved
selection would fragment the very combination the feature exists to preserve, and has no backing in
either the filter DTO or the entity.

**Load and Save are separate UI surfaces**, both mounted once in `TagFilter`'s header (so every
`ResultsFilterPanel` consumer — `/discover`, Tree Search, Bookshelves, Profile story tabs — gets them
without per-surface wiring): a searchable/sortable **`SavedTagSelectionLoadFlyout`** (destructively
replaces the on-screen tag selection; owner-gated ⋯ row menu for overwrite/rename/publish/delete) and a
separate compact **`SavedTagSelectionSaveDialog`** (captures the current tags as a new selection). They
are not combined into one component — Load and Save are opposite operations (overwrite vs. capture), and
folding a state-mutating save form into the same list that exists to overwrite that state was assessed
as unneeded fragility, not a simplification.

**Sharing is copy-on-write, not subscription.** `SavedTagSelection.IsPublic=true` surfaces a selection on
the owner's `ProfileTab.TagSelections` tab and at its permalink (below) — there is no public
browse/gallery surface. Another
viewer's "Add to my filters" (`ISavedTagSelectionWriteService.CopyPublicSelectionAsync`) creates a new,
independently-owned `SavedTagSelection` + copied `SavedTagSelectionEntry` rows; the copy and the source
never affect each other afterward (no many-to-many "subscription" model — rejected because editing a
shared row would silently change it for every subscriber).

**A permalink does not make a selection a saved query** (the ruling:
`.claude/rules/features/discovery.md`, `/discover` URL state round-tripping).
`/discover/selection/{SelectionId:int}/{*Slug}` renders *results* for a public selection, but the
artifact still contributes **only the tag axis**. Sort, free text and interaction exclusions come
from the **viewer's own** §8.7 defaults via `IDiscoveryDefaultsReadService`, exactly as they do on a
bare `/discover` visit — so two people opening the same permalink can legitimately see different
orderings and exclusions. That is the point: the shared object is the tag combination, not the
viewer's session. Nothing about the permalink widens what the entity persists.

`GetSelectionDetailAsync` stays authenticated (for Load/copy). Every by-id read of a selection or a
custom list (its detail, its permalink, its stories, its copy or clone) goes through
`ProfileVisibilityGuard.IsProfileCollectionVisibleAsync`: the owner's own, or a public one whose
owner's `ProfileVisibility` admits the viewer — Class A access control, not a UX nicety. The
permalink is a **separate anonymous-callable read** that is public-only even for the owner.
Gate failure and "no such selection" are the same contractual `null`, and the same copy or clone
message: never distinguish them in the response. The owner-only writes of both (rename, visibility,
update, delete, a list's story add or remove) answer anyone but the owner with the same
`KeyNotFoundException` (404) as a missing id, never a 403.

**Device-local filter restore is not a competing persistence mechanism.** The "transient viewer
intent" ruling above is about what a *named, server-side, shareable artifact* carries. `/discover`
separately restores the viewer's last-applied filter from **browser localStorage** (ids only,
rehydrated through the existing batch reads, unseeable entities pruned — `layer3.5-structure.md`
§"The shared tree canvas" is the established shape). Device-local, per-browser, never synced, works
for anonymous viewers, and invisible to every other user. It answers "don't lose my work on a back
navigation"; the artifact answers "let me name and share this combination." Keep them separate:
nothing restored from localStorage may ever be written to `SavedTagSelection`, and `[PersistentState]`
is not usable for restore (`error-handling.md` — prerender-handoff only).

**`SpriteBaseUrl` is a config seam** (`appsettings` key `Sprites:BaseUrl`, default `/sprites/themes`
for wwwroot). At R2/CDN time, changing this one config value — together with an Rclone sync of the
assets — is the complete cutover; no code changes. That holds for **both** halves: the server reads the
key once into its `ClientConfigDto` singleton, and the WASM client receives the same value from
`GET /api/client-config` at boot (`layer5-wasm.md` §"Server configuration the client needs"). It holds
for the whole fallback chain only because every step's URL comes from `ISpriteReadService`. Uploads
have the analogous seam, `ImageStorage:PublicBaseUrl`. The two features converge on one CDN but do
**not** share a storage service (sprites have no runtime write path — assets are provisioned
out-of-band via Rclone).

**Avatars are a related but distinct case:** `UserCardDto.AvatarUrl` is *not* produced
by `ISpriteReadService` — it's the read service copying `User.ProfilePictureRelativeUrl` (a
user-uploaded blob path stored verbatim on the entity) into the DTO, or substituting a service-chosen
default when null. No theme/animation resolution is involved; the DTO carries the resolved URL
directly. See `layer4-style.md` §"Avatars Are Stored URLs, Not Sprite Keys".

**Cover art is the same pattern as avatars, produced by a different write-side source:**
`StoryListingDto.CoverArtRelativeUrl` is also copied verbatim, never resolved through
`ISpriteReadService`; `IImageStorageService.SaveAsync` (Core/Images/) is the write-side counterpart that
turns an uploaded file into the relative key stored on the entity. **Local uploads are runtime data,
never build-time static web assets:** `.claude/rules/layers/services.md`, Local uploads are runtime
data. See the next section for
who deletes a blob.

If multipart is ever added, R2 requires all parts except the last be equal-sized.

### Image Storage — blob ownership and cleanup

The ruling is `.claude/rules/features/image-storage.md`, Blob cleanup ownership (two owners, the
method that writes a blob persists its reference, an unfiltered store → DB anti-join). How the code
carries it out:

1. **Writing a blob.** Order: write the blob → persist the column → best-effort delete the old blob
   (never delete first). **No write DTO carries a blob path.** A persist that fails after its blob write
   leaves an orphan; no compensating delete is written, because that is the sweep's class.
2. **A terminal deletion path's inline delete** captures the paths before the row delete (a cascade
   removes the rows that name them), and deletes them after the commit, outside the execution-strategy
   retry (a retried delegate must not re-delete, and a blob delete cannot roll back). Best-effort:
   catch, log a Warning naming the path, carry on. A soft removal never touches the blob, because it is
   reversible. **A row that survives keeps its blob:** stories survive their author's deletion
   anonymized, so their covers stay.
3. **The daily sweep** (`ImageOrphanSweeper`, the backstop). Its constraints, all mandatory; those
   marked *(owner ruling)* are the owner's text, the rest are build choices.
   - *(owner ruling)* **Grace window:** a blob whose store-reported last-modified time is under 24 h old is never
     deleted, so the sweep cannot race an upload whose column write has not landed yet.
   - **Scope:** only the upload prefixes (`stories/`, `users/`), and only a key in the exact
     shape `ImageUploadRules.BuildKey` emits (`ImageUploadRules.IsGeneratedKey`). Sprites may share the
     prod bucket; anything else is counted as foreign and never deleted.
   - *(owner ruling)* **Blast radius:** a log-only first cycle (dry run), and a per-cycle cap on deletes.
   - **Cap and cadence:** the cap is `MaxDeletesPerCycle`. The dry run runs at each process start, and the first real cycle
     follows it an hour later, then one every 24 h (`ImageOrphanSweepWorker.DelayAfterCycle`). An hour,
     not a day: a process restarted at least daily (a deploy, a crash, a reboot) would otherwise never
     delete anything and leave the backstop inert. A process restarted more often than hourly still
     only dry-runs.
   - **Kill switch:** `ImageStorage:OrphanSweep:Enabled` (default `true`) is read every
     cycle. Turn it off during and after a database restore until the restored rows and the live bucket
     are reconciled: every blob written after the backup looks orphaned to a restored database.
4. **One bucket per database.** Never point two databases (prod and a staging copy, two dev
   machines) at one bucket or one upload folder: each one's sweep sees the other's blobs as orphans.

### User HTML Is Sanitized Once, On Save — Never On Display

Any write path that accepts user-authored rich text (chapters, **vouch text**, comments, recommendations,
blog posts, profile bios, messages — everywhere `EditorView` is used) runs it through `HtmlSanitizer`'s
allow-list
(§3.21) **in the write service, before persisting.** Stored HTML is therefore already trusted.
`RichTextView` (the universal display leaf) renders
that stored HTML directly via `MarkupString` and performs **no sanitization of its own** — it isn't a
service, doesn't inject one, and re-sanitizing on every render would be redundant work duplicated across
every display site. If a future write path produces HTML that bypasses the allow-list step, that's a
bug in that write service, not something `RichTextView` should compensate for.

**The allow-list is the inverse of the toolbar.** What `EditorView`'s toolbar can produce is exactly
what the sanitizer must permit — the two are one contract, not two independently-maintained lists
(`ServerHtmlSanitizationService` holds the list). Every write service
that persists `EditorView` output injects `IHtmlSanitizationService` and calls it before persisting;
if the toolbar ever gains a button, extend the allow-list in the same change.

**An element outside the allow-list loses its look, never its words** (`KeepContent`), since Quill keeps formatting
that is pasted and that no button makes. The library's own `KeepChildNodes` stays off: it would keep a script's text
and run the lines of a code block together.

**Security consequence — the allow-list is defence in depth against parser mXSS.** The
sanitizer's parser (AngleSharp) moves in lockstep with `HtmlSanitizer` (`security.md` §"Dependency
Vulnerability Scan Cadence", pin rules). Against a parser advisory such as CVE-2026-54570 (mXSS via
MathML `<annotation-xml>`), this restrictive allow-list is the mitigation: stripping every element and
attribute outside the allow-list removes `<annotation-xml>` and its `encoding` attribute before they
can round-trip. The same holds for the next parser advisory. So loosening the allow-list is not purely
a UX/toolbar decision: adding `svg`, `math`, `style` or broad attributes widens the surface any
future parser mXSS can reach, and needs the same security review as a dependency change.

### Plain Text Is Cleaned As It Is Stored

A plain text is stored without the null character, which Postgres refuses, and without the marks that force a
direction or close an isolate, which turn around any sentence that quotes it (`PlainText`, in `Server/Data/`,
holds the list).

- **A tracked save is cleaned by `ApplicationDbContext`,** a text inside a JSON column included, which also refuses
  a text of nothing but invisible characters, these or any other. The service calls nothing; a text of spaces alone
  passes, so where the text is required the service refuses it.
- **A write that stores typed text without a save** (`ExecuteUpdate`, `ExecuteSql`) calls `PlainText.Stored` on it
  before it validates it, and gets a case in `PlainTextStorageTests`. So does one that stores a list of texts, which
  the context's save does not look into; a list nobody typed, as a passkey's transports are, is only cleaned.
- **A check that compares a typed text with another, typed or stored,** compares what `PlainText.Clean` makes of it.
  Only a service that answers the unique index itself, as the groups' does for a name, may compare it as typed: any
  other check that does takes a repeat for a new text, or an unchanged text for an edit.
- **A new rich-text column is named in `PlainText`:** rich text keeps its direction marks.
- **An address typed on an account page is refused with one, never cleaned** (`NoInvisibleCharacters`, which
  `AccountInputLengthTests` asks of every such field): the page mails the address as it was typed, so what is
  stored, or looked up, must be that same address.
- **An account page's form refuses a text with nothing visible in it itself,** since these pages show no refusal of
  a save: by the text's own format, or by emptying it in the model's setter, as a passkey's name is, so that
  `[Required]` answers. `AccountInputLengthTests` asks it of every text such a form takes.

### Word Count Is Computed Server-Side, On Save — From Stripped Text

Any write path that persists a content body with a `WordCount` column (chapters, and any future
feature with a word-count display) computes the count **in the write service, before persisting, on
the already-sanitized HTML.** Never count on raw editor output (markup inflates the count) and never
count on display (redundant work on every render).

The strip+count helper lives in **Core** — dependency-free, no NuGet beyond the standard library,
unit-testable with no host or DbContext — parallel to `StorySlug.Slugify` in `Core/Stories/`. The
canonical example is `ChapterText.CountWords(string?)` in `Core/Chapters/`.

`WordCount` therefore always reflects *readable* words — what `RichTextView` would render — not a
count of markup tokens.

**`Story.WordCount` sums the primary versions of *published* chapters only**, so publishing adds a
chapter's words and unpublishing removes them. The filter is chapter-level only: story status (a Draft
or taken-down story) is handled at the display and site-stat layers, never folded in here. One visible
consequence: an author's all-draft story shows 0 words, on the author's own listings too.

### Export & Import — the Allowlist Is the Interchange Contract

The sanitizer allowlist is not just a security boundary — it is the **fidelity contract for
every format conversion** in both directions:

- **Export** (`Export/` cluster, `IExportService`): per-format writers (EPUB/PDF/HTML/TXT/
  Markdown/DOCX) map exactly the allowlist tags to their format's constructs. What the editor can
  produce is what exports render. If the toolbar/allowlist ever grows, the writers grow in the
  same change (third leg of the toolbar↔allowlist contract above).
- **Import** (`Import/` cluster, `IContentImportService`): per-format readers convert *toward* the
  allowlist, then **every imported chapter's HTML passes through `IHtmlSanitizationService`
  before it reaches the editor or a write service** — the sanitizer is the single trust boundary
  for file-derived content, exactly as it is for editor output. Unrepresentable source formatting
  is stripped **with an `ImportWarning` surfaced to the author** (e.g. images dropped — the
  allowlist has no `img`), never silently.
- **Text decoding** (TXT, HTML, Markdown): every text reader decodes through
  `ImportTextDecoder.Decode` (`.claude/rules/layers/services.md`, Import text decoding). Archive
  formats (EPUB, DOCX) carry their own encoding and are bounded by `security.md` §"Archive imports".

**Export permission rule: "export = what you can read."** `ExportStoryAsync` composes the existing
read services, so the content-rating master filter is the only gate — no author-only restriction,
no `[Authorize]` on the endpoint. Anyone who can read a story may download it.

**Licenses:** QuestPDF is the Community license — free under $1M revenue (`QuestPDF.Settings.License`
set once at startup in Program.cs). AngleSharp is referenced explicitly (was transitive via
HtmlSanitizer) because writers/readers use it directly.

### File Downloads Bypass the Circuit

A file download is an ordinary HTTP GET whose response carries `Content-Disposition: attachment`.
The InteractiveServer SignalR circuit **cannot produce that** — an `EventCallback` runs C# on the
server and diffs DOM back over the socket; there is no HTTP response for the browser to save. So
download affordances are **plain `<a href>` anchors pointing at a minimal-API endpoint**
(`Results.File(bytes, contentType, fileName)` sets the header), never `@onclick` handlers. The
anchor is a real browser navigation that carries the auth cookie, so `IActiveUserContext` and all
query filters resolve normally. Canonical example: `Server/Export/ExportEndpoints.cs`
(`GET /api/stories/{id}/export/{format}`). Do not reach for JS-interop blob downloads
(base64/`DotNetStreamReference`) when a plain endpoint works — heavier, worse for large files.

## Group Rating Waterfall — Enforcement at Write Time

Group content is governed by a **three-tier waterfall**. Tier 1 applies when the content is read;
tiers 2 and 3 are checked when a story is added (`AddStoryAsync`) or filed into a folder, and a
violation of either throws `ContentRatingExceededException`:

| Tier | Rule | Enforcement location |
|------|------|---------------------|
| 1 | Viewer's site-wide filter (mature off → T ceiling) | **Display side:** the `ContentRating` named query filter on `ReadOnlyApplicationDbContext`. Group listings read through it, so a story above the viewer's ceiling is hidden from that viewer. Not an add-time gate |
| 2 | `story.Rating > group.MaxContentRating` | Checked in `ServerGroupWriteService.AddStoryAsync` before inserting `GroupStory` |
| 3 | `story.Rating > folder.MaxRating` (when a folder is specified) | Checked in `ServerGroupWriteService` before inserting the story↔folder join |

**Tier 1 is not checked at add time.** The write context carries no named filter (§"Content-Rating
Filtering Lives on the Read DbContext"). `AddStoryAsync` loads
the story from the write context and, at add time, applies only the kind-(g) **confidentiality** guard
`StoryVisibilityGuard.IsStoryPublishedAsync` (rating axis lifted on purpose) plus tiers 2/3. That is
deliberate: the rating axis at add time belongs to tier 2, which reports its own
`ContentRatingExceededException`, and a viewer-ceiling guard would pre-empt it with a not-found (the
rationale comment in `AddStoryAsync`). Tiers 2/3 are
explicit `if` guards in the write service.

**Folder `MaxRating` ≤ group `MaxContentRating`:** the folder-create path (admin-only) enforces that
a folder's ceiling cannot exceed the group ceiling. Attempting to create a folder with a higher
`MaxRating` than the group's `MaxContentRating` throws `GroupValidationException`.

**`ContentRatingExceededException`** lives in `Core/Groups/` (not `Core/` root) — it is a domain
exception specific to the group content model, not a general cross-cutting concern.

**Group names are unique, byte-wise.** `ix_groups_group_name` is
UNIQUE. `CreateGroupAsync` and a renaming `UpdateGroupAsync` pre-check the trimmed name with `==`
(exactly the index's comparison) and refuse a taken name with
`GroupValidationException` (400) instead of the raw 23505 500. A concurrent create or rename that passes
the pre-check hits the index; that save catches 23505 **on this index's name only** and answers the same
refusal (the folder backstop's shape below). **A group and its first
admin commit in one save:** `.claude/rules/features/groups.md`, Creating a group.

## Group Folder Integrity

- **Names.** `GroupFolderValidations.NameErrors` (Core, tier 2) trims, then requires a name and caps it
  at `GroupConstants.MaxFolderNameLength`. Create and rename both call it; the server throws
  `GroupValidationException`. The stored name is the trimmed one.
- **Sibling uniqueness.** Folders with the same `GroupId` and the same `ParentFolderId` (NULL = top
  level) have distinct names. The database enforces it: `ix_group_folders_group_id_parent_folder_id_name`
  is UNIQUE **NULLS NOT DISTINCT**, so two top-level folders can no longer share a name. Create and
  rename pre-check it with `==` (Postgres `=`, byte-wise), exactly the index's comparison. Do **not**
  lower-case one side: two names that differ only in case, made at once, would then both be stored, where one
  after the other the second is refused. Renaming a folder
  to its own name is a no-op.
- **Race backstop.** A concurrent create or rename that passes the pre-check hits the index.
  Each save catches 23505 **on that index's name only** (a `private const` mirroring
  `HasDatabaseName`) and answers with the same `GroupValidationException` as the pre-check.
- **Parent.** A `ParentFolderId` must name a folder in the same group. A nonexistent id and another
  group's id both throw `KeyNotFoundException("Folder {id} not found.")`, so the answer
  never discloses that the id exists elsewhere (`identity-and-authorization.md`'s non-disclosure rule).
  No operation moves a folder to a new parent, so no cycle can form; `ck_group_folders_no_self` forbids
  the one-row cycle anyway. The same-group guarantee is the service's.
- **Order.** A write that goes by the order the folders hold, or by the folders a story is in, locks the group's row
  before it reads them.
- **Delete moves sub-folders to the top level.** The self-FK is `ON DELETE SET NULL`
  (`.claude/rules/layers/data-model.md`, Delete Policy Summary). If a sub-folder's name equals an
  existing top-level name (byte-wise), `DeleteFolderAsync` throws `GroupValidationException` naming each
  one, and deletes nothing. The database's SET NULL moves the sub-folders up; it runs after the parent
  row is gone, so a sub-folder that shares its deleted parent's name may take the parent's top-level
  name. A top-level folder renamed between the check and the delete breaks the index, and
  `WriteTransaction` starts the delete over, whose check then finds it.
  **Rejecting rather than auto-renaming is a default, not an owner ruling.** It follows the check-then-act ruling's
  loud-failure posture, mutates nothing the admin did not ask for, and is a one-method change.

## Group Comments — Per-Context Method Pattern

Group comments follow the **per-context method** pattern established for blog-post comments.
The comment service exposes one pair of methods per comment context (chapter / blog post / group),
rather than a generic context enum (`GetGroupCommentsAsync` / `PostGroupCommentAsync` mirror the
blog-post pair).

**Why per-context, not a generic context enum:** each context differs in its verification step
(blog-post branch verifies `writeDb.BlogPosts`; group branch verifies `writeDb.Groups`; chapter
branch verifies `writeDb.Chapters` + parent-same-chapter cross-check). Sharing a single generic
method with a `target` parameter does not simplify the verification logic and would produce a branchy
switch that obscures what each context requires. The per-context pattern already exists; extend it.

**Rules every context shares:**
- **One-level threading is service-enforced:** `.claude/rules/features/comments.md`, One-level
  threading.
- **`EditCommentAsync` stamps `BaseComment.DateEdited` only on a real change** — the sanitized text
  differs from the stored text, or the spoiler flag changes. An identical re-save writes nothing, so
  "(edited)" never appears for a no-op. `CommentDto.DateEdited` carries it to every read.
- **`UpdateCommentDto.IsSpoiler` is `bool?`: null means unchanged.** A non-null value is legal only on a
  `ChapterComment` (spoilers are chapter-only); on any other context it is a
  `CommentValidationException` ("Only chapter comments can be marked as spoilers."). The edit loads
  through `writeDb.BaseComments`, which materializes the TPT child, so the type test is on the loaded
  entity.

## Group Membership and Role Model

Groups are **not gated communities.** The membership and role model is deliberately simple:

- **Open join:** any authenticated user may join any group (subject to `GroupAudience` visibility —
  you can't join a Mature group if you can't see it; see `content-safety.md` "Group
  Audience-Visibility Filter"). No approval, no invitation, no waitlist.
- **Permanent membership:** no kicking mechanism. If a member misbehaves, they are handled by site
  moderators exactly as in any other area of the site. No per-group moderator role.
- **Two roles: Member and Admin.**
  - `GroupRole.Member` — can browse the group, add stories (subject to content-rating waterfall),
    post comments.
  - `GroupRole.Admin` — additionally can remove stories, manage folders (create/rename/delete/reorder,
    set `MaxRating ≤ group.MaxContentRating`), file stories into them (an add that names a folder
    included), and edit the group's name/description/audience type.
  - The group creator is automatically inserted as Admin on group creation. The one way a member
    becomes an admin after creation is the moderator rescue below (member-to-member transfer:
    `.claude/rules/features/groups.md`, User-deletion survival set ratification).
- **No `GroupRole.Moderator` category.** Do not add one — the decision is permanent, not a
  deferral. Site moderators handle group-level misconduct.

**Server-side enforcement:** admin-gated write methods load the caller's `GroupMember` row and check
`role == GroupRole.Admin`, throwing `UnauthorizedAccessException` on mismatch. UI affordances (folder
management, remove-story buttons) are visibility-only `@if` wired to a page-computed `bool IsAdmin`
passed down from the dispatcher — not a security gate.

**Leave:** any member may leave. The `GroupMember` row is deleted.

**An admin-less group is a waiting state, not an end state** (`.claude/rules/features/groups.md`,
User-deletion survival set ratification). The remedy is
`IModerationWriteService.AssignGroupAdminAsync`, with exactly three guards: the caller is a moderator;
the group has no admin — without it the method would override a functioning group's leadership; the
target is already a member — a rescue does not invent a membership. A refusal on the rescue panel
means the group moved under the panel, so the page reloads the group and keeps the message
(`error-handling.md`). The request channel for "on request" is out of band (message a moderator) until what a moderator can do with a Group report is decided.

## Notification Generation

Feature write services that trigger notifications inject `INotificationProducer` as a standard
scoped dependency and call a **semantic per-event method** after their primary `SaveChangesAsync`.
`INotificationProducer` lives in **Server**, not Core, and no endpoint maps it, so no SharedUI or
WASM component can mint a notification.
`ServerFollowingWriteService.FollowAsync` is the pattern: the primary commit first, then the call in a
`try` whose failure is a best-effort swallow → Warning (`logging.md` §"Level semantics"). The call's
argument order: `.claude/rules/layers/services.md`, Notification calls.

**Why best-effort post-commit:** the feature service and notification service share the same scoped
`ApplicationDbContext`. By committing the primary work first, the change tracker is clean when
`INotificationProducer` runs its own `SaveChangesAsync` (covering only notification rows). A
notification failure then can't roll back the already-durable primary action.

**Why semantic methods (not a generic `CreateAsync`):** recipient resolution, drop-self, and dedup
must never be accidentally bypassed. A public generic `CreateAsync(recipientId, type, sourceId,
relatedId)` would require every caller to re-implement filtering. Semantic methods (`NotifyNewFollowerAsync`,
`NotifyNewChapterAsync`, etc.) are thin wrappers over one private create-core that owns all invariants
— the same "property of the model" principle behind the content-rating named query filter.

**`INotificationProducer` is a fully independent service** with its own injected contexts. Fan-out
methods resolve their recipient sets with direct queries on its own write context — ground truth,
Personal plane, never rating- or audience-filtered — and it injects no other feature's service, read or
write, which keeps the DAG acyclic — see "The DAG rule" below.

**Semantic methods are added with their triggering feature.**

### Filtering semantics

**In-app delivery is always-on.** The private create-core applies exactly two universal rules: **drop
self** and **dedup** (both defined below). No per-type in-app mute exists in the model.

**Fan-out eligibility (relationship-level gate):** the gate depends on which relationship drives the
type. **Author-follow** types (`NewStoryByFollowedUser` 11, `NewRecommendationByFollowedUser` 12,
`NewBlogPostByFollowedUser` 13) go only to followers where `FollowedUser.ReceiveAlerts == true` — a
user-to-user follow carries a per-row opt-in. **Story-relationship** types (`NewChapterOnFollowedStory`
10, `NewBlogPostOnFollowedStory` 14, `…OnFavoritedStory` 15, `…OnReadItLaterStory` 16) have no per-row
opt-in: presence of the `UserStoryInteraction` flag is the signal. The filter is part of each semantic
method's recipient query — not a per-type setting.

**A null source means "no actor"**: `.claude/rules/features/notifications.md`, System/self-sourced
notifications (drop-self, the guardrail, the two nulls).
- **The general rule for the de-identified band.** Where
  the de-identification ruling forces a null source on a type that *has* a real actor (70–82 and 26, below), the call site does
  drop-self's job explicitly: **the acting moderator is never a recipient of a notification about
  their own act.** Every such call site compares the recipient with the acting moderator's id and
  skips the match — a moderator resolving a report they filed through the ordinary Report button
  gets no 81/82; removing their own content, no 70; approving or rejecting their own story, no
  75/71; verifying their own account or link, no 76–79; a report-driven account action on
  themselves, no 72–74; canonizing a fanon name they used, no 26. This restores exactly what drop-self
  did before the de-identification ruling — de-identification changes what the row says, never who receives it. `ReportReceived`
  (80) is the exception that proves it: its "actor" is the reporter themselves, a self-caused event
  an owner ruling restored on purpose.
- **Display of the two nulls:** actor-free types compose actor-free text ("Your account has been
  suspended"), and the presenter's `?? "Someone"` fallback survives only for types that genuinely had
  an actor since deleted.
- **A deleted actor is passed as null, never as a sentinel id.** The create-core stores an id with no
  account as a null source, but dedup compares the id as it was passed, so a stand-in like `0` never
  matches the unread row already stored and a repeated call notifies again. A producer that reads its
  actor from a `SET NULL` column (`CommunitySpotlight.SponsoringUserId`,
  a poll's owner) passes that `int?` straight through, which is also what keeps drop-self honest:
  a deleted actor has no self to drop.

**Moderation-band de-identification:** the band 70–82 is **null-sourced**, and no
`INotificationProducer` method in it may take a moderator id parameter
(`.claude/rules/features/notifications.md`, De-identify moderation notifications). So is
`TagUpdateSuggestion` (26 — a moderator's adoption invitation is a moderation act). The `Report` row
(and `ReviewedByModeratorUserId` on the verification rows) remains the internal ledger.
`SpotlightSlotGranted` (90) sits outside the de-identification ruling's stated band and keeps its
granting-moderator source. No surface
renders that name: `NotificationPresenter`'s 90 arm is actor-free, so the copy pre-empts neither
answer. A presenter arm must not settle the
attribution question by itself. **`GroupAdminAssigned` (62)** sits in the Groups band but is a
moderator act. The de-identification ruling does not reach it by its own terms: it rules that the acting moderator's identity is
never disclosed "to the sanctioned or reporting user", and scopes itself to 70–82; the promoted member
is neither, and 62 is outside the band. The build null-sources it anyway — Claude's pick under
the de-identification ruling's threat model (a named moderator is a retaliation target, and the name buys the recipient nothing
actionable), not an owner ruling — and routes the question to the owner. Until it is ruled: `NotifyGroupAdminAssignedAsync(recipientUserId,
groupId)` takes no moderator parameter and writes a null source; `RelatedEntityId` is the group (the group fan-out ruling's
single most specific anchor), and the presenter arm is actor-free. A moderator who is a member may assign themselves (the user-deletion ruling
lists exactly three guards, and a self-target is not one of them); the call site then skips the
notification, per the general rule above.

**Dedup.** The cross-existing key is `(type, source, related entity, unread)`: a recipient who already
holds an unread row with that key is skipped. A null source matches a null source (EF's C# null
semantics emit `IS NULL`), so a null source strips the key's discriminating power — which is why the
band is enumerated per type:
- **70, 80, 81 and 82 carry the report id** (`.claude/rules/features/notifications.md`,
  System/self-sourced notifications). The recipient never gets it: their feed's
  `NotificationDto.RelatedEntityId` is 0 wherever the type or the entity gives no title.
- **`AccountWarning` (72), `AccountSuspended` (73), `AccountBanned` (74), `ExternalAccountVerified`
  (76), `ExternalAccountRejected` (77) and `SpotlightSlotGranted` (90) are exempt from cross-existing
  dedup.** They have no related entity (the target is the account itself), so two warnings while the
  first is unread must produce two rows. The exemption set lives in `ServerNotificationWriteService`;
  any future dedup unique index must respect it and the null source.
- **Cross-existing dedup is advisory: a policy, not a constraint** (the check-then-act ruling's classification test
  applied). It is a check-then-insert with no unique index behind it, so
  it holds only for sequential callers. Two concurrent creates with the same key can both insert, and
  that is accepted. No reader is wrong when it happens: every row is a real event, the unread count
  counts rows, and mark-read plus the 60-day cleanup absorb the duplicate; only the anti-flood intent
  is disappointed. A partial unique index would have to encode the exemption set above and
  `NULLS NOT DISTINCT` on the nullable source in DDL, and turn create-core's bulk insert into
  `INSERT … ON CONFLICT DO NOTHING` so one conflict cannot fail a whole fan-out: cost with no reader to
  protect (`.claude/rules/layers/services.md` §"Check-then-act posture per family").

**`RelatedEntityId` stays non-nullable; 0 means "no related entity".** It carries no FK, is interpreted
per type (see §"Polymorphic RelatedEntityId" below), and 0 is never a valid id in this schema. NULL
would buy only a second nullable dedup component and a null branch in every enricher lookup.

**New-chapter fan-out (`NewChapterOnFollowedStory` = 10).** It fires from
`IChapterWriteService.SetPublishedAsync`, best-effort post-commit, on a chapter's **first publication
only** (`.claude/rules/features/stories.md`, Published-date semantics). Recipients carry no rating
filter (Personal plane; a follower who can no longer see the story may still unfollow it, `.claude/rules/layers/services.md`,
Visibility gating). A hidden favorite does not enter: there is no private-follow flag. If this
fan-out is ever widened to favoriters, what it takes: `.claude/rules/features/notifications.md`,
Hidden-favorite fan-out membership. **Default, not an owner
ruling:** the fan-out is suppressed when the story is not publicly published at that moment (status
outside `StoryLifecycle.IsPublished`'s set, or `IsTakenDown`), using the status predicate rather than
`StoryVisibilityGuard` (whose author clause would make a Draft "visible" to the publishing author).

**`UserNotificationSetting` governs email and display, not in-app generation.** The sparse-override
table stores exactly two user-settable fields per type — `EmailEnabled` (the email side-channel; see
"Outbound email pipeline" below) and `Collapsed` (display override for the panel — a per-user override of
`NotificationType.DefaultCollapsed`). NULL for either field means "use the type's default."
No in-app mute column exists; that toggle was deliberately dropped from spec §5.18.

**Sparse per field, not per row** (`.claude/rules/features/notifications.md`, UserNotificationSetting
granularity). The mechanism is owned by one helper
(`NotificationSettingUpsert` — never reimplemented inline):
- **Each write sets only the columns it was sent.** A box on the settings page sends its own field, and
  `SetSettingAsync` leaves the other, null, as stored, since the page may hold an old copy of it; the
  one-click unsubscribe sets `email_enabled` only and never reads or rewrites `collapsed`.
- **Readers coalesce per field**, in the explicit `s != null && s.X != null ? s.X.Value : nt.DefaultX`
  shape. "No row" is no longer a meaningful answer once a row can be half-NULL.

**Contrast — `IDiscoveryFilterSettingsService` stays row-level, correctly.** Its rows carry one
settable field each, so row-level sparseness *is* per-field sparseness there (§"§8.7 Discovery
Defaults"). That is the distinction, not a second exception.

Types are numbered with gaps, by category. `DefaultEmailEnabled` and `DefaultCollapsed` are required
non-nullable on all types.

### Outbound email pipeline

**Producers enqueue; they never send.** After its own commit a producer pushes `(kind, id)` items
onto `OutboundEmailBuffer` (`Server/Email/`; in-process, bounded, singleton) and returns.
`OutboundEmailFlusher` gives each kind's ids to that kind's `IOutboundEmailComposer` and sends every
composed mail in **one** `SendBatchAsync` over one pooled SMTP connection. This is the standard
buffer/flusher/worker trio — see §"Signal Buffering". Shared infrastructure carries no feature's
vocabulary (`.claude/rules/features/messaging.md`, Private-message email).

Inline sending is **rejected**, not deferred: most seeded types default `EmailEnabled = true`
and several fan out to every follower of a story or author, so an inline send puts N ×
(connect → auth → send → disconnect) inside a SignalR circuit write path.

Rules that bind the flusher (every kind):

- **Items only; eligibility is the composer's job, at drain time.** The buffer stores nothing but
  the item, so each composer resolves eligibility against live rows when the batch drains: a user who
  opens the notification, reads the conversation or unsubscribes between enqueue and drain is
  honored. A composer returns each mail paired with a **restore key** — the item that, composed
  again, would mail that recipient again (the notification id; the newest enqueued message id of the
  conversation). Items it judged ineligible are simply absent.
- **Items of a kind no composer is registered for** are dropped with an Error log carrying the count.
  That is a wiring bug; restoring them would only spin.
- **Mail failure never touches the producer's rows, and restores only what was not sent.** Log with
  the batch size and the restored count, let the
  worker survive. Same best-effort posture as the rest of create-core. Which items go back:
  - compose failed (any composer) → the whole drained batch (nothing was sent);
  - `MailBatchInterruptedException` → only the restore keys of the composed messages from
    `ProcessedCount` on; the ones before it were sent (or dropped as a per-message failure) and must
    not be sent twice, and ineligible items were already judged and are correctly gone;
  - any other transport exception → every composed restore key (assume nothing was processed);
  - **a deferred mail** → requeued through `OutboundEmailBuffer.Defer`, which counts
    deferrals per item and drops the mail at `MaxDeferrals` — counted on `canalave.email.failed`
    and logged at Error there. Deferred mails never hold back the rest of the batch
    (`.claude/rules/layers/services.md`, Outbound email pipeline);
  - **cancellation restores too.** A shutdown that cancels a send mid-batch restores the unsent
    remainder and rethrows the `OperationCanceledException` itself, so the worker's shutdown path
    still sees an OCE. Error-level logging is for non-cancellation failures only.
  - **At-least-once, for exactly one message.** If the server accepted DATA but the reply was lost,
    that one message is retried and may arrive twice. Every other message is exactly-once.
- **After-send hooks run for what the transport took, and never restore.** A composer may return an `AfterSendAsync` hook. The flusher calls it with the indices of
  that composer's mails the transport *took* — sent, or dropped as a per-message failure; never a
  deferred or unsent one — after a successful batch **and** after an aborted one (its processed
  head). A hook records that the mail is handled; the private-message composer stamps its unread-run
  watermark there. It runs with `CancellationToken.None`: the mail has already left, and the record
  of that must not be lost to a shutdown that began after it. A hook failure is logged at Error and
  restores nothing, because the mail cannot be unsent and a restore would send it again.
- **Shutdown drains to empty, within a budget.** A batch is bounded (`MaxBatchSize`, deliberate
  per-tick work), so one final flush would strand everything past the first batch.
  `OutboundEmailFlusher.DrainAllAsync(budget)` stops on the first failed batch (already restored), on a
  batch that settled nothing (everything it drained was deferred again — retrying at once would only
  repeat the deferral) or on cancellation; the budget (`OutboundEmailWorker.ShutdownDrainBudget`) fits
  inside the host's `ShutdownTimeout`, and the worker logs a Warning with the count when anything is
  stranded. A hard crash still loses the in-memory buffer; every producer's rows are durable either
  way.
- **Never silently drop.** If the buffer's bound is hit, log and increment a counter — a fan-out
  that quietly stops emailing is indistinguishable from one that works.

**The notification composer's eligibility** (`NotificationEmailComposer`; four gates, one query):

- **Effective `EmailEnabled`** = the sparse `UserNotificationSetting` row's non-NULL `EmailEnabled`,
  falling back to `NotificationType.DefaultEmailEnabled` (per field — §"Filtering semantics") —
  the same LEFT JOIN `GetSettingsAsync` implements.
- **Gate on `EmailConfirmed`. Do not gate on account status.** `AccountWarning`,
  `AccountSuspended`, and `AccountBanned` default `EmailEnabled = true` and are exactly the
  notifications a restricted user must receive.
- **Skip rows already `IsRead` at drain time** — the user saw it in-app first.
- **A non-empty address** (defensive: Identity requires one, but the column is nullable).

**Feature-owned email: share the transport, never the identity** (the ruling and its standing rider —
every outbound non-transactional email appears on `/notifications/settings` — are
`.claude/rules/features/messaging.md`, Private-message email). A feature that needs email depends on
`IMailTransport` and the outbound pipeline and owns everything else: its preference, its suppression
rule, its bodies and its unsubscribe purpose (`security.md` §"One-click unsubscribe tokens"), and its
own section on the settings page, rendered from its own service. Transactional mail (confirmation,
password reset) is not optional and has no row.

**Transport.** Notification and private-message mail do not ride `IEmailSender<User>` (Identity's
three-method confirmation/reset contract). Every path sits on `IMailTransport` (`Server/Email/`), so the
`Email:Provider` switch, `EmailOptions`, and the `CanalaveTelemetry.Email` span/counters are
single-sourced. Selecting a provider is a config change; no code depends on which one.

**Transport failure contract — partial progress is reported, never guessed.**
`IMailTransport.SendBatchAsync`'s doc is the normative copy of its three outcomes besides success
(per-message terminal, deferred, batch abort); `SmtpMailTransport.IsPerMessageFailure` and
`SmtpMailTransport.IsDeferral` are the one copy of each classification. A transport that processed
≥ 1 message before failing **must** wrap in `MailBatchInterruptedException`.

**Absolute links.** Use `IPublicUrlProvider.AbsolutePageUrl` (`Core/Seo/`, backed by
`Site:PublicBaseUrl`). A worker has no `HttpContext`, and a request-derived base is wrong here for
the same reason it is wrong for Open Graph tags. No email-specific base-URL config exists — do not
add one.

**Unsubscribe (notification purpose).** Every outbound non-transactional email follows the shared
convention in `security.md` §"One-click unsubscribe tokens"; each owning feature mints its own
purpose. Every notification email carries RFC 8058 `List-Unsubscribe` +
`List-Unsubscribe-Post` headers pointing at an anonymous Data-Protection-signed endpoint, plus a
visible footer link. Unsubscribing turns email off for one type through the same sparse helper as
`SetSettingAsync` (`NotificationSettingUpsert`) — never reimplement the "matches default ⇒ NULL;
both NULL ⇒ delete the row" rule. It writes only `email_enabled` and leaves `collapsed` alone
(§"Filtering semantics"), and it is idempotent: mail clients and link scanners both re-POST. The
signed token outlives the account it names (365 days; account deletion is a hard delete), so the
insert is conditional on the user still existing (`INSERT … SELECT … FOR KEY SHARE`, the
`ReadingProgressFlusher` deleted-user shape) and a link for a deleted account answers the "link no
longer valid" page (400), never a foreign-key 500.

**Notification email bodies reuse `NotificationPresenter.Compose`** (SharedUI) for message text —
the per-type switch is not forked. Email bodies (`NotificationEmailBodies`,
`PrivateMessageEmailBodies`, Identity's `EmailBodies`) are table-based inline-CSS HTML and are the
one markup surface **exempt** from the design-token rules in `layer4-style.md`: email clients do not support custom
properties, and `check-design-tokens.ps1` governs app markup only.

### Comment & blog-post semantic methods

Rules that bind the comment and profile-blog seams:

- **Replies carry the *context* id (current behavior).** `CommentReply` stores the context entity id
  per seam (chapterId / blogPostId / groupId / profileOwnerId), and `KindFor` maps it to `None`.
  Accepted dedup consequence: two replies from one user to your different comments in the same
  context, while the first is unread, collapse to one notification — consistent with the generic
  "replied to your comment" presenter text.
- **Reply/container-suppress rule:** on a reply, the container owner (story author / blog author /
  profile owner) is *not* sent the container-level type when they are also the parent-comment author —
  they get exactly one notification (`CommentReply`). Never two notifications to one person for one event.
- **Null-skip:** `Story.AuthorId`, `BaseBlogPost.AuthorId`, `BaseComment.UserId` are `int?` (SET NULL
  on user deletion) — seams skip any notify whose resolved recipient is null.
- **Group comments notify replies only.** A group wall has no single comment-owner and no
  `NotifyForNewComment` membership flag; top-level group comments generate nothing.
- **Profile blog fan-out fires on the publish transition** (`IsPublished` false→true in
  `UpdateBlogPostAsync`), never on draft create. Republish re-notifies (unread-dedup absorbs
  back-to-back duplicates) — intentional.
- **A Private author's profile post fans out to nobody.** A profile post is profile-tab data and is exactly as visible as its author's profile
  (`identity-and-authorization.md` §"Parent-visibility guards", the guard set, `BlogPostVisibilityGuard`), and every fan-out
  recipient is someone other than the author — so under `ProfileVisibility.Private` no recipient can
  open the post, and a notification would only disclose its title beside a link that 404s.
  `NotifyNewProfileBlogPostAsync` reads the author's setting and returns before resolving
  recipients. `UsersOnly` needs no check: every recipient is signed in. This is the one recipient-side
  visibility rule in the fan-outs — the "recipients are ground truth, Personal plane" posture is about
  rating and audience (Class B); profile privacy is Class A and is never bypassed. Its read-time
  twin: a notification already sent stops naming the post once the author goes Private or the post
  is unpublished (the `BlogPostDirect` kind in §"Polymorphic RelatedEntityId" below).
- **Fan-out precedence-dedup:** `NotifyNewProfileBlogPostAsync` resolves four recipient sets —
  author-followers (`FollowedUser.ReceiveAlerts`, type 13) and, when story-linked, story
  followers/favoriters/read-it-later (`UserStoryInteraction.IsFollowed/IsFavorite/IsReadItLater`,
  types 14/15/16) — made disjoint by precedence 13 > 14 > 15 > 16 (most-direct relationship wins), so
  each user receives exactly one notification per publish event. Story-interaction sets have no
  per-row opt-in; presence of the flag is the signal. The favoriter set (15) is
  `IsFavorite || IsHiddenFavorite` — all three favoriter states (public, hidden-from-visitors,
  private-only) are favoriters for fan-out purposes.
- **A hidden favorite suppresses public-plane consequences only; it never suppresses personal-plane
  ones** (`.claude/rules/features/notifications.md`, Hidden-favorite fan-out membership, its
  `NewStoryFavorite` mirror included). Read paths are unaffected: the profile Favorites query's narrower
  `IsFavorite && (includePrivate || !IsHiddenFavorite)` is a public-plane display filter, not the
  definition of favoriting.
- **Blog `StoryId` is ownership-validated at write time:** `CreateProfileBlogPostAsync` /
  `UpdateBlogPostAsync` reject a `StoryId` whose `Story.AuthorId` isn't the blog author, a deleted
  story's too (`BlogPostValidationException`) — the editor's own-stories dropdown is affordance, the service gate
  is the control. This is what keeps the story fan-out unspoofable. Group blog posts have no
  `StoryId` at all (`.claude/rules/features/blog-posts.md`).

## Polymorphic RelatedEntityId — Two-Pass Batch Enrichment

`NotificationDto.RelatedEntityId` is a single `long` column (`bigint` — report and comment ids are
`bigint`) that points at different entity tables depending on
`NotificationTypeEnum` (story, chapter, user, group, group-story pairing, blog post, tag, report, or
nothing — 0). The type-ambiguity makes a single SQL JOIN projection impossible.

**What the column names — one anchor per event:** `.claude/rules/features/notifications.md`, Group
fan-out RelatedEntityId.

**Why not a conditional JOIN:** EF Core cannot translate a JOIN whose target table varies by row value
across heterogeneous tables. Even with raw SQL, the column set differs per branch.

**Why not DTO inheritance:** the codebase has no DTO-inheritance precedent; the DTO firewall favors flat
projections; a heterogeneous `NotificationDto[]` would force the UI into type-switches. The solution is to
normalize the polymorphic target into one `(TargetTitle?, TargetUrl?)` pair — one slot regardless of kind.

**The pattern** (`NotificationEnricher.ResolveTargetsAsync`, `Server/Notifications/` — shared by
`GetNotificationsAsync` and `NotificationEmailComposer`): materialize the page, classify each row's
`RelatedEntityId` by kind, batch-load each kind present on the page in one query per kind, stitch.
Never N+1. The traps:

- **Ordering ends in a unique key** (`NotificationId`), applied before `Skip/Take`: fan-out rows can
  share a `DateCreated`, and a non-unique order lets offset paging skip or repeat rows across pages.
- **`KindFor` is one copy**: `NotificationEnricher`'s private switch; never fork it into a caller.
- **Every kind's PK is `int`**, so each `long` id goes through `PolymorphicId.ToIntKey` first, as a
  report's target id does: one outside the `int` range is null and misses, where a cast would take it
  for another row's (`PolymorphicIdTests` finds one). The SQL stays `int = int` and keeps its index.

**`TargetContextTitle` — the second name a junction or child anchor yields.** Resolving the one
anchor can name a second object for free; the DTO carries it as an optional trailing
`TargetContextTitle` (null unless the kind supplies one). The `GroupStory` kinds' group read is the
same elevated `IgnoreQueryFilters(["GroupAudience"])` as the `Group` kind. A deleted junction row is a
miss → title-less, non-navigating — the designed graceful path. Which recipients may see the story's
name at all is "Story-family kinds by recipient" below.

**Forward-compat:** kinds whose triggering feature isn't built yet produce no rows, but their `KindFor` branch
is coded now — dormant branches compile and need no future edit.

**Three blog-post kinds.** `BlogPost` resolves via `GroupBlogPosts` and deliberately links to the
*group* — used by `NewGroupBlogPost` only. The other two resolve via the TPT-root `BlogPosts` DbSet and
link to the *post*. They differ in who the recipient is:
- **`OwnBlogPost`** — `NewCommentOnBlog` (33), whose recipient is always the post's author. The author
  can open their own post whatever its state, so it resolves the post as stored.
- **`BlogPostDirect`** drops a post the recipient could no longer open:
  `.claude/rules/features/notifications.md`, Blog-post targets by recipient.

The split keeps the enricher recipient-agnostic, which the email composer needs (it has no active
user). It mirrors `BlogPostVisibilityGuard`'s Class-A half (publish state, profile privacy) only;
rating, audience and reveals are Class B, and notifications are Personal plane, so they never filter
here. Neither lookup applies `IgnoreQueryFilters`: the `IsTakenDown` named filter stays active on
purpose, so a taken-down post drops out to the graceful no-title fallback.

**Story-family kinds by recipient.** The rule: **a
notification never names or links a story outside the public window (`Draft`, `PendingApproval`,
`Rejected`) or taken down, unless its recipient is the story's author.** It is the settled Class-A rule
(`ReadOnlyApplicationDbContext`'s `StoryStatus` filter, "confidentiality, not consent", plus the
`IsTakenDown` removal filter) applied at enrichment time. Enrichment is the only
place that can hold it: a notification outlives the state it was minted in (a story unpublished or
taken down after its fan-out), and some producers mint while the story is still unpublished (an author
filing their own draft into a group; a lineage request from a draft
source; a credit on a draft). The mechanism is the blog-post kinds': each story-family kind splits by
who the recipient is, so the enricher stays recipient-agnostic for the email composer.

- **The filtered lookups read `Stories` with `ContentRating` and `StoryStatus` lifted by name** and
  the window restated without that filter's viewer clause: the filter exempts the *active user* when
  they are the author, the email composer has no active user, and these recipients are not the author
  by construction. `IsTakenDown` stays active, as on the blog-post kinds. Rating stays unfiltered
  (Personal plane). The chapter clause is `StoryVisibilityGuard.IsChapterVisibleAsync`'s rule: an
  unpublished chapter is its author's alone.
- **Rendering: a hidden story is a lookup miss.** `Story` and `Chapter` drop the whole
  target, its id in the recipient's data included, and the notification renders its type's title-free
  arm, with no link. A `GroupStory` target's title and link are the *group*, which the member can
  still open, so only `TargetContextTitle` drops ("A new story was added to {group}"). The notification row is never deleted.
- **The `Own*` kinds keep the title, never a dead link.** The author keeps their story's title in every status, taken down included. But the
  story page and the chapter page keep the `IsTakenDown` filter for the author too, and the chapter
  page serves only a published chapter. So `OwnStory` and `OwnChapter` drop the *link* (not the title)
  for a taken-down story, and `OwnChapter` also drops it for an unpublished chapter: the notification
  names the story and does not navigate. `OwnGroupStory` links the group and is unaffected.
- **Classifying a new type:** a type goes in an `Own*` kind only when its recipient is always the
  referenced story's author. Anything else, or any doubt, takes the filtered kind: a wrong `Own*` arm
  is a leak, and a wrong filtered arm only costs an author their own title.

## Service Composition

Feature services that span domains inject foundational services, not duplicate query logic.
`ServerSpotlightReadService.GetActiveSpotlightsAsync` is the pattern: its story cards come from the
foundational `IStoryReadService.GetListingsByIdsAsync`, not a re-transcribed projection.

**Building-block methods:** Foundational services expose methods designed for consumption by other
services (`GetListingsByIdsAsync(IReadOnlyList<int> storyIds)`), not just by components.

**The DAG rule:** Service dependencies form a directed acyclic graph. Composite services inject
foundational services, never the reverse. `ServerSpotlightReadService` → `IStoryReadService` is
correct; `ServerStoryReadService` → `ISpotlightReadService` would be a design smell.

**Write → write edges are a closed list.** A write service never injects another feature's write
service, except these two sanctioned kinds:
1. **`INotificationProducer`** — the standard dependency of every write service that fires a
   notification (§"Notification Generation"). It injects no feature service back.
2. **`IBadgeWriteService`** — `ServerRecommendationWriteService` and
   `ServerStoryAcknowledgmentWriteService` award inline (§"Synchronous Inline Badge Awards"). It
   injects only its two contexts and `IActiveUserContext`.

Both follow the commit, and their failure is only logged. A write that needs another feature's change stored with
its own calls an `internal static` step of that feature's service inside its own `WriteTransaction`, on its own
context, as a manual read-mark calls `StoreStartAsync` and `StoreCompletionAsync` of
`ServerUserStoryInteractionWriteService`: an injected service commits by itself, so its failure would be told as the
refusal of a write that is already stored.

To re-check: `grep -rnE "I[A-Za-z]+(WriteService|Producer)\s+[A-Za-z_][A-Za-z0-9_]*\s*[,)]" TheCanalaveLibrary.Server --include=*.cs`,
ignoring the `*Endpoints.cs` files; it returns exactly the two kinds above. A third kind is a design change:
record it here first.

**Hot-path escape hatch:** For performance-critical queries, a single optimized JOIN that bypasses
composition is permitted as a documented exception. Interface and DTO don't change; only the method
body does. This is the same "body swap behind a stable interface" principle the signal buffers use.

## Discovery Defaults + Random Batch

### Random batch — plain draw from the post-filter set

`IStoryReadService.GetRandomBatchAsync` draws `ORDER BY random()` over the same `ApplyFilters` set as
the sorted path, then hands the ids to `GetListingsByIdsAsync`.

**No `excludeStoryIds` parameter. No shown-id tracking. No TotalCount.** "Give me more" is a
second call whose draw may repeat a story already shown; the page appends only the stories its
display list does not hold, since `StoryDeck` keys its cards by `StoryId`. A draw that brings none of
those does not show that none are left, so the page then pages through `GetListingsAsync` under the
same filter until it finds one, and says that there are no more only at the list's end; the random
path uses offset for that alone, sorted-mode pagination always.

Interaction exclusions flow through `filter.ExcludedInteractions` the same as any other filter.
The page seeds those from the §8.7 defaults read service; the random path is not special-cased.

**`ApplyFilters`** is a **synchronous, side-effect-free** helper so the random path and the sorted
path share it (DRY). It does **not** add `OrderBy` or pagination — those live
in the caller. **It takes no `DbContext` and does no I/O** — the hierarchy roll-up map and the viewer
id are explicit arguments, so the method is a pure function of its inputs. Callers obtain the map via the sibling
`ResolveExpansionAsync(filter)`, which runs `ValidateShipShape` first and then resolves a cached
process-local map from `ITagHierarchyReadService` — see §"Tag Hierarchy Roll-Up" and
§"Reference-Data Caching" below.

### §8.7 Discovery Defaults — `IDiscoveryDefaultsReadService`

`IDiscoveryDefaultsReadService` overlays the user's `UserStoryInteractionFilterSetting` rows on the
system matrix (user value wins per key; anonymous → system defaults only).

**Per-user override *editing*** ships as a separate service, `IDiscoveryFilterSettingsService`
(`Core/Discovery/`) — deliberately not added to
`IDiscoveryDefaultsReadService` above, which stays anonymous-callable and a pure read.
`SetOverrideAsync` is a sparse upsert/delete — a **single-field** mirror of
`INotificationWriteService.SetSettingAsync`'s contract (when the value matches the system default the
override row is deleted, so absence means "use default"; a divergent value is one
`INSERT … ON CONFLICT` on the natural key). Row-level here,
per-column on the notification table: `.claude/rules/features/notifications.md`, UserNotificationSetting
granularity. Surfaces on `/settings` (`DiscoverySettingsForm.razor`), not
`ResultsFilterPanel`.

### Optional caller-supplied exclusions — `ICoOccurrenceReadService`

`GetAlsoFavoritedAsync`/`GetAlsoRecommendedAsync` take an optional trailing `excludedInteractions`.
**`null` (the default)** resolves `IDiscoveryDefaultsReadService` internally. **Non-null bypasses the
defaults lookup entirely** and is used as-is — the caller (`RelatedStoriesSection`) seeds its filter
checkboxes from the same §8.7 defaults read up front, then passes the user's live edits straight
through. This is the general pattern for adding
"caller can override the server-resolved default" to a read service: an optional trailing
parameter defaulting to `null`/"use the server default," never a second overloaded method.

### Tag include-mode boolean lattice

The 2×2 lattice (Include × Exclude), with the dead ALL-exclude cell intentionally unbuilt:

| | Include | Exclude |
|---|---|---|
| **AND (all)** | Default. `Where(has t)` per id (conjunctive loop). | N/A — dead cell. "Exclude all" has no practical meaning. |
| **OR (any)** | Optional; toggle on `/discover` only. `Where(s => s.StoryTags.Any(st => ids.Contains(st.TagId)))`. | N/A — same dead cell. Exclude is always ANY/none. |

The OR branch is gated at the page level (only `/discover` shows the toggle); the
`StoryFilterDto.IncludeMode` property is unconditional so the filter service handles it anywhere.

**Why interaction state is exclude-only here (Discovery Model vs Library Model):** tags are
story-intrinsic (any viewer can filter by them) — both include and exclude are meaningful.
Interaction state is a viewer relationship — "show only stories I've completed" implies a
whitelist over the full catalog, which is not what `/discover` does. Interaction *inclusion* is
the Library/Bookshelves Source concern (`restrictToStoryIds`), not a discovery filter.

**OR-include has precedent** in the original deliberations §9 whitelist-union of entity-filter
lists. The AND/OR toggle is set-combination *within* a fixed include selector — it is not the
per-criterion include/exclude *semantics* toggle the deliberations (§8) rejected as confusing
(which would flip include↔exclude per checkbox). Include and exclude remain separate selectors.
OR-across-tags was "never deliberated" (§11); this toggle is a deliberate net-new extension.

## `StoryFilterDto` + `GetListingsAsync`

**`StoryFilterDto`** (`Core/Discovery/StoryFilterDto.cs`, the contract) is the source-agnostic filter
criteria that `ResultsFilterPanel` emits and `GetListingsAsync` accepts. Content rating is excluded by
design — applied automatically by `ReadOnlyApplicationDbContext`'s named query filter
(`IActiveUserContext`); not a caller concern.

**`GetListingsAsync` two-step** (see `layer6-indexes.md` §"stories — the discovery sort spine"):
filter, count, page on scalar ids, then hand the id page to the presentation projection
(`GetListingsByIdsAsync`). The pattern is `ServerStoryReadService.GetListingsAsync`; its predicates
are one copy, `StoryFilterPredicates.ApplyFilters` (`Server/Stories/`), shared with the Explore tab.

**Npgsql traps to avoid (already hit in earlier WUs):**
- `string.Contains(string, StringComparison)` — untranslatable overload; use `Matches()` for FTS or
  `EF.Functions.ILike()` for simple LIKE.
- `OrderBy` on a projected DTO field after a `SelectMany` — keep `OrderBy` on entity fields before
  the projection step.
- `Relevance` sort via `Rank()` only when `TextQuery` is non-empty — guard this or the SQL fails.

## Tree Search — Automatic Tab Composition

`ITreeSearchReadService.SearchAsync` composes the tree-search walk (a recursive CTE over the
`user_story_tree_search_entries` mart) with the discovery filters.

**Two axes, not one.** Edge types + degrees are *reachability* parameters (intrinsic to the walk —
they decide whether/how-far a story is connected) and stay on `TreeSearchRequest`. Rating,
interaction, tags, and FTS are *relevance* filters (properties of the destination story) and must
apply **after** traversal — pruning the walk on them would sever silent-bridge connections, the
same reason a mature story is already allowed to be an unshown bridge node. This is the Source ×
Filter × Sort model applied to tree search: **Source** = the rCTE (edge-types + degrees as its own
params), **Filter** = rating + interaction + tags + FTS (`StoryFilterDto` / `ResultsFilterPanel`),
**Sort** = Random / ByDegree.

**Composition, not duplication, because the two engines differ.** `ApplyFilters`
(`ServerStoryReadService.cs`, `IQueryable<Story>` LINQ) cannot be shared verbatim into the rCTE's
static ADO SQL. Hand-writing an equivalent tag/FTS predicate into the SQL would duplicate the
filter logic in two places. Instead `SearchAsync` filters the reached ids through
`IStoryReadService.FilterCandidateIdsAsync`, reusing the existing `ApplyFilters` verbatim — the
single implementation of rating (global query filter), interaction exclusion (seeded from §8.7
`AutoTreeSearch` defaults, user-editable via the panel exactly like `/discover`), tag
include/exclude, and FTS.
- The **raw-reached** traversal behind it has no rating/interaction filter and no `ResultCap`
  (bounded by the existing per-node fan-out `LIMIT`, so still tractable).
- It caps on the **filtered** set and computes `ResultCapTruncated` from the filtered count vs. the
  cap (capping the raw traversal first, as `TraverseAsync` does, would make truncation misleading
  once a Filter is layered on).
- Sorting is `TreeSearchSortOrder` (Random shuffle, or ByDegree ascending) — `GetListingsAsync`'s
  `DefaultSortOrder` has no ByDegree, so reusing that whole bundle instead of just the predicate was
  rejected.

## Write-Side Reads — Four Cases

| Case | Example | Context used |
|---|---|---|
| Constraint check | Hidden Gem ≤5 count | `writeDb` (primary, consistency) |
| Edit form loads read DTO | Editor needs current title | `readDb` (via inherited read method) |
| Edit-only fields | `PostApprovalStatus` | `readDb` via dedicated `GetStoryForEditAsync()` |
| Display hint | `CommentDto.IsLikedByCurrentUser` | Computed by the **read service** in its projection (per-viewer EXISTS subquery on `CommentLike`, always false for anonymous); the result then flows *down* to the `CommentItem` leaf as a `[Parameter]`. The leaf never injects a service. |

## Recommendation Write Conventions

**Min-length validation (strip-then-count):** the write service strips HTML and decodes entities
before counting characters — same Core helper pattern as `ChapterText.CountWords`
(strip→decode→whitespace-split). The minimum is enforced on the **sanitized** text (after
`sanitizer.Sanitize(rawHtml)`) so markup inflation never passes through.

### Publish-immediately + the Recommendation Lifecycle

`SubmitAsync` writes `StatusId = Approved` directly — permanently, not as a shortcut. Why the
pre-publication gate was rejected: `.claude/rules/features/recommendations.md`.

- **`NeedsRevision` is not sticky** — the recommender's `EditAsync` auto-returns it to Approved, where
  it names the request's note as the page showed it (`DEFAULTS.md` DF-0069).
- **`Rejected` is sticky:** `EditAsync`/`DeleteAsync` refuse on Rejected, and the
  `(RecommenderId, StoryId)` unique index blocks resubmission — the persisted Rejected row IS the
  block record. Only **`UnblockAsync`** (author, from Rejected only) reverses it.
- **Flag invariant:** `IsHiddenGem`/`IsHighlightedByAuthor` are only ever true on Approved recs.
  Both lifecycle exits clear both flags (slots freed); return to Approved does NOT restore them;
  both setters refuse on non-Approved.
- Story-author authorization goes through `ServerRecommendationWriteService.LockAsStoryAuthorAsync`
  (`Stories.AnyAsync(s => s.StoryId == rec.StoryId && s.AuthorId == userId)`); co-authors
  deliberately excluded until the dormant `CoAuthor` feature is built. An act against the text also
  calls `RequireBodyShownAsync` (`DEFAULTS.md` DF-0069).
- Deliberate asymmetry with comment removal: `.claude/rules/features/recommendations.md`.
  Actor-class framing: `content-safety.md` §"Moderation Model".

**Count-limit enforcement (Hidden Gem and author-highlight):** Both limits are checked against
`writeDb` (write-side read, Case 1 — constraint check, for consistency), then rejected via
`RecommendationValidationException`. Mirrors the Vouch 5-limit pattern
(`FollowingConstants.MaxVouchesPerUser`). No auto-evict, no swap
(`.claude/rules/features/recommendations.md`). Both limits (and the vouch limit) are **stated-soft**:
concurrent requests can overshoot by a bounded amount, the next action at the limit is rejected, and
there is deliberately no corrective sweeper (§"Check-then-act posture").

**Like (no notification):** `SetLikeAsync` is told whether the button said Like or Unlike (why:
`DEFAULTS.md`) and returns the landed count and state so the UI reconciles optimistic state without a
re-read. No notification fires on a recommendation like —
anti-addictive design (§6.11), same as `CommentLike`.

### Attribution — metadata on the Read-It-Later bit

What the attribution (`UserStoryRecommendationSource`, keyed on the USI composite PK) means, why it
stays coupled to the interaction, why the recommendation FK cascades and is never RESTRICT, and why
removal has five triggers: `.claude/rules/features/recommendations.md` §"Where recommendation
provenance lives". Every rule below follows from it.

**Two entry points — one integrity rule ("a sources row exists").**
1. **RIL from the card** — `SetReadItLaterFromRecommendationAsync(recId)`, the durable path. One
   `WriteTransaction` sets the bit and inserts the sources row together. It first creates a missing USI
   row by the ensure-row upsert (§"Check-then-act posture"), so the
   parent always exists before the sources row and the FK-ordering hazard stays unreachable. The card
   does not reuse `SetUserStoryInteractionStateAsync`, the panel's write, which records no
   attribution. The sources row is inserted only when this call flipped the bit false→true
   (or created the row): a bit already set elsewhere was not "set from the card". A raise, so the full
   story-visibility guard applies.
2. **Direct link** (`/story/{id}/1?rec={recId}`, the "Read now" anchor) — the same-session read-now
   path. **Nothing is written on page load.** The attribution is persisted at the 90%-of-Chapter-1
   moment, inside `MarkStartedAsync` — the parent row is guaranteed there, and a URL-farm attempt must
   reach 90% of Chapter 1 per target. The URL is untrusted and `MarkStartedAsync` is the primary
   action, so an unattributable parameter is **silently ignored**. The carrier is consumed once:
   `.claude/rules/features/recommendations.md`.

**Write gates (both entry points, shared helper `RecommendationAttribution.IsAttributableAsync`).** The
caller is **not the story's author** (the RIL itself is allowed — only the attribution is skipped, so
no row exists that can never be consumed) **nor the recommendation's writer** (skipped likewise: their own
Yes would raise the count that shows how good it is); **first attribution wins** within one attribution's life (no
row is overwritten; a re-RIL after a clear starts a new one); and **no success is already recorded**
for (caller, rec) — the prompt's fourth gate hides such a row forever, so it could never be consumed.
Anonymous card click → login nudge (UI), `InvalidOperationException` (service).

**Removal — five triggers.**
1. `IsReadItLater` true→false (`SetUserStoryInteractionStateAsync`) → delete, same unit of work.
2. USI row swept or deleted → FK cascade.
3. Prompt answered, either control → delete (consume — the prompt must not reappear on a re-read).
4. Recommendation deleted → FK cascade.
5. Recommendation author-`Rejected` (`RemoveAsync`) or taken down (`ServerModerationWriteService`'s
   removal path) → service-level sweep of every sources row naming it. **Accepted:** `UnblockAsync` and
   a takedown reversal do not restore destroyed attributions. `NeedsRevision` is **not** a trigger —
   the read-time gate hides the prompt while the row survives the revision.

**The prompt (`GetHelpfulPromptAsync`)** returns the recommendation itself, because the widget shows it
as a reminder — the RIL may be long ago. Four gates, all at read time: the caller's sources row
exists; the rec is visible (`Approved`, not taken down, parent story passes `StoryVisibilityGuard`);
`RecommenderId` is non-null (anonymous or since-deleted recommenders get no prompt — gating at read
time covers a deletion between RIL and read); no `RecommendationSuccess` exists for (caller, rec). Two controls
only: **Yes** → `RecordSuccessAsync`; **X** → `DismissHelpfulPromptAsync` (a clear of the caller's own
row: no visibility guard, idempotent). There is no "No thanks" — X is the decline.

**`RecordSuccessAsync` requires and consumes the sources row** (the credit-faucet
fix). Beyond the existing visibility guard, it requires the caller's sources row for that rec and the
rec `Approved ∧ ¬IsTakenDown`, else `KeyNotFoundException` (non-disclosure); the success row and the
sources-row delete commit in one `SaveChangesAsync`.

## Structured Tag Authoring — Routing and Validation

### The overlay model — custom name vs. nuance

Every per-story tag association can carry a two-part **overlay**:

- **`CustomName`** — the author names a specific instance of an archetype tag ("Saura" on the
  `Bulbasaur` tag, "Aethon Region" on `Original Setting`). **Gated** by `Tag.AllowCustomName`,
  mod-set per tag wherever naming an instance makes sense. On `StoryCharacter`, a non-null `CustomName`
  additionally requires `IsOc` (an unnamed OC — `IsOc` true, `CustomName` null — is legitimate:
  "features an OC Bulbasaur"). Fanonized tags get `AllowCustomName = false` — a specific entity, like
  `Ash Ketchum`, must not be re-declared as someone else's character.
- **`Nuance`** (plain text, NOT sanitized HTML, NOT in FTS) — what
  *this story* does with the tag: an OC bio, "competent Ash", "slow burn, no love triangle" on
  `Romance`. **Never gated**, available on every tag type. Renders via indicator + hover/tap reveal
  on story page AND cards (load-bearing browse data — listing projections carry it).

**Do not call custom naming "identity"** — that word belongs to ASP.NET Core Identity sitewide.

### Per-story routing table

| Tag type | Per-story target | Entity |
|---|---|---|
| Genre, Setting, ContentWarning, CrossoverFandom | Flat junction, overlay on-row | `StoryTag` (`CustomName`, `Nuance` nullable columns) |
| Character | Dedicated entity (replaces StoryTag) | `StoryCharacter` (`IsOc`, `CustomName`, `Nuance`) |
| Pairing (ship) | Structural, named members | `StoryCharacterPairing` + `StoryCharacterPairingMember` |

The flat overlay is 0-or-1 per `(story, tag)` so it lives on the junction row. `StoryCharacter` keeps
its own table because the character overlay is 1-to-many — a story may hold several custom-named
characters of one species (`UNIQUE (StoryId, CharacterTagId, CustomName)` with nulls-not-distinct) —
and pairings must reference *which* one (stable `StoryCharacterId`).

Character never routes to `StoryTag`. A pairing is not a catalog tag (no `Tag` row; its name derives
from its members).

### Table naming — disambiguation from story↔story lineage

| Concept | Entity | Note |
|---|---|---|
| Character-in-story | `StoryCharacter` | Per-story; links to `Tag` (Character type) |
| Ship/pairing of characters | `StoryCharacterPairing` | Per-story; NOT a catalog tag |
| Members of a pairing | `StoryCharacterPairingMember` | First-class join |
| **Story-to-story** link | `StoryLineage` | unrelated; leave untouched |
| Story lineage type | `StoryLineageType` | unrelated; leave untouched |

The `Story…Pairing` prefix marks the concept as per-story and eliminates grep collision with the
`StoryLineage`/`StoryLineageType` entities. Member identifiers of `StoryLineage` still
carry "Relationship" (`StoryLineage.RelationshipTypeId`, nav `RelationshipType`,
`StoryLineageType`'s PK) because renaming them means a column-rename migration; deferred as cosmetic.

### Story Lineage service

Public lineage reads are joined through `Story` so a link never survives display when its target
fails the viewer's `ContentRating`/`StoryStatus`/`IsTakenDown` filters, and return nothing unless the
source story itself passes `StoryVisibilityGuard` (the join-not-bare-projection rule — conditionality
kind (g), `identity-and-authorization.md` §"Parent-visibility guards"; the bare-FK existence oracle:
`.claude/rules/layers/services.md` §"Parent-visibility guards"). Target-story selection goes through
`IStoryReadService.SearchStoriesByTitleAsync` (`ILike` substring typeahead) — deliberately not the
discovery FTS (`StoryListing.SearchVector`, a whole-word-ranked GIN index tuned for browse relevance,
not incremental substring matching).

A request over a Rejected link, or over a Declined credit, names the date of the request whose refusal the
asker's page showed, and is refused where it showed none or another (`DEFAULTS.md` DF-0069).

### Write path — route by tag type

`StoryMappers.UpdateStoryEditableProperties` clears and rebuilds each per-story collection, routing by
`TagTypeId` on the incoming DTO. Pairings reference the rebuilt `StoryCharacter` rows **by index, not
tag id**: tag ids are ambiguous once two custom-named OCs share a species. **Character never touches
`StoryTag`.**

### Validation — server re-reads gates from Tag

**Never trust a DTO-carried gate value (`AllowCustomName`)** — `ValidateStructuredTagGatesAsync`
loads fresh from the `Tag` table. All rules are enforced by `ServerStoryWriteService` via
`StoryValidationException` (same pattern as `CanSave()` / author-gate). What the validation must
refuse before the mapper and `CanSave` trust the DTO: `.claude/rules/features/stories.md` §"Legality
rules — enforced at service layer". Its tag load is a scalar projection:
`.claude/rules/layers/services.md` §"Gates project what they read". In `StoryMappers` the in-range
check is **defensive only** — it never decides a rule, because the DTO is validated upstream before
the mapper runs.

### Priority

ContentWarning gets no priority picker and its priority is coerced to `Primary` at service layer.

### Tag Hierarchy Roll-Up

Filtering by a **parent tag matches the parent plus its children** — the query the rejected
`Cache_TagHierarchy` closure table presumed would exist (hierarchy is one level deep, so expansion is
a single lookup, no CTE). Rules:

- **Symmetric**: roll-up applies to include AND exclude. Excluding `Bulbasaur` excludes
  `Saura`-tagged stories — avoiding a species (or a parent ContentWarning) means avoiding its
  children.
- **Independent AND terms**: each included tag id expands to `{self} ∪ children` and becomes one
  `Any(expanded.Contains(...))` predicate. A story tagged only `Saura` satisfies a filter naming
  both `Bulbasaur` AND `Saura` (one row satisfies both terms).
- **Expansion comes from a cached `TagExpansionMap`, resolved before `ApplyFilters` runs**, never in
  the UI, so every consumer (discover, random batch, bookshelves, profile tabs) inherits it. That map
  is a **process-local cache**, so reads are **eventually consistent with a bounded staleness
  window**. One cycle of staleness is an accepted cost — see §"Reference-Data Caching" below for the
  full rationale and the conditions that license this. `ApplyFilters` itself receives the resolved
  map as a plain argument and is pure/synchronous — it does no I/O and knows nothing about caching.
- **Silent in the UI** — child tags share the parent's sprite (render-time fallback); the chip
  tooltip + sr-only text + child-ring carry the relationship (`layer4-style.md`).
- **Saved Tag Selections broaden over time** as children are added under a stored parent id —
  intended behavior of a persisted artifact, not a bug.
- **Ship filter** (`StoryFilterDto` pairing axis) inherits roll-up on its member character ids; ship
  filters are transient viewer intent, **never** persisted in `SavedTagSelection` (tag-axis-only,
  settled scope).

### Reference-Data Caching — the tag-hierarchy precedent

Before caching any reference data, check it against all four conditions below — **all four must
hold**, not just some:

- **Tiny.** The whole dataset is small enough to hold in memory without a size/eviction policy.
- **Viewer-independent.** No global query filter or per-viewer scoping applies to the underlying
  entity — verify this in the DbContext's `OnModelCreating`, don't assume it. A cache loaded in a
  background DI scope (no `HttpContext`, no authenticated viewer) must return exactly what a
  per-request query would return for *any* viewer, or the cache is unsound.
- **Single write choke point.** Exactly one service (or a small, enumerable set) is the only path
  that writes the data, so invalidation has one place to hook.
- **One cycle of staleness is harmless.** The write is a rare, deliberate action (a moderator edit),
  and a reader briefly seeing the pre-write state is an acceptable, bounded cost — not a correctness
  violation.

**Mechanism:** a plain `volatile` snapshot field on a singleton, reloaded through a
`SemaphoreSlim(1, 1)` double-checked gate (warm reads take zero locks; concurrent cold reads collapse
to one load), invalidated by the write service after a successful `SaveChangesAsync`, and bounded by
a short absolute TTL on top (`Stopwatch`-based, monotonic — never wall-clock) so the cache also
self-heals against writes made outside the write service (seeders, direct SQL) and converges across
nodes at N≥2 with **no shared store**. This matches the repo's existing in-process-state idiom —
`ViewCountBuffer`/`ReadingProgressBuffer`/`UserActivityBuffer` are all plain fields on a singleton,
not a caching abstraction.

**Not `IMemoryCache` or `HybridCache`.** `IMemoryCache` buys nothing for a single entry with no
eviction pressure; `CanalaveSignInManager` uses it for many small entries that each expire on their
own, which is no precedent for reference data. `HybridCache`'s entire value is its L2
(distributed) tier and cross-node stampede protection — there is no L2 store at N=1
(`horizontal-scaling.md`), and a `SemaphoreSlim` gives single-node stampede protection in a few lines.
Reach for either here only once an actual distributed L2 exists to justify it.

**Singletons cannot inject scoped services.** `IDbContextFactory<ReadOnlyApplicationDbContext>` is
registered scoped, so a singleton cache takes `IServiceScopeFactory` and opens a short-lived scope
per load — the same discipline `ViewCountFlusher` already uses for its periodic flush.

**The anti-precedent stands as written.** `ISiteSettingsReadService`'s "Deliberately uncached: reads
are single-row…" is the contrast case, not something this convention supersedes — site settings and
tag hierarchy make opposite calls because they satisfy different subsets of the four conditions
above (settings reads are cheap enough that "instant on next read" beats caching; a settings write
is not necessarily rare). Do not cite this section to justify caching settings, or vice versa.

**If the cache is ever removed and per-read expansion restored, re-measure on a network-separated
database before concluding the round-trip does not matter** — the existing 0.02 ms figure is a
localhost EXPLAIN number and cannot answer the production-latency question on its own.

**Mandatory obligations for any cache built this way:**
- **Register its invalidation in `IntegrationTestBase.ResetSharedHostState`** (`DEFAULTS.md` DF-0010).
- **Re-verify viewer-independence if the cached entity ever gains a query filter.** The whole design
  is only sound as long as the "viewer-independent" condition holds; a future migration adding a
  filter to the cached entity (e.g. a soft-delete column) would silently break it.

## `AllowPrivateMessages` Gate

`User.PrivacySettings.AllowPrivateMessages` is a **`SocialInteractionPermission` enum** (not a bool)
with four tiers. It is enforced in **`ServerMessagingWriteService.StartConversationAsync` only** —
not re-checked on replies to an existing thread:

| Tier | Enforcement |
|---|---|
| `Public` | Allow any authenticated sender. |
| `UsersOnly` | Allow any authenticated sender. (Default — most users.) |
| `Following` | **Write-side existence check:** `writeDb.FollowedUsers.AnyAsync(f => f.FollowedUserId == senderId && f.UserId == recipientId)` — the recipient must follow the sender. Use `writeDb` (Case 1 — constraint check, for consistency), not `IFollowingReadService`. |
| `Nobody` | Throw `MessagingPermissionException` (defined in `Core/Messaging/`). |

`PrivacySettings` is stored as a jsonb complex property on `User` — the `AllowPrivateMessages` field
is inside that JSON blob, not an indexed column. Querying by it in SQL requires a JSON path query;
for MVP, load the recipient's `PrivacySettings` navigation and evaluate in C# (single-row lookup,
not a filter over many rows). The gate check comes **after** the self-message guard and **before**
validation/sanitization of the message body.

## `AllowProfileComments` Gate

`User.PrivacySettings.AllowProfileComments` is the same `SocialInteractionPermission` enum, with the
same four tiers, and is enforced the same way: **in the write service**, on every post by anyone but
the wall's owner (`.claude/rules/features/comments.md`).

| Tier | Enforcement |
|---|---|
| `Public` / `UsersOnly` | Allow (posting already requires authentication). |
| `Following` | The owner must follow the commenter: `writeDb.FollowedUsers.AnyAsync(f => f.UserId == ownerId && f.FollowedUserId == commenterId)`. |
| `Nobody` | Refuse. |
| unknown value | Refuse (fail closed), same as `Nobody`. |

- **Order:** after the authentication check and `CanSave`, and after the
  `ProfileVisibility` guard — a hidden profile stays an indistinguishable `KeyNotFoundException`
  (404), never a "not accepting comments" message that would confirm it — and before the
  reply-parent check, the rate-limit token and sanitization.
- **Refusal type:** `CommentValidationException` (400 with user-facing detail), which
  `ClientCommentWriteService` already reconstructs — so WASM parity needs no client work. Messaging's
  dedicated `MessagingPermissionException` (403) was not copied: a new exception type would need its
  own `EndpointHelpers` arm and client reconstruction for no behavioral gain.
- **Reads are gated by `Nobody` alone.** A wall that is off goes to its owner only: the wall's read and
  a like's guard ask `ProfileVisibilityGuard.IsCommentWallVisibleAsync`, which holds `ProfileVisibility`
  too. The other tiers say who may post and hide nothing.

## Conversation Archiving Is Sticky, Never Auto-Cleared

`ConversationParticipant.IsArchived` is a **per-participant, unilateral, non-destructive** flag —
archiving affects only the caller's own row (`SetArchivedAsync` scopes by `viewerId`); the other
party's view of the thread is untouched and they can still read and reply. Since no delete exists
for a conversation and no block exists for an *established* thread (the `AllowPrivateMessages` gate
above applies only at `StartConversationAsync`), **archive is the only disposal gesture a user has.**
Three rules follow — do not "fix" any of them:

| Rule | Where | Why |
|---|---|---|
| A new inbound message **never** clears `IsArchived`. | Nothing in `SendMessageAsync` touches it. | Gmail-style raise-on-reply was considered and **rejected**: with no block available, it lets a persistent unwanted correspondent drag a thread back into the inbox indefinitely, so archiving would grant no actual relief. |
| `GetUnreadConversationCountAsync` excludes archived rows. | `ServerMessagingReadService` — `.Where(cp => … && !cp.IsArchived)`. | This is the *muting* half. The global nav badge stays quiet for archived threads by design. |
| Per-conversation `UnreadCount` **stays populated** for archived rows. | The `GetConversationsAsync` projection computes it for every returned row, archived or not. | This is what keeps sticky archiving honest — the Archived view surfaces the unread count, so a legitimate reply is discoverable rather than silently lost. Do not suppress it in the archived projection. |

Net semantic: **archiving mutes, it does not delete or defer.** Unarchiving is always an explicit
user act.

**Conversation listing is scoped, ID-first, and unpaged.**
`GetConversationsAsync` scopes are **disjoint** (`Active` = inbox, `Archived` = archived only;
deliberately no "all" member — no UI merges the lists, and a merged mode would reinvite
fetch-everything-and-filter-client-side).

The read is **two-step** (the same page-the-ids-then-hydrate idiom as the thread query):

1. **Metadata step** — `ORDER BY (max IS NOT NULL) DESC, max DESC`, ids only.
   **The first ordering key is load-bearing:** PostgreSQL defaults to `NULLS FIRST` for
   `ORDER BY … DESC`, so a single-key sort would promote message-less conversations to the top;
   the contract is they sort **last**. Any future page window is a `Skip/Take` on this step —
   nothing else changes.
2. **Hydration step** — for exactly those ids, the last message's text is fetched as a bounded
   prefix, never the whole body; the preview is ≤100 plain-text chars, so unbounded `MessageText`
   transfer is waste. Where the preview `Substring` sits is measured, not stylistic:
   `.claude/rules/features/messaging.md` §"Conversations". Numbers and EXPLAIN plans:
   `TheCanalaveLibrary.PerfBaseline/results/msgreadpath*.json` (+ `explain-*` dirs); regenerate with
   `TheCanalaveLibrary.PerfBaseline/seed-messaging-volume.sql` (SeedTool generates no messaging
   volume).

Unpaged stays correct because conversation counts are bounded by human effort (someone must start
each one), unlike machine-generated notifications, which are paged.

## Private-Message Email — Messaging-Owned, One Email per Unread Run

Why private messages never create `Notification` rows and Messaging owns private-message email end
to end: `.claude/rules/features/messaging.md` §"Private-message email". Messaging shares only the
transport and the outbound pipeline (§"Outbound email pipeline" → "Feature-owned email").

**What Messaging owns.**
- **The preference, `User.EmailOnNewMessage`.** It is a scalar column, not a field in the
  `PrivacySettings` JSON beside
  `AllowPrivateMessages`: `ServerUserSettingsService.UpdatePrivacySettingsAsync` replaces that JSON
  group wholesale from the privacy form's DTO, so a field inside it would reset on every privacy
  save. Its only writers are `IMessagingWriteService.SetMyNewMessageEmailEnabledAsync` and
  the messaging unsubscribe endpoint, both set-based.
- **The suppression watermark, `ConversationParticipant.LastNotifiedTimestamp`** (nullable).
  Written only by the composer's after-send hook, set-based. No other code assigns it.

**Enqueue** after the send's commit. The message row is the contract and mail is the
side channel: a buffer at capacity logs an Error and drops the item; it never fails the send.
`INotificationProducer` is not injected.

**The run rule: one email per unread run, never a re-nag.** At drain time the composer mails a
participant row of a conversation the batch names when all of these hold:
- **The run is not yet notified:** `LastNotifiedTimestamp IS NULL OR (LastReadTimestamp IS NOT NULL
  AND LastNotifiedTimestamp <= LastReadTimestamp)`.
- **An unread message from the other party exists:** the predicate
  `GetUnreadConversationCountAsync` uses (a sender other than the participant, a NULL sender
  included, newer than `LastReadTimestamp`).
- **Not archived.** Archive mutes email too. Archive is the only disposal gesture against an
  unwanted correspondent (§"Conversation Archiving Is Sticky"), and an email that bypassed it would
  take that relief away. Unarchiving reopens nothing by itself; the next new message mails.
- **`EmailOnNewMessage`, `EmailConfirmed`, and a non-null address.** Account status is not a gate
  (a built default). The notification composer's reason for the
  same choice does not carry over: its account-action notices are exactly what a restricted user
  must receive, while this mail's only action is "Read it on the site". What bounds it here is the
  run rule: a Banned or currently Suspended recipient cannot sign in to read, so their runs never
  reopen, and they get at most one mail per conversation until they read again.

The sender is mailed only about a message from the other party that they have not been shown:
replying marks nothing read, and opening a conversation marks only up to the newest message shown.

The read goes through the **write context** (`AsNoTracking`; write-side read, Case 1): the composer
checks a watermark it writes itself, so replica lag must never make it mail a run twice. The newest
unread message's date and sender name are two scalar subqueries, not one multi-column
`FirstOrDefault` (the measured window-form trap: `.claude/rules/features/messaging.md`
§"Conversations").

**Stamp after the send.** The after-send hook sets `LastNotifiedTimestamp` to the `DateSent` of the
newest other-party message the mail covered, guarded by `last_notified_timestamp IS NULL OR
last_notified_timestamp < @stamp`. A recipient who reads between compose and stamp has
`LastReadTimestamp` at the stamp or past it, so the run correctly reopens. A failed send restores the item
unstamped and the retry mails, which makes it exactly-once at N=1. At N≥2 two nodes that drain the
same run in one window can both mail (`horizontal-scaling.md` §6); claim-before-send is not built.

**Why not the owner ruling's literal formula.** The ruling says to mail "when a message from the other party is newer
than the recipient's `LastReadTimestamp` **and** newer than `LastNotifiedTimestamp`, then stamp".
Read literally, that mails again on every drain cycle that sees a new message during one unread run,
which contradicts the ruling's own stated outcomes ("a 20-message burst … produces one email"; "a standing
unread state is never re-poked"). The run predicate above produces exactly those outcomes and still
gates only on watermarks, never on a proxy row's `IsRead`.

**No sender-authored text in the mail.** The body names the sender and links to
`/messages/{conversationId}`; it carries neither the message nor the conversation subject. Otherwise
anyone who can start a conversation could have the site deliver arbitrary text to any confirmed
address (a spam relay), and the privacy of a message would depend on the recipient's mail provider.
Every interpolated value is HTML-encoded.

**Drain interval: the shared 30 s worker.** No second knob was added. A message waits 0–30 s for the
next tick, not a full 30 s, so "a reader who is already here is not mailed" holds only for a read
that lands before that tick. A per-kind minimum age is not built.

**Preference API.** Self-scoped. The write is one `ExecuteUpdateAsync`. Unthrottled as a self-scoped setting (`security.md`
enumeration). The one toggle is the "Private messages" section of `/notifications/settings` (why:
`.claude/rules/features/messaging.md`, the settings page as composition surface). The privacy form's
"Private messages" control carries a one-line pointer to that toggle (`PrivacySettingsForm`,
`#allow-pm-email-hint`). A pointer, not a second toggle: the privacy form saves on its button, the
settings page per toggle, and two controls for one value would disagree mid-edit.

The derived choices here (default on, no sender text, archive mutes, the run reading, no account-status
gate) are built defaults awaiting the owner's confirmation.

## Self-Referential Editing Exception — `IUserSettingsService` (spec §3.5)

When the reader and writer populations are **identical by definition** — a user editing only
their own settings, never anyone else's — a single integrated read+write service is sanctioned.
This is a narrow, named exception to the CQRS-lite split (`Core/Profiles/IUserSettingsService.cs`).

**Rules that make this exception safe:**
1. **No `userId` parameter on any method.** The service resolves the target entirely from
   `IActiveUserContext` — it is, by contract, "the currently authenticated user's settings."
2. **Authentication guard is mandatory.** Every method must call the shared `ActiveUser.RequireUserId()` (or
   equivalent) before doing anything — there is no unauthenticated path.
3. **Self-only scope is the invariant.** The moment a method takes a `userId` it's no longer
   self-referential and must become a pair of `I{Feature}ReadService` + `I{Feature}WriteService`.

**Contrast with `IUserProfileReadService`** (public display — read-only, separate interface):
- Returns data about *any* user profile by `int userId`.
- Own-vs-other visibility differences are expressed as a `bool includePrivate` predicate passed by
  the dispatcher (who computes `includePrivate = viewerId == profileUserId`), not as a separate
  service or a source switch.
- Server impl uses `ReadOnlyApplicationDbContext` (`NoTracking`), never the write DbContext.

**Badge curation follows rules 1 and 2 inside a read/write pair.**
`IBadgeReadService.GetMyBadgesForCurationAsync()` and `IBadgeWriteService.SetDisplayOrderAsync(…)`
take no `userId`: the server services open with `ActiveUser.RequireUserId()`. Only the
server-internal `AwardAsync` takes one and trusts it, since its caller names the user who earned
the badge, who need not be the active user.

## Three-Tiered Validation

**Tier 1 (Client + Server):** `DataAnnotations` on ViewModels. Immediate UX feedback via
`EditForm` / `DataAnnotationsValidator`.

**Tier 2 (Client + Server):** Shared interface (`IEditableStoryProperties`) implemented by both
ViewModel and EF model. Validation in **static extension methods** in Core.

**Tier 3 (Server only):** Database context checks in service. On failure, throws
`StoryValidationException` containing `List<string>` of errors. Server-side only.

**A required rich-text field refuses blank markup:** every validation of a required `EditorView`
field tests it with `RichTextContent.IsBlank` (`.claude/rules/layers/validation.md`). A new required
rich-text field joins them; `RichTextBlankTests` (Unit) lists each one. An **optional** rich-text field
(authors' notes, vouch text, the profile bio) stores null for blank markup instead: its save passes the
sanitized HTML through `RichTextContent.NullIfBlank`.

**A plain text is blank when nothing in it is visible:** a check whether one was given asks
`PlainTextContent.IsBlank`, and an optional one that is stored as none when blank goes through its
`NullIfBlank`. `string.IsNullOrWhiteSpace` lets a zero-width space or a direction mark through, and the
save then refuses the text by its column's name (§"Plain Text Is Cleaned As It Is Stored").
`PlainTextBlankTests` (Unit) lists the required texts whose validation is in Core.

## Story Lifecycle — transition table, trust waiver, publish anchors

What the approval queue is for, who it gates, the trust waiver, why `Rejected` is reachable only from
`PendingApproval`, and why unpublish re-enters the gate: `.claude/rules/features/stories.md` §"Is the
F48 approval queue mandatory?".

**Status is never a property edit.** `StoryStatusId` is not on `IEditableStoryProperties` or
`CreateStoryDTO`, and the shared mapper never copies it. A new story is always `Draft`. Every
lifecycle move goes through
`IStoryWriteService.TransitionStatusAsync` (author) or `ApproveStoryAsync`/`RejectStoryAsync` (moderator).
`PostApprovalStatus` *is* a property: editable in every status, and `CanSave` accepts any **defined**
value. Entry-set membership is checked only at submit and at approve — checking it at save would break
every legacy published story whose value is, say, `OnHiatus`. At the same two places the story must have
a published chapter: both can change while the story waits. Editing a `PendingApproval` story is
allowed and does not re-queue (the moderator approves the row as it stands).

**Terms** (published set, entry set, trusted): `Core/Stories/StoryLifecycle.cs`. The author
transition table is `StoryLifecycle.ResolveAuthorTransition`, a pure function the server applies
(Unit-covered exhaustively).

The waiver is **routing, not a second action**: there is one author "submit", and a trusted author's
submit lands at `PostApprovalStatus`. The waiver never increments `ApprovedStorySubmissions` — only
moderator approval does.

**Moderator transitions — only from `PendingApproval`.** Approve → `PostApprovalStatus`, re-validated with
`IsEntryStatus` (closes the approve-into-`Draft` hole). Reject → `Rejected`. Confining rejection to
pre-publication is what the approval-queue ruling relies on to keep the two invisibility mechanisms from overlapping, so the
non-overlap is **enforced, not assumed** (derived from that ruling's rationale): **a taken-down story's status
is frozen until the takedown is reversed.**
`TransitionStatusAsync` refuses every author move on an `IsTakenDown` row (without this, an author could
unpublish a taken-down story over the API, resubmit it, and put it in front of a moderator), approve and
reject refuse an `IsTakenDown` row (reject would otherwise overwrite the takedown's own
`TakedownReason`/`TakedownDate` and leave a `Rejected` story under the takedown), and the pending queue
keeps the `IsTakenDown` filter on, so such a row never appears there. All three conditional updates also
carry `!IsTakenDown` in their `WHERE`, so a takedown landing between the read and the write affects 0
rows. Reversing a takedown therefore always restores the story exactly as it was. Approve also requires a **live author** and refuses when
`AuthorId` is null (deleted), the author is `Banned`, or the author is `Suspended` with a null or
future `SuspendedUntilUtc` (deliberately stricter than `CanalaveSignInManager` on the null-date
case). Reject is unguarded, so a moderator can always clear the queue.

**Guard shape — every lifecycle write is conditional on the status it read.** One `ExecuteUpdateAsync`
`WHERE story_id = @id AND story_status_id = @current`; 0 rows affected throws a user-facing validation
exception ("reload" for the author, "already handled" for a moderator) instead of overwriting. This closes
double-approve, approve-vs-withdraw and the author's own lost update. The author's move names the status its
page showed: one shown as not published does not move once it is published, or submitted again, so a `Withdraw`
from before the approval does not unpublish a story unasked. The author's move off `Rejected` is
also conditional on the moderator's reason being the one the page showed, since the reason is shown only
until then, and approve and reject on `SubmittedDate` being the one the queue showed, since a story
submitted anew is `PendingApproval` again (`DEFAULTS.md` DF-0069). Approve wraps the status flip and the
author's `ApprovedStorySubmissions + 1` in one `WriteTransaction` (0 rows → throw, nothing incremented); the
`StoryApproved` notification stays best-effort after commit. No optimistic-concurrency token.

**Publish anchors.** Why `Story.PublishedDate` is nullable (**NULL = never published on this site**)
and never re-stamped, why the chapter anchor is chapter-level, and why imports never backdate:
`.claude/rules/features/stories.md` §"Published-date semantics". `PublishedDate` is stamped
`PublishedDate ?? now` on every transition into the published set (trusted submit, moderator
approve). `Story.SubmittedDate` (nullable) is stamped on each →`PendingApproval`; the moderator queue
orders by it. `Chapter.FirstPublishedDate` is stamped once on the chapter's first `IsPublished`
false→true and never moved (unpublish and republish both keep it). It is the "New"-badge input and
the new-chapter fan-out anchor. `ChapterContent.PublishDate` (nullable) is **per-version provenance
only** — when *this version* became publicly readable (stamped on first chapter publish for every
version still null, and at creation for an alternate added to an already-published chapter). No
discovery or recency surface reads it. Invariants, enforced by CHECK constraints
(`layer1-data-model.md` §"CHECK constraints"): published status ⇒ `PublishedDate != null`;
`IsPublished ⇒ FirstPublishedDate != null`. (The published-date ruling wrote
`IsPublished == (FirstPublishedDate != null)`, which cannot hold together with "never moved" and the
legal chapter unpublish.) `OriginalPublishedDate`/`ChapterContent.OriginalPublishDate` are never
copied into a site-local column.

**A status move is not a content update.** `TransitionStatusAsync` never touches `LastUpdatedDate`
(touching it would reopen the unpublish/republish bump vector) and never writes `IsTakenDown` (an
orthogonal axis — it only reads it, to refuse moves on a taken-down story; see above).

**Riders.** A post-approval rating raise is handled reactively only (the report path).
**Import verification never takes the waiver** (`.claude/rules/features/stories.md`) — true today
because authorship verification is the decoupled per-link ExternalVerification queue, which consults
no trust state; no future code may make it consult one.

**Accepted sort consequence.** Postgres `DESC` puts NULLs first. Because null-dated rows are visible only
to their own author (the invariant plus the `StoryStatus` filter), an author sees their never-published
drafts at the top of their own DatePublished views. Do not add a NULLS LAST tweak — it would defeat
`ix_stories_published_date`.

The trust counter itself is a record of a decision, not a derived counter — see §"UserStats Updates"
→ "Records of a decision are not counters".

## Moderation Services

Three interfaces in `Core/Moderation/`, server impls in `Server/Moderation/`:
- **`IReportSubmissionService`** — `GetReportReasonsAsync` + `SubmitReportAsync`, the only two
  operations a member performs. `ReportDialog` (a cross-cutting leaf on public pages) injects this,
  never a mod interface.
- **`IModerationReadService`** — the moderator queues and the per-user history.
- **`IModerationWriteService : IModerationReadService`** — the moderator actions.

The split is "inject the narrowest interface" applied at the type level, so a public page never
compiles against the hard-delete/ban surface — a compile-time discipline, **not** a runtime control
(`.claude/rules/layers/services.md` §"Mod-only read gating posture"). One concrete class,
`ServerModerationWriteService`, implements all three; it is registered once and all three interfaces
forward to it (§"Registering an inherited pair" — the `ISavedTagSelectionWriteService` shape).

**DAG position.** `ServerModerationWriteService` injects **no** feature service, read or write: target
and author resolution read the unfiltered write context directly (`LoadModeratableAsync`,
`ResolveAnswerableUserIdAsync`). A moderator hard delete of a story deletes its cover through the
cross-cutting `IImageStorageService` after the commit (`.claude/rules/features/image-storage.md`).

**Every moderator-only operation gates in the service — reads included**
(`.claude/rules/layers/services.md`). The read service takes `IActiveUserContext` and exposes it as
`protected ActiveUser` (§"CS9107/CS9124"); every mod-only read and write opens with
`ActiveUser.RequireModerator()`. `GetReportReasonsAsync` stays ungated: it feeds `ReportDialog` for
any reporter. The one deliberate
non-gate is in `identity-and-authorization.md` §"Role-Based (Moderator) Gating".

**Soft-delete (takedown) visibility filter `"IsTakenDown"`.** Each removable entity registers
`HasQueryFilter("IsTakenDown", e => !e.IsTakenDown)` in `OnModelCreating`. Public reads go through the
filter automatically. Author views and mod review paths use `IgnoreQueryFilters(["IsTakenDown"])` (one
deliberate exception: the pending-submissions queue keeps the filter on, so a taken-down story never
reaches approve/reject — §"Story Lifecycle"). The
filter composes alongside `"ContentRating"` and `"GroupAudience"` on entities that have multiple filters.
See `content-safety.md` "Content Removal" for the column naming rationale and moderator filter behavior.

**`IModeratableContent` interface.** `ServerModerationWriteService` loads via a single per-type switch
(`LoadModeratableAsync`) then mutates through the interface — no repeated switch per operation.

**The entity carries current state; the `Report` row carries history** — no takedown-history table,
and what a takedown reversal must do: `.claude/rules/features/moderation.md`.

### `ActiveReportCount` — what it means

What `ActiveReportCount` counts: `.claude/rules/features/moderation.md` §"Sibling-report
auto-resolution". It is a derived counter; `ContentCounterRecalculator` reconciles it with the same
predicate as the partial index `ix_reports_open_target`.

**`AdjustActiveReportCountAsync(type, id, delta)`** is the single authority on mutating it: a
per-DbSet `ExecuteUpdateAsync` on the unfiltered write context, a no-op for `Message`. Never
increment or decrement at a call site.

### Report submission (`SubmitReportAsync`)

- **Primary write first, counter second** (`.claude/rules/layers/services.md` §"Counter
  transactionality wording").
- **One open report per reporter per target.** The partial unique index
  `ix_reports_open_reporter_target` enforces it; the service checks first and also catches the
  index's `23505` on save (the race), answering both with `ModerationValidationException`. Once that
  report is resolved the reporter may file again. Anonymous reports are not deduped: a NULL reporter
  is distinct in the index. The index is also what makes the sibling-report ruling's "notify every sibling reporter"
  exactly-once by construction.
- **A target is reportable only by someone who may see it, a takedown apart** (kind (g)): each type's
  arm asks that type's guard (`identity-and-authorization.md` §"Parent-visibility guards"). A `Message`
  is visible only to a participant of its conversation: `.claude/rules/features/moderation.md`.

**Report entry points.** Every type in `AllowedReportTargets` has at least one UI entry point that
opens the page's `ReportDialog`. The rules for every wiring:
- A host passes `OnReport` only when the viewer is signed in (`.claude/rules/layers/components.md`).
- The leaf hides the control on the viewer's own content.
- `ReportDialog`'s reasons load is a catch site like its submit (`.claude/rules/layers/error-handling.md`).
- Not wired, as a scope boundary: site announcements, on `NewsPage`'s cards and on `BlogPostPage`
  (moderator-authored; whether they are reportable is an open owner call — the API still accepts a
  `BlogPost` report on one, as it always has), and the rec cards on `DeepDiveTab`, `ExploreTab` and
  `CommunitySpotlightDisplay` (every rec stays reportable from its story's `RecommendationSection`).

**`ReportedUserId`** — what it means, that it is a snapshot never re-resolved, and the `Group` arm:
`.claude/rules/features/moderation.md` §"Report reported-user column + takedown-reversal
ratification". Every producer sets it: submission (resolved), and the moderator-filed rows. Three of those
(`ApplyAccountActionToUserAsync`, `SetCanAutoApproveAsync`, `ReinstateUserAsync`) set it to their
target account. The fourth, `AssignGroupAdminAsync`, does not: its target is a group, so it records
the Group arm's founder snapshot (`groups.creator_id`, often NULL), never the member it promotes.
- **One resolver, two forms.** `ResolveAnswerableUserIdAsync(type, id)` returns `int?`; its default arm
  **throws**, so a new `ReportedEntityType` member fails loudly until it gets its arm. Submission uses the
  nullable form and never throws on NULL. The account-action path wraps it —
  `ResolveActionTargetUserIdAsync` — and throws `ModerationValidationException` on NULL.
- **The per-user history** outlives its targets, so a row whose target no longer materializes is kept
  and labelled `[deleted {type}]` with no link.

### Resolve paths — lock, guard, then transition

`ResolveNoActionAsync`, `ResolveWithRemovalAsync` and `ApplyAccountActionAsync` each run inside one
`WriteTransaction.RunAsync`. Each path opens with
`LockResolvableReportAsync`: `SELECT * FROM reports WHERE report_id = … FOR UPDATE` via `FromSql`
(materialized with `ToListAsync`, never composed further — EF would wrap the locking query as a
subquery). The row lock serializes a second moderator: they block, then read the committed status and
are refused — so the counter is decremented only on the actual transition, without a concurrency
token. The counter adjustment runs **inside** the transaction (the row lock needs one anyway).
**Notifications run after `RunAsync` returns, never inside the retried delegate**, each in
its own best-effort `try/catch`. A `ClaimReportAsync` claim is triage bookkeeping, not a lock.

### Sibling closing on removal

What `ResolveWithRemovalAsync` closes, why, and the consequences accepted:
`.claude/rules/features/moderation.md` §"Sibling-report auto-resolution".
- **A `User` target is refused** ("User reports are resolved with an account action, not a removal" —
  `ApplyRemovalAsync` has no `User` branch).
- The primary report row is tracked and excluded from the siblings' bulk update (no
  tracked-versus-set collision). Nothing is deleted from `reports`.
- **A standing takedown answers a report**, as a standing ban does: a soft removal of content taken down
  by then keeps that takedown's reason and date and tells its author nothing, and the moderator's reason
  stays on the reports.
- **A hard delete clears the target's TPT dependents first**, inside the same transaction. See
  §"Hard deletes of content parents".

### Zombie reports — closed at the source

Reports carry no FK to their polymorphic target, so a report outlives a target destroyed outside
moderation — and the queue silently drops rows whose target no longer materializes, leaving them Open,
invisible and unresolvable. **Close them where the target is destroyed, in that transaction, never by
a later reconciler** (the user-deletion ruling's "clean up at the source where the source is knowable and transactional";
the counter reconciler recomputes counts, not statuses). The helper is
`ReportLedger.CloseForDestroyedTargetsAsync(db, type, ids, note)`: one `ExecuteUpdateAsync` setting
`ResolvedNoAction`, a NULL moderator, `DateResolved = now` and the note.
**No notification and no counter call** — the counters die with their rows, and both outcome texts
(81, 82) would claim a moderator review that never happened. `ResolvedNoAction` with a NULL moderator is
the honest ledger entry: `ResolvedActionTaken` would read as a prior sanction in the reported-user ruling's history (the ban
signal), and the NULL moderator plus the note distinguish it from a moderator's "no".
- **Not wired:** the author self-delete sites (comment, recommendation, blog post, site
  post, chapter, the story delete) and the TPT child comments a hard delete destroys. Each is a
  one-line call.

### Account actions — target resolution and the report-as-audit-record rule

**Every account action leaves a `Report` row, and that row IS the audit record.** There is no separate
moderation-action table: `ModeratorUserId`, `ModeratorAction` (with `SuspendedUntilUtc`, a suspension's end),
`ActionTaken` and `DateResolved` live on `Report`; what a new path stores in them is the `DEFAULTS.md` line
"Where it is stored what a moderator did". Two consequences bind all new work:

1. **A moderator acting without a member report creates one.** `ApplyAccountActionToUserAsync` opens a
   `Report` and resolves it in the same unit of work — `ReportedEntityType.User`, `ReporterUserId = modId`,
   `ReportedUserId = target`, `ReportStatusId = ResolvedActionTaken`. **`ReporterUserId ==
   ModeratorUserId` is what marks a report as
   moderator-initiated** — do not add a flag column or a synthetic "Moderator-initiated" `ReportReason`
   seed row; the moderator picks a real reason from the existing seeded set, which is more useful in the
   audit trail than a generic one. Because the row is opened and resolved together, `ActiveReportCount`
   is untouched (no +1/−1 pair).
   **Auto-approve revoke/restore follows the same rule.** `SetCanAutoApproveAsync` is a
   moderator-initiated action on a user, so it files the same kind of row: `User` target,
   `ReporterUserId == ModeratorUserId`, `ResolvedActionTaken`. An unchanged value is
   refused, as Reinstate refuses an active account. No notification (owner silent). Restore exists because a one-way moderator lever is
   the "irreversible in-app" defect class. See §"Story Lifecycle" for what the flag gates.
   **The second row shape — a moderator action on a group.** `AssignGroupAdminAsync` (§"Group
   Membership and Role Model") files the same opened-and-resolved row with a `Group` target, reason
   **Other** (no misconduct reason fits an administrative assignment) with **mandatory notes**. No
   `ActiveReportCount` call: groups have no counter. **`Group` is a ledger-only `ReportedEntityType` until what a moderator can do with a Group report is decided:**
   it is not in `SubmitReportAsync`'s allow-set and no "report this group" control exists,
   because nothing defines what a moderator could do with a member-filed Group report
   and such rows would be queue zombies. Every Group row is born resolved, so the queue offers no action on it.
2. **The action's target user is resolved from the report, not assumed to be the report's target:**
   `.claude/rules/features/moderation.md`.

**The report-driven account action is a resolve path** (the lock and guard above; it tells a member
reporter the outcome — spec §5.21 "reporters always learn the outcome").

**The account-status transition table.** Enforced in both `ApplyAccountAction*`
entry points before any mutation. A *live* suspension is `Suspended` with `SuspendedUntilUtc > now`.

| Action | Allowed from | Refused |
|---|---|---|
| Warn | Active, Warned, an expired suspension | a live suspension *(derived)*; Banned |
| Suspend | any status except Banned; re-dating a live suspension is allowed | Banned; a missing or past end date |
| Ban | any status except Banned | Banned, on the moderator-initiated path (*derived*: a second type-74 row). On the report-driven path a Ban on a banned account is **not** refused — see "A standing ban answers a report" below. |
| Reinstate | Warned, Suspended (live or expired), Banned | Active |

- **Banned is leavable only via Reinstate:** `.claude/rules/features/moderation.md` §"Account-Status
  Enforcement".
- **An administrator's account is warned, suspended or banned by an administrator only**
  (`EnsureMaySanctionAsync`), from a report too; any moderator may still reinstate one, and answer a report
  about one with a standing ban.
- **An action holds only for the standing the page showed,** the status and a suspension's end, which it
  names; another decision made since is refused after the table's own refusals (`DEFAULTS.md` DF-0069).
  A suspension that has only run out since is no decision.
- **A standing ban answers a report** (*derived*), whatever standing the page showed. `ApplyAccountActionAsync(report, BanUser)` on an
  account that is already banned resolves the report against the ban in place: `ResolvedActionTaken`,
  the moderator's reason, −1 on the count, and 81 to the member reporter — but no status write, no
  security-stamp bump and no second 74. Without it, account actions closing no siblings plus
  Warn/Suspend refused on Banned plus removal refused for a `User` target would leave every other
  report about a banned account closable only as "no action" (82) — a false outcome for the reporter,
  and a `ResolvedNoAction` row in the per-user history. The moderator-initiated path keeps the
  refusal: it has no report to answer.
- **`SuspendedUntilUtc` is set only when the resulting status is `Suspended`, and cleared to NULL
  otherwise.**
- **`ReinstateUserAsync`** — the only path that writes `Active` back, with one opened-and-resolved
  moderator-filed `Report` (`User` target, reason **Other**, the administrative-row precedent).
  `ActiveReportCount` is untouched; no security-stamp bump; **no notification** (no type exists).
  Both `ApplyAccountAction*` paths take a warning, a suspension or a ban, and refuse every other
  `ModeratorActionType`, `ReinstateUser` included.
- An expired suspension's row does **not** go back to `Active` on its own (`security.md`, "no lazy restore").
  What shows a standing takes it for over (`AccountStatusDto.Now`), the moderators' page too, which offers no
  Reinstate for one.

### Exception translation in these files

The 401-instead-of-404/400 class is fixed **at the throw sites**, not in the shared
`EndpointHelpers` table: a client-supplied id of the row the request acts on that does not exist is
`SingleOrDefaultAsync(...) ?? throw new KeyNotFoundException(...)` (404), and a business rule, or a
lookup id the request carries that does not exist (a report reason, a platform), is the feature's
validation exception — `ModerationValidationException`, or `ExternalVerificationValidationException` (400).
`InvalidOperationException → 401` stays the auth safety net (`ActiveUserContextExtensions` says "do not
change it"; `layer5-wasm.md` §"The Error-Translation Contract"); precedent:
the typed `*ValidationException` route.

## Synchronous Inline Badge Awards

A write service that triggers a badge-eligible event calls `IBadgeWriteService.AwardAsync` after the
primary `SaveChangesAsync`, **best-effort** — inside a `try/catch` so a badge failure never rolls back
the primary operation. `AwardAsync` is **idempotent** (no-op if already earned); the caller does NOT
need a separate "has badge" check first.

**No tiers.** A badge is earned at **≥1** and displays its `UserBadge.EarnedCount`. The tier paradigm had no design
provenance (traced to a single unrequested AI transcript turn, never revisited) and a published threshold is definitionally a
grind target. Anti-farm protection now lives at the **gate** (the event itself must require another
person's cooperation — an acknowledgment accepted, a lineage link approved), not at a count.

**Pattern:**

```csharp
// After primary SaveChangesAsync + counter PostCommitCounter.MoveAsync:
try
{
    // The stored event earns the badge, never the counter, whose move may have failed: the recompute corrects the
    // counter and awards nothing (CounterFailureTests asks it of each badge with a counter). AwardAsync reads the
    // counter itself and keeps UserBadge.EarnedCount in step with it, 1 at the least.
    await badgeService.AwardAsync(targetUserId, SiteBadges.SomeBadge, 1);
}
catch (Exception ex)
{
    logger.LogWarning(ex, "Badge award failed for user {UserId} — swallowed.", targetUserId);
}
```

**Anti-self-farm guard:** when the mechanic is social (e.g., a reader marking a recommendation
helpful, an author crediting a beta reader), guard `actorId != beneficiaryId` AND
`nullableFk != null` **before** incrementing or calling `AwardAsync`. Violations skip silently — no
throw, no log.

**A write service MAY depend on `IBadgeWriteService`** (inject it in the primary constructor; no DAG
cycles since `IBadgeWriteService` depends only on `ApplicationDbContext` /
`ReadOnlyApplicationDbContext` and `IActiveUserContext`).

**Newly awarded badges are visible by default.** The curation UI lets users hide or reorder.

## UserStats Updates

**The contract is "post-commit, recompute-corrected"** (why, the order rule, and the accepted cost:
`.claude/rules/layers/services.md` §"Counter transactionality wording"). A counter is moved in a
second, separately committed `ExecuteUpdateAsync` *after* the primary write's `SaveChangesAsync`.

- **The row is stored with the account** (`CanalaveUserStore.CreateAsync`, which every
  `UserManager.CreateAsync` comes to): the update changes nothing, without a word, where a member has none.
- **It runs in `PostCommitCounter.MoveAsync`** (`Server/Data/PostCommitCounter.cs`, whose doc comment says
  why; `PostCommitCounterTests` finds one that does not): a failure is logged as a warning, and the write,
  which is stored, still answers as accepted. A read that only the counter needs is made in it, or before
  the write.
- The moderation resolve paths move `ActiveReportCount` *inside* their lock transaction, committed
  together with the status flip and never ahead of it (§"Resolve paths — lock, guard, then
  transition"). That satisfies the order rule; it is not an exception to it.
- **The counter's own `ExecuteUpdateAsync` stays outside a `WriteTransaction`**, unlike the statement it is
  gated on (§"Command Path (Writes)"). One run again after a lost reply counts twice: the same transient
  drift, and it heals the same way.
- `User.ApprovedStorySubmissions` is a record of a decision rather than a counter, outside this
  contract (§"Records of a decision are not counters").

The reconcilers are `UserStatRecalculator` for `user_stats` and `ContentCounterRecalculator` for the
content counters. Both run from the daily `UserStatRecalculationWorker` (§"Recalculation worker").

### Counter recompute principle

**Every denormalized counter is *derived*:** `.claude/rules/layers/services.md` §"Counter recompute
principle" (no authoritative counter class, the falling counts that are correct, the manual-grant
boundary).

Named so they are not mistaken for counters:
- `chapter_contents.word_count` is a function of its own row, computed on save (§"Word Count Is
  Computed Server-Side").
- `site_daily_stats` is an L8 snapshot, an append-only historical record. A recompute would rewrite
  history.
- `UserStats.SpotlightCount` has no defined question until its producer exists. It is deliberately
  left out of the recompute.
- `User.ApprovedStorySubmissions` (§"Records of a decision are not counters").

**Zero-count badges are hidden at display, not deleted** (`.claude/rules/layers/services.md`). The
owner's curation read (`GetMyBadgesForCurationAsync`) still returns a zero-count badge. Manual grants carry
`EarnedCount = 0` by design and always display. Every display projection applies the one shared
expression `SiteBadges.IsDisplayed`, as `UserBadges.AsQueryable().Where(SiteBadges.IsDisplayed)`. It
covers both `DisplayOrder > 0` and the zero-count rule, so a new display site never re-types it.

### What a hard delete takes off

**At once, after the commit,** every row that goes, off the count of each member it stood in, whoever deletes
it: a story with its words, its recommendations (its author's count and their givers'), its comments and what
readers did with it (`StoriesRead`, `StoriesInProgress` and `StoriesIgnored`, and its author's
`FavoritesOnStories`); a blog post of any subtype with its comments; a recommendation; a comment; and, with an
account, the comments on its profile, the follows both ways, its favorites, and, off the counts of what they
were given to, its likes and the recommendations it said had helped it. `DeletedContentCounters`
(`Server/Profiles/`) does it for content, for a member's own delete and for a moderator's alike, from what
`TptDelete` read or removed; `UserDeletionService` does it for an account, from what its own statements removed,
never leaving a row that stands in a count of what stays to the cascade. `UncountedWriteTests` (Unit) finds a
method that adds or deletes a row counted for a member and moves no count, never one that moves only some of
them; `DeletedContentCounterTests` (Integration) refuses a counter over what goes with an account by the
cascade that its list does not name.

**Left to the reconciler, which lowers each count to the extant rows on its next pass:**
- what the counter ruling names as needing no code (`.claude/rules/layers/services.md` §"Counter recompute
  principle"), the comments of a deleted chapter and the `RecommendationSuccessesEarned` of those whose
  recommendations had helped a deleted account among them;
- the counters that only the reconciler fills.

### Counter mutation rule — all denormalized counters

Every denormalized counter must be adjusted with an **atomic** `ExecuteUpdateAsync`:

```csharp
// ✓ Correct — one SQL `SET counter = counter + delta`; concurrent callers can't collide
await PostCommitCounter.MoveAsync(logger, nameof(Recommendation.LikeCount), id, () => writeDb.Recommendations
    .Where(r => r.RecommendationId == id)
    .ExecuteUpdateAsync(s => s.SetProperty(r => r.LikeCount, r => r.LikeCount + delta)));

// ✗ Wrong — tracked read-modify-write; two concurrent readers both see the old value → lost update
rec.LikeCount++;
await writeDb.SaveChangesAsync();
```

The tracked `++` form reads a value into memory, increments it, and writes it back. Two concurrent
callers reading the same stale value both produce the same written result: one increment is lost.
`ExecuteUpdateAsync` issues a single `SET like_count = like_count + delta` that the database
serializes correctly under any isolation level.

- **Return the landed value by re-reading it.** A method that reports the new count (the three
  like calls) reads it back after the `ExecuteUpdateAsync`, in `PostCommitCounter.ReadAsync`: null where that
  fails, and the page keeps the count it shows. It never returns "the value it loaded
  plus delta", because that is a pre-update read and it is wrong under concurrency.
- **An absolute recompute-on-write is not a ±delta and is permitted.** `RefreshStoryWordCountAsync`
  sets `Story.WordCount` to a freshly summed total rather than adding to it, so there is no lost update
  to lose. The author's `WordsWritten` still moves by the computed delta, atomically.

### Records of a decision are not counters — `User.ApprovedStorySubmissions`

`User.ApprovedStorySubmissions` (with its companion flag `User.CanAutoApprove`) is **a record of a
decision, not a derived counter**, and **monotonic**: `.claude/rules/features/stories.md` §"Author
story deletion (archive permanence)" and `.claude/rules/layers/services.md` §"Counter recompute
principle". It has **no recompute**, and it lives on `AspNetUsers`, not `user_stats`, so
`UserStatRecalculator` can never "correct" it. Its `+1` is committed **atomically with the approve
status flip**, in one transaction, **because** no recompute exists to heal a split — the one place in
the counter family where the post-commit contract deliberately does not apply. Full lifecycle
context: §"Story Lifecycle".

### Recalculation worker — mirror the wired formula

A recompute aggregate must reproduce the **exact** semantics the real-time delta path maintains, not
just "COUNT the obvious rows" — otherwise the worker fights the increment path and "corrects" a
value that was already right.

Recompute is set-based raw SQL (`UserStatRecalculator`, `Server/Profiles/`), following
`SiteDailyStatAggregator`'s style — one `UPDATE ... FROM (SELECT ... GROUP BY owner_id)` per counter
family, not a per-user loop. Step 1 inserts any missing `UserStat` rows first, for an
account that was not stored with one (§"UserStats Updates").

**Direction of authority.** "Mirror the wired formula" is a rule for *writing* a recompute: it must
not invent a different question. When the two disagree, **the recompute is the definition and the
wired path is the defect.** Two disagreements are expected and are not defects: the transient window
between a primary commit and its counter statement, and the falls left to the reconciler (§"What a hard
delete takes off"). Any other *permanent* disagreement means the wired path computes a different function
than the recompute, and each pass oscillates instead of converging. The fix goes in the write path; a
floor-at-zero clamp hides the symptom and leaves the oscillation, so it is rejected
(`.claude/rules/features/groups.md` §"Does creating a group count as joining?"). The test shape is `testing.md` §"Counter convergence".

**Worker order.** `UserStatRecalculationWorker` runs `ContentCounterRecalculator` **before**
`UserStatRecalculator`, in the same loop iteration, because `WordsWrittenAgg` sums
`stories.word_count`, which the content pass corrects. Each pass has its own try/log, so one failing
does not block the other. `ContentCounterRecalculator` (`Server/Profiles/`) has the same shape as its
sibling. For each counter it runs an `IS DISTINCT FROM`-guarded `UPDATE t SET col = agg.value FROM (agg)` and a
zero-unmatched `UPDATE t SET col = 0 WHERE col <> 0 AND NOT EXISTS (agg)`.

### Transition-delta rule for UserStoryInteraction-derived counters

`ServerUserStoryInteractionWriteService` toggles boolean columns (`IsFavorite`, `IsCompleted`,
`IsIgnored`, etc.) rather than appending records. A simple ±1 on every call would double-count;
the correct rule is **increment or decrement only when the boolean flips**:

```csharp
// Before writing:
bool wasFavorite = row.IsFavorite;
row.IsFavorite = update.IsFavorite ?? row.IsFavorite; // null: the caller did not change it

// After SaveChangesAsync:
bool willBeFavorite = row.IsFavorite;
if (willBeFavorite && !wasFavorite)
    // +1 FavoritesOnStories on story.AuthorId
else if (!willBeFavorite && wasFavorite)
    // −1 FavoritesOnStories on story.AuthorId
```

The same flip-check governs `StoriesRead`/`StoriesInProgress`/`StoriesIgnored` — each maps to one
boolean column (`IsCompleted`, `HasStarted`+`!IsCompleted`, `IsIgnored`); the counter moves only
when the effective derived state actually changes. Never increment/decrement if the boolean is being
written to its current value (idempotent call from an optimistic-UI retry).

**Capture the `was*` values after the ensure-row re-read.** A create site that found no row inserts one
with `ON CONFLICT DO NOTHING` and then re-reads the tracked row (§"Check-then-act posture"). The
`was*` / `hadStarted` captures, and `StoreCompletionAsync`'s already-complete early return, are taken
from the re-read row, so the loser of a create-create race computes its transition against the
winner's committed state. Under true concurrency two callers can still both see the same "before"
and both apply one flip's delta: the counters are a cache, and the recompute heals them. Do not lock
to defend them (`.claude/rules/layers/services.md` §"Check-then-act posture per family").

### `IsCompleted` auto-producer — durable direct write, never the reading buffer

`IsCompleted` has two producers: the interaction panel (`SetUserStoryInteractionStateAsync`, "mark as
read elsewhere") and the application-side one for spec §5.12's *"set `IsCompleted` when the user reads
the last chapter of a story the author has marked Complete."* The second is
`ServerUserStoryInteractionWriteService.StoreCompletionAsync`, which
`IUserStoryInteractionWriteService.MarkCompletedAsync(int storyId, int chapterId)` runs for the reading page, and
`ServerChapterReadMarkWriteService` runs for a manual read-mark, in the mark's own transaction.

**Mirrors `MarkStartedAsync` exactly, for the same reason.** `HasStarted` is set by a durable direct
write triggered from the reading page at Ch.1 ≥90% scroll — deliberately bypassing the
`ReadingProgressBuffer`/`ReadingProgressFlusher`, because that buffer's contract is *loss-tolerant,
high-frequency, coalescable* signals only ("deliberate actions… take the durable direct-write path,
never this buffer"). Story completion is just as durable and load-bearing (it drives the Completed
bookshelf tab, `StoriesRead`/`StoriesInProgress`, and the spoiler-reveal gate), so
`MarkCompletedAsync` is built the same way. **The reading-progress buffer/flusher are never touched
by this producer.**

**Gate — Completed stories only, by their last published chapter.** `StoreCompletionAsync` takes the
chapters that were read and asks at the write, for both callers, whether the story is Completed and its
last published chapter is among them: what a page showed when it was read is old once a chapter has been
published since. For an ongoing story, "caught up with everything
published" stays the existing query-time computation (`user_chapters_read < PublishedChapterCount`) —
never a stored-flag auto-set. This is deliberate: the V3 reading-status design already considered and
rejected a stored `CaughtUp` state specifically because it required a publish-time background worker to
un-set it when a new chapter posts. Gating the producer to Completed stories keeps that worker
unnecessary — an ongoing story publishing a new chapter never needs any completion state touched.

**No auto-clear.** `StoreCompletionAsync` only ever sets `IsCompleted = true`; nothing clears it
automatically. The rare case of a Completed story reopening and gaining a new chapter accepts brief
staleness (a previously-auto-completed reader stays marked complete) rather than reintroduce the
rejected publish-time worker. The flag remains user-mutable via the panel.

**Idempotent.** No-op if the row is already `IsCompleted = true` (no double counter increment), and
`MarkCompletedAsync` is a no-op for anonymous callers. Why the start carries the matching `StoriesInProgress` +1:
`.claude/rules/layers/services.md` §"`IsCompleted` auto-producer".

### Check-then-act posture

**The classification test — apply it to every new check-then-act write path**, and why declarative
and procedural hardening are not the same thing: `.claude/rules/layers/services.md` §"Check-then-act
posture per family". The post-commit, recompute-corrected counter contract (§"UserStats Updates") is
what makes this posture coherent: the healing path, not the write path, is where counter correctness
lives.
- **A visible 500 is never a posture.** A create-create race that crashes is hardened regardless.

**The poll single-choice restructure.** Every constraint that makes the single-choice guard and the
`ConfigLocked` rider sound, and why they hold under concurrency, is documented on
`PollVoteConfiguration` (`BlogPostConfigurations.cs`); the locks by which a vote, an edit and a delete
never meet one are documented on `ServerPollWriteService`.

**`AllowMultiple` is a key column, so the one legal change is set-based.** EF holds every key property
read-only once saved and refuses to configure it otherwise (`layer1-data-model.md` §"Column
Conventions"). `UpdatePollAsync` therefore writes a pre-vote mode change with `ExecuteUpdateAsync`
inside its transaction. The tracked poll then holds the old mode until the `WriteGate` clears the
context at the end of the call, so nothing after that write in the call reads the mode from it
(§"Read-Context Concurrency: Factory Per Method" → "Set-based writes leave a call's tracked copies
stale"). A future writer that assigns `AllowMultiple` on a tracked
poll fails loudly in EF, which is the intended tripwire.

**Not covered — the other three locked fields.** `AnonymityMode`, `ResultsVisibility` and `DateOpened` also
freeze at the first vote, but only through the edit's `hasVotes` check, which holds because the edit and every
vote lock the poll first. The check-then-act ruling's rider names `AllowMultiple` only. Under the
classification test `ResultsVisibility` and `DateOpened` read as policies (no tally or name is wrong when they
move), but an `AnonymityMode` changed by a writer that skips the check publishes the names of those who voted
under `Anonymous`. That is arguably a constraint; the same FK would cover it with one more column.

**Stated-soft limits (the check-then-act ruling's conditional, written down so it is not left implied).** That ruling said the counter-recompute ruling
"owes recompute paths for `IsHiddenGem`, `IsHighlightedByAuthor`, and vouch counts", and that if it
declines to fund them the three families are "stated-soft with no corrective". The counter-recompute ruling never mentions the
limits: its build scope lists seven counters and none of them is a limit. The build read that
omission as the decline. **That reading is an inference, not an owner ruling**, so the owner can still
fund a corrective. None of the three has a denormalized value to recompute: each check reads a live
`COUNT(*)` every time. So they are **stated-soft with no corrective**:
- Overshoot is bounded by the number of concurrent requests. It persists until the owner removes one.
- The next action at the limit is correctly rejected, so enforcement heals itself.
- There is **no corrective sweeper**. The reason is an analogy to the counter-recompute ruling, not something it ruled. That ruling rejected
  letting the recalc delete zero-count badge rows because that "hands a background worker the power to
  destroy user-visible state". An un-designating sweeper would do the same to a gem, a highlight or a
  vouch.

The limit checks themselves: §"Recommendation Write Conventions" → "Count-limit enforcement", and
`ServerFollowingWriteService.VouchAsync`.

**Advisory locks are not banned** (`.claude/rules/layers/services.md` §"Check-then-act posture per
family"). A new one must clear that bar and be recorded; the one on record is
`SpotlightLocks.BookingLockSql` (`DEFAULTS.md`).

**The ensure-row mechanism (USI).** A tracked-create site in `ServerUserStoryInteractionWriteService`
that finds no row goes through `EnsureRowAsync` (`INSERT … ON CONFLICT DO NOTHING`, then a tracked
re-read) and `EnsureDatePartitionAsync`; their doc comments carry the traps (the single source of
defaults, the all-false row that commits on its own, the re-read that finds nothing, never
`FirstAsync`). The ensure-insert runs **after** the raise guard, because it is a mutation. Any other
race a write there loses on the pair to the same user's write starts it over through
`RetryLostRaceAsync`, whose doc comment carries its traps.

**A write that can lose a race resolves it in its statement, never with a check or a load first.** A
join-row create is an `INSERT … ON CONFLICT DO NOTHING` and a delete a set-based
`ExecuteDeleteAsync`; a counter, notification or answer that depends on the write is gated on its
rows-affected. Where the loser is refused or takes another name instead, its check and its save run in one
`WriteTransaction.RunAsync`: a unique key broken by what another request stored after the check starts it over, and
the check then finds that row and answers. It finds it only by comparing as the key does, for each name it tries where
it looks for a free one: a name stored as typed that a query looks for whatever its case is compared as it is stored,
cleaned and trimmed, both sides put in lower case by the database (`EF.Parameter(name).ToLower()`), over a unique index
on the column in lower case (`layer1-data-model.md` §"Column Conventions"). A write may instead look under a lock that
every write to those rows takes first, or catch the key by its name (`DbErrors.IsViolationOf`). A new unique key is
placed in `UniqueKeyTakenMidWriteTests`, and a new write to one that is there gets a case. The catch for a parent deleted between its check and the
insert names the constraint too, answered as the check answers a missing one; a write that locks the parent first may look for it
again under the lock instead, and one that takes a set of parents locks them
(`FOR KEY SHARE` or stronger, by id) before it inserts and leaves out those already gone. A new foreign key to a row
the site deletes is placed in `ParentDeletedMidWriteTests`. A username, an address, an outside sign-in,
an authenticator token or a passkey stored through Identity needs no catch: `CanalaveUserStore` returns
its refusal (`AccountKeyTakenMidSaveTests`). Any other key of the account tables, a role given twice at
once among them, still throws. A number read as `MAX + 1` cannot be
resolved in the statement at Read Committed: its create locks the parent row (`FOR NO KEY UPDATE`)
before the read, so the next create waits and reads the number after it, while the unique index stays
the guarantee.

**A change of status decided on a loaded row locks that row before it loads it** (`FOR NO KEY UPDATE`, or the lock
its cluster shares, inside `WriteTransaction.RunAsync`), unless its statement names the status it may leave
(`WHERE status_id = Pending`) and a refusal, a counter or a notification goes by its rows-affected. On a plain load,
the second of two decisions at once replaces the first, which its actor was told had been stored. A change of a poll's
closing date locks the poll so too, and one of a story's or a version's rating, or of a chapter's default version, the story.
`UnlockedDecisionTests` finds a method that sets one of these on a loaded row, or compares it with `==`, `!=` or `is`,
and saves it, without a lock.

**A tracked save whose row was deleted since it was read answers as the same call does once it is gone.**
`ApplicationDbContext` turns EF's `DbUpdateConcurrencyException` into `RowDeletedException`, a
`KeyNotFoundException`, so an edit or a delete of one record needs nothing: it answers 404. A save that also
changes or deletes rows beside its record (a list renumbered whole, a sweep, a loaded child collection) loads
them inside `WriteTransaction.RunAsync`, which starts over on what is left when one of them goes, or catches the
exception and answers for itself. An edit that rebuilds its record's child rows locks the record there before it
loads it (`FOR NO KEY UPDATE`): a second edit then waits, and the children's foreign key or unique index never
fails first. An `ExecuteUpdate` that edits a record checks its rows-affected, unless the call accepts work already
done. A new write that gives an answer of its own gets a case in `ParentDeletedMidWriteTests`.

## Site Settings (`ISiteSettingsReadService`/`ISiteSettingsWriteService`) — DB-Backed Mod-Editable Runtime Knobs

`SiteSettings/` is a cross-cutting cluster (see `SKILL.md` "Code Organization"): **runtime tuning
values mods change from a mod surface without a deploy.** Distinct from `appsettings` (deploy-time
config: connection strings, provider switches — things only an operator changes) and from
`Profiles/` user settings (per-user).

- **Entity:** the string-key lookup pattern (`layer1-data-model.md` enum/lookup framework). Values
  are stored as strings; typing lives in the service accessors.
- **Keys, defaults and ranges live in Core** (`SiteSettingKeys` in `Core/SiteSettings/`): each key
  constant is paired with its default value and has an entry in `SiteSettingKeys.All` with the range
  its value is held to. The EF seed, the read-fallback, the write's refusal, the mod page's inputs and
  the `ck_site_settings_value` check all take them from there — one source of truth, and a
  missing/unparseable row degrades to the default instead of throwing. A new setting or a changed
  default or range therefore needs a migration.
- **CQRS split as usual** (write inherits read). The write side calls `RequireModerator()` (the
  `ServerModerationWriteService` pattern) — mod-gating is enforced at the service, the `[Authorize]`
  on the mod page is affordance. Add typed accessors when a non-int knob appears, don't pre-build
  them.
- **No caching.** Reads are single-row PK lookups on tiny tables; the whole point is that a mod
  edit takes effect on the next read. Revisit only with measured need.
- **Editor UI lives on the consuming feature's mod surface** (e.g. `ModSpotlightPage` edits the
  spotlight knobs) — there is no central "all settings" page; a knob without a feature surface has
  no reason to exist.

## Community Spotlight — Slot Allocator Seam + Block Booking

Which sources govern the spotlight's requirements: `.claude/rules/features/spotlight.md`.

**Two entities, two concerns** (`Core/Spotlight/`): `SpotlightSlot` is the *entitlement* (who was
granted the right to spotlight, by which source, redeemed or not); `CommunitySpotlight` is the
*placement* (which story + optional recommendation occupies which booked block). Never conflate
them — the donation era changes only how slots are granted, never what a placement is.

**The seam — `ISpotlightSlotAllocator`** (`Core/Spotlight/`). The mod-grant implementation enforces
`RequireModerator()` for `SpotlightSlotSource.ModAward` and the monthly grant cap;
`SpotlightSlotSource.Donation` throws until the payment pipeline lands — the enum value and
`SpotlightSlot.PaymentId` are the reserved seam, not dead code. Slot grants do not expire (revoke is
the mod escape hatch).

**Block grid is computed, never stored.** `SpotlightBlocks` (`Core/Spotlight/`, pure static — the
`ChapterText.CountWords` precedent) owns the grid math. A block's booked count is a query
(placements overlapping the block), so changing `PositionCount` or `BlockDurationDays` requires no
data rewrite — existing placements keep their concrete `StartDate`/`EndDate`.

**Redemption is the concurrency-sensitive write.** `RedeemSlotAsync` validates inside one
`WriteTransaction` serialized by the booking advisory lock (`DEFAULTS.md`). Two users racing for the last
opening in a block must not both succeed — count-then-insert is only safe under the lock.
Validation is server-authoritative; UI affordances are not gates: no self-spotlight (the UI's
`StoryTitlePicker ExcludeStoryId` can't express "all my stories", so this is service-enforced); an
optional recommendation may come from **any** recommender — self-recommendation is allowed; only
self-*story* is banned; the per-story cooldown runs around the new window in both directions — it
also prevents double-booking the same story into overlapping blocks. No `IWriteRateLimitService` on
redemption — the consumed slot *is* the rate limit; grants are mod-gated.

**Display reads join through the navs so the viewer's filters do the work.** The homepage read
projects through the required `Story` nav and optional `Recommendation` nav on the read context —
`ContentRating`/`IsTakenDown` named filters apply to the joined entities, so a placement whose story
the viewer can't see simply drops out (conditionality kind (g), `identity-and-authorization.md`
§"Parent-visibility guards"), and a taken-down recommendation nulls back to the blank-rec display
state. Composition for presentation: `IStoryReadService.GetListingsByIdsAsync` for the story cards,
`IRecommendationReadService` for rec DTOs — the spotlight service never re-implements those
projections.

**Go-live notifications come from a worker, not the write path.** Placements are booked for
*future* blocks; `StorySpotlighted`/`RecommendationSpotlighted` must land when the window opens.
`SpotlightGoLiveWorker` stamps `GoLiveNotifiedUtc` (fires-once idempotency is the stamp, not the
dedup heuristic). A placement whose whole window elapsed while the server was down is never notified
late — the `EndDate > now` condition ages it out silently. `TestAppFactory` removes the worker;
integration tests drive the sweep body directly.

**Slot return when a story is deleted.** The rule and its reason are on `SpotlightPlacementRelease`'s
class doc. A block that is live at the moment of deletion counts as started; that is the build's
reading of "has not started" vs "already aired", flagged for the owner. `SpotlightPlacementRelease`
shares the caller's write context and so runs inside the caller's transaction, under the booking lock
(`DEFAULTS.md`). Deliberately **not** a member of `ISpotlightWriteService`: that interface is
WASM-registered. The monthly grant cap
counts `Status != Revoked`, so a returned slot is not a new grant and the cap is unaffected. Only the
author delete calls it: the moderator hard delete still leaves the slot `Redeemed`, and nobody tells
the sponsor a slot came back — both unruled.

## Naming

- Server impl prefix `Server...`, client impl prefix `Client...`.
- Async methods end in `Async`.
- Method names express query/command intent, not storage (`GetListingsAsync`, not `QueryStoriesFromDb`).
- **Location:** interfaces, server impls, and client impls each live in their feature's cluster folder
  in their respective project (`Core/{Feature}/I{Feature}ReadService.cs`,
  `Server/{Feature}/Server{Feature}ReadService.cs`, `Client/{Feature}/Client{Feature}ReadService.cs`) —
  never in a shared `ServiceInterfaces/`/`Services/` folder. See `SKILL.md` "Code Organization" for the
  legacy-folder migration rule.
