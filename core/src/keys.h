// key names used in profiles ("bind.aux1 key Z", "bind.pen1 key LCtrl+Z").
// the UI uses the same names; keep ui/KeyNames.cs in sync.
#pragma once
#include <cstdint>
#include <string_view>

namespace nib {

struct KeyName {
    const char* name;
    uint8_t vk;
};

inline constexpr KeyName kKeys[] = {
    {"A", 'A'}, {"B", 'B'}, {"C", 'C'}, {"D", 'D'}, {"E", 'E'}, {"F", 'F'}, {"G", 'G'}, {"H", 'H'}, {"I", 'I'},
    {"J", 'J'}, {"K", 'K'}, {"L", 'L'}, {"M", 'M'}, {"N", 'N'}, {"O", 'O'}, {"P", 'P'}, {"Q", 'Q'}, {"R", 'R'},
    {"S", 'S'}, {"T", 'T'}, {"U", 'U'}, {"V", 'V'}, {"W", 'W'}, {"X", 'X'}, {"Y", 'Y'}, {"Z", 'Z'},
    {"0", '0'}, {"1", '1'}, {"2", '2'}, {"3", '3'}, {"4", '4'}, {"5", '5'}, {"6", '6'}, {"7", '7'}, {"8", '8'},
    {"9", '9'},
    {"F1", 0x70}, {"F2", 0x71}, {"F3", 0x72}, {"F4", 0x73}, {"F5", 0x74}, {"F6", 0x75}, {"F7", 0x76},
    {"F8", 0x77}, {"F9", 0x78}, {"F10", 0x79}, {"F11", 0x7A}, {"F12", 0x7B}, {"F13", 0x7C}, {"F14", 0x7D},
    {"F15", 0x7E}, {"F16", 0x7F}, {"F17", 0x80}, {"F18", 0x81}, {"F19", 0x82}, {"F20", 0x83}, {"F21", 0x84},
    {"F22", 0x85}, {"F23", 0x86}, {"F24", 0x87},
    {"Space", 0x20}, {"Enter", 0x0D}, {"Escape", 0x1B}, {"Tab", 0x09}, {"Backspace", 0x08},
    {"Insert", 0x2D}, {"Delete", 0x2E}, {"Home", 0x24}, {"End", 0x23}, {"PageUp", 0x21}, {"PageDown", 0x22},
    {"Up", 0x26}, {"Down", 0x28}, {"Left", 0x25}, {"Right", 0x27},
    {"LShift", 0xA0}, {"RShift", 0xA1}, {"LCtrl", 0xA2}, {"RCtrl", 0xA3}, {"LAlt", 0xA4}, {"RAlt", 0xA5},
    {"LWin", 0x5B}, {"RWin", 0x5C}, {"Menu", 0x5D},
    {"CapsLock", 0x14}, {"ScrollLock", 0x91}, {"NumLock", 0x90}, {"PrintScreen", 0x2C}, {"Pause", 0x13},
    {"Minus", 0xBD}, {"Equal", 0xBB}, {"LBracket", 0xDB}, {"RBracket", 0xDD}, {"Backslash", 0xDC},
    {"Semicolon", 0xBA}, {"Quote", 0xDE}, {"Comma", 0xBC}, {"Period", 0xBE}, {"Slash", 0xBF}, {"Grave", 0xC0},
    {"Num0", 0x60}, {"Num1", 0x61}, {"Num2", 0x62}, {"Num3", 0x63}, {"Num4", 0x64}, {"Num5", 0x65},
    {"Num6", 0x66}, {"Num7", 0x67}, {"Num8", 0x68}, {"Num9", 0x69},
    {"NumMul", 0x6A}, {"NumAdd", 0x6B}, {"NumSub", 0x6D}, {"NumDecimal", 0x6E}, {"NumDiv", 0x6F},
    {"VolumeMute", 0xAD}, {"VolumeDown", 0xAE}, {"VolumeUp", 0xAF},
    {"MediaNext", 0xB0}, {"MediaPrev", 0xB1}, {"MediaStop", 0xB2}, {"MediaPlay", 0xB3},
};

inline uint8_t key_vk(std::string_view name) {
    for (const auto& k : kKeys) {
        std::string_view n = k.name;
        if (n.size() != name.size()) continue;
        bool eq = true;
        for (size_t i = 0; i < n.size() && eq; i++) {
            char a = n[i], b = name[i];
            if (a >= 'A' && a <= 'Z') a = char(a - 'A' + 'a');
            if (b >= 'A' && b <= 'Z') b = char(b - 'A' + 'a');
            eq = a == b;
        }
        if (eq) return k.vk;
    }
    return 0;
}

inline const char* key_name(uint8_t vk) {
    for (const auto& k : kKeys)
        if (k.vk == vk) return k.name;
    return nullptr;
}

} // namespace nib
