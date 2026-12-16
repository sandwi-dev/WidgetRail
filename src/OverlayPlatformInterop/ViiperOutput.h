#pragma once
#include "ControllerIsolationRoutingSession.h"
#include <memory>
#include <stop_token>

namespace widgetrail::isolation {
// Helper exit can precede PnP removal. Query the last owned instance only.
[[nodiscard]] bool ViiperRetirementPending() noexcept;
#if defined(WRAIL_VIIPER_STUB_DEVNODE)
bool TestViiperDeviceGone(const ControllerDeviceNodeIdentity&) noexcept;
#endif
[[nodiscard]] bool ViiperReady() noexcept;
[[nodiscard]] std::unique_ptr<ControllerIsolationOutput> MakeViiperOutput(
    std::uint32_t kind, std::stop_token stop, void* wakeEvent = nullptr);
}
