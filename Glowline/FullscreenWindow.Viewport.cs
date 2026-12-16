using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering.Stage;
using Vector = System.Windows.Vector;

namespace Glowline;

// The 3D view of the Director: a camera of its own that goes anywhere, a floor with axes, and handles to move, turn and
// size with the mouse or with the keyboard (G, R, S, then X, Y or Z and a number). The same handles work on the design.
public partial class FullscreenWindow
{
    bool _view3D;
    readonly StageOrbit _orbit = new();
    StageOrbit? _orbitFrom, _orbitTo;
    double _orbitPart;
    StageTool _tool = StageTool.Move;
    bool _localAxes, _snapping;
    /// <summary>The handles are on the point the camera looks at, and not on the camera.</summary>
    bool _aimSelected;
    StageGizmo? _gizmo;
    GizmoPart _gizmoHover;
    Rect _room;

    /// <summary>The size of the surface the stage is seen on.</summary>
    Size StageArea => _view3D && _gizmo is not null ? new Size(Math.Max(1, _gizmo.ActualWidth), Math.Max(1, _gizmo.ActualHeight))
        : new Size(Math.Max(1, VisualizerLayer.ActualWidth), Math.Max(1, VisualizerLayer.ActualHeight));

    void WireViewport()
    {
        _gizmo = new StageGizmo();
        DirectorViewport.Children.Add(_gizmo);
        _gizmo.MouseDown += Viewport_MouseDown;
        _gizmo.MouseMove += (_, e) => ViewportPointer(e.GetPosition(_gizmo));
        _gizmo.MouseUp += (_, e) => { ViewportReleased(); e.Handled = true; };
        _gizmo.LostMouseCapture += (_, __) => _walk = ViewWalk.None;
        _gizmo.MouseLeave += (_, __) => { if (_handling is null) SetHover(GizmoPart.None); };
        _gizmo.MouseWheel += (_, e) =>
        {
            if (!_view3D) return;
            StopOrbit();
            _orbit.Zoom(Math.Pow(1.0011, -e.Delta));
            ViewMoved();
            e.Handled = true;
        };

        DirectorViewDesign.Checked += (_, __) => SetView3D(false);
        DirectorView3D.Checked += (_, __) => SetView3D(true);
        foreach (var (button, tool) in new[] { (DirectorToolMove, StageTool.Move), (DirectorToolRotate, StageTool.Rotate), (DirectorToolScale, StageTool.Scale) })
            button.Checked += (_, __) => SetTool(tool);
        DirectorLocalButton.Click += (_, __) => { _localAxes = DirectorLocalButton.IsChecked == true; UpdateStageSelection(); };
        DirectorSnapButton.Click += (_, __) => _snapping = DirectorSnapButton.IsChecked == true;
        foreach (var (button, view) in new[] { (DirectorFrontButton, Key.D1), (DirectorSideButton, Key.D3), (DirectorTopButton, Key.D7), (DirectorFlatButton, Key.D5), (DirectorFrameButton, Key.F) })
            button.Click += (_, __) => ViewKey(view, opposite: false);
        DirectorCameraHereButton.Click += (_, __) => CameraFromView();
        // A button that was clicked gives the keyboard back: the arrows and the space bar belong to the design.
        Director.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((_, __) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase) Focus();
        })), handledEventsToo: true);
    }

    void SetTool(StageTool tool)
    {
        _tool = tool;
        (tool == StageTool.Move ? DirectorToolMove : tool == StageTool.Rotate ? DirectorToolRotate : DirectorToolScale).IsChecked = true;
        UpdateStageSelection();
        ShowHints();
    }

    // ------------------------------------------------------------------ the two views

    /// <summary>The design as it plays, or the 3D scene seen from anywhere.</summary>
    void SetView3D(bool on)
    {
        if (_view3D == on) return;
        EndHandling(keep: false);
        _view3D = on;
        (on ? DirectorView3D : DirectorViewDesign).IsChecked = true;
        if (_gizmo is not null) _gizmo.Solid = on;
        _gizmoHover = GizmoPart.None;
        SyncStage();
        ShowViewParts();
        if (on) MeasureStageQuality();
        RebuildTimeline();
        ShowSelectedRow();
        ShowHints();
    }

    /// <summary>Shows what belongs to the view in use and puts the stage in it.</summary>
    void ShowViewParts()
    {
        var free = _view3D && _directorOpen;
        VisualizerLayer.Visibility = !_visualizerActive ? Visibility.Collapsed : free ? Visibility.Hidden : Visibility.Visible;
        DirectorPreview.Visibility = free ? Visibility.Collapsed : Visibility.Visible;
        DirectorViewport.Visibility = _directorOpen ? Visibility.Visible : Visibility.Collapsed;
        DirectorStageHost.Visibility = DirectorViewTools.Visibility = free ? Visibility.Visible : Visibility.Collapsed;
        if (_directorOpen) FitToolStrip();
        PlaceStageSurface();
        _stageDirty = true;
        UpdateStageSelection();
    }

    void PlaceStageSurface()
    {
        if (_stage is null) return;
        Panel home = _view3D && _directorOpen ? DirectorStageHost : VisualizerCanvas;
        if (_stage.Parent != home)
        {
            (_stage.Parent as Panel)?.Children.Remove(_stage);
            home.Children.Add(_stage);
            _stageSize = default;
            if (home == VisualizerCanvas) ApplySceneOrder();
        }
        _stage.IsHitTestVisible = home == VisualizerCanvas;
        if (home == VisualizerCanvas) LayoutStage(VisualizerLayer.ActualWidth, VisualizerLayer.ActualHeight);
        else (_stage.Width, _stage.Height) = (double.NaN, double.NaN);
    }

    void ViewMoved()
    {
        _stageDirty = true;
        _stageWait = 1;
    }

    void StopOrbit() => (_orbitFrom, _orbitTo) = (null, null);

    /// <summary>Glides to another place, so it is clear where it went.</summary>
    void OrbitTo(Action<StageOrbit> where)
    {
        var to = (_orbitTo ?? _orbit).Clone();
        where(to);
        if (App.Designs.Active.ReduceMotion)
        {
            _orbit.CopyFrom(to);
            StopOrbit();
        }
        else (_orbitFrom, _orbitTo, _orbitPart) = (_orbit.Clone(), to, 0);
        ViewMoved();
    }

    void AdvanceOrbit(double dt)
    {
        if (_orbitTo is null || _orbitFrom is null) return;
        _orbitPart = Math.Min(1, _orbitPart + dt / 0.22);
        var t = 1 - Math.Pow(1 - _orbitPart, 3);
        _orbit.CopyFrom(StageOrbit.Between(_orbitFrom, _orbitTo, (float)t));
        if (_orbitPart >= 1) StopOrbit();
        ViewMoved();
    }

    /// <summary>The straight views, the flat lens and framing, with the keys of Blender.</summary>
    bool ViewKey(Key key, bool opposite)
    {
        switch (key)
        {
            case Key.D1 or Key.NumPad1: OrbitTo(o => (o.Yaw, o.Pitch) = (opposite ? 180 : 0, 0)); return true;
            case Key.D3 or Key.NumPad3: OrbitTo(o => (o.Yaw, o.Pitch) = (opposite ? -90 : 90, 0)); return true;
            case Key.D7 or Key.NumPad7: OrbitTo(o => (o.Yaw, o.Pitch) = (0, opposite ? -89.9f : 89.9f)); return true;
            case Key.D5 or Key.NumPad5:
                // In the middle of a glide: there at once.
                if (_orbitTo is { } there) _orbit.CopyFrom(there);
                StopOrbit();
                _orbit.Flat = !_orbit.Flat;
                ViewMoved();
                ShowHints();
                return true;
            case Key.F or Key.Decimal or Key.OemPeriod: FrameStage(_selectedStageId); return true;
            case Key.Home: FrameStage(null); return true;
            case Key.D0 or Key.NumPad0: SetView3D(false); return true;
        }
        return false;
    }

    /// <summary>Fills the view with one object, or with all of them.</summary>
    void FrameStage(string? id)
    {
        var (min, max, any) = (new Vector3(float.MaxValue), new Vector3(float.MinValue), false);
        foreach (var o in Stage.Objects.Where(o => id is null || o.Id == id))
            if (StageBox(o.Id) is { } box)
                for (var i = 0; i < 8; i++)
                {
                    var p = Vector3.Transform(new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z), box.World);
                    (min, max, any) = (Vector3.Min(min, p), Vector3.Max(max, p), true);
                }
        var area = StageArea;
        OrbitTo(o =>
        {
            if (any) o.Frame((min + max) / 2, (max - min).Length() / 2, area.Width / area.Height);
            else (o.Target, o.Distance) = (Vector3.Zero, 11);
        });
    }

    /// <summary>The camera of the design goes to where the one who edits is looking from.</summary>
    void CameraFromView()
    {
        StopOrbit();
        (Stage.TargetX, Stage.TargetY, Stage.TargetZ) = (Math.Round(StageLimits.Position.Clamp(_orbit.Target.X), 2), Math.Round(StageLimits.Position.Clamp(_orbit.Target.Y), 2), Math.Round(StageLimits.Position.Clamp(_orbit.Target.Z), 2));
        Stage.Fov = StageLimits.Fov.Clamp(_orbit.Fov);
        Stage.SetEye(_orbit.Target + _orbit.Back * _orbit.Distance);
        StageEdited();
        BuilderValuesChanged();
    }

    // ------------------------------------------------------------------ the layer of handles

    /// <summary>The camera of the design as it stands, with its loop at the present moment.</summary>
    StageView DesignCamera()
    {
        var aspect = VisualizerLayer.ActualWidth / Math.Max(1, VisualizerLayer.ActualHeight);
        return StageAnimation.Camera(Stage, aspect, _stageTime, 0, still: !LoopsRun, Stage.CameraLoop?.At(_loopTime));
    }

    Vector3 CameraAim => new((float)Stage.TargetX, (float)Stage.TargetY, (float)Stage.TargetZ);

    /// <summary>Puts the handles, the frame and the wire of the camera where everything is now.</summary>
    void UpdateStageSelection()
    {
        if (_gizmo is null) return;
        if (!_directorOpen || !_visualizerEditing || !_visualizerActive || _stage is null || _stageView.Aspect <= 0)
        {
            _gizmo.Scene = default;
            return;
        }
        var area = _view3D ? new Rect(0, 0, _gizmo.ActualWidth, _gizmo.ActualHeight)
            : new Rect(_directorTarget.X - _room.X, _directorTarget.Y - _room.Y, VisualizerLayer.ActualWidth * _editorScale, VisualizerLayer.ActualHeight * _editorScale);
        var o = SelectedStageObject;
        var box = o is null ? null : StageBox(o.Id);
        var camera = _view3D ? DesignCamera() : (StageView?)null;
        var onCamera = _cameraSelected && camera is not null;
        var center = onCamera ? _aimSelected ? CameraAim : camera!.Value.Eye : box is { } b ? b.World.Translation : default;
        var turned = o is not null && (_localAxes || _tool == StageTool.Scale || _handling is { Local: true }) ? StageHandles.Rotation(o.RotationX, o.RotationY, o.RotationZ) : Matrix4x4.Identity;
        _gizmo.Scene = new GizmoScene(_stageView, area, onCamera || box is not null && o is { Locked: false }, _handling?.Center ?? center, _handling?.Axes ?? turned,
            onCamera ? StageTool.Move : _handling?.Tool ?? _tool, _gizmoHover, _handling?.Part ?? GizmoPart.None, _view3D, camera, CameraAim, _cameraSelected, _view3D ? null : box, o?.Locked == true, _handling?.Note ?? "");
    }

    void SetHover(GizmoPart part)
    {
        if (_gizmoHover == part) return;
        _gizmoHover = part;
        _gizmo!.Cursor = part switch
        {
            GizmoPart.None => Cursors.Arrow,
            GizmoPart.Ball or GizmoPart.Camera or >= GizmoPart.BallX and <= GizmoPart.BallBackZ => Cursors.Hand,
            _ => Cursors.SizeAll,
        };
        UpdateStageSelection();
    }

    // ------------------------------------------------------------------ the pointer

    enum ViewWalk { None, Turn, Pan, Zoom, Wait }

    ViewWalk _walk;
    Point _walkAt, _walkFrom;
    bool _walked;

    void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(_gizmo);
        e.Handled = true;
        CloseColorPicker();
        // The keys belong to the view again, and not to the last number that was touched.
        Keyboard.ClearFocus();
        Focus();
        if (_handling is not null)
        {
            EndHandling(keep: e.ChangedButton != MouseButton.Right);
            return;
        }
        var keys = Keyboard.Modifiers;
        if (e.ChangedButton is MouseButton.Middle or MouseButton.Right || e.ChangedButton == MouseButton.Left && keys.HasFlag(ModifierKeys.Alt))
        {
            if (_view3D) Walk(keys.HasFlag(ModifierKeys.Shift) ? ViewWalk.Pan : keys.HasFlag(ModifierKeys.Control) ? ViewWalk.Zoom : ViewWalk.Turn, at);
            return;
        }
        if (e.ChangedButton == MouseButton.Left) ViewportPressed(at);
    }

    void Walk(ViewWalk how, Point at)
    {
        StopOrbit();
        (_walk, _walkAt, _walkFrom, _walked) = (how, at, at, false);
        _gizmo!.CaptureMouse();
    }

    /// <summary>The left button went down on a point of the layer.</summary>
    void ViewportPressed(Point at)
    {
        var part = _gizmo!.Over(at);
        switch (part)
        {
            case >= GizmoPart.BallX and <= GizmoPart.BallBackZ:
                var back = part >= GizmoPart.BallBackX;
                ViewKey(((int)part - (int)(back ? GizmoPart.BallBackX : GizmoPart.BallX)) switch { 0 => Key.D3, 1 => Key.D7, _ => Key.D1 }, back);
                return;
            case GizmoPart.Ball:
                Walk(ViewWalk.Turn, at);
                return;
            case GizmoPart.Camera:
                _aimSelected = false;
                SelectRow(RowCamera);
                UpdateStageSelection();
                return;
            case GizmoPart.Aim:
                _aimSelected = true;
                UpdateStageSelection();
                StartHandling(StageTool.Move, GizmoPart.Free, at, modal: false);
                return;
            case not GizmoPart.None:
                StartHandling(_cameraSelected ? StageTool.Move : _tool, part, at, modal: false);
                return;
        }
        if (PickStage(AreaPoint(at)) is { } id)
        {
            SelectStage(id);
            StartHandling(StageTool.Move, GizmoPart.Free, at, modal: false);
        }
        // Dragging where there is nothing looks around; a click there leaves the selection.
        else if (_view3D) Walk(ViewWalk.Turn, at);
    }

    /// <summary>A point of the layer as a point of the surface the stage is drawn on.</summary>
    Point AreaPoint(Point at)
    {
        var (area, size) = (_gizmo!.Scene.Area, StageArea);
        return area.Width < 1 ? at : new Point((at.X - area.X) / area.Width * size.Width, (at.Y - area.Y) / area.Height * size.Height);
    }

    void ViewportPointer(Point at)
    {
        if (_handling is not null)
        {
            MoveHandling(at);
            return;
        }
        if (_walk == ViewWalk.None)
        {
            SetHover(_gizmo!.Over(at));
            return;
        }
        var by = at - _walkAt;
        if (!_walked && (at - _walkFrom).Length < 3) return;
        _walked = true;
        _walkAt = at;
        switch (_walk)
        {
            case ViewWalk.Turn: _orbit.Turn(-by.X * 0.4, by.Y * 0.4); break;
            case ViewWalk.Pan: _orbit.Pan(-by.X / _gizmo!.ActualHeight, by.Y / _gizmo.ActualHeight); break;
            case ViewWalk.Zoom: _orbit.Zoom(Math.Pow(1.008, by.Y)); break;
        }
        ViewMoved();
    }

    void ViewportReleased()
    {
        if (_handling is { Modal: false }) EndHandling(keep: true);
        else if (_walk != ViewWalk.None && !_walked && Mouse.RightButton == MouseButtonState.Released) SelectLayer(null);
        _walk = ViewWalk.None;
        _gizmo!.ReleaseMouseCapture();
    }

    // ------------------------------------------------------------------ moving, turning and sizing

    sealed class Handling
    {
        public StageTool Tool;
        public GizmoPart Part;
        /// <summary>Started with a key: it follows the pointer without a button until a click or Enter.</summary>
        public bool Modal;
        public bool Local, Moved;
        public StageObject? From;
        public (Vector3 Eye, Vector3 Aim) Camera;
        public Point Start, Last, At;
        public Vector3 Center;
        public Matrix4x4 Axes = Matrix4x4.Identity;
        public double Angle;
        public string Digits = "", Note = "";
    }

    Handling? _handling;

    void StartHandling(StageTool tool, GizmoPart part, Point at, bool modal)
    {
        if (_gizmo is null || _handling is not null) return;
        var o = SelectedStageObject;
        if (o is null && !_cameraSelected || o is { Locked: true }) return;
        UpdateStageSelection();
        var scene = _gizmo.Scene;
        if (!scene.Shown) return;
        _handling = new Handling
        {
            Tool = tool, Part = part, Modal = modal, From = o?.Clone(), Camera = (DesignCamera().Eye, CameraAim), Start = at, Last = at, At = at, Center = scene.Center,
            Local = _localAxes || tool == StageTool.Scale, Axes = scene.Axes,
        };
        if (tool == StageTool.Scale && o is not null) _handling.Axes = StageHandles.Rotation(o.RotationX, o.RotationY, o.RotationZ);
        BeginKeyDrag();
        _gizmo.Busy = modal;
        if (!modal) _gizmo.CaptureMouse();
        _gizmo.InvalidateVisual();
        UpdateStageSelection();
        ShowHints();
    }

    void MoveHandling(Point at)
    {
        if (_handling is not { } h) return;
        // Shift slows the hand down without a jump.
        var by = at - h.Last;
        h.Last = at;
        h.At += by * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 1);
        if (!h.Moved && !h.Modal && (h.At - h.Start).Length < 3) return;
        h.Moved = true;
        Handle();
    }

    static double ScreenAngle(Point center, Point p) => Math.Atan2(p.Y - center.Y, p.X - center.X) * 180 / Math.PI;

    /// <summary>Puts what is selected where the pointer, or the number that was typed, says.</summary>
    void Handle()
    {
        if (_handling is not { } h || _gizmo is not { } g) return;
        var snap = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) != _snapping;
        var typed = NumberField.Read(h.Digits);
        var axisIndex = h.Part is >= GizmoPart.X and <= GizmoPart.Z ? h.Part - GizmoPart.X : -1;
        var planeIndex = h.Part is >= GizmoPart.PlaneX and <= GizmoPart.PlaneZ ? h.Part - GizmoPart.PlaneX : -1;
        var names = new[] { "X", "Y", "Z" };
        static string N(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        var where = axisIndex >= 0 ? "  ·  " + (h.Local ? "local " : "") + names[axisIndex] : planeIndex >= 0 ? "  ·  " + string.Concat(names.Where((_, i) => i != planeIndex)) : "";
        if (g.Screen(h.Center) is not { } middle) return;

        if (h.Tool == StageTool.Move)
        {
            var (from0, along0) = g.Ray(h.Start);
            var (from, along) = g.Ray(h.At);
            Vector3 moved = default;
            if (axisIndex >= 0 || typed is not null)
            {
                var axis = g.Axis(Math.Max(0, axisIndex));
                var by = typed ?? (StageHandles.AlongAxis(from, along, h.Center, axis) - StageHandles.AlongAxis(from0, along0, h.Center, axis));
                if (by is not { } length) return;
                if (snap && typed is null) length = StageHandles.Snap(length, 0.25);
                moved = axis * (float)length;
            }
            else
            {
                var normal = planeIndex >= 0 ? g.Axis(planeIndex) : g.Toward;
                if (StageHandles.OnPlane(from0, along0, h.Center, normal) is not { } a || StageHandles.OnPlane(from, along, h.Center, normal) is not { } b) return;
                moved = b - a;
                if (snap) moved = new Vector3((float)StageHandles.Snap(moved.X, 0.25), (float)StageHandles.Snap(moved.Y, 0.25), (float)StageHandles.Snap(moved.Z, 0.25));
            }
            MoveSelected(h, moved);
            h.Note = $"{Loc.T("StageToolMove")}   X {N(moved.X)}   Y {N(moved.Y)}   Z {N(moved.Z)}{where}";
        }
        else if (h.Tool == StageTool.Rotate)
        {
            var axis = axisIndex >= 0 ? g.Axis(axisIndex) : g.Toward;
            var facing = Vector3.Dot(axis, g.Toward);
            if (axisIndex >= 0 && Math.Abs(facing) < 0.2f)
            {
                // Seen from its edge, a ring is pulled along like a wheel.
                var pull = Vector3.Normalize(Vector3.Cross(axis, g.Toward));
                if (g.Screen(h.Center + pull * g.UnitsPerPixel * 50) is not { } to) return;
                var way = to - middle;
                way.Normalize();
                h.Angle = ((h.At.X - h.Start.X) * way.X + (h.At.Y - h.Start.Y) * way.Y) * 0.6;
            }
            else
            {
                var turned = (float)(ScreenAngle(middle, h.At) - ScreenAngle(middle, h.Start));
                // It can go around more than once.
                var want = facing >= 0 ? -turned : turned;
                h.Angle = want + 360 * Math.Round((h.Angle - want) / 360);
            }
            var degrees = typed ?? (snap ? StageHandles.Snap(h.Angle, 5) : Math.Round(h.Angle, 1));
            TurnSelected(h, axis, axisIndex, degrees);
            h.Note = $"{Loc.T("StageToolRotate")}   {degrees.ToString("0.#", CultureInfo.InvariantCulture)}°{where}";
        }
        else
        {
            double factor;
            if (typed is { } number) factor = number;
            else if (axisIndex >= 0 && !h.Modal && g.Screen(h.Center + g.Axis(axisIndex) * g.UnitsPerPixel * 60) is { } tip && (tip - middle).Length > 4)
            {
                var way = tip - middle;
                way.Normalize();
                double Along(Point p) => (p.X - middle.X) * way.X + (p.Y - middle.Y) * way.Y;
                factor = Math.Abs(Along(h.Start)) < 4 ? 1 : Along(h.At) / Along(h.Start);
            }
            else if ((h.Start - middle).Length > 24) factor = (h.At - middle).Length / (h.Start - middle).Length;
            else factor = Math.Exp((h.At.X - h.Start.X - (h.At.Y - h.Start.Y)) / 130);
            factor = Math.Clamp(factor, 0.01, 100);
            if (snap && typed is null) factor = Math.Max(0.1, StageHandles.Snap(factor, 0.1));
            SizeSelected(h, axisIndex, planeIndex, factor);
            h.Note = $"{Loc.T("StageToolScale")}   {factor.ToString("0.00", CultureInfo.InvariantCulture)}{where}";
        }
        if (h.Digits.Length > 0) h.Note += $"   [{h.Digits}]";
        _stageDirty = true;
        BuilderValuesChanged();
        UpdateStageSelection();
    }

    static double Place(double v) => Math.Round(StageLimits.Position.Clamp(v), 3);

    void MoveSelected(Handling h, Vector3 moved)
    {
        if (_cameraSelected)
        {
            if (_aimSelected)
            {
                (Stage.TargetX, Stage.TargetY, Stage.TargetZ) = (Place(h.Camera.Aim.X + moved.X), Place(h.Camera.Aim.Y + moved.Y), Place(h.Camera.Aim.Z + moved.Z));
                Stage.SetEye(h.Camera.Eye);
            }
            else Stage.SetEye(h.Camera.Eye + moved);
            return;
        }
        if (SelectedStageObject is not { } o || h.From is not { } s || DragStageKey(moved, 1, 0, 0, 0)) return;
        (o.X, o.Y, o.Z) = (Place(s.X + moved.X), Place(s.Y + moved.Y), Place(s.Z + moved.Z));
    }

    void TurnSelected(Handling h, Vector3 axis, int axisIndex, double degrees)
    {
        if (SelectedStageObject is not { } o || h.From is not { } s) return;
        if (DragStageKey(default, 1, axisIndex == 0 ? degrees : 0, axisIndex == 1 ? degrees : 0, axisIndex is 2 or < 0 ? degrees : 0)) return;
        var angles = StageHandles.Turned(new Vector3((float)s.RotationX, (float)s.RotationY, (float)s.RotationZ), axis, degrees);
        (o.RotationX, o.RotationY, o.RotationZ) = (Around(angles.X), Around(angles.Y), Around(angles.Z));
    }

    void SizeSelected(Handling h, int axisIndex, int planeIndex, double factor)
    {
        if (SelectedStageObject is not { } o || h.From is not { } s || DragStageKey(default, factor, 0, 0, 0)) return;
        var whole = axisIndex < 0 && planeIndex < 0 || o.Kind == StageKind.Lyrics;
        o.Scale = Math.Round(StageLimits.Scale.Clamp(s.Scale * (whole ? factor : 1)), 3);
        double One(double from, int i) => Math.Round(StageLimits.Stretch.Clamp(from * (!whole && (axisIndex == i || planeIndex >= 0 && planeIndex != i) ? factor : 1)), 3);
        (o.StretchX, o.StretchY, o.StretchZ) = (One(s.StretchX, 0), One(s.StretchY, 1), One(s.StretchZ, 2));
    }

    void EndHandling(bool keep)
    {
        if (_handling is not { } h) return;
        _handling = null;
        if (_gizmo is not null)
        {
            _gizmo.Busy = false;
            _gizmo.InvalidateVisual();
            if (_gizmo.IsMouseCaptured) _gizmo.ReleaseMouseCapture();
        }
        if (!keep && h.Moved)
        {
            if (_cameraSelected)
            {
                (Stage.TargetX, Stage.TargetY, Stage.TargetZ) = (h.Camera.Aim.X, h.Camera.Aim.Y, h.Camera.Aim.Z);
                Stage.SetEye(h.Camera.Eye);
            }
            else if (_keyDragStart is { } was && SelectedLoopKey is { } key)
                (key.X, key.Y, key.Z, key.Scale, key.RotationX, key.RotationY, key.RotationZ) = (was.X, was.Y, was.Z, was.Scale, was.RotationX, was.RotationY, was.RotationZ);
            else if (SelectedStageObject is { } o && h.From is { } s)
            {
                (o.X, o.Y, o.Z, o.Scale) = (s.X, s.Y, s.Z, s.Scale);
                (o.StretchX, o.StretchY, o.StretchZ, o.RotationX, o.RotationY, o.RotationZ) = (s.StretchX, s.StretchY, s.StretchZ, s.RotationX, s.RotationY, s.RotationZ);
            }
        }
        if (h.Moved) StageEdited(persist: keep);
        BuilderValuesChanged();
        UpdateStageSelection();
        ShowHints();
    }

    // ------------------------------------------------------------------ the keyboard

    /// <summary>The keys of the 3D editor. They come before any other shortcut of the Director.</summary>
    bool HandleViewportKey(Key key, ModifierKeys keys)
    {
        var (ctrl, shift) = (keys.HasFlag(ModifierKeys.Control), keys.HasFlag(ModifierKeys.Shift));
        if (_handling is { } h) return HandlingKey(h, key, shift);
        var solid = SelectedStageObject is { Locked: false } && _stage is not null || _cameraSelected && _view3D;
        switch (key)
        {
            case Key.Tab when !ctrl:
                SetView3D(!_view3D);
                return true;
            case Key.G or Key.R or Key.S when solid && !ctrl:
                // The camera has no size, and it turns by moving what it looks at.
                if (_cameraSelected && key != Key.G) return true;
                StartHandling(key == Key.G ? StageTool.Move : key == Key.R ? StageTool.Rotate : StageTool.Scale, GizmoPart.Free, PointerHere(), modal: true);
                return true;
            case Key.W or Key.E or Key.T when !ctrl:
                SetTool(key == Key.W ? StageTool.Move : key == Key.E ? StageTool.Rotate : StageTool.Scale);
                return true;
            case Key.H when !ctrl && shift:
                foreach (var o in Stage.Objects) o.Visible = true;
                StageStructureChanged(_selectedStageId);
                return true;
            case Key.H when !ctrl && SelectedStageObject is { } hide:
                hide.Visible = !hide.Visible;
                StageStructureChanged(hide.Id);
                return true;
        }
        if (_view3D && key is >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9 or Key.F or Key.Decimal or Key.OemPeriod or Key.Home && _view3D) return ViewKey(key, ctrl);
        if (solid && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown && solid) return NudgeStage(key, shift, ctrl);
        return false;
    }

    Point PointerHere()
    {
        var at = Mouse.GetPosition(_gizmo);
        // With the pointer far away the change starts next to the object.
        return new Rect(0, 0, _gizmo!.ActualWidth, _gizmo.ActualHeight).Contains(at) && !App.SnapshotMode ? at
            : (_gizmo.Screen(_gizmo.Scene.Center) ?? new Point(_gizmo.ActualWidth / 2, _gizmo.ActualHeight / 2)) + new Vector(90, 0);
    }

    bool HandlingKey(Handling h, Key key, bool shift)
    {
        switch (key)
        {
            case Key.Escape:
                EndHandling(keep: false);
                return true;
            case Key.Enter or Key.Space:
                EndHandling(keep: true);
                return true;
            case Key.X or Key.Y or Key.Z:
                var part = (shift ? GizmoPart.PlaneX : GizmoPart.X) + (key - Key.X);
                // The same axis again: along the object, and then free.
                if (h.Part != part) (h.Part, h.Local) = (part, _localAxes || h.Tool == StageTool.Scale);
                else if (!h.Local) h.Local = true;
                else (h.Part, h.Local) = (GizmoPart.Free, _localAxes);
                h.Axes = h.Local && h.From is { } o ? StageHandles.Rotation(o.RotationX, o.RotationY, o.RotationZ) : Matrix4x4.Identity;
                (h.Angle, h.Moved) = (0, true);
                UpdateStageSelection();
                Handle();
                return true;
            case Key.Back when h.Digits.Length > 0:
                h.Digits = h.Digits[..^1];
                break;
            case Key.OemMinus or Key.Subtract:
                h.Digits = h.Digits.StartsWith('-') ? h.Digits[1..] : "-" + h.Digits;
                break;
            case Key.OemPeriod or Key.Decimal or Key.OemComma when !h.Digits.Contains('.'):
                h.Digits += ".";
                break;
            case >= Key.D0 and <= Key.D9 when h.Digits.Length < 8:
                h.Digits += (char)('0' + (key - Key.D0));
                break;
            case >= Key.NumPad0 and <= Key.NumPad9 when h.Digits.Length < 8:
                h.Digits += (char)('0' + (key - Key.NumPad0));
                break;
            default:
                // Nothing else happens in the middle of a change.
                return true;
        }
        h.Moved = true;
        Handle();
        return true;
    }

    /// <summary>The arrows move, turn or size a little, as the tool in use says: Shift is finer and Ctrl is bigger.</summary>
    bool NudgeStage(Key key, bool shift, bool ctrl)
    {
        var sign = key is Key.Left or Key.Down or Key.PageDown ? -1 : 1;
        var (sideways, depth) = (key is Key.Left or Key.Right, key is Key.PageUp or Key.PageDown);
        double Much(double fine, double normal, double big) => sign * (shift ? fine : ctrl ? big : normal);
        BeginKeyDrag();
        var h = new Handling { From = SelectedStageObject?.Clone(), Camera = (DesignCamera().Eye, CameraAim) };
        if (_cameraSelected && !_aimSelected)
        {
            // The camera walks around what it looks at.
            if (depth) Stage.Distance = Math.Round(StageLimits.Distance.Clamp(Stage.Distance - Much(0.02, 0.1, 1)), 3);
            else if (sideways) Stage.Yaw = Around(Stage.Yaw + Much(0.1, 1, 15));
            else Stage.Pitch = Math.Round(StageLimits.Pitch.Clamp(Stage.Pitch + Much(0.1, 1, 15)), 2);
        }
        else if (_tool == StageTool.Move || _cameraSelected)
        {
            // Along the axis of the stage that goes most like the arrow does on the screen.
            var view = _stageView.View;
            var wish = depth ? new Vector3(view.M13, view.M23, view.M33) : sideways ? new Vector3(view.M11, view.M21, view.M31) : new Vector3(view.M12, view.M22, view.M32);
            var size = Vector3.Abs(wish);
            var axis = size.X >= size.Y && size.X >= size.Z ? new Vector3(MathF.Sign(wish.X), 0, 0) : size.Y >= size.Z ? new Vector3(0, MathF.Sign(wish.Y), 0) : new Vector3(0, 0, MathF.Sign(wish.Z));
            MoveSelected(h, axis * (float)Much(0.01, 0.05, 0.5));
        }
        else if (_tool == StageTool.Rotate)
        {
            var axis = depth ? 2 : sideways ? 1 : 0;
            TurnSelected(h, axis == 0 ? -Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ, axis, Much(0.1, 1, 15));
        }
        else SizeSelected(h, -1, -1, Math.Max(0.1, 1 + Much(0.002, 0.02, 0.2)));
        StageEdited();
        BuilderValuesChanged();
        return true;
    }

    /// <summary>The line at the bottom says which keys do something right now.</summary>
    void ShowHints()
    {
        if (!_directorOpen) return;
        DirectorHints.Text = Loc.T(_handling is not null ? "HintHandling"
            : _cameraSelected ? _view3D ? "HintCamera" : "HintCameraDesign"
            : SelectedStageObject is not null ? _view3D ? "HintObject3D" : "HintObjectDesign"
            : SelectedLayer is not null || _visualizerMenu != VisualizerMenuKind.None ? "HintFlat"
            : _view3D ? "HintView3D" : "HintDesign");
    }
}
