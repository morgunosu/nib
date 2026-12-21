// the tablet table: every tablet OpenTabletDriver supports (generated into devices.gen.cpp)
#pragma once
#include <cstddef>
#include <cstdint>

#include "parsers.h"

namespace nib {

struct Bytes {
    const uint8_t* data;
    uint16_t len;
};

struct DevString {
    uint8_t index;        // usb string descriptor index
    const char* pattern;  // regex the string must match (Regex.IsMatch semantics: search)
};

struct Identifier {
    uint16_t vid, pid;
    int16_t inLen, outLen;  // HID report lengths incl. report id, -1 = any
    ParserId parser;
    int8_t iface;           // usb interface number, -1 = any
    const Bytes* feature;   // feature reports sent at start (tablet mode switch)
    uint8_t nFeature;
    const Bytes* output;    // output reports sent at start
    uint8_t nOutput;
    const uint8_t* initStrings;  // string indexes read at start (some tablets switch mode on read)
    uint8_t nInitStrings;
    const DevString* strings;    // must all match for this identifier to apply
    uint8_t nStrings;
};

struct TabletSpec {
    const char* name;
    float widthMm, heightMm, maxX, maxY;
    uint32_t maxPressure;
    uint8_t penButtons, auxButtons;
    uint16_t featureDelayMs;
    const Identifier* ids;
    uint8_t nIds;
    bool verified;  // tested on real hardware with nib
};

extern const TabletSpec kTablets[];
extern const size_t kTabletCount;

} // namespace nib
