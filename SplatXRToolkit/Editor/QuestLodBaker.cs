using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SplatXR
{
    internal static class QuestLodBaker
    {
        // Scripts and tests own the returned asset. Baking alone never opens UI or writes files.
        internal static QuestLodAsset Bake(TextAsset source) => BuildAsset(source, null);

        internal static string CsvPath(TextAsset source)
        {
            if (source == null) return null;
            if (!QuestSplatBinary.IsBinary(source)) return AssetDatabase.GetAssetPath(source);
            string guid = QuestSplatBinary.SourceGuid(source);
            if (string.IsNullOrEmpty(guid)) return null;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return !string.IsNullOrEmpty(path) && path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                ? path : null;
        }

        private static string NewPath(TextAsset source, string suffix)
        {
            string path = AssetDatabase.GetAssetPath(source);
            string directory = path.StartsWith("Assets/", StringComparison.Ordinal) &&
                !path.StartsWith("Assets/StreamingAssets/", StringComparison.OrdinalIgnoreCase)
                ? path.Substring(0, path.LastIndexOf('/') + 1) : "Assets/";
            string fileName = Path.GetFileNameWithoutExtension(path);
            return AssetDatabase.GenerateUniqueAssetPath($"{directory}{fileName}{suffix}");
        }

        internal static TextAsset BakeBinary(TextAsset source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            string path = CsvPath(source);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Select the original SplatXR CSV before baking binary data.");
            var csv = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            if (!SplatCsvLoader.Load(csv, out var positions, out var colors, out var opacities,
                    out var covA, out var covB) || positions.Length == 0)
                throw new InvalidDataException("The selected CSV has no valid splats.");

            string destination = NewPath(csv, "_Quest.bytes");
            // Write privately before importing. A partial write must not become an asset.
            string temp = Path.Combine("Library", "SplatXR-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    QuestSplatBinary.Write(stream, AssetDatabase.AssetPathToGUID(path),
                        positions, colors, opacities, covA, covB);
                File.Move(temp, destination);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            AssetDatabase.ImportAsset(destination, ImportAssetOptions.ForceSynchronousImport);
            var binary = AssetDatabase.LoadAssetAtPath<TextAsset>(destination);
            if (binary == null || !QuestSplatBinary.IsBinary(binary))
                throw new IOException($"Could not import {destination}.");
            return binary;
        }

        private static QuestSplatData[] ReadSplats(TextAsset source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!SplatCsvLoader.Load(source, out var positions, out var colors, out var opacities,
                    out var covA, out var covB) || positions.Length == 0)
                throw new InvalidDataException($"No valid splats found in {source.name}.");

            var splats = new QuestSplatData[positions.Length];
            for (int i = 0; i < splats.Length; ++i)
                splats[i] = new QuestSplatData(positions[i], colors[i], opacities[i], covA[i], covB[i]);
            return splats;
        }

        private static QuestLodAsset BuildAsset(TextAsset source, Action<string, float> progress)
        {
            progress?.Invoke("Reading splat data", 0.05f);
            var splats = ReadSplats(source);
            progress?.Invoke($"Building detail levels for {splats.Length:N0} splats", 0.35f);
            var tree = QuestLodBuilder.Build(splats);
            progress?.Invoke("Encoding detail levels", 0.8f);
            var asset = ScriptableObject.CreateInstance<QuestLodAsset>();
            try
            {
                asset.Initialize(source, tree, QuestLodDetail.Bake(splats, tree));
                return asset;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(asset);
                throw;
            }
        }

        internal static QuestLodAsset BakeAndSave(TextAsset source)
        {
            void ShowProgress(string message, float progress) =>
                EditorUtility.DisplayProgressBar("Bake Quest LoD", message, progress);

            QuestLodAsset asset = null;
            try
            {
                asset = BuildAsset(source, ShowProgress);
                string destination = NewPath(source, "_QuestLoD.asset");
                ShowProgress($"Saving {destination}", 0.95f);
                AssetDatabase.CreateAsset(asset, destination);
                if (!EditorUtility.IsPersistent(asset))
                    throw new IOException($"Could not create {destination}.");
                return asset;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (asset != null && !EditorUtility.IsPersistent(asset))
                    UnityEngine.Object.DestroyImmediate(asset);
            }
        }
    }
}
