using System;

namespace SplatXR
{
    public enum PassageStage : byte
    {
        Idle, Dissolving, Covered, Loading, Restoring, RetryRequired, Assembling
    }

    // The scan and the independent horizon receive exactly the same four floats.
    public readonly struct PassageFrame
    {
        public readonly float U, Beat64, Bass, Treble;

        internal PassageFrame(float u, double beat, float bass, float treble)
        {
            U = u;
            Beat64 = (float)(beat % 64.0);
            Bass = bass;
            Treble = treble;
        }
    }

    /// <summary>
    /// One clock per viewer. The owner handles archive access, resource lifetimes
    /// and presentation fences. Keep this value in a field across callbacks.
    /// </summary>
    public struct PassageClock
    {
        public PassageStage Stage { get; private set; }
        public bool Active => Stage != PassageStage.Idle;
        public bool Resident => Stage == PassageStage.Idle || Stage == PassageStage.Dissolving ||
                                Stage == PassageStage.Covered || Stage == PassageStage.Assembling;
        public ulong Pending { get; private set; }
        // Includes completed loops even while the audio master is absent.
        // A load callback can use Ready(ticket, Beat) in either clock mode.
        public double Beat => last;
        public PassageFrame Frame => new PassageFrame(u, last, bass, treble);

        double last, start;
        float u, from, bass, treble;
        ulong serial;

        static bool Valid(double beat) => beat >= 0 && beat < 1e12;
        static float Unit(float x) => float.IsFinite(x) ? Math.Clamp(x, 0f, 1f) : 0f;

        // Absolute song beats, including completed loops. Silence is allowed.
        public bool Begin(double beat)
        {
            if (Active || !Valid(beat)) return false;
            last = beat;
            start = Math.Ceiling(beat);
            Stage = PassageStage.Dissolving;
            return true;
        }

        public bool Advance(double beat, float low, float high)
        {
            if (!Active || !Valid(beat) || beat < last) return false;
            double step = beat - last;
            last = beat;
            float blend = (float)Math.Min(.25, step / (.16 + step));
            bass += blend * (Unit(low) - bass);
            treble += blend * (Unit(high) - treble);

            // Four beats from a whole-beat boundary. A skipped frame cannot
            // expose a large fraction of the view at once. Catch up afterwards.
            float ramp = (float)Math.Max(0, (beat - start) * .25);
            float limit = (float)Math.Min(1.0 / 48, .50 * step);
            if (Stage == PassageStage.Dissolving)
            {
                u = Math.Min(1f, Math.Min(ramp, u + limit));
                if (u == 1f) Stage = PassageStage.Covered;
            }
            else if (Stage == PassageStage.Assembling)
            {
                u = Math.Max(0f, Math.Max(from - ramp, u - limit));
                if (u == 0f) FinishResident();
            }
            return true;
        }

        // Continue a cancelled or interrupted passage if the audio master stops.
        public bool AdvanceWithoutAudio(double seconds) =>
            seconds >= 0 && double.IsFinite(seconds) && Advance(last + 2.0 * seconds, 0, 0);

        void Request(PassageStage phase)
        {
            serial = unchecked(serial + 1);
            if (serial == 0) ++serial;
            Pending = serial;
            Stage = phase;
        }

        // Call after showing a covered frame and releasing the source. Zero
        // means the call is out of sequence and no new load should be started.
        public ulong ReleaseConfirmed()
        {
            if (Stage != PassageStage.Covered) return 0;
            Request(PassageStage.Loading);
            return Pending;
        }

        void Reveal(double firstBeat)
        {
            Pending = 0;
            from = u;
            start = firstBeat;
            Stage = PassageStage.Assembling;
        }

        // Publish only a verified, resident scan with a submitted covered frame.
        public bool Ready(ulong ticket, double beat)
        {
            if (ticket == 0 || ticket != Pending || !Valid(beat) || beat < last) return false;
            last = beat;
            Reveal(Math.Ceiling(beat));
            return true;
        }

        // A failed destination requests the original archive. A failed
        // restoration requires a visible retry affordance, never a false Idle.
        public bool Failed(ulong ticket)
        {
            if (ticket == 0 || ticket != Pending) return false;
            if (Stage == PassageStage.Loading) Request(PassageStage.Restoring);
            else
            {
                Pending = 0;
                Stage = PassageStage.RetryRequired;
            }
            return true;
        }

        public bool Retry()
        {
            if (Stage != PassageStage.RetryRequired) return false;
            Request(PassageStage.Restoring);
            return true;
        }

        // Keep the resident scan. During a load the caller must cancel the
        // destination and reload the old archive under the new Pending ticket.
        public bool Abort()
        {
            if (Stage == PassageStage.Loading)
            {
                Request(PassageStage.Restoring);
                return true;
            }
            if (Stage != PassageStage.Dissolving && Stage != PassageStage.Covered)
                return false;
            if (u <= 0f) return FinishResident();
            Reveal(last);
            return true;
        }

        /// <summary>
        /// End a released swap without animation after the host verifies the
        /// new resident scan. For example, tracking may have been lost during
        /// loading. Restore the material and clear the field in the same frame.
        /// Never call this on an IO failure or on a simulated cover receipt.
        /// </summary>
        public bool FinishVerifiedLoad(ulong ticket)
        {
            if (ticket == 0 || ticket != Pending ||
                (Stage != PassageStage.Loading && Stage != PassageStage.Restoring)) return false;
            ResetKeepingSerial();
            return true;
        }

        void ResetKeepingSerial()
        {
            ulong keep = serial;
            this = default;
            serial = keep;
        }

        // Emergency stop for teardown with a valid scan. Reset the field and
        // restore the owner's material opacity in the same frame.
        public bool FinishResident()
        {
            if (!Resident) return false;
            ResetKeepingSerial();
            return true;
        }
    }
}
