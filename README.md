<p align="center"><img src="assets/branding/widgetrail.svg" width="88" alt="WidgetRail icon"></p>

# WidgetRail

WidgetRail is a free, open-source **overlay framework for Windows**. Open it
over a game or desktop app to adjust audio, switch windows, control music or
save a replay with a mouse, keyboard or controller. The optional
[desktop dock](#desktop-dock) gives you quick controls while the overlay is closed.

WidgetRail includes a set of native widgets. Install more from the Catalogue
or [write a widget in C#](#build-a-widget).

**[Download WidgetRail for Windows x64](https://github.com/sandwi-dev/WidgetRail/releases/download/v0.1.0-preview.51/WidgetRail-0.1.0-preview.51-win-x64-setup.exe)** · [All releases](https://github.com/sandwi-dev/WidgetRail/releases) · [Quick start](#quick-start) · [Widget gallery](docs/users/widget-gallery.md) · [Documentation](docs/README.md)

The standard download includes nine starter widgets. The Windows installer is
unsigned, so SmartScreen may display a warning. [Verify the download](docs/users/getting-started.md#verify-your-download) before running setup.
WidgetRail checks [widget signatures and permissions](docs/maintainers/security-and-trust.md) separately.

![Capture Library previews a screenshot while recording Hollow Knight: Silksong. The overlay rail shows the running game, replay buffer and Spotify track.](docs/images/widgets/capture-library-replay.png)

*While you browse screenshots, Capture Library keeps recording. Here, the last 30 seconds of Silksong are ready to save.*

## WidgetRail and Xbox Game Bar

Both let you adjust sound and capture gameplay. Try WidgetRail if you want to
navigate with a controller, check achievements with the optional Playnite Library
add-on, pin a performance monitor over your game or control music from the desktop
dock. You can keep [Xbox Game Bar](https://support.microsoft.com/en-us/accessibility/windows/use-a-screen-reader-to-record-your-screen-with-xbox-game-bar)
on **Win + G** and open WidgetRail with **Shift + F1**. If both respond to Guide,
[choose separate controller shortcuts](docs/users/getting-started.md#recommended-windows-settings).

## Quick start

WidgetRail is in preview for **Windows 10 (build 19041 or later) and Windows 11, x64**.

Choose the [standard installer](https://github.com/sandwi-dev/WidgetRail/releases/download/v0.1.0-preview.51/WidgetRail-0.1.0-preview.51-win-x64-setup.exe) for everyday use
or [Bare](https://github.com/sandwi-dev/WidgetRail/releases/download/v0.1.0-preview.51/WidgetRail-Bare-0.1.0-preview.51-win-x64-setup.exe) to start with just Settings and Catalogue.
Run setup and open **WidgetRail** from Start. Add optional widgets in **Catalogue**.

| Input | Open the overlay | Navigate |
| --- | --- | --- |
| Mouse | Click the WidgetRail icon in the Windows notification area. | Click an icon on the rail to open a widget. Scroll lists and poster shelves with the wheel. |
| Keyboard | Press **Shift + F1** on a new profile. Change or disable it in **Settings → Controllers → Overlay keyboard shortcut**. | Use the arrow keys, **Enter** and **Esc**. Press your shortcut again to hide the overlay. |
| Controller | Press **View + Menu** together. Choose **Guide** in Settings to use Xbox Guide or PlayStation PS. | Navigate with the D-pad or left stick. Follow the button hints for the current selection. |

Use **Audio Mixer** to lower the game volume while keeping voice chat at
the same level. On Bare, install Audio Mixer from Catalogue first.

[Installation and startup](docs/users/getting-started.md) · [Controls and shortcuts](docs/users/controls.md) · [See Audio Mixer](docs/users/widget-gallery.md#audio-mixer)

## Desktop dock

Pause a song or change an app’s volume without opening the overlay.

1. Open **Settings → Appearance** and find **Rail and dock**.
2. Select **Configure…** next to **Desktop dock (preview)** and turn it on.
3. Close the overlay and pause the pointer at the bottom edge of the screen,
   or the top edge if you chose **Top** for that display. See [layout settings](docs/users/customization.md#arrange-your-tray).

![WidgetRail’s desktop dock with YouTube Music playback controls and the Mixer levels flyout open above Audio Mixer.](docs/images/desktop-dock.png)

*Select **Mixer levels** to adjust individual apps. Click the Audio Mixer icon to open the full widget.*

Right-click a widget for more actions. The dock shares the overlay rail’s
widget order and groups. Use **Widget appearance** in Desktop dock settings
to [customize cards and controls](docs/users/customization.md#arrange-your-tray)
without changing the rail.

## Live icons on the overlay rail

The rail can show the current track, the length of the replay buffer and the
active controller profile. Under **Commands → Rail and dock → Rail icon width**,
choose **Compact** for a square icon, **Wide** for live details when available,
or **Automatic** to expand the icon when there’s room.

![Spotify’s Queue tab over Silksong, with playback and volume controls beside the upcoming tracks and a live music tile on the rail.](docs/images/widgets/spotify-queue.png)

*Spotify’s rail icon shows the track and album art even when another widget is open.*

[Rail layout, groups and dividers](docs/users/customization.md#arrange-your-tray)

## Playnite Library

Browse installed games on **Home** in [Playnite Library](samples/PlayniteLibraryWidget/README.md).
Highlight a cover to see when you last played and how much time you’ve spent
in the game. Press **Y** on an Xbox controller to launch it.

![Playnite Library Home with Space Marine 2 selected in the carousel, its artwork in the background and 16 hours 56 minutes of playtime shown above the covers.](docs/images/playnite-library-home.png)

During a game, open the overlay to see your latest screenshot alongside
recent unlocks and upcoming achievements.

![Playnite Library over the Silksong title screen, showing the latest screenshot, a recent achievement and the next activity.](docs/images/widgets/playnite-playing-now.png)

[About the in-game screenshot](docs/images/widgets/README.md#widgetrail-in-use)

## Widgets and tools

| Task | Widget or tool |
| --- | --- |
| Save recent gameplay, trim a clip or take a screenshot | [Capture Library](docs/reference/capture-library.md) |
| Check frame rate and system usage | [Performance Monitor](docs/reference/performance-monitor.md) |
| Change audio devices or adjust volume per app | Audio Mixer |
| Launch an app or switch windows | Games & Apps or Task Switcher |
| Pause or skip playback in widgets and Windows apps | Now Playing |
| Browse a collection, build a queue and listen offline | [Music Library](samples/MusicLibraryWidget/README.md) from Catalogue |
| Play a file or direct media link and pin a mini player | [Media Player](samples/MediaPlayerWidget/README.md) from Catalogue |
| Change network connections or put the PC to sleep | Network Controls or Power |
| Map a stick to the mouse or assign a keyboard shortcut to a button | [Controller Mapper](docs/users/controls.md#remap-game-controls) |
| Browse a guide or add a site to the dock | [Browser](docs/users/browsing.md), [extensions](docs/users/extensions.md) and [personal webapps](docs/users/webapps.md) |

## Pins, shortcuts and notifications

- **Pins** keep a video, performance graph or compact player visible when
  you close the overlay. To use the pin directly with your mouse and keyboard, open **Adjust
  pin**, turn **Click-through** off and save. [Pinning guide](docs/users/pinning.md) · [See a pinned video](docs/users/widget-gallery.md#youtube-video)
- **Global shortcuts** can skip a track or save a replay while the overlay
  is closed. If an action needs permission or a choice, WidgetRail asks you
  to open the overlay. [Configure quick actions](docs/users/controls.md#run-a-quick-action-without-opening-the-overlay)
- **Notifications** can appear as banners, go directly to the notification
  list or stay silent. [Manage notifications](docs/users/notifications.md)

[Everyday workflows](docs/users/everyday-workflows.md) · [Connected widgets](docs/users/connected-widgets.md) · [What keeps running](docs/users/lifecycle.md)

## Add widgets

Open **WidgetRail Catalogue** to discover widgets, see their setup requirements,
and review an installation. It is also reachable from **Settings → Widgets**.
Service integrations may need a separate account, key or companion before use.

| Widget | Setup to know about |
| --- | --- |
| [PoE1 / PoE2 Path of Building](samples/PobCompanion/README.md) | Build planning works locally; trade features use sign-in on the official trade website. |
| [Playnite Library](samples/PlayniteLibraryWidget/README.md) | Playnite; guided setup installs/connects the separate Bridge integration and saves its token. Setup may restart Playnite. |
| [Spotify](samples/SpotifyWidget/README.md) | Your Spotify developer app; Premium for streaming and playback control. |
| [YouTube Video](samples/YouTubeWidget/README.md) | Google API key for search; public video links work without a search key. |
| [YouTube Music](samples/YtMusicWidget/README.md) | Chrome/Edge sign-in for your personal library; supported public search/playback can work without it. Unofficial integration. |
| [Game Help](samples/GameHelpWidget/README.md) | Your Gemini API key; provider quotas and charges apply. |
| [Discord](docs/users/discord.md) | Discord sign-in, full-access review, microphone/capture consent. Unofficial client modification; read the Terms of Service warning. |
| [Twitch](samples/TwitchWidget/README.md) | Website sign-in for account features; website compatibility varies. |
| [Display Controls](samples/DisplayProfilesWidget/README.md) | Supported display hardware and permission for display controls. |

Full-access packages require explicit approval because they run with your Windows
account's permissions. Read the widget's requirements before installing.
[Catalogue and installation guide](docs/reference/widget-marketplace.md).
See [integration setup and recovery](docs/users/integrations.md) for verification,
reconnection and credential cleanup.

WidgetRail can notify you when updates are available. You choose when to install
them. Open **Settings → About & troubleshooting → App updates** for the app or
**Catalogue → Updates** for widgets. See the
[app update guide](docs/reference/app-updates.md) for the current installer flow.

## Compatibility

- Xbox-compatible controllers and native DualSense over USB or Bluetooth are
  supported. On-screen hints follow the detected controller.
- Windowed and borderless games offer the most reliable overlay and pinning
  experience. Exclusive fullscreen can hide desktop overlays.
- Windows foreground restrictions and other controller shortcuts can interfere.
  WidgetRail does not automatically change Game Bar or Windows shortcut settings.
- Controller Mapper requires [Exclusive control](docs/users/known-limitations.md#games-and-controller-input).
  Release builds use HidHide and ViGEmBus. You can use the overlay without these drivers.

[Compatibility and limitations](docs/users/known-limitations.md) · [Recommended Windows settings](docs/users/getting-started.md#recommended-windows-settings) · [Troubleshooting](docs/users/troubleshooting.md)

### Does WidgetRail work in Windows 11 Xbox mode?

Yes. If your controller supports keyboard mappings in an onboard hardware
profile, [assign a button to the overlay keyboard shortcut](docs/users/controls.md#open-the-overlay-in-xbox-mode)
(**Shift + F1** by default). You can also use a keyboard or the desktop dock.

On supported Windows builds, WidgetRail pauses **Exclusive control** and
Controller Mapper layouts in Xbox mode. They resume on the desktop if you
leave Exclusive control enabled.
[See Xbox mode limitations and recovery steps](docs/users/known-limitations.md#xbox-mode).

## Build a widget

Use the **C# SDK** to describe your interface and actions. WidgetRail provides
native WinUI rendering, responsive layout, mouse and keyboard input, controller
navigation, text entry, themes and widget lifecycle support. A single widget
can provide a full view, a compact pin and a live dock icon. You can develop
and preview it without building the host.

The CLI includes templates, validation, previews and packaging. Explore
[SDK Gallery](samples/SdkGalleryWidget/README.md), a buildable source example, for
working controls and layouts.

[Your first widget](docs/developers/widget-quickstart.md) · [Authoring guide](docs/developers/widget-authoring-guide.md) · [CLI reference](docs/reference/cli-workflows.md) · [Build the app from source](docs/maintainers/building.md)

Connect widgets through [intents](docs/reference/widget-intents.md), or integrate
an external application through [local companion services](docs/reference/community-companion-services.md).

## Third-party content and integrations

WidgetRail is an independent project, not affiliated with, sponsored by, or
endorsed by the companies or projects whose products it integrates. Product
names and trademarks belong to their respective owners.

**Discord client-modification warning:** the Discord integration modifies the
hosted Discord web client and uses private APIs. This may violate
[Discord's Terms of Service](https://discord.com/terms) and could result in account
restrictions or termination. Use it at your own risk; WidgetRail makes no promise
that Discord will permit or continue supporting this integration. It is not
affiliated with or endorsed by Discord. This implementation does not patch your
installed Discord desktop app. See the [Discord guide](docs/users/discord.md).

Game artwork, screenshots, logos, music metadata and other third-party content
displayed by widgets or shown in this documentation remain subject to their
owners' rights, applicable licenses and service terms. WidgetRail's MIT license
does not grant permission to reuse that content or those trademarks.

For WidgetRail-specific integration problems, start with our
[issue tracker](https://github.com/sandwi-dev/WidgetRail/issues). If you are a
rights holder requesting a credit correction or removal, include the affected
file, page or widget and enough detail to identify the content.

## License and contributions

The platform, SDK, first-party widgets and templates are **MIT-licensed**.
Third-party dependencies retain their respective licenses.

[Contributing](CONTRIBUTING.md) · [Issue tracker](https://github.com/sandwi-dev/WidgetRail/issues) · [Licensing](LICENSING.md)
