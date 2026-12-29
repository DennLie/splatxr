#ifndef SXR_WING_FOIL_INCLUDED
#define SXR_WING_FOIL_INCLUDED

// Include after WingKinematics. Index 0 is now, 12 is 375 ms ago.
// Positions are in the common scan space before either eye's projection.
float4 _SxrWingHistory[13];
float4 _SxrWingTicks[13];
float4 _SxrWingNodes[6];

// Keep all 13 samples on the same side of the wrap as the head.
// A host which already unwrapped the history leaves this correction at zero.
float WingTickAt(int k)
{
    float b = _SxrWingTicks[k].x;
    return b - 64.0 * floor((b - _SxrWingTicks[0].x) * (1.0 / 64.0) + .5);
}

float4 WingEnvelope(int k, float f)
{
    float4 a = _SxrWingHistory[k];
    float4 lo = _SxrWingHistory[max(k - 1, 0)];
    float4 hi = _SxrWingHistory[min(k + 1, 12)];
    return lerp(a, (lo + 2.0 * a + hi) * .25, saturate(4.0 * f));
}

// room is the remaining displacement AFTER subtracting the entire footprint.
float3 WingBound(float3 delta, float room)
{
    return delta * min(1.0, max(0.0, room) * rsqrt(dot(delta, delta) + 1.e-10));
}

// The raw source displacement, not the location of an already launched spark.
// When the host changes the head, subtract this value, add the new displacement
// and call WingBound again on the resulting displacement from the original p.
float3 WingRootOffset(int key, float3 p, float room, float gain)
{
    if (room <= 0.0 || gain <= 0.0) return float3(0, 0, 0);
    float4 a = _SxrWingHistory[0];
    float4 unused;
    return silkOffset(key, p, a, _SxrWingTicks[0].x, silkDrive(a) * gain, room, unused);
}

// Ties go to the first node, including coincident nodes on sparse scans.
float4 WingNode(float3 p, out float lane)
{
    float4 picked = _SxrWingNodes[0];
    float3 d = p - picked.xyz;
    float best = dot(d, d);
    lane = 0.0;
    [unroll] for (int i = 1; i < 6; ++i)
    {
        float4 node = _SxrWingNodes[i];
        d = p - node.xyz;
        float distance2 = dot(d, d);
        bool nearer = distance2 < best;
        picked = nearer ? node : picked;
        lane = nearer ? (float)i : lane;
        best = min(best, distance2);
    }
    return picked;
}

// 121. One moving cross-section can be shared by all nine edge positions.
// Edge dependence is reduced to one sine, a quadratic and two scaled vectors.
struct SxrWingFanSection
{
    float3 spine;
    float3 across;
    float3 depth;
    float camberPhase;
    float opacity;
    float highlight;
    float tint;
};

SxrWingFanSection WingFanSection(float3 p, float3 q, float3 noise, float unit,
                                 float room, float gain, int k, float f,
                                 float3 strand, float size)
{
    SxrWingFanSection section = (SxrWingFanSection)0;
    if (room <= 0.0 || gain <= 0.0 || unit <= 0.0) return section;
    k = clamp(k, 0, 12);
    float4 a = WingEnvelope(k, f);
    float b = WingTickAt(k);
    float drive = silkDrive(a) * gain;
    float db = clamp(.333333 * (_SxrWingTicks[0].x - WingTickAt(4)), 0.0, .22);
    float4 mat, unused;
    float3 nowBend = silkBend(121, q, a, b, mat) * unit;
    float3 oldBend = silkBend(121, q, a, b - db, unused) * unit;
    // Keep the exact root limit. Use a smooth shoulder only for the opening speed.
    float limit = min(.48 * unit, max(room, 0.));
    float now2 = dot(nowBend, nowBend), soft2 = limit * limit + 1.e-10;
    float3 bend = nowBend * min(1., limit * rsqrt(1.e-10 + now2)) * drive;
    float3 delta = (nowBend * rsqrt(now2 + soft2) - oldBend * rsqrt(dot(oldBend, oldBend) + soft2))
                 * (1.25 * limit * drive / unit);
    float power = dot(delta, delta);
    float speed = sqrt(power / (power + .00045));
    float3 velocity = delta * rsqrt(power + .0023);

    float phase = silkTau * (.125 * b - .214 * q.x + .086 * q.y + .093 * q.z);
    float chord = silkTau * (.25 * b + .27 * q.y - .12 * q.x);
    // Room surfaces share an orbit around their nearest scan landmark.
    // Single subjects below keep the recorded tangent and their own twist.
    if (_SplatWingRoot.w < 0.)
    {
        float3 ray = silkUnit(p);
        float3 along = float3(ray.z, 0., -ray.x);
        along *= rsqrt(max(.08, dot(along, along)));
        float3 rise = cross(ray, along);
        // A fixed point on the source supplies the local centre of rotation.
        // Its orbit follows the head sample, so neighbours open as one vortex.
        float wave = silkTau * (.125 * b - .104 * q.x + .042 * q.y + .05 * q.z);
        float crest = .5 + .5 * cos(wave + 2.8 * q.y - .38 * q.z);
        float4 headMusic = _SxrWingHistory[0];
        float push = silkDrive(headMusic) * gain;
        float pressure = (.83 + .17 * speed) * lerp(push, drive, .19);
        float fiber = dot(along, strand) * dot(rise, strand);
        float lane;
        float3 target = WingNode(p, lane).xyz;
        float song = silkTau * (.0625 * _SxrWingTicks[0].x + .207 * lane);
        float hs, hc;
        sincos(song, hs, hc);
        float3 hub = (target - p) / unit + float3(.64 * hc, .63 * hs + .26, .58 * hs);
        float x0 = dot(along, hub), y0 = dot(rise, hub);
        float spread = 1.21 * rsqrt(.76 + x0 * x0 + y0 * y0);
        float3 spoke = (x0 * along + y0 * rise) * spread;
        float3 orbit = (x0 * rise - y0 * along) * spread;
        float unfurl = f * f * (3. - 2. * f);
        float belly = 4. * f * (1. - f);
        float roll = sin(chord - 4.2 * f + 2.28 * noise.y);
        // The undirected major axis steers both signs of a strand identically.
        float spin = f * (2.23 + .66 * headMusic.x + .93 * hc + .57 * (noise.x - .5) + .87 * fiber);
        float sn, cs;
        sincos(spin, sn, cs);
        float3 inward = spoke * cs - orbit * sn;
        float3 tangent = orbit * cs + spoke * sn;
        float radius = 1. - .79 * unfurl + .056 * belly * roll;
        float3 fold = spoke - radius * inward - ray * (.149 * belly + .112 * unfurl);
        fold += (velocity * .042 + rise * (.10 * roll)) * belly;
        float3 lateral = inward * (1. + .17 * roll) - tangent * (.32 * f + .051 * roll);
        float width = unit * pressure * (.125 + .099 * a.y + .092 * noise.z) * belly * (1.38 - 1.17 * f + .31 * roll);
        float foot = min(.042 * unit, 2.1 * size) * (1. - unfurl);
        section.spine = bend + unit * pressure * fold;
        section.across = strand * foot + width * (lateral + ray * (.68 * roll));
        section.depth = width * (ray - lateral * roll);
        section.camberPhase = wave - 5.5 * f;
        section.tint = .255 + .24 * sin(song + .29 * q.y + 2.8 * f) + .25 * f + .11 * a.z;
        section.opacity = drive * (.57 + .43 * speed) * (.17 + .93 * smoothstep(.12, .87, crest));
        section.highlight = .10 + .37 * crest + .32 * speed + .27 * a.z;
        return section;
    }
    float veil = .5 + .5 * cos(q.y * 4.0 + q.z * 3.0 + 1.68 * sin(q.x * 4.0 + phase) + chord);
    float zone = smoothstep(.04, .77, veil);
    float lift = speed * (.61 + .51 * zone);
    float sweep = phase + .57 * q.z + .51 * sin(chord) + 2.35 * f;
    float3 flow = float3(.69 * cos(phase + 1.24 * f) + .28,
                          .72 * sin(sweep - .9), -.47 + .43 * cos(sweep + 1.3));
    flow.xy = silkTurn(flow.xy, .70 * sin(.53 * q.y + phase - .32 * f));
    flow = flow * (.73 + .39 * noise.z) + velocity * (.49 - .74 * f);

    float3 axis = silkUnit(flow);

    // Taper only the transverse frame as the reference direction becomes parallel.
    float3 side = cross(axis, float3(.13, .74, .50));
    side *= rsqrt(max(.04, dot(side, side)));
    float3 normal = cross(axis, side);
    float sn, cs;
    sincos(phase + 1.7 * noise.y + f * (2.25 + 1.1 * noise.x), sn, cs);
    float3 wide = side * cs + normal * sn;
    float3 deep = normal * cs - side * sn;
    float s = f * (2.0 - f);
    float profile = sqrt(max(0.0, sin(3.14159265 * f))) * (.66 + .56 * f);
    float radius = unit * (.13 + .25 * noise.x) * lift * profile;
    section.spine = bend + unit * (flow * s * lift);
    section.across = radius * (wide + .15 * axis * sin(phase + 5.0 * f))
                   + strand * (min(.042 * unit, 2.1 * size) * (1.0 - s));
    section.depth = radius * deep;
    section.camberPhase = phase + 7.6 * f;
    section.tint = .51 + .36 * sin(q.x * 3.1 + q.z * 1.7 + _SxrWingTicks[0].x * .78539816)
                 + .09 * q.y - .27 * f;
    section.opacity = drive * (.42 + .58 * zone) * (.38 + .62 * speed) * (.62 + .38 * noise.z);
    section.highlight = mat.z * (.6 + .4 * zone) + .26 * speed;
    return section;
}

float3 WingFanPoint(float3 p, float room, float edge, SxrWingFanSection section)
{
    float camber = (1.0 - edge * edge) * .31 + .077 * sin(4.5 * edge + section.camberPhase);
    float3 d = section.spine + section.across * edge + section.depth * camber;
    return p + WingBound(d, room);
}

float3 WingFan(float3 p, float3 q, float3 noise, float unit, float room, float gain,
               int k, float f, float3 strand, float size, float edge,
               out float opacity, out float highlight, out float tint)
{
    SxrWingFanSection section = WingFanSection(p, q, noise, unit, room, gain, k, f, strand, size);
    opacity = section.opacity;
    highlight = section.highlight;
    tint = section.tint;
    return WingFanPoint(p, room, edge, section);
}

// 22. A seed is shared by the entire 13-point trajectory of a surface sample.
// The tilt is carried as a unit pair instead of evaluating an inverse tangent.
struct SxrWingSparkSeed
{
    float3 aim;
    float3 turnSin;
    float3 turnCos;
    float rotation;
    float radius;
    float horizon;
    float elapsed;
    float mask;
};

SxrWingSparkSeed WingSparkSeed(float3 p, float3 noise, float unit, float4 seat, float lane)
{
    SxrWingSparkSeed seed = (SxrWingSparkSeed)0;
    if (unit <= 0.0) return seed;
    float3 v = (p - seat.xyz) / max(.001, seat.w);
    float r = length(v);
    float phase = frac(.25 * _SxrWingTicks[0].x - lane / 6.0 - .026 * r - .012 * noise.x);
    seed.elapsed = phase < .907 ? phase : phase - 1.0;
    seed.mask = 1.0 - smoothstep(.72, 1.98, r);
    seed.horizon = .32 + .16 * noise.y;
    seed.radius = .54 + .43 * noise.z;
    seed.rotation = .83 * lane + .15 * (noise.y - .5);
    float3 outward = silkVector((seat.xyz - _SplatWingRoot.xyz) / unit);
    float3 lat = silkUnit(cross(outward, float3(.17, -.41, .89)));
    float3 up = cross(outward, lat);
    float2 sc = float2(dot(v, lat) + .005, dot(v, up) + .01);
    float mag2 = dot(sc, sc);
    sc = mag2 > 1.e-18 ? sc * rsqrt(max(mag2, 1.e-18)) : float2(0, 1);
    float width = .44 + .42 * noise.y;
    seed.turnSin = width * (lat * sc.y - up * sc.x);
    seed.turnCos = width * (lat * sc.x + up * sc.y);
    seed.aim = outward * (.71 + .33 * noise.x)
             + lat * ((noise.x - .5) * .24) + up * ((noise.y - .5) * .30);
    return seed;
}

float3 WingSparkPoint(float3 p, float unit, float room, float gain, int k, float f,
                      SxrWingSparkSeed seed, out float density, out float flash)
{
    density = 0.0;
    flash = 0.0;
    if (room <= 0.0 || gain <= 0.0 || unit <= 0.0) return p;
    k = clamp(k, 0, 12);
    float4 a = WingEnvelope(k, f);
    float b = WingTickAt(k);
    float drive = silkDrive(a) * gain;
    float t = max(0.0, seed.elapsed - .25 * (_SxrWingTicks[0].x - b));
    float rise = silkEase(t / .028);
    float decay = 1.0 - silkEase((t - .075) / (seed.horizon - .075));
    density = drive * rise * decay * seed.mask;
    flash = .35 + .95 * exp(-12.0 * t) + .20 * a.z + .1 * a.w;

    float sn, cs;
    sincos(seed.rotation + .96 * t, sn, cs);
    float3 spray = seed.aim + seed.turnSin * sn + seed.turnCos * cs;
    float radius = (1.0 - exp(-5.3 * t)) * (seed.radius + .16 * silkHeat(a));
    float3 flight = spray * radius + float3(.25 * t * t, t * (.63 - 3.85 * t), -.19 * t);
    float launch = b - 4.0 * t;
    float4 unused;
    float3 from = silkOffset(22, p, a, launch, drive, room, unused);
    float3 prev = silkOffset(22, p, a, launch - .084, drive, room, unused);
    from += (from - prev) * (1.37 * rise);
    return p + WingBound(from + flight * (unit * gain), room);
}

// q is retained for call-site parity with the web trajectory.
float3 WingSpark(float3 p, float3 q, float3 noise, float unit, float room, float gain,
                 int k, float f, float4 seat, float lane, out float density, out float flash)
{
    SxrWingSparkSeed seed = WingSparkSeed(p, noise, unit, seat, lane);
    return WingSparkPoint(p, unit, room, gain, k, f, seed, density, flash);
}

#endif
