# Troubleshooting

## The overlay does not open

Try **Shift + F1** on a new profile or **View + Menu** on a controller.
If the keyboard shortcut fails, click the WidgetRail icon in the Windows
notification area and open **Settings → Controllers → Overlay keyboard shortcut**.
Existing profiles may have the shortcut disabled or set to different keys.
The editor reports whether the saved combination is available. If Windows or
another app owns it, choose a different combination.
The opening shortcut can be changed to Guide in Settings. Release both buttons
after reconnecting a controller before trying the shortcut again.

If WidgetRail is not running, open WidgetRail from the Start menu. For a source build, follow
[Building from source](../maintainers/building.md).

## The overlay is visible but not focused

Windows sometimes keeps another app in the foreground even when WidgetRail is
visible. This can happen with Task Manager, Windows Settings, some games, and
elevated windows. It is not proof that every affected app is elevated.

The guide shows **Focus blocked** if Windows refuses the overlay's activation
attempt and fallback. Input can still reach the other app, and app switching may
fail. Click inside WidgetRail to try to give it focus. If that does not work,
use Alt+Tab to switch to the desktop or a regular app, then reopen the overlay.
The warning clears when WidgetRail gains foreground focus or the overlay closes.

This is separate from Exclusive control and from a widget's Windows permissions.
Some protected or elevated windows may still refuse switching or previews after
the overlay gains focus.

## The overlay opens but a widget cannot control Windows

Open **Settings → Widgets**, select the widget and review its
permissions. Optional widgets, including those preinstalled by Production,
receive no capability grants from installation. Audio, networking, window
management and power operations require their respective permissions. The sealed
built-in widgets have host-managed defaults; explicit user denials are preserved.

A provider can still reject an operation after permission is granted: for
example, the device may have disconnected or Windows may prevent a window switch.
Use the message shown by the widget to decide whether to retry.

## The controller stops working in Xbox mode

Open WidgetRail with your keyboard shortcut (**Shift + F1** by default) or
the dock. Check **Settings → Controllers → Exclusive control**. If you see
**Paused in Xbox mode**, WidgetRail has released the controller. Press
**Win + F11** to return to the desktop and resume remapping. If Exclusive
control is still active, turn it off manually. If Settings offers **Restore
controller access**, use it to retry cleanup. [Xbox mode details](known-limitations.md#xbox-mode).

## Controller input behaves strangely in a game

If the game also responds while WidgetRail is open, first check for **Focus
blocked** and follow the foreground steps above. Receiving controller input in
WidgetRail does not prove that the game has stopped receiving it. Check Windows
Game Bar and shortcut conflicts in [Getting started](getting-started.md#recommended-windows-settings).

Turn **Exclusive control off** in Settings first. It is optional and is not
needed for ordinary overlay navigation. Close and reopen affected applications
after changing it; a running application may keep its previous controller connection.

Exclusive control can produce duplicate input in Windows Settings and the app
switcher. Elevated games can also prevent foreground activation. See
[Known limitations](known-limitations.md).

## A widget stops responding

Select the widget on the tray. Open **Menu → Widget → Restart widget**.
Check Settings diagnostics for a failure message. Reloading can discard that
widget's current transient page state.

For service widgets, check the widget's setup instructions, authentication
and the provider's availability before repeatedly retrying. Repeated requests
can worsen rate limiting.

## A quick action stalls or music starts over

Watch the tray indicator while the command runs. An unavailable command can
mean the selected device, queue or account changed. Reopen the widget and
check the current target before trying again. A slow lookup can finish while
the overlay is closed. Pressing Next again while a command is busy can be
rejected.

If playback starts over, note the time, widget, last queue edit and whether
the overlay was open. Include those details in a [support report](../reference/support-reports.md).
An empty queue after a worker restart and a skip caused by unavailable audio
need different investigation. See [YouTube Music](../../samples/YtMusicWidget/README.md)
and [Spotify playback](../../samples/SpotifyWidget/README.md).

## Replay stopped or a clip is missing

Open **Capture Library → Capture settings → Replay recording**. Check **Last
interruption** for the recorded time, reason and whether automatic restart was
blocked. The row appears only when an interruption was recorded. Confirm that
one approved app has an eligible window before starting again. An application
audio warning can appear while the video is still recording.

If the clip is in Capture Library but missing in Playnite, check access and
[game session matching](../reference/playnite-library.md#game-session-captures).
Saving the file and associating it with a game are separate operations.

## A downloaded widget or theme will not install

Use a package built for the supported host/SDK contracts. A file extension or
successful download does not establish compatibility.

Do not rename files, bypass validation or change a package's manifest to force
it to load. Obtain a compatible package from its author. Review full-trust
applications as you would other Windows software.

Full-access packages such as Playnite Library require an explicit confirmation
after file selection. **Cancel** is selected by default. Approving a fresh install through Settings or Catalogue installs and enables the
widget; features request permissions when needed. Updates keep the previous enabled
state. CLI installation leaves a new widget disabled until you enable it in Settings.
A cancelled or expired review does not install the package. If an older build only reports
`full_trust_approval_required`, update WidgetRail to a build with this review step.

## Catalogue asks me to verify a publisher key

On the first installation of a signed community widget, compare the full
SHA-256 fingerprint in **Review installation** with the publisher’s independently
published key fingerprint. Ignore the spaces and line break in the display.
If you cannot verify it, choose **Cancel**. If it matches and you trust the
widget, choose **Trust key & install**. Check the Windows access warning
before approving a full-access widget.

Approval applies to this widget only. WidgetRail remembers the publisher
across updates and reinstalls. If the publisher changes unexpectedly,
WidgetRail blocks the replacement. Keep your current installation and
contact the original publisher.

## No artwork, media or window preview

Network artwork can be unavailable while offline or while a service is
unreachable. A protected, elevated or minimized window may not provide a
current preview. Web media may require the WebView2 runtime and provider setup.

## A website field or control is difficult to select

Use the left stick to point directly and A to click. D-pad navigation depends on
the page exposing usable controls; canvas/custom widgets may need free pointing.
For an editable field, A opens the keyboard even if the field was already focused.
LS opens website controls or Browser's toolbar. Use Open externally for a native
dialog or authentication flow that does not work inside WidgetRail.
See [browsing](browsing.md); avoid resetting all website data just to retry a click.

## I did not get a notification

Check the source widget's **Notification preferences**, including its master and
category choices. Website notifications also need website permission and a running
page session. List only intentionally hides banners; banner-only song changes
never appear in the bell. Quiet periods, visibility rules or occupied screen
space can suppress a banner even when delivery is otherwise enabled.
See [Notifications](notifications.md). A stopped widget cannot publish new events.

## An installed integration rejects its token or has no data

Successful installation only verifies/adopts the package. Use the widget's setup
or connection page to verify its service. For Playnite, check the detected data
profile and **Advanced → Test connection**; a working game list does not prove
optional achievements are installed or synced. For Spotify/YouTube/Game Help,
check the account, API restrictions and quota before reconnecting.

Follow the [integration's recovery instructions](integrations.md), preserving
existing settings rather than clearing everything. Never include tokens or keys
in a support report or screenshot.

## An app update was interrupted

Reopen the installed WidgetRail from Start and check **Settings → About &
troubleshooting → App updates** for the recorded result. Failed/cancelled setup
tries to reopen a verified usable installation; if none can be verified, use the
official installer manually. Follow a restart-required message before retrying.
There is no app-profile rollback UI. Do not confuse a widget's **Revert to previous
version** with app recovery. See [App updates](../reference/app-updates.md).

## Report a reproducible problem

Open **Settings → About & troubleshooting → Diagnostics**. The summary separates
current problems from recovered widget failures. Expand **Show service details**
for service status and technical codes. Missing overlay/Guide telemetry is not
itself evidence of an input failure. Failure times describe the latest recorded
failure for each widget in the running session; they are not a permanent history.

Select **Export support report** to save a ZIP under **Documents → WidgetRail →
Support**. Its filename remains visible on the diagnostics page. The report
contains app/Windows versions, service states, widget identifiers, controller
readiness, and failure categories/timestamps. It excludes raw logs, paths,
credentials, chat, captures, browsing history, and recovery tokens. Nothing is
uploaded by WidgetRail. Review the ZIP before sharing it.

Include the exact build or commit, Windows version, controller/device and
connection type, relevant settings, and the shortest reproduction sequence.
Say whether restarting the widget or overlay changes the behavior.

Runtime diagnostics are under `%LOCALAPPDATA%\WidgetRail`. Do not upload the
entire directory: it contains settings, private state and service data.
Review individual logs before sharing them. For deeper diagnosis, see
[Diagnostics and recovery](../maintainers/diagnostics-and-recovery.md).

## GameInput setup does not finish

Setup checks for a compatible runtime before offering installation. If Microsoft's
update becomes stuck, save your work and restart Windows normally, then run setup
again. If Windows blocks the restart, keep the error message for diagnosis.

WidgetRail records the vendor exit code in the setup log. When logging can be
prepared, the MSI log is `%LOCALAPPDATA%\WidgetRail\logs\GameInput-setup.log`.
It is replaced on the next attempt. Do not run another MSI over an active update.

## WidgetRail no longer starts when I sign in

Check **Start WidgetRail when I sign in** under **Settings → General → Startup** in the installed copy. Choose
**Standard** to start with Windows startup apps or **Early** to request a
start at sign-in. With **Off**, open WidgetRail manually.

If the status says **Disabled in Windows**, enable the Standard entry in
**Windows Settings → Apps → Startup** or the Early task in **Task Scheduler
Library**. The Early task name starts with **WidgetRail Startup**. Check the
action points to your installed copy before enabling it. If the control is
unavailable, check for a conflicting registration or an uninstalled copy.

Both modes start quietly. If the icon appears but Guide is still unavailable,
try the keyboard shortcut. The process can start before input is ready.
