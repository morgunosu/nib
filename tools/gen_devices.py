#!/usr/bin/env python3
"""
Generate core/src/devices.gen.cpp from OpenTabletDriver's tablet configurations: every tablet,
every digitizer identifier (ids, report lengths, interface, device-string regexes, init strings,
feature/output init reports) and the specs nib needs.
Device data: OpenTabletDriver Configurations, LGPL-3.0-or-later.

usage: gen_devices.py <OpenTabletDriver.Configurations/Configurations> <out devices.gen.cpp>
"""
import base64
import glob
import json
import os
import sys

PARSER_IDS = {
    "TabletReportParser": "Tablet", "SkipByteTabletReportParser": "SkipByte",
    "XP_PenReportParser": "XpPen", "XP_PenGen2ReportParser": "XpPenGen2",
    "XP_PenOffsetPressureReportParser": "XpPenOffsetPressure", "XP_PenOffsetAuxReportParser": "XpPenOffsetAux",
    "XP_PenDeco03ReportParser": "XpPenDeco03", "UCLogicReportParser": "UCLogic", "UCLogicTiltReportParser": "UCLogicTilt",
    "UCLogicV0ReportParser": "UCLogicV0", "UCLogicV1ReportParser": "UCLogicV1", "UCLogicV2ReportParser": "UCLogicV2",
    "GianoReportParser": "Giano", "InspiroyReportParser": "Inspiroy", "HuionTiltReportParser": "HuionTilt",
    "KamvasOffsetReportParser": "KamvasOffset", "IntuosReportParser": "Intuos", "WacomDriverIntuosReportParser": "WDIntuos",
    "IntuosV1ReportParser": "IntuosV1", "WacomDriverIntuosV1ReportParser": "WDIntuosV1",
    "IntuosV2ReportParser": "IntuosV2", "WacomDriverIntuosV2ReportParser": "WDIntuosV2",
    "IntuosV3ReportParser": "IntuosV3", "WacomDriverIntuosV3ReportParser": "WDIntuosV3",
    "IntuosProReportParser": "IntuosPro", "WacomDriverIntuosProReportParser": "WDIntuosPro",
    "Intuos3ReportParser": "Intuos3", "WacomDriverIntuos3ReportParser": "WDIntuos3",
    "Intuos3ExtraAuxReportParser": "Intuos3ExtraAux", "Intuos4ReportParser": "Intuos4",
    "WacomDriverIntuos4ReportParser": "WDIntuos4", "BambooReportParser": "Bamboo", "BambooPadReportParser": "BambooPad",
    "GraphireReportParser": "Graphire", "CintiqV1ReportParser": "CintiqV1", "PLReportParser": "PL", "PTUReportParser": "PTU",
    "VeikkReportParser": "Veikk", "VeikkTiltReportParser": "VeikkTilt", "VeikkV1ReportParser": "VeikkV1",
    "VeikkA15ReportParser": "VeikkA15", "XENXReportParser": "XENX", "XenceLabsReportParser": "XenceLabs",
    "GeniusReportParser": "Genius", "GeniusReportParserV2": "GeniusV2", "SilvercrestReportParser": "Silvercrest",
    "LifetecReportParser": "Lifetec", "RobotPenReportParser": "RobotPen", "FmaReportParser": "Fma",
    "BostoReportParser": "Bosto", "AcepenReportParser": "Acepen", "WoodPadReportParser": "WoodPad",
}
VERIFIED = {"Wacom CTL-472"}  # tested on real hardware


def c_bytes(data):
    return ", ".join(f"0x{b:02X}" for b in data)


def main(src, out):
    configs = []
    for path in sorted(glob.glob(os.path.join(src, "**", "*.json"), recursive=True)):
        with open(path, encoding="utf-8-sig") as f:
            configs.append(json.load(f))
    configs.sort(key=lambda c: c["Name"].lower())

    body, table = [], []
    skipped = 0
    for t, cfg in enumerate(configs):
        spec = cfg["Specifications"]
        dig, pen = spec["Digitizer"], spec["Pen"]
        attrs = cfg.get("Attributes") or {}
        ids = []
        for k, ident in enumerate(cfg.get("DigitizerIdentifiers", [])):
            parser = PARSER_IDS.get(ident.get("ReportParser", "").split(".")[-1])
            if parser is None:
                skipped += 1
                continue
            p = f"t{t}_{k}"
            feats = [base64.b64decode(x) for x in (ident.get("FeatureInitReport") or []) if x]
            outs = [base64.b64decode(x) for x in (ident.get("OutputInitReport") or []) if x]
            strs = ident.get("InitializationStrings") or []
            dstr = sorted((int(i), pat) for i, pat in (ident.get("DeviceStrings") or {}).items())
            iattrs = ident.get("Attributes") or {}
            iface = iattrs.get("Interface", attrs.get("Interface"))
            for j, b in enumerate(feats):
                body.append(f"const uint8_t {p}_f{j}[] = {{{c_bytes(b)}}};")
            for j, b in enumerate(outs):
                body.append(f"const uint8_t {p}_o{j}[] = {{{c_bytes(b)}}};")
            if feats:
                body.append(f"const Bytes {p}_f[] = {{{', '.join(f'{{{p}_f{j}, {len(b)}}}' for j, b in enumerate(feats))}}};")
            if outs:
                body.append(f"const Bytes {p}_o[] = {{{', '.join(f'{{{p}_o{j}, {len(b)}}}' for j, b in enumerate(outs))}}};")
            if strs:
                body.append(f"const uint8_t {p}_s[] = {{{', '.join(str(int(s)) for s in strs)}}};")
            if dstr:
                body.append(f"const DevString {p}_d[] = {{{', '.join(f'{{{i}, R\"nib({pat})nib\"}}' for i, pat in dstr)}}};")
            ids.append(
                f"{{0x{ident['VendorID']:04X}, 0x{ident['ProductID']:04X}, "
                f"{ident.get('InputReportLength') or -1}, {ident.get('OutputReportLength') or -1}, ParserId::{parser}, "
                f"{-1 if iface is None else int(iface)}, "
                f"{p + '_f' if feats else 'nullptr'}, {len(feats)}, {p + '_o' if outs else 'nullptr'}, {len(outs)}, "
                f"{p + '_s' if strs else 'nullptr'}, {len(strs)}, {p + '_d' if dstr else 'nullptr'}, {len(dstr)}}}")
        if not ids:
            continue
        body.append(f"const Identifier t{t}_ids[] = {{\n    " + ",\n    ".join(ids) + "};")
        aux = (spec.get("AuxiliaryButtons") or {}).get("ButtonCount", 0)
        delay = int(attrs.get("FeatureInitDelayMs", 0) or 0)
        name = cfg["Name"].replace('"', "'")
        table.append(
            f'    {{"{name}", {float(dig["Width"])}f, {float(dig["Height"])}f, {float(dig["MaxX"])}f, {float(dig["MaxY"])}f, '
            f'{int(pen["MaxPressure"])}, {int(pen.get("ButtonCount", 0))}, {int(aux)}, {delay}, t{t}_ids, {len(ids)}, '
            f'{"true" if cfg["Name"] in VERIFIED else "false"}}},')

    lines = [
        "// generated by tools/gen_devices.py - do not edit",
        "// tablet facts from OpenTabletDriver configurations (LGPL-3.0-or-later)",
        '#include "devices.h"',
        "",
        "namespace nib {",
        "namespace {",
        *body,
        "} // namespace",
        "",
        "const TabletSpec kTablets[] = {",
        *table,
        "};",
        "const size_t kTabletCount = sizeof(kTablets) / sizeof(kTablets[0]);",
        "",
        "} // namespace nib",
        "",
    ]
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines))
    print(f"{len(table)} tablets, {sum(len(c.get('DigitizerIdentifiers', [])) for c in configs) - skipped} identifiers "
          f"({skipped} skipped: unknown parser) -> {out}")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
