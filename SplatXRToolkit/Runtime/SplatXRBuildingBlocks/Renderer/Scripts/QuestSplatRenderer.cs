using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR
{
    // Must match SplatData in SplatXRProjection.cginc. Store each Gaussian only once,
    // in the same X-reflected coordinate system as the legacy mesh.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct QuestSplatData
    {
        public readonly Vector4 CenterOpacity, Color, CovA, CovB;

        // Proxy records are already in the reflected coordinate system.
        public QuestSplatData(Vector4 centerOpacity, Vector4 color, Vector4 covA, Vector4 covB)
        {
            CenterOpacity = centerOpacity;
            Color = color;
            CovA = covA;
            CovB = covB;
        }

        public QuestSplatData(Vector3 p, Vector3 rgb, float alpha, Vector3 a, Vector3 b)
        {
            CenterOpacity = new Vector4(-p.x, p.y, p.z, alpha);
            Color = rgb;
            CovA = new Vector4(a.x, -a.y, -a.z, 0);
            CovB = b;
        }

        // For a positive semidefinite covariance, its trace bounds the largest
        // eigenvalue. The shader cuts off the Gaussian at sqrt(8) standard deviations.
        public float Radius => Mathf.Sqrt(8f * Mathf.Max(0f, CovA.x + CovB.x + CovB.z));
    }

    /// <summary>
    /// Last draw queued by one renderer. Passes counts scan draws (or one queued scan pass).
    /// A stereo instanced draw counts once. A portal pair counts twice and shares one list.
    /// This does not imply that either eye was visible, rendered or presented.
    /// </summary>
    public readonly struct QuestSubmission
    {
        public readonly int Frame, Passes, Splats, Order, Budget;
        public readonly bool ScanPass;
        // These describe the queued draw, not whether a splat at the target
        // was visible. A warmed-up pulse with zero gain is color-only or idle.
        public readonly bool GameColor;
        /// <summary>A moving light was supplied to this draw. Its surface can still be outside the band.</summary>
        public readonly bool GameWave;
        /// <summary>The room field bound for this submission, or Off on a fallback path.</summary>
        public readonly QuestFieldPattern GameField;
        /// <summary>The actual painting, including a standalone style. Off if no paint was drawn.</summary>
        public readonly QuestFieldPattern GamePainting;
        /// <summary>A scene transition used the exclusive FLOW slot in this submission.</summary>
        public readonly bool Passage;
        public readonly float PassagePhase;
        /// <summary>Separate fragment mesh pieces submitted per pass, before culling and flight envelopes.</summary>
        public readonly int FragmentCount;
        /// <summary>A shared GPU calculation for the flying pieces was queued before the scan.</summary>
        public readonly bool PreparedFlight;
        /// <summary>The isolated scan queued one shared projection of its splats for this camera.</summary>
        public readonly bool PreparedProjection;
        /// <summary>One dormant flight was queued during loading. It contributes no visible pieces.</summary>
        public readonly bool FlightWarmup;
        public readonly bool GameTwist;
        /// <summary>Signed gain actually bound to the local game motion shader, or zero.</summary>
        public readonly float GameMotionGain;
        /// <summary>Gain of the second simultaneous radial movement. Zero for any single hit.</summary>
        public readonly float GameMotionGain2;

        internal QuestSubmission(int frame, int passes, int splats, int order, int budget, bool scanPass,
            bool gameColor = false, float gameMotionGain = 0f, bool gameTwist = false, float gameMotionGain2 = 0f,
            bool gameWave = false, QuestFieldPattern gameField = QuestFieldPattern.Off, int fragmentCount = 0,
            bool preparedFlight = false, bool preparedProjection = false,
            QuestFieldPattern gamePainting = QuestFieldPattern.Off, float passagePhase = -1f)
        {
            Frame = frame;
            Passes = passes;
            Splats = splats;
            Order = order;
            Budget = budget;
            ScanPass = scanPass;
            GameColor = gameColor;
            GameWave = gameWave;
            GameField = gameField;
            GamePainting = QuestSplatField.IsPainting(gameField) ? gameField : gamePainting;
            Passage = passagePhase >= 0f;
            PassagePhase = Passage ? passagePhase : 0f;
            FragmentCount = fragmentCount;
            PreparedProjection = scanPass && preparedProjection;
            PreparedFlight = preparedFlight && scanPass && fragmentCount > 0;
            FlightWarmup = preparedFlight && scanPass && fragmentCount == 0 && gameField == QuestFieldPattern.Off;
            GameMotionGain = gameMotionGain;
            GameMotionGain2 = gameMotionGain2;
            GameTwist = gameTwist && gameMotionGain != 0f;
        }

        public bool InFrame(int frame) => Passes > 0 && Frame == frame;
    }

    internal sealed partial class QuestSplatRenderer : IDisposable
    {
        private static readonly int DataId = Shader.PropertyToID("_SplatData");
        private static readonly int Page1Id = Shader.PropertyToID("_SplatPage1");
        private static readonly int Page2Id = Shader.PropertyToID("_SplatPage2");
        private static readonly int PageSizeId = Shader.PropertyToID("_SplatPageSize");
        private const int MaxBatchSize = 128;
        private static readonly int OrderCountId = Shader.PropertyToID("_SplatOrderCount");
        private static readonly int BatchSizeId = Shader.PropertyToID("_SplatBatchSize");
        private static readonly int OrderId = Shader.PropertyToID("_SplatOrder");
        private static readonly int MatrixId = Shader.PropertyToID("_SplatLocalToWorld");
        private static readonly int BackdropId = Shader.PropertyToID("_SplatBackdropStartSq");
        private static readonly int FilterHeightId = Shader.PropertyToID("_SplatFilterReferenceHeight");
        private static readonly int CorrectShapeId = Shader.PropertyToID("_SplatCorrectShape");
        private const string SphereKeyword = "SPLATXR_SPHERE_SHADOW";
        private const string GameColorKeyword = "SPLATXR_GAME_COLOR";
        private const string GamePulseKeyword = "SPLATXR_GAME_PULSE";
        private static readonly string[] FieldKeywords = Array.ConvertAll(QuestSplatField.Families,
            name => "SPLATXR_FIELD_" + name.ToUpperInvariant());
        internal static readonly int WingPaletteId = Shader.PropertyToID("_SplatWingUsePalette");
        private static readonly int WingRootId = Shader.PropertyToID("_SplatWingRoot");
        private static readonly int MotionGridId = Shader.PropertyToID("_SplatMotionGrid");
        private static readonly int FieldOriginId = Shader.PropertyToID("_SplatFieldOrigin");
        private static readonly int FieldSignalId = Shader.PropertyToID("_SplatFieldSignal");
        private static readonly int FieldClockId = Shader.PropertyToID("_SplatFieldClock");
        private static readonly int QuietId = Shader.PropertyToID("_SplatQuietZone");
        private static readonly int FieldEyeId = Shader.PropertyToID("_SplatFieldEye");
        private static readonly int FieldShiftId = Shader.PropertyToID("_SplatFieldShift");
        private static readonly int FieldCoolId = Shader.PropertyToID("_SplatFieldCool");
        private static readonly int FieldMidId = Shader.PropertyToID("_SplatFieldMid");
        private static readonly int FieldWarmId = Shader.PropertyToID("_SplatFieldWarm");
        private static readonly int FieldClipId = Shader.PropertyToID("_SplatFieldClip");
        private static readonly int LocalPulseId = Shader.PropertyToID("_SplatLocalPulse");
        private const string GameDualKeyword = "SPLATXR_GAME_DUAL_PULSE";
        private static readonly int SecondPulseId = Shader.PropertyToID("_SplatSecondPulse");
        private static readonly int SecondGainId = Shader.PropertyToID("_SplatSecondGain");
        private static readonly int HitTintId = Shader.PropertyToID("_SplatHitTint");
        private static readonly int SecondTintId = Shader.PropertyToID("_SplatSecondTint");
        private const string GameTwistKeyword = "SPLATXR_GAME_TWIST";
        private static readonly int TwistAxisId = Shader.PropertyToID("_SplatTwistAxis");
        private static readonly int LocalGainId = Shader.PropertyToID("_SplatLocalGain");
        private static readonly int GameTintId = Shader.PropertyToID("_SplatGameTint");
        private static readonly int WaveTintId = Shader.PropertyToID("_SplatWaveTint");
        private static readonly int WaveCenterId = Shader.PropertyToID("_SplatWaveCenter");
        private static readonly int WaveShapeId = Shader.PropertyToID("_SplatWaveShape");
        private static readonly int GameSphereId = Shader.PropertyToID("_SplatGameSphere");
        private static readonly int SphereId = Shader.PropertyToID("_SplatShadowSphere");
        private static readonly int SphereRayId = Shader.PropertyToID("_SplatShadowRay");
        private static readonly int SphereReachId = Shader.PropertyToID("_SplatShadowReach");
        private static readonly int OriginalCountId = Shader.PropertyToID("_SplatOriginalCount");
        private const string PulseShader = "SplatXR/SplatEffectPulse";
        private static readonly int InflationId = Shader.PropertyToID("_InflationIntensity");
        private const string RainShader = "SplatXR/SplatEffectDigitalRain";
        private static readonly int RainDirectionId = Shader.PropertyToID("_RainDirection");
        private static readonly int RainHeightId = Shader.PropertyToID("_RainHeight");
        private static readonly int RainScaleId = Shader.PropertyToID("_RainScale");
        private static readonly int StreakLengthId = Shader.PropertyToID("_StreakLength");
        private static readonly int EffectActiveId = Shader.PropertyToID("_EffectActive");
        private static readonly int EffectTimeId = Shader.PropertyToID("_EffectTime");
        // Disintegrate offsets each world axis by at most 0.5 before rotating XZ
        // and interpolating back to rest. The length never exceeds sqrt(3) / 2.
        private const float DisintegratePadding = 0.87f;
        private const string DisintegrateShader = "SplatXR/SplatEffectDisintegrate";
        private static readonly int ScaleId = Shader.PropertyToID("_ScaleFactor");
        private static readonly ProfilerMarker PackMarker = new ProfilerMarker("SplatXR.Quest.PackAndUpload");
        private static readonly ProfilerMarker SelectMarker = new ProfilerMarker("SplatXR.Quest.SelectAndSort");
        private static readonly ProfilerMarker UploadMarker = new ProfilerMarker("SplatXR.Quest.UploadOrder");
        private static readonly ProfilerMarker DrawMarker = new ProfilerMarker("SplatXR.Quest.Submit");
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private MaterialPropertyBlock flightProperties;
        private readonly Plane[] left = new Plane[6], right = new Plane[6];
        private readonly GraphicsBuffer[] orders = new GraphicsBuffer[2];
        private QuestSplatSelection selection;
        private static readonly int TransparencyId = Shader.PropertyToID("_Transparency");
        private readonly QuestDetailViews detailViews;
        private readonly Vector3[] detailCenters;
        private QuestDetailView displayedDetail, workerDetail;
        private QuestAnchorOrder detailOrder;
        private QuestAnchorOrder coarseOrder;
        internal bool TemporaryCoverage { get; private set; }
        // A reserve job can refresh the live fallback while a separate
        // worker sorts prepared IDs. Only one task owns the live selector
        // and its planes at any time. An early refresh parks the old order.
        private Task<int> reserve;
        private View reserveView;
        private double reserveStarted;
        private float reserveMs;
        private View liveView;
        private HeldOrder held;
        // A compacted mix is already kept outside the selector. It can
        // serve as a clean live fallback even during a late reserve.
        private HeldOrder compacted;

        // A reserve may start while the previous fallback is still usable.
        // Swap only the completed IDs. The worker keeps all sorting scratch.
        private readonly struct HeldOrder
        {
            public readonly int[] Ids;
            public readonly int Proxies;
            public readonly float Pixels;
            public readonly bool OverBudget;

            public HeldOrder(int[] ids, int proxies, float pixels, bool overBudget)
            {
                Ids = ids;
                Proxies = proxies;
                Pixels = pixels;
                OverBudget = overBudget;
            }

            public HeldOrder(QuestSplatSelection owner, int[] spare)
            {
                Ids = owner.ExchangeOrder(spare);
                Proxies = owner.ProxyCount;
                Pixels = owner.EstimatedPixels;
                OverBudget = owner.OverBudget;
            }
        }

        private int liveCount;
        private double liveStarted;
        private float liveMs;
        private bool requireLive;
        private float transitionRadius;
        private bool baseShader;
        private readonly QuestHarmonicBuffer harmonicBuffer;
        internal bool AllowDirectionalColors { get; set; }
        internal bool ExtendDirectionalColors { get; set; }
        private bool hasDirectionalKeyword, hasDualKeyword, supportsHitColor, supportsWave, supportsField;
        internal bool HasDirectionalColors => harmonicBuffer?.Ready == true;
        internal bool UsingDirectionalColors { get; private set; }
        internal bool UsingSphereShadow { get; private set; }
        internal bool UsingLocalPulse { get; private set; }
        private bool keepInteriorPulse;
        private Vector4 submittedSphere, submittedSecond;
        private bool submittedTwist;
        // Never share these with the selection worker.
        private readonly Plane[] pulsePlanes = new Plane[6];

        internal bool SubmittedPulse(QuestLocalPulse pulse, QuestLocalPulse second = default) =>
            UsingLocalPulse && pulse.Armed && pulse.IsTwist == submittedTwist &&
            pulse.Sphere.Equals(submittedSphere) && second.Sphere.Equals(submittedSecond);

        private bool SupportsHit(QuestLocalPulse hit, float scale, bool interior, in View view)
        {
            if (interior && publishedView.Motion.Kind == Effect.LocalPulse &&
                publishedView.CanFinishTransition(view))
            {
                // Both views use expanded live culling. For a small step we
                // can use the published guard, but never assume that the
                // new eye's interior is also present in the previous order.
                return publishedView.CoversLiveGuard(hit, scale, pulsePlanes);
            }
            if (interior)
                return (publishedView.Motion.Kind == Effect.Static || publishedView.Motion.Kind == Effect.LocalPulse) &&
                    publishedView.CoversPulse(hit, scale, true, pulsePlanes);
            return publishedView.Motion.Kind == Effect.LocalPulse &&
                (publishedView.CanFinishTransition(view) ||
                 publishedView.CoversPulse(hit, scale, true, pulsePlanes));
        }

        private bool hasShadow;

        // Direction points from the light toward receivers. Unity scales a
        // SphereCollider by the largest absolute axis. Capture world-space
        // state on the main thread without a Physics.SyncTransforms call.
        internal void SetSphereShadow(SphereCollider caster, Vector3 direction, float distance, float strength)
        {
            hasShadow = false;
            if (!baseShader || !Packed || !caster || !caster.enabled || !caster.gameObject.activeInHierarchy ||
                !float.IsFinite(distance) || distance < .001f || !float.IsFinite(strength) || strength <= 0 ||
                !float.IsFinite(direction.sqrMagnitude) || direction.sqrMagnitude < 1e-8f) return;
            var t = caster.transform;
            var origin = t.TransformPoint(caster.center);
            var scale = t.lossyScale;
            float radius = caster.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            if (!float.IsFinite(origin.sqrMagnitude) || !float.IsFinite(radius) || radius < .0001f) return;
            var ray = direction.normalized;
            properties.SetVector(SphereId, new Vector4(origin.x, origin.y, origin.z, 1f / radius));
            properties.SetVector(SphereRayId, new Vector4(ray.x, ray.y, ray.z, Mathf.Clamp01(strength)));
            properties.SetFloat(SphereReachId, 1f / distance);
            hasShadow = true;
        }
        internal string DirectionalColorWarning => harmonicBuffer?.Warning;
        private QuestScanPass scanPass;
        private QuestPaintLayer paintLayer;
        private bool supportsPaint;

        internal bool PreparePaintLayer(ComputeShader shader, int maxEntries)
        {
            if (!Ready || !Packed || paintLayer != null) return false;
            paintLayer = QuestPaintLayer.Create(shader, pages, maxEntries);
            return paintLayer != null;
        }

        internal QuestScanProjection Projection { get; private set; }

        internal bool PrepareScanProjection(Shader eyes, ComputeShader project, Shader display, int maxEntries)
        {
            if (!Ready || !Packed || Projection != null) return false;
            Projection = QuestScanProjection.Create(eyes, project, display, pages, maxEntries);
            return Projection != null;
        }
        internal Vector2Int FocusedScanSize => scanPass?.FocusedSize ?? default;
        private QuestScanProbe scanProbe;
        internal QuestScanWarmup LastScanWarmup => scanPass?.Warmup ?? default;
        internal bool HasAttachedWarmup(Camera view) => LastSubmission.InFrame(Time.frameCount) &&
            scanPass?.HasAttachedWarmup(view, LastSubmission.FlightWarmup) == true;
        internal RenderTexture WarmupStamp => scanProbe?.Stamp;

        internal bool RequestScanWarmup(QuestFieldPattern pattern, bool shared,
            QuestFieldPattern painting = QuestFieldPattern.Off) =>
            Ready && Packed && supportsField && (!shared || Projection != null) &&
            (painting == QuestFieldPattern.Off || supportsPaint) &&
            (scanProbe ??= new QuestScanProbe(pages.Length, FieldKeywords)).Request(Time.frameCount,
                pattern, shared, painting, paintLayer);

        internal bool RequestLayerWarmup(QuestFieldPattern pattern, bool shared, bool fullResolution) =>
            Ready && Packed && supportsField && groupSlot == null && BrushLayer?.Available == true &&
            (!shared || Projection != null) &&
            (scanProbe ??= new QuestScanProbe(pages.Length, FieldKeywords)).Request(Time.frameCount,
                pattern, shared, layer: BrushLayer, fullResolution: fullResolution);

        private QuestPortalCommands portalCommands;

        internal bool PortalQueued(Camera left, Camera right) => portalCommands?.Queued(left, right) == true;
        private Shader detailEffect;
        internal bool AllowDetailViews { get; set; }
        internal bool ReuseNearbyDetailOrder { get; set; }
        internal int DetailViewCount => detailViews?.Items.Length ?? 0;
        internal bool UsingDetailView => displayedDetail != null && !hideOrder;
        private Upload upload;
        private BoundsJob boundsJob;
        public bool Ready => !disposed && selection != null;
        internal QuestFieldFragments Fragments { get; set; }
        // Only used while preparing an opt-in scene switch. The old room still
        // owns the real transform until the first nonempty draw is submitted.
        internal QuestSceneStart.Placement StartPlacement { get; set; }
        internal bool HasOrder { get; private set; }
        private QuestScenePackage preparing;
        private int uploaded;
        private readonly GraphicsBuffer[] pages;
        private Material material;
        private readonly int batchSize;
        private Mesh quads;
        private int front;
        private Task<int> pending;
        // A live renderer owns one transition history and at most one active
        // merged order. Selection scratch stays private until its task joins.
        private static readonly int[] ProxyFadeIds = {
            Shader.PropertyToID("_SplatProxyFade0"), Shader.PropertyToID("_SplatProxyFade1"),
            Shader.PropertyToID("_SplatProxyFade2"), Shader.PropertyToID("_SplatProxyFade3"),
            Shader.PropertyToID("_SplatProxyFade4")
        };
        private QuestLodBlend blend;
        private QuestLodBlend.Worker pendingBlend;
        private int[] mixedIds;
        private bool mixEnabled, cancelBlend, supportsBlend;
        // Override every serialized weight on the first draw, even when
        // blending is off. Later draws clear only previously bound slots.
        private int boundGroups = QuestLodBlend.MaxGroups;
        internal int BlendingGroups { get; private set; }
        private int OutgoingCount => cascading ? cascade.Extras : blend.Extras;
        internal int AdditionalProxies => mixEnabled && HasOrder ? OutgoingCount : 0;

        // Requests are sampled into each immutable View. A late worker may
        // still own its sort arrays after the user has changed either option.
        private bool requestFillVisible, requestExactDistance;
        private bool activeFillVisible, activeExactDistance;
        private int qualityRevision;
        private bool publishedExactDistance;
        private int publishedFilledVisibleCount;
        internal bool UsingExactDistance => Ready && HasOrder && !hideOrder && publishedExactDistance;
        internal int FilledVisibleCount => Ready && HasOrder && !hideOrder ? publishedFilledVisibleCount : 0;
        // Byte payload of the exact sorter at the last join, excluding the
        // ordinary output/parked IDs. The main thread never samples busy arrays.
        internal int ExactScratchBytes { get; private set; }

        internal void ConfigureLiveQuality(bool fillVisible, bool exactDistance)
        {
            requestFillVisible = fillVisible;
            requestExactDistance = exactDistance;
            if (!exactDistance && ExactScratchBytes != 0 && pending == null && reserve == null)
                ReleaseExact();
        }

        private void ReleaseExact()
        {
            selection?.ReleaseExactScratch();
            ExactScratchBytes = 0;
        }

        private void SetLiveQuality(in View next, bool solo)
        {
            bool changed = activeFillVisible != next.Lod.FillVisible || activeExactDistance != next.Lod.ExactDistance;
            if (HasOrder && publishedView.UsesLiveQuality &&
                (changed || publishedView.QualityRevision != qualityRevision))
            {
                // While a replacement runs, a clean solo list can still cover
                // the same scan. Check it on each draw, never as a new result.
                var previous = next;
                previous.QualityRevision = publishedView.QualityRevision;
                previous.Lod.FillVisible = publishedView.Lod.FillVisible;
                previous.Lod.ExactDistance = publishedView.Lod.ExactDistance;
                if (!solo || previous.RefineDistance != publishedView.RefineDistance ||
                    (!publishedView.SameStaticView(previous) && !publishedView.CanCover(previous, 0f)))
                    ClearOrder();
            }
            if (!changed) return;
            activeFillVisible = next.Lod.FillVisible;
            activeExactDistance = next.Lod.ExactDistance;
            qualityRevision = unchecked(qualityRevision + 1);
            // Do not mutate lastView, reserveView or a worker's scratch here.
            // Retire secondary IDs and held snapshots before a new policy
            // could expose them to a protected pass, a group or a portal.
            hasView = canRestorePulse = false;
            StopBlend();
            if (liveView.UsesLiveQuality)
            {
                compacted = default;
                InvalidateWorkerFallback();
            }
            if (!activeExactDistance && pending == null && reserve == null) ReleaseExact();
        }

        private void DisposeLiveQuality()
        {
            publishedExactDistance = requestFillVisible = requestExactDistance = false;
            activeFillVisible = activeExactDistance = false;
            publishedFilledVisibleCount = ExactScratchBytes = 0;
            var owner = selection;
            if (owner == null) return;
            // A detail worker uses separate storage. A live or reserve worker
            // keeps exclusive ownership until its task returns, even on failure.
            var job = reserve ?? (lastView.Detail == null ? pending : null);
            if (job == null || job.IsCompleted) owner.ReleaseExactScratch();
            else if (lastView.Lod.ExactDistance)
                job.ContinueWith(_ => owner.ReleaseExactScratch(),
                    System.Threading.CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private View lastView;
        private double startedAt, displayedAt;
        private QuestTurnTracker turnTracker;
        private bool sampledStereo;
        private bool hasView;
        private float workerMs;

        private Effect shaderEffect;
        private View publishedView;

        // Supported shaders share the buffer layout and sort by the original centers.
        // Change only our private material. Keep both buffers and any pending selection.
        public Shader SplatShader
        {
            get => material.shader;
            set
            {
                if (material.shader == value) { SetShaderMode(value); return; }
                groupSlot?.Group.BeforeMemberUpdate(groupSlot);
                scanPass?.Detach();
                portalCommands?.Detach();
                BeginOrderFrame();
                PreserveDirectMaterial();
                material.shader = value;
                SetShaderMode(value);
            }
        }

        private void SetShaderMode(Shader shader)
        {
            shaderEffect = ShaderEffect(shader);
            hasDirectionalKeyword = shader && shader.keywordSpace.FindKeyword(QuestHarmonicBuffer.Keyword).isValid;
            baseShader = shader == Shader.Find("SplatXR/SplatShader");
            supportsBlend = baseShader && shader && material.HasProperty(ProxyFadeIds[QuestLodBlend.MaxGroups - 1]);
            tagShader = supportsBlend && shader.keywordSpace.FindKeyword("SPLATXR_DENSE_PROXIES").isValid &&
                QuestScanProjection.HasTaggedLayout(shader) ? shader : null;
            hasDualKeyword = baseShader && shader && shader.keywordSpace.FindKeyword(GameDualKeyword).isValid;
            supportsWave = shader && material.HasProperty(WaveTintId);
            supportsField = baseShader && shader && material.HasProperty(FieldClockId);
            if (supportsField)
                foreach (string key in FieldKeywords)
                    supportsField &= shader.keywordSpace.FindKeyword(key).isValid;
            supportsPaint = supportsField && material.HasProperty(QuestPaintLayer.OffsetId);
            supportsHitColor = baseShader && shader && material.HasProperty(HitTintId) && material.HasProperty(SecondTintId);
            detailEffect = detailViews != null && !baseShader && SupportsShader(shader) ? shader : null;
        }

        public static bool SupportsShader(Shader shader) => shader != null && shader.isSupported &&
            (shader == Shader.Find("SplatXR/SplatShader") || shader == Shader.Find("SplatXR/SplatEffectRadialReveal") ||
             shader == Shader.Find(DisintegrateShader) || shader == Shader.Find("SplatXR/SplatEffectGrow") ||
             shader == Shader.Find(RainShader) || shader == Shader.Find(PulseShader)) &&
            shader.keywordSpace.FindKeyword("SPLATXR_BUFFERED").isValid &&
            shader.keywordSpace.FindKeyword("SPLATXR_PACKED").isValid &&
            shader.keywordSpace.FindKeyword("SPLATXR_PAGED").isValid &&
            shader.keywordSpace.FindKeyword("SPLATXR_TRIM").isValid;

        public bool Packed { get; }
        public bool LodActive { get; }
        private int orderCount, orderProxyCount;
        private bool hideOrder;
        public int ProxyCount => hideOrder ? 0 : orderProxyCount;
        public float EstimatedPixels { get; private set; }
        public bool PixelEstimateSkipped { get; private set; }
        public bool OverBudget { get; private set; }
        private QuestAdaptiveBudget feedback;
        private int orderVersion;
        public QuestSubmission LastSubmission { get; private set; }
        public float LastAppGpuMs => feedback.GpuMs;
        public float RefreshHz => feedback.RefreshHz;
        public float BudgetScale => feedback.Scale;
        public int AppliedSplatBudget { get; private set; }
        public float AppliedPixelBudget { get; private set; }
        public int SubmittedCount => hideOrder ? 0 : orderCount;
        public float SelectionMs { get; private set; }
        public float OrderAgeMs => displayedAt == 0 ? 0 : (float)((Time.realtimeSinceStartupAsDouble - displayedAt) * 1000);

        public static bool IsSupported => SystemInfo.supportsInstancing &&
            SystemInfo.graphicsShaderLevel >= 45 && SystemInfo.maxComputeBufferInputsVertex >= 2;

        // The global order needs one vertex buffer input. The paged shader
        // declares three more, even when only the first two pages are needed.
        internal static int RecordsPerPage(int count, int stride, long maxBytes, int inputs)
        {
            if (count <= 0 || stride <= 0) throw new ArgumentOutOfRangeException();
            long capacity = maxBytes / stride;
            if (capacity < 1 || inputs < 2)
                throw new NotSupportedException("Insufficient GPU storage for splat data and draw order.");
            if (count <= capacity) return count;
            if (inputs < 4)
                throw new NotSupportedException("Paged splats require four vertex buffer inputs including draw order.");
            if (count > 3 * capacity)
                throw new NotSupportedException($"{count} splats including proxies exceed three GPU pages " +
                    $"of {capacity} records each. Enable packing or reduce the source size.");
            return (int)capacity;
        }

        // This staging area never binds a buffer. Only the completed package
        // from the same feed can take ownership, after checksum and LoD checks.
        internal sealed class PackedStage : IDisposable
        {
            internal readonly QuestPackedFeed Feed = new QuestPackedFeed();
            private GraphicsBuffer[] buffers;
            private int capacity, sent;
            private bool closed;
            private readonly long maxBytes;

            internal PackedStage(long maxPageBytes = 128L * 1024 * 1024) => maxBytes = maxPageBytes;

            internal bool Advance(float budgetMs)
            {
                if (closed) throw new ObjectDisposedException(nameof(PackedStage));
                using (PackMarker.Auto())
                {
                    double started = Time.realtimeSinceStartupAsDouble;
                    while (Feed.TryGet(out var records, out int start, out int size))
                    {
                        if (buffers == null)
                        {
                            capacity = RecordsPerPage(Feed.Total, QuestPackedSplatData.Stride,
                                Math.Min(maxBytes, SystemInfo.maxGraphicsBufferSize), SystemInfo.maxComputeBufferInputsVertex);
                            buffers = new GraphicsBuffer[1 + (Feed.Total - 1) / capacity];
                        }
                        int end = start + size;
                        while (sent < end)
                        {
                            int page = sent / capacity;
                            int local = sent % capacity;
                            if (buffers[page] == null)
                                buffers[page] = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                                    Math.Min(capacity, Feed.Total - page * capacity), QuestPackedSplatData.Stride);
                            int count = Math.Min(end - sent, capacity - local);
                            buffers[page].SetData(records, sent - start, local, count);
                            sent += count;
                            if (sent == end) Feed.Release();
                            if ((Time.realtimeSinceStartupAsDouble - started) * 1000 >= budgetMs)
                                return sent == Feed.Total;
                        }
                    }
                    return sent > 0 && sent == Feed.Total;
                }
            }

            internal GraphicsBuffer[] Take(QuestScenePackage verified, int expectedCapacity)
            {
                if (closed || buffers == null || verified?.Feed != Feed || verified.Centers.Length != sent ||
                    sent != Feed.Total || capacity != expectedCapacity)
                    throw new InvalidOperationException("Incomplete or mismatched packed transfer.");
                var result = buffers;
                buffers = null;
                closed = true;
                return result;
            }

            public void Dispose()
            {
                closed = true;
                if (buffers == null) return;
                foreach (var buffer in buffers) buffer?.Dispose();
                buffers = null;
            }
        }

        public QuestSplatRenderer(Material source, int originalCount, bool packed, QuestLodTree tree,
            long maxPageBytes = long.MaxValue, QuestScenePackage prepared = null, QuestDetailViews detailViews = null,
            QuestSplatHarmonics harmonics = null, PackedStage staged = null)
        {
            if ((staged == null) != (prepared?.Feed == null))
                throw new ArgumentException("Expected the matching packed transfer.", nameof(staged));
            if (prepared != null && (!packed || tree != null || originalCount != prepared.OriginalCount))
                throw new ArgumentException("Prepared scenes require their own packed LoD records.", nameof(prepared));
            if (harmonics != null && (prepared == null || originalCount != harmonics.Count ||
                prepared.ContentId != harmonics.ContentId))
                throw new ArgumentException("Directional colors require their matching scene.", nameof(harmonics));
            if (detailViews != null)
            {
                if (prepared == null || prepared.ContentId != detailViews.ContentId ||
                    originalCount != detailViews.OriginalCount)
                    throw new ArgumentException("Prepared views require their matching scene.", nameof(detailViews));
                this.detailViews = detailViews;
                detailCenters = prepared.Centers;
            }
            Packed = packed;
            LodActive = tree != null || prepared != null;
            if (originalCount <= 0) throw new ArgumentException("Expected a nonempty splat source.");
            int count = prepared?.Centers.Length ?? checked(originalCount + (tree == null ? 0 : tree.Proxies.Length));
            int stride = packed ? QuestPackedSplatData.Stride : 64;
            int capacity = RecordsPerPage(count, stride, Math.Min(maxPageBytes, SystemInfo.maxGraphicsBufferSize),
                SystemInfo.maxComputeBufferInputsVertex);
            pages = staged?.Take(prepared, capacity) ?? new GraphicsBuffer[1 + (count - 1) / capacity];
            try
            {
                if (harmonics != null) harmonicBuffer = new QuestHarmonicBuffer(harmonics, pages.Length > 1);
                preparing = prepared;
                if (prepared == null) upload = new Upload(originalCount, packed, tree, count);
                if (staged != null) uploaded = count;
                else
                    for (int i = 0; i < pages.Length; ++i)
                        pages[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                            Math.Min(capacity, count - i * capacity), stride);
                properties.SetBuffer(DataId, pages[0]);
                if (pages.Length > 1)
                {
                    properties.SetInteger(PageSizeId, capacity);
                    properties.SetBuffer(Page1Id, pages[1]);
                    // Bind every declared slot. No ID addresses the unused last page.
                    properties.SetBuffer(Page2Id, pages.Length == 3 ? pages[2] : pages[0]);
                }
                properties.SetInteger(OriginalCountId, originalCount);
                material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                SetShaderMode(material.shader);
                batchSize = Math.Min(MaxBatchSize, originalCount);
                properties.SetInteger(BatchSizeId, batchSize);
                quads = new Mesh { name = "SplatXR Quest quads", hideFlags = HideFlags.HideAndDontSave };
                BuildQuads(quads, batchSize);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // Fewer instances, in exactly the same transparent primitive order.
        // Store each slot in local Z. The shader uses XY only for the corners.
        private static void BuildQuads(Mesh mesh, int count)
        {
            var vertices = new Vector3[count * 4];
            var triangles = new int[count * 6];
            for (int i = 0; i < count; ++i)
            {
                int v = 4 * i, t = 6 * i;
                vertices[v] = new Vector3(-1, -1, i);
                vertices[v + 1] = new Vector3(1, -1, i);
                vertices[v + 2] = new Vector3(-1, 1, i);
                vertices[v + 3] = new Vector3(1, 1, i);
                triangles[t] = v;
                triangles[t + 1] = v + 2;
                triangles[t + 2] = v + 1;
                triangles[t + 3] = v + 2;
                triangles[t + 4] = v + 3;
                triangles[t + 5] = v + 1;
            }
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.UploadMeshData(true);
        }

        // Prepared scenes arrive in GPU order. Upload only whole records, never
        // cross a page, then drop the CPU copy of the packed data.
        internal bool PreparePackage(float budgetMs)
        {
            if (Ready) return true;
            if (preparing == null) throw new InvalidOperationException("No prepared scene.");
            using (PackMarker.Auto())
            {
                double started = Time.realtimeSinceStartupAsDouble;
                int capacity = pages[0].count;
                var records = preparing.Records;
                while (uploaded < preparing.Centers.Length)
                {
                    int local = uploaded % capacity;
                    int count = Math.Min(16384, Math.Min(records.Length - uploaded, capacity - local));
                    pages[uploaded / capacity].SetData(records, uploaded, local, count);
                    uploaded += count;
                    if (uploaded < records.Length && (Time.realtimeSinceStartupAsDouble - started) * 1000 >= budgetMs)
                        return false;
                }
                if (harmonicBuffer != null && !harmonicBuffer.Advance(properties, started, budgetMs))
                    return false;
                selection = preparing.Selection;
                preparing = null;
                return true;
            }
        }

        // A partial upload owns the same pages as the final draw. No camera
        // or selection worker can see its contents until all bounds are ready.
        public bool Prepare(QuestSplatBinary.View view, Vector3[] positions, Vector3[] colors,
            float[] opacities, Vector3[] covA, Vector3[] covB, float budgetMs)
        {
            if (Ready) return true;
            if (boundsJob != null)
            {
                if (!boundsJob.Result.IsCompleted) return false;
                selection = boundsJob.Result.GetAwaiter().GetResult();
                boundsJob = null;
                return true;
            }
            using (PackMarker.Auto())
            {
                if (!upload.Advance(pages, view, positions, colors, opacities, covA, covB, budgetMs))
                    return false;
            }
            boundsJob = upload.Job;
            if (boundsJob == null) selection = upload.Selection;
            upload = null;
            return Ready;
        }

        // The worker never references Upload, its source, or any GPU resource.
        private sealed class BoundsJob
        {
            public readonly Task<QuestSplatSelection> Result;
            private volatile bool discarded;

            public BoundsJob(QuestSplatSelection candidate)
            {
                Result = Task.Run(() =>
                {
                    while (!discarded)
                        if (candidate.BuildBounds(16)) return candidate;
                    return null;
                });
            }

            public void Discard()
            {
                discarded = true;
                // Observe a fault even when this renderer has been torn down.
                _ = Result.ContinueWith(t => { _ = t.Exception; },
                    System.Threading.CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        // Retain only managed arrays between steps. Reopen borrowed binary
        // slices and proxy spans locally on every call on the main thread.
        private sealed class Upload
        {
            private readonly int originalCount;
            private readonly QuestLodTree tree;
            private readonly QuestSplatData[] full;
            private readonly QuestPackedSplatData[] compact;
            private readonly Vector3[] centers;
            private readonly float[] radii;
            private readonly CellWeights weights;
            private int offset;
            public int Count => centers.Length;
            public BoundsJob Job { get; private set; }
            public QuestSplatSelection Selection { get; private set; }

            public Upload(int originalCount, bool packed, QuestLodTree tree, int count)
            {
                this.originalCount = originalCount;
                this.tree = tree;
                int chunk = Math.Min(16384, count);
                if (packed) compact = new QuestPackedSplatData[chunk];
                else full = new QuestSplatData[chunk];
                centers = new Vector3[count];
                radii = new float[count];
                if (tree != null) weights = new CellWeights(tree.Cells);
            }

            private void Store(int i, int j, in QuestSplatData record)
            {
                if (compact != null) compact[j] = new QuestPackedSplatData(record);
                else full[j] = record;
                centers[i] = record.CenterOpacity;
                radii[i] = record.Radius * (compact != null ? 1.001f : 1f);
                if (weights != null) weights.Add(QuestLodPlanner.Weight(record));
            }

            public bool Advance(GraphicsBuffer[] pages, QuestSplatBinary.View view, Vector3[] positions,
                Vector3[] colors, float[] opacities, Vector3[] covA, Vector3[] covB, float budgetMs)
            {
                bool sliced = budgetMs > 0 && float.IsFinite(budgetMs);
                double start = Time.realtimeSinceStartupAsDouble;
                int chunk = sliced ? 1024 : 16384;
                ReadOnlySpan<QuestSplatData> proxies = tree == null ? default : tree.Proxies;
                do
                {
                    if (offset < Count)
                    {
                        // Only the GPU write offset is page-local. Source IDs, cell
                        // weights, bounds and the transparent draw order stay global.
                        int capacity = pages[0].count;
                        int page = offset / capacity;
                        int local = offset - page * capacity;
                        GraphicsBuffer data = pages[page];
                        int length = Math.Min(chunk, data.count - local);
                        int originals = Math.Clamp(originalCount - offset, 0, length);
                        if (view.Count > 0)
                        {
                            for (int j = 0; j < originals; ++j)
                            {
                                int i = offset + j;
                                Store(i, j, view[tree == null ? i : tree.OriginalIds[i]]);
                            }
                        }
                        else
                        {
                            for (int j = 0; j < originals; ++j)
                            {
                                int i = offset + j;
                                int id = tree == null ? i : tree.OriginalIds[i];
                                Store(i, j, new QuestSplatData(positions[id], colors[id], opacities[id], covA[id], covB[id]));
                            }
                        }
                        for (int j = originals; j < length; ++j)
                            Store(offset + j, j, proxies[offset + j - originalCount]);
                        if (compact != null) data.SetData(compact, 0, local, length);
                        else data.SetData(full, 0, local, length);
                        offset += length;
                    }
                    else
                    {
                        Selection ??= new QuestSplatSelection(centers, radii, tree, weights?.Values, deferBounds: true);
                        if (sliced && tree != null)
                        {
                            Job = new BoundsJob(Selection);
                            return true;
                        }
                        if (Selection.BuildBounds(sliced ? 16 : int.MaxValue)) return true;
                    }
                }
                while (!sliced || (Time.realtimeSinceStartupAsDouble - start) * 1000 < budgetMs);
                return false;
            }
        }

        // The upload visits all original cells, then levels 1, 2 and 3 of
        // each cell in turn. Accumulate without a float scratch array per splat.
        internal sealed class CellWeights
        {
            private readonly QuestLodCell[] cells;
            private int index, level, remaining;
            private float sum;
            internal readonly Vector4[] Values;

            internal CellWeights(QuestLodCell[] cells)
            {
                this.cells = cells;
                Values = new Vector4[cells.Length];
                remaining = cells[0].Count;
            }

            internal void Add(float weight)
            {
                sum += weight;
                if (--remaining > 0) return;
                Values[index][level] = sum;
                sum = 0;
                if (level == 0)
                {
                    if (++index == cells.Length) { index = 0; level = 1; }
                }
                else if (++level == 4)
                {
                    if (++index == cells.Length) return;
                    level = 1;
                }
                remaining = cells[index].Size(level);
            }
        }

        internal enum Effect { Static, Disintegrate, Rain, Pulse, LocalPulse }

        private static Effect ShaderEffect(Shader shader)
        {
            switch (shader.name)
            {
                case DisintegrateShader: return Effect.Disintegrate;
                case RainShader: return Effect.Rain;
                case PulseShader: return Effect.Pulse;
                default: return Effect.Static;
            }
        }

        // Snapshot the full path, independent of effect time, stagger and loop phase.
        // Clipping and sorting run on a worker that must never read a material.
        internal readonly struct Motion
        {
            public readonly Effect Kind;
            private readonly Vector3 direction;
            private readonly float height, scale, streak;
            internal readonly Vector3 Offset, Extension;
            internal readonly float PulseAmplitude;
            // The local pulse changes both center and covariance. The two
            // tangential stretches are 1 + gain * (1-q)^2 and the radial
            // stretch is 1 + gain * (1-q) * (1-5q) for 0 <= q <= 1.
            // A twist rotates a center at most |gain| * (1-q)^2 radians.
            // Its shear is bounded by 4 * |gain| * q * (1-q), at most .2.
            // The same support and center bounds apply to both shapes.
            public float RadiusScale => Kind == Effect.LocalPulse ? 1.20001f :
                Kind == Effect.Pulse ? 1f + .3f * PulseAmplitude : Mathf.Max(1f, Mathf.Abs(scale));

            internal Motion(Effect kind, Vector3 rainDirection = default, float rainHeight = 0f,
                float rainScale = 1f, float streakLength = 0f, float pulseIntensity = 0f)
            {
                Kind = kind;
                PulseAmplitude = Mathf.Abs(pulseIntensity);
                direction = rainDirection;
                height = rainHeight;
                scale = rainScale;
                streak = streakLength;
                Vector3 unit = direction.sqrMagnitude > 1e-8f ? direction.normalized : Vector3.down;
                Offset = -height * unit;
                Extension = Mathf.Sqrt(8f) * streak * unit;
            }

            public static Motion Capture(Effect shader, Material source)
            {
                if (shader == Effect.Pulse && source.GetFloat(EffectActiveId) > 0.5f)
                    return new Motion(Effect.Pulse, pulseIntensity: source.GetFloat(InflationId));
                if (shader == Effect.Disintegrate &&
                    (source.GetFloat(EffectActiveId) > 0.5f || source.GetFloat(EffectTimeId) > 0f))
                    return new Motion(Effect.Disintegrate);
                if (shader == Effect.Rain && source.GetFloat(EffectActiveId) > 0.5f &&
                    source.GetFloat(EffectTimeId) < 1f)
                    return new Motion(Effect.Rain, source.GetVector(RainDirectionId), source.GetFloat(RainHeightId),
                        source.GetFloat(RainScaleId), source.GetFloat(StreakLengthId));
                return default;
            }

            // The offset is measured in local units AFTER _ScaleFactor. Use the
            // unscaled model here, including reflection and possible parent shear.
            // Max absolute row sum of M^T M bounds its largest eigenvalue.
            internal float PulsePadding(Matrix4x4 model)
            {
                if (Kind != Effect.Pulse && Kind != Effect.LocalPulse) return 0f;
                Vector3 x = model.GetColumn(0), y = model.GetColumn(1), z = model.GetColumn(2);
                float xy = Mathf.Abs(Vector3.Dot(x, y)), xz = Mathf.Abs(Vector3.Dot(x, z));
                float yz = Mathf.Abs(Vector3.Dot(y, z));
                float max = Mathf.Max(x.sqrMagnitude + xy + xz,
                    Mathf.Max(y.sqrMagnitude + xy + yz, z.sqrMagnitude + xz + yz));
                // max[x(1-x²)²] = 16/(25 sqrt(5)). The gain times
                // radius never exceeds .1 local units, even with live input.
                float reach = Kind == Effect.LocalPulse ? .02863f : .100001f * PulseAmplitude;
                return reach * Mathf.Sqrt(max);
            }

            public bool Matches(in Motion other) => Kind == other.Kind && PulseAmplitude == other.PulseAmplitude &&
                (Kind != Effect.Rain ||
                (direction.Equals(other.direction) && height == other.height && scale == other.scale && streak == other.streak));

            public void Expand(Plane[] planes)
            {
                if (Kind != Effect.Rain) return;
                // The center travels from Offset to zero and the streak can
                // extend on either side. Each world plane needs its own pad.
                for (int i = 0; i < planes.Length; ++i)
                {
                    Vector3 n = planes[i].normal;
                    planes[i].distance += Mathf.Max(0f, Vector3.Dot(n, Offset)) +
                        Mathf.Abs(Vector3.Dot(n, Extension));
                }
            }

            public void ApplyRain(Material target)
            {
                target.SetVector(RainDirectionId, direction);
                target.SetFloat(RainHeightId, height);
                target.SetFloat(RainScaleId, scale);
                target.SetFloat(StreakLengthId, streak);
            }
        }

        private enum PulseHistory { None, Save, Restore }
        private View beforePulse;
        private bool canRestorePulse;

        private struct View
        {
            public Matrix4x4 Matrix, Left, Right;
            public Vector3 Eye, CropMin, CropMax, Rotation;
            public Quaternion InverseCropRotation;
            public bool Stereo, Portal, Crop, Predicting, PreciseDistance, RefineDistance;
            public Motion Motion;
            public float Padding;
            public QuestLodView Lod;
            public int QualityRevision;
            public bool UsesLiveQuality => Lod.FillVisible || Lod.ExactDistance;
            public bool SameQuality(in View other) =>
                QualityRevision == other.QualityRevision && Lod.FillVisible == other.Lod.FillVisible &&
                Lod.ExactDistance == other.Lod.ExactDistance;
            public QuestDetailView Detail;
            public PulseHistory History;

            public bool CoversPulse(QuestLocalPulse pulse, float scale, bool keep, Plane[] scratch) =>
                !Crop && Detail == null &&
                (pulse.Inside(Left, Matrix, scale, keep, scratch) ||
                 (Stereo && pulse.Inside(Right, Matrix, scale, keep, scratch)));

            public bool CoversLiveGuard(QuestLocalPulse hit, float scale, Plane[] scratch)
            {
                if (Crop || Detail != null) return false;
                // The ordinary limits are guaranteed even for a predicted
                // turn. Do not rely on its additional, directional margin.
                Vector4 limits = default(QuestTurn).Limits(default, false);
                return hit.Inside(QuestTurn.Expand(Left, limits), Matrix, scale, false, scratch) ||
                    (Stereo && hit.Inside(QuestTurn.Expand(Right, limits), Matrix, scale, false, scratch));
            }

            public float TwistWeight(QuestLocalPulse pulse, float scale, Plane[] scratch)
            {
                if (Crop || Detail != null) return 0f;
                float left = pulse.Coverage(Left, Matrix, scale, true, scratch);
                if (!Stereo || left >= 1f) return left;
                return Mathf.Max(left, pulse.Coverage(Right, Matrix, scale, true, scratch));
            }

            // Matches accepts small movement for normal order reuse. A pulse
            // round trip requires exactly the same camera and allocation inputs.
            public bool SameStaticView(in View other) =>
                Matches(other) && Matrix.Equals(other.Matrix) && Eye.Equals(other.Eye) &&
                Left.Equals(other.Left) && Lod.Left.SameProjection(other.Lod.Left) &&
                (!Stereo || (Right.Equals(other.Right) && Lod.Right.SameProjection(other.Lod.Right))) &&
                Lod.HalfSize.Equals(other.Lod.HalfSize);

            // Both current frusta have already been checked. Turning in
            // place and cap changes that select the same IDs leave sort keys intact.
            public bool SamePrepared(in View other, bool allowHold, double elapsed) =>
                SameQuality(other) && Detail != null && Detail == other.Detail && Matrix.Equals(other.Matrix) &&
                (Eye.Equals(other.Eye) || (allowHold &&
                    Detail.CanHoldOrder(Eye - other.Eye, ((Vector3)Matrix.GetColumn(0)).magnitude, elapsed)));

            // The previously published live fallback is for a small step only.
            // Check both eyes relative to the camera, including clip and offsets.
            public bool CanCover(in View next, float radius, float direction = .07f)
            {
                if (Crop || Portal || Motion.Kind != Effect.Static || Matrix != next.Matrix ||
                    !SameLimits(next)) return false;
                float scale = ((Vector3)Matrix.GetColumn(0)).magnitude;
                float limit = Mathf.Max(.25f, Mathf.Min(.5f, 2 * radius * scale));
                return Nearby(next, limit, direction, .005f);
            }

            // During a handoff, avoid replacing coverage with a result for a
            // different location. Allow normal head and object motion between
            // submission and completion, even with prediction enabled.
            public bool CanFinishTransition(in View next) =>
                SameLimits(next) && Nearby(next, .5f, .25f, .25f) &&
                Similar(Matrix, next.Matrix, Vector3.zero, Vector3.zero, .25f, .5f);

            private bool SameLimits(in View next) =>
                SameQuality(next) && Stereo == next.Stereo && Portal == next.Portal && Motion.Kind == next.Motion.Kind &&
                Lod.SplatBudget == next.Lod.SplatBudget && Lod.PixelBudget == next.Lod.PixelBudget &&
                Lod.Near == next.Lod.Near && Lod.Far == next.Lod.Far &&
                Crop == next.Crop && (!Crop || (CropMin == next.CropMin && CropMax == next.CropMax && Rotation == next.Rotation));

            private bool Nearby(in View next, float limit, float direction, float offset) =>
                (Eye - next.Eye).sqrMagnitude <= limit * limit &&
                Similar(Left, next.Left, Eye, next.Eye, direction, offset) &&
                (!Stereo || Similar(Right, next.Right, Eye, next.Eye, direction, offset));

            private static bool Similar(in Matrix4x4 a, in Matrix4x4 b, Vector3 p, Vector3 q,
                float direction, float offset)
            {
                for (int i = 0; i < 4; ++i)
                {
                    Vector4 row = a.GetRow(i), next = b.GetRow(i);
                    Vector3 x = row, y = next;
                    if (!((x - y).sqrMagnitude <= direction * direction * x.sqrMagnitude &&
                        Mathf.Abs((row.w + Vector3.Dot(x, p)) - (next.w + Vector3.Dot(y, q))) <= offset))
                        return false;
                }
                return true;
            }

            public bool Matches(in View other) =>
                Detail == null && other.Detail == null && Matrix == other.Matrix && Left == other.Left && Right == other.Right &&
                Eye == other.Eye && Stereo == other.Stereo && Portal == other.Portal && Padding == other.Padding &&
                Motion.Matches(other.Motion) &&
                // A turn can cross the same pose twice with opposite velocities.
                !Predicting && !other.Predicting && PreciseDistance == other.PreciseDistance &&
                RefineDistance == other.RefineDistance && SameQuality(other) &&
                Lod.SplatBudget == other.Lod.SplatBudget && Lod.PixelBudget == other.Lod.PixelBudget &&
                Lod.PeripheralReduction == other.Lod.PeripheralReduction &&
                Lod.PrioritizeLocalDetail == other.Lod.PrioritizeLocalDetail &&
                Lod.StabilizeLod == other.Lod.StabilizeLod &&
                Lod.SkipPixelEstimate == other.Lod.SkipPixelEstimate &&
                Lod.HalfSize == other.Lod.HalfSize && Lod.Near == other.Lod.Near && Lod.Far == other.Lod.Far &&
                Crop == other.Crop && (!Crop || (CropMin == other.CropMin && CropMax == other.CropMax && Rotation == other.Rotation));
        }

        // Called only when queuing a new selection. The history is valid across
        // exactly one pulse order, with no view, policy or budget change. A second
        // order during movement invalidates it. Only the worker touches the levels.
        private PulseHistory PlanPulse(in View next)
        {
            bool saved = canRestorePulse;
            canRestorePulse = false;
            if (!LodActive || !hasView || !HasOrder || TemporaryCoverage || requireLive ||
                next.Crop || next.Portal || !next.Lod.StabilizeLod || next.Detail != null ||
                (detailViews != null && AllowDetailViews)) return PulseHistory.None;
            if (saved && next.Motion.Kind == Effect.Static && next.SameStaticView(beforePulse))
                return PulseHistory.Restore;
            if ((next.Motion.Kind != Effect.Pulse && next.Motion.Kind != Effect.LocalPulse) ||
                lastView.Motion.Kind != Effect.Static ||
                lastView.Detail != null) return PulseHistory.None;
            // Another pulse can supersede an already completed restore before
            // that static order is displayed. The worker has restored its
            // own input history even if the visible order is still pulsing.
            if (publishedView.Motion.Kind != Effect.Static && lastView.History != PulseHistory.Restore)
                return PulseHistory.None;
            var atRest = next;
            atRest.Motion = default;
            atRest.Padding = lastView.Padding;
            if (!atRest.SameStaticView(lastView)) return PulseHistory.None;
            beforePulse = lastView;
            canRestorePulse = true;
            return PulseHistory.Save;
        }

        internal static void SetFieldFrame(MaterialPropertyBlock properties, in QuestSplatField field,
            Vector4 eye, in Matrix4x4 localToWorld)
        {
            properties.SetVector(WingRootId, Vector4.zero);
            properties.SetVector(FieldOriginId, field.Origin);
            properties.SetVector(MotionGridId, field.MotionGrid);
            properties.SetVector(FieldSignalId, field.Signal);
            properties.SetVector(FieldClockId, field.Clock);
            properties.SetVector(FieldCoolId, field.Cool);
            properties.SetVector(FieldMidId, field.Mid);
            properties.SetVector(FieldWarmId, field.Warm);
            properties.SetVector(FieldEyeId, eye);
            properties.SetVector(QuietId, field.QuietAxis(localToWorld));
        }

        // Field variants have two optional radial hits. Always overwrite their uniforms,
        // including the frame following a two-handed hit, to avoid replaying stale values.
        private void BindField(in QuestSplatField field, Vector4 eye, Vector4 shift,
            float scale, bool first, bool second, in View view)
        {
            SetFieldFrame(properties, field, eye, view.Matrix);
            properties.SetVector(FieldShiftId, shift);
            // Use one current frustum for both eyes. A pending visibility
            // update must not freeze the edge fade and then change the motion
            // when the same IDs arrive. Keep radial distance at the sort eye.
            Matrix4x4 clip = view.Left;
            if (view.Stereo)
                for (int i = 0; i < 16; ++i) clip[i] = (clip[i] + view.Right[i]) * .5f;
            properties.SetMatrix(FieldClipId, clip * view.Matrix * Matrix4x4.Scale(Vector3.one / scale));
            if (!first)
            {
                properties.SetVector(LocalPulseId, Vector4.zero);
                properties.SetFloat(LocalGainId, 0f);
                properties.SetVector(HitTintId, Vector4.zero);
            }
            if (!second)
            {
                properties.SetVector(SecondPulseId, Vector4.zero);
                properties.SetFloat(SecondGainId, 0f);
                properties.SetVector(SecondTintId, Vector4.zero);
            }
        }

        public void Render(Camera camera, Material source, Transform transform, float interval, float padding,
            bool crop, Vector3 cropMin, Vector3 cropMax, Vector3 rotation, int splatBudget, float pixelBudget,
            QuestTurnMode turnMode = QuestTurnMode.Standard, bool trimEdges = false, float backdropStart = 0f,
            float peripheralPriority = 1f, bool denseProxies = false, bool preciseDistance = false,
            Camera portalLeft = null, Camera portalRight = null, bool prioritizeLocalDetail = false, bool submit = true,
            QuestDisplayTiming timing = default, bool skipPixelEstimate = false, bool filterThinSplats = false,
            bool stabilizeLod = false, int filterReferenceHeight = 0, bool correctSplatShape = false,
            Shader scanComposite = null, bool queuePortal = false, bool matchViewFilter = false,
            QuestSplatColor gameColor = default, QuestLocalPulse gamePulse = default, int isolatedScanSide = 0,
            QuestLocalPulse secondPulse = default, bool blendLod = false, QuestLocalPulse pulseRegion = default,
            bool blendLodFallback = false, bool refineDistance = false, bool blendOriginals = false)
        {
            var probe = scanProbe?.Take(Time.frameCount);
            UsingDirectionalColors = false;
            UsingSphereShadow = false;
            UsingLocalPulse = false;
            if (!Ready) { scanPass?.Detach(); portalCommands?.Detach(); return; }
            BeginOrderFrame();
            groupSlot?.Group.BeforeMemberUpdate(groupSlot);
            if (LastSubmission.InFrame(Time.frameCount))
            {
                scanPass?.Detach();
                portalCommands?.Detach();
            }
            bool pair = portalLeft != null && portalRight != null;
            if (!pair || !queuePortal) portalCommands?.Detach();
            Matrix4x4 model = StartPlacement == null ? transform.localToWorldMatrix : StartPlacement.Matrix;
            if (gameColor.Field.IsPassage)
            {
                // A loading transition owns the scan and its light. Suppress
                // stale radial, twist or grade values before selecting a pose.
                gamePulse = secondPulse = pulseRegion = default;
                gameColor = default(QuestSplatColor).WithField(gameColor.Field);
            }
            if (secondPulse.Armed &&
                !QuestLocalPulse.TryPair(ref gamePulse, ref secondPulse, hasDualKeyword && supportsHitColor))
                secondPulse = default;
            bool localPulse = baseShader && Packed && gamePulse.Armed;
            bool dual = localPulse && secondPulse.Armed && hasDualKeyword;
            bool twist = localPulse && gamePulse.IsTwist;
            float materialScale = source.GetFloat(ScaleId);
            var motion = Motion.Capture(shaderEffect, source);
            var view = new View
            {
                Matrix = model * Matrix4x4.Scale(Vector3.one * materialScale),
                Eye = camera.transform.position, Stereo = pair || camera.stereoEnabled, Portal = pair,
                Motion = motion,
                Padding = Mathf.Max(0, padding) + motion.PulsePadding(model) +
                    (motion.Kind == Effect.Disintegrate ? DisintegratePadding : 0f),
                PreciseDistance = preciseDistance,
                // The merged scan order uses the existing 16-bit buckets.
                RefineDistance = preciseDistance && refineDistance && groupSlot == null,
                Crop = crop, CropMin = cropMin, CropMax = cropMax, Rotation = rotation
            };
            int height = LodActive ? camera.scaledPixelHeight : 0;
            int width = LodActive ? camera.scaledPixelWidth : 0;
            // Track every pose, even if a worker owns the previous snapshot.
            // Publishing the last unpredicted view after a stop must also count
            // as a change when the camera matrices haven't moved again.
            QuestTurn hint = default;
            if (sampledStereo != view.Stereo) turnTracker = default;
            sampledStereo = view.Stereo;
            if (turnMode != QuestTurnMode.Standard && LodActive && !camera.orthographic)
            {
                var turn = turnTracker.Sample(camera, Time.realtimeSinceStartupAsDouble, camera.transform.rotation);
                interval = turn.Interval(interval);
                hint = turn.DetailHint(turnMode);
                view.Predicting = hint.Predicting;
            }
            else turnTracker = default;
            Matrix4x4 lp = default, rp = default;
            if (pair)
            {
                // One selection in the union of the two actual offscreen frusta.
                lp = portalLeft.projectionMatrix;
                rp = portalRight.projectionMatrix;
                view.Left = lp * portalLeft.worldToCameraMatrix;
                view.Right = rp * portalRight.worldToCameraMatrix;
                if (LodActive)
                {
                    width = portalLeft.targetTexture.width;
                    height = portalLeft.targetTexture.height;
                    view.Lod.Left = new QuestLodEye(view.Left, lp, hint);
                    view.Lod.Right = new QuestLodEye(view.Right, rp, hint);
                }
            }
            else if (view.Stereo)
            {
                lp = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
                rp = camera.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right);
                view.Left = lp * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                view.Right = rp * camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
                if (LodActive)
                {
                    int eyeHeight = UnityEngine.XR.XRSettings.eyeTextureHeight;
                    if (eyeHeight > 0) height = eyeHeight;
                    int eyeWidth = UnityEngine.XR.XRSettings.eyeTextureWidth;
                    if (eyeWidth > 0) width = eyeWidth;
                    view.Lod.Left = new QuestLodEye(view.Left, lp, hint);
                    view.Lod.Right = new QuestLodEye(view.Right, rp, hint);
                }
            }
            else
            {
                view.Left = camera.cullingMatrix;
                if (LodActive)
                {
                    lp = camera.projectionMatrix;
                    view.Lod.Left = new QuestLodEye(view.Left, lp, hint);
                }
            }
            // A global support expansion changes the cost of distant cells
            // and can displace visible detail at the very first beat. Preserve
            // the static live plan when one eye contains every affected center.
            bool canReuse = localPulse && !twist && LodActive && motion.Kind == Effect.Static &&
                (detailViews == null || !AllowDetailViews);
            bool insideFirst = canReuse && view.CoversPulse(gamePulse, materialScale, keepInteriorPulse, pulsePlanes);
            bool insideSecond = dual && canReuse &&
                view.CoversPulse(secondPulse, materialScale, keepInteriorPulse, pulsePlanes);
            bool interior = insideFirst && (!dual || insideSecond);
            // A second target can ask for expansion without revoking
            // the padded live coverage of the first one (in either slot).
            if (canReuse && hasView && lastView.Motion.Kind == Effect.LocalPulse &&
                pulseRegion.Contains(gamePulse) && (!dual || pulseRegion.Contains(secondPulse)))
            {
                // A short hit can fit on screen even when the resting focus
                // crosses an edge. Don't drop and rebuild its expanded order
                // on every beat. Release it once the focus itself fits.
                keepInteriorPulse = view.CoversPulse(pulseRegion, materialScale, keepInteriorPulse, pulsePlanes);
                interior &= keepInteriorPulse;
            }
            else keepInteriorPulse = insideFirst || insideSecond;
            var drawMotion = localPulse ? new Motion(Effect.LocalPulse) : motion;
            float drawPadding = localPulse ? view.Padding + drawMotion.PulsePadding(model) : view.Padding;
            // Twist stays on live static selection. At the edge the effect
            // fades out instead of changing the selected detail or the order.
            if (localPulse && !interior && !twist)
            {
                view.Motion = motion = drawMotion;
                view.Padding = drawPadding;
            }
            int applicationCap = splatBudget;
            if (LodActive)
            {
                view.Lod.HalfSize = new Vector2(width * 0.5f, height * 0.5f);
                view.Lod.Near = camera.nearClipPlane;
                view.Lod.Far = camera.farClipPlane;
                if (pair)
                {
                    // Portal projection matrices can override the serialized clip planes.
                    var l = lp.decomposeProjection;
                    var r = rp.decomposeProjection;
                    view.Lod.Near = Mathf.Min(l.zNear, r.zNear);
                    view.Lod.Far = Mathf.Max(l.zFar, r.zFar);
                }
                if (timing.Enabled && (splatBudget > 0 || pixelBudget > 0))
                {
                    int frame = Time.frameCount;
                    bool matchingDraw = HasOrder && !TemporaryCoverage && LastSubmission.InFrame(unchecked(frame - 1)) &&
                        LastSubmission.Order == orderVersion &&
                        AppliedSplatBudget == feedback.Limit(splatBudget) &&
                        AppliedPixelBudget == feedback.LimitPixels(pixelBudget);
                    feedback.Sample(frame, timing.GpuSeconds, timing.RefreshHz, matchingDraw);
                    splatBudget = feedback.Limit(splatBudget);
                    pixelBudget = feedback.LimitPixels(pixelBudget);
                }
                else feedback = default;
                view.Lod.SplatBudget = splatBudget;
                view.Lod.PixelBudget = pixelBudget;
                view.Lod.SkipPixelEstimate = skipPixelEstimate && pixelBudget <= 0f;
                view.Lod.PrioritizeLocalDetail = prioritizeLocalDetail;
                view.Lod.StabilizeLod = stabilizeLod;
                if (!camera.orthographic && peripheralPriority >= 0.1f && peripheralPriority < 1f)
                    view.Lod.PeripheralReduction = 1f - peripheralPriority;
            }

            // Keep the new policies local to one count-limited live scan.
            // Detail, bridges and reserves keep their own stable order format.
            bool eligible = (requestFillVisible || requestExactDistance || activeFillVisible ||
                activeExactDistance || (HasOrder && publishedView.UsesLiveQuality)) &&
                LodActive && Packed && baseShader && source.shader == material.shader && groupSlot == null &&
                portalLeft == null && portalRight == null && !queuePortal && !camera.orthographic &&
                !crop && backdropStart <= 0f && denseProxies && trimEdges && view.PreciseDistance &&
                view.Lod.StabilizeLod && view.Lod.SkipPixelEstimate && view.Lod.SplatBudget > 0 &&
                (detailViews == null || !AllowDetailViews) && displayedDetail == null && !requireLive &&
                reserve == null && !TemporaryCoverage && !gameColor.Field.IsPassage &&
                (motion.Kind == Effect.Static || motion.Kind == Effect.LocalPulse);
            view.Lod.FillVisible = eligible && requestFillVisible;
            view.Lod.ExactDistance = eligible && requestExactDistance && view.RefineDistance && selection.CanSortExact;
            SetLiveQuality(view, eligible);
            view.QualityRevision = qualityRevision;

            // Only prepared, intact proxy ranges in the live order qualify.
            // Music colors, interior hits and base-shader motion keep their
            // normal response. Do not mix across a different projection.
            var blendPose = default(QuestLodBlend.Pose);
            if (blendLod && supportsBlend && selection.CanBlend && Packed && !pair && !crop &&
                !camera.orthographic && denseProxies && trimEdges && preciseDistance && stabilizeLod &&
                splatBudget > 0 && view.Lod.SkipPixelEstimate && backdropStart <= 0f &&
                (detailViews == null || !AllowDetailViews) && !requireLive && reserve == null &&
                displayedDetail == null && (motion.Kind == Effect.Static || motion.Kind == Effect.LocalPulse))
            {
                var localLeft = view.Left * view.Matrix;
                blendPose = new QuestLodBlend.Pose(localLeft, view.Stereo ? view.Right * view.Matrix : localLeft,
                    lp, view.Stereo ? rp : lp, view.Lod.Near, view.Lod.Far, blendLodFallback);
            }
            // If a lowered target consumes the spare space, evict outgoing
            // IDs immediately. The clean order keeps the usual update policy.
            bool useCascade = blendPose.Valid && blendOriginals && view.RefineDistance &&
                selection.CanCascade && CanTag(source, scanComposite);
            if (!blendPose.Valid || (mixEnabled && (cascading != useCascade ||
                (OutgoingCount > 0 && orderCount > splatBudget))))
                StopBlend();
            if (blendPose.Valid && !mixEnabled)
            {
                cascading = useCascade;
                if (cascading) cascade ??= selection.CreateCascade();
                else blend ??= selection.CreateBlend();
                mixEnabled = true;
                // Schedule a baseline even if a plain request is still in flight.
                // Keep its immutable inputs intact until completion.
                hasView = false;
            }

            // An idle effect uses the same static positions and covariance. A
            // paused disintegration can still be displaced. Conversely, Grow,
            // Reveal and finished Rain may have static sort keys while active.
            bool effectMaterial = detailViews != null && AllowDetailViews && detailEffect != null &&
                source.shader == detailEffect;
            bool stationary = (baseShader && !localPulse) || (effectMaterial && motion.Kind == Effect.Static &&
                source.GetFloat(EffectActiveId) <= .5f);
            // Complete one live selection before preparing detail. The library
            // can then switch scenes even while the head keeps moving.
            bool displayedValid = false, nearTurnLimit = false;
            if (detailViews != null && HasOrder && !requireLive && AllowDetailViews && stationary && !pair && !crop &&
                !camera.orthographic && preciseDistance && denseProxies && trimEdges && backdropStart <= 0f &&
                pixelBudget <= 0f && source.GetFloat(TransparencyId) == 1f)
                view.Detail = QuestDetailMatch.Find(detailViews, view.Matrix, view.Eye, view.Left, view.Right,
                    view.Stereo, view.Lod.Near, view.Lod.Far, splatBudget, displayedDetail, out displayedValid, out nearTurnLimit);

            // If a teleport leaves both the prepared region and the previous
            // live view, use a complete proxy level for this scan. The
            // small, prepacked array belongs to the main thread after the
            // first detail publication. The live worker uses separate storage.
            bool canPauseEffect = shaderEffect == Effect.Pulse || shaderEffect == Effect.Disintegrate;
            bool CanDrawCoarse() => !pair && !crop && !camera.orthographic &&
                (stationary || localPulse || canPauseEffect || (effectMaterial && shaderEffect == Effect.Static)) &&
                denseProxies && trimEdges && backdropStart <= 0f && pixelBudget <= 0f &&
                source.GetFloat(TransparencyId) == 1f && coarseOrder != null &&
                // The temporary order is excluded from feedback. Respect the
                // application limit even if the current adaptive target could
                // no longer cover the whole scene at the coarsest level.
                (applicationCap <= 0 || coarseOrder.Count <= applicationCap);
            void UseCoverage()
            {
                if (!CanDrawCoarse())
                {
                    ClearOrder();
                    return;
                }
                double begin = Time.realtimeSinceStartupAsDouble;
                int count = coarseOrder.Sort(view.Matrix, view.Eye);
                var coverage = view;
                coverage.Lod.SplatBudget = applicationCap;
                coverage.Motion = default;
                SetOrder(coverage, count, (float)((Time.realtimeSinceStartupAsDouble - begin) * 1000),
                    begin, coarseOrder.Order);
            }

            // Enter with a detail worker or no worker. Only reuse a completed
            // live result, never a buffer being filled by the reserve.
            void ReturnToLive()
            {
                view.Detail = null;
                hasView = false;
                if (requireLive) return;
                requireLive = true;
                transitionRadius = displayedDetail?.Radius ?? 0f;
                if (liveCount > 0 && liveView.CanCover(view, transitionRadius))
                {
                    if (displayedDetail != null)
                        SetOrder(liveView, liveCount, liveMs, liveStarted,
                            saved: compacted.Ids != null ? compacted : reserve != null ? held : default);
                }
                else UseCoverage();
            }

            if (reserve != null && reserve.IsCompleted)
            {
                liveCount = reserve.GetAwaiter().GetResult();
                compacted = default;
                reserve = null;
                // Do not retain oversized storage from a previous unlimited draw.
                if (held.Ids != null && held.Ids.Length > QuestDetailViews.MaxPerView) held = default;
                liveView = reserveView;
                liveMs = reserveMs;
                liveStarted = reserveStarted;
                if (requireLive && liveCount > 0 && liveView.CanCover(view, transitionRadius))
                    SetOrder(liveView, liveCount, liveMs, liveStarted);
            }
            if (TemporaryCoverage && !CanDrawCoarse()) ClearOrder();
            if (requireLive && HasOrder && !TemporaryCoverage && !liveView.CanCover(view, transitionRadius))
                UseCoverage();
            // A GPU timing adjustment is a target for the next order. The
            // explicit application cap and the current camera checks are hard.
            // Keep the published buffer while the worker sorts a cheaper list
            // for the same pose. Feedback pauses until that order is drawn.
            bool changingLevel = displayedDetail != null && !displayedValid &&
                displayedDetail.Count <= applicationCap && displayedDetail.SameCapture(view.Detail);
            // The previous view may expire between scheduling and polling its
            // successor. Find already validated the new list against both eyes
            // and the current cap. Publish that exact result before falling back.
            bool completed = pending != null && pending.IsCompleted;
            bool readySuccessor = completed && lastView.SameQuality(view) &&
                view.Detail != null && lastView.Detail == view.Detail;
            bool bridged = false;
            bool cancelledExpansion = false;
            if (displayedDetail != null && !displayedValid && !changingLevel && !readySuccessor)
            {
                // A fast turn can leave no overlap in which to queue a sort.
                // Keep the new membership with its capture order only until
                // the worker sorts at the actual eye. Never reuse the old IDs.
                var transition = detailViews.TransitionOrder(view.Detail, view.Matrix, view.Eye);
                if (transition == null) ReturnToLive();
                else
                {
                    SetOrder(view, transition.Length, 0, Time.realtimeSinceStartupAsDouble, transition: transition);
                    bridged = true;
                    if (pending == null) hasView = false;
                }
            }

            if (completed)
            {
                int count = pending.GetAwaiter().GetResult();
                pending = null;
                if (lastView.Detail == null)
                {
                    if (view.Lod.ExactDistance) ExactScratchBytes = selection.ExactScratchBytes;
                    else if (lastView.Lod.ExactDistance || ExactScratchBytes != 0) ReleaseExact();
                }
                var completedBlend = pendingBlend;
                var completedCascade = pendingCascade;
                pendingBlend = null;
                pendingCascade = null;
                int outgoing = completedCascade?.Extras ?? completedBlend?.Extras ?? 0;
                bool accepted = false;
                // Once detail views are enabled, a finished live order still
                // covers the same view until the first prepared list arrives.
                // Keep its clean IDs even if there were no outgoing proxies
                // in the previously displayed list. Never restore stale masks.
                if (cancelBlend && !mixEnabled && detailViews != null && AllowDetailViews && !requireLive && !bridged &&
                    (completedCascade?.Finished ?? completedBlend?.Finished ?? false) &&
                    count > outgoing && count - outgoing <= splatBudget && lastView.CanCover(view, 0f))
                {
                    if (completedCascade != null)
                    {
                        count = selection.DropOutgoing(completedCascade, count);
                        cascade.Discard();
                        completedCascade = null;
                    }
                    else
                    {
                        count = selection.DropOutgoing(completedBlend, count);
                        blend.Discard();
                        completedBlend = null;
                    }
                }
                bool liveMix = completedCascade != null || completedBlend != null;
                // A job that fitted a previous request can exceed the new
                // application cap even with no outgoing proxies. A current
                // minimum-coverage request may exceed its cap by design.
                bool staleLimit = applicationCap > 0 && count > applicationCap &&
                    (lastView.Lod.SplatBudget <= 0 || lastView.Lod.SplatBudget > applicationCap);
                if (!lastView.SameQuality(view) || (lastView.UsesLiveQuality && staleLimit))
                {
                    // Including A -> B -> A before the first task joined. A
                    // superseded job cannot become the fallback or the new seed.
                    hasView = canRestorePulse = false;
                    if (lastView.Detail == null)
                    {
                        cancelledExpansion = true;
                        InvalidateWorkerFallback();
                    }
                }
                else if (liveMix && (cancelBlend || !mixEnabled || staleLimit || (outgoing > 0 && count > splatBudget) ||
                    (completedCascade != null ? !cascading || !cascade.CanPublishAt(Time.frameCount)
                                              : cascading || !blend.CanPublishAt(Time.frameCount))))
                {
                    // A publication can arrive after a mode change, an
                    // unsubmitted quarter or a reduction in available space.
                    hasView = false;
                }
                else if (bridged)
                {
                    // This job was for a different list. Schedule the current
                    // one below instead of uploading two orders in one frame.
                    hasView = false;
                }
                else if (lastView.Detail != null && lastView.Detail != view.Detail)
                {
                    // Evaluate the next pose relative to the list we publish.
                    // Reusing the previous preference here can start a loop
                    // between overlapping views even when the head has stopped.
                    bool valid = false;
                    QuestDetailView next = null;
                    if (view.Detail != null)
                        next = QuestDetailMatch.Find(detailViews, view.Matrix, view.Eye, view.Left, view.Right,
                            view.Stereo, view.Lod.Near, view.Lod.Far, splatBudget, lastView.Detail, out valid);
                    if (valid)
                    {
                        SetOrder(lastView, count, workerMs, startedAt);
                        view.Detail = next;
                    }
                    else if (changingLevel || displayedValid) hasView = false;
                    else ReturnToLive();
                }
                else if (requireLive && !lastView.CanFinishTransition(view))
                {
                    // A second jump or limit change overtook the live job.
                    // Retry immediately without touching the displayed buffer.
                    hasView = false;
                }
                else if (lastView.Motion.Kind == Effect.LocalPulse && motion.Kind == Effect.Static &&
                    HasOrder && !requireLive && !TemporaryCoverage && publishedView.Detail == null &&
                    (publishedView.SameStaticView(view) || (view.Detail == null && publishedView.CanCover(view, 0))))
                {
                    // The game cancelled arming, or moved its target back inside,
                    // before that order reached the GPU. Keep a usable static draw
                    // even if the viewer moved slightly. The worker has overwritten
                    // its CPU order and can no longer serve as a live fallback.
                    cancelledExpansion = true;
                    InvalidateWorkerFallback();
                    // Motion mismatch below still schedules the static restore.
                }
                else if (motion.Kind == Effect.Static || lastView.Motion.Kind == motion.Kind)
                {
                    if (detailViews != null && lastView.Detail == null)
                    {
                        requireLive = false;
                        compacted = default;
                        liveView = lastView;
                        liveCount = count;
                        liveStarted = startedAt;
                        liveMs = workerMs;
                    }
                    accepted = liveMix;
                    SetOrder(lastView, count, workerMs, startedAt, acceptBlend: accepted,
                        tagged: completedCascade != null && outgoing > 0);
                }
                if (liveMix && !accepted)
                {
                    if (completedCascade != null) cascade.Discard();
                    else blend.Discard();
                    InvalidateWorkerFallback();
                }
            }

            // A cap inside the current tier needs no GPU order upload. Match
            // feedback to the new cap even if an earlier job just completed.
            // Find has already checked the ID count and both frusta. A cheaper
            // sibling must still finish before acknowledging its budget.
            if (displayedDetail != null && displayedDetail == view.Detail)
                AppliedSplatBudget = view.Lod.SplatBudget;

            double now = Time.realtimeSinceStartupAsDouble;
            double elapsed = now - startedAt;
            bool allowHold = ReuseNearbyDetailOrder && displayedDetail != null && displayedDetail == view.Detail;
            if (pending == null && (view.Detail != null || reserve == null) &&
                (!hasView || !view.SameQuality(lastView) || view.Detail != lastView.Detail || !motion.Matches(lastView.Motion) ||
                (elapsed >= interval && !view.SamePrepared(lastView, allowHold, elapsed) && !view.Matches(lastView))))
            {
                // Plane arrays and lastView are immutable for the duration of one task.
                // The worker never touches a camera, material, mesh or graphics buffer.
                if (view.Detail == null)
                {
                    ExtractPlanes(view.Left, left, hint.Limits(lp, false), motion);
                    if (view.Stereo) ExtractPlanes(view.Right, right, hint.Limits(rp, false), motion);
                }
                startedAt = now;
                view.InverseCropRotation = crop ? Quaternion.Inverse(Quaternion.Euler(rotation)) : Quaternion.identity;
                view.History = PlanPulse(view);
                // An exact replay needs the inputs to the last static sort.
                // A moving camera needs its output instead. Consider kept
                // these levels in Previous even for cells outside the mask.
                view.Lod.DiscardLastLevels = cancelledExpansion && view.History != PulseHistory.Restore;
                lastView = view;
                hasView = true;
                cancelBlend = false;
                bool prepareMix = mixEnabled && view.Detail == null;
                bool visible = submit && SubmittedCount > 0;
                pendingBlend = prepareMix && !cascading
                    ? blend.Capture(blendPose, splatBudget, Time.frameCount, visible) : null;
                pendingCascade = prepareMix && cascading
                    ? cascade.Capture(blendPose, splatBudget, Time.frameCount, visible) : null;
                pending = Task.Run(Select);
            }

            // Once prepared details are visible, refresh a stale live fallback
            // in parallel. The detail sorter never reads the live planes,
            // planner or order. Do not refresh for small head movements.
            if (displayedDetail != null && view.Detail != null && reserve == null &&
                (pending == null || lastView.Detail != null))
            {
                bool covered = liveView.CanCover(view, view.Detail.Radius);
                // Near the angular boundary, refresh after ~2.9 degrees instead
                // of waiting for the ~4 degree reuse limit. Never relax reuse.
                bool early = covered && nearTurnLimit && liveCount > 0 &&
                    liveCount <= QuestDetailViews.MaxPerView && !liveView.CanCover(view, view.Detail.Radius, .05f);
                if (!covered || early)
                {
                    if (!early)
                    {
                        compacted = default;
                        liveCount = 0;
                    }
                    else if (compacted.Ids == null) held = new HeldOrder(selection, held.Ids);
                    reserveView = view;
                    reserveView.Detail = null;
                    ExtractPlanes(view.Left, left, hint.Limits(lp, false), motion);
                    if (view.Stereo) ExtractPlanes(view.Right, right, hint.Limits(rp, false), motion);
                    reserveStarted = now;
                    reserve = Task.Run(PrepareReserve);
                }
            }

            // Rain starts fully transparent. Never show the completed model
            // while waiting for the first order that covers the fall path.
            // Keep the order for the next visible frame, even when paused at zero.
            hideOrder = motion.Kind == Effect.Rain &&
                (publishedView.Motion.Kind != Effect.Rain || source.GetFloat(EffectTimeId) <= 0f);
            if (!submit || (SubmittedCount == 0 && (groupSlot == null || !HasOrder || hideOrder)))
            {
                scanPass?.Detach();
                portalCommands?.Detach();
                return;
            }
            using (DrawMarker.Auto())
            {
                // Keep the source asset and its keyword state intact, including in Play Mode.
                PreserveDirectMaterial();
                material.CopyPropertiesFromMaterial(source);
                // Keep the last complete order. Time and color remain live. If the
                // rain path changes every frame, draw the path covered by that order
                // until the worker publishes the next one, without starving updates.
                // A complete static order can bridge a change to pulse or
                // disintegration. Apply the effect only to its live order.
                if ((TemporaryCoverage && canPauseEffect) ||
                    (motion.Kind == Effect.Disintegrate && motion.Kind != publishedView.Motion.Kind))
                {
                    material.SetFloat(EffectActiveId, 0f);
                    material.SetFloat(EffectTimeId, 0f);
                    motion = default;
                }
                else if (motion.Kind == Effect.Pulse && motion.PulseAmplitude > publishedView.Motion.PulseAmplitude)
                {
                    // A previous order may not cover a larger swing. Keep the
                    // phase live, limiting only our private copy until publication.
                    float limit = publishedView.Motion.PulseAmplitude;
                    material.SetFloat(InflationId, Mathf.Clamp(source.GetFloat(InflationId), -limit, limit));
                }
                else if (motion.Kind == Effect.Rain && !motion.Matches(publishedView.Motion))
                {
                    motion = publishedView.Motion;
                    motion.ApplyRain(material);
                }
                material.enableInstancing = true;
                material.EnableKeyword("SPLATXR_BUFFERED");
                if (baseShader) material.DisableKeyword("SPLATXR_SCAN_FOCUS");
                if (pages.Length > 1) material.EnableKeyword("SPLATXR_PAGED");
                else material.DisableKeyword("SPLATXR_PAGED");
                if (Packed) material.EnableKeyword("SPLATXR_PACKED");
                else material.DisableKeyword("SPLATXR_PACKED");
                if (denseProxies && ProxyCount > 0) material.EnableKeyword("SPLATXR_DENSE_PROXIES");
                else material.DisableKeyword("SPLATXR_DENSE_PROXIES");
                if (trimEdges)
                {
                    material.EnableKeyword("SPLATXR_TRIM");
                    properties.SetFloat(BackdropId, backdropStart > 0f ? backdropStart * backdropStart : 0f);
                }
                else material.DisableKeyword("SPLATXR_TRIM");
                // The raw order must also be safe on a vertex fallback.
                if (taggedOrder && !QuestScanProjection.CanReadTags(material)) StopBlend();
                // Keep the planner in target pixels. With an explicit opt-in, changing
                // shader or opening the portal need not change the angular filter.
                if (Packed)
                    properties.SetFloat(FilterHeightId, (baseShader && !pair) || matchViewFilter
                        ? Mathf.Clamp(filterReferenceHeight, 0, 8192) : 0);
                bool directional = false;
                bool shadow = baseShader && Packed && hasShadow;
                if (hasDirectionalKeyword)
                {
                    // Portal cameras share the buffer and basis. The shader takes its eye
                    // position from the current camera, including both offscreen draws.
                    directional = Packed && AllowDirectionalColors &&
                        ((baseShader && !pair) || ExtendDirectionalColors) && harmonicBuffer != null &&
                        harmonicBuffer.SetBasis(properties, StartPlacement == null ? transform.worldToLocalMatrix :
                            StartPlacement.Matrix.inverse, source.GetFloat(ScaleId));
                    if (directional) material.EnableKeyword(QuestHarmonicBuffer.Keyword);
                    else material.DisableKeyword(QuestHarmonicBuffer.Keyword);
                }
                if (baseShader)
                {
                    if (shadow) material.EnableKeyword(SphereKeyword);
                    else material.DisableKeyword(SphereKeyword);
                    if (Packed)
                        properties.SetFloat(CorrectShapeId, !pair && correctSplatShape ? 1f : 0f);
                    if (Packed && filterThinSplats) material.EnableKeyword("SPLATXR_FILTER_THIN");
                    else material.DisableKeyword("SPLATXR_FILTER_THIN");
                }
                // The visible order can lag behind a turn, object transform
                // or target change. Check the actual selection again at draw.
                Vector3 axis = default;
                float gain = gamePulse.Gain;
                if (twist)
                {
                    // Preserve squared distances about the actual sort eye.
                    // A more recent pose (or a different axis for each eye)
                    // would invalidate the shared order on lateral movement.
                    localPulse = !TemporaryCoverage && motion.Kind == Effect.Static &&
                        (publishedView.Motion.Kind == Effect.Static || publishedView.Motion.Kind == Effect.LocalPulse) &&
                        QuestLocalPulse.Uniform(view.Matrix) &&
                        gamePulse.TryTwistAxis(publishedView.Matrix, publishedView.Eye, materialScale, out axis);
                    if (localPulse)
                    {
                        float weight = Mathf.Min(view.TwistWeight(gamePulse, materialScale, pulsePlanes),
                            publishedView.TwistWeight(gamePulse, materialScale, pulsePlanes));
                        localPulse = weight > 0;
                        gain *= weight;
                    }
                }
                else
                {
                    localPulse = localPulse && !TemporaryCoverage &&
                        SupportsHit(gamePulse, materialScale, insideFirst, view);
                    dual = dual && !TemporaryCoverage &&
                        SupportsHit(secondPulse, materialScale, insideSecond, view);
                    // The newly requested order may not have arrived yet.
                    // Keep a covered hit even when its partner has to wait.
                    if (!localPulse && dual)
                    {
                        gamePulse = secondPulse;
                        gain = gamePulse.Gain;
                        localPulse = true;
                        dual = false;
                    }
                }
                submittedSphere = localPulse ? gamePulse.Sphere : default;
                submittedSecond = dual ? secondPulse.Sphere : default;
                submittedTwist = localPulse && twist;
                bool deform = localPulse && gain != 0f;
                Vector4 fieldEye = default, shift = default;
                bool field = Packed && supportsField && gameColor.Field.Active && !(twist && deform) && !camera.orthographic &&
                    gameColor.Field.TryFrameEyes(view.Matrix, view.Eye,
                        groupSlot == null ? publishedView.Matrix : view.Matrix,
                        groupSlot == null ? publishedView.Eye : view.Eye,
                        materialScale, out fieldEye, out shift);
                if (!field && gameColor.Field.QuietRadius > 0f)
                {
                    // Without a trustworthy eye transform no local hit, light or
                    // grade may bypass an explicitly requested safety cylinder.
                    deform = localPulse = dual = submittedTwist = false;
                    submittedSphere = submittedSecond = default;
                    gameColor = default;
                }
                bool surface = false;
                if (field)
                {
                    BindField(gameColor.Field, fieldEye, shift, materialScale, deform, dual, view);
                    var wings = BrushLayer?.Wings;
                    // Groups share the surface field but draw no attachments.
                    // Keep the new motion and never reintroduce legacy pieces.
                    if (wings != null && wings.Begin(gameColor.Field, Time.unscaledTimeAsDouble))
                    {
                        surface = true;
                        properties.SetVector(WingRootId, wings.Root);
                        properties.SetFloat(WingPaletteId, gameColor.Field.CustomPalette ? 1f : 0f);
                        properties.SetVector(FieldSignalId, wings.Filtered);
                    }
                    // The sphere intersection stays within twice the live-ray cap.
                    // Oversize the distant-room bounds before the shader ramp at
                    // 3.18 m. Its absolute limit there is 4.5% of 80 m.
                    float stretch = Mathf.Sqrt(Mathf.Max(model.GetColumn(0).sqrMagnitude,
                        Mathf.Max(model.GetColumn(1).sqrMagnitude, model.GetColumn(2).sqrMagnitude)));
                    bool farWings = surface && -wings.Root.w * Mathf.Abs(materialScale) * fieldEye.w > 3f;
                    // A scene-calibrated field can use 3% of 80 m before
                    // attenuation. Double this raw bound for the sort sphere.
                    float roomBound = gameColor.Field.MotionGrid.y > 0f ? 4.8f : .9f;
                    drawPadding += (farWings ? 7.2f : roomBound) * stretch / fieldEye.w;
                }
                GraphicsBuffer drawOrder = orders[front];
                var painting = QuestFieldPattern.Off;
                if (supportsPaint || paintLayer != null)
                {
                    GraphicsBuffer painted = SubmittedCount > 0 && field && supportsPaint && gameColor.Field.Painting != QuestFieldPattern.Off
                        ? paintLayer?.Prepare(gameColor.Field, properties, materialScale, drawOrder, this, taggedOrder) : null;
                    if (painted != null)
                    {
                        painting = gameColor.Field.Painting;
                        drawOrder = painted;
                    }
                    // Restore the ordinary buffer even if the order has not changed.
                    properties.SetInteger(QuestPaintLayer.OffsetId, painted != null ? orderCount : 0);
                    if (paintLayer != null) properties.SetBuffer(OrderId, drawOrder);
                }
                // Color alone must use the original projection arithmetic. Even
                // a zero-strength displacement can change edge coverage by a bit.
                if (baseShader)
                {
                    if (deform)
                    {
                        properties.SetVector(LocalPulseId, gamePulse.Sphere);
                        properties.SetFloat(LocalGainId, gain);
                        if (twist) properties.SetVector(TwistAxisId, axis);
                        else if (supportsHitColor) properties.SetVector(HitTintId, gamePulse.Tint);
                        if (dual)
                        {
                            properties.SetVector(SecondPulseId, secondPulse.Sphere);
                            properties.SetFloat(SecondGainId, secondPulse.Gain);
                            if (supportsHitColor) properties.SetVector(SecondTintId, secondPulse.Tint);
                        }
                    }
                    if (supportsField)
                    {
                        for (int i = 0; i < FieldKeywords.Length; ++i)
                            if (field && gameColor.Field.Family == i) material.EnableKeyword(FieldKeywords[i]);
                            else material.DisableKeyword(FieldKeywords[i]);
                    }
                    if (dual && !field) material.EnableKeyword(GameDualKeyword);
                    else material.DisableKeyword(GameDualKeyword);
                    if (deform && !twist && !dual && !field) material.EnableKeyword(GamePulseKeyword);
                    else material.DisableKeyword(GamePulseKeyword);
                    if (deform && twist) material.EnableKeyword(GameTwistKeyword);
                    else material.DisableKeyword(GameTwistKeyword);
                }
                bool wave = Packed && supportsWave && gameColor.Wave.Active;
                bool tinted = field || (Packed && gameColor.Tint.w > 0) || wave ||
                (deform && !twist && supportsHitColor && (gamePulse.Tint.w > 0f || (dual && secondPulse.Tint.w > 0f)));
                bool colorOnly = tinted && !deform && !field;
                if (colorOnly) material.EnableKeyword(GameColorKeyword);
                else material.DisableKeyword(GameColorKeyword);
                if (colorOnly || deform || field)
                {
                    properties.SetVector(GameTintId, gameColor.Tint);
                    properties.SetVector(GameSphereId, gameColor.Sphere);
                    // The same material block also serves accent-only frames.
                    if (supportsWave) properties.SetVector(WaveTintId, wave ? gameColor.Wave.Tint : default);
                    if (wave)
                    {
                        properties.SetVector(WaveCenterId, gameColor.Wave.Center);
                        properties.SetVector(WaveShapeId, gameColor.Wave.Shape);
                    }
                }
                properties.SetMatrix(MatrixId, model);
                var renderParams = new RenderParams(material)
                {
                    camera = pair ? portalLeft : camera,
                    layer = transform.gameObject.layer,
                    // Keep the displacement envelope in the draw bounds even
                    // when reusing the original live order for a contained pulse.
                    worldBounds = WorldBounds(selection.LocalBounds, view.Matrix, drawPadding,
                        localPulse ? drawMotion : motion),
                    matProps = properties,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    lightProbeUsage = LightProbeUsage.Off
                };
                // The optional mesh lives outside the sort and scan texture. Do not
                // draw it on a cropped view, through an unready list or in a backdrop pass.
                float opacity = field && Fragments != null ? Mathf.Clamp01(source.GetFloat(TransparencyId)) : 0f;
                bool suppressLegacy = surface || ((groupSlot != null || BrushLayer?.Wings != null) &&
                    QuestWingLayer.Program(gameColor.Field.Pattern) >= 0);
                var pieces = !suppressLegacy && opacity > 0f && !gameColor.Field.IsPassage && !view.Crop && !TemporaryCoverage && backdropStart <= 0f &&
                    QuestFieldFragments.Supports(gameColor.Field.Pattern) ? Fragments : null;
                if (pieces != null)
                {
                    // Flying pieces follow the same live eye, with no order constraint.
                    flightProperties ??= new MaterialPropertyBlock();
                    SetFieldFrame(flightProperties, gameColor.Field, fieldEye, view.Matrix);
                    flightProperties.SetMatrix(MatrixId, model);
                    pieces.Bind(flightProperties, materialScale, gameColor.Field.Pattern, opacity, gameColor.Field.HasEmitter);
                    var bounds = renderParams.worldBounds;
                    bounds.Expand(4f);
                    renderParams.worldBounds = bounds;
                }
                var weights = mixEnabled && !cascading ? blend.Weights(Time.frameCount) : default;
                var phases = cascading ? cascade.Weights(Time.frameCount) : default;
                int activeGroups = taggedOrder ? BindCascade(phases) : BindBlend(weights);
                int instances = 1 + (SubmittedCount - 1) / batchSize;
                void Record(int passes, bool scanPass)
                {
                    if (cascading) cascade.Record(Time.frameCount, phases, blendPose);
                    else if (mixEnabled) blend.Record(Time.frameCount, weights, blendPose);
                    BlendingGroups = activeGroups;
                    UsingDirectionalColors = directional;
                    UsingSphereShadow = shadow;
                    UsingLocalPulse = localPulse;
                    LastSubmission = new QuestSubmission(Time.frameCount, passes, SubmittedCount, orderVersion,
                        AppliedSplatBudget, scanPass, tinted, deform ? gain : 0f, twist, dual ? secondPulse.Gain : 0f, wave,
                        field ? gameColor.Field.Pattern : QuestFieldPattern.Off, pieces?.Count ?? 0,
                        scanPass && this.scanPass.PreparedFlight, scanPass && this.scanPass.PreparedProjection, painting,
                        field && gameColor.Field.IsPassage ? gameColor.Field.Clock.z : -1f);
                }
                // Consume on the next submission, even if a live field or a fallback
                // path supersedes the request. Never change the scan's own uniforms.
                var warmup = Fragments?.TakeWarmup();
                if (warmup != null && (gameColor.Field.Active || !supportsField || view.Crop ||
                    TemporaryCoverage || camera.orthographic)) warmup = null;
                if (groupSlot != null)
                {
                    // A group cannot safely fall back to a partial draw. A
                    // zero-count selection still participates in the barrier.
                    if (!baseShader || !Packed || pair || backdropStart > 0f || !preciseDistance ||
                        !trimEdges || !denseProxies || filterThinSplats || correctSplatShape || view.Crop ||
                        TemporaryCoverage || directional || shadow || deform || dual || wave || colorOnly ||
                        gameColor.Tint.w > 0f || (gameColor.Field.Active && !field))
                    {
                        groupSlot.Group.Reject(QuestScanGroupStatus.Unsupported);
                        return;
                    }
                    if (warmup != null || !supportsField || gameColor.Active || gamePulse.Armed ||
                        secondPulse.Armed || probe?.HasLayer == true) probe = null;
                    groupSlot.Offer(camera, renderParams.layer, view.Matrix, view.Eye,
                        scanComposite, isolatedScanSide, drawOrder, field ? gameColor.Field.Family : -1,
                        field ? gameColor.Field.Pattern : QuestFieldPattern.Off, painting,
                        field && gameColor.Field.IsPassage ? gameColor.Field.Clock.z : -1f,
                        weights, blendPose, activeGroups, localPulse, probe, warmup == null ? pieces : Fragments,
                        warmup ?? flightProperties, warmup != null,
                        motion.Kind == Effect.Static && !gamePulse.Armed && !secondPulse.Armed);
                    return;
                }
                if (scanComposite && baseShader && Packed && !pair && backdropStart <= 0f)
                {
                    scanPass ??= new QuestScanPass();
                    if (warmup != null || !supportsField || view.Crop || TemporaryCoverage ||
                        gameColor.Active || gamePulse.Armed || secondPulse.Armed || directional || shadow)
                        probe = null;
                    // Only the plain and field-only variants have equivalent compute kernels.
                    // Keep the original material for hits, world lighting and every mixed path.
                    var projection = trimEdges && denseProxies && !filterThinSplats && !correctSplatShape &&
                        !view.Crop && !TemporaryCoverage && !directional && !shadow && !deform && !dual &&
                        !wave && !colorOnly && gameColor.Tint.w <= 0f ? Projection : null;
                    if (scanPass.Queue(camera, scanComposite, renderParams.layer, quads, material, properties,
                        instances, probe, isolatedScanSide, warmup == null ? pieces : Fragments,
                        warmup ?? flightProperties, warmup != null,
                        projection, drawOrder, field ? gameColor.Field.Family : -1,
                        brush: field && !deform && !dual && !view.Crop && !TemporaryCoverage &&
                            !shadow && motion.Kind == Effect.Static ? BrushLayer : null,
                        brushField: gameColor.Field, tagged: taggedOrder))
                    {
                        Record(1, true);
                        return;
                    }
                }
                scanPass?.Detach();
                if (pair && queuePortal)
                {
                    portalCommands ??= new QuestPortalCommands();
                    if (portalCommands.Queue(portalLeft, portalRight, renderParams.layer, quads, material, properties,
                        instances, pieces, flightProperties))
                        Record(2, false);
                    return;
                }
                RememberDirect(drawOrder);
                Graphics.RenderMeshPrimitives(renderParams, quads, 0, instances);
                pieces?.Draw(renderParams, flightProperties);
                Record(1, false);
                if (pair)
                {
                    renderParams.camera = portalRight;
                    Graphics.RenderMeshPrimitives(renderParams, quads, 0, instances);
                    pieces?.Draw(renderParams, flightProperties);
                    Record(2, false);
                }
            }
        }

        // A cancelled or superseded worker has overwritten its own IDs,
        // never the already compacted copy held on the render thread.
        private void InvalidateWorkerFallback()
        {
            if (compacted.Ids != null) return;
            liveCount = 0;
            liveView = default;
        }

        private void ForgetBlend()
        {
            if (!mixEnabled) return;
            if (pendingBlend != null || pendingCascade != null) cancelBlend = true;
            if (cascading) cascade.Replace();
            else blend.Replace();
            BlendingGroups = 0;
        }

        // A material, portal or data-mode change can overtake a selection.
        // Never submit an old union to a shader unable to mask the parents.
        private void StopBlend()
        {
            if (!mixEnabled) return;
            int extra = OutgoingCount;
            if (HasOrder && extra != 0)
            {
                int clean = cascading ? QuestLodCascade.Compact(mixedIds, orderCount) : blend.Compact(mixedIds, orderCount);
                if (clean != orderCount - extra) throw new InvalidOperationException("Stale mixed order.");
                orderCount = clean;
                orderProxyCount -= extra;
                if (detailViews != null)
                {
                    // This array belongs to the main thread until the next
                    // accepted live upload. Keep its original camera checks.
                    compacted = new HeldOrder(mixedIds, orderProxyCount, EstimatedPixels, OverBudget);
                    liveView = publishedView;
                    liveCount = orderCount;
                    liveStarted = displayedAt;
                    liveMs = SelectionMs;
                }
                UploadOrder(mixedIds, orderCount);
                orderVersion = unchecked(orderVersion + 1);
            }
            ForgetBlend();
            cascading = mixEnabled = false;
            if (HasOrder && extra != 0) groupSlot?.Publish(mixedIds, false);
        }

        private int BindBlend(in QuestLodBlend.Packet weights)
        {
            int active = 0;
            for (int i = 0; i < weights.Count; ++i)
            {
                var g = weights[i];
                // Prepared packages stay below the exact 24-bit integer
                // limit of float. The shader converts IDs back to uint.
                properties.SetVector(ProxyFadeIds[i], new Vector4(g.OldBase, g.NewBase,
                    g.Compensate ? -g.NewCount : g.NewCount, g.Quarter));
                if (g.Quarter < 4) ++active;
            }
            for (int i = weights.Count; i < boundGroups; ++i)
                properties.SetVector(ProxyFadeIds[i], Vector4.zero);
            boundGroups = weights.Count;
            return active;
        }

        private void ClearOrder()
        {
            ForgetBlend();
            canRestorePulse = false;
            displayedDetail = null;
            TemporaryCoverage = false;
            orderCount = orderProxyCount = publishedFilledVisibleCount = 0;
            publishedExactDistance = false;
            taggedOrder = false;
            EstimatedPixels = SelectionMs = 0;
            PixelEstimateSkipped = false;
            OverBudget = false;
            displayedAt = 0;
            HasOrder = false;
        }

        private void SetOrder(in View finished, int count, float ms, double started, int[] coarse = null,
            HeldOrder saved = default, int[] transition = null, bool acceptBlend = false, bool tagged = false)
        {
            TemporaryCoverage = coarse != null;
            publishedView = finished;
            // Read only a newly joined live worker here, before any Detach.
            // Held orders, prepared IDs, transitions and coarse coverage cannot
            // inherit a running worker's mode or its number of extra entries.
            bool own = count > 0 && finished.Detail == null && transition == null &&
                coarse == null && saved.Ids == null;
            publishedExactDistance = own && finished.Lod.ExactDistance && selection.UsedExactDistance;
            publishedFilledVisibleCount = own && finished.Lod.FillVisible ? selection.FilledVisibleCount : 0;
            // A bridge was sorted at the capture, before the current head
            // pose was known. Keep that key until the live worker publishes.
            if (transition != null)
                publishedView.Eye = finished.Matrix.MultiplyPoint3x4(finished.Detail.Position);
            orderCount = count;
            AppliedSplatBudget = finished.Lod.SplatBudget;
            AppliedPixelBudget = finished.Lod.PixelBudget;
            displayedDetail = finished.Detail;
            PixelEstimateSkipped = !TemporaryCoverage && displayedDetail == null && finished.Lod.SkipPixelEstimate;
            var order = transition ?? coarse ?? saved.Ids ?? (displayedDetail == null ? selection.Order : detailOrder.Order);
            StartPlacement?.CheckOrder(selection.Centers, order, count);
            if (saved.Ids != null)
            {
                orderProxyCount = saved.Proxies;
                EstimatedPixels = saved.Pixels;
                OverBudget = saved.OverBudget;
            }
            else
            {
                orderProxyCount = TemporaryCoverage ? count : displayedDetail?.ProxyCount ?? selection.ProxyCount;
                EstimatedPixels = TemporaryCoverage ? 0f : displayedDetail?.QuadPixels ?? selection.EstimatedPixels;
                OverBudget = !TemporaryCoverage && displayedDetail == null && selection.OverBudget;
            }
            SelectionMs = ms;
            displayedAt = started;
            if (count > 0) UploadOrder(order, count, tagged);
            else taggedOrder = false;
            orderVersion = unchecked(orderVersion + 1);
            HasOrder = true;
            if (acceptBlend)
            {
                if (cascading) cascade.Publish(Time.frameCount);
                else blend.Publish();
                if (OutgoingCount > 0)
                {
                    // Keep the exact CPU order for a rare material change.
                    // Give the worker the previous spare without copying the
                    // full list every frame. This union is no live fallback.
                    mixedIds = cascading ? cascade.Detach(selection, mixedIds) : selection.ExchangeOrder(mixedIds);
                    liveCount = 0;
                    liveView = default;
                }
            }
            else ForgetBlend();
            if (JoinBudget != 0 || joinedIds != null) RememberJoin(order, count);
            groupSlot?.Publish(order, transition == null && coarse == null && saved.Ids == null);
        }

        private void UploadOrder(int[] order, int count, bool tagged = false)
        {
            using (UploadMarker.Auto())
            {
                front = WritableSlot();
                // Size the inactive buffer from the completed plan. Keep the
                // other buffer intact while the previous draw may still need it.
                if (orders[front] == null || orders[front].count < count)
                {
                    var replacement = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                        order.Length, sizeof(uint));
                    orders[front]?.Dispose();
                    orders[front] = replacement;
                }
                orders[front].SetData(order, 0, 0, count);
                taggedOrder = tagged;
                properties.SetInteger(OrderCountId, count);
                properties.SetBuffer(OrderId, orders[front]);
            }
        }

        private static void ExtractPlanes(Matrix4x4 clip, Plane[] planes, Vector4 limits, in Motion motion)
        {
            if (motion.Kind == Effect.Rain)
            {
                // Preserve the original effect's 1.2 NDC guard and any extra turn lead.
                limits.x = Mathf.Min(limits.x, -1.2f);
                limits.y = Mathf.Max(limits.y, 1.2f);
                limits.z = Mathf.Min(limits.z, -1.2f);
                limits.w = Mathf.Max(limits.w, 1.2f);
            }
            GeometryUtility.CalculateFrustumPlanes(QuestTurn.Expand(clip, limits), planes);
            motion.Expand(planes);
        }

        internal static Bounds WorldBounds(Bounds bounds, Matrix4x4 matrix, float padding, Motion motion = default)
        {
            Vector3 e = bounds.extents * motion.RadiusScale;
            Vector3 width = Vector3.zero;
            for (int axis = 0; axis < 3; ++axis)
                width[axis] = Mathf.Abs(matrix[axis, 0]) * e.x + Mathf.Abs(matrix[axis, 1]) * e.y +
                    Mathf.Abs(matrix[axis, 2]) * e.z + Mathf.Max(0f, padding);
            Vector3 center = matrix.MultiplyPoint3x4(bounds.center);
            if (motion.Kind == Effect.Rain)
            {
                center += motion.Offset * 0.5f;
                for (int axis = 0; axis < 3; ++axis)
                    width[axis] += Mathf.Abs(motion.Offset[axis]) * 0.5f + Mathf.Abs(motion.Extension[axis]);
            }
            return new Bounds(center, width * 2);
        }

        private int SelectLive(in View snapshot, QuestLodBlend.Worker transition = null,
            QuestLodCascade.Worker original = null)
        {
            if (snapshot.History == PulseHistory.Save) selection.SavePulseHistory();
            else if (snapshot.History == PulseHistory.Restore) selection.RestorePulseHistory();
            return selection.Select(snapshot.Matrix, snapshot.Eye, left, snapshot.Stereo ? right : null,
                snapshot.Padding, snapshot.Crop, snapshot.CropMin, snapshot.CropMax,
                snapshot.InverseCropRotation, snapshot.Lod, snapshot.PreciseDistance, snapshot.Motion.RadiusScale,
                transition, snapshot.RefineDistance, original);
        }

        private int PrepareReserve()
        {
            using (SelectMarker.Auto())
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                int count = SelectLive(reserveView);
                reserveMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) *
                    1000.0 / System.Diagnostics.Stopwatch.Frequency);
                return count;
            }
        }

        private int Select()
        {
            using (SelectMarker.Auto())
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                int count;
                if (lastView.Detail == null)
                {
                    count = SelectLive(lastView, pendingBlend, pendingCascade);
                }
                else
                {
                    if (workerDetail != lastView.Detail)
                    {
                        if (coarseOrder == null)
                        {
                            int n = detailViews.OriginalCount;
                            int capacity = detailViews.Capacity;
                            foreach (var item in detailViews.Items)
                                capacity = Math.Min(capacity, item.Count);
                            int step = QuestAnchorBlocks.CoarseStride(n, capacity);
                            var fallback = new QuestAnchorOrder((n + step - 1) / step);
                            QuestAnchorBlocks.Coarse(n, step, fallback.Order);
                            fallback.SetSource(fallback.Order, detailCenters, fallback.Order.Length);
                            coarseOrder = fallback;
                        }
                        detailOrder ??= new QuestAnchorOrder(detailViews.Capacity);
                        lastView.Detail.SetSource(detailOrder, detailCenters);
                        workerDetail = lastView.Detail;
                    }
                    count = detailOrder.Sort(lastView.Matrix, lastView.Eye);
                }
                workerMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - start) *
                    1000.0 / System.Diagnostics.Stopwatch.Frequency);
                return count;
            }
        }

        private bool disposed, released;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            DisposeLiveQuality();
            // An outstanding worker owns only its managed snapshot. It can finish
            // without blocking the main thread or writing to a replacement renderer.
            joinedIds = null;
            groupSlot?.Group.Dispose();
            scanPass?.Dispose();
            BrushLayer?.Release();
            BrushLayer = null;
            Projection?.Dispose();
            scanProbe?.Dispose();
            Projection = null;
            portalCommands?.Dispose();
            boundsJob?.Discard();
            boundsJob = null;

            // Unlike a command buffer, a direct draw cannot be detached. A
            // scene swap in LateUpdate can precede its camera in this frame.
            if (directDraw && useFrame == Time.frameCount && Application.isPlaying &&
                System.Threading.SynchronizationContext.Current != null)
                RetireAfterDraw();
            else
                ReleaseDrawResources();
        }

        // Called on Unity's main thread only. The first yield may resume in
        // the current frame. The exit callback also covers a stopped player.
        private async void RetireAfterDraw()
        {
            var exit = Application.exitCancellationToken;
            using (exit.Register(ReleaseDrawResources))
            {
                while (!released && useFrame == Time.frameCount)
                    await Task.Yield();
                ReleaseDrawResources();
            }
        }

        private void ReleaseDrawResources()
        {
            if (released) return;
            released = true;
            harmonicBuffer?.Dispose();
            paintLayer?.Dispose();
            Fragments?.Dispose();
            Fragments = null;
            foreach (var page in pages) page?.Dispose();
            ReleaseDirect();
            foreach (var order in orders) order?.Dispose();
            DestroyOwned(quads);
            DestroyOwned(material);
        }

        internal static void DestroyOwned(Object owned)
        {
            if (owned == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                Object.DestroyImmediate(owned);
                return;
            }
#endif
            Object.Destroy(owned);
        }
    }
}
