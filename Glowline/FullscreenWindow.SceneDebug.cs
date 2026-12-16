using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Hooks for the snapshot run (GLOWLINE_QA_SCENE): build a scene, select things, switch dock tabs.
public partial class FullscreenWindow
{
    public void DebugBuildScene()
    {
        var v = Visualizer;
        v.Layers.Clear();
        _selectedLayerId = null;
        var cover = AddSceneLayer(SceneLayerKind.Cover)!;
        cover.X = 0.3; cover.Y = 0.45; cover.Height = 0.42; cover.Width = 0.42 * 1080 / 1920.0 * (VisualizerLayer.ActualHeight / Math.Max(1, VisualizerLayer.ActualHeight)) ;
        cover.Reactions.Add(new SceneReaction { Source = ReactionSource.Bass, Target = ReactionTarget.Scale, Amount = 0.12, Smooth = 0.4 });
        var text = AddSceneLayer(SceneLayerKind.Text)!;
        text.Text = "{title}\n{artist}";
        text.X = 0.72; text.Y = 0.2; text.FontSize = 54; text.Color = "#FFE7B3";
        text.Reactions.Add(new SceneReaction { Source = ReactionSource.Beat, Target = ReactionTarget.Glow, Amount = 1, Smooth = 0.5 });
        var shape = AddSceneLayer(SceneLayerKind.Shape)!;
        shape.X = 0.86; shape.Y = 0.62; shape.Fill = "#FF6B8A"; shape.Fill2 = "#FFB36B"; shape.Shape = SceneShape.Ellipse;
        shape.Reactions.Add(new SceneReaction { Source = ReactionSource.Pulse, Target = ReactionTarget.Scale, Amount = 0.25, Smooth = 0.3 });
        var spectrum = AddSceneLayer(SceneLayerKind.Spectrum)!;
        spectrum.X = 0.5; spectrum.Y = 0.86; spectrum.Width = 0.7; spectrum.Height = 0.16;
        spectrum.Fill = "#4DA3FF"; spectrum.Fill2 = "#FF6B8A";
        _sceneDemoForced = true;
        SceneStructureChanged(spectrum.Id);
    }

    public void DebugSelectLayer(int index)
    {
        var layers = Visualizer.Layers;
        if (index >= 0 && index < layers.Count) SelectLayer(layers[index].Id);
        else SelectLayer(null);
    }

    /// <summary>Opens a tab of the Director by name, and a section of it: "Settings:Quality", "Add:2D".</summary>
    public void DebugDirectorTab(string name)
    {
        var parts = name.Split(':');
        if (parts.Length > 1 && parts[0] == "Add") _addFlat = parts[1] == "2D";
        else if (parts.Length > 1) _settingsSection = Enum.Parse<SettingsSection>(parts[1]);
        ShowDirectorTab(Enum.Parse<DirectorTab>(parts[0]));
        RebuildLibrary();
    }

    public void DebugScrollInspector(double offset)
    {
        DirectorInspectorScroll.UpdateLayout();
        DirectorInspectorScroll.ScrollToVerticalOffset(offset);
        DirectorInspectorScroll.UpdateLayout();
    }

    public double DebugInspectorExtent() => DirectorInspectorScroll.ExtentHeight;

    public void DebugScrollLibrary(double offset)
    {
        DirectorLibraryScroll.UpdateLayout();
        DirectorLibraryScroll.ScrollToVerticalOffset(offset);
        DirectorLibraryScroll.UpdateLayout();
    }

    /// <summary>The snapshot cannot copy a picture that lives in the graphics card: it is lent an ordinary one.</summary>
    public IDisposable DebugStillStage()
    {
        if (_stage is not { Live: true } stage) return new Restore(() => { });
        var live = stage.Source;
        stage.Source = stage.Still();
        return new Restore(() => stage.Source = live);
    }

    sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>Replaces the 3D stage with the given objects.</summary>
    public void DebugSetStage(Stage3D stage, int select = -1)
    {
        Visualizer.Stage = stage;
        StageStructureChanged(select >= 0 && select < stage.Objects.Count ? stage.Objects[select].Id : null);
        RefreshDockValues();
    }

    /// <summary>Pictures per second of the 3D stage and the share of one processor core the app used meanwhile.</summary>
    public async Task<string> DebugStagePaceAsync(int milliseconds = 3000)
    {
        if (_stage is not { } stage) return "no stage";
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var (pictures, cpu, clock) = (stage.Pictures, process.TotalProcessorTime, System.Diagnostics.Stopwatch.StartNew());
        // The longest wait between two pictures: a verse change must not be felt.
        double longest = 0, last = 0;
        var seen = stage.Pictures;
        void Watch(object? sender, EventArgs e)
        {
            if (stage.Pictures == seen) return;
            seen = stage.Pictures;
            var at = clock.Elapsed.TotalMilliseconds;
            if (last > 0) longest = Math.Max(longest, at - last);
            last = at;
        }
        System.Windows.Media.CompositionTarget.Rendering += Watch;
        await Task.Delay(milliseconds);
        System.Windows.Media.CompositionTarget.Rendering -= Watch;
        process.Refresh();
        var seconds = clock.Elapsed.TotalSeconds;
        return FormattableString.Invariant($"{(stage.Pictures - pictures) / seconds:F1} pictures/s, longest wait {longest:F0} ms, cpu {(process.TotalProcessorTime - cpu).TotalSeconds / seconds * 100:F0}% of one core, {process.WorkingSet64 >> 20} MB");
    }

    /// <summary>Feeds the 3D lyrics; null gives them back to the song.</summary>
    public void DebugStageLyrics(Func<(IReadOnlyList<LrcLine> Lines, double Position)>? probe) => _lyricProbe = probe;

    public bool DebugStageDrawn => _stage is { Live: true, Pictures: > 0 };

    public bool DebugFlatLyricsHidden => _flatLyricsHidden;

    /// <param name="row">An id, "#camera", the place of a 3D object in the list, or "layer" for the last flat one.</param>
    public void DebugSelectLoop(string row, int key = -1)
    {
        if (row == "layer") row = Visualizer.Layers[^1].Id;
        else if (row.Length < 3 && int.TryParse(row, out var i)) row = Stage.Objects[i].Id;
        SelectRow(row);
        if (key >= 0 && LoopOf(row) is { } loop) SelectLoopKey(row, loop.Keys[key]);
    }

    /// <summary>What of the 3D engine is in memory.</summary>
    public static string DebugEngine()
    {
        GC.Collect();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var modules = process.Modules.Cast<System.Diagnostics.ProcessModule>().Select(m => m.ModuleName.ToLowerInvariant()).ToHashSet();
        var parts = string.Join('+', AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name ?? "").Where(n => n.StartsWith("Vortice", StringComparison.Ordinal) || n.StartsWith("SharpGen", StringComparison.Ordinal) || n == "LibTessDotNet"));
        return $"libraries={parts} compiler={modules.Any(m => m.StartsWith("d3dcompiler", StringComparison.Ordinal))} d3d11={modules.Contains("d3d11.dll")} private={process.PrivateMemorySize64 >> 20} MB threads={process.Threads.Count}";
    }

    public void DebugDockPage(bool motion)
    {
        _dockMotion = motion;
        RebuildDock();
        DirectorInspectorScroll.ScrollToTop();
    }

    public Task DebugImportAsync(string path, bool solid) => ImportFilesAsync(new[] { path }, solid ? ImportAs.Solid : ImportAs.Flat);

    public void DebugEditStage(Action<Stage3D> edit)
    {
        edit(Stage);
        StageStructureChanged(_selectedStageId);
    }

    public void DebugAddStage(string key)
    {
        if (StagePresets.FirstOrDefault(p => p.Key == key) is { } preset) AddStageObject(preset);
    }

    public string DebugStage() =>
        $"objects={Stage.Objects.Count} drawn={_stageItems.Count} size={_stageSize.Width}x{_stageSize.Height} live={_stage?.Live} " +
        $"level={StageQualityService.Choice}/{StageQualityService.Level} best={StageQualityService.Best} gpu={_stage?.Renderer?.GpuMilliseconds:F2}ms " +
        $"adapter={_stage?.Renderer?.Adapter} measured={StageQualityService.Hardware?.MeasuredMs:F2}ms gaveUp={_stage?.GaveUp} scale={_editorScale:F3}";

    public string DebugScene() =>
        $"layers={Visualizer.Layers.Count} items={_scene.Count} selected={_selectedLayerId} director={_directorOpen} demo={_sceneDemo} " +
        string.Join(" ", _scene.Values.Select(i => $"[{i.Layer.Kind} {i.Width:F0}x{i.Height:F0} z={System.Windows.Controls.Panel.GetZIndex(i.Root)} sx={i.Scale.ScaleX:F2} op={i.Root.Opacity:F2}]"));

    /// <summary>Moves a layer through the same code path as a mouse drag would use (QA only).</summary>
    public void DebugNudgeSelected(double dx, double dy)
    {
        var layer = SelectedLayer;
        if (layer is null) return;
        layer.X += dx;
        layer.Y += dy;
        LayoutScene();
        PersistVisualizer();
    }

    public void DebugUndo() => UndoVisualizer();

    /// <summary>Raises a key press as if the user typed it (QA only).</summary>
    bool DebugKey(Key key)
    {
        var source = PresentationSource.FromVisual(this);
        if (source is null) return false;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        return HandleSceneKey(args);
    }

    /// <summary>The timeline is only there for loops, and its keys can be added, moved and edited on the picture.</summary>
    async Task CheckLoopsAsync(Action<bool, string> check)
    {
        check(_timeline.Rows.Count == 0 && DirectorTimeline.Visibility == Visibility.Collapsed, "without loops there is no timeline");
        var ball = Stage.Objects[0];
        SelectStage(ball.Id);
        SetLoop(ball.Id, LoopAnimation.Create(LoopPreset.Spin, flat: false));
        await Task.Delay(600);
        check(_timeline.Rows.Count == 1 && DirectorTimeline.Visibility == Visibility.Visible, "the first loop brings the timeline");
        System.Numerics.Matrix4x4 World(StageObject o) => _stageItems.FirstOrDefault(i => i.Object == o).World;
        var turned = World(ball);
        await Task.Delay(300);
        check(turned != World(ball), "a loop plays while the song is paused");
        ToggleLoops();
        await Task.Delay(120);
        turned = World(ball);
        await Task.Delay(300);
        check(turned == World(ball), "its own button stops it");
        GoToMoment(ball.Loop!, 0.5);
        AddLoopKeyHere();
        check(ball.Loop!.Keys.Count == 3 && SelectedLoopKey is { At: > 0.49 and < 0.51 } middle && Math.Abs(middle.RotationY - 180) < 2, "a new key takes the pose of its moment");
        var place = ball.X;
        check(DebugKey(Key.Right) && ball.X == place && SelectedLoopKey!.X > 0, "with a key in use the arrows move the key, not the element");
        _keyDragStart = SelectedLoopKey!.Clone();
        check(DragStageKey(new System.Numerics.Vector3(1, 0, 0), 2, 0, 0, 0) && SelectedLoopKey is { X: > 1, Scale: 2 } && ball.Scale != 2, "and so does a drag");
        check(_dockHasKey, "the inspector has the values of the key");
        check(DebugKey(Key.Delete) && ball.Loop.Keys.Count == 2 && Stage.Objects.Contains(ball), "Delete removes the key and not the element");
        ToggleLoops();
        check(LoopsRun, "and the loops go on");
        SetLoop(RowCamera, CameraLoop(LoopPreset.Orbit));
        await Task.Delay(300);
        var view = _stageView.Eye;
        await Task.Delay(300);
        check(view != _stageView.Eye && _timeline.Rows.Count == 2, "the camera has a loop too");
        SetLoop(RowCamera, null);

        // Flat layers have the same loops.
        var flat = AddSceneLayer(SceneLayerKind.Shape, "", 1)!;
        SetLoop(flat.Id, LoopAnimation.Create(LoopPreset.Slide, flat: true));
        await Task.Delay(300);
        var (from, x) = (_scene[flat.Id].Move.X, flat.X);
        await Task.Delay(300);
        check(Math.Abs(_scene[flat.Id].Move.X - from) > 1 && flat.X == x, "a flat layer moves with its loop and keeps its place");
        SelectLoopKey(flat.Id, flat.Loop!.Keys[1]);
        await Task.Delay(120);
        check(Math.Abs(_scene[flat.Id].Move.X - flat.Loop.Keys[1].X * VisualizerLayer.ActualWidth) < 1.5, "a picked key is what the picture shows");
        DeleteSceneLayer(flat.Id);
        SetLoop(ball.Id, null);
        await Task.Delay(400);
        check(_timeline.Rows.Count == 0 && DirectorTimeline.Visibility == Visibility.Collapsed, "without the last loop the timeline goes away");
    }

    /// <summary>Exercises the builder end to end and returns what went wrong (empty when everything held).</summary>
    public async Task<List<string>> DebugSceneChecksAsync()
    {
        var fail = new List<string>();
        void Check(bool ok, string what) { if (!ok) fail.Add(what); }
        var v = Visualizer;

        Check(v.Layers.Count == 4, $"four layers were built (got {v.Layers.Count})");
        Check(_scene.Count == 4, $"four layers are drawn (got {_scene.Count})");
        Check(_directorOpen, "the Director is open while editing");

        // Sound reactions: with the demo beat the cover (bass -> size) must pulse above 1 at some moment.
        var cover = v.Layers[0];
        var maxScale = 0.0;
        Check(!LoopsRun && _scene[cover.Id].Scale.ScaleX == 1, "nothing moves until it is asked to");
        ToggleLoops();
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(30);
            if (_scene.TryGetValue(cover.Id, out var item)) maxScale = Math.Max(maxScale, item.Scale.ScaleX);
        }
        Check(maxScale > 1.01, $"the cover reacts to the bass (max scale {maxScale:F3})");
        ToggleLoops();

        // Move, then undo.
        SelectLayer(v.Layers[2].Id);
        var before = (v.Layers[2].X, v.Layers[2].Y);
        await Task.Delay(800);
        DebugNudgeSelected(0.1, 0.05);
        Check(Math.Abs(v.Layers[2].X - (before.X + 0.1)) < 1e-6, "a nudge moves the layer");
        await Task.Delay(800);
        UndoVisualizer();
        Check(Math.Abs(v.Layers[2].X - before.X) < 1e-6 && Math.Abs(v.Layers[2].Y - before.Y) < 1e-6, "undo puts the layer back");

        // Keyboard: arrows, duplicate, delete, reorder.
        SelectLayer(v.Layers[2].Id);
        var x0 = v.Layers[2].X;
        Check(DebugKey(Key.Right), "the arrow key is used");
        Check(v.Layers[2].X > x0, "the arrow key nudges to the right");
        var count = v.Layers.Count;
        var id = v.Layers[2].Id;
        var source = PresentationSource.FromVisual(this);
        Check(source is not null, "the window has a presentation source");
        DuplicateSceneLayer(id);
        Check(v.Layers.Count == count + 1, "duplicate adds a layer");
        Check(SelectedLayer is not null && SelectedLayer.Id != id, "the copy is selected");
        var copyId = SelectedLayer!.Id;
        var orderBefore = StackEntries().Select(e => e.Key).ToList();
        ReorderStack(copyId, -1);
        var orderAfter = StackEntries().Select(e => e.Key).ToList();
        Check(orderBefore.IndexOf(copyId) - 1 == orderAfter.IndexOf(copyId), "send backward moves one place");
        DeleteSceneLayer(copyId);
        Check(v.Layers.Count == count, "delete removes the layer");
        Check(_scene.Count == count, "the deleted layer is no longer drawn");

        // Lyrics and credits take part in the stack.
        var stack = StackEntries().Select(e => e.Key).ToList();
        Check(stack.Contains("#lyrics") && stack.Contains("#credits"), "the stack lists lyrics and credits");
        Check(stack.Count == count + 2, "the stack lists every element once");

        // A layer cannot be dragged past what the limits allow.
        while (v.Layers.Count < SceneLimits.MaxLayers) v.Layers.Add(new SceneLayer { Kind = SceneLayerKind.Shape, Order = v.Layers.Count });
        var added = AddSceneLayer(SceneLayerKind.Text, "", 1) is not null;
        Check(!added, "the layer limit is enforced");
        while (v.Layers.Count > count) v.Layers.RemoveAt(v.Layers.Count - 1);
        SceneStructureChanged(v.Layers[0].Id);

        // Redo brings back what undo took away.
        SelectLayer(v.Layers[0].Id);
        await Task.Delay(800);
        var opacity = v.Layers[0].Opacity;
        v.Layers[0].Opacity = 0.4;
        SceneLayerEdited(v.Layers[0]);
        UndoVisualizer();
        Check(Math.Abs(Visualizer.Layers[0].Opacity - opacity) < 1e-6, "undo takes the opacity back");
        RedoVisualizer();
        Check(Math.Abs(Visualizer.Layers[0].Opacity - 0.4) < 1e-6, "redo applies the opacity again");
        UndoVisualizer();

        // 3D: add, pick on the picture, move with the keys, hide in a part of the song, duplicate, delete.
        DebugAddStage("StageSphere");
        // The engine was not loaded until now: the first picture takes a moment.
        for (var i = 0; i < 40 && _stageItems.Count == 0; i++) await Task.Delay(100);
        await Task.Delay(300);
        Check(SelectedStageObject is not null && _stage is not null, "a 3D object is added and selected");
        Check(_stage is { GaveUp: false } && _stageItems.Count == 1, "the 3D object is drawn: " + DebugStage());
        var middle = new Point(VisualizerLayer.ActualWidth / 2, VisualizerLayer.ActualHeight / 2);
        Check(PickStage(middle) == _selectedStageId, "a click in the middle finds the sphere");
        Check(PickStage(new Point(4, 4)) is null, "a click in the corner finds nothing");
        var ball = SelectedStageObject!;
        var ballX = ball.X;
        Check(DebugKey(Key.Right) && ball.X > ballX, "the arrow key moves the 3D object");
        DuplicateStageObject(ball.Id);
        Check(Stage.Objects.Count == 2 && _selectedStageId != ball.Id, "a 3D object is duplicated");
        await CheckLoopsAsync(Check);
        SelectRow(RowCamera);
        Check(_cameraSelected && SelectedStageObject is null, "the camera is selected in the timeline");
        SelectStage(Stage.Objects[1].Id);
        Check(!_cameraSelected, "and left when something else is");
        DeleteStageObject(Stage.Objects[1].Id);
        DeleteStageObject(Stage.Objects[0].Id);
        Check(!Stage.HasObjects && _stage is null, "without 3D objects the engine is gone");

        // 3D lyrics: only once, they take the place of the flat ones and give it back.
        // (Changes closer than a moment are one undo step, hence the waits.)
        await Task.Delay(1200);
        DebugAddStage("StageLyrics");
        await Task.Delay(1200);
        var solid = Stage.Lyrics;
        Check(solid is not null && _selectedStageId == solid.Id && _stageItems.Count > 0, "the 3D lyrics are added and drawn: " + DebugStage());
        Check(_flatLyricsHidden && VisualizerLyricsHandle.Visibility == Visibility.Collapsed, "the flat lyrics step aside");
        Check(_gizmo!.Scene.Shown, "the 3D lyrics have handles");
        Check(PickStage(middle) == solid?.Id, "a click in the middle finds the lyrics");
        DebugAddStage("StageLyrics");
        if (solid is not null) DuplicateStageObject(solid.Id);
        Check(Stage.Objects.Count == 1, "there is only one of them");
        if (solid is not null) solid.HideFlat = false;
        await Task.Delay(200);
        Check(!_flatLyricsHidden, "both kinds of lyrics can be shown");
        if (solid is not null) solid.HideFlat = true;
        await Task.Delay(200);
        Check(_flatLyricsHidden, "and the flat ones hidden again");
        UndoVisualizer();
        await Task.Delay(400);
        Check(!Stage.HasObjects && !_flatLyricsHidden && VisualizerLyricsFx.Opacity == 1, $"undo brings the flat lyrics back (objects {Stage.Objects.Count}, hidden {_flatLyricsHidden})");
        DebugAddStage("StageLyrics");
        await Task.Delay(500);
        if (Stage.Lyrics is { } gone) DeleteStageObject(gone.Id);
        Check(!Stage.HasObjects && !_flatLyricsHidden && VisualizerLyricsHandle.Visibility == Visibility.Visible, "deleting them brings the flat lyrics back");

        // The interface tokens the menus are drawn with.
        var app = Application.Current.Resources;
        Check(((CornerRadius)app["UiRadiusControl"]).TopLeft == 5, "the corners of the Director are small");
        return fail;
    }
}

// Hooks for the snapshot run: the panels of the Director and the picture must never overlap.
public partial class FullscreenWindow
{
    Rect DebugBoundsOf(FrameworkElement element) =>
        element.IsVisible && element.ActualWidth > 0
            ? element.TransformToVisual(this).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight))
            : Rect.Empty;

    static bool DebugOverlap(Rect a, Rect b)
    {
        if (a.IsEmpty || b.IsEmpty) return false;
        a.Intersect(b);
        return !a.IsEmpty && a.Width > 1 && a.Height > 1;
    }

    /// <summary>Returns what overlapped or left the window, at several window sizes.</summary>
    public async Task<List<string>> DebugOverlapChecksAsync()
    {
        var fail = new List<string>();
        var looped = Visualizer.Layers[0];
        SetLoop(looped.Id, LoopAnimation.Create(LoopPreset.Pulse, flat: true));
        foreach (var (width, height, free) in new[] { (1920d, 1080d, false), (1920d, 1080d, true), (1600d, 900d, true), (1366d, 768d, true), (1280d, 720d, false), (1280d, 720d, true), (960d, 680d, false), (960d, 680d, true) })
        {
            SetView3D(free);
            DebugResize(width, height);
            await Task.Delay(400);
            UpdateLayout();
            var parts = new (string Name, FrameworkElement Element)[]
            {
                ("picture", free ? DirectorViewport : VisualizerLayer), ("library", DirectorLibrary), ("inspector", DirectorInspector), ("timeline", DirectorTimeline),
                ("tools", DirectorTools), ("view tools", DirectorViewSide), ("play button", DirectorPlayButton), ("done button", VisualizerDoneButton), ("time", DirectorTime),
            };
            var window = new Rect(0, 0, VisualizerLayer.ActualWidth, VisualizerLayer.ActualHeight);
            for (var i = 0; i < parts.Length; i++)
            {
                var a = DebugBoundsOf(parts[i].Element);
                if (a.IsEmpty) fail.Add($"{parts[i].Name} is missing at {width}");
                else if (!Rect.Inflate(window, 1, 1).Contains(a)) fail.Add($"{parts[i].Name} leaves the window at {width}");
                for (var j = i + 1; j < parts.Length; j++)
                    if (DebugOverlap(a, DebugBoundsOf(parts[j].Element))) fail.Add($"{parts[i].Name} overlaps {parts[j].Name} at {width}");
            }
            OpenSettingsPanel();
            if (_settingsPanelOpen) fail.Add($"the quick settings opened over the Director at {width}");
        }
        SetView3D(false);
        SetLoop(looped.Id, null);
        DebugResize(1600, 900);
        await Task.Delay(300);
        return fail;
    }
}
