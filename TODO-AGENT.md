# To do, agent: what Claude builds next

Claude, pending: work Claude can do entirely on its own.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

next id: TA-0121

## Entries

### TA-0001 · ruling · A group's member list is shown to anyone who can reach the group's page
- do: `GetMembersAsync` returns an existing group's roster to every viewer who can reach the group's page, an M-audience group's interstitial included, with no mature-content or reveal check; a group that does not exist still returns nothing
- why: the 2026-07-26 parent-visibility sweep gated the roster behind `GroupVisibilityGuard`, which Brian's ruling overturns
- code: TheCanalaveLibrary.Server/Groups/ServerGroupReadService.cs, TheCanalaveLibrary.Server/Groups/GroupVisibilityGuard.cs
- source: .claude/rules/features/groups.md
- added: 2026-11-30

### TA-0002 · ruling · An author sees their own story's page and chapters whatever their mature setting
- do: the story page and chapter reads show an author their own story with no mature-content interstitial, as the edit path and the author's own story list already do; takedown and every other filter still apply
- why: B5's fix, `Owner-elevated read/edit`, was built for edit and the own-list read only, so a mature-off author meets the interstitial on their own M story
- code: TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterReadService.cs
- source: .claude/rules/features/stories.md
- added: 2026-12-01

### TA-0003 · feature · The app builds into one deploy bundle that runs the production server
- do: the app publishes as one deploy bundle (Aspire's docker-compose output) that runs the server on the droplet on a patched .NET 10 servicing runtime against the managed database, the image bucket and the email provider; the bundle names every setting production needs, never points two databases at one image bucket, and a production start missing a required setting fails naming it
- why: no production deploy path exists; publishing from the AppHost keeps one description of the topology, and the host's runtime is the one fix the package scan cannot see (was tracker E3, tracker F2)
- code: AppHost/AppHost.cs, TheCanalaveLibrary.Server/Program.cs, .claude/skills/canalave-conventions/security.md
- added: 2026-12-01

### TA-0004 · feature · Production migrations run as a gated deploy step
- do: in production, schema migrations run only as a deploy step of their own, after a fresh database backup and after the same migrations applied cleanly to a copy of that backup
- why: a failed migration on the only environment would hit members' data, and proving it on a copy of the backup is the cheap check chosen in place of a staging environment (was tracker F2, tracker F7)
- code: TheCanalaveLibrary.Server/Migrations, TheCanalaveLibrary.Server/Data/DataSeeder.cs
- added: 2026-12-01

### TA-0005 · ruling · Erasing an image also purges it from the CDN
- do: once a CDN caches images, every terminal deletion that erases one (the illegal-content hard delete, the author's story delete, the account deletion's avatar) also purges it from the CDN, so the image stops being served when its row is gone
- why: uploads are served `max-age=31536000, immutable`, so an edge copy would outlive the deleted blob for a year
- code: TheCanalaveLibrary.Server/Images, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Identity/UserDeletionService.cs
- source: .claude/rules/features/image-storage.md
- added: 2026-12-01

### TA-0006 · feature · Production answers a health check an outside pinger can reach
- do: production answers an unauthenticated health check that reports only whether the server is up and reveals nothing else about it
- why: the health endpoints are mapped in Development only, so an uptime pinger has nothing to watch (was tracker F7)
- code: ServiceDefaults/Extensions.cs, TheCanalaveLibrary.Server/Program.cs
- added: 2026-12-01

### TA-0007 · feature · A skill holds the production operations
- do: a skill holds the procedures a session follows on production: restart, redeploy, roll back, rebuild the droplet with its telemetry container's dashboards and configuration, and restore from backup with `ImageStorage:OrphanSweep:Enabled` off until the restored rows and the bucket are reconciled
- why: no procedure for operating production exists, a procedure's home is a skill, and a restore with the sweep on would delete every blob written after the backup (was tracker F7)
- code: AppHost/AppHost.cs, TheCanalaveLibrary.Server/Images/ImageOrphanSweepWorker.cs
- added: 2026-12-01

### TA-0008 · ruling · Production telemetry goes to a Grafana LGTM container on the droplet
- do: production sends its logs, traces and metrics to one `grafana/otel-lgtm` container on the droplet, queried over SSH with no endpoint exposed
- why: the OTLP exporter waits on `OTEL_EXPORTER_OTLP_ENDPOINT`, which nothing sets outside development (was tracker F2)
- code: ServiceDefaults/Extensions.cs, AppHost/AppHost.cs
- source: .claude/rules/layers/hosting.md
- added: 2026-12-01

### TA-0009 · ruling · A deleted account's auth and IP log lines do not outlive a fixed window
- do: production telemetry keeps no auth or IP log line of a deleted account beyond a fixed retention window, and the account-deletion page names that window where it now says the server logs are not erased
- why: account deletion erases the account's own fields, but its log lines would stay in the telemetry store for as long as it keeps anything, and the deletion page is where the ruling is visible to the member (was tracker E11, tracker F3)
- code: ServiceDefaults/Extensions.cs, TheCanalaveLibrary.Server/Identity/UserDeletionService.cs, TheCanalaveLibrary.Server/Identity/Pages/Manage/DeletePersonalData.razor, TheCanalaveLibrary.Tests.Integration/StaticSsrPageRenderTests.cs
- source: .claude/rules/features/account-deletion.md
- added: 2026-12-01

### TA-0010 · feature · Covers and avatars are served at the size their slot needs
- do: story covers and avatars are stored at the sizes their display slots use beside the 2048px original, every listing serves the nearest size through `srcset`/`sizes`, and each size is deleted with its original and never looks orphaned to the sweep
- why: every listing grid downloads the 2048px original into a 24–144px slot; sizes made at upload need no paid CDN feature and work on local storage and R2 alike (was tracker B14)
- code: TheCanalaveLibrary.Server/Images, TheCanalaveLibrary.SharedUI/Stories, TheCanalaveLibrary.SharedUI/Profiles
- added: 2026-12-01

### TA-0011 · ruling · CI guards master once the site is live
- do: once the site is live or a collaborator joins, CI runs on every push to master and fails on any known-vulnerable package
- why: a broken master becomes an outage once master is what is deployed; the hard gate also waits on the ImageSharp decision, TO-0006 (was tracker E3)
- code: .github/workflows/ci.yml
- source: .claude/rules/layers/hosting.md
- added: 2026-12-01

### TA-0012 · feature · The server's deployment-time hardening behind Cloudflare
- do: in production the server takes a client's IP only from `CF-Connecting-IP` on requests from Cloudflare's ranges, sends HSTS with a one-year max-age and includeSubDomains, puts a Turnstile check on registration, and a browse of the real domain with CSP enforced shows no violation
- why: behind Cloudflare every request otherwise carries a Cloudflare IP, so per-IP limits and IP logs mean nothing, and registration has no bot damping (was tracker E3)
- code: TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.Server/Security, TheCanalaveLibrary.Server/Identity/Pages, .claude/skills/canalave-conventions/security.md
- added: 2026-12-01

### TA-0013 · ruling · User uploads are served from their own origin
- do: user-uploaded images are served from their own public host (the image bucket behind a Cloudflare custom domain) rather than the app's origin, every absolute image URL and `og:image` points there, and CSP `img-src` names that host in place of `'self'`
- why: user bytes then leave the cookie-bearing origin, and `ImageStorage:PublicBaseUrl` already exists as the seam for the switch (was tracker E3)
- code: TheCanalaveLibrary.Server/Images/ImageEndpoints.cs, TheCanalaveLibrary.Server/Security/CspPolicy.cs, TheCanalaveLibrary.Server/Program.cs, .claude/skills/canalave-conventions/security.md
- source: .claude/rules/features/seo.md
- added: 2026-12-01

### TA-0014 · ruling · Verified crawlers are served full content in production
- do: once the origin admits only Cloudflare and the server trusts only Cloudflare's forwarded headers, production serves verified crawlers full content (`Seo:TrustVerifiedBots` on), checked against Cloudflare's real verified-bot header
- why: until then a direct-to-origin request could forge the header, so the elevation stays off (was tracker B9)
- code: TheCanalaveLibrary.Server/Seo/VerifiedBotMiddleware.cs, TheCanalaveLibrary.Server/Program.cs
- source: .claude/rules/features/content-gate.md
- added: 2026-12-01

### TA-0015 · ruling · A poll's anonymity mode cannot change once it has a vote
- do: once a poll has a vote, the database refuses any change to its anonymity mode, so an owner's edit racing the first vote cannot put a name on a vote cast anonymously
- why: only `UpdatePollAsync`'s vote check freezes the mode, so an edit crossing the first vote lands, though the public voter list depends on it as the tallies depend on the vote mode the database already freezes (was roadmap row 24, tracker F21)
- code: TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs, TheCanalaveLibrary.Server/Data/Configurations/BlogPostConfigurations.cs
- source: .claude/rules/layers/services.md
- added: 2026-12-01

### TA-0016 · ruling · Deleting an account also deletes the covers of the stories it authored
- do: an account deletion removes the cover of every story the account authored: the surviving anonymized stories lose their cover in the deletion's transaction, the cover images are deleted after it commits, and the deletion page says covers go
- why: the deletion deletes only the avatar, while worksheet D14's answer also collects the cover of every story the user authored; stories surviving anonymized do not need their covers (was roadmap row 25, tracker F22)
- code: TheCanalaveLibrary.Server/Identity/UserDeletionService.cs, TheCanalaveLibrary.Server/Identity/Pages/Manage/DeletePersonalData.razor, TheCanalaveLibrary.Tests.Integration/StaticSsrPageRenderTests.cs, .claude/skills/canalave-conventions/cross-cutting.md
- source: dbebcde
- added: 2026-12-01

### TA-0017 · feature · Adding a story to a group is throttled
- do: adding a story to a group spends a write-throttle bucket, so neither a run of adds nor a remove and re-add of one story can flood the story's author and the group's members with notifications
- why: each add notifies the story's author, who never opted in, and nothing bounds an admin's remove and re-add loop; the unthrottled-write enumeration flags it as unruled (was roadmap row 26, tracker F23, worksheet D20)
- code: TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Security/ServerWriteRateLimitService.cs, .claude/skills/canalave-conventions/security.md
- added: 2026-12-01

### TA-0018 · ruling · An author can reach the delete of their own taken-down story
- do: an author reaches the delete-only editor of their own taken-down story from the site, without knowing its address
- why: the delete-only editor exists, but the Authored tab, the story page and the takedown notification all lead elsewhere, so the author's delete is unreachable once the story is taken down (was roadmap row 27, tracker F24)
- code: TheCanalaveLibrary.SharedUI/Stories, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- source: .claude/rules/features/stories.md
- added: 2026-12-01

### TA-0019 · ruling · A group's data names no story its viewer cannot open
- do: the group data a viewer receives names no story that viewer cannot open: another author's Draft, PendingApproval or Rejected story, or a taken-down one, is absent from its story list and its folders; a story hidden only by the viewer's mature-content setting stays, for the count-line disclosure
- why: the group endpoint sends every filed story's id unfiltered, so an author's own draft filed into a group reaches every viewer's data though the page shows it to no one (was roadmap row 31, tracker F28)
- code: TheCanalaveLibrary.Server/Groups/ServerGroupReadService.cs, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Tests.Integration/GroupServiceTests.cs
- source: .claude/rules/features/content-gate.md
- added: 2026-12-01

### TA-0020 · ruling · The credit and lineage pages show no title of another author's story the viewer cannot open
- do: a pending credit or lineage request shows the credited user or the lineage target no title of a story they cannot open, an unpublished or taken-down one included; and the requester's outgoing lineage list shows a target story that has since been unpublished, rejected or taken down without its title, the row staying so the request can still be withdrawn, while the requester's own source story keeps its title
- why: the request lists read both sides of every link with the status and takedown filters lifted, so a hidden story's title reaches the other author, though tracker D21's fix took it out of the notifications (was roadmap row 32, tracker F29, tracker D22)
- code: TheCanalaveLibrary.Server/Collaboration/ServerStoryAcknowledgmentReadService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryLineageReadService.cs, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor
- source: .claude/rules/features/content-gate.md
- added: 2026-12-01

### TA-0021 · ruling · Long-form text has a length cap, so an unthrottled edit stays bounded
- do: a chapter's text, a comment, a private message and every other free-text body an edit can rewrite has a length cap, checked on create and on every edit and refused past it with a validation error naming the limit, so the edits `security.md` leaves unthrottled cost no more than a bounded create
- why: no text body has a cap, so an edit re-sanitizes and re-counts an unbounded body at a create's cost, and the rule makes the edit exemption void until the caps land (was worksheet D20)
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Comments, TheCanalaveLibrary.Server/Messaging, TheCanalaveLibrary.Server/BlogPosts, .claude/skills/canalave-conventions/security.md
- source: .claude/rules/layers/security.md
- added: 2026-12-01

### TA-0022 · feature · Every size a caller supplies has a ceiling
- do: no request can ask for unbounded work: a listing's page size, a random draw's batch size, a tree search's result cap, an id list and a saved tag selection's entries each have a ceiling no page of the site needs to pass, and a request body past the largest payload its endpoint takes is refused; a read clamps an oversized size to its ceiling, while a write over a cap is refused with a validation error naming the limit
- why: page size, batch size, result cap and id lists are taken as sent, so one anonymous request can make the server load the whole catalogue; clamping keeps a read answering, and a refusal tells a writer what to cut (was worksheet D20, tracker D17)
- code: TheCanalaveLibrary.Core/Discovery/StoryFilterDto.cs, TheCanalaveLibrary.Core/Discovery/TreeSearchRequest.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Server/Stories/StoryEndpoints.cs, TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionWriteService.cs, TheCanalaveLibrary.Server/Program.cs
- added: 2026-12-01

### TA-0023 · bug · A reading-progress ping outside 0 to 1 is stored as sent
- do: a reading-progress ping is clamped to between 0 and 1 before it is buffered, and a ping that is not a finite number is dropped, so no ping can leave a chapter's progress above complete, below zero or not a number; with pings bounded, the database also refuses a stored progress outside 0 to 1
- why: the ping endpoint and its buffer take any float and the flush keeps the greatest value, and since both .NET's `Math.Max` and Postgres's `GREATEST` let NaN win, one bad ping fixes that row's progress for good; the database bound waits on the clamp, since the flush writes a whole batch in one statement and one bad value would fail every row (was worksheet D20, tracker D14)
- code: TheCanalaveLibrary.Server/Chapters/ServerReadingProgressWriteService.cs, TheCanalaveLibrary.Server/Chapters/ReadingProgressBuffer.cs, TheCanalaveLibrary.Server/Chapters/ReadingProgressFlusher.cs, TheCanalaveLibrary.Server/Data/Configurations/ChapterConfigurations.cs, .claude/skills/canalave-conventions/layer1-data-model.md
- added: 2026-12-01

### TA-0024 · feature · A saved tag selection or custom list reached by id shows only what its owner's profile tab would
- do: every path to a saved tag selection or a custom list by id (its page, its permalink, its stories, its copy or clone) gives the owner their own, and anyone else only a public one whose owner's profile that viewer may see; every refusal of a selection, of a missing one, a private one or a hidden profile's, reads the same, the copy message included, and a hidden profile's list is refused exactly as a missing one is (a private list's refusal is TA-0030)
- why: the selection permalink checks the owner's profile visibility while the by-id detail, the list reads and copy or clone do not, and the selection copy answers `no longer exists` and `not public` apart, so a hidden profile's collections and a private selection's existence leak; following the profile tab and the permalink keeps one rule (was worksheet D25, worksheet D26, tracker F11 item 1, tracker F11 item 4)
- code: TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionReadService.cs, TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionWriteService.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListReadService.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListWriteService.cs
- added: 2026-12-01

### TA-0025 · feature · A read of the viewer's own data answers an anonymous caller with its empty state
- do: every read of the signed-in viewer's own data answers a caller with no signed-in viewer with its empty state (an empty list, nothing, or the defaults), never an exception; the settings, the new-message email preference, the discovery filter matrix and the two fanon adoption reads answer like the custom-list, saved-selection, spotlight and reveal reads already do
- why: the same anonymous call answers three ways today, an empty state, the 401 type, or for the fanon reads the signed-in-but-forbidden 403 type; the empty state is what most of them and their callers already use, and it never takes down an anonymous render (was worksheet D27, tracker H41 item 3)
- code: TheCanalaveLibrary.Server/Tags/ServerFanonReadService.cs, TheCanalaveLibrary.Server/Discovery/ServerDiscoveryFilterSettingsService.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs, TheCanalaveLibrary.Server/Messaging/ServerMessagingReadService.cs, .claude/skills/canalave-conventions/identity-and-authorization.md
- added: 2026-12-01

### TA-0026 · feature · Group names are unique regardless of case
- do: a group create or rename whose name differs from an existing group's only by letter case is refused with the name-taken message, and the database holds that uniqueness so two racing creates cannot both pass
- why: group names share one site-wide namespace and are compared byte for byte, so two groups can differ only by case, an opening for impersonation; names scoped to one user collide only with their owner's own and stay as they are (was worksheet D29)
- code: TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Data/Configurations/GroupConfigurations.cs, TheCanalaveLibrary.Tests.Integration/GroupCreateIntegrityTests.cs, TheCanalaveLibrary.Tests.Integration/GroupFolderIntegrityTests.cs, .claude/skills/canalave-conventions/layer2-services.md
- added: 2026-12-01

### TA-0028 · ruling · The database refuses a group folder holding another group's story
- do: the database refuses any row that files a story of one group into a folder of another, so the same-group invariant holds against every writer, not only the one write path that checks it
- why: the folder-story join carries no group, so only the assign path's check keeps a group's page from listing another group's story in its folder, and a reader relies on it; the rule puts such an invariant in the database (was worksheet D33)
- code: TheCanalaveLibrary.Server/Data/Configurations/GroupConfigurations.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, .claude/skills/canalave-conventions/layer2-services.md
- source: .claude/rules/layers/services.md
- added: 2026-12-01

### TA-0029 · polish · The antiforgery exemptions give their real reason
- do: every comment that justifies disabling antiforgery on a cookie-authenticated endpoint as `a stateless API call` names the auth cookie's `SameSite=Lax` as what stands in for the token
- why: these calls ride the auth cookie and are not stateless, and a reader taking that reason at face value could disable antiforgery where the cookie would not protect (was worksheet D38)
- code: TheCanalaveLibrary.Server/Stories/StoryEndpoints.cs, TheCanalaveLibrary.Server/Import/ContentImportEndpoints.cs, TheCanalaveLibrary.Server/Profiles/UserSettingsEndpoints.cs
- added: 2026-12-01

### TA-0030 · ruling · A private custom list answers anyone but its owner as a missing one, its clone included
- do: every by-id path to a custom list, its clone included, answers anyone but its owner for a private list exactly as for a list that does not exist, so a clone refusal no longer tells `not public` apart from `no longer exists`
- why: the rule keeps a private list's existence unobservable, and the list reads already answer a private list as a missing one, but cloning answers a private list `That list is not public.` and a missing one `The list you're cloning no longer exists.` (was worksheet D26, tracker F11 item 2)
- code: TheCanalaveLibrary.Server/CustomLists/ServerCustomListWriteService.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListReadService.cs
- source: .claude/rules/features/content-gate.md
- added: 2026-12-01

### TA-0031 · polish · Animated sprites hold still for a visitor whose system asks for reduced motion
- do: every animated sprite renders its static form for a visitor whose browser reports `prefers-reduced-motion: reduce`, signed in or not and with no script, while other visitors keep their animated-sprites setting
- why: the reduced-motion CSS stills transitions and animations but not an animated image, and the only switch is the signed-in `PrefersAnimatedSprites`, on by default, so an anonymous visitor who asked their system for less motion still gets moving sprites (was tracker A9)
- code: TheCanalaveLibrary.SharedUI/Tags/TagChip.razor, TheCanalaveLibrary.SharedUI/Tags/TagSelector.razor, TheCanalaveLibrary.SharedUI/Stories/CharacterEntry.razor, TheCanalaveLibrary.Server/Styles/app.css
- added: 2026-12-01

### TA-0032 · feature · An Admin can make an account a moderator on the live site
- do: production can make one configured account an Admin without the development seeder, and an Admin can grant and revoke the Moderator role on any account from the site
- why: roles are granted only by the development seeder and production's admin seeding is commented out, so the live site would have no one able to moderate, and appointing a moderator would mean rebuilding the database (was tracker B19)
- code: TheCanalaveLibrary.Server/Data/DataSeeder.cs, TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor
- added: 2026-12-01

### TA-0033 · ruling · Every notification points at the most specific entity of its event
- do: every notification type a producer mints names, as its related entity, the single most specific entity of its event, so its title and link resolve to that entity: the recommendation for the recommendation and Hidden Gem types, the comment for the comment and reply types, the lineage or external-link row for those types, and the poll for a poll update; a pairing with no key of its own, such as a lineage link, is given one
- why: these types still name the story, the recommender, the comment's context or nothing, so their notifications cannot open what they announce, and the re-point is cheapest before live rows carry the old meanings (was tracker B23)
- code: TheCanalaveLibrary.Server/Notifications/ServerNotificationWriteService.cs, TheCanalaveLibrary.Server/Notifications/NotificationEnricher.cs, TheCanalaveLibrary.SharedUI/Notifications/NotificationPresenter.cs, TheCanalaveLibrary.Server/Data/Configurations/StoryConfigurations.cs, TheCanalaveLibrary.Server/Notifications/INotificationProducer.cs
- source: .claude/rules/features/notifications.md
- added: 2026-12-01

### TA-0034 · ruling · An author can delete their own blog post from the site
- do: an author can delete their own blog post of every kind (profile, group, site announcement) from the site after a confirmation, and the account-deletion page names that delete among the content to delete first instead of saying blog posts can't be deleted
- why: the delete routes work but nothing on the site calls them, so an author cannot remove a post before deleting their account, which the deletion ruling requires so that anonymized content does not still identify its author (was tracker B25)
- code: TheCanalaveLibrary.SharedUI/BlogPosts, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Identity/Pages/Manage/DeletePersonalData.razor, TheCanalaveLibrary.Tests.Integration/StaticSsrPageRenderTests.cs
- source: .claude/rules/features/account-deletion.md
- added: 2026-12-01

### TA-0035 · ruling · The reads the index matrix left unmeasured or unindexed are measured, and indexed where they scan
- do: every index the L6 cells claim is present in the live database's `pg_indexes`, and each of these reads is measured on a realistic seeded volume, private messages and reports included, and given the index its plan shows it lacks: the story-title search, a story's recommendations by status and author highlight, a member's own recommendations by status and date (their recommended and Hidden Gem stories, their Spotlight pick candidates, the tree search's recommender neighbours), a member's inbox by archive state, an author's series by date, the blog-post, group and profile comment listings, an author's and a group's blog-post listings, the group listing under the audience filter, a group's members by join date, a group's folder tree by sort order, a series' stories in order, a story's incoming lineage links by status, a member's unread-notification count, the chapter reads, a story's favoriters and the profile-blog publish fan-out's reads of a story's followers, favoriters and read-it-later readers, and the report reads the three moderation indexes serve
- why: these cells were marked verified on a design or by analogy with a measured sibling, or their missing or mis-ordered index was found on paper only, and no live `pg_indexes` check has run since six declared indexes were found collapsed to one, while the standing rule settles an index only by measurement (was tracker C1, tracker C2, tracker C3, tracker C4, tracker C5, tracker C6, worksheet D32, WU-0003 Parked)
- code: TheCanalaveLibrary.Server/Data/Configurations, TheCanalaveLibrary.SeedTool, TheCanalaveLibrary.PerfBaseline
- source: .claude/rules/layers/data-model.md
- added: 2026-12-01

### TA-0036 · feature · A chapter's first publication moves its story's Updated date
- do: publishing a chapter for the first time stamps its story's Updated date, and republishing a chapter that was unpublished leaves the date where it is
- why: the date moves only on a story-details edit, so the story page's Updated line and the exports ignore new chapters, the commonest reason a story changes; first publication alone, since republication is not a publication event (was tracker D7)
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor
- added: 2026-12-01

### TA-0037 · bug · A moderator's free-text reason never travels in a URL
- do: every moderation action that carries a moderator's free text (a report's removal reason and no-action notes, the account action, the user action, reinstate, reject and the auto-approve switch) sends it in the request body, never in the query string
- why: a reason of up to 1,024 characters, sometimes naming the user or quoting the content, lands in a URL that proxies and access logs record, while every other write sends free text in a JSON body (was tracker D9)
- code: TheCanalaveLibrary.Client/Moderation/ClientModerationWriteService.cs, TheCanalaveLibrary.Server/Moderation/ModerationEndpoints.cs, TheCanalaveLibrary.Core/Moderation/ModerationDtos.cs, TheCanalaveLibrary.Tests.Unit/ModerationIntegrityClientTests.cs
- added: 2026-12-01

### TA-0038 · bug · A verification decision applies only to a request still pending
- do: a moderator's approve or reject of an external account or story-link verification acts only on a request still pending; on one already decided it changes nothing, sends no notification and tells the moderator it was already handled
- why: the four actions overwrite the status unconditionally, so a double click or a second moderator sends the author a second outcome notification, and a reject over a verified account silently un-verifies it (was tracker D10)
- code: TheCanalaveLibrary.Server/Stories/ServerExternalVerificationWriteService.cs, TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor
- added: 2026-12-01

### TA-0039 · bug · Two racing requests for the same write never answer a 500
- do: when two requests race the same create or delete (a follow, unfollow, vouch removal, group leave, comment, recommendation or blog-post like and unlike, a custom-list or series story add, the reading-attribution row, the interaction row's cleanup), a moderator's admin assignment races the member leaving, or two chapter creates on one story race for the next number, each answers as it would alone or with the refusal it would get after the other, never a 500; an interaction write whose row the same user's concurrent clear deleted lands on a re-created row, so the write that finishes last wins
- why: each site checks and then inserts, or loads and then removes or updates, so the race's loser hits a key or saves zero rows and answers a 500, though the data stays right (was tracker D11)
- code: TheCanalaveLibrary.Server/Following/ServerFollowingWriteService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListWriteService.cs, TheCanalaveLibrary.Server/Series/ServerSeriesWriteService.cs, TheCanalaveLibrary.Server/UserStoryInteractions/ServerUserStoryInteractionWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Tests.Integration/CounterSymmetryTests.cs
- added: 2026-12-01

### TA-0040 · feature · Two writes started together on one circuit never show the generic error
- do: on the circuit, a write started while another is still running (a double-clicked Join, Leave or any other write button) runs after the first or is ignored as a repeat, and neither shows the generic error
- why: every write on a circuit shares one scoped write context, so a second handler querying while the first awaits throws `A second operation was started on this context instance`, and buttons with no busy state leave the window open; the outcome is chosen and the mechanism left to the build, since a re-entry check, per-circuit serialization and a context per write each reach differently (was tracker D12)
- code: TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor
- added: 2026-12-01

### TA-0041 · bug · A paged listing never skips or repeats a row across its pages
- do: every offset-paged read orders by keys that end in a unique key, so rows tied on every sort key keep one order from page to page and none is skipped or shown twice
- why: tied rows come back in an arbitrary order per query, so offset paging can skip one row and repeat another; only the notification feed's ordering was fixed (was tracker D13)
- code: TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostReadService.cs, TheCanalaveLibrary.Server/Comments/ServerCommentReadService.cs, TheCanalaveLibrary.Server/Discovery/ServerManualTreeSearchReadService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupReadService.cs, TheCanalaveLibrary.Server/Messaging/ServerMessagingReadService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonReadService.cs
- added: 2026-12-01

### TA-0042 · bug · Removing a row and adding it back on one circuit never fails
- do: on one circuit, removing a natural-keyed row and adding the same one again (a blog-post like, unlike, like again, and every other such row a service deletes set-based and adds through the change tracker) succeeds each time
- why: a set-based delete leaves the circuit's earlier tracked copy in the write context, so adding the same key throws `already being tracked` and the viewer gets the generic error until the circuit ends; only the discovery-settings toggle was fixed (was tracker D15)
- code: TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Data/Configurations
- added: 2026-12-01

### TA-0043 · feature · An import commits all of its chapters or none
- do: committing an import creates every chapter it holds or none of them, spending the write throttle once for the whole import, so an import of more than five chapters is never cut short and a commit retried after a refusal never duplicates a chapter
- why: the page creates one chapter per call and each call spends a content-create token, so the sixth create is refused with five committed and a retry creates those five again; one charge per import keeps imports throttled while the import's own limits bound its size (was tracker D16)
- code: TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Core/Import/ImportLimits.cs, .claude/skills/canalave-conventions/security.md
- added: 2026-12-01

### TA-0044 · feature · A user's saved tag selections have a count cap
- do: a create or copy of a saved tag selection that would take its owner past a per-user count of selections is refused with a validation error naming the limit
- why: saved selections spend no throttle bucket, the surface being covered by the per-selection entry cap instead, so nothing bounds how many a user saves; a count cap like custom lists' bounds them without the bucket that classification declined (was tracker D17)
- code: TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionWriteService.cs, TheCanalaveLibrary.Core/Tags/SavedTagSelectionValidations.cs, .claude/skills/canalave-conventions/security.md
- added: 2026-12-01

### TA-0045 · ruling · The story, blog-post, announcement and group editors reload when the route changes in place
- do: any in-place move between the routes of the story, blog-post, site-announcement or group editor (edit to create, create to edit, or one edit route to another) shows the form for the new route, with nothing carried over from the route before, so a save from the create form never makes a copy of the item edited before and a save from an edit form never overwrites that item with another form's fields
- why: the four editors load only on first render and the router reuses the instance, so `/story/11/edit` then `/story/new` shows story 11 in the New form, and saving it creates a duplicate (was tracker D18)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.Tests.RazorComponents/StoryEditorPageTests.cs
- source: .claude/rules/layers/components.md
- added: 2026-12-01

### TA-0046 · bug · Chapter, blog-post and account deletes survive a racing insert and a lost commit acknowledgement
- do: a chapter, blog-post or account delete that races a new comment, poll or wall post on what it deletes never answers a 500, and one whose commit landed but whose acknowledgement was lost answers success and runs its post-commit work, as the story delete already does
- why: only the story delete locks its children's parents first and checks a replay for success, so the others answer a 500 when a child lands mid-delete, and a replayed delete answers not found and skips its post-commit work (was tracker D19)
- code: TheCanalaveLibrary.Server/Data/TptDelete.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Identity/UserDeletionService.cs
- added: 2026-12-01

### TA-0047 · ruling · A component's restored state never comes back over a newer value
- do: every persisted property a page or child component reassigns after it first loads keeps its newer value through the component's next parameter set, as `MessagesPage`'s conversation list already does
- why: after a full load .NET 10 supplies the restored snapshot again on the next parameter set and overwrites what the component assigned since, so an action's result vanishes until a reload; only `MessagesPage` was fixed (was tracker D20)
- code: TheCanalaveLibrary.SharedUI, TheCanalaveLibrary.Tests.RazorComponents
- source: .claude/rules/layers/components.md
- added: 2026-12-01

### TA-0049 · ruling · A story no longer rejected keeps no stale rejection reason in its takedown columns
- do: once a rejected story leaves `Rejected`, its takedown reason and date hold no rejection's reason or date, while the rejection's reason and date survive in the moderation history, recorded the way a moderator's action on a user who was never reported is; the author's editor still shows the reason while the story is `Rejected`
- why: a rejection writes its reason and date into the takedown columns and nothing clears them, the stale pseudo-history the current-state rule forbids, while clearing them alone would lose the reason's only record (was tracker D6)
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Core/Stories/Story.cs
- source: .claude/rules/features/moderation.md
- added: 2026-12-01

### TA-0050 · bug · A malformed request or an unknown lookup id answers 400, never 500
- do: an API request whose body cannot be read, or whose required query parameter is missing or cannot be bound, answers 400 in every environment, and a request naming a lookup id that does not exist (a report's reason id, the appearance write's theme id, and every other lookup id a request carries in its body or query) is refused with a validation error naming the field, never a 500
- why: the API exception handler answers any unhandled exception 500, so a body the binder cannot read (thrown on the Development host) and a report with reason id 0 (a foreign-key failure on insert) both answer 500 and write an Error line an alert would watch; C1R1-29's finisher saw the same on 2026-12-06 for a paged GET without its page parameter, /api/blog-posts/by-author/4?pageSize=2, and C1R2-25's reviewer on 2026-12-08 for PUT /api/user-settings/appearance?themeId=999999, a foreign-key failure in UpdateAppearanceAsync's ExecuteUpdateAsync (was tracker E8)
- code: TheCanalaveLibrary.Server/Http/ApiExceptionHandler.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs
- added: 2026-12-01

### TA-0051 · feature · A database race a service handles writes no Error log line
- do: a constraint violation a service catches and answers as designed (an add that was already done, a duplicate or stale request refused) writes no Error log line, while a database failure nothing handles still logs one Error line with its stack
- why: EF Core logs every failed command and save at Error before the service's catch runs, so each handled race (group story and folder writes, duplicate reports and recommendations, poll votes and mode changes) is an Error line an alerting rule would watch, though the logging conventions keep Error for failures not handled by design; accepting the lines as documented noise was dropped since an alert on Error would then fire on races (was tracker E10)
- code: TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs
- added: 2026-12-01

### TA-0052 · ruling · The last five refusals shown as toasts show inline
- do: copying a tag selection from a profile's Tag Selections tab, adopting a selection from its permalink banner, deleting a series, revoking an acknowledgment and removing a lineage each show a refusal inline beside the control that caused it, never as a toast, showing a user-facing exception's own message and otherwise the generic one, with an unexpected failure logged at Error
- why: the error-handling ruling keeps toasts for transient system events and lets only typed user-facing exceptions show their message, but these five still toast their refusal, the permalink banner showing the raw exception message and three logging nothing (was tracker E12)
- code: TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Discovery/SelectionAdoptButton.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor
- source: .claude/rules/layers/error-handling.md
- added: 2026-12-01

### TA-0053 · ruling · An expired session never takes a page down through its interaction-mark read
- do: on WASM, a viewer whose session expired after the page loaded sees every page and section that reads their interaction marks whole, its cards unmarked, when that read is refused: the group, bookshelves, custom list, series, tree search, story and related-stories pages, the discovery tabs and the community spotlight, as search and the profile's story tabs already do
- why: these reads let an expired session's 401 reach the page's or section's error boundary, which the error-handling ruling keeps for the unexpected and never for an expected refusal (was tracker E13)
- code: TheCanalaveLibrary.Client/UserStoryInteractions/ClientUserStoryInteractionReadService.cs, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Bookshelves/BookshelvesPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesPage.razor, TheCanalaveLibrary.SharedUI/Discovery, TheCanalaveLibrary.SharedUI/Spotlight/CommunitySpotlightDisplay.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor
- source: .claude/rules/layers/error-handling.md
- added: 2026-12-01

### TA-0054 · ruling · An expired session's refusal of an interaction-mark read reaches the page as the session-expired refusal
- do: on WASM, a read of the viewer's interaction marks, for one story or for many, refused for an expired session throws the session-expired refusal, as the bookshelf read and the client's other gated reads do, never a bare HTTP error
- why: the single-story and by-ids mark reads take the cookie handler's bare 401 through `GetFromJsonAsync` untranslated, so it surfaces as an `HttpRequestException`, while the API-boundary ruling has every 401 reconstructed client-side as the session-expired refusal (was tracker E13)
- code: TheCanalaveLibrary.Client/UserStoryInteractions/ClientUserStoryInteractionReadService.cs
- source: .claude/rules/layers/api-boundary.md
- added: 2026-12-01

### TA-0055 · polish · Dialogs, menus and the typeahead work from the keyboard and announce their state
- do: every modal dialog holds keyboard focus inside itself while open, its rich-text editor included, returns focus to the control that opened it when it closes, closes on Escape ahead of any flyout behind it, and only then is announced as modal, while every flyout still closes as it does today; the typeahead is announced as a combobox with its list and options; every toggle and disclosure button announces its pressed or expanded state as true or false; a comment's edited date reaches keyboard and screen-reader users, not only a hover title; a keyboard-only pass reaches every control in order, the comment edit form's spoiler checkbox right after the editor; and an axe scan of the sign-in and register pages finds no violation
- why: the shared modal deliberately has no focus trap or modal flag yet, the typeahead has no combobox roles, and buttons bound to a bool render their pressed or expanded state as an empty or missing attribute, so keyboard and screen-reader users lose their place in dialogs and hear no toggle state; the sign-in pages went unscanned while they answered 500 (was tracker F6b, tracker H16, workplan Planned: WU-A11y-Keyboard)
- code: TheCanalaveLibrary.SharedUI/Dialogs/Modal.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/dismiss.js, TheCanalaveLibrary.SharedUI/Controls/CanalaveTypeahead.razor, TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionButton.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor, scripts/check-a11y.ps1
- added: 2026-12-01

### TA-0056 · ruling · The site's terms state an author's control over their own stories
- do: the terms of service the site serves state that an author may delete their own story at any time, irreversibly, and that the site does not undertake to keep a story its author withdrew
- why: D15 owes its author-control position to the site's terms and help copy, and no terms or help page exists yet; the terms themselves wait on TO-0008 (was tracker F3)
- code: TheCanalaveLibrary.SharedUI/Pages, TheCanalaveLibrary.SharedUI/Stories/StoryDeleteDialog.razor
- source: .claude/rules/features/stories.md
- added: 2026-12-01

### TA-0057 · ruling · Raising a Hidden Gem or an author spotlight needs the recommendation's story to be visible
- do: designating one's own recommendation a Hidden Gem, and an author spotlighting a recommendation on their story, are refused like a missing recommendation when the caller cannot see its story, by rating, status or takedown; removing either flag is always allowed
- why: both raises check only ownership, so a gem on a story hidden from its recommender still notifies the story's author and a spotlight lands on a taken-down story, while the raises-vs-clears rule gives every flag raise the full parent guard (was tracker F10 item 2)
- code: TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Tests.Integration/ParentVisibilityContractTests.cs, .claude/skills/canalave-conventions/identity-and-authorization.md
- source: .claude/rules/layers/services.md
- added: 2026-12-01

### TA-0058 · feature · A profile wall closed to comments shows its comments to no one but its owner
- do: when a profile's owner allows comments from nobody, the wall's comments go to its owner alone, through the page and the API alike, and any other viewer gets none
- why: the page hides such a wall from everyone but its owner while the comment read returns it to anyone who may see the profile, so the setting is an affordance and not a control; following what the page already shows keeps one meaning (was tracker F10 item 4)
- code: TheCanalaveLibrary.Server/Comments/ServerCommentReadService.cs, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor
- added: 2026-12-01

### TA-0059 · feature · A blog-post create form offers a publish choice its save ignores
- do: no blog-post create form offers a publish choice its save ignores: creating a profile post says it is saved as a draft to publish from its editor, and creating a group post, which publishes at once, offers no draft choice
- why: both create forms show the shared form's Publish checkbox, but a profile post is always created as a draft and a group post always published, so a ticked box saves a draft and an unticked one publishes; hiding the choice keeps each kind's create as built (was tracker F12)
- code: TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupBlogPostEditorPage.razor
- added: 2026-12-01

### TA-0060 · feature · A report on content its author deletes is closed, not left open
- do: an author's own delete of reported content (a comment, a recommendation, a blog post with its comments, a chapter's comments, a story with its chapters' comments) and the moderation hard delete's removal of the comments under what it deletes close every open or claimed report on what they destroy, in the delete's own transaction, the way the account deletion closes the reports on what it destroys
- why: only the account deletion closes such reports, so every other delete leaves them open, dropped from the queue and never resolvable; closing them as the account deletion does keeps one rule for every destroyed target (was tracker F13)
- code: TheCanalaveLibrary.Server/Moderation/ReportLedger.cs, TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs
- added: 2026-12-01

### TA-0061 · ruling · The blog-posts-written counter counts what its recompute counts
- do: a user's blog-posts-written count moves on every create and delete of a post they authored, profile, group and site posts alike, the moderation hard delete included, so the nightly recompute corrects nothing after any of them
- why: the live path moves it for profile posts only while the recompute, ratified unchanged with the other user-stat aggregates, counts every authored post, so each nightly pass rewrites the count of every group poster and moderator; the counter rulings make the recompute the definition and put the fix in the write path (was tracker F16)
- code: TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Profiles/UserStatRecalculator.cs
- source: .claude/rules/layers/services.md
- added: 2026-12-01

### TA-0062 · ruling · A recommender can erase a recommendation the story's author removed
- do: a recommender can delete their own recommendation that the story's author removed: its text is erased so nothing they wrote survives, while the row stays so the author's block on a new recommendation still holds; the account-deletion page offers that delete instead of saying such a recommendation is kept
- why: the delete refuses a removed recommendation, so its text outlives an account deletion though authors must be able to delete their own content first; erasing the text and keeping the row honours that and the removed recommendation's occupied slot alike (was tracker F20)
- code: TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.Server/Identity/Pages/Manage/DeletePersonalData.razor, .claude/skills/canalave-conventions/cross-cutting.md
- source: .claude/rules/features/account-deletion.md
- added: 2026-12-01

### TA-0063 · ruling · Two-factor sign-in and passkeys work end to end
- do: a member can turn on two-factor sign-in with an authenticator app, sign in with its code and with a recovery code, reset and turn it off, and add, rename and remove a passkey and sign in with it, each flow driven end to end on the running site
- why: the identity ruling keeps these flows because Brian intends to support them, yet no test tier or browser pass has ever driven one, so keeping them rests on the code looking intact; neither needs an outside provider (was tracker H9, MA-610)
- code: TheCanalaveLibrary.Server/Identity/Pages, TheCanalaveLibrary.Server/Identity/CanalaveSignInManager.cs, TheCanalaveLibrary.Server/Identity/IdentityComponentsEndpointRouteBuilderExtensions.cs
- source: .claude/rules/features/identity.md
- added: 2026-12-01

### TA-0064 · polish · The moderation pages name a submission's status and a reported comment in plain words
- do: a story submission's card names the status it publishes as in the words the author's lifecycle panel uses, and a reported comment's label in the report queue and a user's moderation history reads as its text, never its stored markup, with no tag cut in half
- why: the card prints the status enum's raw name (`InProgress`), and the comment label is cut from the stored HTML at 80 characters, so moderators read `<p>…</p>` and a cut can split a tag (was tracker H15 item 1, tracker H20 item 1)
- code: TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryDisplayFormat.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationReadService.cs
- added: 2026-12-01

### TA-0065 · bug · A moderation panel carries nothing over from the row or the action before
- do: opening another submission's reject panel clears the queue's earlier refusal message, and switching the account-action panel from one action to another (Ban to Reinstate, Warn to Suspend) starts it with an empty reason and no suspension date, on the report queue and on a user's moderation page alike
- why: the queue's `already handled` message stays beside the next row's panel, reading as if that row was handled, and both hosts reuse one panel instance across actions, so a ban's typed rationale lands in a reinstatement's audit row unless the moderator clears it (was tracker H15 item 2, tracker H20 item 2)
- code: TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/AccountActionPanel.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor
- added: 2026-12-01

### TA-0066 · ruling · A refused write on the notification pages or the tag adoptions page shows inline
- do: a refused write on the notification settings page (a category toggle), the notifications page (mark read, mark all read) and the tag adoptions page (undismiss), an expired session's included, shows its message inline, with the sign-in link where one applies, never the page's error boundary, and a refused category toggle shows the setting as it was
- why: the three handlers have no catch, so on WASM an expired session's refusal replaces the whole page, while the error-handling ruling keeps boundaries for the unexpected and has a write handler show its refusal inline; the category toggle also keeps its optimistic state after a refusal (was tracker H17, tracker H36)
- code: TheCanalaveLibrary.SharedUI/Notifications/NotificationSettingsPage.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionsPage.razor
- source: .claude/rules/layers/error-handling.md
- added: 2026-12-01

### TA-0067 · ruling · A freshly seeded development database's user stats match its content
- do: the development seed's user stats, follower and followed counts included, equal what the nightly recompute derives from the seeded rows, every seeded user has a stats row, and a recompute run straight after a reset corrects nothing
- why: the seed hand-sets approximate counters while its class doc promises counters matching the content, so a fresh workbench shows wrong profile stats until the first nightly pass and an unfollow can drive a seeded follower count to −1, misleading any browser check of a counter (was tracker H18, tracker H24)
- code: TheCanalaveLibrary.Server/Data/DataSeeder.cs, TheCanalaveLibrary.Server/Profiles/UserStatRecalculator.cs
- source: .claude/rules/layers/services.md
- added: 2026-12-01

### TA-0068 · bug · The story editor's arcs panel follows a chapter delete or reorder without a reload
- do: after a chapter is deleted or reordered in the story editor, its Story Arcs panel lists the chapters under their new numbers at once, so an arc edit never works from numbers the server has already shifted
- why: the chapter manager and the arcs panel each load their own chapter list, so after a delete the arcs panel keeps the deleted chapter under its old number until a full reload, while the server shifted the arc ranges in the delete's transaction (was tracker H22 item 1)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterManagerPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor
- added: 2026-12-01

### TA-0069 · bug · An optional rich-text field left empty is stored as empty
- do: an optional rich-text field that holds no visible text (a chapter's top and bottom author's notes, a vouch's text, a profile bio) is stored as no value, whatever empty markup its editor hands back, so the reading page shows no empty note box
- why: an untouched editor hands back `<p><br></p>`, which the chapter save stores as a note, so the reading page draws two empty note boxes; the required fields already refuse blank markup, and the vouch matches only that one exact string (was tracker H22 item 2)
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfileSettingsForm.razor, TheCanalaveLibrary.Core/RichText/RichTextContent.cs
- added: 2026-12-01

### TA-0070 · bug · HTML loaded into an open editor keeps its block structure
- do: content loaded into an editor already on the page (an import's `into editor` mode, a draft restore) comes out as Quill converts a paste: a blockquote keeps its text inside it, and whitespace between blocks adds no empty paragraph
- why: the load assigns the HTML raw, bypassing Quill's conversion, so a Markdown or pretty-printed import gains empty paragraphs and a blockquote holding a paragraph splits, saving a mangled chapter; the editor's first render converts and is unaffected (was tracker H25 item 1)
- code: TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/Import/ChapterFileImport.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor
- added: 2026-12-01

### TA-0071 · bug · Saving a draft chapter never lands on Page not found
- do: saving a chapter that is not published takes its author to the story's editor, where the draft is listed, instead of the reading page, which answers not found for an unpublished chapter; saving a published chapter still opens its reading page
- why: the chapter save always navigates to the reading URL, and the reading page 404s an unpublished chapter even for its author, so every draft save succeeds and then shows Page not found (was tracker H25 item 2)
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor
- added: 2026-12-01

### TA-0072 · bug · The moderator stats chart shows an unmeasured day as a gap
- do: the active-users chart on the moderator stats page draws a day whose count was not measured as a gap or a hollow marker, never as zero
- why: the aggregator stores no count for a day it cannot measure and the page plots that as 0, so the chart shows a drop to zero that never happened (was tracker H27)
- code: TheCanalaveLibrary.SharedUI/Moderation/ModStatsPage.razor
- added: 2026-12-01

### TA-0073 · polish · The story editor's cover control reports each outcome where the author is looking
- do: a refused cover file's message shows beside the cover picker, removing a cover never reads `Uploading…`, the picker clears its file name after a refusal or a removal, and a status change clears an earlier cover refusal from the form
- why: the refusal renders in the form's one alert above the Title field, out of view of the picker, one busy flag labels both upload and removal, nothing resets the file input, and a status transition leaves the form's error list as it was (was tracker H32)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor
- added: 2026-12-01

### TA-0074 · bug · No card offers Report on the viewer's own story or own account
- do: a story card for the viewer's own story and a user card for the viewer's own account offer no Report wherever they are listed (bookshelves, discovery, tree search, vouch lists), as the comment, blog-post, recommendation and message controls already do
- why: the story deck knows which stories are the viewer's but still forwards Report to them, and the user card's hosts wire Report for every card, so a member is offered a report of their own work or account (was tracker H39)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryDeck.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor, TheCanalaveLibrary.SharedUI/Following/VouchList.razor, TheCanalaveLibrary.SharedUI/Discovery, TheCanalaveLibrary.SharedUI/Profiles/ProfileBanner.razor
- added: 2026-12-01

### TA-0075 · polish · A refused folder move shows the story's real folder, and an editor's refusal alert stands clear of its form
- do: when filing a story into a group folder is refused, the story's folder select shows the folder the story is actually in again; and the story, chapter, blog-post and site-announcement editors leave space between a refusal alert and the form below it, so its Sign in link never touches the first label
- why: the group page reloads only after a successful file, so a refused one leaves the select on a folder the story is not in until a reload, and the four editors render the alert directly above the form with no space between (was tracker H40)
- code: TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementPropertiesForm.razor
- added: 2026-12-01

### TA-0076 · ruling · Every signed-in check on the server goes through the one shared guard
- do: every server service and endpoint that refuses an anonymous caller takes the caller's id from the shared `RequireUserId` guard, with no private copy or inline repeat of its check, so how an anonymous caller is answered is decided in one place
- why: the shared-guards ruling keeps one copy of each guard, yet the user-settings service keeps a private copy and the blog-post, comment, fanon, poll, interaction, group, story, spotlight and reveal writes repeat the check inline; the three read services' `RequireAuthenticatedUser` wrappers already call the shared guard (was tracker H41 item 1)
- code: TheCanalaveLibrary.Core/Identity/ActiveUserContextExtensions.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs, TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, TheCanalaveLibrary.Server/UserStoryInteractions/ServerUserStoryInteractionWriteService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Spotlight/ServerSpotlightWriteService.cs, TheCanalaveLibrary.Server/ContentGate/ServerContentRevealService.cs, TheCanalaveLibrary.Server/ContentGate/ContentRevealRecorder.cs
- source: .claude/rules/layers/services.md
- added: 2026-12-01

### TA-0077 · bug · A word count just under a million reads as 1000K words
- do: every word count the site shows is given in the largest unit it reaches once rounded, so a count just under a million reads `1.0M`, never `1000K` or `1000.0k`, on the story card, the story page, the chapter list and a profile's words-written stat alike
- why: the thousands branch is picked before rounding, so those counts round up to a thousand thousands; the extract into one story formatter kept the quirk on purpose, the chapter list goes through that formatter, and the profile stats block keeps its own copy (was MA-209)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryDisplayFormat.cs, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Profiles/UserStatsBlock.razor
- added: 2026-12-01

### TA-0078 · bug · The packages the vulnerability scan flags move to releases that clear their advisories
- do: every package `dotnet list package --vulnerable --include-transitive` flags, ImageSharp aside, is taken at a release that clears its advisories, the test projects' System.Security.Cryptography.Xml pin and the Pkcs it brings among them, and security.md's host-runtime floor names the runtime that clears the Crypto.Xml advisories the Server takes from the shared framework
- why: C1R1-03's review found Crypto.Xml 10.0.12 and Pkcs 10.0.12 flagged by advisories newer than those the pin was taken for, beside the Server's WebAssembly.Server 10.0.9 and Pkcs 10.0.0 and AppHost's Aspire 13.4.6, and nuget.org lists 10.0.15 for the three 10.0 packages
- code: TheCanalaveLibrary.Tests.Integration/TheCanalaveLibrary.Tests.Integration.csproj, TheCanalaveLibrary.Tests.Unit/TheCanalaveLibrary.Tests.Unit.csproj, TheCanalaveLibrary.Tests.Smoke/TheCanalaveLibrary.Tests.Smoke.csproj, TheCanalaveLibrary.Server/TheCanalaveLibrary.Server.csproj, AppHost/AppHost.csproj, .claude/skills/canalave-conventions/security.md
- added: 2026-12-03

### TA-0079 · bug · The Integration tier's per-test reset can deadlock with another connection to the test database
- do: the Integration tier's per-test Respawn reset never runs while another connection reads the test database, whether that is work an earlier test left running or a service of the shared host, so the reset never fails with 40P01
- why: C1R1-05's full check failed BlobCleanupTests.SoftRemoval_NeverTouchesTheCover in IntegrationTestBase.InitializeAsync, where PostgresFixture.ResetAsync's delete deadlocked with a connection taking AccessShareLock, before the test body ran; the timer workers are already removed from the test host, and a rerun on the same tree passed
- code: TheCanalaveLibrary.Tests.Integration/PostgresFixture.cs, TheCanalaveLibrary.Tests.Integration/IntegrationTestBase.cs, TheCanalaveLibrary.Tests.Integration/TestAppFactory.cs
- added: 2026-12-03

### TA-0080 · bug · A signed-out visitor is offered Like on comments, and clicking it fails
- do: a comment's Like is offered to a signed-in viewer only, as a blog post's and a recommendation's already are; a signed-out viewer sees the count without a button
- why: CommentSection wires the like callback for every viewer, so a signed-out click reaches ToggleLikeAsync's signed-in check and, on the circuit, shows `Something went wrong on our end` and logs an Error; found in C1R1-06's correctness review and reproduced by its finisher on /story/1/1
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor
- added: 2026-12-03

### TA-0081 · bug · Cloning a list or copying a saved selection with a long name can fail on a name the user already has
- do: a clone of a custom list and a copy of a saved tag selection always get a name the user does not already have and that fits the name's length limit, however long the source's name, so neither fails on the per-user unique name
- why: CopyNames.Disambiguate, the one helper behind both, checks the full `(copy)` or `(copy N)` candidate against the user's names and then cuts it to 256 or 100 characters, so the cut name is never checked; found as C1R1-07, and on 2026-12-03 a second clone of a public 256-character list by the same user hit 23505 on the list-name index and replaced the page with `Something went wrong displaying this page`
- code: TheCanalaveLibrary.Core/CustomLists/CopyNames.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionWriteService.cs
- added: 2026-12-03

### TA-0082 · bug · Moving from one list's page to another throws in the page title
- do: navigating from one custom list's page to another's, as a clone does, renders the new list's title without throwing, in both render modes
- why: OnParametersSetAsync sets Detail to null while the PageTitle content still reads Detail.ListName, so CanalaveErrorBoundary logs a NullReferenceException at that line after every clone; found in C1R1-08's correctness review and seen again by its finisher on 2026-12-04, twice in the server log over the circuit and in the browser console under WASM
- code: TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor
- added: 2026-12-04

### TA-0083 · bug · Moving from one profile to another throws in the page title
- do: navigating client-side from one user's profile to another's, as a link in a vouch list does, renders the new profile's title without throwing, in both render modes
- why: OnParametersSetAsync sets Header to null on a user change while the PageTitle content still reads Header.Username, so CanalaveErrorBoundary logs a NullReferenceException at that line; found in C1R1-12's correctness review and seen again by its finisher on 2026-12-05, in the server log over the circuit and in the browser console under WASM
- code: TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor
- added: 2026-12-05

### TA-0084 · bug · A paged read asked for page 0 or below answers 500
- do: every offset-paged read takes a page below 1 as page 1, as the story, fanon and tree-search reads already do, so no page number a caller sends gives a negative offset
- why: the comment walls, the group listing and members, the blog-post listings, a conversation thread and the notification feed compute `(page - 1) * pageSize` unguarded, and Postgres refuses the negative OFFSET; found in C1R1-13's correctness review and seen again by its finisher on 2026-12-05 on /api/comments/{chapter,group,profile,blog-post}, /api/groups, /api/groups/1/members and /api/blog-posts/by-group/1
- code: TheCanalaveLibrary.Server/Comments/ServerCommentReadService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupReadService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostReadService.cs, TheCanalaveLibrary.Server/Messaging/ServerMessagingReadService.cs, TheCanalaveLibrary.Server/Notifications/ServerNotificationReadService.cs
- added: 2026-12-05

### TA-0085 · bug · Re-splitting an EPUB's import answers a signed-in author 401
- do: a re-split of an import result with no parsed document, such as an EPUB's, is refused with 400 and its message, as every other import refusal is, and the WASM client translates a failed re-split as it does the other three import calls, so a 401 there means only an expired session
- why: ServerContentImportService.ResplitAsync throws InvalidOperationException, the type the error-translation contract keeps for the signed-out guard, so EndpointHelpers answers 401, which ContentImportEndpoints' doc records as a known mismatch and the client's re-split keeps its own 401 arm to carry; found as C1R1-27 and seen on 2026-12-06, when AuthorAlpha's POST to /api/content-import/resplit with a null normalizedHtml answered 401
- code: TheCanalaveLibrary.Server/Import/ServerContentImportService.cs, TheCanalaveLibrary.Server/Import/ContentImportEndpoints.cs, TheCanalaveLibrary.Client/Import/ClientContentImportService.cs, TheCanalaveLibrary.Tests.Unit/WasmParityClientTests.cs
- added: 2026-12-06

### TA-0086 · bug · A consent route given a return address the local redirect refuses answers 500
- do: the three consent routes send to `/` every return address the framework's local-URL check refuses, a backslash after the leading slash and a control character included, so none of them answers 500 for any return address
- why: ContentGateEndpoints.Sanitize maps to `/` only an empty address, one not starting with `/` and one starting with `//`, and LocalRedirect throws on the rest it refuses; found as C1R1-33 and seen on 2026-12-06, when TestUser's GET /content-gate/refresh-claims answered 500 for returnUrl=/%5Cevil.com and /a%09b, logging the unhandled `The supplied URL is not local` exception
- code: TheCanalaveLibrary.Server/ContentGate/ContentGateEndpoints.cs
- added: 2026-12-06

### TA-0087 · bug · An import parse the ImportParse limiter refuses leaves the import panel on Reading…
- do: an import parse that fails with anything but an import refusal or an oversized file, the ImportParse limiter's 429 on WASM included, ends the panel's `Reading…` state and shows a message in the panel, in all three parse modes (one file per chapter, one document, an EPUB), as the re-split and the commit already do
- why: the three parse handlers catch only ImportException and IOException, and the WASM client throws the edge limiter's plain-text 429 as an HttpRequestException, which escapes the handler before the panel re-renders; found in C1R1-35's correctness review and seen by its finisher on 2026-12-06, when TestUser's WASM document import on /story/8/edit got 429 from /api/content-import/document while twelve uploads held ImportParse, and the panel stayed on `Reading…` with no message
- code: TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor
- added: 2026-12-06

### TA-0088 · bug · Moving from one tag's adoption page to another keeps the first tag's offer
- do: navigating in place from one `/tag-adoptions/{TagId}` to another, as `Blazor.navigateTo` or a link between them does, loads and shows the new tag's offer (or its no-offer message) and clears the last result and any error, in both render modes
- why: TagAdoptionDetailPage loads only in OnInitializedAsync, so a reused instance keeps the first tag's Page and its Adopt buttons then act on the new TagId; found in C1R1-36's correctness review and seen by its finisher on 2026-12-06, when AuthorAlpha's WASM in-place move from /tag-adoptions/47 to /tag-adoptions/99999 kept showing tag 47's offer with no fetch for 99999
- code: TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionDetailPage.razor
- added: 2026-12-06

### TA-0089 · bug · Give me more on /discover crashes the page when a draw repeats a story already shown
- do: Give me more in /discover's Random mode adds only the drawn stories the deck does not already show, so a story drawn twice is shown once and the page never fails, in both render modes
- why: SearchPage's LoadRandomBatchAsync appends each draw to Items whole, and StoryDeck keys its cards by StoryId, so a repeated story throws a duplicate-key render error; found in C1R1-38's correctness review and seen by its finisher on 2026-12-06, when a signed-out WASM Give me more on the 8-story seed answered 200 and the renderer then threw `same key value, '12'`
- code: TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryDeck.razor
- added: 2026-12-06

### TA-0090 · bug · A second recommendation for a story, or an unblock of one not removed, tells the signed-in user their session expired
- do: a recommendation submit for a story the user already holds a recommendation on, and an unblock of a recommendation that is not removed, are refused with 400 and their message, as the service's other business-rule refusals are, so on both render modes the page shows that message, never the session-expired message or the generic error, and the WASM client's summary claims no 401 arm that carries the detail
- why: ServerRecommendationWriteService throws InvalidOperationException for both, the type the error-translation contract keeps for the signed-out guard, so EndpointHelpers answers 401, which ClientHttpHelpers rebuilds as SessionExpiredException; found as C1R1-39 and seen on 2026-12-06, when TestUser's WASM submit on /story/3 from a second tab, after the first tab's submit answered 200, answered 401 and showed `Your session has expired — sign in again to continue.`
- code: TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Client/Recommendations/ClientRecommendationWriteService.cs, TheCanalaveLibrary.Tests.Integration/RecommendationWriteServiceTests.cs
- added: 2026-12-06

### TA-0091 · bug · A profile picture or cover whose file has no type shows the generic error on WASM
- do: a profile picture or cover upload of a file the browser gives no type is refused on WASM with the server's own message, `Images must be JPEG, PNG or WebP files.`, as on the circuit, never the generic error
- why: the WASM client puts the browser file's type on the upload part, and `new MediaTypeHeaderValue("")` throws ArgumentException before any request; found in C1R1-41's correctness review and seen by its finisher on 2026-12-06, when TestUser's untyped file on /settings showed `Something went wrong on our end. Please try again.` on WASM and `Images must be JPEG, PNG or WebP files.` on the circuit
- code: TheCanalaveLibrary.Client/Http/ClientHttpHelpers.cs, TheCanalaveLibrary.Client/Profiles/ClientUserSettingsService.cs, TheCanalaveLibrary.Client/Stories/ClientStoryWriteService.cs
- added: 2026-12-06

### TA-0092 · bug · A signed-in non-author opening another author's chapter editor sees its forbidden state
- do: a signed-in user who opens the chapter editor of a story they do not author sees the editor's forbidden state, as the story editor shows for the same user, on the circuit and on WASM, never the error boundary
- why: the chapter editor reads the story's edit data before the try that catches UnauthorizedAccessException, so that read's refusal escapes it; found in C1R1-42's correctness review and seen by its finisher on 2026-12-06, when AuthorBeta's /story/1/chapter/1/edit on WASM answered 403 and showed `Something went wrong displaying this page.`
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor
- added: 2026-12-06

### TA-0093 · bug · A full load of /news with more than one page of announcements shows no pager to a non-manager
- do: a non-manager's full load of /news shows the pager whenever the published announcements fill more than one page, on the circuit and on WASM, as a client-side navigation to /news already does
- why: NewsPage persists its announcements but not their total, and restore-or-fetch skips the load for a non-manager, so the total stays 0 and the pager never renders; found in C1R1-43's correctness review and seen by its finisher on 2026-12-06, when an anonymous full load of /news on WASM with 22 published announcements showed 20 cards and no pager, while a client-side navigation showed `Showing 1–20 of 22`
- code: TheCanalaveLibrary.SharedUI/BlogPosts/NewsPage.razor
- added: 2026-12-06

### TA-0094 · polish · App.razor's comment says the app outside the Identity pages is InteractiveServer
- do: the comment on App.razor's HttpContext parameter says that pages other than the Identity pages render InteractiveAuto, which is the mode PageRenderMode returns, as a plain rewrite under the comments rule
- why: the comment predates the Global Flip and still names InteractiveServer; C1R1-44's fidelity review found it and its finisher confirmed it on 2026-12-06, outside that item's client files
- code: TheCanalaveLibrary.Server/Components/App.razor
- added: 2026-12-06

### TA-0095 · bug · A client catch site logs a server fault the server already logged
- do: a catch site logs nothing for a `ServerFaultException`, whose failure the server logged at Error when it produced the envelope, and still shows the generic message with the server's trace id; every other exception that is not user-facing is still logged at Error
- why: `IsUserFacing` excludes ServerFaultException, and CatchSiteLogging.UserMessageFor and the SharedUI catch sites that inline its gate log whatever it excludes, so on WASM every 5xx is logged again in the browser, against error-handling.md's logging note; found in C1R1-49's review and seen by its finisher on 2026-12-06, when TestUser's WASM Like on comment 3 and Follow on user 6, under a forced database failure, each logged `fail:` with ServerFaultException in the browser console
- code: TheCanalaveLibrary.SharedUI/Errors/CatchSiteLogging.cs, TheCanalaveLibrary.Core/Errors/ExceptionPresenter.cs, TheCanalaveLibrary.SharedUI
- added: 2026-12-06

### TA-0096 · bug · A failed Claim on the report queue shows the moderator nothing
- do: when claiming a report fails, the report queue shows its message beside the queue, with the sign-in link for an expired session, whether or not an action panel is open, in both render modes
- why: ClaimAsync puts its message in the action panel's error, which ModReportsPage renders only inside an open panel, so with none open a failed claim shows nothing and with one open it shows under another report's panel; found in C1R1-49's correctness review and seen by its finisher on 2026-12-06, when AdminUser's circuit Claim on /mod/reports under a forced update failure logged `Claiming a report failed unexpectedly` and showed no alert
- code: TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor
- added: 2026-12-06

### TA-0097 · bug · A save that fails leaves its changes for the circuit's next save to write
- do: a write whose save fails leaves nothing of it tracked in the circuit's write context, so the next write on that circuit saves only its own changes; after a failed comment like, liking that comment again adds one like row for it and raises its count by one
- why: the write context lives as long as the circuit and ToggleLikeAsync keeps its added like tracked when SaveChanges throws, so the next toggle takes the failed like for an existing one, drives the count to -1 and saves another comment's failed like, the pending-changes hazard layer2-services.md names for a refused save; found in C1R1-49's correctness review on 2026-12-06 under a forced database failure, and confirmed by its finisher against the code
- code: TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Data/ApplicationDbContext.cs
- added: 2026-12-06

### TA-0098 · ruling · A refused write in the notification bell shows inline
- do: a refused mark-read on clicking a notification in the bell's flyout, and a refused Mark all read, an expired session's included, show their message inline in the open flyout, with the sign-in link where one applies, never the header's chrome error boundary; a refused mark-read leaves that notification unread and the unread count as they were
- why: ActivateAsync and MarkAllReadAsync in NotificationBellInner have no catch, so on WASM an expired session's refusal escapes into MainLayout's chrome boundary, while the error-handling ruling keeps boundaries for the unexpected and has a write handler show its refusal inline; ActivateAsync also marks the notification read and lowers the count before the write and never restores them; TA-0066 covers the notification pages but not the bell; found as C1R1-58 by reading the code
- code: TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Layout/MainLayout.razor
- source: .claude/rules/layers/error-handling.md
- added: 2026-12-07

### TA-0099 · bug · A tag moved between a type's Include and Exclude selectors still shows in the one it left
- do: when TagFilter removes a tag from one of a type's Include and Exclude selectors because it was picked in the other, that selector stops showing the tag's chip, so every chip shown matches the filter TagFilter emits
- why: OnIncludeChangedAsync and OnExcludeChangedAsync remove the tag only from TagFilter's own lists, and TagSelector seeds its chips once at init and remounts only on a saved-selection Apply, so the chip stays and a later change in that selector adds the tag back; found in C1R1-63's review and seen by its finisher on 2026-12-07, when on /discover Adventure picked in Exclude genre tags still showed in Include genre tags
- code: TheCanalaveLibrary.SharedUI/Tags/TagFilter.razor, TheCanalaveLibrary.SharedUI/Tags/TagSelector.razor
- added: 2026-12-07

### TA-0100 · bug · A user with a Private profile gets a 404 on their own tree search when the page renders on the server
- do: a signed-in user whose profile is Private finds themselves as the root of /discover/me and /discover/user/{their id} in both render modes, a full load's prerender included, as the profile header read lets its owner through; another viewer still finds no root for a Private profile
- why: TreeSearchPage's ResolveUserRootAsync passes `includePrivate: false` on the circuit, while the WASM route's endpoint derives it from the viewer being the owner and ProfilePage passes `_isOwner`; found as C1R1-81 and seen on 2026-12-07, when LurkerDelta's full load of /discover/me and /discover/user/7 answered 404 while GET /api/user-profiles/7 returned the header
- code: TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor
- added: 2026-12-07

### TA-0101 · bug · An author with mature content off cannot see or pick their own M stories in five own-story lists
- do: an author whose mature setting is off sees and can pick their own M stories in the blog-post story picker, the settings pinnable-stories list, the series editor's member and addable lists, and the own-story pickers on /acknowledgments and /story-lineages, as the My Stories bookshelf tab already shows them; another viewer's reads stay rating-filtered
- why: each page fetches the author's ids with GetStoryIdsByAuthorAsync, which lifts the rating filter for the author, then hydrates them with GetListingsByIdsAsync, which applies it again, against the author-lockout ruling; found as C1R1-82 and seen on 2026-12-07, when AuthorBeta with mature content off got ids 4, 5, 6, 9 and 12 from GET /api/stories/by-author/5 while /acknowledgments and /story-lineages offered only the three T stories
- code: TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- added: 2026-12-07

### TA-0102 · ruling · A moderator can hard-delete illegal content from the report queue
- do: the report queue's action panel offers, for a Story, Comment, BlogPost or Recommendation target, a separate illegal-content removal beside Hide content that resolves the report with ResolveWithRemovalAsync's hard delete after a confirmation that it cannot be undone, in both render modes; Hide content stays the default soft takedown, and a User or Message target gets no such control, a message's removal already being a delete
- why: the hard delete is built through the service, the endpoint's hardDelete parameter and the WASM client, but ModReportsPage's removal always calls ResolveWithRemovalAsync without it, so a moderator reaches the ruling's illegal-content path only with a hand-built POST; found as C1R2-01 and seen on 2026-12-07, when AdminUser's action panel on /mod/reports for a story report offered only No action, Hide content, Warn user, Suspend user, Ban user and Cancel
- code: TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor
- source: .claude/rules/features/moderation.md
- added: 2026-12-07

### TA-0103 · bug · A story save stores a pairing type or tag priority outside its enum
- do: the story create and update refuse, with a validation message, a character pairing whose pairing type, or a story tag, character or pairing whose priority, is not a defined value of its enum, as they already refuse an undefined rating or post-approval status
- why: an out-of-range short binds silently into either enum and ServerStoryWriteService's validation checks only the pairing members, so a hand-built write stores it in the plain smallint columns; found by C1R2-06's reviewers on 2026-12-07
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Core/Stories/StoryValidations.cs
- added: 2026-12-07

### TA-0104 · bug · The Privacy settings offer a currently-reading toggle that governs nothing
- do: the Privacy settings form no longer offers `Show what I'm currently reading`, and ShowCurrentlyReading leaves PrivacySettingsDto, the settings read and save, and User.PrivacySettings, since no currently-reading list exists for it to govern; the profile stats' reading count stays under ShowUserStats, and every other privacy setting keeps its behaviour
- why: the toggle is shown, saved and reloaded but no read, page or endpoint consults it, and no currently-reading list exists, the spec naming only the setting and `.claude/rules/cross-cutting/product.md` keeping unfinished spec features unbuilt; found as C1R2-10 and seen on 2026-12-07, when TestUser's save of the unticked box stored `ShowCurrentlyReading: false` and an anonymous viewer's /user/1 read the same before and after, its `2 reading` count included
- code: TheCanalaveLibrary.SharedUI/Profiles/PrivacySettingsForm.razor, TheCanalaveLibrary.Core/Profiles/PrivacySettingsDto.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs, TheCanalaveLibrary.Core/Identity/User.cs
- added: 2026-12-07

### TA-0105 · bug · A story save with an overlay name or note past its bound answers 500
- do: the story create and update refuse, with a validation message naming the limit, a story character's or story tag's custom name longer than TagValidations.MaxCustomNameLength or nuance longer than TagValidations.MaxNuanceLength, as the editors' inputs already bound them, instead of letting the insert fail
- why: ServerStoryWriteService validates no overlay length, so a hand-built write past a bound reaches Postgres, fails with 22001 and answers a 500 with an Error log line; found by C1R2-11's reviewers and seen on 2026-12-07, when AuthorAlpha's PUT /api/stories/1 with a 129-char story tag custom name or a 2049-char nuance answered 500 while the same body within the bounds answered 204
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Core/Stories/StoryValidations.cs, TheCanalaveLibrary.Core/Tags/TagValidations.cs
- added: 2026-12-07

### TA-0106 · bug · The story page's related-stories filter vanishes when a choice empties both strips
- do: the story page's related-stories section keeps its `Filter these suggestions` control after a live filter change leaves Also Favorited and Also Recommended both empty, so the change can be undone in place, in both render modes; a story with nothing related on its first load still renders nothing
- why: RelatedStoriesSection's `@if (BothEmpty)` wraps the filter as well as the two strips, so a choice that empties both removes the control that made it until a reload brings back the defaults; found by C1R2-18's correctness reviewer, who saw it when TestUser on /story/1 ticked `Hide stories I've privately favorited` and the filter left the page
- code: TheCanalaveLibrary.SharedUI/Discovery/RelatedStoriesSection.razor
- added: 2026-12-08

### TA-0107 · bug · A refused second recommendation makes every later write of the circuit fail
- do: a recommendation submit refused because the user already holds one for the story leaves nothing pending in the write context, so the next write on the same circuit saves normally, and the refusal catches only a violation of the one-per-user index, matched by `DbErrors.IsViolationOf` on its SQL state and constraint name, as the other race backstops are
- why: ServerRecommendationWriteService's catch matches on the inner exception's message and never detaches the refused row, which stays Added in the circuit-scoped context; found by C1R2-19's fidelity reviewer and seen by its finisher on 2026-12-08, when AdminUser on a server-rendered /story/6 submitted a recommendation after one for the story had landed elsewhere, and the next click, Following, failed on `ix_recommendations_recommender_id_story_id` and saved no follow
- code: TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Server/Data/DbErrors.cs
- added: 2026-12-08

### TA-0108 · bug · The moderator stats series asked for a negative day count answers 500
- do: the site-stats series read takes a day count below 0 as 0 and answers an empty series, as it already does for 0, so no days value a moderator's request sends gives a negative LIMIT
- why: ServerSiteDailyStatReadService.GetSeriesAsync passes days to Take unguarded and Postgres refuses the negative LIMIT; found by C1R2-30's correctness reviewer and seen by its finisher on 2026-12-09, when ModUser's GET /api/site-daily-stats/series?days=-5 answered 500 and logged `2201W: LIMIT must not be negative`
- code: TheCanalaveLibrary.Server/Moderation/ServerSiteDailyStatReadService.cs
- added: 2026-12-09

### TA-0109 · polish · INotificationReadService's doc comment says the notification bell injects it
- do: the interface's doc comment says that components read notifications through INotificationWriteService, which inherits it, and that the WASM host registers only the write interface, as a plain rewrite under the comments rule
- why: the comment says the bell injects INotificationReadService directly, but NotificationBellInner injects INotificationWriteService, and since C1R2-33 the WASM host no longer registers the read interface, so a component written to the comment works on the circuit and throws on WASM; found by C1R2-33's lean reviewer and confirmed by its finisher on 2026-12-09, outside that item's file
- code: TheCanalaveLibrary.Core/Notifications/INotificationReadService.cs
- added: 2026-12-09

### TA-0110 · bug · Re-requesting a rejected link's verification puts it back in the moderator queue
- do: an author's verification request on a story link resets it to Unverified, clearing its earlier review, as the account tier's re-submit does, so the link appears in the moderator's pending link queue again
- why: RequestLinkVerificationAsync sets only the request date and clears the rejection reason, so a Rejected link stays Rejected, never reaches the queue (which lists only Unverified links) and loses the moderator's reason; found by C1R2-41's correctness reviewer on the running app and confirmed in the code by its finisher on 2026-12-09, outside that item's file
- code: TheCanalaveLibrary.Server/Stories/ServerExternalVerificationWriteService.cs
- added: 2026-12-09

### TA-0111 · bug · Fast typing on the circuit drops characters from text fields that echo their value back through @oninput
- do: every text field that sets `value` from a field and writes that field back in `@oninput` keeps every keystroke on the circuit, as the `@bind` fields with `@bind:event="oninput"` already do
- why: on the circuit each render sends the server's older value back into a field the user is still typing in; fast typing into /discover's search box kept `C typing test` of `Circuit mystery typing test`, and the Save dialog's Nickname saved `Cery` of `Circuit mystery`, while the compose Subject field (`@bind:event="oninput"`) kept every character; found by C1R2-42's correctness reviewer and confirmed by its finisher on 2026-12-09
- code: TheCanalaveLibrary.SharedUI/Discovery/ResultsFilterPanel.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionSaveDialogInner.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/Stories/StoryDeleteDialog.razor
- added: 2026-12-09

### TA-0112 · bug · A signed-in member without the role who moves in-app to a role-gated page gets the page instead of its not-authorized view
- do: a client-side move to a page whose `[Authorize(Roles = ...)]` the viewer's roles do not meet renders the router's not-authorized view, as a full load does, and the page's own reads never run for that viewer
- why: as AuthorAlpha on WASM, an in-app move to /news/4/edit ran SiteAnnouncementEditorPage despite its moderator-only attribute and the Client router's AuthorizeRouteView, and its read's 403 reached the error boundary; seen by C1R2-34's finisher on 2026-12-09, not queued by it (was C1R2-34)
- code: TheCanalaveLibrary.Client/Routes.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementEditorPage.razor
- added: 2026-12-09

### TA-0113 · bug · A session that has expired while the story editor loads shows the error boundary, not the session-expired message
- do: the story editor's load shows the session-expired message with its Sign in link when its read is refused for an expired session, as the site's write handlers do
- why: StoryEditorPage catches nothing around its edit read, so the read's SessionExpiredException reaches the error boundary; seen by C1R2-34's correctness reviewer and finisher on 2026-12-09, not queued by them (was C1R2-34)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor
- added: 2026-12-09

### TA-0114 · bug · A bulk chapter import leaves the story editor's Chapters and Story Arcs panels listing the chapters from before it
- do: after a bulk chapter import on the story editor commits, its Chapters panel and its Story Arcs panel's chapter preview list the imported drafts at once, without a reload, on the circuit and on WASM
- why: StoryChapterImport raises OnChaptersImported after its drafts are created, but StoryEditorPage never wires it and each panel loads its chapter list only at init or after its own writes; TA-0068 is the same two panels after a delete or reorder; found as C1R2-47 and seen on 2026-12-09 as AuthorAlpha on /story/2/edit, where an import's success message showed while both panels kept the old list on WASM and on the circuit, the database holding the new chapters (was C1R2-47)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterManagerPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor
- added: 2026-12-09

### TA-0115 · ruling · Component catch-alls log no unexpected fault, and some show fixed text over a refusal's own message
- do: where no narrower catch takes the exception, each of these handlers shows a typed user-facing refusal's own message, with the Sign in link when the session expired, and otherwise the generic message with its error id, and logs a fault that is not user-facing at Error with the ids it acted on: MessagesPage's reply, archived-list load, archive toggle and new conversation; ChapterList's mark-read and mark-all; GroupCreateEditPage's save; GroupFolderManagementPage's create, rename, delete, move and reload after a refusal; PollView's actions; ChapterManagerPanel's reorder and delete; SeriesCreateEditPage's member add, remove and reorder; MyAcknowledgmentsPage's create, accept and decline; MyStoryLineagesPage's create, approve, reject and reload after a refusal; StoryArcManagerPanel's save and delete
- why: these catch-alls log nothing, against logging.md's no-silent-catches rule, and MessagesPage's, ChapterList's and the two group pages' show fixed text in a plain InlineAlert, ChapterManagerPanel's and StoryArcManagerPanel's fixed text without the error id; found as C1R2-48 and seen on 2026-12-09 as TestUser on WASM /messages/1, where Archive after a sign-out in another tab answered 401 and showed `Failed to update this conversation. Please try again.` with no Sign in link; TA-0052 covers these pages' toast sites (was C1R2-48)
- code: TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Messaging/MessageThread.razor, TheCanalaveLibrary.SharedUI/Messaging/ComposeConversationModal.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterManagerPanel.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor
- source: .claude/rules/layers/error-handling.md
- added: 2026-12-09

### TA-0116 · ruling · A refused saved-selection, tag directory, tag dismissal or vouch removal action shows inline, never through the page's boundary
- do: each of these handlers shows a refusal inline beside its control, never through the page's error boundary: a typed user-facing refusal's own message, with the Sign in link when the session expired, and otherwise the generic message with its error id, a fault that is not user-facing logged at Error: the Save-current-selection dialog's save; the saved-selection flyout's opening and sort change, apply, delete, rename, overwrite tags and public toggle; TagDirectoryPage's editor save and delete; TagAdoptionDetailPage's dismiss and undismiss; ProfilePage's vouch removal; and on WASM the two owner reads of saved selections, the list and one selection's detail, throw the session-expired refusal on a 401, as the client's gated edit reads do
- why: the dialog's save and the flyout's rename, overwrite and toggle catch only SavedTagSelectionValidationException, TagDirectoryPage's two only TagValidationException, and the flyout's load, apply and delete, the dismiss toggle and the vouch removal nothing, while the error-handling ruling keeps boundaries for the unexpected and has a write handler show its refusal inline; the owner reads take the 401 untranslated through GetFromJsonAsync and GetNullableFromJsonAsync, as TA-0054 found for the mark reads; found as C1R2-49 and seen on 2026-12-09 as TestUser on WASM /discover, where the flyout's sort change after a sign-out in another tab answered 401, surfaced as an HttpRequestException and replaced the page with `Something went wrong displaying this page`; TA-0052 and TA-0066 cover the profile's copy toast and the adoptions page (was C1R2-49)
- code: TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionSaveDialogInner.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.Client/Tags/ClientSavedTagSelectionReadService.cs, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionDetailPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Following/VouchList.razor
- source: .claude/rules/layers/error-handling.md
- added: 2026-12-09

### TA-0117 · bug · Every badge icon the catalogue names is a file the app does not serve
- do: the app serves an icon at every badge's catalogue icon URL, so the profile header, every user card and the badge settings form show each displayed badge's icon
- why: the catalogue names icons/badges/beta.png, patron.png, recommender.png, architect.png and artist.png, the repo holds none of them, and every one answers 404; data-hide-on-error then hides the image, so the profile header shows no badges at all and a card shows only a bare count; seen on 2026-12-16 by C1R2-63's correctness reviewer and its finisher on /user/4, /story/5 and /discover/story/1
- code: TheCanalaveLibrary.Server/Data/Configurations/BadgeConfigurations.cs, TheCanalaveLibrary.SharedUI/Profiles/ProfileBanner.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor, TheCanalaveLibrary.SharedUI/Profiles/BadgeSettingsForm.razor
- added: 2026-12-16

### TA-0118 · polish · The site serves no favicon
- do: every page names a site icon the app serves, so a browser's request for it no longer answers 404
- why: App.razor's head links no icon and the app serves no /favicon.ico, so each first page load logs a 404 to the browser console and the tab shows the browser's blank icon; seen on 2026-12-16 by C1R2-63's finisher on every page it loaded
- code: TheCanalaveLibrary.Server/Components/App.razor
- added: 2026-12-16

### TA-0119 · bug · Five avatar images show a broken-image glyph when their file is missing
- do: the avatar images in UserCard, UserPicker's results, ModUsersPage's user header, ComposeConversationModal's picked recipient and ModSpotlightPage's grant recipient each fall back to the default avatar when their URL fails to load, as the other avatar images do through data-fallback-src
- why: the style ruling on out-of-band asset images has every avatar image handle a miss in markup, and these five carry src, alt and class only, so an uploaded avatar whose file is gone renders the browser's broken-image glyph; seen on 2026-12-16 by C1R2-68's fidelity reviewer in the diff and by its finisher on the running app, where each rendered with no data-fallback-src
- code: TheCanalaveLibrary.SharedUI/Users/UserCard.razor, TheCanalaveLibrary.SharedUI/Users/UserPicker.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor, TheCanalaveLibrary.SharedUI/Messaging/ComposeConversationModal.razor, TheCanalaveLibrary.SharedUI/Spotlight/ModSpotlightPage.razor
- added: 2026-12-16

### TA-0120 · bug · A list's owner with mature content off finds their own M entries hidden behind the mature line
- do: the owner of a custom list whose mature setting is off sees, on the list's page in both render modes, every entry the list's count includes as a story card, and no `mature story isn't shown` line for their own list; any other viewer's cards stay rating-filtered and keep the line
- why: the list's ids and count lift the rating filter for the owner, but CustomListPage hydrates the ids with GetListingsByIdsAsync, which applies it again, the re-filtering TA-0101 finds in five own-story lists, and GetListHiddenMatureAsync's gate lets the owner through though comments in it and in the page say it answers the owner []; seen on 2026-12-16 by C1R2-71's correctness reviewer and its finisher, when ReaderGamma's public list showed `3 stories`, two cards and `1 mature story isn't shown` over the circuit, and their private list `2 stories`, one card and the same line on WASM
- code: TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.Server/CustomLists/ServerCustomListReadService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- added: 2026-12-16
