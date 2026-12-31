# Layer 6 — SQL Indexes

Filtered, composite, golden, GIN indexes — pure DDL, zero code changes.
This layer pairs with optional query optimization (method body swaps behind stable interfaces).

## When This Layer Applies

Layer 6 activates when profiling identifies slow queries — and profiling requires volume:
**toy dev-seed data cannot exercise the planner** (a 13-row table seq-scans no matter what you
index). Run the SeedTool extended dataset first (`run-server/SKILL.md` §"Extended seed"), then
the baseline fixture:

```powershell
dotnet run --project TheCanalaveLibrary.PerfBaseline -- --label before
# ... apply the index migration (start the app once) ...
dotnet run --project TheCanalaveLibrary.PerfBaseline -- --label after
dotnet run --project TheCanalaveLibrary.PerfBaseline -- --compare before after
```

The fixture is deliberately dependency-free (no NBomber — v5 licensing needs registration; no k6 —
external binary): a baseline fixture must stay `dotnet run`-able forever.

**Index audit rule (R4):** every index must be justified by a *current* query pattern — each one
taxes every write and every vacuum. Daily off-hours batch scans (the L8 mart builds) do NOT justify
OLTP indexes; sequential scans are correct there.

## ⚠ Multiple indexes on the same columns — the HasIndex name argument is LOAD-BEARING

Two rules, and a third EF trap beside them:

1. **Distinct indexes on the same columns need the name argument** —
   `.claude/rules/layers/data-model.md` §"Multiple indexes on the same columns". The pattern is
   `UserStoryInteractionConfigurations.cs`.
2. **Index claims are verified against the migration snapshot or `pg_indexes`, never against
   the configuration file** — the same rule file and section.
3. **A *partial* index that leads with an FK column still makes EF drop that FK's convention
   index — declare the full FK index explicitly, by name.** EF treats any index whose leading
   column is the FK as covering it and silently removes `ix_{table}_{fk}`; it does not look at
   the filter. A full index that leads with the FK really does cover it (the comment golden
   indexes below rely on exactly that), but a filtered one cannot serve every-row lookups — most
   importantly the scan `ON DELETE SET NULL`/`CASCADE` runs on the child table when the parent row
   is deleted, which must also find rows outside the filter. Precedent: `reports`'
   `ix_reports_open_reporter_target` (partial UNIQUE, leads with `reporter_user_id`) would have
   dropped `ix_reports_reporter_user_id`, so `ModerationConfigurations.cs` declares
   `HasIndex(e => e.ReporterUserId, "ix_reports_reporter_user_id")` explicitly. Check the generated
   migration for a `DropIndex` you did not ask for.

Other notes:
- Filters use snake_case column names and PostgreSQL `true`/`false` (not `1`/`0`).
- Covering indexes use Npgsql's **`.IncludeProperties()`** (a bare `.Include()` doesn't exist on
  `IndexBuilder`).
- Always name explicitly with `HasDatabaseName()` for migration stability.
- Composite indexes whose leading columns are equality-bound don't need `IsDescending` for a
  DESC ordering — Postgres scans the b-tree backward (`Index Scan Backward`).
- **EF convention FK indexes** exist on every FK not superseded by another index — check
  `pg_indexes` before assuming a gap.
- **Golden mart indexes** are raw SQL, owned by the L8 workers, not EF — `layer8-data-marts.md`.

## The built set

### user_story_interactions — seven filtered covering indexes

One per bookshelf-tab flag, all `ON (user_id) INCLUDE (story_id) WHERE (<flag> = true)`. The win is
modest at 38k rows because the PK `(user_id, story_id)` prefix already narrows per-user scans —
these indexes are about the *flag-filtered* scan staying index-only at real scale, and about the
discovery-exclusion probe.

### Comment golden indexes

`(owner id, date_posted)` on each of the four comment child tables. Each supersedes its plain FK
index (prefix-covered — EF drops the convention index automatically; safe here because these are
full indexes — a partial one is rule 3's trap).

TPT note: `parent_comment_id`/`is_taken_down` live on `base_comments`, so one covering index
across the TPT boundary is impossible — the child-side composite + per-row PK probe into the
base is the best available shape, and at 0.05 ms execution it is enough.

### stories — the discovery sort spine

`ix_stories_published_date`: top-N pages walk the index in order with the global
rating/`is_taken_down` filters as cheap residuals (deliberately NOT prefixed into the index — a
rating-prefixed variant would fragment across ceiling values). No query uses
`ix_stories_last_updated_date`: no list of stories is ordered by the Updated date, a tie-break
included, since new chapters move it (spec §5.3.3).

### notifications — one composite for count + feed

`ix_notifications_recipient_read_date`: NewestFirst narrows by recipient then sorts the per-user
residual — accepted, per-user notification counts are bounded (60-day cleanup worker).

OldestUnreadFirst ends in a unique `notification_id` tiebreak: fan-out rows can share a
`date_created`, and offset paging needs a total order. **No DDL:** the index still serves the
presorted `(is_read, date_created)` prefix and Postgres adds an Incremental Sort for the id key.

### private_messages — thread paging

`ix_private_messages_conversation_id_date_sent`: R4-justified by the query; volume justification
inherits from the identical comment-paging shape.

### saved_tag_selections — per-user sort + public-visibility axes

`ix_saved_tag_selections_user_id_date_created` and `ix_saved_tag_selections_user_id_is_public`:
A nickname lookup or sort needs none: it narrows by user through either, or through the unique
`ix_saved_tag_selections_user_id_nickname_lower`, and goes through that user's few rows. Added proactively per the "always UserId-scoped, sort is
a first-class concern" reasoning, same posture as the private_messages entry above.

## Measured, no DDL needed

| Query shape | Verdict |
|---|---|
| Roll-up expansion (`tags WHERE parent_tag_id IN (…)`) | `ix_tags_parent_tag_id` already exists (EF FK convention); planner correctly prefers a seq scan on a 2-page table. Nothing to add. |
| `/fanon` dashboard grouping (`GROUP BY lower(trim(custom_name)), tag` + author/story distinct counts) | Paginated community/mod surface, not a hot path. Accept. |
| Ship-filter probe (nested `EXISTS` over pairings + members) | The composite PK on `story_character_pairing_members` already serves it. |

**Tag-chip `ILIKE` trigram — REJECTED.** Measured: **0.079 ms, 2 buffers, over 136 tags**. A GIN
index would be pure maintenance overhead. Re-measure if the vocabulary grows an order of magnitude.

## `reports` indexes

`ModerationConfigurations.cs` holds each one's reason.

**Same-columns trap applies.** `ix_reports_open_target` covers the same columns as the pre-existing
full `ix_reports_reported_entity_type_reported_entity_id`, so it carries the `HasIndex` name
argument (rule 1 above) — without it, it would silently replace the full index. The two may be
redundant once measured; that is a measurement question, so the full index was **not** dropped
blind.

## Integrity indexes — group folders and group stories

Shipped for correctness (schema §2.4), not on a measurement, so the always-measure rule
(`.claude/rules/layers/data-model.md`) does not gate them. `GroupConfigurations.cs` holds each one's
reason.

## Rejected — no matching query (R4)

| Candidate | Why rejected |
|---|---|
| Story-centric USI mirrors `ON (story_id) … WHERE flag` | **No story-centric interaction query exists.** Story favorite counts are denormalized (`UserStat.FavoritesOnStories`); the discovery/F59 exclusion probes bind `(user_id, story_id)` = the PK. Revisit only if a "who favorited this story" surface ships. |
| `user_story_interaction_dates` date indexes | **The table is never read.** The profile favorites tab returns an unordered id list; no query touches `favorite_date`. Index when a date-sorted list ships, not before. |
| USI composite-boolean partials (ActivelyReading / Abandoned) | Both tabs measured ≤0.13 ms p50 riding the `has_started` partial + residual flag checks; per-user row counts are small. |
| `story_tags (tag_id, story_id) INCLUDE (priority)` reverse composite | The tag probes are correlated EXISTS on `(story_id, tag_id)` = the PK, and no probe reads `priority`. The convention `ix_story_tags_tag_id` covers tag-driving scans. Measured: tag filter unchanged (+7% noise) — the PK was already optimal. |
| `followed_users (user_id, date_followed)` | List query narrows by the PK prefix; per-user follow counts are small (same rationale as the Bookshelves recency sort below). |
| Tag-name trigram (ILIKE '%term%') | Tag table is tiny (hundreds of rows); would need the `pg_trgm` extension for a leading-wildcard match. |
| Rating/`is_taken_down` prefixes on the story sort spine | Cheap residuals; a prefixed index fragments across rating-ceiling variants. |

## MVCC Storage Tuning — fillfactor, HOT updates, autovacuum

Under MVCC writers don't block readers — the real UPDATE costs are dead tuples, vacuum pressure,
and index write-amplification:

- **Every UPDATE writes a new row version.** It is HOT (Heap-Only Tuple — no index maintenance,
  dead tuple invisible to indexes) only when (a) no indexed column changed — **partial-index
  predicate columns count** — and (b) the page has free room. Corollaries:
  - `user_story_interactions`: every flag toggle changes a partial-index predicate → HOT is
    structurally defeated → `fillfactor` is wasted space there; aggressive autovacuum is the lever.
  - `user_chapter_interactions` and `daily_story_stats` (the signal-buffer flush targets — the
    highest-UPDATE tables): their hot-updated columns are deliberately unindexed → HOT-eligible →
    `fillfactor = 90` reserves same-page room (`DEFAULTS.md` DF-0008).
  - The comment/notification/message composites index INSERT-only columns (`date_posted`,
    `date_created`, `date_sent` never change after insert) — no HOT impact.
- **Index-only scans need a fresh visibility map** — covered partial indexes only skip the heap
  when vacuum has run recently. High-churn tables get `autovacuum_vacuum_scale_factor = 0.05`
  (vacuum at 5% dead rows, vs the 20% default).
- Both knobs live in a migration (raw `ALTER TABLE … SET (…)`). `fillfactor` applies to future
  page writes only — no table rewrite.
- The Bookshelves "Actively Reading" recency sort (`MAX(uci.last_interaction_date)` per story)
  deliberately rides the `user_chapter_interactions` PK prefix `(user_id, …)` rather than a new
  index — per-user row counts are small, and `last_interaction_date` stays unindexed (`DEFAULTS.md`
  DF-0008).

## Query Optimization (Paired with Index Addition)

| Query looks like | When |
|---|---|
| Two composed queries via service injection | Initial implementation |
| Index added + optional single optimized JOIN | Measurement shows bottleneck |
| In-process cache (HybridCache/FusionCache) in front of the query | Only if a *measured*-hot read path appears (marts already cover precompute; see `.claude/rules/layers/services.md` §"Layer 7 dissolved; Redis exorcised") |

The escape hatch (direct JOIN bypassing composition) is the exception, not the default.
The index batch's measured outcome reinforces the default: every hot path was fixed with DDL
alone — zero service-code changes.

**`Story.ChapterCount`** — **not a denormalized column.** A count of published chapters is computable via
`c.Chapters.Count(ch => ch.IsPublished)` in any EF projection, translating to a correlated
`COUNT(*) WHERE is_published` subquery Postgres handles efficiently. If the subquery becomes a hotspot
in listing queries, the remedy is an L6 partial index on `(story_id) WHERE is_published`, not a
counter column.
