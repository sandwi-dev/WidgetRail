# Preview.50 native drawing progress

Working tree based on `63c6d310`, 2026-12-18. This is implementation evidence for
[sections 4 and 5](preview-50-media-and-drawing-plan.md#4-ship-a-bounded-native-drawing-api).
Changes are uncommitted. Generated evidence lives under the ignored `artifacts/`
directory in the replay-music-diagnostics checkout.

## Ownership and contract

- Source inspection found no general passive vector primitive. The
  [previous marker](../../src/FirstPartyWidgets/ControllerMapperWidget/ControllerMapperWidget.View.cs)
  approximated a shape with grid tracks and a fixed DIP border. A native line
  graph already handles gaps, periodic interpolation and glow. Package artwork
  owns the original SVG. Neither substitutes for the scalable marker, stacked
  monitor topology or time-aligned event positions.
- The medium-size [protocol contract](../../src/WidgetProtocol/Drawing.cs) and
  [SDK element](../../src/WidgetSdk/DrawingElement.cs) follow LineGraph. The
  [WinUI renderer](../../src/OverlayFrontend.WinUI/Presentation/WidgetDrawing.cs)
  owns clipping, theme, geometry and coalescing. WRSS Composition owns motion
  and reduced-motion policy. No new dependency or graphics device is created.
  Arc, layer-level keyframes, path morphing and custom input remain outside the
  initial contract. See [authoring and limits](../reference/drawings.md).
- The original contract requires protocol 156. Responsive fit and larger scenes require 158. Drawing packages declare
  `hostApi.minimumProtocolVersion`. Strict manifest parsing rejects unknown
  properties on the previous host. Missing fields stay omitted on legacy
  manifests. The prior API-major check alone would admit a 1.x package declaring
  a newer minor API. Compatibility is enforced by manifest admission, not host
  feature guesses. Authors must include the field for conditional features.
- Existing rail admission still caps compact and wide at 14 combined nodes,
  tall at 10 independently, and the whole publication at 32 KiB. Drawing
  geometry counts across all three. Update batches retain the 256 KiB wire
  ceiling. Worker envelopes remain independently bounded. Native drawing sizes
  are clipped per instance, with an additional total layer and command limit
  per snapshot. Separate presenters have independent budgets.

## Consumer matrix

| Entry point | Decision and evidence |
| --- | --- |
| Controller Mapper | Migrated. Existing 600 × 360 coordinates, body SVG, caption, focus and remap controls stay in place. Rounded shoulders and direction boxes use different radii from circular sticks and face markers. A short appearance fade avoids reconstructing focus history. Both layouts and all declared rows covered in managed tests. |
| Performance Monitor | Migrated only tall CPU/GPU cards. Responsive filled 0–100 plots use the same 16-second range and real sample positions. Gaps break the line and fill. Latest point and numeric labels remain separate. Page, pin, compact and wide retain line graphs. |
| Display Controls | Migrated current and saved maps. Desktop source dimensions already account for rotation in [DisplayConfiguration](../../src/WindowsDisplayProvider/DisplayConfiguration.cs). Uniform scale after subtracting minimum coordinates preserves portrait, offset and stacked layouts. Exact duplicates share an outline and textual label. One scene groups the provider maximum of 16 displays. Simulated 24 profiles plus current setup passed without real hardware changes. |
| Playnite Library | Migrated the expanded run only. The existing [time matcher](../../samples/PlayniteLibraryWidget/PlayniteSessionHistory.cs) excludes inferred times and ambiguous intervals. Upper ticks and lower rectangles merge within 48 bins per kind. The original event list remains accessible. The playing card, poster grid and other summaries are unchanged. |
| SDK Gallery | The Controls page demonstrates a moving dot, threshold mark and native Level slider. This package and Display Controls exercise the community author path. |
| YouTube Music and Spotify | Retained shared periodic LineGraph after the comparison below. Existing [WRSS](../../samples/YtMusicWidget/styles/default.wrss) consumes only the available playback envelopes. Spotify remains decorative without an audio subscription. No playback, buffering or transport changes are needed for this decision. |
| Discord | Retained [the speaking border](../../samples/DiscordWebViewWidget/styles/default.wrss). [Voice rows](../../samples/DiscordWebViewWidget/DiscordWebViewWidget.Views.cs) already prioritize muted and deafened states. Adding geometry for the same border duplicates an existing style. No amplitude or call-tile publication change. |
| Capture Library | Retained the host rail ring and [ready time, saving status and recording indicator](../../src/FirstPartyWidgets/CaptureLibraryWidget/CaptureLibraryWidget.Replay.cs). A second ring adds a second status cue to the narrow row containing Stop and Save. No native arc pilot. |
| Network Controls | Migrated signal indicators after raising the aggregate limit and testing 128 results plus current status. Preserve exact percentages, accessible names, credential entry and connection actions. |
| Now Playing | Separate media workstream. No drawing changes to the compact timeline. |
| Audio Mixer, YouTube Video, Games & Apps, Power, Browser, MapGenie, Game Help, Settings, Catalogue | Not applicable. Retain the native interaction, trusted provider surface or controls identified in the plan. |
| Twitch, Path of Building companions, templates and other SDK examples | No matching manual drawing workflow found. No migration. Source applicability alone does not verify installed package behavior. |

## Native measurements

The standalone `--validate-line-graph=<result.json>` fixture runs a Release x64
validation host with validation-only reflection enabled. Each round alternates
two prebuilt 16-point readings, 152 × 26 DIP, for 200 updates after warmup.
The old compact graph includes its existing labels and accessibility work.
The new plot adds a closed area and keeps numeric labels outside the drawing.
The fixture bypasses coalescing during timing. These measurements cover native
UI-thread update calls and current-thread managed allocations. They exclude
layout completion, IPC, GPU and frame intervals.

| Three rounds | Median µs | p95 µs | Managed bytes per update |
| --- | ---: | ---: | ---: |
| Original graph, first run | 82.5–89.8 | 156.2–172.9 | 14,359–16,970 |
| Initial drawing, one native segment per line | 106.9–108.7 | 206.6–223.1 | 18,304 |
| Original graph, second run | 88.6–90.6 | 157.9–193.4 | 14,776–16,976 |
| Drawing after grouping contiguous lines | 46.6–53.9 | 66.5–80.4 | 9,402–9,812 |
| Reapplying identical drawing | 0.1 | 0.1 | 0 |

Raw logs are `drawing-native-152624.json` and `drawing-native-152756.json`.
The initial prototype created separate native line segments for both the fill
and trace. A single PolyLineSegment per contiguous run reduced those allocations
without removing samples, flattening peaks or joining gaps.

Repeating the comparison under concurrent builds in `drawing-native-154506.json`
gave graph medians of 125–168 µs and drawing medians of 50–85 µs, with no
change to the order. The real Performance Monitor exporter supplied a pair of
16-sample histories. A replay using the old graph declarations took 6,949 B.
The filled trace and marker initially took 9,796 B. Rounding rendered positions
to 0.01 view-box units reduced that to 9,068 B while keeping a shared scale and
distinct sample runs. This is a 2,119-byte increase per changed report at the
existing one-second cadence. See `drawing-inventory.log` and
`drawing-native-154506.jsonmonitor.png` for the 134 × 30 DIP comparison. The
new plot trades a small amount of vertical space for the area fill and marker.
The smaller variants retain the existing independent width and height scaling.

### Controller Mapper

The temporary comparison in `artifacts/DrawingMapperComparison.Local.cs` read
the actual widget test snapshots, loaded each original SVG into WinUI and
captured all 14 overlays on each body in a 180 × 108 DIP grid. All highlights
aligned with the intended input. See `drawing-native-154506.json` and its
`xbox` and `sony` PNGs. This is isolated rendering, separate from live controller
navigation or animation evidence.

The first detached native build, measure and arrange comparison exposed a
cost in constructing each marker. The direct Grid approximation took 54–55 µs
median, and initial native paths took 170–175 µs (`drawing-native-154324.json`).
The renderer now uses Ellipse and Rectangle primitives, avoiding the construction
of eight arc segments for each tinted rounded marker. Standalone native control
construction remained more expensive (162–185 vs 81–95 µs). The widget actually
constructs three host bindings for the original overlay, compared with one for
the drawing. Including WidgetViewPresenter creation, applying equivalent
declarations without authored styles, measuring and arranging changed the
result. Each row below covers 100 fresh presenters after ten warmup iterations,
cycling through the 14 supported inputs at 440 × 264 DIP.

| Body | Grid median / p95 µs | Drawing median / p95 µs | Grid / drawing managed bytes |
| --- | ---: | ---: | ---: |
| Xbox | 802 / 932 | 655 / 868 | 63,786 / 47,833 |
| PlayStation | 656 / 916 | 580 / 726 | 61,735 / 48,790 |

Retain the migration for scalable strokes, more accurate directional outlines
and reduced presenter allocation. The bare control timing remains relevant for
a direct WinUI implementation that can bypass declarative binding.

### Motion

The viewport test reproduced a missing WinUI effective-viewport event on a
translated nested canvas (`drawing-native-153625.json`). A loaded, active
200 × 120 DIP drawing had no animation despite motion being enabled. The
presenter now observes the fixed clipped viewport for eligibility and the
inner layer for animation extent. `drawing-native-153741.json` and later runs
verified start, unchanged republication without restart, reduced motion, 50
deactivate/reactivate cycles, unload, resize, layer retention and teardown of a
pending update. These checks exercise presenter lifetimes. Real worker restarts
remain unverified.

Run the Release validation host with
`--validate-line-graph=<absolute-result-path> --validate-drawing-soak --shell-no-controller`
for the optional two-minute fixture. The final run
(`drawing-native-154953.json`) observed one WRSS-driven 200 × 120 DIP drawing
in a standalone validation window for 60 seconds, collapsed it after revoking
presentation demand for 60 seconds, then exercised 50 suspensions. Each
one-second observation checked the number of running animations and starts.
No unexpected transition or restart occurred.

| Phase | Elapsed | Process CPU time | Private byte delta | Summed process GPU Engine samples |
| --- | ---: | ---: | ---: | ---: |
| Visible | 60.2 s | 2,719 ms | −8,216,576 | mean 1.44%, max 2.53%, 47 samples |
| Hidden | 60.2 s | 109 ms | −2,949,120 | all 0%, 39 samples |

`drawing-soak-gpu.csv` contains Windows GPU Engine utilization sums restricted
to the isolated frontend process. Steady-state samples cover seconds 12–59
and 68–109 after process launch, excluding setup and transition. These are
process counters across engines. They cannot attribute all work to one widget
or estimate the whole GPU's utilization. The fixture itself has no worker IPC.
Private byte deltas include normal GC and startup cleanup.

### Dual-display lifecycle and contrast

Use the same Release validation host with
`--validate-line-graph=<absolute-result-path> --validate-drawing-displays --shell-no-controller`.
The [opt-in fixture](../../src/OverlayFrontend.WinUI/Validation/WidgetDrawing.Displays.cs)
creates a second native window with the same widget and layer IDs. Both use
the production WinUI presenter. The fixture moves only its own windows, restores
the main bounds and closes the peer. It does not use a live profile or change
display settings.

**Reproduced.** In `drawing-native-162857.json` collapsing an ancestor left a
drawing animated. WinUI retained the old effective viewport and never notified
the moving layer. The [host visibility observer](../../src/OverlayFrontend.WinUI/Presentation/NativeMotionVisibility.cs)
now lets a drawing viewport register logical-ancestor visibility callbacks for
its loaded lifetime. The viewport shares one invalidation signal between motion
and pending geometry. Unload and retirement remove the callbacks. The drawing
is the only opt-in consumer. Other existing users of this observer include
animated artwork, media, focus decoration, action panels and periodic graphs.
They retain their existing behavior. Whether any of those workflows encounter
the same failure needs separate native reproduction.

The first bitmap test cropped transparent padding to the painted bounds.
An opaque test mat now anchors the 280 × 120 DIP measurement. A rectangle
intentionally extends beyond the view box to test clipping. Both physical
monitors reported **125%**. Both produced 350 × 150 pixel captures with 4,341
painted pixels inside the clip. Separate requested output sizes of 280 × 120,
420 × 180 and 560 × 240 also passed. These are offscreen raster dimensions,
not a physical mixed-DPI switch.

Three complete runs passed in `drawing-native-163223.json`,
`drawing-native-163244.json` and `drawing-native-163257.json`. Each run checked
independent suspension, an actually hidden window, scrolling fully out of view,
collapse, restoration with the latest queued data, isolated high contrast and
reduced motion, monitor transfer and preserved keyboard focus. Each also checked
50 native detach/reattach cycles during pending updates and 50 replacements of
presentation and runtime generation. Retired drawings released their layers and
timer state. The sibling continued animating. Replacing the frame authority
does not cover a real worker process restart.

| Peer placement | UI intervals across three runs | Median ms | p95 ms range | Intervals over 50 ms |
| --- | ---: | ---: | ---: | ---: |
| Display 0 | 321 | 16.7 | 16.8–17.1 | 0 |
| Display 1 | 320 | 16.7 | 16.8–16.9 | 0 |

The fixture sampled `CompositionTarget.Rendering` for 1.8 seconds per placement
with two concurrent animated drawings. These dispatcher callbacks measure UI
cadence. They cannot establish actual GPU presentation times or hardware refresh
rates. The host used the local high-contrast policy and verified the system
foreground brush and return to the configured theme without changing Windows
preferences.

### Music comparison

The temporary `drawing-probe` used actual publication fixtures from
`YtMusicStandalone.Tests` and `SpotifyWidget.Tests`. It retained compact artwork,
title, artist, envelopes and both motion directions, and replaced wide and tall
periodic curves with two cubic periods per track for uninterrupted horizontal
motion. The first alternative duplicates paths for the native glow. The second
removes glow and rounds coordinates to two decimals. Each case validates the
rail declaration and round-trips the full snapshot 400 times after warmup.
These are synthetic publication costs per changed report, not per-frame fees.

| Native AOT win-x64, runtime 10.0.16 | Snapshot bytes | Median µs | Managed bytes per publication |
| --- | ---: | ---: | ---: |
| Existing periodic graph | 7,493–7,495 | 181.2–184.3 | 311,280–311,387 |
| Explicit curves with glow | 16,045–16,047 | 340.2–343.4 | 368,688–368,704 |
| Explicit curves without glow | 11,351–11,353 | 255.1–256 | 337,968–337,976 |
| Four cubic spans with integer endpoints and no glow | 9,295–9,297 | 220.1–220.3 | 326,712–326,720 |

See `drawing-probe.log`, `drawing-probe-aot.log` and `drawing-aot.log`.
Managed median ranged from 464–534 µs for the original to 698–784 µs without
glow and 893–1,026 µs with glow. The WinUI [existing control](../../src/OverlayFrontend.WinUI/Presentation/WidgetLineGraph.cs)
derives repetitions and glow locally from one sparse period. Recreating that
logic in the widget increases wire cost and loses the current independently
scaled width and height. No new measured audio source or visual detail justifies
that tradeoff.

The static WinUI capture `drawing-native-153902.json.png` compares the four
alternatives in the table's row order at 105 × 23, 89 × 29, 89 × 44 and 60 × 23 DIP. Both
full curve alternatives leave much of the tall tile unused without an artist.
The simplified four-span version loses the lead oscillations. Sharing immutable
command lists across layers removes worker construction but still serializes
each independently. The same transform moves the glow and stroke, but each
needs a different paint width. Independent bass and lead audio inputs and
opposite travel directions require two separate targets. Existing host code
already generates all these copies without duplicating wire data. All variants
use Composition with zero authored frame messages. No extra artwork bytes,
provider calls or steady-state data demand were introduced. Retain this
specialized primitive for its fit and appearance. These measurements do not
establish a rendering or GPU limit for music.

## Checks and remaining work

Managed suites passed for WidgetSdk (207), Controller Mapper (686 assertions),
Performance Monitor (20), Display Controls (26), Playnite Library (316),
SDK Gallery (13), WidgetCatalog (60), Spotify (100) and standalone YouTube
Music (48). SDK compatibility (17), first-party conformance (6), documentation
and contract parity also passed. The inventory probe accepted all 25 source
manifests including Twitch. Both Path of Building companions use generated
manifests in `samples/PobCompanion/Build-CommunityPackage.ps1`. Their API range
remains compatible by inspection. No packaged PoB runtime was tested.
The initial CLI run passed 85/86 with a failure in the separate embedded-media
Resume template. The corrected template passed the full CLI rerun (86/86), recorded in the [implementation log](preview-50-progress.md). The probe used source-generated JSON with reflection disabled and
was also compiled and executed as Native AOT. This does not replace testing
the final native worker packages.

A local self-contained trimmed win-x64 Release publication without validation
pages succeeded at `artifacts/drawing-trimmed`. A second trimmed Release publish after
the ancestor-visibility fix succeeded at `artifacts/drawing-visibility-trimmed`.
The published runtime is .NET 10.0.16. The build reused the development native inputs. This is a compile and
link check, outside signing or the final installer workflow.

Outstanding release checks include a physical mixed-DPI crossing, loss and
recovery of the graphics device, full-widget screenshot and transition review
across contrast and rail positions, actual controller navigation and screen-reader
checks, real concurrent pins and worker restarts, per-workload CPU/GPU
and frame captures at both refresh rates, and measured worker transport under
load. Extrapolating the synchronous geometry microbenchmark to those workloads
would be unreliable.

## Protocol 158 follow-up

The [drawing renderer](../../src/OverlayFrontend.WinUI/Presentation/WidgetDrawing.cs)
preserves uniform fit by default. Fill uses independent scales. UniformToFill
and None clip at the bounded viewport with the declared alignment. Fixed
strokes transform geometry before stroking. Performance Monitor opts in for
the tall CPU and GPU traces. Display maps, controller markers, record art and
the existing music waveform retain their previous proportions.

### Realization and bounds

The [native density fixture](../../src/OverlayFrontend.WinUI/Validation/WidgetDrawing.Density.cs)
uses --validate-line-graph with --drawing-density. It compares first realization
on 16 views, then 128 scrolling rows with four paths each. It times UI calls
and synchronous layout, excluding end-to-end GPU presentation. Some stress
inputs intentionally bypass authoring limits to determine where to set them.
The following numbers are local observations on Windows x64.

| Check | Result |
| --- | --- |
| Consecutive cubic commands, 16 × 2,048 | Debug first realization fell from 112.62 ms with individual Bézier segments to 30.99 ms with contiguous PolyBezierSegment runs. Private-byte delta fell from 23,056 to 12,012 KiB. The Release validation build took 36.09 ms. |
| 16 × 64 layers, 32 commands each | Release first realization took 59.07 ms and about 7.4 MiB of additional private memory. This is why the full 1,024-layer proposal was narrowed. |
| 128 rows at 30 DIP, 180 DIP viewport | Final Debug A/B materialized 9 rows initially including the safety margin. Mount took 22.5–23.1 ms versus 44.1–45.9 ms for all 128. Scroll calls at the 95th percentile took 10.3–12.3 ms versus 2.2–2.9 ms eager. Deferred work moves some cost into scrolling. Realized layers remain attached for fast return until the presenter retires them. |
| Network Controls | A full simulated scan produced a 416,378-byte snapshot. Native traversal of 12 rows reproduced an empty indicator on the partially revealed final row. The effective viewport excluded the last 9 DIP. A 64 DIP static realization margin fixed the capture and all 21 checks passed. Only drawing geometry uses that margin. |
| Concurrent surfaces | 58 native checks passed across two displays, including independent motion, contrast, suspension, detach and replacement. The 60-second hidden interval used 47 ms of process CPU, with no animation restart. No claim about GPU time follows from that number. |

Rejected native path sharing. WinUI raised 0x80070057 in Path.set_Data when
a second shape took the first shape's PathGeometry. The host retains each path
on its own shape. Network Controls shares five immutable SDK descriptions.
Drawings update paint independently and reuse existing geometry where possible.

The [protocol](../../src/WidgetProtocol/Drawing.cs) admits 64 layers and 2,048
commands per scene. Snapshots stop at 512 layers, 16,384 commands and 4,096
figures plus contiguous command runs. This last bound protects against highly
fragmented inputs. Cards allow 16 layers and 512 commands per drawing, 32 and
1,024 across all variants, still subject to the 32 KiB rail limit. Unit checks
cover malformed geometry, path fragmentation, excess commands and boundary cases.

A separate animated geometry quota was considered and narrowed to the existing
visibility and cadence controls. A WRSS animation moves the retained drawing as
one visual. Charging every path command again for each transform would misstate
the cost. Geometry changes still coalesce at the renderer. Large collections
should use indexed rows for bounded lifetime and transport. Release validation
enabled reflection only for the fixture harness. Production was built separately.

## Music seek tracks

In WinUI fixture captures the ordinary line and thumb obscured both music
waveforms. The graph remains the lighter choice for a simple line. The main
players need filled, closed curves that meet at a continuously adjustable
boundary. The reference implementation in samples/Shared/PlaybackScrubber.cs
uses two matching pairs of retained drawings on one SDK scrubber. Their shapes
are illustrative. YouTube Music can modulate them with the existing playback
signal. Spotify follows playback state. Neither shape represents a decoded
history of the song.

The host owns that boundary. WidgetSlider.Track.cs observes the native range,
value and size while drawings are attached. WidgetDrawing.ClipTrack updates
only the viewport clips. A position tick can leave the paths out of the
incremental update. Existing WinUI pointer handling, focus and automation stay
on the slider. Changing to high contrast restores the standard track.
The SDK names the slider directly through AsSliderTrack and ScrubberElement.SliderId.
ViewSnapshotValidator rejects missing, non-slider and cross-scope targets.
The protocol gate is 158. No extra playback calls or per-frame worker messages
are required.

| Consumers reviewed | Decision |
| --- | --- |
| Spotify and standalone YouTube Music main players | Migrated where the duration is known. Motion stops on pause. |
| Spotify compact and Up next, YouTube Music compact | The pin and desktop flyout share a smaller pair of paths. Each widget saves its own **Waveform in pins and flyouts** switch, on by default. Disabled and unknown-duration views use plain sliders. |
| Dock tiles, rail and volume controls | Existing graphs and controls remain unchanged. |
| SDK Gallery, native Media Player and Now Playing | Keep their existing example or transport controls. The drawing track is optional. |
| Network Controls, Controller Mapper, Performance Monitor, Playnite, Display Profiles | Existing passive drawings have no slider target. |
| Other first-party widgets, samples and templates | No equivalent animated scrubber found. |

The native media fixtures check both kinds of player, controller adjustment,
position changes, theme changes, high contrast and retained native targets.
Use --music-seek-motion with the four main and compact fixtures for animated
captures. Use --media-theme-audit for the reduced-motion theme pass.

Live follow-up in an isolated catalogue with the native music applications
found a stale save warning in YouTube Music. The storage records showed
that later writes succeeded. The initial broker error was not captured.
[Music preferences](../../samples/YtMusicWidget/Standalone/StandaloneMusicWidget.Notifications.cs)
now change the switch only after a successful write. Back saves setup
completion once. The generated reader uses an explicit constructor default
for old setup-only records. The regression test exercises a rejected write
and verifies the previous value and an explanation in Settings.

The Off value survived a test package update. On survived a cold launch.
The separate YouTube Music pin accepted paused and playing mouse seeks
with the overlay hidden. Its dock flyout retained the seek position across
pause, dismissal and reopening in a validation window hosting the dock strip.
Spotify's Up next pin switched between the waveform and standard seek bar
without replacing the queue. The Compact pin and main player agreed after
keyboard seeks. Spotify exposes only Up next as a dock flyout. With live local
playback its waveform sought from 0:45 to 1:15, resumed and paused with the
queue intact, then reopened at 0:40 after a second seek. The main player
agreed. Both flyouts used the normal widget, bridge, presenter and dock strip
in a validation window. These checks do not cover edge detection or the
detached dock's activation policy. The test host temporarily exposed the
detached pin to the window picker. The diagnostic changes were removed.
