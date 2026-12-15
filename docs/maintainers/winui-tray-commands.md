# Tray commands and completion

The shell owns the widget rail, radial chooser, direction assignments and
feedback. See [tray quick actions](../developers/tray-quick-actions.md) for
manifest fields and widget handlers and [controls](../users/controls.md) for
keyboard and controller behavior.

## Input and lifetime

A dashboard shortcut targets the selected widget while it is visible. A tray
assignment targets an explicit offer from a particular worker. The bridge
compares the displayed and current offers and rejects a changed target. Only
a wake-enabled action may start a worker on demand. Opening the chooser
does not start a worker.

`WidgetProcessClient.SendControllerInputForWorkerAsync` registers completion
before sending input because the terminal message can race the reply.
`WidgetProcessSession.TryBeginTrayWork` excludes overlapping resident actions
across IDs. Pending work drains on completion or worker retirement. Retirement
must never report success for unfinished work. Tracked work can survive
overlay lifecycle changes. Preserve exact capability reservations and the
ordinary idle deadline.

## Consumer checks

| Consumer | Dispatch and regression coverage |
| --- | --- |
| YouTube Music | Resident dispatch. Queue removal prepares the new next song. Check background Next and stale offers after an edit. |
| Spotify and Discord | Resident dispatch. Check device/account changes, duplicate presses and call identity. |
| YouTube | Resident dispatch. The widget already hands playback to its embedded player. Check an unavailable player. |
| Media Sessions | Retain the exact broker media gesture and reject stale session IDs. |
| Capture Library | Already uses wake-enabled completion. Check screenshot delay, bridge wake and idle behavior. |
| SDK examples and templates | No resident tray handlers to migrate. Use the shared handler and cancellation contract for new commands. |

Use `TrayOutcomeScenarios` in `tests/WidgetRuntime.Tests` to check a delayed
action, overlapping input and retirement. In `tests/YtMusicStandalone.Tests`
exercise removal of the next track, a transition to Background, and a fresh
Next offer. Verify live provider playback separately. When diagnosing a restart,
correlate the worker PID and lifetime log with the request failure. Exit code 1
alone cannot identify a timeout.
