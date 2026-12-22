#pragma once

#include "ControllerIsolationCore.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>

namespace widgetrail::isolation {

// Bounded in-process edge queue. Gameplay routing never waits for this UI consumer.
class ControllerIsolationInputEventQueue final {
public:
    static constexpr std::size_t Capacity = 256;
    [[nodiscard]] bool BeginInteraction() noexcept {
        if (generation_ == std::numeric_limits<std::uint64_t>::max()) return false;
        Clear(); ++generation_; active_ = true; return true;
    }
    void DiscardPending() noexcept { Clear(); }
    void RetireInteraction() noexcept { active_ = false; Clear(); }
    [[nodiscard]] bool Push(const GamepadState& state, std::uint64_t ordinal) noexcept {
        if (!active_) return true;
        if (ordinal == 0) return false;
        // A DualSense reports even at rest. While WinUI is starting or busy,
        // collapse a run of equivalent states to its latest sample. Never
        // merge across a digital edge, trigger change or active stick motion.
        if (count_) {
            auto& tail = events_[(head_ + count_ - 1) % events_.size()];
            if (tail.state == state ||
                (tail.state.buttons == state.buttons &&
                 tail.state.leftTrigger == state.leftTrigger &&
                 tail.state.rightTrigger == state.rightTrigger &&
                 Centered(tail.state) && Centered(state))) {
                tail = {state, ordinal};
                return true;
            }
        }
        if (count_ == events_.size()) return false;
        events_[(head_ + count_) % events_.size()] = {state, ordinal}; ++count_;
        return true;
    }
    [[nodiscard]] std::optional<GamepadState> TakeNext() noexcept {
        if (count_ == 0) return std::nullopt;
        const auto result = events_[head_].state;
        head_ = (head_ + 1) % events_.size(); --count_; return result;
    }
    [[nodiscard]] std::size_t size() const noexcept { return count_; }
private:
    static bool Centered(GamepadState state) noexcept {
        state.buttons = state.leftTrigger = state.rightTrigger = 0;
        return ControllerIsolationNeutralEntry(state);
    }
    struct Event final { GamepadState state{}; std::uint64_t ordinal{}; };
    std::array<Event, Capacity> events_{};
    std::size_t head_{}, count_{};
    std::uint64_t generation_{};
    bool active_{};
    void Clear() noexcept { head_ = 0; count_ = 0; }
};

} // namespace widgetrail::isolation
