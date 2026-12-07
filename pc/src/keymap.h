// Keyboard and mouse translation from SDL to what the phone expects.
// SDL scancodes 4..231 are USB HID keyboard usages, so keys go to the phone as raw HID
// reports and the phone applies its own keyboard layout, like a physical keyboard.
#pragma once

#include <array>
#include <cstdint>
#include <set>

#include <SDL.h>

#include "protocol.h"

namespace dx {

class HidKeyboard {
public:
    // Returns true if the 8-byte boot report changed.
    bool key(SDL_Scancode sc, bool down) {
        int usage = int(sc);
        if (usage >= 0xE0 && usage <= 0xE7) {
            uint8_t bit = uint8_t(1u << (usage - 0xE0));
            uint8_t before = modifiers_;
            modifiers_ = down ? uint8_t(modifiers_ | bit) : uint8_t(modifiers_ & ~bit);
            return before != modifiers_;
        }
        if (usage < 4 || usage > 0xA4) return false;  // not a keyboard-page key the boot report can carry
        if (down) return keys_.insert(uint8_t(usage)).second;
        return keys_.erase(uint8_t(usage)) > 0;
    }
    void clear() { keys_.clear(); modifiers_ = 0; }
    bool empty() const { return keys_.empty() && modifiers_ == 0; }

    std::array<uint8_t, 8> report() const {
        std::array<uint8_t, 8> r{};
        r[0] = modifiers_;
        size_t i = 2;
        if (keys_.size() > 6) {
            for (size_t k = 2; k < 8; k++) r[k] = 0x01;  // ErrorRollOver
            return r;
        }
        for (uint8_t k : keys_) r[i++] = k;
        return r;
    }

private:
    std::set<uint8_t> keys_;
    uint8_t modifiers_ = 0;
};

// SDL keys outside the keyboard page that map to HID consumer-control usages (media keys).
inline uint16_t consumer_usage(SDL_Scancode sc) {
    switch (sc) {
        case SDL_SCANCODE_AUDIONEXT: return 0xB5;
        case SDL_SCANCODE_AUDIOPREV: return 0xB6;
        case SDL_SCANCODE_AUDIOSTOP: return 0xB7;
        case SDL_SCANCODE_AUDIOPLAY: return 0xCD;
        case SDL_SCANCODE_AUDIOMUTE: return 0xE2;
        case SDL_SCANCODE_MUTE: return 0xE2;
        case SDL_SCANCODE_VOLUMEUP: return 0xE9;
        case SDL_SCANCODE_VOLUMEDOWN: return 0xEA;
        case SDL_SCANCODE_MEDIASELECT: return 0x183;
        case SDL_SCANCODE_MAIL: return 0x18A;
        case SDL_SCANCODE_CALCULATOR: return 0x192;
        case SDL_SCANCODE_COMPUTER: return 0x194;
        case SDL_SCANCODE_AC_SEARCH: return 0x221;
        case SDL_SCANCODE_AC_HOME: return 0x223;
        case SDL_SCANCODE_AC_BACK: return 0x224;
        case SDL_SCANCODE_AC_FORWARD: return 0x225;
        case SDL_SCANCODE_AC_STOP: return 0x226;
        case SDL_SCANCODE_AC_REFRESH: return 0x227;
        case SDL_SCANCODE_AC_BOOKMARKS: return 0x22A;
        case SDL_SCANCODE_BRIGHTNESSUP: return 0x6F;
        case SDL_SCANCODE_BRIGHTNESSDOWN: return 0x70;
        default: return 0;
    }
}

inline uint32_t mouse_button(uint8_t sdl_button) {
    switch (sdl_button) {
        case SDL_BUTTON_LEFT: return proto::BUTTON_PRIMARY;
        case SDL_BUTTON_RIGHT: return proto::BUTTON_SECONDARY;
        case SDL_BUTTON_MIDDLE: return proto::BUTTON_TERTIARY;
        case SDL_BUTTON_X1: return proto::BUTTON_BACK;
        case SDL_BUTTON_X2: return proto::BUTTON_FORWARD;
        default: return 0;
    }
}

}  // namespace dx
