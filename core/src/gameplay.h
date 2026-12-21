#pragma once
#include "common.h"

namespace nib {

// stable uses "osu!" for the menus and "osu!  - Artist - Title [Difficulty]"
// for maps. Fail closed on unrecognised titles. No game data is read or logged.
inline bool map_title(std::wstring_view title) {
    if (!title.starts_with(L"osu!")) return false;
    title.remove_prefix(4);
    while (title.starts_with(L' ')) title.remove_prefix(1);
    if (!title.starts_with(L"- ")) return false;
    title.remove_prefix(2);
    auto left = title.rfind(L'['), right = title.rfind(L']');
    return left != title.npos && left > 0 && right != title.npos && right > left + 1;
}

// lazer logs screen transitions even when the caption stays "osu!".
// Only follow the runtime log belonging to this launch, on the housekeeping thread.
struct LazerScreen {
    bool active = false, multi = false;
    void line(std::string_view s) {
        auto pos = s.find("OsuScreenStack#");
        if (pos == s.npos || (pos = s.find(") ", pos)) == s.npos) return;
        s.remove_prefix(pos + 2);
        if (s.starts_with("entered ") || s.starts_with("resume to ")) {
            s.remove_prefix(s.starts_with("entered ") ? 8 : 10);
            active = s.starts_with("SoloPlayer#") || (multi && s.starts_with("ScreenGameplay#"));
            multi = s.starts_with("MultiplayerPlayerLoader#");
        } else if (s.starts_with("suspended ") || s.starts_with("exit from ")) {
            active = false;
            multi = s.starts_with("suspended MultiplayerPlayerLoader#");
        }
    }
};

class LazerLog {
    HANDLE file_ = INVALID_HANDLE_VALUE;
    ULONGLONG retry_ = 0;
    LazerScreen screen_;
    std::string pending_;
    void open(HANDLE proc) {
        FILETIME start, end, kernel, user;
        if (!GetProcessTimes(proc, &start, &end, &kernel, &user)) return;
        auto epoch = (((uint64_t(start.dwHighDateTime) << 32) | start.dwLowDateTime) / 10000000) - 11644473600ULL;
        wchar_t root[1024];
        auto n = GetEnvironmentVariableW(L"APPDATA", root, 1024);
        if (!n || n >= 1024) return;
        auto dir = std::wstring(root) + L"\\osu\\logs\\";
        WIN32_FIND_DATAW data;
        HANDLE search = FindFirstFileW((dir + L"*.runtime.log").c_str(), &data);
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
        if (!best) return;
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
            if (!ReadFile(file_, buffer, sizeof(buffer), &n, nullptr)) { reset(); return false; }
            if (!n) return screen_.active;
            pending_.append(buffer, n);
            size_t start = 0, newline;
            while ((newline = pending_.find('\n', start)) != std::string::npos) {
                screen_.line(std::string_view(pending_).substr(start, newline-start));
                start = newline+1;
            }
            pending_.erase(0, start);
            if (pending_.size() > 65536) pending_.clear();
        }
        return false; // still catching up
    }
};

// Called on the housekeeping thread. Only inspect a caption after checking
// its process. A live process handle prevents stale cached results on PID reuse.
class Gameplay {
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
    bool playing() {
        HWND window = GetForegroundWindow();
        DWORD pid = 0;
        if (!window || !GetWindowThreadProcessId(window, &pid) || !pid || IsIconic(window)) return false;
        if (!process_ || pid != pid_ || WaitForSingleObject(process_, 0) != WAIT_TIMEOUT) {
            reset();
            pid_ = pid;
            if (pid == GetCurrentProcessId()) return false;
            process_ = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, FALSE, pid);
            if (!process_) return false;
            wchar_t path[1024];
            DWORD len = 1024;
            if (!QueryFullProcessImageNameW(process_, 0, path, &len)) return false;
            const auto slash = wcsrchr(path, L'\\');
            osu_ = slash && !_wcsicmp(slash + 1, L"osu!.exe");
            if (osu_) lazer_ = GetFileAttributesW((std::wstring(path, size_t(slash-path)) +
                L"\\realm-wrappers.dll").c_str()) != INVALID_FILE_ATTRIBUTES;
            if (osu_ && !lazer_) title_ = watch(EVENT_OBJECT_NAMECHANGE, pid);
        }
        if (!osu_) return false;
        if (lazer_) return log_.playing(process_) && GetForegroundWindow() == window;
        wchar_t text[1024];
        const int len = GetWindowTextW(window, text, 1024);
        return len > 0 && len < 1023 && map_title({text, size_t(len)}) && GetForegroundWindow() == window;
    }
};
} // namespace nib
