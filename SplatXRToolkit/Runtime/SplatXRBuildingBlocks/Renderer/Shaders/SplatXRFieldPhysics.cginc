#if defined(SPLATXR_FIELD_PHYSICS)
#define SPLATXR_ACCENT_ACTIVE

// Physics programs 151 to 160. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 151. Pinball
// A steel ball banks off two round bumpers and trips the opposite flippers.
// The two folded ramps share their turning points with the spring contacts.
FieldSample Accent151(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = .5 * q.xy + float2(.125, -.0625) * q.z + .5;
    float2 p = 2.0 * frac(grid) - 1.0;
    float beat = frac(.25 * t) + dot(floor(grid), float2(.3125, .15625));
    float bank = 4.0 * abs(frac(beat) - .5) - 1.0;
    float flip = 4.0 * abs(frac(beat + .25) - .5) - 1.0;
    float2 delta = p - float2(.53 * bank + .19 * flip, .76 * abs(bank) - .57);
    float ball = FieldBand(8.5 * dot(delta, delta));
    float roll = FieldBand(1.47 * (dot(delta, delta) - .22));
    float side = sign(p.x);
    float2 hub = float2(abs(p.x) - .72, p.y - .50);
    float edge = dot(hub, hub) - .075;
    float bumper = FieldBand(5.5 * edge) * (.24 + .76 * FieldBand(2.2 * (bank - side)));
    float arm = saturate(1.25 - 1.4 * abs(p.x));
    float bar = arm * saturate(9.0 * abs(p.x)) * FieldBand(3.6 * (p.y + .72 - .21 * arm));
    float kick = bar * (.18 + .82 * FieldBand(2.0 * (flip - side)));
    float3 table = float3(side * (.08 + .10 * music.x) * bumper,
        .11 * bumper + (.12 + .13 * music.y) * kick, -.09 * (bumper + kick));
    table += float3(.16 * delta, -.095) * (roll * (1.0 - bumper - kick));
    f.offset = lerp(table, float3(.04 * flip, .10 + .06 * music.w, -.16 - .075 * music.z), ball);
    f.hue = lerp(.08 + .49 * FieldBand(13.0 * edge) + .58 * bar + .17 * roll, .98, ball);
    f.glow = lerp(.14 + .53 * (bumper + kick) + .10 * bar + .10 * roll, .94, ball);
    return f;
}

// 152. Magnetic
// Tiny iron filings stretch along the difference of two softened pole fields.
// A travelling current draws them along the lines of magnetic flux.
FieldSample Accent152(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 center = floor(q * 8.0 + .5) * .125;
    float3 local = q - center;
    float3 p = 2.0 * frac(center * float3(.3125, .3125, .5) + .5) - 1.0;
    float sway = FieldSin(frac(.125 * t) + .078125 * center.z);
    float3 pole = float3(.43, .23 * sway, .16 * music.z);
    float3 a = p - pole;
    float3 b = p + pole;
    float ia = rsqrt(dot(a, a) + .048);
    float ib = rsqrt(dot(b, b) + .048);
    float3 force = a * (ia * ia * ia) - b * (ib * ib * ib);
    float3 axis = force * rsqrt(dot(force, force) + .024);
    float flux = dot(a * ia - b * ib, pole);
    float thread = FieldBand(1.48 * FieldSin(2.5 * flux));
    float surge = FieldSin(frac(.375 * t) + .33 * dot(p, pole) - .19 * flux);
    float slide = (.10 + .11 * music.x + .023 * music.w) * surge;
    float stretch = .51 + .39 * music.y;
    f.shrink = .19 + .15 * music.y;
    FieldShear(f, axis, stretch * (1.0 - f.shrink) * dot(local, axis) + slide, stretch * axis);
    f.offset -= f.shrink * local;
    f.hue = saturate(.47 + .17 * (ia - ib) + .11 * surge);
    f.glow = .16 + .46 * thread + .24 * abs(surge) + .08 * music.w;
    return f;
}

// 153. Elastic
// Four grips pull a hanging sheet along skew axes in alternating quarters.
// The bass loads its belly while opposite corners twist above and below it.
FieldSample Accent153(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 a = float3(.25, .075, .05);
    float3 b = float3(-.05, .09, .25);
    float u = FieldSin(dot(q, a));
    float v = FieldSin(dot(q, b));
    float3 du = FieldSlope(dot(q, a)) * a;
    float3 dv = FieldSlope(dot(q, b)) * b;
    float2 grip = FieldOrbit(frac(.125 * t));
    float pull = grip.x * (.60 + .40 * music.y);
    float draw = grip.y * (.55 + .45 * music.z);
    FieldShear(f, float3(.172, 0, -.048) * pull, u, du);
    FieldShear(f, float3(.048, 0, .172) * draw, v, dv);
    float loose = (1.0 - u * u) * (1.0 - v * v);
    float sag = (.148 + .12 * music.x) * (.70 + .30 * FieldSin(frac(.25 * t) - .18));
    float twist = (.08 + .04 * music.w) * FieldSin(frac(.0625 * t) + .12);
    float3 grad = 2.0 * sag * (u * (1.0 - v * v) * du + v * (1.0 - u * u) * dv);
    FieldShear(f, float3(0, 1, 0), twist * u * v - sag * loose, grad + twist * (v * du + u * dv));
    float knots = u * u * v * v;
    f.hue = .14 + .36 * (1.0 - loose) + .26 * knots + .16 * grip.x * u * v;
    f.glow = .16 + .46 * knots + .28 * FieldBand(5.0 * (loose - 2.0 * sag)) + .07 * abs(draw);
    return f;
}

// 154. Rope
// Three strand ridges wind around a sagging rope. Each team loads its own
// end first, straightening and countertwisting the braid under tension.
FieldSample Accent154(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = float3(.3125 * q.x + .05 * q.z, .75 * q.y - .12 * q.x, .75 * q.z + .15 * q.y) + .5;
    float3 p = 2.0 * frac(grid) - 1.0;
    float phase = frac(.1875 * t) + dot(floor(grid.yz), float2(.1875, .3125));
    float pull = FieldSin(phase);
    float load = abs(pull);
    float slack = (1.0 - p.x * p.x) * (1.0 - load);
    float r2 = dot(p.yz, p.yz);
    float rope = saturate(1.0 - .66 * r2);
    float2 lobes = p.yz * (4.0 * p.yz * p.yz - 3.0 * r2) * float2(1, -1);
    float2 turn = FieldOrbit(2.0 * p.x - .21 * pull);
    float braid = .47 * dot(lobes, turn) * rsqrt(r2 * r2 * r2 + .009);
    float strain = (.14 + .105 * music.x) * (.58 * pull + .42 * load * p.x);
    float radial = .16 * braid - (.05 + .06 * music.y) * load;
    float torque = (.035 + .055 * music.z) * pull;
    float2 bend = radial * p.yz + torque * float2(-p.z, p.y);
    bend.x -= (.13 + .045 * music.w) * slack;
    f.offset = rope * float3(strain, bend);
    f.shrink = .13 * rope * load;
    f.hue = .39 + .44 * braid + .25 * p.x * pull + .10 * load;
    f.glow = .15 + rope * (.28 + .42 * braid + .22 * load);
    return f;
}

// 155. Slinky
// A packet of spring turns walks forward, each turn lifting after its neighbour.
// The return stroke folds under the planted end and compresses the windings.
FieldSample Accent155(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(.875, .75, .875) + .5;
    float3 cell = floor(grid);
    float2 p = 2.0 * frac(grid.xz) - 1.0;
    float r2 = dot(p, p);
    float collar = saturate(1.42 - .78 * r2);
    float wire = 7.0 * frac(grid.y) + .23 * p.x - .13 * p.y;
    float turn = (floor(wire) + .5) * (1.0 / 7.0);
    float coil = frac(wire) - .5;
    float pulse = frac(.25 * t) - dot(cell, float3(.15625, .0625, -.1875));
    float age = frac(pulse - .32 * turn);
    float stride = smoothstep(.04, .44, age) - smoothstep(.59, .97, age);
    float arc = 4.0 * stride * (1.0 - stride);
    float roll = FieldSin(age);
    float hoop = FieldBand(2.0 * (r2 - .53));
    float tread = saturate(1.65 * dot(p, FieldOrbit(wire)) - .18) * hoop;
    float lift = (.115 + .063 * music.y) * roll - .037 * p.x;
    float yaw = (.034 + .059 * music.z) * FieldSin(.5 * turn + pulse);
    f.offset = collar * float3((.15 + .076 * music.x) * stride,
        arc * lift - (.026 + .019 * music.w) * coil, arc * yaw);
    f.shrink = .13 * arc * (1.0 - tread);
    f.hue = .10 + .35 * hoop + .34 * stride + .19 * tread;
    f.glow = .14 + .42 * tread + .22 * arc + .10 * hoop;
    return f;
}

// 156. Droplet
// A hanging drop pinches into a neck, tears away and accelerates downwards.
// On contact its outer parcels break into a crown and the stem recoils.
FieldSample Accent156(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(1.75, 1.25, 1.75) + .5;
    float3 p = frac(grid) - .5;
    float3 seed = FieldSeed(floor(grid));
    float age = frac(frac(.25 * t) + seed.x);
    float gather = smoothstep(.015, .30, age);
    float release = smoothstep(.31, .42, age);
    float fall = saturate((age - .34) * 3.125);
    float spray = saturate((age - .66) * 3.125);
    float crown = 4.0 * spray * (1.0 - spray);
    float drain = 1.0 - smoothstep(.73, .98, age);
    float stem = smoothstep(.04, .30, p.y);
    float neck = gather * (1.0 - release) * FieldBand(3.5 * (p.y - .16));
    float2 shard = .2 * floor(5.0 * p.xz + .5);
    float2 ray = shard * rsqrt(dot(shard, shard) + .014);
    float lip = FieldBand(4.0 * (dot(shard, shard) - .17));
    float2 squeeze = -p.xz * (.24 * neck + .084 * gather * drain);
    float descent = .055 * gather + (.108 + .088 * music.x) * fall * fall;
    float2 spread = ray * (.125 + .099 * music.y + .012 * music.w);
    float3 jet = float3(spread.x, (.056 + .099 * music.z) * lip, spread.y);
    float3 drop = float3(squeeze.x, -descent * drain, squeeze.y);
    f.offset = lerp(lerp(drop, jet, crown), float3(squeeze.x, .094 * release * drain, squeeze.y), stem);
    f.shrink = .21 * neck + .27 * crown * (1.0 - stem);
    f.hue = .14 + .42 * lip * (1.0 - stem) + .32 * max(neck, crown);
    f.glow = .16 + .26 * lip + .23 * gather * drain + .26 * crown * seed.z;
    return f;
}

// 157. Billiards
// A cue ball drives through a ten-ball rack. Each row passes the impact
// to the next before peeling off along a separate, slowing trajectory.
FieldSample Accent157(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = .5 * q.xy + float2(.125, -.0625) * q.z + float2(.5, .4375);
    float2 p = (frac(grid) - .5) * float2(4.25, 5.5);
    float2 rows = clamp(floor(1.1547 * (p.y + .50)) + float2(0, 1), 0.0, 3.0);
    float2 cols = clamp(floor(p.x + .5 * rows + .5), 0.0, rows) - .5 * rows;
    float2 sep = (p.x - cols) * (p.x - cols) + (p.y + .50 - .866025 * rows) * (p.y + .50 - .866025 * rows);
    float2 seat = sep.x < sep.y ? float2(cols.x, rows.x) : float2(cols.y, rows.y);
    float cue = p.y < -1.25 ? 1.0 : 0.0;
    float2 center = float2(seat.x, .866025 * seat.y - .50 - 1.5 * cue);
    float2 d = p - center;
    float ball = saturate(1.54 - 3.8 * dot(d, d));
    float age = frac(frac(.125 * t) + dot(floor(grid), float2(.3125, -.1875)));
    float shot = smoothstep(.04, .30, age);
    float travel = saturate((age - .30 - .037 * seat.y) * 2.85);
    float roll = travel * (2.0 - travel);
    float settle = 1.0 - smoothstep(.76, .995, age);
    float spin = FieldSin(.34 * seat.x + .18 * seat.y + .08);
    float3 path = float3(seat.x * (1.1 + .83 * music.y), .48 + .28 * seat.y, spin * (.24 + .59 * music.z));
    path *= rsqrt(dot(path, path) + .005);
    float3 scatter = path * ((.16 + .10 * music.x + .03 * music.w) * roll);
    float3 rebound = float3(.095 * spin * roll, (.14 + .07 * music.x) * shot - .32 * roll, -.05 * roll);
    float shock = FieldBand(4.4 * (age - .42 - .043 * p.y));
    f.offset = lerp(float3(.047 * p, -.115) * shock, lerp(scatter, rebound, cue) * settle, ball);
    f.shrink = .11 * roll * settle * ball;
    f.hue = lerp(.13 + ball * (.35 + .29 * spin), .15 + .84 * ball, cue);
    float2 lamp = d - float2(-.15, .16);
    f.glow = .15 + lerp(.19 * shock, .23 + .20 * roll * settle + .38 * FieldBand(15.0 * dot(lamp, lamp)), ball);
    return f;
}

// 158. TarPit
FieldSample Accent158(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    // Two air pockets crawl under one skin. Each clock follows its moving cell.
    float2 sheet = q.xy + float2(.25, -.25) * q.z;
    float2 big = .5 * sheet, smallCell = .75 * sheet;
    float2 a = frac(big) + .5 - float2(.175 * FieldSin(.125 * t + .625), .14 * FieldSin(.21875 * t + .125));
    float2 b = frac(smallCell) + .5 - float2(.25, .16) * FieldOrbit(.4375 - .1875 * t);
    float2 keyA = floor(big) + floor(a), keyB = floor(smallCell) + floor(b);
    float2 phase = float2(dot(keyA, float2(.3125, -.1875)), dot(keyB, float2(-.15625, .375)));
    float2 age = frac(float2(.1875, .25) * t + float2(.3125, .0625) + phase);
    float2 x = 2.0 * frac(float2(a.x, b.x)) - 1.0;
    float2 y = 2.0 * frac(float2(a.y, b.y)) - 1.0;
    float2 r2 = x * x + y * y;
    float2 skin = saturate(1.0 - r2);
    float2 rise = smoothstep(0.0, .49, age);
    float2 tear = smoothstep(.49, .65, age);
    float2 seal = smoothstep(.67, .97, age);
    float2 hold = rise * (1.0 - smoothstep(.65, 1.0, age));
    // The lip spreads as the roof caves in. The two rims wind back in opposite directions.
    float2 stretch = (.255 + .105 * music.y) * rise + (.14 + .095 * music.w) * tear - .78 * seal;
    float2 wind = float2(1.0, -1.0) * (.11 + .10 * music.z) * (.8 - 1.6 * tear);
    float2 push = x * stretch - y * wind;
    float2 pull = y * stretch + x * wind;
    float2 lip = (.75 + .13 * music.w) * tear;
    float2 pit = (.12 + .053 * music.x) * (2.0 * tear - 1.0) - r2 * lip;
    float2 weight = float2(1.0, .52) * hold * skin;
    float2 film = weight * skin;
    f.offset = float3(dot(film, push), dot(film, pull), dot(film, pit));
    float2 edge = 6.75 * film * r2 * tear;
    f.hue = .07 + dot(film, float2(.41, .32)) + dot(edge, float2(.44, .31));
    f.glow = .12 + dot(film, float2(.35, .29)) + dot(edge, float2(.47, .28));
    // Chain rule for the two sheet coordinates. Both slopes vanish at every cell edge.
    float3 u = float3(1.0, 0.0, .25), v = float3(0.0, 1.0, -.25);
    float2 scaleUV = float2(1.0, 1.5);
    float2 slope = -4.0 * scaleUV * weight;
    float2 roll = scaleUV * film;
    float2 depth = slope * pit - 2.0 * roll * lip;
    f.dx = u * (dot(roll, stretch) + dot(slope * x, push)) + v * (dot(slope * y, push) - dot(roll, wind));
    f.dy = u * (dot(roll, wind) + dot(slope * x, pull)) + v * (dot(slope * y, pull) + dot(roll, stretch));
    f.dz = u * dot(depth, x) + v * dot(depth, y);
    return f;
}

// 159. Compass
// Opposite needle tips snap between eight headings over a fixed bezel.
// A damped overshoot and a small out-of-plane tilt follow each detent.
FieldSample Accent159(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(2.6875, 2.6875, 2.0) + .5;
    float3 cell = floor(grid);
    float2 p = 2.0 * frac(grid.xy) - 1.0;
    float r2 = dot(p, p);
    float disc = r2 < .87 ? 1.0 : 0.0;
    float sense = 1.0 - 4.0 * frac(.5 * (cell.x + cell.y));
    float beat = 8.0 * frac(frac(.0625 * t) + dot(cell, float3(.0234375, -.03125, .046875)));
    float age = frac(beat);
    float latch = smoothstep(.02, .42 - .13 * music.x, age);
    float recoil = (.08 + .18 * music.y) * FieldBand(5.0 * (age - .46)) - .07 * FieldBand(6.0 * (age - .72));
    float swing = 2.0 - abs(4.0 - floor(beat)) + (beat < 4.0 ? 1.0 : -1.0) * (latch + recoil);
    float2 dir = FieldOrbit(.125 * sense * swing);
    dir *= rsqrt(max(dot(dir, dir), .00001));
    float tilt = (.038 + .052 * music.z) * FieldSin(age) * sense;
    f.dx = disc * float3(dir.x - 1.0, -dir.y, 0);
    f.dy = disc * float3(dir.y, dir.x - 1.0, 0);
    f.dz = disc * float3(5.375 * tilt, 0, 0);
    f.offset = float3(dot(f.dx.xy, p), dot(f.dy.xy, p), dot(f.dz.xy, p)) * (1.0 / 5.375);
    float needle = saturate(2.8 - 2.35 * abs(p.x) - 7.0 * abs(p.y)) * disc;
    float tick = min(min(abs(p.x), abs(p.y)), abs(abs(p.x) - abs(p.y)));
    float bezel = FieldBand(6.0 * (r2 - 1.04)) * FieldBand(9.0 * tick);
    f.hue = .5 + .48 * needle * clamp(6.0 * p.x, -1.0, 1.0);
    f.glow = .15 + .51 * needle + .37 * bezel + .29 * music.w * abs(recoil);
    return f;
}

// 160. Sailboat
// Staggered boats heel into a crosswind. Each tapered bow throws a pair
// of curling wake crests outward along a widening V.
FieldSample Accent160(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float along = dot(q, float3(.1875, .0625, .140625));
    float lane = dot(q, float3(-.1875, .125, .25)) + .5;
    float boat = floor(lane);
    float speed = .125 + .0625 * frac(.5 * boat);
    float trail = frac(frac(speed * t) + .3125 * boat - along + .18) - .18;
    float wind = FieldSin(frac(.0625 * t) + .15625 * boat);
    float bow = smoothstep(-.09, .035, trail);
    float hull = bow * (1.0 - smoothstep(.16, .40, trail));
    float beam = .062 + .119 * smoothstep(-.03, .17, trail);
    float crosswind = frac(lane) - .5 + .063 * wind * hull;
    float keel = hull * FieldBand(crosswind / beam);
    float flank = abs(crosswind) - .43 * trail;
    float wash = bow * (1.0 - smoothstep(.51, .78, trail));
    float wake = wash * FieldBand(6.5 * flank);
    float trough = wash * FieldBand(3.1 * crosswind);
    float wave = FieldSin(4.0 * trail - 1.6 * abs(crosswind));
    float heel = clamp(5.0 * crosswind, -1.0, 1.0) * wind;
    float3 prow = float3(.13 + .083 * music.x, .043 + .115 * heel, .096);
    float3 port = float3(-.6, 0, .8) * clamp(10.0 * crosswind, -1.0, 1.0);
    float3 spray = port * (.10 + .09 * music.y) + float3(0, .08 + (.054 + .079 * music.z) * wave, 0);
    f.offset = lerp(lerp(float3(0, -.125, .05) * trough, spray, wake), prow, keel);
    f.hue = .08 + .44 * wake + .42 * keel;
    f.glow = .16 + .27 * keel + wake * (.30 + .16 * wave + .08 * music.w) - .06 * trough;
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent151(q, t, music);
    else if (slot < 1.5) result = Accent152(q, t, music);
    else if (slot < 2.5) result = Accent153(q, t, music);
    else if (slot < 3.5) result = Accent154(q, t, music);
    else if (slot < 4.5) result = Accent155(q, t, music);
    else if (slot < 5.5) result = Accent156(q, t, music);
    else if (slot < 6.5) result = Accent157(q, t, music);
    else if (slot < 7.5) result = Accent158(q, t, music);
    else if (slot < 8.5) result = Accent159(q, t, music);
    else result = Accent160(q, t, music);
    return result;
}
#endif
