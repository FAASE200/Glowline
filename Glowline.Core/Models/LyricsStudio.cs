namespace Glowline.Models;

/// <summary>How the words already sung on the current line stand out.</summary>
public enum LyricsHighlightStyle
{
    /// <summary>The sung words change color (the original look).</summary>
    Color,

    /// <summary>A rounded highlighter mark grows behind the sung words, like a marker pen on a page.</summary>
    Marker,

    /// <summary>A bar under the sung words.</summary>
    Underline,
}

/// <summary>A number a design may hold: its allowed range and the value used when it is missing or broken.</summary>
public readonly record struct StudioRange(double Min, double Max, double Default)
{
    /// <summary>Puts a value inside the range; anything that is not a finite number becomes the default.</summary>
    public double Clamp(double value) =>
        double.IsFinite(value) ? Math.Min(Max, Math.Max(Min, value)) : Default;

    public bool Contains(double value) => double.IsFinite(value) && value >= Min && value <= Max;
}

/// <summary>
/// Limits of the lyric "studio" options of the visualizer (line profile, page mode, highlighter,
/// transforms and background extras). The same table normalizes a design on this computer and
/// checks an imported .glow strictly, so a shared design can never ask for more than the renderer affords.
/// </summary>
public static class LyricsStudioLimits
{
    // Size and box (wider than before so text can be huge and run past the window edges).
    public static readonly StudioRange Scale = new(0.6, 4, 1);
    public static readonly StudioRange LineHeight = new(0.6, 2, 1.2);
    public static readonly StudioRange WidthPercent = new(25, 150, 64);
    public static readonly StudioRange HeightPercent = new(20, 150, 48);
    public static readonly StudioRange X = new(-0.3, 1.3, 0.5);
    public static readonly StudioRange Y = new(-0.3, 1.3, 0.55);

    // Line profile: how lines away from the current one look.
    public static readonly StudioRange DistanceFade = new(0, 1, 1);
    public static readonly StudioRange InactiveScale = new(0.5, 1, 0.96);
    public static readonly StudioRange DistanceBlur = new(0, 2, 1);

    // Transforms of the whole lyrics block.
    public static readonly StudioRange Rotation = new(-45, 45, 0);
    public static readonly StudioRange Skew = new(-30, 30, 0);
    public static readonly StudioRange Blur = new(0, 20, 0);
    public static readonly StudioRange Condense = new(0.5, 1.5, 1);

    // Page mode.
    public const int MinPageLines = 1;
    public const int MaxPageLines = 8;
    public const int DefaultPageLines = 4;

    // Highlighter.
    public const string DefaultMarkerColor = "#F2E600";
    public static readonly StudioRange MarkerPadding = new(0, 0.6, 0.15);
    public static readonly StudioRange MarkerRadius = new(0, 1, 0.35);

    // Background extras.
    public static readonly StudioRange GradientAngle = new(0, 360, 90);
    public static readonly StudioRange Grain = new(0, 1, 0);

    /// <summary>
    /// Puts every studio value of a visualizer inside what the renderer supports. Colors must pass
    /// <paramref name="isHexColor"/>; an optional color may also be empty.
    /// </summary>
    public static void Normalize(DesignVisualizer v, Func<string, bool> isHexColor)
    {
        ArgumentNullException.ThrowIfNull(v);
        ArgumentNullException.ThrowIfNull(isHexColor);
        v.LyricsScale = Scale.Clamp(v.LyricsScale);
        v.LyricsLineHeight = LineHeight.Clamp(v.LyricsLineHeight);
        v.LyricsWidthPercent = WidthPercent.Clamp(v.LyricsWidthPercent);
        v.LyricsHeightPercent = HeightPercent.Clamp(v.LyricsHeightPercent);
        v.LyricsX = X.Clamp(v.LyricsX);
        v.LyricsY = Y.Clamp(v.LyricsY);

        v.LyricsDistanceFade = DistanceFade.Clamp(v.LyricsDistanceFade);
        v.LyricsInactiveScale = InactiveScale.Clamp(v.LyricsInactiveScale);
        v.LyricsDistanceBlur = DistanceBlur.Clamp(v.LyricsDistanceBlur);

        v.LyricsRotation = Rotation.Clamp(v.LyricsRotation);
        v.LyricsSkew = Skew.Clamp(v.LyricsSkew);
        v.LyricsBlur = Blur.Clamp(v.LyricsBlur);
        v.LyricsCondense = Condense.Clamp(v.LyricsCondense);

        v.LyricsPageLines = Math.Clamp(v.LyricsPageLines, MinPageLines, MaxPageLines);

        if (!Enum.IsDefined(v.LyricsHighlightStyle)) v.LyricsHighlightStyle = LyricsHighlightStyle.Color;
        v.LyricsMarkerColor = v.LyricsMarkerColor is { } marker && isHexColor(marker) ? marker : DefaultMarkerColor;
        v.LyricsMarkerPadding = MarkerPadding.Clamp(v.LyricsMarkerPadding);
        v.LyricsMarkerRadius = MarkerRadius.Clamp(v.LyricsMarkerRadius);

        v.BackgroundColor2 = v.BackgroundColor2 is { Length: > 0 } second && isHexColor(second) ? second : "";
        v.BackgroundGradientAngle = GradientAngle.Clamp(v.BackgroundGradientAngle);
        v.BackgroundGrain = Grain.Clamp(v.BackgroundGrain);

        if (!Enum.IsDefined(v.LyricsAlign)) v.LyricsAlign = VisualizerTextAlign.Center;
        // Justify is for the lyrics; the credits line keeps one of the three plain alignments.
        if (!Enum.IsDefined(v.CreditsAlign) || v.CreditsAlign == VisualizerTextAlign.Justify) v.CreditsAlign = VisualizerTextAlign.Left;
        BackgroundReaction.Normalize(v);
    }

    /// <summary>
    /// The lines shown together in page mode: pages hold at most <paramref name="linesPerPage"/> lines and a new
    /// page also starts after a long pause (<paramref name="breaksAfter"/> is true for a line followed by one).
    /// Returns the first and last line index of the page holding <paramref name="current"/>.
    /// </summary>
    public static (int First, int Last) PageOf(int current, int lineCount, int linesPerPage, Func<int, bool> breaksAfter) =>
        PageOf(current, lineCount, linesPerPage, breaksAfter, null, double.PositiveInfinity);

    /// <summary>
    /// Like the plain overload, but a page also ends before the line that would make it taller than
    /// <paramref name="maxHeight"/>: <paramref name="span"/> gives the height from one line's top to another's bottom.
    /// A single line taller than the box still gets a page of its own.
    /// </summary>
    public static (int First, int Last) PageOf(int current, int lineCount, int linesPerPage, Func<int, bool> breaksAfter,
        Func<int, int, double>? span, double maxHeight)
    {
        ArgumentNullException.ThrowIfNull(breaksAfter);
        var fits = span is not null && maxHeight > 0 && double.IsFinite(maxHeight);
        if (lineCount <= 0) return (0, -1);
        current = Math.Clamp(current, 0, lineCount - 1);
        linesPerPage = Math.Clamp(linesPerPage, MinPageLines, MaxPageLines);
        var first = 0;
        var count = 0;
        for (var i = 0; i < lineCount; i++)
        {
            count++;
            var last = i == lineCount - 1 || count == linesPerPage || breaksAfter(i) ||
                       fits && span!(first, i + 1) > maxHeight;
            if (last)
            {
                if (current >= first && current <= i) return (first, i);
                first = i + 1;
                count = 0;
            }
        }
        return (first, lineCount - 1);
    }
}
