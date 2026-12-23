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
        [SerializeField] private bool detailView;
        [SerializeField] private float outerFov, detailFov;
        [SerializeField] private Vector3 planes = new Vector3(8, 16, 32);
        [SerializeField] private bool separateEffect;
        [SerializeField] private Bounds effectBox = new Bounds(new Vector3(0, 0, 8), new Vector3(2, 3, 2));
        private Vector2 scroll;
        private string message;
        private MessageType status;

        [MenuItem("SplatXR/Prepare Depth Backdrop (Experimental)")]
        private static void Open() =>
            GetWindow<QuestDepthBackdropWindow>(Title).minSize = new Vector2(430, 485);

        private void OnEnable() => SceneView.duringSceneGui += DrawEffectBox;

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawEffectBox;
            SceneView.RepaintAll();
        }

        private void DrawEffectBox(SceneView view)
        {
            if (!separateEffect || !ValidBox(effectBox)) return;
            using (new Handles.DrawingScope(Color.cyan, Matrix4x4.identity))
                Handles.DrawWireCube(effectBox.center, effectBox.size);
        }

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
            EditorGUILayout.LabelField("Camera at the origin. Zero angles look along +Z. All outputs use the aligned camera space.", EditorStyles.wordWrappedLabel);

            EditorGUILayout.Space();
            start = EditorGUILayout.FloatField("Backdrop starts at Z", start);
            planes = EditorGUILayout.Vector3Field("Depths (near, middle, far)", planes);
            detailView = EditorGUILayout.ToggleLeft("Add a sharper inner view", detailView);
            if (detailView)
            {
                // Initialize once. Toggling preserves both the single and dual settings.
                if (outerFov == 0) (outerFov, detailFov) = InitialFields(verticalFov);
                outerFov = EditorGUILayout.Slider("Outer vertical FOV (°)", outerFov, 25f, 130f);
                detailFov = EditorGUILayout.Slider("Inner vertical FOV (°)", detailFov, 25f, 130f);
            }
            else verticalFov = EditorGUILayout.Slider("Vertical FOV (degrees)", verticalFov, 25f, 130f);
            resolution = EditorGUILayout.IntSlider("Square side (pixels)", resolution, 256, 2048);
            long bytes = TextureBytes(resolution, detailView);
            EditorGUILayout.LabelField("Texture data only", $"{bytes:N0} bytes ({bytes / 1048576d:N2} MiB)");
            eyeSeparation = EditorGUILayout.FloatField("Eye separation (m)", eyeSeparation);

            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            separateEffect = EditorGUILayout.ToggleLeft("Save an effect region as a separate 3D package", separateEffect);
            if (separateEffect)
            {
                effectBox = EditorGUILayout.BoundsField("Effect region", effectBox);
                EditorGUILayout.HelpBox("The cyan box uses aligned coordinates at the origin. Every center inside goes to the effect package, even beyond the depth split. Check the edges of your object. The box can also capture unrelated points.", MessageType.Info);
                if (!ValidBox(effectBox))
                    EditorGUILayout.HelpBox("Choose a finite box with positive size on all axes.", MessageType.Warning);
            }
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            EditorGUILayout.LabelField("The backdrop goes in Assets. Save live .sxrq packages outside Assets and Packages.", EditorStyles.wordWrappedLabel);
            bool valid = ValidSettings(start, planes, detailView ? outerFov : verticalFov, resolution, eyeSeparation);
            if (!valid)
                EditorGUILayout.HelpBox("Use 0 < start ≤ near < middle < far and an eye separation above 0 and up to 0.2 m.", MessageType.Warning);
            if (detailView && !ValidDetailFov(detailFov, outerFov))
            {
                valid = false;
                EditorGUILayout.HelpBox("The inner FOV must be at least 25° and smaller than the outer FOV.", MessageType.Warning);
            }
            using (new EditorGUI.DisabledScope(!valid || (separateEffect && !ValidBox(effectBox)) || string.IsNullOrEmpty(input) || EditorApplication.isPlayingOrWillChangePlaymode))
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

        internal static (float outer, float inner) InitialFields(float single) =>
            single == 75f || single == 25f ? (110f, single) : (single, Mathf.Clamp(single * (75f / 110f), 25f, 75f));

        internal static bool ValidDetailFov(float detail, float outer) =>
            detail == 0f || (detail >= 25f && detail < outer);

        // Per view: six color and two inverse-depth RGBA32 slices, without mipmaps.
        internal static long TextureBytes(int size, bool dual) => 4L * size * size * (dual ? 16 : 8);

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

        internal static bool ValidBox(Bounds box)
        {
            var size = box.size;
            return size.x > 0 && size.y > 0 && size.z > 0 &&
                float.IsFinite(box.min.sqrMagnitude) && float.IsFinite(box.max.sqrMagnitude);
        }

        internal static bool IsStatic(Vector4 center, float start, Bounds? box) =>
            center.z >= start && !(box.HasValue && box.Value.Contains((Vector3)center));

        internal static QuestSplatData[] NearOnly(QuestSplatData[] source, float start) =>
            SplitLive(source, start, null).near;

        internal static (QuestSplatData[] near, QuestSplatData[] effect) SplitLive(
            QuestSplatData[] source, float start, Bounds? box)
        {
            if (box.HasValue && !ValidBox(box.Value)) throw new ArgumentOutOfRangeException(nameof(box));
            int nearCount = 0, effectCount = 0;
            for (int i = 0; i < source.Length; ++i)
            {
                Vector4 center = source[i].CenterOpacity;
                if (box.HasValue && box.Value.Contains((Vector3)center)) ++effectCount;
                else if (center.z < start) ++nearCount;
            }
            if (box.HasValue && effectCount == 0)
                throw new InvalidDataException("No splat centers in the effect region. Check the box and camera alignment.");
            if (nearCount + effectCount == source.Length)
                throw new InvalidDataException("No centers left for the backdrop. Lower the start depth or reduce the effect region.");
            if (nearCount + effectCount == 0)
                return (Array.Empty<QuestSplatData>(), Array.Empty<QuestSplatData>());
            var near = new QuestSplatData[nearCount];
            var effect = new QuestSplatData[effectCount];
            int a = 0, b = 0;
            for (int i = 0; i < source.Length; ++i)
            {
                Vector4 center = source[i].CenterOpacity;
                if (box.HasValue && box.Value.Contains((Vector3)center)) effect[b++] = source[i];
                else if (center.z < start) near[a++] = source[i];
            }
            return (near, effect);
        }

        internal static string WriteNear(Stream output, QuestSplatData[] near, Action<string, float> progress)
        {
            progress?.Invoke("Building detail levels", 0);
            var tree = QuestLodBuilder.Build(near);
            progress?.Invoke("Measuring local detail", .5f);
            var detail = QuestLodDetail.Bake(near, tree);
            return QuestScenePackage.Write(output, near, tree, detail,
                (step, t) => progress?.Invoke(step, .5f + .5f * t));
        }

        private static void Progress(string step, float fraction)
        {
            if (EditorUtility.DisplayCancelableProgressBar(Title, step, Mathf.Clamp01(fraction)))
                throw new OperationCanceledException();
        }

        // Every path recorded here was created exclusively by this invocation.
        // On failure remove only those files, including any already published sibling.
        internal static void Publish(string nearPath, QuestSplatData[] near, string effectPath,
            QuestSplatData[] effect, Action<string, string> bakeBackdrop, Action<string, float> progress)
        {
            var pending = new List<(string temp, string final)>();
            int moved = 0;
            string Stage(string path, QuestSplatData[] records, float from, float range)
            {
                if (records.Length == 0) return null;
                string part = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".part");
                using var stream = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                pending.Add((part, path));
                return WriteNear(stream, records, (step, t) => progress?.Invoke(step, from + range * t));
            }

            try
            {
                string nearId = Stage(nearPath, near, .33f, effect.Length == 0 ? .27f : .135f);
                string effectId = Stage(effectPath, effect, .465f, .135f);
                bakeBackdrop(nearId, effectId);
                foreach (var item in pending)
                {
                    File.Move(item.temp, item.final);
                    ++moved;
                }
            }
            catch
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    string owned = i < moved ? pending[i].final : pending[i].temp;
                    try { File.Delete(owned); }
                    catch (Exception ex) { Debug.LogError($"Could not roll back {owned}. {ex.Message}"); }
                }
                throw;
            }
        }

        private void Prepare()
        {
            var warnings = new List<string>();
            try
            {
                var alignment = Alignment(up, offset, cameraEuler);
                Progress("Reading source", 0);
                var source = QuestSceneBaker.Decode(input, alignment.rotation, scale, alignment.translation, warnings.Add, Progress);
                Progress("Splitting live and static splats", .32f);
                Bounds? box = separateEffect ? effectBox : (Bounds?)null;
                var (near, effect) = SplitLive(source, start, box);
                string stem = Path.GetFileNameWithoutExtension(input);
                string asset = AssetDatabase.GenerateUniqueAssetPath($"Assets/{stem}_Backdrop.asset");
                if (string.IsNullOrEmpty(asset) || File.Exists(asset) || Directory.Exists(asset) || File.Exists(asset + ".meta"))
                    throw new IOException("Cannot create a new backdrop asset. Check the source name and the Assets folder.");
                string nearPath = null, effectPath = null;
                if (near.Length + effect.Length > 0)
                {
                    EditorUtility.ClearProgressBar();
                    string folder = EditorUtility.OpenFolderPanel("Save live packages outside Assets and Packages", nearFolder, "");
                    if (string.IsNullOrEmpty(folder)) throw new OperationCanceledException();
                    if (!QuestSceneBakerWindow.OutputAllowed(folder, Path.GetDirectoryName(Application.dataPath)))
                        throw new IOException("Choose an output folder outside Assets and Packages.");
                    nearFolder = folder;
                    if (near.Length > 0) nearPath = QuestSceneBakerWindow.AvailablePath(folder, stem + "_Near.sxrq");
                    if (effect.Length > 0) effectPath = QuestSceneBakerWindow.AvailablePath(folder, stem + "_Effect.sxrq");
                }

                bool baked = false;
                try
                {
                    Publish(nearPath, near, effectPath, effect, (nearId, effectId) =>
                    {
                        Progress("Preparing stereo backdrop", .6f);
                        QuestDepthBackdropBaker.Bake(source, asset, start, planes, detailView ? outerFov : verticalFov,
                            resolution, eyeSeparation, (step, t) => Progress(step, .6f + .4f * t), box,
                            detailView ? detailFov : 0f, nearId, effectId);
                        baked = true;
                    }, Progress);
                }
                catch
                {
                    if (baked && !AssetDatabase.DeleteAsset(asset)) Debug.LogError($"Could not roll back {asset}.");
                    throw;
                }
                message = $"Backdrop saved to {asset}" + (nearPath == null ? "\nNo near splats." :
                    $"\n{near.Length:N0} near splats saved to {nearPath}");
                if (effectPath != null) message += $"\n{effect.Length:N0} effect splats saved to {effectPath}. Load on a second renderer.";
                status = warnings.Count > 0 ? MessageType.Warning : MessageType.Info;
            }
            catch (OperationCanceledException) { message = "Preparation canceled."; status = MessageType.Info; }
            catch (Exception ex) { message = ex.Message; status = MessageType.Error; }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (warnings.Count > 0) message += "\n" + string.Join("\n", warnings);
            }
        }
    }
}
