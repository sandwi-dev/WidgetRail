# WidgetRail regression checks

When available, consult the relevant IDs in `docs/maintainers/preview-50-follow-up-plan.md` for the failure history. The checks below also stand alone. Reference document names resolve under `docs/reference/`. Choose the checks applicable to the widget.

## Feedback and surface layout

- Use a fake provider with a gate. Hold a representative command for at least two seconds. Capture the view before the action, immediately after input, during the delay, after success, after refusal and after feedback clears. An immediate fake or a test that only waits for idle skips the most important frame.
- Repeat in the main widget and each applicable modal, interactive pin and dock flyout. Use the real selection routes. In WinUI, measure the focused control, neighboring controls, header actions and surface bounds. Check focus identity, scroll position and hit targets. Changing text width, including percentages and state labels, can shift controls even when the tree is unchanged. Snapshot shape alone cannot prove stability.
- While one device is pending, operate a different one. Check that independent requests proceed and cannot clear one another. Confirm repeated input cannot duplicate an external write. Exercise both denial and an ambiguous result, including late external changes. Expect rollback to the latest observed value and one scoped toast, no per-adjustment success notices and no stale feedback after leaving and returning.

- Use the normal operation refresh when controls read IsBusy or rely on completion to show a result. For nonvisual RunLatest work, use invalidateOnBusy: false only if every visible success, error and cancellation path already publishes its own update. Check both completion and supersession.

- Issue Play next twice on different items. Expect one short, specific confirmation. Measure a stable control before, during and after expiry. Check the second notice replaces the first, an old expiry cannot dismiss its replacement, and the underlying UI remains clickable. Enter a modal while a notice is visible, trigger a modal action and close it. No old confirmation should reappear or be copied to a pin.
- Trigger a failure next. If it requires a source, permission or correction, leave a reachable next step. Verify it still works after navigation and does not disappear on a timer. Preserve recoverable user data and explicit consent.
- Inspect every implemented page with realistic content. Check headings versus actions without hover. Inspect vertical alignment of labeled inputs beside buttons, focus rings at the scroll boundary, artwork cropping, controls over moving video and half-visible labels under a horizontal scrollbar. Verify each modal with its smallest and largest content.
- Look up `visual-content.md`, `wrss.md`, `accessibility.md` and `controller-ui-components.md`. Related cases include M2–M6, P11–P14, E30–E44 and E74–E75.

## Navigation, lists and changes outside the widget

- Test a single occurrence move on a short list and above 512 entries. Use ReportLargeMoves on loaded collections when large single moves matter. Verify realized neighbors, focus, scroll and stale action rejection. Expect a fresh reconciliation for a complex reorder.

- Use the SDK navigator, shared root scope for persistent tabs, indexed collections and focus-return support. Preserve domain keys, query generation and occurrence identity. The third copy of a repeated item must return to that copy, even after a sort, removal or delayed reply. Check the fallback if the exact item vanished.
- With a slow load pending, change tabs immediately, filter repeatedly, open a result, go Back and make another selection. Verify query, filter, source, focus, scroll and details agree. On a type-only filter, compare request counters and section identity before and after. Do not refetch an already available result set or animate the whole pane. Local-only search must remain local.
- Reopen a warm collection while browsing far down it. Correlate watcher events with actual content identity. Thumbnail reads, access times and a subscription acknowledgment can occur without a logical edit. Confirm an actual insert, rename, deletion or changed preview still updates and warns appropriately. Never fix false positives by silencing genuine changes.
- Reproduce a large collection with repeated albums and duplicate playlist entries. Separate index building, row realization, queue creation, selection changes and snapshot size. Keep work proportional to the change where possible. Measure the first press after reopen, a tail lookup and a single-item change. Check idle CPU and retained resources after teardown.
- Look up `routes.md`, `collections.md`, `async-work.md` and `controller-input.md`. Cases C1–C8, UX1, E11–E13, E24–E29 and E72.

## Permissions, services and data

- Expose an explicit permission action where the capability is needed. Distinguish unavailable, unrequested, denied and revoked. Exercise a normal refresh too. After authorization, restore the intended normal design. Bind app-specific preferences to stable app identities, preserve shared profiles and define a safe fallback for an unknown app or disconnected device.
- Test import into an empty collection through the real entry point. Keep credentials with their owner and transfer only supported data. Preserve order, duplicates and missing entries across retries and restarts. Never turn an ambiguous name, cached hit or thumbnail into proof of entitlement or playable delivery. Separate user choice, metadata, matching and delivery.
- For concurrent sources, scope work to account, provider setting, request and item. Enforce the configured deadline, cap concurrency and count calls. Exercise refused, expired, malformed, slow, missing and successful responses. Trigger a second action before the first resolves. Stale replies must neither take over nor silently replay a remote side effect. Redact install links, query tokens, private paths and identifiers from messages and test output.
- Cache each kind of data according to its lifetime. A metadata entry, an expiring delivery URL and verified offline bytes serve different purposes. Check a warm restart with networking unavailable. Check existing authorized offline copies before asking a service. Avoid waiting on a background write before starting playback. Clear, shrink or revoke during an in-flight read and verify old results cannot refill the cache.
- Look up `widget-permissions.md`, `widget-intents.md`, `private-widget-state.md`, `file-sharing.md` and `artwork-disk-cache.md`. Cases M1–M10, I1–I6, D1–D5, E1–E8, E14–E22 and E60–E73.

## Dock, pins and background actions

- Design main, compact, pin and flyout content for their actual widths and available height. Let the host supply outer chrome. A transparent game overlay may need a distinct dock presentation. Avoid stacked opaque panels inside acrylic, duplicate headings and controls. Test one item, many items and competing pins.
- Publish coherent activity and artwork for the same worker. Treat paused, pending, stopped and unavailable separately. Retain context across a replacement when appropriate. Disable a temporarily unavailable action without moving another action under the pointer. Never keep a stale callback. Distinguish an inactive widget from an active widget with no actionable item.
- With the overlay closed, open the panel, execute two different actions, dismiss by clicking outside, reopen and check the actual outcome in the main view. Check double presses, context menus in groups, direct dock-to-other-control clicks, one-item queues, a failed intermediate item and recovery. No extra initialization, focus jump or repeated service lookup on warm open.
- Look up `pinned-layouts.md`, `widget-activity.md`, `tray-status.md` and `widget-residency.md`. Cases E9–E10, E15–E17, E63–E70, E74 and U8.

## Native media

- Measure every rendered frame through More options, Back, settings and rapid track changes. Track unchanged artwork, seek slot, actual gain and play intent as well as geometry. Also verify that a retired worker or a removed image cannot contribute old pixels.

- Prefer native persistent playback and declarative transport bindings. Keep playback position, seek gestures, timed lyrics and animation on the host clock. Do not submit snapshots at animation frequency. For a custom scrubber retain the native slider's hit area, semantics and adjustment. Paint progress once. Label decorative graphics honestly.
- Move the same item through main, pin, dock and fullscreen. Count decoders and Windows sessions. Verify the current item, position, pause state, volume and focus survive. Inspect return bounds over intermediate frames. A reused decoder alone does not prove a smooth visual transition. Test reduced motion, rapid reversal, cancellation, invalid replacement and hidden playback. Test pointer click versus drag, overlays, sliders, menus and double-click.
- Use only metadata actually available for the playing resource. Omit unknown values. Track playback revisions so a late observation cannot relabel a replacement. A selected bitrate preference is not a measured bitrate.
- Look up `widget-media-player.md`, `drawings.md` and `line-graphs.md`. Cases V5–V7, P1–P14, UX2–UX3 and E74–E75.

## Build and verify

- Validate the manifest, styles, SDK compatibility and the entry point actually loaded. Run the widget's focused suite and relevant host checks, then exercise the packaged worker with the trimmed frontend when affected. Check source-generated serialization for each new payload, protocol floors and older workers. Compare cold and warm runs with equivalent fixtures.
- Prefer an isolated development profile, a disposable copy for upgrade tests and non-mutating fixtures for failure cases. Before an authorized instance change, verify the executable and profile, account for unsaved work, protect existing state and confirm the active package and bridge afterward. Never infer publication approval from an installation request.
- Look up `widget-tests.md`, `widget-packaging.md` and `cli-workflows.md`. Cases Q1–Q5 and U1–U10. Treat release and user-operated hardware checks according to the current request.
