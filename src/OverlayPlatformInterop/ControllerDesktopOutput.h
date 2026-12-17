#pragma once
#include "ControllerButtonMap.h"
#include <windows.h>
#include <cmath>

namespace widgetrail::isolation {

// Lives on the existing exclusive owner thread. Each shortcut is a single
// stroke. Only mouse buttons remain down between reports (drag and drop).
struct DesktopInputSink {
    static bool Send(INPUT* events, UINT count) noexcept {
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
        (void)events; (void)count;
        return false;
#else
        const auto sent = SendInput(count, events, sizeof(INPUT));
        if (sent && sent < count) {
            for (UINT n = sent; n > 0; --n) {
                auto event = events[n - 1];
                if (event.type == INPUT_KEYBOARD && !(event.ki.dwFlags & KEYEVENTF_KEYUP)) {
                    event.ki.dwFlags |= KEYEVENTF_KEYUP;
                    SendInput(1, &event, sizeof(INPUT));
                }
            }
        }
        return sent == count;
#endif
    }
    static bool Down(int vk) noexcept {
#if defined(WRAIL_LOCAL_CONTROLLER_TESTING)
        (void)vk;
        return false;
#else
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
#endif
    }
};

template<class Sink = DesktopInputSink>
class ControllerDesktopOutput {
    unsigned pressed_{}, held_{};
    double x_{}, y_{}, wheel_{}, horizontal_{};
    double dx_{}, dy_{}, scroll_{}, pan_{};
    ULONGLONG last_{};

    static bool Mouse(DWORD flags, LONG x = 0, LONG y = 0, LONG delta = 0) noexcept {
        INPUT input{};
        input.type = INPUT_MOUSE;
        input.mi = {x, y, static_cast<DWORD>(delta), flags, 0, 0};
        return Sink::Send(&input, 1);
    }
    void Buttons(unsigned desired) noexcept {
        constexpr DWORD down[]{MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_MIDDLEDOWN};
        constexpr DWORD up[]{MOUSEEVENTF_LEFTUP, MOUSEEVENTF_RIGHTUP, MOUSEEVENTF_MIDDLEUP};
        for (unsigned i = 0; i < 3; ++i) {
            const auto bit = 1u << i;
            if (((desired ^ held_) & bit) && Mouse((desired & bit) ? down[i] : up[i])) held_ ^= bit;
        }
    }
    static void Stroke(unsigned binding) noexcept {
        INPUT keys[8]{};
        UINT count{};
        auto add = [&](WORD key) {
            auto& k = keys[count++];
            k.type = INPUT_KEYBOARD;
            k.ki.wVk = key;
            if (key >= VK_PRIOR && key <= VK_DELETE) k.ki.dwFlags = KEYEVENTF_EXTENDEDKEY;
        };
        const auto key = static_cast<WORD>(binding & 255);
        if (Sink::Down(key)) return;
        if ((binding & 256) && !Sink::Down(VK_CONTROL)) add(VK_CONTROL);
        if ((binding & 512) && !Sink::Down(VK_SHIFT)) add(VK_SHIFT);
        if ((binding & 1024) && !Sink::Down(VK_MENU)) add(VK_MENU);
        add(key);
        for (UINT n = count; n > 0; --n) {
            keys[count] = keys[n - 1];
            keys[count++].ki.dwFlags |= KEYEVENTF_KEYUP;
        }
        Sink::Send(keys, count);
    }
    void Stick(unsigned role, double x, double y) noexcept {
        if (!role) return;
        const double radius = std::sqrt(x*x + y*y);
        if (radius < 7500) return;
        const double speed = (std::min)(1.0, (radius - 7500) / 25267);
        const double scale = speed * speed / radius;
        if (role == 1) { dx_ += scale*x; dy_ -= scale*y; }
        else if (std::abs(y) >= std::abs(x)) scroll_ += scale*y;
        else pan_ += scale*x;
    }
public:
    void Release() noexcept {
        Buttons(0);
        pressed_ = 0;
        last_ = 0;
        dx_ = dy_ = scroll_ = pan_ = x_ = y_ = wheel_ = horizontal_ = 0;
    }
    void Observe(const ControllerButtonMap& map, const GamepadState& state) noexcept {
        // Use the same actuation and neutral boundaries as the exclusive owner.
        // Between them retain the last state so a shallow pull cannot chatter.
        auto active = [&](unsigned bit, unsigned depth) { return depth >= 30 || (depth > 24 && (pressed_ & bit)); };
        unsigned pressed = state.buttons;
        if (active(1u << 16, state.leftTrigger)) pressed |= 1u << 16;
        if (active(1u << 17, state.rightTrigger)) pressed |= 1u << 17;
        unsigned desired{};
        for (unsigned n = 0; n < map.desktop.size(); ++n) {
            const auto binding = map.desktop[n];
            const auto bit = 1u << n;
            if (!binding || !(pressed & bit)) continue;
            if (binding <= 4) desired |= binding;
            else if (!(pressed_ & bit)) Stroke(binding);
        }
        Buttons(desired);
        pressed_ = pressed;
        dx_ = dy_ = scroll_ = pan_ = 0;
        Stick(map.left, state.leftThumbX, state.leftThumbY);
        Stick(map.right, state.rightThumbX, state.rightThumbY);
        if (!scroll_) wheel_ = 0;
        if (!pan_) horizontal_ = 0;
        if (!dx_ && !dy_) x_ = y_ = 0;
    }
    bool Tick(ULONGLONG now) noexcept {
        if (!dx_ && !dy_ && !scroll_ && !pan_) { last_ = 0; return false; }
        const auto elapsed = last_ ? (std::min)(now - last_, 32ull) : 0;
        last_ = now;
        auto consume = [elapsed](double& remainder, double rate) {
            remainder += rate * static_cast<double>(elapsed);
            const auto whole = static_cast<LONG>(remainder);
            remainder -= whole;
            return whole;
        };
        const auto x = consume(x_, dx_*1.55), y = consume(y_, dy_*1.55);
        if (x || y) Mouse(MOUSEEVENTF_MOVE, x, y);
        if (const auto amount = consume(wheel_, scroll_*.012)) Mouse(MOUSEEVENTF_WHEEL, 0, 0, amount*WHEEL_DELTA);
        if (const auto amount = consume(horizontal_, pan_*.012)) Mouse(MOUSEEVENTF_HWHEEL, 0, 0, amount*WHEEL_DELTA);
        return true;
    }
};
} // namespace widgetrail::isolation
