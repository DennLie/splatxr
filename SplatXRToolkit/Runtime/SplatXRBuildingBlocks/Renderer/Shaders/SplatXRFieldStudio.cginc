#if defined(SPLATXR_FIELD_STUDIO)
#define SPLATXR_PAINT_ACTIVE

// Studio programs 61 to 70. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 61. Oil
// Oil. Curved ribbons of impasto with a ridge of warm light running
// beside a cut through to the dark ground. Vary pressure by stroke.
PaintSample Paint61(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float u = dot(q, float3(.51, .08, .24));
    float v = dot(q, float3(-.21, .33, .39)) + .16;
    float drag = .84 * FieldSin(dot(q, float3(.23, .36, -.17))) + .15 * music.y;
    float bend = FieldSin(dot(q, float3(-.69, .74, .41)) - .18 * FieldSin(v));
    float bed = 5.6 * (q.y + .32 * q.z - .25 * FieldSin(u) - .17 * FieldSin(v)) + .37 * bend;
    float rise = .25 * (.51 + .24 * drag) * FieldSlope(u)
               + .17 * (-.21 + .39 * drag) * FieldSlope(v) - .32 * drag;
    float stagger = frac(.618 * floor(bed));
    float across = 3.26 * u + .49 * v + .26 * bend + 1.6 * stagger * stagger;
    float span = frac(across) - .5;
    float3 paint = FieldSeed(float3(floor(bed), floor(across), floor(v * 2.4)));
    float load = saturate(1.38 - 5.2 * span * span);
    float tooth = frac(bed) + .095 * (grain.x - .5) - .49 * span + .55 * (paint.x - .5);
    float lip = load * FieldBand((tooth - .43) * 3.82);
    float cut = load * FieldBand((tooth - .71) * 4.65);
    float ridge = FieldSin(3.2 * tooth + .15 * grain.z);
    float light = saturate(1.72 * sqrt(y) - .15 + .35 * (paint.z - .5));
    float3 glaze = lerp(float3(.008, .016, .101), float3(.18, .056, .002), light);
    float3 oil = max(0, rgb + .53 * (rgb - y));
    oil *= .25 + .52 * paint.y + .36 * load + .19 * ridge - .48 * cut;
    float sheen = lip * (.42 + .58 * paint.x) * (.09 + .46 * light + .085 * music.z);
    float3 tint = lerp(float3(.43, .64, .88), float3(1, .78, .39), light);
    p.rgb = saturate(oil + glaze * (.18 + .52 * load - .46 * cut) + tint * sheen
                     + float3(.017, .011, .11) * (1.0 - paint.y) * (1.0 - load * light));
    float run = 1.0 - .0561 * FieldSlope(v) - .02 * FieldSlope(u);
    p.brush = float3(run, rise, drag * run);
    p.lengthGain = .67 + .18 * load + .1 * lip + .15 * music.x;
    p.narrow = .15 + .12 * cut + .06 * music.w;
    // A band of grazing light travels across the ridges. The distribution
    // of bristles does not move with the audio envelope.
    float sun = FieldSin(.25 * _SplatFieldClock.x + .26 * u + .16 * v + .08 * bend);
    float pressure = dot(music, float4(.31, .26, .25, .18));
    float warm = saturate(.43 + .60 * sun + .15 * paint.z);
    p.rgb = saturate(p.rgb * (1.0 + pressure * (.49 * sun - .16 * cut))
        + pressure * warm * tint * (.049 + .15 * lip + .055 * load));

    // Keep dark edges in the ground. Recover the stroke before the glints.
    // The strongest linear channel preserves saturated cool pigments.
    float body = saturate(18.0 * max(rgb.r, max(rgb.g, rgb.b)) - .14);
    p.rgb = lerp(rgb, p.rgb, body * body);
    p.lengthGain *= body;
    p.narrow *= body;
    return p;
}

// 62. Impression
// Impression. Short diagonal touches of complementary pigments placed
// in patches of sun and sky. Cells stay in the scan as the viewer turns.
PaintSample Paint62(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float skyPatch = FieldSin(dot(q, float3(.22, -.26, .13)));
    float breeze = FieldSin(dot(q, float3(-.37, .25, .26)) + .14 * skyPatch);
    float3 cell = float3(dot(q, float3(3.98, -2.43, 1.71)), dot(q, float3(2.82, 8.46, -2.50)),
                         dot(q, float3(-1.09, 2.40, 6.03)));
    float stroke = FieldSin(dot(q, float3(-.61, 1.28, .36)) - .12 * breeze);
    cell += .106 * (grain - .5) + float3(.27, .61, .38) * breeze + float3(.41, -.32, .29) * stroke;
    cell.x += frac(.618 * floor(cell.y) + .32 * floor(cell.z));
    float3 tuft = FieldSeed(floor(cell));
    float2 d = frac(cell.xy) - .5 + .21 * (tuft.xy - .5);
    float tilt = 1.39 * (tuft.z - .5);
    d.y += d.x * tilt;
    float touch = saturate(1.52 - 4.5 * d.x * d.x - 6.4 * d.y * d.y);
    float dab = step(.48, tuft.x);
    float sun = saturate(.24 + .76 * y + .33 * skyPatch + 2.35 * (tuft.y - .5) + .14 * music.z);
    float3 sky = lerp(float3(.27, .16, .91), float3(.014, .77, .70), dab);
    float3 glow = lerp(float3(1, .77, .07), float3(1, .28, .20), dab);
    float3 fleck = lerp(sky, glow, sun);
    float3 scene = (rgb + .48 * (rgb - y)) * (.56 + .09 * grain.z - .15 * touch);
    float3 light = float3(.051, .059, .12) + y * float3(.35, .29, .16);
    p.rgb = saturate(scene + fleck * (.16 + .57 * sqrt(y)) * (.18 + .94 * touch) + light * (1.0 - touch));
    p.brush = float3(.91, -.48 - .68 * tilt + .19 * music.y * breeze, .29 + .34 * skyPatch);
    p.lengthGain = .34 + .48 * touch + .22 * music.x;
    p.narrow = .16 + .18 * grain.z + .08 * music.w;
    // Alternating patches catch cool skylight and a moving sun.
    float breezePhase = FieldSin(.1875 * _SplatFieldClock.x - .21 * q.y + .12 * q.z + .08 * skyPatch);
    float lightMix = dot(music, float4(.32, .25, .23, .20));
    float3 glint = lerp(sky, glow, saturate(.50 + .66 * breezePhase + .36 * (tuft.y - .5)));
    p.rgb = saturate(p.rgb * (1.0 + lightMix * (.23 * breezePhase - .14))
        + lightMix * (.11 + .16 * touch) * glint);
    return p;
}

// 63. Wash
// Wash. Two wet fronts meet on ivory paper, leaving tide marks.
// Dark grains settle in the cool pools as the warmer wash drains down.
PaintSample Paint63(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float seep = FieldSin(dot(q, float3(.62, -.54, .81)));
    float bend = FieldSin(dot(q, float3(-.73, .41, .76)));
    float flow = FieldSin(1.17 * q.y + .33 * seep + .17 * bend);
    float pool = .57 * flow + .43 * bend;
    float wet = saturate(.5 + .88 * pool);
    float rim = FieldBand((abs(pool) - .39 + .074 * (grain.x - .5)) * 6.5);
    float powder = (1.0 - wet) * grain.z * grain.z;
    float3 paper = float3(1, .955, .86) * (.89 + .11 * grain.y);
    float3 tint = lerp(float3(.014, .042, .076), float3(.081, .026, .009), wet);
    float3 wash = rgb * .91 + tint * (.41 + .59 * saturate(4.0 * y));
    float water = .032 + .28 * y + .082 * wet + .026 * music.x;
    float density = 1.0 - (.22 + .07 * music.y) * rim * (.7 + .6 * grain.z) - (.11 + .08 * music.z) * powder;
    p.rgb = saturate(lerp(wash, paper, water) * density);
    p.brush = float3(.69 * seep, -1, .71 * bend);
    p.lengthGain = .14 + .23 * wet + .112 * music.x * wet;
    p.narrow = .046 + .076 * rim + .05 * music.w;
    // Capillary blooms travel down the paper and leave a tide mark.
    float poolWave = FieldSin(.1875 * _SplatFieldClock.x + .26 * q.y + .16 * pool);
    float flood = dot(music, float4(.27, .33, .28, .12));
    float spread = saturate(.66 + .66 * poolWave - .31 * rim);
    float3 stain = lerp(float3(.025, .24, .45), float3(.51, .12, .072), wet);
    p.rgb = saturate(lerp(p.rgb, p.rgb * .58 + stain * (.22 + .44 * y), flood * spread)
        + flood * (.057 - .06 * poolWave) * paper * (1.0 - powder));
    return p;
}

// 64. Stipple
// Stipple. Tiny offset dots lay down opposite halves of a colour pair.
// At a distance the pairs blend optically into the local scene colour.
PaintSample Paint64(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float3 grid = float3(dot(q, float3(18.24, -2.75, 26.15)), dot(q, float3(19.27, 23.05, -11.01)),
                         dot(q, float3(-17.89, 22.02, 14.80)));
    grid += .38 * (grain - .5);
    float3 seed = FieldSeed(floor(grid));
    float3 delta = frac(grid) - .5 + .38 * (seed - .5);
    float mark = saturate(1.66 - 4.8 * dot(delta, delta));
    float3 pair = seed.x < .333 ? float3(.98, -.25, -.36) :
                 (seed.x < .667 ? float3(-.72, .29, -.74) : float3(.48, -.04, -.99));
    float signum = 2.0 * step(.5, seed.y) - 1.0;
    float chroma = (.045 + .48 * min(y, 1.0 - y)) * (1.0 + .22 * music.z);
    float ink = signum * (.32 + .68 * mark) * chroma;
    float3 base = rgb * (.83 + .33 * mark) + .016 + .027 * music.y * (1.0 - mark);
    p.rgb = saturate(base + pair * ink);
    p.brush = float3(seed.z - .5, .37, grain.z - .5);
    p.lengthGain = .01 + .037 * mark + .04 * music.w * mark;
    p.narrow = .08 + .15 * (1.0 - mark) + .057 * music.x;
    // Each dot joins one of two complementary choruses.
    float orbit = FieldSin(.25 * _SplatFieldClock.x + .14 * (q.x - q.z) + .1 * seed.z);
    float chorus = dot(music, float4(.23, .36, .24, .17));
    float accent = .63 * orbit + .37 * signum;
    p.rgb = saturate(p.rgb + pair * accent * chorus * (.13 + .19 * mark)
        + chorus * orbit * float3(.066, .038, .054));
    return p;
}

// 65. Knife
// Knife. A flat steel blade leaves tilted slabs and a hard bead of paint.
// Narrow skips and broken ends reveal the slate underpainting.
PaintSample Paint65(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float3 pull = float3(.8, .48, .36);
    float3 side = float3(-.6, .64, .48);
    float across = dot(q, side) * 6.6;
    float along = dot(q, pull) * 2.35 + floor(across) * .42;
    float depth = dot(q.yz, float2(-.6, .8)) * 4.3;
    float3 blade = FieldSeed(floor(float3(along, across, depth)));
    float slope = 1.5 * (blade.x - .5);
    float edge = frac(across) - .5 - slope * (frac(along) - .5);
    float strip = saturate(22.0 * (.43 - abs(edge) + .062 * (grain.y - .5)));
    float skip = step(.68, frac(12.0 * edge + .46 * grain.x)) * saturate((.61 - grain.y) * 2.1);
    float coat = strip * (1.0 - skip) * saturate(8.0 * (.92 - frac(along) + .13 * grain.z));
    float bead = FieldBand((edge - .31) * 14.0) * coat;
    float3 slate = rgb * float3(.69, .66, .82) + float3(.016, .039, .081);
    float3 slab = rgb + .31 * (rgb - y) + lerp(float3(.061, .012, .007), float3(.096, .064, .023), blade.z);
    float3 pigment = lerp(slate, slab * (.81 + .33 * blade.y + .07 * music.y), coat);
    p.rgb = saturate(pigment + bead * float3(.22, .19, .128) * (.73 + .27 * music.z));
    p.brush = pull + side * (.356 * slope);
    p.lengthGain = .30 + (.53 + .18 * music.x) * coat;
    p.narrow = .089 + .23 * skip + .068 * music.w;
    // A flat blade catches light, then leaves a cool strip in its wake.
    float streak = FieldSin(.25 * _SplatFieldClock.x - .27 * along + .19 * strip);
    float steel = dot(music, float4(.27, .23, .28, .22));
    float3 flash = lerp(float3(.10, .33, .65), float3(.98, .68, .15), .5 + .5 * streak);
    p.rgb = saturate(p.rgb * (1.0 + steel * (.39 * streak - .17 * skip))
        + steel * flash * (.093 + .071 * strip + .19 * bead));
    return p;
}

// 66. Woodcut
// Woodcut. A curved gouge lifts tapered slivers out of a two-ink block.
// The bass draws out the cuts and the treble catches the exposed paper.
PaintSample Paint66(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float tone = sqrt(y);
    float u = frac(dot(q, float3(1.35, .51, .66)) + .5) - .5;
    float v = dot(q, float3(-1.60, 8.0, -1.20)) + 3.46 * u * u;
    float taper = 1.0 - 4.0 * u * u;
    float kerf = abs(frac(v + .47 + .06 * grain.x) - .5);
    float cut = saturate(15.0 * ((.10 + .30 * tone) * taper - kerf) + .4) * saturate(5.0 * taper);
    float stain = tone * saturate(4.2 * (tone - .19));
    float3 block = lerp(float3(.011, .015, .029), float3(.46, .10, .036), stain);
    float3 paper = float3(1.0, .75, .44) * (.13 + .73 * tone + .05 * music.z);
    float bare = saturate(cut + .64 * saturate(2.5 * (tone - .55)));
    p.rgb = saturate(.16 * rgb + lerp(block, paper, bare));
    p.brush = float3(1.0 + .441 * u, .236 - 1.305 * u, .24 + .106 * u);
    p.lengthGain = .28 + .43 * cut + .19 * music.x * taper + .07 * music.w;
    p.narrow = .14 + .16 * cut + .08 * music.y;
    // Remove a strip of relief along the wood grain on each pass.
    float printWave = FieldSin(.25 * _SplatFieldClock.x + .117 * q.x + .077 * q.y + .092 * taper);
    float press = dot(music, float4(.28, .34, .18, .2));
    float guardInk = saturate(.31 - .72 * printWave + .22 * cut);
    p.rgb = saturate(lerp(p.rgb, block, press * .46 * guardInk)
        + paper * press * .14 * saturate(printWave) * (.58 + .42 * bare));
    return p;
}

// 67. Charcoal
// Charcoal. A dragged stick leaves a smoky bed and sharp graphite seams.
// Bass presses the broad side into the grain and highs polish the ridges.
PaintSample Paint67(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float bend = .68 * q.x + .40 * q.z;
    float drag = dot(q, float3(-1.35, 2.70, .47)) + .33 * FieldSin(bend);
    float smudge = FieldBand(2.12 * (frac(drag + .50) - .5));
    float ridge = FieldBand(7.2 * (frac(4.25 * drag + .14 * grain.z) - .5));
    float dust = smudge * (.33 + .67 * grain.x);
    float load = (.43 + .12 * music.x) * dust + .39 * ridge;
    float tooth = grain.y * grain.y * (.18 + .09 * music.z * ridge);
    float value = (.67 * y + .40 * sqrt(y)) * (1.0 + tooth - load);
    float3 ash = lerp(float3(.009, .014, .022), float3(.91, .855, .77), value);
    p.rgb = saturate(.085 * rgb + ash);
    float lean = .542 - .071 * FieldSlope(bend) + .15 * (grain.y - .5);
    p.brush = float3(1.0, lean + .055 * music.w, -.24);
    p.lengthGain = .34 + .30 * smudge + .21 * ridge + .16 * music.y;
    p.narrow = .13 + .19 * ridge + .06 * music.z;
    // Lift charcoal with a soft diagonal eraser. Darken under its heel.
    float sweep = FieldSin(.1875 * _SplatFieldClock.x + .166 * q.x + .145 * q.y - .112 * smudge);
    float chalk = dot(music, float4(.32, .35, .22, .11));
    float erase = saturate(.27 + .84 * sweep - .22 * ridge);
    p.rgb = saturate(p.rgb * (1.0 + chalk * (.34 * sweep - .16 * load))
        + float3(.98, .89, .78) * (.19 * chalk * erase));
    return p;
}

// 68. Engraving
// Engraving. A second family of incisions closes the gaps in the shadows.
// Bass deepens the first pass and treble warms the copper between crossings.
PaintSample Paint68(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float tone = sqrt(y);
    float shade = 1.0 - tone;
    float swell = FieldSin(.41 * q.z + .70 * q.y);
    float a = dot(q, float3(-8.5, 16.8, 5.3)) + .30 * swell;
    float b = dot(q, float3(6.1, 14.4, -5.7)) - .19 * swell;
    float2 gap = abs(frac(float2(a, b) + .035 * grain.xy) - .5);
    float hatch = saturate(.5 + 15.0 * (.012 + .23 * shade - gap.x));
    float crossInk = saturate(.5 + 15.0 * (.205 * shade - .026 - gap.y)) * saturate(2.3 * (shade - .20));
    float etched = 1.0 - (1.0 - (.75 + .09 * music.x) * hatch) * (1.0 - .83 * crossInk);
    float3 stock = lerp(float3(.14, .060, .028), float3(.65, .837, .717), tone);
    float3 ink = float3(.006, .025, .024) + float3(.21, .051, .009) * crossInk * (.36 + .48 * music.z);
    p.rgb = saturate(.19 * rgb + lerp(stock * (.48 + .52 * tone), ink, etched));
    float turn = saturate(2.5 * (crossInk - hatch));
    p.brush = float3(1.0, .55 - .915 * turn, -.15 + .30 * turn);
    p.lengthGain = .21 + .51 * etched + .17 * music.y * crossInk + .10 * music.w * hatch;
    p.narrow = .20 + .12 * etched + .07 * music.z;
    // Reveal the polished copper plate between the engraved lines.
    float pan = FieldSin(.25 * _SplatFieldClock.x + .14 * q.y + .11 * q.z + .08 * swell);
    float polish = dot(music, float4(.26, .24, .38, .12));
    float gleam = polish * saturate(.58 + .65 * pan) * (1.0 - .52 * etched);
    p.rgb = saturate(p.rgb * (1.0 - polish * (.16 - .37 * pan))
        + float3(.35, .115, .052) * gleam);
    return p;
}

// 69. Screenprint
// Screenprint. Misregistered stencils leave single-ink lips at each overlap.
// Mids change the yellow ink load and attacks pull the squeegee at the lips.
PaintSample Paint69(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float tone = sqrt(y);
    float wave = FieldSin(dot(q, float3(.71, -.32, .42)));
    float span = dot(q, float3(.44, .76, -.28)) + .21 * wave;
    float2 edge = abs(frac(span + float2(-.024, .032)) - .5);
    float2 plate = saturate(29.0 * (.264 - edge));
    float lip = abs(plate.x - plate.y);
    float red = saturate(2.9 * (tone - .30) + .81 * plate.x + 1.6 * (rgb.r - rgb.b));
    float yellow = saturate(2.8 * (tone - .515) + .92 * plate.y + 1.35 * (rgb.g - rgb.b));
    float2 load = float2(red, yellow) * (.78 + .22 * plate);
    float3 first = lerp(float3(.014, .044, .246), float3(.86, .055, .05), load.x);
    float3 over = lerp(float3(.018, .371, .36), float3(.97, .58, .063), load.x);
    float3 printInk = lerp(first, over, load.y * (.91 + .09 * music.y));
    float stock = .14 * saturate(3.1 * (tone - .69)) + (.018 + .048 * music.z) * lip;
    p.rgb = saturate(.23 * rgb + (.27 + .56 * tone) * printInk + stock);
    p.brush = float3(1.0, .22 - .61 * plate.y, -.32 + .54 * plate.x);
    p.lengthGain = .08 + .21 * lip + .14 * music.x * load.x + .13 * music.w * lip;
    p.narrow = .035 + .17 * lip + .08 * music.z * load.y;
    // Alternate exposure of the red and yellow printing screens.
    float registerWave = FieldSin(.1875 * _SplatFieldClock.x - .17 * q.x + .10 * wave);
    float printMix = dot(music, float4(.2, .4, .25, .15));
    float3 screen = lerp(float3(.026, .204, .36), float3(1, .53, .045), .5 + .5 * registerWave);
    p.rgb = saturate(p.rgb * (1.0 - (.11 + .16 * lip) * printMix)
        + screen * printMix * (.18 + .16 * yellow + .061 * red));
    return p;
}

// 70. Blueprint
// Blueprint. White ruling, short perpendicular ticks and registration rings.
// Bass fills the rings, mids extend the rules and highs sharpen the ticks.
PaintSample Paint70(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float2 page = 2.0 * q.xy + float2(.62, -.77) * q.z;
    float2 d = abs(frac(page + .5) - .5);
    float2 pitch = abs(frac(10.0 * page + .5) - .5);
    float rule = saturate(60.0 * (.023 - min(d.x, d.y)));
    float2 ticks = saturate(26.0 * (.095 - d.yx)) * saturate(7.5 * (.15 - pitch));
    float tick = max(ticks.x, ticks.y);
    float ring = FieldBand(190.0 * (dot(d, d) - .012));
    float marks = max(rule, max(tick * (.64 + .18 * music.z), ring * (.77 + .20 * music.x)));
    float tone = sqrt(y);
    float3 blue = float3(.004, .016, .085) + float3(.08, .38, .72) * y + float3(0, .08, .20) * tone;
    float guide = saturate(10.0 * (.11 - min(pitch.x, pitch.y)));
    float coat = (.027 + .018 * music.x) * guide + marks * (.15 + .56 * tone + .045 * music.w);
    p.rgb = saturate(lerp(blue + .13 * rgb, float3(.85, .97, 1.0), coat));
    float upright = lerp(step(d.x, d.y), step(ticks.y, ticks.x), tick);
    p.brush = float3(1.0 - upright, upright, -.08 + .12 * upright);
    p.lengthGain = .10 + .48 * max(rule, tick) + .19 * music.y * rule;
    p.narrow = .07 + .17 * max(rule, tick) + .08 * music.z * tick;
    // A ruler sweeps across the drawing and energizes the construction marks.
    float scan = FieldSin(.25 * _SplatFieldClock.x - .145 * q.x + .055 * q.z);
    float tracer = dot(music, float4(.34, .17, .32, .17)) * saturate(.57 + .74 * scan);
    p.rgb = saturate(p.rgb * (1.0 + .62 * tracer)
        + tracer * float3(.058, .29, .41) * (.32 + .39 * rule + .29 * guide));
    return p;
}

PaintSample PaintProgram(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample result = (PaintSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Paint61(q, rgb, y, grain, music);
    else if (slot < 1.5) result = Paint62(q, rgb, y, grain, music);
    else if (slot < 2.5) result = Paint63(q, rgb, y, grain, music);
    else if (slot < 3.5) result = Paint64(q, rgb, y, grain, music);
    else if (slot < 4.5) result = Paint65(q, rgb, y, grain, music);
    else if (slot < 5.5) result = Paint66(q, rgb, y, grain, music);
    else if (slot < 6.5) result = Paint67(q, rgb, y, grain, music);
    else if (slot < 7.5) result = Paint68(q, rgb, y, grain, music);
    else if (slot < 8.5) result = Paint69(q, rgb, y, grain, music);
    else result = Paint70(q, rgb, y, grain, music);
    return result;
}
#endif
