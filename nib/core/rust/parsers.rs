// SPDX-License-Identifier: LGPL-3.0-or-later
// Report layouts ported from OpenTabletDriver.Configurations. State advances only
// on a complete packet, including for PL and Intuos rotation reports.
#![allow(non_snake_case, unused_parens, clippy::needless_return)]
use std::cell::Cell;
#[derive(Clone, Copy, Default, Debug)]
pub struct Report {
    pub pen: bool,
    pub oor: bool,
    pub aux: bool,
    pub x: u32,
    pub y: u32,
    pub pressure: u32,
    pub buttons: u32,
    pub nButtons: u32,
    pub hasEraser: bool,
    pub eraser: bool,
    pub hasProx: bool,
    pub inProx: bool,
    pub hover: u32,
    pub auxBits: u32,
    pub nAux: u32,
}
#[derive(Clone, Copy, Default)]
pub struct State {
    prevPressure: u32,
    prevButtons: u32,
    prevNButtons: u32,
    plInside: bool,
    plInitialEraser: bool,
    acepenAux: u32,
}
struct In<'a> {
    data: &'a [u8],
    fault: Cell<bool>,
}
impl In<'_> {
    fn b(&self, i: usize) -> u32 {
        match self.data.get(i) {
            Some(b) => *b as u32,
            None => {
                self.fault.set(true);
                0
            }
        }
    }
    fn u16(&self, i: usize) -> u32 {
        self.b(i) | (self.b(i + 1) << 8)
    }
    // OTD's unaligned ushort read accepts a final single byte.
    fn u16u(&self, i: usize) -> u32 {
        self.b(i) | ((*self.data.get(i + 1).unwrap_or(&0) as u32) << 8)
    }
    fn u32(&self, i: usize) -> u32 {
        self.u16(i) | (self.u16(i + 2) << 16)
    }
    fn bit(&self, i: usize, k: u32) -> bool {
        bit(self.b(i), k)
    }
}
fn bit(v: u32, k: u32) -> bool {
    k < 8 && v & (1 << k) != 0
}
fn mask(bits: &[bool]) -> u32 {
    bits.iter().rev().fold(0, |m, &b| m << 1 | b as u32)
}
fn pen(o: &mut Report, x: u32, y: u32, p: u32, b: &[bool]) {
    o.pen = true;
    o.x = x;
    o.y = y;
    o.pressure = p;
    o.buttons = mask(b);
    o.nButtons = b.len() as u32
}
fn aux(o: &mut Report, b: &[bool]) {
    o.aux = true;
    o.auxBits = mask(b);
    o.nAux = b.len() as u32
}
fn oor(o: &mut Report) -> bool {
    o.oor = true;
    true
}
fn eraser(o: &mut Report, v: bool) {
    o.hasEraser = true;
    o.eraser = v
}
fn prox(o: &mut Report, v: bool, h: u32) {
    o.hasProx = true;
    o.inProx = v;
    o.hover = h
}
impl State {
    pub fn parse(&mut self, id: ParserId, data: &[u8]) -> Report {
        let mut tmp = *self;
        let mut o = Report::default();
        let r = In {
            data,
            fault: Cell::new(false),
        };
        if dispatch(id, &r, &mut o, &mut tmp) && !r.fault.get() {
            *self = tmp;
            o
        } else {
            Report::default()
        }
    }
}
fn sliced(id: ParserId, r: &In, o: &mut Report, s: &mut State) -> bool {
    let Some(data) = r.data.get(1..) else {
        return false;
    };
    let sub = In {
        data,
        fault: Cell::new(false),
    };
    dispatch(id, &sub, o, s) && !sub.fault.get()
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ParserId {
    Tablet,
    SkipByte,
    XpPen,
    XpPenGen2,
    XpPenOffsetPressure,
    XpPenOffsetAux,
    XpPenDeco03,
    UCLogic,
    UCLogicTilt,
    UCLogicV0,
    UCLogicV1,
    UCLogicV2,
    Giano,
    Inspiroy,
    HuionTilt,
    KamvasOffset,
    Intuos,
    WDIntuos,
    IntuosV1,
    WDIntuosV1,
    IntuosV2,
    WDIntuosV2,
    IntuosV3,
    WDIntuosV3,
    IntuosPro,
    WDIntuosPro,
    Intuos3,
    WDIntuos3,
    Intuos3ExtraAux,
    Intuos4,
    WDIntuos4,
    Bamboo,
    BambooPad,
    Graphire,
    CintiqV1,
    PL,
    PTU,
    Veikk,
    VeikkTilt,
    VeikkV1,
    VeikkA15,
    XENX,
    XenceLabs,
    Genius,
    GeniusV2,
    Silvercrest,
    Lifetec,
    RobotPen,
    Fma,
    Bosto,
    Acepen,
    WoodPad,
}
impl ParserId {
    pub fn name(self) -> &'static str {
        match self {
            Self::Tablet => "TabletReportParser",
            Self::SkipByte => "SkipByteTabletReportParser",
            Self::XpPen => "XP_PenReportParser",
            Self::XpPenGen2 => "XP_PenGen2ReportParser",
            Self::XpPenOffsetPressure => "XP_PenOffsetPressureReportParser",
            Self::XpPenOffsetAux => "XP_PenOffsetAuxReportParser",
            Self::XpPenDeco03 => "XP_PenDeco03ReportParser",
            Self::UCLogic => "UCLogicReportParser",
            Self::UCLogicTilt => "UCLogicTiltReportParser",
            Self::UCLogicV0 => "UCLogicV0ReportParser",
            Self::UCLogicV1 => "UCLogicV1ReportParser",
            Self::UCLogicV2 => "UCLogicV2ReportParser",
            Self::Giano => "GianoReportParser",
            Self::Inspiroy => "InspiroyReportParser",
            Self::HuionTilt => "HuionTiltReportParser",
            Self::KamvasOffset => "KamvasOffsetReportParser",
            Self::Intuos => "IntuosReportParser",
            Self::WDIntuos => "WacomDriverIntuosReportParser",
            Self::IntuosV1 => "IntuosV1ReportParser",
            Self::WDIntuosV1 => "WacomDriverIntuosV1ReportParser",
            Self::IntuosV2 => "IntuosV2ReportParser",
            Self::WDIntuosV2 => "WacomDriverIntuosV2ReportParser",
            Self::IntuosV3 => "IntuosV3ReportParser",
            Self::WDIntuosV3 => "WacomDriverIntuosV3ReportParser",
            Self::IntuosPro => "IntuosProReportParser",
            Self::WDIntuosPro => "WacomDriverIntuosProReportParser",
            Self::Intuos3 => "Intuos3ReportParser",
            Self::WDIntuos3 => "WacomDriverIntuos3ReportParser",
            Self::Intuos3ExtraAux => "Intuos3ExtraAuxReportParser",
            Self::Intuos4 => "Intuos4ReportParser",
            Self::WDIntuos4 => "WacomDriverIntuos4ReportParser",
            Self::Bamboo => "BambooReportParser",
            Self::BambooPad => "BambooPadReportParser",
            Self::Graphire => "GraphireReportParser",
            Self::CintiqV1 => "CintiqV1ReportParser",
            Self::PL => "PLReportParser",
            Self::PTU => "PTUReportParser",
            Self::Veikk => "VeikkReportParser",
            Self::VeikkTilt => "VeikkTiltReportParser",
            Self::VeikkV1 => "VeikkV1ReportParser",
            Self::VeikkA15 => "VeikkA15ReportParser",
            Self::XENX => "XENXReportParser",
            Self::XenceLabs => "XenceLabsReportParser",
            Self::Genius => "GeniusReportParser",
            Self::GeniusV2 => "GeniusReportParserV2",
            Self::Silvercrest => "SilvercrestReportParser",
            Self::Lifetec => "LifetecReportParser",
            Self::RobotPen => "RobotPenReportParser",
            Self::Fma => "FmaReportParser",
            Self::Bosto => "BostoReportParser",
            Self::Acepen => "AcepenReportParser",
            Self::WoodPad => "WoodPadReportParser",
        }
    }
    pub fn lookup(s: &str) -> Option<Self> {
        Some(match s {
            "TabletReportParser" => Self::Tablet,
            "SkipByteTabletReportParser" => Self::SkipByte,
            "XP_PenReportParser" => Self::XpPen,
            "XP_PenGen2ReportParser" => Self::XpPenGen2,
            "XP_PenOffsetPressureReportParser" => Self::XpPenOffsetPressure,
            "XP_PenOffsetAuxReportParser" => Self::XpPenOffsetAux,
            "XP_PenDeco03ReportParser" => Self::XpPenDeco03,
            "UCLogicReportParser" => Self::UCLogic,
            "UCLogicTiltReportParser" => Self::UCLogicTilt,
            "UCLogicV0ReportParser" => Self::UCLogicV0,
            "UCLogicV1ReportParser" => Self::UCLogicV1,
            "UCLogicV2ReportParser" => Self::UCLogicV2,
            "GianoReportParser" => Self::Giano,
            "InspiroyReportParser" => Self::Inspiroy,
            "HuionTiltReportParser" => Self::HuionTilt,
            "KamvasOffsetReportParser" => Self::KamvasOffset,
            "IntuosReportParser" => Self::Intuos,
            "WacomDriverIntuosReportParser" => Self::WDIntuos,
            "IntuosV1ReportParser" => Self::IntuosV1,
            "WacomDriverIntuosV1ReportParser" => Self::WDIntuosV1,
            "IntuosV2ReportParser" => Self::IntuosV2,
            "WacomDriverIntuosV2ReportParser" => Self::WDIntuosV2,
            "IntuosV3ReportParser" => Self::IntuosV3,
            "WacomDriverIntuosV3ReportParser" => Self::WDIntuosV3,
            "IntuosProReportParser" => Self::IntuosPro,
            "WacomDriverIntuosProReportParser" => Self::WDIntuosPro,
            "Intuos3ReportParser" => Self::Intuos3,
            "WacomDriverIntuos3ReportParser" => Self::WDIntuos3,
            "Intuos3ExtraAuxReportParser" => Self::Intuos3ExtraAux,
            "Intuos4ReportParser" => Self::Intuos4,
            "WacomDriverIntuos4ReportParser" => Self::WDIntuos4,
            "BambooReportParser" => Self::Bamboo,
            "BambooPadReportParser" => Self::BambooPad,
            "GraphireReportParser" => Self::Graphire,
            "CintiqV1ReportParser" => Self::CintiqV1,
            "PLReportParser" => Self::PL,
            "PTUReportParser" => Self::PTU,
            "VeikkReportParser" => Self::Veikk,
            "VeikkTiltReportParser" => Self::VeikkTilt,
            "VeikkV1ReportParser" => Self::VeikkV1,
            "VeikkA15ReportParser" => Self::VeikkA15,
            "XENXReportParser" => Self::XENX,
            "XenceLabsReportParser" => Self::XenceLabs,
            "GeniusReportParser" => Self::Genius,
            "GeniusReportParserV2" => Self::GeniusV2,
            "SilvercrestReportParser" => Self::Silvercrest,
            "LifetecReportParser" => Self::Lifetec,
            "RobotPenReportParser" => Self::RobotPen,
            "FmaReportParser" => Self::Fma,
            "BostoReportParser" => Self::Bosto,
            "AcepenReportParser" => Self::Acepen,
            "WoodPadReportParser" => Self::WoodPad,
            _ => return None,
        })
    }
}
fn tabletReport(r: &In, o: &mut Report) -> bool {
    let f = r.b(1);
    pen(
        o,
        r.u16u(2),
        r.u16u(4),
        r.u16u(6),
        &[bit(f, 1), bit(f, 2), bit(f, 3)],
    );
    return true;
}

fn tiltTabletReport(r: &In, o: &mut Report) -> bool {
    r.b(10);
    r.b(11);
    return tabletReport(r, o);
}

fn ucAux(r: &In, o: &mut Report) -> bool {
    let a = r.b(4);
    let b = r.b(5);
    let c = r.b(6);
    aux(
        o,
        &[
            bit(a, 0),
            bit(a, 1),
            bit(a, 2),
            bit(a, 3),
            bit(a, 4),
            bit(a, 5),
            bit(a, 6),
            bit(a, 7),
            bit(b, 0),
            bit(b, 1),
            bit(b, 2),
            bit(b, 3),
            bit(b, 4),
            bit(b, 5),
            bit(b, 6),
            bit(b, 7),
            bit(c, 0),
            bit(c, 1),
            bit(c, 2),
            bit(c, 3),
        ],
    );
    return true;
}

fn xpAux(r: &In, o: &mut Report, idx: usize) -> bool {
    let a = r.b(idx);
    let b = r.b(idx + 1);
    let c = r.b(idx + 2);
    r.b(7);
    aux(
        o,
        &[
            bit(a, 0),
            bit(a, 1),
            bit(a, 2),
            bit(a, 3),
            bit(a, 4),
            bit(a, 5),
            bit(a, 6),
            bit(a, 7),
            bit(b, 0),
            bit(b, 1),
            bit(b, 2),
            bit(b, 3),
            bit(b, 4),
            bit(b, 5),
            bit(b, 6),
            bit(b, 7),
            bit(c, 0),
            bit(c, 1),
            bit(c, 2),
            bit(c, 3),
        ],
    );
    return true;
}

fn xpTablet(r: &In, o: &mut Report, overflow: bool, offsetPressure: bool) -> bool {
    let f = r.b(1);
    let mut x = r.u16(2);
    let mut y = r.u16(4);
    if (overflow) {
        x |= (r.b(10)) << 16;
        y |= (r.b(11)) << 16;
    }
    let mut p = r.u16(6);
    if offsetPressure {
        p &= 0x1FFF;
    }
    r.b(8);
    r.b(9);
    pen(o, x, y, p, &[bit(f, 1), bit(f, 2)]);
    eraser(o, bit(f, 3));
    return true;
}

fn intuos(r: &In, o: &mut Report) -> bool {
    if r.b(0) != 0x02 {
        return false;
    }
    let f = r.b(1);
    if (bit(f, 6)) {
        pen(o, r.u16(2), r.u16(4), r.u16(6), &[bit(f, 1), bit(f, 2)]);
        eraser(o, bit(f, 3));
        prox(o, bit(f, 7), r.b(8));
        return true;
    }
    if f == 0x80 {
        return oor(o);
    }
    return false;
}

fn v1x(r: &In) -> u32 {
    return (((r.b(3)) | (r.b(2)) << 8) << 1) | ((r.b(9) >> 1) & 1);
}
fn v1y(r: &In) -> u32 {
    return (((r.b(5)) | (r.b(4)) << 8) << 1) | (r.b(9) & 1);
}

fn v1Tablet(r: &In, o: &mut Report, s: &mut State) -> bool {
    let x = v1x(r);
    let y = v1y(r);
    r.b(8);
    let f = r.b(1);
    let p = ((r.b(6)) << 3) | ((r.b(7) & 0xC0) >> 5) | (f & 1);
    pen(o, x, y, p, &[bit(f, 1), bit(f, 2)]);
    prox(o, bit(f, 6), r.b(9));
    s.prevPressure = p;
    s.prevButtons = o.buttons;
    s.prevNButtons = o.nButtons;
    return true;
}

fn v1Rotation(r: &In, o: &mut Report, s: &mut State) -> bool {
    let x = v1x(r);
    let y = v1y(r);
    r.b(6);
    r.b(7);
    let f = r.b(1);
    o.pen = true;
    o.x = (x);
    o.y = (y);
    o.pressure = s.prevPressure;
    o.buttons = s.prevButtons;
    o.nButtons = s.prevNButtons;
    prox(o, bit(f, 6), r.b(9));
    return true;
}

fn v1Tool(r: &In, o: &mut Report, s: &mut State) -> bool {
    let r0 = r.b(0);
    let f = r.b(1);
    if r0 == 0x10 && f == 0x20 {
        return false;
    }
    if f == 0x80 {
        return oor(o);
    }
    if bit(f, 1) && bit(f, 3) {
        return v1Rotation(r, o, s);
    }
    if bit(f, 5) {
        return v1Tablet(r, o, s);
    }
    return false;
}

fn v1Aux(r: &In, o: &mut Report) -> bool {
    let a = r.b(4);
    aux(
        o,
        &[
            bit(a, 0),
            bit(a, 1),
            bit(a, 2),
            bit(a, 3),
            bit(a, 4),
            bit(a, 5),
            bit(a, 6),
            bit(a, 7),
        ],
    );
    return true;
}

fn intuosV1(r: &In, o: &mut Report, s: &mut State) -> bool {
    match r.b(0) {
        0x02 | 0x10 => return v1Tool(r, o, s),
        0x03 => return v1Aux(r, o),
        _ => return false,
    }
}

fn intuosPro(r: &In, o: &mut Report, s: &mut State) -> bool {
    match r.b(0) {
        0x02 | 0x10 => return v1Tool(r, o, s),
        0x03 => {
            r.b(3);
            let a = r.b(4);
            r.b(2);
            aux(
                o,
                &[
                    bit(a, 0),
                    bit(a, 1),
                    bit(a, 2),
                    bit(a, 3),
                    bit(a, 4),
                    bit(a, 5),
                    bit(a, 6),
                    bit(a, 7),
                ],
            );
            return true;
        }
        _ => return false,
    }
}

fn cintiqV1(r: &In, o: &mut Report, s: &mut State) -> bool {
    match r.b(0) {
        0x02 | 0x10 => return v1Tool(r, o, s),
        0x0C => {
            let lr = r.b(5);
            let l = r.b(6);
            let rr = r.b(7);
            let rb = r.b(8);
            let t = r.b(9);
            aux(
                o,
                &[
                    bit(lr, 0),
                    bit(l, 0),
                    bit(l, 1),
                    bit(l, 2),
                    bit(l, 3),
                    bit(l, 4),
                    bit(l, 5),
                    bit(l, 6),
                    bit(l, 7),
                    bit(l, 8),
                    bit(rr, 0),
                    bit(rb, 0),
                    bit(rb, 1),
                    bit(rb, 2),
                    bit(rb, 3),
                    bit(rb, 4),
                    bit(rb, 5),
                    bit(rb, 6),
                    bit(rb, 7),
                    bit(rb, 8),
                    bit(t, 0),
                    bit(t, 1),
                ],
            );
            return true;
        }
        _ => return false,
    }
}

fn intuos3(r: &In, o: &mut Report, s: &mut State, extraAux: bool) -> bool {
    match r.b(0) {
        0x02 => {
            let f = r.b(1);
            if f == 0xEA || f == 0xAA {
                return v1Rotation(r, o, s);
            }
            if (f & 0xF0) == 0xE0 || (f & 0xF0) == 0xA0 {
                return v1Tablet(r, o, s);
            }
            return false;
        }
        0x10 => return v1Tablet(r, o, s),
        0x03 => return v1Aux(r, o),
        0x0C => {
            let a = r.b(5);
            let b = r.b(6);
            if extraAux {
                aux(
                    o,
                    &[
                        bit(a, 0),
                        bit(a, 1),
                        bit(a, 2),
                        bit(a, 3),
                        bit(a, 4),
                        bit(b, 0),
                        bit(b, 1),
                        bit(b, 2),
                        bit(b, 3),
                        bit(b, 4),
                    ],
                );
            } else {
                aux(
                    o,
                    &[
                        bit(a, 0),
                        bit(a, 1),
                        bit(a, 2),
                        bit(a, 3),
                        bit(b, 0),
                        bit(b, 1),
                        bit(b, 2),
                        bit(b, 3),
                    ],
                );
            }
            return true;
        }
        _ => return false,
    }
}

fn intuos4(r: &In, o: &mut Report, s: &mut State) -> bool {
    match r.b(0) {
        0x02 => {
            let f = r.b(1);
            if f == 0xEC || f == 0xAC {
                return false;
            }
            return intuosV1(r, o, s);
        }
        0x10 => return intuosV1(r, o, s),
        0x0C => {
            r.b(2);
            let a = r.b(3);
            r.b(1);
            aux(
                o,
                &[
                    bit(a, 0),
                    bit(a, 1),
                    bit(a, 2),
                    bit(a, 3),
                    bit(a, 4),
                    bit(a, 5),
                    bit(a, 6),
                    bit(a, 7),
                ],
            );
            return true;
        }
        _ => return false,
    }
}

fn intuosV2(r: &In, o: &mut Report) -> bool {
    match r.b(0) {
        0x10 => {
            let x = r.u16(2) | (r.b(4)) << 16;
            let y = r.u16(5) | (r.b(7)) << 16;
            r.b(10);
            r.b(11);
            let p = r.u16(8);
            let f = r.b(1);
            pen(o, x, y, p, &[bit(f, 1), bit(f, 2)]);
            eraser(o, bit(f, 4));
            prox(o, bit(f, 5), r.b(16));
            r.u16(12);
            return true;
        }
        0x1E => {
            let x = r.u16(3) | (r.b(5)) << 16;
            let y = r.u16(6) | (r.b(8)) << 16;
            r.b(11);
            r.b(12);
            let p = r.u16(9);
            let pb = r.b(2);
            pen(o, x, y, p, &[bit(pb, 1), bit(pb, 2), bit(pb, 3)]);
            eraser(o, bit(pb, 4));
            prox(o, r.bit(1, 5), r.b(11));
            return true;
        }
        0x11 => {
            let a = r.b(1);
            r.b(3);
            r.b(4);
            aux(
                o,
                &[
                    bit(a, 0),
                    bit(a, 1),
                    bit(a, 2),
                    bit(a, 3),
                    bit(a, 4),
                    bit(a, 5),
                    bit(a, 6),
                    bit(a, 7),
                ],
            );
            return true;
        }
        _ => return false,
    }
}

fn intuosV3(r: &In, o: &mut Report) -> bool {
    match r.b(0) {
        0x11 => {
            let a = r.b(1);
            let a2 = r.b(3);
            r.b(4);
            r.b(5);
            aux(
                o,
                &[
                    bit(a, 0),
                    bit(a, 1),
                    bit(a, 2),
                    bit(a, 3),
                    bit(a2, 0),
                    bit(a, 4),
                    bit(a, 5),
                    bit(a, 6),
                    bit(a, 7),
                    bit(a2, 1),
                ],
            );
            return true;
        }
        0x1E => {
            let x = r.u16(3) | (r.b(5)) << 16;
            let y = r.u16(6) | (r.b(8)) << 16;
            r.u16(11);
            r.u16(13);
            let p = r.u16(9);
            let pb = r.b(2);
            pen(o, x, y, p, &[bit(pb, 1), bit(pb, 2), bit(pb, 3)]);
            eraser(o, bit(pb, 5));
            prox(o, bit(pb, 6), r.b(19));
            r.u16(15);
            return true;
        }
        0x1F => {
            if r.b(1) != 0x01 {
                return false;
            }
            let x = r.u16(3);
            let y = r.u16(5);
            r.b(9);
            r.b(11);
            let p = r.u16(7);
            let pb = r.b(2);
            pen(o, x, y, p, &[bit(pb, 1), bit(pb, 2)]);
            eraser(o, bit(pb, 5));
            prox(o, bit(pb, 6), r.b(13));
            return true;
        }
        _ => return false,
    }
}

fn bambooLike(r: &In, o: &mut Report, graphire: bool) -> bool {
    if r.b(0) != 0x02 {
        return false;
    }
    let f = r.b(1);

    if (bit(f, 7) || r.u32(2) != 0 || (r.b(6) | ((r.b(7) & 0x03) << 8)) != 0) {
        if (bit(f, 6)) {
            r.u16(2);
            r.u16(4);
            let k = r.b(7);
            if graphire {
                aux(o, &[bit(k, 6), bit(k, 7)]);
            } else {
                aux(o, &[bit(k, 3), bit(k, 4), bit(k, 5), bit(k, 6)]);
            }
            return true;
        }
        let x = r.u16(2);
        let y = r.u16(4);
        let p = if bit(f, 0) {
            (r.b(6) | ((r.b(7) & 0x03) << 8))
        } else {
            0
        };
        pen(o, x, y, p, &[bit(f, 1), bit(f, 2)]);
        eraser(o, bit(f, 5));
        let k = r.b(7);
        if graphire {
            aux(o, &[bit(k, 6), bit(k, 7)]);
        } else {
            aux(o, &[bit(k, 3), bit(k, 4), bit(k, 5), bit(k, 6)]);
        }
        prox(o, bit(f, 7), 0);
        if !graphire && r.data.len() > 8 {
            r.b(8);
        }
        return true;
    }
    let k = r.b(7);
    if graphire {
        aux(o, &[bit(k, 6), bit(k, 7)]);
    } else {
        aux(o, &[bit(k, 3), bit(k, 4), bit(k, 5), bit(k, 6)]);
    }
    if !graphire && r.data.len() > 8 {
        r.b(8);
    }
    return true;
}

fn bambooPad(r: &In, o: &mut Report) -> bool {
    if r.b(0) != 0x10 {
        return false;
    }
    match r.b(1) {
        0x01 => {
            let x = r.u16(3);
            let y = r.u16(5);
            let p = r.u16(7);
            let f = r.b(2);
            pen(o, x, y, p, &[bit(f, 1)]);
            eraser(o, bit(f, 3));
            return true;
        }
        0x06 => {
            aux(o, &[r.b(23) == 1, r.b(23) == 2]);
            return true;
        }
        _ => return false,
    }
}

fn pl(r: &In, o: &mut Report, s: &mut State) -> bool {
    let f = r.b(1);
    if (!bit(f, 6)) {
        s.plInside = false;
        return oor(o);
    }
    if (!s.plInside) {
        s.plInitialEraser = bit(r.b(4), 5);
        s.plInside = true;
    }
    let x = ((f & 0x03) << 14) + ((r.b(2)) << 7) + r.b(3);
    let b4 = r.b(4);
    let y = ((b4 & 0x03) << 14) + ((r.b(5)) << 7) + r.b(6);
    let p = (((r.b(7) ^ 0x40) << 2) + ((b4 & 0x40) >> 5) + ((b4 & 0x04) >> 2));
    pen(o, x, y, p, &[bit(b4, 4), bit(b4, 5) && !s.plInitialEraser]);
    eraser(o, bit(b4, 5) && s.plInitialEraser);
    return true;
}

fn ptu(r: &In, o: &mut Report) -> bool {
    let f = r.b(1);
    pen(o, r.u16(2), r.u16(4), r.u16(6), &[bit(f, 1), bit(f, 4)]);
    eraser(o, bit(f, 2));
    prox(o, bit(f, 5), 0);
    return true;
}

fn gianoLike(r: &In, o: &mut Report, kamvasOffset: bool) -> bool {
    let f = r.b(1);
    if f == 0xF1 {
        return false;
    }
    if (f == 0xF0) {
        let a = r.b(4);
        r.b(5);
        r.b(6);
        aux(
            o,
            &[
                bit(a, 0),
                bit(a, 1),
                bit(a, 2),
                bit(a, 3),
                bit(a, 4),
                bit(a, 5),
                bit(a, 6),
                bit(a, 7),
            ],
        );
        return true;
    }
    if bit(f, 5) && bit(f, 6) {
        return ucAux(r, o);
    }
    let (x, y, p);
    if (kamvasOffset) {
        x = r.u16(2) | ((r.b(4) & 1) << 16);
        y = r.u16(5);
        p = r.u16(7);
    } else {
        x = r.u16(2) | ((r.b(8) & 1) << 16);
        y = r.u16(4) | ((r.b(9) & 1) << 16);
        p = r.u16(6);
    }
    r.b(10);
    r.b(11);
    pen(o, x, y, p, &[bit(f, 1), bit(f, 2), bit(f, 3)]);
    return true;
}

fn inspiroyAux(r: &In, o: &mut Report) -> bool {
    let a = r.b(4);
    let b = r.b(5);
    let c = r.b(6);
    aux(
        o,
        &[
            bit(a, 0),
            bit(a, 1),
            bit(a, 2),
            bit(a, 3),
            bit(a, 4),
            bit(a, 5),
            bit(a, 6),
            bit(a, 7),
            bit(b, 0),
            bit(b, 1),
            bit(b, 2),
            bit(b, 3),
            bit(b, 5),
            bit(b, 6),
            bit(b, 7),
            bit(c, 0),
            bit(c, 1),
            bit(c, 2),
            bit(c, 3),
        ],
    );
    return true;
}

fn veikkAux(r: &In, o: &mut Report) -> bool {
    let on = r.bit(3, 0);
    let a = r.b(4);
    let b = r.b(5);
    aux(
        o,
        &[
            bit(a, 0) && on,
            bit(a, 1) && on,
            bit(a, 2) && on,
            bit(a, 3) && on,
            bit(a, 4) && on,
            bit(a, 5) && on,
            bit(a, 6) && on,
            bit(a, 7) && on,
            bit(b, 0) && on,
            bit(b, 1) && on,
            bit(b, 2) && on,
            bit(b, 3) && on,
        ],
    );
    return true;
}

fn veikkTablet(r: &In, o: &mut Report, tilt: bool) -> bool {
    let x = r.u16(3) | (r.b(5)) << 16;
    let y = r.u16(6) | (r.b(8)) << 16;
    if (tilt) {
        r.b(11);
        r.b(12);
    }
    let p = r.u16(9);
    let f = r.b(2);
    pen(o, x, y, p, &[(f & 2) != 0, (f & 4) != 0]);
    return true;
}

fn veikkV1Key(r1: u32, id: u32) -> i32 {
    match id {
        0x3E => return 0,
        0x0C => return 1,
        0x2C => return 2,
        0x19 => return if r1 == 0x00 { 3 } else { 5 },
        0x06 => return 4,
        0x1D => return 6,
        0x16 => return 7,
        0x2E => return 8,
        0x2D => return 9,
        0x30 => return 10,
        0x2F => return 11,
        _ => return -1,
    }
}

fn dispatch(id: ParserId, r: &In, o: &mut Report, s: &mut State) -> bool {
    match id {
        ParserId::Tablet => return tabletReport(r, o),
        ParserId::SkipByte => return sliced(ParserId::Tablet, r, o, s),

        ParserId::XpPen | ParserId::XpPenOffsetPressure => {
            let offset = id == ParserId::XpPenOffsetPressure;
            let f = r.b(1);
            if f == 0xC0 {
                return oor(o);
            }
            if f == 0xB4 || f == 0xF2 || f == 0xF8 {
                return false;
            }
            if bit(f, 4) {
                return xpAux(r, o, 2);
            }
            if r.data.len() >= 12 {
                return xpTablet(r, o, true, offset);
            }
            if r.data.len() >= 10 {
                return xpTablet(r, o, false, offset);
            }
            if (offset) {
                pen(o, r.u16(2), r.u16(4), r.u16(6), &[bit(f, 1), bit(f, 2)]);
                eraser(o, bit(f, 3));
                return true;
            }
            return tabletReport(r, o);
        }
        ParserId::XpPenGen2 => {
            let f = r.b(1);
            if f == 0xC0 {
                return oor(o);
            }
            if f == 0xB4 || f == 0xF2 || f == 0xF8 {
                return false;
            }
            if f == 0xF0 {
                return xpAux(r, o, 2);
            }
            if ((f & 0xF0) == 0xA0) {
                let x = r.u16(2) | (r.b(10)) << 16;
                let y = r.u16(4) | (r.b(11)) << 16;
                let p = (r.u16(6) & 0x1FFF) | ((r.b(13) & 0x01) << 13);
                r.b(8);
                r.b(9);
                pen(o, x, y, p, &[bit(f, 1), bit(f, 2)]);
                eraser(o, bit(f, 3));
                return true;
            }
            return false;
        }
        ParserId::XpPenOffsetAux => {
            let f = r.b(1);
            if f == 0xC0 {
                return oor(o);
            }
            if bit(f, 5) {
                return xpAux(r, o, 4);
            }
            if r.data.len() >= 10 {
                return xpTablet(r, o, false, false);
            }
            return tabletReport(r, o);
        }
        ParserId::XpPenDeco03 => {
            let f = r.b(1);
            if f == 0xC0 {
                return oor(o);
            }
            if (f == 0xF0) {
                let a = r.b(2);
                r.b(7);
                aux(
                    o,
                    &[
                        bit(a, 0),
                        bit(a, 1),
                        bit(a, 2),
                        bit(a, 3),
                        bit(a, 4),
                        bit(a, 5),
                    ],
                );
                return true;
            }
            if r.data.len() >= 12 {
                return xpTablet(r, o, true, false);
            }
            if r.data.len() >= 10 {
                return xpTablet(r, o, false, false);
            }
            return tabletReport(r, o);
        }
        ParserId::XenceLabs => {
            let f = r.b(1);
            if (f & 0xF0) == 0xF0 {
                return xpAux(r, o, 2);
            }
            if (bit(f, 5)) {
                pen(
                    o,
                    r.u16u(2),
                    r.u16u(4),
                    r.u16u(6),
                    &[bit(f, 1), bit(f, 2), bit(f, 3)],
                );
                eraser(o, bit(f, 6));
                r.b(8);
                r.b(9);
                return true;
            }
            return false;
        }

        ParserId::UCLogic => {
            let f = r.b(1);
            if f == 0xC0 {
                return oor(o);
            }
            if bit(f, 6) {
                return ucAux(r, o);
            }
            return tabletReport(r, o);
        }
        ParserId::UCLogicTilt => {
            return if r.bit(1, 6) {
                ucAux(r, o)
            } else {
                tiltTabletReport(r, o)
            }
        }
        ParserId::UCLogicV0 => {
            let f = r.b(1);
            if f == 0xC0 {
                return oor(o);
            }
            if f == 0xE0 && r.b(3) == 0x01 {
                return ucAux(r, o);
            }
            if f == 0xE0 && r.b(3) == 0x10 {
                return false;
            }
            return tabletReport(r, o);
        }
        ParserId::UCLogicV1 => {
            let f = r.b(1);
            if f == 0xE0 && r.b(3) == 0x01 {
                return ucAux(r, o);
            }
            if f == 0xE0 && r.b(3) == 0x10 {
                return false;
            }
            if bit(f, 6) {
                return tabletReport(r, o);
            }
            return oor(o);
        }
        ParserId::UCLogicV2 => {
            let f = r.b(1);
            if f == 0xE0 {
                return ucAux(r, o);
            }
            if f == 0xF0 {
                return false;
            }
            return tiltTabletReport(r, o);
        }
        ParserId::Giano => return gianoLike(r, o, false),
        ParserId::KamvasOffset => return gianoLike(r, o, true),
        ParserId::HuionTilt => {
            let f = r.b(1);
            if f == 0xE0 {
                return inspiroyAux(r, o);
            }
            if f == 0xF0 {
                return false;
            }
            return tiltTabletReport(r, o);
        }
        ParserId::Inspiroy => {
            let f = r.b(1);
            if f == 0xE0 || f == 0xE3 {
                return ucAux(r, o);
            }
            if f == 0xF1 {
                return false;
            }
            if f == 0x00 {
                return oor(o);
            }
            if bit(f, 7) {
                return tiltTabletReport(r, o);
            }
            return false;
        }
        ParserId::Bosto => {
            let r0 = r.b(0);
            if (r0 == 0x01 && r.bit(1, 4)) {
                let f = r.b(1);
                pen(o, r.u16(2), r.u16(4), r.u16(6), &[bit(f, 5), bit(f, 1)]);
                return true;
            }
            if r0 == 0x04 {
                return ucAux(r, o);
            }
            return oor(o);
        }

        ParserId::Intuos => return intuos(r, o),
        ParserId::WDIntuos => return sliced(ParserId::Intuos, r, o, s),
        ParserId::IntuosV1 => return intuosV1(r, o, s),
        ParserId::WDIntuosV1 => return sliced(ParserId::IntuosV1, r, o, s),
        ParserId::IntuosV2 => return intuosV2(r, o),
        ParserId::WDIntuosV2 => return sliced(ParserId::IntuosV2, r, o, s),
        ParserId::IntuosV3 => return intuosV3(r, o),
        ParserId::WDIntuosV3 => return sliced(ParserId::IntuosV3, r, o, s),
        ParserId::IntuosPro => return intuosPro(r, o, s),
        ParserId::WDIntuosPro => return sliced(ParserId::IntuosPro, r, o, s),
        ParserId::Intuos3 => return intuos3(r, o, s, false),
        ParserId::WDIntuos3 => return sliced(ParserId::Intuos3, r, o, s),
        ParserId::Intuos3ExtraAux => return intuos3(r, o, s, true),
        ParserId::Intuos4 => return intuos4(r, o, s),
        ParserId::WDIntuos4 => return sliced(ParserId::Intuos4, r, o, s),
        ParserId::Bamboo => return bambooLike(r, o, false),
        ParserId::Graphire => return bambooLike(r, o, true),
        ParserId::BambooPad => return bambooPad(r, o),
        ParserId::CintiqV1 => return cintiqV1(r, o, s),
        ParserId::PL => return pl(r, o, s),
        ParserId::PTU => return ptu(r, o),

        ParserId::Veikk => {
            if r.b(1) == 0x43 {
                return false;
            }
            let f = r.b(2);
            if bit(f, 5) {
                return veikkTablet(r, o, false);
            }
            if f == 1 {
                return veikkAux(r, o);
            }
            return false;
        }
        ParserId::VeikkTilt => {
            let r1 = r.b(1);
            if (r1 == 0x41) {
                if r.b(2) == 0xC0 {
                    return oor(o);
                }
                return veikkTablet(r, o, true);
            }
            if (r1 == 0x42) {
                if r.b(2) == 0x03 {
                    return false;
                }
                return veikkAux(r, o);
            }
            return false;
        }
        ParserId::VeikkV1 => {
            if (r.b(0) == 0x03) {
                let mut bits = 0;
                let r1 = r.b(1);
                for i in 2..r.data.len() {
                    let k = veikkV1Key(r1, r.b(i));
                    if k >= 0 {
                        bits |= 1 << k;
                    }
                }
                o.aux = true;
                o.auxBits = bits;
                o.nAux = 12;
                return true;
            }
            let r1 = r.b(1);
            let r2 = r.b(2);
            if r1 == 0x41 && (r2 & 0xF0) == 0xA0 {
                return sliced(ParserId::Tablet, r, o, s);
            }
            if r1 == 0x41 && r2 == 0xC0 {
                return oor(o);
            }
            return false;
        }
        ParserId::VeikkA15 => {
            if r.b(1) == 0x43 {
                return false;
            }
            let f = r.b(2);
            if (bit(f, 5)) {
                pen(
                    o,
                    r.u16(3),
                    r.u16(5),
                    r.u16(7),
                    &[(f & 2) != 0, (f & 4) != 0],
                );
                return true;
            }
            if f == 1 {
                return veikkAux(r, o);
            }
            return false;
        }

        ParserId::XENX => match r.b(0) {
            0x01 => {
                let f = r.b(1);
                if f == 0 {
                    return oor(o);
                }
                pen(o, r.u16(2), r.u16(4), r.u16(6), &[bit(f, 1), bit(f, 2)]);
                eraser(o, bit(f, 6));
                return true;
            }
            0x02 => {
                aux(
                    o,
                    &[
                        r.b(2) != 0,
                        r.b(3) != 0,
                        r.b(4) != 0,
                        r.b(5) != 0,
                        r.b(6) != 0,
                        r.b(7) != 0,
                        r.b(8) != 0,
                        r.b(9) != 0,
                        r.b(10) != 0,
                        r.b(11) != 0,
                    ],
                );
                return true;
            }
            _ => return false,
        },
        ParserId::Genius => {
            return if r.b(0) == 0x10 {
                tabletReport(r, o)
            } else {
                false
            }
        }
        ParserId::GeniusV2 | ParserId::Silvercrest => {
            let r0 = r.b(0);
            if (r0 == 0x02) {
                let f = r.b(5);
                let x = r.u16(1);
                let y = r.u16(3);
                let p = if bit(f, 2) { r.u16(6) } else { 0 };
                pen(o, x, y, p, &[bit(f, 3), bit(f, 4)]);
                return true;
            }
            if (id == ParserId::GeniusV2 && r0 == 0x05) {
                let idx = ((r.b(3) as i32) - 1) / 2;
                if (idx < 0 || idx >= 12) {
                    r.fault.set(true);
                    return false;
                }
                o.aux = true;
                o.auxBits = 1 << idx;
                o.nAux = 12;
                return true;
            }
            if (id == ParserId::Silvercrest && r0 == 0x0A) {
                let f = r.b(1);
                r.b(2);
                r.b(3);
                aux(o, &[bit(f, 2), bit(f, 3), bit(f, 4)]);
                return true;
            }
            return false;
        }
        ParserId::Lifetec => {
            if r.data.len() < 8 || r.b(0) != 0x02 {
                return false;
            }
            let f = r.b(5);
            pen(o, r.u16(1), r.u16(3), r.u16(6), &[bit(f, 3), bit(f, 4)]);
            return true;
        }
        ParserId::RobotPen => {
            if r.b(1) != 0x42 {
                return oor(o);
            }
            pen(o, r.u16(6), r.u16(8), r.u16(10), &[r.bit(11, 1)]);
            return true;
        }
        ParserId::Fma => {
            if r.data.len() < 12 || r.b(0) != 0x01 {
                return false;
            }
            let f = r.b(1);
            if !bit(f, 5) {
                return oor(o);
            }
            pen(o, r.u16(2), r.u16(4), r.u16(6), &[bit(f, 1), bit(f, 2)]);
            r.u16(8);
            r.u16(10);
            eraser(o, bit(f, 3));
            return true;
        }
        ParserId::Acepen => {
            let r1 = r.b(1);
            if (r1 == 0x41) {
                let f = r.b(2);
                if (f & 0xF0) != 0xA0 {
                    return false;
                }
                pen(o, r.u16(3), r.u16(5), r.u16(7), &[bit(f, 1), bit(f, 2)]);
                r.b(9);
                r.b(10);
                return true;
            }
            if (r1 == 0x42) {
                let v = r.b(4);
                let log2 = v.max(1).ilog2();
                if r.bit(3, 0) {
                    s.acepenAux = (s.acepenAux | (1 << log2));
                } else {
                    s.acepenAux = (s.acepenAux & !(1 << log2));
                }
                o.aux = true;
                o.auxBits = s.acepenAux;
                o.nAux = 8;
                return true;
            }
            return false;
        }
        ParserId::WoodPad => {
            let f = r.b(9);
            if (f & 0x03) != 0x03 {
                return false;
            }
            let x = r.u16(1);
            let y = r.u16(5);
            let p = if bit(f, 2) { r.u16(10) } else { 0 };
            r.b(12);
            r.b(13);
            pen(o, x, y, p, &[bit(f, 3), bit(f, 4)]);
            return true;
        }
    }
}
