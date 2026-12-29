using NUnit.Framework;
using UnityEngine;

namespace SplatXR.Tests
{
    public sealed class QuestPassageTests
    {
        [Test]
        public void APassageHasItsOwnPresentationReceiptAndAnIndependentRibbon()
        {
            var sdk = typeof(QuestSplatField).Assembly;
            Assert.IsNotNull(sdk.GetType("SplatXR.PassageClock"));
            Assert.IsNotNull(sdk.GetType("SplatXR.PassageRibbon"));
            Assert.IsNotNull(typeof(QuestSplatField).GetMethod("Passage"));
            Assert.IsNotNull(typeof(QuestSubmission).GetField("Passage"));
        }

        [Test]
        public void ExclusiveFieldReservesItsOwnSlotAndTwoMetres()
        {
            var field = QuestSplatField.Passage(Vector3.forward, 65.5, 1.6f, -1, 2);
            Assert.IsTrue(field.IsPassage && field.Active);
            Assert.AreEqual(0, field.Family);
            Assert.AreEqual(1f, field.Clock.z);
            Assert.AreEqual(1.5f, field.Clock.x);
            Assert.AreEqual(new Vector4(0, 0, 1, 0), field.Signal);
            Assert.AreEqual(2f, field.WithQuietZone(0).QuietRadius);
            Assert.AreEqual(4f, field.WithQuietZone(4).QuietRadius);
            Assert.AreEqual(field, field.WithInfluence(Vector3.right, 1).WithEmitter()
                .WithPainting(QuestFieldPattern.Oil, Vector3.one, 1f));
            Assert.IsFalse(QuestSplatField.Passage(default, 0, float.NaN, 0, 0).Active);
            Assert.IsFalse(QuestSplatField.Passage(Vector3.positiveInfinity, 0, 1, 1, 1).Active);
            Assert.IsFalse(QuestSplatField.Passage(default, -1, 1, 1, 1).Active);
            for (int id = 1; id <= 160; ++id)
                Assert.IsFalse(QuestSplatField.Sample((QuestFieldPattern)id, default, 0, Vector3.one, 1).IsPassage);
        }

        [Test]
        public void AVerifiedFallbackCanCutOnlyOnItsOwnCurrentTicket()
        {
            PassageClock clock = default;
            Assert.IsFalse(clock.FinishVerifiedLoad(0));
            ulong prior = 0;
            for (int pass = 0; pass < 2; ++pass)
            {
                Assert.IsTrue(clock.Begin(0));
                for (int i = 0; i < 250; ++i) Assert.IsTrue(clock.AdvanceWithoutAudio(1.0 / 72));
                ulong ticket = clock.ReleaseConfirmed();
                Assert.AreNotEqual(0, ticket);
                Assert.IsFalse(clock.FinishVerifiedLoad(prior));
                if (pass == 0)
                {
                    Assert.IsTrue(clock.Failed(ticket));
                    Assert.IsTrue(clock.Failed(clock.Pending));
                    Assert.IsFalse(clock.FinishVerifiedLoad(ticket));
                    Assert.IsFalse(clock.FinishVerifiedLoad(0));
                    Assert.IsFalse(clock.FinishResident());
                    Assert.IsTrue(clock.Retry());
                    Assert.IsFalse(clock.FinishVerifiedLoad(ticket));
                    ticket = clock.Pending;
                }
                Assert.IsTrue(clock.FinishVerifiedLoad(ticket));
                Assert.Zero(clock.Pending);
                Assert.IsFalse(clock.Active);
                Assert.IsFalse(clock.FinishVerifiedLoad(ticket));
                Assert.IsFalse(clock.Ready(ticket, 5));
                prior = ticket;
            }
        }

        [Test]
        public void ReleaseRequiresAFullFadeAndStaleCallbacksCannotPublish()
        {
            PassageClock clock = default;
            Assert.IsFalse(clock.Begin(double.PositiveInfinity));
            Assert.IsTrue(clock.Begin(61.5));
            Assert.IsFalse(clock.Begin(61.5));
            Assert.IsFalse(clock.Advance(61.4, 1, 1));
            Assert.IsTrue(clock.Advance(61.9, 1, 1));
            Assert.Zero(clock.Frame.U);
            Assert.Zero(clock.ReleaseConfirmed());
            Assert.IsTrue(clock.Advance(64.5, 1, 1));
            Assert.LessOrEqual(clock.Frame.U, 1f / 48f);
            Assert.AreEqual(.5f, clock.Frame.Beat64);
            for (int i = 0; i < 250; ++i) Assert.IsTrue(clock.AdvanceWithoutAudio(1.0 / 90));
            Assert.AreEqual(PassageStage.Covered, clock.Stage);
            ulong one = clock.ReleaseConfirmed();
            Assert.AreNotEqual(0, one);
            Assert.IsFalse(clock.Resident);
            Assert.IsFalse(clock.FinishResident());
            Assert.IsTrue(clock.Failed(one));
            Assert.AreEqual(PassageStage.Restoring, clock.Stage);
            Assert.IsFalse(clock.Ready(one, clock.Beat));
            Assert.IsTrue(clock.Failed(clock.Pending));
            Assert.AreEqual(PassageStage.RetryRequired, clock.Stage);
            Assert.IsTrue(clock.Retry());
            ulong replacement = clock.Pending;
            Assert.AreNotEqual(one, replacement);
            Assert.IsFalse(clock.Ready(replacement, clock.Beat - .1));
            Assert.IsTrue(clock.Ready(replacement, clock.Beat));
            Assert.IsFalse(clock.Failed(replacement));
            float previous = clock.Frame.U;
            for (int i = 0; i < 280 && clock.Active; ++i)
            {
                Assert.IsTrue(clock.AdvanceWithoutAudio(1.0 / 90));
                float u = clock.Frame.U;
                Assert.LessOrEqual(u, previous);
                Assert.LessOrEqual(previous - u, .021f);
                previous = u;
            }
            Assert.IsFalse(clock.Active);
            Assert.Zero(clock.Frame.U);
            Assert.IsTrue(clock.Begin(1));
            for (int i = 0; i < 220; ++i) clock.AdvanceWithoutAudio(1.0 / 72);
            ulong two = clock.ReleaseConfirmed();
            Assert.AreNotEqual(0, two);
            Assert.AreNotEqual(one, two);
            Assert.IsTrue(clock.Abort());
            Assert.IsFalse(clock.Ready(two, clock.Beat));
            Assert.IsTrue(clock.Ready(clock.Pending, clock.Beat));
            Assert.IsTrue(clock.FinishResident());
        }
    }
}
