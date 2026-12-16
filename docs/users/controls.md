# Controls and everyday use

The controller guide at the bottom of the overlay shows actions for your
current focus. A widget can provide its own shortcuts.

| Input | Usual action |
|---|---|
| View + Menu | Show or hide the overlay; configurable to Guide in Settings |
| D-pad / left stick | Move focus |
| A | Activate the focused control |
| B | Go back; at a widget's top level, return to the tray |
| Right stick | Scroll a scrollable area |
| Menu on the tray | Open widget/pinning options |
| Y on the tray | Tap to reorder. Hold for pending notifications or Task Switcher |

The mouse wheel and right stick scroll freely inside lists, shelves and grids.
On Playnite Home, scroll up to the top of Recent Activity, then scroll up
again to return to Games. You can leave the pointer over the activity cards.
Use the D-pad, left stick or arrow keys to resume moving between items.

With a keyboard, use arrows, Enter and Escape to navigate. Configure **Settings →
Controllers → Overlay keyboard shortcut** to open and close the overlay from other
applications. It is off by default. The editor can enable the shortcut, record a
key with optional Ctrl/Alt/Shift/Windows modifiers, or reset the choice to F1.
Save checks Windows availability; a conflict leaves your previous binding intact.
Windows-reserved combinations cannot be reassigned. A bare typing key is consumed
globally while its shortcut is enabled.
Text fields can use the built-in controller keyboard.

## Remap game controls

Open **Controller Mapper → Remap button**. Press and release the button you
want to change, then press and release the one the game should receive.
Selecting an existing row skips the first press. Choose **Choose from list**
with the mouse or press View (Create on PlayStation) to browse or disable
the output. Menu or Options cancels. Press one button at a time.

**Swap** exchanges the two assignments. **Use both** gives
both buttons the same output and can leave an action without a button.

The first edit creates a copy of Default. Use **Options** to name the layout
and link it to the app you were using before opening WidgetRail. **Activate
automatically** starts on for each new profile. An unlinked layout never
activates automatically. For a manual layout, choose **Apply for this session**
while the intended app is the verified destination. Changing foreground apps
ends that manual selection. If the app cannot be identified, select it in
Task Switcher, then reopen the mapper and refresh.

When WidgetRail automatically switches layouts, a brief Controller Mapper
banner shows the layout and application names. Switching to an app without a
matching layout shows **Default controls restored** if a custom layout was
in use. Reopening the overlay for the same app stays quiet. These banners
follow Controller Mapper’s notification preferences and leave no unread entry.

Use **Test layout** to check one assignment at a time, then **Review changes**
and **Save layout**. You can edit with Exclusive control off. Applying a
layout requires Exclusive control. If the mapper shows **Exclusive control
is off**, choose **Set up Exclusive control** to go directly to its switch
in Settings. Review the driver status and turn it on there. If it already
says **Waiting for controller**, reconnect your controller. The mapper
can stay closed while WidgetRail runs.

Overlay controls, the opening shortcut,
stick movement and trigger values keep their original meanings.

To import a PadForge layout, open the profile list and choose **Import
PadForge**. Select one slot from a current .pfprofile export and match its
numbered inputs to your own pad. Check the skipped assignments and review
the new draft. Back returns to the controller list if the export has
multiple slots. Only direct base-layer buttons and shared digital outputs
carry over. Inactive slots, shifted actions, macros, analog tuning and
multi-device combinations are skipped. Unmatched controls keep their
usual behavior. An empty output doesn’t identify a physical button, so
disable any unwanted buttons in the draft. Link the app yourself before
using automatic activation. The original file stays unchanged.

## Type into a game

First put the cursor in the game’s text field. Open **Tray → Task Switcher →
Game keyboard**. Check the destination. Choose **Write a draft** to type in
WidgetRail, then **Insert** to return to the app and insert the text once.
You still submit it yourself. If the game cannot regain focus, reopen the
draft for that same window within two minutes. A partial insertion is never
automatically repeated.

Check **Remember for** to reuse your choice for that application. To change
it, select the gear on the Game keyboard row or press X. Clear the checkbox
and select a mode to forget the choice. Cancel leaves it unchanged.
**Settings → Controllers → Game keyboard → Reset saved modes** clears all
saved choices after confirmation. WidgetRail saves a verified app identifier
and the mode. It never stores what you type in these preferences. If direct
input is temporarily unavailable, you can draft without losing the saved choice.

With Exclusive control active, **Type directly** sends Unicode to the
foreground window. For games that use physical keys, **Compatibility mode**
supports printable US keys with Caps Lock off. Use the D-pad or left stick to
move, A to type, X for Backspace, Y for Space, LT for Shift and LB/RB for the
caret. **Move** switches between the top and bottom. B or RT closes without
submitting. **Send Enter** is a separate key and can submit a message.

With the English interface, the floating keyboard offers up to three
suggestions beside the app name after two letters. Move up past the number
row and press A, or click a suggestion. Choosing **web** after **we** sends
only **b**. Add a space yourself with Y. Suggestions use the built-in
dictionary and only the current word typed on these keys. Moving the caret
with LB or RB, closing the keyboard or a failed edit clears that word.
The keyboard cannot detect edits made directly in the game.

The keyboard cannot check which field is active or whether a game accepted
input. Use it only for ordinary text. A game may pause or lose its chat
field when the overlay opens, ignore simulated keys or hide the keyboard in
exclusive fullscreen. With Exclusive control off a game may also receive
controller presses. See [compatibility](known-limitations.md#games-and-controller-input).

## Run a quick action without opening the overlay

In **Settings → Controllers**, open **Tray quick actions** to assign a widget action
and an optional global keyboard shortcut to a direction. The dedicated **Save replay shortcut** is separate. [Tray quick actions](customization.md#tray-quick-actions)
explains choosing a fallback. If an action requires a permission prompt or
selection, open the overlay to continue. See [troubleshooting](troubleshooting.md)
if the shortcut only fails in a game.

## Stop or restart a widget

**Stop widget** keeps a widget stopped until you start it again, including across
overlay restarts. Settings is always available and does not offer Stop widget;
its Restart widget action remains available. Old saved stop choices for Settings
are ignored. Settings still suspends when hidden.

## Task Switcher and Notifications

Focus either icon beside the clock to show its panel immediately. **Up** enters
the list. **B** returns to its icon without clearing notifications or opening the
widget wheel; B again follows the usual radial-chooser Back behavior. Left/Right
moves between the icons and rail.

**Hold Y** on the rail or radial chooser to enter Notifications when there
are pending entries, or Task Switcher otherwise. To go directly to **Task
Switcher**, choose it in the tray menu. **A** switches to a selected window and hides
the overlay; **X** asks the application to close that window normally. Task
Switcher is built into the host and has no live thumbnails or widget permissions.
[Switching details and Windows limitations](../reference/task-switcher.md).

## Audio Mixer

Focus an application's volume slider and press **Y/Triangle** to star or unstar
it. Starred applications show a star beside their name in a separate **Starred**
section above Master Output. Other applications remain below the device and
microphone controls. **A/Cross** toggles mute. Left/Right adjusts volume. The speaker icon shows
mute state while the slider and its focus outline stay in place.

Windows may group several WebView2 players under one mixer session. To adjust
only the music, use the slider in [Spotify](../../samples/SpotifyWidget/README.md#volume-and-shortcuts)
or [YouTube Music](../../samples/YtMusicWidget/README.md).
The same slider keeps focus when its row moves.

Stars are saved across widget and app restarts. They match application display
names because audio session IDs are temporary; sessions with the same name share
a star. Closed applications appear again when they create an audio session.

When a mixer action needs permission, one review covers application/master audio,
device switching and microphone-level controls. Spatial sound has its own optional
review. Already-approved controls work without requesting unrelated permissions;
starring applications requires no audio-control permission.

## Controller keyboard

Click a widget field or press Enter on it to start typing in a compact editor.
It opens beside the field when there is room and centers over a small widget
or pin. Use the keyboard icon to show or hide the on-screen keys.

Open the field with **A** or touch to see the keys immediately. If you switch
to a controller mid-edit, move the left stick, use the D-pad or press A to
show the keys. The first press reveals the keyboard without typing. B still
cancels and RT still confirms. Typing on a physical keyboard returns to the
compact editor. Moving the mouse alone leaves the layout unchanged.

The D-pad and left stick wrap around the keyboard's rows and top/bottom edges.
Use A/Cross to type the selected character or activate an action.

| Input | Keyboard action |
|---|---|
| Hold A/Cross on a character or Space | Repeat that character |
| X/Square (hold to repeat) | Delete before the caret |
| LB/RB (L1/R1; hold to repeat) | Move the caret left/right |
| LT/L2 | Toggle uppercase letters |
| Y/Triangle | Clear the draft |
| RT/R2 | Submit the draft |
| B/Circle | Cancel |
| R3, for private text | Show/hide the password |

Character repeats begin after 400 ms and continue every 90 ms. After at least
four repeated character steps and one second held, deletion/caret movement can
advance by words every 250 ms. Private fields keep character steps. Moving to another key or
changing the character layer cancels a held character. Actions such as Clear,
Done, Cancel, Shift, Paste and Show/Hide never repeat.

The bottom-row **Paste** key inserts clipboard text at the caret or replaces the
selected text, without closing the keyboard. It also works in password fields,
which are masked by default, and website fields using the browser's normal paste behavior.

The caret remains visible while controller keys have focus. Private text starts
hidden whenever an editor opens. Switching from native mouse/keyboard editing
of a password back to controller editing starts the controller caret at the end;
use LB/RB to position it. Ordinary text retains its native selection.

Physical keyboard paste remains available, including Ctrl+V and Shift+Insert.
The letter keyboard starts on Q. The number pad starts on 5. When a virtual
key has focus, physical Left/Right move the caret, Space inserts a space and
Enter confirms the draft. Escape cancels it. In the compact editor, press
Up to reach available suggestions and Enter to accept one without submitting.
The keyboard sizes responsively while keeping every key and action visible without
scrolling. It can extend outside a small widget or pin.
Hiding the overlay or leaving the widget cancels an unsubmitted widget-field draft.

Click a website field with the mouse to type directly into the page.
With a controller, point at a field and press A to open the keyboard, including
a field that already has focus. These edits reach the page
as you type. The keyboard floats beside the rendered field without shrinking the
webpage, preferring below the field and using the space above or beside it when needed.
B or Done closes the keyboard and keeps the edits; **Send Enter** is
the explicit action for sending an Enter key to the website. Existing password text
is represented only by masks. Widget fields, browser addresses and website text
prompts keep the draft/confirm behavior described above.

## Websites and notifications

Use [Browse with a controller](browsing.md) for pointer, D-pad, toolbar, live
website typing and new-window controls. [Webapps](webapps.md) explains adding
and managing your sites. [Notifications](notifications.md) covers the bell,
opening/dismissing entries and per-widget delivery choices.

## Switch widgets with the radial chooser and rail

The radial chooser and horizontal rail are both available. Older rail-only
preferences are retired without changing your other settings.

- Press B at a widget's top level to open the wheel. Nested pages and menus still
  handle Back first.
- Move down past the widget's bottom row to enter the rail. Left/right previews
  widgets and enables their dashboard shortcuts. Press A or move up to enter.
  B opens the radial chooser with the current widget selected.

The wheel opens over retained widget content without changing its layout. Point
the left stick toward a widget to preview it, then press A to enter. D-pad and
keyboard arrows move between slots. B returns to the selected preview.

Each page holds eight icons with accessible names and tooltips. The center shows
the paging controller hint. Its preferred diameter is 400 logical pixels, scaled
by display/interface settings and reduced to fit available space. Hold the right
stick left/right to change pages. Browsing pages preserves the selected widget
until you choose another icon. Release the left stick before pointing at an icon
on the new page. Menu and Y retain their tray actions.


View keeps its pinned-view focus shortcut. Inside a widget, the right stick
still scrolls; release it to neutral when moving between the wheel and a widget.
If Windows composition is unavailable, WidgetRail uses the rail as a fallback.

## Settings and system controls

Settings controls appearance, scale, themes, widget order and enablement,
permissions and controller behavior. Settings itself remains enabled.
The Quit and Restart buttons in its header affect **WidgetRail**, not Windows.

The **Power** widget controls the PC. Sleep is immediate. Restart and Shut down
ask for confirmation, with Cancel selected first.

The tray clock shows local time. Its internet indicator reflects connectivity
over Wi-Fi or Ethernet; the Bluetooth indicator reflects radio power.

## Pin a supported view

Use Menu on a tray icon to manage pinning. Pin controls also let you adjust or
remove an existing pin without finding the icon that originally created it.
With several pins, the named chooser selects the target and outlines its window.
**A** confirms that target. **B** cancels the chooser. Up to six pins can coexist.
A widget decides which views it supports for pinning; the full widget is not
automatically a pin option.

## Review permissions

Optional sandboxed widgets request specific permissions for Windows operations,
including packages preinstalled by Production. Review them under Settings → Widgets.
Settings and Catalogue have host-managed defaults; explicit denials are preserved.

A **full-trust application** widget is different: it runs with your ordinary
Windows user access. Only enable one from a source you trust. See
[Security and trust](../maintainers/security-and-trust.md).

![Illustrative radial chooser from an earlier build](../images/overview-games-apps-radial.png)

*Earlier-build illustration; follow the current on-screen guide for available actions.*
