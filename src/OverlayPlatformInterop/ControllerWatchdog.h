#pragma once

#include "LocalControllerPolicy.h"

namespace widgetrail::isolation {

// Owned by the routing thread, spanning one journal from publication through
// restoration. A changed controller gets a new journal and a new guard.
class ControllerWatchdog final {
public:
    ControllerWatchdog() = default;
    ControllerWatchdog(const ControllerWatchdog&) = delete;
    ControllerWatchdog& operator=(const ControllerWatchdog&) = delete;
    ~ControllerWatchdog() { Disarm(); }

    bool Arm(const std::filesystem::path& executable, const LocalPolicyRecord& record,
             std::wstring& diagnostic, HANDLE owner = GetCurrentProcess());
    bool Healthy() const noexcept;
    void Disarm() noexcept;
#if defined(WRAIL_WATCHDOG_TESTING)
    HANDLE ProcessForTest() const noexcept { return process_; }
#endif
private:
    HANDLE process_{};
    HANDLE cancel_{};
};

// Entry shared by the fixed-path production helper and driver-free process tests.
int RunControllerWatchdog(int argc, wchar_t** argv, const std::filesystem::path& journal,
                          LocalPolicyEffects& effects);
} // namespace widgetrail::isolation
