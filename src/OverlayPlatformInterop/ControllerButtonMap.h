#pragma once

#include "ControllerIsolationCore.h"

namespace widgetrail::isolation {

// Index by the physical button bit in the normalized Xbox-style state.
// Reserved bits (including View/Menu) must pass through. Neither the Guide
// event nor the raw controller state used by WidgetRail is rewritten.
struct ControllerButtonMap final {
    static constexpr std::uint16_t Editable = 0xf3cf;
    std::array<std::uint16_t, 16> outputs{};
    // Low byte is a Windows virtual key, high byte is Ctrl / Shift / Alt.
    std::array<std::uint16_t, 18> desktop{}; // digital positions, then LT and RT
    std::uint16_t left{}, right{}; // controller, pointer, scroll
    constexpr ControllerButtonMap() noexcept {
        for (unsigned n = 0; n < outputs.size(); ++n) outputs[n] = static_cast<std::uint16_t>(1u << n);
    }
    [[nodiscard]] constexpr bool valid() const noexcept {
        if (left > 2 || right > 2) return false;
        for (unsigned n = 0; n < desktop.size(); ++n) {
            if (const auto binding = desktop[n]) {
                if (binding > 0x7ff || (n < outputs.size() && (!(Editable & (1u << n)) || outputs[n]))) return false;
                const auto key = binding & 255;
                if (!(binding == 1 || binding == 2 || binding == 4 ||
                    key == 8 || key == 9 || key == 13 || key == 27 ||
                    (key >= 32 && key <= 40) || key == 45 || key == 46 ||
                    (key >= 48 && key <= 57) || (key >= 65 && key <= 90) ||
                    (key >= 112 && key <= 123))) return false;
            }
        }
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
        if (desktop[16]) state.leftTrigger = 0;
        if (desktop[17]) state.rightTrigger = 0;
        if (left) state.leftThumbX = state.leftThumbY = 0;
        if (right) state.rightThumbX = state.rightThumbY = 0;
        return state;
    }
    friend constexpr bool operator==(const ControllerButtonMap&, const ControllerButtonMap&) noexcept = default;
};

} // namespace widgetrail::isolation
