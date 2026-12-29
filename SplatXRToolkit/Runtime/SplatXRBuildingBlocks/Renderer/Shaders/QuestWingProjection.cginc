#ifndef SXR_WING_PROJECTION_INCLUDED
#define SXR_WING_PROJECTION_INCLUDED

struct SxrWingAnchor
{
    float4 pointSize;
    uint4 words;
};
StructuredBuffer<SxrWingAnchor> _SxrWingAnchors;
float4x4 _SxrWingWorld;  // unscaled anchors -> world
float4x4 _SxrWingClip;   // same cyclopean edge guard as the packed field
float4 _SplatFieldEye, _SplatFieldShift, _SplatQuietZone;
float4 _SxrWingOrigin, _SxrWingInfluence;
float4 _SxrWingRaster;   // full raster xy, isolated raster zw
float4 _SxrWingKnobs;    // material scale, field mix, layer alpha, explicit emitter
float4 _SxrWingRange;    // source count, selected count, batch, custom palette
float4 _SxrWingTints[3];

#if defined(SXR_WING_FIRE)
    #define SXR_WING_ID 22
#elif defined(SXR_WING_SILK)
    #define SXR_WING_ID 121
#else
    #define SXR_WING_ID 7
#endif

struct SxrWingInput
{
    float4 vertex : POSITION;
    uint instanceID : SV_InstanceID;
};
struct SxrWingOutput
{
    float4 vertex : SV_POSITION;
    float4 color : TEXCOORD0;
    float3 coord : TEXCOORD1;
    float3 extra : TEXCOORD2;
    float3 view : TEXCOORD3;
#if !defined(SXR_WING_COVER)
    nointerpolation float linearTarget : TEXCOORD4;
#endif
    UNITY_VERTEX_OUTPUT_STEREO
};

float4 SxrWingBytes(uint word)
{
    return float4(uint4(word, word >> 8u, word >> 16u, word >> 24u) & 255u) * (1. / 255.);
}

uint SxrWingIndex(SxrWingInput v, out uint slot)
{
#if defined(UNITY_STEREO_INSTANCING_ENABLED)
    uint batch = unity_InstanceID;
#else
    uint batch = v.instanceID;
#endif
    uint index = batch * (uint)_SxrWingRange.z + (uint)v.vertex.z;
    slot = index;
    if (index >= (uint)_SxrWingRange.y) return (uint)_SxrWingRange.x;
    return min((uint)_SxrWingRange.x - 1u,
        (uint)((index + .5) * _SxrWingRange.x / max(1., _SxrWingRange.y)));
}

// Full and isolated dimensions can coincide only on the private-depth path.
bool SxrWingDirect()
{
    return all(_SxrWingRaster.xy == _SxrWingRaster.zw);
}

float4 SxrWingFocus(float4 src)
{
    if (SxrWingDirect()) return src;
    // The same analytic shoulder as the scan. Use homogeneous clipping at
    // the near plane rather than teleporting single corners offscreen.
    float w = max(src.w, .04);
    float2 uv = src.xy * (.5 * _SxrWingRaster.xy) / w;
    float2 drop = (_SxrWingRaster.xy - _SxrWingRaster.zw) / (_SxrWingRaster.xy - 352.);
    float2 outside = max(abs(uv) - 160., 0.);
    float2 t = saturate(outside / 32.);
    uv -= sign(uv) * drop * t * (outside - 16. * t);
    src.xy = uv * (2. * w) / _SxrWingRaster.zw;
    return src;
}

float4 SxrWingPosition(float3 p)
{
    return mul(UNITY_MATRIX_VP, mul(_SxrWingWorld, float4(p, 1)));
}

struct SxrWingBase
{
    float3 offset;
    float3 ray;
    float room;
    float gain;
};

// Reproduce the packed scan's live-eye ray and the constraint at the sorting
// eye. Every point on the resulting blade remains in a convex per-anchor ball.
// Subtract the footprint BEFORE displacement. The quiet test is horizontal
// in world space, including above, below and behind the current headset.
SxrWingBase SxrWingAttach(float3 p, float extent)
{
    SxrWingBase b = (SxrWingBase)0;
    float scale = _SxrWingKnobs.x;
    float3 raw = p * scale;
    float3 ray = raw - _SplatFieldEye.xyz;
    b.ray = ray / scale;
    float d2 = max(dot(ray, ray), 1.e-12);
    float d = sqrt(d2);
    float3 vertical = _SplatQuietZone.xyz;
    float horizontal = length(ray - vertical * dot(vertical, ray));
    float metres = abs(scale) * _SplatFieldEye.w;
    float free = horizontal * _SplatFieldEye.w - _SplatQuietZone.w - extent * metres;
    b.room = max(0., free) / metres;
    float4 clip = mul(_SxrWingClip, float4(raw, 1));
    float2 ndc = abs(clip.xy) / max(clip.w, 1.e-5);
    float2 border = 1. - smoothstep(.76, 1.03, ndc);
    float edge = border.x * border.y * (1. - smoothstep(.09, .16, _SplatFieldShift.w / d2));
    float3 delta = raw - _SxrWingOrigin.xyz - _SxrWingInfluence.xyz;
    float mask = saturate(1. - dot(delta, delta) * _SxrWingInfluence.w);
    float nearFade = smoothstep(.70, 1.5, d * _SplatFieldEye.w);
    b.gain = _SxrWingKnobs.y * mask * mask * edge * smoothstep(0., 1.35, free) * nearFade;
    if (clip.w <= 0.) b.gain = 0.;
    UNITY_BRANCH if (b.gain > 0.)
    {
        float4 music = _SxrWingHistory[0];
        float unit = silkSpan(p);
        float3 q = (p - _SplatWingRoot.xyz) / unit;
        float4 state;
        float3 motion = silkBend(SXR_WING_ID, q, music, _SxrWingTicks[0].x, state) * (unit * scale);
        float limit = silkLimit(d, _SplatFieldEye.w, scale, ndc);
        float g = b.gain * silkDrive(music) * (.75 + .25 * max(music.x, music.w));
        motion *= g * min(1., limit * rsqrt(max(dot(motion, motion), 1.e-10)));
        float3 v = ray + motion;
        float invDist = rsqrt(max(dot(v, v), 1.e-12));
        float3 shift = _SplatFieldShift.xyz;
        float along = dot(shift, v * invDist);
        float travel = sqrt(max(d2 + 2. * dot(shift, ray) + along * along, 1.e-12)) - along;
        float ratio = travel * invDist;
        b.offset = WingBound((motion * ratio + ray * (ratio - 1.)) / scale, b.room);
    }
    return b;
}

#if defined(SXR_WING_COVER)
SxrWingOutput SxrWingCoverVertex(SxrWingInput v)
{
    UNITY_SETUP_INSTANCE_ID(v);
    SxrWingOutput o = (SxrWingOutput)0;
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.vertex = float4(0., 0., 2., 1.);
    uint slot;
    uint i = SxrWingIndex(v, slot);
    UNITY_BRANCH if (i >= (uint)_SxrWingRange.x) return o;
    SxrWingAnchor a = _SxrWingAnchors[i];
    if ((a.words.x >> 24u) < 36u || a.pointSize.w <= 0.) return o;
    SxrWingBase b = SxrWingAttach(a.pointSize.xyz, 2.7 * a.pointSize.w);
    // Offset away from the head on the view ray. A conservative depth shell
    // hides distant pieces without cutting holes into their own attachment.
    float3 p = a.pointSize.xyz + b.offset;
    float4 c = SxrWingPosition(p + (b.ray + b.offset) * .035);
    if (c.w <= .06 || c.w > 500.) return o;
    float r = min(c.w * .028, a.pointSize.w * abs(_SxrWingKnobs.x) * _SplatFieldEye.w * 1.55);
    c.xy += v.vertex.xy * r * float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11);
    o.vertex = SxrWingFocus(c);
    o.coord.xy = v.vertex.xy;
    return o;
}

float4 SxrWingCoverFragment(SxrWingOutput i) : SV_Target
{
    clip(1. - dot(i.coord.xy, i.coord.xy));
    return 0.;
}
#else

// Keep custom linear game colors intact on the scan. The attachments
// are written into the display-encoded target and receive the encoded stops.
float3 SxrWingTint(float3 stock, float t)
{
    float3 color = lerp(_SxrWingTints[0].rgb, _SxrWingTints[1].rgb, smoothstep(.0,.50,t));
    color = lerp(color, _SxrWingTints[2].rgb, smoothstep(.50,1.,t));
    return lerp(stock, color, _SxrWingRange.w);
}

SxrWingOutput SxrWingVertex(SxrWingInput v)
{
    UNITY_SETUP_INSTANCE_ID(v);
    SxrWingOutput o = (SxrWingOutput)0;
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.vertex = float4(0., 0., 2., 1.);
    uint slot;
    uint i = SxrWingIndex(v, slot);
    UNITY_BRANCH if (i >= (uint)_SxrWingRange.x) return o;
    SxrWingAnchor a = _SxrWingAnchors[i];
    float3 p = a.pointSize.xyz;
    o.linearTarget = SxrWingDirect() ? 1. : 0.;
    // Explicit game placement redirects a limited subset. Keep regular
    // motion entirely on the source when the caller supplied no emitter.
#if defined(SXR_WING_FIRE) || defined(SXR_WING_SILK)
    if ((a.words.x >> 24u) < 36u || a.pointSize.w <= 0.) return o;
#endif
#if defined(SXR_WING_FIRE)
    // Select logical paths before the source stride. For a 32k source
    // and 1k paths the raw index alone would send every path to one point.
    bool explicitHit = _SxrWingKnobs.w > .5 && slot < 2048u && ((slot & 15u) == 0u);
    if (explicitHit) p = _SxrWingOrigin.xyz / _SxrWingKnobs.x;
#elif !defined(SXR_WING_SILK)
    if (_SxrWingKnobs.w > .5 && slot == 0u)
        p = _SxrWingOrigin.xyz / _SxrWingKnobs.x;
#endif
    float unit = silkSpan(p);
    float3 q = (p - _SplatWingRoot.xyz) / unit;
    float beat = _SxrWingTicks[0].x;
    float4 music = _SxrWingHistory[0];
#if defined(SXR_WING_FIRE) || defined(SXR_WING_SILK)
    SxrWingBase b = SxrWingAttach(p, max(.034 * unit, 2.7 * a.pointSize.w));
    UNITY_BRANCH if (b.gain <= .001 || b.room <= 0.) return o;
    int k = (int)v.vertex.y;
    float f = float(k) * (1. / 12.);
    float edge = v.vertex.x;
    float4 rgb = SxrWingBytes(a.words.x);
    float3 seed = SxrWingBytes(a.words.w).xyz;
    float3 correct = b.offset - WingRootOffset(SXR_WING_ID, p, b.room, b.gain);
    float opacity, shine;
#if defined(SXR_WING_SILK)
    float tint;
    float3 strand = silkUnit(SxrWingBytes(a.words.z).xyz * 2. - 1.);
    float3 samplePos = WingFan(p, q, seed, unit, b.room, b.gain, k, f, strand,
        a.pointSize.w, edge, opacity, shine, tint);
    float3 pt = p + WingBound(samplePos - p + correct * (1. - f), b.room);
    float3 silk = lerp(float3(.215,.045,.93), float3(.10,.82,.96), smoothstep(.0,.44,tint));
    silk = lerp(silk, float3(1.,.165,.32), smoothstep(.39,.91,tint));
    silk = SxrWingTint(lerp(silk, rgb.rgb, .18), tint);
    float alpha = opacity * (.4 + .6 * rgb.a) * (_SplatWingRoot.w > 0. ? 1.36 : 1.94);
    o.color = float4(silk * (.92 + .41 * shine), alpha * _SxrWingKnobs.z);
    o.vertex = SxrWingFocus(SxrWingPosition(pt));
    o.view = b.ray + (pt - p);
    o.extra = float3(seed.x + seed.y + seed.z, tint, shine);
    o.coord = float3(edge, f, 0.);
#else
    float lane;
    float4 seat = WingNode(p, lane);
    if (explicitHit) { seat = float4(p, unit * .28); lane = floor(seed.y * 5.999); }
    SxrWingSparkSeed launch = WingSparkSeed(p, seed, unit, seat, lane);
    // Cull the entire path, never isolated corners. The old tail can still
    // be alive after the leading point has already reached its horizon.
    UNITY_BRANCH if (launch.mask <= 0. || launch.elapsed <= 0. ||
        launch.elapsed - .25 * max(0., beat - WingTickAt(12)) >= launch.horizon) return o;
    float3 spark = WingSparkPoint(p, unit, b.room, b.gain, k, f, launch, opacity, shine);
    // The correction decays after ignition. Do not bend old cinders when
    // the source turns around. Remaining widths are included in b.room.
    float3 pt = p + WingBound(spark - p + correct * (1. - f), b.room);
    int ahead = (k == 12) ? 11 : k + 1;
    float ignoreA, ignoreB;
    float3 tail = WingSparkPoint(p, unit, b.room, b.gain, ahead, float(ahead) * (1. / 12.),
        launch, ignoreA, ignoreB);
    float3 tangent = (tail - spark) * (k == 12 ? -1. : 1.);
    float speed = min(1., 32. * length(tangent) / unit);
    float3 normal = silkUnit(cross(tangent, b.ray + (pt - p)));
    float crest = smoothstep(.04, .67, speed);
    float profile = (1. - f) * (.77 + .39 * exp(-16. * f)) * (k == 0 ? .47 : 1.);
    profile *= 1. + .42 * smoothstep(.85, 1., seed.x) * sin(3.14159265 * f);
    float thick = .0065 + .012 * pow(seed.x, 6.) + .015 * exp(-18. * f);
    float width = unit * min(.032, thick * min(1., .04 + profile) * (.55 + .55 * crest));
    float t = saturate(.53 + .22 * (seed.z - .5) + .37 * sin(q.x * 2.9 + q.z * 2. +
        beat * .78539816) + .1 * q.y - .29 * f);
    float3 ember = lerp(float3(.67,.042,.32), float3(1.,.32,.043), smoothstep(.04,.66,t));
    ember = lerp(ember, float3(1.,.81,.36), smoothstep(.55,1.,t));
    ember = SxrWingTint(lerp(ember, rgb.rgb, .11), t);
    float alpha = opacity * min(1., profile * 1.3) * (.32 + .68 * crest) *
        (.36 + .64 * rgb.a) * (.52 + .48 * seed.z) * (_SplatWingRoot.w > 0. ? 1.2 : 1.71);
    o.color = float4(ember * (.71 + .74 * shine), alpha * _SxrWingKnobs.z);
    o.vertex = SxrWingFocus(SxrWingPosition(pt + normal * (edge * width)));
    o.coord = float3(edge, f, 1.);
#endif
#else
    float h = a.pointSize.w;
    SxrWingBase b = SxrWingAttach(p, .96 * h);
    float gain = b.gain * silkDrive(music);
    UNITY_BRANCH if (gain <= .002 || b.room <= 0.) return o;
    float4 pigment = asfloat(a.words);
    float3 local, target;
    float2 spin;
    float hinge, ridge;
    silkFold(q, music, beat, local, target, spin, hinge, ridge);
    float lift = smoothstep(.02, .53, hinge);
    float crossing = 4. * hinge * (1. - hinge);
    float alpha = gain * (.19 + .81 * lift) * smoothstep(.007, .31, hinge) *
        (.13 + .32 * ridge + .77 * crossing);
    if (alpha < .005) return o;
    int face = (int)v.vertex.y;
    int c = (int)v.vertex.x;
    float s = (face & 1) == 0 ? 1. : -1.;
    float x = float((c & 1) * 2 - 1);
    float y = float((c & 2) - 1);
    float3 corner = face < 2 ? float3(x,y,s) : (face < 4 ? float3(s,x,y) : float3(y,s,x));
    float3 axis = face < 2 ? float3(0,0,s) : (face < 4 ? float3(s,0,0) : float3(0,s,0));
    float2 rotation = spin * gain;
    float3 normal = silkHinge(axis, rotation);
    float3 view = -silkUnit(b.ray + b.offset);
    if (dot(normal, view) <= 0.) return o;
    float3 ratio = float3(.98,.89,.34 + .43 * pigment.w);
    float3 cell = silkHinge(corner * ratio, rotation) * h * (.40 + .085 * hinge) * smoothstep(0.,.32,alpha);
    o.vertex = SxrWingFocus(SxrWingPosition(p + b.offset + cell));
    o.coord = corner;
    float3 light = normalize(float3(-.43,.78,-.46));
    float diffuse = saturate(dot(normal, light));
    float rim = 1. - saturate(dot(normal, view));
    float specular = pow(saturate(dot(normal, silkUnit(light + view))), 22.);
    float tone = dot(pigment.rgb, float3(.27,.59,.14));
    float3 core = lerp(float3(.029,.16,.29), float3(.078,.78,.70), ridge);
    float3 brass = lerp(float3(.48,.131,.035), float3(1.,.654,.16), ridge);
    float copper = smoothstep(.20,.78,.17 + .69*hinge + .19*sin(4.*q.x-3.*q.y+beat*.78539816)-.35);
    float3 alloy = SxrWingTint(lerp(core, brass, copper), ridge);
    pigment.rgb = SxrWingTint(pigment.rgb, tone);
    float3 toneFace = face < 2 ? pigment.rgb * .97 + alloy * .17 :
        alloy * (.4 + .58 * tone) + .23 * pigment.rgb;
    float3 value = (.52 + .59 * diffuse) * toneFace + specular * float3(.99,.88,.62) * .72 +
        .24 * rim * rim * alloy;
    o.color = float4(value, alpha * (.54 + .43 * pigment.w) * _SxrWingKnobs.z);
    o.extra = alloy * (.22 + .48 * ridge) + .12 + specular * .32;
#endif
    return o;
}

float4 SxrWingDisplay(SxrWingOutput i)
{
#if defined(SXR_WING_FIRE)
    float r = i.coord.x * i.coord.x;
    float bloom = exp2(-3.5 * r) * .52;
    float edge = 1. - smoothstep(.48, 1., r);
    float inner = exp2(-9.2 * r);
    float filament = exp2(-49. * r);
    float head = 1. - smoothstep(0., .135, i.coord.y);
    float a = saturate(i.color.a * edge);
    float3 c = i.color.rgb * (bloom + inner * .58 + filament * .27) +
        (filament * (.072 + head * .37) + .46 * head * exp2(-3. * r)) * float3(1.,.95,.81);
    // The isolated composite decodes straight sRGB after unpremultiplying.
    // Include the bright core in its coverage instead of clipping it there.
    c = saturate(c);
    float cover = max(max(c.x, c.y), max(c.z, saturate(bloom * .83 + inner * .49 + filament * .20)));
    return float4(c * a, cover * a);
#elif defined(SXR_WING_SILK)
    float3 n = silkUnit(cross(ddx(i.view), ddy(i.view)));
    float3 eye = silkUnit(-i.view);
    float rim = 1. - abs(dot(n, eye));
    float facing = .5 + .5 * dot(n, normalize(float3(.27,.57,-.8)));
    float x = i.coord.x;
    float y = i.coord.y;
    float peak = .49 + .51 * cos(silkTau * (.7 * x - .33 * y + .41 * i.extra.x));
    float a = 1. - abs(x);
    float g = exp2(-100. * (a - .053) * (a - .053));
    float ends = (1. - smoothstep(.59, 1., y)) * smoothstep(.0, .14, y);
    float wave = .5 + .5 * sin(18.5 * x - 4.1 * y + 2.6 * i.extra.x);
    float stripe = .86 + .14 * wave + .15 * peak;
    float glow = .53 + .42 * rim * rim + .26 * facing + .51 * g;
    float3 thinFilm = .66 + .34 * cos(float3(.2,2.3,4.2) + silkTau *
        (.31 * x + .69 * rim - .5 * y + .14 * i.extra.x));
    float3 c = i.color.rgb * (.82 + .37 * peak) * stripe +
        thinFilm * thinFilm * (.087 + .39 * rim * rim + .32 * g);
    float alpha = saturate(i.color.a * ends * glow * smoothstep(.0, .065, a));
    return float4(saturate(c) * alpha, alpha);
#else
    float3 m = abs(i.coord);
    float edge = max(min(m.x,m.y), min(max(m.x,m.y),m.z));
    float width = clamp(.65 * fwidth(edge), .04, .26);
    float r = smoothstep(.905 - width, 1. + width, edge);
    float b = min(m.x, min(m.y, m.z));
    float corner = 1. - smoothstep(1.86 - width, 2. + width, b + edge);
    float a = saturate(i.color.w * corner);
    float3 c = i.color.rgb * (1. - r * .28) + r * i.extra + smoothstep(.5,.99,edge) * .055;
    return float4(saturate(c) * a, a);
#endif
}

float4 SxrWingToLinear(float4 layer)
{
    // Match the straight sRGB decode in QuestScanComposite, including
    // partial coverage. RGB is premultiplied again for the camera blend.
    float3 code = saturate(layer.rgb / (layer.a > 0. ? layer.a : 1.));
    float3 decoded = lerp(code / 12.92, pow((code + .055) / 1.055, 2.4), step(.04045, code));
    return float4(decoded * layer.a, layer.a);
}

float4 SxrWingFragment(SxrWingOutput i) : SV_Target
{
    float4 display = SxrWingDisplay(i);
    if (i.linearTarget < .5) return display;
    return SxrWingToLinear(display);
}
#endif
#endif
