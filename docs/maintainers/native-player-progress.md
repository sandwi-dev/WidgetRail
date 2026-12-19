# Native player implementation and verification

The [session owner](../../src/OverlayFrontend.WinUI/Media/NativePlaybackOwner.cs)
holds the player, source, checked public reader and cancellation lifetime.
[MediaPlayerView](../../src/OverlayFrontend.WinUI/Media/MediaPlayerView.Persistent.cs)
borrows the decoder for transport and moves its visual attachment on the
dispatcher. The overlay and pin share one slot. Stale callbacks cannot mount
a retired worker or another source. Widget activity owns no native object.

## Applicability

| Consumer | Decision |
| --- | --- |
| [Media Player](../../samples/MediaPlayerWidget/PlayerWidget.cs) | First persistent player. Exercises a main view, a compact pin and two packaged fixtures. |
| SDK Gallery, Capture Library, Game Help, Discord attachments, Marketplace and Playnite | Keep existing gallery, preview, capture and animation lifetimes. Continuing previews after dismissal would change behavior. |
| YouTube Video, Spotify and YouTube Music | Keep their existing provider and session contracts. Provider playback is independent of this sample. |
| Now Playing and Audio Mixer | Existing readers and widget player commands stay unchanged. The ordinary Windows reader can see opted-in native sessions. No second widget player is reported. |
| Other first-party widgets, samples and controller templates | No matching standalone player. Existing SDK calls remain opt-in. |

## Validation

Use the Debug validation host with `--shell-no-controller`,
`--validation-platform-activation` and an isolated `--shell-config` pointing
at a fresh test profile, complete installation with Settings, and a temporary
catalogue containing only the enabled reference sample. Supply
`--validate-native-player=<absolute-log-path>`. The test stops the fixture
widget at completion. Never point it at a personal profile. Add
`--native-player-soak` for sixteen video handoffs and two minutes of
background audio. `--native-player-evidence` pauses at capture markers.
`--native-player-crash-check` waits for the harness to close only the test
worker while its player is running without a viewport.

The [shell test](../../src/OverlayFrontend.WinUI/Validation/OverlayShellPage.NativePlayerValidation.cs)
uses real native windows, the worker and bridge. Inputs use the host's
normalized controller route. It checks an advancing playback clock while muted,
a paused position across reopen, widget switching, pin entry and return,
source changes, and decoder retirement. It does not measure acoustic dropouts.

## Results on 2026-12-18

- On Windows x64 the isolated WinUI Debug shell loaded the Native AOT sample.
  The second soak (`artifacts/native-player/shell6/long2.txt`) lasted 166 s.
  Controller X paused and resumed the original player inside both interactive
  pins. Seeking, paused reopen, switching to Settings and back, sixteen video
  pin round trips, audio handoff, two minutes of background audio, eight rapid
  source changes, Stop and worker retirement passed. The observed decoder
  count was one during handoffs and zero after Stop and retirement.
- In that run, 315 process samples during the steady background interval
  (50–155 seconds after the first sample) showed worker private memory
  between 15.3 and 15.5 MiB and frontend private memory between 200.3 and
  210.3 MiB. Across the whole run those figures peaked at 16.9 and 262.6 MiB.
  Frontend numbers include the entire shell. These short runs do not measure
  the incremental cost of one player or rule out long-term leaks.
- Earlier native evidence (`shell4/crash.txt`) reproduced an unexpected
  process exit by terminating only the fixture worker while the overlay
  was hidden. Decoder count returned to zero. A previous screenshot had
  shown that audio was playing with a blank transport until pointer entry.
  The host now explicitly exposes the toolbar when there is no video plane.
  Both native surfaces were verified again, including visual checks.
- 208 SDK tests, 17 SDK compatibility tests, 107 public transport tests,
  400 presentation session tests and the sample's offline checks passed.
  The initial bridge command lacked a staged installation and also hit a
  worker start failure. The complete installation harness passed 272/272.
  Generated protocol parity passed after regenerating the native header.
- Deferred verification includes prolonged playback, real network stalls,
  acoustic continuity, hardware input, GPU decode measurements and concurrent
  independent player widgets. Remote file and DASH selection were exercised
  in the sample tests. Real remote playback was not part of this soak.

## Provider follow-up

Keep account and library logic outside the player. A TorBox widget could bind
a selected account and file ID to an expiring source. Before integration it
needs a private source handoff, expiry and seek tests. Never put the TorBox
API key or a private media URL into a view, diagnostic or saved shortcut.
Treat embedded tags or verified catalogue matches as file metadata. A related
YouTube result would need separate attribution and must not silently designate
another recording. No account was connected.

## Protocol 158 controls and publication

[MediaPlayerElement](../../src/WidgetSdk/MediaPlayerElement.cs) authors the
session. The [presenter](../../src/OverlayFrontend.WinUI/Presentation/WidgetViewPresenter.NativeControls.cs)
binds ordinary button, slider and text elements to the local viewport. It
uses the player's existing refresh clock and checks current surface ownership
before dispatch. No worker timer or per-tick snapshot is necessary. The SDK
uses existing WidgetIcon fallbacks and package authority for both icon states.
WRSS uses the existing semantic part resolver for media-transport,
media-play-button and media-timeline. Each viewport owns its own styles.

The main widget uses a custom audio page and a video overlay. The same track
is presented in a compact pin. Metadata stays on the playback declaration.
The protocol and bridge validate pin equivalence, role, target, icon assets,
slider ranges, title length and protocol revision. The stock private player
still produces a protocol 157 snapshot. See the [system media report](preview-50-smtc-progress.md).

The isolated --native-player-system check uses a nonce on each test title
and calls Windows transport methods only on the matching app session. It
requires exactly one match on playback and in the pin, none before playback
or after retirement, and checks a nonzero timeline. No global media keys are
injected. The sample, test profiles and installation are separate from the
installed user catalogue.

### Results

The x64 Debug validation host ran the packaged Native AOT sample against
an isolated catalogue. The Release frontend built separately without validation
and with zero warnings or errors. The latest log paths are relative to
artifacts/native-player and are local evidence only.

- shell163/soak.txt passed in 167.5 seconds. Windows acknowledged targeted
  Pause and Play. The timeline was nonzero. A single decoder survived
  switching to Settings, sixteen video pin round trips and an audio round trip.
  The test found one matching Windows session at the checked playback and
  transfer points and none after Stop or retirement. The native checks covered
  20 layout/fit combinations, individual button visibility, WRSS colors and
  spacing, the custom play/pause and mute buttons, position and volume sliders,
  repeated source replacement and controller interaction in both pins.
- A previous run timed out trying Stop immediately after reopening. Mounting
  a decoder can precede input readiness. The test now waits for normal
  controller admission and verifies the intended button has focus. It sends
  one activation without retrying. Both subsequent checks passed. This
  evidence does not prove every physical input timing is free of races.
- Across 150 samples of the background-audio phases in shell163/metrics.csv,
  worker private memory ranged from 16.22 to 17.68 MiB and handles from 139
  to 143. The entire frontend ranged from 204.9 to 210.3 MiB. The highest
  sampled frontend value at final teardown was 256.2 MiB. Private memory
  did not return immediately to startup levels. This interval does not
  establish the incremental cost of the player or exclude a longer-term leak.
- shell164/crash.txt passed in 18.9 seconds. The fixture terminated only
  the isolated sample worker during hidden playback. The decoder count went
  from one to zero and the matching Windows entry disappeared.
- This test used generated audio and a packaged video, muted during playback.
  Acoustic gaps, remote stream stalls, multiple independent simultaneous
  native players and physical media-key arbitration remain unverified.
