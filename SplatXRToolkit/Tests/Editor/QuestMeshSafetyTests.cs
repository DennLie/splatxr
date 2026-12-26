using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Bake = SplatXR.SplatPhysicsBlock.MeshBake;

namespace SplatXR.Tests
{
    internal sealed class QuestMeshSafetyTests
    {
        private string folder, source, priorMesh, priorPly;
        private const string Obj = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "SplatMeshTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            source = Path.Combine(folder, "desk.csv");
            priorMesh = Path.Combine(folder, "desk_converted_mesh.obj");
            priorPly = Path.Combine(folder, "desk_converted.ply");
            File.WriteAllText(source, "source");
            File.WriteAllText(priorMesh, "untouched mesh");
            File.WriteAllText(priorPly, "untouched ply");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Assert.AreEqual("source", File.ReadAllText(source));
                Assert.AreEqual("untouched mesh", File.ReadAllText(priorMesh));
                Assert.AreEqual("untouched ply", File.ReadAllText(priorPly));
            }
            finally
            {
                foreach (var path in Directory.GetFiles(folder)) File.Delete(path);
                Directory.Delete(folder);
            }
        }

        [TestCase(MeshTopology.Triangles, true)]
        [TestCase(MeshTopology.Points, false)]
        [TestCase(MeshTopology.Lines, false)]
        public void PhysicsMeshRequiresTriangleInputBeforeChangingTheSplat(MeshTopology topology, bool valid)
        {
            Assert.IsFalse(Bake.IsTriangleMesh(null));
            var mesh = new Mesh();
            try
            {
                Assert.IsFalse(Bake.IsTriangleMesh(mesh));
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right, Vector3.forward };
                Assert.IsFalse(Bake.IsTriangleMesh(mesh));
                mesh.SetIndices(topology == MeshTopology.Lines ? new[] { 0, 1, 2, 3 } :
                    new[] { 0, 1, 2 }, topology, 0);
                Assert.AreEqual(valid, Bake.IsTriangleMesh(mesh));
                mesh.subMeshCount = 2;
                mesh.SetIndices(new[] { 0, 2, 3 }, MeshTopology.Triangles, 1);
                Assert.AreEqual(valid, Bake.IsTriangleMesh(mesh));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PhysicsMeshKeepsExistingFilesAfterFailureOrCancel(bool withOutput)
        {
            string path;
            using (var job = new Bake(source))
            {
                Assert.AreNotEqual(priorPly, job.Ply);
                Assert.AreNotEqual(priorMesh, job.Result);
                Assert.AreEqual(job.DirectoryPath, Path.GetDirectoryName(job.Result));
                Assert.AreEqual(Path.GetFileNameWithoutExtension(job.Ply) + "_mesh.obj", Path.GetFileName(job.Result));
                path = job.DirectoryPath;
                File.WriteAllText(job.Ply, "partial");
                if (withOutput) File.WriteAllText(job.Result, Obj);
            }
            Assert.IsFalse(Directory.Exists(path));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PhysicsMeshPublishesOnlyNewFiles(bool skipMeta)
        {
            using var job = new Bake(source);
            File.WriteAllText(job.Result, Obj);
            if (skipMeta) File.WriteAllText(Path.Combine(folder, "desk_converted_mesh_2.obj.meta"), "owned");
            var copy = job.Publish(folder);
            Assert.AreEqual(Path.Combine(folder, $"desk_converted_mesh_{(skipMeta ? 3 : 2)}.obj"), copy);
            Assert.AreEqual(Obj, File.ReadAllText(copy));
            if (skipMeta) Assert.AreEqual("owned", File.ReadAllText(Path.Combine(folder, "desk_converted_mesh_2.obj.meta")));
        }

        [Test]
        public void PhysicsMeshRejectsChangedSourceEvenIfFileNameAndSizeMatch()
        {
            using var job = new Bake(source);
            var modified = File.GetLastWriteTimeUtc(source);
            Assert.IsTrue(job.Matches(source));
            Assert.IsFalse(job.Matches(priorPly));
            File.WriteAllText(source, "change");
            try
            {
                File.SetLastWriteTimeUtc(source, modified);
                Assert.IsFalse(job.Matches(source));
            }
            finally
            {
                File.WriteAllText(source, "source");
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PhysicsMeshVerifiesTheCandidateWithARealCollider(bool convex)
        {
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.up * 2, Vector3.forward };
                mesh.triangles = new[] { 0, 1, 2 };
                Assert.IsFalse(Bake.IsTriangleMesh(mesh));
                Assert.IsFalse(Bake.CanCollide(mesh, convex));
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right, Vector3.forward };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 3, 1, 1, 3, 2 };
                Assert.IsTrue(Bake.IsTriangleMesh(mesh));
                Assert.IsTrue(Bake.CanCollide(mesh, convex));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        public void PhysicsMeshCanRebindAndUndoAnImportedCollider(int type)
        {
            string path = "Assets/ColliderProbe-" + Guid.NewGuid().ToString("N") + ".obj";
            var target = new GameObject("Collider import");
            var shader = Shader.Find("SplatXR/InvisibleSplatMeshShader");
            Assert.IsNotNull(shader);
            var material = new Material(shader);
            bool written = false;
            try
            {
                var old = target.AddComponent<Rigidbody>();
                old.mass = 7;
                old.useGravity = true;
                var contents = "v 0 0 0\nv 0 1 0\nv 1 0 0\nv 0 0 1\n" +
                    "f 1 2 3\nf 1 3 4\nf 1 4 2\nf 2 4 3\n";
                using (var stream = new StreamWriter(new FileStream(path, FileMode.CreateNew)))
                    stream.Write(contents);
                written = true;
                UnityEditor.AssetDatabase.ImportAsset(path, UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                var mesh = UnityEditor.AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Assert.IsNotNull(mesh);
                Assert.IsTrue(Bake.CanCollide(mesh, type == 0));
                var settings = new SplatPhysicsBuildingBlock.MeshGenerationSettings { splatType = type };
                SplatPhysicsBlock.BindCollider(target, mesh, material, settings, "probe");
                var collider = target.GetComponent<MeshCollider>();
                Assert.IsTrue(collider);
                Assert.AreEqual(type == 0, collider.convex);
                Assert.AreSame(mesh, collider.sharedMesh);
                Assert.AreSame(mesh, target.GetComponent<MeshFilter>().sharedMesh);
                Assert.AreSame(material, target.GetComponent<MeshRenderer>().sharedMaterial);
                Assert.AreEqual("probe", target.GetComponent<SplatPhysicsBuildingBlock>().MeshGenerationInfo);
                Assert.IsTrue(old.isKinematic);
                Assert.IsFalse(old.useGravity);
                Assert.AreEqual(7, old.mass);
                // The bounds diagonal only grazes a vertex of the reflected tetrahedron.
                Vector3 interior = Vector3.zero;
                foreach (Vector3 v in mesh.vertices) interior += v;
                interior /= mesh.vertexCount;
                float reach = mesh.bounds.size.magnitude + 1;
                Assert.IsTrue(collider.Raycast(new Ray(interior + Vector3.forward * reach, Vector3.back),
                    out var hit, reach * 2));
                Assert.AreSame(collider, hit.collider);
                Assert.That(hit.distance, Is.InRange(reach - mesh.bounds.size.z, reach));
                UnityEditor.Undo.PerformUndo();
                Assert.IsFalse(target.GetComponent<MeshCollider>());
                Assert.IsFalse(target.GetComponent<MeshFilter>());
                Assert.IsFalse(target.GetComponent<MeshRenderer>());
                Assert.IsFalse(target.GetComponent<SplatPhysicsBuildingBlock>());
                Assert.AreSame(old, target.GetComponent<Rigidbody>());
                Assert.IsFalse(old.isKinematic);
                Assert.IsTrue(old.useGravity);
                Assert.AreEqual(7, old.mass);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(material);
                if (written) UnityEditor.AssetDatabase.DeleteAsset(path);
            }
        }

        [Test]
        public void PhysicsMeshRejectsAbsentAndTruncatedCandidates()
        {
            using var job = new Bake(source);
            Assert.Throws<FileNotFoundException>(() => job.Publish(folder));
            File.WriteAllText(job.Result, "");
            Assert.Throws<InvalidDataException>(() => job.Publish(folder));
            Assert.AreEqual(3, Directory.GetFiles(folder).Length);
        }

        [Test]
        public void PhysicsMeshUsesOrdinaryNameOnFirstGeneration()
        {
            File.WriteAllText(Path.Combine(folder, "new object.csv"), "new source");
            using var job = new Bake(Path.Combine(folder, "new object.csv"));
            File.WriteAllText(job.Result, Obj);
            var first = job.Publish(folder);
            Assert.AreEqual(Path.Combine(folder, "new object_converted_mesh.obj"), first);
            Assert.AreEqual(Obj, File.ReadAllText(first));
        }
    }
}
