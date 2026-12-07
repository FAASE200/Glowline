using Glowline.Models;

namespace Glowline.Core.Tests;

static class TempoTests
{
    /// <summary>A drum loop: a kick on every beat, a softer hat between beats, a little noise.</summary>
    static void Play(TempoEstimator tempo, double bpm, double seconds, int seed = 1)
    {
        var random = new Random(seed);
        var start = tempo.Seconds;
        var frames = (int)(seconds * TempoEstimator.Rate);
        var beat = 60.0 / bpm;
        for (var i = 0; i < frames; i++)
        {
            var t = start + (double)i / TempoEstimator.Rate;
            var phase = t % beat / beat;
            var kick = Math.Exp(-phase * beat * 25);
            var half = (phase + 0.5) % 1;
            var hat = 0.35 * Math.Exp(-half * beat * 40);
            var noise = 0.04 * random.NextDouble();
            tempo.Push(0.02 + 0.2 * (kick + hat) + noise, 0.02 + 0.3 * kick + noise * 0.5);
            if (i % (TempoEstimator.Rate * 2) == 0) tempo.Update();
        }
        tempo.Update();
    }

    [Test]
    static void FindsCommonTempos()
    {
        foreach (var bpm in new[] { 76.0, 84.0, 92.0, 100.0, 108.0, 118.0, 128.0, 140.0, 150.0 })
        {
            var tempo = new TempoEstimator();
            Play(tempo, bpm, 14);
            Assert.True(Math.Abs(tempo.Bpm - bpm) <= 1.5, $"{bpm} BPM was read as {tempo.Bpm:F1}");
        }
    }

    [Test]
    static void VeryFastOrSlowSongsAreReadInStep()
    {
        foreach (var (bpm, felt) in new[] { (174.0, 87.0), (64.0, 128.0), (160.0, 80.0) })
        {
            var tempo = new TempoEstimator();
            Play(tempo, bpm, 14);
            // The exact tempo or its half: either way the glow lands on the beat.
            Assert.True(Math.Abs(tempo.Bpm - felt) <= 1.5 || Math.Abs(tempo.Bpm - bpm) <= 1.5, $"{bpm} BPM was read as {tempo.Bpm:F1}");
        }
    }

    [Test]
    static void SilenceFindsNoTempo()
    {
        var tempo = new TempoEstimator();
        for (var i = 0; i < TempoEstimator.Rate * 10; i++) tempo.Push(0, 0);
        Assert.False(tempo.Update());
        Assert.Equal(0.0, tempo.Bpm);
    }

    [Test]
    static void HeldToneFindsNoTempo()
    {
        var tempo = new TempoEstimator();
        for (var i = 0; i < TempoEstimator.Rate * 10; i++) tempo.Push(0.3, 0.3);
        tempo.Update();
        Assert.Equal(0.0, tempo.Bpm);
    }

    [Test]
    static void FollowsATempoChange()
    {
        var tempo = new TempoEstimator();
        Play(tempo, 96, 12);
        Assert.True(Math.Abs(tempo.Bpm - 96) <= 1.5, $"first song read as {tempo.Bpm:F1}");
        Play(tempo, 132, 14, seed: 2);
        Assert.True(Math.Abs(tempo.Bpm - 132) <= 1.5, $"second song read as {tempo.Bpm:F1}");
    }

    [Test]
    static void StaysOnTheTempoInsteadOfDrifting()
    {
        var tempo = new TempoEstimator();
        Play(tempo, 124, 10);
        var readings = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            Play(tempo, 124, 2, seed: 10 + i);
            readings.Add(tempo.Bpm);
        }
        Assert.True(readings.Max() - readings.Min() < 1.0, $"readings {string.Join(", ", readings.Select(r => r.ToString("F1")))}");
    }

    [Test]
    static void ResetForgetsTheSong()
    {
        var tempo = new TempoEstimator();
        Play(tempo, 110, 10);
        Assert.True(tempo.Bpm > 0);
        tempo.Reset();
        Assert.Equal(0.0, tempo.Bpm);
        Assert.Equal(0.0, tempo.Seconds);
    }
}
