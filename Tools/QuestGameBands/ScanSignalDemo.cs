/// <summary>
/// Silent test input for a packed scan. No audio device, playback or analysis.
/// Sample on an absolute clock to reproduce the same events at any frame rate.
/// </summary>
public readonly struct ScanSignalDemo
{
    public enum Program { Sequence, Bass, Mid, High, Beat, Alternating, Pair, Silence, Game }
    public const double Duration = 12;
    private const float HandPeak = .4f;
    public readonly Program Stage;
    public readonly float Bass, Mid, High, Beat, First, Second;
    public bool Pair => First != 0 && Second != 0;
    public bool Hit => Beat != 0 || First != 0 || Second != 0;

    private ScanSignalDemo(Program stage, float bass = 0, float mid = 0, float high = 0,
        float beat = 0, float first = 0, float second = 0)
    {
        Stage = stage;
        Bass = bass;
        Mid = mid;
        High = high;
        Beat = beat;
        First = first;
        Second = second;
    }

    private static float Smooth(double t)
    {
        if (t <= 0) return 0f;
        if (t >= 1) return 1f;
        return (float)(t * t * (3 - 2 * t));
    }

    /// <summary>
    /// Seconds 0–3 isolate each band, 3–6 add the beat, 6–9 alternate hits,
    /// 9–11 overlap hits with a 40 ms offset, 11–12 are silent. Then repeat.
    /// Individual programs repeat without advancing to the next stage.
    /// </summary>
    public static ScanSignalDemo Sample(double elapsed, Program mode = Program.Sequence)
    {
        if (!double.IsFinite(elapsed) || elapsed < 0 ||
            (uint)mode >= (uint)Program.Silence) return new ScanSignalDemo(Program.Silence);

        double t = elapsed % Duration;
        bool sequence = mode == Program.Sequence;
        if (sequence)
            mode = t < 1 ? Program.Bass : t < 2 ? Program.Mid : t < 3 ? Program.High :
                t < 6 ? Program.Beat : t < 9 ? Program.Alternating : t < 11 ? Program.Pair : Program.Silence;
        if (mode == Program.Silence) return new ScanSignalDemo(mode);
        double fraction = elapsed % 1;
        if ((uint)mode <= (uint)Program.High)
        {
            float level = .9f * Smooth(4 * fraction * (1 - fraction));
            return new ScanSignalDemo(mode, mode == Program.Bass ? level : 0,
                mode == Program.Mid ? level : 0, mode == Program.High ? level : 0);
        }

        // Keep the hit boundaries on the original timeline, including the
        // second hit's exact release. No catch-up events after a missed draw.
        double marker = elapsed - elapsed % .5;
        float hit = ScanSignalSetup.HitLevelAt(elapsed, marker, 1f);
        float first = 0, second = 0;
        if (mode == Program.Pair)
        {
            first = HandPeak * hit;
            second = -HandPeak * ScanSignalSetup.HitLevelAt(elapsed, marker + .04, 1f);
        }
        else if (mode == Program.Alternating)
        {
            if (fraction < .5) first = HandPeak * hit;
            else second = -HandPeak * hit;
        }

        // Isolated motion programs carry no tint. During the sequence the
        // same moving color continues underneath each kind of hit.
        float low = 0, mid = 0, high = 0;
        if (sequence)
        {
            double from = mode == Program.Beat ? 3 : mode == Program.Alternating ? 6 : 9;
            double end = mode == Program.Beat ? 6 : mode == Program.Alternating ? 9 : 11;
            float amount = .72f * Smooth((t - from) * 4) * Smooth((end - t) * 4);
            low = amount * Band(t);
            mid = amount * Band(t - 1);
            high = amount * Band(t - 2);
        }
        return new ScanSignalDemo(mode, low, mid, high,
            mode == Program.Beat ? hit : 0, first, second);
    }

    private static float Band(double t)
    {
        double value = .5 + .5 * System.Math.Cos(t * (2 * System.Math.PI / 3));
        return (float)(value * value);
    }

    // Main-thread bridge. Keep one writer for each scan so a manual seek
    // within the same frame can release this writer's previous hand input.
    public struct Writer
    {
        private SplatXR.SplatAudioResponse pairOwner;
        private int pairFrame;

        public bool Apply(SplatXR.SplatAudioResponse response, UnityEngine.Vector3 center,
            in ScanSignalDemo values) => Apply(response, center, values, default, default, 0f);

        /// <summary>Optionally color the two hand positions in linear RGB, independently of the music.</summary>
        public bool Apply(SplatXR.SplatAudioResponse response, UnityEngine.Vector3 center,
            in ScanSignalDemo values, UnityEngine.Vector3 firstRgb, UnityEngine.Vector3 secondRgb, float mix)
        {
            if (!response || !response.CanAcceptSignals) return false;
            if (ReferenceEquals(response, pairOwner) && pairFrame == UnityEngine.Time.frameCount)
                response.ResetSignals();
            pairOwner = null;
            if (!response.SetFrame(values.Bass, values.Mid, values.High, values.Beat)) return false;
            if (values.First == 0 && values.Second == 0) return true;
            // Color can reach the selected mix even with deliberately small motion.
            float gain = float.IsFinite(mix) ? UnityEngine.Mathf.Clamp01(mix) / HandPeak : 0f;
            if (!response.SetPulseFrame(
                new SplatXR.QuestLocalPulse(center + new UnityEngine.Vector3(.29f, 0, 0), .65f, values.First, firstRgb, gain),
                new SplatXR.QuestLocalPulse(center + new UnityEngine.Vector3(-.17f, .14f, 0), .5f, values.Second, secondRgb, gain)))
                return false;
            pairOwner = response;
            pairFrame = UnityEngine.Time.frameCount;
            return true;
        }
    }
}
