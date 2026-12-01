---
paths:
  - TheCanalaveLibrary.Core/ContentGate/**
  - TheCanalaveLibrary.Server/ContentGate/**
  - TheCanalaveLibrary.Client/ContentGate/**
  - TheCanalaveLibrary.SharedUI/ContentGate/**
  - TheCanalaveLibrary.Server/Seo/**
  - TheCanalaveLibrary.Server/Data/**
  - TheCanalaveLibrary.Core/Lookups/**
  - TheCanalaveLibrary.Core/Identity/**
  - TheCanalaveLibrary.Server/Identity/**
  - TheCanalaveLibrary.Server/**/Program.cs
  - TheCanalaveLibrary.Client/**/Routes.razor
  - TheCanalaveLibrary.SharedUI/Profiles/**
  - TheCanalaveLibrary.Core/Profiles/**
  - TheCanalaveLibrary.Server/Profiles/**
  - TheCanalaveLibrary.SharedUI/Discovery/**
  - TheCanalaveLibrary.Server/Notifications/**
  - TheCanalaveLibrary.Core/Spotlight/**
  - TheCanalaveLibrary.Server/Spotlight/**
  - TheCanalaveLibrary.SharedUI/CustomLists/**
  - TheCanalaveLibrary.Server/CustomLists/**
  - TheCanalaveLibrary.SharedUI/Groups/**
  - TheCanalaveLibrary.Server/Groups/**
  - TheCanalaveLibrary.SharedUI/Series/**
  - TheCanalaveLibrary.Server/Series/**
  - TheCanalaveLibrary.SharedUI/Stories/**
  - TheCanalaveLibrary.Server/Stories/**
  - TheCanalaveLibrary.SharedUI/Chapters/**
  - TheCanalaveLibrary.Server/Chapters/**
  - TheCanalaveLibrary.SharedUI/BlogPosts/**
  - TheCanalaveLibrary.Server/BlogPosts/**
  - TheCanalaveLibrary.SharedUI/Pages/**
  - TheCanalaveLibrary.SharedUI/Seo/**
---

# Content gate

Whom viewer access gating serves, what it was settled to be, what it deliberately leaves out, and which targets a signed-in reveal may be recorded for.

## Mature-Content Design Philosophy

- **Filters are first-class, and serve three reader tiers — not a binary.** The whole product thesis is that the mature/non-mature *binary* of existing platforms underserves people. The filter system must serve all three tiers equally well: 1. **No-M readers** — want mature content gone entirely. 2. **M-native readers/writers** — here *for* it; want it first-class and discoverable. 3. **The quiet middle** — mixed, not full-embrace; quiet consumers who keep mature *off* as their comfortable default but occasionally read a specific M work. Existing platforms flatten this tier by forcing a self-declaration; this project deliberately designs for it. (chosen 2026-07-19)
- A design that optimizes tier-1 comfort or tier-2 access *at the other's expense* is the flattening this project exists to avoid. **Prefer granular, consent-based, per-work mechanisms over global binary switches** — e.g. a middle-tier reader must be able to view one M work without being forced to reclassify their whole account to tier-2. (chosen 2026-07-19)
- **The middle tier's mechanism is cross-tier author discovery.** Readers are often first drawn in by one kind of content but retained by an author's *broader* body of work spanning rating tiers — the bridge is an author being discoverable across ratings, not any single work in isolation. Design implication: **preserve the discovery bridge while gating the M content itself, not the discovery.** The gate sits on the M content a viewer reaches, not on their ability to find an author. The two are not in tension. (chosen 2026-07-19)

## Settled

- Three planes; no `strict no-M` second setting; interstitial = title/author/rating only; `View this story`/`View this group` copy (never `work`); durable per-item reveals (DB `user_content_reveals` for accounts / 180-day ~50-cap Lax cookie for anon; discard on login); reveal management section in `/settings`; `RefreshSignInAsync` for responsive `ShowMatureContent`; group reveal covers all group-owned content, member stories gate individually; tree-search root honors reveals (results stay ceiling-filtered); count-line disclosure on all person/collection-scoped listings, two-step (gated mini-cards → story-page interstitial); notifications never rating-filtered; spotlight dedicated M/non-M slot pools with redemption-time slot-class validation; profile privacy honest states (`This profile is private` / `Sign in to view this profile`; private lists stay 404-conflated); sign-in-required page = one component + route→copy map, register flows to a welcome page (no returnUrl); index-all / adult labels / robots AI-trainer blocking / sitemap includes M; verified-bot serving config-gated off until Phase 7 trust boundary; no cookie-consent banner (privacy-policy mention only — row 10 artifact). (chosen 2026-07-19)
- The question (`should M pages carry `noindex, follow`?`) dissolved into a larger settled model: **no rating-based `noindex` anywhere** — the entire content class (AO3, Fimfiction, FFN in practice) indexes mature content and gates *access*; de-indexing would sever discovery for the audiences the site exists to serve. (chosen 2026-07-19)
- **M = explicit.** `Rating { E, T, M }`; M includes explicit sexual content; E/T functionally identical. (chosen 2026-07-19)
- **Zero-trace is a browsing rule, not an existence rule.** Internal listings/feeds/search keep zero-trace for mature-off viewers; a *deliberate direct navigation* to an M URL gets a gated interstitial (existence acknowledged, content withheld); external indexing is SafeSearch-scoped via adult labels (`<meta name=`rating` content=`adult`>` + RTA). (chosen 2026-07-19)

## The real model: three planes, not one boolean — and why your version is harder than theirs

- `ShowMatureContent` = the **Discovery-plane setting only**. The reveal set = the **Direct-navigation-plane consent record**. The Personal plane consults neither. (chosen 2026-07-19)

## The bare-401 pages: what they are and how the fix should look

- (a) Silent redirect to `/Account/Login?returnUrl=…` — classic, but you correctly flag it as disorienting (user asked for a page, got a login form with no explanation). (chosen 2026-07-19)
- (b) **Explanatory in-place page** — `This is your bookshelf — the stories you're reading, following, and have favorited. Sign in to see yours.` with two actions: **Sign in** (with returnUrl, so they land back here) and **Create account** (no returnUrl — flows to email confirmation and then a welcome page, per your instinct). This is your proposal, and it's the right one: it converts a dead end into an advertisement for the feature. (chosen 2026-07-19)

## Interstitial content — ratified decisions

- No cover, no description — covers and author-written descriptions of explicit stories can themselves be explicit, and the viewer on this page *has not consented yet*. Discovery surfaces never show M items to non-consenting viewers at all, so the interstitial is the only place this metadata could leak — and now it doesn't. (chosen 2026-07-19)
- **SEO consequence, accepted:** the Pattern-A indexable artifact is thinner (title/author/rating + adult labels; no description snippet). Search still finds M stories by title/author — the discovery bridge that matters. Pattern B (verified bots served full content) restores deep indexing when the trust boundary lands. Discord/OG unfurls of M links likewise show title/author only. (chosen 2026-07-19)

## Settled later

- Rulings 2026-07-23: hidden statuses = Draft/PendingApproval/Rejected; sitemap = stories + Public profiles + groups + published blog posts (chapters/series/lists/tag pages out); series names stay ungated public metadata; interface default members replaced with explicit implementations. (chosen 2026-07-23)

## Viewer Consent State

- **Every parse is the caller's own instance** (`AnonPrefs.Read` returns a fresh object for an absent or malformed cookie too): the consent endpoints mutate what they read before re-appending it, so a shared default would carry one visitor's consent to every later cookieless visitor in the process. That bug shipped (regression net: Unit `AnonPrefsTests`); never reintroduce a static `empty` instance of a mutable prefs type. (incident 2026-10-13: a shared default prefs instance carried one visitor's consent to every later cookieless visitor)

## Write Throttling (service layer — the transport-agnostic boundary)

- **The reveal's target check is the viewer's confidentiality predicate, never ground truth**. It is the read context with only the rating/audience filter lifted (consent is what a reveal records), plus `BlogPostVisibilityGuard.IsVisible(…, isRevealed: true)` for a profile post: the same lookup `GetMyRevealsAsync` titles its rows with (`ServerContentRevealService.ResolveVisibleTitlesAsync`), so a row is minted exactly when `/settings` can title it. A target the viewer may not see — another author's draft, pending or rejected story, anything taken down, an unpublished or Private-author profile post — is a no-op exactly like a missing one, after spending its token. Checked against the unfiltered write context, the `/settings` list was an existence oracle: a hidden id left a `(deleted …)` row and a missing id left none. Every no-op still ends in the normal redirect: the endpoint contract (`every consent action ends in a redirect`) and `AnonPrefs`' `malformed input → defaults, never throw` doctrine. (incident 2026-10-13: a hidden reveal target left a `(deleted …)` row in `/settings` while a missing one left none, so the list answered whether a hidden story existed)
