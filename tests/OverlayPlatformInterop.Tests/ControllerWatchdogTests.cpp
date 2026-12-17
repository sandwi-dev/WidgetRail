#include "ControllerWatchdog.h"
#include <fstream>
#include <iostream>
#include <stdexcept>

using namespace widgetrail::isolation;
namespace fs = std::filesystem;

namespace {
int checks{};
void Check(bool ok, const char* description) {
    if (!ok) throw std::runtime_error(description);
    ++checks;
}
const HidHideSnapshot before{{L"other-app"}, {L"other-pad"}, true, false};
const auto plan = *PlanHidHideApply(before, L"widgetrail", {L"selected-pad"}).plan;

// No test ever opens the HidHide driver. Record every attempted mutation,
// including attempts against an identical new generation.
struct Effects final : LocalPolicyEffects {
    fs::path root;
    HidHideSnapshot state = plan.desired;
    explicit Effects(fs::path path) : root(std::move(path)) {}
    bool Read(HidHideSnapshot& snapshot, std::uint32_t&) override {
        snapshot = state;
        if (fs::exists(root / "conflict")) snapshot.applicationListInverted = true;
        return true;
    }
    bool Apply(const HidHideSnapshot& expected, const HidHideSnapshot& desired,
               HidHideSnapshot& observed, std::uint32_t&) override {
        std::ofstream(root / "writes", std::ios::app) << "attempt\n";
        if (expected != state || desired != before) return false;
        observed = state = desired;
        return true;
    }
};
struct Process {
    HANDLE handle{};
    explicit Process(const fs::path& image, const wchar_t* mode = L"--idle") {
        auto cmd = L"\"" + image.wstring() + L"\" " + mode;
        STARTUPINFOW si{sizeof(si)};
        PROCESS_INFORMATION info{};
        Check(CreateProcessW(image.c_str(), cmd.data(), nullptr, nullptr, FALSE,
              CREATE_NO_WINDOW, nullptr, nullptr, &si, &info) != 0, "create disposable owner");
        CloseHandle(info.hThread);
        handle = info.hProcess;
    }
    void Crash() {
        Check(TerminateProcess(handle, 77) && WaitForSingleObject(handle, 3000) == WAIT_OBJECT_0,
              "kill only fixture process");
    }
    ~Process() {
        if (WaitForSingleObject(handle, 0) == WAIT_TIMEOUT) TerminateProcess(handle, 78);
        CloseHandle(handle);
    }
};
DWORD ExitCode(ControllerWatchdog& guard) {
    DWORD code{};
    Check(WaitForSingleObject(guard.ProcessForTest(), 4000) == WAIT_OBJECT_0 &&
          GetExitCodeProcess(guard.ProcessForTest(), &code), "watchdog exits within bound");
    return code;
}
void Exercise(const fs::path& image, const fs::path& root) {
    const auto journal = root / "session";
    const auto writes = root / "writes";
    std::wstring error;
    LocalPolicyRecord record;
    auto save = [&] { Check(SaveLocalPolicy(journal, plan.journal, record, error), "publish journal"); };
    {
        // Exercise the production process relationship too: the actual lease
        // owner launches the watcher and dies while still holding the mutex.
        const auto ready = root / "ready";
        Process owner(image, L"--own");
        const auto deadline = GetTickCount64() + 5000;
        while (!fs::exists(ready) && GetTickCount64() < deadline) Sleep(5);
        Check(fs::exists(ready) && !fs::exists(writes), "real parent armed under the owner lock");
        LocalOwnerLease contender;
        Check(!contender.Acquire(error, 0), "active owner excludes concurrent recovery");
        owner.Crash();
        const auto recoveryDeadline = GetTickCount64() + 4000;
        while (fs::exists(journal) && GetTickCount64() < recoveryDeadline) Sleep(5);
        Check(!fs::exists(journal) && fs::exists(writes), "abandoned owner cleanup");
        fs::remove(writes);
        fs::remove(ready);
    }
    save();
    ControllerWatchdog guard;
    Check(!guard.Arm(root / "missing.exe", record, error), "missing helper fails before policy application");
    auto wrong = record;
    wrong.generation = L"{11111111-1111-1111-1111-111111111111}";
    Check(!guard.Arm(image, wrong, error), "wrong generation cannot arm");
    Check(guard.Arm(image, record, error) && guard.Healthy(), "guard acknowledges journal");
    guard.Disarm();
    Check(!fs::exists(writes) && fs::exists(journal), "ordinary exit disarms without a second restore");

    // Force restart to win the lease. Even once the replacement releases
    // the mutex, the old helper must never touch an identical new policy.
    for (int i = 0; i < 8; ++i) {
        Process owner(image);
        {
            LocalOwnerLease restarting;
            Check(restarting.Acquire(error), "acquire restart lease");
            Check(guard.Arm(image, record, error, owner.handle), "arm for restart");
            owner.Crash();
            Check(guard.Healthy(), "no cleanup while replacement owns lease");
            Effects restart(root);
            Check(RestoreLocalPolicy(journal, record, restart, error), "restart handles prior state");
            fs::remove(writes);
            const auto prior = record.generation;
            save();
            Check(prior != record.generation, "identical new session has a different generation");
        }
        Check(ExitCode(guard) == 0 && fs::exists(journal) && !fs::exists(writes),
              "late guard cannot remove new controller policy");
        guard.Disarm();
    }
    {
        Process owner(image);
        Check(guard.Arm(image, record, error, owner.handle), "arm for conflict");
        std::ofstream(root / "conflict") << "changed";
        owner.Crash();
        Check(ExitCode(guard) != 0 && fs::exists(journal) && !fs::exists(writes),
              "conflicting external configuration survives and keeps recovery information");
        guard.Disarm();
        fs::remove(root / "conflict");
    }
    for (int i = 0; i < 8; ++i) {
        if (i) save();
        Process owner(image);
        Check(guard.Arm(image, record, error, owner.handle), "arm for forced exit");
        owner.Crash();
        Check(ExitCode(guard) == 0 && !fs::exists(journal) && fs::exists(writes),
              "watchdog restores only owned delta after forced exit");
        guard.Disarm();
        Effects restart(root);
        Check(RecoverLocalControllerPolicy(journal, restart, error), "restart after watchdog cleanup");
        std::ifstream stream(writes);
        std::string line;
        Check(std::getline(stream, line) && line == "attempt" && !std::getline(stream, line),
              "exactly one restore across watchdog and restart");
        stream.close();
        fs::remove(writes);
    }
}
}

int wmain(int argc, wchar_t** argv) {
    try {
        if (argc == 2 && std::wstring_view(argv[1]) == L"--idle") { Sleep(15000); return 0; }
        if (argc > 1) {
            wchar_t fixture[32768]{};
            const auto count = GetEnvironmentVariableW(L"WRAIL_RECOVERY_FIXTURE", fixture, 32768);
            if (!count || count >= 32768) return 2;
            Effects effects(fixture);
            if (argc == 2 && std::wstring_view(argv[1]) == L"--own") {
                LocalOwnerLease lease;
                LocalPolicyRecord record;
                ControllerWatchdog guard;
                std::wstring error;
                if (!lease.Acquire(error) ||
                    !SaveLocalPolicy(effects.root / "session", plan.journal, record, error) ||
                    !guard.Arm(fs::absolute(argv[0]), record, error)) return 3;
                std::ofstream(effects.root / "ready") << "active";
                Sleep(15000);
                return 4;
            }
            return RunControllerWatchdog(argc, argv, effects.root / "session", effects);
        }
        const auto root = fs::temp_directory_path() / (L"wrail-guard-" + std::to_wstring(GetCurrentProcessId()));
        Check(fs::create_directory(root) && SetEnvironmentVariableW(L"WRAIL_RECOVERY_FIXTURE", root.c_str()), "isolated root");
        wchar_t image[32768]{};
        Check(GetModuleFileNameW(nullptr, image, 32768) != 0, "test executable path");
        Exercise(image, root);
        Check(fs::remove(root), "fixture directory empty");
        std::cout << "ControllerWatchdogTests passed " << checks << " checks\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "FAILED: " << error.what() << '\n';
        return 1;
    }
}
