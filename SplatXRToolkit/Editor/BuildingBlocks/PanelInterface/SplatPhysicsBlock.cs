using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using System.IO;

namespace SplatXR
{
    public class SplatPhysicsBlock : SplatXRBuildingBlockBase
    {
        public override string Name => "Splat Physics";

        public override string Description => "Generate a physics mesh for an existing splat renderer object, enabling collisions, rigid body dynamics, and shadows. Re-applying it regenerates the mesh.\nUse Object for detailed objects and Space for larger scenes.";
        public override string DocumentationUrl => "https://splatxr.github.io/docs/building-blocks/physics.html";

        public const float DefaultFlattenPercentage = 5f;
        public const string FlattenPercentageRangeError = "[SplatXR] Flatten Percentage must be greater than 0 and less than 100.";

        public static bool IsValidFlattenPercentage(float percentage)
        {
            return percentage > 0f && percentage < 100f;
        }

        public static float FlattenPercentageField(float value, params GUILayoutOption[] options)
        {
            return ValidateFlattenPercentageEdit(value, EditorGUILayout.DelayedFloatField(value, options));
        }

        public static float FlattenPercentageField(string label, float value)
        {
            return ValidateFlattenPercentageEdit(value, EditorGUILayout.DelayedFloatField(label, value));
        }

        private static float ValidateFlattenPercentageEdit(float oldValue, float newValue)
        {
            if (newValue != oldValue && !IsValidFlattenPercentage(newValue))
            {
                Debug.LogError(FlattenPercentageRangeError);
            }
            return newValue;
        }

        public override Dictionary<string, object> InitializeParameters()
        {
            return new Dictionary<string, object>
            {
                ["Target Splat"] = null,
                ["Splat Type"] = 0,
                ["Mesh Threshold"] = 0.5f,
                ["Gaussian Mesh Scale"] = 1.5f,
                ["Mesh Base Flattening"] = false,
                ["Flatten Percentage"] = DefaultFlattenPercentage,
                ["Flatten Axis"] = 1
            };
        }

        public override string[] GetDropdownOptions(string parameterName)
        {
            switch (parameterName)
            {
                case "Splat Type":
                    return new string[] { "Object", "Space" };
                case "Flatten Axis":
                    return new string[] { "X", "Y", "Z", "-X", "-Y", "-Z" };
                default:
                    return base.GetDropdownOptions(parameterName);
            }
        }

        public override bool IsParameterVisible(string parameterName, Dictionary<string, object> parameters)
        {
            bool isObjectType = GetParameterValue(parameters, "Splat Type", 0) == 0;
            bool meshBaseFlattening = GetParameterValue(parameters, "Mesh Base Flattening", false);

            switch (parameterName)
            {
                case "Mesh Threshold":
                case "Gaussian Mesh Scale":
                case "Mesh Base Flattening":
                    return isObjectType;
                case "Flatten Percentage":
                case "Flatten Axis":
                    return isObjectType && meshBaseFlattening;
                default:
                    return true;
            }
        }

        public override void AddToScene(GameObject targetObject, Dictionary<string, object> parameters)
        {
            GameObject targetSplat = GetParameterValue(parameters, "Target Splat", (GameObject)null);

            if (targetSplat == null)
            {
                Debug.LogError("No target splat provided. Please assign a target splat GameObject to apply physics to.");
                return;
            }

            if (GetParameterValue(parameters, "Splat Type", 0) == 0 &&
                GetParameterValue(parameters, "Mesh Base Flattening", false) &&
                !IsValidFlattenPercentage(GetParameterValue(parameters, "Flatten Percentage", DefaultFlattenPercentage)))
            {
                Debug.LogError(FlattenPercentageRangeError);
                return;
            }

            if (SplatXRMeshingTool.IsRunning)
            {
                Debug.LogError("[SplatXR] A physics mesh is already being generated. Wait for it to finish, or cancel it from the progress bar in the bottom-right of the editor.");
                return;
            }

            if (HasSplatRenderer(targetSplat))
            {
                if (targetSplat.transform.parent == null)
                {
                    Debug.LogError($"{targetSplat.name} draws the splat itself, so physics can't be added to it without hiding the splat. Select the parent object created by the Splat Renderer building block instead.");
                    return;
                }

                GameObject parent = targetSplat.transform.parent.gameObject;
                targetSplat = parent;
            }

            string usplatCsvPath = GetUsplatCsvPathFromSplat(targetSplat);
            if (string.IsNullOrEmpty(usplatCsvPath))
            {
                Debug.LogError("Could not find USplat CSV file path from the target splat GameObject. Make sure the target splat has a SplatXR Renderer component with a valid splatFilePath.");
                return;
            }

            if (SplatXRMeshingTool.FindExecutable() == null)
            {
                Debug.LogError(SplatXRMeshingTool.MissingMessage);
                return;
            }

            MeshBake job = null;
            bool handedOff = false;
            try
            {
                job = new MeshBake(usplatCsvPath);
                UsplatToPlyConverter.Convert(usplatCsvPath, job.Ply, flipY: false);
                handedOff = ApplyPhysicsToSplat(targetSplat, usplatCsvPath, job, parameters);
                if (!handedOff) Debug.LogError($"Mesh generation did not start for {targetSplat.name}.");
            }
            catch (System.Exception ex)
            {
                Debug.LogError($"Could not prepare physics mesh: {ex.Message}");
            }
            finally
            {
                if (!handedOff) job?.Dispose();
            }
        }

        // Give the external mesher private input and output paths. The old
        // collider can point at an asset shared by other scenes or objects.
        internal sealed class MeshBake : System.IDisposable
        {
            private readonly string stem, sourcePath, sourceDigest;
            private string published;
            internal readonly string DirectoryPath, Ply, Result;
            private bool disposed;

            internal MeshBake(string source)
            {
                sourcePath = Path.GetFullPath(source);
                sourceDigest = Digest(sourcePath);
                stem = Path.GetFileNameWithoutExtension(source) + "_converted_mesh";
                DirectoryPath = Path.Combine(Path.GetTempPath(), "SplatXRMesh-" + System.Guid.NewGuid().ToString("N"));
                Ply = Path.Combine(DirectoryPath, "input.ply");
                Result = Path.Combine(DirectoryPath, "input_mesh.obj");
                Directory.CreateDirectory(DirectoryPath);
            }

            private static string Digest(string path)
            {
                using var input = File.OpenRead(path);
                using var hash = System.Security.Cryptography.SHA256.Create();
                return System.Convert.ToBase64String(hash.ComputeHash(input));
            }

            internal bool Matches(string current) =>
                !disposed && !string.IsNullOrEmpty(current) && Path.GetFullPath(current) == sourcePath &&
                File.Exists(current) && Digest(current) == sourceDigest;

            // Probe the largest face. A successful import can still contain only
            // points, lines, or collapsed triangles. Never cook these on the target.
            private static bool TryFace(Mesh mesh, out Vector3 center, out Vector3 normal)
            {
                center = normal = default;
                if (mesh == null || mesh.vertexCount < 3 || mesh.subMeshCount == 0) return false;
                for (int i = 0; i < mesh.subMeshCount; ++i)
                    if (mesh.GetIndexCount(i) != 0 && (mesh.GetTopology(i) != MeshTopology.Triangles ||
                        mesh.GetIndexCount(i) % 3 != 0)) return false;

                var points = mesh.vertices;
                var indices = mesh.triangles;
                float largest = 0;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    Vector3 a = points[indices[i]], b = points[indices[i + 1]], c = points[indices[i + 2]];
                    Vector3 cross = Vector3.Cross(b - a, c - a);
                    float area = cross.sqrMagnitude;
                    if (!float.IsFinite(area)) return false;
                    if (area <= largest) continue;
                    largest = area;
                    normal = cross;
                    center = (a + b + c) / 3;
                }
                if (largest <= 0 || !float.IsFinite(center.sqrMagnitude)) return false;
                normal /= Mathf.Sqrt(largest);
                return true;
            }

            internal static bool IsTriangleMesh(Mesh mesh) => TryFace(mesh, out _, out _);

            internal static bool CanCollide(Mesh mesh, bool convex, MeshCollider existing = null)
            {
                if (!TryFace(mesh, out var center, out var normal)) return false;
                float distance = mesh.bounds.size.magnitude + 1;
                if (!float.IsFinite(distance)) return false;
                var probe = new GameObject("SplatXR collider check") { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    var collider = probe.AddComponent<MeshCollider>();
                    if (existing != null) collider.cookingOptions = existing.cookingOptions;
                    collider.convex = convex;
                    collider.sharedMesh = mesh;
                    return collider.sharedMesh == mesh &&
                        (collider.Raycast(new Ray(center + normal * distance, -normal), out _, 2 * distance) ||
                         collider.Raycast(new Ray(center - normal * distance, normal), out _, 2 * distance));
                }
                finally
                {
                    Object.DestroyImmediate(probe);
                }
            }

            internal bool Owns(string path)
            {
                return !disposed && published == path && File.Exists(Result) && File.Exists(path) &&
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 && Digest(path) == Digest(Result);
            }

            internal string Publish(string folder)
            {
                if (disposed) throw new System.ObjectDisposedException(nameof(MeshBake));
                var source = new FileInfo(Result);
                if (!source.Exists) throw new FileNotFoundException("No generated OBJ.", Result);
                if ((source.Attributes & FileAttributes.ReparsePoint) != 0 || source.Length == 0)
                    throw new InvalidDataException("Expected a regular, nonempty generated OBJ.");
                Directory.CreateDirectory(folder);
                for (int i = 1; i <= 10000; ++i)
                {
                    string name = i == 1 ? stem : stem + "_" + i;
                    string path = Path.Combine(folder, name + ".obj");
                    if (File.Exists(path) || Directory.Exists(path) || File.Exists(path + ".meta")) continue;
                    // Copy without overwriting even if the destination appeared
                    // after the check. Unity assigns a fresh GUID on import.
                    File.Copy(Result, path, false);
                    published = path;
                    return path;
                }
                throw new IOException("No free filename for the physics mesh.");
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                try
                {
                    if (!Directory.Exists(DirectoryPath) ||
                        (File.GetAttributes(DirectoryPath) & FileAttributes.ReparsePoint) != 0) return;
                    File.Delete(Ply);
                    File.Delete(Result);
                    if (Directory.GetFileSystemEntries(DirectoryPath).Length == 0)
                        Directory.Delete(DirectoryPath);
                }
                catch (System.Exception e) when (e is IOException || e is System.UnauthorizedAccessException)
                {
                    Debug.LogWarning($"Temporary meshing files remain at {DirectoryPath}: {e.Message}");
                }
            }
        }

        private bool ApplyPhysicsToSplat(GameObject targetSplat, string sourceSplatPath, MeshBake job, Dictionary<string, object> parameters)
        {
            int splatType = GetParameterValue(parameters, "Splat Type", 0);
            var meshingParameters = new Dictionary<string, object>(parameters);
            string targetName = targetSplat.name;
            return CreatePhysicsSplatMesh(job.Ply, splatType, meshingParameters, job.DirectoryPath, targetName, success =>
            {
                try
                {
                    if (!success)
                    {
                        Debug.LogError($"Mesh generation failed, physics was not added to {targetName}.");
                        return;
                    }
                    if (targetSplat == null)
                    {
                        Debug.LogWarning($"{targetName} was deleted while its physics mesh was being generated.");
                        return;
                    }

                    if (HasSplatRenderer(targetSplat) || !job.Matches(GetUsplatCsvPathFromSplat(targetSplat)))
                    {
                        Debug.LogWarning($"The source of {targetName} changed. Its collider was left intact.");
                        return;
                    }

                    string fullPath = job.Publish(Path.Combine(Application.dataPath, "ImportedSplats"));
                    string meshAssetPath = "Assets/ImportedSplats/" + Path.GetFileName(fullPath);
                    bool accepted = false;
                    try
                    {
                        accepted = AddPhysicsComponents(targetSplat, sourceSplatPath, meshAssetPath,
                            fullPath, splatType, meshingParameters, job);
                    }
                    finally
                    {
                        if (!accepted && job.Owns(fullPath) && !AssetDatabase.DeleteAsset(meshAssetPath))
                            Debug.LogWarning($"Inspect the unused mesh at {meshAssetPath}.");
                    }
                }
                catch (System.Exception ex)
                {
                    Debug.LogError($"Could not import physics mesh for {targetName}: {ex.Message}");
                }
                finally
                {
                    job.Dispose();
                }
            });
        }

        private bool AddPhysicsComponents(GameObject targetSplat, string sourceSplatPath, string meshAssetPath, string fullPath, int splatType, Dictionary<string, object> parameters, MeshBake job)
        {
            if (!File.Exists(fullPath))
            {
                Debug.LogError($"Mesh file does not exist at: {fullPath}");
                return false;
            }

            AssetDatabase.ImportAsset(meshAssetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);

            Mesh generatedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshAssetPath);
            if (generatedMesh == null)
            {
                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(meshAssetPath))
                {
                    if (asset is Mesh mesh)
                    {
                        generatedMesh = mesh;
                        break;
                    }
                }
            }

            if (targetSplat == null || HasSplatRenderer(targetSplat) ||
                !job.Matches(GetUsplatCsvPathFromSplat(targetSplat)) || !job.Owns(fullPath))
            {
                Debug.LogWarning("Splat source or generated mesh changed during import.");
                return false;
            }

            if (!MeshBake.CanCollide(generatedMesh, splatType == 0, targetSplat.GetComponent<MeshCollider>()))
            {
                Debug.LogError($"No usable triangle mesh in {meshAssetPath}.");
                return false;
            }

            string materialPath = SplatXRPackagePaths.GetAssetPath("Runtime/SplatXRBuildingBlocks/Renderer/Materials/InvisibleSplatMesh.mat");
            Material invisibleMaterial = AssetDatabase.LoadAssetAtPath<Material>(materialPath);

            if (invisibleMaterial == null || invisibleMaterial.shader == null)
            {
                Debug.LogWarning($"InvisibleSplatMesh material not found or has no shader. Creating temporary invisible material.");

                Shader invisibleShader = Shader.Find("Transparent/Diffuse");
                if (invisibleShader == null)
                {
                    invisibleShader = Shader.Find("Standard");
                }

                if (invisibleShader != null)
                {
                    invisibleMaterial = new Material(invisibleShader);
                    invisibleMaterial.name = "InvisibleSplatMesh (Runtime)";

                    if (invisibleMaterial.HasProperty("_Color"))
                    {
                        invisibleMaterial.SetColor("_Color", new Color(1, 1, 1, 0));
                    }
                    if (invisibleMaterial.HasProperty("_Mode"))
                    {
                        invisibleMaterial.SetFloat("_Mode", 3);
                    }
                    if (invisibleMaterial.HasProperty("_SrcBlend"))
                    {
                        invisibleMaterial.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    }
                    if (invisibleMaterial.HasProperty("_DstBlend"))
                    {
                        invisibleMaterial.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    }
                    if (invisibleMaterial.HasProperty("_ZWrite"))
                    {
                        invisibleMaterial.SetFloat("_ZWrite", 0);
                    }

                    invisibleMaterial.renderQueue = 3000;
                }
                else
                {
                    Debug.LogError("Could not find any suitable shader for invisible material.");
                    return false;
                }
            }

            var settings = new SplatPhysicsBuildingBlock.MeshGenerationSettings
            {
                splatType = splatType,
                meshThreshold = GetParameterValue(parameters, "Mesh Threshold", 0.5f),
                gaussianMeshScale = GetParameterValue(parameters, "Gaussian Mesh Scale", 1.5f),
                meshBaseFlattening = GetParameterValue(parameters, "Mesh Base Flattening", false),
                flattenPercentage = GetParameterValue(parameters, "Flatten Percentage", DefaultFlattenPercentage),
                flattenAxis = GetParameterValue(parameters, "Flatten Axis", 4)
            };
            string info = BuildMeshGenerationInfo(sourceSplatPath, meshAssetPath, generatedMesh, splatType, parameters);
            BindCollider(targetSplat, generatedMesh, invisibleMaterial, settings, info);
            Debug.Log($"Added Splat Physics to {targetSplat.name}");
            return true;
        }

        // Keep the entire scene edit undoable as one step, even after an
        // asynchronous external bake. Do not change another object's material.
        internal static void BindCollider(GameObject target, Mesh mesh, Material invisible,
            SplatPhysicsBuildingBlock.MeshGenerationSettings settings, string info)
        {
            const string action = "Apply Splat Physics";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(action);
            T Edit<T>() where T : Component
            {
                var old = target.GetComponent<T>();
                if (old == null) return Undo.AddComponent<T>(target);
                Undo.RegisterCompleteObjectUndo(old, action);
                return old;
            }

            try
            {
                var body = Edit<Rigidbody>();
                body.isKinematic = true;
                body.useGravity = false;
                var collider = Edit<MeshCollider>();
                collider.sharedMesh = null;
                collider.convex = settings.splatType == 0;
                collider.sharedMesh = mesh;
                if (collider.sharedMesh != mesh || collider.convex != (settings.splatType == 0))
                    throw new System.InvalidOperationException("The generated collider could not be assigned.");

                var filter = Edit<MeshFilter>();
                var renderer = Edit<MeshRenderer>();
                var block = Edit<SplatPhysicsBuildingBlock>();
                filter.sharedMesh = mesh;
                renderer.sharedMaterial = invisible;
                block.SetMeshGenerationInfo(info, settings);
                foreach (var component in new Component[] { body, collider, filter, renderer, block })
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(component);
                    EditorUtility.SetDirty(component);
                }
                Undo.CollapseUndoOperations(group);
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
        }

        private string BuildMeshGenerationInfo(string sourceSplatPath, string meshAssetPath, Mesh mesh, int splatType, Dictionary<string, object> parameters)
        {
            var info = new System.Text.StringBuilder();
            info.AppendLine($"Generated: {System.DateTime.Now:yyyy-MM-dd HH:mm}");
            info.AppendLine($"Source splat: {sourceSplatPath}");
            info.AppendLine($"Mesh: {meshAssetPath} ({mesh.vertexCount} vertices, {mesh.triangles.Length / 3} triangles)");

            string[] splatTypes = GetDropdownOptions("Splat Type");
            info.AppendLine($"Splat Type: {(splatType >= 0 && splatType < splatTypes.Length ? splatTypes[splatType] : splatType.ToString())}");

            if (splatType == 0)
            {
                info.AppendLine($"Mesh Threshold: {GetParameterValue(parameters, "Mesh Threshold", 0.5f):0.###}");
                info.AppendLine($"Gaussian Mesh Scale: {GetParameterValue(parameters, "Gaussian Mesh Scale", 1.5f):0.###}");

                if (GetParameterValue(parameters, "Mesh Base Flattening", false))
                {
                    string[] axes = GetDropdownOptions("Flatten Axis");
                    int axis = GetParameterValue(parameters, "Flatten Axis", 4);
                    info.AppendLine($"Mesh Base Flattening: On ({GetParameterValue(parameters, "Flatten Percentage", DefaultFlattenPercentage):0.###}%, axis {(axis >= 0 && axis < axes.Length ? axes[axis] : axis.ToString())})");
                }
                else
                {
                    info.AppendLine("Mesh Base Flattening: Off");
                }
            }

            info.Append($"Collider: {(splatType == 0 ? "Convex" : "Concave")} MeshCollider, kinematic Rigidbody");
            return info.ToString();
        }

        private static bool HasSplatRenderer(GameObject gameObject)
        {
            return gameObject.GetComponent<BaseRendererSplatXR>() != null ||
                   gameObject.GetComponent<LoDRendererSplatXR>() != null;
        }

        string GetUsplatCsvPathFromSplat(GameObject targetSplat)
        {
            BaseRendererSplatXR baseRenderer = targetSplat.GetComponent<BaseRendererSplatXR>();

            if (baseRenderer == null)
            {
                baseRenderer = targetSplat.GetComponentInChildren<BaseRendererSplatXR>();
            }

            if (baseRenderer != null && baseRenderer.splatFilePath != null)
            {
                return QuestLodBaker.CsvPath(baseRenderer.splatFilePath);
            }

            LoDRendererSplatXR lodRenderer = targetSplat.GetComponent<LoDRendererSplatXR>();

            if (lodRenderer == null)
            {
                lodRenderer = targetSplat.GetComponentInChildren<LoDRendererSplatXR>();
            }

            if (lodRenderer != null)
            {
                TextAsset lodSplatFile = lodRenderer.splatFilePathLow != null ? lodRenderer.splatFilePathLow
                                       : lodRenderer.splatFilePathMedium != null ? lodRenderer.splatFilePathMedium
                                       : lodRenderer.splatFilePathHigh;
                if (lodSplatFile != null)
                {
                    return QuestLodBaker.CsvPath(lodSplatFile);
                }
            }

            Debug.LogWarning($"Could not find BaseRendererSplatXR or LoDRendererSplatXR component with valid splatFilePath in {targetSplat.name} or its children.");
            return null;
        }

        private bool CreatePhysicsSplatMesh(string splatFilePath, int splatType, Dictionary<string, object> parameters, string meshOutputPath,
                                            string targetName, System.Action<bool> onFinished)
        {
            int meshTargetType = splatType;

            float meshThreshold = 0.5f;
            float meshSplatScale = 1.0f;
            bool meshBaseFlattening = false;
            float meshFlattenPercentage = GetParameterValue(parameters, "Flatten Percentage", DefaultFlattenPercentage);
            int meshFlattenAxis = GetParameterValue(parameters, "Flatten Axis", 4);

            if (splatType == 0)
            {
                meshThreshold = GetParameterValue(parameters, "Mesh Threshold", 0.5f);
                meshSplatScale = GetParameterValue(parameters, "Gaussian Mesh Scale", 1.5f);
                meshBaseFlattening = GetParameterValue(parameters, "Mesh Base Flattening", false);
            }

            try
            {
                return MeshSplat(splatFilePath, meshTargetType,
                    meshThreshold, meshSplatScale,
                    meshOutputPath, meshBaseFlattening,
                    meshFlattenPercentage, meshFlattenAxis,
                    targetName, onFinished);
            }
            catch (System.Exception ex)
            {
                Debug.LogError($"Error calling ImportSplat: {ex.Message}");
                return false;
            }
        }

        private bool MeshSplat(string splatFilePath, int meshTargetType,
                            float meshThreshold, float meshSplatScale,
                            string meshOutputPath, bool meshFlattenBase,
                            float meshFlattenPercentage, int meshFlattenAxis,
                            string targetName, System.Action<bool> onFinished)
        {
            string exeFileName = SplatXRMeshingTool.FileName;

            if (string.IsNullOrEmpty(splatFilePath))
            {
                Debug.LogWarning("No splat file selected.");
                return false;
            }

            string exePath = SplatXRMeshingTool.FindExecutable();
            if (exePath == null)
            {
                Debug.LogError(SplatXRMeshingTool.MissingMessage);
                return false;
            }

            #if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_STANDALONE_LINUX || UNITY_EDITOR_LINUX
            try
            {
                var chmodProcess = new System.Diagnostics.Process();
                chmodProcess.StartInfo.FileName = "chmod";
                chmodProcess.StartInfo.Arguments = $"+x \"{exePath}\"";
                chmodProcess.StartInfo.UseShellExecute = false;
                chmodProcess.StartInfo.RedirectStandardOutput = true;
                chmodProcess.StartInfo.RedirectStandardError = true;
                chmodProcess.StartInfo.CreateNoWindow = true;

                chmodProcess.Start();
                chmodProcess.WaitForExit();

                if (chmodProcess.ExitCode != 0)
                {
                    string error = chmodProcess.StandardError.ReadToEnd();
                    Debug.LogWarning($"Could not automatically set execute permissions. Error: {error}");
                    Debug.LogWarning($"Please manually run in Terminal: chmod +x \"{exePath}\"");
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"Could not set execute permissions automatically: {ex.Message}");
                Debug.LogWarning($"If you get an 'Access denied' error, please run this command in Terminal:\nchmod +x \"{exePath}\"");
            }
            #endif

            if (!string.IsNullOrEmpty(meshOutputPath) && !Directory.Exists(meshOutputPath))
            {
                Directory.CreateDirectory(meshOutputPath);
            }

            try
            {
                System.Collections.Generic.List<string> arguments = new System.Collections.Generic.List<string>();

                arguments.Add($"\"{splatFilePath}\"");

                if (!string.IsNullOrEmpty(meshOutputPath))
                {
                    arguments.Add($"--mesh_output_path \"{meshOutputPath}\"");
                }

                arguments.Add($"--mesh_is_object {(meshTargetType == 0 ? "true" : "false")}");

                if (meshTargetType == 0)
                {
                    arguments.Add(System.FormattableString.Invariant($"--mesh_threshold {meshThreshold}"));
                    arguments.Add(System.FormattableString.Invariant($"--mesh_splatscale {meshSplatScale}"));
                }

                if (meshFlattenBase)
                {
                    arguments.Add($"--mesh_flatten_base true");
                    arguments.Add(System.FormattableString.Invariant($"--mesh_flatten_percentage {meshFlattenPercentage}"));
                    arguments.Add($"--mesh_flatten_axis {meshFlattenAxis}");
                }

                return SplatXRMeshingTool.Run(exePath, string.Join(" ", arguments), $"Generating physics mesh for {targetName}", onFinished);
            }
            catch (System.Exception e)
            {
                string errorMsg = $"Error running {exeFileName}: {e.Message}";

                #if UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX || UNITY_STANDALONE_LINUX || UNITY_EDITOR_LINUX
                if (e.Message.Contains("Access denied") || e.Message.Contains("Permission denied"))
                {
                    errorMsg += $"\n\nThe executable does not have execute permissions. Please run this command in Terminal:\nchmod +x \"{exePath}\"";
                }
                #endif

                Debug.LogError(errorMsg);
                return false;
            }
        }
    }
}
