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

        // SXRB already has its own block format. Keep the exact bytes so a
        // game using the supplied archive ID can open either folder.
        private static HashSet<string> FindBrushes(string folder, Dictionary<string, string> files)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith(".", StringComparison.Ordinal) ||
                    !name.EndsWith(".sxrb", StringComparison.OrdinalIgnoreCase)) continue;
                if (!files.TryGetValue(Path.ChangeExtension(name, ".sxrq"), out string scene) ||
                    Path.ChangeExtension(scene, ".sxrb") != name || !names.Add(name))
                    throw new InvalidDataException("Missing or ambiguous scene for " + name);
            }
            return names;
        }

        private static void CopyBrush(string path, FileStream destination, string sceneId)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("Expected a regular .sxrb file.");
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = source.Length;
            if (length < 85 || length > QuestBrushArchive.MaxStoredBytes)
                throw new InvalidDataException("Invalid brush companion length.");
            using var hash = System.Security.Cryptography.SHA256.Create();
            string archive = BitConverter.ToString(hash.ComputeHash(source)).Replace("-", "").ToLowerInvariant();
            source.Position = 0;
            byte[] buffer = new byte[16384];
            while (destination.Position < length)
            {
                int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, length - destination.Position));
                if (read == 0) throw new InvalidDataException("Truncated brush companion.");
                destination.Write(buffer, 0, read);
            }
            if (source.ReadByte() != -1) throw new InvalidDataException("Brush companion changed during export.");
            destination.Flush();
            // The archive reader verifies the active scene, decoded rows and
            // both hashes on the copy. A local digest is not a trusted signature.
            destination.Position = 48;
            using var header = new BinaryReader(destination, System.Text.Encoding.UTF8, true);
            string payload = BitConverter.ToString(header.ReadBytes(32)).Replace("-", "").ToLowerInvariant();
            destination.Position = 0;
            QuestBrushArchive.Read(destination, length, sceneId, payload, archive);
            if (destination.Position != length) throw new InvalidDataException("Trailing brush data.");
        }

        // Store each scene payload independently. Data files and the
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
            var brushes = FindBrushes(folder, files);
            int steps = names.Count + scenes.Count + brushes.Count;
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
                var entries = QuestSceneCatalogEditor.Inspect(temp, out string[] ignored,
                    (name, i, n) => cancelled?.Invoke("Verifying " + name, names.Count + i, steps) == true);
                if (ignored.Length != 0)
                    throw new InvalidDataException("Missing matching .sxrq for " + string.Join(", ", ignored));
                int step = names.Count + scenes.Count;
                foreach (var scene in entries)
                {
                    string name = Path.ChangeExtension(scene.FileName, ".sxrb");
                    if (!brushes.Remove(name)) continue;
                    if (cancelled?.Invoke("Checking " + name, step++, steps) == true)
                        throw new OperationCanceledException();
                    string destination = Path.Combine(temp, name);
                    using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                    created.Add(destination);
                    CopyBrush(Path.Combine(folder, name), output, scene.SceneId);
                }
                if (brushes.Count != 0) throw new InvalidDataException("Unpaired brush companion.");
                if (step > names.Count + scenes.Count && cancelled?.Invoke("Finishing folder", step, steps) == true)
                    throw new OperationCanceledException();
                Directory.Move(temp, target);
                published = true;
                return created.Count;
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
