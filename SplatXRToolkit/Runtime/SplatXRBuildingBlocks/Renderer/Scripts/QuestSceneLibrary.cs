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
        [Min(.05f), Tooltip("Soft main-thread upload budget per frame. GPU allocation and one 16K record chunk can take longer.")]
        public float uploadBudgetMs = 1f;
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
        private bool suspended;
        private Task<QuestScenePackage> reader;
        private CancellationTokenSource cancellation;
        private Task retiring;
        private QuestScenePackage data;
        private QuestSplatRenderer candidate;
        private Vector3[] nextCenters;
        private int[] nextIds, sourceIds;
        private string nextContentId;

        internal bool HasContent => IsLoading || Current != null;
        internal QuestSplatRenderer Current { get; private set; }
        internal Vector3[] Centers { get; private set; }
        internal int? OriginalCount => sourceIds?.Length;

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
            string name = resumeFile ?? initialFile;
            resumeFile = null;
            if (IsLoading) return;
            if (!string.IsNullOrEmpty(name)) LoadScene(name);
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
            resumeFile = CurrentFile ?? PendingFile;
            suspended = true;
            ClearScene();
        }

        private static bool ValidName(string file) =>
            !string.IsNullOrEmpty(file) && file.Length > 5 && file[0] != '.' &&
            file.EndsWith(".sxrq", StringComparison.OrdinalIgnoreCase) &&
            file.IndexOfAny(new[] { '/', '\\', ':', '\0' }) < 0 &&
            file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        private static void CheckFolder(string path)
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

        public void LoadScene(string fileName)
        {
            CancelLoad();
            if (owner == null || !isActiveAndEnabled || !owner.isActiveAndEnabled)
                LastError = "Enable the library and renderer before loading.";
            else if (!ValidName(fileName))
                LastError = "Choose a .sxrq file name without a path.";
            else
            {
                LastError = null;
                PendingFile = fileName;
            }
        }

        public void CancelLoad()
        {
            PendingFile = null;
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
            candidate?.Dispose();
            candidate = null;
            data = null;
            nextIds = null;
            nextCenters = null;
            nextContentId = null;
        }

        public void ClearScene()
        {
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
            CurrentContentId = null;
        }

        private static QuestScenePackage Read(string folder, string name, int limit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            CheckFolder(folder);
            string path = Path.Combine(folder, name);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Select a regular .sxrq file.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return QuestScenePackage.Read(stream, token, limit);
        }

        private void Update()
        {
            if (owner == null || !owner.isActiveAndEnabled) return;
            if (suspended) Resume();

            // Coalesce rapid presses. Never decode two large scenes in parallel.
            if (retiring != null)
            {
                if (!retiring.IsCompleted) return;
                retiring = null;
            }
            if (reader != null)
            {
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
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            reader = Task.Run(() => Read(folder, name, limit, token), token);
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
                        candidate = new QuestSplatRenderer(source, data.OriginalCount, true, null,
                            maxPageBytes: 128L * 1024 * 1024, prepared: data);
                        nextCenters = data.Centers;
                        nextIds = data.SourceIds;
                        nextContentId = data.ContentId;
                        data = null;
                    }
                    if (candidate.PreparePackage(Mathf.Max(.05f, uploadBudgetMs)))
                    {
                        if (candidate.SplatShader != shader) candidate.SplatShader = shader;
                        owner.DrawQuest(candidate, camera, source, left, right, prepareHidden: true);
                    }
                }
                catch (Exception error) { Fail(error.Message); }
                if (candidate != null && candidate.HasOrder)
                {
                    owner.PackageReady();
                    Current?.Dispose();
                    Current = candidate;
                    candidate = null;
                    Centers = nextCenters;
                    sourceIds = nextIds;
                    nextCenters = null;
                    nextIds = null;
                    CurrentFile = PendingFile;
                    CurrentContentId = nextContentId;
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
