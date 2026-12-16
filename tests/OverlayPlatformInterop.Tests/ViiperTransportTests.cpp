// Exercise the production process/job/memory boundary with a driver-free Go
// reader. The only binary next to this fixture is the hash-pinned test peer.
#include "ViiperOutput.h"
#include <windows.h>
#include <algorithm>
#include <chrono>
#include <iostream>
#include <stdexcept>
#include <thread>

using namespace widgetrail::isolation;

namespace widgetrail::isolation {
bool substituted{};
bool retiring{};
bool TestViiperDeviceGone(const ControllerDeviceNodeIdentity& identity) noexcept {
    return !retiring && identity.valid();
}
bool ResolveUsbIpOwnedTarget(const std::uint32_t port, ControllerDeviceNodeIdentity& identity) noexcept {
    if (port != 2 && port != 3) return false;
    const std::wstring_view id = port == 2 ? L"USB\\VID_045E&PID_028E\\TEST" : L"USB\\VID_054C&PID_0CE6\\TEST";
    std::copy(id.begin(), id.end(), identity.value.begin());
    identity.length = id.size();
    if (substituted) identity.value[identity.length - 1] = L'2';
    return true;
}
}

namespace {
void Check(bool result, const char* detail) {
    if (!result) throw std::runtime_error(detail);
}
struct Signal final {
    HANDLE event{CreateEventW(nullptr, FALSE, FALSE, nullptr)};
    ~Signal() { if (event) CloseHandle(event); }
};

void RoundTrip(std::uint32_t kind) {
    Signal signal;
    auto out = MakeViiperOutput(kind, {}, signal.event);
    Check(out->OpenOwnedTarget() && out->OwnedDeviceInstance().valid(), "helper did not start");
    Check(out->SubmitNeutral(), "initial neutral timed out");
    for (unsigned cycle = 0; cycle < 5000; ++cycle) {
        Check(out->Submit(GamepadState{0x1000}) && out->Submit({}), "submit pair");
        Check(WaitForSingleObject(signal.event, 1000) == WAIT_OBJECT_0, "missing report or feedback wake");
        ControllerRumbleState motors{};
        Check(out->TakeLatestFeedback(motors) && motors.lowFrequency == 0.2f && motors.highFrequency == 0.4f &&
            !out->TakeLatestFeedback(motors), "rumble must arrive exactly once with correct strength");
        if (cycle % 50 == 49)
            Check(out->RevalidateOwnedTarget() && out->Healthy(), "failed fresh neutral at simulated handoff");
    }
    substituted = true;
    Check(!out->RevalidateOwnedTarget() && !out->Healthy() && !out->Submit(GamepadState{0x1000}),
          "same model with a different identity inherited a slot");
    substituted = false;
    out->RemoveOwnedTarget();
    Check(!out->Healthy() && !out->OwnedDeviceInstance().valid() && !out->Submit({}) && !out->OpenOwnedTarget(),
          "retired target reused");
    std::cout << "kind=" << kind << " 10000 ordered reports, 5000 feedback wakes and 100 neutral barriers passed\n";
}
void Failures() {
    Signal signal;
    SetEnvironmentVariableW(L"WRAIL_TEST_USB_READER", L"mismatch");
    auto wrong = MakeViiperOutput(2, {}, signal.event);
    Check(!wrong->OpenOwnedTarget() && !wrong->Healthy() && !wrong->OwnedDeviceInstance().valid(),
          "wrong device type was accepted");
    SetEnvironmentVariableW(L"WRAIL_TEST_USB_READER", L"exit");
    auto lost = MakeViiperOutput(2, {}, signal.event);
    Check(lost->OpenOwnedTarget() && lost->Submit({}), "crash fixture failed to start");
    const auto until = GetTickCount64() + 1500;
    while (lost->Healthy() && GetTickCount64() < until) Sleep(10);
    Check(!lost->Healthy() && !lost->Submit({}), "closed transport accepted input");
    retiring = true;
    lost->RemoveOwnedTarget();
    Check(ViiperRetirementPending(), "helper exit must not imply PnP removal");
    auto tooSoon = MakeViiperOutput(3, {}, signal.event);
    Check(!tooSoon->OpenOwnedTarget(), "new target admitted before old device disappeared");
    retiring = false;
    Check(!ViiperRetirementPending(), "confirmed device removal did not clear pending state");
    SetEnvironmentVariableW(L"WRAIL_TEST_USB_READER", L"stall-after-neutral");
    auto stale = MakeViiperOutput(2, {}, signal.event);
    Check(stale->OpenOwnedTarget() && stale->SubmitNeutral() && stale->Healthy(), "stale reader fixture failed to start");
    Check(!stale->RevalidateOwnedTarget(), "last session's neutral cannot stand in for a fresh acknowledgement");
    stale->RemoveOwnedTarget();
    SetEnvironmentVariableW(L"WRAIL_TEST_USB_READER", L"stalled");
    auto stalled = MakeViiperOutput(3, {}, signal.event);
    Check(stalled->OpenOwnedTarget(), "stall fixture failed to start");
    for (unsigned i = 0; i < 64; ++i)
        Check(stalled->Submit(GamepadState{static_cast<std::uint16_t>(i)}), "early queue overflow");
    Check(!stalled->Submit(GamepadState{64}) && !stalled->SubmitNeutral(), "full queue reported a successful neutral");
    Sleep(130);
    Check(!stalled->Healthy(), "stalled helper was not detected");
    auto start = GetTickCount64();
    stalled->RemoveOwnedTarget();
    Check(GetTickCount64() - start < 1500, "stalled helper blocked teardown");
    SetEnvironmentVariableW(L"WRAIL_TEST_USB_READER", L"cancel");
    std::stop_source cancel;
    auto pending = MakeViiperOutput(2, cancel.get_token(), signal.event);
    std::jthread stop([&] { Sleep(100); cancel.request_stop(); });
    start = GetTickCount64();
    Check(!pending->OpenOwnedTarget() && !pending->Healthy() && GetTickCount64() - start < 1500,
          "stop during startup did not retire the helper");
    SetEnvironmentVariableW(L"WRAIL_TEST_USB_READER", nullptr);
}
}

int main() {
    try {
        SetEnvironmentVariableW(L"WRAIL_TEST_USB_READER", nullptr);
        // Windows retains process-wide resources when BCrypt and process
        // creation first run. Warm once, then require no per-session growth.
        RoundTrip(2);
        DWORD baseline{}, after{};
        Check(GetProcessHandleCount(GetCurrentProcess(), &baseline), "handle count unavailable");
        for (unsigned round = 0; round < 3; ++round) {
            RoundTrip(2);
            RoundTrip(3);
            Failures();
            Check(GetProcessHandleCount(GetCurrentProcess(), &after) && after == baseline,
                "native handle count changed across helper lifetimes");
        }
        std::cout << "Handles after warmup=" << baseline << " after failures=" << after << '\n';
        std::cout << "Wrong target, crash, pressure, stall, cancellation, bounded handle count passed\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
