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
            if (!Application.IsPlaying(library.gameObject) || !library.isActiveAndEnabled) return;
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
