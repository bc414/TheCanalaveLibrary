# To do, owner: what only Brian or an outside party can decide or do

Brian, pending: decisions, checks and tasks only Brian or an outside party can take on.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

In The Canalave Library, entries are due at one of two moments:
- `beta`: before anyone besides Brian uses the site.
- `launch`: before the site goes live.

Nothing here is for Brian's hands-on pass of the site: that pass is free use, with no list.

when values: beta, launch

next id: TO-0018

## Entries

### TO-0001 · task · beta · Open the production hosting and run the first deploy
- why: a DigitalOcean droplet, a managed PostgreSQL database and a Cloudflare R2 bucket, each with a billing alert, are accounts and money only Brian can take on, and nobody else can use the site until it is deployed (was roadmap row 4, tracker F2, tracker F7)
- added: 2026-12-01

### TO-0002 · task · beta · Turn on production backups for the database and the image bucket, and restore them once
- why: the backup policy, the copy of the bucket and a restore drill that also rebuilds the droplet live in Brian's provider accounts, and a backup nobody has restored is not one; the restore keeps `ImageStorage:OrphanSweep:Enabled` off until the restored rows and the bucket are reconciled (was tracker F2)
- code: TheCanalaveLibrary.Server/Images/ImageOrphanSweepWorker.cs
- added: 2026-12-01

### TO-0003 · task · launch · Set up an outside uptime pinger and an alert channel that reaches Brian
- why: the pinger is an outside service and only Brian can say where an alert reaches him; it watches the health check of TA-0006, and the same channel carries the provider's alerts on the droplet's CPU, memory and disk and on the database's storage (was tracker F2, tracker F7)
- added: 2026-12-01

### TO-0004 · decide · beta · Choose the email provider and the sending domain, and publish its SPF, DKIM and DMARC records
- meanwhile: the server's email provider stays unset (`NoOp`), so no account confirmation, password reset or notification mail reaches a real inbox
- why: the provider is a vendor and the domain's DNS is Brian's, and without verified records the confirmation mail every new member needs lands in spam (was roadmap row 8, tracker F4)
- code: TheCanalaveLibrary.Server/Email, TheCanalaveLibrary.Server/Program.cs
- added: 2026-12-01

### TO-0005 · task · launch · Turn on branch protection for master
- why: `.claude/rules/layers/hosting.md` defers it to the site going live or a collaborator joining, and Claude may not change GitHub settings
- added: 2026-12-01

### TO-0006 · decide · launch · ImageSharp licensing: a Six Labors licence key, another decoder library, or standing accepted risk
- meanwhile: SixLabors.ImageSharp stays at 3.1.12 as accepted risk, since none of its five 2026-10 advisories is reachable through the upload pipeline, and the vulnerability scan cannot become a hard gate while it lists ImageSharp
- why: every patched line needs a Six Labors build-time licence key and only 4.1.2 or later clears the scan; a licence and the launch risk posture are Brian's (was roadmap row 21, tracker E9)
- code: TheCanalaveLibrary.Server/Images/ImageUploadProcessor.cs, TheCanalaveLibrary.Server/TheCanalaveLibrary.Server.csproj, TheCanalaveLibrary.Tests.Unit/ImageUploadProcessorAdvisoryTests.cs, .claude/skills/canalave-conventions/security.md
- added: 2026-12-01

### TO-0007 · task · beta · Register the site's domain and put the site behind Cloudflare
- why: the domain at Cloudflare Registrar, TLS mode Full (Strict), an origin firewall admitting only Cloudflare's ranges, the image bucket's public domain and the Turnstile keys are settings in Brian's accounts (was tracker E3, tracker F2)
- added: 2026-12-01

### TO-0008 · decide · beta · Settle the site's legal terms: terms of service, privacy policy, DMCA process and agent, moderation obligations, and the mature-content gate's consent wording
- meanwhile: the site serves no terms of service, privacy policy or DMCA page, and the mature-content interstitial keeps its interim willingness-to-view wording with no age assertion
- why: legal terms for a fanfiction site holding other people's writing and personal data are Brian's or counsel's, and the privacy policy must mention the site's cookies, since `.claude/rules/features/content-gate.md` rules out a consent banner; the gate's final wording, and whether it asks for an age, is legally load-bearing; so are whether signup asks for a minimum age, and the disclaimer that the site is an unofficial, non-commercial fan project (was roadmap row 10, tracker E6, tracker F3)
- added: 2026-12-01

### TO-0009 · decide · beta · Beta logistics: who is invited, how many, how they are invited, and where their feedback goes
- meanwhile: no one besides Brian is invited to use the site
- why: the beta audience comes from Brian's existing community, whose relationships are his (was roadmap row 6, tracker F5)
- added: 2026-12-01

### TO-0010 · task · launch · Supply the site's final default social-card image
- why: the card every shared link shows when its page has no image of its own is an AI-generated placeholder captioned, at Brian's request, to be replaced before launch, so the final art is his to make or commission (was tracker E4)
- code: TheCanalaveLibrary.Server/wwwroot/img/og-default.png, TheCanalaveLibrary.Core/Seo/SeoDefaults.cs
- added: 2026-12-01

### TO-0011 · decide · launch · New values for the tag-type colours and the status tints that fail the contrast policy
- meanwhile: the character and genre tag chips keep white text on their locked type colours, and the success tint, the site's alerts for a refusal, a success and a warning, the error box of the account pages, the box that stands for a page or a part of one that failed, danger text on the danger tint over the page, the badges of a story's status and rating, and a toast for a success or a warning, in its own colour on the raised surface, keep the locked recipe, each below the 4.5:1 contrast `.claude/rules/layers/style.md` requires for all text
- why: the failing values are tokens locked at the design gate with Brian, the error box measuring 3.31:1 on /Account/Login on 2026-12-23, and the alerts, each writing in its own colour on a tenth of it, 3.31:1 for a refusal, 2.86:1 for a success and 2.41:1 for a warning on the page and 3.58:1, 3.02:1 and 2.59:1 in a container on 2026-12-24, and by the colours' values on 2026-12-31 3.90:1, 3.31:1 and 2.83:1 on the raised surface, a toast 3.73:1 for a success and 3.12:1 for a warning on 2026-12-29, and the badges, each in its own colour on 15% of it, by the colours' values on 2026-12-30 1.61:1 on the page for `In Progress`, which can hardly be read, 2.33:1 for a warning, 2.73:1 for a success and 3.08:1 for a danger, and any fix changes either a locked colour or the ratified white-on-colour chip recipe, so the new values, or another treatment such as darker ink or an outlined chip, are his to pick against the design gallery; once picked, the build applies them and re-measures contrast (was tracker H11, tracker F6b, workplan Planned: WU-A11y-Keyboard)
- code: TheCanalaveLibrary.Server/Styles/app.css, TheCanalaveLibrary.Server/Identity/Shared/StatusMessage.razor, TheCanalaveLibrary.SharedUI/Errors/InlineAlert.razor, TheCanalaveLibrary.SharedUI/Errors/CanalaveErrorBoundary.razor, TheCanalaveLibrary.SharedUI/Indicators/StatusBadges.cs, TheCanalaveLibrary.SharedUI/Layout/AccountStatusBanner.razor, TheCanalaveLibrary.SharedUI/Toasts/ToastHost.razor
- added: 2026-12-01

### TO-0012 · check · launch · Run a screen reader over the site's forms, dialogs and typeahead
- why: only a person listening can confirm what is announced, once TA-0055 lands: the Privacy settings' private-message select reading its email-setting hint, the typeahead as a combobox with its options, the comment edit form's spoiler checkbox right after the editor, and a comment's edited date (was tracker F6b, workplan Planned: WU-A11y-Keyboard)
- code: TheCanalaveLibrary.SharedUI/Profiles/PrivacySettingsForm.razor, TheCanalaveLibrary.SharedUI/Controls/CanalaveTypeahead.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor
- added: 2026-12-01

### TO-0013 · decide · launch · Which outside sign-in providers the site offers
- meanwhile: no outside sign-in provider is configured, so the account settings offer no external login, and the sign-in and register pages say nothing of one
- why: `.claude/rules/features/identity.md` keeps external login because Brian intends to support it, but it works only once the site is registered as an OAuth client with a provider, an account with an outside party that only he can choose and hold; once one is configured, the build drives its sign-in and callback end to end (was tracker H9, MA-610)
- code: TheCanalaveLibrary.Server/Identity/Shared/ExternalLoginPicker.razor, TheCanalaveLibrary.Server/Identity/Pages/ExternalLogin.razor, TheCanalaveLibrary.Server/Program.cs
- added: 2026-12-01

### TO-0014 · decide · beta · Whether a series' data keeps carrying the ids of the stories its viewer cannot open
- meanwhile: the data behind a series' page carries every entry's id, another author's unpublished story and a taken-down one included, and the page shows none of these; no title goes out
- why: `.claude/rules/features/series.md` keeps `SeriesDetailDto.OrderedStoryIds` the raw set, picked on 2026-07-11 after the group's data, which since TA-0019 leaves such ids out; an unattended build follows a pick as written, so the series was left as it is
- code: TheCanalaveLibrary.Server/Series/ServerSeriesReadService.cs, TheCanalaveLibrary.Core/Series/SeriesDetailDto.cs
- added: 2026-12-24

### TO-0015 · decide · launch · Feature: comment threads that fold to their first comment, with a choice in the settings to have them folded from the start
- meanwhile: every reply shows under its comment, and /settings offers no choice about it, since TA-0388 (5ea55e99) took off one that was on for everybody and folded nothing
- why: the choice comes from the design talk of 2025-11-03 (entry 872 of `GeminiDiscussions/MyActivity September to November 2025_filtered.md` at commit c77bb52a), where Brian asked which settings of a member a fanfiction site should have and it was proposed, all threads folded by default to their top comment, with no reason given beyond that; the spec's `ReaderSettings` (§4) took it over and no section says how folding works; an old tracker (B15, 2026-07-31) left it for Brian to answer once he has used the site: whether a folded thread shows how many replies it has, whether one with something new or one's own stays open, and whether it starts folded, which hides replies from everybody who never opens the settings
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor, TheCanalaveLibrary.SharedUI/Profiles/ReaderSettingsForm.razor, TheCanalaveLibrary.Core/Profiles/ReaderSettingsDto.cs
- added: 2026-12-31

### TO-0016 · decide · launch · Feature: Also Recommended with a filter and defaults of its own, apart from Also Favorited
- meanwhile: the two lists on a story's page share one filter, which starts from one group of defaults in the settings, named for both since TA-0388 (5ea55e99) took off a group for Also Recommended that no page went by
- why: the design has it so: on 2025-10-26 Brian asked that each way of searching have defaults of its own for each member, as each is used for something else and can want other stories left out (entry 1500 of `GeminiDiscussions/MyActivity September to November 2025_filtered.md` at commit c77bb52a), and on 2025-10-27 for Also Recommended beside Also Favorited (entry 1383); the spec lists both as search modes (§4) and has each start from its own defaults (§5.28); on 2026-07-13 they were given one filter because their defaults were the same then, with the note to part it once they differ, and it was not parted when the settings let them differ; building it means a filter over each list, or one that says which list it is for, and the group in the settings again
- code: TheCanalaveLibrary.SharedUI/Discovery/RelatedStoriesSection.razor, TheCanalaveLibrary.SharedUI/Profiles/DiscoverySettingsForm.razor, TheCanalaveLibrary.Server/Discovery/ServerDiscoveryFilterSettingsService.cs, TheCanalaveLibrary.Core/Discovery/DiscoveryFilterModeDto.cs
- added: 2026-12-31

### TO-0017 · decide · launch · Feature: what a member is reading now, shown on their profile, with a choice in the privacy settings to hide it
- meanwhile: a profile shows how many stories its member is reading, under the choice for their statistics, and never which; the privacy settings offer no choice about it, since TA-0104 (6236ce1b) took off one that nothing went by
- why: the choice comes from the same proposal of 2025-11-03 as the one of TO-0015 (entry 872 of `GeminiDiscussions/MyActivity September to November 2025_filtered.md`), a switch for whether others see a member's stories in progress, and stands in the spec's `PrivacySettings` (§4); the list it would show or hide was never designed: where on the profile it stands, how many stories it holds, whether mature ones and those a member has hidden are left out, and whether it is shown from the start
- code: TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Profiles/PrivacySettingsForm.razor, TheCanalaveLibrary.Core/Profiles/PrivacySettingsDto.cs
- added: 2026-12-31
