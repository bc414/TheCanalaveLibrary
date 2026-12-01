---
paths:
  - AppHost/**
  - ServiceDefaults/**
  - .github/**
---

# Hosting

Where production telemetry goes, and when CI's pre-launch posture hardens.

## Production telemetry destination = self-hosted Grafana LGTM container

- one `grafana/otel-lgtm` container on the droplet, deployed at Phase 7. Deciding criterion: the consumer is *Claude queried on demand* when Brian points it at an issue — not Brian reading dashboards — so what matters is agent-queryable HTTP APIs, which LGTM provides natively (Loki logs / Tempo traces / Prometheus metrics, each curl-able over SSH to the droplet with no exposed endpoints; official Grafana MCP server available if richer access is ever wanted). Full metrics support retained deliberately — the signal-buffer flush workers (WU-SignalBuffering) need buffer-depth/flush-latency/batch-size metrics to be trustworthy. Alternatives weighed: Seq (best-in-class log search but weak metrics — would need Prometheus bolted on anyway), SigNoz/ClickStack (SQL-queryable but heavier ops on a small droplet), SaaS free tiers (external account + egress for no ops savings that matter at this scale). (chosen 2026-07-06)

## CI hardening deliberately deferred to launch

- `push: master` CI trigger + branch protection + hard vuln-gate → triggered by *either* the site going live (master becomes `what's deployed,` so a broken master becomes an outage instead of a shrug) *or* a collaborator appearing (someone else to coordinate/gate against). Dependabot auto-merge for green patch/minor bumps → optional, post-launch only, once the suite's coverage of critical paths is trusted enough that a green check implies `safe` and manual review of every routine bump becomes tedious rather than valuable. Renovate / Snyk in place of Dependabot — considered and declined; Dependabot's grouping (Aspire train, EF Core) and weekly cadence already cover the two ecosystems in play. Revisit only if Dependabot's grouping/scheduling genuinely becomes a ceiling — may never be needed. Per-tier parallel CI jobs/matrix — considered and declined; a single job (build → all 3 tiers) is simpler and currently fast enough. Revisit if Integration's Testcontainers startup makes total CI wall-clock painful. (chosen 2026-07-05)
