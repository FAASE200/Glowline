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
    static string Degrees(double v) => v.ToString("0.#", CultureInfo.CurrentCulture) + "°";
    static string Pixels(double v) => v.ToString("0.#", CultureInfo.CurrentCulture) + " px";

    void BuildInspector(Panel host, SceneLayer l)
    {
        void Edited(bool restyle = true) => SceneLayerEdited(l, restyle);
        void Sized() { Edited(false); UpdateSceneSelection(); }
        _dockHasKey = false;
        BuildNameBox(host, () => l.Name, name => l.Name = name);

        Section(host, "DirectorTransform", true, body =>
        {
            VizVector(body, "DirectorPosition", -10, 110, Percent, new[] { "X", "Y" }, new Func<double>[] { () => l.X * 100, () => l.Y * 100 },
                new Action<double>[] { v => { l.X = v / 100; Edited(false); }, v => { l.Y = v / 100; Edited(false); } }, perPixel: 0.2);
            VizVector(body, "DirectorSize", 1, 200, Percent, new[] { "W", "H" }, new Func<double>[] { () => l.Width * 100, () => l.Height * 100 },
                new Action<double>[] { v => { l.Width = Math.Max(0.01, v / 100); Sized(); }, v => { l.Height = Math.Max(0.01, v / 100); Sized(); } }, perPixel: 0.2);
            VizSlider(body, "SceneRotation", -180, 180, () => l.Rotation, v => { l.Rotation = Math.Round(v, 1); Sized(); }, Degrees);
            VizSlider(body, "SceneOpacity", 0, 100, () => l.Opacity * 100, v => { l.Opacity = v / 100; Edited(false); }, Percent);
        });
        Section(host, "LookTitle", true, body => BuildLooks(body, l));
        Section(host, l.Kind is SceneLayerKind.Cover or SceneLayerKind.Image ? "DirectorPicture" : LayerKindKey(l.Kind), true, body =>
        {
            switch (l.Kind)
            {
                case SceneLayerKind.Cover:
                    BuildPictureInspector(body, l);
                    break;
                case SceneLayerKind.Image:
                    BuildPictureInspector(body, l);
                    body.Children.Add(WideButton("SceneReplacePicture", () => _ = ReplaceSceneImageAsync(l)));
                    break;
                case SceneLayerKind.Text:
                    BuildTextInspector(body, l);
                    break;
                case SceneLayerKind.Shape:
                    BuildShapeInspector(body, l);
                    break;
                case SceneLayerKind.Spectrum:
                    BuildSpectrumInspector(body, l);
                    break;
                case SceneLayerKind.Progress:
                    BuildProgressInspector(body, l);
                    break;
                case SceneLayerKind.Particles:
                    BuildParticlesInspector(body, l);
                    break;
            }
        });
        Section(host, "SceneSectionLook", false, body =>
        {
            if (l.Kind is SceneLayerKind.Cover or SceneLayerKind.Image or SceneLayerKind.Shape)
                VizSlider(body, "SceneCorners", 0, 50, () => l.CornerRadius * 100, v => { l.CornerRadius = v / 100; Edited(false); }, Percent);
            VizSlider(body, "VisualizerBackgroundBlur", 0, SceneLimits.MaxBlur, () => l.Blur, v => { l.Blur = Math.Round(v, 1); Edited(false); }, Pixels);
            VizSlider(body, "VisualizerShadow", 0, 100, () => l.ShadowOpacity * 100, v => { l.ShadowOpacity = v / 100; Edited(false); }, Percent);
            VizSlider(body, "SceneShadowSoftness", 0, 80, () => l.ShadowBlur, v => { l.ShadowBlur = Math.Round(v, 1); Edited(false); }, Pixels);
            VizVector(body, "ShadowOffset", -SceneLimits.MaxShadowOffset, SceneLimits.MaxShadowOffset, Pixels, new[] { "X", "Y" }, new Func<double>[] { () => l.ShadowX, () => l.ShadowY },
                new Action<double>[] { v => { l.ShadowX = Math.Round(v, 1); Edited(false); }, v => { l.ShadowY = Math.Round(v, 1); Edited(false); } }, perPixel: 0.3);
            DockColor(body, "SceneShadowColor", () => l.ShadowColor, hex => { l.ShadowColor = hex; Edited(false); });
            if (l.Kind is SceneLayerKind.Spectrum or SceneLayerKind.Progress or SceneLayerKind.Particles or SceneLayerKind.Text) return;
            VizSlider(body, "SceneBorder", 0, 24, () => l.BorderThickness, v => { l.BorderThickness = Math.Round(v * 2) / 2; Edited(); }, Pixels);
            DockColor(body, "SceneBorderColor", () => l.BorderColor, hex => { l.BorderColor = hex; Edited(); });
        });
        Section(host, SectionParts, false, body => BuildMoments(body, () => l.Moments, m => { l.Moments = m; SceneLayerEdited(l, restyle: false); RebuildTimeline(); }));
        Section(host, SectionMotion, false, body => BuildLoopEditor(body, l.Id));
        Section(host, "SceneSectionReactions", false, body => BuildReactions(body, l.Reactions, LayerReactionTargets, () => SceneLayerEdited(l, restyle: false)));
        BuildElementActions(host, () => DuplicateSceneLayer(l.Id), () => DeleteSceneLayer(l.Id));
    }

    // ------------------------------------------------------------------ sections that fold

    const string SectionMotion = "LoopTitle", SectionParts = "MomentTitle";
    /// <summary>Which sections the user opened or closed; the rest are as each one starts.</summary>
    readonly Dictionary<string, bool> _folds = new();

    /// <summary>The animation section: picking a key opens it.</summary>
    bool _dockMotion
    {
        get => _folds.GetValueOrDefault(SectionMotion);
        set => _folds[SectionMotion] = value;
    }

    /// <summary>A part of the inspector with a name that folds it. What is folded is not even made.</summary>
    void Section(Panel host, string key, bool open, Action<Panel> build)
    {
        open = _folds.GetValueOrDefault(key, open);
        var chevron = new TextBlock { Text = open ? "\uE70D" : "\uE76C", FontFamily = IconFontFamily, FontSize = 9, Width = 18, VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        var name = new TextBlock { Text = Loc.T(key), FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { chevron, name } };
        var header = new Border { Child = row, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, Margin = new Thickness(-6, 10, 0, 0), Padding = new Thickness(6, 7, 0, 5), BorderThickness = new Thickness(0, 1, 0, 0), Tag = key };
        header.SetResourceReference(Border.BorderBrushProperty, "SettingsLine");
        header.MouseLeftButtonUp += (_, e) =>
        {
            _folds[key] = !open;
            e.Handled = true;
            Dispatcher.BeginInvoke(RebuildDock);
        };
        host.Children.Add(header);
        if (open) build(host);
    }

    static readonly Color[] AxisColors = { Color.FromRgb(0xF2, 0x4B, 0x5E), Color.FromRgb(0x7E, 0xC2, 0x2E) };

    /// <summary>Two numbers that go together, in one row, with the colors of the axes.</summary>
    void VizVector(Panel parent, string key, double min, double max, Func<double, string> format, string[] names, Func<double>[] get, Action<double>[] set, double step = 1, double perPixel = 1, string? tipKey = null)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        for (var i = 0; i < names.Length; i++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock { Text = Loc.T(key), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        if (tipKey is not null) row.ToolTip = Loc.T(tipKey);
        row.Children.Add(label);
        for (var i = 0; i < names.Length; i++)
        {
            var (read, write) = (get[i], set[i]);
            var field = new Controls.NumberField(names[i], min, max, format, bar: false, axis: AxisColors[i]) { Step = step, PerPixel = perPixel, Margin = new Thickness(i == 0 ? 0 : 3, 4, 0, 0) };
            field.Changed += v => { if (!_loadingVisualizerMenu) write(v); };
            _visualizerLoaders.Add(() => field.Value = read());
            Grid.SetColumn(field, i + 1);
            row.Children.Add(field);
        }
        parent.Children.Add(row);
    }

    void BuildShortcuts(Panel host)
    {
        host.Children.Add(DockHeading("SceneShortcutsTitle"));
        foreach (var line in Loc.T("DirectorKeys").Split('\n'))
        {
            var parts = line.Split('|');
            if (parts.Length < 2) continue;
            var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var keys = new TextBlock { Text = parts[0], FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            var what = new TextBlock { Text = parts[1], FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            what.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
            Grid.SetColumn(what, 1);
            row.Children.Add(keys);
            row.Children.Add(what);
            host.Children.Add(row);
        }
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
        host.Children.Add(VizHint("MomentTip"));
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
        var box = MakeTextBox(false, SceneLimits.MaxNameLength);
        (box.Margin, box.FontSize, box.ToolTip) = (new Thickness(0), 12.5, Loc.T("SceneName"));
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
        BuildWordChips(host, box);

        BuildFontPicker(host, () => l.Font, font => { l.Font = font; SceneLayerEdited(l); });
        VizSlider(host, "SceneFontSize", SceneLimits.MinFontSize, 240, () => l.FontSize, v => { l.FontSize = Math.Round(v, 1); SceneLayerEdited(l); }, Pixels);
        VizSegments(host, "VisualizerWeight", new (string, object)[]
        {
            ("Light", WeightSample(FontWeights.Light)),
            ("Normal", WeightSample(FontWeights.Normal)),
            ("Medium", WeightSample(FontWeights.Medium)),
            ("SemiBold", WeightSample(FontWeights.SemiBold)),
            ("Bold", WeightSample(FontWeights.Bold)),
            ("Black", WeightSample(FontWeights.Black)),
        }, 6, () => l.Weight, v => { l.Weight = v; SceneLayerEdited(l); });
        VizSegments(host, "VisualizerAlign", AlignOptions(), 3, () => l.Align, v => { l.Align = v; SceneLayerEdited(l); });
        VizSegments(host, "VisualizerCase", CaseOptions(), 3, () => l.Case, v => { l.Case = v; SceneLayerEdited(l); });
        VizSwitch(host, "SceneItalic", () => l.Italic, v => { l.Italic = v; SceneLayerEdited(l); });
        CoverColorsSwitch(host, l);
        if (!l.CoverColors) DockColor(host, "VisualizerColor", () => l.Color, hex => { l.Color = hex; SceneLayerEdited(l); });
        VizSwitch(host, "SceneGradient", () => l.Color2.Length > 0, on =>
        {
            l.Color2 = on ? "#FF5CA8" : "";
            LookChanged(l);
        });
        if (l.Color2.Length > 0)
        {
            if (!l.CoverColors) DockColor(host, "SceneColor2", () => l.Color2, hex => { l.Color2 = hex; SceneLayerEdited(l); });
            VizSlider(host, "SceneAngle", 0, 360, () => l.GradientAngle, v => { l.GradientAngle = Math.Round(v, 1); SceneLayerEdited(l); }, Degrees);
        }
        VizSlider(host, "SceneFillOpacity", 0, 100, () => l.FillOpacity * 100, v => { l.FillOpacity = v / 100; SceneLayerEdited(l); }, Percent);
        VizSlider(host, "TextOutline", 0, SceneLimits.MaxOutline, () => l.Outline, v => { l.Outline = Math.Round(v, 1); SceneLayerEdited(l); }, Pixels);
        DockColor(host, "TextOutlineColor", () => l.OutlineColor, hex => { l.OutlineColor = hex; SceneLayerEdited(l); });
        VizSlider(host, "TextSpacing", SceneLimits.MinSpacing, SceneLimits.MaxSpacing, () => l.Spacing, v => { l.Spacing = Math.Round(v, 1); SceneLayerEdited(l); }, Pixels);
        VizSlider(host, "TextLineHeight", SceneLimits.MinLineHeight * 100, SceneLimits.MaxLineHeight * 100, () => l.LineHeight * 100, v => { l.LineHeight = Math.Round(v) / 100; SceneLayerEdited(l); }, Percent);
        VizSlider(host, "TextCurve", -SceneLimits.MaxCurve, SceneLimits.MaxCurve, () => l.Curve, v => { l.Curve = Math.Round(v); SceneLayerEdited(l); }, Degrees, "TextCurveTip");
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
        BuildShapePicker(host, l, null);
        CoverColorsSwitch(host, l);
        if (!l.CoverColors) DockColor(host, "VisualizerColor", () => l.Fill, hex => { l.Fill = hex; SceneLayerEdited(l); });
        VizSwitch(host, "SceneGradient", () => l.Fill2.Length > 0, on =>
        {
            l.Fill2 = on ? "#FFFFFF" : "";
            SceneLayerEdited(l);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, RebuildDock);
        });
        if (l.Fill2.Length > 0)
        {
            if (!l.CoverColors) DockColor(host, "SceneColor2", () => l.Fill2, hex => { l.Fill2 = hex; SceneLayerEdited(l); });
            if (l.Pattern == ScenePattern.None)
                VizSwitch(host, "SceneRadial", () => l.Radial, on => { l.Radial = on; LookChanged(l); });
        }
        if (l.Pattern != ScenePattern.None || l.Fill2.Length > 0 && !l.Radial)
            VizSlider(host, "SceneAngle", 0, 360, () => l.GradientAngle, v => { l.GradientAngle = Math.Round(v, 1); SceneLayerEdited(l); }, Degrees);
        VizSlider(host, "SceneFillOpacity", 0, 100, () => l.FillOpacity * 100, v => { l.FillOpacity = v / 100; SceneLayerEdited(l); }, Percent);
        VizSegments(host, "ScenePattern", Names<ScenePattern>("Pattern"), 3, () => l.Pattern, v => { l.Pattern = v; LookChanged(l); });
        if (l.Pattern != ScenePattern.None)
            VizSlider(host, "ScenePatternSize", SceneLimits.MinPatternSize, SceneLimits.MaxPatternSize, () => l.PatternSize, v => { l.PatternSize = Math.Round(v); SceneLayerEdited(l); }, Pixels);
    }

    void BuildPictureInspector(Panel host, SceneLayer l)
    {
        BuildFitSegments(host, l);
        BuildShapePicker(host, l, "PictureShape");
        VizSegments(host, "PictureFilter", Names<SceneFilter>("Filter"), 4, () => l.Filter, v =>
        {
            l.Filter = v;
            // Two colors that show what it does, until the user picks others.
            if (TakesCoverColors(l) && l.Fill == "#FFFFFF" && l.Fill2.Length == 0) (l.Fill, l.Fill2) = v == SceneFilter.Duotone ? ("#2A1470", "#FF8FB1") : ("#16161D", "#FFE66B");
            LookChanged(l);
        });
        if (TakesCoverColors(l))
        {
            CoverColorsSwitch(host, l);
            if (!l.CoverColors)
            {
                DockColor(host, "FilterDark", () => l.Fill, hex => { l.Fill = hex; SceneLayerEdited(l); });
                DockColor(host, "FilterLight", () => l.Fill2, hex => { l.Fill2 = hex; SceneLayerEdited(l); });
            }
        }
        VizSwitch(host, "PictureFlip", () => l.FlipX, on => { l.FlipX = on; SceneLayerEdited(l); });
    }

    void BuildProgressInspector(Panel host, SceneLayer l)
    {
        VizSegments(host, "SceneSpecStyle", Names<ProgressStyle>("Progress"), 4, () => l.Progress, v =>
        {
            l.Progress = v;
            // A ring needs the room of a square, and a bar does not.
            var ratio = VisualizerCanvas.ActualHeight / Math.Max(1, VisualizerCanvas.ActualWidth);
            if (v == ProgressStyle.Ring && l.Height < 0.1) (l.Height, l.Width, l.BarRatio, l.Y) = (0.4, 0.4 * ratio, 0.12, 0.5);
            else if (v != ProgressStyle.Ring && l.Height > 0.2) (l.Height, l.Width, l.BarRatio) = (0.02, 0.5, 0.7);
            UpdateSceneSelection();
            LookChanged(l);
        });
        CoverColorsSwitch(host, l);
        if (!l.CoverColors)
        {
            DockColor(host, "ProgressPlayed", () => l.Fill, hex => { l.Fill = hex; SceneLayerEdited(l); });
            DockColor(host, "ProgressLeft", () => l.Fill2, hex => { l.Fill2 = hex; SceneLayerEdited(l); }, autoKey: "SceneSameColor");
        }
        if (l.Progress == ProgressStyle.Blocks)
            VizSlider(host, "SceneSpecBands", SceneLimits.MinBands, SceneLimits.MaxBands, () => l.Bands, v => { l.Bands = (int)Math.Round(v); SceneLayerEdited(l); }, v => Math.Round(v).ToString("0", CultureInfo.CurrentCulture));
        if (l.Progress is ProgressStyle.Blocks or ProgressStyle.Ring)
            VizSlider(host, "ProgressThickness", 10, 100, () => l.BarRatio * 100, v => { l.BarRatio = v / 100; SceneLayerEdited(l); }, Percent);
        VizSlider(host, "SceneSpecRound", 0, 100, () => l.Roundness * 100, v => { l.Roundness = v / 100; SceneLayerEdited(l); }, Percent);
    }

    void BuildParticlesInspector(Panel host, SceneLayer l)
    {
        VizSegments(host, "SceneSpecStyle", Names<ParticleStyle>("Particles"), 3, () => l.Particles, v => { l.Particles = v; SceneLayerEdited(l); });
        CoverColorsSwitch(host, l);
        if (!l.CoverColors)
        {
            DockColor(host, "SceneColor1", () => l.Fill, hex => { l.Fill = hex; SceneLayerEdited(l); });
            DockColor(host, "SceneColor2", () => l.Fill2, hex => { l.Fill2 = hex; SceneLayerEdited(l); }, autoKey: "SceneSameColor");
        }
        VizSlider(host, "ParticlesCount", SceneLimits.MinParticles, SceneLimits.MaxParticles, () => l.Count, v => { l.Count = (int)Math.Round(v); SceneLayerEdited(l); }, v => Math.Round(v).ToString("0", CultureInfo.CurrentCulture));
        VizSlider(host, "DirectorSize", SceneLimits.MinParticleSize, SceneLimits.MaxParticleSize, () => l.Size, v => { l.Size = Math.Round(v, 1); SceneLayerEdited(l); }, Pixels);
        VizSlider(host, "ParticlesSpeed", SceneLimits.MinParticleSpeed * 100, SceneLimits.MaxParticleSpeed * 100, () => l.Speed * 100, v => { l.Speed = v / 100; SceneLayerEdited(l); }, Percent);
        host.Children.Add(VizHint("ParticlesHint"));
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
            (SpectrumStyle.Area, Loc.T("SceneSpecArea")),
            (SpectrumStyle.Blocks, Loc.T("SceneSpecBlocks")),
            (SpectrumStyle.Rays, Loc.T("SceneSpecRays")),
        }, 4, () => l.Spectrum, v => { l.Spectrum = v; SceneLayerEdited(l); });
        CoverColorsSwitch(host, l);
        if (!l.CoverColors)
        {
            DockColor(host, "SceneColor1", () => l.Fill, hex => { l.Fill = hex; SceneLayerEdited(l); });
            DockColor(host, "SceneColor2", () => l.Fill2, hex => { l.Fill2 = hex; SceneLayerEdited(l); }, autoKey: "SceneSameColor");
        }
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
            CornerRadius = new CornerRadius(5),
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
        VizSlider(body, "SceneReactAmount", -300, 300, () => r.Amount * 100, v => { r.Amount = Math.Round(v, 1) / 100; edited(); }, Percent);
        VizSlider(body, "SceneSmooth", 0, 100, () => r.Smooth * 100, v => { r.Smooth = Math.Round(v, 1) / 100; edited(); }, Percent);
        VizSlider(body, "SceneReactThreshold", 0, 90, () => r.Threshold * 100, v => { r.Threshold = Math.Round(v, 1) / 100; edited(); }, Percent);
        VizSwitch(body, "SceneReactInvert", () => r.Invert, v => { r.Invert = v; edited(); });

        _dockLoaders.Add(() => title.Text = $"{SourceName(r.Source)}  →  {TargetName(r.Target)}");

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);
        card.Child = stack;
        return card;
    }
}
