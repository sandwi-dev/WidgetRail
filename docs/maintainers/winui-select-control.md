# WinUI Select

`WidgetViewPresenter.Controls.cs` maps the existing `Select` declaration to a
native button and anchored `MenuFlyout`. Options are commands, rather than an
optimistically mutated selected value: the widget publishes the committed
selection in its next snapshot. Activating the already selected option is valid.
This is why the adapter does not dispatch from `ComboBox.SelectionChanged`.

WinUI owns placement, popup scrolling, pointer/keyboard interaction, theme
resources and automation peers. The adapter owns semantic action authority and
controller routing. It does not add another command queue.

## Host integration

- Route movement through `MoveFocus` and A through `ActivateFocused`; an open
  Select consumes them before parent collection navigation or activation.
- Route B through `DismissTransientControl()` before widget shortcuts or modal
  dismissal. When it returns true, consume B.
- While `HasTransientControl` is true, do not dispatch other parent shortcuts or
  right-stick scrolling. System overlay toggling remains above this policy.
- Call `DismissTransientControl()` when hiding the host. Hiding a window need not
  unload its content.
- Host foreground restoration goes through `Enter(restoreNativeFocus: true)`;
  the current popup option receives focus before parent entry policy.
- Fragment presenters within indexed collections use the same popup precedence
  through the normalized controller entry. Their open popup consumes navigation
  and B before parent shortcuts or collection input.

An unchanged snapshot preserves an open popup. Runtime/instance ownership,
active scope, opener lifetime, enabled state or option declarations changing
revoke it. Retained native popup items cannot dispatch after revocation. Action
admission uses the current presentation authority only after validating the
opening's unchanged semantic option bindings. An exiting popup loses authority
before asynchronous admission starts.

## Validation

`Validation/SelectControlValidationPage.cs` is an autonomous native-XAML probe
(no controller adapter, no synthetic desktop keyboard). A shell route can create
this page and it runs on Loaded. It writes
`%LOCALAPPDATA%/WidgetRail/WinUI/diagnostics/select-controls-result.json`.
It covers selection entry, disabled/busy skipping, boundary containment,
unchanged snapshots, exact action dispatch, selected-option activation,
cancellation, option rebinding, disabled/removal/scope/owner invalidation and
disposal.

`HandleControllerButtonAsync` gives open popups priority over ordinary shortcuts
and indexed row input. B dismisses the popup before a parent or modal action
can run. Check release suppression and the focused row after dismissal.

## Accessible current selection

The native opener button now exposes a read-only Value pattern with the selected
label and an ExpandCollapse pattern tied to the actual popup lifetime. The
button's accessible name remains its field label. Expand follows the same
declaration/input gate as pointer or controller opening; Collapse cannot dismiss
another control's popup. Revocation, native close, failure and selection commit
publish the collapsed state, without a late old-popup callback overwriting a
new popup's state. Value/expanded changes raise standard automation property
events. Selection continues through the existing per-option commands; this does
not introduce local selected-value state or a second action pipeline.
