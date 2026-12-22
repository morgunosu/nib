// nibtest - drives the exact parser / mapper / filter / profile code of nib core from stdin,
// for the differential tests in tests/DiffTest.
//
//   nibtest parse <OtdParserClass>  stdin: hex reports        -> canonical report line (see describe())
//   nibtest map                     stdin: tw th tx ty trot  dw dh dx dy  wmm hmm maxx maxy  clip limit  rawx rawy
//   nibtest profile                 stdin: profile text       -> normalised profile text
//   nibtest filters                 stdin: x y t_ms            -> nib's antichatter+smooth+radial, defaults
//   nibtest noise                   stdin: x y pressure hover t_ms -> learned sigma per band
//   nibtest quiet <k> <pow> <sigma> [auto] stdin: x y t_ms     -> quiet filter output
//   nibtest radialfollow <outer> <inner> <smoothing> <knee> <leak>   stdin: x y t_ms -> filtered x y
//   nibtest devocub <latency> <hz> <strength> <mult> <ox> <oy> <pred> <ps> <psh> <pox> <poy>
//                                   stdin: "r x y" (report) or "t" (tick) -> one line per tick
//   nibtest tablets                 -> every tablet in the table with its identifiers
#include <cstdio>
#include <cstdlib>
#include <iostream>
#include <string>

#include "../src/devices.h"
#include "../src/devocub.h"
#include "../src/filters.h"
#include "../src/mapper.h"
#include "../src/noise.h"
#include "../src/parsers.h"
#include "../src/profile.h"
#include "../src/radial_follow.h"

using namespace nib;

static int hexval(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

// canonical text, the C# side of the test builds the same string from OpenTabletDriver's report object
static std::string describe(const Report& r) {
    if (r.oor) return "oor";
    std::string s;
    char b[200];
    if (r.pen) {
        snprintf(b, sizeof b, "pen %lld %lld %u b%u:%u", (long long)r.x, (long long)r.y, r.pressure, r.nButtons, r.buttons);
        s += b;
        if (r.hasEraser) s += r.eraser ? " e1" : " e0";
        if (r.hasProx) {
            snprintf(b, sizeof b, " n%d h%u", r.inProx ? 1 : 0, r.hover);
            s += b;
        }
    }
    if (r.aux) {
        snprintf(b, sizeof b, "%saux %u:%x", s.empty() ? "" : " ", r.nAux, r.auxBits);
        s += b;
    }
    return s.empty() ? "none" : s;
}

int main(int argc, char** argv) {
    std::ios::sync_with_stdio(false);
    if (argc < 2) {
        fprintf(stderr, "usage: see the header of nibtest.cpp\n");
        return 2;
    }
    std::string mode = argv[1];
    std::string line;
    auto arg = [&](int i, double d) { return argc > i ? strtod(argv[i], nullptr) : d; };

    if (mode == "parse") {
        ParserId id;
        if (argc < 3 || !parser_by_name(argv[2], id)) {
            fprintf(stderr, "unknown parser\n");
            return 2;
        }
        ParserState st;
        std::vector<uint8_t> b;
        while (std::getline(std::cin, line)) {
            b.clear();
            for (size_t i = 0; i + 1 < line.size(); i += 2) {
                int hi = hexval(line[i]), lo = hexval(line[i + 1]);
                if (hi < 0 || lo < 0) break;
                b.push_back(uint8_t(hi * 16 + lo));
            }
            Report r;
            parse(id, b.data(), b.size(), st, r);
            std::cout << describe(r) << '\n';
        }
        return 0;
    }

    if (mode == "tablets") {
        for (size_t i = 0; i < kTabletCount; i++) {
            const auto& t = kTablets[i];
            for (int k = 0; k < t.nIds; k++)
                printf("%s|%04x|%04x|%d|%s\n", t.name, t.ids[k].vid, t.ids[k].pid, t.ids[k].inLen, parser_name(t.ids[k].parser));
        }
        return 0;
    }

    if (mode == "map") {
        while (std::getline(std::cin, line)) {
            auto t = split_ws(line);
            if (t.size() < 17) continue;
            double v[17];
            for (int i = 0; i < 17; i++) v[i] = strtod(t[i].c_str(), nullptr);
            Profile p;
            p.tablet = {v[0], v[1], v[2], v[3], v[4]};
            p.display = {v[5], v[6], v[7], v[8], 0};
            p.clip = v[13] != 0;
            p.limit = v[14] != 0;
            Mapper m;
            m.build(p, v[9], v[10], v[11], v[12]);
            double mx, my, px, py;
            m.to_mm(v[15], v[16], mx, my);
            if (!m.to_px(mx, my, px, py)) std::cout << "drop\n";
            else {
                char b[96];
                snprintf(b, sizeof b, "%.6f %.6f\n", px, py);
                std::cout << b;
            }
        }
        return 0;
    }

    if (mode == "profile") {
        std::string text((std::istreambuf_iterator<char>(std::cin)), std::istreambuf_iterator<char>());
        Profile p;
        std::string warn;
        profile_from_text(text, p, warn);
        if (!warn.empty()) fprintf(stderr, "%s", warn.c_str());
        std::cout << profile_to_text(p, "test");
        return 0;
    }

    auto readxyt = [&](double& x, double& y, double& tms) {
        auto t = split_ws(line);
        if (t.size() < 3) return false;
        x = strtod(t[0].c_str(), nullptr);
        y = strtod(t[1].c_str(), nullptr);
        tms = strtod(t[2].c_str(), nullptr);
        return true;
    };
    auto ticks = [](double ms) { return int64_t(ms * double(qpf()) / 1000.0); };

    if (mode == "filters" || mode == "quiet") {
        Profile p;
        if (mode == "filters") p.antichatterOn = p.smoothOn = p.radialOn = true;
        else {
            p.quietOn = true;
            p.quietK = arg(2, 5);
            p.quietPower = arg(3, 2);
            p.quietAuto = argc > 5 && std::string_view(argv[5]) == "auto";
        }
        const double sigma = arg(4, 0.02);
        Filters f;
        f.configure(p);
        double x, y, tms;
        while (std::getline(std::cin, line)) {
            if (!readxyt(x, y, tms)) continue;
            f.apply(x, y, ticks(tms), sigma);
            char b[96];
            snprintf(b, sizeof b, "%.6f %.6f\n", x, y);
            std::cout << b;
        }
        return 0;
    }

    if (mode == "noise") {
        NoiseModel nm;
        double lastT = -1;
        while (std::getline(std::cin, line)) {
            auto t = split_ws(line);
            if (t.size() < 5) continue;
            double x = strtod(t[0].c_str(), nullptr), y = strtod(t[1].c_str(), nullptr);
            int pr = atoi(t[2].c_str()), hv = atoi(t[3].c_str());
            double ts = strtod(t[4].c_str(), nullptr);
            double dt = lastT < 0 ? 0 : ts - lastT;
            lastT = ts;
            nm.feed(x, y, NoiseModel::bucket(uint16_t(pr), uint8_t(hv)), dt);
        }
        for (int b = 0; b < NoiseModel::kBuckets; b++)
            if (nm.n[b] > 0) printf("%d %.0f %.3f\n", b, nm.n[b].load(), nm.sigma(b) * 1000.0);
        printf("period %.4f\n", nm.periodMs);
        return 0;
    }

    if (mode == "radialfollow") {
        RadialFollow rf;
        rf.configure(arg(2, 1), arg(3, 0), arg(4, 0.95), arg(5, 1), arg(6, 0));
        double x, y, tms;
        while (std::getline(std::cin, line)) {
            if (!readxyt(x, y, tms)) continue;
            float fx = float(x), fy = float(y);
            rf.filter(fx, fy, tms);
            printf("%.6f %.6f\n", double(fx), double(fy));
        }
        return 0;
    }

    if (mode == "devocub") {
        Devocub dc;
        dc.configure(float(arg(2, 2)), float(arg(3, 1000)), float(arg(4, 3)), float(arg(5, 1)), float(arg(6, 0)),
                     float(arg(7, 1)), arg(8, 0) != 0, float(arg(9, 1.1)), float(arg(10, 1)), float(arg(11, 3)),
                     float(arg(12, 0.3)));
        while (std::getline(std::cin, line)) {
            auto t = split_ws(line);
            if (t.empty()) continue;
            if (t[0] == "r" && t.size() >= 3) dc.consume(float(strtod(t[1].c_str(), nullptr)), float(strtod(t[2].c_str(), nullptr)));
            else if (t[0] == "t") {
                float ox, oy;
                dc.tick(ox, oy);
                printf("%.6f %.6f\n", double(ox), double(oy));
            }
        }
        return 0;
    }

    fprintf(stderr, "unknown mode %s\n", mode.c_str());
    return 2;
}
