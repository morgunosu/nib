// a tablet profile: area, bindings, filters. stored as plain text, one "key value..." per line.
#pragma once
#include "common.h"
#include "devices.h"

namespace nib {

enum class ActKind : uint8_t { none, mouse, key };

struct Action {
    ActKind kind = ActKind::none;
    uint8_t mouse = 0;  // 1 left, 2 right, 3 middle, 4 x1, 5 x2
    uint8_t nkeys = 0;
    uint8_t vk[4] = {};
};

std::string action_to_text(const Action& a);
bool action_from_text(std::string_view text, Action& out);  // "none" | "mouse left" | "key Z" | "key LCtrl+Z"

struct Area {
    double w = 0, h = 0;  // size
    double x = 0, y = 0;  // center
    double rot = 0;       // degrees, tablet only
};

inline constexpr int kMaxAux = 24;
inline constexpr int kMaxPen = 3;

struct Profile {
    Area tablet;   // mm
    Area display;  // px, relative to the top-left of the virtual desktop
    bool clip = true;
    bool limit = false;
    bool lock = true;  // ui only: keep tablet area at the display aspect ratio

    bool useCursorPos = false;  // standalone pointer moves only
    double tipThreshold = 1.0;  // percent of max pressure
    Action tip, eraser, pen[kMaxPen], aux[kMaxAux];

    // filters run in this order: quiet -> antichatter -> smooth -> radial
    bool quietOn = false, quietAuto = false;
    double quietK = 5.0, quietPower = 2.0;  // radius = k x measured noise
    bool antichatterOn = false;
    double antichatterMm = 0.5, antichatterPower = 2.0;
    bool smoothOn = false;
    double smoothMs = 2.0;
    bool radialOn = false;
    double radialMm = 0.3, radialRecenterMs = 0.0;

    // ports of community filters, after nib's own ones
    bool rfOn = false;  // AbstractQbit's Radial Follow (tablet space)
    double rfOuter = 1.0, rfInner = 0.0, rfSmoothing = 0.95, rfKnee = 1.0, rfLeak = 0.0;

    // output-rate stage: one of them drives the cursor at its own Hz between tablet reports
    bool dcOn = false;  // Devocub antichatter
    double dcLatency = 2, dcHz = 1000, dcStrength = 3, dcMultiplier = 1, dcOffsetX = 0, dcOffsetY = 1;
    bool dcPredict = false;
    double dcPStrength = 1.1, dcPSharpness = 1, dcPOffsetX = 3, dcPOffsetY = 0.3;
    bool rsOn = false, rsImmediate = false;  // resample: 0 = interpolate (1 report of lag), 1 = extrapolate (no lag)
    double rsHz = 1000, rsPredict = 0.5;
};

Profile profile_default(const TabletSpec& d, double screenW, double screenH);
std::string profile_to_text(const Profile& p, std::string_view tabletName);
// unknown keys and bad values are skipped and described in `warnings`
bool profile_from_text(std::string_view text, Profile& p, std::string& warnings);

} // namespace nib
