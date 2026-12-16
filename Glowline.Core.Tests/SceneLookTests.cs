using System.Text.Json;
using Glowline.Models;

namespace Glowline.Core.Tests;

static class SceneLookTests
{
    static bool Hex(string s) => s.Length is 7 or 9 && s[0] == '#' && s[1..].All(char.IsAsciiHexDigit);
    static bool Normal(SceneLayer l) => l.Normalize(Hex, _ => true, f => f);

    [Test]
    static void BrokenValuesOfAnElementAreRepaired()
    {
        var l = new SceneLayer
        {
            Filter = (SceneFilter)99, Pattern = (ScenePattern)99, Progress = (ProgressStyle)99, Particles = (ParticleStyle)99, Color2 = "red", OutlineColor = "x",
            Outline = double.NaN, Spacing = 1e9, LineHeight = double.NaN, Curve = double.PositiveInfinity, FillOpacity = -4, PatternSize = 0, Count = int.MaxValue,
            Size = double.NaN, Speed = -1, ShadowX = 1e9, ShadowY = -1e9,
        };
        Assert.True(Normal(l));
        Assert.True(l is { Filter: SceneFilter.None, Pattern: ScenePattern.None, Progress: ProgressStyle.Bar, Particles: ParticleStyle.Snow, Color2: "", OutlineColor: "#000000", Outline: 0, LineHeight: 1, Curve: 0, FillOpacity: 0 });
        Assert.True(l.Spacing == SceneLimits.MaxSpacing && l.PatternSize == SceneLimits.MinPatternSize && l.Count == SceneLimits.MaxParticles && l.Size == SceneLimits.MinParticleSize && l.Speed == SceneLimits.MinParticleSpeed);
        Assert.True(l.ShadowX == SceneLimits.MaxShadowOffset && l.ShadowY == -SceneLimits.MaxShadowOffset);
    }

    [Test]
    static void ALookChangesTheLookAndNothingElse()
    {
        foreach (var kind in Enum.GetValues<SceneLayerKind>())
        {
            foreach (var look in SceneLooks.For(kind))
            {
                var l = new SceneLayer { Kind = kind, Text = "mine", X = 0.1, Width = 0.3, FontSize = 80, Moments = SongMoments.Intro, Asset = "a.png", Loop = LoopAnimation.Create(LoopPreset.Spin), Order = 7 };
                // Any look can follow any other without leaving something behind.
                var direct = l.Clone();
                SceneLooks.Wear(direct, look);
                foreach (var other in SceneLooks.For(kind)) SceneLooks.Wear(l, other);
                if (kind == SceneLayerKind.Shape) l.Fill = "#FFFFFF";
                SceneLooks.Wear(l, look);
                Assert.Equal(JsonSerializer.Serialize(direct), JsonSerializer.Serialize(l));
                Assert.True(l is { Text: "mine", X: 0.1, Width: 0.3, FontSize: 80, Moments: SongMoments.Intro, Asset: "a.png", Order: 7 } && l.Loop is not null);
                var before = JsonSerializer.Serialize(l);
                Assert.True(Normal(l));
                Assert.Equal(before, JsonSerializer.Serialize(l));
            }
        }
    }

    [Test]
    static void APalettePaintsTheDesignAndKeepsWhatIsSeeThrough()
    {
        foreach (var palette in ScenePalette.All)
        {
            Assert.True(new[] { palette.Back, palette.Main, palette.Second, palette.Ink }.All(Hex) && (palette.Back2 == "" || Hex(palette.Back2)));
            var v = new DesignVisualizer { BackgroundKind = VisualizerBackgroundKind.Color };
            v.Layers.Add(new SceneLayer { Kind = SceneLayerKind.Shape, Fill = "#33FFFFFF", ShadowColor = "#000000" });
            v.Layers.Add(new SceneLayer { Kind = SceneLayerKind.Text, CoverColors = true, ShadowColor = "#FF3D9A" });
            v.Layers.Add(new SceneLayer { Kind = SceneLayerKind.Cover, Fill = "#FFFFFF" });
            palette.Paint(v);
            Assert.Equal(palette.Back, v.BackgroundColor);
            Assert.Equal("#33" + palette.Main[1..], v.Layers[0].Fill);
            Assert.Equal("#000000", v.Layers[0].ShadowColor);
            Assert.True(v.Layers[1].Color == palette.Ink && !v.Layers[1].CoverColors && v.Layers[1].ShadowColor != "#FF3D9A");
            Assert.Equal("#FFFFFF", v.Layers[2].Fill);
        }
    }

    [Test]
    static void TemplatesOnlyUseWhatTheRendererTakes()
    {
        foreach (var template in VisualizerTemplates.All)
            foreach (var l in template.Create().Layers)
            {
                var before = JsonSerializer.Serialize(l);
                Assert.True(Normal(l));
                if (before != JsonSerializer.Serialize(l)) throw new AssertionException($"{template.Id}: {l.Name} is changed when it is checked");
            }
    }

    [Test]
    static void SimpleElementsStillOpenInOlderVersions()
    {
        Assert.False(new SceneLayer().NeedsDirector);
        Assert.False(new SceneLayer { Kind = SceneLayerKind.Shape, Shape = SceneShape.Ellipse, Fill2 = "#FFFFFF", Blur = 3 }.NeedsDirector);
        Assert.True(new SceneLayer { Kind = SceneLayerKind.Cover, Shape = SceneShape.Ellipse }.NeedsDirector);
        Assert.True(new SceneLayer { Kind = SceneLayerKind.Particles }.NeedsDirector && new SceneLayer { Outline = 2 }.NeedsDirector);
    }
}
