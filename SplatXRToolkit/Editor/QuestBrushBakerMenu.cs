using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SplatXR
{
    internal static class QuestBrushBakerMenu
    {
        const string Title = "Prepare Quest Brushes";

        [MenuItem("SplatXR/" + Title, true)]
        static bool Available() => !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("SplatXR/" + Title)]
        static void Run()
        {
            string source = EditorUtility.OpenFilePanel("Select a prepared Quest scene", "", "sxrq");
            if (string.IsNullOrEmpty(source)) return;
            try
            {
                if (!QuestSceneBakerWindow.OutputAllowed(Path.GetDirectoryName(source), Path.GetDirectoryName(Application.dataPath)))
                    throw new IOException("Choose a scene outside Assets and Packages.");
                int kind = EditorUtility.DisplayDialogComplex(Title,
                    "Create surface anchors for brushes and motion next to this scene?\n" +
                    Path.ChangeExtension(source, ".sxrb"), "Room", "Cancel", "Single object");
                if (kind != 0 && kind != 2) return;
                var result = QuestBrushBaker.Export(source, (message, fraction) =>
                {
                    if (EditorUtility.DisplayCancelableProgressBar(Title, message, fraction))
                        throw new OperationCanceledException();
                }, isolatedObject: kind == 2);
                EditorUtility.ClearProgressBar();
                Debug.Log($"Verified {Path.GetFileName(result.File)}\nScene SHA-256 {result.SceneId}\n" +
                    $"Payload SHA-256 {result.PayloadSha256}\nArchive SHA-256 {result.ArchiveSha256}\n" +
                    $"{result.Count} anchors, {result.StoredBytes} bytes.");
                EditorUtility.DisplayDialog(Title,
                    $"Verified {result.Count:N0} anchors in {Path.GetFileName(result.File)}.\n" +
                    "See the Console for the three SHA-256 values.", "OK");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                EditorUtility.ClearProgressBar();
                EditorUtility.DisplayDialog(Title, ex.Message, "OK");
            }
            finally { EditorUtility.ClearProgressBar(); }
        }
    }
}
