using UnityEngine;

namespace SplatXR
{
    // One instance per live source. Feed once before both eyes. The fixed grid
    // is in seconds, but the phase at each sample comes from the measured beat.
    internal sealed class QuestWingHistory
    {
        private const int Mask = 255;
        private const int Steps = 13;
        private const int Oldest = 19;
        private const double Interval = 1.0 / 32.0;

        private struct Frame
        {
            public double Seconds;
            public Vector4 Signal;
            public float Beat;
        }

        private readonly Frame[] ring = new Frame[Mask + 1];
        private int first, last = -1;

        // Index 0 is now. Older ticks can be negative just after beat 64 wraps.
        internal readonly Vector4[] Signals = new Vector4[Steps];
        internal readonly Vector4[] Ticks = new Vector4[Steps];

        internal void Reset()
        {
            first = 0;
            last = -1;
            for (int i = 0; i < Steps; ++i)
                Signals[i] = Ticks[i] = default;
        }

        private static bool Level(float x) => x >= 0f && x <= 1f;
        private static double Delta(double difference) => (difference + 96.0) % 64.0 - 32.0;
        private static double Mix(double a, double b, double fraction) => a + (b - a) * fraction;

        private static double Follow(double level, double target, double attack, double release) =>
            level + (target - level) * (target > level ? attack : release);

        internal bool Push(double seconds, Vector4 signal, float beatModulo64)
        {
            // Conversion of a double just below 64 to QuestSplatField.Clock.x
            // can round to exactly 64. Keep that value aligned with the live head.
            if (!double.IsFinite(seconds) || seconds < 0 ||
                !(beatModulo64 >= 0f && beatModulo64 <= 64f) ||
                !Level(signal.x) || !Level(signal.y) || !Level(signal.z) || !Level(signal.w))
            {
                Reset();
                return false;
            }

            if (last >= 0)
            {
                double gap = seconds - ring[last].Seconds;
                if (gap == 0)
                {
                    if (ring[last].Beat == beatModulo64 && ring[last].Signal.Equals(signal)) return true;
                    // Repeated rendering at one timestamp can update the source.
                    // Replace its last point without creating a zero interval.
                    if (last == first) Reset();
                    else last = (last - 1) & Mask;
                }
                if (gap < 0 || gap > .35) Reset();
            }

            int next = (last + 1) & Mask;
            if (last >= 0 && next == first) first = (first + 1) & Mask;
            last = next;
            ring[last] = new Frame { Seconds = seconds, Signal = signal, Beat = beatModulo64 };

            // Restart the envelope at the left edge of the 20-sample window.
            // The first seven steps settle the filter before the visible tail.
            double bass = 0, mid = 0, high = 0, hit = 0;
            int cursor = first;
            for (int k = Oldest; k >= 0; --k)
            {
                double time = seconds - k * Interval;
                while (cursor != last && ring[(cursor + 1) & Mask].Seconds <= time)
                    cursor = (cursor + 1) & Mask;
                if (k == Oldest) first = cursor; // Retain the lower interpolation bracket.
                ref readonly Frame a = ref ring[cursor];
                ref readonly Frame b = ref ring[cursor == last ? cursor : (cursor + 1) & Mask];
                double g = cursor == last || time <= a.Seconds
                    ? 0.0 : (time - a.Seconds) / (b.Seconds - a.Seconds);

                // Before source time zero the player uses silence. At a positive
                // seek or live start it holds the first measured value to the left.
                bass = Follow(bass, time < 0 ? 0 : Mix(a.Signal.x, b.Signal.x, g), .31, .18);
                mid  = Follow(mid,  time < 0 ? 0 : Mix(a.Signal.y, b.Signal.y, g), .35, .20);
                high = Follow(high, time < 0 ? 0 : Mix(a.Signal.z, b.Signal.z, g), .46, .23);
                hit  = Follow(hit,  time < 0 ? 0 : Mix(a.Signal.w, b.Signal.w, g), .51, .31);
                if (k >= Steps) continue;

                Signals[k] = new Vector4((float)bass, (float)mid, (float)high, (float)hit);
                double beat = a.Beat + g * Delta((double)b.Beat - a.Beat);
                float phase = k == 0 ? beatModulo64 : (float)(beatModulo64 + Delta(beat - beatModulo64));
                Ticks[k] = new Vector4(phase, 0f, 0f, 0f);
            }
            return true;
        }
    }
}
