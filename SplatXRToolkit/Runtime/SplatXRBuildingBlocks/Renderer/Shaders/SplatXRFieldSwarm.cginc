#if defined(SPLATXR_FIELD_SWARM)
#define SPLATXR_ACCENT_ACTIVE

// Swarm programs 111 to 120. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 111. FrogHop
// Frog Hop. Each pair crouches, springs and absorbs the landing in two
// slightly staggered arcs. The toes slip back only after touchdown.
FieldSample Accent111(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = float3(.58 * q.x + .21 * q.z, 1.12 * q.y - .23 * q.z, .72 * q.z - .19 * q.x) + .5;
    float3 seed = FieldSeed(float3(floor(grid.xy), 111));
    float3 p = frac(grid) - .5;
    float side = 2.0 * step(0, p.x) - 1.0;
    p.x = 2.0 * abs(p.x) - .5;
    float2 eye = float2(abs(p.x) - .207, p.y - .283);
    float2 leg = float2(abs(p.x) - .316, p.y + .222);
    float face = saturate(2.24 - 95.0 * dot(eye, eye));
    float foot = saturate(2.07 - 64.0 * leg.x * leg.x - 39.0 * leg.y * leg.y);
    float back = saturate(2.25 - 13.3 * p.x * p.x - 15.0 * p.y * p.y);
    back = max(back, max(face, foot)) * saturate(1.34 - 2.96 * p.z * p.z);
    float age = frac(frac(.5 * t) + seed.x - .042 * side);
    float flight = saturate((age - .16) * 2.0);
    float arc = 4.0 * flight * (1.0 - flight);
    float land = FieldBand((age - .69) * 8.0);
    float squat = FieldBand((age - .115) * 9.0) + .72 * land;
    float stride = flight - smoothstep(.73, 1.0, age);
    float kick = (.048 + .049 * music.y) * stride + .024 * arc * (1.0 - foot);
    float lift = (.146 + .085 * music.x) * arc - (.048 + .033 * music.w + .068 * p.y) * squat;
    f.offset = back * float3(side * kick, lift, -(.08 + .048 * seed.y) * stride);
    f.shrink = .19 * back * squat;
    f.hue = .08 + back * (.31 + .12 * seed.z + .45 * max(arc, face) - .15 * foot);
    f.glow = .11 + back * (.29 + .32 * max(arc, face) + (.13 + .14 * music.z) * land);
    return f;
}

// 112. Moth
// Moth. The long forewings snap first, then the round hindwings follow.
// A shorter second stroke catches the gold eyespots before a glide.
FieldSample Accent112(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.48 * q.x + .18 * q.z, .58 * q.y - .19 * q.z) + .5;
    float3 seed = FieldSeed(float3(floor(grid), 112));
    float2 p = 2.0 * frac(grid) - 1.0;
    float span = abs(p.x);
    float2 fore = float2(span - .53, p.y - .57 * span);
    float2 hind = float2(span - .39, p.y + .39);
    float wing = saturate(2.3 - min(10.8 * dot(fore, fore), 14.8 * dot(hind, hind)));
    float flex = wing * span;
    float age = frac(frac(.5 * t) + seed.x - .082 * span + .055 * p.y);
    float beat = FieldBand((age - .20) * 5.1) + (.61 + .31 * music.w) * FieldBand((age - .56) * 6.4);
    float fold = 1.58 * beat - .58;
    float glide = FieldSin(frac(.25 * t) + dot(q, float3(.053, .064, -.19)));
    f.offset = float3(-p.x * wing * (.07 + .098 * music.x) * beat,
                      lerp(.056 * glide, .118 * fold, flex), (.117 + .088 * music.y) * flex * fold);
    float2 spot = fore - float2(.14, .03);
    float eye = FieldBand(35.0 * dot(spot, spot) - 1.14);
    float thorax = FieldBand(8.7 * span) * FieldBand(1.27 * p.y);
    float dust = .5 + .5 * FieldSin(2.4 * p.y + 1.5 * span * span + seed.y);
    f.hue = .08 + max(.48 * thorax, wing * (.21 + .21 * dust + .47 * eye));
    f.glow = .12 + max(.39 * thorax, wing * (.22 + .25 * beat + .15 * dust + (.14 + .11 * music.z) * eye));
    return f;
}

// 113. Jelly
// Jellyfish. The bell pinches inward to jet upward. Its skirt undulates
// later, passing a slower curl down each strand of the fringe.
FieldSample Accent113(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.62 * q.x + .137 * q.z, .46 * q.z - .18 * q.x) + .5;
    float3 seed = FieldSeed(float3(floor(grid), 113));
    float2 p = 2.0 * frac(grid) - 1.0;
    float r2 = p.x * p.x + .69 * p.y * p.y;
    float h = frac(.34 * q.y + .44 + .44 * seed.y);
    float rim = .59 + .046 * r2;
    float bell = smoothstep(.53, rim, h) * saturate((.948 - h - .264 * r2) * 11.0);
    float tail = saturate((rim - h) * 2.0);
    float phase = frac(.3125 * t) + seed.x;
    float jet = FieldBand((frac(phase - .23 * tail) - .34) * 3.1);
    float curl = FieldSin(frac(.3125 * t) + dot(q, float3(.148, .31, -.10)));
    float strand = FieldSin(1.7 * p.x + 1.4 * p.y + .24 * curl * tail);
    float silk = (.36 + .64 * strand * strand) * smoothstep(0, .19, h) * (1.0 - smoothstep(.56, .64, h));
    float body = saturate((1.0 - r2) * 4.5) * saturate(bell + silk);
    body *= saturate(7.0 * (1.0 - abs(p.y)));
    float2 pinch = -p * float2(1.0, .80) * ((.07 + .092 * music.y) * jet);
    float2 drift = lerp(pinch, float2(.096, -.058) * (curl * (.45 + .55 * music.z)), tail);
    float rise = (.14 + .085 * music.x) * jet - .040 * tail * curl;
    f.offset = float3(body * drift.x, lerp(.052 * curl, rise, body), body * drift.y);
    f.shrink = .17 * body * jet;
    f.hue = .065 + body * (.24 + .21 * bell + .46 * FieldBand((h - rim) * 12.0));
    f.glow = .09 + body * (.31 + .24 * jet + .29 * bell);
    return f;
}

// 114. Kelp
// Kelp. A slow current meets a shorter cross swell in anchored stems.
// The blades bow under their own weight, carrying the scan basis along.
FieldSample Accent114(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 root = float3(.096, .22, .014);
    float3 current = float3(.194, 0, -.051);
    float3 eddy = float3(-.09, 0, .129);
    float h = frac(dot(root, q) + .44);
    float taper = h * (1.0 - h);
    float reach = 28.9 * h * taper * taper;
    float3 slope = (28.9 * h * taper * (3.0 - 5.0 * h)) * root;
    float u = frac(.09375 * t) + dot(current, q) - .32 * h;
    float v = frac(.15625 * t) + dot(eddy, q) - .54 * h;
    float sway = FieldSin(u);
    float twist = FieldSin(v);
    float bend = .128 + .114 * music.x;
    float crossFlow = .039 + .064 * music.y;
    float3 lean = float3(bend * sway, -.084 * sway * sway, crossFlow * twist);
    f.offset = reach * lean;
    float3 drift = (reach * FieldSlope(u)) * (current - .32 * root);
    f.dx = lean.x * slope + bend * drift;
    f.dy = lean.y * slope - (.168 * sway) * drift;
    f.dz = lean.z * slope + (crossFlow * reach * FieldSlope(v)) * (eddy - .54 * root);
    float stem = 1.55 * q.x - .52 * q.z;
    float rib = FieldBand((frac(stem + .5) - .5 - .14 * FieldSin(h + .17 * stem + .23 * q.z)) * 2.85);
    f.hue = .07 + reach * (.09 + .65 * rib + .16 * h);
    f.glow = .10 + reach * (.17 + .11 * twist + (.35 + .16 * music.z) * rib);
    return f;
}

// 115. Flock
// Flock. Five chevrons bank as a unit, the leader turning first.
// The outer birds beat their wings a fraction later to catch up.
FieldSample Accent115(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.392 * q.x - .171 * q.z, .75 * q.y + .184 * q.z) + .5;
    grid.x += .5 * floor(grid.y);
    float3 seed = FieldSeed(float3(floor(grid), 115));
    float u = 5.0 * (frac(grid.x) - .5);
    float bird = floor(u + .5);
    float span = 2.0 * abs(u - bird);
    float rank = abs(bird);
    float d = frac(grid.y) - .668 + .201 * rank - .29 * span + .13 * span * span;
    float wing = saturate(2.12 - 1.67 * span * span - 217.0 * d * d) * saturate(6.0 * (1.0 - span));
    float wake = saturate(1.44 - 14.0 * (d + .078) * (d + .078) - .92 * span * span);
    wake *= saturate(4.0 * (1.0 - span)) * saturate(11.0 * frac(grid.y));
    float course = frac(.125 * t) + seed.x - .052 * rank;
    float bank = FieldSin(course);
    float climb = FieldSin(course + .25);
    float beat = FieldSin(frac(.75 * t) + seed.y - .112 * rank);
    float roll = .039 * bird * bank + (.029 + .046 * music.y) * beat * span;
    float3 flight = float3((.102 + .066 * music.x) * bank, .074 * climb, -.10 * climb);
    flight.y += roll;
    float2 gust = FieldOrbit(frac(.125 * t) + dot(q, float3(.046, .091, -.127)));
    f.offset = lerp(float3(.047 * gust, 0), flight, max(wing, .31 * wake));
    f.shrink = wing * (.065 + .068 * bank * bank);
    f.hue = .065 + max(.149 * wake, wing * (.32 + .44 * saturate(1.0 - rank) + .14 * span));
    f.glow = .12 + max(.13 * wake, wing * (.42 + .17 * climb + (.11 + .16 * music.z) * span));
    return f;
}

// 116. Pawprints
// Pawprints. The heel loads first, the four toes spread, then the heel
// rolls free. Each step raises a narrow ridge of amber around the pad.
FieldSample Accent116(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(.8, 0, -.6);
    float3 along = float3(.36, .8, .48);
    float2 lane = float2(.76 * dot(q, across), .94 * dot(q, along)) + .5;
    float age = frac(frac(.25 * t) - .25 * lane.y - .153 * lane.x + .20);
    float row = floor(lane.y);
    float side = 4.0 * frac(.5 * row) - 1.0;
    lane.x += .128 * side;
    float2 p = frac(lane) - .5;
    float x = abs(p.x);
    float2 heel = float2(3.43 * p.x, 4.9 * (p.y + .144 - .10 * x));
    float2 inner = float2(10.3 * (x - .101), 7.4 * (p.y - .254));
    float2 outer = float2(10.8 * (x - .279), 8.6 * (p.y - .153));
    float r2 = min(dot(heel, heel), min(dot(inner, inner), dot(outer, outer)));
    float printMask = saturate(2.6 - 2.2 * r2);
    float ridge = FieldBand((r2 - 1.48) * 2.05);
    float roll = smoothstep(.02, .22, age) * (1.0 - smoothstep(.39, .87, age));
    float press = roll * printMask;
    float load = (.147 + .116 * music.x) * (.17 * roll + .83 * press) - .061 * ridge * roll;
    f.offset = float3(.48, -.6, .64) * load + across * (.15 * p.x * music.y * press);
    f.offset -= along * ((.028 + .049 * music.w) * press);
    f.hue = .07 + .33 * printMask + .18 * press + ridge * (.25 + .46 * roll);
    f.glow = .12 + .25 * printMask + .19 * press + ridge * (.36 + .37 * roll + .12 * music.z);
    return f;
}

// 117. Caterpillar
// Caterpillar. A folded back travels from segment to segment.
// Each pair of feet stays planted while its neighbours inch forward.
FieldSample Accent117(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float u = 2.7 * q.x + 1.18 * q.z + .5;
    float v = .81 * q.y - .29 * q.z + .5;
    float segment = floor(u);
    float link = 8.0 * frac(.125 * segment);
    float head = saturate(1.0 - abs(link - 6.0));
    float joint = frac(u) - .5;
    float spine = .093 * FieldSin(.094 * segment + .34 * floor(v));
    float y = frac(v) - .5 - spine;
    float ends = head * saturate(2.0 * joint) + saturate(1.0 - link) * saturate(-2.0 * joint);
    float body = saturate(2.25 + .47 * head - 4.85 * joint * joint - 14.5 * y * y - 1.53 * ends * ends);
    body *= saturate(7.0 - link) * saturate(19.0 * (.5 - abs(frac(v) - .5)));
    float age = frac(frac(.25 * t) - .125 * segment + .29 * floor(v));
    float arch = FieldBand((age - .42) * 2.65);
    float crawl = smoothstep(.12, .61, age) - smoothstep(.65, 1.0, age);
    float feet = smoothstep(-.30, -.06, y);
    float pull = (.089 + .075 * music.y) * crawl * (.5 + .5 * feet);
    float lift = (.115 + .097 * music.x) * arch * (.24 + .76 * feet);
    float creep = FieldBand((frac(frac(.25 * t) - .125 * u + .29 * v) - .51) * 2.09);
    f.offset = float3(lerp(.064 * creep, pull, body), body * lift, .087 * body * (crawl - arch));
    f.shrink = .16 * body * arch;
    float seam = FieldBand(8.7 * (.48 - abs(joint)));
    float dots = FieldBand((y - .105) * 10.0) * FieldBand(3.4 * joint);
    f.hue = .05 + body * (.31 + .19 * arch + .41 * max(dots, .77 * head));
    f.glow = .11 + body * (.34 + .19 * arch + .09 * seam + (.12 + .13 * music.z) * dots);
    return f;
}

// 118. Peacock
// Peacock. A fan of seven plumes rises from the centre out.
// The gold rings tip into the light after the quills have spread.
FieldSample Accent118(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.388 * q.x - .191 * q.z, .487 * q.y + .176 * q.z) + float2(.5, .61);
    grid.x += .5 * floor(grid.y);
    float2 p = frac(grid);
    float ray = (p.x - .5) * 7.0 / (.32 + .68 * p.y);
    float quill = clamp(floor(ray + .5), -3.0, 3.0);
    float vane = ray - quill;
    float height = p.y + .038 * abs(quill);
    float plume = saturate(3.12 - 12.5 * vane * vane) * saturate((1.0 - height) * 9.0) * saturate(6.0 * p.y);
    float2 iris = float2(2.6 * vane, 6.05 * (height - .732));
    float r2 = dot(iris, iris);
    float ring = FieldBand((r2 - .81) * 2.04);
    float pupil = saturate(1.7 - 4.0 * r2);
    float comb = FieldSin(5.5 * height - .59 * abs(vane));
    float phase = frac(.125 * t) + dot(floor(grid), float2(.28, -.17)) - .061 * abs(quill);
    float open = smoothstep(-.86, .73, FieldSin(phase));
    float shimmer = FieldSin(frac(.5 * t) + dot(q, float3(-.21, -.23, .065)));
    float rise = plume * saturate(1.42 * p.y);
    f.offset = rise * float3(quill * (.022 + .026 * music.y) * open,
                              (.129 + .078 * music.x) * open, (.045 + .065 * music.z) * shimmer);
    f.offset.x += .046 * (1.0 - rise) * shimmer;
    f.hue = .055 + plume * (.34 + .075 * comb + .46 * ring - .285 * pupil);
    f.glow = .085 + plume * (.31 + .15 * open + .07 * comb + ring * (.25 + .125 * shimmer) - .19 * pupil);
    return f;
}

// 119. Shell
// Shell. Two fluted lips open around a shared hinge. The pearl glides
// out on a delayed swell and slips back inside before the lips close.
FieldSample Accent119(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.45 * q.x - .101 * q.z, .54 * q.y + .106 * q.z) + .5;
    grid.x += .48 * floor(grid.y);
    float3 seed = FieldSeed(float3(floor(grid), 119));
    float2 p = 2.0 * frac(grid) - 1.0;
    float side = 2.0 * step(0, p.y) - 1.0;
    float reach = saturate(.64 + .54 * p.x);
    float flute = FieldSin(4.6 * abs(p.y) / (.63 + reach) + .19 * p.x);
    float rim = .97 * p.x * p.x + 1.41 * p.y * p.y - .075 * flute;
    float shell = saturate((1.045 - rim) * 4.0) * saturate(9.0 * (1.0 - abs(p.x)));
    float2 centre = p - float2(.136, 0);
    float pearl = saturate(2.8 - 37.0 * dot(centre, centre));
    float tide = FieldSin(frac(.1875 * t) + seed.y);
    float gape = smoothstep(-.8, .44, tide);
    float reveal = smoothstep(.07, .97, tide);
    float lift = reach * gape * shell;
    float3 lip = float3(-(.075 + .048 * music.y), side * (.14 + .11 * music.x), .071 * flute);
    float3 gem = float3(.127, .078, -(.125 + .089 * music.z));
    f.offset = lerp(lip * lift, gem * reveal, pearl);
    float wash = FieldSin(frac(.1875 * t) + dot(q, float3(.118, -.053, .175)));
    f.offset.y += .055 * (1.0 - shell) * wash;
    f.hue = lerp(.065 + shell * (.36 + .115 * flute + .13 * lift), .49 + .50 * reveal, pearl);
    f.glow = lerp(.09 + shell * (.285 + .12 * flute + .23 * lift), .37 + .61 * reveal, pearl);
    return f;
}

// 120. Cactus
// Cactus. Eight tapered spines hinge out of a fleshy rosette.
// The diagonal spines follow the first four, then tuck back underneath.
FieldSample Accent120(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.71 * q.x + .26 * q.z, .75 * q.y - .25 * q.z) + .5;
    float3 seed = FieldSeed(float3(floor(grid), 120));
    float2 p = 2.0 * frac(grid) - 1.0;
    float2 a = abs(p);
    float axis = max(a.x, a.y);
    float diag = .707107 * (a.x + a.y);
    float radius = max(axis, diag);
    float width = min(min(a.x, a.y), .707107 * abs(a.x - a.y));
    float bevel = step(axis, diag);
    float2 outward = lerp(step(a.yx, a), float2(.707107, .707107), bevel) * sign(p);
    float spine = saturate((.283 - .214 * radius - width) * 9.3) * saturate((1.0 - radius) * 7.8);
    float tip = smoothstep(.12, .85, radius);
    float phase = frac(.375 * t) + seed.x - .145 * bevel - .09 * radius;
    float raise = smoothstep(-.86, .84, FieldSin(phase));
    float thrust = tip * spine * raise;
    float bend = (.059 + .068 * music.y) * (1.0 - raise);
    f.offset = float3(outward * ((.138 + .111 * music.x) * thrust), tip * spine * (.106 * raise - bend));
    float2 skin = p * (1.0 - p * p);
    float swell = FieldSin(frac(.375 * t) + dot(q, float3(.141, .105, .132)));
    f.offset.xy += skin * (.145 * (1.0 - thrust) * (.5 + .5 * swell));
    f.shrink = .14 * thrust;
    float bud = FieldBand(2.4 * radius);
    f.hue = .045 + .24 * bud + spine * (.245 + .37 * tip + .305 * thrust);
    f.glow = .095 + .21 * bud + spine * (.31 + .17 * tip + (.21 + .158 * music.z) * thrust);
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent111(q, t, music);
    else if (slot < 1.5) result = Accent112(q, t, music);
    else if (slot < 2.5) result = Accent113(q, t, music);
    else if (slot < 3.5) result = Accent114(q, t, music);
    else if (slot < 4.5) result = Accent115(q, t, music);
    else if (slot < 5.5) result = Accent116(q, t, music);
    else if (slot < 6.5) result = Accent117(q, t, music);
    else if (slot < 7.5) result = Accent118(q, t, music);
    else if (slot < 8.5) result = Accent119(q, t, music);
    else result = Accent120(q, t, music);
    return result;
}
#endif
