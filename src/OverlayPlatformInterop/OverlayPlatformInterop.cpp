#include "OverlayPlatformInterop.h"

#include "OverlayPlatformPolicy.h"
#include "ControllerActivitySelection.h"
#include "ControllerIsolationHostSession.h"
#if defined(WRAIL_VIIPER_VALIDATION)
#include "ViiperOutput.h"
#endif
#include "DualSenseHidReader.h"
#include "LocalControllerPolicy.h"
#include "ViGEmOutputAdapter.h"
#include "ControllerInputOwnership.h"
#include "ControllerOpenShortcut.h"
#include "GuideInputCompatibility.h"
#include "OverlayPlacement.h"
#include "OverlayTargeting.h"

#include <Windows.h>
#include <GameInput.h>
#include "GameInputQueryRuntime.h"
#include <Xinput.h>
#include <wrl/client.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <condition_variable>
#include <deque>
#include <memory>
#include <mutex>
#include <new>
#include <optional>
#include <string>
#include <utility>

using Microsoft::WRL::ComPtr;
using namespace GameInput::v3;

namespace {

std::atomic_bool controllerIsolationRequested{};

enum class RawEventKind {
    GuidePressed,
    LegacyDeviceChanged,
    VisibilityChanged,
    FocusChanged,
};

struct RawEvent final {
    RawEventKind kind{};
    WidgetRailOverlayPlatformGuideSource guideSource{
        WidgetRailOverlayPlatformGuideSource::None};
    widgetrail::input::GuideCompatibilityActivation::DeviceId deviceId{};
    bool value{};
};

constexpr std::uint32_t ToAbiBoolean(const bool value) noexcept {
    return value
        ? WRAIL_OVERLAY_PLATFORM_TRUE
        : WRAIL_OVERLAY_PLATFORM_FALSE;
}

[[nodiscard]] WidgetRailOverlayPlatformReadPath ConvertReadPath(
    const widgetrail::input::ControllerReadPath path) noexcept {
    switch (path) {
    case widgetrail::input::ControllerReadPath::GameInputVisibleLease:
        return WidgetRailOverlayPlatformReadPath::GameInputVisibleLease;
    case widgetrail::input::ControllerReadPath::XInputCompatibility:
        return WidgetRailOverlayPlatformReadPath::XInputCompatibility;
    case widgetrail::input::ControllerReadPath::DualSenseHid:
        return WidgetRailOverlayPlatformReadPath::DualSenseHid;
    case widgetrail::input::ControllerReadPath::None:
    default:
        return WidgetRailOverlayPlatformReadPath::None;
    }
}

[[nodiscard]] bool ValidOutput(
    const WidgetRailOverlayPlatformEvent* event) noexcept {
    return event && event->structSize >= sizeof(WidgetRailOverlayPlatformEvent) &&
           event->abiVersion == WRAIL_OVERLAY_PLATFORM_ABI_VERSION;
}

[[nodiscard]] bool ValidOutput(
    const WidgetRailOverlayPlatformControllerFrame* frame) noexcept {
    return frame &&
           frame->structSize >= sizeof(WidgetRailOverlayPlatformControllerFrame) &&
           frame->abiVersion == WRAIL_OVERLAY_PLATFORM_ABI_VERSION;
}

void PublishEvent(
    WidgetRailOverlayPlatformEvent& event,
    const WidgetRailOverlayPlatformEventKind kind,
    const std::uint64_t nowMilliseconds,
    const std::uint32_t value = 0,
    const WidgetRailOverlayPlatformGuideSource source =
        WidgetRailOverlayPlatformGuideSource::None) noexcept {
    event = {};
    event.kind = kind;
    event.guideSource = source;
    event.timestampMilliseconds = nowMilliseconds;
    event.value = value;
}

} // namespace

struct WidgetRailOverlayPlatformHandle final {
    enum class CallbackGateState {
        Open,
        Closing,
        Closed,
    };

    explicit WidgetRailOverlayPlatformHandle(
        const WidgetRailOverlayPlatformCreateOptions& createOptions) noexcept
        : options(createOptions) {}

    WidgetRailOverlayPlatformCreateOptions options{};
    mutable std::mutex mutex;
    mutable std::mutex callbackMutex;
    std::condition_variable callbackDrain;
    std::uint32_t callbacksInFlight{};
    CallbackGateState callbackGateState{CallbackGateState::Open};
    std::deque<RawEvent> events;
    bool initialized{};
    bool controllerRecoveryRequired{};
    bool controllerSetupFailed{};
    std::uint32_t controllerOutput{1};
    widgetrail::isolation::ControllerKey preferredKey{};
    std::atomic_bool shutDown{};
    bool visible{};
    bool focused{};
    bool compatibilityDeviceTrackingAvailable{};
    std::shared_ptr<widgetrail::platform::GameInputQueryCache> queryLifetime =
        widgetrail::platform::RetainGameInputQueries();
    ComPtr<IGameInput> gameInput;
    GameInputCallbackToken guideCallback{};
    GameInputCallbackToken compatibilityDeviceCallback{};
    widgetrail::input::XInputGuideCompatibility guideCompatibility;
    bool viewMenuRequested{};
    std::unique_ptr<widgetrail::input::ControllerOpenShortcut> openShortcut;
    widgetrail::input::GuideCompatibilityActivation guideCompatibilityActivation;
    widgetrail::platform::GuideToggleDebouncer guideDebouncer;
    widgetrail::platform::ControllerFrameTracker controllerTracker;
    widgetrail::isolation::ControllerIsolationHostSession controllerIsolation;
    widgetrail::isolation::DualSenseHidReader dualSense;
    widgetrail::ForegroundTargetTracker foregroundTarget;
    HWND overlayWindow{};
    std::optional<widgetrail::input::ControllerReadPath> lastReadPath;
    std::optional<bool> lastForegroundExclusive;
    widgetrail::platform::ControllerActivitySelection controllerSelection;
    widgetrail::platform::ControllerGlyphSelection controllerGlyphs;
    ComPtr<IGameInputDevice> sampledGameInputDevice;
    std::optional<HRESULT> lastGamepadReadResult;
    std::uintptr_t lastGamepadReadDevice{};
    GameInputDeviceStatus lastGamepadReadStatus{};
    std::uint64_t lastGamepadReadDiagnosticAt{};

    void ObserveGamepadRead(const HRESULT result, IGameInputDevice* device) noexcept {
        const auto identity = reinterpret_cast<std::uintptr_t>(device);
        const auto status = device ? device->GetDeviceStatus() : GameInputDeviceNoStatus;
        if (lastGamepadReadResult == result && lastGamepadReadDevice == identity &&
            lastGamepadReadStatus == status) return;
        const auto now = GetTickCount64();
        // Alternating active controllers or read failures must not flood the UI log.
        if (lastGamepadReadResult && now - lastGamepadReadDiagnosticAt < 1000) return;
        lastGamepadReadDiagnosticAt = now;
        lastGamepadReadResult = result;
        lastGamepadReadDevice = identity;
        lastGamepadReadStatus = status;
        Diagnostic(L"Controller navigation reader result=" +
            std::to_wstring(static_cast<unsigned long>(result)) +
            L" device=" + std::to_wstring(identity) +
            L" status=" + std::to_wstring(static_cast<unsigned>(status)));
    }

    void Diagnostic(const std::wstring& message) noexcept {
        if (!options.diagnostic || !TryEnterCallback()) return;
        options.diagnostic(options.callbackContext, message.c_str());
        LeaveCallback();
    }

    void Signal() noexcept {
        if (!options.eventAvailable || !TryEnterCallback()) return;
        options.eventAvailable(options.callbackContext);
        LeaveCallback();
    }

    void Queue(RawEvent event) noexcept {
        bool queued = false;
        {
            std::scoped_lock lock(mutex);
            if (!shutDown) {
                events.push_back(std::move(event));
                queued = true;
            }
        }
        if (queued) Signal();
    }

    [[nodiscard]] bool TryEnterCallback() noexcept {
        std::scoped_lock lock(callbackMutex);
        if (callbackGateState != CallbackGateState::Open) return false;
        ++callbacksInFlight;
        return true;
    }

    void LeaveCallback() noexcept {
        std::scoped_lock lock(callbackMutex);
        if (--callbacksInFlight == 0) {
            callbackDrain.notify_all();
        }
    }

    [[nodiscard]] bool BeginShutdown() noexcept {
        std::unique_lock lock(callbackMutex);
        if (callbackGateState != CallbackGateState::Open) {
            callbackDrain.wait(lock, [this] {
                return callbackGateState == CallbackGateState::Closed;
            });
            return false;
        }
        callbackGateState = CallbackGateState::Closing;
        shutDown.store(true, std::memory_order_release);
        return true;
    }

    void WaitForCallbacks() noexcept {
        std::unique_lock lock(callbackMutex);
        callbackDrain.wait(lock, [this] {
            return callbacksInFlight == 0;
        });
    }

    void FinishShutdown() noexcept {
        std::scoped_lock lock(callbackMutex);
        callbackGateState = CallbackGateState::Closed;
        callbackDrain.notify_all();
    }

    void RetireLocalControllerOwners() noexcept {
        dualSense.Stop();
        if (gameInput && guideCallback != 0) {
            gameInput->StopCallback(guideCallback);
            gameInput->UnregisterCallback(guideCallback);
            guideCallback = 0;
        }
        if (gameInput && compatibilityDeviceCallback != 0) {
            gameInput->StopCallback(compatibilityDeviceCallback);
            gameInput->UnregisterCallback(compatibilityDeviceCallback);
            compatibilityDeviceCallback = 0;
        }
        WaitForCallbacks();
        guideCompatibility.Shutdown();
        gameInput.Reset();
        compatibilityDeviceTrackingAvailable = false;
        guideCompatibilityActivation.Reset();
    }

    [[nodiscard]] bool RequiresLegacyPolling() const noexcept {
        std::scoped_lock lock(mutex);
        return !controllerIsolation.active() &&
            guideCompatibility.available() &&
            guideCompatibility.HasConnectedController();
    }

    [[nodiscard]] bool TryReadRaw(
        const bool foregroundConfirmed,
        WidgetRailOverlayPlatformRawControllerState& state,
        bool& connected,
        widgetrail::input::ControllerInputOwnershipDecision& decision) noexcept {
        state = {};
        connected = false;
        decision = widgetrail::input::DecideControllerInputOwnership(
            visible, visible, foregroundConfirmed, gameInput.Get() != nullptr);
        if (visible) {
            const auto sample = controllerSelection.Poll([&](widgetrail::platform::ControllerSource source) {
                return ReadControllerSource(source);
            }, GetTickCount64());
            connected = sample.connected;
            state = sample.state;
            controllerGlyphs.Observe(sample.family, connected && controllerSelection.HasActivity(state));
            if (sample.source.path != widgetrail::input::ControllerReadPath::None) {
                decision = {sample.source.path, foregroundConfirmed &&
                    sample.source.path == widgetrail::input::ControllerReadPath::GameInputVisibleLease};
            }
        }
        if (!lastReadPath || *lastReadPath != decision.readPath ||
            !lastForegroundExclusive ||
            *lastForegroundExclusive != decision.foregroundExclusive) {
            lastReadPath = decision.readPath;
            lastForegroundExclusive = decision.foregroundExclusive;
            switch (decision.readPath) {
            case widgetrail::input::ControllerReadPath::GameInputVisibleLease:
                Diagnostic(decision.foregroundExclusive
                    ? L"Controller read path: visible GameInput lease, foreground-exclusive"
                    : L"Controller read path: visible GameInput lease, background-shared");
                break;
            case widgetrail::input::ControllerReadPath::XInputCompatibility:
                Diagnostic(L"Controller read path: XInput compatibility (not exclusive)");
                break;
            case widgetrail::input::ControllerReadPath::DualSenseHid:
                Diagnostic(L"Controller read path: native DualSense HID (shared)");
                break;
            case widgetrail::input::ControllerReadPath::None:
                Diagnostic(L"Controller read path dormant: visible lease is inactive");
                break;
            }
        }

        return connected;
    }

    [[nodiscard]] widgetrail::platform::ControllerActivitySample ReadControllerSource(
        const widgetrail::platform::ControllerSource requested) noexcept {
        using Path = widgetrail::input::ControllerReadPath;
        widgetrail::platform::ControllerActivitySample sample{requested};
        if (requested.path == Path::GameInputVisibleLease) {
            if (!gameInput) return sample;
            auto* device = requested.device ? sampledGameInputDevice.Get() : nullptr;
            if (requested.device && (!device ||
                reinterpret_cast<std::uintptr_t>(device) != requested.device)) return sample;
            sample.connected = SUCCEEDED(TryReadGameInput(sample.state, device));
            if (sample.connected) {
                sample.source.device = reinterpret_cast<std::uintptr_t>(sampledGameInputDevice.Get());
                const GameInputDeviceInfo* info{};
                sample.family = SUCCEEDED(sampledGameInputDevice->GetDeviceInfo(&info)) && info
                    ? widgetrail::platform::ControllerFamilyFromHardware(info->vendorId, info->productId)
                    : WidgetRailOverlayPlatformControllerFamily::Xbox;
            }
        } else if (requested.path == Path::XInputCompatibility) {
            XINPUT_STATE input{};
            std::uint64_t sampledAt{};
            if (guideCompatibility.TryReadState(static_cast<DWORD>(requested.device), input, sampledAt)) {
                sample.sampledAtMilliseconds = sampledAt;
                const auto& pad = input.Gamepad;
                sample.family = WidgetRailOverlayPlatformControllerFamily::Xbox;
                sample.state = {pad.wButtons, pad.bLeftTrigger, pad.bRightTrigger,
                    pad.sThumbLX, pad.sThumbLY, pad.sThumbRX, pad.sThumbRY};
                sample.connected = true;
            }
        } else if (requested.path == Path::DualSenseHid) {
            widgetrail::isolation::SelectedControllerCurrent native;
            std::uint64_t generation{};
            if (dualSense.Sample(native, &generation) && (!requested.device || requested.device == generation)) {
                const auto& pad = native.state;
                sample.source.device = generation;
                sample.family = WidgetRailOverlayPlatformControllerFamily::PlayStation;
                sample.state = {pad.buttons, pad.leftTrigger, pad.rightTrigger,
                    pad.leftThumbX, pad.leftThumbY, pad.rightThumbX, pad.rightThumbY};
                sample.connected = true;
            }
        }
        return sample;
    }

    [[nodiscard]] HRESULT TryReadGameInput(WidgetRailOverlayPlatformRawControllerState& state,
        IGameInputDevice* selectedDevice) noexcept {
        ComPtr<IGameInputReading> reading;
        const HRESULT result = gameInput->GetCurrentReading(
            GameInputKindGamepad, selectedDevice, reading.ReleaseAndGetAddressOf());
        if (FAILED(result) || !reading) {
            ObserveGamepadRead(FAILED(result) ? result : E_UNEXPECTED, nullptr);
            return FAILED(result) ? result : E_UNEXPECTED;
        }
        ComPtr<IGameInputDevice> device;
        reading->GetDevice(device.GetAddressOf());
        if (!device || (device->GetDeviceStatus() & GameInputDeviceConnected) == GameInputDeviceNoStatus) {
            ObserveGamepadRead(GAMEINPUT_E_READING_NOT_FOUND, device.Get());
            return GAMEINPUT_E_READING_NOT_FOUND;
        }
        sampledGameInputDevice = device;
        GameInputGamepadState input{};
        if (!reading->GetGamepadState(&input)) {
            ObserveGamepadRead(E_FAIL, device.Get());
            return E_FAIL;
        }
        ObserveGamepadRead(S_OK, device.Get());
        const auto has = [buttons = input.buttons](
                             const GameInputGamepadButtons button) {
            return (static_cast<unsigned>(buttons) &
                    static_cast<unsigned>(button)) != 0;
        };
        if (has(GameInputGamepadDPadUp))
            state.buttons |= XINPUT_GAMEPAD_DPAD_UP;
        if (has(GameInputGamepadDPadDown))
            state.buttons |= XINPUT_GAMEPAD_DPAD_DOWN;
        if (has(GameInputGamepadDPadLeft))
            state.buttons |= XINPUT_GAMEPAD_DPAD_LEFT;
        if (has(GameInputGamepadDPadRight))
            state.buttons |= XINPUT_GAMEPAD_DPAD_RIGHT;
        if (has(GameInputGamepadMenu)) state.buttons |= XINPUT_GAMEPAD_START;
        if (has(GameInputGamepadView)) state.buttons |= XINPUT_GAMEPAD_BACK;
        if (has(GameInputGamepadLeftThumbstick))
            state.buttons |= XINPUT_GAMEPAD_LEFT_THUMB;
        if (has(GameInputGamepadRightThumbstick))
            state.buttons |= XINPUT_GAMEPAD_RIGHT_THUMB;
        if (has(GameInputGamepadLeftShoulder))
            state.buttons |= XINPUT_GAMEPAD_LEFT_SHOULDER;
        if (has(GameInputGamepadRightShoulder))
            state.buttons |= XINPUT_GAMEPAD_RIGHT_SHOULDER;
        if (has(GameInputGamepadA)) state.buttons |= XINPUT_GAMEPAD_A;
        if (has(GameInputGamepadB)) state.buttons |= XINPUT_GAMEPAD_B;
        if (has(GameInputGamepadX)) state.buttons |= XINPUT_GAMEPAD_X;
        if (has(GameInputGamepadY)) state.buttons |= XINPUT_GAMEPAD_Y;
        const auto thumb = [](const float value) {
            const float clamped = std::clamp(value, -1.0F, 1.0F);
            const float scale = clamped < 0.0F ? 32768.0F : 32767.0F;
            return static_cast<std::int16_t>(std::lround(clamped * scale));
        };
        const auto trigger = [](const float value) {
            return static_cast<std::uint8_t>(std::lround(
                std::clamp(value, 0.0F, 1.0F) * 255.0F));
        };
        state.leftTrigger = trigger(input.leftTrigger);
        state.rightTrigger = trigger(input.rightTrigger);
        state.leftThumbX = thumb(input.leftThumbstickX);
        state.leftThumbY = thumb(input.leftThumbstickY);
        state.rightThumbX = thumb(input.rightThumbstickX);
        state.rightThumbY = thumb(input.rightThumbstickY);
        return S_OK;
    }

};

namespace {

class CallbackLease final {
public:
    explicit CallbackLease(WidgetRailOverlayPlatformHandle* handle) noexcept
        : handle_(handle && handle->TryEnterCallback() ? handle : nullptr) {}

    ~CallbackLease() {
        if (handle_) handle_->LeaveCallback();
    }

    [[nodiscard]] explicit operator bool() const noexcept {
        return handle_ != nullptr;
    }

private:
    WidgetRailOverlayPlatformHandle* handle_{};
};

void CALLBACK OnSystemButton(
    GameInputCallbackToken,
    void* context,
    IGameInputDevice*,
    std::uint64_t,
    GameInputSystemButtons current,
    GameInputSystemButtons previous) {
    auto* handle = static_cast<WidgetRailOverlayPlatformHandle*>(context);
    CallbackLease callbackLease(handle);
    if (!callbackLease) return;
    const auto pressed = [](const GameInputSystemButtons buttons) {
        return (static_cast<unsigned>(buttons) &
                static_cast<unsigned>(GameInputSystemButtonGuide)) != 0;
    };
    if (pressed(current) && !pressed(previous)) {
        handle->Diagnostic(L"GameInput Guide press callback received");
        handle->Queue(RawEvent{
            RawEventKind::GuidePressed,
            WidgetRailOverlayPlatformGuideSource::GameInput});
    }
}

void CALLBACK OnGameInputDevice(
    GameInputCallbackToken,
    void* context,
    IGameInputDevice* device,
    std::uint64_t,
    GameInputDeviceStatus current,
    GameInputDeviceStatus previous) {
    auto* handle = static_cast<WidgetRailOverlayPlatformHandle*>(context);
    CallbackLease callbackLease(handle);
    if (!callbackLease) return;
    const bool connected =
        (current & GameInputDeviceConnected) != GameInputDeviceNoStatus;
    const bool wasConnected =
        (previous & GameInputDeviceConnected) != GameInputDeviceNoStatus;
    if (connected == wasConnected || !device) return;

    handle->Diagnostic(L"Controller device connection changed device=" +
        std::to_wstring(reinterpret_cast<std::uintptr_t>(device)) +
        L" connected=" + std::to_wstring(connected ? 1 : 0) +
        L" status=" + std::to_wstring(static_cast<unsigned>(current)));

    const GameInputDeviceInfo* info{};
    if (FAILED(device->GetDeviceInfo(&info)) || !info ||
        info->deviceFamily != GameInputFamilyXbox360) {
        return;
    }
    RawEvent event;
    event.kind = RawEventKind::LegacyDeviceChanged;
    event.value = connected;
    std::copy(
        std::begin(info->deviceId.value),
        std::end(info->deviceId.value),
        event.deviceId.begin());
    handle->Queue(std::move(event));
}

[[nodiscard]] WidgetRailOverlayPlatformStatus ValidateHandle(
    const WidgetRailOverlayPlatformHandle* handle) noexcept {
    if (!handle) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    if (handle->shutDown) return WidgetRailOverlayPlatformStatus::ShutDown;
    if (!handle->initialized) return WidgetRailOverlayPlatformStatus::NotInitialized;
    return WidgetRailOverlayPlatformStatus::Ok;
}

} // namespace

extern "C" {

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformGetAbiVersion() noexcept {
    return WRAIL_OVERLAY_PLATFORM_ABI_VERSION;
}

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformControllerPrerequisites() noexcept {
    std::uint32_t flags{};
    try {
        widgetrail::isolation::HidHideConfigurationAdapter hiding;
        widgetrail::isolation::HidHideSnapshot snapshot;
        std::uint32_t error{};
        if (hiding.ReadSnapshot(snapshot, error) == widgetrail::isolation::HidHideConfigurationStatus::Ready && !snapshot.applicationListInverted)
            flags |= 1U;
        const auto& api = widgetrail::isolation::OfficialViGEmApi();
        if (auto client = api.AllocateClient()) {
            if (api.Connect(client) == api.successCode) { flags |= 2U; api.Disconnect(client); }
            api.FreeClient(client);
        }
        auto input = widgetrail::platform::AcquireGameInputQueryRuntime();
        widgetrail::input::XInputGuideCompatibility guide;
        if (input && guide.Initialize())
            flags |= 4U;
#if defined(WRAIL_VIIPER_VALIDATION)
        flags |= 16U;
        if (widgetrail::isolation::ViiperReady()) flags |= 8U;
#endif
    } catch (...) { return flags; }
    return flags;
}

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformControllerControlState(const WidgetRailOverlayPlatformHandle* handle) noexcept {
    if (!handle || handle->shutDown) return 0;
    if (handle->controllerRecoveryRequired) return 5;
    if (handle->controllerSetupFailed) return 6;
    using Progress = widgetrail::isolation::LocalControllerProgress;
    switch (handle->controllerIsolation.progress()) {
    case Progress::Disabled: return 1;
    case Progress::Preparing: case Progress::AwaitingNeutral: return 2;
    case Progress::Playing: case Progress::Contained: return 3;
    case Progress::WaitingForController: return 4;
    case Progress::Fault: return 5;
    }
    return 0;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformSetExclusiveControl(WidgetRailOverlayPlatformHandle* handle, const std::uint32_t enabled) noexcept {
    if (!handle || handle->shutDown) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    return WidgetRailOverlayPlatformSetExclusiveControlOutput(handle, enabled ? 1U : 0U);
}

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformControllerSwitch(WidgetRailOverlayPlatformHandle* handle,
    const std::uint32_t ticket, const std::uint32_t operation) noexcept {
    if (!handle || handle->shutDown) return 0;
    return handle->controllerIsolation.SwitchController(ticket, operation);
}

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformSelectedControllerKey(const WidgetRailOverlayPlatformHandle* handle,
    std::uint8_t* key, std::uint32_t length) noexcept {
    if (!handle || handle->shutDown || !key || length != 32) return 0;
    const auto selected = handle->controllerIsolation.SelectedKey();
    std::copy(selected.begin(), selected.end(), key);
    return selected != widgetrail::isolation::ControllerKey{};
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformSetExclusiveControlOutput(WidgetRailOverlayPlatformHandle* handle,
    const std::uint32_t output, const std::uint8_t* preferredKey, const std::uint32_t length) noexcept {
    using widgetrail::isolation::ControllerKey;
    ControllerKey preference{};
    if (!handle || handle->shutDown || output > 3 || (preferredKey ? length != 32 || output == 0 : length != 0))
        return WidgetRailOverlayPlatformStatus::InvalidArgument;
    if (preferredKey) {
        std::copy_n(preferredKey, preference.size(), preference.begin());
        if (preference == ControllerKey{}) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    const bool requested = output != 0;
    if (requested && handle->controllerIsolation.active() &&
        (output != handle->controllerOutput || preference != handle->preferredKey))
        return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
    const auto required = output > 1 ? 29U : 7U;
    const bool unavailable = requested && (WidgetRailOverlayPlatformControllerPrerequisites() & required) != required;
    if (unavailable && handle->controllerIsolation.active())
        return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
    if (!unavailable && requested && requested == controllerIsolationRequested.load(std::memory_order_acquire) &&
        !handle->controllerRecoveryRequired && handle->initialized &&
        handle->controllerIsolation.progress() != widgetrail::isolation::LocalControllerProgress::Fault)
        return WidgetRailOverlayPlatformStatus::Ok;
    handle->controllerIsolation.Stop();
    std::wstring diagnostic;
    try {
        widgetrail::isolation::NativeLocalPolicyEffects effects;
        if (!widgetrail::isolation::RecoverLocalControllerPolicy(
                widgetrail::isolation::LocalControllerJournalPath(), effects, diagnostic)) {
            handle->controllerRecoveryRequired = true;
            handle->Diagnostic(diagnostic);
            return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
        }
    } catch (...) {
        handle->controllerRecoveryRequired = true;
        return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
    }
    // Even an unavailable saved output must recover a previous owner's
    // hide policy before we report that normal input is available again.
    handle->controllerRecoveryRequired = false;
    handle->controllerSetupFailed = unavailable;
    if (unavailable) return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
    handle->controllerOutput = requested ? output : 1U;
    handle->preferredKey = preference;
    handle->controllerIsolation.Reset();
    handle->RetireLocalControllerOwners();
    { std::scoped_lock lock(handle->mutex); handle->events.clear(); }
    handle->controllerTracker.Reset();
    handle->guideDebouncer.Reset();
    handle->initialized = false;
    controllerIsolationRequested.store(requested, std::memory_order_release);
    const auto result = WidgetRailOverlayPlatformInitialize(handle);
    if (result != WidgetRailOverlayPlatformStatus::Ok) return result;
    if (handle->viewMenuRequested) {
        const auto shortcut = WidgetRailOverlayPlatformSetViewMenuShortcut(handle, 1);
        if (shortcut != WidgetRailOverlayPlatformStatus::Ok) return shortcut;
    }
    if (requested && handle->controllerSetupFailed) return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
    if (requested && handle->visible && !handle->controllerIsolation.PrepareOverlay(diagnostic)) {
        handle->Diagnostic(diagnostic);
        return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
    }
    return WidgetRailOverlayPlatformStatus::Ok;
}

void WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformConfigureControllerIsolation(const std::uint32_t enabled) noexcept {
    controllerIsolationRequested.store(enabled != WRAIL_OVERLAY_PLATFORM_FALSE,
                                       std::memory_order_release);
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformRecoverControllerIsolation(wchar_t* message, const std::uint32_t capacity) noexcept {
    if (!message || capacity == 0) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    std::wstring diagnostic;
    bool recovered{};
    try {
        widgetrail::isolation::NativeLocalPolicyEffects effects;
        recovered = widgetrail::isolation::RecoverLocalControllerPolicy(
            widgetrail::isolation::LocalControllerJournalPath(), effects, diagnostic);
    } catch (...) {
        diagnostic = L"Controller isolation recovery exception; journal retained.";
    }
    wcsncpy_s(message, capacity, diagnostic.c_str(), _TRUNCATE);
    return recovered ? WidgetRailOverlayPlatformStatus::Ok
                     : WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformCreate(
    const WidgetRailOverlayPlatformCreateOptions* options,
    WidgetRailOverlayPlatformHandle** handle) noexcept {
    if (!options || !handle ||
        options->structSize < sizeof(WidgetRailOverlayPlatformCreateOptions)) {
        return WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    if (options->abiVersion != WRAIL_OVERLAY_PLATFORM_ABI_VERSION) {
        return WidgetRailOverlayPlatformStatus::InvalidVersion;
    }
    *handle = nullptr;
    *handle = new (std::nothrow) WidgetRailOverlayPlatformHandle(*options);
    if (!*handle) return WidgetRailOverlayPlatformStatus::AllocationFailed;
    return WidgetRailOverlayPlatformStatus::Ok;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformInitialize(WidgetRailOverlayPlatformHandle* handle) noexcept {
    if (!handle) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    if (handle->shutDown) return WidgetRailOverlayPlatformStatus::ShutDown;
    if (handle->initialized) return WidgetRailOverlayPlatformStatus::Ok;

    std::wstring isolationDiagnostic;
    if (handle->controllerIsolation.Start(
            controllerIsolationRequested.load(std::memory_order_acquire),
            isolationDiagnostic,
            [](void* context) noexcept { static_cast<WidgetRailOverlayPlatformHandle*>(context)->Signal(); },
            handle, handle->visible, handle->controllerOutput, handle->preferredKey)) {
        handle->Diagnostic(
            L"Controller exclusive-control owner started");
        handle->initialized = true;
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    if (controllerIsolationRequested.load(std::memory_order_acquire)) {
        if (isolationDiagnostic.empty())
            isolationDiagnostic = L"Controller isolation startup failed without a diagnostic.";
        handle->Diagnostic(isolationDiagnostic);
        // Startup can signal failure before its scoped hide-policy cleanup has
        // finished. Drain the owner and verify recovery before restoring reads.
        handle->controllerIsolation.Stop();
        try {
            widgetrail::isolation::NativeLocalPolicyEffects effects;
            if (!widgetrail::isolation::RecoverLocalControllerPolicy(
                    widgetrail::isolation::LocalControllerJournalPath(), effects, isolationDiagnostic)) {
                handle->controllerRecoveryRequired = true;
                handle->Diagnostic(isolationDiagnostic);
                return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
            }
        } catch (...) {
            handle->controllerRecoveryRequired = true;
            return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
        }
        handle->controllerIsolation.Reset();
        controllerIsolationRequested.store(false, std::memory_order_release);
        handle->controllerSetupFailed = true;
        handle->Diagnostic(L"Exclusive control setup failed; owned hiding restored and ordinary input resumed.");
    }

    if (!handle->dualSense.Start(nullptr, nullptr, [handle] {
            handle->Queue({RawEventKind::GuidePressed, WidgetRailOverlayPlatformGuideSource::DualSenseHid});
        })) handle->Diagnostic(L"Native DualSense HID reader could not start.");
    const HRESULT createResult = GameInputCreate(
        handle->gameInput.ReleaseAndGetAddressOf());
    if (FAILED(createResult)) {
        handle->Diagnostic(
            L"GameInputCreate failed HRESULT=" +
            std::to_wstring(static_cast<unsigned long>(createResult)));
    } else {
        handle->gameInput->SetFocusPolicy(static_cast<GameInputFocusPolicy>(
            GameInputExclusiveForegroundInput |
            GameInputEnableBackgroundInput |
            GameInputEnableBackgroundGuideButton |
            GameInputExclusiveForegroundGuideButton));
        const HRESULT guideResult =
            handle->gameInput->RegisterSystemButtonCallback(
                nullptr,
                GameInputSystemButtonGuide,
                handle,
                OnSystemButton,
                &handle->guideCallback);
        if (FAILED(guideResult)) {
            handle->guideCallback = 0;
            handle->Diagnostic(
                L"RegisterSystemButtonCallback failed HRESULT=" +
                std::to_wstring(static_cast<unsigned long>(guideResult)));
            handle->Diagnostic(
                L"GameInput remains available for the visible ordinary-input lease; "
                L"Guide requires the compatibility path");
        } else {
            handle->Diagnostic(
                L"GameInput configured for a visible background-read lease plus "
                L"foreground-exclusive Guide and ordinary controls");
            const HRESULT deviceResult =
                handle->gameInput->RegisterDeviceCallback(
                    nullptr,
                    GameInputKindGamepad,
                    GameInputDeviceConnected,
                    GameInputAsyncEnumeration,
                    handle,
                    OnGameInputDevice,
                    &handle->compatibilityDeviceCallback);
            if (FAILED(deviceResult)) {
                handle->compatibilityDeviceCallback = 0;
                handle->Diagnostic(
                    L"GameInput legacy-device tracking failed HRESULT=" +
                    std::to_wstring(static_cast<unsigned long>(deviceResult)));
            } else {
                handle->compatibilityDeviceTrackingAvailable = true;
                handle->Diagnostic(
                    L"GameInput legacy-device tracking registered; XInput discovery also checks for missed notifications");
            }
        }
        handle->Diagnostic(
            L"Controller exclusivity covers other GameInput clients only; XInput, Raw Input, "
            L"HID, and remapping drivers may still receive the same physical input");
    }

    if (handle->guideCompatibility.Initialize()) {
        handle->Diagnostic(handle->compatibilityDeviceTrackingAvailable
            ? L"XInput Guide compatibility adapter uses live connection discovery"
            : L"XInput Guide compatibility adapter active because GameInput device tracking is unavailable");
    } else {
        handle->Diagnostic(L"XInput Guide compatibility adapter unavailable");
    }
    handle->initialized = true;
    return WidgetRailOverlayPlatformStatus::Ok;
}

void WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformShutdown(
    WidgetRailOverlayPlatformHandle* handle) noexcept {
    if (!handle || !handle->BeginShutdown()) return;
    handle->openShortcut.reset();
    // The isolation worker retains its own query lease until the reader
    // has stopped, before retiring the virtual device. Drop our reference
    // first so final GameInput release cannot race the ensuing unplug.
    handle->queryLifetime.reset();
    handle->controllerIsolation.Stop();
    handle->RetireLocalControllerOwners();
    handle->controllerTracker.Reset();
    handle->guideDebouncer.Reset();
    {
        std::scoped_lock lock(handle->mutex);
        handle->events.clear();
        handle->guideCompatibilityActivation.Reset();
        handle->compatibilityDeviceTrackingAvailable = false;
    }
    handle->initialized = false;
    handle->FinishShutdown();
}

void WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformDestroy(
    WidgetRailOverlayPlatformHandle* handle) noexcept {
    if (!handle) return;
    WidgetRailOverlayPlatformShutdown(handle);
    delete handle;
}

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformHasGameInput(
    const WidgetRailOverlayPlatformHandle* handle) noexcept {
    return ToAbiBoolean(
        handle && !handle->shutDown &&
        (handle->controllerIsolation.active() || handle->gameInput));
}

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformRequiresLegacyGuidePolling(
    const WidgetRailOverlayPlatformHandle* handle) noexcept {
    return ToAbiBoolean(
        handle && !handle->shutDown && handle->RequiresLegacyPolling());
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformSetControllerSuspended(
    WidgetRailOverlayPlatformHandle* handle, const std::uint32_t suspended) noexcept {
    if (!handle || handle->shutDown || suspended > 1) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    handle->controllerIsolation.SetSuspended(suspended != 0);
    return WidgetRailOverlayPlatformStatus::Ok;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformSetWindowState(
    WidgetRailOverlayPlatformHandle* handle,
    const std::uint32_t visibleValue,
    const std::uint32_t focusedValue) noexcept {
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    const bool visible = visibleValue != WRAIL_OVERLAY_PLATFORM_FALSE;
    const bool focused = focusedValue != WRAIL_OVERLAY_PLATFORM_FALSE;
    handle->controllerTracker.ApplyWindowStateTransition(
        handle->visible, handle->focused, visible, focused);
    if (handle->visible != visible) {
        handle->visible = visible;
        RawEvent event;
        event.kind = RawEventKind::VisibilityChanged;
        event.value = visible;
        handle->Queue(std::move(event));
    }
    if (handle->focused != focused) {
        handle->focused = focused;
        RawEvent event;
        event.kind = RawEventKind::FocusChanged;
        event.value = focused;
        handle->Queue(std::move(event));
    }
    if (!visible) {
        handle->controllerSelection.Reset();
        handle->sampledGameInputDevice.Reset();
    }
    if (!visible && handle->controllerIsolation.active())
        handle->controllerIsolation.CloseOverlay();
    return WidgetRailOverlayPlatformStatus::Ok;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformPrepareVisible(
    WidgetRailOverlayPlatformHandle* handle) noexcept {
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    if (!handle->controllerIsolation.active())
        return WidgetRailOverlayPlatformStatus::Ok;
    std::wstring diagnostic;
    if (handle->controllerIsolation.PrepareOverlay(diagnostic))
        return WidgetRailOverlayPlatformStatus::Ok;
    handle->Diagnostic(diagnostic);
    return WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformDrainEvent(
    WidgetRailOverlayPlatformHandle* handle,
    const std::uint64_t nowMilliseconds,
    WidgetRailOverlayPlatformEvent* event,
    std::uint32_t* hasEvent) noexcept {
    if (!hasEvent || !ValidOutput(event)) {
        return WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    *hasEvent = WRAIL_OVERLAY_PLATFORM_FALSE;
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;

    bool cleanupVerified{};
    std::wstring failure;
    if (handle->controllerIsolation.TakeFailure(cleanupVerified, failure)) {
        if (!failure.empty()) handle->Diagnostic(failure);
        if (cleanupVerified && WidgetRailOverlayPlatformSetExclusiveControlOutput(handle, 0) ==
                WidgetRailOverlayPlatformStatus::Ok) {
            // Keep saved intent. No retry until a new explicit revision or startup.
            handle->controllerSetupFailed = true;
        } else {
            handle->controllerRecoveryRequired = true;
        }
        PublishEvent(*event, WidgetRailOverlayPlatformEventKind::ExclusiveControlPaused, nowMilliseconds);
        *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    if (const auto ticket = handle->controllerIsolation.TakeSwitchRequest()) {
        PublishEvent(*event, WidgetRailOverlayPlatformEventKind::ControllerSwitchRequested, nowMilliseconds, ticket);
        *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    if (handle->controllerIsolation.TakeActivation()) {
        PublishEvent(*event, WidgetRailOverlayPlatformEventKind::ExclusiveControlActivated, nowMilliseconds);
        *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    if (handle->controllerIsolation.active()) {
        // One consumer for the selected reader. A coalesced notification
        // can cover a release followed by another press. Drain past releases
        // so a later unrelated input cannot resurrect a stale toggle.
        for (unsigned count = 0; count < 32; ++count) {
            std::uint64_t guideEvent{};
            std::wstring diagnostic;
            const auto available = handle->controllerIsolation.PollGuide(guideEvent, diagnostic);
            if (!diagnostic.empty()) handle->Diagnostic(diagnostic);
            if (!available || !guideEvent) break;
            if ((guideEvent & (1ULL << 63)) == 0 && !handle->viewMenuRequested)
                handle->Queue({RawEventKind::GuidePressed, WidgetRailOverlayPlatformGuideSource::GameInput});
        }
    }

    for (;;) {
        RawEvent raw;
        {
            std::scoped_lock lock(handle->mutex);
            if (handle->events.empty()) return WidgetRailOverlayPlatformStatus::Ok;
            raw = std::move(handle->events.front());
            handle->events.pop_front();
        }
        switch (raw.kind) {
        case RawEventKind::GuidePressed:
            if (!handle->guideDebouncer.Accept(nowMilliseconds, raw.guideSource)) continue;
            PublishEvent(
                *event,
                WidgetRailOverlayPlatformEventKind::GuideToggleRequested,
                nowMilliseconds,
                0,
                raw.guideSource);
            *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
            return WidgetRailOverlayPlatformStatus::Ok;
        case RawEventKind::LegacyDeviceChanged: {
            bool changed = false;
            bool active = false;
            {
                std::scoped_lock lock(handle->mutex);
                changed = handle->guideCompatibilityActivation.Update(
                    raw.deviceId, raw.value);
                active = handle->guideCompatibilityActivation.active();
            }
            if (!changed) continue;
            PublishEvent(
                *event,
                WidgetRailOverlayPlatformEventKind::LegacyGuidePollingChanged,
                nowMilliseconds,
                active ? 1U : 0U);
            *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
            return WidgetRailOverlayPlatformStatus::Ok;
        }
        case RawEventKind::VisibilityChanged:
            PublishEvent(
                *event,
                WidgetRailOverlayPlatformEventKind::VisibilityChanged,
                nowMilliseconds,
                raw.value ? 1U : 0U);
            *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
            return WidgetRailOverlayPlatformStatus::Ok;
        case RawEventKind::FocusChanged:
            PublishEvent(
                *event,
                WidgetRailOverlayPlatformEventKind::FocusChanged,
                nowMilliseconds,
                raw.value ? 1U : 0U);
            *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
            return WidgetRailOverlayPlatformStatus::Ok;
        }
    }
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformPollLegacyGuide(
    WidgetRailOverlayPlatformHandle* handle,
    const std::uint64_t nowMilliseconds,
    WidgetRailOverlayPlatformEvent* event,
    std::uint32_t* hasEvent) noexcept {
    if (!hasEvent || !ValidOutput(event)) {
        return WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    *hasEvent = WRAIL_OVERLAY_PLATFORM_FALSE;
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    // The host also calls this at the idle discovery cadence. Do not gate that
    // first read on a GameInput notification: that was the delayed-Guide bug.
    if (handle->controllerIsolation.active() || !handle->guideCompatibility.available()) return WidgetRailOverlayPlatformStatus::Ok;
    const auto slots = handle->guideCompatibility.PollRisingEdges();
    if (slots == 0 || !handle->guideDebouncer.Accept(nowMilliseconds,
            WidgetRailOverlayPlatformGuideSource::LegacyCompatibility)) {
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    PublishEvent(
        *event,
        WidgetRailOverlayPlatformEventKind::GuideToggleRequested,
        nowMilliseconds,
        slots,
        WidgetRailOverlayPlatformGuideSource::LegacyCompatibility);
    *hasEvent = WRAIL_OVERLAY_PLATFORM_TRUE;
    return WidgetRailOverlayPlatformStatus::Ok;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformPrimeController(
    WidgetRailOverlayPlatformHandle* handle,
    const std::uint32_t foregroundConfirmed,
    const std::uint64_t nowMilliseconds) noexcept {
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    WidgetRailOverlayPlatformRawControllerState state;
    bool connected = false;
    if (handle->controllerIsolation.active()) {
        widgetrail::isolation::ControllerIsolationHostReading reading;
        std::wstring diagnostic;
        const bool polled = handle->controllerIsolation.Poll(reading, diagnostic);
        if (!diagnostic.empty()) handle->Diagnostic(diagnostic);
        if (polled) {
            state = {
                reading.state.buttons, reading.state.leftTrigger,
                reading.state.rightTrigger, reading.state.leftThumbX,
                reading.state.leftThumbY, reading.state.rightThumbX,
                reading.state.rightThumbY};
            connected = reading.progress ==
                widgetrail::isolation::LocalControllerProgress::Contained;
        }
        handle->controllerTracker.Prime(connected, state, nowMilliseconds);
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    widgetrail::input::ControllerInputOwnershipDecision decision;
    (void)handle->TryReadRaw(
        foregroundConfirmed != WRAIL_OVERLAY_PLATFORM_FALSE,
        state,
        connected,
        decision);
    handle->controllerTracker.Prime(
        connected, state, nowMilliseconds);
    return WidgetRailOverlayPlatformStatus::Ok;
}

WidgetRailOverlayPlatformNativeShortcutSource WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformNativeShortcutButtons(
    WidgetRailOverlayPlatformHandle* handle, std::uint16_t* buttons) noexcept {
    using Source = WidgetRailOverlayPlatformNativeShortcutSource;
    if (!buttons) return Source::Unavailable;
    *buttons = 0;
    if (ValidateHandle(handle) != WidgetRailOverlayPlatformStatus::Ok) return Source::Unavailable;
    if (handle->controllerIsolation.active()) {
        // Poll is the bounded host queue consumer, so do not drain it for a
        // shortcut. The isolation owner exposes only its latest sampled buttons.
        return handle->controllerIsolation.NativeShortcutButtons(*buttons) ? Source::Isolated : Source::Unavailable;
    }
    widgetrail::isolation::SelectedControllerCurrent sample;
    if (!handle->dualSense.Sample(sample)) return Source::Unavailable;
    *buttons = sample.state.buttons;
    return Source::Shared;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformSetGameplayMap(
    WidgetRailOverlayPlatformHandle* handle, const std::uint16_t* outputs, const std::uint32_t count) noexcept {
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    widgetrail::isolation::ControllerButtonMap map;
    if (count != 0) {
        if (!outputs || (count != map.outputs.size() && count != 34 && count != 36)) return WidgetRailOverlayPlatformStatus::InvalidArgument;
        std::copy_n(outputs, map.outputs.size(), map.outputs.begin());
        if (count >= 34) {
            std::copy_n(outputs + 16, 16, map.desktop.begin());
            map.left = outputs[32];
            map.right = outputs[33];
            if (count == 36) std::copy_n(outputs + 34, 2, map.desktop.begin() + 16);
        }
        if (!map.valid()) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    return handle->controllerIsolation.SetGameplayMap(map)
        ? WidgetRailOverlayPlatformStatus::Ok : WidgetRailOverlayPlatformStatus::ControllerIsolationUnavailable;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformSetViewMenuShortcut(
    WidgetRailOverlayPlatformHandle* handle, const std::uint32_t enabled) noexcept {
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    if (enabled > 1) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    try {
        // A public observer can retain a second handle across reconnect.
        // While isolated, the selected reader is the sole chord source.
        if (!enabled || handle->controllerIsolation.active()) handle->openShortcut.reset();
        else if (!handle->openShortcut) {
            auto observer = std::make_unique<widgetrail::input::ControllerOpenShortcut>();
            observer->Start(); // Held input must be released before the first chord.
            handle->openShortcut = std::move(observer);
        }
        handle->viewMenuRequested = enabled != 0;
        handle->controllerIsolation.SetViewMenuShortcut(handle->viewMenuRequested);
        return WidgetRailOverlayPlatformStatus::Ok;
    } catch (...) { return WidgetRailOverlayPlatformStatus::AllocationFailed; }
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL WidgetRailOverlayPlatformPollViewMenuShortcut(
    WidgetRailOverlayPlatformHandle* handle, std::uint32_t* pressed, std::uint32_t* consumed) noexcept {
    if (!pressed || !consumed) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    *pressed = *consumed = 0;
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    if (!handle->viewMenuRequested) return WidgetRailOverlayPlatformStatus::Ok;
    if (handle->controllerIsolation.active()) {
        bool held{};
        *pressed = ToAbiBoolean(handle->controllerIsolation.PollViewMenuShortcut(held));
        *consumed = ToAbiBoolean(held);
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    if (!handle->openShortcut) return WidgetRailOverlayPlatformStatus::Ok;
    try {
        std::uint16_t buttons{};
        const auto source = WidgetRailOverlayPlatformNativeShortcutButtons(handle, &buttons);
        using Source = WidgetRailOverlayPlatformNativeShortcutSource;
        *pressed = ToAbiBoolean(handle->openShortcut->Poll(source == Source::Unavailable
            ? std::nullopt : std::optional<std::uint16_t>{buttons}));
        *consumed = ToAbiBoolean(handle->openShortcut->consumed());
        return WidgetRailOverlayPlatformStatus::Ok;
    } catch (...) { return WidgetRailOverlayPlatformStatus::AllocationFailed; }
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformReadController(
    WidgetRailOverlayPlatformHandle* handle,
    const std::uint32_t foregroundConfirmed,
    const std::uint64_t nowMilliseconds,
    WidgetRailOverlayPlatformControllerFrame* frame) noexcept {
    if (!ValidOutput(frame)) {
        return WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    const auto status = ValidateHandle(handle);
    if (status != WidgetRailOverlayPlatformStatus::Ok) return status;
    WidgetRailOverlayPlatformRawControllerState state;
    bool connected = false;
    if (handle->controllerIsolation.active()) {
        widgetrail::isolation::ControllerIsolationHostReading reading;
        std::wstring diagnostic;
        const bool polled = handle->controllerIsolation.Poll(reading, diagnostic);
        if (!diagnostic.empty()) handle->Diagnostic(diagnostic);
        if (polled) {
            state = {
                reading.state.buttons, reading.state.leftTrigger,
                reading.state.rightTrigger, reading.state.leftThumbX,
                reading.state.leftThumbY, reading.state.rightThumbX,
                reading.state.rightThumbY};
            connected = handle->visible && reading.progress ==
                widgetrail::isolation::LocalControllerProgress::Contained;
        }
        const auto structSize = frame->structSize;
        const auto abiVersion = frame->abiVersion;
        if (reading.rebaseInput)
            handle->controllerTracker.Reset();
        *frame = handle->controllerTracker.Update(
            connected, state, nowMilliseconds, !reading.queuedInput);
        frame->structSize = structSize;
        frame->abiVersion = abiVersion;
        frame->foregroundExclusive = ToAbiBoolean(connected);
        frame->readPath = reading.dualSense ? WidgetRailOverlayPlatformReadPath::DualSenseIsolation :
            WidgetRailOverlayPlatformReadPath::ControllerIsolation;
        // History preserves transitions, but cannot prove a control is still
        // held after a UI stall. Finish with a current-state read for repeats.
        frame->lastInputFamily = handle->controllerGlyphs.Observe(
            reading.dualSense ? WidgetRailOverlayPlatformControllerFamily::PlayStation
                : WidgetRailOverlayPlatformControllerFamily::Xbox,
            connected && handle->controllerSelection.HasActivity(state));
        frame->remainingFrames = reading.remainingInputStates +
            (reading.queuedInput ? 1U : 0U);
        return WidgetRailOverlayPlatformStatus::Ok;
    }
    widgetrail::input::ControllerInputOwnershipDecision decision;
    (void)handle->TryReadRaw(
        foregroundConfirmed != WRAIL_OVERLAY_PLATFORM_FALSE,
        state,
        connected,
        decision);
    const auto structSize = frame->structSize;
    const auto abiVersion = frame->abiVersion;
    *frame = handle->controllerTracker.Update(
        connected, state, nowMilliseconds);
    frame->structSize = structSize;
    frame->abiVersion = abiVersion;
    frame->foregroundExclusive = ToAbiBoolean(
        decision.foregroundExclusive);
    frame->readPath = ConvertReadPath(decision.readPath);
    frame->lastInputFamily = handle->controllerGlyphs.current();
    return WidgetRailOverlayPlatformStatus::Ok;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformSetOwnedWindows(
    WidgetRailOverlayPlatformHandle* handle,
    const std::uintptr_t overlay,
    const std::uintptr_t backdrop) noexcept {
    if (!handle || handle->shutDown) {
        return handle
            ? WidgetRailOverlayPlatformStatus::ShutDown
            : WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    handle->foregroundTarget.SetOwnedWindows(overlay, backdrop);
    handle->overlayWindow = reinterpret_cast<HWND>(overlay);
    return WidgetRailOverlayPlatformStatus::Ok;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformAcquireForeground(
    WidgetRailOverlayPlatformHandle* handle,
    std::uint32_t* confirmed) noexcept {
    if (!confirmed) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    *confirmed = WRAIL_OVERLAY_PLATFORM_FALSE;
    if (!handle) return WidgetRailOverlayPlatformStatus::InvalidArgument;
    if (handle->shutDown) return WidgetRailOverlayPlatformStatus::ShutDown;

    const HWND window = handle->overlayWindow;
    DWORD ownerProcess{};
    const DWORD ownerThread = window ? GetWindowThreadProcessId(window, &ownerProcess) : 0;
    const DWORD currentThread = GetCurrentThreadId();
    const DWORD currentProcess = GetCurrentProcessId();
    if (!window || !IsWindow(window) || ownerProcess != currentProcess || ownerThread != currentThread)
        return WidgetRailOverlayPlatformStatus::InvalidArgument;
    if (!IsWindowVisible(window)) return WidgetRailOverlayPlatformStatus::Ok;

    const auto isForeground = [currentProcess]() noexcept {
        DWORD process{};
        (void)GetWindowThreadProcessId(GetForegroundWindow(), &process);
        return process == currentProcess;
    };
    DWORD foregroundProcess{};
    const DWORD foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), &foregroundProcess);
    const auto plan = widgetrail::input::PlanForegroundAcquisition(
        foregroundProcess == currentProcess, currentThread, foregroundThread);
    handle->Diagnostic(L"Foreground acquire begin callerThread=" + std::to_wstring(currentThread) +
        L" foregroundThread=" + std::to_wstring(foregroundThread) + L" foregroundPid=" + std::to_wstring(foregroundProcess));
    if (plan.attemptDirect) {
        const BOOL accepted = SetForegroundWindow(window);
        handle->Diagnostic(L"Foreground direct SetForegroundWindow accepted=" + std::to_wstring(accepted) +
            L" foreground=" + std::to_wstring(reinterpret_cast<std::uintptr_t>(GetForegroundWindow())));
        const HWND previous = SetActiveWindow(window);
        handle->Diagnostic(L"Foreground SetActiveWindow previous=" + std::to_wstring(reinterpret_cast<std::uintptr_t>(previous)));
    }
    // The Guide callback does not itself grant foreground rights. Reuse the
    // native host's single bounded queue-attachment fallback, never a retry loop.
    // Every successful attachment is detached before returning to the caller.
    if (!isForeground() && plan.attachForegroundThread) {
        const BOOL attached = AttachThreadInput(currentThread, foregroundThread, TRUE);
        const DWORD attachError = attached ? ERROR_SUCCESS : GetLastError();
        handle->Diagnostic(L"Foreground AttachThreadInput accepted=" + std::to_wstring(attached) + L" error=" + std::to_wstring(attachError));
        if (attached) {
            const BOOL raised = BringWindowToTop(window);
            const BOOL accepted = SetForegroundWindow(window);
            const HWND previous = SetActiveWindow(window);
            const BOOL detached = AttachThreadInput(currentThread, foregroundThread, FALSE);
            handle->Diagnostic(L"Foreground attached BringWindowToTop accepted=" + std::to_wstring(raised) +
                L" SetForegroundWindow accepted=" + std::to_wstring(accepted) +
                L" SetActiveWindow previous=" + std::to_wstring(reinterpret_cast<std::uintptr_t>(previous)) +
                L" detached=" + std::to_wstring(detached) +
                L" foreground=" + std::to_wstring(reinterpret_cast<std::uintptr_t>(GetForegroundWindow())));
        }
    }
    // Control focus belongs to the frontend. WinUI uses a child content HWND;
    // assigning focus to its outer window can suppress native focus visuals.
    *confirmed = ToAbiBoolean(isForeground());
    return WidgetRailOverlayPlatformStatus::Ok;
}

std::uint32_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformObserveForegroundTarget(
    WidgetRailOverlayPlatformHandle* handle,
    const std::uintptr_t candidate,
    const std::uint32_t candidateIsValid) noexcept {
    return ToAbiBoolean(
        handle && !handle->shutDown &&
        handle->foregroundTarget.Observe(
            candidate,
            candidateIsValid != WRAIL_OVERLAY_PLATFORM_FALSE));
}

std::uintptr_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformRememberedForegroundTarget(
    const WidgetRailOverlayPlatformHandle* handle) noexcept {
    return handle && !handle->shutDown
        ? handle->foregroundTarget.remembered()
        : 0;
}

std::uintptr_t WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformResolveForegroundTarget(
    const WidgetRailOverlayPlatformHandle* handle,
    const std::uintptr_t fallback,
    const std::uint32_t rememberedTargetIsValid) noexcept {
    return handle && !handle->shutDown
        ? handle->foregroundTarget.Resolve(
              fallback,
              rememberedTargetIsValid != WRAIL_OVERLAY_PLATFORM_FALSE)
        : fallback;
}

WidgetRailOverlayPlatformStatus WRAIL_OVERLAY_PLATFORM_CALL
WidgetRailOverlayPlatformComputePlacement(
    const WidgetRailOverlayPlatformPlacementInput* input,
    WidgetRailOverlayPlatformPlacement* placement,
    std::uint32_t* hasPlacement) noexcept {
    if (!input || !placement || !hasPlacement ||
        input->structSize < sizeof(WidgetRailOverlayPlatformPlacementInput) ||
        placement->structSize < sizeof(WidgetRailOverlayPlatformPlacement)) {
        return WidgetRailOverlayPlatformStatus::InvalidArgument;
    }
    if (input->abiVersion != WRAIL_OVERLAY_PLATFORM_ABI_VERSION ||
        placement->abiVersion != WRAIL_OVERLAY_PLATFORM_ABI_VERSION) {
        return WidgetRailOverlayPlatformStatus::InvalidVersion;
    }
    *hasPlacement = WRAIL_OVERLAY_PLATFORM_FALSE;
    const auto resolved = widgetrail::ComputeOverlayPlacement(
        {input->workLeft, input->workTop, input->workRight, input->workBottom},
        input->dpi,
        input->desiredWidthDip,
        input->desiredHeightDip,
        {input->sideMarginDip, input->topMarginDip, input->bottomMarginDip});
    if (!resolved) return WidgetRailOverlayPlatformStatus::Ok;
    placement->x = resolved->x;
    placement->y = resolved->y;
    placement->width = resolved->width;
    placement->height = resolved->height;
    *hasPlacement = WRAIL_OVERLAY_PLATFORM_TRUE;
    return WidgetRailOverlayPlatformStatus::Ok;
}

} // extern "C"
