# WidgetRail dock and live icons

The [desktop dock](desktop-dock-plan.md) is an opt-in widget surface that can be revealed with the overlay closed. Windows application shortcuts are outside its scope.

## Targeted rail context menu

18 December 2026 · Local implementation

[TrayCommands](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayCommands.cs)
previously selected the target before showing the menu. Native input also
reproduced WinUI transferring focus on right-button release before the context
request. On dismissal this could preview the clicked widget. The rail now
guards that gesture in [Dock](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Dock.cs)
and [Tray](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Tray.cs).
The context menu captures the target independently of the visible selection.
The dedicated controller Commands menu and radial chooser retain their
selection-based navigation, shortcuts and shell commands.

[DesktopActions](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopActions.cs)
resolves current background offers for both surfaces. The rail admits only
published offers with a matching worker and session. Opening a menu cannot
prepare a worker, request permission or substitute a fallback. Recheck
the action, catalog identity and run before execution. Menu pin operations
are scoped to the target. No SDK or protocol change is needed.

| Consumers | Coverage |
| --- | --- |
| Discord | Native synthetic call exercised background Mute while Settings remained selected. |
| Spotify, YouTube Music, YouTube and Media Sessions | Existing playback or seek offers use the same route. Provider behavior reviewed in source only. |
| Capture Library | Commands requiring worker preparation or capture target selection stay on their dedicated routes. Global replay controls stay out of the context menu. |
| Audio Mixer, Settings, other widgets, examples and templates | Generic menu uses declared capabilities and current pin layouts. No widget changes. Native checks covered cold Mixer, explicit Open, dismissal and the warm pin menu. |
| Desktop dock, command menu and groups | Keep existing wake-on-invoke, global command and group workflows on their original paths. |

Native validation used `--validate-controller-tools` with `--study-dock`
and `--rail-context`. The isolated profile included the Discord voice fixture.
Both top and bottom rails passed 16 checks each, including stale Open,
Escape from widget focus, Back from rail focus, explicit Open, direct left
click, background voice control, pin, unpin and Start after Stop. The native
pointer trace reproduced a programmatic focus event on secondary release.
Grouped pointer and keyboard/simulated controller checks passed separately.
The test compared the scroll offset on the available ultrawide display.
It did not exercise a physical controller or a live music account.

## Coordinated live updates

18 December 2026 · Local implementation

The earlier speaker-only delay was rejected. The [SDK publisher](../../src/WidgetSdk/Activity.cs) previously allowed the status update to enter the delivery queue before the corresponding icon. The next delivery could be held for another 100 ms. The recording showed a brief speaker badge. Its exact division between browser audio, SDK delivery and decoding was not measured.

[WithActivity](../reference/widget-activity.md#publish-status-and-the-live-icon-together) commits a source and the widget-wide icon in the same aggregate. The protocol, broker, queue limits, source isolation, compatibility retries and worker ownership remain in use. A change to only the tall background flag now invalidates the SDK's cached icon. The [host](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.Artwork.cs) only holds fallback paint during an admitted load. Replacements inherit the first 180 ms deadline. A failed or denied load cannot suppress status indefinitely. Accessibility uses the current report immediately. Browser and native audio observed independently before a widget report can still produce a badge.

| Consumer | Decision and coverage |
| --- | --- |
| Spotify and YouTube Music standalone | Both migrated. Tested local playback, remote controls, background, buffering, paired clear and animation with the real widget layouts and fixture media. |
| Playnite, Discord and Media Sessions | Already publish one icon update through LiveRailTile. Background interest is a separate lifecycle contract. Tested game handoff, voice sizing and playback progress. |
| Performance Monitor | Standalone passive cards. Numeric changes retain graph width. No paired activity source. |
| Capture Library and Controller Mapper | Host-owned ring and profile caption remain immediate. Covered alongside music. |
| Templates, SDK examples and other widgets | No other split icon/status publisher found. Existing API remains supported. Added a non-music example. |

Native evidence under artifacts/top-rail/live-handoff includes 66 checks with YouTube Music at the top and 66 with Spotify at the bottom. These covered fast replacement, fallback, cancellation, tooltips, accessibility, pointer placement, text measurement, hidden and reduced motion, progress, layout changes and retirement. Two desktop handoff tests passed 12 checks each. Separate SDK tests exercise coalescing, duplicate suppression, invalid and oversized inputs, cancellation and older hosts. No real account or default-profile playback was changed during this verification.

## Original rail implementation

16 December 2026 · Local candidate · Implementation and validation

Make the rail easy to read from the couch and quick to use with a pointer. A player should be able to distinguish the open widget, the next target, and important activity without reading a menu. Preserve direct access to the widget, the existing controller shortcuts and the radial chooser.

## Proposed visual direction

[Open the interactive study](reference/rail-v1/dock.html) · [Rest](reference/rail-v1/rest.png) · [Pointer](reference/rail-v1/mouse.png) · [Controller](reference/rail-v1/key.png) · [Tools group](reference/rail-v1/group.png)

![Spotify focused on the rail with a dashboard guide, live icons, a Tools group and a compact system section](reference/rail-v1/key.png)

The study shows the bottom of the overlay with a sample landscape and fictional activity. It changes local visual state only. Move the pointer, use Left/Right and Enter, or select an example. Escape returns from the group or clears focus in the study. The browser model does not operate widgets, implement real controller input, change preferences or validate native behavior. The landscape is scenery for contrast testing. Wallpaper support is outside this plan.

- **One floating surface.** Use a theme-tinted translucent material, restrained rim light, rounded corners and one soft shadow. Keep the rail legible on bright games and complex artwork. Use solid system colors when necessary. Preserve center, bottom-left and bottom-right placement.
- **One visual hierarchy.** A short accent line marks the selected widget. A contrasting outline and lift mark controller or keyboard focus. A pointer lifts nearby icons and shows a short name without switching widgets. Activity occupies a reserved corner or the icon interior. Preserve each widget's recognizable shape and optically balance artwork, SVGs and glyph fallbacks.
- **One guide.** Keep the existing guide directly above the dock. Show the focused name beside the available dashboard commands when space permits. Derive buttons from the actual guide, including held Y, controller family and availability. Preserve required actions at compact widths. The pictured Spotify commands are an example. Never draw a second guide.
- **System section.** Visually separate widget icons from Manage pins, Quick actions, Notifications or Task Switcher, connection, battery and clock. Preserve actual status availability and all existing entry points. Reserve space for changing digits and badges. At narrow widths collapse optional status details before sacrificing interactive targets. Keep the system section still during magnification and scrolling.
- **Organization.** Use hairline dividers for loose groups. A named folder shows a compact mosaic and opens a small anchored chooser on explicit activation. The example Tools folder is illustrative. Existing users keep their order, with no automatic grouping.

**Out of scope** — interactive hover previews, hover playback, file dragging and file sharing through the dock. Keep the existing Share flow intact. The only drag operation here is rearranging rail items. A folder lists widgets and never shows widget content.

## Source assessment and ownership

These are findings from source inspection and the [existing screenshot](../images/overview-rail.png). They identify implementation risks. Measure the native baseline before changing behavior.

| Location | Risk or opportunity | Owner and proposed change |
| --- | --- | --- |
| [Shell layout](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.xaml) and [geometry](../../src/OverlayFrontend.WinUI/Shell/ProductionShellGeometry.cs) | The horizontal ListView, fixed bands, 60% capacity and overflow controls constrain lift and status space. Enlarged children may clip or displace content. | Host, medium. Retain native focus, scrolling and item containers. Size the dock against the actual safe area, reserve headroom inside the existing bands and test edge clipping first. |
| [Rail focus](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Tray.cs) and [item content](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.cs) | Moving hit targets can change hover ownership without user movement. Triggering selection on hover would also cause unwanted widget loads. | Host, medium to high. Magnify decorative children in composition. Derive position from resting slots. Preserve the selection version checks and existing input paths. |
| [Status projection](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.WidgetStatus.cs) and [badges](../../src/OverlayFrontend.WinUI/Shell/WidgetStatusBadges.cs) | Existing recording, local audio, remote playback, notifications, stopped and failed states could be obscured or duplicated. | Host, medium. Retain status priority, current authority checks, accessible descriptions and radial behavior. Give live content a bounded interior. |
| [Activity service](../../src/WidgetSdk/Activity.cs) and [presenter](../../src/OverlayFrontend.WinUI/Presentation/WidgetViewPresenter.cs) | State flags cannot describe artwork or a graph. A complete presenter per icon could multiply focus, navigation and resource work. | SDK, protocol, bridge and host, high. Add one optional decorative presentation. Reuse the existing element and WRSS rendering code. Measure the cost of a reduced presentation path before expanding it. |
| [Tray commands](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayCommands.cs) and [guide](../../src/OverlayFrontend.WinUI/Presentation/ControllerGuideModel.cs) | A parallel ordering model could break F2, Y, context commands, focus and saved positions. | Host and Settings, medium. Route pointer and controller rearrangement through the same ordering operation and persist by stable widget identity. |

References for the interaction study include [WinMac Dock's resting-coordinate lens](https://github.com/Asteski/WinMac-Dock/blob/59b682fc77679490c4cfcb38fdb091434ebd2d3d/src/WinMac.Dock.Core/MagnificationWave.cs), [its click stability checks](https://github.com/Asteski/WinMac-Dock/blob/59b682fc77679490c4cfcb38fdb091434ebd2d3d/src/WinMac.Dock/ClickStabilityChecks.cs), [Muelle](https://github.com/crafter-station/Muelle), [Crystal Dock](https://github.com/dangvd/crystal-dock) and [WinDock](https://github.com/obrenoalvim/WinDock). Use original WidgetRail visuals and native behavior.

## Work sequence

### 1. Establish the baseline and dock styles

- [ ] Capture current mouse, keyboard and controller behavior with short, long and overflowing catalogues. Record show time, widget switch latency, frame times, CPU, private bytes and decoded artwork memory at idle, during rapid selection and while hidden.
- [x] Prototype **Floating** as the lead style. Offer **Minimal** and **Solid** through the same themeable layout. Expose icon size, spacing and magnification strength including Off. Preserve existing theme colors, animation speed, text scaling, transparency preference and high contrast. Keep the current appearance available for comparison.
- [ ] Size and space icons using their visible bounds. Establish active, focused, hover, pressed, disabled, stopped, busy, attention and reorder states. Avoid repeated bouncing or flashes. Guarantee contrast on an accent-colored tile, including the focus outline. Keep focus recognisable with motion disabled.
- [ ] Confirm the existing widget viewport, guide, status and pin controls stay stable. Prefer reducing magnification near constraints over shrinking a running widget or rebuilding the list. No general virtualized collection work.

### 2. Movement, input and overflow

- [x] Start with a maximum 1.4× icon, about 1.2× for the nearest neighbors and resting size beyond two slots. Interpolate continuously for mouse and animate to discrete targets for D-pad, stick and keyboard. Budget around 150–200 ms to settle. Tune using frame recordings. Keep pointer targets predictable at list ends and after removals. Freeze target identity on press.
- [ ] Coordinate a short dock entrance, moving selection marker, press compression, insertion and removal, activity start and stop, one-shot attention and reorder gap animations. Allow reversals without queuing stale animations. Stop visual clocks when hidden. Reduced motion uses an immediate clear selection.
- [ ] Scroll the rail horizontally with the wheel or trackpad over the dock. Preserve smooth momentum, immediate reversals, visible edge affordances and previous/next controls. Keep the focused item fully visible. Assess an optional centered-follow mode with explicit corner-layout tests. Avoid swallowing scrolling over the widget or changing the selected widget during free scrolling.
- [ ] Retain Left/Right previewing the actual widget, A or Up entering it, B and radial navigation, View, Menu, Y and hold actions, shortcut completion feedback, pointer click and right-click. Do not allow a stationary pointer to reclaim focus during controller movement. Verify the real guide wording against the actual B destination in each state.

### 3. Live icons using the SDK directly

Provide **one optional decorative WidgetElement tree** per widget instance. Start with composition of existing elements. Avoid a separate API for every type of icon. Keep automatic host indicators working for widgets without a custom presentation.

Authoring example. The Rail service is optional. Grid, Image, Text, Progress, Icon, LineGraph and WRSS already exist.

```csharp
var icon = UI.Grid("monitor.rail", [GridTrack.Star()], [GridTrack.Star()],
    UI.LineGraph("GPU usage", graph, "monitor.graph").Classes("rail-graph"),
    UI.Text($"{usage}%", "monitor.value").Classes("rail-value"));

await HostServices.Rail.SetIconAsync(icon, accessibleName: "GPU usage");
await HostServices.Rail.ClearIconAsync(); // When the data source retires
```

- [x] Use the SDK's declaration conversion, protocol validation, WRSS cascade, artwork resolver and native visual components. Restrict the tree to supported decorative content, bounded containers and transforms. Reject actions, input scopes, links, editable fields, scroll views, virtualized items, embedded players, browser surfaces and host effects. Keep one accessible native selection target. Preserve the base widget name and announce meaningful status changes without speaking each sample.
- [ ] Publish separately from the main view. Reuse activity delivery and coalescing patterns. Validate capability/version support and current widget, instance, worker and publication identity. Validate again before displaying delayed artwork. Never expose an arbitrary path. Broker-approved artwork must remain valid independently of the main view. If that cannot be guaranteed, retain the ordinary icon.
- [ ] Set budgets for nodes, depth, bytes, decoded pixels, history samples and publish rate. Start small and profile with 20 and 40 entries. Render only visible icons. Decode artwork for maximum displayed scale and reuse cached assets. Coalesce updates and compute timed progress locally from position, duration, rate, pause and seek events. Use decorative playback motion without audio analysis. Add a general-purpose progress ring or timed progress feature only if ordinary controls cannot meet the need.
- [ ] Do not start or retain workers solely for icons. Clear obsolete contributions on worker replacement, suspension without fresh authority, sign-out, disabling, uninstallation, failure or expiry. Restore the manifest icon on unsupported hosts or invalid content. Never keep an old account's artwork. Do not recreate the main widget or request extra provider data for a dock update.
- [x] Offer global and per-widget live icon controls. Keep essential recording, failure and notification indicators host-owned. Use the existing radial presentation unless separately reviewed.

### 4. Arrangement and group behavior

- [ ] Allow pointer drag after a movement threshold, show a gap and edge auto-scroll, then commit once. Escape, lost capture, overlay close or a changed catalogue must safely cancel. Retain Y, F2 and menu reordering with equivalent actions for users without a mouse. Never treat a file drop as an ordering action.
- [x] Allow creation, naming, editing and removal of separators and one-level groups. Moving into and out of groups must work without dragging. Removing a group restores its members in place. Separators are skipped by focus. Preserve membership for disabled widgets and reconcile obsolete IDs without losing surviving neighbors. Keep groups separate from pinning and quick-action assignments.
- [x] On activation, open an anchored chooser, restore the last valid child or select the first, and return focus to the folder on Back. Selection of a child enters the existing widget path. Show the selected state on its parent. Keep every child reachable in the radial chooser using flattened order. Preserve notifications without double counting.
- [x] Evaluate a favorites section after testing long rails. Leave a recent-items section optional and off by default. Neither should silently reorder the player's main list or duplicate widget workers.

## Consumer matrix and decisions

| Consumers | Coverage and decision |
| --- | --- |
| All installed, bundled and web widgets, radial chooser and pins | Existing host styling and status path. Verify legacy manifest icons, web favicons, stopped widgets and fallback. No mandatory migration. |
| Spotify and YouTube Music | Pilot current art, brand mark, local versus remote activity and timed progress. Reuse player state. Verify pause, skip, volume zero, account changes and hidden playback. |
| Capture Library | Reuse host replay state. Show a recording dot and readiness ring only when supported. Verify warmup, save, stop and failure. |
| Performance Monitor | Pilot a small graph and legible value using existing samples only. Check stale readings after resume. Disable the graph when the provider is idle. |
| Playnite, Discord, Audio Mixer, Network Controls and Controller Mapper | Evaluate cover art, call or mute state, volume, signal and active-layout indicators respectively. Prefer existing events. Defer any design that would require additional polling, ambiguous ownership or sensitive content by default. |
| Calendar, weather and download examples | Possible SDK examples for date, temperature and progress. No new widgets required. |
| Settings, styles, templates, samples, SDK examples and tests | Add opt-in documentation, theme examples and compatibility tests. Check actual entry points under samples and src/FirstPartyWidgets before adopting shared changes. |

## Acceptance before rollout

1. Compare the native rail side by side with the study at 1080p, 1440p, 4K, ultrawide, 90–150% interface zoom, mixed monitor DPI, both corner positions, high contrast and reduced motion. Check very light and very dark scenes. Review screenshots and frame recordings for clipping, residual frames, label jitter and overlapping badges.
2. Verify mouse hover and click accuracy, touchpad and wheel reversal, D-pad repeat, controller reconnect, keyboard and mouse handoff, context menus, screen reader names, group Back, reorder cancellation, guide shortcuts, radial return and widget switching under load. Exercise first and last items. No offscreen focus or lost clicks.
3. Test rapid updates, late artwork, duplicate publications, worker retirement, sign-out, revoked access, themes, disabled icons, capture failures, stale groups, malformed trees and older packages. Compare both memory and frame times against the recorded baseline. No background work attributable to hidden decoration, extra worker starts, recurring network requests or unbounded growth.
4. If the presenter path regresses lifecycle or cost, keep static icons and the working navigation path. Record evidence and narrow the experiment. Review the candidate with the player before merging.

## Implementation checkpoint · 16 December

### Ownership and limits

- **Shell.** `OverlayShellPage.Dock.cs` magnifies decorative children based on stationary ListView coordinates. It keeps native input, ordering and focus. The theme supplies contrast and palette. Floating, Minimal and Solid share the same geometry. The system section stays outside the scroller. Settings → Appearance → Rail and dock → Customize and Commands → Rail and dock edit the same preference store. Per-widget static icons, dividers and group membership use stable IDs. The separate bounded preference file keeps host settings compatible. No drag file sharing or hover playback.
- **Organization.** The catalogue stays authoritative for workers, tray commands and radial order. A folder has one representative, aggregated status, up to four icons and an anchored native chooser. The host reuses the existing command menu and text editor for group management. Reordering uses the existing saved order. Favorites and recents deferred because explicit groups already keep frequent widgets reachable and automated duplication would displace user ordering.
- **Framework.** `WidgetRailService` publishes an optional, passive SDK element tree through activity. The implementation reuses WRSS, compact snapshot serialization and the passive fragment presenter. A prior full-tree encoding exceeded broker envelope limits in testing. Compact encoding passed the same unmodified size checks. See [authoring limits and examples](../reference/widget-activity.md#live-rail-icons). The budget is 10 nodes, four levels, 48 graph samples, 32 KiB and one already decoded HTTPS image. No traffic to load dock art. A disabled, unavailable or retired contribution falls back to the widget icon. Host recording, audio and notifications keep independent precedence. The radial chooser and pins do not instantiate live tiles.
- **Widget responsibility.** Spotify and standalone YouTube Music reuse existing playback observations. Their dock contributions are limited to active playback. A visible timer advances progress locally once per second, including after recycling a container. No audio analysis. Album artwork requires an exact matching decoded presentation and worker. When the matching page has never been displayed or was evicted, the manifest icon and badges remain. Performance Monitor uses the existing GPU history and retires it on deactivation. Capture Library requires no separate SDK report because the host matches the current replay session with its recording owner.
- **No forced migration.** Searched samples, first-party workers, examples and templates for activity, artwork, prompts and status. Settings adopted the host command. Generic installed widgets, web entries and existing notification sources retain host indicators. Playnite art and Discord call identity deferred for privacy. Mixer, Network Controls and Controller Mapper retain their package icons because one selected endpoint, foreground network or saved mapping could give a misleading global status. Calendar and weather have no required consumer. The public API baseline, SDK topic map, user instructions and SDK example are updated.

### Evidence

The reproducible validation path uses a separate shell profile and the Debug controller-tools fixture with `--study-dock --dock-options`. Outputs remain under the local ignored `artifacts/exclusive-qa` directory.

| Sample | First switch | Median of 17 warm switches | 95th percentile frame interval | Allocated | Private-byte delta | Process CPU |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| dock-baseline-a | 482 ms | 67 ms | 15 ms | 161 MiB | 51 MiB | 4328 ms |
| dock-live-5 | 463 ms | 67 ms | 17 ms | 160 MiB | 58 MiB | 4766 ms |

Single Debug runs, same widgets and dwell. The measurements include worker activation, layout and Settings rendering. They do not isolate the dock or establish an idle, GPU or memory regression. Compare additional controlled samples before rollout. The 20 and 40 item tests exercise layout and scrolling using synthetic descriptors. They do not launch 40 workers. The respective measured allocations of 15.4 MB and 18.1 MB include screenshot capture.

- The native harness exercised 18 switches, group open, Back, enter, ungroup, reorder and cancellation, opt-out, ring mount/removal, simulated pointer position, horizontal and vertical wheel reversal and both ends of the list. A failing progress probe originally retained an unloaded tile after reordering. Following current widget identity verified that progress advanced on the replacement, stopped on pause and retired on opt-out.
- Activity tests covered coalescing, a 500-update burst, media progress, an older broker rejecting the new field, invalid trees, independent badges, authentication, delayed retirement and worker replacement. A real isolated worker sent an icon across the authenticated broker. The presentation-session test checked style delivery and retirement. The native activity source was simulated.
- Automated passes include SDK 205, API compatibility 17, broker 116, bridge runtime 266, presentation session 393, shell 425, Settings 102, platform preferences 37, Performance Monitor 18, Spotify 92, standalone YouTube Music 45 and protocol parity. No installer, release, or default-profile change.
- **Manual coverage still open.** Hardware reconnect and touchpad gestures, dragging at the monitor edges, actual signed-in cover changes, all theme and mixed-DPI combinations, screen-reader output and a long idle trace. Native controller commands use simulated frames. Motion is concentrated on lift, press and selection. Additional animated status effects and entrance choreography are deferred to keep focus and activity readable. Unchecked design goals above remain rollout criteria.

### Focus visibility check

After scrolling and returning to the head of the list, the synthetic XAML bitmap did not include the expected focus ring. A trial forced keyboard focus after native traversal. That did not change the bitmap and was removed. The focused item's existing compositor decoration is separate from the XAML bitmap. In `dock-paint-1`, the final native check read **Keyboard** focus, a visible **custom outline** and the system outline disabled. The fixture verifies both controller destination and ring state after settling. Native focus traversal remains unchanged. Debug validation and the standard Release shell compiled with zero warnings or errors. The documentation contract checked 231 Markdown files.

### Mouse tracking and icon sharpness · 16 December

- **Host, reported mouse lag.** `OverlayShellPage.Dock.cs` was applying an 85 ms XAML transition to every pointer position and using the WinRT item collection for repeated index lookups. The cosine function already interpolates between slots. Apply it directly on horizontal mouse movement, use the existing managed rail projection, and skip unchanged transforms in `WidgetCatalogItemContent.cs`. Keep 165 ms discrete focus transitions and the motion preference. Pressed scale is relative to the hovered size. No new timers or hover worker requests.
- **Host, reproduced blur.** At 225% display scaling the old `NativePackageIconTintCache.cs` rendered 126 physical pixels, then capped the decoded surface at 56. Rasterize SVGs at the reserved physical size and let the bounded PNG supply the decoded dimensions. The new native check observed 126 × 126 decoded pixels. A trial scaling the tint sprite up and inversely transforming it left the image unchanged and was removed. Size glyph and original-color art for peak dock magnification with `WidgetPackageIconView.PeakPaintScale` and the existing `NativeArtworkDemand.TargetPixels` policy. No per-move decodes.
- **Coverage.** Every dock tile and group shares the host path. The tint fix also applies to in-widget masks, buttons, the radial chooser and Settings. Manifest and code checks covered Power, Marketplace, Performance Monitor, Capture Library, Display Profiles, Mixer, Games, Network, Playnite, Discord, Spotify, YouTube, YouTube Music, PoB and SDK Gallery. No widget, SDK, template or protocol changes needed. Ordinary images and notification artwork retain the default 1× envelope. Source-limited website favicons and already decoded album art can still be soft.
- **Tests.** Debug `--study-dock --lens-only`, `artifacts/exclusive-qa/lens-old` versus `lens-final`, 960 synthetic samples over five native tiles at 225% DPI. Managed transform update time fell from 113.4 to 5.7 ms in aggregate, 95th percentile per eight-sample burst from 1.341 to 0.075 ms, measured thread allocations from 306,600 to zero bytes. The P95 render interval was 8.42 ms in both. This measures handler cost, not physical pointer latency. The native checks covered exact tracking and press size at three slots, 92 package-icon cases, 18 switches, groups, selection, simulated controller handoff, and 20/40-item wheel reversal. All 426 shell tests passed. Standard Release and Debug validation builds passed. Native bitmap comparison is in `artifacts/exclusive-qa/dock-before-after.png`. Manual testing with a physical mouse over a live game remains open. The staged candidate is `artifacts/default-1216-dock/app-lens`.

### Adaptive dock and radial reveal · 16 December

The screenshots and source confirmed a shared clipping problem. `WidgetCatalogItemContent` put the badges inside the moving visual while the themed selector drew an unmoving focus box. The default 54-DIP badge area could reach 75.6 DIPs in a 64-DIP slot. The host now owns fixed hit targets, a stationary selection mark, a moving frame with a theme-derived focus stroke, the icon or live content, and independently positioned badges. `ProductionShellGeometry.ArrangeIcon` bounds the complete pose and reserves the bottom band. Pointer movement uses the continuous lens with no waiting transition. Keyboard and controller use the existing composition focus decoration with a subtle plate. The native list still owns focus, selection and reorder input.

| Consumer | Implementation and evidence |
| --- | --- |
| Bundled, installed, web and grouped widgets | Shared tray geometry and palette. High contrast retains system-color badges and static icons. The radial chooser keeps its own styling. `OverlayShellPage.Switching.cs` reveals the current rail representative only after committed entry from the wheel. Uses the same centering operation as keyboard focus, with no focus request back to the tray. |
| Capture Library and host replay | Theme red with a thin ring representing buffer readiness and a fixed recording dot on its edge. Existing recorder authority, host status priority and accessible descriptions retained. No new widget command. |
| Spotify and standalone YouTube Music | Both consume `samples/Shared/PlaybackRailIcon.cs`. Artwork spans both rows. The existing progress control overlays the bottom edge and the compact app mark remains visible. Only redundant local playback is suppressed when that worker reports active local audio and decoded artwork is present. Remote, failed, muted and fallback states keep their existing status paths. No package-ID special case or additional network request. |
| Performance Monitor and SDK examples | `WidgetViewPresenter.Layout.cs` preserves compact sizing for dock graphs instead of reapplying ordinary page chart dimensions. A native diagnostic found WinUI's progress indicator took its height from MinHeight and could be zero. Supply a small dock default, preserving authored values and normal page sizes. Other widgets, templates and SDK consumers require no migration. |

Validation in ignored `artifacts/exclusive-qa` folders `dock-tide-4` and `dock-poses-standard` passed with Tidepool and Mono Ink. The isolated tests use simulated content, controller frames and pointer positions in native controls. They checked replay and notification combinations (1 and 99+), live playback and fallback, GPU chart size, 18 switches per theme, 20/40-slot scrolling, reordering and cancellation, native focus, and radial activation of offscreen ordinary and grouped destinations. Synthetic playback and replay images deliberately reuse a fixture icon. In `dock-poses-speed`, 960 simulated positions cost 9.2 ms of handler time with zero measured thread allocations and an 8.50 ms P95 UI interval. This does not measure game or physical input latency. Shell 427, SDK 205, Spotify 92, YouTube Music 45 and Performance Monitor 18 checks passed. Debug validation and standard Release compiled cleanly. Physical input over gameplay and signed-in playback still need a manual check.

## Radial and icon continuity

The December 16 recording shows an empty widget strip at 3.20 seconds, followed by original-color icons and then tinted icons around 3.27–3.30. It does not establish the cause of every missing-font square. The relevant code paths are in the WinUI host. No widget, SDK or protocol changes are needed.

| Consumer | Finding and decision |
| --- | --- |
| Installed, first-party and web widgets in the rail | `OverlayShellPage.Radial.cs` hid the painted controls and `OverlayShellPage.WidgetStatus.cs` retired live content during radial. Keep the dock and live tiles visible. Retain input blocking and scope the WinUI disabled opacity override to this list. Keep the Quick actions slot in `OverlayShellPage.PinManagement.cs` so switching modes does not resize the rail. |
| Radial entries and folders | `RadialChooserView.cs` reuses a matching realized catalog icon through the existing prepared-image or tint lease. Each view owns its lifetime and rechecks generation and digest. No shared interactive controls, live covers, favicon transfer or larger cache. Offscreen and grouped entries without a matching source use ordinary loading. Native resize coverage found that `RevealDockSlot` used the previous viewport on commit. Use the assigned geometry for centering. |
| Playnite, Discord, Capture Library, Network Controls, Settings, SDK Gallery and other package-icon controls | `WidgetPackageIconView.cs` handles inline, button and select icons together. Reserve the semantic slot and allow 150 ms for normal controls before revealing a slow fallback. Keep true failures visible. Rail, local web icons, mosaics and radial package slots wait for the outcome. Recycled or disposed demand cannot reveal a stale glyph. |
| Semantic-only controller templates, controller fonts and plain text | Already immediate. No delay for glyphs without an asset and no changes to fonts. |
| Floating | `OverlayShellPage.Dock.cs` uses the existing desktop acrylic and removes the extra 34% surface wash. Honor Acrylic effects, reduced transparency, system support and high contrast. Solid, Minimal and non-dock materials keep their distinct appearance. |

Verification on December 16 used isolated native hosts with simulated controller input and live data. The first run showed dimmed icons and a width change. The next exposed a three-slot discrepancy in a grouped reveal after resize (expected center 1521, measured 1755). After corrections, `steady-rail-3` (Tidepool) and `steady-mono-3` (Mono Ink) preserved bounds and icon instances during radial, restored input, centered the group, and passed 18 switches per theme plus overflow, replay, playback, graph, reorder and focus checks. Both connected the native acrylic element and checked solid and disabled fallback. XAML captures verify layout and artwork, not the compositor's final desktop blur. `steady-icons-3` passed 97 checks including pending, late, failed and cached icons. Shell passed 427, documentation passed for 231 files, and both builds were clean. No live profile restart or physical controller test.

## Dock options review

| Scope | Finding and decision |
| --- | --- |
| All rail slots, including first-party, sample, SDK Gallery and template widgets | `OverlayShellPage.DockOptions.cs` forced 48 px on entry to Console and 40 px on exit even for a custom size. The only other variation was the corner radius in `OverlayShellPage.Dock.cs`. Consolidated into Floating and made appearance independent of size. `RailPreferences.cs` defaults centering to on. An explicit off value is still honored. No migration for unreleased settings. |
| Individual widgets, including Spotify, YouTube Music, Performance Monitor and Capture Library | The former app icon command in `OverlayShellPage.TrayCommands.cs` edited the existing live icon opt-out. Name the action and its widget scope. Explain the disabled control when the global setting is off. A group still collects badges with static artwork. |
| SDK, protocol, templates and activity publishers | No new API needed. `WidgetRailService.SetIconAsync` and `ClearIconAsync` remain the author surface. User settings are independent of publication. Replay uses host-owned readiness and markers. |

## Grouped radial focus and scrolling

- Reproduced in a native isolated profile with the two installed music packages and a Music group. In `music-group-before-full`, the active preview was `widgetrail.samples.ytmusic` while the radial selection was `widgetrail.samples.spotify`. `OverlayShellPage.Switching.cs` selected the group representative for the rail and then `OverlayShellPage.xaml.cs` restored native focus from that slot. The radial list is ungrouped, so this overwrote its choice. Restore from the radial selection while that menu owns input. Use the representative only for the rail.
- `OverlayShellPage.Dock.cs` previously used native animated offsets for centering and an immediate ListView reveal otherwise. Both modes now use the same ScrollViewer and reduced-motion policy. With centering off, clamp to the nearest offset that fully reveals the target slot. Keep the native fallback for missing layout. The fixture waits for ListView to apply its synthetic collection move and viewport resize before forcing a test starting offset.
- All grouped installed and bundled widgets, including SDK samples and template-generated widgets, use the same host path. There is no widget migration. A member preview, activation, widget-root Back and the reverse switch are covered separately from direct activation. Ordinary rail focus, wheel input, page changes, grouping commands, widget-owned Back and controller shortcuts retain their existing routes.

Validation passed in isolated native hosts. Both `music-radial-fixed3` (Spotify 0.3.99.2 and YouTube Music 0.3.55.2) and `tools-radial-fixed3` (Settings and Controller Mapper) exercised focus, A, Back, reversing, live icon overrides, reordering and 20/40-slot rails with simulated input. YouTube Music consumes the first Back for its own setup page on initial use. The test waits for that publication before root Back. The two runs observed 50 and 53 intermediate offsets with centering off and 46 and 47 with it on. `dock-group-reduced` observed zero in both modes as intended. These counts verify movement, not frame pacing. Platform Settings passed 37 tests, shell passed 427, documentation checked 231 Markdown files, and Debug and Release built cleanly. The default profile and running candidate were left alone.

## Pointer switching between group pickers

The 21:39 recording shows the Controls picker disappearing around 5.3 seconds, the menu guide persisting, then focus returning to Controls around 5.97 despite a click on WidgetRail. The native MenuFlyout consumed the dismissal click, and the Closed callback unconditionally requested keyboard focus for a still-valid anchor.

| Consumer | Host decision |
| --- | --- |
| All grouped widgets in samples, first-party packages, SDK examples, templates and user web apps | `OverlayShellPage.TrayCommands.cs` uses [WinUI flyout input pass-through](https://learn.microsoft.com/windows/apps/develop/ui/controls/dialogs-and-flyouts/flyouts) limited to the widget list for the member chooser. `OverlayShellPage.Dock.cs` remembers which picker a native press dismissed through release, capture loss, cancellation or drag. Same-tile clicks close once. Other tiles continue through the existing ItemClick path. |
| Controller guide | `OverlayShellPage.Guide.cs` uses the existing not-ready publication for the brief gap before release. The old hints remain visible but lose click authority. The ordinary 120 ms stability policy is unchanged. It applies to updates within a ready context. The menu and group were separate ready contexts, so the timer could not suppress that switch. |
| Tray commands, radial menu, widget content, permissions and other flyouts | No pass-through. Existing controller Back and keyboard routes own explicit returns. No protocol or widget changes. |

In the isolated native pointer run `group-pointer-1`, pass-through alone reopened the same group on release. The final `group-pointer-4` passed all ten checks using foreground mouse input, including a held press with the guide unready, same-tile dismissal, direct group changes, capture loss and entry to Performance Monitor. `group-pointer-dock-final` passed 18 switches, simulated controller Back, grouping, Spotify and YouTube Music radial selection, scrolling and focus handoff under Redline. Shell passed 427 tests. Documentation checked 231 files. Both builds passed. The candidate is staged without changing the active default profile.

## Preference pages and Task Switcher follow-up

| Consumer | Finding and owner |
| --- | --- |
| Dock, tray quick actions, notification categories, website settings and extension policies | In `OverlayShellPage.Intents.cs`, every preference selection ended ShowAsync, tore down its backdrop and restored the original widget. The next page opened a new dialog. Use one explicit, caller-owned `HostPreferencePages` sequence. `HostChoiceDialog.Preferences.cs` uses the existing keep-open choice handler, keyed row updates, section expansion, focus and controller release boundary. It retains the native popup and replaces page contents in place. The page version guards queued item-click work. |
| Confirmation, installation, shortcut capture, download management, new-window consent, and file pickers | Separate native ownership and safe focus policies remain. End the preference dialog before transferring input. Standalone choices and target pickers keep their existing lifecycle. Main and pinned browser roots stay distinct. |
| Task Switcher and Game keyboard | `OverlayShellPage.Utilities.cs` used panel status for close feedback, so list refresh could overwrite it. Bind progress to the exact window row and suppress duplicate requests for that row. The ordinary two-second list refresh still removes closed windows. Stop waiting when the panel retires and leave the application in control of save prompts. Reuse existing right-tap and X routes for changing the keyboard mode. Ordinary window right-click does not close anything. |
| Notifications list, Settings widget, samples, other first-party widgets and SDK examples/templates | Notifications retain their separate dismissal action. Settings help reflects the new keyboard gesture. No widget provides the host flyout or handles a native task-window close. There is no SDK, widget protocol or theme migration. |

Verification used isolated profiles with native WinUI controls and simulated controller input. `Test-WinUiControllerTools.ps1 -PreferencePages` passed 25 checks using the staged candidate. It verified a single final dialog close across repeated Dock toggles, nested choices, mouse, Escape and controller Back, shortcuts and disclosure focus, and a disposable delayed-close window. The task row continued to show progress after a refresh and disappeared after the test process exited. Separate runs passed 53 utility checks, 14 shell and notification checks, 18 website checks including pin ownership, and 30 browser extension checks including confirmation and return. Production and validation builds passed, along with 102 Settings tests, 427 shell tests and the documentation check. Real third-party save prompts and physical controller input were not exercised.

### Live artwork and exit presentation

| Consumers | Finding, owner and verification |
| --- | --- |
| YouTube Music and Spotify | PlaybackRailIcon uses the SDK public-image declaration. StandaloneMusicWidget.Activity.cs previously cleared during buffering. Publish the verified next cover without audio or advancing progress until playback starts. Spotify's local background transport test checks that a track change has no additional playback read. |
| All WinUI rail tiles | OverlayShellPage.WidgetStatus.cs required a retained main presenter for every cover and treated logical hide as physical hide. The host now borrows matching pixels first, requests one thumbnail per visible tile via NativeArtworkDecoder and freezes outbound rendering through the existing retained-exit lifecycle. Recheck the latest state on completion. Unload, retirement, hide and preference changes cancel demand. Test remote, inline, failure, replacement, retirement and reopen using isolated native fixtures. |
| SDK, worker, broker, bridge, session | Reuse image nodes and bounded PNG validation, the ordinary worker artwork resolver, file admission, package icon resolution, public media transport and existing artwork completion correlation. A rail-only handle needs its own worker and activity sequence. It cannot wake a worker, supply a new path, authorize a page or survive clearance. Full-trust HTTPS loading is authorized by the bridge. Tests cover old-worker rejection, idle unload, untrusted URLs, late completions and clearing a local declaration. |
| Performance Monitor, Capture Library, other installed widgets, templates and SDK examples | The existing graph and host-managed replay ring remain independent of images. Other consumers of ordinary artwork, including Playnite, use unchanged main-page declarations. No widget needs to keep its page open or supply dock-specific file permissions. Other widgets can opt in with their existing image forms. |

### Adaptive width and end insets

| Consumer | Evidence, ownership and decision |
| --- | --- |
| WinUI dock, radial reveal, controller and pointer navigation | Source inspection in `OverlayShellPage.Dock.cs` showed fixed pitch driving hit distances, visibility, reveal and scrolling. Use one measured edge list from `ProductionShellGeometry.ArrangeDock`. Keep native list recycling. The first native mixed-width reversal reproduced a seven-DIP center error at 225% scaling. Round each margin at the display scale before accumulating positions. |
| Pin controls, Quick actions, notifications, Task Switcher | The reported edge contact came from `OverlayShellPage.xaml` padding the acrylic along with the last control. The inner grid owns insets and only one status separator. Verify left and right placement. |
| SDK and protocol | `RailIcon` previously allowed one layout. `SetAdaptiveIconAsync` adds a bounded passive alternate with one shared artwork declaration. The existing bridge resolves both sets of styles in one snapshot. Older compact-only messages remain unchanged. Reuse the existing picker, activity pump, artwork authority and preferred-width settings store. |
| Spotify and standalone YouTube Music | Both publish via `samples/Shared/PlaybackRailIcon.cs`. Use metadata already present in playback state. Include title and subtitle changes in deduplication even for shared album covers. No polling added. |
| Performance Monitor | `PerformanceMonitorWidget.PublishRailAsync` uses existing readings and sample history. Split the graph budget across compact GPU and wide CPU/GPU. Keep clear-on-deactivation. |
| Capture Library | `OverlayShellPage.ReplayCoordinator.cs` already owns the session identity and buffered duration. The host renders both presentations even if the widget is closed. |
| Other shipping widgets, groups, SDK samples and templates | Additional publishers are listed below. Wide now releases idle space. Group mosaics and the radial picker stay compact. Existing notification, audio and failure signals remain host-owned. |

Isolated native checks used the Mono Ink theme at 225% Windows scaling. The artwork fixture exercised the 16-DIP left and right utility inset, a stationary pointer, width changes without repeat artwork reads, playback progress, replay readiness, hiding and reopening. Both the bundled group and locally packaged music group passed the command picker, 18 switches, controller handoff, wheel reversal, reorder, radial reveal and mixed-width centering. Measurements used actual ListViewItem bounds on reversing jumps in the long list. Music and replay activity in the visual checks were simulated. Live provider playback, physical controllers and other monitors were not exercised.

### Active-only width and additional publishers

| Consumer | Finding and owner |
| --- | --- |
| Shared host, Spotify, YouTube Music | The paused Spotify screenshot showed the idle width fallback in `OverlayShellPage.ProductionLayout.cs`. Reserve width only with a live report or verified host detail. `WidgetCatalogItemContent.SetLens` previously lifted wide tiles without scaling. Bound the scale by the gap and available height, preserving hit targets and the separate selection mark. |
| Discord controls | `DiscordWebViewWidget.ActivitySummary.cs` already receives call transitions. Share that input without extra provider reads. `DiscordWebViewWidget.MessageIncoming.cs` could treat a previous signed-out value retained during refresh as a fresh sign-out. The cold-share test reproduced premature retirement. Use the committed state and retain all identity checks. |
| Playnite Library | `PlayniteLibraryWidget.CurrentlyPlaying.cs` owns game selection and the details query. Use those plus the existing event heartbeat. Clear on game exit, disconnect or suspension. Rejected a second mutable presentation cache after the model ownership test failed. SDK activity delivery already deduplicates. |
| Now Playing | `MediaSessionsWidget.Rail.cs` observes existing model changes. Resolve the selected session's sanitized PNG through a content-keyed handle to avoid embedding it in a 32 KiB report. Release the previous handle on selection change, pause, subscription loss and suspension. |
| Controller Mapper | The frontend has the return target and the profile store. The editor may be stopped. Reuse that host state and signal a revision reread after a successful trusted mapping write. No additional polling. `WidgetBridgeServer.ExecuteControllerMappingAsync` emits only an empty invalidation. `MainWindow.ControllerMapping.cs` resolves the current selection using the existing ticket, revision and desktop checks. |
| Capture Library, Performance Monitor, other widgets and samples | Replay readiness and sampling continue to control lifetime. Shared sizing and magnification apply to existing reports. No additional publishers in templates, SDK examples or other shipping widgets. Folder slots stay compact and keep host badges. |

### Live labels and dock customization

The native artwork test reproduced a 64 DIP tile in a 172 DIP slot and a repeat cover read when spacing changed to 24. Reassigning `Tray.ItemContainerStyle` in `OverlayShellPage.ProductionLayout.cs` recycled the content. Keep one style and apply size and margin to existing and incoming containers. `OverlayShellPage.DockMotion.cs` uses the existing compositor batch for geometry changes. Hover magnification and scroll offset remain independent. Retain no outgoing provider data on collapse.

| Consumer | Ownership and checks |
| --- | --- |
| Spotify and YouTube Music | Migrated the common `PlaybackRailIcon.cs` publisher to supply separate spoken and visual track information. Removed only Spotify’s redundant volume footer. YouTube Music already ends at its volume row. |
| Discord, Playnite and Media Sessions | Their existing `LiveRailTile` reports already supply a concise description. The host uses it as visual detail and detects overflow on both lines. |
| Performance Monitor, Controller Mapper and Capture Library | Existing GPU and CPU labels, host profile captions and replay readiness use shared sizing and tooltip decisions. No additional provider requests. |
| Other widgets, groups, SDK examples and templates | All dock items use container metrics. No separate adaptive labels to migrate. Static status, folders and radial shortcuts retain their own names. |
| SDK, broker and presentation session | Optional bounded tooltip alongside the accessibility name. Keep the existing overload, change detection and compact fallback. Tests cover independent updates, validation, transport and retirement. |
| WinUI | `OverlayShellPage.WidgetStatus.cs` previously used the spoken status for hover. The dock now reacts to native text trimming independently of automation names. Native fixtures exercise short and clipped tracks, stationary pointer, multiple widths, settings changes and reduced motion. |

### Content-aware dock widths

Previously `OverlayShellPage.ProductionLayout.cs` used the requested width directly, reserving 182 DIPs for every call, game and media summary. The shared host now measures the passive wide fragment with its existing WinUI presenter before deciding which automatic tiles fit. The requested width remains the ceiling. Layout, typography and authored minimum widths come from WRSS. No new SDK, broker or provider contract is needed.

| Consumer | Applicability and validation |
| --- | --- |
| Discord, Playnite, Media Sessions | Shared two-line publisher. Account for the symbol column or the cover. A simulated Lobby call measured 144 of 182 DIPs at 225% scaling. Hold targets under a pointer, then grow on exit. |
| Spotify and YouTube Music | Both use PlaybackRailIcon. Fit the title and let periodic curves fill the same width. Generic playback fixtures still verify clock behavior. Native checks cover a 144 DIP sample, long labels reaching 172, trimming, five progress-only reports and return to the smaller width. |
| Controller Mapper | Measure the host's caption using the same heading and detail styling. Clear sizing state on return to default. |
| Performance Monitor and Capture Library | Keep the graph at its requested width and replay at 128. Percentages and buffered duration must never alter the slot. |
| Other publishers, templates and SDK examples | Apply fitting to text layouts through the same host path. Keep non-text layouts, compact-only fallback, groups and radial icons unchanged. No additional opt-in. |

Use 8 DIP increments and a 3 DIP rounding allowance. Ignore shrinkage under 16 DIPs and require one second at a smaller target. A single one-shot timer rechecks current demand. Content retirement removes cached sizing state. Cache no extra reports, visual trees, resource handles or images. Badge clearance is internal and does not reserve more rail space. No background polling.

An overflow run exposed native anchoring in the 40-item fixture. After a request for offset zero, realizing wide containers shifted the final offset to 64 DIPs and left part of the first tile clipped. `OverlayShellPage.Dock.cs` rechecks the realized target on the final scroll event, bounded to the original item/index, alignment and at most two adjustments. Pointer presses, direct manipulation, wheel changes and hiding relinquish the request. This applies to radial activation, keyboard and controller reveals and layout updates. The independent collections inside widgets do not use this rail path. Validation waits for native scroll completion before checking the actual visual bounds and selected identity.

### Visible element motion and packaged animation input

The generic WRSS extension resolves named element animations in the bridge and reuses native presentation wrappers, compositor timelines and NativeMotionVisibility. A live report never needs per-frame publication. The original 10-node bound still applies to each individual layout. A combined limit of 14 allows two seven-node alternatives. Only one mounts. Existing byte, depth, graph, interaction and artwork limits remain.

| Consumer | Decision and checks |
| --- | --- |
| Spotify | The shared PlaybackRailIcon publishes two periodic LineGraphs in both sizes. Each curve travels on an independent timeline. Each parent grid controls amplitude. Spotify loops all four motions without inspecting audio. |
| YouTube Music | The same curves travel continuously. The packaged player drives one height with bass and the other with overall RMS. Float spectral values avoid the byte analyser’s upper limit. Each channel uses a moving reference and soft saturation so loud passages retain headroom. The local stream accepts only the precise package origin. The optional analysis branch uses a captured stream with no output connection. No microphone, system mix or raw audio messages. Buffering and pause remove demand. The ordinary loop remains the fallback. |
| Performance Monitor, Discord connection details and SDK Gallery | Retain linear paths, missing samples, latest point, accessible values and normal plot width. None of these histories is periodic. Tested their widget suites and native graph updates. |
| Other widgets, SDK examples, templates and pinned content | Existing styles do not opt in. No changes needed. Existing navigation, selection, focus decoration, artwork, capture rings and graph updates keep their owners. Visible pinned presentation has its own lifetime. |
| Generic host and bridge | Bind the style to the existing noninteractive paint wrapper. Dispose on cache insertion and retirement. Stop on visibility loss, reduced motion or suspension. Local animation messages use a per-demand token and four bounded channels, bypassing the worker queue. Discard stale frames. |

Checked the native hosted player with generated tones alternating in frequency and amplitude, demand/release, resume and pause. To exercise the shipped layout, set WRAIL_MUSIC_ICON_OUTPUT to a JSON path when running YtMusicStandalone.Tests or SpotifyWidget.Tests. Pass that file to the --study-live-artwork validation with --music-motion-fixture=<path>. The check waits for the initial compact-to-wide change before testing repeat publication of the same layout. Native tray fixtures cover repeated publication, hide, reopen, reduced motion and clear. A synthetic Spotify provider avoids account mutations. Desktop recordings with the display powered down establish independent movement only, not normal display cadence.

### Repeating graph curves

Source inspection showed that WidgetLineGraph.Draw used linear segments and a latest-point marker. The existing WRSS timeline in WidgetViewPresenter.Animation.cs can transform a layer but cannot turn straight segments into curves. Use graph-curve on the existing SDK element. No new protocol node or music-specific control. A periodic plot paints one cycle on each side of the center copy and clips to one viewport. Composition moves only the inner canvas. WidgetRail's existing motion policy and visibility own suspension. Only text with a periodic plot opts into fitted graph width in OverlayShellPage.DockSizing.cs.

An isolated WinUI run reproduced a crash sharing one PathGeometry between the stroke and its halo. Keep separate geometry instances, rebuilt on data, style or size changes and reused across playback samples. Native graph validation covers mode changes, gaps, geometry ownership and retained updates. The first recorded dock run also missed the unrelated 55 ms reversal window. Subsequent runs with both exported fixtures passed that check. Display-off captures showed distinct phases but cannot verify normal display frame pacing.

The music presenters no longer publish elapsed progress or refresh a tile on a seek. The title remains on wide tiles. The detail tooltip and spoken label retain the artist. No additional clock, raw audio transport or polling is needed.

### Game session residency and dock measurement

PlayniteLibraryWidget.cs used to clear its live tile on every deactivation. The foreground integration listener is active-scoped and also stops then. A retained tile without a reader could show a game that has ended. PlayniteLibraryWidget.Rail.cs now follows the existing session cursor with a background state lifetime, using the same long-poll endpoint and cached artwork. It rechecks the Playnite instance and connection before each publication. It never loads library pages, new game details, achievements or news for a background tile.

WorkerIdleLease.cs in the bridge owns one ordered hold per authenticated process run. The existing idle task rechecks the remaining interval under the operation gate. The background work request cannot promote lifecycle, change a manifest policy or acquire any input authority. Decline renewals once unloading starts. A lost worker cannot retain a replacement. The underlying worker count budget and explicit stop still win.

| Consumer | Decision and verification |
| --- | --- |
| Playnite Library | Uses the temporary hold for a known game. Test exit, loss, replacement, return without overlap, refusal and five-minute idle boundaries. |
| Spotify, YouTube Music, Game Help and Discord | Already keep-alive. No additional retention required. |
| Capture Library, browser and web-session users | The replay worker and browser sessions already have separate host ownership. Keep those authorities independent. |
| Performance Monitor, other idle or suspended widgets, templates and SDK examples | No new ongoing task identified. Preserve existing idle behavior. A cold tray invocation never extends its short deadline. |
| Dock, indexed rows and nested surfaces | WidgetViewPresenter.Dock.cs measures with animations off. ApplyInheritedAppearance previously propagated that local value to the shared artwork and control motion policy. Reproduced the loss of fades on Playnite after Manage cards and separately in a native measurement test. WidgetViewPresenter.Motion.cs now restricts shared policy updates to explicit appearance changes. Verify enabling and disabling motion, modal changes, focus movement, and live tile resizing. |

## Group focus and activation

OverlayShellPage.TrayCommands.cs previously routed both keyboard and controller Up through TryOpenFolder. Group focus leaves the displayed widget unchanged, and the rail representative may identify a different widget. The host now uses EnterTrayPreview for both directions of input into the widget. Group activation remains separate.

| Consumer | Behavior and validation |
| --- | --- |
| Grouped rail slots | Keyboard Up enters the displayed widget outside the group. Simulated D-pad Up preserves a non-leading member. Native Enter, Space and controller A open the picker. Back returns focus to the group. |
| Individual slots, radial picker, menu navigation and reorder | Existing routes retained. Native dock validation covers regular switches, grouped radial identity and reorder. |
| Notifications, task switcher, widget SDK, first-party widgets, samples and templates | Separate utility navigation or no rail ownership. No widget-specific handling or protocol change. |

The isolated WinUI controller tools fixture uses --study-dock with --group-navigation for keyboard and controller checks, and --dock-options for shared regressions.

### Group member menus

The [overlay menu](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayCommands.cs)
uses the representative as its anchor and the requested member as its command
owner. Group membership, catalogue instance and worker guards remain live.
The [desktop strip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs)
resolves offers for the requested member under the same root flyout.
Right-click the group for native member submenus. Left-click retains the
launch picker. The old popup replacement and its tooltip were removed.
Both surfaces reuse the standalone command builders and native popup theme.

| Consumer | Coverage |
| --- | --- |
| Overlay group picker | Native group-pointer and group-navigation checks cover secondary click, native hover, simulated Menu and D-pad input, keyboard access and returning through two nested tiers. |
| Widget commands and pins | With a staged Discord UI fixture, --rail-context --group-live compares standalone and grouped commands and exercises background mute, pin, unpin and starting a stopped member. Reorder and divider stay with the group. |
| Desktop groups | The native grouped mixer fixture hovers Network, verifies its action owner and absence of sibling panels, moves to Mixer, then clicks Mixer levels. Check both edges. |
| Radial menu | A group in the rail must not produce a submenu on the wheel. Exercise a second member on another page, including Menu, Back and activation. |
| Other native menus, SDK widgets and templates | Existing commands remain authoritative. No widget declarations or routing changes are required. |
