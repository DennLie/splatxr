using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using Axes = System.Numerics.Vector3;

namespace SplatXR
{
    internal static class QuestDetailViewBaker
    {
        internal const string CompleteProfile = "complete-groups";

        [Serializable]
        public struct Pose
        {
            public Vector3 Position;
            public Vector3 Euler;
        }

        // Copy values and calculate projection planes on the editor thread.
        // The worker needs neither scene objects nor a graphics context.
        internal sealed class Plan
        {
            public readonly Pose Camera;
            public readonly Quaternion Rotation;
            public readonly float Padding, Radius, Degrees;
            public readonly int TemporaryParent;
            public readonly QuestAnchorFit.Settings Settings;
            public readonly QuestLodView View;
            public readonly Plane[] Left = new Plane[6], Right = new Plane[6];

            public Plan(Pose camera, float fov, int width, int height, float eyeDistance, float near, float far,
                float padding, float radius, float degrees, int budget, int pool, double diskPixels = 0,
                int temporaryParent = 0)
            {
                if (!(width >= 64 && width <= 8192 && height >= 64 && height <= 8192 &&
                    fov >= 10f && fov <= 160f && eyeDistance > 0 && eyeDistance <= 1000 &&
                    near > 0 && far > near && far <= 1e8f && padding >= 0 && padding <= 1000 &&
                    radius >= 0 && radius <= 1000 && degrees >= 0 && degrees <= 15 &&
                    budget > 0 && budget <= QuestDetailViews.MaxPerView && pool >= budget &&
                    pool <= QuestScenePackage.MaxRecords && diskPixels >= 0 && diskPixels <= 1e15 &&
                    Mathf.Abs(camera.Position.x) <= 1e6f && Mathf.Abs(camera.Position.y) <= 1e6f &&
                    Mathf.Abs(camera.Position.z) <= 1e6f && camera.Euler.sqrMagnitude <= 1e12f))
                    throw new ArgumentException("Check the pose, clipping distances, image size and view budgets.");
                if (temporaryParent != 0 && (temporaryParent <= budget || temporaryParent > pool))
                    throw new ArgumentException("The temporary parent must exceed the splat limit and fit the candidate limit.");
                TemporaryParent = temporaryParent;
                Camera = camera;
                Rotation = Quaternion.Euler(camera.Euler);
                Padding = padding;
                Radius = radius;
                Degrees = degrees;
                Axes Ax(Vector3 v) => new Axes(v.x, v.y, v.z);
                Settings = new QuestAnchorFit.Settings
                {
                    Head = new QuestAnchorFit.View(Ax(camera.Position), Ax(Rotation * Vector3.right),
                        Ax(Rotation * Vector3.up), Ax(Rotation * Vector3.forward), fov),
                    Width = width, Height = height, IPD = eyeDistance, Near = near, Far = far,
                    Budget = budget, MaxDiskPixels = diskPixels
                };

                var projection = Matrix4x4.Perspective(fov, (float)width / height, near, far);
                var view = new QuestLodView
                {
                    SplatBudget = pool, HalfSize = new Vector2(width * .5f, height * .5f),
                    Near = near, Far = far, PeripheralReduction = .7f, PrioritizeLocalDetail = true
                };
                Matrix4x4 head = Matrix4x4.TRS(camera.Position, Rotation, Vector3.one).inverse;
                for (int i = 0; i < 2; ++i)
                {
                    Matrix4x4 eye = Matrix4x4.identity;
                    eye.m22 = -1;
                    eye.m03 = (i == 0 ? .5f : -.5f) * eyeDistance;
                    Matrix4x4 clip = projection * (eye * head);
                    var lod = new QuestLodEye(clip, projection);
                    if (i == 0) view.Left = lod;
                    else view.Right = lod;
                    var guard = default(QuestTurn).Limits(projection, false);
                    GeometryUtility.CalculateFrustumPlanes(QuestTurn.Expand(clip, guard), i == 0 ? Left : Right);
                }
                View = view;
            }
        }

        internal static QuestDetailView Build(QuestScenePackage scene, Plan plan, out QuestAnchorFit.Result result,
            Action<string, float> progress = null, CancellationToken token = default)
        {
            result = Prepare(scene, plan, Array.Empty<int>(), progress, token)[0];
            return MakeView(plan, scene.OriginalCount, result);
        }

        private static QuestDetailView MakeView(Plan plan, int originals, QuestAnchorFit.Result result,
            QuestDetailView parent = null)
        {
            var options = plan.Settings;
            return new QuestDetailView(plan.Camera.Position, plan.Rotation, options.Head.VerticalFovDegrees,
                options.Width, options.Height, options.IPD, options.Near, options.Far, plan.Radius, plan.Degrees,
                (float)result.EstimatedQuadPixels, originals, result.SpatialIds, parent);
        }

        private static QuestAnchorFit.Result[] Prepare(QuestScenePackage scene, Plan plan, int[] lowerBudgets,
            Action<string, float> progress, CancellationToken token)
        {
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            token.ThrowIfCancellationRequested();
            var options = plan.Settings;
            int savedLimit = options.Budget;
            if (plan.TemporaryParent != 0)
            {
                if (lowerBudgets.Length >= 31)
                    throw new ArgumentException("Choose up to 31 saved lists per view when using a temporary parent.");
                // Preserve both the caller's limits and its scratch settings. Using
                // the same path as an explicit parent keeps the saved IDs identical.
                options = options.Snapshot();
                options.Budget = plan.TemporaryParent;
                var limits = new int[lowerBudgets.Length + 1];
                limits[0] = savedLimit;
                Array.Copy(lowerBudgets, 0, limits, 1, lowerBudgets.Length);
                lowerBudgets = limits;
            }
            var picker = scene.Selection;
            var view = plan.View;
            progress?.Invoke("Selecting stereo candidates", 0);
            int Select() => picker.Select(Matrix4x4.identity, plan.Camera.Position, plan.Left, plan.Right, plan.Padding,
                false, default, default, Quaternion.identity, view, preciseDistance: true);

            int count = Select();
            if (count < 1 || picker.OverBudget || count > view.SplatBudget)
                throw new InvalidOperationException("The view is empty or the candidate pool is too small for the LoD tree.");
            var pool = new int[count];
            Array.Copy(picker.Order, pool, count);
            token.ThrowIfCancellationRequested();

            // Disable local priority on the full pass. It cannot change a
            // full-resolution result and clears the previous view's hysteresis.
            view.SplatBudget = 0;
            view.PrioritizeLocalDetail = false;
            progress?.Invoke("Selecting all visible originals", .04f);
            int full = Select();
            if (full < 1) throw new InvalidOperationException("No visible originals in the prepared view.");
            var levels = QuestAnchorFit.BuildLevels(MemoryMarshal.AsBytes(scene.Records.AsSpan()), scene.OriginalCount,
                pool, picker.Order.AsSpan(0, full), options, lowerBudgets,
                (step, t) => progress?.Invoke(step, .1f + .9f * t), token);
            if (plan.TemporaryParent == 0) return levels;

            // When culling or the area cap already made the parent fit,
            // BuildLevels skipped the requested cut. Keep that first list.
            if (levels[0].Count <= savedLimit)
            {
                levels[0].RequestedBudget = savedLimit;
                return levels;
            }
            var saved = new QuestAnchorFit.Result[levels.Length - 1];
            Array.Copy(levels, 1, saved, 0, saved.Length);
            return saved;
        }

        // Fit each budget independently. Removing individual records from a
        // richer view can leave entire surface patches without a representative.
        private static QuestAnchorFit.Result[] CompleteGroups(QuestScenePackage scene, Plan plan,
            int[] lowerBudgets, bool filterOccluded, Action<string, float> progress, CancellationToken token)
        {
            var results = new List<QuestAnchorFit.Result>();
            for (int i = 0; i <= lowerBudgets.Length; ++i)
            {
                int limit = i == 0 ? plan.Settings.Budget : lowerBudgets[i - 1];
                if (results.Count != 0 && results[results.Count - 1].Count <= limit) continue;
                int level = i;
                void Report(string phase, float t) =>
                    progress?.Invoke(phase, (level + t) / (lowerBudgets.Length + 1));
                Report($"Selecting complete groups for {limit:N0} splats", 0);
                var group = SelectGroups(scene, plan, limit, token);
                results.Add(filterOccluded ? Filter(scene, plan, group, Report, token) : group);
            }
            return results.ToArray();
        }

        private static QuestAnchorFit.Result Filter(QuestScenePackage scene, Plan plan,
            QuestAnchorFit.Result group, Action<string, float> progress, CancellationToken token)
        {
            // The prepared FOV includes a turn margin. Sample it at roughly
            // the pixel density of the smaller display frustum. Keep the
            // aspect and resolution in the saved view unchanged.
            var options = plan.Settings.Snapshot();
            double half = .5 * options.Head.VerticalFovDegrees;
            double density = plan.Degrees >= half ? 2 : Math.Min(2,
                Math.Tan(half * Math.PI / 180) / Math.Tan((half - plan.Degrees) * Math.PI / 180));
            int Size(int pixels) => Math.Min(8192, Math.Max(pixels, 16 * (int)Math.Round(pixels * density / 16)));
            int area = options.Width * options.Height;
            options.Width = Size(options.Width);
            options.Height = Size(options.Height);
            options.Budget = group.RequestedBudget;
            var result = QuestAnchorFit.FilterVisibility(MemoryMarshal.AsBytes(scene.Records.AsSpan()),
                scene.OriginalCount, group.SpatialIds, options, plan.Radius, .025f, progress, token, plan.Degrees);
            double scale = (double)area / (options.Width * options.Height);
            result.EstimatedDiskPixels *= scale;
            result.EstimatedQuadPixels *= scale;
            return result;
        }

        private static QuestAnchorFit.Result SelectGroups(QuestScenePackage scene, Plan plan, int limit,
            CancellationToken token)
        {
            var picker = scene.Selection;
            var view = plan.View;
            view.StabilizeLod = true;
            view.ResetHistory = true;
            view.PeripheralReduction = .6f;

            // Stereo clipping removes individual records after refinement. Try a
            // larger pool to recover that capacity. Counts can jump either way
            // when a proxy is refined, so retain the best feasible trial.
            int low = Math.Min(limit, scene.OriginalCount);
            int high = Math.Min(view.SplatBudget, Math.Min(scene.OriginalCount, 2 * limit));
            int target = low;
            var best = new QuestAnchorFit.Result { RequestedBudget = limit, Profile = CompleteProfile };
            for (int trial = 0; trial < 12 && low <= high; ++trial)
            {
                token.ThrowIfCancellationRequested();
                view.SplatBudget = target;
                int count = picker.Select(Matrix4x4.identity, plan.Camera.Position, plan.Left, plan.Right, plan.Padding,
                    false, default, default, Quaternion.identity, view, preciseDistance: true);
                if (picker.OverBudget) break;
                if (count <= limit)
                {
                    if (count > 0 && (best.SpatialIds == null || count > best.Count))
                    {
                        best.SpatialIds = picker.Order.AsSpan(0, count).ToArray();
                        best.ProxyCount = picker.ProxyCount;
                        best.OriginalCount = count - picker.ProxyCount;
                        best.EstimatedQuadPixels = picker.EstimatedPixels;
                    }
                    if (count > 0 && limit - count < 16) break;
                    low = target + 1;
                }
                else high = target - 1;

                target = trial == 0 && count > 0
                    ? (int)Math.Min(high, Math.Max(low, (long)limit * target / count))
                    : low + (high - low) / 2;
            }
            if (best.SpatialIds == null)
                throw new InvalidOperationException($"No complete selection fits {limit:N0} splats. Check the viewpoint or increase the limit.");

            token.ThrowIfCancellationRequested();
            var keys = new int[best.Count];
            for (int k = 0; k < keys.Length; ++k)
                keys[k] = QuestAnchorBlocks.Start(scene.OriginalCount, best.SpatialIds[k], out _, out _);
            Array.Sort(keys, best.SpatialIds);
            return best;
        }

        internal static QuestAnchorFit.Result[] Export(string file, Plan[] plans, bool replace,
            Action<string, float> progress = null, CancellationToken token = default, int[] lowerBudgets = null,
            bool compactSubsets = false, bool keepCompleteGroups = false, bool filterOccluded = false)
        {
            if (string.IsNullOrEmpty(file) || !file.EndsWith(".sxrq", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select a prepared .sxrq scene.", nameof(file));
            if (plans == null || plans.Length < 1 || plans.Length > 32)
                throw new ArgumentException("Choose 1 to 32 views.", nameof(plans));
            if (lowerBudgets != null && lowerBudgets.Length >= 32 / plans.Length)
                throw new ArgumentException("Choose up to 32 lists across all positions and budgets.");
            var limits = lowerBudgets == null ? Array.Empty<int>() : (int[])lowerBudgets.Clone();
            if (filterOccluded && !keepCompleteGroups)
                throw new ArgumentException("The visibility filter requires complete groups.", nameof(filterOccluded));
            if (keepCompleteGroups)
            {
                foreach (var plan in plans)
                {
                    if (plan == null) throw new ArgumentNullException(nameof(plans));
                    if (compactSubsets || plan.TemporaryParent != 0 || plan.Settings.MaxDiskPixels != 0)
                        throw new ArgumentException("Complete groups require independent lists without masks, a temporary parent or a disk limit.");
                    int previous = plan.Settings.Budget;
                    foreach (int limit in limits)
                    {
                        if (limit <= 0 || limit >= previous)
                            throw new ArgumentException("Additional splat limits must be positive and strictly decreasing.");
                        previous = limit;
                    }
                }
            }
            string source = Path.GetFullPath(file);
            string output = Path.ChangeExtension(source, ".sxrv");
            if (File.Exists(output) && (!replace ||
                (File.GetAttributes(output) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
                throw new IOException("The detail file exists. Choose a regular file before replacing it.");
            token.ThrowIfCancellationRequested();
            progress?.Invoke("Reading the prepared scene", 0);
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            var scene = QuestScenePackage.Read(input, token);
            var items = new List<QuestDetailView>();
            var results = new List<QuestAnchorFit.Result>();
            int total = 0;
            for (int i = 0; i < plans.Length; ++i)
            {
                token.ThrowIfCancellationRequested();
                int index = i;
                void Report(string phase, float t) => progress?.Invoke($"View {index + 1} of {plans.Length} · {phase}",
                    .04f + .91f * (index + t) / plans.Length);
                var levels = keepCompleteGroups
                    ? CompleteGroups(scene, plans[i], limits, filterOccluded, Report, token)
                    : Prepare(scene, plans[i], limits, Report, token);
                QuestDetailView previous = null;
                foreach (var level in levels)
                {
                    var parent = compactSubsets && previous != null && previous.MaskWords < level.Count
                        ? previous : null;
                    var item = MakeView(plans[i], scene.OriginalCount, level, parent);
                    total += item.Storage.Length;
                    if (total > QuestDetailViews.MaxWords)
                        throw new InvalidOperationException("The selected views exceed 16 MiB of IDs and masks. Reduce the budget or number of views.");
                    items.Add(item);
                    previous = item;
                    results.Add(level);
                }
            }
            var detail = new QuestDetailViews(scene.ContentId, scene.OriginalCount, items.ToArray());
            progress?.Invoke("Verifying the detail file", .96f);
            token.ThrowIfCancellationRequested();
            string temp = output + "." + Guid.NewGuid().ToString("N") + ".part";
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    created = true;
                    detail.Write(stream);
                    stream.Flush();
                    stream.Position = 0;
                    var check = QuestDetailViews.Read(stream, scene.ContentId, scene.OriginalCount, token);
                    for (int i = 0; i < items.Count; ++i)
                        if (!results[i].SpatialIds.AsSpan().SequenceEqual(check.Items[i].SpatialIds()))
                            throw new InvalidDataException("Detail verification failed.");
                }
                token.ThrowIfCancellationRequested();
                if (replace && File.Exists(output)) File.Replace(temp, output, null);
                else File.Move(temp, output);
                created = false;
            }
            finally
            {
                if (created) File.Delete(temp);
            }
            return results.ToArray();
        }
    }
}
