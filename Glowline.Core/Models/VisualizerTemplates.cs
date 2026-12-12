using System;
using System.Collections.Generic;

namespace Glowline.Models;

/// <summary>A ready-made visualizer the library offers as a starting point.</summary>
/// <param name="Id">Stable id, also the name of its localized title ("VisualizerTemplate" + Id).</param>
public sealed record VisualizerTemplate(string Id, Func<DesignVisualizer> Create);

/// <summary>
/// The built-in visualizer templates: a mirrored acid-green wall of text, a lyric video page on a grainy gradient, and
/// a book page with a highlighter. Each one only uses settings any user can reach in the builder.
/// </summary>
public static class VisualizerTemplates
{
    public static IReadOnlyList<VisualizerTemplate> All { get; } = new[]
    {
        new VisualizerTemplate("Mirror", Mirror),
        new VisualizerTemplate("LyricVideo", LyricVideo),
        new VisualizerTemplate("Page", Page),
        new VisualizerTemplate("Reveal", Reveal),
    };

    /// <summary>Plain text on a flat background: no veil, no shadow, no credits, every line equally visible.</summary>
    static DesignVisualizer Flat(string background, string ink)
    {
        var v = new DesignVisualizer
        {
            Enabled = true,
            BackgroundKind = VisualizerBackgroundKind.Color,
            BackgroundColor = background,
            BackgroundFile = "",
            BackgroundDim = 0,
            BackgroundVignette = 0,
            ShowCredits = false,
            LyricsBackdrop = false,
            LyricsShadow = 0,
            LyricsColorMode = VisualizerLyricsColorMode.Custom,
            LyricsColor = ink,
            LyricsHighlightColor = "",
            LyricsInactiveOpacity = 1,
            LyricsSpacing = 0,
            LyricsDistanceFade = 0,
            LyricsInactiveScale = 1,
            LyricsDistanceBlur = 0,
            LyricsDimUnsung = false,
            VerseTransition = VisualizerVerseTransition.None,
        };
        v.Layers.Clear();
        return v;
    }

    static DesignVisualizer Mirror()
    {
        var v = Flat("#8ACE00", "#000000");
        v.LyricsFont = "Arial";
        v.LyricsWeight = "Normal";
        v.LyricsCase = VisualizerTextCase.Lower;
        // Mirrored, so a left alignment lands the text on the right edge.
        v.LyricsAlign = VisualizerTextAlign.Left;
        v.LyricsMirrorX = true;
        v.LyricsCondense = 0.78;
        v.LyricsBlur = 2;
        v.LyricsScale = 3.4;
        v.LyricsLineHeight = 0.9;
        v.LyricsX = 0.48;
        v.LyricsY = 0.5;
        v.LyricsWidthPercent = 100;
        v.LyricsHeightPercent = 120;
        v.LyricsBleed = true;
        v.LyricsPageMode = true;
        v.LyricsPageLines = 4;
        return v;
    }

    static DesignVisualizer LyricVideo()
    {
        var v = Flat("#E8306B", "#FFFFFF");
        v.BackgroundColor2 = "#F47A3A";
        v.BackgroundGradientAngle = 20;
        v.BackgroundGrain = 0.55;
        v.LyricsFont = "Impact";
        v.LyricsWeight = "Normal";
        v.LyricsCase = VisualizerTextCase.Upper;
        v.LyricsAlign = VisualizerTextAlign.Center;
        v.LyricsScale = 2.6;
        v.LyricsLineHeight = 0.95;
        v.LyricsX = 0.5;
        v.LyricsY = 0.5;
        v.LyricsWidthPercent = 60;
        v.LyricsHeightPercent = 90;
        v.LyricsShadow = 0.4;
        v.LyricsPageMode = true;
        v.LyricsPageLines = 2;
        return v;
    }

    /// <summary>Acid green, plain lowercase words spread across a square block, each one showing up as it is sung.</summary>
    static DesignVisualizer Reveal()
    {
        var v = Flat("#8ACE00", "#000000");
        v.LyricsFont = "Arial";
        v.LyricsWeight = "Normal";
        v.LyricsCase = VisualizerTextCase.Lower;
        v.LyricsAlign = VisualizerTextAlign.Justify;
        v.LyricsReveal = true;
        v.LyricsCondense = 0.88;
        v.LyricsBlur = 1.2;
        v.LyricsScale = 3.2;
        v.LyricsLineHeight = 0.95;
        v.LyricsX = 0.5;
        v.LyricsY = 0.5;
        v.LyricsWidthPercent = 52;
        v.LyricsHeightPercent = 80;
        v.LyricsPageMode = true;
        v.LyricsPageLines = 3;
        v.BackgroundReactSource = ReactionSource.Beat;
        v.BackgroundReactFlash = 0.15;
        return v;
    }

    static DesignVisualizer Page()
    {
        var v = Flat("#ECEDE6", "#111111");
        v.LyricsFont = "Georgia";
        v.LyricsWeight = "Normal";
        v.LyricsAlign = VisualizerTextAlign.Left;
        v.LyricsScale = 2.4;
        v.LyricsLineHeight = 1.15;
        v.LyricsX = 0.5;
        v.LyricsY = 0.5;
        v.LyricsWidthPercent = 110;
        v.LyricsHeightPercent = 110;
        v.LyricsBleed = true;
        v.LyricsHighlightStyle = LyricsHighlightStyle.Marker;
        v.LyricsMarkerColor = LyricsStudioLimits.DefaultMarkerColor;
        v.LyricsMarkerPadding = 0.15;
        v.LyricsMarkerRadius = 0.35;
        return v;
    }
}
