# Build a WidgetRail widget

## Establish what the user can actually do

- Read the active checkout's AGENTS.md, applicable plan and latest user decisions. Confirm the manifest, shipping entry point, widget package and target profile. An identically named sample, installed package or another worktree can exercise different code.
- Write down the shortest useful path from the user's starting point. Include first launch, a meaningful action, an interruption, and returning later. Test the path from empty state before relying on preloaded data. For a connected library this includes obtaining data, resolving a playable item, using it, reopening and recovering from a bad source.
- Identify where a user learns each action without hover or a developer explanation. Pick one obvious primary action per state. Give distinct destinations distinct jobs. Prefer the user's chosen mockup and terminology. Check actual populated, empty, busy, denied, disconnected and partial states.
- For a brand new widget, start with `docs/developers/widget-quickstart.md` and `docs/reference/cli-projects.md`. Choose a sandboxed implementation when supported. Check `application-widgets.md` before proposing full trust. Verify the installed SDK supports each API. Paths below are relative to the current WidgetRail checkout.

## Use the right owner

- The widget owns domain state, policy, identity and user intent. Look for existing SDK primitives before adding timers, command queues, navigation history, selection bookkeeping, visual tree inspection or lifecycle subscriptions. When working in the host checkout, start in `docs/reference` and confirm behavior in `src/WidgetSdk`, `src/WidgetProtocol`, `src/OverlayFrontend.WinUI` and a current consumer.
- Keep generic focus, layout, animation, rendering and playback mechanics with the framework. Diagnose a suspected host gap with a minimal reproduction. A shared fix needs a consumer check across samples, first-party widgets, templates and tests, including equivalent manual implementations. Keep old workers compatible, gate new protocol shapes, validate authority and test real entry points.
- Recheck the action's target at invocation, including account, widget run and exact occurrence where applicable. Ignore late results from replaced operations. Reconcile externally completed changes before retrying them.

## Choose feedback before writing the view

| Event | WidgetRail pattern |
| --- | --- |
| A short acknowledgment such as Playing next or Saved | Create one `WidgetToastSlot` per independent scope using `CreateToastSlot()`. Show `UI.Toast` with a concise title and the affected item. Append the slot's current notice to a stable passive stack, row or grid. |
| A control already displays the result (volume, mute, brightness) | Reflect the requested value immediately when it is safe to do so. Keep the last authoritative value separate. Reconcile after confirmation, restore the latest reading on rejection and skip routine success toasts. |
| Pending work | Prefer a focusable `Busy(true)` state on the affected control, styled with `:busy` without changing geometry. For longer waits use an existing fixed-size region. Keep unrelated controls and cancellation available. Never insert a pending row into a stack or resize a content-sized flyout. |
| A refused or unconfirmed change | Use a short error toast on the originating surface. Keep recovery reachable. Never resend an ambiguous external write to find out whether it succeeded. |
| A choice, permission, data loss risk or recoverable error | Keep an explanation and the next action visible at the relevant control until resolved. Use inline recovery or a proportionate dialog. |
| An event needing attention outside this view | Evaluate the notification API and user preferences. Avoid announcing the same operation twice. |

Never insert a temporary confirmation as an ordinary text row above the workspace. Render the toast outside interactive cards, indexed rows and scrolling item templates. Use separate slots for modal and main content. A pin only gets its own feedback. Clear scoped notices on departure, bound dynamic text, and use the SDK's replacement and expiry behavior. Verify the visual layer in WinUI. A snapshot containing a toast proves only its declaration. See `docs/reference/visual-content.md` and `src/WidgetSdk/WidgetToastSlot.cs`.

## Make navigation and motion predictable

- Use WRSS theme tokens and host controls. Give actions a subtle fill, navigation a recognizable destination affordance, and state a distinct treatment. Keep wording, icons, accessible names and the built-in controller guide consistent. Supply package icons where generic glyphs obscure meaning. Avoid duplicating active controls in Info or a second guide inside the widget.
- Keep input fields, filters, transport and tabs mounted. Use a section transition for an actual destination change. Filtering an existing result set replaces its rows in place. A status change should not move a hit target, steal focus, reset scroll or replace a valid image with a generic icon.
- Walk the layout with pointer, keyboard and controller. From deep lists provide a way to reach important actions and return to the same occurrence. Escape and B should undo one level. Keep widget-edge navigation in the widget. Test both rail positions when relevant. Check the full focus outline, last row, scrollbar clearance, long labels, enlarged text, reduced motion and high contrast. Size dialogs to their content with a bounded scroll region.

## Select the applicable regression checks

Use [the regression guide](regression-checks.md) for lists and navigation, background work, permissions and providers, desktop dock and pins, playback, or packaging. Pick the relevant cases for the feature. It maps failures found in the preview.50 follow-up to checks that can be repeated without that original profile. The plan is historical evidence, not permission to implement unrelated proposals.

## Verify before saying it works

- Start with deterministic state, snapshot and delayed-response tests. Use actual WinUI interaction for focus, motion, clipping and surface handoffs. Look at the populated screen at rest and under input. Check what changed, what stayed in place and whether another input is immediately accepted. A routed controller action, an automation peer, a pointer click and physical hardware provide different evidence.
- Test at the user's scale and on the packaged build. Measure request counts, memory and response time where relevant. Reproduce reported failures before changing safeguards. Test a fresh start and warm return, including a deliberately failed step followed by success.
- Record the starting state, tested build, observed behavior, gaps and user-owned checks in the applicable plan. Distinguish built, installed and verified. An installed binary can be stale even when source tests pass. Keep development installation, full-trust approval, private data access, external mutations and publishing within the user's authorization.
