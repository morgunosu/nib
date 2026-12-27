#include "profile.h"

#include <algorithm>
#include <cmath>
#include <cstdlib>

#include "keys.h"

namespace nib {

static const char* kMouse[] = {"", "left", "right", "middle", "x1", "x2"};

std::string action_to_text(const Action& a) {
    switch (a.kind) {
    case ActKind::mouse:
        if (a.mouse >= 1 && a.mouse <= 5) return std::string("mouse ") + kMouse[a.mouse];
        return "none";
    case ActKind::key: {
        std::string s = "key ";
        for (int i = 0; i < a.nkeys; i++) {
            if (i) s += '+';
            const char* n = key_name(a.vk[i]);
            s += n ? n : "?";
        }
        return s;
    }
    default:
        return "none";
    }
}

bool action_from_text(std::string_view text, Action& out) {
    auto t = split_ws(text);
    Action a;
    if (t.empty() || lower(t[0]) == "none") {
        out = a;
        return true;
    }
    if (lower(t[0]) == "mouse" && t.size() >= 2) {
        auto b = lower(t[1]);
        for (uint8_t i = 1; i <= 5; i++)
            if (b == kMouse[i]) {
                a.kind = ActKind::mouse;
                a.mouse = i;
                out = a;
                return true;
            }
        return false;
    }
    if (lower(t[0]) == "key" && t.size() >= 2) {
        a.kind = ActKind::key;
        std::string_view combo = t[1];
        size_t start = 0;
        while (start <= combo.size() && a.nkeys < 4) {
            size_t plus = combo.find('+', start);
            auto part = combo.substr(start, plus == std::string_view::npos ? std::string_view::npos : plus - start);
            uint8_t vk = key_vk(part);
            if (!vk) return false;
            a.vk[a.nkeys++] = vk;
            if (plus == std::string_view::npos) break;
            start = plus + 1;
        }
        if (a.nkeys == 0) return false;
        out = a;
        return true;
    }
    return false;
}

Profile profile_default(const TabletSpec& d, double screenW, double screenH) {
    Profile p;
    // osu-friendly default: full tablet width, height cut to the screen aspect ratio, centered
    double w = d.widthMm, h = d.widthMm * screenH / screenW;
    if (h > d.heightMm) {
        h = d.heightMm;
        w = h * screenW / screenH;
    }
    p.tablet = {w, h, d.widthMm / 2.0, d.heightMm / 2.0, 0};
    p.display = {screenW, screenH, screenW / 2.0, screenH / 2.0, 0};
    action_from_text("mouse left", p.tip);
    action_from_text("mouse left", p.eraser);
    action_from_text("mouse right", p.pen[0]);
    action_from_text("mouse middle", p.pen[1]);
    return p;
}

static std::string num(double v) {
    char b[48];
    snprintf(b, sizeof b, "%.9g", v);
    return b;
}

static const char* onoff(bool v) { return v ? "on" : "off"; }

std::string profile_to_text(const Profile& p, std::string_view tabletName) {
    std::string s;
    auto line = [&](const char* key, const std::string& value) {
        // key column 23 wide plus a space that is always there ("filter.devocub.predict" is 22 long)
        char b[256];
        snprintf(b, sizeof b, "%-23s %s\n", key, value.c_str());
        s += b;
    };
    s += "# nib " + std::string(kVersion) + " \"" + kCodename + "\" profile for " + std::string(tabletName) + "\n";
    s += "# area = width height center-x center-y [rotation]   tablet: mm   display: px from the desktop's top-left\n";
    line("tablet.area", num(p.tablet.w) + " " + num(p.tablet.h) + " " + num(p.tablet.x) + " " + num(p.tablet.y) + " " +
                            num(p.tablet.rot));
    line("display.area", num(p.display.w) + " " + num(p.display.h) + " " + num(p.display.x) + " " + num(p.display.y));
    line("area.clip", onoff(p.clip));
    line("area.limit", onoff(p.limit));
    line("area.lock", onoff(p.lock));
    line("output.method", p.useCursorPos ? "setcursorpos" : "sendinput");
    s += "\n# bindings: none | mouse left|right|middle|x1|x2 | key <name>[+<name>...]\n";
    line("tip.threshold", num(p.tipThreshold));
    line("bind.tip", action_to_text(p.tip));
    line("bind.eraser", action_to_text(p.eraser));
    for (int i = 0; i < kMaxPen; i++) {
        std::string k = "bind.pen" + std::to_string(i + 1);
        line(k.c_str(), action_to_text(p.pen[i]));
    }
    for (int i = 0; i < kMaxAux; i++) {
        if (p.aux[i].kind == ActKind::none) continue;
        std::string k = "bind.aux" + std::to_string(i + 1);
        line(k.c_str(), action_to_text(p.aux[i]));
    }
    s += "\n# filters run in this order: quiet -> antichatter -> smooth -> radial\n";
    line("filter.quiet", std::string(onoff(p.quietOn)) + " " + num(p.quietK) + " " + num(p.quietPower) +
                         (p.quietAuto ? " auto" : ""));
    line("filter.antichatter", std::string(onoff(p.antichatterOn)) + " " + num(p.antichatterMm) + " " + num(p.antichatterPower));
    line("filter.smooth", std::string(onoff(p.smoothOn)) + " " + num(p.smoothMs));
    line("filter.radial", std::string(onoff(p.radialOn)) + " " + num(p.radialMm) + " " + num(p.radialRecenterMs));
    s += "\n# ported: radialfollow = AbstractQbit (outer inner smoothing knee leak)\n";
    s += "#         devocub = Devocub antichatter (latency-ms hz strength multiplier offset-x offset-y)\n";
    s += "# output rate: devocub or resample (hz predict) drive the cursor between tablet reports\n";
    line("filter.radialfollow", std::string(onoff(p.rfOn)) + " " + num(p.rfOuter) + " " + num(p.rfInner) + " " +
                                    num(p.rfSmoothing) + " " + num(p.rfKnee) + " " + num(p.rfLeak));
    line("filter.devocub", std::string(onoff(p.dcOn)) + " " + num(p.dcLatency) + " " + num(p.dcHz) + " " +
                               num(p.dcStrength) + " " + num(p.dcMultiplier) + " " + num(p.dcOffsetX) + " " + num(p.dcOffsetY));
    line("filter.devocub.predict", std::string(onoff(p.dcPredict)) + " " + num(p.dcPStrength) + " " +
                                       num(p.dcPSharpness) + " " + num(p.dcPOffsetX) + " " + num(p.dcPOffsetY));
    line("filter.resample", std::string(onoff(p.rsOn)) + " " + num(p.rsHz) + " " + num(p.rsPredict) + (p.rsImmediate ? " immediate" : ""));
    return s;
}

static bool to_num(const std::string& s, double& out) {
    char* end = nullptr;
    double v = strtod(s.c_str(), &end);
    if (end == s.c_str() || *end != '\0' || !std::isfinite(v)) return false;
    out = v;
    return true;
}

static bool to_bool(const std::string& s, bool& out) {
    auto v = lower(s);
    if (v == "on" || v == "1" || v == "true" || v == "yes") return out = true, true;
    if (v == "off" || v == "0" || v == "false" || v == "no") return out = false, true;
    return false;
}

bool profile_from_text(std::string_view text, Profile& p, std::string& warnings) {
    size_t pos = 0;
    int lineNo = 0;
    auto warn = [&](const std::string& w) { warnings += "line " + std::to_string(lineNo) + ": " + w + "\n"; };

    while (pos <= text.size()) {
        size_t nl = text.find('\n', pos);
        std::string_view raw = text.substr(pos, nl == std::string_view::npos ? std::string_view::npos : nl - pos);
        pos = nl == std::string_view::npos ? text.size() + 1 : nl + 1;
        lineNo++;

        auto hash = raw.find('#');
        auto line = trim(raw.substr(0, hash));
        if (line.empty()) continue;
        auto t = split_ws(line);
        auto key = lower(t[0]);
        // the first 0.3.0 build glued this key to its value ("filter.devocub.predictoff 1.1 ..."): read that too
        if (key == "filter.devocub.predicton" || key == "filter.devocub.predictoff") {
            t.insert(t.begin() + 1, key.substr(22));
            t[0] = key = "filter.devocub.predict";
        }
        std::vector<double> n;
        for (size_t i = 1; i < t.size(); i++) {
            double v;
            if (to_num(t[i], v)) n.push_back(v);
        }
        auto rest = trim(std::string_view(line).substr(t[0].size()));

        if (key == "tablet.area" || key == "display.area") {
            if (n.size() < 4 || n[0] <= 0 || n[1] <= 0) {
                warn("expected width height x y");
                continue;
            }
            Area& a = key == "tablet.area" ? p.tablet : p.display;
            a.w = n[0], a.h = n[1], a.x = n[2], a.y = n[3];
            a.rot = key == "tablet.area" && n.size() > 4 ? std::fmod(std::fmod(n[4], 360.0) + 360.0, 360.0) : 0;
        } else if (key == "area.clip" || key == "area.limit" || key == "area.lock") {
            bool v;
            if (t.size() < 2 || !to_bool(t[1], v)) {
                warn("expected on/off");
                continue;
            }
            (key == "area.clip" ? p.clip : key == "area.limit" ? p.limit : p.lock) = v;
        } else if (key == "output.method") {
            const auto method = lower(rest);
            p.useCursorPos = method == "setcursorpos";
            if (!p.useCursorPos && method != "sendinput") warn("unknown output method, using sendinput");
        } else if (key == "tip.threshold") {
            if (n.empty()) {
                warn("expected a number");
                continue;
            }
            p.tipThreshold = n[0] < 0 ? 0 : n[0] > 100 ? 100 : n[0];
        } else if (key.rfind("bind.", 0) == 0) {
            Action a;
            if (!action_from_text(rest, a)) {
                warn("bad binding '" + rest + "'");
                continue;
            }
            auto what = key.substr(5);
            if (what == "tip") p.tip = a;
            else if (what == "eraser") p.eraser = a;
            else if (what.rfind("pen", 0) == 0 || what.rfind("aux", 0) == 0) {
                int idx = atoi(what.c_str() + 3) - 1;
                bool pen = what[0] == 'p';
                int max = pen ? kMaxPen : kMaxAux;
                if (idx < 0 || idx >= max) {
                    warn("no such button");
                    continue;
                }
                (pen ? p.pen : p.aux)[idx] = a;
            } else
                warn("unknown binding '" + what + "'");
        } else if (key.rfind("filter.", 0) == 0) {
            bool on;
            if (t.size() < 2 || !to_bool(t[1], on)) {
                warn("expected on/off first");
                continue;
            }
            std::vector<double> args(n.begin() + (n.size() && (t[1] == "1" || t[1] == "0") ? 1 : 0), n.end());
            auto name = key.substr(7);
            if (name == "quiet") {
                p.quietOn = on;
                p.quietAuto = t.size() >= 5 && lower(t[4]) == "auto";
                if (args.size() > 0 && args[0] > 0) p.quietK = std::min(args[0], 20.0);
                if (args.size() > 1 && args[1] > 0) p.quietPower = std::min(args[1], 6.0);
            } else if (name == "antichatter") {
                p.antichatterOn = on;
                if (args.size() > 0 && args[0] > 0) p.antichatterMm = args[0];
                if (args.size() > 1 && args[1] > 0) p.antichatterPower = args[1];
            } else if (name == "smooth") {
                p.smoothOn = on;
                if (args.size() > 0 && args[0] >= 0) p.smoothMs = args[0];
            } else if (name == "radial") {
                p.radialOn = on;
                if (args.size() > 0 && args[0] >= 0) p.radialMm = args[0];
                if (args.size() > 1 && args[1] >= 0) p.radialRecenterMs = args[1];
            } else if (name == "radialfollow") {
                p.rfOn = on;
                double* f[] = {&p.rfOuter, &p.rfInner, &p.rfSmoothing, &p.rfKnee, &p.rfLeak};
                for (size_t i = 0; i < args.size() && i < 5; i++) *f[i] = args[i];
            } else if (name == "devocub") {
                p.dcOn = on;
                double* f[] = {&p.dcLatency, &p.dcHz, &p.dcStrength, &p.dcMultiplier, &p.dcOffsetX, &p.dcOffsetY};
                for (size_t i = 0; i < args.size() && i < 6; i++) *f[i] = args[i];
                p.dcHz = std::clamp(p.dcHz, 50.0, 2000.0);  // windows timers step in 0.5 ms: more is only doubled ticks
            } else if (name == "devocub.predict") {
                p.dcPredict = on;
                double* f[] = {&p.dcPStrength, &p.dcPSharpness, &p.dcPOffsetX, &p.dcPOffsetY};
                for (size_t i = 0; i < args.size() && i < 4; i++) *f[i] = args[i];
            } else if (name == "resample") {
                p.rsOn = on;
                p.rsImmediate = t.size() >= 5 && lower(t[4]) == "immediate";
                if (args.size() > 0) p.rsHz = std::clamp(args[0], 50.0, 2000.0);
                if (args.size() > 1) p.rsPredict = std::clamp(args[1], 0.0, 1.0);
            } else
                warn("unknown filter '" + name + "'");
        } else {
            warn("unknown key '" + key + "'");
        }
    }
    return true;
}

} // namespace nib
