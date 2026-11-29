# Defaults: Claude's standing choices, waiting for Brian

Claude, standing: defaults Claude reasoned out and built because no ruling of Brian's covered them.
The rules for this list are in the plugin's instructions, `Members`, in CLAUDE.md's copy of them.

In The Canalave Library: Brian rules on these after his hands-on pass of the running site, or in
the abstract.

next id: DF-0002

## Entries

### DF-0001 · convention · What counts as the code a full check already passed on
- default: every file git tracks or would track, as it is on disk, and the .NET SDK's version, except Markdown files and `workplan/next-id` and `workplan/order`, which no build, test or code gate reads; a file of any other kind counts as code
- why: listing what does not count makes a new kind of file count as code until someone lists it, so a wrong list costs an extra full run, never a skipped check; a test or gate that starts reading a Markdown file must take that kind off the list
- code: scripts/check.mjs
- taken: 2026-11-28
