namespace Glowline.Models;

/// <summary>A drawing that repeats inside a shape.</summary>
public enum ScenePattern { None, Dots, Stripes, Grid, Checker, Zigzag }

/// <summary>What is done to the colors of a picture.</summary>
public enum SceneFilter { None, Gray, Sepia, Duotone, Invert, Poster, Pixels, Halftone }

public enum ProgressStyle { Bar, Knob, Ring, Blocks }
public enum ParticleStyle { Snow, Stars, Bubbles, Sparks, Confetti, Notes, Hearts }

/// <summary>A look that one click gives to an element. It changes how it is drawn, never what it says or where it is.</summary>
/// <param name="Id">Stable id, also the name of its text ("Look" + Id).</param>
public sealed record SceneLook(string Id, Action<SceneLayer> Dress);

public static class SceneLooks
{
    static readonly SceneLook[] Texts =
    {
        new("Clean", l => l.Weight = "SemiBold"),
        new("Neon", l => (l.Weight, l.ShadowColor, l.ShadowBlur, l.ShadowOpacity) = ("Bold", "#FF3D9A", 34, 1)),
        new("Gradient", l => (l.Weight, l.Color, l.Color2, l.GradientAngle) = ("Black", "#FF8A3D", "#FF3D9A", 45)),
        new("Outline", l => (l.Weight, l.FillOpacity, l.Outline, l.OutlineColor) = ("Black", 0, l.FontSize * 0.03, "#FFFFFF")),
        new("Sticker", l => (l.Weight, l.Color, l.Outline, l.OutlineColor, l.ShadowOpacity, l.ShadowBlur, l.ShadowY) = ("Black", "#FF4F6D", l.FontSize * 0.09, "#FFFFFF", 0.45, 12, 6)),
        new("Retro", l => (l.Weight, l.Color, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur, l.ShadowX, l.ShadowY) = ("Black", "#FFE9B8", "#E2543E", 1, 0, l.FontSize * 0.07, l.FontSize * 0.07)),
        new("Gold", l => (l.Font, l.Weight, l.Color, l.Color2, l.GradientAngle, l.ShadowOpacity, l.ShadowBlur) = ("Georgia", "Bold", "#FFF3C4", "#C98A1B", 90, 0.5, 14)),
        new("Spaced", l => (l.Weight, l.Case, l.Spacing) = ("Light", VisualizerTextCase.Upper, l.FontSize * 0.28)),
        new("Arch", l => (l.Weight, l.Spacing, l.Curve) = ("Bold", l.FontSize * 0.06, 110)),
    };

    static readonly SceneLook[] Pictures =
    {
        new("Clean", l => l.CornerRadius = 0.06),
        new("Circle", l => (l.Shape, l.BorderThickness, l.BorderColor) = (SceneShape.Ellipse, 6, "#FFFFFF")),
        new("Polaroid", l => (l.BorderThickness, l.BorderColor, l.ShadowOpacity, l.ShadowBlur, l.ShadowY) = (16, "#FAF7F0", 0.5, 26, 8)),
        new("Noir", l => (l.Filter, l.CornerRadius) = (SceneFilter.Gray, 0.04)),
        new("Duotone", l => (l.Filter, l.Fill, l.Fill2, l.CornerRadius) = (SceneFilter.Duotone, "#2A1470", "#FF8FB1", 0.04)),
        new("Comic", l => (l.Filter, l.Fill, l.Fill2) = (SceneFilter.Halftone, "#16161D", "#FFE66B")),
        new("Pixels", l => l.Filter = SceneFilter.Pixels),
        new("Heart", l => l.Shape = SceneShape.Heart),
        new("Star", l => (l.Shape, l.CornerRadius) = (SceneShape.Star, 0.08)),
    };

    static readonly SceneLook[] Shapes =
    {
        new("Solid", l => l.CornerRadius = 0.12),
        new("Gradient", l => (l.Fill, l.Fill2, l.GradientAngle, l.CornerRadius) = ("#6A5CFF", "#FF5CA8", 45, 0.12)),
        new("Glass", l => (l.Fill, l.Fill2, l.GradientAngle, l.BorderThickness, l.BorderColor, l.CornerRadius) = ("#33FFFFFF", "#14FFFFFF", 60, 1.5, "#59FFFFFF", 0.08)),
        new("NeonLine", l => (l.FillOpacity, l.BorderThickness, l.BorderColor, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur, l.CornerRadius) = (0, 5, "#FFD9EC", "#FF3D9A", 1, 34, 0.12)),
        new("SoftLight", l => (l.Fill, l.Fill2, l.Radial) = ("#FF4F8B", "#00FF4F8B", true)),
        new("Dots", l => (l.Pattern, l.PatternSize, l.Fill) = (ScenePattern.Dots, 28, "#FFFFFF")),
        new("Stripes", l => (l.Pattern, l.PatternSize, l.Fill, l.Fill2, l.GradientAngle) = (ScenePattern.Stripes, 36, "#FF5C5C", "#FFF1E0", 45)),
        new("Checker", l => (l.Pattern, l.PatternSize, l.Fill, l.Fill2) = (ScenePattern.Checker, 48, "#16161D", "#F4F1EA")),
        new("Retro", l => (l.Fill, l.ShadowColor, l.ShadowOpacity, l.ShadowBlur, l.ShadowX, l.ShadowY, l.CornerRadius) = ("#FFC94D", "#16161D", 1, 0, 14, 14, 0.06)),
    };

    public static IReadOnlyList<SceneLook> For(SceneLayerKind kind) => kind switch
    {
        SceneLayerKind.Text => Texts,
        SceneLayerKind.Cover or SceneLayerKind.Image => Pictures,
        SceneLayerKind.Shape => Shapes,
        _ => Array.Empty<SceneLook>(),
    };

    /// <summary>Gives the look to an element that starts from a plain one, so that nothing of the last look is left.</summary>
    public static void Wear(SceneLayer layer, SceneLook look)
    {
        var plain = new SceneLayer { Kind = layer.Kind, FontSize = layer.FontSize };
        // The shape is what the thing is, not how it looks; only pictures get one from a look.
        if (layer.Kind == SceneLayerKind.Shape) (plain.Shape, plain.Fill) = (layer.Shape, layer.Fill);
        look.Dress(plain);
        CopyLook(plain, layer);
    }

    /// <summary>How an element is drawn, without its content, its place, its parts of the song or its animation.</summary>
    public static void CopyLook(SceneLayer from, SceneLayer to)
    {
        (to.CornerRadius, to.Blur, to.ShadowOpacity, to.ShadowBlur, to.ShadowColor, to.ShadowX, to.ShadowY) =
            (from.CornerRadius, from.Blur, from.ShadowOpacity, from.ShadowBlur, from.ShadowColor, from.ShadowX, from.ShadowY);
        (to.BorderThickness, to.BorderColor, to.CoverColors, to.Fill, to.Fill2, to.FillOpacity, to.GradientAngle, to.Radial, to.Pattern, to.PatternSize) =
            (from.BorderThickness, from.BorderColor, from.CoverColors, from.Fill, from.Fill2, from.FillOpacity, from.GradientAngle, from.Radial, from.Pattern, from.PatternSize);
        if (from.Kind == SceneLayerKind.Text && to.Kind == SceneLayerKind.Text)
            (to.Font, to.Weight, to.Case, to.Italic, to.Color, to.Color2, to.Outline, to.OutlineColor, to.Spacing, to.LineHeight, to.Curve) =
                (from.Font, from.Weight, from.Case, from.Italic, from.Color, from.Color2, from.Outline, from.OutlineColor, from.Spacing, from.LineHeight, from.Curve);
        static bool Picture(SceneLayer l) => l.Kind is SceneLayerKind.Cover or SceneLayerKind.Image;
        if (Picture(from) && Picture(to)) (to.Shape, to.Filter) = (from.Shape, from.Filter);
    }
}

/// <summary>Colors that go together: two for the background, two for the elements and one for what is read.</summary>
/// <param name="Id">Stable id, also the name of its text ("Palette" + Id).</param>
public sealed record ScenePalette(string Id, string Back, string Back2, string Main, string Second, string Ink)
{
    public static IReadOnlyList<ScenePalette> All { get; } = new ScenePalette[]
    {
        new("Night", "#0B1026", "#2B1A52", "#7C5CFF", "#4DD8FF", "#F2F0FF"),
        new("Sunset", "#2A0E2E", "#8A2B4B", "#FF8A3D", "#FFD166", "#FFF3E6"),
        new("Candy", "#FFD6E7", "#C9E4FF", "#FF5CA8", "#6A7BFF", "#3A1B3D"),
        new("Forest", "#0D1F17", "#214A34", "#8FD14F", "#F2C14E", "#F1F7EC"),
        new("Ocean", "#031B2E", "#0B5563", "#2FD6C3", "#8BE9FF", "#EAFBFF"),
        new("Neon", "#07070D", "#14081F", "#FF2E93", "#22E0FF", "#FFFFFF"),
        new("Paper", "#F4EFE4", "", "#D9482B", "#1F3A5F", "#1B1B1B"),
        new("Mono", "#111111", "", "#F5F5F5", "#8A8A8A", "#FFFFFF"),
        new("Gold", "#14100A", "#3A2A10", "#E8B84A", "#FFF0BF", "#FFF8E6"),
        new("Lava", "#1A0505", "#5A0F0F", "#FF4B2B", "#FFB02E", "#FFEFE6"),
        new("Mint", "#DFF6EC", "#BFEBDD", "#12A67C", "#FF7A59", "#10362C"),
        new("Retro", "#264653", "", "#E9C46A", "#E76F51", "#FDF6E3"),
    };

    /// <summary>Paints the whole design. Pictures keep their own colors; see-through fills stay see-through.</summary>
    public void Paint(DesignVisualizer v)
    {
        ArgumentNullException.ThrowIfNull(v);
        if (v.BackgroundKind == VisualizerBackgroundKind.Color) (v.BackgroundColor, v.BackgroundColor2) = (Back, Back2);
        // On a picture or a video what reads well stays automatic.
        if (v.BackgroundKind == VisualizerBackgroundKind.Color) (v.LyricsColorMode, v.LyricsColor) = (VisualizerLyricsColorMode.Custom, Ink);
        if (v.LyricsHighlightColor.Length > 0) v.LyricsHighlightColor = Main;
        if (v.CreditsColor.Length > 0) v.CreditsColor = Ink;
        var turn = 0;
        foreach (var l in v.Layers)
        {
            l.CoverColors = false;
            var (first, second) = turn % 2 == 0 ? (Main, Second) : (Second, Main);
            if (l.Kind == SceneLayerKind.Text)
            {
                l.Color = l.Color2.Length > 0 ? first : Ink;
                if (l.Color2.Length > 0) l.Color2 = second;
                if (l.FillOpacity < 0.05) l.OutlineColor = Ink;
            }
            else if (l.Kind is not (SceneLayerKind.Cover or SceneLayerKind.Image) || l.Filter is SceneFilter.Duotone or SceneFilter.Halftone)
            {
                var picture = l.Kind is SceneLayerKind.Cover or SceneLayerKind.Image;
                l.Fill = Keep(l.Fill, picture ? Back : first);
                if (l.Fill2.Length > 0) l.Fill2 = Keep(l.Fill2, second);
                turn++;
            }
            // A dark shadow is a shadow; any other is a glow.
            if (!Dark(l.ShadowColor)) l.ShadowColor = first;
        }
    }

    static string Solid(string hex) => hex.Length == 9 ? "#" + hex[3..] : hex;

    static string Keep(string old, string now) => old.Length == 9 ? "#" + old[1..3] + now[1..] : now;

    static bool Dark(string hex)
    {
        var s = Solid(hex);
        return s.Length == 7 && Convert.ToInt32(s[1..3], 16) + Convert.ToInt32(s[3..5], 16) + Convert.ToInt32(s[5..7], 16) < 120;
    }
}
