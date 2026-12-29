#if defined(SPLATXR_FIELD_RESONANCE)
#define SPLATXR_ACCENT_ACTIVE

// Resonance programs 55 to 60. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 55. Crown
// Warm rings lift the roots while a slower crosswind bends the crown.
// Bass opens the branches around the fixed trunk.
FieldSample Accent55(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float r = sqrt(dot(q.xz, q.xz) + .5625);
    float invR = 1.0 / r;
    float3 n = float3(q.x, 0, q.z) * invR;
    float reach = 1.0 - .75 * invR;
    float3 dReach = (.75 * invR * invR) * n;
    float h = saturate((q.y - .15) * .4);
    float crown = h * h * (3.0 - 2.0 * h);
    float3 dCrown = float3(0, 2.4 * h * (1.0 - h), 0);
    float u = .25 + .1875 * (r - .75) - frac(.25 * t);
    float crest = .5 + .5 * FieldSin(u);
    float roots = reach * (1.0 - crown);
    float lift = roots * crest * crest;
    float3 dLift = crest * crest * ((1.0 - crown) * dReach - reach * dCrown)
        + roots * crest * (.1875 * FieldSlope(u)) * n;
    FieldShear(f, float3(0, .12 + .14 * music.x + .03 * music.w, 0), lift, dLift);
    float spread = .16 * music.x;
    FieldShear(f, n * spread, crown, dCrown - crown * invR * n);
    f.dx.x += spread * crown * invR;
    f.dz.z += spread * crown * invR;
    float3 wind = float3(.09, .065, -.045);
    float v = dot(q, wind) - frac(.125 * t);
    float sway = FieldSin(v) * music.y;
    FieldShear(f, float3(.104, 0, .078), reach * crown * sway,
        (crown * dReach + reach * dCrown) * sway + reach * crown * music.y * FieldSlope(v) * wind);
    f.hue = .105 + .875 * lift + crown * (.425 + .19 * sway);
    f.glow = .09 + .86 * lift + crown * reach * (.24 + .15 * music.z + .12 * sway);
    return f;
}

// 56. Strata
// Rigid horizontal pairs counter-slide in a 3+3+2 eighth-note rhythm.
// Each pair enters half a beat later. Treble picks out the exposed edges.
FieldSample Accent56(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float level = q.y * 6.0 + .5;
    float slab = floor(level);
    float side = 1.0 - 4.0 * frac(.5 * slab);
    float phase = .25 * t - frac(.125 * floor(.5 * slab));
    float push = FieldBand(5.5 * (frac(phase + .5) - .5));
    float slide = FieldBand(5.5 * (frac(phase + .125) - .5));
    float reply = FieldBand(5.5 * (frac(phase - .25) - .5));
    float lateral = side * (.32 * push + slide - .95 * reply);
    float depth = side * (push - .48 * slide - .60 * reply);
    f.offset.x = lateral * (.125 + .10 * music.y + .025 * music.z);
    f.offset.z = depth * (.14 + .10 * music.x + .03 * music.w);
    float edge = FieldBand(5.0 * (frac(level + .5) - .5));
    float travel = max(abs(lateral), abs(depth));
    f.hue = .34 + .32 * music.y + .31 * depth;
    f.glow = .26 + .32 * travel + (.15 + .22 * music.z) * edge;
    return f;
}

// 57. ResonantGlass
// Diamond mirrors pivot on perpendicular diagonals in alternating rows.
// A signed half-angle tangent folds each pair in opposite directions.
FieldSample Accent57(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 right = float3(.8, 0, .6);
    float3 up = float3(-.36, .8, .48);
    float3 depth = float3(-.48, -.6, .64);
    float x = dot(q, right);
    float y = dot(q, up);
    float3 grid = float3(x + y, x - y, dot(q, depth)) * float3(3.5, 3.5, 8) + .5;
    float3 cell = floor(grid);
    float3 d = grid - cell - .5;
    float row = 2.0 * frac(.5 * cell.y);
    float side = 1.0 - 4.0 * frac(.5 * (cell.x + cell.y));
    float3 across = lerp(right, up, row);
    float arm = (d.x + (1.0 - 2.0 * row) * d.y) * (1.0 / 7.0);
    float z = .125 * d.z;
    float phase = .125 * t + .03125 * (2.0 * cell.y - cell.x + cell.z);
    float bend = side * FieldSin(phase) * (.5 + 1.4 * lerp(music.x, music.y, row) + .5 * music.w);
    float tilt = 2.0 * bend / (1.0 + bend * bend);
    f.offset = tilt * (depth * (arm - bend * z) - across * (z + bend * arm));
    float glint = FieldBand(1.6 * (7.0 * arm - .82 * tilt));
    f.shrink = .14 * tilt * tilt;
    f.hue = .5 + .48 * tilt;
    f.glow = .20 + .25 * tilt * tilt + (.33 + .21 * music.z) * glint;
    return f;
}

// 58. Membrane
// Four banks of pinned drumheads answer in turn, then pass the stroke outward.
// The narrow bass dent releases into a broader midrange rebound half a beat later.
FieldSample Accent58(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 scale = float3(.25, .125, .25);
    float3 grid = q * scale + float3(.125, .5, .125);
    float3 cell = floor(grid);
    float3 p = 2.0 * (grid - cell) - 1.0;
    float3 rim = 1.0 - p * p;
    float skin = rim.x * rim.y * rim.z;
    float2 side = sign(cell.xz + .5);
    float bank = (side.x < 0 ? 2.0 : 0.0) + (side.x * side.y < 0 ? 1.0 : 0.0);
    float layer = dot(abs(cell + float3(.5, 0, .5)), float3(1, 2, 1)) - 1.0;
    float phase = frac(.5 * t - .25 * bank - .0625 * layer + .15625);
    float strike = FieldBand((phase - .15625) * 7.0);
    float spring = FieldBand((phase - .40625) * 4.0);
    float dent = (.07 + .095 * music.x + .13 * music.w) * strike;
    float lift = (.046 + .056 * music.y + .018 * music.x) * spring;
    float depth = skin * skin * (skin * dent - lift);
    float3 grad = -4.0 * scale * p * rim.yzx * rim.zxy * skin * (3.0 * skin * dent - 2.0 * lift);
    FieldShear(f, float3(.28 * side.y, -.91, -.28 * side.x), depth, grad);
    f.hue = .21 + skin * skin * (.21 + .53 * strike - .22 * spring);
    f.glow = .18 + skin * skin * (.115 + .23 * strike + .07 * spring) + .38 * music.z * skin * (1.0 - skin);
    return f;
}

// 59. Drop
// Staggered courses climb for eight beats. Alternate ranks lead each drop,
// compress under the bass and spring back as the stored light drains away.
FieldSample Accent59(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float tier = floor(1.35 * q.y + .5);
    float lane = floor(.96 * q.x + .72 * q.z + .5 * tier + .5);
    float rank = 2.0 * frac(.5 * lane);
    float side = 1.0 - 2.0 * rank;
    float phrase = 8.0 * frac(.125 * t);
    float age = phrase - .19 * (1.0 - side * FieldSin(.0625 * t + .25));
    float fall = smoothstep(0.0, .90, age);
    float lift = 1.0 - fall + smoothstep(1.45 + .85 * rank, 7.95, phrase);
    float press = FieldBand((age - .89) * 1.9);
    float spring = FieldBand((age - 1.49) * 2.1);
    float height = -.075 + (.295 + .03 * music.y + .025 * side) * lift;
    height -= (.068 + .074 * music.x) * press + .16 * music.w * fall * (1.0 - fall);
    height += .052 * spring;
    float sway = side * ((.043 + .030 * music.y) * lift - .048 * press);
    f.offset = float3(.6 * sway, height, -.8 * sway);
    float charge = 1.0 - smoothstep(0.0, 1.95, age) + smoothstep(2.4, 7.95, phrase);
    float rim = FieldBand(1.3 * FieldSin(.19 * q.y + .10 * q.z - .125 * t));
    f.hue = .08 + .62 * charge + .10 * rank + .17 * rim;
    f.glow = .19 + .47 * charge + .10 * press + (.10 + .11 * music.z) * rim;
    return f;
}

// 60. ResonantSphere
// Bass shortens a cool diagonal muscle. Crossed seams divide the shell
// into elastic patches that lift and slip in quadrature, fading by 2.7 m.
FieldSample Accent60(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float r2 = dot(q, q);
    float cycle = frac(t * .25);
    float3 axis = float3(.48, .80, -.36);
    float axial = dot(axis, q);
    float core = saturate(1.0 - .14 * r2);
    float pulse = .68 + .32 * FieldSin(cycle);
    float pull = core * pulse * (.07 + .17 * music.x);
    FieldShear(f, axis, -pull * core * axial, pull * (.56 * axial * q - core * axis));

    float shell = FieldBand(.40 * r2 - 1.916);
    float segment = FieldSin(.34 * q.x + .21 * q.z + .08) * FieldSin(.37 * q.y - .19 * q.z + .14);
    float2 rebound = FieldOrbit(cycle - .10 * q.z);
    float lift = segment * rebound.x;
    float slip = segment * rebound.y;
    f.offset += shell * (q * ((.032 + .052 * music.y) * lift)
                       + cross(axis, q) * ((.018 + .032 * music.z) * slip));
    f.shrink = shell * (.22 + .10 * music.w) * lift * lift;
    f.hue = lerp(.16 * core * core, .64 + .26 * lift + .07 * music.z, shell);
    f.glow = lerp(core * core * (.34 + .16 * pulse), .46 + .14 * lift + .11 * segment * segment, shell);
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent55(q, t, music);
    else if (slot < 1.5) result = Accent56(q, t, music);
    else if (slot < 2.5) result = Accent57(q, t, music);
    else if (slot < 3.5) result = Accent58(q, t, music);
    else if (slot < 4.5) result = Accent59(q, t, music);
    else result = Accent60(q, t, music);
    return result;
}
#endif
