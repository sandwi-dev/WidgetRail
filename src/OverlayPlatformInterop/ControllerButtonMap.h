#pragma once

#include "ControllerIsolationCore.h"

namespace widgetrail::isolation {

// Index by the physical button bit in the normalized Xbox-style state.
// Reserved bits (including View/Menu) must pass through. Neither the Guide
// event nor the raw controller state used by WidgetRail is rewritten.
struct ControllerButtonMap final {
    static constexpr std::uint16_t Editable = 0xf3cf;
    std::array<std::uint16_t, 16> outputs{};
    constexpr ControllerButtonMap() noexcept {
        for (unsigned n = 0; n < outputs.size(); ++n) outputs[n] = static_cast<std::uint16_t>(1u << n);
    }
    [[nodiscard]] constexpr bool valid() const noexcept {
        for (unsigned n = 0; n < outputs.size(); ++n) {
            const auto source = 1u << n;
            const auto value = outputs[n];
            if (!(source & Editable)) {
                if (value != source) return false;
            } else if ((value & ~Editable) || (value && (value & (value - 1)))) {
                return false; // A single button or disabled. Never synthesize chords.
            }
        }
        return true;
    }
    [[nodiscard]] constexpr GamepadState Apply(GamepadState state) const noexcept {
        const auto pressed = state.buttons;
        state.buttons = 0;
        for (unsigned n = 0; n < outputs.size(); ++n) {
            if (pressed & (1u << n)) state.buttons |= outputs[n];
        }
        return state;
    }
    friend constexpr bool operator==(const ControllerButtonMap&, const ControllerButtonMap&) noexcept = default;
};

} // namespace widgetrail::isolation
