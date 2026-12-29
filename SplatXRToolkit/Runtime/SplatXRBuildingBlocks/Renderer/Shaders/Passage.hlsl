// Himmelsfaden. The same two braided curves drive the departing cloud,
// the independent horizon and the arriving cloud. All positions are in metres.
// clock = (distance from the intact scan, continuous beats modulo 64, low, high).
#if !defined(SPLATXR_PASSAGE_INCLUDED) && (defined(SPLATXR_FIELD_FLOW) || defined(SPLATXR_PASSAGE_DIRECT))
#define SPLATXR_PASSAGE_INCLUDED

struct PassagePose
{
    float3 delta;
    float axis;
    float3 pigment;
    float tint;
    float alpha;
};

struct PassageLight
{
    float3 center;
    float3 across;
    float height;
    float3 rgb;
    float alpha;
};

float PassageOsc(float turns)
{
    float a = 2.0 * frac(turns + .5) - 1.0;
    return 4.0 * a * (1.0 - abs(a));
}

float2 PassageOrbit(float turns)
{
    float2 r = float2(PassageOsc(turns), PassageOsc(turns + .25));
    return r * rsqrt(max(.5, dot(r, r)));
}

float2 PassageSeed(uint id)
{
    uint a = (id ^ 284007937u) * 2246822519u;
    a = (a ^ (a >> 16)) * 3266489917u;
    a ^= a >> 13;
    return float2(a & 1023u, (a >> 10) & 1023u) * (1.0 / 1024.0);
}

// Two strands meet six times around the viewer. Return height, a moving
// crest and the approximate vertical slope of the tangent at 4.4 metres.
float3 PassageWeave(float2 n, float side, float4 clock)
{
    float2 two = float2(2.0 * n.x * n.y, n.y * n.y - n.x * n.x);
    float2 three = two * n.y + float2(two.y, -two.x) * n.x;
    float2 rot = PassageOrbit(frac(clock.y * .0625));
    float lift = (.62 + .12 * clock.z) * side;
    float y = .11 * two.x + lift * dot(three, rot);
    float crest = .5 + .5 * dot(two, rot);
    float slope = .05 * two.y + .68 * lift * dot(float2(three.y, -three.x), rot);
    return float3(y, saturate(crest), slope);
}

float3 PassagePigment(float side, float crest, float treble)
{
    float3 base = lerp(float3(.024, .48, .53), float3(.94, .275, .055), .5 + .5 * side);
    float3 silk = lerp(float3(.55, .91, .86), float3(1, .81, .38), .5 + .5 * side);
    return lerp(base, silk, (.53 + .24 * treble) * crest);
}

// Offset a center along its own sort sphere. Project onto its tangent plane
// and use a rational half-angle rotation. This only shortens the request.
float3 PassageTurn(float3 radius, float3 request, float3 lag)
{
    float d2 = dot(radius, radius);
    float inv = rcp(max(d2, .0625));
    float availability = smoothstep(.0625, .25, d2) * (1.0 - smoothstep(.04, .16, dot(lag, lag) * inv));
    float3 tangent = (request - radius * (dot(radius, request) * inv)) * availability;
    float k = .25 * dot(tangent, tangent) * inv;
    return (tangent - 2.0 * k * radius) / (1.0 + k);
}

PassagePose PassageAt(float3 world, float support, float3 anchor, float3 liveHead,
                      float3 sortEye, float4 clock)
{
    PassagePose p = (PassagePose)0;
    p.axis = 1.0;
    float u = saturate(clock.x);
    // The local view has no onset, particle, shape, colour or directional
    // variation. A single slow exposure fade makes a one-scan exchange possible.
    p.alpha = 1.0 - smoothstep(.04, .97, u);
    float clearance = length(world.xz - liveHead.xz) - (2.025 + max(support, 0.0));
    if (u > 0.0 && u < 1.0 && clearance > 0.0)
    {
        float3 q = world - anchor;
        uint3 cell = asuint(int3(floor(q * 10.0)));
        float2 seed = PassageSeed(cell.x * 1597334677u ^ cell.y * 3812015801u ^ cell.z * 2798796415u);
        float side = 2.0 * step(.5, seed.y) - 1.0;
        float r = sqrt(dot(q.xz, q.xz) + .0025);
        float2 n = q.xz / r;
        float3 path = PassageWeave(n, side, clock);

        // Fixed departure order. Neither a beat nor a level change can turn an
        // extinguished cell back on. The last sparks hang near the horizon.
        float outside = saturate(.34 * abs(q.y) + .118 * abs(r - 4.4) + .36 * seed.x);
        float delay = .43 * (1.0 - outside) + .035 * frac(2.0 * seed.y);
        float crack = smoothstep(delay, delay + .36, u);
        float gone = smoothstep(delay + .21, delay + .53, u);
        float safe = smoothstep(0.0, .92, clearance);
        float weight = crack * safe;
        float swing = side * (.31 + .19 * path.y);
        float2 drift = float2(n.y, -n.x) * swing + n * clamp(4.4 - r, -.14, .14);
        float climb = clamp(1.7 * (path.x - q.y) + .20 * (seed.x - .5), -.76, .76);
        float reach = min(.315, .84 * clearance) * (.69 + .26 * clock.z + .05 * path.y);
        float3 request = float3(drift.x, climb, drift.y) * (reach * weight);
        p.delta = PassageTurn(world - sortEye, request, liveHead - sortEye);
        p.axis = 1.0 - .78 * weight;
        p.pigment = PassagePigment(side, path.y, clock.w);
        p.tint = (.76 + .20 * seed.x) * weight;
        p.alpha = lerp(p.alpha, 1.0 - gone, safe);
    }
    return p;
}

// Four lanes of 384 points. The strands and the looser motes have fixed
// identities across any length of archive load. There is no scene input.
PassageLight PassageBead(uint id, float3 anchor, float3 liveHead, float4 clock)
{
    PassageLight p = (PassageLight)0;
    if (id >= 1536u || clock.x <= .16) return p;
    float2 seed = PassageSeed(id);
    float side = 2.0 * float(id & 1u) - 1.0;
    float dust = float((id >> 1u) & 1u);
    float2 n = PassageOrbit((float(id >> 2u) + .5 + .72 * (seed.y - .5)) * (1.0 / 384.0));
    float2 along = float2(n.y, -n.x);
    float2 baseXZ = anchor.xz + n * (4.4 + .19 * side + .20 * dust);
    // Whole path, including every corner. At most .14 radial + .13 tangent
    // excursion and .090 half width. Test all directions against the live head.
    float free = length(baseXZ - liveHead.xz) - 2.36;
    if (free <= 0.0) return p;
    float3 path = PassageWeave(n, side, clock);
    float unfurl = 1.0 - smoothstep(.34, .94, clock.x);
    float pulse = PassageOsc(frac(.25 * clock.y) + seed.y);
    float2 xz = baseXZ + n * (.08 * clock.z + .06 * pulse * dust)
                         + along * (.083 * pulse + .044 * side * unfurl);
    float plume = .031 + .59 * dust + unfurl * (.55 + 1.13 * dust);
    float y = anchor.y + path.x + (seed.x - .5) * plume + .04 * pulse * dust;
    float width = (.054 + .027 * seed.y + .009 * clock.w) * (1.0 - .54 * dust);
    p.center = float3(xz.x, y, xz.y);
    p.across = float3(along.x, path.z, along.y) * width;
    p.height = (.023 + .015 * seed.x + .006 * clock.z) * (1.0 - .34 * dust);
    p.rgb = PassagePigment(side, path.y, clock.w);
    p.alpha = (.91 - .21 * dust) * smoothstep(.16, .79, clock.x) * smoothstep(0.0, .65, free);
    return p;
}

float4 PassageGlow(float2 corner, float4 rgba)
{
    float falloff = saturate(1.0 - dot(corner, corner));
    float hot = falloff * falloff;
    float alpha = rgba.a * falloff * (.54 + .46 * hot);
    return float4(lerp(rgba.rgb, float3(1.0, .94, .77), .56 * hot) * alpha, alpha);
}

#endif
