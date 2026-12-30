"""Generate the Rust device catalog from OTD JSON (LGPL-3.0-or-later)."""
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


def rust_string(value):
    import re
    return re.sub(r'\\u([0-9a-f]{4})',lambda m:'\\u{'+m[1]+'}',json.dumps(value,ensure_ascii=False))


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
            arrays=lambda a:"&["+",".join("&"+str(list(b)) for b in a)+"]"
            pairs="&["+",".join(f"({i},{rust_string(pat)})" for i,pat in dstr)+"]"
            ids.append(f"""Id{{vid:{ident['VendorID']},pid:{ident['ProductID']},input:{ident.get('InputReportLength') or -1},output:{ident.get('OutputReportLength') or -1},parser:ParserId::{parser},interface:{-1 if iface is None else int(iface)},features:{arrays(feats)},writes:{arrays(outs)},strings:&{strs},patterns:{pairs}}}""")
        if not ids:
            continue
        name=json.dumps(cfg["Name"].replace('"',"'"),ensure_ascii=False)
        area=[float(dig[k]) for k in ('Width','Height','MaxX','MaxY')]
        aux=(spec.get('AuxiliaryButtons') or {}).get('ButtonCount',0)
        extra = []
        for a in cfg.get("AuxiliaryDeviceIdentifiers", []):
            kind = {"Wacom64bAuxReportParser":"Wacom64", "BambooV2AuxReportParser":"Bamboo",
                    "AuxReportParser":"Generic", "IntuosV2ReportParser":"Intuos",
                    "XP_PenDedicatedAuxReportParser":"XpPen"}[a["ReportParser"].split(".")[-1]]
            extra.append(f"AuxId{{vid:{a['VendorID']},pid:{a['ProductID']},input:{a['InputReportLength']},output:{a.get('OutputReportLength') or -1},kind:AuxKind::{kind},strings:&{a.get('InitializationStrings') or []}}}")
        table.append(f"Tablet{{name:{name},area:{area},pressure:{int(pen['MaxPressure'])},buttons:{int(pen.get('ButtonCount',0))},aux:{aux},extra:&[{','.join(extra)}],delay:{int(attrs.get('FeatureInitDelayMs',0) or 0)},verified:{str(cfg['Name'] in VERIFIED).lower()},ids:&[{','.join(ids)}]}}")
    with open(out,'w',encoding='utf8',newline='\n') as f:
        f.write('// Generated by gen_devices.py from OpenTabletDriver (LGPL-3.0-or-later)\n&[\n'+',\n'.join(table)+'\n]\n')
    print(len(table),'tablets,',skipped,'skipped identifiers')

if __name__=='__main__':
    main(*sys.argv[1:])
