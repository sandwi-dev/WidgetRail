# Native drawing for WidgetRail

**Targeting preview.50.** Follow the [media and native drawing implementation plan](preview-50-media-and-drawing-plan.md) for the implementation order, consumer decisions and release checks. See [implementation evidence and remaining checks](preview-50-drawing-progress.md) for the current prototype and [drawing reference](../reference/drawings.md) for the proposed public contract.

## Goal and boundaries

Let authors describe small, scalable visuals in ordinary widget trees, including pins and live icons. Keep widgets isolated. A widget supplies data, geometry and intent. The host controls rendering, resources, layout, focus and animation. An existing control remains preferable whenever it already communicates the information well.

Use a drawing in a fixed coordinate space with an explicit view box, uniform fit and clipping by default. For example, the mapper could place a highlight at (453, 163) in the same 600 × 360 coordinate space as its Xbox artwork. Place it above the existing SVG using the existing grid. Keep the button name and assignment in accessible native controls.

## Proposed contract

- SDK and protocol, medium effort. Prototype a passive drawing node with named layers, paths (move, line, cubic and close), circles, arcs, rectangles, fills, strokes and normalized transforms. Start with theme colors. Evaluate gradients, masks and references to authorized artwork only when a consumer needs them. No arbitrary code, direct GPU handles, external URLs or widget render callbacks. Use version admission, stable layer IDs, typed property updates and the existing snapshot/diff machinery. Preserve a fallback for older hosts.
- Host, medium to high effort. Compare existing WinUI paths and Composition shapes with [Win2D](https://learn.microsoft.com/windows/apps/develop/win2d/) for dense paths and effects. Measure cold cost, device recovery, dependency size and compatibility with trimmed and experimental AOT builds before taking a dependency. Cache only within the owning surface and theme generation. Reuse geometry across value changes. Release on unload, eviction and disposal.
- Motion, medium effort. Use existing WRSS recipes, reduced motion settings and host clocks. Coalesce data updates and only animate the visible variant. No per-frame IPC. Stop hidden work when the overlay closes unless an independently visible pin still needs it. Treat artwork, analysis and input permissions separately.
- Input, high effort and deferred. Initially wrap informational drawings in existing action surfaces when needed. For interactive editing, first design keyboard/controller equivalents, hit testing, pointer capture, undo and accessible actions. Keep standard text, buttons and focus management native.
- Set limits for serialized bytes, path segments, nesting, layer count, coordinate range, updates per second and total surface pixels. Reject non-finite and excessive input before allocation. Count both dock variants against existing rail limits. Test malformed scenes and cancellation during device loss. Do not add shaders in the first version.

## Consumer review and pilot order

Use the [installed widget review](preview-50-media-and-drawing-plan.md#5-drawing-decisions-for-the-installed-catalogue) as the single migration list. It covers the 17 enabled packages, Settings and Catalogue, the data each one has, the intended presentation and the reasons to keep existing controls.

1. Prove precise placement with Controller Mapper and changing data with Performance Monitor.
2. Try saved monitor arrangements in Display Controls and session timelines in Playnite Library.
3. Compare the shared YouTube Music and Spotify paths against their existing WRSS motion. Only YouTube Music currently supplies analysis for these two tiles.
4. Evaluate Discord speaking state, Capture Library replay fill, Network Controls signal and Now Playing's compact progress. Keep the remaining controls and trust indicators native.

Playback reliability and [dock action availability](preview-50-media-and-drawing-plan.md#control-availability-across-the-dock) are independent of drawing. Repair those flows before changing the media visuals. No drawing API should be required to make a command work or keep it available.

## First implementation milestone

1. Start with one static mapper highlight positioned on the existing controller SVG. Compare it at several sizes with the current marker. This needs no new input feed. Test scaling, clipping, contrast and the accessible native mapping row before adding paths to the public SDK.
2. Prove updates with a Performance Monitor plot driven by existing samples. Exercise stationary labels, missing samples, threshold changes, worker restart and an independently visible pin. Compare against the current graph at equal sample rate. Keep the simpler control if the new renderer does not help.
3. Only then publish an SDK Gallery example and try the same primitive in a music icon. Require explicit per-surface visibility and one shared data subscription. Test an overlay-to-desktop-dock handoff without double animation, duplicate subscriptions or resurrecting a stopped widget. Preserve the existing WRSS path as a fallback.
4. Decide whether to expose the API based on two working consumers, renderer cost and authoring complexity. An internal drawing experiment alone does not commit the SDK to a new protocol node. Keep normal buttons, text, focus, accessibility and taskbar behavior independent of the renderer.

## Verification and decision

Apply the [per-use performance investigation](preview-50-media-and-drawing-plan.md#acceptance-and-performance) before ruling out a migration. Isolate the expensive stage, correct avoidable implementation costs and measure again with matched scenes. Document remaining constraints and working alternatives for each workload. Keep untested cases open.

1. Capture current native screenshots, frame times, allocations, startup, idle CPU/GPU, GPU memory and update bytes for each pilot. Keep the same display scale, motion preference and content.
2. Prototype the mapper highlight and one changing graph behind a development switch. Compare rendering approaches with the same scene at multiple DPI levels. Verify clipping, resize, theme changes, high contrast and device recreation.
3. Try music updates while switching widgets, hiding the overlay, keeping a pin visible, changing dock width and stopping the worker. Confirm no hidden animation, stale frames, leaking surfaces or focus changes. Exercise controller, keyboard and mouse with real WinUI.
4. Adopt only where the visual gain or measured cost justifies the API. Record decisions per consumer, preserve existing controls where they work better and publish limits, examples and compatibility tests before public use.
