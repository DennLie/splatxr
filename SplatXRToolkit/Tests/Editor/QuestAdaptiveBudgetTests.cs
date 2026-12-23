using NUnit.Framework;

namespace SplatXR.Tests
{
    public sealed class QuestAdaptiveBudgetTests
    {
        private QuestAdaptiveBudget budget;
        private int frame;

        [SetUp]
        public void SetUp()
        {
            frame = 0;
            budget = default;
        }

        private void Run(int count, float ms, float hz = 72f, bool matching = true)
        {
            for (int i = 0; i < count; ++i) budget.Sample(frame++, ms * .001f, hz, matching);
        }

        [Test]
        public void MissingOrInvalidTimingCannotChangeLimits()
        {
            Run(80, 0);
            Run(80, float.NaN);
            Run(80, float.PositiveInfinity);
            Run(80, 500);
            Run(80, 50, 0);
            Run(80, 50, 1000);
            Run(80, 50, float.NaN);
            Assert.AreEqual(1f, budget.Scale);
            Assert.AreEqual(0, budget.GpuMs);
            Assert.AreEqual(0, budget.RefreshHz);
            Run(4, 20);
            Assert.AreEqual(.75f, budget.Scale);
            Run(100, 0);
            Assert.AreEqual(.75f, budget.Scale, "A temporary XR stats outage must not raise the workload.");
        }

        [Test]
        public void ARefreshChangeUsesTheActualDisplayRate()
        {
            Run(90, 10.1f, 72);
            Assert.AreEqual(1f, budget.Scale);
            Run(3, 10.1f, 90);
            Assert.Less(budget.Scale, 1f);
            Assert.AreEqual(90f, budget.RefreshHz);
            Assert.AreEqual(10.1f, budget.GpuMs, 1e-4);
        }

        [Test]
        public void IgnoreSingleSpikesDuplicateCallbacksHiddenFramesAndStaleOrders()
        {
            Run(10, 9);
            for (int i = 0; i < 80; ++i) budget.Sample(frame, .028f, 72, true);
            frame++;
            Run(1, 25);
            Assert.AreEqual(1f, budget.Scale);
            ++frame; // a gap in submissions
            Run(2, 20);
            Run(200, 19, 72, false);
            Assert.AreEqual(1f, budget.Scale);
            Run(3, 25);
            Assert.AreEqual(.75f, budget.Scale);
            Run(100, 19, 72, false);
            Run(6, 25);
            Assert.AreEqual(.75f, budget.Scale, "Wait for the changed order and six settled measurements.");
            Run(3, 25);
            Assert.AreEqual(.50f, budget.Scale);
        }

        [Test]
        public void RepeatedAlternatingMissesTriggerRelief()
        {
            Run(1, 5);
            for (int i = 0; i < 3; ++i)
            {
                Run(1, 16);
                Run(1, 6);
            }
            Assert.Less(budget.Scale, 1);
        }

        [Test]
        public void RestoreDetailOnlyAfterSustainedHeadroom()
        {
            Run(4, 20);
            Assert.AreEqual(.75f, budget.Scale);
            Run(6, 6);
            Run(44, 7);
            Assert.AreEqual(.75f, budget.Scale);
            Run(1, 7);
            Assert.AreEqual(.8f, budget.Scale);
            Run(300, 11);
            Assert.AreEqual(.8f, budget.Scale);
            Run(400, 6);
            Assert.AreEqual(1f, budget.Scale);
        }

        [Test]
        public void NeverEnableAnUnlimitedCapOrTurnAPositiveCapOff()
        {
            Assert.AreEqual(int.MaxValue, budget.Limit(int.MaxValue));
            Run(500, 60, 90);
            Assert.AreEqual(.25f, budget.Scale);
            Assert.AreEqual(75000, budget.Limit(300000));
            Assert.AreEqual(1, budget.Limit(1));
            Assert.AreEqual(0, budget.Limit(0));
            Assert.AreEqual(15e6f, budget.LimitPixels(60e6f));
            Assert.AreEqual(0, budget.LimitPixels(0));
            Assert.AreEqual(0, budget.LimitPixels(-1));
        }

        [TestCase(72f)]
        [TestCase(90f)]
        public void SettlesAfterAChangeInDrawingCostWithDelayedSelections(float hz)
        {
            // Synthetic load. The displayed budget trails each request by five
            // frames. Vary GPU time slightly and include one unrelated long frame.
            float applied = 1;
            int delayed = 0, changes = 0;
            for (int i = 0; i < 560; ++i)
            {
                if (delayed > 0 && --delayed == 0) applied = budget.Scale;
                float ms = i == 34 ? 38 : (i < 80 ? 6f : 4f + 15f * applied) + (i % 3 - 1) * .04f;
                float old = budget.Scale;
                budget.Sample(i, ms * .001f, hz, applied == old);
                if (budget.Scale != old)
                {
                    Assert.AreEqual(0, delayed);
                    delayed = 5;
                    ++changes;
                }
                if (i < 80) Assert.AreEqual(1f, budget.Scale);
                if (i > 260) Assert.Less(ms, 1000f / hz);
            }
            Assert.That(changes, Is.InRange(2, 8));
            Assert.That((4f + 15f * applied) * hz / 1000f, Is.InRange(.66f, .86f));
        }
    }
}
