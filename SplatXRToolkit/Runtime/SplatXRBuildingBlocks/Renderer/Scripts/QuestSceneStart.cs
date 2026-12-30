using System;
using System.IO;
using UnityEngine;

namespace SplatXR
{
    // A suggested view in the scan's own coordinates. It never rotates the viewer,
    // moves the rig or changes scene units. Positive Y remains up.
    internal readonly struct QuestSceneStart
    {
        internal readonly Vector3 Eye, Forward, Probe;

        private readonly ushort probeAlpha;

        private QuestSceneStart(Vector3 eye, Vector3 forward, Vector3 probe, ushort opacity)
        {
            Eye = eye;
            Forward = forward;
            Probe = probe;
            probeAlpha = opacity;
        }

        // Match packed alpha * _Transparency before the shader's 1/255 cutoff.
        // Capture this on the main thread. The loader only compares positive halves.
        internal static ushort AlphaFloor(float transparency)
        {
            if (!(transparency >= 1f / 255f && float.IsFinite(transparency))) return 0x3c01;
            if (transparency >= 1f) return 0x1c05;
            int lo = 0x1c05, hi = 0x3c00;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Mathf.HalfToFloat((ushort)mid) * transparency < 1f / 255f) lo = mid + 1;
                else hi = mid;
            }
            return (ushort)lo;
        }

        internal bool CanTarget(BaseRendererSplatXR renderer, float transparency)
        {
            return probeAlpha >= AlphaFloor(transparency) && InCrop(renderer, Probe);
        }

        internal static bool InCrop(BaseRendererSplatXR renderer, Vector3 center)
        {
            if (!renderer.EnableCropping) return true;
            renderer.GetCropBounds(out var low, out var high, out var rotation);
            var p = Quaternion.Inverse(Quaternion.Euler(rotation)) * (center - (low + high) * .5f);
            var half = (high - low) * .5f;
            return Mathf.Abs(p.x) <= half.x && Mathf.Abs(p.y) <= half.y && Mathf.Abs(p.z) <= half.z;
        }

        // Built during the verified read, before streamed records leave the CPU.
        // Keep at most one original from each spatial range, never a proxy.
        internal sealed class Samples
        {
            internal const int Limit = 4096;
            private int step;
            private int[] ids;
            private ushort[] alpha;
            private int count, originalCount;
            private uint[] drawable;
            internal readonly ushort Cutoff;

            internal Samples(ushort cutoff = 0x1c05) => Cutoff = cutoff;

            internal void Begin(int originals, uint[] scratch = null)
            {
                if (originals <= 0) throw new ArgumentOutOfRangeException(nameof(originals));
                originalCount = originals;
                drawable = scratch;
                if (drawable != null) Array.Clear(drawable, 0, drawable.Length);
                step = (originals - 1) / Limit + 1;
                count = (originals - 1) / step + 1;
                ids = new int[count];
                alpha = new ushort[count];
            }

            internal void Observe(int i, uint blueOpacity)
            {
                ushort a = (ushort)(blueOpacity >> 16);
                if (a < Cutoff || a > 0x3c00) return;
                if (drawable != null) drawable[i >> 5] |= 1u << (i & 31);
                if (i >= originalCount) return;
                int bin = i / step;
                if (a <= alpha[bin]) return;
                ids[bin] = i;
                alpha[bin] = a;
            }

            internal bool Original(int index) => (uint)index < originalCount;
            internal bool Passes(int index) => (drawable[index >> 5] & (1u << (index & 31))) != 0;

            private static bool Along(Vector3[] points, ushort[] opacity, int length, Vector3 eye,
                Vector3 forward, out QuestSceneStart start)
            {
                forward.y = 0;
                start = default;
                if (!(forward.sqrMagnitude >= .01f)) return false;
                forward.Normalize();
                // A single stray point must not qualify a remote or empty origin.
                int required = (length + 31) / 32;
                int found = 0;
                float best = float.PositiveInfinity;
                for (int i = 0; i < length; ++i)
                {
                    Vector3 delta = points[i] - eye;
                    float depth = Vector3.Dot(forward, delta);
                    if (!(depth > .35f && depth < 128f)) continue;
                    float width = delta.x * forward.z - delta.z * forward.x;
                    float angular = (width * width + delta.y * delta.y) / (depth * depth);
                    if (!(angular <= .25f)) continue;
                    ++found;
                    if (angular >= best) continue;
                    best = angular;
                    start = new QuestSceneStart(eye, forward, points[i], opacity[i]);
                }
                return found >= required;
            }

            internal QuestSceneStart Choose(Vector3[] centers, QuestDetailViews views)
            {
                var points = new Vector3[count];
                var opacity = new ushort[count];
                int n = 0;
                for (int i = 0; i < count; ++i)
                {
                    if (alpha[i] == 0) continue;
                    opacity[n] = alpha[i];
                    points[n++] = centers[ids[i]];
                }
                if (n == 0) throw new InvalidDataException("This scan has no original above the opacity cutoff.");

                // A prepared selection is only a suggested starting position. A live
                // order must still succeed at the actual camera before switching.
                if (views != null)
                    foreach (var item in views.Items)
                        if (item.Parent == null &&
                            Along(points, opacity, n, item.Position, item.Rotation * Vector3.forward, out var authored))
                            return authored;
                if (Along(points, opacity, n, Vector3.zero, Vector3.forward, out var origin))
                    return origin;

                // Choose a real sample near the coordinate medians. A bounding-box
                // centre can be in empty space or dominated by one position error.
                var values = new float[n];
                var median = new Vector3();
                for (int axis = 0; axis < 3; ++axis)
                {
                    for (int i = 0; i < n; ++i) values[i] = points[i][axis];
                    Array.Sort(values);
                    median[axis] = values[(n - 1) / 2];
                }
                float nearest = float.PositiveInfinity;
                var pivot = points[0];
                ushort chosen = opacity[0];
                for (int i = 0; i < n; ++i)
                {
                    float d = (points[i] - median).sqrMagnitude;
                    if (d >= nearest) continue;
                    nearest = d;
                    pivot = points[i];
                    chosen = opacity[i];
                }
                for (int i = 0; i < n; ++i) values[i] = (points[i] - pivot).sqrMagnitude;
                Array.Sort(values);
                float spread = Mathf.Sqrt(values[n - 1 - n / 20]);
                float range = Mathf.Max(.9f, 2.25f * spread);
                var eye = pivot - new Vector3(0, 0, range);
                if (!float.IsFinite(eye.sqrMagnitude) || !(pivot.z > eye.z))
                    throw new InvalidDataException("Cannot frame this scan at its original scale.");
                return new QuestSceneStart(eye, Vector3.forward, pivot, chosen);
            }
        }

        // Captured once per request. A head turn while the sort is running must
        // not attach the candidate to the head or replace the room with a blank.
        internal sealed class Placement
        {
            internal readonly Vector3 Position;
            internal readonly Quaternion Rotation;
            internal readonly Matrix4x4 Matrix;
            private readonly Vector3 probe;
            private readonly float scale;

            private readonly Camera lens;
            private readonly Samples samples;
            private readonly BaseRendererSplatXR renderer;
            internal int Anchor { get; private set; } = -1;

            internal Placement(in QuestSceneStart start, Camera camera, float scale, Samples samples = null,
                BaseRendererSplatXR renderer = null)
            {
                var facing = camera.transform.forward;
                facing.y = 0;
                if (!(facing.sqrMagnitude >= .01f && scale > 0f && float.IsFinite(scale)))
                    throw new InvalidOperationException("Look ahead to place a scan with positive scale.");
                this.scale = scale;
                this.samples = samples;
                this.renderer = renderer;
                lens = camera;
                Rotation = Quaternion.LookRotation(facing, Vector3.up) *
                    Quaternion.Inverse(Quaternion.LookRotation(start.Forward, Vector3.up));
                Position = camera.transform.position - Rotation * (start.Eye * scale);
                Matrix = Matrix4x4.TRS(Position, Rotation, Vector3.one);
                probe = Position + Rotation * (start.Probe * scale);
            }

            private static bool Visible(Camera camera, Vector3 point, Camera.MonoOrStereoscopicEye eye)
            {
                Vector3 v = camera.WorldToViewportPoint(point, eye);
                return v.z > camera.nearClipPlane && v.z < camera.farClipPlane &&
                    v.x > .02f && v.x < .98f && v.y > .02f && v.y < .98f;
            }

            private bool Visible(Vector3 point) => lens.stereoEnabled
                ? Visible(lens, point, Camera.MonoOrStereoscopicEye.Left) &&
                    Visible(lens, point, Camera.MonoOrStereoscopicEye.Right)
                : Visible(lens, point, Camera.MonoOrStereoscopicEye.Mono);

            internal bool InView(Camera camera, float materialScale) =>
                camera == lens && scale == materialScale && float.IsFinite(probe.sqrMagnitude) &&
                float.IsFinite(Position.sqrMagnitude) && Visible(probe);

            // Inspect the actual first order on the main thread, before any draw.
            // A valid source sample can otherwise be replaced by transparent proxies.
            // Test up to 256 depths. Skip transparent records using the read-time mask.
            internal void CheckOrder(Vector3[] centers, int[] order, int count)
            {
                Anchor = -1;
                float nearest = float.PositiveInfinity;
                bool visible = false;
                int slices = Math.Min(256, count);
                int begin = 0;
                for (int s = 1; s <= slices; ++s)
                {
                    bool checkedProxy = visible;
                    int end = (int)((long)count * s / slices);
                    for (int i = begin; i < end; ++i)
                    {
                        int id = order[i];
                        if ((uint)id >= centers.Length || !samples.Passes(id)) continue;
                        bool original = samples.Original(id);
                        if (!original && checkedProxy) continue;
                        if (!original) checkedProxy = true;
                        var p = centers[id];
                        if (renderer && !InCrop(renderer, p)) continue;
                        var world = Matrix.MultiplyPoint3x4(p * scale);
                        float distance = (world - probe).sqrMagnitude;
                        // Preserve the first qualifying proxy as a visibility
                        // witness, then inspect one original per depth range.
                        if (original)
                        {
                            if (distance < nearest && Visible(world))
                            {
                                visible = true;
                                Anchor = id;
                                nearest = distance;
                                if (distance == 0f) return;
                            }
                            break;
                        }
                        if (!visible && Visible(world)) visible = true;
                    }
                    begin = end;
                }
                if (!visible) throw new InvalidOperationException("No visible start sample in the selected order.");
            }
        }
    }
}
