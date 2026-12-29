// Both includes remain unconditionally visible to the compute importer.
#include "Passage.hlsl"
#if defined(SPLATXR_FIELD_FLOW) && defined(SPLATXR_FIELD_ACTIVE)

// Inside the FLOW variant only. Ordinary programs have slots 0 through 5.
bool PassageOn() { return _SplatFieldClock.y == 6.0; }

// center has already been multiplied by _ScaleFactor. Do the construction
// in world axes relative to the captured anchor to retain local precision.
PassagePose PassageBound(float3 center, inout float3x3 factor)
{
    float3x3 m = (float3x3)_SplatLocalToWorld;
    float3 world = mul(m, center - _SplatFieldOrigin.xyz);
    float3 head = mul(m, _SplatFieldEye.xyz - _SplatFieldOrigin.xyz);
    float3 sortEye = head - mul(m, _SplatFieldShift.xyz);
    float support = FieldExtent(factor, _ScaleFactor) + max(0.0, _SplatQuietZone.w - 2.0);
    float4 clock = float4(_SplatFieldClock.zx, _SplatFieldSignal.xz);
    PassagePose p = PassageAt(world, support, float3(0, 0, 0), head, sortEye, clock);
    // TryFrameEyes guarantees a uniform, possibly reflected, transform.
    // Its inverse is its transpose divided by the squared world scale.
    p.delta = mul(p.delta, m) * rcp(max(1e-16, _SplatFieldEye.w * _SplatFieldEye.w));
    factor *= p.axis;
    return p;
}

float3 PassageShade(float3 color, PassagePose p)
{
    float3 result = color;
    if (p.tint > 0.0)
    {
        float guard, y;
        float3 rgb = SplatInkInput(color, guard, y);
        result = SplatInkResult(color, rgb, (p.pigment - rgb) * (guard * p.tint));
    }
    return result;
}
#endif
