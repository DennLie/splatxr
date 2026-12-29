#if defined(SPLATXR_FIELD_EARTH)
#define SPLATXR_ACCENT_ACTIVE

// Earth programs 91 to 100. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 91. Avalanche
// Avalanche. A bowed snow front gathers mass downhill. Each small clump
// rolls over the nose and spills to one side in the slower trailing powder.
FieldSample Accent91(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 downhill = float3(.48, -.80, .36);
    float3 across = float3(.60, 0, -.80);
    float3 clump = floor(8.0 * q + .5);
    float3 seed = FieldSeed(clump);
    float run = dot(clump, downhill) * .125;
    float width = abs(dot(clump, across)) * .125;
    float mass = saturate(.55 + .16 * run);
    float age = frac(frac(.25 * t) - .30 * run - .04 * width + .32 + .08 * seed.x) - .36;
    float snow = FieldBand(age * (age < 0.0 ? 5.1 - 1.8 * mass : 2.4 - .7 * mass));
    float drift = snow * (.55 + .45 * mass) * (.145 + .065 * music.x + .018 * music.w);
    float2 roll = FieldOrbit(seed.y + 1.4 * age) * snow * (.017 + .035 * music.y);
    f.offset = downhill * (drift + roll.x) + float3(.64, .60, .48) * roll.y;
    f.offset += across * (.082 * snow * (seed.z - .5) * music.z);
    f.shrink = snow * (.12 + .14 * seed.x);
    f.hue = .06 + .30 * seed.z + .59 * snow;
    f.glow = .15 + .18 * seed.y + snow * (.32 + .19 * mass);
    return f;
}

// 92. Dunes
// Dunes. A broad windward ramp feeds a short, steep slip face. The wind
// bows the crest and carries a second scale of fine sand along its back.
FieldSample Accent92(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 wind = float3(.22, .054, .165);
    float3 lateral = float3(.105, .034, -.14);
    float bend = dot(q, lateral) + frac(.0625 * t);
    float u = frac(dot(q, wind) + .11 * FieldSin(bend) - frac(.125 * t) + .67);
    float3 du = wind + .11 * FieldSlope(bend) * lateral;
    float flank = min(u / .74, (1.0 - u) / .26);
    float ridge = flank * flank * (3.0 - 2.0 * flank);
    float slope = 6.0 * flank * (1.0 - flank) * (u < .74 ? 1.0 / .74 : -1.0 / .26);
    float height = .145 + .083 * music.x + .021 * music.w;
    float drift = .035 + .085 * music.y;
    FieldShear(f, float3(.8 * drift, 2.0 * height, .6 * drift), ridge, slope * du);
    f.offset.y -= height;
    float sand = .5 + .5 * FieldSin(4.0 * u + frac(.0625 * t));
    float lip = FieldBand(6.4 * (u - .74));
    f.hue = .08 + .52 * ridge + .27 * lip + .10 * sand;
    f.glow = .15 + .29 * ridge + (.21 + .10 * music.z) * lip + .11 * sand;
    return f;
}

// 93. Geyser
// Geyser. Offset vents send hot cores up through the scan. A spreading
// steam cap precedes each core, then subsides as the shaft fills it.
FieldSample Accent93(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = q.xz * 1.09 + float2(.48, .53);
    float3 vent = FieldSeed(float3(floor(grid), 0));
    float2 p = frac(grid) - .5;
    float2 chamber = 1.0 - 4.0 * p * p;
    float age = frac(frac(.25 * t) + vent.x - .14 * q.y) - .38;
    float throat = saturate(1.0 - 9.0 * dot(p, p));
    float jet = throat * FieldBand((age - .125) * 2.36);
    float steam = chamber.x * chamber.y * FieldBand((age + .085) * 3.65);
    float cap = steam * (1.0 - jet);
    f.offset.xz = (.54 + .66 * music.y) * p * cap;
    f.offset.y = (.162 + .091 * music.x + .035 * music.w) * jet + .12 * cap;
    f.shrink = .16 * cap;
    f.hue = .05 + .19 * throat + .73 * jet + .46 * cap;
    f.glow = .13 + .10 * vent.y + .57 * jet + (.36 + .20 * music.z) * cap;
    return f;
}

// 94. Fault
// Fault. Two room-sized rock masses load against a crooked fracture,
// slip vertically, then recoil at the broken edge before settling.
FieldSample Accent94(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float kink = 4.0 * abs(frac(.42 * q.y + .15 * q.z + .24) - .5) - 1.0;
    float cut = q.x - .22 * q.y + .12 * q.z - .34 * kink;
    float side = cut < 0.0 ? -1.0 : 1.0;
    float damage = FieldBand(1.42 * cut);
    float age = frac(frac(.125 * t) - .024 * q.z + .49);
    float load = smoothstep(.015, .38, age);
    float snap = smoothstep(.40, .50, age);
    float slip = 1.32 * snap - .32 * load - smoothstep(.65, .99, age);
    float crack = damage * FieldBand((age - .49) * 6.5);
    float recoil = damage * FieldBand((age - .65) * 8.5);
    float lift = (.146 + .076 * music.x) * slip - .067 * recoil;
    float gap = (.072 + .076 * music.y) * crack - .035 * recoil;
    f.offset = side * float3(gap, lift, .071 * slip + .047 * recoil * music.w);
    float seam = FieldBand(4.5 * cut);
    f.shrink = .16 * crack;
    f.hue = .18 + .105 * side * (1.0 - seam) + .37 * seam + .31 * crack;
    f.glow = .14 + .14 * abs(slip) + .14 * seam + (.26 + .18 * music.z) * crack;
    return f;
}

// 95. Lava
// Magma. A viscous tongue runs fastest at the middle of a bending channel.
// Its dark slag banks stay pinned while the molten core swells sideways.
FieldSample Accent95(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 along = float3(.15, -.20, .08);
    float3 across = float3(.32, .24, -.18);
    float run = dot(q, along);
    float bend = .68 * run - frac(.0625 * t);
    float bow = .08 + .07 * music.y;
    float d = 2.0 * frac(dot(q, across) - bow * FieldSin(bend) + .5) - 1.0;
    float3 gd = 2.0 * (across - .68 * bow * FieldSlope(bend) * along);
    float base = 1.0 - d * d;
    float flow = base * base;
    float3 gf = -4.0 * d * base * gd;
    float u = run - frac(.1875 * t) + .38 * d * d;
    float hot = .57 + .43 * FieldSin(u);
    float3 gh = .43 * FieldSlope(u) * (along + .76 * d * gd);
    float speed = .143 + .088 * music.x + .02 * music.w;
    FieldShear(f, float3(.6, -.8, 0) * speed, flow * hot, gf * hot + flow * gh);
    FieldShear(f, float3(.64, .48, -.60) * (.032 + .078 * music.y), flow, gf);
    float crust = FieldBand((abs(d) - .71) * 4.0);
    f.hue = .03 + flow * (.41 + .51 * hot) + .17 * crust;
    f.glow = .09 + flow * (.18 + .52 * hot) + (.11 + .09 * music.z) * crust;
    return f;
}

// 96. Sinkhole
// Sinkhole. Collapse travels from the rim to the bottom of each tilted
// funnel. The surface and its inward pull both level off at the lip.
FieldSample Accent96(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 gx = float3(1.04, .18, 0);
    float3 gz = float3(0, -.14, 1.04);
    float2 grid = .5 * float2(dot(q, gx), dot(q, gz)) + .5;
    float2 p = 2.0 * frac(grid) - 1.0;
    float r2 = dot(p, p);
    float3 gr = 2.0 * (p.x * gx + p.y * gz);
    float wall = saturate(1.0 - r2);
    float phase = frac(.125 * t) + dot(floor(grid), float2(.31, -.23)) + .28 * r2 + .14;
    float slump = .54 + .46 * FieldSin(phase);
    float sink = wall * wall * slump;
    float3 gs = gr * wall * (.1288 * FieldSlope(phase) * wall - 2.0 * slump);
    float pull = .19 + .23 * music.y;
    float depth = .145 + .11 * music.x + .03 * music.w;
    FieldShear(f, float3(-p.x * pull, -depth, -p.y * pull), sink, gs);
    f.dx -= pull * sink * gx;
    f.dz -= pull * sink * gz;
    float scar = FieldBand(4.5 * (r2 + .40 * slump - .71));
    f.hue = .08 + .44 * (1.0 - sink) + .43 * scar;
    f.glow = .11 + .16 * wall + .19 * sink + (.27 + .15 * music.z) * scar;
    return f;
}

// 97. Basalt
// Start at the bass pipes and fan out in mirrored ranks. Each hexagonal
// shaft unseats, climbs two stops and rings once as it returns to its bed.
FieldSample Accent97(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = q.xz * float2(6.0, 3.5);
    float2 a = frac(grid + .5) - .5;
    float2 b = frac(grid) - .5;
    float2 p = dot(a, a * float2(1.0, 3.0)) < dot(b, b * float2(1.0, 3.0)) ? a : b;
    float2 id = floor(2.0 * (grid - p) + .5);
    float lane = .125 * id.x + .0625 * id.y;
    float rank = abs(2.0 * frac(lane + .5) - 1.0);
    float voice = rank < .25 ? music.x : (rank < .625 ? music.y : music.z);
    float age = 2.0 * frac(.125 * t) - 1.25 * rank;
    float windup = FieldBand(22.0 * (age - .049));
    float retract = smoothstep(.414, .574, age);
    float stem = smoothstep(.059, .157, age) - retract;
    float cap = smoothstep(.204, .298, age) - retract;
    float strike = FieldBand(11.0 * (age - .313));
    float seat = FieldBand(10.4 * (age - .578));
    float ring = FieldBand(13.75 * (age - .665));
    float height = (.058 + .036 * music.x) * stem + (.061 + .091 * voice) * cap;
    height += (.009 + .018 * music.w) * strike - .042 * windup - .043 * seat + (.014 + .017 * music.z) * ring;
    float fan = smoothstep(.105, .273, age) - smoothstep(.318, .492, age);
    float bend = (.046 + .060 * music.y) * fan - (.014 + .034 * music.z) * FieldBand(10.0 * (age - .50));
    float2 compass = FieldOrbit(.25 - lane);
    float3 axis = float3(compass.x, 0.0, compass.y) * bend;
    float inv = rsqrt(.0625 + q.y * q.y);
    float lever = .55 + .45 * q.y * inv;
    f.offset.y = height;
    FieldShear(f, axis, lever, float3(0.0, .028125 * inv * inv * inv, 0.0));
    float edge = max(2.0 * abs(p.x), abs(p.x) + 3.0 * abs(p.y));
    float joint = FieldBand(5.4 * (1.0 - edge)) * stem;
    f.shrink = .044 * stem + .068 * fan + .032 * seat;
    f.hue = .12 + .26 * rank + .22 * cap + .31 * joint + .08 * strike;
    f.glow = .13 + .15 * stem + (.13 + .15 * voice) * cap + .24 * joint + .16 * strike + .10 * ring;
    return f;
}

// 98. Geode
// Geode. Each stone cleaves along a rough equator. Once the rind is
// open, alternating crystal teeth reach back across the hollow.
FieldSample Accent98(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = q.xy * float2(.59, .69) + q.z * float2(.12, -.15) + .5;
    float2 p = 2.0 * frac(grid) - 1.0;
    float side = p.y < .091 * FieldSin(1.8 * q.x + .43 * q.z) ? -1.0 : 1.0;
    float3 seed = FieldSeed(floor(float3(6.0 * q.x + .25 * side, grid.y, 4.0 * q.z)));
    float skin = smoothstep(.19, .74, dot(p, p));
    float stone = 1.0 - smoothstep(.80, 1.0, max(abs(p.x), abs(p.y)));
    float age = frac(frac(.125 * t) + dot(floor(grid), float2(.13, .27)) + .28);
    float split = smoothstep(.01, .32, age) - smoothstep(.68, .99, age);
    float teeth = smoothstep(.23, .51, age) - smoothstep(.55, .81, age);
    float tip = (1.0 - skin) * teeth * (.48 + .52 * seed.y);
    float gap = (.135 + .111 * music.x) * (.53 + .47 * skin) * split;
    float reach = (.112 + .134 * music.y) * tip;
    float lean = .076 * p.x * split + .11 * (seed.x - .5) * tip;
    f.offset = stone * float3(lean, side * (gap - reach), .082 * side * split);
    f.shrink = (.07 + .12 * music.w) * tip;
    float facet = stone * (1.0 - skin) * split;
    f.hue = .09 + .24 * stone + .21 * facet + .41 * tip;
    f.glow = .13 + .15 * stone + (.16 + .14 * music.z * seed.z) * facet + .32 * tip;
    return f;
}

// 99. Fossil
// Ammonite. A diamond perimeter gives one continuous turn per coil.
// Broken septa divide the whorl into chambers that close towards the core.
FieldSample Accent99(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = .49 * q.xy + float2(.65, .37) + q.z * float2(-.085, .105);
    float2 p = 2.0 * frac(grid) - 1.0;
    float r = sqrt(dot(p, p) + .0025);
    float2 n = p / r;
    float arc = .25 * abs(p.y) / max(.035, abs(p.x) + abs(p.y));
    arc = p.x < 0.0 ? .50 - arc : arc;
    float turn = p.y < 0.0 ? -arc : arc;
    float coil = 2.0 * frac(turn + 1.83 * r + .12) - 1.0;
    float rib = FieldBand(5.8 * (frac(9.0 * turn + .74 * r) - .5));
    float shell = smoothstep(.06, .23, r) * (1.0 - smoothstep(.81, 1.0, r));
    float bone = (1.0 - coil * coil) * shell;
    float phase = frac(.25 * t) + 1.14 * r - turn;
    float press = .5 + .5 * FieldSin(phase);
    float inward = (.135 + .087 * music.x) * press;
    float curl = (.053 + .081 * music.y) * FieldSin(phase - .25);
    float2 path = -inward * n + curl * float2(-n.y, n.x);
    f.offset = bone * (1.0 - .76 * rib) * float3(path, .084 * press);
    f.shrink = .14 * bone * press * music.w;
    f.hue = .08 + .41 * bone + .20 * press * shell + .28 * shell * rib;
    f.glow = .12 + .24 * bone + .19 * press * shell + (.17 + .14 * music.z) * rib * shell;
    return f;
}

// 100. Quicksand
// Quicksand. Uneven islands hesitate, sink and release at separate times.
// A travelling bulge rolls round the loose grain collar of each island.
FieldSample Accent100(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = .87 * q.xz + q.y * float2(.12, .09) + float2(.54, .46);
    float2 p = 2.0 * frac(grid) - 1.0;
    float3 seed = FieldSeed(float3(floor(grid), 0));
    float r2 = dot(p, p);
    float island = 1.0 - smoothstep(.10, .31 + .12 * seed.x, r2);
    float rim = FieldBand(2.31 * (r2 - .54));
    float age = frac(frac(.125 * t) + seed.y);
    float sink = .32 * smoothstep(.01, .25, age) + .68 * smoothstep(.34, .57, age);
    sink -= smoothstep(.73, .99, age);
    float2 current = FieldOrbit(frac(.375 * t) + seed.z);
    float bulge = dot(p, current);
    float drag = (.105 + .11 * music.y) * rim * (.76 + .22 * bulge);
    float2 whirl = drag * float2(-p.y, p.x);
    float3 sand = float3(whirl.x, (.028 + .049 * music.z) * rim * bulge, whirl.y);
    float drop = (.16 + .091 * music.x + .029 * music.w) * sink;
    float2 tilt = .11 * (seed.xz - .5) * sink;
    f.offset = lerp(sand, float3(tilt.x, -drop, tilt.y), island);
    f.shrink = .12 * rim * sink;
    f.hue = lerp(.13 + rim * (.54 + .21 * bulge), .58 - .45 * sink, island);
    f.glow = .15 + .21 * island * (1.0 - sink) + rim * (.43 + .19 * bulge);
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent91(q, t, music);
    else if (slot < 1.5) result = Accent92(q, t, music);
    else if (slot < 2.5) result = Accent93(q, t, music);
    else if (slot < 3.5) result = Accent94(q, t, music);
    else if (slot < 4.5) result = Accent95(q, t, music);
    else if (slot < 5.5) result = Accent96(q, t, music);
    else if (slot < 6.5) result = Accent97(q, t, music);
    else if (slot < 7.5) result = Accent98(q, t, music);
    else if (slot < 8.5) result = Accent99(q, t, music);
    else result = Accent100(q, t, music);
    return result;
}
#endif
