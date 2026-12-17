#include "ControllerWatchdog.h"

#include <cstddef>
#include <cwchar>
#include <vector>

namespace widgetrail::isolation {
namespace {
struct Handle {
    HANDLE value{};
    ~Handle() { if (value) CloseHandle(value); }
};
struct Attributes {
    LPPROC_THREAD_ATTRIBUTE_LIST value{};
    ~Attributes() { if (value) DeleteProcThreadAttributeList(value); }
};
HANDLE ParseHandle(const wchar_t* text) {
    wchar_t* end{};
    const auto number = std::wcstoull(text, &end, 10);
    return end && !*end && number && number != UINTPTR_MAX ?
        reinterpret_cast<HANDLE>(number) : nullptr;
}
} // namespace

bool ControllerWatchdog::Arm(const std::filesystem::path& executable, const LocalPolicyRecord& record,
                             std::wstring& diagnostic, HANDLE owner) {
    Disarm();
    const auto fail = [&](const wchar_t* step, DWORD code = GetLastError()) {
        diagnostic = std::wstring(L"Controller recovery helper ") + step + L" error=" + std::to_wstring(code);
        return false;
    };
    if (!executable.is_absolute() || record.generation.empty()) return fail(L"invalid request", ERROR_INVALID_PARAMETER);
    Handle parent, ready, cancel;
    SECURITY_ATTRIBUTES security{sizeof(security), nullptr, TRUE};
    ready.value = CreateEventW(&security, TRUE, FALSE, nullptr);
    cancel.value = CreateEventW(&security, TRUE, FALSE, nullptr);
    if (!ready.value || !cancel.value ||
        !DuplicateHandle(GetCurrentProcess(), owner, GetCurrentProcess(), &parent.value, SYNCHRONIZE, TRUE, 0))
        return fail(L"wait handles");

    SIZE_T size{};
    InitializeProcThreadAttributeList(nullptr, 1, 0, &size);
    if (!size) return fail(L"attribute size");
    std::vector<std::byte> storage(size);
    auto* list = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage.data());
    if (!InitializeProcThreadAttributeList(list, 1, 0, &size)) return fail(L"attributes");
    Attributes attributes{list};
    HANDLE inherited[]{parent.value, ready.value, cancel.value};
    if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, inherited,
                                   sizeof(inherited), nullptr, nullptr)) return fail(L"handle list");
    STARTUPINFOEXW startup{};
    startup.StartupInfo.cb = sizeof(startup);
    startup.lpAttributeList = list;
    std::wstring command = L"\"" + executable.wstring() + L"\" --watch";
    for (const auto handle : inherited)
        command += L" " + std::to_wstring(reinterpret_cast<std::uintptr_t>(handle));
    command += L" " + record.generation;
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, TRUE,
                        CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT, nullptr,
                        executable.parent_path().c_str(), &startup.StartupInfo, &child))
        return fail(L"launch");
    CloseHandle(child.hThread);
    process_ = child.hProcess;
    cancel_ = cancel.value;
    cancel.value = nullptr;
    SetHandleInformation(cancel_, HANDLE_FLAG_INHERIT, 0);
    HANDLE started[]{process_, ready.value};
    const auto result = WaitForMultipleObjects(2, started, FALSE, 3000);
    if (result == WAIT_OBJECT_0 + 1 && Healthy()) return true;
    Disarm();
    return fail(L"not ready", result);
}

bool ControllerWatchdog::Healthy() const noexcept {
    return process_ && WaitForSingleObject(process_, 0) == WAIT_TIMEOUT;
}

void ControllerWatchdog::Disarm() noexcept {
    if (!process_) return;
    SetEvent(cancel_);
    WaitForSingleObject(process_, 1000);
    CloseHandle(cancel_);
    CloseHandle(process_);
    process_ = cancel_ = nullptr;
}

int RunControllerWatchdog(int argc, wchar_t** argv, const std::filesystem::path& journal,
                          LocalPolicyEffects& effects) {
    if (argc != 6 || std::wcscmp(argv[1], L"--watch") || journal.empty()) return 1;
    const HANDLE owner = ParseHandle(argv[2]), ready = ParseHandle(argv[3]), cancel = ParseHandle(argv[4]);
    if (!owner || !ready || !cancel) return 1;
    // Snapshot exactly one freshly issued journal while the parent holds the
    // owner lease. Do not take that lease until the process handle signals.
    LocalPolicyRecord expected;
    std::wstring diagnostic;
    bool found{};
    if (!LoadLocalPolicy(journal, expected, found, diagnostic) || !found ||
        expected.generation.empty() || expected.generation != argv[5] || !SetEvent(ready)) return 2;
    const HANDLE handles[]{cancel, owner};
    const auto result = WaitForMultipleObjects(2, handles, FALSE, INFINITE);
    if (result == WAIT_OBJECT_0) return 0;
    if (result != WAIT_OBJECT_0 + 1) return 3;

    // If a restart wins, it owns recovery. Never restore a different session,
    // even if the same program has hidden precisely the same controller again.
    LocalOwnerLease lease;
    if (!lease.Acquire(diagnostic)) return 4;
    LocalPolicyRecord current;
    if (!LoadLocalPolicy(journal, current, found, diagnostic)) return 5;
    if (!found || current.generation != expected.generation) return 0;
    return RestoreLocalPolicy(journal, expected, effects, diagnostic) ? 0 : 6;
}
} // namespace widgetrail::isolation
