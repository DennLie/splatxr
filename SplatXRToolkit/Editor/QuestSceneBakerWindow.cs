using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SplatXR
{
    internal sealed class QuestSceneBakerWindow : EditorWindow
    {
        private const string Title = "Prepare Quest Scenes";
        private static readonly string[] Axes = { "Y-up", "Y-down", "Z-up" };
        [SerializeField] private List<string> inputs = new List<string>();
        [SerializeField] private string output = "";
        [SerializeField] private int up;
        [SerializeField] private float scale = 1f;
        [SerializeField] private bool balanceCellSize;
        [SerializeField] private bool directionalColors;
        [SerializeField] private Vector3 offset;
        private Vector2 scroll;
        private readonly List<(string text, MessageType type)> results = new List<(string, MessageType)>();

        [MenuItem("SplatXR/Prepare Quest Scenes")]
        private static void Open()
        {
            GetWindow<QuestSceneBakerWindow>(Title).minSize = new Vector2(420, 350);
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField($"Source files ({inputs.Count})", EditorStyles.boldLabel);
            Rect drop = GUILayoutUtility.GetRect(0, 40, GUILayout.ExpandWidth(true));
            GUI.Box(drop, "Drop .ply, .splat, .csv, .bytes, .tb29, .tbsh or folders");
            var e = Event.current;
            if (drop.Contains(e.mousePosition) && (e.type == EventType.DragUpdated || e.type == EventType.DragPerform))
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                if (e.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();
                    AddPaths(DragAndDrop.paths);
                }
                e.Use();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Add File"))
                AddPaths(EditorUtility.OpenFilePanelWithFilters("Add splat file", "",
                    new[] { "Splat data", "ply,splat,csv,bytes,tb29,tbsh" }));
            if (GUILayout.Button(new GUIContent("Add Folder", "Include supported files in this folder only.")))
                AddPaths(EditorUtility.OpenFolderPanel("Add splat folder", "", ""));
            if (GUILayout.Button("Clear"))
            {
                inputs.Clear();
                results.Clear();
            }
            EditorGUILayout.EndHorizontal();

            up = GUILayout.Toolbar(up, Axes);
            scale = EditorGUILayout.FloatField("Scale", scale);
            offset = EditorGUILayout.Vector3Field("Offset", offset);
            EditorGUILayout.HelpBox("The same transform applies to every source before the usual X reflection. Many COLMAP scenes use Y-down.", MessageType.Info);
            balanceCellSize = EditorGUILayout.Toggle(new GUIContent("Balance Cell Size",
                "Reduce the priority of large, sparse cells when baking local detail. Rebuild matching views after a change."),
                balanceCellSize);
            directionalColors = EditorGUILayout.Toggle(new GUIContent("Directional Colors",
                "Bake a .sxrh from .tbsh, PLY f_rest_* fields or the .sogsh file declared by SogToPly."), directionalColors);
            if (directionalColors) EditorGUILayout.HelpBox(
                "Select a .tbsh or a raw PLY. Keep a declared .sogsh beside its PLY. " +
                "Enable Directional Colors on the scene library to use the baked .sxrh.",
                MessageType.Info);
            else if (inputs.Exists(p => string.Equals(Path.GetExtension(p), ".tbsh", StringComparison.OrdinalIgnoreCase)))
                EditorGUILayout.HelpBox("Enable Directional Colors to include the embedded .tbsh palette.", MessageType.Warning);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Output Folder", GUILayout.Width(110)))
            {
                string path = EditorUtility.OpenFolderPanel("Choose a folder outside Assets and Packages", output, "");
                if (!string.IsNullOrEmpty(path))
                {
                    output = path;
                    results.Clear();
                }
            }
            EditorGUILayout.SelectableLabel(output, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            EditorGUILayout.EndHorizontal();

            bool valid = scale > 0 && float.IsFinite(scale) && float.IsFinite(offset.x) &&
                float.IsFinite(offset.y) && float.IsFinite(offset.z);
            if (!valid) EditorGUILayout.HelpBox("Use a positive scale and finite transform values.", MessageType.Warning);
            bool allowed = OutputAllowed(output, Path.GetDirectoryName(Application.dataPath));
            if (!allowed) EditorGUILayout.HelpBox("Choose a folder outside Assets and Packages, such as Build/QuestScenes.",
                string.IsNullOrEmpty(output) ? MessageType.Info : MessageType.Warning);
            using (new EditorGUI.DisabledScope(!valid || !allowed || inputs.Count == 0))
            {
                if (GUILayout.Button("Prepare .sxrq Packages", GUILayout.Height(28))) Prepare();
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (var result in results) EditorGUILayout.HelpBox(result.text, result.type);
            for (int i = 0; i < inputs.Count; ++i)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(new GUIContent(Path.GetFileName(inputs[i]), inputs[i]));
                if (GUILayout.Button("Remove", GUILayout.Width(70)))
                {
                    inputs.RemoveAt(i--);
                    results.Clear();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }

        private void AddPaths(params string[] paths)
        {
            if (paths.Length == 0 || string.IsNullOrEmpty(paths[0])) return;
            results.Clear();
            int before = inputs.Count;
            var known = new HashSet<string>(inputs, Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (string path in paths)
            {
                try
                {
                    var files = Directory.Exists(path) ? Directory.GetFiles(path) : new[] { path };
                    Array.Sort(files, StringComparer.Ordinal);
                    foreach (string file in files)
                    {
                        if (!Supported(file)) continue;
                        string full = Path.GetFullPath(file);
                        if (known.Add(full)) inputs.Add(full);
                    }
                }
                catch (Exception ex) { results.Add(($"{path}\n{ex.Message}", MessageType.Error)); }
            }
            if (inputs.Count == before)
                results.Add(("No new supported files found. Subfolders are skipped.", MessageType.Warning));
        }

        internal static bool Supported(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".ply" || ext == ".splat" || ext == ".csv" || ext == ".bytes" ||
                ext == ".tb29" || ext == ".tbsh";
        }

        internal static bool OutputAllowed(string folder, string project)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            string Full(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string candidate = Full(folder);
            return !candidate.StartsWith(Full(Path.Combine(project, "Assets")), StringComparison.OrdinalIgnoreCase) &&
                !candidate.StartsWith(Full(Path.Combine(project, "Packages")), StringComparison.OrdinalIgnoreCase);
        }

        internal static string AvailablePath(string folder, string input)
        {
            string name = Path.GetFileNameWithoutExtension(input);
            // Leading dots hide otherwise valid packages from the runtime and catalog.
            if (string.IsNullOrEmpty(name) || name[0] == '.') name = "Scan" + name;
            if (!QuestSceneLibrary.ValidName(name + ".sxrq"))
                throw new InvalidDataException("This source name cannot be used in the Quest scene library.");

            var occupied = new HashSet<string>(QuestSceneBaker.PackageStems(folder), StringComparer.OrdinalIgnoreCase);
            string stem = name;
            for (int n = 2; occupied.Contains(stem); ++n)
                stem = $"{name} ({n})";
            return Path.Combine(folder, stem + ".sxrq");
        }

        private void Prepare()
        {
            results.Clear();
            scroll = Vector2.zero;
            if (!Directory.Exists(output))
            {
                results.Add(("The output folder is unavailable. Choose another folder.", MessageType.Error));
                return;
            }
            Quaternion rotation = up == 1 ? Quaternion.AngleAxis(180f, Vector3.forward) :
                up == 2 ? Quaternion.FromToRotation(Vector3.forward, Vector3.up) : Quaternion.identity;
            int completed = 0;
            try
            {
                for (int i = 0; i < inputs.Count; ++i)
                {
                    string input = inputs[i];
                    string title = $"{i + 1}/{inputs.Count}  {Path.GetFileName(input)}";
                    try
                    {
                        string path = AvailablePath(output, input);
                        var warnings = new List<string>();
                        string summary = QuestSceneBaker.Bake(input, path, rotation, scale, offset,
                            warnings.Add,
                            (step, fraction) => EditorUtility.DisplayProgressBar(title, step,
                                (i + Mathf.Clamp01(fraction)) / inputs.Count), balanceCellSize, directionalColors);
                        results.Add(($"{Path.GetFileName(input)} → {Path.GetFileName(path)}\n{summary}", MessageType.Info));
                        if (warnings.Count != 0)
                            results.Add((title + "\n" + string.Join("\n", warnings), MessageType.Warning));
                        ++completed;
                    }
                    catch (Exception ex) { results.Add(($"{input}\n{ex.Message}", MessageType.Error)); }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            results.Insert(0, ($"Prepared {completed} of {inputs.Count} packages in {output}", MessageType.Info));
        }
    }
}
