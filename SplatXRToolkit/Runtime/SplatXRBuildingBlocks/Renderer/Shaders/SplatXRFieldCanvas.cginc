#if defined(SPLATXR_FIELD_CANVAS)
#define SPLATXR_PAINT_ACTIVE

// Canvas programs 71 to 80. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 71. LeadGlass
// Three intersecting cuts divide a warped window into jewel panes.
// The bass draws out the lead cames and the treble catches the bevel.
PaintSample Paint71(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float2 uv = float2(dot(q, float3(2.4, 1.3, 2.1)), dot(q, float3(-1.35, 2.45, .8)));
    uv += .74 * abs(frac(uv.yx * float2(.45, .31) + float2(.23, .17)) - .5);
    float3 cuts = float3(uv, dot(uv, float2(.65, .76)) + .31);
    float3 dye = FieldSeed(floor(cuts));
    float3 gap = .5 - abs(frac(cuts) - .5);
    float edge = min(min(gap.x, gap.y), gap.z);
    float lead = saturate((.049 - edge) * 28.0);
    float bevel = FieldBand((edge - .064) * 26.0);
    float3 jewel = lerp(float3(.048, .128, .98), float3(.005, .62, .49), saturate((dye.x - .21) * 4.2));
    jewel = lerp(jewel, float3(1, .055 + .42 * dye.z * dye.z, .024), step(.61, dye.x));
    float3 pane = rgb * (.56 + .34 * jewel) + (.081 + .62 * y + .024 * music.y) * jewel;
    pane += (.035 + .14 * y) * bevel * (.84 + .22 * grain.x + .39 * music.z);
    p.rgb = saturate(lerp(pane, float3(.005, .008, .016) + .088 * rgb, lead));
    p.brush = gap.x < gap.y ? float3(-.77, 1, .26) : float3(1, .42, .38);
    p.brush = gap.z < min(gap.x, gap.y) ? float3(1, -.48, .39) : p.brush;
    p.lengthGain = .12 + .14 * dye.y + (.19 + .10 * music.x) * lead;
    p.narrow = .052 + .14 * lead;
    // Coloured light crosses intact panes. Keep the lead opaque.
    float cast = FieldSin(.1875 * _SplatFieldClock.x + .21 * q.x - .10 * q.z + .16 * dye.x);
    float light = dot(music, float4(.31, .23, .29, .17)) * (1.0 - lead);
    float3 beam = lerp(jewel.brg, jewel.rgb, .5 + .5 * cast);
    p.rgb = saturate(p.rgb * (1.0 + .48 * light * cast)
        + light * (.23 + .20 * cast) * beam * (1.0 + .23 * bevel));
    return p;
}

// 72. Kintsugi
// A broken gold spine sprouts fine tapered forks in petrol enamel.
// Low notes lengthen the inlay and high notes polish its round crest.
PaintSample Paint72(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float2 uv = float2(q.x + .58 * q.z, q.y - .69 * q.z);
    float2 bend = frac(float2(1.26 * uv.y + .23 * q.x, 3.48 * uv.y - .64 * q.x + .32 * q.z) + float2(.17, .61)) - .5;
    float kink = frac(dot(q, float3(.53, -.45, .34))) - .5;
    float spine = frac(1.27 * uv.x + 1.32 * abs(kink) + .26 * uv.y + dot(abs(bend), float2(.49, .19))) - .5;
    float twig = 1.68 * uv.y + .46 * uv.x - .79 * abs(spine) - .25 * spine + .22 * abs(frac(3.21 * uv.x) - .5);
    float forkGap = .73 * abs(frac(twig) - .5) + .095 * abs(spine);
    float seam = min(abs(spine), forkGap);
    float foil = saturate((.041 - seam) * 38.0);
    float crest = FieldBand((seam - .009) * 48.0);
    float3 glaze = float3(.003, .026, .054) * (.92 + .16 * grain.x + .16 * music.y);
    float3 enamel = rgb * float3(.65, .81, .84) + glaze + y * y * float3(.43, .32, .19);
    float polish = .14 + .26 * grain.z + (.38 + .20 * music.z) * crest;
    float3 gold = lerp(float3(.53, .15, .017), float3(1, .79, .25), polish);
    p.rgb = saturate(lerp(enamel, gold * (.85 + .15 * y) + .06 * rgb, foil));
    float lean = -.20 + .47 * sign(kink) - dot(sign(bend), float2(.49, .52));
    p.brush = forkGap < abs(spine) ? float3(sign(spine), .64, .18) : float3(lean, 1, -.18);
    p.lengthGain = .11 + .045 * music.y + (.52 + .13 * music.x) * foil;
    p.narrow = .038 + .24 * foil;
    // Follow the lacquer seam with a moving glint, not the viewer.
    float polishWave = FieldSin(.25 * _SplatFieldClock.x + .22 * q.y + .094 * q.x + .1 * spine);
    float gloss = dot(music, float4(.23, .23, .39, .15));
    float specular = saturate(.32 + .75 * polishWave - .15 * abs(spine));
    p.rgb = saturate(p.rgb * (1.0 + gloss * (.44 * polishWave - .084))
        + gold * specular * gloss * (.146 + .23 * foil + .08 * crest));
    return p;
}

// 73. Tessera
// Staggered courses of hand-set stone with chipped, light-catching rims.
// Bass spreads each stone and treble rakes across the raised edges.
PaintSample Paint73(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float row = 7.7 * q.y + 3.1 * q.z + .34 * FieldSin(.62 * q.x + .38 * q.z);
    float col = 6.2 * q.x + 3.85 * q.z + .42 * floor(row) + .36 * abs(frac(.37 * row) - .5);
    col += .19 * FieldSin(.34 * col + .163 * floor(row));
    float3 chip = FieldSeed(float3(floor(col), floor(row), 0));
    float2 inset = frac(float2(col, row)) - .5;
    float tilt = (chip.x - .5) * .25;
    float2 cut = inset + float2(inset.y, -inset.x) * tilt;
    float rim = max(abs(cut.x), abs(cut.y)) + .018 * (grain.x - .5);
    float stone = saturate((.48 - rim) * 24.0);
    float facet = abs(cut.x) > abs(cut.y) ? -cut.x : cut.y;
    float relief = saturate((rim - .335) * 9.5) * facet;
    float3 rock = lerp(float3(.029, .21, .29), float3(.71, .18, .046), saturate((chip.y - .28) * 6.0));
    rock = lerp(rock, float3(.78, .65, .38), saturate((chip.y - .59) * 3.8));
    float3 face = rgb * (.58 + .28 * chip.z) + rock * (.097 + .60 * y + .017 * music.y);
    float3 grout = float3(.018, .013, .008) + .16 * rgb;
    p.rgb = saturate(lerp(grout, face * (1.0 + relief * (.84 + .24 * music.z)), stone));
    p.brush = float3(1, tilt, .25);
    p.lengthGain = .08 + .12 * chip.y + .09 * music.x * stone;
    p.narrow = .055 + .09 * (1.0 - stone);
    // Light runs along the courses and turns at each individual facet.
    float rake = FieldSin(.25 * _SplatFieldClock.x - .026 * floor(row) + .18 * chip.x);
    float shine = dot(music, float4(.34, .18, .32, .16)) * stone;
    p.rgb = saturate(p.rgb * (1.0 + shine * (.5 * rake + .26 * facet))
        + shine * rock * saturate(.13 + .21 * rake + .14 * relief));
    return p;
}

// 74. Fresco
// Sun-faded earth pigments break away to expose uneven islands of lime.
// Mids extend the dry strokes and treble grazes only the chipped lips.
PaintSample Paint74(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float2 wall = float2(q.x + .52 * q.z, q.y - .70 * q.z);
    float broad = FieldSin(.53 * wall.x + .19 * wall.y);
    float rake = FieldSin(.78 * wall.y - .13 * broad);
    float chips = FieldSin(1.84 * wall.x - 1.37 * wall.y + .14 * rake + .056 * q.z);
    float grit = FieldSin(4.7 * wall.x + 3.11 * wall.y + .37 * chips + .64 * q.z);
    float wear = .56 * broad + .48 * rake + .26 * chips + .097 * (grain.x - .5) + .11 * grit;
    float loss = saturate((wear - .49) * 10.0);
    float fissure = FieldBand((wear - .47) * 9.0);
    float lip = FieldBand((wear - .61) * 11.0);
    float3 earth = lerp(float3(.06, .14, .23), float3(.58, .14, .044), .50 + .32 * rake + .17 * broad);
    float3 wash = .63 * rgb + (.082 + .52 * y + .017 * music.x) * earth + .15 * y + .021;
    float3 lime = float3(.95, .83, .64) * (.16 + .70 * y);
    float3 plaster = lerp(wash, lime, .49 * loss) * (.955 + .09 * grain.y - .38 * fissure);
    p.rgb = saturate(plaster + lime * (.19 + .08 * music.z) * lip);
    p.brush = float3(1, .24 * broad + .19 * rake, .33);
    p.lengthGain = .29 + .16 * abs(rake) + .13 * music.y;
    p.narrow = .066 + .076 * grain.z + .025 * music.x;
    // A wet patch seeps into the plaster before the lime dries.
    float damp = FieldSin(.1875 * _SplatFieldClock.x + .13 * q.y + .076 * wear);
    float hydrate = dot(music, float4(.37, .23, .25, .15));
    float edge = saturate(.56 - .65 * damp - .22 * loss);
    p.rgb = saturate(lerp(p.rgb, wash * .64 + .14 * earth, edge * hydrate)
        + hydrate * lime * saturate(.078 + .24 * damp + .18 * lip));
    return p;
}

// 75. LoomGobelin
// Two-over-two twill crosses indigo and gold warp with madder weft.
// The mids draw out the yarn and the treble picks out its paired plies.
PaintSample Paint75(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float u = 8.9 * q.x + .26 * q.y + 4.91 * q.z;
    float v = -.16 * q.x + 9.21 * q.y - 4.41 * q.z + .13 * FieldSin(.11 * u);
    float2 strand = frac(float2(u, v)) - .5;
    float2 arch = saturate(1.0 - 4.3 * strand * strand);
    float twill = step(.5, frac(.25 * (floor(u) - floor(v))));
    float warp = saturate(.5 + 4.0 * (arch.x - arch.y + .46 * (2.0 * twill - 1.0)));
    float loft = lerp(arch.y, arch.x, warp);
    float ply = FieldBand((abs(lerp(strand.y, strand.x, warp)) - .18) * 9.0);
    float gilt = step(.785, frac(.179 * floor(u) + .14));
    float3 silk = lerp(float3(.045, .127, .53), float3(.90, .54, .092), gilt);
    float3 thread = lerp(float3(.66, .039, .096), silk, warp);
    float3 yarn = .72 * rgb + thread * (.094 + .52 * y);
    float sheen = (.25 + .11 * music.z) * ply * (.9 + .2 * grain.y - .77 * abs(twill - warp));
    p.rgb = saturate(yarn * (.57 + .56 * loft + sheen));
    p.brush = lerp(float3(1, .04, .3), float3(-.07, 1, -.28), warp);
    p.lengthGain = .48 + .29 * loft + .15 * music.y;
    p.narrow = .25 + .09 * loft + .025 * music.x;
    // Shuttle a highlight from warp to weft across the tapestry.
    float shuttle = FieldSin(.25 * _SplatFieldClock.x + .19 * q.x - .08 * q.y + .15 * warp);
    float threadLight = dot(music, float4(.24, .33, .24, .19));
    float3 foil = lerp(float3(.047, .13, .27), float3(.74, .41, .062), saturate(.5 + .59 * shuttle));
    p.rgb = saturate(p.rgb * (1.0 + threadLight * (.38 * shuttle - .11 * loft))
        + threadLight * foil * (.18 + .12 * gilt + .06 * loft));
    return p;
}

// 76. Cubist
// Intersecting prisms split into six planes. Adjacent faces trade light across a hinge.
PaintSample Paint76(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float3 cuts = float3(dot(q, float3(1.73, .62, -.81)), dot(q, float3(-.72, 2.14, 1.12)),
                         dot(q, float3(.84, -.53, 1.95))) + float3(.17, .49, .31);
    float3 v = abs(2.0 * frac(.5 * cuts) - 1.0);
    float top = step(max(v.x, v.z), v.y);
    float tip = (1.0 - top) * step(v.x, v.z);
    float fold = lerp(lerp(v.y - v.z, v.x - v.y, tip), v.z - v.x, top);
    float sun = step(0.0, fold);
    float3 planeTint = lerp(float3(.14, .44, .72), float3(.91, .30, .11), top);
    planeTint = lerp(planeTint, float3(1.0, .74, .36), tip);
    float value = .019 + 1.54 * y + .14 * min(y * 3.0, 1.0);
    float tilt = (sun - .5) * (.63 + .12 * music.x) + .21 * fold;
    float glint = FieldBand(fold * 14.0) * (.09 + .055 * music.z);
    p.rgb = saturate(lerp(rgb, planeTint * value, .58) * (.96 + tilt + glint));
    p.brush = lerp(lerp(float3(.91, .32, -.46), float3(.43, -.25, 1), tip), float3(-.35, 1, .52), top);
    p.brush += (sun - .5) * float3(.43, -.25, .48);
    p.lengthGain = .39 + .23 * sun + .15 * music.y + .05 * grain.x;
    p.narrow = .15 + .11 * tip + .08 * music.w;
    // Rotate light across the three planes in sequence.
    float turn = FieldSin(.25 * _SplatFieldClock.x + .34 * top - .31 * tip + .082 * q.z);
    float weight = dot(music, float4(.35, .29, .17, .19));
    float3 facet = lerp(planeTint.gbr, planeTint, .5 + .5 * turn);
    p.rgb = saturate(p.rgb * (1.0 + weight * (.52 * turn - .13))
        + weight * facet * (.16 + .14 * turn));
    return p;
}

// 77. Cutout
// Skew paper scraps overlap a second torn sheet. Raised fibres catch light above a soft cast shadow.
PaintSample Paint77(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float2 uv = float2(dot(q, float3(1.52, .47, .83)), dot(q, float3(-.54, 2.12, .91)));
    float2 slant = float2(.81 * uv.x + .49 * uv.y, .88 * uv.y - .67 * uv.x + .46 * q.z) + .29;
    float2 a = frac(uv) - .5;
    float2 b = frac(slant) - .5;
    float tear = .026 * FieldSin(1.71 * uv.x + 2.34 * uv.y);
    float lower = min(.41 - abs(a.x), .33 - abs(a.y + .17 * a.x)) + tear + .040 * (grain.x - .5);
    float upper = min(.26 - abs(b.x + .24 * b.y), .39 - abs(b.y)) - tear + .047 * (grain.y - .5);
    float scrap = step(0.0, upper);
    float edge = lerp(lower, upper, step(-.087, upper));
    float lip = FieldBand((edge - .017) * 29.0) * (.78 + .13 * music.z);
    float shadow = FieldBand((edge + .034) * 18.8) * (.63 + .12 * music.x);
    float3 stock = lerp(float3(1, .79, .235), float3(.032, .70, .645), step(0.0, lower));
    float dye = frac(dot(floor(slant), float2(.382, .723)));
    stock = lerp(stock, float3(.77 + .21 * dye, .069, .535 - .449 * dye), scrap) * (.95 + .11 * grain.z - shadow);
    stock = lerp(stock, float3(1.49, 1.34, 1.05), lip);
    p.rgb = saturate(lerp(rgb, stock * (.057 + 1.81 * y), .71));
    p.brush = lerp(float3(1, .18, .41), float3(-.32, .91, .58), scrap);
    p.lengthGain = .23 + .38 * lip + .13 * music.y;
    p.narrow = .07 + .22 * lip + .05 * music.w;
    // A raking light deepens the shadows between torn layers.
    float leaf = FieldSin(.1875 * _SplatFieldClock.x - .21 * q.y + .29 * scrap + .096 * q.x);
    float peel = dot(music, float4(.27, .33, .26, .14));
    p.rgb = saturate(p.rgb * (1.0 + peel * (.50 * leaf - .20 * shadow))
        + peel * float3(.26, .20, .09) * saturate(.26 + .56 * leaf + .37 * lip));
    return p;
}

// 78. PopDots
// A tilted halftone screen reverses the ink in deep shadow. Dark key lines carve out the flat tones.
PaintSample Paint78(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float2 d = frac(float2(dot(q, float3(6.94, -4.01, -.68)), dot(q, float3(2.42, 5.27, -5.65)))) - .5;
    float blue = smoothstep(.024, .052, y);
    float red = smoothstep(.127, .175, y);
    float gold = smoothstep(.374, .46, y);
    float key = 4.0 * (blue * (1.0 - blue) + red * (1.0 - red) + gold * (1.0 - gold));
    float3 flats = lerp(float3(.011, .004, .048), float3(.016, .13, .52), blue);
    flats = lerp(lerp(flats, float3(.93, .045, .12), red), float3(1, .82, .11), gold);
    float radius2 = .046 + .078 * (blue - gold) + .016 * red;
    float rim = (dot(d, d) - radius2) * 23.0;
    float dots = saturate(.5 - rim) * (.80 + .11 * music.x);
    float3 reverseInk = float3(.39, .012, .089) * (.17 + .83 * saturate(y * 48.0));
    float3 ink = lerp(reverseInk, float3(.004, .002, .018), blue);
    float3 printColor = lerp(lerp(flats, rgb, .22), ink, dots);
    p.rgb = saturate(printColor * (1.0 - key * (.62 + .12 * music.z)));
    // Lift the dot tangent back into scan space, with a tilt along the screen normal.
    p.brush = d.x * float3(.3045, .6451, -.6963) - d.y * float3(.8679, -.4952, -.0901);
    p.brush += float3(.4029, .5768, .7106) * (.17 + .08 * music.y);
    p.lengthGain = .065 + .35 * FieldBand(rim) + .09 * music.w;
    p.narrow = .034 + .084 * dots + .024 * grain.z;
    // Pulse the two screens in opposition, retaining the black key.
    float cycle = FieldSin(.25 * _SplatFieldClock.x + .23 * dots + .12 * q.x - .16 * q.z);
    float press = dot(music, float4(.30, .23, .26, .21)) * (1.0 - .46 * saturate(key));
    float3 swap = lerp(float3(.017, .51, .92), float3(1, .018, .28), .5 + .5 * cycle);
    p.rgb = saturate(lerp(p.rgb, (.35 + .72 * y) * swap, press * (.36 + .22 * dots)));
    return p;
}

// 79. Fauve
// A bent ribbon of vermilion and jade winds through violet shadows. Broad strokes follow its tangent.
PaintSample Paint79(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float3 along = float3(.8, .48, -.36);
    float3 across = float3(-.48, .872, .096);
    float u = .76 * dot(q, along);
    float bend = FieldSin(u);
    float swash = FieldSin(1.52 * dot(q, across) + .21 * bend);
    float warmth = 1.85 * (rgb.r - rgb.g) + .41 * swash + .21 * (grain.x - .5);
    float vermilion = smoothstep(-.26, .26, warmth);
    float3 shade = lerp(float3(.12, .024, .63), float3(.62, .024, .34), .5 + .5 * bend);
    float3 hue = lerp(float3(.021, .81, .49), float3(1, .13, .022), vermilion);
    float3 dye = lerp(shade, hue, smoothstep(.014, .124, y));
    dye = lerp(dye, float3(1, .83, .103), smoothstep(.18, .61, y));
    float load = .051 + 1.18 * y + .23 * min(6.0 * y, 1.0) + .034 * music.z * grain.y;
    p.rgb = saturate(lerp(rgb, dye * load, .73 + .07 * music.x));
    float turn = .105 * FieldSlope(u) + .23 * (grain.z - .5) + .12 * music.y * swash;
    p.brush = along - turn * across;
    p.lengthGain = .60 + .27 * grain.x + .16 * music.w;
    p.narrow = .073 + .098 * vermilion + .041 * music.y;
    // Broad chromatic strokes move from vermilion to cobalt.
    float tide = FieldSin(.1875 * _SplatFieldClock.x + .17 * q.x - .14 * q.y + .13 * bend);
    float blend = dot(music, float4(.32, .28, .23, .17));
    float3 stain = lerp(float3(.01, .19, .85), float3(.96, .09, .014), saturate(.5 + .52 * tide));
    p.rgb = saturate(p.rgb * (1.0 + blend * (.28 * tide - .13))
        + stain * blend * (.19 + .091 * swash + .21 * y));
    return p;
}

// 80. NegativeSpace
// Three offset apertures reveal a warm backdrop. Dark features stay in front as cut silhouettes.
PaintSample Paint80(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample p = (PaintSample)0;
    float2 uv = float2(dot(q, float3(.97, .08, .68)), dot(q, float3(-.24, 1.09, .35)));
    float2 pane = frac(uv + .5) - .5;
    float2 offset = float2(.086 * FieldSin(.41 * q.z + .26 * q.x), .075);
    float2 rear = pane + offset;
    float2 deep = rear - float2(.091, .043);
    float frontCut = saturate((.221 - dot(pane, pane)) * 73.0);
    float midCut = saturate((.160 - dot(rear, rear)) * 76.0);
    float backCut = saturate((.108 - dot(deep, deep)) * 83.0);
    float reveal = smoothstep(.008, .045, y) * frontCut;
    float3 black = float3(.001, .002, .006) + .061 * rgb + .071 * y;
    float3 stage = lerp(float3(.085, .042, .12), float3(.45, .135, .12), midCut);
    float3 glow = float3(1, .61 + .062 * music.z, .19) * (.86 + .09 * music.x);
    stage = lerp(stage, glow, midCut * backCut);
    p.rgb = saturate(lerp(black, stage * (.16 + 1.18 * y) + .22 * rgb, reveal));
    p.brush = pane.x * float3(-.2627, .9385, .2643) - pane.y * float3(.8282, .0054, .5512);
    p.brush += float3(-.5147, -.3628, .7769) * (.19 + .041 * grain.x);
    p.lengthGain = .12 + .45 * (frontCut - midCut * frontCut) + .11 * music.y;
    p.narrow = .083 + .18 * reveal + .042 * music.w;
    // Raise a backlight behind the silhouette, following the paper cuts.
    float lantern = FieldSin(.25 * _SplatFieldClock.x + .14 * q.z + .21 * q.y + .168 * midCut);
    float weight = dot(music, float4(.36, .21, .29, .14));
    float3 beam = lerp(float3(.12, .09, .51), float3(.86, .32, .021), .5 + .5 * lantern);
    p.rgb = saturate(p.rgb * (1.0 + .41 * weight * lantern)
        + beam * weight * (.11 + .16 * reveal + .15 * midCut));
    return p;
}

PaintSample PaintProgram(float3 q, float3 rgb, float y, float3 grain, float4 music)
{
    PaintSample result = (PaintSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Paint71(q, rgb, y, grain, music);
    else if (slot < 1.5) result = Paint72(q, rgb, y, grain, music);
    else if (slot < 2.5) result = Paint73(q, rgb, y, grain, music);
    else if (slot < 3.5) result = Paint74(q, rgb, y, grain, music);
    else if (slot < 4.5) result = Paint75(q, rgb, y, grain, music);
    else if (slot < 5.5) result = Paint76(q, rgb, y, grain, music);
    else if (slot < 6.5) result = Paint77(q, rgb, y, grain, music);
    else if (slot < 7.5) result = Paint78(q, rgb, y, grain, music);
    else if (slot < 8.5) result = Paint79(q, rgb, y, grain, music);
    else result = Paint80(q, rgb, y, grain, music);
    return result;
}
#endif
