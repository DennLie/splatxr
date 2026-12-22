using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace SplatXR
{
    // Two uint4s in SplatXRSplatShader. The input already includes the X reflection.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct QuestPackedSplatData
    {
        public const int Stride = 32;
        public readonly Vector3 Center;
        public readonly uint RedGreen, BlueOpacity;
        public readonly uint L00L10, L11L20, L22L21;

        public QuestPackedSplatData(in QuestSplatData source)
        {
            Center = source.CenterOpacity;
            RedGreen = Half(source.Color.x) | (Half(source.Color.y) << 16);
            uint opacity = Half(source.CenterOpacity.w);
            // Half(1/255) rounds just below the shader's alpha cutoff.
            if (opacity == 0x1c04 && source.CenterOpacity.w >= 1f / 255f) ++opacity;
            BlueOpacity = Half(source.Color.z) | (opacity << 16);

            // Store L where covariance = L L^T. Rounding six independent covariance
            // entries can make thin splats indefinite. Use double for cancellation
            // near singular pivots and bound residuals from rounded CSV inputs.
            Vector4 a = source.CovA, b = source.CovB;
            double xx = Math.Max(0, a.x), yy = Math.Max(0, b.x), zz = Math.Max(0, b.z);
            double l00 = Math.Sqrt(xx);
            double l10 = l00 > 0 ? Bounded(a.y / l00, yy) : 0;
            double l20 = l00 > 0 ? Bounded(a.z / l00, zz) : 0;
            double l11 = Math.Sqrt(Math.Max(0, yy - l10 * l10));
            double remaining = Math.Max(0, zz - l20 * l20);
            double l21 = l11 > 0 ? Bounded((b.y - l10 * l20) / l11, remaining) : 0;
            double l22 = Math.Sqrt(Math.Max(0, remaining - l21 * l21));

            // L's non-negative diagonal frees three sign bits for a shared scale.
            // Eight 36-exponent bins cover all finite fp32 variances. Taking the
            // square root halves each bin's width. Scale L into [2^-4, 2^14)
            // for its largest row norm, keeping small splats out of half underflow.
            float largest = (float)Math.Max(xx, Math.Max(yy, zz));
            int exponent = ((BitConverter.SingleToInt32Bits(largest) >> 23) & 255) - 127;
            int bin = (exponent + 152) / 36;
            float scale = BitConverter.Int32BitsToSingle((127 + 72 - 18 * bin) << 23);
            L00L10 = Pack(l00, l10, scale, bin);
            L11L20 = Pack(l11, l20, scale, bin >> 1);
            L22L21 = Pack(l22, l21, scale, bin >> 2);
        }

        private static uint Half(float value) => Mathf.FloatToHalf(Mathf.Clamp(value, -65504f, 65504f));

        private static double Bounded(double value, double variance) =>
            value * value <= variance ? value : (value < 0 ? -1 : 1) * Math.Sqrt(variance);

        private static uint Pack(double diagonal, double offDiagonal, float scale, int bit) =>
            (Mathf.FloatToHalf((float)(diagonal * scale)) & 0x7fffu) |
            ((uint)(bit & 1) << 15) | ((uint)Mathf.FloatToHalf((float)(offDiagonal * scale)) << 16);
    }
}
