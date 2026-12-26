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
        [SerializeField] bool live, prepared, walking = true;
        [SerializeField] Vector3 position, rotation;
        [SerializeField] int width = 1704, height = 1704;
        [SerializeField] float fov = 110f, eyeDistance = .064f, near = .02f, far = 1500f;
        Task<QuestProxyColorBaker.Result> pending;
        CancellationTokenSource cancellation;
        volatile float progress;
        volatile string phase;
        string status;
        MessageType type;
        Vector2 scroll;

        [MenuItem("SplatXR/Refine Quest Proxy Colors (Experimental)")]
        static void Open() => OpenMode(false);

        [MenuItem("SplatXR/Calibrate Quest Live Detail (Experimental)")]
        static void OpenLive() => OpenMode(true);

        static void OpenMode(bool detail)
        {
            var window = GetWindow<QuestProxyColorWindow>("Quest Calibration");
            if (window.pending != null || window.live == detail) return;
            window.live = detail;
            window.status = null;
            window.destination = "";
        }

        string Suffix => live ? "-live" : "-colors";

        void LiveOptions()
        {
            prepared = EditorGUILayout.Toggle("Use .sxrv viewpoints", prepared);
            if (!prepared)
            {
                EditorGUILayout.HelpBox("Enter the head pose in local splat coordinates after import. " +
                    "Zero faces +Z. Match the eye separation and clip planes to the scene scale.", MessageType.None);
                position = EditorGUILayout.Vector3Field("Position", position);
                rotation = EditorGUILayout.Vector3Field("Rotation", rotation);
                width = EditorGUILayout.IntField("Eye width", width);
                height = EditorGUILayout.IntField("Eye height", height);
                fov = EditorGUILayout.FloatField("Vertical FOV", fov);
                eyeDistance = EditorGUILayout.FloatField("Eye separation", eyeDistance);
                near = EditorGUILayout.FloatField("Near plane", near);
                far = EditorGUILayout.FloatField("Far plane", far);
            }
            else EditorGUILayout.HelpBox("Sample every distinct prepared camera once, independent of its splat limit.",
                MessageType.None);
            walking = EditorGUILayout.Toggle("Sample a step ahead", walking);
            EditorGUILayout.HelpBox("Use static scenes. A surface hidden from all sampled positions can lose detail " +
                "when viewed from the other side. Check motion and newly exposed surfaces in the new copy. " +
                "Always start from an unmodified package to avoid scaling priorities twice.", MessageType.Warning);
        }

        void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (live)
                EditorGUILayout.HelpBox("Prioritize visible surfaces in live LoD. All splats and any prepared lists stay intact.",
                    MessageType.Info);
            else EditorGUILayout.HelpBox("Compare a prepared view against the original splats from nearby stereo positions. " +
                    "Only proxy colors change. Check movement, other viewpoints and effects in the new copy.", MessageType.Info);
            using (new EditorGUI.DisabledScope(pending != null))
            {
                input = EditorGUILayout.TextField("Scene package", input);
                if (GUILayout.Button(live ? "Choose .sxrq" : "Choose .sxrq with matching .sxrv"))
                {
                    string path = EditorUtility.OpenFilePanel("Choose a prepared scene", "", "sxrq");
                    if (!string.IsNullOrEmpty(path))
                    {
                        input = path;
                        destination = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + Suffix);
                    }
                }
                destination = EditorGUILayout.TextField("New folder", destination);
                if (GUILayout.Button("Choose parent folder"))
                {
                    string path = EditorUtility.OpenFolderPanel("Choose parent of the new folder", "", "");
                    if (!string.IsNullOrEmpty(path))
                        destination = Path.Combine(path, Path.GetFileNameWithoutExtension(input) + Suffix);
                }
                if (live) LiveOptions();
                else
                {
                    budget = EditorGUILayout.IntField("Target splat limit", budget);
                    allViews = EditorGUILayout.Toggle("Fit every viewpoint", allViews);
                    EditorGUILayout.HelpBox("Use the largest prepared list with proxies that fits the limit at " +
                        (allViews ? "each eligible viewpoint. This can take several minutes." : "the first eligible viewpoint.") +
                        " All levels share the resulting proxy colors. The original pair stays intact.", MessageType.None);
                }
                bool invalid = live
                    ? !prepared && (!(eyeDistance > 0) || width < 2 || height < 2 || !(far > near && near > 0))
                    : budget <= 0;
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(input) ||
                    string.IsNullOrWhiteSpace(destination) || invalid))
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
            bool step = walking;
            QuestAnchorFit.Settings[] views = null;
            if (live && !prepared)
                views = new[]
                {
                    new QuestAnchorFit.Settings
                    {
                        Head = QuestProxyColorBaker.LocalView(position, Quaternion.Euler(rotation), fov),
                        Width = width, Height = height, IPD = eyeDistance, Near = near, Far = far
                    }
                };
            progress = 0;
            phase = status = null;
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            void Report(string text, float value) { phase = text; progress = value; }
            pending = live
                ? Task.Run(() => QuestProxyColorBaker.ExportLive(file, folder, views, step, Report, token), token)
                : Task.Run(() => QuestProxyColorBaker.Export(file, folder, limit, every, Report, token), token);
        }

        void OnInspectorUpdate()
        {
            if (pending == null) return;
            Repaint();
            if (!pending.IsCompleted) return;
            try
            {
                var result = pending.GetAwaiter().GetResult();
                status = live
                    ? $"Reweighted {result.Changed:N0} cells using {result.Views:N0} viewpoints. " +
                        $"Keep any new .sxrv beside this file.\n{result.File}"
                    : $"Calibrated {result.Changed:N0} proxies using {result.Views:N0} prepared views. " +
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
