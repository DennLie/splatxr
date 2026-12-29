#if defined(SPLATXR_FIELD_MECHANICS)
#define SPLATXR_ACCENT_ACTIVE

// Mechanics programs 25 to 30. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 25. Fan
// A lacquer fan spreads from a low, off-center pin, one wing leading the other.
// Bare gold ribs become pleats under the leaf and meet its scalloped trim.
FieldSample Accent25(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float depth = sqrt(.09 + q.z * q.z);
    float2 p = q.xy + float2(1.12 + .12 * q.z, 1.68 + .28 * depth);
    float radius = sqrt(dot(p, p) + .20);
    float2 n = p / radius;
    float span = dot(n, float2(.96, -.28));
    float upright = dot(n, float2(.28, .96));
    float spread = .5 + .5 * FieldSin(.25 * t - .25 - .055 * span);
    float wing = smoothstep(-.14, .14, .075 + .91 * spread - abs(span));
    float fold = FieldSin(.25 + span * (4.65 - .75 * spread));
    float ray = .5 + .5 * fold;
    float rib = FieldBand(4.0 * (1.0 - fold));
    float rim = radius - (4.55 + .26 * depth + .14 * fold);
    float leaf = smoothstep(1.05, 1.46, radius);
    float fan = wing * smoothstep(.16, .43, upright) * (1.0 - smoothstep(.05, .38, rim));
    float panel = fan * max(leaf, rib);
    float gilt = max(rib, FieldBand(4.3 * (rim + .14)));
    float swing = span * (spread - .27) * (.17 + .13 * music.x);
    float pleat = fold * (.046 + .068 * music.y);
    f.offset = (fan * leaf) * float3(float2(n.y, -n.x) * swing + n * (.048 * ray), pleat);
    f.shrink = .13 * panel * (1.0 - ray);
    f.hue = .07 + panel * (.26 + .20 * ray + .45 * gilt);
    f.glow = .12 + panel * (.18 + .23 * ray + (.32 + .13 * music.z) * gilt);
    return f;
}

// 26. Paperfold
// Bass opens the concertina. Midrange carries the bend along diagonal hinges.
// Opposing panels share their creases, where treble catches the gold leaf.
FieldSample Accent26(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(.8, .6, 0);
    float3 hinge = float3(.48, -.64, .6);
    float3 lift = float3(-.36, .48, .8);
    float u = frac(.375 * dot(across, q) + .25) - .5;
    float pleat = 4.0 * abs(u) - 1.0;
    float side = sign(u);
    float run = .09375 * dot(hinge, q);
    float phase = run - .125 * t;
    float depth = .135 + .155 * music.x;
    float bend = depth * (.16 + .32 * music.y);
    float height = .52 * depth + bend * FieldSin(phase);
    float3 slope = 1.5 * side * height * across
                 + .09375 * pleat * bend * FieldSlope(phase) * hinge;
    FieldShear(f, lift, pleat * height, slope);
    float foil = FieldBand(4.0 * (1.0 - abs(pleat)));
    float gleam = .5 + .5 * FieldSin(2.0 * run - .375 * t + .16 * pleat);
    float gold = .46 + .23 * music.z + .11 * music.w + .18 * gleam;
    f.hue = lerp(.27 + .16 * side, 1.0, foil);
    f.glow = lerp(.17 + .06 * side, gold, foil);
    return f;
}

// 27. Zipper
// Each tooth peels back as the slider passes. A lifting tab pulls the two sides in opposite directions.
FieldSample Accent27(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float u = dot(q.xz, float2(.25, .1875));
    float lane = floor(u + .5);
    float along = q.y + dot(q.xz, float2(-.15, .20));
    float row = 12.0 * (frac(.25 * along + .5) - .5);
    float scallop = FieldSin(row);
    float across = 3.2 * (u - lane) - .09 * scallop;
    float side = across < 0.0 ? -1.0 : 1.0;
    float tooth = .5 - .5 * side * scallop;
    float center = floor(row + .5 + .25 * side) - .25 * side;
    float head = (5.77 + .53 * music.y) * FieldSin(.125 * t + .1875 * lane) + .36 * music.w;
    float gap = head - lerp(row, center, tooth);
    float opened = smoothstep(-1.22, 1.22, gap);
    float seam = FieldBand(.84 * across) * saturate(6.0 - abs(row));
    float slider = seam * FieldBand(1.61 * across) * FieldBand(.58 * (row - head));
    float pull = seam * opened * (.46 + .54 * tooth) * (.315 + .116 * music.x);
    float tab = .23 * slider + pull * (.36 + .31 * tooth);
    float tension = .035 + .100 * music.z;
    f.offset = float3(.8 * side * pull + .6 * tab, tension * (slider - tooth * opened * seam), .6 * side * pull - .8 * tab);
    f.shrink = .19 * seam * opened * (1.0 - .52 * tooth);
    float metal = seam * lerp(tooth, 1.0, FieldBand(5.0 * across));
    f.hue = .08 + .36 * metal + .55 * slider;
    f.glow = .14 * seam + (.32 + .09 * music.z) * metal + .44 * slider;
    return f;
}

// 28. Hourglass
// Hourglass. Two tapered sheets trade sand through a fine central thread.
// Mirrored fill heights balance the draining funnel and the rising mound.
FieldSample Accent28(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 axis = float2(.8, .6);
    float x = 2.0 * frac(.375 * dot(q.xz, axis) + .5) - 1.0;
    float y = 2.0 * frac(.3125 * q.y + .5) - 1.0;
    float phase = frac(.125 * t) + frac(.035 * dot(q.xz, float2(-.6, .8)));
    float flow = FieldSin(phase);
    float level = .5 + .44 * FieldSin(phase + .25) + .13 * abs(x) * flow * flow;
    float cap = saturate((.98 - abs(y)) * 10.0);
    float edge = .050 + (.74 + .08 * music.y) * abs(y) - abs(x);
    float face = cap * saturate(.5 + 7.0 * edge);
    float rim = cap * FieldBand(8.0 * edge);
    float side = clamp(12.0 * y, -1.0, 1.0);
    float sand = face * saturate(.5 + 7.0 * (side * level - y));
    float lip = face * FieldBand(7.0 * (abs(y) - level));
    float strand = cap * FieldBand(9.0 * x) * saturate(1.0 + 8.0 * (level - abs(y)));
    float pinch = -clamp(3.0 * x, -1.0, 1.0) * ((.046 + .044 * music.y) * rim + .08 * side * flow * sand);
    float lift = -flow * (.145 + .085 * music.x) * lerp(side * (.55 * sand + .45 * lip), 1.0, strand);
    f.offset = float3(axis.x * pinch, lift, axis.y * pinch);
    float pour = strand * abs(flow);
    f.shrink = .12 * pour;
    f.hue = saturate(.06 + .34 * rim + .67 * sand + .24 * lip + .83 * pour);
    f.glow = saturate(.08 + .43 * sand + (.21 + .12 * music.z) * rim + .33 * lip + .61 * pour);
    return f;
}

// 29. Letterpress
// Staggered round and oblong dies press into the scan on successive half beats.
// The shoulders cut a shallow groove while the raised print holds its ink.
FieldSample Accent29(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 p = .45 * float2(dot(q, float3(.8, 0, .6)), dot(q, float3(-.36, .8, .48))) + .5;
    p.x += .382 * floor(p.y);
    float3 seed = FieldSeed(float3(floor(p), 29));
    float2 d = frac(p) - .5 - .14 * (seed.xy - .5);
    float bar = step(.5, seed.z);
    d = seed.z > .75 ? d.yx : d;
    d.x -= clamp(d.x, -.22 * bar, .22 * bar);
    float r2 = dot(d, d) * lerp(6.25, 25.0, bar);
    float face = saturate((.76 - r2) * 3.0);
    float lip = saturate((1.0 - r2) * 4.0) - face;
    float age = frac(.5 * t + .5 - .25 * floor(4.0 * seed.y));
    float press = FieldBand((age - .18) * 5.6);
    float lift = FieldBand((age - .54) * 2.2);
    float ink = FieldBand((age - .61) * 2.6);
    float relief = (.12 + .15 * music.x) * lift - (.05 + .07 * music.w) * press;
    f.offset = float3(.48, .6, -.64) * (face * relief - .055 * lip * lift);
    f.offset += float3(.8, 0, .6) * ((seed.x - .5) * .18 * music.y * face * lift);
    f.hue = .06 + .42 * lip * lift + face * (.14 + .09 * bar + .70 * ink);
    f.glow = .14 + lip * (.49 + .29 * music.z) * lift + face * (.17 + .54 * ink);
    return f;
}

// 30. VaultDial
// Three arched vault bolts slide in opposite directions and seat half a beat apart.
// Brass registration marks line up across the rails when the last bolt catches.
FieldSample Accent30(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float along = .8 * q.x + .6 * q.z;
    float depth = .8 * q.z - .6 * q.x;
    float arch2 = along * along + .64;
    float invArch = rsqrt(arch2);
    float course = 1.1 * (q.y + .44 * arch2 * invArch + .14 * depth);
    float row = floor(course + .5);
    float bolt = row - 3.0 * floor((row + .5) * (1.0 / 3.0));
    float side = 2.0 * abs(bolt - 1.0) - 1.0;
    float edge = abs(course - row);
    float body = 1.0 - smoothstep(.31, .50, edge);
    float bevel = FieldBand((edge - .3) * 8.0);
    float u = frac(.25 * t - .125 * bolt);
    float locked = smoothstep(0.0, .25, u) * (1.0 - smoothstep(.56, .75, u));
    float catchMark = FieldBand((u - .25) * 9.0);
    float stroke = side * (.165 + .08 * music.x);
    float slide = stroke * locked;
    float seat = .085 * music.y * locked + (.025 + .02 * music.w) * catchMark;
    float mark = FieldBand((frac(.4 * (along + stroke) + .5) - .5) * 8.0);
    f.offset = body * float3(.8 * slide - .6 * seat, -.44 * along * invArch * slide, .6 * slide + .8 * seat);
    f.shrink = .07 * bevel * locked;
    f.hue = .12 + body * (.06 + .12 * locked + .39 * bevel + .19 * mark + .11 * catchMark);
    f.glow = .13 + body * (.15 + .09 * locked + .27 * bevel + .1 * mark + (.13 + .13 * music.z) * catchMark);
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent25(q, t, music);
    else if (slot < 1.5) result = Accent26(q, t, music);
    else if (slot < 2.5) result = Accent27(q, t, music);
    else if (slot < 3.5) result = Accent28(q, t, music);
    else if (slot < 4.5) result = Accent29(q, t, music);
    else result = Accent30(q, t, music);
    return result;
}
#endif
