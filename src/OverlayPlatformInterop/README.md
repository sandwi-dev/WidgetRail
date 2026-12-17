# OverlayPlatformInterop

`OverlayPlatformInterop` is the version-6 native presentation-platform boundary.
It owns the single production Microsoft GameInput instance, supported Guide
callback, quarantined legacy Guide adapter, controller device/sample lifecycle,
repeat and neutral priming, Guide debounce, foreground-target memory, and safe
work-area placement entrypoint.

The boundary never creates a window, renderer, focus tree, widget transport, or
managed input reader. Its caller supplies the presentation HWND lifecycle and
marshals event callbacks onto that window's UI thread. ABI structures carry
`structSize` and `abiVersion`; callers require
`WRAIL_OVERLAY_PLATFORM_ABI_VERSION`. Controller frames carry the last active
controller family separately from the input backend so glyphs also identify
DualSense readings delivered through GameInput.

Native View + Menu sampling distinguishes unavailable, shared, and isolated
input. A shared DualSense sample supplements the host's per-controller GameInput
and XInput shortcut samples; it never masks another connected controller.
An isolated native sample remains authoritative and suppresses those public
reads. Version 4 prevents mixing a host that expects this distinction with an
older platform DLL that reports only sample availability.

Shutdown is idempotent. It stops and unregisters GameInput callbacks, closes
callback admission, waits for in-flight callbacks, clears queued events, then
releases native owners. The legacy XInput Guide ordinal remains private to
`GuideInputCompatibility.*` in this directory.

## Opt-in controller isolation

Controller isolation is disabled by default. Enable Exclusive Control in the
WinUI Settings widget. The native platform boundary then owns one dedicated routing thread, the selected physical controller reader,
one ViGEm Xbox 360 target, and the exact HidHide policy delta. Rendering and
window-message work do not schedule gameplay forwarding.

Startup selects one eligible physical controller in stable device order.
Native DualSense discovery checks for a fresh input report before taking
priority over GameInput discovery or writing HidHide policy. Windows can retain
a paired Bluetooth HID interface after its controller powers off; metadata
alone is not proof of a live connection. Each candidate probe waits at most
250 ms, within a 750 ms discovery-pass wait budget. Unresponsive candidates
are skipped so another connected controller can be selected. The temporary
probe stops before the isolation reader opens, which revalidates the identity
after hiding. Unavailable, unknown, or virtual-output identities cannot receive
hiding policy. It journals the exact local policy delta before applying it. A prior
local journal is restored only when the current policy still proves that the
delta is ours. Foreign additions are preserved. Conflicting changes, inverse
policy, corrupt records and the retired Guardian-era journal block recovery.

If startup reports a pending local recovery, run
the registered WinUI application with `--controller-isolation-recover-only`.
Use project-mode `winapp run` during development; do not launch the packaged
executable directly. This keyboard/mouse
recovery command acquires the same session-wide owner, restores only the exact
journaled delta, and exits without selecting a controller, creating a virtual
target, or starting fresh hiding. It retains the record when policy drift or a
record replacement prevents exact recovery.

In Exclusive control, the View + Menu shortcut (Create + Options on DualSense)
uses reports from the selected controller. A complete short chord survives a
UI polling interval. A lone View or Menu button is forwarded immediately. If
the buttons arrive separately the game can see the first one. Once the chord
forms, both buttons are consumed until they are released. Guide/PS delivery
uses one event queue. A supported GameInput system-button callback is bound
to the selected device. Xbox 360-class drivers keep the legacy XInput Guide
fallback, which cannot prove which physical pad owns a slot.

On xusb22, the initial USB parent alone cannot authorize hiding. The native
owner waits for a single associated IG gamepad before publishing policy.
Discovery retries are bounded and do not stop the UI thread.

The routing thread serializes ordinary reports against neutral transitions.
Input reports, rumble feedback, suspend/resume, opening, closing and stop
wake the routing thread directly. A bounded timeout still checks target health
and the physical Guide compatibility deadline. Reader teardown drains callbacks
before the wake event is released. Driver status queries and mutation share a
process-local lock because HidHide opens its control device exclusively. An
observed change to the protected policy pauses the owner.

Opening the overlay drains the pre-transition input boundary and submits neutral
before local overlay input is admitted. Closing retains neutral until the
release barrier completes, then resumes from a current reading. A bounded local
edge queue preserves controller taps and Guide edges for the host; it cannot
backpressure game-facing output. Disconnect and suspend retire the physical reader and its queued events.
The virtual controller stays neutral and the exact hiding rules stay in place.
Rediscovery filters for the same device and validates the journal and visible
gamepad interfaces before forwarding resumes. Changing the USB port or
switching transports can require turning Exclusive control off and on again.
On XUSB devices Windows can change the IG slot on reconnect. The native reader
includes recorded alternate gamepad nodes in the initial transaction only when
their container and recorded USB parent match the selected device. An unseen
interface, changed ownership record or output loss interrupts the session.
After verified cleanup the platform resumes ordinary input and reports the
pause to the host. Unverified cleanup retains the journal for Settings recovery.

### Local VIIPER validation

Normal builds use ViGEmBus. An opt-in x64 build can also use the separate
[VIIPER validation helper](../../scripts/viiper/README.md). Only that build
advertises the alternative backend. The preference is applied at the next
enablement. It never migrates a live controller on preference change or wake.
The host owns input and the one-shot activation and pause notices, including
when the overlay is closed.

Normal WinUI frontend shutdown stops callback admission and the routing thread,
neutralizes and removes only its own virtual target, then restores only the journaled
HidHide delta. A small native process, WidgetRail.ControllerRecovery.exe,
waits on a synchronization-only handle to the actual owner and a cancellation
event. It acknowledges a new journal generation before the owner hides a device.
Failure to arm prevents the hide. If the helper exits early, the owner pauses
Exclusive control and runs normal cleanup.

On an unexpected process exit, the helper takes the same owner lock used by
startup and restores only the matching journal generation. Replacing the
controller retires the old helper after cleanup and arms a fresh helper for
the next journal. No input forwarding or polling occurs in the helper.
If both processes are terminated, the driver is busy, or a policy conflict
prevents recovery, startup and Settings retain the existing recovery path.
Startup can still read journals written before generation IDs were introduced.

HidHide and ViGEmBus must already be installed. This mode never selects another
controller automatically, changes unrelated policy entries, or grants widgets
device, driver, or virtual-controller authority.
