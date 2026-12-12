using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Visualizer mode: a separate full-screen look with only three parts (the
// user's own background, the song credits and the lyrics), edited in place.
public partial class FullscreenWindow
{
    enum VisualizerMenuKind { None, Background, Lyrics, Credits, Library }

    static readonly string[] VisualizerSwatchColors =
    {
        "#101018", "#000000", "#1B1F3B", "#2A0E3A", "#0E3A34", "#3A1410", "#F2EEE6", "#5B6CFF",
    };

    // Decoded GIF frames are kept under this budget; bigger GIFs are scaled down.
    const long GifMemoryBudget = 96L * 1024 * 1024;
    const int GifMaxSide = 1280;
    const int GifMaxFrames = 500;

    bool _visualizerActive;
    bool _visualizerEditing;
    bool _visualizerWired;
    bool _loadingVisualizerMenu;
    string _visualizerLoadedKey = "";
    string _visualizerCreditsText = "";
    readonly List<SolidColorBrush> _creditLetters = new();
    int _creditsPlainLength;
    int _creditsGeneration;
    DispatcherTimer? _creditsLoopTimer;
    readonly Random _creditsRandom = new();
    VisualizerMenuKind _visualizerMenu = VisualizerMenuKind.None;
    CancellationTokenSource? _visualizerLoadCts;
    bool _visualizerVideoReady;
    bool _visualizerVideoPlaying;
    List<(BitmapSource Frame, TimeSpan Delay)>? _gifFrames;
    int _gifIndex;
    DispatcherTimer? _gifTimer;
    bool _lyricsDragging;
    bool _lyricsDragMoved;
    Point _lyricsDragStart;
    double _lyricsDragX;
    double _lyricsDragY;

    DesignVisualizer Visualizer => App.Designs.Active.Visualizer;

    double VisualizerLyricsScale() => _visualizerActive ? LyricsStudioLimits.Scale.Clamp(Visualizer.LyricsScale) : 1;

    string VisualizerLyricsFont() => _visualizerActive ? Visualizer.LyricsFont : "";

    void WireVisualizer()
    {
        if (_visualizerWired) return;
        _visualizerWired = true;

        // The menu grows when a file row appears: keep it on screen and clear of the edit bar.
        VisualizerMenu.SizeChanged += (_, e) =>
        {
            if (!e.HeightChanged || VisualizerMenu.Visibility != Visibility.Visible) return;
            var left = Canvas.GetLeft(VisualizerMenu);
            var top = Canvas.GetTop(VisualizerMenu);
            if (double.IsNaN(left) || double.IsNaN(top)) return;
            PlaceVisualizerMenu(left, top, VisualizerMenu.ActualWidth, VisualizerMenu.ActualHeight,
                VisualizerCanvas.ActualWidth, VisualizerCanvas.ActualHeight);
        };

        EditVisualizerButton.Click += (_, __) => ToggleVisualizerEditing();
        SettingsEditVisualizerButton.Click += (_, __) =>
        {
            CloseSettingsPanel();
            if (!Visualizer.Enabled) SetVisualizerEnabled(true);
            BeginVisualizerEditing();
        };
        VisualizerDoneButton.Click += (_, __) => EndVisualizerEditing();
        VisualizerBackgroundButton.Click += (_, __) =>
            OpenVisualizerMenu(VisualizerMenuKind.Background, VisualizerEditBar);
        VisualizerMenuClose.Click += (_, __) => CloseVisualizerMenu();
        WireVisualizerStyleOptions();
        WireVisualizerLibrary();
        WireVisualizerContrastOptions();
        BuildVisualizerOptions();
        VisualizerPickFileButton.Click += async (_, __) => await PickVisualizerBackgroundAsync();
        VisualizerRemoveFileButton.Click += (_, __) =>
        {
            Visualizer.BackgroundFile = "";
            Visualizer.BackgroundKind = VisualizerBackgroundKind.Color;
            OnVisualizerEdited(reloadBackground: true);
            LoadVisualizerMenu();
        };
        VisualizerDimSlider.ValueChanged += (_, e) =>
        {
            if (_loadingVisualizerMenu) return;
            Visualizer.BackgroundDim = Math.Round(e.NewValue) / 100.0;
            VisualizerDim.Opacity = Visualizer.BackgroundDim;
            PersistVisualizer();
        };
        VisualizerLyricsSizeSlider.ValueChanged += (_, e) =>
        {
            if (_loadingVisualizerMenu) return;
            Visualizer.LyricsScale = Math.Round(e.NewValue) / 100.0;
            ApplyTextStyle(force: false);
            PersistVisualizer();
        };

        VisualizerCenterLyricsButton.Click += (_, __) =>
        {
            Visualizer.LyricsX = 0.5;
            Visualizer.LyricsY = 0.55;
            LayoutVisualizer();
            PersistVisualizer();
            PositionVisualizerMenu(VisualizerLyricsBox);
        };
        VisualizerShowCreditsCheck.Checked += (_, __) => SetCreditsVisible(true);
        VisualizerShowCreditsCheck.Unchecked += (_, __) => SetCreditsVisible(false);
        VisualizerCreditsSizeSlider.ValueChanged += (_, e) =>
        {
            if (_loadingVisualizerMenu) return;
            Visualizer.CreditsSize = Math.Round(e.NewValue);
            ApplyVisualizerCreditsStyle();
            PersistVisualizer();
        };

        VisualizerCreditsAnimFade.Checked += (_, __) => SetCreditsAnimation(VisualizerCreditsAnimation.Fade);
        VisualizerCreditsAnimLetters.Checked += (_, __) => SetCreditsAnimation(VisualizerCreditsAnimation.Letters);
        VisualizerCreditsAnimLoop.Checked += (_, __) => SetCreditsAnimation(VisualizerCreditsAnimation.LettersLoop);

        VisualizerCoverButton.Click += (_, __) =>
        {
            Visualizer.BackgroundFile = "";
            Visualizer.BackgroundKind = VisualizerBackgroundKind.Cover;
            OnVisualizerEdited(reloadBackground: true);
            LoadVisualizerMenu();
        };
        foreach (var hex in VisualizerSwatchColors)
        {
            var color = ParseColor(hex);
            var swatch = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(color),
                Tag = hex,
                ToolTip = hex,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Style = (Style)FindResource("SettingsAction"),
            };
            swatch.Click += (_, __) =>
            {
                Visualizer.BackgroundColor = hex;
                Visualizer.BackgroundFile = "";
                Visualizer.BackgroundKind = VisualizerBackgroundKind.Color;
                OnVisualizerEdited(reloadBackground: true);
                LoadVisualizerMenu();
            };
            VisualizerSwatches.Children.Add(swatch);
        }

        VisualizerLyricsHandle.MouseLeftButtonDown += LyricsHandle_MouseDown;
        VisualizerLyricsHandle.MouseMove += LyricsHandle_MouseMove;
        VisualizerLyricsHandle.MouseLeftButtonUp += LyricsHandle_MouseUp;
        VisualizerLyricsHandle.LostMouseCapture += (_, __) => _lyricsDragging = false;
        VisualizerCreditsHandle.MouseLeftButtonDown += CreditsHandle_MouseDown;
        VisualizerCreditsHandle.MouseMove += CreditsHandle_MouseMove;
        VisualizerCreditsHandle.MouseLeftButtonUp += CreditsHandle_MouseUp;
        VisualizerCreditsHandle.LostMouseCapture += (_, __) => _creditsDragging = false;
        VisualizerCreditsBox.SizeChanged += (_, __) => PlaceVisualizerCredits();
        VisualizerBackgroundHit.MouseLeftButtonDown += BackgroundHit_MouseDown;
        VisualizerBackgroundHit.MouseMove += BackgroundHit_MouseMove;
        VisualizerBackgroundHit.MouseLeftButtonUp += BackgroundHit_MouseUp;
        VisualizerBackgroundHit.LostMouseCapture += (_, __) => _backgroundDragging = false;
        VisualizerBackgroundHit.MouseWheel += BackgroundHit_MouseWheel;
        VisualizerLayer.SizeChanged += (_, __) => LayoutVisualizer();
        AllowDrop = true;
        DragOver += VisualizerDragOver;
        Drop += VisualizerDrop;
    }

    // ------------------------------------------------------------------
    // Mode on / off

    /// <summary>Applies the visualizer part of the active design (called with every design change).</summary>
    void ApplyVisualizerMode(bool changed)
    {
        WireVisualizer();
        var v = Visualizer;
        var active = _visualizerActive;
        EditVisualizerButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        if (!active)
        {
            if (_visualizerEditing) EndVisualizerEditing(persist: false);
            VisualizerLayer.Visibility = Visibility.Collapsed;
            StopCreditsLoop();
            StopVisualizerContrast();
            VisualizerLyricsSlot.Effect = null;
            SyncScene();
            _creditsGeneration++;
            _visualizerCreditsText = "";
            UnloadVisualizerBackground();
            if (changed)
            {
                (_centeredTheme ? LightLayout : DarkLayout).Visibility = Visibility.Visible;
                (_centeredTheme ? LightLayout : DarkLayout).Opacity = 1;
                if (_isOpen && _settings.Settings.AnimatedCoversEnabled) ApplyAnimatedCoverSetting();
            }
            return;
        }

        VisualizerLayer.Visibility = Visibility.Visible;
        // The regular layouts are fully covered: collapsing them keeps WPF
        // from drawing (and the animated cover from decoding) what nobody sees.
        DarkLayout.Visibility = Visibility.Collapsed;
        LightLayout.Visibility = Visibility.Collapsed;
        if (changed) StopAnimated();
        VisualizerDim.Opacity = Math.Clamp(v.BackgroundDim, 0, 0.85);
        LoadVisualizerBackground();
        ApplyVisualizerCreditsStyle();
        UpdateVisualizerCredits(animate: false);
        SyncScene();
        LayoutVisualizer();
        ApplyVisualizerBackdrop();
        StartVisualizerContrast();
        SyncVisualizerPlayback();
    }

    void SetVisualizerEnabled(bool on)
    {
        if (Visualizer.Enabled == on) return;
        Visualizer.Enabled = on;
        PersistVisualizer();
        OnDesignChanged();
    }

    void PersistVisualizer()
    {
        RecordVisualizerUndo();
        if (App.SnapshotMode) return;
        App.MainWindowRef?.PersistActiveDesign();
    }

    /// <summary>Re-applies what an in-place edit changed.</summary>
    void OnVisualizerEdited(bool reloadBackground)
    {
        // A new background can change the ink (dark text on light colors), so
        // the whole design is re-applied; the background itself only reloads if it changed.
        if (reloadBackground) OnDesignChanged();
        PersistVisualizer();
    }



    // ------------------------------------------------------------------
    // Layout of the three parts

    void LayoutVisualizer()
    {
        if (!_visualizerActive) return;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        var v = Visualizer;

        // The text follows the window size: re-check it (no-op unless the scale changed).
        ApplyTextStyle(force: false);
        ApplyVisualizerCreditsStyle();

        var boxW = Math.Round(w * LyricsStudioLimits.WidthPercent.Clamp(v.LyricsWidthPercent) / 100.0);
        var boxH = Math.Round(Math.Clamp(h * LyricsStudioLimits.HeightPercent.Clamp(v.LyricsHeightPercent) / 100.0, Math.Min(160, h), h * 1.5));
        if (Math.Abs(VisualizerLyricsBox.Width - boxW) > 0.5) VisualizerLyricsBox.Width = boxW;
        if (Math.Abs(VisualizerLyricsBox.Height - boxH) > 0.5) VisualizerLyricsBox.Height = boxH;
        PlaceLyricsBox(w, h, boxW, boxH);
        // Keep the words (and their backdrop) off the very edge of the box, which can touch the window.
        var inset = v.LyricsBleed ? 0 : Math.Round(Math.Clamp(_baseFontSize * 0.8, 8, 64));
        if (Math.Abs(VisualizerLyricsSlot.Margin.Left - inset) > 0.5)
            VisualizerLyricsSlot.Margin = new Thickness(inset, 0, inset, 0);

        ApplyVisualizerLyricsTransform();
        PlaceVisualizerCredits();
        LayoutVisualizerBackground();
        LayoutScene();
        // A narrow window has no room for the hint in the edit bar.
        VisualizerEditHint.Visibility = w < 1180 + (BuilderDockOpen ? DockWidth + 44 : 0) ? Visibility.Collapsed : Visibility.Visible;
        if (VisualizerMenu.Visibility == Visibility.Visible)
            VisualizerMenu.MaxHeight = Math.Max(220, VisualizerMenuBottomLimit(h) - 76);
        UpdateVisualizerVeil(animate: false);
        if (!_keepingMenuClear)
        {
            _keepingMenuClear = true;
            try { KeepVisualizerMenuClearOfDock(); } finally { _keepingMenuClear = false; }
        }
    }

    // The transform last applied to the lyrics block, so a relayout with nothing changed touches nothing.
    (double ScaleX, double ScaleY, double Rotation, double Skew, double Blur) _lyricsFx = (1, 1, 0, 0, 0);
    readonly BlurEffect _lyricsFxBlur = new() { RenderingBias = RenderingBias.Performance };

    /// <summary>
    /// Mirror, condensed letters, rotation, slant and blur of the whole lyrics block. Mirror and condensing are a
    /// layout transform (the lines wrap at the narrower width); rotation and slant only turn the drawing. With every
    /// value at its default nothing is set, so the block costs exactly what it did before.
    /// </summary>
    void ApplyVisualizerLyricsTransform()
    {
        var v = Visualizer;
        var condense = LyricsStudioLimits.Condense.Clamp(v.LyricsCondense);
        var fx = (ScaleX: (v.LyricsMirrorX ? -1 : 1) * condense, ScaleY: v.LyricsMirrorY ? -1.0 : 1.0,
            Rotation: LyricsStudioLimits.Rotation.Clamp(v.LyricsRotation), Skew: LyricsStudioLimits.Skew.Clamp(v.LyricsSkew),
            Blur: Math.Round(LyricsStudioLimits.Blur.Clamp(v.LyricsBlur) * VisualizerViewportScale() * 4) / 4);
        if (fx == _lyricsFx) return;
        _lyricsFx = fx;
        VisualizerLyricsFx.LayoutTransform = fx.ScaleX == 1 && fx.ScaleY == 1 ? Transform.Identity : new ScaleTransform(fx.ScaleX, fx.ScaleY);
        if (fx.Rotation == 0 && fx.Skew == 0)
        {
            VisualizerLyricsFx.RenderTransform = Transform.Identity;
        }
        else
        {
            var group = new TransformGroup();
            group.Children.Add(new SkewTransform(-fx.Skew, 0));
            group.Children.Add(new RotateTransform(fx.Rotation));
            VisualizerLyricsFx.RenderTransform = group;
        }
        if (fx.Blur > 0)
        {
            _lyricsFxBlur.Radius = fx.Blur;
            VisualizerLyricsFx.Effect = _lyricsFxBlur;
        }
        else
        {
            VisualizerLyricsFx.Effect = null;
        }
    }

    /// <summary>Puts the credits at their saved spot (left, center or right anchored) and keeps them on screen.</summary>
    void PlaceVisualizerCredits()
    {
        if (!_visualizerActive) return;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        var v = Visualizer;
        var margin = Math.Round(16 * VisualizerViewportScale());
        VisualizerCredits.MaxWidth = Math.Max(160, w - 2 * margin);
        var bw = VisualizerCreditsBox.ActualWidth;
        var bh = VisualizerCreditsBox.ActualHeight;
        var anchor = Math.Clamp(v.CreditsX, 0, 1) * w;
        var left = v.CreditsAlign switch
        {
            VisualizerTextAlign.Center => anchor - bw / 2,
            VisualizerTextAlign.Right => anchor - bw,
            _ => anchor,
        };
        left = Math.Clamp(left, margin, Math.Max(margin, w - bw - margin));
        var top = Math.Clamp(Math.Clamp(v.CreditsY, 0, 1) * h, margin, Math.Max(margin, h - bh - margin));
        Canvas.SetLeft(VisualizerCreditsBox, Math.Round(left));
        Canvas.SetTop(VisualizerCreditsBox, Math.Round(top));
    }

    void PlaceLyricsBox(double w, double h, double boxW, double boxH)
    {
        var v = Visualizer;
        double left, top;
        if (v.LyricsBleed)
        {
            // The box may run past the window: the words are cut by the edge, like a poster.
            left = LyricsStudioLimits.X.Clamp(v.LyricsX) * w - boxW / 2;
            top = LyricsStudioLimits.Y.Clamp(v.LyricsY) * h - boxH / 2;
        }
        else
        {
            left = Math.Clamp(v.LyricsX * w - boxW / 2, Math.Min(0, w - boxW), Math.Max(0, w - boxW));
            top = Math.Clamp(v.LyricsY * h - boxH / 2, Math.Min(0, h - boxH), Math.Max(0, h - boxH));
        }
        Canvas.SetLeft(VisualizerLyricsBox, Math.Round(left));
        Canvas.SetTop(VisualizerLyricsBox, Math.Round(top));
    }

    void UpdateVisualizerImageSize() => LayoutVisualizerBackground();

    // ------------------------------------------------------------------
    // Credits: "Song - Artist - Album" in the top-left corner

    void UpdateVisualizerCredits(bool animate = true)
    {
        if (!_visualizerActive) return;
        var track = App.SnapshotMode
            ? _lyrics.Track ?? _media.LastSnapshot?.Track
            : _media.LastSnapshot?.Track ?? _lyrics.Track;
        var title = track?.Title?.Trim() ?? "";
        var artist = track?.Artist?.Trim() ?? "";
        var album = track?.Album?.Trim() ?? "";
        var text = title.Length + artist.Length + album.Length == 0
            ? Loc.T("NoPlayback")
            : RenderCreditsFormat(Visualizer.CreditsFormat, title, artist, album);
        if (text.Length == 0) text = title.Length > 0 ? title : artist;
        text = CaseText(text, Visualizer.CreditsCase);
        if (text == _visualizerCreditsText && _creditLetters.Count + _creditsPlainLength > 0) return;
        _visualizerCreditsText = text;
        ShowVisualizerCredits(text, animate);
    }

    void ApplyVisualizerCreditsStyle()
    {
        var v = Visualizer;
        VisualizerCredits.FontSize = Math.Round(Math.Clamp(v.CreditsSize, 12, 48) * VisualizerViewportScale(), 1);
        VisualizerCredits.FontFamily = VisualizerFontFamily() ?? new FontFamily("Segoe UI Variable Display, Segoe UI");
        VisualizerCredits.TextAlignment = v.CreditsAlign switch
        {
            VisualizerTextAlign.Center => TextAlignment.Center,
            VisualizerTextAlign.Right => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
        var creditsInk = VisualizerCreditsInk();
        var darkInk = Luminance(creditsInk) < 0.5;
        VisualizerCredits.Foreground = new SolidColorBrush(creditsInk);
        ApplyCreditLetterInk(creditsInk);
        if (VisualizerCredits.Effect is System.Windows.Media.Effects.DropShadowEffect shadow)
        {
            // The shadow takes the opposite tone of the text, so it always adds contrast.
            shadow.Color = darkInk ? Colors.White : Colors.Black;
            shadow.Opacity = darkInk ? 0.6 : 0.55;
        }
        // Hidden credits stay reachable while editing, faded, so they can be turned back on.
        VisualizerCreditsBox.Visibility = v.ShowCredits || _visualizerEditing ? Visibility.Visible : Visibility.Collapsed;
        VisualizerCreditsBox.Opacity = v.ShowCredits ? 1 : 0.35;
    }

    void SetCreditsVisible(bool on)
    {
        if (_loadingVisualizerMenu) return;
        Visualizer.ShowCredits = on;
        ApplyVisualizerCreditsStyle();
        PersistVisualizer();
    }

    // ------------------------------------------------------------------
    // Background: solid color, image, GIF or looped video

    /// <summary>The color behind everything: flat, or a two-color gradient at the design's angle.</summary>
    Brush VisualizerBackgroundBrush()
    {
        var v = Visualizer;
        var c1 = ParseColor(v.BackgroundColor);
        if (!VisualizerMediaStore.IsHexColor(v.BackgroundColor2)) return new SolidColorBrush(c1);
        var radians = LyricsStudioLimits.GradientAngle.Clamp(v.BackgroundGradientAngle) * Math.PI / 180;
        var dx = Math.Cos(radians) / 2;
        var dy = Math.Sin(radians) / 2;
        return new LinearGradientBrush(c1, ParseColor(v.BackgroundColor2), new Point(0.5 - dx, 0.5 - dy), new Point(0.5 + dx, 0.5 + dy));
    }

    static ImageBrush? _grainBrush;

    /// <summary>
    /// A still film grain over the background: one 256x256 noise tile made once and repeated, so it costs nothing per
    /// frame. Hidden (and never made) while the design has no grain.
    /// </summary>
    void ApplyVisualizerGrain()
    {
        var amount = LyricsStudioLimits.Grain.Clamp(Visualizer.BackgroundGrain);
        if (amount <= 0)
        {
            VisualizerGrain.Visibility = Visibility.Collapsed;
            return;
        }
        if (_grainBrush is null)
        {
            const int size = 256;
            var pixels = new byte[size * size * 4];
            var random = new Random(7);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                // Half the grains lighten, half darken; premultiplied BGRA.
                var light = random.Next(2) == 0;
                var alpha = (byte)random.Next(0, 110);
                var value = light ? alpha : (byte)0;
                pixels[i] = value;
                pixels[i + 1] = value;
                pixels[i + 2] = value;
                pixels[i + 3] = alpha;
            }
            var tile = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
            tile.Freeze();
            _grainBrush = new ImageBrush(tile)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, size, size),
                ViewportUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None,
            };
            _grainBrush.Freeze();
        }
        VisualizerGrain.Background = _grainBrush;
        VisualizerGrain.Opacity = amount;
        VisualizerGrain.Visibility = Visibility.Visible;
    }

    void LoadVisualizerBackground()
    {
        var v = Visualizer;
        VisualizerLayer.Background = VisualizerBackgroundBrush();
        ApplyVisualizerGrain();
        // The animated cover: the song's own cover, no file to load.
        var coverOn = v.BackgroundKind == VisualizerBackgroundKind.Cover;
        EnsureCoverFlows();
        VisualizerCoverFlow.Visibility = coverOn ? Visibility.Visible : Visibility.Collapsed;
        if (coverOn)
        {
            if (_visualizerLoadedKey == "Cover") return;
            UnloadVisualizerBackground();
            _visualizerLoadedKey = "Cover";
            return;
        }
        var path = v.BackgroundKind is VisualizerBackgroundKind.Color
            ? null
            : VisualizerMediaStore.Resolve(v.BackgroundFile);
        var kind = path is null ? VisualizerBackgroundKind.Color : v.BackgroundKind;
        var key = kind + "|" + path;
        if (key == _visualizerLoadedKey) return;

        UnloadVisualizerBackground();
        _visualizerLoadedKey = key;
        if (path is null) return;

        var cts = new CancellationTokenSource();
        _visualizerLoadCts = cts;
        switch (kind)
        {
            case VisualizerBackgroundKind.Image:
                _ = LoadVisualizerImageAsync(path, cts.Token);
                break;
            case VisualizerBackgroundKind.Gif:
                _ = LoadVisualizerGifAsync(path, cts.Token);
                break;
            case VisualizerBackgroundKind.Video:
                Log.Write("visualizer: loading video " + Path.GetFileName(path));
                _visualizerVideoReady = false;
                VisualizerVideo.Opacity = 0;
                StartVisualizerVideo(path);
                break;
        }
    }

    void UnloadVisualizerBackground()
    {
        _visualizerLoadedKey = "";
        var cts = _visualizerLoadCts;
        _visualizerLoadCts = null;
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
        _gifTimer?.Stop();
        _gifFrames = null;
        _gifIndex = 0;
        VisualizerImage.BeginAnimation(OpacityProperty, null);
        VisualizerImage.Source = null;
        VisualizerBars.Source = null;
        VisualizerBarsHost.Visibility = Visibility.Collapsed;
        _visualizerVideoReady = false;
        _visualizerVideoPlaying = false;
        try
        {
            VisualizerVideo.BeginAnimation(OpacityProperty, null);
            StopVisualizerVideo();
        }
        catch
        {
        }
    }

    int VisualizerDecodeWidth()
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var screen = SystemParameters.PrimaryScreenWidth * dpi;
        var window = ActualWidth * dpi;
        return (int)Math.Clamp(Math.Max(screen, window), 1280, 3840);
    }

    async Task LoadVisualizerImageAsync(string path, CancellationToken ct)
    {
        var maxWidth = VisualizerDecodeWidth();
        try
        {
            var bitmap = await Task.Run(() => DecodeVisualizerImage(path, maxWidth), ct);
            if (ct.IsCancellationRequested) return;
            ShowVisualizerFrame(bitmap, fade: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Write("visualizer image: " + ex.Message);
        }
    }

    static BitmapSource DecodeVisualizerImage(string path, int maxWidth)
    {
        var uri = new Uri(path);
        var probe = BitmapDecoder.Create(uri, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.None);
        var natural = probe.Frames[0].PixelWidth;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bmp.UriSource = uri;
        // Only shrinks: a 6000px photo is decoded at screen size, a small one as is.
        if (natural > maxWidth) bmp.DecodePixelWidth = maxWidth;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    void ShowVisualizerFrame(BitmapSource frame, bool fade)
    {
        VisualizerImage.Source = frame;
        VisualizerBars.Source = TinyCopy(frame);
        UpdateVisualizerImageSize();
        InvalidateVisualizerContrast();
        if (!fade || App.Designs.Active.ReduceMotion)
        {
            VisualizerImage.BeginAnimation(OpacityProperty, null);
            VisualizerImage.Opacity = 1;
            return;
        }
        VisualizerImage.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
    }

    async Task LoadVisualizerGifAsync(string path, CancellationToken ct)
    {
        try
        {
            var frames = await Task.Run(() => DecodeGif(path, ct), ct);
            if (ct.IsCancellationRequested || frames.Count == 0) return;
            Log.Write($"visualizer gif: {frames.Count} frames {frames[0].Frame.PixelWidth}x{frames[0].Frame.PixelHeight}");
            _gifFrames = frames;
            _gifIndex = 0;
            ShowVisualizerFrame(frames[0].Frame, fade: true);
            if (frames.Count > 1)
            {
                _gifTimer ??= CreateGifTimer();
                _gifTimer.Interval = GifDelay(frames[0].Delay);
            }
            SyncVisualizerPlayback();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Write("visualizer gif: " + ex.Message);
        }
    }

    DispatcherTimer CreateGifTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render);
        timer.Tick += (_, __) =>
        {
            var frames = _gifFrames;
            if (frames is null || frames.Count < 2)
            {
                timer.Stop();
                return;
            }
            _gifIndex = (_gifIndex + 1) % frames.Count;
            VisualizerImage.Source = frames[_gifIndex].Frame;
            timer.Interval = GifDelay(frames[_gifIndex].Delay);
        };
        return timer;
    }

    /// <summary>
    /// Decodes a GIF into ready-to-show frames, compositing partial frames and
    /// honoring their disposal. Frames are scaled down so the whole animation
    /// fits in <see cref="GifMemoryBudget"/>: playback then only swaps bitmaps.
    /// </summary>
    internal static List<(BitmapSource Frame, TimeSpan Delay)> DecodeGif(string path, CancellationToken ct)
    {
        var result = new List<(BitmapSource, TimeSpan)>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0) return result;

        var fullW = decoder.Frames[0].PixelWidth;
        var fullH = decoder.Frames[0].PixelHeight;
        if (decoder.Metadata is BitmapMetadata screen)
        {
            if (TryMeta(screen, "/logscrdesc/Width", out var sw) && sw > 0) fullW = sw;
            if (TryMeta(screen, "/logscrdesc/Height", out var sh) && sh > 0) fullH = sh;
        }
        fullW = Math.Clamp(fullW, 1, 8192);
        fullH = Math.Clamp(fullH, 1, 8192);

        var count = Math.Min(decoder.Frames.Count, GifMaxFrames);
        var scale = Math.Min(1.0, GifMaxSide / (double)Math.Max(fullW, fullH));
        var perFrame = (double)fullW * fullH * 4;
        scale = Math.Min(scale, Math.Sqrt(GifMemoryBudget / (perFrame * count)));
        var outW = Math.Max(1, (int)Math.Round(fullW * scale));
        var outH = Math.Max(1, (int)Math.Round(fullH * scale));

        var canvas = new byte[fullW * fullH * 4];
        byte[]? restore = null;
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var frame = decoder.Frames[i];
            var left = 0;
            var top = 0;
            var delayCs = 10;
            var disposal = 0;
            if (frame.Metadata is BitmapMetadata meta)
            {
                if (TryMeta(meta, "/imgdesc/Left", out var l)) left = l;
                if (TryMeta(meta, "/imgdesc/Top", out var t)) top = t;
                if (TryMeta(meta, "/grctlext/Delay", out var d)) delayCs = d;
                if (TryMeta(meta, "/grctlext/Disposal", out var dp)) disposal = dp;
            }
            // Browsers treat very short delays as 100 ms; so do we.
            if (delayCs < 2) delayCs = 10;
            if (disposal == 3) restore = (byte[])canvas.Clone();

            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var fw = converted.PixelWidth;
            var fh = converted.PixelHeight;
            var pixels = new byte[fw * fh * 4];
            converted.CopyPixels(pixels, fw * 4, 0);
            for (var y = 0; y < fh; y++)
            {
                var cy = top + y;
                if (cy < 0 || cy >= fullH) continue;
                for (var x = 0; x < fw; x++)
                {
                    var cx = left + x;
                    if (cx < 0 || cx >= fullW) continue;
                    var src = (y * fw + x) * 4;
                    if (pixels[src + 3] == 0) continue;
                    var dst = (cy * fullW + cx) * 4;
                    canvas[dst] = pixels[src];
                    canvas[dst + 1] = pixels[src + 1];
                    canvas[dst + 2] = pixels[src + 2];
                    canvas[dst + 3] = pixels[src + 3];
                }
            }

            BitmapSource composed = BitmapSource.Create(fullW, fullH, 96, 96, PixelFormats.Bgra32, null, canvas, fullW * 4);
            if (outW != fullW || outH != fullH)
            {
                var scaled = new TransformedBitmap(composed,
                    new ScaleTransform(outW / (double)fullW, outH / (double)fullH));
                var sw = scaled.PixelWidth;
                var sh = scaled.PixelHeight;
                var scaledPixels = new byte[sw * sh * 4];
                scaled.CopyPixels(scaledPixels, sw * 4, 0);
                composed = BitmapSource.Create(sw, sh, 96, 96, PixelFormats.Bgra32, null, scaledPixels, sw * 4);
            }
            composed.Freeze();
            result.Add((composed, TimeSpan.FromMilliseconds(delayCs * 10)));

            if (disposal == 2)
            {
                for (var y = Math.Max(0, top); y < Math.Min(fullH, top + fh); y++)
                    Array.Clear(canvas, (y * fullW + Math.Max(0, left)) * 4,
                        Math.Max(0, Math.Min(fullW, left + fw) - Math.Max(0, left)) * 4);
            }
            else if (disposal == 3 && restore is not null)
            {
                canvas = restore;
                restore = null;
            }
        }
        return result;
    }

    static bool TryMeta(BitmapMetadata meta, string query, out int value)
    {
        value = 0;
        try
        {
            if (!meta.ContainsQuery(query)) return false;
            switch (meta.GetQuery(query))
            {
                case ushort u: value = u; return true;
                case byte b: value = b; return true;
                case short s: value = s; return true;
                case int n: value = n; return true;
                case uint un: value = (int)Math.Min(un, int.MaxValue); return true;
                default: return false;
            }
        }
        catch
        {
            return false;
        }
    }

    void VisualizerVideo_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (!_visualizerActive)
        {
            VideoPauseAll();
            return;
        }
        VideoOpenedFirst();
        Log.Write($"visualizer: video opened {VisualizerVideo.NaturalVideoWidth}x{VisualizerVideo.NaturalVideoHeight}");
        _visualizerVideoReady = true;
        ApplyVisualizerSpeed();
        LayoutVisualizerBackground();
        InvalidateVisualizerContrast();
        VisualizerVideo.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        SyncVisualizerPlayback();
    }

    bool _keepingMenuClear;
    void VisualizerVideo_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        Log.Write("visualizer video: " + e.ErrorException.Message);
        _visualizerVideoReady = false;
        _visualizerVideoPlaying = false;
        VisualizerVideo.Opacity = 0;
        App.MainWindowRef?.ShowNotice(Loc.T("VisualizerVideoFailed"));
    }

    bool ShouldRunVisualizer() =>
        _visualizerActive && _isOpen && IsVisible && WindowState != WindowState.Minimized;

    /// <summary>Pauses the background while the window is minimized or hidden; resumes it after.</summary>
    void SyncVisualizerPlayback()
    {
        var run = ShouldRunVisualizer();
        if (_gifTimer is not null)
        {
            var animated = run && _gifFrames is { Count: > 1 };
            if (animated && !_gifTimer.IsEnabled) _gifTimer.Start();
            else if (!animated && _gifTimer.IsEnabled) _gifTimer.Stop();
        }

        if (!VideoLoaded) return;
        if (run && !_visualizerVideoPlaying)
        {
            VideoResumeAll();
            _visualizerVideoPlaying = true;
            Log.Write("visualizer video: playing");
        }
        else if (!run && _visualizerVideoPlaying)
        {
            VideoPauseAll();
            _visualizerVideoPlaying = false;
            Log.Write("visualizer video: paused");
        }
    }

    async Task PickVisualizerBackgroundAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = VisualizerMediaStore.OpenFileFilter,
            Title = Loc.T("VisualizerPickFile"),
        };
        if (dialog.ShowDialog(this) != true) return;
        await SetVisualizerBackgroundFileAsync(dialog.FileName);
    }

    /// <summary>Copies a picture, GIF or video into the media folder and makes it the background.</summary>
    internal async Task SetVisualizerBackgroundFileAsync(string path)
    {
        try
        {
            VisualizerPickFileButton.IsEnabled = false;
            var name = await VisualizerMediaStore.ImportFileAsync(path);
            Visualizer.BackgroundFile = name;
            Visualizer.BackgroundKind = VisualizerMediaStore.KindForFile(name) ?? VisualizerBackgroundKind.Color;
            // A new picture starts centered, without the previous one's framing.
            Visualizer.BackgroundZoom = 1;
            Visualizer.BackgroundFocusX = 0.5;
            Visualizer.BackgroundFocusY = 0.5;
            OnVisualizerEdited(reloadBackground: true);
        }
        catch (Exception ex)
        {
            Log.Write("visualizer pick: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            VisualizerPickFileButton.IsEnabled = true;
            LoadVisualizerMenu();
            Activate();
        }
    }

    // ------------------------------------------------------------------
    // In-place editing

    void ToggleVisualizerEditing()
    {
        if (_visualizerEditing) EndVisualizerEditing();
        else BeginVisualizerEditing();
    }

    void BeginVisualizerEditing()
    {
        if (!_visualizerActive || _visualizerEditing) return;
        _visualizerEditing = true;
        StartVisualizerUndo();
        LyricsHost.IsHitTestVisible = false;
        VisualizerLyricsHandle.Visibility = Visibility.Visible;
        VisualizerCreditsHandle.Visibility = Visibility.Visible;
        VisualizerBackgroundHit.IsHitTestVisible = true;
        VisualizerEditBar.Visibility = Visibility.Visible;
        HintText.Visibility = Visibility.Collapsed;
        SetSceneEditing(true);
        // Started from the quick settings: the dock waits until they close.
        _dockSuspendedBySettings = _settingsPanelOpen && !_dockHiddenByUser;
        _dockSuspendedByMenu = false;
        ShowBuilderDock(!_dockHiddenByUser && !_settingsPanelOpen);
        ApplyChromeTheme();
        ApplyVisualizerCreditsStyle();
        VisualizerEditBar.Opacity = 0;
        VisualizerEditBar.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        WakeChrome();
        if (!_settings.Settings.DesignTutorialDone && !App.SnapshotMode && !TourActive)
            Dispatcher.BeginInvoke(new Action(StartDesignTour), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    void EndVisualizerEditing(bool persist = true)
    {
        if (!_visualizerEditing) return;
        _visualizerEditing = false;
        _lyricsDragging = false;
        CloseVisualizerMenu();
        LyricsHost.IsHitTestVisible = true;
        VisualizerLyricsHandle.Visibility = Visibility.Collapsed;
        VisualizerCreditsHandle.Visibility = Visibility.Collapsed;
        VisualizerBackgroundHit.IsHitTestVisible = false;
        VisualizerEditBar.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Visible;
        SetSceneEditing(false);
        SelectLayer(null);
        _dockSuspendedBySettings = false;
        _dockSuspendedByMenu = false;
        ShowBuilderDock(false);
        ApplyChromeTheme();
        ApplyVisualizerCreditsStyle();
        if (persist) PersistVisualizer();
        // The loop waits while editing; start a fresh round from here.
        StartCreditsLoopIfNeeded();
        WakeChrome();
    }

    void OpenVisualizerMenu(VisualizerMenuKind kind, FrameworkElement? anchor, Point? at = null)
    {
        if (!_visualizerEditing) return;
        // One main surface at a time: the quick settings give way to the menu.
        if (_settingsPanelOpen) CloseSettingsPanel();
        // Beside the dock when there is room, instead of it when there is not.
        if (_dockOpen && VisualizerCanvas.ActualWidth - DockFootprint - 16 < VisualizerMenu.Width + 16)
        {
            _dockSuspendedByMenu = true;
            ShowBuilderDock(false);
        }
        _visualizerMenu = kind;
        VisualizerMenuTitle.Text = kind switch
        {
            VisualizerMenuKind.Background => Loc.T("VisualizerBackground"),
            VisualizerMenuKind.Lyrics => Loc.T("VisualizerLyrics"),
            VisualizerMenuKind.Library => Loc.T("VisualizerLibrary"),
            _ => Loc.T("VisualizerCredits"),
        };
        VisualizerMenuIcon.Text = kind switch
        {
            VisualizerMenuKind.Background => "\uE91B",
            VisualizerMenuKind.Lyrics => "\uE8D2",
            VisualizerMenuKind.Library => "\uE8F1",
            _ => "\uE8EC",
        };
        VisualizerBackgroundPanel.Visibility = kind == VisualizerMenuKind.Background ? Visibility.Visible : Visibility.Collapsed;
        VisualizerLyricsPanel.Visibility = kind == VisualizerMenuKind.Lyrics ? Visibility.Visible : Visibility.Collapsed;
        VisualizerCreditsPanel.Visibility = kind == VisualizerMenuKind.Credits ? Visibility.Visible : Visibility.Collapsed;
        VisualizerLibraryPanel.Visibility = kind == VisualizerMenuKind.Library ? Visibility.Visible : Visibility.Collapsed;
        if (kind == VisualizerMenuKind.Library) _ = RefreshVisualizerLibraryAsync();
        CloseColorPicker();
        if (kind != VisualizerMenuKind.Lyrics) VisualizerFontBrowser.Visibility = Visibility.Collapsed;
        LoadVisualizerMenu();
        VisualizerMenu.Visibility = Visibility.Visible;
        VisualizerMenu.MaxHeight = Math.Max(220, VisualizerMenuBottomLimit(VisualizerCanvas.ActualHeight) - 76);
        VisualizerMenuScroll.ScrollToTop();
        if (at is { } point) PositionVisualizerMenu(point);
        else PositionVisualizerMenu(anchor);
        VisualizerMenu.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    void CloseVisualizerMenu()
    {
        _visualizerMenu = VisualizerMenuKind.None;
        VisualizerMenu.Visibility = Visibility.Collapsed;
        if (_dockSuspendedByMenu)
        {
            _dockSuspendedByMenu = false;
            if (_visualizerEditing && !_dockHiddenByUser) ShowBuilderDock(true);
        }
    }

    void LoadVisualizerMenu()
    {
        _loadingVisualizerMenu = true;
        var v = Visualizer;
        VisualizerDimSlider.Value = Math.Round(Math.Clamp(v.BackgroundDim, 0, 0.85) * 100);
        VisualizerLyricsSizeSlider.Value = Math.Round(LyricsStudioLimits.Scale.Clamp(v.LyricsScale) * 100);

        VisualizerShowCreditsCheck.IsChecked = v.ShowCredits;
        VisualizerCreditsSizeSlider.Value = Math.Clamp(v.CreditsSize, 12, 48);
        VisualizerCreditsAnimFade.IsChecked = v.CreditsAnimation == VisualizerCreditsAnimation.Fade;
        VisualizerCreditsAnimLetters.IsChecked = v.CreditsAnimation == VisualizerCreditsAnimation.Letters;
        VisualizerCreditsAnimLoop.IsChecked = v.CreditsAnimation == VisualizerCreditsAnimation.LettersLoop;
        LoadVisualizerStyleOptions();
        LoadVisualizerContrastOptions();
        foreach (var load in _visualizerLoaders) load();
        var hasFile = v.BackgroundKind is not (VisualizerBackgroundKind.Color or VisualizerBackgroundKind.Cover) &&
                      VisualizerMediaStore.Resolve(v.BackgroundFile) is not null;
        var coverChosen = v.BackgroundKind == VisualizerBackgroundKind.Cover;
        VisualizerCoverButton.BorderThickness = new Thickness(coverChosen ? 2 : 0);
        VisualizerCoverButton.BorderBrush = coverChosen ? Brushes.White : Brushes.Transparent;
        VisualizerFileRow.Visibility = hasFile ? Visibility.Visible : Visibility.Collapsed;
        VisualizerBackgroundFitPanel.Visibility = hasFile ? Visibility.Visible : Visibility.Collapsed;
        VisualizerMenuReset.Visibility = _visualizerMenu == VisualizerMenuKind.Library ? Visibility.Collapsed : Visibility.Visible;
        VisualizerFileText.Text = hasFile
            ? v.BackgroundKind switch
            {
                VisualizerBackgroundKind.Video => Loc.T("VisualizerKindVideo"),
                VisualizerBackgroundKind.Gif => Loc.T("VisualizerKindGif"),
                _ => Loc.T("VisualizerKindImage"),
            }
            : "";
        foreach (var child in VisualizerSwatches.Children)
        {
            if (child is not Button swatch) continue;
            var selected = !hasFile && !coverChosen && string.Equals((string)swatch.Tag, v.BackgroundColor, StringComparison.OrdinalIgnoreCase);
            swatch.BorderThickness = new Thickness(selected ? 3 : 1);
            swatch.BorderBrush = new SolidColorBrush(selected
                ? Colors.White
                : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        }
        _loadingVisualizerMenu = false;
    }

    void PositionVisualizerMenu(FrameworkElement? anchor)
    {
        var w = VisualizerCanvas.ActualWidth;
        var h = VisualizerCanvas.ActualHeight;
        VisualizerMenu.Measure(new Size(VisualizerMenu.Width, double.PositiveInfinity));
        var mw = VisualizerMenu.Width;
        var mh = VisualizerMenu.DesiredSize.Height;
        if (anchor is null || !anchor.IsVisible || w < 1)
        {
            PositionVisualizerMenu(new Point(w / 2, h / 2));
            return;
        }

        var bounds = anchor.TransformToVisual(VisualizerCanvas)
            .TransformBounds(new Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight));
        double left, top;
        if (ReferenceEquals(anchor, VisualizerEditBar))
        {
            left = bounds.Left;
            top = bounds.Top - mh - 12;
        }
        else if (bounds.Right + 18 + mw <= VisualizerMenuRightLimit(w))
        {
            left = bounds.Right + 18;
            top = bounds.Top;
        }
        else if (bounds.Left - 18 - mw >= 16)
        {
            left = bounds.Left - 18 - mw;
            top = bounds.Top;
        }
        else if (bounds.Top - 18 - mh >= 76)
        {
            left = bounds.Left + (bounds.Width - mw) / 2;
            top = bounds.Top - 18 - mh;
        }
        else if (bounds.Bottom + 18 + mh <= VisualizerMenuBottomLimit(h))
        {
            left = bounds.Left + (bounds.Width - mw) / 2;
            top = bounds.Bottom + 18;
        }
        else
        {
            // No room around a wide box: float it inside the box's top-right corner.
            left = bounds.Right - mw - 16;
            top = bounds.Top + 16;
        }
        PlaceVisualizerMenu(left, top, mw, mh, w, h);
    }

    /// <summary>Furthest right the menu may reach: the window edge, or the dock's left side.</summary>
    double VisualizerMenuRightLimit(double w) => w - 16 - DockFootprint;

    /// <summary>Lowest point the menu may reach, keeping clear of the edit bar.</summary>
    double VisualizerMenuBottomLimit(double h)
    {
        if (!_visualizerEditing || !VisualizerEditBar.IsVisible) return h - 16;
        var bar = VisualizerEditBar.TransformToVisual(VisualizerCanvas)
            .TransformBounds(new Rect(0, 0, VisualizerEditBar.ActualWidth, VisualizerEditBar.ActualHeight));
        return bar.Top - 12;
    }

    void PositionVisualizerMenu(Point at)
    {
        VisualizerMenu.Measure(new Size(VisualizerMenu.Width, double.PositiveInfinity));
        var mw = VisualizerMenu.Width;
        var mh = VisualizerMenu.DesiredSize.Height;
        PlaceVisualizerMenu(at.X + 12, at.Y + 12, mw, mh, VisualizerCanvas.ActualWidth, VisualizerCanvas.ActualHeight);
    }

    void PlaceVisualizerMenu(double left, double top, double mw, double mh, double w, double h)
    {
        left = Math.Clamp(left, 16, Math.Max(16, VisualizerMenuRightLimit(w) - mw));
        // Leaves room for the window buttons at the top right.
        top = Math.Clamp(top, 76, Math.Max(76, VisualizerMenuBottomLimit(h) - mh));
        Canvas.SetLeft(VisualizerMenu, Math.Round(left));
        Canvas.SetTop(VisualizerMenu, Math.Round(top));
    }

    void LyricsHandle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_visualizerEditing) return;
        _lyricsDragging = true;
        _lyricsDragMoved = false;
        _lyricsDragStart = e.GetPosition(VisualizerLayer);
        _lyricsDragX = Visualizer.LyricsX;
        _lyricsDragY = Visualizer.LyricsY;
        VisualizerLyricsHandle.CaptureMouse();
        e.Handled = true;
    }

    void LyricsHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_lyricsDragging) return;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        var point = e.GetPosition(VisualizerLayer);
        var dx = point.X - _lyricsDragStart.X;
        var dy = point.Y - _lyricsDragStart.Y;
        if (!_lyricsDragMoved && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        if (!_lyricsDragMoved)
        {
            _lyricsDragMoved = true;
            CloseVisualizerMenu();
        }

        // Keeps the whole block on screen and snaps to the center lines.
        var boxW = VisualizerLyricsBox.ActualWidth;
        var boxH = VisualizerLyricsBox.ActualHeight;
        var minX = Visualizer.LyricsBleed ? LyricsStudioLimits.X.Min : Math.Min(0.5, boxW / 2 / w);
        var minY = Visualizer.LyricsBleed ? LyricsStudioLimits.Y.Min : Math.Min(0.5, boxH / 2 / h);
        var x = Math.Clamp(_lyricsDragX + dx / w, minX, 1 - minX);
        var y = Math.Clamp(_lyricsDragY + dy / h, minY, 1 - minY);
        if (Math.Abs(x - 0.5) * w < 10) x = 0.5;
        if (Math.Abs(y - 0.5) * h < 10) y = 0.5;
        Visualizer.LyricsX = x;
        Visualizer.LyricsY = y;
        PlaceLyricsBox(w, h, boxW, boxH);
    }

    void LyricsHandle_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_lyricsDragging) return;
        _lyricsDragging = false;
        VisualizerLyricsHandle.ReleaseMouseCapture();
        e.Handled = true;
        if (_lyricsDragMoved) PersistVisualizer();
        else OpenVisualizerMenu(VisualizerMenuKind.Lyrics, VisualizerLyricsBox);
    }

    // ------------------------------------------------------------------
    // Debug hooks for the snapshot run

    public void DebugSetVisualizer(bool enabled, string? backgroundFile, bool editing,
        string? menu = null)
    {
        var v = Visualizer;
        v.Enabled = enabled;
        if (backgroundFile is not null)
        {
            v.BackgroundFile = backgroundFile;
            v.BackgroundKind = VisualizerMediaStore.KindForFile(backgroundFile) ?? VisualizerBackgroundKind.Color;
        }
        OnDesignChanged();
        if (editing) BeginVisualizerEditing();
        else EndVisualizerEditing(persist: false);
        if (menu is not null && editing)
        {
            UpdateLayout();
            switch (menu)
            {
                case "background": OpenVisualizerMenu(VisualizerMenuKind.Background, VisualizerEditBar); break;
                case "lyrics": OpenVisualizerMenu(VisualizerMenuKind.Lyrics, VisualizerLyricsBox); break;
                case "credits": OpenVisualizerMenu(VisualizerMenuKind.Credits, VisualizerCreditsBox); break;
            case "library": OpenVisualizerMenu(VisualizerMenuKind.Library, VisualizerEditBar); break;
            }
        }
    }

    public void DebugMoveVisualizerLyrics(double x, double y)
    {
        Visualizer.LyricsX = x;
        Visualizer.LyricsY = y;
        LayoutVisualizer();
    }

    public string DebugVisualizer() =>
        $"active={_visualizerActive} editing={_visualizerEditing} key={_visualizerLoadedKey} " +
        $"gifFrames={_gifFrames?.Count ?? 0} gifRunning={_gifTimer?.IsEnabled == true} " +
        $"video={_visualizerVideoReady}/{_visualizerVideoPlaying} " +
        $"box={Canvas.GetLeft(VisualizerLyricsBox):F0},{Canvas.GetTop(VisualizerLyricsBox):F0} " +
        $"{VisualizerLyricsBox.ActualWidth:F0}x{VisualizerLyricsBox.ActualHeight:F0} " +
        $"host={(LyricsHost.Parent as FrameworkElement)?.Name} credits='{_visualizerCreditsText}'";
}
