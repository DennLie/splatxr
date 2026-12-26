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

        internal static QuestAnchorFit.View LocalView(Vector3 position, UnityEngine.Quaternion rotation, float fov)
        {
            Axes Local(Vector3 v) => new Axes(v.x, v.y, v.z);
            return new QuestAnchorFit.View(Local(position), Local(rotation * Vector3.right),
                Local(rotation * Vector3.up), Local(rotation * Vector3.forward), fov);
        }

        static QuestAnchorFit.Settings Camera(QuestDetailView item)
        {
            // Remove the angular guard band from the training viewport.
            float fov = Math.Max(10f, item.Fov - 2f * item.Degrees);
            return new QuestAnchorFit.Settings
            {
                Head = LocalView(item.Position, item.Rotation, fov),
                Width = item.Width, Height = item.Height, IPD = item.EyeDistance,
                Near = item.Near, Far = item.Far, Budget = item.Count
            };
        }

        static QuestAnchorFit.Settings[] LiveCameras(QuestDetailViews views)
        {
            if (views == null)
                throw new InvalidOperationException("No .sxrv file. Specify a local viewpoint for live detail.");
            var captures = new List<QuestDetailView>();
            foreach (var item in views.Items)
                if (!captures.Exists(item.SameCapture)) captures.Add(item);
            return captures.ConvertAll(Camera).ToArray();
        }

        static QuestSplatHarmonics ReadOptionalColors(string file, QuestScenePackage scene, CancellationToken token)
        {
            string path = Path.ChangeExtension(file, ".sxrh");
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Directional colors require a regular .sxrh file.");
            using var input = File.OpenRead(path);
            return QuestSplatHarmonics.Read(input, scene.ContentId, scene.OriginalCount, token);
        }

        static FileStream OpenViews(string file, bool optional)
        {
            try { return File.OpenRead(Path.ChangeExtension(file, ".sxrv")); }
            catch (FileNotFoundException) when (optional) { return null; }
        }

        internal static Result Export(string source, string destination, int budget, bool allViews,
            Action<string, float> progress = null, CancellationToken token = default)
        {
            if (budget <= 0 || budget > QuestDetailViews.MaxPerView)
                throw new ArgumentOutOfRangeException(nameof(budget));
            return Calibrate(source, destination, false, budget, allViews, null, false, progress, token);
        }

        internal static Result ExportLive(string source, string destination, QuestAnchorFit.Settings[] cameras,
            bool walking, Action<string, float> progress = null, CancellationToken token = default) =>
            Calibrate(source, destination, true, 0, false, cameras, walking, progress, token);

        static Result Calibrate(string source, string destination, bool live, int budget, bool allViews,
            QuestAnchorFit.Settings[] cameras, bool walking, Action<string, float> progress, CancellationToken token)
        {
            if (!string.Equals(Path.GetExtension(source), ".sxrq", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Select an .sxrq scene package.", nameof(source));
            source = Path.GetFullPath(source);
            destination = Path.GetFullPath(destination);
            if (Directory.Exists(destination) || File.Exists(destination))
                throw new IOException("Choose a new folder for the calibrated copy.");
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
            using var companion = OpenViews(source, live);
            var scene = QuestScenePackage.Read(input, token);
            int n = scene.OriginalCount;
            var detail = companion == null ? null : QuestDetailViews.Read(companion, scene.ContentId, n, token);
            var raw = MemoryMarshal.AsBytes(scene.Records.AsSpan());
            int count, changed = 0;
            ushort[] colors = null;
            float[] factors = null;
            if (live)
            {
                cameras ??= LiveCameras(detail);
                count = cameras.Length;
                factors = QuestAnchorFit.DetailFactors(raw, n, cameras,
                    (phase, t) => Report(phase, .05f + .8f * t), token, walking);
            }
            else
            {
                var targets = Targets(detail.Items, budget, allViews);
                var palette = new QuestAnchorFit.ProxyPalette(n);
                count = targets.Length;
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
                colors = palette.Finish(raw, out changed, token);
                if (changed == 0)
                    throw new InvalidOperationException("No proxy color improvements for the selected views.");
            }

            // Publish only after the package and any linked companions have verified.
            var rays = ReadOptionalColors(source, scene, token);
            string temp = Path.Combine(parent, ".splatxr-" + Guid.NewGuid().ToString("N"));
            string name = Path.GetFileName(source);
            string package = Path.Combine(temp, name);
            string views = Path.ChangeExtension(package, ".sxrv");
            string harmonics = Path.ChangeExtension(package, ".sxrh");
            bool ownPackage = false, ownViews = false, ownRays = false, published = false;
            Directory.CreateDirectory(temp);
            try
            {
                Report("Writing calibrated scene", .88f);
                string id;
                using (var stream = new FileStream(package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownPackage = true;
                    if (live)
                    {
                        id = scene.CopyWithLiveDetail(input, stream, factors, token, out changed);
                        if (changed == 0)
                            throw new InvalidOperationException("No live priority changes for these viewpoints.");
                    }
                    else id = scene.CopyWithProxyColors(input, stream, colors, token);
                    stream.Flush();
                    stream.Position = 0;
                    Report("Verifying scene", .93f);
                    var verified = QuestScenePackage.Read(stream, token);
                    if (rays != null && (!scene.SourceIds.AsSpan().SequenceEqual(verified.SourceIds) ||
                        !MemoryMarshal.AsBytes(scene.Records.AsSpan(0, n)).SequenceEqual(
                            MemoryMarshal.AsBytes(verified.Records.AsSpan(0, n)))))
                        throw new InvalidDataException("Original records or spatial order changed during calibration.");
                    if (verified.ContentId != id)
                        throw new InvalidDataException("Calibrated scene did not verify.");
                }
                if (detail != null)
                {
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
                }
                if (rays != null)
                {
                    Report("Verifying directional colors", .98f);
                    using var stream = new FileStream(harmonics, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                    ownRays = true;
                    QuestSplatHarmonics.Write(stream, id, n, (rays.Blocks.Length - rays.PaletteStart) / 3,
                        rays.Basis, rays.Blocks, token);
                    stream.Flush();
                    stream.Position = 0;
                    var check = QuestSplatHarmonics.Read(stream, id, n, token);
                    if (!MemoryMarshal.AsBytes(rays.Blocks.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(check.Blocks.AsSpan())) ||
                        !MemoryMarshal.AsBytes(rays.Basis.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(check.Basis.AsSpan())))
                        throw new InvalidDataException("Directional colors changed during calibration.");
                }
                Report("Publishing calibrated copy", 1f);
                Directory.Move(temp, destination);
                published = true;
                return new Result(Path.Combine(destination, name), count, changed);
            }
            finally
            {
                if (!published)
                {
                    if (ownRays) File.Delete(harmonics);
                    if (ownViews) File.Delete(views);
                    if (ownPackage) File.Delete(package);
                    Directory.Delete(temp);
                }
            }
        }
    }
}
