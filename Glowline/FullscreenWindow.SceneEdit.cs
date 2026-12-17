using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Editing the scene on screen: select a layer, drag it, resize it from the handles,
// rotate it, nudge it with the arrow keys, and add / copy / delete / reorder layers.
public partial class FullscreenWindow
{
    enum SceneDragMode { None, Move, Resize, Rotate }

    const string StackLyrics = "#lyrics";
    const string StackCredits = "#credits";
    const double SnapDistance = 7;
    const double HandleSize = 11;

    static readonly Color EditorAccent = Color.FromRgb(0xFF, 0x9A, 0x3C);

    Grid? _selBox;
    Canvas? _selParts;
    Rectangle? _selOutline;
    Border? _rotateHandle;
    Line? _rotateStem;
    Line? _guideX;
    Line? _guideY;
    readonly List<(Border Handle, int Sx, int Sy)> _selHandles = new();

    SceneDragMode _drag;
    SceneLayer? _dragLayer;
    SceneLayer? _dragStart;
    Point _dragMouse0;
    int _dragSx, _dragSy;
    bool _dragMoved;
    DispatcherTimer? _nudgeTimer;

    internal SceneLayer? SelectedLayer =>
        _selectedLayerId is null ? null : Visualizer.Layers.FirstOrDefault(l => l.Id == _selectedLayerId);

    // The Director shows the design smaller than it is: everything drawn to be grabbed keeps its size on screen.
    double _editorScale = 1;

    // ------------------------------------------------------------------ selection overlay

    void EnsureSelectionOverlay()
    {
        if (_selBox is not null) return;
        var accent = new SolidColorBrush(EditorAccent);
        _selOutline = new Rectangle { Stroke = accent, StrokeThickness = 1.5, IsHitTestVisible = false, Fill = null };
        _selParts = new Canvas { IsHitTestVisible = true, Background = null };
        _selBox = new Grid { Visibility = Visibility.Collapsed, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform() };
        _selBox.Children.Add(_selOutline);
        _selBox.Children.Add(_selParts);
        Panel.SetZIndex(_selBox, 800);

        _rotateStem = new Line { Stroke = accent, StrokeThickness = 1.2, IsHitTestVisible = false };
        _selParts.Children.Add(_rotateStem);
        _rotateHandle = MakeHandle(Cursors.Hand, round: true);
        _selParts.Children.Add(_rotateHandle);
        WireHandle(_rotateHandle, 0, 0, rotate: true);

        for (var sy = -1; sy <= 1; sy++)
        {
            for (var sx = -1; sx <= 1; sx++)
            {
                if (sx == 0 && sy == 0) continue;
                var cursor = sx == 0 ? Cursors.SizeNS : sy == 0 ? Cursors.SizeWE : sx == sy ? Cursors.SizeNWSE : Cursors.SizeNESW;
                var handle = MakeHandle(cursor, round: false);
                _selParts.Children.Add(handle);
                _selHandles.Add((handle, sx, sy));
                WireHandle(handle, sx, sy, rotate: false);
            }
        }

        var guide = new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x8D));
        _guideX = new Line { Stroke = guide, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _guideY = new Line { Stroke = guide, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        Panel.SetZIndex(_guideX, 790);
        Panel.SetZIndex(_guideY, 790);

        VisualizerCanvas.Children.Add(_guideX);
        VisualizerCanvas.Children.Add(_guideY);
        VisualizerCanvas.Children.Add(_selBox);
    }

    static Border MakeHandle(Cursor cursor, bool round) => new()
    {
        Width = HandleSize,
        Height = HandleSize,
        Background = Brushes.White,
        BorderBrush = new SolidColorBrush(EditorAccent),
        BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(round ? HandleSize / 2 : 2.5),
        Cursor = cursor,
    };

    void WireHandle(Border handle, int sx, int sy, bool rotate)
    {
        handle.MouseLeftButtonDown += (_, e) =>
        {
            var layer = SelectedLayer;
            if (layer is null || !_visualizerEditing || layer.Locked) return;
            _drag = rotate ? SceneDragMode.Rotate : SceneDragMode.Resize;
            _dragSx = sx;
            _dragSy = sy;
            BeginSceneDrag(layer, e);
            handle.CaptureMouse();
            e.Handled = true;
        };
        handle.MouseMove += (_, e) => DragScene(e);
        handle.MouseLeftButtonUp += (_, e) => { EndSceneDrag(); handle.ReleaseMouseCapture(); e.Handled = true; };
        handle.LostMouseCapture += (_, __) => EndSceneDrag();
    }

    void WireSceneItem(SceneItem item)
    {
        item.Root.MouseLeftButtonDown += (_, e) =>
        {
            if (!_visualizerEditing || item.Layer.Locked) return;
            SelectLayer(item.Layer.Id);
            _drag = SceneDragMode.Move;
            BeginSceneDrag(item.Layer, e);
            item.Root.CaptureMouse();
            e.Handled = true;
        };
        item.Root.MouseMove += (_, e) => DragScene(e);
        item.Root.MouseLeftButtonUp += (_, e) => { EndSceneDrag(); item.Root.ReleaseMouseCapture(); e.Handled = true; };
        item.Root.LostMouseCapture += (_, __) => EndSceneDrag();
    }

    /// <summary>Puts the outline and handles on the selected layer (or hides them).</summary>
    internal void UpdateSceneSelection()
    {
        var layer = _visualizerEditing && _visualizerActive ? SelectedLayer : null;
        if (layer is null || !_scene.TryGetValue(layer.Id, out var item) || !layer.Visible)
        {
            if (_selBox is not null) _selBox.Visibility = Visibility.Collapsed;
            return;
        }
        EnsureSelectionOverlay();
        var box = _selBox!;
        var iw = item.Width > 0 ? item.Width : Math.Max(2, layer.Width * VisualizerLayer.ActualWidth);
        var ih = item.Height > 0 ? item.Height : Math.Max(2, layer.Height * VisualizerLayer.ActualHeight);
        var loop = item.Loop;
        var (left, top) = (Canvas.GetLeft(item.Root) + iw * (1 - loop.Scale) / 2 + loop.X * VisualizerLayer.ActualWidth, Canvas.GetTop(item.Root) + ih * (1 - loop.Scale) / 2 + loop.Y * VisualizerLayer.ActualHeight);
        (iw, ih) = (Math.Max(2, iw * loop.Scale), Math.Max(2, ih * loop.Scale));
        box.Width = iw;
        box.Height = ih;
        Canvas.SetLeft(box, left);
        Canvas.SetTop(box, top);
        ((RotateTransform)box.RenderTransform).Angle = layer.Rotation + loop.RotationZ;
        box.Visibility = Visibility.Visible;

        var editable = !layer.Locked;
        var size = HandleSize / _editorScale;
        _selOutline!.StrokeDashArray = editable ? null : new DoubleCollection { 4, 3 };
        _selOutline.StrokeThickness = 1.5 / _editorScale;
        foreach (var (handle, sx, sy) in _selHandles)
        {
            handle.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
            SizeHandle(handle, round: false);
            Canvas.SetLeft(handle, (sx + 1) / 2.0 * iw - size / 2);
            Canvas.SetTop(handle, (sy + 1) / 2.0 * ih - size / 2);
        }
        SizeHandle(_rotateHandle!, round: true);
        var reach = 26 / _editorScale;
        _rotateHandle!.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        _rotateStem!.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        // Above the layer, or below it when there is no room left at the top of the picture.
        var below = top < reach + size;
        Canvas.SetLeft(_rotateHandle, iw / 2 - size / 2);
        Canvas.SetTop(_rotateHandle, (below ? ih + reach : -reach) - size / 2);
        _rotateStem.X1 = _rotateStem.X2 = iw / 2;
        _rotateStem.StrokeThickness = 1.2 / _editorScale;
        _rotateStem.Y1 = below ? ih : 0;
        _rotateStem.Y2 = below ? ih + reach - size / 2 : -reach + size / 2;
        _rotateBelow = below;
    }

    bool _rotateBelow;

    void SizeHandle(Border handle, bool round)
    {
        var size = HandleSize / _editorScale;
        if (Math.Abs(handle.Width - size) < 0.01) return;
        handle.Width = handle.Height = size;
        handle.BorderThickness = new Thickness(1.5 / _editorScale);
        handle.CornerRadius = new CornerRadius(round ? size / 2 : 2.5 / _editorScale);
    }

    // ------------------------------------------------------------------ dragging

    void BeginSceneDrag(SceneLayer layer, MouseEventArgs e)
    {
        _dragLayer = layer;
        _dragStart = layer.Clone();
        _dragMouse0 = e.GetPosition(VisualizerCanvas);
        _dragMoved = false;
        BeginKeyDrag();
        CloseColorPicker();
    }

    void DragScene(MouseEventArgs e)
    {
        if (_drag == SceneDragMode.None || _dragLayer is null || _dragStart is null) return;
        var w = VisualizerCanvas.ActualWidth;
        var h = VisualizerCanvas.ActualHeight;
        if (w < 1 || h < 1) return;
        var m = e.GetPosition(VisualizerCanvas);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var s = _dragStart;
        var layer = _dragLayer;

        if (!_dragMoved)
        {
            if (Math.Abs(m.X - _dragMouse0.X) + Math.Abs(m.Y - _dragMouse0.Y) < 3) return;
            _dragMoved = true;
        }

        if (DragLayerKey(layer, m, w, h, shift))
        {
            BuilderValuesChanged();
            return;
        }
        // Its loop has it somewhere else right now: the pointer counts from its own place.
        if (_drag != SceneDragMode.Move && _scene.TryGetValue(layer.Id, out var away)) m -= new Vector(away.Loop.X * w, away.Loop.Y * h);
        switch (_drag)
        {
            case SceneDragMode.Move:
            {
                var dx = m.X - _dragMouse0.X;
                var dy = m.Y - _dragMouse0.Y;
                if (shift)
                {
                    if (Math.Abs(dx) >= Math.Abs(dy)) dy = 0; else dx = 0;
                }
                var nx = s.X + dx / w;
                var ny = s.Y + dy / h;
                double? gx = null, gy = null;
                if (alt != _snapping)
                {
                    (nx, gx) = SnapAxis(nx, s.Width, w, layer.Id, horizontal: true);
                    (ny, gy) = SnapAxis(ny, s.Height, h, layer.Id, horizontal: false);
                }
                layer.X = Math.Clamp(nx, -0.4, 1.4);
                layer.Y = Math.Clamp(ny, -0.4, 1.4);
                ShowGuides(gx, gy);
                break;
            }
            case SceneDragMode.Resize:
                ResizeLayer(layer, s, m, w, h, shift, alt);
                break;
            case SceneDragMode.Rotate:
            {
                var cx = s.X * w;
                var cy = s.Y * h;
                var angle = Math.Atan2(m.Y - cy, m.X - cx) * 180 / Math.PI + (_rotateBelow ? -90 : 90);
                if (shift) angle = Math.Round(angle / 15) * 15;
                else
                {
                    var near = Math.Round(angle / 45) * 45;
                    if (Math.Abs(angle - near) < 2.5) angle = near;
                }
                while (angle > 180) angle -= 360;
                while (angle <= -180) angle += 360;
                layer.Rotation = Math.Round(angle, 1);
                break;
            }
        }
        if (_scene.TryGetValue(layer.Id, out var dragged)) LayoutScene(dragged);
        BuilderValuesChanged();
    }

    void ResizeLayer(SceneLayer layer, SceneLayer s, Point m, double w, double h, bool shift, bool fromCenter)
    {
        var iw = s.Width * w;
        var ih = s.Height * h;
        var cx = s.X * w;
        var cy = s.Y * h;
        var theta = s.Rotation * Math.PI / 180;
        var cos = Math.Cos(theta);
        var sin = Math.Sin(theta);
        // The mouse in the layer's own (unrotated) frame, origin at its top-left corner.
        var rx = m.X - cx;
        var ry = m.Y - cy;
        var lx = rx * cos + ry * sin + iw / 2;
        var ly = -rx * sin + ry * cos + ih / 2;
        const double min = 12;

        double newW = iw, newH = ih;
        if (_dragSx != 0) newW = fromCenter ? 2 * Math.Abs(lx - iw / 2) : _dragSx > 0 ? lx : iw - lx;
        if (_dragSy != 0) newH = fromCenter ? 2 * Math.Abs(ly - ih / 2) : _dragSy > 0 ? ly : ih - ly;
        newW = Math.Max(min, newW);
        newH = Math.Max(min, newH);

        // Pictures keep their shape from the corners; Shift flips that for any layer.
        var picture = s.Kind is SceneLayerKind.Cover or SceneLayerKind.Image;
        if (_dragSx != 0 && _dragSy != 0 && (picture ^ shift))
        {
            var scale = Math.Max(newW / iw, newH / ih);
            newW = Math.Max(min, iw * scale);
            newH = Math.Max(min, ih * scale);
        }
        newW = Math.Min(newW, w * 2);
        newH = Math.Min(newH, h * 2);

        double ncx = iw / 2, ncy = ih / 2;
        if (!fromCenter)
        {
            if (_dragSx != 0) ncx = _dragSx > 0 ? newW / 2 : iw - newW / 2;
            if (_dragSy != 0) ncy = _dragSy > 0 ? newH / 2 : ih - newH / 2;
        }
        var dcx = ncx - iw / 2;
        var dcy = ncy - ih / 2;
        layer.X = (cx + dcx * cos - dcy * sin) / w;
        layer.Y = (cy + dcx * sin + dcy * cos) / h;
        layer.Width = newW / w;
        layer.Height = newH / h;
    }

    void EndSceneDrag()
    {
        if (_drag == SceneDragMode.None) return;
        var moved = _dragMoved;
        _drag = SceneDragMode.None;
        _dragLayer = null;
        _dragStart = null;
        ShowGuides(null, null);
        if (moved)
        {
            PersistVisualizer();
            BuilderValuesChanged();
        }
    }

    /// <summary>Pulls an axis toward the window's edges and center and toward other layers' edges and centers.</summary>
    (double Center, double? Guide) SnapAxis(double center, double size, double extent, string selfId, bool horizontal)
    {
        var targets = new List<double> { 0, 0.5, 1 };
        if (GuidesShown) targets.AddRange(new[] { 1 / 3.0, 2 / 3.0 });
        foreach (var other in Visualizer.Layers)
        {
            if (other.Id == selfId || !other.Visible) continue;
            var c = horizontal ? other.X : other.Y;
            var s = horizontal ? other.Width : other.Height;
            targets.Add(c - s / 2);
            targets.Add(c);
            targets.Add(c + s / 2);
        }
        var threshold = SnapDistance / _editorScale / extent;
        var best = double.MaxValue;
        double? guide = null;
        var result = center;
        foreach (var target in targets)
        {
            foreach (var offset in new[] { -size / 2, 0, size / 2 })
            {
                var line = center + offset;
                var distance = Math.Abs(line - target);
                if (distance < threshold && distance < best)
                {
                    best = distance;
                    result = target - offset;
                    guide = target;
                }
            }
        }
        return (result, guide);
    }

    void ShowGuides(double? x, double? y)
    {
        if (_guideX is null || _guideY is null) return;
        var w = VisualizerCanvas.ActualWidth;
        var h = VisualizerCanvas.ActualHeight;
        if (x is { } gx)
        {
            _guideX.X1 = _guideX.X2 = Math.Round(gx * w) + 0.5;
            _guideX.Y1 = 0;
            _guideX.Y2 = h;
            _guideX.Visibility = Visibility.Visible;
        }
        else _guideX.Visibility = Visibility.Collapsed;
        if (y is { } gy)
        {
            _guideY.Y1 = _guideY.Y2 = Math.Round(gy * h) + 0.5;
            _guideY.X1 = 0;
            _guideY.X2 = w;
            _guideY.Visibility = Visibility.Visible;
        }
        else _guideY.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ keyboard

    /// <summary>Arrow keys nudge, Delete removes, Ctrl+D copies, PageUp / PageDown reorder. Returns true when the key was used.</summary>
    internal bool HandleSceneKey(KeyEventArgs e)
    {
        if (!App.IsDirector || !_visualizerEditing || !_visualizerActive || TourActive) return false;
        // A number field in use has its own keys.
        if (Keyboard.FocusedElement is Controls.NumberField field && field.Wants(e.Key)) return false;
        if (HandleLoopKey(e)) return true;
        var layer = SelectedLayer;
        if (layer is null) return false;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down when !layer.Locked:
            {
                var w = Math.Max(1, VisualizerCanvas.ActualWidth);
                var h = Math.Max(1, VisualizerCanvas.ActualHeight);
                var step = shift ? 0.1 : ctrl ? 10 : 1;
                layer.X += e.Key == Key.Left ? -step / w : e.Key == Key.Right ? step / w : 0;
                layer.Y += e.Key == Key.Up ? -step / h : e.Key == Key.Down ? step / h : 0;
                if (_scene.TryGetValue(layer.Id, out var nudged)) LayoutScene(nudged);
                BuilderValuesChanged();
                // One undo step for a burst of key presses.
                _nudgeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
                _nudgeTimer.Tick -= NudgeDone;
                _nudgeTimer.Tick += NudgeDone;
                _nudgeTimer.Stop();
                _nudgeTimer.Start();
                return true;
            }
            case Key.Delete or Key.Back:
                DeleteSceneLayer(layer.Id);
                return true;
            case Key.D when ctrl:
                DuplicateSceneLayer(layer.Id);
                return true;
            case Key.PageUp:
                ReorderStack(layer.Id, +1);
                return true;
            case Key.PageDown:
                ReorderStack(layer.Id, -1);
                return true;
            case Key.Escape when _visualizerMenu == VisualizerMenuKind.None && !_settingsPanelOpen:
                SelectLayer(null);
                return true;
        }
        return false;
    }

    void NudgeDone(object? sender, EventArgs e)
    {
        _nudgeTimer?.Stop();
        PersistVisualizer();
    }

    // ------------------------------------------------------------------ layer operations

    internal void SelectLayer(string? id)
    {
        if (id is not null && Visualizer.Layers.All(l => l.Id != id)) id = null;
        var changed = _selectedLayerId != id || _visualizerMenu != VisualizerMenuKind.None;
        _selectedLayerId = id;
        _visualizerMenu = VisualizerMenuKind.None;
        UpdateSceneSelection();
        if (changed) BuilderSelectionChanged();
    }

    static string LayerKindName(SceneLayerKind kind) => Loc.T(LayerKindKey(kind));

    static string LayerKindKey(SceneLayerKind kind) => kind switch
    {
        SceneLayerKind.Cover => "SceneKindCover",
        SceneLayerKind.Image => "SceneKindImage",
        SceneLayerKind.Text => "SceneKindText",
        SceneLayerKind.Shape => "SceneKindShape",
        SceneLayerKind.Progress => "SceneKindProgress",
        SceneLayerKind.Particles => "SceneKindParticles",
        _ => "SceneKindSpectrum",
    };

    double NextStackOrder()
    {
        var v = Visualizer;
        var top = Math.Max(v.LyricsOrder, v.CreditsOrder);
        foreach (var layer in v.Layers) top = Math.Max(top, layer.Order);
        return top + 1;
    }

    /// <summary>Adds a layer of the given kind in the middle of the window and selects it.</summary>
    internal SceneLayer? AddSceneLayer(SceneLayerKind kind, string asset = "", double aspect = 1)
    {
        var v = Visualizer;
        if (v.Layers.Count >= SceneLimits.MaxLayers)
        {
            if (App.SnapshotMode) return null;
            System.Media.SystemSounds.Beep.Play();
            MessageBox.Show(this, Loc.F("SceneLimitReached", SceneLimits.MaxLayers), Loc.T("Designer.Error"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        var w = Math.Max(1, VisualizerCanvas.ActualWidth);
        var h = Math.Max(1, VisualizerCanvas.ActualHeight);
        var count = v.Layers.Count;
        var layer = new SceneLayer
        {
            Kind = kind,
            Order = NextStackOrder(),
            X = 0.5 + 0.02 * (count % 5),
            Y = 0.5 + 0.02 * (count % 5),
            Asset = asset,
        };
        var accent = ThemeAccentHex();
        switch (kind)
        {
            case SceneLayerKind.Cover:
                SetSquare(layer, 0.34, w, h);
                layer.CornerRadius = 0.06;
                layer.ShadowOpacity = 0.5;
                break;
            case SceneLayerKind.Image:
            {
                var longSide = 0.34 * Math.Min(w, h);
                var pw = aspect >= 1 ? longSide : longSide * aspect;
                var ph = aspect >= 1 ? longSide / aspect : longSide;
                layer.Width = pw / w;
                layer.Height = ph / h;
                break;
            }
            case SceneLayerKind.Text:
                layer.Width = 0.42;
                layer.Height = 0.12;
                layer.Text = Loc.T("SceneTextDefault");
                layer.FontSize = 64;
                break;
            case SceneLayerKind.Shape:
                SetSquare(layer, 0.24, w, h);
                layer.Fill = accent;
                layer.CornerRadius = 0.12;
                break;
            case SceneLayerKind.Spectrum:
                layer.Width = 0.56;
                layer.Height = 0.22;
                layer.Y = 0.78;
                layer.Fill = accent;
                layer.Fill2 = "#FFFFFF";
                break;
            case SceneLayerKind.Progress:
                (layer.Width, layer.Height, layer.X, layer.Y) = (0.5, 0.014, 0.5, 0.92);
                (layer.Fill, layer.Roundness) = ("#FFFFFF", 1);
                break;
            case SceneLayerKind.Particles:
                (layer.Width, layer.Height, layer.X, layer.Y) = (1, 1, 0.5, 0.5);
                // Behind everything: it covers the whole picture, and what is in front stays easy to click.
                layer.Order = Math.Max(-1000, Math.Min(v.LyricsOrder, v.Layers.Count == 0 ? 0 : v.Layers.Min(l => l.Order)) - 1);
                break;
        }
        var sameKind = v.Layers.Count(l => l.Kind == kind) + 1;
        layer.Name = sameKind == 1 ? LayerKindName(kind) : $"{LayerKindName(kind)} {sameKind}";
        v.Layers.Add(layer);
        SceneStructureChanged(layer.Id);
        return layer;
    }

    static void SetSquare(SceneLayer layer, double heightShare, double w, double h)
    {
        layer.Height = heightShare;
        layer.Width = heightShare * h / w;
    }

    string ThemeAccentHex()
    {
        var c = ThemePaletteService.Current.Accent;
        var max = Math.Max(c.R, Math.Max(c.G, c.B));
        var min = Math.Min(c.R, Math.Min(c.G, c.B));
        // The neutral interface accent is white or black: a shape of that color would vanish, so use a lively default.
        if (max - min < 40) return "#4DA3FF";
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    internal void DeleteSceneLayer(string id)
    {
        var v = Visualizer;
        var layer = v.Layers.FirstOrDefault(l => l.Id == id);
        if (layer is null) return;
        var index = v.Layers.IndexOf(layer);
        v.Layers.Remove(layer);
        var next = v.Layers.Count == 0 ? null : v.Layers[Math.Min(index, v.Layers.Count - 1)].Id;
        SceneStructureChanged(next);
    }

    internal void DuplicateSceneLayer(string id)
    {
        var v = Visualizer;
        var layer = v.Layers.FirstOrDefault(l => l.Id == id);
        if (layer is null) return;
        if (v.Layers.Count >= SceneLimits.MaxLayers)
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }
        var copy = layer.Clone();
        copy.Id = SceneLayer.NewId();
        copy.X += 0.02;
        copy.Y += 0.03;
        copy.Order = NextStackOrder();
        copy.Locked = false;
        v.Layers.Add(copy);
        SceneStructureChanged(copy.Id);
    }

    /// <summary>The whole stack from back to front: the lyrics, the credits and every layer.</summary>
    internal List<(string Key, double Order)> StackEntries()
    {
        var v = Visualizer;
        var list = new List<(string, double)> { (StackLyrics, v.LyricsOrder), (StackCredits, v.CreditsOrder) };
        list.AddRange(v.Layers.Select(l => (l.Id, l.Order)));
        // Equal orders keep their natural order (lyrics, credits, then layers as they were added).
        return list.Select((e, i) => (e, i)).OrderBy(t => t.e.Item2).ThenBy(t => t.i).Select(t => t.e).ToList();
    }

    /// <summary>Moves an element one place toward the front (+1) or the back (-1).</summary>
    internal void ReorderStack(string key, int direction)
    {
        var stack = StackEntries().Select(e => e.Key).ToList();
        var index = stack.IndexOf(key);
        var target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= stack.Count) return;
        (stack[index], stack[target]) = (stack[target], stack[index]);
        var v = Visualizer;
        for (var i = 0; i < stack.Count; i++)
        {
            if (stack[i] == StackLyrics) v.LyricsOrder = i;
            else if (stack[i] == StackCredits) v.CreditsOrder = i;
            else if (v.Layers.FirstOrDefault(l => l.Id == stack[i]) is { } layer) layer.Order = i;
        }
        ApplySceneOrder();
        PersistVisualizer();
        BuilderRefresh(structure: true);
    }

    /// <summary>After any change to the list of layers: rebuild what is shown, select, save, refresh the dock.</summary>
    internal void SceneStructureChanged(string? select)
    {
        _selectedLayerId = select;
        if (select is not null)
            _visualizerMenu = VisualizerMenuKind.None;
        SyncScene();
        UpdateSceneSelection();
        PersistVisualizer();
        BuilderRefresh(structure: true);
    }

    /// <summary>A setting of one layer changed in the dock: redraw it and save.</summary>
    internal void SceneLayerEdited(SceneLayer layer, bool restyle = true, bool persist = true)
    {
        if (_scene.TryGetValue(layer.Id, out var item))
        {
            if (restyle) StyleSceneItem(item);
            // Reactions edited in the dock must not leave stale smoothing behind.
            item.Engine.Prune(layer.Reactions);
            LayoutScene(item);
        }
        else LayoutScene();
        if (persist) PersistVisualizer();
    }

    // ------------------------------------------------------------------ pictures

    const string LayerImageFilter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.gif";

    internal async Task PickSceneImageAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = LayerImageFilter, Title = Loc.T("SceneAddImage"), Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames) await AddSceneImageAsync(file);
        Activate();
    }

    /// <summary>Copies a picture into the media folder and places it as a new layer.</summary>
    internal async Task<bool> AddSceneImageAsync(string path)
    {
        try
        {
            if (VisualizerMediaStore.KindForFile(path) is not (VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif)
                || System.IO.Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("SceneImageUnsupported"));
            var stored = await VisualizerMediaStore.ImportFileAsync(path);
            var aspect = 1.0;
            try
            {
                var resolved = VisualizerMediaStore.Resolve(stored);
                if (resolved is not null)
                {
                    var frame = BitmapFrame.Create(new Uri(resolved), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if (frame.PixelWidth > 0 && frame.PixelHeight > 0) aspect = Math.Clamp((double)frame.PixelWidth / frame.PixelHeight, 0.1, 10);
                }
            }
            catch (Exception ex)
            {
                Log.Write("scene picture size: " + ex.Message);
            }
            var layer = AddSceneLayer(SceneLayerKind.Image, stored, aspect);
            if (layer is not null) layer.Name = System.IO.Path.GetFileNameWithoutExtension(path) is { Length: > 0 } n ? Shorten(n, 40) : layer.Name;
            return layer is not null;
        }
        catch (Exception ex)
        {
            Log.Write("scene picture: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    static string Shorten(string text, int max) => text.Length <= max ? text : text[..max];
}
