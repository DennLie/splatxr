using System;
using NUnit.Framework;
using SplatXR;
using UnityEngine;
using Cue = ScanBeatTrack.Cue;

// Run these synchronous tests in a Play Mode test assembly with the two
// game-side scripts and a reference to SplatXRToolkit.Runtime.
public sealed class ScanBeatTrackChecks
{
    GameObject scan;
    SplatAudioResponse signal;
    ScanBeatTrack track;

    [SetUp]
    public void Start()
    {
        scan = new GameObject("silent cue checks");
        scan.AddComponent<BaseRendererSplatXR>().enabled = false;
        signal = scan.AddComponent<SplatAudioResponse>();
        signal.beatHalfLife = .125f;
        ScanSignalSetup.MusicColorsAndHitMotion(signal);
        track = new ScanBeatTrack(new Cue(1, .5f), new Cue(1.25, 1f), new Cue(1.25, .6f));
    }

    [TearDown]
    public void End() => UnityEngine.Object.DestroyImmediate(scan);

    [Test]
    public void RejectsInvalidTracksAndPreservesTheScheduledTimes()
    {
        Assert.Throws<ArgumentNullException>(() => new ScanBeatTrack(null));
        Assert.Throws<ArgumentException>(() => new ScanBeatTrack(new Cue(2), new Cue(1)));
        Assert.Throws<ArgumentException>(() => new ScanBeatTrack(new Cue(double.NaN)));
        Assert.Throws<ArgumentException>(() => new ScanBeatTrack(new Cue(double.PositiveInfinity)));
        Assert.Throws<ArgumentException>(() => new ScanBeatTrack(new Cue(1, float.NaN)));
        Assert.Throws<ArgumentException>(() => new ScanBeatTrack(new Cue(1, 0)));
        Assert.Throws<ArgumentException>(() => new ScanBeatTrack(new Cue(1, 1.1f)));
        var cues = new[] { new Cue(.125) };
        var snapshot = new ScanBeatTrack(cues);
        cues[0] = new Cue(2);
        Assert.AreEqual(1f, snapshot.PeakLevel(.125));
        Assert.AreEqual(1, track.FirstAtOrAfter(1.25));
        Assert.AreEqual(3, track.FirstAtOrAfter(1.251));
        Assert.Throws<ArgumentOutOfRangeException>(() => track.FirstAtOrAfter(double.NaN));
    }

    [Test]
    public void HoldsFutureEventsAndConsumesEachIndexOnce()
    {
        Assert.IsFalse(track.Dispatch(.5));
        Assert.IsFalse(track.Arm(signal, -1));
        Assert.IsFalse(track.Arm(signal, 4));
        Assert.IsTrue(track.Arm(signal));
        Assert.IsTrue(track.Dispatch(.999));
        Assert.AreEqual(0, track.NextIndex);
        Assert.IsTrue(track.Dispatch(1));
        Assert.AreEqual(.5f, signal.Beat);
        Assert.AreEqual(1, track.NextIndex);
        Assert.IsTrue(signal.SetFrame(.4f, .2f, .1f, 0));
        Assert.IsTrue(track.Dispatch(1));
        Assert.AreEqual(0, signal.Beat);
        Assert.AreEqual(new Vector3(.4f, .2f, .1f), signal.Bands);
        Assert.IsTrue(track.Dispatch(1.25));
        Assert.AreEqual(1f, signal.Beat);
        Assert.AreEqual(3, track.NextIndex);
        Assert.AreEqual(new Vector3(.4f, .2f, .1f), signal.Bands);
    }

    [Test]
    public void SkippedUpdatesKeepTheOriginalEventAgesAndTheGameHit()
    {
        var overlapping = new ScanBeatTrack(new Cue(2), new Cue(2.125, .35f), new Cue(3));
        Assert.IsTrue(overlapping.Arm(signal));
        Assert.IsTrue(overlapping.Dispatch(2.125));
        Assert.AreEqual(.5f, signal.Beat, .00001f);
        Assert.AreEqual(2, overlapping.NextIndex);
        signal.Hit(.75f);
        Assert.IsTrue(overlapping.Dispatch(3.125));
        Assert.AreEqual(.75f, signal.Beat, .00001f);
        Assert.AreEqual(3, overlapping.NextIndex);
    }

    [Test]
    public void ExplicitLeadAndEarlyPermissionDoNotConsumeLaterEvents()
    {
        Assert.IsTrue(track.Arm(signal));
        Assert.IsTrue(track.Dispatch(.9375, .03125, .015625));
        Assert.AreEqual(0, track.NextIndex);
        Assert.IsTrue(track.Dispatch(.953125, .03125, .015625));
        Assert.AreEqual(1, track.NextIndex);
        Assert.AreEqual(.5f, signal.Beat);
        Assert.IsTrue(track.Dispatch(1.25, -.03125));
        Assert.AreEqual(1, track.NextIndex);
        Assert.IsTrue(track.Dispatch(1.28125, -.03125));
        Assert.AreEqual(3, track.NextIndex);
        Assert.AreEqual(1f, signal.Beat);
    }

    [Test]
    public void PauseWithinTheLeadWindowDoesNotRepeatAnAcceptedHit()
    {
        Assert.IsTrue(track.Arm(signal));
        Assert.IsTrue(track.Dispatch(.995, 0, .006));
        int next = track.NextIndex;
        signal.ResetSignals();
        Assert.IsFalse(track.Dispatch(.996));
        Assert.AreEqual(next, track.NextIndex);
        Assert.IsTrue(track.Arm(signal, next));
        Assert.IsTrue(track.Dispatch(1));
        Assert.AreEqual(0f, signal.Beat);
        track.Stop();
        Assert.IsFalse(track.Dispatch(1.25));
        Assert.AreEqual(1, track.NextIndex);
    }

    [Test]
    public void ANewTargetOrResetRequiresAnExplicitRestart()
    {
        Assert.IsTrue(track.Arm(signal));
        signal.focus = new GameObject("second target").transform;
        signal.focus.SetParent(scan.transform);
        Assert.IsFalse(track.Dispatch(1));
        Assert.AreEqual(0, track.NextIndex);
        Assert.AreEqual(0f, signal.Beat);
        Assert.IsTrue(track.Arm(signal, 1));
        UnityEngine.Object.DestroyImmediate(signal.focus.gameObject);
        Assert.IsFalse(track.Dispatch(1.25));
        Assert.AreEqual(1, track.NextIndex);
        signal.focus = null;
        Assert.IsTrue(track.Arm(signal, 1));
        signal.enabled = false;
        Assert.IsFalse(track.Dispatch(1.25));
        signal.enabled = true;
        Assert.IsFalse(track.Dispatch(1.25));
        Assert.AreEqual(1, track.NextIndex);
        Assert.AreEqual(0f, signal.Beat);
    }

    [Test]
    public void RewindAndBadClockDataDisarmWithoutChangingTheBandLevels()
    {
        signal.SetBandFrame(.25f, .5f, .75f);
        Assert.IsTrue(track.Arm(signal));
        Assert.IsTrue(track.Dispatch(.75));
        Assert.IsFalse(track.Dispatch(.5));
        Assert.IsFalse(track.Dispatch(1));
        foreach (var bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.IsTrue(track.Arm(signal));
            Assert.IsFalse(track.Dispatch(bad));
            Assert.IsTrue(track.Arm(signal));
            Assert.IsFalse(track.Dispatch(.5, bad));
            Assert.IsTrue(track.Arm(signal));
            Assert.IsFalse(track.Dispatch(.5, 0, bad));
        }
        Assert.IsTrue(track.Arm(signal));
        Assert.IsFalse(track.Dispatch(.5, 0, -.01));
        Assert.AreEqual(0, track.NextIndex);
        Assert.AreEqual(new Vector3(.25f, .5f, .75f), signal.Bands);
    }

    [Test]
    public void PeakOnBeatUsesSongTimeAndTheStrongestOverlappingEnvelope()
    {
        var curve = new ScanBeatTrack(new Cue(3), new Cue(3.03125, .25f));
        Assert.AreEqual(0f, curve.PeakLevel(2.9));
        Assert.AreEqual(.5f, curve.PeakLevel(2.975), 1e-5f);
        Assert.AreEqual(1f, curve.PeakLevel(3));
        Assert.AreEqual(1f, curve.PeakLevel(2.96875, .015625, 2));
        Assert.AreEqual(1f, curve.PeakLevel(3.03125, -.0625, .5));
        Assert.AreEqual(ScanSignalSetup.HitLevel(.08125, 1f), curve.PeakLevel(3.03125), 1e-5f);
        Assert.AreEqual(0f, curve.PeakLevel(3.125));
        Assert.AreEqual(0f, curve.PeakLevel(double.NaN));
        Assert.AreEqual(0f, curve.PeakLevel(3, 0, 0));
        Assert.AreEqual(0f, curve.PeakLevel(3, double.PositiveInfinity));
        Assert.AreEqual(0f, curve.PeakLevel(3, 0, -1));
        Assert.AreEqual(0f, curve.PeakLevel(3, double.MaxValue, 2));
        Assert.AreEqual(0f, signal.Beat);
    }

    [Test]
    public void EmptyAndExhaustedTracksRemainSilent()
    {
        var empty = new ScanBeatTrack();
        Assert.IsFalse(empty.Arm(null));
        Assert.IsTrue(empty.Arm(signal));
        Assert.IsTrue(empty.Dispatch(50));
        Assert.AreEqual(0f, empty.PeakLevel(50));
        Assert.AreEqual(0, empty.NextIndex);
        Assert.IsTrue(track.Arm(signal, 3));
        Assert.IsTrue(track.Dispatch(50));
        Assert.AreEqual(0f, signal.Beat);
    }

    [Test]
    public void TheFirstAllowedFrameIncludesItsExactBoundary()
    {
        foreach (var item in new[] { (1.0, .005), (3.0, 1d / 144), (9.0, 1d / 180) })
        {
            double at = item.Item1, early = item.Item2;
            var exact = new ScanBeatTrack(new Cue(at));
            signal.ResetSignals();
            Assert.IsTrue(exact.Arm(signal));
            Assert.IsTrue(exact.Dispatch(at - early - 1e-10, 0, early));
            Assert.AreEqual(0, exact.NextIndex);
            Assert.IsTrue(exact.Dispatch(at - early, 0, early));
            Assert.AreEqual(1, exact.NextIndex);
            Assert.AreEqual(1f, signal.Beat);
        }
    }

    [Test]
    public void DelayedOutputRetainsAnUnconsumedHitWhenTheSongPauses()
    {
        Assert.IsTrue(track.Arm(signal));
        Assert.IsTrue(track.Dispatch(1.005, -.025));
        Assert.AreEqual(0, track.NextIndex);
        int next = track.NextIndex;
        track.Stop();
        signal.ResetSignals();
        Assert.IsTrue(track.Arm(signal, next));
        Assert.IsTrue(track.Dispatch(1.025, -.025));
        Assert.AreEqual(1, track.NextIndex);
        Assert.AreEqual(.5f, signal.Beat);
    }

    [Test]
    public void AlreadyDestroyedTargetsAndPausedSignalsCannotBeArmed()
    {
        signal.focus = new GameObject("lost").transform;
        UnityEngine.Object.DestroyImmediate(signal.focus.gameObject);
        Assert.IsFalse(track.Arm(signal));
        Assert.IsFalse(track.Dispatch(.25));
        signal.focus = null;
        signal.SendMessage("OnApplicationPause", true);
        Assert.IsFalse(track.Arm(signal));
        Assert.IsFalse(track.Dispatch(.5));
        signal.SendMessage("OnApplicationPause", false);
        Assert.IsTrue(track.Arm(signal));
        Assert.IsTrue(track.Dispatch(1));
        Assert.AreEqual(.5f, signal.Beat);
    }

    [Test]
    public void AResetAfterRetargetingClearsThePreviousPulseAndBands()
    {
        Assert.IsTrue(track.Arm(signal));
        Assert.IsTrue(track.Dispatch(1));
        Assert.AreEqual(.5f, signal.Beat);
        signal.SetBandFrame(.75f, .5f, .125f);
        signal.focus = new GameObject("replacement").transform;
        signal.focus.SetParent(scan.transform);
        signal.ResetSignals();
        Assert.IsFalse(track.Dispatch(1.25));
        Assert.AreEqual(0, signal.Beat);
        Assert.AreEqual(Vector3.zero, signal.Bands);
        Assert.IsTrue(track.Arm(signal, 1));
        Assert.IsTrue(track.Dispatch(1.25));
        Assert.AreEqual(1, signal.Beat);
    }

    [Test]
    public void CurveEndpointsDisarmMotionExactly()
    {
        foreach (double seconds in new[] { -.5, 0, .2, .35, 1, 3, 60, 1520, 7200, 36000 })
        {
            var curve = new ScanBeatTrack(new ScanBeatTrack.Cue(seconds));
            foreach (double rate in new[] { .5, 1, 2 })
            foreach (double lead in new[] { -.026, 0, .034 })
            {
                double peak = seconds - lead * rate;
                Assert.AreEqual(0f, curve.PeakLevel(peak - .050, lead, rate));
                Assert.Greater(curve.PeakLevel(peak - .049, lead, rate), 0f);
                Assert.AreEqual(1f, curve.PeakLevel(peak, lead, rate));
                Assert.Greater(curve.PeakLevel(peak + .074, lead, rate), 0f);
                Assert.AreEqual(0f, curve.PeakLevel(peak + .075, lead, rate));
            }
        }
        // A silent endpoint must not hide a second, overlapping cue.
        var pair = new ScanBeatTrack(new ScanBeatTrack.Cue(1), new ScanBeatTrack.Cue(1.075, .5f));
        Assert.AreEqual(.5f, pair.PeakLevel(1.075));
    }

    [Test]
    public void LiveHitEndsWithExactlyZeroAtTheSongTimeBoundary()
    {
        const double start = .020;
        Assert.IsTrue(ScanSignalSetup.SongFrame(signal, .34f, .2f, .1f, start + .124, start, 1f));
        Assert.Greater(signal.Beat, 0f);
        Assert.IsTrue(ScanSignalSetup.SongFrame(signal, .34f, .2f, .1f, start + .125, start, 1f));
        Assert.AreEqual(0f, signal.Beat);
        Assert.AreEqual(.34f, signal.Bands.x);
    }

    [Test]
    public void LiveHitSharesTheClockAndReleasesEachSideIndependently()
    {
        foreach (var t in new[] { -.220, 0, .020, .099, .25, 1, 3599.96, 7200.17, 36000.07 })
        {
            Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(t, t, 1));
            Assert.AreEqual(.8f, ScanSignalSetup.HitLevelAt(t + .050, t, .8f));
            Assert.Greater(ScanSignalSetup.HitLevelAt(t + .124, t, .8f), 0);
            Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(t + .125, t, .8f));
            Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(t + .126, t, .8f));
        }

        Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(.145, .020, 1));
        Assert.Greater(ScanSignalSetup.HitLevelAt(.145, .120, 1), 0);
        Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(double.NaN, 0, 1));
        Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(.2, double.NaN, 1));
        Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(.05, 0, float.NaN));
        Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(double.PositiveInfinity, 0, 1));
        Assert.AreEqual(0f, ScanSignalSetup.HitLevelAt(.05, double.NegativeInfinity, 1));
    }
}
