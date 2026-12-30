#if defined(SPLATXR_FIELD_NATURE)
#define SPLATXR_ACCENT_ACTIVE

// Nature programs 31 to 36. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 31. Honeycomb
// Honeycomb. Two staggered rows of centers form a tilted hexagonal lattice.
// The honey climbs the walls and sags outwards while the wax stays fixed.
FieldSample Accent31(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 up = float3(-.36, .8, -.48);
    float3 axis = float3(-.48, -.6, -.64);
    float2 p = .82 * float2(dot(q.xz, float2(.8, -.6)), dot(q, up));
    float2 grid = p * float2(1, .57735027);
    float2 a = (frac(grid + .5) - .5) * float2(1, 1.7320508);
    float2 b = (frac(grid) - .5) * float2(1, 1.7320508);
    float2 d = dot(a, a) < dot(b, b) ? a : b;
    float radius = saturate(max(2.0 * abs(d.x), dot(abs(d), float2(1, 1.7320508))));
    float wax = FieldBand(7.5 * (1.0 - radius));
    float inner = saturate(4.5 * (1.0 - radius));
    float phase = frac(.25 * t) + dot(p - d, float2(.14, -.18)) + .07 * dot(q, axis);
    float level = .33 + .28 * FieldSin(phase) + .24 * music.x + .15 * music.w;
    float surface = 1.45 * (level - .5) - d.y + d.x * d.x * (.19 + .28 * music.y);
    float honey = smoothstep(-.19, .19, surface);
    float glint = FieldBand(6.0 * surface);
    float dome = FieldBand(radius) * (.12 + .88 * honey);
    f.offset = dome * (axis * (.08 + .19 * level) - up * (.025 + .052 * music.y));
    f.hue = lerp(.05 + inner * (.44 * honey + .19 * level + .24 * glint), 1.0, wax);
    f.glow = lerp(.10 + inner * (.39 * honey + .23 * glint + .12 * level), .72 + .28 * music.z, wax);
    return f;
}

// 32. Fern
// Each staggered frond unwraps from stem to tip. Opposite leaves peel in pairs.
FieldSample Accent32(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = float3(.35 * q.x + .14 * q.z, .23 * q.y - .11 * q.z, .24 * q.z - .09 * q.x) + .5;
    float3 seed = FieldSeed(floor(grid));
    float3 p = frac(grid) - .5;
    float h = 2.0 * p.y;
    float arch = 1.0 - h * h;
    float u = p.x - (seed.y - .5) * (.17 - .48 * h * h) - .072 * h;
    float side = sign(u);
    float d = abs(u);
    float spread = .5 + .5 * FieldSin(.125 * t + seed.x - .27 * h - .04 * side);
    float reach = d / (.075 + arch * (.085 + .15 * spread + .04 * music.y));
    float row = frac(7.0 * p.y - .20 * side - d * (4.25 - 1.65 * spread - 1.7 * d) + .5) - .5;
    float fade = saturate(3.2 * arch) * saturate(2.0 - 8.0 * p.z * p.z);
    float leaf = fade * saturate(4.0 * reach * (1.0 - reach) - 6.25 * row * row);
    float rib = fade * FieldBand(22.0 * u);
    float frond = max(rib, leaf);
    float vein = max(rib, leaf * FieldBand(5.5 * row));
    float glint = .5 + .5 * FieldSin(.25 * t + seed.z - .71 * h - 1.58 * d);
    float curl = .5 + .5 * FieldSin(.1875 * t + seed.z - .39 * h - .64 * d);
    float plume = fade * saturate(1.0 - 5.2 * u * u);
    float sway = (.089 + .075 * music.x) * FieldSin(.125 * t + seed.y - .19 * h);
    float fold = leaf * (1.0 - spread);
    float peel = (.31 + .12 * music.y) * (spread - .39) * leaf;
    float turn = (.28 + .095 * music.w) * (curl - .54);
    f.offset = float3(sway * plume + side * peel, turn * leaf + .095 * fold + .057 * music.x * frond,
                      (.18 + .09 * music.w) * fold - .11 * leaf + .19 * (spread - .5) * plume);
    f.shrink = .20 * fold;
    f.hue = .12 + .35 * frond + vein * (.18 + .28 * glint);
    f.glow = .44 * frond + vein * (.21 + glint * (.16 + .14 * music.z));
    return f;
}

// 33. Coral
// Staghorn coral. A warm growing edge travels up two successive forks
// and withdraws into the thick trunk as the four-beat swell subsides.
FieldSample Accent33(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float tide = .25 * t + .073 * q.x - .059 * q.z;
    float pulse = .5 + .5 * FieldSin(tide);
    float bend = FieldSin(.125 * t + .24 * q.y - .114 * q.z);
    float y = frac(.415 * q.y + .213 * q.z - .043 * q.x + .38);
    float x = frac(.49 * q.x - .22 * q.z + .055 * bend + .5) - .5;
    float first = smoothstep(.15, .55, y);
    float second = smoothstep(.46, .79, y);
    float d = abs(x) - (.206 + .034 * music.y) * first;
    float ridge = abs(d) - (.081 + .018 * music.z) * second;
    float top = .29 + .48 * pulse + .075 * music.x + .03 * music.w;
    float cap = FieldBand((y - top) * 8.2);
    float body = FieldBand(ridge * (5.3 + 8.0 * y)) * smoothstep(0, .11, y);
    body *= 1.0 - smoothstep(0, .115, y - top);
    float side = 2.0 * saturate(6.0 * x + .5) - 1.0;
    float splay = first * (.073 + .024 * music.y) + .034 * second * (2.0 * saturate(7.0 * d + .5) - 1.0);
    float lift = (.066 + .07 * music.x + .076 * pulse + .020 * music.w) * (.68 + .32 * cap);
    f.offset = body * float3(side * splay + .023 * bend, lift, .065 * bend + .035 * music.z);
    f.hue = .063 + body * (.34 + .1 * y + .48 * cap);
    f.glow = body * (.38 + .10 * y + .51 * cap);
    return f;
}

// 34. Pearl
// Alternating rows interlock along parabolic arcs. Each free lip tips into the current.
// A narrow glint sweeps across the nacre while the curved back stays pinned.
FieldSample Accent34(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(.8, 0, .6);
    float3 flow = float3(.36, -.8, -.48);
    float3 outward = float3(.48, .6, -.64);
    float u = 1.25 * dot(q, across);
    float v = 2.25 * dot(q, flow);
    float depth = dot(q, outward);
    float row = floor(v);
    float side = 2.0 * frac(u + .5 * row + .5) - 1.0;
    row += step(1.0 - side * side, frac(v));
    side = 2.0 * frac(u + .5 * row + .5) - 1.0;
    float lip = 1.0 - side * side - (v - row);
    float lever = saturate(1.0 - side * side - (.5 + .5 * abs(side)) * lip);
    float wave = .5 + .5 * FieldSin(frac(.25 * t) - .17 * row - .06 * (u - .5 * side) - .10 * depth);
    float lift = lever * wave * wave * (.51 + .31 * music.x + .18 * music.w);
    float bow = (.024 + .036 * music.y) * lever * FieldBand(lip - .62);
    f.offset = outward * (.216 * lift + bow) - flow * (.088 * lift * wave);
    f.offset += across * (.028 * side * lift * music.y);
    f.shrink = .09 * lift;
    float sheen = .5 + .5 * FieldSin(frac(.1875 * t) - .31 * side + .08 * row + .11 * depth + .12 * music.z);
    float rim = lever * FieldBand(8.0 * lip - 1.0);
    float face = lever * saturate(8.0 * lip);
    f.hue = .06 + .32 * face + .62 * rim * (.10 + .90 * sheen);
    f.glow = .08 + .22 * face * wave + .70 * rim * (.45 + .55 * music.z) * (.39 + .61 * sheen);
    return f;
}

// 35. Bubbles
// Pair each corner bubble with a body-centred one. The two films share a
// clock and flatten on contact. Outside them only the return current flows.
FieldSample Accent35(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = .3125 * q;
    float3 corner = floor(grid + .5);
    float3 local = grid - corner;
    float upper = step(.75, dot(abs(local), float3(1, 1, 1)));
    float3 halfStep = upper * (step(0.0, local) - .5);
    float3 p = 2.30940108 * (local - halfStep);
    float3 site = corner + halfStep;
    float2 signs = 2.0 * step(.5, frac(floor(site.y) * float2(.5, .25))) - 1.0;
    float3 link = float3(signs.x, 1.0, signs.y);
    float3 seed = FieldSeed(site - .5 * upper * link);
    float3 axis = .57735027 * link;

    float age = frac(.21875 * t + seed.x);
    float rise = .5 + .5 * FieldSin(age - .25);
    float touch = FieldBand(5.0 * (age - .50));
    float bounce = FieldBand(5.5 * (age - .71));
    float pressure = .55 * music.x + .45 * music.w;
    float2 sway = (seed.yz - .5) * ((.092 + .14 * music.y) * FieldSin(age + seed.z));
    float lift = (.194 + .133 * pressure) * rise - .07 * touch;
    float3 buoy = float3(sway.x, lift, sway.y);
    buoy += axis * ((1.0 - 2.0 * upper) * (.085 * touch - (.055 + .067 * music.w) * bounce));

    float u = saturate(1.0 - dot(p, p));
    float body = u * u * (3.0 - 2.0 * u);
    float skin = 6.75 * u * u * (1.0 - u);
    float inflate = .052 + (.055 + .062 * pressure) * rise - .064 * bounce;
    float squeeze = (.145 + .065 * music.y) * touch;
    float3 film = inflate * p - axis * (squeeze * dot(p, axis));
    float3 flow = float3(.105, .21, -.085);
    float phase = .25 * t + dot(flow, q);
    float speed = .052 + .056 * pressure;
    float sink = speed * (.55 + .45 * FieldSin(phase));
    buoy.y += sink;
    f.offset = body * buoy + skin * film;
    f.offset.y -= sink;

    float3 grad = (-8.66025404 * u) * p;
    float3 slope = (1.0 - u) * buoy + (2.25 - 3.375 * u) * film;
    float scale = .72168784 * skin;
    float3 cut = axis * (scale * squeeze);
    f.dx = slope.x * grad - axis.x * cut;
    f.dy = slope.y * grad - axis.y * cut;
    f.dz = slope.z * grad - axis.z * cut;
    f.dx.x += scale * inflate;
    f.dy.y += scale * inflate;
    f.dz.z += scale * inflate;
    f.dy -= flow * ((1.0 - body) * speed * .45 * FieldSlope(phase));

    float shine = .5 + .5 * FieldSin(age + dot(p, float3(.25, .48, -.19)) + .18 * music.z);
    f.hue = .48 + skin * (.91 * shine - .43);
    f.glow = skin * (.28 + .36 * shine + .23 * music.z + .13 * touch);
    return f;
}

// 36. Veins
// A pressure pulse travels along the vein. The two sides of the stem part as it passes.
FieldSample Accent36(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 run = float3(.12, -.20, -.16);
    float3 grain = float3(.085, .084, .144);
    float d = dot(run, q);
    float bend = dot(grain, q) + .09 * FieldSin(d);
    float3 db = grain + .09 * FieldSlope(d) * run;
    float u = frac(dot(q, float3(.24, 0, .18)) + .13 * FieldSin(bend) + .5) - .5;
    float3 du = float3(.24, 0, .18) + .13 * FieldSlope(bend) * db;
    float r = u * u;
    float v = frac(1.28 * d + .41 * bend + .21 * u - 1.12 * abs(u) - .85 * r + .5) - .5;
    float3 dv = 1.28 * run + .41 * db + (.21 - 1.12 * sign(u) - 1.70 * u) * du;
    float stem = saturate(1.0 - 36.0 * r);
    float tip = saturate(1.0 - 16.0 * r * r);
    float twig = saturate(1.0 - 58.0 * v * v);
    float fork = tip * twig;
    float root = stem * stem + (1.0 - stem * stem) * fork * fork;
    float3 dr = -144.0 * u * stem * (1.0 - fork * fork) * du
              - (1.0 - stem * stem) * fork * (128.0 * u * r * twig * du + 232.0 * v * tip * dv);
    float phase = frac(.3125 * t) - (.79 * d + 1.21 * r);
    float sap = .5 + .5 * FieldSin(phase);
    float swell = (1.51 * sap - .51) * (.78 + .22 * music.w);
    float3 dir = float3(.36, .80, -.48);
    float3 edge = float3(.8, 0.0, .6);
    float3 cap = dir * (.25 + .125 * music.y);
    float cuff = (2.08 + .51 * music.x) * u * stem;
    float3 ds = -.755 * (.78 + .22 * music.w) * FieldSlope(phase) * (.79 * run + 2.42 * u * du);
    float3 dc = (2.08 + .51 * music.x) * (stem - 72.0 * r * step(0.0, 1.0 - 36.0 * r)) * du;
    FieldShear(f, cap, root * swell, dr * swell + root * ds);
    FieldShear(f, edge, cuff * swell, dc * swell + cuff * ds);
    f.hue = .038 + root * (.485 + .45 * sap);
    f.glow = .04 + root * (.26 + .58 * sap + .115 * music.z);
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent31(q, t, music);
    else if (slot < 1.5) result = Accent32(q, t, music);
    else if (slot < 2.5) result = Accent33(q, t, music);
    else if (slot < 3.5) result = Accent34(q, t, music);
    else if (slot < 4.5) result = Accent35(q, t, music);
    else result = Accent36(q, t, music);
    return result;
}
#endif
