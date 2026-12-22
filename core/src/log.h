// ring-buffered log. never called from the per-report path.
#pragma once
#include <functional>
#include <string>
#include <vector>

namespace nib {

enum class Lvl { dbg, inf, wrn, err };

void log_open();  // %LOCALAPPDATA%\nib\core.log and one rotated file
void logf(Lvl lvl, const char* tag, const char* fmt, ...) __attribute__((format(gnu_printf, 3, 4)));  // ucrt: %zu ok
std::vector<std::string> log_tail(size_t n);
void log_sink(std::function<void(const std::string&)> sink);  // every new line, e.g. to the ipc client

} // namespace nib

#define LOGD(tag, ...) ::nib::logf(::nib::Lvl::dbg, tag, __VA_ARGS__)
#define LOGI(tag, ...) ::nib::logf(::nib::Lvl::inf, tag, __VA_ARGS__)
#define LOGW(tag, ...) ::nib::logf(::nib::Lvl::wrn, tag, __VA_ARGS__)
#define LOGE(tag, ...) ::nib::logf(::nib::Lvl::err, tag, __VA_ARGS__)
