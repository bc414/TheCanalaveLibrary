---
paths:
  - TheCanalaveLibrary.Core/**
  - TheCanalaveLibrary.Server/Data/**
  - TheCanalaveLibrary.Server/Migrations/**
  - TheCanalaveLibrary.Server/BlogPosts/**
  - TheCanalaveLibrary.Server/Chapters/**
  - TheCanalaveLibrary.Server/Identity/**
  - TheCanalaveLibrary.Server/Moderation/**
  - TheCanalaveLibrary.Server/Stories/**
  - TheCanalaveLibrary.Server/UserStoryInteractions/**
---

# Data model

Why the schema's delete posture, constraints and indexes have the shape they have.

## `IEntityTypeConfiguration<T>` extraction

- The user has now made the organizational decision (see `forward_plan.md`'s former open item, now resolved): config classes are extracted into `IEntityTypeConfiguration<T>` files grouped one-per-folder-cluster, but **colocated in `TheCanalaveLibrary.Server/Data/Configurations/`** — *not* in this folder. See [layer1-data-model.md](../skills/canalave-conventions/layer1-data-model.md) §`Fluent API Organization` for the authoritative rule and rationale (EF config is a cross-cluster delete-graph kept together for migration-time reasoning, unlike service impls which live in cluster folders). (chosen 2026-06-20)

## TPT FK posture

- **Take the combination, with the fix's shape refined and one alternative closed. (a) Fix all three unguarded sites now, and convert `DeleteChapterAsync` to the same shared helper so one shape governs all four. (b) The helper deletes through the *base* row, set-based — not by loading child entities. (c) Flip content-parent → TPT-child FKs to RESTRICT in the hardening migration. (d) No scheduled orphan sweep.** (chosen 2026-08-06)
- *RESTRICT is a guardrail, not the repair — state this plainly so the WU doesn't misread §2.2 as offering a choice.* A RESTRICT FK deletes nothing; it refuses a parent delete while children exist. The service layer does the actual cleanup under either posture. So §2.2's options 1 and 2 are not alternatives to be picked between: **1 repairs the live defects, 2 prevents the fourth site from recurring.** Adopting only 2 would leave three broken paths that now throw instead of corrupting — better, but still broken. Adopting only 1 is the app-rule-only branch this audit already disproved by finding 1 of 3 sites remembered. (chosen 2026-08-06)
- *Why no cascade configuration can solve this — the structural fact behind the whole item.* The orphan is not produced by deleting a comment; it is produced by deleting the **content parent**. For `DELETE FROM chapters` to reach `base_comments`, `base_comments` would need an FK to `chapters`. It cannot have one: it is the polymorphic base shared by chapter / blog-post / group / profile comments, with no column to hang a `chapter_id` on — and adding one defeats the reason the base table exists. Cascades flow along FKs, so **no arrangement of `ON DELETE CASCADE` can make a content-parent delete reach the base rows.** Service-layer participation is therefore not a design preference; it is forced. (chosen 2026-08-06)
- *No orphan sweep.* Once the FKs are RESTRICT, an orphaned base row is a state the database refuses to enter, so a scheduled `LEFT JOIN`-all-children check would be polling for an impossibility. §2.2 option 3 is declined on that ground — **not** deferred, so no tracker item is owed. It becomes live again only if the RESTRICT posture is ever loosened; whoever loosens it re-opens this line. (chosen 2026-08-06)
- *TPH is closed, on read-shape grounds.* The obvious `make cascades sufficient` answer is to collapse the hierarchy to a single discriminated table, which would delete the orphan class outright. It is rejected: **the base/child split is load-bearing for the warm/cold vertical partition** — the narrow base table serves the polymorphic scans, the wide child tables the detail reads, and TPH collapses that into one wide table on the hot path. Secondary costs (four nullable parent-FK columns, loss of per-subtype FK integrity) only add to it. Recorded here so the next reader who spots the cascade asymmetry does not propose it a second time. (chosen 2026-08-06)

## TPT Inheritance

- **Collection navigations TO a TPT child are typed to the child, not the base:** the sibling trap on the *other* side of the relationship. Declaring `ICollection<BasePoll> Polls` on `BaseBlogPost` prevented EF from pairing it with `BlogPostPoll.BlogPost` — it minted a second shadow-FK relationship on `base_polls` that let a `SitePoll` point at a blog post. Type the collection to the concrete child (`ICollection<BlogPostPoll>`) and pair it explicitly (`HasOne(p => p.BlogPost).WithMany(b => b.Polls)`). (incident 2026-07-12: a base-typed collection navigation minted a shadow FK that let a site poll point at a blog post)
- **Unpaired collection navs mint shadow FKs — not only on TPT.** The same mechanism bites ordinary entities: a collection navigation with no inverse reference on the other side makes EF invent a nullable shadow FK column on the *dependent* table. `Recommendation.UserStoryInteractions` did exactly that — it minted `user_story_interactions.recommendation_id` (indexed, FK'd, always NULL) with no property behind it. Check: every collection nav either has its inverse named in a `WithMany(...)`/`WithOne(...)` call or is deleted; a snapshot column with no C# property is the symptom. (incident 2026-09-30: an unpaired collection navigation minted an always-NULL shadow FK column on user_story_interactions)

## Delete Policy Summary

- **Self-references** (parent tags, parent folders): SET NULL → children become top-level. The `group_folders.parent_folder_id` FK exists; before it the column was a bare integer and a deleted folder's sub-folders dangled out of sight. (incident 2026-10-13: a parent-folder column with no FK let a deleted folder's sub-folders dangle out of sight)

## Story Interaction State Writes

- **R3 divergence note (2026-07-06): no DB CHECK constraints for flag pairs — deliberately.** The requirements draft assumed mutually-exclusive pairs (e.g. `IsFavorite` vs `IsHiddenFavorite`) enforceable by CHECK. Ground truth: spec §4's zero-coupling model declares **all combinations valid** (all 8 reading-status states including `0,1,x` `read elsewhere`; favorite+hidden both-true = `favorite hidden from visitors`, handled by the profile queries' `IsFavorite && (includePrivate || !IsHiddenFavorite)` shape), and the write service's `ValidateCombination` is a deliberately empty extension point. There is nothing DB-constrainable. (chosen 2026-07-06)

## L6 cells marked verified but never measured / known-missing indexes

- The owner's standing rule is `always measure.` (chosen 2026-07-13)

## Multiple indexes on the same columns

- Multiple *unnamed* `HasIndex` calls on the SAME property set do not declare multiple indexes — each call re-opens the ONE unnamed index definition and silently overwrites its filter and database name. **Only the last call survives into the migration.** The seven `user_story_interactions` filtered indexes were declared unnamed; the database contained only the last one (`has_started`), while six bookshelf tabs ran unindexed — and the audit (`all 7 justified, none dropped`) audited the *config file*, not the database. **Distinct indexes on the same columns need the name argument.** **Index claims are verified against the migration snapshot or `pg_indexes`, never against the configuration file.** `SELECT indexname FROM pg_indexes WHERE tablename = '…'` is the ground truth; a config file states intent. (incident 2026-07-07: unnamed `HasIndex` calls on one column set left six of seven filtered indexes out of the database, and an audit of the config file missed it)
