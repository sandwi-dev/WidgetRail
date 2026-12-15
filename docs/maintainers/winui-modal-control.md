# Widget dialogs and dismissal

`WidgetView.WithModal` creates a `ModalLayer` with separate input scopes for
the page and dialog. The host mounts the active dialog above the parent
through the [presentation layers](presentation-layers.md). Native automation
exposes only the active scope. Closing visuals cannot receive input.

## Dismissal

The author supplies a cancellation action. The SDK binds it to B and carries
the same action in `ModalDismissal`. Escape and an enabled backdrop click
use that declaration. Set `DismissOnBackdrop` to false to require an explicit
dismissal. Older snapshots without this declaration keep a blocking backdrop.
An open Select or text editor handles its own dismissal first. The portal
attaches and removes its root Escape handler with the dialog.

## Input and lifecycle

- Parent controls and ScrollViewer instances retain their identities. Reparenting
  under the layer does not rebuild their content or data sources.
- Inactive indexed collections remain visually enabled unless their declaration
  is actually disabled/busy. Input activity separately gates navigation, entry,
  item click, invocation and native tab stops. There is no disabled-state dimming
  simply because a modal owns focus.
- Native Tab focus cycles in the dialog. Presenter GettingFocus rejects focus
  into an inactive scope, including explicit programmatic attempts; controller
  navigation searches the active dialog scope. The scrim blocks parent pointer
  input. Command admission still validates the active scope.
- Existing remembered-scope focus returns to the parent on close. A new modal
  scope receives its declared initial focus; data updates in the same scope
  preserve the current native control. Removing a dialog retires its authority.
- Hiding the overlay does not itself dismiss an authored dialog. Leaving an
  interactive pin dismisses its host-owned choices and revokes their input.
  A late close callback cannot restore focus to a retired pin.

## Verification

Use `scripts/Test-WinUiModals.ps1` for keyboard, pointer and automation scope.
Exercise both backdrop policies and Escape with a child popup open.

## Indexed-parent real-worker regression

`IndexedModalValidation` extends the native real-worker fixture with a modal
opened by row 75, after logical entry and retained artwork are ready. Invoke
`IndexedWidget.ModalProbe` on the `--indexed-validation-pipe=<pipe>` page. It runs
without desktop key injection or controller ownership, and writes
`%LOCALAPPDATA%/WidgetRail/WinUI/diagnostics/indexed-modal-result.json`.

The probe captures native collection/source/container identity, parent offset,
row coordinates, semantic lease and retained presentation. It exercises row A,
modal A/B, inactive parent navigation and direct lease input rejection, live
content refresh, three additional open/update/close cycles, a smaller viewport
with 1.15 presentation scale, and parent-query replacement while a modal remains
open. Replacement must retire the former row lease/presentation and return to a
valid new-query focus target. The transform case is not monitor-DPI coverage.
