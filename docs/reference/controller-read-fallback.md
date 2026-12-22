# Ordinary controller input selection

While the overlay is visible, ordinary navigation checks GameInput, then each
XInput slot, then the native DualSense reader. A successful idle reading does
not block the next backend: the first reading with button, trigger, or stick
activity supplies input. Stick activity uses separate left and right thresholds
so drift does not claim control. These internal thresholds are configurable;
this change does not add a controller settings UI.

The selected source keeps control while input is held. GameInput reads are bound
to that device, XInput reads to that slot, and DualSense reads to that HID
connection. Release is delivered before another source can act. Disconnects
produce a neutral frame before another controller can take over. Input tracking
is preserved across backend changes so the new controller's first press is not
lost. When controllers act simultaneously, the backend order above wins.

Controller hints follow the family of the last controller that supplied accepted
activity, independently of the backend. DualSense and DualSense Edge hardware
IDs reported by GameInput select PlayStation glyphs, as native HID input does.
Idle readings, drift inside the activity deadzones, and disconnects leave those
hints unchanged. XInput exposes Xbox-style input; a remapper that disguises a
controller as Xbox cannot reliably identify the original hardware through that API.

GameInput may initialize without supplying gamepad readings. Missing readings
allow the remaining backends to be considered; initialization alone does not
claim input. XInput and native HID reads are shared, not foreground-exclusive.
This policy does not change HidHide or virtual-controller configuration.
Exclusive control keeps its separate selected physical controller and routing.

The DualSense HID reader handles USB and Bluetooth reports on a background
thread; the UI consumes a freshness-checked copy. Hidden GameInput/XInput
navigation reads remain dormant. PS and Create + Options retain their existing
opening shortcuts, using the native reader without another HID connection.
View + Menu also retains its independent shortcut reader.

Guide discovery does not depend on GameInput device notifications. In Guide mode,
the host requests an asynchronous XInput scan once per second while no XInput
controller is detected, then polls Guide at 25 ms while a successful scan reports
a connection. This also works when GameInput initializes successfully but its
enumeration is delayed. Connection evidence expires after 1500 ms; ordinary input
and Guide edges still use the stricter 250 ms freshness limit below. Disconnects
return to the discovery cadence. Notification arrival alone never toggles the
overlay. The compatibility reader remains bypassed during exclusive isolation,
and recovery-required state stops the host timer.

Ordinary XInput slot reads and the legacy Guide compatibility scan share one
asynchronous, demand-driven sample. The UI never calls XInput device enumeration
synchronously. Only one scan can be outstanding; shutdown retires its owner without
waiting for a blocked driver. The callback retains its native library and data until
it exits. Samples older than 250 ms are treated as disconnected, and a Guide edge
from a scan taking more than 250 ms is discarded. Backend priority and deadzones
are unchanged; polling may use the preceding completed sample.

After an owner releases or disconnects, a cached backend can take over only with a
sample whose acquisition began after that release was observed. This prevents an
older XInput copy of the same held button from becoming a second press after a
GameInput release. Live readers remain eligible immediately; there is no added
button debounce delay, and fresh input from another controller still follows the
normal backend priority.

Rejecting a cached gesture does not discard the reader's connection evidence.
While that sample is still within the reader's freshness limit, selection returns
connected, neutral input until fresh activity is eligible. This keeps controller
modes active between asynchronous samples without replaying buttons, triggers,
or stick movement. Actual reader disconnects and expired samples still report
disconnected input.

## Exclusive control after a delay

Preview.51 checks input age separately from connection status. The
[exclusive routing session](../../src/OverlayPlatformInterop/ControllerIsolationRoutingSession.cpp)
checks the completed batch before publishing it. The default maximum age is
100 ms. If the batch expired, the session samples the selected controller and
checks the device, clock and output. A valid sample can replace the expired
history without disconnecting the virtual controller. A late Guide callback
from that history cannot trigger another overlay toggle.

During gameplay, an unchanged hold stays held. If the sampled state changed,
WidgetRail clears the virtual and mapped outputs. The
[routing core](../../src/OverlayPlatformInterop/ControllerIsolationCore.cpp)
requires fresh neutral evidence at the start and end of the release interval.
A cached report can still establish a connection while being too old to confirm
a release. In that case the interval starts over. Recovery works with the
overlay closed. An unverifiable controller, a clock fault or an output failure
can still interrupt Exclusive control.

### Reading a delay report

The [controller owner](../../src/OverlayPlatformInterop/ControllerIsolationHostSession.cpp)
reports the first eight recoveries for a selected controller. Each report
describes the expired batch even if a fresh press arrived in the meantime.
`depth` counts queued readings and `ageMs` measures the oldest one.
On a clock fault, `futureMs` gives the clock lead instead.

Compare `tickMs` with the session peak `longestTickMs`. A long interval
can include the **previous** input pump and Guide check (`prevPumpMs`,
`guidePollMs`), the desktop check and any overlay transition
(`desktopProbeMs`, `transitionMs`). `pumpMs` measures the current pump
separately. A recovery also reports the time spent checking the controller
in `sampleMs`. The durations can overlap. A high session peak alone cannot
identify which call delayed a particular report.

`tickAtMs` and the recovery start `atMs` are Windows uptime in milliseconds.
Use them to order events on the same boot. To compare with Display Profiles,
convert `tickUtcMs` from Unix milliseconds to UTC. This estimates when the
pump started, before any delay in checking the controller or delivering the
log. Compare it with `Utc` for `preview-apply-begin`, `decision-keep` and
`completed-kept` in the [display restore log](../../src/WindowsDisplayProvider/DisplayRestoreGuard.cs).
A system clock adjustment can skew that comparison. Routing uses only the
monotonic clock. The report omits button values and device identifiers.
