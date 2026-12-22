using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SplatXR.Tests
{
    public class QuestPortalSetupTests
    {
        [TestCase("valid")]
        [TestCase("duplicate")]
        [TestCase("missingLayer")]
        [TestCase("mainSeesLayer")]
        [TestCase("disabled")]
        public void AssignmentIsAtomicAndUndoable(string scenario)
        {
            if (GraphicsSettings.currentRenderPipeline != null)
                Assert.Ignore("Requires the Built-in Render Pipeline.");
            var root = new GameObject("Portal setup test");
            const int layer = 8, mask = 1 << layer;
            var main = root.AddComponent<Camera>();
            main.tag = "MainCamera";
            main.depth = 7;
            main.cullingMask = scenario == "mainSeesLayer" ? -1 : ~mask;

            Camera Eye(Camera.StereoscopicEye side)
            {
                var obj = new GameObject(side.ToString());
                obj.transform.SetParent(root.transform, false);
                var cam = obj.AddComponent<Camera>();
                cam.depth = 2;
                cam.cullingMask = mask;
                cam.stereoTargetEye = StereoTargetEyeMask.Both;
                obj.AddComponent<BlendingPortalCamera>().targetStereoscopicEye = side;
                return cam;
            }

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                var right = Eye(Camera.StereoscopicEye.Right);
                var left = Eye(Camera.StereoscopicEye.Left);
                if (scenario == "duplicate") Eye(Camera.StereoscopicEye.Left);
                if (scenario == "missingLayer") right.cullingMask = 1;
                if (scenario == "disabled") right.enabled = false;
                var obj = new GameObject("Splats") { layer = layer };
                obj.SetActive(false);
                obj.transform.SetParent(root.transform, false);
                var splat = obj.AddComponent<BaseRendererSplatXR>();
                splat.useQuestRenderer = splat.questUsePortalPair = true;

                using (var serialized = new SerializedObject(splat))
                {
                    string error = BaseRendererSplatXREditor.SetUpPortalPair(serialized, main);
                    serialized.ApplyModifiedProperties();
                    Undo.FlushUndoRecordObjects();
                    if (scenario == "valid")
                    {
                        Assert.IsNull(error);
                        Assert.AreSame(left.GetComponent<BlendingPortalCamera>(), splat.questPortalLeft);
                        Assert.AreSame(right.GetComponent<BlendingPortalCamera>(), splat.questPortalRight);
                        Assert.AreEqual(StereoTargetEyeMask.None, left.stereoTargetEye);
                        Assert.AreEqual(StereoTargetEyeMask.None, right.stereoTargetEye);
                        Assert.AreEqual(5, left.depth);
                        Assert.AreEqual(6, right.depth);
                        Undo.RevertAllDownToGroup(group);
                    }
                    else Assert.IsNotEmpty(error);
                }
                Assert.IsNull(splat.questPortalLeft);
                Assert.IsNull(splat.questPortalRight);
                Assert.AreEqual(2, left.depth);
                Assert.AreEqual(2, right.depth);
                Assert.AreEqual(StereoTargetEyeMask.Both, left.stereoTargetEye);
                Assert.AreEqual(StereoTargetEyeMask.Both, right.stereoTargetEye);
                Assert.AreEqual(mask, left.cullingMask);
                Assert.AreEqual(scenario == "missingLayer" ? 1 : mask, right.cullingMask);
                Assert.AreEqual(scenario == "mainSeesLayer" ? -1 : ~mask, main.cullingMask);
            }
            finally
            {
                if (Undo.GetCurrentGroup() >= group) Undo.RevertAllDownToGroup(group);
                Object.DestroyImmediate(root);
            }
        }
    }
}
