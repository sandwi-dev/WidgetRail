#include "../../src/OverlayPlatformInterop/OverlayPlatformInterop.h"
#include "../../src/OverlayPlatformInterop/OverlayPlatformPolicy.h"
#include "../../src/OverlayPlatformInterop/ControllerActivitySelection.h"

#include <vector>

#include <Windows.h>
#include <Xinput.h>

#include <atomic>
#include <chrono>
#include <cstddef>
#include <condition_variable>
#include <cstdlib>
#include <iostream>
#include <mutex>
#include <thread>

namespace {

int checks{};

struct CallbackProbe final {
    std::atomic_uint32_t eventSignals{};
    std::atomic_uint32_t diagnosticSignals{};
    std::atomic_uint32_t postShutdownSignals{};
    std::atomic_bool shutdownReturned{};
    std::mutex holdMutex;
    std::condition_variable holdChanged;
    bool holdNextEvent{};
    bool heldEventEntered{};
    bool releaseHeldEvent{};
};

void WRAIL_OVERLAY_PLATFORM_CALL OnEventAvailable(void* context) noexcept {
    auto& probe = *static_cast<CallbackProbe*>(context);
    {
        std::unique_lock lock(probe.holdMutex);
        if (probe.holdNextEvent) {
            probe.heldEventEntered = true;
            probe.holdChanged.notify_all();
            probe.holdChanged.wait(lock, [&probe] {
                return probe.releaseHeldEvent;
            });
            probe.holdNextEvent = false;
        }
    }
    if (probe.shutdownReturned.load(std::memory_order_acquire)) {
        probe.postShutdownSignals.fetch_add(1, std::memory_order_relaxed);
    }
    probe.eventSignals.fetch_add(1, std::memory_order_relaxed);
}

void WRAIL_OVERLAY_PLATFORM_CALL OnDiagnostic(
    void* context,
    const wchar_t*) noexcept {
    auto& probe = *static_cast<CallbackProbe*>(context);
    if (probe.shutdownReturned.load(std::memory_order_acquire)) {
        probe.postShutdownSignals.fetch_add(1, std::memory_order_relaxed);
    }
    probe.diagnosticSignals.fetch_add(1, std::memory_order_relaxed);
}

void Check(const bool condition, const char* message) {
    ++checks;
    if (!condition) {
        std::cerr << "FAIL: " << message << '\n';
        std::exit(EXIT_FAILURE);
    }
}

void ControllerActivitySelectionKeepsHoldsAndReleases() {
    using namespace widgetrail::platform;
    using Path = widgetrail::input::ControllerReadPath;
    ControllerActivitySelection selection;
    std::vector<ControllerActivitySample> devices{
        {{Path::GameInputVisibleLease, 101}, {}, true},
        {{Path::XInputCompatibility, 0}, {}, true},
        {{Path::XInputCompatibility, 2}, {}, true},
        {{Path::DualSenseHid, 1}, {}, true},
        {{Path::GameInputVisibleLease, 102}, {}, true}};
    std::vector<ControllerSource> reads;
    std::uint64_t latestGameInput = 101;
    const auto read = [&](ControllerSource requested) {
        reads.push_back(requested);
        if (requested.path == Path::GameInputVisibleLease && requested.device == 0)
            requested.device = latestGameInput;
        if (requested.path == Path::DualSenseHid && requested.device == 0)
            requested.device = devices[3].source.device;
        for (const auto& device : devices) if (device.source == requested) return device;
        return ControllerActivitySample{requested};
    };
    ControllerFrameTracker tracker;
    tracker.Prime(true, {}, 0);
    std::uint64_t now{};
    const auto poll = [&] {
        reads.clear();
        const auto sample = selection.Poll(read);
        now += 15;
        return tracker.Update(sample.connected, sample.state, now);
    };
    devices[3].state.buttons = XINPUT_GAMEPAD_A;
    auto frame = poll();
    Check(frame.pressedButtons == XINPUT_GAMEPAD_A && reads.front().path == Path::GameInputVisibleLease &&
        reads.back().path == Path::DualSenseHid, "idle connected GameInput and XInput do not block DualSense activity");
    devices[0].state.buttons = XINPUT_GAMEPAD_B;
    frame = poll();
    Check(reads.size() == 1 && reads.front() == devices[3].source && frame.pressedButtons == 0 &&
        frame.state.buttons == XINPUT_GAMEPAD_A, "higher priority activity cannot steal a held DualSense button");
    devices[3].state = {};
    frame = poll();
    Check(frame.releasedButtons == XINPUT_GAMEPAD_A && frame.pressedButtons == 0,
        "old owner releases before a different backend supplies input");
    frame = poll();
    Check(frame.pressedButtons == XINPUT_GAMEPAD_B && reads.size() == 1,
        "backend handoff keeps the very first new button press");
    latestGameInput = 102;
    devices[4].state.buttons = XINPUT_GAMEPAD_X;
    frame = poll();
    Check(reads.size() == 1 && reads.front().device == 101 && frame.state.buttons == XINPUT_GAMEPAD_B,
        "GameInput hold reads its exact device even when another device supplies the latest reading");
    devices[0].connected = false;
    frame = poll();
    Check(!frame.connected && frame.releasedButtons == XINPUT_GAMEPAD_B,
        "disconnect produces a neutral release without mixing in another controller");
    frame = poll();
    Check(frame.pressedButtons == XINPUT_GAMEPAD_X, "another GameInput device can act after the disconnect release");
    devices[4].state = {};
    (void)poll();
    devices[2].state.buttons = XINPUT_GAMEPAD_Y;
    devices[3].state.buttons = XINPUT_GAMEPAD_A;
    frame = poll();
    Check(frame.pressedButtons == XINPUT_GAMEPAD_Y && reads.back() == devices[2].source,
        "XInput skips idle lower slots and wins over simultaneous HID activity");
    devices[1].state.buttons = XINPUT_GAMEPAD_B;
    frame = poll();
    Check(reads.size() == 1 && reads.front().device == 2 && frame.pressedButtons == 0,
        "a held XInput slot is not replaced by a lower slot");
    devices[2].state = {};
    (void)poll();
    devices[1].state = {};
    frame = poll();
    Check(frame.pressedButtons == XINPUT_GAMEPAD_A, "HID is considered after XInput becomes neutral");
    ++devices[3].source.device;
    frame = poll();
    Check(!frame.connected && frame.releasedButtons == XINPUT_GAMEPAD_A,
        "HID reconnection generation cannot silently inherit a previous hold");
    frame = poll();
    Check(frame.pressedButtons == XINPUT_GAMEPAD_A, "reconnected HID can supply a fresh action after release");
    selection.Reset();
    tracker.Reset();
    devices[3].state = {};
    devices[4].state = {};
    frame = poll();
    Check(frame.primed && frame.pressedButtons == 0, "hide/reset retires source and frame ownership");

    devices[4].state.buttons = XINPUT_GAMEPAD_A;
    devices[1].state.buttons = XINPUT_GAMEPAD_A; // Same physical pad exposed by both APIs.
    frame = poll();
    Check(frame.pressedButtons == XINPUT_GAMEPAD_A && reads.size() == 1,
        "GameInput wins over a duplicate XInput report");
    frame = poll();
    Check(frame.pressedButtons == 0, "mirrored backend cannot replay a held press");
    devices[4].state = {};
    devices[1].state = {};
    (void)poll();
    frame = poll();
    Check(frame.pressedButtons == 0, "mirrored release does not become a second action");
}

void CachedBackendCannotReplayAReleasedPress() {
    using namespace widgetrail::platform;
    using Path = widgetrail::input::ControllerReadPath;
    ControllerActivitySelection selection;
    ControllerFrameTracker tracker;
    tracker.Prime(true, {}, 90);
    ControllerActivitySample live{{Path::GameInputVisibleLease, 101}, {}, true};
    ControllerActivitySample cached{{Path::XInputCompatibility, 0}, {}, true};
    cached.sampledAtMilliseconds = 100;
    live.state.buttons = cached.state.buttons = XINPUT_GAMEPAD_LEFT_SHOULDER;
    const auto read = [&](ControllerSource source) {
        if (source.path == Path::GameInputVisibleLease) return live;
        if (source == cached.source) return cached;
        return ControllerActivitySample{source};
    };
    const auto frame = [&](std::uint64_t now) {
        const auto sample = selection.Poll(read, now);
        return tracker.Update(sample.connected, sample.state, now);
    };
    Check(frame(100).pressedButtons == XINPUT_GAMEPAD_LEFT_SHOULDER,
        "GameInput delivers the original bumper press");
    live.state.buttons = 0;
    Check(frame(120).releasedButtons == XINPUT_GAMEPAD_LEFT_SHOULDER,
        "GameInput releases before asynchronous XInput catches up");
    Check(frame(135).pressedButtons == 0,
        "an old cached XInput hold cannot replay after GameInput release");
    cached.sampledAtMilliseconds = 120;
    Check(frame(150).pressedButtons == 0,
        "equal-millisecond samples must not cross the release boundary");
    cached.sampledAtMilliseconds = 160;
    cached.state.buttons = 0;
    Check(frame(170).pressedButtons == 0, "fresh neutral cache remains neutral");
    cached.sampledAtMilliseconds = 180;
    cached.state.buttons = XINPUT_GAMEPAD_A;
    Check(frame(185).pressedButtons == XINPUT_GAMEPAD_A,
        "a new cached input after release remains eligible");
    Check(frame(190).pressedButtons == 0, "accepted cached holds do not repeat");
    cached.connected = false;
    Check(frame(200).releasedButtons == XINPUT_GAMEPAD_A, "disconnect releases cached owner");
    cached.connected = true;
    Check(frame(210).pressedButtons == 0, "pre-disconnect cache cannot reclaim ownership");
    cached.sampledAtMilliseconds = 220;
    Check(frame(225).pressedButtons == XINPUT_GAMEPAD_A, "fresh reconnect activity is admitted");
    cached.state = {};
    (void)frame(230);
    live.state.buttons = XINPUT_GAMEPAD_LEFT_SHOULDER;
    Check(frame(231).pressedButtons == XINPUT_GAMEPAD_LEFT_SHOULDER,
        "live readers do not acquire an arbitrary debounce delay");
    selection.Reset();
    tracker.Reset();
    tracker.Prime(true, {}, 0);
    live.state = {};
    cached.sampledAtMilliseconds = 0;
    cached.state.buttons = XINPUT_GAMEPAD_B;
    Check(frame(1).pressedButtons == XINPUT_GAMEPAD_B,
        "reset removes the release boundary instead of inventing a timestamp-zero release");
}

void CachedReleasePreservesConnectionWithoutReplayingInput() {
    using namespace widgetrail::platform;
    using Path = widgetrail::input::ControllerReadPath;
    // No GameInput or HID fallback: this is the normal XInput-only read path.
    ControllerActivitySelection selection;
    ControllerFrameTracker tracker;
    tracker.Prime(true, {}, 90);
    ControllerActivitySample cached{{Path::XInputCompatibility, 0}, {}, true};
    cached.sampledAtMilliseconds = 100;
    cached.state.buttons = XINPUT_GAMEPAD_A;
    ControllerActivitySample other{{Path::DualSenseHid, 1}, {}, false};
    const auto read = [&](ControllerSource source) {
        if (source == cached.source) return cached;
        if (source.path == Path::DualSenseHid) return other;
        return ControllerActivitySample{source};
    };
    const auto frame = [&](std::uint64_t now) {
        const auto sample = selection.Poll(read, now);
        return tracker.Update(sample.connected, sample.state, now);
    };
    Check(frame(105).pressedButtons == XINPUT_GAMEPAD_A, "XInput-only menu entry delivers A");
    cached.state = {}; cached.sampledAtMilliseconds = 110;
    Check(frame(120).releasedButtons == XINPUT_GAMEPAD_A, "XInput-only release is delivered once");
    auto next = frame(135);
    Check(next.connected && next.pressedButtons == 0 && next.releasedButtons == 0,
        "a cached neutral sample after release keeps the controller connected");
    // A stale active mirror must also preserve connectivity without replaying
    // any button, trigger or navigation input while waiting for a fresh read.
    cached.state.buttons = XINPUT_GAMEPAD_A;
    cached.state.leftTrigger = 255; cached.state.leftThumbX = 32767;
    cached.sampledAtMilliseconds = 120;
    next = frame(150);
    Check(next.connected && next.state.buttons == 0 && next.state.leftTrigger == 0 &&
        next.state.leftThumbX == 0 && next.pressedButtons == 0 && next.leftTriggerPressed == 0 &&
        next.stickNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::None,
        "a rejected cached gesture is connected neutral input, not a disconnect");
    other.connected = true; other.state.buttons = XINPUT_GAMEPAD_B;
    next = frame(155);
    Check(next.pressedButtons == XINPUT_GAMEPAD_B, "stale cache does not block fresh input from another controller");
    other.state = {}; (void)frame(160); other.connected = false;
    cached.sampledAtMilliseconds = 170; cached.state = {}; cached.state.buttons = XINPUT_GAMEPAD_A;
    Check(frame(175).pressedButtons == XINPUT_GAMEPAD_A, "a fresh XInput press remains immediate after the boundary");
    cached.connected = false;
    next = frame(180);
    Check(!next.connected && next.releasedButtons == XINPUT_GAMEPAD_A, "real reader disconnect still releases the held button");
    Check(!frame(195).connected, "expired or absent readers remain disconnected");
}

void ControllerGlyphsFollowActivityNotBackend() {
    using namespace widgetrail::platform;
    using Family = WidgetRailOverlayPlatformControllerFamily;
    Check(ControllerFamilyFromHardware(0x054C, 0x0CE6) == Family::PlayStation &&
        ControllerFamilyFromHardware(0x054C, 0x0DF2) == Family::PlayStation,
        "GameInput DualSense and DualSense Edge identify as PlayStation");
    Check(ControllerFamilyFromHardware(0x045E, 0x028E) == Family::Xbox,
        "Xbox identity remains Xbox regardless of other connected devices");
    ControllerGlyphSelection glyphs;
    Check(glyphs.Observe(Family::Xbox, false) == Family::Unknown,
        "idle startup readings do not choose controller hints");
    Check(glyphs.Observe(Family::PlayStation, true) == Family::PlayStation,
        "accepted DualSense activity selects PlayStation glyphs even on GameInput");
    Check(glyphs.Observe(Family::Xbox, false) == Family::PlayStation,
        "idle Xbox readings cannot replace last-input glyphs");
    Check(glyphs.Observe(Family::Unknown, false) == Family::PlayStation,
        "disconnect and hidden reads preserve last-input glyphs");
    Check(glyphs.Observe(Family::Xbox, true) == Family::Xbox,
        "accepted Xbox activity switches glyphs immediately");
    ControllerActivitySelection selection;
    WidgetRailOverlayPlatformRawControllerState state{};
    state.rightThumbX = 100;
    Check(glyphs.Observe(Family::PlayStation, selection.HasActivity(state)) == Family::Xbox,
        "DualSense stick drift cannot change Xbox glyphs");
    state.rightThumbX = 20'000;
    Check(glyphs.Observe(Family::PlayStation, selection.HasActivity(state)) == Family::PlayStation,
        "right stick activity changes hints without a button press");
}

void ControllerActivityThresholdsAndRepeats() {
    using namespace widgetrail::platform;
    using Path = widgetrail::input::ControllerReadPath;
    ControllerActivitySelection selection;
    WidgetRailOverlayPlatformRawControllerState state{};
    state.leftThumbX = 7'849; state.rightThumbY = -8'000; state.leftTrigger = 29;
    Check(!selection.HasActivity(state), "stick drift and subthreshold triggers do not claim input");
    state.rightThumbY = -8'001;
    Check(selection.HasActivity(state), "right stick scrolling can claim input without buttons");
    selection.SetOptions({12'000, 4'000, 30});
    state = {}; state.leftThumbX = 11'000;
    Check(!selection.HasActivity(state), "left deadzone is independently configurable");
    state.rightThumbX = 4'001;
    Check(selection.HasActivity(state), "right deadzone is independently configurable");
    state = {}; state.leftThumbY = -32'768;
    Check(selection.HasActivity(state), "negative full-scale axes do not overflow");
    state = {}; state.rightTrigger = 30;
    Check(selection.HasActivity(state), "trigger threshold matches trigger action detection");

    ControllerFrameTracker tracker;
    tracker.Prime(true, {}, 0);
    state = {}; state.leftThumbX = 20'000;
    const auto read = [&](ControllerSource source) {
        if (source.path == Path::GameInputVisibleLease)
            return ControllerActivitySample{{source.path, 100}, state, true};
        return ControllerActivitySample{source};
    };
    auto sample = selection.Poll(read);
    auto frame = tracker.Update(sample.connected, sample.state, 15);
    Check(frame.stickNavigation.direction == WidgetRailOverlayPlatformNavigationDirection::Right,
        "selected stick starts navigation immediately");
    sample = selection.Poll(read);
    frame = tracker.Update(sample.connected, sample.state, 400);
    Check(frame.stickNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::Repeated &&
        frame.stickNavigation.direction == WidgetRailOverlayPlatformNavigationDirection::Right,
        "owner selection preserves stick repeat cadence");
    state = {};
    sample = selection.Poll(read);
    frame = tracker.Update(sample.connected, sample.state, 800);
    Check(frame.stickNavigation.direction == WidgetRailOverlayPlatformNavigationDirection::None,
        "neutral release retires stick repeats");
}

void QueuedNavigationCannotRepeatAfterRenderingStall() {
    using Direction = WidgetRailOverlayPlatformNavigationDirection;
    using Phase = WidgetRailOverlayPlatformNavigationPhase;
    widgetrail::platform::ControllerFrameTracker tracker;
    tracker.Prime(true, {}, 0);
    WidgetRailOverlayPlatformRawControllerState tilted;
    tilted.leftThumbX = 20'000;
    auto frame = tracker.Update(true, tilted, 10, false);
    Check(frame.stickNavigation.direction == Direction::Right &&
              frame.stickNavigation.phase == Phase::Pressed,
          "queued flick keeps its initial direction edge");
    tilted.leftThumbX = 21'000;
    frame = tracker.Update(true, tilted, 507, false);
    Check(frame.stickNavigation.direction == Direction::None,
          "497 ms rendering delay cannot turn queued tilt into a hold repeat");
    frame = tracker.Update(true, {}, 507, false);
    Check(frame.stickNavigation.direction == Direction::None,
          "queued neutral retires the flick without another move");
    frame = tracker.Update(true, {}, 508);
    Check(frame.stickNavigation.direction == Direction::None,
          "current neutral remains quiet after backlog drain");
    frame = tracker.Update(true, tilted, 520, false);
    Check(frame.stickNavigation.phase == Phase::Pressed &&
              frame.stickNavigation.direction == Direction::Right,
          "a fresh flick after release still navigates");
    frame = tracker.Update(true, tilted, 1'000, false);
    Check(frame.stickNavigation.direction == Direction::None,
          "backlog drain does not advance the held-repeat deadline");
    frame = tracker.Update(true, tilted, 1'000);
    Check(frame.stickNavigation.direction == Direction::Right &&
              frame.stickNavigation.phase == Phase::Repeated,
          "current physically held stick can repeat after history drains");
    Check(tracker.Update(true, tilted, 1'124).stickNavigation.direction == Direction::None &&
              tracker.Update(true, tilted, 1'125).stickNavigation.phase == Phase::Repeated,
          "held stick retains its ordinary 125 ms repeat cadence");
    tracker.Reset();
    tracker.Prime(true, {}, 0);
    WidgetRailOverlayPlatformRawControllerState button;
    button.buttons = XINPUT_GAMEPAD_DPAD_RIGHT | XINPUT_GAMEPAD_A;
    frame = tracker.Update(true, button, 10, false);
    Check(frame.pressedButtons == button.buttons && frame.dpadNavigation.direction == Direction::Right,
          "queued button and D-pad presses are preserved");
    frame = tracker.Update(true, button, 507, false);
    Check(frame.pressedButtons == 0 && frame.dpadNavigation.direction == Direction::None,
          "queued held D-pad cannot synthesize a repeat");
    frame = tracker.Update(true, {}, 507, false);
    Check(frame.releasedButtons == button.buttons,
          "queued short button and D-pad releases are preserved");
    tracker.Prime(true, tilted, 1'500);
    frame = tracker.Update(true, tilted, 1'501);
    Check(frame.stickNavigation.direction == Direction::None,
          "reopening with a held stick still requires its primed repeat delay");
}

void BackgroundWindowPublicationPreservesControllerEdges() {
    using namespace widgetrail::platform;
    ControllerFrameTracker tracker;
    tracker.Prime(true, {}, 0);
    WidgetRailOverlayPlatformRawControllerState pressed;
    pressed.buttons = XINPUT_GAMEPAD_A | XINPUT_GAMEPAD_DPAD_RIGHT;
    pressed.leftThumbX = 20000;
    tracker.ApplyWindowStateTransition(true, false, true, false);
    auto frame = tracker.Update(true, pressed, 15);
    Check(frame.pressedButtons == pressed.buttons && !frame.primed &&
        frame.dpadNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::Pressed &&
        frame.stickNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::Pressed,
        "unchanged background visibility preserves A, D-pad and stick press edges");
    tracker.ApplyWindowStateTransition(true, false, true, false);
    frame = tracker.Update(true, pressed, 400);
    Check(frame.pressedButtons == 0 &&
        frame.dpadNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::Repeated &&
        frame.stickNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::Repeated,
        "unchanged background visibility preserves held navigation cadence without another A");
    tracker.ApplyWindowStateTransition(true, false, true, false);
    frame = tracker.Update(true, {}, 420);
    Check(frame.releasedButtons == pressed.buttons && frame.dpadNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::None,
        "unchanged background visibility preserves release and stops repeating");
    tracker.ApplyWindowStateTransition(true, true, true, false);
    frame = tracker.Update(true, pressed, 430);
    Check(frame.primed && frame.pressedButtons == 0 && frame.dpadNavigation.phase == WidgetRailOverlayPlatformNavigationPhase::None,
        "real focus loss still primes held controls instead of creating a phantom activation");
    tracker.ApplyWindowStateTransition(true, false, true, false);
    frame = tracker.Update(true, {}, 450);
    Check(!frame.primed && frame.releasedButtons == pressed.buttons,
        "background polling resumes after one focus-loss priming sample");
    tracker.ApplyWindowStateTransition(true, false, false, false);
    Check(!tracker.primed(), "hide retires input history even when already unfocused");
    tracker.ApplyWindowStateTransition(false, false, true, false);
    frame = tracker.Update(true, pressed, 500);
    Check(frame.primed && !frame.pressedButtons, "reopen primes a held opening button");
}

} // namespace

int main(int argc, char** argv) {
    const bool hardware = argc == 2 && std::string_view(argv[1]) == "--hardware";
    if (argc != 1 && !hardware) return EXIT_FAILURE;
    BackgroundWindowPublicationPreservesControllerEdges();
    ControllerActivitySelectionKeepsHoldsAndReleases();
    CachedBackendCannotReplayAReleasedPress();
    CachedReleasePreservesConnectionWithoutReplayingInput();
    ControllerActivityThresholdsAndRepeats();
    ControllerGlyphsFollowActivityNotBackend();
    QueuedNavigationCannotRepeatAfterRenderingStall();
    Check(WidgetRailOverlayPlatformGetAbiVersion() ==
              WRAIL_OVERLAY_PLATFORM_ABI_VERSION,
          "the exported ABI reports the version compiled into the caller");
    const HMODULE importedModule =
        GetModuleHandleW(L"OverlayPlatformInterop.dll");
    Check(importedModule != nullptr &&
              GetProcAddress(importedModule,
                  "WidgetRailOverlayPlatformGetAbiVersion") != nullptr,
          "the focused executable imports the built public DLL ABI");
    Check(GetProcAddress(importedModule, "WidgetRailOverlayPlatformControllerPrerequisites") != nullptr &&
          GetProcAddress(importedModule, "WidgetRailOverlayPlatformControllerControlState") != nullptr &&
          GetProcAddress(importedModule, "WidgetRailOverlayPlatformSetControllerSuspended") != nullptr &&
          GetProcAddress(importedModule, "WidgetRailOverlayPlatformControllerSwitch") != nullptr &&
          GetProcAddress(importedModule, "WidgetRailOverlayPlatformSelectedControllerKey") != nullptr &&
          GetProcAddress(importedModule, "WidgetRailOverlayPlatformSetExclusiveControlOutput") != nullptr &&
          GetProcAddress(importedModule, "WidgetRailOverlayPlatformSetExclusiveControl") != nullptr,
          "controller settings operations are exported by the production DLL");
    Check(GetProcAddress(importedModule, "WidgetRailOverlayPlatformSetGameplayMap") &&
          WidgetRailOverlayPlatformSetGameplayMap(nullptr, nullptr, 0) == WidgetRailOverlayPlatformStatus::InvalidArgument,
          "gameplay mapping requires a valid owner");
    Check(WidgetRailOverlayPlatformSetControllerSuspended(nullptr, 1) == WidgetRailOverlayPlatformStatus::InvalidArgument,
          "power notifications reject invalid controller owners");
    Check(WidgetRailOverlayPlatformControllerControlState(nullptr) == 0 &&
          WidgetRailOverlayPlatformSetExclusiveControlOutput(nullptr, 3) == WidgetRailOverlayPlatformStatus::InvalidArgument &&
          WidgetRailOverlayPlatformSetExclusiveControl(nullptr, 1) == WidgetRailOverlayPlatformStatus::InvalidArgument,
          "controller settings reject missing owner without driver mutation");
    std::uint16_t nativeButtons = 0xFFFF;
    Check(GetProcAddress(importedModule, "WidgetRailOverlayPlatformNativeShortcutButtons") != nullptr &&
          WidgetRailOverlayPlatformNativeShortcutButtons(nullptr, &nativeButtons) == WidgetRailOverlayPlatformNativeShortcutSource::Unavailable &&
          nativeButtons == 0 && WidgetRailOverlayPlatformNativeShortcutButtons(nullptr, nullptr) == WidgetRailOverlayPlatformNativeShortcutSource::Unavailable,
          "native shortcuts are exported and invalid reads clear output safely");
    Check(sizeof(WidgetRailOverlayPlatformControllerFrame) == 84 &&
              offsetof(WidgetRailOverlayPlatformControllerFrame, state) == 20 &&
              offsetof(
                  WidgetRailOverlayPlatformControllerFrame,
                  stickNavigation) == 60 &&
              offsetof(
                  WidgetRailOverlayPlatformControllerFrame,
                  remainingFrames) == 76 &&
              sizeof(WidgetRailOverlayPlatformCreateOptions) == 32,
          "the managed-facing version-2 layouts match the fixed-width contract");

    WidgetRailOverlayPlatformCreateOptions invalidOptions;
    invalidOptions.abiVersion = WRAIL_OVERLAY_PLATFORM_ABI_VERSION + 1;
    WidgetRailOverlayPlatformHandle* invalidHandle{};
    Check(WidgetRailOverlayPlatformCreate(&invalidOptions, &invalidHandle) ==
              WidgetRailOverlayPlatformStatus::InvalidVersion &&
              invalidHandle == nullptr,
          "a mismatched caller version is rejected before native ownership starts");

    widgetrail::platform::GuideToggleDebouncer guide;
    Check(guide.Accept(1'000),
          "the first Guide edge is admitted by the shared native policy");
    Check(!guide.Accept(1'149),
          "a duplicate Guide source inside the debounce window cannot double toggle");
    Check(guide.Accept(1'150),
          "a later Guide edge is admitted through the same shared policy");

    using GuideSource = WidgetRailOverlayPlatformGuideSource;
    // Replay the double toggles in the user's trace; one opening must remain
    // open when the asynchronous fallback reports that same press later.
    for (const auto delay : {172ULL, 188ULL, 499ULL}) {
        for (const bool legacyFirst : {false, true}) {
            guide.Reset();
            const auto first = legacyFirst ? GuideSource::LegacyCompatibility : GuideSource::GameInput;
            const auto other = legacyFirst ? GuideSource::GameInput : GuideSource::LegacyCompatibility;
            Check(guide.Accept(1000, first), "first Guide source opens once");
            Check(!guide.Accept(1000 + delay, other), "delayed alternate source cannot close the opening");
            Check(guide.Accept(1000 + delay + 1, first), "rejected duplicate does not postpone a fresh same-source press");
        }
    }
    guide.Reset();
    Check(guide.Accept(1000, GuideSource::GameInput) && guide.Accept(1150, GuideSource::GameInput),
        "rapid GameInput-only presses retain the existing 150 ms threshold");
    guide.Reset();
    Check(guide.Accept(1000, GuideSource::LegacyCompatibility) && guide.Accept(1150, GuideSource::LegacyCompatibility),
        "legacy-only controllers retain rapid opening and closing");
    guide.Reset();
    Check(guide.Accept(1000, GuideSource::GameInput) && guide.Accept(1500, GuideSource::LegacyCompatibility),
        "fallback remains available after the bounded cross-source window");
    guide.Reset();
    Check(guide.Accept(1000, GuideSource::GameInput) && guide.Accept(1150, GuideSource::DualSenseHid),
        "independent HID sources do not inherit the compatibility delay");
    guide.Reset();
    bool replayVisible = false;
    for (std::uint64_t cycle = 0; cycle < 20; ++cycle) {
        const auto time = 1000 + cycle * 1000;
        if (guide.Accept(time, GuideSource::GameInput)) replayVisible = !replayVisible;
        if (guide.Accept(time + 188, GuideSource::LegacyCompatibility)) replayVisible = !replayVisible;
        Check(replayVisible, "replayed opening remains visible after delayed duplicate");
        if (guide.Accept(time + 500, GuideSource::GameInput)) replayVisible = !replayVisible;
        Check(!replayVisible, "next deliberate Guide press closes the replayed overlay");
    }

    widgetrail::platform::ControllerFrameTracker tracker;
    WidgetRailOverlayPlatformRawControllerState state;
    auto frame = tracker.Update(true, state, 0);
    Check(frame.primed && frame.pressedButtons == 0,
          "the first connected sample establishes a neutral baseline");

    state.buttons = XINPUT_GAMEPAD_DPAD_RIGHT;
    frame = tracker.Update(true, state, 10);
    Check(frame.pressedButtons == XINPUT_GAMEPAD_DPAD_RIGHT &&
              frame.dpadNavigation.direction ==
                  WidgetRailOverlayPlatformNavigationDirection::Right &&
              frame.dpadNavigation.phase ==
                  WidgetRailOverlayPlatformNavigationPhase::Pressed,
          "a D-pad edge produces one pressed navigation event");
    frame = tracker.Update(true, state, 369);
    Check(frame.dpadNavigation.direction ==
              WidgetRailOverlayPlatformNavigationDirection::None,
          "held navigation waits for the bounded initial repeat");
    frame = tracker.Update(true, state, 370);
    Check(frame.dpadNavigation.direction ==
              WidgetRailOverlayPlatformNavigationDirection::Right &&
              frame.dpadNavigation.phase ==
                  WidgetRailOverlayPlatformNavigationPhase::Repeated,
          "held navigation repeats on the production cadence");

    frame = tracker.Update(false, {}, 400);
    Check(!frame.connected &&
              frame.releasedButtons == XINPUT_GAMEPAD_DPAD_RIGHT &&
              frame.dpadNavigation.direction ==
                  WidgetRailOverlayPlatformNavigationDirection::None,
          "device loss releases held buttons and clears repeat direction");

    tracker.Reset();
    state = {};
    state.buttons = XINPUT_GAMEPAD_A;
    frame = tracker.Update(true, state, 500);
    Check(frame.primed && frame.pressedButtons == 0,
          "visibility or focus reset primes a held reconnect sample without activation");
    state.buttons = 0;
    frame = tracker.Update(true, state, 510);
    Check(frame.releasedButtons == XINPUT_GAMEPAD_A,
          "the primed held button must become neutral before another press");
    state.buttons = XINPUT_GAMEPAD_A;
    frame = tracker.Update(true, state, 520);
    Check(frame.pressedButtons == XINPUT_GAMEPAD_A,
          "a post-neutral press is admitted after reconnect");

    state = {};
    state.leftTrigger = 31;
    frame = tracker.Update(true, state, 530);
    Check(frame.leftTriggerPressed,
          "trigger threshold crossing is emitted once by the native boundary");
    frame = tracker.Update(true, state, 540);
    Check(!frame.leftTriggerPressed,
          "a held trigger does not repeat as another press");
    state.leftTrigger = 0;
    frame = tracker.Update(true, state, 550);
    Check(frame.leftTriggerReleased,
          "trigger release is retained for pressed-interaction cleanup");

    tracker.Reset();
    state = {};
    tracker.Prime(true, state, 600);
    state.buttons = XINPUT_GAMEPAD_BACK | XINPUT_GAMEPAD_START;
    frame = tracker.Update(true, state, 610);
    Check(frame.recoveryChordPressed,
          "the recovery chord has one rising-edge owner");
    frame = tracker.Update(true, state, 620);
    Check(!frame.recoveryChordPressed,
          "the held recovery chord cannot retrigger");

    state.buttons = XINPUT_GAMEPAD_START;
    frame = tracker.Update(true, state, 630);
    Check(frame.releasedButtons == XINPUT_GAMEPAD_BACK && !frame.pressedButtons,
          "releasing View from the opening chord does not synthesize a Menu press");
    state.buttons = XINPUT_GAMEPAD_X;
    frame = tracker.Update(true, state, 640);
    Check(frame.pressedButtons == 0x4000 && frame.releasedButtons == 0x0010,
          "Menu up and X down survive the same frame as independent edges");
    state.buttons = XINPUT_GAMEPAD_START;
    frame = tracker.Update(true, state, 650);
    Check(frame.pressedButtons == 0x0010 && frame.releasedButtons == 0x4000 && !frame.recoveryChordPressed,
          "X up and Menu down cannot reopen X or trigger the recovery chord");
    state.buttons = 0;
    (void)tracker.Update(true, state, 660);
    state.buttons = XINPUT_GAMEPAD_START | XINPUT_GAMEPAD_X;
    frame = tracker.Update(true, state, 670);
    Check(frame.pressedButtons == 0x4010 && !frame.recoveryChordPressed,
          "Menu and X pressed together retain both edges without becoming View plus Menu");
    frame = tracker.Update(true, state, 680);
    Check(!frame.pressedButtons && !frame.releasedButtons,
          "holding Menu and X does not retrigger either context menu");

    WidgetRailOverlayPlatformPlacementInput placementInput;
    placementInput.workLeft = -1'920;
    placementInput.workTop = 0;
    placementInput.workRight = 0;
    placementInput.workBottom = 1'080;
    placementInput.dpi = 144;
    placementInput.desiredWidthDip = 1'180.0F;
    placementInput.desiredHeightDip = 700.0F;
    WidgetRailOverlayPlatformPlacement placement;
    std::uint32_t hasPlacement = WRAIL_OVERLAY_PLATFORM_FALSE;
    Check(WidgetRailOverlayPlatformComputePlacement(
              &placementInput, &placement, &hasPlacement) ==
              WidgetRailOverlayPlatformStatus::Ok &&
              hasPlacement != WRAIL_OVERLAY_PLATFORM_FALSE,
          "the versioned placement entrypoint resolves a valid PMv2 work area");
    Check(placement.x >= placementInput.workLeft &&
              placement.y >= placementInput.workTop &&
              placement.x + placement.width <= placementInput.workRight &&
              placement.y + placement.height <= placementInput.workBottom,
          "resolved placement is contained by a negative-origin monitor work area");

    CallbackProbe callbackProbe;
    WidgetRailOverlayPlatformCreateOptions options;
    options.callbackContext = &callbackProbe;
    options.eventAvailable = OnEventAvailable;
    options.diagnostic = OnDiagnostic;
    WidgetRailOverlayPlatformHandle* handle{};
    Check(WidgetRailOverlayPlatformCreate(&options, &handle) ==
              WidgetRailOverlayPlatformStatus::Ok &&
              handle != nullptr,
          "a version-matched caller creates one opaque platform owner");
    Check(WidgetRailOverlayPlatformSetOwnedWindows(handle, 10, 20) ==
              WidgetRailOverlayPlatformStatus::Ok &&
              WidgetRailOverlayPlatformObserveForegroundTarget(
                  handle, 10, WRAIL_OVERLAY_PLATFORM_TRUE) ==
                  WRAIL_OVERLAY_PLATFORM_FALSE &&
              WidgetRailOverlayPlatformObserveForegroundTarget(
                  handle, 30, WRAIL_OVERLAY_PLATFORM_TRUE) ==
                  WRAIL_OVERLAY_PLATFORM_TRUE &&
              WidgetRailOverlayPlatformRememberedForegroundTarget(handle) == 30,
          "foreground targeting rejects owned windows and remembers one external target");
    Check(WidgetRailOverlayPlatformResolveForegroundTarget(
              handle, 10, WRAIL_OVERLAY_PLATFORM_TRUE) == 30 &&
              WidgetRailOverlayPlatformResolveForegroundTarget(
                  handle, 10, WRAIL_OVERLAY_PLATFORM_FALSE) == 10,
          "target resolution uses valid remembered authority and bounded fallback");

    if (!hardware) {
        WidgetRailOverlayPlatformControllerFrame unread;
        Check(WidgetRailOverlayPlatformReadController(handle, WRAIL_OVERLAY_PLATFORM_FALSE, 1'000, &unread) ==
                  WidgetRailOverlayPlatformStatus::NotInitialized,
              "controller reads stay closed before explicit hardware initialization");
        WidgetRailOverlayPlatformDestroy(handle);
        std::cout << "OverlayPlatformInteropTests synthetic contracts passed (" << checks << " checks)\n";
        return EXIT_SUCCESS;
    }
    Check(WidgetRailOverlayPlatformInitialize(handle) ==
              WidgetRailOverlayPlatformStatus::Ok,
          "native initialization remains usable with GameInput or its existing fallback");
    std::uint16_t invalidMap[16]{};
    Check(WidgetRailOverlayPlatformSetGameplayMap(handle, nullptr, 16) == WidgetRailOverlayPlatformStatus::InvalidArgument &&
          WidgetRailOverlayPlatformSetGameplayMap(handle, invalidMap, 15) == WidgetRailOverlayPlatformStatus::InvalidArgument &&
          WidgetRailOverlayPlatformSetGameplayMap(handle, invalidMap, 16) == WidgetRailOverlayPlatformStatus::InvalidArgument &&
          WidgetRailOverlayPlatformSetGameplayMap(handle, nullptr, 0) == WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable,
          "malformed and inactive profile submissions are rejected");
    Check(callbackProbe.diagnosticSignals.load(std::memory_order_acquire) > 0,
          "the imported DLL invokes the registered diagnostic callback");

    Check(WidgetRailOverlayPlatformSetWindowState(
              handle,
              WRAIL_OVERLAY_PLATFORM_TRUE,
              WRAIL_OVERLAY_PLATFORM_TRUE) == WidgetRailOverlayPlatformStatus::Ok &&
              callbackProbe.eventSignals.load(std::memory_order_acquire) >= 2,
          "visibility and focus changes signal the registered event callback");
    WidgetRailOverlayPlatformControllerFrame visibleFrame;
    Check(WidgetRailOverlayPlatformReadController(
              handle,
              WRAIL_OVERLAY_PLATFORM_TRUE,
              1'000,
              &visibleFrame) == WidgetRailOverlayPlatformStatus::Ok &&
              visibleFrame.readPath != WidgetRailOverlayPlatformReadPath::None,
          "a visible platform lease owns a controller read path");

    // Exercise the actual exported setter and its private tracker without
    // requiring any device state. primed is observable even with no controller.
    Check(WidgetRailOverlayPlatformSetWindowState(handle, 1, 0) == WidgetRailOverlayPlatformStatus::Ok,
        "enter visible background state through the DLL ABI");
    WidgetRailOverlayPlatformControllerFrame backgroundPrime;
    Check(WidgetRailOverlayPlatformReadController(handle, 0, 1001, &backgroundPrime) == WidgetRailOverlayPlatformStatus::Ok && backgroundPrime.primed,
        "actual focus-loss setter primes exactly the first background read");
    for (std::uint64_t tick = 1002; tick < 1006; ++tick) {
        Check(WidgetRailOverlayPlatformSetWindowState(handle, 1, 0) == WidgetRailOverlayPlatformStatus::Ok,
            "repeat unchanged background state through production setter");
        WidgetRailOverlayPlatformControllerFrame backgroundFrame;
        Check(WidgetRailOverlayPlatformReadController(handle, 0, tick, &backgroundFrame) == WidgetRailOverlayPlatformStatus::Ok && !backgroundFrame.primed,
            "repeated background state must not re-prime the production input tracker");
    }

    Check(WidgetRailOverlayPlatformSetWindowState(
              handle,
              WRAIL_OVERLAY_PLATFORM_FALSE,
              WRAIL_OVERLAY_PLATFORM_FALSE) == WidgetRailOverlayPlatformStatus::Ok,
          "close-animation begin retires the visible platform lease immediately");
    WidgetRailOverlayPlatformControllerFrame closingFrame;
    Check(WidgetRailOverlayPlatformReadController(
              handle,
              WRAIL_OVERLAY_PLATFORM_FALSE,
              1'010,
              &closingFrame) == WidgetRailOverlayPlatformStatus::Ok &&
              closingFrame.readPath == WidgetRailOverlayPlatformReadPath::None,
          "controller ownership is dormant during the closing interval");

    Check(WidgetRailOverlayPlatformSetWindowState(
              handle,
              WRAIL_OVERLAY_PLATFORM_TRUE,
              WRAIL_OVERLAY_PLATFORM_TRUE) == WidgetRailOverlayPlatformStatus::Ok,
          "rapid reopen restores the platform lease while the HWND is still visible");
    WidgetRailOverlayPlatformControllerFrame reopenedFrame;
    Check(WidgetRailOverlayPlatformReadController(
              handle,
              WRAIL_OVERLAY_PLATFORM_TRUE,
              1'011,
              &reopenedFrame) == WidgetRailOverlayPlatformStatus::Ok &&
              reopenedFrame.readPath != WidgetRailOverlayPlatformReadPath::None,
          "rapid reopen returns controller read ownership on the next deterministic sample");

    WidgetRailOverlayPlatformEvent event;
    std::uint32_t hasEvent = WRAIL_OVERLAY_PLATFORM_FALSE;
    Check(WidgetRailOverlayPlatformDrainEvent(handle, 1'020, &event, &hasEvent) ==
              WidgetRailOverlayPlatformStatus::Ok &&
              hasEvent == WRAIL_OVERLAY_PLATFORM_TRUE,
          "the callback signal corresponds to a drainable public-ABI event");

    Check(WidgetRailOverlayPlatformSetWindowState(
              handle,
              WRAIL_OVERLAY_PLATFORM_FALSE,
              WRAIL_OVERLAY_PLATFORM_FALSE) == WidgetRailOverlayPlatformStatus::Ok,
          "the callback-race fixture starts from a closed visible lease");

    {
        std::scoped_lock lock(callbackProbe.holdMutex);
        callbackProbe.holdNextEvent = true;
        callbackProbe.heldEventEntered = false;
        callbackProbe.releaseHeldEvent = false;
    }
    std::atomic_uint32_t producerStatus{
        static_cast<std::uint32_t>(WidgetRailOverlayPlatformStatus::InvalidArgument)};
    std::thread producer([&] {
        producerStatus.store(
            static_cast<std::uint32_t>(WidgetRailOverlayPlatformSetWindowState(
                handle,
                WRAIL_OVERLAY_PLATFORM_TRUE,
                WRAIL_OVERLAY_PLATFORM_TRUE)),
            std::memory_order_release);
    });
    {
        std::unique_lock lock(callbackProbe.holdMutex);
        Check(callbackProbe.holdChanged.wait_for(
                  lock,
                  std::chrono::seconds(2),
                  [&callbackProbe] {
                      return callbackProbe.heldEventEntered;
                  }),
              "the built DLL enters and holds a registered callback");
    }

    std::thread shutdown([&] {
        WidgetRailOverlayPlatformShutdown(handle);
        callbackProbe.shutdownReturned.store(true, std::memory_order_release);
    });
    bool callbackAdmissionClosed = false;
    const auto closeDeadline =
        std::chrono::steady_clock::now() + std::chrono::seconds(2);
    while (std::chrono::steady_clock::now() < closeDeadline) {
        if (WidgetRailOverlayPlatformInitialize(handle) ==
            WidgetRailOverlayPlatformStatus::ShutDown) {
            callbackAdmissionClosed = true;
            break;
        }
        std::this_thread::yield();
    }
    Check(callbackAdmissionClosed &&
              !callbackProbe.shutdownReturned.load(std::memory_order_acquire),
          "shutdown atomically closes admission but waits for the held callback");

    std::atomic_bool secondShutdownReturned{};
    std::thread secondShutdown([&] {
        WidgetRailOverlayPlatformShutdown(handle);
        secondShutdownReturned.store(true, std::memory_order_release);
    });
    const auto signalsWhileHeld =
        callbackProbe.eventSignals.load(std::memory_order_acquire);
    Check(WidgetRailOverlayPlatformSetWindowState(
              handle,
              WRAIL_OVERLAY_PLATFORM_TRUE,
              WRAIL_OVERLAY_PLATFORM_TRUE) == WidgetRailOverlayPlatformStatus::ShutDown &&
              callbackProbe.eventSignals.load(std::memory_order_acquire) ==
                  signalsWhileHeld &&
              !secondShutdownReturned.load(std::memory_order_acquire),
          "closed admission rejects callbacks and concurrent shutdown waits for completion");

    {
        std::scoped_lock lock(callbackProbe.holdMutex);
        callbackProbe.releaseHeldEvent = true;
    }
    callbackProbe.holdChanged.notify_all();
    producer.join();
    shutdown.join();
    secondShutdown.join();
    Check(producerStatus.load(std::memory_order_acquire) ==
              static_cast<std::uint32_t>(WidgetRailOverlayPlatformStatus::Ok) &&
              callbackProbe.shutdownReturned.load(std::memory_order_acquire) &&
              secondShutdownReturned.load(std::memory_order_acquire),
          "the accounted callback leaves before both shutdown callers return");

    const auto eventSignalsAfterShutdown =
        callbackProbe.eventSignals.load(std::memory_order_acquire);
    const auto diagnosticSignalsAfterShutdown =
        callbackProbe.diagnosticSignals.load(std::memory_order_acquire);
    WidgetRailOverlayPlatformShutdown(handle);
    Check(WidgetRailOverlayPlatformInitialize(handle) ==
              WidgetRailOverlayPlatformStatus::ShutDown &&
              WidgetRailOverlayPlatformSetWindowState(
                  handle,
                  WRAIL_OVERLAY_PLATFORM_TRUE,
                  WRAIL_OVERLAY_PLATFORM_TRUE) ==
                  WidgetRailOverlayPlatformStatus::ShutDown &&
              WidgetRailOverlayPlatformDrainEvent(
                  handle, 1'030, &event, &hasEvent) ==
                  WidgetRailOverlayPlatformStatus::ShutDown &&
              callbackProbe.eventSignals.load(std::memory_order_acquire) ==
                  eventSignalsAfterShutdown &&
              callbackProbe.diagnosticSignals.load(std::memory_order_acquire) ==
                  diagnosticSignalsAfterShutdown &&
              callbackProbe.postShutdownSignals.load(
                  std::memory_order_acquire) == 0,
          "no callback is admitted or invoked after shutdown returns");
    WidgetRailOverlayPlatformDestroy(handle);
    Check(callbackProbe.eventSignals.load(std::memory_order_acquire) ==
              eventSignalsAfterShutdown &&
              callbackProbe.diagnosticSignals.load(std::memory_order_acquire) ==
                  diagnosticSignalsAfterShutdown &&
              callbackProbe.postShutdownSignals.load(
                  std::memory_order_acquire) == 0,
          "destroy after idempotent shutdown produces no callback or freed-context use");

    std::cout << "OverlayPlatformInteropTests passed (" << checks
              << " checks)\n";
    return EXIT_SUCCESS;
}
