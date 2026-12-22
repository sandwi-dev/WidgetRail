#include "../../src/OverlayPlatformInterop/ControllerIsolationHostSession.h"
#include "../../src/OverlayPlatformInterop/LocalControllerPolicy.h"
#include "../../src/OverlayPlatformInterop/GameInputQueryRuntime.h"
#include "../../src/OverlayPlatformInterop/DualSenseConnectionProbe.h"
#include "../../src/OverlayPlatformInterop/DualSenseHidReader.h"
#include "../../src/OverlayPlatformInterop/ControllerDesktopOutput.h"
#include <atomic>
#include <chrono>
#include <fstream>
#include <iostream>
#include <thread>
#include <mutex>
#include <stdexcept>
#include <functional>

using namespace widgetrail::isolation;
namespace widgetrail::isolation {
// Native discovery is never reached by the injected production owner in this suite.
std::unique_ptr<SelectedControllerSource> CreateGameInputSelectedControllerReader() noexcept { std::abort(); }
std::unique_ptr<SelectedControllerSource> CreateDualSenseSelectedControllerReader() noexcept { std::abort(); }
SelectedControllerDiscoveryStatus DiscoverCurrentPhysicalController(std::uint64_t, SelectedControllerDescriptor&, const ControllerDeviceNodeIdentity*, const SelectedControllerEnrollment*, const ControllerKey*, const ControllerSearchExclusion*) noexcept { std::abort(); }
bool DiscoverSelectedControllerHideTargets(const ControllerDeviceNodeIdentity&, std::set<std::wstring>&) noexcept { std::abort(); }
}
namespace {
int checks{};
void Check(bool value, const char* name) {
    ++checks;
    if (!value) throw std::runtime_error(name);
}
struct Effects final : LocalPolicyEffects {
    HidHideSnapshot state{{L"other-app"}, {}, false, false};
    int writes{};
    bool failHide{}, failRestore{}, throwHide{};
    std::function<void()> duringRestore;
    bool Read(HidHideSnapshot& result, std::uint32_t&) override { result = state; return true; }
    bool Apply(const HidHideSnapshot& expected, const HidHideSnapshot& desired,
               HidHideSnapshot& observed, std::uint32_t& error) override {
        if (expected != state) { error = ERROR_REVISION_MISMATCH; return false; }
        ++writes;
        if (duringRestore && !desired.applicationPaths.contains(L"reader")) duringRestore();
        if (failRestore && !desired.active) { error = ERROR_ACCESS_DENIED; return false; }
        if ((failHide || throwHide) && desired.active) {
            state.applicationPaths = desired.applicationPaths;
            observed = state;
            if (throwHide) throw std::runtime_error("policy apply failure");
            error = ERROR_ACCESS_DENIED; return false;
        }
        state = desired; observed = state; return true;
    }
};
struct Source final : SelectedControllerSource {
    std::mutex mutex;
    ControllerIsolationReaderIngress* ingress{};
    GamepadState state{};
    bool connected{true};
    std::uint64_t timestamp{100};
    std::atomic_bool blockSample{}, sampleEntered{};
    bool selectedGuide{};
    bool HasDeviceGuide() const noexcept override { return selectedGuide; }
    std::atomic_int prepared{}, stopped{};
    SelectedControllerPrepareStatus Prepare(
        const SelectedControllerEnrollment& enrollment,
        ControllerIsolationReaderIngress& value,
        SelectedControllerEnrollment& preparedEnrollment) noexcept override {
        std::scoped_lock lock(mutex);
        ++prepared;
        ingress = &value;
        preparedEnrollment = enrollment;
        return SelectedControllerPrepareStatus::Ready;
    }
    bool SampleCurrent(SelectedControllerCurrent& value) noexcept override {
        sampleEntered = true;
        while (blockSample) std::this_thread::yield();
        std::scoped_lock lock(mutex);
        value = {timestamp, GetTickCount64(), state, connected}; return connected;
    }
    bool Publish(ControllerReaderEventKind kind, GamepadState value = {}, ULONGLONG lag = 0) {
        std::scoped_lock lock(mutex); state = value; ++timestamp;
        if (kind == ControllerReaderEventKind::Disconnected) connected = false;
        return ingress && ingress->Publish(kind, timestamp, GetTickCount64() - lag, value,
            kind != ControllerReaderEventKind::Disconnected);
    }
    void PauseNextProducer() { ingress->PauseNextProducerForTest(); }
    bool ProducerPaused() { return ingress->ProducerPausedForTest(); }
    void ReleaseProducer() { ingress->ReleaseProducerForTest(); }
    void Stop() noexcept override {
        std::scoped_lock lock(mutex);
        // Failure and destructor can both request idempotent cleanup. Count
        // only actual transitions from a prepared reader to a retired one.
        if (ingress) ++stopped;
        ingress = nullptr;
    }
};
struct Output final : ControllerIsolationOutput {
    std::mutex mutex;
    GamepadState last{};
    int reports{};
    std::atomic_int chords{}, nonNeutral{};
    std::atomic_int removals{};
    std::atomic_int opens{};
    bool failOpen{};
    ControllerWakeSignal wake;
    bool SetFeedbackSignal(ControllerWakeSignal signal) noexcept override { wake = signal; return true; }
    std::atomic_bool healthy{true}, sameTarget{true};
    std::atomic_int validations{};
    bool RevalidateOwnedTarget() noexcept override { ++validations; return healthy && sameTarget; }
    bool Healthy() const noexcept override { return healthy.load(); }
    bool OpenOwnedTarget() noexcept override { ++opens; return !failOpen; }
    bool Submit(const GamepadState& value) noexcept override {
        std::scoped_lock lock(mutex);
        if ((value.buttons & 0x30) == 0x30) ++chords;
        last = value;
        if (value != GamepadState{}) ++nonNeutral;
        ++reports;
        return true;
    }
    std::weak_ptr<widgetrail::platform::GameInputQueryCache> queries;
    bool queriesReleasedBeforeRemoval{};
    void RemoveOwnedTarget() noexcept override {
        queriesReleasedBeforeRemoval = queries.expired();
        ++removals;
    }
    bool Is(GamepadState value) { std::scoped_lock lock(mutex); return last == value; }
};
struct CompatibilityGuide final {
    std::atomic_uint8_t pending{};
    std::atomic_int polls{};
    static std::uint8_t Poll(void* context) noexcept {
        auto& self = *static_cast<CompatibilityGuide*>(context);
        ++self.polls;
        return self.pending.exchange(0);
    }
};
template<class Predicate> bool Until(Predicate predicate) {
    const auto start = GetTickCount64();
    do { if (predicate()) return true; Sleep(1); } while (GetTickCount64() - start < 1500);
    return false;
}
ControllerIsolationHostSession::TestDependencies Dependencies(
    const std::filesystem::path& path, Effects& effects, Source* source, Output& output,
    CompatibilityGuide* guide = nullptr) {
    ControllerIsolationHostSession::TestDependencies value;
    value.effects = &effects; value.source = source; value.output = &output; value.journalPath = path;
    if (guide) {
        value.pollGuideCompatibility = CompatibilityGuide::Poll;
        value.guideCompatibilityContext = guide;
    }
    auto& enrollment = value.descriptor.enrollment;
    enrollment.enrollmentToken = 1; enrollment.deviceId[0] = 1; enrollment.deviceRootId[0] = 2;
    enrollment.containerId[0] = 3; enrollment.normalizedPnpPathDigest[0] = 4;
    enrollment.vendorId = 0x045e; enrollment.productId = 1; enrollment.deviceFamily = 1;
    enrollment.connected = true; enrollment.gamepadSupported = true;
    const std::wstring identity = L"selected-device";
    std::copy(identity.begin(), identity.end(), value.descriptor.deviceInstanceId.value.begin());
    value.descriptor.deviceInstanceId.length = identity.size();
    return value;
}
void Put(const std::filesystem::path& path, const std::string& text) {
    std::ofstream file(path, std::ios::binary | std::ios::trunc); file << text; file.close();
}
void ParserAndRecovery(const std::filesystem::path& root) {
    const auto path = root / L"local-session.v1";
    Effects effects; const auto before = effects.state;
    const auto plan = PlanHidHideApply(before, L"reader", {L"selected"});
    LocalPolicyRecord saved; std::wstring diagnostic;
    Check(SaveLocalPolicy(path, plan.plan->journal, saved, diagnostic), "save production local journal");
    LocalPolicyRecord loaded; bool found{};
    Check(LoadLocalPolicy(path, loaded, found, diagnostic) && found && loaded.encoded == saved.encoded,
        "production parser round trip");
    const std::string valid = saved.encoded;
    const auto start = valid.find("generation=");
    const auto generation = valid.substr(start, valid.find('\n',start) + 1 - start);
    auto legacy = valid;
    legacy.erase(start, generation.size());
    Put(path, legacy);
    Check(LoadLocalPolicy(path, loaded, found, diagnostic) && found && loaded.generation.empty() &&
          loaded.encoded == legacy, "old journals remain recoverable on startup");
    Put(path, valid + generation);
    Check(!LoadLocalPolicy(path, loaded, found, diagnostic), "duplicate generation rejected");
    Put(path, legacy + "generation=6100\n");
    Check(!LoadLocalPolicy(path, loaded, found, diagnostic), "invalid generation rejected");
    for (const auto& bad : {std::string("unknown-schema\n"), valid + "activated=1\n", valid.substr(0, valid.size()-1),
                            std::string(128 * 1024 + 1, 'a'), std::string("WidgetRailControllerIsolationLocal=1\n")}) {
        Put(path, bad); diagnostic.clear();
        Check(!LoadLocalPolicy(path, loaded, found, diagnostic) && !diagnostic.empty(), "malformed duplicate oversized or incomplete record rejected with diagnostic");
    }
    Put(path, valid + "owned-app=6100\n");
    effects.state = plan.plan->desired;
    Check(!RestoreLocalPolicy(path, saved, effects, diagnostic) && effects.writes == 0 && std::filesystem::exists(path),
        "replaced journal retained without policy write");
    Put(path, valid);
    effects.state.applicationPaths.erase(L"other-app");
    Check(!RestoreLocalPolicy(path, saved, effects, diagnostic) && effects.writes == 0 && std::filesystem::exists(path),
        "foreign policy removal retained");
    effects.state = plan.plan->desired;
    effects.state.applicationPaths.insert(L"new-other-app");
    bool replacementBlocked{};
    effects.duringRestore = [&] {
        HANDLE replacement = CreateFileW(path.c_str(), GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        replacementBlocked = replacement == INVALID_HANDLE_VALUE && GetLastError() == ERROR_SHARING_VIOLATION;
        if (replacement != INVALID_HANDLE_VALUE) CloseHandle(replacement);
    };
    Check(RestoreLocalPolicy(path, saved, effects, diagnostic) && !std::filesystem::exists(path) &&
          effects.state.applicationPaths.contains(L"new-other-app") && !effects.state.applicationPaths.contains(L"reader"),
        "exact journal removed after only owned policy restore");
    Check(replacementBlocked, "journal cannot be replaced during policy restoration");
    Check(RecoverLocalControllerPolicy(path, effects, diagnostic) && effects.writes == 1,
        "recovery only never begins fresh hiding");
    LocalOwnerLease owner;
    Check(owner.Acquire(diagnostic, 0), "first lifecycle owner acquired");
    bool secondAccepted = true;
    std::thread second([&] { LocalOwnerLease other; std::wstring error; secondAccepted = other.Acquire(error, 20); });
    second.join(); Check(!secondAccepted, "actual mutex excludes concurrent owner");
}
void SetupCleanup(const std::filesystem::path& root) {
    for (int failure = 0; failure < 5; ++failure) {
        const auto path = root / (L"failure-" + std::to_wstring(failure)) / L"local-session.v1";
        Effects effects; const auto before = effects.state; Source source; Output output;
        effects.failHide = failure == 1; effects.throwHide = failure == 2;
        output.failOpen = failure == 4;
        auto dependency = Dependencies(path, effects, failure == 0 ? nullptr : &source, output);
        dependency.throwAfterApply = failure == 3;
        ControllerIsolationHostSession owner(dependency); std::wstring error;
        Check(!owner.Start(true, error) && !error.empty(), "actual owner returns explicit setup failure");
        Check(!owner.TakeActivation(), "failed setup cannot report activation");
        owner.Stop();
        Check(effects.state == before && !std::filesystem::exists(path), "allocation partial-apply or exception restores owned policy through production cleanup");
    }
    const auto path = root / L"restore-failure" / L"local-session.v1";
    Effects effects; effects.failRestore = true; Output output;
    ControllerIsolationHostSession owner(Dependencies(path, effects, nullptr, output));
    std::wstring error; Check(!owner.Start(true, error), "allocation failure fixture"); owner.Stop();
    ControllerIsolationHostReading reading; (void)owner.Poll(reading, error);
    Check(owner.active() && reading.progress == LocalControllerProgress::Fault &&
          error.find(L"allocation") != std::wstring::npos && error.find(L"recovery") != std::wstring::npos && std::filesystem::exists(path),
        "restore failure retains record and original fault");
}
void OwnerTransitions(const std::filesystem::path& root) {
    Effects effects; Source source; Output output; CompatibilityGuide compatibilityGuide;
    ControllerIsolationHostSession owner(Dependencies(
        root / L"owner" / L"local-session.v1", effects, &source, output,
        &compatibilityGuide));
    auto platformQueries = widgetrail::platform::RetainGameInputQueries();
    output.queries = platformQueries;
    std::wstring error; Check(owner.Start(true, error), "actual routing thread starts");
    Check(Until([&] { return compatibilityGuide.polls > 0; }),
        "routing thread owns physical XInput Guide polling");
    compatibilityGuide.pending = 1;
    std::uint64_t compatibilityEvent{};
    Check(Until([&] {
        return owner.PollGuide(compatibilityEvent, error) && compatibilityEvent != 0;
    }), "physical XInput Guide rising edge reaches the bounded local queue");
    Sleep(75);
    compatibilityEvent = 0;
    (void)owner.PollGuide(compatibilityEvent, error);
    Check(compatibilityEvent == 0,
        "physical XInput Guide edge is delivered once");
    {
        Effects otherEffects; Source otherSource; Output otherOutput;
        ControllerIsolationHostSession second(Dependencies(root / L"owner" / L"local-session.v1", otherEffects, &otherSource, otherOutput));
        Check(!second.Start(true, error) && !error.empty() && otherEffects.writes == 0,
            "second actual owner cannot restore or replace active policy");
        second.Stop();
    }
    GamepadState chord{}; chord.buttons = 0x30;
    std::uint16_t buttons{};
    Check(source.Publish(ControllerReaderEventKind::Reading, chord) &&
        Until([&] { return owner.NativeShortcutButtons(buttons) && buttons == chord.buttons; }),
        "isolated GameInput exposes View + Menu through the selected reader");
    GamepadState down{}; down.buttons = 0x1000;
    Check(source.Publish(ControllerReaderEventKind::Reading, down) && Until([&] { return output.Is(down); }),
        "playing progresses without UI polling or rendering");
    Check(owner.TakeActivation(), "successful initial startup reported");
    Check(owner.PrepareOverlay(error) && output.Is({}), "actual enter neutral before admission");
    Check(!owner.TakeActivation(), "overlay interaction does not repeat activation");
    source.Publish(ControllerReaderEventKind::Reading, {});
    source.Publish(ControllerReaderEventKind::Reading, down);
    source.Publish(ControllerReaderEventKind::Reading, {});
    source.Publish(ControllerReaderEventKind::GuidePressed);
    source.Publish(ControllerReaderEventKind::GuideReleased);
    bool sawPress{}, sawRelease{}, queuedPress{}, queuedRelease{}; unsigned guides{};
    Check(Until([&] {
        ControllerIsolationHostReading value; (void)owner.Poll(value, error);
        if (value.state == down) sawPress = true;
        if (sawPress && value.state == GamepadState{}) sawRelease = true;
        if (value.queuedInput && value.state == down) queuedPress = true;
        if (queuedPress && value.queuedInput && value.state == GamepadState{}) queuedRelease = true;
        std::uint64_t event{};
        if (owner.PollGuide(event, error) && event) {
            Check(((event >> 63) != 0) == (guides == 1), "Guide edges retain press/release order");
            ++guides;
        }
        return sawPress && sawRelease && queuedPress && queuedRelease && guides == 2;
    }), "actual owner delivers short tap and Guide edges once");
    Check(queuedPress && queuedRelease, "actual owner marks preserved press/release as history");
    ControllerIsolationHostReading current;
    Check(Until([&] { (void)owner.Poll(current, error); return !current.queuedInput; }) &&
              current.remainingInputStates == 0 && current.state == GamepadState{},
          "drained history reconciles current neutral without resurrecting old input");
    std::uint64_t guide{}; (void)owner.PollGuide(guide, error); Check(!guide, "Guide drained once");
    source.Publish(ControllerReaderEventKind::Reading, down);
    owner.CloseOverlay();
    Check(Until([&] { ControllerIsolationHostReading value; (void)owner.Poll(value, error); return value.progress == LocalControllerProgress::AwaitingNeutral; }), "held close awaits neutral");
    Check(owner.PrepareOverlay(error) && output.Is({}), "reopen while held recontains");
    source.sampleEntered = false; source.blockSample = true; owner.CloseOverlay();
    Check(Until([&] { return source.sampleEntered.load(); }), "owner paused at actual close sample");
    Check(!owner.PrepareOverlay(error) && !error.empty(), "actual paused owner open times out and cancels its generation");
    owner.CloseOverlay(); source.blockSample = false;
    Check(Until([&] { ControllerIsolationHostReading value; (void)owner.Poll(value, error); return value.progress == LocalControllerProgress::AwaitingNeutral; }), "hide cancels stale desired reopen");
    source.Publish(ControllerReaderEventKind::Reading, {});
    Check(Until([&] { ControllerIsolationHostReading value; (void)owner.Poll(value, error); return value.progress == LocalControllerProgress::Playing; }),
        "timeout and hide cannot apply stale enter after neutral");
    source.Publish(ControllerReaderEventKind::Disconnected);
    Check(Until([&] { ControllerIsolationHostReading value; (void)owner.Poll(value, error); return value.progress == LocalControllerProgress::WaitingForController; }) && owner.active(),
        "selected-controller loss stays configured without legacy fallback");
    platformQueries.reset();
    Check(!output.queries.expired(), "controller worker did not retain its query runtime through reconnect");
    owner.Stop(); Check(output.removals == 1 && source.stopped > 0, "actual owner shutdown retires source and exact target once");
    Check(output.queriesReleasedBeforeRemoval, "virtual unplug raced the final query lease");
}

void HeldKeyboardInputAcrossStall(const std::filesystem::path& root) {
    using Event = ControllerReaderEventKind;
    Effects effects; Source source; Output output;
    ControllerIsolationHostSession owner(Dependencies(root / L"held-keyboard" / L"local-session.v1",
        effects, &source, output));
    std::wstring error;
    Check(owner.Start(true, error, nullptr, nullptr, true) &&
          owner.progress() == LocalControllerProgress::Contained,
          "keyboard starts with virtual output contained");
    owner.SetViewMenuShortcut(true);
    const GamepadState select{0x1000}, chord{0x30};
    Check(source.Publish(Event::Reading, select), "keyboard A button seen");
    ControllerIsolationHostReading frame;
    Check(Until([&] { return owner.Poll(frame, error) && frame.state == select; }) &&
          output.nonNeutral == 0, "controller A visible only to the keyboard");
    Check(source.Publish(Event::GuidePressed, {}, 200) &&
          source.Publish(Event::Reading, chord, 200), "delayed Guide and chord");
    Check(Until([&] { return owner.Poll(frame, error) && frame.rebaseInput; }) &&
          !frame.queuedInput && frame.state == GamepadState{}, "stall rebases overlay to a neutral sample");
    std::uint64_t guide{};
    bool consumed{};
    Check(owner.PollGuide(guide, error) && !guide && !owner.PollViewMenuShortcut(consumed),
          "no synthetic Guide or chord across an expired interval");
    Check(source.Publish(Event::Reading, select) && source.Publish(Event::Reading, {}) &&
          source.Publish(Event::Reading, select) && source.Publish(Event::Reading, {}),
          "hold until neutral then tap a fresh letter");
    int presses{};
    Check(Until([&] {
        if (!owner.Poll(frame, error) || !frame.queuedInput) return false;
        if (frame.state == select) ++presses;
        return frame.state == GamepadState{} && frame.remainingInputStates == 0;
    }) && presses == 1 && output.nonNeutral == 0, "only fresh A gets delivered once, game never receives a button");
    Check(source.Publish(Event::Reading, select), "hold A across keyboard exit");
    owner.CloseOverlay();
    Check(Until([&] { return owner.progress() == LocalControllerProgress::AwaitingNeutral; }) &&
          source.Publish(Event::Reading, {}) &&
          Until([&] { return owner.progress() == LocalControllerProgress::Playing; }) &&
          output.nonNeutral == 0 && output.opens == 1 && output.removals == 0,
          "keyboard exit consumes the held A, retains one virtual pad");
    Check(source.Publish(Event::Reading, select) && Until([&] { return output.Is(select); }),
          "game receives a fresh A after keyboard exit");
    owner.Stop();
}

void VisibleStartupAndHeldDisconnect(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    const auto path = root / L"visible-start" / L"local-session.v1";
    ControllerIsolationHostSession owner(Dependencies(path, effects, &source, output));
    std::wstring error;
    Check(owner.Start(true, error, nullptr, nullptr, true) && owner.progress() == LocalControllerProgress::Contained,
          "enable from visible overlay starts contained");
    GamepadState held{}; held.buttons = 0x1000;
    Check(source.Publish(ControllerReaderEventKind::Reading, held), "visible startup accepts physical input");
    Sleep(20);
    Check(output.Is({}), "visible startup never forwards held controls to game");
    owner.Stop();
    Check(output.removals == 1 && !effects.state.active && !std::filesystem::exists(path), "visible disable cleans owned policy");

    Effects heldEffects; Source heldSource; Output heldOutput;
    heldSource.state = held;
    ControllerIsolationHostSession pending(Dependencies(root / L"held-disconnect" / L"local-session.v1", heldEffects, &heldSource, heldOutput));
    Check(pending.Start(true, error) && pending.progress() == LocalControllerProgress::AwaitingNeutral,
          "held initial input starts cancellable neutral wait");
    Check(heldSource.Publish(ControllerReaderEventKind::Disconnected), "disconnect callback arrives during initial neutral wait");
    Check(Until([&] { return pending.progress() == LocalControllerProgress::WaitingForController; }),
          "disconnect during neutral wait returns to discovery");
    pending.Stop();
    Check(heldOutput.opens == 0 && !heldEffects.state.active, "disable during discovery restores access without a target");

    Effects racedEffects; Source racedSource; Output racedOutput;
    racedSource.connected = false;
    ControllerIsolationHostSession raced(Dependencies(root / L"discovery-race" / L"local-session.v1", racedEffects, &racedSource, racedOutput));
    Check(raced.Start(true, error) && raced.progress() == LocalControllerProgress::WaitingForController,
          "disconnect between discovery and first reading returns to waiting");
    const auto deadline = GetTickCount64() + 4500;
    while (raced.progress() != LocalControllerProgress::Fault && GetTickCount64() < deadline) Sleep(10);
    raced.Stop();
    bool verified{};
    Check(raced.TakeFailure(verified, error) && verified && racedSource.prepared == 8 && racedSource.stopped == 8,
          "repeated ready-but-unreadable device pauses after bounded retries and restores input");
    Check(racedOutput.opens == 0 && !racedEffects.state.active, "discovery race leaves no output or hidden device");
}

struct ProbeReader final {
    bool started{true}, readingArrived{}, fresh{true}, connected{true};
    int starts{}, waits{}, samples{}, stops{};
    std::uint32_t waitBudget{};
    SelectedControllerEnrollment requested{};
    bool Start(const SelectedControllerEnrollment* enrollment) noexcept {
        ++starts; requested = *enrollment; return started;
    }
    bool WaitForReading(std::uint32_t milliseconds) noexcept {
        ++waits; waitBudget = milliseconds; return readingArrived;
    }
    bool Sample(SelectedControllerCurrent& value) noexcept {
        ++samples; value.connected = connected; return fresh;
    }
    void Stop() noexcept { ++stops; }
};

void DualSenseDiscoveryRequiresLiveInput() {
    SelectedControllerEnrollment enrollment{}; enrollment.enrollmentToken = 42;
    ProbeReader reader;
    Check(!ProbeDualSenseConnection(reader, enrollment, 250) && reader.waits == 1 &&
        reader.waitBudget == 250 && reader.samples == 0 && reader.stops == 1,
        "remembered DualSense without reports is rejected after a bounded wait and its probe closes");
    reader = {}; reader.readingArrived = true; reader.fresh = false;
    Check(!ProbeDualSenseConnection(reader, enrollment, 250) && reader.stops == 1,
        "report that became stale before admission cannot select a DualSense");
    reader = {}; reader.readingArrived = true; reader.connected = false;
    Check(!ProbeDualSenseConnection(reader, enrollment, 250) && reader.stops == 1,
        "disconnect between notification and sample cannot select a DualSense");
    reader = {}; reader.started = false;
    Check(!ProbeDualSenseConnection(reader, enrollment, 250) && reader.waits == 0 && reader.stops == 1,
        "failed probe startup leaves no retained reader");
    reader = {}; reader.readingArrived = true;
    Check(ProbeDualSenseConnection(reader, enrollment, 125) && reader.requested.enrollmentToken == 42 &&
        reader.waitBudget == 125 && reader.stops == 1,
        "fresh report proves the exact candidate and closes before isolation starts");
}

void DualSenseLossWaitsForOriginal(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    auto dependencies = Dependencies(root / L"native-disconnect" / L"local-session.v1", effects, &source, output);
    struct Discovery {
        std::atomic_bool nativeLive{true};
        Source* source{};
        SelectedControllerDescriptor native, other;
        static SelectedControllerDiscoveryStatus Read(void* context, SelectedControllerDescriptor& result) noexcept {
            auto& self = *static_cast<Discovery*>(context);
            // Native metadata remains present when the radio powers off.
            ProbeReader probe; probe.readingArrived = self.nativeLive.load();
            result = ProbeDualSenseConnection(probe, self.native.enrollment, 250) ? self.native : self.other;
            std::scoped_lock lock(self.source->mutex);
            self.source->connected = true; self.source->state = {}; ++self.source->timestamp;
            return SelectedControllerDiscoveryStatus::Ready;
        }
    } discovery;
    discovery.source = &source;
    discovery.other = dependencies.descriptor;
    discovery.native = dependencies.descriptor;
    discovery.native.enrollment.deviceFamily = NativeDualSenseFamily;
    discovery.native.enrollment.vendorId = 0x054C;
    discovery.native.enrollment.productId = 0x0CE6;
    discovery.native.enrollment.deviceId[0] = 9;
    discovery.native.deviceInstanceId = {};
    const std::wstring nativeId = L"native-dualsense";
    std::copy(nativeId.begin(), nativeId.end(), discovery.native.deviceInstanceId.value.begin());
    discovery.native.deviceInstanceId.length = nativeId.size();
    dependencies.discover = Discovery::Read; dependencies.discoveryContext = &discovery;
    ControllerIsolationHostSession owner(dependencies);
    std::wstring error;
    Check(owner.Start(true, error) && owner.PrepareOverlay(error), "live DualSense isolation starts contained");
    ControllerIsolationHostReading reading;
    Check(owner.Poll(reading, error) && reading.dualSense && output.Is({}),
        "the connected native controller owns input while gameplay remains neutral");
    discovery.nativeLive = false;
    Check(source.Publish(ControllerReaderEventKind::Disconnected), "native disconnect is delivered");
    Check(Until([&] { return owner.progress() == LocalControllerProgress::WaitingForController; }),
        "disconnect waits instead of giving the game another player's controller");
    Sleep(350);
    Check(owner.progress() == LocalControllerProgress::WaitingForController &&
        effects.writes == 1 && effects.state.deviceInstanceIds.contains(nativeId) &&
        !effects.state.deviceInstanceIds.contains(std::wstring(discovery.other.deviceInstanceId.view())),
        "a live neighbor cannot take over or cause the native rule to be released");
    discovery.nativeLive = true;
    Check(Until([&] {
        ControllerIsolationHostReading current;
        return owner.Poll(current, error) && current.dualSense && current.progress == LocalControllerProgress::Contained;
    }), "live DualSense recovers directly into the open overlay");
    Check(output.opens == 1 && output.removals == 0 && output.Is({}) && effects.writes == 1,
        "same neutral virtual controller and uninterrupted hiding across reconnect");
    owner.Stop();
    Check(output.removals == 1 && !effects.state.active && effects.state.deviceInstanceIds.empty(),
        "stopping after native handoff restores owned policy");
}

void AutomaticSelectionLifetime(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    struct Discovery {
        std::atomic_bool available{};
        std::atomic<SelectedControllerDiscoveryStatus> pendingStatus{SelectedControllerDiscoveryStatus::Unavailable};
        std::atomic_int calls{};
        SelectedControllerDescriptor descriptor;
        static SelectedControllerDiscoveryStatus Read(void* context, SelectedControllerDescriptor& result) noexcept {
            auto& self = *static_cast<Discovery*>(context); ++self.calls;
            if (!self.available.load()) return self.pendingStatus.load();
            result = self.descriptor; return SelectedControllerDiscoveryStatus::Ready;
        }
    } discovery;
    auto dependencies = Dependencies(root / L"automatic" / L"local-session.v1", effects, &source, output);
    discovery.descriptor = dependencies.descriptor;
    dependencies.discover = Discovery::Read; dependencies.discoveryContext = &discovery;
    ControllerIsolationHostSession owner(dependencies);
    std::wstring error;
    Check(owner.Start(true, error) && owner.progress() == LocalControllerProgress::WaitingForController && effects.writes == 0,
          "enabled without a controller waits without hiding devices");
    GamepadState held{}; held.buttons = 0x1000;
    { std::scoped_lock lock(source.mutex); source.state = held; }
    discovery.available = true;
    Check(Until([&] { return owner.progress() == LocalControllerProgress::AwaitingNeutral; }) && output.opens == 0,
          "newly connected held controller cannot create non-neutral output");
    Check(source.Publish(ControllerReaderEventKind::Reading, {}), "neutral replacement sample is admitted");
    Check(Until([&] { return owner.progress() == LocalControllerProgress::Playing; }) && output.opens == 1,
          "first controller becomes active after neutral");
    const auto selectedCalls = discovery.calls.load();
    discovery.available = false;
    Sleep(300);
    Check(discovery.calls == selectedCalls && owner.progress() == LocalControllerProgress::Playing,
          "unrelated catalogue changes do not interrupt the selected controller");
    Check(owner.PrepareOverlay(error), "automatic owner enters overlay before selected loss");
    Check(source.Publish(ControllerReaderEventKind::Disconnected), "selected loss is reported");
    Check(Until([&] { return owner.progress() == LocalControllerProgress::WaitingForController; }) &&
              output.opens == 1 && output.removals == 0 && output.Is({}),
          "selected loss retains one neutral virtual controller while waiting");
    for (const auto pending : {SelectedControllerDiscoveryStatus::UnknownIdentity,
                              SelectedControllerDiscoveryStatus::Ambiguous}) {
        discovery.pendingStatus = pending;
        const auto previousCalls = discovery.calls.load();
        Check(Until([&] { return discovery.calls >= previousCalls + 2; }) &&
                  owner.progress() == LocalControllerProgress::WaitingForController &&
                  output.opens == 1 && output.removals == 0 && output.Is({}) &&
                  effects.state.active && effects.writes == 1 && std::filesystem::exists(dependencies.journalPath) &&
                  effects.state.deviceInstanceIds.contains(L"selected-device"),
              "uncertain hotplug keeps existing hiding and neutral output without adopting a new device");
        ControllerIsolationHostReading waiting;
        Check(owner.Poll(waiting, error) &&
                  waiting.progress == LocalControllerProgress::WaitingForController,
              "uncertain rediscovery keeps input owner pollable instead of latching recovery");
    }
    discovery.descriptor.enrollment.enrollmentToken = 2;
    discovery.descriptor.enrollment.deviceId[0] = 2;
    // The transient GameInput device ID changes, while the PnP identity remains stable.
    { std::scoped_lock lock(source.mutex); source.connected = true; source.state = held; ++source.timestamp; }
    discovery.available = true;
    Check(Until([&] { return owner.progress() == LocalControllerProgress::AwaitingNeutral; }) && output.Is({}),
          "held replacement remains neutral before admission");
    Check(source.Publish(ControllerReaderEventKind::Reading, {}), "replacement neutral is published");
    Check(Until([&] { return owner.progress() == LocalControllerProgress::Contained; }) && output.opens == 1,
          "handoff preserves overlay containment and virtual identity");
    owner.Stop();
    Check(output.removals == 1 && !effects.state.active && effects.state.deviceInstanceIds.empty(),
          "disable retires the virtual device and restores exact owned policy");
}

void CompositeGamepadCleanup(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    effects.state.active = true;
    effects.state.deviceInstanceIds.insert(L"HID\\other-controller");
    const auto before = effects.state;
    const auto path = root / L"composite" / L"local-session.v1";
    auto dependencies = Dependencies(path, effects, &source, output);
    dependencies.additionalHideTargets.insert(L"HID\\selected-gamepad-alias");
    ControllerIsolationHostSession owner(dependencies);
    std::wstring error;
    Check(owner.Start(true, error), "composite controller owner starts");
    Check(effects.state.deviceInstanceIds.size() == 3 &&
          effects.state.deviceInstanceIds.contains(L"HID\\selected-gamepad-alias") &&
          effects.state.deviceInstanceIds.contains(std::wstring(dependencies.descriptor.deviceInstanceId.view())),
          "both selected input identities are hidden without replacing unrelated policy");
    LocalPolicyRecord record; bool found{};
    Check(LoadLocalPolicy(path, record, found, error) && found &&
          record.policy.ownedDeviceInstanceIds.size() == 2 &&
          !record.policy.ownedDeviceInstanceIds.contains(L"HID\\other-controller"),
          "recovery journal owns every selected interface and excludes foreign devices");
    owner.Stop();
    Check(effects.state == before && !std::filesystem::exists(path) && output.removals == 1,
          "composite shutdown restores exactly the previous HidHide policy");
}

void ReconnectStress(const std::filesystem::path& root, bool dualSense, int cycles) {
    Effects effects; Source source; Output output;
    const auto path = root / (dualSense ? L"dual" : L"xinput") / L"local-session.v1";
    auto dependencies = Dependencies(path, effects, &source, output);
    if (dualSense) {
        dependencies.descriptor.enrollment.deviceFamily = NativeDualSenseFamily;
        dependencies.descriptor.enrollment.vendorId = 0x054c;
        dependencies.descriptor.enrollment.productId = 0x0ce6;
    }
    dependencies.additionalHideTargets.insert(L"gamepad-collection");
    effects.state.active = true;
    effects.state.deviceInstanceIds.insert(L"externally-hidden");
    const auto before = effects.state;
    ControllerIsolationHostSession owner(dependencies);
    std::wstring error;
    Check(owner.Start(true, error), "stress starts with existing user policy");
    Check(owner.TakeActivation() && !owner.TakeActivation(), "one activation event for successful startup");
    const auto protectedPolicy = effects.state;
    Check(protectedPolicy.deviceInstanceIds.size() == 3, "controller interfaces and user rule protected");
    for (int i = 0; i < cycles; ++i) {
        GamepadState button{}; button.buttons = 0x1000;
        Check(source.Publish(ControllerReaderEventKind::Reading, button) &&
            Until([&] { return output.Is(button); }), "fresh press reaches one output");
        Check(source.Publish(ControllerReaderEventKind::GuidePressed) &&
            source.Publish(ControllerReaderEventKind::Disconnected), "disconnect with pending guide");
        Check(Until([&] { return owner.progress() == LocalControllerProgress::WaitingForController; }) &&
            output.Is({}) && effects.state == protectedPolicy && effects.writes == 1 &&
            std::filesystem::exists(path), "neutral output and no policy write on disconnect");
        Check(!owner.TakeActivation(), "waiting for a disconnected device cannot announce success");
        std::uint64_t guide{};
        Check(owner.PollGuide(guide, error) && !guide, "no stale Guide across readers");
        { std::scoped_lock lock(source.mutex); source.connected = true; source.state = button; ++source.timestamp; }
        Check(Until([&] { return owner.progress() == LocalControllerProgress::AwaitingNeutral; }) &&
            output.Is({}), "held button cannot reach game during reconnect");
        Check(source.Publish(ControllerReaderEventKind::Reading, {}) &&
            Until([&] { return owner.progress() == LocalControllerProgress::Playing; }) &&
            output.Is({}) && effects.state == protectedPolicy &&
            effects.writes == 1 && output.opens == 1 && output.removals == 0, "reconnect keeps exact output and journal");
        Check(owner.TakeActivation() && !owner.TakeActivation(), "exactly one activation per verified reconnect");
        Check(output.validations >= i + 1, "retained output is revalidated before each reader resumes");
    }
    owner.Stop();
    Check(!owner.TakeActivation(), "no activation after shutdown");
    Check(effects.state == before && effects.writes == 2 && output.removals == 1 &&
        !std::filesystem::exists(path), "one final restore preserves foreign rules");
}

void PowerCycle(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    const auto path = root / L"power" / L"local-session.v1";
    ControllerIsolationHostSession owner(Dependencies(path, effects, &source, output));
    std::wstring error;
    Check(owner.Start(true, error), "power session starts");
    GamepadState button{}; button.buttons = 0x1000;
    Check(source.Publish(ControllerReaderEventKind::Reading, button) &&
        Until([&] { return output.Is(button); }), "input active before suspend");
    owner.SetSuspended(true);
    Check(Until([&] { return owner.progress() == LocalControllerProgress::WaitingForController; }) &&
        output.Is({}) && effects.writes == 1, "suspend neutralizes game and keeps hiding");
    Sleep(320);
    Check(!source.Publish(ControllerReaderEventKind::Reading, button), "suspended reader remains retired");
    owner.SetSuspended(false);
    Check(Until([&] { return owner.progress() == LocalControllerProgress::AwaitingNeutral; }) &&
        output.Is({}), "resume waits on held buttons");
    Check(source.Publish(ControllerReaderEventKind::Reading, {}) &&
        Until([&] { return owner.progress() == LocalControllerProgress::Playing; }), "wake resumes on neutral");
    const auto stopped = source.stopped.load();
    owner.SetSuspended(false);
    Sleep(50);
    Check(source.stopped == stopped && owner.PrepareOverlay(error), "duplicate wake does not interrupt input");
    owner.SetSuspended(true);
    owner.SetSuspended(false);
    Check(Until([&] { return source.stopped > stopped && owner.progress() == LocalControllerProgress::Contained; }) &&
        effects.writes == 1 && output.opens == 1 && output.Is({}), "quick sleep retains containment and isolation");
    owner.SetSuspended(true);
    owner.Stop();
    Check(!effects.state.active && output.removals == 1 && !std::filesystem::exists(path),
        "stop while suspended performs final cleanup");
}

void CompositeEnumeration(const std::filesystem::path& root) {
    struct Collections {
        std::atomic<unsigned> stage{};
        static bool Resolve(void* context, std::set<std::wstring>& targets) {
            const auto state = static_cast<Collections*>(context)->stage.load();
            if (state == 0) return ControllerCollectionsReady(L"xusb22", 0, 0);
            targets.insert(state == 1 ? L"HID-old" : L"HID-new");
            if (state == 1) targets.insert(L"HID-new");
            if (state == 2) targets.insert(L"HID-old");
            if (state == 3) targets.insert(L"HID-unknown");
            return true;
        }
    } collections;
    Effects effects; Source source; Output output;
    const auto path = root / L"interface-wait" / L"local-session.v1";
    auto deps = Dependencies(path, effects, &source, output);
    deps.resolveCollections = Collections::Resolve;
    deps.collectionsContext = &collections;
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    Check(owner.Start(true, error) && owner.progress() == LocalControllerProgress::WaitingForController &&
        source.prepared == 0 && effects.writes == 0 && output.opens == 0 && !std::filesystem::exists(path),
        "arrival of USB parent alone does not apply hiding or open output");
    collections.stage = 1;
    Check(Until([&]{return owner.TakeActivation();}) && output.opens == 1 && effects.writes == 1 &&
        effects.state.deviceInstanceIds.size() == 3, "journal protects both recorded interfaces of the selected controller");
    auto reconnect = [&](unsigned stage) {
        Check(source.Publish(ControllerReaderEventKind::Disconnected) &&
            Until([&]{return owner.progress() == LocalControllerProgress::WaitingForController;}),
            "composite disconnect retains a neutral target");
        collections.stage = stage;
        std::scoped_lock lock(source.mutex);
        source.connected = true;
        source.state = {};
        ++source.timestamp;
    };
    reconnect(2);
    Check(Until([&]{return owner.TakeActivation();}) && output.opens == 1 && effects.writes == 1,
        "recorded alias rotation resumes without any hiding rewrite");
    reconnect(3);
    const auto deadline = GetTickCount64() + 6000;
    bool restored{};
    while (!owner.TakeFailure(restored, error) && GetTickCount64() < deadline) Sleep(10);
    owner.Stop();
    Check(restored && !effects.state.active && !std::filesystem::exists(path) &&
        output.opens == 1 && output.removals == 1 && source.prepared == 2 && effects.writes == 2 &&
        !owner.TakeActivation(), "new unprotected interface pauses once without adopting another identity");
}

void SelectedGuideOnly(const std::filesystem::path& root, bool sony) {
    Effects effects; Source source; Output output; CompatibilityGuide compatibility;
    source.selectedGuide = !sony;
    auto deps = Dependencies(root / (sony ? L"ps" : L"guide") / L"local-session.v1", effects, &source, output, &compatibility);
    if (sony) {
        deps.descriptor.enrollment.deviceFamily = NativeDualSenseFamily;
        deps.descriptor.enrollment.vendorId = 0x054c;
        deps.descriptor.enrollment.productId = 0x0ce6;
    }
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    Check(owner.Start(true, error), "selected Guide fixture starts");
    compatibility.pending = 1;
    Check(source.Publish(ControllerReaderEventKind::GuidePressed) &&
        source.Publish(ControllerReaderEventKind::GuideReleased) &&
        source.Publish(ControllerReaderEventKind::Reading, GamepadState{0x1000}) &&
        Until([&]{return output.Is(GamepadState{0x1000});}), "selected Guide pair reaches the routing thread");
    ControllerIsolationHostReading snapshot;
    Check(owner.Poll(snapshot, error), "ordinary polling cannot consume a Guide edge");
    std::uint64_t event{};
    Check(owner.PollGuide(event, error) && event && !(event >> 63) &&
        owner.PollGuide(event, error) && (event >> 63) &&
        owner.PollGuide(event, error) && !event, "Guide or PS delivered exactly once");
    Check(source.Publish(ControllerReaderEventKind::GuidePressed) &&
        source.Publish(ControllerReaderEventKind::Reading, {}) &&
        Until([&]{return output.Is({});}), "queue another Guide before simulated UI stall");
    Sleep(320);
    Check(owner.PollGuide(event, error) && !event && compatibility.polls == 0,
          "expired Guide is discarded and unrelated XInput slots cannot toggle the selected device");
    owner.Stop();
}

struct FakeDesktop {
    static inline std::vector<INPUT> events;
    static bool Send(INPUT* input, UINT count) {
        events.insert(events.end(), input, input + count);
        return true;
    }
    static bool Down(int) { return false; }
};
void DesktopMapAcrossStall() {
    // Route real mapping logic through a recording sink. No system input.
    struct DesktopSink final : VirtualOutputEffects {
        ControllerButtonMap map;
        ControllerDesktopOutput<FakeDesktop> desktop;
        bool Submit(const GamepadState& input) noexcept override {
            desktop.Observe(map, input);
            return true;
        }
        bool SubmitNeutral() noexcept override { desktop.Release(); return true; }
        void RemoveOwnedTarget() noexcept override { desktop.Release(); }
    } sink;
    sink.map.outputs[12] = sink.map.outputs[14] = 0;
    sink.map.desktop[12] = 1;
    sink.map.desktop[14] = 0x143;
    sink.map.left = 1;
    auto& events = FakeDesktop::events;
    events.clear();
    const RoutingAuthority authority{1, 1, 1, 1};
    const SelectedDeviceIdentity device{1, {1}, {2}, L"container", L"device", 1, 1};
    ControllerIsolationCore core{sink};
    const GamepadState active{0x5000, 0, 0, 32000};
    Check(sink.map.valid() && core.BeginSession(authority, device, {authority, 1, 1, 1, 1, {}, true}, 1)
        == CommandResult::Applied, "desktop recovery uses an isolated mapping sink");
    Check(core.EnqueueReading({authority, 1, 2, 2, 2, active, true}) == ReadingAdmission::Accepted &&
        core.Drain(2) == CommandResult::Applied && events.size() == 5 &&
        events.back().mi.dwFlags == MOUSEEVENTF_LEFTDOWN, "one mapped shortcut and drag start");
    Check(core.EnqueueReading({authority, 1, 3, 3, 3, active, true}) == ReadingAdmission::Accepted &&
        core.RecoverExpiredBatch({authority, 1, 3, 3, 130, active, true}, 130) == CommandResult::Applied &&
        events.size() == 5, "unchanged held controls do not repeat the chord or break the drag");
    Check(core.EnqueueReading({authority, 1, 4, 4, 131, {}, true}) == ReadingAdmission::Accepted &&
        core.RecoverExpiredBatch({authority, 1, 4, 4, 250, {}, true}, 250) == CommandResult::Waiting &&
        events.size() == 6 && events.back().mi.dwFlags == MOUSEEVENTF_LEFTUP &&
        !sink.desktop.Tick(260), "stale release frees the drag and stops pointer motion without another input event");
    Check(core.ObserveCurrent(authority, {authority, 1, 4, 4, 270, {}, true}, 270) == CommandResult::Resumed &&
        core.EnqueueReading({authority, 1, 5, 5, 271, active, true}) == ReadingAdmission::Accepted &&
        core.Drain(271) == CommandResult::Applied && events.size() == 11 &&
        core.StopSession(authority) == CommandResult::Applied && events.size() == 12 &&
        events.back().mi.dwFlags == MOUSEEVENTF_LEFTUP,
        "fresh mapped action runs once and a final stop leaves no active drag");
}
void DesktopMap() {
    ControllerButtonMap map;
    map.left = 1; map.right = 2;
    map.desktop[12] = 1; map.desktop[13] = 1; map.desktop[14] = 0x143;
    Check(!map.valid(), "never emit controller and desktop for the same button");
    map.outputs[12] = map.outputs[13] = map.outputs[14] = 0;
    Check(map.valid(), "pointer, scroll, click, duplicate and ctrl+c");
    map.desktop[4] = 2;
    Check(!map.valid(), "Menu remains reserved");
    map.desktop[4] = 0;
    map.desktop[14] = 0xff43;
    Check(!map.valid(), "invalid modifiers rejected");
    map.desktop[14] = 0x143;
    ControllerDesktopOutput<FakeDesktop> output;
    auto& events = FakeDesktop::events;
    GamepadState state{};
    state.buttons = 0x7000;
    state.leftThumbX = 32767; state.rightThumbY = -32767;
    auto mapped = map.Apply(state);
    Check(!mapped.buttons && !mapped.leftThumbX && !mapped.rightThumbY, "mapped inputs consumed");
    output.Observe(map, state);
    state.buttons = 0x6000;
    output.Observe(map, state);
    Check(events.size() == 5 && events[0].ki.wVk == VK_CONTROL && events[1].ki.wVk == 'C' &&
        events[2].ki.dwFlags == KEYEVENTF_KEYUP && events[3].ki.wVk == VK_CONTROL &&
        events[4].mi.dwFlags == MOUSEEVENTF_LEFTDOWN, "chord once, one held drag");
    for (ULONGLONG t = 1; t <= 101; t += 10) output.Tick(t);
    Check(events.size() == 16 && events[5].mi.dx > 0 && events[14].mi.dwFlags == MOUSEEVENTF_WHEEL &&
        static_cast<LONG>(events[14].mi.mouseData) < 0, "continuous motion and down wheel on unchanged reports");
    output.Release();
    output.Release();
    Check(events.size() == 17 && events.back().mi.dwFlags == MOUSEEVENTF_LEFTUP &&
        !output.Tick(200), "one release on containment, no residual movement");
    state = {}; state.leftThumbX = 7000;
    output.Observe(map, state);
    Check(!output.Tick(201), "ignore stick drift");
    map.desktop[16] = 2;
    map.desktop[17] = 0x143;
    Check(map.valid(), "both trigger routes accepted");
    events.clear();
    for (auto depth : {29, 30, 29, 26, 25, 255, 24}) {
        state.leftTrigger = state.rightTrigger = static_cast<std::uint8_t>(depth);
        output.Observe(map, state);
    }
    Check(events.size() == 6 && events[4].mi.dwFlags == MOUSEEVENTF_RIGHTDOWN &&
        events[5].mi.dwFlags == MOUSEEVENTF_RIGHTUP, "analog threshold hysteresis, one stroke and one held click");
    map.desktop[17] = 0;
    state.leftTrigger = state.rightTrigger = 120;
    output.Observe(map, state);
    auto triggers = map.Apply(state);
    Check(triggers.leftTrigger == 0 && triggers.rightTrigger == 120, "only mapped trigger suppressed");
    output.Release();
    Check(events.back().mi.dwFlags == MOUSEEVENTF_RIGHTUP, "release trigger drag on handoff");
    map.desktop[16] = 0xff;
    Check(!map.valid(), "invalid trigger binding rejected");
}
void SwitchController(const std::filesystem::path& root, bool viewMenu) {
    Effects effects; Source original, other; Output output;
    struct Discovery {
        std::atomic_bool lost{};
        SelectedControllerDescriptor first, second;
        static SelectedControllerDiscoveryStatus Read(void* context, SelectedControllerDescriptor& result) noexcept {
            auto& self = *static_cast<Discovery*>(context);
            result = self.lost ? self.second : self.first;
            return SelectedControllerDiscoveryStatus::Ready;
        }
    } discovery;
    auto deps = Dependencies(root / (viewMenu ? L"switch-view" : L"switch-guide") / L"local-session.v1", effects, &original, output);
    discovery.first = deps.descriptor;
    auto replacement = deps.descriptor;
    replacement.enrollment.deviceId[0] = 89;
    replacement.enrollment.containerId[0] = 53;
    replacement.enrollment.normalizedPnpPathDigest[0] = 23;
    replacement.deviceInstanceId.value[0] = L'X';
    replacement.enrollment.deviceFamily = NativeDualSenseFamily;
    discovery.second = replacement;
    deps.alternative = &other;
    deps.discoveryContext = &discovery;
    deps.discover = Discovery::Read;
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    Check(owner.Start(true,error), "start controller switch test");
    owner.SetViewMenuShortcut(viewMenu);
    discovery.lost = true;
    Check(original.Publish(ControllerReaderEventKind::Disconnected), "selected reader disconnected");
    Check(Until([&] {return other.prepared.load() != 0;}) && owner.progress() == LocalControllerProgress::WaitingForController,
          "only watch a replacement after selected reader loss");
    auto trigger = [&] {
        Check(other.Publish(ControllerReaderEventKind::Reading, {}), "replacement neutral");
        Check(other.Publish(viewMenu ? ControllerReaderEventKind::Reading : ControllerReaderEventKind::GuidePressed,
            GamepadState{0x30}), "replacement shortcut");
        Check(other.Publish(ControllerReaderEventKind::Reading, {}), "release shortcut");
        std::uint32_t ticket{};
        Check(Until([&] { return (ticket=owner.TakeSwitchRequest()) != 0; }), "switch prompt signaled");
        return ticket;
    };
    const auto first = trigger();
    Check(!owner.SwitchController(first,3) && owner.SwitchController(first,4) && effects.writes == 1,
          "unopened request cannot switch and cancel leaves policy intact");
    const auto second = trigger();
    Check(first != second && !owner.SwitchController(first,3) && owner.PrepareOverlay(error) &&
          owner.SwitchController(second,1), "fresh request opens, stale request rejected");
    Sleep(40);
    Check(other.Publish(ControllerReaderEventKind::Reading, GamepadState{0x1000}) &&
          Until([&] { return owner.SwitchController(second,2) == 2; }) && output.Is({}),
          "only confirmation receives A");
    { std::scoped_lock lock(original.mutex); original.connected = true; }
    Check(owner.SwitchController(second,3) && !owner.SwitchController(second,3), "single confirmation");
    Check(owner.SwitchController(second,5) == 1 && !owner.SwitchController(first,5),
          "acceptance starts a pending switch scoped to the confirmed ticket");
    Check(Until([&]{ return owner.progress() == LocalControllerProgress::Contained; }) &&
          owner.SelectedKey() == replacement.enrollment.normalizedPnpPathDigest &&
          output.opens == 1 && effects.writes == 3 && other.stopped == 1,
          "restore original hiding then hide exactly the confirmed controller with same virtual output");
    Check(owner.SwitchController(second,5) == 2, "only the verified new reader completes the switch");
    Check(!effects.state.deviceInstanceIds.contains(L"selected-device") &&
          effects.state.deviceInstanceIds.contains(L"Xelected-device"), "only replacement hidden");
    // The Xbox is already present before the DualSense disconnects.
    owner.CloseOverlay();
    Check(Until([&] { return owner.progress() == LocalControllerProgress::Playing; }), "resume on DualSense");
    discovery.lost = false;
    Check(original.Publish(ControllerReaderEventKind::Disconnected), "DualSense disconnected after Xbox returned");
    Check(Until([&] {return other.prepared.load() == 2;}) &&
          owner.progress() == LocalControllerProgress::WaitingForController, "watch original pad as replacement");
    auto back = trigger();
    Check(owner.PrepareOverlay(error) && owner.SwitchController(back,1) && !owner.SwitchController(second,3),
          "old DualSense ticket cannot confirm the return to Xbox");
    Sleep(45);
    Check(other.Publish(ControllerReaderEventKind::Reading, GamepadState{0x1000}) &&
          Until([&] { return owner.SwitchController(back,2) == 2; }), "Xbox confirms switch");
    { std::scoped_lock lock(original.mutex); original.connected = true; }
    Check(owner.SwitchController(back,3) && !owner.SwitchController(second,5) && Until([&] {
        return owner.progress() == LocalControllerProgress::Contained &&
               owner.SelectedKey() == discovery.first.enrollment.normalizedPnpPathDigest;
    }), "Xbox controller resumes after second switch");
    Check(owner.SwitchController(back,5) == 2, "round-trip completes against the Xbox ticket only");
    Check(output.opens == 1 && effects.writes == 5 && other.stopped == 2 &&
          effects.state.deviceInstanceIds.contains(L"selected-device") &&
          !effects.state.deviceInstanceIds.contains(L"Xelected-device"), "one virtual pad, only Xbox hidden");
    owner.Stop();
    Check(effects.writes == 6, "final policy restored after round trip");
}
void BusyStartup(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    auto deps = Dependencies(root / L"busy" / L"local-session.v1", effects, &source, output);
    deps.descriptor.enrollment.deviceFamily = NativeDualSenseFamily;
    deps.descriptor.enrollment.vendorId = 0x054c;
    deps.descriptor.enrollment.productId = 0x0ce6;
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    Check(owner.Start(true, error, nullptr, nullptr, true), "start visible with a DualSense");
    // Device and routing threads run while WinUI is still constructing the first page.
    for (int i = 0; i < 640; ++i) {
        GamepadState input{};
        input.leftThumbX = static_cast<std::int16_t>(i % 9 * 256 - 1024);
        if (i == 96) input.buttons = 0x1000;
        if (i == 344) input.leftTrigger = 215;
        if (!source.Publish(ControllerReaderEventKind::Reading, input))
            Check(false, "UI backlog retired the controller reader");
        if (i % 8 == 7) Sleep(1);
    }
    Check(owner.progress() == LocalControllerProgress::Contained && output.Is({}), "busy start retains controller");
    bool press{}, release{}, trigger{}, triggerUp{};
    ControllerIsolationHostReading reading;
    for (int i = 0; i < 32; ++i) {
        Check(owner.Poll(reading,error), "poll after busy startup");
        if (reading.state.buttons == 0x1000) press = true;
        if (press && reading.state.buttons == 0) release = true;
        if (release && reading.state.leftTrigger == 215) trigger = true;
        if (trigger && !reading.state.leftTrigger) triggerUp = true;
        if (!reading.queuedInput) break;
    }
    Check(press && release && trigger && triggerUp && !reading.queuedInput,
          "short tap and trigger edges survive idle drift and a delayed first frame");
    // A full queue of real transitions must still fail closed with an actionable reason.
    for (int i = 0; i < 272; ++i) {
        GamepadState input{};
        input.buttons = i % 2 == 0 ? 1 : 2;
        if (!source.Publish(ControllerReaderEventKind::Reading, input)) break;
        if (i % 8 == 7) Sleep(1);
    }
    Check(Until([&] { return !owner.Poll(reading,error) &&
          error.find(L"stage=overlay-input-queue") != std::wstring::npos; }) && output.Is({}),
          "real edge overflow retires the target and identifies the UI queue");
    owner.Stop();
}
// Block the same calls as an OS delay, with no real devices or desktop changes.
void DelayedOwnerCalls(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    auto deps = Dependencies(root / L"owner-delay" / L"local-session.v1", effects, &source, output);
    enum class Block { None, Guide, Desktop };
    static std::atomic<Block> delay{Block::None};
    static std::atomic_bool entered{}, queued{};
    static const auto stall = [](Block call) noexcept {
        if (!delay.compare_exchange_strong(call, Block::None)) return;
        entered = true;
        (void)Until([] { return queued.load(); });
        Sleep(160);
    };
    deps.pollGuideCompatibility = [](void*) noexcept -> std::uint8_t { stall(Block::Guide); return 0; };
    deps.otherDesktop = []() noexcept { stall(Block::Desktop); return false; };
    ControllerIsolationHostSession owner(deps);
    std::wstring message;
    Check(owner.Start(true, message) && owner.PrepareOverlay(message), "start contained timing fixture");

    auto field = [&](const wchar_t* key) {
        const auto offset = message.find(key);
        Check(offset != std::wstring::npos, "missing routing delay field");
        return std::stoull(message.substr(offset + std::wstring_view(key).size()));
    };
    for (const auto call : {Block::Guide, Block::Desktop}) {
        entered = false;
        queued = false;
        delay = call;
        Check(Until([] { return entered.load(); }), "enter simulated blocking call");
        Check(source.Publish(ControllerReaderEventKind::Reading, GamepadState{0x1000}) &&
            source.Publish(ControllerReaderEventKind::Reading), "queue a confirmation tap during the blocking call");
        queued = true;
        bool rebased{}, leaked{};
        Check(Until([&] {
            ControllerIsolationHostReading value;
            if (!owner.Poll(value, message) || value.state.buttons || value.queuedInput) leaked = true;
            rebased |= value.rebaseInput;
            return message.find(L"resynchronized") != std::wstring::npos;
        }), "owner reports an expired batch without reattachment");
        Check(!leaked && rebased && output.Is({}) && output.opens == 1 && !output.removals && source.prepared == 1 &&
            field(L"depth=") == 2 && field(L"ageMs=") > 100, "one target survives both delayed reports");
        const auto probe = field(L"desktopProbeMs=");
        const auto poll = field(L"guidePollMs=");
        Check(call == Block::Guide ? poll > 100 && probe <= 100 : probe > 100 && poll <= 100,
            "diagnostics must distinguish a delayed desktop check from an earlier Guide stall");
        Check(source.Publish(ControllerReaderEventKind::Reading, GamepadState{0x1000}) &&
            source.Publish(ControllerReaderEventKind::Reading), "fresh tap after recovery");
        int presses{};
        Check(Until([&] {
            ControllerIsolationHostReading value;
            if (!owner.Poll(value, message) || !value.queuedInput) return false;
            if (value.state.buttons) ++presses;
            return !value.state.buttons && presses > 0;
        }) && presses == 1 && output.Is({}), "exactly one fresh confirmation reaches the overlay");
    }
    // A stalled resample must still fail closed and report the failing
    // drain, even after the two successful recoveries above.
    const auto unixMs = [] {
        using namespace std::chrono;
        return static_cast<ULONGLONG>(duration_cast<milliseconds>(system_clock::now().time_since_epoch()).count());
    };
    const auto before = unixMs();
    source.sampleEntered = false;
    source.blockSample = true;
    const bool started = source.Publish(ControllerReaderEventKind::Reading, {}, 200) &&
        Until([&] { return source.sampleEntered.load(); });
    if (started) Sleep(160);
    source.blockSample = false;
    Check(started, "owner attempted to verify expired input");
    Check(Until([&] {
        ControllerIsolationHostReading value;
        return !owner.Poll(value, message) && message.find(L"stage=drain-core") != std::wstring::npos;
    }), "stalled verification must interrupt routing");
    Check(field(L" depth=") == 1 && field(L" ageMs=") >= 200 && field(L" pumpMs=") > 100 &&
        output.opens == 1 && output.removals == 1 && output.nonNeutral == 0,
        "fault identifies the stalled pump and retires the only target");
    const auto tickUtc = field(L" tickUtcMs=");
    Check(tickUtc + 32 >= before && tickUtc + 100 < unixMs(),
        "UTC correlation describes the tick before the stall, not the later fault notification");
    owner.Stop();
}

void DesktopHandoff(const std::filesystem::path& root, bool sony, std::uint32_t outputKind = 1) {
    Effects effects; Source source; Output output;
    auto deps = Dependencies(root / (sony ? L"handoff-ds" : L"handoff-x") / L"local-session.v1", effects, &source, output);
    if (sony) {
        deps.descriptor.enrollment.deviceFamily = NativeDualSenseFamily;
        deps.descriptor.enrollment.vendorId = 0x054c;
        deps.descriptor.enrollment.productId = 0x0ce6;
    }
    static std::atomic_bool away{};
    static std::atomic_int queries{};
    away = false; queries = 0;
    deps.otherDesktop = []() noexcept { ++queries; return away.load(); };
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    auto press = [&](std::uint16_t bits) {
        return source.Publish(ControllerReaderEventKind::Reading, GamepadState{bits});
    };
    auto sent = [&](std::uint16_t bits) { return Until([&] { return output.Is(GamepadState{bits}); }); };
    auto wait = [&](LocalControllerProgress mode) { return Until([&] { return owner.progress() == mode; }); };
    auto seen = [&](std::uint16_t bits) {
        ControllerIsolationHostReading input;
        return owner.Poll(input,error) && input.state.buttons == bits;
    };
    Check(owner.Start(true, error, nullptr, nullptr, false, outputKind) &&
          wait(LocalControllerProgress::Playing) && queries == 0, "no desktop checks in normal gameplay");
    ControllerButtonMap map;
    map.outputs[13] = 0x80;
    Check(owner.SetGameplayMap(map) && owner.PrepareOverlay(error), "enter with custom controls");
    Check(press(0x1000) && Until([&] { return seen(0x1000); }) && output.Is({}), "overlay owns physical button");
    away = true;
    if (outputKind == 3) {
        Sleep(100);
        Check(queries == 0 && owner.progress() == LocalControllerProgress::Contained && output.Is({}),
              "DualSense emulation never switches desktops");
        owner.Stop();
        return;
    }
    Check(wait(LocalControllerProgress::AwaitingNeutral) && output.Is({}) && seen(0),
          "no held press reaches virtual controller during switch");
    Check(press(0) && wait(LocalControllerProgress::Playing), "physical release enables pass-through");
    Check(press(0x2000) && sent(0x2000) && seen(0), "no remap and no overlay delivery while away");
    Check(press(0) && sent(0) && press(2) && sent(2), "fresh dpad reaches virtual output");
    away = false;
    Check(wait(LocalControllerProgress::Contained) && sent(0), "return neutralizes output");
    Sleep(100);
    Check(seen(0) && press(0), "held dpad does not resume navigation");
    Check(Until([&] { return seen(0) && error.find(L"overlay input restored") != std::wstring::npos; }),
          "return clears stored events and waits for a physical release");
    Check(press(0x2000) && Until([&] { return seen(0x2000); }) && output.Is({}), "overlay resumes with fresh input");
    away = true;
    Check(wait(LocalControllerProgress::AwaitingNeutral), "second switch waits");
    away = false;
    Check(wait(LocalControllerProgress::Contained) && press(0), "fast return while held recontains");
    Check(Until([&] { return seen(0) && error.find(L"overlay input restored") != std::wstring::npos; }),
          "second return releases cleanly");
    away = true;
    Check(wait(LocalControllerProgress::Playing), "switch before overlay close");
    owner.CloseOverlay();
    away = false;
    Check(Until([&] { return seen(0) && error.find(L"overlay input restored") != std::wstring::npos; }) &&
          wait(LocalControllerProgress::Playing), "overlay close during switch honored after return");
    Check(press(0x2000) && sent(0x80) && output.opens == 1, "original profile and device retained");
    const auto count = queries.load();
    Sleep(80);
    Check(queries == count, "no background desktop polling after overlay closes");
    Check(press(0) && sent(0) && owner.PrepareOverlay(error), "reopen after gameplay");
    away = true;
    Check(wait(LocalControllerProgress::Playing) && press(2) && sent(2), "new desktop accepts fresh dpad");
    owner.Stop();
    Check(output.Is({}) && output.removals == 1 && !std::filesystem::exists(deps.journalPath),
          "stop during desktop handoff neutralizes and releases the target and hide policy");
}
void GameplayMap(const std::filesystem::path& root, bool sony) {
    ControllerButtonMap map;
    // Physical B and X both send RS. RS sends B. Disable Y.
    map.outputs[13] = map.outputs[14] = 0x80;
    map.outputs[7] = 0x2000;
    map.outputs[15] = 0;
    Check(map.valid() && map.Apply({0xe000}).buttons == 0x80 &&
          map.Apply({0x4000}).buttons == 0x80 && !map.Apply({0x8000}).buttons,
          "combined sources must remain pressed while either source is down");
    GamepadState axes{0, 210, 170, -10000, 255, 12221, -505};
    Check(map.Apply(axes) == axes, "analog channels unaffected");
    for (unsigned bit = 0; bit < 16; ++bit) {
        auto invalid = map;
        invalid.outputs[bit] = (ControllerButtonMap::Editable & (1u << bit)) ? 0x20 : 0x1000;
        Check(!invalid.valid(), "reserved input or destination modified");
    }
    Effects effects; Source source; Output output;
    auto deps = Dependencies(root / (sony ? L"mapping-ds" : L"mapping-x") / L"local-session.v1", effects, &source, output);
    if (sony) {
        deps.descriptor.enrollment.deviceFamily = NativeDualSenseFamily;
        deps.descriptor.enrollment.vendorId = 0x054c;
        deps.descriptor.enrollment.productId = 0x0ce6;
    }
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    Check(owner.Start(true, error), "mapper fixture starts");
    owner.SetViewMenuShortcut(true);
    auto publish = [&](std::uint16_t bits) {
        return source.Publish(ControllerReaderEventKind::Reading, GamepadState{bits});
    };
    auto sent = [&](std::uint16_t bits) { return Until([&] { return output.Is(GamepadState{bits}); }); };
    auto playing = [&] { return Until([&] { return owner.progress() == LocalControllerProgress::Playing; }); };
    Check(publish(0x2000) && sent(0x2000), "original B");
    Check(owner.SetGameplayMap(map) && sent(0), "map change neutralizes the held button");
    Check(publish(0) && playing() && publish(0x2000) && sent(0x80), "remap after physical release");
    const auto mappedReports = output.nonNeutral.load();
    Check(source.Publish(ControllerReaderEventKind::Reading, {}, 200) && sent(0) && playing() &&
        output.nonNeutral == mappedReports && output.opens == 1 && output.removals == 0 &&
        effects.writes == 1 && source.prepared == 1, "stale mapped release leaves one unchanged hidden device and output");
    Check(publish(0x2000) && sent(0x80) && output.nonNeutral == mappedReports + 1,
        "first fresh B is mapped exactly once after recovery");
    Check(publish(0) && sent(0), "button released");
    bool consumed{};
    Check(publish(0x2030) && sent(0x80) && owner.PollViewMenuShortcut(consumed) && consumed,
          "raw shortcut detected before gameplay mapping");
    Check(publish(0) && sent(0) && owner.PrepareOverlay(error), "enter mapper with neutral output");
    Check(publish(0x2000) && Until([&] {
        ControllerIsolationHostReading value;
        return owner.Poll(value,error) && value.state.buttons == 0x2000;
    }) && output.Is({}), "overlay sees physical B and the game sees no press");
    auto invalid = map;
    invalid.outputs[13] = 0x3000;
    Check(!owner.SetGameplayMap(invalid), "chord rejected");
    Check(owner.SetGameplayMap({}), "reset profile while editing");
    owner.CloseOverlay();
    Check(publish(0) && playing() && publish(0x2000) && sent(0x2000) && output.opens == 1,
          "reset uses same target and original B after neutral");
    owner.Stop();
}

void SelectedShortcutEdges(const std::filesystem::path& root, bool sony) {
    Effects effects; Source source; Output output;
    auto deps = Dependencies(root / (sony ? L"chord-ds" : L"chord-x") / L"local-session.v1", effects, &source, output);
    if (sony) {
        deps.descriptor.enrollment.deviceFamily = NativeDualSenseFamily;
        deps.descriptor.enrollment.vendorId = 0x054c;
        deps.descriptor.enrollment.productId = 0x0ce6;
    }
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    bool held{};
    Check(owner.Start(true, error), "shortcut fixture starts");
    auto publish = [&](std::uint16_t bits) {
        return source.Publish(ControllerReaderEventKind::Reading, GamepadState{bits});
    };
    const auto forwarded = [&](std::uint16_t bits) {
        return Until([&] { return output.Is(GamepadState{bits}); });
    };
    const auto take = [&] { return owner.PollViewMenuShortcut(held); };
    // An unchanged hold at recovery remains routed. The next unrelated
    // button must not fabricate a release of View or Menu.
    const auto stall = [&](std::uint16_t buttons) {
        Check(source.Publish(ControllerReaderEventKind::Reading, GamepadState{buttons}, 200) &&
            Until([&] {
                ControllerIsolationHostReading reading;
                return owner.Poll(reading, error) && reading.rebaseInput;
            }), "selected reader crossed an expired interval without detaching");
    };
    Check(publish(0x30) && forwarded(0x30) && !take(), "Guide scheme leaves the other chord available to games");
    stall(0x30);
    Check(publish(0x1030) && forwarded(0x1030) && !take() && !held,
        "Guide scheme preserves held View and Menu after stale input");
    Check(publish(0x30) && forwarded(0x30), "release only the unrelated face button");
    owner.SetViewMenuShortcut(true);
    Check(publish(0x10) && forwarded(0x10) && publish(0x30) && forwarded(0x30) && !take(),
        "held buttons cannot open the overlay on a scheme change");
    Check(publish(0) && forwarded(0) && publish(0x20) && forwarded(0x20),
        "standalone View is immediate after release");
    stall(0x20);
    Check(publish(0x1020) && forwarded(0x1020) && !take() && !held,
        "unchanged standalone View does not become a consumed shortcut after recovery");
    Check(publish(0) && forwarded(0) && publish(0x20) && forwarded(0x20),
        "release rearms shortcut after recovery");
    const auto previous = output.chords.load();
    Check(publish(0x1030) && forwarded(0x1000) && take() && held && !take() && held,
        "a chord toggles once, preserving an unrelated face button");
    stall(0x1030);
    Check(publish(0x10) && forwarded(0) && !take() && held,
        "a half-released shortcut stays consumed");
    Check(publish(0) && publish(0x30) && publish(0) && publish(0x2000) && forwarded(0x2000) &&
        take() && !held && !take() && output.chords == previous,
        "a full tap between UI polls toggles exactly once without virtual chord leakage");
    Check(publish(0) && forwarded(0) && owner.PrepareOverlay(error), "shortcut fixture enters the overlay");
    Check(publish(0x30) && publish(0) && Until([&] { return take(); }) && !take() && output.Is({}),
        "a short chord also works while contained");
    Check(publish(0x30) && source.Publish(ControllerReaderEventKind::Disconnected) &&
        Until([&] { return owner.progress() == LocalControllerProgress::WaitingForController; }) && !take(),
        "an undelivered chord is discarded on disconnect");
    { std::scoped_lock lock(source.mutex); source.connected = true; source.state = {}; ++source.timestamp; }
    Check(Until([&] { return owner.progress() == LocalControllerProgress::Contained; }) && !take(),
        "reconnect does not replay the old chord");
    Check(publish(0x30) && publish(0) && Until([&] { return take(); }) && !take(),
        "the reconnected reader can toggle immediately after neutral");
    owner.CloseOverlay();
    Check(Until([&] { return owner.progress() == LocalControllerProgress::Playing; }) &&
        publish(0x30) && publish(0) && publish(0x1000) && forwarded(0x1000), "chord test resumes");
    Sleep(320);
    Check(!take() && !held && output.chords == previous, "expired tap cannot toggle late");
    owner.SetViewMenuShortcut(false);
    Check(publish(0x30) && forwarded(0x30), "Guide selection returns the chord to gameplay");
    owner.Stop();
}

void PreferredController(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    auto deps = Dependencies(root / L"preferred" / L"local-session.v1", effects, &source, output);
    auto expected = deps.descriptor.enrollment.normalizedPnpPathDigest;
    struct Discovery {
        SelectedControllerDescriptor descriptor;
        std::atomic_bool original{};
        static SelectedControllerDiscoveryStatus Observe(void* context, SelectedControllerDescriptor& descriptor) noexcept {
            auto& self = *static_cast<Discovery*>(context);
            descriptor = self.descriptor;
            if (!self.original) descriptor.enrollment.normalizedPnpPathDigest[0] ^= 1;
            return SelectedControllerDiscoveryStatus::Ready;
        }
    } discovery{deps.descriptor};
    deps.discover = Discovery::Observe;
    deps.discoveryContext = &discovery;
    ControllerIsolationHostSession owner(deps);
    std::wstring error;
    Check(owner.Start(true, error, nullptr, nullptr, false, 1, expected) &&
        owner.progress() == LocalControllerProgress::WaitingForController && owner.SelectedKey() == ControllerKey{} &&
        effects.writes == 0 && output.opens == 0, "preferred controller ignores another pad of the same model");
    discovery.original = true;
    Check(Until([&]{return owner.SelectedKey() == expected;}) && output.opens == 1 && effects.writes == 1,
        "only a verified preferred reader can activate the output");
    owner.Stop();
    Check(effects.writes == 2 && output.removals == 1, "preferred controller restores one policy");
}

void ReplacedTargetDuringDisconnect(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    const auto path = root / L"replaced-output" / L"local-session.v1";
    ControllerIsolationHostSession owner(Dependencies(path, effects, &source, output));
    std::wstring error;
    Check(owner.Start(true, error) && owner.TakeActivation(), "target replacement fixture starts");
    Check(source.Publish(ControllerReaderEventKind::Disconnected) &&
          Until([&]{return owner.progress() == LocalControllerProgress::WaitingForController;}),
          "replacement happens while original reader is retired");
    output.sameTarget = false;
    { std::scoped_lock lock(source.mutex); source.connected = true; ++source.timestamp; }
    bool restored{};
    Check(Until([&]{return owner.TakeFailure(restored, error);}) && restored &&
        error.find(L"virtual controller") != std::wstring::npos && !owner.TakeActivation(),
        "a changed target pauses safely without a successful reconnect notification");
    owner.Stop();
    Check(source.prepared == 1 && output.validations == 1 && output.opens == 1 &&
          output.removals == 1 && output.Is({}) && !effects.state.active && !std::filesystem::exists(path),
          "no new target or reader, original policy and neutral state restored");
}

void OutputLoss(const std::filesystem::path& root) {
    for (bool blocked : {false, true}) {
        Effects effects; Source source; Output output;
        effects.failRestore = blocked;
        const auto path = root / (blocked ? L"blocked-loss" : L"output-loss") / L"local-session.v1";
        ControllerIsolationHostSession owner(Dependencies(path, effects, &source, output));
        std::wstring error;
        Check(owner.Start(true, error), "output loss fixture starts");
        output.healthy = false;
        bool restored{};
        Check(Until([&] { return owner.TakeFailure(restored, error); }) && restored != blocked &&
              !error.empty(), "output loss publishes verified recovery outcome");
        Check(!owner.TakeActivation() && !owner.TakeFailure(restored, error) &&
              std::filesystem::exists(path) == blocked && effects.state.active == blocked &&
              output.opens == 1 && output.removals == 1, "no duplicate notice, retry or orphaned output");
        owner.Stop();
        if (blocked) {
            effects.failRestore = false;
            Check(RecoverLocalControllerPolicy(path, effects, error) && !effects.state.active,
                "unverified cleanup stays recoverable");
        }
    }
}

void RefuseChangedReconnectJournal(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    const auto path = root / L"changed-reconnect" / L"local-session.v1";
    ControllerIsolationHostSession owner(Dependencies(path, effects, &source, output));
    std::wstring error;
    Check(owner.Start(true, error), "changed journal starts");
    Check(source.Publish(ControllerReaderEventKind::Disconnected) &&
        Until([&] { return owner.progress() == LocalControllerProgress::WaitingForController; }), "disconnect before drift");
    Put(path, "external-replacement");
    { std::scoped_lock lock(source.mutex); source.connected = true; source.state = {}; ++source.timestamp; }
    Check(Until([&] { return owner.progress() == LocalControllerProgress::Fault; }), "journal drift prevents reconnection");
    owner.Stop();
    Check(output.Is({}) && output.removals == 1 && effects.writes == 1 && std::filesystem::exists(path),
        "changed journal cannot authorize forwarding or cleanup");
}

void PendingTransitionsAreSingleFlight(const std::filesystem::path& root) {
    Effects effects; Source source; Output output;
    ControllerIsolationHostSession owner(Dependencies(
        root / L"single-flight" / L"local-session.v1", effects, &source, output));
    std::wstring error;
    Check(owner.Start(true, error), "single-flight actual owner starts");
    GamepadState held{}; held.buttons = 0x1000;

    source.PauseNextProducer();
    bool publishedEnter{};
    std::thread enterProducer([&] { publishedEnter = source.Publish(ControllerReaderEventKind::Reading, held); });
    Check(Until([&] { return source.ProducerPaused(); }), "Enter producer holds a real reserved ingress slot");
    std::atomic_bool enterDone{}; bool entered{};
    std::thread enter([&] { std::wstring message; entered = owner.PrepareOverlay(message); enterDone = true; });
    Sleep(25);
    Check(!enterDone && owner.active(), "pending Enter survives multiple owner iterations without resubmission fault");
    source.ReleaseProducer(); enterProducer.join(); enter.join();
    Check(publishedEnter && entered && output.Is({}), "pending Enter drains reserved report then neutralizes once");

    source.PauseNextProducer();
    bool publishedClose{};
    std::thread closeProducer([&] { publishedClose = source.Publish(ControllerReaderEventKind::Reading, held); });
    Check(Until([&] { return source.ProducerPaused(); }), "Close producer holds a real reserved ingress slot");
    owner.CloseOverlay();
    Sleep(25);
    Check(owner.active(), "pending Close survives multiple owner iterations without resubmission fault");
    source.ReleaseProducer(); closeProducer.join();
    Check(publishedClose && Until([&] {
        ControllerIsolationHostReading reading; (void)owner.Poll(reading, error);
        return reading.progress == LocalControllerProgress::AwaitingNeutral;
    }) && output.Is({}), "pending Close preserves neutral release barrier after reserved report");
    owner.Stop();
}
}
int main(int argc, char** argv) {
    const int cycles = argc == 2 && std::string_view(argv[1]) == "--stress" ? 100 : 1;
    const auto root = std::filesystem::temp_directory_path() / (L"wrail-local-owner-" + std::to_wstring(GetCurrentProcessId()));
    std::filesystem::create_directories(root);
    try {
        const auto group = argc == 2 ? std::string_view(argv[1]) : std::string_view{};
        if (group != "--mapping") {
          if (argc == 2 && std::string_view(argv[1]) == "--soak") {
              const auto start = GetTickCount64();
              unsigned batches{};
              DWORD initialHandles{};
              do {
                  ReconnectStress(root, false, 30);
                  ReconnectStress(root, true, 30);
                  DWORD handles{};
                  Check(GetProcessHandleCount(GetCurrentProcess(), &handles) != FALSE, "sample process handles");
                  if (!batches++) initialHandles = handles;
                  Check(handles <= initialHandles + 4, "bounded handle count across simulated controller lifetimes");
                  std::cout << "elapsed-ms=" << GetTickCount64() - start << " reconnects=" << batches * 60
                            << " handles=" << handles << std::endl;
              } while (GetTickCount64() - start < 3'600'000);
          } else { ReconnectStress(root, false, cycles); ReconnectStress(root, true, cycles); }
          CompositeEnumeration(root); SelectedGuideOnly(root, false); SelectedGuideOnly(root, true);
          SelectedShortcutEdges(root, false); SelectedShortcutEdges(root, true);
        }
        if (group != "--lifecycle") {
          DesktopMap(); DesktopMapAcrossStall(); GameplayMap(root, false); GameplayMap(root, true);
          SwitchController(root, false); SwitchController(root, true);
          BusyStartup(root); DesktopHandoff(root, false); DesktopHandoff(root, true);
          DesktopHandoff(root, true, 2); DesktopHandoff(root, true, 3);
        }
        if (group != "--mapping") {
          DelayedOwnerCalls(root);
          PowerCycle(root); PreferredController(root); ReplacedTargetDuringDisconnect(root); OutputLoss(root); RefuseChangedReconnectJournal(root); ParserAndRecovery(root); SetupCleanup(root); OwnerTransitions(root);
          PendingTransitionsAreSingleFlight(root); DualSenseDiscoveryRequiresLiveInput(); DualSenseLossWaitsForOriginal(root); AutomaticSelectionLifetime(root); HeldKeyboardInputAcrossStall(root); VisibleStartupAndHeldDisconnect(root); CompositeGamepadCleanup(root);
        }
    }
    catch (const std::exception& error) { std::cerr << "FAILED: " << error.what() << "\nRetained: " << root << '\n'; return 1; }
    std::filesystem::remove_all(root);
    std::cout << "LocalControllerOwnerTests passed " << checks << " checks\n";
}
