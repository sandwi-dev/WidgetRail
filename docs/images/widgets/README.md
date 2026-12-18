# Screenshot context and credits

[View the gallery](../../users/widget-gallery.md).

## WidgetRail in use

The three [project README](../../../README.md) screenshots from **17 December 2026**
show [Capture Library](capture-library-replay.png), [Spotify’s queue](spotify-queue.png)
and [Playnite’s current game](playnite-playing-now.png) over Team Cherry’s
*Hollow Knight: Silksong*. They illustrate one user’s dock, music, gameplay
captures, playtime and achievements. We kept the original PNGs. The exact
build and widget versions are unverified. Image dimensions and hashes are in
the December 17 session in [capture-manifest.json](capture-manifest.json).

## Controller Mapper

The two Controller Mapper images were captured on **16 December 2026** with the WinUI validation host in an isolated profile. The Desktop layout uses simulated controller status and a sample Browser target. The presenter uses the theme’s solid background for the capture. The images show the native widget alone. See the separate session in [capture-manifest.json](capture-manifest.json).

## Original gallery

The original Windows screenshots were captured on **21 October 2026**. Session captures are 3840 × 2160 (16:9). The pinned Browser and Spotify images are user-supplied replacements at 3838 × 2157, used as provided. The Browser replacement was used without additional visual inspection as requested. Original PNG files are retained without image editing; per-image dimensions and provenance are recorded in the manifest.

The configuration below describes the agent capture session; it is not independently verified for the user-supplied replacements.

## Captured configuration

- Local development candidate, with independently updated widget packages. These images do not establish release acceptance or claim that every downloaded bundle has identical controls.
- Host and bridge report `0.1.0-preview.37+8130f8cc2d73a49c523b329b32282bc71544148c`. Their exact hashes and each image hash are recorded in [capture-manifest.json](capture-manifest.json). The older packaging receipt has a different source revision, so it is not used to identify the running binaries.
- Windows build 26200; WebView2 155.0.4283.62; 225% Windows display scaling; 100% WidgetRail interface size.
- Mono Ink theme, bold text enabled, 80% backdrop darkness. Pins retain their configured size and opacity.
- Mouse and keyboard were used to stage the screens. Visible controller hints are provided by the application; these still images are not evidence of a recorded controller workflow.
- Hollow Knight: Silksong provides the backdrop. Music and video were paused after preparing their captures. Performance Monitor shows actual readings during this session, not benchmark results.

## Widget versions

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

Reviewed images exclude account names, credentials, personal messages, network identities, local paths and unrelated window contents. Network Controls is shown before scanning. Game Help shows its starting screen without sending a question or game context to a provider. Now Playing honestly shows the generic metadata supplied by its WebView source.

Playnite game titles, playtime, last-played dates and achievement progress are included with approval. Task Switcher shows minimized applications without their contents. Discord and Recent Apps were intentionally skipped. Additional images require the same privacy review. Do not substitute fabricated data or paint over UI to make a capture appear complete.
