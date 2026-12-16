#include "ControllerIsolationHostSession.h"
#include "GameInputQueryRuntime.h"
#include "DualSenseHidReader.h"

#include "ControllerIsolationInputTransport.h"
#include "ControllerIsolationReader.h"
#include "LocalControllerPolicy.h"
#include "ControllerIsolationRoutingSession.h"
#include "HidHideConfigurationAdapter.h"
#include "ViGEmOutputAdapter.h"
#if defined(WRAIL_VIIPER_VALIDATION)
#include "ViiperOutput.h"
#endif
#include "GuideInputCompatibility.h"
#include "ControllerOpenShortcut.h"

#include <windows.h>
#include <shlobj.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <condition_variable>
#include <deque>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <optional>
#include <set>
#include <stop_token>
#include <thread>
#include <utility>
#include <vector>

namespace widgetrail::isolation {
namespace {

constexpr std::uint64_t kNeutralDwellInputMilliseconds = 10;
constexpr std::uint64_t kGuideCompatibilityPollMilliseconds = 25;

[[nodiscard]] std::filesystem::path CurrentExecutable() {
    std::array<wchar_t, 32'768> path{};
    const auto length = GetModuleFileNameW(nullptr, path.data(),
                                           static_cast<DWORD>(path.size()));
    return length == 0 || length >= path.size()
        ? std::filesystem::path{}
        : std::filesystem::path(std::wstring_view(path.data(), length));
}

class LocalOutput final : public ControllerIsolationOutput {
public:
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
    LocalOutput() noexcept : adapter_(testApi_) {}
#else
    LocalOutput() noexcept : adapter_(OfficialViGEmApi()) {}
#endif
    bool SetFeedbackSignal(ControllerWakeSignal signal) noexcept override {
        adapter_.SetFeedbackSignal(signal);
        return true;
    }
    bool OpenOwnedTarget() noexcept override { return adapter_.Open(); }
    bool RevalidateOwnedTarget() noexcept override { return adapter_.RevalidateOwnedTarget(); }
    bool Submit(const GamepadState& state) noexcept override { return adapter_.Submit(state); }
    bool TakeLatestFeedback(ControllerRumbleState& state) noexcept override {
        return adapter_.TakeLatestFeedback(state);
    }
    void RemoveOwnedTarget() noexcept override { adapter_.RemoveOwnedTarget(); }
    ControllerDeviceNodeIdentity OwnedDeviceInstance() const noexcept override { return adapter_.ownedDeviceInstance(); }
private:
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
    inline static const ViGEmApi testApi_{};
#endif
    ViGEmOutputAdapter adapter_;
};

// A 25 ms UI sample can miss a complete tap. Track the selected reader's
// verified reports instead. At most one recent toggle can await the UI.
class SelectedShortcut final {
public:
    void Enable(bool enabled) noexcept {
        std::scoped_lock lock(mutex_);
        if (enabled_ == enabled) return;
        enabled_ = enabled;
        pending_.reset();
        armed_ = !held_;
    }
    void RetireReader() noexcept {
        std::scoped_lock lock(mutex_);
        pending_.reset();
        held_ = consumed_ = false;
        armed_ = true; // the next reader must pass its neutral barrier
    }
    GamepadState Observe(GamepadState state) noexcept {
        constexpr std::uint16_t mask = 0x30; // View/Menu or Create/Options
        const auto buttons = static_cast<std::uint8_t>((state.buttons & mask) >> 4);
        std::scoped_lock lock(mutex_);
        held_ = buttons != 0;
        if (!held_) consumed_ = false;
        if (enabled_ && input::ObserveViewMenuButtons(buttons, armed_, consumed_)) {
            pending_ = GetTickCount64();
            consumed_ = true;
        }
        // Keep raw readings for neutral checks. A lone View or Menu is still
        // delivered immediately, including any first press before a chord.
        if (consumed_) state.buttons &= static_cast<std::uint16_t>(~mask);
        return state;
    }
    bool Poll(bool& consumed) noexcept {
        std::scoped_lock lock(mutex_);
        consumed = consumed_;
        const auto at = std::exchange(pending_, std::nullopt);
        return at && GetTickCount64() - *at <= 250;
    }
private:
    std::mutex mutex_;
    bool enabled_{}, held_{}, consumed_{}, armed_{true};
    std::optional<ULONGLONG> pending_;
};

// A selected-reader session may retire while the enabled host keeps one game
// device. Every handoff neutralizes and discards old feedback before reuse.
class RetainedControllerOutput final : public ControllerIsolationOutput {
public:
    RetainedControllerOutput(ControllerIsolationOutput& output, SelectedShortcut& shortcut,
                             const std::atomic_bool& changing)
        : output_(output), shortcut_(shortcut), changing_(changing) {}
    void SetMap(const ControllerButtonMap& next) noexcept {
        map_ = next;
        custom_ = map_ != ControllerButtonMap{};
    }
    ~RetainedControllerOutput() override { if (open_) output_.RemoveOwnedTarget(); }
    bool OpenOwnedTarget() noexcept override {
        if (failed_) return false;
        if (!open_) open_ = output_.OpenOwnedTarget();
        if (open_ && !output_.Healthy()) return false;
        ControllerRumbleState ignored;
        (void)output_.TakeLatestFeedback(ignored);
        return open_;
    }
    bool Healthy() const noexcept override { return !failed_ && (!open_ || output_.Healthy()); }
    bool RevalidateOwnedTarget() noexcept override {
        // The reader may have disappeared before initial neutral, so there
        // need not be a virtual device yet.
        return !failed_ && (!open_ || output_.RevalidateOwnedTarget());
    }
    bool SubmitNeutral() noexcept override { return open_ && output_.SubmitNeutral(); }
    bool Submit(const GamepadState& state) noexcept override {
        if (!open_) return false;
        const auto physical = shortcut_.Observe(state);
        // A foreground change can arrive in the middle of draining a batch.
        // Stop forwarding until the owner has contained input and handed off.
        if (changing_.load(std::memory_order_acquire)) return true;
        return output_.Submit(custom_ ? map_.Apply(physical) : physical);
    }
    bool TakeLatestFeedback(ControllerRumbleState& state) noexcept override { return output_.TakeLatestFeedback(state); }
    ControllerDeviceNodeIdentity OwnedDeviceInstance() const noexcept override {
        return open_ ? output_.OwnedDeviceInstance() : ControllerDeviceNodeIdentity{};
    }
    void RemoveOwnedTarget() noexcept override {
        if (open_ && !output_.SubmitNeutral()) {
            output_.RemoveOwnedTarget();
            open_ = false;
            failed_ = true;
        }
        ControllerRumbleState ignored;
        (void)output_.TakeLatestFeedback(ignored);
    }
private:
    ControllerIsolationOutput& output_;
    SelectedShortcut& shortcut_;
    const std::atomic_bool& changing_;
    ControllerButtonMap map_{};
    bool custom_{};
    bool open_{}, failed_{};
};

class LocalQueues final : public ControllerIsolationGuideSink,
                          public ControllerIsolationHostInputSink {
public:
    SelectedShortcut shortcut;
    void SetNotify(ControllerIsolationHostSession::Notify notify, void* context) noexcept {
        notify_ = notify; context_ = context;
    }
    void NotifyPlatform() const noexcept { if (notify_) notify_(context_); }
    bool BeginInteraction() noexcept {
        std::scoped_lock l(mutex_);
        latestInput_.reset();
        return input_.BeginInteraction();
    }
    void RetireInteraction(bool retiringReader = false) noexcept {
        std::scoped_lock l(mutex_);
        input_.RetireInteraction();
        if (retiringReader) { guides_.clear(); shortcut.RetireReader(); }
        latestInput_.reset();
    }
    bool PublishInput(const GamepadState& state, std::uint64_t ordinal) noexcept override {
        std::scoped_lock l(mutex_);
        const auto routed = shortcut.Observe(state);
        if (!input_.Push(routed, ordinal)) return false;
        latestInput_ = routed;
        return true;
    }
    bool PublishGuide(bool pressed, std::uint64_t, std::uint64_t ordinal) noexcept override {
        {
            std::scoped_lock lock(mutex_);
            const auto now = GetTickCount64();
            DropExpiredGuides(now);
            if (guides_.size() == 32) return false;
            guides_.push_back({ordinal | (pressed ? 0ULL : (1ULL << 63)), now});
        }
        NotifyPlatform();
        return true;
    }
    bool Pop(GamepadState& state, std::uint32_t& remaining) noexcept {
        std::scoped_lock l(mutex_);
        const auto next = input_.TakeNext();
        if (!next) {
            // Published history and its current state share this lock, so a
            // just-consumed release cannot fall back to an older routing snapshot.
            if (latestInput_) state = *latestInput_;
            return false;
        }
        state = *next;
        remaining = static_cast<std::uint32_t>(input_.size()); return true;
    }
    std::uint64_t TakeGuide() noexcept {
        std::scoped_lock l(mutex_);
        DropExpiredGuides(GetTickCount64());
        if (guides_.empty()) return 0;
        const auto result = guides_.front().encoded; guides_.pop_front();
        return result;
    }
private:
    mutable std::mutex mutex_;
    ControllerIsolationInputEventQueue input_;
    std::optional<GamepadState> latestInput_;
    struct GuideEdge { std::uint64_t encoded, queuedAt; };
    std::deque<GuideEdge> guides_;
    void DropExpiredGuides(std::uint64_t now) noexcept {
        while (!guides_.empty() && now - guides_.front().queuedAt > 250) guides_.pop_front();
    }
    ControllerIsolationHostSession::Notify notify_{};
    void* context_{};
};

[[nodiscard]] LocalControllerProgress ConvertProgress(ControllerIsolationRoutingState state) {
    switch (state) {
    case ControllerIsolationRoutingState::WaitingForInitialNeutral: return LocalControllerProgress::AwaitingNeutral;
    case ControllerIsolationRoutingState::PreparedNeutral: return LocalControllerProgress::Preparing;
    case ControllerIsolationRoutingState::AwaitingPlaying: return LocalControllerProgress::AwaitingNeutral;
    case ControllerIsolationRoutingState::Playing: return LocalControllerProgress::Playing;
    case ControllerIsolationRoutingState::OverlayInteraction: return LocalControllerProgress::Contained;
    case ControllerIsolationRoutingState::Fault: return LocalControllerProgress::Fault;
    case ControllerIsolationRoutingState::Disabled: return LocalControllerProgress::Disabled;
    }
    return LocalControllerProgress::Fault;
}

} // namespace

struct ControllerIsolationHostSession::Impl final {
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
    std::optional<TestDependencies> test;
#endif
    std::mutex mutex;
    std::condition_variable changed;
    struct WakeSignal final {
        HANDLE value{CreateEventW(nullptr, FALSE, FALSE, nullptr)};
        WakeSignal() = default;
        WakeSignal(const WakeSignal&) = delete;
        WakeSignal& operator=(const WakeSignal&) = delete;
        ~WakeSignal() { if (value) CloseHandle(value); }
        void Set() const noexcept { if (value) SetEvent(value); }
        ControllerWakeSignal Signal() noexcept {
            return {[](void* context) noexcept { static_cast<WakeSignal*>(context)->Set(); }, this};
        }
        void Wait(DWORD timeout) const noexcept {
            if (!value || WaitForSingleObject(value, timeout) == WAIT_FAILED) Sleep(1);
        }
    } wake;
    bool feedbackSignaled{};
    std::jthread thread;
    LocalQueues queues;
    ControllerButtonMap desiredMap{};
    std::atomic_bool mapPending{};
    LocalControllerProgress progress{LocalControllerProgress::Disabled};
    GamepadState latest{};
    std::wstring diagnostic;
    std::deque<std::wstring> pendingDiagnostics;
    bool startupDone{}, desiredOverlay{};
    bool retryDiscovery{};
    unsigned failedReaderStarts{};
    std::uint32_t outputKind{1};
    ControllerKey preferred{}, selectedKey{};
    // Odd while suspended. Even an entire suspend/resume between pump calls
    // invalidates the previous reader and all of its queued input.
    std::atomic_uint64_t powerEpoch{};
    std::optional<SelectedControllerDiscoveryStatus> waitingDiscovery;
    bool preparingInput{}, activationPending{}, failurePending{}, cleanupVerified{};
    bool dualSense{};
    std::uint64_t sessionGeneration{};
    std::uint64_t desiredGeneration{}, appliedGeneration{};

    void QueueDiagnostic(std::wstring message) {
        {
            std::scoped_lock lock(mutex);
            if (pendingDiagnostics.size() >= 8) return;
            pendingDiagnostics.push_back(std::move(message));
        }
        queues.NotifyPlatform();
    }

    [[nodiscard]] std::wstring TakeDiagnosticLocked() {
        if (!pendingDiagnostics.empty()) {
            auto result = std::move(pendingDiagnostics.front());
            pendingDiagnostics.pop_front();
            return result;
        }
        return progress == LocalControllerProgress::Fault ? diagnostic : L"";
    }

    void FinishStartup(const std::wstring& message) noexcept {
        std::scoped_lock lock(mutex);
        diagnostic = message.empty() ? L"Controller isolation operation failed." : message; progress = LocalControllerProgress::Fault;
        startupDone = true; changed.notify_all();
    }

    void Run(std::stop_token stop) noexcept {
        std::wstring cleanupFailure;
        LocalOwnerLease owner;
        try {
            if (!owner.Acquire(cleanupFailure)) { FinishStartup(cleanupFailure); return; }
            RunOwned(stop, cleanupFailure);
        } catch (const std::exception&) {
            FinishStartup(L"Controller isolation setup/routing exception.");
        } catch (...) {
            FinishStartup(L"Controller isolation unexpected setup/routing exception.");
        }
        // Signal only after scoped output retirement and policy restoration.
        // The serialized platform owner joins this thread before switching input.
        bool signal{};
        {
            std::scoped_lock lock(mutex);
            cleanupVerified = cleanupFailure.empty();
            if (!cleanupVerified) {
                if (!diagnostic.empty()) diagnostic += L" ";
                diagnostic += cleanupFailure;
                progress = LocalControllerProgress::Fault;
                startupDone = true;
                changed.notify_all();
            }
            if (!stop.stop_requested() && progress == LocalControllerProgress::Fault) {
                activationPending = false;
                signal = failurePending = true;
            }
        }
        if (signal) queues.NotifyPlatform();
    }

    void RunOwned(std::stop_token stop, std::wstring& cleanupFailure) {
        const auto journalPath =
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
            test ? test->journalPath :
#endif
            LocalControllerJournalPath();
        if (journalPath.empty()) { FinishStartup(L"Controller isolation LocalAppData unavailable."); return; }
        if (std::filesystem::exists(journalPath.parent_path() / L"session.bin")) {
            FinishStartup(L"A legacy controller-isolation journal requires original recovery."); return;
        }
#if defined(WRAIL_VIIPER_VALIDATION)
        if (ViiperRetirementPending()) {
            FinishStartup(L"Windows is still removing the previous controller. Try again shortly.");
            return;
        }
#endif
        NativeLocalPolicyEffects nativeEffects;
        LocalPolicyEffects& hidhide =
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
            test ? *test->effects :
#endif
            nativeEffects;
        LocalPolicyRecord prior; bool priorFound{}; std::wstring failure;
        if (!LoadLocalPolicy(journalPath, prior, priorFound, failure) ||
            (priorFound && !RestoreLocalPolicy(journalPath, prior, hidhide, failure))) {
            FinishStartup(failure); return;
        }
        // One enablement owns one hiding journal. Reader generations may end
        // on unplug, but Windows must not expose the pad before we rediscover it.
        LocalPolicyRecord record;
        std::optional<LocalPolicyCleanup> cleanup;
        std::optional<HidHidePolicyGuard> policyGuard;
        std::optional<SelectedControllerDescriptor> selection;
        HidHideSnapshot protectedPolicy;
        std::set<std::wstring> protectedTargets;
        std::unique_ptr<ControllerIsolationOutput> ownedOutputAdapter;
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
        if (!test)
#endif
        {
            if (outputKind == 1) ownedOutputAdapter = std::make_unique<LocalOutput>();
#if defined(WRAIL_VIIPER_VALIDATION)
            else if (outputKind == 2 || outputKind == 3)
                ownedOutputAdapter = MakeViiperOutput(outputKind, stop, wake.value);
#endif
            if (!ownedOutputAdapter) { FinishStartup(L"Controller output unavailable."); return; }
        }
        ControllerIsolationOutput& adapter =
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
            test ? *test->output :
#endif
            *ownedOutputAdapter;
        feedbackSignaled = adapter.SetFeedbackSignal(wake.Signal());
        RetainedControllerOutput output(adapter, queues.shortcut, mapPending);
        // Destruction order on shutdown: neutralize and retire the reader,
        // drain GameInput queries, then unplug the virtual controller. The
        // last runtime release can wait on the unplug notification itself.
        auto queryLifetime = widgetrail::platform::RetainGameInputQueries();
        unsigned interfaceRetries{};
        for (bool first = true; !stop.stop_requested(); first = false) {
            if (!first) {
                for (unsigned wait = 0; wait < 25 && !stop.stop_requested(); ++wait) Sleep(10);
                if (stop.stop_requested()) break;
            }
            const auto epoch = powerEpoch.load();
            if (epoch & 1) continue;
            if (policyGuard && policyGuard->Changed()) {
                FinishStartup(L"Controller hiding policy changed outside WidgetRail."); return;
            }
            if (!output.Healthy()) { FinishStartup(L"Virtual controller disconnected."); return; }
            // Generation tokens change, physical identity does not. Filter during
            // enumeration too, so an earlier-sorting neighbor cannot starve us.
            const auto token = GetTickCount64() | 1;
            auto identity = selection ? selection->enrollment : SelectedControllerEnrollment{};
            identity.enrollmentToken = token;
            const auto* requested = selection ? &identity : nullptr;
            SelectedControllerDescriptor descriptor;
            const auto ownedOutput = output.OwnedDeviceInstance();
            const auto* filter = preferred == ControllerKey{} ? nullptr : &preferred;
            auto discovery =
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
                test ? (test->discover ? test->discover(test->discoveryContext, descriptor) :
                    (descriptor = test->descriptor, SelectedControllerDiscoveryStatus::Ready)) :
#endif
                DiscoverCurrentPhysicalController(token, descriptor, &ownedOutput, requested, filter);
            if (filter && *filter != descriptor.enrollment.normalizedPnpPathDigest)
                discovery = SelectedControllerDiscoveryStatus::Unavailable;
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
            // Injected discovery supplies hardware evidence, the owner issues its token.
            if (test) descriptor.enrollment.enrollmentToken = token;
#endif
            if (selection && discovery == SelectedControllerDiscoveryStatus::Ready &&
                (selection->deviceInstanceId.view() != descriptor.deviceInstanceId.view() ||
                 !SameStableControllerIdentity(*requested, descriptor.enrollment))) {
                discovery = SelectedControllerDiscoveryStatus::Unavailable;
            }
            if (discovery != SelectedControllerDiscoveryStatus::Ready) {
                // A genuinely absent device can remain asleep indefinitely.
                failedReaderStarts = 0;
                if (waitingDiscovery != discovery) {
                    waitingDiscovery = discovery;
                    QueueDiagnostic(L"Controller isolation waiting for safe discovery status=" +
                        std::to_wstring(static_cast<unsigned>(discovery)));
                }
                std::scoped_lock lock(mutex);
                latest = {}; progress = LocalControllerProgress::WaitingForController;
                startupDone = true; changed.notify_all();
                continue;
            }
            if (waitingDiscovery) {
                QueueDiagnostic(L"Controller isolation safe discovery resumed.");
                waitingDiscovery.reset();
            }
            { std::scoped_lock lock(mutex); dualSense = descriptor.enrollment.deviceFamily == NativeDualSenseFamily; }
            HidHideSnapshot before; std::uint32_t error{}; std::wstring executableDevicePath;
            const bool pathResolved =
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
                test ? (executableDevicePath = L"test-reader", true) :
#endif
                ControllerIsolationDosDevicePath(CurrentExecutable().wstring(), executableDevicePath, error);
            if (!pathResolved || !hidhide.Read(before, error)) {
                FinishStartup(L"Controller isolation HidHide preflight error=" + std::to_wstring(error)); return;
            }
            std::set<std::wstring> hideTargets{std::wstring(descriptor.deviceInstanceId.view())};
            bool resolved{};
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
            if (test) {
                hideTargets.insert(test->additionalHideTargets.begin(), test->additionalHideTargets.end());
                resolved = !test->resolveCollections || test->resolveCollections(test->collectionsContext, hideTargets);
            } else
#endif
            {
                resolved = DiscoverSelectedControllerHideTargets(descriptor.deviceInstanceId, hideTargets);
            }
            if (!resolved || (selection && hideTargets != protectedTargets)) {
                // A composite device's gamepad interface may arrive after the
                // parent. Do not forward, unhide it or adopt any new nodes.
                if (++interfaceRetries <= 8) {
                    // First startup may still be waiting on this worker. Let
                    // the UI stay responsive throughout device enumeration.
                    std::scoped_lock lock(mutex);
                    latest = {};
                    progress = LocalControllerProgress::WaitingForController;
                    startupDone = true;
                    changed.notify_all();
                    continue;
                }
                FinishStartup(L"Selected controller gamepad interfaces could not be identified safely."); return;
            }
            interfaceRetries = 0;
            if (selection) {
                LocalPolicyRecord saved;
                bool found{};
                if (before != protectedPolicy ||
                    !LoadLocalPolicy(journalPath, saved, found, failure) || !found ||
                    saved.encoded != record.encoded) {
                    FinishStartup(L"Controller isolation changed while disconnected; access must be restored.");
                    return;
                }
                if (!output.RevalidateOwnedTarget()) {
                    FinishStartup(L"Retained virtual controller identity or neutral confirmation failed.");
                    return;
                }
                QueueDiagnostic(L"Controller isolation revalidated physical device, hiding and virtual output.");
            } else {
                const auto plan = PlanHidHideApply(before, executableDevicePath, hideTargets);
                if (!plan.plan || !SaveLocalPolicy(journalPath, plan.plan->journal, record, failure)) {
                    FinishStartup(failure.empty() ? L"Controller isolation policy plan rejected." : failure); return;
                }
                cleanup.emplace(journalPath, record, hidhide, cleanupFailure);
                HidHideSnapshot observed;
                if (!hidhide.Apply(before, plan.plan->desired, observed, error) || observed != plan.plan->desired) {
                    FinishStartup(L"Controller isolation HidHide apply or verification failed error=" + std::to_wstring(error)); return;
                }
                selection = descriptor;
                protectedPolicy = std::move(observed);
                policyGuard.emplace(protectedPolicy);
                protectedTargets = std::move(hideTargets);
            }
            retryDiscovery = false;
            if (powerEpoch.load() != epoch) continue;
            // A USB import may take seconds. Never block the frontend or queue
            // physical readings while the virtual controller enumerates.
            if (outputKind > 1 && !output.OwnedDeviceInstance().valid()) {
                {
                    std::scoped_lock lock(mutex);
                    progress = LocalControllerProgress::Preparing;
                    preparingInput = startupDone = true;
                    changed.notify_all();
                }
                const auto opened = output.OpenOwnedTarget();
                { std::scoped_lock lock(mutex); preparingInput = false; }
                if (!opened) { FinishStartup(L"VIIPER controller did not become ready."); return; }
                if (powerEpoch.load() != epoch || stop.stop_requested()) continue;
            }
            RunReader(stop, descriptor, output, epoch, *policyGuard);
            if (!retryDiscovery || stop.stop_requested()) break;
            QueueDiagnostic(L"Controller isolation waiting for the same physical device with hiding retained.");
        }
    }

    void RunReader(std::stop_token stop, const SelectedControllerDescriptor& descriptor,
                   RetainedControllerOutput& output, std::uint64_t epoch, const HidHidePolicyGuard& policyGuard) {
        queues.RetireInteraction(true);
        auto ownedSource =
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
            test ? std::unique_ptr<SelectedControllerSource>{} :
#endif
            descriptor.enrollment.deviceFamily == NativeDualSenseFamily
                ? CreateDualSenseSelectedControllerReader() : CreateGameInputSelectedControllerReader();
        auto* source =
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
            test ? test->source :
#endif
            ownedSource.get();
        if (!source) { FinishStartup(L"Controller isolation reader allocation failed."); return; }
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
        if (test && test->throwAfterApply) throw std::runtime_error("injected post-apply allocation failure");
#endif
        ControllerIsolationRoutingSession routing(*source, output, queues, {}, &queues);
        routing.readerIngress().SetSignal(wake.Signal());
        if (sessionGeneration == std::numeric_limits<std::uint64_t>::max()) {
            FinishStartup(L"Controller session generation exhausted."); return;
        }
        const RoutingAuthority authority{++sessionGeneration, sessionGeneration, 1, GetTickCount64() | 1};
        auto result = routing.PrepareSession(authority, descriptor.enrollment, GetTickCount64(), true);
        if (result == ControllerIsolationRoutingResult::Waiting) {
            { std::scoped_lock lock(mutex); preparingInput = true; progress = LocalControllerProgress::AwaitingNeutral;
              latest = {}; startupDone = true; changed.notify_all(); }
            while (!stop.stop_requested() && powerEpoch.load() == epoch && !policyGuard.Changed() &&
                   result == ControllerIsolationRoutingResult::Waiting) {
                result = routing.Pump(GetTickCount64()); Sleep(1);
            }
            { std::scoped_lock lock(mutex); preparingInput = false; }
        }
        if (stop.stop_requested()) return;
        if (policyGuard.Changed()) { FinishStartup(L"Controller hiding policy changed during preparation."); return; }
        if (powerEpoch.load() != epoch) {
            retryDiscovery = true;
            return;
        }
        if (result != ControllerIsolationRoutingResult::Applied) {
            if (result == ControllerIsolationRoutingResult::ReaderUnavailable) {
                if (++failedReaderStarts >= 8) {
                    FinishStartup(L"Selected controller repeatedly enumerated without an available reader.");
                    return;
                }
                retryDiscovery = true;
                std::scoped_lock lock(mutex);
                latest = {}; progress = LocalControllerProgress::WaitingForController;
                startupDone = true; changed.notify_all();
                return;
            }
            FinishStartup(L"Controller isolation reader/output prepare failed result=" +
                std::to_wstring(static_cast<unsigned>(result))); return;
        }
        failedReaderStarts = 0;
        const bool useCompatibility = descriptor.enrollment.deviceFamily != NativeDualSenseFamily &&
            !source->HasDeviceGuide();
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
        const bool guideCompatibilityAvailable = useCompatibility && test && test->pollGuideCompatibility;
#else
        widgetrail::input::XInputGuideCompatibility guideCompatibility;
        const bool guideCompatibilityAvailable = useCompatibility && guideCompatibility.Initialize();
#endif
        bool startContained{};
        {
            std::scoped_lock lock(mutex);
            startContained = desiredOverlay;
            output.SetMap(desiredMap);
            mapPending.store(false, std::memory_order_release);
        }
        if (startContained) {
            if (!queues.BeginInteraction()) { FinishStartup(L"Controller interaction generation exhausted."); return; }
            result = routing.HoldContained(authority, GetTickCount64());
        } else {
            result = routing.CommitPlaying(authority, kNeutralDwellInputMilliseconds, GetTickCount64());
        }
        const auto startupAt = GetTickCount64();
        while (!stop.stop_requested() && powerEpoch.load() == epoch &&
               !startContained && routing.state() != ControllerIsolationRoutingState::Playing &&
               result != ControllerIsolationRoutingResult::Faulted &&
               GetTickCount64() - startupAt < 2'000) {
            result = routing.Pump(GetTickCount64()); Sleep(1);
        }
        if (routing.state() != ControllerIsolationRoutingState::Playing &&
            routing.state() != ControllerIsolationRoutingState::OverlayInteraction) {
            if (powerEpoch.load() != epoch || routing.fault() == RoutingFault::DeviceDisconnected) {
                retryDiscovery = true;
                std::scoped_lock lock(mutex);
                latest = {}; progress = LocalControllerProgress::WaitingForController;
                startupDone = true; changed.notify_all();
                return;
            }
            FinishStartup(L"Controller isolation startup neutral barrier failed."); return;
        }
        {
            std::scoped_lock lock(mutex);
            progress = ConvertProgress(routing.state());
            // One notification per successfully bound reader. Transitions
            // between playing and overlay control reuse the same reader.
            selectedKey = descriptor.enrollment.normalizedPnpPathDigest;
            activationPending = !stop.stop_requested() && powerEpoch.load() == epoch;
            startupDone = true;
            changed.notify_all();
        }
        queues.NotifyPlatform();
        QueueDiagnostic(descriptor.enrollment.deviceFamily == NativeDualSenseFamily
            ? L"Controller isolation selected native DualSense after live input verification"
            : L"Controller isolation selected physical GameInput controller");
        QueueDiagnostic(guideCompatibilityAvailable
            ? L"Controller isolation physical XInput Guide compatibility polling active cadence-ms=25"
            : L"Controller isolation physical XInput Guide compatibility polling unavailable");
        auto nextGuideCompatibilityPoll = GetTickCount64();
        std::uint64_t guideCompatibilityOrdinal{};
        std::wstring firstFailure;
        LocalControllerOwnerAction inFlight{LocalControllerOwnerAction::None};
        while (!stop.stop_requested()) {
            if (powerEpoch.load() != epoch) {
                retryDiscovery = true;
                break;
            }
            if (policyGuard.Changed()) {
                firstFailure = L"Controller hiding policy changed outside WidgetRail.";
                break;
            }
            if (!output.Healthy()) {
                firstFailure = L"Virtual controller disconnected.";
                break;
            }
            bool wantsOverlay{};
            std::uint64_t generation{};
            {
                std::scoped_lock lock(mutex);
                // Reuse the same drain, neutral report and physical-release
                // barrier as opening and closing the overlay. No UI is opened.
                if (mapPending && inFlight == LocalControllerOwnerAction::None &&
                    routing.state() == ControllerIsolationRoutingState::OverlayInteraction) {
                    output.SetMap(desiredMap);
                    mapPending.store(false, std::memory_order_release);
                }
                wantsOverlay = desiredOverlay || mapPending.load();
                generation = desiredGeneration;
            }
            const auto action = inFlight == LocalControllerOwnerAction::None
                ? DecideLocalControllerOwnerAction(ConvertProgress(routing.state()), wantsOverlay)
                : LocalControllerOwnerAction::None;
            result = ControllerIsolationRoutingResult::Applied;
            if (action == LocalControllerOwnerAction::Enter || action == LocalControllerOwnerAction::Recontain) {
                if (!queues.BeginInteraction()) {
                    firstFailure = L"Controller isolation interaction generation exhausted."; break;
                }
                result = action == LocalControllerOwnerAction::Enter
                    ? routing.EnterOverlay(authority, GetTickCount64())
                    : routing.HoldContained(authority, GetTickCount64());
            } else if (action == LocalControllerOwnerAction::Close) {
                queues.RetireInteraction();
                result = routing.CloseOverlay(authority, kNeutralDwellInputMilliseconds, GetTickCount64());
            }
            if (result != ControllerIsolationRoutingResult::Applied &&
                result != ControllerIsolationRoutingResult::Waiting) {
                retryDiscovery = routing.fault() == RoutingFault::DeviceDisconnected;
                firstFailure = L"Controller isolation local transition rejected result=" +
                    std::to_wstring(static_cast<unsigned>(result)); break;
            }
            if (action != LocalControllerOwnerAction::None &&
                result == ControllerIsolationRoutingResult::Waiting)
                inFlight = action;
            const auto now = GetTickCount64();
            result = routing.Pump(now);
            if (guideCompatibilityAvailable &&
                now >= nextGuideCompatibilityPoll) {
                nextGuideCompatibilityPoll =
                    now + kGuideCompatibilityPollMilliseconds;
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
                const auto slots = test->pollGuideCompatibility(
                    test->guideCompatibilityContext);
#else
                const auto slots = guideCompatibility.PollRisingEdges();
#endif
                if (slots != 0) {
                    (void)queues.PublishGuide(
                        true, now * 1'000, ++guideCompatibilityOrdinal);
                }
            }
            if (result == ControllerIsolationRoutingResult::Faulted) {
                retryDiscovery = routing.fault() == RoutingFault::DeviceDisconnected;
                firstFailure = L"Controller isolation routing fault=" +
                    std::to_wstring(static_cast<unsigned>(routing.fault())); break;
            }
            const bool transitionComplete =
                ((inFlight == LocalControllerOwnerAction::Enter ||
                  inFlight == LocalControllerOwnerAction::Recontain) &&
                 routing.state() == ControllerIsolationRoutingState::OverlayInteraction) ||
                (inFlight == LocalControllerOwnerAction::Close &&
                 (routing.state() == ControllerIsolationRoutingState::AwaitingPlaying ||
                  routing.state() == ControllerIsolationRoutingState::Playing));
            if (transitionComplete || result != ControllerIsolationRoutingResult::Waiting)
                inFlight = LocalControllerOwnerAction::None;
            { std::scoped_lock lock(mutex);
              const auto previous = progress;
              progress = ConvertProgress(routing.state());
              latest = routing.currentState();
              // The close barrier observes a fresh neutral without submitting
              // a physical report. Rearm when it finishes.
              if (previous == LocalControllerProgress::AwaitingNeutral &&
                  progress == LocalControllerProgress::Playing && (latest.buttons & 0x30) == 0)
                  queues.shortcut.Observe(latest);
              const bool desiredApplied = wantsOverlay
                  ? routing.state() == ControllerIsolationRoutingState::OverlayInteraction
                  : routing.state() == ControllerIsolationRoutingState::Playing ||
                    routing.state() == ControllerIsolationRoutingState::AwaitingPlaying;
              if (inFlight == LocalControllerOwnerAction::None && desiredApplied &&
                  generation == desiredGeneration)
                  appliedGeneration = generation;
              changed.notify_all(); }
            // Edge, disconnect, output feedback and overlay requests wake the
            // owner directly. Retain watchdog and Guide deadlines when idle.
            const bool steady = routing.state() == ControllerIsolationRoutingState::Playing ||
                                routing.state() == ControllerIsolationRoutingState::OverlayInteraction;
            DWORD timeout = feedbackSignaled && steady && inFlight == LocalControllerOwnerAction::None ? 20 : 1;
            if (guideCompatibilityAvailable && timeout > 1) {
                const auto current = GetTickCount64();
                if (current >= nextGuideCompatibilityPoll) continue;
                timeout = static_cast<DWORD>(std::min<std::uint64_t>(timeout, nextGuideCompatibilityPoll - current));
            }
            wake.Wait(timeout);
        }
        queues.RetireInteraction(true);
        if (routing.state() != ControllerIsolationRoutingState::Disabled) (void)routing.Stop(authority);
        std::scoped_lock lock(mutex);
        activationPending = false;
        if (retryDiscovery) {
            latest = {}; progress = LocalControllerProgress::WaitingForController;
        } else if (!firstFailure.empty()) {
            diagnostic = firstFailure;
            progress = LocalControllerProgress::Fault;
        } else {
            progress = stop.stop_requested() ? LocalControllerProgress::Disabled : LocalControllerProgress::Fault;
        }
        changed.notify_all();
    }
};

ControllerIsolationHostSession::ControllerIsolationHostSession() noexcept = default;
ControllerIsolationHostSession::~ControllerIsolationHostSession() { Stop(); }
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
ControllerIsolationHostSession::ControllerIsolationHostSession(TestDependencies dependencies)
    : impl_(std::make_unique<Impl>()) { impl_->test = std::move(dependencies); }
#endif

bool ControllerIsolationHostSession::Start(bool enabled, std::wstring& diagnostic,
    Notify notify, void* context, bool overlayVisible, std::uint32_t outputKind, ControllerKey preferred) noexcept {
    if (!enabled) return false;
    try {
        if (!impl_) impl_ = std::make_unique<Impl>();
        if (impl_->thread.joinable()) { diagnostic = L"Controller isolation already configured."; return false; }
        impl_->queues.SetNotify(notify, context);
        impl_->desiredOverlay = overlayVisible;
        impl_->outputKind = outputKind;
        impl_->preferred = preferred;
        impl_->thread = std::jthread([this](std::stop_token stop) { impl_->Run(stop); });
    } catch (...) {
        diagnostic = L"Controller isolation thread/allocation failed.";
        return false;
    }
    std::unique_lock lock(impl_->mutex);
    impl_->changed.wait(lock, [this] { return impl_->startupDone; });
    diagnostic = impl_->diagnostic;
    return impl_->progress != LocalControllerProgress::Fault &&
        impl_->progress != LocalControllerProgress::Disabled;
}

bool ControllerIsolationHostSession::PrepareOverlay(std::wstring& diagnostic) noexcept {
    if (!impl_) { diagnostic = L"Controller isolation is not configured."; return false; }
    std::unique_lock lock(impl_->mutex);
    if (impl_->progress == LocalControllerProgress::Fault) { diagnostic = impl_->diagnostic; return false; }
    impl_->desiredOverlay = true;
    const auto requestedGeneration = ++impl_->desiredGeneration;
    impl_->wake.Set();
    if (impl_->progress == LocalControllerProgress::WaitingForController ||
        impl_->preparingInput)
        return true;
    (void)impl_->changed.wait_for(lock, std::chrono::milliseconds(500), [this, requestedGeneration] {
        return (impl_->progress == LocalControllerProgress::Contained &&
                impl_->appliedGeneration == requestedGeneration) ||
               impl_->progress == LocalControllerProgress::Fault;
    });
    const bool contained = impl_->progress == LocalControllerProgress::Contained &&
        impl_->appliedGeneration == requestedGeneration && impl_->desiredOverlay;
    if (!contained) {
        impl_->desiredOverlay = false;
        ++impl_->desiredGeneration;
    }
    diagnostic = impl_->diagnostic;
    if (!contained && diagnostic.empty()) diagnostic = L"Controller isolation containment did not complete; open cancelled.";
    return contained;
}

bool ControllerIsolationHostSession::SetGameplayMap(const ControllerButtonMap& mapping) noexcept {
    if (!impl_ || !mapping.valid()) return false;
    std::scoped_lock lock(impl_->mutex);
    if (impl_->progress == LocalControllerProgress::Fault) return false;
    if (mapping == impl_->desiredMap) return true;
    impl_->desiredMap = mapping;
    impl_->mapPending.store(true, std::memory_order_release);
    impl_->wake.Set();
    return true;
}

void ControllerIsolationHostSession::SetSuspended(bool suspended) noexcept {
    if (!impl_) return;
    // All notifications enter through the serialized platform session.
    if ((impl_->powerEpoch.load() & 1) != static_cast<unsigned>(suspended)) {
        ++impl_->powerEpoch;
        impl_->wake.Set();
    }
}

ControllerKey ControllerIsolationHostSession::SelectedKey() const noexcept {
    if (!impl_) return {};
    std::scoped_lock lock(impl_->mutex);
    return impl_->progress == LocalControllerProgress::Playing || impl_->progress == LocalControllerProgress::Contained
        ? impl_->selectedKey : ControllerKey{};
}

bool ControllerIsolationHostSession::TakeFailure(bool& verified, std::wstring& diagnostic) noexcept {
    verified = false;
    if (!impl_) return false;
    std::scoped_lock lock(impl_->mutex);
    if (!std::exchange(impl_->failurePending, false)) return false;
    verified = impl_->cleanupVerified;
    diagnostic.swap(impl_->diagnostic);
    return true;
}

bool ControllerIsolationHostSession::TakeActivation() noexcept {
    if (!impl_) return false;
    std::scoped_lock lock(impl_->mutex);
    return std::exchange(impl_->activationPending, false) &&
        !(impl_->powerEpoch.load() & 1) && impl_->progress != LocalControllerProgress::Fault;
}

void ControllerIsolationHostSession::CloseOverlay() noexcept {
    if (!impl_) return;
    std::scoped_lock lock(impl_->mutex);
    impl_->desiredOverlay = false;
    ++impl_->desiredGeneration;
    impl_->wake.Set();
}

bool ControllerIsolationHostSession::Poll(ControllerIsolationHostReading& reading,
                                           std::wstring& diagnostic) noexcept {
    reading = {};
    if (!impl_) return false;
    std::scoped_lock lock(impl_->mutex);
    reading.progress = impl_->progress; reading.state = impl_->latest;
    reading.dualSense = impl_->dualSense;
    reading.queuedInput = impl_->queues.Pop(reading.state, reading.remainingInputStates);
    diagnostic = impl_->TakeDiagnosticLocked();
    return impl_->progress != LocalControllerProgress::Fault;
}

bool ControllerIsolationHostSession::PollGuide(std::uint64_t& guideEvent,
                                                std::wstring& diagnostic) noexcept {
    guideEvent = 0;
    if (!impl_) return false;
    std::scoped_lock lock(impl_->mutex);
    if (!(impl_->powerEpoch.load() & 1) && (impl_->progress == LocalControllerProgress::Playing ||
        impl_->progress == LocalControllerProgress::Contained))
        guideEvent = impl_->queues.TakeGuide();
    diagnostic = impl_->TakeDiagnosticLocked();
    return impl_->progress != LocalControllerProgress::Fault;
}

bool ControllerIsolationHostSession::active() const noexcept {
    if (!impl_) return false;
    std::scoped_lock lock(impl_->mutex);
    return LocalControllerIsolationConfigured(impl_->progress);
}

void ControllerIsolationHostSession::SetViewMenuShortcut(bool enabled) noexcept {
    if (impl_) impl_->queues.shortcut.Enable(enabled);
}

bool ControllerIsolationHostSession::PollViewMenuShortcut(bool& consumed) noexcept {
    consumed = false;
    if (!impl_ || (impl_->powerEpoch.load() & 1)) return false;
    std::scoped_lock lock(impl_->mutex);
    if (impl_->progress != LocalControllerProgress::Playing && impl_->progress != LocalControllerProgress::Contained)
        return false;
    return impl_->queues.shortcut.Poll(consumed);
}

bool ControllerIsolationHostSession::NativeShortcutButtons(std::uint16_t& buttons) const noexcept {
    buttons = 0;
    if (!impl_) return false;
    std::scoped_lock lock(impl_->mutex);
    if (impl_->progress != LocalControllerProgress::Playing &&
        impl_->progress != LocalControllerProgress::Contained && impl_->progress != LocalControllerProgress::AwaitingNeutral) return false;
    buttons = impl_->latest.buttons;
    return true;
}

void ControllerIsolationHostSession::Stop() noexcept {
    if (!impl_) return;
    if (impl_->thread.joinable()) { impl_->thread.request_stop(); impl_->wake.Set(); impl_->thread.join(); }
}

void ControllerIsolationHostSession::Reset() noexcept {
    Stop();
    impl_.reset();
}

LocalControllerProgress ControllerIsolationHostSession::progress() const noexcept {
    if (!impl_) return LocalControllerProgress::Disabled;
    std::scoped_lock lock(impl_->mutex);
    return impl_->progress;
}

} // namespace widgetrail::isolation
