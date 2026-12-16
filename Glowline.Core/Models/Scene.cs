namespace Glowline.Models;

public enum SceneLayerKind { Cover, Image, Text, Shape, Spectrum, Progress, Particles }
public enum SceneShape { Rectangle, Ellipse, Line, Triangle, Diamond, Hexagon, Star, Burst, Heart, Arrow, Cloud }
public enum SpectrumStyle { Bars, Mirror, Circle, Wave, Dots, Area, Blocks, Rays }
public enum SceneFit { Cover, Contain, Stretch }
public enum ReactionSource { Bass, Mid, Treble, Energy, Beat, Pulse }
public enum ReactionTarget { Scale, ScaleX, ScaleY, Opacity, OffsetX, OffsetY, Rotation, Blur, Glow, CornerRadius, Shake }

/// <summary>
/// Limits for everything a scene may hold. They are applied when a design is
/// normalized on this computer and checked strictly when one is imported, so a
/// shared design can never ask for something the renderer cannot afford.
/// </summary>
public static class SceneLimits
{
    public const int MaxLayers = 48;
    public const int MaxReactionsPerLayer = 8;
    public const int MaxTextLength = 400;
    public const int MaxNameLength = 64;
    public const int MinBands = 8;
    public const int MaxBands = 96;
    public const double MaxBlur = 60;
    public const double MaxFontSize = 400;
    public const double MinFontSize = 8;
    public const double MaxShadowOffset = 60;
    public const double MinPatternSize = 6;
    public const double MaxPatternSize = 200;
    public const double MaxOutline = 40;
    public const double MinSpacing = -20;
    public const double MaxSpacing = 120;
    public const double MinLineHeight = 0.6;
    public const double MaxLineHeight = 3;
    public const double MaxCurve = 360;
    public const int MinParticles = 1;
    public const int MaxParticles = 200;
    public const double MinParticleSize = 2;
    public const double MaxParticleSize = 80;
    public const double MinParticleSpeed = 0.1;
    public const double MaxParticleSpeed = 4;
}

/// <summary>Something an audio signal does to a layer: "bass makes it bigger", "the beat makes it glow".</summary>
public sealed class SceneReaction
{
    public ReactionSource Source { get; set; } = ReactionSource.Bass;
    public ReactionTarget Target { get; set; } = ReactionTarget.Scale;

    /// <summary>How much the target moves at full signal (negative reverses it).</summary>
    public double Amount { get; set; } = 0.25;

    /// <summary>0 follows the signal instantly; higher values fade out slowly after a hit.</summary>
    public double Smooth { get; set; } = 0.4;

    /// <summary>Signal below this level is ignored (0 to 0.9), so quiet noise does not move anything.</summary>
    public double Threshold { get; set; }

    /// <summary>The effect is strongest when the signal is silent.</summary>
    public bool Invert { get; set; }

    public SceneReaction Clone() => (SceneReaction)MemberwiseClone();

    public void Normalize()
    {
        if (!Enum.IsDefined(Source)) Source = ReactionSource.Bass;
        if (!Enum.IsDefined(Target)) Target = ReactionTarget.Scale;
        Amount = Clamp(Amount, -3, 3);
        Smooth = Clamp(Smooth, 0, 1);
        Threshold = Clamp(Threshold, 0, 0.9);
    }

    internal static double Clamp(double v, double min, double max) =>
        double.IsFinite(v) ? Math.Min(max, Math.Max(min, v)) : min;
}

/// <summary>
/// One element placed on the visualizer: the cover, a picture, text, a shape or
/// an audio spectrum. Position and size are fractions of the window, so a scene
/// looks the same at any resolution. The lyrics and the song credits are the
/// visualizer's own built-in elements and keep their own settings.
/// </summary>
public sealed class SceneLayer
{
    public string Id { get; set; } = NewId();
    public string Name { get; set; } = "";
    public SceneLayerKind Kind { get; set; } = SceneLayerKind.Image;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }

    /// <summary>The parts of the song it is shown in.</summary>
    public SongMoments Moments { get; set; } = SongMoments.All;

    /// <summary>Stacking order against every other element, lyrics and credits included: higher is in front.</summary>
    public double Order { get; set; }

    // Placement (fractions of the window; X and Y are the center).
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
    public double Width { get; set; } = 0.2;
    public double Height { get; set; } = 0.2;
    public double Rotation { get; set; }
    public double Opacity { get; set; } = 1;

    // Look.
    public double CornerRadius { get; set; }
    public double Blur { get; set; }
    public double ShadowOpacity { get; set; }
    public double ShadowBlur { get; set; } = 24;
    public string ShadowColor { get; set; } = "#000000";
    public double BorderThickness { get; set; }
    public string BorderColor { get; set; } = "#FFFFFF";

    /// <summary>Where the shadow falls, in pixels of a screen 1080 tall.</summary>
    public double ShadowX { get; set; }
    public double ShadowY { get; set; }

    /// <summary>The colors of the element are the ones of the cover of each song.</summary>
    public bool CoverColors { get; set; }

    // Image. Its shape is the one of the shapes.
    public string Asset { get; set; } = "";
    public SceneFit Fit { get; set; } = SceneFit.Cover;
    public SceneFilter Filter { get; set; }
    public bool FlipX { get; set; }

    // Text. {title}, {artist} and {album} are replaced; "\n" starts a new line.
    public string Text { get; set; } = "Text";
    public string Font { get; set; } = "";
    public string Weight { get; set; } = "SemiBold";
    public double FontSize { get; set; } = 48;
    public string Color { get; set; } = "#FFFFFF";
    public VisualizerTextAlign Align { get; set; } = VisualizerTextAlign.Center;
    public VisualizerTextCase Case { get; set; } = VisualizerTextCase.Normal;
    public bool Italic { get; set; }

    /// <summary>"" for a flat color, otherwise the second color of a gradient.</summary>
    public string Color2 { get; set; } = "";
    public double Outline { get; set; }
    public string OutlineColor { get; set; } = "#000000";

    /// <summary>Extra room between letters, in pixels of a screen 1080 tall.</summary>
    public double Spacing { get; set; }

    /// <summary>Height of a line against the natural one of the font.</summary>
    public double LineHeight { get; set; } = 1;

    /// <summary>Degrees of a circle that the width of the text goes around: positive like a rainbow, negative like a smile.</summary>
    public double Curve { get; set; }

    // Shape.
    public SceneShape Shape { get; set; } = SceneShape.Rectangle;
    public string Fill { get; set; } = "#FFFFFF";

    /// <summary>"" for a flat color, otherwise the second color of a gradient.</summary>
    public string Fill2 { get; set; } = "";
    public double GradientAngle { get; set; } = 90;

    /// <summary>The gradient goes from the middle to the edge.</summary>
    public bool Radial { get; set; }
    public double FillOpacity { get; set; } = 1;
    public ScenePattern Pattern { get; set; }
    public double PatternSize { get; set; } = 40;

    // Spectrum.
    public SpectrumStyle Spectrum { get; set; } = SpectrumStyle.Bars;
    public int Bands { get; set; } = 48;

    /// <summary>Bar width as a share of the space each bar has (the rest is the gap).</summary>
    public double BarRatio { get; set; } = 0.7;
    public double Roundness { get; set; } = 0.5;
    public double Sensitivity { get; set; } = 1;
    public double Smoothing { get; set; } = 0.5;

    // Progress of the song. The colors are the fills: what has played and what is left.
    public ProgressStyle Progress { get; set; } = ProgressStyle.Bar;

    // Particles. The colors are the fills too.
    public ParticleStyle Particles { get; set; } = ParticleStyle.Snow;
    public int Count { get; set; } = 60;
    public double Size { get; set; } = 10;
    public double Speed { get; set; } = 1;

    /// <summary>It has something that versions before the Director do not know.</summary>
    public bool NeedsDirector =>
        Moments != SongMoments.All || Loop is not null || Kind > SceneLayerKind.Spectrum || Shape > SceneShape.Line || Spectrum > SpectrumStyle.Dots ||
        ShadowX != 0 || ShadowY != 0 || CoverColors || Filter != SceneFilter.None || FlipX || Color2.Length > 0 || Outline > 0 || Spacing != 0 || LineHeight != 1 ||
        Curve != 0 || Radial || FillOpacity != 1 || Pattern != ScenePattern.None || Kind is SceneLayerKind.Cover or SceneLayerKind.Image && Shape != SceneShape.Rectangle;

    public List<SceneReaction> Reactions { get; set; } = new();

    /// <summary>The animation that repeats, if it has one. Its X and Y are shares of the picture.</summary>
    public LoopAnimation? Loop { get; set; }

    public static string NewId() => "L" + Guid.NewGuid().ToString("N")[..10];

    public SceneLayer Clone()
    {
        var copy = (SceneLayer)MemberwiseClone();
        copy.Reactions = Reactions.Select(r => r.Clone()).ToList();
        copy.Loop = Loop?.Clone();
        return copy;
    }

    /// <summary>Puts every value inside what the renderer supports; returns false when the layer is unusable and should be dropped.</summary>
    public bool Normalize(Func<string, bool> isHexColor, Func<string, bool> isSafeAsset, Func<string, string> cleanFont)
    {
        if (!Enum.IsDefined(Kind)) return false;
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 24 || !Id.All(char.IsAsciiLetterOrDigit)) Id = NewId();
        Name = Security.TextSafety.Clean(Name, SceneLimits.MaxNameLength);
        Moments &= SongMoments.All;
        X = SceneReaction.Clamp(X, -0.5, 1.5);
        Y = SceneReaction.Clamp(Y, -0.5, 1.5);
        Width = SceneReaction.Clamp(Width, 0.005, 2);
        Height = SceneReaction.Clamp(Height, 0.005, 2);
        Rotation = SceneReaction.Clamp(Rotation, -360, 360);
        Opacity = SceneReaction.Clamp(Opacity, 0, 1);
        Order = SceneReaction.Clamp(Order, -1000, 1000);
        CornerRadius = SceneReaction.Clamp(CornerRadius, 0, 0.5);
        Blur = SceneReaction.Clamp(Blur, 0, SceneLimits.MaxBlur);
        ShadowOpacity = SceneReaction.Clamp(ShadowOpacity, 0, 1);
        ShadowBlur = SceneReaction.Clamp(ShadowBlur, 0, 80);
        BorderThickness = SceneReaction.Clamp(BorderThickness, 0, 24);
        ShadowColor = isHexColor(ShadowColor) ? ShadowColor : "#000000";
        BorderColor = isHexColor(BorderColor) ? BorderColor : "#FFFFFF";
        ShadowX = SceneReaction.Clamp(ShadowX, -SceneLimits.MaxShadowOffset, SceneLimits.MaxShadowOffset);
        ShadowY = SceneReaction.Clamp(ShadowY, -SceneLimits.MaxShadowOffset, SceneLimits.MaxShadowOffset);

        Asset = isSafeAsset(Asset) ? Asset : "";
        if (!Enum.IsDefined(Fit)) Fit = SceneFit.Cover;
        if (!Enum.IsDefined(Filter)) Filter = SceneFilter.None;

        Text = Security.TextSafety.Clean(Text, SceneLimits.MaxTextLength, allowNewline: true);
        Font = cleanFont(Font);
        Weight = Weight is "Light" or "Normal" or "Medium" or "SemiBold" or "Bold" or "Black" ? Weight : "SemiBold";
        FontSize = SceneReaction.Clamp(FontSize, SceneLimits.MinFontSize, SceneLimits.MaxFontSize);
        Color = isHexColor(Color) ? Color : "#FFFFFF";
        if (!Enum.IsDefined(Align)) Align = VisualizerTextAlign.Center;
        if (!Enum.IsDefined(Case)) Case = VisualizerTextCase.Normal;
        Color2 = string.IsNullOrEmpty(Color2) || !isHexColor(Color2) ? "" : Color2;
        Outline = SceneReaction.Clamp(Outline, 0, SceneLimits.MaxOutline);
        OutlineColor = isHexColor(OutlineColor) ? OutlineColor : "#000000";
        Spacing = SceneReaction.Clamp(Spacing, SceneLimits.MinSpacing, SceneLimits.MaxSpacing);
        LineHeight = double.IsFinite(LineHeight) ? Math.Clamp(LineHeight, SceneLimits.MinLineHeight, SceneLimits.MaxLineHeight) : 1;
        Curve = double.IsFinite(Curve) ? Math.Clamp(Curve, -SceneLimits.MaxCurve, SceneLimits.MaxCurve) : 0;

        if (!Enum.IsDefined(Shape)) Shape = SceneShape.Rectangle;
        Fill = isHexColor(Fill) ? Fill : "#FFFFFF";
        Fill2 = Fill2.Length == 0 || isHexColor(Fill2) ? Fill2 : "";
        GradientAngle = SceneReaction.Clamp(GradientAngle, 0, 360);
        FillOpacity = SceneReaction.Clamp(FillOpacity, 0, 1);
        if (!Enum.IsDefined(Pattern)) Pattern = ScenePattern.None;
        PatternSize = SceneReaction.Clamp(PatternSize, SceneLimits.MinPatternSize, SceneLimits.MaxPatternSize);

        if (!Enum.IsDefined(Spectrum)) Spectrum = SpectrumStyle.Bars;
        Bands = Math.Clamp(Bands, SceneLimits.MinBands, SceneLimits.MaxBands);
        BarRatio = SceneReaction.Clamp(BarRatio, 0.1, 1);
        Roundness = SceneReaction.Clamp(Roundness, 0, 1);
        Sensitivity = SceneReaction.Clamp(Sensitivity, 0.2, 4);
        Smoothing = SceneReaction.Clamp(Smoothing, 0, 0.95);

        if (!Enum.IsDefined(Progress)) Progress = ProgressStyle.Bar;
        if (!Enum.IsDefined(Particles)) Particles = ParticleStyle.Snow;
        Count = Math.Clamp(Count, SceneLimits.MinParticles, SceneLimits.MaxParticles);
        Size = SceneReaction.Clamp(Size, SceneLimits.MinParticleSize, SceneLimits.MaxParticleSize);
        Speed = SceneReaction.Clamp(Speed, SceneLimits.MinParticleSpeed, SceneLimits.MaxParticleSpeed);

        Reactions = (Reactions ?? new List<SceneReaction>()).Where(r => r is not null)
            .Take(SceneLimits.MaxReactionsPerLayer).ToList();
        foreach (var r in Reactions) r.Normalize();
        if (Loop?.Normalize() != true) Loop = null;
        return true;
    }
}
