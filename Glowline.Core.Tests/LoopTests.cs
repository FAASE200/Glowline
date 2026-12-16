using Glowline.Models;
using Glowline.Services;

namespace Glowline.Core.Tests;

static class LoopTests
{
    static List<LrcLine> Lines(params double[] times) => times.Select(t => new LrcLine { Time = t, Text = "a" }).ToList();

    static double Gap(in LoopPose a, in LoopPose b)
    {
        static double Turn(double x, double y) => Math.Abs(Math.IEEERemainder(x - y, 360)) / 60;
        return new[] { Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y), Turn(a.RotationX, b.RotationX), Turn(a.RotationY, b.RotationY),
            Turn(a.RotationZ, b.RotationZ), Math.Abs(a.Scale - b.Scale), Math.Abs(a.Opacity - b.Opacity) }.Max();
    }

    [Test]
    static void TheSampleSongWaitsPlaysAndStartsAgain()
    {
        var song = new SampleSong();
        var now = DateTimeOffset.Now;
        Assert.True(!song.Playing && song.Position(now.AddMinutes(5)) == SampleSong.Rest);
        Assert.True(song.Lines.Count(l => l.Time < SampleSong.Rest) >= 2 && song.Lines.Count(l => l.Time > SampleSong.Rest) >= 2);
        Assert.True(song.Lines.Zip(song.Lines.Skip(1)).All(p => p.First.Words![^1].Time < p.Second.Time));
        Assert.True(song.Lines.All(l => string.Join(" ", l.Words!.Select(w => w.Text)) == l.Text));
        song.Play(true, 50);
        Assert.True(song.Position(DateTimeOffset.Now.AddSeconds(5)) is > 2.5 and < 3.5);
        song.Play(false);
        Assert.True(song.Position(now.AddMinutes(5)) is >= 50 and < 51);
    }

    [Test]
    static void ASongSplitsIntoIntroVersesBreaksAndEnding()
    {
        var parts = SongSections.Build(Lines(10, 14, 18, 60, 64), 90);
        Assert.Equal("Intro:0-10 Verses:10-22 Breaks:22-60 Verses:60-68 Outro:68-90",
            string.Join(' ', parts.Select(p => $"{p.Kind}:{p.Start}-{p.End}")));
    }

    [Test]
    static void SongPartsHaveNoHolesAndStayInOrder()
    {
        var random = new Random(7);
        for (var round = 0; round < 300; round++)
        {
            double t = random.Next(0, 15);
            var lines = new List<LrcLine>();
            for (var i = random.Next(1, 40); i > 0; i--) { lines.Add(new LrcLine { Time = t }); t += random.NextDouble() * 25; }
            var parts = SongSections.Build(lines, random.Next(0, 400));
            Assert.Near(0, parts[0].Start);
            for (var i = 0; i < parts.Count; i++)
            {
                Assert.True(parts[i].Length >= 0);
                if (i > 0) Assert.Near(parts[i - 1].End, parts[i].Start);
            }
        }
    }

    [Test]
    static void SongsWithoutTimesHaveNoPartsAndHideNothing()
    {
        Assert.Equal(0, SongSections.Build(new List<LrcLine>(), 200).Count);
        Assert.Near(1, SongSections.Presence(SongMoments.Breaks, SongSections.Build(new List<LrcLine>(), 200), 30));
    }

    [Test]
    static void AnElementFadesInAndOutAtTheEdgesOfItsPart()
    {
        var parts = SongSections.Build(Lines(10, 14, 18, 60, 64), 90);
        Assert.Near(0, SongSections.Presence(SongMoments.Breaks, parts, 21.9));
        Assert.Near(0, SongSections.Presence(SongMoments.Breaks, parts, 22));
        Assert.Near(0.5, SongSections.Presence(SongMoments.Breaks, parts, 22.25));
        Assert.Near(1, SongSections.Presence(SongMoments.Breaks, parts, 40));
        Assert.Near(0.5, SongSections.Presence(SongMoments.Breaks, parts, 59.75));
        Assert.Near(0, SongSections.Presence(SongMoments.Breaks, parts, 61));
        // Two parts in a row: no blink between them.
        Assert.Near(1, SongSections.Presence(SongMoments.Verses | SongMoments.Breaks, parts, 22));
        Assert.Near(0, SongSections.Presence(SongMoments.None, parts, 40));
        Assert.Near(1, SongSections.Presence(SongMoments.Intro, parts, 0));
    }

    [Test]
    static void EveryReadyMadeLoopRepeatsWithoutJumps()
    {
        foreach (var preset in Enum.GetValues<LoopPreset>())
            foreach (var mode in Enum.GetValues<LoopMode>())
                foreach (var ease in new LoopEase?[] { null, LoopEase.Flow, LoopEase.Linear, LoopEase.Smooth })
                {
                    var loop = LoopAnimation.Create(preset);
                    loop.Mode = mode;
                    if (ease is { } one) foreach (var key in loop.Keys) key.Ease = one;
                    Assert.True(loop.Normalize() && loop.Keys.Count > 1);
                    var step = loop.Seconds / 2000;
                    var before = loop.At(0);
                    for (var t = step; t < loop.Seconds * 4; t += step)
                    {
                        var now = loop.At(t);
                        if (Gap(before, now) > 0.06) throw new Exception($"{preset} {mode} {ease} jumps at {t:F3}: {Gap(before, now)}");
                        before = now;
                    }
                }
    }

    [Test]
    static void ALoopGoesThroughItsKeysAndStartsOver()
    {
        var loop = new LoopAnimation { Seconds = 4, Keys = { new LoopKey { At = 0.25, X = 1 }, new LoopKey { At = 0.75, X = -1, Ease = LoopEase.Linear } } };
        Assert.Near(1, loop.At(1).X);
        Assert.Near(-1, loop.At(3).X);
        Assert.Near(0, loop.At(4).X); // halfway back from the last key to the first one
        Assert.Near(1, loop.At(4001).X);
        loop.Shift = 0.5;
        Assert.Near(-1, loop.At(1).X);
        loop.Shift = 0;
        loop.Mode = LoopMode.PingPong;
        Assert.Near(1, loop.At(0).X);
        Assert.Near(-1, loop.At(4).X);
        Assert.Near(-1, loop.At(5).X);
        Assert.Near(1, loop.At(7).X);
        loop.Keys[0].Ease = LoopEase.Hold;
        Assert.Near(1, loop.At(2.9).X);
        foreach (var t in new[] { double.NaN, double.PositiveInfinity, -3.7, 1e12 }) Assert.True(double.IsFinite(loop.At(t).X));
        foreach (var mode in Enum.GetValues<LoopMode>())
            for (var phase = 0.05; phase < 1; phase += 0.1)
            {
                loop.Mode = mode;
                loop.Shift = 0.3;
                Assert.Near(phase, loop.Phase(loop.TimeAt(phase, 17.3)), 1e-6);
            }
    }

    [Test]
    static void EditingKeysKeepsTheLoopInOrder()
    {
        var loop = LoopAnimation.Create(LoopPreset.Orbit);
        var pose = loop.PoseAt(0.4);
        var key = loop.KeyAt(0.4);
        Assert.Equal(5, loop.Keys.Count);
        Assert.True(Gap(pose, key.Pose) < 1e-3);
        Assert.True(ReferenceEquals(key, loop.KeyAt(0.405)));
        loop.MoveKey(key, 0.9);
        Assert.True(key.At is > 0.4 and < 0.5);
        loop.MoveKey(loop.Keys[^1], 7);
        Assert.Near(1, loop.Keys[^1].At);
        for (var i = 0; i < 100; i++) loop.KeyAt(i / 100.0);
        Assert.True(loop.Keys.Count <= LoopLimits.MaxKeys);
        for (var i = 1; i < loop.Keys.Count; i++) Assert.True(loop.Keys[i].At > loop.Keys[i - 1].At);
    }

    [Test]
    static void LoopsAreKeptInsideTheirLimits()
    {
        var wild = new LoopAnimation { Seconds = 0, Shift = double.NaN, Mode = (LoopMode)9 };
        for (var i = 0; i < 90; i++) wild.Keys.Add(new LoopKey { At = 1 - i / 89.0, X = 1e9, Scale = double.NaN, Opacity = -4, RotationY = double.NegativeInfinity, Ease = (LoopEase)77 });
        wild.Keys.Add(null!);
        var layer = new SceneLayer { Loop = wild };
        Assert.True(layer.Normalize(_ => true, _ => true, f => f));
        var loop = layer.Loop!;
        Assert.True(loop.Keys.Count is > 1 and <= LoopLimits.MaxKeys && loop.Seconds >= 0.2 && loop.Mode == LoopMode.Repeat && double.IsFinite(loop.Shift));
        Assert.True(loop.Keys.All(k => k.X <= 4 && double.IsFinite(k.Scale + k.RotationY) && k.Opacity is >= 0 and <= 1 && k.Ease == LoopEase.Smooth));
        var copy = layer.Clone();
        copy.Loop!.Keys[0].X = 3;
        copy.Loop.Seconds = 50;
        Assert.Near(4, loop.Keys[0].X);
        Assert.True(loop.Seconds < 1);
        var empty = new SceneLayer { Loop = new LoopAnimation() };
        Assert.True(empty.Normalize(_ => true, _ => true, f => f) && empty.Loop is null);
    }
}
