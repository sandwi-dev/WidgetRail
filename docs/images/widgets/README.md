# Screenshot context and credits

[View the gallery](../../users/widget-gallery.md).

## WidgetRail in use

The **20 December 2026** [desktop dock](../desktop-dock.png) and
[Playnite Home](../playnite-library-home.png) screenshots are original PNGs
supplied for the project README. The dock shows the Mixer levels flyout and
YouTube Music. Playnite Home shows *Warhammer 40,000: Space Marine 2*, its
playtime and the game carousel. The visible covers, music and artwork belong
to their respective owners. The build and display scale are unconfirmed.
The [manifest](capture-manifest.json) lists both paths relative to its folder.

The three [project README](../../../README.md) screenshots from **17 December 2026**
show [Capture Library](capture-library-replay.png), [Spotify’s queue](spotify-queue.png)
and [Playnite’s current game](playnite-playing-now.png) over Team Cherry’s
*Hollow Knight: Silksong*. They illustrate one user’s rail, music, gameplay
captures, playtime and achievements. We kept the original PNGs. The exact
build and widget versions are unverified. Image dimensions and hashes are in
the December 17 session in [capture-manifest.json](capture-manifest.json).

## Preview.51 development views

The **21 December 2026** images in [preview-51](preview-51) show actual WinUI
presenters in isolated validation profiles. The host captured most views
after scripted navigation with a solid theme surface behind the widget.
For Browser, MapGenie, Twitch and YouTube playback, WinApp CLI captured
the individual widget or pin, including the live WebView2 page. The [manifest](capture-manifest.json)
identifies each widget version and the working tree used for these images.
Task Switcher is the host’s window list with three example entries. It uses
sample window titles and has no connection to the user’s running programs.

Music Library plays a sample WAV file from an isolated twelve-song queue.
The track names, album, artist and lyric files are test data. The player and
waveform come from the widget running against that local audio. Media Player
shows its bundled *Morning light* sample playing with the sound muted.

The Browser examples show [Team Cherry’s official Hollow Knight: Silksong site](https://hollowknightsilksong.com/).
The game artwork, logo and website belong to Team Cherry. The test opened
the public site in Browser, pinned the full widget and resized the same
live page in Adjust pin. WinApp CLI captured the widget and its smaller
pin directly, with no image editing or signed-in browser profile.

The [MapGenie screenshots](../../users/widget-gallery.md#mapgenie) show
[MapGenie’s public Pharloom map](https://mapgenie.io/hollow-knight-silksong/maps/pharloom)
with the Bench filter selected. The map belongs to MapGenie and the game
artwork to Team Cherry. The [Twitch screenshot](../../users/widget-gallery.md#twitch)
shows [public live channels](https://www.twitch.tv/directory/category/hollow-knight-silksong)
while signed out. Channel names and thumbnails belong to the creators.
Neither example uses a personal account.

The YouTube Video search shows Discover in version 0.3.53. The isolated
test service supplied six fictional tutorials from a sample channel called
WidgetRail Guides. Their thumbnails are local screenshots from this gallery.
That search used no Google API key or YouTube connection.

The separate [player and pin](../../users/widget-gallery.md#youtube-video)
show Team Cherry’s [Silksong release trailer](https://www.youtube.com/watch?v=6XGeJwsUP9c)
playing from a public link through the embedded YouTube player. This test
used YouTube Video 0.3.53 with its no-key constructor and no saved volume
file. The widget was muted before playback. The two frames come from the
same playback session. The game footage belongs to Team Cherry.

The YouTube Music search example shows the real widget with a synthetic
album and a muted ten-second test clip. The test worker supplied the
results. The cover comes from the local sample FLAC. This shows the
playback-only waveform, which moves even without signal analysis.

The Spotify pins and YouTube Music flyout and pin show the development
widgets in Mono Ink. The WinUI renderer used snapshots from the widgets
with simulated queues and playback. The local sample cover replaced the
test artwork URL. These views show the contents of each panel without the
surrounding desktop or game. No streaming account was used.

Now Playing uses the signed preview.50 widget and a local sample in Google
Chrome. Windows supplied the track details and controls. The artist and
title are fictional, and the artwork comes from the sample FLAC file.

Game Help shows the empty conversation and starter topics. The test setup
reported a configured provider without using a real API key. No question or
game context was submitted.

Display Controls shows three connected monitors. The test saved the current
arrangement as *Desk and TV* in an isolated profile. The widget had read
access only. Windows display settings were unchanged.

Playnite Library uses the production widget and a test connection with a
13-game library. The titles, covers and background come from Steam. The
sessions, completion status and nine unlocks are examples. The achievement
names, icons and rarity figures come from [Steam’s public Hollow Knight
achievements](https://steamcommunity.com/stats/367520/achievements?l=english).
The descriptions are paraphrased. The fixture represents the remaining
achievements as locked placeholders. No personal activity was imported.

Games & Apps uses the signed preview.50 widget with 21 example games and
icons decoded by WidgetRail’s Steam artwork provider. These examples do
not represent the software installed on a particular computer. The games
and their artwork belong to their respective creators and publishers.

Audio Mixer runs the signed preview.50 widget in a new Bare test profile.
The game, music, headphones and microphone are examples supplied by the
test audio service. No device names or audio levels came from the desktop.

Network Controls shows a wired connection before a scan. The capture did
not open connection details or saved networks, request a scan, discover
Bluetooth devices or change radio settings.

Controller Mapper shows the editor without an active virtual controller.
Performance Monitor shows setup before Windows frame rate collection starts.
No power action was taken. The Catalogue was checking availability during
capture. Appearance shows the per-display layout controls.

The PoE1 examples use the published **0.1.8** beta widget with a copy of
the [public level 85 Chieftain build](https://pobb.in/XEMATku40137) for
game version 3.26. The build notes link to [Pohx’s Righteous Fire guide](https://www.pohx.net/).
The passive tree image is a direct WebView2 capture of the packaged map
viewport. Path of Exile artwork belongs to Grinding Gear Games. The planning
widgets use Path of Building Community’s calculation engines.

The PoE2 examples use the published **0.1.8** beta widget on the development
host. It opened a copy of [Ghost Activity’s Martial Artist build](https://pobb.in/ttCJAV3WX9bn)
in a separate planning library. The public share opened on **Starting Maps**
at level 62. The screenshots show the calculations from the bundled engine,
which can differ from the web preview.

## Earlier Controller Mapper examples

The two Controller Mapper images were captured on **16 December 2026** with the WinUI validation host in an isolated profile. The Desktop layout uses simulated controller status and a sample Browser target. The presenter uses the theme’s solid background for the capture. The images show the native widget alone. See the separate session in [capture-manifest.json](capture-manifest.json).

## Original gallery

The original Windows screenshots were captured on **21 October 2026**. Session captures are 3840 × 2160 (16:9). The pinned Browser and Spotify images are user-supplied replacements at 3838 × 2157, used as provided. The Browser replacement was used without additional visual inspection as requested. Original PNG files are retained without image editing; per-image dimensions and provenance are recorded in the manifest.

The configuration below describes the agent capture session; it is not independently verified for the user-supplied replacements.

## October capture configuration

- Local development candidate, with independently updated widget packages. These images do not establish release acceptance or claim that every downloaded bundle has identical controls.
- Host and bridge report `0.1.0-preview.37+8130f8cc2d73a49c523b329b32282bc71544148c`. Their exact hashes and each image hash are recorded in [capture-manifest.json](capture-manifest.json). The older packaging receipt has a different source revision, so it is not used to identify the running binaries.
- Windows build 26200; WebView2 155.0.4283.62; 225% Windows display scaling; 100% WidgetRail interface size.
- Mono Ink theme, bold text enabled, 80% backdrop darkness. Pins retain their configured size and opacity.
- Mouse and keyboard were used to stage the screens. Visible controller hints are provided by the application; these still images are not evidence of a recorded controller workflow.
- Hollow Knight: Silksong provides the backdrop. Music and video were paused after preparing their captures. Performance Monitor shows actual readings during this session, not benchmark results.

## October widget versions

| Widget | Captured version |
| --- | --- |
| Audio Mixer | 0.1.5 |
| Browser | 0.1.6 |
| Capture Library | 0.1.0 |
| Display Controls | 0.1.1.1 |
| Game Help | 0.1.4 |
| Games & Apps | 0.1.3 |
| MapGenie | 0.1.0 |
| Network Controls | 0.1.7 |
| Now Playing | 0.1.2 |
| Performance Monitor | 0.1.2 |
| Playnite Library | 0.2.144 |
| PoE1 Path of Building | 0.1.4.37 |
| PoE2 Path of Building | 0.1.4.37 |
| Power | 0.1.0 |
| Spotify | 0.3.92 |
| Task Switcher | 0.2.2 |
| Twitch | 0.1.1 |
| YouTube Music | 0.3.45 |
| YouTube Video | 0.3.44 |
| Settings | 0.1.10 |
| WidgetRail Catalogue | 0.1.0 |

Performance Monitor 0.1.2 includes the target-selection correction at source commit `6826b283`. Other package versions are the installed versions, which can differ from the current source manifests.

## Content and attribution

- **Hollow Knight and Hollow Knight: Silksong**, game scenes, artwork and the release trailer: Team Cherry. [Trailer source](https://www.youtube.com/watch?v=6XGeJwsUP9c).
- **Greenpath** soundtrack: Christopher Larkin; the YouTube Music example is the piano-collections recording credited in the player to Christopher Larkin, David Peacock and Augustine Mayuga Gonzales. Music and album artwork remain the property of their respective owners.
- Pinned Browser guide: user-provided game-guide capture; guide content belongs to its respective authors and publisher.
- Browser article: [Wikipedia contributors, Hollow Knight: Silksong](https://en.wikipedia.org/wiki/Hollow_Knight:_Silksong), available under the article’s stated licenses, including CC BY-SA for text.
- Interactive map: [MapGenie’s Silksong map](https://mapgenie.io/hollow-knight-silksong/maps/pharloom). Map and game artwork belong to their respective owners.
- Twitch capture shows the public, logged-out Silksong category. Channel names and thumbnails are public website content, not the user’s account or private messages.
- PoE1 and PoE2 use separate example builds loaded for these captures. Their values are not build advice or a current-league recommendation. Path of Exile content belongs to Grinding Gear Games; calculation/editing functionality comes from Path of Building Community. The [earlier walkthrough’s attribution](../../../samples/PobCompanion/screenshots/README.md) applies to those earlier images, not these separate captures.
- Service logos, game covers and other third-party content remain the property of their respective owners. Their appearance does not imply endorsement or affiliation.

## Review boundaries

Reviewed images exclude account names, credentials, personal messages, network identities, local paths and unrelated window contents. Network Controls is shown before scanning. Game Help shows its starting screen without sending a question or game context to a provider. The October Now Playing image shows the generic metadata supplied by its WebView source.

Playnite game titles, playtime, last-played dates and achievement progress are included with approval. The archived Task Switcher widget screenshot shows minimized applications without their contents. The gallery no longer presents it as the host utility. Discord and Recent Apps were intentionally skipped. Additional images require the same privacy review. Do not substitute fabricated data or paint over UI to make a capture appear complete.
