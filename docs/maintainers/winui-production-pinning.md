# Production WinUI pin coordination

`OverlayShellPage.Pinning` owns up to six pinned surfaces and one selected input
target. Each surface owns its native window and presentation receipt.
The tray exposes authored pinned layouts and eligible full-widget layouts. The
presenter receives the genuine session selection/projection; the shell never
manufactures a main frame to represent the pin.

## Lifetime and input

Main-widget selection, pin selection and teardown share the shell transition
semaphore. Widget lifecycle is the union of visible main/pinned ownership: hiding
the main overlay suspends its native presenter, while a visible pin keeps the
worker Visible. Opening a pin from the overlay requires explicit entry. With
the overlay closed, an interactive layout can opt into native mouse and keyboard
input through the user's saved placement preference. Dispatch still checks
native foreground ownership, the current selection, widget incarnation and
displayed action binding. Passive UI Automation attempts fail admission.

The existing controller stream routes to the selected input surface. View enters
or leaves the sole pin. With several pins, View from main opens a named chooser.
Highlighting a choice outlines its real native window. A confirms the target.
An unhandled B returns to main. LB+RB+X closes the active pin or opens the chooser. The pin does not start
another controller reader. Main-window deactivation is not pin deactivation:
transferring focus between the two HWNDs must not cancel entry. The pin's own
activation event relinquishes interaction when its native focus is lost.

Closing the overlay ends controller interaction. After the exit animation,
`RefreshPinPointerAdmission` enables direct input only for current, visible,
opted-in interactive layouts. The host does not call `Activate` on their behalf.
Native focus can move on click. Reopening revokes desktop input before the
usual first-click activation and adjustment paths resume. Desktop input never
selects a controller destination or installs a keyboard hook.
WinUI retains logical focus independently in each window's XamlRoot. A weak,
root-scoped presentation policy suppresses focused/pressed computed states and
native focus visuals whenever the pin lacks interaction or native foreground.
The shared style adapter applies it to ordinary controls, nested presenters and
realized collection items. Logical focus stays remembered; no native/XAML focus
operation is performed on exit, and content remains enabled and mounted.
Explicit interactive entry restores focus presentation on the retained target.
Unpinning retires the presenter and native window, then revokes the selected
worker demand. Shutdown preserves placement preferences only. Selected widget,
layout, interaction and playback state are session-only and are not restored. Catalog removal, incarnation
replacement and failed pin publications retire the corresponding surface.

## Persistence and placement

`winui-pinned-state.json` belongs to the explicit settings profile. It records
bounded placement entries: logical dimensions, monitor identity, relative
work-area position, opacity and `DesktopInput`. Missing or false means
click-through. Save commits this switch with the other adjustments. A
switch-only save keeps the preferred monitor and geometry. The shell separately records opted-in layouts marked `IndependentSelection`
and `RestoreWhenAvailable`. It checks installed identity and a current layout
declaration before reopening a remembered pin. See [user-facing pin behavior](../users/pinning.md)
and [pinned layout contracts](../reference/pinned-layouts.md).

If the preferred rectangle is occupied, opening chooses the nearest available
placement on that monitor. Automatic displacement preserves the saved geometry.
Only an explicit move/resize save replaces it. Saving opacity preserves the
existing preferred geometry. Discord screen slots use stable layout keys
`discord.stream`, `discord.stream.2` and `discord.stream.3`. A surviving stream
keeps its slot. These three authored receiver slots are Discord policy; the host
allows six pins across widgets and webapps.
Additional browser pages use `host.browser.popup` and numbered suffixes.

Placement uses the current monitor's work area and appearance settings. Moving
outward at an aligned display edge transfers the pin to the nearest display in
that direction, preserving logical size. The adjustment captures display topology
once, and topology changes cancel its preview. Per-display interface settings
apply after save or cancel. Explicit edits persist geometry. Browser and embedded-media owners
retain one live surface per document and transfer it through the host's placement
policy; ordinary pinned roots use separate XAML presentation. A visible Browser
pin retains the page when its main widget opens, showing a notice in the main
view instead of moving the page twice.

Unified position/size/opacity adjustment retains the underlying radial context. Ending
adjustment restores the prior valid UI owner instead of unconditionally focusing
the tray. The tray offers Replace pin first for an eligible different widget,
followed by Unpin, Adjust pin and Interact. Multiple authored
layouts use the chooser; cancellation and stale selections preserve the old pin.

## Desktop input coverage

| Surface | Host behavior |
| --- | --- |
| Native controls in Spotify, YouTube Music, Discord voice, Media Sessions, SDK Gallery and media templates | Use the presenter's existing pinned action and slider dispatch. |
| Browser, full widget, webapp and pop-out | The current browser slot receives input. Its document and profile stay attached. |
| YouTube and the embedded media sample | The existing compact player handles transport commands from the foreground pin. |
| Discord screen shares and participants, Playnite achievement progress, passive SDK Gallery readout | Always click-through. The toolbar omits the switch. |
| Notifications and adjustment tools | Separate host windows. No saved desktop input mode. |

The `--validate-desktop-pin` fixture exercises SDK Gallery in a dedicated
profile. Add `--desktop-browser-input` with Browser as the initial widget for
a local WebView page. The embedded media fixture supports
`--embedded-sample-pin-only --desktop-media-input` to test transport commands
without contacting a streaming service.

## Controller placement adjustment

The tray's **Adjust pin** command starts a reversible host-owned preview.
The left stick moves continuously using elapsed controller sample time and stick
deflection. D-pad presses snap to six positions on the current work area.
The right stick resizes, LB/RB changes opacity, A saves,
B cancels and X closes the exact pin without committing unfinished edits.
Keyboard arrows move, Shift+arrows resize, Enter saves and Escape cancels. The
host owns input through a single floating adjustment toolbar; the pinned content
remains passive and its themed border identifies the edited surface. The semantic guide shows
the current host commands. Widget controls do not receive adjustment input.

The toolbar uses the existing peer-window lifecycle, independent opacity and
monitor-clamped placement. It is not a seventh selectable pin. Its callbacks
capture the exact adjustment and surface identity; retired controls cannot
mutate a later adjustment. Global, tray and SDK management enter adjustment
directly after any target chooser. Inactive pins accept right-click adjustment
only while the overlay is open; active content retains its context menu.

Right-stick resize uses 32-DIP steps with a 250 ms initial delay, an 80 ms
repeat and axis hysteresis. Left-stick movement carries fractional pixels,
ramps speed over 350 ms at full tilt and caps elapsed time after a stall.
Position-only updates reuse the measured toolbar and move both windows
without resizing their XAML islands. The placement policy applies declared min/max sizes,
monitor DPI and work-area bounds. The preview never writes preferences until A.
Commit serializes with pin selection/removal and uses the existing atomic store;
failed persistence restores the starting placement. Cancel, hide, deactivation
or disconnect restore it without a write. A is the commit boundary, so hiding
after A does not convert an in-progress atomic save into cancellation.

The coordinator retains logical placement before native DPI notifications.
Queued reconciliation therefore does not divide already-scaled HWND pixels by
the old monitor scale. Monitor/work-area changes cancel an active preview and
resolve its anchor on the remaining displays. Interface zoom refreshes the
authored size limits without introducing a second scaling transform.

The pin adjustment input policy is shared by ordinary widget and media pins.
Widget packages, SDK examples and templates supply size limits and layouts.
The toolbar and notification windows also use the native peer placement helper.
They get the position-only move optimization, while snap and stick travel
apply only to an active pin adjustment.

## Independent display appearance (2026-09-30)

Ordinary and compact-media pins resolve saved interface/text scale from their own
physical monitor identity. Hidden placement uses shared read-only Windows display
helpers, then chooses final dimensions before showing the peer. Monitor/DPI changes
refresh that identity; request revisions and current pin ownership reject late
results. Unavailable identity uses global defaults, never the main window's override.
This lookup does not report a new main display to the broker or redirect Settings.

Each pin owns its popup theme context. Computed text scaling is presenter-scoped,
including nested/indexed row content; shell/media chrome owns its own text scale.
Changing one window's text size cannot overwrite the other's. Native controls keep
their identities and scope subscriptions are released on unload/disposal. The
existing placement policy still separates interface zoom from monitor pixel DPI;
temporary reconciliation does not persist geometry without an explicit user edit.
