# Content Safety & Moderation

The content-rating/audience visibility filters (the "zero visible trace" rule) and the moderation
tooling's deliberately-inverted-from-industry-standard model.

## Mature-Content Design Philosophy

The axioms behind the filters and the moderation model. The reader tiers the filters serve and the
discovery bridge are in `.claude/rules/features/content-gate.md` §"Mature-Content Design
Philosophy"; treat them as load-bearing when any decision touches mature-content visibility,
discovery, gating, or defaults. The concrete access model built on them — the three planes, the
consent interstitial, reveals, and the Intentionality Doctrine — is stated in §"The Three-Plane
Access Model" below.

**M is the explicit tier** (`.claude/rules/features/content-gate.md`). For all age-gating,
SafeSearch/adult labeling, and legal analysis, treat M as the explicit tier.

**No ads** (spec §6.15). Ad-safety/brand-pressure is *not* a driver of any content or moderation
decision here (this is why the moderation model can invert the industry defaults — see
"Mission-Driven Defaults" below). SEO/discoverability is therefore never monetized, but still
matters as the path by which readers find content.

## The Three-Plane Access Model

The planes and what each consults are ruled in `.claude/rules/features/content-gate.md`. Every
surface belongs to exactly one plane; assign new surfaces deliberately:

| Plane | Definition | M-content rule |
|---|---|---|
| **Discovery** | The site offers content the viewer didn't ask for: browse, search, tag listings, recommendations, random batch, tree-search results, homepage sections, group listings, marts | **Zero-trace.** Mature-off (or anonymous, no cookie) viewers see no M content, no M counts, no M ids rendered. Enforced by the named query filters + manual ceilings below. Reveals never widen this plane. |
| **Direct navigation** | The viewer asks for a specific thing by URL: story page, chapter page, group page, blog-post page | **Consent gate** through a server-side interstitial and its durable per-item **reveal**. The body is absent from the HTML until consent — gate the *fetch*, never CSS-hide (`[PersistentState]` embeds fetched DTOs in prerendered HTML). Taken-down content stays a true 404 — takedown is enforcement (Class A), not consent. |
| **Personal** | The viewer's own interaction graph: bookshelves, reading history, notifications, own custom lists, hidden-gem slots, own-authored stories (read *and* edit) | **Never rating-filtered.** Protected by auth/ownership (Class A), not by rating. A user's own favorites/history/notifications show their M items regardless of their Discovery setting — their interactions were deliberate acts. This is what prevents ghost rows (invisible, un-deletable M favorites) and vanishing reading history. |

Reveals also unlock the item's own subtree on deliberate use (chapters/TOC/versions/export of a
revealed story; folders/comments/blog posts of a revealed group; a revealed story may seed its own
tree-search page, results still ceiling-filtered), and a per-work reveal never mutates the saved
`ShowMatureContent` setting. There is no separate "strict no-M" setting — the interstitial *is* the
strict experience (two deliberate acts before anything mature renders).

**Class A vs Class B — know which one you're enforcing.**
- **Class A (access control, real security):** auth, ownership, `ProfileVisibility`, drafts,
  DMs, mod surfaces, `IsTakenDown`. Enforced server-side at **every** reachable endpoint; the
  adversary picks the path.
- **Class B (consent UX):** the mature-rating ceiling and interstitial. M content is public
  content behind a consent checkpoint — there is no adversary, only accidental exposure to
  prevent. The load-bearing enforcement is the *page-serving* path.

**The Intentionality Doctrine (Class-B APIs)** (`.claude/rules/layers/services.md`): the hand-built
request is itself the consent the interstitial exists to capture. JSON APIs serving Class-B child
data (comments, arcs, TOC lists, group members/children, view counts, id lists) are **deliberately
ungated by rating** — do not "fix" them, and do not re-report them as leaks. This matches the whole content class (AO3's gate is a
query param; Fimfiction's is a cookie). Two boundaries hold regardless:
1. **Class-A checks are never relaxed** — auth, privacy, takedown, ownership apply to every API,
   the id lists included. A new read that can name a story goes in one of the two tables of
   `HiddenStoryNamingTests`: driven there, or listed with the reason it is not.
2. **The four page-backing detail endpoints** (story, chapter, group, blog post) return the gated
   envelope (`Visible | GatedMature(metadata) | NotFound`) — they are the page's data source
   across render modes, and full JSON would put the body in the response the UI then hides.
   Consent rides the prefs cookie / DB reveal, so consented callers (including deliberate API
   users who set the cookie) get full data.

**The invariant this doctrine costs**, M-safety of child data enforced at page level, is a
convention in `DEFAULTS.md`.

**UI copy convention:** it is always "story" / "group" / "blog post" — never "work". Interstitial
button copy: `.claude/rules/features/content-gate.md`.

**Write paths: rating-blind where it is recorded, full guard on interaction raises, clears always
free** (`.claude/rules/layers/services.md` §"Visibility gating: raises vs clears").
- **Rating-blind (confidentiality-only guard):** listing a story in a custom list, recommending it,
  and adding it to a group — the recorded decisions that listing or recommending is not reading.
  Status and takedown still apply.
- **Full parent-visibility guard, rating included:** interaction **raises** — favoriting or
  following a story, marking it read (`UserStoryInteraction` panel bits, chapter read-marks and their
  `MarkStarted`/`MarkCompleted` cascade). The consent path for a mature-off reader is the
  interstitial's reveal.
- **Clears/lowers are never gated** — un-favoriting, unfollowing, mark-unread, unliking,
  withdrawing a poll vote on the caller's own row succeed on every axis; the response of a clear on a
  hidden parent carries none of the parent's data (`identity-and-authorization.md`
  §"Parent-visibility guards" → "Raises vs clears").

The one legitimate write-path rating check *beyond* the parent guard is spotlight redemption
validating story rating against the slot's rating class — that is inventory integrity, not consent.
Mature-off/anon viewers see the non-M spotlight pool at full width.

**Person/collection-scoped listings get the count-line disclosure**
(`.claude/rules/features/content-gate.md`): "K mature stories aren't shown · show them" (line absent
at K=0); expanding renders minimal gated cards (title/author/rating, no cover/description) that link
to the story page, where the interstitial handles consent. Global Discovery surfaces never get the
line.

## Group Audience-Visibility Filter

The `"GroupAudience"` filter on `Group` carries the stories' zero-trace rule to groups.

**Named filter applies to `Group` only.** `GroupStory`, `GroupFolder`, `GroupComment`, and
`GroupBlogPost` are accessed only in the context of their parent group — when the parent group is
invisible (filter applied), none of its children are reachable. No child-table filter needed.

**Three audience presets are a UI/write convention, not stored.** `GroupAudienceType` is used only
at the write/display boundary. The DB stores just `(AudienceRating, MaxContentRating)`;
`Core/Groups/GroupAudienceTypeMapper` converts both ways.

Non-M stories can be added to a Mature group — the audience rating defines the group's topic and
audience, not a floor on story content. A T-rated story that fits can always be added to a Mature
group; safe because mature-disabled users cannot see the Mature group at all (filtered at listing).

Group role model (open join, permanent membership, Member/Admin roles) lives with the rest of Groups'
service-layer conventions in `layer2-services.md` §"Group Membership and Role Model".

## Content Rating Filtering

Every read service returning story data must filter by content rating. The ceiling is a **global EF Core named query filter** sourced from `IActiveUserContext` (`identity-and-authorization.md`), registered on `ReadOnlyApplicationDbContext` only — not the base `ApplicationDbContext`.

### The principle: display filters live only on the read context

The rule and its reason: `.claude/rules/layers/services.md` §"The principle: display filters live
only on the read context". A new display filter goes in `ReadOnlyApplicationDbContext.OnModelCreating`.

The `"StoryStatus"` filter is Class-A confidentiality, not consent: never-published or refused work
(the hidden statuses: `.claude/rules/features/content-gate.md` §"Settled later") is invisible to
everyone except its own author (`.claude/rules/features/stories.md` §"Author lockout"); the author
clause makes drafts self-visible everywhere with no per-path elevation. Only the moderation work surfaces bypass it by name (pending-submissions queue); reveals and
personalScope never bypass it, and hidden-status stories 404 rather than gate (no interstitial
acknowledgment).

A T-rated story can host an M-rated *alternate version* of a chapter (and the primary-version
invariant guarantees effective(primary) == story.Rating). The named `ContentRating` filter lives on
`Story`; a per-*version* rating decision cannot be expressed there — it must be a predicate where
`ChapterContent` is queried. So per-site predicates are the correct shape, not negligence. (A
model-level filter on `ChapterContent` closing over `_activeUser` *and* navigating to `Story` would
replicate the TPT hazard class and complicate the deliberately-unceilinged author-edit path.)

### Elevated reads

Legitimate "see more than a normal viewer" read paths call `IgnoreQueryFilters` **by name** and are
annotated `// elevated read:` so they read as deliberate; naming the filter leaves the other named
filters active on the same query. The pattern is `StoryVisibilityGuard.IsStoryVisibleAsync`
(`Server/Stories/StoryVisibilityGuard.cs`). The mod/creator *read* path that needs to surface a
taken-down or audience-gated group goes through the read context the same way.

### TPT blog-post exception

A `HasQueryFilter` that **closes over `_activeUser`** (the content-rating filter) generates broken
EF Core 10 SQL on derived-entity materialization, so the blog-post **content-rating** filter is
*not* applied model-level to `BaseBlogPost` — each blog-post read service enforces the ceiling via
an explicit `.Where(p => p.Rating <= max)` in the projection. The simple boolean `"IsTakenDown"`
filter **is** safe on TPT roots. Blog-post delete: `.claude/rules/layers/services.md` §"TPT
blog-post exception"; rule: `layer2-services.md` §"Hard deletes of content parents".

## Moderation Model

### Mission-Driven Defaults — Opposite of Industry Standard

The moderation tooling is deliberately inverted from commercial/attention-economy defaults. Understanding
*why* prevents re-introducing industry patterns that are load-bearing only for scale, ad-safety, or
engagement-maximization — none of which apply here.

| Industry driver | Industry pattern | This site's inversion |
|---|---|---|
| Ad-safety/brand pressure | Fast automated removal; err toward takedown | Soft-hide default (reversible by design); author told why |
| Engagement maximization | Lax on borderline-toxic but engaging content | Deliberately anti-engagement design |
| Adversarial spam scale | Auto-hide on threshold | Human-in-the-loop (affordable at this volume) |
| Hard-delete for storage/legal finality | Opaque permanent takedowns | Soft-hide default; hard-delete only for illegal content |
| Appeals cost money → no real appeal | Shadowban (user doesn't know) | **No shadowban — ever** |

### Content Removal

**Soft-delete (takedown) default.** A takedown sets `IsTakenDown`, `TakedownDate`, and
`TakedownReason` on the target entity. All three share the "takedown" stem; do not confuse with
`IsHiddenFavorite` (UserStoryInteraction, private-favorites), `IsHiddenGem` (Recommendation, a curator
label), or the `ContentRating`/`GroupAudience` filters (which hide by rating/audience, not by mod action).
The content is invisible on public reads but visible to the author (who reads with
`IgnoreQueryFilters(["IsTakenDown"])`) and to moderators (same). The author receives a
`NotifyContentRemovedAsync` notification so they can often fix it (e.g. re-rate mature content) rather
than just being punished. The notification carries no free text (no notification does); the stated
reason is recorded on the entity's `TakedownReason`. Generation mechanism: `layer2-services.md`
§"Notification Generation".

`User` is handled by account actions (not a takedown column). `PrivateMessage` is not soft-hidable —
DM reports go straight to the queue for moderator judgment only.

**Narrow hard-delete escape hatch** (`.claude/rules/features/moderation.md`). The "illegal content"
action (CSAM, piracy) hard-deletes via a distinct `ApplyHardDeleteAsync(type, id)` path in
`ServerModerationWriteService`, presented as a distinct moderator choice, not the same action as soft
takedown. Its TPT dependents and a story's cover go as `layer2-services.md` §"Hard deletes of content
parents" and §"Image Storage — blob ownership and cleanup" say.

**An author's own story delete is unconditional under moderation**
(`.claude/rules/features/stories.md`). So a taken-down story's edit page opens for its author
**delete-only** (the edit read lifts `"IsTakenDown"` for the author alone). Rule: `layer2-services.md`
§"Author story deletion".

**Named query filter `"IsTakenDown"`.** Each removable entity registers it on the read context only,
composable alongside `"ContentRating"` and `"GroupAudience"` (see "Content Rating Filtering" above);
`IgnoreQueryFilters` is only needed on elevated *read* paths (mod queue, author viewing own taken-down
content).

**Moderator review surfaces are work surfaces, exempt from the personal rating filter**
(`.claude/rules/features/moderation.md`). The report queue and the pending-submission queue bypass
`"IsTakenDown"`, `"ContentRating"`, and `"GroupAudience"` alike; `ShowMatureContent` gates ordinary
*browsing* reads, never *moderation* reads.

### Author-Controlled Content Actions

A third actor class exists alongside *self* (edit/delete your own content) and *moderator*
(report→takedown): the **story author acting on content attached to their story**. Orthogonal to the
`IModeratableContent` mod-takedown axis — none of these set `IsTakenDown`; they are ownership-gated
service methods (`Story.AuthorId == userId`; co-authors deliberately excluded until the dormant
`CoAuthor` feature is built). Motivated by the anti-FFN grievance: authors must be able to exorcise
trolls from their own story pages. An act against what another member wrote names what the page
showed, and is refused where the writer has changed it since (`DEFAULTS.md` DF-0069).

- **Recommendations:** Request-Revision / Remove / Unblock; full lifecycle: `layer2-services.md`
  §"Publish-immediately + the Recommendation Lifecycle". There is **no moderator approval gate for
  recs and no `/mod/submissions` rec tab** (`.claude/rules/features/recommendations.md`); mods touch
  recs only via the ordinary report→takedown path.
- **Chapter comments:** the story's author may hard-delete any comment on their story's chapters.
  Same hard-delete semantics as self-delete (replies reparent, likes cascade), except that an edit
  since the page was read never stops the writer's own delete; no uniqueness
  constraint, so a removed commenter *can* re-post — deliberately weaker stickiness than rec-Remove.
  Blog/group/profile comments are NOT covered (no story linkage). The deletion is invisible by design,
  and accountability, if ever needed, is a moderation-visible log: `.claude/rules/features/comments.md`.

### Auto-Hide Policy — None

`ActiveReportCount` is never an automatic action trigger (`.claude/rules/features/moderation.md`
§"No auto-hide"). No threshold-based auto-hide or auto-flag logic. Rationale: auto-hide-on-threshold in a small fandom community becomes a brigading
weapon (the mass-report heckler's veto). Human review is affordable and necessary at this site's
volume.

**Report counts are mod-only.** `ActiveReportCount` on entities and `User` is queried only by moderator
surfaces.

### Account Actions

Each action (warn / suspend / ban) records on `Report` and notifies the user. The user is always told
why — transparency is non-negotiable per §13.

**Transitions are guarded, and a ban is reversible.** A suspension needs a future end date; Banned is
left only through **Reinstate**, the one action that writes `Active` back (it files its own audit
`Report` row like every action); a warning never silently lifts a ban or a live suspension. The table:
`layer2-services.md` §"Moderation Services" → "The account-status transition table".

**Shadowban is permanently rejected** (`.claude/rules/features/moderation.md`). Deception-as-moderation
directly contradicts the site's §13 philosophy ("close the loop on ALL reports — the user is entitled
to know they were heard"). A community that shadowbans lies to its members.

**Enforcement:** login blocking and session ejection are in `security.md` §"Account-Status
Enforcement"; mid-session status reaches the user through `AccountStatusBanner`'s live per-navigation
read (`.claude/rules/features/identity.md`). The banner discloses all three non-Active states, not
just Warned (same file); it is purely *disclosure* — it changes nothing about how or when enforcement
actually happens.

### Report Targets and `ActiveReportCount`

**`ReportedEntityType.Group = 6` is ledger-only.** Only the moderator assign-admin action
writes it (`.claude/rules/features/groups.md`), as an opened-and-resolved audit row; it is **not**
reportable, and no user-facing "report this group" control exists until what a moderator can do
with one is decided (`layer2-services.md` §"Account actions" — the Group shape).

**`PrivateMessage` has no `ActiveReportCount`** — DMs are 1:1 sensitive; no surface would display a
per-message report count.

**What the count means, and the rules that keep it true:** `.claude/rules/features/moderation.md`.
One reporter holds at most one open report per target; resolve paths are status-guarded so nothing
decrements twice; reports orphaned by account deletion are closed where the deletion happens. Rules
and mechanism: `layer2-services.md` §"Moderation Services".

### Notification Loop (§13 Transparency)

Every report outcome notifies the reporter — including no-action outcomes. This is more work per report
than industry standard, and it is affordable precisely because volume is low and the community is the
point. **The "close the loop" philosophy is a project axiom; do not trade it away for efficiency.**
Semantic methods and the generation mechanism: `layer2-services.md` §"Notification Generation"; which
id each outcome carries, and why a moderator never receives receipts for their own actions:
`.claude/rules/features/notifications.md`.

**The acting moderator is never named to the recipient** (`.claude/rules/features/notifications.md`);
the tag-adoption invitation (26) is null-sourced the same way. Mechanism and dedup rules:
`layer2-services.md` §"Notification Generation".

All are best-effort post-commit (try/catch swallows; notification failure never rolls back the primary
moderation action).
