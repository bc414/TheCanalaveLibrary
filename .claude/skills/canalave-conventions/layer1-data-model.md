# Layer 1 — Data Model

Code-First with Fluent API. Models are POCOs in **Core** (references only
`Microsoft.EntityFrameworkCore.Abstractions`); DbContexts live in **Server**.

## Provider & Naming

Configure snake_case globally (`UseSnakeCaseNamingConvention()`, in `Program.cs`) — never hand-name
tables or columns. (Never `AddNpgsqlDbContext` — `layer2-services.md` §"DbContext Registration".)

`EFCore.NamingConventions` auto-converts `UserStoryInteraction` → `user_story_interactions`.
PostgreSQL folds unquoted identifiers to lowercase. Identity tables (`AspNetUsers`, etc.) retain
PascalCase — the convention method does not override explicit `IdentityDbContext` configurations.

## Two DbContexts (CQRS-Lite Read/Write Split)

| Context | Tracking | Used by |
|---|---|---|
| `ApplicationDbContext` | tracked (default) | Command path (writes), migrations, background workers |
| `ReadOnlyApplicationDbContext` | `NoTracking` globally | Query path (reads) — search, filtering, display |

Both map the same schema. All entity shape/index/FK configuration lives in
`IEntityTypeConfiguration<T>` classes (location rules in §"Fluent API Organization" below).

The named query filters (`ReadOnlyApplicationDbContext.OnModelCreating`) don't touch schema and live
on the read context **only** — the write context sees ground truth with no filters. See
`content-safety.md` "Content Rating Filtering" for the principle.

**Migrations are `ApplicationDbContext`-only.** `ReadOnlyApplicationDbContext` owns no migration
history. Always generate and apply migrations against `ApplicationDbContext`. The read context picks
up schema changes automatically (it inherits the same model). Migration commands: `dotnet ef
migrations add <Name> --context ApplicationDbContext`.

## TPT Inheritance (Settled — Not TPH)

Call `.ToTable()` on the base and every derived type (the pattern is `CommentConfigurations.cs`).
Base classes are `abstract`. Child FKs (e.g. `ChapterComment.ChapterId`) are **non-nullable** —
the NOT NULL guarantee is the point of choosing TPT.

**`ChapterComment.IsSpoiler`:** spoilers are a chapter-discussion concept — NOT on `BaseComment`.

**Denormalization with TPT:** To land a sort/filter column on a TPT child table (enabling golden
indexes like `(chapter_id, date_posted DESC)` on `chapter_comments`), declare the property on
**each derived class** — not the base. A property declared on the base C# type always maps to the
base table in EF Core 10; a `builder.Property()` call on a derived entity for an *inherited*
property only sets facets (default value, conversion) — it does not relocate the column.
This corrects spec §4.3 line 839, which describes a "configure on derived to override base-table
mapping" technique that does not work in EF Core 10. The implemented pattern: remove the property
from the base class, declare it independently on each derived class, and provide Fluent config
(e.g. `.HasDefaultValueSql("CURRENT_TIMESTAMP")`) in each derived entity's config class.

**No down-navigations on TPT base classes:** A TPT base class must **not** declare reference
navigation properties pointing at its own derived types (e.g. `BaseComment.GroupComment`). EF Core
does not interpret these as TPT linkage — it materialises each as a separate optional 1-to-many
with the **base** table as the dependent, producing spurious nullable FK columns on the base table
pointing at the child tables. These phantom FKs create circular FK dependencies
(`base ↔ child` via the phantom FK, plus the correct child→base PK FK), which break Respawn's
table-deletion ordering and can prevent test-database resets from cleaning all tables.

The correct way to reach the concrete subtype from a base instance is to query the **typed child
`DbSet<T>`** (`DbSet<ChapterComment>`, `DbSet<GroupComment>`, etc.) — the child table is the
discriminator (spec §4.3). Reference: `BaseBlogPost` and `BasePoll` are the correct model.

**Collection navigations TO a TPT child are typed to the child, not the base**, and **unpaired
collection navs mint shadow FKs — not only on TPT**: `.claude/rules/layers/data-model.md` §"TPT
Inheritance".

**TPT primary-key constraint names stay `PK_<table>`.** **It cannot be fixed.** EF names keys per
`IKey`, not per table, and a TPT hierarchy shares one key across all its tables. A throwaway probe
(`HasKey(c => c.CommentId).HasName("pk_base_comments")`, then `migrations add`) emitted
`AddPrimaryKey("pk_base_comments", …)` on **all five** comment tables. Postgres names a PK's index
after the constraint, and index names are unique per schema, so the migration could never apply.
That is why `EFCore.NamingConventions` leaves these keys alone. A raw-SQL `ALTER TABLE … RENAME
CONSTRAINT` is no better: the DB would disagree with the snapshot, and the next PK-touching migration
would emit `DropPrimaryKey("PK_…")` and fail. Do not reopen this as a cosmetic cleanup.

**Cross-child casts in projections need a base-typed source:** `.claude/rules/layers/services.md`
§"TPT Inheritance".

### Hard-deleting a content parent

The service layer **must** delete the base rows itself, for every content parent that owns TPT
children (why: `.claude/rules/layers/data-model.md` §"TPT FK posture").

**The content-parent → TPT-child FKs are `RESTRICT`.** **The cleanup is `TptDelete`**
(`Server/Data/TptDelete.cs`), run inside the caller's transaction.
- **Never LINQ.** `ExecuteDeleteAsync` is unsupported on a TPT base-type `DbSet`.
- **Never materialized.** Loading the children only to `RemoveRange` them costs a round-trip per row.
- Reply sets are closed under each parent scope (the `Post*CommentAsync` methods refuse a parent from
  another scope), so one statement per scope removes every reply too.
- **A story is a scope of its own** (`TptDelete.StoryCommentsAsync`): never a loop of the
  chapter-scope statement.
- **A future group-delete path must add a group-scope method** (`group_comments` and `group_blog_posts`
  plus each post's dependents); until it is written, the RESTRICT FKs make such a path fail on its
  first group with children.

The service rule (callers, transaction order, per-subtype lifecycle methods) is in
`layer2-services.md` §"Hard deletes of content parents".

## Enum / Lookup Table Decision Framework

| Pattern | When | Examples |
|---|---|---|
| **Magic enum** (no table) | Tiny, stable, app-coupled, no display name | `Rating`, `ReportedEntityType`, `CharacterPairingType`, `ProfileVisibility` |
| **Lookup table** (no enum) | Content-only display; rename/add without deploy | `ReportReason`, `AcknowledgmentRole`, `StoryLineageType`, `Theme` |
| **Hybrid** (table + enum with `...Enum` suffix) | Both flexible display AND rigid C# logic | `StoryStatusEnum`, `ReportStatusEnum`, `NotificationCategoryEnum`, `NotificationTypeEnum` |
| **String key** (string PK) | Tiny table; key used directly in C# | `SearchMode.SearchModeKey`, `Badge.BadgeKey`, `UserStoryInteractionFilterType.UserStoryInteractionFilterKey`, `SiteSetting.SettingKey` (see `layer2-services.md` §"Site Settings") |

**Magic enums:** stored as `smallint` via `.HasConversion<short>()`. Underlying type `: short`,
0-indexed (the pattern is `Rating`, in `Core/Lookups/ModelEnums.cs`). An enum binds from any integer, so
its column carries `ck_<table>_<column>`, its SQL from `DefinedEnum.In`; `SchemaConstraintTests` fails
for an enum column with no such check, no lookup row and no reason listed there.

**Exception — SiteRoles:** uses `: int` (matching Identity's int PK) and is 1-indexed.

## UserStoryInteraction (Hot Table)

Highest-traffic table. Sparse: no row = all defaults false.

**Has-/Is- prefix convention:**
- `Has-` prefix (`HasStarted`): permanent past event. Only cleared by deliberate user action. Records
  that reading *began*, not that reading is *current*.
- `Is-` prefix (`IsCompleted`, `IsIgnored`): current mutable state. Can be toggled.

**Zero coupling rules:** No bit automatically drives any other bit. Each is set and cleared
independently. The service layer rejects logically impossible write combinations but does not cascade.

## Column Conventions

- **Keys:** single-column `int` identity where possible; `long` for event tables (comments,
  notifications, messages, chapter contents); composite keys for junction/interaction tables.
  **`poll_votes` is the sanctioned exception**: a surrogate `poll_vote_id` identity PK plus a
  **unique** index on `(poll_option_id, user_id)`, because `user_id` is nullable (`ON DELETE SET
  NULL`: `.claude/rules/features/account-deletion.md`), and a nullable column cannot sit in a PK. The
  index keeps the default **NULLS DISTINCT** on purpose, the opposite of `group_folders`' NULLS NOT
  DISTINCT: anonymized rows on one option must coexist, while the live one-vote-per-(option, user)
  rule is unchanged. Do not "fix" it with `AreNullsDistinct(false)`.
- **A composite FK needs an alternate key on the principal** (`HasPrincipalKey`, or `HasAlternateKey`
  named `ak_<table>_<columns>`). EF names an alternate key after the **DbSet**, not the table, on a TPT
  base (`ak_polls_…` for `base_polls`), so name it with `.HasName(...)` there.
- **A key column is read-only once saved.** EF holds every key property (primary or alternate)
  read-only after insert: a tracked change throws, and `SetAfterSaveBehavior(Save)` on a key fails
  model building. When the domain lets a key column change (`BasePoll.AllowMultiple`, before a poll's
  first vote), change it with `ExecuteUpdateAsync`, and read nothing from the tracked copy after it in that
  call (`layer2-services.md` §"Read-Context Concurrency: Factory Per Method" → "Set-based writes leave a
  call's tracked copies stale"). The throw on a tracked change is the tripwire that keeps every
  other writer on that path.
- **A generated column is STORED** (`HasComputedColumnSql(sql, stored: true)`). Postgres 18 makes a
  bare `GENERATED ALWAYS AS` column virtual, and a virtual column cannot be indexed. Never set its
  property in code (give it a private setter, or map no CLR property where nothing reads it); raw inserts and COPY
  must omit it.
- **A name stored as typed and looked for by a query whatever its case** has its unique index on a generated `lower(…)`
  column (`tag_name_lower`), since EF maps no index on `lower(…)` itself.
- **Timestamps:** all `DateTime` → `timestamp(2) with time zone` (8 bytes); all `DateOnly` → `date` (4 bytes).
  Creation timestamps use `.HasDefaultValueSql("CURRENT_TIMESTAMP")`.
- **Strings:** `[Required]` + non-nullable `string` for mandatory; `string?` for optional;
  `[MaxLength(n)]` on every bounded string. URLs: `[MaxLength(512)]` for CDN/relative, `[MaxLength(2048)]`
  for external.
- **Booleans:** `NOT NULL DEFAULT false` (1 byte each in PostgreSQL — no bit-packing, accepted trade-off).
  **A bool that defaults to `true`** (the pattern is `User.CanAutoApprove`, in
  `IdentityConfigurations.cs`) is written `HasDefaultValue(true).HasSentinel(true)` plus a `= true` CLR
  initializer. EF omits a property whose value equals its **sentinel** from the INSERT and lets the DB
  default fill it, so the sentinel must be `true`: a `false` sentinel would silently turn an explicit
  `false` into `true`. EF Core 10 already infers `Sentinel = true` from `HasDefaultValue(true)`: with
  `HasSentinel` removed the property still reports `Sentinel == true` and an explicit `false` still
  inserts — so `HasSentinel(true)` is an explicit statement of intent, not the mechanism.
  **The initializer is the load-bearing half:** with the sentinel at `true`, a `new User()` without it
  carries `false` ≠ sentinel and INSERTs an explicit `false`. The DB default itself is required
  whenever a raw COPY/INSERT path (SeedTool) omits the column, and it is what backfills existing rows
  when the column is added: EF scaffolds `AddColumn(..., defaultValue: true)` from the model's
  default, so no hand edit is needed.
- **`User.LastActiveUtc`** is stamped for **authenticated requests only**
  (`.claude/rules/features/identity.md`) via the Signal Buffering pattern (`layer2-services.md`
  §"Signal Buffering") — never a tracked per-request write — and sources `active_users` + the profile
  "last seen on" display (gated by `PrivacySettings.ShowActivityStatus`). Full reasoning:
  `layer8-data-marts.md` §`site_daily_stats`.
- **`SiteDailyStat`** is Layer 8's one EF-modeled mart table — an append-only ground-truth
  time-series, not a rebuildable mart; schema/reads go through EF, writes are raw SQL by the daily
  worker. See `layer8-data-marts.md` §`site_daily_stats` for why this table alone breaks L8's "no EF
  model" rule.
- **Per-story tag overlay pair** (`CustomName` + `Nuance`, on `StoryTag` and `StoryCharacter`;
  `Nuance` is plain text — not sanitized HTML, not FTS-indexed): never name this concept "identity" — that word is ASP.NET Core Identity's. Cardinality rule: a 0-or-1
  overlay belongs on the junction row; a separate table needs 1-to-many or referencing rows.

## Relationships & Queries

- **Delete behavior is always explicit** — `.OnDelete(DeleteBehavior.X)` on every relationship.
- **A content owner FK is nullable + `SET NULL`** (the delete policy in `cross-cutting.md`). A NULL
  owner means "nobody": every ownership check must fail for it. Compare with a pattern
  (`poll.OwnerId is int ownerId && viewerId == ownerId`), never `==`/`!=` on two `int?` values — C#
  treats `null == null` as true, so an anonymous caller (`UserId` null) would "own" every ownerless
  row.
- **No lazy loading.** Use explicit `.Include()` (commands) or `.Select()` projections (reads).
- **Cartesian explosion:** add `.AsSplitQuery()` when `.Include()` fans out across collections.
- **Relationship config:** set navigation properties (`story.Author = user`) rather than FK IDs.

## EF Core 10 Query Features

- **`LeftJoin` / `RightJoin`** — first-class LINQ operators. Use instead of `GroupJoin`+`SelectMany`+`DefaultIfEmpty`.
- **Named query filters** — attach multiple named filters per entity, selectively ignore specific ones.
  Filter names are string literals (`"ContentRating"`, `"StoryStatus"`, `"GroupAudience"`,
  `"IsTakenDown"`) shared by the registration and every `IgnoreQueryFilters([...])`; spell them exactly.
- **`ExecuteUpdateAsync`** — accepts non-expression lambda bodies for set-based writes without entity loading.
- **Explicit default constraint naming** — default constraints can be named explicitly for migration clarity.

## JSON Complex Types (EF Core 10 + Npgsql 10)

EF Core 10 introduced first-class support for mapping .NET complex types to JSON columns via
`.ToJson()`. Npgsql 10 supports this for PostgreSQL `jsonb` columns. This is now the recommended
approach — the previous owned-entity JSON mapping is deprecated. The complex type approach is the
standing rule for new JSON columns (the pattern is `User`'s `ComplexProperty(...).ToJson()` in
`Server/Data/Configurations/IdentityConfigurations.cs`).

**Benefits over raw jsonb string columns:**
- EF is aware of the JSON structure — LINQ queries against nested properties translate to SQL.
- Type-safe C# access (no `JsonSerializer.Deserialize` at the call site).
- Proper change tracking — EF detects mutations inside the JSON.
- A new setting needs no migration (add a property with a default to the C# type), unless its value has
  a fixed domain (an enum, a range, a length): that one carries a CHECK over the JSON value, like the
  `ck_users_*` settings checks in the same file.

**Limitation:** Enums inside JSON complex types still need `.HasConversion<short>()` configured
on the containing entity's Fluent API.

## Covering Indexes

PostgreSQL and Npgsql support covering indexes via `.IncludeProperties()` (the pattern is
`UserStoryInteractionConfigurations.cs`).

**Note:** The method is `.IncludeProperties()` — this is an Npgsql extension method
(`NpgsqlIndexBuilderExtensions.IncludeProperties`). Do NOT use a bare `.Include()` on `IndexBuilder`
— that method doesn't exist for index configuration. See [layer6-indexes.md](layer6-indexes.md) for
the full index strategy.

## Vertical Partitioning

Hot/warm/cold splits are deliberate — keep them. Don't merge a cold blob back into a hot table. The
pattern is `Story` (hot) → `StoryListing` (warm) → `StoryDetail` (cold blob).

## Fluent API Organization

One `IEntityTypeConfiguration<T>` class per entity, named `{Entity}Configuration`. Files are grouped
**one per folder-cluster** (`Lookups/`, `Stories/`, `Identity/`, etc.), each
file holding the config classes for that cluster's entities — e.g. `StoryConfigurations.cs`.

**All config files are colocated in `TheCanalaveLibrary.Server/Data/Configurations/`** — *not* in the
feature cluster folders, even though the files are grouped by cluster name. This is deliberately
**unlike** service implementations (`Server{Feature}ReadService`, etc.), which live in their cluster
folders to optimize per-feature edit-locality. EF configuration is a different kind of artifact: it's one
cross-cluster *graph* — foreign keys, delete behaviors, the diamond-breaking `SetNull`s — that is edited at
*migration time*, not per-feature. Keeping it in one location preserves the ability to reason about the
whole delete-cascade graph at once, which is the dominant activity when touching this code. Scattering it
into cluster folders would force a tree-walk to answer "what happens to X's children when X is deleted?"

`OnModelCreating` is reduced to `base.OnModelCreating(modelBuilder)` (first — it sets up the Identity
model) and `modelBuilder.ApplyConfigurationsFromAssembly(...)`.

**Relationship ownership:** each relationship is configured exactly **once** — on whichever side groups
it with the principal/aggregate-root's delete-policy reasoning (e.g. `User`'s `Configure` declares its
`HasMany(...).OnDelete(...)` for owned/authored content). Never configure the same relationship from both
sides.

**Seed data placement:** each entity's `HasData(...)` call lives inside that entity's own
`{Entity}Configuration.Configure` method (see "Seed Data" below for the `HasData` rules themselves).

## Seed Data

Use `HasData()` with **anonymous types** (not entity instances) to prevent
`PendingModelChangesWarning`. Integer literals for `short` must be explicitly cast `(short)1`.
PKs must be non-zero for auto-increment tables.

**`SeedTool`'s `SeedBulkWriter.CopyUsersAsync`** uses a positional binary COPY — column list
and write sequence edited together (a misalignment there fails silently, not loudly, writing
plausible-looking wrong data into a neighboring column).

## Migrations

**Pre-launch:** "nuke and rebuild" — delete Migrations folder, drop DB, regenerate
`InitialSchema`. **Post-launch:** incremental migrations only.

**Re-append the non-model DDL after every regeneration.** `ef migrations add InitialSchema`
emits only what the EF *model* knows; the raw-DDL items below live in no model and are **silently
dropped** by regeneration. After regenerating, re-append them by hand to the end of `Up()` (and their
teardown to the start of `Down()`) — copy from the prior `InitialSchema` before deleting it. The
current set:
- **`daily_story_stats`** — migration-managed ground-truth stat table, deliberately outside the EF
  model (accumulated, not a rebuildable L8 mart): raw `CREATE TABLE` + `COMMENT ON TABLE`. Ordered
  before the MVCC block, which tunes it too. **Its `story_id` carries `REFERENCES stories (story_id) ON
  DELETE CASCADE`, and that clause is load-bearing:** it is how a deleted story's view rows go (the
  author story delete deletes no stat row explicitly — `layer2-services.md` §"Author story
  deletion"), so `SiteDailyStatAggregator`'s unjoined view total stops counting them. A regeneration
  that drops the clause leaves no compile or migration error, only a site view total that counts
  deleted stories forever; Integration `ViewCountFlushTests.DeletingAStory_CascadesItsStatRows` and
  `StoryDeletionTests` catch it.
- **`is_character`** on `tags`, `story_characters` and `story_tags` — a generated column on each, and the two
  composite FKs through it that hold a story's characters to character tags and its other tags to the
  rest, whoever writes them (migration `StoryRowsMatchTheirTagsKind`). EF refuses a generated column in a
  key, so the model cannot hold them. `SchemaConstraintTests.StoryRows_TagOfTheOtherKind_IsRefused` catches a
  regeneration that drops them.
- **MVCC storage tuning** — `ALTER TABLE … SET (fillfactor / autovacuum_vacuum_scale_factor)` on
  `user_chapter_interactions`, `daily_story_stats`, `user_story_interactions`.

Verify a collapse preserved everything with a schema diff: `pg_dump --schema-only` before and after
the regeneration must differ only in `__EFMigrationsHistory` row contents.

### CHECK constraints — declared in the model

**Declare every CHECK in its entity's configuration, never as raw migration SQL:**
`builder.ToTable(t => t.HasCheckConstraint("ck_<table>_<rule>", "<sql>"))`, or
`builder.ToTable("base_polls", t => …)` where the configuration already names its table (TPT). EF then
emits `AddCheckConstraint`/`DropCheckConstraint` itself, the constraint lives in
`Data/Configurations/` next to the FKs and indexes it guards, and a nuke-and-rebuild regenerates it.
That is why CHECKs need **no** re-append entry: the registry above exists only for DDL the model cannot
hold.
- **Name:** lowercase `ck_<table>_<rule>`, like `pk_`/`fk_`/`ix_`. The `CK_…` spelling
  is a mixed-case defect.
- **SQL:** snake_case column names; an enum value is interpolated from the C# enum
  (`$"account_status = {(short)AccountStatusEnum.Suspended} OR …"`), never typed as a bare number.
- **TPT base:** declare it on the base type's `ToTable("base_…", …)`. EF puts it on the base table
  only, not on the child tables (which lack the columns).
- **Existing rows:** a migration that adds a CHECK normalizes violating rows first, in the same `Up()`
  (top, before the scaffolded ops). That DML is a one-off, not re-append DDL — a fresh database has no
  rows.
- **Guarded:** `SchemaConstraintTests` (Integration) asserts the catalog's CHECK set equals its
  `DocumentedChecks` list, so a regeneration that lost one fails a test. Add a row there when you add
  a CHECK.

**Considered and not added** (each with its reason, so nobody re-proposes it blind):
- `account_status = Suspended ⇒ suspended_until_utc IS NOT NULL` — whether an indefinite suspension is
  legal is the service's call, not a schema one.
- Non-negativity on denormalized counters — rejected: a concurrent decrement race
  would turn recompute-corrected drift (`.claude/rules/layers/services.md` §"Counter transactionality
  wording") into a user-facing 500.
- `user_notification_settings`: `email_enabled IS NOT NULL OR collapsed IS NOT NULL` — the writers
  pass through an all-NULL row on purpose (`NotificationSettingUpsert.UnsubscribeAsync` nulls its column,
  then deletes the row if both are NULL), and no reader depends on the row's absence (each field
  resolves to its default on its own).

Other manual edits EF won't generate (re-append per the rule above if ever introduced):
- **Triggers:** `CREATE TRIGGER` (PL/pgSQL) in `Up()`, `DROP TRIGGER` in `Down()`.
  `HasTrigger` Fluent API is SQL Server-specific — do not use.

Cache/data-mart tables (`layer8-data-marts.md`) are **NOT in EF Core migrations** — managed by
background workers via raw SQL.
