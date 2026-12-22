// nib core - the tablet driver process. common bits shared by every unit.
#pragma once

#ifdef _WIN32
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0A00
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#else
#include <chrono>
#endif

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <string_view>
#include <vector>

namespace nib {

inline constexpr const char* kName = "nib";
inline constexpr const char* kVersion = "0.6.3";
inline constexpr const char* kCodename = "5b";
inline constexpr const wchar_t* kPipeName = L"\\\\.\\pipe\\nib-core";

#ifdef _WIN32
inline int64_t qpc() {
    LARGE_INTEGER v;
    QueryPerformanceCounter(&v);
    return v.QuadPart;
}

inline int64_t qpf() {
    static const int64_t f = [] {
        LARGE_INTEGER v;
        QueryPerformanceFrequency(&v);
        return v.QuadPart;
    }();
    return f;
}

#else
inline int64_t qpc() {
    using namespace std::chrono;
    return duration_cast<nanoseconds>(steady_clock::now().time_since_epoch()).count();
}
inline constexpr int64_t qpf() { return 1000000000; }
#endif

inline double ticks_to_ms(int64_t t) { return double(t) * 1000.0 / double(qpf()); }

std::string narrow(std::wstring_view w);
std::wstring widen(std::string_view s);

// %APPDATA%\nib (config) and %LOCALAPPDATA%\nib (logs). created on demand.
std::wstring config_dir();
std::wstring state_dir();

// split on whitespace
std::vector<std::string> split_ws(std::string_view s);
std::string trim(std::string_view s);
std::string lower(std::string s);

} // namespace nib
