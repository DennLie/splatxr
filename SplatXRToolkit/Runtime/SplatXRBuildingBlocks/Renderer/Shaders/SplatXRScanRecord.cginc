#ifndef SPLATXR_SCAN_RECORD_INCLUDED
#define SPLATXR_SCAN_RECORD_INCLUDED

// Projection layout 3. The first three uint4 rows contain the two centers
// and two pairs of axes. The fourth row holds all attributes shared by the
// eyes. Load/store it as integers, including for negative and HDR colors.
//
// x  red[23:8], green[23:8]              y  blue[23:8], alpha (half)
// z  trim[23:0], red[7:0]                w  green[7:0], blue[7:0],
//                                          density[9:0], left[1:0], right[1:0], 00
// Fields are listed from least significant to most significant bit.

// Only proxy opacities between .70 and .95 change coverage. In that
// range the half step is 1/2048. Include the two saturated endpoints.
// Use the original half before multiplying transparency or fading a page.
uint ScanDensityCode(uint opacityBits, bool proxy)
{
    return proxy ? clamp(opacityBits, 0x3999u, 0x3b9au) - 0x3999u : 0u;
}

float ScanCoverageFromCode(uint code)
{
    // 1 + 8 * (half(0x3999) - 0.70f) + code / 256, clamped to [1,3].
    // The biased term and every interior step are exactly representable.
    return clamp(asfloat(0x3f7f6668u) + float(code) * (1.0 / 256.0), 1.0, 3.0);
}

uint4 ScanVisibleRecord(float3 rgb, float alpha, float trim, uint densityCode, uint left, uint right)
{
    // Keep sign, exponent and 15 mantissa bits. Round ties to even.
    // All finite source halves survive this conversion, including zeros.
    uint3 bits = asuint(rgb);
    uint3 q = bits + 127u + ((bits >> 8u) & 1u);
    uint x = (q.r >> 16u) | (q.g & 0xffff0000u);
    uint y = (q.b >> 16u) | (f32tof16(alpha) << 16u);

    // Opacity >= 1/255 before fades and coverage >= 1 give trim >=
    // sqrt(log(2) / 4). All floats in (.25, 1] fit exactly in 24 bits.
    uint z = (asuint(trim) - 0x3e800001u) | ((q.r & 0xff00u) << 16u);
    uint w = ((q.g >> 8u) & 255u) | (q.b & 0xff00u) | (densityCode << 16u) |
        (left << 26u) | (right << 28u);
    return uint4(x, y, z, w);
}

uint ScanEyeState(uint4 meta, uint eye)
{
    return (meta.w >> (26u + 2u * eye)) & 3u;
}

float ScanRecordTrim(uint4 meta)
{
    return asfloat(0x3e800001u + (meta.z & 0x00ffffffu));
}

float4 ScanRecordColor(uint4 meta)
{
    uint r = (meta.x << 16u) | ((meta.z >> 24u) << 8u);
    uint g = (meta.x & 0xffff0000u) | ((meta.w & 255u) << 8u);
    uint b = (meta.y << 16u) | (meta.w & 0xff00u);
    return float4(asfloat(uint3(r, g, b)), f16tof32(meta.y >> 16u));
}

float ScanRecordCoverage(uint4 meta)
{
    return ScanCoverageFromCode((meta.w >> 16u) & 1023u);
}

#endif
