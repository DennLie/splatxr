using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SplatXR
{
    internal sealed class QuestProxyColorWindow : EditorWindow
    {
        [SerializeField] string input = "", destination = "";
        [SerializeField] bool allViews;
        [SerializeField] int budget = 300000;
        Task<QuestProxyColorBaker.Result> pending;
        CancellationTokenSource cancellation;
        volatile float progress;
        volatile string phase;
        string status;
        MessageType type;
        Vector2 scroll;

        [MenuItem("SplatXR/Refine Quest Proxy Colors (Experimental)")]
        static void Open() => GetWindow<QuestProxyColorWindow>("Quest Proxy Colors");

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.HelpBox("Compare a prepared view against the original splats from nearby stereo positions. " +
                "Only proxy colors change. Check movement, other viewpoints and effects in the new copy.", MessageType.Info);
            using (new EditorGUI.DisabledScope(pending != null))
            {
                input = EditorGUILayout.TextField("Scene package", input);
                if (GUILayout.Button("Choose .sxrq with matching .sxrv"))
                {
                    string path = EditorUtility.OpenFilePanel("Choose a prepared scene", "", "sxrq");
                    if (!string.IsNullOrEmpty(path))
                    {
                        input = path;
                        destination = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + "-colors");
                    }
                }
                destination = EditorGUILayout.TextField("New folder", destination);
                if (GUILayout.Button("Choose parent folder"))
                {
                    string path = EditorUtility.OpenFolderPanel("Choose parent of the new folder", "", "");
                    if (!string.IsNullOrEmpty(path))
                        destination = Path.Combine(path, Path.GetFileNameWithoutExtension(input) + "-colors");
                }
                budget = EditorGUILayout.IntField("Target splat limit", budget);
                allViews = EditorGUILayout.Toggle("Fit every viewpoint", allViews);
                EditorGUILayout.HelpBox("Use the largest prepared list with proxies that fits the limit at " +
                    (allViews ? "each eligible viewpoint. This can take several minutes." : "the first eligible viewpoint.") +
                    " All levels share the resulting proxy colors. The original pair stays intact.", MessageType.None);
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(input) ||
                    string.IsNullOrWhiteSpace(destination) || budget <= 0))
                {
                    if (GUILayout.Button("Create calibrated copy")) Begin();
                }
            }
            if (pending != null)
            {
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(), progress, phase ?? "Starting");
                using (new EditorGUI.DisabledScope(cancellation.IsCancellationRequested))
                    if (GUILayout.Button("Cancel")) cancellation.Cancel();
            }
            if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, type);
            EditorGUILayout.EndScrollView();
        }

        void Begin()
        {
            string file = input, folder = destination;
            int limit = budget;
            bool every = allViews;
            progress = 0;
            phase = status = null;
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            pending = Task.Run(() => QuestProxyColorBaker.Export(file, folder, limit, every,
                (text, value) => { phase = text; progress = value; }, token), token);
        }

        void OnInspectorUpdate()
        {
            if (pending == null) return;
            Repaint();
            if (!pending.IsCompleted) return;
            try
            {
                var result = pending.GetAwaiter().GetResult();
                status = $"Calibrated {result.Changed:N0} proxies using {result.Views:N0} prepared views. " +
                    $"Keep the new .sxrq and .sxrv together.\n{result.File}";
                type = MessageType.Info;
            }
            catch (OperationCanceledException)
            {
                status = "Calibration canceled.";
                type = MessageType.Info;
            }
            catch (Exception e)
            {
                status = e.Message;
                type = MessageType.Error;
            }
            finally
            {
                pending = null;
                cancellation.Dispose();
                cancellation = null;
            }
        }

        void OnDisable()
        {
            if (pending == null) return;
            var old = cancellation;
            old.Cancel();
            pending.ContinueWith(t =>
            {
                if (t.IsFaulted) _ = t.Exception;
                old.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            pending = null;
            cancellation = null;
        }
    }
}
