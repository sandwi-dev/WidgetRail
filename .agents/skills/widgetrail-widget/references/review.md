# Review a widget journey

Reproduce from a clean profile or a deterministic fake. Compare with a populated profile. Check the actual entry point and version. Use the [regression guide](regression-checks.md) for the surface involved.

1. Identify the signal, its scope and the state that should survive. Distinguish a lost input, rejected admission, accepted work, confirmation, publication and native presentation. Use opaque step IDs. Never emit tokens, private paths, entered text or account data.
2. Check whether the widget is rebuilding semantics from presentation. Replace manual history, counters, polling and action parsing only where a supported abstraction keeps the same authority, stale-action checks and memory bounds.
3. Follow the resource after leaving, reopening and destroying. Delay one completion past a second selection. Check actual cleanup and the new owner. Test failed admission without a permanent busy flag.
4. Check real controller traversal and pointer use. Requesting focus cannot prove a row was realized, scrolled into view or kept visible through a transition.
5. Run a control with a single guard removed in a disposable copy. Verify the same symptom fails, restore and retest. Measure provider calls, rows retained and response time for a representative large input.
6. Report cause, owner, fix and observed evidence per symptom. Distinguish fake, native, packaged and installed checks. Identify remaining uncertainty and the smallest next check.
