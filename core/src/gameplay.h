#pragma once
#include "common.h"

namespace nib {

// stable uses "osu!" for the menus and "osu!  - Artist - Title [Difficulty]"
// for maps. Fail closed on unrecognised titles. No game data is read or logged.
inline bool map_title(std::wstring_view title) {
    // Cutting Edge may decorate the client name with a branch or build label.
    // Keep all label brackets out of the difficulty check.
    auto branch = [](std::wstring_view label) {
        std::wstring key;
        for (auto c : label) {
            if (c >= L'A' && c <= L'Z') c += L'a' - L'A';
            if (c >= L'a' && c <= L'z') key += c;
        }
        return key == L"ce" || key.find(L"cuttingedge") != key.npos;
    };
    auto client = title.find(L"osu!");
    if (client == title.npos || (client && !branch(title.substr(0, client)))) return false;
    title.remove_prefix(client + 4);
    auto trim = [](std::wstring_view& s) {
        while (s.starts_with(L' ') || s.starts_with(L'\t')) s.remove_prefix(1);
    };
    trim(title);
    auto dash = title.find_first_of(L"-\u2013\u2014");
    if (dash == title.npos) return false;
    if (dash && !branch(title.substr(0, dash))) {
        auto next = title.find_first_of(L"-\u2013\u2014", dash + 1);
        if (next == title.npos || !branch(title.substr(0, next))) return false;
        dash = next;
    }
    title.remove_prefix(dash);
    title.remove_prefix(1);
    trim(title);
    auto left = title.rfind(L'['), right = title.rfind(L']');
    if (left != title.npos || right != title.npos)
        return left != title.npos && left > 0 && right != title.npos && right > left + 1;
    auto sep = title.find(L" - ");
    if (sep == title.npos || !sep) return false;
    title.remove_prefix(sep + 3);
    trim(title);
    return !title.empty();
}

// lazer logs screen transitions even when the caption stays "osu!".
// Only follow the runtime log belonging to this launch, on the housekeeping thread.
struct LazerScreen {
    bool active = false, multi = false;
    const char* status = "no screen transition yet";
    void line(std::string_view s) {
        auto pos = s.find("OsuScreenStack#");
        if (pos == s.npos || (pos = s.find(") ", pos)) == s.npos) return;
        s.remove_prefix(pos + 2);
        if (s.starts_with("entered ") || s.starts_with("resume to ")) {
            s.remove_prefix(s.starts_with("entered ") ? 8 : 10);
            active = s.starts_with("SoloPlayer#") || s.starts_with("MultiplayerPlayer#") ||
                     (multi && s.starts_with("ScreenGameplay#"));
            multi = s.starts_with("MultiplayerPlayerLoader#");
            status = active ? "gameplay" : multi ? "loading multiplayer" :
                     s.starts_with("ReplayPlayer#") ? "replay" : "menu or unsupported screen";
        } else if (s.starts_with("suspended ") || s.starts_with("exit from ")) {
            active = false;
            status = "screen suspended or closed";
            multi = s.starts_with("suspended MultiplayerPlayerLoader#");
        }
    }
};

class LazerLog {
public:
    const char* status = "waiting for runtime log";
private:
    HANDLE file_ = INVALID_HANDLE_VALUE;
    ULONGLONG retry_ = 0;
    LazerScreen screen_;
    std::string pending_;
    void open(HANDLE proc) {
        status = "cannot read process start time";
        FILETIME start, end, kernel, user;
        if (!GetProcessTimes(proc, &start, &end, &kernel, &user)) return;
        auto epoch = (((uint64_t(start.dwHighDateTime) << 32) | start.dwLowDateTime) / 10000000) - 11644473600ULL;
        wchar_t root[1024];
        auto n = GetEnvironmentVariableW(L"APPDATA", root, 1024);
        status = "appdata unavailable";
        if (!n || n >= 1024) return;
        auto dir = std::wstring(root) + L"\\osu\\logs\\";
        WIN32_FIND_DATAW data;
        HANDLE search = FindFirstFileW((dir + L"*.runtime.log").c_str(), &data);
        status = "no accessible runtime logs in %appdata%/osu/logs";
        if (search == INVALID_HANDLE_VALUE) return;
        uint64_t best = 0;
        std::wstring path;
        do {
            wchar_t* tail;
            auto when = wcstoull(data.cFileName, &tail, 10);
            if (when >= epoch && when - epoch < 120 && when > best && !wcscmp(tail,L".runtime.log")) {
                path = dir + data.cFileName;
                best = when;
            }
        } while (FindNextFileW(search, &data));
        FindClose(search);
        if (!best) { status = "no runtime log matching this launch"; return; }
        status = "cannot open runtime log";
        file_ = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                            nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    }
public:
    void reset() {
        if (file_ != INVALID_HANDLE_VALUE) CloseHandle(file_);
        file_ = INVALID_HANDLE_VALUE;
        retry_ = 0;
        pending_.clear();
        screen_ = {};
    }
    bool playing(HANDLE process) {
        if (file_ == INVALID_HANDLE_VALUE) {
            if (GetTickCount64() < retry_) return false;
            retry_ = GetTickCount64() + 1000;
            open(process);
            if (file_ == INVALID_HANDLE_VALUE) return false;
        }
        char buffer[8192];
        for (int i = 0; i < 32; ++i) {
            DWORD n;
            if (!ReadFile(file_, buffer, sizeof(buffer), &n, nullptr)) { reset(); status = "runtime log read failed"; return false; }
            if (!n) { status = screen_.status; return screen_.active; }
            pending_.append(buffer, n);
            size_t start = 0, newline;
            while ((newline = pending_.find('\n', start)) != std::string::npos) {
                screen_.line(std::string_view(pending_).substr(start, newline-start));
                start = newline+1;
            }
            pending_.erase(0, start);
            if (pending_.size() > 65536) pending_.clear();
        }
        status = "catching up with runtime log";
        return false;
    }
};

// Called on the housekeeping thread. Only inspect a caption after checking
// its process. A live process handle prevents stale cached results on PID reuse.
class Gameplay {
    const char* client_ = "none";
    const char* reason_ = "osu!.exe not seen in foreground";
    int64_t seen_ = 0, played_ = 0;
    DWORD accessError_ = 0;
    HANDLE process_ = nullptr;
    DWORD pid_ = 0;
    bool osu_ = false, lazer_ = false;
    LazerLog log_;
    HWINEVENTHOOK focus_ = nullptr, title_ = nullptr;

    // Out-of-context callbacks wake the message pump. Recheck the actual foreground
    // window there rather than trusting a queued (possibly stale) event.
    static void CALLBACK wake(HWINEVENTHOOK, DWORD, HWND, LONG, LONG, DWORD, DWORD) {}
    static HWINEVENTHOOK watch(DWORD event, DWORD pid) {
        return SetWinEventHook(event, event, nullptr, wake, pid, 0, WINEVENT_OUTOFCONTEXT);
    }
    void reset() {
        if (title_) UnhookWinEvent(title_);
        if (process_) CloseHandle(process_);
        process_ = nullptr;
        title_ = nullptr;
        log_.reset();
        osu_ = lazer_ = false;
    }
public:
    Gameplay() : focus_(watch(EVENT_SYSTEM_FOREGROUND, 0)) {}
    ~Gameplay() {
        reset();
        if (focus_) UnhookWinEvent(focus_);
    }
    DWORD interval() const { return osu_ || !focus_ ? 100 : 1000; }
    const char* last_reason() const { return reason_; }
    std::string diagnostic(int64_t sample) const {
        const auto now = qpc();
        auto age = [now](int64_t t) -> std::string {
            return t ? std::to_string(int64_t(ticks_to_ms(now - t) / 1000)) + "s ago" : "never";
        };
        std::string result = std::string("last osu!   ") + client_ + "   " + age(seen_) + "   |" + reason_ +
            "|last gameplay   " + age(played_) + "   last cell   " + age(sample);
        if (accessError_) result += "|foreground process check failed (any app), win32 " + std::to_string(accessError_);
        return result;
    }
    bool playing() {
        HWND window = GetForegroundWindow();
        DWORD pid = 0;
        if (!window || !GetWindowThreadProcessId(window, &pid) || !pid || IsIconic(window)) return false;
        if (!process_ || pid != pid_ || WaitForSingleObject(process_, 0) != WAIT_TIMEOUT) {
            reset();
            pid_ = pid;
            if (pid == GetCurrentProcessId()) return false;
            process_ = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, pid);
            if (!process_) { accessError_ = GetLastError(); return false; }
            wchar_t path[1024];
            DWORD len = 1024;
            if (!QueryFullProcessImageNameW(process_, 0, path, &len)) { accessError_ = GetLastError(); reset(); return false; }
            const auto slash = wcsrchr(path, L'\\');
            osu_ = slash && !_wcsicmp(slash + 1, L"osu!.exe");
            if (osu_) {
                const std::wstring dir(path, size_t(slash-path) + 1);
                lazer_ = GetFileAttributesW((dir + L"osu.Game.dll").c_str()) != INVALID_FILE_ATTRIBUTES ||
                         GetFileAttributesW((dir + L"realm-wrappers.dll").c_str()) != INVALID_FILE_ATTRIBUTES;
            }
            if (osu_ && !lazer_) title_ = watch(EVENT_OBJECT_NAMECHANGE, pid);
        }
        if (!osu_) return false;
        bool active;
        const char* reason;
        if (lazer_) {
            active = log_.playing(process_);
            reason = log_.status;
        } else {
            wchar_t text[1024];
            const int len = GetWindowTextW(window, text, 1024);
            active = len > 0 && len < 1023 && map_title({text, size_t(len)});
            reason = active ? "map title detected" : !len ? "window title unavailable" :
                     len == 1023 ? "window title too long" : "menu or unrecognised map title";
        }
        if (GetForegroundWindow() != window) return false;
        accessError_ = 0;
        client_ = lazer_ ? "lazer" : "stable";
        reason_ = reason;
        seen_ = qpc();
        if (active) played_ = seen_;
        return active;
    }
};
} // namespace nib
