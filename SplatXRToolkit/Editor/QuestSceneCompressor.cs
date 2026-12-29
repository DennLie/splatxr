using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace SplatXR
{
    internal static class QuestSceneCompressor
    {
        private const string Title = "Compress Prepared Quest Scenes";

        [MenuItem("SplatXR/" + Title)]
        private static void Run()
        {
            string folder = EditorUtility.OpenFolderPanel("Select the folder with prepared Quest scenes", "", "");
            if (string.IsNullOrEmpty(folder)) return;
            string parent = EditorUtility.OpenFolderPanel("Select a parent for a new compressed folder", folder, "");
            if (string.IsNullOrEmpty(parent)) return;
            string target = Path.Combine(parent, new DirectoryInfo(folder).Name + "-Portable");
            try
            {
                int count = Export(folder, target, (name, i, total) =>
                    EditorUtility.DisplayCancelableProgressBar(Title, name, i / (float)total));
                EditorUtility.ClearProgressBar();
                EditorUtility.DisplayDialog(Title, $"Checked {count} files in {target}", "OK");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                EditorUtility.ClearProgressBar();
                EditorUtility.DisplayDialog(Title, ex.Message, "OK");
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        [MenuItem("SplatXR/" + Title, true)]
        private static bool Available() => !EditorApplication.isPlayingOrWillChangePlaymode;

        // Store each payload in an independent envelope. Data files and the
        // directory itself are created exclusively, never merged or replaced.
        internal static int Export(string folder, string target,
            Func<string, int, int, bool> cancelled = null)
        {
            string parent = Path.GetDirectoryName(Path.GetFullPath(target));
            if (string.IsNullOrEmpty(parent) || File.Exists(target) || Directory.Exists(target))
                throw new IOException("Choose a parent where the new portable folder does not exist.");
            QuestSceneLibrary.CheckFolder(parent);
            var files = QuestSceneCatalogEditor.FindFiles(folder, out var scenes);
            var names = new List<string>(files.Keys);
            names.Sort(StringComparer.Ordinal);
            int steps = names.Count + scenes.Count;
            string temp = Path.Combine(parent, ".sxrc-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(temp)) throw new IOException("Temporary folder already exists.");
            Directory.CreateDirectory(temp);
            var created = new List<string>(names.Count);
            bool published = false;
            try
            {
                for (int i = 0; i < names.Count; ++i)
                {
                    string name = names[i];
                    if (cancelled?.Invoke("Compressing " + name, i, steps) == true)
                        throw new OperationCanceledException();
                    using var input = QuestSceneFiles.OpenFile(Path.Combine(folder, name));
                    string destination = Path.Combine(temp, name);
                    using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    created.Add(destination);
                    QuestSceneCompression.Write(input, output);
                }
                // Validate the final files, including all companion associations,
                // using the same sequential readers used by the scene library.
                QuestSceneCatalogEditor.Inspect(temp, out string[] ignored,
                    (name, i, n) => cancelled?.Invoke("Verifying " + name, names.Count + i, steps) == true);
                if (ignored.Length != 0)
                    throw new InvalidDataException("Missing matching .sxrq for " + string.Join(", ", ignored));
                Directory.Move(temp, target);
                published = true;
                return names.Count;
            }
            finally
            {
                if (!published)
                {
                    foreach (string file in created) File.Delete(file);
                    Directory.Delete(temp);
                }
            }
        }
    }
}
