#if defined(SPLATXR_FIELD_CITY)
#define SPLATXR_ACCENT_ACTIVE

// City programs 141 to 150. One uniform choice per draw.
// Included only for this family by SplatXRField.cginc.

// 141. BlueprintRise
// Two leaves open about their outer jambs and seat from the bottom up.
// The recessed upper floors peel away first, sliding out on alternate rails.
FieldSample Accent141(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    // Put the joint through the anchor so even a small subject spans both leaves.
    float3 bay = floor(q * float3(2.0, 4.0, 4.0) + float3(0.0, 0.0, .5));
    float3 d = q - (bay + float3(.5, .5, 0.0)) * float3(.5, .25, .25);
    float side = 1.0 - 4.0 * frac(.5 * bay.x);
    float rail = 1.0 - 4.0 * frac(.5 * bay.y);
    float tier = frac(.25 * bay.y + .5);
    float roof = 2.0 * step(0.0, bay.y) - 1.0;
    float age = frac(.125 * t);
    float arrive = age - .15 * tier - .025 * (1.0 + side);
    float depart = age + .15 * tier;
    float hoist = smoothstep(.0, .13, arrive);
    float dock = smoothstep(.14, .28, arrive);
    float pull = smoothstep(.665, .795, depart);
    float home = smoothstep(.835, .995, depart);
    float opening = hoist - dock;
    float facade = dock - pull;
    float removal = pull - home;
    float catchLight = FieldBand(18.0 * (arrive - .275));

    // Rigid rotations in two separate stages. Recess each floor against a backstop.
    float yaw = side * (.36 + .145 * music.y) * opening;
    float pitch = rail * (.52 + .17 * music.z) * removal;
    float c = sqrt(1.0 - yaw * yaw);
    float b = sqrt(1.0 - pitch * pitch);
    float arm = d.x - side * .25;
    float depthScale = 1.0 - .56 * facade;
    float heightScale = 1.0 - .24 * facade;
    float deep = depthScale * d.z;
    float highY = heightScale * d.y;
    float turned = -yaw * arm + c * deep;
    float lift = roof * (.068 + .038 * music.x + .052 * tier);
    float rise = hoist - smoothstep(.755, .935, depart);
    float slide = side * ((.112 + .039 * music.y) * opening + .021 * facade - .007 * catchLight);
    slide -= rail * (.145 + .063 * music.w) * removal;
    f.offset.x = (c - 1.0) * arm + yaw * deep + slide;
    f.offset.y = b * highY - pitch * turned - d.y + lift * rise
               + .052 * side * opening + .042 * rail * removal - (.012 + .014 * music.w) * roof * catchLight;
    f.offset.z = pitch * highY + b * turned - d.z + (.10 - .24 * tier) * facade;
    f.shrink = .045 * (opening + removal) + .07 * facade;
    f.hue = saturate(.07 + .30 * tier + .12 * (1.0 + side) + .18 * opening + .24 * facade + .34 * catchLight);
    f.glow = saturate(.15 + .18 * opening + .25 * facade + (.37 + .15 * music.z) * catchLight + .16 * removal);
    // Rows of the displacement gradient, evaluated within a fixed panel.
    f.dx = float3(c - 1.0, 0.0, yaw * depthScale);
    f.dy = float3(pitch * yaw, b * heightScale - 1.0, -pitch * c * depthScale);
    f.dz = float3(-b * yaw, pitch * heightScale, b * c * depthScale - 1.0);
    return f;
}

// 142. Archway
// Successive arcades open onto staggered aisles. The piers move apart,
// the arch springs upward and the cool space beneath it recedes.
FieldSample Accent142(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float layer = floor(.80 * q.z - .60 * q.x + .5);
    float2 grid = float2(.56 * q.x + .42 * q.z + .5 * layer, .54 * q.y) + float2(.5, .37);
    float2 bay = floor(grid);
    float2 v = 2.0 * (grid - bay) - 1.0;
    float crown = max(0.0, v.y - .06);
    float curve = v.x * v.x + .84 * crown * crown;
    float stone = FieldBand(3.9 * (curve - .66));
    float aisle = saturate(1.0 - 1.75 * curve);
    float phase = frac(.09375 * t) - frac(.1875 * layer + .0625 * bay.x - .125 * bay.y);
    float gate = .5 + .5 * FieldSin(phase);
    float spread = gate * (.093 + .10 * music.x);
    float lift = gate * (.096 + .10 * music.y + .035 * music.w);
    float depth = (.5 + .5 * FieldSin(phase - .125)) * (.074 + .10 * music.y);
    float3 along = float3(.8, 0, .6);
    float3 up = float3(0, 1, 0);
    float3 slope = aisle > 0.0 ? -3.5 * (1.4 * v.x * along + .9072 * crown * up) : 0.0;
    FieldShear(f, along, v.x * spread, 1.4 * spread * along);
    FieldShear(f, up, crown * lift, step(.06, v.y) * 1.08 * lift * up);
    FieldShear(f, float3(-.6, 0, .8), aisle * depth, slope * depth);
    float wash = .5 + .5 * FieldSin(phase * 2.0 - .28 * v.y - .09 * v.x);
    f.shrink = .12 * gate * stone;
    f.hue = .12 + .25 * (1.0 - aisle) + .52 * stone + .10 * wash;
    f.glow = .17 + .23 * wash + stone * (.29 + .15 * music.z + .14 * gate);
    return f;
}

// 143. Shutters
// Louvered shutters rotate on paired jambs. Each horizontal blade pitches
// about its own shaft before the whole leaf swings out over the sill.
FieldSample Accent143(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(2, 1.5, 9) + .5;
    float3 panel = floor(grid);
    float3 d = grid - panel - .5;
    float side = d.x < 0.0 ? -1.0 : 1.0;
    float arm = .25 - .5 * abs(d.x);
    float blade = frac(6.0 * d.y + .5) - .5;
    float phase = frac(.1875 * t) - frac(dot(panel, float3(.1875, .0625, -.03125))) - .03125 * side;
    float open = .5 + .5 * FieldSin(phase);
    float s = open * (.42 + .37 * music.x + .05 * music.w);
    float c = sqrt(1.0 - s * s);
    float pitch = (.25 + .29 * music.y) * (.5 + .5 * FieldSin(2.0 * phase + .11));
    float k = sqrt(1.0 - pitch * pitch);
    float z = (pitch * blade + k * d.z) / 9.0;
    f.offset.x = side * ((1.0 - c) * arm + s * z);
    f.offset.y = ((k - 1.0) * blade - pitch * d.z) / 9.0;
    f.offset.z = s * arm + c * z - d.z / 9.0;
    f.dx = float3(c - 1.0, side * s * pitch, side * s * k);
    f.dy = float3(0, k - 1.0, -pitch);
    f.dz = float3(-side * s, c * pitch, c * k - 1.0);
    float slit = FieldBand(6.0 * (blade + .34 - .28 * pitch));
    f.shrink = .10 * pitch;
    f.hue = .10 + .32 * open + .55 * slit;
    f.glow = .21 + .21 * open + (.32 + .20 * music.z) * slit;
    return f;
}

// 144. Escalator
// Neighboring escalators run in opposite directions. Each tread emerges,
// climbs diagonally, folds under the landing and returns below the comb.
FieldSample Accent144(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float lane = floor(1.5 * q.z + .5);
    float side = 1.0 - 4.0 * frac(.5 * lane);
    float u = 3.125 * q.x * side + .5;
    float tread = floor(u);
    float tier = floor(1.6 * q.y - .25 * tread + .5);
    float age = frac(.25 * t + .21875 - frac(.09375 * tread + .125 * tier - .1875 * lane));
    float run = smoothstep(.065, .515, age) - smoothstep(.62, .98, age);
    float above = smoothstep(.015, .18, age) - smoothstep(.48, .655, age);
    float tuck = 1.0 - above;
    float comb = FieldBand((age - .56) * 10.0);
    f.offset.x = side * (run - .5) * (.30 + .13 * music.y);
    f.offset.y = (run - .5) * above * (.135 + .135 * music.x) - tuck * (.12 + .042 * music.w);
    float lip = FieldBand(6.0 * (.86 - frac(u)));
    float flute = FieldBand(3.4 * (frac(q.z * 6.0) - .5));
    f.shrink = .30 * tuck;
    f.hue = .09 + .24 * above + .59 * lip + .07 * flute;
    f.glow = .13 + above * (.24 + (.29 + .11 * music.z) * lip + .12 * flute) + .14 * comb;
    return f;
}

// 145. Canopy
// Striped canvas is fixed to four masts at the corners of every tent.
// A gust lifts the slack cloth between diagonal seams, carrying the hems sideways.
FieldSample Accent145(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float row = floor(.875 * q.y + .5);
    float2 p = 2.0 * frac(.625 * q.xz + float2(.5, .25) * row + .5) - 1.0;
    float2 slack = 1.0 - p * p;
    float2 w = slack.x > slack.y ? float2(.65, .35) : float2(.35, .65);
    float cloth = dot(w, slack);
    float3 grad = -2.5 * float3(w.x * p.x, 0, w.y * p.y);
    float3 wind = float3(.0625, 0, -.09375);
    float phase = frac(.125 * t) + frac(dot(q, wind) + .1875 * row);
    float load = -.065 - .045 * music.x;
    float3 gust = float3(.062 + .026 * music.w, .09 + .077 * music.y, -.030);
    FieldShear(f, float3(0, 1, 0), cloth * load, grad * load);
    FieldShear(f, gust, cloth * FieldSin(phase), grad * FieldSin(phase) + cloth * FieldSlope(phase) * wind);
    float rib = FieldBand(6.0 * (abs(p.x) - abs(p.y)));
    float stripe = .5 + .5 * FieldSin(2.0 * (abs(p.x) + abs(p.y)));
    f.hue = .12 + .33 * stripe + .43 * rib + .11 * (1.0 - cloth);
    f.glow = .20 + .19 * stripe + .17 * (1.0 - cloth) + (.24 + .17 * music.z) * rib;
    return f;
}

// 146. Vault
// Four diagonal ribs build a groin vault one course at a time.
// The final stone drops from above to meet the rising masonry.
FieldSample Accent146(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(.75, 1.125, .75) + .5;
    float3 bay = floor(grid);
    float2 v = 2.0 * (grid.xz - bay.xz) - 1.0;
    float2 span = abs(v);
    float r = max(span.x, span.y);
    float rib = FieldBand(3.5 * (span.x - span.y));
    float key = 1.0 - smoothstep(.13, .27, r);
    float phase = .15625 * t - frac(dot(bay, float3(.125, .25, -.1875)));
    float course = floor(5.0 * r);
    float meet = .5 + .5 * FieldSin(phase + .0625 * course);
    float seat = .5 + .5 * FieldSin(phase - .125);
    float thrust = meet * (1.0 - key) * (.58 + .42 * rib);
    f.offset.xz = -v * ((.104 + .09 * music.y) * thrust);
    f.offset.y = (1.0 - r * r) * (.145 + .12 * music.x) * thrust;
    f.offset.y -= key * seat * (.16 + .065 * music.w);
    float mortar = FieldBand(5.0 * (frac(5.0 * r) - .85));
    f.shrink = .10 * thrust + .06 * key;
    f.hue = lerp(.08 + .32 * meet + .42 * rib, .97, key);
    f.glow = .18 + .19 * meet + .12 * mortar + (.24 + .18 * music.z) * lerp(rib * meet, seat, key);
    return f;
}

// 147. Domino
// A chain of ivory dominoes tips about each foot. A delayed contact
// checks the fall of the next tile, then the line slowly rights itself.
FieldSample Accent147(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(8, 3.2, 4) + .5;
    float3 tile = floor(grid);
    float3 p = grid - tile;
    float side = 1.0 - 4.0 * frac(.5 * tile.z);
    float age = frac(.125 * t + .125 - frac(.0625 * side * tile.x + .1875 * tile.z + .125 * tile.y));
    float fall = smoothstep(0.0, .15, age) - smoothstep(.52, 1.0, age);
    float contact = FieldBand((age - .16) * 13.0);
    float tilt = (.32 + .115 * music.x + .035 * music.w) * fall - .061 * music.y * contact;
    float turn = 2.0 * tilt / (1.0 + tilt * tilt);
    float sink = -turn * tilt;
    f.dx = float3(sink, side * turn, 0);
    f.dy = float3(-side * turn, sink, 0);
    float2 lever = float2(.125 * (p.x - .5), .3125 * p.y);
    f.offset.xy = float2(dot(f.dx.xy, lever), dot(f.dy.xy, lever));
    float pip = FieldBand(11.0 * (abs(p.y - .5) - .23)) * FieldBand(4.4 * (p.z - .5));
    float score = FieldBand(12.0 * (p.y - .5));
    f.shrink = .09 * fall;
    f.hue = (.87 - .48 * fall + .08 * contact) * (1.0 - .88 * max(pip, score));
    f.glow = .24 + (.28 + .15 * music.z) * (1.0 - pip) * (1.0 - score) + .25 * contact;
    return f;
}

// 148. Stadium
// Curved terraces answer a travelling crowd wave. Sections lean into
// the approaching crest, stand up together and settle back into a crouch.
FieldSample Accent148(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 seat = (.375 * floor(q.xz * (8.0 / 3.0) + .5)) + float2(.18, -2.35);
    float radius = sqrt(dot(seat, seat) + .0625);
    float2 outwards = seat / radius;
    float2 tangent = float2(-outwards.y, outwards.x);
    float row = floor(2.4 * radius + .5 * q.y);
    float phase = .140625 * t - frac(.0625 * row + .125 * floor(q.y * 1.4 + .5));
    float2 leader = FieldOrbit(phase);
    float approach = dot(tangent, leader);
    float stand = smoothstep(-.40, .90, dot(outwards, leader));
    float crest = stand * stand;
    float arms = .5 + .5 * FieldSin(phase * 2.0 + .25);
    f.offset.y = (.162 + .108 * music.x) * crest - .058 * (1.0 - stand);
    f.offset.xz = tangent * (approach * (.054 + .044 * music.y));
    f.offset.xz -= outwards * (stand * (.033 + .032 * music.w * arms));
    float aisle = FieldBand(4.0 * (frac(radius * 2.4 + .5 * q.y) - .5));
    f.shrink = .08 * (1.0 - stand);
    f.hue = .12 + .45 * stand + .24 * aisle + .17 * arms;
    f.glow = .21 + .25 * crest + .14 * aisle + (.18 + .15 * music.z) * stand * arms;
    return f;
}

// 149. Crane
// A moving hook tows a suspended load. Four taut slings converge above
// the cargo as the hoist takes up slack and the weight lags behind the jib.
FieldSample Accent149(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float3 grid = q * float3(1.125, .875, 1.5) + .5;
    float3 bay = floor(grid);
    float3 p = grid - bay;
    float sling = saturate((1.0 - p.y) * 1.5);
    float phase = frac(.0625 * t) - frac(dot(bay, float3(.1875, .25, .125)));
    float travel = FieldSin(phase);
    float lag = FieldSin(phase - .105);
    float hoist = smoothstep(-.60, .76, FieldSin(2.0 * phase - .17));
    float3 hook = float3(.17 * travel, .030 * hoist, 0);
    float3 load = float3((.123 + .069 * music.y) * lag, (.12 + .116 * music.x) * hoist - .062,
                         (.044 + .031 * music.w) * FieldSin(3.0 * phase));
    float3 pull = load - hook;
    float gradient = p.y > (1.0 / 3.0) ? -1.3125 : 0.0;
    FieldShear(f, pull, sling, float3(0, gradient, 0));
    f.offset += hook;
    float2 cable = abs(p.xz - .5) - .33 * sling;
    float wire = FieldBand(58.0 * dot(cable, cable));
    float cargo = 1.0 - smoothstep(.29, .36, p.y);
    float band = FieldBand(8.0 * (p.y - .22));
    f.hue = lerp(.08 + .27 * hoist + .59 * wire, .39 + .55 * band, cargo);
    f.glow = .17 + .17 * hoist + lerp((.34 + .22 * music.z) * wire, .17 + .29 * band, cargo);
    return f;
}

// 150. Metropolis
// Night towers rise in slow counterpoint. Individual floors light up
// in long crossfades, extending brass balconies from all four facades.
FieldSample Accent150(float3 q, float t, float4 music)
{
    FieldSample f = (FieldSample)0;
    float2 grid = q.xz * float2(1.25, 1.5) + .5;
    float2 tower = floor(grid);
    float3 plan = FieldSeed(float3(tower.x, 0, tower.y));
    float2 p = 2.0 * (grid - tower) - 1.0;
    float y = q.y * (3.4 + 1.6 * plan.x) + plan.y;
    float level = floor(y);
    float climb = .5 + .5 * FieldSin(.0625 * t + plan.z);
    float phase = frac(.1875 * t) + frac(level * (.16 + .23 * plan.y) + plan.x);
    float lit = smoothstep(-.47, .83, FieldSin(phase));
    float face = step(abs(p.y), abs(p.x));
    float2 normal = sign(p) * float2(face, 1.0 - face);
    float across = lerp(p.x, p.y, face);
    float mullion = FieldBand(3.0 * (frac(2.0 * across + .5) - .5));
    float ledge = FieldBand(5.0 * (frac(y) - .21));
    float glass = (1.0 - mullion) * smoothstep(.19, .40, frac(y)) * (1.0 - smoothstep(.80, .99, frac(y)));
    float reach = .53 + .47 * step(abs(frac(y) - .21), .115);
    f.offset.xz = normal * (reach * lit * (.128 + .104 * music.y));
    f.offset.y = (climb - .31) * (.148 + .091 * music.x) + .021 * music.w * lit;
    f.shrink = .09 * lit * reach;
    f.hue = .04 + .14 * climb + .27 * ledge + .80 * lit * glass;
    f.glow = .11 + .16 * climb + .26 * ledge + (.46 + .23 * music.z) * lit * glass;
    return f;
}

FieldSample AccentProgram(float3 q, float t, float4 music)
{
    FieldSample result = (FieldSample)0;
    float slot = _SplatFieldClock.y;
    UNITY_BRANCH if (slot < 0.5) result = Accent141(q, t, music);
    else if (slot < 1.5) result = Accent142(q, t, music);
    else if (slot < 2.5) result = Accent143(q, t, music);
    else if (slot < 3.5) result = Accent144(q, t, music);
    else if (slot < 4.5) result = Accent145(q, t, music);
    else if (slot < 5.5) result = Accent146(q, t, music);
    else if (slot < 6.5) result = Accent147(q, t, music);
    else if (slot < 7.5) result = Accent148(q, t, music);
    else if (slot < 8.5) result = Accent149(q, t, music);
    else result = Accent150(q, t, music);
    return result;
}
#endif
