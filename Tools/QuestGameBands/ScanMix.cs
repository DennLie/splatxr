using System.Diagnostics;
using SplatXR;
using UnityEngine;

namespace SplatXR.GameInput
{
    // Keep this binding separate from the version-independent GameAudio values.
    // One writer per receiver. Reuse it for the receiver's full lifetime.
    public sealed class ScanMix
    {
        readonly AudioFeed feed = new AudioFeed();
        public ScanSignal LastSignal { get; private set; }
        public GameAudio LastInput => feed.LastInput;

        public bool TryFrame(in GameAudio input, long now, bool allowed, float approved,
            QuestEffectMix preset, Vector3 anchor, out QuestMixFrame frame, MusicPosition position = default)
        {
            frame = default;
            LastSignal = default;
            if (!preset.Valid || !(approved >= 0f && approved <= 1f))
            {
                feed.Close(now);
                return false;
            }
            preset.Master *= approved;
            var signal = feed.Read(input, now, allowed && preset.Master > 0 &&
                preset.Muted != QuestMixMute.All, position);
            if (!signal.Active) return true; // Explicit empty frame, including paint and hands.
            if (preset.TrySample(anchor, signal.Beat64,
                new Vector3(signal.Bass, signal.Mid, signal.High), signal.Onset,
                out frame, quietMetres: 2f))
            {
                LastSignal = signal;
                return true;
            }
            feed.Close(now);
            frame = default;
            return false;
        }

        public bool Push(SplatAudioResponse target, in GameAudio input, bool allowed,
            float approved, QuestEffectMix preset, Vector3 anchor,
            QuestLocalPulse left = default, QuestLocalPulse right = default, MusicPosition position = default)
        {
            long now = Stopwatch.GetTimestamp();
            if (!target || !target.isActiveAndEnabled)
            {
                LastSignal = default;
                feed.Close(now);
                return false;
            }
            bool valid = TryFrame(input, now, allowed, approved, preset, anchor, out var frame, position);
            if (frame.HandGain <= 0f) left = right = default;
            if (target.SetMixFrame(frame, left, right)) return valid;
            // A rejected input must not leave the previous writer's state visible.
            Stop(target);
            return false;
        }

        public void Stop(SplatAudioResponse target)
        {
            LastSignal = default;
            feed.Reset(Stopwatch.GetTimestamp());
            if (target) target.ResetSignals();
        }
    }
}
