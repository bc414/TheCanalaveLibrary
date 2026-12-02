# Comments

How a comment claiming a control is checked, and what a comment may cite.

## Comments That Assert a Control

- A comment that says a guard, filter, cascade, throttle or other control exists is a **claim about the code**, and later sessions trust it instead of re-reading the code. **Verify the claim when you write it.** Read the code that provides the control (the query filter's declaration, the FK's `OnDelete`, the guard's call site). Never carry a claim from another comment, a spec section or memory. If the control lives somewhere else, say where. **Correct a load-bearing false comment with a `CORRECTION (WU-X):` note** in place of the old text. Say what it used to claim and why that was false, then what is true. `Load-bearing` means it described a control that did not exist, so a reader would skip a check or `simplify` a real one away. Precedents: `ServerGroupWriteService.cs` (`JoinAsync`) and `ServerCustomListWriteService.cs` (`AddStoryAsync`). A stale citation or stale tense gets a plain rewrite. (incident 2026-08-03: a service audit found about a dozen false control comments, one of which hid a missing audience check on group join)

## Comments That Cite Decisions

- **A comment never cites a rule file, a list entry or an old doc's id.** A ruling reaches the code it governs through its rule file's `paths:`, and open work reaches it through its entry's `code:`, so a comment keeps only its reason and, where the choice is Brian's, says so (`owner ruling`); where a rule file's `paths:` do not load it for code its ruling governs, the `paths:` are widened, never the comment. Re-pointing old-doc citations to rule-file paths and entry ids was rejected as the reverse of how rules load (typed 2026-12-01: "The rule files are supposed to be loaded whenever that file is touched").
