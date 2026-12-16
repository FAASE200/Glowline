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
        new VisualizerTemplate("Vinyl", Vinyl),
        new VisualizerTemplate("NeonNight", NeonNight),
        new VisualizerTemplate("Synthwave", Synthwave),
        new VisualizerTemplate("Scrapbook", Scrapbook),
        new VisualizerTemplate("GlassRoom", GlassRoom),
        new VisualizerTemplate("Comic", Comic),
        new VisualizerTemplate("Orbit", Orbit),
        new VisualizerTemplate("Editorial", Editorial),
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

    static DesignVisualizer Short(this DesignVisualizer v, double heightPercent)
    {
        v.LyricsHeightPercent = heightPercent;
        return v;
    }

    const double Wide = 16 / 9.0;

    /// <summary>Lyrics in a place of their own over a flat or two-color background, and the elements from back to front.</summary>
    static DesignVisualizer Build(string back, string back2, double angle, string ink, double x, double y, double width, double scale, VisualizerTextAlign align,
        double lyricsOrder, params SceneLayer[] layers)
    {
        var v = Flat(back, ink);
        (v.BackgroundColor2, v.BackgroundGradientAngle) = (back2, angle);
        (v.LyricsX, v.LyricsY, v.LyricsWidthPercent, v.LyricsScale, v.LyricsAlign, v.LyricsOrder) = (x, y, width, scale, align, lyricsOrder);
        (v.LyricsInactiveOpacity, v.LyricsDistanceFade, v.LyricsInactiveScale, v.VerseTransition) = (0.45, 1, 0.94, VisualizerVerseTransition.Slide);
        for (var i = 0; i < layers.Length; i++)
        {
            (layers[i].Order, layers[i].Id) = (i + 1, "T" + (i + 1));
            v.Layers.Add(layers[i]);
        }
        return v;
    }

    static SceneLayer At(string name, SceneLayerKind kind, double x, double y, double width, double height) =>
        new() { Name = name, Kind = kind, X = x, Y = y, Width = width, Height = height };

    /// <summary>As tall as it is wide on a wide screen.</summary>
    static SceneLayer Square(string name, SceneLayerKind kind, double x, double y, double height) => At(name, kind, x, y, height / Wide, height);

    static SceneLayer With(this SceneLayer layer, Action<SceneLayer> set)
    {
        set(layer);
        return layer;
    }

    static SceneReaction On(ReactionSource source, ReactionTarget target, double amount) => new() { Source = source, Target = target, Amount = amount };

    /// <summary>The cover as a record that turns on a warm table, with what is left of the song around it.</summary>
    static DesignVisualizer Vinyl() => Build("#1C1410", "#3B2417", 60, "#FFF3E2", 0.7, 0.48, 46, 1.15, VisualizerTextAlign.Left, 20,
        Square("Light", SceneLayerKind.Shape, 0.26, 0.45, 1.1).With(l => (l.Shape, l.Fill, l.Fill2, l.Radial, l.Opacity, l.CoverColors) = (SceneShape.Ellipse, "#FF9A4D", "#00FF9A4D", true, 0.35, true)),
        Square("Record", SceneLayerKind.Shape, 0.26, 0.45, 0.66).With(l => (l.Shape, l.Fill, l.Fill2, l.Radial, l.ShadowOpacity, l.ShadowBlur) = (SceneShape.Ellipse, "#26262B", "#0B0B0D", true, 0.7, 40)),
        Square("Cover", SceneLayerKind.Cover, 0.26, 0.45, 0.34).With(l => (l.Shape, l.Loop) = (SceneShape.Ellipse, LoopAnimation.Create(LoopPreset.Spin))),
        Square("Hole", SceneLayerKind.Shape, 0.26, 0.45, 0.03).With(l => (l.Shape, l.Fill) = (SceneShape.Ellipse, "#1C1410")),
        Square("Progress", SceneLayerKind.Progress, 0.26, 0.45, 0.74).With(l => (l.Progress, l.BarRatio, l.Fill, l.Fill2, l.CoverColors) = (ProgressStyle.Ring, 0.1, "#FF9A4D", "#22FFFFFF", true)),
        At("Title", SceneLayerKind.Text, 0.26, 0.89, 0.42, 0.07).With(l => (l.Text, l.FontSize, l.Weight, l.Color) = ("{title}", 38, "Bold", "#FFF3E2")),
        At("Artist", SceneLayerKind.Text, 0.26, 0.945, 0.42, 0.05).With(l => (l.Text, l.FontSize, l.Weight, l.Color, l.Opacity) = ("{artist}", 24, "Normal", "#FFF3E2", 0.7)));

    static DesignVisualizer NeonNight() => Build("#07070D", "#1B0A2E", 90, "#FFFFFF", 0.5, 0.56, 64, 1.25, VisualizerTextAlign.Center, 20,
        At("Sparks", SceneLayerKind.Particles, 0.5, 0.5, 1, 1).With(l => (l.Particles, l.Count, l.Size, l.Speed, l.Fill, l.Fill2, l.Opacity) = (ParticleStyle.Sparks, 50, 7, 0.6, "#FF2E93", "#22E0FF", 0.8)),
        At("Sign", SceneLayerKind.Shape, 0.5, 0.17, 0.56, 0.2).With(l =>
        {
            (l.FillOpacity, l.BorderThickness, l.BorderColor, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur, l.CornerRadius) = (0, 5, "#D9FBFF", "#22E0FF", 1, 34, 0.3);
            l.Reactions.Add(On(ReactionSource.Beat, ReactionTarget.Opacity, 0.25));
            l.Opacity = 0.8;
        }),
        At("Title", SceneLayerKind.Text, 0.5, 0.17, 0.52, 0.16).With(l => (l.Text, l.FontSize, l.Weight, l.Color, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur) = ("{title}", 64, "Bold", "#FFE3F1", "#FF2E93", 1, 36)),
        At("Music", SceneLayerKind.Spectrum, 0.5, 0.93, 1, 0.14).With(l => (l.Spectrum, l.Bands, l.Fill, l.Fill2, l.Roundness) = (SpectrumStyle.Blocks, 64, "#FF2E93", "#22E0FF", 0)));

    static DesignVisualizer Synthwave() => Build("#14062E", "#FF5C8A", 90, "#FFFFFF", 0.5, 0.22, 70, 1.3, VisualizerTextAlign.Center, 20,
        At("Stars", SceneLayerKind.Particles, 0.5, 0.25, 1, 0.5).With(l => (l.Particles, l.Count, l.Size, l.Fill, l.Opacity) = (ParticleStyle.Stars, 80, 5, "#FFFFFF", 0.8)),
        Square("Sun", SceneLayerKind.Shape, 0.5, 0.68, 0.52).With(l =>
        {
            (l.Shape, l.Fill, l.Fill2, l.GradientAngle, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur) = (SceneShape.Ellipse, "#FFE26A", "#FF3D8B", 90, "#FF5C8A", 0.9, 70);
            l.Reactions.Add(On(ReactionSource.Bass, ReactionTarget.Scale, 0.06));
        }),
        At("Floor", SceneLayerKind.Shape, 0.5, 0.87, 1, 0.28).With(l => (l.Fill, l.Fill2, l.GradientAngle) = ("#2A0B57", "#0B0320", 90)),
        At("Grid", SceneLayerKind.Shape, 0.5, 0.87, 1, 0.28).With(l => (l.Pattern, l.PatternSize, l.Fill, l.Opacity) = (ScenePattern.Grid, 70, "#22E0FF", 0.55)),
        At("Music", SceneLayerKind.Spectrum, 0.5, 0.66, 1, 0.14).With(l => (l.Spectrum, l.Bands, l.Fill, l.Fill2, l.Opacity) = (SpectrumStyle.Area, 40, "#2A0B57", "#2A0B57", 1)),
        At("Title", SceneLayerKind.Text, 0.5, 0.86, 0.8, 0.14).With(l => (l.Text, l.FontSize, l.Weight, l.Color, l.Color2, l.Outline, l.OutlineColor, l.Italic) = ("{title}", 76, "Black", "#FFFFFF", "#22E0FF", 3, "#14062E", true))).Short(34);

    static DesignVisualizer Scrapbook() => Build("#EFE3CF", "", 90, "#3A2E26", 0.69, 0.5, 48, 1.1, VisualizerTextAlign.Left, 20,
        At("Paper", SceneLayerKind.Shape, 0.5, 0.5, 1, 1).With(l => (l.Pattern, l.PatternSize, l.Fill, l.Opacity) = (ScenePattern.Dots, 34, "#C9B697", 0.7)),
        Square("Cover", SceneLayerKind.Cover, 0.25, 0.43, 0.56).With(l => (l.BorderThickness, l.BorderColor, l.ShadowOpacity, l.ShadowBlur, l.ShadowY, l.Rotation) = (18, "#FFFDF7", 0.35, 26, 10, -5)),
        At("Tape", SceneLayerKind.Shape, 0.25, 0.145, 0.13, 0.05).With(l => (l.Fill, l.Rotation) = ("#B3F2D16B", 3)),
        Square("Heart", SceneLayerKind.Shape, 0.415, 0.7, 0.12).With(l => (l.Shape, l.Fill, l.Rotation, l.BorderThickness, l.BorderColor, l.Loop) = (SceneShape.Heart, "#E4572E", 14, 4, "#FFFDF7", LoopAnimation.Create(LoopPreset.Pulse))),
        At("Title", SceneLayerKind.Text, 0.25, 0.83, 0.44, 0.12).With(l => (l.Text, l.Font, l.FontSize, l.Weight, l.Color, l.Rotation) = ("{title}", "Ink Free", 54, "Bold", "#3A2E26", -3)),
        At("Artist", SceneLayerKind.Text, 0.25, 0.92, 0.44, 0.06).With(l => (l.Text, l.Font, l.FontSize, l.Weight, l.Color, l.Rotation) = ("{artist}", "Ink Free", 32, "Normal", "#7A6653", -3)));

    static DesignVisualizer GlassRoom()
    {
        var v = Build("#101018", "", 90, "#FFFFFF", 0.67, 0.5, 50, 1.1, VisualizerTextAlign.Left, 20,
            At("Glass", SceneLayerKind.Shape, 0.5, 0.5, 0.9, 0.8).With(l => (l.Fill, l.Fill2, l.GradientAngle, l.BorderThickness, l.BorderColor, l.CornerRadius) = ("#33FFFFFF", "#14FFFFFF", 60, 1.5, "#59FFFFFF", 0.06)),
            Square("Cover", SceneLayerKind.Cover, 0.23, 0.4, 0.46).With(l => (l.CornerRadius, l.ShadowOpacity, l.ShadowBlur) = (0.08, 0.5, 40)),
            At("Title", SceneLayerKind.Text, 0.23, 0.71, 0.3, 0.1).With(l => (l.Text, l.FontSize, l.Weight) = ("{title}", 40, "Bold")),
            At("Artist", SceneLayerKind.Text, 0.23, 0.775, 0.3, 0.05).With(l => (l.Text, l.FontSize, l.Weight, l.Opacity) = ("{artist}", 24, "Normal", 0.75)),
            At("Progress", SceneLayerKind.Progress, 0.23, 0.835, 0.27, 0.02).With(l => (l.Progress, l.Fill, l.Fill2, l.Roundness) = (ProgressStyle.Knob, "#FFFFFF", "#40FFFFFF", 1)));
        (v.BackgroundKind, v.BackgroundBlur, v.BackgroundDim) = (VisualizerBackgroundKind.Cover, 30, 0.35);
        return v;
    }

    static DesignVisualizer Comic()
    {
        var v = Build("#FFD93D", "", 90, "#16161D", 0.75, 0.45, 44, 1.2, VisualizerTextAlign.Center, 20,
            At("Dots", SceneLayerKind.Shape, 0.5, 0.5, 1, 1).With(l => (l.Pattern, l.PatternSize, l.Fill, l.Opacity) = (ScenePattern.Dots, 30, "#FF9F1C", 0.6)),
            Square("Burst", SceneLayerKind.Shape, 0.26, 0.45, 0.82).With(l => (l.Shape, l.Fill, l.BorderThickness, l.BorderColor, l.Loop) = (SceneShape.Burst, "#FFFFFF", 6, "#16161D", LoopAnimation.Create(LoopPreset.Swing).Calm(0.2, 5))),
            Square("Cover", SceneLayerKind.Cover, 0.26, 0.45, 0.4).With(l =>
            {
                (l.Filter, l.Fill, l.Fill2, l.BorderThickness, l.BorderColor, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur, l.ShadowX, l.ShadowY, l.Rotation) =
                    (SceneFilter.Halftone, "#16161D", "#FF5C5C", 6, "#16161D", "#16161D", 1, 0, 12, 12, -4);
                l.Reactions.Add(On(ReactionSource.Beat, ReactionTarget.Scale, 0.08));
            }),
            At("Title", SceneLayerKind.Text, 0.5, 0.91, 0.94, 0.15).With(l => (l.Text, l.Font, l.Case, l.FontSize, l.Color, l.Outline, l.OutlineColor, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur, l.ShadowX, l.ShadowY) =
                ("{title}", "Impact", VisualizerTextCase.Upper, 92, "#FF3B3B", 6, "#16161D", "#16161D", 1, 0, 7, 7)));
        v.LyricsWeight = "Bold";
        return v;
    }

    /// <summary>The title goes around the cover, like the label of a record.</summary>
    static DesignVisualizer Orbit() => Build("#0B1026", "#2B1A52", 45, "#F2F0FF", 0.72, 0.5, 44, 1.1, VisualizerTextAlign.Left, 20,
        At("Stars", SceneLayerKind.Particles, 0.5, 0.5, 1, 1).With(l => (l.Particles, l.Count, l.Size, l.Fill, l.Fill2, l.Opacity) = (ParticleStyle.Stars, 110, 5, "#FFFFFF", "#9FB4FF", 0.8)),
        Square("Music", SceneLayerKind.Spectrum, 0.28, 0.5, 0.98).With(l => (l.Spectrum, l.Bands, l.Fill, l.Fill2, l.CoverColors) = (SpectrumStyle.Rays, 72, "#7C5CFF", "#4DD8FF", true)),
        Square("Cover", SceneLayerKind.Cover, 0.28, 0.5, 0.4).With(l => (l.Shape, l.ShadowOpacity, l.ShadowBlur) = (SceneShape.Ellipse, 0.6, 40)),
        Square("Words", SceneLayerKind.Text, 0.28, 0.5, 0.485).With(l =>
        {
            (l.Text, l.FontSize, l.Weight, l.Case, l.Spacing, l.Curve, l.Color) = ("{title}  •  {artist}", 26, "SemiBold", VisualizerTextCase.Upper, 6, 360, "#F2F0FF");
            l.Loop = LoopAnimation.Create(LoopPreset.Spin).Calm(1, 24);
        }));

    /// <summary>Black on paper, like the page of a magazine.</summary>
    static DesignVisualizer Editorial()
    {
        var v = Build("#F4EFE4", "", 90, "#1B1B1B", 0.3, 0.62, 48, 1.05, VisualizerTextAlign.Left, 20,
            At("Band", SceneLayerKind.Shape, 0.8, 0.5, 0.4, 1).With(l => l.Fill = "#D9482B"),
            Square("Cover", SceneLayerKind.Cover, 0.72, 0.52, 0.62).With(l => l.Filter = SceneFilter.Gray),
            At("Title", SceneLayerKind.Text, 0.36, 0.17, 0.64, 0.24).With(l => (l.Text, l.Font, l.FontSize, l.Weight, l.Align, l.Color, l.LineHeight, l.Spacing) =
                ("{title}", "Georgia", 104, "Bold", VisualizerTextAlign.Left, "#1B1B1B", 0.85, -2)),
            At("Rule", SceneLayerKind.Shape, 0.2, 0.325, 0.32, 0.006).With(l => l.Fill = "#1B1B1B"),
            At("Artist", SceneLayerKind.Text, 0.2, 0.36, 0.32, 0.04).With(l => (l.Text, l.FontSize, l.Weight, l.Case, l.Align, l.Color, l.Spacing) =
                ("{artist}", 20, "SemiBold", VisualizerTextCase.Upper, VisualizerTextAlign.Left, "#1B1B1B", 6)));
        v.LyricsFont = "Georgia";
        v.LyricsHeightPercent = 46;
        return v;
    }

    /// <summary>The same loop with smaller moves and its own length.</summary>
    static LoopAnimation Calm(this LoopAnimation loop, double share, double seconds)
    {
        loop.Seconds = seconds;
        foreach (var key in loop.Keys) (key.X, key.Y, key.RotationZ) = (key.X * share, key.Y * share, key.RotationZ * share);
        return loop;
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
