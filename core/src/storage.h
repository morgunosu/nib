#pragma once
#include "common.h"

namespace nib {

// Commit only after the complete payload has reached the file and close succeeded.
inline bool write_file(const std::wstring& path, const std::string& text) {
    const auto tmp = path + L".tmp";
    FILE* f = _wfopen(tmp.c_str(), L"wb");
    if (!f) return false;
    const bool full = fwrite(text.data(), 1, text.size(), f) == text.size() && !ferror(f);
    const bool closed = fclose(f) == 0;
    if (full && closed && MoveFileExW(tmp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING)) return true;
    DeleteFileW(tmp.c_str());
    return false;
}

} // namespace nib
