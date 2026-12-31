# To do, agent: what Claude builds next

Claude, pending: work Claude can do entirely on its own.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

next id: TA-0641

## Entries

### TA-0001 · ruling · A group's member list is shown to anyone who can reach the group's page
- do: `GetMembersAsync` returns an existing group's roster to every viewer who can reach the group's page, an M-audience group's interstitial included, with no mature-content or reveal check; a group that does not exist still returns nothing
- why: the 2026-07-26 parent-visibility sweep gated the roster behind `GroupVisibilityGuard`, which Brian's ruling overturns
- code: TheCanalaveLibrary.Server/Groups/ServerGroupReadService.cs, TheCanalaveLibrary.Server/Groups/GroupVisibilityGuard.cs
- source: .claude/rules/features/groups.md
- added: 2026-11-30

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
- do: once a poll has a vote, the database refuses any change to its anonymity mode, so no write can put a name on a vote cast anonymously
- why: only `UpdatePollAsync`'s vote check freezes the mode, which holds as long as every vote and every edit locks the poll first, though the public voter list depends on it as the tallies depend on the vote mode the database already freezes (was roadmap row 24, tracker F21)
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

### TA-0018 · bug · An author can reach the delete of their own taken-down story
- do: an author reaches the delete-only editor of their own taken-down story from the site, without knowing its address
- why: the delete-only editor exists, but the Authored tab, the story page and the takedown notification all lead elsewhere, so the author's delete is unreachable once the story is taken down; the use pass of 2026-12-24 met it: for its moderator, looking as the author, two stories hidden from the report queue were gone from My Stories and from the profile's Stories without a word, their own page answered Page not found, and only the editor's address, typed in, said what had happened (was roadmap row 27, tracker F24)
- code: TheCanalaveLibrary.SharedUI/Stories, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- added: 2026-12-01

### TA-0021 · ruling · Long-form text has a length cap, so an unthrottled edit stays bounded
- do: a chapter's text, a comment, a private message and every other free-text body an edit can rewrite has a length cap, checked on create and on every edit and refused past it with a validation error naming the limit, so the edits `security.md` leaves unthrottled cost no more than a bounded create
- why: no text body has a cap, so an edit re-sanitizes and re-counts an unbounded body at a create's cost, and the rule makes the edit exemption void until the caps land (was worksheet D20)
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Comments, TheCanalaveLibrary.Server/Messaging, TheCanalaveLibrary.Server/BlogPosts, .claude/skills/canalave-conventions/security.md
- source: .claude/rules/layers/security.md
- added: 2026-12-01

### TA-0025 · feature · A read of the viewer's own data answers an anonymous caller with its empty state
- do: every read of the signed-in viewer's own data answers a caller with no signed-in viewer with its empty state (an empty list, nothing, or the defaults), never an exception; the settings, the new-message email preference, the discovery filter matrix and the two fanon adoption reads answer like the custom-list, saved-selection, spotlight and reveal reads already do
- why: the same anonymous call answers three ways today, an empty state, the 401 type, or for the fanon reads the signed-in-but-forbidden 403 type; the empty state is what most of them and their callers already use, and it never takes down an anonymous render (was worksheet D27, tracker H41 item 3)
- code: TheCanalaveLibrary.Server/Tags/ServerFanonReadService.cs, TheCanalaveLibrary.Server/Discovery/ServerDiscoveryFilterSettingsService.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs, TheCanalaveLibrary.Server/Messaging/ServerMessagingReadService.cs, .claude/skills/canalave-conventions/identity-and-authorization.md
- added: 2026-12-01

### TA-0026 · feature · Group names are unique regardless of case
- do: a group create or rename whose name differs from an existing group's only by letter case is refused with the name-taken message, and the database holds that uniqueness so two racing creates cannot both pass
- why: group names share one site-wide namespace and are compared byte for byte, so two groups can differ only by case, an opening for impersonation; a folder's name collides only within its group and stays as it is (was worksheet D29)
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

### TA-0033 · bug · Every notification points at the most specific entity of its event
- do: every notification type a producer mints names, as its related entity, the single most specific entity of its event, so its title and link resolve to that entity: the recommendation for the recommendation and Hidden Gem types, the comment for the comment and reply types, the lineage or external-link row for those types, and the poll for a poll update; a pairing with no key of its own, such as a lineage link, is given one; and one that announces a comment or a reply opens its page with that comment in view
- why: these types still name the story, the recommender, the comment's context or nothing, so their notifications cannot open what they announce, and the re-point is cheapest before live rows carry the old meanings; the use pass of 2026-12-24 met it: for its reader a click on `replied to your comment` went nowhere, in the bell and on /notifications, and for its visitor on a phone a new comment's opened the chapter at its top, sixty paragraphs above the comment (was tracker B23)
- code: TheCanalaveLibrary.Server/Notifications/ServerNotificationWriteService.cs, TheCanalaveLibrary.Server/Notifications/NotificationEnricher.cs, TheCanalaveLibrary.SharedUI/Notifications/NotificationPresenter.cs, TheCanalaveLibrary.Server/Data/Configurations/StoryConfigurations.cs, TheCanalaveLibrary.Server/Notifications/INotificationProducer.cs
- added: 2026-12-01

### TA-0034 · bug · An author can delete their own blog post from the site
- do: an author can delete their own blog post of every kind (profile, group, site announcement) from the site after a confirmation, and the account-deletion page names that delete among the content to delete first instead of saying blog posts can't be deleted
- why: the delete routes work but nothing on the site calls them, so an author cannot remove a post before deleting their account, which the deletion ruling requires so that anonymized content does not still identify its author; the use pass of 2026-12-24 met it for all three kinds: its author looked for it on a profile's and a group's post, its moderator on an announcement (was tracker B25)
- code: TheCanalaveLibrary.SharedUI/BlogPosts, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Identity/Pages/Manage/DeletePersonalData.razor, TheCanalaveLibrary.Tests.Integration/StaticSsrPageRenderTests.cs
- added: 2026-12-01

### TA-0035 · ruling · The reads the index matrix left unmeasured or unindexed are measured, and indexed where they scan
- do: every index the L6 cells claim is present in the live database's `pg_indexes`, and each of these reads is measured on a realistic seeded volume, private messages and reports included, and given the index its plan shows it lacks: the story-title search, a story's recommendations by status and author highlight, a member's own recommendations by status and date (their recommended and Hidden Gem stories, their Spotlight pick candidates, the tree search's recommender neighbours), a member's inbox by archive state, an author's series by date, the blog-post, group and profile comment listings, an author's and a group's blog-post listings, the group listing under the audience filter, a group's members by join date, a group's folder tree by sort order, a series' stories in order, a story's incoming lineage links by status, a member's unread-notification count, the chapter reads, a story's favoriters and the profile-blog publish fan-out's reads of a story's followers, favoriters and read-it-later readers, and the report reads the three moderation indexes serve
- why: these cells were marked verified on a design or by analogy with a measured sibling, or their missing or mis-ordered index was found on paper only, and no live `pg_indexes` check has run since six declared indexes were found collapsed to one, while the standing rule settles an index only by measurement (was tracker C1, tracker C2, tracker C3, tracker C4, tracker C5, tracker C6, worksheet D32, WU-0003 Parked)
- code: TheCanalaveLibrary.Server/Data/Configurations, TheCanalaveLibrary.SeedTool, TheCanalaveLibrary.PerfBaseline
- source: .claude/rules/layers/data-model.md
- added: 2026-12-01

### TA-0036 · bug · A chapter's first publication moves its story's Updated date
- do: publishing a chapter for the first time stamps its story's Updated date, and republishing a chapter that was unpublished leaves the date where it is
- why: the date moves only on a story-details edit, so the story page's Updated line and the exports ignore new chapters, the commonest reason a story changes; first publication alone, since republication is not a publication event (was tracker D7)
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor
- added: 2026-12-01

### TA-0044 · feature · A user's saved tag selections have a count cap
- do: a create or copy of a saved tag selection that would take its owner past a per-user count of selections is refused with a validation error naming the limit
- why: saved selections spend no throttle bucket, the surface being covered by the per-selection entry cap instead, so nothing bounds how many a user saves; a count cap like custom lists' bounds them without the bucket that classification declined (was tracker D17)
- code: TheCanalaveLibrary.Server/Tags/ServerSavedTagSelectionWriteService.cs, TheCanalaveLibrary.Core/Tags/SavedTagSelectionValidations.cs, .claude/skills/canalave-conventions/security.md
- added: 2026-12-01

### TA-0049 · ruling · A story no longer rejected keeps no stale rejection reason in its takedown columns
- do: once a rejected story leaves `Rejected`, its takedown reason and date hold no rejection's reason or date, while the rejection's reason and date survive in the moderation history, recorded the way a moderator's action on a user who was never reported is; the author's editor still shows the reason while the story is `Rejected`
- why: a rejection writes its reason and date into the takedown columns and nothing clears them, the stale pseudo-history the current-state rule forbids, while clearing them alone would lose the reason's only record (was tracker D6)
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Core/Stories/Story.cs
- source: .claude/rules/features/moderation.md
- added: 2026-12-01

### TA-0055 · bug · Dialogs, menus and the typeahead work from the keyboard and announce their state
- do: every modal dialog holds keyboard focus inside itself while open, its rich-text editor included, returns focus to the control that opened it when it closes, closes on Escape ahead of any flyout behind it, and only then is announced as modal, while every flyout still closes as it does today; the typeahead is announced as a combobox with its list and options; every toggle and disclosure button announces its pressed or expanded state as true or false; a comment's edited date reaches keyboard and screen-reader users, not only a hover title; a keyboard-only pass reaches every control in order, the comment edit form's spoiler checkbox right after the editor; and an axe scan of the sign-in and register pages finds no violation
- why: the shared modal deliberately has no focus trap or modal flag yet, the typeahead has no combobox roles, and buttons bound to a bool render their pressed or expanded state as an empty or missing attribute, so keyboard and screen-reader users lose their place in dialogs and hear no toggle state; the sign-in pages went unscanned while they answered 500; the use pass of 2026-12-24 met it: in the editor's Preview and in the deletes of a comment and a chapter its author's focus stayed on the button behind the dialog and Escape did nothing, as for the visitor on a phone in the new message's dialog (was tracker F6b, tracker H16, workplan Planned: WU-A11y-Keyboard)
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

### TA-0060 · feature · A report on content its author deletes is closed, not left open
- do: an author's own delete of reported content (a comment, a recommendation, a blog post with its comments, a chapter's comments, a story with its chapters' comments) and the moderation hard delete's removal of the comments under what it deletes close every open or claimed report on what they destroy, in the delete's own transaction, the way the account deletion closes the reports on what it destroys
- why: only the account deletion closes such reports, so every other delete leaves them open, dropped from the queue and never resolvable; closing them as the account deletion does keeps one rule for every destroyed target (was tracker F13)
- code: TheCanalaveLibrary.Server/Moderation/ReportLedger.cs, TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs
- added: 2026-12-01

### TA-0062 · ruling · A recommender can erase a recommendation the story's author removed
- do: a recommender can delete their own recommendation that the story's author removed: its text is erased so nothing they wrote survives, while the row stays so the author's block on a new recommendation still holds; the account-deletion page offers that delete instead of saying such a recommendation is kept
- why: the delete refuses a removed recommendation, so its text outlives an account deletion though authors must be able to delete their own content first; erasing the text and keeping the row honours that and the removed recommendation's occupied slot alike (was tracker F20)
- code: TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.Server/Identity/Pages/Manage/DeletePersonalData.razor, .claude/skills/canalave-conventions/cross-cutting.md
- source: .claude/rules/features/account-deletion.md
- added: 2026-12-01

### TA-0063 · ruling · Two-factor sign-in and passkeys work end to end
- do: a member can turn on two-factor sign-in with an authenticator app, sign in with its code and with a recovery code, reset and turn it off, and add, rename and remove a passkey and sign in with it, each flow driven end to end on the running site
- why: the identity ruling keeps these flows because Brian intends to support them, yet tests run only some of them to their end, the sign-ins with a code, a recovery code and a passkey among them, so keeping the rest rests on the code looking intact; neither needs an outside provider (was tracker H9, MA-610)
- code: TheCanalaveLibrary.Server/Identity/Pages, TheCanalaveLibrary.Server/Identity/CanalaveSignInManager.cs, TheCanalaveLibrary.Server/Identity/IdentityComponentsEndpointRouteBuilderExtensions.cs
- source: .claude/rules/features/identity.md
- added: 2026-12-01

### TA-0064 · bug · The moderation pages name a submission's status, a report's status and kind, and a reported comment in plain words
- do: a story submission's card names the status it publishes as in the words the author's lifecycle panel uses; a report's status and the kind of thing it is about read as words in the report queue and in a user's moderation history, and its status on the user look-up too; and a reported comment's label in the queue and that history reads as its text, never its stored markup, with no tag cut in half
- why: the card and the reports' tables print the enums' raw names (`InProgress`, `ResolvedActionTaken`, `BlogPost`), and the comment label is cut from the stored HTML at 80 characters, so moderators read `<p>…</p>` and a cut can split a tag; the use pass of 2026-12-24 met it: its moderator read a reported comment as its markup in the queue; what else the queue leaves out is TA-0420's; the report's status seen by TA-0423's builder on 2026-12-30, its kind by that item's finisher's reading (was tracker H15 item 1, tracker H20 item 1)
- code: TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryDisplayFormat.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationReadService.cs
- added: 2026-12-01

### TA-0067 · ruling · A freshly seeded development database's user stats match its content
- do: the development seed's user stats, follower and followed counts included, equal what the nightly recompute derives from the seeded rows, and a recompute run straight after a reset corrects nothing
- why: the seed hand-sets approximate counters while its class doc promises counters matching the content, so a fresh workbench shows wrong profile stats until the first nightly pass and an unfollow can drive a seeded follower count to −1, misleading any browser check of a counter; the use pass of 2026-12-24 met it: its newcomer read `0 recs given` over a tab that lists one, and `0 words` over a story of 36 (was tracker H18, tracker H24)
- code: TheCanalaveLibrary.Server/Data/DataSeeder.cs, TheCanalaveLibrary.Server/Profiles/UserStatRecalculator.cs
- source: .claude/rules/layers/services.md
- added: 2026-12-01

### TA-0073 · polish · The story editor's cover control reports each outcome where the author is looking
- do: a refused cover file's message shows beside the cover picker, removing a cover never reads `Uploading…`, the picker clears its file name after a refusal or a removal, and a status change clears an earlier cover refusal from the form
- why: the refusal renders in the form's one alert above the Title field, out of view of the picker, one busy flag labels both upload and removal, nothing resets the file input, and a status transition leaves the form's error list as it was (was tracker H32)
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor
- added: 2026-12-01

### TA-0094 · polish · App.razor's comment says the app outside the Identity pages is InteractiveServer
- do: the comment on App.razor's HttpContext parameter says that pages other than the Identity pages render InteractiveAuto, which is the mode PageRenderMode returns, as a plain rewrite under the comments rule
- why: the comment predates the Global Flip and still names InteractiveServer; C1R1-44's fidelity review found it and its finisher confirmed it on 2026-12-06, outside that item's client files
- code: TheCanalaveLibrary.Server/Components/App.razor
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-06

### TA-0102 · bug · A moderator can hard-delete illegal content from the report queue
- do: the report queue's action panel offers, for a Story, Comment, BlogPost or Recommendation target, a separate illegal-content removal beside Hide content that resolves the report with ResolveWithRemovalAsync's hard delete after a confirmation that it cannot be undone, in both render modes; Hide content stays the default soft takedown, and a User or Message target gets no such control, a message's removal already being a delete
- why: the hard delete is built through the service, the endpoint's hardDelete parameter and the WASM client, but ModReportsPage's removal always calls ResolveWithRemovalAsync without it, so a moderator reaches the ruling's illegal-content path only with a hand-built POST; found as C1R2-01 and seen on 2026-12-07, when AdminUser's action panel on /mod/reports for a story report offered only No action, Hide content, Warn user, Suspend user, Ban user and Cancel
- code: TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor
- added: 2026-12-07

### TA-0109 · polish · INotificationReadService's doc comment says the notification bell injects it
- do: the interface's doc comment says that components read notifications through INotificationWriteService, which inherits it, and that the WASM host registers only the write interface, as a plain rewrite under the comments rule
- why: the comment says the bell injects INotificationReadService directly, but NotificationBellInner injects INotificationWriteService, and since C1R2-33 the WASM host no longer registers the read interface, so a component written to the comment works on the circuit and throws on WASM; found by C1R2-33's lean reviewer and confirmed by its finisher on 2026-12-09, outside that item's file
- code: TheCanalaveLibrary.Core/Notifications/INotificationReadService.cs
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-09

### TA-0118 · polish · The site serves no favicon
- do: every page names a site icon the app serves, so a browser's request for it no longer answers 404
- why: App.razor's head links no icon and the app serves no /favicon.ico, so each first page load logs a 404 to the browser console and the tab shows the browser's blank icon; seen on 2026-12-16 by C1R2-63's finisher on every page it loaded
- code: TheCanalaveLibrary.Server/Components/App.razor
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-16

### TA-0125 · polish · Component parameters given a bare field or property name carry the @ prefix
- do: every component parameter whose value is a field or property name is written `@`-prefixed, whatever the parameter's type, as the components rule on string parameters asks
- why: the bare form is an expression only on a non-string parameter, and many SharedUI attributes still use it, StoryEditorPage's `ShowSignIn="_lifecycleErrorIsSessionExpired"` and `ShowSignIn="_deleteErrorIsSessionExpired"` among them (the rule's sweep, `[A-Z]\w*="_\w+"` over the .razor files less its `@bind-` hits, lists them); seen in TA-0113's correctness review and confirmed by its finisher on 2026-12-17
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryDeleteDialog.razor
- added: 2026-12-17

### TA-0165 · bug · A save on /settings shows its result at the top of the page, out of sight of the section saved
- do: on /settings a save's success or refusal message shows beside the section it belongs to, in view from the button that was clicked; a refused discovery toggle's message stays beside its row
- why: the page has one banner under its heading, against InlineAlert's rule that feedback sits next to what it is about, so from the privacy section down a refused save looks like nothing happened; seen by TA-0155's builder on 2026-12-21, the banner 3,080 pixels above the clicked control; the use pass of 2026-12-24 met it: its newcomer, its moderator and its visitor on a phone each took a press for having done nothing, on the reader, author, appearance, profile, picture, outside account and discovery sections, for a save accepted as for one refused
- code: TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor
- added: 2026-12-21

### TA-0167 · polish · The accepted risk on ImageSharp 3.1.12 counts five advisories, and the scan lists a sixth
- do: security.md, the Server csproj's comment and TO-0006's meanwhile line state the accepted risk for every advisory the scan lists on ImageSharp 3.1.12, GHSA-v76p-62qx-wwq2 included, with no count that goes stale
- why: GitHub reviewed GHSA-v76p-62qx-wwq2 on 2026-10-26, after the 2026-10-12 assessment; its fault is in decoding a tiled fax TIFF and ImageUploadProcessor configures no TIFF decoder, so by reading the risk stands and only the record is short; seen in the build's NU1903 warnings by TA-0158's finisher on 2026-12-22
- code: .claude/skills/canalave-conventions/security.md, TheCanalaveLibrary.Server/TheCanalaveLibrary.Server.csproj, TheCanalaveLibrary.Server/Images/ImageUploadProcessor.cs, TODO-OWNER.md
- added: 2026-12-22

### TA-0176 · polish · A write that succeeds after its commit's answer was lost still writes an Error line
- do: a commit whose connection dropped writes no `Error` line of EF's own: a write that then answers success leaves at most a `Warning`, and one that fails is logged at `Error` once, by whatever catches it
- why: `OnConfiguring` lowers EF's failed-command and failed-save lines but not `RelationalEventId.TransactionError`, so logging.md's level table and its one-log rule are both broken; TA-0168's correctness reviewer saw 28 such lines for 27 writes that succeeded and one that failed, on 2026-12-22
- code: TheCanalaveLibrary.Server/Data/ApplicationDbContext.cs, .claude/skills/canalave-conventions/logging.md
- added: 2026-12-22

### TA-0208 · polish · The AppHost pulls in a YamlDotNet release with a known high-severity advisory
- do: the AppHost resolves YamlDotNet 18.1.2 or newer, through an Aspire release that brings it or through a pin whose csproj comment says why it exists, so the build and the package scan list no advisory on it
- why: GHSA-r5w3-c3gf-w53h, published 2026-12-02 and fixed in 18.1.2, lets a crafted YAML document crash the process that reads it; 18.1.0 comes in through Aspire.Hosting 13.6.5 and its KubernetesClient, only in the AppHost, which no deploy runs today; whether anything there reads YAML from outside was not checked; seen in the build's NU1903 warnings by the lander of TA-0201 and TA-0179 on 2026-12-22
- code: AppHost/AppHost.csproj
- added: 2026-12-22

### TA-0226 · polish · Some comments say what the code no longer does
- do: the comment above the long description's sanitizing in `StoreNewStoryAsync` no longer names `ServerSeriesWriteService` and `Series.Description` as following the same rule; and the summaries of `IUserSettingsService` name the KeyNotFoundException its methods throw for an account that is gone; and the comments of `EditorFormViewModel.ServerValidationErrors` and `ChapterEditorViewModel` allow for the chapter editor, which appends to that list for a refusal that stays; and the class comment of `AccountChangePlaceTests` says that its scan does not see a set-based delete, or the scan sees one; and the comments of `StoryDetailsDTO`, `StoryExternalLink` and the link's status in `ModelEnums.cs` no longer say that the story's page shows a checkmark for a verified link, which it leaves out on purpose
- why: TA-0178 made a series' description plain text, never sanitized, and left this comment because TA-0183, built beside it, changes the same file; TA-0213 brought the exception and left the summaries; TA-0319 made the chapter editor append, found by its second look on 2026-12-24; the last by the second looks of launch 57 on 2026-12-26; the checkmark by TA-0433's on 2026-12-30
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Core/Profiles/IUserSettingsService.cs, TheCanalaveLibrary.Tests.Unit/AccountChangePlaceTests.cs, TheCanalaveLibrary.Core/Stories/StoryDetailsDTO.cs, TheCanalaveLibrary.Core/Stories/StoryExternalLink.cs, TheCanalaveLibrary.Core/Lookups/ModelEnums.cs
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-22

### TA-0228 · polish · A line break typed in a plain text box is shown as a space
- do: a line break typed in a poll's or a saved tag selection's description, a revision request's note, a report's notes or a moderator's reason shows as a line break wherever the text is shown whole, as in a group's and a series' description
- why: each is typed in a multi-line box and printed where the browser runs lines together; found by TA-0178's builder and reviewers on 2026-12-22, by reading
- code: TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor, TheCanalaveLibrary.SharedUI/Discovery/SelectionPermalinkBanner.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationCard.razor, TheCanalaveLibrary.SharedUI/Bookshelves/BookshelvesPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryLifecyclePanel.razor, TheCanalaveLibrary.SharedUI/Profiles/ExternalAccountsSettingsForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor
- added: 2026-12-22

### TA-0230 · bug · Nothing on the site links to a member's account pages
- do: a signed-in member reaches the account pages at /Account/Manage (profile, email, password, two-factor, passkeys, personal data and deleting the account) by a link in the user menu or on /settings
- why: outside those pages nothing links to them, so a member who does not know the address cannot change a password or delete the account; seen by TA-0184's correctness reviewer in the browser on 2026-12-22, the missing link confirmed by its finisher's search; the use pass of 2026-12-24 met it: its newcomer and its visitor on a phone looked for all of it and found only the address typed in
- code: TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-22

### TA-0232 · bug · A moderator without a mouse cannot edit or delete a tag
- do: each tag's Edit and Delete buttons on /tags are reached and used from the keyboard and on a touch screen, not only while a mouse is over the row
- why: both are `display: none` until the row is hovered, in a style that applies only where the device can hover, so the Tab key skips them and a touch never shows them; TA-0188's builder found the buttons not visible without the mouse in the browser on 2026-12-22, the keyboard and touch by reading; the use pass of 2026-12-24 met it: its moderator, in a browser that reports no hover as a tablet does, could reach neither button
- code: TheCanalaveLibrary.SharedUI/Tags/TagDirectorySection.razor
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-22

### TA-0233 · bug · The tag form's sprite example gives a name that finds no sprite
- do: the example under Sprite Identifier in the tag form is one that works when followed: the sprite's name with no file ending
- why: the hint says `bulbasaur.png`, while the site adds the ending itself, so an identifier typed that way asks for `lucas.png.png` and shows the unknown sprite; seen by TA-0188's builder in the browser on 2026-12-22, the requests answering 404; the use pass of 2026-12-24 met it: its moderator typed `bulbasaur.png` as told and was refused
- code: TheCanalaveLibrary.SharedUI/Tags/TagEditorForm.razor
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-22

### TA-0250 · polish · Menus and toggles do not tell a screen reader whether they are open or on
- do: every `aria-expanded` and `aria-pressed` reads `true` or `false`, never nothing or an empty value, and `scripts/check-a11y.ps1` refuses one bound to a bare bool; and the two pairs of buttons over the notifications page, `By date` or `By category` and `Newest first` or `Oldest unread first`, say by `aria-pressed` which one is chosen, each list in a card's Add to list whether it holds the story, and a notification says in words, for a screen reader alone, that it is unread
- why: Blazor drops an attribute whose value is `false` and writes `true` as an empty one, as layer4-style.md says, yet the bell, the user and create menus, the card menus, the chapter list's arcs, the import, Add to list, Follow, the likes and the story buttons bind a bool; found by TA-0203's finisher on 2026-12-22, whose test of the closed bell met no `aria-expanded`, the others by a search; the notifications page shows its choice by colour alone, seen by TA-0318's second look on 2026-12-24; the use pass of 2026-12-24 met it: its newcomer and its reader found the marks of a story's page and card with no state in the accessibility tree; Add to list, whose tick its `aria-label` hides, by TA-0059's second look and a notification's dot and shade by reading, both that day
- code: TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationItem.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/Following/FollowButton.razor, TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor, TheCanalaveLibrary.SharedUI/Layout/CreateMenu.razor, TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationCard.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor, TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionButton.razor
- added: 2026-12-22

### TA-0262 · polish · A button pressed with the keyboard loses the focus while its save is sent
- do: a button or menu that is disabled while its own save is on its way keeps the keyboard's focus, or has it back once the answer is there
- why: a browser takes the focus from a control as it is disabled and does not give it back, so a keyboard user starts again from the top of the page after every such press; seen by TA-0203's correctness reviewer in WebAssembly on 2026-12-22 on a story's `Mark all read`, and buttons across the site are disabled the same way
- added: 2026-12-22

### TA-0270 · bug · A page still says that the session has ended after the reader has signed in again
- do: once an action has been accepted, a message about something that could not be read again keeps only the word that it is out of date, not that the session has ended nor the Sign in link
- why: the message is kept whole until what it is about has been read again; seen by TA-0198's second look on 2026-12-22 in WebAssembly on a story's recommendations, with the read answered 401 and a like accepted after it; the comments and the other places that commit corrected by reading; `PageLoader` keeps the message for every page that reads through it, since TA-0318 the recommendations too, so it is the same wherever such a page accepts an action that reads nothing again: a notification marked read, which TA-0318's fidelity reviewer found by reading on 2026-12-24, a list's new name or visibility and a series' stories put in another order, by the reading of its finisher, and another section's save on /settings, a cover or a status change in the story editor and a selection copied from a profile, by the reading of TA-0319's builder on 2026-12-24
- code: TheCanalaveLibrary.SharedUI/Loading/PageLoader.cs, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor
- added: 2026-12-23

### TA-0277 · polish · Integration tests that post to the account pages fail when run close together
- do: each Integration test that posts to an account page posts from an address of its own, as `RefusedAccountChangeTests` does, so no choice or order of the classes makes one fail
- why: the test host gives every request one address, and the server refuses its eleventh account form within a minute with a 429; seen by TA-0219's finisher on 2026-12-23, where the sign-in, emailed-link, content-gate, account and passkey classes run together failed `AccountProfilePageTests`, which passes with fewer of them; the full run has held only because other classes come between
- code: TheCanalaveLibrary.Tests.Integration/AccountProfilePageTests.cs, TheCanalaveLibrary.Tests.Integration/SignInReturnUrlTests.cs
- added: 2026-12-23

### TA-0281 · bug · The list of tag adoptions counts a story once for each name in it
- do: the number of stories that use a name, beside each tag on the tag adoptions page, counts a story once however many of its characters or tags would take that tag
- why: the page writes `stories use this name` over a count of rows, so a story with two linked names counts twice; seen by TA-0220's builder on 2026-12-23 on the running app, where five rows of three stories showed `5 stories use this name`
- code: TheCanalaveLibrary.Server/Tags/ServerFanonReadService.cs, TheCanalaveLibrary.Core/Tags/FanonDtos.cs, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionsPage.razor
- added: 2026-12-23

### TA-0284 · bug · An invisible text-direction mark pasted with a web address makes the link lead nowhere
- do: the text-direction marks (U+061C, U+200E, U+200F, U+202A to U+202E, U+2066 to U+2069) are left out of what is checked and stored in a story's external link, an outside account's profile address and the address a link in rich text leads to, one typed in the link box with no scheme included, so that an address copied with one leads where it reads, and so are the other invisible characters that come along with a copied address (U+200B, U+200C, U+200D, U+2060, U+FEFF), but for U+200C and U+200D inside a site's name of a script that uses them; an address whose site name has nothing visible before its ending, such as `https://.com/`, is refused; this holds for an address whichever way other text treats the marks; and a story's new external link typed with such a character offers `Request verification` once the form's save or a submit has stored it, as any other new link does
- why: an address copied from another program can carry such a mark unseen, and the framework's parse drops one beside a site's name while the browser does not; a story's external link, since TA-0227, and an outside account's profile address, since TA-0381, are checked and stored without U+202A to U+202E and U+2066 to U+2069, but the other characters are still stored in both; seen by TA-0225's builder on 2026-12-23 on the running app, where Chrome refused to parse an address with U+200E after the site's name; one at the end of a path is sent to the other site as part of the path; in rich text, which keeps its marks, the save reads only how an address begins, so TA-0225's correctness reviewer saw `https://` then U+202E then `example.com/a` stored in a long description and its link on /story/1 lead nowhere, and one before `https://` has the link left out by the save without a word, seen by TA-0225's finisher in a throwaway program, as has one before or right after the site's name of an address typed in the link box with no scheme, which the mark keeps from being completed with `https://`, seen by TA-0359's reviewers on 2026-12-28, the first in WebAssembly, the second in the pattern run alone; the other characters seen by its second look on the running app, where `https://example.com` with U+200C after it was stored and the browser refuses it; the story's form keeps the address as it was typed and looks for its link among the stored ones by that, so one the save has cleaned gets no id and offers no review until the page is loaded anew, in WebAssembly from before and in server mode since TA-0445, found by reading by that item's correctness reviewer on 2026-12-24, and after the form's own save since TA-0425, whose save no longer loads the page anew, seen by its correctness reviewer in WebAssembly on 2026-12-27 with U+202A before the address; since TA-0398, which has an address be on its platform's own site, one on that site with U+200C or U+200D beside the site's name is refused as on another site, though it reads as the right one, where before it was stored and led nowhere, found by its finisher in a throwaway program
- code: TheCanalaveLibrary.Core/Http/SafeUri.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerExternalVerificationWriteService.cs, TheCanalaveLibrary.Server/RichText/ServerHtmlSanitizationService.cs, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js
- added: 2026-12-23

### TA-0293 · polish · The web address box of an Also posted on row has no name for a screen reader
- do: the web address box of each `Also posted on` row in the story form has a label of its own, as the matching boxes on /settings have
- why: it is named by its placeholder alone, `https://…`, while the select and the button beside it have names; seen by TA-0225's second look on 2026-12-23 in the accessibility tree of /story/1/edit
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-23

### TA-0294 · bug · A file picker stays dead, or a picked file leaves the page on Uploading or Importing, where the browser never answers
- do: where a circuit loses a file picker's call to the browser, as when the connection drops with it on its way, the picker works once the browser answers again, and the read of a picked file ends as a failure within about a minute, says so and lets the file be picked again; this holds for the profile picture, a story's cover, a chapter's import and the three pickers of the story import; a slow upload that goes on receiving is not cut off by it; the tests lose the call by one that never completes, as `CircuitJSRuntime` does
- why: Blazor's `InputFile` asks the browser once, at its first render, to listen for a pick, so where that call is lost every later pick does nothing, without a word, for the whole visit; seen by TA-0289's correctness reviewer on 2026-12-23 in server mode, where `Import from file…` in a chapter's editor took two picks and showed nothing, the second 66 seconds after the first call was lost; and `IBrowserFile.OpenReadStream` asks for the file with a CancellationToken, which switches the circuit's one-minute limit off, so a lost request never ends, while the parts of the file that follow have a limit of their own, by reading the framework's `BrowserFileStream`, not driven; the last places of TA-0289's mistake, left out of it for its number of files
- code: TheCanalaveLibrary.SharedUI/Import/ChapterFileImport.razor, TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfileSettingsForm.razor, TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/BrowserCalls/BrowserCalls.cs, TheCanalaveLibrary.Tests.RazorComponents/CircuitJSRuntime.cs
- added: 2026-12-23

### TA-0295 · bug · A create form whose page change is lost waits without a word that the thing was stored
- do: once a create is stored, and until the browser follows the move to what was created, the page says that the thing was created and links to it; this holds for a chapter, a story, a profile post, a group post, a site announcement, a group and a series
- why: `NavigateTo` returns before the browser has answered, so where a circuit loses that call the form stays on `Saving…`, or a chapter's on its own label, with its button disabled, and nothing says that the thing was stored; after a minute the framework ends the circuit, and only then does the page say something; the lost call seen by TA-0289's correctness reviewer on 2026-12-23 in server mode at /story/10/chapter/new, where the form was given back at once and a second press stored the chapter again; that the form now stays disabled is TA-0243's of 2026-12-24, by reading
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupBlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor
- added: 2026-12-23

### TA-0297 · bug · A name made of nothing but invisible characters is accepted
- do: a required name, title, reason or other plain text with nothing visible in it, such as one of zero-width spaces (U+200B) or of right-to-left marks (U+200F) alone, is refused as an empty one is, on the circuit and over HTTP alike
- why: the checks for an empty text ask only whether it is white space, which .NET does not count these characters as, so a group, a story or a tag is stored with a name nobody sees and a link nobody can find; the null character and the marks TA-0227 leaves out are refused already; found by TA-0227's builder on 2026-12-23, by reading
- code: TheCanalaveLibrary.Server/Data/PlainText.cs, TheCanalaveLibrary.Server/Identity/Pages/Manage/RenamePasskey.razor, TheCanalaveLibrary.Core/Groups/CreateGroupDto.cs, TheCanalaveLibrary.Core/Groups/GroupFolderValidations.cs, TheCanalaveLibrary.Core/Series/CreateSeriesDto.cs, TheCanalaveLibrary.Core/Stories/StoryValidations.cs, TheCanalaveLibrary.Core/Tags/TagValidations.cs, TheCanalaveLibrary.Core/Tags/SavedTagSelectionValidations.cs, TheCanalaveLibrary.Core/CustomLists/CustomListValidations.cs, TheCanalaveLibrary.Core/BlogPosts/BlogPostValidations.cs, TheCanalaveLibrary.Core/BlogPosts/PollEditDto.cs, TheCanalaveLibrary.Core/Messaging/MessagingValidations.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerExternalVerificationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryArcWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs
- added: 2026-12-23

### TA-0298 · bug · A name pasted with an invisible direction mark finds nobody and nothing
- do: a username typed as a message's recipient, and the term of the search for a member, a story's title, a tag or a custom name, find what they would without the marks TA-0227 leaves out of stored text (U+202A to U+202E, U+2066 to U+2069); and on /settings an outside account's address and handle typed with such marks are known for the ones already stored, so a second Request review sends nothing
- why: such a mark comes along unseen with a copied name, and no stored name holds one, so the lookup matches nothing and the page says there is no such member or result; the null character is left out of a lookup already; found by TA-0227's finisher on 2026-12-23, by reading; the outside account's by TA-0381's second look in WebAssembly on 2026-12-24, where `IsPendingOrVerified` compared the text as typed with the cleaned one, which DF-0047 rules out, and the repeat put the account last in the moderators' queue
- code: TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor, TheCanalaveLibrary.Server/Messaging/ServerMessagingReadService.cs, TheCanalaveLibrary.Server/Profiles/ServerUserProfileReadService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Server/Tags/ServerTagReadService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonReadService.cs
- added: 2026-12-23

### TA-0299 · bug · Granting a spotlight slot as a donation answers an internal error
- do: a moderator's grant with the donation source, which nothing pays for yet, is refused with a 400 that says so, and logs no error; the refusal stays in the allocator, where the payment pipeline will later take its place
- why: the allocator throws NotSupportedException for it, which the endpoint answers with a 500 and an Error line, and nothing is stored; the grant form offers no source, so only a hand-made request meets it; seen by TA-0205's correctness reviewer on 2026-12-23 on the running app
- code: TheCanalaveLibrary.Server/Spotlight/ServerSpotlightSlotAllocator.cs, TheCanalaveLibrary.Core/Spotlight/ISpotlightSlotAllocator.cs, TheCanalaveLibrary.Server/Http/EndpointHelpers.cs, TheCanalaveLibrary.Tests.Integration/SpotlightServiceTests.cs, .claude/skills/canalave-conventions/layer5-wasm.md
- added: 2026-12-23

### TA-0301 · polish · A failed page turn of the notifications, or a failed Remove on a list's page, says so out of sight above the rows
- do: on /notifications a page turn that fails says so at the pager, and a notification whose mark as read fails says so at its row; on a list's page a story's Remove that fails says so at its card; each in view from what was pressed
- why: each page has one message place above its rows, up to 20 of them, so from the lower rows down a failed press looks like nothing happened, as TA-0165 says of /settings; by reading, by TA-0259's finisher on 2026-12-23, after its correctness reviewer saw the same of a list's page turn, whose message was 4,300 pixels above the pager
- code: TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor
- added: 2026-12-23

### TA-0302 · bug · A moderator cannot take back the link of a custom name to a tag
- do: a moderator removes the link of a custom name on the fanon page where it was made; from then on no author is offered that tag for that name, the name can be linked to another tag, and the link no longer keeps its two tags from being deleted or given another type; what authors have already adopted stays as it is; an adoption running at that moment still finds the tag at its type, which today only the stored link assures (DF-0042)
- why: a link made to the wrong tag stands for good, since nothing on the site removes one: its authors go on being offered the wrong tag, and the delete and the change of type of both tags are refused over a use the moderator cannot clear; found by TA-0215's correctness and fidelity reviewers on 2026-12-23 and confirmed by its finisher, both by reading
- code: TheCanalaveLibrary.Core/Tags/IFanonWriteService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, TheCanalaveLibrary.Server/Tags/FanonEndpoints.cs, TheCanalaveLibrary.Client/Tags/ClientFanonWriteService.cs, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor
- added: 2026-12-23

### TA-0304 · bug · A save made from a card is told to no one when it is refused after the card, or its menu, has gone
- do: a save whose own component is taken off a page that stays is told when it is refused, saying what was not saved and why, as a closed dialog's refusal is: a tick or a new list in a story card's Add to list once the card's menu is closed; a story button, whose save is sent two seconds after the click or as the card goes, and a recommendation card's Read It Later, once Deep Dive's panel is closed or open for another node, and once Explore shows another node, toggle or filter; a follow or a vouch once the profile shows another tab; a card that goes with a page turn or a new search is a page that shows something else, whose refusal is logged alone; and a refusal shown on a fanon group's row while a slower search is still being read stays told once that search has taken the row away
- why: each of these components shows its own message, so a refusal answered once it is gone is written into nothing and the user goes on as if it had been saved, and of all but a story button sent as its card goes not even the log keeps a typed one; seen in WebAssembly by TA-0247's correctness reviewer on 2026-12-23 for a list deleted elsewhere on /discover and for Read It Later pressed in Deep Dive 200 ms before its panel was closed, the others by its and the finisher's reading, but for the fanon group's, whose alert TA-0247's second look saw go after two seconds, with no notice after it; TA-0247 corrected the dialogs and panels whose page holds the message, while these need a place that outlasts the component that saves, over about ten product files
- code: TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenu.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor, TheCanalaveLibrary.SharedUI/Recommendations/ReadItLaterRecommendationCard.razor, TheCanalaveLibrary.SharedUI/Discovery/DeepDiveTab.razor, TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor, TheCanalaveLibrary.SharedUI/Following/FollowButton.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfileBanner.razor, TheCanalaveLibrary.SharedUI/Dialogs/NoticeDialog.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor
- added: 2026-12-23

### TA-0308 · bug · A typed text is compared or quoted with the direction marks its save leaves out
- do: where a service compares or quotes a typed plain text before the save has cleaned it, it uses the text as it will be stored: a poll sent again with nothing changed but such a mark does not count as edited, and a refused repeat of a group's or folder's name quotes the name without it
- why: `PlainText` cleans a text only as it is stored, so a poll with votes tells its voters of an edit that changed nothing, which DF-0047 already forbids, and a mark in a quoted name turns the refusal around for the person who typed it; the names seen by TA-0227's second look in WebAssembly on /group/5/folders on 2026-12-23, the poll by its first finisher's reading
- code: TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Core/Groups/GroupFolderValidations.cs, TheCanalaveLibrary.Server/Data/PlainText.cs
- added: 2026-12-23

### TA-0309 · polish · A refusal of a text of nothing but invisible characters names the column, not the box
- do: such a refusal names the box by the label the person sees beside it, as `Reason`, `Notes / reason`, the revision note's or `Font`, never by the name of the column it is stored in
- why: the write context makes the label from the column's name, so a moderator who filled in a reason reads `Action taken holds nothing but invisible characters`; seen by TA-0227's second looks on the running app on 2026-12-23
- code: TheCanalaveLibrary.Server/Data/PlainText.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs
- added: 2026-12-23

### TA-0310 · bug · After a refused action, a failed reload tells the user to try the action again
- do: where an action is refused and the reload after it fails unexpectedly, the word added to the refusal says to reload the page, by `ReloadMessageFor`, as the comments and the recommendations do, never `Please try again`; and a unit test finds a reload's failure that is said by `UserMessageFor`
- why: the second sentence does not say that it is about the page, so `This account is already active. Something went wrong on our end. Please try again.` reads as advice to repeat what was just refused; seen by TA-0247's second look in WebAssembly on /mod/users/5 on 2026-12-23, the other places by a search for `after a refus` in SharedUI
- code: TheCanalaveLibrary.SharedUI/Errors/CatchSiteLogging.cs, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor
- added: 2026-12-23

### TA-0311 · polish · An empty Archived tab does not say so while the Inbox is out of date
- do: on /messages, an Archived tab that was read and holds nothing says `No archived conversations.` also while the word that the conversation list is out of date stands above it
- why: the line waits for `_listReloadError` to be empty, which TA-0255 set apart for the Inbox's list, so the tab shows an alert about another list and nothing of its own; seen by TA-0255's second look in both render modes on 2026-12-23
- code: TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor
- blocked: small, for the batch outside the run, 2026-12-23
- added: 2026-12-23

### TA-0321 · bug · A dialog taller than the screen puts its buttons out of reach
- do: a dialog taller than the screen is scrolled to its title and its buttons, on a phone as on a wide window, whatever is typed or shown in it, as the editor's Preview and the story delete dialog are
- why: `Modal` centres its panel over the page in an overlay that does not scroll, and only those two, the notice dialog and the saved selections' flyout bound the panel's height, so a long text in a dialog that holds an editor pushes the title above the screen and the buttons below it; measured by TA-0231's correctness reviewer in the browser on 2026-12-23: at 1280x720 a refused vouch with a 20-line note had Submit vouch at 741 to 775 and a new message of 22 lines had Send at 782 to 814, at 390x740 a refused vouch of 14 lines had Submit vouch at 855 to 888; the report, tag and save-selection dialogs have no bound either, by its finisher's reading; the use pass of 2026-12-24 met it: on a phone of 375 by 667 a new message of 384 letters had Send below the screen and could only be sent by shortening it, a vouch's note of two short paragraphs had Submit vouch there, and with the phone on its side the new message's dialog had Send, Cancel and `To` off the screen while still empty
- code: TheCanalaveLibrary.SharedUI/Dialogs/Modal.razor, TheCanalaveLibrary.SharedUI/Dialogs/ConfirmDialog.razor, TheCanalaveLibrary.SharedUI/Messaging/ComposeConversationModal.razor, TheCanalaveLibrary.SharedUI/Moderation/ReportDialog.razor, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionSaveDialogInner.razor
- added: 2026-12-23

### TA-0325 · bug · The author preferences cannot be saved while the pinned story is not published
- do: an author whose pinned story has been unpublished or taken down can save the other author preferences: the form shows what is pinned and that readers do not see it, or that nothing is; and a story unpublished after the settings page loaded and then picked is refused in words that name it by its title, the list of stories to pin no longer offering it
- why: the form sends the stored pin, which the list of published stories does not hold, so the box is blank and every save is refused with `Story 10 cannot be pinned by user 4: it must be their own, published, visible story.` until the author picks something in it, and one with no published story left has no box to pick in; the blank box and the refusal seen by TA-0238's builder in WebAssembly on 2026-12-23, the rest by reading
- code: TheCanalaveLibrary.SharedUI/Profiles/AuthorSettingsForm.razor, TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs
- added: 2026-12-23

### TA-0326 · bug · A story's refused save names the tags at fault by number
- do: when a story's save is refused for a tag that a moderator has deleted, given another type or closed to custom names since the form loaded, the message names each such tag as the form showed it, and the form lets go of what it can no longer save, as DF-0039 has it, the deleted or retyped tag, or the custom name of one closed to them, and keeps the rest, so that the next save goes through or asks for what is then missing; and a form opened after a tag was closed to custom names shows the custom name the story still has on it, with a way to take it off, and says before a save that it can no longer be kept
- why: `Tag(s) 12 don't exist.` tells an author with a dozen tags on the form nothing, and every save is refused until the right one is off it; found by TA-0238's builder on 2026-12-23 by reading; the use pass of 2026-12-24 met it: its moderator closed a tag in use to custom names, and from then on the story's author could save nothing, not even an unchanged story, for `Tag(s) 48 do not allow custom names.`, while the editor showed neither the name nor a field to clear it
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor
- added: 2026-12-23

### TA-0327 · polish · A new folder refused for its rating is told so in the names of the columns
- do: a group's folder refused because its rating is above what the group allows says so in the words the folder form uses
- why: it reads `Folder MaxRating (M) cannot exceed the group's MaxContentRating (T).`; seen by TA-0238's builder in WebAssembly on 2026-12-23, with a group whose rating was lowered while the page was open
- code: TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs
- added: 2026-12-23

### TA-0328 · bug · A person who mistypes the address when registering with a password loses the username they chose
- do: a person who registered with a password and mistyped the address can have the confirmation sent to the right one, once they have proved the account is theirs, as a member of an outside sign-in can, and signs in with the username they chose
- why: the confirmation goes only to the address as stored, which the page after registering does not show; nothing removes an account that is never confirmed, so registering again with the right address is refused for the username; the sign-in and reset pages know the account only by the mistyped address, which its owner may not know was mistyped; found by TA-0217's fidelity reviewer on 2026-12-23, by reading
- code: TheCanalaveLibrary.Server/Identity/Pages/Register.razor, TheCanalaveLibrary.Server/Identity/Pages/RegisterConfirmation.razor, TheCanalaveLibrary.Server/Identity/Pages/Login.razor, TheCanalaveLibrary.Server/Identity/Pages/ResendEmailConfirmation.razor, TheCanalaveLibrary.Server/Identity/ExternalLoginRegistrationService.cs
- added: 2026-12-23

### TA-0329 · bug · A form open in one tab is refused once the site is opened from another site in a second tab
- do: a form a visitor has open, on an account page, at a mature-content gate or to log out, is still accepted after a link on another site has opened the site in another tab
- why: the antiforgery cookie is `SameSite=Strict` by the framework's default, so a visit that began on another site arrives without it and is given a new one, which the open form's token no longer matches: the mistake TA-0221 corrected for the account pages' message, in Program.cs, which another item held; seen by TA-0221's builder on the running app on 2026-12-23: the forgotten-password form, sent after a link from another site had opened the login page in a second tab, answered 400 with a bare text page, `A valid antiforgery token was not provided with the request`; seen the same day by its correctness reviewer on a signed-in member's `Remove` button on the external logins page, which worked again after a reload; the other forms that carry the token by reading
- code: TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.SharedUI/ContentGate/ContentGateInterstitial.razor, TheCanalaveLibrary.SharedUI/Layout/AccountStatusBanner.razor, TheCanalaveLibrary.SharedUI/Layout/LoginDisplay.razor, TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.Server/Identity/Pages/ForgotPassword.razor, TheCanalaveLibrary.Server/Identity/Pages/Manage/ExternalLogins.razor
- added: 2026-12-23

### TA-0330 · bug · The header's Log in and Log out on a refused page or an account page lead back to a page that makes no sense by then
- do: on a page answered with an error page (one that needs signing in, one the reader may not open, one that does not exist), the header's `Log in`, and the return address that `Log out` carries in the header's menu and in the account standing banner, lead back to the address the reader asked for, as the `Sign in` link in the middle of the sign-in-required page does, and to the home page where nothing is at that address; and on the account pages a signed-out visitor sees, such as those after a deletion, a registration and a confirmed address, the header's `Log in` leads to the home page after the sign-in, never back to that page
- why: the error page is made at `/status-code/<code>` inside the same request, so the address the header reads is that one; a visitor who opened `/settings` signed out and signed in from the header landed on `/status-code/401`, which told them, signed in, to sign in to continue; seen by TA-0221's correctness reviewer on the running app on 2026-12-23 on `/settings` and `/Account/Manage/ExternalLogins`; the pages answered 403 and 404, and `Log out`, by reading; the use pass of 2026-12-24 met it: its newcomer, its reader and its moderator each landed on /status-code/401 or /status-code/404 after signing in, and the newcomer, signed in to a live account from /Account/AccountDeleted, was told that it had been permanently deleted
- code: TheCanalaveLibrary.Server/ContentGate/StatusCodePage.razor, TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Layout/AccountStatusBanner.razor, TheCanalaveLibrary.SharedUI/Identity/SignInLink.cs
- added: 2026-12-23

### TA-0331 · bug · The tree search, Discover and the related stories forget the reader's own search defaults when they could not be read first
- do: on the tree search and on Discover, a search sent while the reader's search defaults are not known, since reading them is on its way or has failed or, on the tree search, since the root could not be read and they were never asked for, reads them first, whichever Apply sends it, until they are known, and goes with them; a box of the filter panel that was drawn unticked only because they were not known does not count as the reader's choice, nor does Discover's sort when it was drawn as `Random` only because the reader's own was not known; on a story's related stories and in the tree search's Explore tab a box ticked before the defaults are known is added to them, neither taking their place nor lost to them, and in Explore a tag picked and not yet applied is not sent by their arrival; and the filter Discover keeps on the device never holds that there are no exclusions when they were only not known
- why: a filter applied from the panel then counts as the reader's own, so the defaults are never read again and every later search shows what the reader's settings hide, and on Discover the kept filter brings that back on the next visit over the defaults, which can be read by then; seen by TA-0207's second look in WebAssembly on /discover/user/4 on 2026-12-23 with that read failing once, where `Apply Filters` and then the controls' Apply each sent no exclusions and the stored default is one, and by TA-0312's correctness reviewer the same day in WebAssembly: on /discover/user/4 with the root's read failing once and a filter applied after it no request asked for the defaults, and on /discover with that read held and a filter applied the device kept `"excludedInteractions":[]`; both pages stay after such a failure, and only their Try again reads the defaults anew; the panel also leaves its boxes unticked when the defaults arrive after something was typed in it, since it takes nothing more from the page by then; on the related stories the first choice drops the defaults for that visit, seen by TA-0254's correctness reviewer on 2026-12-23 in WebAssembly on /story/2 as a reader whose default there is to hide the ignored: with that read held and `Hide stories I've favorited` ticked, `Hide stories I've ignored` stayed unticked after the answer and nothing was asked for again; Discover's sort by reading, by TA-0254's finisher the same day: a reader who sorts by date by default and types something and applies it before their settings are read gets, and keeps on the device, the panel's `Random`; in Explore, after a Reset with the defaults failing, `Hide stories I've completed` was ticked and applied and the request carried only the defaults read by then, while the box stayed ticked, seen by TA-0312's second look in WebAssembly on /discover/user/4 the same day, the picked tag by its reading
- code: TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/ResultsFilterPanel.razor, TheCanalaveLibrary.SharedUI/Discovery/RelatedStoriesSection.razor, TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor
- added: 2026-12-23

### TA-0332 · bug · The tree search's filter panels forget what was picked in them after a look elsewhere, and Explore's goes on showing what Clear took off
- do: on the tree search, what a reader has typed or picked in the filter panel and not applied is still there when they come back from Explore or Deep Dive, and in Explore when they come back from a story's node to a member's; the tags, the ships and the boxes of an applied filter still show there; and after Clear in Explore the panel shows nothing picked
- why: the panel is taken away with the Automatic tab and made anew from the applied filter alone, and the page gives it no `InitialIncludedTags` as Discover does, so the chips are gone while their filter still holds; the typed text seen by TA-0207's second look on the circuit on /discover/user/4 on 2026-12-23, the chips by reading; older than TA-0207; in Explore the panel goes with the member's node and is given only the boxes of the reader's own defaults, so `(1 active)` stands over a panel without the chip, seen by TA-0526's correctness reviewer on /discover/user/4 on 2026-12-27, the ships and a ticked box by reading; and there the panel's parts keep their own picks once one was made, so after Clear they go on showing what no longer filters, and the next pick sends it all again: the boxes seen in a component test by TA-0526's finisher that day, the chips and the ships by reading; older than TA-0526
- code: TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/ResultsFilterPanel.razor, TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor
- added: 2026-12-23

### TA-0334 · bug · The comments go on saying that they load after a comment posted during their first read could not be shown
- do: once a comment was posted while the comments were still being read for the first time and the reload after it has failed, the section no longer says `Loading comments…` above the word that the comments are out of date, as `MyListsPage` does with its lists
- why: the first read's answer is dropped as overtaken, so nothing is on its way any more; by reading, by TA-0312's builder and finisher on 2026-12-23, older than that item
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor
- added: 2026-12-23

### TA-0337 · bug · A link with a space in its address is exported to Markdown as something that is no link
- do: a link whose address holds a space or a closing bracket with no opening one is exported to Markdown as a link to the whole address, by the form `[text](<address>)`
- why: `[text](mailto:a@example.com?subject=hello world)` and `[text](https://example.com/story/1#a b)` are read back as plain text, and `[text](https://example.com/a)b)` as a link that ends at the first bracket, seen by TA-0223's finisher on 2026-12-23 in the Markdown reader the import uses, while MarkdownWriter puts the address between the brackets as it stands
- code: TheCanalaveLibrary.Server/Export/MarkdownWriter.cs
- added: 2026-12-23

### TA-0338 · bug · A page goes on saying that it loads after a move away and back during an action whose reload failed
- do: a member acts on a tag's adoption page, a group's page or a list's page, moves to another tag, group or list and back before the answer, and the answer comes while the page is read anew: when the reload after that action then fails, the page no longer says only `Loading…`, but shows what it read for the move or says that it could not be read
- why: the reload takes the place of the move's read, whose good answer is dropped, and its failure is said only on a page that shows something, so nothing more is on its way; seen in a component test on the three pages by TA-0315's builder on 2026-12-23, and on the running adoption page in WebAssembly by its correctness reviewer that day; older than that item on the adoption page too, by reading; two pages would have the same fault but for code of their own, all of which goes if the loader is what is corrected: a user's page under moderation, since TA-0316, where `_loading` is set to false after an accepted action's reload and asked before a refused one's, and its message shows also where no account does, and a member's profile, since TA-0319, whose load of a route reads the banner again until it has the profile's own
- code: TheCanalaveLibrary.SharedUI/Loading/PageLoader.cs, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionDetailPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor
- added: 2026-12-23

### TA-0339 · bug · Give me more pressed on Discover before its first stories are there leaves the page with the wrong ones
- do: on Discover, Give me more adds only to a list that the page's own first load, or a filter applied since, has brought; pressed before that, it leaves the first load's stories as they would have come: without what the reader's exclusions hide, with the tags of the saved selection a link opened, and in the reader's own sort with its pager
- why: the button is there as soon as the page is, and a batch that arrives before the reader's search defaults or the link's selection is taken for stories restored from the server's render, so the first load never asks for its own; seen on 2026-12-23 by TA-0254's builder in a component test, before that item's change and after it: with either read held back, the one batch asked for went without what that read brought, while the filter panel then showed it, and by its correctness reviewer the same day in WebAssembly with the search defaults held, as a reader who sorts by date: the three random stories stayed, with no pager, under a panel that by then said by date and had `Hide stories I've ignored` ticked; by reading, on a page sorted by date that came with the server's render, the same press before the reader's settings are read adds random stories to the page, and its pager then counts only the stories on it: two pages at most, however many the list has; it shares its cause with TA-0331, a press taken before what the first load reads is known
- code: TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor
- added: 2026-12-23

### TA-0340 · bug · A mark saved on a story card while the viewer's marks are still being read shows as not saved once they come
- do: on Discover and in the Community Spotlight, a mark saved on a story card while the viewer's marks are being read still shows once their answer has come, with the story's other marks, as on the tree search page's own cards and the related stories, which read the marks anew after such a save; and so does one saved in the tree search's Explore tab while a connection type, a filter or another node has the stories read anew
- why: these pages take the answer as it is, though it may be older than the save, so the button goes back to not pressed while the mark is stored; on Discover and in the Spotlight the cards of a full load are there before that read is answered, and on Discover only a story the viewer already holds something on is affected; in Explore the cards are out of sight during such a read, so it takes a mark pressed just before it, or on the card whose menu keeps it on the page, while Show more has kept what was saved meanwhile since TA-0300; it takes an answer slower than the 2 seconds a press waits before it is sent, and the save itself; by reading, by TA-0261's correctness reviewer and finisher on 2026-12-23, and seen by that reviewer in WebAssembly on the card of a tree search's root before that item corrected it there; older than that item
- code: TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Spotlight/CommunitySpotlightDisplay.razor, TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor
- added: 2026-12-23

### TA-0341 · bug · The list of reported users is not read again after a change of auto-approve
- do: once a moderator has revoked or restored a user's auto-approve, the list of reported users on the look-up is read again, as it is after a warning, so that a member with no report waiting stands in it by the report which that change filed, and it says that it is out of date where it could not be read again
- why: the change files a report on the user as its record, but the page reads only the account again after it, so until another action or a full load the list lacks a member who had no report before, and shows an older report of one who had only answered ones; seen on the circuit by TA-0316's correctness reviewer on 2026-12-23, when the list still had a row for each report; older than that item
- code: TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor
- blocked: small, for the batch outside the run, 2026-12-24
- added: 2026-12-24

### TA-0343 · bug · Show more in the tree search's Explore tab takes the tab away once its list has moved by one
- do: in the Explore tab, Show more under a member's favorites, authored stories, vouched-for authors' stories and recommendations, and under a story's recommendations and favoriters, brings each once and leaves none out, whatever was published, added or taken back since the first were read, and the tab stays as it was
- why: the next page is asked for by its number, and a story published meanwhile moves every page by one, so the last one shown comes again; the rows are keyed by their id, and two rows with one key fail the render, which puts the tab's error message in place of the map, the lists and the filter; the failed render seen by TA-0263's builder on 2026-12-23 in a component test, on a story's favoriters, which that item keyed and now shows once each, though one can still be left out; the other lists by reading
- code: TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor, TheCanalaveLibrary.Server/Discovery/ServerManualTreeSearchReadService.cs, TheCanalaveLibrary.Tests.RazorComponents/ExploreTabTests.cs
- added: 2026-12-23

### TA-0346 · bug · A picture hidden because its file is missing keeps the next one shown in its place hidden too
- do: a picture whose file is missing hides itself alone: the picture that takes its place on the page, as that of the next story or member explored in the tree search or of the next profile's badge, shows
- why: `img-fallback.js` hides the element, which the page uses again for the next picture by giving it another address, and nothing shows it again; a picture that loads lazily does not even load while it is hidden; found by TA-0263's finisher in both places, by reading alone; every badge has its file today, while a cover's or an avatar's may be gone
- code: TheCanalaveLibrary.SharedUI/wwwroot/js/img-fallback.js, TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfileBanner.razor
- added: 2026-12-24

### TA-0347 · polish · The keyboard's focus goes with a row that is taken off or folds away
- do: where a control takes its own row away, as a character's or a tag's Remove on the story form, the read mark of a chapter that folds, Approve in a moderator's queue or Remove in a list of settings, the keyboard's focus goes on to the row that follows, or where none does to what stands nearest, and never to a button there that the same key, still held down or pressed a second time, would press
- why: the browser drops the focus with the element, so a keyboard or screen-reader user loses their place in the list, though in Chrome the next Tab goes on from where the row stood; a row without a key kept it at the same place in the list, on the next row's control, where a second Enter acted on that row, so TA-0263 and TA-0505 gave the rows a key, while the tag selector for characters and settings, which the form makes anew after each removal, never kept it; what Tab does was seen by TA-0505's builder on the adoption page on 2026-12-26, the rest by reading
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/CharacterEntry.razor, TheCanalaveLibrary.SharedUI/Stories/PairingBuilder.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor, TheCanalaveLibrary.SharedUI/Tags/TagSelector.razor, TheCanalaveLibrary.SharedUI/Discovery/ShipFilter.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionDetailPage.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/ContentGate/RevealManagementList.razor, TheCanalaveLibrary.SharedUI/Profiles/BadgeSettingsForm.razor, TheCanalaveLibrary.SharedUI/Following/VouchList.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.SharedUI/Import/ImportReviewPanel.razor
- added: 2026-12-24

### TA-0348 · bug · The reading page's chapter menu lets the keyboard follow an author's draft to Not Found
- do: in the chapter menu of the reading page, the author's own draft chapters are shown greyed as now and are no link, for the keyboard and a screen reader as for the mouse, like the arrow to a previous or next chapter that does not exist
- why: a draft has no reading page, and its entry is a link to one that only `pointer-events-none` keeps the mouse from, so the Tab key reaches it and Enter leaves the chapter for Not Found; the link's address seen by TA-0240's correctness reviewer in the browser on 2026-12-24, the rest by reading, its finisher's too; older than that item
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterNavigation.razor, TheCanalaveLibrary.Tests.RazorComponents/ChapterNavigationTests.cs
- blocked: small, for the batch outside the run, 2026-12-24
- added: 2026-12-24

### TA-0349 · bug · A hidden spoiler is read out by a screen reader, and the keyboard reaches the links in it
- do: while a chapter comment or a blog post marked as a spoiler is hidden, its text is hidden from a screen reader and no link in it can be reached by the keyboard, until Reveal spoiler has shown it
- why: the text is only blurred and kept from the mouse by `pointer-events-none`, so a reader who uses a screen reader hears the spoiler before being asked, and the Tab key goes through the links under the blur; found by TA-0240's finisher on 2026-12-24 by reading, not driven; older than that item
- code: TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor
- blocked: small, for the batch outside the run, 2026-12-24
- added: 2026-12-24

### TA-0350 · bug · A long chapter title or tag name without a space still pushes its row out
- do: a run of characters with no place to break breaks inside its own column in the chapter picker and the version picker of the reading page, their buttons and their lists, and in the rows and pick lists that show a tag's name on the fanon page, the story form, the tag selector and the ship filter, and in the table of a member's passkeys; the unit tests' list of rows still held open ends empty
- why: these rows do not wrap, so the text keeps its row as wide as its longest word: a chapter's title of 255 such characters makes the reading page scroll sideways, seen by TA-0229's builder on 2026-12-24 in the browser at 1280, 996 and 768 pixels; TA-0229 left the chapter navigation to the item built beside it, and the tag names, which only moderators write, and the passkeys by reading
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterNavigation.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor, TheCanalaveLibrary.SharedUI/Stories/FlatTagOverlayEntry.razor, TheCanalaveLibrary.SharedUI/Tags/TagSelector.razor, TheCanalaveLibrary.SharedUI/Discovery/ShipFilter.razor, TheCanalaveLibrary.Server/Identity/Pages/Manage/Passkeys.razor, TheCanalaveLibrary.Tests.Unit/LongWordTests.cs
- added: 2026-12-24

### TA-0352 · bug · A long arc title leaves no room for the chapter's title in the story editor's arc preview
- do: in the arc preview of the story editor, a chapter that begins an arc shows its own title and the arc's side by side, each shortened with an ellipsis where the two do not fit
- why: the arc's title carries `shrink-0 truncate`, so it is never shortened: it is cut at the box's edge without an ellipsis and squeezes the chapter's title to nothing; seen by TA-0229's correctness reviewer on 2026-12-24 in the browser on /story/1/edit at 1280 pixels; the use pass of the same day met it on a phone, at 375 pixels
- code: TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor
- blocked: small, for the batch outside the run, 2026-12-24
- added: 2026-12-24

### TA-0353 · bug · A comment with nothing in it is posted once Bold has been pressed in the editor
- do: a rich text that holds nothing visible, such as the mark U+FEFF alone, counts as blank: a comment, a message, a chapter, a blog post or a story's long description of it is refused as an empty one is, and an optional text of it, such as an author's note, a vouch or a profile's text, is stored as none
- why: the editor puts U+FEFF at the caret when a style such as Bold is pressed before anything is typed, and `RichTextContent.IsBlank` asks only for white space, which .NET does not count that mark as; seen by TA-0229's correctness reviewer on 2026-12-24 on the running app, where Bold and then Post Comment stored an empty comment on /group/1; the mark in the published source of Quill 2.0.3 and .NET's answer in a throwaway program by its finisher, the other texts by reading; the same question for plain text is TA-0297's
- code: TheCanalaveLibrary.Core/RichText/RichTextContent.cs, TheCanalaveLibrary.Tests.Unit/RichTextBlankTests.cs
- added: 2026-12-24

### TA-0354 · bug · A poll's block and the page around it do not tell each other that the poll is gone, moved or back
- do: on /polls and in a blog post's editor, a refusal on a poll that was deleted or archived elsewhere is still shown once the polls that were being read again when it came have been read, whichever of the two answers is the later; so is the word that an archiving went through, where neither the poll nor, after it, the polls could be read again; and a poll that a refused action found archived or hidden is offered again with its buttons once a later read of the polls brings it back
- why: the poll's block alone finds that its poll is gone and does not tell the page, whose own answer then drops the block, or draws the poll anew among the archived ones, and the refusal goes with it, so a moderator who saves one poll and then acts on another is not told that the second was refused; seen by TA-0317's correctness reviewer on 2026-12-24 in a component probe, where the refusal was shown while the polls were being read and gone once they were; and the block, once it has found its poll gone, takes up no newer one from the page, so on /polls in WebAssembly a poll archived and brought back by one moderator stayed a bare name under the active polls for the other, seen by the same reviewer; the lost word after an archiving is by TA-0317's fidelity reviewer's reading
- code: TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollsPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor
- added: 2026-12-24

### TA-0358 · polish · Five notifications that fail after their write are logged as errors, not warnings
- do: a notification that fails after a write that is stored is logged as a warning, as the logging conventions say of every best-effort step, when a credit is asked for, a lineage link is asked for or approved, a spotlight slot is granted and a fanon link invites authors; and a test has the read of a story's author fail after a recommendation is revised, whose answer stays accepted
- why: the write went through and the loss is accepted by design, so an error in the log sends whoever reads it after nothing, while the same failure in every other service is a warning; found by TA-0268's finisher on 2026-12-24 by reading; the missing test by its second look, which found that code right by reading
- code: TheCanalaveLibrary.Server/Collaboration/ServerStoryAcknowledgmentWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryLineageWriteService.cs, TheCanalaveLibrary.Server/Spotlight/ServerSpotlightSlotAllocator.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs
- added: 2026-12-24

### TA-0360 · polish · The keyboard's focus is lost when a page that has just loaded becomes interactive
- do: where the user has moved the keyboard's focus before a loaded page becomes interactive, by the Tab key or by `Skip to content`, it is at the same place once the page has become so
- why: the first interactive render puts new elements in place of the prerendered ones, and the focus goes with the one that had it, so the next Tab starts again from the top of the page; seen by TA-0241's correctness reviewer on 2026-12-24 in WebAssembly on /tags, where `Skip to content` followed while the page was still static had moved the focus to the main content; any other focus by reading
- code: TheCanalaveLibrary.Client/Routes.razor, TheCanalaveLibrary.Server/Components/App.razor
- added: 2026-12-24

### TA-0361 · polish · Three pages have no main heading, so the keyboard's focus stays behind when one opens
- do: /tags, the bookshelves and the tree search pages (`/discover/me`, `/discover/user/{id}`, `/discover/story/{id}`) each have one `h1` that names the page, as the other pages have; and the tree search pages have a tab title
- why: the router moves the focus to the new page's `h1` after an in-app move (`FocusOnNavigate`), which on these finds none, so a screen reader is not told that the page changed and has no main heading to go to; /tags seen by TA-0241's correctness reviewer in the browser on 2026-12-24, the others by its finisher's search of every page and the components it is made of for an `h1`; the reader of the use pass of 2026-12-24 found the tree search with no title in its tab either
- code: TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Bookshelves/BookshelvesPage.razor, TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor
- added: 2026-12-24

### TA-0362 · bug · A signed-out visitor is offered Read It Later and Ignore on every story card, and a press ends in an error
- do: a viewer who is not signed in is shown no Read It Later, Ignore or other mark on a story card, wherever cards are shown, as on a story's own page; a signed-in viewer sees them as now
- why: the card shows the buttons to everyone while the save needs a member, so a new visitor's press answers `Something went wrong on our end` with an error id, and in WebAssembly, by reading, that a session they never had has ended; the story's page hides its own for this reason; seen by TA-0261's second look on the circuit on /discover/story/5 on 2026-12-23; the use pass of 2026-12-24 met it: its newcomer and its reader each pressed both buttons on /discover signed out, in both render modes, and WebAssembly did say that a session they never had has ended
- code: TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor
- added: 2026-12-24

### TA-0363 · bug · A long username makes every page scroll sideways on a phone
- do: a username of any length the site allows, 32 characters of it without a break included, keeps the top bar inside the window at every width from 320 pixels up, and a comment's author row inside its comment; so does every other row that shows a username, and `LongWordTests` no longer passes usernames over
- why: the user menu's button shows the name whole in a row that does not wrap, and the box beside a comment's avatar has no `min-w-0`; seen by TA-0229's and TA-0241's second looks in the browser on 2026-12-24: at 375 pixels every page was wider than the window for a name of 19 characters or more, by 147 pixels at 320 for one of 32, and with the top bar hidden a comment's author row still was; any other row by reading; the use pass of 2026-12-24 met it: with a name of 32 letters every page scrolled sideways at 375 and 320, the arrow of the user menu was off the screen, every reader of that member's comments had the same, on a profile, a chapter and a group, and at 320 the name ran off the header of the account pages, which `LoginDisplay` draws
- code: TheCanalaveLibrary.SharedUI/Layout/LoginDisplay.razor, TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor, TheCanalaveLibrary.Tests.Unit/LongWordTests.cs
- added: 2026-12-24

### TA-0365 · polish · Every Remove button on the story form has the same name for a screen reader
- do: the button that takes a tag, a character or a pairing away names what it takes away, as `Remove Bulbasaur` does, wherever a tag's chip or one of these rows is shown with it
- why: each tag's button is named `Remove tag` and each character's and pairing's `Remove`, so a screen-reader user cannot tell which row a button belongs to; seen by TA-0263's second look on 2026-12-24 on /story/new with four characters, where four buttons had one name
- code: TheCanalaveLibrary.SharedUI/Tags/TagChip.razor, TheCanalaveLibrary.SharedUI/Stories/CharacterEntry.razor, TheCanalaveLibrary.SharedUI/Stories/PairingBuilder.razor
- added: 2026-12-24

### TA-0366 · polish · A single chapter folded away on the story page is counted as `1 read chapters`
- do: the line that stands for folded chapters on a story's page says `1 read chapter hidden` or `1 chapter hidden` for one, and the plural for more
- why: the wording is always the plural; seen by TA-0263's second look on 2026-12-24 after one chapter in a list of fourteen was marked read
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor
- blocked: small, for the batch outside the run, 2026-12-24
- added: 2026-12-24

### TA-0367 · bug · An action on a group's folders that went through is not said to have, once the group can no longer be seen
- do: on a group's folders page and on a list's own page, an action that was stored, and whose reload then finds that the group or the list is gone or no longer the viewer's to see, is said to have gone through beside the word that the subject is gone; and a new folder that was stored while another action's reload found the group gone is told as stored, not as an error
- why: only `This group doesn't exist or isn't visible to you.` is shown, so an admin cannot tell whether the move was made; seen by TA-0317's second look on the circuit on 2026-12-24, where a folder's move was stored after the group's audience had been changed; the list's page and the new folder, whose handler reads the group after its answer without asking whether it is still there, by reading
- code: TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor
- added: 2026-12-24

### TA-0370 · bug · A save that leaves the chapter editor takes away the refusal of another action made there
- do: a save of the chapter editor that ends by leaving its page does so only once every other action the page has sent is answered, and where one was refused the page stays with that refusal and says that the save went through, as it does for an action refused by then; and a save that went through is said to have whatever the other action's reloads clear or refuse meanwhile
- why: the refusal goes with the page before it is read, or comes when nothing is left to show it, so the member takes what was refused for done; found by the reading of TA-0319's finisher on 2026-12-24, not driven, older than that item, which corrected the chapter editor for a refusal already there; there `StaysForARefusal` takes any word that the page is out of date to say already that the save went through, which is false once a refused action's own reload has cleared the first one, seen by that item's second look in WebAssembly on 2026-12-24 with three actions and a failed read overlapping
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor
- added: 2026-12-24

### TA-0375 · bug · A reply, a like, or a change of a series, a group or its folders still on its way when its page is left and opened again is not shown there
- do: what is stored after its page was left and opened again is shown there as one stored while the page stays open is, and takes nothing away of what is typed there meanwhile: a reply on /messages, once, in its conversation; a like on a blog post; a story added to a series, taken off it or moved in its editor, and the series' name and description saved there; a folder of a group created, renamed, deleted or moved; and a group's name, description and audience; whether the page was left for another of its kind or for another page of the site
- why: the page opened again is read before the write is stored, and the write's answer goes by the opening it was made in (`_loads`, `_opening`) and not by what is open, so the page shows the old state until it is loaded anew, a member may send the same reply or make the same folder twice, and a form opened again holds the old name, which its next save stores; the reply found by the reading of TA-0373's builder on 2026-12-24; the like, a story added and a folder created seen by TA-0472's correctness reviewer in WebAssembly on 2026-12-31, left for another of its kind and opened again, the rest by reading; older than that item, whose builder corrected /messages alone, by the conversation's id for a page that was only moved and by a record of `SaveBroadcast` for one made anew: it was taken out of that bundle, since the others make it six product files; since TA-0472 a press on the open conversation brings the reply; the page of a group, a list, a profile, a tag's adoption, a fanon axis and a member under moderation go by the id already, by that reviewer's reading, and the folders page has no link to another group's folders, so only a step in the browser's history leaves it in place
- code: TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Layout/SaveBroadcast.cs
- added: 2026-12-24

### TA-0378 · bug · Once the session has ended, a member's own shelves, series, lists, profile and comments look emptied or gone, and a group's pages say that a member is none
- do: in WebAssembly, the Recommendations, the Hidden Gems and the My Stories shelf of /bookshelves and the My Series page, opened after the session has ended, say that it has ended as the shelves of read and favourite stories do, never that there are no stories or series, nor show the member only what a stranger would see of them; and the reader's own recommendations that need attention are not left out without a word there; and a member's own private list at /lists/{id}, opened or sorted after the session has ended, says that it has ended and never that the list doesn't exist; and the tabs of a member's own profile, opened or turned to another page after the session has ended, say so and never that the member has written or made nothing; and a group's pages, opened after the session has ended, say that it has ended and never that the member must join the group or be its admin; and comments that a stranger may not see, as on a member's own wall that is off, on a private profile, or under a draft or a mature chapter, opened or read again after the session has ended, say that it has ended and never `No comments yet`; the profile's tabs, the group's pages and the comments hold too for a page that runs on the server, which stays on screen once its session has ended and is answered as signed out from then on; and on such a page a member's own public list, opened by a link from another of their lists after a log-out in another tab, is shown as a stranger sees it and not refused
- why: the three reads of the viewer's own recommendations (`/api/recommendations/mine/...`) take a call without a session and answer it with nothing, while the other shelves' read is refused, so the reader's shelf looks emptied; found by TA-0212's finisher's reading on 2026-12-24, not driven, older than that item, which gated the read of a follow for the same reason; the group's by its second look in WebAssembly that day, where /group/1/blog/new told a member `You must be a member of this group to post.`: the read of the viewer's own role answers nothing without a session, and the pages that edit a group and its folders go by it too, by reading; the use pass of 2026-12-24 met it on My Stories and My Series, whose reads by author answer a call without a session as they answer a stranger, so drafts are gone without a word and with a private profile all of it is; the wall's by reading by TA-0058's builder on 2026-12-24, whose read answers a call without a session as it answers a stranger, with nothing, since that item; the list seen by TA-0538's correctness reviewer on 2026-12-27 in WebAssembly, where a private list sorted after a log-out in another tab became `This list doesn't exist or isn't visible to you.`, which that item corrected for a page on the server alone; the profile's tabs, whose reads by author are those of My Stories and My Series and which go on taking their viewer for the owner, and the comments but for the wall's, by reading by its finisher that day; a page that runs on the server has all three since TA-0496, whose services answer it as signed out once its session has ended and say so only where they refuse, and since TA-0538 from a log-out in another tab on; the public list seen by TA-0538's second look that day, where the page kept its viewer from the list before and asked for the next one as its owner
- code: TheCanalaveLibrary.SharedUI/Series/MySeriesPage.razor, TheCanalaveLibrary.Server/Series/SeriesEndpoints.cs, TheCanalaveLibrary.Server/Stories/StoryEndpoints.cs, TheCanalaveLibrary.Server/Groups/GroupEndpoints.cs, TheCanalaveLibrary.SharedUI/Groups/GroupBlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.Server/Recommendations/RecommendationEndpoints.cs, TheCanalaveLibrary.SharedUI/Bookshelves/BookshelvesPage.razor, TheCanalaveLibrary.Server/Comments/CommentEndpoints.cs, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.Server/CustomLists/CustomListEndpoints.cs, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.Server/BlogPosts/BlogPostEndpoints.cs, TheCanalaveLibrary.Server/UserStoryInteractions/UserStoryInteractionEndpoints.cs
- added: 2026-12-24

### TA-0380 · bug · A comment or a fanon link that went through is not said to have, where another action's reload fails in place of its own
- do: in the comments and on a fanon axis page, once an accepted action's re-read has been overtaken by the one after a refused action, and that later one fails, the page still says that an action went through and that what it shows is out of date, as DF-0035 has it and as every page that reads through `PageLoader` does
- why: the overtaken read's answer or failure is dropped, and the later one says only what its own refusal calls for, so a comment just posted is not in the list and nothing says that it was stored; found on 2026-12-24 by TA-0210's finisher's reading, not driven, older than that item, which corrected the same in the tag directory and the story editor's chapters and arcs
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor
- added: 2026-12-24

### TA-0382 · bug · The word that a story's buttons are out of date goes with the next chapter marked, or is never said
- do: on a story's page, the word that a mark was saved but the story's buttons are out of date stays until they have been read again, whatever other chapter is marked meanwhile, and is said as well when that read is refused because the session has ended
- why: the word shares its field with a mark's refusal, which the next press clears, and a refused read of the viewer's marks is taken for a viewer without any; seen by TA-0260's second look in WebAssembly on 2026-12-24 on /story/12, where marking the chapter unread took the word away with Completed still unlit, and on /story/3, where a read answered 401 said nothing
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/UserStoryInteractions/UserStoryInteractionPanel.razor
- added: 2026-12-24

### TA-0383 · bug · A new tag's form stays on Saving until the directory has been read again after the last save
- do: on /tags, a form opened while another new tag is being saved can be sent as soon as that save is answered, not only once the directory has been read again
- why: the page takes the save off its list before the reload but is not drawn until the whole handler ends; seen by TA-0243's second look in WebAssembly on 2026-12-24, the create answered after 1.6 seconds and the form enabled after 4.6, with nothing lost
- code: TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor
- blocked: small, for the batch outside the run, 2026-12-24
- added: 2026-12-24

### TA-0385 · bug · A member's page whose read is refused because the session has ended has an empty tab title
- do: a page whose read is refused because the session has ended, in whose place the error boundary says so with the Sign in link that comes back to it, has a tab title of its own, as `My Lists` does: in WebAssembly as the page opens, and on a page that runs on the server where it was left open while its browser logged out in another tab
- why: the page sets its title as it is drawn, so the title goes with the page: seen by the newcomer of the use pass of 2026-12-24, who logged out in one tab and went on in another, on Messages, Settings, Story Lineage, Acknowledgments, Tag Adoptions and Community Spotlight, and by TA-0538's builder on 2026-12-27 on Messages in WebAssembly and on the server at the next page of a shelf; until that item the boundary also took the refusal for a fault, with an error id and a Try again that gave the same
- code: TheCanalaveLibrary.SharedUI/Errors/CanalaveErrorBoundary.razor, TheCanalaveLibrary.SharedUI/Layout/MainLayout.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Profiles/SettingsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionsPage.razor, TheCanalaveLibrary.SharedUI/Spotlight/SpotlightRedemptionPage.razor
- added: 2026-12-24

### TA-0386 · bug · The header's menus do nothing on the pages that are never interactive, and the account pages have no way back to the site
- do: on the pages drawn by the server alone, the refused and missing pages and the account pages, a signed-in member can open the Write menu, the notifications and the user menu, or is given there what works without them, and log out; and the pages under /Account/Manage lead back to the site and have a `main` landmark
- why: the header's menus open by a handler that only an interactive page runs, so on the Page not found page and on /Account/Register a press did nothing, seen by the newcomer of the use pass of 2026-12-24; and the account pages have a header of their own that holds the user's name and Log out alone, seen by the newcomer and by the visitor on a phone; the landmark, which /Account/Login has, missed by TA-0357's second look the same day on /Account/Manage/TwoFactorAuthentication
- code: TheCanalaveLibrary.SharedUI/Layout/MainLayout.razor, TheCanalaveLibrary.SharedUI/Layout/CreateMenu.razor, TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.Server/ContentGate/StatusCodePage.razor, TheCanalaveLibrary.Server/Components/Layout/MainLayout.razor
- added: 2026-12-24

### TA-0388 · bug · The setting to collapse comment threads does nothing
- do: /settings no longer offers `Collapse comment threads by default`, and its stored field goes, since the site folds no thread
- why: only the settings form reads the choice, which is on by default; folding threads was never built, and `.claude/rules/cross-cutting/product.md` leaves such a feature unbuilt until someone asks; seen by the newcomer and the reader of the use pass of 2026-12-24, for whom a chapter's comments were the same with it on and off
- code: TheCanalaveLibrary.SharedUI/Profiles/ReaderSettingsForm.razor, TheCanalaveLibrary.Core/Identity/User.cs, TheCanalaveLibrary.Core/Profiles/ReaderSettingsDto.cs, TheCanalaveLibrary.Server/Profiles/ServerUserSettingsService.cs
- added: 2026-12-24

### TA-0392 · polish · Too many tries to sign in answer with a bare line of text
- do: a form of the account pages refused for too many tries answers with a page of the site that says so and how long to wait, with its header and a way back to the form
- why: the refusal is written as plain text whatever was asked for, so the person who mistyped a password a few times gets a white page with no link and no title; seen twice by the newcomer of the use pass of 2026-12-24, at about the ninth sign-in within a minute
- code: TheCanalaveLibrary.Server/Program.cs, .claude/skills/canalave-conventions/security.md
- added: 2026-12-24

### TA-0393 · bug · The two-factor setup page asks to scan a QR code that is not there
- do: the page that sets up an authenticator app shows the QR code of the address it already makes, for an app to scan, beside the key to type, and no note meant for developers
- why: the template's empty white square and its `Learn how to enable QR code generation` link were left as they came; seen by the newcomer and the visitor on a phone of the use pass of 2026-12-24, who could only type the 32-character key
- code: TheCanalaveLibrary.Server/Identity/Pages/Manage/EnableAuthenticator.razor
- added: 2026-12-24

### TA-0395 · bug · A chapter does not say which story it belongs to, nor lead to it
- do: a chapter's reading page names its story and the story's author and links to both pages, and its tab title names the story; and a group's blog post names its group and links to it
- why: the page and its title give the chapter's title and number alone, and its links lead to other chapters only, so whoever comes by a link or a notification cannot tell what they are reading or reach the story's page; seen by the newcomer, the reader, the author and the visitor on a phone of the use pass of 2026-12-24; the group's post by its author
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.Core/BlogPosts/BlogPostDto.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterReadService.cs
- added: 2026-12-24

### TA-0396 · bug · Enter does nothing in the Discover search box and in the name of a new list
- do: Enter in a box whose only next step is one button does what that button does: the search text of the filter panel wherever it stands, the name of a new list on /my-lists and in a card's Add to list, and every other such box a search finds; it does nothing where the button is disabled
- why: the boxes stand in no form and have no key handler; seen by the newcomer of the use pass of 2026-12-24, twice in each of the first two places, the card's menu by reading
- code: TheCanalaveLibrary.SharedUI/Discovery/ResultsFilterPanel.razor, TheCanalaveLibrary.SharedUI/CustomLists/MyListsPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor
- added: 2026-12-24

### TA-0399 · bug · With the Dark reading background the editors' buttons can hardly be seen
- do: with each of the reading backgrounds, all of a text editor that stands on it can be read at the contrast `.claude/rules/layers/style.md` asks for: its toolbar, its menus, its hint text and a link typed in it
- why: the editor's stylesheet colours its buttons and links for a white page; seen by the visitor on a phone and the newcomer of the use pass of 2026-12-24, rgb 68,68,68 on rgb 34,33,29, and the link in the browser by TA-0441's builder on 2026-12-30, who put right the blog post's text, black on black until then
- code: TheCanalaveLibrary.SharedUI/RichText/ContentSurface.razor, TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.Server/Styles/app.css
- added: 2026-12-24

### TA-0402 · polish · Checkboxes and search boxes whose names do not say what they are for
- do: each checkbox of the notification settings names its notification type and what it switches, and each tag box is named in plain words, such as `Search for a genre tag to include`
- why: every row's boxes are named `Enable email for this notification type` or `Show this category collapsed by default` alone, seen by the reader of the use pass of 2026-12-24, and the tag boxes `Search for a Include genre tags tag`, seen by its newcomer, both in the accessibility tree
- code: TheCanalaveLibrary.SharedUI/Notifications/NotificationSettingsPage.razor, TheCanalaveLibrary.SharedUI/Tags/TagSelector.razor
- added: 2026-12-24

### TA-0405 · polish · A tag selection saved with Any of these comes back as All of these without a word
- do: the box that saves a tag selection says, where `Any of these` is chosen, that it keeps the tags and not that choice, and loading one leaves the choice on the page as it stands
- why: the conventions keep a saved selection to its tags alone, and nothing tells its owner; the reader of the use pass of 2026-12-24 saved two tags that found 4 stories, and loaded again or opened by its public link the selection found none
- code: TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionSaveDialogInner.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionSaveDialog.razor, TheCanalaveLibrary.SharedUI/Tags/TagFilter.razor
- added: 2026-12-24

### TA-0406 · bug · Nothing on the site leads to the tree search
- do: the tree search is reached from the site: one's own from Discover, a story's from its page and from its card's menu, and a member's from their profile and from their card's menu; a move from one root to another on the page starts from the degrees, the connections and the sort that its address names or, where it names none, from the defaults, as a load of that address does; and a unit test takes every page's address and fails for one that no link, form or move of another file of the site leads to, but for a short list of pages reached otherwise, each with its reason
- why: no page links to `/discover/me`, `/discover/user/{id}` or `/discover/story/{id}`, though the spec has the links; the reader of the use pass of 2026-12-24 looked everywhere with three accounts and found the address only in the spec, and a search of the code finds it only in the page's own file; it is the third page nothing leads to, after the account pages and the new chapter's, which every tier passed, since each opens a page by its address; the controls are only ever set from an address that names them, so a second root is searched with the first one's, seen by TA-0300's second look on 2026-12-28 in WebAssembly from /discover/user/8?sort=ByDegree&degrees=4 to /discover/story/238, which no link makes until these are there
- code: TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor, TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor, TheCanalaveLibrary.Tests.Unit
- added: 2026-12-24

### TA-0407 · bug · Deep Dive's panel is empty for whatever a reload brought back
- do: a node of a Deep Dive tree brought back from the device opens the same panel as before the reload, with its story's or member's card and the recommendation it was reached by, and shows the same picture in the tree
- why: the panel takes the story and the recommendation only from what was read as the node was added, which the device does not keep, so it says `Reached via Hidden Gem` and nothing else; seen by the reader of the use pass of 2026-12-24 after two reloads in WebAssembly, where a member's node showed a bare letter in place of the avatar too
- code: TheCanalaveLibrary.SharedUI/Discovery/DeepDiveTab.razor, TheCanalaveLibrary.SharedUI/Discovery/ManualTreeStore.cs, TheCanalaveLibrary.Server/Discovery/ServerManualTreeSearchReadService.cs
- added: 2026-12-24

### TA-0409 · bug · A notification of an announcement, a spotlight slot or a checked account opens nothing
- do: the notification of a site announcement names the announcement and opens it, that of a granted spotlight slot opens the page where the slot is used, and those of an outside account verified or refused open the settings' section on it
- why: these types carry no address, though the first holds the announcement's id and the others have a page of their own, so the click leaves the reader where they were; seen by the reader and the moderator of the use pass of 2026-12-24, in the bell and on /notifications, the outside account by reading
- code: TheCanalaveLibrary.Server/Notifications/NotificationEnricher.cs, TheCanalaveLibrary.SharedUI/Notifications/NotificationPresenter.cs
- added: 2026-12-24

### TA-0410 · bug · The notification settings offer notifications that the site never sends
- do: the notification settings list only what the site sends, and a new story by someone followed, which is to be built; a new recommendation by someone followed, a new favorite, a new follower of a story, a highlighted recommendation and one that helped a reader are listed once something sends them
- why: nothing makes a notification of these types nor of a new story, and `.claude/rules/cross-cutting/product.md` leaves the others unbuilt until someone asks, but the settings describe each as if it came; the reader of the use pass of 2026-12-24 waited for three of them and its author for a followed author's new story three times
- code: TheCanalaveLibrary.Server/Notifications/ServerNotificationReadService.cs, TheCanalaveLibrary.SharedUI/Notifications/NotificationSettingsPage.razor, TheCanalaveLibrary.Server/Data/Configurations/NotificationConfigurations.cs
- added: 2026-12-24

### TA-0415 · bug · A claim on a report that another moderator has, and a story already in the group, are answered as if they went through
- do: a moderator who claims a report that another has claimed since is told who has it, and the queue's row names the moderator who has a claimed report; and a story added to a group that holds it already is said to be there; both as DF-0053 has it, and acting on another moderator's claimed report stays allowed
- why: both writes leave what is stored as it was and answer nothing, so two moderators work on one report, and a member sees the panel close as after an add; the claim seen by the moderator of the use pass of 2026-12-24 with two accounts, the group's story twice by its reader
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Core/Moderation/IModerationWriteService.cs, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Core/Groups/IGroupWriteService.cs, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor
- added: 2026-12-24

### TA-0416 · bug · On a phone the header's menus and a card's menu open past the edge of the screen
- do: every menu and panel that opens from a button stays inside the window at every width from 320 pixels up, and where it is taller than the window, as on a phone held on its side, it scrolls by itself so that its last entry can be reached; a list's name of any length wraps or is shortened inside the card's `Add to list`
- why: they are hung from their button's right edge with a width of their own and no height limit, and the page does not scroll to the left; seen by the reader and the visitor on a phone of the use pass of 2026-12-24: at 375 the notifications' panel lost the start of every line and the Write menu read `w Story`, at 320 New Story, New Group and New Series could not be seen at all, at 667 by 375 Log out and Settings lay below the screen, and a list's name of 140 letters took a card's whole menu off the left edge
- code: TheCanalaveLibrary.SharedUI/Layout/CreateMenu.razor, TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor
- added: 2026-12-24

### TA-0417 · bug · A moderator cannot open the story they are asked to approve, nor one that was taken down
- do: a moderator who follows a link of a moderation page to a story, one that waits for approval or was taken down, can read it with its chapters, whatever its status, and is told which of the two it is; nobody else sees more than now, and its author's rights stay as they are
- why: the reads of a story and its chapters leave out what is not public for everyone but the author, so the queue's own links answer Page not found and a story can only be approved or rejected unread; seen by the moderator of the use pass of 2026-12-24 with both staff accounts, for three pending stories and one just hidden
- code: TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Server/Stories/StoryVisibilityGuard.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterReadService.cs, TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, .claude/skills/canalave-conventions/content-safety.md
- added: 2026-12-24

### TA-0419 · bug · A member is never told why they were warned, suspended or banned, nor what was taken down
- do: a member whose content was taken down reads which it was and the reason given, and one warned, suspended or banned reads the reason, in the notification, in the banner and where a sign-in is refused, with the day and time a suspension ends; the moderator's name stays out of all of it, and the boxes in which a moderator writes such a reason say that the member will read it
- why: the reason the form requires reaches only the moderators' own pages, though the conventions have the author told why; a removal's notice names nothing and leads nowhere, and only a rejected story's reason is shown; seen by the moderator of the use pass of 2026-12-24, looking as the two members they had acted on
- code: TheCanalaveLibrary.Server/Notifications/NotificationEnricher.cs, TheCanalaveLibrary.SharedUI/Notifications/NotificationPresenter.cs, TheCanalaveLibrary.SharedUI/Layout/AccountStatusBanner.razor, TheCanalaveLibrary.Server/Identity/CanalaveSignInManager.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Moderation/AccountActionPanel.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor
- added: 2026-12-24

### TA-0420 · bug · The report queue does not show what a moderator has to decide on
- do: a row of the queue, and the panel in which it is acted on, show whose content is reported, the content itself, a comment, a recommendation or a private message by its text, a link to where it stands, whether it is hidden already, and what the reporter wrote; the panel names the account a warning, a suspension or a ban would land on
- why: the reporter's notes show only in the reported person's history, which the queue does not link to; a comment and a blog post have no link and no author, a recommendation reads `Recommendation on Story#3` and a message `Private Message #3`, with `Warn on Private Message #3` over the panel; seen by the moderator of the use pass of 2026-12-24 with both staff accounts; that a comment shows its markup is TA-0064's; content taken down before stands in the queue like any other, so a moderator who presses Hide content on it writes a reason that, since TA-0558 of 2026-12-30, stays on the reports alone, and is not told so
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationReadService.cs, TheCanalaveLibrary.Core/Moderation/ModerationDtos.cs, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/AccountActionPanel.razor
- added: 2026-12-24

### TA-0421 · bug · Hiding a comment hides the replies other people wrote to it
- do: when a comment is taken down, the replies to it that nobody took down are still shown, as comments of their own, as they are once a comment is deleted; the same for a chapter's, a blog post's, a group's and a profile's comments
- why: a page of comments is read as its top comments and then the replies to those, so a reply whose parent is hidden belongs to nothing that is read; seen twice by the moderator of the use pass of 2026-12-24 on /story/1/1, where another member's reply went with the reported comment
- code: TheCanalaveLibrary.Server/Comments/ServerCommentReadService.cs
- added: 2026-12-24

### TA-0426 · polish · The spotlight's story search offers stories that cannot be spotlighted
- do: the search on the Community Spotlight page leaves out the member's own stories and those that are not public
- why: the page says `any public story except your own`, and the search finds the member's own ones, drafts included, which the booking refuses only as its last step; seen by the moderator of the use pass of 2026-12-24, looking as an author
- code: TheCanalaveLibrary.SharedUI/Spotlight/SpotlightRedemptionPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryTitlePicker.razor, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- added: 2026-12-24

### TA-0430 · bug · A closed poll tells those who did not vote that they will see its results after they vote
- do: a poll whose results are shown after voting shows them to everyone who may see the poll once it has closed
- why: whoever has no vote by then can never cast one, so the results stay hidden from them for good under `Results are shown after you vote.`; seen by the author of the use pass of 2026-12-24 with two other accounts on two polls
- code: TheCanalaveLibrary.Core/BlogPosts/PollRules.cs, TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor
- added: 2026-12-24

### TA-0432 · bug · A refused save of the story form, or of a reply, says why where the author is not looking
- do: a save refused by the story form shows what is wrong in view from the button pressed, or takes the author to it, and a refused reply says so at the reply's own box; the same for every other form longer than the screen that a search finds with its message at the other end
- why: the story form's button stands at its foot and its messages at the top and beside the fields, about 1,200 pixels higher, so the button seems to do nothing, and a reply's refusal stands under the box for a new comment at the foot of the page; seen by the author and the visitor on a phone of the use pass of 2026-12-24; the same mistake as TA-0165, TA-0073 and TA-0301
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor
- added: 2026-12-24

### TA-0434 · bug · A story made mature stays in a group and a folder that allow no mature stories
- do: a story whose rating rises above what a group or a folder allows is shown there no longer, nor is one that a group's lowered limit shuts out, and its author is told on that save which groups it no longer fits
- why: the limit is asked only as a story is added, so a group that says `Only E and T rated stories can be added` shows a mature one to all who have mature content on and counts it for the rest; seen by the author of the use pass of 2026-12-24 with a story raised from E to M, the group's lowered limit by reading
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupReadService.cs, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor
- added: 2026-12-24

### TA-0437 · bug · An author cannot take back the approval of a lineage link to their story
- do: the Story Lineage page lists the links to one's own stories that one has approved, each with a way to take the approval back, and the write behind it takes back an approval that still stands, and its count with it
- why: the page offers an answer only while the request waits, and says `No pending requests.` once it is approved, and the service refuses Reject on an approved link, so that a page opened before another tab approved the request does not undo the approval; nothing takes one back, and a link approved by mistake stands for good on another author's story; seen by the author of the use pass of 2026-12-24
- code: TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor, TheCanalaveLibrary.Server/Stories/ServerStoryLineageReadService.cs, TheCanalaveLibrary.Core/Stories/IStoryLineageReadService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryLineageWriteService.cs, TheCanalaveLibrary.Core/Stories/IStoryLineageWriteService.cs, TheCanalaveLibrary.Server/Stories/StoryLineageEndpoints.cs, TheCanalaveLibrary.Client/Stories/ClientStoryLineageWriteService.cs
- added: 2026-12-24

### TA-0438 · bug · On a phone a conversation can hardly be read, and a reply of a few lines cannot be sent
- do: on /messages at phone widths, upright and on its side, the messages of an open conversation have the room of a page, and the reply box and Send Reply can be reached whatever is typed and whatever notice or refusal stands over the box, with a way back to the list of conversations
- why: the list, the messages and the reply box share one box of a fixed height that does not scroll, so what they need is cut off; seen by the visitor on a phone of the use pass of 2026-12-24: at 375 by 667 the messages had a strip of 24 to 46 pixels, one typed paragraph pushed Send Reply below the screen, and at 667 by 375 it lay there before anything was typed; the notice that a conversation stays open for the reply typed in it does the same with one line typed: seen by TA-0523's correctness reviewer on 2026-12-27, at 375 by 667 Send Reply then lay from 690 to 722, below the box's end at 651, where a touch does not reach it, while at 390 by 844 it does; a refused reply's message stands in the same place, by reading
- code: TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Messaging/MessageThread.razor, TheCanalaveLibrary.SharedUI/Messaging/MessageComposer.razor
- added: 2026-12-24

### TA-0439 · bug · On a phone the rows of several lists have no room left for the name they are about
- do: at every width from 320 pixels up a row shows enough of its name to tell it from the next, its date, counts and buttons going under it where they do not fit beside it, and no row makes the page scroll sideways; this holds for the chapters of a story's page, a group's Manage Folders, a profile's vouches, the stories of a series' editor, the box for a new list's name, and the tags' and characters' rows of the story form
- why: the buttons and facts of these rows keep their width and the name gets what is left; seen by the visitor on a phone of the use pass of 2026-12-24: at 375 no folder in Manage Folders showed its name beside Rename and Delete and a chapter read `Cha...`, at 320 no chapter and no vouched member had a name at all, a series' story had 33 pixels, a new list's name showed three letters, a tag's `+ add details` hung past the edge, and Bulbasaur stood in three lines
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/Following/VouchList.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/MyListsPage.razor, TheCanalaveLibrary.SharedUI/Stories/CharacterEntry.razor, TheCanalaveLibrary.SharedUI/Stories/FlatTagOverlayEntry.razor
- added: 2026-12-24

### TA-0440 · bug · A menu that opens inside a box of its own is cut off at the box's edge
- do: a menu that opens from a button shows all its entries also where the button stands in a box that hides or scrolls what goes past its edge: the download menu of every chapter on a story's page, the last one's too; the menu of a saved tag selection, which leaves the button that opened it where it was pressed; and, in the panel that Deep Dive opens on a node and in Explore's list of connections, beside the last one there too, the menu beside a member and a story card's menu with `Add to list` open in it
- why: the chapters stand in a box that hides what goes past its edge, so of the last chapter's six formats only EPUB could be reached, and the saved selections in one that scrolls, 70 pixels high with one selection, where Rename, Make private and Delete were out of sight with nothing to show it; seen by the visitor on a phone of the use pass of 2026-12-24, both boxes being the same on a wide window by reading; the tree search's places were seen in the browser on 2026-12-30 but for a story's card in Deep Dive's panel, which is by reading: that panel is only as high as a member's card, so `View Profile` showed its upper edge alone and Report lay out of sight, in Explore a story's last `Favorited by` lost most of the menu, and the last story card's, with twelve lists, ended 101 pixels below the box, `+ New list`, `Download` and `View stats` with it; the layer that closes a card's menu at a press beside it lies over the box, so that by reading neither the wheel nor a finger scrolls to the rest; taken out of the bundle of TA-0345, being more than three product files with these places, two of them cards that other pages rest on; tried there for the first two menus: the chapters' box keeps its corners without hiding anything where its first and last row take them, and a saved selection's menu that opens in its row and takes the focus is scrolled to, but the dialog is centred and grows with it, which moved the button up by 65 pixels, so that a second press at the same place fell on `Rename / edit note`; TA-0416 changes the menus of both cards too
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/Discovery/DeepDiveTab.razor, TheCanalaveLibrary.SharedUI/Discovery/ExploreTab.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor
- added: 2026-12-24

### TA-0442 · bug · A poll's option and a message's subject are cut to one line and can be read whole nowhere
- do: a poll's options are shown whole, before and after voting, and a conversation's subject is shown whole in the conversation itself
- why: both are shortened with an ellipsis and nothing opens the rest, so a voter chooses between texts they cannot read and neither side of a conversation can read its subject; seen by the visitor on a phone of the use pass of 2026-12-24 at 320, 375 and 667 pixels, any longer text on a wide window by reading
- code: TheCanalaveLibrary.SharedUI/BlogPosts/PollView.razor, TheCanalaveLibrary.SharedUI/Messaging/MessageThread.razor
- added: 2026-12-24

### TA-0448 · polish · Most disabled buttons keep the ordinary cursor
- do: every disabled button shows the not-allowed cursor by one rule in `app.css`, beside the focus ring's, and the Disabled recipe in `layer4-style.md` and the classes that repeat the cursor drop it; and the label around a checkbox or a radio that is disabled is dimmed with it and has the same cursor
- why: the recipe asks for the cursor beside the dimming, and most of the site's `disabled:opacity-50` buttons leave it out; found by TA-0428's fidelity reviewer on 2026-12-24; the labels by TA-0463's second look on 2026-12-25, where those of /settings and Discover stayed bright, with the hand of a link, while the page was held
- added: 2026-12-24

### TA-0450 · bug · A member is told of a reply that they cannot open
- do: a reply posted where the person replied to can no longer read it sends them no `replied to your comment`: one the owner posts on their wall while it is off or their profile is private, and one an author posts under a profile post or a chapter of theirs that readers cannot open; a reply on something hidden only by its rating or a group's audience is still told
- why: the notification goes to the parent comment's author whatever they may see, so it announces what nobody but its writer can read, and with no link; a private author's new post already tells nobody, for the same reason; found by reading by TA-0058's builder on 2026-12-24 and seen that day by its correctness reviewer, whose reply as the owner of a wall that is off stood in the other member's /notifications with no link, the other places by reading; older than that item
- code: TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Profiles/ProfileVisibilityGuard.cs
- added: 2026-12-24

### TA-0452 · polish · The site's own words stand straight on the page background in some places
- do: no line of the site's own text stands straight on the page background, as `.claude/rules/layers/style.md` has it for wayfinding and empty states: the profile page's empty tabs and its `Verify me elsewhere` line, the comment section's and the recommendation section's loading and empty lines, and the others a search of the pages finds, sit on a plaque or in a container
- why: these are bare paragraphs in a tab body or section that has no surface of its own; found by TA-0058's fidelity reviewer on 2026-12-24, the profile page's by its markup and the two sections' by its finisher's reading, older than that item, whose own notice stands in a container
- added: 2026-12-24

### TA-0454 · polish · Some buttons are named to a screen reader and to voice control by other words than they show
- do: a button that shows words or a number is named by them, or by a name that holds them as they are shown: the submit buttons of the story, chapter and announcement forms; `+ Add link` and `Delete story…` in the story editor; `Unpublish instead` in the story's delete dialog; `Clone to my lists` on a list's page; `Recommend this story`; on a recommendation's card `Mark as Hidden Gem`, `Spotlight`, `Request revision` and `Saved for later`; `Yes, it helped` under a recommendation; and the likes of a comment and of a recommendation, whose names leave out the count beside the heart, and of a blog post, which has no name but the heart and the count and does not tell whether it is on; a button on a component with a text editor keeps an `aria-label`, as testing.md asks, made of what it shows, as the blog-post form's is; and while its save is on its way a button that shows `Saving…` is named so, the blog-post form's too
- why: a fixed `aria-label` replaces what the button shows, so `Create Story` is read as `Save story properties`, saying what is on the button does not press it, and no screen reader hears how many likes there are; found by TA-0059's builder, reviewers and finisher on 2026-12-24 by comparing the `aria-label` of every button and link in the .razor files with what it shows; `Saving…` by TA-0059's second look the same day, by reading; a blog post's like by TA-0521's second look on /blog/2 on 2026-12-27
- code: TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryDeleteDialog.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPropertiesForm.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationCard.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationHelpfulPrompt.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor
- added: 2026-12-24

### TA-0456 · bug · An author-only action answers a hidden item's id otherwise than one that does not exist
- do: an edit, a delete or another action that only an item's author may take answers an id the caller may not see (a draft or removed story or chapter, an unpublished post, a comment or a recommendation on something hidden) as not found, as it answers one that does not exist
- why: these load the item without the visibility rules and refuse anyone but its author with 403, so a signed-in caller who counts up the ids can tell a taken one from a free one, though nothing of the item is told or changed; seen by TA-0451's correctness reviewer on 2026-12-24 on the deletes of a comment on a private wall and of a recommendation of a hidden story, the others by reading; older than that item
- code: TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Recommendations/ServerRecommendationWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs, TheCanalaveLibrary.Server/Stories/ServerStoryArcWriteService.cs, TheCanalaveLibrary.Server/Stories/ServerExternalVerificationWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterReadService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostWriteService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerBlogPostReadService.cs, TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs
- blocked: won't fix: only someone sending requests by hand on ids that are not theirs learns it, and only that an id is taken, which the ids' order tells anyway, while the fix asks every owner check in these services, and each one written later, to ask first whether the caller may see the item, 2026-12-24
- added: 2026-12-24

### TA-0458 · bug · What is too large for one request is answered in the browser as a failure of the site, not with the limit
- do: in WebAssembly a save, a re-split or an upload past its endpoint's body ceiling is told to the member as too large, with the limit, on every endpoint, as the server's 413 says it; and the import's own refusal for size tells a member whose import is a single chapter to split the document, not to remove some of its chapters
- why: the server answers before it has read the body and closes the connection, so a browser still sending it mostly reports a reset connection, and the page says `Something went wrong on our end. Please try again.`, which no retry gets past; seen by TA-0043's correctness reviewer on 2026-12-24 with posts from the page, three tries each: 31 MB to the chapter create, the import's commit and its re-split never brought the 413, and 2 MB to a chapter's comments brought it once in three; older than that item, which has the client weigh an import's commit alone before it is sent; the test that reads the 413 runs on the test host, where no connection is closed; the single chapter by TA-0043's second look, by reading
- code: TheCanalaveLibrary.Server/Http/RequestBodyLimits.cs, TheCanalaveLibrary.Client/Http/ClientHttpHelpers.cs, TheCanalaveLibrary.Client/Http/ServerFaultHandler.cs, TheCanalaveLibrary.Client/Chapters/ClientChapterWriteService.cs, TheCanalaveLibrary.Tests.Integration/RequestBodyLimitsTests.cs
- added: 2026-12-24

### TA-0459 · bug · A large upload over a slow connection is given up after 100 seconds, though it is still being sent
- do: in WebAssembly the time a request may take leaves room for sending its body over a slow connection, so that a file or an import the site's limits allow can be sent however large it is, while a request the server never answers still ends in a message
- why: the client's one limit runs from the start of the sending, so an import file of 20 MB needs about 1.7 Mbit/s of upload and an import's commit at its ceiling about 2.4, and below that every try ends the same way, as `Something went wrong on our end. Please try again.`; found by TA-0043's correctness reviewer on 2026-12-24 by reading, not driven; the files' older than that item, and the commit's since it, which sends an import's chapters in one request where each had one of its own
- code: TheCanalaveLibrary.Client/Http/ServerFaultHandler.cs, TheCanalaveLibrary.Client/Import/ClientContentImportService.cs, TheCanalaveLibrary.Client/Chapters/ClientChapterWriteService.cs
- added: 2026-12-24

### TA-0460 · bug · A cloned list shows its stories in another order than the list it was cloned from
- do: a clone of a list shows its stories, sorted by the date they were added either way, in the order the source showed them to whoever cloned it, and its dates stay those of the clone
- why: a clone gives every story the same date added, so both sorts by date fall back to the stories' ids; seen by TA-0344's correctness reviewer on 2026-12-24 in the running app, where stories added in the order 5, 1, 4, 2 stood as 5, 1, 4, 2 with the oldest first and their clone as 1, 2, 4, 5 under both sorts
- code: TheCanalaveLibrary.Server/CustomLists/ServerCustomListWriteService.cs, TheCanalaveLibrary.Core/CustomLists/ICustomListWriteService.cs
- added: 2026-12-24

### TA-0461 · bug · A story with many characters and pairings does not open in its editor
- do: the editor opens every story that the limits on its lists allow in about the time a small one takes, and neither its read nor the story page's multiplies the rows of a story's lists by one another
- why: each reads all the lists of a story in one query, whose rows are the product of the tags, the characters, the pairings' members and the links, and the editor's counts the characters twice; seen by TA-0344's correctness reviewer on 2026-12-24 on a story of 30 characters, 20 tags and 60 pairings with 177 members, within the limit of 100 rows a list, whose 3,186,000 rows ended in six timeouts of 30 seconds and a failed page; one of 12 characters, 12 tags and 25 pairings took 2.4 seconds, and an ordinary one is not affected
- code: TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- added: 2026-12-24

### TA-0462 · bug · The series on a story's page, and the mature stories a list says it holds back, can change places between two visits
- do: the boxes of the series a story belongs to, and the cards of the mature stories that a public list holds back, stand in the same order on every visit until what they show is changed
- why: both reads name no order, so the rows come as the table holds them, and a write of one of them, such as another place for the story in one of its series, moves it; found by TA-0344's finisher on 2026-12-24 by reading, not run
- code: TheCanalaveLibrary.Server/Series/ServerSeriesReadService.cs, TheCanalaveLibrary.Server/CustomLists/ServerCustomListReadService.cs
- added: 2026-12-24

### TA-0465 · polish · The path of an automatic tree search does not name its root where that is a mature story the reader has opened
- do: the path under a result names the story the search starts from wherever the page's header does, a mature one the viewer has revealed too; any other story the viewer may not see stays an ellipsis
- why: the labels come from `GetNodeDisplaysAsync`, whose rating filter does not look at reveals, while the root honours them by `.claude/rules/features/content-gate.md`; seen by TA-0019's second look on 2026-12-24 on /discover/story/4, where the header named the story and the path showed `…`
- code: TheCanalaveLibrary.Server/Discovery/ServerTreeSearchReadService.cs
- added: 2026-12-24

### TA-0466 · polish · A screen reader is not told that a report was sent
- do: the report dialog's confirmation is announced, as its refusals are, and the keyboard's focus stays in the dialog once the Submit button has gone
- why: `Your report has been submitted. Thank you.` is a plain paragraph with no live region, and the focused button goes in the same render; seen by TA-0451's second look on the circuit on 2026-12-24 by a query for `role`, with no screen reader run
- code: TheCanalaveLibrary.SharedUI/Moderation/ReportDialog.razor
- added: 2026-12-24

### TA-0467 · polish · Small leftovers in the tests
- do: `RestoredDraftTests` writes `BlogPost = new(` with its space, and `StoryTaggingTests` no longer writes `UPDATE story_character_pairings SET priority = priority`, which guards nothing, or has a line that fails without the order of a story's pairings; `CompletionProducerTests` no longer says that `MarkStartedAsync` is the sole producer of the StoriesInProgress increment, which a chapter's read mark moves too; and the cases of `CopyNames.Disambiguate` in `CustomListValidationsTests` hand it a set that tells capitals apart, as both its callers do; and the two tests of `LostBrowserCallTests` that leave a browser call lost for good, `AScriptWhoseStartIsLost_IsStartedAgain`, in both its cases, and `AMapWhoseGesturesAreLostOnTheWay_GetsThemAgain`, answer it at their end, since the page goes on making it for the rest of the tier's run; and `ChapterPropertiesFormTests` compiles without its CS8625 warning
- why: left by TA-0431, TA-0344 and TA-0357, seen by their second looks on 2026-12-24, and by TA-0283, seen by its own on 2026-12-25, and by TA-0364 and TA-0483, seen by theirs on 2026-12-26
- code: TheCanalaveLibrary.Tests.RazorComponents/RestoredDraftTests.cs, TheCanalaveLibrary.Tests.Integration/StoryTaggingTests.cs, TheCanalaveLibrary.Tests.Integration/CompletionProducerTests.cs, TheCanalaveLibrary.Tests.Unit/CustomListValidationsTests.cs, TheCanalaveLibrary.Tests.RazorComponents/LostBrowserCallTests.cs, TheCanalaveLibrary.Tests.RazorComponents/ChapterPropertiesFormTests.cs
- blocked: small, for the batch outside the run, 2026-12-24
- added: 2026-12-24

### TA-0468 · ruling · A tag opens the stories that carry it
- do: a tag on a story's card and page, and one in the tag directory, is a link to Discover showing the stories that carry it, with that tag in the filter as if it had been picked there, at an address that can be shared; a chip that a form or a filter offers to take off is no link
- why: nothing leads from a tag to its stories but typing its name again into the matching filter; missed by two visitors of the use pass of 2026-12-24, the reader and the one on a phone, and seen by its newcomer
- code: TheCanalaveLibrary.SharedUI/Tags/TagChip.razor, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor
- source: .claude/rules/features/discovery.md
- added: 2026-12-24

### TA-0469 · ruling · A follower is told when a person they follow publishes a new story
- do: the first time a story is published, by its author or by a moderator's approval, everyone who follows the author with alerts on gets one notification that opens the story, as the settings for that type say; its rating keeps no follower from being told, as `.claude/rules/features/content-gate.md` has it, and publishing it again tells no one
- why: the settings describe the type and nothing sends it; waited for three times by the author of the use pass of 2026-12-24, whose new chapters and blog posts did notify
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Notifications, TheCanalaveLibrary.Core/Notifications/NotificationType.cs
- source: .claude/rules/features/notifications.md
- added: 2026-12-24

### TA-0470 · ruling · A member can open the list of the people they follow
- do: a member opens, from their own profile's count of people followed, the list of them, each with a link to their profile and the Follow control; the list is the member's own to see, and everyone else sees the count alone, as now
- why: the count is plain text and the Following shelf holds stories only, so a member can find someone they follow by name alone; missed by the reader of the use pass of 2026-12-24
- code: TheCanalaveLibrary.SharedUI/Following, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Profiles/UserStatsBlock.razor, TheCanalaveLibrary.Core/Following/IFollowingReadService.cs, TheCanalaveLibrary.Server/Following
- source: .claude/rules/features/following.md
- added: 2026-12-24

### TA-0471 · ruling · A moderator can undo a removal
- do: from the report that hid it, and from what they see of a hidden story, comment, blog post or recommendation, a moderator can put it back after a confirmation that asks for a reason; the flag goes with its date and reason, the report stays resolved, the moderation history says who put it back and why, and the author is told; a hard delete cannot be undone and offers nothing
- why: Hide content has no way back, so a removal made by mistake stands until someone edits the database; missed by the moderator of the use pass of 2026-12-24; what a moderator sees of hidden content is TA-0417's; the report that hid the content is not told apart in what is stored from a later one that the standing takedown answered (TA-0558), whose reason the takedown does not hold
- code: TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Core/Moderation/IModerationWriteService.cs, TheCanalaveLibrary.Server/Moderation/ModerationEndpoints.cs
- source: .claude/rules/features/moderation.md
- added: 2026-12-24

### TA-0474 · bug · A chapter published while its reader was on the story is never marked New
- do: a chapter published after the reader's story page or chapter page was read carries the New mark on their next visit to the story, where its place in the list allows one, also when they have read on or marked chapters on that page since
- why: New goes by the time of the reader's last mark or reading in the story, which every scroll and every press moves on, so a chapter that came in before it counts as known; the mark was settled so on 2026-07-12, published after that time and every earlier chapter read or itself New (`.claude/audit/Chapters.md` in commit 4c878031), so the reason for it is to be found before the first half is changed, and the second half stays; seen by TA-0285's builder in WebAssembly on 2026-12-24, where a third chapter published while the story's page was open stood without New after Mark all read had marked the first two
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterReadService.cs, TheCanalaveLibrary.Core/Chapters/ChapterListSegmenter.cs, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor
- added: 2026-12-24

### TA-0485 · polish · Two scans of the source each hold the expression that cuts a file into its methods
- do: `UnlockedReplacementTests` takes a source's methods and their names from `SplitSaveTests.MethodsWhere`, and holds neither expression itself
- why: the two copies say one thing and would have to change together; found by TA-0479's lean reviewer on 2026-12-24 and left by its finisher, since `SplitSaveTests` was TA-0478's to change in the same step
- code: TheCanalaveLibrary.Tests.Unit/UnlockedReplacementTests.cs, TheCanalaveLibrary.Tests.Unit/SplitSaveTests.cs
- added: 2026-12-24

### TA-0487 · bug · A story's start or completion that fails to be stored while its reader scrolls is not tried again on that visit
- do: the reading page stores that the story was started, or completed, again at the next report of the scroll when the write before it failed
- why: the page notes each as done before it sends it, so one request lost on a poor connection leaves a story read to its end neither started nor completed until the chapter is opened again, and nothing says so; found by TA-0357's builder on 2026-12-24 by reading, not run
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor
- added: 2026-12-24

### TA-0490 · bug · A custom name that holds a letter which .NET and the database put in lower case differently is neither pointed out as an official tag nor linked to one
- do: the story editor finds the official tag of the custom name typed, or the tag that name is linked to, whatever letters it holds, the name typed being put in lower case as the stored ones are; and linking such a name to a tag invites its authors, lists its stories and shows on its group and on the adoption page, as it does for any other name
- why: `FindOfficialTagByNameAsync` puts the name in lower case in .NET, which leaves `İ`, `ẞ` and the Kelvin sign as they are, and compares it with what the database made of the tag's name or of the linked one, so the tag `İlek` is not found for `İlek` and the author is not told of it; seen by TA-0283's finisher on 2026-12-25 in a throwaway integration test, and hidden on a Windows Postgres, which leaves these letters as they are too; `ServerFanonWriteService` stores a link under the name so lowered as well, seen by that item's second look the same day over the API on a database of its own with the C.UTF-8 locale, where two authors used `Tarla` and `İlek` alike and linking the first invited both, the second nobody, with an empty list of stories; the group's and the adoption page's missing link by reading
- code: TheCanalaveLibrary.Server/Tags/ServerFanonReadService.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs
- added: 2026-12-25

### TA-0492 · bug · What now and then aborts a load of the smoke tier is not known
- do: no load of the smoke tier is aborted: the cause of the next one is found from its record and fixed; first every `chrome-<n>.log` beside the tier's built test DLL is copied away, since the tier's next run writes over them; the failure's text says when the page was asked for, answered and given up, which other pages the tier had open, and the last lines that are Chrome's own in that page's Chrome, whose log it names; `Terminating current process after 60 seconds with no connection` means that a page's process never reached its browser, `Network service crashed or was terminated` that the network's process ended; with neither line the log does not tell, since a page that was closed and one whose process was killed fail with the same error
- why: three loads were aborted, on 2026-12-08, 2026-12-16 and 2026-12-17, in tests that ran for 18, 23 and 16 s where they take 2 to 4, all among the first seven of the WebAssembly revisits, and none was seen with Chrome's log; the presumed cause is Chrome's limit of 15 s on a page's process that has no connection to its browser, which TA-0132 raised to 60 s, so that a stall between the two now passes and leaves nothing on record; that limit gave the same error where the browser was frozen for 17 s within 8 ms of the start of the page's process, but only with Chrome's spare process turned off by `--disable-features=SpareRendererForSitePerProcess`, which the tier does not pass: with the tier's flags nine loads of nine passed the same freeze; in a full run of the tests the slowest start of a process took about half a second, and on one core about 3.5 s, so what could hold a browser for 15 s is not known either
- code: TheCanalaveLibrary.Tests.Smoke/SmokeBrowser.cs
- blocked: until a load of the smoke tier is aborted again, 2026-12-26
- added: 2026-12-26

### TA-0493 · polish · The component tests run on a bUnit with three faults that later versions have mended
- do: the component tests use bUnit 2.13.3 or later, with AngleSharp on one version in the two projects that pin it, and `WaitingEvents.LeaveAsync` goes, a test disposing its components with bUnit's own method again
- why: by its changelog, bUnit 2.7.2 can hand a test the elements of the render before where a timer draws the page while they are parsed, whose click then fails, and disposes nothing while the renderer's dispatcher is busy, both mended in 2.12.5; and a `WaitFor` call whose first check passes keeps its page in memory until the wait's time is over, mended in 2.13.3, which counts since TA-0364 raised that time from a second to a minute; read by TA-0364's builder and two of its reviewers on 2026-12-26, who worked round the second, saw the first in no run and did not measure the third
- code: TheCanalaveLibrary.Tests.RazorComponents/TheCanalaveLibrary.Tests.RazorComponents.csproj, TheCanalaveLibrary.Server/TheCanalaveLibrary.Server.csproj, TheCanalaveLibrary.Tests.RazorComponents/WaitingEvents.cs
- added: 2026-12-26

### TA-0494 · bug · Some integration tests and one smoke test fail where a step takes some seconds on a busy machine
- do: no integration or smoke test fails for how long one of its steps takes: `UserActivityFlushTests.Flush_NeverRegressesAnEarlierStamp` compares the stamp with the one it stored, not with the clock five seconds on; `IntegrationTestBase.WaitUntilAsync`, the ten seconds of `TagWriteServiceTests.UpdateTagAsync_ParentHeldByARowBeingStored_DoesNotWaitForIt`, the thirty in which the two fixtures reset the database and start Garage, and the thirty of the smoke tier's sign-in with a second factor last a minute or more; and each still fails where the site waits for good or a stamp goes back
- why: the same mistake as TA-0364's and TA-0491's in the tiers they do not name; by reading, by TA-0364's correctness reviewer and finisher on 2026-12-26, never seen
- code: TheCanalaveLibrary.Tests.Integration/UserActivityFlushTests.cs, TheCanalaveLibrary.Tests.Integration/IntegrationTestBase.cs, TheCanalaveLibrary.Tests.Integration/TagWriteServiceTests.cs, TheCanalaveLibrary.Tests.Integration/PostgresFixture.cs, TheCanalaveLibrary.Tests.Integration/GarageFixture.cs, TheCanalaveLibrary.Tests.Smoke/PageLoadTests.cs
- added: 2026-12-26

### TA-0495 · bug · The smoke tier's server revisits fail on a machine so slow that WebAssembly is ready before the page asks how to render
- do: `ServerRevisit.PageLoads` loads each page in server mode however slow the machine is
- why: with all six classes of the tier on one core, each of the four that ran failed with `rendered by WebAssembly, expected Server`, while the other classes' loads passed; never seen in a full check; seen by TA-0132's builder on 2026-12-26; by reading, a revisit has the bundle in its HTTP cache, so clearing Blazor's `blazor-resource-hash` entry does not keep the runtime from being ready first
- code: TheCanalaveLibrary.Tests.Smoke/SmokeBrowser.cs, TheCanalaveLibrary.Tests.Smoke/PageLoadTests.cs
- added: 2026-12-26

### TA-0506 · polish · A poll option's row in the editor is told apart by an object that the API's type holds for it alone
- do: `PollOptionEditDto` is a class whose text can be set, as `StoryExternalLinkEditDto` is, so that the poll's form keys a row by its option, writes the text on it and removes it, and `Row`, its `JsonIgnore` and the form's two look-ups by it go; the server's cleaning sets the text on the options it was given instead of copying them
- why: `Row` serves the form alone, on a type that crosses the API; the cleaning has to change with it, since on a circuit the options it is given are the form's own, and copies would make each row anew when a save is refused and lose what is being typed in one; found by TA-0505's lean reviewer on 2026-12-26 and left by its finisher, since `ServerPollWriteService` was TA-0483's to change in the same step; by reading
- code: TheCanalaveLibrary.Core/BlogPosts/PollEditDto.cs, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.Server/BlogPosts/ServerPollWriteService.cs
- added: 2026-12-26

### TA-0510 · bug · A double click on a button that opens a menu or a part of the page closes it again on a slow connection
- do: a press on a button that opens and closes a part of the page does what it would have done when it was drawn, so the second of two quick clicks on one that the browser still shows closed leaves it open: the account menu, the Create menu and the notifications in the header, the menu of a story's card with its downloads, the menu beside a member, Add to list, Load saved and the menu of each saved tag selection, `+ Add Story` on a group's page, the import's panel and its previews, an arc's chapters in a chapter list, the mature titles that a page leaves out, and a fanon name's stories
- why: on a circuit the browser shows the answer a round trip after the press, and each of these turns over what the page holds by then, so the menu opens and closes, or never shows; nothing is stored or lost, so TA-0374 left them to an entry of their own, being too many files, when it corrected the buttons that store or pick something; found by its builder on 2026-12-26 by a search, and seen by its correctness reviewer that day on the account menu and the notifications, where two clicks 200 ms apart with 150 ms put on each way left nothing open; `OnOffButtonTests` of the unit tests lists those of them whose press hands on nothing, and each leaves that list once it is corrected, but it passes over an arc's chapters, whose press names the arc, and over Load saved, a saved selection's menu and a fanon name's stories, which do not say which way they stand
- code: TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Layout/CreateMenu.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Users/UserCard.razor, TheCanalaveLibrary.SharedUI/CustomLists/AddToCustomListMenuInner.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor, TheCanalaveLibrary.SharedUI/Import/ImportReviewPanel.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/ContentGate/MatureDisclosureLine.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor, TheCanalaveLibrary.Tests.Unit/OnOffButtonTests.cs
- added: 2026-12-26

### TA-0511 · bug · A story its author marks Completed while its reader is in the last chapter is not stored as completed when they reach the end
- do: reading to the end of a story's last published chapter marks the story completed where its author has marked it Completed by then, also when the page was read before that
- why: the reading page asks the server only where the story was Completed when the page was read, and the server, which decides at the write since TA-0473, would store it; the reader has to open the chapter again and read to its end for the story to count; ordinary people acting at one moment cause it; older than TA-0473, whose reviewers saw it on 2026-12-26 by reading, not run
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor, TheCanalaveLibrary.Core/Chapters/ChapterReadingDto.cs, TheCanalaveLibrary.Server/Chapters/ServerChapterReadService.cs
- added: 2026-12-26

### TA-0512 · bug · An edit of a poll still being stored when its voters are told of an earlier one counts as told
- do: an edit of a poll that was not yet stored when the sweep read the poll is told to the voters after a quiet half hour of its own, also where its time is earlier than the sweep's start: the sweep stamps the poll as told up to the edit it read (`LastEditedAt`), never up to its own start
- why: an edit takes its time before it is stored, and the sweep writes the time it began itself, so an edit whose time is the earlier one and that is stored after the sweep's read never comes up again; ordinary people acting at one moment cause it, and it costs a voter who opens the notification before the edit is in, who sees the poll without it and is never told; seen by TA-0475's correctness reviewer on 2026-12-26 by reading, not run
- code: TheCanalaveLibrary.Server/BlogPosts/PollEditNotificationSweeper.cs
- added: 2026-12-26

### TA-0515 · bug · The nightly count of reports can break off a notification being stored at that moment
- do: the nightly pass that corrects a counter kept on the accounts takes them by id before it changes them, as DF-0074 has every write of several accounts do, so that neither it nor a notification sent meanwhile is broken off; DF-0074's `code:` names the pass as well
- why: `CounterReconciler.ApplyAsync` changes the accounts in whatever order the database reads them, while since TA-0475 a notification holds its recipients' accounts by id until it is stored, so the two can wait for each other and the database rolls one back; seen by TA-0475's second look on 2026-12-26 in two sessions of psql, with the accounts stored in the opposite order: the notification was rolled back; it needs two accounts whose count has drifted and one notification to both in that moment, and by reading nothing is lost, since the notification is tried again and the pass runs again the next night
- code: TheCanalaveLibrary.Server/Profiles/CounterReconciler.cs, TheCanalaveLibrary.Server/Profiles/ContentCounterRecalculator.cs
- added: 2026-12-26

### TA-0516 · polish · A profile's stats say `1 followers` and `1 stories`
- do: each label of a profile's row of stats is in the singular where its number is 1
- why: the labels are always the plural, and a new member's profile, which shows its stats from the first day, meets a 1 in nearly each of them; seen by TA-0356's builder on 2026-12-26 in the browser on a member with one follower
- code: TheCanalaveLibrary.SharedUI/Profiles/UserStatsBlock.razor
- added: 2026-12-26

### TA-0524 · bug · A blog post's editor shows an empty Linked Story box while that story is taken down
- do: the editor of a blog post whose linked story a moderator has taken down shows which story the post links, by its title, and that readers do not see it, with `— none —` to take the link off; a save that leaves the box alone keeps the link, as it does now
- why: the box offers the author's stories without those taken down, so nothing in it is selected and the author cannot tell this post from one that links no story, while each save sends the stored link again; seen in the browser by TA-0324's builder on 2026-12-27
- code: TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPropertiesForm.razor
- added: 2026-12-27

### TA-0529 · polish · The report dialog can show that its reasons did not load over a list of reasons that did
- do: the report dialog says that its reasons could not be loaded only while it has none to show
- why: a dialog closed and opened again while its first read is on its way makes a second one, and where the first brings the reasons and the second fails, the message stands under a form that works; found by TA-0379's second look on 2026-12-27, by reading, which that item's last correction allowed again
- code: TheCanalaveLibrary.SharedUI/Moderation/ReportDialog.razor
- blocked: small, for the batch outside the run, 2026-12-27
- added: 2026-12-27

### TA-0530 · bug · A reply or an edit being typed in the comments closes when its comment has only moved
- do: a reading again of the comments, after any action, accepted or refused, leaves the open reply or edit of a comment that has only moved, to the next page or, as a reply whose comment was deleted, to stand alone, open with what is typed in it, and shows it with its comment
- why: each box is drawn with its comment, where the last read lists that one: a comment posted at the foot of the page while a reply to the page's last one is open pushes that one to the next page, and a comment deleted elsewhere leaves its replies standing alone, so the box closes and its text is given back in a dialog, to copy, while DF-0039 has an unsaved edit go only where what it names is gone; found by the reading of TA-0527's builder and finisher on 2026-12-27, not driven, older than that item, before which the text went without a word; left out of it since the read of one page does not say whether a comment it leaves out has moved or is gone
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor
- added: 2026-12-27

### TA-0531 · bug · Logging in or out in one tab makes the other tab's Log in or Log out answer an error with nothing on it
- do: a login, a registration or a log-out sent from a page that was drawn before the browser signed in or out in another tab ends where it would have led: who is signed in already goes on as signed in, and who is signed out already goes home
- why: the page's antiforgery token was made for the visitor who was there when it was drawn, and does not fit the one the browser holds by then, so the form is refused with a bare 400: seen on 2026-12-27 by TA-0502's builder with a script on the running app, for Log in with the plain text `A valid antiforgery token was not provided with the request`, and for Log out with an empty page; a registration by reading; the same form sent twice from one page is answered since TA-0502, and TA-0329 is the same refusal by another way, the cookie that a visit from another site replaces
- code: TheCanalaveLibrary.Server/Identity/Pages/Login.razor, TheCanalaveLibrary.Server/Identity/Pages/Register.razor, TheCanalaveLibrary.Server/Identity/IdentityComponentsEndpointRouteBuilderExtensions.cs, TheCanalaveLibrary.Server/Program.cs
- added: 2026-12-27

### TA-0532 · bug · A link that changes the account, opened again before its answer came, says that it failed
- do: the emailed link that confirms a new address, and the return from another service whose sign-in is added to the account, opened or reloaded a second time by the same browser before the first answer came, say that it is done, and the session stays signed in, as a form sent twice does
- why: the first has made the change, so the second finds the link used up or the sign-in taken: seen on 2026-12-27 by TA-0502's builder in a throwaway test that opened each twice with the same cookies: `Error changing email.` though the address was changed, with the account pages asking to sign in from then on, and `Error: The external login was not added. External logins can only be associated with one account.` though it had just been added to that one; `SentAgainMiddleware` knows a form by its antiforgery token, which an opened address has not
- code: TheCanalaveLibrary.Server/Identity/Pages/ConfirmEmailChange.razor, TheCanalaveLibrary.Server/Identity/Pages/Manage/ExternalLogins.razor, TheCanalaveLibrary.Server/Identity/SentAgainMiddleware.cs, TheCanalaveLibrary.Server/Identity/CanalaveSignInManager.cs
- added: 2026-12-27

### TA-0534 · bug · A new password corrected before the second press is refused, and signs the member out
- do: a new password whose form was sent, corrected and sent again before the first answer came is the one typed last, and the session it was made in stays signed in, as a phone number corrected so already does; so on the page that changes it, on the one that sets a first one and on the one the emailed link opens, and so with a registration whose username or password was corrected
- why: the first press has stored what was typed first, so the second finds the old password, the emailed link, or the address no longer good: the member reads `Incorrect password.`, is asked to sign in on the account pages, and what they typed last signs nobody in; seen on 2026-12-27 by TA-0502's correctness reviewer with a script on the running app for the page that changes a password, the others by reading: a first password sends them on to that page without a word, the emailed link answers `Invalid token.` and a registration `Email is already taken.`; TA-0502 answers a form sent again as it was, and one corrected is a new one to it; older than that item; an address corrected on the register page is TA-0328
- code: TheCanalaveLibrary.Server/Identity/Pages/Manage/ChangePassword.razor, TheCanalaveLibrary.Server/Identity/Pages/Manage/SetPassword.razor, TheCanalaveLibrary.Server/Identity/Pages/ResetPassword.razor, TheCanalaveLibrary.Server/Identity/Pages/Register.razor, TheCanalaveLibrary.Server/Identity/SentAgainMiddleware.cs, TheCanalaveLibrary.Server/Identity/CanalaveSignInManager.cs
- added: 2026-12-27

### TA-0535 · bug · New recovery codes can be shown that are no longer the stored ones, when two presses arrive in the wrong order
- do: the recovery codes the browser shows after Generate was pressed twice are the stored ones, whichever of the two presses reached the server first
- why: each press stores codes in place of the last, and the browser keeps the answer to the press it sent last; where that one is worked first and the other, given up by then, is worked all the same, the member keeps codes that sign nobody in; seen on 2026-12-27 by TA-0502's correctness reviewer with a script on the running app that sent the kept press 3 milliseconds before the other and gave that one up 10 later, in 12 of 12 pairs, and in none of 36 in three other orders, the one a browser sends them in among them; before TA-0502 two presses that overlapped had the second refused, and two that did not ended the same way, by reading
- code: TheCanalaveLibrary.Server/Identity/Pages/Manage/GenerateRecoveryCodes.razor, TheCanalaveLibrary.Server/Identity/SentAgainMiddleware.cs
- added: 2026-12-27

### TA-0536 · bug · A comment sent from a page whose session has ended says that something went wrong, not to sign in again
- do: posting, editing, deleting and liking a comment take the caller's id from the shared `RequireUserId` guard, so that a page that runs on the server and whose session has ended while it was open shows that the session has expired, with a link to sign in, as every other save there does and as the page in WebAssembly does; what was typed stays in its box; a scan fails for a server service that checks for a missing sign-in inline and throws its own `InvalidOperationException`
- why: the seven methods repeat the check inline and throw a bare `InvalidOperationException`, which such a page shows as `Something went wrong on our end. Please try again.` with an error id, and logs as an error; TA-0496 put the other inline checks through the guard, but for the two fanon adoption reads, which are TA-0025's, and left this file, which TA-0499 changed in the same step; seen by its correctness reviewer on 2026-12-27 on the running app: Post Comment on /user/5, on a circuit whose session a ban had ended, answered with that line and an error id, and the typed text stayed in its box (was TA-0076)
- code: TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Core/Identity/ActiveUserContextExtensions.cs
- added: 2026-12-27

### TA-0548 · bug · Delete or Rename of a passkey, or Remove of an outside login, that another tab has removed answers a bare 400
- do: a press on a passkey's or an outside login's form whose row has gone meanwhile brings the page back as it is now and says that it is no longer there
- why: the form is named by its row, so once that has gone the page has no form of the name, and the framework answers `Cannot submit the form` in plain text; seen by TA-0514's second look on 2026-12-27 with a script on the running app for the delete of a passkey, the other two by reading; older than that item; TA-0531 is a bare 400 of another cause
- code: TheCanalaveLibrary.Server/Identity/Pages/Manage/Passkeys.razor, TheCanalaveLibrary.Server/Identity/Pages/Manage/ExternalLogins.razor
- added: 2026-12-27

### TA-0549 · polish · Two messages after a refusal say the wrong thing or say it twice
- do: a story's move that is refused because it was rejected anew in that very moment says that there is a new reason, not that its status changed and the page is to be loaded again; and the saved selections' flyout tells once that the session has ended, though both its sort and its Apply were refused for it
- why: the first has the new reason on the page already, under a message that asks for a reload; the second shows one sentence for the list and again for the row; seen on 2026-12-27 by the second looks of TA-0539 and TA-0538
- code: TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor
- blocked: small, for the batch outside the run, 2026-12-27
- added: 2026-12-27

### TA-0555 · bug · A change that was stored though its answer was lost is told as failed, and pressed again it is refused as already made or tells somebody again
- do: in WebAssembly, where a change of something that is there already is sent and no answer to it reaches the browser, the page says that it may have been stored, as it does for a create, and pressing again is answered as the first press was: the moderators' actions, the review of an account's or a link's verification, a story's submission, the answer to a credit or an inspiration, a poll's close and a request for a revision
- why: TA-0457 has only what makes something say so and be recognized when it is sent again; every other POST, and each PUT and DELETE, still reads `Something went wrong on our end. Please try again.`, and the second press of one that was stored is refused, as `This account is already active.` after a reinstatement, or tells somebody again who has read the first notice, as a second request for the same revision does; most of the others only store the same again; found by TA-0457's builder on 2026-12-28 by reading, the POSTs from the list in `CreatePostTests`, the PUTs and DELETEs not looked at one by one
- code: TheCanalaveLibrary.Client/Http/ServerFaultHandler.cs, TheCanalaveLibrary.Client/Moderation/ClientModerationWriteService.cs, TheCanalaveLibrary.Client/Stories/ClientExternalVerificationWriteService.cs, TheCanalaveLibrary.Client/Stories/ClientStoryWriteService.cs, TheCanalaveLibrary.Client/Stories/ClientStoryLineageWriteService.cs, TheCanalaveLibrary.Client/Collaboration/ClientStoryAcknowledgmentWriteService.cs, TheCanalaveLibrary.Client/BlogPosts/ClientPollWriteService.cs, TheCanalaveLibrary.Client/Recommendations/ClientRecommendationWriteService.cs, TheCanalaveLibrary.Tests.Unit/CreatePostTests.cs
- added: 2026-12-28

### TA-0562 · bug · An editor's Preview shows as a link what the save leaves out as one
- do: in an editor's Preview, which shows what readers will see, a link that the save leaves out is its text alone, such as a pasted `#_ftn1` or `example.com/page`, a typed `chapter2.html`, or one with a scheme other than http, https and mailto
- why: Preview is given the editor's own markup, which the save has not read yet, so it holds a link to a page of this site that does not exist where the saved text has none, and the writer hears nothing of it, where an import warns; TA-0359's correctness reviewer saw a typed `chapter2.html` as a link in the editor on 2026-12-28 in WebAssembly and as plain text in the comment stored from it, the Preview by reading; one with a scheme that is not allowed was so before that item; since TA-0441 it looks like any other link there, and it can be followed
- code: TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js
- added: 2026-12-28

### TA-0563 · bug · An import takes the links, the emphasis and the line breaks out of a table or preformatted text without saying so
- do: an import keeps in a table's cell and in preformatted text what it keeps elsewhere: emphasis, a link that names its site, the space between two paragraphs of a cell and the line breaks of preformatted text; a link or an image it leaves out there is counted in its warning; what is no text of the page, as a script's or a style's content, is left out there as well; and the text of a table inside a cell is imported once
- why: the normalizer takes the bare text of both; TA-0359's correctness reviewer imported an HTML file with an https link in a cell on 2026-12-28 on the running app, and it came back as text, with only the warning that a table was flattened; in a throwaway test of its finisher an image in a cell was not counted, two paragraphs of a cell came out as `onetwo`, an inner table's text came out twice, and a `<pre>` lost its link and its emphasis with no warning at all and kept its line breaks as characters that a browser shows as spaces; a script's and a style's content in a cell came out as words in a throwaway test of TA-0612's correctness reviewer on 2026-12-30, that in a `<pre>` by reading
- code: TheCanalaveLibrary.Server/Import/ImportHtmlNormalizer.cs
- added: 2026-12-28

### TA-0564 · bug · The editors of a story, a chapter, an announcement and a tag, the credit and lineage forms and Report on a card keep offering what is gone
- do: once a save is refused because what it edits or needs is gone, or no longer the member's, the editors of a story, its imported chapters and its arcs, of a chapter, a site announcement and a tag keep what is typed, say so beside the refusal and no longer offer the save, nor any other action that needs the same thing, as the blog post's editor does by `EditorFormViewModel.Gone`; the forms that ask for a credit or a lineage link let go of a picked member, or a picked story of somebody else's, that is gone, as they do of one's own, and the tag form of its deleted parent tag; and a card in Discover, on the shelves, in the tree search or on a profile, whose Report is refused because its story or member is gone, is no longer offered as if it were there, by `ReportDialog.OnGone`
- why: each only shows the message, so the same press is offered and refused every time, and the story's and the chapter's editor put the permission message in place of the form; what TA-0323 left for the number of its files, seen by reading
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/Import/StoryChapterImport.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor, TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor, TheCanalaveLibrary.SharedUI/Bookshelves/BookshelvesPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.Tests.RazorComponents/GoneSubjectTests.cs
- added: 2026-12-28

### TA-0565 · bug · A moderator can change the auto-approve of the site's administrator
- do: a change of auto-approve on an account that is an Admin is refused to a moderator who is none, and the account's page does not offer it to them
- why: a warning, a suspension and a ban of such an account are refused to them since TA-0422, whose text asked for this too; it was left out, since the choice below makes no exception for an administrator's account, and whether there is one is Brian's to say; a revoke only sends the administrator's next story to the approval queue, and any moderator can restore it
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor
- blocked: goes against Brian's choice of 2026-08-04 that any moderator may revoke auto-approve, on record in `.claude/rules/features/stories.md` under `Is the F48 approval queue mandatory?`, 2026-12-28
- added: 2026-12-28

### TA-0566 · bug · A profile offers its comment box to a member whose comments its owner's setting refuses
- do: where a profile takes comments only from the people its owner follows, a member who is not one of them is told so in place of the comment box and of Reply, while the comments stay
- why: the page knows only whether the wall is off, so the box is offered and every comment typed in it refused; by reading, met by TA-0323's builder; no member can choose that setting, which only a hand-made request stores (TA-0627), so nobody meets this on the site as it is, and it is worth building only once /settings offers the choice; taken out of the bundle of TA-0412 on 2026-12-30 for that and for its size, four product files; built there and driven in WebAssembly and on the circuit: the profile's header says whether the viewer is left out, by the same question as the post's gate asks, and the comment section takes a line that stands in place of the box and of Reply, while likes and a member's edit of their own comment stay and what was typed is given back once a refusal shows the change; that line needs a container of its own, as the owner's notice on the same page has
- code: TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Core/Profiles/ProfileHeaderDto.cs, TheCanalaveLibrary.Server/Profiles/ServerUserProfileReadService.cs
- blocked: until Brian says whether the choice `Following` is finished or goes, put to him on 2026-12-30
- added: 2026-12-28

### TA-0567 · bug · A moderator can warn, suspend or ban their own account from a report about them
- do: a warning, a suspension and a ban of the moderator's own account are refused from a report as they are from the account's page, and the report's panel offers none of them and says why
- why: `ApplyAccountActionAsync` does not ask whether the account is the caller's own, as the three actions of the account's page do, so a slip on a report about one's own story shuts the moderator out until a colleague reinstates them; the correctness reviewer of TA-0422 warned the moderator's own account that way in the running app on 2026-12-28; `AReportDrivenAccountActionOnTheActingModerator_SendsThemNothing` expects the action to land and changes with it
- code: TheCanalaveLibrary.Server/Moderation/ServerModerationWriteService.cs, TheCanalaveLibrary.Server/Moderation/ServerModerationReadService.cs, TheCanalaveLibrary.Core/Moderation/ModerationDtos.cs, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.Tests.Integration/ModerationServiceTests.cs
- added: 2026-12-28

### TA-0568 · bug · A page opened while its browser was logged out stays as for a visitor once the member has signed in again
- do: a page that runs on the server, needs no sign-in and was opened while its browser was signed out shows the member what it shows a member, such as Follow, the comment box and Edit and Delete on their own comments, once its circuit is given their sign-in, whether they sign in again after a log-out or its connection comes back with a sign-in, and what was typed or picked on it since is kept; where the document itself was loaded signed out, the header's link to the profile, its count of unread messages, the theme and the reader's text settings are the member's as well
- why: each of these reads its viewer once, as it is made, so its header shows the member signed in over a page for a visitor until they go on to another or load it again; seen by TA-0540's correctness reviewer on the circuit on 2026-12-28, where /user/3, opened by a link after a log-out, had no button and no comment box after the new sign-in; the count of unread messages, which stayed away beside a right bell until the next page, seen by that item's second look the same day; the other places, and the connection that comes back, are by reading; the page in WebAssembly keeps its member through a log-out, by reading; TA-0540 left it, being more than five files, and making the page anew in the layout instead would lose the filter picked on Discover
- code: TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/NewsPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollsPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupsPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Discovery/TreeSearchPage.razor, TheCanalaveLibrary.SharedUI/Home/HomePage.razor, TheCanalaveLibrary.SharedUI/Spotlight/CommunitySpotlightDisplay.razor, TheCanalaveLibrary.SharedUI/Layout/UserMenu.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesNavLink.razor, TheCanalaveLibrary.SharedUI/RichText/ReaderDisplayProvider.razor, TheCanalaveLibrary.SharedUI/Sprites/ThemeContextProvider.razor
- added: 2026-12-28

### TA-0569 · bug · A page that turns out not to be there says so over the page opened since
- do: a story, series, group, folder page, list, post or profile that is found not to be there once the reader has opened another page of the site leaves that page as it is; while its own page is still open it answers not found as now
- why: a page's read outlives it and still calls `NotFound()`, which puts Page not found in place of whatever is shown; seen in the browser on 2026-12-28 in WebAssembly by TA-0209's builder and its correctness reviewer, where /series/999999, /series/999999/edit and /lists/999999, answered 3 to 4 seconds late, each replaced /groups, opened meanwhile; the other pages are by reading. The series editor and the list's page mark themselves as left since TA-0209, but their reads never ask that mark; the story, series, post and profile pages ask a count of their loads that leaving the page does not raise; and the group's two pages ask nothing but their `PageLoader`, which knows only of later reads, as it does for the series editor and the list
- code: TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor
- added: 2026-12-28

### TA-0570 · polish · A save refused once its page has been left leaves no trace in the log
- do: a refusal that comes once the reader has opened another page of the site is logged by `LogUnshown`, as DF-0032 says, for every write of a list's page, a notification marked read from /notifications, a story's deletion, a chapter's new version, the start of a conversation and a new folder of a group, as it is on the pages whose handlers ask a mark that leaving them sets; the pages that no late navigation has touched are looked through for the same
- why: these handlers ask at most whether their page moved to another entity, so the refusal goes to the page that is gone, where `LogUnexpected` leaves a typed refusal to a message that no one sees; only the log misses it; found by TA-0209's fidelity reviewer on 2026-12-28 by reading, and the folder by TA-0320's second look the same day, by reading: its text is given back only while the page still shows that group; older than that item
- code: TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor
- added: 2026-12-28

### TA-0572 · polish · The text editor's box has no name for a screen reader
- do: the box that a rich text is typed in has a name of its own on every page that has one: the words shown over it where there are any, and otherwise what it is for, such as Your reply
- why: the editor's own script gives its box no name, and nor do `EditorView` and `rich-text-editor.js`; where words stand over the box they name the group around it, which does not name what is in it, and a comment, a reply, a recommendation and a vouch have a placeholder at most, drawn by the style sheet; found by TA-0518's fidelity reviewer on 2026-12-28 by reading, and by its finisher in the script of the editor, not driven; older than that item; TA-0401 is about the buttons over the same box
- code: TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js, TheCanalaveLibrary.SharedUI/Messaging/MessageComposer.razor, TheCanalaveLibrary.SharedUI/Comments/CommentEditor.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationEditor.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPropertiesForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfileSettingsForm.razor
- added: 2026-12-28

### TA-0574 · bug · What a notice says of a create without an answer does not hold once the place it was sent from is gone
- do: where the box of a create without an answer has gone with its page, profile or section, the notice that gives its text back says that it may have been saved, never that it was not, and advises no press of a button that is no longer there; and a vouch's note is given back too where the browser's answer to the read of the editor is lost and the profile is found gone before that read fails
- why: a vouch that was stored without its answer reaching the page was told as `The note of your vouch was not saved.` once another press found the profile gone, and the notices end with `Pressing again before you leave this page does not save it twice`: seen by the mender and the second looks of TA-0323 on 2026-12-28 in WebAssembly on /user/4; the comments' notice, and the note that is lost, by reading; the text is given back in all but the last
- code: TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.Core/Errors/UnansweredCreateException.cs
- added: 2026-12-29

### TA-0576 · bug · A notification pressed before a save opens over the save's result
- do: a save that the reader presses after a notification, and before that is marked, is the later wish, whichever of the two is answered first: the reader stays on the save's page and its result, and the notification stays marked; so the bell hears of the save's press, not of the page it leads to; the bell's `_results` goes, since Blazor reports Back and Forward as intercepted, and the test of Back moves as Back does
- why: a waiting press is dropped only by a followed link, Back or another notification, so with the mark held for 4 s and Create Group pressed meanwhile the reader was taken from the new group to the notification: seen by TA-0209's second look on 2026-12-28 in WebAssembly on /group/new; older than that item; narrow, and nothing is lost; taken out of TA-0476's item on 2026-12-30, whose builder tried it in the bell alone, by whether the reader had turned from the flyout when the save's page opened: that holds only where the save is answered first, while a circuit lets one write through at a time (`WriteGate`), so the mark is always answered before the save and the notification opens with the group still being stored, seen there on /group/new, and by reading in WebAssembly wherever the save is the slower; what is held for its save (`SaveHold`) turns held at the press and could announce it through `SaveBroadcast`, as a pressed notification is announced, but the delete of a list, of a series and of a story and the clone of a list are held by none and would each announce their own
- code: TheCanalaveLibrary.SharedUI/Notifications/NotificationBellInner.razor, TheCanalaveLibrary.SharedUI/Layout/SaveBroadcast.cs, TheCanalaveLibrary.SharedUI/Layout/ResultNavigation.cs, TheCanalaveLibrary.SharedUI/Controls/SaveHold.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.Tests.RazorComponents/LateNavigationTests.cs
- added: 2026-12-29

### TA-0577 · polish · A moderator's panel keeps a Confirm that would be refused each time, and a notice speaks of an earlier action where there was one alone
- do: on the report queue an action's open panel closes, its reason given back, once a refusal shows that the account no longer takes that action from this moderator; and the notice of an action on an account that is gone calls it earlier only where a later one was made
- why: with a Ban panel open on a banned administrator whose ban was lifted meanwhile, Confirm was refused and stayed: seen by TA-0422's second look on 2026-12-28 on a circuit; `Your earlier action on` for the action just pressed: seen by TA-0320's the same day in both modes; nothing is lost in either
- code: TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor
- added: 2026-12-29

### TA-0578 · polish · An email address typed in the link box keeps the dot that closes a sentence
- do: `name@example.com.` typed in the link box is stored as `mailto:name@example.com`
- why: the script completes it with the dot, which some mail programs may refuse; TA-0359 corrected the closing dot of a site's name alone; seen by its second look on 2026-12-28 by running the pattern in node
- code: TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js, TheCanalaveLibrary.Tests.Unit/rich-text-editor.test.mjs
- added: 2026-12-29

### TA-0579 · bug · A create stored just before the server ends, or whose answer could not be kept, is stored a second time when it is sent again
- do: a create is stored together with the answer that its repeat is given, or neither is, so that one whose answer was lost, sent again unchanged from its page, is stored once wherever in between the server or its database failed
- why: `CreateOnceMiddleware` keeps the answer in a transaction of its own once the create has committed, so where the process ends in between, by a crash or by a stop that does not wait for it, or where the database refuses the answer, the next press stores the thing again though the page has said that it does not; the moment is short, and the second thing is seen and can be deleted; left by TA-0556, whose fidelity and lean reviewers found it on 2026-12-29 by reading
- code: TheCanalaveLibrary.Server/Http/CreateOnceMiddleware.cs, TheCanalaveLibrary.Server/Data/WriteTransaction.cs, TheCanalaveLibrary.Core/Errors/UnansweredCreateException.cs, TheCanalaveLibrary.Tests.Integration/CreateOnceTests.cs
- added: 2026-12-29

### TA-0580 · bug · An account form whose change was stored is refused when it is sent again once the site has been restarted
- do: an account form that changed an account and whose answer was lost, sent again unchanged after the server was started anew, is answered as the first press was, or says that the change was saved and asks to sign in, and is never told as refused; the session's cookies are not put in the database for it without a decision on that, as who can be given them is an unseen default
- why: `SentAgainMiddleware` keeps its answers in the server's memory alone, so after a restart the second press runs on what the first has changed and reads the old password as wrong, the username as taken or the link as used, though the change is stored; nothing is lost or made twice; noted by TA-0556's correctness reviewer on 2026-12-29 by reading, and older than that item
- code: TheCanalaveLibrary.Server/Identity/SentAgainMiddleware.cs, TheCanalaveLibrary.Server/Identity/CanalaveSignInManager.cs, .claude/skills/canalave-conventions/horizontal-scaling.md
- added: 2026-12-29

### TA-0581 · bug · A page whose story, group, profile or list is there again says that it is gone as a menu closes, where nothing read it meanwhile
- do: as the menu of a story's card closes on a page that was found gone while it was open, the page reads what it is about once more and gives way only if that is still gone, or cannot be read
- why: what the page last read decides at the close, and a later read comes only from an action the page hears of, so where nothing was pressed meanwhile, or a chapter was marked unread, a comment posted or a recommendation sent, the page still says that the story, group, profile or list has been removed, until it is loaded again; found by TA-0575's finisher on 2026-12-29 by reading, older than that item; rare, and nothing is lost
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor
- added: 2026-12-29

### TA-0582 · bug · A story, a post or a chapter is said to be gone by a read that a later one has already overtaken
- do: where two refusals each have the page read again whether its story, post or chapter is there, an answer asked for before one already taken in changes nothing, as `PageLoader` has it on the group's and the profile's pages
- why: `CheckStoryAsync`, `CheckPostAsync` and `CheckChapterAsync` ask only whether the page has moved on, so with the story hidden at the first refusal and back by the second, the first read's answer coming last turns the page to `has been removed` until it is loaded again; found by TA-0575's fidelity reviewer on 2026-12-29 by reading, for the story's page, and by its finisher for the other two, older than that item; rare, and nothing is lost
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor
- added: 2026-12-29

### TA-0584 · polish · A Move up or Move down button, and the pager's Previous and Next, lose the keyboard's focus at the end of their list
- do: a button that moves a row keeps the keyboard's focus once the move has made its row the first or the last of the list: it stays there, marked `aria-disabled` with the look of a disabled one, and a press on it does nothing, as a chapter's in the story editor's Chapters panel does since TA-0436; and so do the pager's Previous and Next once a press has brought the first or the last page
- why: at the end of the list the button is disabled, or in the import's review not drawn at all, and the browser drops the focus with it, so the next Tab may land on the neighbour's Move up, which takes the move back; seen in WebAssembly and on the circuit on 2026-12-30 by TA-0436's correctness reviewer on the chapters, corrected there, and by reading in the places named here, which are older than that item; a series' stories and a group's folders are disabled while the move is on its way too, which is TA-0262's; the pager by TA-0436's second look on 2026-12-30, by reading alone
- code: TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/Profiles/BadgeSettingsForm.razor, TheCanalaveLibrary.SharedUI/Import/ImportReviewPanel.razor, TheCanalaveLibrary.SharedUI/Pagination/PaginationControls.razor
- added: 2026-12-30

### TA-0585 · polish · A few disabled buttons are fainter than the others
- do: the buttons of a series' stories, of the credits one has given and of the lineage links one has asked for are dimmed by `disabled:opacity-50` when they are disabled, as `layer4-style.md` has it for every one
- why: they have `disabled:opacity-30`, which that recipe has retired; found by TA-0436's fidelity reviewer on 2026-12-30 by reading, older than that item
- code: TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyAcknowledgmentsPage.razor, TheCanalaveLibrary.SharedUI/Stories/MyStoryLineagesPage.razor
- added: 2026-12-30

### TA-0587 · bug · The blog post editor says that the changes were saved beside its word that the post is gone
- do: once a new poll's refusal shows that the post is gone, or no longer the author's, the editor takes away `Your changes were saved.` and its link to the post, as a refused save of the post does
- why: the poll's catch in `BlogPostEditorPage` sets `Gone` and leaves `SavedMessage`; seen by TA-0387's second look on 2026-12-29 on the circuit at /blog/3/edit, where the post was saved, deleted from elsewhere and then given a poll; older than that item, and nothing is lost
- code: TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor
- blocked: small, for the batch outside the run, 2026-12-30
- added: 2026-12-30

### TA-0588 · polish · The editor of a chapter saved with its title cleared may name another default title than the one readers see
- do: while a chapter's title box is empty after a save that stored the default title, the page says which title is stored, also once the chapter has another number
- why: the default is stored by the number held at the save and does not follow a later move, while the box's placeholder names the number held now, so a chapter published with a cleared title and then moved from 2 to 4 in another tab shows `Chapter 4` to its author and `Chapter 2` to its readers, and a second Publish stores nothing: seen by TA-0447's second look on 2026-12-30 at /story/1/chapter/2/edit; brought in by that item, which put the number in the placeholder; it takes a move in another tab, a load of the page shows the stored title, and nothing is lost
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor
- added: 2026-12-30

### TA-0591 · bug · What is typed in a poll's form, an arc's row or an import's review goes without a word on Log out or a reload
- do: on the editors of a blog post and of a story, what is typed and not saved in a poll's form, in an arc's row or in the titles of an import's review is on the device, or the browser asks before the page goes by a way Blazor does not hear of, as for the long form it stands beside; one that is untouched, or whose save was accepted, is left without a question
- why: these stand in the long form's `SaveHold`, so `draft-autosave.js` hears a change in them, but the form's draft holds nothing of theirs, so `KeepAsync` answers true and they count as kept; the author who is asked about the post's text has no reason to think that the poll below it is not; found by TA-0522's fidelity reviewer on 2026-12-30 by reading, not driven; older than that item, before which nothing on these pages was asked about; a poll's form on /polls, a comment and every other form without a draft have no such question either, and a link leaves those by DF-0085
- code: TheCanalaveLibrary.SharedUI/wwwroot/js/draft-autosave.js, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/Import/ImportReviewPanel.razor
- added: 2026-12-30

### TA-0592 · bug · Why a new story's cover was refused is taken off the device by a visit that does not show it
- do: the message that a new story's cover was not saved, kept on the device for that story's editor, leaves the device only once that editor has shown it: a visit that shows something else in the editor's place, that the story could not be loaded or that the visitor may not edit it, leaves the message for the author's next visit
- why: `OnAfterRenderAsync` reads and clears it at the page's first render, before it is known what the load brings, so an author whose connection fails in that moment and who loads the page again is never told, and finds the story without the cover they picked; seen by TA-0590's correctness reviewer on 2026-12-30 on the running app for another member at the story's edit address in the same browser, with a message put on the device by hand, the failed load by reading by its finisher; nobody else is shown the message, whose key names the story alone; older than that item
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor
- added: 2026-12-30

### TA-0594 · bug · A cover picked on the form of a new story goes to the story whose draft is restored over it
- do: on /story/new, a cover picked for what the form held before a draft took its place is not uploaded for the story of that draft: a restore lets the picked file go and empties the picker, and the author is told that a cover has to be picked again where they had picked one or the draft names one; a picked file of the name that the draft gives its cover stays
- why: a restore puts back every field but never touches the picked file, so `Create` uploads it for the restored story, whose readers then see another story's cover; the file's name still stands in the picker, by which an author may notice; seen by TA-0545's correctness reviewer on 2026-12-30 in WebAssembly as far as the next backup, which stored the restored story with the other one's file name, the upload at `Create` by reading; older than that item, whose `RestoredDraftTests` leaves the cover out; TA-0073 has the picker clear its file name after a refusal or a removal
- code: TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.Tests.RazorComponents/RestoredDraftTests.cs
- added: 2026-12-30

### TA-0595 · bug · Edit or Reply on another poll, comment or recommendation throws away what is typed in the box that is open
- do: where a press opens a poll's form, a reply, an edit or a recommendation's composer in place of one that holds something typed and not saved, it asks first, in a dialog that says what goes; one that is untouched makes way as now
- why: these pages have one such box open at a time, and the press for the next one closes it at once, with no question and no way back, since none of them has a draft; seen by TA-0545's correctness reviewer on 2026-12-30 in WebAssembly on /blog/2/edit, where the name typed for one poll was gone once `Edit` was pressed on the other and showed the stored one when it was opened again; /polls, the comments and the recommendations by reading (`StartEdit`, `SetBox`); older than that item; TA-0591 is a Log out or a reload with a poll's form open, and a comment's box that goes as another page is opened is not this either
- code: TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollsPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor
- added: 2026-12-30

### TA-0596 · bug · A comment, a recommendation, a new message, a vouch's note or the text of About me being typed is gone once another page is opened
- do: a comment, a reply to one, a recommendation, a new message and a vouch's note that are typed and not sent are in their box again when it is opened next in the same tab, after a link, a notification or a step back; one that was sent, emptied or given up by Cancel is not; an unsaved edit of a comment, of a recommendation or of About me on /settings is not lost either, and is never put over a newer stored text without a word; and a box that already holds something typed as its script reaches it, a reply's in Messages among them, has that kept at once in place of what an earlier visit left there
- why: the text is kept nowhere but in its box, and a link leaves the page whatever is typed there (DF-0085); a reply in Messages has been kept by its tab since TA-0550, through `EditorView.KeepAs`, and these stand apart from it: several boxes of one page open and close by their own buttons, a Cancel gives a text up, an edit stands over a stored text, and a spoiler mark, a note, a tagline, a recipient or a subject goes with it; they are also more files than a finisher adds after the reviews; seen on 2026-12-30 on the running app by TA-0550's builder, for a comment on /group/1 and the dialog of a new message, which stood open and empty after a step back from one conversation to another, and by its correctness reviewer for a vouch's note on /user/4 and the text of About me; the recommendation, the reply and the edits of a comment and of a recommendation by reading; what an earlier visit left keeps its `may have been sent` until the next change where the box was typed in before the script came, so a new reply that is refused can come back with that word though it was never sent: shown by TA-0550's last look on 2026-12-30 in a script test, brought in by its mend, nothing lost or sent twice; older than that item
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Comments/CommentItem.razor, TheCanalaveLibrary.SharedUI/Comments/CommentEditor.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationEditor.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Messaging/ComposeConversationModal.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfileSettingsForm.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js
- added: 2026-12-30

### TA-0597 · bug · What is typed in a plain text box of several lines, as a group's description or a report's notes, is gone once another page is opened
- do: a description, a note or a reason that is typed in a plain box of several lines and not saved is in its box again when its form is opened next in the same tab, after a link, a notification or a step back; one that was saved, emptied or given up by Cancel is not, and none is put over a newer stored text without a word
- why: the text is kept nowhere but on its page, and a link leaves that whatever is typed there (DF-0085); these are not the text editor, whose `EditorView.KeepAs` keeps a reply in Messages, so they need a way of their own; named by TA-0550's fidelity reviewer on 2026-12-30 and confirmed by its finisher, both by reading, not driven; what a poll's form or an arc's row on the editor of a post or a story loses at Log out or a reload is TA-0591's; older than that item
- code: TheCanalaveLibrary.SharedUI/Groups/GroupCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ReportDialog.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionSaveDialogInner.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/Tags/TagEditorForm.razor, TheCanalaveLibrary.SharedUI/Groups/GroupAdminRescuePanel.razor, TheCanalaveLibrary.SharedUI/Moderation/AccountActionPanel.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor, TheCanalaveLibrary.SharedUI/Moderation/RejectReasonPanel.razor
- added: 2026-12-30

### TA-0598 · bug · Picking a setting for a story from the keyboard drops the focus out of its search box
- do: on a story's form, a setting picked with Enter leaves the keyboard's focus in the box it was searched in, as a genre does, so that the next one can be typed at once; and the box still shows the settings that a restored draft or a change made elsewhere on the form has put there
- why: the settings' `TagSelector` has the list of picked ids as its key, so each pick makes the whole control anew and the browser drops the focus with the old one; seen by TA-0522's second look on 2026-12-30 in WebAssembly at /story/new, after Enter on `Sinnoh`; the genres, whose control has no such key, kept it; older than that item
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.SharedUI/Tags/TagSelector.razor
- added: 2026-12-30

### TA-0599 · bug · A change taken back while its backup is on its way counts as kept, though the device holds the change
- do: `DraftAutosave.KeepAsync` answers that all is kept only where the last text sent to the device is the form's own, so a change that is taken back before its backup is answered is backed up again, and until then the browser asks before the page goes
- why: `BackUpAsync` compares the form with `_own`, which is set only once the device has answered, so with the answer late or lost the form equals the backup before that one, and a Log out or a reload within the next ten seconds or so leaves a draft that holds what the author had taken back; shown by TA-0522's last look on 2026-12-30 in a component test of its own, not driven; older than its mend; the author sees the draft before restoring it, and it matters mainly on a slow connection
- code: TheCanalaveLibrary.SharedUI/Drafts/DraftAutosave.razor, TheCanalaveLibrary.Tests.RazorComponents/DraftAutosaveTests.cs
- added: 2026-12-30

### TA-0600 · bug · What was typed on a page is gone without a word once the browser has thrown out its tab to save memory
- do: where the browser has thrown out a tab in the background and loads its page anew as the member comes back to it, the member is told of what was typed there and not saved, and given back the texts that neither a draft nor the tab keeps, as for a page whose circuit is gone, on a circuit and in WebAssembly
- why: phones do so within minutes of a page being put away, and nothing tells the page that it is being thrown out: the last it hears is that it has been hidden, while `lost-changes.js` keeps what was typed only as a page goes with its connection down, and in WebAssembly not at all; a long form's draft and a reply in Messages are kept as the page is hidden or before; found by TA-0551's builder on 2026-12-30 by reading, not driven; older than that item; the page loaded anew can tell this from a link or a reload by `document.wasDiscarded`, where the browser has it
- code: TheCanalaveLibrary.SharedUI/wwwroot/js/lost-changes.js, TheCanalaveLibrary.SharedUI/Layout/LostChanges.razor
- added: 2026-12-30

### TA-0601 · bug · A text of more than a megabyte in an editor breaks the page's connection each time it is read
- do: on a page that runs on the server, a text of more than a megabyte in an editor is saved, backed up and previewed as it is in WebAssembly, or its author is told that it is too long; the page's connection does not break over it, and a draft of that size is offered
- why: `EditorView.GetHtmlAsync` brings the text in one message, and so does `DeviceStore` a stored draft, while the server takes no message over `RequestBodyLimits.Default` and closes the connection, so an author on a first visit who pastes or imports a long story into a chapter has the connection break at each backup and never gets the chapter saved, which the site takes up to 30 MB of; seen on 2026-12-30 by TA-0551's correctness reviewer for a text given back by `LostChanges`, which now comes as a stream, the editor and the draft by reading by its finisher; older than that item
- code: TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/DeviceStorage/DeviceStore.cs, TheCanalaveLibrary.SharedUI/Drafts/DraftAutosave.razor, TheCanalaveLibrary.Server/Program.cs, TheCanalaveLibrary.Server/Http/RequestBodyLimits.cs
- added: 2026-12-30

### TA-0602 · polish · A date in the moderation tables breaks over two lines
- do: the date a report was made stays on one line in the report queue and in a member's report history, whatever the other columns hold
- why: a date may break after its hyphens, and the table narrows its column for the long texts beside it, so each row reads `2026-12-` over `30`; seen in the history by TA-0423's builder on 2026-12-30 in a window of about 980 pixels, the queue's cell being written the same way; older than that item
- code: TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor
- added: 2026-12-30

### TA-0604 · bug · A press of Save, Confirm, Send revision request, Submit vouch or Archive, or a yes to a question, that comes once something else was opened does nothing, without a word
- do: on a circuit, a press that reaches the site once something else was opened is taken for what it was made on, or the member is told that it was not carried out, with what was typed: a poll form's Save Changes or Create Poll once another poll was opened; Confirm on a report's account action once another report was; `Confirm reject` on a story, an account or a link once another row's Reject was pressed; `Send revision request` on a recommendation once `Request revision` on another was; Save of a saved tag selection's name and note once `Rename / edit note` on another was; Save of a tag's form in the tag directory once another tag's was opened; Archive of a conversation once another was opened; Submit vouch, and Save Profile on /settings, once their page was left by a step back or a link; `Link to … and notify` and `Create … and notify` on a name of the original characters' page once the original settings' was opened, or the other way round; Confirm on the action panel of a member's page in the moderation tools, which once another action was pressed answers `A reason is required.` on that one's panel, with the reason gone; and, once a link or a step back has led from one to another of its kind, Confirm of an auto-approve change on that page, `✕ Remove` of a story on a list, the folder picked on a story's card in a group, and a yes to the question about a series, about a list, about a story in a group or about leaving a group as its only admin
- why: the browser goes on showing the old form until it has the answer to the click before, while Blazor drops a press on a component that has left the page, `ConfirmRejectAsync` and its two likes return where another row's panel is open, and `HandleRequestRevisionConfirmAsync` and `SaveRenameAsync` find what was typed emptied for the other row, the second storing nothing as if that were the wish; the member goes on as if it had worked, and what was typed is lost; TA-0525 corrected this for a comment, a message and a recommendation, where `EditorView.OnLatePress` sends the text, and left these as more files than a finisher adds after the reviews: most have no such editor and hold their values in the form, About me and the vouch's note have one, but the browser knows of an unheard press only beside a `SaveHold`, which About me has not, and not of one in a dialog's footer, where Submit vouch is; seen on the running app on 2026-12-30 by that item's builder for the site polls and Archive, by its correctness reviewer for the revision request, the saved selection, the vouch, About me and the member's page, and by TA-0603's for the questions about a list and about leaving a group, in a component test of that day by TA-0603's builder for auto-approve, the list's Remove and the question about a series, and by its finisher for the fanon page, the others by reading; the tag's form lies over the directory, so another tag's is opened behind it only by two quick presses, and until TA-0603 made each opening's form its own, that Save sent the other tag's values as they stood; a long form with a draft is offered again what was typed, and is not this; older than those items
- code: TheCanalaveLibrary.SharedUI/BlogPosts/PollEditorForm.razor, TheCanalaveLibrary.SharedUI/BlogPosts/PollsPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/Moderation/AccountActionPanel.razor, TheCanalaveLibrary.SharedUI/Moderation/ModReportsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModUsersPage.razor, TheCanalaveLibrary.SharedUI/Moderation/ModSubmissionsPage.razor, TheCanalaveLibrary.SharedUI/Moderation/RejectReasonPanel.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Tags/SavedTagSelectionLoadFlyoutInner.razor, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Tags/TagEditorForm.razor, TheCanalaveLibrary.SharedUI/Messaging/MessageThread.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.SharedUI/Following/VouchButton.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfileSettingsForm.razor, TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js, TheCanalaveLibrary.SharedUI/wwwroot/js/save-hold.js, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Series/SeriesCreateEditPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor
- added: 2026-12-30

### TA-0605 · bug · A published story stays before readers once its last published chapter is taken back or deleted
- do: a published story whose author unpublishes or deletes its last published chapter does not stay on Discover with nothing to read unawares: before it happens the author is told that readers would find nothing there, and is offered to unpublish the story instead
- why: a story is asked for a published chapter only when it is submitted and when a moderator approves it, while the chapter editor's Unpublish and the Chapters panel's Delete say nothing of the story, so one published with its only chapter, taken back to be rewritten, is found again as a story of `0 words`; found by the reading of TA-0424's builder and seen on Discover by its correctness reviewer, both on 2026-12-30, older than that item
- code: TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterManagerPanel.razor
- added: 2026-12-30

### TA-0607 · bug · What an author wrote about a tag is only a hover title on a story's card and on a tag's adoption page
- do: the author's note on a tag and the name they gave it, which a star on a chip of a story's card stands for, and the note that `has a note` stands for on the page for adopting a tag, open by a tap and by the keyboard as by the mouse, and a screen reader has the note there, as on the story's page
- why: both are a hover title alone, and a screen reader is told at most that there is a note; found by TA-0443's builder on 2026-12-30 by a search, by reading, older than that item; from a card the story's page, which has them, is one press away; a card's chip is to become a link (TA-0468), so its note needs a place of its own
- code: TheCanalaveLibrary.SharedUI/Tags/TagChip.razor, TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Fanon/TagAdoptionDetailPage.razor
- added: 2026-12-30

### TA-0608 · bug · The rest of a story's short description cannot be read on a touch screen or by the keyboard
- do: the whole short description of a story can be read by a tap and by the keyboard as by the mouse, from its card or on the story's page
- why: a card cuts it to three lines and has the rest as a hover title alone, and the story's page does not show it, though it may be 500 letters long: at 375 pixels one of 490 letters showed 58 of its 231 pixels; seen in the browser by TA-0443's correctness reviewer on 2026-12-30, older than that item; a screen reader has the whole text
- code: TheCanalaveLibrary.SharedUI/Stories/StoryCard.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor
- added: 2026-12-30

### TA-0609 · polish · A reading place or a view that the browser's script could not start counting is dropped without a trace
- do: where the script that follows how far a chapter is read, or the one that counts a view of a story, fails to start, the failure is logged as a warning with the story's or chapter's id, or the catch says why it is silent in the form the logging convention asks for
- why: both catches hold only a comment that JavaScript is not there while the server prerenders, when `OnAfterRenderAsync` does not run at all, so a script that is broken or missing leaves nothing to find it by; found by TA-0345's lean reviewer on 2026-12-30, by reading, older than that item
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterReadingPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryPage.razor
- added: 2026-12-30

### TA-0610 · polish · Edit and Remove beside a link in the text editor cannot be reached by the keyboard
- do: in a text editor, what stands beside a link the caret is in, Edit and Remove, can be reached and pressed by the keyboard, and so can Save beside the box that the address is typed in
- why: Quill makes that small panel itself, and its Edit, Save and Remove are links without an address, which the keyboard passes over; Enter saves, and the toolbar's Link button takes a link off, so only a changed address needs the mouse; seen in the page's markup by TA-0573's builder on 2026-12-30, not driven with a screen reader; older than that item, which gave the box itself its name
- code: TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js
- added: 2026-12-30

### TA-0611 · polish · After a move within the site the keyboard's focus is on nothing where the next page first shows Loading, or is another page of the same kind
- do: after every move within the site to another page, one of the same kind included, as from a new chapter to its editor or from one story to another, the keyboard's focus goes to the new page's `h1` once that is there, however long the page shows Loading… before it; and it stays where it is where the reader has put it somewhere on the new page meanwhile
- why: the router's `FocusOnNavigate` looks for the `h1` once, at the first render, when a page that shows Loading… has none, and does not look at all where the new page is of the same type as the one before, so the focus is left on the page's body and a screen reader is not told that another page has opened; seen by TA-0573's correctness reviewer on 2026-12-30 in both render modes from /news to /story/new and from /blog/new to /story/1/chapter/1/edit, while /groups and /news got theirs, the second cause by its finisher in the framework's source; older than that item, which brought it to the moves between the editors' own addresses, Create Chapter, Add alternate version, a version's link and New Story or New Blog Post pressed in an editor, since the whole document was loaded for these before and the focus came to the heading in the chapter's editor; TA-0361 is about pages that have no `h1` at all
- code: TheCanalaveLibrary.Client/Routes.razor, TheCanalaveLibrary.SharedUI/Layout/NewAtEachAddressAttribute.cs, TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/BlogPostEditorPage.razor, TheCanalaveLibrary.SharedUI/BlogPosts/SiteAnnouncementEditorPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupBlogPostEditorPage.razor
- added: 2026-12-30

### TA-0613 · polish · An editor's Preview shows a chapter or a post in a narrower column than its readers get
- do: Preview of a chapter's and a blog post's text is as wide as the page they are read on, for the writer's own `Max text width`, up to what the window holds
- why: its dialog is at most 672 pixels wide, which leaves the text about 530, while since TA-0389 the page gives it 800 or whatever its reader has chosen; the lines break elsewhere, nothing else differs; by reading, by TA-0441's builder on 2026-12-30, who left it since the item built beside that one changed the same file
- code: TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.SharedUI/RichText/ReaderDisplaySettings.cs
- added: 2026-12-30

### TA-0614 · bug · The answer to a yes closes the question that was asked after it
- do: the answer to a yes closes the question it was given to and no other: one asked since about another thing, by a press on a button behind the dialog while that says `Working…`, or on a group's page after a move to another group, stays until it is answered; so it is for the marks of all of a story's chapters, an author's chapters and arcs, comments, recommendations, a group's stories and its folders, a member's lists and the page of one, the vouches on a profile, the tags of the directory and the drafts on offer
- why: `ConfirmDialog` raises `IsOpenChanged` once its yes is answered, also after its host's `@key` has put another dialog in its place, or after the page has taken the dialog off to say that it loads, and each host then closes whatever question is open; My lists, the Chapters panel, the folders' page and the tag directory also empty it themselves as their delete ends; so the second question goes without a word and nothing it asked about is done, though nothing is stored wrongly; seen on the running app by TA-0606's correctness reviewer on 2026-12-30 for `Mark all unread`, in a component test of that day by its finisher for all the others but the drafts and the move to another group, which are by reading; and in WebAssembly on 2026-12-30 by TA-0603's second look on a profile, where the yes to `Remove vouch` for one member, answered nine seconds later, closed the question about another that was asked on the profile's next tab, the page of a list and a group's by reading; without a `@key` it was so too, before TA-0603 and TA-0606; a saved tag selection's two questions are right since TA-0606; a `ConfirmDialog` that forgets its yes as it leaves the page would not do alone, since a group's page and its folders' page empty the key while the question's own flag still says open
- code: TheCanalaveLibrary.SharedUI/Dialogs/ConfirmDialog.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterList.razor, TheCanalaveLibrary.SharedUI/Chapters/ChapterManagerPanel.razor, TheCanalaveLibrary.SharedUI/Stories/StoryArcManagerPanel.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Recommendations/RecommendationSection.razor, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupFolderManagementPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/MyListsPage.razor, TheCanalaveLibrary.SharedUI/CustomLists/CustomListPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Tags/TagDirectoryPage.razor, TheCanalaveLibrary.SharedUI/Drafts/DraftAutosave.razor, TheCanalaveLibrary.Tests.RazorComponents/LatePressTests.cs
- added: 2026-12-30

### TA-0615 · bug · A press on an imported text's Add as new version, Replace or Cancel that comes once another file was imported is for that one
- do: in the editor of a chapter that exists already, `Add as new version` and `Replace editor content`, pressed as the text of another file comes, use the text they were shown beside, or nothing where its own Cancel has taken it off the offer, and `Cancel` takes off that text alone; the later one stays on offer in each case
- why: the three go by the text that is on offer when the press comes, so on a circuit, within a round trip of the next import, the first stores the later file's text as the new version, the second puts that one in the editor, and Cancel drops it, though the author has not seen its offer; in a component test of 2026-12-30 by TA-0606's finisher, older than that item; `LatePressTests` of the unit tests lists the three as safe for a move to another chapter, which they are
- code: TheCanalaveLibrary.SharedUI/Chapters/ChapterEditorPage.razor, TheCanalaveLibrary.Tests.Unit/LatePressTests.cs, TheCanalaveLibrary.Tests.RazorComponents/LatePressTests.cs
- added: 2026-12-30

### TA-0616 · bug · Closing a notice takes away another that came as its Close was pressed, with what was typed
- do: `Close` on a notice, and a click beside it, take away the notices they were made on; one that came since stays, with the text it gives back, until it is closed itself, and what the browser keeps of a text lost with its connection is forgotten only once the notice that gives it back is closed
- why: one dialog shows all notices, and its Close empties the list as that is by the time the press comes, so on a circuit a notice shown within a round trip of it goes unread, and with it a text that is kept only there; a click beside the dialog closes nothing once a text is there, but takes a later notice without one; in a component test of 2026-12-30 by TA-0606's finisher for Close and a text, the click by reading; older than that item
- code: TheCanalaveLibrary.SharedUI/Dialogs/NoticeDialog.razor, TheCanalaveLibrary.SharedUI/Layout/LostChanges.razor
- added: 2026-12-30

### TA-0618 · bug · A refused save of a tag, or of a fanon name, names the tag's type by its code name
- do: the refusals that name a tag's type, that a tag of the name exists, that a parent is of another type and that a fanon name cannot be linked to a tag of another type, name it in the words that the tag's form shows, as `Content warning`
- why: they print the enum's name, so on /tags a refused tag says `A ContentWarning tag named …` above a box that reads `Content warning` since TA-0403; the first seen by its second look on 2026-12-30 on the circuit and in WebAssembly, the others by reading; older than that item, whose words stand in the tag's form alone
- code: TheCanalaveLibrary.Core/Tags/TagValidations.cs, TheCanalaveLibrary.Server/Tags/ServerFanonWriteService.cs, TheCanalaveLibrary.SharedUI/Tags/TagEditorForm.razor
- added: 2026-12-30

### TA-0619 · polish · The text editor does not take the line height that its reader has chosen
- do: what is typed in the text editor has the line height of the reader's own setting, as it has their font and size, and as the page it is read on has
- why: `EditorView` sets it on the box, but Quill's own `line-height: 1.42` stands on the element inside it and wins; measured on 2026-12-30 by TA-0441's second look at 16 pixels with 2.2 chosen, 22.7 pixels in the editor and 35.2 in the chapter above it; older than that item
- code: TheCanalaveLibrary.SharedUI/RichText/EditorView.razor, TheCanalaveLibrary.Server/Styles/app.css
- blocked: small, for the batch outside the run, 2026-12-30
- added: 2026-12-30

### TA-0620 · bug · The text editor and its Preview show a picture, a colour, a font, a table or a code block that the save takes off
- do: what is pasted and the site does not keep shows in the text editor and in its Preview as the save leaves it: a word with a colour, a background, a font or a size of its own, raised, lowered or in code, a centred line, a block of code and a table as plain text, a heading of the first level as one of the second and one of the fourth to the sixth as one of the third, and a picture not at all
- why: the editor keeps formatting that no button of its toolbar makes, and Preview, which shows what readers will see, is given the editor's own markup, so the writer hears nothing of what the save takes off, where an import warns of a picture, a table or a deep heading; seen by TA-0612's builder on 2026-12-30 in WebAssembly in the comment box of /blog/2, where a pasted red word was red in Preview and plain in the comment stored from it, and a table a table there and lines of text in the comment; a picture, such as a screenshot, by reading: the editor takes a pasted PNG or JPEG in as an image and the save leaves nothing of it; until that item the words went with the look; older than it; the Preview's links are TA-0562's, of the same cause
- code: TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js, TheCanalaveLibrary.SharedUI/RichText/EditorView.razor
- added: 2026-12-30

### TA-0621 · bug · A rich text with a broken select in it is answered with a 500
- do: a rich text that the sanitizer's parser cannot read, and an EPUB with a chapter that its reader's parser cannot, are refused with a message, as an import refuses such an HTML file
- why: AngleSharp 1.8.4 throws a NullReferenceException on markup such as `<p><select><xmp></xmp><select>x` or `<table><p><select><xmp></xmp><td>`, before the sanitizer has looked at it; found by TA-0612's builder on 2026-12-30 in a throwaway program that sent the sanitizer 150,000 random texts, of which two failed so; the 500 and the EPUB by reading; every rich text goes through the one `Sanitize`, and an exception of the kind `CanalaveValidationException` thrown there is shown on the circuit and answered with a 400 for every feature, as an upload's is; the text editor writes neither element, and nothing is stored; older than that item
- code: TheCanalaveLibrary.Server/RichText/ServerHtmlSanitizationService.cs, TheCanalaveLibrary.Server/Import/EpubImportReader.cs
- added: 2026-12-30

### TA-0623 · bug · A rich text made of a hundred thousand small elements keeps the server busy for many seconds
- do: the time of a save, of an import and of an export grows with the length of its text alone, however many elements stand beside each other in it or in a heading that is never closed, or a text with far more of them than a story has is refused with a message before that work is done
- why: AngleSharp goes through all the elements beside the one that is moved, so the time grows with the square of their number; on the running app a comment of 90,000 `<h1>x</h1>`, 879 KB, took 13.0 s to answer on 2026-12-30, seen by TA-0612's correctness reviewer, and a chapter may be 30 MB; a plain text has the same growth, 1.3 s for 60,000 paragraphs in a throwaway program of its finisher, where TA-0612, which moves what it does not allow where it used to be thrown away, brought 60,000 headings of the first level from 0.3 s to between 5 and 17 s and 60,000 `<span>` in one paragraph from 2.8 s to between 11 and 18 s; it has no small correction, as each way AngleSharp has of replacing an element costs about the same; texts of an ordinary shape are as fast as before, 2000 paragraphs of 20 coloured words each in half a second; only someone who writes such a text by hand causes it, but the server is everyone's; an import has the same growth, 70 s for 60,000 `<div>x</div>`, and since TA-0612's mend an ordinary slip brings it about too: with `<h1>Title<h1>` for `</h1>` the heading holds the whole file and `IsWholeHeading` reads all its text again for every `<div>`, so a file of 2500 paragraphs took 7.0 s in place of 0.4 on the running app, seen by its last look the same day; reading the heading's text once settles that one; `ExportDom.ParseFragment`, which every export and every import reads its text by, has the growth too, from AngleSharp's fragment parser itself: 10,000 paragraphs `<p>x</p>` took it 1.6 s and 20,000 took 10 s, where its `ParseDocument` read the 10,000 in 31 ms, timed in a throwaway program by TA-0617's finisher on 2026-12-31 and older than that item
- code: TheCanalaveLibrary.Server/RichText/ServerHtmlSanitizationService.cs, TheCanalaveLibrary.Server/Import/ImportHtmlNormalizer.cs, TheCanalaveLibrary.Server/Export/ExportDom.cs, TheCanalaveLibrary.Tests.Unit/HtmlSanitizationServiceTests.cs
- added: 2026-12-30

### TA-0624 · bug · A turn to a page that has gone meanwhile says that there is nothing at all, and takes the pager away
- do: a page turn of the news, the groups, a profile's posts, a list of stories or the fanon names, whose page has no rows left since others were removed after the list was read, shows the last page there is by then, as a custom list's does; so do the comments and the notifications, which show no rows there
- why: each of the five shows its words for an empty list, as `No announcements yet`, whenever a read brings no rows, whatever the total it brings with it, and draws the pager only beside rows, so there is no way back but a reload; the comments and the notifications ask for the total too, and so keep the pager over an empty page; by reading, by TA-0313's builder on 2026-12-30, older than that item
- code: TheCanalaveLibrary.SharedUI/BlogPosts/NewsPage.razor, TheCanalaveLibrary.SharedUI/Groups/GroupsPage.razor, TheCanalaveLibrary.SharedUI/Profiles/ProfilePage.razor, TheCanalaveLibrary.SharedUI/Stories/StoryDeck.razor, TheCanalaveLibrary.SharedUI/Bookshelves/BookshelvesPage.razor, TheCanalaveLibrary.SharedUI/Discovery/SearchPage.razor, TheCanalaveLibrary.SharedUI/Fanon/FanonAxisPage.razor, TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor, TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor
- added: 2026-12-30

### TA-0625 · bug · An import runs two lines together where text stands in no paragraph
- do: what a browser shows on a line of its own stays on one in an import: text beside a paragraph, a centred line, a heading or a list in the same `<div>`, or beside a drawn line (`<hr>`), is a paragraph of its own, with no empty paragraph added beside it, and a heading of several blocks holds its lines parted by a break in place of paragraphs; a drawn line marks a page break however deep it stands, as in `<center><font><hr></font></center>`; and the items of a `<menu>` or a `<dir>` stand in a list
- why: the normalizer leaves such text in no paragraph, so where two of them meet nothing is between them once the `<div>`, or the `<hr>` that the sanitizer takes out, is gone; on the running app on 2026-12-30 an HTML file with `<div>First line.<center>* * *</center>Third line.</div>Fourth line.<hr>Fifth line.<div>Sixth line.<p>Seventh line.</p></div>` came back as `Third line.Fourth line.Fifth line.Sixth line.` on one line; older than TA-0612 for the `<hr>` and for a `<p>` in the `<div>`, while that item brought it in for a centred line and a definition list, which used to run together with the words around them in one paragraph; the same item left an empty paragraph after `<div><font>a<center>* * *</center>b</font></div>`, which its mender kept there, since the words of the next line would otherwise join on; `<h1>Chapter 2<div>The end</div></h1>` is stored as a heading with a paragraph in it, which shows right and is no valid HTML; since that item a drawn line inside a font inside a centred line is gone, so a file whose chapters are parted so is no longer offered a split at its page breaks, as one in a `<div>` never was; and `<menu><li>a</li></menu>` gives an item in no list, on a save too: both in throwaway programs of its second looks the same day
- code: TheCanalaveLibrary.Server/Import/ImportHtmlNormalizer.cs, TheCanalaveLibrary.Tests.Unit/ContentImportTests.cs
- added: 2026-12-30

### TA-0626 · bug · A chapter imported under a heading of two lines has them run together in its title
- do: a chapter's title taken from a heading has a space where the heading has a line break or a new block, as `Chapter 1 The start`, in a file split into chapters, in one imported as a single chapter and in an EPUB
- why: all three take the heading's `TextContent`, which leaves a `<br>` out; on the running app on 2026-12-30 an HTML file with `<h1>Chapter 1<br>The start</h1>` was split into a chapter titled `Chapter 1The start`, and `<h1>Chapter 2<div>The end</div></h1>` into `Chapter 2The end`; the other two by reading; the author sees it in the import's review and can type it right; older than TA-0612, whose mender found it
- code: TheCanalaveLibrary.Server/Import/ChapterSplitter.cs, TheCanalaveLibrary.Server/Import/ServerContentImportService.cs, TheCanalaveLibrary.Server/Import/EpubImportReader.cs
- added: 2026-12-30

### TA-0627 · polish · No member can choose that only the people they follow may comment on their profile or message them
- do: the value `Following` of the two settings, the comment wall's and private messages', goes from the code: from both gates with their refusals and tests, from the conventions' two tables and from the database's check on the stored settings; TA-0566 goes with it
- why: /settings offers Public, Users only and Off for both and shows a stored `Following` as Public, so only a hand-made request to `/api/user-settings/privacy` brings it about; the choice was never finished, and `.claude/rules/cross-cutting/product.md` has such a feature stay unbuilt and lets what nothing drives go; seen by TA-0412's correctness reviewer on 2026-12-30 in the page as the server sends it, with the value put into the database by hand, the rest by its finisher's reading; older than that item
- code: TheCanalaveLibrary.Core/Lookups/ModelEnums.cs, TheCanalaveLibrary.SharedUI/Profiles/PrivacySettingsForm.razor, TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs, TheCanalaveLibrary.Server/Messaging/ServerMessagingWriteService.cs, TheCanalaveLibrary.Server/Data/Configurations/IdentityConfigurations.cs, .claude/skills/canalave-conventions/layer2-services.md
- blocked: until Brian says whether the choice `Following` is finished or goes, put to him on 2026-12-30
- added: 2026-12-30

### TA-0628 · bug · A new message can be written whole to a member who takes none, and only Send says so
- do: once a member is picked in the New Message dialog, or its address names one, the dialog says there that this member takes no private messages, where that is so, before the message is written; Send goes on refusing, with what was typed kept
- why: /settings offers `Off` for private messages, and only the send asks for it, so a member writes a subject and a whole message to somebody who takes none and learns it at the end; the dialog stays open with the text, so nothing is lost; by the reading of TA-0412's correctness reviewer and finisher on 2026-12-30, not driven; older than that item
- code: TheCanalaveLibrary.SharedUI/Messaging/ComposeConversationModal.razor, TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor, TheCanalaveLibrary.Core/Messaging/MessagingParticipantDto.cs, TheCanalaveLibrary.Server/Messaging/ServerMessagingReadService.cs
- added: 2026-12-30

### TA-0629 · bug · The notification settings say that only somebody the member follows tells them of a vouch
- do: the description of the vouch's notification in the settings says that a member vouched for you, whoever it is
- why: it reads `A user you follow vouched for you.`, while `VouchAsync` tells the member of every vouch, whoever gives it, so somebody who turns the setting off turns off more than it says; found by TA-0412's finisher on 2026-12-30 by reading, not driven; the text is seeded, so it needs a migration, as TA-0410's settings may; older than that item
- code: TheCanalaveLibrary.Server/Data/Configurations/NotificationConfigurations.cs
- added: 2026-12-30

### TA-0630 · bug · A story's link stored as Other sends its author to Settings to verify an account no one can verify
- do: under a saved `Also posted on` row of the story form whose platform the site verifies no accounts for, as Other, there is no `Request verification`, no word to verify an account in Settings first and no review status
- why: the form asks only whether the author's account on the link's platform is verified, so it says `verify your Other account in Settings first`, and /settings offers no Other, so the status beside it reads `Not yet requested` for good; the row's data does not say which platforms have a verification; seen by TA-0433's builder on 2026-12-30 on the running app, the status by its fidelity reviewer by reading, older than that item
- code: TheCanalaveLibrary.SharedUI/Stories/StoryPropertiesForm.razor, TheCanalaveLibrary.Core/Stories/StoryExternalLinkDtos.cs, TheCanalaveLibrary.Server/Stories/ServerStoryReadService.cs
- added: 2026-12-30

### TA-0631 · bug · An exported chapter runs paragraphs together, and loses their emphasis and links, where one bold, italic or link holds several
- do: the text, Markdown, Word and PDF exports give each paragraph that stands inside a bold, an italic or a link as a paragraph of its own, with that look and with the link's address where the format has them; or an import puts the look inside each paragraph, so that nothing is stored in that shape
- why: the four writers take the bare text of an element they do not expect between paragraphs, so a stored `<em><p>First memory line.</p><p>Second memory line.</p></em>` is exported as `First memory line.Second memory line.`; the page shows it right, and an edit saved in the text editor puts it right; seen by TA-0612's last look on 2026-12-30 on the running app for text, Markdown and Word, the PDF by reading; the import has stored some files so since before that item, whose mend brought in the one with a `<div>` around it
- code: TheCanalaveLibrary.Server/Export/TxtWriter.cs, TheCanalaveLibrary.Server/Export/MarkdownWriter.cs, TheCanalaveLibrary.Server/Export/DocxWriter.cs, TheCanalaveLibrary.Server/Export/PdfWriter.cs, TheCanalaveLibrary.Server/Import/ImportHtmlNormalizer.cs
- added: 2026-12-30

### TA-0632 · bug · A page turn of the notifications takes the whole page away until the next one has come
- do: on /notifications a page turn leaves the rows, the controls and the pager in place while the next page is read, with the pager on the page asked for, as DF-0090 has it for every other list
- why: `ShowAsync` sets the flag of the page's first load, so `Loading…` stands in place of everything, and the reader's place on the page is gone; found by TA-0313's second look on 2026-12-30 by reading, not driven; older than that item, whose commit says that every other pager behaves so already; TA-0301 is where this page says that a turn failed
- code: TheCanalaveLibrary.SharedUI/Notifications/NotificationsPage.razor
- added: 2026-12-30

### TA-0633 · bug · A group's admin who became its only one since the page was opened leaves without being asked
- do: `Leave` by the group's only admin asks first whenever that is so by then, on a page from before the other admin left, or from before the member was made its admin, too: nothing is changed, and the page shows the question it shows to one it knows to be the only admin
- why: the page asks by the number of admins it last read and the server removes the membership without looking, so two admins who each opened the page while both were there can leave one after the other unasked, and the group waits for a moderator to give it an admin; found on 2026-12-31 by TA-0589's finisher by reading, in the search for other presses that skip a question their page would ask by now, not driven; older than that item; the last admin may still leave once asked
- code: TheCanalaveLibrary.Core/Groups/IGroupWriteService.cs, TheCanalaveLibrary.Server/Groups/ServerGroupWriteService.cs, TheCanalaveLibrary.Server/Groups/GroupEndpoints.cs, TheCanalaveLibrary.Client/Groups/ClientGroupWriteService.cs, TheCanalaveLibrary.SharedUI/Groups/GroupPage.razor
- added: 2026-12-31

### TA-0634 · bug · A confirmation or reset mail that the mail server refuses is told as sent
- do: where the mail server answers a mail that a form asked for with a refusal of its recipient, for good or for now, the page says that the mail could not be sent, as it does where the server does not answer
- why: `SmtpMailTransport.SendAsync` logs such a refusal and drops the mail without telling its caller, so the pages say `Verification email sent.`, a registration leads on to its confirmation page, and the member waits for a mail that never comes; a queue tries a mail again later, this path has none; seen on 2026-12-31 by TA-0394's correctness reviewer on the running app against a mail server that refuses the recipient, on the page that sends the confirmation again and on the one for a forgotten password, the registration by reading; older than that item; `SendSingle_ARecipientAnsweredWith452_IsDropped_NotThrown` of the unit tests holds the present behaviour
- code: TheCanalaveLibrary.Server/Email/SmtpMailTransport.cs, TheCanalaveLibrary.Server/Email/IMailTransport.cs, TheCanalaveLibrary.Tests.Unit/SmtpMailTransportClassificationTests.cs
- added: 2026-12-31

### TA-0635 · bug · A form that sends a mail waits two minutes on a mail server that takes the connection and never answers
- do: where the mail server takes the connection and then stays silent, a form that sends a mail is answered within seconds, not minutes, and says then that the mail could not be sent, as it does where the connection is refused
- why: `SmtpMailTransport` sets no timeout on its `SmtpClient`, whose own is two minutes, so the visitor looks at a page that does not load for that long and may well leave or press again; seen on 2026-12-31 by TA-0394's correctness reviewer on the running app, where the form for a forgotten password was answered after 120 seconds and within about one with the connection refused; the registration and the account's email page send by the same path, by reading; older than that item; the queue of notification mails uses the same client, and a server that is slow to take a mail must not have it sent twice there
- code: TheCanalaveLibrary.Server/Email/SmtpMailTransport.cs
- added: 2026-12-31

### TA-0636 · bug · A component test of a page left while the browser is silent fails now and then
- do: `DraftBackupTests.APage_IsLeft_ThoughTheBrowserDoesNotAnswer_AndTheLogSaysSo` passes in its `canalaveDraftAutosave.letGo` case however slow the machine is, and still fails where the page is not left, or nothing is logged
- why: in that case the browser is silent for the one call alone, so the autosave's own round, due while the page waits, stores what was typed as soon as the page has gone, and the test expects the older draft by itself; on the site the form goes with its page, in the test it stays; seen on 2026-12-31 by TA-0589's mender in a full check, whose three runs of the test alone passed and whose two with a pause of 300 ms before that look each failed; not brought in by that item
- code: TheCanalaveLibrary.Tests.RazorComponents/DraftAutosaveTests.cs
- added: 2026-12-31

### TA-0637 · polish · The text editor shows no space between two lists where the upper one ends in a list within its last item
- do: in the text editor, a numbered list that follows a bulleted one directly, or the reverse, has the space before it that readers get also where the last item above it stands in a level, as `1. c` below `• a` with `1. b` within it
- why: Quill holds both in one flat `<ol>`, and a selector that has to look past the items of a level for the kind of the item they stand in cannot be written, so the rule asks for two items of the outermost level beside each other; the Preview and readers have the space; seen by TA-0617's builder on 2026-12-31 in WebAssembly in the comment box of /blog/2; that item brought it in for a text written in the editor, whose levels were stored flat until then, without the space in either or with it in both, and only for a list that an import had stored in levels is it older; a typed empty line there would be a second one for readers
- code: TheCanalaveLibrary.Server/Styles/app.css, TheCanalaveLibrary.SharedUI/wwwroot/js/rich-text-editor.js
- added: 2026-12-31

### TA-0638 · bug · A comment still on its way when its page is left and opened again is not shown there
- do: a comment or a reply to one that is stored after its page was left and opened again is shown there, as one stored while the page stays open is, on a chapter, a blog post, a group and a member's wall
- why: the page opened again has a comment section of its own, which has read the comments before the new one was stored, and the answer goes to the section that was taken away, which reads them again for nobody, so the member sees no comment and may post it a second time; seen by TA-0472's correctness reviewer in WebAssembly on 2026-12-31 on a blog post, the comment there once the post was opened once more, the other pages by reading; older than that item, and next to TA-0375, whose answers reach the page that is open and are dropped there
- code: TheCanalaveLibrary.SharedUI/Comments/CommentSection.razor
- added: 2026-12-31

### TA-0639 · bug · Messages in the header counts a new message that the list of conversations beside it does not show
- do: a press on Messages in the header, while /messages or one of its conversations is open, reads the list of conversations again, so that it shows what the header then counts
- why: the header counts anew at every navigation, also to the address that is open already, while the page reads its list only as it is first opened, as a conversation is opened or pressed and after an action, so with no conversation open the header went from one unread to two and no row was marked; seen by TA-0472's correctness reviewer in WebAssembly on 2026-12-31, the press from an open conversation by reading; older than that item, which brings what has come in only into the conversation that is open and pressed
- code: TheCanalaveLibrary.SharedUI/Messaging/MessagesPage.razor
- added: 2026-12-31

### TA-0640 · bug · A component test of a stored draft whose read is lost fails now and then
- do: `DraftBackupTests.AStoredDraft_WhoseReadIsLost_IsNotSavedOver_AndIsOfferedOnceItIsRead` passes on every run, and still fails where the draft is saved over or never offered
- why: in one of three runs of the whole component tier by TA-0472's finisher on 2026-12-31, with the run's other copy at work beside it, the draft was not on offer a minute after the browser had answered; why is not known, and that item touches nothing of drafts; TA-0636 is about another test of the same class
- code: TheCanalaveLibrary.Tests.RazorComponents/DraftAutosaveTests.cs
- added: 2026-12-31
