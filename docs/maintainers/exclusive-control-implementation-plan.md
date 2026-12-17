# Exclusive control implementation and verification plan

16 December 2026 · In progress after Windows restart · Baseline WidgetRail preview.48, 0f964ec3

**Goal** — A player enables Exclusive control once. A known controller can sleep, disconnect and reconnect during a game. The game keeps one usable controller, receives one action per press, and receives no navigation input while the overlay owns the controller. Routine operation requires no elevation or manual repair.

## 16 December decisions and restart point

- [x] Retain hiding for the selected controller across ordinary reconnects. Local changes passed an XInput trial and simulated XInput and DualSense cycles. Physical DualSense and real games remain unverified.
- [x] Keep ViGEmBus supported alongside VIIPER. The player approved a configurable backend in Settings. The existing host still uses ViGEmBus. Direct HIDMaestro 2.4.2 integration was ruled out because it needs elevation for routine controller creation.
- [x] Installed [usbip-win2 0.9.8.1 x64](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1), the Windows prerequisite for VIIPER. Setup succeeded and requested a restart.
- [x] Windows restarted at 00:22:40 on 16 December after installation at 00:19. Verified usbip2_ude, usbip2_filter, HidHide and ViGEmBus running and the USBip 3.X host controller healthy. No physical gamepad was active at the first post-boot check. Recheck before physical testing. The pre-existing Xbox Synthetic Gamepad Bus Code 10 remains separate.
- [x] Approved neutral Windows enumeration and removal trials completed for Xbox 360 and DualSense separately.
- [ ] **Next tests** — verify integrated target identity, missed short presses, feedback, startup, restart and crash recovery. A driver installation alone does not migrate WidgetRail.
- [ ] Keep existing drivers and the original profile available for rollback. Do not release or switch the default-profile host without separate approval.

## When the player is needed

| Stage | What the implementer can do independently | What the player needs to do |
|---|---|---|
| 0–1. Baseline and prototypes | Read source and existing logs, build isolated adapters, replay input traces, simulate failures, review dependencies, prepare rollback | Nothing beyond starting the work. Controller model, connection types, a game that duplicated input and whether Steam Input was on would improve the test cases. |
| 2. First real driver trial | Verify prerequisites after restart, then test synthetic output in isolation. | Restart Windows when convenient and resume the goal. Keep a keyboard or mouse available during physical tests. |
| 3–4. Integration | Implement session ownership, recovery, Settings, diagnostics and automated checks using isolated profiles and simulated devices | No interaction needed for simulated tests. Agree on a window before interrupting the running host or changing real device visibility. |
| 5. Hardware validation | Stage a local candidate, collect timings, watch device visibility, count actions, test rollback and report evidence | Connect, power-cycle and reconnect a controller on cue. Try both shortcuts and confirm game response and rumble. Approve a sleep/wake test when safe. A second pad or second connection type helps if available. |
| 6. Acceptance | Supply results, limitations, migration and rollback instructions | Try a normal play session. Decide on default-profile rollout, merge and release separately. |

Aim to combine hands-on steps into one driver setup window and one 20–30 minute playtest. Schedule a separate setup window only if the alternative needs different drivers. Never assume permission to install certificates, change drivers, reboot, terminate games or alter a live profile. A test profile alone does not isolate machine-wide driver settings. Record unavailable hardware as unverified.

## 0. Establish the baseline and failure conditions

- [ ] Trace the production frontend, native DLL, Settings, bridge and release packaging. Record builds, controller transport, Steam Input, foreground owner and driver versions. Preserve the user's settings, unrelated HidHide entries and current recovery record. Ensure recovery via keyboard or mouse works before any hiding test.
- [ ] Reproduce the suspected race in a fixture with a game-like reader that keeps an open handle and a second observer outside WidgetRail's allowed applications. Exercise the original version first. Record enumeration, actual readable input and virtual device continuity separately. A device listing alone cannot establish double input.
- [ ] Measure ordinary input with Exclusive control off and the existing ViGEm path with it on. Use the same PC, sampling method, controller, transport and load for each candidate. Retain the old binary and test evidence for rollback.

**Source evidence at the preview.48 baseline.** [ControllerIsolationHostSession.cpp](../../src/OverlayPlatformInterop/ControllerIsolationHostSession.cpp) retains virtual output across reader replacement but restores hiding on disconnect. [LocalControllerOwnerTests.cpp](../../tests/OverlayPlatformInterop.Tests/LocalControllerOwnerTests.cpp) expects this cleanup. The reported duplication is consistent with a physical device reopening in that interval. A live game reproduction is pending. Existing Windows Settings duplication may have a different cause.

## 1. Evaluate VIIPER alongside ViGEmBus

- [x] Reuse [ControllerIsolationOutput](../../src/OverlayPlatformInterop/ControllerIsolationRoutingSession.h) for matched Xbox 360 prototypes. Keep current physical readers, neutral transitions, queue bounds and feedback handling. Start with replayed traces and fake output. Require real identity for the virtual device and verify it can never be selected as physical input. Audit ViGEm-specific ancestry checks in [ControllerIsolationReader.cpp](../../src/OverlayPlatformInterop/ControllerIsolationReader.cpp).
- [x] Screen [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro) first. Pin a revision. Investigate native-to-managed calls, .NET 10 deployment, callback lifetime, pause sensitivity, local certificate trust, signing-key handling, update and removal. Determine exactly which operations require elevation. Prevent silent switching of driver transports.
- [ ] Evaluate [VIIPER](https://github.com/Alia5/VIIPER) against the same contract. Check upstream versus fork features, signed USB/IP prerequisites, helper startup, process ownership, authentication, local-only access, disconnect handling and stale endpoints. Check component licenses and distribution obligations for each deployment model before bundling anything with the MIT host.
- [ ] Benchmark both outputs separately using the same input traces. Do not feed the same physical controller into two virtual devices. Ship VIIPER as a selectable option only after the acceptance checks pass.

## 2. Backend selection and compatibility

Add **Settings → Controllers → Exclusive control → Controller backend**. Persist the backend separately from **Emulated controller** and the preferred physical controller. Keep the existing Exclusive control toggle. Display both the saved preference and the active backend when they differ.

| Controller backend | Selection at session start | Emulated controller |
|---|---|---|
| Automatic | Prefer a validated, ready VIIPER. Use ViGEmBus if VIIPER is unavailable and the requested output is compatible. | Automatic or a validated explicit type. Show which backend and output will be used. |
| ViGEmBus | Use only ViGEmBus. No USB/IP requirement. | Xbox 360 initially. |
| VIIPER | Use only VIIPER. No ViGEmBus requirement. | Xbox 360, DualShock 4, DualSense and DualSense Edge as individually validated. |

- [x] Preserve existing profiles without a backend setting on ViGEmBus and Xbox 360.
- [ ] Default new profiles to Automatic once VIIPER qualifies. A driver installation or update alone must never change an existing profile's behavior.
- [ ] Check common requirements such as HidHide separately from backend readiness. Display missing prerequisites and explain incompatible output choices. Never silently override an explicit backend or emulated device. Offer a deliberate change or keep ordinary input available.
- [x] Use one output factory behind `ControllerIsolationOutput`. Share physical discovery, hiding, neutral transitions, routing, recovery and feedback. Initialize only the chosen output. A preference change, disconnect or wake must never create simultaneous virtual pads.
- [ ] Resolve Automatic once per isolation session. Keep the same output through physical handoff and reconnect. If changing the backend or emulated type requires a restart, warn that games may lose the controller. Let the player defer until next enablement or confirm a controlled restart. Neutralize and verify retirement of the old output before creating the new one. Preserve the last working preference if restart fails and return to normal input if safe. Never silently swap mid-game.
- [x] Keep the controller driver installation optional and independent of WidgetRail setup. Retain ViGEm integration, tests, third-party notices and support for existing users. No automatic driver installation or removal.

### Eligibility and performance checks

- [ ] Test setup on clean Windows and an existing install, cancellation, standard-user operation, upgrade, removal, driver already in use by another mapper, reboot and rollback. Confirm normal WidgetRail startup never installs a driver or requests elevation.
- [ ] Reject any option that needs routine admin access, weakens Windows protection, cannot uniquely identify its own target, exposes an uncontrolled input endpoint, duplicates input on verified reconnects, or cannot clean up safely. Record any additional machine trust required.
- [ ] Compare input-to-submission and submission-to-game-reader latency separately, p50/p95/p99 and worst observed. Compare idle and active CPU, wakeups, memory, handle count, missed edges, feedback and device stability over at least three matched runs. Use common monotonic timestamps and at least 10,000 synthetic transitions per candidate. Report measurement resolution and variation. Reject repeatable material regressions. Prefer reliability and predictable setup over profile count.
- [ ] Document which backend and output combinations qualify. Retain ViGEmBus for compatibility and rollback even if VIIPER passes. If VIIPER fails, keep it experimental and record the blocker.

## 3. Implement persistent isolation and recovery

- [ ] Give the enabled host session ownership of the hiding policy, independently of reader and virtual target lifetimes. Reuse [LocalControllerPolicy.cpp](../../src/OverlayPlatformInterop/LocalControllerPolicy.cpp). Journal exact changes before writing, verify readback, serialize transitions, reject late callbacks and retain evidence if cleanup cannot be proven. Preserve other applications' rules. Check for external configuration drift.
- [ ] **One physical controller at a time.** Never pre-hide a second pad. Keep the current controller while it is connected. On loss, neutralize the retained output, clear stale input and feedback, and keep the original device protected for same-device reconnect. In Automatic mode allow handoff after a deliberate action on a replacement while the original is disconnected. Ignore drift, held buttons, device arrival and routine co-op gameplay as switch requests. Provide explicit selection in Settings, including a preferred-controller mode that waits for that controller.
- [ ] For an intentional switch, verify and release the previous owned hiding rule before applying the next. Never change another owner's rules. Keep the virtual target neutral and stable when possible. Validate exact device identity and a fresh neutral report before forwarding. Test two identical pads, both orders of XInput/DualSense handoff and simultaneous reconnect. Never identify a device from its model alone.
- [ ] **Graceful fallback.** On demonstrable isolation failure, neutralize and retire owned output, restore and verify owned hiding changes, and resume ordinary input when safe. If cleanup cannot be verified, retain the recovery record and surface Restore controller access. Preserve the enabled preference when automatically paused and suppress repeated attempts until an explicit retry or safe new session. Send one actionable notification. Add a dashboard action to turn Exclusive control off explicitly. Distinguish this user choice from automatic pause.
- [ ] A fresh observer cannot disprove a pre-existing game handle. Compare both old and new observers and the game's visible response. Offer a manual reconnect or app restart where necessary. Never programmatically restart a controller, USB port, receiver or Bluetooth adapter. No privileged resident service, elevated overlay or permanent hiding after exit.
- [ ] On reconnect or wake, revalidate physical identity, required HID/XUSB interfaces, hiding state and virtual target before forwarding. Require fresh neutral input. If isolation is uncertain, keep virtual output neutral and recover safely. A newly encountered ID or a handle already held by a game can require a physical reconnect or application restart. Never promise retroactive revocation.
- [ ] Implement bounded retries for transient reader failures. Avoid overlapping owners or accumulating blocked workers. Distinguish virtual device loss from physical disconnect. Recreate output only after proving the previous target retired. Report any game-visible slot change. Validate startup after crashes, normal exit, disable, updates and removal. Retain a manual recovery path when ownership is ambiguous.
- [ ] Verify Guide/PS and View + Menu/Create + Options. Investigate [NativeShortcutButtons](../../src/OverlayPlatformInterop/ControllerIsolationHostSession.cpp) filtering non-DualSense devices while [shortcut polling](../../src/OverlayPlatformInterop/OverlayPlatformInterop.cpp) uses native-only samples. Test held controls, fast reopen, release, Guide duplication and launch-chord leakage separately. Avoid adding delay to ordinary gameplay buttons.
- [x] Benchmark event-driven waiting against the current 1 ms routing loop. Adopt it only if it improves idle cost without losing brief inputs, rumble, timely neutralization or responsiveness.

## 4. Integrate the host and Settings

| Consumer | Applicability and planned work |
|---|---|
| Native platform, WinUI pump and platform client | Affected. Own routing, device selection, recovery and backend readiness. Preserve ordinary input, tray and pin navigation. |
| PlatformSettings, PlatformDiagnostics, WidgetBridge and WidgetPresentationSession | Persist and exchange the backend and emulation preference. Report per-backend readiness, resolved output and failures. Preserve revision ordering, status expiry and safe defaults for older profiles and hosts. |
| First-party Settings | Add backend and output selectors, filter incompatible choices, show required drivers for the selected mode, and offer deferred switching and recovery. Keep the page accessible by controller, mouse and keyboard. |
| Other first-party widgets, samples, templates and SDK examples | No direct backend integration found. Recheck during implementation. Exercise Playnite, Capture Library, a media widget and pin controls through existing semantic input. No widget-level driver API. |
| Build, installer and notices | Affected. Check [native build](../../scripts/Build-OverlayPlatform.ps1), [packaging](../../scripts/ReleasePackaging.psm1) and [installation policy](../../eng/installer/README.md). Keep optional controller setup separate from basic installation. |

- [ ] **DualSense output is a migration requirement.** Keep Xbox 360 compatibility mode. Test [VIIPER DualSense and Edge gamepad output](https://github.com/Alia5/VIIPER/blob/v0.10.0/docs/devices/dualsense.md) in a game with native PlayStation support. Check correct device identity, PlayStation prompts, buttons, stick and trigger ranges, no duplicate game actions, neutral overlay control, reconnect and physical USB and Bluetooth input. Prove the virtual Sony device is excluded from both the native HID reader and GameInput discovery. Keep the chosen output type stable mid-game. Do not silently switch to Xbox emulation when an explicit DualSense request fails.
- [ ] Treat feedback as a separate end-to-end path. WidgetRail's physical DualSense reader is currently input-only. Validate rumble, adaptive triggers, gyro and touchpad separately. Evaluate [full audio and haptics](https://github.com/Alia5/VIIPER/blob/v0.10.0/docs/devices/dualsense_full.md) separately, including unwanted Windows audio endpoint changes. Never promise these from a successful device enumeration. Expose Automatic and other output types only after validation.
- [ ] Record bounded, sanitized lifecycle diagnostics with timestamps, failure categories and recovery outcomes. Avoid raw gameplay traces or persistent hardware identifiers in support exports. Use the following activation banner for successful connections.
- [x] **Host notification on activation and reconnect.** Use the existing banner system. Title **Exclusive control active**. Body **Double input in a running game? Reconnect the controller or restart the game.** Show one short-lived banner when the selected physical reader first becomes active, including when it becomes active again after a reconnect. Support both backends, both controller families and an open or closed overlay. Do not require the Settings page or steal focus. Detect a new reader generation even when a quick reconnect falls between status polls. Suppress repeats from normal overlay open/close, release waits, duplicate reports and unsuccessful starts. Native event counts covered.
- [ ] Verify visible and hidden banners and notification preferences with a real controller.

## 5. Verification and release criteria

- [ ] Test Automatic and both explicit backends with both stacks installed, either stack alone, neither available and a pending reboot. Include missing HidHide, failed initialization, incompatible explicit DualSense output, old profile upgrade, saved preferences after restart, cancel/defer/apply, rollback, and driver loss mid-game. Assert only one live target, no unauthorized driver changes and no stale feedback. Run the shared reconnect, sleep, local co-op and cleanup checks against each eligible backend.

- [ ] Extend native isolation, reader, shortcut, routing, HidHide and owner tests. Run at least 100 simulated reconnects per viable adapter, including rapid disconnect during setup, overlapping callbacks, held controls, delayed output, duplicate arrivals, ambiguous devices, queue pressure, driver loss and shutdown during retries. Require zero duplicate targets, stale commands, stuck buttons or leaked owned rules.
- [ ] Run platform client, settings, diagnostics, bridge, presentation and Settings widget tests. Use [WinUI validation](../../src/OverlayFrontend.WinUI/Validation/OverlayShellPage.ExclusiveControlValidation.cs) for the real Settings flow with simulated input. Verify native mouse, keyboard and controller focus, recovery and transitions separately.
- [ ] With a real game already running, test repeated Bluetooth power cycles, wired replug, another port, receiver sleep, transport changes and two similar pads where available. Test Steam before and after WidgetRail, Steam Input on and off, and a non-Steam game. Include overlay open and closed, waking with held buttons, and a slow UI. Verify one game action per press, neutral gameplay during navigation and no swallowed first press after release. Record Windows Settings and Alt-Tab separately.
- [ ] Run sleep/wake, crash and restart, disabled-mode regression, optional driver missing, foreign HidHide changes and upgrade rollback. Use a controlled fixture for injected failures before real hardware. Soak for at least one hour. Verify stable resources, correct feedback, no unexpected elevation and no residual driver changes beyond explicitly installed components.
- [ ] Produce a pass/fail/unverified matrix with logs, timing summaries, visual evidence and recovery results. Block promotion on reproducible double input in supported reconnect paths, lost access, virtual feedback loops, leftover hiding rules or unsafe cleanup. Keep a working fallback build. Defer unsupported hardware claims.

## 6. Acceptance and continued support

- [ ] Verify upgrades and rollback for both backends, preserve existing profiles, retain the ViGEm adapter and document backend-specific setup and limitations. Leave independently installed drivers intact. Default-profile switching, merging and release require separate approval.

**Progress record** — For each stage append date, build, backend and version, tests run, observed result, remaining risks and next step. Historical entries below describe the state on the dates shown. The decisions above govern further work.

## Implementation log · 15 December 2026

**Initial scope.** Primary devices are XInput and DualSense. The player reports duplicate input after reconnects in games and consistently in Windows utilities. Treat first attachment, an existing game's open controller handle, reconnect during play and system UI navigation as separate cases.

### Baseline and first decisions

- The preview.48 native policy suite passed before edits (94 owner checks). Its previous reconnect tests required releasing the hide rule and handing off to another live controller. That behavior could expose the real pad and take control from a second player. Keep the initial device choice stable for an enabled session. An explicit disable/enable still allows re-selection. Persistent preferred-device UI, multi-transport binding and restart identity are pending.
- The owner now retains the exact HidHide journal through reader retirement, waits for matching PnP identity, filters during discovery, verifies the saved record and policy, and requires neutral input. Only final teardown restores owned rules. Prevent queued Guide events from the previous reader. Feed the selected GameInput controller into View + Menu as well as DualSense. Existing standby notifications invalidate reader generations. The test matrix includes fast wake, held inputs, duplicate notifications and stopping during standby.
- Synthetic tests using the production routing owner with injected effects passed 100 disconnects per input family, including neutral output continuity and one final restore. This was a ViGEm-compatible fake, not a physical adapter. The power build passed 127 owner and 165 DLL checks and 81 managed platform tests. Production Release and Debug validation host builds succeeded. Earlier Release validation used incompatible trim/self-contained settings. Native build and test logs are in `artifacts/exclusive-qa` in this worktree.
- [HIDMaestro v2.4.2](https://github.com/hifihedgehog/HIDMaestro/blob/v2.4.2/README.md) at 17f87c8 requires administrator identity on the first controller creation. Traced HMContext.CreateAtSlot through ControllerLease.Acquire and MachineClaims.EnsureOwner. Reject direct daily use in an unelevated host at the source eligibility check. Do not elevate WidgetRail, create a privileged service or install its certificate as a workaround.
- [VIIPER v0.10.0](https://github.com/Alia5/VIIPER/tree/v0.10.0) at 84adecba. The isolated C++ output prototype used a hash-checked release library on 127.0.0.1 with automatic USB attachment disabled. A synthetic reader verified initial neutral, rumble and 10,000 distinct reports with one read per report. One run measured 46.8 / 74.4 / 106.2 microseconds p50/p95/p99 to the local observer, excluding driver and game. A burst of press and release before the read returned only release. Upstream device/xbox360/device.go uses latest-state replacement. Investigate realistic polling rates, exact target identity and a reliable feedback path before promotion. No production dependency was added.
- The PC already reports Code 10 for XBOX Synthetic Gamepad Bus while HidHide is disabled. [Upstream report](https://github.com/nefarius/HidHide/issues/223). No causal link to duplicate input has been established.

### Temporary live trial with permission

The test used only the installed HidHide and ViGEm drivers. A separate observer started before enablement reported one gamepad, then two when hiding started, then one after reconnect. The observer started during isolation reported one throughout. The same virtual slot survived. Only one HID gamepad was readable after isolation. The XInput edge counter saw zero presses despite the player's D-pad test, so actual input delivery remains unverified. The native owner returned from Waiting to Active. The original HidHide snapshot matched after cleanup and the journal was absent. The overlay and replay worker remained running.

The isolated helper exited with 0xc0000409 after cleanup. A read-only prerequisite query reproduced it without any isolation. Debugger evidence points to GameInputRedist during loader shutdown. Verify session-scoped query retention and clean process exit before repeating live isolation.


### GameInput lifecycle and second device trial

- Reproduced the original native helper exit failure with an isolated prerequisite query. Replaced process-static COM ownership with a query cache shared by live platform sessions, dropped before loader teardown. The original function still supports standalone queries. Both preflight and repeated-query helper sessions exited cleanly. GameInput callback retirement failed intermittently when stopping then unregistering a blocking enumeration. Serialize only the shared enumeration and unregister directly on the routing thread. Gameplay callbacks use their own reader. Four rounds of 20,000 acquisitions and 16 device enumerations passed. The attempted 200-enumeration benchmark exceeded the fixture limit. Timing showed nearly one second per enumeration on this PC. Do not infer deadlock from that timeout.
- The final native owner stress pass completed 1,315 checks including 100 simulated disconnects per controller family. Managed Settings tests passed 97/97. Production Release builds with the refreshed native boundary succeeded. Three separate VIIPER loopback runs with 100 simulated handoffs and 10,000 sequential samples each passed. All three also reproduced press loss when both edges arrived before a read. These timings include a concurrent host build and are unsuitable for a latency comparison.
- Temporary XInput session with the revised owner and two separate observer processes. Before unplug, three slow D-pad taps appeared as three GameInput edges per device for an already-open observer and three total for the fresh observer. On reconnect, the virtual XInput slot stayed constant and the prior physical slot disappeared. Three subsequent physical presses produced counts of 0 and 3 in the original observer, 3 in the fresh observer. Thus existing handles can receive duplicate input during initial enablement. The XInput background polling counter itself remained zero, so use GameInput callbacks for this evidence. Both observers saw one gamepad after reconnect via Windows.Gaming.Input. Owner exit 0. Original settings restored exactly and no remaining journal. This test used the existing ViGEm driver, not VIIPER.


### Windows utilities and backend gate

- The player opened the Windows task switcher after the temporary virtual controller started and reported single navigation. This run had no disconnect. The process opened before isolation recorded 8 GameInput button edges on each of two devices. The fresh process saw only one device and 8 edges. This distinguishes existing handles from visible duplicate navigation. No conclusion yet about Windows Settings across reconnect or about a running game. The owner stopped normally, restored the exact starting policy and removed its journal. The installed frontend and replay were left running.
- The current test helper and loops live in the ignored `artifacts/exclusive-qa` directory. Keep them out of distribution. The native owner test supports `--stress` after a policy build and uses fake hardware. Separate read-only query tests run against the installed GameInput runtime. The shipping Settings widget now explains how to reconnect or choose a different pad. Its 97 tests passed.
- VIIPER requires [usbip-win2 v0.9.8.1](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1) on Windows. Its [installation guidance](https://github.com/vadimgrn/usbip-win2/blob/v.0.9.8.1/README.md#install-usbip) recommends a restore point and warns all USB 3 hubs restart. Verified the staged x64 installer's Authenticode status and release digest (38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a). No installation, elevation or certificate changes. No standalone disposable Windows test environment identified. Hold until explicit approval and a quiet window. Test new output alone with synthetic input first, with real hardware only after target identity and safe cleanup are proven. Do not identify ownership by a common VID/PID or VIIPER's stock serial, which is identical across virtual Xbox 360 devices.
- No change to the production emulation backend. Keep ViGEm rollback, settings readiness and notices intact until the evidence supports switching. No hot switching, no new service. Unexpected driver loss, manual target preference, performance comparisons, actual dual controller coexistence, physical sleep/wake, a sustained game session and migration are still pending.


### Driver trial boundary

Two separate paths were tested. The physical XInput tests used the newly compiled native routing owner in a temporary process on the existing ViGEmBus driver. They did not update the default profile or test VIIPER on hardware. VIIPER's local synthetic test exercised the C++ output boundary and USB/IP reports without Windows attachment. The experimental adapter lives outside the application build. Ordinary input, the installed overlay and replay settings were left untouched. Added exclusion of the exact usbip-win2 virtual host controller service from local device discovery to avoid admitting its outputs as physical controllers. This is exclusion evidence only and does not authorize removing any virtual device.

## 16 December setup handoff

The USBip 0.9.8.1 x64 installer completed at 00:19 local time. The installer signature and release SHA-256 matched before launch. The setup log recorded success and explicitly requested a Windows restart. Windows listed both `usbip2_ude` and `usbip2_filter` as running. The USBip 3.X Emulated Host Controller, HidHide and ViGEmBus reported device problem code 0. The last boot preceded installation. No reboot or live VIIPER attachment was performed during this check. The backend picker remains planned work.

## 16 December post-restart results

- With approval, a standard-user helper served one neutral VIIPER target at a time on loopback. Xbox 360 appeared as 045E:028E with one XInput slot, one Windows.Gaming.Input gamepad and one HID gamepad. DualSense appeared as 054C:0CE6 with a readable HID interface and no XInput slot. No button edges were injected. Each helper removed its own target. USBip and PnP inventories were clear after each run. No physical hiding or changes to the installed overlay. This only establishes enumeration and retirement.
- The USBip registration had the requested serial but the Windows instance path did not. Require the registration and matching hub port, never VID/PID alone, for ownership. Exclusion from physical discovery is separate from removal authority.
- Added host activation events from the reader generation to the existing notification center. Native tests passed (142 owner checks, 165 interop checks), including successful reconnect, failed start and no duplicate banner on ordinary overlay transitions. Platform client 81 and WinUI shell 421 tests passed. Release frontend built without warnings. Native banner appearance and timing still need live validation.

## 16 December integrated validation

| Consumer | Disposition |
|---|---|
| Native controller owner, interop DLL, client, WinUI pump | Same retained owner and neutral barriers for both transports. Existing boolean ABI selects ViGEmBus. New explicit output entry rejects unsupported routes. |
| Settings store, diagnostic status, bridge, presentation session | Default-valued output preferences omitted for old profiles. Fixed FillMissing inserting null for omitted value types. Explicit requests checked against the current stored preference. Only enable/disable changes ownership revision. |
| Settings widget | Validation build exposes Automatic, ViGEmBus, VIIPER and Xbox 360 or DualSense. Active and deferred preferences shown separately. Ordinary builds retain ViGEmBus and can revert a saved experimental choice. |
| Other first-party widgets, samples, SDK docs, templates | No controller backend consumers found. They continue through semantic input. Physical navigation and banner appearance remain to verify. |
| Packaging | No driver, Go runtime or helper in normal builds. Validation builds opt in with Build-OverlayPlatform -ViiperValidation and a separately built, hash-pinned helper. Distribution and licensing review deferred. |

The v0.10.0 library mailbox could lose button edges and the listener remained open during gameplay. Narrowed the experiment to an isolated helper built from the pinned revision in scripts/viiper. It accepts one USBip connection on an ephemeral loopback port and closes the listener. The parent owns its job and a bounded inherited mapping, with neutral barriers and feedback. The transport checks an exact temporary registration and correlates it with the host hub address. No persistent import or port-wide detach. Go tests read 5,000 press/release pairs per device. This is synthetic evidence only.

With permission, Windows confirmed one additional XInput controller for Xbox 360 and one additional HID gamepad for DualSense, with one established local connection and no listening socket in each helper. Both retired. Forced helper exit retired the Xbox import and a new process attached and retired cleanly. A second validation verified a submitted neutral report on each. Baseline physical XInput remained present. Settings 98/98, bridge 264/264, diagnostics 29/29, settings store 36/36, presentation session 390/390. Release native policy and Debug validation frontend built. UI scenario pending.

**Failure reproduced at 00:57.** For the VIIPER XInput test, a pre-opened GameInput observer received three presses from each of two devices before unplug. A fresh observer received only three from the virtual output. After unplug, the selected USB interface returned with a different HID child (IG_00 to IG_04). Revalidation refused the changed set and retired the virtual target. No second set of presses was forwarded. HidHide matched its original snapshot and no import, journal or helper remained. Do not count this as a successful reconnect. Independent XInput background counters stayed zero, so use GameInput for the press counts.

A read-only probe identified four known Xbox slot aliases belonging to exactly one controller by matching recorded parent chain, container ID and HID gamepad usage under the selected USB interface. Other instances of the same model were excluded. No wildcard or guessed paths. A brand-new alias that has never been registered cannot be protected ahead of arrival. Refuse uncertain routing, and require a retry if this happens. Repeat the physical test on the revised build before accepting.

The native worker now reports terminal failure once after its output and hiding scopes retire. The platform drains that event on its serialized owner, reuses the ordinary Off recovery path after verified cleanup and suppresses automatic retries of the same preference revision. Ambiguous cleanup remains recovery-required. The Settings recovery button and keyboard path stay available. Native owner tests passed 149 checks including forced output loss, one-shot notification, foreign record replacement and injected cleanup failure. Host banner presentation, dashboard action and gameplay behavior are still open.

### Settings and failover checks

- The original Settings selector test invoked a control before focus and layout settled. Using the actual keyboard focus, select expansion and controller A paths exposed a production omission in WidgetBridgeServer's controller reply. Updated BridgeControllerControl.ForInputPump and the strict presentation session parser together, keeping tray and replay registrations outside this exchange. Settings, bridge and session tests passed. The isolated WinUI flow passed 67 checks with the real Settings worker and a simulated native owner, including deferral and switching. It did not test a real driver. Test profile native-ui/d is separate from the default profile.
- Settings now uses the existing SDK dashboard action on X for explicit Off, with no toggle-on path. Startup persistence can optionally restrict discovery to the active Windows device path digest. The host still requires complete live enrollment and same-session identity checks before forwarding. The support export includes selected output type and readiness, never the device key. A changed device path can require clearing the preference.
- Eight consecutive failed reader starts after successful enumeration interrupt the session. A genuinely absent selected pad can wait indefinitely. Failure tests count actual reader preparations and retirements, accounting for idempotent Stop calls. The owner passed 153 checks in the opt-in build. The preceding native stress run passed 1,733 checks for 100 cycles per controller family. A longer simulation started at 01:14 using the pause/recovery build, before the preference changes.

### Backend eligibility and follow-up

A real local loopback client without a Windows attachment found a stale DualSense report when the server's per-poll deadline fired despite a queued press. At failure the read cursor was 246 with 248 written. The helper now distinguishes idle deadlines from cancelled transfers. The immediate mailbox read for a queued state is serialized. The cancellation test keeps cancelled reads from consuming input. With the corrected helper, three high-resolution timer runs per profile delivered all 10,000 queued transitions per run. Xbox round-trip p50 41.4–42.1 µs, p95 59.7–63.5 µs, p99 86.2–88.8 µs, maximum 1.566 ms. DualSense p50 41.4–42.8 µs, p95 59.2–62.2 µs, p99 85.0–86.5 µs, maximum 0.758 ms. These measurements exclude controller input, the cross-process signal, Windows USB import, scheduling by the game, and rendering. No inference about end-to-end latency relative to ViGEmBus. The helper changed after the live neutral tests and must be retested before promotion.

The latest preference changes passed 98 Settings widget checks, 36 settings store, 29 diagnostics (including support export redaction), 393 presentation session, 81 platform client and 264 bridge checks. Windows identity is a normalized path digest. Paired controllers or identical receivers can have different path identities even for the same product. A remembered preference never silently rebinds to another path.

Automatic handoff on ordinary input is deferred. A co-op player's action when the original pad sleeps cannot be distinguished from an intended handoff by button activity alone. Explicit Off, switch and On is the current safe path. Do not claim in-session handoff or remapping across USB/Bluetooth. Do not change the shipping default or bundle third-party components until the remaining driver and gameplay tests and licensing review are complete.

### 16 December validation checkpoint

| Area | Evidence | Remaining |
|---|---|---|
| Same-pad reconnect | Older ViGEm trial succeeded after unplug. VIIPER trial at 00:57 stopped on a changed Windows HID slot. Read-only discovery now matches four exact same-device aliases, excluding a separate instance of the same model. | Repeat the VIIPER trial only with player approval. A first-seen slot still requires verified recovery and retry. |
| Windows apps | The player saw one action per press in the earlier task switcher check. Before reconnect, an already-open GameInput observer still saw physical and virtual presses. A new observer saw the virtual pad alone. | Recheck Settings, task switching and a real game after reconnect on both families. |
| Settings | 73 isolated native WinUI checks passed in native-ui/banners, covering keyboard focus, controller activation, backend selection, deferral, remembered device, retry, disabled notices, non-interactive activation, reconnect and one pause banner. | The worker and UI were real. Controller callbacks and native ownership were simulated. Test real banner timing with a game and the overlay closed. |
| Diagnostics | Parallel read-only probes of HidHide failed 489/1,000 with two readers and 1,474/2,000 with four before serialization. After protecting the exclusive driver handle, 0/3,500 failed across 1, 2 and 4 readers. Four-reader p99 was 580 µs. | Status reads after the service starts now latch confirmed policy drift. No additional periodic reader. Before that first service exchange, checks are at setup and reconnect. This is not an override of external HidHide changes. |
| Recovery | Native owner stress passed 1,737 checks on the validation build with the policy guard and preferred selection. Held inputs, suspend, reader loss and cleanup failure covered with injected devices. | Earlier pause build passed the one-hour simulation. Hardware sleep/wake, controller feedback and USB/Bluetooth transitions unverified. |
| Build | Native validation and standard configurations passed 153 owner checks and 165 ABI checks. DLL in standard Release matched the ordinary native build. The opt-in Debug test output contained the verified matching DLL and helper. No helper in ordinary Release. Both frontend builds had zero warnings or errors. | No installation, publication or profile rollout. No distribution decision. |

Local artifacts are under the worktree's ignored `artifacts/exclusive-qa` directory. Keep the normal installer and profile intact. The active candidate is not changed by these builds. The validation frontend writes input diagnostics inside the fixture to avoid conflicting with the resident host's log.

### Input wake measurements and scope

A temporary optimized C++ harness drove the same local owner with injected input and output, three runs per configuration. Each round submitted 10,000 alternating button reports, waiting for the exact output before the next, and 300 synthetic feedback signals. QPC-based steady-clock intervals measure in-process publication to fake sink receipt. The test deliberately excludes real device and game latency. Windows tick resolution was coarse in this process. Other games and machines can differ.

| Internal measurement | Sleep(1) owner | Event-driven owner |
|---|---|---|
| Button p50 | 15.515–15.519 ms | 2.5–3.3 µs |
| Button p95 | 16.017–16.033 ms | 5.3–6.5 µs |
| Button p99 | 16.088–18.298 ms | 8.3–10.8 µs |
| Button maximum | 47.667 ms | 195.9 µs |
| Feedback p50 | 15.513–15.520 ms | 2.4–3.4 µs |
| Feedback p99 | 16.053–21.094 ms | 10.2–15.2 µs |
| Idle feedback checks per second | 64 | 32 |

The first prototype woke on buttons only and retained the 15.5 ms feedback delay. Rejected that version. ViGEm's registered callback now signals the same event after publishing feedback. VIIPER receives a restricted event handle. The event is auto-reset so a signal between a read and a wait is retained. Timeouts are bounded for Guide, transitions and health, with polling fallback on event creation failure. The synthetic CPU timer was too coarse to conclude an idle CPU reduction. Verified feedback callback retirement in third_party/ViGEmClient/src/X360FeedbackReader.h. Tests include native owner 1,737 stress checks (100 cycles each), 153 normal checks, 87 ViGEm adapter checks, 11 HidHide checks, 165 ABI checks, 421 shell checks, and a Go helper feedback test. Both native configurations and both frontend builds passed. The hash-checked helper matches the test DLL and is absent from the normal Release output. Real end-to-end feedback and wake latency still require hardware testing.

### 02:15 handoff

- The earlier pause/recovery build completed the injected-owner soak in 3,601,594 ms. It passed 56,703 checks, including 6,900 reconnects (3,450 per family). All 115 end-of-batch samples recorded 110 handles. See artifacts/exclusive-qa/paused/soak.log. This does not qualify physical reconnection or the newer wake handler for an hour of real use.
- The latest event-driven opt-in and normal builds are under artifacts/exclusive-qa/wakeup and normal-wake. The latest stress suite passed 1,737 checks. Both frontend builds succeeded, with the helper present only in opt-in output. Original installed overlay stayed running. The original HidHide configuration matched exactly, no controller recovery journal remained, and all test processes and imports were gone.
- Next hardware checkpoint — obtain consent for the expanded exact same-device alias set. Use the newly compiled test owner, verify driver state before and after and confirm old and fresh observer results independently. Repeat with DualSense and real games when available. Do not treat the first physical trial as a pass.
- Separate [mapper and game keyboard scope](controller-remapping-and-game-keyboard-scope.md) is for discussion only. The controller changes above do not implement either new feature.

### 02:34 shortcut and transport verification

| Owner and location | Evidence and failure mode | Disposition |
|---|---|---|
| Native platform, ControllerIsolationHostSession.cpp and OverlayPlatformInterop.cpp | The 25 ms View + Menu poll could miss both edges between samples. The gameplay branch used to send the chord to the virtual pad. Inferred from source and now covered by injected short-tap tests. | Track selected-device reports while playing and contained. Consume the chord through full release. A standalone View or Menu goes to the game immediately, including any first press before a chord. Discard expired and retired edges. Ordinary non-exclusive observers remain separate. |
| Native Guide queue and GameInputSelectedControllerReader.cpp | Controller reads and event drains competed to consume Guide events. The selected reader lacked a device-specific system-button callback. Source finding. | One drain, expiring edges, selected callback on supported non-legacy devices and native PS events. The connected pad reported Xbox 360 family and Guide capability through a read-only probe. The flag alone does not establish delivery. Kept the existing compatibility adapter for legacy XInput. It can still see another controller's Guide. |
| Native discovery, GameInputSelectedControllerReader.cpp | On first arrival, the USB parent alone could be admitted before a gamepad child appeared. Inferred from source. The active parent service was xusb22. | Wait for the corresponding live IG gamepad before applying hiding. The read-only probe again found four known children on one parent. Owner tests simulate delayed arrival, rotation within the same protected set and a previously unprotected child. Real replug still pending. |
| WinUI input pump, platform client, Settings and widget consumers | The managed host still receives the same pressed/consumed flags and Guide toggle. No new widget input or permission API. | No changes needed in shipping widgets, samples, templates or SDK examples for these native fixes. Preserve raw release checks and the user's existing shortcut setting. |

Driver-free cross-process tests run the native adapter against an isolated Go peer with no USBip driver entry point or listener. Windows retains process-wide handles on first hashing and process startup. The stand-alone test observed 67 before initialization, 71 after hashing, 73 after starting and retiring the first peer and 73 after all tests. The build script fixture retained 85 after warmup and after every subsequent round. Each format received 10,000 ordered reports, 5,000 rumble wakeups and 100 neutral barriers per round for three rounds. Mismatched type, helper exit, queue saturation, stall, bounded teardown and cancellation passed. The fixture does not replace driver or game testing.

Both normal and opt-in native suites passed 203 owner checks, 1,047 reader checks, 186 routing checks, 165 ABI checks, 134 open-shortcut checks, 87 ViGEm checks and 11 HidHide checks. Normal build log alias-retry.log, test build isolation-check.log under artifacts/exclusive-qa. The actual 360 compatibility path still needs old/new observer testing with physical input. Existing approval was used for a single, completed two-minute trial and this revised set of same-device HidHide entries needs approval before another trial.

Final checks at 02:36 — the latest opt-in owner passed 1,787 stress checks across 100 synthetic reconnects per family. WinUI Debug and ordinary Release built with zero warnings or errors. Debug helper and DLL match isolation-check exactly. Release matches alias-retry and has no helper. The installed host remained PID 11620. The prior HidHide policy matched, no journal was pending, and no imports or helper processes remained. No physical input changes this round. When authorized, use the latest binaries in isolation-check for the next trial rather than the 02:15 build.

### 02:46 retained output and Settings readiness

- [ControllerIsolationHostSession.cpp](../../src/OverlayPlatformInterop/ControllerIsolationHostSession.cpp#L493) now verifies that the retained virtual target still belongs to the session and confirms neutral input again before routing the replacement reader. This closes a gap found by inspection. The platform owns both checks. No change to physical enrollment, widget contracts or the consumer matrix above. A mismatch ends routing even if the physical controller is the right one. ViGEm tests use separate sessions for the deliberate identity failure and successful reopening. The VIIPER test peer checks consecutive fresh neutral acknowledgements and a stall after the first acknowledgement.
- [ViiperOutput.cpp](../../src/OverlayPlatformInterop/ViiperOutput.cpp) previously reported ready for an invalid helper. A read-only platform prerequisites probe reproduced this with a malformed local file. Settings now gets an advisory hash check and transport health check from the native platform. Launch still verifies the open file independently. In one process, the readiness mask for missing, malformed, valid, same-size corrupt and restored helpers was 23, 23, 31, 23 and 31. Thirty warm queries including driver checks measured 3.60 ms median and 4.39 ms maximum.
- Evidence in artifacts/exclusive-qa/recheck and recheck-standard supersedes isolation-check for the next trial. Both native configurations passed 209 owner, 1,047 reader, 186 routing, 105 ViGEm, 11 HidHide and 165 ABI checks. The opt-in simulation passed 1,991 stress checks over 100 reconnects per controller family. The helper test retained 85 handles through warmup and failure cases. Both WinUI builds passed with zero warnings or errors. Debug matches the opt-in DLL and helper by hash. Release matches the ordinary DLL and contains no helper.
- The installed frontend remained PID 11620. The original HidHide policy matched exactly, with no pending recovery record, USB imports or test processes. No real device changes during these checks. The next gate is approval for the temporary same-controller HidHide entries and a coordinated XInput replug. Build the owner against recheck for that trial. DualSense, in-game and Windows app results remain open. No merge or release.

### 02:49 XInput power cycle with the recheck build

- Approved two-minute trial in artifacts/exclusive-qa/recheck/test-024927. With the physical XInput controller already connected, three presses produced three native edges. The GameInput observer opened before hiding saw 3 physical and 3 virtual presses. The observer launched afterward saw 3 virtual presses. This reproduces the existing-open-handle risk. XInput polling did not count button events in either background observer.
- On physical power cycle the host went from Active to Waiting and kept the virtual Xbox slot. Windows installed a previously unseen IG_03 at 02:50:00 (Kernel-PnP event 410). Both observers could open two gamepad HID interfaces for four samples. This is evidence of access, not proof of duplicate reports. The XInput USB product disappeared at 02:50:04 and a device with product 0575 exposed only consumer and vendor collections. No additional presses reached the owner. This does not qualify as a successful reconnect. No evidence establishes why the USB product changed.
- At shutdown the recorded HidHide baseline matched, no USB import, helper or journal remained. The player confirmed a controller power cycle. Windows reported the original XInput device again at 02:52:05 on IG_00. Read-only target enumeration now includes IG_03 as well as 00, 01, 02 and 04 under the same physical parent. The host must not infer unknown IDs or claim another physical pad. The next trial needs separate consent for the updated list.

### 02:55 confirmed XInput power-cycle routing and shutdown issue

Two further approved trials used the recheck owner and the same receiver with all five known IG gamepad paths. The installed frontend remained running. Logs under artifacts/exclusive-qa/recheck.

| Trial | Observation |
|---|---|
| test-025320 | The physical pad moved from IG_00 to IG_04. The host revalidated the same pad, hiding and retained virtual target. Two independent GameInput observers each counted three new presses after reconnect. There was no usable initial triplet. |
| test-025524 | The requested redo moved from IG_04 to IG_03. The host entered Waiting at tick 9188828 and reactivated at 9211484. The virtual Xbox remained on XInput mask 2. The newly launched observer reported one Windows.Gaming.Input device throughout after initialization. Both observers could open only one gamepad HID after activation in the samples. |
| Before power cycle, redo | Extra input occurred at startup. Use deltas for the last three spaced presses in the test window, not total counts. Native sampled edges 1 to 4. Already-open GameInput observer 4,3 to 7,6. Fresh observer 3 to 6. Both physical and virtual streams reached the earlier process. |
| After power cycle, redo | Native edges 4 to 7. Earlier observer 7,6 to 7,9. Fresh observer 6 to 9. Only the virtual stream incremented. The earlier app now saw a single controller as well. This is a pass for this known-alias scenario. XInput polling in the background counted no button edges. Counts are GameInput rising edges across buttons. No specific game or Windows utility was exercised. |

**Shutdown defect reproduced once.** During test-025320 the test owner got stuck after the virtual device, HidHide changes and journal were retired. In stack.log the shutdown thread waited in GameInputRedist at CM_Unregister_Notification while device notification threads waited on a lock in that runtime. The return addresses in the recheck DLL are consistent with final release of the GameInput query cache at [OverlayPlatformInterop.cpp](../../src/OverlayPlatformInterop/OverlayPlatformInterop.cpp#L808). The precise cause is unconfirmed. The isolated owner was terminated only after verifying cleanup. The subsequent redo exited normally. Before promotion, the native platform needs a teardown regression for a device notification overlapping final GameInput release. Check normal frontend exit as well as the test owner. Do not mask a hang by detaching a thread or leaving a static COM object at loader shutdown. This belongs to the host and affects no widget contracts.

All three before snapshots matched the final HidHide policy, with no virtual imports, helpers, observers, owners or pending journal. No default profile changes. Still pending are the separate DualSense, actual game, Windows app, sleep and feedback checks and the shutdown investigation. A newly assigned, previously unseen HID path remains a limitation.

### 03:44 shutdown investigation and new goal

The player authorized temporary virtual controllers, HidHide tests and WidgetRail restarts. Scope also covers [Controller Mapper, keyboard and Settings](controller-remapping-and-game-keyboard-scope.md). No additional driver, certificate, reboot, merge, rollout or release.

- The 02:53 isolated host stack showed final GameInput release waiting in Windows notification removal while a device notification callback waited inside GameInput. The runtime's internal lock owner could not be established. Twelve neutral query trials and sixteen platform handle trials compared release before and after unplug. None reproduced the hang. Windows could still report a live USB import after the helper exited, including a sample at 2.1 seconds. Evidence in artifacts/exclusive-qa/recheck/retire-*.log and hostretire-*.log.
- In the native host the isolation worker now keeps the query cache through reader retirement and releases its lease before virtual unplug. The frontend drops its lease before joining the worker. Other sessions keep their independent references. No detached cleanup thread or leaked static COM reference. See OverlayPlatformInterop.cpp, ControllerIsolationHostSession.cpp and LocalControllerOwnerTests.cpp. TestPolicy passed 211 owner and 165 boundary checks. The full physical shutdown race remains unverified.
- VIIPER now remembers the precise retiring instance in the running process. While Windows still exposes it or removal cannot be established, do not start another controller via either backend. Do not touch foreign ports. Tests cover the peer reporting helper exit before device retirement. In artifacts/exclusive-qa/retire-order/guarded.log eight neutral validation trials (four each Xbox and DualSense) on the actual USB driver released the platform handle before removing the target. All retired. Two took 1578 and 1750 ms, the rest at most 32 ms. Timings are sampled. No physical routing, game input or feedback verified here. Recheck on a real physical session and watch rapid restart across different processes.

### 16 December · Owner soak and native UI

- artifacts/exclusive-qa/mapper-core/soak.log. One uninterrupted injected owner soak completed in 3,628,563 ms before the final fault suite. 7,080 simulated reconnects split evenly between the XInput and DualSense reader paths, 65,377 checks passed in total. Sampled handles ended at 104, the bounded-growth assertion held. No new physical power cycle, game, real haptic or sleep/wake claim is implied.
- Native Settings, owner replaced by ReplayNativePlatform, after-mapper-kb/result.json under artifacts/exclusive-qa/native-ui passed, including the one-banner reconnect, notifications disabled, pause and hidden startup cleanup checks. The installed host was left running on the original profile.

### Real virtual output comparison · 16 December, 05:55

[ControllerOutputRoundTrip.cpp](../../tests/OverlayPlatformInterop.Tests/ControllerOutputRoundTrip.cpp) links the same native adapter objects as the VIIPER validation DLL. [Build and manual invocation](../../scripts/viiper/README.md#manual-xbox-output-comparison) require the opt-in build. It is never run by TestPolicy. No change to the shipping host, widget permissions, SDK, game profiles, drivers, input readers or installer. Other widgets, templates and examples are unaffected. The test is independent of the two UI fixtures and the earlier driver-free helper loopback.

**Sequential results.** Three runs per driver on this PC, one Xbox 360 target at a time, order ViGEm, VIIPER, VIIPER, ViGEm, ViGEm, VIIPER. 40 warm-ups and 3,500 measured changes per run per adapter. The test alternated left stick X by one raw unit around center, without pressing buttons. No physical controller was attached. A visible foreground test app observed GameInput v3 reading callbacks from the newly connected device. The next report waited for its predecessor. Each backend delivered all 10,500 measured sequential changes. The first background XInput trial failed its neutral check despite reporting a connected slot. It was excluded from latency comparisons. Artifacts in artifacts/exclusive-qa/matched-output/fg-*.log.

| Clock measurement across the three runs | ViGEmBus | VIIPER |
|---|---:|---:|
| Adapter open to ready | 32–35 ms | 194–407 ms |
| Submit p50 / p95 / p99 in µs | 42–44 / 76–77 / 86–91 | 3.9–4.1 / 9.8–10.1 / 11.5–12.2 |
| Submit max | 883 µs | 278 µs |
| Start of submit to GameInput p50 / p95 / p99 in ms | 8.33–8.35 / 16.06–16.60 / 24.05–24.14 | 15.49–15.56 / 17.53–17.59 / 17.96–18.00 |
| Slowest callback | 25.05 ms | 18.55 ms |
| Test and helper active private memory | 5.9–6.1 MiB | 58.1–59.7 MiB |
| Active handle count | 333–339 | 527–535 |
| Idle CPU, one logical core | 0–0.46% | 2.4–5.74% |
| Sequential CPU, one logical core | 0.23–2.96% | 4.87–5.61% |

Elapsed times use the same process monotonic steady clock, reported to 0.1 µs. The callback interval includes submit time. The two intervals overlap. VIIPER submits to the helper asynchronously. CPU is summed kernel and user process time divided by wall time, including the probe and its helper, excluding kernel driver and game costs. Coarse 15.625 ms CPU increments, short idle samples of about 3.3 seconds and different sequential completion rates limit CPU comparisons. No ETW wakeup or physical-to-display latency claim.

**Paced test failed on both.** 500 changes at 8 ms spacing per run. No producer delay above 2 ms. GameInput observed 314, 262 and 318 changes on ViGEm and 92, 100 and 122 on VIIPER. All six runs exited 6 after confirming final neutral and exact PnP removal. Neither adapter met the zero-miss gate on this signal. No device was left attached to obtain a better result.

**Same trace observed through three APIs.** The additional foreground runs used 1 ms polling for XInput and Windows.Gaming.Input alongside the GameInput callback. This changes the measurement conditions. All figures below are counts of one-unit axis transitions. See artifacts/exclusive-qa/reader-measure/vigem.log and viiper.log. Both runs exited 6 for the callback shortfall. Neither override nor retry is used to turn a missing edge into a pass.

| Spacing | Sent per adapter | XInput, each | Windows.Gaming.Input, each | GameInput ViGEm | GameInput VIIPER |
|---|---:|---:|---:|---:|---:|
| 8 ms | 500 | 500 | 500 | 15 | 27 |
| 16 ms | 250 | 250 | 250 | 250 | 248 |
| 33 ms | 120 | 120 | 120 | 120 | 120 |
| 50 ms | 80 | 80 | 80 | 80 | 80 |
| 100 ms | 40 | 40 | 40 | 40 | 40 |

**Decision.** The callbacks can miss rapidly alternating states that two other APIs expose. Counts alone cannot prove driver loss, deduce button handling or establish behavior with an actual physical controller. Keep VIIPER opt-in, retain ordinary ViGEm defaults and leave the validated release gate closed. No blind retransmission, delay, system-wide timer policy or reader replacement. Next check a physical input baseline and real game response with user coordination. A pulse comparison using physical buttons would need a controlled game or observer before any input is sent. DualSense output, motor feedback and physical reconnect remain separate gates.

## Windows utilities and virtual output

Live comparison with Exclusive control on and Xbox output confirmed D-pad navigation in a UAC prompt with the overlay closed. The same prompt stopped responding to the D-pad with the overlay open. The overlay lost focus but stayed visible. OverlayPlatformInterop.cpp closes isolation's overlay state on hide and ControllerIsolationCore.cpp deliberately neutralizes virtual output while the overlay owns input.

The user also verified Windows controls with a physical DualSense and Xbox 360 output. DualSense output did not work in their Windows utilities. Settings recommends Xbox 360 and warns for selected or still-active DualSense output. Changing the output remains deferred until Exclusive control restarts.

Keep isolation intact on focus loss. Close the overlay before requesting elevation when controller navigation is needed. A future host change could hide the overlay before known elevation requests. External prompts remain outside that path. This remains the baseline outside the opt-in prototype.

### Desktop handoff prototype

The original experiment used an environment flag. The release now enables handoff for Xbox 360 output on either backend. ControllerIsolationHostSession checks [UOI_IO](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getuserobjectinformationw) on its own desktop at most every 40 ms while controlling a visible overlay. Reuse the existing input loop and release barrier. A focus change alone does nothing. Never inspect or activate the other desktop. No new thread, permissions, SDK or persistent preference.

| Consumer | Behavior |
| --- | --- |
| Selected Xbox and DualSense readers, Xbox output | On a confirmed desktop switch, retire overlay edges and require release before forwarding physical controls on the same virtual device. Block mapped output and shortcuts. On return, neutralize and clear held input before resuming. |
| WinUI platform pump and Controller Mapper | Existing focus and mapping APIs. No widget routing or activation changes. |
| Other widgets, samples, templates and SDK examples | No direct ownership. Only the native controller owner may make this decision. |
| Normal control and DualSense emulation | No handoff. |

The simulated owner tests cover both readers, retained device identity, remap bypass, held input across both edges, rapid reversal, overlay close while away and no desktop queries during ordinary play. The signal indicates a desktop change, not the identity of the new desktop. A lock screen or other desktop can trigger the same path. Other applications could still observe a virtual gamepad. Retest physical pads after backend changes. Desktop switching does not guarantee lock-screen typing or isolation from background readers.

**Live result on December 16, 2026.** With the overlay open, a physical DualSense and VIIPER Xbox 360 output, the user confirmed D-pad selection in the whoami elevation prompt and normal navigation back in WidgetRail after cancellation. The log at 06:08:08 UTC December 17 shows approximately 47 ms from observed focus loss to output ready, then 74 ms from return detection to restored overlay input. These are single-run log intervals. The overlay remained visible. The local owner fixture passed 319 checks, including 36 new handoff checks.

One earlier candidate launch paused Exclusive control during startup with routing fault 0 before any desktop change. A restart succeeded. A separate earlier build recorded stale reading fault 7. Do not assume a common cause. See the follow-up below for the failure diagnostics and busy startup reproduction. Leave controller release safeguards in place.

### Startup and desktop handoff follow-up

**Reproduction.** The delayed first consumer in LocalControllerOwnerTests.cpp stopped the original owner on report 257 with fault 0. Every idle HID report previously occupied another slot. An exhausted UI queue caused PublishInput to reject the report, which retired the reader outside the core and left no core fault. That reproduces the startup symptom. Historical logs cannot identify the precise cause of either recorded failure.

**Ownership and regression coverage**

| Consumer | Change and limits |
| --- | --- |
| Native ControllerIsolationInputEventQueue, both physical readers | Replace the last pending sample only for identical states or centered stick movement with unchanged buttons and trigger values. Preserve active stick motion, press/release pairs and trigger changes. Keep the 256-entry limit and retire safely on true overflow. |
| ControllerIsolationRoutingSession and native owner | Identify the failing stage and ingress fault before cleanup. Sample the host clock after collecting reports for the age check. A callback can arrive after the old clock read but before the barrier and appear to be from the future. This is a possible cause of fault 7. Retain the age bound and rejection of future reports. |
| WinUI overlay, mapper, dialogs, keyboard, pins and widget navigation | The same host frame contract still delivers history and a final current sample. No new widget or SDK coordination. No changes to gameplay report delivery or profile assignments. |
| Samples, templates and SDK examples | No direct consumers of the isolation queue. Normal control bypasses it. |

**Live lock test.** LockApp took focus and the host closed the overlay. The controller reader disconnected during the locked session. The user confirmed navigation after reopening following unlock. Controller typing at the sign-in screen did not work. Do not rely on the game keyboard for sign-in.

**Background input limitation.** A separate ordinary XInput client observed 10 D-pad edges during a secure desktop prompt while the physical DualSense used Xbox 360 output, and zero on the normal desktop during the short observation window. This proves that clients polling in the background can receive these presses. This test did not measure a specific game's behavior. The desktop check cannot target just one recipient. Background XInput during a prompt is an accepted limitation. Keep ordinary overlay containment intact.

**Verification.** After the fix, a delayed first UI poll retained the short button tap and trigger edges across 640 reports with stick drift. Real edge overflow still failed closed and identified the UI queue. Native checks passed including 329 owner and 201 routing checks. A separate owner run with 100 reconnect cycles per physical family passed 2,111 checks. Visible startup retained Exclusive control on the default profile with the DualSense and then with the physical XInput controller. The user confirmed UAC navigation and navigation back in the still-visible overlay with the Xbox controller on the updated candidate. The earlier DualSense UAC test used the first prototype. The background D-pad observation used an independent XInput client, not an actual game.

### Controller switching while waiting

**Reproduced.** ControllerIsolationHostSession.cpp restricted reconnect discovery to the selected enrollment. OverlayPlatformInterop.cpp consumed Guide only from the selected reader. Switching from DualSense to Xbox left no controller path back into the overlay.

| Consumer | Behavior and coverage |
| --- | --- |
| Native controller owner | One bounded temporary reader for a verified alternative while waiting. The shortcut issues a ticket. Require neutral buttons after the dialog opens. Retire on disconnect, shutdown or original return. Only confirmation can replace the owned HidHide policy. Verify the requested identity again, restore the original policy, then apply the new one through the normal guarded path. Keep the virtual target and startup preference. |
| OverlayPlatformClient and WinUI | Additive native command and ticket event, no struct layout change. PlatformInputPump dispatches to the host. Use the existing host decision dialog. Capture only explicit responses during the 20-second ticket lifetime. |
| Settings and Controller Mapper | Explain the opening shortcut during the wait. The mapper uses existing snapshot fields to show the actual active layout, current app and reason separately. A manual-only link no longer implies automatic activation. |
| Other shipping widgets, samples, SDK and templates | No access to a replacement reader or switch command. No widget permissions added. |

Native injected tests cover Guide, View + Menu, cancellation, stale tickets, distinct device hiding and retained output. The WinUI fixture covers the prompt with simulated responses. The live replacement results are recorded below. Multiple connected alternatives are not a device picker. Legacy XInput Guide detection can also see another slot. Explicit confirmation is required. A running game may already have opened a replacement before it was hidden.

### Process exit recovery

The native owner journals the owned HidHide changes before applying them. Abrupt termination can skip scoped cleanup. A second process must never undo a newer session, even if the old and new policy deltas are identical.

| Consumer | Decision and evidence |
| --- | --- |
| ControllerIsolationHostSession, both output backends and both physical readers | Arm WidgetRail.ControllerRecovery.exe after publishing a fresh generation and before applying HidHide. Require the ready event, monitor helper health in the owner loop, retain the helper through reconnects and replace it at explicit device switches. The helper owns no pad or virtual target. |
| LocalControllerPolicy, Settings and startup recovery | Use the existing owner mutex, expected record comparison, policy reconciliation and verified cleanup. The guard snapshots only its generation. Older records without a generation remain valid for startup and manual recovery. Never authorize an old guard to restore a new generation. |
| Settings widget | Preferred controller at startup is a label and guidance change only. No preference or profile migration. |
| WinUI build and publication | Build the native executable using the same journal and policy objects. Require it beside the platform DLL, copy to output and publish, check the published hash and require it in inventory. |
| Other widgets, SDK, templates and headless consumers | No new widget permission or recovery API. Tests using simulated ownership avoid live driver changes. |

Use an inherited [process handle](https://learn.microsoft.com/en-us/windows/win32/api/handleapi/nf-handleapi-duplicatehandle) and an explicit [handle list](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute). The helper waits in Windows without polling and exits on cancellation. No service, user startup registration, parent PID lookup or job breakaway. An entire process-tree termination, power loss, inaccessible driver or conflicting policy can still require startup recovery.

ControllerWatchdogTests launches actual processes with fake policy effects in an isolated directory. Tests force an owner exit holding the mutex, both restart orderings, same-device journal replacement, stale generation refusal, disarm, missing helper and conflicting policy. LocalControllerOwnerTests also exercises old and malformed journal records. Physical HidHide crash testing remains separate from the process fixtures.

### Returning to Xbox after using DualSense

The user reproduced Xbox → DualSense → Xbox without a prompt on the second switch. The old host logged waiting for the disconnected DualSense but no ready replacement. A separate process found the physical Xbox in three consecutive GameInput probes. The old logs do not establish which device won selection. Source review showed that rejecting a stale device after picking a winner could repeatedly starve the other controller.

| Consumer | Decision and evidence |
| --- | --- |
| ControllerIsolationHostSession, GameInputSelectedControllerReader and DualSenseHidReader | Only replacement discovery excludes the current device key and same-device interfaces before ranking. Preserve original reconnect priority, virtual device exclusion, explicit confirmation, separate startup preference and post-confirmation identity verification. Report discovery status changes and reader preparation failures without logging input or device identifiers. |
| Regular input, Controller Mapper, Settings, prompts, SDK, samples and templates | No new entry point, permission or widget behavior. The host owns discovery. |
| Native fixtures | Both candidate orders with a stale interface, both opening shortcuts, retired tickets, the full two-switch sequence, exact policy restoration and a single retained virtual controller. |

Live test on December 16, 2026 with the updated candidate confirmed both switches without restarting between them. The Xbox controller was connected before the DualSense disconnected. At 07:12:09.574 UTC the reader retired. The Xbox replacement was ready at 07:12:12.182, the prompt opened at 07:12:13.583 and physical GameInput resumed at 07:12:21.770. Guide subsequently closed the overlay. The VIIPER helper process was unchanged, a separate client saw one XInput slot and the new watchdog matched the active Xbox journal. No Sony nodes remained in the owned device set. A shortcut pressed before the replacement reader is ready may still need a second press.

### Confirmation through controller readiness

The original confirmation dismissed before the native owner finished its checks. The live Xbox return took another 2.3 seconds between owner confirmation and a working reader. ControllerIsolationHostSession now correlates progress to the accepted ticket and device key. A queued request, an old controller and a fresh reader waiting for release are distinct from a successful switch. Cancellation of an unaccepted ticket remains separate from hiding the accepted operation.

OverlayPlatformClient exposes progress on the existing switch call. The WinUI host keeps one decision dialog open with an indeterminate progress bar and updates its message for held input or failure. Status polling lasts only while this dialog is visible. Other decision dialogs, SDK widgets, templates and examples do not submit controller switches and retain their existing behavior. Native tests check stale tickets and readiness in both directions. Isolated WinUI tests simulate delayed success, duplicate confirmation, release, failure, cancellation and expiry.
