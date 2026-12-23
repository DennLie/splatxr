using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace SplatXR
{
    // One timing read for the whole application. A provider may expose either,
    // both or neither measurement. Never infer GPU time from a compositor rate.
    internal readonly struct QuestDisplayTiming
    {
        private static readonly List<XRDisplaySubsystem> Displays = new List<XRDisplaySubsystem>();
        private static int sampled = -1;
        private static float seconds, hz;

        public readonly float GpuSeconds, RefreshHz;
        public readonly bool Enabled;

        internal QuestDisplayTiming(float gpuSeconds, float refreshHz)
        {
            GpuSeconds = gpuSeconds;
            RefreshHz = refreshHz;
            Enabled = true;
        }

        internal static QuestDisplayTiming LastFrame()
        {
            if (sampled != Time.frameCount)
            {
                sampled = Time.frameCount;
                seconds = hz = 0;
                SubsystemManager.GetSubsystems(Displays);
                foreach (var display in Displays)
                {
                    if (!display.running || !display.TryGetDisplayRefreshRate(out float rate) ||
                        !display.TryGetAppGPUTimeLastFrame(out float time)) continue;
                    seconds = time;
                    hz = rate;
                    break;
                }
            }
            return new QuestDisplayTiming(seconds, hz);
        }
    }

    // Work in discrete 5% steps. A new cap must reach a displayed order before
    // we react again, otherwise a slow sort can cause several needless reductions.
    internal struct QuestAdaptiveBudget
    {
        private const int Steps = 20, MinSteps = 5;
        private int reduction, slowHistory, fast, settling;
        private int previousFrame;
        private bool sampled;
        public float GpuMs { get; private set; }
        public float RefreshHz { get; private set; }
        public float Scale => (Steps - reduction) / (float)Steps;

        internal int Limit(int cap) => cap <= 0 ? 0 : Math.Max(1, (int)((long)cap * (Steps - reduction) / Steps));
        internal float LimitPixels(float cap) => cap > 0 ? cap * Scale : 0f;

        public void Sample(int frame, float gpuSeconds, float refreshHz, bool matchingDraw)
        {
            if (sampled && frame == previousFrame) return;
            bool continuous = sampled && unchecked(frame - previousFrame) == 1;
            sampled = true;
            previousFrame = frame;
            bool valid = gpuSeconds > 0 && gpuSeconds <= .25f && refreshHz >= 30 && refreshHz <= 240;
            if (!continuous || !matchingDraw || !valid || Math.Abs(refreshHz - RefreshHz) > 1f)
                slowHistory = fast = 0;
            GpuMs = valid ? 1000f * gpuSeconds : 0f;
            RefreshHz = valid ? refreshHz : 0f;
            if (!matchingDraw || !valid || !continuous) return;
            if (settling > 0)
            {
                --settling;
                return;
            }

            // GPU work includes other application draws. Leave room for pose
            // changes and avoid chasing single late frames or small timing noise.
            float load = gpuSeconds * refreshHz;
            // At least three slow samples in eight, including the current one.
            // Alternating expensive frames also need relief.
            slowHistory = ((slowHistory << 1) & 255) | (load > .86f ? 1 : 0);
            int prior = slowHistory >> 1;
            fast = load < .70f ? Math.Min(fast + 1, 45) : 0;
            if ((slowHistory & 1) != 0 && (prior & (prior - 1)) != 0 && reduction < Steps - MinSteps)
            {
                int level = Steps - reduction;
                int next = (int)Math.Round(level * .78f / load);
                reduction = Steps - Math.Max(MinSteps, Math.Max(level - 5, Math.Min(level - 1, next)));
            }
            else if (fast == 45 && reduction > 0) --reduction;
            else return;
            slowHistory = fast = 0;
            settling = 6;
        }
    }
}
