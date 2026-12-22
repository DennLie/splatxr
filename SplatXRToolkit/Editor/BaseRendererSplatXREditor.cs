using UnityEngine;
using UnityEditor;
using System.Linq;
using System.Reflection;

namespace SplatXR
{
    [InitializeOnLoad]
    public static class BaseRendererSplatXROutlineDisabler
    {
        private static bool? savedOutlineState = null;
        private static bool wasShowingOutlineForSplatXR = false;

        static BaseRendererSplatXROutlineDisabler()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            Selection.selectionChanged += OnSelectionChanged;
        }

        private static void OnSelectionChanged()
        {
            bool isSplatXRSelected = false;
        
            foreach (var obj in Selection.gameObjects)
            {
                if (obj.GetComponent<BaseRendererSplatXR>() != null)
                {
                    isSplatXRSelected = true;
                    break;
                }
            }

            if (isSplatXRSelected && !wasShowingOutlineForSplatXR)
            {
                savedOutlineState = GetSelectionOutlineState();
                SetSelectionOutlineState(false);
                wasShowingOutlineForSplatXR = true;
            }
            else if (!isSplatXRSelected && wasShowingOutlineForSplatXR)
            {
                if (savedOutlineState.HasValue)
                {
                    SetSelectionOutlineState(savedOutlineState.Value);
                    savedOutlineState = null;
                }
                wasShowingOutlineForSplatXR = false;
            }
        }

        private static void OnSceneGUI(SceneView sceneView)
        {
            foreach (var obj in Selection.gameObjects)
            {
                BaseRendererSplatXR renderer = obj.GetComponent<BaseRendererSplatXR>();
                if (renderer != null)
                {
                    MeshRenderer meshRenderer = renderer.GetComponent<MeshRenderer>();
                    if (meshRenderer != null)
                    {
                        EditorUtility.SetSelectedRenderState(meshRenderer, EditorSelectedRenderState.Hidden);
                    }
                }
            }
        }

        private static bool GetSelectionOutlineState()
        {
            try
            {
                var annotationUtility = System.Type.GetType("UnityEditor.AnnotationUtility,UnityEditor");
                if (annotationUtility != null)
                {
                    var showOutlineProperty = annotationUtility.GetProperty("showSelectionOutline", 
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    if (showOutlineProperty != null)
                    {
                        return (bool)showOutlineProperty.GetValue(null);
                    }
                }
            }
            catch { }
            return true;
        }

        private static void SetSelectionOutlineState(bool enabled)
        {
            try
            {
                var annotationUtility = System.Type.GetType("UnityEditor.AnnotationUtility,UnityEditor");
                if (annotationUtility != null)
                {
                    var showOutlineProperty = annotationUtility.GetProperty("showSelectionOutline", 
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    if (showOutlineProperty != null)
                    {
                        showOutlineProperty.SetValue(null, enabled);
                    }
                }
            }
            catch { }
        }
    }

    [CustomEditor(typeof(BaseRendererSplatXR))]
    [CanEditMultipleObjects]
    public class BaseRendererSplatXREditor : Editor
    {
        private static readonly string[] cropPropertyNames =
        {
            "enableCropping",
            "cropBoundsMin",
            "cropBoundsMax",
            "cropBoundsRotation",
            "showCropBounds"
        };

        private static readonly string[] customPropertyNames = cropPropertyNames.Concat(new[]
        {
            "useQuestRenderer", "questRequireBuffered", "questPreciseRoomSort", "questSortInterval", "questFrustumPadding", "sortingRate",
            "questPacked", "questTrimEdges", "questBackdropStart", "questLod", "questSplatBudget", "questPixelBudget",
            "questPeripheralPriority", "questDenseProxies", "questTurnMode"
        }).ToArray();

        public override bool RequiresConstantRepaint()
        {
            return Application.isPlaying && target is BaseRendererSplatXR renderer && renderer.useQuestRenderer;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            if (!serializedObject.isEditingMultipleObjects)
            {
                var renderer = (BaseRendererSplatXR)target;
                int splatCount = renderer.LoadedSplatCount;
                if (!renderer.QuestLodActive && splatCount > SplatCsvLoader.RecommendedMaxSplats)
                {
                    EditorGUILayout.HelpBox(
                        $"This splat has {splatCount:N0} splats, more than the recommended maximum of {SplatCsvLoader.RecommendedMaxSplats:N0}. " +
                        "Rendering may be slow, especially on XR headsets. Consider cropping, decimating the splat, or using the LoD Renderer.",
                        MessageType.Warning);
                }
            }

            DrawPropertiesExcluding(serializedObject, customPropertyNames);
            DrawRendererSettings();

            SerializedProperty enableCropping = serializedObject.FindProperty("enableCropping");
            EditorGUILayout.Space(5);
            enableCropping.isExpanded = EditorGUILayout.BeginFoldoutHeaderGroup(enableCropping.isExpanded, "Cropping Controls");
            if (enableCropping.isExpanded)
            {
                EditorGUI.indentLevel++;
                foreach (string propertyName in cropPropertyNames)
                {
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(propertyName));
                }
                EditorGUI.indentLevel--;
            }
            EditorGUILayout.EndFoldoutHeaderGroup();

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawRendererSettings()
        {
            var quest = serializedObject.FindProperty("useQuestRenderer");
            EditorGUILayout.PropertyField(quest, new GUIContent("Quest Renderer", SplatRendererBlock.QuestRendererTooltip));
            if (quest.hasMultipleDifferentValues || !quest.boolValue)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("sortingRate"));
                return;
            }

            EditorGUILayout.PropertyField(serializedObject.FindProperty("questRequireBuffered"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questSortInterval"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questPreciseRoomSort"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questTurnMode"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questFrustumPadding"));
            var trim = serializedObject.FindProperty("questTrimEdges");
            EditorGUILayout.PropertyField(trim);
            if (trim.boolValue || trim.hasMultipleDifferentValues)
            {
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questBackdropStart"));
                EditorGUI.indentLevel--;
            }
            DrawQuestLodSettings();

            var renderer = (BaseRendererSplatXR)target;
            if (!Application.isPlaying || serializedObject.isEditingMultipleObjects)
            {
                EditorGUILayout.HelpBox("Experimental GPU rendering requires a main camera and the standard SplatXR or Radial Reveal shader. Editing uses the legacy renderer. Require Buffered hides splats on unsupported configurations during playback.", MessageType.Info);
            }
            else if (!renderer.QuestRendererActive && renderer.questRequireBuffered)
            {
                EditorGUILayout.HelpBox("Buffered rendering is inactive. Mesh fallback is disabled.", MessageType.Warning);
            }
            else if (!renderer.QuestRendererActive)
            {
                EditorGUILayout.HelpBox("Quest rendering is inactive. The legacy renderer uses the sorting rate below and ignores Quest budgets.", MessageType.Warning);
                EditorGUILayout.PropertyField(serializedObject.FindProperty("sortingRate"));
            }
            else
            {
                EditorGUILayout.LabelField("Quest Renderer · Active", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(new GUIContent("Submitted / Loaded", "Submitted splats are draw instances. Some may contribute no visible pixels."),
                    new GUIContent($"{renderer.QuestSubmittedCount:N0} / {renderer.LoadedSplatCount:N0}"));
                EditorGUILayout.LabelField("Selection Time", $"{renderer.QuestSelectionMs:F2} ms");
                EditorGUILayout.LabelField("Order Age", $"{renderer.QuestOrderAgeMs:F1} ms");
                if (renderer.QuestLodActive)
                {
                    EditorGUILayout.LabelField("Quest LoD", "Active");
                    EditorGUILayout.LabelField("Proxy Splats", $"{renderer.QuestProxyCount:N0}");
                    EditorGUILayout.LabelField(new GUIContent("Estimated Quad Pixels", "Total projected quad area across both eyes, including overlap."),
                        new GUIContent($"{renderer.QuestEstimatedPixels / 1000000f:F2} MP"));
                    if (renderer.QuestOverBudget)
                        EditorGUILayout.HelpBox("The coarsest detail level exceeds the budget. The renderer keeps these splats to preserve coverage.", MessageType.Warning);
                }
                else if (renderer.questLod != null)
                {
                    EditorGUILayout.HelpBox("Quest LoD is inactive. The renderer uses the original splats without budgets. Bake a new asset from the current splat data.", MessageType.Warning);
                }
            }
        }

        private void DrawQuestLodSettings()
        {
            var lod = serializedObject.FindProperty("questLod");
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questPacked"),
                    new GUIContent("Packed GPU Data", "Use 32 bytes per splat instead of 64. Lower precision may affect appearance."));
                EditorGUILayout.PropertyField(lod, new GUIContent("Quest LoD", "Assign detail levels baked from this splat asset. Leave empty to render the original splats without budgets."));

                var file = serializedObject.FindProperty("splatFilePath");
                var source = file.objectReferenceValue as TextAsset;
                using (new EditorGUI.DisabledScope(serializedObject.isEditingMultipleObjects || source == null))
                {
                    bool binary = source != null && QuestSplatBinary.IsBinary(source);
                    if (binary)
                        EditorGUILayout.HelpBox("Binary snapshot active. Rebuild after editing the original CSV. Older assets are preserved.", MessageType.Info);
                    string binaryLabel = binary ? "Rebuild Quest Binary" : "Bake Quest Binary";
                    if (GUILayout.Button(new GUIContent(binaryLabel,
                        "Create and assign a .bytes asset from the CSV to skip runtime text parsing. Rebuild assigned LoD levels as well.")))
                    {
                        try
                        {
                            EditorUtility.DisplayProgressBar(binaryLabel, "Encoding splats", 0.1f);
                            var baked = QuestLodBaker.BakeBinary(source);
                            var levels = lod.objectReferenceValue == null ? null : QuestLodBaker.BakeAndSave(baked);
                            file.objectReferenceValue = baked;
                            lod.objectReferenceValue = levels;
                            Undo.SetCurrentGroupName("Assign binary splat data");
                        }
                        catch (System.Exception exception)
                        {
                            Debug.LogException(exception, source);
                            EditorUtility.DisplayDialog("Binary bake failed", exception.Message, "OK");
                        }
                        finally { EditorUtility.ClearProgressBar(); }
                    }
                    if (GUILayout.Button(new GUIContent("Bake Quest LoD", "Create and assign a new asset from the selected renderer's splat data. Existing assets are preserved.")))
                    {
                        try
                        {
                            // ApplyModifiedProperties records Undo and prefab overrides for this assignment.
                            lod.objectReferenceValue = QuestLodBaker.BakeAndSave(source);
                            Undo.SetCurrentGroupName("Assign Quest LoD");
                        }
                        catch (System.Exception exception)
                        {
                            Debug.LogException(exception, source);
                            EditorUtility.DisplayDialog("Quest LoD bake failed", exception.Message, "OK");
                        }
                    }
                }
            }

            if (lod.hasMultipleDifferentValues || lod.objectReferenceValue == null) return;
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questSplatBudget"),
                new GUIContent("Splat Budget", "Target number of submitted splats. Set to 0 for no limit."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questPixelBudget"),
                new GUIContent("Pixel Budget (MP)", "Estimated projected quad pixels across both eyes, in millions. Set to 0 for no limit."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questPeripheralPriority"),
                new GUIContent("Peripheral Priority", "1 preserves the usual distribution. Lower values favor the center of either eye and can reduce detail at the edges."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questDenseProxies"),
                new GUIContent("Dense LoD Proxies", "Fill gaps on dense surfaces by making opaque proxies fade more slowly toward the edge. Check fine details and GPU time."));
        }
    }
}
