// raw win32 HID: SetupAPI enumeration + overlapped ReadFile. no third-party HID library.
#pragma once
#include "common.h"

namespace nib {

struct HidInfo {
    std::wstring path;
    uint16_t vid = 0, pid = 0;
    uint16_t inLen = 0, outLen = 0, featLen = 0;  // HIDP_CAPS byte lengths, incl. report id
    uint16_t usagePage = 0, usage = 0;
    int iface = -1;  // usb interface number from the path (&mi_XX), -1 if none
    std::string product;
};

// all present HID interfaces whose vendor id is in `vids` (empty = all)
std::vector<HidInfo> hid_enumerate(const std::vector<uint16_t>& vids);
GUID hid_class_guid();

class HidDevice {
public:
    HidDevice() = default;
    HidDevice(const HidDevice&) = delete;
    HidDevice& operator=(const HidDevice&) = delete;
    ~HidDevice() { close(); }

    bool open(const HidInfo& info);
    void close();
    bool is_open() const { return h_ != INVALID_HANDLE_VALUE; }
    const HidInfo& info() const { return info_; }

    // pads to the device's feature / output report length, as HidD_SetFeature / WriteFile require
    bool set_feature(const uint8_t* data, size_t len);
    bool write_output(const uint8_t* data, size_t len);
    bool get_string(uint8_t index, std::string& out);

    // blocks until a report arrives. returns byte count, 0 if `stop` or `wake` was signalled, -1 on error/unplug, -2 for control.
    int read(uint8_t* buf, uint32_t cap, HANDLE stop, HANDLE wake, HANDLE control);

private:
    HANDLE h_ = INVALID_HANDLE_VALUE;
    HANDLE ev_ = nullptr;
    OVERLAPPED ov_{};
    HidInfo info_;
};

// one-shot helpers: open an interface just long enough to send a feature report / read a string
bool hid_send_feature(const HidInfo& info, const uint8_t* data, size_t len);
bool hid_get_string(const HidInfo& info, uint8_t index, std::string& out);

} // namespace nib
