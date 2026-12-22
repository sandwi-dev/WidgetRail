#pragma once

#include "ControllerIsolationCore.h"
#include "ControllerButtonMap.h"
#include "ControllerIsolationReader.h"

#include <cstdint>
#include <memory>
#include <string>
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
#include "ControllerIsolationRoutingSession.h"
#include "LocalControllerPolicy.h"
#endif

namespace widgetrail::isolation {

enum class LocalControllerProgress : std::uint8_t {
    Disabled, Preparing, Playing, Contained, AwaitingNeutral, Fault, WaitingForController,
};

enum class LocalControllerOwnerAction : std::uint8_t { None, Enter, Recontain, Close };

[[nodiscard]] constexpr LocalControllerOwnerAction DecideLocalControllerOwnerAction(
    const LocalControllerProgress progress, const bool desiredOverlay) noexcept {
    if (desiredOverlay && progress == LocalControllerProgress::Playing)
        return LocalControllerOwnerAction::Enter;
    if (desiredOverlay && progress == LocalControllerProgress::AwaitingNeutral)
        return LocalControllerOwnerAction::Recontain;
    if (!desiredOverlay && progress == LocalControllerProgress::Contained)
        return LocalControllerOwnerAction::Close;
    return LocalControllerOwnerAction::None;
}

[[nodiscard]] constexpr bool LocalControllerIsolationConfigured(
    const LocalControllerProgress progress) noexcept {
    return progress != LocalControllerProgress::Disabled;
}

struct ControllerIsolationHostReading final {
    GamepadState state{};
    LocalControllerProgress progress{LocalControllerProgress::Disabled};
    std::uint32_t remainingInputStates{};
    bool queuedInput{};
    bool rebaseInput{};
    bool dualSense{};
};

// Application-lifetime controller owner. Its private routing thread is the only
// caller of GameInput, the routing state machine and the selected virtual target. The UI
// thread only requests mode changes and consumes bounded local snapshots.
class ControllerIsolationHostSession final {
public:
    ControllerIsolationHostSession() noexcept;
    ~ControllerIsolationHostSession();
    ControllerIsolationHostSession(const ControllerIsolationHostSession&) = delete;
    ControllerIsolationHostSession& operator=(const ControllerIsolationHostSession&) = delete;

    using Notify = void (*)(void*) noexcept;
    [[nodiscard]] bool Start(bool enabled, std::wstring& diagnostic,
                             Notify notify = nullptr, void* context = nullptr,
                             bool overlayVisible = false, std::uint32_t outputKind = 1,
                             ControllerKey preferred = {}) noexcept;
    [[nodiscard]] ControllerKey SelectedKey() const noexcept;
    [[nodiscard]] bool PrepareOverlay(std::wstring& diagnostic) noexcept;
    void CloseOverlay() noexcept;
    [[nodiscard]] bool TakeActivation() noexcept;
    [[nodiscard]] std::uint32_t TakeSwitchRequest() noexcept;
    [[nodiscard]] std::uint32_t SwitchController(std::uint32_t ticket, std::uint32_t operation) noexcept;
    [[nodiscard]] bool TakeFailure(bool& cleanupVerified, std::wstring& diagnostic) noexcept;
    void SetSuspended(bool suspended) noexcept;
    [[nodiscard]] bool Poll(ControllerIsolationHostReading&, std::wstring&) noexcept;
    [[nodiscard]] bool PollGuide(std::uint64_t&, std::wstring&) noexcept;
    [[nodiscard]] bool active() const noexcept;
    [[nodiscard]] bool SetGameplayMap(const ControllerButtonMap& mapping) noexcept;
    void SetViewMenuShortcut(bool enabled) noexcept;
    [[nodiscard]] bool PollViewMenuShortcut(bool& consumed) noexcept;
    [[nodiscard]] bool NativeShortcutButtons(std::uint16_t& buttons) const noexcept;
    void Stop() noexcept;
    void Reset() noexcept;
    [[nodiscard]] LocalControllerProgress progress() const noexcept;
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
    struct TestDependencies {
        using PollGuideCompatibility = std::uint8_t (*)(void*) noexcept;
        using Discover = SelectedControllerDiscoveryStatus (*)(void*, SelectedControllerDescriptor&) noexcept;
        LocalPolicyEffects* effects{};
        SelectedControllerSource* source{};
        ControllerIsolationOutput* output{};
        PollGuideCompatibility pollGuideCompatibility{};
        void* guideCompatibilityContext{};
        Discover discover{};
        void* discoveryContext{};
        SelectedControllerDescriptor descriptor{};
        std::set<std::wstring> additionalHideTargets;
        bool (*resolveCollections)(void*, std::set<std::wstring>&){};
        void* collectionsContext{};
        std::filesystem::path journalPath;
        bool throwAfterApply{};
        bool (*otherDesktop)() noexcept{};
        SelectedControllerSource* alternative{};
    };
    explicit ControllerIsolationHostSession(TestDependencies dependencies);
#endif

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};

} // namespace widgetrail::isolation
