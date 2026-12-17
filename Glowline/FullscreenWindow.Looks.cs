using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering;
using Glowline.Services;

namespace Glowline;

// One-click looks for an element, palettes for the whole design, and the small samples that show them.
public partial class FullscreenWindow
{
    // ------------------------------------------------------------------ samples

    /// <summary>A layer drawn in a small box by the same code that draws it in the design.</summary>
    FrameworkElement LayerSample(SceneLayer layer, double w, double h, double k)
    {
        var l = layer.Clone();
        // What is measured in pixels of the screen is made small with the rest.
        (l.BorderThickness, l.ShadowBlur, l.Blur, l.Loop) = (l.BorderThickness * 0.35, l.ShadowBlur * 0.35, l.Blur * 0.2, null);
        (l.X, l.Y, l.Asset) = (0.5, 0.5, "");
        if (l.Kind == SceneLayerKind.Image) l.Kind = SceneLayerKind.Cover;
        var item = CreateSceneItem(l);
        StyleSceneItem(item);
        item.Root.IsHitTestVisible = false;
        if (item.Picture is not null)
        {
            SetPicture(item, _sceneArt ?? SampleCover());
            ShowPlaceholder(item, false);
        }
        if (item.Label is not null) ShowText(item, CaseText(l.Text, l.Case));
        LayoutSceneItem(item, w, h, k);
        if (item.Spectrum is not null)
        {
            var bands = new float[SpectrumAnalyzer.Bands];
            FillDemoBands(1.2, bands);
            for (var i = 0; i < 30; i++) item.Spectrum.Feed(bands, 0.1);
        }
        item.Progress?.Show(0.6);
        item.Particles?.Show(3);
        // The shadow falls as far as its size asks, not as the size of the box.
        ApplyPose(item, LayerPose.Neutral, w, k * 1080);
        return new Canvas { Width = w, Height = h, Children = { item.Root }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    Button SampleButton(string name, FrameworkElement sample, double height, Action click)
    {
        var button = new Button
        {
            Content = new DockPanel { Children = { Docked(new TextBlock { Text = name, FontSize = 10.5, Margin = new Thickness(2, 0, 2, 5), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }), new Border { Height = height, Child = sample, ClipToBounds = true } } },
            Padding = new Thickness(0), Margin = new Thickness(0, 0, 5, 5), ToolTip = name, Style = (Style)FindResource("SettingsAction"),
        };
        button.Click += (_, __) => click();
        return button;

        static TextBlock Docked(TextBlock text)
        {
            DockPanel.SetDock(text, Dock.Bottom);
            return text;
        }
    }

    // ------------------------------------------------------------------ looks of one element

    SceneLayer? _copiedLook;

    void BuildLooks(Panel host, SceneLayer l)
    {
        var looks = SceneLooks.For(l.Kind);
        if (looks.Count > 0)
        {
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 4, -5, 0) };
            foreach (var look in looks)
            {
                var sample = new SceneLayer { Kind = l.Kind, Width = 0.62, Height = 0.8, FontSize = 64, Text = "Aa" };
                if (l.Kind == SceneLayerKind.Text) (sample.Width, sample.Height, sample.Text) = (1, 1, look.Id == "Arch" ? "Arch" : "Aa");
                if (l.Kind == SceneLayerKind.Shape) (sample.Shape, sample.Fill) = (l.Shape, l.Fill);
                SceneLooks.Wear(sample, look);
                grid.Children.Add(SampleButton(Loc.T("Look" + look.Id), LayerSample(sample, 76, 48, 0.36), 52, () =>
                {
                    SceneLooks.Wear(l, look);
                    LookChanged(l);
                }));
            }
            host.Children.Add(grid);
        }
        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
        var copy = new Button { Content = Loc.T("LookCopy"), Padding = new Thickness(6, 6, 6, 7), Margin = new Thickness(0, 0, 3, 0), FontSize = 12, Style = (Style)FindResource("SettingsAction") };
        var paste = new Button { Content = Loc.T("LookPaste"), Padding = new Thickness(6, 6, 6, 7), Margin = new Thickness(3, 0, 0, 0), FontSize = 12, IsEnabled = _copiedLook is not null, Style = (Style)FindResource("SettingsAction") };
        copy.Click += (_, __) =>
        {
            _copiedLook = l.Clone();
            paste.IsEnabled = true;
        };
        paste.Click += (_, __) =>
        {
            if (_copiedLook is null) return;
            SceneLooks.CopyLook(_copiedLook, l);
            LookChanged(l);
        };
        row.Children.Add(copy);
        row.Children.Add(paste);
        host.Children.Add(row);
    }

    void LookChanged(SceneLayer l)
    {
        ReadCoverColors();
        SceneLayerEdited(l);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, RebuildDock);
    }

    /// <summary>Takes its colors from the cover of each song, or has its own.</summary>
    void CoverColorsSwitch(Panel host, SceneLayer l) => VizSwitch(host, "CoverColors", () => l.CoverColors, on =>
    {
        l.CoverColors = on;
        LookChanged(l);
    }, "CoverColorsTip");

    /// <summary>The shapes, as drawings to choose from.</summary>
    void BuildShapePicker(Panel host, SceneLayer l, string? label) =>
        VizSegments(host, label, Enum.GetValues<SceneShape>().Where(s => s != SceneShape.Line || l.Kind == SceneLayerKind.Shape).Select(s => (s, (object)ShapeIcon(s))).ToArray(), 6, () => l.Shape, v =>
        {
            l.Shape = v;
            SceneLayerEdited(l);
        });

    static System.Windows.Shapes.Path ShapeIcon(SceneShape shape, double size = 18)
    {
        var box = shape == SceneShape.Line ? new Rect(0, size * 0.42, size, size * 0.16) : new Rect(0, 0, size, size);
        var icon = new System.Windows.Shapes.Path { Data = SceneShapes.Of(shape, box, 1.5), Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, ToolTip = Loc.T(ShapeKey(shape)) };
        icon.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Control), 1) });
        return icon;
    }

    static string ShapeKey(SceneShape shape) => shape switch
    {
        SceneShape.Rectangle => "SceneShapeRect", SceneShape.Ellipse => "SceneShapeEllipse", SceneShape.Line => "SceneShapeLine",
        _ => "Shape" + shape,
    };

    static (T, object)[] Names<T>(string prefix) where T : struct, Enum => Enum.GetValues<T>().Select(v => (v, (object)Loc.T(prefix + v))).ToArray();

    /// <summary>The words that are replaced by the ones of the song, to put them in with a click.</summary>
    void BuildWordChips(Panel host, TextBox box)
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var word in new[] { "title", "artist", "album", "line", "next", "previous", "position", "left", "duration", "clock", "date" })
        {
            var chip = new Button { Content = Loc.T("Word" + char.ToUpperInvariant(word[0]) + word[1..]), FontSize = 11, Padding = new Thickness(7, 3, 7, 4), Margin = new Thickness(0, 0, 4, 4), Focusable = false, ToolTip = "{" + word + "}", Style = (Style)FindResource("SettingsAction") };
            chip.Click += (_, __) =>
            {
                box.SelectedText = "{" + word + "}";
                box.CaretIndex = box.SelectionStart + box.SelectionLength;
                box.Focus();
            };
            chips.Children.Add(chip);
        }
        host.Children.Add(chips);
    }

    // ------------------------------------------------------------------ colors of the whole design

    static bool TakesCoverColors(SceneLayer l) =>
        l.Kind is not (SceneLayerKind.Cover or SceneLayerKind.Image) || l.Filter is SceneFilter.Duotone or SceneFilter.Halftone;

    void BuildColorsTab(Panel host)
    {
        host.Children.Add(VizHint("ColorsHint"));
        var grid = TileGrid();
        grid.Margin = new Thickness(0, 10, 0, 0);
        foreach (var palette in ScenePalette.All) grid.Children.Add(PaletteCard(palette));
        host.Children.Add(grid);
        host.Children.Add(WideButton("ColorsSurprise", SurpriseColors));
        host.Children.Add(DockHeading("ColorsFromSong"));
        VizSwitch(host, "ColorsFollowCover", () => Visualizer.Layers.Any(TakesCoverColors) && Visualizer.Layers.Where(TakesCoverColors).All(l => l.CoverColors), on => WholeDesign(v =>
        {
            foreach (var l in v.Layers.Where(TakesCoverColors)) l.CoverColors = on;
        }));
        host.Children.Add(VizHint("ColorsFollowCoverHint"));
    }

    Button PaletteCard(ScenePalette palette)
    {
        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dots.Children.Add(new TextBlock { Text = "Aa", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ParseColor(palette.Ink)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 2) });
        foreach (var hex in new[] { palette.Main, palette.Second })
            dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 16, Height = 16, Fill = new SolidColorBrush(ParseColor(hex)), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
        var back = new Border
        {
            Background = SceneShapes.Gradient(ParseColor(palette.Back), palette.Back2.Length > 0 ? ParseColor(palette.Back2) : null, 45, radial: false),
            CornerRadius = new CornerRadius(4), Margin = new Thickness(5, 5, 5, 4), Child = dots,
        };
        return SampleButton(Loc.T("Palette" + palette.Id), back, 50, () => WholeDesign(palette.Paint));
    }

    /// <summary>Only the colors, for the small editor of Glowline.</summary>
    Button SmallPalette(ScenePalette palette)
    {
        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var hex in new[] { palette.Ink, palette.Main, palette.Second })
            dots.Children.Add(new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(ParseColor(hex)), Margin = new Thickness(2, 0, 2, 0) });
        var button = new Button
        {
            Height = 34, Padding = new Thickness(0), Margin = new Thickness(0, 0, 5, 5), Content = dots, Style = (Style)FindResource("SettingsAction"),
            Background = SceneShapes.Gradient(ParseColor(palette.Back), palette.Back2.Length > 0 ? ParseColor(palette.Back2) : null, 45, radial: false),
            ToolTip = Loc.T("SimpleColorsTip"),
        };
        button.Click += (_, __) => WholeDesign(palette.Paint);
        return button;
    }

    static readonly string[] SurpriseLooks = { "Clean", "Neon", "Gradient", "Sticker", "Retro", "Spaced" };

    /// <summary>Other colors and other letters. Undo brings the last ones back.</summary>
    void SurpriseColors() => WholeDesign(v =>
    {
        var others = ScenePalette.All.Where(p => p.Back != v.BackgroundColor).ToList();
        foreach (var l in v.Layers.Where(l => l.Kind == SceneLayerKind.Text && !l.Locked && l.FontSize >= 40))
        {
            var id = SurpriseLooks[Random.Shared.Next(SurpriseLooks.Length)];
            var (font, align) = (l.Font, l.Align);
            SceneLooks.Wear(l, SceneLooks.For(SceneLayerKind.Text).First(s => s.Id == id));
            (l.Font, l.Align) = (font, align);
        }
        others[Random.Shared.Next(others.Count)].Paint(v);
    });

    /// <summary>A change to everything at once, as one step that can be undone.</summary>
    void WholeDesign(Action<DesignVisualizer> change)
    {
        RecordVisualizerUndo();
        change(Visualizer);
        ReapplyWholeVisualizer();
        RefreshVisualizerLoaders();
    }

    // ------------------------------------------------------------------ pictures of the templates

    static readonly Dictionary<string, BitmapSource> TemplatePictures = new();

    /// <summary>Draws the templates one by one while nothing else is happening; until then they show their colors.</summary>
    void ShowTemplatePictures(Panel host)
    {
        foreach (var card in host.Children.OfType<Button>())
        {
            if (card.Tag is not (VisualizerTemplate template, Border thumb)) continue;
            card.Tag = null;
            Dispatcher.BeginInvoke(App.SnapshotMode ? DispatcherPriority.Background : DispatcherPriority.ApplicationIdle, () =>
            {
                try
                {
                    if (!TemplatePictures.TryGetValue(template.Id, out var picture))
                    {
                        // Large and then made small: blurs and shadows have the size of a screen.
                        var large = DrawDesign(template.Create(), 1280, 720, 30, 3);
                        picture = new CachedBitmap(new TransformedBitmap(large, new ScaleTransform(0.3, 0.3)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                        picture.Freeze();
                        TemplatePictures[template.Id] = picture;
                    }
                    thumb.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
                    thumb.Child = null;
                }
                catch (Exception ex)
                {
                    Log.Write($"template picture {template.Id}: {ex.Message}");
                }
            });
        }
    }
}
