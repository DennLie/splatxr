// SplatXR brush marks. No textures, uniforms or external includes.
// Before including this file, optionally define one or more family symbols.
// No selection includes all 20 styles. Unavailable IDs return transparent black.
// Inputs: st in [-1,1], color and ground in sRGB, seed/fine/shade in [0,1],
// px = projected short half-width in pixels (>0). Output: straight sRGB + alpha.
// The caller applies stroke opacity and premultiplication when compositing.
#ifndef SXR_SPLAT_BRUSH_MARK_INCLUDED
#define SXR_SPLAT_BRUSH_MARK_INCLUDED

#if !defined(SXR_BRUSH_PIGMENT) && !defined(SXR_BRUSH_PRINT) && !defined(SXR_BRUSH_MATERIAL) && !defined(SXR_BRUSH_MODERN)
#define SXR_BRUSH_MARK_ALL_INTERNAL
#endif

#if defined(SXR_BRUSH_PIGMENT) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
// 61-65. Pigment
// A broken square bristle. Thick ridges carry light along one edge.
// Evaluated on the painted mark rather than as an overlay on the image.
float4 SxrMarkWickHash(float4 id,float key){
 float4 p=frac(id*.1037+key*.731);
 p=frac(p*(p.wzyx+31.7)+p.yxwz*.759);
 return frac(p*(p+7.13))*2.-1.;
}
float3 SxrMarkWickProfile(float u,float seed){
 float id=floor(u),f=frac(u);
 float4 a=SxrMarkWickHash(float4(id,id+1.,id+11.,id+19.),seed);
 return float3(lerp(a.x,a.y,f*f*(3.-2.*f)),(a.y-a.x)*6.*f*(1.-f),a.z);
}
float4 SxrMarkWetOil(float2 st,float3 c,float3 under,float4 key,float fine,float px,float light){
 float x=key.y<.5?st.x:-st.x;
 float spread=.655+.102*key.x-.128*x*x-.085*x;
 float arch=.43*(key.z-.42)*(x*x-.48)+.09*(key.y-.42)*x+.055*sin(x*3.+4.*key.x);
 float b=(st.y+arch)/spread;
 float edge=smoothstep(1.3,4.7,px);
 float hair=smoothstep(4.,15.,px);
 float offset=.09*sin(x*2.+7.*key.z)+.031*sin(4.5*x+7.*key.y);
 float bristle=b*(1.-.084*x)+offset*edge;
 float3 mass=SxrMarkWickProfile(bristle*(2.03+1.6*key.x)+9.*key.z,key.w);
 float3 grit=SxrMarkWickProfile(bristle*(6.55+5.23*key.z)+15.*key.x+.17*mass.x,key.y);
 float3 ribbon=SxrMarkWickProfile(bristle*1.41+4.*key.w,key.x);
 float taper=.70+.12*key.x-.095*b*b-.18*b*(key.x-.5);
 float strokeTail=.812-.098*b*b-.11*b*(key.w-.5);
 float indent=min(3.1*(x+strokeTail+.069*mass.x),3.*(taper-x+.14*mass.x+.076*grit.x*edge));
 float side=(1.-abs(b))+.088*mass.x+.051*grit.x*edge;
 float dist=min(indent,side);
 float aa=.702/max(px,1.05);
 float coverage=smoothstep(-aa,aa,dist)*smoothstep(0.,max(.011,aa*.6),1.-max(abs(st.x),abs(st.y)));
 float ridge=smoothstep(.15,.55,abs(b));
 float lip=1.-smoothstep(.0,.106+aa,abs(side-.086-.024*ribbon.x));
 float dip=1.-smoothstep(.0,.15+aa,abs(side-.212));
 float drift=mass.y*edge*.48+grit.y*hair*.37+.18*ribbon.y;
 float shine=smoothstep(.09,.95,drift*.95+.27*lip);
 float trough=smoothstep(.14,1.1,-drift);
 float dotty=smoothstep(.30,.88,-grit.x)*smoothstep(.30,.85,x)*hair;
 float tone=dot(c,float3(.2126,.7152,.0722));
 float3 glaze=lerp(c,under,.09+.05*(1.-fine));
 float pigmentShift=mass.x*.019+ribbon.x*.054+grit.x*.016*hair;
 float3 wet=glaze+float3(1.,.51,-.82)*pigmentShift;
 wet*=.957+.071*ribbon.x+.045*mass.x+.039*grit.x*hair-.148*trough-.116*dip*ridge-.125*dotty;
 float3 sheen=lerp(float3(.86,.87,1.),float3(1.,.88,.66),key.z);
 float highlight=(.045+.13*tone)*(.6+.59*light)*(.67*shine+.65*lip*edge+.23*mass.x*edge);
 wet+=sheen*(highlight+.026*(1.-tone))+.016*max(0.,light-.4);
 float trail=1.-.39*dotty-.091*hair*max(0.,grit.x)-.15*smoothstep(.48,.83,x);
 return float4(clamp(wet,0.,1.),coverage*trail*.978);
}

// SplatXR - Pigment studies 61-65. Local marks, straight sRGB.
// seed stays fixed on a stroke as the scene, light and camera move.
float SxrMarkPgLum(float3 c) { return dot(c, float3(.2126, .7152, .0722)); }
float SxrMarkPgSq(float x) { return x * x; }

// Four samples at once, either adjoining tufts or the corners of a wet patch.
float4 SxrMarkPgDye(float4 n, float key) {
    float4 u = frac(n * .618034 + key * 1.839 + .172);
    return 2.0 * frac((u * (u + .31) + key * .18) * 23.173) - 1.0;
}

float2 SxrMarkPgTufts(float t, float key) {
    float4 a = SxrMarkPgDye(floor(t) + float4(0., 1., 19., 20.), key);
    float v = smoothstep(.16, .84, frac(t));
    return lerp(a.xz, a.yw, v);
}

float SxrMarkPgPatch(float2 p, float key) {
    float4 k = SxrMarkPgDye(dot(floor(p), float2(1., 73.)) + float4(0., 1., 73., 74.), key);
    float2 v = frac(p);
    v = v * v * (3.0 - 2.0 * v);
    return lerp(lerp(k.x, k.y, v.x), lerp(k.z, k.w, v.x), v.y);
}

// A rounded ridge with a distinct bright lip. Widen it as its image shrinks.
float SxrMarkPgLip(float d, float r, float aa) {
    float w = sqrt(r * r + aa * aa);
    float a = max(0., 1.0 - SxrMarkPgSq(d / w));
    return a * a * (r / w);
}

float4 SxrMarkPgMark(float3 dye, float density, float edge, float aa, float2 st) {
    float guard = clamp((1.0 - max(abs(st.x), abs(st.y))) * max(7.0, 1.0 / aa), 0., 1.);
    return float4(clamp(dye, 0., 1.), clamp(density, 0., 1.) * smoothstep(-aa, aa, edge) * guard);
}

// The split between cool and warm paint is chosen once per mark.
float3 SxrMarkPgPair(float swatch) {
    if (swatch < .25) return float3(.82, -.21, -.64);
    if (swatch < .50) return float3(-.72, .24, .69);
    if (swatch < .75) return float3(.52, -.29, .72);
    return float3(-.46, .29, -.74);
}

float4 SxrMarkPigment(int style, float2 st, float3 color, float3 ground, float4 seed, float fine, float px, float shade) {
    if (max(abs(st.x), abs(st.y)) >= 1.0) return (float4)0.;
    float aa = .57 / max(1.15, px);
    float ink = SxrMarkPgLum(color);
    float3 base = color + (color - ground) * (.08 + .08 * fine);
    float x = seed.w < .5 ? -st.x : st.x;
    float y = st.y;
    float side = seed.x - .5;

    if (style == 62) {
        // A short, curved double touch. A cool undercolour peeks out where
        // the tip lifts, with a warmer companion dab at the loaded shoulder.
        float v = y + (.14 + .14 * seed.x) * (x * x - .25) - .32 * side * x;
        float fibre = v + (.073 + .18 * side) * x - .12 * x * x;
        float2 split = SxrMarkPgTufts(3.43 * fibre + seed.w * 7.2, seed.y);
        float fleck = SxrMarkPgPatch(float2(x * 5.7, v * 8.3) + seed.zw, seed.x);
        float res = smoothstep(1.4, 6.8, px);
        split *= res;
        float grain = smoothstep(4.0, 13.0, px) * fleck;
        float2 bristles = SxrMarkPgTufts(7.7 * fibre + .27 * split.x + .18 * x, seed.z) * smoothstep(3., 13., px);
        float torso = .75 - length(float2(.90 * (x + .09), (v + .077) * 1.09));
        float touch = .43 - length(float2(.76 * (x - .27), v - .29));
        float outline = max(torso, touch) + (.034 + .069 * res) * split.x + .058 * grain + .046 * bristles.x;
        float lip = SxrMarkPgLip(outline - .103, .14, aa);
        float upper = SxrMarkPgLip(v + .39 + .15 * x, .19, aa);
        float trail = smoothstep(.1, .71, x) * smoothstep(-.1, .68, -split.x);
        float flick = smoothstep(.04, .29, fibre + .11 * split.y + .055 * bristles.y + .137 * side);
        float3 local = SxrMarkPgPair(seed.z);
        float3 other = SxrMarkPgPair(frac(seed.z + .31));
        float3 pigment = base + .18 * (color - ink);
        float light = .089 + .16 * ink + .043 * fine;
        pigment += light * lerp(local, other, .62 * flick);
        pigment *= .97 + .18 * side + .095 * split.y + .12 * grain - .135 * trail + .093 * bristles.x;
        float3 gleam = lerp(float3(.48, .77, 1.), float3(1., .78, .35), smoothstep(.1, .8, seed.x));
        pigment += gleam * (.059 + .144 * ink) * (.39 + .58 * shade) *
                 (.68 * upper + .80 * lip + .25 * max(0., split.x) + .51 * max(0., bristles.y));
        return SxrMarkPgMark(pigment, .93 - .19 * trail - .046 * grain, outline, aa, st);
    }

    if (style == 63) {
        // Watercolour. A standing rim, a second drying front and tiny pools
        // of suspended pigment. The paper gets its tone from the local wash.
        float2 p = float2(.93 * x, y + .24 * side * x);
        float seep = SxrMarkPgPatch(p * float2(2.2, 1.8) + seed.xy * 5., seed.w);
        float tide = SxrMarkPgPatch(p * float2(4.8, 3.4) + seed.zw * 3., seed.y) * smoothstep(1.3, 6., px);
        seep *= smoothstep(.7, 3.3, px);
        float grain = SxrMarkPgPatch(p * float2(15., 11.) + seed.yz, seed.x);
        float grit = grain * smoothstep(5., 19., px);
        float bloom = seep + .37 * tide;
        float rim = .79 - length(p) + .155 * bloom + .057 * grit;
        float bank = SxrMarkPgLip(rim - .066, .068, aa) * smoothstep(-.29, .63, .61 * y + .40 * tide - .38 * seep);
        float bleed = .42 - .63 * seed.z - p.x * (.49 + .45 * seed.y) + .27 * y - .245 * bloom;
        float front = SxrMarkPgLip(bleed, .052, aa) * smoothstep(.12, .46, rim);
        float pond = smoothstep(-.12, .28, bleed);
        float3 wash = lerp(base, ground, .18 + .16 * pond);
        wash += (.056 + .067 * fine) * (float3(.97, .91, .78) - wash) * (.65 + .35 * bloom);
        wash += .034 * SxrMarkPgPair(seed.x) * (.76 + .42 * tide);
        wash *= 1.0 + .069 * bloom + .077 * pond - .28 * bank - .166 * front - .094 * grit;
        return SxrMarkPgMark(wash, .866 + .11 * bank - .043 * pond + .032 * tide, rim, aa * 1.42, st);
    }

    if (style == 64) {
        // Pointillism. One chromatic dot per stamp with a compressed foot.
        // Vary the mix at the scale of whole dots, including subpixel marks.
        float2 p = float2(x + .06 * seed.y * y, y + .14 * side * x);
        float tooth = SxrMarkPgPatch(3.7 * p + seed.xw, seed.z) * smoothstep(1.2, 5., px);
        float crumb = SxrMarkPgPatch(8.1 * p + seed.yz, seed.w) * smoothstep(3., 12., px);
        float dotEdge = .79 + .072 * side - length(p) + .078 * tooth + .042 * crumb;
        float bead = SxrMarkPgLip(dotEdge - .119, .108, aa);
        float bright = SxrMarkPgLip(length(p + float2(.24, .32)), .31, aa);
        float3 duo = SxrMarkPgPair(seed.w);
        float3 inkDot = base + .26 * (color - ink) + duo * (.085 + .31 * min(ink, 1.0 - ink) + .032 * fine);
        inkDot *= 1.0 + .28 * (seed.y - .5) + .088 * tooth + .046 * crumb - .19 * bead * smoothstep(-.4,.15,y);
        inkDot += float3(1., .86, .64) * (.089 + .14 * ink) * (.52 + .52 * shade) * (bright + .36 * bead);
        return SxrMarkPgMark(inkDot, .971 - .036 * crumb, dotEdge, aa, st);
    }

    if (style == 65) {
        // Palette knife. A flat slab with an oblique stop and a narrow roll
        // of displaced paint. Dry steel scrapes through the thin side.
        float v = y + .23 * side * x;
        float2 rib = SxrMarkPgTufts(4.0 * v + 3.7 * seed.z, seed.w);
        float nick = SxrMarkPgPatch(float2(7.1 * x, 3.7 * v) + seed.yw, seed.x);
        float press = SxrMarkPgPatch(float2(2.45 * x, 9.7 * v) + seed.zx, seed.y);
        float res = smoothstep(1.7, 7.0, px);
        rib *= res;
        nick *= res;
        float scratch = smoothstep(3., 12., px) * press;
        float top = v + .68 + .11 * x + .04 * nick;
        float bottom = .65 - v + .09 * x + .058 * scratch;
        float stop = .80 - x - (.17 + .078 * side) * v + .048 * rib.x;
        float start = x + .77 - .14 * v + .086 * rib.y + .05 * nick;
        float edge = min(min(top, bottom), 3.2 * min(stop, start));
        float tape = SxrMarkPgLip(top - .109, .099, aa);
        float wall = SxrMarkPgLip(top - .224, .099, aa);
        float endLip = SxrMarkPgLip(stop - .040, .032, aa / 3.2);
        float dry = smoothstep(.15, .64, .54 * rib.x + .42 * scratch - .36 * x + .44 * v);
        float knife = smoothstep(-.019 - aa, .019 + aa, v + .28 * x - .094 * rib.y);
        float3 slab = base + .18 * (color - ink) + SxrMarkPgPair(seed.y) * (.027 + .052 * ink);
        slab *= 1.03 - .155 * knife - .32 * wall + .081 * rib.y + .07 * scratch - .16 * dry;
        float3 flash = lerp(float3(.67, .82, 1.), float3(1., .84, .54), seed.x);
        slab += flash * (.137 + .31 * ink) * (.59 + .54 * shade) * (tape + .62 * endLip);
        float scrape = .20 + .80 * smoothstep(.14, .54, abs(v) + .21 * abs(x));
        return SxrMarkPgMark(slab, .977 - .58 * dry * scrape, edge, aa, st);
    }
    return (float4)0.;
}
#endif

#if defined(SXR_BRUSH_PRINT) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
// 66-70. Print
// Five print and drawing media. All distances and grains travel with the mark.
float SxrMarkBpUnit(float x) { return clamp(x, 0.0, 1.0); }
float SxrMarkBpEdge(float d, float aa) { return 1.0 - smoothstep(-aa, aa, d); }

// Average a periodic ink stripe over the pixel, including whole periods.
float SxrMarkBpHatch(float phase, float ink, float halfPixel) {
    float2 ends = phase + .5 * ink + float2(-halfPixel, halfPixel);
    float2 area = floor(ends) * ink + min(frac(ends), (float2)ink);
    float mean = SxrMarkBpUnit((area.y - area.x) / (2.0 * halfPixel));
    return lerp(mean, ink, smoothstep(.44, .98, halfPixel));
}

// An individual pore has a random center, size and depth. Its contribution
// dies out at the borders of its own cell. No screen-space or time input.
float SxrMarkBpTooth(float2 p, float salt) {
    p += float2(.19 * p.y, -.093 * p.x);
    p.x += 3.7 * frac(.618034 * floor(p.y) + salt);
    uint2 ij = asuint((int2)floor(p));
    uint k = (ij.x * 1597334677u) ^ (ij.y * 3812015801u) ^ (uint(salt * 65535.0) * 2798796415u);
    k = (k ^ (k >> 16u)) * 3266489917u;
    k ^= k >> 13u;
    float3 grain = (float3)(uint3(k, k >> 10u, k >> 20u) & 1023u) * (1.0 / 1024.0);
    float2 d = frac(p) - .5 + .44 * (grain.xy - .5);
    float ridge = max(abs(d.y), abs(d.x) + .35 * abs(d.y));
    return SxrMarkBpUnit(1.8 - ridge * 6.5) * smoothstep(.24, .93, grain.z);
}

float SxrMarkBpScreen(float2 p, float taper, float aa) {
    float2 edge = abs(p);
    float corner = max(edge.x + .46 * edge.y - 1.13, .37 * edge.x + edge.y - 1.03);
    return SxrMarkBpEdge(max(corner, max(edge.x - .90, edge.y - .82 + taper * p.x)), aa);
}

float4 SxrMarkPrint(int style, float2 st, float3 color, float3 ground, float4 seed, float fine, float px, float shade) {
    float aa = clamp(.52 / px, .007, .38);
    float x = seed.x < .5 ? -st.x : st.x;
    float y = seed.y < .5 ? -st.y : st.y;
    float body = 1.0 - x * x;
    float detail = smoothstep(1.4, 6.0, px);
    float grain = smoothstep(5.0, 15.0, px);
    float3 local = lerp(ground, color, .75 + .25 * fine);
    float3 weights = float3(.299, .587, .114);
    float contrast = dot(color - ground, weights);
    float value = SxrMarkBpUnit(dot(local, weights) + .24 * contrast);
    float3 pigment = (float3)0.0;
    float alpha = 0.0;

    if (style == 66) { // Woodcut. A bevelled block and two forked gouge cuts.
        float arch = (seed.w - .5) * .54;
        float v = y - arch * body - .057 * x;
        float width = .26 + .48 * body + .11 * x + .08 * (seed.z - .5);
        float tip = max(x + .24 * v - .86, -.89 - x - .34 * v);
        float tooth = detail * SxrMarkBpTooth(float2(6.7 * x, 6.3 * v) + seed.xy * 5.0, seed.z);
        float edge = max(abs(v) - width, tip * 1.7) + .087 * tooth;
        float cut = v + .22 - (.22 + .24 * seed.x) * body + .24 * x;
        float pressure = SxrMarkBpUnit(1.0 - 1.54 * (x + .10) * (x + .10));
        float scoop = SxrMarkBpEdge(abs(cut) - (.041 + .15 * value) * pressure, aa) * pressure;
        float split = SxrMarkBpEdge(abs(cut - .24 * (x + .71)) - .045 * body, aa) * body;
        float ring = 3.12 * (v + .19 * body) + .28 * x + seed.w;
        float sliver = SxrMarkBpHatch(ring, .029 + .115 * value, aa * 3.25);
        float strike = smoothstep(.11, .83, seed.z + .16 * value);
        float cuts = max(strike * max(scoop, .84 * split), sliver * (.36 + .63 * seed.z));
        float3 paper = float3(.986, .871, .673) + .07 * (local - (float3)value);
        float red = smoothstep(.018, .23, local.r - local.b);
        float3 ink = lerp(float3(.046, .075, .095), float3(.477, .137, .074), red * (.48 + .52 * seed.y));
        ink += float3(.014, .124, .161) * smoothstep(.03, .32, local.b - local.r);
        float block = smoothstep(.26, .79, value + .10 * (seed.z - .5));
        pigment = lerp(ink, paper, .83 * block + (1.0 - .83 * block) * cuts);
        pigment *= 1.0 - .29 * SxrMarkBpEdge(abs(edge) - .05, aa);
        alpha = SxrMarkBpEdge(edge, aa) * (.995 - .16 * tooth);
    } else if (style == 67) { // Charcoal. A dragged flank, broken crumbs and a rubbed fringe.
        float v = y - .20 * (seed.x - .5) * body;
        float clump = SxrMarkBpTooth(float2(4.4 * x, 5.8 * v) + seed.xy * 4.0, seed.w) * detail;
        float powder = SxrMarkBpTooth(float2(33.0 * x, 20.0 * v) + seed.wz * 7.0, seed.y) * grain;
        float rake = SxrMarkBpHatch(4.5 * (v + .11 * body * seed.w) + seed.z, .24, 4.6 * aa);
        float edge = max(abs(v) - .65 + .16 * x * x, 1.65 * (abs(x + .10 * v) - .82));
        float pressed = SxrMarkBpEdge(edge + .045 + .24 * clump - .14 * rake, .15 + aa);
        float rubbed = SxrMarkBpEdge(edge - .105 - .20 * powder, .24 + aa);
        float load = SxrMarkBpUnit(.99 - .93 * value - .13 * v + .15 * (seed.z - .5) + .14 * rake);
        float drag = SxrMarkBpEdge(abs(v + .37 - .10 * x) - .08, .08 + aa) * body;
        float carbon = SxrMarkBpUnit(load + .17 * drag - .20 * clump - .35 * powder);
        float3 rag = float3(.954, .928, .861);
        float3 coal = float3(.048, .044, .049) + .032 * shade * drag;
        pigment = lerp(rag, coal, smoothstep(.02, 1.0, carbon));
        alpha = max(.54 * rubbed, pressed) * SxrMarkBpUnit(.99 - .21 * clump - .33 * powder);
    } else if (style == 68) { // Engraving. Tapered burin cuts gain cross-hatching in shade.
        float v = y - (.13 + .15 * seed.z) * body + .07 * x;
        float swell = body * (.71 + .12 * seed.x - .09 * x);
        float edge = abs(v) - swell - .036;
        float pressure = SxrMarkBpUnit(1.04 - value + .09 * (seed.w - .5));
        float groove = (2.56 + .76 * seed.w) * v + .18 * x + seed.y - .5;
        float width = (.065 + .67 * pressure) * (.48 + .52 * body);
        float cut = SxrMarkBpHatch(groove, width, 3.08 * aa);
        float counter = 5.96 * x - 1.95 * v + .25 * x * x + seed.z;
        float crossInk = .43 * smoothstep(.32, .91, pressure) * body;
        float hatch = SxrMarkBpHatch(counter, crossInk, 2.5 * aa);
        float center = SxrMarkBpEdge(abs(v + .12 * x) - .062 * body, aa) * body;
        float burin = max(cut + (1.0 - cut) * hatch, center * (.41 + .51 * pressure));
        float burr = SxrMarkBpHatch(groove - .5 * width, .095, 3.08 * aa) * detail;
        float3 paper = float3(.987, .901, .765) * (.72 + .28 * value) + .06 * (local - (float3)value);
        float3 sepia = lerp(float3(.124, .071, .044), float3(.058, .078, .094), seed.z * .72);
        pigment = lerp(paper, sepia, burin) + float3(.14, .065, .018) * burr * shade;
        alpha = SxrMarkBpEdge(edge, aa) * (.82 + .18 * burin);
    } else if (style == 69) { // Screen print. Offset stencils, overprinted spot inks, mesh pinholes.
        float2 p = float2(x, y + .09 * body * (seed.z - .5));
        float drag = .11 * (2.0 * seed.x - 1.0);
        float skip = SxrMarkBpTooth(p * float2(13.0, 8.0) + seed.xw * 3.0, seed.z) * grain;
        float2 shift = float2(.055 + .060 * seed.z, .044 + .092 * seed.y) * (.24 + .76 * detail);
        float cyan = SxrMarkBpScreen(p - shift, drag, aa);
        float red = SxrMarkBpScreen(p + float2(.74, 1.0) * shift, drag, aa);
        float gold = SxrMarkBpScreen(p + float2(shift.x, -shift.y), drag, aa);
        float key = SxrMarkBpScreen(p, drag, aa);
        float black = 1.0 - max(local.r, max(local.g, local.b));
        float3 dyes = (1.0 - local - black) / max(.19, 1.0 - black);
        dyes = smoothstep((float3).015, (float3).82, dyes + .078 * (seed.w - .5));
        float mesh = SxrMarkBpHatch(7.0 * p.y + 3.1 * p.x, .15, aa * 7.3) * detail;
        float pressure = .98 - .33 * skip - .092 * mesh;
        float3 card = float3(.993, .932, .812);
        float slip = detail * (.28 + .66 * seed.z) * (1.0 - .78 * fine);
        float3 layers = lerp((float3)1.0, float3(cyan, red, gold), slip) * dyes * pressure;
        card *= 1.0 - float3(.93, .46, .21) * layers.r;
        card *= 1.0 - float3(.032, .81, .54) * layers.g;
        card *= 1.0 - float3(.006, .14, .91) * layers.b;
        float ink = smoothstep(.055, .96, black + .08 * (seed.z - .5));
        pigment = lerp(card, float3(.057, .082, .132), lerp(1.0, key, .68 * slip) * ink * pressure);
        alpha = max(key, max(cyan * dyes.r, max(red * dyes.g, gold * dyes.b))) * (.99 - .21 * skip);
    } else if (style == 70) { // Blueprint. Cyanotype wash, ruled hairlines and compass pricks.
        float y0 = y + .048 * x * (seed.y - .5);
        float edge = max(abs(y0) - .67, 2.7 * (abs(x) - .89));
        float wear = SxrMarkBpTooth(float2(17.2 * x, 5.1 * y0) + seed.zw, seed.w) * grain;
        float contour = smoothstep(.074, .32, abs(contrast)) * (.44 + .56 * fine);
        float guide = SxrMarkBpEdge(abs(y0) - (.028 + .045 * fine + .112 * contour), aa);
        float parallel = SxrMarkBpEdge(abs(y0 + .28 + .24 * seed.w) - .021, aa);
        float intervals = 4.0 * x + seed.x;
        float ticks = SxrMarkBpHatch(intervals, .069, aa * 1.06);
        float reach = .26 + .22 * step(.5, frac(.5 * floor(intervals + .5)));
        float ruler = ticks * SxrMarkBpEdge(abs(y0 - .19) - .5 * reach, aa);
        float2 delta = float2((x - .53) * 3.8, y0);
        float radius = length(delta);
        float ring = SxrMarkBpEdge(abs(radius - .35) - .034, aa);
        float pin = SxrMarkBpEdge(radius - .079, aa);
        float arrow = SxrMarkBpEdge(abs(abs(y0) - (.78 - abs(x)) * 1.36) - .038, aa) *
            smoothstep(.45, .60, abs(x));
        float instrument = seed.z < .25 ? ruler : seed.z > .8 ? max(ring, pin) :
            seed.z > .58 ? arrow : .59 * parallel;
        float lineInk = max(guide, instrument * (.34 + .66 * detail));
        float expose = SxrMarkBpUnit(.126 + .12 * fine + 1.61 * abs(contrast) + .32 * value);
        float3 blue = lerp(float3(.016, .075, .206), float3(.125, .517, .725), value);
        float3 chalk = lerp(float3(.664, .824, .94), float3(.981, .989, .945), max(contour, value));
        pigment = lerp(blue, chalk, max(lineInk * expose, contour * guide)) * (1.0 - .13 * wear);
        alpha = SxrMarkBpEdge(edge + .042 * wear, aa) * (.84 + .16 * lineInk);
    }

    // Let the irregular edge disappear before the local quad clips it.
    float rim = min(1.0 - abs(st.y), 1.8 * (1.0 - abs(st.x)));
    alpha *= smoothstep(0.0, aa + .018, rim);
    return clamp(float4(pigment, alpha), 0.0, 1.0);
}
#endif

#if defined(SXR_BRUSH_MATERIAL) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
// 71-75. Material
// Five local craft marks. Coordinates, cuts and pigment all travel with the stroke.
float SxrMarkCraftBand(float d, float halfWidth, float aa) {
    float width = max(halfWidth, aa);
    return (halfWidth / width) * (1.0 - smoothstep(width - aa, width + aa, abs(d)));
}

float SxrMarkCraftFold(float x) {
    return abs(frac(x) - 0.5) - 0.25;
}

// Each skewed cell holds a single, displaced mineral inclusion.
float SxrMarkCraftGrit(float2 uv) {
    float2 p = float2(uv.x + 0.33 * uv.y, uv.y - 0.19 * uv.x);
    p.x += 0.47 * floor(p.y);
    float3 n = frac(floor(p).xyx * float3(0.1371, 0.1777, 0.1993));
    n += dot(n, n.yzx + 31.7);
    float3 h = frac((n.xxy + n.yzz) * n.zyx);
    float2 d = frac(p) - 0.245 - 0.51 * h.xy;
    d = abs(d + (h.yx - 0.5) * 0.63 * d.yx);
    float flake = max(d.x, d.y) + 0.37 * min(d.x, d.y);
    return (1.0 - smoothstep(0.036, 0.216, flake)) * smoothstep(0.12, 0.92, h.z);
}

float4 SxrMarkMaterial(int style, float2 st, float3 color, float3 ground, float4 seed, float fine, float px, float shade) {
    float aa = clamp(0.54 / max(px, 0.1), 0.006, 0.43);
    float detail = smoothstep(1.7, 5.8, px);
    float tooth = smoothstep(4.0, 10.0, px);
    float4 r = 2.0 * seed - 1.0;
    float3 base = lerp(color, ground, 0.18 * (1.0 - fine));
    float y = dot(base, float3(0.24, 0.65, 0.11));
    float cutout = smoothstep(0.0, min(aa, 0.15), 1.0 - max(abs(st.x), abs(st.y)));
    float edge, cover;
    float3 ink;

    if (style == 71) {
        // Cut glass. Four oblique planes clip the pane, then the came folds
        // over it. The glint lies on the bevel, inside the dark metal.
        float2 p = st + float2(0.12 * r.x * st.y, 0.11 * r.z * st.x);
        float2 a = abs(p);
        float2 box = (float2(0.89, 0.88) - a) * float2(1.45, 1.0);
        float bevel = 1.19 + 0.14 * r.y + 0.29 * r.w * p.y + 0.23 * r.x * p.x - a.x - 0.91 * a.y;
        edge = min(min(box.x, box.y), bevel);
        float side = bevel < min(box.x, box.y) ? 0.56 * p.x + 0.80 * p.y
                                                : (box.x < box.y ? p.x : p.y);
        float light = clamp(0.42 - 0.47 * side + 0.23 * shade, 0.0, 1.0);
        float rib = 0.075 + 0.032 * seed.z + 0.018 * (1.0 - fine);
        float lead = smoothstep(-aa, aa, rib - edge) * smoothstep(0.68, 2.7, px);
        float lens = SxrMarkCraftBand(edge - rib - 0.065, 0.054, aa) * light;
        float swale = p.x + 0.32 * p.y + 0.21 * p.y * p.y + r.x * 0.68;
        swale += 0.084 * SxrMarkCraftFold(1.54 * p.y + seed.y);
        float bubbles = SxrMarkCraftGrit(float2(4.5 * swale, 3.3 * p.y) + 5.5 * seed.xw) * tooth;
        float fold = SxrMarkCraftBand(swale, 0.073, aa) + 0.52 * SxrMarkCraftBand(swale + 0.13, 0.021, aa);
        float3 jewel = seed.y < 0.34 ? float3(0.08, 0.41, 0.93)
                   : seed.y < 0.69 ? float3(0.04, 0.82, 0.65) : float3(1.0, 0.33 + 0.39 * seed.x, 0.12);
        ink = base + (base - y) * 0.28 + (jewel - 0.34) * (0.12 + 0.33 * y);
        ink += float3(0.68, 0.89, 1.0) * (0.04 + y * 0.19) * (1.28 * lens + 0.58 * fold * detail + 0.51 * bubbles);
        float solder = SxrMarkCraftBand(edge - 0.028, 0.017, aa) * light;
        float3 came = float3(0.035, 0.038, 0.057) + 0.08 * base + 0.32 * solder;
        ink = lerp(ink, came, lead);
        cover = 0.97;
    } else if (style == 72) {
        // Kintsugi. Glaze pools at a broken lip. Only selected pieces carry
        // a repair, with a bright crest and a thinning side vein.
        float2 p = st + float2(0.07 * r.w * st.y, 0.09 * r.x * st.x);
        float2 a = abs(p);
        edge = min(1.69 - 1.84 * a.x, 0.89 - a.y - 0.28 * p.x * p.x);
        edge = min(edge, 1.37 + 0.13 * r.z + 0.21 * r.y * p.y - a.x - a.y);
        edge += 0.132 * SxrMarkCraftFold(1.95 * p.x + seed.y) + detail * 0.087 * SxrMarkCraftFold(3.84 * p.x + seed.w);
        float glaze = SxrMarkCraftBand(edge - 0.098, 0.067, aa) * (0.54 - 0.51 * p.y);
        float wash = p.y + 0.48 + 0.24 * p.x * p.x - 0.18 * r.y;
        float lacquer = SxrMarkCraftBand(wash, 0.065, aa) * smoothstep(0.0, 0.6, edge) * detail;
        ink = base * float3(0.74, 0.87, 0.91) + float3(0.004, 0.022, 0.036);
        ink += y * y * float3(0.23, 0.14, 0.090) + float3(0.53, 0.79, 0.81) * (glaze + 0.55 * lacquer) * (0.09 + 0.13 * shade);
        ink *= 0.85 + 0.15 * smoothstep(0.0, 0.23, edge);
        float kink = p.x - 0.41 * r.x;
        float lineY = 0.29 * r.y + 0.34 * r.w * p.x + 0.43 * abs(kink) - 0.15;
        lineY += 0.29 * SxrMarkCraftFold((1.28 + 0.72 * seed.y) * p.x + seed.y) + 0.14 * SxrMarkCraftFold(3.43 * p.x + seed.x);
        float spine = p.y - lineY;
        float branch = spine - (seed.w > 0.5 ? 1.44 : -1.44) * kink;
        float taper = smoothstep(-0.09, 0.025, kink) * (1.0 - smoothstep(0.06, 0.48, kink));
        float width = 0.056 + 0.048 * seed.x + 0.013 * fine + 0.047 * SxrMarkCraftFold(2.3 * p.x + seed.y);
        float groove = SxrMarkCraftBand(spine - 0.025, width + 0.045, aa) * detail;
        float vein = max(SxrMarkCraftBand(spine, width, aa), taper * SxrMarkCraftBand(branch, 0.63 * width, aa));
        float shine = SxrMarkCraftBand(spine + 0.024, 0.39 * width, aa);
        float repair = 1.0 - smoothstep(0.305 - 0.14 * fine, 0.39 - 0.14 * fine, seed.z);
        float rim = SxrMarkCraftBand(edge - 0.044, 0.060, aa) * smoothstep(0.55, 0.79, seed.z);
        rim *= smoothstep(-0.02, 0.42, 0.52 * r.w * p.x - p.y) * (1.0 - 0.37 * fine);
        float3 gold = lerp(float3(0.66, 0.35, 0.065), float3(1.0, 0.86, 0.41), 0.32 + 0.36 * shade + 0.29 * shine);
        ink *= 1.0 - 0.29 * groove * repair;
        ink = lerp(ink, gold + float3(0.21, 0.22, 0.26) * shine, max(vein * repair, rim));
        cover = 0.96;
    } else if (style == 73) {
        // Tessera. Each chipped stone has its own tilt, a lit shoulder,
        // a shaded opposite face and a recess of warm mortar.
        float2 p = st + float2(0.064 * r.x * st.y, 0.061 * r.y * st.x);
        float chip = SxrMarkCraftGrit(p * 4.1 + 9.0 * seed.xw) * detail;
        float grit = SxrMarkCraftGrit(p * 8.7 + 7.0 * seed.yz) * tooth;
        float seam = p.y + 0.55 * r.w * p.x + r.x + 0.32 * SxrMarkCraftFold(0.98 * p.x + seed.z);
        seam += 0.12 * SxrMarkCraftFold(2.89 * p.x + 0.36 * p.y + seed.x);
        float vein = SxrMarkCraftBand(seam, 0.019, aa) * detail * smoothstep(0.30, 0.91, seed.w);
        float2 a = abs(p) + float2(0.042 * r.w * p.y, 0.037 * r.z * p.x);
        float corner = max(a.x, a.y) + 0.32 * max(0.0, a.x + a.y - 1.38);
        edge = 0.912 - corner - 0.072 * chip;
        float face = a.x > a.y ? -0.65 * p.x : -p.y;
        float relief = SxrMarkCraftBand(edge - 0.153, 0.092, aa) * (0.16 + 0.16 * shade);
        float mortar = smoothstep(-aa, aa, 0.075 - edge) * smoothstep(0.55, 2.4, px);
        float3 stone = seed.z < 0.30 ? float3(0.27, 0.48, 0.47)
                   : seed.z < 0.63 ? float3(0.77, 0.39, 0.18) : float3(0.88, 0.74, 0.52);
        ink = base * (0.77 + 0.11 * seed.y) + stone * (0.074 + 0.24 * y);
        ink += (0.18 + 0.82 * y) * (relief * face + 0.12 * chip - 0.22 * grit + 0.23 * vein);
        ink = lerp(ink, 0.24 * ground + float3(0.098, 0.078, 0.059), mortar);
        cover = 0.986;
    } else if (style == 74) {
        // Fresco. A dry trowel deposits a chalky, torn island of pigment.
        // Flakes expose the limestone undercoat along a dark crumbling lip.
        float2 p = st + float2(r.z * 0.15 * st.y, 0.17 * r.w * st.x);
        float pits = SxrMarkCraftGrit(p * float2(7.5, 4.3) + seed.zy * 8.0) * detail;
        float dust = SxrMarkCraftGrit(p * float2(17.0, 9.5) + seed.wx * 13.0) * tooth;
        float drag = SxrMarkCraftFold(2.4 * p.y + 0.39 * p.x + seed.z);
        float ochre = sin(3.26 * p.x + 1.53 * p.y + 1.19 * drag + 6.28 * seed.y);
        float fleck = 0.116 * ochre + 0.084 * sin(3.7 * p.y - 0.4 * p.x + 2.2 * ochre + 5.0 * seed.w) + 0.11 * drag;
        edge = 0.90 - dot(p * p, float2(0.82, 0.91)) - 0.18 * abs(p.y);
        edge += fleck - 0.31 * pits - 0.19 * dust;
        float fault = p.y + 0.34 * r.w * p.x - 0.66 * r.z + 0.45 * SxrMarkCraftFold(1.05 * p.x + seed.x);
        fault += 0.21 * SxrMarkCraftFold(2.4 * p.x + seed.z);
        float hairline = SxrMarkCraftBand(fault, 0.021, aa) * smoothstep(0.38, 0.79, seed.x) * detail;
        float crust = fleck + 0.21 * r.x + 0.14 * pits + 0.097 * dust;
        float loss = smoothstep(0.138 - 0.53 * aa, 0.246 + 0.53 * aa, crust);
        float lip = SxrMarkCraftBand(crust - 0.155, 0.024, 0.93 * aa);
        float3 earth = lerp(float3(0.26, 0.43, 0.50), float3(0.78, 0.41, 0.23), seed.y);
        float3 lime = float3(1.0, 0.92, 0.76) * (0.39 + 0.51 * y);
        ink = 0.69 * base + earth * (0.062 + 0.31 * y) + 0.11 * lime;
        ink = lerp(ink, lime, loss * 0.58);
        ink *= 1.0 - 0.23 * lip - 0.35 * hairline + 0.14 * dust - 0.18 * pits + 0.077 * r.w;
        cover = 0.91 - 0.13 * dust - 0.12 * pits;
    } else {
        // Gobelin. Three wound threads turn under two transverse picks.
        // Individual plies and the flyaway ends vanish at small sizes.
        float2 p = st;
        p.y += 0.073 * r.y * p.x + 0.059 * (p.x * p.x - 0.35);
        p.y += 0.024 * detail * sin(7.7 * p.x + 6.28 * seed.w);
        float row = floor(p.y * 1.67 + 0.5);
        float yarn = p.y * 1.67 - row;
        float spin = 6.2831853 * (6.13 * p.x + 0.76 * yarn + seed.y + 0.37 * row);
        float twist = cos(spin) * tooth;
        float ridge = (1.0 - 4.0 * yarn * yarn) * detail;
        float tip = abs(p.x) - (0.814 + 0.055 * row * r.w * detail + 0.016 * twist);
        edge = min(0.862 - abs(p.y), 0.29 - 3.42 * tip - 1.02 * detail * yarn * yarn);
        float pick = 1.5 * p.x + 0.5 * row + seed.x + 0.049 * yarn;
        float under = SxrMarkCraftBand(frac(pick) - 0.5, 0.119, 0.49 * aa) * detail;
        float glint = SxrMarkCraftBand(yarn + 0.126 + 0.045 * twist, 0.10, 1.67 * aa) * detail;
        float3 dye = row < -0.5 ? float3(0.17, 0.27, 0.58)
                 : row > 0.5 ? float3(0.77, 0.19, 0.24) : float3(0.88, 0.59, 0.19);
        ink = base * 0.86 + lerp(float3(0.57, 0.34, 0.27), dye, detail) * (0.075 + 0.19 * y);
        ink *= 1.0 + 0.32 * (ridge - 0.69 * detail) + 0.13 * twist;
        ink += float3(1.0, 0.89, 0.68) * (0.067 + 0.061 * shade) * glint;
        ink = lerp(ink, 0.68 * ground + float3(0.075, 0.066, 0.095), under * 0.67);
        cover = 0.97 - 0.12 * (detail - ridge);
    }

    float alpha = cover * cutout * smoothstep(-aa, aa, edge);
    return float4(clamp(ink, 0.0, 1.0), clamp(alpha, 0.0, 1.0));
}
#endif

#if defined(SXR_BRUSH_MODERN) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
// 76-80. Modern
// All edges and flecks are functions of the stroke itself. The short radius
// controls the smallest resolvable mark, independently of screen position.
float SxrMarkBmChip(float2 p)
{
    float2 h = frac(p * float2(.38747, .47191) + p.yx * float2(.17383, .27319));
    return frac((h.x + .41) * (h.y + .68) * 47.31) - .5;
}

float SxrMarkBmFray(float t, float roll)
{
    float2 k = float2(floor(t), roll * 57.4);
    return lerp(SxrMarkBmChip(k), SxrMarkBmChip(k + float2(1, 0)), frac(t));
}

float SxrMarkBmCover(float distanceIn, float aa)
{
    return smoothstep(-aa, aa, distanceIn);
}

float SxrMarkBmLight(float3 rgb)
{
    return dot(rgb, float3(.235, .675, .09));
}

// 76. Opaque mineral planes, clipped by a knife. The diagonal fold has
// a broken graphite score on one side and a thin chalk deposit on the other.
float4 SxrMarkBmShard(float2 p, float3 c, float3 g, float4 s, float f, float aa, float px, float shade)
{
    p.y *= s.y < .5 ? -1.0 : 1.0;
    float tooth = SxrMarkBmFray(8.0 * p.x + 2.0 * p.y, s.z) * smoothstep(2.0, 9.0, px);
    float plane = min(1.48 * (.82 - abs(p.x + .13 * p.y)), .74 - abs(p.y + .15 * p.x));
    float bevel = min(.67 + .33 * s.z - .81 * p.x + .46 * p.y,
                      .64 + .23 * s.w + .58 * p.x - .74 * p.y);
    float d = min(plane, bevel) + .043 * tooth;
    float seam = p.y + (.57 + .54 * s.x) * p.x + .56 * (s.w - .5) + .027 * tooth;
    float face = SxrMarkBmCover(seam, aa);
    float lum = SxrMarkBmLight(lerp(g, c, .56 + .4 * f));
    float heat = smoothstep(-.18, .24, c.r - .55 * c.b - .45 * c.g + .29 * (s.x - .54));
    float3 slate = lerp(float3(.047, .086, .124), float3(.65, .755, .845), lum);
    slate += float3(-.052, .101, -.056) * smoothstep(-.056, .117, c.g - c.b);
    float3 clay = lerp(float3(.16, .076, .042), float3(1.0, .79, .53), lum);
    float3 base = lerp(c, lerp(slate, clay, heat), .70);
    float3 tint = lerp(float3(.025, .078, .11), float3(.965, .842, .61), face);
    float3 paint = lerp(base, tint, (.115 + .16 * s.z) * (1.0 - .51 * f));
    float scratch = 1.0 - SxrMarkBmCover(abs(seam + .048) - .026, aa);
    float chalk = 1.0 - SxrMarkBmCover(abs(seam - .021) - .017, aa);
    float detail = smoothstep(2.0, 8.0, px) * (.57 + .84 * tooth);
    float border = (1.0 - SxrMarkBmCover(d - .058, aa)) * (.24 - .167 * f);
    float hatch = abs(frac(4.5 * (p.y - p.x) + s.x + .042 * tooth) - .5);
    float marks = (1.0 - SxrMarkBmCover(hatch - .081, 5.2 * aa)) * smoothstep(6.0, 15.0, px);
    float textureInk = .41 * marks * (1.0 - face) * smoothstep(.28, .81, s.y);
    paint = lerp(paint, float3(.073, .043, .048), border + detail * scratch * .57 + textureInk);
    float grain = SxrMarkBmChip(floor(p * float2(47.0, 29.0) + s.xw * 91.0)) * smoothstep(13.0, 33.0, px);
    paint += detail * chalk * float3(.29, .263, .201) + .036 * tooth + (shade - .5) * .063 + .077 * grain;
    return float4(paint, SxrMarkBmCover(d, aa) * .975);
}

// 77. Two scales of deckle on a coloured sheet. Torn fibres catch light
// along one lip and a narrow, partly transparent shadow slips underneath.
float4 SxrMarkBmScrap(float2 p, float3 c, float3 g, float4 s, float f, float aa, float px, float shade)
{
    p.y *= s.y < .5 ? -1.0 : 1.0;
    float rough = SxrMarkBmFray(p.x * 5.2 + p.y, s.x);
    float tufts = SxrMarkBmFray(p.x * 22.0 - 2.4 * p.y, s.w) * smoothstep(4.0, 17.0, px);
    float end = SxrMarkBmFray(p.y * 8.4 + p.x, s.z) * smoothstep(1.5, 6.0, px);
    float edgeY = .706 - abs(p.y + (.22 * s.w - .11) * p.x) + .26 * rough + .104 * tufts;
    float edgeX = (.815 - abs(p.x - .09 * p.y) + .117 * end) * 1.59;
    float cut = .91 + .2 * s.x - .75 * p.x - .58 * p.y;
    float d = min(min(edgeX, edgeY), cut);
    float paper = SxrMarkBmCover(d, aa) * .986;
    float offset = .07 * p.x - .12 * p.y;
    float shadow = SxrMarkBmCover(d + offset - .024, aa + .05) * (.44 - .30 * f);
    float lipWidth = (.077 + .07 * rough + .092 * tufts) * smoothstep(-.38, .52, p.y - .37 * p.x);
    float fibre = (1.0 - SxrMarkBmCover(d - lipWidth, aa)) * smoothstep(.01, .05, lipWidth);
    float lum = SxrMarkBmLight(lerp(g, c, .52 + .42 * f));
    float warm = smoothstep(-.072, .088, c.r - c.g + .146 * (s.z - .5));
    float3 sea = lerp(float3(.061, .328, .491), float3(.068, .496, .424), smoothstep(-.113, .048, c.g - c.b));
    float3 stock = lerp(sea, float3(.86, .352, .236), warm);
    float3 paperHue = lerp(float3(.943, .919, .885), float3(.962, .743, .262), smoothstep(.042, .294, c.r - c.b));
    stock = lerp(stock, paperHue, smoothstep(.546, .816, lum + .132 * (s.x - .5)));
    stock += (lum - SxrMarkBmLight(stock)) * .78;
    float3 pigment = lerp(c, stock, .66);
    pigment *= .938 + .104 * shade + .035 * rough + .037 * tufts;
    float torn = smoothstep(1.5, 6.5, px) * (.43 + .51 * smoothstep(.34, .86, s.z));
    pigment = lerp(pigment, float3(1, .937, .797), fibre * torn * (.82 + .18 * shade));
    float alpha = paper + (1.0 - paper) * shadow;
    return float4(lerp(g * .23, pigment, paper / max(alpha, .001)), alpha);
}

// 78. A local two-colour screen, with a second ink peeking out of register.
// The unresolved dot lattice converges to its covered area.
float4 SxrMarkBmPrint(float2 p, float3 c, float3 g, float4 s, float f, float aa, float px)
{
    float lum = SxrMarkBmLight(lerp(g, c, .47 + .48 * f));
    float warm = smoothstep(-.065, .107, c.r - max(c.b, c.g) + .044 * (s.x - .5));
    float3 key = float3(.043, .036, .107);
    float3 cool = lerp(float3(.083, .151, .593), float3(.017, .564, .602), smoothstep(-.021, .14, c.g - c.b));
    float3 colour = lerp(cool, float3(.967, .133, .223), warm);
    float gold = max(warm, smoothstep(.071, .205, c.r - c.b));
    float3 lightInk = lerp(float3(.135, .822, .942), float3(1, .796, .083), gold);
    float3 base = lerp(key, colour, smoothstep(.138, .376, lum));
    base = lerp(base, lightInk, smoothstep(.441, .623, lum));
    base = lerp(base, float3(1, .95, .819), smoothstep(.72, .823, lum));
    float aspect = 1.75 + .85 * f;
    float2 u = float2(p.x * aspect, p.y);
    float bend = .28 * (s.z - .5) * (p.x * p.x - .25);
    float side = .74 - abs(p.y + bend) - (.074 + .19 * f) * p.x;
    float cap = .872 * aspect - abs(u.x + (.35 * s.y - .17) * p.y);
    float d = min(min(side, cap), (cap + side) * .71 - .184);
    float2 screenUV = float2(.866 * u.x - .5 * u.y, .5 * u.x + .866 * u.y);
    float rate = 1.41 - .45 * f;
    float2 cell = frac(screenUV * rate + s.xw) - .5;
    float radius = .125 + .218 * (1.0 - lum);
    float dots = SxrMarkBmCover(radius - length(cell), rate * aa);
    dots = lerp(3.141593 * radius * radius, dots, smoothstep(1.8, 4.7, px / rate));
    float3 ink = lerp(float3(.815, .142, .382), key, smoothstep(.13, .29, lum));
    float screenLoad = .85 * (1.0 - .57 * f) * smoothstep(.09, .29, s.w);
    float3 paint = lerp(lerp(base, c, .15), ink, dots * screenLoad);
    float registration = (1.0 - SxrMarkBmCover(d - .117, aa)) * smoothstep(.03, .8, u.x + p.y);
    paint = lerp(paint, colour, .63 * registration);
    float contrast = SxrMarkBmLight(g) - SxrMarkBmLight(c);
    float trace = max(smoothstep(.024, .158, abs(contrast)), smoothstep(.855, .994, s.z));
    trace *= 1.0 - .69 * f * smoothstep(.55, .893, lum);
    float outline = (1.0 - SxrMarkBmCover(d - (.056 + .038 * f), aa)) * trace;
    float pen = smoothstep(.117, .26, contrast) * f;
    paint = lerp(paint, key, max(.88 * outline, pen));
    return float4(paint, .99 * SxrMarkBmCover(d, aa));
}

// 79. A bent, double-loaded brush with a splayed heel and streaks that
// break apart at the tip. Violet underpaint remains in the deepest grooves.
float4 SxrMarkBmSweep(float2 p, float3 c, float3 g, float4 s, float f, float aa, float px, float shade)
{
    float lum = SxrMarkBmLight(lerp(g, c, .5 + .42 * f));
    float warm = smoothstep(-.11, .143, 1.34 * (c.r - c.g) + .323 * (s.y - .5) + .065 * (shade - .5));
    float3 shadeInk = lerp(float3(.09, .098, .408), float3(.451, .037, .368), s.z);
    float blue = smoothstep(-.032, .141, c.b - c.g + .061 * (s.z - .5));
    float3 ocean = lerp(float3(.023, .683, .445), float3(.071, .291, .899), blue);
    float3 paint = lerp(ocean, float3(1, .256, .078), warm);
    paint = lerp(shadeInk, paint, smoothstep(.093, .403, lum));
    float sun = smoothstep(.01, .269, c.r - c.b + .35 * max(0.0, c.g - c.b));
    float3 lemon = lerp(float3(.876, .887, .971), float3(1, .855, .185), sun);
    paint = lerp(paint, lemon, smoothstep(.493, .804, lum));
    paint = lerp(paint + (lum - SxrMarkBmLight(paint)) * .63, c, .247);
    float bend = (s.x > .5 ? 1.0 : -1.0) * (.36 + .42 * s.w);
    float y = p.y - bend * (p.x * p.x - .27) + .11 * (s.y - .5) * p.x;
    float width = .643 - .17 * p.x - .257 * p.x * p.x;
    float vane = y / max(width, .18);
    float strands = px * max(.18, width);
    float bristle = SxrMarkBmFray(vane * 4.7 + p.x * .21, s.w) * smoothstep(1.35, 6.6, strands);
    float hair = SxrMarkBmFray(vane * 14.5 - p.x * .49, s.x) * smoothstep(6.0, 18.0, strands);
    float rag = SxrMarkBmFray(7.4 * p.x + 1.92 * y, s.y) * smoothstep(1.0, 4.5, px);
    float side = width - abs(y) + .116 * rag;
    float tail = (p.x + .859 - .11 * vane * vane - .12 * bristle) * 2.6;
    float tip = (.786 - p.x - .113 * vane * vane + .264 * bristle + .19 * hair) * 2.6;
    float d = min(side, min(tip, tail));
    float streak = smoothstep(.19, .63, vane + .46 * bristle + .26 * hair);
    float3 second = lerp(float3(.207, .083, .661), float3(1, .531, .048), warm);
    second = lerp(second, float3(.969, .825, .249), smoothstep(.32, .8, lum + s.z * .22));
    paint = lerp(paint, second, streak * (.42 + .2 * s.w));
    float ridges = smoothstep(1.6, 6.0, px) * bristle + .56 * hair;
    paint += ridges * (.155 + .084 * shade) + .048 * rag;
    float split = smoothstep(.32, .94, p.x) * smoothstep(.18, .46, -ridges);
    paint = lerp(paint, shadeInk, split * .41);
    return float4(paint, (.967 - .48 * split) * SxrMarkBmCover(d, aa));
}

// 80. Curved scissor cuts through black stock and ochre vellum.
// Negative slivers expose the previous layer instead of filling with white.
float4 SxrMarkBmSilhouette(float2 p, float3 c, float3 g, float4 s, float f, float aa, float px)
{
    p.y *= s.w < .5 ? -1.0 : 1.0;
    float arc = .156 + .27 * s.x;
    float v = p.y - arc * (p.x * p.x - .25);
    float leaf = .747 - .825 * p.x * p.x - abs(v + .113 * p.x);
    float bevel = (.821 - abs(p.x + .245 * v)) * 1.75;
    float d = min(leaf, bevel);
    float notch = abs(v - .432 + .38 * p.x * p.x - (.36 * s.z - .16) * p.x);
    float slit = .067 + .06 * s.z - .365 * (p.x + .17) * (p.x + .17) - notch;
    float cut = smoothstep(.53, .70, s.y) * (1.0 - f) * smoothstep(1.7, 5.6, px);
    float layer = SxrMarkBmCover(d, aa) * (1.0 - cut * SxrMarkBmCover(slit, aa));
    float lum = SxrMarkBmLight(lerp(g, c, .24 + .38 * f));
    float3 black = float3(.027, .029, .061) + .069 * c;
    float3 ember = lerp(float3(.356, .129, .143), float3(.943, .464, .159), smoothstep(.305, .555, lum));
    float3 vellum = lerp(float3(1, .728, .35), float3(1, .95, .779), smoothstep(.484, .797, lum));
    vellum = lerp(vellum, float3(.928, .475, .104), smoothstep(.18, .586, c.r - c.b));
    float3 stock = lerp(black, ember, smoothstep(.366, .454, lum));
    stock = lerp(stock, vellum, smoothstep(.493, .612, lum));
    float rim = (1.0 - SxrMarkBmCover(d - .057, aa)) * smoothstep(.06, .72, v - .2 * p.x);
    float reveal = (1.0 - SxrMarkBmCover(-slit - .054, aa)) * cut;
    stock = lerp(stock, lerp(ember, vellum, .62), .39 * max(rim, reveal) * smoothstep(1.0, 5.0, px));
    return float4(stock, .996 * layer);
}

float4 SxrMarkModern(int style, float2 st, float3 color, float3 ground, float4 seed, float fine, float px, float shade)
{
    float aa = min(.52, .645 / max(px, .1));
    float4 mark;
    if (style == 76) mark = SxrMarkBmShard(st, color, ground, seed, fine, aa, px, shade);
    else if (style == 77) mark = SxrMarkBmScrap(st, color, ground, seed, fine, aa, px, shade);
    else if (style == 78) mark = SxrMarkBmPrint(st, color, ground, seed, fine, aa, px);
    else if (style == 79) mark = SxrMarkBmSweep(st, color, ground, seed, fine, aa, px, shade);
    else mark = SxrMarkBmSilhouette(st, color, ground, seed, fine, aa, px);
    float clipEdge = 1.0 - max(abs(st.x), abs(st.y));
    mark.a *= smoothstep(0.0, min(.134, aa), clipEdge);
    return clamp(mark, 0.0, 1.0);
}
#endif

float4 SplatBrushMark(int style, float2 st, float3 color, float3 ground, float4 seed, float fine, float px, float shade)
{
    float4 sxrResult = float4(0.0, 0.0, 0.0, 0.0);
#if defined(SXR_BRUSH_PIGMENT) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
    [branch] if (style == 61) sxrResult = SxrMarkWetOil(st, color, ground, seed, fine, px, shade);
    [branch] if (style >= 62 && style <= 65) sxrResult = SxrMarkPigment(style, st, color, ground, seed, fine, px, shade);
#endif
#if defined(SXR_BRUSH_PRINT) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
    [branch] if (style >= 66 && style <= 70) sxrResult = SxrMarkPrint(style, st, color, ground, seed, fine, px, shade);
#endif
#if defined(SXR_BRUSH_MATERIAL) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
    [branch] if (style >= 71 && style <= 75) sxrResult = SxrMarkMaterial(style, st, color, ground, seed, fine, px, shade);
#endif
#if defined(SXR_BRUSH_MODERN) || defined(SXR_BRUSH_MARK_ALL_INTERNAL)
    [branch] if (style >= 76 && style <= 80) sxrResult = SxrMarkModern(style, st, color, ground, seed, fine, px, shade);
#endif
    return sxrResult;
}

#if defined(SXR_BRUSH_MARK_ALL_INTERNAL)
#undef SXR_BRUSH_MARK_ALL_INTERNAL
#endif
#endif // SXR_SPLAT_BRUSH_MARK_INCLUDED
