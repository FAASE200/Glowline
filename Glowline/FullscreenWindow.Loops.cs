using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The loops: animations that repeat on a clock of their own, with keys, on flat layers, 3D objects and the 3D camera.
// With a key in use the clock waits at it, and moving the element on the picture changes that key instead of its place.
public partial class FullscreenWindow
{
    /// <summary>The clock every loop runs on.</summary>
    double _loopTime;
    /// <summary>Everything stands still (only while editing, and the way the Director starts): nothing moves until Play.</summary>
    bool _loopHeld = true;
    /// <summary>The moment of the key being edited, in the loop of what is selected.</summary>
    double? _keyAt;

    bool LoopsRun => !_visualizerEditing || !_loopHeld && SelectedLoopKey is null;

    bool AnyLoop => Visualizer.Layers.Any(l => l is { Visible: true, Loop: not null }) || Stage is { HasObjects: true, Visible: true } s && (s.CameraLoop is not null || s.Objects.Any(o => o.Loop is not null));

    string? SelectedElement => _cameraSelected ? RowCamera : _selectedStageId ?? _selectedLayerId;

    LoopAnimation? LoopOf(string? key) => key is null ? null : key == RowCamera ? Stage.CameraLoop
        : Stage.Objects.FirstOrDefault(o => o.Id == key)?.Loop ?? Visualizer.Layers.FirstOrDefault(l => l.Id == key)?.Loop;

    LoopAnimation? SelectedLoop => LoopOf(SelectedElement);

    LoopKey? SelectedLoopKey => _visualizerEditing && _keyAt is { } at ? SelectedLoop?.Keys.FirstOrDefault(k => Math.Abs(k.At - at) < 1e-6) : null;

    void AdvanceLoops(double dt, bool calm)
    {
        // What is being dragged holds still, so it stays under the pointer.
        if (!calm && LoopsRun && _drag == SceneDragMode.None && _handling is null) _loopTime += dt;
    }

    void SetLoop(string key, LoopAnimation? loop)
    {
        if (key == RowCamera) Stage.CameraLoop = loop;
        else if (Stage.Objects.FirstOrDefault(o => o.Id == key) is { } o) o.Loop = loop;
        else if (Visualizer.Layers.FirstOrDefault(l => l.Id == key) is { } layer) layer.Loop = loop;
        _keyAt = null;
        // What was just chosen plays, to see it; Play stops it.
        if (loop is not null) _loopHeld = false;
        LoopEdited(key);
        BuilderRefresh(structure: true);
    }

    /// <summary>A loop changed: what it moves is drawn again, and saved once the change is over.</summary>
    void LoopEdited(string key, bool persist = true)
    {
        _stageDirty = true;
        if (_scene.TryGetValue(key, out var item)) item.PoseDirty = true;
        if (persist) PersistVisualizer();
    }

    void ToggleLoops()
    {
        if (LoopsRun) _loopHeld = true;
        else
        {
            _loopHeld = false;
            if (_keyAt is not null)
            {
                _keyAt = null;
                KeyChanged();
            }
        }
        MotionChanged();
    }

    /// <summary>Play was pressed, or let go: the button says it and everything takes its place.</summary>
    void MotionChanged()
    {
        // With no music the sample plays along, and waits in its place after.
        if (LoopsRun != _lyrics.IsPlaying) _lyrics.PlaySample(LoopsRun, LoopsRun ? null : SampleSong.Rest);
        _stageDirty = true;
        foreach (var item in _scene.Values) item.PoseDirty = true;
        if (!_directorOpen) return;
        DirectorMotionIcon.Playing = LoopsRun;
        DirectorMotionText.Text = Loc.T(LoopsRun ? "MotionStop" : "MotionPlay");
    }

    /// <summary>Takes every animation and reaction out of the 3D scene.</summary>
    void StopAllMotion()
    {
        Stage.StopMotion();
        (_keyAt, _loopHeld) = (null, true);
        StageEdited();
        MotionChanged();
        BuilderRefresh(structure: true);
    }

    void GoToMoment(LoopAnimation loop, double at)
    {
        // The very end of a loop is its start again: stop right before it.
        _loopTime = loop.TimeAt(loop.Mode == LoopMode.Repeat ? Math.Min(at, 0.99999) : at, _loopTime);
        _stageDirty = true;
    }

    /// <summary>Another key is in use, or none: the diamonds and the inspector follow.</summary>
    void KeyChanged()
    {
        UpdateKeyInRows();
        var wants = SelectedLoopKey is not null;
        if (wants != _dockHasKey)
        {
            if (wants && !_cameraSelected) _dockMotion = true;
            RebuildDock();
            if (wants) ShowKeyEditor();
        }
        else BuilderValuesChanged();
    }

    bool _dockHasKey;
    FrameworkElement? _dockKey;

    /// <summary>Scrolls the inspector to the values of the key that was just picked.</summary>
    void ShowKeyEditor()
    {
        if (_dockKey is not { } heading || !DirectorInspectorBody.IsAncestorOf(heading)) return;
        DirectorInspectorScroll.ScrollToVerticalOffset(DirectorInspectorScroll.VerticalOffset + heading.TransformToAncestor(DirectorInspectorScroll).Transform(new Point()).Y - 6);
    }

    void SelectLoopKey(string row, LoopKey key)
    {
        SelectRow(row);
        if (LoopOf(row) is not { } loop) return;
        _keyAt = key.At;
        GoToMoment(loop, key.At);
        KeyChanged();
    }

    void AddLoopKeyHere()
    {
        if (SelectedElement is { } key && LoopOf(key) is { } loop) AddLoopKey(key, loop.Phase(_loopTime));
    }

    void AddLoopKey(string row, double at)
    {
        if (LoopOf(row) is not { } loop) return;
        var key = loop.KeyAt(at);
        LoopEdited(row);
        SelectLoopKey(row, key);
    }

    bool DeleteLoopKey()
    {
        if (SelectedElement is not { } row || SelectedLoopKey is not { } key || SelectedLoop is not { } loop) return false;
        // Without keys there is no loop; the last one stays until the loop itself is switched off.
        if (loop.Keys.Count < 2) return true;
        loop.Keys.Remove(key);
        _keyAt = null;
        LoopEdited(row);
        KeyChanged();
        return true;
    }

    // ------------------------------------------------------------------ on the picture

    LoopKey? _keyDragStart;

    /// <summary>The key in use before a drag, or null when the element itself is moved.</summary>
    void BeginKeyDrag() => _keyDragStart = SelectedLoopKey?.Clone();

    /// <summary>Moves, sizes or turns the key of a flat layer. False when no key is in use.</summary>
    bool DragLayerKey(SceneLayer layer, Point m, double w, double h, bool shift)
    {
        if (_keyDragStart is not { } from || SelectedLoopKey is not { } key) return false;
        var center = new Point((layer.X + from.X) * w, (layer.Y + from.Y) * h);
        switch (_drag)
        {
            case SceneDragMode.Move:
                var (dx, dy) = ((m.X - _dragMouse0.X) / w, (m.Y - _dragMouse0.Y) / h);
                if (shift)
                {
                    if (Math.Abs(dx * w) >= Math.Abs(dy * h)) dy = 0; else dx = 0;
                }
                (key.X, key.Y) = (Math.Round(LoopLimits.Offset.Clamp(from.X + dx), 4), Math.Round(LoopLimits.Offset.Clamp(from.Y + dy), 4));
                break;
            case SceneDragMode.Resize:
                var before = (_dragMouse0 - center).Length;
                if (before > 1) key.Scale = Math.Round(LoopLimits.Scale.Clamp(from.Scale * (m - center).Length / before), 3);
                break;
            case SceneDragMode.Rotate:
                double Angle(Point p) => Math.Atan2(p.Y - center.Y, p.X - center.X) * 180 / Math.PI;
                var turned = Around(Angle(m) - Angle(_dragMouse0));
                key.RotationZ = shift ? Math.Round((from.RotationZ + turned) / 15) * 15 : Math.Round(from.RotationZ + turned, 1);
                break;
        }
        LoopEdited(layer.Id, persist: false);
        return true;
    }

    /// <summary>The same for a 3D object. <paramref name="moved"/> is how far the pointer went on the stage.</summary>
    bool DragStageKey(Vector3 moved, double size, double turnX, double turnY, double turnZ)
    {
        if (_keyDragStart is not { } from || SelectedLoopKey is not { } key) return false;
        (key.X, key.Y, key.Z) = (Math.Round(LoopLimits.Offset.Clamp(from.X + moved.X), 3), Math.Round(LoopLimits.Offset.Clamp(from.Y + moved.Y), 3), Math.Round(LoopLimits.Offset.Clamp(from.Z + moved.Z), 3));
        key.Scale = Math.Round(LoopLimits.Scale.Clamp(from.Scale * size), 3);
        (key.RotationX, key.RotationY, key.RotationZ) = (Math.Round(from.RotationX + turnX, 1), Math.Round(from.RotationY + turnY, 1), Math.Round(from.RotationZ + turnZ, 1));
        _stageDirty = true;
        return true;
    }

    /// <summary>The keyboard while a key is in use: arrows move it, Delete removes it, Escape leaves it.</summary>
    bool HandleLoopKey(KeyEventArgs e)
    {
        if (SelectedLoopKey is not { } key || SelectedElement is not { } row) return false;
        switch (e.Key)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down when _scene.ContainsKey(row) || _cameraSelected:
                var (fine, big) = (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                var flat = _scene.ContainsKey(row);
                var step = (flat ? 0.002 : 0.05) * (fine ? 0.1 : big ? 10 : 1);
                if (e.Key is Key.Left or Key.Right) key.X = Math.Round(LoopLimits.Offset.Clamp(key.X + (e.Key == Key.Left ? -step : step)), 4);
                else key.Y = Math.Round(LoopLimits.Offset.Clamp(key.Y + (e.Key == Key.Up == flat ? -step : step)), 4);
                LoopEdited(row);
                BuilderValuesChanged();
                return true;
            case Key.Delete or Key.Back:
                return DeleteLoopKey();
            case Key.Escape:
                _keyAt = null;
                _loopHeld = true;
                KeyChanged();
                MotionChanged();
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ inspector

    enum LoopOwner { Layer, Object, Camera }

    static string PresetName(LoopPreset preset) => Loc.T("LoopPreset" + preset);
    static string EaseName(LoopEase ease) => Loc.T("LoopEase" + ease);

    // In a small window the inspector is narrow and three names in a row would be cut.
    int _dockColumns;
    int DockColumns => VisualizerLayer.ActualWidth < 1560 ? 2 : 3;

    /// <summary>The loop of what is selected: ready-made ones, its length, and every value of the key in use.</summary>
    void BuildLoopEditor(Panel host, string row, LoopOwner owner)
    {
        _dockHasKey = false;
        var loop = LoopOf(row);
        LoopAnimation Ready(LoopPreset preset) => owner == LoopOwner.Camera ? CameraLoop(preset) : LoopAnimation.Create(preset, flat: owner == LoopOwner.Layer);
        VizSwitch(host, "LoopOn", () => LoopOf(row) is not null, on =>
        {
            // The switch is inside what is about to be rebuilt.
            Dispatcher.BeginInvoke(() => SetLoop(row, on ? Ready(owner == LoopOwner.Camera ? LoopPreset.Swing : LoopPreset.Float) : null));
        }, "LoopOnTip");
        if (loop is null)
        {
            host.Children.Add(VizHint("LoopHint"));
            return;
        }

        host.Children.Add(VizLabel("LoopPresets", "LoopPresetsTip"));
        var ready = new System.Windows.Controls.Primitives.UniformGrid { Columns = DockColumns, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var preset in owner == LoopOwner.Camera ? CameraPresets : Enum.GetValues<LoopPreset>())
        {
            var button = new Button { Content = PresetName(preset), Padding = new Thickness(4, 6, 4, 6), Margin = new Thickness(0, 0, 4, 4), FontSize = 11.5, Style = (Style)FindResource("SettingsAction") };
            button.Click += (_, __) => SetLoop(row, Ready(preset));
            ready.Children.Add(button);
        }
        host.Children.Add(ready);

        static string Seconds(double v) => (v / 100).ToString("0.0#", CultureInfo.CurrentCulture) + " s";
        VizSlider(host, "LoopLength", 20, 3000, () => loop.Seconds * 100, v => { loop.Seconds = LoopLimits.Seconds.Clamp(Math.Round(v / 5) / 20); LoopEdited(row); _timeline.Fit(); RedrawTimeline(); }, Seconds);
        VizSegments(host, "LoopModeTitle", new (LoopMode, object)[] { (LoopMode.Repeat, Loc.T("LoopRepeat")), (LoopMode.PingPong, Loc.T("LoopPingPong")) }, 2,
            () => loop.Mode, v => { loop.Mode = v; LoopEdited(row); }, "LoopModeTip");
        VizSlider(host, "LoopShift", 0, 100, () => loop.Shift * 100, v => { loop.Shift = Math.Round(v, 1) / 100; LoopEdited(row); }, Percent, "LoopShiftTip");

        host.Children.Add(_dockKey = DockHeading("LoopKeyTitle"));
        if (SelectedLoopKey is null || SelectedElement != row)
        {
            host.Children.Add(VizHint("LoopKeyHint"));
            var steps = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
            void Step(string key, Action click)
            {
                var button = new Button { Content = Loc.T(key), Padding = new Thickness(6, 7, 6, 7), Margin = new Thickness(0, 0, 4, 0), FontSize = 11.5, Style = (Style)FindResource("SettingsAction") };
                button.Click += (_, __) => click();
                steps.Children.Add(button);
            }
            Step("LoopKeyFirst", () => SelectLoopKey(row, loop.Keys[0]));
            Step("LoopKeyAdd", AddLoopKeyHere);
            host.Children.Add(steps);
            return;
        }

        _dockHasKey = true;
        // Looked up each time: picking another diamond only refreshes the values.
        LoopKey Key() => SelectedLoopKey ?? loop.Keys[0];
        void Change(Action<LoopKey> edit)
        {
            edit(Key());
            LoopEdited(row);
        }
        var place = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 6, 0, 2) };
        place.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        _dockLoaders.Add(() => place.Text = Loc.F("LoopKeyPlace", loop.Keys.IndexOf(Key()) + 1, loop.Keys.Count, (Key().At * loop.Seconds).ToString("0.00", CultureInfo.CurrentCulture)));
        host.Children.Add(place);
        var walk = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (key, by) in new[] { ("LoopKeyPrevious", -1), ("LoopKeyNext", 1) })
        {
            var button = new Button { Content = Loc.T(key), Padding = new Thickness(6, 6, 6, 6), Margin = new Thickness(0, 0, 4, 0), FontSize = 11.5, Style = (Style)FindResource("SettingsAction") };
            button.Click += (_, __) => SelectLoopKey(row, loop.Keys[(loop.Keys.IndexOf(Key()) + by + loop.Keys.Count) % loop.Keys.Count]);
            walk.Children.Add(button);
        }
        host.Children.Add(walk);

        VizSegments(host, "LoopEase", Enum.GetValues<LoopEase>().Select(e => (e, (object)EaseName(e))).ToArray(), DockColumns, () => Key().Ease, v => Change(k => k.Ease = v), "LoopEaseTip");
        if (owner == LoopOwner.Layer)
        {
            VizSlider(host, "LoopMoveX", -120, 120, () => Key().X * 100, v => Change(k => k.X = v / 100), Percent);
            VizSlider(host, "LoopMoveY", -120, 120, () => Key().Y * 100, v => Change(k => k.Y = v / 100), Percent);
            VizSlider(host, "SceneRotation", -720, 720, () => Key().RotationZ, v => Change(k => k.RotationZ = Math.Round(v, 1)), Degrees);
            VizSlider(host, "LoopFlipY", -720, 720, () => Key().RotationY, v => Change(k => k.RotationY = Math.Round(v, 1)), Degrees);
            VizSlider(host, "LoopFlipX", -720, 720, () => Key().RotationX, v => Change(k => k.RotationX = Math.Round(v, 1)), Degrees);
        }
        else
        {
            VizSlider(host, "LoopMoveX", -800, 800, () => Key().X * 100, v => Change(k => k.X = Math.Round(v, 1) / 100), Units);
            VizSlider(host, "LoopMoveY", -800, 800, () => Key().Y * 100, v => Change(k => k.Y = Math.Round(v, 1) / 100), Units);
            VizSlider(host, "LoopMoveZ", -800, 800, () => Key().Z * 100, v => Change(k => k.Z = Math.Round(v, 1) / 100), Units);
            var camera = owner == LoopOwner.Camera;
            VizSlider(host, camera ? "StageYaw" : "StageTurnY", -720, 720, () => Key().RotationY, v => Change(k => k.RotationY = Math.Round(v, 1)), Degrees);
            VizSlider(host, camera ? "StagePitch" : "StageTurnX", camera ? -90 : -720, camera ? 90 : 720, () => Key().RotationX, v => Change(k => k.RotationX = Math.Round(v, 1)), Degrees);
            if (!camera) VizSlider(host, "StageTurnZ", -720, 720, () => Key().RotationZ, v => Change(k => k.RotationZ = Math.Round(v, 1)), Degrees);
        }
        VizSlider(host, owner == LoopOwner.Camera ? "LoopCloser" : "SceneFontSize", 5, 400, () => Key().Scale * 100, v => Change(k => k.Scale = Math.Round(v, 1) / 100), Percent);
        if (owner != LoopOwner.Camera)
        {
            VizSlider(host, "SceneOpacity", 0, 100, () => Key().Opacity * 100, v => Change(k => k.Opacity = Math.Round(v, 1) / 100), Percent);
            VizSlider(host, "StageGlow", 0, 400, () => Key().Glow * 100, v => Change(k => k.Glow = Math.Round(v, 1) / 100), Percent);
        }
        var delete = new Button
        {
            Content = Loc.T("LoopKeyDelete"), IsEnabled = loop.Keys.Count > 1, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(8, 7, 8, 7), Style = (Style)FindResource("SettingsAction"),
        };
        delete.Click += (_, __) => DeleteLoopKey();
        host.Children.Add(delete);
    }

    static readonly LoopPreset[] CameraPresets = { LoopPreset.Orbit, LoopPreset.Swing, LoopPreset.Pulse, LoopPreset.Float, LoopPreset.Slide, LoopPreset.Shake };

    /// <summary>The ready-made loops, as a camera does them.</summary>
    static LoopAnimation CameraLoop(LoopPreset preset)
    {
        static LoopAnimation Of(double seconds, params LoopKey[] keys) => new() { Seconds = seconds, Keys = keys.ToList() };
        return preset switch
        {
            LoopPreset.Orbit => Of(16, new LoopKey { Ease = LoopEase.Linear }, new LoopKey { At = 1, Ease = LoopEase.Linear, RotationY = 360 }),
            LoopPreset.Swing => Of(8, new LoopKey { RotationY = -24 }, new LoopKey { At = 0.5, RotationY = 24 }),
            LoopPreset.Pulse => Of(5, new LoopKey(), new LoopKey { At = 0.5, Scale = 1.4 }),
            LoopPreset.Float => Of(7, new LoopKey { Ease = LoopEase.Flow, Y = 0.25, RotationX = 5 }, new LoopKey { At = 0.33, Ease = LoopEase.Flow, X = 0.3, RotationY = 5 }, new LoopKey { At = 0.66, Ease = LoopEase.Flow, X = -0.3, Y = -0.2 }),
            LoopPreset.Slide => Of(8, new LoopKey { X = -1.2 }, new LoopKey { At = 0.5, X = 1.2 }),
            _ => LoopAnimation.Create(LoopPreset.Shake, flat: false),
        };
    }
}
