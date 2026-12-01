# Comments

How a comment claiming a control is checked.

## Comments That Assert a Control

- A comment that says a guard, filter, cascade, throttle or other control exists is a **claim about the code**, and later sessions trust it instead of re-reading the code. **Verify the claim when you write it.** Read the code that provides the control (the query filter's declaration, the FK's `OnDelete`, the guard's call site). Never carry a claim from another comment, a spec section or memory. If the control lives somewhere else, say where. **Correct a load-bearing false comment with a `CORRECTION (WU-X):` note** in place of the old text. Say what it used to claim and why that was false, then what is true. `Load-bearing` means it described a control that did not exist, so a reader would skip a check or `simplify` a real one away. Precedents: `ServerGroupWriteService.cs` (`JoinAsync`) and `ServerCustomListWriteService.cs` (`AddStoryAsync`). A stale citation or stale tense gets a plain rewrite. (incident 2026-08-03: a service audit found about a dozen false control comments, one of which hid a missing audience check on group join)
