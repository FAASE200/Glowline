using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Glowline Director: what can be added on the left, the design in the middle, and on the right everything
// there is and the settings of what is selected. When something has a loop the timeline shows at the bottom.
// The picture in the middle is the visualizer itself, made smaller.
public partial class FullscreenWindow
{
    enum DirectorTab { Designs, Add, Media, Background, Colors, Settings }

    const double DirectorTop = 88;
    const double DirectorTransport = 46;
    const double DirectorStatus = 26;

    static readonly FontFamily IconFontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    bool _directorOpen;
    DirectorTab _directorTab = DirectorTab.Designs;
    readonly Dictionary<DirectorTab, RadioButton> _directorTabs = new();
    // What the controls of the left panel and of the inspector do to show the present values.
    readonly List<Action> _libraryLoaders = new();
    readonly List<Action> _dockLoaders = new();
    bool _dockBuilding;
    SceneReaction? _openReaction;

    readonly ScaleTransform _directorScale = new(1, 1);
    readonly TranslateTransform _directorShift = new();

    internal bool DirectorOpen => _directorOpen;

    // ------------------------------------------------------------------ frame

    void WireDirector()
    {
        var group = new TransformGroup();
        group.Children.Add(_directorScale);
        group.Children.Add(_directorShift);
        VisualizerLayer.RenderTransform = group;

        foreach (var (tab, glyph, key) in new[]
        {
            (DirectorTab.Designs, "", "DirectorTabDesigns"),
            (DirectorTab.Add, "\uE710", "DirectorTabAdd"),
            (DirectorTab.Media, "\uE8B7", "DirectorTabMedia"),
            (DirectorTab.Background, "", "VisualizerBackground"),
            (DirectorTab.Colors, "\uE790", "DirectorTabColors"),
            (DirectorTab.Settings, "\uE713", "DirectorTabSettings"),
        })
        {
            var button = new RadioButton
            {
                Content = Loc.T(key),
                Tag = glyph,
                GroupName = "DirectorTabs",
                IsChecked = tab == _directorTab,
                Style = (Style)FindResource("DirectorTab"),
            };
            button.Checked += (_, __) => ShowDirectorTab(tab);
            _directorTabs[tab] = button;
            DirectorRail.Children.Add(button);
        }

        DirectorPrevButton.Click += async (_, __) =>
        {
            if (_lyrics.OnSample) _lyrics.PlaySample(_lyrics.IsPlaying, 0);
            else await _media.SkipPreviousAsync();
        };
        DirectorPlayButton.Click += async (_, __) =>
        {
            if (_lyrics.OnSample) _lyrics.PlaySample(!_lyrics.IsPlaying);
            else await _media.TogglePlayPauseAsync();
        };
        DirectorNextButton.Click += async (_, __) => await _media.SkipNextAsync();
        DirectorMotionButton.Click += (_, __) => ToggleLoops();
        DirectorNewButton.Click += (_, __) => _ = NewDesignAsync();
        DirectorOpenButton.Click += (_, __) => _ = PickGlowFilesAsync();
        DirectorSaveButton.Click += (_, __) => _ = SaveDesignAsync();
        DirectorPreviewButton.Click += (_, __) => EndVisualizerEditing();
        _elementList = DirectorElements;
        WireTimeline();
        WireDirectorTools();
    }

    /// <summary>Opens or closes the table: the picture shrinks into it, or grows back to the whole window.</summary>
    void ShowDirector(bool open)
    {
        if (_directorOpen == open) return;
        _directorOpen = open;
        if (open)
        {
            Director.Visibility = Visibility.Visible;
            ChromeLayer.Visibility = Visibility.Collapsed;
            UpdateDirectorSong();
            UpdateUndoButtons();
            ShowDirectorTab(_directorTab);
            RebuildDock();
            RebuildTimeline();
            MotionChanged();
        }
        else
        {
            ChromeLayer.Visibility = Visibility.Visible;
            CloseColorPicker();
            _dockLoaders.Clear();
            _libraryLoaders.Clear();
            DirectorInspectorBody.Children.Clear();
            DirectorDynamic.Children.Clear();
            // Back here everything is still again.
            (_keyAt, _loopHeld) = (null, true);
        }
        if (_pictureGuides is not null) _pictureGuides.Visibility = open && DirectorGuidesButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LayoutDirector(animate: true);
        ShowHints();
    }

    void UpdateDirectorSong()
    {
        var design = OpenDesign.Name.Length > 0 ? OpenDesign.Name : Loc.T("DirectorUntitled");
        if (DesignChanged) design += " *";
        var song = _lyrics.Track is { } t && !string.IsNullOrWhiteSpace(t.Title) ? $"{t.Title} – {t.Artist}" : "";
        DirectorSong.Text = song.Length == 0 ? design : $"{design}   ·   {song}";
    }

    /// <summary>Sizes the panels and fits the picture in the middle, at the same shape as the window.</summary>
    void LayoutDirector(bool animate = false)
    {
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        double scale = 1, x = 0, y = 0;
        if (_directorOpen)
        {
            var left = Math.Round(Math.Clamp(w * 0.2, 296, 380));
            var right = Math.Round(Math.Clamp(w * 0.2, 286, 372));
            var bottom = TimelineHeight(h);
            DirectorTimeline.Visibility = bottom > 0 ? Visibility.Visible : Visibility.Collapsed;
            DirectorLeftColumn.Width = new GridLength(left);
            DirectorRightColumn.Width = new GridLength(right);
            DirectorTimelineRow.Height = new GridLength(bottom);
            DirectorOutlinerRow.Height = new GridLength(Math.Round(Math.Clamp(h * 0.32, 140, 340)));
            var room = new Rect(left + 8, DirectorTop, Math.Max(40, w - left - right - 16), Math.Max(40, h - DirectorTop - DirectorTransport - DirectorStatus - bottom));
            _pictureRoom = room.Width;
            scale = Math.Min(room.Width / w, room.Height / h);
            x = Math.Round(room.X + (room.Width - w * scale) / 2);
            y = Math.Round(room.Y + (room.Height - h * scale) / 2);
            DirectorPreview.Width = Math.Round(w * scale) + 2;
            DirectorPreview.Height = Math.Round(h * scale) + 2;
            DirectorTimelineHint.Visibility = w < 1500 ? Visibility.Collapsed : Visibility.Visible;
            DirectorSong.Visibility = w < 1080 ? Visibility.Collapsed : Visibility.Visible;
            DirectorPart.Visibility = room.Width < 420 ? Visibility.Collapsed : Visibility.Visible;
            FitToolStrip();
        }
        _editorScale = scale;
        LayoutPictureGuides();
        if (_directorOpen && _dockColumns != DockColumns)
        {
            _dockColumns = DockColumns;
            Dispatcher.BeginInvoke(RebuildDock);
        }
        VisualizerLayer.Clip = _directorOpen ? new RectangleGeometry(new Rect(0, 0, w, h), 3 / scale, 3 / scale) : null;

        if (animate && !App.SnapshotMode && !App.Designs.Active.ReduceMotion)
        {
            Glide(_directorScale, ScaleTransform.ScaleXProperty, scale);
            Glide(_directorScale, ScaleTransform.ScaleYProperty, scale);
            Glide(_directorShift, TranslateTransform.XProperty, x);
            Glide(_directorShift, TranslateTransform.YProperty, y, () => { if (!_directorOpen) Director.Visibility = Visibility.Collapsed; });
        }
        else
        {
            // Nothing moved: an animation on its way keeps going.
            if (_directorTarget == (scale, x, y) && !animate) return;
            Put(_directorScale, ScaleTransform.ScaleXProperty, scale);
            Put(_directorScale, ScaleTransform.ScaleYProperty, scale);
            Put(_directorShift, TranslateTransform.XProperty, x);
            Put(_directorShift, TranslateTransform.YProperty, y);
            if (!_directorOpen) Director.Visibility = Visibility.Collapsed;
        }
        _directorTarget = (scale, x, y);
        UpdateEditHandles();
    }

    (double Scale, double X, double Y) _directorTarget = (1, 0, 0);

    static void Put(Animatable target, DependencyProperty property, double value)
    {
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
    }

    static void Glide(Animatable target, DependencyProperty property, double value, Action? done = null)
    {
        var animation = new DoubleAnimation(value, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        if (done is not null) animation.Completed += (_, __) => done();
        target.BeginAnimation(property, animation);
    }

    /// <summary>The frames drawn on the picture keep their thickness on screen at any size.</summary>
    void UpdateEditHandles()
    {
        foreach (var (outline, kind) in new[] { (VisualizerLyricsOutline, VisualizerMenuKind.Lyrics), (VisualizerCreditsOutline, VisualizerMenuKind.Credits) })
        {
            var selected = _visualizerMenu == kind;
            outline.Stroke = new SolidColorBrush(selected ? EditorAccent : Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF));
            outline.StrokeThickness = (selected ? 2 : 1) / _editorScale;
            outline.StrokeDashArray = selected ? null : new DoubleCollection { 5, 4 };
        }
        VisualizerLyricsTag.RenderTransform = new ScaleTransform(1 / _editorScale, 1 / _editorScale);
        UpdateSceneSelection();
    }

    // ------------------------------------------------------------------ left panel

    void ShowDirectorTab(DirectorTab tab)
    {
        _directorTab = tab;
        if (_directorTabs.TryGetValue(tab, out var button) && button.IsChecked != true)
        {
            // Checking it comes back here.
            button.IsChecked = true;
            return;
        }
        if (!_directorOpen) return;
        RebuildLibrary();
        DirectorLibraryScroll.ScrollToTop();
    }

    void RebuildLibrary()
    {
        if (!_directorOpen) return;
        var tab = _directorTab;
        DirectorTabTitle.Text = _directorTabs[tab].Content as string ?? "";
        DirectorTabReset.Visibility = tab == DirectorTab.Background ? Visibility.Visible : Visibility.Collapsed;
        VisualizerBackgroundPanel.Visibility = tab == DirectorTab.Background ? Visibility.Visible : Visibility.Collapsed;
        VisualizerLibraryPanel.Visibility = tab == DirectorTab.Designs ? Visibility.Visible : Visibility.Collapsed;
        CloseColorPicker();
        _libraryLoaders.Clear();
        DirectorDynamic.Children.Clear();
        switch (tab)
        {
            case DirectorTab.Designs:
                _ = RefreshVisualizerLibraryAsync();
                break;
            case DirectorTab.Media:
                BuildControls(_libraryLoaders, () => BuildMediaTab(DirectorDynamic));
                break;
            case DirectorTab.Background:
                LoadVisualizerMenu();
                break;
            case DirectorTab.Add:
                BuildControls(_libraryLoaders, () => BuildAddTab(DirectorDynamic));
                break;
            case DirectorTab.Colors:
                BuildControls(_libraryLoaders, () => BuildColorsTab(DirectorDynamic));
                break;
            case DirectorTab.Settings:
                BuildControls(_libraryLoaders, () => BuildSettingsTab(DirectorDynamic));
                break;
        }
    }

    /// <summary>Everything that can be put in a design; a click adds it.</summary>
    void BuildAddTab(Panel host)
    {
        Panel Group(string title)
        {
            host.Children.Add(DockHeading(title, first: host.Children.Count == 0));
            var grid = TileGrid();
            host.Children.Add(grid);
            return grid;
        }

        var texts = Group("SceneKindText");
        void Words(string key, string text, double size, double height, string weight = "SemiBold", Action<SceneLayer>? more = null, FrameworkElement? sample = null) =>
            texts.Children.Add(Tile(key, sample ?? TextSample(weight), () => AddWith(SceneLayerKind.Text, l =>
            {
                (l.Text, l.FontSize, l.Height, l.Weight) = (text, size, height, weight);
                more?.Invoke(l);
            })));
        Words("DirectorTextFree", Loc.T("SceneTextDefault"), 64, 0.12);
        Words("DirectorTextTitle", "{title}", 72, 0.14, "Bold");
        Words("DirectorTextArtist", "{artist}", 40, 0.09, "Normal");
        Words("DirectorTextBoth", "{title}\n{artist}", 48, 0.2);
        var neon = TextSample("Bold");
        neon.Foreground = Brushes.White;
        neon.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0xFF, 0x3D, 0x9A), ShadowDepth = 0, BlurRadius = 16, Opacity = 1 };
        Words("AddNeonText", "{title}", 72, 0.16, "Bold", l => (l.ShadowColor, l.ShadowBlur, l.ShadowOpacity) = ("#FF3D9A", 34, 1), neon);
        // Real samples of what they make.
        SceneLayer Text(string words, double size, Action<SceneLayer>? more = null)
        {
            var l = new SceneLayer { Kind = SceneLayerKind.Text, Text = words, FontSize = size, Width = 1, Height = 1 };
            more?.Invoke(l);
            return l;
        }
        FrameworkElement Drawn(SceneLayer l) => LayerSample(l, 84, 56, 0.36);
        Words("AddCurvedText", "{title}", 64, 0.3, "Bold", l => (l.Curve, l.Width) = (110, 0.36), Drawn(Text("Curved", 44, l => l.Curve = 120)));
        Words("AddOutlineText", "{title}", 96, 0.2, "Black", l => (l.FillOpacity, l.Outline, l.OutlineColor, l.Width) = (0, 3, "#FFFFFF", 0.6), Drawn(Text("Aa", 76, l => (l.Weight, l.FillOpacity, l.Outline, l.OutlineColor) = ("Black", 0, 3, "#FFFFFF"))));
        Words("AddLiveLine", "{line}", 60, 0.2, "Bold", l => l.Width = 0.7);
        Words("AddClock", "{clock}", 72, 0.14, "Light");

        var pictures = Group("DirectorPictures");
        pictures.Children.Add(Tile("SceneKindCover", Glyph("\uE93C"), () => AddSceneLayer(SceneLayerKind.Cover)));
        // The cover as a record: round and turning once Play is pressed, and always in Glowline.
        var record = new Grid { Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        record.Children.Add(Round(36, "SettingsInk"));
        record.Children.Add(Round(16, "SettingsAccent"));
        record.Children.Add(Round(5, "SettingsPaper"));
        pictures.Children.Add(Tile("AddRecord", record, () => AddWith(SceneLayerKind.Cover, l =>
        {
            (l.CornerRadius, l.BorderThickness, l.BorderColor) = (0.5, 10, "#141418");
            l.Loop = LoopAnimation.Create(LoopPreset.Spin);
        })));
        pictures.Children.Add(Tile("SceneKindImage", Glyph("\uE91B"), () => _ = PickPicturesAsync()));

        var shapes = Group("SceneKindShape");
        void Shape(string key, SceneShape shape, FrameworkElement sample, Action<SceneLayer>? more = null) =>
            shapes.Children.Add(Tile(key, sample, () => AddWith(SceneLayerKind.Shape, l =>
            {
                l.Shape = shape;
                if (shape == SceneShape.Line) (l.Width, l.Height) = (0.4, 0.012);
                more?.Invoke(l);
            })));
        Shape("SceneShapeRect", SceneShape.Rectangle, Sample(new System.Windows.Shapes.Rectangle { Width = 34, Height = 26, RadiusX = 4, RadiusY = 4 }));
        Shape("SceneShapeEllipse", SceneShape.Ellipse, Sample(new System.Windows.Shapes.Ellipse { Width = 32, Height = 32 }));
        Shape("SceneShapeLine", SceneShape.Line, Sample(new System.Windows.Shapes.Rectangle { Width = 44, Height = 3, RadiusX = 1.5, RadiusY = 1.5 }));
        var glass = Sample(new System.Windows.Shapes.Rectangle { Width = 40, Height = 26, RadiusX = 5, RadiusY = 5, Opacity = 0.35, StrokeThickness = 1.5 });
        glass.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "SettingsInk");
        Shape("AddGlass", SceneShape.Rectangle, glass, l =>
        {
            (l.Width, l.Height, l.CornerRadius) = (0.5, 0.36, 0.06);
            (l.Fill, l.Fill2, l.GradientAngle, l.BorderThickness, l.BorderColor) = ("#33FFFFFF", "#14FFFFFF", 60, 1.5, "#59FFFFFF");
        });
        var glow = Sample(new System.Windows.Shapes.Ellipse { Width = 34, Height = 34 });
        glow.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 14 };
        Shape("AddGlow", SceneShape.Ellipse, glow, l => (l.Blur, l.Opacity) = (SceneLimits.MaxBlur, 0.8));

        foreach (var shape in Enum.GetValues<SceneShape>().Where(s => s > SceneShape.Line))
        {
            var icon = ShapeIcon(shape, 32);
            icon.VerticalAlignment = VerticalAlignment.Center;
            Shape(ShapeKey(shape), shape, icon, l => l.CornerRadius = 0.04);
        }
        Shape("AddPattern", SceneShape.Rectangle, Drawn(new SceneLayer { Kind = SceneLayerKind.Shape, Width = 0.8, Height = 0.8, CornerRadius = 0.1, Pattern = ScenePattern.Dots, PatternSize = 30 }), l =>
        {
            (l.Pattern, l.PatternSize, l.Fill, l.Opacity, l.CornerRadius) = (ScenePattern.Dots, 34, "#FFFFFF", 0.4, 0);
            (l.X, l.Y, l.Width, l.Height) = (0.5, 0.5, 1, 1);
            l.Order = Math.Max(-1000, Visualizer.Layers.Where(o => o != l).Select(o => o.Order).Append(Visualizer.LyricsOrder).Min() - 1);
        });

        var particles = Group("SceneKindParticles");
        foreach (var style in Enum.GetValues<ParticleStyle>())
        {
            // What each one needs to look like itself.
            void Settle(SceneLayer l) => (l.Particles, l.Count, l.Size, l.Speed, l.Fill, l.Fill2) = style switch
            {
                ParticleStyle.Snow => (style, 80, 10, 0.8, "#FFFFFF", ""), ParticleStyle.Stars => (style, 110, 6, 1, "#FFFFFF", "#BFD0FF"),
                ParticleStyle.Bubbles => (style, 24, 26, 0.7, "#9BE8FF", "#FFFFFF"), ParticleStyle.Sparks => (style, 60, 8, 1, "#FFB347", "#FF5C3D"),
                ParticleStyle.Confetti => (style, 70, 18, 1, "#FF5CA8", "#4DD8FF"), ParticleStyle.Notes => (style, 18, 24, 0.7, "#FFFFFF", "#FFD166"),
                _ => (style, 22, 22, 0.7, "#FF4F6D", "#FFA3B8"),
            };
            var sample = new SceneLayer { Kind = SceneLayerKind.Particles, Width = 1, Height = 1 };
            Settle(sample);
            sample.Count = Math.Min(sample.Count / 3 + 4, 26);
            particles.Children.Add(Tile("Particles" + style, Drawn(sample), () => AddWith(SceneLayerKind.Particles, Settle)));
        }

        var progress = Group("SceneKindProgress");
        foreach (var style in Enum.GetValues<ProgressStyle>())
        {
            var ring = style == ProgressStyle.Ring;
            var sample = new SceneLayer { Kind = SceneLayerKind.Progress, Progress = style, Roundness = 1, Bands = 10, Width = ring ? 0.44 : 0.8, Height = ring ? 0.66 : 0.16, BarRatio = ring ? 0.2 : 0.7 };
            progress.Children.Add(Tile("Progress" + style, Drawn(sample), () => AddWith(SceneLayerKind.Progress, l =>
            {
                l.Progress = style;
                if (style == ProgressStyle.Knob) l.Height = 0.026;
                if (style == ProgressStyle.Blocks) (l.Bands, l.Height) = (32, 0.02);
                if (ring) (l.Height, l.Width, l.BarRatio, l.Y) = (0.4, 0.4 * VisualizerCanvas.ActualHeight / Math.Max(1, VisualizerCanvas.ActualWidth), 0.12, 0.5);
            })));
        }

        var spectrum = Group("SceneKindSpectrum");
        foreach (var (style, key) in new[]
        {
            (SpectrumStyle.Bars, "SceneSpecBars"), (SpectrumStyle.Mirror, "SceneSpecMirror"), (SpectrumStyle.Circle, "SceneSpecCircle"),
            (SpectrumStyle.Wave, "SceneSpecWave"), (SpectrumStyle.Dots, "SceneSpecDots"),
            (SpectrumStyle.Area, "SceneSpecArea"), (SpectrumStyle.Blocks, "SceneSpecBlocks"), (SpectrumStyle.Rays, "SceneSpecRays"),
        })
            spectrum.Children.Add(Tile(key, style > SpectrumStyle.Dots ? Drawn(new SceneLayer { Kind = SceneLayerKind.Spectrum, Spectrum = style, Bands = style == SpectrumStyle.Rays ? 28 : 12, Width = style == SpectrumStyle.Rays ? 0.66 : 0.7, Height = style == SpectrumStyle.Rays ? 1 : 0.7 }) : SpectrumSample(style), () => AddWith(SceneLayerKind.Spectrum, l =>
            {
                l.Spectrum = style;
                if (style is SpectrumStyle.Circle or SpectrumStyle.Rays) (l.Width, l.Height, l.Y) = (0.5 * VisualizerCanvas.ActualHeight / Math.Max(1, VisualizerCanvas.ActualWidth), 0.5, 0.5);
            })));

        var song = Group("DirectorTextSong");
        song.Children.Add(Tile("VisualizerLyrics", Glyph("\uE8D6"), () => OpenVisualizerMenu(VisualizerMenuKind.Lyrics)));
        song.Children.Add(Tile("VisualizerCredits", Glyph("\uE8EC"), () => OpenVisualizerMenu(VisualizerMenuKind.Credits)));
    }

    static System.Windows.Shapes.Ellipse Round(double size, string fill)
    {
        var disc = new System.Windows.Shapes.Ellipse { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        disc.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, fill);
        return disc;
    }

    void BuildSoundTab(Panel host)
    {
        VizSwitch(host, "SceneListen",
            () => _settings.Settings.SoundSenseEnabled,
            on =>
            {
                _settings.Settings.SoundSenseEnabled = on;
                _settings.ScheduleSave();
                App.SoundSense?.SetEnabled(on && !App.LowResources);
                App.MainWindowRef?.RefreshSettingsUi();
            }, "SceneListenTip");
        host.Children.Add(VizHint("SceneListenTip"));
        VizSwitch(host, "SceneDemo", () => _sceneDemoForced, on => _sceneDemoForced = on, "SceneDemoTip");
        host.Children.Add(VizHint("SceneDemoTip"));
    }

    void AddWith(SceneLayerKind kind, Action<SceneLayer> change)
    {
        if (AddSceneLayer(kind) is not { } layer) return;
        change(layer);
        SceneLayerEdited(layer);
        UpdateSceneSelection();
        RebuildDock();
    }

    // ------------------------------------------------------------------ tiles

    static System.Windows.Controls.Primitives.UniformGrid TileGrid() => new() { Columns = 2, Margin = new Thickness(0, 10, 0, 0) };

    /// <summary>One thing the library offers: a picture of it over its name; a click adds it.</summary>
    Button Tile(string key, FrameworkElement picture, Action click)
    {
        var stage = new Border { Height = 62, Child = picture };
        stage.SetResourceReference(Border.CornerRadiusProperty, "UiRadiusSegment");
        var name = new TextBlock { Text = Loc.T(key), FontSize = 11.5, Margin = new Thickness(4, 5, 4, 7), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var content = new DockPanel();
        DockPanel.SetDock(name, Dock.Bottom);
        content.Children.Add(name);
        content.Children.Add(stage);
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 6, 6),
            ToolTip = Loc.T(key),
            Style = (Style)FindResource("SettingsAction"),
        };
        button.Click += (_, __) => click();
        return button;
    }

    static TextBlock Glyph(string glyph) => new()
    {
        Text = glyph, FontFamily = IconFontFamily, FontSize = 24, Margin = new Thickness(0, 6, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    static TextBlock TextSample(string weight) => new()
    {
        Text = "Aa", FontSize = 26, FontWeight = weight switch { "Bold" => FontWeights.Bold, "Normal" => FontWeights.Normal, _ => FontWeights.SemiBold },
        Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    static T Sample<T>(T shape) where T : System.Windows.Shapes.Shape
    {
        shape.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SettingsInk");
        shape.HorizontalAlignment = HorizontalAlignment.Center;
        shape.VerticalAlignment = VerticalAlignment.Center;
        return shape;
    }

    static FrameworkElement SpectrumSample(SpectrumStyle style)
    {
        double[] levels = { 0.35, 0.7, 1, 0.55, 0.85, 0.45, 0.25 };
        var group = new GeometryGroup();
        for (var i = 0; i < levels.Length; i++)
        {
            var (x, tall) = (i * 7.0, levels[i] * 30);
            switch (style)
            {
                case SpectrumStyle.Bars: group.Children.Add(new RectangleGeometry(new Rect(x, 30 - tall, 4, tall), 1.5, 1.5)); break;
                case SpectrumStyle.Mirror: group.Children.Add(new RectangleGeometry(new Rect(x, 15 - tall / 2, 4, tall), 1.5, 1.5)); break;
                case SpectrumStyle.Dots:
                    for (var y = 0.0; y < tall; y += 7) group.Children.Add(new EllipseGeometry(new Point(x + 2, 28 - y), 2.2, 2.2));
                    break;
            }
        }
        if (style == SpectrumStyle.Circle)
            for (var i = 0; i < 16; i++)
            {
                var bar = new RectangleGeometry(new Rect(20.8, 11 - levels[i % levels.Length] * 8, 2.4, levels[i % levels.Length] * 8), 1, 1) { Transform = new RotateTransform(i * 22.5, 22, 22) };
                group.Children.Add(bar);
            }
        if (style == SpectrumStyle.Wave)
            group.Children.Add(Geometry.Parse("M0,18 C6,2 10,2 15,14 C20,28 25,30 30,14 C34,2 39,4 46,16 L46,19 C39,8 35,7 31,17 C26,33 19,31 14,17 C10,6 7,6 0,21 Z"));
        return Sample(new System.Windows.Shapes.Path { Data = group, Stretch = Stretch.None });
    }

    // ------------------------------------------------------------------ inspector

    internal void BuilderRefresh(bool structure)
    {
        if (!_directorOpen) return;
        if (structure)
        {
            RebuildDock();
            RebuildTimeline();
        }
        RefreshDockValues();
        UpdateEditHandles();
    }

    internal void BuilderSelectionChanged()
    {
        if (!_directorOpen) return;
        _openReaction = null;
        _keyAt = null;
        RebuildDock();
        DirectorInspectorScroll.ScrollToTop();
        RebuildTimeline();
        ShowSelectedRow();
        UpdateEditHandles();
        ShowHints();
    }

    internal void BuilderValuesChanged()
    {
        if (!_directorOpen || _dockBuilding) return;
        RefreshDockValues();
    }

    void RefreshDockValues()
    {
        var was = _loadingVisualizerMenu;
        _loadingVisualizerMenu = true;
        try
        {
            foreach (var load in _dockLoaders) load();
            foreach (var load in _libraryLoaders) load();
        }
        finally
        {
            _loadingVisualizerMenu = was;
        }
    }

    /// <summary>Builds controls with the shared helpers, keeping what refreshes them in the given list.</summary>
    void BuildControls(List<Action> loaders, Action build)
    {
        var saved = _visualizerLoaders;
        var was = _loadingVisualizerMenu;
        var building = _dockBuilding;
        _visualizerLoaders = loaders;
        _loadingVisualizerMenu = true;
        _dockBuilding = true;
        try
        {
            build();
            foreach (var load in loaders) load();
        }
        finally
        {
            _visualizerLoaders = saved;
            _loadingVisualizerMenu = was;
            _dockBuilding = building;
        }
    }

    /// <summary>Fills the right panel with the settings of what is selected.</summary>
    void RebuildDock()
    {
        if (!_directorOpen) return;
        var offset = DirectorInspectorScroll.VerticalOffset;
        CloseColorPicker();
        ShowHints();
        _dockLoaders.Clear();
        DirectorInspectorBody.Children.Clear();
        var menu = _visualizerMenu;
        VisualizerLyricsPanel.Visibility = menu == VisualizerMenuKind.Lyrics ? Visibility.Visible : Visibility.Collapsed;
        VisualizerCreditsPanel.Visibility = menu == VisualizerMenuKind.Credits ? Visibility.Visible : Visibility.Collapsed;
        VisualizerMenuReset.Visibility = menu is VisualizerMenuKind.Lyrics or VisualizerMenuKind.Credits ? Visibility.Visible : Visibility.Collapsed;
        if (menu != VisualizerMenuKind.Lyrics) VisualizerFontBrowser.Visibility = Visibility.Collapsed;

        string glyph, title;
        if (menu is VisualizerMenuKind.Lyrics or VisualizerMenuKind.Credits)
        {
            (glyph, title) = menu == VisualizerMenuKind.Lyrics ? ("", Loc.T("VisualizerLyrics")) : ("", Loc.T("VisualizerCredits"));
            LoadVisualizerMenu();
        }
        else if (SelectedLayer is { } layer)
        {
            (glyph, title) = (LayerGlyph(layer.Kind), LayerKindName(layer.Kind));
            BuildControls(_dockLoaders, () => BuildInspector(DirectorInspectorBody, layer));
        }
        else
        {
            (glyph, title) = ("", Loc.T("DirectorProperties"));
            DirectorInspectorBody.Children.Add(VizHint("DirectorInspectorEmpty"));
            BuildShortcuts(DirectorInspectorBody);
        }
        DirectorInspectorIcon.Text = glyph;
        DirectorInspectorTitle.Text = title;
        DirectorInspectorScroll.UpdateLayout();
        DirectorInspectorScroll.ScrollToVerticalOffset(offset);
    }

    Button SmallIcon(string glyph, string tipKey, Action click)
    {
        var button = new Button
        {
            Content = glyph,
            Width = 26,
            Height = 28,
            FontSize = 11,
            FontFamily = IconFontFamily,
            Style = (Style)FindResource("SettingsIconAction"),
            ToolTip = Loc.T(tipKey),
        };
        button.Click += (_, e) =>
        {
            click();
            e.Handled = true;
        };
        // The row under it must not take the click too.
        button.MouseLeftButtonUp += (_, e) => e.Handled = true;
        return button;
    }

    TextBlock DockHeading(string key, bool first = false) =>
        new() { Text = Loc.T(key), Margin = new Thickness(0, first ? 2 : 20, 0, 0), Style = (Style)FindResource("SettingsSection") };

    // ------------------------------------------------------------------ keyboard

    bool HandleDirectorKey(System.Windows.Input.KeyEventArgs e)
    {
        if (!_visualizerEditing || TourActive) return false;
        var keys = System.Windows.Input.Keyboard.Modifiers;
        var ctrl = keys.HasFlag(System.Windows.Input.ModifierKeys.Control);
        var shift = keys.HasFlag(System.Windows.Input.ModifierKeys.Shift);
        switch (e.Key)
        {
            case System.Windows.Input.Key.Z when ctrl && !shift:
                UndoVisualizer();
                return true;
            case System.Windows.Input.Key.Y when ctrl:
            case System.Windows.Input.Key.Z when ctrl && shift:
                RedoVisualizer();
                return true;
            // The small editor of Glowline has no more keys than these; the rest are the ones of the player.
            case not System.Windows.Input.Key.None when !App.IsDirector:
                return false;
            case System.Windows.Input.Key.S when ctrl:
                _ = SaveDesignAsync();
                return true;
            case System.Windows.Input.Key.O when ctrl:
                _ = PickGlowFilesAsync();
                return true;
            case System.Windows.Input.Key.N when ctrl:
                _ = NewDesignAsync();
                return true;
            case System.Windows.Input.Key.Space when System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase:
                ToggleLoops();
                return true;
            case System.Windows.Input.Key.F11:
                EndVisualizerEditing();
                return true;
            case System.Windows.Input.Key.Escape when _visualizerMenu != VisualizerMenuKind.None:
                CloseVisualizerMenu();
                return true;
        }
        return false;
    }
}
