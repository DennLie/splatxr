using UnityEditor;
using UnityEngine;

namespace SplatXR
{
    [CustomEditor(typeof(QuestSceneLibrary))]
    internal sealed class QuestSceneLibraryEditor : Editor
    {
        public override bool RequiresConstantRepaint() => Application.isPlaying;

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var library = (QuestSceneLibrary)target;
            EditorGUILayout.HelpBox("Prepare .sxrq files via SplatXR > Prepare Quest Scenes. Copy them to the SplatXR folder in the app's persistent data directory. Bind NextScene and PreviousScene to VR controls.", MessageType.Info);
            if (library.usePreparedDetailViews || library.preloadDetailViews)
                EditorGUILayout.HelpBox("For optional .sxrv files, choose SplatXR > Prepare Quest Detail Views (Experimental). Reload after replacing files or enabling views that were not preloaded. A compatible view requires SplatShader, a positive splat limit, Trim Edges, Dense Proxies and Precise Room Sort.", MessageType.Info);
            if (!Application.IsPlaying(library.gameObject) || !library.isActiveAndEnabled) return;
            if (!string.IsNullOrEmpty(library.DirectionalColorWarning))
                EditorGUILayout.HelpBox(library.DirectionalColorWarning, MessageType.Warning);
            if (library.useDirectionalColors || library.preloadDirectionalColors || library.HasDirectionalColors)
                EditorGUILayout.LabelField("Directional colors", library.UsingDirectionalColors ? "Active" :
                    library.HasDirectionalColors ? "Loaded" : "No matching .sxrh");
            EditorGUILayout.LabelField("Local folder");
            EditorGUILayout.SelectableLabel(library.FolderPath, EditorStyles.textField,
                GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (GUILayout.Button("Refresh Files")) library.Refresh();
            using (new EditorGUI.DisabledScope(library.Files.Count == 0))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Previous")) library.PreviousScene();
                if (GUILayout.Button("Next")) library.NextScene();
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.LabelField("Current", library.CurrentFile ?? "None");
            if (library.usePreparedDetailViews || library.preloadDetailViews || library.PreparedDetailViewCount != 0)
            {
                EditorGUILayout.LabelField("Prepared views", library.PreparedDetailViewCount.ToString());
                EditorGUILayout.LabelField("Selection", library.UsingPreparedDetailView ? "Prepared 3D view" :
                    library.UsingTemporaryCoverage ? "Temporary coarse view" : "Live LoD");
                if (!string.IsNullOrEmpty(library.DetailViewWarning))
                    EditorGUILayout.HelpBox(library.DetailViewWarning, MessageType.Warning);
            }
            if (library.IsLoading)
            {
                EditorGUILayout.LabelField("Loading", library.PendingFile);
                if (GUILayout.Button("Cancel Load")) library.CancelLoad();
            }
            if (!string.IsNullOrEmpty(library.LastError))
                EditorGUILayout.HelpBox(library.LastError, MessageType.Warning);
            if (library.Files.Count == 0) EditorGUILayout.LabelField("No .sxrq files found.");
            foreach (string file in library.Files)
                if (GUILayout.Button(file)) library.LoadScene(file);
        }
    }
}
