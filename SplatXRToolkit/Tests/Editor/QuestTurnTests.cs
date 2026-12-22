using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public class QuestTurnTests
    {
        private QuestTurnTracker tracker;
        private readonly object firstCamera = new object();
        private readonly object otherCamera = new object();

        [SetUp]
        public void Reset() => tracker = default;

        private QuestTurn Yaw(int frame, float degrees, object camera = null) =>
            tracker.Sample(camera ?? firstCamera, frame / 72.0, Quaternion.Euler(0, degrees, 0));

        [Test]
        public void LeadRequiresTwoConsistentSamplesAndStopsAtReversal()
        {
            Assert.AreEqual(0.033f, Yaw(0, 0).Interval(0.033f));
            QuestTurn first = Yaw(1, 2);
            Assert.IsFalse(first.Predicting);
            Assert.AreEqual(0.020f, first.Interval(0.033f));
            Assert.AreEqual(0.010f, first.Interval(0.010f));
            Assert.AreEqual(0, first.Interval(0));
            QuestTurn steady = Yaw(2, 4);
            Assert.IsTrue(steady.Predicting);
            Assert.IsFalse(steady.DetailHint(QuestTurnMode.FasterUpdates).Predicting);
            Assert.IsTrue(steady.DetailHint(QuestTurnMode.Anticipate).Predicting);
            Assert.IsFalse(Yaw(3, 2).Predicting);
            Assert.IsTrue(Yaw(4, 0).Predicting);
            QuestTurn stopped = Yaw(5, 0);
            Assert.IsFalse(stopped.Predicting);
            Assert.AreEqual(0.033f, stopped.Interval(0.033f));
        }

        [Test]
        public void TrackingJumpsMissedSamplesAndCameraChangesDiscardHistory()
        {
            Yaw(0, 0);
            Yaw(1, 2);
            Assert.IsFalse(Yaw(2, 4, otherCamera).Predicting);
            Assert.IsFalse(Yaw(3, 6, otherCamera).Predicting);
            Assert.IsTrue(Yaw(4, 8, otherCamera).Predicting);
            Assert.IsFalse(Yaw(4, 9, otherCamera).Predicting);
            Yaw(5, 11, otherCamera);
            Assert.IsFalse(Yaw(6, 120, otherCamera).Predicting);
            Yaw(7, 122, otherCamera);
            Assert.IsFalse(Yaw(20, 124, otherCamera).Predicting);
            Assert.IsFalse(Yaw(21, 126, otherCamera).Predicting);
        }

        [Test]
        public void WrappedYawAndNegatedQuaternionDescribeTheSameMovement()
        {
            Yaw(0, 177);
            Yaw(1, 179);
            var q = Quaternion.Euler(0, -179, 0);
            QuestTurn turn = tracker.Sample(firstCamera, 2 / 72.0, new Quaternion(-q.x, -q.y, -q.z, -q.w));
            Assert.IsTrue(turn.Predicting);
            Assert.Greater(turn.Limits(Matrix4x4.identity, false).y, 1.15f);
            Assert.AreEqual(0.033f, Yaw(3, -179.1f).Interval(0.033f));
        }

        [Test]
        public void RollAloneNeverRequestsExtraWork()
        {
            for (int i = 0; i < 10; ++i)
            {
                var motion = tracker.Sample(firstCamera, i / 72.0, Quaternion.Euler(0, 0, i * 4));
                Assert.AreEqual(0.033f, motion.Interval(0.033f));
                Assert.IsFalse(motion.Predicting);
            }
        }

        [TestCase(3, 0)]
        [TestCase(-3, 0)]
        [TestCase(0, 3)]
        [TestCase(0, -3)]
        [TestCase(4, -4)]
        public void PaddedUnionCanOnlyExpandAndPreservesDepth(int x, int y)
        {
            var turn = new QuestTurn(new Vector2(x, y));
            foreach (float offset in new[] { -0.22f, 0.22f })
            {
                var projection = Matrix4x4.Perspective(95f, 0.93f, 0.05f, 150f);
                projection.m02 = offset;
                projection.m12 = -offset * 0.5f;
                Vector4 b = turn.Limits(projection, false);
                Assert.LessOrEqual(b.x, -1.15f);
                Assert.GreaterOrEqual(b.y, 1.15f);
                Assert.LessOrEqual(b.z, -1.15f);
                Assert.GreaterOrEqual(b.w, 1.15f);
                Assert.AreEqual(x < 0, b.x < -1.15f);
                Assert.AreEqual(x > 0, b.y > 1.15f);
                Assert.AreEqual(y < 0, b.z < -1.15f);
                Assert.AreEqual(y > 0, b.w > 1.15f);
                var padded = QuestTurn.Expand(projection, b);
                Assert.AreEqual(projection.GetRow(2), padded.GetRow(2));
                Assert.AreEqual(projection.GetRow(3), padded.GetRow(3));
                foreach (float sx in new[] { -1.15f, 1.15f })
                    foreach (float sy in new[] { -1.15f, 1.15f })
                    {
                        var p = projection.inverse * new Vector4(sx, sy, 0.5f, 1);
                        var q = padded * p;
                        Assert.LessOrEqual(Mathf.Abs(q.x), q.w + 1e-5f);
                        Assert.LessOrEqual(Mathf.Abs(q.y), q.w + 1e-5f);
                    }
            }
        }

        [Test]
        public void AdvancingPriorityKeepsCurrentPixelEstimateAndTheOtherEye()
        {
            var plain = new QuestLodEye(Matrix4x4.identity, Matrix4x4.identity);
            var lead = new QuestLodEye(Matrix4x4.identity, Matrix4x4.identity, new QuestTurn(Vector2.right * 3f));
            var view = new QuestLodView { SplatBudget = 5, HalfSize = Vector2.one * 512, Near = 0.1f, Far = 10f };
            var trailing = new Bounds(Vector3.left * 1.06f, Vector3.one * 0.2f);
            var leading = new Bounds(Vector3.right * 1.16f, Vector3.one * 0.3f);
            var unshifted = plain.Project(leading.center, 0.2f, view);
            var shifted = lead.Project(leading.center, 0.2f, view);
            Assert.Greater(shifted.AngularScale, unshifted.AngularScale);
            Assert.AreEqual(unshifted.VisibleArea(1, 1, view.HalfSize), shifted.VisibleArea(1, 1, view.HalfSize));

            void Check(QuestLodEye left, QuestLodEye right, int count)
            {
                var cells = new[] { new QuestLodCell(0, 64, 0), new QuestLodCell(64, 64, 21) };
                var planner = new QuestLodPlanner(cells, 128, new Vector4[2]);
                view.Left = left;
                view.Right = right;
                planner.Begin(view, Matrix4x4.identity);
                planner.Consider(0, trailing, Matrix4x4.identity, true, true);
                planner.Consider(1, leading, Matrix4x4.identity, true, true);
                planner.Refine();
                Assert.IsTrue(planner.Range(0, out _, out int a, out _));
                Assert.IsTrue(planner.Range(1, out _, out int b, out _));
                Assert.AreEqual(count, b);
                Assert.AreEqual(5, a + b);
                Assert.IsFalse(planner.OverBudget);
            }
            Check(plain, plain, 1);
            Check(plain, lead, 4);
            Check(lead, plain, 4);
        }
    }
}
