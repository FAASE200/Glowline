using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The inspector under the layer list: every setting of the selected layer, then its sound reactions.
public partial class FullscreenWindow
{
    static string Degrees(double v) => Math.Round(v).ToString("0", CultureInfo.CurrentCulture) + "°";
    static string Pixels(double v) => Math.Round(v).ToString("0", CultureInfo.CurrentCulture) + " px";

    void BuildInspector(Panel host, SceneLayer l)
    {
        void Edited(bool restyle = true) => SceneLayerEdited(l, restyle);

        // ---- what it shows
        BuildNameBox(host, () => l.Name, name => l.Name = name);
        BuildDockPages(host);
        if (_dockMotion)
        {
            BuildLoopEditor(host, l.Id, LoopOwner.Layer);
            BuildReactions(host, l.Reactions, LayerReactionTargets, () => SceneLayerEdited(l, restyle: false));
            BuildElementActions(host, () => DuplicateSceneLayer(l.Id), () => DeleteSceneLayer(l.Id));
            return;
        }
        switch (l.Kind)
        {
            case SceneLayerKind.Cover:
                BuildFitSegments(host, l);
                break;
            case SceneLayerKind.Image:
                BuildFitSegments(host, l);
                var replace = new Button
                {
                    Content = Loc.T("SceneReplacePicture"),
                    Margin = new Thickness(0, 10, 0, 0),
                    Padding = new Thickness(10, 7, 10, 7),
                    Style = (Style)FindResource("SettingsAction"),
                };
                replace.Click += async (_, __) => await ReplaceSceneImageAsync(l);
                host.Children.Add(replace);
                break;
            case SceneLayerKind.Text:
                BuildTextInspector(host, l);
                break;
            case SceneLayerKind.Shape:
                BuildShapeInspector(host, l);
                break;
            case SceneLayerKind.Spectrum:
                BuildSpectrumInspector(host, l);
                break;
        }

        // ---- when and where it is
        host.Children.Add(DockHeading("SceneSectionLayout"));
        BuildMoments(host, () => l.Moments, m => { l.Moments = m; SceneLayerEdited(l, restyle: false); RebuildTimeline(); });
        VizSlider(host, "VisualizerPositionX", -10, 110, () => l.X * 100, v => { l.X = v / 100; Edited(false); }, Percent);
        VizSlider(host, "VisualizerPositionY", -10, 110, () => l.Y * 100, v => { l.Y = v / 100; Edited(false); }, Percent);
        VizSlider(host, "VisualizerWidth", 1, 200, () => l.Width * 100, v => { l.Width = Math.Max(0.01, v / 100); Edited(false); UpdateSceneSelection(); }, Percent);
        VizSlider(host, "VisualizerHeight", 1, 200, () => l.Height * 100, v => { l.Height = Math.Max(0.01, v / 100); Edited(false); UpdateSceneSelection(); }, Percent);
        VizSlider(host, "SceneRotation", -180, 180, () => l.Rotation, v => { l.Rotation = Math.Round(v, 1); Edited(false); UpdateSceneSelection(); }, Degrees);
        VizSlider(host, "SceneOpacity", 0, 100, () => l.Opacity * 100, v => { l.Opacity = v / 100; Edited(false); }, Percent);

        // ---- how it looks
        host.Children.Add(DockHeading("SceneSectionLook"));
        if (l.Kind is SceneLayerKind.Cover or SceneLayerKind.Image or SceneLayerKind.Shape)
            VizSlider(host, "SceneCorners", 0, 50, () => l.CornerRadius * 100, v => { l.CornerRadius = v / 100; Edited(false); }, Percent);
        VizSlider(host, "VisualizerBackgroundBlur", 0, SceneLimits.MaxBlur, () => l.Blur, v => { l.Blur = Math.Round(v); Edited(false); }, Pixels);
        VizSlider(host, "VisualizerShadow", 0, 100, () => l.ShadowOpacity * 100, v => { l.ShadowOpacity = v / 100; Edited(false); }, Percent);
        VizSlider(host, "SceneShadowSoftness", 0, 80, () => l.ShadowBlur, v => { l.ShadowBlur = Math.Round(v); Edited(false); }, Pixels);
        DockColor(host, "SceneShadowColor", () => l.ShadowColor, hex => { l.ShadowColor = hex; Edited(false); });
        if (l.Kind is not SceneLayerKind.Spectrum)
        {
            VizSlider(host, "SceneBorder", 0, 24, () => l.BorderThickness, v => { l.BorderThickness = Math.Round(v * 2) / 2; Edited(); }, Pixels);
            DockColor(host, "SceneBorderColor", () => l.BorderColor, hex => { l.BorderColor = hex; Edited(); });
        }

        BuildElementActions(host, () => DuplicateSceneLayer(l.Id), () => DeleteSceneLayer(l.Id));
    }

    /// <summary>The page of the inspector: how an element looks, or how it moves by itself and with the music.</summary>
    bool _dockMotion;

    void BuildDockPages(Panel host)
    {
        _dockHasKey = false;
        VizSegments(host, null, new (bool, object)[] { (false, Loc.T("DirectorPageLook")), (true, Loc.T("DirectorPageMotion")) }, 2, () => _dockMotion, motion =>
        {
            _dockMotion = motion;
            Dispatcher.BeginInvoke(() =>
            {
                RebuildDock();
                DirectorInspectorScroll.ScrollToTop();
            });
        });
    }

    /// <param name="copy">Null when there can be only one of it.</param>
    void BuildElementActions(Panel host, Action? copy, Action remove)
    {
        var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = copy is null ? 1 : 2, Margin = new Thickness(0, 22, 0, 0) };
        var duplicate = new Button { Content = Loc.T("SceneDuplicate"), Margin = new Thickness(0, 0, 3, 0), Padding = new Thickness(8, 8, 8, 8), Style = (Style)FindResource("SettingsAction") };
        var delete = new Button { Content = Loc.T("SceneDelete"), Margin = new Thickness(3, 0, 0, 0), Padding = new Thickness(8, 8, 8, 8), Style = (Style)FindResource("SettingsAction") };
        duplicate.Click += (_, __) => copy?.Invoke();
        delete.Click += (_, __) => remove();
        if (copy is null) delete.Margin = new Thickness(0);
        else actions.Children.Add(duplicate);
        actions.Children.Add(delete);
        host.Children.Add(actions);
    }

    static readonly SongMoments[] SongMomentKinds = { SongMoments.Intro, SongMoments.Verses, SongMoments.Breaks, SongMoments.Outro };

    static string MomentName(SongMoments moment) => Loc.T(moment switch
    {
        SongMoments.Intro => "MomentIntro",
        SongMoments.Verses => "MomentVerses",
        SongMoments.Breaks => "MomentBreaks",
        _ => "MomentOutro",
    });

    /// <summary>The parts of the song an element is shown in: any mix of intro, verses, breaks and ending.</summary>
    void BuildMoments(Panel host, Func<SongMoments> get, Action<SongMoments> set)
    {
        host.Children.Add(VizLabel("MomentTitle", "MomentTip"));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var moment in SongMomentKinds)
        {
            var left = grid.Children.Count % 2 == 0;
            var toggle = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = MomentName(moment),
                Margin = new Thickness(left ? 0 : 2, 0, left ? 2 : 0, 4),
                Style = (Style)FindResource("DirectorToggle"),
            };
            toggle.Click += (_, __) => set(toggle.IsChecked == true ? get() | moment : get() & ~moment);
            _visualizerLoaders.Add(() => toggle.IsChecked = (get() & moment) != 0);
            grid.Children.Add(toggle);
        }
        host.Children.Add(grid);
    }

    // ------------------------------------------------------------------ small controls

    TextBox MakeTextBox(bool multiline, int maxLength)
    {
        var box = new TextBox
        {
            FontSize = 13,
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 6, 0, 0),
            MaxLength = maxLength,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 64 : 0,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        };
        box.SetResourceReference(Control.BackgroundProperty, "SettingsGlassFill");
        box.SetResourceReference(Control.ForegroundProperty, "SettingsInk");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "SettingsInk");
        box.SetResourceReference(Control.BorderBrushProperty, "SettingsGlassBorder");
        return box;
    }

    void BuildNameBox(Panel host, Func<string> get, Action<string> set)
    {
        host.Children.Add(VizLabel("SceneName"));
        var box = MakeTextBox(false, SceneLimits.MaxNameLength);
        box.TextChanged += (_, __) =>
        {
            if (_loadingVisualizerMenu) return;
            set(box.Text);
            PersistVisualizer();
        };
        // The list shows the name, but rebuilding it while typing would steal the focus.
        box.LostFocus += (_, __) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!box.IsKeyboardFocusWithin) RebuildTimeline(); });
        _dockLoaders.Add(() => { if (!box.IsKeyboardFocusWithin && box.Text != get()) box.Text = get(); });
        host.Children.Add(box);
    }

    void DockColor(Panel host, string labelKey, Func<string> get, Action<string> set, string? autoKey = null)
    {
        host.Children.Add(VizLabel(labelKey));
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var pickerHost = new StackPanel();
        VizColorRow(row, pickerHost, autoKey, null, get, set);
        host.Children.Add(row);
        host.Children.Add(pickerHost);
    }

    void BuildFitSegments(Panel host, SceneLayer l)
    {
        VizSegments(host, "VisualizerFit", new (SceneFit, object)[]
        {
            (SceneFit.Cover, Loc.T("VisualizerFitCover")),
            (SceneFit.Contain, Loc.T("VisualizerFitContain")),
            (SceneFit.Stretch, Loc.T("VisualizerFitStretch")),
        }, 3, () => l.Fit, v => { l.Fit = v; SceneLayerEdited(l); }, "VisualizerFitTip");
    }

    async System.Threading.Tasks.Task ReplaceSceneImageAsync(SceneLayer l)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = LayerImageFilter, Title = Loc.T("SceneReplacePicture") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (VisualizerMediaStore.KindForFile(dialog.FileName) is not (VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif)
                || Path.GetExtension(dialog.FileName).Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("SceneImageUnsupported"));
            l.Asset = await VisualizerMediaStore.ImportFileAsync(dialog.FileName);
            SceneLayerEdited(l);
        }
        catch (Exception ex)
        {
            Log.Write("scene picture replace: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Activate();
    }

    // ------------------------------------------------------------------ text

    void BuildTextInspector(Panel host, SceneLayer l)
    {
        host.Children.Add(VizLabel("SceneText"));
        var box = MakeTextBox(true, SceneLimits.MaxTextLength);
        box.TextChanged += (_, __) =>
        {
            if (_loadingVisualizerMenu) return;
            l.Text = box.Text;
            SceneLayerEdited(l);
        };
        _dockLoaders.Add(() => { if (!box.IsKeyboardFocusWithin && box.Text != l.Text) box.Text = l.Text; });
        host.Children.Add(box);
        host.Children.Add(VizHint("VisualizerCreditsFormatHint"));

        BuildFontPicker(host, () => l.Font, font => { l.Font = font; SceneLayerEdited(l); });
        VizSlider(host, "SceneFontSize", SceneLimits.MinFontSize, 240, () => l.FontSize, v => { l.FontSize = Math.Round(v); SceneLayerEdited(l); }, Pixels);
        VizSegments(host, "VisualizerWeight", new (string, object)[]
        {
            ("Light", WeightSample(FontWeights.Light)),
            ("Normal", WeightSample(FontWeights.Normal)),
            ("Medium", WeightSample(FontWeights.Medium)),
            ("SemiBold", WeightSample(FontWeights.SemiBold)),
            ("Bold", WeightSample(FontWeights.Bold)),
        }, 5, () => l.Weight, v => { l.Weight = v; SceneLayerEdited(l); });
        VizSegments(host, "VisualizerAlign", AlignOptions(), 3, () => l.Align, v => { l.Align = v; SceneLayerEdited(l); });
        VizSegments(host, "VisualizerCase", CaseOptions(), 3, () => l.Case, v => { l.Case = v; SceneLayerEdited(l); });
        VizSwitch(host, "SceneItalic", () => l.Italic, v => { l.Italic = v; SceneLayerEdited(l); });
        DockColor(host, "VisualizerColor", () => l.Color, hex => { l.Color = hex; SceneLayerEdited(l); });
    }

    List<string>? _dockFonts;

    void BuildFontPicker(Panel host, Func<string> get, Action<string> set)
    {
        host.Children.Add(VizLabel("VisualizerLyricsFont"));
        var toggle = new Button { Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10, 7, 10, 7), Style = (Style)FindResource("SettingsAction") };
        var current = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        toggle.Content = current;
        var browser = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        var search = MakeTextBox(false, 60);
        search.Margin = new Thickness(0);
        var list = new StackPanel();
        var scroll = new ScrollViewer { MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Margin = new Thickness(0, 6, 0, 0) };
        browser.Children.Add(search);
        browser.Children.Add(scroll);

        void Fill()
        {
            _dockFonts ??= Fonts.SystemFontFamilies
                .Select(FontDisplayName)
                .Where(name => name.Length > 0 && !name.StartsWith('@'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var query = search.Text.Trim();
            list.Children.Clear();
            list.Children.Add(FontChoice(Loc.T("SceneFontDefault"), null));
            foreach (var name in _dockFonts.Where(n => query.Length == 0 || n.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Take(70))
                list.Children.Add(FontChoice(name, name));
        }

        Button FontChoice(string label, string? family)
        {
            var text = new TextBlock { Text = label, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Left };
            if (family is not null) text.FontFamily = new FontFamily(family);
            var button = new Button { Content = text, Height = 30, Padding = new Thickness(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Left, Style = (Style)FindResource("SettingsIconAction"), Width = double.NaN };
            button.Click += (_, __) =>
            {
                browser.Visibility = Visibility.Collapsed;
                set(family ?? "");
                RefreshDockValues();
            };
            return button;
        }

        toggle.Click += (_, __) =>
        {
            var open = browser.Visibility != Visibility.Visible;
            browser.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (!open) return;
            Fill();
            search.Focus();
        };
        search.TextChanged += (_, __) => { if (browser.Visibility == Visibility.Visible) Fill(); };
        _dockLoaders.Add(() => current.Text = get().Length > 0 ? get() : Loc.T("SceneFontDefault"));
        host.Children.Add(toggle);
        host.Children.Add(browser);
    }

    // ------------------------------------------------------------------ shape and spectrum

    void BuildShapeInspector(Panel host, SceneLayer l)
    {
        VizSegments(host, "SceneKindShape", new (SceneShape, object)[]
        {
            (SceneShape.Rectangle, Loc.T("SceneShapeRect")),
            (SceneShape.Ellipse, Loc.T("SceneShapeEllipse")),
            (SceneShape.Line, Loc.T("SceneShapeLine")),
        }, 3, () => l.Shape, v => { l.Shape = v; SceneLayerEdited(l); });
        DockColor(host, "VisualizerColor", () => l.Fill, hex => { l.Fill = hex; SceneLayerEdited(l); });
        VizSwitch(host, "SceneGradient", () => l.Fill2.Length > 0, on =>
        {
            l.Fill2 = on ? "#FFFFFF" : "";
            SceneLayerEdited(l);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, RebuildDock);
        });
        if (l.Fill2.Length > 0)
        {
            DockColor(host, "SceneColor2", () => l.Fill2, hex => { l.Fill2 = hex; SceneLayerEdited(l); });
            VizSlider(host, "SceneAngle", 0, 360, () => l.GradientAngle, v => { l.GradientAngle = Math.Round(v); SceneLayerEdited(l); }, Degrees);
        }
    }

    void BuildSpectrumInspector(Panel host, SceneLayer l)
    {
        VizSegments(host, "SceneSpecStyle", new (SpectrumStyle, object)[]
        {
            (SpectrumStyle.Bars, Loc.T("SceneSpecBars")),
            (SpectrumStyle.Mirror, Loc.T("SceneSpecMirror")),
            (SpectrumStyle.Circle, Loc.T("SceneSpecCircle")),
            (SpectrumStyle.Wave, Loc.T("SceneSpecWave")),
            (SpectrumStyle.Dots, Loc.T("SceneSpecDots")),
        }, 3, () => l.Spectrum, v => { l.Spectrum = v; SceneLayerEdited(l); });
        DockColor(host, "SceneColor1", () => l.Fill, hex => { l.Fill = hex; SceneLayerEdited(l); });
        DockColor(host, "SceneColor2", () => l.Fill2, hex => { l.Fill2 = hex; SceneLayerEdited(l); }, autoKey: "SceneSameColor");
        VizSlider(host, "SceneSpecBands", SceneLimits.MinBands, SceneLimits.MaxBands, () => l.Bands, v => { l.Bands = (int)Math.Round(v); SceneLayerEdited(l); }, v => Math.Round(v).ToString("0", CultureInfo.CurrentCulture));
        VizSlider(host, "SceneSpecBarWidth", 10, 100, () => l.BarRatio * 100, v => { l.BarRatio = v / 100; SceneLayerEdited(l); }, Percent);
        VizSlider(host, "SceneSpecRound", 0, 100, () => l.Roundness * 100, v => { l.Roundness = v / 100; SceneLayerEdited(l); }, Percent);
        VizSlider(host, "SceneSpecSensitivity", 20, 400, () => l.Sensitivity * 100, v => { l.Sensitivity = v / 100; SceneLayerEdited(l); }, Percent);
        VizSlider(host, "SceneSmooth", 0, 95, () => l.Smoothing * 100, v => { l.Smoothing = v / 100; SceneLayerEdited(l); }, Percent);
    }

    // ------------------------------------------------------------------ reactions

    static string SourceName(ReactionSource s) => Loc.T(s switch
    {
        ReactionSource.Bass => "SceneSrcBass",
        ReactionSource.Mid => "SceneSrcMid",
        ReactionSource.Treble => "SceneSrcTreble",
        ReactionSource.Energy => "SceneSrcEnergy",
        ReactionSource.Beat => "SceneSrcBeat",
        _ => "SceneSrcPulse",
    });

    static string TargetName(ReactionTarget t) => Loc.T(t switch
    {
        ReactionTarget.Scale => "SceneTgtScale",
        ReactionTarget.ScaleX => "SceneTgtScaleX",
        ReactionTarget.ScaleY => "SceneTgtScaleY",
        ReactionTarget.Opacity => "SceneTgtOpacity",
        ReactionTarget.OffsetX => "SceneTgtOffsetX",
        ReactionTarget.OffsetY => "SceneTgtOffsetY",
        ReactionTarget.Rotation => "SceneTgtRotation",
        ReactionTarget.Blur => "SceneTgtBlur",
        ReactionTarget.Glow => "SceneTgtGlow",
        ReactionTarget.CornerRadius => "SceneTgtCorner",
        _ => "SceneTgtShake",
    });

    static readonly ReactionTarget[] LayerReactionTargets = Enum.GetValues<ReactionTarget>();

    void BuildReactions(Panel host, List<SceneReaction> reactions, ReactionTarget[] targets, Action edited)
    {
        host.Children.Add(DockHeading("SceneSectionReactions"));
        if (reactions.Count == 0) host.Children.Add(VizHint("SceneReactNone"));
        foreach (var reaction in reactions.ToList()) host.Children.Add(BuildReactionCard(reactions, reaction, targets, edited));

        host.Children.Add(VizLabel("SceneReactQuick"));
        var presets = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 0) };
        presets.Children.Add(PresetButton("ScenePresetPulse", reactions, edited, ReactionSource.Bass, ReactionTarget.Scale, 0.18, 0.35, 0.1, left: true));
        presets.Children.Add(PresetButton("ScenePresetGlow", reactions, edited, ReactionSource.Beat, ReactionTarget.Glow, 1.2, 0.5, 0, left: false));
        presets.Children.Add(PresetButton("ScenePresetShake", reactions, edited, ReactionSource.Treble, ReactionTarget.Shake, 1.0, 0.2, 0.15, left: true));
        presets.Children.Add(PresetButton("ScenePresetSway", reactions, edited, ReactionSource.Pulse, ReactionTarget.Rotation, 0.3, 0.6, 0, left: false));
        host.Children.Add(presets);

        var add = new Button
        {
            Content = "+  " + Loc.T("SceneReactAdd"),
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(10, 8, 10, 8),
            IsEnabled = reactions.Count < SceneLimits.MaxReactionsPerLayer,
            Style = (Style)FindResource("SettingsAction"),
        };
        add.Click += (_, __) => AddReaction(reactions, new SceneReaction(), edited);
        host.Children.Add(add);
    }

    Button PresetButton(string key, List<SceneReaction> reactions, Action edited, ReactionSource source, ReactionTarget target, double amount, double smooth, double threshold, bool left)
    {
        var button = new Button
        {
            Content = Loc.T(key),
            Padding = new Thickness(6, 7, 6, 7),
            Margin = new Thickness(left ? 0 : 3, 0, left ? 3 : 0, 6),
            IsEnabled = reactions.Count < SceneLimits.MaxReactionsPerLayer,
            Style = (Style)FindResource("SettingsAction"),
        };
        button.Click += (_, __) => AddReaction(reactions, new SceneReaction { Source = source, Target = target, Amount = amount, Smooth = smooth, Threshold = threshold }, edited);
        return button;
    }

    void AddReaction(List<SceneReaction> reactions, SceneReaction reaction, Action edited)
    {
        if (reactions.Count >= SceneLimits.MaxReactionsPerLayer) return;
        reactions.Add(reaction);
        _openReaction = reaction;
        edited();
        RebuildDock();
    }

    Border BuildReactionCard(List<SceneReaction> reactions, SceneReaction r, ReactionTarget[] targets, Action edited)
    {
        var card = new Border
        {
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(10, 6, 8, 8),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "SettingsGlassFill");
        card.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");

        var body = new StackPanel { Visibility = _openReaction == r ? Visibility.Visible : Visibility.Collapsed };
        var title = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var header = new Grid { Cursor = System.Windows.Input.Cursors.Hand, Background = Brushes.Transparent, MinHeight = 28 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(title);
        var remove = SmallIcon("", "SceneReactRemove", () =>
        {
            reactions.Remove(r);
            if (_openReaction == r) _openReaction = null;
            edited();
            RebuildDock();
        });
        Grid.SetColumn(remove, 1);
        header.Children.Add(remove);
        header.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            var open = body.Visibility != Visibility.Visible;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _openReaction = open ? r : null;
            e.Handled = true;
        };

        void Changed() { edited(); RefreshDockValues(); }

        VizSegments(body, "SceneReactSource", new (ReactionSource, object)[]
        {
            (ReactionSource.Bass, Loc.T("SceneSrcBass")),
            (ReactionSource.Mid, Loc.T("SceneSrcMid")),
            (ReactionSource.Treble, Loc.T("SceneSrcTreble")),
            (ReactionSource.Energy, Loc.T("SceneSrcEnergy")),
            (ReactionSource.Beat, Loc.T("SceneSrcBeat")),
            (ReactionSource.Pulse, Loc.T("SceneSrcPulse")),
        }, 3, () => r.Source, v => { r.Source = v; Changed(); });
        VizSegments(body, "SceneReactTarget", targets.Select(t => (t, (object)TargetName(t))).ToArray(), 3, () => r.Target, v => { r.Target = v; Changed(); });
        VizSlider(body, "SceneReactAmount", -300, 300, () => r.Amount * 100, v => { r.Amount = Math.Round(v) / 100; edited(); }, Percent);
        VizSlider(body, "SceneSmooth", 0, 100, () => r.Smooth * 100, v => { r.Smooth = Math.Round(v) / 100; edited(); }, Percent);
        VizSlider(body, "SceneReactThreshold", 0, 90, () => r.Threshold * 100, v => { r.Threshold = Math.Round(v) / 100; edited(); }, Percent);
        VizSwitch(body, "SceneReactInvert", () => r.Invert, v => { r.Invert = v; edited(); });

        _dockLoaders.Add(() => title.Text = $"{SourceName(r.Source)}  →  {TargetName(r.Target)}");

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);
        card.Child = stack;
        return card;
    }
}
