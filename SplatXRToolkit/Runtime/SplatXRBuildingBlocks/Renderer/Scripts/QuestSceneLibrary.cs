using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Events;

namespace SplatXR
{
    // One component per renderer. The inspector asset can stay visible until the
    // first package has a complete GPU upload and a selection for the current view.
    [DisallowMultipleComponent, RequireComponent(typeof(BaseRendererSplatXR))]
    public sealed class QuestSceneLibrary : MonoBehaviour
    {
        [Tooltip("File name in persistentDataPath/SplatXR. If empty, optionally open the first listed scene.")]
        public string initialFile;
        public bool loadFirstOnEnable = true;
        [Tooltip("On load, also read the optional .sxrv file beside the .sxrq. Prepared static selections are used only inside their recorded views. Reload if the file was not preloaded.")]
        public bool usePreparedDetailViews;
        [Tooltip("Read the optional .sxrv at load time even if Use Prepared Detail Views is off. This lets you start with live LoD and enable prepared views later without reloading. Uses the same extra memory as loading prepared views.")]
        public bool preloadDetailViews;
        [Tooltip("On load, sort one level per prepared pose at the current splat budget. Adds up to 16 MiB of IDs per scene to cover fast turns while the exact order is computed.")]
        public bool preSortDetailTransitions;
        [Tooltip("Reuse the order of the same prepared list for small head shifts, up to 8 mm at meter scale and less than 40 ms since the last sort request. Projection still follows each eye. Check translucent edges while moving.")]
        public bool reuseNearbyDetailOrder;
        public int PreparedDetailViewCount => Current?.DetailViewCount ?? 0;
        public bool UsingPreparedDetailView => Current?.UsingDetailView ?? false;
        public bool UsingTemporaryCoverage => Current?.TemporaryCoverage ?? false;
        public string DetailViewWarning { get; private set; }

        [Tooltip("Use an optional .sxrh companion with directional colors on the packed base shader. Reload if it was not preloaded.")]
        public bool useDirectionalColors;
        [Tooltip("Keep view-dependent colors on packed effect shaders and both portal views when directional colors are enabled.")]
        public bool useDirectionalColorsInEffectsAndPortals;
        [Tooltip("Load the optional directional color table even when starting with static colors.")]
        public bool preloadDirectionalColors;
        public bool HasDirectionalColors => Current?.HasDirectionalColors == true;
        public bool UsingDirectionalColors => Current?.UsingDirectionalColors == true;
        public string DirectionalColorWarning { get; private set; }
        [Tooltip("Optional moving sphere that casts a soft shadow on the packed base scan. A single analytic occluder, independent of Unity shadow maps.")]
        public SphereCollider shadowCaster;
        [Tooltip("World-space direction in which light travels, away from the source.")]
        public Vector3 shadowDirection = Vector3.down;
        [Min(.001f), Tooltip("Maximum shadow length from the sphere center in world units.")]
        public float shadowDistance = 1.5f;
        [Range(0, 1), Tooltip("Fraction of the graded RGB removed inside the shadow. Opacity stays unchanged.")]
        public float shadowStrength = .55f;
        public bool UsingSphereShadow => Current?.UsingSphereShadow == true;

        [Min(.05f), Tooltip("Soft main-thread upload budget per frame. GPU allocation and one 16K record chunk can take longer.")]
        public float uploadBudgetMs = 1f;

        /// <summary>Optional local record ceiling for inserting a hidden scan into
        /// an existing group. Set before loading. Zero disables the extra copy.
        /// A successful insertion, a new order or disposal releases the copy.</summary>
        public int GroupJoinBudget { get; set; }
        [Tooltip("Stream packed records through up to eight 512 KiB blocks into unbound GPU pages. Reduces temporary CPU storage. Decoding can wait for frames. Applies to the next load.")]
        public bool streamPackedData;
        [Tooltip("Called with the new file name once its first selection is ready. Use to switch matching scene content.")]
        public UnityEvent<string> sceneChanged = new UnityEvent<string>();

        public string FolderPath => Path.Combine(Application.persistentDataPath, "SplatXR");
        public IReadOnlyList<string> Files => files;
        public string CurrentFile { get; private set; }
        // Only publish the verified payload ID when the new draw is ready.
        // Consumers can keep the old colliders or backdrop during an upload.
        public string CurrentContentId { get; private set; }
        public string PendingFile { get; private set; }
        public string LastError { get; private set; }
        public bool IsLoading => PendingFile != null;

        private readonly List<string> files = new List<string>();
        private BaseRendererSplatXR owner;
        private string resumeFile;
        private PayloadIds pendingIds, currentIds, resumeIds;

        private sealed class PayloadIds
        {
            public readonly string Scene, Views, Colors, Archive;
            public readonly bool Frame;
            public readonly QuestSceneStart? Home;
            public readonly int Anchor;
            public readonly ushort AlphaCutoff;

            public PayloadIds(string scene, string views, string colors, string archive = null,
                bool frame = false, QuestSceneStart? home = null, int anchor = -1, ushort alphaCutoff = 0)
            {
                Scene = scene;
                Views = views;
                Colors = colors;
                Archive = archive;
                Frame = frame;
                Home = home;
                Anchor = anchor;
                AlphaCutoff = alphaCutoff;
            }

            public bool Valid => QuestScenePackage.ValidId(Scene) &&
                (Views == null || QuestScenePackage.ValidId(Views)) &&
                (Colors == null || QuestScenePackage.ValidId(Colors));
        }

        private bool suspended, resumePending, verifiedRequest;
        private sealed class Loaded
        {
            public QuestScenePackage Scene;
            public QuestSceneStart? Start;
            public QuestDetailViews Views;
            public QuestSplatHarmonics Colors;
            public string ColorWarning;
            public string Warning;
        }

        private Task<Loaded> reader;
        private QuestSplatRenderer.PackedStage packedStage;
        private CancellationTokenSource cancellation;
        private Task retiring;
        private Loaded data;
        private QuestSplatRenderer candidate;
        private QuestSceneStart? nextStart;
        private QuestSceneStart.Samples startSamples;
        private Vector3[] nextCenters;
        private int[] nextIds, sourceIds;
        private string nextContentId, nextWarning, nextColorWarning;

        internal bool HasContent => IsLoading || Current != null;
        internal QuestSplatRenderer Current { get; private set; }

        /// <summary>
        /// Bind a verified subset to this scan, once after scene publication.
        /// The scene owns the resources. The layer starts disabled.
        /// </summary>
        public bool PrepareBrushLayer(Shader shader, QuestBrushSet data) =>
            PrepareBrushLayer(shader, data, false);

        /// <summary>
        /// Set stageWings to retain the selected CPU anchors for a subsequent
        /// BrushLayer.PrepareWings call. Standard brush-only scans retain no copy.
        /// </summary>
        public bool PrepareBrushLayer(Shader shader, QuestBrushSet data, bool stageWings) =>
            !IsLoading && Current != null && data != null && !string.IsNullOrEmpty(CurrentContentId) &&
            string.Equals(CurrentContentId, data.SceneId, StringComparison.OrdinalIgnoreCase) &&
            Current.PrepareBrushLayer(shader, data, stageWings);

        public QuestBrushLayer BrushLayer => Current?.BrushLayer;

        /// <summary>Marks submitted this frame, before GPU visibility tests.</summary>
        public int SubmittedBrushCount => Current?.SubmittedBrushCount ?? 0;

        /// <summary>Visible-limit count for attached cells, sparks or sheets, before clipping. Excludes occluders.</summary>
        public int SubmittedWingCount => Current?.SubmittedWingCount ?? 0;
        internal Vector3[] Centers { get; private set; }
        internal int? OriginalCount => sourceIds?.Length;

        /// <summary>
        /// Enable a secondary painting on a moving scan, using QuestScanProjection.compute.
        /// Prepare once after loading. The scene owns 12 bytes per selected entry,
        /// including LoD fades. Oversized orders keep motion without the secondary
        /// painting. A single paint style needs no preparation. See GamePainting.
        /// </summary>
        public bool PreparePaintLayer(ComputeShader shader, int maxEntries) =>
            !IsLoading && Current != null && Current.PreparePaintLayer(shader, maxEntries);

        /// <summary>
        /// Opt into shared projection for this loaded scene's isolated, focused scan.
        /// Call once after sceneChanged with QuestScanEyes, QuestScanProjection and
        /// QuestScanPrepared. Allocates 64 bytes per entry. Allow room for LoD fades.
        /// Oversized orders and unsupported settings keep the vertex path.
        /// The scene owns the buffer. The caller retains the three assets.
        /// </summary>
        public bool PrepareScanProjection(Shader eyes, ComputeShader projection, Shader projected, int maxEntries) =>
            !IsLoading && Current != null && Current.PrepareScanProjection(eyes, projection, projected, maxEntries);

        /// <summary>
        /// Request shared projection on the next compatible draw. The current recording
        /// and allocation stay intact. See QuestSubmission.PreparedProjection for use.
        /// </summary>
        public bool UseScanProjection
        {
            get => Current?.Projection?.Enabled == true;
            set
            {
                var ready = Current?.Projection;
                if (ready != null) ready.Enabled = value;
            }
        }

        /// <summary>
        /// Request one invisible draw in the next scan pass of this frame.
        /// Call once in early Update after a scene has been published. Off selects
        /// the base program. Shared projection needs PrepareScanProjection and a
        /// compatible isolated view. Neither request changes UseScanProjection.
        /// Supply a secondary painting with a motion program to exercise the
        /// mixed writer after PreparePaintLayer. Use one style from each family.
        /// An active effect, an incompatible draw or a missed frame consumes the
        /// request. True indicates acceptance only. See LastScanWarmup.
        /// </summary>
        public bool RequestScanWarmup(QuestFieldPattern pattern, bool sharedProjection = false,
            QuestFieldPattern painting = QuestFieldPattern.Off) =>
            !IsLoading && Current?.RequestScanWarmup(pattern, sharedProjection, painting) == true;

        /// <summary>
        /// During loading, prepare a pure paint brush or an attached VoxelWave,
        /// Fireworks or Strings surface as well as its scan program. Requires a
        /// prepared brush layer, compatible isolated camera and no active effect.
        /// Request only once per frame. Use fullResolution for a camera-sized
        /// surface, never for a brush. Check LastScanWarmup.Layer and
        /// HasAttachedWarmup on this camera after rendering. Neither proves presentation.
        /// </summary>
        public bool RequestLayerWarmup(QuestFieldPattern pattern, bool sharedProjection = false,
            bool fullResolution = false) => !IsLoading &&
            Current?.RequestLayerWarmup(pattern, sharedProjection, fullResolution) == true;

        /// <summary>Separate from the visible QuestSubmission and the optional flight.</summary>
        public QuestScanWarmup LastScanWarmup => Current?.LastScanWarmup ?? default;

        /// <summary>
        /// In the scan camera's post-render callback, verify the current scan or
        /// flight probe is still attached. This enumerates the camera stage.
        /// Use during loading only. It cannot confirm GPU execution or presentation.
        /// </summary>
        public bool HasAttachedWarmup(Camera view) => !IsLoading && Current?.HasAttachedWarmup(view) == true;

        /// <summary>
        /// Optionally build one reusable mesh of flying pieces for the current scan.
        /// Call once after sceneChanged, on the main thread. The entry point is in
        /// original scan units before the material scale. Zero means unavailable.
        /// A replacement scan never inherits the previous mesh.
        /// </summary>
        public int PrepareFieldFragments(Shader shader, Vector3 entry) =>
            PrepareSharedFieldFragments(shader, entry, null);

        /// <summary>
        /// Optionally share flight calculations between the vertices and eyes of a scan pass.
        /// Pass the toolkit's QuestFieldFlights.compute asset. Other render paths and
        /// devices without compute support keep vertex animation. The caller owns both shaders.
        /// </summary>
        public int PrepareSharedFieldFragments(Shader shader, Vector3 entry, ComputeShader flight)
        {
            if (Current == null) return 0;
            var pieces = new QuestFieldFragments(shader, Centers, OriginalCount ?? 0, entry, flight);
            ClearFieldFragments();
            if (pieces.Count != 0) Current.Fragments = pieces;
            return pieces.Count;
        }

        /// <summary>
        /// Request one invisible flight draw while loading, after PrepareSharedFieldFragments.
        /// Call on the main thread before rendering. The request expires this frame and a
        /// live field takes precedence. True means accepted, not executed. Check the
        /// submission's FlightWarmup flag for the queued scan. This can add GPU work.
        /// </summary>
        public bool RequestFieldWarmup() =>
            !IsLoading && Current?.Fragments?.RequestWarmup() == true;

        /// <summary>
        /// Return to the pure splat field on the next submission. A queued scan or
        /// portal pair can finish its current frame with the previous geometry.
        /// </summary>
        public void ClearFieldFragments()
        {
            if (Current == null) return;
            var previous = Current.Fragments;
            Current.Fragments = null;
            previous?.Dispose();
        }

        /// <summary>
        /// Find the prepared original closest to the aim direction, breaking ties by distance.
        /// Use loaded scan coordinates (already X-reflected) before material scale for the ray and result.
        /// The angular radius is in [0, 90) degrees. Returns false during a load or without
        /// prepared fragments. This sparse effect control does not test occlusion or physics.
        /// </summary>
        public bool TryFindFieldAnchor(Ray aim, float minRange, float maxRange, float halfAngleDegrees,
            out Vector3 anchor, out int sourceIndex) =>
            TryFindFieldAnchor(aim, minRange, maxRange, halfAngleDegrees, null, out anchor, out sourceIndex);

        /// <summary>
        /// Optionally filter candidate points before choosing the closest direction.
        /// The predicate receives scan-local positions. It is called synchronously, only
        /// for potential improvements. Cache it across frames and do not modify the scene
        /// while it runs. A null predicate accepts the full cone.
        /// </summary>
        public bool TryFindFieldAnchor(Ray aim, float minRange, float maxRange, float halfAngleDegrees,
            Predicate<Vector3> eligible, out Vector3 anchor, out int sourceIndex)
        {
            anchor = default;
            sourceIndex = -1;
            if (IsLoading || Current?.Fragments == null) return false;
            var fragments = Current.Fragments;
            int slot = fragments.FindAnchor(Centers, aim, minRange, maxRange, halfAngleDegrees, eligible);
            // Game code may have cancelled the active selection inside the filter.
            if (IsLoading || Current?.Fragments != fragments || !TryGetSourceIndex(slot, out sourceIndex))
                return false;
            anchor = Centers[slot];
            return true;
        }

        /// <summary>
        /// Return an original selected and in view at the first framed draw.
        /// Coordinates are scan-local, before material scaling. The slot is a
        /// packed index, the source index refers to the original input.
        /// A later viewpoint, occlusion or LoD change can hide that point.
        /// A frame with only proxies never supplies an original. Re-enabling
        /// the same verified file preserves its anchor without moving the rig.
        /// </summary>
        public bool TryGetFramedAnchor(out Vector3 point, out int slot, out int sourceIndex)
        {
            point = default;
            slot = sourceIndex = -1;
            var ids = currentIds;
            if (IsLoading || Current == null || ids?.Home == null || ids.Anchor < 0 ||
                !owner || !owner.isActiveAndEnabled || !TryGetSourceIndex(ids.Anchor, out int source))
                return false;
            var mesh = GetComponent<MeshRenderer>();
            if (!mesh || !mesh.enabled || mesh.forceRenderingOff) return false;
            var material = mesh.sharedMaterial;
            if (!material || !material.HasProperty("_Transparency") ||
                QuestSceneStart.AlphaFloor(material.GetFloat("_Transparency")) > ids.AlphaCutoff)
                return false;
            var center = Centers[ids.Anchor];
            if (!QuestSceneStart.InCrop(owner, center)) return false;
            point = center;
            slot = ids.Anchor;
            sourceIndex = source;
            return true;
        }

        // Both slot and source index refer to originals. LoD proxies have no single source ID.
        public bool TryGetSourceIndex(int slot, out int index)
        {
            index = sourceIds != null && (uint)slot < sourceIds.Length ? sourceIds[slot] : -1;
            return index >= 0;
        }

        private void OnEnable()
        {
            if (!Application.IsPlaying(gameObject)) return;
            owner = GetComponent<BaseRendererSplatXR>();
            owner.Library = this;
            suspended = true;
            if (owner.isActiveAndEnabled) Resume();
        }

        private void Resume()
        {
            suspended = false;
            Refresh();
            // A cancelled or failed verified request must not turn into
            // an unchecked startup request when the renderer is re-enabled.
            bool cancelled = resumeFile == null && (resumePending || verifiedRequest);
            string name = resumeFile ?? initialFile;
            var ids = resumeIds;
            resumeFile = null;
            resumeIds = null;
            resumePending = false;
            if (IsLoading || cancelled) return;
            if (!string.IsNullOrEmpty(name)) RequestScene(name, ids);
            else if (loadFirstOnEnable && files.Count != 0) LoadScene(files[0]);
        }

        private void OnDisable()
        {
            Suspend();
            if (owner != null && owner.Library == this) owner.Library = null;
        }

        internal void Suspend()
        {
            if (suspended) return;
            string name = CurrentFile ?? PendingFile;
            var ids = CurrentFile != null ? currentIds : pendingIds;
            bool pending = CurrentFile == null && PendingFile != null;
            suspended = true;
            ClearScene();
            resumeFile = name;
            resumeIds = ids;
            resumePending = pending;
        }

        internal static bool ValidName(string file) =>
            !string.IsNullOrEmpty(file) && file.Length > 5 && file[0] != '.' &&
            file.EndsWith(".sxrq", StringComparison.OrdinalIgnoreCase) &&
            file.IndexOfAny(new[] { '/', '\\', ':', '\0' }) < 0 &&
            file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        internal static void CheckFolder(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The SplatXR folder must be a regular directory.");
        }

        public void Refresh()
        {
            files.Clear();
            LastError = null;
            try
            {
                string folder = FolderPath;
                Directory.CreateDirectory(folder);
                CheckFolder(folder);
                foreach (string path in Directory.EnumerateFiles(folder))
                {
                    string name = Path.GetFileName(path);
                    if (ValidName(name) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                        files.Add(name);
                }
                files.Sort(StringComparer.Ordinal);
            }
            catch (Exception error)
            {
                files.Clear();
                LastError = error.Message;
            }
        }

        public void NextScene() => Move(1);
        public void PreviousScene() => Move(-1);

        private void Move(int direction)
        {
            Refresh();
            if (files.Count == 0) return;
            int at = files.IndexOf(PendingFile ?? CurrentFile);
            if (at < 0) at = direction > 0 ? -1 : 0;
            LoadScene(files[(at + direction + files.Count) % files.Count]);
        }

        public void LoadScene(string fileName) => RequestScene(fileName, null);

        /// <summary>
        /// Load an app-supplied scene against expected payload IDs from a trusted build.
        /// Each ID is lowercase SHA-256 of that file excluding its final 32 bytes.
        /// A named detail file is required even in live mode. Named directional colors
        /// are optional and follow the preload and display flags. Unlisted companions
        /// are ignored. The IDs follow this request through suspension and resume.
        /// Other calls to LoadScene, NextScene and PreviousScene remain independent.
        /// </summary>
        public void LoadVerifiedScene(string fileName, string sceneId, string detailId = null, string directionalId = null) =>
            RequestScene(fileName, new PayloadIds(sceneId, detailId, directionalId));

        /// <summary>
        /// Load a verified standalone scan with an upright starting view. Use a
        /// root renderer at unit scale without an inspector asset, the packed
        /// base shader and a perspective main camera. Keep the material steady
        /// during loading. The model moves only after a sampled, nonempty
        /// submission. This cannot verify final pixels or occlusion.
        /// </summary>
        public void LoadFramedScene(string fileName, string sceneId, string detailId = null, string directionalId = null) =>
            RequestScene(fileName, new PayloadIds(sceneId, detailId, directionalId, frame: true));

        private bool CanFrame(Camera camera) =>
            owner && !owner.splatFilePath && !owner.questUsePortalPair &&
            camera && camera.isActiveAndEnabled && !camera.orthographic && (camera.cullingMask & (1 << gameObject.layer)) != 0 &&
            transform.parent == null && !camera.transform.IsChildOf(transform) &&
            transform.localScale.Equals(Vector3.one);

        /// <summary>
        /// Place the last framed scan in front of this camera again, keeping
        /// the horizon level. The camera, its parent and all scan units stay intact.
        /// </summary>
        public bool TryFrameCurrent(Camera camera)
        {
            if (IsLoading || Current == null || currentIds?.Home == null || !CanFrame(camera)) return false;
            var mesh = GetComponent<MeshRenderer>();
            if (!mesh || !mesh.enabled || mesh.forceRenderingOff) return false;
            var material = mesh.sharedMaterial;
            if (!material || material.shader != Shader.Find("SplatXR/SplatShader")) return false;
            float scale = material.GetFloat("_ScaleFactor");
            if (!(scale > 0 && float.IsFinite(scale)) ||
                !(Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up).sqrMagnitude >= .01f)) return false;
            if (!currentIds.Home.Value.CanTarget(owner, material.GetFloat("_Transparency"))) return false;
            var pose = new QuestSceneStart.Placement(currentIds.Home.Value, camera, scale);
            if (!pose.InView(camera, scale)) return false;
            transform.SetPositionAndRotation(pose.Position, pose.Rotation);
            return true;
        }

        /// <summary>
        /// Load an app-owned ZIP or Android APK directly from its assets folder.
        /// Supply an absolute local path, a plain .sxrq name and the original
        /// verified payload IDs. No entries are extracted to persistent storage.
        /// </summary>
        public void LoadVerifiedArchive(string archivePath, string fileName, string sceneId,
            string detailId = null, string directionalId = null) =>
            RequestScene(fileName, new PayloadIds(sceneId, detailId, directionalId, archivePath ?? string.Empty));

        /// <summary>
        /// Use the same entry rules as LoadFramedScene while reading verified
        /// payloads inside an app-owned ZIP or APK. Never open external names.
        /// </summary>
        public void LoadFramedArchive(string archivePath, string fileName, string sceneId,
            string detailId = null, string directionalId = null) =>
            RequestScene(fileName, new PayloadIds(sceneId, detailId, directionalId,
                archivePath ?? string.Empty, frame: true));

        private void RequestScene(string fileName, PayloadIds ids)
        {
            CancelLoad();
            verifiedRequest = ids != null;
            if (owner == null || !isActiveAndEnabled || !owner.isActiveAndEnabled)
                LastError = "Enable the library and renderer before loading.";
            else if (!ValidName(fileName))
                LastError = "Choose a .sxrq file name without a path.";
            else if (ids?.Archive != null && (string.IsNullOrEmpty(ids.Archive) ||
                ids.Archive.IndexOf('\0') >= 0 || !Path.IsPathFullyQualified(ids.Archive)))
                LastError = "Choose an absolute local path for the verified archive.";
            else if (ids != null && !ids.Valid)
                LastError = "Expected lowercase SHA-256 payload IDs from the scene build.";
            else
            {
                LastError = null;
                pendingIds = ids;
                PendingFile = fileName;
            }
        }

        public void CancelLoad()
        {
            // Cancel a queued first load even while disabled. Preserve an
            // already visible scene when only the next switch was cancelled.
            if (resumePending)
            {
                resumeFile = null;
                resumeIds = null;
            }
            PendingFile = null;
            pendingIds = null;
            if (reader != null)
            {
                // A completed Task<T> keeps T alive. Retain only the completion
                // barrier, even if this component stays disabled indefinitely.
                var old = cancellation;
                old.Cancel();
                retiring = reader.ContinueWith(task =>
                {
                    if (task.IsFaulted) _ = task.Exception;
                    old.Dispose();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                reader = null;
                cancellation = null;
            }
            packedStage?.Dispose();
            packedStage = null;
            candidate?.Dispose();
            candidate = null;
            data = null;
            nextIds = null;
            nextCenters = null;
            nextContentId = nextWarning = nextColorWarning = null;
            nextStart = null;
            startSamples = null;
        }

        public void ClearScene()
        {
            // Suspend saves the room explicitly after releasing its buffers.
            // A later explicit clear must also drop that saved room.
            if (suspended && resumeFile != null)
            {
                resumePending = true;
                resumeFile = null;
                resumeIds = null;
            }
            CancelLoad();
            ReleaseCurrent();
        }

        private void ReleaseCurrent()
        {
            Current?.Dispose();
            Current = null;
            Centers = null;
            sourceIds = null;
            CurrentFile = null;
            currentIds = null;
            CurrentContentId = null;
            DetailViewWarning = null;
            DirectionalColorWarning = null;
        }

        private static Loaded Read(string folder, string name, int limit, bool loadViews,
            int transitionBudget, bool loadColors, PayloadIds ids, CancellationToken token, QuestPackedFeed feed,
            QuestSceneStart.Samples samples)
        {
            token.ThrowIfCancellationRequested();
            using var files = new QuestSceneFiles(folder, ids?.Archive, token);
            var loaded = new Loaded();
            using (var stream = files.Open(name))
                loaded.Scene = QuestScenePackage.Read(stream, token, limit, ids?.Scene, feed, samples);
            if (loadColors && (ids == null || ids.Colors != null))
            {
                try
                {
                    using var colorStream = files.Open(Path.ChangeExtension(name, ".sxrh"), ids == null);
                    if (colorStream != null)
                        loaded.Colors = QuestSplatHarmonics.Read(colorStream, loaded.Scene.ContentId,
                            loaded.Scene.OriginalCount, token, ids?.Colors);
                }
                catch (Exception error) when (error is IOException || error is InvalidDataException ||
                    error is UnauthorizedAccessException || error is NotSupportedException)
                {
                    loaded.ColorWarning = error.Message;
                }
                token.ThrowIfCancellationRequested();
            }
            if (ids == null ? !loadViews : ids.Views == null)
            {
                if (samples != null) loaded.Start = samples.Choose(loaded.Scene.Centers, null);
                return loaded;
            }

            try
            {
                using var sidecar = files.Open(Path.ChangeExtension(name, ".sxrv"), ids == null);
                if (sidecar == null) return loaded;
                loaded.Views = QuestDetailViews.Read(sidecar, loaded.Scene.ContentId, loaded.Scene.OriginalCount, token, ids?.Views);
                if (transitionBudget > 0)
                    loaded.Views = loaded.Views.WithTransitionOrders(loaded.Scene.Centers, transitionBudget, token);
            }
            catch (Exception error) when (ids == null && (error is IOException || error is InvalidDataException ||
                error is UnauthorizedAccessException || error is NotSupportedException))
            {
                // A missing, stale or damaged optional file must not block a healthy scene.
                loaded.Warning = error.Message;
            }
            token.ThrowIfCancellationRequested();
            if (samples != null) loaded.Start = samples.Choose(loaded.Scene.Centers, loaded.Views);
            return loaded;
        }

        private void Update()
        {
            if (owner == null || !owner.isActiveAndEnabled) return;
            if (suspended) Resume();
            // The base renderer skips Draw entirely when no camera can
            // render this layer. Do not leave a framed request pending.
            if (pendingIds?.Frame == true && !CanFrame(Camera.main))
            {
                Fail("A standalone scan requires a visible root renderer without an inspector asset.");
                return;
            }

            // Coalesce rapid presses. Never decode two large scenes in parallel.
            if (retiring != null)
            {
                if (!retiring.IsCompleted) return;
                retiring = null;
            }
            if (reader != null)
            {
                if (packedStage != null && !reader.IsFaulted && !reader.IsCanceled)
                {
                    try
                    {
                        if (!packedStage.Advance(Mathf.Max(.05f, uploadBudgetMs))) return;
                    }
                    catch (Exception error)
                    {
                        Fail(error.Message);
                        return;
                    }
                }
                if (!reader.IsCompleted) return;
                var completed = reader;
                reader = null;
                cancellation.Dispose();
                cancellation = null;
                try { data = completed.GetAwaiter().GetResult(); }
                catch (Exception error) { Fail(error.Message); }
            }
            if (!IsLoading || data != null || candidate != null) return;
            if (!QuestSplatRenderer.IsSupported)
            {
                Fail("Prepared scenes require instancing and vertex-stage buffers.");
                return;
            }
            long page = Math.Min(4194304L, SystemInfo.maxGraphicsBufferSize / QuestPackedSplatData.Stride);
            int limit = (int)page * (SystemInfo.maxComputeBufferInputsVertex >= 4 ? 3 : 1);
            string name = PendingFile, folder = FolderPath;
            if (pendingIds?.Frame == true)
            {
                var mesh = GetComponent<MeshRenderer>();
                var material = mesh ? mesh.sharedMaterial : null;
                if (!material || material.shader != Shader.Find("SplatXR/SplatShader"))
                {
                    Fail("Choose the packed base shader to place a scan.");
                    return;
                }
                startSamples = new QuestSceneStart.Samples(QuestSceneStart.AlphaFloor(material.GetFloat("_Transparency")));
            }
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            bool loadViews = usePreparedDetailViews || preloadDetailViews;
            int transitionBudget = preSortDetailTransitions ? owner.questSplatBudget : 0;
            bool loadColors = useDirectionalColors || preloadDirectionalColors;
            var ids = pendingIds;
            packedStage = streamPackedData ? new QuestSplatRenderer.PackedStage() : null;
            var feed = packedStage?.Feed;
            var samples = startSamples;
            reader = Task.Run(() => Read(folder, name, limit, loadViews, transitionBudget, loadColors, ids, token, feed,
                samples), token);
        }

        private void Fail(string message)
        {
            CancelLoad();
            LastError = message;
        }

        internal bool Draw(Camera camera, Material source, Camera left, Camera right)
        {
            var shader = source != null ? source.shader : null;
            if ((Current == null || Current.SplatShader != shader) && !QuestSplatRenderer.SupportsShader(shader))
            {
                if (IsLoading) Fail("Choose a supported SplatXR buffered shader.");
                return Current != null;
            }
            if (data != null || candidate != null)
            {
                try
                {
                    if (candidate == null)
                    {
                        candidate = new QuestSplatRenderer(source, data.Scene.OriginalCount, true, null,
                            maxPageBytes: 128L * 1024 * 1024, prepared: data.Scene, detailViews: data.Views,
                            harmonics: data.Colors, staged: packedStage);
                        packedStage = null;
                        nextStart = data.Start;
                        nextCenters = data.Scene.Centers;
                        nextIds = data.Scene.SourceIds;
                        nextContentId = data.Scene.ContentId;
                        nextWarning = data.Warning;
                        nextColorWarning = data.ColorWarning;
                        data = null;
                    }
                    if (candidate.PreparePackage(Mathf.Max(.05f, uploadBudgetMs)))
                    {
                        if (candidate.SplatShader != shader) candidate.SplatShader = shader;
                        if (nextStart.HasValue)
                        {
                            if (!CanFrame(camera) || left || right || shader != Shader.Find("SplatXR/SplatShader"))
                                throw new InvalidOperationException("The current renderer cannot place a standalone scan.");
                            float scale = source.GetFloat("_ScaleFactor");
                            float opacity = source.GetFloat("_Transparency");
                            if (QuestSceneStart.AlphaFloor(opacity) > startSamples.Cutoff || !nextStart.Value.CanTarget(owner, opacity))
                                throw new InvalidOperationException("The selected start is cropped or transparent.");
                            var pose = candidate.StartPlacement ??= new QuestSceneStart.Placement(nextStart.Value, camera, scale, startSamples, owner);
                            if (!pose.InView(camera, scale))
                                throw new InvalidOperationException("The proposed scan start is outside this view.");
                        }
                        candidate.AllowDetailViews = !nextStart.HasValue && usePreparedDetailViews;
                        candidate.AllowDirectionalColors = useDirectionalColors;
                        candidate.ExtendDirectionalColors = useDirectionalColorsInEffectsAndPortals;
                        candidate.SetSphereShadow(shadowCaster, shadowDirection, shadowDistance, shadowStrength);
                        candidate.ReuseNearbyDetailOrder = reuseNearbyDetailOrder;
                        if (GroupJoinBudget > 0 && !nextStart.HasValue &&
                            TryGetComponent<MeshRenderer>(out var pendingMesh) && !pendingMesh.enabled)
                            candidate.JoinBudget = GroupJoinBudget;
                        owner.DrawQuest(candidate, camera, source, left, right, prepareHidden: true);
                        if (nextStart.HasValue && candidate.HasOrder &&
                            (candidate.SubmittedCount <= 0 || !candidate.LastSubmission.InFrame(Time.frameCount)))
                            throw new InvalidOperationException("The scan has no drawable start in this view.");
                    }
                }
                catch (Exception error) { Fail(error.Message); }
                if (candidate != null && candidate.HasOrder)
                {
                    if (nextStart.HasValue)
                    {
                        var pose = candidate.StartPlacement;
                        transform.SetPositionAndRotation(pose.Position, pose.Rotation);
                        candidate.StartPlacement = null;
                        ushort cutoff = startSamples.Cutoff;
                        startSamples = null;
                        // Resume the same verified files at the current position.
                        // A recenter is a separate, explicit user action.
                        pendingIds = new PayloadIds(pendingIds.Scene, pendingIds.Views, pendingIds.Colors,
                            pendingIds.Archive, home: nextStart, anchor: pose.Anchor, alphaCutoff: cutoff);
                        nextStart = null;
                    }
                    owner.PackageReady();
                    Current?.Dispose();
                    Current = candidate;
                    candidate = null;
                    Centers = nextCenters;
                    sourceIds = nextIds;
                    nextCenters = null;
                    nextIds = null;
                    CurrentFile = PendingFile;
                    currentIds = pendingIds;
                    pendingIds = null;
                    CurrentContentId = nextContentId;
                    DetailViewWarning = nextWarning;
                    DirectionalColorWarning = nextColorWarning ?? Current.DirectionalColorWarning;
                    nextColorWarning = null;
                    nextWarning = null;
                    nextContentId = null;
                    PendingFile = null;
                    try { sceneChanged.Invoke(CurrentFile); }
                    catch (Exception error) { Debug.LogException(error, this); }
                    return true;
                }
            }
            if (Current == null) return false;
            try
            {
                if (Current.SplatShader != shader) Current.SplatShader = shader;
                Current.AllowDetailViews = usePreparedDetailViews;
                Current.AllowDirectionalColors = useDirectionalColors;
                Current.ExtendDirectionalColors = useDirectionalColorsInEffectsAndPortals;
                Current.SetSphereShadow(shadowCaster, shadowDirection, shadowDistance, shadowStrength);
                Current.ReuseNearbyDetailOrder = reuseNearbyDetailOrder;
                owner.DrawQuest(Current, camera, source, left, right);
            }
            catch (Exception error)
            {
                LastError = error.Message;
                ReleaseCurrent();
            }
            return true;
        }
    }
}
