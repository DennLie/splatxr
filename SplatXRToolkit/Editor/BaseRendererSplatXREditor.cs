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
            "useQuestRenderer", "questRequireBuffered", "questPreciseRoomSort", "questRefineRoomSort", "questExactDistance", "questFillVisible", "questSortInterval", "questFrustumPadding", "sortingRate",
            "questPacked", "questInitializationBudgetMs", "questTrimEdges", "questFilterThinSplats", "questFilterReferenceHeight", "questMatchViewFilter", "questCorrectSplatShape", "questScanComposite", "questBackdropStart", "questLod", "questSplatBudget", "questPixelBudget",
            "questAdaptiveBudget", "questSkipPixelEstimate", "questPeripheralPriority", "questPrioritizeLocalDetail", "questStabilizeLod", "questBlendLod", "questBlendLodFallback", "questBlendOriginals", "questDenseProxies", "questTurnMode",
            "questUsePortalPair", "questPortalCommands", "questPortalLeft", "questPortalRight"
        }).ToArray();

        public override bool RequiresConstantRepaint()
        {
            return Application.isPlaying && target is BaseRendererSplatXR renderer &&
                (renderer.useQuestRenderer || renderer.TryGetComponent<QuestSceneLibrary>(out _));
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
            bool library = !serializedObject.isEditingMultipleObjects &&
                ((BaseRendererSplatXR)target).TryGetComponent<QuestSceneLibrary>(out _);
            if (library)
                EditorGUILayout.HelpBox("The scene library always uses packed buffered rendering and its own LoD data. The Quest Renderer toggle and asset bake settings apply to the inspector file.", MessageType.Info);
            if (!library && (quest.hasMultipleDifferentValues || !quest.boolValue))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("sortingRate"));
                return;
            }

            var portal = serializedObject.FindProperty("questUsePortalPair");
            EditorGUILayout.PropertyField(portal);
            if (portal.boolValue || portal.hasMultipleDifferentValues)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questPortalLeft"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questPortalRight"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questPortalCommands"));
                EditorGUILayout.HelpBox("Built-in only. Exclude the splat layer on MainCamera and include it on both portal cameras. Setup assigns the pair, sets Target Eye to None and renders both eyes before MainCamera. Mesh fallback is disabled.", MessageType.Info);
                if (!serializedObject.isEditingMultipleObjects && !EditorApplication.isPlayingOrWillChangePlaymode &&
                    GUILayout.Button("Set Up Portal Pair"))
                {
                    string error = SetUpPortalPair(serializedObject, Camera.main);
                    if (error != null) EditorUtility.DisplayDialog("Portal setup failed", error, "OK");
                }
            }
            if (!portal.boolValue || portal.hasMultipleDifferentValues)
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questRequireBuffered"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questSortInterval"));
            var roomSort = serializedObject.FindProperty("questPreciseRoomSort");
            EditorGUILayout.PropertyField(roomSort);
            using (new EditorGUI.DisabledScope(!roomSort.boolValue && !roomSort.hasMultipleDifferentValues))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questRefineRoomSort"));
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
            var packed = serializedObject.FindProperty("questPacked");
            using (new EditorGUI.DisabledScope(!library && !packed.boolValue && !packed.hasMultipleDifferentValues))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questFilterThinSplats"),
                    new GUIContent("Filter Thin Splats", "Soften subpixel edges in the packed base shader. May reduce shimmer and fine detail. Effect shaders keep their original projections."));
                using (new EditorGUI.DisabledScope(portal.boolValue && !portal.hasMultipleDifferentValues))
                {
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("questFilterReferenceHeight"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("questMatchViewFilter"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("questCorrectSplatShape"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("questScanComposite"));
                }
            }
            DrawQuestLodSettings(library);

            var renderer = (BaseRendererSplatXR)target;
            if (!Application.isPlaying || serializedObject.isEditingMultipleObjects)
            {
                EditorGUILayout.HelpBox("Experimental GPU rendering requires a main camera and a supported SplatXR shader (standard, Radial Reveal, Disintegrate, Digital Rain, Grow or Pulse). Editing uses the legacy renderer. Require Buffered hides splats on unsupported configurations during playback.", MessageType.Info);
            }
            else if (renderer.QuestInitializing)
            {
                EditorGUILayout.HelpBox("Preparing splats. A new scene takes over once the first complete selection is ready.", MessageType.Info);
            }
            else if (library && !renderer.QuestRendererActive && renderer.splatFilePath == null)
            {
                EditorGUILayout.HelpBox("Choose a prepared scene on the Quest Scene Library component.", MessageType.Info);
            }
            else if (!renderer.QuestRendererActive && (renderer.questRequireBuffered || renderer.questUsePortalPair))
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
                EditorGUILayout.LabelField(new GUIContent("Submitted / Loaded", "Submitted splats include selected originals and LoD proxies. Some may contribute no visible pixels."),
                    new GUIContent($"{renderer.QuestSubmittedCount:N0} / {renderer.LoadedSplatCount:N0}"));
                EditorGUILayout.LabelField("Selection Time", $"{renderer.QuestSelectionMs:F2} ms");
                EditorGUILayout.LabelField("Order Age", $"{renderer.QuestOrderAgeMs:F1} ms");
                if (renderer.QuestLodActive)
                {
                    EditorGUILayout.LabelField("Quest LoD", "Active");
                    if (renderer.questAdaptiveBudget)
                    {
                        if (renderer.QuestAppGpuMs > 0)
                            EditorGUILayout.LabelField("XR App GPU / Display", $"{renderer.QuestAppGpuMs:F2} ms / {renderer.QuestDisplayHz:F1} Hz");
                        else
                            EditorGUILayout.HelpBox("Waiting for valid XR app GPU time and refresh rate. Limits stay at their last values.", MessageType.Info);
                        EditorGUILayout.LabelField("Requested Budget Scale", $"{renderer.QuestBudgetScale:P0}");
                        if (renderer.QuestAppliedSplatBudget > 0)
                            EditorGUILayout.LabelField("Applied Splat Budget", $"{renderer.QuestAppliedSplatBudget:N0}");
                        if (renderer.QuestAppliedPixelBudget > 0)
                            EditorGUILayout.LabelField("Applied Pixel Budget", $"{renderer.QuestAppliedPixelBudget * 1e-6f:F2} MP");
                    }
                    EditorGUILayout.LabelField("Proxy Splats", $"{renderer.QuestProxyCount:N0}");
                    var projection = renderer.QuestUsesPreparedDetail
                        ? new GUIContent("Baked Stereo Quad Pixels", "Reference estimate at the prepared pose, lens and resolution. Live drawing cost can differ.")
                        : new GUIContent("Estimated Quad Pixels", "Total projected quad area across both eyes, including overlap.");
                    if (renderer.QuestUsesTemporaryCoverage)
                        EditorGUILayout.LabelField("Temporary coarse view", "Waiting for live LoD");
                    else if (renderer.QuestPixelEstimateSkipped)
                        EditorGUILayout.LabelField(projection, new GUIContent("Skipped"));
                    else EditorGUILayout.LabelField(projection,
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

        internal static string SetUpPortalPair(SerializedObject serializedObject, Camera main)
        {
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null)
                return "Portal rendering requires the Built-in Render Pipeline.";
            if (main == null) return "Enable a camera tagged MainCamera.";
            var splat = ((BaseRendererSplatXR)serializedObject.targetObject).gameObject;
            if (main.gameObject.scene != splat.scene)
                return "Select a splat in the same scene as MainCamera.";

            var eyes = main.GetComponentsInChildren<BlendingPortalCamera>(true)
                .Where(eye => eye.transform.parent == main.transform)
                .OrderBy(eye => eye.targetStereoscopicEye).ToArray();
            if (eyes.Length != 2 || eyes[0].transform == eyes[1].transform ||
                eyes[0].targetStereoscopicEye != Camera.StereoscopicEye.Left ||
                eyes[1].targetStereoscopicEye != Camera.StereoscopicEye.Right)
                return "MainCamera needs exactly two direct children with BlendingPortalCamera, one Left and one Right.";

            int mask = 1 << splat.layer;
            if ((main.cullingMask & mask) != 0)
                return $"Exclude splat layer {splat.layer} from the MainCamera culling mask.";
            var cameras = new Camera[2];
            for (int i = 0; i < eyes.Length; ++i)
            {
                var eye = eyes[i];
                var attached = eye.GetComponents<Camera>();
                if (attached.Length != 1 || !eye.isActiveAndEnabled || !attached[0].isActiveAndEnabled || attached[0].orthographic)
                    return $"{eye.name} needs an active BlendingPortalCamera and exactly one enabled perspective Camera.";
                if ((attached[0].cullingMask & mask) == 0)
                    return $"Include splat layer {splat.layer} in the culling mask of {eye.name}.";
                if (serializedObject.FindProperty("questPortalCommands").boolValue && attached[0].cullingMask != mask)
                    return $"Portal commands require {eye.name} to see only splat layer {splat.layer}.";
                cameras[i] = attached[0];
            }

            // ApplyModifiedProperties records Undo and prefab overrides for the renderer references.
            const string action = "Set Up Portal Pair";
            Undo.SetCurrentGroupName(action);
            Undo.RecordObjects(cameras, action);
            serializedObject.FindProperty("questPortalLeft").objectReferenceValue = eyes[0];
            serializedObject.FindProperty("questPortalRight").objectReferenceValue = eyes[1];
            for (int i = 0; i < cameras.Length; ++i)
            {
                var camera = cameras[i];
                camera.stereoTargetEye = StereoTargetEyeMask.None;
                camera.depth = main.depth - (2 - i);
                if (PrefabUtility.IsPartOfPrefabInstance(camera))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(camera);
            }
            return null;
        }

        private void DrawQuestLodSettings(bool library)
        {
            var lod = serializedObject.FindProperty("questLod");
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questPacked"),
                    new GUIContent("Packed GPU Data", "Use 32 bytes per splat instead of 64. Lower precision may affect appearance."));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questInitializationBudgetMs"),
                    new GUIContent("Binary Preparation (ms)", "Soft per-frame budget per renderer for binary upload and bounds. 0 loads synchronously. Validation and allocation can still stall. Wait for QuestSubmittedCount before starting a short effect."));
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

            if (!library && (lod.hasMultipleDifferentValues || lod.objectReferenceValue == null)) return;
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questSplatBudget"),
                new GUIContent("Splat Budget", "Target number of submitted splats. Set to 0 for no limit."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questPixelBudget"),
                new GUIContent("Pixel Budget (MP)", "Estimated projected quad pixels across both eyes, in millions. Set to 0 for no limit."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questAdaptiveBudget"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questSkipPixelEstimate"),
                new GUIContent("Skip Pixel Estimate", "Save CPU time on live LoD when Pixel Budget is zero. Prepared views retain their baked estimate."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questPeripheralPriority"),
                new GUIContent("Peripheral Priority", "1 preserves the usual distribution. Lower values favor the center of either eye and can reduce detail at the edges."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questStabilizeLod"),
                new GUIContent("Stabilize Live LoD", "Reduce changes between nearby camera poses. Compare moving and stationary views."));
            var blend = serializedObject.FindProperty("questBlendLod");
            EditorGUILayout.PropertyField(blend,
                new GUIContent("Blend Central LoD", "Blend complete 4 to 16 and 16 to 64 upgrades in live prepared scans. Requires stabilization, precise sort, dense proxies, edge trim, a positive splat budget and Skip Pixel Estimate with zero pixel budget."));
            using (new EditorGUI.DisabledScope(!blend.boolValue && !blend.hasMultipleDifferentValues))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questBlendLodFallback"),
                    new GUIContent("Allow One Wider Blend", "Try one upgrade within 30 degrees only when no transition is selected. Experimental. Check GPU cost and motion on device."));
            var refine = serializedObject.FindProperty("questRefineRoomSort");
            var precise = serializedObject.FindProperty("questPreciseRoomSort");
            bool Missing(string property)
            {
                var value = serializedObject.FindProperty(property);
                return !value.boolValue && !value.hasMultipleDifferentValues;
            }
            bool unavailable = Missing("questPreciseRoomSort") || Missing("questStabilizeLod") ||
                Missing("questSkipPixelEstimate") || Missing("questDenseProxies") || Missing("questTrimEdges");
            using (new EditorGUI.DisabledScope(unavailable))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questFillVisible"),
                    new GUIContent("Fill Visible LoD", "Use spare slots after visibility tests for complete central cells. Requires one packed live scan, a positive splat limit, zero pixel budget, precise sort, stabilized LoD, skipped pixel estimates, dense proxies and edge trim."));
            using (new EditorGUI.DisabledScope(unavailable || Missing("questRefineRoomSort")))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questExactDistance"),
                    new GUIContent("Exact Distance", "Use full float distances for the same eligible live scan with Refine Room Sort. Independent of Fill Visible LoD. Three CPU passes and about 4.8 MiB of sorting scratch at 300k."));

            using (new EditorGUI.DisabledScope((!blend.boolValue && !blend.hasMultipleDifferentValues) ||
                                               (!refine.boolValue && !refine.hasMultipleDifferentValues) ||
                                               (!precise.boolValue && !precise.hasMultipleDifferentValues)))
                EditorGUILayout.PropertyField(serializedObject.FindProperty("questBlendOriginals"),
                    new GUIContent("Blend Original Detail", "Try complete upgrades to originals with Refine Room Sort. Uses spare slots within the live limit. Overrides Allow One Wider Blend while active."));
            var detail = serializedObject.FindProperty("questPrioritizeLocalDetail");
            EditorGUILayout.PropertyField(detail, new GUIContent("Prioritize Local Detail",
                "Use baked color variation, density and opacity to choose which cells to refine first."));
            if (detail.boolValue && lod.objectReferenceValue is QuestLodAsset asset && !asset.HasDetailPriorities)
                EditorGUILayout.HelpBox("Bake Quest LoD again to include local detail priorities. This asset uses the original selection.", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("questDenseProxies"),
                new GUIContent("Dense LoD Proxies", "Fill gaps on dense surfaces by making opaque proxies fade more slowly toward the edge. Check fine details and GPU time."));
        }
    }
}
