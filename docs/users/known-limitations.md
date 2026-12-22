# Compatibility and limitations

WidgetRail is preview software. These notes help you choose settings and understand
cases where Windows, a game, or a service can limit a feature.

## Games and controller input

Some games can keep foreground focus when the overlay first opens, allowing
input to reach the game too. Windows foreground restrictions and application
privileges can affect this. Compatibility with every game is not established.

Optional **Exclusive control** is off by default. Release builds require
HidHide and ViGEmBus. A running game may need a restart to pick up the virtual
controller. If a single press moves twice, turn Exclusive control off.

With the overlay open, Xbox 360 output can follow Windows to another input
desktop, including a secure UAC prompt. This also applies to a physical
DualSense using Xbox output. A prompt on the same desktop may still require
the keyboard or mouse. Other apps that read background controller input may
see those buttons too. Controller navigation on the lock screen is not
guaranteed. Experimental DualSense output does not use this handoff.

If your controller disconnects, WidgetRail keeps its virtual controller neutral.
Reconnect the same controller to resume, or use the overlay shortcut on a
replacement and confirm **Switch controller**. This switches the current
session only. If no prompt appears, use your keyboard shortcut to open
Settings, turn Exclusive control off, connect the desired controller and
turn Exclusive control back on.
To keep the same device across restarts, enable **Preferred controller at startup**
while it is active. WidgetRail remembers the Windows device path as a digest.
A different USB port or switching to Bluetooth can create a different Windows
device. Clear the preference and turn Exclusive control off and back on to
choose again. A game opened before isolation started may still have direct
controller access.
If a press registers twice, reconnect your controller or restart the game.

In preview.51, if input pauses briefly during a display change, release the
buttons, triggers and sticks, then try again. WidgetRail discards delayed
input when it can confirm the current controller state. You can keep the
overlay closed during recovery. Check **Settings → Controllers → Exclusive
control** if input stays unavailable.

Windows can assign a new gamepad interface when a controller reconnects. If
WidgetRail cannot verify that the same controller is still isolated, it pauses
Exclusive control. Retry from **Settings → Controllers → Exclusive control**.
If you see **Restore controller access**, use that action first.

Quitting WidgetRail normally restores the controller. Closing just the overlay
keeps Exclusive control running. If WidgetRail crashes, a separate recovery
helper tries to restore the controller immediately. If Windows also stops
the helper or recovery cannot finish, restart WidgetRail and use **Restore
controller access** if shown. To leave the physical controller visible,
turn off Exclusive control.

If controller behavior becomes confusing, turn Exclusive control off and reopen
the affected app. It is not required for ordinary WidgetRail navigation.

The Guide button can interact with Windows gaming features. View + Menu is the
default alternative. Windowed or borderless games are a better starting point
for desktop overlays than exclusive fullscreen.

## Xbox mode

WidgetRail uses [Windows Xbox mode notifications](https://learn.microsoft.com/en-us/windows/win32/api/gamingexperience/)
to pause Exclusive control when you enter Xbox mode, including when WidgetRail
starts there. A fullscreen game on the regular desktop does not trigger this.
While paused, WidgetRail releases the physical controller, removes its virtual
controller and stops applying Controller Mapper layouts.

**Settings → Controllers → Exclusive control** shows **Paused in Xbox mode**.
Leave the switch on to resume on the desktop. Turn it off to stay off. If you
see a recovery warning, follow the instructions in Settings before trying again.

Controller shortcuts and Xbox app navigation can still depend on Windows.
If your controller supports onboard keyboard mappings, you can
[assign a button to the overlay keyboard shortcut](controls.md#open-the-overlay-in-xbox-mode)
even while Controller Mapper is paused. You can also use a keyboard
(**Shift + F1** by default) or the dock.

If your Windows build does not provide Xbox mode notifications, turn Exclusive
control off manually before entering Xbox mode.
Press **Win + F11** to return to the Windows desktop. You can also select
the desktop in Task View. See [Microsoft’s Xbox mode guide](https://support.microsoft.com/en-us/servicing/os/windows/docs/2025/10/windows-gaming-full-screen-experience).

## Media and Windows features

Protected or elevated windows may not be available for switching or preview.
Minimized windows can have stale or unavailable previews. A preview remains
view-only; its surrounding widget handles actions.

Spatial sound choices depend on the output device and installed providers.
Windows can reject an option that needs a license. Provider-specific errors
should leave the widget usable.

Spotify, YouTube, and other services have their own account requirements, quotas,
and playback policies. Pinning a view does not bypass them.

Discord uses an unofficial modification of its hosted web client and private
provider APIs. It may violate Discord's Terms of Service and put the account at
risk. Provider changes can break controls or sharing. Selected resolution/FPS is
a ceiling, not guaranteed delivery; moving content can show noise or frame drops.
Read the [Discord guide](discord.md) before installing the full-access package.

## Distribution and trust

App update checks can be automatic; download and installation are explicit.
Catalogue provides widget discovery and explicit updates. Signing-capable
builds check the widget key against the accepted publisher key. Compare
a new community key with an independent source before approving it. There is
no online key recovery or revocation service.
Treat full-access widgets as you would any other Windows application.

The project has locally tested installers. That does not imply certification on
every Windows configuration. See the [release page](https://github.com/sandwi-dev/WidgetRail/releases)
for the status and limits of a particular published build.
