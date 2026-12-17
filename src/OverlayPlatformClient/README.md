# Managed overlay platform boundary

This assembly binds native OverlayPlatformInterop ABI 6 without a WinUI dependency.
It does not install drivers, automatically opt into controller isolation, create a window,
run polling timers or dispatch widget actions. `OverlayPlatformNative` supports
the existing Windows x64 native build only. Tests use `IOverlayPlatformNative`
fakes and never initialize controller hardware.

Exclusive control is an explicit control-plane operation on the same session:
`ControllerPrerequisites` reads driver/runtime readiness, `ControllerControlState`
reads progress, and `SetExclusiveControl(bool)` applies one user preference.
Readiness probes are not per-frame work. The native owner retains responsibility
for physical/virtual controller routing, neutral transitions, and owned-policy
cleanup. A false apply result means expected setup or recovery failure; report
the current state instead of destroying ordinary input or automatically retrying.
Unexpected ABI failures throw `PlatformException`. All three operations share
the ordinary session lifetime lock and reject calls after disposal.

While waiting for a disconnected controller, a replacement shortcut raises
`ControllerSwitchRequested`. Its value is a short-lived ticket. Only the host
can query its family, open the confirmation, poll for a decision and accept
or cancel that ticket via `ControllerSwitch`. Acceptance queues work.
Use the same ticket with `ControllerSwitchOperation.Progress` until
the selected reader is active, waiting for neutral input or unavailable.
A zero response retires an unconfirmed prompt or fails a pending switch. A replacement is never a source of regular widget input before
activation. The native owner verifies the device again before changing
HidHide policy. No controller identity is persisted by this operation.

Create one `OverlayPlatformSession` owned by the application. Supply a dispatcher
whose `TryEnqueue` queues work and returns immediately; it must never invoke the
delegate inline or wait for it. Event notifications indicate native work is
available, not that a Guide press necessarily occurred. Drain `ReadEvent` in
bounded batches on the frontend owner. Use monotonic millisecond timestamps from
the same domain as GetTickCount64, not wall-clock time or raw Stopwatch ticks.

The session serializes calls, initializes all ABI headers, and holds a SafeHandle
reference across native calls. Native callbacks copy temporary diagnostic text
and schedule frontend delivery. Wakeups coalesce, a rejected queue can be retried
with `RetryPendingNotifications`, and queued work is canceled when closing.
`CallbackFailures` reports exceptions from dispatch scheduling or consumers;
the application should report that counter rather than let callback failures go
unnoticed. Diagnostics are capped at 128 pending strings of 4096 UTF-16 characters;
this limit does not discard native controller events.

Dispose deterministically before shutting down the frontend dispatcher. Native
Destroy includes Shutdown and drains callbacks before their context is freed.
Never invoke lifecycle operations inside a custom dispatcher's synchronous
reverse-callback execution. The callback context deliberately retains consumer
delegates until shutdown; do not rely on garbage collection to close the app's
native owner, particularly when those delegates refer to the application.

`ControllerIsolationRecovery.Recover()` is a separate, explicitly requested
maintenance operation. It validates the native ABI, calls only
`WidgetRailOverlayPlatformRecoverControllerIsolation`, and returns the bounded
native status/diagnostic. It never creates or initializes an input session.
The native local-owner lease and journal conflict checks remain authoritative;
managed code does not bypass a busy owner or alter recovery policy. This operation
can change owned HidHide policy, so automated managed tests use the injected
`IControllerIsolationRecoveryNative` boundary rather than invoking the real export.

The public ABI structs have native layout and integer booleans intentionally.
Create input defaults with `PlacementInput.Create()`. The returned controller
frame's `Connected`, `ForegroundExclusive`, navigation phases and RemainingFrames
have distinct meanings; the frontend must preserve those distinctions. Read one
frame per normal poll, draining bounded queued edges when RemainingFrames is set.
Polling cadence and right-stick scroll behavior remain frontend responsibilities.

`ReadNativeShortcut` exposes ABI v5's supplemental/native-only sample; it is not
the complete multi-controller View+Menu recognizer. See
[controller input](../../docs/reference/controller-input.md) for current shortcut
and polling ownership.

Build and deploy an ABI-matching OverlayPlatformInterop.dll beside the application.
The binding uses restricted application/system DLL search paths. The library
does not copy an arbitrary DLL from another checkout or fall back to stale ABI.

After showing the registered overlay window, call `AcquireForeground()` on its
owning UI thread. It shares the native host's direct activation and single
`AttachThreadInput` fallback. The return value confirms actual foreground process
ownership, not merely a successful activation API call. Hidden windows return
false; missing, foreign-process and wrong-thread windows are rejected. Do not
retry on a polling timer or treat foreground denial as confirmed ownership.
