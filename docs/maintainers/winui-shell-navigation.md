# WinUI shell navigation and preferences

## Controller delivery ownership

The platform adapter may sample a visible overlay's controller while another
application is foreground. Sampling does not authorize navigation or actions.
`PlatformInputPump` delivers ordinary controller frames only while visible and
foreground, and stops an in-progress drain when ownership is lost. Guide keeps
its independent platform event path. Reacquiring foreground primes the existing
native tracker before delivery, so a held control from another application is
not replayed as a new overlay press. Foreground is process-wide to include native
popups and the existing owned peer window; the shell still selects the input scope.

`--trace-controller-input` enables bounded adapter navigation and XAML key/focus
observations in the existing asynchronous controller diagnostic stream. It records
key kinds and automation identities, not entered text or widget labels. This is a
diagnostic option, not an additional input reader or action queue.

## Tray and widget interaction

The shell distinguishes browsing a widget in the tray from entering its controls.
Native tray focus selects a visible widget preview. It retains tray focus through
worker publications; pointer, accessibility or controller activation explicitly
enters the selected widget. Requests carry a selection revision, so a superseded
asynchronous selection cannot reclaim focus or publish its view after a newer one.
Tray navigation remains available while a preview is being established.

`WidgetViewPresenter.SetAutomaticFocusEnabled` gates only host-driven entry. It
does not change author input scopes, fabricate focus, or grant action authority.
Passive previews still receive publications. Pending native collection navigation
is canceled when the host withdraws entry ownership. A genuine pointer/UIA action
still passes the existing lifecycle and displayed-binding admission before
dispatch; enabling subsequent automatic focus does not itself move parent focus.
The host explicitly calls `Enter` when entering/restoring the widget. Native tray
entry waits on layout readiness for the exact current item, without polling or
forcing layout.

`ShellPreferencesStore` stores bounded widget order, last widget and reopen intent
under the explicit shell profile in `winui-shell-state.json`. It reads the existing
v2 `overlay-state.ini` only when the new file does not exist, and never rewrites that
native-host file. Reads and writes are bounded, IDs are validated, and writes use
unique temporary files and atomic replacement. A canceled startup does not save
unloaded defaults over prior preferences. Incomplete catalog discovery preserves
undiscovered saved positions; newly admitted widgets remain available even at the
saved-order bound. Complete discovery removes genuinely absent entries.

An explicit `InitialWidgetId` in a test configuration overrides saved startup
selection. Without it, a saved reopen enters the last widget; a fresh profile
starts with its tray owning input. In-memory hide/reopen retains the current
interaction domain. See [tray commands](winui-tray-commands.md) and
[the radial chooser](winui-radial-chooser.md).

## Inactive widget retention

The shell retains up to three native widget presenters, including the current
widget, in a stable Grid. Leaving a widget suspends its presentation demand before
sending Background, then collapses its presenter. Return establishes the current
worker frame, applies it while suspended, shows the existing native controls and
reacquires demanded leases. Tray preview still cannot claim widget focus. Explicit
entry restores the remembered item using its current lease.

The least recently selected presenter is disposed before creating a fourth one.
Runtime, instance, presentation or package replacement invalidates a cached
presenter. A complete catalog removes absent widgets; incomplete discovery does
not evict unseen identities. Closing the shell drains every retained presenter.
After eviction, the shell re-creates the native view and uses
[presentation memory](winui-presentation-memory.md) to restore valid
focus and viewport targets.

Media unbinding releases placement. The presenter owns final retirement.
A compatible durable browser can reattach without admitting a new resource.
