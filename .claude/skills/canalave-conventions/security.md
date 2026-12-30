# Security Conventions

Security-hardening rules for The Canalave Library. The threat model is a public UGC site: **every
byte a client sends — headers, MIME types, file contents, form values, event payloads — is
attacker-controllable.** Nothing the browser claims about itself is trusted; validation happens
server-side, at or below the service layer.

Viewer access gating (the Class-A security-boundary vs Class-B mature-consent split, interstitials,
gated-existence reads) is governed by its own model — this file owns the
transport/hardening half, that model owns which reads a viewer may see at all.

## Upload Content Pipeline (sniff + re-encode)

All user image uploads pass through `ImageUploadProcessor` (`Server/Images/`), the single
shared step both storage implementations call before writing bytes anywhere. The browser's
claimed MIME string is a **fast-fail pre-check only** — the stored format is decided by the
actual bytes. Why the steps the class doc lists are there:
- **Buffer with hard cap:** the *only* size check, for seekable and non-seekable streams alike
  (`.claude/rules/features/image-storage.md`).
- **Strip metadata:** EXIF can carry GPS coordinates — privacy issue, not just attack surface. The
  ICC color profile is **kept** (visual fidelity).
- **Downscale:** display never needs more; bounds storage and bandwidth.
- **Re-encode:** re-encoding is the real security payload of the pipeline: it proves the file is a
  genuine image and discards polyglot payloads, trailing data, and crafted metadata that survive a
  signature check alone.

Library: **SixLabors.ImageSharp, held at 3.1.12** (Split License — free below the
small-business revenue threshold; a hobby fanfiction site qualifies. Re-check terms if the
project ever takes money beyond donations). **Do not bump to 4.x or 3.2.x without the owner's
call:** both lines run Six Labors' build-time license
check (`$(SixLaborsLicenseKey)` — a Release build fails without one, a Debug build only warns).
3.2.0 shipped the 2026-10 security fixes *together with* that check, so the 3.1.x line gets no
more security patches. The five
2026-10 advisories are accepted risk; see §"Dependency Vulnerability Scan Cadence". If the owner
picks a key, take **4.1.2+**: 3.2.x carries the fixes but still fails the scan (the GitHub-reviewed
ranges recorded on 2026-10-12 run to `<= 4.1.1`). Dependabot's 3.2.x minor-bump PR fails CI's
Release build for want of a key, which is expected, not a regression.

**Rules:**
- No storage implementation ever writes caller-supplied bytes; both consume
  `ImageUploadProcessor.ProcessAsync(...)` output (bytes + sniffed content type + extension).
- Memory bound: worst-case transient decode is ~256 MB (64 MP × 4 B); the per-user
  `ImageUpload` throttle bounds concurrency. Revisit `MaxSourcePixels` before any
  bulk-import feature.
- SVG stays off the allow-list (`.claude/rules/features/image-storage.md`): SVG is XML that can
  carry scripts (stored XSS); raster only.
- **Every refusal is user-facing** (`.claude/rules/features/image-storage.md`).
- The pipeline decodes and encodes **only** the three allow-listed formats (`SniffConfiguration`
  serves both `Identify` and `Load`), runs no image processor beyond `AutoOrient`/`Resize`, and
  **never reads `IccProfile.Entries`** (the ICC profile passes through as raw bytes). These three
  keep the 2026-10 ImageSharp advisories unreachable on 3.1.12.
  `ImageUploadProcessorAdvisoryTests` guards the TIFF and ICC halves with the advisories' own
  payloads.

### Archive imports (EPUB / DOCX)

`ImportLimits.MaxFileBytes` bounds the **upload**, but a compressed size bounds nothing about the
decompressed size — a kilobyte-scale entry can inflate to gigabytes, and a parser that reads it holds
all of it. So after the ZIP magic sniff, **both** paths (EPUB and DOCX) call
`ArchiveGuard.EnsureWithinLimits` (`Server/Import/`). It counts the **real** decompressed bytes,
never the central directory's declared sizes, which the uploader controls. Cost: a legitimate
archive is decompressed twice (guard, then parser). Bounded by the cap and by the `ImportParse`
concurrency limiter.

## Write Throttling (service layer — the transport-agnostic boundary)

**Why the service layer:** user writes reach L2 services over BOTH transports — the SignalR
circuit (first visit under `InteractiveAuto`, which keeps the circuit path alive permanently)
and per-feature HTTP endpoints (WASM revisits). HTTP rate-limiting middleware never sees circuit
traffic, so the only single enforcement point covering every transport is the service method
itself. This parallels the authorization rule in `identity-and-authorization.md`
§"Authorization Has Two Enforcement Surfaces": UI affordances are UX, the service is the
boundary.

The contract is `IWriteRateLimitService.EnsureAllowed` (Core/Security/), one per-user token bucket
per `WriteActionKind`, whose limits are `ServerWriteRateLimitService.DefaultLimits`. No
`System.Threading.RateLimiting` types leak into Core.

**Rules:**
- The `EnsureAllowed` call goes **after everything the write refuses the request for** (its form, a
  taken name, a parent that is gone or hidden), so that a refused request spends nothing, and
  **before the first tracked mutation** (never between a mutation and its save: a refused call would
  leave the dirty entity for a later `SaveChanges` in the same call). It goes before the sanitizer
  too, unless a check needs the sanitized text.
  - **A check inside the write's `WriteTransaction`** has the charge after it there, once however
    often the delegate starts over (`CreateSeriesAsync`), or is made before the charge as well
    (`CreateChapterAsync`). What only the write itself finds, such as a name another request took
    after the check, is charged.
  - **Three kinds are charged before their checks.** `Vote`: every call spends (owner ruling).
    `Reveal`: a target the viewer may not see spends as a missing one does. `ImageUpload`: what it
    bounds is the reading and decoding of the file, so all but the claimed type is checked after it.
  - **`RepeatRequest` guards a *notification*** (why it is report-tier:
    `.claude/rules/layers/security.md`), so its call sits on the notifying branch: a self-owned
    lineage link auto-approves and notifies nobody, and a target story whose author's account is gone
    has nobody to tell.
  - **Why that bucket charges *every* notifying request, first requests included.** A state guard
    ("one re-request per decline"), which an owner ruling allows in place of the bucket
    (`.claude/rules/layers/security.md`), does not close the vector. `RevokeAsync` deletes a
    Declined credit and `DeleteLineageAsync` deletes a Rejected link, both from the UI, so
    revoke-then-request takes the fresh-insert branch and re-notifies with no evidence of the repeat
    left. The service cannot tell a first request from a repeat, so it charges both. Consequence the
    owner may revisit: crediting a sixth collaborator in one sitting waits three
    minutes.
  - **The reveal's target check is the viewer's confidentiality predicate, never ground truth**
    (`.claude/rules/features/content-gate.md`).
- **Select by cost, not by write-vs-read** (it stands: `.claude/rules/layers/security.md`; it
  matches current MS rate-limiting guidance, which drives limiter choice from "the resources used:
  time, data access, CPU, I/O"). Two classes need protection:
  - *Abuse-prone writes* (creates content another user sees, or is unbounded): add an
    `EnsureAllowed` call under an existing kind, or add a kind + its `DefaultLimits` row.
  - *Expensive operations that never commit* (file parsing, heavy decode, document generation):
    the token bucket never sees them — bound them with an edge **Concurrency Limiter** instead
    (`"ImportParse"`, `"ExportGenerate"`; Program.cs). Both are server-wide and unpartitioned, so
    they bound anonymous callers too — export stays unauthenticated ("export = what you can read").
- Over HTTP, `EndpointHelpers.ExecuteAsync` translates `WriteRateLimitExceededException` into a
  bodied 429 — **no `Retry-After` header** — from which the WASM client rebuilds the exception,
  so every client service gets the "wait N seconds" message with no per-class wiring (`layer5-wasm.md` §"The Error-Translation
  Contract"). The edge limiters' 429s are the other shape (plain text + `Retry-After`; see below).
- Tests: `TestAppFactory` registers a pass-through `FakeWriteRateLimitService` by default
  (existing integration tests legitimately hammer write services in loops); throttle-behavior
  tests re-register the real service with a tightened limits table.

### Unthrottled write surfaces — the enumeration

Every user-reachable write without a bucket is listed here with its reason (`DEFAULTS.md`
DF-0009). How a row is classified: `.claude/rules/layers/security.md`.

| Surface | Why no bucket |
|---|---|
| **Edits** — `UpdateStoryAsync`, `UpdateChapterContentAsync`, the two blog-post updates, `EditCommentAsync`, `UpdatePollAsync`, `UpdateSeriesAsync`, `UpdateArcAsync`, list rename/visibility, `UpdateGroupAsync`, recommendation `EditAsync`, saved-selection `UpdateAsync`, folder rename/reorder | **Exempt, conditionally** (`.claude/rules/layers/security.md`). Until the caps half lands, the exemption stands inside its own void condition — recorded here, not papered over. |
| **Deletes and removals** — every `Delete*`/`Remove*` (including `RemoveCoverArtAsync`, `RemoveVouchAsync`, reveal `RemoveAsync`, and the author story delete `DeleteStoryAsync`), `RevokeAsync`, `DeleteLineageAsync`, `UnfollowAsync`, `DismissHelpfulPromptAsync`, group `LeaveAsync`, chapter move / set-primary | Removes or reorders the caller's own rows; creates nothing another user sees. `DeleteStoryAsync` also removes other users' rows that exist only because of the story (comments, recommendations, reading state, list/series/group entries — they do not outlive their subject: `.claude/rules/features/stories.md`); it is still unthrottled, because each call destroys one owned story irreversibly, notifies nobody, and cannot be looped on the same target. |
| **Silent toggles** — `SetUserStoryInteractionStateAsync`, `SetReadItLaterFromRecommendationAsync`, `MarkStartedAsync`, `MarkCompletedAsync`, the three `SetLikeAsync` (no notification, §6.11), `SetReceiveAlertsAsync`, `SetHighlightedByAuthorAsync` (also capped per story), group `JoinAsync`, list/series membership and reorder, folder assign/unassign, poll close/archive, chapter read marks, messaging mark-read/archive, notification mark-read/settings, `SetOverrideAsync`, recommendation `RecordSuccessAsync` | Idempotent state on the caller's own rows; UX-hostile to limit (the 2 s client debounce absorbs click frequency). `ServerChapterReadMarkWriteService` is **not** buffered (its own doc) — a self-scoped per-chapter / per-story toggle with no fan-out. `RecordSuccessAsync` consumes the caller's one attribution per story; the consumption is the bound. |
| **Notifying toggles** — `FollowAsync`, `VouchAsync`, `SetHiddenGemAsync` (also capped at `MaxHiddenGemsPerUser`), recommendation `RequestRevisionAsync` / `UnblockAsync`, a profile blog post's publish (the false→true edge re-notifies followers), `ApproveLineageAsync` (Pending → Approved once per request) | The bound is `CreateCoreAsync`'s dedup: at most **one unread** notification per (type, source, related entity) per recipient (`ServerNotificationWriteService`). A toggle loop re-notifies only after the recipient reads the last one. Advisory (sequential callers; `.claude/rules/layers/services.md`, Check-then-act posture per family). This bounds the tray, not the churn. `VouchAsync`'s cap (`MaxVouchesPerUser` = 5) and its idempotence bound rows, not notifications: a vouch → `RemoveVouchAsync` → vouch loop on one target re-notifies on every insert, so the dedup is its bound too. |
| **Respondent answers** — acknowledgment `AcceptAsync` / `DeclineAsync`, lineage `RejectLineageAsync` | Each answers a request another user made and is scoped to the respondent (the credited user; the target story's owner). Each is Pending-only, one transition per request, so the requester's `RepeatRequest` bucket bounds how often there is anything to answer; none notifies. Accept moves the beta-reader counter once per request, and its badge award is server-internal (`AwardAsync`, below). |
| **Hard-capped** — Spotlight `RedeemSlotAsync`, badge `SetDisplayOrderAsync`, `EnsureMyVerificationCodeAsync` | `RedeemSlotAsync` is user-facing, not mod-only: the consumed grant is the rate limit, and grants are mod-gated (`ServerSpotlightSlotAllocator`). `SetDisplayOrderAsync` is a self-scoped reorder over owned badges. The verification code is idempotent. |
| **Story status moves** — `TransitionStatusAsync` | Updates one row in place through the transition table and notifies nobody. It never re-stamps `PublishedDate` or `LastUpdatedDate`, so a loop cannot bump the story; a submit/withdraw loop re-stamps one queue row and never adds one. |
| **Chapter publish** — `SetPublishedAsync` | The new-chapter fan-out fires once per chapter, on the `FirstPublishedDate` stamp, so it is bounded by chapter creates: one `ContentCreate` charge makes one chapter, or an import's, at most `ImportLimits.MaxChaptersPerImport`. A republish never re-notifies. |
| **Group curation** — `AddStoryAsync` | **Not exempt by ruling.** Each add of a distinct story notifies every opted-in member (type 60) and the story's author (25), anchored on the new `GroupStory` row (`.claude/rules/features/notifications.md`), so dedup never merges two adds; an admin's remove + re-add mints a new row and re-notifies. What bounds it today: members opted in (`NotifyForNewStory`) and can leave, and each story can be in a group once. Folder CRUD is group-admin-only structural curation with no notification. |
| **Saved tag selections** — `CreateAsync`, `UpdateAsync`, `CopyPublicSelectionAsync` | Owner ruling: covered by the per-selection entry cap, not by a bucket: a save refuses more than `StoryFilterDto.MaxTerms` included or excluded tags (`SavedTagSelectionValidations.CanSave`), and a copy takes a source that passed it. Unlike custom lists (100), **no per-user selection-count cap exists**. |
| **Server-internal** — the `ServerNotificationWriteService` fan-out, badge `AwardAsync` | Never user-invoked: notification producers are classified at their callers; `AwardAsync` is deliberately unmapped (`BadgeEndpoints`) and runs server-side only. |
| **Buffered loss-tolerant signals** — reading progress, user activity | In-process buffers keyed per (user, chapter) / per user; a loop overwrites one buffer slot (`layer2-services.md` §"Signal Buffering"). |
| **View ping** — `RecordViewAsync` (anonymous) | **Ratified unthrottled** (`.claude/rules/layers/security.md`). |
| **Content gate, the other two** — anonymous reveal, `/content-gate/mature` | The anonymous reveal writes only the viewer's own cookie (LRU-capped at 50); the mature flip is a self-scoped setting plus a cookie reissue. |
| **Moderator/admin-gated** — all of `IModerationWriteService` (including `AssignGroupAdminAsync`, story approve/reject, `SetCanAutoApproveAsync`), EV approve/reject, `SetIntsAsync` (`RequireModerator`), tag writes (`RequireModerator` + the `TagWrites` edge policy), Fanon `LinkGroupAsync` / `NotifyNewAuthorsAsync`, Spotlight `GrantSlotAsync` / `RevokeSlotAsync` (`RequireModerator`) | Mod actions are never throttled. **Fanon's author half** (`AdoptAsync`, `AdoptAllAsync`, `SetDismissedAsync`) is user-facing, not mod-gated: self-scoped to the caller's own stories, no notification; HTTP carries `TagWrites`, the circuit path is unthrottled. |
| **Self-scoped settings and account** — profile / reader / privacy / author / appearance settings, filter settings, the new-message email preference (`SetMyNewMessageEmailEnabledAsync`), self account deletion | Self-scoped. Avatar upload is covered by `ImageUpload`. The email preference is one idempotent column write on the caller's own row and sends nothing. |
| **Outside sign-in's account** — `ExternalLoginRegistrationService.RegisterAsync`, `CorrectAddressAsync` | Only the static account pages call them, so the bound is the edge's limit on POSTs under `/Account` (Program.cs, per client IP). One outside sign-in makes one account. A correction changes only the caller's own account, while its address is unconfirmed, but each one mails whatever address was typed, so that limit bounds the mails too. |
| **A create's kept answer** — `CreateOnceMiddleware` | Any POST that names a create key has its answer stored, for a day; of each member the newest `KeptPerMember` are kept, and none longer than a create's can be. |
| **Import `/resplit`**; **unsubscribe** | `/resplit` re-splits an already-parsed result (bounded by `ImportLimits`, no decode). Both unsubscribe groups (`/unsubscribe/{token}`, `/unsubscribe/messages/{token}`) carry the `Unsubscribe` edge policy (anonymous, per-IP). |

## HTTP Edge Rate Limiting

`AddRateLimiter`/`UseRateLimiter` covers the surfaces that are plain HTTP, plus one surface that
is also reachable over the circuit (the `TagWrites` exception below). The policy set, with each
policy's reason, is in Program.cs.

**An edge policy never doubles a service bucket.** A write whose service calls `EnsureAllowed`
takes **no** `RequireRateLimiting(...)`: the bucket already covers both transports, and a second
limit at the edge would bind WASM callers only. Edge policies are for plain-HTTP surfaces, with one
standing exception: `TagWrites`, on the moderator tag API and Fanon's author half. Both are also
reachable over the circuit, so it binds WASM callers only. It doubles no bucket (mod writes have
none; the Fanon author half has none) — §"Unthrottled write surfaces", moderator/admin-gated row.

**Rules:**
- Rejections are **429 with a small plain-text body**, plus a `Retry-After` header when the
  limiter knows one (the window limiters do; a concurrency limiter has no refill time, so its
  429 carries none). The body is
  load-bearing: `UseStatusCodePagesWithReExecute` answers a body-less rejected GET with the HTML
  status-code page.
- **Per-IP partitioning is meaningless in production until the ForwardedHeaders work
  lands** — behind Cloudflare, `RemoteIpAddress` is a Cloudflare IP for everyone. The limiter
  is correct as written for dev/tests and becomes correct in prod only together with the
  `CF-Connecting-IP` / `KnownNetworks` configuration (§"Deployment-Time Hardening"). Do not
  tighten per-IP limits to compensate before then.

## Response Headers & CSP

`SecurityHeadersMiddleware` (`Server/Security/`) adds these to every response, and `CspPolicy`
builds the CSP string; what each header defends against:

| Header | Defends against |
|---|---|
| `X-Content-Type-Options` | Browsers MIME-guessing uploads into HTML/JS |
| `X-Frame-Options` | Clickjacking (legacy browsers) |
| `Referrer-Policy` | URL leakage to third parties |
| `Permissions-Policy` | Unused browser APIs |
| `Cross-Origin-Opener-Policy` | Cross-window scripting |
| `Content-Security-Policy` | XSS execution even after sanitizer bypass |

One enforced CSP header exists even in Development, where the full policy is Report-Only: the
framework itself emits `Content-Security-Policy: frame-ancestors 'none'` from the
`ContentSecurityFrameAncestorsPolicy` option — expected, and it must never grow script directives.

**Standing rules:**
- **No new raw inline `onerror=`/`onclick=`/`on*=` attributes in markup** — they are inline
  script under CSP. Image fallbacks use the delegated pattern: `data-fallback-src` (swap src
  once), `data-hide-on-error` (hide element), `data-sprite-fallback` (sprite chain via
  `spriteFallback`), handled by `SharedUI/wwwroot/js/img-fallback.js`'s capture-phase error
  listener. Blazor `@on*` handlers are server-dispatched and unaffected.
- Every `<script>` and `<link>` is served by the site itself, and the CSP names no other site
  (`CspPolicyTests`), so that a page works wherever the site is reached. What others publish goes into
  `SharedUI/wwwroot/lib/` unchanged, from npm, with its licence and its version in its path, and into
  `App.razor` through `@Assets`.
- CSP changes are verified by browsing the report-only console before enforcement changes ship
  (see `run-server/SKILL.md` for the drive-the-UI mechanics).

## Identity Hardening

- **Open redirects:** `IdentityRedirectManager` only redirects to relative/local URIs — any
  `ReturnUrl` flowing into a redirect goes through it (or `LocalRedirect`), never raw
  `NavigationManager.NavigateTo(userSuppliedUrl)`.
- `RequireConfirmedAccount = true` stands.

## Account-Status Enforcement

- **Single choke point:** sign-in blocking lives in `CanalaveSignInManager.CanSignInAsync`, which the
  framework's password, passkey, authenticator-code and external-login paths ask
  (`SignInManager.PreSignInCheck → CanSignInAsync`), so it covers them without touching each page. Its
  recovery-code path asks nothing, so `CanalaveSignInManager` overrides it to ask. Nor do `SignInAsync`
  and `RefreshSignInAsync`, so it also asks in `SignInWithClaimsAsync`, through which every sign-in and
  those two write the cookie: for an account that may not sign in they do nothing, and they do not say so.
- **A refused sign-in says why, but only once the account is proved** by its password, passkey or
  outside sign-in. The framework answers `NotAllowed` before it looks at a password, so the login page
  checks the password itself before it says more than "Invalid login attempt.", and counts wrong ones
  towards the lockout as the framework does for any other account, so where the lockout falls does not
  tell a stranger the account's standing.
- **Expired suspensions are allowed through as-is** — the predicate is read-only (no lazy status
  restore at the choke point); `AccountStatus` stays `Suspended` in the row until a moderator
  changes it, but `CanSignInAsync` stops blocking once `SuspendedUntilUtc` has passed. The moderator
  lever that writes `Active` back is **Reinstate** (`IModerationWriteService.ReinstateUserAsync`) —
  the only path out of `Banned`. What shows a standing takes an expired suspension for over
  (`AccountStatusDto.Now`), so nothing is left to clear.
- **A suspension always carries a future end date** (`.claude/rules/features/moderation.md`).
- **Active sessions are killed on Suspend/Ban, not on Warn.** `ApplyAccountActionAsync`
  (`ServerModerationWriteService`) calls `UserManager.UpdateSecurityStampAsync` after setting
  `Suspended`/`Banned`. Two checks compare the stamp every 30 minutes: Identity's own
  `SecurityStampValidator` refuses the cookie, and `IdentityRevalidatingAuthenticationStateProvider`,
  which never sees the cookie, signs a live circuit out, at the time that the cookie the page was opened with
  is due its own check, which the sign-in's `MadeAt` claim tells. A page that needs no sign-in stays on screen, and
  the services answer it as signed out from then on. The next sign-in then meets the now-blocking
  `CanSignInAsync`. No renewal in between keeps the session, since a renewed cookie would hold the new
  stamp. A `Warned` user is not logged out — the warning surfaces as a banner, not an ejection. The
  30-minute ejection window, for which the account pages alone do not wait ("An ended session changes nothing that
  signs its member in" below), is deliberate (`.claude/rules/features/identity.md`) — server-side
  enforcement holds throughout it regardless (every read/write still goes through
  `RequireModerator()`/owner checks and the blocked cookie).
- **A new stamp ends every session of the account but the one the change was made in.** Most of Identity's
  own changes to an account (its password, address, phone number, authenticator key, two-factor sign-in, a
  removed outside sign-in) give it a new stamp, so a page that makes one calls `TryRefreshSignInAsync` after it,
  or the session it was made in ends too (`UnrenewedSessionTests`). In a session that a change elsewhere has ended, and in
  a suspended or banned member's, that call renews nothing and still answers true (`CanalaveSignInManager`). It answers
  false where the renewal failed and the session is no longer good: the change is stored all the same, so the page goes to
  the sign-in page, which says so and leads back (`IdentityRedirectManager.RedirectAfterChange`), or, where it answers in
  place, says both itself (`SignInAgain`). At each of its checks a
  page open on a circuit asks its browser which stamp the cookie it holds by then has (`/Account/SessionStamp`): it stays
  where that is the account's present one, and ends where it is an older one or the browser holds no session of the member's
  any more. Only the browser can tell: a copy of the old cookie, a thief's say, has pages open in the same session, and
  those are to end.
- **What an open page sends with nobody there does not make its session last longer,** or a computer left on would never sign
  its member out. So a new request that a page sends by itself is added to `IsSentByAnOpenPageItself`, and a page loads
  itself anew only once somebody uses it (`ReconnectModal.razor.js`), since the site cannot tell that load from a person's.
- **A log-out ends its own session alone, everywhere at once** (`EndedSessions`), as does another member's sign-in in the
  same browser. The stamp stays, so what tells the session is a claim: `SignInWithClaimsAsync` gives it, and whatever
  makes the session's claims anew passes it on. An open page on a circuit is itself signed out only later
  (`EndedSessionCircuitHandler`).
- **A page on a circuit whose session has ended goes on once its browser is signed in as the same member again,** as the
  page in WebAssembly does. Whatever signs a browser in, a login form answered again included, calls `SignInsMade.Tell`,
  which has the member's ended pages ask their browsers, and the answer is the browser's own sign-in, sealed by the site for
  that one question (`IdentityRevalidatingAuthenticationStateProvider.TakeUpAsync`). Neither the stamp, which every page
  holds, nor a sign-in made in some other browser is enough.
- **An account form sent again is answered as it was the first time,** also when both presses come at once
  (`SentAgainMiddleware`), until the account changes or its member signs out, so its page never looks for its own
  second press. That holds for a page that makes its change through `UserManager` and answers it with a redirect;
  `AnsweredInPlaceTests` finds one that makes the change itself and answers in place, and no other. One that answers
  in place, as a page that shows what it made does, is run again on a second press and must then say what is so by then.
- **An ended session changes nothing that signs its member in, and does not delete the account.** Until its
  next stamp check it could give whoever holds it a way in that lasts, so under `/Account/Manage`, and for the
  passkey options that its page asks for, the cookie's stamp is compared at every request
  (`OnValidatePrincipal` in `Program.cs`). A page or an endpoint by which a session does either goes under that
  path (`AccountChangePlaceTests`); whatever else a session may do, an ended one can do until that check.
- **`AccountStatusBanner` is responsive via a live read, on a full page load and on every navigation, not a claim**
  (`identity-and-authorization.md` §"Account Status Is Display-Only, Read Live"; why it renders
  Suspended and Banned too: `.claude/rules/features/identity.md`).

## External story links — verified by a moderator's own browser

Both tiers confirmed by a moderator opening the URL in their own browser — **no server-side outbound HTTP / scraping, ever** (SSRF surface + Cloudflare/FFN blocking risk; permanently deferred, not a future phase of this feature).

## Data Protection Keyring

Auth cookies and antiforgery tokens are encrypted with the Data Protection key ring. Unpersisted
keys die with the process → every deploy logs out every user and breaks every open form, which is
why the ring persists to Postgres (Program.cs; deliberately no `ProtectKeysWith*`:
`.claude/rules/features/identity.md`). `SetApplicationName` is mandatory — without it key
isolation derives from the content-root path and a moved deploy directory silently invalidates
every cookie.

**Operational notes:** default 90-day key lifetime stands; rotation is automatic and old keys
are retained — **never delete rows from `data_protection_keys`** (deleting = permanent loss of
everything they protect).

## One-click unsubscribe tokens (shared convention, owner ruling)

Every outbound non-transactional email carries a one-click unsubscribe. The owner's ruling makes the pattern a
**shared convention, not shared code**: each owning feature mints its own token service and
endpoint, and both conform to these rules.

- **One Data Protection purpose per owning feature, versioned.** Bumping the suffix invalidates every
  outstanding token of that feature at once. A token minted under one purpose never reads under
  another, so a notification link can never silence private-message email or the reverse.
- **The payload carries only the target identity:** the user id, plus whatever names the one
  setting. Never a session, an auth ticket or anything readable.
- **Exactly one action, disable-only, idempotent.** A token can only turn its one setting off. It can
  never enable anything, read data or sign anyone in. Mail clients and link scanners re-POST, so a
  repeat answers the same success page.
- **Anonymous, antiforgery-exempt `POST`; read-only `GET`.** The RFC 8058 one-click `POST` comes from a
  mail client with no cookies, so the signed token is the credential. The visible footer link opens a
  `GET` that only renders a confirmation form posting to the same URL: link scanners follow every
  `GET` in a message.
- **One failure page.** A tampered, expired, rotated-key or foreign-purpose token, and a valid token
  for an account deleted since the mail went out, all answer the same 400 "link no longer valid"
  page, logged once at Information. The page never says which.
- **Rate limited** by the per-IP `"Unsubscribe"` edge policy (§"HTTP Edge Rate Limiting").
- **Headers:** the RFC 8058 pair, `List-Unsubscribe: <absolute url>` plus
  `List-Unsubscribe-Post: List-Unsubscribe=One-Click`, always together.
- **Shared presentation, separate tokens.** Both landing pages render through
  `Server/Email/UnsubscribeLandingPage` (a self-contained HTML shell, no layout). That is presentation
  infrastructure; the token services stay separate classes.

## Dependency Vulnerability Scan Cadence

`dotnet list package --vulnerable --include-transitive` runs on every CI run, **report-only**; why,
and when it becomes a hard gate: `.claude/rules/layers/hosting.md`.

**Pin rules.** Every explicit pin of a package that would otherwise float transitively carries a
comment in its csproj saying why it exists. A pin in a test project says it is test-only. Two
pins carry extra rules:
- **AngleSharp moves with HtmlSanitizer.** The Server's direct `AngleSharp` reference (used by the
  export/import DOM walks) is also the parser the sanitizer, our trust boundary, runs on. It stays
  inside the range the `HtmlSanitizer` release in use declares (at or above its floor, same
  major), on the newest patched 1.x stable, and never below an advisory's fix. Treat every
  AngleSharp bump as a sanitizer change: it lands only with `HtmlSanitizationServiceTests`
  (including the mXSS canaries) and the Export/Import tests green. A new AngleSharp major waits for
  an HtmlSanitizer release that declares it; the 0.17 → 1.x jump is why. On every bump, also read
  AngleSharp's own repository advisories. They can land before the GitHub-reviewed database that
  the scan reads; GHSA-cgp3 did. Tests.RazorComponents (bUnit) pins the same AngleSharp version.
- **ImageSharp stays at 3.1.12** (§"Upload Content Pipeline").

**The allow-list is the defence in depth.** Through 1.8.4, AngleSharp still writes `<`/`>` raw
inside serialized attribute values; the advisory text names this as an ingredient, but the 1.5.0
fix did not change it. So the allow-list remains the defence in depth (`layer2-services.md` §"User
HTML Is Sanitized Once, On Save"): it admits no attribute except a scheme-checked `href`, and
`data-list`, which is read only to tell Quill's bullets from its numbered items and is removed
before the HTML is written out, so no stored or served HTML carries it.

**Accepted risk — ImageSharp 3.1.12.** On 3.1.12 every
vector is unreachable through `ImageUploadProcessor`, the only ImageSharp consumer, while the three
constraints in §"Upload Content Pipeline" Rules hold. The report-only scan keeps listing ImageSharp.
That is expected, not a regression.

**The scan cannot see the host runtime.** The Server, the only internet-facing consumer, never
uses the `System.Security.Cryptography.Xml`, `Microsoft.Extensions.Identity.Core` or
`Microsoft.Extensions.Validation` packages: .NET 10 prunes them, and the assemblies come from the
ASP.NET Core shared framework (`Microsoft.AspNetCore.App` ships its own copies). So in production
their advisories close only when the host runs a patched runtime, not through the package versions
the scan reads: ≥ 10.0.13 for the Crypto.Xml advisories, ≥ 10.0.16 for the Identity.Core and
Validation ones, so **≥ 10.0.16** for all of them. A framework-dependent deploy takes whatever
runtime its host has, so the host must run a patched .NET servicing release.

## Deployment-Time Hardening

Security items that only make sense at deployment. Each carries its
constraint or reason:

- **Cloudflare SSL/TLS mode Full (Strict)** — edge-to-origin hop encrypted and validated.
- **Origin firewall restricted to Cloudflare IP ranges** — otherwise attackers bypass every
  edge protection by hitting the droplet directly.
- **ForwardedHeaders** — honor `CF-Connecting-IP` with `KnownNetworks` = Cloudflare ranges
  only. Prerequisite for per-IP rate limits and IP logging to mean anything in prod
  (§"HTTP Edge Rate Limiting").
- **Serve user uploads from a separate origin** (R2 public domain / CDN host) — defangs any
  stored-XSS-via-upload residue by moving user bytes off the cookie-bearing origin. Then
  tighten CSP `img-src` from `'self' data:` to the specific host.
- **Turnstile (or equivalent) on registration** — spam-bot damping.
- **HSTS tuning** — raise `max-age` toward 1 year + `includeSubDomains` once the domain is
  stable; `preload` only when certain.
- **CSP enforce verification against the real domain** — one browse pass with enforcement on
  in the production topology before launch.
- **Patched .NET runtime on the host.** The deploy host or base image runs the current .NET 10
  servicing release (≥ 10.0.16 for the shared-framework advisories) and moves with each Patch Tuesday. The
  package scan cannot see the shared runtime (§"Dependency Vulnerability Scan Cadence").
