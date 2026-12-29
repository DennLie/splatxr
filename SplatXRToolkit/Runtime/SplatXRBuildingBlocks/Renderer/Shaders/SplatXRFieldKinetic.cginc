#if defined(SPLATXR_FIELD_KINETIC)
#define SPLATXR_ACCENT_ACTIVE

// Kinetic programs 81 to 90. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 81. Concertina
// Seven brass ribs slide on each box. Alternate banks inhale as their
// neighbours squeeze the red leather out between the travelling collars.
FieldSample Accent81(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 rail = float3(.8, 0, .6);
    float3 back = float3(-.6, 0, .8);
    float3 grid = float3(dot(q, rail), q.y, dot(q, back)) * float3(.75, 1.5, 1.5) + float3(.32, .5, .5);
    float3 box = floor(grid);
    float3 p = grid - box;
    float rib = floor(7.0 * p.x);
    float leather = 2.0 * frac(.5 * rib);
    float phase = frac(.1875 * t) + frac(.5 * box.y + .125 * box.z - .0625 * box.x);
    float breath = .81 * FieldSin(phase) + .19 * FieldSin(2.0 * phase - .12);
    float stroke = (.142 + .091 * music.x + .008 * music.w) * breath;
    float bulge = -(.077 + .037 * music.y) * (.28 + .72 * leather) * breath;
    f.offset = rail * ((rib - 3.0) * (.33333333 * stroke));
    FieldShear(f, back, bulge * (2.0 * p.z - 1.0), 3.0 * bulge * back);
    f.offset.y = bulge * (2.0 * p.y - 1.0);
    f.dy.y = 3.0 * bulge;
    float rim = smoothstep(.28, .49, max(abs(p.y - .5), abs(p.z - .5)));
    f.hue = .27 + .42 * rim + .16 * breath + .14 * (1.0 - leather);
    f.glow = .31 + .13 * breath + (.25 + .16 * music.z) * rim + .11 * (1.0 - leather);
    return f;
}

// 82. Pendulum
// A row of suspended enamel bobs starts together. Five slightly different
// periods spread the arcs into a fan and bring them back into register.
FieldSample Accent82(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 axis = float3(.96, 0, .28);
    float3 up = float3(0, 1, 0);
    float3 rack = float3(dot(q, axis), q.y, dot(q, float3(-.28, 0, .96))) * float3(3, 1.375, 2) + .5;
    float3 cell = floor(rack);
    float arm = (frac(rack.x) - .5) * .33333333;
    float drop = (1.0 - frac(rack.y)) * .72727273;
    float cycles = 13.0 + cell.x - 5.0 * floor(.2 * cell.x);
    float phase = frac(.015625 * t) * cycles + frac(.125 * cell.y + .0625 * cell.z);
    float swing = FieldSin(phase + .043 * music.y * FieldSin(2.0 * phase));
    float h = (.108 + .068 * music.x + .012 * music.w) * swing;
    float s = 2.0 * h / (1.0 + h * h);
    float c = -s * h;
    FieldShear(f, axis, c * arm + s * drop, c * axis - s * up);
    FieldShear(f, up, s * arm - c * drop, s * axis + c * up);
    float bob = FieldBand(45.0 * (arm * arm + (drop - .56) * (drop - .56)));
    float cord = FieldBand(26.0 * arm);
    f.hue = .23 + .20 * swing + .52 * bob;
    f.glow = .26 + .18 * cord + (.28 + .14 * music.z) * bob + .11 * swing * swing;
    return f;
}

// 83. Escapement
// An eight-tooth wheel pauses against its pawl, slips one tooth and locks.
// The teeth travel as rigid stamps so a half blend keeps their thickness
// even on the opposite side of the wheel. Adjacent axles counter-rotate.
FieldSample Accent83(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 gear = q * 2.0 + float3(.36, .55, .28);
    float3 axle = floor(gear);
    float2 d = 2.0 * frac(gear.xy) - 1.0;
    float2 n = sign(d) * step(.41421356 * abs(d.yx), abs(d));
    n *= 1.0 - .29289322 * abs(n.x * n.y);
    float arm = dot(n, d);
    float tooth = FieldBand(4.5 * (n.x * d.y - n.y * d.x)) * smoothstep(.20, .63, arm);
    float ring = FieldBand(3.2 * (arm - .62));
    float hand = 1.0 - 4.0 * frac(.5 * (axle.x + axle.y));
    float clock = 8.0 * frac(.125 * t + frac(.03125 * axle.z));
    float tick = frac(clock);
    float release = smoothstep(.27 - .16 * music.x, .80 - .22 * music.x, tick);
    float recoil = FieldBand((tick - .65) * 3.0);
    float turn = floor(clock) + release + (.04 + .055 * music.w) * recoil;
    float2 rotor = FieldOrbit(hand * .125 * turn);
    rotor *= rsqrt(max(.5, dot(rotor, rotor)));
    float reach = (.101 + .034 * music.x) * (.46 * step(.23, arm) + .54 * step(.56, arm));
    f.offset.xy = reach * ((rotor.x - 1.0) * n + rotor.y * float2(-n.y, n.x));
    f.offset.z = -(.031 + .045 * music.y) * (.25 + .75 * step(.54, tooth)) * recoil;
    f.shrink = .11 * recoil * ring;
    f.hue = .12 + .49 * ring + .25 * tooth + .12 * recoil;
    f.glow = .21 + .26 * ring + (.19 + .18 * music.z) * tooth + .08 * recoil;
    return f;
}

// 84. Carousel
// Seats on long chains sweep a short horizontal arc. They bank out on
// the fast pass and bob twice as the canopy rocks from side to side.
FieldSample Accent84(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 stand = q * float3(.83, 1.08, .83) + float3(.23, .42, .61);
    float3 deck = floor(stand);
    float2 p = .25 * floor(4.0 * frac(stand.xz)) - .375;
    float2 spoke = p * rsqrt(.008 + dot(p, p));
    float2 tangent = float2(-spoke.y, spoke.x);
    float drop = 1.0 - frac(stand.y);
    float cable = saturate(1.35 * drop);
    float chain = cable * cable * (3.0 - 2.0 * cable);
    float phase = frac(.15625 * t) + frac(.25 * deck.y + .0625 * (deck.x - deck.z));
    float2 sweep = FieldOrbit(phase);
    float speed2 = sweep.x * sweep.x;
    float slide = (.137 + .073 * music.y) * sweep.y;
    float bank = (.095 + .061 * music.x) * speed2 - .084 * sweep.y * sweep.y;
    float bounce = FieldSin(2.0 * phase + .25 * spoke.x - .125 * spoke.y);
    float2 sweepXZ = bank * spoke + slide * tangent;
    float lift = .066 * speed2 + (.045 + .031 * music.w) * bounce;
    float slope = -8.748 * cable * (1.0 - cable);
    FieldShear(f, float3(sweepXZ.x, lift, sweepXZ.y), chain, float3(0, slope, 0));
    float seat = FieldBand(5.2 * (drop - .81));
    float2 link = frac(4.0 * stand.xz) - .5;
    float braid = FieldBand(12.0 * dot(link, link));
    f.hue = .33 + .20 * sweep.y + .28 * seat + .16 * braid;
    f.glow = .23 + .12 * speed2 + (.26 + .12 * music.z) * seat + .18 * braid;
    return f;
}

// 85. Typewriter
// Eight staggered type bars punch up towards the ribbon one at a time.
// The carriage feeds a single space per strike, then flies back in one run.
FieldSample Accent85(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 tray = q * float3(5, 3.25, 3) + .5;
    float3 key = floor(tray);
    float letter = 8.0 * frac(.125 * (3.0 * key.x + key.y));
    float phrase = frac(.125 * t + frac(.0625 * key.y - .125 * key.z));
    float tick = 11.0 * phrase;
    float strike = FieldBand(1.17 * (tick - .96 - letter));
    float feed = clamp(tick - .45, 0.0, 8.0);
    float stepper = floor(feed) + smoothstep(.26, .97, frac(feed));
    float reset = smoothstep(.79, .99, phrase);
    float carriage = 1.0 - .25 * stepper + 2.0 * reset;
    float ratchet = FieldBand((phrase - .89) * 9.5);
    f.offset.x = (.109 + .062 * music.y) * carriage;
    f.offset.y = (.134 + .066 * music.x + .013 * music.w) * strike + .07 * ratchet;
    f.offset.z = -.087 * strike + (.028 + .036 * music.z) * ratchet;
    f.shrink = .13 * strike;
    float cap = FieldBand(3.9 * dot(frac(tray.xy) - .5, frac(tray.xy) - .5));
    f.hue = .25 + .14 * carriage + .39 * strike + .20 * cap;
    f.glow = .25 + .23 * cap + .27 * strike + .13 * ratchet;
    return f;
}

// 86. Elevator
// Paired open lift cars climb the left shaft and descend on the right.
// Each end of the run rounds into a crossover without tilting the car.
FieldSample Accent86(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 shaft = q * float3(5, 1.875, 1.75) + float3(.5, .25, .5);
    float3 car = floor(shaft);
    float side = 4.0 * frac(.5 * car.x) - 1.0;
    float phase = frac(.09375 * t + frac(.5 + .125 * car.y + .0625 * (floor(.5 * car.x) - car.z)));
    float run = 4.0 * phase - 2.0;
    float turn = smoothstep(.68, 1.32, abs(run));
    float edge = abs(abs(run) - 1.0);
    float roundoff = max(0.0, .32 - edge);
    float height = sign(run) * (1.0 - edge - 1.5625 * roundoff * roundoff);
    f.offset.x = -side * (.144 + .056 * music.y) * turn;
    f.offset.y = -side * (.193 + .086 * music.x) * height;
    float bend = 4.0 * turn * (1.0 - turn);
    f.offset.z = -(.035 + .031 * music.w) * bend;
    float2 door = 2.0 * abs(frac(shaft.xy) - .5);
    float frame = smoothstep(.61, .85, max(door.x, door.y));
    float lintel = FieldBand(8.0 * (frac(shaft.y) - .89));
    f.hue = .41 + .27 * side * (1.0 - 2.0 * turn) + .17 * frame + .13 * lintel;
    f.glow = .18 + .28 * frame + (.19 + .14 * music.z) * lintel + .14 * bend;
    return f;
}

// 87. Gyroscope
// Small eccentric flyweights spin on inclined elliptical tracks.
// Their bearings precess more slowly, leaning the whole assembly on the bass.
FieldSample Accent87(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 stock = q * float3(2.75, 2, 2.75) + float3(.25, .55, .4);
    float3 hub = floor(stock);
    float2 p = frac(stock.xz) - .5;
    float phase = frac(.078125 * t) + frac(.0625 * (hub.x + hub.z) - .125 * hub.y);
    float2 bearing = FieldOrbit(phase);
    float2 weight = FieldOrbit(frac(.375 * t) + frac(.25 * (hub.x - hub.z) + .125 * hub.y));
    float h = .19 + .26 * music.x;
    float s = 2.0 * h / (1.0 + h * h);
    float c = 1.0 - h * s;
    float radius = .123 + .055 * music.y;
    float pivot = .039 + .018 * music.w;
    float radial = radius * c * weight.x + pivot * s;
    float lateral = radius * (.53 + .22 * music.z) * weight.y;
    f.offset.xz = radial * bearing + lateral * float2(-bearing.y, bearing.x);
    f.offset.y = -radius * s * weight.x + pivot * (c - 1.0);
    float rim = FieldBand(8.0 * (dot(p, p) - .14));
    float gilt = FieldBand(4.0 * (frac(stock.y) - .5));
    f.hue = .39 + .25 * weight.x + .17 * bearing.y * weight.y + .18 * rim;
    f.glow = .26 + .24 * rim + .22 * gilt + .16 * weight.y * weight.y;
    return f;
}

// 88. Drawbridge
// Twin bridge leaves pivot from their outer hinges. One chain takes up
// the slack first. The span rests open and settles onto the latch.
FieldSample Accent88(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(.8, 0, -.6);
    float3 up = float3(0, 1, 0);
    float3 grid = float3(dot(q, across), q.y, dot(q, float3(.6, 0, .8))) * float3(1.375, 7, .875) + .5;
    float3 bridge = floor(grid);
    float u = 2.0 * frac(grid.x) - 1.0;
    float right = step(0.0, u);
    float3 arm = (1.0 - 2.0 * right) * across;
    float run = .36363636 * (1.0 - abs(u));
    float deck = (frac(grid.y) - .5) * .14285714;
    float delay = (.026 + .054 * music.y) * right;
    float cycle = frac(.0625 * (bridge.x - bridge.z) + .03125 * bridge.y);
    float age = frac(frac(.109375 * t) + cycle - delay);
    float lift = smoothstep(.02, .30, age) - smoothstep(.55, .84, age);
    float latch = FieldBand(14.0 * (age - .90625));
    float h = (.212 + .17 * music.x) * lift + (.027 + .042 * music.w) * latch;
    float s = 2.0 * h / (1.0 + h * h);
    float c = -h * s;
    FieldShear(f, arm, c * run - s * deck, c * arm - s * up);
    FieldShear(f, up, s * run + c * deck, s * arm + c * up);
    float seam = FieldBand(5.5 * u);
    float pin = FieldBand(5.0 * (1.0 - abs(u)));
    f.hue = .14 + .41 * lift + .29 * seam + .11 * right;
    f.glow = .23 + .20 * lift + (.34 + .14 * music.z) * max(pin, seam) + .06 * latch;
    return f;
}

// 89. Windmill
// Four canvas sails catch a circling gust in succession. The broad
// vanes twist forward at their tips while the axle stays at rest.
FieldSample Accent89(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 mill = q * float3(.8125, .8125, .75) + float3(.3, .46, .5);
    float3 axle = floor(mill);
    float2 p = 2.0 * frac(mill.xy) - 1.0;
    float2 sail = abs(p.x) > abs(p.y) ? float2(sign(p.x), 0) : float2(0, sign(p.y));
    float arm = dot(p, sail);
    float hem = dot(p, float2(-sail.y, sail.x));
    float2 wind = FieldOrbit(frac(.21875 * t) + frac(.0625 * (axle.x + 2.0 * axle.y - axle.z)));
    float catchment = .5 + .5 * dot(sail, wind);
    float pull = catchment * catchment;
    float h = (.092 + .061 * music.x + .009 * music.w) * (1.65 * pull - .65);
    float s = 2.0 * h / (1.0 + h * h);
    float c = -h * s;
    float bow = -(.056 + .046 * music.y) * catchment;
    f.offset.xy = .61538462 * (c * p + s * float2(-p.y, p.x));
    f.offset.z = bow * arm;
    f.dx = float3(c, -s, 0);
    f.dy = float3(s, c, 0);
    f.dz.xy = 1.625 * bow * sail;
    float cloth = FieldBand(1.7 * (hem - .24 * arm));
    float spar = FieldBand(7.5 * hem);
    f.hue = .08 + .52 * catchment + .21 * cloth + .17 * spar;
    f.glow = .19 + .28 * pull + (.18 + .14 * music.z) * spar + .12 * cloth;
    return f;
}

// 90. Scissors
// Crossed steel struts pivot on a shared rivet. A sideways pull narrows
// each X vertically while keeping the length of both diagonals constant.
FieldSample Accent90(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(.96, 0, .28);
    float3 back = float3(-.28, 0, .96);
    float3 up = float3(0, 1, 0);
    float3 frame = float3(dot(q, across), q.y, dot(q, back)) * float3(.875, .875, 1.5) + float3(.23, .6, .5);
    float3 bay = floor(frame);
    float2 d = frac(frame.xy) - .5;
    float phase = frac(.25 * t) + frac(-.0625 * bay.x + .125 * bay.y + .25 * bay.z);
    float stroke = FieldSin(phase + .051 * music.y * FieldSin(phase + .25));
    float h = (.096 + .061 * music.x) * stroke;
    float s = 2.0 * h / (1.0 + h * h);
    float c = -h * s;
    float2 strain = float2(c + s, c - s);
    FieldShear(f, across, strain.x * d.x * 1.14285714, strain.x * across);
    FieldShear(f, up, strain.y * d.y * 1.14285714, strain.y * up);
    float brace = FieldBand(4.8 * (abs(d.x) - abs(d.y)));
    float pin = FieldBand(39.0 * dot(d, d));
    float overlap = 1.0 - 4.0 * frac(.5 * bay.z);
    f.offset += back * (overlap * (.028 + .036 * music.w) * s * s * 10.0);
    f.hue = .26 + .21 * stroke + .28 * brace + .22 * pin;
    f.glow = .19 + (.27 + .15 * music.z) * brace + .23 * pin + .11 * stroke * stroke;
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent81(q, t, music);
    else if (slot < 1.5) result = Accent82(q, t, music);
    else if (slot < 2.5) result = Accent83(q, t, music);
    else if (slot < 3.5) result = Accent84(q, t, music);
    else if (slot < 4.5) result = Accent85(q, t, music);
    else if (slot < 5.5) result = Accent86(q, t, music);
    else if (slot < 6.5) result = Accent87(q, t, music);
    else if (slot < 7.5) result = Accent88(q, t, music);
    else if (slot < 8.5) result = Accent89(q, t, music);
    else result = Accent90(q, t, music);
    return result;
}
#endif
