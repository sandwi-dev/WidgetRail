#pragma once

#include "ControllerIsolationCore.h"
#include "ControllerIsolationReader.h"

#include <cstdint>
#include <optional>

namespace widgetrail::isolation {

class ControllerIsolationOutput : public VirtualOutputEffects {
public:
    // Set once, before the first target opens. Poll-only transports keep
    // their existing bounded feedback cadence.
    virtual bool SetFeedbackSignal(ControllerWakeSignal) noexcept { return false; }
    [[nodiscard]] virtual bool Healthy() const noexcept { return true; }
    // Called at physical reattachment, outside the report loop. A surviving
    // process or cached identity cannot by itself establish target ownership.
    [[nodiscard]] virtual bool RevalidateOwnedTarget() noexcept { return Healthy(); }
    [[nodiscard]] virtual bool OpenOwnedTarget() noexcept = 0;
    [[nodiscard]] virtual bool TakeLatestFeedback(
        ControllerRumbleState&) noexcept { return false; }
    [[nodiscard]] virtual ControllerDeviceNodeIdentity OwnedDeviceInstance() const noexcept { return {}; }
};

class ControllerIsolationGuideSink {
public:
    virtual ~ControllerIsolationGuideSink() = default;
    // Called before resuming publication after a lost input interval.
    virtual void RetireStaleInput(const GamepadState&) noexcept {}
    [[nodiscard]] virtual bool PublishGuide(
        bool pressed,
        std::uint64_t sourceTimestampMicroseconds,
        std::uint64_t ingressOrdinal) noexcept = 0;
};

class ControllerIsolationHostInputSink {
public:
    virtual ~ControllerIsolationHostInputSink() = default;
    [[nodiscard]] virtual bool PublishInput(
        const GamepadState& state,
        std::uint64_t ingressOrdinal) noexcept = 0;
};

enum class ControllerIsolationRoutingState : std::uint8_t {
    Disabled,
    WaitingForInitialNeutral,
    PreparedNeutral,
    AwaitingPlaying,
    Playing,
    OverlayInteraction,
    Fault,
};

enum class ControllerIsolationRoutingResult : std::uint8_t {
    Applied,
    Waiting,
    RejectedAuthority,
    RejectedState,
    ReaderUnavailable,
    OutputUnavailable,
    Faulted,
};

// Thin serialized execution owner. One worker routing thread calls every
// method; callbacks only publish fixed events to readerIngress(). Mode,
// neutral and barrier behavior remains owned by ControllerIsolationCore.
class ControllerIsolationRoutingSession final {
public:
    using DrainClock = std::uint64_t (*)() noexcept;
    ControllerIsolationRoutingSession(
        SelectedControllerSource& source,
        ControllerIsolationOutput& output,
        ControllerIsolationGuideSink& guideSink,
        RoutingBudgets budgets = {},
        ControllerIsolationHostInputSink* hostInputSink = nullptr,
        DrainClock drainClock = nullptr) noexcept;
    ~ControllerIsolationRoutingSession();

    [[nodiscard]] ControllerIsolationReaderIngress& readerIngress() noexcept {
        return ingress_;
    }
    [[nodiscard]] ControllerIsolationRoutingResult PrepareSession(
        const RoutingAuthority& authority,
        const SelectedControllerEnrollment& enrollment,
        std::uint64_t nowMilliseconds,
        bool waitForNeutral = false) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult CommitPlaying(
        const RoutingAuthority& authority,
        std::uint64_t measuredP99ReadingIntervalMilliseconds,
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult EnterOverlay(
        const RoutingAuthority& authority,
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult CloseOverlay(
        const RoutingAuthority& authority,
        std::uint64_t measuredP99ReadingIntervalMilliseconds,
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult HoldContained(
        const RoutingAuthority& authority,
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult Pump(
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult Stop(
        const RoutingAuthority& authority) noexcept;

    [[nodiscard]] ControllerIsolationRoutingState state() const noexcept {
        return state_;
    }
    // One transition and the following Pump can drain different batches
    // before the owner reads diagnostics. Preserve the recovered one.
    struct RecoveryTiming {
        std::size_t depth{};
        std::uint64_t ageMs{}, atMs{}, sampleMs{};
        ControllerIsolationRoutingState state{};
    };
    [[nodiscard]] RecoveryTiming lastRecovery() const noexcept { return lastRecovery_; }
    [[nodiscard]] std::uint64_t recoveries() const noexcept { return recoveries_; }
    [[nodiscard]] std::uint64_t lastDrainAge() const noexcept { return lastDrainAge_; }
    [[nodiscard]] std::size_t lastDepth() const noexcept { return lastDepth_; }
    [[nodiscard]] bool futureReading() const noexcept { return futureReading_; }
    [[nodiscard]] RoutingFault fault() const noexcept { return core_.fault(); }
    [[nodiscard]] const wchar_t* failureStage() const noexcept { return failureStage_ ? failureStage_ : L"none"; }
    [[nodiscard]] ControllerReaderFault readerFault() const noexcept { return readerFault_; }
    [[nodiscard]] GamepadState currentState() const noexcept {
        return committedState_;
    }

private:
    enum class PendingTransitionKind : std::uint8_t {
        CommitPlaying,
        EnterOverlay,
        CloseOverlay,
    };

    struct PendingTransition final {
        PendingTransitionKind kind{PendingTransitionKind::CommitPlaying};
        std::uint64_t barrierIngressOrdinal{};
        std::uint64_t measuredP99ReadingIntervalMilliseconds{};
    };

    enum class DrainIngressResult : std::uint8_t {
        Complete,
        Waiting,
        Faulted,
    };

    [[nodiscard]] ControllerIsolationRoutingResult FinishPreparation(
        const DeviceReading& initial, std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult WaitForInitialNeutral(
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] std::optional<DeviceReading> MapCurrent(
        const SelectedControllerCurrent& current) noexcept;
    [[nodiscard]] std::optional<DeviceReading> MapEvent(
        const ControllerReaderEvent& event) noexcept;
    [[nodiscard]] std::optional<DeviceReading> SampleCurrentFence() noexcept;
    [[nodiscard]] DrainIngressResult DrainIngressThrough(
        std::uint64_t barrierIngressOrdinal,
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] bool ProcessIngressEvent(
        const ControllerReaderEvent& event) noexcept;
    [[nodiscard]] bool DrainCore(std::uint64_t& nowMilliseconds) noexcept;
    [[nodiscard]] bool RecoverExpiredBatch(std::uint64_t& nowMilliseconds) noexcept;
    [[nodiscard]] bool DrainFeedback() noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult BeginTransition(
        PendingTransitionKind kind,
        std::uint64_t measuredP99ReadingIntervalMilliseconds,
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] ControllerIsolationRoutingResult ContinueTransition(
        std::uint64_t nowMilliseconds) noexcept;
    [[nodiscard]] bool ExactAuthority(
        const RoutingAuthority& authority) const noexcept;
    [[nodiscard]] SelectedDeviceIdentity CoreDeviceIdentity(
        const SelectedControllerEnrollment& enrollment) const;
    void Fail(const wchar_t* stage) noexcept;
    const wchar_t* failureStage_{};
    ControllerReaderFault readerFault_{};

    SelectedControllerSource& source_;
    ControllerIsolationOutput& output_;
    ControllerIsolationGuideSink& guideSink_;
    ControllerIsolationHostInputSink* hostInputSink_{};
    DrainClock drainClock_{};
    ControllerIsolationReaderIngress ingress_;
    RoutingBudgets budgets_;
    ControllerIsolationCore core_;
    RoutingAuthority authority_{};
    SelectedControllerEnrollment enrollment_{};
    ControllerIsolationRoutingState state_{
        ControllerIsolationRoutingState::Disabled};
    std::optional<std::uint64_t> lastSourceTimestamp_;
    std::optional<GamepadState> lastSourceState_;
    std::optional<std::uint64_t> sampledFenceTimestamp_;
    // Only stale recovery retires Guide history. Routine close/neutral
    // samples must not suppress an independently arriving Guide tap.
    std::uint64_t retiredGuideThroughTimestamp_{};
    std::optional<GamepadState> sampledFenceState_;
    std::optional<std::uint64_t> producerPendingSinceMilliseconds_;
    std::optional<std::uint64_t> ordinaryDrainBarrierOrdinal_;
    std::optional<PendingTransition> pendingTransition_;
    bool lastSourceConnected_{};
    std::uint64_t lastReadingOrdinal_{};
    std::uint64_t lastConsumedIngressOrdinal_{};
    // Stage notifications until the entire barrier, including a suspended
    // producer's suffix, has passed the same clock check as gameplay output.
    struct Publication {
        ControllerReaderEventKind kind;
        std::uint64_t timestamp, observedAt, ordinal;
        GamepadState state;
    };
    std::array<Publication, ControllerReaderCapacity> publications_{};
    std::size_t publicationCount_{}, lastDepth_{};
    GamepadState committedState_{};
    std::optional<std::uint64_t> oldestQueued_;
    std::uint64_t newestQueued_{};
    std::uint64_t recoveries_{}, lastDrainAge_{};
    RecoveryTiming lastRecovery_{};
    bool futureReading_{};
    bool outputOwned_{};
};

} // namespace widgetrail::isolation
