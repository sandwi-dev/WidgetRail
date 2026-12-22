# Customization

Open Settings to adjust the overlay. Quit and Restart here
refer to **WidgetRail**, not shutting down or restarting Windows. PC power
actions live in the Power widget.

## General

Use **Home widget** to choose which widget opens when WidgetRail starts. Settings
is the default and the startup fallback if your choice is unavailable. Closing
and reopening the overlay resumes the widget you were using. A new choice in
Settings takes effect the next time WidgetRail starts.

Use **Start WidgetRail when I sign in** under **Startup** to manage startup
from an installed copy. WidgetRail starts quietly; your opening shortcut
shows the overlay. If Windows has disabled the registered entry, enable it in
**Windows Settings → Apps → Startup**. See [Startup troubleshooting](troubleshooting.md#widgetrail-no-longer-starts-when-i-sign-in).

## Appearance

The overlay fades in and out at a fixed size by default. For instant opening and
closing, turn off **Animations → Animate overlay opening and closing**.
Reduced motion in Accessibility also makes opening and closing instant.

**Settings → Appearance → Acrylic effects** controls WidgetRail's desktop and
in-app acrylic blur. Turn it off to use plain material fills while preserving
transparent participant overlays, video margins, and the separate opacity controls.
It defaults on. **Reduced transparency** in Accessibility remains a broader option
that also removes translucent surfaces and partial content opacity.


New installations and reset appearance settings start with Mono Ink.
Changing this default does not replace an existing saved theme selection.

Choose a theme and adjust the interface scale until text and controls are easy
to read from where you play. Shared widget controls and controller hints use
theme colors. Widgets may also supply their own artwork and style choices.

The built-in collection includes ten themes:

| Theme | Appearance |
| --- | --- |
| Mono Ink | Graphite and white with firm edges and minimal decoration |
| Velvet Dusk | Muted violet surfaces with serif headings |
| Canopy | Evergreen surfaces and pale sage accents |
| Amber Signal | Warm instrument-panel colors and amber accents |
| Mineral Light | Light mineral surfaces with dark petrol text |
| Warm Graphite | Warm graphite with parchment accents; formerly named Default |
| Cool Slate | Blue-grey surfaces with steel accents |
| Neon Circuit | Indigo surfaces, cyan accents and angular controls |
| Arcade Rush | Plum surfaces, pink accents and rounded controls |
| Redline | Oxblood surfaces, coral accents and a scarlet tray edge |

Mono Ink is a visual theme. Use the separate contrast accessibility setting
when you need the host's high-contrast policy.

**Settings → Appearance → Interface size** ranges from 50% to 125%. Lower it if
Windows display scaling makes the overlay too large. The size is saved per display.

Accessibility settings can adjust text and contrast, motion, and transparency.
Try changes in a widget you use often so you can see how they affect real content.

**Settings → Appearance → Section animation** controls tab changes inside widgets:
**Slide** (default) moves pages horizontally; **Paging** raises the next page
while the previous page recedes; **Vertical slide** moves pages up or down;
**Reveal** uncovers stationary content; **Cover slide** moves the new page over
the previous page; **None** changes pages immediately.
**Page animation** separately controls opening detail pages and going back.
**Animate widget dialogs** independently controls opening and closing motion.
**Focus animation** offers **Settle** (default), **Fade**, and **None**.
Settle expands the outline from up to 6 DIPs inside the control over 220 ms,
starting at 65% opacity. Fade changes outline opacity over 240 ms without
outline movement. These effects leave the control geometry unchanged. Existing
WRSS scale and press feedback still apply to the whole control, including its outline.
Controller hints appear immediately with Settle and Fade. Animation speed and reduced
motion apply to focus highlights; saved animation choices remain respected.

**Dialog animation** offers **Zoom** (default), which grows the dialog from 90%
to full size, and **Lift**, which slides it gently into place. Explicit saved
choices remain respected when defaults change.
**Widget animation speed** ranges from **0.5×** (slower) to **2×** (faster), with
**1×** as normal speed. It scales section, navigation-indicator, focus-outline and dialog timing
together. These preferences apply immediately and survive restarts. Reduced motion,
including the Windows preference when followed, overrides both without changing
your saved choices. Tray widget-switch animation remains in **Settings → Appearance**.

Focus normally settles in place using a thin theme-accent edge and surface emphasis.
Panels, controls and dialogs use subtle shading and shadows to show depth.
Old focus Slide preferences migrate to Fade; section Slide remains available.
High contrast retains
a stronger outline, and reduced motion disables animated focus changes.
Widget or theme authors can instead use WRSS scaling to enlarge a focused card
with its text and artwork. This uses the existing styling rules, rather than a
separate competing zoom setting.
Games and Apps cards, Settings category cards, Playnite posters, YouTube Music
Home posters, and the Spotify and YouTube Music play buttons use subtle focus
enlargement. Their layout positions stay fixed. Animation speed applies to the
effect; Reduced motion switches sizes immediately without animation.
Buttons and action surfaces compress while pressed, then return to their normal
or focused size. Context menus and dropdowns open with a short zoom toward their
trigger. Both effects follow Animation speed and Reduced motion; commands and
menu dismissal remain immediate.

## Arrange your tray

In preview.51, open **Settings → Appearance → Layout** on the display you
want to customize. **Overlay alignment** sets Left, Center (default) or Right.
**Rail and dock edge** sets Bottom (default) or Top for both surfaces.
The line under **Layout** names the display and tells you when it uses the
last saved layout. Changes apply only to that display. Opening a widget
from the desktop dock uses that display’s layout from the first frame.
With the overlay closed, banners follow the foreground app’s display.

On preview.50, use **Settings → General → Horizontal alignment** and
**Settings → Appearance → Rail and dock → Rail and dock position**.
These settings apply across displays in that release.

The guide stays between the rail and widget. Widgets resize away from the rail.
Left and Right keep the outer edge fixed during resizing and align the guide
to the same side. New pins and notifications prefer the opposite right corner.
Existing pin positions and widget order stay the same.
Directional input stays inside the widget at either edge. Press B at the root
to open the radial chooser.

Under **Rail and dock**, select **Customize…** beside **Appearance**.
These settings apply to the overlay rail and desktop dock. Floating uses
desktop acrylic when available. Minimal leaves the background clear and
Solid uses an opaque fill. Changing the background keeps your icon size.
Adjust size, spacing, magnification and live icons independently.

Select **Configure…** beside **Desktop dock (preview)**. Turn it on,
close the overlay and pause the pointer at the physical top or bottom edge
for about a quarter second, even if the Windows taskbar is there. If you approach beyond the
centered dock, it opens near the pointer. With multiple
monitors, **Display** lets you choose **Follow pointer** or **Primary
only**. The dock stays on its current display through a press or an open
menu. On stacked displays, pause for about 0.4 seconds within the first
24 pixels of the shared edge at 100% display scaling (30 pixels at 125%).
Moving straight across continues to the next screen.

In preview.51, a fullscreen game or video on one display leaves the dock
available on other displays. Use **Follow pointer** to reach it there.
The dock stays hidden during Windows presentation mode or when a game
captures the mouse or confines the pointer away from that display.

Hover leaves your app in front. Click a widget to open it in the overlay. Move away to hide the
dock. Click a group to see its members, then click a name to open that widget.

Right-click a group on the overlay rail or desktop dock and hover over a
widget name to see its commands. With keyboard focus on the group, press
Shift+F10 and use Right Arrow to enter a submenu. Left Arrow or Esc goes
back one level. The desktop dock lists available actions and flyouts.

On the overlay rail, press the controller Menu button on a group, then A
or D-pad Right on a widget to inspect its commands. B or D-pad Left goes
back one level. A running widget can offer quick actions and pin layouts.
Group management appears below the widget names. Reordering and divider
controls apply to the group’s position on the rail.

Opening a menu or flyout explicitly can temporarily move keyboard focus to
the dock. An app that pauses on focus loss may pause then. Click another
app to dismiss the flyout and interact with that app. Hover and direct
playback buttons leave the current app in front.

If WidgetRail starts hidden, a dock you have enabled is available once
the catalogue loads. You do not need to open the overlay first.

The desktop dock grows automatically when a widget offers a taller card
or inline controls. Ordinary icons then stack in pairs, top to bottom,
then left to right. A divider or wide tile starts a new column. With only
ordinary icons or short summaries, the dock uses one row. Short summaries
stay one row high beside taller cards. If a change would
move a control under your pointer, the new layout waits until the next reveal.
The dock can use a compact layout at larger text sizes or when space is
limited. Right-click a widget for its available actions and panels.
The overlay always uses one row. With animations enabled, tiles
move between the two layouts. Clicking the active widget on its main page
can return to the desktop dock on that display. If the app underneath
covers the display in fullscreen, clicking that tile closes the overlay directly
so the dock does not briefly appear over the game.

- Widget order, groups and dividers always follow the overlay rail. Reorder
  widgets there to change both surfaces. A divider separates whole columns
  even when icons are stacked. The dock stays as wide as its contents.
- **Widget appearance** changes only the desktop dock. **Automatic** is
  the default and fits details and buttons to the available space. Choose
  **Icon only** for the regular widget icon, **Live icon** for a small live
  update, or **Detailed card** for details without action buttons.
  **Interactive card** gives available action buttons priority on widgets
  that offer them. Smaller displays and larger text can limit card height.
  Previews illustrate the layouts using available artwork. Changing a
  widget’s overlay icon or width does not override its desktop choice.
  The main live icons switch still turns off live content on both surfaces.
- Click a playback control or **Save replay** directly when available.
  Right-click for more actions. **Extra widget controls** adds shortcuts
  to the widget’s card. Click the body to open the widget or a control to
  open its panel. On smaller displays the arrow beside the icon opens
  a panel or a list of panels. A shortcut explains when its view is already
  pinned. Opening a panel leaves saved pins alone.
- Grouped widgets keep their place in the group. A widget with a live icon
  or a configured shortcut gets one additional card next to the group on
  the desktop dock. Choose **Always** to keep the shortcut available or
  **During activity** to show it while the widget publishes that panel.
  **Off** removes the shortcut. Choose **Icon only** in Widget appearance to
  suppress the temporary live card. Changes to card positions take effect
  on the next reveal so controls stay under the pointer.

Right-click a tile or group and choose **Desktop dock settings…** to open
the same settings directly. With keyboard access, use Shift+F10.

To stop edge hover in one app, bring the app to the front, open the
overlay and go to **Settings → Appearance → Desktop dock → Excluded apps**.
Choose **Exclude** beside the app. Return here and choose **Remove** to
allow edge hover again. You can still open the dock with its shortcut.
WidgetRail stores the app's display name and a hash of its identity.

The dock shows WidgetRail widgets and their controls. Use the Games & Apps widget to launch programs and Task Switcher to change windows.

The dock opens above a bottom taskbar or below a top taskbar. It respects
space reserved by other desktop toolbars. With Windows auto-hide, the dock
leaves room for the taskbar and stays put while you move into the dock.
Secondary taskbar detection depends on what Windows reports. If another
auto-hide dock owns the edge, change the rail and dock edge or
turn on **Keyboard access** in Desktop dock.
Ctrl+Alt+F8 requests focus, the arrow keys select a tile, Enter opens
it and Escape dismisses the dock. The shortcut is optional and subject to
Windows availability. Shift+F1 still opens the normal overlay.

Right-click WidgetRail in the Windows notification area to pause, resume
or turn off the desktop dock. Desktop dock and its shortcut are off by
default. Pausing lasts until you resume or restart WidgetRail.

**Keep selection centered** is on by default. A scrolling dock tries to
center keyboard and controller focus and the widget opened from the radial
chooser. The first and last icons stay near the edges. Turn it off to
scroll only as needed to reveal the selection. Both modes animate radial
switches when scrolling is needed and motion is enabled.
Magnification can be turned off. The accent line marks the selected widget.
Hovering lifts nearby icons without opening a widget. Keyboard and
controller focus add an outline that moves with the icon. Status badges
keep their size. The rail and live icons stay visible while the radial
chooser handles input. Opening a widget from the chooser scrolls its icon
or group into view while the widget keeps focus.

Choose **Commands → Rail and dock → Rail icon width** to change a widget’s
width on the overlay rail only.

- **Automatic** is the default. The tile expands for live details when
  room is available. Playback and replay have priority over performance
  readings. Move the pointer off the dock to let its layout settle.
- **Compact** keeps a square tile, including any live artwork.
- **Wide** expands whenever live details are available, even if the dock
  needs to scroll. A very narrow window can still require a compact tile.

Text tiles fit the current labels up to the width requested by the widget.
Small changes in text length leave extra space in place. The dock waits a
second before shrinking a longer label to avoid moving icons during brief
updates. Graphs and the replay indicator keep a stable width.

Both Automatic and Wide return to square when the widget clears its live
content. A pointer resting over the dock, an open menu or an active reorder
can temporarily hold the existing width so the target stays put. Wide tiles
magnify within their available spacing. The hit target stays fixed.

Spotify and YouTube Music show the cover and two flowing curves. A wide
tile adds the track title. YouTube Music varies the curves’ heights with
bass and overall audio level when analysis is available. Spotify uses
a repeating animation. Reduced motion keeps both curves still.
Hover over a compact tile or a shortened title to see the title and artist.
Screen readers retain playback and track details.

Capture Library shows a recording indicator and
a replay ring, with buffered seconds on the wide tile. Performance Monitor
can show CPU and GPU history while sampling.

Discord shows the voice channel, participant count and microphone state.
Playnite keeps the running game and elapsed session time visible when you
switch widgets. Monitoring ends when the last game closes or the connection
is lost. Open Playnite to discover a game started while it was inactive. Now Playing shows the selected Windows media session with
artwork and progress when available. Playnite and Now Playing clear their
details when they stop observing the source. Controller Mapper can show
the selected non-default profile and its application without the editor
running. For an individual live icon, keep the widget outside a group.

The dock uses available width
before scrolling. If space is tight, the status area can drop the date
and connectivity indicators. Each tile remains one selection target.

Scroll the rail to
browse. Drag an icon to move it, or tap Y or press F2 to start reordering.

Open the widget’s **Commands → Rail and dock** menu to insert a divider, group
widgets or choose **Turn off live icon on the rail**. This keeps the
regular icon visible even when the widget supplies live content. Choose
**Turn on live icon on the rail** to allow it again. Turning off
**Live icons on rail and desktop** in **Rail and dock appearance** disables
live content for all widgets
and preserves individual choices. Host status badges remain visible.

With a group focused, press Up from the bottom rail or Down from the top rail
to enter the widget already on screen. Use Enter, Space,
controller A or a click to open the group and choose a member. Back returns
to the group. With a group open, click another group to switch directly, click its own icon
to close it, or click a widget to open it. The radial chooser still
lists each widget separately and returns to the
individual widget when you go Back. Groups show a mosaic and combined
status badges. Keep a widget outside a group to see its own live content.

Reorder widgets to keep your frequent actions close together. The tray's
controller guide shows the reorder and reload actions. You can disable widgets
you do not use. Settings stays enabled so you can manage the application.

## Manage widgets

**Settings → Widgets** is the place to review permissions, enable or disable a
widget, install packages, and manage versions. **All**, **Built-in**, and
**Widgets** filters share a virtualized scrolling list. Only Settings and Catalogue
are built-in; Production preinstalls ordinary optional packages. Back from details
returns to the selected widget and restores it into view.

- **Install** opens the overlay file chooser for a `.wrwidget` package. Use the controller, keyboard or mouse to choose a file and review its permissions before installation. Fresh installs start enabled and ask for permissions when features need them.
- **Update:** use **Catalogue → Updates** for catalogue add-ons, or **Update from file** in widget details for a local package. Updates preserve enabled/disabled and stopped state, permissions and saved data; new permissions are not granted automatically.
- **Publisher review** applies to each widget ID. Verify a new publisher’s
  root fingerprint independently. If the key changes unexpectedly, keep the
  installed version and check with the publisher. Uninstalling does not reset
  the trusted key. See [Security and trust](../maintainers/security-and-trust.md).
- **Revert:** disable the widget, open **Technical details**, and choose **Revert to previous version**. Ordinary updates keep one backup and clean older versions automatically. Use the normal update action to return to the newer version.
- **Uninstall:** remove an optional widget from its details, including one preinstalled by Production. If it is enabled, confirm **Disable and uninstall**. Its host-owned saved state, configuration and browser data are removed as part of that confirmation.
- **Clear local data:** reset the selected widget's saved state, configuration and browser data, then restart it. This includes website sign-ins, bookmarks/history and profile-specific extension settings. Downloads, externally owned provider data and separately stored integration credentials are kept.

Settings and Catalogue belong to the application release and are not separately
uninstalled or updated from a package file. Every other widget uses the same
installation, update and removal controls, regardless of its publisher or bundle.
Production seeds its initial selection once; later app updates do not reinstall a
widget you removed or overwrite its selected package version.

If an installed package duplicates a sealed built-in identity, Settings labels it
an **Unused copy** and offers **Manage built-in version**. This applies to the core
widgets, not the optional packages preinstalled by Production. Local Data controls
apply only to the copy you select.

## Permissions

Enable only the Windows capabilities you want a widget to use. A permission
describes access such as reading audio devices or switching windows. Built-in
widgets receive their declared host capabilities by default; explicit user
denials are preserved. Optional packages receive no capability grants from
installation, including Production's initial packages. Full-access approval and
capability consent are separate decisions. See
[capabilities](../reference/capabilities.md) for the exact trust boundary.

A **full-access** widget runs as an ordinary Windows application and can do more
than a sandboxed widget. Review its source and publisher before enabling it.
An integrity checksum detects changed bytes; it does not establish who wrote them.

## Controller options

### Tray quick actions

Open the radial tray menu and choose **Assign quick action…**. Pick a direction, then
choose an action under its widget name. **Settings → Controllers → Tray quick
actions** opens the same editor. Assigned actions show their directions. When
you select one for another direction, choose whether to move it or keep both
shortcuts. Choose **Clear assignment** to free a direction.

On the radial tray, press the D-pad direction shown beside the wheel to run
its action. The wheel shows the highlighted widget's name in its center.
An empty direction opens the chooser. The left stick and keyboard
arrows navigate widgets. With mouse or keyboard, open **Quick actions** beside
**Manage pins**. Select a favorite to run it, an empty direction to assign it,
or **Edit assignments…** to change existing bindings. A moving border marks
an action still in progress. Reduced motion uses a stationary outline.

All four directions start empty. Press an empty direction to choose an action. The chooser groups actions by installed widget. A saved assignment stays visible if its provider or target becomes unavailable. YouTube Music offers Play or pause, Previous song and Next song when its player and queue support them.

With Capture Library installed, expand **Capture Library** to assign a screenshot, clip or replay command. If you assign **Save replay** with **Start replay** as its fallback, the hint reads **Start replay** while replay is off. It reads **Save replay** once buffering starts and enables saving when video is available. The capture shortcut keeps your selected widget in place and uses your saved capture settings. Reopen the overlay to finish a clip early. Successful captures save automatically.

### Widget navigation

D-pad and left stick normally move focus. If there are no more controls in that
direction but the container can still scroll, navigation scrolls the remaining
content. The right stick scrolls directly. The old **Hold D-pad to scroll**
preference is not exposed by the WinUI frontend.

Choose either **View + Menu** or **Guide** as the opening shortcut. Optional
Exclusive control has separate driver requirements and compatibility limits.
Changing it may require reopening other applications before the change takes effect.
See [Compatibility](known-limitations.md) before using it.

## Stop a widget without disabling it

Choose **Stop widget** at the bottom of its tray menu. This ends its background
work, playback, browser connections, additional pages and all its pins. Saved
sign-ins, permissions, configuration and remembered pin size/position remain.
Other widgets keep running.

The widget stays in the rail and radial chooser. Opening it shows **Widget
stopped** with **X Reload** and a Reload button, rendered by the host without
starting the worker or browser. **Start widget** is also available in the tray
menu. Only explicit start/reload clears the stop: switching widgets, reopening
the overlay, restarting the PC, package updates and intents do not. Stopped
widgets are unavailable as intent destinations until reloaded.

Disable removes a widget from the chooser. Stop remains remembered if it is
disabled and enabled again. The single Stop widget command replaces Stop webapp
session; website controls continue to manage permissions, new-window behavior
and profile data.

![Illustrative themes from an earlier WidgetRail build](../images/themes.png)

*Earlier-build illustration; the current theme list and settings above are authoritative.*


## Capture confirmations

The screenshot and recording confirmation dialogs include a **Don’t ask again**
checkbox. Choose **Proceed** to remember it; Cancel never saves the choice.
Each widget remembers screenshots and recordings separately. Capture permissions,
countdowns and recording controls remain unchanged.

Use **Settings → General → Restore capture confirmations** to ask again in every
widget. This restores confirmation prompts only; it does not change permissions
or capture quality settings.
