#if defined(SPLATXR_FIELD_SCULPTURE)
#define SPLATXR_ACCENT_ACTIVE

// Sculpture programs 49 to 54. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 49. Turbulence
// Three slow currents bend smaller counterflows across their paths.
// Each axis moves only with the other two, keeping the field divergence-free.
FieldSample Accent49(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float loopTime = t * .015625;
    float3 broad = float3(.173, .157, .181);
    float3 fine = float3(.37, .33, .39);
    float3 p = broad * q.yzx + float3(.13, .46, .71) + frac(loopTime * float3(5, -7, 6));
    float3 flow = float3(FieldSin(p.x), FieldSin(p.y), FieldSin(p.z));
    float3 s = fine * q.zxy + frac(loopTime * float3(-13, 11, -15)) + .14 * flow;
    float3 eddy = float3(FieldSin(s.x), FieldSin(s.y), FieldSin(s.z));
    float3 drift = float3(.077 + .056 * music.x, .075 + .056 * music.y, .069 + .059 * music.x);
    float roll = .012 + .022 * music.z + .006 * music.w;
    f.offset = drift * flow + roll * eddy;

    float3 ds = roll * float3(FieldSlope(s.x), FieldSlope(s.y), FieldSlope(s.z));
    float3 dp = broad * (drift + .14 * ds) * float3(FieldSlope(p.x), FieldSlope(p.y), FieldSlope(p.z));
    ds *= fine;
    f.dx = float3(0, dp.x, ds.x);
    f.dy = float3(ds.y, 0, dp.y);
    f.dz = float3(dp.z, ds.z, 0);
    f.hue = .50 + .22 * flow.y - .15 * flow.x + .12 * eddy.z;
    f.glow = .23 + (.46 + .11 * music.w) * FieldBand(.72 * (flow.x - flow.z) + .37 * eddy.y);
    return f;
}

// 50. Fracture
// A travelling fault parts pairs of oblique rock plates along a sloping cut.
// Opposing faces slide out, trace the molten seam and settle back into place.
FieldSample Accent50(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(1.12, 1.32, 1.08) + q.yzx * float3(.46, -.37, -.28);
    float3 cell = floor(grid);
    float3 local = grid - cell;
    float cut = local.x + local.z + .40 * local.y - 1.20;
    float face = step(0.0, cut);
    float3 seed = FieldSeed(float3(2.0 * cell.x + face, cell.yz));
    float phase = frac(dot(cell, float3(.109375, .046875, -.078125))) + .0625 * seed.x;
    float age = (frac(.125 * t - phase) - .5) * 3.125;
    float gap = FieldBand(age);
    float pull = (2.0 * face - 1.0) * (.45 + .55 * music.x);
    float slip = (seed.y - .5) * (.06 + .10 * music.y) + .04 * age;
    float lift = (seed.z - .5) * (.07 + .04 * music.w);
    f.offset = gap * (float3(.11, .12, .11) * pull + float3(slip, lift, -slip));
    float seam = gap * FieldBand(5.0 * cut);
    f.shrink = .09 * gap;
    f.hue = .12 + .34 * gap + .49 * seam;
    f.glow = .17 + .20 * gap + (.18 + .16 * music.z) * seam;
    return f;
}

// 51. Terraces
// Rice terraces alternate between two fixed pitches along one tilted axis.
// The squared beat releases both grids before the next one takes hold.
FieldSample Accent51(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 axis = float3(.48, .80, -.36);
    float h = dot(q, axis);
    float pulse = FieldSin(.25 * t + .25);
    float2 gate = max(float2(pulse, -pulse), 0.0);
    float2 weight = gate * gate * (.60 + .36 * music.xy);
    float2 cell = frac(h * float2(1.25, 2.5));
    float2 ramp = saturate((cell - .25) * 2.0);
    float2 rise = ramp * ramp * (3.0 - 2.0 * ramp);
    float2 rim = 4.0 * ramp * (1.0 - ramp);
    float shift = dot(weight, (rise - cell) * float2(.8, .4));
    float slope = dot(weight, 3.0 * rim - 1.0);
    FieldShear(f, axis, shift, axis * slope);
    float sun = .5 + .5 * FieldSin(.27 * h - .0625 * t);
    float lip = dot(weight, rim);
    f.hue = .08 + .47 * sun + .42 * lip;
    f.glow = .24 + .15 * sun + (.18 + .05 * music.z) * lip;
    return f;
}

// 52. Smear
// A bowed shutter sweeps the scan. The warm leading edge pulls a cool afterimage.
// Shear follows the weighted center. The shutter span stretches each Gaussian
// along the pull axis, even as the center catches up with the leading edge.
FieldSample Accent52(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 pull = float3(.8, .36, -.48);
    float3 front = float3(.10, .365, .18);
    float3 bend = float3(.09, -.072, .096);
    float bow = dot(q, bend) - .125 * t;
    float phase = .3125 * t - dot(q, front) + .11 * FieldSin(bow);
    float3 gradient = .11 * FieldSlope(bow) * bend - front;
    float lagged = phase - (.14 + .13 * music.y);
    float head = .5 + .5 * FieldSin(phase);
    float tail = .5 + .5 * FieldSin(lagged);
    float reach = .172 + .092 * music.x + .034 * music.w;
    float travel = reach * (.67 * head * head + .33 * tail * tail);
    float slope = reach * (.67 * head * FieldSlope(phase) + .33 * tail * FieldSlope(lagged));
    float span = abs(head - tail);
    float stretch = span * (.76 + .74 * music.z + .28 * music.w);
    FieldShear(f, pull, travel, slope * gradient + stretch * pull);
    f.shrink = .12 * span;
    f.hue = saturate(.45 + .65 * (head - tail) + .10 * head);
    f.glow = .16 + .49 * head + .27 * tail + .07 * span * music.z;
    return f;
}

// 53. WaveTrain
// A train of soft throats draws material in from both flanks as it travels.
// Bass packs the length of the tube while mids and highs pinch its cross section.
FieldSample Accent53(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 axis = float3(.8, 0, .6);
    float3 side = float3(-.6, 0, .8);
    float3 up = float3(0, 1, 0);
    float d = 2.0 * frac(.20 * dot(q, axis) - frac(.25 * t) + .5) - 1.0;
    float shoulder = 1.0 - d * d;
    float throat = shoulder * shoulder;
    float3 slope = (-1.6 * d * shoulder) * axis;
    float pull = .48 + .26 * music.x + .06 * music.w;
    FieldShear(f, axis, -pull * d * throat, -pull * (.40 * throat * axis + d * slope));

    float2 r = float2(dot(q, side), q.y);
    float invRadius = rsqrt(.81 + dot(r, r));
    float2 n = r * invRadius;
    float k = throat * invRadius;
    float3 g = slope - k * (n.x * side + n.y * up);
    float width = .09 + .16 * music.y;
    float height = .12 + .08 * music.y + .05 * music.z;
    FieldShear(f, side, -width * throat * n.x, -width * (n.x * g + k * side));
    FieldShear(f, up, -height * throat * n.y, -height * (n.y * g + k * up));
    f.hue = .06 + throat * (.79 + .43 * d + .10 * music.z);
    f.glow = .13 + throat * (.63 + .22 * music.z);
    return f;
}

// 54. Triad
// Bass expands the scan from its anchor. A diagonal swell lifts the mids
// while two crossed treble ripples trace small loops inside that swell.
FieldSample Accent54(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float invRadius = rsqrt(dot(q, q) + .5625);
    float3 radial = q * invRadius;
    float reach = music.x * (.13 + .03 * FieldSin(.5 * t + .25));
    float dilation = reach * invRadius;
    f.dx.x = dilation;
    f.dy.y = dilation;
    f.dz.z = dilation;
    FieldShear(f, radial, reach, -dilation * radial);

    float3 across = float3(.1875, 0, -.125);
    float wave = dot(q, across) - .375 * t;
    FieldRipple(f, float3(0, .125 * music.y, 0), wave, across);

    float3 a = float3(0, .75, .5625);
    float3 b = float3(.6875, -.5, 0);
    float u = dot(q, a) + .75 * t;
    float v = dot(q, b) - .75 * t + .25;
    FieldRipple(f, float3(.035 * music.z, 0, 0), u, a);
    FieldRipple(f, float3(0, 0, .035 * music.z), v, b);

    float crest = .5 + .5 * FieldSin(wave);
    f.hue = .12 + .64 * crest + .12 * music.x + .11 * music.z * FieldSin(u);
    f.glow = .22 + (.34 + .20 * music.y + .09 * music.w) * crest;
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent49(q, t, music);
    else if (slot < 1.5) result = Accent50(q, t, music);
    else if (slot < 2.5) result = Accent51(q, t, music);
    else if (slot < 3.5) result = Accent52(q, t, music);
    else if (slot < 4.5) result = Accent53(q, t, music);
    else result = Accent54(q, t, music);
    return result;
}
#endif
