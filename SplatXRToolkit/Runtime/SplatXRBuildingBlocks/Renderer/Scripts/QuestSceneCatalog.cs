using System;
using UnityEngine;

namespace SplatXR
{
    /// <summary>
    /// A snapshot of approved package IDs, without the files or their desktop paths.
    /// Install matching packages in the QuestSceneLibrary folder on the headset.
    /// </summary>
    [CreateAssetMenu(menuName = "SplatXR/Quest Scene Catalog", fileName = "QuestScenes")]
    public sealed class QuestSceneCatalog : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            [SerializeField] private string fileName, sceneId, viewId, colorId;
            [SerializeField] private int originalCount;
            [SerializeField] private bool hasViews, hasColors;

            internal Entry(string fileName, int originalCount, string sceneId, string viewId, string colorId)
            {
                this.fileName = fileName;
                this.originalCount = originalCount;
                this.sceneId = sceneId;
                this.viewId = viewId;
                this.colorId = colorId;
                hasViews = viewId != null;
                hasColors = colorId != null;
            }

            public string FileName => fileName;
            public int OriginalCount => originalCount;
            public bool HasViews => hasViews;
            public bool HasColors => hasColors;
            internal string SceneId => sceneId;
            // Unity can serialize a null string as an empty string. Preserve the
            // difference between a missing companion and a broken required ID.
            internal string ViewId => hasViews ? viewId ?? string.Empty : null;
            internal string ColorId => hasColors ? colorId ?? string.Empty : null;
        }

        [SerializeField, HideInInspector] internal Entry[] entries = Array.Empty<Entry>();
        public int Count => entries?.Length ?? 0;
        public Entry this[int index] =>
            (uint)index < (uint)Count ? entries[index] : throw new ArgumentOutOfRangeException(nameof(index));

        /// <summary>
        /// Request a verified switch on an active library. Wait for sceneChanged
        /// before moving scene-specific interactions. The index follows FileName order.
        /// </summary>
        public void LoadScene(QuestSceneLibrary library, int index)
        {
            if (!library) throw new ArgumentNullException(nameof(library));
            var entry = this[index] ?? throw new InvalidOperationException("Rebuild the Quest scene catalog.");
            library.LoadVerifiedScene(entry.FileName, entry.SceneId, entry.ViewId, entry.ColorId);
        }
    }
}
