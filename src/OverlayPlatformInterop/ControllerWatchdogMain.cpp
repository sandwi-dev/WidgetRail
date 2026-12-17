#include "ControllerWatchdog.h"

int wmain(int argc, wchar_t** argv) {
    using namespace widgetrail::isolation;
    try {
        NativeLocalPolicyEffects effects;
        return RunControllerWatchdog(argc, argv, LocalControllerJournalPath(), effects);
    } catch (...) {
        // Leave the journal intact for Settings or the next startup.
        return 7;
    }
}
