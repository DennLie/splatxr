// Local fields for the packed scan. No per-eye uniforms, frame counters or draw IDs.
// Each keyword compiles one family. Program selection is uniform per draw.
#ifndef SPLATXR_FIELD_INCLUDED
#define SPLATXR_FIELD_INCLUDED

float4 _SplatFieldOrigin; // Scan-local origin after material scale, inverse length scale
float4 _SplatFieldEye;    // Current cyclopean eye in scan space, world units per local unit
float4 _SplatFieldClock;  // Continuous beats, program within family, mix, inverse squared mask radius
float4 _SplatFieldSignal; // Bass, middle, high, onset
float4 _SplatFieldCool;
float4 _SplatFieldMid;
float4 _SplatFieldWarm;
float4x4 _SplatFieldClip;
float4 _SplatFieldShift;  // Current minus sorting eye, squared length in w. Zero for a fresh order.
float4 _SplatQuietZone;   // Unit world up in scan space, protected horizontal radius in metres

float4 _SplatMotionGrid;  // Optional inverse motion scale and fixed room blend, zw reserved

#include "WingKinematics.cginc"

// This is a cylinder about the live cyclopean position, including behind
// the viewer and directly above and below them. Never use view direction.
float QuietClearance(float3 ray)
{
    float3 up = _SplatQuietZone.xyz;
    return length(ray - up * dot(ray, up)) * _SplatFieldEye.w - _SplatQuietZone.w;
}

// Frobenius norm is an upper bound for the longest Gaussian axis.
// The footprint covers sqrt(8) standard deviations before raster trimming.
float FieldExtent(float3x3 factor, float scale)
{
    float sum = dot(factor[0], factor[0]) + dot(factor[1], factor[1]) + dot(factor[2], factor[2]);
    return sqrt(8.0 * sum) * abs(scale) * _SplatFieldEye.w;
}

// Keep the cell coordinates and flight seed anchored in the scan even
// when a player moves the region that responds to the music.
float FieldMask(float3 relative)
{
    float3 delta = relative - float3(_SplatFieldCool.w, _SplatFieldMid.w, _SplatFieldWarm.w);
    return saturate(1.0 - dot(delta, delta) * _SplatFieldClock.w);
}

// Compact periodic oscillator and its exact derivative, in cycles.
float FieldSin(float cycles)
{
    float x = 2.0 * frac(cycles + .5) - 1.0;
    return 4.0 * x * (1.0 - abs(x));
}

float FieldSlope(float cycles)
{
    return 8.0 * (1.0 - 2.0 * abs(2.0 * frac(cycles + .5) - 1.0));
}

float2 FieldOrbit(float cycles)
{
    return float2(FieldSin(cycles + .25), FieldSin(cycles));
}

// Stable spatial cells across sorting, view changes and LoD levels.
float3 FieldSeed(float3 cell)
{
    uint3 u = asuint(int3(cell));
    uint v = (u.x * 1597334677u) ^ (u.y * 3812015801u) ^ (u.z * 2798796415u) ^ 2246822519u;
    v = (v ^ (v >> 16)) * 3266489917u;
    v ^= v >> 13;
    return float3(v & 1023u, (v >> 10) & 1023u, (v >> 20) & 1023u) * (1.0 / 1024.0);
}

float FieldBand(float x)
{
    float w = saturate(1.0 - x * x);
    return w * w;
}

struct FieldSample
{
    float3 offset;
    // Rows of the rest-space displacement gradient. Within a rigid cell
    // they are zero. Continuous waves shear the actual Gaussian basis.
    float3 dx, dy, dz;
    float shrink;
    float hue;
    float glow;
};

void FieldShear(inout FieldSample f, float3 axis, float displacement, float3 gradient)
{
    f.offset += axis * displacement;
    f.dx += axis.x * gradient;
    f.dy += axis.y * gradient;
    f.dz += axis.z * gradient;
}

void FieldRipple(inout FieldSample f, float3 offset, float phase, float3 gradient)
{
    FieldShear(f, offset, FieldSin(phase), FieldSlope(phase) * gradient);
}

// Each program changes pigment in linear light and reshapes the actual
// three-dimensional Gaussian. Orient the brush on its broad face. All
// operations use the rest point and share the same stereo frame.
struct PaintSample
{
    float3 rgb;
    float3 brush;
    float lengthGain, narrow;
};

// The compute importer scans dependencies without per-kernel keywords.
// Keep includes unconditional and guard the code inside each file, or
// editing a family can leave a stale prepared projection in the cache.
#include "SplatXRFieldMechanics.cginc"
#include "SplatXRFieldNature.cginc"
#include "SplatXRFieldOptics.cginc"
#include "SplatXRFieldStage.cginc"
#include "SplatXRFieldSculpture.cginc"
#include "SplatXRFieldResonance.cginc"
#include "SplatXRFieldStudio.cginc"
#include "SplatXRFieldCanvas.cginc"
#include "SplatXRFieldKinetic.cginc"
#include "SplatXRFieldEarth.cginc"
#include "SplatXRFieldSpace.cginc"
#include "SplatXRFieldSwarm.cginc"
#include "SplatXRFieldBand.cginc"
#include "SplatXRFieldIllusion.cginc"
#include "SplatXRFieldCity.cginc"
#include "SplatXRFieldPhysics.cginc"

#if defined(SPLATXR_PAINT_ACTIVE)
float4 EvaluateBrush(float3 position, float3 color, float quiet, float3x3 factor,
    out float3 axis, out float grow, out float tighten)
{
    float3 relative = position - _SplatFieldOrigin.xyz;
    float3 q = relative * _SplatFieldOrigin.w;
    float mask = FieldMask(relative);
    float amount = _SplatFieldClock.z * mask * mask;
    float3 rgb = GammaToLinearSpace(saturate(color));
    float luma = dot(rgb, float3(.2126, .7152, .0722));
    float3 grain = FieldSeed(floor(clamp(q, -32768.0, 32768.0) * 32.0));
    // Inside the quiet cylinder, keep only the stationary pigments.
    float motion = 1.0 - quiet;
    PaintSample paint = PaintProgram(q, rgb, luma, grain, _SplatFieldSignal * motion);

    // L L^T times the brush direction suppresses the normal of a thin
    // surface. Limit length gain before a stroke can reach the quiet zone.
    axis = mul(factor, mul(paint.brush, factor));
    axis *= rsqrt(max(dot(axis, axis), 1.0e-24));
    grow = clamp(paint.lengthGain, 0.0, 1.1) * (amount * motion);
    tighten = clamp(paint.narrow, 0.0, .42) * (amount * motion);
    return float4(LinearToGammaSpace(saturate(paint.rgb)), amount);
}
#endif

FieldSample FieldProgram(float3 q)
{
    FieldSample f = (FieldSample)0;
    float t = _SplatFieldClock.x;
    float index = _SplatFieldClock.y;
    float bass = _SplatFieldSignal.x;
    float mid = _SplatFieldSignal.y;
    float high = _SplatFieldSignal.z;
    float beat = _SplatFieldSignal.w;
    float drive = max(bass, beat);
    // The final envelope is applied once, after spatial evaluation.
#if defined(SPLATXR_FIELD_FLOW)
    UNITY_BRANCH if (index < .5) // A shock runs out from the selected point.
    {
        float r = sqrt(dot(q, q) + .008);
        float3 n = q / r;
        float phase = .30 * r - .5 * t;
        float k = FieldSin(phase);
        float crest = .5 + .5 * k;
        float h = (.24 + .18 * drive) * crest * crest;
        // A broad rising lip gives the center of the wave a silhouette.
        FieldShear(f, float3(.15, 1, .10), h, (.24 + .18 * drive) * crest * FieldSlope(phase) * .30 * n);
        f.hue = .5 + .5 * FieldSin(phase - .16);
        f.glow = crest * crest;
    }
    else if (index < 1.5) // Two crossing breakers with a transverse undertow.
    {
        float3 a = float3(.22, 0, .13);
        float3 b = float3(-.14, 0, .29);
        float u = dot(a, q) - .25 * t;
        float v = dot(b, q) - .375 * t;
        FieldRipple(f, float3(0, .19 + .10 * bass, 0), u, a);
        FieldRipple(f, float3(.085, .12 * mid, 0), v, b);
        f.hue = .5 + .5 * FieldSin(u + .13);
        f.glow = saturate(.35 + .5 * FieldSin(u) + .18 * FieldSin(v));
    }
    else if (index < 2.5) // Independent height bands in a room-size equalizer.
    {
        float lane = floor(q.x * 3.2);
        float3 seed = FieldSeed(float3(lane, 0, floor(q.z * 1.2)));
        float weight = seed.x < .33 ? bass : (seed.x < .67 ? mid : high);
        float rise = .5 + .5 * FieldSin(t * .5 + seed.y);
        float level = (.34 + .66 * weight) * (.19 + .81 * rise);
        f.offset = float3(0, .44 * level - .07, 0);
        f.hue = seed.x;
        f.glow = saturate(level + .42 * FieldBand((frac(q.y * 3.2) - .86) * 12));
    }
    else if (index < 3.5) // Double contraction. The two sides close around a raised heart.
    {
        float3 axis = q * rsqrt(dot(q, q) + .6);
        float u = t - .055 * dot(q, q) / (1.0 + .22 * dot(q, q));
        float a = FieldBand((frac(u + .3) - .42) * 4.4);
        float b = FieldBand((frac(u + .3) - .77) * 6.0);
        f.offset = axis * (.39 * a - .24 * b) + float3(-axis.x, .08, 0) * (.20 * b);
        // Keep both contractions in phase. The color crest moves across
        // equal-radius surfaces so a whole wall never peaks in unison.
        float phase = u - dot(q, float3(.165, .11, -.145));
        float w = FieldBand((frac(phase + .3) - .42) * 3.2);
        f.hue = .29 + .53 * w + .16 * (a - b);
        f.glow = .23 + .31 * w + .16 * max(a, b);
    }
    else if (index < 4.5) // Long folded aurora curtains, pinned at different heights.
    {
        float u = .09 * q.y + .125 * t;
        float v = .20 * q.x + .21 * q.z - .25 * t + .14 * FieldSin(u);
        float3 g = float3(.20, .0126 * FieldSlope(u), .21);
        FieldRipple(f, float3(.24 + .08 * mid, 0, .08), v, g);
        FieldRipple(f, float3(0, .11, 0), u, float3(0, .09, 0));
        f.hue = .5 + .5 * FieldSin(u + .23 * FieldSin(v));
        f.glow = (.26 + .74 * FieldBand(1.45 * FieldSin(v + .13))) * (.82 + .18 * high);
    }
    else // Interference of two skewed, breathing contours.
    {
        float3 a = float3(.21, .22, -.13);
        float3 b = float3(-.32, .17, .11);
        float u = dot(q, a) - t * .25;
        float v = dot(q, b) + t * .375;
        FieldRipple(f, float3(.105, -.14, .04), u, a);
        FieldRipple(f, float3(.095, .11, -.03), v, b);
        float ink = FieldSin(u) + FieldSin(v);
        f.hue = .5 + .5 * FieldSin(.41 * ink - .25 * t);
        f.glow = .24 + .76 * FieldBand(1.4 * FieldSin(.57 * ink + .125 * t));
    }
#elif defined(SPLATXR_FIELD_CELLS)
    // All hashes are tied to the undeformed scan. Let each cell follow a
    // continuous trajectory, fading at birth and at the end of its flight.
    UNITY_BRANCH if (index < .5) // Voxel wave
    {
        float3 cell = floor(q * 7.0);
        float3 center = (cell + .5) / 7.0;
        float3 seed = FieldSeed(cell);
        float age = frac(.5 * t - .22 * length(center) - .07 * seed.x);
        float jump = FieldBand((age - .34) * 2.95);
        float h = jump * (.21 + .15 * drive + .09 * seed.y);
        f.offset = float3(.08 * (seed.y - .5) * jump, h, -.12 * jump);
        f.shrink = .24 * jump;
        f.offset += (center - q) * f.shrink;
        f.hue = seed.z * .52 + .46 * jump;
        f.glow = saturate(jump + .25 * high * seed.y);
    }
    else if (index < 1.5) // A mosaic folds into floating tiles then reassembles.
    {
        float3 cell = floor(q * 3.5);
        float3 center = (cell + .5) / 3.5;
        float3 d = q - center;
        float3 seed = FieldSeed(cell);
        float age = .25 * t + .13 * cell.y - .08 * cell.x;
        float lift = .5 + .5 * FieldSin(age);
        float side = seed.x < .5 ? -1.0 : 1.0;
        float2 rot = FieldOrbit(.16 * side * lift);
        float2 turn = rot.x * d.xy + rot.y * float2(-d.y, d.x);
        f.shrink = .42 * lift;
        f.offset = float3(turn - d.xy, 0) * (1.0 - f.shrink) - d * f.shrink;
        f.offset += float3(side * (.18 + .12 * drive), .19 * (seed.z - .5), -.12) * lift;
        f.hue = seed.z;
        f.glow = lift * (.55 + .45 * seed.x);
    }
    else if (index < 2.5) // Alternating tiles open gaps like a split shutter.
    {
        float3 tile = floor(q * 2.4);
        float side = 4.0 * frac(.5 * (tile.x + tile.y + tile.z)) - 1.0;
        float u = .25 * t + .025 * tile.x;
        float rise = FieldSin(u) * side;
        f.offset = float3(.21 * rise, .19 * FieldSin(u + .25) * side, -.12 * rise);
        f.shrink = .16 * abs(rise);
        f.hue = .5 + .5 * side;
        f.glow = saturate(.25 + .67 * abs(rise) + .08 * high);
    }
    else if (index < 3.5) // Pixel dust. Local eddies lift, drift and settle.
    {
        float3 pixel = floor(q * 19.0);
        float3 seed = FieldSeed(pixel);
        float age = frac(.25 * t - .15 * q.y + seed.x);
        float flight = FieldBand((age - .5) * 2.0);
        float2 gust = FieldOrbit(seed.z + .5 * age + .04 * q.z);
        f.offset = float3(.25 * gust.x, .25 + .23 * seed.z, .16 * gust.y - .075) * flight;
        f.shrink = (.26 + .43 * seed.y) * flight;
        f.hue = .28 * flight + .72 * seed.y;
        f.glow = flight * (.5 + .5 * high) + .30 * FieldBand((age - .24) * 6.0);
    }
    else if (index < 4.5) // Horizontal scan bands with continuous slip and return.
    {
        float row = floor(q.y * 8.0);
        float3 seed = FieldSeed(float3(row, 0, 7));
        float age = frac(.5 * t - .053 * row - seed.z * .17);
        float slip = FieldBand((age - .37) * 2.7);
        float direction = seed.x > .5 ? 1 : -1;
        f.offset = float3(direction * slip * (.32 + .13 * mid), .025 * slip, 0);
        f.hue = .5 + .5 * direction;
        f.glow = slip * (.55 + .45 * FieldBand((frac(.86 * q.x + direction * age) - .5) * 4.5));
    }
    else // Falling digital columns, with a bright leading cell.
    {
        float3 column = floor(float3(q.x, 0, q.z) * 8);
        float3 seed = FieldSeed(column);
        float age = frac((seed.y < .5 ? .25 : .5) * t + .28 * q.y + seed.x);
        float fall = FieldBand((age - .43) * 2.38);
        f.offset = float3(.025 * fall, -(.29 + .22 * seed.z) * fall, -.08 * fall);
        f.shrink = .33 * fall;
        f.hue = .5 + .5 * FieldSin(age - .25);
        f.glow = .45 * fall + .68 * FieldBand((age - .21) * 6.4);
    }
#elif defined(SPLATXR_FIELD_ORBIT)
    float inv = rsqrt(dot(q.xy, q.xy) + .09);
    float2 n = q.xy * inv;
    float2 side = float2(-n.y, n.x);
    float radius = rcp(inv);
    // Derivatives of the softened radial unit vector (and thus the
    // perpendicular field) at the Gaussian's center, including r = 0.
    float3 nx = inv * float3(1 - n.x * n.x, -n.x * n.y, 0);
    float3 ny = inv * float3(-n.x * n.y, 1 - n.y * n.y, 0);
    UNITY_BRANCH if (index < .5) // A cyclone with a counter-rotating outer wall.
    {
        float v = .25 * t - .16 * radius - .09 * q.z;
        float spin = FieldSin(v);
        float2 compass = FieldOrbit(.25 * t + .17 * radius);
        float speed = .25 + .16 * mid;
        float swirl = spin * speed;
        float pull = .065 * drive;
        float3 ds = FieldSlope(v) * speed * float3(-.16 * n, -.09);
        f.offset = float3(side * swirl - n * pull, 0);
        f.dx = side.x * ds - ny * swirl - nx * pull;
        f.dy = side.y * ds + nx * swirl - ny * pull;
        f.hue = .5 + .5 * dot(n, compass);
        f.glow = saturate(.19 + .56 * abs(spin) + .25 * dot(n, compass));
    }
    else if (index < 1.5) // Two opposing helical ribbons around a vertical axis.
    {
        float u = .26 * q.y + .25 * t;
        float2 rotor = FieldOrbit(u);
        float helix = dot(rotor, q.xz) * rsqrt(dot(q.xz, q.xz) + .16);
        f.offset = float3(rotor.x * helix, .36 * FieldSin(2 * u), rotor.y * helix) * (.28 + .14 * mid);
        f.hue = .5 + .5 * helix;
        f.glow = .18 + .82 * helix * helix;
    }
    else if (index < 2.5) // Binary tide
    {
        // A tilted tidal saddle turns at closest approach. Its wake trails outward.
        float3 east = float3(.8, 0, .6), normalAxis = float3(-.6, 0, .8);
        float invR = rsqrt(dot(q, q) + .25);
        float3 dir = q * invR;
        float2 sheet = float2(dot(east, dir), dir.y);
        float age = frac(.125 * t - .046875 * (rcp(invR) - .5));
        float a0 = (age - .265) * 4.1, a1 = (age - .495) * 3.0, a2 = (age - .746) * 4.5;
        float catchIn = FieldBand(a0), passBy = FieldBand(a1), wake = FieldBand(a2);
        float turn = age - .125 * FieldSin(age) + .0625;
        float2 axis = FieldOrbit(turn);
        float2 tide = float2(dot(axis, sheet), axis.y * sheet.x - axis.x * sheet.y);
        float crest = dot(sheet, tide);
        float grip = .12 + .06 * bass, swing = .255 + .075 * beat, trail = .075 + .048 * mid;
        float stretch = grip * catchIn + swing * passBy - trail * wake;
        float lean = .12 * catchIn - (.105 + .045 * high) * passBy + .074 * wake;
        float3 tangent = east * tide.x + float3(0, tide.y, 0);
        f.offset = stretch * tangent + normalAxis * (lean * crest);
        f.shrink = .076 * abs(crest) * passBy;
        f.hue = saturate(.43 + .48 * crest + .12 * wake);
        f.glow = saturate(.11 + (.35 * catchIn + .76 * passBy + .38 * wake) * (.22 + .78 * abs(crest)));

        // Differentiate the delayed strain including the moving principal axes.
        float3 du = (east - sheet.x * dir) * invR;
        float3 dv = (float3(0, 1, 0) - sheet.y * dir) * invR;
        float3 da = -.046875 * dir;
        float2 spin = float2(FieldSlope(turn + .25), FieldSlope(turn)) * (1.0 - .125 * FieldSlope(age));
        float3 dh = axis.x * du + axis.y * dv + dot(spin, sheet) * da;
        float3 dk = axis.y * du - axis.x * dv + (spin.y * sheet.x - spin.x * sheet.y) * da;
        float3 slope = -4.0 * float3(4.1 * a0, 3.0 * a1, 4.5 * a2)
                     * saturate(1.0 - float3(a0 * a0, a1 * a1, a2 * a2));
        float3 ds = dot(float3(grip, swing, -trail), slope) * da;
        float3 dl = dot(float3(.12, -.105 - .045 * high, .074), slope) * da;
        float3 depthGrad = crest * dl + lean * (sheet.x * dh + sheet.y * dk + tide.x * du + tide.y * dv);
        float3 alongGrad = stretch * dh + tide.x * ds;
        f.dx = east.x * alongGrad + normalAxis.x * depthGrad;
        f.dy = stretch * dk + tide.y * ds;
        f.dz = east.z * alongGrad + normalAxis.z * depthGrad;
    }
    else if (index < 3.5) // Six moving petals. Evaluate the harmonics without atan2.
    {
        float2 pair = float2(n.x * n.x - n.y * n.y, 2 * n.x * n.y);
        float2 triple = float2(pair.x * n.x - pair.y * n.y, pair.x * n.y + pair.y * n.x);
        float2 six = float2(triple.x * triple.x - triple.y * triple.y, 2 * triple.x * triple.y);
        float petal = dot(FieldOrbit(.25 * t), six);
        float bloom = FieldSin(.25 * radius - .50 * t);
        f.offset = float3(n * (.29 * petal + .11 * bloom), -.14 * petal);
        f.hue = .5 + .5 * petal;
        f.glow = saturate(.20 + .49 * petal + .40 * bloom);
    }
    else if (index < 4.5) // Crossing strings bow towards their crossing points.
    {
        float3 a = float3(.48, .24, .12);
        float3 b = float3(-.25, .48, .12);
        float u = dot(a, q) + t * .25;
        float v = dot(b, q) - t * .375;
        FieldRipple(f, float3(-.063, .126, 0), u, a);
        FieldRipple(f, float3(.142, .074, 0), v, b);
        float x = FieldBand(2.6 * FieldSin(u));
        float y = FieldBand(2.6 * FieldSin(v));
        f.hue = .5 + .5 * (x - y);
        f.glow = saturate(.14 + x + y);
    }
    else // Faceted crystal lattice. Neighboring prisms expand out of phase.
    {
        float3 cell = floor(float3(q.x + q.y, q.y - q.x, q.z) * 3);
        float3 seed = FieldSeed(cell);
        float u = .25 * t + .13 * cell.y + .087 * cell.x;
        float facet = FieldSin(u);
        float3 axis = normalize(float3(seed.x - .5, seed.y - .5, -.27));
        f.offset = axis * (.32 * facet);
        f.shrink = .20 * abs(facet);
        f.hue = .5 + .5 * facet;
        f.glow = pow(abs(facet), 4.0) * (.55 + .45 * seed.z);
    }
#elif defined(SPLATXR_FIELD_BURST)
    float3 cell = floor(q * 10.0);
    float3 seed = FieldSeed(cell);
    UNITY_BRANCH if (index < .5) // A pair of comets with a moving wake.
    {
        float2 axis = FieldOrbit(.25 * t + .045 * q.z);
        float2 d = q.xy * rsqrt(dot(q.xy, q.xy) + .16);
        float head = dot(axis, d);
        float trail = abs(head);
        float flame = trail * trail * trail * trail;
        f.offset = float3(float2(-axis.y, axis.x) * (.44 * flame * head), -.08 * flame);
        f.hue = .5 + .5 * head;
        f.shrink = .24 * flame;
        f.glow = flame;
    }
    else if (index < 1.5) // Arcing fountain jets.
    {
        float lane = floor(q.x * 2.2);
        float age = frac(.25 * t + .093 * lane + .093 * seed.x - .10 * q.z);
        float fan = FieldSin(.0625 * lane);
        float lift = 4 * age * (1.0 - age);
        f.offset = float3(.29 * fan * (age + .3), .30 + .18 * seed.y, .15 * FieldSin(age)) * lift;
        f.shrink = .28 * lift;
        f.hue = saturate(.5 + .35 * fan + .15 * seed.z);
        f.glow = lift * (.53 + .47 * seed.z);
    }
    else if (index < 2.5) // Single expanding shell with a contraction before the drop.
    {
        float r = sqrt(dot(q, q) + .085);
        float3 n = q / r;
        float age = frac(.25 * t - .075 * r);
        float blast = FieldBand((age - .56) * 2.36);
        float charge = FieldBand((age - .135) * 7.5);
        f.offset = n * (.53 * blast - .22 * charge);
        f.shrink = .36 * blast;
        f.hue = .5 + .5 * FieldSin(r * .33 - age);
        f.glow = saturate(FieldBand((age - .37) * 5) + .52 * blast + .26 * charge);
    }
    else if (index < 3.5) // Staggered starbursts in neighboring pockets.
    {
        float3 site = floor((q + .93) * .54);
        float3 jitter = FieldSeed(site);
        float3 d = q + .93 - (site + .3 + .4 * jitter) * (1.0 / .54);
        float r = sqrt(dot(d, d) + .015);
        float age = frac(.25 * t + jitter.y + .032 * seed.z - .09 * r);
        float spark = FieldBand((age - .43) * 2.37);
        float3 launch = d / r + .26 * (seed - .5);
        f.offset = (.31 + .21 * seed.x) * spark * launch;
        f.offset.y -= .30 * age * age * spark;
        f.shrink = (.17 + .53 * seed.y) * spark;
        f.hue = saturate(.75 * jitter.x + .25 * seed.z);
        f.glow = saturate(spark * (.55 + .5 * seed.x) + .45 * FieldBand((age - .2) * 7));
    }
    else if (index < 4.5) // Slanted chunks split, tumble and lock into place.
    {
        float3 tile = floor(float3(q.x + .42 * q.y, q.y - .23 * q.z, q.z) * 3.6);
        float3 id = FieldSeed(tile);
        float age = frac(.25 * t - .085 * tile.y - .32 * id.x);
        float fall = FieldBand((age - .50) * 2.0);
        float3 velocity = float3(2 * id.x - 1, 1.35 - 2.5 * age, .35 * id.y - .46);
        f.offset = velocity * (.43 * fall);
        f.shrink = .51 * fall;
        f.hue = .24 + .7 * id.z;
        f.glow = fall * (.45 + .55 * id.x);
    }
    else // Myriad independent spirals, intact scan between motes.
    {
        float age = frac(.125 * t + seed.x);
        float trail = FieldBand((age - .5) * 2.0);
        float2 orbit = FieldOrbit(age * 2.0 + seed.y);
        float pick = smoothstep(.35, .9, seed.z);
        f.offset = float3(orbit.x * .31, .46 * age + .09 * orbit.y, orbit.y * .21) * (pick * trail);
        f.shrink = .45 * pick * trail;
        f.hue = seed.y;
        f.glow = pick * trail;
    }
#elif defined(SPLATXR_ACCENT_ACTIVE)
    f = AccentProgram(q, t, _SplatFieldSignal);
#endif
    f.hue = saturate(f.hue);
    f.glow = saturate(f.glow);
    return f;
}

// The field maps each original center onto the sphere of its sort key.
// This preserves the shared radial order. It does not promise per-eye
// transparency ordering or a rigid physical surface.
struct SplatField
{
    float3 offset;
    float3 sourceSlope, movedUnit, sphereSlope;
    float3 lightDelta; // From the depth constrained by the sort to the live lighting sample.
    float ratio;
    float3 dx, dy, dz;
    float shrink;
    float3 ink; // spatial weight, hue and crest intensity
    float quiet, calm;
    float clearance;
};

SplatField EvaluateField(float3 p, float extent)
{
    SplatField f = (SplatField)0;
    float3 rel = p - _SplatFieldOrigin.xyz;
    float mask = FieldMask(rel);
    float3 ray = p - _SplatFieldEye.xyz;
    float distance2 = max(dot(ray, ray), 1.0e-12);
    float dist = sqrt(distance2);
    float metres = dist * _SplatFieldEye.w;
    float nearFade = smoothstep(.70, 1.5, metres);
    UNITY_BRANCH if (_SplatQuietZone.w > 0.0)
    {
        f.clearance = max(0.0, QuietClearance(ray) - extent);
        f.quiet = 1.0 - smoothstep(0.0, 1.35, f.clearance);
        f.calm = _SplatFieldClock.z * mask * mask;
    }
#if defined(SPLATXR_PAINT_ACTIVE)
    f.calm = 0.0;
#else
    float4 clip = mul(_SplatFieldClip, float4(p, 1));
    // A material color must not travel across the wall as the user turns.
    // Only the geometric displacement needs a guard at the frustum edges.
    float2 ndc = abs(clip.xy) / max(clip.w, 1.0e-5);
    float2 edge = 1.0 - smoothstep(.76, 1.03, ndc);
    float border = edge.x * edge.y;
    float amount = _SplatFieldClock.z * mask * mask * nearFade;
    // Make the geometric gate a single product. FXC /Gfa can discard the
    // second condition of a compound branch in the Resonance variant.
    float motionAmount = amount * (1.0 - f.quiet);
    UNITY_BRANCH if (motionAmount > 0.0)
    {
        float invSize = _SplatMotionGrid.x > 0.0 ? _SplatMotionGrid.x : _SplatFieldOrigin.w;
        float room = saturate(_SplatMotionGrid.y);
#if defined(SXR_WING_PROGRAM)
        // The detached patch and the packed splat use one normalized rest space.
        // Fall back to the original field when the caller supplied no surface.
        bool sail = _SplatWingRoot.w != 0. && abs(_SplatFieldClock.y - SXR_WING_SLOT) < .25;
        FieldSample shape = (FieldSample)0;
        UNITY_BRANCH if (sail)
        {
            float3 raw = p / _ScaleFactor;
            float unit = silkSpan(raw);
            float3 q = (raw - _SplatWingRoot.xyz) / unit;
            float4 state;
            shape.offset = silkBend(SXR_WING_PROGRAM, q, _SplatFieldSignal, _SplatFieldClock.x, state);
            shape.shrink = state.x;
            shape.hue = state.y;
            shape.glow = saturate(state.z);
            invSize = rcp(unit * _ScaleFactor);
#if defined(SPLATXR_FIELD_CELLS)
            // Within a folding cell the derivative is R - I. Build its rows
            // from rotated basis vectors so the covariance follows the hinge.
            float3 residual, target;
            float2 spin;
            float hinge, edgeAmount;
            silkFold(q, _SplatFieldSignal, _SplatFieldClock.x, residual, target, spin, hinge, edgeAmount);
            float3 a = silkHinge(float3(1,0,0), spin);
            float3 b = silkHinge(float3(0,1,0), spin);
            float3 c = silkHinge(float3(0,0,1), spin);
            shape.dx = float3(a.x - 1., b.x, c.x);
            shape.dy = float3(a.y, b.y - 1., c.y);
            shape.dz = float3(a.z, b.z, c.z - 1.);
#endif
        }
        else shape = FieldProgram(rel * invSize);
#else
        FieldSample shape = FieldProgram(rel * invSize);
#endif
        float4 music = _SplatFieldSignal;
        float energy = saturate(dot(music, float4(.42, .37, .25, .48)));
        float response = amount * sqrt(energy);
#if defined(SXR_WING_PROGRAM)
        if (sail) response = amount * silkDrive(music);
#endif
#if defined(SPLATXR_FIELD_RESONANCE)
        // The last program drives only a small resonant sphere around the anchor.
        if (_SplatFieldClock.y > 4.5)
            response *= 1.0 - smoothstep(5.29, 7.29, dot(rel, rel) * invSize * invSize);
#endif
        f.ink = float3(response, shape.hue, shape.glow);
        // Suppress geometry if a teleport leaves the sorting eye outside
        // the safe intersection region. Color still follows the live view.
        border *= 1.0 - smoothstep(.09, .16, _SplatFieldShift.w / distance2);
        UNITY_BRANCH if (border > 0.0 && clip.w > 0.0)
        {
            float level = response * border * (1.0 - f.quiet) * (.75 + .25 * max(music.x, music.w));
            float3 d = shape.offset / invSize;
            // Keep room motion out of the near field. At the limit the angular
            // change of a ray stays below 0.091 radians before local hits.
            float limit = min(.09 * dist, .45 / _SplatFieldEye.w);
#if defined(SXR_WING_PROGRAM)
            if (sail) limit = silkLimit(dist, _SplatFieldEye.w, _ScaleFactor, ndc);
#endif
            // The grid is anchored in scan space. Only the envelope depends
            // on depth. Preserve the old maximum through 21 m and at the edges.
            UNITY_BRANCH if (room > 0.0)
            {
                float ramp = room * smoothstep(21.0, 32.0, metres) *
                    (1.0 - smoothstep(.67, .84, max(ndc.x, ndc.y)));
                float cap = .03 * min(metres, 80.0) / _SplatFieldEye.w;
                limit = lerp(limit, max(limit, cap), ramp);
            }
            float roomGain = 1.0 - .25 * room;
            float gain = level * roomGain * min(1.0, limit * rsqrt(max(dot(d, d), 1.0e-10)));
            float3 v = ray + gain * d;
            float invLength = rsqrt(max(dot(v, v), 1.0e-12));
            f.movedUnit = v * invLength;
            // Keep the intended ray at the live eye. Its positive intersection
            // with the sphere |p - sortingEye| fixes only the distance along it.
            // Here |shift| < .4 * dist, so b^2 is at least .2 * distance2.
            float3 shift = _SplatFieldShift.xyz;
            float along = dot(shift, f.movedUnit);
            float b = sqrt(max(distance2 + 2.0 * dot(shift, ray) + along * along, 1.0e-12));
            float travel = b - along;
            float invB = rcp(b);
            f.sourceSlope = (ray + shift) * invB;
            f.sphereSlope = (shift + f.movedUnit * travel) * invB;
            f.ratio = travel * invLength;
            f.lightDelta = (dist - travel) * f.movedUnit;
            // Subtract the unnormalized ray without losing precision for small displacements.
            f.offset = d * (gain * f.ratio) + ray * (f.ratio - 1.0);
            f.dx = shape.dx * gain;
            f.dy = shape.dy * gain;
            f.dz = shape.dz * gain;
            f.shrink = shape.shrink * response * border * (1.0 - f.quiet) * roomGain;
            if (_SplatQuietZone.w > 0.0)
                f.offset *= min(1.0, f.clearance * rsqrt(dot(f.offset, f.offset) + 1e-14) / _SplatFieldEye.w);
        }
    }
#endif
    return f;
}

#if defined(SPLATXR_FIELD_ACTIVE)
// The shared paint writer packs display-space RGBA, then a hemisphere
// direction (octahedral), growth and narrowing. The brush has no handedness.
uint _SplatPaintOffset;

float4 ResolvePaint(uint index, float3 position, float3 color, inout SplatField field, inout float3x3 factor)
{
    float4 pigment = 0.0;
#if !defined(SPLATXR_PAINT_ACTIVE)
    UNITY_BRANCH if (_SplatPaintOffset != 0u)
#endif
    {
        float3 axis;
        float grow, tighten;
#if defined(SPLATXR_PAINT_ACTIVE)
        pigment = EvaluateBrush(position, color, field.quiet, factor, axis, grow, tighten);
#else
        uint rgba = _SplatOrder[index + _SplatPaintOffset];
        uint shape = _SplatOrder[index + 2u * _SplatPaintOffset];
        pigment = float4(uint4(rgba, rgba >> 8u, rgba >> 16u, rgba >> 24u) & 255u) * (1.0 / 255.0);
        float2 xy = float2(uint2(shape, shape >> 8u) & 255u) * (2.0 / 255.0) - 1.0;
        axis = normalize(float3(xy, max(0.0, 1.0 - abs(xy.x) - abs(xy.y))));
        grow = float((shape >> 16u) & 255u) * (1.1 / 255.0);
        tighten = float(shape >> 24u) * (.42 / 255.0);
        // Retain a trace of the motion palette without hiding the picture.
        field.ink.x *= 1.0 - .78 * pigment.a;
#endif
        if (_SplatQuietZone.w > 0.0)
        {
            float extent = max(FieldExtent(factor, _ScaleFactor), 1.0e-6);
            float free = max(0.0, field.clearance - length(field.offset) * _SplatFieldEye.w);
            grow = min(grow, free / extent);
            field.clearance = max(0.0, field.clearance - grow * extent);
        }
        float3 stroke = mul(axis, factor) * (grow + tighten);
        factor = factor * (1.0 - tighten) + float3x3(axis.x * stroke, axis.y * stroke, axis.z * stroke);
    }
    return pigment;
}
#endif

// Apply the transpose Jacobian of the spherical reprojection. The local
// gain and masks are constant within an individual Gaussian. Rigid cells
// move as units. Rescale their covariance at flight apex.
float3 FieldJacobian(float3 row, SplatField f)
{
    float z = dot(row, f.movedUnit);
    // Differentiate the sphere constraint along the live ray. Both
    // slopes are divided by dot(final - sortingEye, movedUnit).
    float3 g = (row - f.sphereSlope * z) * f.ratio;
    float3 adjusted = g + g.x * f.dx + g.y * f.dy + g.z * f.dz;
    return (adjusted + f.sourceSlope * z) * (1.0 - f.shrink);
}

#if defined(SPLATXR_FIELD_ACTIVE)
// The same local shape serves both eyes. Build it once in the projection
// kernel. A vertex draw can add two radial derivatives to the same basis.
float3x3 FieldBasis(SplatField f)
{
    return float3x3(FieldJacobian(float3(1, 0, 0), f),
                    FieldJacobian(float3(0, 1, 0), f),
                    FieldJacobian(float3(0, 0, 1), f));
}

// Restrict the final support. A rotated paint stroke close to the quiet
// cylinder can grow again under spherical projection or a controller hit.
// Only call this for moving samples. A resting splat, including one that
// already overlaps the cylinder, must retain its authored covariance.
float3x3 FieldFootprint(float3x3 factor, float3x3 jacobian, float3 movedPosition)
{
    float3x3 shaped = mul(jacobian, factor);
    if (_SplatQuietZone.w > 0.0)
    {
        float free = max(0.0, QuietClearance(movedPosition - _SplatFieldEye.xyz));
        float extent = FieldExtent(shaped, _ScaleFactor);
        float cap = saturate(free * .99999 / max(extent, 1.0e-12));
        shaped *= cap;
    }
    return shaped;
}
#endif

// Apply the same gate after all hit, wave and palette operations. A beat
// cannot turn a nearby surface into a flash. Keep the underlying color
// and use only a slow 64-beat wash with a small absolute amplitude.
float3 FieldFinish(float3 pigment, float guard, float3 change, SplatField f)
{
    UNITY_BRANCH if (f.quiet > 0.0)
    {
        float slow = FieldSin(_SplatFieldClock.x * (1.0 / 64.0));
        float3 hue = float3(.60 + .35 * slow, .58, .60 - .35 * slow);
        float3 calm = (.012 * f.calm * guard) * ((1.0 - pigment) * hue - .32 * pigment);
        change = lerp(change, calm, f.quiet);
    }
    return change;
}

// Paint in linear light. Emissive rims retain a residual of the actual
// surface detail. Neither the blend mode nor authored alpha is changed.
float3 FieldColor(float3 pigment, float luminance, float guard, float3 ink)
{
    float3 result = 0.;
#if defined(SXR_WING_PROGRAM)
    UNITY_BRANCH if (_SplatWingRoot.w != 0. && abs(_SplatFieldClock.y - SXR_WING_SLOT) < .25 &&
        _SplatWingUsePalette < .5)
    {
        float4 patchValues = float4(0., ink.y, ink.z, saturate((ink.z - .48) * 2.));
        float3 tinted = silkPigment(SXR_WING_PROGRAM, pigment, patchValues, ink.x);
        result = (tinted - pigment) * guard;
    }
    else
#endif
    {
        // Crossing ribbons pick up the middle stop. Change their phase with
        // midrange energy, keeping brightness tied to the local wave crest.
        float split = saturate(ink.y + .14 * (_SplatFieldSignal.y - .5));
        float3 dye = lerp(_SplatFieldCool.xyz, _SplatFieldMid.xyz, smoothstep(.10,.47,split));
        dye = lerp(dye, _SplatFieldWarm.xyz, smoothstep(.53,.90,split));
        float peak = ink.z * ink.z;
        float rim = FieldBand((ink.z - .76) * 7.5);
        float3 shaded = (.045 + .17 * (1.0 - ink.z)) * pigment;
        float light = (.15 + .63 * peak + .33 * rim) + (.44 + .65 * ink.z) * saturate(luminance);
        float3 finish = saturate(shaded + light * dye + rim * .13 * _SplatFieldSignal.z);
        float weight = 1.0 - (1.0 - ink.x) * (1.0 - ink.x);
        result = (finish - pigment) * (guard * weight);
    }
    return result;
}
#endif
