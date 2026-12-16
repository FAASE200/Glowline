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
        SyncStage();
        LayoutScene();
    }

    void ClearScene()
    {
        foreach (var item in _scene.Values.ToList()) RemoveSceneItem(item);
        _scene.Clear();
        SyncStage();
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
                item.Picture = new Image { Stretch = Stretch.UniformToFill, SnapsToDevicePixels = false };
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
                item.Host.Children.Add(item.Picture);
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

    Brush FillOf(SceneLayer l, bool forShape)
    {
        var c1 = ParseColor(l.Fill);
        if (!forShape || l.Fill2.Length == 0) return new SolidColorBrush(c1);
        var c2 = ParseColor(l.Fill2);
        var radians = l.GradientAngle * Math.PI / 180;
        var dx = Math.Cos(radians) / 2;
        var dy = Math.Sin(radians) / 2;
        return new LinearGradientBrush(c1, c2, new Point(0.5 - dx, 0.5 - dy), new Point(0.5 + dx, 0.5 + dy));
    }

    /// <summary>Applies every setting that does not depend on the window size or the music.</summary>
    void StyleSceneItem(SceneItem item)
    {
        var l = item.Layer;
        item.PoseDirty = true;
        item.Root.Visibility = !l.Visible ? Visibility.Collapsed : item.Presence > 0.001 ? Visibility.Visible : Visibility.Hidden;
        item.Root.IsHitTestVisible = _visualizerEditing && !l.Locked;
        item.Root.Cursor = _visualizerEditing && !l.Locked ? Cursors.SizeAll : Cursors.Arrow;

        if (item.Frame is { } frame)
        {
            frame.BorderThickness = new Thickness(l.BorderThickness);
            frame.BorderBrush = l.BorderThickness > 0 ? new SolidColorBrush(ParseColor(l.BorderColor)) : null;
        }

        switch (l.Kind)
        {
            case SceneLayerKind.Cover:
                item.Picture!.Stretch = l.Fit switch { SceneFit.Contain => Stretch.Uniform, SceneFit.Stretch => Stretch.Fill, _ => Stretch.UniformToFill };
                item.Picture.Source = _sceneArt;
                item.Placeholder!.Visibility = _sceneArt is null ? Visibility.Visible : Visibility.Collapsed;
                break;
            case SceneLayerKind.Image:
                item.Picture!.Stretch = l.Fit switch { SceneFit.Contain => Stretch.Uniform, SceneFit.Stretch => Stretch.Fill, _ => Stretch.UniformToFill };
                LoadSceneAsset(item);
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
        var wanted = l.Shape == SceneShape.Ellipse ? typeof(Ellipse) : typeof(Rectangle);
        if (item.Figure is null || item.Figure.GetType() != wanted)
        {
            if (item.Figure is not null) item.Host.Children.Remove(item.Figure);
            item.Figure = l.Shape == SceneShape.Ellipse ? new Ellipse() : new Rectangle();
            item.Host.Children.Insert(0, item.Figure);
        }
        item.Figure.Fill = FillOf(l, forShape: true);
        item.Figure.Stroke = null;
        item.Figure.IsHitTestVisible = false;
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
        label.Foreground = new SolidColorBrush(ParseColor(l.Color));
        label.TextAlignment = l.Align switch
        {
            VisualizerTextAlign.Left => TextAlignment.Left,
            VisualizerTextAlign.Right => TextAlignment.Right,
            _ => TextAlignment.Center,
        };
        label.Text = SceneText(l);
    }

    string SceneText(SceneLayer l) => SongText(l.Text, l.Case);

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
        item.Placeholder ??= null;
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
                item.Picture!.Source = first;
                item.Gif = frames is { Count: > 1 } ? frames : null;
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
        _stage?.SetCover(art);
        _stageDirty = true;
        foreach (var item in _scene.Values)
        {
            if (item.Layer.Kind != SceneLayerKind.Cover) continue;
            item.Picture!.Source = art;
            ShowPlaceholder(item, false);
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
        LayoutStage(w, h);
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
            if (item.Picture is not null)
                item.Picture.Clip = radius > 0.5 ? new RectangleGeometry(new Rect(0, 0, iw, ih), radius, radius) : null;
            if (item.Frame is not null) item.Frame.CornerRadius = new CornerRadius(radius);
            if (item.Backdrop is not null) item.Backdrop.CornerRadius = new CornerRadius(radius);
            if (item.Figure is Rectangle rect)
            {
                rect.RadiusX = rect.RadiusY = l.Shape == SceneShape.Line ? Math.Min(iw, ih) / 2 : radius;
            }
            if (item.Placeholder is not null) item.Placeholder.FontSize = Math.Min(iw, ih) * 0.3;
            if (item.Label is not null) item.Label.FontSize = Math.Max(4, l.FontSize * k);
            if (item.Spectrum is not null)
            {
                var key = $"{l.Spectrum}|{l.Bands}|{l.Fill}|{l.Fill2}|{l.BarRatio}|{l.Roundness}|{l.Sensitivity}|{l.Smoothing}|{k:F3}";
                if (key != item.SpectrumKey)
                {
                    item.SpectrumKey = key;
                    item.Spectrum.Configure(l.Spectrum, l.Bands, ParseColor(l.Fill),
                        ParseColor(l.Fill2.Length > 0 ? l.Fill2 : l.Fill), l.BarRatio, l.Roundness, l.Sensitivity, l.Smoothing, k);
                }
            }
        }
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
        if (_stage is not null) entries.Add((v.Stage.Order, 2, _stage));
        var tie = 3;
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

    internal void UpdateScene(double dt)
    {
        if (!_visualizerActive) return;
        // The sample starts again when it ends.
        if (_lyrics.OnSample && _lyrics.IsPlaying && _lyrics.GetDisplayPosition() > _lyrics.Track!.DurationSeconds) _lyrics.PlaySample(true, 0);
        var backgroundReacts = BackgroundReactsOn;
        if (_scene.Count == 0 && !backgroundReacts && _stage is null)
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
            haveBands = sense.CopyBands(bands) > 0;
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
        _sceneTextCheck += dt;
        if (_sceneTextCheck > 0.5)
        {
            _sceneTextCheck = 0;
            RefreshSceneText();
        }
        UpdateStage(frame, dt, calm);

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
        _stageDirty = true;
        foreach (var item in _scene.Values)
            if (item.Layer.Kind == SceneLayerKind.Text && item.Label is not null)
                item.Label.Text = SceneText(item.Layer);
    }

    static void AdvanceGif(SceneItem item, double dt, bool calm)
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
        if (moved) item.Picture!.Source = frames[item.GifIndex].Frame;
    }

    void ApplyPose(SceneItem item, in LayerPose pose)
    {
        var l = item.Layer;
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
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
                var hex = l.Kind == SceneLayerKind.Text ? l.Color : l.Kind is SceneLayerKind.Shape or SceneLayerKind.Spectrum ? l.Fill : "#FFFFFF";
                if (hex != item.GlowHex)
                {
                    item.GlowHex = hex;
                    item.GlowColor = ParseColor(hex);
                }
                item.Glow.Color = item.GlowColor;
                item.Glow.BlurRadius = 8 + 40 * glow;
                item.Glow.Opacity = Math.Clamp(glow, 0, 1);
            }
            else
            {
                if (l.ShadowColor != item.ShadowHex)
                {
                    item.ShadowHex = l.ShadowColor;
                    item.ShadowColor = ParseColor(l.ShadowColor);
                }
                item.Glow.Color = item.ShadowColor;
                item.Glow.BlurRadius = l.ShadowBlur;
                item.Glow.Opacity = shadow;
            }
            if (!ReferenceEquals(item.Host.Effect, item.Glow)) item.Host.Effect = item.Glow;
        }
        else if (item.Host.Effect is not null)
        {
            item.Host.Effect = null;
        }

        var cornerAdd = pose.CornerAdd;
        if (Math.Abs(cornerAdd) > 0.001 && item.Picture is not null)
        {
            var r = Math.Clamp(l.CornerRadius + cornerAdd, 0, 0.5) * Math.Min(item.Width, item.Height);
            item.Picture.Clip = new RectangleGeometry(new Rect(0, 0, item.Width, item.Height), r, r);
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
        _stageDirty = true;
        UpdateSceneSelection();
    }

    internal bool SceneDemoForced
    {
        get => _sceneDemoForced;
        set => _sceneDemoForced = value;
    }
}
