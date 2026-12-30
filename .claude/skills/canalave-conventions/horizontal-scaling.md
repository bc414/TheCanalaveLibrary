# Horizontal Scaling — Going from One Web Node to N≥2

Everything that changes — or doesn't — when this app moves from a single web node to more than
one. This is a **deployment-topology concern, not a contract change**: nothing here alters an
interface, DTO, or component contract. Dormant until an actual N≥2 decision is made on measured
need — never a day-one dependency (same framing as `SKILL.md` axiom 7).

There are two genuinely separate concerns that are easy to conflate. This project only needs one
of them.

## 1. Connection/session affinity ("sticky sessions") — needed, load-balancer config

A Blazor Server circuit's entire component tree lives in **one server process's memory**. There is
no framework mechanism to migrate or reach a circuit from a different node — whichever node
accepts the initial SignalR handshake *is* that circuit for its lifetime. This is true regardless
of whether the app defines any SignalR Hubs of its own; it's inherent to how `InteractiveServer`
rendering works.

**Where this still applies under global `InteractiveAuto`** (`.claude/rules/cross-cutting/product.md`):
Auto mode still creates a real Server circuit during its WASM-bootstrap window for any visitor whose
browser doesn't already have the WASM bundle cached (every first-time visitor, forever, and anyone
whose cache was cleared). While that circuit is alive, it has the same single-node constraint as
full `InteractiveServer` rendering.

**Concretely, at N≥2 without affinity:** `ReconnectModal` exists to gracefully resume a dropped
circuit after a network blip. Without sticky sessions, a reconnect attempt has only a `1/N` chance of
landing back on the node that holds the circuit — it will usually fail and force the hard-reload
fallback the feature exists to avoid. Session affinity is what makes that feature actually work once
there's more than one node.

**Action, whenever N≥2 happens:** configure the load balancer for connection affinity (cookie-based
affinity or IP-hash — either is standard, this is routing config, not application code).

## 2. SignalR backplane — not needed

A backplane (Redis backplane, Azure SignalR Service, etc.) solves one specific problem: app code on
node A calls `IHubContext.Clients.X.SendAsync(...)`, but the target client is connected to node B —
the backplane routes that broadcast across nodes. It is only relevant when the app defines its own
SignalR **Hub** with cross-client push.

This app has **zero app-defined Hubs**: private messaging's SignalR push, the only Hub ever planned,
is ruled out permanently (`.claude/rules/features/messaging.md`); this site's messaging is for substantive, infrequent, async/long-form conversation, not ambient chat. With no Hub, there is nothing to
broadcast across nodes, and therefore nothing to backplane. If some future feature ever proposes an
app-defined Hub, revisit this.

## 3. The Valkey signal-buffer body-swap

Unrelated to SignalR — this is about the **in-process signal buffers** (`layer2-services.md`
§"Signal Buffering"), which are a different N≥2 concern entirely.

**Why a shared store is needed at N≥2:** each buffer is a per-process `ConcurrentDictionary`. At
N=1 that's strictly better than a network hop — no dependency, no latency. At N≥2, two nodes have
two independent buffers; if the same signal's writes land on different nodes across requests (no
affinity requirement here — these are fire-and-forget pings, not circuits), each node's periodic
flush only sees its own slice, so max-progress/sum-of-views merging silently under-counts instead
of coalescing correctly across the whole fleet.

**The swap, when it happens:** each buffer's store swaps from the in-process dictionary to a shared
RESP-compatible store (which one, and why, is in `.claude/rules/layers/services.md`):
`buffer.Record(...)` and the flusher's scoped-DI structure don't change; a hash/counter structure
replaces the dictionary, and the same `BackgroundService` worker drains via RESP reads instead of
`Drain()`. Body swap only — no interface, caller, UI, or schema change. The Aspire `cache` container
is a plain Redis image, since nothing consumes it at N=1 and the specific RESP-store choice only
matters once something does.

## 4. Data Protection keyring — no action needed

Keys are persisted to Postgres (`security.md` §"Data Protection Keyring") rather than to local disk.
Since Postgres is already the single shared source of truth across every node, this works
identically at N=1 or N≥2 with zero additional work.

## 5. Process-local reference-data caches (e.g. the tag-hierarchy map) — no shared store needed

`ServerTagHierarchyCache` (`layer2-services.md` §"Reference-Data Caching") is in-process too, but
unlike the signal buffers above, it **does not join the Valkey body-swap list at N≥2**.

**Why it doesn't need a shared store:** each node's copy is independently correct, not a partial
slice that needs merging. The signal buffers (§3) are unsound at N≥2 without a shared store because
two nodes' *writes* land in two disjoint dictionaries — max-progress/sum-of-views merging silently
under-counts unless the writes are unified. A reference-data cache has no writes of its own; each
node independently reads the same source-of-truth table and reaches the same answer. Write-
invalidation only guarantees same-node freshness (a write on node A doesn't invalidate node B's
copy), but the TTL is exactly what closes that gap: every node reloads from the shared database
within one TTL window regardless of which node handled the write, with zero cross-node coordination.

**Action, whenever N≥2 happens:** none. The design is self-healing by construction.

## 6. The outbound email buffer — no shared store needed, one caveat

`OutboundEmailBuffer` (`layer2-services.md` §"Outbound email pipeline") is in-process too, but it
does **not** join the Valkey body-swap list. Every item is enqueued by exactly the node whose request
created the row it names (a notification, a private message), and each node drains only what it
enqueued, so no item is ever split across nodes and nothing needs merging. A node that dies loses
its queued mail; the rows the mail announced are durable either way (the same bounded loss as a
hard crash at N=1).

**Caveat — private-message email at N≥2.** The private-message composer mails once per unread run
and stamps the run's watermark *after* the send (exactly-once at N=1). If two nodes each hold an item
of the same conversation (two messages whose requests landed on different nodes) and drain in the
same window, both can see the recipient's run unstamped and both can mail it: a duplicate email,
never a lost one. Closing it needs claim-before-send with an un-claim on failure; revisit when N≥2
is real.

## 7. The account forms already answered — no shared store needed

`SentAgainMiddleware` keeps in process memory the answer to each account form that changed an account or signed
it in or out, so that the same form, sent again before its first answer came, is answered alike, and
`CanalaveSignInManager.RefreshSignInAsync` each form that renewed its session, so that one sent again with a field
corrected renews it too where that change is stored. At N≥2 a second press that lands on another node is not
recognized, as after a restart at N=1: the change is stored, and that press is refused, or asked to sign in again.

## 8. The settings saved since a sign-in — self-healing, slower

`SavedClaims` remembers in process memory the settings of each member who has saved one that their sign-in
carries a copy of. At N≥2 a node that did not take the save goes on by the copy, as after a restart at N=1:
a session renews at its first request to the node that took it, or at the stamp check that comes every half hour,
and a circuit on another node follows only once its page is loaded anew. Where a node took an earlier save, its
circuits go by that one until a session renewed since asks something of it, which has it read the account again.

**Action, whenever N≥2 happens:** keep it in the store the signal buffers move to (§3), if that is too long.

## 9. The sessions that were logged out — needs the shared store

`EndedSessions` keeps in process memory which sessions have ended, for the pages the browser still has open on a
circuit. At N≥2 a page on another node than the one that took the log-out goes on as the member until its half-hourly
check asks the browser, and that node takes a copy of the cookie, as every node does after a restart. `SignInsMade` tells
only its own node's circuits of a sign-in, so an ended page on another node goes on refusing until it is loaded again.

**Action, whenever N≥2 happens:** move both to the store the signal buffers move to (§3).

## 10. The creates already answered — no shared store needed

`CreateOnceMiddleware` keeps the answer to each create of the last day in the database, so one sent again to another
node, or after a restart, is stored once. Which creates are still running each node knows for itself alone: at N≥2 one
sent again to another node before the first was answered is stored again.

**Action, whenever N≥2 happens:** have the affinity of §1 cover the requests to `/api` too.
