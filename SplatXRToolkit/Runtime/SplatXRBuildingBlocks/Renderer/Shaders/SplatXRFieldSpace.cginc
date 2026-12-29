#if defined(SPLATXR_FIELD_SPACE)
#define SPLATXR_ACCENT_ACTIVE

// Space programs 101 to 110. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 101. SolarFlare
// A travelling flare lifts each magnetic loop from one foot to the other.
// The hot spine runs between two cooler strands anchored in the photosphere.
FieldSample Accent101(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 du = float3(.77, 0, .16);
    float3 row = float3(0, .40, -.070);
    float u = 2.0 * frac(.5 * dot(q, du) + .5) - 1.0;
    float arch = 1.0 - u * u;
    float v = frac(dot(q, row) + .84 - .42 * arch) - .5;
    float strand = 1.0 - 4.0 * v * v;
    float rope = arch * strand;
    float phase = frac(.25 * t) - .27 * u - .086 * q.z;
    float surge = .5 + .5 * FieldSin(phase);
    float flame = .102 + .045 * music.y + .023 * music.w;
    float rise = .045 + .047 * music.x + flame * surge;
    float3 dv = row + .84 * u * du;
    float3 dLoop = -2.0 * u * strand * du - 8.0 * v * arch * dv;
    float3 dRise = -.5 * flame * FieldSlope(phase) * (.27 * du + float3(0, 0, .086));
    FieldShear(f, float3(-.34 * u, 1, -.28), rope * rope * rise,
        rope * (2.0 * rise * dLoop + rope * dRise));
    f.dx -= .34 * rope * rope * rise * du;
    float spine = FieldBand(6.7 * v) * (.61 + .39 * surge);
    float fringe = FieldBand(16.0 * (abs(v) - .15)) * (.60 + .40 * music.z);
    f.hue = saturate(.08 + rope * (.20 + .17 * surge + .53 * spine + .40 * fringe));
    f.glow = saturate(.10 + rope * (.20 + .63 * spine + .58 * fringe));
    return f;
}

// 102. Pulsar
// A fixed star throws two opposed cones across a sloping plane.
// Pressure travels out along the beam and a violet wake slips sideways behind it.
FieldSample Accent102(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 tilt = float2(.073, -.043);
    float2 p = q.xy + tilt * q.z;
    float inv = rsqrt(dot(p, p) + .30);
    float2 n = p * inv;
    float2 beam = FieldOrbit(frac(.125 * t));
    beam *= rsqrt(max(.5, dot(beam, beam)));
    float2 side = float2(-beam.y, beam.x);
    float focus = 2.34 - .49 * music.z;
    float u = dot(n, beam);
    float v = focus * dot(n, side);
    float w = .71 * v + .72 * u;
    float head = saturate(1.0 - v * v);
    float tail = saturate(1.0 - w * w);
    float2 a = (beam - u * n) * inv;
    float2 b = (focus * side - v * n) * inv;
    float3 du = float3(a, dot(tilt, a));
    float3 dv = float3(b, dot(tilt, b));
    float strength = .155 + .09 * music.x + .012 * music.w;
    FieldShear(f, float3(beam, 0) * strength, u * head * head,
        head * (head * du - 4.0 * u * v * dv));
    FieldShear(f, float3(side, 0) * (.049 + .076 * music.y), u * tail * tail,
        tail * (tail * du - 4.0 * u * w * (.71 * dv + .72 * du)));
    float core = .30 * inv * inv;
    f.hue = saturate(.10 + .89 * core * core + u * u * (.71 * head + .32 * tail));
    f.glow = saturate(.09 + .82 * core * core + u * u * (.80 * head * head + .42 * tail));
    return f;
}

// 103. Eclipse
// An ivory corona stays put as a dark lens crosses its copper sun.
// The two faces slip in opposite directions and meet in a thin contact rim.
FieldSample Accent103(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 east = float3(.53, 0, .054);
    float3 north = float3(0, .58, -.036);
    float2 grid = .5 + .5 * float2(dot(q, east), dot(q, north));
    float2 p = 2.0 * frac(grid) - 1.0;
    float2 path = FieldOrbit(frac(.0625 * t) + dot(floor(grid), float2(.19, -.13)));
    float2 d = p - float2(.88 * path.y, .115 * path.x);
    float r2 = dot(p, p);
    float m2 = dot(d, d);
    float a = saturate(2.0 * (.50 - r2));
    float b = saturate(1.75 * (.67 - m2));
    float sun = a * a * (3.0 - 2.0 * a);
    float moon = b * b * (3.0 - 2.0 * b);
    float2 ds = -24.0 * a * (1.0 - a) * p;
    float2 dm = -21.0 * b * (1.0 - b) * d;
    float pull = 1.28 * moon - .28;
    float2 grad = pull * ds + 1.28 * sun * dm;
    float3 slide = float3((.153 + .11 * music.x) * path.x, .064 * music.y * path.y, -.084);
    FieldShear(f, slide, sun * pull, grad.x * east + grad.y * north);
    float corona = FieldBand((r2 - .616) * 8.7);
    float face = smoothstep(.11, .65, sun);
    float contact = face * FieldBand((m2 - .383) * 9.0);
    float crescent = face * (1.0 - smoothstep(.26, .71, moon));
    f.hue = saturate(.05 + .53 * crescent + .88 * corona + .38 * contact);
    f.glow = saturate(.07 + .46 * crescent + .78 * corona + (.30 + .16 * music.z) * contact);
    return f;
}

// 104. Meteor
// Slanted meteor lanes race at two speeds. The head punches forward
// while the short wake splits to either side and cools from gold to ruby.
FieldSample Accent104(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 along = float3(.205, -.28, -.077);
    float3 across = float3(1.52, 1.14, .22);
    float lane = .5 * dot(q, across) + .5;
    float3 seed = FieldSeed(float3(floor(lane), 0, 0));
    float speed = .25 + .125 * step(.5, seed.y);
    float u = frac(dot(q, along) - frac(speed * t) + seed.x + .5) - .5;
    float v = 2.0 * frac(lane) - 1.0;
    float w = u + .14;
    float rim = 1.0 - v * v;
    float head = saturate(1.0 - 26.0 * u * u);
    float tail = saturate(1.0 - 9.0 * w * w);
    float fall = .66 * head * head + .34 * tail * tail;
    float slope = -68.64 * u * head - 12.24 * w * tail;
    float power = .155 + .077 * music.x + .032 * music.w;
    FieldShear(f, float3(.57, -.78, -.21) * power, rim * rim * fall,
        rim * (rim * slope * along - 4.0 * v * fall * across));
    FieldShear(f, float3(.8, .6, 0) * (.077 + .107 * music.y), v * rim * rim * tail * tail,
        rim * tail * ((1.0 - 5.0 * v * v) * tail * across - 36.0 * w * v * rim * along));
    float ember = FieldBand(v * (1.8 + .6 * seed.z)) * head;
    float streak = tail * FieldBand(v * (1.38 - 3.1 * min(u, 0.0)));
    f.shrink = .13 * rim * rim * tail * tail;
    f.hue = saturate(.07 + rim * (.16 * tail + .12 * head) + .36 * streak + .48 * ember);
    f.glow = saturate(.085 + .14 * rim * tail + .39 * streak + (.37 + .12 * music.z) * ember);
    return f;
}

// 105. GravityLens
// The image of a passing star splits into inner and outer arcs.
// Its offset biases the bend on opposite sides of the dark central lens.
FieldSample Accent105(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 tilt = float2(-.085, .047);
    float2 p = q.xy + q.z * tilt;
    float2 star = FieldOrbit(frac(.046875 * t)) * float2(.34, .96);
    float r2 = dot(p, p);
    float inv = rcp(1.0 + r2);
    float strength = .29 + .08 * music.x + .065 * FieldSin(frac(.125 * t));
    float asymmetry = .46 + .26 * music.y;
    float bias = asymmetry * inv * dot(p, star);
    float k = strength * inv * (1.0 + bias);
    float2 dk = strength * inv * inv * (asymmetry * star - (2.0 + 4.0 * bias) * p);
    float3 gradient = float3(dk, dot(dk, tilt));
    f.offset = float3(p * k, 0);
    f.dx = p.x * gradient + k * float3(1, 0, tilt.x);
    f.dy = p.y * gradient + k * float3(0, 1, tilt.y);
    float mass = 1.49 + .54 * music.y;
    float2 source = p * (1.0 - mass / (.087 + r2)) - star;
    float arcLight = saturate(1.0 - 1.26 * dot(source, source));
    float ring = FieldBand(.54 * (r2 - mass));
    float penumbra = smoothstep(.045, .69, r2);
    f.hue = saturate(penumbra * (.17 + .24 * ring + .65 * arcLight));
    f.glow = saturate(penumbra * (.12 + .22 * ring + (.51 + .16 * music.z) * arcLight * arcLight));
    return f;
}

// 106. StarMap
// Small constellations flex at each golden star. Each taut chord takes
// its displacement from both end points as the pulse runs along the chain.
FieldSample Accent106(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 along = float3(.83, .16, -.11);
    float3 across = float3(-.14, .72, .092);
    float x = dot(q, along);
    float y = dot(q, across) + .5;
    float row = floor(y), k = floor(x + .5);
    float u = x - k, v = frac(y) - .5;
    float side = sign(u);
    float pitch = .21 + .21 * frac(.382 * row + .11);
    float node = pitch * k + .17 * row + .19;
    float a = .184 * FieldSin(node), b = .184 * FieldSin(node + pitch * side);
    float s = 4.0 * u * u * (1.0 - abs(u));
    float ds = u * (8.0 - 12.0 * abs(u));
    float h = v - lerp(a, b, s);
    float3 dh = across - ds * (b - a) * along;
    float phase = frac(.1875 * t) - .181 * k + .223 * row;
    float left = FieldSin(phase), right = FieldSin(phase - .181 * side);
    float flex = lerp(left, right, s);
    float band = saturate(1.0 - 10.4 * h * h);
    float3 pull = float3(-.058, .142 + .095 * music.x, -.036 - .068 * music.y);
    FieldShear(f, pull, flex * band * band,
        band * (band * ds * (right - left) * along - 41.6 * h * flex * dh));
    float star = saturate(1.0 - 20.0 * u * u - 31.0 * (v - a) * (v - a));
    float gap = abs(frac(.25 * (x + floor(.62 * row)) + .125) - .5);
    float chord = FieldBand(11.0 * h) * saturate(14.0 * (.47 - gap));
    f.hue = saturate(.10 + .30 * chord + .78 * star);
    f.glow = saturate(.085 + .17 * band + (.25 + .12 * flex) * chord + (.48 + .15 * music.z) * star);
    return f;
}

// 107. Satellite
// Two unequal moons pull opposite ways on a blue planet.
// Each tilted orbit has its own longitude and its own period.
FieldSample Accent107(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 east = float3(.75, .07, .13);
    float3 north = float3(-.09, .82, -.12);
    float2 grid = .5 + .5 * float2(dot(q, east), dot(q, north));
    float3 seed = FieldSeed(float3(floor(grid), 0));
    float2 p = 2.0 * frac(grid) - 1.0;
    float speed = .125 + .0625 * step(.56, seed.z);
    float2 turn = FieldOrbit(frac(speed * t) + seed.x);
    float slope = .49 * seed.y - .245;
    float2 moon = float2(.49 * turn.x, .34 * turn.y + .49 * slope * turn.x);
    float2 a = p - moon;
    float2 b = p + .78 * moon;
    float first = saturate(1.0 - 4.1 * dot(a, a));
    float second = saturate(1.0 - 6.4 * dot(b, b));
    float tide = saturate(1.0 - 1.125 * dot(p, p));
    float large = (.137 + .100 * music.x) * first;
    float small = (.084 + .081 * music.y) * second;
    float speedAlong = large * first - small * second - .072 * tide * tide;
    float2 grad = -16.4 * large * a + 25.6 * small * b + .324 * tide * p;
    float3 tangent = float3(-turn.y, .70 * turn.x - slope * turn.y, .35 * turn.x);
    FieldShear(f, tangent, speedAlong, grad.x * east + grad.y * north);
    float2 orbit = float2(p.x, 1.44 * (p.y - slope * p.x));
    float track = FieldBand(8.7 * (dot(orbit, orbit) - .24));
    float planet = saturate(1.0 - 5.6 * dot(p, p));
    float body = planet * planet * planet;
    float glint = saturate(2.85 * first - 1.85) + .85 * saturate(2.85 * second - 1.85);
    f.hue = saturate(.08 + .31 * body + .18 * track + .69 * glint);
    f.glow = saturate(.085 + .40 * body + (.17 + .075 * music.z) * track + .61 * glint);
    return f;
}

// 108. SolarSail
// Triangular solar sails bow out from three fixed spars. A slanted
// pressure front tensions the cloth while a glint travels across the weave.
FieldSample Accent108(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 du = float3(.46, -.19, .084);
    float3 dv = float3(.035, .51, .12);
    float2 uv = frac(float2(dot(q, du), dot(q, dv)) + float2(.28, .31));
    float side = 1.0 - 2.0 * step(1.0, uv.x + uv.y);
    float2 ab = .5 + side * (uv - .5);
    float c = 1.0 - ab.x - ab.y;
    float cloth = 27.0 * ab.x * ab.y * c;
    float3 dCloth = 27.0 * side * (ab.y * (c - ab.x) * du + ab.x * (c - ab.y) * dv);
    float3 wind = float3(-.21, .11, -.16);
    float phase = frac(.125 * t) + dot(q, wind);
    float tension = .56 + .44 * FieldSin(phase);
    float drive = .138 + .097 * music.x + .042 * music.w;
    float3 normal = float3(.69, side * (.25 + .25 * music.y), -.54);
    FieldShear(f, drive * normal, cloth * cloth * tension,
        cloth * (2.0 * tension * dCloth + .44 * cloth * FieldSlope(phase) * wind));
    float spar = FieldBand(13.0 * min(c, min(ab.x, ab.y)));
    float glint = FieldBand(2.6 * FieldSin(phase - .11)) * cloth;
    f.hue = saturate(.11 + .32 * cloth + .38 * spar + .46 * glint);
    f.glow = saturate(.10 + .32 * spar + .30 * tension * cloth + (.29 + .15 * music.z) * glint);
    return f;
}

// 109. Nebula
// Layered gas banks roll past dark lanes of dust. The outer cloud
// drifts slowly while a finer crossflow curls through the glowing ridges.
FieldSample Accent109(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 broad = float3(.153, .119, -.106);
    float3 fold = float3(-.173, .228, .141);
    float3 curl = float3(.281, -.062, .312);
    float u = dot(q, broad) + frac(.046875 * t);
    float a = FieldSin(u);
    float3 da = broad * FieldSlope(u);
    float v = dot(q, fold) - frac(.03125 * t) + .181 * a;
    float b = FieldSin(v);
    float3 db = (fold + .181 * da) * FieldSlope(v);
    float w = dot(q, curl) + frac(.078125 * t) - .125 * b;
    float c = FieldSin(w);
    float3 dc = (curl - .125 * db) * FieldSlope(w);
    float gas = .52 * a + .31 * b + .17 * c;
    float3 dg = .52 * da + .31 * db + .17 * dc;
    float veil = 1.0 - gas * gas;
    FieldShear(f, float3(-.8, .6, 0) * (.116 + .111 * music.x),
        gas * (1.5 - .5 * gas * gas), 1.5 * veil * dg);
    FieldShear(f, float3(.48, .64, -.6) * (.056 + .063 * music.y),
        veil * c, veil * dc - 2.0 * gas * c * dg);
    float dust = FieldBand(3.43 * (gas + .42));
    float ridge = FieldBand(2.68 * (gas - .20));
    f.hue = (.43 + .19 * a + .36 * ridge) * (1.0 - .88 * dust);
    f.glow = (.29 + .16 * b + (.36 + .14 * music.z) * ridge) * (1.0 - .97 * dust);
    return f;
}

// 110. Quasar
// A tilted accretion disc rolls over its hot inner edge. Opposed
// jets send successive knots of light away from the equatorial plane.
FieldSample Accent110(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 major = float3(.8, .6, .042);
    float3 pole = float3(-.6, .8, -.069);
    float3 minor = -2.35 * pole + float3(0, 0, .13);
    float u = dot(q, major), v = dot(q, pole);
    float2 p = float2(u, dot(q, minor));
    float radius = sqrt(dot(p, p) + .13), inv = rcp(radius);
    float2 n = p * inv;
    float3 dr = n.x * major + n.y * minor;
    float disc = saturate(1.0 - .86 * v * v);
    float angle = frac(.1875 * t) - .18 * radius;
    float2 orbit = FieldOrbit(angle);
    float flow = .59 + .41 * orbit.x, roll = disc * disc * flow;
    float3 dd = -3.44 * v * disc * flow * pole - .0738 * disc * disc * FieldSlope(angle + .25) * dr;
    float spin = .102 + .092 * music.x;
    FieldShear(f, float3(-.8, -.6, 0) * spin, n.y * roll,
        dd * n.y + roll * inv * (minor - n.y * dr));
    FieldShear(f, float3(0, 0, .117), n.x * roll,
        dd * n.x + roll * inv * (major - n.x * dr));
    float height = sqrt(v * v + .11), dir = v / height;
    float phase = frac(.3125 * t) - .33 * height;
    float knot = .61 + .39 * FieldSin(phase), speed = dir * knot;
    float ds = (1.0 - dir * dir) * knot / height - .1287 * dir * dir * FieldSlope(phase);
    float jet = saturate(1.0 - 2.51 * u * u);
    FieldShear(f, float3(-.6, .8, 0) * (.12 + .098 * music.y), speed * jet * jet,
        jet * (jet * ds * pole - 10.04 * u * speed * major));
    float lobe = .5 + .46 * dot(n, orbit);
    float plasma = jet * knot * (1.0 - .41 * disc);
    f.hue = saturate(.075 + disc * (.25 + .49 * lobe) + .65 * plasma);
    f.glow = saturate(.075 + disc * (.13 + .47 * lobe) + plasma * (.53 + .15 * music.z));
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent101(q, t, music);
    else if (slot < 1.5) result = Accent102(q, t, music);
    else if (slot < 2.5) result = Accent103(q, t, music);
    else if (slot < 3.5) result = Accent104(q, t, music);
    else if (slot < 4.5) result = Accent105(q, t, music);
    else if (slot < 5.5) result = Accent106(q, t, music);
    else if (slot < 6.5) result = Accent107(q, t, music);
    else if (slot < 7.5) result = Accent108(q, t, music);
    else if (slot < 8.5) result = Accent109(q, t, music);
    else result = Accent110(q, t, music);
    return result;
}
#endif
