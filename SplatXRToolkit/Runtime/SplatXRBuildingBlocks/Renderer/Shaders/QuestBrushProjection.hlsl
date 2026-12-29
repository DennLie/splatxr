#ifndef SXR_BRUSH_PROJECTION_INCLUDED
#define SXR_BRUSH_PROJECTION_INCLUDED

struct SxrBrushAnchor
{
    float4 pointSize;
    uint4 words;
};
StructuredBuffer<SxrBrushAnchor> _SxrBrushAnchors;
StructuredBuffer<uint> _SxrBrushIndices;
uint _SxrBrushCount, _SplatBatchSize;
int _SxrBrushStyle;
float4x4 _SxrBrushWorld;
float4 _SxrBrushTip;       // width, coarse ratio, fine ratio, roll
float4 _SxrBrushRaster;    // full target xy, focused target zw
float4 _SxrBrushKnobs;     // metres per anchor unit, quiet radius, opacity, half-width cap
float4 _SxrBrushSignal;    // bass, mid, treble, onset
float4 _SxrBrushOrigin;    // after material scale, inverse field size
float4 _SxrBrushInfluence; // relative influence center, inverse radius squared
float4 _SxrBrushPhase;     // material scale, sweep strength, sweep location, paint mix

struct SxrBrushInput
{
    float4 vertex : POSITION;
    uint instanceID : SV_InstanceID;
};
struct SxrBrushOutput
{
    float4 vertex : SV_POSITION;
    float3 coord : TEXCOORD0; // local st or warped scan pixels, seam flag
    nointerpolation float4 paint : TEXCOORD1;
    nointerpolation float4 ground : TEXCOORD2;
    nointerpolation float4 seed : TEXCOORD3;
    nointerpolation float2 pxShade : TEXCOORD4;
    nointerpolation float3 dualU : TEXCOORD5;
    nointerpolation float3 dualV : TEXCOORD6;
    nointerpolation float3 dualW : TEXCOORD7;
    UNITY_VERTEX_OUTPUT_STEREO
};

float4 SxrBrushBytes(uint v)
{
    return float4(uint4(v, v >> 8u, v >> 16u, v >> 24u) & 255u) * (1.0 / 255.0);
}

// A single, cyclopean orientation and focal length define the physical quad.
// Each eye then projects the very same endpoints, including their real Z offset.
void SxrBrushHead(out float3 eye, out float3 right, out float3 up, out float3 forward, out float focal)
{
#if defined(USING_STEREO_MATRICES)
    eye = .5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
    forward = -normalize(unity_StereoMatrixV[0][2].xyz + unity_StereoMatrixV[1][2].xyz);
    float3 y = unity_StereoMatrixV[0][1].xyz + unity_StereoMatrixV[1][1].xyz;
    right = normalize(cross(y, forward));
    up = cross(forward, right);
    focal = .25 * _SxrBrushRaster.y *
        (unity_StereoCameraProjection[0]._m11 + unity_StereoCameraProjection[1]._m11);
#else
    eye = _WorldSpaceCameraPos;
    right = UNITY_MATRIX_V[0].xyz;
    up = UNITY_MATRIX_V[1].xyz;
    forward = -UNITY_MATRIX_V[2].xyz;
    focal = .5 * _SxrBrushRaster.y * unity_CameraProjection._m11;
#endif
}

float3 SxrBrushDirection(float3 anchorPos, float3 direction, float4 seed, int style)
{
    // Quantization and roll in the original reflected SXRB reference frame.
    if (style == 76 || style == 78 || style == 70 || style == 75)
    {
        float angle = atan2(direction.y, direction.x);
        float snap = style == 76 ? .61 : .78539816;
        float refAngle = style == 75 ? .23 + (seed.z > .6 ? 1.57079633 : 0.0)
            : floor(angle / snap + .5) * snap;
        direction.xy = length(direction.xy) * float2(cos(refAngle), sin(refAngle));
    }
    float3 radial = anchorPos * rsqrt(max(dot(anchorPos, anchorPos), 1e-20));
    float3 side = cross(radial, direction);
    if (dot(side, side) < 1e-5)
        side = cross(abs(direction.x) < .8 ? float3(1,0,0) : float3(0,1,0), direction);
    float roll = (seed.y - .5) * _SxrBrushTip.w;
    return normalize(direction * cos(roll) + normalize(side) * sin(roll));
}

float3 SxrBrushTone(float3 color, float4 seed, int style, float open, float3 q)
{
    float3 luma = float3(.2126, .7152, .0722);
    float tone = dot(color, luma);
    float3 pigment = (color - tone) * (style == 61 ? .89 : 1.04) + tone;
    float4 music = _SxrBrushSignal;
    float strength = _SxrBrushPhase.w * open;
    float split = (seed.x - .5) * (.036 + strength * (.065 * music.z + .062 * music.y));
    pigment += split * float3(1., .32, -.88);
    float hit = music.x * .4 + music.w * .7;
    pigment += strength * ((.042 * hit - .018) * (.35 + pigment) + .084 * (seed.w - .45) * music.y);
    float band = saturate(1. - abs(dot(q, float3(.8, .48, -.36)) - _SxrBrushPhase.z) * 1.42);
    pigment += _SxrBrushPhase.y * open * music.y * float3(.018, .155, .14) * (band * band);
    return saturate(pigment);
}

// Inverse pair for QuestScanComposite's 320-pixel native core and 32-pixel shoulder.
float2 SxrBrushWarp(float2 p, float2 drop)
{
    float2 outside = max(abs(p) - 160., 0.);
    float2 t = saturate(outside / 32.);
    return p - sign(p) * drop * t * (outside - 16. * t);
}

float2 SxrBrushUnwarp(float2 p)
{
    float2 drop = (_SxrBrushRaster.xy - _SxrBrushRaster.zw) / (_SxrBrushRaster.xy - 352.);
    float2 g = max(abs(p) - 160., 0.);
    // Rationalized root avoids division by a tiny drop or cancellation near 160.
    float2 curved = 2. * g / (1. + sqrt(saturate(1. - drop * (g / 16.))));
    float2 linearPart = (g - 16. * drop) / (1. - drop);
    float2 outside = lerp(curved, linearPart, step(32. - 16. * drop, g));
    return p + sign(p) * (outside - g);
}

float3 SxrBrushPixel(float4 clipPosition)
{
    return float3(clipPosition.xy * (.5 * _SxrBrushRaster.xy), clipPosition.w);
}

float2 SxrBrushProject(float3 p)
{
    return p.xy / p.z;
}

// Affine regions need one perspective-correct interpolation. Across a focus
// shoulder, warp the bounds and recover exact brush coordinates per fragment.
// This avoids sliding the middle of a long stroke when the user turns.
void SxrBrushRasterize(inout SxrBrushOutput o, float3 c, float3 a, float3 b, float2 corner)
{
    float2 drop = (_SxrBrushRaster.xy - _SxrBrushRaster.zw) / (_SxrBrushRaster.xy - 352.);
    float2 center = SxrBrushProject(c);
    float2 reach = (abs(a.xy - center * a.z) + abs(b.xy - center * b.z)) /
        (c.z - abs(a.z) - abs(b.z));
    float2 distance = abs(center);
    float2 edge = .5 * _SxrBrushRaster.xy;
    if (any(distance - reach > edge)) return;
    bool2 outer = distance - reach >= 192.;
    bool2 inner = distance + reach <= 160.;
    if (all(outer | inner))
    {
        float3 v = c + a * corner.x + b * corner.y;
        float2 p = SxrBrushWarp(SxrBrushProject(v), drop);
        o.vertex = float4(p * (2. / _SxrBrushRaster.zw), .5, 1.) * v.z;
        o.coord = float3(corner, 0.);
        return;
    }

    float2 ll = SxrBrushProject(c - a - b);
    float2 lr = SxrBrushProject(c + a - b);
    float2 ul = SxrBrushProject(c - a + b);
    float2 ur = SxrBrushProject(c + a + b);
    float2 lo = min(min(ll, lr), min(ul, ur));
    float2 hi = max(max(ll, lr), max(ul, ur));
    float2 p = SxrBrushWarp(lerp(lo, hi, .5 + .5 * corner), drop);
    o.vertex = float4(p * (2. / _SxrBrushRaster.zw), .5, 1.);
    o.coord = float3(p, 1.);
    o.dualU = cross(b, c);
    o.dualV = cross(c, a);
    o.dualW = cross(a, b);
}

SxrBrushOutput SxrBrushVertex(SxrBrushInput v)
{
    UNITY_SETUP_INSTANCE_ID(v);
    SxrBrushOutput o = (SxrBrushOutput)0;
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.vertex = float4(0., 0., 2., 1.);
#if defined(UNITY_STEREO_INSTANCING_ENABLED)
    uint batch = unity_InstanceID;
#else
    uint batch = v.instanceID;
#endif
    uint id = batch * _SplatBatchSize + (uint)v.vertex.z;
    UNITY_BRANCH if (id >= _SxrBrushCount) return o;
    SxrBrushAnchor row = _SxrBrushAnchors[_SxrBrushIndices[id]];
    float3 rest = row.pointSize.xyz;
    float3 relative = rest * _SxrBrushPhase.x - _SxrBrushOrigin.xyz;
    float3 delta = relative - _SxrBrushInfluence.xyz;
    float mask = saturate(1. - dot(delta, delta) * _SxrBrushInfluence.w);
    UNITY_BRANCH if (mask <= 0.) return o;

    float3 center = mul(_SxrBrushWorld, float4(rest, 1.)).xyz;
    float4 clipCenter = mul(UNITY_MATRIX_VP, float4(center, 1.));
    UNITY_BRANCH if (clipCenter.w <= 0. || clipCenter.z < 0. || clipCenter.z > clipCenter.w) return o;
    float3 eye, right, up, forward;
    float focal;
    SxrBrushHead(eye, right, up, forward, focal);
    float3 ray = center - eye;
    float depth = dot(ray, forward);
    if (depth <= .06 || depth > 500. || focal <= 0.) return o;
    float2 slope = float2(dot(ray, right), dot(ray, up)) / depth;
    focal /= depth;

    float4 paint = SxrBrushBytes(row.words.x);
    float4 ground = SxrBrushBytes(row.words.y);
    float4 flow = SxrBrushBytes(row.words.z);
    float4 seed = SxrBrushBytes(row.words.w);
    float fine = ground.w;
    int style = _SxrBrushStyle;
    float3 local = SxrBrushDirection(rest, flow.xyz * 2. - 1., seed, style);
    float3 tangent = mul((float3x3)_SxrBrushWorld, local) / _SxrBrushKnobs.x;
    float tz = dot(tangent, forward);
    float2 projected = float2(dot(tangent, right), dot(tangent, up)) - slope * tz;
    float axisLen = length(projected);
    if (axisLen <= .04) return o;
    float2 axis = projected / axisLen;
    float size = row.pointSize.w * _SxrBrushKnobs.x * _SxrBrushTip.x;
    float ratio = lerp(_SxrBrushTip.y, _SxrBrushTip.z, fine);
    float halfH = size * focal * lerp(.50, .73, fine) * sqrt(3.3 / ratio);
    float halfW = halfH * ratio * clamp(axisLen, .26, 1.12);
    // At grazing angles even a long brush can project taller than it is wide.
    // Limit both axes together, independently of the PC's angular width cap.
    float limit = .0975 * min(_SxrBrushRaster.x, _SxrBrushRaster.y);
    float cap = min(1., min(limit / max(halfW, .5),
        _SxrBrushKnobs.w / max(max(halfW, halfH), .5)));
    halfH = max(.85, halfH * cap);
    halfW = max(1., halfW * cap);

    float dz = clamp(tz * halfW / max(.26, axisLen) / focal, -.22 * depth, .22 * depth);
    float2 xy = axis * (halfW / focal) + slope * dz;
    float3 longAxis = right * xy.x + up * xy.y + forward * dz;
    float3 shortAxis = (up * axis.x - right * axis.y) * (halfH / focal);
    float3 a = SxrBrushPixel(mul(UNITY_MATRIX_VP, float4(longAxis, 0.)));
    float3 b = SxrBrushPixel(mul(UNITY_MATRIX_VP, float4(shortAxis, 0.)));
    if (clipCenter.w <= abs(a.z) + abs(b.z) + 1e-5) return o;

    // Guard the entire footprint around the live viewer, including the back.
    // Beat and light affect only sRGB. No time input participates in geometry.
    float extent = max(2.7 * size, length(longAxis) + length(shortAxis));
    float freeSpace = length(ray.xz) - _SxrBrushKnobs.y - extent;
    float open = smoothstep(0., 1.35, freeSpace);
    paint.rgb = SxrBrushTone(paint.rgb, seed, style, open, relative * _SxrBrushOrigin.w);
    paint.a *= smoothstep(.04, .32, axisLen) * lerp(.23, 1., smoothstep(.06, .50, paint.a));
    if (style == 76 || style == 77 || style == 78 || style == 71 || style == 73)
        paint.a *= 1. - .86 * pow(fine, 3.8);
    paint.a *= mask * mask * _SxrBrushKnobs.z;
    if (paint.a < .5 / 255.) return o;
    o.paint = paint;
    o.ground = ground;
    o.seed = seed;
    o.pxShade = float2(halfH, flow.w);
    SxrBrushRasterize(o, SxrBrushPixel(clipCenter), a, b, v.vertex.xy);
    return o;
}

float4 SxrBrushFragment(SxrBrushOutput i) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    float2 st = i.coord.xy;
    UNITY_BRANCH if (i.coord.z > .5)
    {
        float3 p = float3(SxrBrushUnwarp(st), 1.);
        float d = dot(p, i.dualW);
        if (abs(d) < 1e-12) return 0.;
        st = float2(dot(p, i.dualU), dot(p, i.dualV)) / d;
        if (any(abs(st) > 1.)) return 0.;
    }
    float4 layer = SplatBrushMark(_SxrBrushStyle, st, i.paint.rgb, i.ground.rgb,
        i.seed, i.ground.a, i.pxShade.x, i.pxShade.y);
    float alpha = saturate(layer.a * i.paint.a);
    return float4(saturate(layer.rgb) * alpha, alpha);
}
#endif
