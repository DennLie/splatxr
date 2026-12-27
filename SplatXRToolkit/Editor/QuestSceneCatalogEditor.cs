using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SplatXR
{
    [CustomEditor(typeof(QuestSceneCatalog))]
    internal sealed class QuestSceneCatalogEditor : Editor
    {
        private string error, warning;

        public override void OnInspectorGUI()
        {
            var catalog = (QuestSceneCatalog)target;
            EditorGUILayout.HelpBox("Use a trusted export folder. Rebuild replaces the list after every file passes. " +
                "Only names, counts and IDs are stored. Copy matching files to the scene library on the headset.", MessageType.Info);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Rebuild from Prepared Folder"))
                {
                    var folder = EditorUtility.OpenFolderPanel("Select the folder containing .sxrq packages", "", "");
                    if (!string.IsNullOrEmpty(folder))
                    {
                        error = warning = null;
                        try
                        {
                            var ignored = Rebuild(catalog, folder, (name, i, total) =>
                                EditorUtility.DisplayCancelableProgressBar("Checking Quest scenes",
                                    i == total ? "Finishing checks" : $"{i + 1}/{total}  {name}", i / (float)total));
                            if (ignored.Length > 0) warning = "No matching .sxrq for " + string.Join(", ", ignored) +
                                ". Check these names and rebuild to include the companions.";
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex) { error = ex.Message; }
                        finally { EditorUtility.ClearProgressBar(); }
                    }
                }
            }
            if (!string.IsNullOrEmpty(error)) EditorGUILayout.HelpBox(error, MessageType.Error);
            if (!string.IsNullOrEmpty(warning)) EditorGUILayout.HelpBox(warning, MessageType.Warning);
            EditorGUILayout.LabelField($"Prepared scenes ({catalog.Count})", EditorStyles.boldLabel);
            for (int i = 0; i < catalog.Count; ++i)
            {
                var item = catalog[i];
                if (item == null)
                {
                    EditorGUILayout.HelpBox($"Entry {i} is missing. Rebuild the catalog.", MessageType.Error);
                    continue;
                }
                string extra = (item.HasViews ? " · views" : "") + (item.HasColors ? " · colors" : "");
                EditorGUILayout.LabelField(new GUIContent($"{i}   {item.FileName}", item.FileName),
                    new GUIContent($"{item.OriginalCount:N0}{extra}"));
            }
        }

        internal static string[] Rebuild(QuestSceneCatalog catalog, string folder,
            Func<string, int, int, bool> cancelled = null)
        {
            if (!catalog) throw new ArgumentNullException(nameof(catalog));
            QuestSceneLibrary.CheckFolder(folder);
            var names = new List<string>();
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                bool scene = name.EndsWith(".sxrq", StringComparison.OrdinalIgnoreCase);
                if (!scene && !name.EndsWith(".sxrv", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".sxrh", StringComparison.OrdinalIgnoreCase)) continue;
                if (files.ContainsKey(name))
                    throw new InvalidDataException($"Ambiguous package names differing only in case. Check {name}.");
                files.Add(name, name);
                if (!scene) continue;
                if (!QuestSceneLibrary.ValidName(name)) throw new InvalidDataException($"Unsupported file name {name}.");
                names.Add(name);
            }
            if (names.Count == 0) throw new InvalidDataException("No .sxrq files found. Check the selected folder.");
            names.Sort(StringComparer.Ordinal);

            // Retain only metadata across iterations. Never publish a partial list.
            var entries = new QuestSceneCatalog.Entry[names.Count];
            for (int i = 0; i < entries.Length; ++i)
            {
                string name = names[i];
                if (cancelled?.Invoke(name, i, names.Count) == true) throw new OperationCanceledException();
                try { entries[i] = ReadEntry(folder, name, files); }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException ||
                    ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    throw new InvalidDataException($"{name} could not be cataloged. {ex.Message}", ex);
                }
            }
            var ignored = new List<string>();
            foreach (string file in files.Keys)
                if (!files.ContainsKey(Path.ChangeExtension(file, ".sxrq"))) ignored.Add(file);
            ignored.Sort(StringComparer.Ordinal);
            if (cancelled?.Invoke(string.Empty, names.Count, names.Count) == true)
                throw new OperationCanceledException();

            Undo.RecordObject(catalog, "Rebuild Quest Scene Catalog");
            catalog.entries = entries;
            EditorUtility.SetDirty(catalog);
            return ignored.ToArray();
        }

        private static FileStream Open(string folder, string name)
        {
            string path = Path.Combine(folder, name);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException($"{name} must be a regular file.");
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        private static QuestSceneCatalog.Entry ReadEntry(string folder, string name, Dictionary<string, string> files)
        {
            int count;
            string sceneId;
            using (var stream = Open(folder, name))
            {
                var scene = QuestScenePackage.Read(stream);
                sceneId = scene.ContentId;
                count = scene.OriginalCount;
            }
            string Companion(string extension)
            {
                string candidate = Path.ChangeExtension(name, extension);
                if (!files.TryGetValue(candidate, out string found)) return null;
                if (candidate != found)
                    throw new InvalidDataException($"Rename {found} to {candidate} for case-sensitive storage.");
                using var input = Open(folder, candidate);
                // The companion header identifies its parent. The full reader
                // verifies the companion's own digest and content against it.
                var digest = new byte[32];
                if (input.Length < digest.Length) throw new InvalidDataException($"Truncated {candidate}.");
                input.Seek(-digest.Length, SeekOrigin.End);
                for (int offset = 0; offset < digest.Length;)
                {
                    int n = input.Read(digest, offset, digest.Length - offset);
                    if (n == 0) throw new EndOfStreamException(candidate);
                    offset += n;
                }
                input.Position = 0;
                string id = QuestScenePackage.VerifiedId(digest, null);
                if (extension == ".sxrv") QuestDetailViews.Read(input, sceneId, count, expectedId: id);
                else QuestSplatHarmonics.Read(input, sceneId, count, expectedId: id);
                return id;
            }
            return new QuestSceneCatalog.Entry(name, count, sceneId, Companion(".sxrv"), Companion(".sxrh"));
        }
    }
}
