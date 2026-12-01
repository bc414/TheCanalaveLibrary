# Layer 8 — Data Mart Workers

Non-EF-Core background workers: raw SQL table creation, zero-downtime swap, recursive-CTE consumers.
These tables have NO EF Core model classes, no DbSets, no migrations.

**One documented exception: `site_daily_stats`.** It is not a rebuildable mart — it is an
append-only time-series of durable ground truth (one immutable row per completed day, never
swapped/rebuilt). It gets a normal EF entity + `DbSet` + migration so a dashboard can read it with
LINQ like every other read model; the daily worker still writes it via raw `INSERT … ON CONFLICT`,
never through the EF change tracker. See §"`site_daily_stats`" below for the full reasoning — don't
extend this exception to any other table in this layer without the same reasoning applying.

## When This Layer Applies

Data mart workers produce pre-calculated data for consumption by search and discovery features.
They operate on a different cadence than live queries — daily rebuilds during off-hours.

**Seed data for the marts** (`TheCanalaveLibrary.SeedTool`'s extended-seed track,
`SeedGraphGenerator`): uniform-random volume is NOT sufficient (co-occurrence stays near-equal noise;
graphs stay degenerate); the clustered *distribution* is what makes output human-legible.

## Workers

The discovery marts rebuild sequentially (no concurrent DDL).

The hosted worker/scoped rebuilder split is deliberate: integration tests and the dev probe
trigger rebuilds deterministically via the rebuilder; `TestAppFactory` removes the hosted worker
(same treatment as the signal-buffer flush workers).
A failed rebuild logs Error and the loop continues — the previous live table keeps serving.
Worker queries use **raw SQL via `_context.Database.ExecuteSqlRawAsync()`**, not EF Core LINQ.
Every rebuild is instrumented via `CanalaveTelemetry.Marts` (see `logging.md` §"Custom
instrumentation").

## Zero-Downtime Cache Refresh (Table Swap)

Populate a staging table via raw SQL `INSERT INTO ... SELECT ...`, then atomically swap via
`ALTER TABLE ... RENAME` within a PostgreSQL transaction. The pattern is `DiscoveryMartSchema`.

## Data Mart Tables

### `user_story_tree_search_entries` — the traversal edge list (Features 59/60)

**Narrow, not a wide boolean table** (see `.claude/rules/features/discovery.md`; the superseded
wide-boolean design is preserved in `audit/Discovery.md`; DDL in `DiscoveryMartSchema`). Rationale: the recursive CTE's access pattern is *"from a frontier of node
IDs, follow a dynamically-selected subset of edge types, both directions."* Narrow serves that as one
covering index range scan per direction (`node_id = ANY(frontier) AND edge_type = ANY(selected)`)
with exactly **two mirrored covering indexes** (`ix_tree_search_user_edge`,
`ix_tree_search_story_edge`). The PK prefix already covers `(user_id, ...)`; the User → Stories index
is kept explicit for clarity.

A wide boolean table is optimal only for single-flag access (why `user_story_interactions` is
wide — one flag per bookshelf tab); multi-type dynamic traversal over booleans would need a
`UNION`/BitmapOr across ~12 partial indexes and inflate the daily rebuild. The mart is a
read-only daily-rebuilt read model (no OLTP/HOT concerns): its shape follows its read pattern.

**IDs only.** No story attributes (rating, title, status) live in the mart; the consumer joins
results at presentation time for rating filtering + display. Traversal helpers (degree, path,
cycle-mark) are the **rCTE's runtime columns**, never stored.

**Edge taxonomy** (`TreeSearchEdgeType`): every edge worth 1 — no edge-type weights, ever;
differentiation is provenance + fan-out cap.

- **Vouch is projected, not raw**: a vouch `A→B` has no story, so the worker emits
  `(A, s, Vouch)` for every published story `s` authored by `B`. This encodes vouch's purpose
  (promote an up-and-comer's work through the voucher's discoverability). Because the vouchee's
  story count is unbounded, Vouch is **mid-tier** — not chain-of-trust. Never a live `vouches`
  join inside the rCTE; the projection is precomputed here.
- Only HiddenGem and AuthorSpotlight are hard-capped on the projection → they are the **deep /
  chain-of-trust** edges that make `MaxDegrees` 5–6 traversal tractable.

**Privacy & consent (build rules):**
- Public edges only, except: a user's **hidden favorite** is included as a plain `Favorite` edge
  **iff that user** (the edge owner, not the searcher) has `allow_discovery_from_hidden_favorites
  = true`. No separate "boosted"/"anonymous" edge type — the daily-rebuild delay plus
  IDs-only results already sever the action↔identity link, and there is no searcher-side toggle
  (no differential attack surface).
- **Anonymized recommendations** (`recommender_id IS NULL`) contribute no edge.
- Build predicate: only published/visible stories, only approved non-taken-down recommendations.
- Traversal never returns edge-owner identity.

### `also_favorited_scores` / `also_recommended_scores` — co-occurrence result marts (Feature 61)

A different *shape* from the edge list: precomputed story→story **results**, not edges (build SQL in
`DiscoveryMartSchema`). The favorites self-join includes consented hidden favorites — the same
edge-owner consent rule as the tree mart; Also-Recommended excludes anonymized recs. The mart is the
cache (see `.claude/rules/layers/services.md`, Layer 7 dissolved).

### `site_daily_stats` (Feature 62) — EF read model, not a rebuildable mart

Full audit and ambiguity resolution: `audit/Moderation.md` Feature 62.

**Shape:** an **append-only time-series of durable ground truth** — one immutable row per
*completed* UTC day, written once by the daily worker and never rebuilt. This is the opposite of
the three discovery marts above: there is no staging table, no swap, and past days cannot be
reconstructed once written (a `stat_date` row is the only record of that day's `active_users`).

**EF model (the one Layer-8 exception):** `SiteDailyStat` gets a normal `DbSet<SiteDailyStat>`
and an EF migration owns the schema — unlike every other table in this file. This is deliberate:
low-volume ground truth (~365 rows/year) with **rich time-series reads** (date-range queries,
ordering, latest-N) is exactly EF/LINQ's job, and is a poor fit for the swap-DDL machinery the other
marts need (which would fight an EF-tracked table) or for the SUM-only access pattern
`daily_story_stats` (its own migration-managed-no-EF-model neighbor) was built for. **The worker
still writes only via raw `INSERT … ON CONFLICT (stat_date) DO UPDATE`, never through the EF change
tracker** — EF owns schema + reads, the worker owns writes. State this split in the entity's XML
doc comment so no one adds a tracked write path.

**Columns — flow (`new_`, per-day) vs. stock (`total_`, as-of end-of-day):** which columns are stock
is `.claude/rules/features/moderation.md`'s rule. Where the population can shrink
(deletions/takedowns), the stored snapshot carries information a running sum of `new_` can't
reconstruct. Everything else is flow-only — a lifetime total is either meaningless
(`active_users`), already stored elsewhere (`story_views` lifetime = `SUM(daily_story_stats)`), or
cheaply derivable at read time via a windowed cumulative sum. Each column's source is
`SiteDailyStatAggregator`'s upsert SQL and `SiteDailyStat`'s docs, including `active_users`' NULL
for a day that can no longer be measured. The counters deliberately left out are in
`.claude/rules/features/moderation.md`.

**`stories_approved` is dropped:** no dated column exists anywhere on the approval path.
`Story.PublishedDate` is not an approval date: a republished story keeps its original date, and a
trusted author's submit stamps it with no approval at all. Revisit if a `DateApproved` column is
ever added for other reasons.

**Privacy stance for `active_users`/"last seen":** the stamp rides the auth-session
cookie (see `.claude/rules/features/identity.md`) — no new tracking cookie, no third party, no
logged-out fingerprinting. First-party functional data is consent-exempt under GDPR/ePrivacy; this is the same
category of "last seen" feature common to first-party community platforms, not ad-tech tracking. The
aggregate `active_users` count includes every
authenticated user regardless of setting (it reveals no individual); the *public per-profile*
"last seen on …" display alone is gated by the pre-existing `PrivacySettings.ShowActivityStatus`
toggle.

**Worker:** `SiteDailyStatWorker` (hosted) → `SiteDailyStatAggregator` (scoped) — same
hosted/scoped split as the discovery marts, but the aggregator **upserts one day's row**, it does not
rebuild a table. Raw SQL via `ExecuteSqlRawAsync`, not LINQ, matching every other mart worker's
write path. Instrumented via `CanalaveTelemetry`, matching the discovery marts. Day-boundary
comparisons via explicit UTC range parameters (never a `::date` cast, which would be
session-timezone-dependent).

**Dashboard (`/mod/stats`):** charts follow the `dataviz` skill + the element-role design system;
no external chart CDN (CSP) — self-contained rendering only.

## The Automatic Tree Search consumer (Feature 59) — rCTE conventions

The traversal runs **live at query time** against the edge-list mart (the mart precomputes edges,
never traversal results — precomputing results would explode combinatorially across
edge-selection × depth and destroy path semantics):

- **PostgreSQL 14+ `SEARCH BREADTH FIRST` / `CYCLE` clauses** for degree tracking and cycle
  handling — not hand-rolled `DISTINCT`/visited-set logic.
- Recursive term stays **lean**: node IDs + degree only; no score column (every edge is worth 1),
  no display fields. Tag filters, rating filter, and the active user's own exclusion filter apply
  **after** traversal at the presentation join.
  Accepted consequence: a mature story can be a silent *bridge* node in a SFW searcher's walk —
  it is never shown; strict "no mature routing" is a deferred future toggle.
- **Fan-out `LIMIT` inside the recursive step** protects wide mode (supernodes); deep mode is
  structurally protected by the ≤5 caps.
- **Result ordering:** each story carries its minimum degree-to-reach; the service exposes two
  sort orders over the same result set — random shuffle, or by degree ascending. No path score.
- **Path materialization** is a required service capability the *searcher* opts into per request,
  available **only when the selected edge set ⊆ {HiddenGem, AuthorSpotlight}** (the truly-capped
  edges where a single path is meaningful). Unbounded edges (Favorite, AuthoredBy, Recommendation,
  Vouch) yield combinatorially noisy paths — path is not offered there.
- Instrumented via `CanalaveTelemetry.Discovery` (`logging.md`).

**Manual Tree Search (F33) deliberately does NOT use the mart**: it is degree-1 interactive (must be
fresh; the mart is a daily rebuild) and needs edge detail (recommendation blurb, spotlight context)
the IDs-only mart cannot carry. It reads the same edge *semantics* from live tables, including the
vouch projection computed live. See `audit/Discovery.md` Feature 33.

## Layer 2 Workers (NOT Layer 8)

These workers operate on EF-modeled tables and belong in Layer 2, not here: notification cleanup (the
EF-modeled `Notification` table) and UserStat recalculation (corrects drift in EF-modeled
`UserStats`). Badge awarding (MVP inline) is Layer 2 too: a synchronous inline check in service
methods.

Also NOT Layer 8: `daily_story_stats` (view-count flush target) — migration-managed raw DDL but
**ground truth**, not a rebuildable mart (see `layer2-services.md` §"Signal Buffering").
