# Current platform status

The source tree targets WidgetRail `0.1.0-preview.51`, SDK and CLI `0.5.1-dev`
and presentation protocol 165. Check [versioning](versioning.md) for the
authoritative files and [GitHub releases](https://github.com/sandwi-dev/WidgetRail/releases)
for available downloads. Widget packages version independently.
These guides describe the checkout, including changes since the release.
An installed build with the same preview label can have different behavior.

## Frontend and distribution

`OverlayFrontend.WinUI` is the production frontend. XAML owns ordinary controls,
layout, virtualization, focus and accessibility; Microsoft.UI.Composition owns
presentation motion. Native Windows, controller and GPU capture work remains in
`OverlayPlatformInterop` and `WinUiWindowPreviewNative`. The original renderer and
Rust/Taffy build graph are retired. Hosted browsers and embedded web players use
WebView2. [Native media](../reference/widget-media-player.md) uses Windows playback
and can keep a single player alive across the overlay, a pin and the dock.

Distribution uses unsigned, per-user Inno installers with an unpackaged,
self-contained WinUI frontend and private service runtimes. No application MSIX,
identity-package registration or certificate trust is required. See the
[installer contract](../../eng/installer/README.md).

Bare contains Settings and WidgetRail Catalogue. Task Switcher and Notifications
are host utilities available in both bundles. Production adds the initial
optional-widget selection in `eng/release-content.json`: Capture Library,
Performance Monitor, Now Playing, Games & Apps, Audio Mixer,
Network Controls, Controller Mapper, Power and Browser. Both bundles have the same host capabilities,
runtimes and CLI. Developer edition is retired. SDK Gallery, Clock, Embedded Media
Sample and Full Application Reference remain buildable source examples; they are
not Catalogue listings or required release downloads. Other optional widgets are
distributed through Catalogue. A listing requires a published package to be
downloadable.

The release build selects [sandboxed native workers](../../eng/native-workers.json)
while keeping managed worker support for development and other packages.
[Worker performance](widget-worker-performance-plan.md) records the migration
inventory, test method and remaining managed integrations.

Production's initial packages are enabled once through ordinary sandbox package
admission, without granting capabilities. Existing selections and later removal
are preserved. Only Settings and Catalogue remain sealed built-in widgets; their
host-managed permission defaults preserve explicit user denials. Other packages
use the same review, consent, update and uninstall flow regardless of publisher.

Official builds since preview.50 embed a publisher root fingerprint through
`WidgetRailReleaseKey` and require signed packages in `signed-widgets`.
Development builds without that key default to `widgets`. The host starts
a separate catalogue without importing unsigned grants. Full-access applications
may retain their own account sessions. See [Security and trust](security-and-trust.md)
and [author commands](../developers/widget-signing.md).

## Implemented behavior and contracts

- Controller opening supports View + Menu or Guide/PS. The optional configurable
  keyboard shortcut is controlled from Settings → Controllers.
- Startup at sign-in is available in the installer and Settings → General. The
  WinUI host advertises the startup backend, which targets its executable with
  `--hidden`. Windows Startup Apps can override an existing entry.
- App updates use explicit download and install actions. Supporting installers
  use unattended routine installation after preflight, with a separately confirmed
  interactive fallback. See [App updates](../reference/app-updates.md).
- Placement survives restart. Most pins close on exit. Opted-in layouts can
  reopen when the same installed widget reports them available again. See [Pinning](../users/pinning.md) for input and lifecycle behavior.
- Shared authoring includes responsive layouts, indexed collections, rich text,
  keyboard suggestions, rich previews, anchored inspection, scroll reveal, native
  media, hosted browsers and provider documents. Use the
  [WinUI authoring contract](../reference/winui-authoring.md) and
  [reference index](../reference/README.md) for exact supported declarations.
- [Intents](../reference/widget-intents.md) support handler availability, delivery
  feedback, Windows routing and passive pinned destinations. B follows ordinary
  widget/tray navigation; there is no return-to-sender stack.
- [Capture and Game Help](../reference/widget-capture-and-game-help.md) keep capture
  host-owned. Game Help owns its provider client, credentials and response handling.
- The old held-D-pad preference is not consumed by WinUI; ordinary directional
  navigation can scroll when the last focusable control has been reached.

## Integration boundaries

- [Playnite Library](../reference/playnite-library.md) uses WidgetRail for
  Playnite. A launch request, a running game and an identified window are
  separate states. Achievements, session history and capture linking each
  have their own requirements.
- [Discord Controls](../users/discord.md) is a full-access Catalogue package.
  It uses the Discord web client. Review account risks before connecting.
- [YouTube Music](../../samples/YtMusicWidget/README.md) and
  [Spotify](../reference/spotify-integration.md) own their playback queues and
  service access. The host routes [tray shortcuts](../developers/tray-quick-actions.md).
- [Capture Library](../reference/capture-library.md) stores screenshots, clips
  and saved replays. The host owns the active replay buffer and recording
  permissions even when the widget is unloaded.

## Changes in preview.50

- [Signed widget distribution](security-and-trust.md) covers both editions.
  [Release notes](../releases/0.1.0-preview.51.md) explain the separate
  catalogue and optional cleanup.
- The [desktop dock](../users/customization.md) exposes controls while the
  overlay is closed. The overlay rail supports top and bottom placement.
- [Media Player](../../samples/MediaPlayerWidget/README.md) and
  [Music Library](../../samples/MusicLibraryWidget/README.md) are installable
  full-access widgets. Both use native playback.
- The SDK supports [native workers](../reference/widget-packaging.md#worker-runtimes)
  and host-rendered drawing data. See the [reference index](../reference/README.md).

## Changes in preview.48

| Area | Behavior in preview.48 |
| --- | --- |
| Navigation | [Free wheel scrolling](../developers/indexed-collections.md) within collections and section handoff at a boundary. The frontend uses Windows App SDK 2.7.2. |
| Input | [Pins](../users/pinning.md) support opt-in mouse interaction with the overlay closed. Text entry adapts to mouse, keyboard and controller input. |
| Tray | [Tracked completion](winui-tray-commands.md) lets eligible resident commands finish asynchronously. The worker must still acknowledge input promptly. |
| Playback | [YouTube Music](../../samples/YtMusicWidget/DEVELOPMENT.md) prepares the new next song after removal. [Spotify](../reference/spotify-integration.md) supports device volume and rechecks the current playback state for tray toggles. |
| Playnite | [Game Details](../reference/playnite-library.md#game-details) keeps captures inside one dialog and offers independent trailer visibility and autoplay preferences. The state reader accepts older trailer preferences. |
| Capture Library | [Replay diagnostics](../reference/capture-library.md#diagnose-a-stopped-recording) show the last retained interruption. |
| Audio Mixer | [Mute feedback](../users/controls.md#audio-mixer) keeps the session row stable. |
| Diagnostics | [Worker diagnostics](diagnostics-and-recovery.md#distinguish-a-worker-exit-from-a-playback-failure) distinguish host termination from application-reported failure categories. |

## Verification

Use the [release checklist](release-checklist.md) to distinguish automated
coverage, native checks and acceptance on hardware. Run the
[documentation check](documentation.md#run-the-check) after updating labels,
protocol requirements or author workflows.
