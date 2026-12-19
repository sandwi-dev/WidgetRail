# Offering tray quick actions

Declare stable actions in the widget package's manifest. The host can list them while the worker is stopped.

```json
"trayActions": [
  { "id": "mute", "label": "Mute or unmute" },
  { "id": "sync", "label": "Sync now", "wakeOnInvoke": true }
]
```

## Refreshing the offer after a command

Publish changes through your usual widget model. The bridge lets a visible
or keep-alive worker invalidate its view normally. When a resident worker
is suspended in the background, its normal invalidations are suppressed.
A successful resident tray action on that worker allows one fresh
snapshot so the next click can see the updated state. The bridge waits for
the final outcome, including for asynchronous handlers. Commit the result
before returning success. This applies to all action types.

When a desktop dock transport exposes an existing media-session command,
the host keeps its provider visible while the controls are in view. Use the
normal media subscription to confirm which direction is available. A queued
Play request alone cannot establish that Pause is available. Hiding or
scrolling away releases that visibility unless another surface needs it.

The background refresh is bound to the same worker run and cached presentation.
It does not wake a stopped worker, reset an idle timeout, grant a read
or retry an action. A rejected action leaves the previous offer alone.
For `wakeOnInvoke` jobs, admission can precede completion. Use the tracked
work and preparation paths described below.

## Desktop dock controls

An optional `dock` field places an existing command on a tall desktop
tile. The same command remains assignable to a tray direction. Use distinct
orders from 0 to 2. A single command can supply a short caption.
For a call's Deafen toggle, use the `headphones` glyph (protocol 152).
Reserve `volume` for speaker volume.

```json
"trayActions": [
  { "id": "previous", "label": "Previous track", "dock": { "glyph": "previous", "order": 0 } },
  { "id": "play-pause", "label": "Play or pause", "dock": { "glyph": "play", "playingGlyph": "pause", "order": 1 } },
  { "id": "next", "label": "Next track", "dock": { "glyph": "next", "order": 2 } }
]
```

To use an SVG, declare it in the widget's existing `iconAssets` inventory.
Add `packageIcon` alongside the fallback glyph. The dock resolves it using
the same package checks and color modes as `WidgetIcon.PackageSvg`.
For example, Discord declares this control for its voice session.

```json
{
  "id": "deafen",
  "label": "Deafen or undeafen",
  "dock": {
    "glyph": "headphones",
    "order": 1,
    "packageIcon": { "assetId": "discord.voice", "colorMode": "themeTint" }
  }
}
```

Use `playingPackageIcon` alongside `playingGlyph` for alternate artwork during
playback. Without that alternate asset, the playing glyph appears on its own.
Code generating these declarations can use `WithIcon(WidgetIcon)` on either a
dock action or a panel, and `WithPlayingIcon(WidgetIcon)` on a dock action.
Only this package's declared assets can be used. These fields require a host
that understands the updated manifest schema.

For independent toggles, declare `selectedGlyph` and optional
`selectedPackageIcon` on the dock action (or use `WithSelectedIcon(WidgetIcon)`).
Publish the confirmed state on each quick action using protocol 154.

```csharp
var mute = new WidgetQuickAction(ControllerButton.X, command,
    muted ? "Unmute" : "Mute")
{
    TrayOffer = new("mute", command),
    DockSelected = muted
};
```

When `DockSelected` is true the selected icon replaces the ordinary icon
if declared. False uses the ordinary icon. Omitting the property preserves
the playback behavior for media controls. The label describes what pressing
the button will do. The icon shows the current state. Keep the target key
specific to the current command and session.

The host checks the current offer at invocation and handles presentation and feedback. The
declaration grants no permissions. A dock control cannot silently substitute
a different capture operation. Widgets should keep using their normal
tray handler and report completion there.

With `pinningSupported` enabled, the manifest's `presentation` can
advertise up to four existing pinned layouts as flyouts. Passive layouts
remain read-only.

```json
"dockPanels": [
  { "layoutId": "mixer.levels", "name": "Audio Mixer", "icon": "volume", "defaultVisibility": "always" },
  { "layoutId": "mixer.output", "name": "Output device", "icon": "volume" }
]
```

Use optional `defaultVisibility` to suggest a shortcut on the desktop dock.
Omit it or use `off` for a menu-only panel. Use `always` for a generally useful
control such as Mixer levels. Choose `duringActivity` for a contextual panel
such as a player's queue. Declare `"contextual": true` in that case.
The default applies only until the user picks a mode in **Extra widget controls**.
Choosing **Widget default** restores it. Declaring a default never enables
the dock, starts a widget, selects a layout or grants any permission.

Each entry has a unique layout ID, a name of up to 48 characters and
a glyph. The optional `packageIcon` object alongside `icon` works for both
the flyout menu and its saved shortcut. Use `"contextual": true` for views that require an ongoing
session. Publish that layout with the existing pinned-layout API while
the session exists. For a music player, keep it published while a track
is loaded, including while paused. For a voice call, keep it published
while connected, including while muted. Remove the layout when the session
ends. A change to the live icon, audio state or shortcut availability
does not end a session.

The host checks the current widget identity, selects the layout temporarily
and releases it on dismissal or withdrawal. A selected layout cannot be
opened twice. A pin occupying the same selection slot hides that flyout in
menus and disables its saved shortcut until the pin is removed. Different
layouts marked `IndependentSelection` have their own slots.
Give a multi-column panel a minimum and preferred width in
its surface hints. The dock uses those widths within the monitor work area.
For a different body, a narrower preferred width, or a custom heading, see
[Give the dock a different layout](../reference/pinned-layouts.md#give-the-dock-a-different-layout).

## Publish a tray offer

When the command is available, add a `TrayOffer` to a published `WidgetQuickAction`. Its ID matches the manifest. Its target key identifies the account, resource and intended change. For example, Discord's key changes when the account, call, or current mute state changes. Use an opaque identifier without secrets. A display name or list index is insufficient.

Override `OnTrayActionAsync(TrayActionOffer offer, CancellationToken token)`. Recheck the current target. Return `TrayActionResult.Success` after completing the command, or return `TrayActionResult.Unavailable("The selected player disconnected.")` with a short explanation. The host delivers the reason for that press even if the worker finishes later. Returning the default result rejects the command with the host’s stale-target message. Send the exact operation to that target. The host can call this method on an already-resident background worker. Opening the chooser never starts it. Offscreen handlers must respect the cancellation token and existing capability grants. The host grants a one-use media transport operation only for the specified session and command. A physical dashboard gesture keeps its existing authority.

Omit the live offer when the command is unavailable. The assignment stays visible and becomes usable again when an appropriate offer is published. Set `TrayOnly` for an offer whose underlying control is unavailable on the widget's dashboard. Set `EmbeddedSessionId` if the command requires an existing, ready native embedded player.

Use `WidgetView.WithUnavailableTrayActions` to explain why specific manifest actions are unavailable in the current snapshot. Give the user a short next step, up to 160 characters on one line. The helper skips IDs already offered by the view. Clearing the reason or publishing a valid offer takes effect on the next snapshot or incremental update.

```csharp
return inVoiceCall ? view : view.WithUnavailableTrayActions(
    "Join a voice call to use Discord voice controls.", "mute", "deafen");
```

The desktop menu shows the action name and D-pad direction alongside a state icon. A blocked symbol marks unavailable assignments, a clock marks work in progress, and a plus marks an empty slot. The tooltip and accessible name carry the details. If the provider is removed, the saved action label identifies the assignment. Older assignments without a label use the stored action ID. Pressing an unavailable direction on the radial tray shows the reason in a banner. If the configured fallback is currently executable, the tray displays its label and pressing the direction invokes it.

An optional manifest `fallbackId` names one other action in the same package. The user can enable that fallback in the chooser. To make the alternate eligible, its current live offer must set `AvailableAsFallbackFor` to the primary action's ID. A fallback displays its own label before activation. A wake-enabled slot can declare a `statusOperation` to let the tray choose one hint from host state while the worker sleeps. Capture Library uses `capture.replay.start`, `capture.replay.save` and `capture.replay.stop`. The hint grants no permissions. A press must produce a matching live offer for the displayed operation and recorder session or revision. Background bindings without status metadata can display both configured labels. Each explicit press prepares a fresh offer, including when the worker is still in its reuse interval. Visible widget and pin offers retain their exact displayed target. A failed or stale command never invokes a second command automatically.

## Responding before the worker deadline

The bridge allows **2 seconds** for the worker to answer an input request.
If it receives no reply, it can terminate the worker. A replacement worker
loses in-memory state such as the playback queue.

Validate the target immediately. Avoid `.Result`, `.Wait()`, blocking I/O and
expensive preparation before the first incomplete `await`. Declaring an
`async` method alone does not yield control. Pass the cancellation token
through and bound the provider request separately.

The host tracks completion for wake-enabled actions and for resident tray
actions without a reserved broker command. A pending reply frees the input
channel while the tray continues to show progress. The host accepts only one
resident action at a time per worker. A delayed press must still match its
original target. Do not retry an uncertain provider write automatically.

An exact broker-authorized media command keeps its existing gesture and
response path. Do not assume every request has deferred completion. A worker
blocked before it replies remains subject to the watchdog.

## Background work

Each action defaults to resident-only dispatch. Set `wakeOnInvoke` on an action that can run after a cold start. The host checks the installed generation, prepares the action in Background, and obtains a fresh offer. Override `PrepareTrayActionAsync` to refresh the state needed for an explicit press. Publish named offers through `WidgetQuickAction.ForTray`. The user assigns their directions.

Return or await the actual work from `OnTrayActionAsync`. The SDK signals completion to the host. Tracking completion does not enable cold starts.

For a cold-woken worker, the five-second reuse interval starts once tracked work finishes. Opening the widget promotes that run to its ordinary lifecycle. When the user leaves, its normal idle delay starts. Outstanding work can keep the process alive beyond that deadline. A widget handing off a host-backed job can return after acceptance. For example, `CaptureToLibraryAsync` hands confirmation, file writing and final feedback to the host. An explicitly stopped provider stays stopped.

Capture commands require the exact capture gesture and the package's existing permissions. Saving also requires capture-library save permission. Replay controls bind to the observed recorder revision or session. If a prepared offer sets `NeedsPermission`, the tray offers to open the widget for its ordinary permission flow.
