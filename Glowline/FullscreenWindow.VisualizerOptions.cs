using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Everything the visualizer lets people tune beyond the basics: the controls are
// built here from small helpers, so each option is one line that says what it
// reads and what it changes. Also: fonts, the color picker and undo.
public partial class FullscreenWindow
{
    static readonly string[] VisualizerColorPresets =
    {
        "#FFFFFF", "#141418", "#FFD54F", "#7FDBFF", "#FF7AB6", "#A8FF9E", "#FF8A3D", "#B388FF",
    };

    // Credits templates offered as one-click chips; the box below takes any other.
    static readonly string[] CreditsFormatPresets =
    {
        "{title} - {artist} - {album}",
        "{title} - {artist}",
        "{artist} - {title}",
        "{title} · {artist}",
        "{title}\\n{artist}",
        "{title}",
    };

    List<Action> _visualizerLoaders = new();
    readonly List<Button> _vizMoreToggles = new();
    readonly List<(DesignVisualizer Design, DesignFile File)> _visualizerUndo = new();
    DesignVisualizer? _visualizerLastState;
    DesignFile? _visualizerLastFile;
    string _visualizerLastJson = "";
    DateTime _visualizerLastChange;
    bool _visualizerUndoing;

    ColorWheelPicker? _colorPicker;
    Panel? _colorPickerHost;
    Action<string>? _colorPickerApply;
    DispatcherTimer? _colorApplyTimer;
    string? _pendingPickedColor;

    List<string>? _installedFonts;
    bool _loadingFontList;
    string _fontWidthKey = "";
    readonly Dictionary<int, double> _lineWidths = new();

    // ------------------------------------------------------------------
    // Style values used by the lyrics renderer

    /// <summary>Everything about the design that changes how the lyric lines are built.</summary>
    /// <remarks>A value type, so the per-frame "did the style change?" check allocates nothing.</remarks>
    readonly record struct VisualizerStyle(string Font, string FontFile, string Weight, VisualizerTextAlign Align,
        VisualizerTextCase Case, double Scale, double LineHeight, double Spacing, double Viewport);

    VisualizerStyle VisualizerStyleKey()
    {
        if (!_visualizerActive) return default;
        var v = Visualizer;
        return new VisualizerStyle(v.LyricsFont, v.LyricsFontFile, v.LyricsWeight, v.LyricsAlign, v.LyricsCase,
            Math.Round(v.LyricsScale, 3), Math.Round(v.LyricsLineHeight, 3), Math.Round(v.LyricsSpacing, 3),
            Math.Round(VisualizerViewportScale(), 3));
    }

    /// <summary>The visualizer's own font, or null when the design's font applies.</summary>
    FontFamily? VisualizerFontFamily()
    {
        if (!_visualizerActive) return null;
        var v = Visualizer;
        if (v.LyricsFont.Length == 0) return null;
        return BuildVisualizerFont(v.LyricsFont, v.LyricsFontFile);
    }

    static FontFamily BuildVisualizerFont(string family, string fontFile)
    {
        var path = VisualizerMediaStore.ResolveFont(fontFile);
        if (path is not null)
        {
            try
            {
                var folder = Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar;
                return new FontFamily(new Uri(folder), "./" + Path.GetFileName(path) + "#" + family + ", Segoe UI");
            }
            catch (Exception ex)
            {
                Log.Write("visualizer font file: " + ex.Message);
            }
        }
        return new FontFamily(family + ", Segoe UI");
    }

    /// <summary>
    /// How big the visualizer is next to a 1080p screen. Text and spacing follow it,
    /// so a small window shows the same composition as the full screen.
    /// </summary>
    double VisualizerViewportScale()
    {
        if (!_visualizerActive) return 1;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1)
        {
            w = ActualWidth;
            h = ActualHeight;
        }
        if (w < 1 || h < 1) return 1;
        var raw = Math.Min(w / 1920.0, h / 1080.0);
        // Softened, so text in a small window stays readable; rounded so resizing doesn't relayout every pixel.
        var scale = Math.Clamp(Math.Pow(raw, 0.75), 0.5, 1.4);
        return Math.Round(scale * 50) / 50;
    }

    Color VisualizerHighlightInk(Color ink) =>
        _visualizerActive && VisualizerMediaStore.IsHexColor(Visualizer.LyricsHighlightColor)
            ? ParseColor(Visualizer.LyricsHighlightColor)
            : ink;

    internal static string CaseText(string text, VisualizerTextCase textCase) => textCase switch
    {
        VisualizerTextCase.Upper => text.ToUpper(CultureInfo.CurrentCulture),
        VisualizerTextCase.Lower => text.ToLower(CultureInfo.CurrentCulture),
        _ => text,
    };

    static LrcLine ApplyVisualizerCase(LrcLine line, VisualizerTextCase textCase)
    {
        IReadOnlyList<LrcWord>? Words(IReadOnlyList<LrcWord>? words) =>
            words?.Select(w => new LrcWord { Time = w.Time, Text = CaseText(w.Text, textCase) }).ToList();
        return new LrcLine
        {
            Time = line.Time,
            Text = CaseText(line.Text, textCase),
            Words = Words(line.Words),
            Background = CaseText(line.Background, textCase),
            BackgroundWords = Words(line.BackgroundWords),
            Romanized = line.Romanized,
            Translation = line.Translation,
            SourceTime = line.SourceTime,
        };
    }

    /// <summary>Width of the widest wrapped line of a lyric, as drawn now.</summary>
    double LyricTextWidth(int index, double maxWidth)
    {
        var key = $"{_appliedVisualizerKey}|{_baseFontSize:0.##}|{maxWidth:0}|{_lines.GetHashCode()}";
        if (key != _fontWidthKey)
        {
            _fontWidthKey = key;
            _lineWidths.Clear();
        }
        if (_lineWidths.TryGetValue(index, out var cached)) return cached;
        if (index < 0 || index >= _lines.Count) return 0;
        var line = EffectiveLine(_lines[index]);
        var text = line.Background.Length > 0 ? line.Text + "\n" + line.Background : line.Text;
        double width;
        try
        {
            var formatted = new FormattedText(text.Length == 0 ? " " : text, CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface(_fontFamily, FontStyles.Normal, _fontWeight, FontStretches.Normal),
                _baseFontSize, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(10, maxWidth),
            };
            width = Math.Min(maxWidth, formatted.Width);
        }
        catch (Exception)
        {
            width = maxWidth * 0.6;
        }
        _lineWidths[index] = width;
        return width;
    }

    // ------------------------------------------------------------------
    // Building the option controls

    void BuildVisualizerOptions()
    {
        BuildBackgroundOptions();
        BuildLyricsOptions();
        BuildCreditsOptions();

        NumberInPlaceOf(VisualizerDimSlider, "VisualizerDim", Percent);
        NumberInPlaceOf(VisualizerLyricsSizeSlider, "Size", Percent);
        NumberInPlaceOf(VisualizerCreditsSizeSlider, "Size", Pixels);

        VisualizerMenuReset.Click += (_, __) => ResetVisualizerSection(_visualizerMenu);
        DirectorTabReset.Click += (_, __) => ResetVisualizerSection(VisualizerMenuKind.Background);
        VisualizerUndoButton.Click += (_, __) => UndoVisualizer();
        DirectorRedoButton.Click += (_, __) => RedoVisualizer();
        VisualizerMoreFontsButton.Click += (_, __) => ToggleFontBrowser();
        VisualizerFontFileButton.Click += async (_, __) => await PickVisualizerFontFileAsync();
        VisualizerFontSearch.TextChanged += (_, __) => FilterFontList();
        VisualizerFontList.SelectionChanged += (_, __) =>
        {
            if (_loadingFontList || _loadingVisualizerMenu || VisualizerFontList.SelectedItem is not string family) return;
            SetVisualizerFont(family, "");
        };
    }

    void BuildBackgroundOptions()
    {
        var fit = VisualizerBackgroundFitPanel;
        VizSegments(fit, "VisualizerFit", new (VisualizerBackgroundFit, object)[]
            {
                (VisualizerBackgroundFit.Cover, Loc.T("VisualizerFitCover")),
                (VisualizerBackgroundFit.Contain, Loc.T("VisualizerFitContain")),
                (VisualizerBackgroundFit.Stretch, Loc.T("VisualizerFitStretch")),
                (VisualizerBackgroundFit.Original, Loc.T("VisualizerFitOriginal")),
            }, 2, () => Visualizer.BackgroundFit, value =>
            {
                Visualizer.BackgroundFit = value;
                BackgroundOptionChanged();
            }, tipKey: "VisualizerFitTip");
        VizSlider(fit, "VisualizerZoom", 100, 300, () => Visualizer.BackgroundZoom * 100, value =>
        {
            Visualizer.BackgroundZoom = value / 100;
            BackgroundOptionChanged();
        }, Percent);
        VizSwitch(fit, "VisualizerBlurredBars", () => Visualizer.BackgroundBlurredBars, value =>
        {
            Visualizer.BackgroundBlurredBars = value;
            BackgroundOptionChanged();
        }, "VisualizerBlurredBarsTip");
        fit.Children.Add(VizHint("VisualizerFrameHint"));

        // A custom background color joins the swatches.
        var custom = CreateCustomColorChip(() => VisualizerSwatchColors.Contains(Visualizer.BackgroundColor, StringComparer.OrdinalIgnoreCase)
            ? "" : Visualizer.BackgroundColor);
        custom.Click += (_, __) => ToggleColorPicker(VisualizerBackgroundColorHost, ParseColor(Visualizer.BackgroundColor), hex =>
        {
            Visualizer.BackgroundColor = hex;
            Visualizer.BackgroundFile = "";
            Visualizer.BackgroundKind = VisualizerBackgroundKind.Color;
            OnVisualizerEdited(reloadBackground: true);
            LoadVisualizerMenu();
        });
        VisualizerSwatches.Children.Add(custom);
        _visualizerLoaders.Add(() => PaintCustomChip(custom,
            Visualizer.BackgroundKind == VisualizerBackgroundKind.Color &&
            !VisualizerSwatchColors.Contains(Visualizer.BackgroundColor, StringComparer.OrdinalIgnoreCase)
                ? Visualizer.BackgroundColor : ""));

        var more = VizMore(VisualizerBackgroundMore);
        BuildBackgroundMusic(more);
        BuildBackgroundExtras(more);
        VizSlider(more, "VisualizerPositionX", 0, 100, () => Visualizer.BackgroundFocusX * 100, value =>
        {
            Visualizer.BackgroundFocusX = value / 100;
            BackgroundOptionChanged();
        }, Percent);
        VizSlider(more, "VisualizerPositionY", 0, 100, () => Visualizer.BackgroundFocusY * 100, value =>
        {
            Visualizer.BackgroundFocusY = value / 100;
            BackgroundOptionChanged();
        }, Percent);
        VizSlider(more, "VisualizerBackgroundBlur", 0, 30, () => Visualizer.BackgroundBlur, value =>
        {
            Visualizer.BackgroundBlur = Math.Round(value);
            BackgroundOptionChanged();
        }, v => v.ToString("0", CultureInfo.CurrentCulture));
        VizSlider(more, "VisualizerVignette", 0, 100, () => Visualizer.BackgroundVignette * 100, value =>
        {
            Visualizer.BackgroundVignette = value / 100;
            BackgroundOptionChanged();
        }, Percent);
        VizSlider(more, "VisualizerSpeed", 25, 200, () => Visualizer.BackgroundSpeed * 100, value =>
        {
            Visualizer.BackgroundSpeed = Math.Round(value / 5) * 5 / 100;
            ApplyVisualizerSpeed();
            PersistVisualizer();
        }, v => (Math.Round(v / 5) * 5 / 100).ToString("0.##", CultureInfo.CurrentCulture) + "×", "VisualizerSpeedTip");
    }

    /// <summary>The color of the lyrics as the row of colors knows it; empty when the background decides it.</summary>
    string LyricsInkHex() => Visualizer.LyricsColorMode switch
    {
        VisualizerLyricsColorMode.Auto => "",
        VisualizerLyricsColorMode.White => "#FFFFFF",
        VisualizerLyricsColorMode.Black => "#141418",
        _ => Visualizer.LyricsColor,
    };

    void SetLyricsInk(string hex)
    {
        var v = Visualizer;
        if (hex.Length == 0) v.LyricsColorMode = VisualizerLyricsColorMode.Auto;
        else if (hex.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase)) v.LyricsColorMode = VisualizerLyricsColorMode.White;
        else if (hex.Equals("#141418", StringComparison.OrdinalIgnoreCase)) v.LyricsColorMode = VisualizerLyricsColorMode.Black;
        else
        {
            v.LyricsColorMode = VisualizerLyricsColorMode.Custom;
            v.LyricsColor = hex;
        }
        if (hex.Length == 0) MeasureVisualizerContrast(force: true);
        RepaintVisualizerInk();
        PersistVisualizer();
    }

    void BuildLyricsOptions()
    {
        var ink = VizColorRow(VisualizerInkChoices, VisualizerInkPickerHost, "VisualizerTextAuto", "VisualizerTextAutoTip",
            LyricsInkHex, SetLyricsInk);
        _ = ink;

        VizSwitch(VisualizerLyricsMore, "VisualizerNoGlide", () => Visualizer.LyricsNoGlide, value =>
        {
            Visualizer.LyricsNoGlide = value;
            PersistVisualizer();
        }, "VisualizerNoGlideTip");
        var more = VizMore(VisualizerLyricsMore);
        VizSlider(more, "VisualizerWidth", 25, 150, () => Visualizer.LyricsWidthPercent, value =>
        {
            Visualizer.LyricsWidthPercent = Math.Round(value);
            LayoutVisualizer();
            PersistVisualizer();
        }, Percent);
        VizSlider(more, "VisualizerHeight", 20, 150, () => Visualizer.LyricsHeightPercent, value =>
        {
            Visualizer.LyricsHeightPercent = Math.Round(value);
            LayoutVisualizer();
            PersistVisualizer();
        }, Percent);
        VizSwitch(more, "VisualizerBleed", () => Visualizer.LyricsBleed, value =>
        {
            Visualizer.LyricsBleed = value;
            LayoutVisualizer();
            PersistVisualizer();
        }, "VisualizerBleedTip");
        VizSegments(more, "VisualizerAlign", LyricsAlignOptions(), 2, () => Visualizer.LyricsAlign, value =>
        {
            Visualizer.LyricsAlign = value;
            LyricsTextOptionChanged();
        });
        VizSegments(more, "VisualizerWeight", new (string, object)[]
            {
                ("Light", WeightSample(FontWeights.Light)),
                ("Normal", WeightSample(FontWeights.Normal)),
                ("SemiBold", WeightSample(FontWeights.SemiBold)),
                ("Bold", WeightSample(FontWeights.Bold)),
                ("Black", WeightSample(FontWeights.Black)),
            }, 5, () => Visualizer.LyricsWeight, value =>
            {
                Visualizer.LyricsWeight = value;
                LyricsTextOptionChanged();
            });
        VizSegments(more, "VisualizerCase", CaseOptions(), 3, () => Visualizer.LyricsCase, value =>
        {
            Visualizer.LyricsCase = value;
            LyricsTextOptionChanged();
        });
        VizSlider(more, "VisualizerLineHeight", 60, 200, () => Visualizer.LyricsLineHeight * 100, value =>
        {
            Visualizer.LyricsLineHeight = Math.Round(value) / 100;
            LyricsTextOptionChanged();
        }, Percent);
        VizSlider(more, "VisualizerVerseSpacing", 0, 80, () => Visualizer.LyricsSpacing, value =>
        {
            Visualizer.LyricsSpacing = Math.Round(value);
            LyricsTextOptionChanged();
        }, v => v.ToString("0", CultureInfo.CurrentCulture));
        VizSlider(more, "VisualizerOtherLines", 5, 100, () => Visualizer.LyricsInactiveOpacity * 100, value =>
        {
            Visualizer.LyricsInactiveOpacity = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent, "VisualizerOtherLinesTip");
        more.Children.Add(VizLabel("VisualizerHighlightColor", "VisualizerHighlightColorTip"));
        var highlightRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var highlightHost = new StackPanel();
        more.Children.Add(highlightRow);
        more.Children.Add(highlightHost);
        VizColorRow(highlightRow, highlightHost, "VisualizerSameAsText", null, () => Visualizer.LyricsHighlightColor, hex =>
        {
            Visualizer.LyricsHighlightColor = hex;
            RepaintVisualizerInk();
            PersistVisualizer();
        });
        BuildLyricsHighlighter(more);
        VizSlider(more, "VisualizerShadow", 0, 100, () => Visualizer.LyricsShadow * 100, value =>
        {
            Visualizer.LyricsShadow = Math.Round(value) / 100;
            ApplyVisualizerBackdrop();
            PersistVisualizer();
        }, Percent);

        BuildLyricsLineProfile(more);
        BuildLyricsTransform(more);

        more.Children.Add(VizSubhead("VisualizerVeil"));
        VizSlider(more, "VisualizerVeilStrength", 5, 100, () => Visualizer.VeilOpacity * 100, value =>
        {
            Visualizer.VeilOpacity = Math.Round(value) / 100;
            VeilOptionChanged();
        }, Percent);
        VizSlider(more, "VisualizerVeilWidth", 20, 300, () => Visualizer.VeilWidth * 100, value =>
        {
            Visualizer.VeilWidth = Math.Round(value) / 100;
            VeilOptionChanged();
        }, Percent, "VisualizerVeilWidthTip");
        VizSlider(more, "VisualizerVeilHeight", 20, 300, () => Visualizer.VeilHeight * 100, value =>
        {
            Visualizer.VeilHeight = Math.Round(value) / 100;
            VeilOptionChanged();
        }, Percent);
        VizSlider(more, "VisualizerVeilSoftness", 0, 100, () => Visualizer.VeilSoftness * 100, value =>
        {
            Visualizer.VeilSoftness = Math.Round(value) / 100;
            VeilOptionChanged();
        }, Percent);
        more.Children.Add(VizLabel("VisualizerVeilColor"));
        var veilRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var veilHost = new StackPanel();
        more.Children.Add(veilRow);
        more.Children.Add(veilHost);
        VizColorRow(veilRow, veilHost, "VisualizerTextAuto", "VisualizerVeilAutoTip", () => Visualizer.VeilColor, hex =>
        {
            Visualizer.VeilColor = hex;
            VeilOptionChanged();
        });
    }

    /// <summary>How the lines around the current one look: fade, size and focus by distance, and the words still to come.</summary>
    void BuildLyricsLineProfile(Panel more)
    {
        more.Children.Add(VizSubhead("VisualizerLinesSection"));
        VizSwitch(more, "VisualizerPageMode", () => Visualizer.LyricsPageMode, value =>
        {
            Visualizer.LyricsPageMode = value;
            PersistVisualizer();
        }, "VisualizerPageModeTip");
        VizSlider(more, "VisualizerPageLines", LyricsStudioLimits.MinPageLines, LyricsStudioLimits.MaxPageLines,
            () => Visualizer.LyricsPageLines, value =>
            {
                Visualizer.LyricsPageLines = (int)Math.Round(value);
                PersistVisualizer();
            }, v => Math.Round(v).ToString("0", CultureInfo.CurrentCulture), "VisualizerPageLinesTip");
        VizSlider(more, "VisualizerDistanceFade", 0, 100, () => Visualizer.LyricsDistanceFade * 100, value =>
        {
            Visualizer.LyricsDistanceFade = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent, "VisualizerDistanceFadeTip");
        VizSlider(more, "VisualizerInactiveSize", 50, 100, () => Visualizer.LyricsInactiveScale * 100, value =>
        {
            Visualizer.LyricsInactiveScale = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent, "VisualizerInactiveSizeTip");
        VizSlider(more, "VisualizerDistanceBlur", 0, 200, () => Visualizer.LyricsDistanceBlur * 100, value =>
        {
            Visualizer.LyricsDistanceBlur = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent, "VisualizerDistanceBlurTip");
        VizSwitch(more, "VisualizerDimUnsung", () => Visualizer.LyricsDimUnsung, value =>
        {
            Visualizer.LyricsDimUnsung = value;
            LyricsTextOptionChanged();
        }, "VisualizerDimUnsungTip");
        VizSwitch(more, "VisualizerReveal", () => Visualizer.LyricsReveal, value =>
        {
            Visualizer.LyricsReveal = value;
            LyricsTextOptionChanged();
        }, "VisualizerRevealTip");
    }

    /// <summary>How the sung words stand out: a color change, a highlighter mark behind them or an underline.</summary>
    void BuildLyricsHighlighter(Panel more)
    {
        VizSegments(more, "VisualizerHighlightStyle", new (LyricsHighlightStyle, object)[]
            {
                (LyricsHighlightStyle.Color, Loc.T("VisualizerHighlightColorOnly")),
                (LyricsHighlightStyle.Marker, Loc.T("VisualizerHighlightMarker")),
                (LyricsHighlightStyle.Underline, Loc.T("VisualizerHighlightUnderline")),
            }, 3, () => Visualizer.LyricsHighlightStyle, value =>
            {
                Visualizer.LyricsHighlightStyle = value;
                LyricsTextOptionChanged();
            }, "VisualizerHighlightStyleTip");
        more.Children.Add(VizLabel("VisualizerMarkerColor"));
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var host = new StackPanel();
        more.Children.Add(row);
        more.Children.Add(host);
        VizColorRow(row, host, null, null, () => Visualizer.LyricsMarkerColor, hex =>
        {
            Visualizer.LyricsMarkerColor = hex.Length > 0 ? hex : LyricsStudioLimits.DefaultMarkerColor;
            LyricsTextOptionChanged();
        });
        VizSlider(more, "VisualizerMarkerPadding", 0, 60, () => Visualizer.LyricsMarkerPadding * 100, value =>
        {
            Visualizer.LyricsMarkerPadding = Math.Round(value) / 100;
            LyricsTextOptionChanged();
        }, Percent);
        VizSlider(more, "VisualizerMarkerRadius", 0, 100, () => Visualizer.LyricsMarkerRadius * 100, value =>
        {
            Visualizer.LyricsMarkerRadius = Math.Round(value) / 100;
            LyricsTextOptionChanged();
        }, Percent);
    }

    /// <summary>Mirror, condensed letters, rotation, slant and blur of the whole lyrics block.</summary>
    void BuildLyricsTransform(Panel more)
    {
        more.Children.Add(VizSubhead("VisualizerTransformSection"));
        void Changed()
        {
            LayoutVisualizer();
            PersistVisualizer();
        }
        VizSwitch(more, "VisualizerMirrorX", () => Visualizer.LyricsMirrorX, value => { Visualizer.LyricsMirrorX = value; Changed(); });
        VizSwitch(more, "VisualizerMirrorY", () => Visualizer.LyricsMirrorY, value => { Visualizer.LyricsMirrorY = value; Changed(); });
        VizSlider(more, "VisualizerCondense", 50, 150, () => Visualizer.LyricsCondense * 100, value =>
        {
            Visualizer.LyricsCondense = Math.Round(value) / 100;
            Changed();
        }, Percent, "VisualizerCondenseTip");
        static string Degrees(double v) => Math.Round(v).ToString("0", CultureInfo.CurrentCulture) + "°";
        VizSlider(more, "VisualizerRotation", -45, 45, () => Visualizer.LyricsRotation, value =>
        {
            Visualizer.LyricsRotation = Math.Round(value);
            Changed();
        }, Degrees);
        VizSlider(more, "VisualizerSkew", -30, 30, () => Visualizer.LyricsSkew, value =>
        {
            Visualizer.LyricsSkew = Math.Round(value);
            Changed();
        }, Degrees);
        VizSlider(more, "VisualizerTextBlur", 0, 20, () => Visualizer.LyricsBlur, value =>
        {
            Visualizer.LyricsBlur = Math.Round(value * 2) / 2;
            Changed();
        }, v => (Math.Round(v * 2) / 2).ToString("0.#", CultureInfo.CurrentCulture));
    }

    void BuildCreditsOptions()
    {
        var panel = VisualizerCreditsMore;
        VizSlider(panel, "VisualizerCreditsSpeed", 50, 250, () => Visualizer.CreditsSpeed * 100, value =>
        {
            Visualizer.CreditsSpeed = Math.Round(value / 5) * 5 / 100;
            PersistVisualizer();
        }, v => (Math.Round(v / 5) * 5 / 100).ToString("0.##", CultureInfo.CurrentCulture) + "×");

        panel.Children.Add(VizLabel("VisualizerCreditsText"));
        var formats = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(formats);
        var formatBox = new TextBox
        {
            FontSize = 12.5,
            Padding = new Thickness(8, 5, 8, 5),
            MaxLength = VisualizerMediaStore.MaxCreditsFormatLength,
            ToolTip = Loc.T("VisualizerCreditsFormatTip"),
        };
        formatBox.SetResourceReference(BackgroundProperty, "SettingsGlassFill");
        formatBox.SetResourceReference(ForegroundProperty, "SettingsInk");
        formatBox.SetResourceReference(TextBox.CaretBrushProperty, "SettingsInk");
        formatBox.SetResourceReference(BorderBrushProperty, "SettingsGlassBorder");
        foreach (var preset in CreditsFormatPresets)
        {
            var chip = new Button
            {
                Content = FormatLabel(preset),
                Tag = preset,
                FontSize = 11.5,
                Padding = new Thickness(9, 3, 9, 4),
                Margin = new Thickness(0, 0, 6, 6),
                Style = (Style)FindResource("SettingsAction"),
            };
            chip.Click += (_, __) => SetCreditsFormat(preset);
            formats.Children.Add(chip);
        }
        formatBox.TextChanged += (_, __) =>
        {
            if (_loadingVisualizerMenu) return;
            SetCreditsFormat(formatBox.Text, fromBox: true);
        };
        panel.Children.Add(formatBox);
        panel.Children.Add(VizHint("VisualizerCreditsFormatHint"));
        _visualizerLoaders.Add(() =>
        {
            if (!formatBox.IsKeyboardFocusWithin) formatBox.Text = Visualizer.CreditsFormat;
            foreach (var child in formats.Children)
                if (child is Button chip) MarkSelected(chip, string.Equals((string)chip.Tag, Visualizer.CreditsFormat, StringComparison.Ordinal), 2);
        });

        panel.Children.Add(VizLabel("VisualizerCreditsColor"));
        var colorRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var colorHost = new StackPanel();
        panel.Children.Add(colorRow);
        panel.Children.Add(colorHost);
        VizColorRow(colorRow, colorHost, "VisualizerSameAsText", null, () => Visualizer.CreditsColor, hex =>
        {
            Visualizer.CreditsColor = hex;
            ApplyVisualizerCreditsStyle();
            PersistVisualizer();
        });

        var more = VizMore(panel);
        VizSegments(more, "VisualizerAlign", AlignOptions(), 3, () => Visualizer.CreditsAlign, value =>
        {
            Visualizer.CreditsAlign = value;
            ApplyVisualizerCreditsStyle();
            LayoutVisualizer();
            PersistVisualizer();
        });
        VizSegments(more, "VisualizerCase", CaseOptions(), 3, () => Visualizer.CreditsCase, value =>
        {
            Visualizer.CreditsCase = value;
            _visualizerCreditsText = "";
            UpdateVisualizerCredits(animate: false);
            PersistVisualizer();
        });
        var corner = new Button
        {
            Content = Loc.T("VisualizerCreditsCorner"),
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)FindResource("SettingsAction"),
        };
        corner.Click += (_, __) =>
        {
            var d = new DesignVisualizer();
            Visualizer.CreditsX = d.CreditsX;
            Visualizer.CreditsY = d.CreditsY;
            Visualizer.CreditsAlign = d.CreditsAlign;
            ApplyVisualizerCreditsStyle();
            LayoutVisualizer();
            PersistVisualizer();
            LoadVisualizerMenu();
        };
        more.Children.Add(corner);
    }

    void SetCreditsFormat(string format, bool fromBox = false)
    {
        var clean = VisualizerMediaStore.SanitizeCreditsFormat(format);
        if (clean == Visualizer.CreditsFormat) return;
        Visualizer.CreditsFormat = clean;
        _visualizerCreditsText = "";
        UpdateVisualizerCredits(animate: false);
        PersistVisualizer();
        if (fromBox) RefreshVisualizerLoaders();
        else LoadVisualizerMenu();
    }

    static string FormatLabel(string template) =>
        template.Replace("{title}", Loc.T("VisualizerFieldTitle"))
            .Replace("{artist}", Loc.T("VisualizerFieldArtist"))
            .Replace("{album}", Loc.T("VisualizerFieldAlbum"))
            .Replace("\\n", " ⏎ ");

    /// <summary>Fills a credits template. A separator next to a missing field is left out.</summary>
    internal static string RenderCreditsFormat(string template, string title, string artist, string album)
    {
        var output = new StringBuilder();
        var seenField = false;
        var emitted = false;
        string? pending = null;
        var lastFieldEmpty = false;
        var endsWithLiteral = false;
        var i = 0;
        var literal = new StringBuilder();

        void FlushLiteral()
        {
            if (literal.Length == 0) return;
            var text = literal.ToString().Replace("\\n", "\n");
            literal.Clear();
            endsWithLiteral = true;
            if (!seenField) output.Append(text);
            else if (emitted) pending = text;
        }

        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                var close = template.IndexOf('}', i + 1);
                if (close > i)
                {
                    var name = template.Substring(i + 1, close - i - 1).Trim().ToLowerInvariant();
                    string? value = name switch
                    {
                        "title" or "song" => title,
                        "artist" => artist,
                        "album" => album,
                        _ => null,
                    };
                    if (value is not null)
                    {
                        FlushLiteral();
                        endsWithLiteral = false;
                        seenField = true;
                        if (value.Length > 0)
                        {
                            if (emitted && pending is not null) output.Append(pending);
                            output.Append(value);
                            emitted = true;
                            pending = null;
                            lastFieldEmpty = false;
                        }
                        else
                        {
                            lastFieldEmpty = true;
                        }
                        i = close + 1;
                        continue;
                    }
                }
            }
            literal.Append(template[i]);
            i++;
        }
        FlushLiteral();
        if (endsWithLiteral && !lastFieldEmpty && emitted && pending is not null) output.Append(pending);
        return output.ToString().Trim();
    }

    // ------------------------------------------------------------------
    // What each kind of change re-applies

    /// <summary>The background moving with the music: what it listens to, and how much it zooms, speeds up, flashes and shakes.</summary>
    void BuildBackgroundMusic(Panel more)
    {
        more.Children.Add(VizSubhead("VisualizerMusicSection"));
        VizSegments(more, "VisualizerMusicSource", new (ReactionSource, object)[]
            {
                (ReactionSource.Beat, Loc.T("SceneSrcBeat")),
                (ReactionSource.Bass, Loc.T("SceneSrcBass")),
                (ReactionSource.Pulse, Loc.T("SceneSrcPulse")),
                (ReactionSource.Energy, Loc.T("SceneSrcEnergy")),
                (ReactionSource.Mid, Loc.T("SceneSrcMid")),
                (ReactionSource.Treble, Loc.T("SceneSrcTreble")),
            }, 3, () => Visualizer.BackgroundReactSource, value =>
            {
                Visualizer.BackgroundReactSource = value;
                PersistVisualizer();
            }, "VisualizerMusicSourceTip");
        VizSlider(more, "VisualizerMusicSpeed", 0, 300, () => Visualizer.BackgroundReactSpeed * 100, value =>
        {
            Visualizer.BackgroundReactSpeed = Math.Round(value) / 100;
            PersistVisualizer();
        }, v => "+" + Percent(v), "VisualizerMusicSpeedTip");
        VizSlider(more, "VisualizerMusicZoom", 0, 50, () => Visualizer.BackgroundReactZoom * 100, value =>
        {
            Visualizer.BackgroundReactZoom = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent);
        VizSlider(more, "VisualizerMusicFlash", 0, 100, () => Visualizer.BackgroundReactFlash * 100, value =>
        {
            Visualizer.BackgroundReactFlash = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent);
        VizSlider(more, "VisualizerMusicShake", 0, 100, () => Visualizer.BackgroundReactShake * 100, value =>
        {
            Visualizer.BackgroundReactShake = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent);
        VizSlider(more, "VisualizerMusicSmooth", 0, 100, () => Visualizer.BackgroundReactSmooth * 100, value =>
        {
            Visualizer.BackgroundReactSmooth = Math.Round(value) / 100;
            PersistVisualizer();
        }, Percent, "VisualizerMusicSmoothTip");
        more.Children.Add(VizHint("VisualizerMusicHint"));
    }

    /// <summary>A second color that turns the plain background into a gradient, its angle, and a still film grain.</summary>
    void BuildBackgroundExtras(Panel more)
    {
        void Repaint()
        {
            VisualizerLayer.Background = VisualizerBackgroundBrush();
            if (Visualizer.LyricsColorMode == VisualizerLyricsColorMode.Auto) RepaintVisualizerInk();
            InvalidateVisualizerContrast();
            PersistVisualizer();
        }
        more.Children.Add(VizLabel("VisualizerGradientColor", "VisualizerGradientColorTip"));
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var host = new StackPanel();
        more.Children.Add(row);
        more.Children.Add(host);
        VizColorRow(row, host, "VisualizerGradientNone", null, () => Visualizer.BackgroundColor2, hex =>
        {
            Visualizer.BackgroundColor2 = hex;
            Repaint();
        });
        VizSlider(more, "VisualizerGradientAngle", 0, 360, () => Visualizer.BackgroundGradientAngle, value =>
        {
            Visualizer.BackgroundGradientAngle = Math.Round(value);
            Repaint();
        }, v => Math.Round(v).ToString("0", CultureInfo.CurrentCulture) + "°");
        VizSlider(more, "VisualizerGrain", 0, 100, () => Visualizer.BackgroundGrain * 100, value =>
        {
            Visualizer.BackgroundGrain = Math.Round(value) / 100;
            ApplyVisualizerGrain();
            PersistVisualizer();
        }, Percent, "VisualizerGrainTip");
    }

    void BackgroundOptionChanged()
    {
        LayoutVisualizerBackground();
        InvalidateVisualizerContrast();
        PersistVisualizer();
    }

    void LyricsTextOptionChanged()
    {
        ApplyTextStyle(force: true);
        RepaintVisualizerInk();
        LayoutVisualizer();
        PersistVisualizer();
    }

    void VeilOptionChanged()
    {
        ApplyVisualizerBackdrop();
        PersistVisualizer();
    }

    void ApplyVisualizerSpeed()
    {
        var speed = Math.Clamp(Visualizer.BackgroundSpeed, 0.25, 2);
        try
        {
            VideoSetSpeed(speed);
        }
        catch (Exception ex)
        {
            Log.Write("visualizer speed: " + ex.Message);
        }
    }

    void RefreshVisualizerLoaders()
    {
        var was = _loadingVisualizerMenu;
        _loadingVisualizerMenu = true;
        foreach (var load in _visualizerLoaders) load();
        foreach (var load in _dockLoaders) load();
        foreach (var load in _libraryLoaders) load();
        _loadingVisualizerMenu = was;
    }

    // ------------------------------------------------------------------
    // Control helpers

    static string Percent(double value) => value.ToString("0.#", CultureInfo.CurrentCulture) + " %";

    TextBlock VizLabel(string key, string? tipKey = null)
    {
        var label = new TextBlock { Text = Loc.T(key), FontSize = 12, Margin = new Thickness(0, 12, 0, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        if (tipKey is not null) label.ToolTip = Loc.T(tipKey);
        return label;
    }

    TextBlock VizHint(string key)
    {
        var hint = new TextBlock { Text = Loc.T(key), FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        return hint;
    }

    TextBlock VizSubhead(string key)
    {
        var head = new TextBlock { Text = Loc.T(key), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 0) };
        head.SetResourceReference(TextBlock.ForegroundProperty, "SettingsInk");
        return head;
    }

    /// <summary>A "More options" toggle: the returned panel stays folded until it is opened.</summary>
    StackPanel VizMore(Panel parent)
    {
        var body = new StackPanel { Visibility = Visibility.Collapsed };
        var label = new TextBlock { Text = Loc.T("VisualizerMoreOptions"), VerticalAlignment = VerticalAlignment.Center };
        var chevron = new TextBlock
        {
            Text = "\uE70D",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 10,
            Margin = new Thickness(8, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(label);
        content.Children.Add(chevron);
        var toggle = new Button
        {
            Content = content,
            Tag = false,
            Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(10, 5, 10, 6),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)FindResource("SettingsAction"),
        };
        toggle.Click += (_, __) =>
        {
            var open = body.Visibility != Visibility.Visible;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            toggle.Tag = open;
            label.Text = Loc.T(open ? "VisualizerLessOptions" : "VisualizerMoreOptions");
            chevron.Text = open ? "\uE70E" : "\uE70D";
            if (open) body.BringIntoView();
        };
        _vizMoreToggles.Add(toggle);
        parent.Children.Add(toggle);
        parent.Children.Add(body);
        return body;
    }

    void VizSlider(Panel parent, string key, double min, double max, Func<double> get, Action<double> set,
        Func<double, string> format, string? tipKey = null)
    {
        var field = new NumberField(Loc.T(key), min, max, format);
        if (tipKey is not null) field.ToolTip = Loc.T(tipKey);
        field.Changed += v => { if (!_loadingVisualizerMenu) set(v); };
        _visualizerLoaders.Add(() => field.Value = get());
        parent.Children.Add(field);
    }

    /// <summary>Puts a number bar in the place of a slider of the window and of the name above it. The slider stays behind it and does the work.</summary>
    static void NumberInPlaceOf(Slider slider, string key, Func<double, string> format)
    {
        if (slider.Parent is not Panel panel) return;
        var at = panel.Children.IndexOf(slider);
        if (at > 0 && panel.Children[at - 1] is TextBlock label) label.Visibility = Visibility.Collapsed;
        var field = new NumberField(Loc.T(key), slider.Minimum, slider.Maximum, format) { Value = slider.Value, Margin = new Thickness(0, 10, 0, 0) };
        field.Changed += v => slider.Value = v;
        slider.ValueChanged += (_, e) => field.Value = e.NewValue;
        slider.Visibility = Visibility.Collapsed;
        panel.Children.Insert(at, field);
    }

    void VizSwitch(Panel parent, string key, Func<bool> get, Action<bool> set, string? tipKey = null)
    {
        var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        var label = new TextBlock { Text = Loc.T(key), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 58, 0) };
        if (tipKey is not null) label.ToolTip = Loc.T(tipKey);
        var check = new CheckBox { HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)FindResource("SettingsSwitch") };
        check.Checked += (_, __) => { if (!_loadingVisualizerMenu) set(true); };
        check.Unchecked += (_, __) => { if (!_loadingVisualizerMenu) set(false); };
        _visualizerLoaders.Add(() => check.IsChecked = get());
        row.Children.Add(label);
        row.Children.Add(check);
        parent.Children.Add(row);
    }

    static int _segmentGroup;

    void VizSegments<T>(Panel parent, string? labelKey, (T Value, object Content)[] options, int columns,
        Func<T> get, Action<T> set, string? tipKey = null)
    {
        if (labelKey is not null) parent.Children.Add(VizLabel(labelKey, tipKey));
        var group = "VizSeg" + (++_segmentGroup);
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = columns };
        var buttons = new List<(RadioButton Button, T Value)>();
        foreach (var (value, content) in options)
        {
            var button = new RadioButton
            {
                Content = content,
                GroupName = group,
                // Several in a row: the words need the room more than the sides do.
                Padding = columns > 2 ? new Thickness(3, 5, 3, 6) : new Thickness(8, 5, 8, 6),
                Style = (Style)FindResource("SettingsSegment"),
            };
            button.Checked += (_, __) =>
            {
                if (_loadingVisualizerMenu) return;
                if (EqualityComparer<T>.Default.Equals(get(), value)) return;
                set(value);
            };
            grid.Children.Add(button);
            buttons.Add((button, value));
        }
        var bar = new Border { Style = (Style)FindResource("SettingsSegmentBar"), Margin = new Thickness(0, 6, 0, 0), Child = grid };
        parent.Children.Add(bar);
        _visualizerLoaders.Add(() =>
        {
            var current = get();
            foreach (var (button, value) in buttons)
                button.IsChecked = EqualityComparer<T>.Default.Equals(current, value);
        });
    }

    static (VisualizerTextAlign, object)[] LyricsAlignOptions() => new (VisualizerTextAlign, object)[]
    {
        (VisualizerTextAlign.Left, Loc.T("VisualizerAlignLeft")),
        (VisualizerTextAlign.Center, Loc.T("VisualizerAlignCenter")),
        (VisualizerTextAlign.Right, Loc.T("VisualizerAlignRight")),
        (VisualizerTextAlign.Justify, Loc.T("VisualizerAlignJustify")),
    };

    static (VisualizerTextAlign, object)[] AlignOptions() => new (VisualizerTextAlign, object)[]
    {
        (VisualizerTextAlign.Left, Loc.T("VisualizerAlignLeft")),
        (VisualizerTextAlign.Center, Loc.T("VisualizerAlignCenter")),
        (VisualizerTextAlign.Right, Loc.T("VisualizerAlignRight")),
    };

    static (VisualizerTextCase, object)[] CaseOptions() => new (VisualizerTextCase, object)[]
    {
        (VisualizerTextCase.Normal, "Aa"),
        (VisualizerTextCase.Upper, "AA"),
        (VisualizerTextCase.Lower, "aa"),
    };

    static TextBlock WeightSample(FontWeight weight) => new() { Text = "Aa", FontWeight = weight };

    void MarkSelected(Button button, bool selected, double thickness = 3)
    {
        button.BorderThickness = new Thickness(selected ? thickness : 1);
        if (selected) button.SetResourceReference(BorderBrushProperty, "SettingsInk");
        // White on a white panel still has an edge.
        else if (!App.IsDirector) button.SetResourceReference(BorderBrushProperty, "SettingsThumbStroke");
        else button.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
    }

    /// <summary>
    /// A row of color chips: an optional "automatic" chip (value ""), the presets and a
    /// "+" chip that opens the color picker below the row.
    /// </summary>
    WrapPanel VizColorRow(WrapPanel row, Panel pickerHost, string? autoKey, string? autoTipKey,
        Func<string> get, Action<string> set)
    {
        var chips = new List<(Button Chip, string Hex)>();
        if (autoKey is not null)
        {
            var auto = new Button
            {
                Content = Loc.T(autoKey),
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 6),
                FontSize = 12,
                Style = (Style)FindResource("SettingsAction"),
            };
            if (autoTipKey is not null) auto.ToolTip = Loc.T(autoTipKey);
            auto.Click += (_, __) =>
            {
                if (_loadingVisualizerMenu) return;
                CloseColorPicker();
                set("");
                RefreshVisualizerLoaders();
            };
            row.Children.Add(auto);
            chips.Add((auto, ""));
        }
        foreach (var hex in VisualizerColorPresets)
        {
            var chip = new Button
            {
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 6, 6),
                Background = new SolidColorBrush(ParseColor(hex)),
                ToolTip = hex,
                Style = (Style)FindResource("SettingsAction"),
            };
            chip.Click += (_, __) =>
            {
                if (_loadingVisualizerMenu) return;
                CloseColorPicker();
                set(hex);
                RefreshVisualizerLoaders();
            };
            row.Children.Add(chip);
            chips.Add((chip, hex));
        }

        string CustomValue()
        {
            var value = get();
            return value.Length == 0 || VisualizerColorPresets.Contains(value, StringComparer.OrdinalIgnoreCase) ? "" : value;
        }

        var custom = CreateCustomColorChip(CustomValue);
        custom.Click += (_, __) =>
        {
            var current = get();
            ToggleColorPicker(pickerHost, current.Length > 0 ? ParseColor(current) : Colors.White, hex =>
            {
                set(hex);
                RefreshVisualizerLoaders();
            });
        };
        row.Children.Add(custom);

        _visualizerLoaders.Add(() =>
        {
            var current = get();
            foreach (var (chip, hex) in chips)
                MarkSelected(chip, string.Equals(hex, current, StringComparison.OrdinalIgnoreCase));
            PaintCustomChip(custom, CustomValue());
        });
        return row;
    }

    Button CreateCustomColorChip(Func<string> customValue)
    {
        var chip = new Button
        {
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 6, 6),
            Content = "+",
            FontSize = 15,
            ToolTip = Loc.T("VisualizerCustomColor"),
            Style = (Style)FindResource("SettingsAction"),
        };
        PaintCustomChip(chip, customValue());
        return chip;
    }

    void PaintCustomChip(Button chip, string hex)
    {
        if (hex.Length > 0)
        {
            var color = ParseColor(hex);
            chip.Background = new SolidColorBrush(color);
            chip.Foreground = new SolidColorBrush(Luminance(color) > 0.55 ? Colors.Black : Colors.White);
            chip.Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11 };
            MarkSelected(chip, true);
        }
        else
        {
            chip.ClearValue(BackgroundProperty);
            chip.ClearValue(ForegroundProperty);
            chip.Content = "+";
            MarkSelected(chip, false);
        }
    }

    // ------------------------------------------------------------------
    // Color picker (one instance, moved under whichever row asked for it)

    void ToggleColorPicker(Panel host, Color initial, Action<string> apply)
    {
        if (_colorPicker is not null && ReferenceEquals(_colorPickerHost, host) && _colorPicker.Parent is not null)
        {
            CloseColorPicker();
            return;
        }
        if (_colorPicker is null)
        {
            _colorPicker = new ColorWheelPicker();
            _colorPicker.ColorChanged += color =>
            {
                _pendingPickedColor = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                // Dragging over the wheel fires very often: apply at most ~30 times a second.
                _colorApplyTimer ??= CreateColorApplyTimer();
                if (!_colorApplyTimer.IsEnabled) _colorApplyTimer.Start();
            };
        }
        CloseColorPicker();
        _colorPickerHost = host;
        _colorPickerApply = apply;
        _colorPicker.SetColor(initial);
        host.Children.Add(_colorPicker);
        _colorPicker.BringIntoView();
    }

    DispatcherTimer CreateColorApplyTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, __) =>
        {
            timer.Stop();
            var hex = _pendingPickedColor;
            _pendingPickedColor = null;
            if (hex is not null) _colorPickerApply?.Invoke(hex);
        };
        return timer;
    }

    void CloseColorPicker()
    {
        if (_colorPicker?.Parent is Panel parent) parent.Children.Remove(_colorPicker);
        _colorPickerHost = null;
    }

    // ------------------------------------------------------------------
    // Fonts: any installed font, or a font file of the user's own

    void SetVisualizerFont(string family, string fontFile)
    {
        Visualizer.LyricsFont = family;
        Visualizer.LyricsFontFile = fontFile;
        ApplyVisualizerCreditsStyle();
        ApplyTextStyle(force: true);
        RepaintVisualizerInk();
        LayoutVisualizer();
        PersistVisualizer();
        LoadVisualizerStyleOptions();
    }

    void ToggleFontBrowser()
    {
        var open = VisualizerFontBrowser.Visibility != Visibility.Visible;
        VisualizerFontBrowser.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        _installedFonts ??= Fonts.SystemFontFamilies
            .Select(FontDisplayName)
            .Where(name => name.Length > 0 && !name.StartsWith('@'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        FilterFontList();
        VisualizerFontSearch.Focus();
    }

    static string FontDisplayName(FontFamily family)
    {
        var names = family.FamilyNames;
        if (names.TryGetValue(XmlLanguage.GetLanguage("en-us"), out var english)) return english;
        foreach (var name in names.Values) return name;
        return family.Source;
    }

    void FilterFontList()
    {
        if (_installedFonts is null) return;
        var query = VisualizerFontSearch.Text.Trim();
        _loadingFontList = true;
        VisualizerFontList.ItemsSource = query.Length == 0
            ? _installedFonts
            : _installedFonts.Where(name => name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        VisualizerFontList.SelectedItem = Visualizer.LyricsFontFile.Length == 0 ? Visualizer.LyricsFont : null;
        _loadingFontList = false;
    }

    async Task PickVisualizerFontFileAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = VisualizerMediaStore.FontFileFilter,
            Title = Loc.T("VisualizerFontFile"),
        };
        if (dialog.ShowDialog(this) != true) return;
        await ImportVisualizerFontAsync(dialog.FileName);
        Activate();
    }

    /// <summary>Reads a .ttf/.otf, stores it with the visualizer media and uses it for the lyrics.</summary>
    internal async Task<bool> ImportVisualizerFontAsync(string path)
    {
        try
        {
            VisualizerFontFileButton.IsEnabled = false;
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > VisualizerMediaStore.MaxFontBytes)
                throw new InvalidDataException(Loc.T("VisualizerFontTooBig"));
            string stored;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                stored = await VisualizerMediaStore.StoreFontAsync(stream, Path.GetExtension(path));
            var storedPath = VisualizerMediaStore.ResolveFont(stored)
                ?? throw new IOException("The font could not be stored.");
            var family = Fonts.GetFontFamilies(new Uri(storedPath)).Select(FontDisplayName).FirstOrDefault(n => n.Length > 0);
            family = VisualizerMediaStore.SanitizeFontName(family);
            if (family.Length == 0) throw new InvalidDataException(Loc.T("VisualizerFontInvalid"));
            Log.Write($"visualizer font: '{family}' from {Path.GetFileName(path)}");
            SetVisualizerFont(family, stored);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("visualizer font import: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            VisualizerFontFileButton.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------------
    // Reset and undo

    void ResetVisualizerSection(VisualizerMenuKind section)
    {
        var d = new DesignVisualizer();
        var v = Visualizer;
        switch (section)
        {
            case VisualizerMenuKind.Background:
                v.BackgroundFit = d.BackgroundFit;
                v.BackgroundZoom = d.BackgroundZoom;
                v.BackgroundFocusX = d.BackgroundFocusX;
                v.BackgroundFocusY = d.BackgroundFocusY;
                v.BackgroundBlur = d.BackgroundBlur;
                v.BackgroundVignette = d.BackgroundVignette;
                v.BackgroundSpeed = d.BackgroundSpeed;
                v.BackgroundBlurredBars = d.BackgroundBlurredBars;
                v.BackgroundDim = d.BackgroundDim;
                v.BackgroundColor2 = d.BackgroundColor2;
                v.BackgroundGradientAngle = d.BackgroundGradientAngle;
                v.BackgroundGrain = d.BackgroundGrain;
                v.BackgroundReactSource = d.BackgroundReactSource;
                v.BackgroundReactZoom = d.BackgroundReactZoom;
                v.BackgroundReactSpeed = d.BackgroundReactSpeed;
                v.BackgroundReactFlash = d.BackgroundReactFlash;
                v.BackgroundReactShake = d.BackgroundReactShake;
                v.BackgroundReactSmooth = d.BackgroundReactSmooth;
                VisualizerLayer.Background = VisualizerBackgroundBrush();
                ApplyVisualizerGrain();
                break;
            case VisualizerMenuKind.Lyrics:
                v.LyricsX = d.LyricsX;
                v.LyricsY = d.LyricsY;
                v.LyricsWidthPercent = d.LyricsWidthPercent;
                v.LyricsHeightPercent = d.LyricsHeightPercent;
                v.LyricsScale = d.LyricsScale;
                v.LyricsFont = d.LyricsFont;
                v.LyricsFontFile = d.LyricsFontFile;
                v.LyricsWeight = d.LyricsWeight;
                v.LyricsAlign = d.LyricsAlign;
                v.LyricsCase = d.LyricsCase;
                v.LyricsLineHeight = d.LyricsLineHeight;
                v.LyricsSpacing = d.LyricsSpacing;
                v.LyricsInactiveOpacity = d.LyricsInactiveOpacity;
                v.LyricsHighlightColor = d.LyricsHighlightColor;
                v.LyricsShadow = d.LyricsShadow;
                v.VerseTransition = d.VerseTransition;
                v.LyricsColorMode = d.LyricsColorMode;
                v.LyricsColor = d.LyricsColor;
                v.LyricsBackdrop = d.LyricsBackdrop;
                v.VeilOpacity = d.VeilOpacity;
                v.VeilWidth = d.VeilWidth;
                v.VeilHeight = d.VeilHeight;
                v.VeilSoftness = d.VeilSoftness;
                v.VeilColor = d.VeilColor;
                v.LyricsDistanceFade = d.LyricsDistanceFade;
                v.LyricsInactiveScale = d.LyricsInactiveScale;
                v.LyricsDistanceBlur = d.LyricsDistanceBlur;
                v.LyricsDimUnsung = d.LyricsDimUnsung;
                v.LyricsPageMode = d.LyricsPageMode;
                v.LyricsPageLines = d.LyricsPageLines;
                v.LyricsReveal = d.LyricsReveal;
                v.LyricsNoGlide = d.LyricsNoGlide;
                v.LyricsHighlightStyle = d.LyricsHighlightStyle;
                v.LyricsMarkerColor = d.LyricsMarkerColor;
                v.LyricsMarkerPadding = d.LyricsMarkerPadding;
                v.LyricsMarkerRadius = d.LyricsMarkerRadius;
                v.LyricsBleed = d.LyricsBleed;
                v.LyricsMirrorX = d.LyricsMirrorX;
                v.LyricsMirrorY = d.LyricsMirrorY;
                v.LyricsCondense = d.LyricsCondense;
                v.LyricsRotation = d.LyricsRotation;
                v.LyricsSkew = d.LyricsSkew;
                v.LyricsBlur = d.LyricsBlur;
                break;
            case VisualizerMenuKind.Credits:
                v.ShowCredits = d.ShowCredits;
                v.CreditsSize = d.CreditsSize;
                v.CreditsAnimation = d.CreditsAnimation;
                v.CreditsX = d.CreditsX;
                v.CreditsY = d.CreditsY;
                v.CreditsAlign = d.CreditsAlign;
                v.CreditsFormat = d.CreditsFormat;
                v.CreditsColor = d.CreditsColor;
                v.CreditsSpeed = d.CreditsSpeed;
                v.CreditsCase = d.CreditsCase;
                break;
            default:
                return;
        }
        ReapplyWholeVisualizer();
    }

    /// <summary>Re-applies every visualizer setting (after undo, reset or a library pick).</summary>
    void ReapplyWholeVisualizer()
    {
        CloseColorPicker();
        _visualizerCreditsText = "";
        _creditsPlainLength = 0;
        _creditLetters.Clear();
        OnVisualizerEdited(reloadBackground: true);
        ApplyTextStyle(force: true);
        ApplyVisualizerSpeed();
        LayoutVisualizer();
        LoadVisualizerMenu();
        BuilderRefresh(structure: true);
    }

    static DesignVisualizer CloneVisualizer(DesignVisualizer source)
    {
        var copy = new DesignVisualizer();
        copy.CopyFrom(source);
        return copy;
    }

    static string VisualizerJson(DesignVisualizer v) => JsonSerializer.Serialize(v);

    /// <summary>
    /// Called after every change: keeps the state from before it, so it can be undone.
    /// Changes less than a moment apart (a slider drag) count as one step.
    /// </summary>
    void RecordVisualizerUndo()
    {
        if (_visualizerUndoing || !_visualizerActive) return;
        var current = Visualizer;
        var json = VisualizerJson(current);
        if (_visualizerLastState is null)
        {
            _visualizerLastState = CloneVisualizer(current);
            _visualizerLastFile = OpenDesign;
            _visualizerLastJson = json;
            return;
        }
        if (json == _visualizerLastJson)
        {
            _visualizerLastFile = OpenDesign;
            return;
        }
        var now = DateTime.UtcNow;
        // Another design is always a step of its own.
        if (_visualizerUndo.Count == 0 || _visualizerLastFile != OpenDesign || (now - _visualizerLastChange).TotalMilliseconds > 700)
        {
            _visualizerUndo.Add((_visualizerLastState, _visualizerLastFile ?? OpenDesign));
            if (_visualizerUndo.Count > 60) _visualizerUndo.RemoveAt(0);
        }
        _visualizerRedo.Clear();
        _visualizerLastChange = now;
        _visualizerLastState = CloneVisualizer(current);
        _visualizerLastFile = OpenDesign;
        _visualizerLastJson = json;
        UpdateUndoButtons();
    }

    readonly List<(DesignVisualizer Design, DesignFile File)> _visualizerRedo = new();

    void UpdateUndoButtons()
    {
        VisualizerUndoButton.IsEnabled = _visualizerUndo.Count > 0;
        DirectorRedoButton.IsEnabled = _visualizerRedo.Count > 0;
        if (_simpleUndo is not null) _simpleUndo.IsEnabled = _visualizerUndo.Count > 0;
        if (_simpleRedo is not null) _simpleRedo.IsEnabled = _visualizerRedo.Count > 0;
        if (_directorOpen) UpdateDirectorSong();
    }

    void StartVisualizerUndo()
    {
        if (_visualizerLastState is not null) return;
        _visualizerLastState = CloneVisualizer(Visualizer);
        _visualizerLastFile = OpenDesign;
        _visualizerLastJson = VisualizerJson(Visualizer);
        UpdateUndoButtons();
    }

    internal void UndoVisualizer() => StepVisualizer(_visualizerUndo, _visualizerRedo);

    internal void RedoVisualizer() => StepVisualizer(_visualizerRedo, _visualizerUndo);

    /// <summary>Goes to the last state of one list and leaves the present one at the end of the other.</summary>
    void StepVisualizer(List<(DesignVisualizer Design, DesignFile File)> from, List<(DesignVisualizer Design, DesignFile File)> to)
    {
        if (from.Count == 0) return;
        var previous = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((CloneVisualizer(Visualizer), OpenDesign));
        _visualizerUndoing = true;
        try
        {
            Visualizer.CopyFrom(previous.Design);
            Visualizer.Enabled = true;
            // What is on the screen is that design again, so it is saved as that one.
            _openDesign = previous.File;
            SetActiveDesignId(previous.File.Id);
            _visualizerLastState = CloneVisualizer(Visualizer);
            _visualizerLastFile = OpenDesign;
            _visualizerLastJson = VisualizerJson(Visualizer);
            ReapplyWholeVisualizer();
        }
        finally
        {
            _visualizerUndoing = false;
        }
        // The next change starts a step of its own, however soon it comes.
        _visualizerLastChange = default;
        App.PersistActiveDesign();
        UpdateUndoButtons();
    }

    // ------------------------------------------------------------------
    // QA hooks (snapshot mode)

    internal void DebugEditVisualizer(Action<DesignVisualizer> edit)
    {
        edit(Visualizer);
        ReapplyWholeVisualizer();
    }

    internal void DebugExpandVisualizerOptions()
    {
        foreach (var toggle in _vizMoreToggles)
            if (toggle.Tag is false)
                toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    internal void DebugScrollVisualizerMenu(double offset)
    {
        foreach (var scroll in new[] { DirectorLibraryScroll, DirectorInspectorScroll })
        {
            scroll.UpdateLayout();
            scroll.ScrollToVerticalOffset(offset);
            scroll.UpdateLayout();
        }
    }

    internal double DebugVisualizerMenuExtent() => Math.Max(DirectorLibraryScroll.ExtentHeight, DirectorInspectorScroll.ExtentHeight);

    internal Task<bool> DebugImportFontAsync(string path) => ImportVisualizerFontAsync(path);
}
