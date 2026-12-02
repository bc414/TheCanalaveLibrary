---
paths:
  - TheCanalaveLibrary.Core/Security/**
  - TheCanalaveLibrary.Core/**/I*WriteService.cs
  - TheCanalaveLibrary.Server/Security/**
  - TheCanalaveLibrary.Server/**/Server*WriteService.cs
  - TheCanalaveLibrary.Server/**
---

# Security

What write throttling covers and leaves exempt, why, and how an exemption is classified.

## Bounds, caps, and throttle policy as one enumeration

- **Extend selectively and wire the remainder to existing kinds.** `security.md`'s `select by cost, not by write-vs-read` rule stands and is *not* being replaced by a blanket per-write budget — the gap is that the rule was never run against the full surface list, not that the rule is wrong. (chosen 2026-08-07)
- *`RepeatRequest` limits are report-tier, deliberately harsh (5 burst / 1 per 3 min or tighter).* These are the only surfaces in the set whose harm is not server load: one user repeatedly reaching a *named* other user's notification tray after being told no. A hard state guard (one re-request per decline) is acceptable in place of the bucket if the WU finds it cleaner — the ruling is that the vector closes, not the mechanism. (chosen 2026-08-07)
- *Edits stay exempt — but the exemption becomes conditional, and `security.md` must say so.* The doctrine currently states both `select by cost` and `edits/deletes are deliberately unthrottled,` which disagree while chapter bodies have no length cap: an edit re-runs sanitize + word-count on an unbounded body (~28 MB per §2.5) at exactly a create's cost. The exemption is sound **only once the text caps land**, so both must ship in the same WU; if the caps half is descoped, the edit exemption is void and an `Edit` kind is required. (chosen 2026-08-07)
- *View-ping sub-ruling: ratified as anonymous and unthrottled.* Views are never sort keys, so inflation cannot distort discovery; and pings land in `ViewCountBuffer` keyed by story id, so a bot loop grows a dictionary bounded by story count, not by ping count. The accepted consequence — displayed view counts are inflatable and authors read them — is recorded rather than defended. No IP-partitioned limiter; the proxy-aware client-IP policy it would need does not exist yet. (chosen 2026-08-07)

## Unthrottled write surfaces — the enumeration

- Each row was classified by reading the method, not by its name (four by-name classifications turned out wrong). `Bounded` names the bound that actually holds. The list is checked against every public method of every server write service, not against memory: the build's version missed four (the respondent answers and `UnfollowAsync`) and filed `VouchAsync` under a bound that does not hold; its review fixed all five. (incident 2026-10-13: the enumeration's first version classified four surfaces wrongly by name, missed four write methods and filed `VouchAsync` under a bound that does not hold)
