#pragma once

#include <GameInput.h>
#include <wrl/client.h>
#include <memory>
#include <mutex>

namespace widgetrail::platform {

// Keep one query-only runtime across repeated status reads and device arrivals.
// Releasing GameInputRedist from a DLL static destructor during loader shutdown
// can fail fast. Only platform sessions own a strong reference to the cache.
// A standalone prerequisite check can use GameInput without retaining it.
struct GameInputQueryCache final {
    Microsoft::WRL::ComPtr<GameInput::v3::IGameInput> input;
};

inline std::mutex queryMutex;
inline std::weak_ptr<GameInputQueryCache> queryCache;

inline std::shared_ptr<GameInputQueryCache> RetainGameInputQueries() noexcept {
    const std::scoped_lock lock(queryMutex);
    if (auto cache = queryCache.lock()) return cache;
    try {
        auto cache = std::make_shared<GameInputQueryCache>();
        queryCache = cache;
        return cache;
    } catch (...) { return {}; }
}

inline Microsoft::WRL::ComPtr<GameInput::v3::IGameInput> AcquireGameInputQueryRuntime() noexcept {
    const std::scoped_lock lock(queryMutex);
    auto cache = queryCache.lock();
    if (cache && cache->input) return cache->input;
    Microsoft::WRL::ComPtr<GameInput::v3::IGameInput> candidate;
    if (FAILED(GameInput::v3::GameInputCreate(candidate.GetAddressOf()))) return {};
    if (cache) cache->input = candidate;
    return candidate;
}

// GameInput v3 can fail callback retirement if two blocking
// enumerations share its dispatcher. Lock only for registration through
// retirement. Ordinary readiness reads and gameplay remain independent.
inline std::mutex enumerationMutex;

class GameInputDeviceEnumeration final {
    std::unique_lock<std::mutex> lock_{enumerationMutex};
    Microsoft::WRL::ComPtr<GameInput::v3::IGameInput> input_{AcquireGameInputQueryRuntime()};
public:
    [[nodiscard]] GameInput::v3::IGameInput* Get() const noexcept { return input_.Get(); }
};

} // namespace widgetrail::platform
