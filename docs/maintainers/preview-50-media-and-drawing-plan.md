# Preview.50 implementation plan for pins, Now Playing and native drawing

**Local implementation and isolated validation complete.** Live checks and release work are listed in the handoff. The baseline is 63c6d310. See the [continuation handoff](preview-50-progress.md) for observed results, isolated signing checks and outstanding live verification. An open checkbox can include a partially verified change, a deliberately narrower implementation or a live test that requires coordination. The findings below describe the original issues.

| Workstream | Outcome and evidence |
| --- | --- |
| Pins and playback | Reproduced admission failure on a paused local video and recovered it without activating the overlay. The [progress log](preview-50-progress.md) distinguishes pointer from command tests. Host placement keeps the chosen monitor on fallback. |
| Now Playing and extra controls | Stable source selection, one widget-first list including Windows sessions, content-sized player, widget flyout defaults, permission handling and exact media commands. Suspended workers remain unable to read current Windows state in the background. |
| Shared audio and widget players | [Verified process ownership](preview-50-audio-identity-progress.md) for shared WebView sessions. [Player tests](preview-50-player-tests.md) cover independent local gain and transport. Discord has no matching whole-player control. No new browser instances. |
| Windows media publication | [Test-only SMTC experiment](preview-50-smtc-progress.md). Windows can list duplicates and make an invisible player current. Keep shipping Windows media-key handling unchanged. |
| Permission recovery | [Per-widget matrix, code and visual checks](preview-50-permissions-progress.md). |
| Drawing | [Renderer, consumer decisions, performance and limits](preview-50-drawing-progress.md). Four product widgets and SDK Gallery use drawings. The music renderer remains specialized. |
| Deployment | Local test builds only. The official release, live accounts and hardware tests require a separate handoff. |

## What should feel different

- A new pin opens on the overlay's display. A returning pin respects a deliberate saved placement. With click-through off, moving the mouse over a video reveals controls without opening the overlay or taking focus. The controls get out of the way again.
- Now Playing is a reliable Windows media remote in the overlay, rail and desktop dock. The chosen player stays put, actions control that same player, and missing metadata looks intentional. Richer metadata needs a verified match.
- Widget authors can draw scalable, themed visuals and animate them without running a render loop in their workers. The host owns drawing and motion. Native controls still own interaction and accessibility.

## Run order and checkpoints

These are planning estimates for a sustained development run. The drawing API and packaging checks may need additional time. Finish independent work if a provider or hardware test is blocked.

| Order | Work | Suggested time | Exit evidence |
| --- | --- | --- | --- |
| 0 | Freeze baseline and prepare repeatable fixtures | 20–30 min | Before captures, logs, package inventory and test commands |
| 1 | Compact video placement, reveal and dismissal | 30–60 min | Native pointer tests on both displays plus negative input cases |
| 2 | Trace YouTube Video and Now Playing dock commands, errors and lifetime | 90–150 min | Exact target and single dispatch under real worker and broker boundaries |
| 2A–C | Widget media sessions, mixer ownership and Windows publication experiment | Separate checkpoints | Verified identity, correct session routing, duplicate count, hardware keys, memory |
| 3 | Now Playing polish | 75–120 min | Before/after recordings and accessible navigation |
| 3A–3B | Power and catalogue permission recovery | 90–150 min | Explicit recovery from blocked states and unchanged granted views across the catalogue |
| 4 | Drawing contract, renderer, first two consumers | 2–4 h | Compatibility and bounds tests, measured mapper and monitor comparisons |
| 5 | Motion, music, Display Controls, Playnite and the scoped evaluations below | 1–3 h | Visibility and performance evidence, sample and compatibility matrix |
| 6 | Combined regression and release handoff | 45–90 min plus builds | Reviewed changes, local artifacts, outstanding risks and live checks |

After each stage record the revision, tests and failures, evidence paths outside the repository, measured deltas and decisions. Keep unrelated work intact. Keep a known-good managed build and compare with the actual Native AOT package. Never relax install, signing, gesture or snapshot checks to make tests pass. No publication, signing, merge or default-profile changes are part of planning.

## 0. Establish the baseline

- [x] Use isolated profiles, a generated test library and synthetic players. Include a player with artwork, two same-name players, a private browser session, live media, a toggle-only session, and a short ended clip. Simulate lag, dropped events, replacement, cancellation and permission denial. Reuse the real SDK, worker, bridge and broker with controlled providers.
- [ ] Keep one combined scenario with YouTube Music, YouTube Video and Now Playing, and another with a non-WidgetRail Windows player. Capture the overlay, compact pin, desktop dock and return transitions. Synchronize monotonic timestamps with screen video. Preserve only safe stage names, durations, anonymized run IDs, action kinds, lifecycle and result codes. No titles, URLs, account information, art bytes or tokens in logs.
- [ ] Record cold and warm timings, subscription counts, timer ticks, IPC bytes, working set, frame times and idle CPU/GPU. Measure steady state separately from first decode. Replay the same scenario after each change. Keep the two user recordings private.

## 1. YouTube compact pin

### Findings

The stored placement before the development switch already contained the host's compact video layout on another display. A later record shows a different monitor and a similar top-right anchor. The original pin event was not captured, so the exact reason for that choice is unverified. The user confirmed the click-through switch works. Leave the toggle, its saved value and its persistence path alone.

[Placement policy](../../src/OverlayFrontend.WinUI/Shell/PinnedPlacement.cs) prefers a valid saved monitor, then the overlay display for a new pin, with primary-display fallback. New pins use a 16 DIP inset on the right, opposite the rail vertically. Existing pins can cause displacement. [Saved placement](../../src/OverlayFrontend.WinUI/Shell/PinnedPreferences.cs) uses widget and layout IDs independently of publisher-bound restoration. Signing does not reset that geometry. Do not overwrite saved placements on upgrade.

[Compact media](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.MediaPinning.cs) is host-owned. [Desktop input](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.PinPointer.cs) already calls media interaction when eligible. [Auto-hide](../../src/OverlayFrontend.WinUI/Media/MediaFullscreenView.AutoHide.cs) and [visibility](../../src/OverlayFrontend.WinUI/Media/MediaControlsVisibility.cs) already implement reveal and three-second inactivity. Treat any missing controls as a separate presentation question. Keep the existing behavior if it already passes.

### Work

- [x] Use the [sealed local sample](../../src/OverlayFrontend.WinUI/Validation/OverlayShellPage.EmbeddedSampleValidation.cs) with desktop interaction already enabled. Check hover-only reveal when the overlay is closed. If controls already appear and retire correctly, record a pass and skip code changes.
- [x] If hover alone fails, trace presentation visibility through the exit animation, window styles, XAML hit tests, WebView routing, foreground changes and media receipt validity. Test movement over the center of the actual video as well as padding. Prefer handled pointer events on the existing surface where necessary. Add a host-owned hit target only if native evidence shows events cannot reach the surface. Preserve direct controls and prevent double dispatch. No global hooks or focus on hover.
- [ ] Hover or pointer motion reveals controls, first click on a visible button works, keyboard focus reveals controls, and idle hides them after the existing delay. Hide on leave once the pointer is outside the full pin, except during capture, scrubbing or keyboard interaction. Prevent hiding from retriggering reveal under a stationary pointer. Keep playback geometry fixed. Focus remains necessary for command admission where the host requires it. Never route controller input into a closed-overlay desktop pin. Management stays inside the overlay.
- [x] Placement tests cover saved monitor, no record, stale display, reconnect, mixed DPI, both rail edges, occupied corners, negative coordinates and work areas. Resolve the active display at pin creation and avoid persisting a temporary fallback over a saved monitor. If a display choice is hard to discover, add **Move to this display** to Adjust pin, preserving size, opacity and input preference. Do not silently move existing pins.
- [ ] Compare ordinary interactive pins, passive participants, browser popups, full-widget browser pins, fullscreen video and simultaneous video pins. Use a passive test surface as the negative control. Check occlusion, foreground return, stale commands, keyboard/controller entry and teardown in WinUiShell, WidgetPresentationSession and existing native pin tests.

## 2. Desktop playback controls and Now Playing reliability

### YouTube Video after the first pause — reproduce first

**Corrected report.** The YouTube video was **pinned**. With the overlay closed, Pause from the desktop dock worked. Play from the same dock highlighted but did not resume playback. Playback resumed when the widget opened. The pin's foreground state at the time is unknown. No matching YouTube worker error was found in the inspected log window. The screenshots of the Now Playing error concern a different command path.

**Host hypothesis, pending an instrumented reproduction.** A pin can show the video while another window has focus. [The media owner](../../src/OverlayFrontend.WinUI/Media/EmbeddedMediaOwner.cs) keeps a compact surface visible independently of input eligibility. [Pin foreground handling](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.PinnedForeground.cs) can withdraw compact input when the pin loses focus. [Offer resolution](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayFavorites.cs) checks media readiness. [EmbeddedMediaSurface.Pump](../../src/OverlayFrontend.WinUI/Media/EmbeddedMediaSurface.cs) also requires playback activation before sending Play, but skips this guard for Pause. [The transport](../../src/OverlayFrontend.WinUI/Media/EmbeddedMediaTransport.cs) maps Play to arm-activate. The command deadline starts in Send, after the guard. A Play request admitted by [the widget](../../samples/YouTubeWidget/YouTubeVideoWidget.cs) could therefore wait even while the video remains visible. The widget withholds all three offers while a command is pending. Check the actual sequence before assigning a cause.

- [ ] Start with a playing, visible compact pin and the overlay closed. Use only dock Pause and dock Play. Repeat with another app foreground and with the pin initially foreground. Record focus changes at each click, pin visibility, compact input eligibility, IsReady, AcceptsPlaybackActivation and the pending sequence. Check that Pause was acknowledged, the offer changed to Play and the worker accepted that exact command. Distinguish a missing offer, an unsent Play, a cancelled activation, a provider refusal and a missing acknowledgement. On reopening, distinguish a delayed Play from a new activation. Use unpinned and fullscreen playback as comparisons. Leave the click-through switch and its persistence alone.
- [ ] Trace one input from pointer press through the exact offer, widget acceptance, pending sequence, document/worker generation, host eligibility, send, provider acknowledgement and offer refresh. Log safe stages only. Verify separately what happens when a command is never sent and when a sent command gets no reply. Check whether another deadline retires either case. Compare active overlay, hidden overlay, another selected widget, visible video pin with and without foreground, fullscreen and an expired document.
- [ ] Extend [the YouTube tests](../../tests/YouTubeWidget.Tests/YouTubeWidgetTests.cs) beyond the existing inactive Pause admission. Exercise Pause → acknowledged Paused → dock Play with the pin still visible → actual playback observation → both seek actions. Run at least ten pinned cycles without opening the widget or clicking the pin. Separately reopen after a failed attempt and verify there is no surprise playback. Use the sealed media fixture first. Verify the real provider separately, subject to availability.
- [ ] A retained session that was already started by the user is distinct from a newly cued video. Test a genuine dock click resuming the same pinned video without requiring a separate click on the pin or stealing focus. Keep any gesture authority specific to this command and session. Keep the visibility and input rules for first play and all unrelated surfaces. Do not manufacture input on a hidden page, bypass activation restrictions, expose a hidden viewport or use a blind toggle. Only if a verified player or platform requirement still prevents supported dock resume in the tested mode after addressing host and widget defects, offer **Open player to resume** before accepting the request. A host guard alone does not establish a provider restriction. Never queue an invisible action that fires on a future open.
- [ ] Revalidate a typed command's requirements at presentation and again at execution. Avoid parsing suffixes, labels or glyphs to infer intent. Reuse the SDK's existing admission and completion machinery first. If a shared extension is necessary, scope it to embedded playback intent, the actual document, video and command sequence. Complete or retire the matching request on refusal, timeout, navigation, replacement, teardown or supersession. Releasing a stale completion must never release a newer pending request.
- [ ] Verify seek while paused does not implicitly resume. Test muted playback, loading, buffering, end, error, manual pause in the player, rapid repeat, closure during a command, dock dismissal and reopen, and a new video in the same document. Confirm no command is replayed by selecting the widget later. Check normal keyboard and controller shortcuts, dock, overlay context menu, tray favorites, compact media and fullscreen separately. Keep click-through out of scope.

### YouTube-specific audit before closing the defect

- [x] [YouTubeWidgetState](../../samples/YouTubeWidget/YouTubeWidgetState.cs) currently ties live transport declaration to Player or Link routes. With the same playable document, compare switching to search, opening player settings, returning to the grid and selecting another widget. A hidden page should not by itself revoke valid background controls. Keep route-bound overlay shortcuts separate from retained dock offers. Do not keep commands after the player is actually unloaded.
- [x] Compare [the player adapter](../../samples/YouTubeWidget/media/adapter.html) and the normal visible play flow. Check whether the permission to resume belongs to this document and user gesture. A ready adapter and a permitted activation are different states. Avoid treating a successful queue admission as a successful provider response. The existing inactive-widget test checks a pending Pause and destroys the fixture before a second command. Add completion and repeated controls to that test.
- [ ] Review the three fixed dock declarations in [the manifest](../../samples/YouTubeWidget/manifest.json). Test exact Play and Pause wording in tooltips and automation, muted and remote playback, live streams without seek, near-start/end boundaries, ended videos, unsupported embeds, a video switched between press and release, rapid commands, and loss of the player process. On a timeout clear only the matching busy state and leave the controls usable for the next valid gesture.

### Control availability across the dock

**Keep controls reachable for as long as their actions are valid.** [Dock layout](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs) currently uses a combination of rich mode, tile size, live icon status, actionable commands and panel context. [Button updates](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs) defer changes while pressed. These are separate concerns.

- [ ] In a control-capable layout, a loaded paused player with valid offers keeps its transport row even without audio, a live icon, an active flyout or a selected overlay page. Do not require a widget to invent a flyout to retain controls. Test a widget with commands and no flyout against one with both. Confirm playback actions remain visible after pausing, muting, navigating away and changing available width whenever the layout and actual player support them. Preserve deliberate icon-only choices. For constrained modes provide the same available commands in the existing menu. Cover grouped widgets, overflow, high contrast and small second displays.
- [ ] Keep each slot stable through a short acknowledgement window. Only the affected controls become busy. Disable commands that genuinely conflict, provide the reason, and restore promptly from the next current offer. Keep independent controls available where the provider supports it. Never keep an obsolete callback to preserve the appearance of availability.
- [ ] Confirmed playback state drives Play/Pause, including muted video. Audio output alone is insufficient. Check the pointer-down and release pair, capture loss, deferred updates, stale worker runs, changing glyphs and command presentation for every installed quick-action provider. Test YouTube Video, YouTube Music, Spotify, Now Playing, Discord and Capture Library. Do not allow a replaced replay action to start recording.

### Error messages and ownership

The [host command handler](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopActions.cs) returns the same stale-action message for busy, invalid target, unavailable offer and caught exceptions. In the second recording the host logged a worker request failure. Changing only the string would leave the broken interaction in place. Verify failure classification before selecting copy.

| Outcome | User-facing response | Owner |
| --- | --- | --- |
| Successful transport action | Update state and icon quietly. | Widget confirms, host renders |
| Repeated click while pending | Keep the busy state on the button. No repeated notice. | Host |
| Selection or player actually changed | “The player changed. Choose a player and try again.” Use a generic equivalent for non-media commands. | Host or widget with verified cause |
| Permission required | “Allow playback control in Now Playing.” Expose a permission action only if the host can open the right flow. | Host |
| Player ended or command unsupported | Remove or disable that action and give the precise reason. | Widget |
| Acknowledgement missing or worker failed | “Couldn’t confirm playback. Open Now Playing to check.” For non-media widgets use the action name or safe widget name. | Host fallback |
| Dock dismissed or command intentionally superseded | Do not post stale feedback over the next tile. | Host |

Prefer a safe, specific provider reason when available. Keep feedback local, accessible and transient. Do not imply a failed operation definitely had no side effect. Do not expose raw exceptions or replace the active widget automatically.


### Recording review

Times are relative to each recording. The first clip has no useful audible playback for comparison. Music continues through much of the second, including visible state changes. With more than one player, audio alone cannot identify the source or prove a specific command succeeded.

| Clip and time | Observation | Interpretation to test |
| --- | --- | --- |
| First, 2–6 s | One browser session. A generic private-browser image, “A site is playing media”, “Unknown artist” and truncated process name appear together. Pause collapses the rail tile. Resume expands it. | The source is generic. The app repeats that uncertainty in several places. Playback state changes the width of the whole rail. |
| First, 8–11 s | Switching to YouTube Music reveals meaningful art, title and artist. Now Playing loses its live content. Switching back restores the generic session. | The current card follows widget activation. Similar position and duration are insufficient proof of common ownership. |
| First, 12–16 s | Next track has a tooltip and a strong outline. The position continues, then play/pause changes. | The footage does not establish whether the provider executed a skip. Compare focus, hover, enabled state, actual offer and provider result. |
| Second, 2–5.1 s | Two players show as a truncated WebView process and “App”. Timestamp advances from about 0:07 to 0:21 over two seconds. The tabs exchange positions on pause. | Check stale timeline samples, external seeks, event ordering and projection before choosing a smoothing rule. The provider sort can explain tab movement. |
| Second, 6.4–10 s | Selecting “App” reveals “Unknown title” and “Unknown artist”. The short clip moves from 0:17/0:17 to 0:00/0:17 on play. Status becomes “Selected App”, then changes again. | Restarting an ended clip can be correct. Keep the selected session stable and remove redundant status churn. |
| Second, 12–16 s | Overlay shows Pause for the browser and disables skip controls. The desktop tile then shows the ordinary icon and a Play glyph with transport slots. | Reconcile the selected Windows session with the tile. Do not equate any audio or a stale snapshot with current playback. |
| Second, 17.4–20 s | “The action changed” appears and remains while the pointer crosses other controls. | Two matched log entries show background controller-input request failures from this worker. The host catch uses the same text as its stale-action guard. The underlying exception has not been identified. |

### Command path and implementation order

- [ ] Reproduce the last sequence with exact foreground and background lifecycle transitions. Capture each stage in [desktop action dispatch](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopActions.cs), [tray resolution](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayFavorites.cs), presentation session, BridgeClientRegistry, WidgetProcessClient, WidgetWorkerServer, [widget command](../../src/FirstPartyWidgets/MediaSessionsWidget/MediaSessionsWidget.cs), [broker](../../src/PlatformBroker/PlatformCapabilityBroker.cs) and [Windows provider](../../src/WindowsMediaProvider/WindowsMediaPlatformBackend.cs). Record safe failure categories at the first boundary that loses the cause. Compare managed and Native AOT with the same fixtures. A direct widget test bypasses several of these boundaries. The real dispatch path uses a gesture reservation for media commands. Check that authority survives each transition and is consumed exactly once. Do not move it to the generic resident-action path to avoid the error.
- [ ] Separate stale offer, no longer available, permission required or revoked, busy, rejected by the player, session ended and transport failure. Only genuine changes should say the action changed. Preserve the exact session, worker run, displayed action and one-time gesture checks. Handle expected provider failures in the widget. Retain host handling for transport failures and cancellations. Never retry a control command silently after an uncertain outcome.
- [x] Use a single widget-owned projection of selected session, supported controls, confirmed state and pending operation. Reconcile the overlay's toggle-first behavior with the tray's explicit Play/Pause. Prefer a supported explicit direction for a directional offer. A toggle-only player requires a fresh known state and a guard against changing the opposite state. If that cannot be guaranteed, make it unavailable and explain why. Do not send both. Avoid deriving the glyph from aggregate audio. Use the existing per-action selected state and dock icon metadata where possible.
- [ ] Preserve the SDK's single-flight and optimistic-command behavior, including rollback and late acknowledgments. Reconcile actual playback after success. Keep the selected target frozen through pointer-down, release and completion. An unrelated session taking Windows focus must never receive the action. When controls are unavailable, keep stable geometry, disable the appropriate targets and give a short reason without repeatedly reopening a notification.
- [ ] Test explicit Play/Pause, toggle-only, previous/next only, stopped and ended states, permission denial, delayed completion, immediate second click, session replacement during dispatch, worker stop, loss of focus and closure during a pending command. Exercise dock, tray, overlay rail context menu, dashboard and normal widget actions. Check controller and keyboard shortcuts as well as the mouse. Check Capture Library, Spotify, YouTube, YouTube Music and Discord when the shared host changes.

### Make the tile reflect a session rather than the open page

The [current tile](../../src/FirstPartyWidgets/MediaSessionsWidget/MediaSessionsWidget.Rail.cs) requires an active widget, live events and Playing. Deactivation clears it and prevents artwork resolution. The manifest suspends the widget when hidden. Its dock declarations can still supply a transport row. That combination explains the lost presentation. It does not, on its own, prove why a control failed.

- [x] Inventory rail and dock demand, background capability rules and existing live-tile lifetimes before changing residency. Keep one session subscription shared by visible consumers. Do not keep a full widget active, grant background read permission or start periodic hidden refresh solely to retain a tile. If a scoped demand signal is missing, propose a small shared extension based on current rail and pinned visibility. Verify permission and lifecycle behavior before adoption.
- [ ] While the selected session remains loaded, retain its identity, artwork and paused position when paused. Stop progress and decorative motion. Use a clear paused state and Play control. Respect static, compact, automatic, wide and interactive preferences independently in the overlay and desktop dock. Collapse after confirmed removal, explicit stop with no resumable media, permission loss or worker retirement. A transient event gap should not resize the rail.
- [ ] On reveal, refresh stale state once through an authorized route. If the live session is uncertain, stale content cannot authorize a click. Reuse the existing [tile helper](../../src/Shared/LiveRailTile.cs), artwork loader and revision checks. Never show old art on a new session. Do not keep two progress timers during dock-to-overlay handoff. Test both edges, groups, dividers, hover magnification and rapid reopen.

### Author defaults for extra desktop dock controls

- [x] Add optional per-panel default visibility to the manifest. Omission means Off. Support Always and, only for contextual panels, During activity. Resolve defaults at display time without starting workers, granting permissions or enabling the desktop dock. Display the effective setting and allow a return to the widget default.
- [x] Scope user overrides to widget, package, publisher and layout. Persist Off distinctly from an absent override, preserve existing Always and During activity entries, and check matching signed updates and unrelated replacements. Earlier preview builds removed the entry on Off, so historical absence cannot distinguish an opt-out from a new installation.
- [ ] Use During activity for Spotify's combined player and queue, YouTube Music's player and Discord voice chat. Show Mixer levels by default. Leave Master output and Participants optional to avoid duplicates. Preserve right-click access, layout conflicts, activity publication including pause, grouping, stopped widgets and explicit customizations. Test fresh and saved profiles and check manifests, schema, SDK guidance, catalogue and signed packaging.

## 2A–C. Widget media sessions

**Shared WebView2 runtime is mandatory.** Keep Windows audio sessions, player-specific controls and Windows transport metadata separate. Do not create additional WebView environments or profiles to separate audio. Do not inject controls into unrelated pages, capture audio, add silent streams or install global key hooks. Keep this work independent of the rendering API. Use public contracts and original code.

### 2A. Identify shared audio

- [x] Only display **WidgetRail WebView** for a Core Audio session with verified WidgetRail ownership. Keep the normal label on uncertainty. Check unrelated WebView apps, multiple processes, recycled IDs, audio service and endpoint restarts. Keep the underlying Windows master for that session. Protect application stars and target identity. Avoid renaming other processes or changing system grouping.
- [ ] Test active, idle, multiple concurrent sources and reconnect. The mixer should explain that a shared slider affects all local audio on that session.

### 2B. Widget-published sessions

- [x] Inspect the existing activity, player, web and exact command routes first. Provide an optional typed SDK service for a widget to publish current media, confirmed state, capabilities and local player volume. Resolve widget identity in trusted code and route actions back to the original instance, account, device and media generation. Never accept arbitrary process IDs or commands. Preserve read/control permission boundaries and worker isolation.
- [x] Reuse existing adapters and volume controls for YouTube Music, YouTube Video and local Spotify. Keep Spotify Connect remote playback distinct from PC output. Offer Discord only documented, verified controls that do not change call behavior. No invented per-app volume, mic changes or automatic call publication. Browser and unrelated widgets keep standard behavior.
- [ ] Show supported player controls in Audio Mixer independently of the shared Windows slider. Share selected media with Now Playing without guessing browser identity. Deduplicate only when provenance is certain. Observe pause, resume, seek, source transfer, permissions loss, stop, replacement and crash. No polling or keeping a worker alive solely for publication.
- [ ] Test two simultaneous players, identical metadata, generic browser, muted and paused media, local vs remote volume, inactive and retired actions, hidden overlay, desktop dock, pins and controller use. Check each change reaches one target and never changes the Windows master by accident.

### 2C. Windows transport publication experiment

- [x] Prototype documented desktop System Media Transport Controls (SMTC) publication for eligible local sessions. Compare WebView2 automatic sessions and existing player metadata first. Do not suppress another application's session. Keep the host out of its own input feed. Derive displayed controls from confirmed support, handle disconnect, stop, teardown, artwork lifetime and focus transitions. Keep private sessions, calls and remote-only playback out.
- [ ] Record before/after Windows session counts and media-key routing, especially during handoffs. Physical key support is optional. Preserve existing Windows routing and verify no duplicate actions or key interception. If adding hardware routing in future, require one dispatch per action. Distinguish simulated callbacks, actual Windows transport requests and physical keyboard tests. Never send unscoped media keys to a machine with unrelated playback.
- [ ] Measure baseline and feature-on CPU, private bytes, working set, process count and allocations under matched single and multi-player workloads. Repeat open/close, song changes and teardown. Keep memory bounded, remove event handlers and prevent idle growth. Record raw measurements and any remaining live checks.
- [x] Ship OS publication only if duplicate suppression, exact input routing and resource lifetime are proven. Keep the isolated prototype gated otherwise. The internal service and mixer improvements can ship independently. Reference [Windows audio sessions](https://learn.microsoft.com/en-us/windows/win32/coreaudio/audio-sessions), [SMTC desktop interop](https://learn.microsoft.com/en-us/windows/win32/api/systemmediatransportcontrolsinterop/nf-systemmediatransportcontrolsinterop-isystemmediatransportcontrolsinterop-getforwindow) and [manual transport controls](https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/system-media-transport-controls).

## 3. Now Playing presentation and features

### A cleaner default

One player gets a compact source label and one visual focus. Multiple players get a stable selector above the same controls. The following is a layout target, not a new interaction model.

```text
Now Playing                         2 players
[ Browser audio ]   [ Media player 2 ]

╭───────────╮   Track title or Browser audio
│ artwork   │   Artist or a useful playback state
│ or symbol │   1:42 ━━━━━━━━━●────────── 3:53
╰───────────╯           ⏮     ⏸     ⏭
```

- [x] Remove the “CONTROL CENTER” eyebrow, persistent green live diagnostics and redundant selection announcements from the normal view. A single source needs no selectable tab. Reserve inline messages for persistent errors or required action. Use existing floating feedback for temporary errors. Do not steal focus on status changes.
- [ ] [FriendlyAppName](../../src/WindowsMediaProvider/WindowsMediaNativeAdapter.cs) strips a package prefix and file extension. This can produce “App” or “msedgewebview2”. Use a safe display name when available. Represent missing fields explicitly at the provider boundary. Avoid using visible text to decide identity or actions. Give a generic browser session a neutral browser symbol, one clean label and a useful state. Omit missing artist and title rows. Distinguish duplicate generic sources with stable labels during their lifetime. Respect privacy indicators and redacted metadata.
- [ ] Prefer a playing widget on initial selection. Show widgets before Windows sessions in one strip. Follow Windows targets Windows sessions only. In the widget retain the established display order by opaque session ID, append arrivals and remove departures. Keep explicit selection, scroll position and focus across status changes. On removal prefer a playing widget, then the Windows choice or the first remaining widget. Test many tabs, long labels, localization and keyboard/controller boundaries. Do not reorder other provider consumers globally.
- [x] Metadata enrichment is conditional. Require a supported, verified link between the Windows session and the owning playback instance, valid for the same account, document and worker lifetime. Check whether such a link actually exists for hosted WebView media. Never join by time, duration, title, process name or “only Playing”. Never pierce private browsing or provider redaction. If certainty is unavailable, ship the generic player. Do not hide a potentially distinct session.
- [ ] Check timeline sample age, playback rate, seek discontinuities and out-of-order snapshots. The adapter currently stamps a capture time when mapping the timeline. The widget extrapolates from that timestamp. Verify actual source semantics, anchor once and prevent double advancement. Prioritize authoritative seeks and track changes. Clamp progress and freeze on pause. Use a Live label or elapsed-only time when duration is unknown. Do not turn the current read-only progress bar into a deceptive slider.
- [ ] Keep controls in predictable positions, distinguish selected, playing, disabled, busy, hover and keyboard focus. Match the theme's geometry, contrast and accessible names. Avoid a permanent focus-like border. Keep a large central Play/Pause target and no layout movement while pending. Provide useful source, state, title and timing to screen readers without announcing every tick.

### Feature choices after reliability

| Candidate | Decision and condition |
| --- | --- |
| Follow Windows / hold my selection | First choice for users with many players. Manual selection holds while that session exists. An explicit Follow action resumes Windows selection. Never persist an opaque session ID across restarts. |
| Compact player pin and session chooser flyout | High value if the shared lifecycle is proven. Reuse the same selected session, controls and state. Measure to content and preserve independent pin/flyout rules. |
| Seek and short jumps | The current Windows media session contract supports only Play, Pause, Toggle, Previous and Next. Add a bounded provider capability and seek permission checks only for sessions that advertise support. Test mouse drag, controller steps, event coalescing, cancellation and late seeks. |
| Source-specific opening, queue, like and volume | Offer only with verified routing and actual capability. No global volume substitution or guessed app launch. Keep unsupported features out of the initial UI. |

## 3A. Power permission recovery

**Reported and confirmed in source.** [PowerWidget.LoadAsync](../../src/FirstPartyWidgets/PowerWidget/PowerWidget.cs) reads availability directly when activated. A failed read disables all three options, clears focus and shows temporary feedback. The help text then describes unavailable Windows options regardless of the failure. The only in-widget recovery action is the Y shortcut labelled Refresh. [ActionPermissions](../../src/FirstPartyWidgets/PowerWidget/PowerWidget.Permissions.cs) maps that action to the read capability, so it can already open the consent prompt. The generic permission message also incorrectly points users toward power control for a read failure. [The existing test](../../tests/PowerWidget.Tests/Program.cs) checks for no visible check button after a read error. Test permission and provider failures separately.

- [x] Widget change. When availability access is missing or revoked, show a persistent explanation such as “Allow Power to check which options are available on this PC.” Give **Allow access** initial focus. Bind it to the existing `check` action and use matching shortcut text. Follow [Now Playing](../../src/FirstPartyWidgets/MediaSessionsWidget/MediaSessionsWidget.cs) and [Performance Monitor](../../src/FirstPartyWidgets/PerformanceMonitorWidget/PerformanceMonitorWidget.cs). Reuse [WidgetPermissionAction](../../src/WidgetSdk/WidgetPermissionAction.cs) and the host's existing consent dialog. No new SDK or broker permission, automatic dialog on opening, or duplicate request path.
- [x] Handle missing, denied and revoked read access separately from a transient provider failure or a successful read with no supported actions. Show **Try again** for a failed availability check and accurate Windows availability text for unsupported options. Leave an explicit recovery route for mouse, keyboard and controller. Keep only the ordinary Refresh shortcut in the healthy state.
- [x] An access request must only check availability. Keep the optional control permission separate, requested on Sleep or confirmed Restart/Shut down as today. Never use a power command to test access. Preserve Cancel as the safe default in confirmations. On grant, refresh once and focus the first supported action. On denial, cancellation or unavailable approval, keep the recovery action reachable. Ignore stale completions after closing or switching widgets.
- [ ] Use a simulated provider and isolated permission store. Test first open, Y and pointer/keyboard activation, repeated clicks, cancel, deny, grant, revocation, unavailable hardware, delayed return, focus restoration and switching away. Assert zero sleep, restart and shutdown calls throughout recovery. Retain the existing confirmation and single-flight assertions. Apply the granted-view checks in section 3B to Power as well.

## 3B. Permission recovery across the catalogue

**Acceptance requirement — preserve each widget's existing design after grant.** Only change the blocked state of the feature that needs access. Reuse its existing error or empty state. Once granted, render the ordinary view through the same code path as an already authorized launch. Remove all recovery content, including its container, spacing and focus targets. No added success banner, badge, shortcut, disabled button or reserved space. An unused optional permission must leave a working screen untouched. Apply this to the overlay, pins, dock, flyouts and rail. Evaluate the separate Now Playing and drawing changes independently.

### Ownership and recovery rules

- [x] Widgets own the reason for access, the exact capability set and what to refresh. Reuse [the SDK permission service](../../src/WidgetSdk/Permissions.cs) and existing action mappings, including [WidgetPermissionAction](../../src/WidgetSdk/WidgetPermissionAction.cs) where already used. [Broker state](../../src/PlatformBroker/PermissionCapabilityDomain.cs) and [host prompt eligibility](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Permissions.cs) remain authoritative. This is primarily a widget adoption and wording issue. No new permission, protocol or global prompt mechanism is proposed.
- [ ] When a required read is blocked, offer an explicit, focusable action with a label that explains what it requests. Use the same action for mouse, keyboard and controller. Keep it reachable after cancellation or denial. Never prompt from passive refresh, subscription events, hidden surfaces or background startup. In contexts that cannot host consent, direct users to the open widget or Settings. Preserve existing eligible interactive pin behavior.
- [ ] Distinguish requestable access from an undeclared capability, unavailable broker, inactive widget, Windows privacy setting, service refusal, authentication failure or unsupported hardware. Offer **Try again** for transient failures. Do not infer missing access from an empty data set. Avoid new checks in the normal render or polling path.
- [ ] Restore the affected read and any interrupted subscription once. Revalidate widget lifetime, page, account and target after the prompt. Preserve existing explicit action confirmations. A recovery grant alone must never replay a write, start sharing or recording, launch an app, send a message or run a power command.

### Consumer audit and implementation scope

Source review of the 17 enabled packages and two built-ins listed in section 5. Eleven packages declare WidgetRail permissions, including Power in section 3A. The findings below are inferred from shipping code. Verify the actual denied and revoked paths using isolated fixtures before changing them.

| Widget | Evidence and planned work |
| --- | --- |
| Games & Apps | [Alert and retry](../../src/FirstPartyWidgets/GamesAppsWidget/GamesAppsPresentation.cs) say Retry or Try again. [The action](../../src/FirstPartyWidgets/GamesAppsWidget/GamesAppsWidget.Permissions.cs) already requests the current page's read access. Use **Allow library access** or **Allow running app access** with matching help and accessible names. Keep launch and registration separate. |
| Network Controls | [Recovery text](../../src/FirstPartyWidgets/NetworkControlsWidget/NetworkControlsPresentation.cs) assumes Wi-Fi. Match [the actual request](../../src/FirstPartyWidgets/NetworkControlsWidget/NetworkControlsWidget.Permissions.cs) for Wi-Fi, Bluetooth or network details. Verify the affected watch resumes. Retain Windows location guidance and separate pairing, radio and saved-network prompts. |
| Display Controls | [The failure view](../../samples/DisplayProfilesWidget/DisplayProfilesWidget.cs) points to Settings and reopening despite [in-widget read approval](../../samples/DisplayProfilesWidget/DisplayProfilesWidget.Permissions.cs). Offer **Allow display access** for a blocked read, including revocation with cached data. Preserve control requests and timed Keep/Revert without reapplying a mode. |
| Audio Mixer | [The main prompt](../../src/FirstPartyWidgets/AudioMixerWidget/AudioMixerPresentation.cs) already offers access. Check [revocation classification](../../src/FirstPartyWidgets/AudioMixerWidget/AudioMixerProviderSession.cs) and clarify device, microphone and spatial retries only when blocked. Use **Review mixer access** or **Review spatial access** to match the [existing grouped requests](../../src/FirstPartyWidgets/AudioMixerWidget/AudioMixerWidget.Permissions.cs). Preserve [grouping tests](../../tests/AudioMixerWidget.Tests/Program.cs), healthy controls and pending slider edits. |
| Capture Library | [The gallery](../../src/FirstPartyWidgets/CaptureLibraryWidget/CaptureLibraryWidget.Gallery.cs) offers capture and library access while [the action](../../src/FirstPartyWidgets/CaptureLibraryWidget/CaptureLibraryWidget.cs) requests only library read. Say **Allow library access**. Check revocation and recovery in gallery, sources, replay and settings. Keep capture, save, manage and linked deletion independently gated. |
| Performance Monitor | [Enable monitoring](../../src/FirstPartyWidgets/PerformanceMonitorWidget/PerformanceMonitorWidget.cs) already handles first access. Verify revocation reaches the same recovery path and restore one readings subscription if needed. Keep FPS elevation separate. |
| Now Playing | [Allow access](../../src/FirstPartyWidgets/MediaSessionsWidget/MediaSessionsWidget.cs) already covers denied reads. Separate undeclared access from requestable denial and verify lost subscriptions with a cached session. Preserve playback control consent on the selected action. |
| Playnite Library | [Window selection](../../samples/PlayniteLibraryWidget/PlayniteLibraryWidget.GameWindows.cs) requests undecided access and otherwise directs previously denied users to permissions. Offer explicit **Allow window switching** on a blocked manual request. Check the same game run is still active. Keep automatic matching silent and retain existing capture and Discord activity controls. |
| Game Help and Discord | [Game Help](../../samples/GameHelpWidget/GameHelpWidget.Permissions.cs) and [Discord sharing](../../samples/DiscordWebViewWidget/DiscordWebViewWidget.Sharing.cs) already request access on user intent. Verify retry after cancel or denial at the affected action. Correct misleading Settings guidance only where reproduced. Preserve source choice, text-only workflows, web consent and account boundaries. |
| Spotify | [HTTP 403](../../samples/SpotifyWidget/Backend/SpotifyResponseParser.cs) maps through [refresh policy](../../samples/SpotifyWidget/SpotifyRefreshFailurePolicy.cs) to [instructions to grant undeclared permissions](../../samples/SpotifyWidget/SpotifyWidget.Presentation.cs). Use the existing account-specific refusal wording. Keep scope and expired authorization recovery separate. No WidgetRail permission prompt. |
| Browser, Controller Mapper, MapGenie, YouTube Music and YouTube Video | No declared WidgetRail capability requests. Keep site consent, provider sign-in and Exclusive control separate. No permission UI changes. |
| Settings and Catalogue | Host-owned approval and management surfaces. Verify external grant and revocation through Settings. Preserve installation, publisher and full-access decisions. |

Also checked the non-installed Twitch and both Path of Exile package declarations, plus [controller templates](../../templates/ControllerWidget). None needs this recovery change. [SDK Gallery](../../samples/SdkGalleryWidget/SdkGalleryWidget.Modern.cs) already demonstrates an explicit request. Keep the example separate from production coverage.

### Verification before accepting each change

- [ ] Record the pre-change, already-granted view with deterministic data. Compare it with an already-granted launch, direct grant, grant through Settings, reopen and revoke then regrant. Match screenshots, element bounds, content height, focus order, accessible names, shortcuts and scroll behavior at the same size, scale, theme and input mode. Freeze live data and animation for comparisons. Reject any permission-related visual difference after grant.
- [ ] Test first use, repeated activation, partial grants, cancellation, denial, revocation while visible or hidden, provider errors, unsupported capabilities and delayed completion after navigation or worker stop. Assert exact capability sets, one prompt per explicit attempt, no automatic retry loop, no duplicate watches and no unrelated side effects.
- [ ] Exercise native mouse, keyboard and controller activation and focus return in the open widget. Check modal dismissal, interactive and click-through pins, small pins without room for approval, dock shortcuts and flyouts where supported. Keep permissions and side effects isolated from the user's profile. Record results per affected widget and document any unverified live paths.

## 4. Ship a bounded native drawing API

Extend the [native drawing design](native-drawing-plan.md) with an initial public scope. This is a rendering feature independent of Native AOT. It must work with managed and native workers. The API is declarative. No new entitlement, arbitrary code, graphics handles, shaders or worker frame callbacks. A drawing cannot receive focus, dispatch input, create windows or fetch media. Put it inside existing controls when an action is needed.

### Author contract and compatibility

- [x] Inventory [line graphs](../../src/WidgetProtocol/LineGraph.cs), SVG artwork, existing native paths, [motion policy](../../src/OverlayFrontend.WinUI/Motion/WidgetMotionPolicy.cs), resource lifetimes, grids and [rail fragments](../../src/WidgetProtocol/RailIcon.cs). Write down what each pilot cannot do cleanly today. Prefer extending a supported primitive if it already covers the need.
- [x] Prototype one passive drawing element with an explicit positive view box, uniform fit, alignment, clip and a flat ordered layer list. Each layer has a stable ID. Start with circles/ellipses, rounded rectangles and paths made of moves, lines, cubic curves and close. Add a bounded arc for progress or gauges if a real pilot needs it. Use theme paint tokens, stroke width, opacity and limited transforms. No text rendering, raw SVG strings, arbitrary style expressions, external resources or nested scene graphs. Put accessible labels or alternate text on the owning control. Decorative layers stay out of automation.
- [x] Authoring examples to design against are a ring located in the controller SVG's coordinate space, a chart with two line paths and a threshold band, and a pair of gently moving traces below a track title. Widget authors provide positions, samples and semantic state. They should not manage timers, DPI conversion, interpolation of every frame or a second visual tree for a new renderer.
- [x] Introduce typed protocol records and a stable SDK builder following the existing LineGraphElement pattern. Specify defaults, coordinate mapping, path winding, open/closed segments, treatment of clipping, stroke scaling and transforms. Require a minimum supported protocol/feature path. For older hosts, emit the existing compatible element before serialization when supported, or enforce a minimum host version at installation. Never send an unknown node on the assumption a receiver will ignore it.
- [ ] Validate full snapshots and incremental updates identically. Include [snapshot JSON](../../src/WidgetProtocol/SnapshotJson.cs), rail converters and allowlists, [snapshot validator](../../src/WidgetProtocol/ViewSnapshotValidator.cs), [update validation](../../src/WidgetProtocol/PresentationUpdateValidator.cs), [diff generation](../../src/WidgetSdk/WidgetPresentationDiff.cs), AOT JSON roots, CLI, SDK API baseline, conformance and documentation. Reject duplicate IDs, invalid command order, unbounded arrays, unknown enums, non-finite values, extreme coordinates, huge transforms and invalid paint tokens before native allocation. Keep the last valid presentation on rejection.
- [ ] Proposed starting budgets for measurement are 16 layers and 512 segments per ordinary drawing, 6 layers and 128 segments per rail drawing. Also cap the aggregate across drawings, rendered pixels, wire size and update frequency. Tune from real fixtures. Respect the existing rail limits of 32 KiB, 10 nodes per variant, 14 combined and depth 4. Count all variants and all layers. Exercise worst-case concurrent pins and visible tiles rather than validating each item in isolation.

### Renderer and lifetime

- [x] Start with WinUI geometry and Composition transforms. Compare the same scene against [WidgetLineGraph](../../src/OverlayFrontend.WinUI/Presentation/WidgetLineGraph.cs) and the grid marker before considering a new dependency. Only evaluate Win2D if measured shape complexity or rendering quality warrants it. Document device recreation and trimmed deployment costs.
- [ ] Retain geometry on the owning presentation by surface generation and layer identity. Reuse it for changes to paint, opacity, position or progress. Patch changed layers, release removed layers, and compare with whole-scene replacement for small scenes. Respect theme changes, high contrast, scale, weak lifetimes, renderer teardown and device recovery. No global cache of widget data.
- [ ] Host clocks own animation. Reuse WRSS motion timing and reduced-motion policy. First support transform and opacity animation plus bounded interpolation of numeric values. No arbitrary path morphing or per-frame messages. Use real sample updates for data changes. Show a stable final shape when motion is disabled. Do not imply simulated audio is measured sound.
- [ ] Visibility means the exact presentation is visible. Pause hidden variants, collapsed groups, offscreen tiles and closed flyouts. A visible pin may animate independently. Share data demand across simultaneous presentations. On dock handoff do not duplicate subscriptions, restart phase or paint an old generation. Stop all animation and release references on removal, worker death, profile change and disposal.

## 5. Drawing decisions for the installed catalogue

### Scope and order

This review used the development candidate's selected package manifests and execution modes, matched against the current source. It covers 17 enabled installations plus two built-in surfaces. The signed catalogue had the same 17 IDs, with different builds for some packages. No separate user web apps were registered. The candidates below are design judgments from available data and code, not measured wins. Recheck the inventory before implementation. A package's support for pinning or tray actions does not automatically justify adding a live tile.

For preview.50, prioritize the six migrations below. First prove coordinates and data updates with the mapper and monitor. Then test the display topology and Playnite history, followed by the shared music implementation. The four evaluations have explicit stopping conditions. Keep the nine remaining surfaces on existing controls unless new evidence changes these decisions.

### Six proposed migrations

| Installed widget | Current source and data | Proposed visual, motion and acceptance test |
| --- | --- | --- |
| **Controller Mapper** | [Marker](../../src/FirstPartyWidgets/ControllerMapperWidget/ControllerMapperWidget.View.cs) builds a three-by-three grid around a marker in a 600 × 360 drawing. Xbox and PlayStation coordinates already exist. | Draw a circle around a face button, a rounded shoulder outline or an individual D-pad direction. Ease briefly into the selected control, interrupt cleanly when focus changes and snap under reduced motion. Compare every supported input on both SVG diagrams. Preserve the image, focus, press-to-remap and accessible rows. No new stick polling or speculative travel animation. |
| **Performance Monitor** | [Widget](../../src/FirstPartyWidgets/PerformanceMonitorWidget/PerformanceMonitorWidget.cs) uses native line graphs in the page, pin and compact, wide and tall tiles. There are existing CPU and GPU histories. | Start on the tall dock card with aligned time windows, a subtle area under each trace, latest point and fixed numeric labels. Offer a shared 0–100% plot with distinguishable traces only if easier to read. Preserve gaps, real sample times and readable scales. Never mix FPS, temperature and percentages on one scale. Compare equal sample rates with the existing renderer, especially while dragging a pin. Keep simple sparklines on very small surfaces. |
| **Display Controls** | [MonitorStrip](../../samples/DisplayProfilesWidget/DisplayProfilesWidget.cs) sorts up to four displays into a row of icons. [Profile data](../../src/WidgetSdk/DisplayProfiles.cs) already includes X/Y, dimensions, orientation and primary status. | Replace that row in current setup and saved profile cards with a true mini-map. Compute a union after subtracting the minimum X/Y, scale uniformly, show the primary border and identify overlap or mirrored displays. Fit every supported display or show an explicit overflow count. This must distinguish side-by-side, stacked, offset, portrait, ultrawide and duplicate arrangements without opening the profile. Keep names, mode, availability, apply, confirmation and rollback native. Static diagrams first. No display changes during automated tests. |
| **Playnite Library** | [Session history](../../samples/PlayniteLibraryWidget/PlayniteSessionHistory.cs) already derives start, end, local day, duplicate occurrence and timestamped achievement/capture highlights. [Achievement progress](../../samples/PlayniteLibraryWidget/PlayniteLibraryWidget.Progress.cs) has real counts. | Draw a session-length strip under the selected session with distinct achievement ticks and capture marks. Merge colliding marks at small widths. Keep the expanded event list as the interactive and accessible equivalent. Only draw trustworthy timed events. Test missing dates, duplicate sessions, zero durations, time zone changes and long histories. A second candidate is an achievement ring in the summary or progress pin. Never reveal hidden achievements or allocate one animated scene per poster. Leave the full-bleed playing card intact. |
| **YouTube Music** | [PlaybackRailIcon](../../samples/Shared/PlaybackRailIcon.cs) layers repeating graphs. The player can supply audio analysis in supported sessions. | Draw two clipped curves in the existing wide/tall title region. Use smoothed, bounded analysis values when available. Preserve the artwork, artist where it fits and transport row. Stop with pause, hide, teardown or loss of analysis demand. Compare silence, onset, buffering, track changes and the existing fallback. Never open a second audio source. |
| **Spotify** | Uses the same [music presentation](../../samples/Shared/PlaybackRailIcon.cs), including remote playback. No equivalent audio samples are established. | Reuse that renderer with a slower, decorative moving ribbon driven by confirmed playback. Stop on pause, retain identity and resume without restarting layout. Do not claim beat matching. Test local and remote playback, pause/resume, session transfer, account change and simultaneous dock/rail visibility. Keep the WRSS implementation if the new version is less legible or more expensive. |

### Four targeted evaluations

| Widget | Worth testing now | Stopping condition |
| --- | --- | --- |
| **Discord** | [Participants](../../samples/DiscordWebViewWidget/DiscordWebViewWidget.Navigation.cs) and [voice rows](../../samples/DiscordWebViewWidget/DiscordWebViewWidget.Views.cs) already receive speaking, mute and deafen flags. Try a short outline transition when a participant begins speaking, then hold it steady. [Connection details](../../samples/DiscordWebViewWidget/DiscordWebViewWidget.ConnectionDetails.cs) already has ping samples. A missing-sample-aware latency plot is optional. | No amplitude inference from a Boolean. Mute and deafen take precedence. Preserve the [call tile](../../samples/DiscordWebViewWidget/DiscordWebViewWidget.Rail.cs) policy that speaking changes do not republish it. If a styled border does the same job, keep it. |
| **Capture Library** | [Replay status](../../src/FirstPartyWidgets/CaptureLibraryWidget/CaptureLibraryWidget.Replay.cs) already has buffered seconds, recording phase and saving state. Try a small buffer fill arc next to the existing seconds-ready text. Distinguish a paused buffer from a live recording. | The [host already draws the rail ring](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.Live.cs). Do not add another or obscure the trusted recording indicator. Share geometry only if useful. Keep [editing](../../src/FirstPartyWidgets/CaptureLibraryWidget/CaptureLibraryWidget.Editing.cs) and crop input host-owned. No waveform without actual samples. |
| **Network Controls** | [Connection and network rows](../../src/FirstPartyWidgets/NetworkControlsWidget/NetworkControlsPresentation.cs) receive Wi-Fi signal percentages. Try a small, static four-step signal icon beside the current connection and visible Wi-Fi results. Preserve the percentage and accessible description. | No animation on scans. Handle unknown signal, Ethernet and disconnected states separately. Use an existing glyph set if the same result is available. No invented throughput history. |
| **Now Playing** | After command and identity fixes, try a thin determinate progress arc on a compact tile with known duration. Use the same playback position and rate as the [existing tile](../../src/FirstPartyWidgets/MediaSessionsWidget/MediaSessionsWidget.Rail.cs). | Do not add a second timeline to a wide card. Omit for unknown duration. Freeze on pause and re-anchor on seek. No fake audio visualization. Drop the arc if it conflicts with status badges or existing progress. |

### Nine surfaces to keep on existing controls

| Widget | Reason and future trigger |
| --- | --- |
| **Audio Mixer** | [Session data](../../src/WidgetSdk/PlatformServices.cs) provides volume, mute and activity. [Mixer levels](../../src/FirstPartyWidgets/AudioMixerWidget/AudioMixerPresentation.cs) uses native sliders. A volume of 80% can accompany silence. Only consider peak hold after a separate, scoped meter feed exists with measured costs and visibility cancellation. |
| **YouTube Video** | [Player](../../samples/YouTubeWidget/YouTubeVideoWidget.cs) already provides native seek and volume sliders. Prioritize the dock resume fix. A short skip confirmation could use existing host motion. Avoid overlaying drawings on provider content or replacing pointer/keyboard controls. |
| **Games & Apps** | [Launcher](../../src/FirstPartyWidgets/GamesAppsWidget/GamesAppsPresentation.cs) is about search, artwork, launch and status. Keep native rows and badges. Revisit when a trustworthy usage history exists. |
| **Power** | [Power actions](../../src/FirstPartyWidgets/PowerWidget/PowerWidget.cs) have themed SVGs and explicit confirmation. Address permission recovery in section 3A using native controls. Never imply a shutdown timer or show a progress animation that resembles a commitment to act. |
| **Browser** | [Web browser](../../samples/BrowserWidget/BrowserWidget.cs) owns page interaction. A focus or loading affordance belongs to browser chrome. Avoid a second drawing surface over web content. |
| **MapGenie** | [Web map](../../samples/MapGenieWidget/MapGenie.cs) has no verified map-coordinate transform in the widget. A drawn waypoint would drift with pan and zoom. Revisit with supported map coordinates, not DOM inspection. |
| **Game Help** | [Review and send](../../samples/GameHelpWidget/GameHelpWidget.Presentation.cs) uses native capture previews. An annotation tool would need coordinate mapping, input, undo and explicit exported-image consent. Keep it outside this passive API. |
| **Settings** | [Update progress](../../src/FirstPartyWidgets/SettingsWidget/SettingsWidget.AppUpdates.cs) already has native accessibility and real download data. If a settings preview needs a diagram, reuse the corresponding component instead of drawing a second approximation. |
| **Catalogue** | [Marketplace](../../src/FirstPartyWidgets/MarketplaceWidget/MarketplaceWidget.cs) already presents screenshots, artwork, download progress and trust decisions. Preserve standard controls and approval cues. Do not add a new drawing dependency to install or recovery flows. |

### Shared proof and review

Use one coordinate transform for the display mini-map and controller, a shared path implementation for history and charts, and one host motion policy for music and speaking indicators. Use the existing clock and progress path when sufficient. Keep account, source, selection and data semantics inside each widget. The host's replay signal, radial menu and native focus cues retain their authority. Include the SDK Gallery and one third-party-style sample in compatibility tests even though they are not installed. Twitch and both Path of Building companions are outside the installed set. Check their existing packages for compatibility without scheduling visual changes.

Review before/after screenshots at 100%, 150% and 200% scale, narrow and wide layouts, light/dark/high contrast, reduced motion, compact/wide/tall variants and both rail edges. Check clipping, softness, flashing, labels, hit targets, dense collections and layout movement in recordings. Use the WinUI and Impeccable reviews during the later design pass.

### Acceptance and performance

**Investigate performance per use case before deferring a migration.** A slow first prototype is a reason to profile it. A dense, changing music curve and a static controller highlight have different costs. Keep proven uses independent. An unfinished investigation is open work, never evidence of a WinUI limit.

- [ ] Establish equivalent scenes, input rates, visible pixel sizes, DPI, builds and refresh rates. Compare the current control and proposed renderer at rest, under ordinary updates, during transitions and at the supported worst case. Separate first-use costs from sustained frame costs. Use repeated runs and account for run-to-run variance.
- [ ] Attribute stalls with traces. Isolate worker publication and IPC, host validation and diffing, UI-thread layout and allocation, geometry construction, Composition and GPU work. Compare static, transform-only and changing-path scenes. Check single and concurrent instances. Reproduce the suspected bottleneck in a minimal scene when attribution is uncertain.
- [ ] Fix avoidable costs in the affected path and remeasure. Check for full-tree rebuilds, needless measure passes, redundant invalidation, per-frame allocations, duplicated clocks, overdraw and offscreen work. Reuse stable geometry, update only changed layers, animate transforms on the compositor where possible and bound trace detail to visible resolution without losing meaningful peaks or gaps. Compare an appropriate alternative renderer if a measured bottleneck remains. Preserve correctness, quality, accessibility and lifecycle guarantees.
- [ ] For each use retained, simplified or deferred on performance grounds, record the workload, baseline, trace evidence, fixes tried, before/after numbers and remaining limiting cost. Explain the user-visible tradeoff and why further mitigation would harm accuracy, quality or resource use. Narrow any limit to the failing scene or density. Never generalize one result to all widgets. If investigation time runs out, preserve the working control and document the next test.

- [ ] Compare 60 Hz and a higher refresh rate where available. Record median and p95 frame intervals, stalls, CPU, GPU, private memory, allocation rate, per-update bytes and first paint for each pilot. Use matched fixtures and repeat runs. Investigate repeatable regressions before enabling a migration. Report raw results and limits. Do not assume native drawing is faster.
- [ ] Hold each animated surface visible for a minute, hide it for a minute, then repeat at least 50 open/close and worker-restart cycles. Prove zero drawing ticks and drawing-only IPC once hidden, no sustained idle GPU work attributable to the feature, no monotonic retained resource growth, no resurrected sessions and no focus changes. Confirm still-visible pins continue correctly.
- [ ] Test partial and full updates, resize during animation, monitor/DPI changes, device loss, fallback, disabled motion, high contrast, disposal during pending work and malicious content. Check exact clipping and hit testing against existing controls. Verify tooltips and screen-reader values stay available. Keep the older appearance when a pilot fails or adds complexity without enough benefit.

## 6. Combined checks and release handoff

- [x] Run affected suites for SDK, protocol parity, workers, broker permissions, all section 3A–3B consumers, Windows media provider, Media Sessions, controller tools, Performance Monitor, music widgets, presentation, styling, WinUI shell, CLI, catalogue, conformance, documentation and every migrated consumer. Test the trimmed .NET 10 host, managed reference workers and warning-clean Native AOT builds. Do not count a simulated test as live player coverage.
- [ ] Exercise top and bottom rail, two monitors, mixer panel open, two generic sessions, browser playing, video pin on the other display, switch from mouse to controller and back, collapse to desktop dock, pause, resume and return. Verify one action per press, no automatic pin management, no cross-session control, stable art and no hidden animation. Include a dropped provider, rapid switches, account change, stale command and stopped worker.
- [x] Keep fixtures isolated. Coordinate any foreground tests, real playback or hardware checks separately when needed. Continue independent work when unavailable. Report remaining live checks rather than claiming a pass.
- [ ] Before signing, review SDK compatibility and package versions, update user/developer docs and release notes, and freeze the accepted commit. Regenerate the exact staged binaries, then follow the [release checklist](release-checklist.md) for signed packages, both editions, upgrade tests, hashes and publication approval. Never reuse earlier preview.50 installers or signatures for changed bytes.

### Completion record for the implementation run

For each workstream, report **reproduced / inferred**, **owner**, **change**, **tests and results**, **what was retained or deferred and why**, and **remaining live checks**. If evidence supports keeping existing behavior, document the decision and proceed to the next independent item. The goal is a stable preview.50 with useful drawing support. Track unfinished migrations separately from measured performance limitations so verified fixes can proceed.

## Native media and drawing follow-up for preview.50

- [x] Consolidate Now Playing and recheck the current directional media offer during dock visibility. See [selection and lifecycle results](preview-50-progress.md#now-playing-selection-and-the-desktop-dock).
- [x] Keep one Windows transport on the native decoder. Test play, pause, metadata, the hidden state, transfers, replacement and teardown using only identified fixture sessions. Inspect browser publication separately. Avoid synthetic key input.
- [x] Make the player transport configurable per view. Use normal WRSS parts and native input. Bind buttons, volume, time and progress to the local player with no timer in the worker. Validate pin scope, stale actions and malformed inputs. Exercise the Media Player sample in the actual shell.
- [x] Support uniform, fill, crop and original-size drawings with optional constant-width strokes. Keep the visible surface bounded. Measure repeated geometry, large scenes, scrolling, animation, pin equivalents and memory. Test rejected and near-limit scenes. Adjust budgets and adoption based on those measurements.
- [x] Run protocol parity, SDK compatibility, package, worker, layout, broker and native lifecycle checks. Record outcomes, hardware gaps and decisions here and in [player](native-player-progress.md) and [drawing](preview-50-drawing-progress.md) reports.

| Consumers | Scope |
| --- | --- |
| Media Player | Persistent decoder, custom main audio controls, compact pin, themed video and Windows metadata |
| Now Playing | Windows reader and widget selector. Already receives scoped dock demand |
| YouTube, YouTube Music, Spotify | Preserve provider playback and remote routing. No extra Windows publisher |
| Discord, Capture Library, Playnite, Game Help, Catalogue, SDK Gallery media | Existing voice, galleries, previews and animations have no opt-in |
| Performance Monitor, Display Controls, Controller Mapper, Playnite, SDK Gallery, Media Player art | Responsive Performance Monitor plots and unchanged uniform-fit artwork. Widget regression suites passed |
| Network Controls | All 128 scan results retain accessible signal percentages. Native traversal and deferred rendering passed |
| Remaining widgets and templates | No persistent player or hand-drawn playback transport. Preserve current behavior and protocol versions |

The [native player results](native-player-progress.md#results) cover the
isolated signed-out reference sample and Windows transport checks.
[Drawing evidence](preview-50-drawing-progress.md#protocol-158-follow-up)
records the rejected sharing approach, measurements and selected limits.
The host and SDK checks include 208 SDK cases, 17 public API compatibility
tests, 400 presentation session cases, 467 shell tests, native header parity,
controller traversal and package validation. The widget and provider suites
cover Controller Mapper, Display Controls, Network Controls, Performance Monitor,
SDK Gallery, Playnite, YouTube, Windows Media and Now Playing. The real-bridge
dock check passed with both grant and denial and simulated session events.
Live YouTube account playback and hardware media keys were outside this run.
No installed profile changes or publication are part of these checks.

## Review since the development candidate

Compared source checksums from the development build's portable symbols for
the WinUI frontend, bridge, bridge contracts, protocol and SDK. Also reviewed
new files and the widget sources changed since staging. The working tree
contains earlier preview work, so the Git diff alone overstates this review.

| Severity | Reproduced behavior and owner | Correction and coverage |
| --- | --- | --- |
| Error | [Presenter entry](../../src/OverlayFrontend.WinUI/Presentation/WidgetViewPresenter.cs#L78) allowed a ready media pin to accept X before native focus arrived. Both video and audio timed out at first pause in separate runs. | Reuse normal focus restoration immediately when an interactive, loaded persistent media pin has no focus. Retain queued layout recovery. The new pin-entry check asserts focus before sending the first button without a delay. |
| Error | [Persistent viewport retirement](../../src/OverlayFrontend.WinUI/Media/MediaPlayerView.Persistent.cs#L59) dropped the callback on decoder failure. Play, mute, timeline and volume remained enabled. | [Native controls](../../src/OverlayFrontend.WinUI/Presentation/WidgetViewPresenter.NativeControls.cs#L32) follow readiness. The native fixture injects decoder failure, checks all four controls, retries and changes source. |
| Warning | [Snapshot validation](../../src/WidgetProtocol/ViewSnapshotValidator.cs#L422) accepted a transport targeting another input scope. The host could never bind it. | Validate the resolved viewport, surface, fragment and input scope. Media Player contract tests reject a foreign scope and accept co-located nested controls. |
| Warning | [Drawing visibility](../../src/OverlayFrontend.WinUI/Presentation/WidgetDrawing.cs#L101) kept native slider paint suppressed after all waveform layers collapsed. | Only visible, measured drawings observe the slider. The music fixtures collapse and restore the art independently of the control. |

Media Player is the persistent player consumer. Spotify and standalone
YouTube Music are the two drawn slider consumers. Their pins and dock flyouts
use the same [seek component](../../samples/Shared/PlaybackScrubber.cs) with
shorter paths. Repeating both full paths across Spotify's two pin definitions
exceeded its existing 100 KB history fixture limit. The compact paths keep both
bands and the existing test budget. Each widget stores a separate switch in
private state. Turning it off only affects pins and flyouts. Now Playing and
YouTube Video use separate command paths. The
remaining samples, first-party widgets and templates have no matching
binding. Preserve their input and playback policies.

Two isolated native runs with `--native-player-pin-entry` exercised twelve
immediate interactive handoffs. One run also used `--native-player-system`.
Both passed failure recovery and stopped with zero resident players. The
media theme run passed 495 checks, animated fixtures passed 177 and native
sliders passed 121. The dock workflow used the real bridge with simulated
provider events and tested both granted and denied access. No hardware
controller, physical media key or signed-in streaming account was required
for these runs.

## Development build follow-up

- **Fixed and reproduced in the trimmed frontend.** The managed bridge sent
  named enum values that the reflection-disabled reader could not deserialize.
  The failure appeared at `drawing.stretch` on Spotify and YouTube Music and
  `mediaChrome.layout` on the reference Media Player. The [shared converter list](../../src/WidgetProtocol/ProtocolEnumConverters.cs)
  now covers drawing stretch, layout, control visibility, video fit, media role
  and player operation. [Contract parity](../../tests/WidgetProtocol.ContractParity.Tests/Program.cs)
  compares the managed and closed converters for all public protocol enums.
  Both the rebuilt trimmed DLL and a native probe accepted six exported music
  player, compact pin and reference player snapshots. Repeat those reads with
  the final signed packages. Debug-only validation did not catch this failure.
- **Playnite tab hitch reproduced and narrowed.** The real game details modal
  rebuilt its grouped journal and session rows on each tab return. The work
  overlapped the slide even without a debugger. Day bands are grids and the
  only drawing here requires expanded timed highlights. A modal cache trial
  doubled the row applications from 13/31 to 26/62 as fresh data replaced
  cached rows. Rejected that trial and retained the existing cache policy.
- **Now Playing selector.** [The widget](../../src/FirstPartyWidgets/MediaSessionsWidget/MediaSessionsWidget.cs#L258)
  uses the SDK's scrollbar visibility option on the session strip, including
  the pin. A native overflow fixture moved focus across twelve players and
  back at widths of 360 and 580. The horizontal scroll range remains usable.

### Grouped list transitions

[The presenter](../../src/OverlayFrontend.WinUI/Presentation/WidgetViewPresenter.Transitions.cs)
uses the incoming section's existing completion signal. The data request
can run during motion. [Indexed rows](../../src/OverlayFrontend.WinUI/Collections/WidgetIndexedRows.cs)
release provider capacity before waiting, then check cancellation, ownership
and the lease again. The new vertical panel uses one viewport of cache.
An explicit directional link to an incoming list can use the existing pending
entry before Loaded. Geometry, visible-edge entry and viewport exits still
require layout. No widget timers, additional page retention or changes to
animation duration.

| Consumer | Coverage |
| --- | --- |
| Playnite game details Home and Sessions | Measured against a real library. Grouped vertical sections defer native publication. Inline headings without groups retain normal behavior. |
| Playnite home activity feed | Same rule on an animated destination change. No delay on initial load. Reviewed source and ran widget tests. The separate feed was not timed. |
| Capture Library, YouTube Music | Gallery pages and home grids keep normal publication. Widget tests passed. |
| Discord, Display Profiles, PoB, Spotify, Catalogue, Network, Power, Settings | Section or page transitions without matching grouped lists. No row delay. |
| Games & Apps, YouTube Video, SDK Gallery, templates and remaining widgets | No matching grouped transition. The directional entry rule only applies to explicit links into newly mounted indexed collections. |

The validation host accepts `--measure-playnite-tabs=<output>` with a
Playnite-only test configuration and a matching `WRAIL_MEASURE_TITLE` on
the home screen. Add `--measure-tab-input` for rapid bumper reversals,
D-pad entry, ten rows down and back, and modal exit. Add
`--measure-immediate-rows` to compare original publication and cache length
in the same binary. The probe opens game details and does not launch games.

Release validation, same x64 binary and library, original / deferred /
deferred / original, 12 tab changes per run. Each variant had 12 Home,
6 Sessions and 6 Information visits. The table shows medians. The gap is
the largest interval between successive UI-thread rendering callbacks
during motion on each visit. First row is measured from tab dispatch.

| Tab | Gap during slide (ms) | First row (ms) | Row applications | Observed slide span (ms) |
| --- | ---: | ---: | ---: | ---: |
| Home | 103 → 21 | 304 → 356 | 13 → 10 | 234 → 227 |
| Sessions | 66 → 38 | 326 → 419 | 31 → 11 | 267 → 237 |
| Information (control) | 49 → 43 | — | 0 → 0 | 236 → 235 |

No row application overlapped the slide in the two deferred runs. The
tradeoff is later first content. The median largest gap across the whole
switch was still 109 ms on Home and 106 ms on Sessions. These samples
measure UI scheduling, not GPU frame delivery. Timing runs excluded
builds and profilers. Windows reported an automation listener earlier
without evidence of an inspector querying the app. Recheck perceived
smoothness on release hardware.

Both early and mounted D-pad entry passed. Before the entry fix an immediate
press was dropped even with the original publication order. The native
indexed lifecycle and transition suites passed 77 and 49 checks. Managed
suites passed for Playnite, Now Playing, Capture Library, YouTube Music,
Spotify, YouTube Video, Games & Apps, Discord, Settings, first-party
conformance, SDK Gallery, the WinUI shell and presentation session.

## Walkthrough fixes and regression checks

The December 19 development walkthrough reproduced a controller profile read
failure and stalled or empty Catalogue pages. A reflection-disabled probe
failed before dispatch. Rebuilding the workers with the missing JSON metadata
restored the same screens in an isolated installation. No new permissions,
retry timers or worker runtime fallback were needed.

| Owner and source | Affected consumers and disposition | Evidence |
| --- | --- | --- |
| Worker runtime, `WorkerJsonContext.cs` and `tests/WidgetRuntime.Tests/NativeContractTests.cs` | Registered request and result types for both inline mapper operations, the Marketplace factory and the SDK loopback factory. The inventory now covers factory methods as well as properties and fields. Controller Mapper is the only shipping inline operation caller found. Other workers and templates need no migration. | Real native mapper profile and mouse picker, Catalogue Browse, Installed, widget details and Themes loaded. Loopback coverage is a metadata check only. |
| WinUI, `MediaPlayerView.Gallery.cs` and `MediaPlayerView.Images.cs` | Center the fullscreen image pager. Move keyboard focus from Fit to an enabled pager arrow before the toolbar is disabled during replacement. Catalogue screenshots and themes, Playnite galleries and Discord attachments share this path. Inline, zoomed pan, pad routing and fullscreen video retain their respective controls. | Reproduced lost reverse paging in Catalogue. Verified 1 → 2 → 1 → 2 on the ultrawide. Native gallery checks passed at default scale (65) and enlarged high contrast (70), including keyboard reversal and video transitions. No live Discord exercise. |
| WinUI, `WidgetTextEntryDialog.Suggestions.cs` | Empty autocomplete now says “No suggestions” for every provider. Spotify can return search results after empty local suggestions. Provider failure, pending and submission remain distinct. Entries without suggestions are unaffected. | 236 native text-entry checks with clipboard tests excluded. |
| Widget presentation | Network Controls supplies state-free switch text. Spotify uses Active device for a paused local target. Playnite labels five progress bars with the existing SDK overload, including `PlayniteLibraryWidget.AchievementHub.cs`. Other progress call sites already had labels. | Checked Wi-Fi and realized achievement rows using Windows accessibility data. Bluetooth was covered by widget tests only. No radio changes. |
| WinUI choices | `OverlayShellPage.ControllerBinding.cs` explains dragging by holding the mapped control. Mapper failure text names Retry. `OverlayShellPage.DesktopAppearance.cs` clarifies idle icons and independent extra controls. | Mouse hint verified in the picker. Filtering choices by current inactivity was rejected because a later live publication remains possible. |
| Now Playing, `MediaSessionsWidget.cs` | Use WidgetRail for the frontend and duration where available to distinguish generic sources. Keep stable player identifiers, selection and control targets. | Generic browser duration verified live. The provider and widget tests cover selection and identity. |

### Duplicate Spotify entry

The local Spotify player and a generic Windows session followed the same two
seeks and disappeared together. The generic player lacked skip actions.
`samples/SpotifyWidget/web/player.html` already requests no browser media
session from the playback SDK. The authenticated player directory and
`WindowsMediaNativeAdapter.cs` have no shared per-player token. Windows exposes
an [application identifier](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssession.sourceappusermodelid)
that can cover multiple WebView players. Metadata, position and lifetime
correlation are insufficient to merge entries or route commands. Keep the
sessions separate until ownership can be verified. A generic entry may still
be selected by Follow Windows. Do not disable media integration globally.

Development coverage excludes physical controller capture, signed upgrades,
live catalogue updates and screen reader speech. The new worker metadata
must ship in rebuilt packages. A host-only update cannot retrofit a compiled
Native AOT worker.
