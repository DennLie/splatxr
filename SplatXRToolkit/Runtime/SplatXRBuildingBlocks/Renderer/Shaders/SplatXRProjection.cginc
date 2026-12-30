// Gaussian splat projection and rasterization adapted from GaussianSplats3D
// by Mark Kellogg (https://github.com/mkkellogg/GaussianSplats3D).
// MIT License, Copyright (c) 2023 Mark Kellogg. See THIRD_PARTY_NOTICES.md.

#define SPLATXR_TAGGED_ORDER_V1 1

#if defined(SPLATXR_BUFFERED)
    // One transform for the whole draw, regardless of instance count.
    #define UNITY_DONT_INSTANCE_OBJECT_MATRICES
#endif

#include "UnityCG.cginc"

#if defined(SPLATXR_BUFFERED)
#if defined(SPLATXR_PACKED)
// QuestPackedSplatData: float32 XYZ, half4 RGBA, scaled half6 L.
struct SplatData
{
    uint4 centerRG;
    uint4 blueOpacityL;
};

// Keep the legacy variance floor, but avoid subtracting the long variance
// from a nearly equal eigenvalue. For a thin horizontal splat, rounding
// that subtraction can otherwise rotate the footprint by a quarter turn.
float2 PackedMajorAxis(float a, float b, float d, float halfTrace,
                       out float major, out float minor)
{
    float delta = 0.5 * (a - d);
    float gap2 = delta * delta + b * b;
    float gap = sqrt(gap2);
    float spread = max(sqrt(0.1), gap);
    major = halfTrace + spread;
    minor = halfTrace - spread;

    // The footprint floor changes lengths only. Using it to derive an axis
    // could rotate a subpixel splat as its width crossed the threshold.
    // Choose the longer column of the actual covariance minus lambda_min I.
    float2 axis = delta >= 0.0 ? float2(gap + delta, b) : float2(b, gap - delta);
    float length2 = dot(axis, axis);
    return length2 > 1e-20 ? axis * rsqrt(max(length2, 1e-20)) : float2(0.0, 1.0);
}

float3x3 unpackCholesky(uint3 pairs)
{
    // Diagonal sign bits hold the shared exponent bin (see QuestSplatPacking).
    uint bin = ((pairs.x >> 15) & 1u) | ((pairs.y >> 14) & 2u) | ((pairs.z >> 13) & 4u);
    float scale = asfloat((55u + 18u * bin) << 23);
    float3 diagonal = f16tof32(pairs & 0x7fffu) * scale;
    float3 off = f16tof32(pairs >> 16) * scale;
    return float3x3(diagonal.x, 0, 0,
                    off.x, diagonal.y, 0,
                    off.y, off.z, diagonal.z);
}
#else
struct SplatData
{
    float4 centerOpacity;
    float4 color;
    float4 covA;
    float4 covB;
};
#endif

StructuredBuffer<SplatData> _SplatData;
#if defined(SPLATXR_PAGED)
StructuredBuffer<SplatData> _SplatPage1;
StructuredBuffer<SplatData> _SplatPage2;
uint _SplatPageSize;
#endif

SplatData loadSplat(uint id)
{
    #if defined(SPLATXR_PAGED)
    // Keep individual buffer reads inside their valid range. Never split the
    // transparent draw or remap the global ID used for proxy coverage below.
    SplatData record = (SplatData)0;
    UNITY_BRANCH if (id < _SplatPageSize)
        record = _SplatData[id];
    else
    {
        uint next = id - _SplatPageSize;
        UNITY_BRANCH if (next < _SplatPageSize)
            record = _SplatPage1[next];
        else
            record = _SplatPage2[next - _SplatPageSize];
    }
    return record;
    #else
    return _SplatData[id];
    #endif
}
StructuredBuffer<uint> _SplatOrder;
float _SplatBackdropStartSq;
#if defined(SPLATXR_PACKED)
float _SplatFilterReferenceHeight;
#if defined(SPLATXR_BASE_PROJECTION) && defined(SPLATXR_SPHERE_SHADOW)
#define SPLATXR_SPHERE_ACTIVE
float4 _SplatShadowSphere; // world center, inverse radius
float4 _SplatShadowRay;    // direction of incoming light, strength
float _SplatShadowReach;   // inverse maximum distance
#endif
#if defined(SPLATXR_SPHERE_ACTIVE) || defined(SPLATXR_MANUAL_SPOT)
// Input is the final straight RGB after paint, grading and game lighting.
// Match the scan composite's sRGB decoder. Preserve authored values outside
// the display range and the original multiply on a linear target.
float3 SplatShadowRGB(float3 rgb, float transmission, bool encoded)
{
    float3 shaded = rgb * transmission;
    UNITY_BRANCH if (encoded && transmission > 0.0 && transmission < 1.0)
    {
        // At the linear toe, attenuation already commutes with encoding.
        // On the upper segment the 1.055 factors cancel for all channels.
        float3 upper = step(0.04045, rgb) * step(rgb, 1.0);
        float3 offset = saturate(rgb) + 0.055;
        float3 code = offset * pow(saturate(transmission), 1.0 / 2.4) - 0.055;
        float3 crossed = upper * (1.0 - step(0.04045, code));
        UNITY_BRANCH if (any(crossed > 0.5))
        {
            float3 toe = (12.92 * transmission) * pow(offset / 1.055, 2.4);
            code = lerp(code, toe, crossed);
        }
        shaded = lerp(shaded, code, upper);
    }
    return shaded;
}
#endif

#if defined(SPLATXR_SPHERE_ACTIVE)
float SplatShadowFactor(float3 center)
{
    // At each original or proxy center, project the sphere along a
    // directional light ray. Fade the rim and both ends of the volume.
    float3 delta = center - _SplatShadowSphere.xyz;
    float depth = dot(delta, _SplatShadowRay.xyz);
    float3 offset = (delta - depth * _SplatShadowRay.xyz) * _SplatShadowSphere.w;
    float shade = saturate(2.0 * (1.0 - dot(offset, offset)));
    shade *= saturate(depth * _SplatShadowSphere.w);
    shade *= saturate(4.0 - 4.0 * depth * _SplatShadowReach);
    return 1.0 - _SplatShadowRay.w * shade * shade * (3.0 - 2.0 * shade);
}
#endif
#endif
#if defined(SPLATXR_DENSE_PROXIES) || (defined(SPLATXR_PACKED) && defined(SPLATXR_DIRECTIONAL))
uint _SplatOriginalCount;
#endif
float4x4 _SplatLocalToWorld;
#endif

struct appdata
{
    float4 vertex : POSITION;
#if defined(SPLATXR_BUFFERED)
    uint instanceID : SV_InstanceID;
#else
    float3 centerPos : TEXCOORD1;
    float3 color : TEXCOORD2;
    float opacity : TEXCOORD3;
    float3 cov0_3 : TEXCOORD5;
    float3 cov3_6 : TEXCOORD6;
    UNITY_VERTEX_INPUT_INSTANCE_ID
#endif
};

#if defined(SPLATXR_SCAN_FOCUS) && defined(SPLATXR_BASE_PROJECTION) && defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED)
#define SPLATXR_FOCUSED
float4 _SplatScanRaster;

// Keep the full-resolution part of an ellipse crossing the central area.
// Bend a single quad with a moving diagonal, reusing its four vertices,
// one instance, original blend order and per-eye projected footprint.
void FitScanDiagonal(float2 rawCorner, float trim, float2 origin, float2 projected,
             float2 axisA, float2 axisB, float2 scanCenter, float2 slope,
             float2 drop, inout float2 warped, inout float2 uvScaled)
{
    float2 center = abs(origin);
    float gap = center.x - center.y;
    float2 pick = gap >= 0.0 ? float2(1,0) : float2(0,1);
    float z = max(center.x, center.y);
    float2 reach2 = (axisA*axisA + axisB*axisB) * (trim*trim);

    // Decline footprints wholly outside or inside the transition without
    // computing the two square roots. The latter already have unit slope.
    float2 qOuter = max(0.0, center-164.0);
    float qInner = 12.0+2.0*(160.0-z);
    UNITY_BRANCH if (any(reach2 < qOuter*qOuter) ||
        (z <= 160.0 && dot(pick,reach2) <= qInner*qInner)) return;

    float2 reach = sqrt(reach2);
    float2 nearPair = center-reach;
    float blend = 1.0-smoothstep(160.0,164.0,max(nearPair.x,nearPair.y));
    float r = dot(pick,reach);
    float b = saturate((z-160.0 + 0.5*max(0.0,r-12.0))*(1.0/32.0));
    // The tangent to the transition at 160 + 32*b meets the native
    // projection at 160 + 16*b. Both sides match on the shared edge.
    float cut = 160.0 + 16.0*b;
    float hinge = b*smoothstep(4.0,8.0,r)*smoothstep(0.0,8.0,abs(gap));
    UNITY_BRANCH if (blend <= 0.0 || b <= 0.0) return;
    UNITY_BRANCH if (hinge <= 0.0 || r <= abs(z-cut))
    {
        warped = lerp(warped, origin + projected, blend);
        return;
    }

    float side = dot(pick,origin) >= 0.0 ? 1.0 : -1.0;
    float invR = rcp(r);
    float2 n = float2(dot(pick,axisA),dot(pick,axisB))*(trim*invR);
    float d = side*(cut-z)*invR;
    // Two tangent triangles around the trimmed disc in kernel space.
    // The shared edge spans (-1,+1) and (+1,-1) of the original quad.
    float tipSign = 0.5*(rawCorner.x+rawCorner.y);
    float edgeSign = 0.5*(rawCorner.y-rawCorner.x);
    float q = tipSign == 0.0 ? d : tipSign*sqrt(2.0+2.0*d*d)-d;
    float2 uv = trim*(q*n+(edgeSign*1.41421356237)*float2(-n.y,n.x));
    float2 delta = uv.x*axisA + uv.y*axisB;
    float2 p = origin + delta;
    float outside = max(0.0,side*dot(pick,p)-cut);
    float2 piece = p - pick*(side*drop*hinge*outside);
    warped = lerp(scanCenter + slope*delta,piece,blend);
    uvScaled = 2.82842712474619*uv;
}
#endif

struct v2f
{
    float4 vertex : SV_POSITION;
    float4 colorOpacity : TEXCOORD0;
    float2 vpositionScaled : TEXCOORD1;
#if defined(SPLATXR_GROW)
    nointerpolation float glow : TEXCOORD3;
#endif
#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_DENSE_PROXIES)
    nointerpolation float coverage : TEXCOORD2;
#endif
    UNITY_VERTEX_OUTPUT_STEREO
};

float3 applyASC_CDL(float3 color, float3 slope, float3 offset, float3 power)
{
    color = saturate(color);

    float3 result = max(color * slope + offset, 0.0001);


    result = pow(result, power);

    return saturate(result);
}


float _ScaleFactor;
#if defined(SPLATXR_RADIAL_REVEAL) || defined(SPLATXR_DISINTEGRATE) || defined(SPLATXR_GROW) || defined(SPLATXR_DIGITAL_RAIN) || defined(SPLATXR_PULSE)
    #define SPLATXR_EFFECT
float _EffectActive;
float _EffectTime;
#endif
#if defined(SPLATXR_GROW)
float _GrowHeight;
float _GlowIntensity;
fixed4 _GlowColor;
#endif

fixed4 _ColorTint;
float _Brightness;
float _Contrast;
float _Saturation;
float _Temperature;
float _Transparency;

float4 _ASC_CDL_Slope;
float4 _ASC_CDL_Offset;
float4 _ASC_CDL_Power;
float _ASC_CDL_Enable;
#if defined(SPLATXR_BUFFERED)
uint _SplatOrderCount;
uint _SplatBatchSize;
#if defined(SPLATXR_BASE_PROJECTION) && defined(SPLATXR_PACKED)
float _SplatCorrectShape;
float _SplatEncodedScan;
#if defined(SPLATXR_DENSE_PROXIES) && defined(SPLATXR_TRIM)
#define SPLATXR_BLEND_LOD
float4 _SplatProxyFade0;
float4 _SplatProxyFade1;
float4 _SplatProxyFade2;
float4 _SplatProxyFade3;
float4 _SplatProxyFade4;
float ProxyFade(uint id, float4 values)
{
    // The sign of the range length selects conservative coverage
    // compensation. No index or contribution length is truncated.
    uint4 group = (uint4)abs(values);
    // Each new group contains four times as many proxies. Zero disables a slot.
    float w = (float)group.w * 0.25;
    return (id - group.x < (group.z >> 2u)) ? (values.z < 0.0 ? w - 1.0 : 1.0 - w) :
           (id - group.y < group.z) ? w : 1.0;
}
// Negative order words are reserved for tagged, single-scan transitions.
// Phase weights advance only on submitted frames. The z component remains
// zero so the legacy five-proxy path is inactive for the rest of the list.
float CascadedOpacity(uint word, float opacity)
{
    uint flags = word >> 24u;
    uint cohort = flags & 3u;
    float w = cohort == 1u ? _SplatProxyFade0.x :
        cohort == 2u ? _SplatProxyFade0.y : _SplatProxyFade0.w;
    w = (flags & 4u) != 0u ? 1.0 - w : w;
    float oldWeight = (flags & 8u) != 0u ? w : 0.0;
    return opacity * (w + 0.5 * saturate(opacity) * oldWeight * (1.0 - oldWeight));
}
#endif
#endif
#endif

#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED) && defined(SPLATXR_DIRECTIONAL)
#define SPLATXR_DIRECTIONAL_ACTIVE
// SXRH stores real SH in channel-major order. Each palette block has
// 15 biased signed bytes and one shared exponent in the last byte.
StructuredBuffer<uint4> _SplatRayData;
uint _SplatRayOffset;
float4x4 _SplatRayBasis;

float4 SplatRayUnpack(uint p)
{
    uint4 b = (uint4(p, p, p, p) >> uint4(0, 8, 16, 24)) & 255u;
    return (float4)b - 128.0;
}

float SplatRayChannel(uint4 c, float4 f0, float4 f1, float4 f2, float4 f3)
{
    float scale = asfloat((c.w >> 24) << 23);
    return scale * (dot(SplatRayUnpack(c.x), f0) + dot(SplatRayUnpack(c.y), f1)
         + dot(SplatRayUnpack(c.z), f2) + dot(SplatRayUnpack(c.w), f3));
}

float3 SplatRayColor(uint id, float3 world)
{
    float3 d = mul((float3x3)_SplatRayBasis, world - _WorldSpaceCameraPos);
    d *= rsqrt(max(dot(d, d), 1.0e-16));
    float x = d.x, y = d.y, z = d.z;
    float xx = x*x, yy = y*y, zz = z*z;
    float4 a = float4(-0.488602512*y, 0.488602512*z, -0.488602512*x, 1.092548431*x*y);
    float4 b = float4(-1.092548431*y*z, 0.315391565*(2*zz-xx-yy), -1.092548431*x*z, 0.546274215*(xx-yy));
    float4 c = float4(-0.59004359*y*(3*xx-yy), 2.89061144*x*y*z, -0.45704580*y*(4*zz-xx-yy), 0.37317633*z*(2*zz-3*xx-3*yy));
    float4 f = float4(-0.45704580*x*(4*zz-xx-yy), 1.44530572*z*(xx-yy), -0.59004359*x*(xx-3*yy), 0.0);

    uint4 pair = _SplatRayData[id >> 1];
    uint2 entry = (id & 1u) != 0u ? pair.zw : pair.xy;
    uint start = _SplatRayOffset + 3u * (entry.y >> 16);
    float3 baseRGB = f16tof32(uint3(entry.x, entry.x >> 16, entry.y));
    float3 delta = float3(SplatRayChannel(_SplatRayData[start], a, b, c, f),
        SplatRayChannel(_SplatRayData[start+1], a, b, c, f),
        SplatRayChannel(_SplatRayData[start+2], a, b, c, f));
    return max(0.0, baseRGB + delta);
}
#endif

#if defined(SPLATXR_BASE_PROJECTION) && defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED)
#if defined(SPLATXR_FIELD_FLOW) || defined(SPLATXR_FIELD_CELLS) || defined(SPLATXR_FIELD_ORBIT) || defined(SPLATXR_FIELD_BURST) || defined(SPLATXR_FIELD_MECHANICS) || defined(SPLATXR_FIELD_NATURE) || defined(SPLATXR_FIELD_OPTICS) || defined(SPLATXR_FIELD_STAGE) || defined(SPLATXR_FIELD_SCULPTURE) || defined(SPLATXR_FIELD_RESONANCE) || defined(SPLATXR_FIELD_STUDIO) || defined(SPLATXR_FIELD_CANVAS) || defined(SPLATXR_FIELD_KINETIC) || defined(SPLATXR_FIELD_EARTH) || defined(SPLATXR_FIELD_SPACE) || defined(SPLATXR_FIELD_SWARM) || defined(SPLATXR_FIELD_BAND) || defined(SPLATXR_FIELD_ILLUSION) || defined(SPLATXR_FIELD_CITY) || defined(SPLATXR_FIELD_PHYSICS)
#define SPLATXR_FIELD_ACTIVE
// These variants include both radial contacts. Unused slots have zero gain.
#define SPLATXR_GAME_DUAL_PULSE
#include "SplatXRField.cginc"
#endif
#endif

#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED) && (defined(SPLATXR_GAME_COLOR) || defined(SPLATXR_GAME_PULSE) || defined(SPLATXR_GAME_TWIST) || defined(SPLATXR_GAME_DUAL_PULSE))
#define SPLATXR_GAME_COLOR_ACTIVE
#if defined(SPLATXR_BASE_PROJECTION) && (defined(SPLATXR_GAME_PULSE) || defined(SPLATXR_GAME_TWIST) || defined(SPLATXR_GAME_DUAL_PULSE))
#define SPLATXR_LOCAL_PULSE
float4 _SplatLocalPulse; // Local center after material scale, inverse radius squared
float _SplatLocalGain;
#if defined(SPLATXR_GAME_DUAL_PULSE)
float4 _SplatSecondPulse;
float _SplatSecondGain;
#endif
#endif
float4 _SplatGameTint;    // Zero-luminance direction, mix
float4 _SplatGameSphere;  // World point, inverse radius squared or zero
float4 _SplatWaveTint;    // Linear color and gain. Zero gain skips wave math.
float4 _SplatWaveCenter;  // Rest-space origin or plane point, radius
float4 _SplatWaveShape;   // Plane normal or vertical falloff, signed inverse half-width
#if defined(SPLATXR_LOCAL_PULSE) && !defined(SPLATXR_GAME_TWIST)
#define SPLATXR_HIT_COLOR
float4 _SplatHitTint;
#if defined(SPLATXR_GAME_DUAL_PULSE)
float4 _SplatSecondTint;
#endif
#endif
#if defined(SPLATXR_LOCAL_PULSE) && defined(SPLATXR_GAME_TWIST)
float4 _SplatTwistAxis; // Unit vector in the same model space as the pulse.
float3 TwistProjectRow(float3 row, float3 axis, float2 turn, float3 tangent, float3 gradient)
{
    // Apply the transpose rotation, followed by its radial angle derivative.
    float3 z = row - turn.x * cross(axis, row)
        + turn.y * (axis * dot(axis, row) - row);
    return z + dot(z, tangent) * gradient;
}
#endif
// Keep the full signal path and the field-only path on the same transfer
// curve, including negative and over-range material values.
float3 SplatInkInput(float3 rgb, out float guard, out float y)
{
    float3 linearRGB = rgb;
    #if defined(SPLATXR_BASE_PROJECTION)
    // Keep the selected blend space through both silence and attacks.
    if (_SplatEncodedScan > 0.5) linearRGB = GammaToLinearSpace(rgb);
    #endif
    // Fade out on over-range SH and authored glow. Never clamp the scan.
    float hi = max(linearRGB.r, max(linearRGB.g, linearRGB.b));
    float lo = min(linearRGB.r, min(linearRGB.g, linearRGB.b));
    guard = saturate(1.0 + 8.0 * min(lo, 1.0 - hi));
    y = dot(linearRGB, float3(0.2126, 0.7152, 0.0722));
    return linearRGB;
}

float3 SplatInkResult(float3 rgb, float3 linearRGB, float3 change)
{
    #if defined(SPLATXR_BASE_PROJECTION)
    // Subtract the same approximate transfer function at rest. Points
    // outside the sphere retain the exact input even on the scan path.
    if (_SplatEncodedScan > 0.5)
        change = LinearToGammaSpace(linearRGB + change) - LinearToGammaSpace(linearRGB);
    #endif
    return rgb + change;
}

#if defined(SPLATXR_FIELD_ACTIVE)
float3 SplatGameColor(float3 rgb, float3 world, float3 rest, float4 accent, SplatField field)
#elif defined(SPLATXR_HIT_COLOR)
float3 SplatGameColor(float3 rgb, float3 world, float3 rest, float4 accent)
#else
float3 SplatGameColor(float3 rgb, float3 world, float3 rest)
#endif
{
    float3 delta = world - _SplatGameSphere.xyz;
    float falloff = saturate(1.0 - dot(delta, delta) * _SplatGameSphere.w);
    float amount = _SplatGameTint.w * falloff * falloff;
    float guard, y;
    float3 linearRGB = SplatInkInput(rgb, guard, y);
    amount *= guard;
    float3 target = y + saturate(min(y, 1.0 - y)) * _SplatGameTint.xyz;
    float3 change = (target - linearRGB) * amount;
#if defined(SPLATXR_FIELD_ACTIVE)
    change += FieldColor(linearRGB + change, y, guard, field.ink);
#endif
#if defined(SPLATXR_HIT_COLOR)
    // The local accent takes priority over the shared music tint.
    // Blend in linear space once and leave the original alpha untouched.
    float3 localChange = (y - linearRGB) * accent.w + saturate(min(y, 1.0 - y)) * accent.xyz;
    change = change * (1.0 - accent.w) + localChange * guard;
#endif
    UNITY_BRANCH if (_SplatWaveTint.w > 0.0)
    {
        // Evaluate the band's smooth support on the same unanimated record
        // in both eyes. No screen coordinates, order index or shader clock.
        float3 v = rest - _SplatWaveCenter.xyz;
        float axial = dot(v, _SplatWaveShape.xyz);
        float d = axial;
        float vertical = 1.0;
        UNITY_BRANCH if (_SplatWaveShape.w > 0.0)
        {
            if (_SplatWaveShape.y > 0.0) v.y = 0.0;
            d = length(v) - _SplatWaveCenter.w;
            vertical = saturate(1.0 - axial * axial);
        }
        float u = d * _SplatWaveShape.w;
        float mask = saturate(1.0 - u * u) * vertical;
        float strength = mask * mask * _SplatWaveTint.w * guard;
        // Leave headroom for texture at the peak and retain the original
        // contrast on dark surfaces. Do not change alpha or input records.
        float3 base = linearRGB + change;
        float3 light = _SplatWaveTint.xyz;
        float3 lift = (1.0 - base) * light * (0.32 + 0.56 * saturate(y));
        change += strength * (lift - 0.42 * base * (1.0 - light));
    }
    #if defined(SPLATXR_FIELD_ACTIVE)
    change = FieldFinish(linearRGB, guard, change, field);
    #endif
    return SplatInkResult(rgb, linearRGB, change);
}
#endif

#include "PassageFlow.cginc"

float3 gradeColor(float3 color, float3 effectData)
{
#if defined(SPLATXR_EFFECT)
    if (_ASC_CDL_Enable >= 0.5)
#else
    if (_ASC_CDL_Enable > 0.5)
#endif
    {
        color = applyASC_CDL(color, _ASC_CDL_Slope.rgb, _ASC_CDL_Offset.rgb, _ASC_CDL_Power.rgb);
    }
    #if defined(SPLATXR_BASE_PROJECTION) && defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED)
    // Only the isolated scan target uses display-referred colors. Authored
    // material adjustments and effect shaders keep the linear path.
    if (_SplatEncodedScan > 0.5) return color;
    #endif
    color = GammaToLinearSpace(color);

    color *= _ColorTint.rgb;
#if defined(SPLATXR_GROW)
    color += effectData;
#elif defined(SPLATXR_DIGITAL_RAIN)
    if (_EffectActive > 0.5)
        color = rainColorAt(color, effectData.x, effectData.y, effectData.z, _Time.y);
#endif

    float3 temperatureShift = lerp(float3(1.0, 1.0, 1.0),
                                   _Temperature > 0 ? float3(1.0, 0.9, 0.8) : float3(0.8, 0.9, 1.0),
                                   abs(_Temperature));
    color *= temperatureShift;

    float luminance = dot(color, float3(0.299, 0.587, 0.114));
    color = lerp(luminance.xxx, color, _Saturation);

    return ((color - 0.5) * _Contrast + 0.5) * _Brightness;
}

v2f vert (appdata v)
{
    UNITY_SETUP_INSTANCE_ID(v);
#if defined(SPLATXR_BUFFERED)
    // Single-pass instancing packs the eye into SV_InstanceID. Multiview
    // supplies a separate view ID, so both eyes use the same raw index.
    #if defined(UNITY_STEREO_INSTANCING_ENABLED)
        uint orderIndex = unity_InstanceID;
    #else
        uint orderIndex = v.instanceID;
    #endif
    // A mesh instance contains a contiguous span of the global order. The
    // last instance can be partial. Do not fetch an ID for an unused slot.
    orderIndex = orderIndex * _SplatBatchSize + (uint)v.vertex.z;
    UNITY_BRANCH if (orderIndex >= _SplatOrderCount)
    {
        v2f skip = (v2f)0;
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(skip);
        skip.vertex = float4(0.0, 0.0, 2.0, 1.0);
        return skip;
    }
    // Decode before any buffer lookup, including a late vertex fallback.
    // Positive indices may use more than 24 bits on ordinary scenes.
    uint orderWord = _SplatOrder[orderIndex];
    uint splatIndex = (int)orderWord < 0 ? orderWord & 0x00ffffffu : orderWord;
    SplatData splat = loadSplat(splatIndex);
    #if defined(SPLATXR_PACKED)
    float3 centerPos = asfloat(splat.centerRG.xyz);
    float opacity = f16tof32(splat.blueOpacityL.x >> 16);
    float3 color = f16tof32(uint3(splat.centerRG.w, splat.centerRG.w >> 16, splat.blueOpacityL.x));
    #else
    float3 centerPos = splat.centerOpacity.xyz;
    float opacity = splat.centerOpacity.w;
    float3 color = splat.color.xyz;
    float3 covA = splat.covA.xyz;
    float3 covB = splat.covB.xyz;
    #endif
    float4x4 localToWorld = _SplatLocalToWorld;
#else
    float3 centerPos = v.centerPos;
    float opacity = v.opacity;
    float3 color = v.color;
    float3 covA = v.cov0_3;
    float3 covB = v.cov3_6;
    float4x4 localToWorld = UNITY_MATRIX_M;
#endif
    const float4 culledVertex = float4(0.0, 0.0, 2.0, 1.0);

    v2f o;
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.vertex = culledVertex;
    o.vpositionScaled = sqrt(8.0) * v.vertex.xy;
#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_DENSE_PROXIES)
    // Proxies follow the originals in the data buffer. Use the unfaded alpha
    // so the shape stays fixed through material fades and animation.
    float density = splatIndex >= _SplatOriginalCount ? saturate((opacity - 0.70) * 4.0) : 0.0;
    o.coverage = 1.0 + 2.0 * density;
#endif
    float3 effectData = 0.0;
#if defined(SPLATXR_RADIAL_REVEAL) || defined(SPLATXR_DISINTEGRATE) || defined(SPLATXR_DIGITAL_RAIN)
    float4 worldCenter = mul(localToWorld, float4(centerPos * _ScaleFactor, 1.0));
#endif
#if defined(SPLATXR_RADIAL_REVEAL)
    // The effect only shrinks a splat around its fixed world center. The
    // normal full-size visibility bounds and depth order remain valid.
    float2 growth = float2(1.0, 1.0);
    if (_EffectActive > 0.5)
        growth = radialGrow(worldCenter.xyz, _EffectTime, float3(0.0, 0.0, 0.0));
    opacity *= growth.y;
#elif defined(SPLATXR_DISINTEGRATE)
    // A nonzero time freezes the displaced pose when the effect is paused.
    if (_EffectActive > 0.5 || _EffectTime > 0.0)
    {
        float4 result = disintegrate(worldCenter.xyz, _EffectTime, 0.5);
        worldCenter.xyz = result.xyz;
        opacity *= result.w;
    }
#elif defined(SPLATXR_GROW)
    float growScale = 1.0;
    if (_EffectActive > 0.5)
    {
        float3 height = _GrowHeight.xxx;
        GrowResult result = growEffect(centerPos * _ScaleFactor, _EffectTime, -height, height,
                                       _GlowIntensity, _GlowColor.rgb);
        growScale = result.scaleFactor;
        opacity *= result.opacity;
        effectData = result.glowColor;
    }
    o.glow = length(effectData) * 0.5;
#elif defined(SPLATXR_PULSE)
    // The local displacement follows _ScaleFactor, exactly as in the mesh path.
    // An inactive material has no pulse even if it retains its previous time.
    float3 pulsePosition = centerPos * _ScaleFactor;
    float pulseScale = 1.0;
    if (_EffectActive > 0.5)
    {
        PulseResult result = pulseEffect(pulsePosition, _EffectTime, float3(0, 0, 0), _InflationIntensity);
        pulsePosition = result.newPosition;
        pulseScale = result.scaleFactor;
        opacity *= result.opacity;
    }
#elif defined(SPLATXR_DIGITAL_RAIN)
    float rainScale = 1.0;
    float3 rainDir = rainDirection();
    if (_EffectActive > 0.5)
    {
        RainResult rain = splatRain(worldCenter.xyz, _EffectTime, rainDir);
        worldCenter.xyz = rain.position;
        rainScale = rain.scale;
        opacity *= rain.opacity;
        effectData = float3(rain.fall, rain.construct, rain.seed);
    }
#endif
    o.colorOpacity = float4(0.0, 0.0, 0.0, opacity * _Transparency);

#if defined(SPLATXR_GROW)
    if (o.colorOpacity.a < 1.0 / 255.0 && o.glow < 1.0 / 255.0)
#else
    if (o.colorOpacity.a < 1.0 / 255.0)
#endif
    {
        return o;
    }

#if defined(SPLATXR_FIELD_ACTIVE)
    float3 localCenter = centerPos * _ScaleFactor;
    float3x3 L = unpackCholesky(splat.blueOpacityL.yzw);
    SplatField field = (SplatField)0;
#if defined(SPLATXR_FIELD_FLOW)
    PassagePose passage = (PassagePose)0;
    UNITY_BRANCH if (PassageOn())
    {
        passage = PassageBound(localCenter, L);
        field.offset = passage.delta;
    }
    else
#endif
        field = EvaluateField(localCenter, FieldExtent(L, _ScaleFactor));
    float4 pigment = ResolvePaint(orderIndex, localCenter, color, field, L);
    // Both eyes and all vertices share the same two optional hit slots.
    // Avoid radial influence, shape and tint math when only the field is bound.
    float3 radial = 0, radialB = 0;
    float w = 0, wB = 0, stretch = 0, stretchB = 0, gainAB = 0;
    float3 offset = 0;
    bool useHits = _SplatLocalGain != 0.0 || _SplatSecondGain != 0.0 ||
        _SplatHitTint.w > 0.0 || _SplatSecondTint.w > 0.0;
    #if defined(SPLATXR_FIELD_FLOW)
    if (PassageOn()) useHits = false;
    #endif
    UNITY_BRANCH if (useHits)
    {
        radial = localCenter - _SplatLocalPulse.xyz;
        w = saturate(1.0 - dot(radial, radial) * _SplatLocalPulse.w);
        stretch = _SplatLocalGain * w * (1.0 - field.quiet);
        radialB = localCenter - _SplatSecondPulse.xyz;
        wB = saturate(1.0 - dot(radialB, radialB) * _SplatSecondPulse.w);
        stretchB = _SplatSecondGain * wB * (1.0 - field.quiet);
        offset = (stretch * w) * radial + (stretchB * wB) * radialB;
        if (_SplatQuietZone.w > 0.0)
        {
            float available = max(0.0, field.clearance / _SplatFieldEye.w - length(field.offset));
            float cap = min(1.0, available * rsqrt(dot(offset, offset) + 1e-14));
            offset *= cap;
            stretch *= cap;
            stretchB *= cap;
        }
        gainAB = stretch * w + stretchB * wB;
    }
    // Each displacement starts in the rest pose. Add both hit derivatives
    // to the field basis before bounding the final shape in world metres.
    float3 moved = localCenter + (offset + field.offset);
    UNITY_BRANCH if (field.ratio != 0.0 || stretch != 0.0 || stretchB != 0.0)
    {
        float3x3 jacobian = float3x3(1, 0, 0, 0, 1, 0, 0, 0, 1);
        if (field.ratio != 0.0) jacobian = FieldBasis(field);
        UNITY_BRANCH if (useHits)
        {
            float3 gradient = (-4.0 * stretch * _SplatLocalPulse.w) * radial;
            float3 gradientB = (-4.0 * stretchB * _SplatSecondPulse.w) * radialB;
            jacobian += float3x3(gainAB, 0, 0, 0, gainAB, 0, 0, 0, gainAB);
            jacobian += float3x3(radial.x * gradient, radial.y * gradient, radial.z * gradient);
            jacobian += float3x3(radialB.x * gradientB, radialB.y * gradientB, radialB.z * gradientB);
        }
        L = FieldFootprint(L, jacobian, moved);
    }
    float4 worldCenter = mul(localToWorld, float4(moved, 1.0));
#elif defined(SPLATXR_LOCAL_PULSE)
    float3 localCenter = centerPos * _ScaleFactor;
    float3 radial = localCenter - _SplatLocalPulse.xyz;
    float w = saturate(1.0 - dot(radial, radial) * _SplatLocalPulse.w);
#if defined(SPLATXR_GAME_TWIST)
    // The signed angle is twice atan(t). Its radius falloff leaves both
    // position and covariance unchanged at the support boundary.
    float3 axisTwist = _SplatTwistAxis.xyz;
    float tw_u = _SplatLocalGain * w;
    float tw_t = (0.5 * tw_u) * w;
    float tw_inv = rcp(1.0 + tw_t * tw_t);
    float tw_sn = 2.0 * tw_t * tw_inv;
    float2 turnTwist = float2(tw_sn, tw_t * tw_sn);
    float3 tangentTwist = cross(axisTwist, radial);
    float3 twistedCenter = localCenter + tw_sn * tangentTwist
        + turnTwist.y * cross(axisTwist, tangentTwist);
    float3 twistGradient = (-4.0 * tw_u * tw_inv * _SplatLocalPulse.w) * radial;
    float4 worldCenter = mul(localToWorld, float4(twistedCenter, 1.0));
#else
    float stretch = _SplatLocalGain * w;
    float expansion = stretch * w;
#if defined(SPLATXR_GAME_DUAL_PULSE)
    // Evaluate both hits at rest. Sequential displacements would move
    // the second support and make the result depend on submission order.
    float3 radialB = localCenter - _SplatSecondPulse.xyz;
    float wB = saturate(1.0 - dot(radialB, radialB) * _SplatSecondPulse.w);
    float stretchB = _SplatSecondGain * wB;
    float expansionB = stretchB * wB;
    float3 offset = expansion * radial + expansionB * radialB;
    float4 worldCenter = mul(localToWorld, float4(localCenter + offset, 1.0));
#else
    float4 worldCenter = mul(localToWorld, float4(localCenter + expansion * radial, 1.0));
#endif
#endif
#elif defined(SPLATXR_PULSE)
    float4 worldCenter = mul(localToWorld, float4(pulsePosition, 1.0));
#elif !defined(SPLATXR_RADIAL_REVEAL) && !defined(SPLATXR_DISINTEGRATE) && !defined(SPLATXR_DIGITAL_RAIN)
    float4 worldCenter = mul(localToWorld, float4(centerPos * _ScaleFactor, 1.0));
#endif
    float4 viewCenter = mul(UNITY_MATRIX_V, worldCenter);
    float4 clipCenter = mul(UNITY_MATRIX_P, viewCenter);

    float clip = 1.2 * clipCenter.w;
#if defined(SPLATXR_BUFFERED)
    // CPU culling includes the radius. Large splats with a center just
    // outside the viewport can still contribute at the edges.
    if (clipCenter.w <= 0.0 || clipCenter.z < -clip)
#else
    if (clipCenter.z < -clip ||
        clipCenter.x < -clip ||
        clipCenter.x > clip ||
        clipCenter.y < -clip ||
        clipCenter.y > clip)
#endif
    {
        return o;
    }

    // Using the same focal length in the Jacobian and the inverse projection
    // preserves the geometric footprint. A larger reference height reduces
    // the angular extent of the fixed pixel filter and the axis cap.
    #if defined(SPLATXR_FOCUSED)
    float filterHeight = _SplatScanRaster.y;
    #else
    float filterHeight = _ScreenParams.y;
    #endif
#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED)
    filterHeight = max(filterHeight, _SplatFilterReferenceHeight);
#endif
    float focal = 0.5 * filterHeight * unity_CameraProjection._m11;

    float3x3 MV = mul((float3x3)UNITY_MATRIX_V, (float3x3)localToWorld);
    float invZ = 1.0 / viewCenter.z;
    float s = invZ * invZ;
    float3 J0 = float3(focal * invZ, 0, -(focal * viewCenter.x) * s);
    float3 J1 = float3(0, focal * invZ, -(focal * viewCenter.y) * s);
    float3 T0 = mul(J0, MV);
    float3 T1 = mul(J1, MV);
#if defined(SPLATXR_LOCAL_PULSE) && !defined(SPLATXR_FIELD_ACTIVE)
    // Chain the local deformation Jacobian into both projection rows.
    // Works on thin and singular Gaussians without inverting covariance.
#if defined(SPLATXR_GAME_TWIST)
    T0 = TwistProjectRow(T0, axisTwist, turnTwist, tangentTwist, twistGradient);
    T1 = TwistProjectRow(T1, axisTwist, turnTwist, tangentTwist, twistGradient);
#else
    float3 gradient = (-4.0 * stretch * _SplatLocalPulse.w) * radial;
#if defined(SPLATXR_GAME_DUAL_PULSE)
    // One identity term and the sum of the two displacement derivatives.
    float3 gradientB = (-4.0 * stretchB * _SplatSecondPulse.w) * radialB;
    float scaleAB = 1.0 + (expansion + expansionB);
    T0 = scaleAB * T0 + (dot(T0, radial) * gradient + dot(T0, radialB) * gradientB);
    T1 = scaleAB * T1 + (dot(T1, radial) * gradient + dot(T1, radialB) * gradientB);
#else
    T0 = (1.0 + expansion) * T0 + dot(T0, radial) * gradient;
    T1 = (1.0 + expansion) * T1 + dot(T1, radial) * gradient;
#endif
#endif
#endif

#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED)
    // Project the factor directly: T (L L^T) T^T = (T L) (T L)^T.
    #if !defined(SPLATXR_FIELD_ACTIVE)
    float3x3 L = unpackCholesky(splat.blueOpacityL.yzw);
    #endif
    T0 = mul(T0, L);
    T1 = mul(T1, L);
    float3 VrkT0 = T0;
    float3 VrkT1 = T1;
#else
    float3x3 Vrk = float3x3(
        covA.x, covA.y, covA.z,
        covA.y, covB.x, covB.y,
        covA.z, covB.y, covB.z
    );
    float3 VrkT0 = mul(Vrk, T0);
    float3 VrkT1 = mul(Vrk, T1);
#endif

    float scale2 = _ScaleFactor * _ScaleFactor;
#if defined(SPLATXR_RADIAL_REVEAL)
    scale2 = scale2 * growth.x * growth.x;
#elif defined(SPLATXR_GROW)
    scale2 = scale2 * growScale * growScale;
#elif defined(SPLATXR_PULSE)
    scale2 = scale2 * pulseScale * pulseScale;
#elif defined(SPLATXR_DIGITAL_RAIN)
    scale2 = scale2 * rainScale * rainScale;
#endif
    float a = dot(T0, VrkT0) * scale2 + 0.3;
    float b = dot(T0, VrkT1) * scale2;
    float d = dot(T1, VrkT1) * scale2 + 0.3;

#if defined(SPLATXR_DIGITAL_RAIN)
    // The streak is in world units. Object scale affects only the base splat.
    if (_EffectActive > 0.5 && effectData.y <= 0.0)
    {
        float streak = _StreakLength * (1.0 - smoothstep(0.85, 1.0, effectData.x));
        float3x3 V3 = (float3x3)UNITY_MATRIX_V;
        float up0 = dot(mul(J0, V3), rainDir) * streak;
        float up1 = dot(mul(J1, V3), rainDir) * streak;
        a += up0 * up0;
        b += up0 * up1;
        d += up1 * up1;
    }
#endif

    float traceOver2 = 0.5 * (a + d);
    float eigenValue1, eigenValue2;
    float2 eigenVector1;
#if defined(SPLATXR_BASE_PROJECTION) && defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED)
    if (_SplatCorrectShape > 0.5)
    {
        // The 0.3 pixel variance added to both axes is already a lower bound.
        // A separate floor on the eigenvalue gap distorts circular footprints.
        float delta = 0.5 * (a - d);
        float gap2 = delta * delta + b * b;
        float gap = sqrt(gap2);
        eigenValue1 = traceOver2 + gap;
        eigenValue2 = max(0.3, traceOver2 - gap);

        // Choose the longer column of C - lambda_min I to avoid cancellation
        // near the coordinate axes. A circle has no preferred direction.
        float2 axis = delta >= 0.0 ? float2(gap + delta, b) : float2(b, gap - delta);
        eigenVector1 = gap > 1e-10
            ? axis * rsqrt(max(1e-20, dot(axis, axis))) : float2(1.0, 0.0);

        if (gap2 < 0.1)
        {
            // Approximate integrated opacity before trimming and compositing.
            // Retain a small contribution even for previously degenerate discs.
            float priorAreaSquared = max(0.01, traceOver2 * traceOver2 - 0.1);
            o.colorOpacity.a *= sqrt(saturate(priorAreaSquared / (eigenValue1 * eigenValue2)));
            if (o.colorOpacity.a < 1.0 / 255.0) return o;
        }
    }
    else
#endif
    {
#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED)
        eigenVector1 = PackedMajorAxis(a, b, d, traceOver2, eigenValue1, eigenValue2);
        if (eigenValue2 <= 0.0) return o;
#else
        float D = a * d - b * b;
        float term2 = sqrt(max(0.1, traceOver2 * traceOver2 - D));
        eigenValue1 = traceOver2 + term2;
        eigenValue2 = traceOver2 - term2;
        if (eigenValue2 <= 0.0) return o;

        float2 axis = float2(b, eigenValue1 - a);
        // A near-diagonal ellipse can have a nonzero b whose square rounds
        // to zero near a motion turnaround. Never normalize that vanishing
        // vector. Use the same horizontal axis as the exactly diagonal case.
        float length2 = dot(axis, axis);
        eigenVector1 = length2 > 1e-20 ? axis * rsqrt(max(length2, 1e-20)) : float2(1.0, 0.0);
#endif
    }
    float2 eigenVector2 = float2(eigenVector1.y, -eigenVector1.x);

#if defined(SPLATXR_BASE_PROJECTION) && defined(SPLATXR_BUFFERED) && defined(SPLATXR_PACKED) && defined(SPLATXR_FILTER_THIN)
    // Keep the original axis direction. Broaden the thinnest projections and
    // shorten the other axis without swapping them. Before trimming, capping
    // and compositing, integrated opacity scales as alpha * sqrt(lambda1 * lambda2).
    const float minVariance = 0.18;
    if (eigenValue2 < minVariance)
    {
        float ratio = eigenValue2 / minVariance;
        float shrink = max(sqrt(ratio), minVariance / eigenValue1);
        eigenValue1 *= shrink;
        eigenValue2 = minVariance;
        o.colorOpacity.a *= sqrt(ratio / shrink);
        if (o.colorOpacity.a < 1.0 / 255.0) return o;
    }
#endif

    float sqrt8 = sqrt(8.0);
    float2 basisVector1 = eigenVector1 * min(sqrt8 * sqrt(eigenValue1), 1024.0);
    float2 basisVector2 = eigenVector2 * min(sqrt8 * sqrt(eigenValue2), 1024.0);

    float2 corner = v.vertex.xy;
#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_TRIM)
    // At a normalized axis distance r the alpha is a * exp(-4*r*r).
    // Ordinary trim bounds it at 0.5/255. Scale both coordinates after
    // the axis cap so the retained Gaussian keeps its original shape.
    float edgeAlpha = o.colorOpacity.a;
    #if defined(SPLATXR_DENSE_PROXIES)
        // The extra coverage still applies at the trim boundary during fades.
        edgeAlpha *= o.coverage;
    #endif
    #if defined(SPLATXR_GROW)
        // The glow adds alpha across the full disc even at zero transparency.
        // Leave its support intact and avoid log(0) on a glow-only splat.
        if (o.glow > 0.0) edgeAlpha = 1.0;
    #endif
    float radiusSquared = 0.25 * log(510.0 * edgeAlpha);
    // Optional dense shell in asset coordinates. Both eyes use the same
    // cutoff, even while the viewer moves. Release the extra crop as
    // opacity falls from 0.98 to 0.90 to accommodate material fades.
    float cap = 1.0;
    if (_SplatBackdropStartSq > 0 && dot(centerPos, centerPos) > _SplatBackdropStartSq)
        cap = 1.0 - 0.4 * saturate((o.colorOpacity.a - 0.90) * 12.5);
    #if defined(SPLATXR_GROW)
        if (o.glow > 0.0) cap = 1.0;
    #endif
    corner *= min(cap, sqrt(saturate(radiusSquared + 1e-5)));
    o.vpositionScaled = sqrt8 * corner;
#endif
    float pixelToView = viewCenter.z / focal;
    float2 viewOffset = (corner.x * basisVector1 + corner.y * basisVector2) * pixelToView;
    float4x4 projectionT = transpose(UNITY_MATRIX_P);
    o.vertex = clipCenter
             + projectionT[0] * viewOffset.x
             + projectionT[1] * viewOffset.y;
    #if defined(SPLATXR_FOCUSED)
    // Keep the original kernel in destination pixels. Width and height
    // can differ on a headset even for the same square scan layer.
    float2 nativeScale = (.5 * _SplatScanRaster.xy) / clipCenter.w;
    float2 origin = clipCenter.xy * nativeScale;
    float2 projected = o.vertex.xy * nativeScale - origin;
    float2 drop = (_SplatScanRaster.xy - _SplatScanRaster.zw) / (_SplatScanRaster.xy - 352.0);
    float2 outside = max(abs(origin) - 160.0, 0.0);
    float2 tScan = saturate(outside / 32.0);
    float2 scanCenter = origin - sign(origin) * drop * tScan * (outside - 16.0 * tScan);
    float2 slope = 1.0 - drop * tScan;
    float2 warped = scanCenter + slope * projected;
    float2 axisA = (projectionT[0].xy * basisVector1.x + projectionT[1].xy * basisVector1.y) * (pixelToView * nativeScale);
    float2 axisB = (projectionT[0].xy * basisVector2.x + projectionT[1].xy * basisVector2.y) * (pixelToView * nativeScale);
    FitScanDiagonal(v.vertex.xy, abs(corner.x), origin, projected, axisA, axisB,
        scanCenter, slope, drop, warped, o.vpositionScaled);
    o.vertex.xy = warped * (clipCenter.w * 2.0) / _SplatScanRaster.zw;
    #endif

    float3 lightCenter = worldCenter.xyz;
    #if defined(SPLATXR_FIELD_ACTIVE)
    // Keep shading at the live surface. The shared sort can temporarily
    // change the depth along the ray, especially through a shadow rim.
    lightCenter += mul((float3x3)localToWorld, field.lightDelta);
    #endif
    #if defined(SPLATXR_DIRECTIONAL_ACTIVE)
    UNITY_BRANCH if (splatIndex < _SplatOriginalCount)
        color = SplatRayColor(splatIndex, lightCenter);
    #endif
#if defined(SPLATXR_BLEND_LOD)
    UNITY_BRANCH if ((int)orderWord < 0 || (_SplatProxyFade0.z != 0.0 && splatIndex >= _SplatOriginalCount))
    {
        UNITY_BRANCH if ((int)orderWord < 0)
            o.colorOpacity.a = CascadedOpacity(orderWord, o.colorOpacity.a);
        else
        {
            float fade = ProxyFade(splatIndex, _SplatProxyFade0) *
                         ProxyFade(splatIndex, _SplatProxyFade1) *
                         ProxyFade(splatIndex, _SplatProxyFade2) *
                         ProxyFade(splatIndex, _SplatProxyFade3) *
                         ProxyFade(splatIndex, _SplatProxyFade4);
            // Each proxy occurs in at most one group. Negative weights
            // select parents in groups with gaps. Retain some of their
            // coverage during the transition to limit transparency dips.
            float oldWeight = saturate(-fade);
            fade = abs(fade) + 0.5 * saturate(o.colorOpacity.a) * oldWeight * (1.0 - oldWeight);
            o.colorOpacity.a *= fade;
        }
    }
#endif
    #if defined(SPLATXR_FIELD_ACTIVE)
    color = lerp(color, pigment.rgb, pigment.a);
    #endif
    o.colorOpacity.rgb = gradeColor(color, effectData);
#if defined(SPLATXR_FIELD_FLOW) && defined(SPLATXR_FIELD_ACTIVE)
    UNITY_BRANCH if (PassageOn())
    {
        // Fade after trim and LoD coverage. Even the quad stays fixed near the head.
        o.colorOpacity.a *= passage.alpha;
        o.colorOpacity.rgb = PassageShade(o.colorOpacity.rgb, passage);
        return o;
    }
#endif
    #if defined(SPLATXR_GAME_COLOR_ACTIVE)
#if defined(SPLATXR_HIT_COLOR)
    float tintMix = _SplatGameTint.w + _SplatHitTint.w + _SplatWaveTint.w;
#if defined(SPLATXR_GAME_DUAL_PULSE)
    tintMix += _SplatSecondTint.w;
#endif
#if defined(SPLATXR_FIELD_ACTIVE)
    UNITY_BRANCH if (tintMix <= 0.0)
    {
        UNITY_BRANCH if (field.ink.x > 0.0 || field.quiet > 0.0)
        {
            float3 rgb = o.colorOpacity.rgb;
            float guard, y;
            float3 linearRGB = SplatInkInput(rgb, guard, y);
            float3 ink = FieldColor(linearRGB, y, guard, field.ink);
            o.colorOpacity.rgb = SplatInkResult(rgb, linearRGB, FieldFinish(linearRGB, guard, ink, field));
        }
    }
    else
#else
    UNITY_BRANCH if (tintMix > 0.0)
#endif
    {
        float a = _SplatHitTint.w * w * w;
#if defined(SPLATXR_GAME_DUAL_PULSE)
        // Split the shared part equally. The result is symmetric, with
        // total weight max(a, b) even for two hits on the same spot.
        float b = _SplatSecondTint.w * wB * wB;
        float sharedWeight = 0.5 * min(a, b);
        float4 accent = float4((a - sharedWeight) * _SplatHitTint.xyz +
            (b - sharedWeight) * _SplatSecondTint.xyz, max(a, b));
#else
        float4 accent = float4(a * _SplatHitTint.xyz, a);
#endif
#if defined(SPLATXR_FIELD_ACTIVE)
        o.colorOpacity.rgb = SplatGameColor(o.colorOpacity.rgb, lightCenter, centerPos * _ScaleFactor, accent, field);
#else
        o.colorOpacity.rgb = SplatGameColor(o.colorOpacity.rgb, worldCenter.xyz, centerPos * _ScaleFactor, accent);
#endif
    }
#else
    UNITY_BRANCH if (_SplatGameTint.w + _SplatWaveTint.w > 0.0)
        o.colorOpacity.rgb = SplatGameColor(o.colorOpacity.rgb, worldCenter.xyz, centerPos * _ScaleFactor);
#endif
    #endif
    #if defined(SPLATXR_SPHERE_ACTIVE)
    o.colorOpacity.rgb = SplatShadowRGB(o.colorOpacity.rgb, SplatShadowFactor(lightCenter),
        _SplatEncodedScan > 0.5);
    #endif

    return o;
}

fixed4 frag (v2f i) : SV_Target
{
    float A = dot(i.vpositionScaled, i.vpositionScaled);
    if (A > 8.0) discard;

    float weight = exp(-0.5 * A);
#if defined(SPLATXR_BUFFERED) && defined(SPLATXR_DENSE_PROXIES)
    // Clamp the normalized weight before applying transparency or reveal time.
    weight = saturate(weight * i.coverage);
#endif
    float opacity = weight * i.colorOpacity.a;
#if defined(SPLATXR_GROW)
    opacity = saturate(opacity + i.glow);
#endif
    return fixed4(i.colorOpacity.rgb * opacity, opacity);
}
