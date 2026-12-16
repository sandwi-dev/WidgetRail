# Compatibility and limitations

WidgetRail is preview software. These notes help you choose settings and understand
cases where Windows, a game, or a service can limit a feature.

## Games and controller input

Some games can keep foreground focus when the overlay first opens, allowing
input to reach the game too. Windows foreground restrictions and application
privileges can affect this. Compatibility with every game is not established.

Optional **Exclusive control** is off by default. It needs separate HidHide and
ViGEmBus components and can cause duplicate input in Windows Settings or the
Windows app switcher. Changes may only affect another application after you
close and reopen that application.

While Exclusive control is on, reconnect the same controller using the same
connection. WidgetRail keeps its virtual controller neutral and waits for the
original device. To change controllers or switch from Bluetooth to USB, turn
Exclusive control off, connect the desired controller and turn it back on.
To keep the same device across restarts, enable **Use only this controller**
while it is active. WidgetRail remembers the Windows device path as a digest.
A different USB port or switching to Bluetooth can create a different Windows
device. Clear the preference and turn Exclusive control off and back on to
choose again. A game opened before isolation started may still have direct
controller access.
If a press registers twice, reconnect your controller or restart the game.

Windows can assign a new gamepad interface when a controller reconnects. If
WidgetRail cannot verify that the same controller is still isolated, it pauses
Exclusive control. Retry from **Settings → Controllers → Exclusive control**.
If you see **Restore controller access**, use that action first.

If controller behavior becomes confusing, turn Exclusive control off and reopen
the affected app. It is not required for ordinary WidgetRail navigation.

The Guide button can interact with Windows gaming features. View + Menu is the
default alternative. Windowed or borderless games are a better starting point
for desktop overlays than exclusive fullscreen.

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
Catalogue provides widget discovery and explicit installation/updates. There is
no publisher-signing service. A package checksum verifies bytes, not the publisher's identity.
Treat full-access widgets as you would any other Windows application.

The project has locally tested installers. That does not imply certification on
every Windows configuration. See the [release page](https://github.com/sandwi-dev/WidgetRail/releases)
for the status and limits of a particular published build.
