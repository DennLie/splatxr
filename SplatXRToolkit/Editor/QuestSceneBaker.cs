using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SplatXR
{
    internal static class QuestSceneBaker
    {
        // Reserve every package sibling, including directories. The scene catalog
        // treats names that differ only by case as ambiguous on every platform.
        internal static IEnumerable<string> PackageStems(string folder)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
            {
                string ext = Path.GetExtension(entry);
                if (string.Equals(ext, ".sxrq", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".sxrh", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".sxrv", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ext, ".sxrb", StringComparison.OrdinalIgnoreCase))
                    yield return Path.GetFileNameWithoutExtension(entry);
            }
        }

        internal static string Bake(string inputPath, string destinationPath, Quaternion rotation,
            float scale, Vector3 translation, Action<string> warning, Action<string, float> progress,
            bool balanceCellSize = false, bool directionalColors = false)
        {
            if (!string.Equals(Path.GetExtension(destinationPath), ".sxrq", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Expected a .sxrq destination.", nameof(destinationPath));
            string destination = Path.GetFullPath(destinationPath);
            if (File.Exists(destination)) throw new IOException("Destination exists. Select a new file name.");
            progress?.Invoke("Checking source", 0f);
            string colorPath = Path.ChangeExtension(destination, ".sxrh");
            var colors = directionalColors ? new QuestHarmonicBaker() : null;
            var splats = Decode(inputPath, rotation, scale, translation, warning, progress, colors);
            bool writeColor = colors != null && colors.HasData;
            if (writeColor && (File.Exists(colorPath) || Directory.Exists(colorPath)))
                throw new IOException("Directional color destination exists. Select a new file name.");
            progress?.Invoke("Building spatial levels", .35f);
            var tree = QuestLodBuilder.Build(splats);
            progress?.Invoke("Measuring local detail", .60f);
            var detail = QuestLodDetail.Bake(splats, tree, balanceCellSize);
            string temp = Path.Combine(Path.GetDirectoryName(destination), Guid.NewGuid().ToString("N") + ".part");
            string colorTemp = temp + ".sxrh.part";
            bool created = false, staged = false, published = false;
            long length, colorBytes = 0;
            string id;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    id = QuestScenePackage.Write(stream, splats, tree, detail, progress);
                    length = stream.Position;
                }
                if (writeColor)
                {
                    progress?.Invoke("Preparing directional colors", .96f);
                    using var file = new FileStream(colorTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    staged = true;
                    colors.Write(file, id, tree.OriginalIds, splats, rotation.normalized);
                    colorBytes = file.Position;
                }
                progress?.Invoke("Finishing scene", 1f);
                // A long bake may outlive the window's initial name check. Never
                // attach this package to an unrelated companion found now.
                string target = Path.GetFileNameWithoutExtension(destination);
                foreach (string stem in PackageStems(Path.GetDirectoryName(destination)))
                    if (string.Equals(stem, target, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("A scene, color, view or brush file with this name exists. Select a new file name.");
                // Reveal the parent last. A watcher can open the pair immediately.
                if (writeColor)
                {
                    File.Move(colorTemp, colorPath);
                    staged = false;
                    published = true;
                }
                File.Move(temp, destination);
                created = false;
                published = false;
            }
            finally
            {
                if (published) File.Delete(colorPath);
                if (staged) File.Delete(colorTemp);
                if (created) File.Delete(temp);
            }
            int records = QuestScenePackage.RecordCount(splats.Length);
            return $"{splats.Length:N0} originals, {records - splats.Length:N0} LoD proxies, " +
                $"{length / 1048576.0:F1} MiB file, {records / 32768.0:F1} MiB GPU attributes." +
                (writeColor ? $" Directional colors in {Path.GetFileName(colorPath)}, {colorBytes / 1048576.0:F1} MiB." : "");
        }

        // Every source uses one transform and one conversion to the renderer's X-reflected
        // space. Preserve IDs and weak contributions. Animated or transparent splats can
        // become important in another pose, so there is no implicit opacity pruning.
        internal static QuestSplatData[] Decode(string path, Quaternion rotation, float scale, Vector3 translation,
            Action<string> warning = null, Action<string, float> progress = null,
            QuestHarmonicBaker colors = null)
        {
            float norm = Quaternion.Dot(rotation, rotation);
            if (!(scale > 0f && float.IsFinite(scale * scale) && norm > 0f && float.IsFinite(norm) &&
                float.IsFinite(translation.sqrMagnitude)))
                throw new ArgumentException("Expected a positive finite scale and a valid rotation and translation.");
            rotation = rotation.normalized;
            var basis = Matrix4x4.Rotate(rotation);

            QuestSplatData[] result = null;
            int index = 0, visible = 0;
            void Begin(int count)
            {
                QuestScenePackage.RecordCount(count);
                result = new QuestSplatData[count];
            }

            void Store(Vector3 p, Vector3 rgb, float alpha, Vector3 a, Vector3 b)
            {
                Vector3 point = rotation * (p * scale) + translation;
                if (!float.IsFinite(point.sqrMagnitude) || !float.IsFinite(rgb.sqrMagnitude) ||
                    Mathf.Max(Mathf.Abs(rgb.x), Mathf.Max(Mathf.Abs(rgb.y), Mathf.Abs(rgb.z))) > 65504f ||
                    !(alpha >= 0f && alpha <= 1f) ||
                    !float.IsFinite(a.sqrMagnitude + b.sqrMagnitude))
                    throw new InvalidDataException($"Invalid or out-of-range values in splat {index + 1}.");
                if (alpha >= 1f / 255f) ++visible;
                result[index++] = new QuestSplatData(point, rgb, alpha == 0 ? 0f : alpha, a, b);
                if ((index & 65535) == 0) progress?.Invoke("Decoding splats", .32f * index / result.Length);
            }

            void Covariance(Vector3 p, Vector3 rgb, float alpha, Vector3 a, Vector3 b)
            {
                // Stored CSV and .bytes already contain a symmetric matrix. Check all
                // principal minors before rotating it. Allow float roundoff at rank loss.
                if (!ValidCovariance(a, b))
                    throw new InvalidDataException($"Invalid covariance in splat {index + 1}.");
                if (scale == 1f && rotation.x == 0f && rotation.y == 0f && rotation.z == 0f)
                {
                    Store(p, rgb, alpha, a, b);
                    return;
                }
                Matrix4x4 c = default;
                c.m00 = a.x; c.m01 = c.m10 = a.y; c.m02 = c.m20 = a.z;
                c.m11 = b.x; c.m12 = c.m21 = b.y; c.m22 = b.z;
                c = basis * c * basis.transpose;
                float scale2 = scale * scale;
                Store(p, rgb, alpha, new Vector3(c.m00, c.m01, c.m02) * scale2,
                    new Vector3(c.m11, c.m12, c.m22) * scale2);
            }

            void Ellipsoid(Vector3 p, Vector3 rgb, float alpha, Vector3 sigma, Quaternion q)
            {
                Vector3 s = sigma * scale;
                var m = Matrix4x4.Rotate((rotation * q).normalized);
                Matrix4x4 v = default;
                v.m00 = s.x * s.x; v.m11 = s.y * s.y; v.m22 = s.z * s.z;
                Matrix4x4 c = m * v * m.transpose;
                Store(p, rgb, alpha, new Vector3(c.m00, c.m01, c.m02), new Vector3(c.m11, c.m12, c.m22));
            }

            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".ply":
                    if (QuestPackedPly.IsPacked(input))
                    {
                        QuestPackedPly.Read(input, Begin, Ellipsoid, warning);
                    }
                    else QuestSourcePly.Read(input, Begin, Ellipsoid, warning,
                        colors == null ? null : colors.Add,
                        colors == null ? null : (count, pin) =>
                            QuestSogHarmonics.Read(path, input, count, pin, colors.Add));
                    break;
                case ".splat":
                    QuestRawSplat.Read(input, Begin, Ellipsoid);
                    break;
                case ".csv":
                    QuestSourceTable.ReadCsv(input, Begin, Covariance);
                    break;
                case ".bytes":
                    QuestSourceTable.ReadBinary(input, Begin, Covariance);
                    break;
                case ".tb29":
                case ".tbsh":
                    QuestCompactSource.Read(input, string.Equals(Path.GetExtension(path), ".tbsh",
                        StringComparison.OrdinalIgnoreCase), Begin, Ellipsoid,
                        colors == null ? null : colors.Add, warning);
                    break;
                default:
                    throw new InvalidDataException("Expected 3DGS or PlayCanvas compressed PLY, .splat, .tb29, .tbsh or SplatXR CSV/.bytes.");
            }
            if (result == null || index != result.Length) throw new InvalidDataException("Incomplete splat source.");
            if (visible == 0) warning?.Invoke("All original splats are below the standard shader opacity threshold.");
            return result;
        }

        private static bool ValidCovariance(Vector3 a, Vector3 b)
        {
            double x = a.x, y = b.x, z = b.z, xy = a.y, xz = a.z, yz = b.y;
            const double tolerance = 0.00001;
            if (!(x >= 0 && y >= 0 && z >= 0 &&
                  xy * xy <= (1 + tolerance) * x * y && xz * xz <= (1 + tolerance) * x * z &&
                  yz * yz <= (1 + tolerance) * y * z)) return false;
            double product = x * y * z;
            return product + 2 * xy * xz * yz - x * yz * yz - y * xz * xz - z * xy * xy >= -tolerance * product;
        }
    }
}
