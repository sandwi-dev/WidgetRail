Method: dual-agent (A: /root/mapper_design · B: /root/mapper_evidence)

# Controller Mapper v1 design review

16 December 2026 · Impeccable and WinUI design review · 21/40, acceptable for a concept

[Open interactive example](mapper.html) · [Editor](mapper.png) · [Choose output](pick.png) · [Conflict](swap.png) · [Review](review.png) · [Implementation plan](../../controller-remapping-and-game-keyboard-scope.md)

Keep these five original files unchanged for comparison. The Avowed profile starts with an example unsaved B ↔ right-stick click swap. This browser model changes session state only. It does not read real hardware, select the foreground application or run native automation.

## Verdict

Keep the controller drawing, the paired columns and the swap preview. The solid ring on the physical button and dashed ring on its destination tell the player what will happen without requiring them to understand a virtual controller. The most successful moment is seeing both sides of the swap. The weakest is returning to gameplay without knowing whether the layout is active for the intended game. Give that state priority over the button count.

| Heuristic | /4 | Evidence |
|---|---:|---|
| 1. System status | 2 | The draft count is visible. The target and applied profile are ambiguous. |
| 2. Real-world match | 3 | Diagram matches the device. Use both hides a consequence. |
| 3. Control and freedom | 2 | Keep editing works. Reset can change both ends without Undo. |
| 4. Consistency | 2 | Change and Reset look alike but only Reset responds to clicks. |
| 5. Error prevention | 1 | Default is writable and lost outputs escape review. |
| 6. Recognition | 3 | The caption reinforces direction. Review omits previous values. |
| 7. Efficiency | 2 | Direct selection works. A long review cannot be read fully from the keyboard. |
| 8. Minimalism | 3 | Clear hierarchy. Repeated Button labels use width without adding meaning. |
| 9. Recovery | 1 | The mockup lacks a safe fallback and a way to repair targeting. |
| 10. Help | 2 | Helpful footer. Test boundaries and activation need explanation. |

## Priority changes for the native design

1. **P1 · Show who receives the layout.** Keep the controller and profile selector. Add a separate line such as **Avowed · Active when you return** only when the target is confirmed. Distinguish Editing, Active, Default and Waiting by text. Reproduced disabling A and saving over Default in the mockup. Make Default read-only with Duplicate. Allow saving a draft while disconnected. Treat failed foreground recognition as a host concern with Retry and Choose window. That risk is inferred from missing states, not reproduced in a game.
2. **P1 · Make the entire review navigable.** Eight changes occupied 505 px inside 300 px. Tab and arrow keys only reached Save and Keep editing. Page Down and End did not move the list. Put focus in the list when it overflows, show progress and keep actions reachable. Up from X in the picker can land on Disable. Use native directional boundaries and return from conflicts to the previous choice. Give selection a tinted fill and actual focus the only outline. Use the existing SDK modal, collection and host reveal mechanics first.
3. **P1 · Explain consequences before saving.** Use both can leave no button sending B. State that explicitly without preventing intentional unbinding. Show physical input, saved output and proposed output. Calculate unsaved styling against saved state, separately from non-default styling. After saving the swap, Reset on B changes two assignments with neither marked. Show Reset pair and offer Undo.
4. **P1 · Separate editing, identification and testing.** Clicking Change currently does nothing. Make all action prompts actionable or use the shared host guide. In Test, simulating B then focusing X leaves the B result alongside X. Label it Last press or clear it. Add an explicit Identify command, wait for release of its initiating press, keep an accessible list alternative and define how to exit. During test show both physical and mapped input, with game output neutral. Never change overlay controls.
5. **P2 · Reflow at reduced space.** At 960 × 540 the prototype shrinks row text to about 12.5 px and hides the keyboard hint. At 640 × 360 the profile control is about 19 px tall. Use available logical width and text scale to collapse the diagram into a selected-control summary, keep controls readable and offer the full diagram on demand. Test high contrast, long labels and actual couch distance.

## Cognitive load and personas

Three of eight checks raised concerns. The player scans 12 source rows and 12 possible destinations plus Disable and Cancel, then must recall earlier outputs at review. Keep the four-column picker at normal size, group physical families and distinguish the current assignment from focus. Reveal advanced options only on demand.

- A first-time player sees two changes before doing anything. Label example data in the concept and open real profiles clean.
- A keyboard or controller user can miss an entire screen of edits. Test every scroll boundary and selection return.
- An experienced player needs to recover a known layout quickly. Avoid saving over Default or applying a stale game association.

Other details include the profile selector's missing accessible current value, singular change count grammar, and the Use both label when three inputs are involved. Keep the reassurance that WidgetRail controls stay the same.

## Evidence and comparison

Independent design and browser assessments covered Edge at 1280 × 720 plus 960 × 540, 1920 × 1080 and a 640 × 360 stress case. The static detector's two contrast warnings did not match the rendered backgrounds. Viewport scans found no warnings. Rendered heading contrast was about 16.5 to 1 and the demo hint at least 6.7 to 1. No browser console exceptions were reported. No native gamepad, Narrator, foreground switching or in-game interaction was validated.

Compare all four scenes with the native widget, then repeat with a DualSense, a long review, an unavailable game and a changed foreground window. Record focus movement, saved versus active state and recovery separately. Keep the original screenshots as reference, not pixel targets.
