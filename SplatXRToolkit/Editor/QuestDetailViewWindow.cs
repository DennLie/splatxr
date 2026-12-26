using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Pose = SplatXR.QuestDetailViewBaker.Pose;

namespace SplatXR
{
    internal sealed class QuestDetailViewWindow : EditorWindow
    {
        [SerializeField] private string input;
        [SerializeField] private List<Pose> poses = new List<Pose> { default };
        [SerializeField] private List<int> lowerBudgets = new List<int>();
        [SerializeField] private int budget = 280000, pool = 400000, width = 1056, height = 1056;
        [SerializeField] private float fov = 120f, eyeDistance = .064f, near = .02f, far = 1500f;
        [SerializeField] private float radius = .12f, degrees = 5f, padding = .1f;
        [SerializeField] private float diskMegapixels;
        [SerializeField] private int temporaryParent;
        [SerializeField] private bool compactSubsets, keepCompleteGroups, filterOccluded;
        [SerializeField] private Transform root;
        [SerializeField] private float scaleFactor = 1f;
        private Vector2 scroll;
        private string status;
        private MessageType type;
        private Task<QuestAnchorFit.Result[]> pending;
        private CancellationTokenSource cancellation;
        private volatile string phase;
        private volatile float progress;

        [MenuItem("SplatXR/Prepare Quest Detail Views (Experimental)")]
        private static void Open() => GetWindow<QuestDetailViewWindow>("Quest Detail Views");

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.HelpBox("Prepare compact 3D selections for specific viewpoints. Copy the .sxrv file beside the .sxrq. Outside these views the renderer uses live LoD.", MessageType.Info);
            using (new EditorGUI.DisabledScope(pending != null))
            {
                EditorGUILayout.BeginHorizontal();
                input = EditorGUILayout.TextField("Scene package", input);
                if (GUILayout.Button("Browse", GUILayout.Width(75)))
                {
                    string path = EditorUtility.OpenFilePanel("Select a prepared Quest scene", "", "sxrq");
                    if (!string.IsNullOrEmpty(path)) input = path;
                }
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Static 3D views in package coordinates", EditorStyles.boldLabel);
                EditorGUILayout.HelpBox("Use the local coordinates of the rendered splats including the import reflection. Position zero faces +Z. One unit should correspond to one metre. For a scaled scene adjust distances too.", MessageType.None);
                root = (Transform)EditorGUILayout.ObjectField("Optional scene root", root, typeof(Transform), true);
                scaleFactor = EditorGUILayout.FloatField("Material scale factor", scaleFactor);
                for (int i = 0; i < poses.Count; ++i)
                {
                    var p = poses[i];
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.LabelField("View " + (i + 1), GUILayout.Width(66));
                        if (GUILayout.Button("Use Scene view")) Capture(ref p);
                        using (new EditorGUI.DisabledScope(poses.Count < 2))
                            if (GUILayout.Button("Remove", GUILayout.Width(74)))
                            {
                                poses.RemoveAt(i);
                                GUIUtility.ExitGUI();
                            }
                        EditorGUILayout.EndHorizontal();
                        p.Position = EditorGUILayout.Vector3Field("Position", p.Position);
                        p.Euler = EditorGUILayout.Vector3Field("Rotation", p.Euler);
                        poses[i] = p;
                    }
                }
                using (new EditorGUI.DisabledScope((poses.Count + 1) * (1 + lowerBudgets.Count) > 32))
                    if (GUILayout.Button("Add view")) poses.Add(poses[poses.Count - 1]);

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Selection shared by both eyes", EditorStyles.boldLabel);
                budget = EditorGUILayout.IntField("Splat limit", budget);
                int previous = budget;
                for (int i = 0; i < lowerBudgets.Count; ++i)
                {
                    EditorGUILayout.BeginHorizontal();
                    lowerBudgets[i] = EditorGUILayout.IntField("Lower limit " + (i + 1), lowerBudgets[i]);
                    if (GUILayout.Button("Remove", GUILayout.Width(74)))
                    {
                        lowerBudgets.RemoveAt(i);
                        GUIUtility.ExitGUI();
                    }
                    EditorGUILayout.EndHorizontal();
                    previous = lowerBudgets[i];
                }
                using (new EditorGUI.DisabledScope(previous < 2 || poses.Count * (2 + lowerBudgets.Count) > 32))
                    if (GUILayout.Button("Add lower limit"))
                        lowerBudgets.Add(Mathf.Max(1, (int)((long)previous * 3 / 4)));
                pool = EditorGUILayout.IntField("Candidate limit", pool);
                keepCompleteGroups = EditorGUILayout.Toggle("Keep complete LoD groups", keepCompleteGroups);
                if (keepCompleteGroups)
                {
                    EditorGUILayout.HelpBox("Choose one level per visible cell before stereo clipping. Each limit has an independent list of IDs (v1). This can preserve walls and other broad surfaces. Compare detail, file size and GPU cost. These lists have no stereo fill cap.", MessageType.Info);
                    filterOccluded = EditorGUILayout.Toggle(new GUIContent("Filter weak and hidden splats",
                        "Test each complete selection from both eyes before saving it. The source scene is unchanged."), filterOccluded);
                    if (filterOccluded)
                        EditorGUILayout.HelpBox("For static scenes with substantial occlusion. Preparation can take minutes per view and limit. Keep the radius small, match the clip planes, and check thin detail, reflections and newly exposed surfaces in motion.", MessageType.Warning);
                }
                else DrawSubsetOptions();
                width = EditorGUILayout.IntField("Width per eye", width);
                height = EditorGUILayout.IntField("Height per eye", height);
                fov = EditorGUILayout.FloatField("Vertical FOV", fov);
                eyeDistance = EditorGUILayout.FloatField("Eye separation", eyeDistance);
                near = EditorGUILayout.FloatField("Near", near);
                far = EditorGUILayout.FloatField("Far", far);
                radius = EditorGUILayout.FloatField("Movement radius", radius);
                degrees = EditorGUILayout.FloatField("Max rotation (degrees)", degrees);
                padding = EditorGUILayout.FloatField("Frustum padding", padding);
                EditorGUILayout.HelpBox("Cover both eye frusta plus a small rotation margin. Keep the movement radius small and check newly exposed surfaces. The first preparation can use substantial desktop memory.", MessageType.Info);
                if (GUILayout.Button("Prepare views beside scene")) Begin();
            }
            if (pending != null)
            {
                Rect rect = EditorGUILayout.GetControlRect(false, 20f);
                EditorGUI.ProgressBar(rect, progress, phase ?? "Preparing");
                if (GUILayout.Button("Cancel")) cancellation.Cancel();
            }
            if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, type);
            EditorGUILayout.EndScrollView();
        }

        private void DrawSubsetOptions()
        {
            if (lowerBudgets.Count != 0)
            {
                EditorGUILayout.HelpBox("Use decreasing limits for each pose. Every lower list keeps a subset of its parent and scales its estimated fill with the count. The renderer picks the largest list that fits the current splat limit. Check coverage at the lowest level.", MessageType.Info);
                compactSubsets = EditorGUILayout.Toggle("Pack lower levels (v2)", compactSubsets);
                if (compactSubsets)
                    EditorGUILayout.HelpBox("Store smaller levels as bit masks in .sxrv version 2. Older players need the standard version 1 file. The .sxrq is unchanged.", MessageType.Info);
            }
            temporaryParent = EditorGUILayout.IntField(new GUIContent("Temporary parent limit",
                "Zero disables this option. Prepare a larger list in the editor, then refine the first saved list using visible contrast."), temporaryParent);
            if (temporaryParent != 0)
            {
                bool valid = temporaryParent > budget && temporaryParent <= pool && lowerBudgets.Count < 31;
                EditorGUILayout.HelpBox(valid
                    ? $"Stereo fill applies to the temporary parent. Only lists of at most {budget:N0} splats are saved. Check the first list for lost detail."
                    : "Choose a parent above the splat limit and at or below the candidate limit. Use at most 30 lower limits.",
                    valid ? MessageType.Info : MessageType.Warning);
            }
            diskMegapixels = EditorGUILayout.FloatField(new GUIContent("Stereo fill (MP)", "Estimated disk hits in both eyes. Zero estimates a target from the scene. The count limit still applies."), diskMegapixels);
        }

        private void Capture(ref Pose pose)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null || view.camera == null || view.orthographic || !(scaleFactor > 0))
            {
                status = "Choose a perspective Scene view and a positive material scale.";
                type = MessageType.Warning;
                return;
            }
            Transform camera = view.camera.transform;
            pose.Position = (root ? root.InverseTransformPoint(camera.position) : camera.position) / scaleFactor;
            pose.Euler = (root ? Quaternion.Inverse(root.rotation) * camera.rotation : camera.rotation).eulerAngles;
            status = "Captured one pose. Check the lens and distance settings for your target headset.";
            type = MessageType.Info;
        }

        private void Begin()
        {
            try
            {
                if (string.IsNullOrEmpty(input) || !input.EndsWith(".sxrq", StringComparison.OrdinalIgnoreCase) || !File.Exists(input))
                    throw new ArgumentException("Choose a local .sxrq file.");
                var limits = lowerBudgets.ToArray();
                bool complete = keepCompleteGroups;
                bool visibility = complete && filterOccluded;
                bool pack = !complete && compactSubsets && limits.Length > 0;
                int parent = complete ? 0 : temporaryParent;
                double fill = complete ? 0 : diskMegapixels * 1000000.0;
                if (poses.Count * (1 + limits.Length) > 32)
                    throw new ArgumentException("Choose up to 32 lists across all positions and budgets.");
                int previous = budget;
                foreach (int limit in limits)
                {
                    if (limit < 1 || limit >= previous)
                        throw new ArgumentException("Use positive limits in descending order.");
                    previous = limit;
                }
                if (parent != 0 && (parent <= budget || parent > pool || limits.Length >= 31))
                    throw new ArgumentException("Check the temporary parent limit and number of lower levels.");
                string scene = Path.GetFullPath(input);
                string dest = Path.ChangeExtension(scene, ".sxrv");
                bool replace = File.Exists(dest);
                if (replace && !EditorUtility.DisplayDialog("Replace detail views?", dest,
                    "Replace", "Cancel")) return;
                var plans = new QuestDetailViewBaker.Plan[poses.Count];
                for (int i = 0; i < poses.Count; ++i)
                    plans[i] = new QuestDetailViewBaker.Plan(poses[i], fov, width, height, eyeDistance,
                        near, far, padding, radius, degrees, budget, pool, fill, parent);
                status = null;
                progress = 0;
                phase = "Reading scene";
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                pending = Task.Run(() => QuestDetailViewBaker.Export(scene, plans, replace,
                    (text, value) => { phase = text; progress = value; }, token, limits, pack, complete, visibility), token);
            }
            catch (Exception e)
            {
                status = e.Message;
                type = MessageType.Error;
            }
        }

        private void OnInspectorUpdate()
        {
            if (pending == null) return;
            Repaint();
            if (!pending.IsCompleted) return;
            try
            {
                var results = pending.GetAwaiter().GetResult();
                var text = new StringBuilder("Saved ").AppendLine(Path.ChangeExtension(input, ".sxrv"));
                foreach (var r in results)
                {
                    text.Append($"Limit {r.RequestedBudget:N0} · {r.Count:N0} splats, {r.OriginalCount:N0} originals, {r.ProxyCount:N0} proxies. ");
                    if (r.Profile == QuestAnchorFit.VisibilityProfile)
                        text.Append($"Visibility filter removed {r.BaseCount - r.Count:N0} entries. ");
                    text.AppendLine(r.Profile == QuestDetailViewBaker.CompleteProfile
                        ? $"Estimated quads before clipping {r.EstimatedQuadPixels * .000001:F1} MP across both eyes."
                        : $"Estimated fill {r.EstimatedDiskPixels * .000001:F1} MP across both eyes.");
                }
                text.Append("Enable Use Prepared Detail Views before loading the scene. Use SplatShader, a positive splat limit, Trim Edges, Dense Proxies and Precise Room Sort. Set the pixel budget and backdrop start to zero.");
                status = text.ToString();
                type = MessageType.Info;
            }
            catch (OperationCanceledException)
            {
                status = "Preparation canceled.";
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

        private void OnDisable()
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
