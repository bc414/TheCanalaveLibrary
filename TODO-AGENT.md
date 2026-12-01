# To do, agent: what Claude builds next

Claude, pending: work Claude can do entirely on its own.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

next id: TA-0003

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
