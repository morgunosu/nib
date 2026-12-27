#include "hid.h"

#include <setupapi.h>
extern "C" {
#include <hidsdi.h>
#include <hidpi.h>
}

#include <algorithm>

#include "log.h"

namespace nib {

static bool parse_ids(const std::wstring& path, uint16_t& vid, uint16_t& pid) {
    // \\?\hid#vid_056a&pid_037a&mi_00&col01#...
    std::wstring p = path;
    std::transform(p.begin(), p.end(), p.begin(), ::towlower);
    auto v = p.find(L"vid_");
    auto d = p.find(L"pid_");
    if (v == std::wstring::npos || d == std::wstring::npos) return false;
    vid = uint16_t(wcstoul(p.c_str() + v + 4, nullptr, 16));
    pid = uint16_t(wcstoul(p.c_str() + d + 4, nullptr, 16));
    return true;
}

static int parse_iface(const std::wstring& path) {
    std::wstring p = path;
    std::transform(p.begin(), p.end(), p.begin(), ::towlower);
    auto m = p.find(L"&mi_");
    return m == std::wstring::npos ? -1 : int(wcstoul(p.c_str() + m + 4, nullptr, 16));
}

static bool indexed_string(HANDLE h, uint8_t index, std::string& out) {
    wchar_t buf[256] = {};
    if (!HidD_GetIndexedString(h, index, buf, sizeof buf - sizeof(wchar_t))) return false;
    out = narrow(buf);
    return true;
}

static bool query(HidInfo& info) {
    // access 0: attributes and caps are readable even for devices opened exclusively by the os (mice, keyboards)
    HANDLE h = CreateFileW(info.path.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;

    HIDD_ATTRIBUTES attr{};
    attr.Size = sizeof attr;
    if (HidD_GetAttributes(h, &attr)) {
        info.vid = attr.VendorID;
        info.pid = attr.ProductID;
    }

    PHIDP_PREPARSED_DATA pp = nullptr;
    if (HidD_GetPreparsedData(h, &pp)) {
        HIDP_CAPS caps{};
        if (HidP_GetCaps(pp, &caps) == HIDP_STATUS_SUCCESS) {
            info.inLen = caps.InputReportByteLength;
            info.outLen = caps.OutputReportByteLength;
            info.featLen = caps.FeatureReportByteLength;
            info.usagePage = caps.UsagePage;
            info.usage = caps.Usage;
        }
        HidD_FreePreparsedData(pp);
    }

    wchar_t name[128] = {};
    if (HidD_GetProductString(h, name, sizeof name)) info.product = narrow(name);

    CloseHandle(h);
    return true;
}

GUID hid_class_guid() {
    GUID guid;
    HidD_GetHidGuid(&guid);
    return guid;
}

std::vector<HidInfo> hid_enumerate(const std::vector<uint16_t>& vids) {
    std::vector<HidInfo> out;
    GUID guid;
    HidD_GetHidGuid(&guid);
    HDEVINFO set = SetupDiGetClassDevsW(&guid, nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (set == INVALID_HANDLE_VALUE) return out;

    SP_DEVICE_INTERFACE_DATA ifd{};
    ifd.cbSize = sizeof ifd;
    std::vector<uint8_t> detailBuf;
    for (DWORD i = 0; SetupDiEnumDeviceInterfaces(set, nullptr, &guid, i, &ifd); i++) {
        DWORD need = 0;
        SetupDiGetDeviceInterfaceDetailW(set, &ifd, nullptr, 0, &need, nullptr);
        if (need == 0) continue;
        detailBuf.assign(need, 0);
        auto* detail = reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W*>(detailBuf.data());
        detail->cbSize = sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W);
        if (!SetupDiGetDeviceInterfaceDetailW(set, &ifd, detail, need, nullptr, nullptr)) continue;

        HidInfo info;
        info.path = detail->DevicePath;
        info.iface = parse_iface(info.path);
        uint16_t vid = 0, pid = 0;
        if (parse_ids(info.path, vid, pid) && !vids.empty() &&
            std::find(vids.begin(), vids.end(), vid) == vids.end())
            continue;  // skip foreign vendors without even opening them
        if (!query(info)) continue;
        out.push_back(std::move(info));
    }
    SetupDiDestroyDeviceInfoList(set);
    return out;
}

bool HidDevice::open(const HidInfo& info) {
    close();
    info_ = info;
    h_ = CreateFileW(info.path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                     OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
    if (h_ == INVALID_HANDLE_VALUE)
        h_ = CreateFileW(info.path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING,
                         FILE_FLAG_OVERLAPPED, nullptr);
    if (h_ == INVALID_HANDLE_VALUE) {
        LOGE("hid", "open failed (%lu): %s", GetLastError(), narrow(info.path).c_str());
        return false;
    }
    ev_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    return true;
}

void HidDevice::close() {
    if (h_ != INVALID_HANDLE_VALUE) {
        CancelIoEx(h_, nullptr);
        CloseHandle(h_);
        h_ = INVALID_HANDLE_VALUE;
    }
    if (ev_) {
        CloseHandle(ev_);
        ev_ = nullptr;
    }
}

bool HidDevice::set_feature(const uint8_t* data, size_t len) {
    if (!is_open()) return false;
    std::vector<uint8_t> buf(std::max<size_t>(len, info_.featLen), 0);
    memcpy(buf.data(), data, len);
    return HidD_SetFeature(h_, buf.data(), ULONG(buf.size())) != FALSE;
}

bool HidDevice::write_output(const uint8_t* data, size_t len) {
    if (!is_open()) return false;
    std::vector<uint8_t> buf(std::max<size_t>(len, info_.outLen), 0);
    memcpy(buf.data(), data, len);
    OVERLAPPED ov{};
    ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!ov.hEvent) return false;
    DWORD wrote = 0;
    bool ok = WriteFile(h_, buf.data(), DWORD(buf.size()), &wrote, &ov) != FALSE;
    if (!ok && GetLastError() == ERROR_IO_PENDING) {
        if (WaitForSingleObject(ov.hEvent, 1000) != WAIT_OBJECT_0) CancelIoEx(h_, &ov);
        // Cancellation is asynchronous. Keep the stack OVERLAPPED and buffer alive through completion.
        ok = GetOverlappedResult(h_, &ov, &wrote, TRUE) != FALSE;
    }
    CloseHandle(ov.hEvent);
    return ok;
}

bool HidDevice::get_string(uint8_t index, std::string& out) { return is_open() && indexed_string(h_, index, out); }

int HidDevice::read(uint8_t* buf, uint32_t cap, HANDLE stop, HANDLE wake, HANDLE control) {
    // the event is reset by ReadFile itself when the request is queued
    ov_ = {};
    ov_.hEvent = ev_;
    DWORD got = 0;
    if (!ReadFile(h_, buf, cap, &got, &ov_)) {
        DWORD e = GetLastError();
        if (e != ERROR_IO_PENDING) return -1;
        HANDLE waits[4] = {stop, wake, control, ev_};
        DWORD w = WaitForMultipleObjects(4, waits, FALSE, INFINITE);
        if (w != WAIT_OBJECT_0 + 3) {
            const DWORD error = w == WAIT_FAILED ? GetLastError() : ERROR_SUCCESS;
            CancelIoEx(h_, &ov_);
            const bool completed = GetOverlappedResult(h_, &ov_, &got, TRUE);
            if (w == WAIT_OBJECT_0 + 2) {
                if (completed) return int(got);
                return GetLastError() == ERROR_OPERATION_ABORTED ? -2 : -1;
            }
            if (error) { SetLastError(error); return -1; }
            return 0;
        }
        if (!GetOverlappedResult(h_, &ov_, &got, FALSE)) return -1;
    }
    return int(got);
}

bool hid_get_string(const HidInfo& info, uint8_t index, std::string& out) {
    HANDLE h = CreateFileW(info.path.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    const bool ok = indexed_string(h, index, out);
    CloseHandle(h);
    return ok;
}

bool hid_send_feature(const HidInfo& info, const uint8_t* data, size_t len) {
    HANDLE h = CreateFileW(info.path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    std::vector<uint8_t> buf(std::max<size_t>(len, info.featLen), 0);
    memcpy(buf.data(), data, len);
    bool ok = HidD_SetFeature(h, buf.data(), ULONG(buf.size())) != FALSE;
    CloseHandle(h);
    return ok;
}

} // namespace nib
