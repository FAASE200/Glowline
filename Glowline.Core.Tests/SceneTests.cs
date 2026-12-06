using Glowline.Models;

namespace Glowline.Core.Tests;

static class SceneTests
{
    static SceneLayer Layer(params SceneReaction[] reactions)
    {
        var layer = new SceneLayer { Kind = SceneLayerKind.Shape };
        layer.Reactions.AddRange(reactions);
        return layer;
    }

    static AudioFrame Frame(float bass = 0, float mid = 0, float treble = 0, float energy = 0, float beat = 0, double bpm = 0, double t = 0) =>
        new(bass, mid, treble, energy, beat, bpm, t);

    static void Settle(ReactionEngine engine, SceneLayer layer, AudioFrame frame, int steps = 120)
    {
        for (var i = 0; i < steps; i++) engine.Evaluate(layer, frame, 1 / 60.0);
    }

    [Test]
    static void SilenceLeavesALayerUntouched()
    {
        var engine = new ReactionEngine();
        var layer = Layer(new SceneReaction { Source = ReactionSource.Bass, Target = ReactionTarget.Scale, Amount = 1 });
        var pose = engine.Evaluate(layer, AudioFrame.Silence(), 1 / 60.0);
        Assert.Near(1, pose.ScaleX);
        Assert.Near(1, pose.ScaleY);
        Assert.Near(0, pose.OpacityAdd);
    }

    [Test]
    static void BassGrowsALayerInProportionToTheAmount()
    {
        var engine = new ReactionEngine();
        var layer = Layer(new SceneReaction { Source = ReactionSource.Bass, Target = ReactionTarget.Scale, Amount = 0.5, Smooth = 0 });
        Settle(engine, layer, Frame(bass: 1));
        var pose = engine.Evaluate(layer, Frame(bass: 1), 1 / 60.0);
        Assert.Near(1.5, pose.ScaleX, 0.01);
        Assert.Near(1.5, pose.ScaleY, 0.01);
    }

    [Test]
    static void EachSourceDrivesItsOwnSignal()
    {
        foreach (var (source, frame) in new[]
                 {
                     (ReactionSource.Bass, Frame(bass: 1)), (ReactionSource.Mid, Frame(mid: 1)),
                     (ReactionSource.Treble, Frame(treble: 1)), (ReactionSource.Energy, Frame(energy: 1)),
                     (ReactionSource.Beat, Frame(beat: 1)),
                 })
        {
            var engine = new ReactionEngine();
            var layer = Layer(new SceneReaction { Source = source, Target = ReactionTarget.Opacity, Amount = 1, Smooth = 0 });
            Settle(engine, layer, frame);
            Assert.Near(1, engine.Evaluate(layer, frame, 1 / 60.0).OpacityAdd, 0.01);
            var other = new ReactionEngine();
            Settle(other, layer, Frame());
            Assert.Near(0, other.Evaluate(layer, Frame(), 1 / 60.0).OpacityAdd, 0.01);
        }
    }

    [Test]
    static void TheThresholdIgnoresQuietSignal()
    {
        var engine = new ReactionEngine();
        var layer = Layer(new SceneReaction { Source = ReactionSource.Energy, Target = ReactionTarget.Opacity, Amount = 1, Smooth = 0, Threshold = 0.5 });
        Settle(engine, layer, Frame(energy: 0.4f));
        Assert.Near(0, engine.Evaluate(layer, Frame(energy: 0.4f), 1 / 60.0).OpacityAdd, 0.001);
        Settle(engine, layer, Frame(energy: 1));
        Assert.Near(1, engine.Evaluate(layer, Frame(energy: 1), 1 / 60.0).OpacityAdd, 0.01);
        Settle(engine, layer, Frame(energy: 0.75f));
        Assert.Near(0.5, engine.Evaluate(layer, Frame(energy: 0.75f), 1 / 60.0).OpacityAdd, 0.02);
    }

    [Test]
    static void AHitFadesOutSlowlyWhenSmoothingIsHigh()
    {
        var quick = new SceneReaction { Source = ReactionSource.Beat, Target = ReactionTarget.Scale, Amount = 1, Smooth = 0 };
        var slow = new SceneReaction { Source = ReactionSource.Beat, Target = ReactionTarget.Scale, Amount = 1, Smooth = 1 };
        var a = new ReactionEngine();
        var b = new ReactionEngine();
        var qa = Layer(quick);
        var sb = Layer(slow);
        Settle(a, qa, Frame(beat: 1));
        Settle(b, sb, Frame(beat: 1));
        for (var i = 0; i < 6; i++)
        {
            a.Evaluate(qa, Frame(), 1 / 60.0);
            b.Evaluate(sb, Frame(), 1 / 60.0);
        }
        Assert.True(b.Level(slow) > a.Level(quick) + 0.3);
    }

    [Test]
    static void InvertingMakesSilenceTheStrongMoment()
    {
        var engine = new ReactionEngine();
        var layer = Layer(new SceneReaction { Source = ReactionSource.Bass, Target = ReactionTarget.Opacity, Amount = 1, Smooth = 0, Invert = true });
        Settle(engine, layer, Frame());
        Assert.Near(1, engine.Evaluate(layer, Frame(), 1 / 60.0).OpacityAdd, 0.01);
        Settle(engine, layer, Frame(bass: 1));
        Assert.Near(0, engine.Evaluate(layer, Frame(bass: 1), 1 / 60.0).OpacityAdd, 0.01);
    }

    [Test]
    static void EveryTargetMovesItsOwnProperty()
    {
        LayerPose Run(ReactionTarget target)
        {
            var engine = new ReactionEngine();
            var layer = Layer(new SceneReaction { Source = ReactionSource.Energy, Target = target, Amount = 1, Smooth = 0 });
            Settle(engine, layer, Frame(energy: 1));
            return engine.Evaluate(layer, Frame(energy: 1), 1 / 60.0);
        }
        Assert.True(Run(ReactionTarget.ScaleX).ScaleX > 1.9 && Math.Abs(Run(ReactionTarget.ScaleX).ScaleY - 1) < 0.001);
        Assert.True(Run(ReactionTarget.ScaleY).ScaleY > 1.9 && Math.Abs(Run(ReactionTarget.ScaleY).ScaleX - 1) < 0.001);
        Assert.True(Run(ReactionTarget.OffsetX).OffsetX > 0.09);
        Assert.True(Run(ReactionTarget.OffsetY).OffsetY > 0.09);
        Assert.True(Run(ReactionTarget.Rotation).Rotation > 29);
        Assert.True(Run(ReactionTarget.Blur).Blur > 29);
        Assert.True(Run(ReactionTarget.Glow).Glow > 0.99);
        Assert.True(Run(ReactionTarget.CornerRadius).CornerAdd > 0.49);
        Assert.True(Run(ReactionTarget.Shake).Shake > 0.019);
    }

    [Test]
    static void ReactionsStackAndStayInsideSafeBounds()
    {
        var engine = new ReactionEngine();
        var layer = Layer(
            new SceneReaction { Source = ReactionSource.Energy, Target = ReactionTarget.Scale, Amount = 3, Smooth = 0 },
            new SceneReaction { Source = ReactionSource.Energy, Target = ReactionTarget.Scale, Amount = 3, Smooth = 0 },
            new SceneReaction { Source = ReactionSource.Energy, Target = ReactionTarget.Blur, Amount = 3, Smooth = 0 },
            new SceneReaction { Source = ReactionSource.Energy, Target = ReactionTarget.Glow, Amount = 3, Smooth = 0 });
        Settle(engine, layer, Frame(energy: 1));
        var pose = engine.Evaluate(layer, Frame(energy: 1), 1 / 60.0);
        Assert.Near(6, pose.ScaleX);
        Assert.Near(SceneLimits.MaxBlur, pose.Blur);
        Assert.Near(3, pose.Glow);
        var shrink = Layer(new SceneReaction { Source = ReactionSource.Energy, Target = ReactionTarget.Scale, Amount = -3, Smooth = 0 });
        Settle(engine, shrink, Frame(energy: 1));
        Assert.Near(0.05, engine.Evaluate(shrink, Frame(energy: 1), 1 / 60.0).ScaleX);
    }

    [Test]
    static void ThePulseFollowsTheTempoAndNeedsABpm()
    {
        var onBeat = ReactionEngine.Signal(ReactionSource.Pulse, Frame(bpm: 120, t: 0));
        var offBeat = ReactionEngine.Signal(ReactionSource.Pulse, Frame(bpm: 120, t: 0.45));
        var nextBeat = ReactionEngine.Signal(ReactionSource.Pulse, Frame(bpm: 120, t: 0.5));
        Assert.True(onBeat > 0.99 && nextBeat > 0.99);
        Assert.True(offBeat < 0.1);
        Assert.Near(0, ReactionEngine.Signal(ReactionSource.Pulse, Frame(bpm: 0, t: 0.1)));
        Assert.Near(0, ReactionEngine.Signal(ReactionSource.Pulse, Frame(bpm: 5000, t: 0.1)));
    }

    [Test]
    static void NonFiniteValuesNeverReachThePose()
    {
        var engine = new ReactionEngine();
        var layer = Layer(new SceneReaction { Source = ReactionSource.Bass, Target = ReactionTarget.Scale, Amount = double.NaN, Smooth = double.NaN });
        layer.Reactions[0].Normalize();
        var pose = engine.Evaluate(layer, Frame(bass: float.NaN), double.PositiveInfinity);
        Assert.True(double.IsFinite(pose.ScaleX) && double.IsFinite(pose.OffsetX) && double.IsFinite(pose.Blur));
    }

    [Test]
    static void ShakeIsDeterministicAndBounded()
    {
        var a = ReactionEngine.ShakeOffset(0.05, 1.234);
        var b = ReactionEngine.ShakeOffset(0.05, 1.234);
        Assert.Equal(a, b);
        Assert.True(Math.Abs(a.X) <= 0.05 && Math.Abs(a.Y) <= 0.05);
        Assert.Equal((0.0, 0.0), ReactionEngine.ShakeOffset(0, 5));
    }

    [Test]
    static void NormalizingKeepsEveryValueInRange()
    {
        var layer = new SceneLayer
        {
            Id = "bad id!", Name = "n‮e", Kind = SceneLayerKind.Text, X = double.NaN, Y = 99, Width = -1, Height = 99,
            Rotation = 9999, Opacity = 5, CornerRadius = 9, Blur = 1e9, ShadowOpacity = -4, Color = "red", Fill = "x",
            Fill2 = "not-a-color", FontSize = 1e9, Weight = "Bogus", Bands = 100000, BarRatio = -1, Sensitivity = 0,
            Smoothing = 5, Text = new string('x', 5000) + "​", Asset = "..\\..\\x.png",
        };
        for (var i = 0; i < 20; i++) layer.Reactions.Add(new SceneReaction { Amount = 99, Smooth = -5, Threshold = 7 });
        layer.Reactions.Add(null!);
        var ok = layer.Normalize(c => c.Length == 7 && c[0] == '#', a => a.Length == 0, f => f);
        Assert.True(ok);
        Assert.True(layer.Id.All(char.IsAsciiLetterOrDigit));
        Assert.Equal("ne", layer.Name);
        Assert.True(layer.X == -0.5 && layer.Y == 1.5 && layer.Width == 0.005 && layer.Height == 2);
        Assert.True(layer.Rotation == 360 && layer.Opacity == 1 && layer.CornerRadius == 0.5);
        Assert.True(layer.Blur == SceneLimits.MaxBlur && layer.ShadowOpacity == 0);
        Assert.Equal("#FFFFFF", layer.Color);
        Assert.Equal("", layer.Fill2);
        Assert.True(layer.FontSize == SceneLimits.MaxFontSize && layer.Weight == "SemiBold");
        Assert.True(layer.Bands == SceneLimits.MaxBands && layer.BarRatio == 0.1 && layer.Sensitivity == 0.2 && layer.Smoothing == 0.95);
        Assert.True(layer.Text.Length == SceneLimits.MaxTextLength);
        Assert.Equal("", layer.Asset);
        Assert.Equal(SceneLimits.MaxReactionsPerLayer, layer.Reactions.Count);
        Assert.True(layer.Reactions.All(r => r.Amount == 3 && r.Smooth == 0 && r.Threshold == 0.9));
        Assert.False(new SceneLayer { Kind = (SceneLayerKind)99 }.Normalize(c => true, a => true, f => f));
    }

    [Test]
    static void CopyingAVisualizerCopiesItsLayersDeeply()
    {
        var a = new DesignVisualizer();
        var layer = new SceneLayer { Name = "Cover" };
        layer.Reactions.Add(new SceneReaction { Amount = 0.7 });
        a.Layers.Add(layer);
        a.LyricsOrder = 5;
        var b = new DesignVisualizer();
        b.CopyFrom(a);
        b.Layers[0].Name = "Changed";
        b.Layers[0].Reactions[0].Amount = 2;
        Assert.Equal("Cover", a.Layers[0].Name);
        Assert.Near(0.7, a.Layers[0].Reactions[0].Amount);
        Assert.Equal(5.0, b.LyricsOrder);
    }
}
