#if defined(SPLATXR_FIELD_ILLUSION)
#define SPLATXR_ACCENT_ACTIVE

// Illusion programs 131 to 140. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 131. Kaleidoscope
// Kaleidoscope. Three mirror axes fold each hexagon into six copies of a shard.
// The cuts follow separate orbits, with a bright line along each silvered edge.
FieldSample Accent131(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 p = (q.xy + float2(.29, -.17) * q.z) * float2(.72, .4156922);
    float2 a = (frac(p + .5) - .5) * float2(1, 1.7320508);
    float2 b = (frac(p) - .5) * float2(1, 1.7320508);
    float2 d = dot(a, a) < dot(b, b) ? a : b;
    float2 axis = d.x >= .5773503 * abs(d.y) ? float2(1, 0) : float2(-.5, d.y < 0.0 ? -.8660254 : .8660254);
    float2 side = float2(-axis.y, axis.x);
    side *= dot(side, d) < 0.0 ? -1.0 : 1.0;
    float2 shard = float2(dot(axis, d), dot(side, d));
    float cut = 4.25 * shard.x + 1.45 * shard.y;
    float pieces = floor(cut) + smoothstep(.33, .67, frac(cut));
    float2 center = p - d * float2(1, .5773503);
    float phase = frac(.125 * t) + dot(center, float2(.10, -.14)) + .1875 * pieces;
    float2 turn = FieldOrbit(phase);
    float seam = FieldBand(19.0 * min(shard.y, .8660254 * shard.x - .5 * shard.y));
    float facet = FieldBand(2.0 * (frac(cut) - .5));
    float border = saturate(6.2 * (.5 - max(abs(d.x), dot(abs(d), float2(.5, .8660254)))));
    float2 arms = saturate(3.55 * float2(shard.x - .5773503 * shard.y, 1.1547005 * shard.y));
    float2 hinge = arms * turn * (float2(.102, .085) + float2(.105, .11) * music.xy);
    float2 move = axis * hinge.x + (.5 * axis + .8660254 * side) * hinge.y;
    f.offset = border * float3(move, (.052 + .059 * music.w) * FieldSin(2.0 * phase + .11 * q.z));
    f.shrink = border * (.024 + .058 * abs(turn.y));
    float silver = saturate(3.9 * border);
    f.hue = lerp(.09, lerp(.43 + .37 * turn.y + .14 * facet, .97, seam), silver);
    f.glow = .08 + silver * (.14 + .18 * facet + .14 * turn.x + (.26 + .12 * music.z) * seam);
    return f;
}

// 132. Infinity
// Infinity. Project a strip onto the half-angle line of a revolving hoop.
// After one lap the line has flipped, so both faces share one continuous seam.
FieldSample Accent132(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.40, .49) * (q.xy + float2(-.23, .14) * q.z) + float2(.741, .624);
    float2 p = frac(grid) - .5;
    float r = sqrt(dot(p, p) + .0004);
    float2 n = p / r;
    float phase = frac(.0625 * t) + dot(floor(grid), float2(.1875, -.125)) + .07 * q.z;
    float2 rim = .94 * FieldOrbit(phase);
    float2 twist = float2(dot(n, rim), n.y * rim.x - n.x * rim.y);
    float width = .0036 + .0136 * (1.0 + twist.x);
    float span = (r - .275 + .046 * twist.y * FieldSin(.41 * q.z + .08 * q.x)) * rsqrt(width);
    float silk = saturate(2.4 * (1.0 - span * span));
    float2 sweep = FieldOrbit(2.0 * phase + .17);
    float2 drive = sweep * (.111 + .061 * music.xy);
    float2 reflected = float2(dot(twist, drive), twist.y * drive.x - twist.x * drive.y);
    float2 roll = .5 * (drive + reflected) + span * float2(.030 * (twist.x - 1.0), .059 * twist.y);
    float2 drift = float2(-n.y, n.x) * (.068 + .033 * music.w) * sweep.y;
    f.offset = silk * float3(n * roll.x + drift, roll.y);
    float hem = FieldBand(6.0 * (abs(span) - .76));
    f.hue = .035 + silk * (.51 + .34 * twist.y + .19 * span * twist.x);
    f.glow = .14 + silk * (.32 + .17 * twist.x) + (.24 + .12 * music.z) * hem;
    return f;
}

// 133. Hypnotic
// Hypnosis. Alternating black and acid discs trade width, then tip out of plane.
// Follow both the moving edges and the tilt of each disc in the Gaussian basis.
FieldSample Accent133(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 right = float3(.96, 0, .28);
    float3 front = float3(-.28, 0, .96);
    float3 p = right * dot(q, right) + float3(0, q.y, 0);
    float inv = rsqrt(dot(p, p) + .056);
    float3 n = p * inv;
    float band = .58 / inv;
    float rate = frac(.1875 * t) - .075 * dot(q, front);
    float2 ring = FieldOrbit(band);
    float2 rock = FieldOrbit(rate);
    float swell = .091 + .073 * music.x;
    float pitch = .096 + .106 * music.y;
    float grow = swell * ring.y * rock.y;
    float tip = pitch * ring.x * rock.x;
    float3 dg = swell * (.58 * FieldSlope(band) * rock.y * n - .075 * FieldSlope(rate) * ring.y * front);
    float3 dt = pitch * (.58 * FieldSlope(band + .25) * rock.x * n - .075 * FieldSlope(rate + .25) * ring.x * front);
    float3 ny = inv * (float3(0, 1, 0) - n.y * n);
    FieldShear(f, n, grow, dg);
    FieldShear(f, front, tip * n.y, dt * n.y + tip * ny);
    f.dx += grow * inv * (right.x * right - n.x * n);
    f.dy += grow * ny;
    f.dz += grow * inv * (right.z * right - n.z * n);
    float disc = smoothstep(-.30, .30, ring.x + .37 * rock.y);
    f.hue = .025 + disc * (.68 + .23 * rock.x * n.y);
    f.glow = .09 + disc * (.43 + .11 * music.z + .16 * abs(ring.y));
    return f;
}

// 134. OpTunnel
// Vanishing point. Each skew rectangle recedes toward its own displaced center.
// Adjacent frames are one eighth of a turn apart on the way down the shaft.
FieldSample Accent134(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 p = q.xy + float2(.26, -.19) * q.z + float2(-.17, .11);
    float2 reach = abs(p) * float2(.89, 1.18) + p * float2(.17, -.26);
    float rung = 1.64 * max(reach.x, reach.y);
    float2 outward = p * (.5 / max(.31, max(abs(p.x), abs(p.y))));
    float stepDepth = floor(rung) + smoothstep(.72, 1.0, frac(rung));
    float phase = frac(.25 * t) + .125 * stepDepth - .083 * q.z;
    float2 dolly = FieldOrbit(phase);
    float edge = FieldBand(3.1 * (frac(rung) - .47));
    float plate = .41 + .59 * edge;
    float2 drift = (.143 + .115 * music.y) * outward * dolly.x - float2(.048, -.034) * dolly.y;
    f.offset = plate * float3(drift, (.112 + .099 * music.x) * dolly.y);
    f.shrink = .075 * plate * (1.0 + dolly.y);
    float corner = FieldBand(6.7 * (reach.x - reach.y));
    f.hue = .19 + .42 * edge + .155 * dolly.x + .22 * corner;
    f.glow = .105 + edge * (.57 + .14 * dolly.y) + corner * (.079 + .089 * music.z);
    return f;
}

// 135. Prism
// Prism. Five narrow lanes converge into one beam before the glass.
// The outer rays leave at different angles and peel apart in depth.
FieldSample Accent135(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 along = float3(.39, 0, .15);
    float3 across = float3(-.24, 1.27, .23);
    float glass = frac(dot(q, along) + .48);
    float v = frac(dot(q, across) + .5) - .5;
    float3 slope = -.17 * across - .29 * along;
    float phase = frac(.15625 * t) + dot(q, slope) + .125;
    float u = 2.8 * (glass - .575 - .061 * FieldSin(phase + .25));
    float ramp = saturate(1.0 - u * u);
    float split = ramp * ramp;
    float3 fan = -11.2 * u * ramp * (along - .061 * FieldSlope(phase + .25) * slope);
    float start = -.042 - .031 * music.z;
    float span = .040 + .032 * music.x - start;
    float spread = start + span * split;
    float ray = FieldSin(v);
    float3 tilt = FieldSlope(v) * across * spread + ray * span * fan;
    FieldShear(f, float3(0, 1, .57), ray * spread, tilt);
    FieldRipple(f, float3(1, .189, -.49) * (.112 + .075 * music.y), phase, slope);
    float pitch = .041 + .160 * split;
    float channel = clamp(v / pitch, -2.0, 2.0);
    float filament = FieldBand(17.0 * (v - floor(channel + .5) * pitch));
    f.hue = lerp(.13 + .13 * split, .5 + .24 * channel * split, filament);
    f.glow = .10 + (.49 + .14 * FieldSin(phase)) * filament + .22 * FieldBand(5.2 * (glass - .28));
    return f;
}

// 136. Truchet
// Truchet. Paired quarter circles connect even across a change of curvature.
// Checkerboard parity carries the tangent and the pulse across every joint.
FieldSample Accent136(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 tile = 1.18 * (q.xy + float2(.23, .12) * q.z) + float2(.30, .60);
    float2 cell = floor(tile);
    float flip = FieldSeed(float3(cell, 136)).x < .5 ? 1.0 : -1.0;
    float parity = 1.0 - 4.0 * frac(.5 * (cell.x + cell.y));
    float2 p = (frac(tile) - .5) * float2(flip, 1);
    float2 arm = p - (p.x + p.y < 0.0 ? -.5 : .5);
    float r = sqrt(dot(arm, arm));
    float2 tangent = parity * float2(-flip * arm.y, arm.x) / max(.25, r);
    float arc = -.5 * parity * abs(arm.x) / max(.05, abs(arm.x) + abs(arm.y));
    float2 flow = FieldOrbit(arc - frac(.21875 * t) + .083 * q.z);
    float track = FieldBand(4.85 * (r - .5));
    float slip = (.119 + .108 * music.x) * (.58 + .42 * flow.y);
    f.offset = track * float3(tangent * slip, (.064 + .069 * music.y) * flow.x);
    float rail = FieldBand(18.0 * (abs(r - .5) - .134));
    f.hue = .035 + track * (.59 + .32 * flow.y);
    f.glow = .14 + track * (.40 + .17 * flow.y) + (.17 + .14 * music.z) * rail;
    return f;
}

// 137. Spiro
// Spirograph. Two turns of the carrier against five of the inner wheel.
// The signed crossing lifts each strand above the next on a seven-lobed flower.
FieldSample Accent137(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = .365 * (q.xy + float2(.14, -.22) * q.z) + float2(.557, .546);
    float2 p = 2.0 * frac(grid) - 1.0;
    float radius = sqrt(dot(p, p));
    float arc = .25 * p.y / max(.000001, abs(p.x) + abs(p.y));
    arc = p.x < 0.0 ? .5 - arc : arc;
    float phase = arc + frac(.046875 * t);
    float2 carrier = FieldOrbit(2.0 * phase);
    float2 wheel = FieldOrbit(-5.0 * phase + .54 * radius + .074 * q.z);
    float meeting = .888 * dot(carrier, wheel);
    float over = .888 * (carrier.x * wheel.y - carrier.y * wheel.x);
    float petal = saturate(4.0 * radius * (1.0 - radius));
    float2 path = (.107 + .047 * music.x) * carrier + (.063 + .040 * music.y) * wheel;
    f.offset = petal * float3(path, (.032 + .047 * music.z) * over);
    float strand = FieldBand(8.0 * (radius - .57 - .206 * meeting));
    f.hue = .055 + petal * (.41 + .33 * over) + .17 * strand;
    f.glow = .15 + petal * (.25 + .10 * meeting) + (.25 + .12 * music.w) * strand;
    return f;
}

// 138. Rorschach
// Inkblot. A branching pool and two satellite drops bleed across folded paper.
// The halves draw apart symmetrically, keeping a soft hinge along the fold.
FieldSample Accent138(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.35 * q.x, .44 * q.y - .081 * q.z) + .5;
    float2 p = 2.0 * frac(grid) - 1.0;
    float2 ink = float2(abs(p.x), p.y);
    float phase = frac(.09375 * t) + .097 * q.z - .21 * floor(grid.y);
    float2 pulse = FieldOrbit(phase);
    float curl = FieldSin(1.47 * ink.y + .37 * ink.x - .077 * pulse.x);
    float flow = FieldSin(1.28 * ink.x - .315 * ink.y + .153 * pulse.y);
    ink += float2(.125 * curl, .132 * flow) * (1.0 - ink * ink);
    float stem = .22 + .14 * FieldSin(.61 * ink.y + .16 * pulse.y);
    float2 root = float2((ink.x - stem) * 1.91, ink.y * 1.19);
    float2 wing = (ink - float2(.51 + .064 * pulse.y, .26 + .105 * pulse.x)) * float2(2.5, 2.1);
    float2 drop = (ink - float2(.43 - .11 * pulse.y, -.46 + .08 * pulse.y)) * float2(3.35, 3.2);
    float3 wet = saturate(1.0 - float3(dot(root, root), dot(wing, wing), dot(drop, drop)));
    float pool = saturate(dot(wet, wet));
    float hinge = p.x * rsqrt(p.x * p.x + .017);
    float open = (.122 + .104 * music.x) * (.54 + .46 * pulse.y);
    float lift = (.067 + .062 * music.y) * pulse.x;
    f.offset = pool * float3(hinge * open, lift, .083 * (wet.y - wet.z));
    float rim = FieldBand(5.1 * (pool - .33));
    f.hue = .94 - .86 * pool - .15 * rim;
    f.glow = .22 + .25 * pool + (.22 + .12 * music.z) * rim;
    return f;
}

// 139. Lissajous
// Lissajous. The implicit 3:2 curve stays lit behind a travelling trace.
// A slower third axis separates the outgoing and returning strokes in depth.
FieldSample Accent139(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = float2(.32, .39) * (q.xy + float2(-.18, -.21) * q.z) + .5;
    float2 p = 2.54 * (frac(grid) - .5);
    float a = 1.0 - 2.0 * p.x * p.x;
    float b = p.y * (3.0 - 4.0 * p.y * p.y);
    float trace = FieldBand(1.56 * (a * a + b * b - 1.0));
    float phase = frac(.078125 * t) + dot(floor(grid), float2(.25, .125)) + .063 * q.z;
    float2 pen = float2(FieldSin(3.0 * phase), FieldSin(2.0 * phase));
    pen *= .775 + .225 * abs(pen);
    float rise = FieldSin(phase + .125);
    float2 beam = p - pen;
    float screen = saturate(4.2 * (1.27 - max(abs(p.x), abs(p.y))));
    float focus = screen * FieldBand(2.8 * dot(beam, beam));
    float2 span = float2(.121, .119) + float2(.068, .063) * music.xy;
    f.offset = (.29 * screen + .71 * trace) * float3(span * pen, (.048 + .055 * music.z) * rise);
    f.shrink = .10 * trace * (1.0 - focus);
    f.hue = .06 + trace * (.54 + .17 * rise) + .19 * focus;
    f.glow = .15 + .35 * trace + (.25 + .16 * music.w) * focus;
    return f;
}

// 140. Tachyon
// Time slit. Each pair of narrow shutters plays one gesture in opposite time.
// Moving windows release the held scan before the playhead wraps around.
FieldSample Accent140(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 across = float3(2.75, -.09, .35);
    float slit = dot(q, across) + .38;
    float lane = floor(slit);
    float side = 1.0 - 4.0 * frac(.5 * lane);
    float tape = side * frac(.109375 * t) + .15625 * floor(.5 * lane);
    float3 along = float3(0, .27, -.12);
    float width = 3.18 - .89 * music.x;
    float age = width * (frac(dot(q, along) - tape + .5) - .5);
    float gate = saturate(1.0 - age * age);
    float2 play = FieldOrbit(tape);
    float stepY = side * (.117 + .092 * music.y) * (.73 + .27 * play.y);
    float3 gesture = float3(.098 * play.x, stepY, (.066 + .055 * music.w) * play.y);
    float edge = 2.0 * frac(slit) - 1.0;
    float film = 1.0 - edge * edge;
    float frame = gate * film;
    float3 grad = -4.0 * frame * (2.0 * edge * gate * across + age * width * film * along);
    FieldShear(f, gesture, frame * frame, grad);
    float lead = FieldBand(2.3 * (age - .42 * side));
    float lens = saturate(3.0 * film);
    f.hue = .5 + lens * (side * (.18 + .21 * gate) + .075 * play.x);
    f.glow = .13 + .13 * film * film + lens * (.32 * gate * gate + (.16 + .14 * music.z) * lead);
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent131(q, t, music);
    else if (slot < 1.5) result = Accent132(q, t, music);
    else if (slot < 2.5) result = Accent133(q, t, music);
    else if (slot < 3.5) result = Accent134(q, t, music);
    else if (slot < 4.5) result = Accent135(q, t, music);
    else if (slot < 5.5) result = Accent136(q, t, music);
    else if (slot < 6.5) result = Accent137(q, t, music);
    else if (slot < 7.5) result = Accent138(q, t, music);
    else if (slot < 8.5) result = Accent139(q, t, music);
    else result = Accent140(q, t, music);
    return result;
}
#endif
