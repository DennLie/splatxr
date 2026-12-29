#if defined(SPLATXR_FIELD_OPTICS)
#define SPLATXR_ACCENT_ACTIVE

// Optics programs 37 to 42. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 37. Lens
// Fixed warped glass facets swap convergence every beat. Mids stagger the focus.
// The quartic aperture brings displacement and its gradient to zero at each seam.
FieldSample Accent37(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 freq = float3(.10, -.08, .08);
    float3 skew = float3(.24, .20, -.10);
    float u = dot(q, freq);
    float3 grid = .375 * q + .5 + .5 * skew * FieldSin(u);
    float3 seed = FieldSeed(floor(grid));
    float3 d = 2.0 * frac(grid) - 1.0;
    float3 lens = d * d * (1.0 + .48 * seed);
    float aperture = saturate(1.0 - dot(lens, d * d));
    float lag = (.05 + .15 * music.y) * (seed.z - .5);
    float focus = FieldSin(.5 * t + .25 + lag) * (seed.x < .5 ? 1.0 : -1.0);
    float strength = -focus * (.235 + .18 * music.x + .075 * music.w);
    float bend = strength * aperture * aperture;
    float3 warpGrad = FieldSlope(u) * freq;
    float3 grad = -8.0 * strength * aperture * lens * d;
    FieldShear(f, d, bend, .75 * grad + dot(skew, grad) * warpGrad);
    FieldShear(f, skew, 0.0, bend * warpGrad);
    f.dx.x += .75 * bend;
    f.dy.y += .75 * bend;
    f.dz.z += .75 * bend;
    float rim = FieldBand(3.0 * (aperture - .50 - .14 * focus));
    f.hue = .5 + .47 * focus * (aperture - rim);
    f.glow = .20 + .18 * aperture + (.27 + .08 * music.z) * rim;
    return f;
}

// 38. Moire
// Two broad gratings tilted across the scan briefly slide apart.
// In-phase slats lift together, opposing slats separate along the tilt.
FieldSample Accent38(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 a = float3(.426, .12, .432);
    float3 b = float3(.534, -.12, .288);
    float pulse = FieldBand(3.2 * (frac(.5 * t + .5) - .5)) * (.58 + .42 * music.w);
    float slide = .07 * FieldSin(.125 * t) + .05 * music.y + .09 * pulse;
    float u = dot(a, q) - slide;
    float v = dot(b, q) + slide;
    float leftSlat = FieldSin(u);
    float rightSlat = FieldSin(v);
    float3 du = FieldSlope(u) * a;
    float3 dv = FieldSlope(v) * b;
    float3 lift = float3(-.48, -.6, .64) * (.078 + .058 * music.x);
    float3 spread = float3(-.36, .8, .48) * (.042 + .098 * pulse);
    FieldShear(f, lift, leftSlat + rightSlat, du + dv);
    FieldShear(f, spread, leftSlat - rightSlat, du - dv);
    float alignment = FieldSin(u - v + .25);
    float overlap = .25 * (1.0 + leftSlat) * (1.0 + rightSlat);
    f.hue = .5 + .29 * alignment + .10 * (leftSlat + rightSlat);
    f.glow = .24 + .10 * alignment + (.45 + .18 * music.z) * overlap;
    return f;
}

// 39. NeonCut
// A white arc climbs diagonal seams. The curled lips open behind it,
// glow copper at full separation and ease back together as they cool.
FieldSample Accent39(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(.48, -.80, .36);
    float3 travel = float3(.0838, .132, .1816);
    float d = 2.0 * frac(.5 * dot(q, across) + .5) - 1.0;
    float age = frac(frac(.25 * t) + .25 - dot(q, travel) - .08 * d * d) - .375;
    float rate = age < 0.0 ? 3.8 : 1.72;
    float x = age * rate;
    float tail = saturate(1.0 - x * x);
    float wake = tail * tail;
    float s = clamp(4.0 * d, -1.0, 1.0);
    float side = s * (1.5 - .5 * s * s);
    float edge = 1.0 - d * d;
    float fold = side * edge * edge;
    float slope = edge * (6.0 * (1.0 - s * s) * edge - 4.0 * d * side);
    float3 curl = across * (.12 + .105 * music.x + .03 * music.w)
                + float3(-.6, 0, .8) * (.03 + .11 * music.y);
    float3 grad = across * (slope * wake)
                + (travel + .16 * d * across) * (4.0 * fold * tail * x * rate);
    FieldShear(f, curl, fold * wake, grad);
    float arc = FieldBand((age + .125) * 7.0) * FieldBand(1.65 * d);
    float rim = FieldBand(3.6 * abs(d) - 1.0) * wake;
    f.shrink = .32 * FieldBand(2.5 * d) * wake;
    f.hue = .03 + .94 * lerp(edge * edge * wake, .5, arc);
    f.glow = .08 + .92 * lerp((.71 + .21 * music.z) * rim, 1.0, arc);
    return f;
}

// 40. Radar
// Radar sweeps the anchored vertical axis every eight beats.
// The leading beam lifts the surface. Stationary clusters linger in its wake.
FieldSample Accent40(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 beam = FieldOrbit(.125 * t + .25);
    beam *= rsqrt(max(dot(beam, beam), .5));
    float2 trailing = float2(beam.y, -beam.x);
    float invRadius = rsqrt(dot(q.xz, q.xz) + .64);
    float2 u = q.xz * invRadius;
    float forward = max(0.0, dot(u, beam));
    float focus = 3.15 - .75 * music.z;
    float lag = focus * dot(u, trailing);
    float edge = saturate(1.0 - lag * lag);
    float ridge = forward * edge;
    float lift = .115 + .155 * music.x;
    float2 slope = 2.0 * lift * ridge * (edge * beam - 2.0 * forward * lag * focus * trailing);
    slope = (slope - u * dot(u, slope)) * invRadius;
    FieldShear(f, float3(0, 1, 0), lift * ridge * ridge, float3(slope.x, 0, slope.y));
    float3 grid = q * float3(.63, .78, .63);
    float3 d = frac(grid) - .5 + .22 * (FieldSeed(floor(grid)) - .5);
    float spot = saturate(1.0 - 6.75 * dot(d, d));
    float wake = forward * FieldBand(min(0.0, lag)) * lerp(forward, 1.0, music.y);
    float echo = wake * spot;
    f.hue = .09 + .32 * wake + .22 * ridge + .29 * echo;
    f.glow = .06 + .36 * wake + .29 * ridge + .28 * echo;
    return f;
}

// 41. Caustics
// Sunlight refracted by two drifting swells. Each curved filament bends
// the scan along its own ray, lifting warm focal points where rays meet.
FieldSample Accent41(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float cycle = frac(t * .015625);
    float3 a = float3(.094, .018, -.133);
    float3 b = float3(.163, -.043, .061);
    float swell = dot(q, a) + 2.0 * cycle;
    float tide = dot(q, b) - cycle + .31;
    float3 east = float3(.180, .048, .045);
    float3 north = float3(-.052, -.032, .162);
    float u = dot(q, east) - 3.0 * cycle + .128 * FieldSin(swell);
    float v = dot(q, north) + 2.0 * cycle + .108 * FieldSin(tide) + .194;
    float3 du = east + (.128 * FieldSlope(swell)) * a;
    float3 dv = north + (.108 * FieldSlope(tide)) * b;
    float x = FieldSin(u);
    float z = FieldSin(v);
    float p = 1.0 - x * x;
    float r = 1.0 - z * z;
    FieldShear(f, float3(.077 + .039 * music.y, .076 + .038 * music.x, .020),
               p * p, (-4.0 * x * p * FieldSlope(u)) * du);
    FieldShear(f, float3(-.028, .067 + .050 * music.x, .070 + .026 * music.z),
               r * r, (-4.0 * z * r * FieldSlope(v)) * dv);
    float focus = (p * p) * (r * r);
    float net = p * p + r * r - focus;
    f.hue = .075 + .65 * net + .27 * focus;
    f.glow = .14 + (.57 + .08 * music.z) * net + (.14 + .065 * music.w) * focus;
    return f;
}

// 42. Cyanotype
// An oblique exposure lifts each cyanotype from depth. The pale frame
// develops after the cross while the paper curls against pinned margins.
FieldSample Accent42(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 toward = float3(.60, 0, -.80);
    float3 along = float3(.80, 0, .60);
    float3 up = float3(0, .90, 0);
    float2 p = 2.0 * frac(float2(.35 * dot(q, along), .45 * q.y) + .5) - 1.0;
    float2 r = p * p;
    float2 paper = 1.0 - r * r;
    float mask = paper.x * paper.y;
    float2 dm = -8.0 * mask * paper.yx * p * r;
    float3 grad = (.70 * dm.x) * along + dm.y * up;
    float curl = .06 + .14 * music.y;
    float phase = frac(.25 * t) - .18 * dot(q, toward) - curl * r.y;
    float3 slope = -.18 * toward - (2.0 * curl * p.y) * up;
    float exposure = .5 + .5 * FieldSin(phase);
    float develop = .5 + .5 * FieldSin(phase - .16);
    float lift = .13 + .085 * music.x + .032 * music.w;
    float3 axis = lift * (toward + float3(0, .56, 0));
    FieldShear(f, axis, mask * mask * develop,
        grad * develop + (.5 * mask * mask * FieldSlope(phase - .16)) * slope);
    float2 a = abs(p);
    float edge = max(a.x, a.y);
    float bars = FieldBand(min(a.x, a.y) * (4.8 - 1.65 * music.z)) * FieldBand(max(0.0, edge - .47) * 2.0);
    float rim = FieldBand((edge - .74) * 4.7);
    float ink = max((.25 + .75 * exposure) * bars, (.25 + .75 * develop) * rim);
    f.hue = .06 + .24 * mask * develop + .66 * ink;
    f.glow = .12 + .21 * mask * exposure + .65 * ink;
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent37(q, t, music);
    else if (slot < 1.5) result = Accent38(q, t, music);
    else if (slot < 2.5) result = Accent39(q, t, music);
    else if (slot < 3.5) result = Accent40(q, t, music);
    else if (slot < 4.5) result = Accent41(q, t, music);
    else result = Accent42(q, t, music);
    return result;
}
#endif
