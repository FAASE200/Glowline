using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Keeps the visualizer lyrics and credits readable on any background:
// automatic white/dark text measured from what is behind them, a manual
// color, and a soft veil + shadow behind the lyrics.
public partial class FullscreenWindow
{
    static readonly (VisualizerLyricsColorMode Mode, string Hex)[] VisualizerInkOptions =
    {
        (VisualizerLyricsColorMode.Auto, ""),
        (VisualizerLyricsColorMode.White, "#FFFFFF"),
        (VisualizerLyricsColorMode.Black, "#141418"),
        (VisualizerLyricsColorMode.Custom, "#FFD54F"),
        (VisualizerLyricsColorMode.Custom, "#7FDBFF"),
        (VisualizerLyricsColorMode.Custom, "#FF7AB6"),
        (VisualizerLyricsColorMode.Custom, "#A8FF9E"),
    };

    static readonly Color VisualizerDarkInk = Color.FromRgb(0x14, 0x14, 0x18);

    // Measured on a tiny copy of the background (64x36): cheap enough to repeat every second.
    const int ContrastSampleWidth = 64;
    const int ContrastSampleHeight = 36;
    // Hysteresis: switch to dark text above the first value, back to white below the second.
    const double ContrastToDark = 0.58;
    const double ContrastToLight = 0.46;

    bool _lyricsOnLight;
    bool _creditsOnLight;
    string _contrastKey = "";
    DispatcherTimer? _contrastTimer;
    DropShadowEffect? _lyricsShadow;
    DateTime _contrastSettleUntil;

    // ------------------------------------------------------------------
    // Ink

    /// <summary>Text color for the lyrics (and the chrome) in the visualizer.</summary>
    Color VisualizerInk() => ResolveInk(_lyricsOnLight);

    /// <summary>Text color for the credits, measured on their own corner of the background.</summary>
    Color VisualizerCreditsInk() => ResolveInk(_creditsOnLight);

    Color ResolveInk(bool measuredLight)
    {
        if (!_visualizerActive) return Colors.White;
        var v = Visualizer;
        return v.LyricsColorMode switch
        {
            VisualizerLyricsColorMode.White => Colors.White,
            VisualizerLyricsColorMode.Black => VisualizerDarkInk,
            VisualizerLyricsColorMode.Custom => VisualizerMediaStore.IsHexColor(v.LyricsColor) ? ParseColor(v.LyricsColor) : Colors.White,
            _ => BackgroundIsSolid()
                ? Luminance(ParseColor(v.BackgroundColor)) >= 0.55 ? VisualizerDarkInk : Colors.White
                : measuredLight ? VisualizerDarkInk : Colors.White,
        };
    }

    /// <summary>True when the lyrics ink is dark, so light surfaces suit the chrome.</summary>
    bool VisualizerIsLight() => _visualizerActive && Luminance(VisualizerInk()) < 0.5;

    bool BackgroundIsSolid()
    {
        var v = Visualizer;
        return v.BackgroundKind == VisualizerBackgroundKind.Color || VisualizerMediaStore.Resolve(v.BackgroundFile) is null;
    }

    // ------------------------------------------------------------------
    // Veil and shadow behind the lyrics

    void ApplyVisualizerBackdrop()
    {
        if (!_visualizerActive) return;
        var on = Visualizer.LyricsBackdrop;
        var ink = VisualizerInk();
        var darkInk = Luminance(ink) < 0.5;
        // The veil and shadow take the opposite tone of the text.
        var tone = darkInk ? Colors.White : Colors.Black;

        if (!on)
        {
            VisualizerLyricsVeil.Background = null;
            VisualizerLyricsSlot.Effect = null;
            _lyricsShadow = null;
            return;
        }

        var veil = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
        };
        var strength = darkInk ? 0.55 : 0.5;
        veil.GradientStops.Add(new GradientStop(WithAlpha(tone, (byte)(255 * strength)), 0));
        veil.GradientStops.Add(new GradientStop(WithAlpha(tone, (byte)(255 * strength * 0.75)), 0.45));
        veil.GradientStops.Add(new GradientStop(WithAlpha(tone, 0), 1));
        veil.Freeze();
        VisualizerLyricsVeil.Background = veil;

        _lyricsShadow ??= new DropShadowEffect
        {
            BlurRadius = 12,
            ShadowDepth = 0,
            RenderingBias = RenderingBias.Performance,
        };
        _lyricsShadow.Color = tone;
        _lyricsShadow.Opacity = darkInk ? 0.6 : 0.55;
        VisualizerLyricsSlot.Effect = _lyricsShadow;
    }

    // ------------------------------------------------------------------
    // Measuring the background

    void StartVisualizerContrast()
    {
        _contrastKey = "";
        MeasureVisualizerContrast(force: true);
        if (_contrastTimer is null)
        {
            _contrastTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _contrastTimer.Tick += (_, __) => MeasureVisualizerContrast(force: false);
        }
        if (!_contrastTimer.IsEnabled) _contrastTimer.Start();
    }

    void StopVisualizerContrast() => _contrastTimer?.Stop();

    /// <summary>A new picture is fading in: measure it once it has settled.</summary>
    void InvalidateVisualizerContrast()
    {
        _contrastKey = "";
        _contrastSettleUntil = DateTime.UtcNow.AddMilliseconds(650);
    }

    void MeasureVisualizerContrast(bool force)
    {
        if (!_visualizerActive || Visualizer.LyricsColorMode != VisualizerLyricsColorMode.Auto || BackgroundIsSolid())
            return;
        if (!force && (!ShouldRunVisualizer() || DateTime.UtcNow < _contrastSettleUntil)) return;

        var v = Visualizer;
        var animated = v.BackgroundKind is VisualizerBackgroundKind.Gif or VisualizerBackgroundKind.Video;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 2 || h < 2) return;

        // A still image only needs a new measure when something around it changed.
        var lyricsRect = ElementRect(VisualizerLyricsBox);
        var creditsRect = ElementRect(VisualizerCreditsBox);
        var key = $"{v.BackgroundKind}|{v.BackgroundFile}|{v.BackgroundDim:0.00}|{lyricsRect}|{creditsRect}|{w}x{h}";
        if (!force && !animated && key == _contrastKey) return;

        var pixels = SampleVisualizerBackground(w, h);
        if (pixels is null) return;
        _contrastKey = key;

        var dim = Math.Clamp(v.BackgroundDim, 0, 0.85);
        var lyricsLum = RegionLuminance(pixels, lyricsRect, w, h) * (1 - dim);
        var creditsLum = RegionLuminance(pixels, creditsRect, w, h) * (1 - dim);
        var lyricsLight = _lyricsOnLight ? lyricsLum > ContrastToLight : lyricsLum > ContrastToDark;
        var creditsLight = _creditsOnLight ? creditsLum > ContrastToLight : creditsLum > ContrastToDark;
        if (lyricsLight == _lyricsOnLight && creditsLight == _creditsOnLight) return;

        Log.Write($"visualizer contrast: lyrics {lyricsLum:0.00} -> {(lyricsLight ? "dark" : "white")} text, " +
                  $"credits {creditsLum:0.00} -> {(creditsLight ? "dark" : "white")} text");
        var lyricsChanged = lyricsLight != _lyricsOnLight;
        _lyricsOnLight = lyricsLight;
        _creditsOnLight = creditsLight;
        ApplyVisualizerInk(fade: !force && lyricsChanged);
    }

    /// <summary>Re-colors the lyrics, credits and chrome; with <paramref name="fade"/> the lyrics dip briefly.</summary>
    void ApplyVisualizerInk(bool fade)
    {
        if (!_visualizerActive) return;
        if (!fade || App.Designs.Active.ReduceMotion)
        {
            RepaintVisualizerInk();
            return;
        }
        var down = new DoubleAnimation(0.25, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
        };
        down.Completed += (_, __) =>
        {
            RepaintVisualizerInk();
            VisualizerLyricsSlot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            });
        };
        VisualizerLyricsSlot.BeginAnimation(OpacityProperty, down);
    }

    void RepaintVisualizerInk()
    {
        ApplyLyricsTheme(_centeredTheme);
        ApplyVisualizerCreditsStyle();
        ApplyVisualizerBackdrop();
        ApplyChromeTheme();
    }

    Rect ElementRect(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth < 1) return Rect.Empty;
        return element.TransformToVisual(VisualizerLayer)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    /// <summary>Renders the background (image, GIF frame or video frame) at 64x36; null when there is nothing to read.</summary>
    byte[]? SampleVisualizerBackground(double w, double h)
    {
        FrameworkElement source = Visualizer.BackgroundKind == VisualizerBackgroundKind.Video ? VisualizerVideo : VisualizerImage;
        if (!source.IsVisible || source.ActualWidth < 1) return null;
        try
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var rect = new Rect(0, 0, ContrastSampleWidth, ContrastSampleHeight);
                dc.DrawRectangle(new SolidColorBrush(ParseColor(Visualizer.BackgroundColor)), null, rect);
                // Viewbox in the element's own space: exactly the part of it that is on screen.
                var origin = source.TransformToVisual(VisualizerLayer).Inverse?.Transform(new Point(0, 0)) ?? new Point(0, 0);
                dc.DrawRectangle(new VisualBrush(source)
                {
                    Viewbox = new Rect(origin.X, origin.Y, w, h),
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Stretch = Stretch.Fill,
                }, null, rect);
            }
            var bitmap = new RenderTargetBitmap(ContrastSampleWidth, ContrastSampleHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[ContrastSampleWidth * ContrastSampleHeight * 4];
            bitmap.CopyPixels(pixels, ContrastSampleWidth * 4, 0);
            return pixels;
        }
        catch (Exception ex)
        {
            Log.Write("visualizer contrast sample: " + ex.Message);
            return null;
        }
    }

    /// <summary>Brightness (0..1) of a screen area, weighted toward its brightest parts.</summary>
    static double RegionLuminance(byte[] pixels, Rect region, double w, double h)
    {
        if (region.IsEmpty) return 0;
        var x0 = Math.Clamp((int)Math.Floor(region.Left / w * ContrastSampleWidth), 0, ContrastSampleWidth - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(region.Right / w * ContrastSampleWidth), x0 + 1, ContrastSampleWidth);
        var y0 = Math.Clamp((int)Math.Floor(region.Top / h * ContrastSampleHeight), 0, ContrastSampleHeight - 1);
        var y1 = Math.Clamp((int)Math.Ceiling(region.Bottom / h * ContrastSampleHeight), y0 + 1, ContrastSampleHeight);

        Span<int> histogram = stackalloc int[11];
        double sum = 0;
        var count = 0;
        for (var y = y0; y < y1; y++)
        for (var x = x0; x < x1; x++)
        {
            var i = (y * ContrastSampleWidth + x) * 4;
            var lum = (0.0722 * pixels[i] + 0.7152 * pixels[i + 1] + 0.2126 * pixels[i + 2]) / 255.0;
            sum += lum;
            histogram[(int)Math.Round(lum * 10)]++;
            count++;
        }
        if (count == 0) return 0;

        // 75th percentile: a large white patch behind the words matters even if the rest is dark.
        var target = count * 0.75;
        var seen = 0;
        var p75 = 1.0;
        for (var b = 0; b < histogram.Length; b++)
        {
            seen += histogram[b];
            if (seen >= target) { p75 = b / 10.0; break; }
        }
        return 0.6 * (sum / count) + 0.4 * p75;
    }

    // ------------------------------------------------------------------
    // Menu: text color choices and the backdrop switch

    void WireVisualizerContrastOptions()
    {
        foreach (var (mode, hex) in VisualizerInkOptions)
        {
            var chip = new Button
            {
                Height = 26,
                MinWidth = 26,
                Padding = new Thickness(mode == VisualizerLyricsColorMode.Auto ? 10 : 0, 0, mode == VisualizerLyricsColorMode.Auto ? 10 : 0, 0),
                Margin = new Thickness(0, 0, 6, 6),
                Tag = (mode, hex),
                FontSize = 12,
                Style = (Style)FindResource("SettingsAction"),
            };
            if (mode == VisualizerLyricsColorMode.Auto)
            {
                chip.Content = Loc.T("VisualizerTextAuto");
                chip.ToolTip = Loc.T("VisualizerTextAutoTip");
            }
            else
            {
                chip.Width = 26;
                chip.Background = new SolidColorBrush(ParseColor(hex));
                chip.ToolTip = mode switch
                {
                    VisualizerLyricsColorMode.White => Loc.T("VisualizerTextWhite"),
                    VisualizerLyricsColorMode.Black => Loc.T("VisualizerTextBlack"),
                    _ => hex,
                };
            }
            chip.Click += (_, __) =>
            {
                if (_loadingVisualizerMenu) return;
                Visualizer.LyricsColorMode = mode;
                if (mode == VisualizerLyricsColorMode.Custom) Visualizer.LyricsColor = hex;
                if (mode == VisualizerLyricsColorMode.Auto) MeasureVisualizerContrast(force: true);
                RepaintVisualizerInk();
                PersistVisualizer();
                LoadVisualizerContrastOptions();
            };
            VisualizerInkChoices.Children.Add(chip);
        }

        VisualizerBackdropCheck.Checked += (_, __) => SetVisualizerBackdrop(true);
        VisualizerBackdropCheck.Unchecked += (_, __) => SetVisualizerBackdrop(false);
    }

    void SetVisualizerBackdrop(bool on)
    {
        if (_loadingVisualizerMenu) return;
        Visualizer.LyricsBackdrop = on;
        ApplyVisualizerBackdrop();
        PersistVisualizer();
    }

    void LoadVisualizerContrastOptions()
    {
        var v = Visualizer;
        foreach (var child in VisualizerInkChoices.Children)
        {
            if (child is not Button chip || chip.Tag is not ValueTuple<VisualizerLyricsColorMode, string> tag) continue;
            var selected = tag.Item1 == v.LyricsColorMode &&
                           (tag.Item1 != VisualizerLyricsColorMode.Custom ||
                            string.Equals(tag.Item2, v.LyricsColor, StringComparison.OrdinalIgnoreCase));
            chip.BorderThickness = new Thickness(selected ? 3 : 1);
            chip.BorderBrush = selected
                ? (Brush)FindResource("SettingsInk")
                : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        }
        VisualizerBackdropCheck.IsChecked = v.LyricsBackdrop;
    }

    internal void DebugSetLyricsInk(VisualizerLyricsColorMode mode, bool backdrop)
    {
        Visualizer.LyricsColorMode = mode;
        Visualizer.LyricsBackdrop = backdrop;
        MeasureVisualizerContrast(force: true);
        RepaintVisualizerInk();
    }

    internal string DebugContrast() =>
        $"mode={Visualizer.LyricsColorMode} lyricsOnLight={_lyricsOnLight} creditsOnLight={_creditsOnLight} " +
        $"ink={VisualizerInk()} creditsInk={VisualizerCreditsInk()} backdrop={Visualizer.LyricsBackdrop}";
}
