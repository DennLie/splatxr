using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Axes = System.Numerics.Vector3;
using Vector3 = UnityEngine.Vector3;
using System.Threading;

namespace SplatXR
{
    internal static class QuestProxyColorBaker
    {
        internal readonly struct Result
        {
            public readonly string File;
            public readonly int Views, Changed;

            internal Result(string file, int views, int changed)
            {
                File = file;
                Views = views;
                Changed = changed;
            }
        }

        static QuestDetailView[] Targets(QuestDetailView[] items, int budget, bool all)
        {
            var selected = new List<QuestDetailView>();
            foreach (var item in items)
            {
                if (item.Count > budget || item.ProxyCount == 0) continue;
                int index = selected.FindIndex(other => item.SameCapture(other));
                if (index >= 0)
                {
                    if (item.Count > selected[index].Count) selected[index] = item;
                }
                else if (all || selected.Count == 0) selected.Add(item);
            }
            if (selected.Count == 0)
                throw new InvalidOperationException("No prepared view with proxies fits the target. " +
                    "Try a larger limit or prepare complete LoD groups first.");
            return selected.ToArray();
        }

        static QuestAnchorFit.Settings Camera(QuestDetailView item)
        {
            Axes Local(Vector3 v) => new Axes(v.x, v.y, v.z);
            // Remove the angular guard band from the training viewport.
            float fov = Math.Max(10f, item.Fov - 2f * item.Degrees);
            return new QuestAnchorFit.Settings
            {
                Head = new QuestAnchorFit.View(Local(item.Position), Local(item.Rotation * Vector3.right),
                    Local(item.Rotation * Vector3.up), Local(item.Rotation * Vector3.forward), fov),
                Width = item.Width, Height = item.Height, IPD = item.EyeDistance,
                Near = item.Near, Far = item.Far, Budget = item.Count
            };
        }

        internal static Result Export(string source, string destination, int budget, bool allViews,
            Action<string, float> progress = null, CancellationToken token = default)
        {
            if (budget <= 0 || budget > QuestDetailViews.MaxPerView)
                throw new ArgumentOutOfRangeException(nameof(budget));
            if (!string.Equals(Path.GetExtension(source), ".sxrq", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select an .sxrq scene package.", nameof(source));
            source = Path.GetFullPath(source);
            destination = Path.GetFullPath(destination);
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("Choose a new folder for the calibrated pair.");
            var parent = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                throw new DirectoryNotFoundException("Choose a folder inside an existing directory.");

            void Report(string label, float value)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(label, value);
                token.ThrowIfCancellationRequested();
            }
            Report("Checking scene and detail views", 0);
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var companion = File.OpenRead(Path.ChangeExtension(source, ".sxrv"));
            var scene = QuestScenePackage.Read(input, token);
            int n = scene.OriginalCount;
            var detail = QuestDetailViews.Read(companion, scene.ContentId, n, token);
            var targets = Targets(detail.Items, budget, allViews);
            var palette = new QuestAnchorFit.ProxyPalette(n);
            var raw = MemoryMarshal.AsBytes(scene.Records.AsSpan());
            for (int i = 0; i < targets.Length; ++i)
            {
                var item = targets[i];
                var ids = item.SpatialIds();
                int index = i;
                void Tick(string phase, float t) =>
                    Report($"View {index + 1} of {targets.Length} · {phase}", .05f + .8f * (index + t) / targets.Length);
                var fit = QuestAnchorFit.RefineColors(raw, n, ids, Camera(item), item.Radius, item.Degrees, Tick, token);
                palette.Include(raw, ids, fit, token);
            }
            Report("Combining calibrated colors", .86f);
            var colors = palette.Finish(raw, out int changed, token);
            if (changed == 0)
                throw new InvalidOperationException("No proxy color improvements for the selected views.");

            // Keep the new pair out of the library until both files verify.
            string temp = Path.Combine(parent, ".splatxr-" + Guid.NewGuid().ToString("N"));
            string name = Path.GetFileName(source);
            string package = Path.Combine(temp, name);
            string views = Path.ChangeExtension(package, ".sxrv");
            bool ownPackage = false, ownViews = false, published = false;
            Directory.CreateDirectory(temp);
            try
            {
                Report("Writing calibrated scene", .88f);
                string id;
                using (var stream = new FileStream(package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownPackage = true;
                    id = scene.CopyWithProxyColors(input, stream, colors, token);
                    stream.Flush();
                    stream.Position = 0;
                    Report("Verifying scene", .93f);
                    if (QuestScenePackage.Read(stream, token).ContentId != id)
                        throw new InvalidDataException("Calibrated scene did not verify.");
                }
                Report("Verifying original view memberships", .96f);
                using (var stream = new FileStream(views, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownViews = true;
                    detail.CopyWithSceneId(companion, stream, id, token);
                    stream.Flush();
                    stream.Position = 0;
                    var check = QuestDetailViews.Read(stream, id, n, token);
                    if (check.Items.Length != detail.Items.Length)
                        throw new InvalidDataException("View count changed during calibration.");
                    for (int i = 0; i < detail.Items.Length; ++i)
                    {
                        var prior = detail.Items[i];
                        var next = check.Items[i];
                        if (!prior.SameCapture(next) || prior.QuadPixels != next.QuadPixels ||
                            !prior.Storage.AsSpan().SequenceEqual(next.Storage))
                            throw new InvalidDataException("View membership changed during calibration.");
                    }
                }
                Report("Publishing calibrated pair", 1f);
                Directory.Move(temp, destination);
                published = true;
                return new Result(Path.Combine(destination, name), targets.Length, changed);
            }
            finally
            {
                if (!published)
                {
                    if (ownViews) File.Delete(views);
                    if (ownPackage) File.Delete(package);
                    Directory.Delete(temp);
                }
            }
        }
    }
}
