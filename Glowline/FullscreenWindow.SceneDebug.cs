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

    /// <summary>Opens a tab of the Director by name, and a section of it: "Settings:Ai".</summary>
    public void DebugDirectorTab(string name)
    {
        var parts = name.Split(':');
        if (parts.Length > 1) _settingsSection = Enum.Parse<SettingsSection>(parts[1]);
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

    public void DebugGuides(bool on) => ShowPictureGuides(on);

    public void DebugSelectLoop(int layer, int key = -1)
    {
        var row = Visualizer.Layers[layer].Id;
        SelectRow(row);
        if (key >= 0 && LoopOf(row) is { } loop) SelectLoopKey(row, loop.Keys[key]);
    }

    public void DebugDockPage(bool motion)
    {
        _dockMotion = motion;
        RebuildDock();
        DirectorInspectorScroll.ScrollToTop();
    }

    public Task DebugImportAsync(string path) => ImportPicturesAsync(new[] { path });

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
        var ball = AddSceneLayer(SceneLayerKind.Shape)!;
        SetLoop(ball.Id, LoopAnimation.Create(LoopPreset.Spin));
        await Task.Delay(600);
        check(_timeline.Rows.Count == 1 && DirectorTimeline.Visibility == Visibility.Visible, "the first loop brings the timeline");
        double Angle() => _scene[ball.Id].Rotate.Angle;
        var turned = Angle();
        await Task.Delay(300);
        check(turned != Angle(), "a loop plays while the song is paused");
        ToggleLoops();
        await Task.Delay(120);
        turned = Angle();
        await Task.Delay(300);
        check(turned == Angle(), "its own button stops it");
        GoToMoment(ball.Loop!, 0.5);
        AddLoopKeyHere();
        check(ball.Loop!.Keys.Count == 3 && SelectedLoopKey is { At: > 0.49 and < 0.51 } middle && Math.Abs(middle.RotationZ - 180) < 2, "a new key takes the pose of its moment");
        var place = ball.X;
        check(DebugKey(Key.Right) && ball.X == place && SelectedLoopKey!.X > 0, "with a key in use the arrows move the key, not the element");
        check(_dockHasKey, "the inspector has the values of the key");
        check(DebugKey(Key.Delete) && ball.Loop.Keys.Count == 2 && Visualizer.Layers.Contains(ball), "Delete removes the key and not the element");
        ToggleLoops();
        check(LoopsRun, "and the loops go on");

        var flat = AddSceneLayer(SceneLayerKind.Shape, "", 1)!;
        SetLoop(flat.Id, LoopAnimation.Create(LoopPreset.Slide));
        await Task.Delay(300);
        var (from, x) = (_scene[flat.Id].Move.X, flat.X);
        await Task.Delay(300);
        check(_timeline.Rows.Count == 2 && Math.Abs(_scene[flat.Id].Move.X - from) > 1 && flat.X == x, "an element moves with its loop and keeps its place");
        SelectLoopKey(flat.Id, flat.Loop!.Keys[1]);
        await Task.Delay(120);
        check(Math.Abs(_scene[flat.Id].Move.X - flat.Loop.Keys[1].X * VisualizerLayer.ActualWidth) < 1.5, "a picked key is what the picture shows");
        DeleteSceneLayer(flat.Id);
        DeleteSceneLayer(ball.Id);
        await Task.Delay(400);
        check(_timeline.Rows.Count == 0 && DirectorTimeline.Visibility == Visibility.Collapsed, "without the last loop the timeline goes away");
    }

    /// <summary>The strip over the picture: lining up, snapping and the guides; and every tile of the Add tab.</summary>
    async Task CheckToolsAsync(Action<bool, string> check)
    {
        bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
        SelectLayer(null);
        check(!DirectorAlignTools.IsEnabled, "with nothing selected there is nothing to line up");
        var box = AddSceneLayer(SceneLayerKind.Shape)!;
        (box.Width, box.Height, box.X, box.Y) = (0.2, 0.1, 0.4, 0.4);
        check(DirectorAlignTools.IsEnabled, "a new element can be lined up");
        AlignSelected(AlignTo.Left);
        AlignSelected(AlignTo.Bottom);
        check(Near(box.X, 0.1) && Near(box.Y, 0.95), $"left and bottom ({box.X}, {box.Y})");
        AlignSelected(AlignTo.Right);
        AlignSelected(AlignTo.Top);
        check(Near(box.X, 0.9) && Near(box.Y, 0.05), $"right and top ({box.X}, {box.Y})");
        AlignSelected(AlignTo.Center);
        AlignSelected(AlignTo.Middle);
        check(Near(box.X, 0.5) && Near(box.Y, 0.5), $"center and middle ({box.X}, {box.Y})");
        box.Rotation = 90;
        AlignSelected(AlignTo.Left);
        var aspect = VisualizerCanvas.ActualWidth / VisualizerCanvas.ActualHeight;
        check(Math.Abs(box.X - 0.05 / aspect) < 1e-6, $"a turned element is lined up by what is seen ({box.X})");
        box.Locked = true;
        var kept = box.X;
        AlignSelected(AlignTo.Right);
        check(box.X == kept, "a locked element stays");
        ShowPictureGuides(true);
        var (at, guide) = SnapAxis(1 / 3.0 + 0.001, 0, VisualizerCanvas.ActualWidth, "", horizontal: true);
        check(GuidesShown && _pictureGuides!.Children.Count == 12 && Near(at, 1 / 3.0) && guide is not null, "with the guides things snap to the thirds");
        check(CaptureVisualizerPreview() is { Length: > 500 } && GuidesShown, "the picture of a design is taken without the guides");
        ShowPictureGuides(false);
        check(!GuidesShown, "and they can be hidden");
        DeleteSceneLayer(box.Id);

        OpenVisualizerMenu(VisualizerMenuKind.Lyrics);
        var (x, y) = (Visualizer.LyricsX, Visualizer.LyricsY);
        AlignSelected(AlignTo.Left);
        check(DirectorAlignTools.IsEnabled && Near(Visualizer.LyricsX, Visualizer.LyricsWidthPercent / 200), "the lyrics can be lined up too");
        (Visualizer.LyricsX, Visualizer.LyricsY) = (x, y);
        OnVisualizerEdited(reloadBackground: false);
        CloseVisualizerMenu();

        ShowDirectorTab(DirectorTab.Add);
        RebuildLibrary();
        var tiles = DirectorDynamic.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().SelectMany(g => g.Children.OfType<System.Windows.Controls.Button>()).ToList();
        // The picture of the user opens a dialog and the last two belong to the song.
        var own = tiles.Where(t => !Equals(t.ToolTip, Localization.Loc.T("SceneKindImage"))).SkipLast(2).ToList();
        check(tiles.Count == own.Count + 3 && own.Count == 17, $"the Add tab has its tiles ({tiles.Count}, {own.Count})");
        foreach (var tile in own)
        {
            var had = Visualizer.Layers.Count;
            tile.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            check(Visualizer.Layers.Count == had + 1 && _scene.ContainsKey(Visualizer.Layers[^1].Id), $"the tile '{tile.ToolTip}' adds one element");
            if (SelectedLayer is { } added) DeleteSceneLayer(added.Id);
        }
        await Task.Delay(50);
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

        await CheckLoopsAsync(Check);
        await CheckToolsAsync(Check);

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
        SetLoop(looped.Id, LoopAnimation.Create(LoopPreset.Pulse));
        foreach (var (width, height) in new[] { (1920d, 1080d), (1600d, 900d), (1366d, 768d), (1280d, 720d), (960d, 680d) })
        {
            DebugResize(width, height);
            await Task.Delay(400);
            UpdateLayout();
            var parts = new (string Name, FrameworkElement Element)[]
            {
                ("picture", VisualizerLayer), ("library", DirectorLibrary), ("inspector", DirectorInspector), ("timeline", DirectorTimeline),
                ("tools", DirectorTools), ("motion button", DirectorMotionButton), ("play button", DirectorPlayButton), ("done button", VisualizerDoneButton), ("time", DirectorTime),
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
        SetLoop(looped.Id, null);
        DebugResize(1600, 900);
        await Task.Delay(300);
        return fail;
    }
}
