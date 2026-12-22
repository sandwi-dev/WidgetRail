#include "../../src/OverlayPlatformInterop/ControllerIsolationRoutingSession.h"

#include <chrono>
#include <cstdlib>
#include <functional>
#include <iostream>
#include <thread>
#include <utility>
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

void WaitForReservedProducer(ControllerIsolationRoutingSession& session) {
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(2);
    while (!session.readerIngress().ProducerPausedForTest() &&
           std::chrono::steady_clock::now() < deadline)
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    Check(session.readerIngress().ProducerPausedForTest(),
          "routing fixture pauses an actual producer after ticket reservation");
}

RoutingAuthority Authority(const std::uint64_t generation = 1) {
    return {generation, generation + 10, generation + 20, generation + 30};
}

SelectedControllerEnrollment Enrollment(const std::uint8_t seed = 1) {
    SelectedControllerEnrollment result;
    result.enrollmentToken = seed;
    result.deviceId[0] = seed;
    result.deviceRootId[0] = static_cast<std::uint8_t>(seed + 1);
    result.containerId[0] = static_cast<std::uint8_t>(seed + 2);
    result.normalizedPnpPathDigest[0] =
        static_cast<std::uint8_t>(seed + 3);
    result.vendorId = 0x045E;
    result.productId = static_cast<std::uint16_t>(0x0200 + seed);
    result.deviceFamily = 1;
    result.connected = true;
    result.gamepadSupported = true;
    return result;
}

struct FakeSource final : SelectedControllerSource {
    SelectedControllerPrepareStatus prepareStatus{
        SelectedControllerPrepareStatus::Ready};
    SelectedControllerCurrent current{100, 0, {}, true};
    ControllerIsolationReaderIngress* ingress{};
    int prepareCalls{};
    int sampleCalls{};
    int stopCalls{};
    bool rumbleSupported{true};
    int rumbleCalls{};
    bool SupportsRumble() const noexcept override { return rumbleSupported; }
    bool ApplyRumble(const ControllerRumbleState&) noexcept override { ++rumbleCalls; return false; }
    std::function<void()> duringSample;

    SelectedControllerPrepareStatus Prepare(
        const SelectedControllerEnrollment& enrollment,
        ControllerIsolationReaderIngress& value,
        SelectedControllerEnrollment& preparedEnrollment) noexcept override {
        ++prepareCalls;
        preparedEnrollment = {};
        if (prepareStatus == SelectedControllerPrepareStatus::Ready) {
            ingress = &value;
            preparedEnrollment = enrollment;
        }
        return prepareStatus;
    }

    bool SampleCurrent(SelectedControllerCurrent& value) noexcept override {
        ++sampleCalls;
        if (duringSample) {
            auto callback = std::move(duringSample);
            callback();
        }
        value = current;
        return current.connected;
    }

    void Stop() noexcept override {
        ++stopCalls;
        ingress = nullptr;
    }

    bool Publish(
        const ControllerReaderEventKind kind,
        const std::uint64_t timestamp,
        const std::uint64_t observedAt,
        const GamepadState& state = {},
        const bool connected = true) noexcept {
        return ingress && ingress->Publish(
            kind, timestamp, observedAt, state, connected);
    }
};

struct FakeOutput final : ControllerIsolationOutput {
    bool openSucceeds{true};
    bool submitSucceeds{true};
    int opens{};
    int removals{};
    std::vector<GamepadState> reports;
    bool feedbackPending{};
    bool TakeLatestFeedback(ControllerRumbleState& feedback) noexcept override {
        if (!feedbackPending) return false;
        feedbackPending = false; feedback.lowFrequency = .5F; return true;
    }

    bool OpenOwnedTarget() noexcept override {
        ++opens;
        return openSucceeds;
    }

    bool Submit(const GamepadState& state) noexcept override {
        reports.push_back(state);
        return submitSucceeds;
    }

    void RemoveOwnedTarget() noexcept override { ++removals; }
};

struct GuideEvent final {
    bool pressed{};
    std::uint64_t timestamp{};
    std::uint64_t ordinal{};
};

struct FakeGuideSink final : ControllerIsolationGuideSink {
    bool accepts{true};
    std::vector<GuideEvent> events;
    std::size_t retired{};
    void RetireStaleInput(const GamepadState&) noexcept override {
        ++retired;
        events.clear();
    }

    bool PublishGuide(
        const bool pressed,
        const std::uint64_t timestamp,
        const std::uint64_t ordinal) noexcept override {
        if (!accepts) return false;
        events.push_back({pressed, timestamp, ordinal});
        return true;
    }
};

struct HostInputEvent final {
    GamepadState state{};
    std::uint64_t ordinal{};
};

struct FakeHostInputSink final : ControllerIsolationHostInputSink {
    std::vector<HostInputEvent> events;
    bool accepts{true};
    bool PublishInput(
        const GamepadState& state,
        const std::uint64_t ordinal) noexcept override {
        if (!accepts) return false;
        events.push_back({state, ordinal});
        return true;
    }
};

void Prepare(
    ControllerIsolationRoutingSession& session,
    const RoutingAuthority& authority,
    const SelectedControllerEnrollment& enrollment,
    FakeSource& source,
    FakeOutput& output) {
    Check(session.PrepareSession(authority, enrollment, 0) ==
              ControllerIsolationRoutingResult::Applied,
          "explicit preparation admits exact selected-device authority");
    Check(session.state() == ControllerIsolationRoutingState::PreparedNeutral &&
              source.prepareCalls == 1 && source.sampleCalls == 1 &&
              output.opens == 1 && output.reports.size() == 2 &&
              output.reports[0] == GamepadState{} &&
              output.reports[1] == GamepadState{},
          "preparation acquires input before output and publishes neutral only");
}

void PumpCannotActivateDormantRouting() {
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    Check(session.Pump(1) ==
                  ControllerIsolationRoutingResult::RejectedState,
          "pump cannot activate a disabled routing session");
    Check(source.prepareCalls == 0 && output.opens == 0 &&
              output.reports.empty(),
          "no GameInput or virtual target owner runs before PrepareSession");
}

void PreparationFailsBeforeOutputForUntrustedDevice() {
    const auto authority = Authority();
    auto enrollment = Enrollment();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession invalid{source, output, guide};
    enrollment.knownVirtualOutput = true;
    Check(invalid.PrepareSession(authority, enrollment, 0) ==
              ControllerIsolationRoutingResult::RejectedAuthority &&
              source.prepareCalls == 0 && output.opens == 0,
          "known virtual output cannot reach reader or output acquisition");

    source.prepareStatus = SelectedControllerPrepareStatus::IdentityMismatch;
    ControllerIsolationRoutingSession mismatch{source, output, guide};
    Check(mismatch.PrepareSession(authority, Enrollment(), 0) ==
              ControllerIsolationRoutingResult::ReaderUnavailable &&
              source.prepareCalls == 1 && output.opens == 0 &&
              mismatch.state() == ControllerIsolationRoutingState::Fault,
          "reader identity mismatch fails before virtual target creation");

    FakeSource ready;
    FakeOutput unavailable;
    unavailable.openSucceeds = false;
    ControllerIsolationRoutingSession noOutput{ready, unavailable, guide};
    Check(noOutput.PrepareSession(authority, Enrollment(), 0) ==
              ControllerIsolationRoutingResult::OutputUnavailable &&
              ready.prepareCalls == 1 && ready.stopCalls == 1 &&
              unavailable.opens == 1,
          "output creation happens only after exact reader preparation");

    FakeSource heldSource;
    heldSource.current.state.buttons = 0x1000;
    FakeOutput heldOutput;
    ControllerIsolationRoutingSession held{heldSource, heldOutput, guide};
    Check(held.PrepareSession(authority, Enrollment(), 0) ==
              ControllerIsolationRoutingResult::RejectedState &&
              heldSource.prepareCalls == 1 && heldOutput.opens == 0,
          "existing neutral policy rejects held input before target creation");
}

void SampleFenceContainsOnlyPreFenceHistory() {
    const auto authority = Authority();
    const auto enrollment = Enrollment();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    GamepadState held;
    held.buttons = 0x1000;
    source.duringSample = [&] {
        Check(source.Publish(
                  ControllerReaderEventKind::Reading, 99, 0, held),
              "sample-race fixture publishes its delayed pre-fence callback");
    };
    Prepare(session, authority, enrollment, source, output);
    Check(session.Pump(0) == ControllerIsolationRoutingResult::Applied &&
              session.state() == ControllerIsolationRoutingState::PreparedNeutral,
          "delayed callback older than prepared current is contained without fault");
    Check(session.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(20) == ControllerIsolationRoutingResult::Applied,
          "cached exact neutral remains valid after pre-fence history is contained");
    Check(source.Publish(
              ControllerReaderEventKind::Reading, 101, 21, held) &&
              session.Pump(21) == ControllerIsolationRoutingResult::Applied &&
              output.reports.back() == held,
          "a real post-fence edge is preserved and forwarded after resume");
    Check(session.EnterOverlay(authority, 22) ==
              ControllerIsolationRoutingResult::Applied,
          "sample-fence fixture re-enters contained interaction");
    source.current = {110, 23, {}, true};
    Check(session.CloseOverlay(authority, 10, 23) ==
              ControllerIsolationRoutingResult::Waiting &&
              source.Publish(
                  ControllerReaderEventKind::Reading, 109, 22, held) &&
              session.Pump(43) == ControllerIsolationRoutingResult::Applied &&
              session.state() == ControllerIsolationRoutingState::Playing,
          "callback arriving after close but older than its current sample is contained");
    Check(source.Publish(
              ControllerReaderEventKind::Reading, 111, 44, held) &&
              session.Pump(44) == ControllerIsolationRoutingResult::Applied &&
              output.reports.back() == held,
          "post-close reading newer than the sample fence is still forwarded");
}

void TotalOrderPreservesGameplayAndContainsOverlayInput() {
    const auto authority = Authority();
    const auto enrollment = Enrollment();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    Prepare(session, authority, enrollment, source, output);
    Check(session.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(19) == ControllerIsolationRoutingResult::Waiting &&
              session.Pump(20) == ControllerIsolationRoutingResult::Applied &&
              session.state() == ControllerIsolationRoutingState::Playing,
          "commit waits for the existing bounded neutral dwell before play");

    GamepadState a;
    a.buttons = 0x1000;
    Check(source.Publish(ControllerReaderEventKind::Reading, 101, 21, a) &&
              session.Pump(21) == ControllerIsolationRoutingResult::Applied &&
              output.reports.back() == a,
          "playing forwards the exact admitted selected-controller reading");
    Check(source.Publish(
              ControllerReaderEventKind::GuidePressed, 102, 22) &&
              source.Publish(
                  ControllerReaderEventKind::GuideReleased, 103, 22) &&
              session.Pump(22) == ControllerIsolationRoutingResult::Applied &&
              guide.events.size() == 2 && guide.events[0].pressed &&
              !guide.events[1].pressed &&
              guide.events[0].ordinal < guide.events[1].ordinal,
          "Guide remains a passive ordered signal outside gamepad output");

    GamepadState b;
    b.buttons = 0x2000;
    Check(source.Publish(ControllerReaderEventKind::Reading, 104, 23, b) &&
              session.EnterOverlay(authority, 23) ==
                  ControllerIsolationRoutingResult::Applied &&
              session.state() ==
                  ControllerIsolationRoutingState::OverlayInteraction &&
              output.reports.size() >= 2 &&
              output.reports[output.reports.size() - 2] == b &&
              output.reports.back() == GamepadState{},
          "pre-command input drains before the enter barrier then output neutralizes");

    const auto reportsAtOverlayEntry = output.reports.size();
    GamepadState x;
    x.buttons = 0x4000;
    Check(source.Publish(ControllerReaderEventKind::Reading, 105, 24, x) &&
              session.Pump(24) == ControllerIsolationRoutingResult::Applied &&
              output.reports.size() == reportsAtOverlayEntry,
          "overlay interaction observes input without forwarding it to the game");

    source.current = {105, 24, x, true};
    Check(session.CloseOverlay(authority, 10, 25) ==
              ControllerIsolationRoutingResult::Waiting,
          "close captures the exact held state without synthesizing release");
    source.current = {106, 26, {}, true};
    Check(source.Publish(
              ControllerReaderEventKind::Reading, 106, 26) &&
              session.Pump(26) == ControllerIsolationRoutingResult::Waiting &&
              source.Publish(
                  ControllerReaderEventKind::Reading, 107, 46) &&
              session.Pump(46) == ControllerIsolationRoutingResult::Applied &&
              session.state() == ControllerIsolationRoutingState::Playing,
          "queued neutral readings resume only after the bounded dwell");
    GamepadState y;
    y.buttons = 0x8000;
    Check(source.Publish(ControllerReaderEventKind::Reading, 108, 47, y) &&
              session.Pump(47) == ControllerIsolationRoutingResult::Applied &&
              output.reports.back() == y,
          "post-barrier input resumes without replaying contained input");
    Check(session.Stop(authority) == ControllerIsolationRoutingResult::Applied &&
              output.removals == 1 && source.stopCalls == 1,
          "explicit stop retires only the owned output and selected source");
}

void LocalRoutingDisconnectAndSinkFailuresRetireOwnedTarget() {
    const auto authority = Authority();
    const auto enrollment = Enrollment();
    FakeSource containedSource;
    FakeOutput containedOutput;
    FakeGuideSink containedGuide;
    ControllerIsolationRoutingSession contained{
        containedSource, containedOutput, containedGuide};
    Prepare(contained, authority, enrollment, containedSource, containedOutput);
    Check(contained.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              contained.Pump(20) == ControllerIsolationRoutingResult::Applied &&
              contained.EnterOverlay(authority, 21) ==
                  ControllerIsolationRoutingResult::Applied &&
              contained.Pump(10'000) == ControllerIsolationRoutingResult::Applied &&
              contained.state() == ControllerIsolationRoutingState::OverlayInteraction &&
              containedOutput.removals == 0 &&
              containedOutput.reports.back() == GamepadState{},
          "healthy contained routing remains neutral without heartbeat renewal");

    FakeSource disconnectSource;
    FakeOutput disconnectOutput;
    FakeGuideSink disconnectGuide;
    ControllerIsolationRoutingSession disconnect{
        disconnectSource, disconnectOutput, disconnectGuide};
    Prepare(
        disconnect, authority, enrollment, disconnectSource,
        disconnectOutput);
    Check(disconnectSource.Publish(
              ControllerReaderEventKind::Disconnected, 101, 1, {}, false) &&
              disconnect.Pump(1) == ControllerIsolationRoutingResult::Faulted &&
              disconnectOutput.removals == 1,
          "selected-device disconnect retires the exact owned target");

    FakeSource sinkSource;
    FakeOutput sinkOutput;
    FakeGuideSink sinkGuide;
    sinkGuide.accepts = false;
    ControllerIsolationRoutingSession sink{sinkSource, sinkOutput, sinkGuide};
    Prepare(sink, authority, enrollment, sinkSource, sinkOutput);
    Check(sinkSource.Publish(
              ControllerReaderEventKind::GuidePressed, 101, 1) &&
              sink.Pump(1) == ControllerIsolationRoutingResult::Faulted &&
              sinkOutput.removals == 1,
          "bounded Guide transport pressure cannot silently drop a signal");
}

void ConflictingSourceTimestampFailsClosed() {
    const auto authority = Authority();
    const auto enrollment = Enrollment();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    Prepare(session, authority, enrollment, source, output);
    GamepadState changed;
    changed.buttons = 0x1000;
    Check(source.Publish(
              ControllerReaderEventKind::Reading, 100, 1, changed) &&
              session.Pump(1) == ControllerIsolationRoutingResult::Faulted &&
              output.removals == 1,
          "one source timestamp cannot authorize two different states");
}

void ReservedProducerDefersBarrierAndCachedNeutral() {
    const auto authority = Authority();
    const auto enrollment = Enrollment();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    Prepare(session, authority, enrollment, source, output);
    Check(session.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(20) == ControllerIsolationRoutingResult::Applied,
          "producer-pause fixture reaches Playing");

    GamepadState held;
    held.buttons = 0x1000;
    session.readerIngress().PauseNextProducerForTest();
    bool published{};
    std::thread producer([&] {
        published = source.Publish(
            ControllerReaderEventKind::Reading, 101, 21, held);
    });
    WaitForReservedProducer(session);
    const auto reportsBeforeEnter = output.reports.size();
    Check(session.EnterOverlay(authority, 21) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.state() == ControllerIsolationRoutingState::Playing &&
              output.reports.size() == reportsBeforeEnter,
          "EnterOverlay remains pending without an early neutral or applied result");
    Check(session.Pump(22) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.state() == ControllerIsolationRoutingState::Playing,
          "pending producer yields to the serialized owner without false fault");
    session.readerIngress().ReleaseProducerForTest();
    producer.join();
    Check(published &&
              session.Pump(23) ==
                  ControllerIsolationRoutingResult::Applied &&
              session.state() ==
                  ControllerIsolationRoutingState::OverlayInteraction &&
              output.reports[output.reports.size() - 2] == held &&
              output.reports.back() == GamepadState{},
          "pre-barrier reading drains before neutral and Enter becomes applied");

    source.current = {102, 24, {}, true};
    Check(session.CloseOverlay(authority, 10, 24) ==
              ControllerIsolationRoutingResult::Waiting,
          "close enters its neutral wait");
    Check(source.Publish(
              ControllerReaderEventKind::Reading, 103, 25, {}),
          "a neutral prefix is published inside the next drain barrier");
    session.readerIngress().PauseNextProducerForTest();
    bool secondPublished{};
    std::thread secondProducer([&] {
        secondPublished = source.Publish(
            ControllerReaderEventKind::Reading, 104, 26, held);
    });
    WaitForReservedProducer(session);
    Check(session.Pump(44) == ControllerIsolationRoutingResult::Waiting &&
              session.state() == ControllerIsolationRoutingState::AwaitingPlaying,
          "neutral prefix cannot resume while a held suffix is unpublished");
    session.readerIngress().ReleaseProducerForTest();
    secondProducer.join();
    source.current = {104, 26, held, true};
    Check(secondPublished &&
              session.Pump(45) == ControllerIsolationRoutingResult::Waiting &&
              session.state() == ControllerIsolationRoutingState::AwaitingPlaying,
          "completed barrier evaluates its final held reading without transient resume");
}

void PendingEnterCanBeRecontainedOnHostLoss() {
    const auto authority = Authority();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    Prepare(session, authority, Enrollment(), source, output);
    Check(session.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(20) == ControllerIsolationRoutingResult::Applied,
          "host-loss fixture reaches Playing");
    session.readerIngress().PauseNextProducerForTest();
    bool published{};
    GamepadState held;
    held.buttons = 0x1000;
    std::thread producer([&] {
        published = source.Publish(
            ControllerReaderEventKind::Reading, 101, 21, held);
    });
    WaitForReservedProducer(session);
    Check(session.EnterOverlay(authority, 21) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.HoldContained(authority, 22) ==
                  ControllerIsolationRoutingResult::Applied &&
              session.state() ==
                  ControllerIsolationRoutingState::OverlayInteraction &&
              output.reports.back() == GamepadState{},
          "uncertain host loss cancels queued entry and keeps output contained");
    session.readerIngress().ReleaseProducerForTest();
    producer.join();
    Check(published && session.Pump(23) ==
              ControllerIsolationRoutingResult::Applied &&
              output.reports.back() == GamepadState{},
          "late reserved input remains host-only after recontainment");
}

void ControlTrafficCannotStarveReadingPump() {
    const auto authority = Authority();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    Prepare(session, authority, Enrollment(), source, output);
    Check(session.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(20) == ControllerIsolationRoutingResult::Applied,
          "control-traffic fixture reaches Playing");
    GamepadState down;
    down.buttons = 0x2000;
    Check(source.Publish(
              ControllerReaderEventKind::Reading, 101, 21, down),
          "reading is queued before the synthetic request stream");
    for (std::uint64_t request = 0; request < 64; ++request) {
        Check(session.Pump(21 + request) ==
                      ControllerIsolationRoutingResult::Applied,
              "local routing remains live while UI work is not polling input");
    }
    Check(output.reports.back() == down,
          "one admitted reading cannot be starved by ready control requests");
}

void StuckProducerFaultsOnlyAfterRealQueueAge() {
    const auto authority = Authority();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    ControllerIsolationRoutingSession session{source, output, guide};
    Prepare(session, authority, Enrollment(), source, output);
    Check(session.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(20) == ControllerIsolationRoutingResult::Applied,
          "stuck-producer fixture reaches Playing");
    session.readerIngress().PauseNextProducerForTest();
    bool published{};
    std::thread producer([&] {
        published = source.Publish(
            ControllerReaderEventKind::Reading, 101, 21);
    });
    WaitForReservedProducer(session);
    Check(session.EnterOverlay(authority, 21) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(121) == ControllerIsolationRoutingResult::Waiting &&
              session.state() == ControllerIsolationRoutingState::Playing,
          "reserved producer remains pending through the exact queue-age budget");
    Check(session.Pump(122) == ControllerIsolationRoutingResult::Faulted &&
              output.removals == 1,
          "final acquire check faults only after the real queue-age budget");
    session.readerIngress().ReleaseProducerForTest();
    producer.join();
    Check(published,
          "paused callback can retire after the session has failed closed");
}

void ReadingAgeUsesTheCompletedBarrier() {
    for (const auto observed : {21u, 22u, 123u}) {
        FakeSource source; FakeOutput output; FakeGuideSink guide;
        static std::uint64_t clock;
        clock = 0;
        ControllerIsolationRoutingSession session{source, output, guide, {}, nullptr,
            []() noexcept { return clock; }};
        const auto authority = Authority();
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == ControllerIsolationRoutingResult::Waiting,
              "clock fixture starts neutral dwell");
        clock = 20;
        Check(session.Pump(20) == ControllerIsolationRoutingResult::Applied, "clock fixture enters gameplay");
        clock = 122;
        Check(source.Publish(ControllerReaderEventKind::Reading, 101, observed, GamepadState{1}), "publish timed report");
        const auto result = session.Pump(21);
        if (observed == 22) {
            Check(result == ControllerIsolationRoutingResult::Applied && output.reports.back().buttons == 1,
                  "report published after pump start remains valid at the exact age bound");
        } else {
            Check(result == ControllerIsolationRoutingResult::Faulted &&
                  session.fault() == RoutingFault::StaleQueuedReading &&
                  std::wstring_view(session.failureStage()) == L"drain-core",
                  "expired and future reports still fault after the drain clock advances");
        }
    }
}

void RecoverExpiredIngress() {
    using Result = ControllerIsolationRoutingResult;
    using State = ControllerIsolationRoutingState;
    using Event = ControllerReaderEventKind;
    const auto authority = Authority();
    const GamepadState held{0x1000}, stick{0, 0, 0, 24576};
    for (const auto control : {held, stick}) {
        FakeSource source; FakeOutput output; FakeGuideSink guide; FakeHostInputSink host;
        ControllerIsolationRoutingSession session{source, output, guide, {}, &host};
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting &&
              session.Pump(20) == Result::Applied, "begin steady gameplay");
        Check(source.Publish(Event::Reading, 101, 21, control) &&
              session.Pump(21) == Result::Applied && output.reports.back() == control,
              "press before a stall");
        const auto reports = output.reports.size();
        source.current = {103, 175, control, true};
        Check(source.Publish(Event::Reading, 102, 22, {}) &&
              source.Publish(Event::Reading, 103, 173, control) &&
              session.Pump(175) == Result::Applied && output.reports.size() == reports &&
              session.state() == State::Playing && session.recoveries() == 1,
              "unchanged held state after stall is neither released nor repeated");
        source.current = {104, 320, {}, true};
        Check(source.Publish(Event::Reading, 104, 180, {}) &&
              session.Pump(320) == Result::Waiting && session.state() == State::AwaitingPlaying &&
              output.reports.back() == GamepadState{} && output.removals == 0,
              "a lost release immediately clears output even without another report");
        Check(session.Pump(339) == Result::Waiting && session.Pump(340) == Result::Applied &&
              session.state() == State::Playing && output.opens == 1, "same slot resumes after neutral dwell");
        Check(session.EnterOverlay(authority, 341) == Result::Applied, "enter recovered overlay");
        source.current = {107, 520, control, true};
        Check(source.Publish(Event::GuidePressed, 105, 342) &&
              source.Publish(Event::Reading, 106, 343, control) &&
              source.Publish(Event::Reading, 107, 344, control) &&
              session.Pump(520) == Result::Applied && guide.events.empty() && host.events.empty() &&
              guide.retired == 3 && session.state() == State::OverlayInteraction &&
              session.currentState() == control, "retire stale guide and overlay edges, retain physical fence");
        source.current = {108, 521, {}, true};
        Check(source.Publish(Event::Reading, 108, 521, {}) && session.Pump(521) == Result::Applied &&
              source.Publish(Event::Reading, 109, 522, control) && session.Pump(522) == Result::Applied &&
              host.events.size() == 2 && host.events.back().state == control &&
              output.reports.back() == GamepadState{}, "fresh press after recovery delivered once, game stays neutral");
        source.current = {110, 700, {}, true};
        Check(source.Publish(Event::Reading, 110, 523, {}) &&
              session.CloseOverlay(authority, 10, 700) == Result::Waiting &&
              session.Pump(720) == Result::Applied && output.removals == 0 && output.opens == 1,
              "closing during another stall preserves normal release dwell");
        source.current = {111, 900, control, true};
        Check(source.Publish(Event::Reading, 111, 722, control) &&
              session.EnterOverlay(authority, 900) == Result::Applied &&
              session.state() == State::OverlayInteraction && output.reports.back() == GamepadState{},
              "opening during a stale gameplay press remains contained");
    }
    for (int failure = 0; failure < 5; ++failure) {
        FakeSource source; FakeOutput output; FakeGuideSink guide;
        ControllerIsolationRoutingSession session{source, output, guide};
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting &&
              session.Pump(20) == Result::Applied, "begin fail-closed fixture");
        Check(source.Publish(Event::Reading, 101, 21, held), "seed expired press");
        source.current = {101, 150, held, true};
        if (failure == 0) source.current.connected = false;
        if (failure == 1) source.current.observedAtMilliseconds = 21;
        if (failure == 2) output.submitSucceeds = false;
        if (failure == 3) {
            Check(source.Publish(Event::Reading, 102, 160, {}), "future suffix");
            source.current = {102, 150, {}, true};
        }
        if (failure == 4) Check(source.Publish(Event::GuidePressed, 102, 160), "future Guide suffix");
        Check(session.Pump(150) == Result::Faulted && output.removals == 1 &&
              session.recoveries() == 0, "invalid recovery never resumes gameplay");
        if (failure == 4)
            Check(session.lastDepth() == 1 && session.futureReading() && session.lastDrainAge() == 10,
                "a future Guide callback reports its own lead and the current queued reading count");
    }
}

void RecoveryDwellRequiresContinuousNeutral() {
    using Result = ControllerIsolationRoutingResult;
    using State = ControllerIsolationRoutingState;
    using Event = ControllerReaderEventKind;
    const auto authority = Authority();
    for (const auto input : {GamepadState{0x1000}, GamepadState{0, 220}, GamepadState{0, 0, 0, 26000}}) {
        FakeSource source; FakeOutput output; FakeGuideSink guide;
        ControllerIsolationRoutingSession session{source, output, guide};
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting &&
            session.Pump(20) == Result::Applied, "begin release barrier fixture");
        Check(source.Publish(Event::Reading, 101, 21, input) &&
            session.Pump(21) == Result::Applied && output.reports.back() == input,
            "apply held control before display stall");
        source.current = {102, 150, {}, true};
        Check(source.Publish(Event::Reading, 102, 22, {}) &&
            session.Pump(150) == Result::Waiting && session.recoveries() == 1 &&
            output.reports.back() == GamepadState{}, "neutralize after expired release");
        // Both events were produced in the same drain barrier. The final
        // neutral report alone does not establish an uninterrupted dwell.
        source.current = {104, 170, {}, true};
        Check(source.Publish(Event::Reading, 103, 166, input) &&
            source.Publish(Event::Reading, 104, 170, {}) &&
            session.Pump(170) == Result::Waiting && session.state() == State::AwaitingPlaying,
            "a held prefix resets neutral dwell even when a queued release follows");
        const auto count = output.reports.size();
        source.current = {105, 175, input, true};
        Check(source.Publish(Event::Reading, 105, 175, input) &&
            session.Pump(175) == Result::Waiting && output.reports.size() == count,
            "a bounce during recovery stays contained");
        source.current = {106, 180, {}, true};
        Check(source.Publish(Event::Reading, 106, 180, {}) &&
            session.Pump(180) == Result::Waiting && session.Pump(199) == Result::Waiting &&
            session.Pump(200) == Result::Applied && output.reports.size() == count,
            "only continuous neutral state resumes the same virtual pad");
        Check(source.Publish(Event::Reading, 107, 201, input) && session.Pump(201) == Result::Applied &&
            output.reports.size() == count + 1 && output.reports.back() == input &&
            output.opens == 1 && !output.removals, "one fresh actuation reaches gameplay after a full dwell");
    }
}

void RejectInconsistentBarrierBeforePublishing() {
    using Result = ControllerIsolationRoutingResult;
    using Event = ControllerReaderEventKind;
    const auto authority = Authority();
    for (const bool overlay : {false, true}) {
        FakeSource source; FakeOutput output; FakeGuideSink guide; FakeHostInputSink host;
        ControllerIsolationRoutingSession session{source, output, guide, {}, &host};
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting &&
            session.Pump(20) == Result::Applied &&
            (!overlay || session.EnterOverlay(authority, 21) == Result::Applied), "prepare timestamp fixture");
        Check(source.Publish(Event::Reading, 101, 99, GamepadState{0x1000}) &&
            source.Publish(Event::GuidePressed, 102, 100) &&
            source.Publish(Event::Reading, 103, 101, {}) &&
            session.Pump(100) == Result::Faulted && session.futureReading() &&
            session.fault() == RoutingFault::StaleQueuedReading && !session.recoveries() &&
            output.removals == 1 && guide.events.empty() && host.events.empty(),
            "a future suffix rejects the batch without publishing UI or Guide events");
        for (const auto& state : output.reports)
            Check(state == GamepadState{}, "a rejected clock batch must not briefly forward a press to gameplay");
    }
}

void RecoveryDeadlineAndLateCallbacks() {
    using Result = ControllerIsolationRoutingResult;
    using Event = ControllerReaderEventKind;
    const auto authority = Authority();
    static std::uint64_t clock;
    for (const auto finished : {149u, 250u, 251u}) {
        clock = 0;
        FakeSource source; FakeOutput output; FakeGuideSink guide; FakeHostInputSink host;
        ControllerIsolationRoutingSession session{source, output, guide, {}, &host,
            []() noexcept { return clock; }};
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting, "start recovery clock dwell");
        clock = 20;
        Check(session.Pump(20) == Result::Applied && session.EnterOverlay(authority, 21) == Result::Applied,
            "prepare bounded recovery clock");
        clock = 150;
        const GamepadState press{0x1000};
        Check(source.Publish(Event::Reading, 101, 22, press) &&
            source.Publish(Event::Reading, 102, 23, {}), "delay a complete confirmation tap");
        source.current = {104, finished, {}, true};
        source.duringSample = [finished] { clock = finished; };
        const auto result = session.Pump(150);
        Check(host.events.empty() && guide.events.empty(), "expired confirmation is never replayed");
        if (finished != 250) {
            Check(result == Result::Faulted && output.removals == 1 && !session.recoveries(),
                "clock rollback and an overlong recovery both fail closed");
            continue;
        }
        Check(result == Result::Applied && session.recoveries() == 1 && output.removals == 0,
            "recovery at the exact deadline preserves ownership");
        clock = 251;
        Check(source.Publish(Event::Reading, 103, 250, press) &&
            source.Publish(Event::Reading, 104, 250, {}) &&
            source.Publish(Event::Reading, 105, 251, press) && session.Pump(251) == Result::Applied &&
            host.events.size() == 1 && host.events.front().state == press && output.reports.back() == GamepadState{},
            "only one post-fence button survives late callbacks from the display change");
    }
}

void RecoveryTraceSurvivesFreshInput() {
    using Result = ControllerIsolationRoutingResult;
    using Event = ControllerReaderEventKind;
    const auto authority = Authority();
    FakeSource source; FakeOutput output; FakeGuideSink guide; FakeHostInputSink host;
    ControllerIsolationRoutingSession session{source, output, guide, {}, &host};
    Prepare(session, authority, Enrollment(), source, output);
    Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting &&
        session.Pump(20) == Result::Applied, "prepare transition timing fixture");
    Check(source.Publish(Event::Reading, 101, 22, GamepadState{0x1000}) &&
        source.Publish(Event::Reading, 102, 24, {}), "delay a tap before entering the overlay");
    source.current = {102, 160, {}, true};
    // The owner performs EnterOverlay and then Pump before collecting
    // diagnostics. A fresh callback can arrive during the recovery sample.
    source.duringSample = [&] {
        Check(source.Publish(Event::Reading, 103, 160, GamepadState{0x2000}), "fresh input after the fence");
    };
    Check(session.EnterOverlay(authority, 160) == Result::Applied &&
        session.Pump(161) == Result::Applied && session.recoveries() == 1 &&
        host.events.size() == 1 && host.events.front().state.buttons == 0x2000,
        "fresh input after a transition is delivered once");
    const auto batch = session.lastRecovery();
    Check(batch.depth == 2 && batch.ageMs == 138 && batch.atMs == 160 &&
        batch.state == ControllerIsolationRoutingState::Playing && batch.sampleMs == 0 &&
        session.lastDepth() == 1 && session.lastDrainAge() == 1,
        "transition recovery diagnostics must still describe the expired batch");
}

void RecoveryFencesLateGuideCallbacks() {
    using Result = ControllerIsolationRoutingResult;
    using Event = ControllerReaderEventKind;
    const auto authority = Authority();
    for (const bool overlay : {false, true}) {
        FakeSource source; FakeOutput output; FakeGuideSink guide; FakeHostInputSink host;
        ControllerIsolationRoutingSession session{source, output, guide, {}, &host};
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting &&
            session.Pump(20) == Result::Applied &&
            (!overlay || session.EnterOverlay(authority, 21) == Result::Applied), "prepare split Guide fixture");
        Check(source.Publish(Event::Reading, 101, 22, GamepadState{0x1000}),
            "stale confirmation precedes the recovery sample");
        source.current = {104, 150, {}, true};
        source.duringSample = [&] {
            // These events arrive after the pump captured its barrier, but the
            // sampled state already includes the associated physical reports.
            Check(source.Publish(Event::GuidePressed, 102, 150) &&
                source.Publish(Event::GuideReleased, 103, 150) &&
                source.Publish(Event::Reading, 104, 150, {}) &&
                source.Publish(Event::GuidePressed, 104, 150),
                "late GameInput callbacks and a paired DualSense report enter the next batch");
        };
        Check(session.Pump(150) == Result::Applied && session.recoveries() == 1 &&
            session.Pump(151) == Result::Applied && guide.events.empty() && host.events.empty(),
            "delayed Guide callbacks at or before the recovery fence cannot toggle the overlay");
        Check(source.Publish(Event::GuideReleased, 105, 152) &&
            source.Publish(Event::GuidePressed, 106, 152) && session.Pump(152) == Result::Applied &&
            guide.events.size() == 2 && !guide.events[0].pressed && guide.events[1].pressed &&
            guide.events[1].timestamp == 106 && output.opens == 1 && !output.removals,
            "the first fresh Guide press after recovery is delivered once");
        Check(source.Publish(Event::GuidePressed, 104, 155) && session.Pump(154) == Result::Faulted &&
            std::wstring_view(session.failureStage()) == L"guide-clock" && output.removals == 1,
            "an invalid observation clock cannot hide behind the recovery fence");
        Check(!session.lastDepth() && session.futureReading() && session.lastDrainAge() == 1,
            "a Guide-only fault cannot inherit the earlier expired reading's depth or age");
    }
}

void CachedReleaseCannotOutliveItsFreshnessBudget() {
    using Result = ControllerIsolationRoutingResult;
    using Event = ControllerReaderEventKind;
    const auto authority = Authority();
    for (const bool closeDuringStall : {false, true}) {
        FakeSource source; FakeOutput output; FakeGuideSink guide;
        ControllerIsolationRoutingSession session{source, output, guide};
        Prepare(session, authority, Enrollment(), source, output);
        Check(session.CommitPlaying(authority, 10, 0) == Result::Waiting &&
            session.Pump(20) == Result::Applied &&
            (!closeDuringStall || session.EnterOverlay(authority, 21) == Result::Applied),
            "start cached HID release fixture");
        const GamepadState held{0x1000};
        Check(source.Publish(Event::Reading, 101, 22, held) && session.Pump(22) == Result::Applied,
            "button held before the display change");
        // The reader can still be connected while it has no newer HID
        // reports. This neutral is 90 ms old when recovery samples it.
        source.current = {103, 60, {}, true};
        Check(source.Publish(Event::Reading, 102, 23, {}) &&
            (closeDuringStall ? session.CloseOverlay(authority, 10, 150) : session.Pump(150)) == Result::Waiting &&
            session.recoveries() == 1 && output.reports.back() == GamepadState{},
            "valid cached release starts neutral dwell");
        Check(session.Pump(170) == Result::Waiting && output.removals == 0,
            "a cached release past 100 ms cannot finish the dwell");
        const auto count = output.reports.size();
        source.current = {104, 171, held, true};
        Check(source.Publish(Event::Reading, 104, 171, held) && session.Pump(171) == Result::Waiting &&
            output.reports.size() == count, "delayed held input stays contained without verified continuous neutral");
        source.current = {105, 172, {}, true};
        Check(session.Pump(172) == Result::Waiting && session.Pump(191) == Result::Waiting &&
            session.Pump(192) == Result::Applied && output.opens == 1 && output.removals == 0,
            "a fresh physical release restores the same slot after its own dwell");
    }
}

void ContainedInputPreservesTapAndSustainedAnalogOrder() {
    const auto authority = Authority();
    FakeSource source;
    FakeOutput output;
    FakeGuideSink guide;
    FakeHostInputSink host;
    ControllerIsolationRoutingSession session{
        source, output, guide, {}, &host};
    Prepare(session, authority, Enrollment(), source, output);
    Check(session.CommitPlaying(authority, 10, 0) ==
              ControllerIsolationRoutingResult::Waiting &&
              session.Pump(20) == ControllerIsolationRoutingResult::Applied &&
              session.EnterOverlay(authority, 21) ==
                  ControllerIsolationRoutingResult::Applied,
          "host-input fixture reaches contained overlay ownership");
    GamepadState pressed;
    pressed.buttons = 0x1000;
    Check(source.Publish(
              ControllerReaderEventKind::Reading, 101, 22, pressed) &&
              source.Publish(
                  ControllerReaderEventKind::Reading, 102, 22, {}) &&
              session.Pump(22) == ControllerIsolationRoutingResult::Applied,
          "a complete short press and release enters one contained drain");
    for (std::uint64_t index = 0; index < 48; ++index) {
        GamepadState analog;
        analog.leftThumbX = static_cast<std::int16_t>(index * 500 - 12'000);
        Check(source.Publish(
                  ControllerReaderEventKind::Reading,
                  103 + index, 23 + index, analog) &&
                  session.Pump(23 + index) ==
                      ControllerIsolationRoutingResult::Applied,
              "sustained analog changes remain admitted under slower host consumption");
    }
    Check(host.events.size() == 50 &&
              host.events[0].state == pressed &&
              host.events[1].state == GamepadState{} &&
              host.events.front().ordinal < host.events.back().ordinal &&
              output.reports.back() == GamepadState{},
          "contained host stream retains press, release, and every analog state without game output");
}

} // namespace

int main() {
    {
        FakeSource source; source.rumbleSupported = false;
        FakeOutput output; FakeGuideSink guide;
        ControllerIsolationRoutingSession session{source, output, guide};
        Prepare(session, Authority(), Enrollment(), source, output);
        output.feedbackPending = true;
        Check(session.Pump(1) != ControllerIsolationRoutingResult::Faulted && source.rumbleCalls == 0 && !output.feedbackPending,
            "input-only controllers discard unsupported feedback without breaking isolation");
        source.rumbleSupported = true; output.feedbackPending = true;
        Check(session.Pump(2) == ControllerIsolationRoutingResult::Faulted && source.rumbleCalls == 1,
            "an actual supported-feedback failure remains a routing fault");
    }
    PumpCannotActivateDormantRouting();
    PreparationFailsBeforeOutputForUntrustedDevice();
    SampleFenceContainsOnlyPreFenceHistory();
    TotalOrderPreservesGameplayAndContainsOverlayInput();
    LocalRoutingDisconnectAndSinkFailuresRetireOwnedTarget();
    ConflictingSourceTimestampFailsClosed();
    ReservedProducerDefersBarrierAndCachedNeutral();
    PendingEnterCanBeRecontainedOnHostLoss();
    ControlTrafficCannotStarveReadingPump();
    StuckProducerFaultsOnlyAfterRealQueueAge();
    ReadingAgeUsesTheCompletedBarrier();
    RecoverExpiredIngress();
    RecoveryDwellRequiresContinuousNeutral();
    RejectInconsistentBarrierBeforePublishing();
    RecoveryDeadlineAndLateCallbacks();
    RecoveryTraceSurvivesFreshInput();
    RecoveryFencesLateGuideCallbacks();
    CachedReleaseCannotOutliveItsFreshnessBudget();
    ContainedInputPreservesTapAndSustainedAnalogOrder();
    std::cout << "ControllerIsolationRoutingSessionTests passed " << checks
              << " checks.\n";
    return EXIT_SUCCESS;
}
