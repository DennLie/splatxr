// Optional game-side adapter for SplatXR. No Unity calls or retained mixer samples.
using System;
using System.Threading;

namespace SplatXR.GameInput
{
    // One instance per audio configuration. Exactly one producer (mixer), one reader (game).
    internal sealed class SplatBandMeter
    {
        internal readonly struct Packet
        {
            public readonly float Low, Mid, High;
            public readonly double BassTime, DetailTime;
            internal readonly int Generation;
            internal readonly double Origin;
            public Packet(float low, float mid, float high, double lowTime, double highTime, int generation, double origin)
            {
                Low = low; Mid = mid; High = high;
                Generation = generation;
                Origin = origin;
                BassTime = lowTime;
                DetailTime = highTime;
            }
        }

        // Two complementary second-order Butterworth branches at each split.
        // Each channel owns its delay elements. Square before combining channels.
        readonly struct Pair
        {
            readonly double lp, hp, a1, a2;
            public Pair(double freq, int rate)
            {
                double k = Math.Tan(Math.PI * freq / rate);
                double q = Math.Sqrt(2) * k;
                double n = 1 / (1 + q + k*k);
                lp = k*k*n;
                hp = n;
                a1 = 2 * (k*k-1) * n;
                a2 = (1-q+k*k) * n;
            }

            // Shared denominator, two different numerators in direct form II.
            public void Split(double input, ref State state, out double low, out double high)
            {
                double y = input - a1*state.Y1 - a2*state.Y2;
                if (Math.Abs(y)<1e-25) y = 0;
                low = lp*(y + 2*state.Y1 + state.Y2);
                high = hp*(y - 2*state.Y1 + state.Y2);
                state.Y2 = state.Y1;
                state.Y1 = y;
            }
        }

        struct State { public double Y1, Y2; }
        struct Power { public double Low, Mid, High; }

        readonly Pair bass, detail;
        readonly State[] first = new State[8], second = new State[8];
        readonly Power[] history = new Power[4];
        readonly Packet[] messages = new Packet[65];
        readonly int sampleRate;
        int channels, step, left, head, tail, dropped, rejected;
        Power sum;
        double previous, buffered, origin, newestOrigin;
        long frames;
        int generation;

        // Only the writer advances the stream identity. Pending messages from a
        // previous layout or interrupted stream are invalid even if still queued.
        void Invalidate()
        {
            channels = 0;
            Volatile.Write(ref generation, unchecked(generation+1));
        }

        internal int Dropped => Volatile.Read(ref dropped);
        internal int Rejected => Volatile.Read(ref rejected);

        internal SplatBandMeter(int sampleRate)
        {
            if (sampleRate < 8000 || sampleRate > 192000)
                throw new ArgumentOutOfRangeException(nameof(sampleRate));
            this.sampleRate = sampleRate;
            bass = new Pair(180, sampleRate);
            detail = new Pair(2400, sampleRate);
        }

        // Boundaries are floor(k * Fs / 200). At 44.1 kHz they alternate 220/221.
        int NextLength() => ((step + 1)*sampleRate)/200 - (step*sampleRate)/200;

        void Begin(int count)
        {
            for (int i = 0; i < first.Length; i++) first[i] = second[i] = default;
            for (int i = 0; i < history.Length; i++) history[i] = default;
            sum = default;
            step = 0;
            channels = count;
            buffered = 0;
            left = NextLength();
        }

        // Mixer thread only. endSeconds is the monotonic availability time of
        // this block, not a prediction of the physical speaker or display time.
        internal void Process(float[] input, int count, double endSeconds)
        {
            if (input == null || count < 1 || count > 8 || input.Length == 0 ||
                input.Length % count != 0 || !double.IsFinite(endSeconds))
            {
                Invalidate();
                Volatile.Write(ref rejected, unchecked(rejected+1));
                return;
            }
            double duration = input.Length/(double)(count*sampleRate);
            if (channels != 0 && (channels != count || endSeconds < previous)) Invalidate();
            if (channels != 0)
            {
                double gap = endSeconds - previous - duration;
                // The mixer can submit several blocks ahead of time. Allow
                // the following wait to use that lead plus one analysis step.
                // A long unexplained gap invalidates queued messages as well.
                if (gap > .100 && gap > buffered + .005) Invalidate();
                else if (gap >= .020 - .5/sampleRate && Silent(input))
                {
                    // A silent block after a missing window must not reissue
                    // the energy of the previous filter tail with a fresh date.
                    if (gap > .100) Invalidate();
                    else Begin(count);
                }
                else buffered = Math.Max(0, Math.Min(.250, buffered - gap));
            }
            if (channels == 0) Begin(count);
            previous = endSeconds;
            frames += input.Length/count;
            origin = endSeconds - frames/(double)sampleRate;
            // Keep the sample clock advancing even when the queue is full.
            Volatile.Write(ref newestOrigin, origin);
            int i = 0;
            while (i < input.Length)
            {
                for (int c = 0; c < count; ++c)
                {
                    float x = input[i++];
                    if (!float.IsFinite(x)) x = 0;
                    else if (x > 8) x = 8;
                    else if (x < -8) x = -8;
                    bass.Split(x, ref first[c], out double l, out double h);
                    detail.Split(h, ref second[c], out double m, out double t);
                    sum.Low += l*l;
                    sum.Mid += m*m;
                    sum.High += t*t;
                }
                if (--left != 0) continue;
                Close(endSeconds - (input.Length-i)/(double)(count*sampleRate));
                step = (step + 1) % 200;
                left = NextLength();
                sum = default;
            }
        }

        static bool Silent(float[] input)
        {
            foreach (float x in input)
                if (x != 0f && float.IsFinite(x)) return false;
            return true;
        }

        void Close(double end)
        {
            int k = step & 3;
            history[k] = sum;
            Power last = history[(k+3)&3];
            double low = sum.Low + last.Low + history[(k+2)&3].Low + history[(k+1)&3].Low;
            // Use the exact integer counts even when 10/20 ms are fractional.
            // One virtual prior second includes implicit silence at startup.
            int endFrame = (step + 201)*sampleRate/200;
            int shortCount = endFrame - (step + 199)*sampleRate/200;
            int longCount = endFrame - (step + 197)*sampleRate/200;
            int frames10 = shortCount*channels;
            int next = (head + 1) % messages.Length;
            if (next == Volatile.Read(ref tail))
            {
                Volatile.Write(ref dropped, unchecked(dropped+1));
                return;
            }
            messages[head] = new Packet(
                (float)Math.Sqrt(low/(longCount*channels)),
                (float)Math.Sqrt((sum.Mid+last.Mid)/frames10),
                (float)Math.Sqrt((sum.High+last.High)/frames10),
                end - longCount/(2.0*sampleRate), end - shortCount/(2.0*sampleRate), generation, origin);
            Volatile.Write(ref head, next);
        }

        // Main thread only. Consume every ready entry, not only the latest silence.
        internal bool TryTake(out Packet item) => TryTake(out item, out _);

        internal bool TryTake(out Packet item, out double lag)
        {
            lag = 0;
            int stop = Volatile.Read(ref head);
            while (tail != stop)
            {
                item = messages[tail];
                // At a fixed sample rate the elapsed sample count gives a
                // lower bound on packet age. Catch-up callbacks can make
                // the observed host-clock difference much smaller.
                lag = Math.Max(0, item.Origin - Volatile.Read(ref newestOrigin));
                Volatile.Write(ref tail, (tail + 1) % messages.Length);
                if (item.Generation == Volatile.Read(ref generation)) return true;
            }
            item = default;
            lag = 0;
            return false;
        }
    }
}
