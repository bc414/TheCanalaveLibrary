# To do, agent: what Claude builds next

Claude, pending: work Claude can do entirely on its own.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

next id: TA-0002

## Entries

### TA-0001 · ruling · A group's member list is shown to anyone who can reach the group's page
- do: `GetMembersAsync` returns an existing group's roster to every viewer who can reach the group's page, an M-audience group's interstitial included, with no mature-content or reveal check; a group that does not exist still returns nothing
- why: the 2026-07-26 parent-visibility sweep gated the roster behind `GroupVisibilityGuard`, which Brian's ruling overturns
- code: TheCanalaveLibrary.Server/Groups/ServerGroupReadService.cs, TheCanalaveLibrary.Server/Groups/GroupVisibilityGuard.cs
- source: .claude/rules/features/groups.md
- added: 2026-11-30
