---
paths:
  - TheCanalaveLibrary.Server/Identity/**
  - TheCanalaveLibrary.Core/Identity/**
  - TheCanalaveLibrary.SharedUI/**
  - TheCanalaveLibrary.Server/**/Program.cs
---

# Identity and sign-in

What the sign-in hardening and account-status enforcement deliberately leave out, which sign-in flows are kept, and why; why stamping a user's activity needs no consent banner; and which SharedUI components may inject `IActiveUserContext`.

## Hardening scope settled

- Data Protection keyring persists via `PersistKeysToDbContext<ApplicationDbContext>` + `SetApplicationName` (F1 L2 scope; keys table rides `ApplicationDbContext`'s migration tree); deliberately no `ProtectKeysWith*` — rationale in `security.md` §`Data Protection Keyring`. (chosen 2026-07-06)
- On Linux there is no DPAPI; a self-managed certificate adds key-management burden against a threat (DB-read access) that already implies full compromise of what the keys protect. Revisit only if DB backups ever land somewhere less trusted than the database. (chosen 2026-07-06)

## Identity scaffold prune-vs-keep

- **Resolved: keep all three flows (2FA, passkeys, external login), across the board** — Brian intends to support them going forward. (chosen 2026-07-31)

## Account-status enforcement

- **Deliberately widened while doing this:** the banner now renders all three non-Active states, not just Warned — Suspended/Banned are reachable *only* via the live read (a claim can never carry them, since `CanalaveSignInManager` blocks that user at sign-in), and the 30-minute stamp-bump ejection window is a deliberate, unshortened latency (settled with the user, 2026-07-30) that would otherwise leave a Suspended/Banned viewer silently sitting in a dead session — the banner is the disclosure that window now requires (§13 transparency axiom, `content-safety.md` `Account Actions`). (chosen 2026-07-30)
- `AccountStatusBanner` re-reads status live on every in-app navigation instead of relying on the baked sign-in claim, so a freshly-Warned (or Suspended/Banned) user sees it within one navigation, not at next sign-in. Turned out the notification was **not** actually `the immediate channel` it was described as — `NotificationBell` had the identical mid-session-staleness bug (no refresh mechanism at all until it was given the same navigation-triggered re-query the messaging unread-badge already used). (incident 2026-07-30: the account-status banner and the notification bell both showed stale state mid-session)

## `SiteDailyStat`/`DailyStoryStat` requirements + `active_users`/`last seen` privacy stance

- **Privacy stance for `active_users`:** `User.LastActiveUtc` is stamped for authenticated requests only, riding the existing strictly-necessary auth-session cookie — first-party functional data, not tracking-cookie/ad-tech, so no consent banner is needed; consistent with the ad-free community ethos. (chosen 2026-07-10)

## The two identity sources / `IActiveUserContext` is server-only

- **BB-03** (= MA-004/604): the `IActiveUserContext won't exist in WASM` premise deleted; the rule restated as testability discipline with 2 ratified exceptions (UserActivityTracker, SettingsPage). (chosen 2026-07-18)
