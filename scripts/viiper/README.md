# VIIPER validation build

This experimental Windows x64 output is for local testing. The default build,
installer and release files do not include the helper or install controller
drivers. Existing profiles select ViGEmBus with Xbox 360 output.

With Go 1.27.2 or later, PowerShell 7 and a local checkout of
[VIIPER v0.10.0](https://github.com/Alia5/VIIPER/tree/v0.10.0), run

```powershell
./scripts/viiper/Build-Helper.ps1 -Source C:/src/VIIPER
./scripts/Build-OverlayPlatform.ps1 -ViiperValidation -TestPolicy -OutputDirectory artifacts/viiper-check
```

The build also creates a separate driver-free test peer. With both switches,
TestPolicy runs it in an isolated test directory. It shares the production
argument parsing, mapping, queue and feedback code. Its simulated USB reader
checks every report without opening the driver or a listener. Only the live
helper is used by the opt-in platform build.

The helper build extracts the pinned commit into an isolated build directory
and adds a single-connection entry point to the Go server package. It leaves
the original checkout unchanged. The native build pins that helper's SHA-256.
Pass `-p:EnableWidgetValidation=true -p:ViiperValidation=true` and the matching
`-p:OverlayPlatformInteropPath=...` to a local Debug frontend build to copy
the helper beside the matching platform DLL. The helper has publish mode
`Never`. Never use this validation DLL as a release input. Treat this
as a local test artifact pending licensing and distribution review.

Only an explicit activation creates a virtual controller. HidHide, GameInput
and the usbip-win2 0.9.8.1 driver are required for VIIPER. The controller
backend and emulation choices in Settings apply on the next enablement.
Automatic prefers VIIPER in this build when its prerequisite check passes.
DualSense requires VIIPER. A failed activation never silently changes type.

The helper accepts one loopback USBip connection, closes the listener and
verifies the once-only driver registration. The parent checks the matching
hub port before admitting input. A bounded inherited mapping carries reports
and two rumble channels. A kill-on-close job retires the helper with its
owner. No USB audio, motion, adaptive trigger or touchpad support is claimed.

Run hardware tests only with approval and a keyboard or mouse available.
Check the prior HidHide policy, virtual devices and game state first. Inspect
the same inventories after each run. Never detach arbitrary USBip ports or
clear unrelated HidHide rules. The neutral trial in the native tests is a
manual hardware executable and is excluded from TestPolicy.

## Manual Xbox output comparison

Use an idle desktop with authorization to attach a virtual Xbox controller and no other controllers, games or mapper sessions active. Use a fresh build directory. The build switch only compiles the probe. TestPolicy never attaches a device or runs this benchmark.

```powershell
./scripts/Build-OverlayPlatform.ps1 -ViiperValidation -BuildControllerOutputProbe -OutputDirectory artifacts/controller-output
./artifacts/controller-output/ControllerOutputRoundTrip.exe --foreground-xbox-output vigem
```

After confirming the target retired, run the second command with `viiper`. Keep the test window in front. Switching away aborts the input loop. The alternative `--isolated-xbox-output` runs a background observation.

Each invocation refuses an existing Xbox slot or GameInput gamepad and creates one target. It uses the validation build's adapters with HidHide out of the path. The test alternates left stick X by one raw unit on either side of neutral. It never presses buttons. After warm-up it measures 3,500 acknowledged changes, then submits 500 more at 8 ms intervals without waiting between reports for a GameInput callback. The output includes two different timings in microseconds. Submit measures the call to the adapter. GameInput measures from immediately before that call to entry into the callback for the matching state. These overlap. Adding the two numbers would double-count time. CPU and private bytes cover the test app and its own helper, excluding the game and drivers.

A nonzero exit is a failure. Inspect measured, neutral, removal and paced counts separately. A paced miss fails the test even if every sequential report arrived. Do not infer button delivery, physical reconnect reliability or in-game latency from this one observer. Do not run another comparison if retirement is uncertain.

Use `--compare-readers vigem` or `--compare-readers viiper` in a separate invocation to check how different Windows APIs sample the same signal. This foreground mode sends one alternating stick change per 8, 16, 33, 50 and 100 ms, with a pause between groups. XInput and Windows.Gaming.Input are sampled on a nominal 1 ms timer while the GameInput callback counts transitions in parallel. The counters carry over each interval's last value. The final neutral report is separate. Any difference from the number sent fails the test. The readers have different sampling behavior, so this test cannot locate a loss solely from a count mismatch.
