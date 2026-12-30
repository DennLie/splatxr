using UnityEngine;
using Unity.Collections;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SplatXR
{
    #if UNITY_EDITOR
    using UnityEditor;
    #endif

    [ExecuteAlways]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class BaseRendererSplatXR : MonoBehaviour
    {

        [Header("Splat Settings")]
        [SerializeField, Tooltip("USplat CSV or a binary snapshot created with Bake Quest Binary.")]
        public TextAsset splatFilePath;

        [SerializeField]
        [Tooltip("Rate in seconds for sorting the splats. Keep a higher number for performance on larger scenes and lower number for smaller objects")]
        public float sortingRate = 1.0f;

        [Tooltip("Use the experimental buffered renderer for the main camera in Play Mode and builds.")]
        public bool useQuestRenderer;
        [Tooltip("In Play Mode, hide the splats if buffered rendering is unavailable. Avoids building a full mesh for large scenes. Unsupported effects and secondary cameras may lose the splats.")]
        public bool questRequireBuffered;
        [Tooltip("Built-in only. Draw exclusively to an assigned pair of mono portal cameras. Invalid configurations hide splats and disable mesh fallback.")]
        public bool questUsePortalPair;
        [Tooltip("For a dedicated Built-in portal pair, schedule splats on both cameras before transparent geometry. Both masks must contain only this layer.")]
        public bool questPortalCommands;
        public BlendingPortalCamera questPortalLeft, questPortalRight;
        private bool BufferedOnly => questRequireBuffered || questUsePortalPair;
        private bool deferPortal;
        private Camera loadedLeft, loadedRight;
        [Min(0), Tooltip("Minimum seconds between view-dependent selection and sorting updates.")]
        public float questSortInterval = 0.033f;
        [Tooltip("Use finer depth bins from 0.125 up to 16 world units to reduce flicker during motion. Distances outside that range have coarser bins. May increase CPU time.")]
        public bool questPreciseRoomSort;
        [Tooltip("With Precise Room Sort, use two passes on live lists to reduce flicker while moving. Costs extra CPU time. Scan groups and scenes above 16,777,136 entries including proxies keep the single pass.")]
        public bool questRefineRoomSort;
        [Tooltip("Experimental. Sort positive float distances exactly in three CPU passes. Requires Precise and Refine Room Sort on an eligible single live scan. The extra sorter uses about 4.8 MiB at 300k, excluding output IDs.")]
        public bool questExactDistance;
        [Tooltip("Experimental. Spend slots freed by frustum rejection on complete visible LoD cells near the center. Requires stabilized count-only sorting on a single packed scan. Can increase draw cost.")]
        public bool questFillVisible;
        [Tooltip("With baked LoD, shorten the minimum sort interval to 20 ms during turns if it is longer. Anticipate also prepares extra detail ahead of sustained rotation. This can increase CPU and GPU load.")]
        public QuestTurnMode questTurnMode;
        [Min(0), Tooltip("Extra space outside the eye frusta in world units, to tolerate head motion.")]
        public float questFrustumPadding = 0.1f;
        [Tooltip("Pack GPU attributes into 32 bytes per splat. Requires extra shader math.")]
        public bool questPacked;
        [Min(0), Tooltip("Soft main-thread budget per frame for binary splat preparation in Play Mode. A positive value also builds LoD bounds on a worker. Zero starts synchronous loading. Validation and allocation can still stall. No splats are drawn during preparation.")]
        public float questInitializationBudgetMs;
        [Tooltip("Shrink the bounds of faint splats to reduce raster work. Contributions below 0.5/255 alpha can be lost and accumulate across layers.")]
        public bool questTrimEdges;
        [Tooltip("Filter very thin projections in the packed base shader. Can reduce shimmer at the cost of fine detail and extra vertex work.")]
        public bool questFilterThinSplats;
        [Min(0), Tooltip("Optional minimum image height in pixels for the packed base shader's Gaussian filter. Zero uses the render target. Values above 8192 are clamped. A higher value can reduce blur at low resolution, but may cause shimmer or gaps. Use Match View Filter to extend it to packed effect and portal draws.")]
        public int questFilterReferenceHeight;
        [Tooltip("Keep the same minimum Gaussian filter height for packed effect shaders and both portal views. Off preserves their native target filters.")]
        public bool questMatchViewFilter;
        [Tooltip("Keep small, round splats circular on the packed base path and compensate their opacity. This takes precedence over Filter Thin Splats for the main view. Effects and portal pairs keep their existing projections.")]
        public bool questCorrectSplatShape;
        [Tooltip("Experimental. Assign QuestScanComposite to blend a single scan in display colors. Requires a linear built-in forward camera with a single-sample stereo array or render texture. Special effect materials, portal pairs and color adjustments use the ordinary path.")]
        public Shader questScanComposite;
        [Min(0), Tooltip("Experimental isolated scan only. Use zero whenever opaque geometry needs to occlude the scan. A smaller side such as 592 keeps a native center and reduces peripheral resolution. Requires QuestScanComposite.")]
        public int questIsolatedScanSide;
        [Min(0), Tooltip("With Trim Edges, crop nearly opaque splats beyond this radius from the asset origin more aggressively. Use only for dense background shells. Zero disables it. Sparse layers can show gaps or square edges.")]
        public float questBackdropStart;
        [Tooltip("Optional spatial detail levels baked from this renderer's splat asset.")]
        public QuestLodAsset questLod;
        [Min(0), Tooltip("Target instances per view with a baked hierarchy. Zero disables the limit.")]
        public int questSplatBudget = 300000;
        [Min(0), Tooltip("Estimated quad megapixels across both eyes. Zero disables the limit.")]
        public float questPixelBudget;
        [Tooltip("With LoD, use XR app GPU time and display refresh rate to adapt positive splat and pixel budgets between 25% and 100%. The display refresh rate is unchanged.")]
        public bool questAdaptiveBudget;
        [Tooltip("Skip the live quad pixel estimate to reduce CPU work when Pixel Budget is zero. A positive Pixel Budget always enables the estimate. Prepared views keep their baked estimates.")]
        public bool questSkipPixelEstimate;
        [Range(0.1f, 1f), Tooltip("Relative LoD priority at the edges of a perspective view. 1 keeps the original distribution. Try 0.3 to favor detail near the center of either eye.")]
        public float questPeripheralPriority = 1f;
        [Tooltip("Prefer detail where merging splats loses local color and coverage. Requires a recent Quest LoD bake. Compare image stability and GPU time at your target budget.")]
        public bool questPrioritizeLocalDetail;
        [Tooltip("Keep similar live LoD choices across head turns and taper priority near the edge. This may delay refinement of new detail.")]
        public bool questStabilizeLod;
        [Tooltip("Blend complete central proxy upgrades for three frames. For live prepared scans with stabilized LoD, precise sort, dense proxies, trimmed edges, a positive splat limit and Skip Pixel Estimate. Keep Pixel Budget at zero.")]
        public bool questBlendLod;
        [Tooltip("With Blend Central LoD, try one upgrade within 30 degrees when no transition is selected. Experimental. Compare GPU time and detail stability on device.")]
        public bool questBlendLodFallback;
        [Tooltip("Experimental. With Blend Central LoD and Refine Room Sort, also blend upgrades to originals. Uses up to 1024 spare entries within the limit. Single live scan with matching shaders only. Replaces Allow One Wider Blend when active.")]
        public bool questBlendOriginals;
        [Tooltip("Increase coverage around the centers of opaque LoD proxies. Can reduce holes on dense surfaces but thicken thin features and increase GPU time.")]
        public bool questDenseProxies;

        private QuestSplatRenderer questRenderer;
        internal QuestSceneLibrary Library { get; set; }
        private QuestSplatRenderer ActiveRenderer => Library?.Current ?? questRenderer;
        private bool UseLibrary => Library != null && Library.HasContent;
        private QuestLodAsset loadedLod, blockedLod;
#if UNITY_EDITOR
        private Hash128 preparingSourceHash, preparingLodHash;

        // An in-place Play Mode reimport can keep both the reference and the
        // splat count. Restart before mixing slices from different revisions.
        private static Hash128 ImportHash(Object asset)
        {
            string path = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            return string.IsNullOrEmpty(path) ? default : AssetDatabase.GetAssetDependencyHash(path);
        }
#endif
        private MeshRenderer meshRenderer;
        private bool questFailed;
        private Shader incompatibleQuestShader;
        // The TextAsset owns the binary payload. Reopen its slices only for
        // synchronous work on the main thread, never inside a sorting task.
        private int binaryCount;
        public bool QuestInitializing => (Library != null && Library.IsLoading) ||
            (questRenderer != null && !questRenderer.Ready);
        public bool QuestRendererActive => ActiveRenderer != null && ActiveRenderer.Ready;
        // Read after LateUpdate. A retained order may be available even when no draw was queued.
        public QuestSubmission QuestLastSubmission => ActiveRenderer?.LastSubmission ?? default;
        /// <summary>Isolated scan raster queued for the camera, or zero when camera depth is required.</summary>
        public Vector2Int QuestFocusedScanSize => ActiveRenderer?.FocusedScanSize ?? default;

        /// <summary>
        /// Per-renderer game color for the packed Quest path. Set before Update.
        /// Persists across scene loads. Clear with default to restore the scan.
        /// </summary>
        public QuestSplatColor QuestColor { get; set; }
        /// <summary>Local deformation on the packed base scan. Set before Update.</summary>
        public QuestLocalPulse QuestPulse { get; set; }
        /// <summary>A recent visible draw has a conservative selection for this pulse.</summary>
        public bool QuestPulseReady
        {
            get
            {
                if (!QuestPulse.Armed || !meshRenderer || !meshRenderer.enabled || meshRenderer.forceRenderingOff)
                    return false;
                var active = ActiveRenderer;
                // Early game code sees the preceding frame. Late readers can
                // already see the current submission, including a portal pair.
                var pulse = SignalSource ? SignalSource.CurrentPulse : QuestPulse;
                var second = SignalSource ? SignalSource.CurrentSecondPulse : default;
                return active != null && active.SubmittedPulse(pulse, second) &&
                    unchecked((uint)(Time.frameCount - active.LastSubmission.Frame)) <= 1u;
            }
        }
        internal SplatAudioResponse SignalSource { get; set; }
        internal bool PortalQueued(Camera left, Camera right) => ActiveRenderer?.PortalQueued(left, right) == true;
        public int QuestSubmittedCount => ActiveRenderer != null && meshRenderer != null &&
            meshRenderer.enabled && !meshRenderer.forceRenderingOff ? ActiveRenderer.SubmittedCount : 0;
        public float QuestSelectionMs => ActiveRenderer?.SelectionMs ?? 0;
        public float QuestOrderAgeMs => ActiveRenderer?.OrderAgeMs ?? 0;
        public bool QuestLodActive => QuestRendererActive && ActiveRenderer.LodActive;
        public int QuestProxyCount => ActiveRenderer?.ProxyCount ?? 0;
        public int QuestBlendingGroups => ActiveRenderer?.BlendingGroups ?? 0;
        public int QuestAdditionalProxies => ActiveRenderer?.AdditionalProxies ?? 0;
        public bool QuestUsesExactDistance => ActiveRenderer?.UsingExactDistance ?? false;
        public int QuestFilledVisibleCount => ActiveRenderer?.FilledVisibleCount ?? 0;
        public int QuestExactScratchBytes => ActiveRenderer?.ExactScratchBytes ?? 0;
        // A prepared view reports the baker's stereo reference estimate. It is
        // independent of the current render scale, gaze and screen resolution.
        public bool QuestUsesPreparedDetail => ActiveRenderer?.UsingDetailView ?? false;
        public bool QuestUsesTemporaryCoverage => ActiveRenderer?.TemporaryCoverage ?? false;
        public bool QuestPixelEstimateSkipped => ActiveRenderer?.PixelEstimateSkipped ?? false;
        public float QuestEstimatedPixels => ActiveRenderer?.EstimatedPixels ?? 0;
        public bool QuestOverBudget => ActiveRenderer?.OverBudget ?? false;
        public float QuestAppGpuMs => ActiveRenderer?.LastAppGpuMs ?? 0;
        public float QuestDisplayHz => ActiveRenderer?.RefreshHz ?? 0;
        public float QuestBudgetScale => ActiveRenderer?.BudgetScale ?? 1f;
        public int QuestAppliedSplatBudget => ActiveRenderer?.AppliedSplatBudget ?? 0;
        public float QuestAppliedPixelBudget => ActiveRenderer?.AppliedPixelBudget ?? 0;

        [HideInInspector]
        public Material material;
        private Mesh mesh;

        private Vector3[] positions;
        private Vector3[] colors;
        private float[] opacities;
        private Vector3[] covariances0_3;  
        private Vector3[] covariances3_6;  

        private float lastSortTime = 0f;



        private TextAsset lastCsvFile;

        private bool enableEditorRendering = true;


        private System.Threading.Tasks.Task<(int index, float dist)[]> sortingTask;
        private System.Threading.Tasks.Task<(Vector3[] vertices, Vector3[] centerPositions, Vector3[] vertexColors, 
            Vector4[] vertexOpacities, Vector3[] vertexCov0_3, Vector3[] vertexCov3_6, int[] indices)> meshArraysTask;
        [System.NonSerialized] private bool isSorting = false;
        [System.NonSerialized] private bool isCreatingMeshArrays = false;
        private Vector3[] sortedPositions;

        [SerializeField] private bool enableCropping = false;
        [SerializeField] private Vector3 cropBoundsMin = new Vector3(-5f, -5f, -5f);
        [SerializeField] private Vector3 cropBoundsMax = new Vector3(5f, 5f, 5f);
        [SerializeField] private Vector3 cropBoundsRotation = Vector3.zero;
        [SerializeField] private bool showCropBounds = true;
        private Color cropBoundsGizmoColor = Color.yellow;
        private float cropBoundsGizmoThickness = 1.0f;
    
        public bool EnableCropping => enableCropping;

        private bool lastEnableCropping;
        private Vector3 lastCropBoundsMin;
        private Vector3 lastCropBoundsMax;
        private Vector3 lastCropBoundsRotation;

        private const double updateInterval = 1.0;
            private Vector3 lastCamPosition;
        private Quaternion lastCamRotation;

    #if UNITY_EDITOR
        void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
        }
    #endif

        void OnDisable()
        {
    #if UNITY_EDITOR
            SceneView.duringSceneGui -= OnSceneGUI;
    #endif
            QuestColor = default;
            QuestPulse = default;
            Library?.Suspend();
            ReleaseQuestRenderer();
        }

    #if UNITY_EDITOR
        void OnSceneGUI(SceneView sceneView)
        {
            if (Application.IsPlaying(gameObject) && (useQuestRenderer || UseLibrary)) return;
            Camera cam = sceneView.camera;

            if (cam.transform.position != lastCamPosition || cam.transform.rotation != lastCamRotation)
            {
                lastCamPosition = cam.transform.position;
                lastCamRotation = cam.transform.rotation;

                            if (!EditorApplication.isPlaying && SceneView.lastActiveSceneView != null && SceneView.lastActiveSceneView.camera != null)
                {
                    Camera editorCamera = SceneView.lastActiveSceneView.camera;
                    editorCameraPosition = editorCamera.transform.position;
                    editorCameraRotation = editorCamera.transform.rotation;
                    editorCameraProjectionMatrix = editorCamera.projectionMatrix;
                    UpdateMesh();
                }
                else
                {
                    if (EditorApplication.isPlaying)
                    {
                        if (Camera.main != null)
                        {
                            editorCameraPosition = Camera.main.transform.position;
                            editorCameraRotation = Camera.main.transform.rotation;
                            editorCameraProjectionMatrix = Camera.main.projectionMatrix;
                        }
                    }
                    else if (SceneView.lastActiveSceneView?.camera != null)
                    {
                        Camera editorCamera = SceneView.lastActiveSceneView.camera;
                        editorCameraPosition = editorCamera.transform.position;
                        editorCameraRotation = editorCamera.transform.rotation;
                        editorCameraProjectionMatrix = editorCamera.projectionMatrix;
                    }
                    UpdateMesh();
                }
            }
        }
    #endif
        public void Start()
        {
            mesh = new Mesh();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
            mesh.MarkDynamic();
            GetComponent<MeshFilter>().mesh = mesh;


            meshRenderer = GetComponent<MeshRenderer>();

            if (Library == null) meshRenderer.forceRenderingOff = false;
            meshRenderer.allowOcclusionWhenDynamic = false;
            meshRenderer.bounds = new Bounds(Vector3.zero, Vector3.one * 10000f);
            LoadFromCSV();
            lastCsvFile = splatFilePath;
        }
    
        public void LoadFromCSV()
        {
            ReleaseQuestRenderer();
            questFailed = false;
            blockedLod = null;
            incompatibleQuestShader = null;
            binaryCount = 0;
            ClearMeshData();
            if (splatFilePath == null)
            {
                if (mesh != null) mesh.Clear();
                if (!TryGetComponent<QuestSceneLibrary>(out _))
                    Debug.LogError("Assign a SplatXR CSV or binary asset in the inspector.");
                return;
            }

            if (useQuestRenderer && Application.IsPlaying(gameObject) &&
                QuestSplatBinary.TryOpen(splatFilePath, out var view))
            {
                binaryCount = view.Count;
                lastSortTime = float.NegativeInfinity;
                return;
            }
            LoadMeshData();
        }

        private void DiscardMeshJobs()
        {
            // Legacy workers finish against their own snapshots. Ignore their
            // stale results and release large completed mesh and sorting arrays.
            sortingTask = null;
            meshArraysTask = null;
            isSorting = isCreatingMeshArrays = false;
            sortedPositions = null;
            lastSortTime = float.NegativeInfinity;
        }

        private void ClearMeshData()
        {
            DiscardMeshJobs();
            positions = colors = covariances0_3 = covariances3_6 = null;
            opacities = null;
        }

        private void LoadMeshData()
        {
            if (!SplatCsvLoader.Load(splatFilePath, out positions, out colors, out opacities,
                out covariances0_3, out covariances3_6) || positions.Length == 0)
            {
                binaryCount = 0;
                if (mesh != null) mesh.Clear();
                return;
            }

            this.lastSortTime = -sortingRate;
        }

        private Vector3 editorCameraPosition;
        private Quaternion editorCameraRotation;
        private Matrix4x4 editorCameraProjectionMatrix;
        double  lastPrintTime;
        float lastPrintTime2;

        private void ReleaseQuestRenderer()
        {
            if (questRenderer == null) return;
            questRenderer.Dispose();
            questRenderer = null;
            loadedLod = null;
            loadedLeft = loadedRight = null;
            lastSortTime = float.NegativeInfinity;
        }

        private string QuestFallbackMessage => BufferedOnly ? "Mesh fallback disabled." : "Using mesh renderer.";

        internal void PackageReady()
        {
            ReleaseQuestRenderer();
            ClearMeshData();
            binaryCount = 0;
            lastCsvFile = null; // Reopen the inspector asset if the library is disabled.
            if (mesh != null && mesh.vertexCount != 0) mesh.Clear();
        }

        private bool TryRenderQuest()
        {
            bool library = UseLibrary;
            if (!useQuestRenderer && !library)
            {
                questFailed = false;
                blockedLod = null;
                incompatibleQuestShader = null;
                return false;
            }
            if (!Application.IsPlaying(gameObject) || meshRenderer == null) return false;
            // Do not let an invalid inspector asset block an independent prepared scene.
            bool canUseAsset = useQuestRenderer && !questFailed && LoadedSplatCount != 0 &&
                !(BufferedOnly && blockedLod != null && blockedLod == questLod);
            if (!canUseAsset && !library) return false;

            var camera = Camera.main;
            if (camera == null) return false;
            Camera left = null, right = null;
            int mask = 1 << gameObject.layer;
            if (questUsePortalPair)
            {
                if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null ||
                    (camera.cullingMask & mask) != 0 || questPortalLeft == null || questPortalRight == null ||
                    questPortalLeft.PortalMaterial != questPortalRight.PortalMaterial ||
                    !questPortalLeft.TryGetBufferedEye(camera, Camera.StereoscopicEye.Left, mask, out left) ||
                    !questPortalRight.TryGetBufferedEye(camera, Camera.StereoscopicEye.Right, mask, out right) ||
                    (questPortalCommands && (left.cullingMask != mask || right.cullingMask != mask)) ||
                    left == right || left.targetTexture == right.targetTexture ||
                    left.targetTexture.width != right.targetTexture.width ||
                    left.targetTexture.height != right.targetTexture.height)
                    return false;
            }
            else if ((camera.cullingMask & mask) == 0) return false;

            try
            {
                var source = meshRenderer.sharedMaterial;
                var shader = source != null ? source.shader : null;
                if (library && Library.Draw(camera, source, left, right)) return true;
                if (!canUseAsset || shader == null || shader == incompatibleQuestShader) return false;
                blockedLod = null;

                if (questRenderer != null && (questRenderer.Packed != questPacked || loadedLod != questLod ||
                    !ReferenceEquals(left, loadedLeft) || !ReferenceEquals(right, loadedRight) ||
                    (BufferedOnly && questLod != null && !questRenderer.LodActive)))
                    ReleaseQuestRenderer();
                if (questRenderer == null || questRenderer.SplatShader != shader)
                {
                    // An unsupported effect is temporary. Only cache that shader,
                    // so switching back can resume the buffered path immediately.
                    if (!QuestSplatRenderer.SupportsShader(shader))
                    {
                        incompatibleQuestShader = shader;
                        Debug.LogWarning($"Quest renderer does not support {shader.name}. {QuestFallbackMessage}", this);
                        return false;
                    }
                    incompatibleQuestShader = null;
                    if (questRenderer != null) questRenderer.SplatShader = shader;
                }
                if (questRenderer == null)
                {
                    if (!QuestSplatRenderer.IsSupported)
                        throw new System.NotSupportedException("Requires GPU instancing and vertex buffers.");

                    loadedLod = questLod;
                    loadedLeft = left;
                    loadedRight = right;
                    var tree = questLod != null ? questLod.Read(splatFilePath, LoadedSplatCount) : null;
                    if (questLod != null && tree == null)
                    {
                        if (BufferedOnly)
                        {
                            blockedLod = questLod;
                            Debug.LogWarning("Quest LoD is stale or incompatible. Rebuild it from this splat asset. Mesh fallback disabled.", this);
                            return false;
                        }
                        Debug.LogWarning("Quest LoD is stale or incompatible. Rebuild it from this splat asset. Using full detail.", this);
                    }
                    // Quest can be enabled after the legacy path loaded a binary asset.
                    if (binaryCount == 0 && questInitializationBudgetMs > 0 &&
                        QuestSplatBinary.TryOpen(splatFilePath, out var direct) && direct.Count == LoadedSplatCount)
                        binaryCount = direct.Count;
#if UNITY_EDITOR
                    if (binaryCount > 0 && questInitializationBudgetMs > 0)
                    {
                        preparingSourceHash = ImportHash(splatFilePath);
                        preparingLodHash = ImportHash(questLod);
                    }
#endif
                    questRenderer = new QuestSplatRenderer(source, LoadedSplatCount, questPacked, tree);
                    if (binaryCount > 0) ClearMeshData();
                    // Do not wait for a transient fallback to allocate and upload
                    // a full mesh. Workers hold independent snapshots of their inputs.
                    DiscardMeshJobs();
                    mesh.Clear();
                }
                if (!questRenderer.Ready)
                {
                    QuestSplatBinary.View view = default;
                    if (binaryCount > 0 && (!QuestSplatBinary.TryOpen(splatFilePath, out view) ||
                        view.Count != binaryCount))
                        throw new System.InvalidOperationException("The binary splat asset changed. Reload the renderer.");
                    // Keep the buffered path while work remains. No partial draw or mesh fallback.
                    if (!questRenderer.Prepare(view, positions, colors, opacities, covariances0_3,
                        covariances3_6, binaryCount > 0 ? questInitializationBudgetMs : 0f))
                        return true;
                }
                DrawQuest(questRenderer, camera, source, left, right);
                return true;
            }
            catch (System.Exception exception)
            {
                questFailed = true;
                Debug.LogWarning($"Quest renderer unavailable. {QuestFallbackMessage} {exception.Message}", this);
                return false;
            }
        }

        internal void DrawQuest(QuestSplatRenderer target, Camera camera, Material source, Camera left, Camera right,
            bool prepareHidden = false)
        {
            target.ConfigureLiveQuality(questFillVisible && !questUsePortalPair, questExactDistance && !questUsePortalPair);
            bool submit = meshRenderer.enabled && !meshRenderer.forceRenderingOff;
            if (!submit && !prepareHidden) return;
            // A grab or a tracked target can move between the signal update
            // and this draw. Resolve both coordinate systems together.
            if (SignalSource) SignalSource.BindToPose();
            target.Render(camera, source, transform, Mathf.Max(0, questSortInterval),
                Mathf.Max(0, questFrustumPadding), enableCropping, cropBoundsMin, cropBoundsMax, cropBoundsRotation,
                Mathf.Max(0, questSplatBudget), Mathf.Max(0, questPixelBudget) * 1000000f, questTurnMode,
                questTrimEdges, questBackdropStart, questPeripheralPriority, questDenseProxies, questPreciseRoomSort, left, right,
                questPrioritizeLocalDetail, submit,
                questAdaptiveBudget && target.LodActive ? QuestDisplayTiming.LastFrame() : default,
                questSkipPixelEstimate, questFilterThinSplats, questStabilizeLod, questFilterReferenceHeight,
                questCorrectSplatShape, questScanComposite, questPortalCommands, questMatchViewFilter, QuestColor, QuestPulse,
                questIsolatedScanSide, SignalSource ? SignalSource.CurrentSecondPulse : default, questBlendLod,
                SignalSource ? SignalSource.CurrentPulseRegion : default, questBlendLodFallback, questRefineRoomSort,
                questBlendOriginals);
        }

        private void Update()
        {
            deferPortal = (useQuestRenderer || UseLibrary) && questUsePortalPair && Application.IsPlaying(gameObject);
            if (!deferPortal) RenderFrame();
        }

        private void LateUpdate()
        {
            if (!deferPortal) return;
            deferPortal = false;
            RenderFrame();
        }

        private void RenderFrame()
        {
            bool csvFileChanged = splatFilePath != lastCsvFile;
#if UNITY_EDITOR
            if (questRenderer != null && !questRenderer.Ready && (preparingSourceHash != ImportHash(splatFilePath) ||
                preparingLodHash != ImportHash(questLod))) csvFileChanged = true;
#endif
            if (csvFileChanged && Library?.Current == null)
            {
                LoadFromCSV();
                lastCsvFile = splatFilePath;
            }
            if (TryRenderQuest() || Library?.Current != null) return;
            ReleaseQuestRenderer();
            if (useQuestRenderer && BufferedOnly && Application.IsPlaying(gameObject))
            {
                // A failed draw must not expand a multi-million binary into four
                // vertices per splat. Retire any mesh jobs from a prior mode.
                DiscardMeshJobs();
                if (mesh != null && mesh.vertexCount != 0) mesh.Clear();
                return;
            }
            if (binaryCount > 0 && positions == null) LoadMeshData();

           #if UNITY_EDITOR
            double time = UnityEditor.EditorApplication.timeSinceStartup;
            if (Mathf.FloorToInt((float)time) != Mathf.FloorToInt((float)lastPrintTime))
            {
                lastPrintTime = time;
            }
    #endif
            transform.position += Vector3.zero;

    #if !UNITY_EDITOR
            if (Camera.main != null)
            {
                editorCameraPosition = Camera.main.transform.position;
                editorCameraRotation = Camera.main.transform.rotation;
                editorCameraProjectionMatrix = Camera.main.projectionMatrix;
            }
    #else
            if (EditorApplication.isPlaying)
            {
                if (Camera.main != null)
                {
                    editorCameraPosition = Camera.main.transform.position;
                    editorCameraRotation = Camera.main.transform.rotation;
                    editorCameraProjectionMatrix = Camera.main.projectionMatrix;
                }
            }
    #endif

            bool cropBoundsChanged = enableCropping != lastEnableCropping ||
                                    cropBoundsMin != lastCropBoundsMin ||
                                    cropBoundsMax != lastCropBoundsMax ||
                                    cropBoundsRotation != lastCropBoundsRotation;
        
            if (csvFileChanged)
            {
                if (!isSorting && !isCreatingMeshArrays)
                {
    #if UNITY_EDITOR
                    if (!EditorApplication.isPlaying && !enableEditorRendering)
                    {
                        return;
                    }
    #endif
                    UpdateMesh();
                    lastSortTime = Time.time;
                }
            }
        
            if (cropBoundsChanged)
            {
                lastEnableCropping = enableCropping;
                lastCropBoundsMin = cropBoundsMin;
                lastCropBoundsMax = cropBoundsMax;
                lastCropBoundsRotation = cropBoundsRotation;
            
                if (!isSorting && !isCreatingMeshArrays)
                {
    #if UNITY_EDITOR
                    if (!EditorApplication.isPlaying && !enableEditorRendering)
                    {
                        return;
                    }
    #endif
                    UpdateMesh();
                    lastSortTime = Time.time;
                }
            }

            if (Time.time - lastSortTime >= sortingRate && !isSorting && !isCreatingMeshArrays)
            {
    #if UNITY_EDITOR
                if (!EditorApplication.isPlaying && !enableEditorRendering)
                {
                    return;
                }
    #endif
                UpdateMesh();
                lastSortTime = Time.time;
            }
            else if ((isSorting && sortingTask?.IsCompleted == true) ||
                     (isCreatingMeshArrays && meshArraysTask?.IsCompleted == true))
            {
    #if UNITY_EDITOR
                if (!EditorApplication.isPlaying && !enableEditorRendering)
                {
                    return;
                }
    #endif
                UpdateMesh();
            }
    #if UNITY_EDITOR
    #endif

    #if !UNITY_EDITOR
            if (Camera.main != null)
            {
                editorCameraPosition = Camera.main.transform.position;
                editorCameraRotation = Quaternion.identity;
                editorCameraProjectionMatrix = Camera.main.projectionMatrix;
            }
    #endif
        }
    
    
    #if UNITY_EDITOR
         private static void UpdateSceneCamera()
        {
            if (SceneView.lastActiveSceneView != null)
            {
                Camera sceneCam = SceneView.lastActiveSceneView.camera;
            }
        }
    #endif
    
        private void UpdateMesh()
        {
            if (positions == null) return;

    #if UNITY_EDITOR
            if (!EditorApplication.isPlaying && !enableEditorRendering)
            {
                if (mesh != null)
                {
                    mesh.Clear();
                }
                return;
            }
    #endif

            var cameraPos = GetCurrentCameraPosition();
            var worldMatrix = transform.localToWorldMatrix;
        
            var currentPositions = positions;
            var currentColors = colors;
            var currentOpacities = opacities;
            var currentCovariances0_3 = covariances0_3;
            var currentCovariances3_6 = covariances3_6;
        
            var currentEnableCropping = enableCropping;
            var currentCropBoundsMin = cropBoundsMin;
            var currentCropBoundsMax = cropBoundsMax;
            var currentCropBoundsRotation = cropBoundsRotation;
        
            if (!isSorting && !isCreatingMeshArrays)
            {
                isSorting = true;
                sortedPositions = currentPositions;
                sortingTask = System.Threading.Tasks.Task.Run(() =>
                {
                    var sortingArray = new (int index, float dist)[currentPositions.Length];

                    for (int i = 0; i < currentPositions.Length; i++)
                    {
                        Vector3 flippedPos = currentPositions[i];
                        flippedPos.x = -flippedPos.x;
                        Vector3 worldPos = worldMatrix.MultiplyPoint3x4(flippedPos);
                        float distSqr = (worldPos - cameraPos).sqrMagnitude;
                        sortingArray[i] = (i, distSqr);
                    }

                    System.Array.Sort(sortingArray, (a, b) => b.dist.CompareTo(a.dist));
                    return sortingArray;
                });
                return;
            }

            if (isSorting && sortingTask?.IsCompleted == true && !isCreatingMeshArrays)
            {
                isSorting = false;
                if (LogIfFailed(sortingTask, "sorting")) return;

                if (sortedPositions != currentPositions)
                {
                    lastSortTime = float.NegativeInfinity;
                    return;
                }

                var sortingArray = sortingTask.Result;
                isCreatingMeshArrays = true;

                meshArraysTask = System.Threading.Tasks.Task.Run(() => CreateMeshArrays(sortingArray, currentPositions, currentColors, currentOpacities, currentCovariances0_3, currentCovariances3_6, currentEnableCropping, currentCropBoundsMin, currentCropBoundsMax, currentCropBoundsRotation));
                return;
            }

            if (isCreatingMeshArrays && meshArraysTask?.IsCompleted == true)
            {
                isCreatingMeshArrays = false;
                if (LogIfFailed(meshArraysTask, "mesh building")) return;

                if (sortedPositions != currentPositions)
                {
                    lastSortTime = float.NegativeInfinity;
                    return;
                }
                // Mesh APIs must run on the main thread, including on Android.
                var meshArrays = meshArraysTask.Result;
                mesh.Clear();
                mesh.vertices = meshArrays.vertices;
                mesh.SetUVs(1, meshArrays.centerPositions);
                mesh.SetUVs(2, meshArrays.vertexColors);
                mesh.SetUVs(3, meshArrays.vertexOpacities);
                mesh.SetUVs(5, meshArrays.vertexCov0_3);
                mesh.SetUVs(6, meshArrays.vertexCov3_6);
                mesh.SetIndices(meshArrays.indices, MeshTopology.Triangles, 0);
                mesh.RecalculateBounds();
            }
        }

        private bool LogIfFailed(System.Threading.Tasks.Task task, string stage)
        {
            if (!task.IsFaulted && !task.IsCanceled) return false;
            Debug.LogError($"[SplatXR] Splat {stage} failed on {name}: {task.Exception?.GetBaseException()}", this);
            return true;
        }

        private bool IsPositionWithinCropBounds(Vector3 position)
        {
            return IsPositionWithinCropBounds(position, enableCropping, cropBoundsMin, cropBoundsMax, cropBoundsRotation);
        }
    
        private bool IsPositionWithinCropBounds(Vector3 position, bool enableCroppingParam, Vector3 cropBoundsMinParam, Vector3 cropBoundsMaxParam, Vector3 cropBoundsRotationParam)
        {
            if (!enableCroppingParam) return true;
        
            Vector3 cropCenter = (cropBoundsMinParam + cropBoundsMaxParam) * 0.5f;
            Vector3 cropSize = cropBoundsMaxParam - cropBoundsMinParam;
        
            Vector3 localPosition = position - cropCenter;
        
            if (cropBoundsRotationParam != Vector3.zero)
            {
                Quaternion inverseRotation = Quaternion.Inverse(Quaternion.Euler(cropBoundsRotationParam));
                localPosition = inverseRotation * localPosition;
            }
        
            return Mathf.Abs(localPosition.x) <= cropSize.x * 0.5f &&
                   Mathf.Abs(localPosition.y) <= cropSize.y * 0.5f &&
                   Mathf.Abs(localPosition.z) <= cropSize.z * 0.5f;
        }

        private (Vector3[] vertices, Vector3[] centerPositions, Vector3[] vertexColors, 
                 Vector4[] vertexOpacities, Vector3[] vertexCov0_3, Vector3[] vertexCov3_6, 
                 int[] indices) 
            CreateMeshArrays((int index, float dist)[] sortingArray, Vector3[] positionsArray, Vector3[] colorsArray, 
                            float[] opacitiesArray, Vector3[] covariances0_3Array, Vector3[] covariances3_6Array,
                            bool enableCroppingParam, Vector3 cropBoundsMinParam, Vector3 cropBoundsMaxParam, Vector3 cropBoundsRotationParam)
        {
            int validSplatCount = 0;
            for (int i = 0; i < sortingArray.Length; i++)
            {
                Vector3 splatPosition = positionsArray[sortingArray[i].index];
                splatPosition.x = -splatPosition.x;
                if (IsPositionWithinCropBounds(splatPosition, enableCroppingParam, cropBoundsMinParam, cropBoundsMaxParam, cropBoundsRotationParam))
                {
                    validSplatCount++;
                }
            }

            int vertexCount = validSplatCount * 4;
            Vector3[] vertices = new Vector3[vertexCount];
            Vector3[] centerPositions = new Vector3[vertexCount];
            Vector3[] vertexColors = new Vector3[vertexCount];
            Vector4[] vertexOpacities = new Vector4[vertexCount];
            Vector3[] vertexCov0_3 = new Vector3[vertexCount];
            Vector3[] vertexCov3_6 = new Vector3[vertexCount];

            int validIndex = 0;
            for (int i = 0; i < sortingArray.Length; i++)
            {
                Vector3 splatPosition = positionsArray[sortingArray[i].index];
                splatPosition.x = -splatPosition.x;
                if (!IsPositionWithinCropBounds(splatPosition, enableCroppingParam, cropBoundsMinParam, cropBoundsMaxParam, cropBoundsRotationParam))
                    continue;

                int baseIndex = validIndex * 4;
            
                vertices[baseIndex + 0] = new Vector3(-1, -1, 0);
                vertices[baseIndex + 1] = new Vector3( 1, -1, 0);
                vertices[baseIndex + 2] = new Vector3(-1,  1, 0);
                vertices[baseIndex + 3] = new Vector3( 1,  1, 0);

                Vector3 flippedPosition = positionsArray[sortingArray[i].index];
                flippedPosition.x = -flippedPosition.x;
            
                Vector3 flippedCov0_3 = covariances0_3Array[sortingArray[i].index];
                Vector3 flippedCov3_6 = covariances3_6Array[sortingArray[i].index];
                flippedCov0_3.y = -flippedCov0_3.y;
                flippedCov0_3.z = -flippedCov0_3.z;
            
                for (int j = 0; j < 4; j++)
                {
                    centerPositions[baseIndex + j] = flippedPosition;
                    vertexColors[baseIndex + j] = colorsArray[sortingArray[i].index];
                    vertexOpacities[baseIndex + j] = new Vector4(opacitiesArray[sortingArray[i].index], 0, 0, 0);
                    vertexCov0_3[baseIndex + j] = flippedCov0_3;
                    vertexCov3_6[baseIndex + j] = flippedCov3_6;
                }
                validIndex++;
            }

            int[] indices = new int[validSplatCount * 6];
            for (int i = 0; i < validSplatCount; i++)
            {
                int baseIndex = i * 6;
                int baseVertex = i * 4;
            
                indices[baseIndex + 0] = baseVertex + 0;
                indices[baseIndex + 1] = baseVertex + 2;
                indices[baseIndex + 2] = baseVertex + 1;
            
                indices[baseIndex + 3] = baseVertex + 2;
                indices[baseIndex + 4] = baseVertex + 3;
                indices[baseIndex + 5] = baseVertex + 1;
            }

            return (vertices, centerPositions, vertexColors, vertexOpacities, vertexCov0_3, vertexCov3_6, indices);
        }

        private void OnDestroy()
        {
            ReleaseQuestRenderer();
            if ((isSorting && sortingTask != null) || (isCreatingMeshArrays && meshArraysTask != null))
            {
                try
                {
                    sortingTask?.Wait();
                    meshArraysTask?.Wait();
                }
                catch (System.Exception e)
                {
                    Debug.LogError($"Error waiting for background tasks to complete: {e}");
                }
            }
        
    #if UNITY_EDITOR
            if (!UnityEditor.EditorApplication.isPlaying)
            {
                if (mesh != null) DestroyImmediate(mesh);
            }
            else
            {
                if (mesh != null) Destroy(mesh);
            }
    #else
            if (mesh != null) Destroy(mesh);
    #endif
        }

        private void OnDrawGizmos()
        {
            if (enableCropping && showCropBounds)
            {
                Gizmos.color = cropBoundsGizmoColor;
            
                Vector3 thicknessOffset = Vector3.one * (cropBoundsGizmoThickness - 1.0f) * 0.001f;
            
                Vector3 center = transform.TransformPoint((cropBoundsMin + cropBoundsMax) * 0.5f);
                Vector3 size = Vector3.Scale(cropBoundsMax - cropBoundsMin, transform.lossyScale);
            
                Matrix4x4 oldMatrix = Gizmos.matrix;
            
                Vector3 localCenter = (cropBoundsMin + cropBoundsMax) * 0.5f;
                Matrix4x4 trs = Matrix4x4.TRS(
                    transform.TransformPoint(localCenter), 
                    transform.rotation * Quaternion.Euler(cropBoundsRotation), 
                    transform.lossyScale
                );
                Gizmos.matrix = trs;
            
                Vector3 localSize = cropBoundsMax - cropBoundsMin;
            
                int thicknessSteps = Mathf.Max(1, Mathf.RoundToInt(cropBoundsGizmoThickness));
                for (int i = 0; i < thicknessSteps; i++)
                {
                    float offset = (i - (thicknessSteps - 1) * 0.5f) * 0.001f;
                    Vector3 sizeWithOffset = localSize + Vector3.one * offset;
                    Gizmos.DrawWireCube(Vector3.zero, sizeWithOffset);
                }
            
                Gizmos.matrix = oldMatrix;
            }
        }

        public void SetCropBounds(Vector3 min, Vector3 max)
        {
            cropBoundsMin = min;
            cropBoundsMax = max;
        }
    
        public void SetCropBounds(Vector3 min, Vector3 max, Vector3 rotation)
        {
            cropBoundsMin = min;
            cropBoundsMax = max;
            cropBoundsRotation = rotation;
        }
    
        public void GetCropBounds(out Vector3 min, out Vector3 max)
        {
            min = cropBoundsMin;
            max = cropBoundsMax;
        }
    
        public void GetCropBounds(out Vector3 min, out Vector3 max, out Vector3 rotation)
        {
            min = cropBoundsMin;
            max = cropBoundsMax;
            rotation = cropBoundsRotation;
        }
    
        public void SetCropBoundsRotation(Vector3 rotation)
        {
            cropBoundsRotation = rotation;
        }
    
        public void SetCroppingEnabled(bool enabled)
        {
            enableCropping = enabled;
        }
    
        public int LoadedSplatCount => Library?.OriginalCount ?? positions?.Length ?? binaryCount;

        public int GetVisibleSplatCount()
        {
            int total = LoadedSplatCount;
            if (!enableCropping || total == 0) return total;
            QuestSplatBinary.View view = default;
            var prepared = Library?.Centers;
            if (prepared == null && positions == null && (!QuestSplatBinary.TryOpen(splatFilePath, out view) ||
                view.Count != total)) return 0;
            int count = 0;
            for (int i = 0; i < total; i++)
            {
                Vector3 pos = prepared != null ? prepared[i] : positions == null ? view.GetPosition(i) : positions[i];
                if (prepared == null) pos.x = -pos.x;
                if (IsPositionWithinCropBounds(pos))
                    count++;
            }
            return count;
        }

        private Vector3 GetCurrentCameraPosition()
        {
    #if UNITY_EDITOR
            if (!EditorApplication.isPlaying && SceneView.lastActiveSceneView?.camera != null)
            {
                return SceneView.lastActiveSceneView.camera.transform.position;
            }
            else if (Camera.main != null)
            {
                return Camera.main.transform.position;
            }
            else
            {
                return editorCameraPosition;
            }
    #else
            return Camera.main != null ? Camera.main.transform.position : Vector3.zero;
    #endif
        }
    }
}
