using System;
using System.Collections.Generic;

namespace Glowline.Models;

/// <summary>A ready-made visualizer the library offers as a starting point.</summary>
/// <param name="Id">Stable id, also the name of its localized title ("VisualizerTemplate" + Id).</param>
public sealed record VisualizerTemplate(string Id, Func<DesignVisualizer> Create);

/// <summary>
/// The built-in visualizer templates. Each one only uses settings any user can reach in the builder.
/// </summary>
public static class VisualizerTemplates
{
    public static IReadOnlyList<VisualizerTemplate> All { get; } = new[]
    {
        new VisualizerTemplate("Lime", Lime),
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

    /// <summary>Acid green, plain lowercase words spread across a square block, each one showing up as it is sung.</summary>
    static DesignVisualizer Lime()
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
        // Tall enough for three wrapped lines; a page that would not fit ends early instead of being cut.
        v.LyricsHeightPercent = 92;
        v.LyricsPageMode = true;
        v.LyricsPageLines = 3;
        v.BackgroundReactSource = ReactionSource.Beat;
        v.BackgroundReactFlash = 0.15;
        return v;
    }
}
