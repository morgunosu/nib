// Port of OpenTabletDriver's report parsers (OpenTabletDriver.Configurations/Parsers and
// OpenTabletDriver.Plugin/Tablet, LGPL-3.0-or-later). Field layouts are kept 1:1 so the
// differential test can compare every parser against the original on random input.
#include "parsers.h"

#include <cstring>
#include <initializer_list>

namespace nib {
namespace {

// bounds-checked reader: any out-of-range access marks the report unusable,
// where the reference parser would have thrown IndexOutOfRangeException
struct In {
    const uint8_t* p;
    size_t n;
    bool fault = false;

    uint8_t b(size_t i) {
        if (i >= n) { fault = true; return 0; }
        return p[i];
    }
    uint32_t u16(size_t i) {
        if (i + 1 >= n) { fault = true; return 0; }
        return uint32_t(p[i] | (p[i + 1] << 8));
    }
    // Unsafe.ReadUnaligned<ushort>(ref report[i]): .NET only checks i, a byte past the end
    // reads the array's zero padding (VEIKK A50's 8 byte reports end in half a pressure field)
    uint32_t u16u(size_t i) {
        if (i >= n) { fault = true; return 0; }
        return uint32_t(p[i] | ((i + 1 < n ? p[i + 1] : 0) << 8));
    }
    int32_t i16(size_t i) { return int16_t(uint16_t(u16(i))); }
    uint32_t u32(size_t i) {
        if (i + 3 >= n) { fault = true; return 0; }
        return uint32_t(p[i]) | uint32_t(p[i + 1]) << 8 | uint32_t(p[i + 2]) << 16 | uint32_t(p[i + 3]) << 24;
    }
    bool bit(size_t i, int k) {
        const uint8_t v = b(i);
        return k < 8 && ((v >> k) & 1);
    }
};

bool bit(uint8_t v, int k) { return k < 8 && ((v >> k) & 1); }

void pen(Report& o, uint32_t x, uint32_t y, uint32_t p, std::initializer_list<bool> btns) {
    o.pen = true;
    o.x = float(x);
    o.y = float(y);
    o.pressure = p;
    o.buttons = o.nButtons = 0;
    for (bool v : btns) {
        if (v) o.buttons |= uint8_t(1u << o.nButtons);
        o.nButtons++;
    }
}
void eraser(Report& o, bool e) { o.hasEraser = true; o.eraser = e; }
void prox(Report& o, bool inProx, uint32_t hover) { o.hasProx = true; o.inProx = inProx; o.hover = hover; }
void aux(Report& o, std::initializer_list<bool> bits) {
    o.aux = true;
    o.auxBits = o.nAux = 0;
    for (bool v : bits) {
        if (v) o.auxBits |= 1u << o.nAux;
        o.nAux++;
    }
}
bool oor(Report& o) { o.oor = true; return true; }

// ------------------------------------------------------------------------------------------ shared report layouts

// OpenTabletDriver.Plugin TabletReport
bool tabletReport(In& r, Report& o) {
    const uint8_t f = r.b(1);
    pen(o, r.u16u(2), r.u16u(4), r.u16u(6), {bit(f, 1), bit(f, 2), bit(f, 3)});
    return true;
}
// TiltTabletReport: same pen fields, tilt in bytes 10/11
bool tiltTabletReport(In& r, Report& o) {
    (void)r.b(10);
    (void)r.b(11);
    return tabletReport(r, o);
}

bool ucAux(In& r, Report& o) {  // UCLogicAuxReport, 20 keys
    const uint8_t a = r.b(4), b = r.b(5), c = r.b(6);
    aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7),
            bit(b, 0), bit(b, 1), bit(b, 2), bit(b, 3), bit(b, 4), bit(b, 5), bit(b, 6), bit(b, 7),
            bit(c, 0), bit(c, 1), bit(c, 2), bit(c, 3)});
    return true;
}

bool xpAux(In& r, Report& o, size_t idx) {  // XP_PenAuxReport, 20 keys + wheels at byte 7
    const uint8_t a = r.b(idx), b = r.b(idx + 1), c = r.b(idx + 2);
    (void)r.b(7);
    aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7),
            bit(b, 0), bit(b, 1), bit(b, 2), bit(b, 3), bit(b, 4), bit(b, 5), bit(b, 6), bit(b, 7),
            bit(c, 0), bit(c, 1), bit(c, 2), bit(c, 3)});
    return true;
}

// XP_PenTabletReport family: x, y, pressure, eraser bit 3, two barrel buttons, tilt 8/9
bool xpTablet(In& r, Report& o, bool overflow, bool offsetPressure) {
    const uint8_t f = r.b(1);
    uint32_t x = r.u16(2), y = r.u16(4);
    if (overflow) {
        x |= uint32_t(r.b(10)) << 16;
        y |= uint32_t(r.b(11)) << 16;
    }
    uint32_t p = r.u16(6);
    if (offsetPressure) p &= 0x1FFF;
    (void)r.b(8);
    (void)r.b(9);
    pen(o, x, y, p, {bit(f, 1), bit(f, 2)});
    eraser(o, bit(f, 3));
    return true;
}

// ------------------------------------------------------------------------------------------ wacom

bool intuos(In& r, Report& o) {
    if (r.b(0) != 0x02) return false;
    const uint8_t f = r.b(1);
    if (bit(f, 6)) {
        pen(o, r.u16(2), r.u16(4), r.u16(6), {bit(f, 1), bit(f, 2)});
        eraser(o, bit(f, 3));
        prox(o, bit(f, 7), r.b(8));
        return true;
    }
    if (f == 0x80) return oor(o);
    return false;
}

uint32_t v1x(In& r) { return ((uint32_t(r.b(3)) | uint32_t(r.b(2)) << 8) << 1) | ((r.b(9) >> 1) & 1); }
uint32_t v1y(In& r) { return ((uint32_t(r.b(5)) | uint32_t(r.b(4)) << 8) << 1) | (r.b(9) & 1); }

bool v1Tablet(In& r, Report& o, ParserState& s) {
    const uint32_t x = v1x(r), y = v1y(r);
    (void)r.b(8);  // tilt
    const uint8_t f = r.b(1);
    const uint32_t p = (uint32_t(r.b(6)) << 3) | ((r.b(7) & 0xC0u) >> 5) | (f & 1u);
    pen(o, x, y, p, {bit(f, 1), bit(f, 2)});
    prox(o, bit(f, 6), r.b(9));
    s.prevPressure = p;
    s.prevButtons = o.buttons;
    s.prevNButtons = o.nButtons;
    return true;
}

bool v1Rotation(In& r, Report& o, ParserState& s) {
    const uint32_t x = v1x(r), y = v1y(r);
    (void)r.b(6);
    (void)r.b(7);
    const uint8_t f = r.b(1);
    o.pen = true;
    o.x = float(x);
    o.y = float(y);
    o.pressure = s.prevPressure;
    o.buttons = s.prevButtons;
    o.nButtons = s.prevNButtons;
    prox(o, bit(f, 6), r.b(9));
    return true;
}

bool v1Tool(In& r, Report& o, ParserState& s) {  // IntuosV1ReportParser.GetToolReport (+ CintiqV1)
    const uint8_t r0 = r.b(0), f = r.b(1);
    if (r0 == 0x10 && f == 0x20) return false;
    if (f == 0x80) return oor(o);
    if (bit(f, 1) && bit(f, 3)) return v1Rotation(r, o, s);
    if (bit(f, 5)) return v1Tablet(r, o, s);
    return false;  // 0xC2 tool report and anything else
}

bool v1Aux(In& r, Report& o) {
    const uint8_t a = r.b(4);
    aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7)});
    return true;
}

bool intuosV1(In& r, Report& o, ParserState& s) {
    switch (r.b(0)) {
    case 0x02:
    case 0x10: return v1Tool(r, o, s);
    case 0x03: return v1Aux(r, o);
    default: return false;
    }
}

bool intuosPro(In& r, Report& o, ParserState& s) {
    switch (r.b(0)) {
    case 0x02:
    case 0x10: return v1Tool(r, o, s);
    case 0x03: {
        (void)r.b(3);
        const uint8_t a = r.b(4);
        (void)r.b(2);
        aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7)});
        return true;
    }
    default: return false;
    }
}

bool cintiqV1(In& r, Report& o, ParserState& s) {
    switch (r.b(0)) {
    case 0x02:
    case 0x10: return v1Tool(r, o, s);
    case 0x0C: {
        const uint8_t lr = r.b(5), l = r.b(6), rr = r.b(7), rb = r.b(8), t = r.b(9);
        aux(o, {bit(lr, 0), bit(l, 0), bit(l, 1), bit(l, 2), bit(l, 3), bit(l, 4), bit(l, 5), bit(l, 6), bit(l, 7), bit(l, 8),
                bit(rr, 0), bit(rb, 0), bit(rb, 1), bit(rb, 2), bit(rb, 3), bit(rb, 4), bit(rb, 5), bit(rb, 6), bit(rb, 7), bit(rb, 8),
                bit(t, 0), bit(t, 1)});
        return true;
    }
    default: return false;
    }
}

bool intuos3(In& r, Report& o, ParserState& s, bool extraAux) {
    switch (r.b(0)) {
    case 0x02: {
        const uint8_t f = r.b(1);
        if (f == 0xEA || f == 0xAA) return v1Rotation(r, o, s);
        if ((f & 0xF0) == 0xE0 || (f & 0xF0) == 0xA0) return v1Tablet(r, o, s);
        return false;  // puck (mouse) reports, tool report
    }
    case 0x10: return v1Tablet(r, o, s);
    case 0x03: return v1Aux(r, o);
    case 0x0C: {
        const uint8_t a = r.b(5), b = r.b(6);
        if (extraAux)
            aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(b, 0), bit(b, 1), bit(b, 2), bit(b, 3), bit(b, 4)});
        else
            aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(b, 0), bit(b, 1), bit(b, 2), bit(b, 3)});
        return true;
    }
    default: return false;
    }
}

bool intuos4(In& r, Report& o, ParserState& s) {
    switch (r.b(0)) {
    case 0x02: {
        const uint8_t f = r.b(1);
        if (f == 0xEC || f == 0xAC) return false;  // puck
        return intuosV1(r, o, s);
    }
    case 0x10: return intuosV1(r, o, s);
    case 0x0C: {
        (void)r.b(2);
        const uint8_t a = r.b(3);
        (void)r.b(1);
        aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7)});
        return true;
    }
    default: return false;
    }
}

bool intuosV2(In& r, Report& o) {
    switch (r.b(0)) {
    case 0x10: {
        const uint32_t x = r.u16(2) | uint32_t(r.b(4)) << 16, y = r.u16(5) | uint32_t(r.b(7)) << 16;
        (void)r.b(10);
        (void)r.b(11);
        const uint32_t p = r.u16(8);
        const uint8_t f = r.b(1);
        pen(o, x, y, p, {bit(f, 1), bit(f, 2)});
        eraser(o, bit(f, 4));
        prox(o, bit(f, 5), r.b(16));
        (void)r.i16(12);
        return true;
    }
    case 0x1E: {
        const uint32_t x = r.u16(3) | uint32_t(r.b(5)) << 16, y = r.u16(6) | uint32_t(r.b(8)) << 16;
        (void)r.b(11);
        (void)r.b(12);
        const uint32_t p = r.u16(9);
        const uint8_t pb = r.b(2);
        pen(o, x, y, p, {bit(pb, 1), bit(pb, 2), bit(pb, 3)});
        eraser(o, bit(pb, 4));
        prox(o, r.bit(1, 5), r.b(11));
        return true;
    }
    case 0x11: {
        const uint8_t a = r.b(1);
        (void)r.b(3);
        (void)r.b(4);
        aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7)});
        return true;
    }
    default: return false;  // touch (0x21, 0xD2) and everything else
    }
}

bool intuosV3(In& r, Report& o) {
    switch (r.b(0)) {
    case 0x11: {
        const uint8_t a = r.b(1), a2 = r.b(3);
        (void)r.b(4);
        (void)r.b(5);
        aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a2, 0), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7), bit(a2, 1)});
        return true;
    }
    case 0x1E: {
        const uint32_t x = r.u16(3) | uint32_t(r.b(5)) << 16, y = r.u16(6) | uint32_t(r.b(8)) << 16;
        (void)r.i16(11);
        (void)r.i16(13);
        const uint32_t p = r.u16(9);
        const uint8_t pb = r.b(2);
        pen(o, x, y, p, {bit(pb, 1), bit(pb, 2), bit(pb, 3)});
        eraser(o, bit(pb, 5));
        prox(o, bit(pb, 6), r.b(19));
        (void)r.i16(15);
        return true;
    }
    case 0x1F: {
        if (r.b(1) != 0x01) return false;
        const uint32_t x = r.u16(3), y = r.u16(5);
        (void)r.b(9);
        (void)r.b(11);
        const uint32_t p = r.u16(7);
        const uint8_t pb = r.b(2);
        pen(o, x, y, p, {bit(pb, 1), bit(pb, 2)});
        eraser(o, bit(pb, 5));
        prox(o, bit(pb, 6), r.b(13));
        return true;
    }
    default: return false;
    }
}

// Bamboo (CTE/CTH) and Graphire share one layout, only the express-key bits differ
bool bambooLike(In& r, Report& o, bool graphire) {
    if (r.b(0) != 0x02) return false;
    const uint8_t f = r.b(1);
    auto keys = [&](uint8_t k) {
        if (graphire) aux(o, {bit(k, 6), bit(k, 7)});
        else aux(o, {bit(k, 3), bit(k, 4), bit(k, 5), bit(k, 6)});
    };
    if (bit(f, 7) || r.u32(2) != 0 || (r.b(6) | ((r.b(7) & 0x03) << 8)) != 0) {
        if (bit(f, 6)) {  // puck: only its express keys are used
            (void)r.u16(2);
            (void)r.u16(4);
            keys(r.b(7));
            return true;
        }
        const uint32_t x = r.u16(2), y = r.u16(4);
        const uint32_t p = bit(f, 0) ? uint32_t(r.b(6) | ((r.b(7) & 0x03) << 8)) : 0;
        pen(o, x, y, p, {bit(f, 1), bit(f, 2)});
        eraser(o, bit(f, 5));
        keys(r.b(7));
        prox(o, bit(f, 7), 0);
        if (!graphire && r.n > 8) (void)r.b(8);
        return true;
    }
    keys(r.b(7));
    if (!graphire && r.n > 8) (void)r.b(8);
    return true;
}

bool bambooPad(In& r, Report& o) {
    if (r.b(0) != 0x10) return false;
    switch (r.b(1)) {
    case 0x01: {
        const uint32_t x = r.u16(3), y = r.u16(5), p = r.u16(7);
        const uint8_t f = r.b(2);
        pen(o, x, y, p, {bit(f, 1)});
        eraser(o, bit(f, 3));
        return true;
    }
    case 0x06: aux(o, {r.b(23) == 1, r.b(23) == 2}); return true;
    default: return false;
    }
}

bool pl(In& r, Report& o, ParserState& s) {
    const uint8_t f = r.b(1);
    if (!bit(f, 6)) {
        s.plOutOfRange = true;
        return oor(o);
    }
    if (s.plOutOfRange) {
        s.plInitialEraser = bit(r.b(4), 5);
        s.plOutOfRange = false;
    }
    const uint32_t x = ((f & 0x03u) << 14) + (uint32_t(r.b(2)) << 7) + r.b(3);
    const uint8_t b4 = r.b(4);
    const uint32_t y = ((b4 & 0x03u) << 14) + (uint32_t(r.b(5)) << 7) + r.b(6);
    const uint32_t p = uint32_t(((r.b(7) ^ 0x40) << 2) + ((b4 & 0x40) >> 5) + ((b4 & 0x04) >> 2));
    pen(o, x, y, p, {bit(b4, 4), bit(b4, 5) && !s.plInitialEraser});
    eraser(o, bit(b4, 5) && s.plInitialEraser);
    return true;
}

bool ptu(In& r, Report& o) {
    const uint8_t f = r.b(1);
    pen(o, r.u16(2), r.u16(4), r.u16(6), {bit(f, 1), bit(f, 4)});
    eraser(o, bit(f, 2));
    prox(o, bit(f, 5), 0);
    return true;
}

// ------------------------------------------------------------------------------------------ huion / gaomon (uclogic)

bool gianoLike(In& r, Report& o, bool kamvasOffset) {
    const uint8_t f = r.b(1);
    if (f == 0xF1) return false;  // relative wheel
    if (f == 0xF0) {               // keys + wheel
        const uint8_t a = r.b(4);
        (void)r.b(5);
        (void)r.b(6);
        aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7)});
        return true;
    }
    if (bit(f, 5) && bit(f, 6)) return ucAux(r, o);
    uint32_t x, y, p;
    if (kamvasOffset) {
        x = r.u16(2) | ((r.b(4) & 1u) << 16);
        y = r.u16(5);
        p = r.u16(7);
    } else {
        x = r.u16(2) | ((r.b(8) & 1u) << 16);
        y = r.u16(4) | ((r.b(9) & 1u) << 16);
        p = r.u16(6);
    }
    (void)r.b(10);
    (void)r.b(11);
    pen(o, x, y, p, {bit(f, 1), bit(f, 2), bit(f, 3)});
    return true;
}

bool inspiroyAux(In& r, Report& o) {  // 19 keys
    const uint8_t a = r.b(4), b = r.b(5), c = r.b(6);
    aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5), bit(a, 6), bit(a, 7),
            bit(b, 0), bit(b, 1), bit(b, 2), bit(b, 3), bit(b, 5), bit(b, 6), bit(b, 7),
            bit(c, 0), bit(c, 1), bit(c, 2), bit(c, 3)});
    return true;
}

// ------------------------------------------------------------------------------------------ veikk

bool veikkAux(In& r, Report& o) {
    const bool on = r.bit(3, 0);
    const uint8_t a = r.b(4), b = r.b(5);
    aux(o, {bit(a, 0) && on, bit(a, 1) && on, bit(a, 2) && on, bit(a, 3) && on, bit(a, 4) && on, bit(a, 5) && on,
            bit(a, 6) && on, bit(a, 7) && on, bit(b, 0) && on, bit(b, 1) && on, bit(b, 2) && on, bit(b, 3) && on});
    return true;
}

bool veikkTablet(In& r, Report& o, bool tilt) {
    const uint32_t x = r.u16(3) | uint32_t(r.b(5)) << 16, y = r.u16(6) | uint32_t(r.b(8)) << 16;
    if (tilt) {
        (void)r.b(11);
        (void)r.b(12);
    }
    const uint32_t p = r.u16(9);
    const uint8_t f = r.b(2);
    pen(o, x, y, p, {(f & 2) != 0, (f & 4) != 0});
    return true;
}

int veikkV1Key(uint8_t r1, uint8_t id) {
    switch (id) {
    case 0x3E: return 0;
    case 0x0C: return 1;
    case 0x2C: return 2;
    case 0x19: return r1 == 0x00 ? 3 : 5;
    case 0x06: return 4;
    case 0x1D: return 6;
    case 0x16: return 7;
    case 0x2E: return 8;
    case 0x2D: return 9;
    case 0x30: return 10;
    case 0x2F: return 11;
    default: return -1;
    }
}

// ------------------------------------------------------------------------------------------ dispatch

bool dispatch(ParserId id, In& r, Report& o, ParserState& s);

bool sliced(ParserId id, In& r, Report& o, ParserState& s) {  // OTD: base.Parse(data[1..^0])
    if (r.n < 1) {
        r.fault = true;
        return false;
    }
    In sub{r.p + 1, r.n - 1};
    const bool ok = dispatch(id, sub, o, s);
    r.fault |= sub.fault;
    return ok;
}

bool dispatch(ParserId id, In& r, Report& o, ParserState& s) {
    switch (id) {
    case ParserId::Tablet: return tabletReport(r, o);
    case ParserId::SkipByte: return sliced(ParserId::Tablet, r, o, s);

    case ParserId::XpPen:
    case ParserId::XpPenOffsetPressure: {
        const bool offset = id == ParserId::XpPenOffsetPressure;
        const uint8_t f = r.b(1);
        if (f == 0xC0) return oor(o);
        if (f == 0xB4 || f == 0xF2 || f == 0xF8) return false;
        if (bit(f, 4)) return xpAux(r, o, 2);
        if (r.n >= 12) return xpTablet(r, o, true, offset);
        if (r.n >= 10) return xpTablet(r, o, false, offset);
        if (offset) {  // XP_PenPressureOffsetTabletReport: no tilt, full pressure word
            pen(o, r.u16(2), r.u16(4), r.u16(6), {bit(f, 1), bit(f, 2)});
            eraser(o, bit(f, 3));
            return true;
        }
        return tabletReport(r, o);
    }
    case ParserId::XpPenGen2: {
        const uint8_t f = r.b(1);
        if (f == 0xC0) return oor(o);
        if (f == 0xB4 || f == 0xF2 || f == 0xF8) return false;
        if (f == 0xF0) return xpAux(r, o, 2);
        if ((f & 0xF0) == 0xA0) {
            const uint32_t x = r.u16(2) | uint32_t(r.b(10)) << 16, y = r.u16(4) | uint32_t(r.b(11)) << 16;
            const uint32_t p = (r.u16(6) & 0x1FFFu) | ((r.b(13) & 0x01u) << 13);
            (void)r.b(8);
            (void)r.b(9);
            pen(o, x, y, p, {bit(f, 1), bit(f, 2)});
            eraser(o, bit(f, 3));
            return true;
        }
        return false;
    }
    case ParserId::XpPenOffsetAux: {
        const uint8_t f = r.b(1);
        if (f == 0xC0) return oor(o);
        if (bit(f, 5)) return xpAux(r, o, 4);
        if (r.n >= 10) return xpTablet(r, o, false, false);
        return tabletReport(r, o);
    }
    case ParserId::XpPenDeco03: {
        const uint8_t f = r.b(1);
        if (f == 0xC0) return oor(o);
        if (f == 0xF0) {
            const uint8_t a = r.b(2);
            (void)r.b(7);
            aux(o, {bit(a, 0), bit(a, 1), bit(a, 2), bit(a, 3), bit(a, 4), bit(a, 5)});
            return true;
        }
        if (r.n >= 12) return xpTablet(r, o, true, false);
        if (r.n >= 10) return xpTablet(r, o, false, false);
        return tabletReport(r, o);
    }
    case ParserId::XenceLabs: {
        const uint8_t f = r.b(1);
        if ((f & 0xF0) == 0xF0) return xpAux(r, o, 2);
        if (bit(f, 5)) {
            pen(o, r.u16u(2), r.u16u(4), r.u16u(6), {bit(f, 1), bit(f, 2), bit(f, 3)});
            eraser(o, bit(f, 6));
            (void)r.b(8);
            (void)r.b(9);
            return true;
        }
        return false;
    }

    case ParserId::UCLogic: {
        const uint8_t f = r.b(1);
        if (f == 0xC0) return oor(o);
        if (bit(f, 6)) return ucAux(r, o);
        return tabletReport(r, o);
    }
    case ParserId::UCLogicTilt: return r.bit(1, 6) ? ucAux(r, o) : tiltTabletReport(r, o);
    case ParserId::UCLogicV0: {
        const uint8_t f = r.b(1);
        if (f == 0xC0) return oor(o);
        if (f == 0xE0 && r.b(3) == 0x01) return ucAux(r, o);
        if (f == 0xE0 && r.b(3) == 0x10) return false;  // wheel
        return tabletReport(r, o);
    }
    case ParserId::UCLogicV1: {
        const uint8_t f = r.b(1);
        if (f == 0xE0 && r.b(3) == 0x01) return ucAux(r, o);
        if (f == 0xE0 && r.b(3) == 0x10) return false;
        if (bit(f, 6)) return tabletReport(r, o);
        return oor(o);
    }
    case ParserId::UCLogicV2: {
        const uint8_t f = r.b(1);
        if (f == 0xE0) return ucAux(r, o);
        if (f == 0xF0) return false;
        return tiltTabletReport(r, o);
    }
    case ParserId::Giano: return gianoLike(r, o, false);
    case ParserId::KamvasOffset: return gianoLike(r, o, true);
    case ParserId::HuionTilt: {
        const uint8_t f = r.b(1);
        if (f == 0xE0) return inspiroyAux(r, o);
        if (f == 0xF0) return false;
        return tiltTabletReport(r, o);
    }
    case ParserId::Inspiroy: {
        const uint8_t f = r.b(1);
        if (f == 0xE0 || f == 0xE3) return ucAux(r, o);
        if (f == 0xF1) return false;
        if (f == 0x00) return oor(o);
        if (bit(f, 7)) return tiltTabletReport(r, o);
        return false;
    }
    case ParserId::Bosto: {
        const uint8_t r0 = r.b(0);
        if (r0 == 0x01 && r.bit(1, 4)) {
            const uint8_t f = r.b(1);
            pen(o, r.u16(2), r.u16(4), r.u16(6), {bit(f, 5), bit(f, 1)});
            return true;
        }
        if (r0 == 0x04) return ucAux(r, o);
        return oor(o);
    }

    case ParserId::Intuos: return intuos(r, o);
    case ParserId::WDIntuos: return sliced(ParserId::Intuos, r, o, s);
    case ParserId::IntuosV1: return intuosV1(r, o, s);
    case ParserId::WDIntuosV1: return sliced(ParserId::IntuosV1, r, o, s);
    case ParserId::IntuosV2: return intuosV2(r, o);
    case ParserId::WDIntuosV2: return sliced(ParserId::IntuosV2, r, o, s);
    case ParserId::IntuosV3: return intuosV3(r, o);
    case ParserId::WDIntuosV3: return sliced(ParserId::IntuosV3, r, o, s);
    case ParserId::IntuosPro: return intuosPro(r, o, s);
    case ParserId::WDIntuosPro: return sliced(ParserId::IntuosPro, r, o, s);
    case ParserId::Intuos3: return intuos3(r, o, s, false);
    case ParserId::WDIntuos3: return sliced(ParserId::Intuos3, r, o, s);
    case ParserId::Intuos3ExtraAux: return intuos3(r, o, s, true);
    case ParserId::Intuos4: return intuos4(r, o, s);
    case ParserId::WDIntuos4: return sliced(ParserId::Intuos4, r, o, s);
    case ParserId::Bamboo: return bambooLike(r, o, false);
    case ParserId::Graphire: return bambooLike(r, o, true);
    case ParserId::BambooPad: return bambooPad(r, o);
    case ParserId::CintiqV1: return cintiqV1(r, o, s);
    case ParserId::PL: return pl(r, o, s);
    case ParserId::PTU: return ptu(r, o);

    case ParserId::Veikk: {
        if (r.b(1) == 0x43) return false;  // touchpad
        const uint8_t f = r.b(2);
        if (bit(f, 5)) return veikkTablet(r, o, false);
        if (f == 1) return veikkAux(r, o);
        return false;  // wheel (3) and others
    }
    case ParserId::VeikkTilt: {
        const uint8_t r1 = r.b(1);
        if (r1 == 0x41) {
            if (r.b(2) == 0xC0) return oor(o);
            return veikkTablet(r, o, true);
        }
        if (r1 == 0x42) {
            if (r.b(2) == 0x03) return false;
            return veikkAux(r, o);
        }
        return false;
    }
    case ParserId::VeikkV1: {
        if (r.b(0) == 0x03) {
            uint32_t bits = 0;
            const uint8_t r1 = r.b(1);
            for (size_t i = 2; i < r.n; i++) {
                const int k = veikkV1Key(r1, r.b(i));
                if (k >= 0) bits |= 1u << k;
            }
            o.aux = true;
            o.auxBits = bits;
            o.nAux = 12;
            return true;
        }
        const uint8_t r1 = r.b(1), r2 = r.b(2);
        if (r1 == 0x41 && (r2 & 0xF0) == 0xA0) return sliced(ParserId::Tablet, r, o, s);
        if (r1 == 0x41 && r2 == 0xC0) return oor(o);
        return false;
    }
    case ParserId::VeikkA15: {
        if (r.b(1) == 0x43) return false;
        const uint8_t f = r.b(2);
        if (bit(f, 5)) {
            pen(o, r.u16(3), r.u16(5), r.u16(7), {(f & 2) != 0, (f & 4) != 0});
            return true;
        }
        if (f == 1) return veikkAux(r, o);
        return false;
    }

    case ParserId::XENX: {
        switch (r.b(0)) {
        case 0x01: {
            const uint8_t f = r.b(1);
            if (f == 0) return oor(o);
            pen(o, r.u16(2), r.u16(4), r.u16(6), {bit(f, 1), bit(f, 2)});
            eraser(o, bit(f, 6));
            return true;
        }
        case 0x02:
            aux(o, {r.b(2) != 0, r.b(3) != 0, r.b(4) != 0, r.b(5) != 0, r.b(6) != 0, r.b(7) != 0, r.b(8) != 0,
                    r.b(9) != 0, r.b(10) != 0, r.b(11) != 0});
            return true;
        default: return false;
        }
    }
    case ParserId::Genius: return r.b(0) == 0x10 ? tabletReport(r, o) : false;
    case ParserId::GeniusV2:
    case ParserId::Silvercrest: {
        const uint8_t r0 = r.b(0);
        if (r0 == 0x02) {  // GeniusTabletReport
            const uint8_t f = r.b(5);
            const uint32_t x = r.u16(1), y = r.u16(3);
            const uint32_t p = bit(f, 2) ? r.u16(6) : 0;
            pen(o, x, y, p, {bit(f, 3), bit(f, 4)});
            return true;
        }
        if (id == ParserId::GeniusV2 && r0 == 0x05) {  // button strip: one key at a time
            const int idx = (int(r.b(3)) - 1) / 2;
            if (idx < 0 || idx >= 12) {
                r.fault = true;
                return false;
            }
            o.aux = true;
            o.auxBits = 1u << idx;
            o.nAux = 12;
            return true;
        }
        if (id == ParserId::Silvercrest && r0 == 0x0A) {
            const uint8_t f = r.b(1);
            (void)r.b(2);
            (void)r.b(3);
            aux(o, {bit(f, 2), bit(f, 3), bit(f, 4)});
            return true;
        }
        return false;
    }
    case ParserId::Lifetec: {
        if (r.n < 8 || r.b(0) != 0x02) return false;
        const uint8_t f = r.b(5);
        pen(o, r.u16(1), r.u16(3), r.u16(6), {bit(f, 3), bit(f, 4)});
        return true;
    }
    case ParserId::RobotPen: {
        if (r.b(1) != 0x42) return oor(o);
        pen(o, r.u16(6), r.u16(8), r.u16(10), {r.bit(11, 1)});
        return true;
    }
    case ParserId::Fma: {
        if (r.n < 12 || r.b(0) != 0x01) return false;
        const uint8_t f = r.b(1);
        if (!bit(f, 5)) return oor(o);
        pen(o, r.u16(2), r.u16(4), r.u16(6), {bit(f, 1), bit(f, 2)});
        (void)r.i16(8);
        (void)r.i16(10);
        eraser(o, bit(f, 3));
        return true;
    }
    case ParserId::Acepen: {
        const uint8_t r1 = r.b(1);
        if (r1 == 0x41) {
            const uint8_t f = r.b(2);
            if ((f & 0xF0) != 0xA0) return false;
            pen(o, r.u16(3), r.u16(5), r.u16(7), {bit(f, 1), bit(f, 2)});
            (void)r.b(9);
            (void)r.b(10);
            return true;
        }
        if (r1 == 0x42) {
            const uint8_t v = r.b(4);
            int log2 = 0;
            for (uint8_t t = v; t > 1; t >>= 1) log2++;
            if (r.bit(3, 0)) s.acepenAux = uint8_t(s.acepenAux | (1u << log2));
            else s.acepenAux = uint8_t(s.acepenAux & ~(1u << log2));
            o.aux = true;
            o.auxBits = s.acepenAux;
            o.nAux = 8;
            return true;
        }
        return false;
    }
    case ParserId::WoodPad: {
        const uint8_t f = r.b(9);
        if ((f & 0x03) != 0x03) return false;
        const uint32_t x = r.u16(1), y = r.u16(5);
        const uint32_t p = bit(f, 2) ? r.u16(10) : 0;
        (void)r.b(12);
        (void)r.b(13);
        pen(o, x, y, p, {bit(f, 3), bit(f, 4)});
        return true;
    }
    case ParserId::Count: break;
    }
    return false;
}

struct Name {
    const char* name;
    ParserId id;
};
const Name kNames[] = {
    {"TabletReportParser", ParserId::Tablet}, {"SkipByteTabletReportParser", ParserId::SkipByte},
    {"XP_PenReportParser", ParserId::XpPen}, {"XP_PenGen2ReportParser", ParserId::XpPenGen2},
    {"XP_PenOffsetPressureReportParser", ParserId::XpPenOffsetPressure},
    {"XP_PenOffsetAuxReportParser", ParserId::XpPenOffsetAux}, {"XP_PenDeco03ReportParser", ParserId::XpPenDeco03},
    {"UCLogicReportParser", ParserId::UCLogic}, {"UCLogicTiltReportParser", ParserId::UCLogicTilt},
    {"UCLogicV0ReportParser", ParserId::UCLogicV0}, {"UCLogicV1ReportParser", ParserId::UCLogicV1},
    {"UCLogicV2ReportParser", ParserId::UCLogicV2}, {"GianoReportParser", ParserId::Giano},
    {"InspiroyReportParser", ParserId::Inspiroy}, {"HuionTiltReportParser", ParserId::HuionTilt},
    {"KamvasOffsetReportParser", ParserId::KamvasOffset}, {"IntuosReportParser", ParserId::Intuos},
    {"WacomDriverIntuosReportParser", ParserId::WDIntuos}, {"IntuosV1ReportParser", ParserId::IntuosV1},
    {"WacomDriverIntuosV1ReportParser", ParserId::WDIntuosV1}, {"IntuosV2ReportParser", ParserId::IntuosV2},
    {"WacomDriverIntuosV2ReportParser", ParserId::WDIntuosV2}, {"IntuosV3ReportParser", ParserId::IntuosV3},
    {"WacomDriverIntuosV3ReportParser", ParserId::WDIntuosV3}, {"IntuosProReportParser", ParserId::IntuosPro},
    {"WacomDriverIntuosProReportParser", ParserId::WDIntuosPro}, {"Intuos3ReportParser", ParserId::Intuos3},
    {"WacomDriverIntuos3ReportParser", ParserId::WDIntuos3}, {"Intuos3ExtraAuxReportParser", ParserId::Intuos3ExtraAux},
    {"Intuos4ReportParser", ParserId::Intuos4}, {"WacomDriverIntuos4ReportParser", ParserId::WDIntuos4},
    {"BambooReportParser", ParserId::Bamboo}, {"BambooPadReportParser", ParserId::BambooPad},
    {"GraphireReportParser", ParserId::Graphire}, {"CintiqV1ReportParser", ParserId::CintiqV1},
    {"PLReportParser", ParserId::PL}, {"PTUReportParser", ParserId::PTU},
    {"VeikkReportParser", ParserId::Veikk}, {"VeikkTiltReportParser", ParserId::VeikkTilt},
    {"VeikkV1ReportParser", ParserId::VeikkV1}, {"VeikkA15ReportParser", ParserId::VeikkA15},
    {"XENXReportParser", ParserId::XENX}, {"XenceLabsReportParser", ParserId::XenceLabs},
    {"GeniusReportParser", ParserId::Genius}, {"GeniusReportParserV2", ParserId::GeniusV2},
    {"SilvercrestReportParser", ParserId::Silvercrest}, {"LifetecReportParser", ParserId::Lifetec},
    {"RobotPenReportParser", ParserId::RobotPen}, {"FmaReportParser", ParserId::Fma},
    {"BostoReportParser", ParserId::Bosto}, {"AcepenReportParser", ParserId::Acepen},
    {"WoodPadReportParser", ParserId::WoodPad},
};

} // namespace

bool parse(ParserId id, const uint8_t* data, size_t len, ParserState& st, Report& out) {
    out = Report{};
    ParserState ns = st;
    In r{data, len};
    const bool ok = dispatch(id, r, out, ns);
    if (r.fault || !ok) {
        out = Report{};
        return false;
    }
    st = ns;
    return out.pen || out.aux || out.oor;
}

const char* parser_name(ParserId id) {
    for (const auto& n : kNames)
        if (n.id == id) return n.name;
    return "?";
}

bool parser_by_name(const char* name, ParserId& out) {
    for (const auto& n : kNames)
        if (!strcmp(n.name, name)) {
            out = n.id;
            return true;
        }
    return false;
}

} // namespace nib
