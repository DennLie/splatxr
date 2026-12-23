using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SplatXR
{
    internal sealed class QuestDepthBackdropWindow : EditorWindow
    {
        private const string Title = "Prepare Depth Backdrop";
        private static readonly string[] Axes = { "Y-up", "Y-down", "Z-up" };
        [SerializeField] private string input = "", nearFolder = "";
        [SerializeField] private int up, resolution = 1056;
        [SerializeField] private Vector3 offset, cameraEuler;
        [SerializeField] private float scale = 1f, start = 6f, verticalFov = 75f, eyeSeparation = .064f;
        [SerializeField] private Vector3 planes = new Vector3(8, 16, 32);
        private Vector2 scroll;
        private string message;
        private MessageType status;

        [MenuItem("SplatXR/Prepare Depth Backdrop (Experimental)")]
        private static void Open() =>
            GetWindow<QuestDepthBackdropWindow>(Title).minSize = new Vector2(430, 485);

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.HelpBox("Experimental static forward view for one stereo pair. The edges are open, with no 360° coverage. Keep effects and physics on separate live objects. Use the normal renderer for interactive or animated scenes.", MessageType.Info);
            if (GUILayout.Button("Choose Source File"))
            {
                string path = EditorUtility.OpenFilePanelWithFilters("Choose splat file", "",
                    new[] { "Splat data", "ply,splat,csv,bytes" });
                if (!string.IsNullOrEmpty(path)) { input = path; message = null; }
            }
            EditorGUILayout.LabelField(input, EditorStyles.wordWrappedLabel);
            up = GUILayout.Toolbar(up, Axes);
            scale = EditorGUILayout.FloatField("Scale", scale);
            offset = EditorGUILayout.Vector3Field("Offset before X reflection", offset);
            cameraEuler = EditorGUILayout.Vector3Field("Camera Euler angles (degrees)", cameraEuler);
            EditorGUILayout.LabelField("Camera at the origin. Zero angles look along +Z. Both outputs use the aligned camera space.", EditorStyles.wordWrappedLabel);

            EditorGUILayout.Space();
            start = EditorGUILayout.FloatField("Backdrop starts at Z", start);
            planes = EditorGUILayout.Vector3Field("Depths (near, middle, far)", planes);
            verticalFov = EditorGUILayout.Slider("Vertical FOV (degrees)", verticalFov, 25f, 130f);
            resolution = EditorGUILayout.IntSlider("Square side (pixels)", resolution, 256, 2048);
            eyeSeparation = EditorGUILayout.FloatField("Eye separation (m)", eyeSeparation);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("A new backdrop asset goes in Assets. If any centers are closer than the start depth, choose a folder outside Assets and Packages for their .sxrq file.", EditorStyles.wordWrappedLabel);
            bool valid = ValidSettings(start, planes, verticalFov, resolution, eyeSeparation);
            if (!valid)
                EditorGUILayout.HelpBox("Use 0 < start ≤ near < middle < far and an eye separation above 0 and up to 0.2 m.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(!valid || string.IsNullOrEmpty(input) || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Prepare Depth Backdrop", GUILayout.Height(28))) Prepare();
            }
            if (!string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message, status);
            EditorGUILayout.EndScrollView();
        }

        internal static bool ValidSettings(float start, Vector3 depths, float fov, int size, float separation) =>
            start > 0 && start <= depths.x && depths.x < depths.y && depths.y < depths.z &&
            float.IsFinite(depths.z) && fov >= 25f && fov <= 130f && size >= 256 && size <= 2048 &&
            separation > 0 && separation <= .2f;

        internal static (Quaternion rotation, Vector3 translation) Alignment(int axis, Vector3 shift, Vector3 angles)
        {
            if (!float.IsFinite(angles.sqrMagnitude)) throw new ArgumentException("Enter finite camera angles.");
            var upright = axis == 1 ? Quaternion.AngleAxis(180f, Vector3.forward) :
                axis == 2 ? Quaternion.FromToRotation(Vector3.forward, Vector3.up) : Quaternion.identity;
            // Decode applies the X reflection F last. Move the camera inverse through it
            // so that F * view = inverse(camera) * F, including the source offset.
            var q = Quaternion.Euler(angles);
            var view = new Quaternion(-q.x, q.y, q.z, q.w);
            return (view * upright, view * shift);
        }

        internal static QuestSplatData[] NearOnly(QuestSplatData[] source, float start)
        {
            int count = 0;
            for (int i = 0; i < source.Length; ++i)
                if (source[i].CenterOpacity.z < start) ++count;
            if (count == source.Length)
                throw new InvalidDataException("No centers reach the backdrop. Lower the start depth or check the camera orientation.");
            if (count == 0) return Array.Empty<QuestSplatData>();
            var near = new QuestSplatData[count];
            int next = 0;
            for (int i = 0; i < source.Length; ++i)
                if (source[i].CenterOpacity.z < start) near[next++] = source[i];
            return near;
        }

        internal static void WriteNear(Stream output, QuestSplatData[] near, Action<string, float> progress)
        {
            progress?.Invoke("Building near detail levels", .33f);
            var tree = QuestLodBuilder.Build(near);
            progress?.Invoke("Measuring near detail", .47f);
            var detail = QuestLodDetail.Bake(near, tree);
            QuestScenePackage.Write(output, near, tree, detail,
                (step, t) => progress?.Invoke(step, .47f + .13f * t));
        }

        private static void Progress(string step, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar(Title, step, Mathf.Clamp01(fraction)))
                throw new OperationCanceledException();
        }

        private void Prepare()
        {
            string temp = null, nearPath = null;
            var warnings = new List<string>();
            try
            {
                var alignment = Alignment(up, offset, cameraEuler);
                Progress("Reading source", 0);
                var source = QuestSceneBaker.Decode(input, alignment.rotation, scale, alignment.translation, warnings.Add, Progress);
                Progress("Splitting by camera depth", .32f);
                var near = NearOnly(source, start);
                int nearCount = near.Length;
                string stem = Path.GetFileNameWithoutExtension(input);
                string asset = AssetDatabase.GenerateUniqueAssetPath($"Assets/{stem}_Backdrop.asset");
                if (string.IsNullOrEmpty(asset) || File.Exists(asset) || Directory.Exists(asset) || File.Exists(asset + ".meta"))
                    throw new IOException("Cannot create a new backdrop asset. Check the source name and the Assets folder.");
                if (nearCount > 0)
                {
                    EditorUtility.ClearProgressBar();
                    string folder = EditorUtility.OpenFolderPanel("Save near .sxrq outside Assets and Packages", nearFolder, "");
                    if (string.IsNullOrEmpty(folder)) throw new OperationCanceledException();
                    if (!QuestSceneBakerWindow.OutputAllowed(folder, Path.GetDirectoryName(Application.dataPath)))
                        throw new IOException("Choose a near output folder outside Assets and Packages.");
                    nearFolder = folder;
                    nearPath = QuestSceneBakerWindow.AvailablePath(folder, stem + "_Near.sxrq");
                    string part = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
                    using var stream = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    temp = part;
                    WriteNear(stream, near, Progress);
                    near = null; // Release the temporary near copy before allocating backdrop textures.
                }

                Progress("Preparing stereo backdrop", .6f);
                QuestDepthBackdropBaker.Bake(source, asset, start, planes, verticalFov, resolution, eyeSeparation,
                    (step, t) => Progress(step, .6f + .4f * t));
                if (temp != null)
                {
                    try { File.Move(temp, nearPath); temp = null; }
                    catch
                    {
                        // Only the asset successfully created by this invocation is ours.
                        if (!AssetDatabase.DeleteAsset(asset)) Debug.LogError($"Could not roll back {asset}.");
                        throw;
                    }
                }
                message = $"Backdrop saved to {asset}" + (nearPath == null ? "\nNo near splats." :
                    $"\n{nearCount:N0} near splats saved to {nearPath}");
                status = warnings.Count > 0 ? MessageType.Warning : MessageType.Info;
            }
            catch (OperationCanceledException) { message = "Preparation canceled."; status = MessageType.Info; }
            catch (Exception ex) { message = ex.Message; status = MessageType.Error; }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (warnings.Count > 0) message += "\n" + string.Join("\n", warnings);
                if (temp != null)
                {
                    try { File.Delete(temp); }
                    catch (Exception ex) { message += $"\nCould not remove {temp}. {ex.Message}"; status = MessageType.Error; }
                }
            }
        }
    }
}
