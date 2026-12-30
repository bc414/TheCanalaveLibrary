# Cross-Cutting Concerns

Genuinely cross-cutting infra/misc that fits no single theme: messaging's architecture posture,
rich-text sanitization, Aspire dev orchestration, read-replica readiness, delete policy, and dev-only
diagnostics.

## Private Messaging Architecture

### Stateless, permanently — SignalR is ruled out, not deferred

Messaging is request/response, identical in shape to every other feature. SignalR is ruled out
permanently, with its reason, in `.claude/rules/features/messaging.md`. The use-case is substantive
and infrequent: SignalR realtime buys nothing here and would cost a lot (first and only app-level Hub, new test harness, reconnection handling —
with no existing template) for a use case that doesn't want it.

**This is not "someday, additive."** The app has zero app-defined Hubs, permanently — see
`horizontal-scaling.md` §2 for why that also means no SignalR backplane is ever needed at N≥2.

### Two unread systems by design — do not unify

The app has two entirely separate unread-state systems, each the right shape for its domain:
notifications keep a per-event read flag on rows of the `Notification` table, and messaging keeps a
per-conversation high-water mark, `ConversationParticipant.LastReadTimestamp`. **Do not unify them.**
Notification event-rows and conversation watermarks answer structurally different questions:
- A notification is a discrete point-in-time fact; once read, it stays done.
- A conversation is a durable object you reopen; "unread" means "messages after where I left off,"
  and marking-read is one timestamp write that clears an unbounded set in O(1).

Generating a `Notification` row on every incoming PM would create **two unread truths** (the
watermark AND the notification's read flag) that must be kept in sync, cleared in two inboxes, with
the attendant sync bugs. A notification would also be a pointer with no content of its own, layered
over a message that already has a first-class home and its own unread boundary.

**Rule:** private messages **never** create `Notification` rows — no category, seed row,
`RelatedEntityKind` arm, presenter arm or Messaging→Notifications dependency. The ruling, with why
private-message email is Messaging-owned: `.claude/rules/features/messaging.md` §"Private-message
email". `INotificationProducer` is not
injected by `IMessagingWriteService`. The two domains share only `IMailTransport` and the outbound
email pipeline (`layer2-services.md` §"Outbound email pipeline"; the PM rules are in
§"Private-Message Email"). The global unread-messages badge (`MessagesNavLink`,
`render-and-layout.md`) is the cross-cutting signal; the notification bell is for social/content
events.

### 1-on-1 only

Group conversations are out of scope. The N-participant data model (`ConversationParticipant`) is
kept, but the compose flow always targets a single recipient and every conversation exactly two
participants. Group discussions happen in public on-site (`/group/…`) or off-site.

## Rich Text & Sanitization

All user-submitted HTML is sanitized **server-side** with `HtmlSanitizer` (allow-list) before saving.
Never trust client sanitization, never persist raw user HTML. Full allow-list + write-path contract:
`layer2-services.md` §"User HTML Is Sanitized Once, On Save — Never On Display".

**EditorView** is universal across all text surfaces, private messages included. A compact
narrow-viewport toolbar with overflow, **if ever built**, rides the adaptivity ladder's rung-3
trigger — not a device fork (see `layer3.5-structure.md` "Third-Party Wrapper Composite" and
`layer4-style.md`'s adaptivity ladder).

## Aspire 13 Configuration

AppHost defines dev containers; it **never deploys**. The authoritative resource graph is
`AppHost/AppHost.cs` itself. Run/stop/wipe workflow: `run-server/SKILL.md` "Aspire path".

Standing rules:

- **Version alignment is a correctness constraint:** the `Aspire.AppHost.Sdk` (the csproj's
  top-level SDK — it encapsulates `Aspire.Hosting.AppHost`, no explicit package), every
  `Aspire.Hosting.*` package, and any app-side `Aspire.*` client package ride the same version.
  DCP + dashboard are delivered through the SDK's NuGet pin — a mismatched SDK runs mismatched
  orchestration binaries. `aspire update` bumps the whole set.
- **Persistent-lifetime containers + named volumes + stable secrets.** The backing containers use
  `WithLifetime(ContainerLifetime.Persistent)` and `WithContainerName("canalave-…")`, and named
  `-data` volumes where they keep data. Passwords are `AddParameter(..., secret: true)` from AppHost
  **user secrets** — a stable password is mandatory once a data volume exists (a regenerated one no
  longer matches the initialized cluster).
- **The Server consumes plain connection strings.** `WithReference(canalaveDb)` injects
  `ConnectionStrings__canalavedb` as an env var, which overrides `appsettings.Development.json`;
  plain `GetConnectionString("canalavedb")` + `AddDbContext` just works. **No Aspire Npgsql EF
  client package** — `AddNpgsqlDbContext` stays banned per `layer2-services.md` "DbContext
  Registration" (pooling vs. Scoped `IActiveUserContext`). The `cache` container is consumed by
  nothing at N=1 (`.claude/rules/layers/services.md` §"Layer 7 dissolved; Redis exorcised"). Full
  N≥2 scale-out story: `horizontal-scaling.md`.
- **The dev S3 endpoint is Garage** (`.claude/rules/features/image-storage.md`). The client side is
  **the same AWS S3 SDK code** as Cloudflare R2 in prod — interchangeable only under the three
  wire-format constraints centralized in `S3ImageStorageService.CreateClient`.
- **ServiceDefaults** holds shared cross-cutting config (telemetry, health checks, resilience).

**Dual-Configuration Strategy:** `dotnet ef` CLI cannot see AppHost's configuration. Design-time EF
tooling and the server-only run path both read the Server project's own configuration
(`appsettings.Development.json` → local Postgres 5432); the AppHost env-var injection only exists
at Aspire runtime. The two run paths therefore point at **different databases** by design.

## Read Replica Awareness

The `ReadOnlyApplicationDbContext`/`ApplicationDbContext` split is architectural **readiness** for a
future replica (`SKILL.md`: "read replica when scale demands"), not an active replication topology.
UI shows optimistic local state after a write rather than immediately re-reading through the read
context, since even a genuine replica would trail the primary slightly.

## Delete Policy Summary

- **Content** (stories, comments, blog posts, recs, polls): SET NULL on author/owner → anonymize,
  preserve. Polls: `.claude/rules/features/blog-posts.md` §"Poll-owner delete behavior". A NULL owner
  owns nothing (`layer1-data-model.md` §"Relationships & Queries").
- **Content parent → TPT child** (chapter → chapter comments, blog post → its comments and polls,
  group → group comments and group posts): RESTRICT. The service deletes the base rows first through
  `TptDelete` (`.claude/rules/layers/data-model.md` §"TPT FK posture"; `layer1-data-model.md`
  §"Hard-deleting a content parent").
- **Author story deletion:** `.claude/rules/features/stories.md` §"Author story deletion (archive
  permanence)"; rule: `layer2-services.md` §"Author story deletion".
- **Interaction data** (follows, interactions, badges, settings): CASCADE on user. **Poll votes are
  the one exception**: see "Account deletion" below.
- **Lookup tables** (tags, themes, statuses): RESTRICT → cannot delete if in use.
- **Blobs** (story covers, avatars) are not rows, so no FK reaches them. Every terminal deletion path
  captures the paths its rows name and deletes the blobs after the commit
  (`.claude/rules/features/image-storage.md` §"Blob cleanup ownership"; `layer2-services.md`
  §"Image Storage — blob ownership and cleanup").
- **Comment deletion:** a hard delete; replies are reparented to top level by
  `base_comments.parent_comment_id` `ON DELETE SET NULL` (`.claude/rules/features/comments.md`;
  `content-safety.md` §"Author-Controlled Content Actions"). That SET NULL **is** the reparent
  mechanism, so it is load-bearing and is **excluded from the content-parent RESTRICT set**.
- **Self-references** (parent tags, parent folders): `.claude/rules/layers/data-model.md`
  §"Delete Policy Summary". Top-level folder names are unique too (NULLS NOT DISTINCT), so a delete
  whose promoted sub-folder would duplicate a top-level name is rejected by the service before
  anything is deleted (`layer2-services.md` §"Group Folder Integrity").

### Account deletion — the ratified survival set

Deleting an account is a **hard delete of the `User` row** (`UserDeletionService.DeleteUserAsync`).
The corrected lists (`.claude/rules/features/account-deletion.md`):

- **Survives, anonymized (FK `SET NULL`):** stories, chapter contents, comments, blog posts,
  recommendations, series, the polls the user created, **the user's poll votes**, the private
  messages they sent (the other participant keeps the conversation), groups they founded, stories
  they added to groups, Community Spotlight placements they sponsored and slots granted to or by
  them, fanon links they made, external-identity reviews they performed as a moderator, and every
  report they filed, resolved or were answerable for (the moderation ledger).
- **Destroyed by cascade:** the login itself (the row carries email and password hash; Identity
  claims, external sign-in logins, passkeys, roles and tokens cascade), profile, stats, notification and
  discovery-filter settings, story and chapter interactions (favorites, follows, read-later, reading
  progress), likes, recommendation-success credits, custom lists, saved tag selections, badges, group
  memberships, content reveals, the kept answers to their creates of the last day
  (`CreateOnceMiddleware`), the notifications they received, their conversation-participant rows,
  the follows they made, the vouches they gave, co-author / beta-reader / acknowledgment credits,
  tag-adoption states and verified external identities. The favorites, the likes, the success credits and
  the follows they made stand in the counts of what stays, so the service deletes those itself, just
  before, and takes exactly what went off its count (`layer2-services.md` §"What a hard delete takes off").
- **Destroyed or nulled by the service** (the RESTRICT edges, resolved before the delete): comments
  other people left on their profile (through `TptDelete`), follows and vouches they received, and the
  source of the notifications they caused (nulled; the recipient keeps the notification).
- **Closed by the service** (`ReportLedger`): open reports on the account itself, on the destroyed
  profile comments, and on the messages of a conversation the deletion leaves empty.
- **Blobs:** the profile picture's blob is deleted after the commit, best-effort, with the orphan
  sweep as the backstop (`.claude/rules/features/image-storage.md`). The covers of the user's stories
  stay with the surviving stories.

**Why poll votes survive when favorites cascade:** `.claude/rules/features/account-deletion.md`.

**Conversations** (edge (a): the surviving participant keeps the thread, and a conversation left with
no participant is deleted at the source): `.claude/rules/features/account-deletion.md`. Why no
sweeper is needed: `.claude/rules/features/account-deletion.md`; why `StartConversationAsync` stays
one save: `.claude/rules/features/messaging.md` §"Conversations".

**Groups** (edge (b): a group whose last admin deletes their account, or leaves, survives with no
admin until a moderator assigns one on request): `.claude/rules/features/groups.md`;
`layer2-services.md` §"Group Membership and Role Model".

**GDPR posture** (`.claude/rules/features/account-deletion.md`). Three things bind every future
change:
1. **The anonymization must be genuine** (`.claude/rules/features/account-deletion.md`, rider (i)).
   A recommendation the story's author removed (`Rejected`, the sticky block record) refuses its
   writer's delete.
2. **No retained mapping, ever.** No `deleted_user → old_user_id` table, for support or any other
   purpose, and no softening of the hard delete into an anonymize-in-place.
3. **Account-level fields go unconditionally** (rider (iii)). The obligation this puts on the
   production log sink: `logging.md` §"Level semantics (this domain)". The application log stream
   carries user ids on auth events and on ordinary service lines, some of which pair a user id with a
   content id; a bound on the one stream reaches the id-pairing lines too. Until then the deletion
   page says plainly that server logs are not erased with the account.

*Boundary, not ruled:* two polymorphic id columns keep the bare integer of a deleted account
(`reports.reported_entity_id` on a `User` report; `notifications.related_entity_id` on the
user-anchored types). Neither maps the id to the anonymized content, so rule 2 holds.

**The deletion page's copy is the compliance surface** (`.claude/rules/features/account-deletion.md`):
`DeletePersonalData.razor` enumerates this policy in the user's terms. **Change the policy, change the
copy, in the same WU.**

## Dev-Only Diagnostic Endpoints

When a code path is hard to exercise through the real UI/auth flow during local verification
(e.g. an operation scoped to "the currently authenticated user," which would otherwise require
logging in as a throwaway fixture user), add a Development-only minimal-API endpoint that calls
the service method directly instead of reaching for a one-off temporary endpoint inline in
`Program.cs`.

**Home:** `DEFAULTS.md` DF-0003 (`TheCanalaveLibrary.Server/Diagnostics/DevDiagnosticsEndpoints.cs`,
`MapDevDiagnosticsEndpoints`), in the same `{Feature}Endpoints.Map{Feature}Endpoints` shape as
`StoryEndpoints`.

See `.claude/skills/run-server/SKILL.md` "Dev diagnostics endpoints" for the verification workflow
(pairs with direct `psql` fixture setup/assertions).
