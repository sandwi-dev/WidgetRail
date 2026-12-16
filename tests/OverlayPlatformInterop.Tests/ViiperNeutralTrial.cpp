// Manual hardware validation only. Must never run as part of TestPolicy.
#include "ViiperOutput.h"
#include <windows.h>
#include <cstdio>
#include <string_view>

int main(int argc, char** argv) {
    using namespace widgetrail::isolation;
    if (argc != 3 || std::string_view(argv[1]) != "--attach-neutral") return 1;
    const std::string_view mode(argv[2]);
    const auto kind = mode == "xbox" ? 2U : mode == "sony" ? 3U : 0U;
    if (!kind || !ViiperReady()) return 2;
    auto target = MakeViiperOutput(kind, {});
    if (!target->OpenOwnedTarget()) return 3;
    if (!target->OwnedDeviceInstance().valid()) return 4;
    std::puts("verified target ready");
    std::fflush(stdout);
    const auto end = GetTickCount64() + 8000;
    while (GetTickCount64() < end && target->Healthy()) {
        if (!target->SubmitNeutral()) return 5;
        Sleep(20);
    }
    const auto lost = !target->Healthy();
    target->RemoveOwnedTarget();
    if (target->OwnedDeviceInstance().valid() || target->Healthy() || target->Submit({})) return 6;
    const auto removed = GetTickCount64();
    while (ViiperRetirementPending()) {
        if (GetTickCount64() - removed >= 5000) return 7;
        Sleep(20);
    }
    std::printf("Windows device retirement confirmed after %llu ms\n", GetTickCount64() - removed);
    std::puts(lost ? "verified output loss and retirement" : "verified clean retirement");
    return 0;
}
