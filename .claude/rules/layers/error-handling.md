---
paths:
  - TheCanalaveLibrary.Core/Errors/**
  - TheCanalaveLibrary.SharedUI/Errors/**
  - TheCanalaveLibrary.SharedUI/BrowserCalls/**
  - TheCanalaveLibrary.SharedUI/Drafts/**
  - TheCanalaveLibrary.SharedUI/DeviceStorage/**
  - TheCanalaveLibrary.SharedUI/Toasts/**
  - TheCanalaveLibrary.Server/Components/**
  - TheCanalaveLibrary.SharedUI/**/*.razor
  - TheCanalaveLibrary.SharedUI/wwwroot/js/**
---

# Error handling

How a fault reaches the user, and how an unsaved draft survives one.

## Error-handling UX + strategy

- (2) **Layered island error boundaries** — page + chrome + card + comment-section, not global-only; a fault degrades its island, the circuit and every other island survive. (3) **Hybrid feedback channels** — inline for form/validation, a minimal toast channel only for transient non-blocking system events. (4) **Editor draft safety = device-local localStorage autosave + restore** (survives teardown/reload/crash, identical under Server and WASM; `[PersistentState]` rejected — prerender-handoff-only), on top of editor-scoped containment. Secondary rules: only typed user-facing exceptions surface their message (`ExceptionPresenter`, generic + on-screen error id = trace id otherwise); retry of *user operations* is manual only (`Try again` affordances — never automatic re-submit; the pre-existing Npgsql `EnableRetryOnFailure` connection-level retry is unchanged); the last-resort surfaces (`#blazor-error-ui` — restored to `App.razor`, it was stranded in the Identity-only `MainLayout` leaving interactive pages with no teardown surface — and `ReconnectModal`) adopt the design language. (chosen 2026-07-06)

## Layered error boundaries (containment)

- Boundaries are the last resort for the *unexpected*, never the channel for an expected refusal: a write handler catches the typed refusal and shows it inline (`layer3-logic.md` §`Optimistic Updates & Debounce` rule 4). The page boundary wraps `@Body`, so an escaped refusal from a small toggle replaces the whole page. (incident 2026-09-30: refusals escaping the interaction panel and `FollowButton` replaced the whole page)
- When the refusal means the row moved under a list page (another tab or moderator already acted, or the row is gone), the handler also reloads the list, keeping the message, so the stale row stops offering actions on a state it no longer shows. A failed reload is appended to the refusal, never shown instead of it. The shape is `PageLoader`'s reload with `refused` in `MyStoryLineagesPage`. (incident 2026-09-30: a stale lineage row's Reject would have revoked the approval another tab had just made)
- When the stale surface is a **child panel whose visibility the host page decides**, reloading the panel's own list is not enough: the host's state is what still says the panel should show. The panel hands the refusal to the host (an `EventCallback`), and the host reloads its data and shows the message itself, beside the panel, or, where the reload hides that, in a notice with what was typed there. The reload may hide the panel, and a host that renders a loading state recreates it, so a message kept inside the panel would be lost either way. `GroupAdminRescuePanel.OnStale` → `GroupPage` is the shape. (incident 2026-10-13: after a second moderator's assignment, the group rescue panel kept offering `Assign as admin`, refused on every retry)

## The API error envelope

- **A dialog's own load is a catch site too.** `ReportDialog` loads its reasons when first opened; that read's refusal (an expired session on WASM) shows in the dialog through the same `ErrorAlert`, with a Close button, and the next open retries. Uncaught, it reached the hosting page's error boundary. (incident 2026-10-13: an expired session's refusal of `ReportDialog`'s reasons load reached the hosting page's error boundary)
