# Controls and everyday use

The controller guide at the bottom of the overlay shows actions for your
current focus. A widget can provide its own shortcuts.

| Input | Usual action |
|---|---|
| Shift + F1 | Show or hide the overlay on new profiles |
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

With a keyboard, use arrows, Enter and Escape to navigate. **Shift + F1** opens
and closes the overlay by default on new profiles. Existing profiles keep their
saved settings. In **Settings → Controllers → Overlay keyboard shortcut**, you can
disable the shortcut, record a different combination or reset the keys to
**Shift + F1**. Resetting the keys leaves the enable checkbox unchanged.
Save checks availability with Windows. A conflict leaves your previous binding intact.
Windows-reserved combinations cannot be reassigned. A bare typing key is consumed
globally while its shortcut is enabled.
Text fields can use the built-in controller keyboard.

## Inspect a widget on the rail

Right-click a widget to see its available commands while keeping the current
widget open. Press Escape or Back to dismiss the menu. Choose **Open** or
left-click the icon to enter the widget.

The menu can show background actions and pin layouts the widget has already
published. For example, you can pause music without leaving your game library.
A stopped widget offers **Start widget**. Open a widget to access controls that
require its full interface. The controller's Commands menu and radial shortcuts
remain available separately.

## Open the overlay in Xbox mode

If your controller can send keyboard input from an onboard hardware profile,
you can use a controller button to open and close WidgetRail in Xbox mode.
This works independently of WidgetRail’s Controller Mapper, which pauses in
Xbox mode.

1. In **Settings → Controllers → Overlay keyboard shortcut**, enable the
   shortcut and check its binding. The default is **Shift + F1**.
2. In your controller’s configuration app, assign a spare button or paddle
   to send that same shortcut. If the controller can only send one key,
   choose an available function key in WidgetRail and assign it to the button.
3. Save the profile to the controller, select it and try the button in Xbox mode.

Hardware support varies by controller. If yours cannot store keyboard mappings,
use a keyboard or the desktop dock.

## Remap game controls

In [Xbox mode](known-limitations.md#xbox-mode), remapping pauses with Exclusive
control. Return to the Windows desktop to use your layouts.

Open **Controller Mapper → Remap button**. Press and release the button you
want to change, then press and release the one the game should receive.
Selecting an existing row opens **Controller**, **Mouse**, **Keyboard** and
**Disable button**. Navigate immediately with the D-pad or stick. A selects
and B goes back. Choose **Controller → Record a button press** to listen
for a replacement instead. While recording, View (Create on PlayStation)
switches to browsing and Menu (Options) cancels. Press one button at a time.

From any mapping row press Left to reach the main action in the header.
Right or Down from the main action returns to your row. The action hint
and edit status appear above the list. The profile menu separates **Saved profiles** from
**Create or import**. **Editing** identifies the layout you are changing.
**Active profile** shows the layout used outside WidgetRail. **Current app**
shows the application you were using when you opened the overlay. If Desktop
is linked to ChatGPT with automatic activation off, Default stays active
until you activate Desktop from **Profiles**. An all-apps override stays
active when you switch apps.
When Exclusive control is off or waiting for a controller, the mapper shows
that status instead.

In **Options**, changing a saved profile’s name, linked app or automatic activation
turns **Done** into **Save**. The button pulses while edits are pending unless
motion is reduced. **Cancel** or Back discards those edits. Pending
button and stick changes stay in **Review changes** with Undo available.
If the app already uses another automatic profile, confirm the replacement
before saving. Changing saved profiles ends manual session overrides.

**Swap** exchanges the two assignments. **Use both** gives
both buttons the same output and can leave an action without a button.

The first edit creates a copy of Default. Use **Options** to name the layout
and link it to the app you were using before opening WidgetRail. **Activate
automatically** starts on for new controller layouts and off for desktop layouts. An unlinked layout never
activates automatically.

In **Settings → Controllers → Exclusive control**, turn on **Preferred
controller at startup** to remember the active device. WidgetRail will
wait for it at startup. With this setting off, WidgetRail selects an
available controller when Exclusive control starts.

## Switch to another controller

With Exclusive control on, disconnect the old controller and connect the
new one. Wait a few seconds, then use your usual overlay shortcut on it.
Press **Guide / PS** or, for the two-button shortcut, **View + Menu**
(**Create + Options** on DualSense).

Choose **Switch controller** with A or Cross. B or Circle cancels before
confirmation. Ignoring the prompt for 20 seconds or reconnecting the
original controller before confirming keeps the original selection.

**Switching controller…** stays visible until the new controller is ready.
Release any held buttons and triggers and center both sticks. **Hide**
dismisses the progress display while the switch continues. A switch does
not overwrite a saved startup preference.

Only one replacement is monitored at a time. If several gamepads are
connected and the prompt does not respond, leave just the replacement
connected. A running game that already saw the replacement controller
might need a restart if it responds twice.

## Choose the virtual controller

The release uses ViGEmBus with Xbox 360 output for both Xbox and DualSense
controllers. If a previous test build saved VIIPER or DualSense output, open
**Settings → Controllers → Exclusive control** and choose **Use ViGEmBus with
Xbox 360**. Turn on Exclusive control when ready. This keeps saved profiles
and the preferred physical controller. Automatic with Xbox 360 output already
uses ViGEmBus on this build.

When Windows switches to its secure desktop for a UAC prompt, release the
controls and use the D-pad. WidgetRail passes the original controller buttons
through without your remaps. Release the controls again after dismissing the
prompt to resume navigation in the overlay.

## Switch profiles manually

From **Profiles**, choose **Activate** beside a saved profile. You can also
choose **Activate** in the editor after saving. The profile name opens it for
editing. Activating a saved layout preserves any unsaved edits.

- **Activate for current app** shows the app you will return to. The override
  ends when you change apps. If the app cannot be identified, select it in
  Task Switcher and reopen the mapper.
- **Activate across all apps** follows you between apps. This includes any
  mouse and keyboard assignments in the profile.
- **Return to automatic** clears either override and reapplies the saved
  rules for the current app. It is also available on the active profile row.

Both choices work for controller and desktop layouts, regardless of the
saved app link or automatic activation setting. Restarting WidgetRail or
changing a saved profile clears the manual choice. The built-in Default
layout can temporarily restore original controls for the current app.

When WidgetRail automatically switches layouts, a brief Controller Mapper
banner shows the layout and application names. Switching to an app without a
matching layout shows **Default controls restored** if a custom layout was
in use. While Exclusive control waits for a controller, WidgetRail keeps
the layout ready without announcing changes. Reconnecting does not replay
those changes. Reopening the overlay for the same app stays quiet. These banners
follow Controller Mapper’s notification preferences and leave no unread entry.

Use **Test layout** to check one assignment at a time, then **Review changes**
and **Save layout**. You can edit with Exclusive control off. Applying a
layout requires Exclusive control. If the mapper shows **Exclusive control
is off**, choose **Set up Exclusive control** to go directly to its switch
in Settings. Review the driver status and turn it on there. If it already
says **Waiting for controller**, reconnect it or use the overlay shortcut
on the replacement controller. The mapper
can stay closed while WidgetRail runs.

Overlay controls and opening shortcuts stay unchanged. LT and RT (L2 and R2)
normally send analog values to the game. Assign a mouse click or key to
replace that trigger outside the overlay. Choose **Restore analog trigger**
to go back. A held mouse click supports dragging. Keys fire once per pull.

## Use a controller on the desktop

Open the profile list and choose **New desktop profile**. Choose
**Review changes → Save layout** to confirm the new assignments. Saving
alone leaves this preset off.
With Exclusive control active, choose **Activate** and select the current
app or all apps. The layout takes effect when you close the overlay.

For an app-specific profile, open **Options** while the desired app is the
return destination and select **Use for** that app. Leave **Activate
automatically** off for manual control. You can activate the layout
temporarily for a different app without editing the link.
Turn on **Activate automatically**
if you want the layout to return with the app. Use a linked copy per app.

| Control | Desktop preset |
| --- | --- |
| Left stick | Move the pointer |
| Right stick | Scroll vertically or horizontally |
| A / B | Left click / right click. Hold to drag. |
| X / Y | Enter / Escape |
| D-pad | Arrow keys |
| Left / right bumper | Alt + Left / Alt + Right |
| Left / right stick click | Middle click / Space |

Below the triggers, use **Stick movement** to choose Controller, Mouse
pointer or Scroll for each stick independently of its click.
For a shortcut, choose **Keyboard**, toggle Ctrl, Shift or Alt as needed,
then choose a key. Each press sends one keystroke. These controls work
outside the overlay. Some elevated apps may ignore desktop input.

## Import controller profiles

To import a PadForge layout, open the profile list and choose **Import
PadForge**. Select one slot from a current .pfprofile export and match its
numbered inputs to your own pad. Named gamepad buttons are matched for you.
Back returns to the slot list if the export has multiple slots.

Direct base-layer mappings can import controller buttons, left, right and
middle clicks, single supported keys and shortcuts where one input sends a
key with Ctrl, Shift or Alt. Complete named X/Y stick pairs can control
the pointer or scrolling. WidgetRail uses its own speed and dead zones.
Triggers can send clicks and keystrokes. Keyboard output is one stroke
per press, so held modifiers and continuous movement keys behave differently.

Check the warnings before creating the draft. Inactive slots, shifted actions,
macros, mixed devices, touchpads, unsupported keys, incomplete axes, standalone
modifiers and ambiguous combinations are skipped. Unmatched controls keep
their usual behavior. An empty output doesn’t identify a physical button, so
disable any unwanted buttons in the draft. Link an app yourself before
using automatic activation. The original file stays unchanged.

## Type into a game

First put the cursor in the game’s text field. Open **Tray → Task Switcher →
Game keyboard**. Check the destination. Choose **Write a draft** to type in
WidgetRail, then **Insert** to return to the app and insert the text once.
You still submit it yourself. If the game cannot regain focus, reopen the
draft for that same window within two minutes. A partial insertion is never
automatically repeated.

Check **Remember for** to reuse your choice for that application. To change
it, right-click Game keyboard or focus it and press X. Clear the checkbox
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

Focus either icon beside the clock to show its panel immediately. Enter the
list with **Up** on the bottom rail or **Down** on the top rail. **B** returns to its icon without clearing notifications or opening the
widget wheel; B again follows the usual radial-chooser Back behavior. Left/Right
moves between the icons and rail.

**Hold Y** on the rail or radial chooser to enter Notifications when there
are pending entries, or Task Switcher otherwise. To go directly to **Task
Switcher**, choose it in the tray menu. **A** switches to a selected window and hides
the overlay. **X** asks the app to close that window. Its row shows
**Closing…** while the request is pending. Check the app for a save prompt
if the window stays open. Task Switcher is built into the host and has
no live thumbnails or widget permissions.
[Switching details and Windows limitations](../reference/task-switcher.md).

## Now Playing

Now Playing lists widget players first, followed by Windows media sessions.
Use Left and Right to move between players and Down to reach playback controls.
Windows can report a browser session for the same video. Both entries stay
available because matching titles alone cannot identify the player.

Select a player to stay with it across track changes. Use **Follow Windows**
when available to return to automatic selection. A player with no usable
track information appears with its source and playback state. Controls depend
on what that session supports. The dock controls and the **Player** flyout
share the selection with Now Playing. The system media keys keep their existing routing.

## Audio Mixer

Focus an application's volume slider and press **Y/Triangle** to star or unstar
it. Starred applications show a star beside their name in a separate **Starred**
section above Master Output. Other applications remain below the device and
microphone controls. **A/Cross** toggles mute. Left/Right adjusts volume. The speaker icon shows
mute state while the slider and its focus outline stay in place.

The slider keeps focus when its row moves. **WidgetRail WebView** marks a shared
Windows session when WidgetRail can verify its owner. Muting that session may
silence more than one widget. A separate **· Player** row adjusts just one
participating local player, including [Spotify](../../samples/SpotifyWidget/README.md#volume-and-shortcuts)
on this device, [YouTube Music](../../samples/YtMusicWidget/README.md) or
[YouTube](../../samples/YouTubeWidget/README.md) when available. These sliders
control the player inside the app. A muted Windows session still silences it.
Use Discord’s voice controls for calls.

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
- Directional input stops at the edges of a widget, even when you hold the
  stick or an arrow key. Use B at the root to switch widgets.
- When the rail already has focus, Left/Right previews widgets and enables
  their dashboard shortcuts. Enter with A or move toward the widget using
  Up from the bottom rail or Down from the top rail. B opens the radial chooser.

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
