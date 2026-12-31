# The product

What The Canalave Library is built from and on.

- **The spec is Brian's intent for what gets built from here, not a measure of what is built:**
  wherever something is built or changed and no later ruling covers it,
  `canalave_library_unified_spec.md` is its starting intent; code already built that differs from
  the spec keeps its behaviour and gets no `DEFAULTS.md` line unless the difference meets `unseen`
  or `convention`, which in this repo replaces the plugin's rule that every spec deviation gets a
  line, since most differences are Claude's own built choices and would fill his inbox; the spec
  stays whole and is never edited. Giving every deviation a line, and treating the spec as a claim
  that binds nothing until he confirms it, were rejected (chosen 2026-11-27).
- **Spec features that were cut or never finished stay unbuilt:** TCL's readers use whatever
  features the site has and ask for new ones separately, so YAGNI holds and nothing builds such a
  feature unasked; plumbing that nothing drives may be removed unless a ruling of Brian's protects
  it, such as the Spotlight allocator seam. Queuing them as the run's work, as the plugin's own
  reading of the spec would, was rejected (chosen 2026-11-27).
- **What the site offers and lacks only the last step of is a gap in what is built, not an unfinished feature, and is
  filled:** six notifications were about to leave the settings because nothing sent them (typed 2026-12-31: "those seem
  like gaps in implementation").
- **TCL stays on Blazor and .NET:** a rewrite in TypeScript sharing StoryPlanner 3's stack and kit
  was weighed and not chosen (chosen 2026-11-27).
- **The global `InteractiveAuto` render mode is Brian's choice, not Claude's default:** it was set
  by the 2026-07-13 Global Flip, and no consolidation and no default of Claude's changes it; its
  reason and the island mode rejected beside it are the spec's §3.4 and §6.2 (chosen 2026-11-27).
