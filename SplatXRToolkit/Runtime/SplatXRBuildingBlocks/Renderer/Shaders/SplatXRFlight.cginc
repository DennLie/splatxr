// The command-buffer compute pass and the ordinary vertex path share the
// same rest-space trajectory. No camera-specific clip transform enters it.
#ifndef SPLATXR_FLIGHT_INCLUDED
#define SPLATXR_FLIGHT_INCLUDED

#include "SplatXRField.cginc"

float4 _SplatFlight; // Material scale, program, opacity, emitter flag

// Five 16-byte rows. center.w is zero for hidden pieces, -1 for a
// tapered streak, +1 for a box. first and second are basis vectors for
// streaks or normalized-turn coefficients for the two box rotations.
struct SplatFlightPose
{
    float4 center;
    float4 color;
    float4 extent;
    float4 first;
    float4 second;
};

float3 FlightHeading(float turns)
{
    float2 r = FieldOrbit(turns);
    return float3(r, rsqrt(dot(r, r)));
}

SplatFlightPose ActiveFlight(float3 p, float seedId, bool accent, float3 ray, float dist, float metres,
    float3 local, float mask)
{
    float mode = _SplatFlight.y;
    float t = _SplatFieldClock.x;
    float4 music = _SplatFieldSignal;
    float bass = max(music.x, music.w);
    float detail = music.z;
    float power = sqrt(saturate(dot(music,float4(.46,.29,.45,.36))));
    float level = mask * mask * _SplatFieldClock.z * power;
    float3 seed = FieldSeed(float3(seedId, 17, 7));
    float3 rand = 2 * seed - 1;
    // The accent inherits each program's timing, not the distant
    // source cell. Spread its phases in a stable local volume.
    float3 q = accent ? rand : local * _SplatFieldOrigin.w;
    float3 n = ray / dist;
    float3 path = 0;
    float3 shape = 1;
    float phase = .25 * t;
    float yaw = phase + seed.z;
    float roll = phase + seed.x;
    float hue = seed.y;
    float size = .022;
    float flight = 0;
    float stretch = 1;
    float3 tangent = 0;
    float trail = 0;

    UNITY_BRANCH if (mode == 7) // Whole blocks rise in successive fronts.
    {
        float3 cell = floor(q * 7);
        float3 voxel = (cell + .5) / 7.0;
        float3 id = FieldSeed(cell);
        float age = frac(.5 * t - .22 * length(voxel) - .07 * id.x);
        flight = FieldBand((age - .36) * 2.85);
        path = (voxel - q) + float3(.06 * rand.x, .25 + .31 * bass, -.06) * flight;
        path -= n * (.18 * flight);
        size = .038 + .020 * id.y;
        yaw = (.125 * id.x + .21 * flight);
        roll = .14 * flight * rand.z;
        hue = .36 * id.z + .64 * flight;
    }
    else if (mode == 8) // Ceramic tiles turn on a hinge.
    {
        float3 id = floor(q * 3.5);
        float age = phase + .13 * id.y - .08 * id.x;
        flight = .5 + .5 * FieldSin(age);
        float side = FieldSeed(id).x < .5 ? -1 : 1;
        path = (float3(.32 * side, .27 * rand.y, .09) - n * .28) * flight;
        shape = float3(1,.83,.14);
        yaw = .24 * flight * side;
        roll = .12 * flight * side;
        size = .062;
        hue = .18 + .72 * seed.y;
    }
    else if (mode == 9) // Alternating narrow shutters.
    {
        float3 tile = floor(q * 2.4);
        float side = 4 * frac(.5 * (tile.x + tile.y + tile.z)) - 1;
        float2 a = FieldOrbit(phase + .025 * tile.x);
        flight = saturate(.35 + .9 * a.y * side);
        path = (float3(a.y, a.x, .1) * side * .28 - .33 * n) * flight;
        size = .055;
        shape = float3(.38,1,.42);
        roll = .25 * a.x * side;
        yaw = .10 + .125 * a.y;
        hue = .5 + .5 * side;
    }
    else if (mode == 10) // Tiny spinning pixels float away on hot air.
    {
        float3 id = FieldSeed(floor(q * 19));
        float age = frac(phase - .15 * q.y + id.x);
        flight = FieldBand((age - .5) * 2);
        float2 curl = FieldOrbit(age * 1.5 + id.z);
        float3 lift = float3(.32 * curl.x + .24 * rand.x, .55 + .45 * age, .26 * curl.y);
        path = (lift - n * (.31 + .12 * music.y)) * flight;
        yaw = age * 1.55 + id.z;
        roll = seed.z - age * 1.15;
        size = .013 + .019 * seed.z;
        hue = frac(.62 * id.y + .38 * age);
    }
    else if (mode == 11) // Horizontal digital streaks.
    {
        float row = floor(q.y * 8);
        float3 id = FieldSeed(float3(row, 0, 7));
        float age = frac(.5 * t - .053 * row - id.z * .17);
        flight = FieldBand((age - .37) * 2.7);
        float side = id.x > .5 ? 1 : -1;
        path = (float3(side * (.34 + .45 * music.y), .04, 0) - .25 * n) * flight;
        shape = float3(3.2 + 3 * detail,.40,.48);
        size = .035;
        yaw = roll = 0;
        hue = .5 + .5 * side;
    }
    else if (mode == 12) // Raining vertical dashes.
    {
        float3 id = FieldSeed(floor(float3(q.x,0,q.z) * 8));
        float age = frac((id.y < .5 ? .25 : .5) * t + .28 * q.y + id.x);
        flight = FieldBand((age - .43) * 2.38);
        path = (float3(0, .45 - 1.94 * age, 0) - .23 * n) * flight;
        size = .023;
        shape = float3(.54, 2 + 3 * seed.z, .54);
        roll = 0;
        hue = saturate(age * 1.55);
    }
    else if (mode == 18) // Refracting spikes.
    {
        float3 tile = floor(float3(q.x + q.y, q.y - q.x, q.z) * 3);
        float u = phase + .13 * tile.y + .087 * tile.x;
        float facet = FieldSin(u);
        flight = facet * facet;
        path = (rand * (.37 * facet) - .30 * n) * flight;
        shape = float3(.46,2.1,.64);
        size = .038;
        roll = .125 + .25 * facet;
        yaw = phase - .16 * rand.x;
        hue = .5 + .5 * facet;
    }
    else if (mode == 19) // Twin comets with curling tails.
    {
        float angle = phase + .045 * q.z - .09 * seed.x;
        float2 axis = FieldOrbit(angle);
        float head = dot(axis, q.xy * rsqrt(dot(q.xy, q.xy) + .16));
        flight = head * head * head * head;
        tangent = float3(-axis.y, axis.x, 0) * head;
        path = (tangent * (.8 - .65 * seed.x) - n * .44) * flight;
        size = .025 + .018 * detail;
        stretch = 4;
        trail = flight;
        hue = .5 + .5 * head;
    }
    else if (mode == 20) // Parabolic jets.
    {
        float lane = floor(q.x * 2.2);
        float age = frac(phase + .093 * lane + .093 * seed.x - .10 * q.z);
        float2 fan = FieldOrbit(.0625 * lane);
        float h = 4 * age * (1 - age);
        flight = h * h;
        float3 vel = float3(.35 * fan.y + .24 * rand.z, 1 + .26 * bass, .16 * fan.x);
        path = float3(vel.x * (age + .3), vel.y, vel.z) * h - n * .30 * flight;
        tangent = float3(vel.x, vel.y * (1 - 2 * age), vel.z);
        stretch = 2.6;
        trail = h;
        size = .027;
        hue = saturate(.5 + .37 * fan.y + .21 * rand.z);
    }
    else if (mode == 21) // Inhale, then a concentric blast.
    {
        float r = sqrt(dot(q,q) + .085);
        float age = frac(phase - .075 * r);
        // Switch from a solid charge to a luminous trail only
        // while both are dark. Keep their peaks in musical time.
        float charge = FieldBand((age - .135) * 7.5) * (1 - smoothstep(.15,.20,age));
        float blast = FieldBand((age - .56) * 2.36) * smoothstep(.20,.25,age);
        flight = saturate(blast + charge * .54);
        tangent = q / r;
        path = tangent * (blast * 1.15 - charge * .26) - .28 * n * flight;
        stretch = 3.2;
        trail = blast;
        hue = saturate(.1 + age + .23 * seed.z);
        size = .033;
    }
    else if (mode == 22) // A fan of trails from a shared real surface point.
    {
        float3 group = FieldSeed(floor(q * 17));
        // Stagger the two central shells by two musical beats.
        float launch = accent ? .5 * step(.5, frac(13 * seed.y)) : group.y;
        float age = frac(phase + launch - seed.y * .03);
        float fade = 1 - smoothstep(.47, .94, age);
        flight = smoothstep(0,.15,age) * fade;
        float2 spoke = FieldOrbit(seed.x);
        float z = .85 * rand.y;
        float3 dir = float3(spoke * sqrt(1 - z * z), z);
        float reach = (.62 + .64 * seed.z) * (.79 + .38 * bass);
        float ease = age * (2 - age);
        path = reach * ease * dir - .45 * n * flight;
        path.y += .28 * flight - .74 * age * age;
        tangent = reach * (2 - 2 * age) * dir - float3(0, 1.48 * age, 0);
        stretch = 2.2 + 4.7 * (1 - age) + .75 * rand.z;
        trail = 1;
        hue = accent ? saturate(.5 + .45 * FieldSin(seed.x + .125 * t) + .1 * rand.z) :
            saturate(.74 * group.x + .26 * seed.y);
        size = .023 + .009 * seed.z;
    }
    else if (mode == 23) // Tumbling glass.
    {
        float3 tile = floor(float3(q.x + .42 * q.y, q.y - .23 * q.z, q.z) * 3.6);
        float3 id = FieldSeed(tile);
        float age = frac(phase - .085 * tile.y - .32 * id.x);
        flight = FieldBand((age - .5) * 2);
        path = (float3(2 * id.x - 1, 1.75 - 3.1 * age, .35 * id.y - .46) - .42 * n) * (.84 * flight);
        size = .038;
        yaw = .7 * age + id.x;
        roll = seed.z - 1.16 * age;
        shape = float3(.54, 1.5 + .9 * seed.y, .16);
        hue = id.z;
    }
    else // Fireflies
    {
        float age = frac(.125 * t + seed.x);
        float2 orbit = FieldOrbit(age * 2 + seed.y);
        flight = FieldBand((age - .5) * 2) * smoothstep(.14,.74,seed.z);
        path = (float3(orbit.x * .58, .92 * age + .18 * orbit.y, orbit.y * .32) - .6 * n) * flight;
        size = .029 + .02 * detail;
        hue = .37 + .63 * seed.z;
    }

    // The scan stays active across the room. Just the marked
    // pieces take these short paths relative to the chosen point.
    UNITY_BRANCH if (accent)
    {
        if (mode <= 9)
        {
            float3 lattice = floor(rand * 3 + .5);
            path += lattice * (flight * .19);
            size *= .75;
        }
        else if (mode <= 12)
        {
            path += (mode == 11 ? float3(.05,.56,.25) : float3(.54,.18,.54)) * rand * flight;
        }
        else if (mode == 19)
        {
            float side = seed.x < .5 ? 1 : -1;
            float2 arc = FieldOrbit(side * (phase - .23 * seed.z)) * side;
            tangent = side * float3(-arc.y, arc.x, 0);
            trail = 1;
            flight = (.9 - .57 * seed.z) * (.8 + .2 * bass);
            path = float3(arc * (.61 + .09 * rand.y), .14 * side + .08 * rand.z) - .29 * n;
            hue = .5 + .5 * side;
        }
        else if (mode == 20)
        {
            path += float3(rand.x * .50, .20 * rand.z, .34 * rand.y) * flight;
        }
        else if (mode == 18 || mode >= 23) path += .58 * rand * flight;
    }

    float range = smoothstep(.95,1.58,metres) * (1 - smoothstep(13,25,metres));
    if (_SplatQuietZone.w > 0.0)
        range *= smoothstep(0.0, 1.35, QuietClearance(ray));
    float amount = saturate(level * range);
    float show = saturate(flight * amount);
    SplatFlightPose o = (SplatFlightPose)0;
    UNITY_BRANCH if (show >= .012)
    {
        // Bound travel in real and angular units. The seed remains stable for both eyes.
        float world = _SplatFieldEye.w;
        path /= _SplatFieldOrigin.w;
        float limit = min(.29 * dist, 1.65 / world);
        float3 center = p + path * min(1.0, limit * rsqrt(dot(path,path) + 1.0e-8)) * amount;
        float depth = length(center - _SplatFieldEye.xyz) * world;
        float radius = min(.034 * dist, size * clamp(metres * .34, .82, 2.4) / world);
        float3 shade = lerp(_SplatFieldCool.rgb, _SplatFieldMid.rgb, smoothstep(.14,.46,hue));
        shade = lerp(shade, _SplatFieldWarm.rgb, smoothstep(.54,.86,hue));
        float white = (mode == 24 ? .52 : .12) + .32 * seed.x * detail;
        o.color.rgb = lerp(shade, float3(1,.96,.78), white * white);
        o.color.a = _SplatFlight.z * smoothstep(.01,.47,show) * smoothstep(.85,1.25,depth);

        o.center = float4(center, trail > 0 ? -1 : 1);
        o.extent = float4((radius * sqrt(show)) * shape, stretch);
        UNITY_BRANCH if (_SplatQuietZone.w > 0.0)
        {
            // Check the whole swept segment, not only its original seed.
            // A box corner stays within the diagonal under rotation. A
            // streak can reach 1.36 times its width and stretch lengthwise.
            float3 up = _SplatQuietZone.xyz;
            float3 a0 = ray - up * dot(ray, up);
            float3 path0 = center - p;
            path0 -= up * dot(path0, up);
            float u = saturate(-dot(a0, path0) / max(dot(path0, path0), 1.0e-12));
            float3 bounds = o.extent.xyz;
            if (trail > 0) bounds *= float3(1.36, stretch, .16);
            float free = (length(a0 + u * path0) - length(bounds)) * world - _SplatQuietZone.w;
            o.color.a *= smoothstep(0.0, .65, free);
            if (o.color.a <= 0.0) o.center.w = 0.0;
        }
        UNITY_BRANCH if (trail > 0)
        {
            float3 a = dot(tangent,tangent) > 1e-6 ? normalize(tangent) : float3(0,1,0);
            // Both eyes use the same basis, including at the poles.
            float3 b = cross(a, n);
            float l2 = dot(b,b);
            b = l2 > 1e-6 ? b * rsqrt(l2) :
                normalize(cross(a, abs(a.z) > .9 ? float3(1,0,0) : float3(0,0,1)));
            o.first.xyz = a;
            o.second.xyz = b;
        }
        else
        {
            o.first.xyz = FlightHeading(yaw);
            o.second.xyz = FlightHeading(roll);
        }
    }
    return o;
}

SplatFlightPose SplatFlightAt(float3 src, float4 launch)
{
    float mode = _SplatFlight.y;
    float scale = _SplatFlight.x;
    #if defined(SPLATXR_FIELD_EMITTER)
        bool accent = launch.w < 0;
    #else
        const bool accent = false;
    #endif
    float3 p = (mode == 22 ? launch.xyz : src) * scale;
    if (accent) p = _SplatFieldOrigin.xyz;
    float3 ray = p - _SplatFieldEye.xyz;
    float dist = sqrt(max(dot(ray, ray), 1.0e-12));
    float metres = dist * _SplatFieldEye.w;
    float3 local = p - _SplatFieldOrigin.xyz;
    float mask = FieldMask(local);
    // An off-screen anchor can still throw a streak into view.
    // Let each eye clip the final geometry, not the resting point.
    SplatFlightPose pose = (SplatFlightPose)0;
    if (_SplatQuietZone.w > 0.0 && QuietClearance(ray) <= 0.0) mask = 0.0;
    UNITY_BRANCH if (mask > 0 && metres > .95 && metres < 25)
        pose = ActiveFlight(p, abs(launch.w), accent, ray, dist, metres, local, mask);
    return pose;
}

#endif
