# WidgetRail desktop dock

## Controller profile visibility · 18 December 2026

[ReturnToDesktopDock](../../src/OverlayFrontend.WinUI/MainWindow.DesktopDock.cs)
prepares the strip while the overlay is still visible. The desktop could
therefore reserve a group companion for the overlay's temporary return
profile. When that preview cleared, a wide app-name tile remained under
the pointer until the next layout. The screenshot shows the empty tile.
The timing was inferred from the handoff order.

| Consumer | Host behavior |
| --- | --- |
| Controller Mapper | [ShowControllerProfile](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.WidgetStatus.cs) marks the return preview as overlay-only. Group expansion, width and caption rendering share the same visibility check. |
| Other groups, live icons, replay and explicit flyout shortcuts | Shared host details and live activity continue to qualify. Mixer and a live grouped sibling exercise these paths. |
| Automatic profile banners | [ReconcileMapping](../../src/OverlayFrontend.WinUI/MainWindow.ControllerMapping.cs) checks native Active state before requesting and delivering a banner. Staging a map while waiting maintains the reconnect baseline. |
| Game keyboard, controller switch and recovery notices | The keyboard retains its visibility requirement in addition to the shared controller readiness check. Separate device and recovery notices are unchanged. |
| Other widgets, templates and SDK examples | No publisher of the host return preview or automatic mapping notice. No SDK or protocol change. |

Native group checks passed on both edges (30 each). The first run timed
out registering the global shortcut alongside the resident candidate.
The click-through fixture disables that shortcut and exercised the actual
group, panel and handoff checks. The foreground test used two real probe
windows and simulated controller states. Waiting, reconnect and active
layout checks passed. Physical controller disconnect was not exercised.

## Discord action icons · 18 December 2026

The Discord dock reported a deafened call but drew ordinary headphones.
The widget published the action label and the manifest supplied a single
headphone asset. The existing playback alternative in
[DesktopActions](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopActions.cs)
could not express two independent toggles. Protocol 154 adds an optional
`DockSelected` to the existing offer and an alternate icon pair to its
declaration. The widget supplies confirmed state. The host reuses icon
resolution and action validation. A temporarily unavailable button can
keep its image without retaining an executable action.

[DesktopDockCommands](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs)
used a 16 DIP action icon. At 125% scale this sampled a 128 pixel mask
into 20 pixels. Native screenshots showed rough edges even with a change
to compositor filtering. A 32 pixel mask looked soft. The dock now uses
20 DIP actions and [WidgetPackageIconView](../../src/OverlayFrontend.WinUI/Presentation/WidgetPackageIconView.cs)
starts small fixed tinted squares at display resolution (25 pixels in this
test). Scalable artwork retains its existing preparation policy.

| Consumer | Coverage |
| --- | --- |
| Discord | Mute and deafen use their own selected assets. Both panels use the person asset. A native synthetic call exercised all four states, restored the original state and opened both panels. Live Discord was not exercised. |
| Spotify, YouTube Music, YouTube and Media Sessions | Omit the new state and keep playback handling. Share dock action sizing. No provider changes. |
| Capture Library and Audio Mixer | Replay has no on/off state for Save. Mixer declares panels without toggles. Neither needs a selected asset. |
| Other widgets, templates and examples | No equivalent dock toggles found. Fixed tinted icons use the shared renderer. SDK guidance and the API baseline cover the opt-in path. |

## Flyout edges · 18 December 2026

[NativePopupTheme](../../src/OverlayFrontend.WinUI/Presentation/NativePopupTheme.cs)
used the menu separator brush for the outer frame. At 125% display scale
the Arcade Rush Mixer capture showed 140/255 alpha on that edge. The dock
now uses the resolved panel border color, limiting ordinary opacity to
64/255 and falling back to 41/255 of the theme text color. The measured
Arcade Rush edge is 36/255 with identical flyout dimensions. The normal
one-DIP frame and two-DIP high-contrast frame retain interface scaling.

| Consumer | Coverage |
| --- | --- |
| Desktop panels and menus | Shared host brush. Verified Mixer and nested device menu in Arcade Rush and Mineral Light, plus the system contrast outline in the native high-contrast fixture. |
| Discord, YouTube Music and Spotify | Same panel host. No widget or SDK changes. Individual live sessions were not retested for this color change. |
| Other shell menus, focus indicators, separators, widget-owned content and templates | Retain existing styles. |

## Repeated dock shortcuts · 18 December 2026

The native pointer test reproduced a Mixer levels panel still open after
the second click. It did not reproduce every subsequent outside click being
ignored. The pass-through row allowed dismissal on press and another open
on release. [DesktopDockStrip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs)
now lets the existing transparent footer receive the dismissing press
over a single-panel shortcut. Only that button stops receiving pointer
hits while its panel is open. Refresh preserves this state. Release restores
the button according to its current availability.

| Consumer | Coverage |
| --- | --- |
| Audio Mixer | Native repeated Mixer levels activation, release and reopen. One outside click dismissed the reopened panel and reached a separate Windows Forms app exactly once. |
| Discord, Spotify and YouTube Music | Same single-panel shortcut path. No provider changes. Live accounts were not exercised for this fix. |
| Group buttons, compact panel choosers, transport, templates and SDK examples | No new contract. Menu anchors remain active so users can choose a different panel. |

The native validation flags are `--desktop-dock-panels --desktop-dock-dismiss --desktop-dock-click-through` on a free edge. The optional
`--desktop-dock-external` expects an external click fixture.

## Outside-click dismissal · 18 December 2026

[DesktopDockPreview](../../src/OverlayFrontend.WinUI/Shell/DesktopDockPreview.cs)
previously held reveal while a popup was open but ignored deactivation
during that time. The passive input window also received no deactivation
when clicking an already-foreground app. [DesktopDockStrip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs)
now requests activation for explicit panels and menus only. Windows documents
[explicit activation with WS_EX_NOACTIVATE](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles)
and [WM_ACTIVATE](https://learn.microsoft.com/en-us/windows/desktop/inputdev/wm-activate).
Windows can refuse the request. There is no forced activation, mouse hook,
click forwarding or synthetic input in the shipping path.

On deactivation, let native light dismissal run, then dismiss the remaining
popup and release its selection if another window has taken over. Dismissal
within the dock can return to the validated previous app only while the
dock still owns foreground. Check for a successor panel first. Keep the same
validated return target for a transition to the overlay. Opening a flyout
may pause a focus-sensitive game.

| Consumer | Coverage |
| --- | --- |
| Audio Mixer, group and context menus | Native hover, single outside click, foreground and selection release. A separate Windows Forms fixture recorded exactly one click. The one-click grouped switching scenario passed. |
| Discord, Spotify, YouTube Music and compact panel menus | Share the same popup activation and dismissal path. Live accounts were not used. |
| Direct transport controls, passive hover and command receipts | No activation request. No new widget, example or template contract. |

## Follow-up · keep shortcuts through reviewed updates

A default-profile update exposed stale desktop panel bindings for both Discord
panels, Spotify and YouTube Music. [InstalledWidgetAuthority](../../src/WidgetCatalog/InstalledWidgetAuthority.cs)
derives an unsigned package's publisher key from the exact content digest.
[ExtraPanels](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs)
correctly rejects a different key even when the name and layout ID match.
The stale keys were confirmed against installed content and those four saved
choices were rebound for the verified local packages. Both Mixer keys already
matched. The six visibility choices and group membership were unchanged.

Track this work in the [widget signing plan](widget-signing-plan.md).
The preview cutover deliberately skips automatic repair. Leave unsigned
references unmatched. Users can assign shortcuts to the signed package once.
Verify subsequent signed updates preserve those references without a transfer,
and keep the layout and live command checks in place.

## Integrated flyout controls · 18 December 2026

[DesktopDockStrip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs)
previously appended one button per saved flyout after every widget. Users
had to infer the owner from a generic glyph. The desktop projection now
allocates one slot per widget card, with a launch body and individual controls.
Short layouts combine the saved controls into an arrow beside the icon.
The context menu remains available for other published panels. Off removes
the shortcut. Always keeps it visible with availability feedback. During
activity follows the published layout's lifetime. The existing settings,
panel command, package icon loader and selection slot remain authoritative.

[DesktopDock](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs)
projects grouped members beside the group in catalog order while they have a
live icon or configured controls. Do not rewrite membership, add those items
to controller navigation in the overlay or move the group representative.
The companion receives its own transfer slot key even when the same widget
represents the group. Existing deferred layout refresh keeps pointer targets
stable until the next reveal. Widget icon mode suppresses live expansion.
The wider card does not start a widget or subscribe to additional data.

| Consumer | Decision and verification |
| --- | --- |
| Spotify and YouTube Music | Manifest panel icons reuse the existing queue SVG and YouTube Music mark. Both staged payloads validated. Live accounts were not exercised. |
| Discord | Existing widget icons and call controls share a row. Native synthetic call passed both panel selections, dismissal and Mute. |
| Audio Mixer | One branded card with Mixer levels and Master output. The widget suspends its provider session in the background, so no unverified master volume is printed. Both dock edges passed the grouped native scenario, including the disabled pin reason and repeated switching. |
| Other live icons and host status | Grouped members project only while eligible. The group test adds and withdraws a sibling’s host detail, checks saved membership and confirms a single Mixer slot. Transport-only widgets keep their row. |
| SDK, templates and examples | No new contract. No additional panel manifests found. |

The bottom-edge test reproduced the flyout covering a neighboring group
when anchored to the footer alone. Native popups now use an anchor spanning
the dock height at the invoking control's horizontal position. The simulated
contextual panel test also verified pause, withdrawal and stale input rejection.

## The experience

The desktop dock is an opt-in, per-profile view of WidgetRail widgets. Hovering at a free edge leaves the foreground app and controller routing in place. Click a widget to open it in the normal overlay or use its available controls directly. Groups, dividers, live tiles and widget panels all belong to the same widget catalog.

**Scope decision · 17 December 2026.** Removed the separate Windows app experiment at the user's request. Windows continues to handle the taskbar and running applications. Games & Apps and Task Switcher keep their existing responsibilities. The dock must not enumerate programs, install window hooks for app indicators, retain program launch authorities or add app shortcuts to the overlay.

Turning the dock off releases its window, detector and optional shortcut without losing the layout. The controller opening shortcut, radial menu and quick action assignments keep their current meanings.

### Interactive widget dock

The desktop dock should handle frequent actions while the overlay is closed. The overlay rail stays focused on navigation. The opt-in preview already reuses regular widget tiles and the event-driven detector. The integration targets below are tracked in the [implementation log](#implementation-log--current-worktree). The desktop dock remains an opt-in preview.

```text
 [Playnite] [Browser] [Tools ▦] │ [♫ Track   ⏮  ⏸  ⏭] [Discord  Lobby  Mic] [● 60s  Save] │ [🔊 78% ⌄] [Clock]
                                                                                             │
                                                                         ┌──────────────────────────────┐
                                                                         │ Audio Mixer                ↗ │
                                                                         │ Speakers             ━━━●─ 78│
                                                                         │ Spotify              ━●─── 24│
                                                                         │ Discord              ━━●── 62│
                                                                         │ Game                 ━━━━● 90│
                                                                         └──────────────────────────────┘
```

**Preserve the existing layout first.** Use the overlay order, groups and dividers. Follow its icon options unless overridden. Restore each folder as one mosaic with a named, anchored chooser. Preserve aggregate indicators and last valid child. A divider belongs to its following slot and cannot receive focus. The [desktop projection](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs) now keeps a group together and the shared [tile painter](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.WidgetStatus.cs) renders its mosaic. Verify divider contrast and position visually on both edges.

**One order for both surfaces.** The overlay owns placement, groups and dividers. The earlier desktop order and sections experiment was removed after moving a single item into the right section stretched the dock across a 5120-pixel display. Ignore only the three obsolete preview keys when loading. Subsequent saves omit them. Extra controls appear after a single divider in provider order. Preserve unrelated layout preferences and tray bindings.

**Size and placement.** Offer Automatic, Widget icon, Compact, Wide and Interactive for each supported contribution. Automatic chooses the richest fitting variant within the user's priority and size preferences. Try collapsing low-priority automatic details before scrolling. Preserve fixed choices via overflow. Measure natural width at current scale with the existing stable-width policy. Freeze hit targets while pressed, dragging, in a menu or crossing into a flyout. Animate settled changes with WRSS, respect reduced motion and keep both top and bottom layouts legible. A contextual slot must never displace a favorite under the pointer.

### Automatic height and stacked icons · implemented in the candidate

**Decision.** Remove the separate Dock height and Stack ordinary icons choices. Keep the desktop enable switch and per-widget presentation preferences. The dock grows to fit the tallest selected card. Stacking is a consequence of using that space. The overlay rail remains a single row. Earlier implementation notes about Standard, Tall and SingleRow describe the prototype.

**Original constraint.** [CreateDesktopStrip](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs#L185) previously chose height before checking action offers. Simply inferring height from the resulting slots would miss eligible actions when starting from a short dock. [DesktopDockLayout](../../src/OverlayFrontend.WinUI/Shell/DesktopDockLayout.cs#L73) also derives pairing and height from settings and icon size. [Wide content](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.Wide.cs#L105) has a separate 56 DIP cap. Resolve these together.

1. Collect candidate presentations from existing activity, available commands, panel metadata and user choices, independently of the current dock height. A manifest declaration, an idle widget, a collapsed group member or a wide label alone does not require extra height. An explicit preference for available interactive controls can keep them visible when paused. Never wake workers just to measure.
2. Compare feasible layouts using the available width and height together. Include the width saved by pairing adjacent icons before rejecting a tall card. Choose the smallest height that fits the selected presentations at their preferred sizes. Use **76–160 DIP overall** as initial test bounds, including the strip’s 12 DIP padding. Limit the upper bound by monitor work area and usable space. Test intermediate requests such as 128 and 144 DIP. These are design limits, not settings or discrete modes. If a presentation cannot meet its minimum, choose its smaller variant. Never clip controls to enforce a bound.
3. With no tall presentation, keep one row, even with many ordinary icons. With a tall presentation, automatically pair adjacent ordinary icons in saved order, A above B, C above D. Fit two centered hit targets and their gap when a pair exists. With today's 40 DIP icons this needs 2 × 56 + 4 + 12 = 128 DIP overall. A lone tall card need not reserve room for a nonexistent pair. Center odd icons. Groups count as one. Never pair across a divider or rich card, reorder destinations or create a third row. Retain overflow. Calculate the height for the whole strip so horizontal scrolling cannot change it.
4. Grow inward from the chosen edge and shrink when the last tall presentation goes away. Resolve hidden changes before the next reveal. When visible, coalesce structural changes and defer reflow while the pointer is on a target, a menu is open, a button is held or a handoff is running. Continue to update data and revoke stale actions immediately. Reuse [pending layout handling](../../src/OverlayFrontend.WinUI/MainWindow.DesktopDock.cs#L121) and recheck demand before committing. Never resize on individual samples, titles, hover or waveform frames. Preserve focus, scroll anchor and stable item identity. Respect reduced motion.
5. Give authors a bounded preferred and minimum size per optional variant, plus a fallback. The host allocates the usable rectangle and owns placement. Try the current activity and action contracts first. Test full-height charts, inline transport and a compact panel launcher before expanding the SDK. A 144 DIP outer dock provides 132 DIP for content. Do not stretch short artwork or force a footer on every card.

**Verification.** Cover empty, odd and paired runs, groups, dividers, multiple cards with different height requests, last-card removal, rapid pause/resume, a disappearing worker and a narrow screen where only pairing makes a tall card fit. Compare both edges at 1080p, ultrawide 1440p and high-DPI 4K with enlarged text. Check that switching to the overlay unfolds in order, return uses the latest eligible layout and no control moves under a click. When implementing, remove obsolete height-specific labels and tests, handle prior preview preferences without disturbing unrelated settings and update user docs.

### Shared rail and desktop policy

Treat each dock improvement as a candidate for both surfaces. Do not implement a second independent rail. The [desktop strip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs) and [widget projection](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs) use the same catalog, group paint and slot measurement as the overlay. Keep pointer and keyboard behavior specific to each surface where Windows activation differs.

| Owner | Responsibilities |
| --- | --- |
| Shared host presentation | One ordered model, stable IDs, grouping and aggregate badges, dividers, sizing, packing, overflow, artwork retention, status, hover and press motion, accessibility, context menu contents and action feedback. Separate native roots consume this model. Test every applicable improvement on both, including the default bottom rail with desktop mode off. |
| Desktop host policy | Edge availability, dwell, desktop height, default mouse interaction, nonactivating windows, light dismissal and holding reveal while a flyout owns the pointer. |
| Overlay host policy | Controller focus and shortcuts, guide, widget lifecycle, modal precedence and space reserved for the widget. Avoid introducing another row of controller stops just because the desktop is tall. |
| SDK and protocol | One optional contribution per stable item, with size and interaction variants. Reuse declarative content, actions and permissions on every eligible surface. Document any desktop-only restriction with a concrete input, space or lifecycle reason. |

### Authoring contract in the candidate

Use the existing activity report for a compact, wide and optional tall presentation. The [SDK example](../reference/widget-activity.md#optional-desktop-card) uses `HostServices.Rail.SetDockIconAsync`. Declare [ordered transport commands](../developers/tray-quick-actions.md#desktop-dock-controls) on current tray offers and reference a pinned layout for more complex interactions. The SDK retries a rejected extension with the existing wide payload on older hosts.

**Scope adjustment.** A separate imperative contribution API would duplicate offer validation and lifetime management. The two live layout prototypes needed different grids, heights and WRSS, which the new passive variant supplies. Keep command hit targets host-owned. Arbitrary in-card input trees and inline sliders remain deferred pending a use case requiring more than the existing commands and interactive panels. Do not add clickable nodes to passive content. The following describes design constraints for further extensions.

- **Shared data and commands.** Publish compact and wide variants through the existing [activity report](../../src/WidgetProtocol/WidgetActivity.cs). Keep [RailIcon](../../src/WidgetProtocol/RailIcon.cs) passive and bounded. Add a separate, bounded interactive presentation using existing SDK controls, style resolution and WRSS motion. Resolve content only on demand. Version-gate new declarations and degrade to the existing icon. Never embed window handles or executable command lines.
- **Direct manipulation.** Clicking artwork or the tile body opens the widget. Buttons, toggles and sliders consume their own gesture exactly once. A wheel notch over a volume or brightness slider adjusts that value. Everywhere else it scrolls the dock. Respect step size, accessible names and high contrast. Coalesce continuous values, deliver the final committed value and reject stale targets after a device change. Preserve the normal overlay shortcuts and optional native keyboard behavior. No keyboard interception or forced focus.
- **Flyouts.** An explicit chevron or group click opens one inward-facing panel. Hover alone never opens it. Reuse [pinned presentation](../../docs/reference/pinned-layouts.md) controls, data and action admission without creating a persistent pin. Let a widget opt in to reusing an existing layout. The host owns anchoring, edge flipping, bounds, light dismissal, pointer transit, and focus return. The main tile opens the full widget. Keep the dock visible while the panel owns input. Dismiss on outside click, Escape, owner removal or monitor loss. Defer typing, permission prompts, pickers and multi-page workflows to the overlay.
- **Right-click and feedback.** Merge widget offers with host commands such as Customize dock. Reuse [tray offers](../../src/WidgetProtocol/TrayActionContract.cs) and their existing permission and target checks. A dock entry does not require occupying a global shortcut direction. Distinguish an accepted command from completed work. Show saving, success, retry and failure states in the original tile without changing width. Reconcile late completion, prevent duplicate dispatch and keep critical alerts available after dismissal.
- **Independent and contextual items.** Users choose additional contributions from one provider, such as separate device and app volumes, individual graphs or game shortcuts. Use stable selection IDs with per-item preferences and removal. A widget may offer a temporary item for a running game or call. The host controls the reserved contextual section, priority, expiry, overflow and per-item opt-out. A disappearing context cancels obsolete offers and releases content. A manual pin survives expiry with a safe unavailable state.
- **Lifecycle.** Reuse one worker, existing provider subscriptions, images and browser sessions. No extra WebView or provider polling. Never wake a stopped widget for decoration. Explicit actions may wake it only under its existing policy. Realize interactive trees for visible slots and the single open panel. Stop animation, timers and rendering on hide. Expire stale actions on worker, account, device, selection or permission change. Measure CPU, GPU, memory, latency and handle stability with the dock disabled, armed, revealed and repeatedly dismissed.

### Consumer review for the proposed SDK

| Owner or consumer | First useful behavior and validation |
| --- | --- |
| Host, protocol and SDK | Shared layout and presentation lifetime are host responsibilities. Passive icons cannot admit input today. Add bounded interactive controls and explicit action bindings without weakening passive icon validation. Reuse existing pin and tray authority. Check old and new hosts and reject malformed or oversized trees. |
| Spotify, YouTube Music and Media Sessions | Transport, like, progress and queue where supported. Preserve waveform behavior. Test rapid skips and changed sessions. Volume requires a controllable target. |
| Audio Mixer | First flyout pilot. Master and per-session sliders, mute and output selection. Verify wheel ownership, vanished sessions and inactive audio devices. Show the real Windows session grouping when WebView audio is shared. |
| Discord | Voice state, mute, deafen, elapsed time, participants and supported voice controls. Retire the panel on disconnect. |
| Capture Library | Buffer readiness and Save replay, duration choices and recent captures. Verify saving, success and storage failure without duplicate saves. |
| Playnite and Controller Mapper | Resume, playtime, recent games, profile selection and active profile. Confirm exact game and controller target after a switch. |
| Performance Monitor, Network Controls and display controls | Graphs, throughput, connection or brightness controls where authorized. Test stopped monitoring, unavailable adapters and monitor changes. |
| Other widgets, templates and SDK examples | Keep default icons unchanged. Add one sample using the same action in a tile, panel and context menu, plus tests for lifecycle and fallback. |

### Shared layout boundaries

Preserve the user's existing widget order and groups. Render each group as one mosaic. Retain independent widget contributions by stable widget identity. A stopped or missing widget cannot grant authority to a different provider. Keep host-owned actions on the overlay and widget-specific controls on the dock.

## First milestone · Top-aligned overlay rail

Add **Settings → Appearance → Rail and dock position** with **Bottom** (default, including existing profiles) and **Top**. This works with the desktop dock disabled. Keep horizontal alignment independent of the edge. Show Left, Center and Right in the position picker without changing the meaning of stored [appearance preferences](../../src/PlatformSettings/PlatformSettingsModels.cs). Keep the same edge for mouse, keyboard and controller openings.

| Top, from screen top down | Bottom, from screen top down |
| --- | --- |
| Rail | Widget content |
| Controller guide | Controller guide |
| Widget content | Rail |

Use the existing [shell grid](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.xaml) and [band measurements](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.ProductionLayout.cs). Keep the controller guide between rail and content. Anchor short widgets, recovery UI and backdrop toward the guide. Preserve the usable height for expanded widgets. Update the content overlay layer, loading indicator, utility panels, menus and tooltip bounds together. Prefer opening into the usable area. Keep active widget, focus, scroll position and playback through a position change.

### Controller and keyboard behavior

| Action | Bottom | Top |
| --- | --- | --- |
| Press or hold a direction at either widget boundary | Stay in widget | Stay in widget |
| Enter the displayed widget from a tile or group | Up | Down |
| Enter a utility list from its icon | Up | Down |
| Open a group or enter a widget | A or Enter | A or Enter |
| Browse the rail | Left or Right | Left or Right |

- Keep the widget and rail as separate focus domains. Directional navigation never enters the rail from a widget. This includes fresh presses and repeats on the first or last row. Enter the rail explicitly, including by mouse. Restore remembered widget focus on return.
- Keep Space and A/Enter group activation, B at root for the radial chooser, Back within nested pages, dashboard shortcuts, quick-action directions and right-stick scrolling unchanged. Preserve local handling in dialogs, keyboards, browser interaction, previews, pinned surfaces and fullscreen media. Update guide hints, accessibility descriptions and onboarding for both edges.
- Rejected automatic boundary transfer. The baseline [switch validation](../../src/OverlayFrontend.WinUI/Validation/OverlayShellPage.SwitchValidation.cs) timed out waiting for Down to enter the rail. That expectation was obsolete. [Controller input](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Input.cs) and [keyboard navigation](../../src/OverlayFrontend.WinUI/Presentation/WidgetViewPresenter.DirectionalNavigation.cs) deliberately keep boundary input local. Only [rail commands](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayCommands.cs) change the direction for entering content. No public SDK change.

### Startup placement, pins and notifications

The host owns placement. Derive the layout once from the saved edge and target display before the first visible frame. Use the same edge while the overlay is hidden. Keep screen coordinates and normalized saved anchors physical. Mirror only the defaults tied to rail placement.

| Surface | Bottom rail | Top rail |
| --- | --- | --- |
| New pin without a saved position | Prefer upper right | Prefer lower right |
| Previously positioned pin | Restore its saved monitor and coordinates | Restore its saved monitor and coordinates |
| Notification banners | Prefer upper right, newest at top, grow down | Prefer lower right, newest at bottom, grow up |
| Notifications and Task Switcher panels | Open above the guide, Up enters | Open below the guide, Down enters |

**Pins.** [PinnedPlacement](../../src/OverlayFrontend.WinUI/Shell/PinnedPlacement.cs) currently defaults to the primary display with a 16-DIP upper-right inset. [PreparePinnedPlacementAsync](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.PinnedAppearance.cs) avoids other visible pins. Reuse it for widget, media and browser popup pins. For new pins, prefer the invoking display when known, keep the inset, and include measured rail and guide bounds in collision checks. Use the existing monitor fallback if necessary. Resolve the final position before showing the peer. Never save a provisional position. Keep existing monitor, DPI and collision safeguards for restored pins. A rail change alone must not move or resave pins, change click-through, or mirror manual D-pad adjustments.

**Conflicts.** On desktop reveal, respect a saved interactive pin under the pointer and avoid competing click targets. Suppress automatic reveal there during interaction or adjustment. Keep explicit access available. Review [peer ordering](../../src/OverlayFrontend.WinUI/Shell/PinnedWidgetWindow.cs) for the separate dock window. [Adjust pin](../../src/OverlayFrontend.WinUI/Shell/PinnedAdjustmentToolbarPlacement.cs) currently tries above first. Prefer a free side away from the occupied rail and guide while keeping the toolbar next to its pin. Do not reposition a saved pin just to fit the toolbar.

**Banners.** Extend [placement](../../src/OverlayFrontend.WinUI/Notifications/NotificationPlacement.cs) and [rendering](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.NotificationBanner.cs) together. Keep a valid corner while the stack changes height. Measure up from the lower edge for a bottom stack, animate from that edge and keep text upright. Preserve newest-first inbox ordering, visibility rules, deadlines and accessible reading order. Do not flip an existing stack merely because the overlay opened. Prefer the opposite horizontal corner on the same edge if a pin occupies the first choice. Account for the desktop dock even with the overlay closed. Retain the current allowance for banners over expanded content. The last fallback currently discards all obstacles. Protect the rail, guide, pins, adjustment tools and open menus throughout fallback. Show fewer cards or use the existing queue and expiry behavior if space runs out. Keep unshown entries available in the inbox.

### Other edge assumptions to check

| Source | Required behavior and regression risk |
| --- | --- |
| [Shell layout](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.ProductionLayout.cs), [presenter](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Switching.cs) and [opening indicator](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Opening.cs) | Swap the 14/24 outer clearances with the rail. Give the overlay layer the actual content origin as well as its height. Align both preparing and active widget surfaces, acrylic and recovery UI. Replace the loading badge's row-zero and bottom-margin assumptions with measured bounds. |
| [Utilities](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Utilities.cs), [bell](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.NotificationBell.cs) and [guide hints](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Guide.cs) | The panel computes space above the icon and assumes Up for entry. Measure the available content below a top rail. Update keyboard and controller paths, keep B returning to the same icon and preserve list order. |
| [Radial chooser](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Radial.cs), [rail menu](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.TrayCommands.cs), [quick actions](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.FavoriteMenu.cs) and [tour](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Introduction.cs) | Move the wheel's 12-unit inset to the rail-facing edge. Prefer downward flyouts and tips for top rail controls. Place tour cards relative to real targets. Keep wheel sectors and shortcut meanings fixed. |
| [Settings](../../src/FirstPartyWidgets/SettingsWidget/SettingsPresentation.cs), [controls](../users/controls.md) and [customization](../users/customization.md) | Replace bottom-only horizontal alignment labels and fixed Up instructions when implementing. Keep existing stored horizontal choices. |
| Independent surfaces | Leave floating keyboard placement, fullscreen media controls, artwork alignment, widget-local menus, internal scrolling and pin snap directions unchanged. Recheck bounds after exiting fullscreen and when changing monitors. |

Extend [pin geometry tests](../../tests/WinUiShell.Tests/PinnedPlacementTests.cs) and [notification tests](../../tests/WinUiShell.Tests/WidgetNotificationTests.cs) for both edges. Record cold launch, first pin, saved pin on the rail edge, simultaneous banners, stack expiry, pin adjustment, overlay and dock opening, rapid edge changes, missing monitors, mixed DPI and reduced motion. Check the first frame for a wrong-corner flash. Test blocked corners and confirm that input reaches the intended surface. These are host changes of moderate complexity. No new placement contract for widget authors is expected.

### Motion tuning and acceptance

| Motion | What to tune and verify |
| --- | --- |
| Hover, press and focus | [Icon geometry](../../src/OverlayFrontend.WinUI/Shell/ProductionShellGeometry.cs) lifts upward and reserves bottom space for the selection mark. For Top, lift toward the content below. Recalculate space for the mark, badges, dots and focus ring. Preserve native hit targets and upright artwork. Check compact, wide and grouped tiles at both ends, including rapid mouse reversals. |
| Widget switch and content resize | [Resize motion](../../src/OverlayFrontend.WinUI/Motion/WidgetSurfaceResizeMotion.cs) anchors both layers at the bottom. Anchor the widget and acrylic to the same rail-facing edge. For Top, keep the top steady while height grows downward. Preserve horizontal alignment and lateral switching. |
| Overlay, guide and popups | Retain the existing [visibility fade](../../src/OverlayFrontend.WinUI/Motion/OverlayVisibilityMotion.cs) for ordinary openings. Tune any edge-relative movement of the guide, menus and utilities toward the content. Leave widget-authored transitions, horizontal centering and radial motion alone unless a recording demonstrates a problem. |
| Desktop reveal and return | Slide down from Top or up from Bottom. Expand inward on widget entry and reverse toward the same edge on return. Avoid double fades, repeated magnification and centering jumps. Interrupt from the current visible pose. |

Record both positions at 60 and 120 Hz where available. Compare normal speed and slow motion for clipping, wrong-way travel, jumping backgrounds, duplicate frames and focus loss. Check high DPI, narrow screens, wide live icons changing size, rapid reversals and a position change during motion. Respect reduced motion and disabled animations. Use existing motion settings first and tune distances, easing and duration from recordings.

| Consumer | Planned coverage |
| --- | --- |
| Host and Settings | Add the preference and validate both layouts, focus routes, groups, utility lists, flyouts, recovery and radial fallback. |
| Playnite, Capture Library, Discord, Browser | Test nested scrolling and poster sections, multiselect, chat entry and browser focus with controller and keyboard. Confirm no early exit. |
| Spotify, YouTube Music, Media Sessions, Performance Monitor | Test live artwork and badges, short and expanded surfaces, resizing and continued playback. |
| Remaining shipping widgets, SDK examples and templates | Review for directional assumptions before changing shared routing. No widget migration expected. Check mouse, keyboard and controller switching on native surfaces. |

### Verification · 17 December 2026

Implemented the overlay setting independently of the desktop dock. Both edges passed the isolated WinUI scenarios for Settings round trips, widget switching, utility panels, overlay visibility motion, notification stacks and pin placement. Controller checks used normalized frames in the production input handler. Keyboard checks used Windows input and UI Automation. Visual review covered recorded widget transitions and the Settings layout. The original switch check expected a directional widget exit, which was intentionally rejected. A second failure reproduced on both edges when a same-ID replacement allocated a fourth native presenter. [Surface retention](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Retention.cs) now frees a non-displayed slot first. Both recording runs completed with the committed surface visible and within the three-surface limit.

Physical controller testing, mixed-monitor hardware and high-refresh frame pacing remain unverified. The [edge experiment](#stage-1--edge-and-focus-experiment) led to an opt-in preview. The later motion pass added a two-window handoff. For compatibility with older hosts that reject unknown settings, selecting Bottom omits the new preference on disk.

## Desktop settings and taskbar coexistence

**Discoverability decision.** Expose **Desktop dock (preview)** directly on **Settings → Appearance**, under **Rail and dock**, following the shared position and appearance controls. Show a short description, actual status and a separate **Test reveal** action. Keep order, groups, dividers, spacing and advanced layout in Customize. The Settings widget should use one host-owned preference and the same availability result as Introduction and the notification-area commands. Avoid another copy of the enabled flag.

**Defaults under review.** Keep the current opt-in and bottom rail for now. Recommend a skippable choice in the existing [Introduction appearance step](../../src/OverlayFrontend.WinUI/Shell/IntroductionCard.cs) with a short animated example. Offer **Overlay only** and **Overlay + desktop dock**. If the current edge is available, keep it. If the default bottom is occupied and top is free, offer **Use top for both** and show both positions before confirmation. Explain that Windows keeps its taskbar. Skipping, cancelling the preview or declining a move leaves the original setting intact. Never change existing profiles on update or on monitor changes. Revisit a default-on policy after measuring accidental reveals and first-run completion.

| Edge state | What to show |
| --- | --- |
| Bottom taskbar visible, auto-hide off | Reveal at the physical edge and place above the work-area inset. Mirror this at the top. |
| Bottom taskbar auto-hidden | Keep the full measured tray thickness during reveal, dwell and handoff. Respect independent auto-hide owners. |
| Side taskbar or another dock | Respect side insets and check the chosen edge on its own monitor. No invisible strip over another app. |
| Both edges blocked | Keep overlay shortcuts working. Explain the conflict. Offer optional keyboard-only access if Windows grants it or leave the dock off. |
| Successful preview | Deliberately reveal and dismiss at the chosen edge. Commit only after confirmation and release trial resources on cancel. |

When enabled, offer display choice, reveal gesture, optional keyboard shortcut and fullscreen behavior. Keep per-app exceptions and timing under Advanced. Retain **Pause desktop dock** and **Turn off desktop dock** on the notification-area menu even when the widget service is down. Keep startup at sign-in independent.

### Edge selection and coexistence

Use the overlay's chosen rail edge by default. Explain the selected monitor and edge in **Test reveal**. Try the top edge first on the measured setup, where Explorer owned bottom auto-hide and Windows reported no top owner. Recheck on each monitor. Never silently relocate a user's overlay when input changes or registration fails.

- Check the [work area](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-monitorinfo) and [auto-hide owner](https://learn.microsoft.com/en-us/windows/win32/shell/abm-getautohidebarex) on the chosen edge. A null result also occurs on failure. A visible taskbar can occupy the physical edge without owning auto-hide.
- The widget dock never takes the exclusive Windows auto-hide slot. Check the owner before revealing and periodically while visible. Refresh on work-area and shell changes. Only a dedicated validation window may register an auto-hide edge to simulate a later taskbar claim.
- When the edge is occupied, keep ordinary overlay access working. Offer an explicit switch to a free edge or shortcut-only desktop access. If both edges are unavailable, explain why. Respect side insets, adjacent monitors and replacement docks. Allow a manual clearance for floating docks invisible to the shell. Never trap the pointer, intercept taskbar clicks or change Windows settings.
- Observe the physical edge passively and separate it from dock bounds. Leave the corridor between the two available to native taskbar clicks. Never reserve that space or move the pointer.

Measure minimum, intermediate and maximum heights at each DPI, text scale and icon size. Keep space for focus and magnification. Omit the controller guide on the desktop. Windows keeps Start, running windows and its system tray.

### Opening a widget from the desktop dock

Proposed host behavior, medium complexity. On click release, capture the widget identity, source display, rail bounds and selected tile position. Open directly on that display. [Overlay placement](../../src/OverlayFrontend.WinUI/MainWindow.Overlay.cs) already uses the work area. Measure the final rail there, respecting persistent obstructions and any user clearance. Expand inward from the selected edge. Use the measured difference between the two rectangles, keeping the edge steady where possible. Do not move the target during a press.

Aim for one 210 ms ease-out. Begin the overlay rail at the desktop rail's position, switch presenters on the first matching frame and reveal the widget, backdrop and guide together. Preserve live artwork and the selected tile, fading in additional controls. Keep one hit target and suppress any second entrance or centering animation. [Dock motion](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DockMotion.cs) can cancel on layout changes, so test this separately from ordinary selection changes. Skip motion when disabled. Test immediate dismissal, cold starts, persistent taskbars, different display scales and changes in tile count. Closing the overlay must not immediately retrigger reveal under a stationary pointer.

#### From a tall dock to a single row

1. On release, snapshot source rectangles in screen coordinates keyed by stable item identity and destination group. Freeze order, live sizing, hover magnification and the chosen tile. Measure the single-row destination before animating. Preserve the top edge for a top rail and bottom edge for a bottom rail.
2. Let both icons in a pair move directly to their own slots at the same time. Keep glyphs upright and at native size. Contract the shell toward its edge while the lower icon moves up and sideways on a top dock. Mirror the vertical motion on the bottom. Fade secondary labels and actions early. Carry artwork, progress, selection and badges through the transition. The chosen item is the visual anchor. Clamp or scroll the destination first to keep it visible, then suppress competing auto-centering.
3. Match only shared identities in a custom layout. Map a visible child to its destination group where applicable. Fade unmatched items in place. Keep flyout actions associated with the owning tile. Close the panel as the target widget enters. Never morph unrelated icons, teleport across monitors or give two windows input at once.
4. Reverse from the current frame only for an eligible pointer return. Otherwise use normal dismissal. Cancel stale transitions on topology, visibility, catalog or ownership changes. With reduced motion, missing geometry or cold destinations, use a short dissolve or cut to final positions. No wait on a widget worker just to play motion. Verify recordings on both edges, including repeated open and Back, selected items near scroll boundaries and a stationary pointer.

### Closing the overlay

Decide once from the actual dismissal action and the pointer position on the displayed rail before it moves. Closing a menu, dialog or a widget subpage leaves the overlay open. Desktop dock disabled preserves the existing overlay behavior.

| Event, in priority order | Result |
| --- | --- |
| Return to fullscreen content, lose foreground to another app, lock, suspend or remove the display | Hide both surfaces. Yield immediately where focus, display or session safety requires it. Cancel any pending return to the desktop dock. |
| Controller dismissal, Escape or keyboard toggle | Dismiss both, even with the pointer parked on the rail. |
| Mouse dismissal over the rail on an eligible display | Fade out widget, backdrop and guide together. Contract and return the rail to its measured desktop position, moving only by the measured difference. Retain live artwork and stay visible while hovered. |
| Mouse dismissal elsewhere, including a backdrop click, or unknown close reason | Slide the rail out with the overlay and leave the desktop dock hidden. |

- Give the pointer **300 ms after the return motion finishes** to follow a displaced rail. Cancel the timer on entry. If the pointer stays outside, dismiss once without another delay. Keep the gap click-through. Never move or capture the cursor. Reduced motion skips the animation and preserves the grace period.
- After full dismissal, require a fresh approach. If the pointer is in the activation band, wait for exit and re-entry before starting another dwell. Layout changes and newly exposed windows do not count as mouse movement. Explicit opening shortcuts still work.
- Test closing halfway through opening, reopening during return, following the rail slowly, holding the pointer still through Escape and controller dismissal, and switching to a fullscreen app during the grace period. Only the current transition may complete. Verify a single visible rail, one action per click and no residual input or animation on dismissal.

**Host responsibility, medium effort.** [HideOverlay](../../src/OverlayFrontend.WinUI/MainWindow.Overlay.cs) currently has no dismissal reason. [Backdrop handling](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.ProductionLayout.cs) excludes the rail, and [TrayItemClicked](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.xaml.cs) selects a widget or opens a group. Source inspection suggests that hover alone cannot express a deliberate return. Carry the originating action through deferred closes and use the existing visibility version to reject stale completions. Keep this internal to the host.

**Proposed mouse gesture to test.** With desktop dock enabled, clicking the already-open widget's tile again could collapse the overlay to the dock. Limit the trial to a direct mouse click at the widget root. Exclude group buttons, open menus, modal flows, reordering and pending switches. Preserve keyboard and controller selection. Check for conflicts with returning focus to the widget before adopting this gesture.

## Windows coexistence

Keep the Windows taskbar, notification area, search, desktop switching, system shortcuts and other docks independent. Do not reserve work area or override another owner's edge. Keep Pause and Turn off accessible from the WidgetRail tray even when the edge is unavailable.

## Interaction contract

| User action | Result |
| --- | --- |
| Approach the chosen edge with the mouse | Trial values are 240 ms dwell, 180 ms inward slide and 300 ms leave grace. Measure accidental triggers before making these defaults. No focus, activation, work-area resize, input suppression or backdrop. |
| Leave and immediately return | Reverse from the current animation position. Retain the dock across gaps to its menus, group picker and tooltips. After deliberate dismissal wait for the pointer to leave the trigger area before rearming. |
| Move over a widget | Magnify and label it. No widget selection, thumbnails, media activation or window switching on hover. |
| Click a widget | Capture its stable ID, transfer the rail to the normal overlay on that display, enter the widget once and reveal the matching tile. No double rail, intermediate previous widget or duplicate guide. Use the dismissal rules above when leaving the overlay. |
| Right-click | Offer the current widget's available commands and panels. Recheck authority before dispatch. |
| Invoke the optional keyboard shortcut | Explicit focus mode with arrows, Home/End, Enter/Space, Shift+F10, Tab between sections and Esc to unwind. Return focus on dismissal only if the user has not moved elsewhere. Detect shortcut conflicts and preserve Shift+F1. |

A passive dock has no global keyboard capture. Hover must never pause a game by opening the overlay. Clicking a widget still has the normal overlay's foreground behavior. An explicitly opened menu may take focus. Suppress automatic reveal while dragging files, resizing, holding mouse buttons, using a captured or clipped pointer, on secure desktops, and by default over fullscreen content on the target screen. Recheck eligibility just before showing. Use window bounds, foreground state and [Windows presentation hints](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ne-shellapi-query_user_notification_state) as signals. Include per-app exclusions and an explicit shortcut. Avoid game-specific heuristics and any Playnite dependency.

## Host design and consumer review

The following are source findings and proposed responsibilities. Desktop-dock behavior has not been measured.

| Area | Existing behavior and risk | Plan and effort |
| --- | --- | --- |
| Rail presentation | [Dock](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Dock.cs) and the desktop peer use separate native roots. | Share widget identity, tile paint, groups, sizing and motion policy. Keep focus scopes separate. |
| Saved layout | [RailPreferences](../../src/PlatformSettings/RailPreferences.cs) validates widget IDs and groups. | Compose desktop preferences with existing widget order. Reject duplicates, preserve unavailable entries and commit atomically. |
| Desktop surface | [PinnedWidgetWindow](../../src/OverlayFrontend.WinUI/Shell/PinnedWidgetWindow.cs) demonstrates independent native placement. [OverlayShellPage](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.xaml.cs) ties input and worker activity to overlay visibility. Pretending the overlay is open can wake widgets and change controller ownership. | High. Own a small peer window outside overlay visibility. Use [nonactivating placement](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos), keep hidden pixels out of hit testing and support explicit keyboard entry. Share the running process and bridge. No new WebView, controller reader or second worker per widget. |
| Widgets and SDK | Spotify, YouTube Music, Playnite, Discord, Performance Monitor and Media Sessions publish visuals. The host also owns [replay](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.ReplayCoordinator.cs) and [controller profile](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.WidgetStatus.cs) indicators. Stale artwork or background animation can undo prior performance work. | Reuse existing declarations and lifecycle. Static widget icons immediately when no valid live state exists. Do not wake stopped workers for decoration. Request live animation only while actually revealed. Review all publishers, other widgets, SDK Gallery and templates. |
| System integration | [SystemTrayIcon](../../src/OverlayFrontend.WinUI/SystemTrayIcon.cs) already handles Explorer restart. [Utilities](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Utilities.cs) provides task controls. WidgetRail notifications and Windows tray icons are different inventories. | Medium to high. Expose WidgetRail controls and verified native entry points. Preserve access to Windows Start/Search, notification area and system flyouts through Explorer. Track jump lists, shell badges, third-party tray icons, progress, virtual desktop controls and Show desktop as separate parity decisions. Do not promise them until verified. |

### Runtime and failure handling

1. **Startup.** Load validated settings, then project the widget catalog when available. Keep shell activation independent of expensive widget data. Preserve the latest requested destination and show the host's recovery path if the service is unavailable.

2. **Detection.** Use the event-driven detector. Compare it in tests with adaptive [cursor-position sampling](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getcursorpos) only while enabled. A transparent sensor that intercepts clicks fails. No global keystroke logging, permanent per-frame timer or event-by-event enumeration. Stop on lock, suspend and shutdown. On wake, rebuild bounds before accepting input.
3. **Widget activity.** Use existing subscriptions. Refresh membership when widget activity changes. Defer reflow during a gesture or popup and release transient selections when hidden.

4. **Displays.** Start with a single visible dock on the pointer's display, with an option to restrict it to one monitor. Never open duplicates. Use per-monitor work areas and DPI, including negative coordinates, stacked displays, rotation, RDP and hot unplug. Freeze ownership during a click or popup. Reposition on topology changes and Explorer restart.
5. **Lifecycle.** Disabled → armed → dwelling → revealing → visible → dismissing. Menus, keyboard focus and reorder hold visibility. Fullscreen, lock and overlay takeover invalidate pending shows. A settings change or monitor removal cancels stale callbacks. An app crash must leave Windows usable. The default configuration changes no Explorer state and requires no recovery helper.

## Decisions to validate before building the full dock

The first prototype can proceed with the following assumptions. Keep experiments local until the relevant behavior is demonstrated.

| Question | Starting recommendation | Decision point |
| --- | --- | --- |
| Can the dock reveal without stealing clicks? | Compare edge dwell on a free edge and a shortcut using a disposable window. Keep the shortcut available if an edge is unreliable. | Stage 1. Test fast crossings, an always-visible taskbar, auto-hide, a second dock and adjacent monitors. |
| How does the user return to the dock? | Trial the active-tile click described above with the same icon in both surfaces. | Stage 2. Confirm an intentional return is reachable and ordinary navigation still works. |
| What belongs on each surface? | Always use the overlay order. Height and stacking follow the chosen content automatically. Live formats and extra widget controls are desktop preferences. | Verify narrow and wide layouts, including overflow. |
| How much extra background work is acceptable? | Baseline the current closed overlay. Keep discovery lazy and stopped widgets asleep. Measure idle cost with the feature off, armed and visible. | Stages 0 and 1 selected event-driven detection. Retain adaptive sampling as a test comparison and measure extended idle cost. |

## Desktop dock design review · WinUI and Impeccable

**Planning only.** The job is to find a familiar WidgetRail destination, see what is happening and perform one action without losing the current app. Preserve the themed material, user order, group mosaics, column separators, compact idle icons and the single-row overlay. Keep the existing edge dwell and dismissal grace as the baseline. No Windows app shortcuts, new appearance settings or extra controller stops.

### What the user should be able to predict

| Target | Rest and hover | Result |
| --- | --- | --- |
| Widget or card body | Artwork identifies the widget. A quiet hover fill follows the launch area. A delayed tooltip names the destination and supplies truncated information. | Open that widget in the overlay once. |
| Inline action | A recognizable glyph or short verb. Highlight only the target under the pointer. Keep its hit area independent from the glyph size. | Perform that action in place. Keep focus in the current app wherever Windows permits. |
| Panel opener | Name the panel and use the same inward chevron on inline and standalone openers. Show an expanded state while it owns the flyout. | Open the anchored controls. The main tile remains the launch target. |
| Group | Keep the member mosaic. In the menu, pair each member's icon and name. Distinguish the secondary panel action from launching the member. | Choose a widget or its controls. Dismissing a child menu returns to the parent, and dismissing the group leaves the underlying app alone. |

Use the existing theme's surface, text, muted text, selection and focus colors. Keep focus outlines for actual focus. Preserve native Button and MenuFlyout behavior, accessible names and enabled states. Use a single card edge and one level of hover fill. Avoid nested outlines, more permanent labels on ordinary icons and a global restyle of the overlay.

### Priorities and acceptance

1. **P1 · Make every choice usable.** Resolve the two-row popup constraint below before changing menu cosmetics. The [panel host](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs#L245) also uses a fixed 352 DIP content width and a 520 DIP scrolling limit. Measure the available space after the heading and margins. Let long device names wrap or reveal the full name on hover and keyboard focus. A four-item group should show four complete rows when space permits. Never scroll the dock behind a device list.
2. **P1 · Make outcomes visible on every route.** In the [context menu](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs#L143), a compact tile without a command bar awaits the command and discards its result. [Inline commands](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs#L119) can replace the whole row with a truncated message. This is a source finding. Route both through the existing command checks and a common host feedback policy. Keep the delayed indicator on the invoked action, visually and accessibly mark conflicting actions unavailable, and restore the current state on completion. A changed transport glyph is sufficient success feedback. For Save replay, confirm the save specifically. Show a readable failure and next step on the originating card or in an anchored status for compact items. Announce once. Do not reopen a dismissed dock, execute a stale offer again or deliver a late result to a replacement tile. Test slow, rejected and interrupted commands on both routes.
3. **P2 · Distinguish launch, panel and command.** The existing bottom layout capture shows adjacent Audio Mixer and Master output panels using identical speaker glyphs. The [manifest](../../src/FirstPartyWidgets/AudioMixerWidget/manifest.json) supplies both labels and glyphs. Use distinct widget-supplied names such as “Mixer levels” and “Master output” and include the parent widget in the tooltip and accessible name. The current glyph set lacks a mixer-sliders symbol. Keep the volume glyph for now and check how to distinguish the two in icon-only mode before proposing a glyph extension. The host should show the panel name instead of “Controls” when it adds information. Keep “Open Audio Mixer” in the flyout. Verify narrow icon-only presentation, grouped access and optional extra shortcuts. Do not silently remove user-selected shortcuts.
4. **P2 · Use height for information.** Apply the music and monitoring compositions below. Keep one launch region and independent native controls. Freeze slot geometry during a press or menu. When a track pauses or measurements disappear, stop decorative motion and preserve a recognizable destination. Avoid empty colored slabs. Solve centered hover, glyph clipping and unobscured tooltips in the same pass.
5. **P2 · Reveal overflow and explain fallback.** The [scroller](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs#L68) hides its scrollbar and moves immediately by a fixed multiple of wheel delta. When more content exists, add a subtle cue only at the scrollable ends, with an explicit high-contrast equivalent. Keep it out of hit targets. Preserve precision scrolling. Test reversals, partial columns and bringing a focused tile fully into view. In [dock settings](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs#L27), distinguish the saved preference from the effective layout when scale, space or edge ownership intervenes. For example, “Compact view at this text size” or “Bottom edge in use · Try Top in Appearance”. Retain the saved preference. No new toggle.

### Evidence and verification plan

- Reviewed the supplied captures and existing native top and bottom layout, mixer and return captures alongside the current source. The visual defects below are visible in captures. Command failure, keyboard and overflow risks are inferred from code. No new app run, instrumentation or user-profile change in this review.
- The primary strengths are stable ordering, the ability to use a widget without entering its full page and the recognizable combination of artwork and live data. Moderate cognitive load comes from weak visual grouping, ambiguous primary actions and overlapping choices. The five or six tile format choices need one-line outcomes. Groups can combine more than four launch and panel choices. Preserve recognizable order and pair related entries.
- **Alex, frequent user.** Pause music, change output, then save a replay without entering the overlay. Verify no displaced button, silent rejection or accidental launch. **Sam, keyboard and large-text user.** In explicit keyboard mode check native focus order, selected option visibility and Escape at each flyout level. [Commands](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs#L75) currently skip tab stops. Verify the native context-menu route before assuming keyboard equivalence. Keep passive hover nonactivating. **Jordan, first visit.** Distinguish launch from panel access without instructions and identify a hidden continuation of the dock.
- Heuristic assessment before changes, each scored out of four. Status 2, familiar concepts 3, user control 3, consistency 2, error prevention 3, recognition 2, efficiency 3, visual clarity 2, error recovery 1, guidance 2. Total **23/40**, acceptable with significant improvements needed. This is a design judgment, not a runtime metric.
- Run the same tasks at both edges with and without tall content, narrow and ultrawide, at 100%, 125% and 150% DPI plus enlarged text. Include light, dark, Asphodel Ember, Windows contrast and reduced motion. Capture idle, hover, press, slow action, failed action, menu, transition and settled states. Test a stationary pointer during background updates, monitor changes, closing while an action completes and reopening on a different widget.
- Host fixes cover every tile and existing tray consumer in the matrix below. Only provider content and labels belong to widgets. Defer a new SDK contract until two native prototypes demonstrate a layout the current tree cannot express. No web detector or browser overlay applies to this native WinUI surface. The plan is the sole review record while implementation is paused.

## Original design findings and acceptance criteria

### Bright flash when crossing inline controls

- Confirmed in the 30 fps recording. Spotify Pause briefly brightens at 1.03–1.13 s, before any tooltip. At 2.13 s both Pause and Next brighten as the pointer crosses between them. At 5.60–5.70 s the same effect crosses from YouTube Music Previous to Spotify Next. The surrounding dock, cover and moving waveform remain present.
- Likely host cause, pending a native comparison. [DesktopDockCommands](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs#L83) uses [ShellChromePalette.PaintButton](../../src/OverlayFrontend.WinUI/Shell/ShellChromePalette.cs#L17) for an opaque resting fill. WinUI 2.7.2 DefaultButtonStyle transitions the presenter background over 83 ms to a translucent white hover brush in dark mode. The intermediate fill can be brighter than either endpoint. Neighboring enter and exit transitions overlap. This is separate from hover alignment and the overlay return gap.
- Compare a dock-only consistent set of themed rest, hover and pressed brushes against disabling just the background transition. For unified cards, keep a stable base and fade a single themed highlight by opacity. Preserve native focus, contrast, disabled and pending states. Compare the existing [utility command resources](../../src/OverlayFrontend.WinUI/Shell/ShellUtilityPanel.cs#L89) before introducing any new styling API. Leave other shell controls unchanged.
- Verify entry, sustained hover, exit and rapid reversals across buttons with and without tooltips. Compare both music widgets, replay, Discord, Media Sessions, YouTube and panel openers in light, dark, high contrast and reduced motion. Check frame by frame that fill brightness stays between the intended endpoints, the icon stays legible and pointer movement never invokes a command.

### Center artwork inside the desktop hover highlight

- The screenshot shows the hovered music note sitting low in the lower slot of a stacked column. Separate from the clipped Settings glyph. [DesktopDockStrip.Add](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs#L168) magnifies the tile inside a stationary button. [ArrangeIcon](../../src/OverlayFrontend.WinUI/Shell/ProductionShellGeometry.cs#L30) also shifts the artwork to reserve space for the overlay selection mark, mirroring the offset for the top rail. With 40 DIP icons, a 56 DIP stacked slot and 40% magnification, the calculation gives a 3 DIP downward shift at the top edge, about 4 physical pixels at 125%. This is a source prediction pending native measurement.
- Plan a centered desktop hover mode in the shared host geometry. Keep hit targets and the highlight stationary, scale artwork about the center, and fit it to symmetric insets. Calculate badge positions from the same geometry. Preserve overlay selection clearance and its existing lift. No SDK or widget change expected.
- Compare hover entry, rest and exit on both edges for both rows, unpaired icons, groups, wide tiles and cards. Check the visible gap on each side using a circular icon at different zoom and DPI settings. Verify the tooltip does not obscure the hovered icon or neighboring controls.

### Clipped Settings gear in control groups

- The screenshot shows a clipped gear beside the intact Catalogue bag. [Settings](../../src/FirstPartyWidgets/SettingsWidget/manifest.json) uses the Segoe Fluent Settings glyph. Catalogue supplies a package SVG. Both enter the shared [group renderer](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.cs#L57).
- Likely host sizing issue, inferred from source. Group creation and resize set the font size to the entire member square. Standalone glyphs use 85% of their square. The tighter fit leaves little room for glyph metrics and rounding in a small, potentially fractional slot. Confirm with native bounds and screenshots before choosing a scale.
- Plan to centralize member sizing on creation and resize, keep SVGs at their intended size and center font glyphs with enough inset. Compare mixed groups of one to four members on the overlay rail and desktop dock at small and large icon sizes, 100%, 125% and 150% DPI, before and during magnification. Verify full gear teeth, unchanged SVG sizing and stable alignment. No widget or SDK change expected.

### One card per live tile and a full-height Performance Monitor

**Evidence and ownership.** The supplied music screenshot shows an independent content pill and three filled controls. Performance Monitor shows a short graph strip inside a much taller hover surface. Source review points to [DesktopDockStrip.Add](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs#L97) reserving 40 logical pixels for controls, [DesktopDockCommands](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs) painting buttons separately and [the wide surface](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.Wide.cs#L105) capping content height at 56. These are host decisions. [RailIcon](../../src/WidgetProtocol/RailIcon.cs) offers compact and wide passive trees. The SDK lacks a tall layout or placement for inline actions. Native measurements and comparisons are pending.

**Host first.** Use one themed surface with one outer radius, consistent internal padding and a shared hover treatment. Keep launch and each command as independent accessible targets. Give individual controls visible hover, pressed, pending, disabled and focus states without permanent filled boxes. Keep geometry stable during refresh. Derive a content rectangle from the actual slot and offered actions. Leave the short overlay rail intact. Avoid stretching an existing short design.

**Examples to compare.**

- Spotify and YouTube Music. Show cover, title and waveform above a single row of three unboxed, evenly spaced transport glyphs. Use a subtle separator only if needed for clarity. Tapping artwork opens the widget. Tapping a command never launches it. Preserve existing pause and resume behavior.
- [Performance Monitor](../../src/FirstPartyWidgets/PerformanceMonitorWidget/PerformanceMonitorWidget.cs#L47). Prefer two vertically stacked lanes, each with the metric name left, prominent aligned percentage right and a full-width history plot below. Use both rows for data with no action footer. Use existing GPU and CPU readings, graph ranges and samples. When only one metric is available give its graph the whole card. Never invent zeroes or increase collection demand. Compare against two side-by-side columns for wide slots.

**Avoid baking one design into the SDK.** First test whether existing declarative layouts can fill a measured slot. If composition needs to change with height, prototype an optional bounded tall variant in the existing activity report, using SDK layout elements and WRSS. For author-placed commands, evaluate declarative references to existing tray action IDs. The host owns targeting, current-offer validation, permissions, focus, feedback and dismissal. Do not allow arbitrary input in passive icons. Keep default rendering for older widgets and compact surfaces. The shared card treatment is a small to medium host change. A new variant and action placement involve medium to large SDK, protocol, validation and renderer work. Decide on that extension after comparing the two real designs.

**Checks.** Compare screenshots at both edges and multiple scales. Include long titles, missing artwork, pause and resume, changing CPU/GPU values, missing sensors and reduced motion. Verify no nested backgrounds, clipped labels, lost click targets, extra hidden work or jumps during handoff. Check Discord, YouTube, Media Sessions, Capture Library and Audio Mixer for default control styling. Other passive icons, templates and examples should remain compatible.

### Dock menus show only two options

- Evidence from both user screenshots. The group chooser and Audio Mixer output list show about two rows with the second row partially cut off. Long device names also truncate. Native reproduction is pending.
- Likely host cause. [NativePopupTheme.Apply](../../src/OverlayFrontend.WinUI/Presentation/NativePopupTheme.cs#L169) caps menu height at the XAML root height minus 32 logical pixels. The desktop root is only as tall as the dock. [Group menus](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs#L287) already allow placement outside the root. [Widget selects](../../src/OverlayFrontend.WinUI/Presentation/WidgetViewPresenter.Controls.cs#L74) use the same presenter policy and need a separate check of native root constraints.
- Plan only. Measure the actual anchor, root and usable work area on the current monitor for both menu paths. For dock popups, size to content within available space on the opening side, allowing nested menus outside the dock root. Prefer opening inwards, flip if needed, account for DPI once and scroll only on overflow. Give long output names enough width to distinguish devices. Keep normal overlay and pinned menus within their intended bounds. No widget-specific row counts.
- Verify short and overflowing groups, right-click menus and nested selects at both edges, on mixed-DPI monitors, at compact and expanded heights with enlarged text. Check the selected row is visible, wheel scrolling, outside dismissal, focus return and that interacting with the popup keeps its parent dock open. Compare screenshots against both reported examples.

## Implementation log · Current worktree

### SVG controls and pinned views · local candidate

The speaker on Deafen came from the Discord manifest. The former [command renderer](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs) only accepted a font glyph, and panel menu items used a direction arrow. The host now resolves the same package asset and fallback pair used by [WidgetIcon](../../src/WidgetSdk/WidgetIcon.cs), through the existing authority checks, cache, native tint and raster paths. See [authoring examples](../developers/tray-quick-actions.md#desktop-dock-controls). A changing label retains the image. Closing menus, hiding a bar or changing the asset retires its lease. Older hosts with strict manifest parsing need the host update before a widget uses the new fields.

The duplicate-view error came from checking pinned selection only after opening the flyout. [Desktop dock](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs) now checks persistent pin slots before offering a layout. The final [selection guard](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopPanel.cs) still checks for races. Independent layouts stay available. An open flyout does not count as a persistent pin.

| Consumer | Status |
| --- | --- |
| Discord WebView | Migrated Mute, Deafen, Voice chat and Participants to existing tinted package assets. Both states keep their action labels. Default profile updated to local package 0.1.0.85. No live call driven. |
| Audio Mixer | Both independent layouts use the shared availability policy. A real pin disabled one saved shortcut and hid its menu entry. The second layout remained available. Unpin restored the shortcut. |
| Spotify and YouTube Music | Contextual panels use the shared policy. Playback and pin publication unchanged. Live account checks remain. |
| YouTube, Media Sessions, Capture Library | Glyph-only commands still use the original renderer. No artwork migration required. |
| Other widgets, templates and examples | No additional dock command or panel declarations found. Existing passive icons and in-widget controls are unchanged. |

Tests passed for Discord (1,105), SDK (205), SDK compatibility (17) and shell (453). Native top and bottom prepared-icon runs used the Power package asset to exercise command and menu rendering, fallback and cancellation. Group tests used Audio Mixer on both edges. Reports under artifacts/desktop-dock are 0b624c5310ab4577a2c2efd45258c8bd, 9e90e69b3fe84388951522ea3888616d, a11d675ae72b4467a18606b961c15171 and a0035aef50104cd8ae09fca565771631. Run the grouped test without a second host owning the same global shortcut. The candidate validated 17 enabled packages. All 20 selections and enablement states were preserved except for the requested Discord version change.

### One-click dock switching · local source

[DesktopDockStrip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs) uses WinUI's OverlayInputPassThroughElement for the dock row on flyouts and menus, following the overlay group picker. The original pointer gesture reaches the target. No synthetic re-dispatch or input routing into the desktop is involved. This applies to all launch and action tiles, group menus and panel shortcuts. Nested widget controls and overlay menus retain their own behavior.

Native runs of Test-WinUiDesktopDock.ps1 with -ClickThrough passed at the top (9722bab128754167bcbf06f8ca996cee) and bottom (0e1cd89a465149a797308421f47532f7). One click switched Mixer levels to Master output, opened a group from that panel, and switched back from the group to a panel. The same worker stayed in use. This test disables the optional keyboard shortcut in the isolated profile to coexist with the running host. Live account actions were not invoked.

### Reopening flyouts · local source

In the 30 fps Mixer recording the heading and empty frame appear roughly 0.2 s ahead of readable controls. Three visible transitions in the corresponding bridge log took 10–11 ms on the same worker. This measures lifecycle delivery only.

- [Strip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs) starts the request before opening the popup and uses one entrance. It remembers one measured panel extent within the strip, keyed by descriptor, panel and width. A non-interactive spacer is replaced on arrival. The live view can shrink as well as grow.
- [Panel](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopPanel.cs) overlaps activation and selection with native popup work, reuses an identical projection, and skips queued revisions already painted. [Status](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.WidgetStatus.cs) skips broad dock refresh for fixed panel providers without offers or pin conflicts. Contextual publication, failures and explicit reports still refresh.
- The native loop exposed a publication racing slot selection. [Presentation session](../../src/WidgetPresentationSession/WidgetPresentationSession.Pinning.cs) now checks and reserves the available slot together within the current layout epoch. Exact displayed selection and ordinary input remain strict. Binding validates provenance without rebuilding the style dictionary. Ordinary pins also use the validation path.
- Retaining an interactive presenter across closes is rejected. Dismissal revokes its selection and widget demand. Reusing prior controls could target a previous account, permission grant, session or worker. Reconciliation remains active within an open flyout. The host continues to request a fresh frame when reopening.
- Consumers reviewed: Mixer levels and Master output exercised natively. Discord voice and participants, Spotify Up next and YouTube Music Now playing use the same host path. Live provider checks outstanding. No other shipping, template or example panel declarations were found. Glyph-only actions and passive tiles do not need an update.

Run Test-WinUiDesktopDock.ps1 with -ClickThrough for mixerReopenMs. The debug clock starts at panel request and ends at presenter Loaded, excluding the remaining animation. Six top-edge opens before (30a6cd4df85e4080ae68b6b6b865d9f9) had a median of 117.6 ms. Six after (8cd6b2a924494d5fb9c1730366b1cfb0) had a median of 112.1 ms. Ranges overlap. The measurement does not establish a reliable speedup. The final bottom run (eac831a9e825429eb16055795faf1e6d) completed six reopens at 120.9 ms median, then timed out switching to the group. Another bottom run timed out opening the group after pinning and a subsequent attempt timed out at fixture startup. Repeat with the desktop idle before sign-off. Earlier bottom run 3e9b6d596df84e69ae6aa55ac98ae0ac passed before the spacer change. 396 presentation-session, 453 shell and 52 mixer tests passed. The mixer focus test now waits for its optional device observations.

### Outstanding review

- Check real call mute and deafen, participant updates, disconnect and media account changes.
- **Live icon handoff** implemented locally. Verify an actual playback resume on both players after deployment. See [the rail implementation log](rail-and-live-icons-plan.md#coordinated-live-updates).
- Verify the latest build through a workday, Explorer restart, sleep and wake, UAC, physical display and contrast changes, fullscreen games and virtual desktop switches. Repeat timing at 60 and 120 Hz. The previous 500-cycle handle test predates these icon leases.
- Candidate follow-ups include returning to the running game from Playnite, profile selection in Controller Mapper, and additional capture and system controls. Keep interactive controls inside the existing command and flyout contracts. A standalone example reusing one command across surfaces remains open.

### Hidden startup, artwork and closing motion

- A native launch with `--hidden` had no bridge or shortcut despite the saved dock choice. [Hidden startup](../../src/OverlayFrontend.WinUI/MainWindow.xaml.cs) now reads the preference and shares the existing startup task with the first shortcut or Show. An enabled dock loads the catalogue and defers the home widget. An ordinary hidden launch keeps the bridge unstarted. [Test-WinUiDesktopDockStartup.ps1](../../scripts/Test-WinUiDesktopDockStartup.ps1) exercises both states without activating the main window. The release checks on both edges observed zero widget starts and exactly one dock window and one bridge when enabled. With the dock off both were absent. The top run checked Ctrl+Alt+F8 registration and release. In two short isolated bottom-edge samples, the enabled frontend used about 208 MiB of working set versus 171 MiB disabled. Peak frontend GPU use was zero during both 11-second samples. The separate bridge process and its memory are excluded from these frontend figures.
- [Playback and game cards](../../docs/reference/widget-activity.md#optional-desktop-card) share their compact image authority. The SDK background option requires a tall layout and the existing single image. The [Playnite provider](../../samples/PlayniteLibraryWidget/PlayniteLibraryWidget.Rail.cs) supplies a bottom caption with the name and elapsed session time. The host crops the image, shades it, and keeps the brand above the text. Missing cover metadata uses the short summary. No second artwork source, polling or Playnite add-on change. A generated fixture with the local cover tested both one- and two-line titles. Use `WRAIL_GAME_ICON_OUTPUT` when running the Playnite widget tests to export game.json, supply cover.jpg in that directory and point `WRAIL_DOCK_CARD_FIXTURES` to it for the `-Cover` run.
- [Tile layout](../../src/OverlayFrontend.WinUI/Shell/DesktopDockLayout.cs) centers short summaries including Discord and Media Sessions at 64 DIP in a taller column. Transport and panel footers, Performance Monitor graphs and authored tall variants retain their height. Templates, overlay summaries and compact-only widgets keep their existing contract. The SDK fallback test verifies a rejected background offer drops the optional fields with the tall variant.
- The user recording showed controls appearing after travel and artwork reverting at 1.90 s. [Transfer rendering](../../src/OverlayFrontend.WinUI/Motion/DesktopDockTransfer.cs) prepares the real destination on the hidden island. New geometry uses the final strip dimensions because the cold window can report a stale extent. Native recordings exposed both a miniature strip and duplicated icons in early experiments. Blend only the visible wide slots while compact icons finish their existing paths. The receiving peer can retain decoded pixels from the identical activity report. On a keyboard entry the dock also preserves the external foreground identity. The second recording showed a flash at 5.73 s over a fullscreen game. The host checks the validated target before choosing motion and retains suppression at physical handoff for any later focus change. The compiled window policy returned false for the running fullscreen game and true for the desktop on the primary display.

### Candidate verification after the game card change

- The release launch runs in artifacts/desktop-dock/startup-b9b3a7f12ca04e46bea553f867f5251c and startup-d51dceb992b6490fa294390bf4f8a464 measured the first hidden dock at 2.30 and 2.32 seconds with no widget worker start. The default profile later launched with one hidden dock window and Ctrl+Alt+F8 registered. A previous open Playnite run used one foreground overlay and one backdrop. Thirty subsequent hidden samples of the previous candidate recorded a mean busiest frontend GPU engine of 0.003% and 672 ms of frontend CPU over 30 seconds. This includes the existing session, excludes the replay encoder and does not isolate the cost of the dock.
- The game caption fixtures are artifacts/desktop-dock/c2d407842bd34828a874e1e60ac445fc and 63de55dfa8cb42709e7c749afb4651bb. They use the Playnite widget's exported layout, a local Steam image and test names and times. The two native transfer runs desktop-dock-top-21270035 and desktop-dock-bottom-21271116 passed 21 checks each. The MP4s are time-averaged from 60 and 57 captured frames. The last screen sample lacked Power, although the settled native panel bitmap contained it. This prompted a follow-up to reuse the radial menu's exact-descriptor prepared icon mechanism for the desktop peer, including tinted package icons.
- Verified all 19 deployed host files and the unchanged native input binary. Playnite Library 0.4.116.1 retained the same add-on archive, four permission decisions and its previous version for rollback. All 17 enabled packages validated. The fullscreen probe in artifacts/top-rail/cover-deploy-2109 used the release binary against the real external window and Windows desktop. It tested the decision, not the complete in-game pointer interaction.
- Regression runs passed 453 shell tests, 313 Playnite tests, 205 SDK tests, 17 SDK compatibility checks, 395 presentation-session tests and protocol parity. These do not replace the real hardware and full-day checks below.

### Spotify transport and panel review

The Spotify tests reproduced a missing toggle immediately after a successful pause. The widget now uses the existing tray-only action for status-only acknowledgements and rechecks the live device on invocation. Media Sessions, YouTube and YouTube Music do not use the Spotify reconciliation state. Their host route and SDK are unchanged. The compact and queue projections use the existing native scroll and grid primitives. Native fixture evidence is in artifacts/top-rail/pin-render-232203666. All 100 Spotify tests and 139 native checks passed. Live provider playback was not changed for testing.

The [selection owner](../../src/WidgetPresentationSession/PinnedPresentationContracts.cs) has one slot per independent layout or one shared slot for the widget. A second consumer can replace the first. Keep the host admission guard. The host now omits occupied slots from menus and disables explicitly configured shortcuts with an explanation. True simultaneous views would need selection lifetime sharing and separate input ownership.

### Returning from the overlay to desktop acrylic

The recorded returns at 4.67 and 7.20 seconds switched from a flat transfer fill to the live desktop material on one frame. The [desktop strip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs) now prepares the final material under a temporary rounded fill, below all icons and actions. [The native window](../../src/OverlayFrontend.WinUI/Shell/DesktopDockPreview.cs) releases that fill over 180 ms after the overlay relinquishes the display. Input resumes independently. Hiding or retiring the strip cancels the animation and removes its layer.

| Consumer | Result |
| --- | --- |
| All desktop cards, groups, separators and shortcuts | Shared host change. Floating acrylic and Minimal can transition. No content opacity changes, worker requests, SDK migration or changes to widget authorship. |
| Solid, reduced motion, high contrast and ordinary edge reveal | No temporary layer. Normal edge placement and the 300 ms leave timer remain unchanged. |
| Overlay-only widgets, pins, templates, examples and panel flyouts | No separate implementation of this window handoff. No change to those surfaces. |

The initial native recording captured the material fade, then the normal leave timer fired because the pointer was outside the returned dock. Retain the visibility assertion at 130 ms after input resumes and check material cleanup separately. Use a contrasting field behind the test dock and inspect the final frames rather than relying on a screenshot after the effect ends.

On the 5120 × 1440 display the final top and bottom native transfers passed 22 checks each (local artifacts/desktop-dock/c58c97371ea344e59a5a8f77b79397c8 and 43d63454698e4b8e8bc1542cd345c478). Both material.txt traces show multiple intermediate colors from the flat RGB 28/28/28 to the settled 90/65/45 against the orange test field. The later movement is normal leave dismissal. Eight prepared-icon runs covered default, high contrast, solid and reduced motion on both edges, including interruption. The 453 shell checks passed.

### Flyout material and entrance

The old native flyout placed an 80% opaque tint over the system backdrop. The compact YouTube Music player also filled its interior with a raised card. The [popup theme](../../src/OverlayFrontend.WinUI/Presentation/NativePopupTheme.cs) now reuses the same DesktopAcrylicSurface as the dock and pins. High contrast and reduced transparency keep opaque paint. The [strip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs) owns the inward entrance, delayed spinner and widget content arrival. The native flyout retains light dismissal and focus. The extra Open button was removed.

| Consumer | Outcome |
| --- | --- |
| YouTube Music | Compact player WRSS lets the material show through on both pins and dock panels. The main widget keeps its raised player card. 48 tests passed. |
| Audio Mixer | Native grouped panel, nested device selector, both extra shortcuts and dismissal passed. |
| Spotify and Discord | Shared host change applies without rewriting their interior styles. Interactive and passive fixture tests passed. Live providers were not driven. |
| Other samples, first-party widgets, templates and examples | No other declared desktop panels. No SDK change. |

Local evidence under artifacts/desktop-dock includes top ef5d49ccc8154e8dbe8ddfac7471836a, bottom 951dac1e732d4610b0403a15c52d4a90 and mixer af24e96ee7a5449d995f596004c49e6d. The native screen captures show the blurred color boundary behind the test panel. The top fade samples span multiple intermediate colors. Six isolated default, enlarged text and high contrast runs passed after an earlier foreground comparison failed. The test measured high contrast fallback directly. Windows power fallback was not forced.

### Opening a different widget from the desktop

The YouTube recording shows stretched controls at 1.90 seconds. The [selection path](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Switching.cs) resized the first incoming frame from a retained widget whose presenter was already hidden. On a desktop launch into a different widget the [opening presentation](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Opening.cs) now hides the old material, mounts the destination for normal readiness checks, centers delayed feedback and fades the final content and paint together. A late publication from a different widget cannot clear recovery. The native failure fixture reproduced that race.

| Entry path | Applicability |
| --- | --- |
| Desktop to a different widget | Shared host change. Includes content-sized YouTube search, Display Profiles and Media Sessions as well as fixed layouts. No widget or SDK changes. |
| Same widget, application startup, ordinary overlay switches | Preserve warm content, startup feedback and resizing between visible widgets respectively. |
| Templates, SDK examples, first-party and sample widgets | No independent desktop entrance code to migrate. Pin and flyout presentation do not use this entrance. |

Run Test-WinUiWidgetSwitches.ps1 with -FromDesktop, with and without -RailAtTop and -ReducedMotion. The four native runs under artifacts/top-rail/desktop-entry (22405902, 22412360, 22413451, 22414433) passed ten checks each. The tests exercise the shell from logical visibility through a delayed first layout, focus, interruption and failure using isolated workers. The recordings from the actual YouTube widget supplied the initial evidence. Native test screenshots show the fixture, not a live YouTube account. Ordinary switching passed 45 checks in overlay-switch-22415407. The shell suite passed 453 tests.

### Dock-specific presentations · 18 December 2026

Implemented the [SDK opt-in](../reference/pinned-layouts.md#give-the-dock-a-different-layout)
for Discord's two voice panels. Native reproduction used a synthetic call.
[DesktopDockStrip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs)
previously imposed a 408 DIP minimum content width and inherited the pin's
minimum height. The gameplay labels also drew an extra dark pill over the
flyout's acrylic surface. The host now measures an opted-in body to content,
clamps its width to the work area, caps the viewport and owns scrolling and
material. A hidden host heading still leaves the accessible flyout name.

**Decision.** Use one selected root per layout. [PinnedLayoutHandle](../../src/WidgetSdk/PinnedLayoutHandle.cs)
chooses one factory during render. Publishing both roots would duplicate
artwork, bindings and validation on every update. Protocol 153 carries the
width and heading policy, the requested destination at selection, and the
actual destination on the frame. [DesktopPanel](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopPanel.cs)
waits for the selected body, rejects withdrawn layouts and stops waiting
after five seconds if a worker fails to publish. The existing selection
and command path retains the original slot, epoch, scope and interaction
checks. An ordinary pin refreshes if the preceding dock body is still current.

| Consumer | Decision and evidence |
| --- | --- |
| [Discord](../../samples/DiscordWebViewWidget/DiscordWebViewWidget.Views.cs) | Migrated Participants and Voice chat. The dock shows up to 12 people in provider order with an overflow count, while the gameplay pin still requests at most four avatars. Voice actions remain scoped to the same call. |
| Spotify Up next and YouTube Music Now playing | Retain the existing playback and queue layouts with their own width hints. No alternate body required. Reviewed source only for these two. |
| Audio Mixer levels and output | Retain shared controls. The native grouped dock scenario passed 27 checks including pin conflicts and repeated openings. |
| Other shipping widgets, SDK examples and templates | No other production dock panel declarations found in samples or first-party manifests. Ordinary pins require no change. |

Native validation used `--desktop-dock-discord` and the synthetic Discord
fixture at 125% DPI. Participants measured 330 × 100 DIP with one person
and 330 × 239 with four. Voice chat measured 410 × 174 and 410 × 314.
Both capped at 602 DIP with 40 people. The test scrolled both to the end,
invoked the synthetic microphone control, checked that the selection stayed
open and reopened Participants. The original voice pin scenario passed 127
checks. No live Discord account or microphone was used.

### Live return and panel lifetime review

The recording showed a generic icon and a dark card before the cover returned. A hidden native reproduction (2ddce14ee82f462181d12f10f3c1f8cb) confirmed that live text, replay paint and the cover were all absent before Loaded. The [strip](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs) now prepares the destination for the transition. The [artwork path](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.Artwork.cs) borrows only matching pixels, including after a progress update. The outgoing rail retires its copy on exit. Keeping two continuously updating views was deferred. The two-card debug runs took 28 and 33 ms to prepare and allocated 211 and 280 KiB on the UI thread. This excludes native memory and measures neither steady-state cost nor full-profile frame rate.

The [host panel decision](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs) now follows publication of the matching layout by a current widget. Pausing had been interpreted as session loss because active audio and artwork were required as evidence. A separate dock availability flag was rejected after the decision to make Spotify pins session-scoped. The existing SDK already supports conditional publication. Withdrawing a command disables its declared button in place while the session is present. The live incident lacked an offer-by-offer trace, so the precise reason the Spotify offers were revoked remains unconfirmed. The [flyout](../../src/OverlayFrontend.WinUI/Presentation/NativePopupTheme.cs) uses WinUI system backdrop policy and theme tint, with solid fallbacks. Width follows layout hints and monitor constraints.

| Consumers | Decision and checks |
| --- | --- |
| Spotify | Both pins and Up next require a loaded track. Startup and empty states emit no layouts. Paused playback retains the queue. All 99 widget tests passed. |
| YouTube Music and Discord | Already publish by current track or voice channel. The host now respects that lifetime. Passive Participants receives no input. Native tests used fixtures, with no live account or call commands. |
| Audio Mixer | Noncontextual panels retain direct access. Shared flyout material and width apply. |
| Playnite, Performance Monitor, music, Media Sessions, Capture Library and Controller Mapper | Shared first paint for artwork, fragments and replay ring. Host profile labels remain independent. Transport slots also apply to YouTube and Media Sessions. No changes to widget-specific offers or replay routing. |
| Other widgets, templates and SDK examples | No additional contextual panel publishers found. No SDK or wire changes. |

Native first-frame tests 5247d7101e664c1b9227bf0b0131b76a and 119ccf28a102485ea9125705d0efabd2 exercised the overlay rail, cover reuse without another read, one-row and tall fragments, command withdrawal and retirement. Six prepared-icon runs covered both edges under default, enlarged text and high contrast. The top and bottom context runs afd963367e2b47e6be176b929e09230c and 24babdfaf66a47df9bcad3cac04db0c0 verified a 760-DIP flyout, theme, passive presentation, pause, layout removal and rejection of a retired slider. IDs refer to local artifacts/desktop-dock. A test lookup initially targeted the tile footer instead of the extra shortcut. The corrected tests use the explicit extra shortcut list. All 453 shell tests passed.

### Prepared icon and layout guidance verification

The [desktop icon view](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.cs) now calls the existing prepared-icon path used by the radial menu. The [shared lookup](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.WidgetStatus.cs) requires the exact mounted descriptor and excludes web app imagery. Each receiving view owns its own tint or raster lease. No SDK or widget changes are needed. The [layout policy](../../src/OverlayFrontend.WinUI/Shell/DesktopDockLayout.cs) supplies the scaled work area and reason for falling back to a single row. The settings and first-run preferences share the explanation, with edge conflicts taking precedence on the first page.

Use `Test-WinUiDesktopDock.ps1 -PreparedIcons` with the bundled fixture installation and both edges. Repeat with `-DisplayTest LargeText` and `-DisplayTest HighContrast`. The six isolated native runs passed 34 checks. The test creates a real Power source tile, checks that a separate prepared mask is ready before the destination is mounted, rejects a changed descriptor, and retires the source before verifying tint. Each first and settled PNG pair had identical SHA-256 values and 476 pixels above alpha 48. Host settings described the one-row result at 150% text size and high contrast. The test did not change Windows settings or take foreground. The subsequent foreground runs also recorded the compositor handoff on both edges.

Local evidence under artifacts/desktop-dock, in order of default, enlarged text and high contrast:

- Top uses a12da1ef39454e1681d5fa1bc3af2ffc, 49ba9cba6c944ef3a528d9fc3a164b45 and 03054a2cd0a34007ac161fa1151af2aa.
- Bottom uses 373ef2aa839940508e23be92c64029cf, 538ce0f5d2c04e209dbf45c3341aead8 and b09a782248d042f08774ed3447a4e260.

The follow-up build in artifacts/top-rail/prepared-icons-2137 is deployed on the default profile. The first top run (prepared-desktop-dock-top-21494641) timed out waiting for Controller Mapper activation before the transition. Its log shows a request and preparation without a commit. The cause was not established. The unchanged top retry (prepared-desktop-dock-top-21502929, 76 frames) and bottom run (prepared-desktop-dock-bottom-21495866, 62 frames) each passed 21 checks. The Power glyph was visible throughout the sampled closing sequence on both edges, including the last frame. Bottom used explicit entry because Windows owns that edge. Recordings are handoff.mp4 in each successful run directory under artifacts/top-rail.

The final hidden restart validated all 17 enabled packages and preserved all 20 widget selections. The dock window was hidden with the shortcut registered. The front end matched the staged hashes, the rail and permission files matched their original hashes, and substituting the prior replay revision (175 instead of 176) reproduced the original platform settings hash. Replay started a new session. The full-day hardware checks below are separate from this verification.

 The running hidden candidate's 30 samples in candidate-sample-213745.csv recorded 312 ms frontend CPU in 30 s, 0% mean busiest frontend GPU engine to three decimal places and 281.4 MiB final working set. These values exclude other processes, including the active recorder. They are a short observation, not an all-day stability result.

### Settings and activity follow-up

The [desktop menu](../../src/OverlayFrontend.WinUI/Shell/DesktopDockStrip.cs) now opens the host settings page directly from a widget, a group or an extra control. The [edge detector](../../src/OverlayFrontend.WinUI/Shell/DesktopDockPreview.cs) checks an optional exclusion only after dwell or before automatic return. The [preferences page](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopDock.cs) rechecks the identity of the app behind the overlay before saving the display name and hashed key. It reuses the foreground resolver used for the game keyboard. The explicit keyboard shortcut stays available.

| Consumer | Applicability and verification |
| --- | --- |
| All dock tiles, group mosaics and extra controls | Host menu and edge behavior. No widget, template, protocol or SDK example changes needed. Two native runs with `-Preferences` passed 16 checks each, including Shift+F10, handoff and adding and removing an isolated test identity. Settings persistence tested separately. |
| Contextual controls for music and voice | Source review found that a visible control could outlive its activity during a deferred resize. The host disables expired actions in place and retires the [transient selection](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopPanel.cs) on activity loss. Provider authorization and ordinary pin ownership stay unchanged. Live call and playback expiry still need real accounts. |
| Audio Mixer and other permanent panels | Independent of foreground exclusion once explicitly opened. Native group and device selection menus passed eight checks per edge. No actual system output or volume was changed. |

Validation evidence under the local worktree's artifacts/top-rail folder on December 17, 2026:

- Desktop settings captures in desktop-dock-bottom-18074736 and desktop-dock-top-18075530. Group and panel captures in desktop-dock-top-18082301 and desktop-dock-bottom-18083433. The isolated action run in artifacts/desktop-dock/c6d78f0337f64380aea21b0fa384c3be recorded 1.14–1.83 ms warm fixture round trips. These timings exclude provider work.
- Desktop-dock-top-18091121 passed 33 checks including native clicks, activation, fullscreen suppression and exclusion. Zero idle pointer samples in two seconds. Fifty animated reveals and 500 immediate cycles completed with process handles starting at 1,642 and ending at 1,640. The user host was closed for this run so it could not compete for the same edge.
- Follow-up default-profile deployment desktop-deployment-20261217-180909 verified all seven changed files, prior native input hash and original rail settings. Catalogue validation finished for 17 widgets. The settled rail screenshot includes both music icons and the full settings glyph. The validation host had a diagnostic file sharing conflict with the user host during a concurrent simulated action test. The restarted user host logged successful diagnostics startup.
- Visual recordings are desktop-dock-top-17354751/hover.mp4, desktop-dock-top-17402477/handoff.mp4 and desktop-dock-bottom-17403358/handoff.mp4. They use native test windows and fixture data.

### Adaptive dock validation

Default-profile update. All 19 staged runtime files matched their hashes, the unchanged native input component matched the previously verified build, and the catalogue validated 17 of 17 enabled widgets. The saved rail settings file was byte-identical. Both music package marks and the Settings mosaic were present in the settled rail screenshot. The candidate loaded Spotify 0.3.100.4, YouTube Music 0.3.56.3 and Performance Monitor 0.1.6.1 into the catalogue. The first Audio Mixer update stopped at the permission store limit. The completed deployment below includes Audio Mixer 0.1.9.2.

- [Host sizing](../../src/OverlayFrontend.WinUI/Shell/DesktopDockLayout.cs) measures admissible rich content before pairing. Width, available height, text scale and the tallest admitted card determine the result. The isolated 17-widget profile showed one row at 76 DIP with groups and a 128 DIP dock with the mixer enabled outside a group. The native test with both exported cards measured 144 DIP. Both retired settings are ignored and drop on the next intentional save. Order, dividers, groups and unrelated preferences round-trip.
- Spotify and YouTube Music use the shared [playback presentation](../../samples/Shared/PlaybackRailIcon.cs). Performance Monitor offers one or two history graphs from its active sampling loop. A 16-sample fixture exercised the real widget exports. A 125-frame Asphodel Ember recording of the desktop controls showed no brightness overshoot in sampled fills. Warm action, delayed action and error recovery passed. The first tooltip-based command receipt disappeared in a real rejection test, so it was replaced with a passive popup. Context commands without a bar use that same status treatment.
- The active theme now allows native menus outside the small dock root. Both group and output-device menus measured 205.6 DIP with four full options on the 125% monitor. The nested selection test opened and dismissed the output menu without changing devices. The group uses supplied package artwork. A frame showing an empty returning group prompted early static mosaic preparation. Reviewed the subsequent top and bottom handoff recordings and verified input and selection after the handoff. Bottom pointer reveal remains unavailable while Windows owns the edge.
- Run `Test-WinUiDesktopDock.ps1` with `-Group` to check group, nested menu and release. For the live sample fixture export `WRAIL_PERFORMANCE_ICON_OUTPUT` and `WRAIL_MUSIC_ICON_OUTPUT` to perf.json and music.json using the two widget test executables. Supply a local test cover.png. Point `WRAIL_DOCK_CARD_FIXTURES` to this directory for the validation-only `-Actions` run. This uses test commands, avoids live accounts and does not control the user's music.
- Both monitor paths passed after shutting down the competing desktop dock. Verified pointer reveal at three points on the ultrawide and two on the upper monitor, with no foreground change. The primary top-edge probe passed 31 checks. The event detector recorded zero idle samples over two seconds. Rapid reveal initially added approximately 500 composition handles across 500 immediate cycles. Reusing one acrylic attachment for the hidden HWND until peer retirement produced counts of 1644, 1638, 1638, 1638, 1638 and 1640 at 100-cycle boundaries. Live content still retires on hide. The enlarged-text, reduced-motion configurations fell back to 76 DIP on both edges.
- Updater follow-up. [Automatic permission cleanup](../../src/WidgetCatalog/WidgetCatalog.ConsentMaintenance.cs) runs under the catalogue operation lock. The [retention hook](../../src/WidgetCatalog/WidgetVersionRetention.cs) reuses verified inventory before settings transfer and protects the incoming authority, all installed copies and any previous selection. An update never relies on its own future retirement succeeding. The next preparation can collect a version retired by the previous one. The [deferred startup pass](../../src/WidgetBridge/BridgeInitialWidgetSeeder.cs) also handles old profiles at 75% of either capacity limit. It checks the full catalogue under the operation lock. The [broker](../../src/PlatformBroker/ConsentStore.cs) re-reads decisions under its writer lock and atomically removes only obsolete grants. Denials, uninstalled package IDs, non-digest publishers and profiles using a separate catalogue are outside the sweep. The 128 KiB and 1,024 decision bounds stay unchanged. If safe cleanup cannot free enough space, the update leaves the selection in place and reports the limit.
- Catalogue updates, local package updates, CLI file and release updates, and first-run package installs share the retention hook. Broker changes are internal. Widgets, SDK, templates and samples have no new permission API. Tests cover capacity before transfer, recovery under concurrent maintenance, tampered inventory, custom roots, cancellation, denied and unrelated decisions, rollback and repeated upgrades. A synthetic 632-grant Audio Mixer catalogue reproduced the old CLI failure at 130,240 bytes and updated to 0.1.9.2 with 20 grants for the two retained builds at 4,169 bytes.
- Multi-panel validation. Native group runs desktop-dock-top-18223399 and desktop-dock-bottom-18224880 passed 13 checks each. Two separate Audio Mixer shortcuts used one divider and selected their own layouts on the same worker. Both released presentation demand on dismissal. The settings round trip retained a second contextual choice after one shortcut was removed.
- The isolated `-Context` scenario passed on the top and bottom edges. It changes the native WinUI slider value and verifies that the worker receives a single scoped command. Expiring the test activity with the flyout open disabled the shortcut and released its selection while retaining the slot. Editing the old control again sent no command. The fixture uses simulated audio. The ordinary action and rich card scenario also passed after the fixture change.
- Consent regression evidence. The final catalogue suite passed 57 tests, broker 116, bridge seven targeted cases, settings 37 and CLI 45 package cases after a full 86-case run. A bare-start bridge test with 520 retired grants and a current grant cleaned up once and left the revision stable on a second launch. The tested bridge and CLI include the change.
- Final default-profile deployment on 17 December. With approval, backed up the 632 decisions and verified the backup hash before the update. The automatic catalogue pass removed 505 retired grants, retained 122 installed and rollback grants plus five grants for uninstalled packages, and copied ten matching permissions to Audio Mixer 0.1.9.2. Compared all 137 resulting decisions with the expected package, digest, capability and decision tuples. The file shrank from 130,176 to 26,040 bytes. Audio Mixer 0.1.9.1 remains available for rollback. Verified five staged bridge files, all 20 widget selections and enablement states, and the unchanged rail settings hash. Startup validated all 17 enabled packages and the capture library became ready. The settled rail image is in artifacts/top-rail/cleanup-staged-20261217-182607/rail-updated.png. No release or Windows taskbar changes.
- Remaining product checks include real provider playback, a full-day soak, physical high-contrast display changes and Windows shell restarts. High-contrast and enlarged-text users retain the compact fallback when richer content cannot fit. No taskbar preference or display setting was changed.

### Dock return and background command review

- A user recording showed two empty frames after the return animation. In [MainWindow.DesktopDock.cs](../../src/OverlayFrontend.WinUI/MainWindow.DesktopDock.cs), the host retired the transfer layer before showing the destination window. The desktop peer now paints passively before retirement, with a bounded compositor wait. Input resumes after physical hide. An unchanged catalogue projection retains the visible peer. Provider replacement still invalidates the old controls.
- Native validation previously showed Notifications on an unrelated widget handoff. [Utility focus](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.Utilities.cs) no longer treats automatic focus recovery as a request to open a panel. Explicit navigation, clicks and directional focus still open utilities. Both native transfer runs at 5120 × 1440 passed the utility and returned-surface checks. Windows occupied the bottom edge, so that return used an explicit fixture destination. Only the top run exercised live edge resumption.
- [DesktopDockCommands](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCommands.cs) retains controls during provider work. A delayed progress indicator occupies only the invoked control. Reduced motion uses a static glyph. The six manifest consumers in the matrix below inherit this behavior. No new SDK contract is needed. The fixture checks delayed work, immediate execution, rejection and recovery.
- The native action probe compares monotonic timestamps from the host Click handler and the test worker. Five warm calls per edge reached the worker in 0.76–3.57 ms, including the bridge. A wake-capable fixture took 67–68 ms to reach the handler. These are synthetic samples. They exclude physical input latency and Spotify network time.
- [Spotify](../../samples/SpotifyWidget/SpotifyWidget.Notifications.cs) alone suppressed Connect activity while hidden. Background pause and resume now publish the accepted state through existing activity and artwork services. Two simulated cycles checked the waveform, cover, device scope and read count. YouTube Music uses its own player events. No player, SDK, protocol, template or example changes were needed for other consumers. The real account was not driven in validation.

### Earlier implementation

- Layout pass. The host packs adjacent icons into columns, respects group and divider boundaries and uses the overlay order directly. Standard stays one row. Tall uses the extra height even when the overlay remains compact. Appearance and Introduction link directly to the host preference page. Edge selection still uses the shared Rail and dock position field.
- Motion pass. The first capture showed blank icons despite a passing completion assertion. Hiding the XAML ancestor pruned its children. Moving the visibility change to the composition ancestor kept the visual surfaces alive. A second capture showed desktop acrylic obscuring the source before the first frame. The host now parks the material and waits for a compositor commit before retiring the peer. The shape animates its size and offset independently of its corner radius. Inspected both directions on top and bottom using the native rail and isolated bundled widgets. Both physical edges were occupied during the test. Keyboard entry and explicit test return exercised the composition without changing edge ownership. See the later free-edge test below.
- SDK pass. Manifest tray definitions can declare a glyph, optional playing glyph, caption and one of three positions. Checked all six manifest consumers (Spotify, YouTube Music, YouTube, Discord WebView, Media Sessions and Capture Library). The common resolver still checks publisher, package, current worker, session and offered command. The untrusted catalog JSON test could not register actions by design. Use the trusted replay test bridge for background completion checks.
- Pointer regression. The original validation invoked the return method directly. The first native active-tile click failed on both edges. WinUI can transfer focus to the rail before ItemClick, making the widget noninteractive. The host now retains pointer origin through dispatch and tests the committed selection and foreground instead. Guards remain for dialogs, Back handlers, reordering, switching, groups, media and radial navigation. Four consecutive native round trips passed at 3840 × 2160, 216 DPI. Two further passes covered both edges after the grouped-panel test was added.
- Free-edge check. After cleanly retiring the old candidate, the top edge registered while the bottom owner and work area stayed unchanged. The transfer exercised ten painted elements each way and released the layer. The pointer run passed 27 checks including 50 scripted reveals and 50 passes, native hit tests, two real pass-through clicks, event activation, a 121-move burst and 500 immediate cycles. Handle counts at 100-cycle intervals were 1647, 1649, 1647, 1647, 1647 and 1647. The two-second event idle sample counted zero detector samples. Dwell through completed reveal took 441 ms in this run. This is a single-machine sample. The occupied bottom edge was exercised via keyboard entry and a test return destination, never by taking ownership from Windows.
- Frame review. In the initial failed run the brightly colored Media Sessions icon was absent for 19 of 63 sampled frames. In two bottom runs and a top run it stayed present across all 90, 91 and 92 samples respectively. In the free-edge top run it remained present through the return, then the entire dock went away with the pointer off the dock. A completion callback by itself cannot establish visual continuity.
- Configuration. Appearance, first run and the notification area reach host-owned settings. Tall sizes its content between 104 and 132 DIP so each stacked icon has room for the requested artwork and badge insets. A desktop-only override can request a widget icon, compact, automatic, wide or interactive presentation. The master live-icons preference still wins. Extra controls are keyed by widget, publisher, package and layout. Activity-only placement requires a current activity and matching published layout.
- Verification. Both edges passed 19 overlay motion and 45 widget switching checks each. Appearance passed 38 checks on each edge. One earlier top run entered recovery while changing alignment. The isolated repeat and the staged runtime with all seven updated packages passed. The trusted command fixture delivered one background action. Audio Mixer opened both directly and from Controls on both edges and released its temporary selection. The bottom menu extends beyond the client area. The test uses a physical click to open the group and a keyboard invocation for that menu entry. The top test uses clicks for both.
- Local candidate check. Built x64 Release with validation excluded. The staged runtime passed Appearance and the mixer test with seven updated community packages. The default profile then validated 17 enabled packages. Compared all 62 replaced runtime files with the staged hashes and confirmed the saved rail layout hash was unchanged. UI Automation reached Appearance → Desktop dock, read Top, Tall, stacking on, Follow overlay and keyboard access off, opened all six extra-control choices as a list and returned to the same page without selecting any. No release was created.
- Widget-only follow-up. Reverted the experimental app provider and window activation edits, the standalone app buttons, indicators, app-specific hooks, settings and chooser, plus the executable probe. The widget dock never stores or launches an executable. Existing Games & Apps and Task Switcher consumers remain unchanged. Inspected the default profile for app pins before removing the experiment. Confirmed the running settings page via UI Automation and checked the rail layout hash afterward.
- Motion review. The previous selection underline was briefly visible when opening another widget. The handoff now clears its old decoration while waiting for selection commit. A desktop-only action row is excluded from motion geometry. A wide source maps to its leading icon when the rail is compact. Native frame sequences at both edges showed the selected widget as the first marked tile.
- Displays. The hidden peer uses its existing cursor subscription to detect a move between monitors. Rebuild one peer at the new display scale after dismissal. Stacked seams do not arm a trigger. Primary only restricts the dock to the main display. Tests cover negative origins, adjacent and stacked portrait monitors, gaps and scaled height fallback. The first run had one physical monitor. An isolated test caught a WinRT cast error in vector enumeration, so the display scan uses indexed access like the acrylic validation fixture.
- Stacked hardware. The display setup changed to 5120 × 1440 at 120 DPI with a 2560 × 1440 monitor above it at (101, −1440). The primary center now falls on a seam. Rejecting the whole edge would lose the dock on this display. The trigger is now constrained to an uncovered interval near the center. The HWND remains within the work area and fades when a slide would overlap the neighbor. The live top run passed 27 checks, including 50 reveals, 50 pass-throughs, 500 immediate cycles, actual cursor input and widget opening. Handles went from 1651 to 1647. The event detector observed zero idle samples and completed dwell and reveal in 433 ms. The lower edge remained with Windows. When another monitor has no exposed edge, a blocked peer has no reason to listen for travel there.
- Field follow-up. With seven columns on the ultrawide, centering the old trigger left only 146 pixels of usable edge on a 5120-pixel display. Activation now uses every exposed interval. The dock stays centered when within reach and otherwise centers on the pointer, clamped to the work area. A direct move to a different display arms the new peer even if the pointer reaches the edge before the window is created. Native movement to (50, 0), (2719, 0), (5062, 0), (159, −1440) and (2603, −1440) passed without stealing the foreground. Repeat with the display test switch in the validation script.
- Theme follow-up. The mixer content had widget styles but the surrounding native presenter and its header used WinUI defaults. The host now uses NativePopupTheme for all panel chrome, group menus and context menus. Checked the resolved colors on the actual FlyoutPresenter, title and footer in Asphodel Ember, and verified dismissal releases the theme lease. Screenshot capture uses the content root because the separate native presenter returned an empty bitmap. No per-widget palette changes.
- Taskbar coexistence. The original exclusive registration failed the new requirement that Windows can enable auto-hide after the dock starts. The current host observes the edge and work area, with the exclusive registration API compiled only for the validation window. The competing-window test obtained a free edge after the dock was armed. A full dwell did not reveal the dock, steal the click or displace the test window. The same edge was available again when that owner left. The Windows taskbar was left unchanged. A hardware toggle in Windows Settings itself remains unverified.
- Both Asphodel Ember group tests and both 18-check handoff runs passed on the ultrawide. Rebuilt the release configuration with validation excluded. Verified 450 shell tests, 37 settings tests, 100 Windows app provider tests and 233 Markdown files.
- Shared-order verification. The previous settings file had Capture Library assigned to section 2 and 12 other visible items in the default section. Using an isolated copy of the 17 enabled packages, original order, group definitions, theme and that obsolete file produced 13 items in seven columns with three full-height column separators. Measured width was 458 logical pixels on the 5120-pixel screen. The updated default-profile peer measured 544 physical pixels across. Changing between Standard, stacked and single-row Tall, smallest and largest icons, Minimal, Solid, Floating, and two labeled mixer panel shortcuts kept the viewport content-sized. The pure layout matrix covered 1,000 combinations. All 451 shell and 37 settings tests passed. Native handoff passed 18 checks per edge. Verified the default host and all 17 widgets after restart. The rail settings file hash was unchanged.
- Reproduce with [Test-WinUiDesktopDock.ps1](../../scripts/Test-WinUiDesktopDock.ps1). Use a validation build and a bundled workspace with Settings, Controller Mapper, Performance Monitor, Audio Mixer, Network Controls and additional widgets. Run each of `-Transfer`, `-Panels` and `-Group` with `-Edge Top` and `-Edge Bottom`. Transfer requires enabled system animations. Run the standalone `-Actions` case with WidgetBridge.Tests and use the separate `-Pointer` scenario with a free edge. These tests generate native input. Use an unattended desktop.

| Consumer | Status and evidence |
| --- | --- |
| Overlay rail and desktop peer | Shared slot measurement, status, icon painting, group semantics and action resolver. Native roots remain independent. Host owns packing, cross-window animation, activation and gesture cancellation. Desktop menus and panels stay out of overlay navigation. |
| Spotify, YouTube Music, YouTube, Discord WebView, Capture Library, Media Sessions | Updated tray manifests. Existing permissions, target correlation and asynchronous completion remain authoritative. Spotify, YouTube Music and Discord additionally advertise existing pinned layouts. Package and widget tests passed. Real accounts, playback, calls and recording were not driven for this test. |
| Audio Mixer | Levels and output projections reuse the widget's normal actions. The host rejects conflicting pin leases. Native panel open, render and dismissal passed. No device or volume was changed. |
| Playnite, Performance Monitor, Controller Mapper, other widgets and samples | Existing activity content and group projection apply without metadata changes. Widgets without declared offers get ordinary launch buttons. Templates and examples need no migration. |
| Removed | The Windows app picker, launch path, taskbar-style window indicators and associated test fixtures were removed. No app pins were present on the default profile. |
| Further validation | A free bottom edge, other display arrangements, high contrast, long-running resource checks, games, sleep, and Explorer restarts remain outstanding. |

## Delivery order and acceptance

| Stage | Demonstration required before continuing |
| --- | --- |
| 0. Reliability and baselines | [Capture startup](capture-storage.md#bridge-startup-and-recovery) was addressed independently. Time cold and warm starts, closed-overlay CPU/GPU, working set and click-to-open on the existing candidate. Record the exact monitored display and refresh rate. |
| 0a. Top and bottom overlay | Complete the independent overlay milestone before desktop integration. Verify the current bottom behavior, then test both edges with the desktop dock disabled. Record controller, keyboard, pointer and motion checks from the milestone above. |
| 1. Edge and focus experiment | A disposable native window using real rail dimensions, three sample icons and a keyboard target. Compare visible taskbar, auto-hide, free edge and shortcut. Log timing and foreground identity changes only. Start with top center dwell and Windows at the bottom. Check a free bottom edge, a conflicting registration and explicit fallback. Reject a design that consumes clicks, accidentally opens over games or depends on Explorer internals. |
| 2. Layout, discovery and group parity | Surface the Appearance switch and a skippable Introduction choice. Verify shared groups, dividers, order, adaptive heights, paired icons unfolding to one row, overflow and reduced motion on both edges. Verify app-bar conflicts and skipped setup leave Windows and the existing rail unchanged. |
| 3. Interactive SDK tiles | Start with music transport and capture saving. Verify control hit targets, opening the correct widget from the body and no duplicate commands. |
| 4. Context menus and feedback | Show applicable commands, progress, retry and failure in place. Reject stale or unauthorized actions and honor reduced motion. |
| 5. Authored flyouts | Prove Audio Mixer sliders and devices, then queue and voice controls. Test transit, anchored placement, scrolling, focus, dismissal and overlay escalation. |
| 6. Multiple contributions | Pin independent controls from one widget. Verify saved identity, removal, restart and a single worker. |
| 7. Contextual contributions | Exercise simultaneous games and calls, opt-out, expiry, overflow, stable ordering and no background animation. |
| 8. Production review | Use the dock alongside the Windows taskbar for a full working day. Exercise focus and hit testing with real apps, Explorer restart, unexpected WidgetRail exit, sleep/wake, UAC, fullscreen video, borderless gaming, multiple displays, virtual desktops, text scaling, high contrast and reduced motion. Document remaining Windows-only functions in Settings. |

Check for zero foreground changes and zero lost underlying clicks on hover. Require no extra resident workers for a hidden dock, no sustained hidden animation or GPU activity, and no growth in hooks, handles or subscriptions after 500 reveal cycles. At 60 and 120 Hz measure reveal latency after dwell, frame pacing, input latency and cold icon loading separately. Capture slow-motion recordings of rapid reversals, widget changes and overlay handoff. Test 50 deliberate reveals and 50 passes toward nearby title-bar or taskbar controls per configuration, recording missed reveals and false triggers.

### Stage 0 · Capture startup review

The bridge previously reconciled the full index before creating the control pipe whenever an edits directory existed. With isolated copies of 405 capture records, 107 associations and 379 recycled entries, two baseline handshakes took 9.38 and 10.98 seconds. The revised bridge answered in 0.54 seconds with receipts alone and 0.56 seconds with a 1 GiB abandoned output. These are local process-to-handshake observations with redirected media storage, not desktop dock or live overlay measurements.

| Consumer | Impact |
| --- | --- |
| WidgetBridge and PlatformBroker | The existing source worker now owns initialization. Library operations queue behind it. The bridge timeout stays unchanged. |
| Capture Library, Playnite, Game Help and replay saving | Already use the broker. First library access can still wait for the scan. No widget-side recovery, retries or schema changes. |
| Other widgets, templates and SDK examples | No direct ownership of this store. Unrelated bridge requests can proceed independently. |

### Stage 1 · Edge and focus experiment

The [validation host](../../src/OverlayFrontend.WinUI/Validation/MainWindow.DesktopDockValidation.cs) uses an isolated profile. A competing test window may briefly claim an otherwise free edge. It releases only its own registration. The production dock only observes the work area and auto-hide owner. No test changes Explorer settings, reserves the work area or adds an invisible mouse surface.

Run the [native test](../../scripts/Test-WinUiDesktopDock.ps1) with a Debug x64 validation build, Debug WidgetSwitchFixture and a bridge installation. Use a dedicated desktop for input tests. The script closes its test shell afterward. The first two runs use synthetic pointer samples and inject navigation into owned test windows. `-Pointer` additionally moves the Windows cursor, clicks on the test controls and compares the two detectors. `-Interactive` runs a three-minute preview using cursor notifications, without input injection.

```powershell
./scripts/Test-WinUiDesktopDock.ps1 -BridgeInstallation $installation -Edge Top
./scripts/Test-WinUiDesktopDock.ps1 -BridgeInstallation $installation -Edge Bottom
./scripts/Test-WinUiDesktopDock.ps1 -BridgeInstallation $installation -Edge Top -Pointer
./scripts/Test-WinUiDesktopDock.ps1 -BridgeInstallation $installation -Edge Top -Interactive
```

### Widget preview · Event-driven reveal

The [host](../../src/OverlayFrontend.WinUI/MainWindow.DesktopDock.cs) creates one desktop peer for the display under the pointer, or the primary display if the user restricts it. A reserved work area moves the dock inward. Third-party exclusive auto-hide owners still block reveal. A shared monitor seam allows a deliberate 400 ms dwell within 24 display DIPs of the chosen edge. Vertical drift over six DIPs restarts the dwell. Exposed spans keep the two-pixel target. Ctrl+Alt+F8 remains an optional shortcut. Production has no keyboard hook, synthetic input or controller routing for desktop reveal.

The [cursor listener](../../src/OverlayFrontend.WinUI/Shell/DesktopDockCursor.cs) observes out-of-context [location notifications](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook), ignores non-cursor objects and coalesces movement before touching XAML. A fresh approach within two physical pixels of any exposed portion of the edge starts a 240 ms dwell. Horizontal travel beyond the tolerance restarts it. Allow 300 ms to return after leaving the dock. Slide in over 180 ms, out over 140 ms and reverse if the pointer returns to a visible tile. Respect reduced motion. The [gesture](../../src/OverlayFrontend.WinUI/Shell/DesktopDockGesture.cs) has independent [boundary tests](../../tests/WinUiShell.Tests/DesktopDockGestureTests.cs). A movement can also schedule one trailing position check after 130 ms to handle a dropped final notification. Only gestures and visible surfaces sustain a timer. An idle hidden dock does no sampling. Pause, session lock, suspend, overlay takeover and shutdown retire the listener.

| Consumer | Preview disposition |
| --- | --- |
| Overlay and desktop rail | Separate XAML roots reuse [tile status and live content](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.WidgetStatus.cs), package artwork and slot sizing. The desktop freezes widths during interaction, expands groups into adjacent individual buttons and uses an opaque themed surface. Opening a widget addresses the selected catalog instance once. |
| Settings and notification area | The host's Customize dock dialog persists the preview and shortcut flags in [rail preferences](../../src/PlatformSettings/RailPreferences.cs). Both are omitted when false. The notification menu can pause, resume or disable the feature. |
| Capture Library, Controller Mapper, Performance Monitor, Media Sessions, Playnite, Discord and music widgets | Reuse existing activity reports and host indicators. The strip requests live decoration only for visible slots and releases it on hide. No added widget polling. Third-party live playback was not exercised in the isolated fixture. |
| Other shipping widgets, SDK examples and templates | Existing catalog icons apply without migration. The host owns monitor placement, pointer eligibility, focus and lifecycle. No SDK or protocol change. |
| Pins and controller input | Reuse the existing passive window type. Desktop reveal does not open the overlay or activate its controller pump. Physical controller and concurrent pin interaction remain manual checks. |

#### Taskbar coexistence · 18 December 2026

[DesktopDockEdge](../../src/OverlayFrontend.WinUI/Shell/DesktopDockEdge.cs)
checks the monitor work area and the reported auto-hide owner. Permanent bars
already contribute to the work-area inset. The system taskbar rectangle
provides Explorer's full thickness with auto-hide enabled. Secondary tray
detection is best effort using Explorer window class, process and geometry.
There is no assumption that every display has the primary taskbar's height.
An unknown registered auto-hide owner continues to block pointer reveal.

[DesktopDockPreview](../../src/OverlayFrontend.WinUI/Shell/DesktopDockPreview.cs)
uses physical coordinates for dwell and one fixed inset rectangle for the
native dock and both transfer directions. Move the contents inside the island
at shared or reserved edges to keep the HWND off other windows. Keep the
crossing between the trigger and tile within the leave boundary. Settings
uses the same edge check. This is host placement only. All widget tiles,
panels, SDK samples and templates retain their existing contracts.

On a shared or reserved edge the island stays fixed. A live tile created
during the slide could receive an empty WinUI effective viewport and never
start its WRSS animations. Changing the compositor translation alone still
failed on repeated reveals. A XAML translation alone missed the first cold
reveal. Use a XAML transform and invalidate arrangement once at the final
pose so WinUI rechecks the viewport. Keep normal hidden and clipped motion
gates intact.

| Consumer | Applicability |
| --- | --- |
| Spotify and YouTube Music desktop waveforms | Shared host correction. Test cold slide, instant return, repeat slides, refresh and hide. |
| Playnite, Performance Monitor, other tiles and groups | Same desktop container. Preserve layout, artwork and actions. No widget changes. |
| Overlay rail, pins, SDK examples and templates | No independent dock placement code or contract changes. |

For native regression coverage set `WRAIL_DOCK_CARD_FIXTURES` to the
adaptive sample folder containing `music.json`, `perf.json` and `cover.png`.
Run `scripts/Test-WinUiDesktopDock.ps1 -Wave` with each `-Edge` and the
validation bridge. Use the Spotify and YouTube Music exports in turn.
This forces a reserved edge without changing Explorer.

Exercise both values of `-Edge` with `-Displays -Pointer`. Use `-Transfer`
with a full bundled validation workspace including Audio Mixer. Add
`-Secondary` to target the other monitor, `-Pointer` for a real click instead
of shortcut activation and `-Reserved` to simulate 108 pixels of reserved
space without changing Explorer. The test includes a wide mixer panel,
groups, a divider, handoff paint cleanup, selected display and return bounds.

Native pointer transfers passed on the primary 5120 × 1440 monitor with a
60-pixel auto-hidden bottom taskbar and on the upper 2560 × 1440 display
without a taskbar. All four simulated reserved-bar combinations passed.
A clean top-edge pointer stress run measured zero idle samples in two seconds
and stable handle counts from 0 through 500 immediate cycles. A separate
single-jump test (`-Displays` alone) intermittently missed the first jump
after idle. The cursor moved without a matching Windows notification in
an independent listener. Keep this limitation visible. The trailing sample
addresses a dropped final event after motion, not an entirely silent warp.
The upper-right multi-step path also timed out over Task Manager. A second
listener saw the physical positions change without any location events.
The same path succeeded twice with a regular test window underneath.
Keyboard transfers passed for both monitor/edge combinations on each display.
A live secondary Explorer tray and moving the Windows taskbar to the top
remain unverified.

#### Historical registration experiment · superseded by passive edge observation

One 3840 × 2160 display at 225% and 120 Hz. Windows retained bottom auto-hide. The top edge registered, rejected a second owner and released cleanly. The occupied bottom edge gave shortcut-only access. A simulated 40-pixel inset and a real fullscreen test window suppressed reveal. A cold keyboard entry exposed a focus race in the island. The host now waits for initial button layout and the native test requires XAML button focus before sending input.

- The bundled run passed 50 animated reveals and 50 passes using scripted positions with real HWND hit tests. In 500 further immediate show/hide cycles, the handle count stayed at 1,677. Three pause/resume cycles released the listener and shortcut each time. Disable released the edge and session registration.
- Windows-injected quick-pass clicks reached the underlying control once per detector. Keyboard navigation opened Controller Mapper. A pointer click opened Settings. Only those two workers started in the 11-widget test profile.
- The event trial needed zero position samples in two seconds of idle time, versus 64 for adaptive sampling. One 121-move burst coalesced into one position check. Measured dwell plus slide was 439 ms with events and 483 ms with sampling. These short trials establish behavior, not an energy, CPU or GPU saving.

**Remaining validation.** See the implementation log above for the updated preview and outstanding hardware checks.

## Relationship to native drawing

Proceed with the [native drawing pilot](native-drawing-plan.md) independently. Controller Mapper and Performance Monitor give repeatable tests for geometry, live data and accessibility. The desktop dock can later use the same renderer for activity contours or progress indicators if it beats the existing implementation. Window management, focus, layout, text, hit targets and dock motion stay native. The drawing API is not a prerequisite for proving any desktop behavior.

### Desktop widget appearance and warm reveals

The desktop defaults to Automatic. The desktop mode is stored independently
from overlay per-widget width and static icon settings. The global live
icons switch still disables live content on both surfaces. Extra controls
stay available in a split target when the icon is compact. An interactive
card requires declared dock actions. Panel declarations alone do not add
action buttons.

The [appearance choices](../../src/OverlayFrontend.WinUI/Shell/OverlayShellPage.DesktopAppearance.cs)
use the existing settings list with passive illustrations. Use already
prepared icons and admitted artwork, declared command glyphs and a schematic
for the text. A second live presenter for each choice would duplicate
media and animation lifetimes for an illustration. No widget is started.

The desktop strip used to retire the decoded thumbnail along with the
presentation on every hide. Keep at most one completed decode per previously
visible tile. A hidden strip has no paint subscription. Its existing layout
check drops obsolete pixels and normal paint revalidates authority, worker,
source, public loading permission and resolution. Pending reads are canceled.
Tiles scrolled out of view and destroyed strips release the image. Rebuilding
a peer, switching displays or changing tracks can still require a cold read.

| Consumer | Coverage |
| --- | --- |
| Spotify and YouTube Music | Native `-Wave` tests use both exports. Five reveals reuse the same pixels, then a new worker, canceled decode and disposal exercise retirement. |
| Playnite | `-Cover` checks handoff, obscured captions and hidden reuse of full-resolution backgrounds. |
| Now Playing, Discord and other widget icons | Same existing artwork contract including worker-scoped handles and inline images. No additional widget code. |
| Performance Monitor and other non-image tiles | No artwork retained. Continue retiring motion and presenter state. |
| Overlay rail, SDK examples and templates | No new public API. The overlay retains its width and icon preferences. |

### Full-bleed artwork lifecycle

The host owns cover resolution and layer order. In
[the rail renderer](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.Live.cs),
clearing a live fragment left a reusable cover frame. Reinserting the
caption at the back could hide its text. The presenter now inserts the
caption above the retained frame. The [artwork path](../../src/OverlayFrontend.WinUI/Shell/WidgetCatalogItemContent.Artwork.cs)
also accounts for the destination while preparing the outgoing rail.
A small borrowed thumbnail cannot replace a full-size background.

| Consumer | Evidence |
| --- | --- |
| Playnite | Uses the existing tall background declaration. Hidden native dock checks at both edges exercise handoff, repaint and reopening. The same decoded cover survives, and the caption stays in front. |
| Music, Discord and other ordinary live icons | Retain compact decoding. The adjacent short card remains centered in the two-height fixture. |
| SDK, templates and other widgets | No new contract or widget workaround. The host applies the resolution check to any declared tall background. |

The native checks use a controlled image. A small original image still
limits the sharpness available to the host.
