using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The Director: the design editor laid out like a video editor. Library on the left, the picture in the middle,
// the settings of what is selected on the right and, when something has a loop, the timeline at the bottom. The picture is the visualizer itself, made smaller.
public partial class FullscreenWindow
{
    enum DirectorTab { Designs, Media, Background, Elements, Text, Stage, Sound, Ai }

    const double DirectorTop = 50;
    const double DirectorTransport = 48;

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
            (DirectorTab.Media, "\uE8B7", "DirectorTabMedia"),
            (DirectorTab.Background, "", "VisualizerBackground"),
            (DirectorTab.Elements, "", "DirectorTabElements"),
            (DirectorTab.Text, "", "SceneKindText"),
            (DirectorTab.Stage, "", "DirectorTab3D"),
            (DirectorTab.Sound, "", "SceneSoundTitle"),
            (DirectorTab.Ai, "\uE99A", "DirectorTabAi"),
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

        DirectorPrevButton.Click += async (_, __) => await _media.SkipPreviousAsync();
        DirectorPlayButton.Click += async (_, __) => await _media.TogglePlayPauseAsync();
        DirectorNextButton.Click += async (_, __) => await _media.SkipNextAsync();
        DirectorQualityButton.Click += (_, __) => ShowStageSection(StageSection.Quality);
        StageQualityService.Changed += OnStageQualityChanged;
        Rendering.Stage.StageAssets.Ready += OnStageFileReady;
        WireTimeline();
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
            DirectorQualityChanged();
            // The 3D engine is only for designs that use it (and for the tab that offers it).
            if (Stage.HasObjects) MeasureStageQuality();
            ShowDirectorTab(_directorTab);
            RebuildDock();
            RebuildTimeline();
        }
        else
        {
            ChromeLayer.Visibility = Visibility.Visible;
            CloseColorPicker();
            _dockLoaders.Clear();
            _libraryLoaders.Clear();
            DirectorInspectorBody.Children.Clear();
            DirectorDynamic.Children.Clear();
            (_keyAt, _loopHeld) = (null, false);
        }
        LayoutDirector(animate: true);
    }

    void UpdateDirectorSong()
    {
        var design = App.Designs.Active.Name;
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
            var left = Math.Round(Math.Clamp(w * 0.225, 316, 420));
            var right = Math.Round(Math.Clamp(w * 0.185, 262, 350));
            var bottom = TimelineHeight(h);
            DirectorTimeline.Visibility = bottom > 0 ? Visibility.Visible : Visibility.Collapsed;
            DirectorLeftColumn.Width = new GridLength(left);
            DirectorRightColumn.Width = new GridLength(right);
            DirectorTimelineRow.Height = new GridLength(Math.Max(8, bottom));
            var room = new Rect(left + 8, DirectorTop, Math.Max(40, w - left - right - 16), Math.Max(40, h - DirectorTop - DirectorTransport - Math.Max(8, bottom)));
            scale = Math.Min(room.Width / w, room.Height / h);
            x = Math.Round(room.X + (room.Width - w * scale) / 2);
            y = Math.Round(room.Y + (room.Height - h * scale) / 2);
            DirectorPreview.Width = Math.Round(w * scale) + 2;
            DirectorPreview.Height = Math.Round(h * scale) + 2;
            DirectorTimelineHint.Visibility = w < 1500 ? Visibility.Collapsed : Visibility.Visible;
            DirectorSong.Visibility = w < 1080 ? Visibility.Collapsed : Visibility.Visible;
            DirectorPart.Visibility = room.Width < 420 ? Visibility.Collapsed : Visibility.Visible;
        }
        _editorScale = scale;
        if (_directorOpen && _dockColumns != DockColumns)
        {
            _dockColumns = DockColumns;
            Dispatcher.BeginInvoke(RebuildDock);
        }
        VisualizerLayer.Clip = _directorOpen ? new RectangleGeometry(new Rect(0, 0, w, h), 8 / scale, 8 / scale) : null;
        _stageDirty = true;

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
        UpdateStageSelection();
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
            case DirectorTab.Elements:
                BuildControls(_libraryLoaders, () => BuildElementsTab(DirectorDynamic));
                break;
            case DirectorTab.Text:
                BuildControls(_libraryLoaders, () => BuildTextTab(DirectorDynamic));
                break;
            case DirectorTab.Stage:
                MeasureStageQuality();
                BuildControls(_libraryLoaders, () => BuildStageTab(DirectorDynamic));
                break;
            case DirectorTab.Sound:
                BuildControls(_libraryLoaders, () => BuildSoundTab(DirectorDynamic));
                break;
            case DirectorTab.Ai:
                BuildControls(_libraryLoaders, () => BuildAiTab(DirectorDynamic));
                break;
        }
    }

    void BuildElementsTab(Panel host)
    {
        host.Children.Add(DockHeading("DirectorInDesign"));
        _elementList = new StackPanel { Margin = new Thickness(-8, 4, -6, 0) };
        host.Children.Add(_elementList);
        FillElementList();
        host.Children.Add(DockHeading("DirectorAdd"));
        host.Children.Add(VizHint("DirectorElementsHint"));
        var pictures = TileGrid();
        pictures.Children.Add(Tile("SceneKindCover", Glyph(""), () => AddSceneLayer(SceneLayerKind.Cover)));
        pictures.Children.Add(Tile("SceneKindImage", Glyph(""), () => _ = PickSceneImageAsync()));
        host.Children.Add(pictures);

        host.Children.Add(DockHeading("SceneKindShape"));
        var shapes = TileGrid();
        void Shape(string key, SceneShape shape, FrameworkElement sample) =>
            shapes.Children.Add(Tile(key, sample, () => AddWith(SceneLayerKind.Shape, l =>
            {
                l.Shape = shape;
                if (shape == SceneShape.Line) (l.Width, l.Height) = (0.4, 0.012);
            })));
        Shape("SceneShapeRect", SceneShape.Rectangle, Sample(new System.Windows.Shapes.Rectangle { Width = 34, Height = 26, RadiusX = 4, RadiusY = 4 }));
        Shape("SceneShapeEllipse", SceneShape.Ellipse, Sample(new System.Windows.Shapes.Ellipse { Width = 32, Height = 32 }));
        Shape("SceneShapeLine", SceneShape.Line, Sample(new System.Windows.Shapes.Rectangle { Width = 44, Height = 3, RadiusX = 1.5, RadiusY = 1.5 }));
        host.Children.Add(shapes);

        host.Children.Add(DockHeading("SceneKindSpectrum"));
        host.Children.Add(VizHint("SceneListenTip"));
        var spectrum = TileGrid();
        foreach (var (style, key) in new[]
        {
            (SpectrumStyle.Bars, "SceneSpecBars"), (SpectrumStyle.Mirror, "SceneSpecMirror"), (SpectrumStyle.Circle, "SceneSpecCircle"),
            (SpectrumStyle.Wave, "SceneSpecWave"), (SpectrumStyle.Dots, "SceneSpecDots"),
        })
            spectrum.Children.Add(Tile(key, SpectrumSample(style), () => AddWith(SceneLayerKind.Spectrum, l =>
            {
                l.Spectrum = style;
                if (style == SpectrumStyle.Circle) (l.Width, l.Height, l.Y) = (0.5 * VisualizerCanvas.ActualHeight / Math.Max(1, VisualizerCanvas.ActualWidth), 0.5, 0.5);
            })));
        host.Children.Add(spectrum);
    }

    void BuildTextTab(Panel host)
    {
        host.Children.Add(VizHint("DirectorTextHint"));
        var grid = TileGrid();
        void Words(string key, string text, double size, double height, string weight = "SemiBold") =>
            grid.Children.Add(Tile(key, TextSample(weight), () => AddWith(SceneLayerKind.Text, l =>
            {
                l.Text = text;
                l.FontSize = size;
                l.Height = height;
                l.Weight = weight;
            })));
        Words("DirectorTextFree", Loc.T("SceneTextDefault"), 64, 0.12);
        Words("DirectorTextTitle", "{title}", 72, 0.14, "Bold");
        Words("DirectorTextArtist", "{artist}", 40, 0.09, "Normal");
        Words("DirectorTextBoth", "{title}\n{artist}", 48, 0.2);
        host.Children.Add(grid);

        host.Children.Add(DockHeading("DirectorText3D"));
        BuildStageTiles(host, StageSampleText, among2D: true);

        host.Children.Add(DockHeading("DirectorTextSong"));
        var song = TileGrid();
        song.Children.Add(Tile("VisualizerLyrics", Glyph(""), () => OpenVisualizerMenu(VisualizerMenuKind.Lyrics)));
        song.Children.Add(Tile("VisualizerCredits", Glyph(""), () => OpenVisualizerMenu(VisualizerMenuKind.Credits)));
        host.Children.Add(song);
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
        host.Children.Add(DockHeading("SceneSectionReactions"));
        host.Children.Add(VizHint("DirectorSoundHint"));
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
        var stage = new Border { Height = 64, Child = picture };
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
                var bar = new RectangleGeometry(new Rect(-1.2, -11 - levels[i % levels.Length] * 8, 2.4, levels[i % levels.Length] * 8), 1, 1) { Transform = new RotateTransform(i * 22.5) };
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
        (_keyAt, _loopHeld) = (null, false);
        RebuildDock();
        DirectorInspectorScroll.ScrollToTop();
        RebuildTimeline();
        ShowSelectedRow();
        UpdateEditHandles();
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
        else if (_cameraSelected)
        {
            (glyph, title) = ("\uE714", Loc.T("StageCamera"));
            BuildControls(_dockLoaders, () => BuildCameraInspector(DirectorInspectorBody));
        }
        else if (SelectedStageObject is { } o)
        {
            (glyph, title) = (StageGlyph(o), StageKindName(o));
            BuildControls(_dockLoaders, () => BuildStageInspector(DirectorInspectorBody, o));
        }
        else
        {
            (glyph, title) = ("", Loc.T("DirectorProperties"));
            DirectorInspectorBody.Children.Add(VizHint("DirectorInspectorEmpty"));
            DirectorInspectorBody.Children.Add(DockHeading("SceneShortcutsTitle"));
            DirectorInspectorBody.Children.Add(VizHint("DirectorShortcuts"));
            DirectorInspectorBody.Children.Add(VizHint("SceneShortcuts"));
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
        // A slider in use keeps its arrows.
        var inSlider = System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.RangeBase or System.Windows.Controls.Primitives.Selector or ListBoxItem;
        switch (e.Key)
        {
            case System.Windows.Input.Key.Z when ctrl && !shift:
                UndoVisualizer();
                return true;
            case System.Windows.Input.Key.Y when ctrl:
            case System.Windows.Input.Key.Z when ctrl && shift:
                RedoVisualizer();
                return true;
            case System.Windows.Input.Key.Space when System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase:
                _ = _media.TogglePlayPauseAsync();
                return true;
            case System.Windows.Input.Key.Left or System.Windows.Input.Key.Right when !ctrl && !inSlider:
                var by = (shift ? 10 : 2) * (e.Key == System.Windows.Input.Key.Left ? -1 : 1);
                _ = SeekToAsync(Math.Clamp(_lyrics.GetAdjustedPosition() + by, 0, Math.Max(1, SongDuration())));
                return true;
            case System.Windows.Input.Key.Home when !inSlider:
                _ = SeekToAsync(0);
                return true;
            case System.Windows.Input.Key.Escape when _visualizerMenu != VisualizerMenuKind.None:
                CloseVisualizerMenu();
                return true;
        }
        return false;
    }
}
