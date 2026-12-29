using UnityEngine;

namespace SplatXR
{
    /// <summary>Stable program IDs. Off requests no motion or paint program.</summary>
    public enum QuestFieldPattern
    {
        Off = 0,
        Shockwave = 1, Tide = 2, Equalizer = 3, Heartbeat = 4, Aurora = 5, Plasma = 6,
        VoxelWave = 7, Mosaic = 8, Checker = 9, PixelDust = 10, Glitch = 11, Rain = 12,
        Vortex = 13, Helix = 14, Gravity = 15, Lotus = 16, Harp = 17, Crystal = 18,
        Comets = 19, Fountain = 20, Supernova = 21, Fireworks = 22, Shards = 23, Fireflies = 24,
        // Mechanics
        Fan = 25, Paperfold = 26, Zipper = 27,
        Hourglass = 28, Letterpress = 29, VaultDial = 30,
        // Nature
        Honeycomb = 31, Fern = 32, Coral = 33,
        Pearl = 34, Bubbles = 35, Veins = 36,
        // Optics
        Lens = 37, Moire = 38, NeonCut = 39,
        Radar = 40, Caustics = 41, Cyanotype = 42,
        // Stage
        Curtain = 43, Ribbon = 44, Ink = 45,
        Embers = 46, Weave = 47, Spotlight = 48,
        // Sculpture
        Turbulence = 49, Fracture = 50, Terraces = 51,
        Smear = 52, WaveTrain = 53, Triad = 54,
        // Resonance
        Crown = 55, Strata = 56, ResonantGlass = 57,
        Membrane = 58, Drop = 59, ResonantSphere = 60,
        // Studio
        Oil = 61, Impression = 62, Wash = 63,
        Stipple = 64, Knife = 65, Woodcut = 66,
        Charcoal = 67, Engraving = 68, Screenprint = 69,
        Blueprint = 70,
        // Canvas
        LeadGlass = 71, Kintsugi = 72, Tessera = 73,
        Fresco = 74, LoomGobelin = 75, Cubist = 76,
        Cutout = 77, PopDots = 78, Fauve = 79,
        NegativeSpace = 80,
        // Kinetic
        Concertina = 81, Pendulum = 82, Escapement = 83,
        Carousel = 84, Typewriter = 85, Elevator = 86,
        Gyroscope = 87, Drawbridge = 88, Windmill = 89,
        Scissors = 90,
        // Earth
        Avalanche = 91, Dunes = 92, Geyser = 93,
        Fault = 94, Lava = 95, Sinkhole = 96,
        Basalt = 97, Geode = 98, Fossil = 99,
        Quicksand = 100,
        // Space
        SolarFlare = 101, Pulsar = 102, Eclipse = 103,
        Meteor = 104, GravityLens = 105, StarMap = 106,
        Satellite = 107, SolarSail = 108, Nebula = 109,
        Quasar = 110,
        // Swarm
        FrogHop = 111, Moth = 112, Jelly = 113,
        Kelp = 114, Flock = 115, Pawprints = 116,
        Caterpillar = 117, Peacock = 118, Shell = 119,
        Cactus = 120,
        // Band
        Strings = 121, Drumsticks = 122, Bell = 123,
        Breath = 124, Bow = 125, Keys = 126,
        Reed = 127, Vinyl = 128, Conductor = 129,
        Orchestra = 130,
        // Illusion
        Kaleidoscope = 131, Infinity = 132, Hypnotic = 133,
        OpTunnel = 134, Prism = 135, Truchet = 136,
        Spiro = 137, Rorschach = 138, Lissajous = 139,
        Tachyon = 140,
        // City
        BlueprintRise = 141, Archway = 142, Shutters = 143,
        Escalator = 144, Canopy = 145, Vault = 146,
        Domino = 147, Stadium = 148, Crane = 149,
        Metropolis = 150,
        // Physics
        Pinball = 151, Magnetic = 152, Elastic = 153,
        Rope = 154, Slinky = 155, Droplet = 156,
        Billiards = 157, TarPit = 158, Compass = 159,
        Sailboat = 160,
    }

    /// <summary>
    /// One music effect or spatial painting for the packed Quest renderer.
    /// The caller owns transport, smoothing and tracking. No data is kept between samples.
    /// The origin, length scale and optional spherical mask are in scan-local units
    /// after material scale. Supply the same snapshot to both eyes.
    /// </summary>
    public readonly struct QuestSplatField
    {
        public QuestFieldPattern Pattern { get; }
        /// <summary>Some prepared pieces will launch at the field origin.</summary>
        public bool HasEmitter { get; }
        /// <summary>Multiplier for optional surface geometry, independent of scan motion.</summary>
        public float SurfaceOpacity { get; }

        /// <summary>Zero skips the attachment. Invalid values also hide it.</summary>
        public QuestSplatField WithSurfaceOpacity(float opacity)
        {
            if (!(opacity >= 0f && opacity <= 1f)) opacity = 0f;
            return !Active || opacity == SurfaceOpacity ? this : new QuestSplatField(this, opacity);
        }

        private QuestSplatField(in QuestSplatField source, float opacity)
        {
            this = source;
            SurfaceOpacity = opacity;
        }

        // xy = optional inverse movement scale and normalized room weight.
        // Keep Origin.w for paint, flying pieces, and lighting.
        internal readonly Vector4 MotionGrid;

        internal QuestSplatField WithMotionGrid(float size, float room)
        {
            if (Pattern == QuestFieldPattern.Off || IsPainting(Pattern) || IsPassage ||
                Pattern == QuestFieldPattern.VoxelWave || Pattern == QuestFieldPattern.Fireworks ||
                Pattern == QuestFieldPattern.Strings) return this;
            return new QuestSplatField(this, new Vector4(1f / size, room, 0f, 0f));
        }

        private QuestSplatField(in QuestSplatField source, Vector4 grid)
        {
            this = source;
            MotionGrid = grid;
        }

        internal bool CustomPalette
        {
            get
            {
                if (Pattern == QuestFieldPattern.Off) return false;
                int first = 3 * ((int)Pattern - 1);
                return !((Vector3)Cool).Equals((Vector3)Colors[first]) ||
                    !((Vector3)Mid).Equals((Vector3)Colors[first + 1]) ||
                    !((Vector3)Warm).Equals((Vector3)Colors[first + 2]);
            }
        }

        /// <summary>A second pigment layer, requested only for a motion program.</summary>
        public QuestFieldPattern Painting { get; }
        public bool Active => Pattern != QuestFieldPattern.Off || QuietRadius > 0;
        internal readonly Vector4 PaintSignal;
        internal readonly float PaintAmount;

        // A light or a pair of hand hits still needs the safety cylinder on
        // a silent frame. A zero clock gain skips the motion program.
        internal static QuestSplatField Guard(float metres) =>
            metres >= 0f && metres <= 10f ? new QuestSplatField(metres) : default;

        private QuestSplatField(float quiet)
        {
            this = default;
            QuietRadius = quiet;
            Origin = new Vector4(0, 0, 0, 1);
        }

        /// <summary>
        /// Add a painting to a motion program without changing its spatial
        /// mask or song time. The selected style has independent band levels
        /// and strength. Off, zero or invalid paint input removes that layer.
        /// PreparePaintLayer must succeed on this scene before the two can mix.
        /// </summary>
        public QuestSplatField WithPainting(QuestFieldPattern painting, Vector3 bands, float onset,
            float amount = 1f)
        {
            if (Pattern == QuestFieldPattern.Off || IsPainting(Pattern) || IsPassage) return this;
            bool apply = IsPainting(painting) && float.IsFinite(bands.sqrMagnitude) &&
                float.IsFinite(onset) && float.IsFinite(amount) && amount > 0f;
            Vector4 signal = apply ? new Vector4(Mathf.Clamp01(bands.x), Mathf.Clamp01(bands.y),
                Mathf.Clamp01(bands.z), Mathf.Clamp01(onset)) : default;
            return new QuestSplatField(this, apply ? painting : QuestFieldPattern.Off,
                signal, apply ? Mathf.Min(amount, 1f) : 0f);
        }

        private QuestSplatField(in QuestSplatField source, QuestFieldPattern painting, Vector4 signal,
            float amount)
        {
            this = source;
            Painting = painting;
            PaintSignal = signal;
            PaintAmount = amount;
        }

        internal Vector4 PaintClock => new Vector4(Clock.x, Slot(Painting), PaintAmount, Clock.w);
        /// <summary>Horizontal radius, in world metres, around the current viewer.</summary>
        public float QuietRadius { get; }

        /// <summary>
        /// Hold geometry still around the viewer and leave only a slow, subtle tint.
        /// The protected cylinder follows translation, independent of headset rotation.
        /// The optional outer influence is separate. Zero restores the legacy behavior.
        /// </summary>
        public QuestSplatField WithQuietZone(float metres = 2f)
        {
            if (!Active || !(metres >= 0f && metres <= 10f)) return default;
            if (IsPassage) metres = Mathf.Max(2f, metres);
            return metres == QuietRadius ? this :
                new QuestSplatField(this, Cool, Mid, Warm, HasEmitter, Influence, metres);
        }

        // TryFrameEyes has already established that the transform is uniform.
        // Pull the world Y covector back to scan space. Its sign is immaterial.
        internal Vector4 QuietAxis(in Matrix4x4 current)
        {
            if (QuietRadius == 0f) return default;
            Vector3 axis = current.GetRow(1);
            axis /= Mathf.Sqrt(axis.sqrMagnitude);
            return new Vector4(axis.x, axis.y, axis.z, QuietRadius);
        }
        /// <summary>Paintings keep their spatial pigment and brushwork at rest.</summary>
        public static bool IsPainting(QuestFieldPattern pattern) =>
            pattern >= QuestFieldPattern.Oil && pattern <= QuestFieldPattern.NegativeSpace;

        // Keep the existing six-program layout for all legacy families and
        // use ten slots for the studio, canvas and eight later families.
        internal int Family => Pattern == QuestFieldPattern.Off ? 0 :
            (int)Pattern <= 60 ? ((int)Pattern - 1) / 6 : 10 + ((int)Pattern - 61) / 10;
        private static int Slot(QuestFieldPattern pattern) =>
            (int)pattern <= 60 ? ((int)pattern - 1) % 6 : ((int)pattern - 61) % 10;

        internal static readonly string[] Families =
        {
            "Flow", "Cells", "Orbit", "Burst", "Mechanics",
            "Nature", "Optics", "Stage", "Sculpture", "Resonance",
            "Studio", "Canvas", "Kinetic", "Earth", "Space",
            "Swarm", "Band", "Illusion", "City", "Physics"
        };
        internal readonly Vector4 Origin, Signal, Clock;
        internal readonly Vector4 Cool, Mid, Warm;

        /// <summary>
        /// Use absolute song position in beats, three normalized band envelopes,
        /// and a normalized onset envelope. Radius zero addresses the full scan.
        /// Invalid data and zero amount are inactive. Silence stops motion programs.
        /// </summary>
        public static QuestSplatField Sample(QuestFieldPattern pattern, Vector3 origin,
            double beats, Vector3 bands, float onset, float amount = 1f, float size = 1f, float radius = 0f)
        {
            if (pattern < QuestFieldPattern.Shockwave || pattern > QuestFieldPattern.Sailboat ||
                !double.IsFinite(beats) || beats < 0 || !float.IsFinite(origin.sqrMagnitude) ||
                !float.IsFinite(bands.sqrMagnitude) || !float.IsFinite(onset) ||
                !float.IsFinite(amount) || amount <= 0f || !(size >= .05f && size <= 100f) ||
                !ValidRadius(radius))
                return default;
            var input = new Vector4(Mathf.Clamp01(bands.x), Mathf.Clamp01(bands.y),
                Mathf.Clamp01(bands.z), Mathf.Clamp01(onset));
            if (input.sqrMagnitude < 1e-10f && !IsPainting(pattern)) return default;
            return new QuestSplatField(pattern, origin, beats, input, Mathf.Clamp01(amount), size, radius);
        }

        private QuestSplatField(QuestFieldPattern pattern, Vector3 origin, double beats,
            Vector4 input, float amount, float size, float radius)
        {
            Painting = QuestFieldPattern.Off;
            PaintSignal = default;
            PaintAmount = 0f;
            Pattern = pattern;
            HasEmitter = false;
            SurfaceOpacity = 1f;
            MotionGrid = default;
            QuietRadius = 0f;
            Origin = new Vector4(origin.x, origin.y, origin.z, 1f / size);
            Signal = input;
            // Keep the fractional beat accurate on long tracks. All shader phases repeat within 64 beats.
            Clock = new Vector4((float)(beats % 64.0), Slot(pattern), amount,
                InverseRadiusSquared(radius));
            int first = 3 * ((int)pattern - 1);
            Cool = Colors[first];
            Mid = Colors[first + 1];
            Warm = Colors[first + 2];
        }

        /// <summary>
        /// Exclusive one-scan exchange using the existing FLOW variant.
        /// The stationary world anchor is supplied in post-material scan units.
        /// Send 0 for an intact scan and 1 while the horizon alone is visible.
        /// </summary>
        public static QuestSplatField Passage(Vector3 origin, double beats, float u, float bass, float treble)
        {
            if (!float.IsFinite(origin.sqrMagnitude) || !double.IsFinite(beats) || beats < 0 ||
                !float.IsFinite(u) || !float.IsFinite(bass) || !float.IsFinite(treble)) return default;
            var input = new Vector4(Mathf.Clamp01(bass), 0f, Mathf.Clamp01(treble), 0f);
            return new QuestSplatField(origin, input, new Vector4((float)(beats % 64.0), 6f, Mathf.Clamp01(u), 0f));
        }

        public bool IsPassage => Pattern == QuestFieldPattern.Shockwave && Clock.y == 6f;

        private QuestSplatField(Vector3 anchor, Vector4 input, Vector4 clock)
        {
            this = default;
            Pattern = QuestFieldPattern.Shockwave;
            HasEmitter = false;
            QuietRadius = 2f;
            Origin = new Vector4(anchor.x, anchor.y, anchor.z, 1f);
            Signal = input;
            Clock = clock;
            Cool = Mid = Warm = default;
        }

        // RGB still carries only the palette. The spare words of the three
        // float4 uniforms carry mask center minus program origin in scan units.
        internal Vector4 Influence => new Vector4(Cool.w, Mid.w, Warm.w, Clock.w);

        /// <summary>
        /// Move just the spherical falloff while the pattern and optional
        /// emitter stay fixed to the scan. Use post-material scan coordinates.
        /// A positive radius replaces any previous mask. Zero restores the
        /// whole scan. Invalid input clears this frame instead of widening it.
        /// </summary>
        public QuestSplatField WithInfluence(Vector3 center, float radius)
        {
            if (IsPassage) return this;
            if (!Active || !float.IsFinite(center.sqrMagnitude) || !ValidRadius(radius))
                return default;
            Vector3 offset = radius == 0f ? default : center - (Vector3)Origin;
            if (!float.IsFinite(offset.sqrMagnitude)) return default;
            var influence = new Vector4(offset.x, offset.y, offset.z, InverseRadiusSquared(radius));
            return new QuestSplatField(this, Cool, Mid, Warm, HasEmitter, influence);
        }

        private static bool ValidRadius(float radius) =>
            radius == 0f || (radius >= .01f && radius <= 10000f);

        private static float InverseRadiusSquared(float radius) =>
            radius == 0f ? 0f : 1f / (radius * radius);

        private QuestSplatField(in QuestSplatField source, Vector4 cool, Vector4 mid, Vector4 warm,
            bool emitter, Vector4 influence, float quiet = -1f)
        {
            Painting = source.Painting;
            PaintSignal = source.PaintSignal;
            PaintAmount = source.PaintAmount;
            Pattern = source.Pattern;
            QuietRadius = quiet < 0f ? source.QuietRadius : quiet;
            HasEmitter = emitter;
            SurfaceOpacity = source.SurfaceOpacity;
            MotionGrid = source.MotionGrid;
            Origin = source.Origin;
            Signal = source.Signal;
            var clock = source.Clock;
            clock.w = influence.w;
            Clock = clock;
            cool.w = influence.x;
            mid.w = influence.y;
            warm.w = influence.z;
            Cool = cool;
            Mid = mid;
            Warm = warm;
        }

        /// <summary>
        /// Redirect a bounded subset of the optional flying pieces to the
        /// field origin. No effect on programs without pieces or on silence.
        /// Prepare the mesh on the scene library once before use.
        /// </summary>
        public QuestSplatField WithEmitter(bool enabled = true)
        {
            enabled &= !IsPassage && QuestFieldFragments.Supports(Pattern);
            return enabled == HasEmitter ? this : new QuestSplatField(this, Cool, Mid, Warm, enabled, Influence);
        }

        /// <summary>Two linear RGB endpoints for an authored game palette. Invalid colors retain the existing pair.</summary>
        public QuestSplatField WithPalette(Vector3 cool, Vector3 warm)
        {
            if (!Active || !float.IsFinite(cool.sqrMagnitude) || !float.IsFinite(warm.sqrMagnitude))
                return this;
            Vector4 a = Clamp(cool), b = Clamp(warm);
            return new QuestSplatField(this, a, .5f * (a + b), b, HasEmitter, Influence);
        }

        /// <summary>Linear RGB for the shadows, middle stop and crest, independent of the motion.</summary>
        public QuestSplatField WithPalette(Vector3 cool, Vector3 mid, Vector3 warm)
        {
            if (!Active || !float.IsFinite(cool.sqrMagnitude) || !float.IsFinite(mid.sqrMagnitude) ||
                !float.IsFinite(warm.sqrMagnitude)) return this;
            return new QuestSplatField(this, Clamp(cool), Clamp(mid), Clamp(warm), HasEmitter, Influence);
        }

        // Both views are expressed in the same scan coordinates. A published order
        // can still be in use after the viewer or the scan itself moved.
        internal bool TryFrameEyes(in Matrix4x4 current, Vector3 eye,
            in Matrix4x4 order, Vector3 sortedEye, float materialScale,
            out Vector4 live, out Vector4 shift)
        {
            shift = default;
            if (!TryOrderEye(current, eye, materialScale, out live) ||
                !TryOrderEye(order, sortedEye, materialScale, out var prior)) return false;
            Vector3 offset = (Vector3)live - (Vector3)prior;
            float square = offset.sqrMagnitude;
            if (!float.IsFinite(square)) return false;
            shift = new Vector4(offset.x, offset.y, offset.z, square);
            return true;
        }

        // Uniform scale preserves a local sphere under the recorded world transform.
        internal bool TryOrderEye(in Matrix4x4 order, Vector3 eye, float materialScale, out Vector4 result)
        {
            result = default;
            if (!Active || !float.IsFinite(materialScale) || Mathf.Abs(materialScale) < 1e-6f ||
                !QuestLocalPulse.Uniform(order)) return false;
            Vector3 x = order.GetColumn(0), y = order.GetColumn(1), z = order.GetColumn(2);
            Vector3 relative = eye - (Vector3)order.GetColumn(3);
            float f = materialScale / x.sqrMagnitude;
            Vector3 local = new Vector3(Vector3.Dot(relative, x), Vector3.Dot(relative, y),
                Vector3.Dot(relative, z)) * f;
            if (!float.IsFinite(local.sqrMagnitude)) return false;
            result = new Vector4(local.x, local.y, local.z, Mathf.Sqrt(x.sqrMagnitude) / Mathf.Abs(materialScale));
            return float.IsFinite(result.w);
        }

        private static Vector4 Clamp(Vector3 c) =>
            new Vector4(Mathf.Clamp01(c.x), Mathf.Clamp01(c.y), Mathf.Clamp01(c.z), 0);

        // Three sRGB stops per program, converted once. A third stop lets
        // complementary colors change via a saturated hue instead of grey.
        private static readonly Vector4[] Colors =
        {
            Stop(0x0834f8), Stop(0x04fdff), Stop(0xff207b), // Shockwave
            Stop(0x2114c7), Stop(0x009dff), Stop(0x33ffd7), // Tide
            Stop(0x3650f5), Stop(0xd105ff), Stop(0xfdf404), // Equalizer
            Stop(0x6b00cd), Stop(0xff034f), Stop(0xff8100), // Heartbeat
            Stop(0x5011e9), Stop(0x0098ff), Stop(0x46ff52), // Aurora
            Stop(0xff0055), Stop(0x8f0fff), Stop(0x00faff), // Plasma
            Stop(0x0438e2), Stop(0x05efff), Stop(0xffad03), // VoxelWave
            Stop(0x7222f5), Stop(0xff108b), Stop(0xffea16), // Mosaic
            Stop(0x8500ff), Stop(0xff07b2), Stop(0xbdff04), // Checker
            Stop(0x007cff), Stop(0xec08ff), Stop(0x01ffe2), // PixelDust
            Stop(0xff1c29), Stop(0x6310ff), Stop(0x00fddd), // Glitch
            Stop(0x360bc8), Stop(0x03a7d6), Stop(0x36ff05), // Rain
            Stop(0x6432ff), Stop(0xec00cc), Stop(0x01f6ff), // Vortex
            Stop(0xff10ac), Stop(0x3309de), Stop(0x99ff04), // Helix
            Stop(0x290ca8), Stop(0x0062ff), Stop(0xff3812), // Gravity
            Stop(0x8003ff), Stop(0xff0565), Stop(0xffb113), // Lotus
            Stop(0x0d68e3), Stop(0x00f495), Stop(0xff0df7), // Harp
            Stop(0x350ed0), Stop(0x18e0fc), Stop(0xffd750), // Crystal
            Stop(0xff5e06), Stop(0xff0c55), Stop(0x00cafa), // Comets
            Stop(0x3945ff), Stop(0x21fcff), Stop(0xacff21), // Fountain
            Stop(0x2413cc), Stop(0xfa1717), Stop(0xffea0d), // Supernova
            Stop(0x00d6ff), Stop(0x8400fa), Stop(0xff006e), // Fireworks
            Stop(0x6310ec), Stop(0xf8037a), Stop(0xff9209), // Shards
            Stop(0x0a1ee1), Stop(0x02efe6), Stop(0xdfff19), // Fireflies
            Stop(0x104661), Stop(0xe23432), Stop(0xffdc79), // Fan
            Stop(0x183368), Stop(0x79d7ce), Stop(0xffbf3e), // Paperfold
            Stop(0x234cff), Stop(0x19f6d5), Stop(0xffae36), // Zipper
            Stop(0x24368e), Stop(0x15d4cc), Stop(0xffbb46), // Hourglass
            Stop(0x243b98), Stop(0xed4256), Stop(0xffda84), // Letterpress
            Stop(0x345978), Stop(0xdf872b), Stop(0xffe3a0), // VaultDial
            Stop(0x401457), Stop(0xff851a), Stop(0xfff6a2), // Honeycomb
            Stop(0x085969), Stop(0x31dc84), Stop(0xffdf73), // Fern
            Stop(0x103964), Stop(0xff5968), Stop(0xffe692), // Coral
            Stop(0x3157b7), Stop(0x4ce7d4), Stop(0xffb993), // Pearl
            Stop(0x28dcff), Stop(0xf6fff9), Stop(0xff68ad), // Bubbles
            Stop(0x122528), Stop(0xb55c22), Stop(0xffdf71), // Veins
            Stop(0x395aff), Stop(0x98f8ef), Stop(0xff934a), // Lens
            Stop(0x355dfa), Stop(0x59f6ce), Stop(0xff6b45), // Moire
            Stop(0x2733ed), Stop(0xacffff), Stop(0xff501c), // NeonCut
            Stop(0x085263), Stop(0x16f882), Stop(0xdcff69), // Radar
            Stop(0x035184), Stop(0x23dfcf), Stop(0xffeda3), // Caustics
            Stop(0x092659), Stop(0x00cce8), Stop(0xfff2cc), // Cyanotype
            Stop(0x291249), Stop(0xd31845), Stop(0xffca61), // Curtain
            Stop(0x4237a1), Stop(0xe04b93), Stop(0xffe3a3), // Ribbon
            Stop(0x243e78), Stop(0x6acaba), Stop(0xff8955), // Ink
            Stop(0x423750), Stop(0xef5328), Stop(0xffed98), // Embers
            Stop(0x426bff), Stop(0x26d7ac), Stop(0xffaf45), // Weave
            Stop(0x15cbff), Stop(0xd5beff), Stop(0xff871b), // Spotlight
            Stop(0x4234cf), Stop(0x13ebc1), Stop(0xff853d), // Turbulence
            Stop(0x2459a6), Stop(0x24d6c1), Stop(0xff9a42), // Fracture
            Stop(0x0b5675), Stop(0x48cc86), Stop(0xffd16b), // Terraces
            Stop(0x3334bc), Stop(0x00c8c0), Stop(0xffad37), // Smear
            Stop(0x3546cd), Stop(0x23efa7), Stop(0xff964c), // WaveTrain
            Stop(0x423dff), Stop(0x12efc5), Stop(0xff9942), // Triad
            Stop(0x087884), Stop(0x91e657), Stop(0xffad38), // Crown
            Stop(0x275afa), Stop(0x39efcf), Stop(0xff723c), // Strata
            Stop(0x00cfe8), Stop(0xc7bbff), Stop(0xff6254), // ResonantGlass
            Stop(0x4237ac), Stop(0xda4273), Stop(0xffcf69), // Membrane
            Stop(0x243bd1), Stop(0xdd468f), Stop(0xffcf69), // Drop
            Stop(0x2459de), Stop(0x32e5d1), Stop(0xff9750), // ResonantSphere
            Stop(0x24335e), Stop(0xb95732), Stop(0xffdfa3), // Oil
            Stop(0x8575e3), Stop(0x38d4c3), Stop(0xffca64), // Impression
            Stop(0x367b9b), Stop(0xd38467), Stop(0xfff7e2), // Wash
            Stop(0x234ddb), Stop(0x1ed483), Stop(0xff6330), // Stipple
            Stop(0x324f78), Stop(0xb64524), Stop(0xffdc92), // Knife
            Stop(0x1b2030), Stop(0xb55b3a), Stop(0xffe1af), // Woodcut
            Stop(0x1a2028), Stop(0x797a78), Stop(0xf5eee2), // Charcoal
            Stop(0x102c2c), Stop(0xad6037), Stop(0xe4efd4), // Engraving
            Stop(0x1e3ba1), Stop(0xef4541), Stop(0xffce50), // Screenprint
            Stop(0x08205c), Stop(0x348ad6), Stop(0xedfcff), // Blueprint
            Stop(0x384eff), Stop(0x0ec6b1), Stop(0xff6830), // LeadGlass
            Stop(0x12354a), Stop(0xc57821), Stop(0xffe08a), // Kintsugi
            Stop(0x48777d), Stop(0xd39263), Stop(0xe5d09c), // Tessera
            Stop(0x456885), Stop(0xc56a3e), Stop(0xf7e3c2), // Fresco
            Stop(0x3c63c1), Stop(0xd33357), Stop(0xf5bb54), // LoomGobelin
            Stop(0x234761), Stop(0xbb6037), Stop(0xf9d99d), // Cubist
            Stop(0x32dacb), Stop(0xe54a85), Stop(0xffe797), // Cutout
            Stop(0x19397d), Stop(0xee3971), Stop(0xffe860), // PopDots
            Stop(0x5530bc), Stop(0x11cb98), Stop(0xff6026), // Fauve
            Stop(0x0c0f1b), Stop(0x624169), Stop(0xffcb78), // NegativeSpace
            Stop(0x42165f), Stop(0xcf2747), Stop(0xffbd62), // Concertina
            Stop(0x132d72), Stop(0x1bcfc2), Stop(0xffe68d), // Pendulum
            Stop(0x173953), Stop(0xd07828), Stop(0xfff2aa), // Escapement
            Stop(0x3254dd), Stop(0xf34791), Stop(0xffde79), // Carousel
            Stop(0x273458), Stop(0xce3657), Stop(0xffe4bb), // Typewriter
            Stop(0x193469), Stop(0x58ce92), Stop(0xffab4b), // Elevator
            Stop(0x4523a2), Stop(0x28cfe9), Stop(0xf8fa91), // Gyroscope
            Stop(0x174850), Stop(0xa27042), Stop(0xffd485), // Drawbridge
            Stop(0x184ebe), Stop(0x72d794), Stop(0xfff3bb), // Windmill
            Stop(0x213872), Stop(0x67bbd4), Stop(0xff823c), // Scissors
            Stop(0x243f87), Stop(0x41c7ec), Stop(0xfff6cf), // Avalanche
            Stop(0x472c75), Stop(0xe78142), Stop(0xffefad), // Dunes
            Stop(0x11296b), Stop(0x1ce1b9), Stop(0xfff8cc), // Geyser
            Stop(0x213555), Stop(0xc9435b), Stop(0xffdc65), // Fault
            Stop(0x260f37), Stop(0xec3f14), Stop(0xffef69), // Lava
            Stop(0x181c4e), Stop(0x128d82), Stop(0xc8ff85), // Sinkhole
            Stop(0x24274a), Stop(0x9373d2), Stop(0xff9851), // Basalt
            Stop(0x2b185b), Stop(0xbd4bd9), Stop(0xffe0ad), // Geode
            Stop(0x123f53), Stop(0x48a88b), Stop(0xffdc95), // Fossil
            Stop(0x16454d), Stop(0xb98a46), Stop(0xfff17c), // Quicksand
            Stop(0x65113e), Stop(0xff5126), Stop(0xfff28a), // SolarFlare
            Stop(0x160d4b), Stop(0x8659ff), Stop(0xbaffff), // Pulsar
            Stop(0x05142c), Stop(0xd45436), Stop(0xfff4bd), // Eclipse
            Stop(0x202061), Stop(0xed2851), Stop(0xfff3a6), // Meteor
            Stop(0x130831), Stop(0x15b9ca), Stop(0xfff3cb), // GravityLens
            Stop(0x181e4b), Stop(0x728cff), Stop(0xffd379), // StarMap
            Stop(0x242064), Stop(0x29b8fd), Stop(0xfff6d8), // Satellite
            Stop(0x254b8e), Stop(0x70deca), Stop(0xfff5a6), // SolarSail
            Stop(0x190e3f), Stop(0xda449a), Stop(0xffde9a), // Nebula
            Stop(0x2b1265), Stop(0xff573d), Stop(0xfff6b8), // Quasar
            Stop(0x095663), Stop(0x62da48), Stop(0xffe663), // FrogHop
            Stop(0x2a2166), Stop(0xcf6da9), Stop(0xffcf69), // Moth
            Stop(0x172684), Stop(0x22e8e4), Stop(0xffa3c1), // Jelly
            Stop(0x064056), Stop(0x18c894), Stop(0xdbf564), // Kelp
            Stop(0x143390), Stop(0x69cdec), Stop(0xffa558), // Flock
            Stop(0x372462), Stop(0xc05447), Stop(0xffc477), // Pawprints
            Stop(0x164763), Stop(0x9cdb39), Stop(0xff8e31), // Caterpillar
            Stop(0x152378), Stop(0x06bc9d), Stop(0xffbb32), // Peacock
            Stop(0x273d86), Stop(0xe27369), Stop(0xfff2ce), // Shell
            Stop(0x085353), Stop(0x86c541), Stop(0xff7950), // Cactus
            Stop(0x24248d), Stop(0x36d8af), Stop(0xffe696), // Strings
            Stop(0x2045ab), Stop(0xe94972), Stop(0xffd144), // Drumsticks
            Stop(0x1e4673), Stop(0x47bfc6), Stop(0xffbd52), // Bell
            Stop(0x2454b0), Stop(0x9ee8f5), Stop(0xffbda0), // Breath
            Stop(0x452172), Stop(0xd65380), Stop(0xffc27c), // Bow
            Stop(0x202350), Stop(0x97d1ed), Stop(0xffe2a2), // Keys
            Stop(0x095977), Stop(0x88db72), Stop(0xffd55c), // Reed
            Stop(0x341357), Stop(0xd644b0), Stop(0xff9963), // Vinyl
            Stop(0x3933a8), Stop(0xff6173), Stop(0xfff4bb), // Conductor
            Stop(0x193d9f), Stop(0x16dec2), Stop(0xff7b32), // Orchestra
            Stop(0x2123bc), Stop(0xec29ff), Stop(0xedff63), // Kaleidoscope
            Stop(0x182975), Stop(0x0ed8c8), Stop(0xffa675), // Infinity
            Stop(0x050318), Stop(0x7912dd), Stop(0xeaff23), // Hypnotic
            Stop(0x281053), Stop(0x13cfff), Stop(0xff5821), // OpTunnel
            Stop(0x2210ff), Stop(0x2aff92), Stop(0xff341e), // Prism
            Stop(0x062e46), Stop(0x36e39f), Stop(0xffc142), // Truchet
            Stop(0x4222a6), Stop(0xff247e), Stop(0xffe89a), // Spiro
            Stop(0x181044), Stop(0xa75eff), Stop(0xffde8d), // Rorschach
            Stop(0x0e124f), Stop(0x1adfff), Stop(0xfb5489), // Lissajous
            Stop(0x194efc), Stop(0xb024d5), Stop(0xffae16), // Tachyon
            Stop(0x133566), Stop(0x3fcdf4), Stop(0xffbe31), // BlueprintRise
            Stop(0x2d196d), Stop(0x9072ff), Stop(0xffe7b2), // Archway
            Stop(0x063c60), Stop(0x17cda3), Stop(0xffdb77), // Shutters
            Stop(0x193552), Stop(0x77e3ff), Stop(0xff9135), // Escalator
            Stop(0x322a87), Stop(0xff6549), Stop(0xfff3a0), // Canopy
            Stop(0x242d53), Stop(0xc57662), Stop(0xfff0c8), // Vault
            Stop(0x082843), Stop(0xff7045), Stop(0xffefc0), // Domino
            Stop(0x2341b1), Stop(0x12ee9e), Stop(0xffdf4d), // Stadium
            Stop(0x143443), Stop(0xd67830), Stop(0xfff45a), // Crane
            Stop(0x0b1348), Stop(0xbc4cf2), Stop(0xffcd67), // Metropolis
            Stop(0x2434b3), Stop(0xfa287b), Stop(0xffec76), // Pinball
            Stop(0x193777), Stop(0x68ddd0), Stop(0xff6a3e), // Magnetic
            Stop(0x324283), Stop(0xd74892), Stop(0xffd898), // Elastic
            Stop(0x304665), Stop(0xbc7641), Stop(0xfff0ab), // Rope
            Stop(0x562bba), Stop(0x25d7ee), Stop(0xff9950), // Slinky
            Stop(0x18469e), Stop(0x2bccf7), Stop(0xfff6cf), // Droplet
            Stop(0x0b675e), Stop(0xe34444), Stop(0xfff4bf), // Billiards
            Stop(0x21163d), Stop(0x883b54), Stop(0xffae46), // TarPit
            Stop(0x135a92), Stop(0xe6e3bc), Stop(0xfb5037), // Compass
            Stop(0x103c71), Stop(0x29c8c0), Stop(0xfff1ae), // Sailboat
        };

        private static Vector4 Stop(int rgb)
        {
            float Linear(int channel)
            {
                float c = (channel & 255) / 255f;
                return c <= .04045f ? c / 12.92f : Mathf.Pow((c + .055f) / 1.055f, 2.4f);
            }
            return new Vector4(Linear(rgb >> 16), Linear(rgb >> 8), Linear(rgb), 0);
        }
    }
}
