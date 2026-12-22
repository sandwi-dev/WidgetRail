# Product demonstrations and screenshots

The [widget gallery](../users/widget-gallery.md) opens with the desktop dock,
Capture Library, Playnite and both native media widgets. The [capture notes](../images/widgets/README.md)
record the origin and limits of each set. Select older examples individually to
avoid loading dozens of full-resolution game captures on mobile.

## Capture coverage

The README and gallery share five approved December screenshots. The Catalogue
uses copies at the same immutable revision for Audio Mixer, Capture Library,
Playnite and Spotify. When changing a listing, check that its public PNG is
available and byte-identical to the reviewed file. A local change to the
embedded Catalogue takes effect when a build containing that change ships.

The development gallery includes the Game Help starter topics, a saved
three-display setup, Network Controls before a scan and both Path of Building
widgets using public example builds. The [Audio Mixer view](../users/widget-gallery.md#audio-mixer)
uses the signed preview.50 widget installed through Catalogue on an isolated
Bare profile with simulated apps and audio devices. The [Now Playing view](../users/widget-gallery.md#now-playing)
shows a local file playing in Chrome through Windows media controls.
The [Browser pair](../users/widget-gallery.md#browser) shows the same public site before and after
pinning and resizing. The [MapGenie pin](../users/widget-gallery.md#mapgenie)
keeps the selected bench markers at a closer zoom. [Twitch](../users/widget-gallery.md#twitch)
shows the public category without an account. The earlier user-supplied guide
remains in the October examples.
The [YouTube Video search](../users/widget-gallery.md#youtube-video) shows fictional
tutorials with local screenshots as thumbnails. Live search requires a Google API key.
The player and pin show the public Silksong trailer opened by link,
with the widget muted and its credential and volume stores unused.
The [Spotify pins](../users/widget-gallery.md#spotify) and [YouTube Music panels](../users/widget-gallery.md#youtube-music)
show simulated queues rendered by WinUI. The search example uses a
fictional album and muted local audio. Keep the test conditions
in the [capture notes](../images/widgets/README.md#preview51-development-views).
The new Playnite grid, game details and achievement list use an isolated
example library. Games & Apps shows a simulated catalogue. Keep the existing
public images for these widgets, Audio Mixer and Now Playing in Catalogue until the new
views have immutable public URLs.

The October set contains 32 screenshots across 19 widgets, Settings and
Catalogue. The original files remain alongside the manifest, including the
retired Task Switcher widget. Show only the current host utility in new
documentation. Discord and Recent Apps were intentionally skipped. Exclude
account details, private windows and notifications. Playnite titles, playtime
and achievements in the existing examples have approval.

## Screenshot inventory

| Images | Verification context |
| --- | --- |
| [Preview.51 views](../images/widgets/README.md#preview51-development-views) | 21 December 2026 isolated WinUI captures. Add their public URLs to the relevant Catalogue listings only once the images are committed and available at a stable revision. |
| [Desktop dock](../images/desktop-dock.png) and [Playnite Home](../images/playnite-library-home.png) | Original screenshots supplied on 20 December 2026. Build and display scaling are unconfirmed. |
| [Capture Library](../images/widgets/capture-library-replay.png), [Spotify queue](../images/widgets/spotify-queue.png) and [Playnite in game](../images/widgets/playnite-playing-now.png) | Original 17 December 2026 screenshots over *Hollow Knight: Silksong*. Build and widget versions are unconfirmed. |
| [Earlier Controller Mapper](../images/widgets/controller-mapper.png) and [stick settings](../images/widgets/controller-mapper-sticks.png) | 16 December 2026 WinUI fixture with simulated input. Profile controls have since changed. |
| [October gallery originals](../images/widgets/README.md#original-gallery) | Preview.37 development build, including two separately supplied pin images. The capture notes distinguish their provenance. |
| `docs/images/overview-rail.png`, `pinned-video.png`, `overview-games-apps-radial.png`, `themes.png`, `sdk-gallery.png` | Earlier illustrations. The exact builds were not recorded. |
| Package `screenshots/` folders | Check individual captions, including [Path of Building](../../samples/PobCompanion/screenshots/README.md). A file timestamp does not identify the build. |

The documentation check verifies local links, gallery image registration and
PNG dimensions, file sizes and hashes against the [manifest](../images/widgets/capture-manifest.json).
Review the actual pixels for legibility, privacy and current UI before reuse.

## Record the primary demonstration

Follow the [recording checklist and shot order](preview-51-plan.md#4-pre-release-demonstration).
The user will provide footage for the edit. The repository has no recording of
the complete game → WidgetRail → game workflow yet. SDK sample media and still
images cannot demonstrate that interaction.

Capture an uninterrupted gameplay master, then any pickups and a separate
desktop dock take. Show the actual configured overlay shortcut. Keep the opening
moment recognizable when saving and reviewing that replay in Capture Library.
Include app volume, music, Playnite achievements, controller mapping, managing
a pin, returning to gameplay and the desktop dock flyout.

During the Performance Monitor scene, keep the full widget readable for a
few seconds once the graphs fill. Hold again after saving the compact pin
and resuming the game. These two moments can also supply the remaining
gallery images. Keep any Windows approval prompts out of the recording.

For new captures, record the build and source revision, widget versions,
relevant Windows and WebView2 versions, display resolution and scale, theme,
input method and actual workflow. Label simulated input and sample content.
Use only approved media and keep personal data out of the frame.
