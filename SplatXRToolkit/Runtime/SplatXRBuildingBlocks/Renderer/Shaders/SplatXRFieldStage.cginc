#if defined(SPLATXR_FIELD_STAGE)
#define SPLATXR_ACCENT_ACTIVE

// Stage programs 43 to 48. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 43. Curtain
// Velvet panels part on an eight-beat draw. A quarter-cycle tuck packs
// the ridges together while the gold braid swings behind the pull.
FieldSample Accent43(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float opening = .5 + .5 * FieldSin(.125 * t - .25);
    float draw = opening * (.70 + .30 * music.x);
    float radius = sqrt(q.x * q.x + .0625);
    float inv = rcp(radius);
    float side = q.x * inv;
    float swing = frac(.25 * t) + .082 * q.y + .036 * q.z;
    float sway = -.055 - .075 * music.y;
    float wave = FieldSin(swing);
    float fold = .64 * radius + .05 * q.z + sway * wave - .12 * draw;
    float3 slope = float3(.64 * side, 0, .05) + (sway * FieldSlope(swing)) * float3(0, .082, .036);
    float crest = FieldSin(fold);
    float pull = draw * (.165 + .038 * FieldSin(fold + .25));
    f.offset = float3(side * pull, .034 * draw, 0);
    f.dx = float3(.0625 * inv * inv * inv * pull, 0, 0) + (.038 * draw * side * FieldSlope(fold + .25)) * slope;
    FieldShear(f, float3(0, .041, .105 + .086 * draw), crest, FieldSlope(fold) * slope);
    float edge = radius - .25 - opening * (1.05 + .16 * wave);
    float cloth = smoothstep(-.22, .22, edge);
    float hem = max(FieldBand(3.6 * edge), cloth * FieldBand(4.6 * (q.y + .92 - .075 * crest)));
    f.hue = lerp(cloth * (.29 + .19 * crest), 1.0, hem);
    f.glow = lerp(.12 + cloth * (.27 + .17 * crest), .83 + .09 * music.z, hem);
    return f;
}

// 44. Ribbon
// Fixed satin knot with two successively rolled wings.
FieldSample Accent44(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 u = float3(.125, 0, .0625);
    float3 v = float3(0, .25, -.125);
    float2 tile = float2(dot(q, u), dot(q, v)) + .5;
    float2 p = (frac(tile) - .5) * float2(2.95, 2.4);
    float xx = p.x * p.x, yy = p.y * p.y;
    float curve = yy + xx * (xx - 1.0);
    float waist = 2.4 * curve;
    float edgeFade = saturate(1.0 - waist * waist);
    float inner = saturate(1.0 - 1.55 * xx - 1.65 * yy);
    float pleat = .82 + .93 * inner * inner;
    float cloth = edgeFade * edgeFade * pleat;
    // A soft sign lets the two wings turn over in succession without a seam.
    float invArm = rsqrt(xx + .0484);
    float wing = p.x * invArm;
    float reach = p.x * wing + .30 * yy;
    float age = frac(.125 * t + dot(floor(tile), float2(.125, .1875)) - .182 * wing - .11 * reach);
    float a0 = (age - .305) * 3.65, a1 = (age - .48) * 3.55, a2 = (age - .69) * 3.65;
    float lift = FieldBand(a0), curl = FieldBand(a1), settle = FieldBand(a2);
    float pinch = .14 + .09 * music.x, upGain = .235 + .11 * music.y;
    float downGain = .13 + .073 * music.z, twist = .15 + .065 * music.w;
    float draw = pinch * curl;
    float flip = upGain * lift - downGain * settle;
    float roll = twist * (.5 * (lift + settle) - curl);
    float3 fold = float3(.96 * roll * p.y - .38 * draw * p.x, flip * reach - .21 * draw * p.y,
                         .87 * roll * p.x + .61 * draw * p.y);
    f.offset = cloth * fold;
    float bow = FieldBand(5.2 * curve);
    float knot = FieldBand(8.0 * xx + 12.0 * yy);
    float sheen = bow * FieldBand(8.5 * curve + .7 * (lift - settle) + .35 * p.x * p.y);
    f.hue = .07 + .42 * bow + .32 * sheen + .17 * knot;
    f.glow = .15 + .45 * bow + (.20 + .06 * music.z) * sheen + .10 * knot;

    float3 gx = u * 2.95, gy = v * 2.4;
    float3 edgeGrad = (-19.2 * waist * edgeFade) * (p.y * gy + p.x * (2.0 * xx - 1.0) * gx);
    edgeGrad = pleat * edgeGrad - (3.72 * inner * edgeFade * edgeFade) * (1.55 * p.x * gx + 1.65 * p.y * gy);
    float3 wingGrad = (.0484 * invArm * invArm * invArm) * gx;
    float3 reachGrad = wing * gx + p.x * wingGrad + .60 * p.y * gy;
    float3 da = -.182 * wingGrad - .11 * reachGrad;
    float3 slope = -4.0 * float3(3.65 * a0, 3.55 * a1, 3.65 * a2)
                 * saturate(1.0 - float3(a0 * a0, a1 * a1, a2 * a2));
    float3 dd = pinch * slope.y * da;
    float3 df = (upGain * slope.x - downGain * slope.z) * da;
    float3 dr = twist * (.5 * (slope.x + slope.z) - slope.y) * da;
    f.dx = fold.x * edgeGrad + cloth * (.96 * (roll * gy + p.y * dr) - .38 * (draw * gx + p.x * dd));
    f.dy = fold.y * edgeGrad + cloth * (flip * reachGrad + reach * df - .21 * (draw * gy + p.y * dd));
    f.dz = fold.z * edgeGrad + cloth * (.87 * (roll * gx + p.x * dr) + .61 * (draw * gy + p.y * dd));
    return f;
}

// 45. Ink
// A loaded brush sweeps a curved path and lifts into a long tapered tail.
// Bass spreads the nib, mids pull the ink sideways and treble parts the hairs.
FieldSample Accent45(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 along = float3(.145, .025, .08);
    float3 curl = float3(.12, 0, .064);
    float3 across = float3(0, .35, -.10);
    float bend = dot(q, curl) - .0625 * t;
    float u = frac(dot(q, along) - .25 * t + .5) - .5;
    float v = frac(dot(q, across) - .19 * FieldSin(bend) + .5) - .5;
    float narrow = 3.25 - .95 * music.x;
    float a = u * (2.85 + 1.6 * u);
    float b = v * narrow;
    float load = saturate(1.0 - a * a - b * b);
    float drag = (.135 + .095 * music.y + .02 * music.w) * load;
    float3 da = (2.85 + 3.2 * u) * along;
    float3 db = narrow * (across - .19 * FieldSlope(bend) * curl);
    float lift = .08 + .47 * FieldSin(bend + .25);
    FieldShear(f, float3(.96, lift, .28), drag * load, -4.0 * drag * (a * da + b * db));
    f.dy += drag * load * .47 * FieldSlope(bend + .25) * curl;
    float dry = .5 - .5 * FieldSin(4.0 * v + .17);
    float ink = load * (1.0 - (.24 + .32 * music.z) * dry);
    f.hue = .12 + ink * (.72 + .26 * u);
    f.glow = .16 + .50 * ink + .14 * load * load;
    return f;
}

// 46. Embers
// A continuous train of windblown embers keeps small subjects inside the fire front.
FieldSample Accent46(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float r = sqrt(dot(q.xy, q.xy) + .09);
    float3 n = float3(q.xy / r, 0.0);
    float3 a = float3(.24, .24, -.09), b = float3(-.44, .31, .12);
    float u = dot(q, a) - .125 * t, v = dot(q, b) + .1875 * t;
    float phase = .34 * r + .057 * q.z - .25 * t - .069 * FieldSin(u) - .044 * FieldSin(v);
    float lip = 2.38 * (frac(phase + .5) - .5);
    float shell = saturate(1.0 - lip * lip);
    float roll = (.185 + .094 * music.y) * shell;
    float curl = roll * shell;
    float radial = -1.73 * lip * curl;
    float3 slope = 2.38 * (.34 * n + float3(0, 0, .057) - .069 * FieldSlope(u) * a - .044 * FieldSlope(v) * b);
    float3 bend = -4.0 * lip * roll * slope;
    FieldShear(f, float3(0, 0, 1), curl, bend);
    FieldShear(f, n, radial, -1.73 * (lip * bend + curl * slope));
    f.dx += (radial / r) * (float3(1, 0, 0) - n.x * n);
    f.dy += (radial / r) * (float3(0, 1, 0) - n.y * n);
    float wick = .5 + .5 * FieldSin(.61 * q.x + .14 * q.z + .16 * FieldSin(.22 * q.y - .25 * t));
    float flame = (.36 + .64 * saturate(n.y)) * wick * wick * FieldBand(1.42 * (lip - .28));
    float heat = FieldBand(2.0 * (lip - (.14 + .14 * music.z) * flame));
    f.offset.y += (.098 + .133 * music.z) * flame;
    // The flame lifts the Gaussian centre. Carry its local slope into the basis too.
    float flicker = .22 * q.y - .25 * t;
    float tongue = .61 * q.x + .14 * q.z + .16 * FieldSin(flicker);
    float3 wind = float3(.61, .0352 * FieldSlope(flicker), .14);
    float3 wickSlope = wick * FieldSlope(tongue) * wind;
    float face = .36 + .64 * saturate(n.y);
    float3 faceSlope = (.64 * step(0., n.y) / r) * (float3(0, 1, 0) - n.y * n);
    float z = 1.42 * (lip - .28);
    float width = saturate(1.0 - z * z);
    float3 flameSlope = (faceSlope * (wick * wick) + face * wickSlope) * (width * width)
                      - (5.68 * z * width * face * wick * wick) * slope;
    f.dy += (.098 + .133 * music.z) * flameSlope;
    f.shrink = .24 * shell * (1.0 - heat);
    f.hue = .15 + .72 * heat + .17 * flame;
    f.glow = .08 + .69 * heat + .22 * flame + .12 * shell;
    return f;
}

// 47. Weave
// Open opposing warp banks, pass a shuttle, then beat the weft into place.
// The return pick reverses the shed and the direction of each row.
FieldSample Accent47(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 rail = float3(6.0, 0.0, 2.0);
    float rib = dot(q, rail);
    float row = floor(dot(q, float3(-.5, 5.5, 1.5)));
    float stroke = 2.0 * frac(.125 * t);
    float hand = 1.0 - 2.0 * step(1.0, stroke);
    float warp = hand * (1.0 - 4.0 * frac(.5 * floor(rib)));
    float weft = hand * (1.0 - 4.0 * frac(.5 * row));
    float age = frac(stroke) - .0625 * frac(.25 * (row + .5));
    float travel = weft * (frac(.125 * (rib + 4.0)) - .5);
    float localAge = age - .365 - .375 * travel;
    float shed = smoothstep(.01, .16, age) - smoothstep(.565, .68, age);
    float head = 7.5 * localAge;
    float trail = 7.25 * (localAge - .09);
    float pick = saturate(1.0 - head * head);
    float tail = saturate(1.0 - trail * trail);
    float reed = FieldBand(8.0 * (age - .724));
    float recoil = FieldBand(11.0 * (age - .851));
    float depth = warp * (.058 + .084 * music.x) * shed;
    float push = (.115 + .085 * music.y) * pick;
    float drag = (.026 + .054 * music.z) * tail;
    float pull = weft * (push * pick - drag * tail);
    float tamp = (.052 + .061 * music.w) * reed - (.018 + .027 * music.z) * recoil;
    f.offset = float3(-.34375 * depth, .036 * warp * shed - tamp, .9375 * depth);
    float3 axis = float3(.9375, 0.0, .34375);
    FieldShear(f, axis, pull, .1875 * (7.5 * head * push - 7.25 * trail * drag) * rail);
    f.shrink = .067 * shed + (.084 + .058 * music.w) * pick * pick + .032 * reed;
    f.hue = .25 + .115 * warp * weft + .13 * warp * shed + .38 * pick * pick + .12 * reed;
    f.glow = .14 + .18 * shed + (.25 + .16 * music.z) * pick * pick + .15 * tail * tail + .19 * reed;
    return f;
}

// 48. Spotlight
// The two beams swing independently. Each carries material up its own diagonal.
FieldSample Accent48(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float pan = (.38 + .09 * music.y) * FieldSin(t * .0625);
    float tilt = .24 * FieldSin(t * .09375 + .125);
    float h = max(0.0, 8.0 - q.y);
    float spread = .13 + .025 * music.z;
    float radius2 = spread * h * h;
    float inv = rcp(radius2 + .13);
    float2 sides = float2(.94, -.94);
    float2 x = q.x - pan * h + sides * (q.y - .65);
    float z = .54 * q.z - tilt * h;
    float2 w = saturate((radius2 - z * z - x * x) * inv);
    float power = dot(w, w);
    float lift = .145 + .123 * music.x;
    float swing = .166 + .110 * music.y;
    float tiltA = .193 * FieldSin(.3125 * t);
    float arc = .152 * FieldSin(.25 * t + .079);
    float3 aimA = float3(swing + arc, lift + tiltA, .159);
    float3 aimB = float3(-swing + arc, lift - tiltA, -.159);
    float2 gy = spread * h * (1.0 - w) + x * (sides + pan) + tilt * z;
    FieldShear(f, aimA, w.x * w.x, (-4.0 * inv * w.x) * float3(x.x, gy.x, .54 * z));
    FieldShear(f, aimB, w.y * w.y, (-4.0 * inv * w.y) * float3(x.y, gy.y, .54 * z));
    float overlap = w.x * w.y;
    f.hue = .5 + .5 * (w.y - w.x);
    f.glow = (.80 * power - .60 * overlap * overlap) * (.93 + .07 * music.w);
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent43(q, t, music);
    else if (slot < 1.5) result = Accent44(q, t, music);
    else if (slot < 2.5) result = Accent45(q, t, music);
    else if (slot < 3.5) result = Accent46(q, t, music);
    else if (slot < 4.5) result = Accent47(q, t, music);
    else result = Accent48(q, t, music);
    return result;
}
#endif
