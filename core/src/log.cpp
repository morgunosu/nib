#include "log.h"

#include <cstdarg>
#include <deque>
#include <mutex>

#include "common.h"

namespace nib {

static std::mutex g_mu;
static std::deque<std::string> g_ring;
static FILE* g_file = nullptr;
static std::wstring g_path;
static std::function<void(const std::string&)> g_sink;

void log_open() {
    std::lock_guard lk(g_mu);
    if (g_file) return;
    g_path = state_dir() + L"\\core.log";
    g_file = _wfopen(g_path.c_str(), L"a");
    if (g_file) fseek(g_file, 0, SEEK_END);
}

void logf(Lvl lvl, const char* tag, const char* fmt, ...) {
    char msg[1024];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(msg, sizeof msg, fmt, ap);
    va_end(ap);
    for (char* c = msg; *c; c++)
        if (*c == '\n' || *c == '\r') *c = ' ';  // one log entry = one line, also on the wire

    SYSTEMTIME st;
    GetLocalTime(&st);
    static const char* names[] = {"dbg", "inf", "wrn", "err"};
    char line[1200];
    snprintf(line, sizeof line, "%04d-%02d-%02d %02d:%02d:%02d %s %-5s %s",
             st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond,
             names[int(lvl)], tag, msg);

    std::function<void(const std::string&)> sink;
    {
        std::lock_guard lk(g_mu);
        g_ring.emplace_back(line);
        if (g_ring.size() > 500) g_ring.pop_front();
        if (g_file && ftell(g_file) >= 1024 * 1024) {
            fclose(g_file);
            MoveFileExW(g_path.c_str(), (g_path + L".1").c_str(), MOVEFILE_REPLACE_EXISTING);
            g_file = _wfopen(g_path.c_str(), L"w");
        }
        if (g_file) {
            fputs(line, g_file);
            fputc('\n', g_file);
            fflush(g_file);
        }
        sink = g_sink;
    }
    if (sink) sink(line);
}

std::vector<std::string> log_tail(size_t n) {
    std::lock_guard lk(g_mu);
    size_t start = g_ring.size() > n ? g_ring.size() - n : 0;
    return {g_ring.begin() + long(start), g_ring.end()};
}

void log_sink(std::function<void(const std::string&)> sink) {
    std::lock_guard lk(g_mu);
    g_sink = std::move(sink);
}

} // namespace nib
