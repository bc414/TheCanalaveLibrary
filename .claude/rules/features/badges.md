---
paths:
  - TheCanalaveLibrary.Core/Badges/**
  - TheCanalaveLibrary.Server/Badges/**
  - TheCanalaveLibrary.Client/Badges/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.Server/Profiles/**
---

# Badges

Why the Architect badge has no producer.

## Feature Contributions

- Cut from the roadmap entirely, not deferred. The feature was admin attribution of accepted site-feature suggestions — a user posts a suggestion (as a blog post / comment in a `Site Development` group), an admin records a `FeatureContribution` crediting them, incrementing `UserStats.FeatureContributions` and earning the Architect badge (origin: GeminiDiscussions Sept–Nov 2025, lines 17036 / 17386 / 20861). (chosen 2026-07-18)
- **Why cut.** The prosocial-recognition space is already covered by shipped features (Beta Reader acknowledgments, Muse/Inspiration, Recommendations, Community Spotlight, Custom Lists); a formal on-site attribution loop has near-zero value at trusted-beta scale (suggestions arrive via Discord); and `FeatureContribution` was the single most complex delete-path in the schema (the three-way `SetNull` `diamond`: User→FC, User→BlogPost→FC, User→Comment→FC). The prosocial-badge intent that motivated it is preserved by **keeping the Architect badge** as a manual grant. (chosen 2026-07-18)
