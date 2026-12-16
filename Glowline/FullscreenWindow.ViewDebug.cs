using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Glowline.Controls;
using Glowline.Models;

namespace Glowline;

// Hooks for the snapshot run (GLOWLINE_QA_VIEW): the 3D view, its handles and its keys, without a real mouse.
public partial class FullscreenWindow
{
    public string DebugStart() => $"{Title} {WindowStyle} {WindowState} {ActualWidth:F0}x{ActualHeight:F0} editing={_visualizerEditing} open='{OpenDesign.Name}' changed={DesignChanged} tour={TourActive} focus={System.Windows.Input.Keyboard.FocusedElement?.GetType().Name}";

    public void DebugPreview(bool on)
    {
        _tour?.Finish(completed: false);
        if (on) EndVisualizerEditing();
        else HandleDirectorPreviewKey(Key.Escape);
    }

    public void DebugView(bool free, string tool = "Move")
    {
        SetView3D(free);
        SetTool(Enum.Parse<StageTool>(tool));
    }

    public void DebugSelectStage(int index) => SelectStage(index < 0 ? null : Stage.Objects[index].Id);

    public void DebugSelectCamera() => SelectRow(RowCamera);

    public void DebugViewKey(Key key, ModifierKeys keys = ModifierKeys.None) => HandleViewportKey(key, keys);

    /// <summary>Goes from one point of the layer of handles to another with the button down, and lets go (or not).</summary>
    public async Task DebugDragAsync(System.Windows.Point from, System.Windows.Vector by, bool letGo = true)
    {
        ViewportPressed(from);
        for (var i = 1; i <= 6; i++)
        {
            ViewportPointer(from + by * (i / 6.0));
            await Task.Delay(30);
        }
        if (letGo) ViewportReleased();
        await Task.Delay(120);
    }

    /// <summary>A point of one handle: this far along its axis.</summary>
    public System.Windows.Point DebugHandle(int axis, double along = 0.7)
    {
        var g = _gizmo!;
        return g.Screen(g.Scene.Center + g.Axis(axis) * (float)(92 * g.UnitsPerPixel * along))!.Value;
    }

    /// <summary>Saves, opens, goes back and starts new designs, and checks that none is written over another.</summary>
    public async Task<List<string>> DebugFileChecksAsync()
    {
        var fail = new List<string>();
        void Check(bool ok, string what) { if (!ok) fail.Add(what); }
        async Task<string> Read(string id) => VisualizerJson(await _visualizerLibrary.LoadAsync(id));
        async Task Change(double dim)
        {
            await Task.Delay(800);
            Visualizer.BackgroundDim = dim;
            OnVisualizerEdited(reloadBackground: false);
        }
        async Task<int> Count() => (await _visualizerLibrary.ListAsync()).Count;

        await NewDesignAsync();
        Check(!DesignChanged && OpenDesign.Id == "", "a new design has nothing to save");
        DebugSetStage(DemoStage(), 0);
        await Change(0.11);
        Check(DesignChanged, "a change is noticed");
        var had = await Count();
        var first = await SaveDesignAsync();
        Check(first is not null && await Count() == had + 1 && !DesignChanged, "the first time it is saved as a new one");
        var a = OpenDesign.Id;
        var savedA = await Read(a);
        Check(savedA == VisualizerJson(Visualizer), "what is saved is what was on the screen");
        await Change(0.22);
        Check(await SaveDesignAsync() == first && await Count() == had + 1 && await Read(a) != savedA, "then it is saved over itself");
        savedA = await Read(a);

        await Task.Delay(800);
        await NewDesignAsync();
        await Change(0.33);
        Check(await SaveDesignAsync() is not null && OpenDesign.Id != a && await Count() == had + 2, "another design gets a file of its own");
        var b = OpenDesign.Id;
        var savedB = await Read(b);
        await Task.Delay(800);
        await OpenGlowFileAsync(_visualizerLibrary.FileOf(a));
        Check(OpenDesign.Id == a && !DesignChanged && await Count() == had + 2, "a design of the library is opened and not copied");
        Check(VisualizerJson(Visualizer) == savedA, "as it was saved");
        UndoVisualizer();
        Check(OpenDesign.Id == b && Math.Abs(Visualizer.BackgroundDim - 0.33) < 1e-9, $"undo goes back to the other one ({OpenDesign.Id == a}, {Visualizer.BackgroundDim})");
        await SaveDesignAsync();
        Check(await Read(a) == savedA && await Read(b) == savedB, "and saving then does not touch the first");
        RedoVisualizer();
        Check(OpenDesign.Id == a, "redo opens it again");
        Check(Services.AppPair.IsOne(@"C:\x\Glowline.exe", "Glowline.exe") && !Services.AppPair.IsOne(@"\\pc\x\Glowline.exe", "Glowline.exe") && !Services.AppPair.IsOne(@"C:\x\other.exe", "Glowline.exe") && !Services.AppPair.IsOne("Glowline.exe", "Glowline.exe"), "only the other app is ever started");
        return fail;

        static Stage3D DemoStage() => new() { Objects = { new StageObject { Text = "{title}", X = 0.1234, RotationY = 12.5, Scale = 0.77 }, new StageObject { Kind = StageKind.Shape, Shape = StageShape.Gem, Y = -1.1 } } };
    }

    /// <summary>In Glowline: the design on the screen is given to the Director, and kept in the library only once.</summary>
    public async Task<List<string>> DebugHandOverAsync()
    {
        var fail = new List<string>();
        async Task<int> Count() => (await _visualizerLibrary.ListAsync()).Count;
        var had = await Count();
        Visualizer.Enabled = true;
        Visualizer.BackgroundDim = 0.44;
        OnDesignChanged();
        BeginVisualizerEditing();
        if (_visualizerEditing) fail.Add("Glowline does not edit designs itself");
        await EditInDirectorAsync();
        if (await Count() != had + 1) fail.Add("the design is kept before it is edited");
        await EditInDirectorAsync();
        if (await Count() != had + 1) fail.Add("and not twice");
        Visualizer.Enabled = false;
        OnDesignChanged();
        return fail;
    }

    /// <summary>Uses the 3D editor as a person would and returns what went wrong.</summary>
    public async Task<List<string>> DebugViewChecksAsync()
    {
        var fail = new List<string>();
        void Check(bool ok, string what) { if (!ok) fail.Add(what); }
        static string At(StageObject o) => FormattableString.Invariant($"{o.X:F3},{o.Y:F3},{o.Z:F3} turned {o.RotationX:F1},{o.RotationY:F1},{o.RotationZ:F1} size {o.Scale:F3}");

        DebugSetStage(new Stage3D { Move = StageCameraMove.Still, Objects = { new StageObject { Kind = StageKind.Shape, Shape = StageShape.Cube }, new StageObject { Kind = StageKind.Shape, Shape = StageShape.Sphere, X = 3, Z = -2 } } }, 0);
        var o = Stage.Objects[0];
        foreach (var free in new[] { false, true })
        {
            var view = free ? "3D view" : "design";
            DebugView(free);
            StopOrbit();
            _orbit.CopyFrom(new StageOrbit());
            SelectStage(o.Id);
            (o.X, o.Y, o.Z, o.RotationX, o.RotationY, o.RotationZ, o.Scale) = (0, 0, 0, 0, 0, 0, 1);
            StageEdited();
            for (var i = 0; i < 40 && !_gizmo!.Scene.Shown; i++) await Task.Delay(100);
            await Task.Delay(300);
            Check(_gizmo!.Scene.Shown, $"{view}: the handles are there");
            Check(_gizmo.Over(DebugHandle(0)) == GizmoPart.X && _gizmo.Over(DebugHandle(1)) == GizmoPart.Y, $"{view}: the arrows can be grabbed ({_gizmo.Over(DebugHandle(0))}, {_gizmo.Over(DebugHandle(1))})");
            await Task.Delay(1200);
            var screen = _gizmo.Screen(Vector3.UnitX)!.Value - _gizmo.Screen(Vector3.Zero)!.Value;
            await DebugDragAsync(DebugHandle(0), screen);
            Check(Math.Abs(o.X - 1) < 0.12 && o.Y == 0 && o.Z == 0, $"{view}: pulling the X arrow moves one step in X ({At(o)})");
            UndoVisualizer();
            o = Stage.Objects[0];
            Check(o.X == 0, $"{view}: undo puts it back ({At(o)})");
            SelectStage(o.Id);
            await Task.Delay(150);
            await DebugDragAsync(_gizmo.Screen(Vector3.Zero)!.Value, new System.Windows.Vector(40, -30), letGo: false);
            Check(_handling is not null && o.X != 0, $"{view}: the object itself can be dragged");
            DebugViewKey(Key.Escape);
            Check(_handling is null && o.X == 0 && o.Y == 0 && o.Z == 0, $"{view}: Esc cancels ({At(o)})");
            foreach (var key in new[] { Key.G, Key.X, Key.D1, Key.OemPeriod, Key.D5, Key.Enter }) DebugViewKey(key);
            Check(o.X == 1.5 && o.Y == 0, $"{view}: G X 1.5 ({At(o)})");
            foreach (var key in new[] { Key.R, Key.Y, Key.D9, Key.D0, Key.Enter }) DebugViewKey(key);
            Check(Math.Abs(o.RotationY - 90) < 0.2 && Math.Abs(o.RotationX) < 0.2, $"{view}: R Y 90 ({At(o)})");
            foreach (var key in new[] { Key.S, Key.D2, Key.Enter }) DebugViewKey(key);
            Check(o.Scale == 2, $"{view}: S 2 ({At(o)})");
            SetTool(StageTool.Move);
            DebugViewKey(Key.Right);
            var one = o.X - 1.5 + o.Z;
            DebugViewKey(Key.Right, ModifierKeys.Shift);
            Check(Math.Abs(Math.Abs(one) - 0.05) < 1e-6 && Math.Abs(Math.Abs(o.X - 1.5 + o.Z) - 0.06) < 1e-6, $"{view}: an arrow key is a small step, with Shift a smaller one ({At(o)})");
            SetTool(StageTool.Rotate);
            DebugViewKey(Key.Right);
            Check(Math.Abs(Math.Abs(o.RotationY) - 91) < 0.2 || Math.Abs(Math.Abs(o.RotationY) - 89) < 0.2, $"{view}: with the turning tool the arrow keys turn ({At(o)})");
            // Nothing is drawn while nothing changes.
            await Task.Delay(700);
            var pictures = _stage!.Pictures;
            await Task.Delay(600);
            Check(_stage.Pictures == pictures, $"{view}: at rest nothing is drawn ({_stage.Pictures - pictures} pictures)");
        }

        // Looking around and the straight views.
        var eye = _stageView.Eye;
        var away = new System.Windows.Point(60, _gizmo!.ActualHeight - 60);
        await DebugDragAsync(away, new System.Windows.Vector(90, 20));
        Check((_stageView.Eye - eye).Length() > 1, "dragging the empty part turns the view");
        Check(_selectedStageId == o.Id, "and keeps what was selected");
        DebugViewKey(Key.D1);
        await Task.Delay(500);
        Check(Math.Abs(_orbit.Yaw) < 0.01 && Math.Abs(_orbit.Pitch) < 0.01, "1 looks from the front");
        DebugViewKey(Key.D7);
        await Task.Delay(500);
        Check(_stageView.Eye.Y > 3 && Math.Abs(_stageView.Eye.X - _orbit.Target.X) < 0.1, "7 looks from above");
        SelectStage(Stage.Objects[1].Id);
        DebugViewKey(Key.F);
        await Task.Delay(500);
        Check((_orbit.Target - new Vector3(3, 0, -2)).Length() < 0.2, $"F goes to what is selected ({_orbit.Target})");

        // The camera of the design: by its wire, by the view, and what it films.
        DebugViewKey(Key.Home);
        DebugViewKey(Key.D1, ModifierKeys.Control);
        await Task.Delay(500);
        SelectRow(RowCamera);
        await Task.Delay(200);
        var before = DesignCamera().Eye;
        DebugViewKey(Key.G);
        foreach (var key in new[] { Key.Y, Key.D2, Key.Enter }) DebugViewKey(key);
        Check((DesignCamera().Eye - before - new Vector3(0, 2, 0)).Length() < 0.1, $"the camera is moved like anything else ({before} to {DesignCamera().Eye})");
        DebugViewKey(Key.D3);
        await Task.Delay(500);
        CameraFromView();
        Check((DesignCamera().Eye - _stageView.Eye).Length() < 0.1, "the camera takes the place of the view");
        var picture = CaptureVisualizerPreview();
        Check(picture is { Length: > 500 } && _view3D && VisualizerLayer.Visibility == Visibility.Hidden && ReferenceEquals(_stage!.Parent, DirectorStageHost), "the picture of the design is taken without leaving the 3D view");
        DebugView(false);
        await Task.Delay(400);
        Check(VisualizerLayer.Visibility == Visibility.Visible && ReferenceEquals(_stage!.Parent, VisualizerCanvas), "the stage is back in the design");
        return fail;
    }
}
