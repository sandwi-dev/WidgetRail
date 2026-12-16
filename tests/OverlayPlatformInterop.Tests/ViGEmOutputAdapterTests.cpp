#include "../../src/OverlayPlatformInterop/ViGEmOutputAdapter.h"

#include <algorithm>
#include <cstdlib>
#include <iostream>
#include <string>
#include <vector>

namespace {

using namespace widgetrail::isolation;

int checks{};

void Check(const bool condition, const char* message) {
    ++checks;
    if (!condition) {
        std::cerr << "FAILED: " << message << '\n';
        std::exit(EXIT_FAILURE);
    }
}

struct FakeBackend {
    static constexpr std::uint32_t Success = 0x20000000;
    static constexpr std::uint32_t Failure = 0xE0000001;
    std::vector<std::string> calls;
    std::vector<GamepadState> reports;
    std::string failAt;
    int peerTargets{3};
    std::wstring targetIdentity{L"USB\\VID_045E&PID_028E\\01"};
    ViGEmFeedbackCallback feedback{};
    void* feedbackContext{};
};

thread_local FakeBackend* activeBackend{};
int clientToken{};
int targetToken{};
const auto kClient = static_cast<ViGEmClientHandle>(&clientToken);
const auto kTarget = static_cast<ViGEmTargetHandle>(&targetToken);

bool Fails(const char* operation) {
    return activeBackend && activeBackend->failAt == operation;
}

ViGEmClientHandle AllocateClient() noexcept {
    activeBackend->calls.emplace_back("allocate-client");
    return Fails("allocate-client") ? nullptr : kClient;
}
void FreeClient(ViGEmClientHandle client) noexcept {
    Check(client == kClient, "only the allocated client is freed");
    activeBackend->calls.emplace_back("free-client");
}
std::uint32_t Connect(ViGEmClientHandle client) noexcept {
    Check(client == kClient, "connect uses the allocated client");
    activeBackend->calls.emplace_back("connect");
    return Fails("connect") ? FakeBackend::Failure : FakeBackend::Success;
}
void Disconnect(ViGEmClientHandle client) noexcept {
    Check(client == kClient, "disconnect uses the allocated client");
    activeBackend->calls.emplace_back("disconnect");
}
ViGEmTargetHandle AllocateTarget() noexcept {
    activeBackend->calls.emplace_back("allocate-target");
    return Fails("allocate-target") ? nullptr : kTarget;
}
void FreeTarget(ViGEmTargetHandle target) noexcept {
    Check(target == kTarget, "only the allocated target is freed");
    activeBackend->calls.emplace_back("free-target");
}
std::uint32_t AddTarget(
    ViGEmClientHandle client,
    ViGEmTargetHandle target) noexcept {
    Check(client == kClient && target == kTarget,
          "add owns the exact allocated target");
    activeBackend->calls.emplace_back("add-target");
    return Fails("add-target") ? FakeBackend::Failure : FakeBackend::Success;
}
std::uint32_t RemoveTarget(
    ViGEmClientHandle client,
    ViGEmTargetHandle target) noexcept {
    Check(client == kClient && target == kTarget,
          "remove owns the exact allocated target");
    activeBackend->calls.emplace_back("remove-target");
    return Fails("remove-target") ? FakeBackend::Failure
                                   : FakeBackend::Success;
}
std::uint32_t Update(
    ViGEmClientHandle client,
    ViGEmTargetHandle target,
    const GamepadState& state) noexcept {
    Check(client == kClient && target == kTarget,
          "update owns the exact allocated target");
    activeBackend->calls.emplace_back("update");
    activeBackend->reports.push_back(state);
    return Fails("update") ? FakeBackend::Failure : FakeBackend::Success;
}
std::uint32_t RegisterFeedback(
    ViGEmClientHandle client, ViGEmTargetHandle target,
    ViGEmFeedbackCallback callback, void* context) noexcept {
    Check(client == kClient && target == kTarget && callback && context,
          "feedback registration owns the exact target");
    activeBackend->calls.emplace_back("register-feedback");
    activeBackend->feedback = callback;
    activeBackend->feedbackContext = context;
    return Fails("register-feedback")
        ? FakeBackend::Failure : FakeBackend::Success;
}
void UnregisterFeedback(ViGEmTargetHandle target) noexcept {
    Check(target == kTarget, "feedback unregisters only the exact target");
    activeBackend->calls.emplace_back("unregister-feedback");
    activeBackend->feedback = nullptr;
    activeBackend->feedbackContext = nullptr;
}

bool IdentifyTarget(ViGEmTargetHandle target, ControllerDeviceNodeIdentity& identity) noexcept {
    Check(target == kTarget, "identity comes from the owned target handle");
    identity = {};
    if (Fails("identify")) return false;
    std::copy(activeBackend->targetIdentity.begin(), activeBackend->targetIdentity.end(), identity.value.begin());
    identity.length = activeBackend->targetIdentity.size();
    return true;
}

ViGEmApi Api() {
    return {
        AllocateClient, FreeClient, Connect, Disconnect, AllocateTarget,
        FreeTarget, AddTarget, RemoveTarget, Update,
        RegisterFeedback, UnregisterFeedback, FakeBackend::Success, IdentifyTarget};
}

void OwnedIdentityIsLimitedToTheTargetLifetime() {
    FakeBackend backend;
    activeBackend = &backend;
    const auto api = Api();
    ViGEmOutputAdapter adapter(api);
    Check(!adapter.ownedDeviceInstance().valid(), "closed target has no asserted PnP identity");
    Check(adapter.Open() && adapter.ownedDeviceInstance().view() == backend.targetIdentity,
          "target metadata identifies the owned device independently of matching peer VID/PID");
    const auto oldIdentity = adapter.ownedDeviceInstance();
    adapter.RemoveOwnedTarget();
    Check(!adapter.ownedDeviceInstance().valid(), "removal invalidates owned identity immediately");
    backend.targetIdentity = L"USB\\VID_045E&PID_028E\\02";
    Check(adapter.Open() && adapter.ownedDeviceInstance().view() == backend.targetIdentity &&
              adapter.ownedDeviceInstance() != oldIdentity,
          "recreation refreshes identity despite identical vendor and product IDs");
    adapter.RemoveOwnedTarget();
    backend.failAt = "identify";
    Check(!adapter.Open() && !adapter.targetOwned() && !adapter.ownedDeviceInstance().valid() &&
              adapter.status() == ViGEmAdapterStatus::TargetIdentityUnavailable && backend.peerTargets == 3,
          "ambiguous output correlation fails closed and removes only the acquired target");
}

void RevalidateRetainedIdentity() {
    FakeBackend backend;
    activeBackend = &backend;
    const auto api = Api();
    ViGEmOutputAdapter adapter(api);
    Check(adapter.Open(), "reconnect fixture opens");
    const auto oldIdentity = adapter.ownedDeviceInstance();
    Check(adapter.RevalidateOwnedTarget() && backend.reports.size() == 2 && backend.reports.back() == GamepadState{},
          "same target receives a fresh neutral at reader reattachment");
    backend.targetIdentity += L"-other";
    Check(!adapter.RevalidateOwnedTarget() && backend.reports.size() == 2 &&
          adapter.ownedDeviceInstance() == oldIdentity && backend.peerTargets == 3,
          "a different device on the same slot cannot inherit report authority");
    Check(!adapter.Submit(GamepadState{0x1000}) && backend.reports.size() == 2,
          "target identity failure stops all forwarding until retirement");
    adapter.RemoveOwnedTarget();
    Check(!adapter.targetOwned() && !adapter.ownedDeviceInstance().valid() && backend.peerTargets == 3,
          "mismatch retirement releases only the acquired connection");
}

void ExactLifecycleAndReportMapping() {
    FakeBackend backend;
    activeBackend = &backend;
    const auto api = Api();
    unsigned wakes{};
    ViGEmOutputAdapter adapter(api);
    adapter.SetFeedbackSignal({[](void* value) noexcept { ++*static_cast<unsigned*>(value); }, &wakes});
    Check(adapter.Open() && adapter.status() == ViGEmAdapterStatus::Ready &&
              adapter.targetOwned() && backend.reports.size() == 1 &&
              backend.reports.front() == GamepadState{},
          "open creates one exact target and explicitly submits neutral");
    GamepadState report;
    report.buttons = 0xA001;
    report.leftTrigger = 17;
    report.rightTrigger = 231;
    report.leftThumbX = -12'345;
    report.leftThumbY = 23'456;
    report.rightThumbX = 31'000;
    report.rightThumbY = -30'000;
    Check(adapter.Submit(report) && backend.reports.size() == 2 &&
              backend.reports.back() == report,
          "every fixed report field reaches the exact target unchanged");
    backend.feedback(backend.feedbackContext, 255, 64);
    backend.feedback(backend.feedbackContext, 128, 32);
    Check(wakes == 2, "each rumble publication wakes the routing owner");
    ControllerRumbleState feedback;
    Check(adapter.TakeLatestFeedback(feedback) &&
              feedback.lowFrequency == 128.0F / 255.0F &&
              feedback.highFrequency == 32.0F / 255.0F &&
              !adapter.TakeLatestFeedback(feedback),
          "feedback is latest-wins and consumed once for the selected target");
    adapter.RemoveOwnedTarget();
    adapter.RemoveOwnedTarget();
    Check(adapter.status() == ViGEmAdapterStatus::Closed &&
              backend.calls == std::vector<std::string>{
            "allocate-client", "connect", "allocate-target", "add-target",
            "register-feedback", "update", "update", "unregister-feedback",
            "remove-target", "free-target",
            "disconnect", "free-client"} &&
              backend.peerTargets == 3,
          "normal and repeated teardown remove only one owned target once");
}

void FailuresCleanUpOnlyAcquiredOwnership() {
    for (const std::string failure : {
             "allocate-client", "connect", "allocate-target", "add-target"}) {
        FakeBackend backend;
        backend.failAt = failure;
        activeBackend = &backend;
        const auto api = Api();
        ViGEmOutputAdapter adapter(api);
        Check(!adapter.Open() && !adapter.targetOwned() &&
                  backend.peerTargets == 3,
              "partial open failure preserves peer targets");
    }

    FakeBackend neutralFailure;
    neutralFailure.failAt = "update";
    activeBackend = &neutralFailure;
    const auto neutralApi = Api();
    ViGEmOutputAdapter neutralAdapter(neutralApi);
    Check(!neutralAdapter.Open() &&
              neutralAdapter.status() ==
                  ViGEmAdapterStatus::InitialNeutralFailed &&
              !neutralAdapter.targetOwned() &&
              std::count(
                  neutralFailure.calls.begin(), neutralFailure.calls.end(),
                  "remove-target") == 1 &&
              neutralFailure.peerTargets == 3,
          "failed initial neutral retires the exact target and retains diagnostics");
}

void UpdateAndRemovalFailuresRemainBounded() {
    FakeBackend backend;
    activeBackend = &backend;
    const auto api = Api();
    ViGEmOutputAdapter adapter(api);
    Check(adapter.Open(), "failure test opens exact target");
    backend.failAt = "update";
    Check(!adapter.Submit(GamepadState{}) &&
              adapter.status() == ViGEmAdapterStatus::UpdateFailed,
          "update failure is terminal for further submissions");
    backend.failAt = "remove-target";
    adapter.RemoveOwnedTarget();
    adapter.RemoveOwnedTarget();
    Check(adapter.status() == ViGEmAdapterStatus::RemoveTargetFailed &&
              std::count(
                  backend.calls.begin(), backend.calls.end(),
                  "remove-target") == 1 &&
              backend.peerTargets == 3,
          "remove failure closes the client once without broad cleanup");
}

} // namespace

int main() {
    ExactLifecycleAndReportMapping();
    OwnedIdentityIsLimitedToTheTargetLifetime();
    RevalidateRetainedIdentity();
    FailuresCleanUpOnlyAcquiredOwnership();
    UpdateAndRemovalFailuresRemainBounded();
    std::cout << "ViGEmOutputAdapterTests passed (" << checks << " checks)\n";
    return 0;
}
