using Glowline.Models;

namespace Glowline.Core.Tests;

static class SpectrumTests
{
    static float[] Analyze(double hz, double amplitude, int rate = 48000)
    {
        var analyzer = new SpectrumAnalyzer();
        for (var i = 0; i < SpectrumAnalyzer.FftSize * 2; i++)
            analyzer.Push((float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate)));
        var bands = new float[SpectrumAnalyzer.Bands];
        analyzer.Compute(rate, bands);
        return bands;
    }

    static int Peak(float[] bands) => Array.IndexOf(bands, bands.Max());

    [Test]
    static void SilenceProducesNoBands()
    {
        var analyzer = new SpectrumAnalyzer();
        var bands = new float[SpectrumAnalyzer.Bands];
        analyzer.Compute(48000, bands);
        Assert.True(bands.All(b => b == 0));
    }

    [Test]
    static void ASineLandsInTheBandThatHoldsItsFrequency()
    {
        foreach (var hz in new[] { 100.0, 440.0, 1000.0, 4000.0, 10000.0 })
        {
            var bands = Analyze(hz, 0.05);
            var peak = Peak(bands);
            var lo = SpectrumAnalyzer.BandEdge(peak);
            var hi = SpectrumAnalyzer.BandEdge(peak + 1);
            // The peak may fall one band either side because a bin is wider than a low band.
            Assert.True(hz >= SpectrumAnalyzer.BandEdge(Math.Max(0, peak - 1)) && hz <= SpectrumAnalyzer.BandEdge(Math.Min(SpectrumAnalyzer.Bands, peak + 2)),
                $"{hz} Hz peaked in band {peak} ({lo:F0}-{hi:F0} Hz)");
            Assert.True(bands[peak] > 0.5f, $"{hz} Hz read {bands[peak]}");
        }
    }

    [Test]
    static void LouderSoundsReadHigher()
    {
        var quiet = Analyze(1000, 0.01).Max();
        var loud = Analyze(1000, 0.1).Max();
        Assert.True(loud > quiet + 0.2f);
    }

    [Test]
    static void BandsStayInsideZeroToOneAndNeverGoNaN()
    {
        var analyzer = new SpectrumAnalyzer();
        var random = new Random(3);
        for (var i = 0; i < SpectrumAnalyzer.FftSize * 3; i++)
            analyzer.Push(i % 97 == 0 ? float.NaN : (float)(random.NextDouble() * 4 - 2));
        var bands = new float[SpectrumAnalyzer.Bands];
        analyzer.Compute(44100, bands);
        Assert.True(bands.All(b => float.IsFinite(b) && b >= 0 && b <= 1));
        analyzer.Compute(100, bands);
        Assert.True(bands.All(b => b == 0));
    }

    [Test]
    static void BandEdgesAreIncreasingAndSpanTheRange()
    {
        Assert.Near(SpectrumAnalyzer.LowHz, SpectrumAnalyzer.BandEdge(0), 1e-6);
        Assert.Near(SpectrumAnalyzer.HighHz, SpectrumAnalyzer.BandEdge(SpectrumAnalyzer.Bands), 1e-3);
        for (var i = 0; i < SpectrumAnalyzer.Bands; i++)
            Assert.True(SpectrumAnalyzer.BandEdge(i + 1) > SpectrumAnalyzer.BandEdge(i));
    }
}
