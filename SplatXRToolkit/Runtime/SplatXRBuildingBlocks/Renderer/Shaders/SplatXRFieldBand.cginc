#if defined(SPLATXR_FIELD_BAND)
#define SPLATXR_ACCENT_ACTIVE

// Band programs 121 to 130. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 121. Strings
// A bank of taut strings shares fixed bridges. The fundamental bows sideways,
// while a faster partial travels in depth without moving either bridge.
FieldSample Accent121(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float wire = 3.0 * q.x + 1.75 * q.z + .5;
    float phase = frac(.1875 * floor(wire)) + frac(.375 * t);
    float u = .3125 * q.y + .25;
    float belly = FieldSin(u);
    float slope = .3125 * FieldSlope(u);
    float swing = (.108 + .094 * music.x + .028 * music.w) * FieldSin(phase);
    float overtone = 2.0 * phase - frac(1.5 * u);
    float depth = .035 + .074 * music.y + .033 * music.z;
    float tremor = depth * FieldSin(overtone);
    float bend = slope * tremor - .46875 * belly * depth * FieldSlope(overtone);
    FieldShear(f, float3(.8, 0, .6), belly * swing, float3(0, slope * swing, 0));
    FieldShear(f, float3(-.6, 0, .8), belly * tremor, float3(0, bend, 0));
    float filament = FieldBand(3.0 * (frac(wire) - .5));
    float glint = filament * (.5 + .5 * FieldSin(overtone + .25));
    f.hue = .13 + .35 * abs(belly) + .49 * glint;
    f.glow = .15 + .27 * filament + .24 * abs(belly) + .32 * glint;
    return f;
}

// 122. Drumsticks
// Paired mallets alternate over tuned bars. The grips stay high as the heads
// converge on impact, then the bars flex down and kick the mallets apart.
FieldSample Accent122(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float twin = 1.125 * q.x + .25 * q.z + .25;
    float rack = .875 * q.y - .25 * q.z + .35;
    float side = 2.0 * step(.5, frac(twin)) - 1.0;
    float h = frac(rack);
    float bar = 1.0 - step(.23, h);
    float lever = saturate((1.0 - h) * 1.2987);
    float delay = frac(.125 * (floor(twin) - floor(rack)) + .25 * side);
    float cycle = .5 * t - delay;
    float strike = FieldBand(2.85 * (frac(cycle + .5) - .5));
    float bounce = FieldBand(3.7 * (frac(cycle + .25) - .5));
    float kick = (.124 + .072 * music.y) * (1.0 - strike) + (.024 + .037 * music.w) * bounce;
    float hit = (.053 + .082 * music.x) * strike;
    float flex = hit - .042 * music.z * bounce;
    float swing = side * (.087 * (1.0 - strike) - .037 * strike);
    float3 mallet = float3(swing, kick - hit, .35 * hit - .29 * kick) * (1.0 - bar);
    FieldShear(f, mallet, lever, 1.2987 * float3(0, -.875, .25));
    f.offset += float3(0, -flex, .35 * flex) * bar;
    float head = FieldBand((h - .32) * 7.0) * (1.0 - bar);
    float inlay = FieldBand((h - .14) * 12.0);
    f.hue = .18 + .12 * side + .31 * bar + .36 * max(head, inlay) + .27 * strike * head;
    f.glow = .16 + .22 * bar + .24 * head + .27 * strike + .09 * inlay;
    return f;
}

// 123. Bell
// A delayed clapper swings inside each flared cup. Only the struck side of
// the lip lights up, just as the clapper catches the returning bell.
FieldSample Accent123(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(1, .8125, 1) + float3(.5, .28, .5);
    float3 cell = floor(grid);
    float2 p = frac(grid.xz) - .5;
    float hang = 1.0 - frac(grid.y);
    float radius = sqrt(dot(p, p) + .0004);
    float mouth = .16 + .285 * hang * hang;
    float brass = FieldBand((radius - mouth) * 9.0);
    float tongue = FieldBand(radius * (4.72 - 1.82 * hang)) * saturate(2.4 * hang);
    float phase = frac(.25 * t) + frac(dot(cell, float3(.25, .125, -.1875)));
    float cup = (.133 + .091 * music.x) * FieldSin(phase);
    float clapper = (.123 + .126 * music.y + .038 * music.w) * FieldSin(phase - .29 - .05 * music.z);
    float swing = hang * lerp(cup, clapper, tongue);
    float lean = sign(frac(.5 * (cell.x + cell.z)) - .25);
    f.offset = float3(.92 * swing, .64 * swing * swing, .39 * lean * swing);
    float rim = brass * smoothstep(.60, .94, hang);
    float touch = saturate((clapper - cup) * (p.x + .42 * lean * p.y) * 8.0);
    f.hue = saturate(.10 + .29 * brass + .33 * tongue + .59 * rim * touch);
    f.glow = saturate(.16 + .28 * brass + .24 * tongue + (.39 + .12 * music.w) * rim * touch);
    return f;
}

// 124. Breath
// Compact jets flare into soft cones. A coherent core outruns the edges,
// which break up into small suspended tufts as the pressure falls away.
FieldSample Accent124(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 nozzle = float3(.8, .6, 0);
    float3 up = float3(-.6, .8, 0);
    float run = .375 * dot(nozzle, q) + .47;
    float2 crossflow = float2(dot(up, q), q.z) * .625 + .5;
    float2 p = frac(crossflow) - .5;
    float age = frac(run);
    float width = .28 + age * (.38 + .16 * music.x);
    float cone = saturate(1.0 - dot(p, p) / (width * width));
    float3 tuft = FieldSeed(floor(q * 6.0));
    float delay = frac(dot(floor(crossflow), float2(.25, -.1875)));
    float pulse = FieldSin(frac(.25 * t) - .5 * age + delay - .13 * age * tuft.x);
    float push = (.59 + .41 * pulse) * cone * (1.0 - .31 * age * tuft.y);
    float2 outflow = p * rsqrt(dot(p, p) + .007);
    float spread = age * (.137 + .117 * music.y + .031 * music.z);
    float speed = (.183 + .095 * music.w) * (1.0 - .72 * age);
    f.offset = push * (speed * nozzle + spread * (outflow.x * up + float3(0, 0, outflow.y)));
    f.shrink = age * push * (.16 + .18 * tuft.z);
    f.hue = .13 + .47 * age + .34 * push;
    f.glow = .15 + .32 * cone + .34 * push + .15 * age * tuft.z;
    return f;
}

// 125. Bow
// A diagonal bow grips several strings at once, drawing them slowly to one
// side. They slip back under the hair and ring briefly after release.
FieldSample Accent125(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float lane = 3.75 * q.x - 1.5 * q.z + .5;
    float rail = floor(lane);
    float v = .4375 * q.y + .5;
    float along = 2.0 * frac(v) - 1.0;
    float arch = 1.0 - along * along;
    float delay = frac(.046875 * rail - .125 * floor(v));
    float age = frac(.25 * t - delay);
    float grip = .69 + .11 * music.y;
    float stick = smoothstep(0.0, grip, age);
    float slip = smoothstep(grip, 1.0, age);
    float draw = 2.0 * (stick - slip) - 1.0;
    float release = 4.0 * slip * (1.0 - slip);
    float drag = (.135 + .068 * music.x + .042 * music.w) * draw;
    float resin = release * (.067 + .075 * music.z);
    float3 pull = float3(.8 * drag + .6 * resin, 0, -.6 * drag + .8 * resin);
    FieldShear(f, pull, arch, float3(0, -1.75 * along, 0));
    float hair = FieldBand(3.2 * (along - .38 * draw));
    float silk = FieldBand(3.0 * (frac(lane) - .5));
    f.hue = .29 + .19 * draw + .34 * hair + .14 * silk;
    f.glow = .16 + .31 * hair + .21 * silk + .24 * release;
    return f;
}

// 126. Keys
// Short raised keys nest in groups of two and three between the long keys.
// Each pivots from its own back edge as the pressure walks across the bank.
FieldSample Accent126(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 along = float3(0, -.6, .8);
    float3 down = float3(0, -.8, -.6);
    float u = 3.5 * q.x + .5;
    float bank = dot(along, q) + .47;
    float arm = frac(bank);
    float gap = floor(u + .5);
    float slot = gap - 7.0 * floor(gap / 7.0);
    float raised = step(.5, slot) * step(.5, abs(slot - 3.0));
    float black = raised * step(abs(u - gap), .24) * step(arm, .62);
    float key = lerp(floor(u), gap - .5, black);
    float delay = frac(.125 * key + .25 * floor(bank));
    float phase = frac(.25 * t - delay + .5) - .5;
    float press = FieldBand(phase * (3.15 + .72 * black));
    float force = lerp(music.x, music.y, black);
    float bend = (.083 + .047 * force + .018 * music.w) * press;
    float tilt = 2.0 * bend / (1.0 + bend * bend);
    FieldShear(f, down - bend * along, arm * tilt, tilt * along);
    f.offset -= down * black * (.048 + .043 * music.z);
    float tip = FieldBand((arm - (.94 - .38 * black)) * 14.0);
    f.hue = lerp(.55, .08, black) + .31 * press + .12 * tip;
    f.glow = .34 - .19 * black + .29 * press + .24 * tip;
    return f;
}

// 127. Reed
// Paired reeds bend away from a narrow slit. Pressure opens the free ends
// first, leaving both roots attached while treble curls the inner edges.
FieldSample Accent127(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(.9375, 0, .25);
    float3 up = float3(0, .8125, -.3125);
    float pair = dot(across, q) + .5;
    float reed = dot(up, q) + .64;
    float h = frac(reed);
    float u = frac(pair) - .5;
    float side = 2.0 * step(0.0, u) - 1.0;
    float flex = h * (1.86 - .86 * h);
    float edge = 1.0 - 1.38 * abs(u);
    float phase = frac(.5 * t) + frac(.1875 * floor(pair) + .25 * floor(reed));
    float breath = .55 + .45 * FieldSin(phase);
    float gap = (.117 + .073 * music.x + .042 * music.w) * breath;
    float curl = (.053 + .081 * music.z) * FieldSin(phase + .23);
    float3 bend = float3(side * gap, -(.13 + .24 * music.y) * gap, curl);
    float3 slope = edge * (1.86 - 1.72 * h) * up - 1.38 * side * flex * across;
    FieldShear(f, bend, edge * flex, slope);
    float slit = FieldBand(u * (9.0 - 4.0 * h));
    f.hue = .11 + .42 * h + .42 * slit * breath;
    f.glow = .15 + .22 * edge + .27 * flex * breath + .31 * slit;
    return f;
}

// 128. Vinyl
// Adjacent record grooves scrub in opposite directions while the travelling stylus presses inward.
FieldSample Accent128(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 up = float3(0, .8, .6);
    float3 normal = float3(0, -.6, .8);
    float3 p = float3(q.x, 0, 0) + up * dot(up, q);
    float inv = rsqrt(dot(p, p) + .09);
    float r = rcp(inv);
    float3 radial = p * inv;
    float2 dial = .94 * FieldOrbit(frac(.125 * t));
    float3 arm = float3(dial.x, 0, 0) + dial.y * up;
    float facing = dot(arm, radial);
    float bearing = 2.1 * (1.0 - facing);
    float track = 3.2 * (frac(.3125 * r - frac(.0625 * t) + .5) - .5);
    float tip = saturate(1.0 - bearing * bearing - track * track);
    float3 slope = 2.1 * bearing * inv * (arm - facing * radial) - track * radial;
    float press = .117 + .043 * music.x + .021 * music.w;
    float drag = .029 + .031 * music.z;
    FieldShear(f, normal * press + arm * drag, tip * tip, 4.0 * tip * slope);
    float groove = 1.125 * r;
    float turn = frac(.25 * t) - .3125 * r;
    float ride = .5 + .5 * FieldSin(turn);
    float gain = .066 + .045 * music.y;
    float lip = gain * (.63 + .37 * ride);
    float ripple = 1.125 * lip * FieldSlope(groove) - .0578125 * gain * FieldSlope(turn) * FieldSin(groove);
    FieldShear(f, normal, lip * FieldSin(groove), ripple * radial);
    float3 tangent = cross(normal, radial);
    float scratch = .3125 * t + .115 * FieldSin(.5 * t) - .46 * r;
    float amount = .177 + .105 * music.x;
    float slip = amount * FieldSin(scratch);
    FieldShear(f, tangent, slip, (-.46 * amount * FieldSlope(scratch)) * radial);
    float a = slip * inv;
    f.dx += a * (float3(0, -.8, -.6) - tangent.x * radial);
    f.dy += a * (float3(.8, 0, 0) - tangent.y * radial);
    f.dz += a * (float3(.6, 0, 0) - tangent.z * radial);
    f.hue = .25 + .20 * FieldSin(groove) + .52 * tip;
    f.glow = .34 + .17 * FieldSin(groove + .18) + .09 * ride + .37 * tip;
    return f;
}

// 129. Conductor
// A baton marks four connected gestures: down, in, out and up.
// The hand makes a short turn while the long tip traces the full figure.
FieldSample Accent129(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float baton = .875 * q.y + .375 * q.x + .625;
    float bundle = .6875 * q.x - .375 * q.z + .5;
    float reach = frac(baton);
    float delay = frac(.1875 * floor(bundle) + .125 * floor(baton));
    float age = 4.0 * frac(.25 * t - delay);
    float4 span = abs(age - float4(0, 1, 2, 3));
    float4 w = saturate(1.0 - min(span, 4.0 - span));
    w = w * w * (3.0 - 2.0 * w);
    float sweep = .151 + .105 * music.y;
    float drop = .16 + .073 * music.x + .04 * music.w;
    float x = sweep * (w.z - .53 * w.y - .23 * w.w);
    float y = .19 * w.w - drop * w.x + .053 * (w.y - w.z);
    float z = (.041 + .061 * music.z) * (w.x + w.y - w.z - w.w);
    FieldShear(f, float3(x, y, z), .21 + .79 * reach, .79 * float3(.375, .875, 0));
    float tip = smoothstep(.74, .96, reach);
    float staff = FieldBand((frac(bundle) - .5) * 4.0);
    f.hue = .43 + .26 * (w.z - w.y) + .28 * tip;
    f.glow = .16 + .26 * staff + .31 * tip + .18 * w.x;
    return f;
}

// 130. Orchestra
// Three sections share curved tiers. A low rising call on the left passes
// through the center bows to the bright outer fan, then all three answer.
FieldSample Accent130(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 stage = float2(q.x, .48 * q.z + .42);
    float radius = sqrt(dot(stage, stage) + .09);
    float seat = 1.375 * radius + .375 * q.y;
    float row = floor(seat);
    float angle = stage.x / radius;
    float left = 1.0 - step(-.31, angle);
    float right = step(.31, angle);
    float center = 1.0 - left - right;
    float phase = frac(.125 * t) - frac(.03125 * row);
    float cue = phase - .25 * (center + 2.0 * right);
    float call = FieldBand(3.65 * (frac(cue + .5) - .5));
    float reply = FieldBand(4.1 * (frac(phase - .25) - .5));
    float level = .15 + .85 * max(call, reply);
    float low = left * (.145 + .123 * music.x);
    float bow = center * (.154 + .117 * music.y) * FieldSin(phase * 2.0 + .22);
    float fan = right * (.144 + .128 * music.z);
    f.offset = level * float3(.26 * low + bow + .84 * fan, low + .49 * fan, -.31 * bow - .32 * fan);
    float footlight = FieldBand((frac(seat) - .22) * 5.0);
    f.hue = .08 + .36 * center + .73 * right + .16 * reply;
    f.glow = .16 + .37 * level + .21 * footlight + (.08 + .12 * music.w) * reply;
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent121(q, t, music);
    else if (slot < 1.5) result = Accent122(q, t, music);
    else if (slot < 2.5) result = Accent123(q, t, music);
    else if (slot < 3.5) result = Accent124(q, t, music);
    else if (slot < 4.5) result = Accent125(q, t, music);
    else if (slot < 5.5) result = Accent126(q, t, music);
    else if (slot < 6.5) result = Accent127(q, t, music);
    else if (slot < 7.5) result = Accent128(q, t, music);
    else if (slot < 8.5) result = Accent129(q, t, music);
    else result = Accent130(q, t, music);
    return result;
}
#endif
