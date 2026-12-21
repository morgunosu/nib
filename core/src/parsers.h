// tablet report decoding for every protocol OpenTabletDriver knows, ported from its parsers
// (OpenTabletDriver.Configurations/Parsers, LGPL-3.0-or-later) to allocation-free C++.
//
// one call turns a raw HID report into a unified Report: pen position/pressure/buttons, express keys,
// or "pen left". wherever the reference parser would throw on a short report, parse() returns false.
#pragma once
#include <cstddef>
#include <cstdint>

namespace nib {

enum class ParserId : uint8_t {
    Tablet, SkipByte,
    XpPen, XpPenGen2, XpPenOffsetPressure, XpPenOffsetAux, XpPenDeco03,
    UCLogic, UCLogicTilt, UCLogicV0, UCLogicV1, UCLogicV2,
    Giano, Inspiroy, HuionTilt, KamvasOffset,
    Intuos, WDIntuos, IntuosV1, WDIntuosV1, IntuosV2, WDIntuosV2, IntuosV3, WDIntuosV3,
    IntuosPro, WDIntuosPro, Intuos3, WDIntuos3, Intuos3ExtraAux, Intuos4, WDIntuos4,
    Bamboo, BambooPad, Graphire, CintiqV1, PL, PTU,
    Veikk, VeikkTilt, VeikkV1, VeikkA15,
    XENX, XenceLabs, Genius, GeniusV2, Silvercrest, Lifetec, RobotPen, Fma, Bosto, Acepen, WoodPad,
    Count
};

struct Report {
    bool pen = false;  // carries a pen position (OTD: ITabletReport)
    bool oor = false;  // pen left the tablet (OTD: OutOfRangeReport)
    bool aux = false;  // carries express keys (OTD: IAuxReport)
    float x = 0, y = 0;
    uint32_t pressure = 0;
    uint8_t buttons = 0, nButtons = 0;  // barrel buttons, bit i = button i+1
    bool hasEraser = false, eraser = false;
    bool hasProx = false, inProx = false;
    uint32_t hover = 0;
    uint32_t auxBits = 0;
    uint8_t nAux = 0;
};

// per-device memory some protocols need (OTD keeps it inside the parser object)
struct ParserState {
    uint32_t prevPressure = 0;
    uint8_t prevButtons = 0, prevNButtons = 0;  // intuos v1 rotation reports repeat the last pen state
    bool plOutOfRange = true, plInitialEraser = false;
    uint8_t acepenAux = 0;
};

// false = nothing usable in this report (OTD: a plain DeviceReport, a touch/mouse/wheel-only report, or an exception)
bool parse(ParserId id, const uint8_t* data, size_t len, ParserState& st, Report& out);

const char* parser_name(ParserId id);  // OpenTabletDriver class name, e.g. "IntuosReportParser"
bool parser_by_name(const char* name, ParserId& out);

} // namespace nib
