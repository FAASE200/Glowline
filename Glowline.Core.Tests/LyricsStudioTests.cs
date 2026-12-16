using System.Reflection;
using System.Text.RegularExpressions;
using Glowline.Models;

namespace Glowline.Core.Tests;

static class LyricsStudioTests
{
    static readonly Regex Hex = new("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");
    static bool IsHex(string value) => value is not null && Hex.IsMatch(value);

    [Test]
    static void DefaultsKeepTheOriginalLook()
    {
        var v = new DesignVisualizer();
        Assert.Near(1, v.LyricsDistanceFade);
        Assert.Near(0.96, v.LyricsInactiveScale);
        Assert.Near(1, v.LyricsDistanceBlur);
        Assert.True(v.LyricsDimUnsung);
        Assert.False(v.LyricsBleed || v.LyricsMirrorX || v.LyricsMirrorY || v.LyricsPageMode);
        Assert.Near(0, v.LyricsRotation);
        Assert.Near(0, v.LyricsSkew);
        Assert.Near(0, v.LyricsBlur);
        Assert.Near(1, v.LyricsCondense);
        Assert.Equal(LyricsHighlightStyle.Color, v.LyricsHighlightStyle);
        Assert.Equal("", v.BackgroundColor2);
        Assert.Near(0, v.BackgroundGrain);
    }

    [Test]
    static void DefaultsAreInsideTheirOwnRanges()
    {
        var v = new DesignVisualizer();
        var before = Snapshot(v);
        LyricsStudioLimits.Normalize(v, IsHex);
        Assert.Equal(before, Snapshot(v));
    }

    [Test]
    static void AHostileDesignIsPulledBackInRange()
    {
        var v = new DesignVisualizer
        {
            LyricsScale = 1e9, LyricsLineHeight = -5, LyricsWidthPercent = 9999, LyricsHeightPercent = 0,
            LyricsX = double.PositiveInfinity, LyricsY = -40,
            LyricsDistanceFade = 50, LyricsInactiveScale = 0, LyricsDistanceBlur = 1e6,
            LyricsRotation = 7200, LyricsSkew = -900, LyricsBlur = 5000, LyricsCondense = 0.0001,
            LyricsPageLines = int.MaxValue, LyricsMarkerPadding = 99, LyricsMarkerRadius = -1,
            BackgroundGradientAngle = 1e5, BackgroundGrain = 30,
        };
        LyricsStudioLimits.Normalize(v, IsHex);
        Assert.Near(4, v.LyricsScale);
        Assert.Near(0.6, v.LyricsLineHeight);
        Assert.Near(150, v.LyricsWidthPercent);
        Assert.Near(20, v.LyricsHeightPercent);
        Assert.Near(0.5, v.LyricsX); // not a finite number: the default
        Assert.Near(-0.3, v.LyricsY);
        Assert.Near(1, v.LyricsDistanceFade);
        Assert.Near(0.5, v.LyricsInactiveScale);
        Assert.Near(2, v.LyricsDistanceBlur);
        Assert.Near(45, v.LyricsRotation);
        Assert.Near(-30, v.LyricsSkew);
        Assert.Near(20, v.LyricsBlur);
        Assert.Near(0.5, v.LyricsCondense);
        Assert.Equal(LyricsStudioLimits.MaxPageLines, v.LyricsPageLines);
        Assert.Near(0.6, v.LyricsMarkerPadding);
        Assert.Near(0, v.LyricsMarkerRadius);
        Assert.Near(360, v.BackgroundGradientAngle);
        Assert.Near(1, v.BackgroundGrain);
    }

    [Test]
    static void NotANumberBecomesTheDefault()
    {
        var v = new DesignVisualizer { LyricsScale = double.NaN, LyricsBlur = double.NaN, BackgroundGrain = double.NegativeInfinity };
        LyricsStudioLimits.Normalize(v, IsHex);
        Assert.Near(1, v.LyricsScale);
        Assert.Near(0, v.LyricsBlur);
        Assert.Near(0, v.BackgroundGrain);
    }

    [Test]
    static void BrokenColorsAndUnknownStylesAreReplaced()
    {
        var v = new DesignVisualizer
        {
            LyricsMarkerColor = "url(file:///C:/Windows/win.ini)",
            BackgroundColor2 = "javascript:alert(1)",
            LyricsHighlightStyle = (LyricsHighlightStyle)77,
            LyricsPageLines = -3,
        };
        LyricsStudioLimits.Normalize(v, IsHex);
        Assert.Equal(LyricsStudioLimits.DefaultMarkerColor, v.LyricsMarkerColor);
        Assert.Equal("", v.BackgroundColor2);
        Assert.Equal(LyricsHighlightStyle.Color, v.LyricsHighlightStyle);
        Assert.Equal(1, v.LyricsPageLines);

        var ok = new DesignVisualizer { LyricsMarkerColor = "#00FF00", BackgroundColor2 = "#FF8800" };
        LyricsStudioLimits.Normalize(ok, IsHex);
        Assert.Equal("#00FF00", ok.LyricsMarkerColor);
        Assert.Equal("#FF8800", ok.BackgroundColor2);
    }

    [Test]
    static void RangesRefuseWhatTheyDoNotHold()
    {
        Assert.False(LyricsStudioLimits.Scale.Contains(double.NaN));
        Assert.False(LyricsStudioLimits.Scale.Contains(4.01));
        Assert.True(LyricsStudioLimits.Scale.Contains(4));
        Assert.False(LyricsStudioLimits.Blur.Contains(-0.1));
        // Every range holds its own default, so a missing field is always valid.
        foreach (var field in typeof(LyricsStudioLimits).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.GetValue(null) is StudioRange r)
                Assert.True(r.Min <= r.Default && r.Default <= r.Max, field.Name);
    }

    [Test]
    static void CopyFromCarriesEveryStudioValue()
    {
        var source = new DesignVisualizer
        {
            LyricsDistanceFade = 0, LyricsInactiveScale = 1, LyricsDistanceBlur = 0, LyricsDimUnsung = false,
            LyricsBleed = true, LyricsMirrorX = true, LyricsMirrorY = true, LyricsRotation = 12, LyricsSkew = -8,
            LyricsBlur = 3, LyricsCondense = 0.8, LyricsPageMode = true, LyricsPageLines = 6,
            LyricsHighlightStyle = LyricsHighlightStyle.Marker, LyricsMarkerColor = "#112233",
            LyricsMarkerPadding = 0.3, LyricsMarkerRadius = 0.9, BackgroundColor2 = "#445566",
            BackgroundGradientAngle = 135, BackgroundGrain = 0.4, LyricsScale = 3.2,
        };
        var copy = new DesignVisualizer();
        copy.CopyFrom(source);
        Assert.Equal(Snapshot(source), Snapshot(copy));
    }

    [Test]
    static void PagesHoldAtMostTheChosenNumberOfLines()
    {
        static bool Never(int _) => false;
        Assert.Equal((0, 3), LyricsStudioLimits.PageOf(0, 10, 4, Never));
        Assert.Equal((0, 3), LyricsStudioLimits.PageOf(3, 10, 4, Never));
        Assert.Equal((4, 7), LyricsStudioLimits.PageOf(5, 10, 4, Never));
        Assert.Equal((8, 9), LyricsStudioLimits.PageOf(9, 10, 4, Never));
        Assert.Equal((2, 2), LyricsStudioLimits.PageOf(2, 10, 1, Never));
    }

    [Test]
    static void APauseStartsANewPage()
    {
        // A long pause after line 1: lines 0-1 are one page, the next page starts at line 2.
        Assert.Equal((0, 1), LyricsStudioLimits.PageOf(1, 10, 4, i => i == 1));
        Assert.Equal((2, 5), LyricsStudioLimits.PageOf(4, 10, 4, i => i == 1));
    }

    [Test]
    static void PagesSurviveOddInput()
    {
        Assert.Equal((0, -1), LyricsStudioLimits.PageOf(3, 0, 4, _ => false));
        Assert.Equal((0, 0), LyricsStudioLimits.PageOf(-5, 3, 0, _ => false));
        Assert.Equal((0, 7), LyricsStudioLimits.PageOf(99, 8, 1000, _ => false));
    }

    [Test]
    static void BackgroundReactionIsOffByDefault()
    {
        var v = new DesignVisualizer();
        Assert.False(BackgroundReaction.IsOn(v));
        Assert.False(v.LyricsReveal);
        Assert.Equal(ReactionSource.Beat, v.BackgroundReactSource);
        Assert.Equal(BackgroundMotion.Still, BackgroundReaction.Motion(v, 1));
    }

    [Test]
    static void BackgroundReactionValuesAreClamped()
    {
        var v = new DesignVisualizer
        {
            BackgroundReactSource = (ReactionSource)77,
            BackgroundReactZoom = 40,
            BackgroundReactSpeed = double.PositiveInfinity,
            BackgroundReactFlash = -3,
            BackgroundReactShake = double.NaN,
            BackgroundReactSmooth = 9,
            LyricsAlign = (VisualizerTextAlign)12,
            CreditsAlign = VisualizerTextAlign.Justify,
        };
        LyricsStudioLimits.Normalize(v, IsHex);
        Assert.Equal(ReactionSource.Beat, v.BackgroundReactSource);
        Assert.Equal(0.5, v.BackgroundReactZoom);
        Assert.Equal(0.0, v.BackgroundReactSpeed);
        Assert.Equal(0.0, v.BackgroundReactFlash);
        Assert.Equal(0.0, v.BackgroundReactShake);
        Assert.Equal(1.0, v.BackgroundReactSmooth);
        Assert.Equal(VisualizerTextAlign.Center, v.LyricsAlign);
        Assert.Equal(VisualizerTextAlign.Left, v.CreditsAlign);

        v.LyricsAlign = VisualizerTextAlign.Justify;
        LyricsStudioLimits.Normalize(v, IsHex);
        Assert.Equal(VisualizerTextAlign.Justify, v.LyricsAlign);
    }

    [Test]
    static void BackgroundLevelRisesFastAndFallsSlowly()
    {
        var level = 0.0;
        for (var i = 0; i < 6; i++) level = BackgroundReaction.Step(level, 1, 1 / 60.0, 0.35);
        Assert.True(level > 0.95, $"rise {level}");
        var snappy = level;
        var slow = level;
        for (var i = 0; i < 10; i++)
        {
            snappy = BackgroundReaction.Step(snappy, 0, 1 / 60.0, 0);
            slow = BackgroundReaction.Step(slow, 0, 1 / 60.0, 1);
        }
        Assert.True(snappy < slow, $"snappy {snappy} slow {slow}");
        Assert.True(slow > 0.5 && slow < 1);
        // Bad input never escapes 0..1.
        Assert.Equal(0.0, BackgroundReaction.Step(double.NaN, double.NaN, double.NaN, double.NaN));
        Assert.True(BackgroundReaction.Step(0.5, 99, 99, -5) <= 1);
    }

    [Test]
    static void BackgroundMotionFollowsTheLevel()
    {
        var v = new DesignVisualizer { BackgroundReactZoom = 0.2, BackgroundReactSpeed = 3, BackgroundReactFlash = 1, BackgroundReactShake = 0 };
        Assert.True(BackgroundReaction.IsOn(v));
        var still = BackgroundReaction.Motion(v, 0);
        Assert.Equal(1.0, still.Zoom);
        Assert.Equal(1.0, still.Speed);
        Assert.Equal(0.0, still.Flash);
        var hit = BackgroundReaction.Motion(v, 1);
        Assert.True(Math.Abs(hit.Zoom - 1.2) < 1e-9);
        Assert.Equal(4.0, hit.Speed);
        Assert.True(hit.Flash > 0 && hit.Flash <= 1);
        // Shaking zooms in a little more so the edges never show.
        v.BackgroundReactShake = 1;
        Assert.True(BackgroundReaction.Motion(v, 1).Zoom > hit.Zoom);
    }

    [Test]
    static void TemplatesStayInsideTheLimits()
    {
        Assert.Equal(9, VisualizerTemplates.All.Select(t => t.Id).Distinct().Count());
        Assert.Equal("Lime", VisualizerTemplates.All[0].Id);
        foreach (var template in VisualizerTemplates.All)
        {
            var v = template.Create();
            var before = Snapshot(v);
            LyricsStudioLimits.Normalize(v, IsHex);
            Assert.Equal(before, Snapshot(v));
            Assert.True(v.Enabled);
            Assert.True(v.BackgroundKind is VisualizerBackgroundKind.Color or VisualizerBackgroundKind.Cover && v.BackgroundFile.Length == 0);
            // Every call gives a fresh copy: changing one must not change the template.
            v.LyricsScale = 1;
            Assert.True(template.Create().LyricsScale > 1);
        }
    }

    static string Snapshot(DesignVisualizer v) => string.Join("|",
        typeof(DesignVisualizer).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.Name != nameof(DesignVisualizer.Layers))
            .OrderBy(p => p.Name)
            .Select(p => p.Name + "=" + Convert.ToString(p.GetValue(v), System.Globalization.CultureInfo.InvariantCulture)));

    [Test]
    public static void PagesEndBeforeTheyOverflowTheBox()
    {
        // Lines 100 px tall, one after the other: a 250 px box fits two of them.
        static double Span(int a, int b) => (b - a + 1) * 100;
        Assert.Equal((0, 1), LyricsStudioLimits.PageOf(0, 10, 4, _ => false, Span, 250));
        Assert.Equal((2, 3), LyricsStudioLimits.PageOf(3, 10, 4, _ => false, Span, 250));
        // A line taller than the box still gets its own page.
        Assert.Equal((4, 4), LyricsStudioLimits.PageOf(4, 10, 4, _ => false, (a, b) => 900, 250));
        // Without a height limit the line count decides, as before.
        Assert.Equal((0, 3), LyricsStudioLimits.PageOf(0, 10, 4, _ => false, Span, double.PositiveInfinity));
    }

    [Test]
    public static void CoverFlowMovesSmoothlyAndStaysOnStage()
    {
        for (var i = 0; i < CoverFlow.Count; i++)
        {
            for (var t = 0.0; t < 400; t += 7.3)
            {
                var a = CoverFlow.At(i, t);
                var b = CoverFlow.At(i, t + 1.0 / 60);
                Assert.True(a.X > -0.2 && a.X < 1.2 && a.Y > -0.2 && a.Y < 1.2);
                Assert.True(a.Size > 0.5);
                // One frame later a copy has barely moved: no jumps.
                Assert.True(Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01);
            }
        }
        Assert.Equal(1.0, CoverFlow.Speed(0, 3));
        Assert.Equal(4.0, CoverFlow.Speed(1, 3));
        Assert.Equal(1.0, CoverFlow.Speed(double.NaN, 3));
        Assert.True(double.IsFinite(CoverFlow.At(0, double.PositiveInfinity).X));
    }
}
