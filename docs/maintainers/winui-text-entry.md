# WinUI host-owned text entry

`UI.TextEntry` and `UI.SensitiveTextEntry` publish a bounded value/placeholder and
final-value action. Ordinary fields can explicitly opt into protocol 88
[whole-entry suggestions](../reference/text-suggestions.md), receiving transient
queries through a bounded read lane. Protocol 96 adds optional input purposes and local English word completion.
Existing ordinary fields remain commit-only.

The presenter renders a focusable opener. One `WidgetTextEntryDialog` owns
the native `TextBox` or protected `PasswordBox`, the controller keys, suggestions
and final commit. The initiating field supplies placement geometry independently
of the presenter that owns the edit. The popup tries below and above the field,
then centers on the owner and clamps to the monitor work area. A field without
a visible opener, such as a folder name prompt, uses the centered placement.

| Entry point | Initial behavior |
| --- | --- |
| SDK widget fields in widgets and interactive pins | Native clicks and keyboard activation focus the compact editor. Controller commands and touch open the full keyboard. |
| Browser address and webapp address/name | Same buffered edit with an explicit confirmation. |
| File picker | Desktop search and path editing stay inline. The new folder prompt remembers its opening mode across a rejected name. |
| Website fields | Native mouse typing stays in WebView2. The controller's live editing surface retains the read-only mirror and exact field binding. |
| Website prompts | A native keyboard-focused page can open a compact buffered prompt. |
| Presentation-only content | No editable control. |

Mode changes retain the same native editor and suggestion request state. Only a
routed navigation or controller gesture requests expansion. The takeover
press cannot type, clear or start a repeat. B and RT retain cancel and commit.
The controller guide reflects the current mode. A protected field returns to its
masked state on collapse. PasswordBox keeps its native selection private, so
controller editing resumes at the end of the password.

- A activates a virtual key; B cancels; X removes the preceding character; Y clears.
- LT changes letter case; RT commits; LB/RB move the edit insertion point.
- X and LB/RB repeat after 400 ms at 90 ms per character. After at least four
  character repeats and one second of holding, ordinary fields advance by words
  at 250 ms intervals. Character insertion and passwords never accelerate to words.
  Release, direction/focus/owner changes and conflicting input reset the gesture;
  there are no catch-up bursts. Buffered edits use Windows word segmentation;
  browser edits use native Ctrl+Backspace/arrow commands after validating the field.
- Menu inserts Space and View pastes on release. The View+Menu visibility chord,
  conflicting buttons and interrupted ownership cancel these pending shortcuts.
  Their ordinary clickable keys remain available; L3/R3 keep suggestion controls.
- D-pad/normalized directional movement uses native XY focus within the keyboard.
- Printable physical input returns buffered edits to the compact editor. Enter
  confirms the draft even from a virtual key. In compact mode the focused
  suggestion or action button keeps its native activation. Escape cancels.
  Native IME confirmation and cancellation take priority during composition.
- The host has no second controller reader or raw-button queue. The existing
  normalized input ingress routes the keyboard before widget shortcuts.
- Prompts use the existing licensed controller fonts and update with controller
  family. Theme follows the owning presenter. The popup can extend beyond
  small windows while remaining within the monitor work area.

An edit captures opener identity and the widget/runtime/presentation/session/scope
owner, action, original value, input kind and maximum length. Harmless snapshots
keep the edit and dispatch with current snapshot authority. Changing any of those
semantic fields, removing/disabling the opener, changing scope/owner, hiding the
host or disposing the presenter cancels without dispatch. Closing restores only a
still-valid opener. Dismissal revokes authority and clears buffers immediately;
a late native close cannot commit or steal focus from a newer edit. Reopening
waits for the previous native dialog to close.

Sensitive declarations start empty, use PasswordBox's protected UIA semantics,
allow user-requested paste and reveal, and never copy intermediate values into snapshots or
widget state. Commit transfers one bounded string and clears the editor. Cancel
transfers nothing. Callback failures are replaced with a fixed diagnostic without
the original exception or inner exception, because callbacks could echo a secret.
Managed/native string allocation is not represented as guaranteed memory zeroing.

## Optional suggestion lane

Protocol 88 carries an ordinary field's source key and result limits. The host
debounces transient queries, rejects stale session/revision/owner responses, and
keeps fixed native button slots above the keys. Only result/status content changes;
arrival cannot move focus. The suggestion region grows upward while the editor
and keys retain their positions. Selection replaces the whole
field, keeps the keyboard open, and requires Done. There is no instructional text
inside the suggestion area. Native buttons retain mouse, keyboard and controller
activation, theme resources, accessible labels and full-label tooltips.

Protocol 89 adds bounded field timing: debounce, minimum request interval, and
provider deadline. The deadline travels through the worker RPC rather than being
cut short by the ordinary RPC default. A queued UI update must match the exact
current state object, not just its query revision: loading and results can share
a revision, but delayed loading must never replace ready results. Publication is
serialized with retirement, and closing suppresses all later UI callbacks.

The runtime executes at most one author suggestion callback per worker outside
the action lane. Its independent deadline cannot be blocked by synchronous author
code or cancellation callbacks. A timed-out callback retains capacity until it
drains. The bridge/session revalidate the active ordinary field and never start a
worker just for suggestions. Password and browser live-edit keyboards are excluded.

Main-window deactivation must distinguish transferring activation to an owned
keyboard PopupHost from leaving the process. Resetting input unconditionally
closes the popup before pointer activation can reach its buttons. Owned transfers
now retain transient UI; external process transfers keep the existing reset rule.

## Validation

Build the WinUI x64 project with the analyzer and a unique binlog. Launch packaged
mode with `winapp run ... --no-build --arch x64 -p Platform=x64 --detach --json
--args '--validate-text-entry'`. No physical controller owner is acquired.

The autonomous page exercises native controls, focus and normalized controller
routing, not a mock dialog. It writes pass/fail and check names only to
`%LOCALAPPDATA%/WidgetRail/WinUI/diagnostics/text-entry-result.json`; committed
values are never written. It covers initial/repeated opening focus, native keyboard
navigation, family changes, max length, caret editing, commit/cancel, scope/owner
and declaration replacement, secret cleanup, UIA password semantics and callback
redaction. Production-widget keyboard integration, physical controller acceptance,
full high-contrast/scaling coverage and global motion-policy integration remain
part of migration validation, not claims established by this fixture.

## Unicode editing and accessible values

Controller caret movement, insertion, selection replacement and backspace use
`.NET StringInfo` text-element boundaries. Emoji, combining sequences, joined
emoji and regional-indicator flags are not split into UTF-16 fragments. Native
selection endpoints inside a text element expand to safe boundaries for deletion
or replacement. The SDK limit remains UTF-16 length; insertion rejects overflow
without truncating input. Ordinary and protected editors share this policy.

The opener remains a native command button. Its native automation peer exposes
the current ordinary value through a read-only Value pattern, independently of
the accessible label. Editing still requires invoking the button and committing
the native dialog; UIA SetValue cannot bypass that session. Authored value updates
raise the standard value-property event. A sensitive opener reports protected
semantics, stores no accessible value and exposes no Value pattern. Even a
previously acquired value provider returns no value after protection is enabled.

## Popup scaling and retained edits

The host keyboard's native ContentDialog is outside OverlayScaleRoot. It therefore
receives interface zoom once through owned popup metrics, like native menus and
tooltips. Key/editor font sizes also receive the theme's text scale and Bold Text
policy; controller glyphs and layout gaps follow interface zoom alone. A native
TextBlock title avoids ContentDialog's fixed-size default title template. The
compact editor sizes to the field when available. The expanded keyboard sizes
to the presenter with a minimum usable key width and a monitor work-area cap. Live preference changes retain the same controls, edit value and focus;
restoring defaults resets the owned metrics without creating a second edit session.

## Input purposes and offline completion

Protocol 96 extends `TextEntryInputKind` with `Integer`, `Decimal`, `Url`, `Email`
and `Prose`. Authors choose a purpose through `TextEntryElement.InputKind`. An
omitted kind now allows offline completion; explicit `Ordinary` opts out, and
`Sensitive` remains protected. Numeric fields use a
keypad; URL/email fields put their common punctuation on the main layer. Purposes
choose presentation, not validation: widgets still validate committed values.
Browser input type/inputmode selects compatible layouts without changing its DOM.

An omitted kind or explicit `Prose`, `Url` or `Email` permits host-local English word completion
when no widget suggestion source is declared and the UI language is English. It reuses the bounded suggestion
controller/row, resolves only a prefix at the caret and replaces only that word.
Selections, technical identifiers, sensitive fields and live browser editors do
not get this fallback. Widget-supplied suggestions retain whole-entry semantics.
No typed text is stored in the dictionary or sent to a service. No automatic
correction or acceptance occurs. Empty results collapse the local suggestion row.

The first eligible lookup lazily loads an 82,765-word, frequency-ordered vocabulary
from the embedded resource; lookups use two-letter groups and bounded results.
Source and license notices are in `Assets/Words`. No prediction engine process,
model download, package dependency or dictionary request is needed at runtime.
`scripts/Update-EnglishCompletionVocabulary.ps1` regenerates the resource from a
pinned upstream revision. URL/email fragments preserve their surrounding address;
underscores are separators for these purposes while remaining identifier boundaries
for ordinary prose. The browser address/search draft uses the same URL policy.
