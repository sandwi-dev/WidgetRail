// Manual driver test only. Never run by TestPolicy. One Xbox 360 target,
// no button events, no physical input, no HidHide, no preference changes.
// The same signed one-unit probe is applied to each backend separately.
#include "ViGEmOutputAdapter.h"
#include "ViiperOutput.h"
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Gaming.Input.h>
#include <windows.h>
#include <cfgmgr32.h>
#include <psapi.h>
#include <tlhelp32.h>
#include <xinput.h>
#include <GameInput.h>
#include <wrl/client.h>
#include <cmath>
#include <algorithm>
#include <condition_variable>
#include <mutex>
#include <chrono>
#include <cstdio>
#include <string_view>
#include <vector>
using namespace widgetrail::isolation;

namespace {
using Clock = std::chrono::steady_clock;
double Micros(Clock::time_point since) {
    return std::chrono::duration<double, std::micro>(Clock::now()-since).count();
}

bool Empty() {
    XINPUT_STATE state{};
    for (DWORD i = 0; i < XUSER_MAX_COUNT; ++i)
        if (XInputGetState(i, &state) != ERROR_DEVICE_NOT_CONNECTED) return false;
    return true;
}

using namespace GameInput::v3;
using Microsoft::WRL::ComPtr;

class Observer {
    ComPtr<IGameInput> input;
    ComPtr<IGameInputDevice> pad;
    GameInputCallbackToken callback{};
    std::mutex gate;
    std::condition_variable changed;
    int axis{};
    bool failed{};
    unsigned edges{};
    Clock::time_point arrival{};
    static void CALLBACK OnReading(GameInputCallbackToken, void* context, IGameInputReading* reading) noexcept {
        const auto now = Clock::now();
        auto& self = *static_cast<Observer*>(context);
        GameInputGamepadState sample{};
        if (!reading || !reading->GetGamepadState(&sample)) return;
        const auto x = static_cast<int>(std::round(sample.leftThumbstickX * 32767));
        {
            std::scoped_lock lock(self.gate);
            if (sample.buttons || sample.leftTrigger || sample.rightTrigger || sample.leftThumbstickY ||
                sample.rightThumbstickX || sample.rightThumbstickY || x > 1 || x < -1) self.failed = true;
            if (x == self.axis && !self.failed) return;
            self.arrival = now;
            self.axis = x;
            ++self.edges;
        }
        self.changed.notify_one();
    }
public:
    bool Initialize() {
        if (FAILED(GameInputCreate(&input))) return false;
        input->SetFocusPolicy(GameInputEnableBackgroundInput);
        ComPtr<IGameInputReading> reading;
        return FAILED(input->GetCurrentReading(GameInputKindGamepad, nullptr, &reading));
    }
    bool Connect() {
        const auto end = Clock::now() + std::chrono::seconds(4);
        do {
            ComPtr<IGameInputReading> reading;
            if (SUCCEEDED(input->GetCurrentReading(GameInputKindGamepad, nullptr, &reading))) {
                GameInputGamepadState state{};
                if (!reading->GetGamepadState(&state) || state.buttons || state.leftTrigger ||
                    state.rightTrigger || state.leftThumbstickX || state.leftThumbstickY ||
                    state.rightThumbstickX || state.rightThumbstickY) return false;
                reading->GetDevice(&pad);
                return pad && SUCCEEDED(input->RegisterReadingCallback(pad.Get(), GameInputKindGamepad,
                    this, OnReading, &callback));
            }
            Sleep(10);
        } while (Clock::now() < end);
        return false;
    }
    bool AwaitSample(short value, Clock::time_point start, double& elapsed) {
        std::unique_lock lock(gate);
        if (!changed.wait_for(lock, std::chrono::milliseconds(300), [&]{return failed || axis == value;}) ||
            failed || arrival < start) return false;
        elapsed = std::chrono::duration<double, std::micro>(arrival-start).count();
        return true;
    }
    unsigned Edges() {
        std::scoped_lock lock(gate);
        return edges;
    }
    void Retire() {
        if (callback) input->UnregisterCallback(callback);
        callback = {};
        pad.Reset();
        input.Reset();
    }
    ~Observer() { Retire(); }
};
void Summarize(const char* name, std::vector<double>& elapsed) {
    std::sort(elapsed.begin(), elapsed.end());
    const auto n = elapsed.size();
    std::printf("%s n=%zu p50=%.2f p95=%.2f p99=%.2f max=%.2f us\n", name, n,
        elapsed[n/2-1], elapsed[95*n/100-1], elapsed[99*n/100-1], elapsed.back());
}
// Scope process samples to this executable and its own validation helper.
// Kernel driver and game CPU are outside this measurement.
class Costs {
    HANDLE helper{};
    Clock::time_point start;
    unsigned long long cpu{};
    static unsigned long long Ticks(FILETIME t) {
        return (static_cast<unsigned long long>(t.dwHighDateTime) << 32) | t.dwLowDateTime;
    }
public:
    bool Initialize(bool viiper) {
        if (!viiper) return true;
        auto list = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (list == INVALID_HANDLE_VALUE) return false;
        PROCESSENTRY32W entry{sizeof(entry)};
        for (BOOL ok = Process32FirstW(list, &entry); ok; ok = Process32NextW(list, &entry)) {
            if (entry.th32ParentProcessID == GetCurrentProcessId() &&
                !_wcsicmp(entry.szExeFile, L"WidgetRail.Viiper.exe")) {
                helper = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, FALSE, entry.th32ProcessID);
                break;
            }
        }
        CloseHandle(list);
        return helper != nullptr;
    }
    bool Sample(const char* phase) {
        unsigned long long ticks{}, bytes{};
        DWORD handles{};
        for (auto process : {GetCurrentProcess(), helper}) {
            if (!process) continue;
            PROCESS_MEMORY_COUNTERS_EX memory{};
            FILETIME created{}, ended{}, kernel{}, user{};
            DWORD n{};
            if (!GetProcessTimes(process, &created, &ended, &kernel, &user) ||
                !GetProcessHandleCount(process, &n) ||
                !GetProcessMemoryInfo(process, reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&memory), sizeof(memory))) return false;
            ticks += Ticks(kernel) + Ticks(user);
            handles += n;
            bytes += memory.PrivateUsage;
        }
        if (phase)
            std::printf("%s wall_ms=%.1f cpu_ms=%.2f private_bytes=%llu handles=%lu\n",
                phase, Micros(start)/1000, (ticks-cpu)/10000., bytes, handles);
        start = Clock::now();
        cpu = ticks;
        return true;
    }
    ~Costs() { if (helper) CloseHandle(helper); }
};

bool Pump(HWND fixture) {
    if (!fixture) return true;
    MSG message{};
    while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
    return GetForegroundWindow() == fixture;
}

// Paced independently of acknowledgements. Count only axis transitions, not
// repeated USB polls. A missed transition is a finding, never a reason to retry.
bool Burst(VirtualOutputEffects& target, Observer& observer, HWND fixture) {
    auto timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!timer) return false;
    constexpr unsigned count = 500;
    auto before = observer.Edges();
    const auto start = Clock::now();
    bool success = true;
    unsigned late{};
    for (unsigned i = 0; i < count; i++) {
        const auto next = start + std::chrono::milliseconds((i+1)*8);
        const auto wait = std::chrono::duration_cast<std::chrono::nanoseconds>(next-Clock::now()).count();
        if (wait > 0) {
            LARGE_INTEGER due{};
            due.QuadPart = -std::max<long long>(1, wait / 100);
            if (!SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE) ||
                WaitForSingleObject(timer, 500) != WAIT_OBJECT_0) { success=false; break; }
        }
        if (!Pump(fixture)) { success=false; break; }
        if (Micros(next) > 2000) ++late;
        GamepadState report{};
        report.leftThumbX = i%2 ? -1 : 1;
        if (!target.Submit(report)) { success=false; break; }
    }
    CloseHandle(timer);
    Sleep(200);
    const auto received = observer.Edges() - before;
    std::printf("paced expected=%u observed=%u late_over_2ms=%u\n",count,received,late);
    return success && received == count;
}

bool Run(VirtualOutputEffects& target, Observer& observer, HWND fixture, bool viiper, unsigned count) {
    if (!target.SubmitNeutral() || !observer.Connect()) return false;
    std::vector<double> submitted, observed;
    submitted.reserve(count);
    observed.reserve(count);
    Costs costs;
    if (!costs.Initialize(viiper) || !costs.Sample(nullptr)) return false;
    for (int i = 0; i < 30; ++i) {
        if (!Pump(fixture)) return false;
        Sleep(100);
    }
    if (!costs.Sample("idle")) return false;
    const auto end = Clock::now() + std::chrono::seconds(95);
    for (unsigned i = 0; i < 40+count; ++i) {
        if (Clock::now() > end || !Pump(fixture)) return false;
        GamepadState report{};
        report.leftThumbX = i % 2 ? -1 : 1;
        const auto start = Clock::now();
        if (!target.Submit(report)) return false;
        const auto accepted = Micros(start);
        double elapsed{};
        if (!observer.AwaitSample(report.leftThumbX, start, elapsed)) {
            std::printf("unobserved index=%u\n",i);
            return false;
        }
        if (i >= 40) {
            observed.push_back(elapsed);
            submitted.push_back(accepted);
        }
    }
    Summarize("submit", submitted);
    Summarize("gameinput", observed);
    if (!costs.Sample("sequential")) return false;
    const auto burst = Burst(target, observer, fixture);
    return costs.Sample("burst") && burst;
}
}

// An alternating state can alias with the API's own sampling period.
// Compare the exact same trace with all three readers, including slower
// cadences, rather than using one reader as evidence of driver loss.
namespace {
struct ReaderCounts {
    int previous{};
    unsigned transitions{}, unexpected{};
    void Observe(int axis) {
        if (axis != 1 && axis != -1 && axis != 0) { ++unexpected; return; }
        if (axis != previous) {
            previous = axis;
            ++transitions;
        }
    }
};

bool CompareReaders(VirtualOutputEffects& target, Observer& observer, HWND window) {
    using winrt::Windows::Gaming::Input::Gamepad;
    if (!target.SubmitNeutral() || !observer.Connect()) return false;
    const auto until = Clock::now() + std::chrono::seconds(3);
    while (Gamepad::Gamepads().Size() == 0 && Clock::now() < until) Sleep(20);
    if (Gamepad::Gamepads().Size() != 1) return false;
    const auto pad = Gamepad::Gamepads().GetAt(0);
    DWORD slot = XUSER_MAX_COUNT;
    for (DWORD j = 0; j < XUSER_MAX_COUNT; ++j) {
        XINPUT_STATE state{};
        if (XInputGetState(j, &state) == ERROR_SUCCESS) {
            if (slot != XUSER_MAX_COUNT) return false;
            slot = j;
        }
    }
    if (slot == XUSER_MAX_COUNT) return false;
    winrt::handle timer{ CreateWaitableTimerExW(nullptr, nullptr,
        CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS) };
    if (!timer) return false;
    Sleep(300);
    bool success = true;
    // Keep counters alive across the whole test. The previous interval
    // ends at -1. Its last state must not count as an extra transition.
    ReaderCounts xinput, wgi;
    for (const int period : {8, 16, 33, 50, 100}) {
        const unsigned count = period == 8 ? 500 : period == 16 ? 250 : period == 33 ? 120 : period == 50 ? 80 : 40;
        const auto before = observer.Edges();
        const auto xiBefore = xinput.transitions;
        const auto wgiBefore = wgi.transitions;
        const auto begin = Clock::now();
        unsigned sent{}, late{};
        auto next = begin;
        auto tick = begin;
        while (tick < begin + std::chrono::milliseconds(period * count + 250)) {
            if (!Pump(window)) return false;
            if (Clock::now() >= next && sent < count) {
                GamepadState state{};
                state.leftThumbX = sent % 2 ? -1 : 1;
                if (Micros(next) > 2000) ++late;
                if (!target.Submit(state)) return false;
                ++sent;
                next += std::chrono::milliseconds(period);
            }
            XINPUT_STATE x{};
            if (XInputGetState(slot, &x) != ERROR_SUCCESS) return false;
            xinput.Observe(x.Gamepad.sThumbLX);
            wgi.Observe(static_cast<int>(std::round(pad.GetCurrentReading().LeftThumbstickX * 32767.)));
            tick += std::chrono::milliseconds(1);
            const auto wait = std::chrono::duration_cast<std::chrono::nanoseconds>(tick - Clock::now()).count();
            if (wait > 0) {
                LARGE_INTEGER due{};
                due.QuadPart = -std::max<long long>(1, wait / 100);
                if (!SetWaitableTimer(timer.get(), &due, 0, nullptr, nullptr, FALSE) ||
                    WaitForSingleObject(timer.get(), 500) != WAIT_OBJECT_0) return false;
            }
        }
        const auto gi = observer.Edges() - before;
        const auto xi = xinput.transitions - xiBefore;
        const auto wg = wgi.transitions - wgiBefore;
        std::printf("interval_ms=%d sent=%u late_over_2ms=%u xinput=%u wgi=%u gameinput=%u invalid=%u\n",
            period, sent, late, xi, wg, gi, xinput.unexpected + wgi.unexpected);
        std::fflush(stdout);
        if (sent != count || xi != count || wg != count || gi != count || xinput.unexpected || wgi.unexpected)
            success = false;
    }
    return success;
}
}
int main(int argc, char** argv) {
    if (argc != 3) return 1;
    const auto mode = std::string_view(argv[1]);
    const auto compare = mode == "--compare-readers";
    const auto foreground = compare || mode == "--foreground-xbox-output";
    if (!foreground && mode != "--isolated-xbox-output") return 1;
    const std::string_view adapter(argv[2]);
    const bool viiper = adapter == "viiper";
    if ((!viiper && adapter != "vigem") || !Empty() || ViiperRetirementPending()) return 2;
    if (compare) winrt::init_apartment();
    HWND fixture{};
    if (foreground) {
        fixture = CreateWindowExW(0, L"STATIC", L"WidgetRail controller latency test",
            WS_OVERLAPPEDWINDOW | SS_CENTER, CW_USEDEFAULT, CW_USEDEFAULT, 560, 160, nullptr,
            nullptr, GetModuleHandleW(nullptr), nullptr);
        if (!fixture) return 8;
        SetWindowTextW(fixture, L"WidgetRail controller test. Switching away stops this run.");
        ShowWindow(fixture, SW_SHOWNORMAL);
        if (!Pump(fixture)) return 8;
    }
    Observer observer;
    if (!observer.Initialize()) return 7;
    ViGEmOutputAdapter bus(OfficialViGEmApi());
    auto usb = viiper ? MakeViiperOutput(2, {}) : nullptr;
    const auto start = Clock::now();
    if (viiper ? (!usb || !usb->OpenOwnedTarget()) : !bus.Open()) return 3;
    const auto ready = Micros(start);
    auto id = viiper ? usb->OwnedDeviceInstance() : bus.ownedDeviceInstance();
    auto& output = viiper ? static_cast<VirtualOutputEffects&>(*usb) : static_cast<VirtualOutputEffects&>(bus);
    std::printf("%s ready=%.1f ms identified=%d\n",argv[2], ready/1000, id.valid());
    const bool verified = id.valid() && (viiper ? usb->RevalidateOwnedTarget() : bus.RevalidateOwnedTarget());
    bool measured = false;
    try {
        if (verified) measured = compare ? CompareReaders(output, observer, fixture) :
            Run(output, observer, fixture, viiper, 3500);
    } catch (const winrt::hresult_error&) {
        std::puts("Windows.Gaming.Input unavailable");
    }
    double elapsed{};
    const auto last = Clock::now();
    const bool neutral = output.SubmitNeutral() && observer.AwaitSample(0, last, elapsed);
    observer.Retire();
    if (fixture && IsWindow(fixture)) DestroyWindow(fixture);
    const auto stopping = Clock::now();
    output.RemoveOwnedTarget();
    if (!id.valid()) return 4;
    DEVINST instance{};
    while (!Empty() || CM_Locate_DevNodeW(&instance, id.value.data(), CM_LOCATE_DEVNODE_NORMAL) != CR_NO_SUCH_DEVNODE) {
        if (Micros(stopping) > 6000000) return 5;
        Sleep(30);
    }
    std::printf("verified=%d measured=%d neutral=%d retired=%.1f ms\n",
        verified, measured, neutral, Micros(stopping)/1000);
    return measured && neutral ? 0 : 6;
}
