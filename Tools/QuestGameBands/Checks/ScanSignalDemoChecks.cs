using System;
using NUnit.Framework;
using SplatXR;
using UnityEngine;
using Mode = ScanSignalDemo.Program;

// Put this file in a Play Mode test assembly with the three sample scripts
// and a reference to SplatXRToolkit.Runtime. No scan or audio data is needed.
public sealed class ScanSignalDemoChecks
{
    GameObject scan;
    SplatAudioResponse signal;
    ScanSignalSimulator input;

    [SetUp]
    public void Start()
    {
        scan = new GameObject("Silent input checks");
        scan.AddComponent<BaseRendererSplatXR>().enabled = false;
        signal = scan.AddComponent<SplatAudioResponse>();
        input = scan.AddComponent<ScanSignalSimulator>();
    }

    [TearDown]
    public void End() => UnityEngine.Object.DestroyImmediate(scan);

    [Test]
    public void BandsRunInIsolationAndLateFramesNeverReplayHits()
    {
        Assert.AreEqual(Mode.Sequence, input.Source);
        Assert.IsTrue(input.SampleAt(.5));
        Assert.AreEqual(new Vector3(.9f, 0, 0), signal.Bands);
        Assert.AreEqual(0, signal.Beat);
        Assert.IsTrue(input.SampleAt(1.5));
        Assert.AreEqual(new Vector3(0, .9f, 0), signal.Bands);
        Assert.IsTrue(input.SampleAt(2.5));
        Assert.AreEqual(new Vector3(0, 0, .9f), signal.Bands);
        Assert.IsTrue(input.SampleAt(3.05));
        Assert.AreEqual(1, signal.Beat, 1e-5f);
        Assert.IsTrue(input.SampleAt(5.33));
        Assert.AreEqual(0, signal.Beat);
        Assert.IsTrue(input.SampleAt(11.25));
        Assert.AreEqual(Vector3.zero, signal.Bands);
        Assert.AreEqual(0, signal.Beat);
        Assert.IsTrue(input.SampleAt(12.5));
        Assert.AreEqual(new Vector3(.9f, 0, 0), signal.Bands);
    }

    [TestCase(72, 24, 48)]
    [TestCase(90, 32, 66)]
    public void FrameRateChangesSampleCountsButKeepsTheSameClock(int hz, int pairs, int beats)
    {
        int seenPairs = 0, seenBeats = 0;
        for (int i = 0; i < ScanSignalDemo.Duration * hz; ++i)
        {
            var frame = ScanSignalDemo.Sample((double)i / hz);
            if (frame.Pair) ++seenPairs;
            if (frame.Beat > 0) ++seenBeats;
            if (i < 3 * hz) Assert.IsFalse(frame.Hit);
            if (i >= 11 * hz) Assert.AreEqual(Mode.Silence, frame.Stage);
            Assert.LessOrEqual(Math.Abs(frame.First) + Math.Abs(frame.Second), .8f);
        }
        Assert.AreEqual(pairs, seenPairs);
        Assert.AreEqual(beats, seenBeats);
    }

    [Test]
    public void PairStartsFortyMillisecondsApartAndReleasesExactly()
    {
        foreach (double start in new[] { 9, 9.5, 21, 21.5, 3609, 3609.5 })
        {
            Assert.IsFalse(ScanSignalDemo.Sample(start).Hit);
            Assert.AreEqual(0, ScanSignalDemo.Sample(start + .04).Second);
            var pair = ScanSignalDemo.Sample(start + .05);
            Assert.IsTrue(pair.Pair);
            Assert.AreEqual(.4f, pair.First, 1e-6f);
            Assert.Less(pair.Second, 0);
            Assert.AreEqual(0, ScanSignalDemo.Sample(start + .125).First);
            Assert.IsFalse(ScanSignalDemo.Sample((start + .04) + .125).Hit);
        }
    }

    [Test]
    public void SwitchingToGameGivesItExclusiveControlAndDisableRestoresRoutes()
    {
        Assert.IsFalse(input.SubmitGameFrame(.5f, .4f, .3f, .2f));
        Assert.IsTrue(input.SampleAt(9.05));
        input.Source = Mode.Game;
        Assert.AreEqual(Vector3.zero, signal.Bands);
        Assert.IsTrue(input.SubmitGameFrame(.5f, .4f, .3f, .2f));
        Assert.IsFalse(input.SampleAt(.5));
        Assert.AreEqual(new Vector3(.5f, .4f, .3f), signal.Bands);
        Assert.AreEqual(.2f, signal.Beat);
        input.enabled = false;
        Assert.IsFalse(input.SubmitGameFrame(1, 0, 0, 1));
        Assert.AreEqual(Vector3.zero, signal.Bands);
        Assert.AreEqual(0, signal.Beat);
        Assert.AreEqual(SplatAudioResponse.ColorSignals.All, signal.colorFrom);
        Assert.AreEqual(SplatAudioResponse.MotionSignal.BassOrBeat, signal.motionFrom);
    }

    [Test]
    public void SilentAndInvalidProgramsCannotInjectSignals()
    {
        foreach (double t in new[] { -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.AreEqual(Mode.Silence, ScanSignalDemo.Sample(t).Stage);
        foreach (var source in new[] { (Mode)(-1), (Mode)99, Mode.Game, Mode.Silence })
        {
            var values = ScanSignalDemo.Sample(9.05, source);
            Assert.IsFalse(values.Hit);
            Assert.AreEqual(0f, values.Bass + values.Mid + values.High);
        }
    }
}
