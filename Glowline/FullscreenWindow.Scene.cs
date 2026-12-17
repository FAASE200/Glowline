using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering;
using Path = System.Windows.Shapes.Path;
using Glowline.Services;

namespace Glowline;

// The scene: everything the user places on the visualizer besides the lyrics and the credits.
// Each layer is one small visual tree (a root that is moved, scaled and rotated, a host that
// carries the glow, and the content), kept in step with the design's list of layers.
public partial class FullscreenWindow
{
    internal sealed class SceneItem
    {
        public required SceneLayer Layer { get; set; }
        public Grid Root { get; } = new() { Background = Brushes.Transparent, RenderTransformOrigin = new Point(0.5, 0.5) };
        public Grid Host { get; } = new();
        public ScaleTransform Scale { get; } = new(1, 1);
        public RotateTransform Rotate { get; } = new();
        public TranslateTransform Move { get; } = new();
        public BlurEffect? Blur { get; set; }
        public DropShadowEffect? Glow { get; set; }
        public Image? Picture { get; set; }
        public Border? Frame { get; set; }
        public TextBlock? Label { get; set; }
        public Shape? Figure { get; set; }
        /// <summary>What cuts the picture: it has the size of the box, whatever the size of the picture.</summary>
        public Grid? Cut { get; set; }
        /// <summary>The border of what is not a rectangle.</summary>
        public Path? Rim { get; set; }
        public SceneTextVisual? Art { get; set; }
        public ProgressVisual? Progress { get; set; }
        public ParticlesVisual? Particles { get; set; }
        /// <summary>The text has something that changes while the song plays.</summary>
        public bool LiveText { get; set; }
        /// <summary>The picture before its filter.</summary>
        public BitmapSource? Plain { get; set; }
        public string FilterKey { get; set; } = "";
        /// <summary>The frames of a moving picture after the filter, each one worked out once.</summary>
        public Dictionary<BitmapSource, BitmapSource> Filtered { get; } = new();
        public SpectrumVisual? Spectrum { get; set; }
        public TextBlock? Placeholder { get; set; }
        public Border? Backdrop { get; set; }
        public ReactionEngine Engine { get; } = new();
        public string AssetKey { get; set; } = "";
        public CancellationTokenSource? Load { get; set; }
        public List<(BitmapSource Frame, TimeSpan Delay)>? Gif { get; set; }
        public int GifIndex { get; set; }
        public double GifClock { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        // What was last applied to the visual tree, so a still layer costs nothing per frame.
        public LayerPose LastPose { get; set; }
        public bool PoseDirty { get; set; } = true;
        /// <summary>How present the layer is at this moment of the song (0 to 1).</summary>
        public double Presence { get; set; } = 1;
        public string GlowHex { get; set; } = "";
        public Color GlowColor { get; set; }
        public string ShadowHex { get; set; } = "";
        public Color ShadowColor { get; set; }
        /// <summary>Where its loop has it now.</summary>
        public LoopPose Loop { get; set; } = LoopPose.Rest;
        public string SpectrumKey { get; set; } = "";
    }

    static bool SamePose(in LayerPose a, in LayerPose b) =>
        a.ScaleX == b.ScaleX && a.ScaleY == b.ScaleY && a.OpacityAdd == b.OpacityAdd && a.OffsetX == b.OffsetX &&
        a.OffsetY == b.OffsetY && a.Rotation == b.Rotation && a.Blur == b.Blur && a.Glow == b.Glow &&
        a.CornerAdd == b.CornerAdd && a.Shake == b.Shake;

    // Decoded GIF animations in layers share a small budget; extra GIFs show their first frame.
    const int SceneMaxAnimatedGifs = 3;

    readonly Dictionary<string, SceneItem> _scene = new();
    readonly float[] _sceneBands = new float[SpectrumAnalyzer.Bands];
    BitmapSource? _sceneArt;
    double _sceneTime;
    double _sceneTextCheck;
    string _sceneTrackKey = "";
    string? _selectedLayerId;
    bool _sceneDemo;
    bool _sceneDemoForced;

    internal IReadOnlyDictionary<string, SceneItem> SceneItems => _scene;

    /// <summary>True while the scene is showing a made-up beat because nothing is playing.</summary>
    internal bool SceneIsDemo => _sceneDemo;

    // ------------------------------------------------------------------ building

    /// <summary>Brings the visual layers in line with the design's list (called after any edit).</summary>
    internal void SyncScene()
    {
        if (!_visualizerActive)
        {
            ClearScene();
            return;
        }
        ReadCoverColors();
        var layers = Visualizer.Layers;
        var alive = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            alive.Add(layer.Id);
            if (_scene.TryGetValue(layer.Id, out var existing) && existing.Layer.Kind != layer.Kind)
            {
                RemoveSceneItem(existing);
                existing = null;
            }
            if (existing is null)
            {
                existing = CreateSceneItem(layer);
                WireSceneItem(existing);
                _scene[layer.Id] = existing;
                VisualizerCanvas.Children.Add(existing.Root);
            }
            existing.Layer = layer;
            StyleSceneItem(existing);
        }
        foreach (var id in _scene.Keys.Where(k => !alive.Contains(k)).ToList())
            RemoveSceneItem(_scene[id]);
        LayoutScene();
    }

    void ClearScene()
    {
        foreach (var item in _scene.Values.ToList()) RemoveSceneItem(item);
        _scene.Clear();
    }

    void RemoveSceneItem(SceneItem item)
    {
        item.Load?.Cancel();
        item.Load?.Dispose();
        item.Load = null;
        item.Gif = null;
        VisualizerCanvas.Children.Remove(item.Root);
        _scene.Remove(item.Layer.Id);
        if (_selectedLayerId == item.Layer.Id) _selectedLayerId = null;
    }

    SceneItem CreateSceneItem(SceneLayer layer)
    {
        var item = new SceneItem { Layer = layer };
        item.Root.RenderTransform = new TransformGroup { Children = { item.Scale, item.Rotate, item.Move } };
        item.Root.Children.Add(item.Host);
        switch (layer.Kind)
        {
            case SceneLayerKind.Cover:
            case SceneLayerKind.Image:
                item.Picture = new Image
                {
                    Stretch = Stretch.UniformToFill, SnapsToDevicePixels = false, RenderTransformOrigin = new Point(0.5, 0.5),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                item.Cut = new Grid { ClipToBounds = true };
                item.Cut.Children.Add(item.Picture);
                RenderOptions.SetBitmapScalingMode(item.Picture, BitmapScalingMode.HighQuality);
                item.Placeholder = new TextBlock
                {
                    Text = "♪", Foreground = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                };
                item.Backdrop = new Border { Background = new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x90)) };
                item.Host.Children.Add(item.Backdrop);
                item.Host.Children.Add(item.Placeholder);
                item.Host.Children.Add(item.Cut);
                break;
            case SceneLayerKind.Text:
                item.Label = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                item.Host.Children.Add(item.Label);
                break;
            case SceneLayerKind.Shape:
                item.Figure = new Rectangle();
                item.Host.Children.Add(item.Figure);
                break;
            case SceneLayerKind.Spectrum:
                item.Spectrum = new SpectrumVisual { IsHitTestVisible = false };
                item.Host.Children.Add(item.Spectrum);
                break;
            case SceneLayerKind.Progress:
                item.Progress = new ProgressVisual { IsHitTestVisible = false };
                item.Host.Children.Add(item.Progress);
                break;
            case SceneLayerKind.Particles:
                item.Particles = new ParticlesVisual { IsHitTestVisible = false };
                item.Host.Children.Add(item.Particles);
                break;
        }
        item.Frame = new Border { IsHitTestVisible = false, Background = Brushes.Transparent };
        item.Host.Children.Add(item.Frame);
        return item;
    }

    static FontWeight WeightOf(string weight) => weight switch
    {
        "Light" => FontWeights.Light,
        "Normal" => FontWeights.Normal,
        "Medium" => FontWeights.Medium,
        "Bold" => FontWeights.Bold,
        "Black" => FontWeights.Black,
        _ => FontWeights.SemiBold,
    };

    // ------------------------------------------------------------------ colors

    CoverColors _coverColors = CoverColors.None;

    string FirstColor(SceneLayer l) => l.CoverColors ? _coverColors.First : l.Kind == SceneLayerKind.Text ? l.Color : l.Fill;

    string SecondColor(SceneLayer l)
    {
        var own = l.Kind == SceneLayerKind.Text ? l.Color2 : l.Fill2;
        if (!l.CoverColors) return own.Length > 0 ? own : FirstColor(l);
        // A color that fades to nothing still does.
        return own.Length == 9 ? "#" + own[1..3] + _coverColors.Second[1..] : _coverColors.Second;
    }

    /// <summary>A shadow that is a glow follows the cover with the rest; a dark one stays.</summary>
    string ShadowColorOf(SceneLayer l) => l.CoverColors && ParseColor(l.ShadowColor) is var c && c.R + c.G + c.B > 120 ? _coverColors.First : l.ShadowColor;

    static bool HasRim(SceneLayer l) => l.Shape is not (SceneShape.Rectangle or SceneShape.Line);

    /// <summary>Applies every setting that does not depend on the window size or the music.</summary>
    void StyleSceneItem(SceneItem item)
    {
        var l = item.Layer;
        item.PoseDirty = true;
        item.Root.Visibility = !l.Visible ? Visibility.Collapsed : item.Presence > 0.001 ? Visibility.Visible : Visibility.Hidden;
        item.Root.IsHitTestVisible = App.IsDirector && _visualizerEditing && !l.Locked;
        item.Root.Cursor = _visualizerEditing && !l.Locked ? Cursors.SizeAll : Cursors.Arrow;

        if (item.Frame is { } frame)
        {
            frame.BorderThickness = new Thickness(HasRim(l) ? 0 : l.BorderThickness);
            frame.BorderBrush = l.BorderThickness > 0 ? new SolidColorBrush(ParseColor(l.BorderColor)) : null;
        }

        switch (l.Kind)
        {
            case SceneLayerKind.Cover:
                item.Picture!.Stretch = l.Fit switch { SceneFit.Contain => Stretch.Uniform, SceneFit.Stretch => Stretch.Fill, _ => Stretch.UniformToFill };
                SetPicture(item, _sceneArt);
                ShowPlaceholder(item, _sceneArt is null);
                break;
            case SceneLayerKind.Image:
                item.Picture!.Stretch = l.Fit switch { SceneFit.Contain => Stretch.Uniform, SceneFit.Stretch => Stretch.Fill, _ => Stretch.UniformToFill };
                LoadSceneAsset(item);
                if (item.Plain is not null) SetPicture(item, item.Plain);
                break;
            case SceneLayerKind.Text:
                StyleSceneText(item);
                break;
            case SceneLayerKind.Shape:
                StyleSceneShape(item);
                break;
            case SceneLayerKind.Spectrum:
                break;
        }
    }

    void StyleSceneShape(SceneItem item)
    {
        var l = item.Layer;
        // The outline and the fill depend on the size, so the layout sets them.
        if (item.Figure is not Path)
        {
            if (item.Figure is not null) item.Host.Children.Remove(item.Figure);
            item.Figure = new Path { IsHitTestVisible = false };
            item.Host.Children.Insert(0, item.Figure);
        }
    }

    /// <summary>Shows a picture with its filter. The result is kept until the picture or the filter change.</summary>
    void SetPicture(SceneItem item, BitmapSource? picture)
    {
        var l = item.Layer;
        var key = l.Filter == SceneFilter.None ? "" : l.Filter is SceneFilter.Duotone or SceneFilter.Halftone ? $"{l.Filter}|{FirstColor(l)}|{SecondColor(l)}" : l.Filter.ToString();
        if (ReferenceEquals(item.Plain, picture) && key == item.FilterKey && item.Picture!.Source is not null) return;
        if (key != item.FilterKey || item.Gif is null) item.Filtered.Clear();
        (item.Plain, item.FilterKey) = (picture, key);
        if (picture is null || key.Length == 0)
        {
            item.Picture!.Source = picture;
            return;
        }
        if (!item.Filtered.TryGetValue(picture, out var done))
        {
            done = Filtered(l, picture);
            if (item.Gif is not null) item.Filtered[picture] = done;
        }
        item.Picture!.Source = done;
    }

    BitmapSource Filtered(SceneLayer l, BitmapSource picture)
    {
        if (l.Filter == SceneFilter.None) return picture;
        try
        {
            // With one color there is nothing to tell apart: it is the light one.
            var dark = l.CoverColors || l.Fill2.Length > 0 ? FirstColor(l) : "#16161D";
            return SceneFilters.Apply(picture, l.Filter, ParseColor(dark), ParseColor(SecondColor(l)));
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            Log.Write("picture filter: " + ex.Message);
            return picture;
        }
    }

    void StyleSceneText(SceneItem item)
    {
        var l = item.Layer;
        var label = item.Label!;
        var family = l.Font.Length > 0
            ? new FontFamily(l.Font + ", Segoe UI")
            : VisualizerFontFamily() ?? new FontFamily("Segoe UI Variable Display, Segoe UI");
        label.FontFamily = family;
        label.FontWeight = WeightOf(l.Weight);
        label.FontStyle = l.Italic ? FontStyles.Italic : FontStyles.Normal;
        label.Foreground = new SolidColorBrush(ParseColor(FirstColor(l)));
        label.TextAlignment = l.Align switch
        {
            VisualizerTextAlign.Left => TextAlignment.Left,
            VisualizerTextAlign.Right => TextAlignment.Right,
            _ => TextAlignment.Center,
        };
        var art = SceneTextVisual.Needed(l);
        if (art && item.Art is null)
        {
            item.Art = new SceneTextVisual { IsHitTestVisible = false };
            item.Host.Children.Insert(0, item.Art);
        }
        if (item.Art is not null) item.Art.Visibility = art ? Visibility.Visible : Visibility.Collapsed;
        label.Visibility = art ? Visibility.Collapsed : Visibility.Visible;
        item.LiveText = LiveWords.Any(w => l.Text.Contains(w, StringComparison.OrdinalIgnoreCase));
        ShowText(item, SceneText(l));
    }

    static void ShowText(SceneItem item, string text)
    {
        if (item.Label!.Text != text) item.Label.Text = text;
        if (item.Art is not null) item.Art.Text = text;
    }

    static readonly string[] LiveWords = { "{line}", "{next}", "{previous}", "{position}", "{left}", "{duration}", "{clock}", "{date}" };

    /// <summary>The words of a text that change while the song plays.</summary>
    string LiveText(string text)
    {
        if (!text.Contains('{')) return text;
        var synced = _lyrics.State == LyricsState.Synced;
        var position = _lyrics.GetAdjustedPosition();
        var at = -1;
        if (synced) for (var i = 0; i < _lines.Count && _lines[i].Time <= position; i++) at = i;
        string Line(int i) => synced && i >= 0 && i < _lines.Count ? _lines[i].Text : "";
        static string Clock(double seconds) => $"{(int)Math.Max(0, seconds) / 60}:{(int)Math.Max(0, seconds) % 60:00}";
        var now = DateTime.Now;
        foreach (var (word, value) in new (string, Func<string>)[]
        {
            ("{line}", () => Line(at)), ("{next}", () => Line(at + 1)), ("{previous}", () => Line(at - 1)), ("{position}", () => Clock(position)),
            ("{left}", () => Clock(SongDuration() - position)), ("{duration}", () => Clock(SongDuration())),
            ("{clock}", () => now.ToString("t", CultureInfo.CurrentCulture)), ("{date}", () => now.ToString("d MMMM", CultureInfo.CurrentCulture)),
        })
            if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) text = text.Replace(word, value(), StringComparison.OrdinalIgnoreCase);
        return text;
    }

    string SceneText(SceneLayer l) => CaseText(LiveText(SongText(l.Text, VisualizerTextCase.Normal)), l.Case);

    /// <summary>A text with the song's data in place of {title}, {artist} and {album}.</summary>
    string SongText(string template, VisualizerTextCase letters)
    {
        var track = App.SnapshotMode
            ? _lyrics.Track ?? _media.LastSnapshot?.Track
            : _media.LastSnapshot?.Track ?? _lyrics.Track;
        var title = track?.Title?.Trim() ?? "";
        var artist = track?.Artist?.Trim() ?? "";
        var album = track?.Album?.Trim() ?? "";
        var text = template.Replace("\\n", "\n");
        text = text.Replace("{title}", title, StringComparison.OrdinalIgnoreCase)
            .Replace("{artist}", artist, StringComparison.OrdinalIgnoreCase)
            .Replace("{album}", album, StringComparison.OrdinalIgnoreCase);
        return CaseText(text, letters);
    }

    void LoadSceneAsset(SceneItem item)
    {
        var l = item.Layer;
        var path = l.Asset.Length == 0 ? null : VisualizerMediaStore.Resolve(l.Asset);
        var key = path ?? "";
        if (key == item.AssetKey) return;
        item.AssetKey = key;
        item.Load?.Cancel();
        item.Load?.Dispose();
        item.Load = null;
        item.Gif = null;
        item.GifIndex = 0;
        item.Picture!.Source = null;
        (item.Plain, item.FilterKey) = (null, "");
        item.Filtered.Clear();
        if (path is null)
        {
            ShowPlaceholder(item, true);
            return;
        }
        ShowPlaceholder(item, false);
        var cts = new CancellationTokenSource();
        item.Load = cts;
        var gif = VisualizerMediaStore.KindForFile(path) == VisualizerBackgroundKind.Gif;
        var animate = gif && _scene.Values.Count(s => s.Gif is not null) < SceneMaxAnimatedGifs;
        var decodeWidth = (int)Math.Clamp(Math.Max(item.Width, 256) * VisualTreeHelper.GetDpi(this).DpiScaleX * 1.5, 256, 3840);
        _ = Task.Run(() =>
        {
            try
            {
                if (animate)
                {
                    var frames = DecodeGif(path, cts.Token);
                    if (frames.Count > 0) return (Frames: frames, First: (BitmapSource?)frames[0].Frame);
                }
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = decodeWidth;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                return (Frames: (List<(BitmapSource Frame, TimeSpan Delay)>?)null, First: (BitmapSource?)bmp);
            }
            catch (Exception ex)
            {
                Log.Write("scene picture: " + ex.Message);
                return (Frames: null, First: null);
            }
        }, cts.Token).ContinueWith(task =>
        {
            if (cts.IsCancellationRequested || task.IsFaulted || task.IsCanceled) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (item.Load != cts || !_scene.ContainsKey(item.Layer.Id)) return;
                var (frames, first) = task.Result;
                item.Gif = frames is { Count: > 1 } ? frames : null;
                SetPicture(item, first);
                ShowPlaceholder(item, first is null);
            });
        }, TaskScheduler.Default);
    }

    static void ShowPlaceholder(SceneItem item, bool on)
    {
        if (item.Placeholder is not null) item.Placeholder.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (item.Backdrop is not null) item.Backdrop.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The cover changed (a new song): every cover layer shows it.</summary>
    void SetSceneArt(BitmapSource art)
    {
        _sceneArt = art;
        // Only looked at when some element takes its colors from it.
        _coverColorsOf = null;
        ReadCoverColors();
        foreach (var item in _scene.Values)
        {
            if (item.Layer.CoverColors)
            {
                StyleSceneItem(item);
                LayoutScene(item);
            }
            if (item.Layer.Kind != SceneLayerKind.Cover) continue;
            SetPicture(item, art);
            ShowPlaceholder(item, false);
        }
    }

    BitmapSource? _coverColorsOf;

    void ReadCoverColors()
    {
        if (_sceneArt is null || ReferenceEquals(_coverColorsOf, _sceneArt) || !Visualizer.Layers.Any(l => l.CoverColors)) return;
        _coverColorsOf = _sceneArt;
        try
        {
            _coverColors = CoverColors.Of(_sceneArt);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            Log.Write("cover colors: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ layout

    internal void LayoutScene()
    {
        if (!_visualizerActive) return;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        var k = h / 1080.0;
        foreach (var item in _scene.Values) LayoutSceneItem(item, w, h, k);
        LayoutPictureGuides();
        ApplySceneOrder();
        UpdateSceneSelection();
    }

    /// <summary>Lays out one layer only (a drag or a slider touches one layer, not the whole scene).</summary>
    internal void LayoutScene(SceneItem item)
    {
        if (!_visualizerActive) return;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 1 || h < 1) return;
        LayoutSceneItem(item, w, h, h / 1080.0);
        UpdateSceneSelection();
    }

    void LayoutSceneItem(SceneItem item, double w, double h, double k)
    {
        {
            var l = item.Layer;
            item.PoseDirty = true;
            var iw = Math.Max(2, Math.Round(l.Width * w));
            var ih = Math.Max(2, Math.Round(l.Height * h));
            item.Width = iw;
            item.Height = ih;
            item.Root.Width = iw;
            item.Root.Height = ih;
            Canvas.SetLeft(item.Root, Math.Round(l.X * w - iw / 2));
            Canvas.SetTop(item.Root, Math.Round(l.Y * h - ih / 2));

            var radius = l.CornerRadius * Math.Min(iw, ih);
            var whole = new Rect(0, 0, iw, ih);
            if (item.Picture is not null)
            {
                item.Cut!.Clip = HasRim(l) ? SceneShapes.Of(l.Shape, whole, radius) : radius > 0.5 ? new RectangleGeometry(whole, radius, radius) : null;
                item.Picture.RenderTransform = l.FlipX ? new ScaleTransform(-1, 1) : Transform.Identity;
            }
            LayoutRim(item, iw, ih, radius);
            if (item.Frame is not null) item.Frame.CornerRadius = new CornerRadius(radius);
            if (item.Backdrop is not null)
            {
                item.Backdrop.CornerRadius = new CornerRadius(radius);
                item.Backdrop.Clip = HasRim(l) ? item.Cut?.Clip : null;
            }
            if (item.Figure is Path figure)
            {
                figure.Data = SceneShapes.Of(l.Shape, whole, radius);
                figure.Fill = SceneShapes.Fill(l, ParseColor(FirstColor(l)), ParseColor(SecondColor(l)), k);
            }
            if (item.Placeholder is not null) item.Placeholder.FontSize = Math.Min(iw, ih) * 0.3;
            if (item.Label is not null) item.Label.FontSize = Math.Max(4, l.FontSize * k);
            if (item.Art is { Visibility: Visibility.Visible } art)
                art.Configure(l, item.Label!.FontFamily, item.Label.FontWeight, ParseColor(FirstColor(l)), ParseColor(SecondColor(l)), k);
            item.Progress?.Configure(l, ParseColor(FirstColor(l)), ParseColor(SecondColor(l)), k);
            item.Particles?.Configure(l, ParseColor(FirstColor(l)), ParseColor(SecondColor(l)), k, App.LowResources);
            if (item.Spectrum is not null)
            {
                var key = $"{l.Spectrum}|{l.Bands}|{FirstColor(l)}|{SecondColor(l)}|{l.BarRatio}|{l.Roundness}|{l.Sensitivity}|{l.Smoothing}|{k:F3}";
                if (key != item.SpectrumKey)
                {
                    item.SpectrumKey = key;
                    item.Spectrum.Configure(l.Spectrum, l.Bands, ParseColor(FirstColor(l)),
                        ParseColor(SecondColor(l)), l.BarRatio, l.Roundness, l.Sensitivity, l.Smoothing, k);
                }
            }
        }
    }

    /// <summary>The border that follows a shape; a rectangle has the ordinary one.</summary>
    static void LayoutRim(SceneItem item, double w, double h, double radius)
    {
        var l = item.Layer;
        if (!HasRim(l) || l.BorderThickness <= 0)
        {
            if (item.Rim is not null) item.Rim.Visibility = Visibility.Collapsed;
            return;
        }
        if (item.Rim is null)
        {
            item.Rim = new Path { IsHitTestVisible = false, StrokeLineJoin = PenLineJoin.Round };
            item.Host.Children.Add(item.Rim);
        }
        var t = Math.Min(l.BorderThickness, Math.Min(w, h) / 2);
        item.Rim.Visibility = Visibility.Visible;
        // Inside the shape, so it never grows past its box.
        item.Rim.Data = SceneShapes.Of(l.Shape, new Rect(t / 2, t / 2, Math.Max(1, w - t), Math.Max(1, h - t)), Math.Max(0, radius - t / 2));
        item.Rim.StrokeThickness = t;
        item.Rim.Stroke = new SolidColorBrush(ParseColor(l.BorderColor));
    }

    /// <summary>Stacks layers, lyrics and credits by their order (higher is in front).</summary>
    void ApplySceneOrder()
    {
        var v = Visualizer;
        var entries = new List<(double Order, int Tie, UIElement Element)>
        {
            (v.LyricsOrder, 0, VisualizerLyricsBox),
            (v.CreditsOrder, 1, VisualizerCreditsBox),
        };
        var tie = 2;
        foreach (var item in _scene.Values.OrderBy(i => v.Layers.IndexOf(i.Layer)))
            entries.Add((item.Layer.Order, tie++, item.Root));
        var z = 1;
        foreach (var entry in entries.OrderBy(e => e.Order).ThenBy(e => e.Tie))
            Panel.SetZIndex(entry.Element, z++);
    }

    // ------------------------------------------------------------------ per frame

    static AudioFrame DemoFrame(double t)
    {
        var phase = t * 2 % 1.0; // 120 BPM
        var beat = (float)Math.Exp(-phase * 6);
        return new AudioFrame(
            Bass: 0.25f + 0.7f * beat,
            Mid: (float)(0.45 + 0.25 * Math.Sin(t * 2.3)),
            Treble: (float)(0.35 + 0.3 * Math.Abs(Math.Sin(t * 5.1))),
            Energy: 0.35f + 0.5f * beat,
            Beat: beat, Bpm: 120, Time: t);
    }

    static void FillDemoBands(double t, Span<float> bands)
    {
        var beat = (float)Math.Exp(-(t * 2 % 1.0) * 6);
        for (var i = 0; i < bands.Length; i++)
        {
            var x = i / (double)bands.Length;
            var body = 0.62 * (1 - 0.75 * x) * (0.55 + 0.45 * Math.Sin(t * 3.1 + i * 0.37));
            bands[i] = (float)Math.Clamp(body + beat * 0.4 * (1 - x), 0, 1);
        }
    }

    double _liveTextCheck;

    internal void UpdateScene(double dt)
    {
        if (!_visualizerActive) return;
        // The sample starts again when it ends.
        if (_lyrics.OnSample && _lyrics.IsPlaying && _lyrics.GetDisplayPosition() > _lyrics.Track!.DurationSeconds) _lyrics.PlaySample(true, 0);
        var backgroundReacts = BackgroundReactsOn;
        if (_scene.Count == 0 && !backgroundReacts)
        {
            UpdateBackgroundReaction(AudioFrame.Silence(), dt);
            return;
        }
        _sceneTime += dt;
        var design = App.Designs.Active;
        var calm = design.ReduceMotion;
        var sense = App.SoundSense;
        var live = App.SoundSenseOn && sense is not null && !calm;
        AdvanceLoops(dt, calm);

        // While editing nothing reacts until Play is pressed; a spectrum shows a fixed moment, so it can be seen.
        var held = _visualizerEditing && !LoopsRun;
        var frame = AudioFrame.Silence(_sceneTime);
        var bands = _sceneBands.AsSpan();
        var haveBands = false;
        if (held)
        {
            FillDemoBands(1.2, bands);
            haveBands = true;
        }
        else if (live)
        {
            frame = sense!.Frame(_sceneTime);
            // Asking for the bands is what makes them be worked out.
            foreach (var item in _scene.Values)
                if (item.Spectrum is not null)
                {
                    haveBands = sense.CopyBands(bands) > 0;
                    break;
                }
        }
        var hasSignal = haveBands || frame.Energy > 0.01f;
        _sceneDemo = false;
        if (!calm && !held && !hasSignal && (_visualizerEditing && _sceneDemoForced || _visualizerEditing && !App.SoundSenseOn || _sceneDemoForced))
        {
            frame = DemoFrame(_sceneTime);
            FillDemoBands(_sceneTime, bands);
            haveBands = true;
            _sceneDemo = true;
        }
        else if (!haveBands)
        {
            bands.Clear();
        }

        UpdateBackgroundReaction(frame, calm ? 0 : dt);
        _liveTextCheck += dt;
        var liveText = _liveTextCheck > 0.08;
        if (liveText) _liveTextCheck = 0;
        _sceneTextCheck += dt;
        if (_sceneTextCheck > 0.5)
        {
            _sceneTextCheck = 0;
            RefreshSceneText();
        }

        foreach (var item in _scene.Values)
        {
            if (item.Layer.Visible is false) continue;
            var presence = PresenceNow(item.Layer.Moments, item.Layer.Id == _selectedLayerId);
            if (presence != item.Presence)
            {
                item.Presence = presence;
                item.PoseDirty = true;
                item.Root.Visibility = presence > 0.001 ? Visibility.Visible : Visibility.Hidden;
            }
            if (presence <= 0.001) continue;
            item.Spectrum?.Feed(bands, dt);
            item.Particles?.Show(calm ? 0 : _loopTime);
            if (item.Progress is { } progress)
            {
                var length = SongDuration();
                // With nothing to measure, the editor shows how it will look.
                progress.Show(length > 0 ? _lyrics.GetAdjustedPosition() / length : _visualizerEditing ? 0.4 : 0);
            }
            if (item.LiveText && liveText) ShowText(item, SceneText(item.Layer));
            AdvanceGif(item, dt, calm);
            var pose = calm || held || item.Layer.Reactions.Count == 0
                ? LayerPose.Neutral
                : item.Engine.Evaluate(item.Layer, frame, dt);
            var loop = item.Layer.Loop?.At(_loopTime) ?? LoopPose.Rest;
            var moved = loop != item.Loop;
            if (!item.PoseDirty && !moved && SamePose(pose, item.LastPose)) continue;
            item.Loop = loop;
            ApplyPose(item, pose);
            // The frame of the selected one goes with it.
            if (moved && _visualizerEditing && item.Layer.Id == _selectedLayerId) UpdateSceneSelection();
        }
    }

    void RefreshSceneText()
    {
        var track = _media.LastSnapshot?.Track ?? _lyrics.Track;
        var key = $"{track?.Title}|{track?.Artist}|{track?.Album}";
        if (key == _sceneTrackKey) return;
        _sceneTrackKey = key;
        foreach (var item in _scene.Values)
            if (item.Layer.Kind == SceneLayerKind.Text && item.Label is not null)
                ShowText(item, SceneText(item.Layer));
    }

    void AdvanceGif(SceneItem item, double dt, bool calm)
    {
        if (item.Gif is not { Count: > 1 } frames || calm) return;
        item.GifClock += dt;
        var delay = frames[item.GifIndex].Delay.TotalSeconds;
        var moved = false;
        while (item.GifClock >= delay && delay > 0)
        {
            item.GifClock -= delay;
            item.GifIndex = (item.GifIndex + 1) % frames.Count;
            delay = frames[item.GifIndex].Delay.TotalSeconds;
            moved = true;
        }
        if (moved) SetPicture(item, frames[item.GifIndex].Frame);
    }

    void ApplyPose(SceneItem item, in LayerPose pose) => ApplyPose(item, pose, VisualizerLayer.ActualWidth, VisualizerLayer.ActualHeight);

    void ApplyPose(SceneItem item, in LayerPose pose, double w, double h)
    {
        var l = item.Layer;
        item.LastPose = pose;
        item.PoseDirty = false;
        var loop = item.Loop;
        // Turning around its own axis, a flat element gets narrow and shows the other way round.
        item.Scale.ScaleX = pose.ScaleX * loop.Scale * Math.Cos(loop.RotationY * Math.PI / 180);
        item.Scale.ScaleY = pose.ScaleY * loop.Scale * Math.Cos(loop.RotationX * Math.PI / 180);
        item.Rotate.Angle = l.Rotation + pose.Rotation + loop.RotationZ;
        var (sx, sy) = ReactionEngine.ShakeOffset(pose.Shake, _sceneTime);
        item.Move.X = (pose.OffsetX + sx + loop.X) * w;
        item.Move.Y = (pose.OffsetY + sy + loop.Y) * h;
        item.Root.Opacity = Math.Clamp(l.Opacity + pose.OpacityAdd, 0, 1) * loop.Opacity * item.Presence;

        var low = App.LowResources;
        var blur = low ? 0 : Math.Clamp(l.Blur + pose.Blur, 0, SceneLimits.MaxBlur);
        if (blur > 0.2)
        {
            if (item.Blur is null) item.Blur = new BlurEffect { RenderingBias = RenderingBias.Performance };
            if (Math.Abs(item.Blur.Radius - blur) > 0.2) item.Blur.Radius = blur;
            if (!ReferenceEquals(item.Root.Effect, item.Blur)) item.Root.Effect = item.Blur;
        }
        else if (item.Root.Effect is not null)
        {
            item.Root.Effect = null;
        }

        var shadow = low ? 0 : l.ShadowOpacity;
        var glow = low ? 0 : pose.Glow + loop.Glow;
        if (shadow > 0.01 || glow > 0.01)
        {
            item.Glow ??= new DropShadowEffect { ShadowDepth = 0, RenderingBias = RenderingBias.Performance };
            if (glow > 0.01)
            {
                var hex = l.Kind is SceneLayerKind.Cover or SceneLayerKind.Image ? "#FFFFFF" : FirstColor(l);
                if (hex != item.GlowHex)
                {
                    item.GlowHex = hex;
                    item.GlowColor = ParseColor(hex);
                }
                item.Glow.Color = item.GlowColor;
                item.Glow.BlurRadius = 8 + 40 * glow;
                item.Glow.ShadowDepth = 0;
                item.Glow.Opacity = Math.Clamp(glow, 0, 1);
            }
            else
            {
                if (ShadowColorOf(l) is var shade && shade != item.ShadowHex)
                {
                    item.ShadowHex = shade;
                    item.ShadowColor = ParseColor(shade);
                }
                item.Glow.Color = item.ShadowColor;
                item.Glow.BlurRadius = l.ShadowBlur;
                item.Glow.ShadowDepth = Math.Sqrt(l.ShadowX * l.ShadowX + l.ShadowY * l.ShadowY) * h / 1080;
                item.Glow.Direction = (Math.Atan2(-l.ShadowY, l.ShadowX) * 180 / Math.PI + 360) % 360;
                item.Glow.Opacity = shadow;
            }
            if (!ReferenceEquals(item.Host.Effect, item.Glow)) item.Host.Effect = item.Glow;
        }
        else if (item.Host.Effect is not null)
        {
            item.Host.Effect = null;
        }

        var cornerAdd = pose.CornerAdd;
        if (Math.Abs(cornerAdd) > 0.001 && item.Picture is not null && !HasRim(l))
        {
            var r = Math.Clamp(l.CornerRadius + cornerAdd, 0, 0.5) * Math.Min(item.Width, item.Height);
            item.Cut!.Clip = new RectangleGeometry(new Rect(0, 0, item.Width, item.Height), r, r);
        }
    }

    // ------------------------------------------------------------------ editing state

    /// <summary>Layers can be grabbed on screen only while the visualizer is being edited.</summary>
    internal void SetSceneEditing(bool editing)
    {
        foreach (var item in _scene.Values)
        {
            item.Root.IsHitTestVisible = editing && !item.Layer.Locked;
            item.Root.Cursor = editing && !item.Layer.Locked ? Cursors.SizeAll : Cursors.Arrow;
        }
        if (!editing) _sceneDemoForced = false;
        UpdateSceneSelection();
    }

    internal bool SceneDemoForced
    {
        get => _sceneDemoForced;
        set => _sceneDemoForced = value;
    }
}
