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

    public void DebugDockTab(int tab)
    {
        _dockTab = tab;
        RebuildDock();
    }

    public void DebugScrollDock(double offset)
    {
        _dockScroll?.UpdateLayout();
        _dockScroll?.ScrollToVerticalOffset(offset);
        _dockScroll?.UpdateLayout();
    }

    public double DebugDockExtent() => _dockScroll?.ExtentHeight ?? 0;

    public string DebugScene() =>
        $"layers={Visualizer.Layers.Count} items={_scene.Count} selected={_selectedLayerId} dock={_dockOpen} demo={_sceneDemo} " +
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

    /// <summary>Exercises the builder end to end and returns what went wrong (empty when everything held).</summary>
    public async Task<List<string>> DebugSceneChecksAsync()
    {
        var fail = new List<string>();
        void Check(bool ok, string what) { if (!ok) fail.Add(what); }
        var v = Visualizer;

        Check(v.Layers.Count == 4, $"four layers were built (got {v.Layers.Count})");
        Check(_scene.Count == 4, $"four layers are drawn (got {_scene.Count})");
        Check(_dockOpen, "the dock is open while editing");

        // Sound reactions: with the demo beat the cover (bass -> size) must pulse above 1 at some moment.
        var cover = v.Layers[0];
        var maxScale = 0.0;
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(30);
            if (_scene.TryGetValue(cover.Id, out var item)) maxScale = Math.Max(maxScale, item.Scale.ScaleX);
        }
        Check(maxScale > 1.01, $"the cover reacts to the bass (max scale {maxScale:F3})");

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

        // Interface style swap.
        var app = Application.Current.Resources;
        var previousStyle = InterfaceStyleService.Current;
        InterfaceStyleService.Apply(InterfaceStyle.Classic);
        Check(((CornerRadius)app["UiRadiusControl"]).TopLeft == 9, "classic keeps the soft corners");
        InterfaceStyleService.Apply(InterfaceStyle.Studio);
        Check(((CornerRadius)app["UiRadiusControl"]).TopLeft == 4, "studio uses sharp corners");
        InterfaceStyleService.Apply(InterfaceStyle.Terminal);
        Check(((CornerRadius)app["UiRadiusControl"]).TopLeft == 0, "terminal has square corners");
        InterfaceStyleService.Apply(previousStyle);
        return fail;
    }
}

// Hooks for the snapshot run: the dock, the edit menus and the quick settings must never overlap.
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

    /// <summary>Returns what overlapped (empty when the surfaces kept apart). Opens each menu at two window widths.</summary>
    public async Task<List<string>> DebugOverlapChecksAsync()
    {
        var fail = new List<string>();
        foreach (var width in new[] { 1600d, 1000d, 700d })
        {
            DebugResize(width, 900);
            await Task.Delay(300);
            foreach (var kind in new[] { VisualizerMenuKind.Lyrics, VisualizerMenuKind.Background, VisualizerMenuKind.Credits })
            {
                OpenVisualizerMenu(kind, kind == VisualizerMenuKind.Lyrics ? VisualizerLyricsBox : VisualizerEditBar);
                await Task.Delay(260);
                UpdateLayout();
                if (DebugOverlap(DebugBoundsOf(VisualizerMenu), DebugBoundsOf(_dock!)))
                    fail.Add($"{kind} menu overlaps the dock at {width}");
                if (VisualizerMenu.Visibility == Visibility.Visible && DebugOverlap(DebugBoundsOf(VisualizerMenu), DebugBoundsOf(SettingsPanel)))
                    fail.Add($"{kind} menu overlaps the settings at {width}");
                CloseVisualizerMenu();
                await Task.Delay(200);
                if (!_dockOpen) fail.Add($"the dock did not come back after the {kind} menu at {width}");
            }
            OpenSettingsPanel();
            await Task.Delay(300);
            if (_dockOpen || (_dock is not null && DebugOverlap(DebugBoundsOf(_dock), DebugBoundsOf(SettingsPanel))))
                fail.Add($"the dock overlaps the settings at {width}");
            CloseSettingsPanel();
            await Task.Delay(350);
            if (!_dockOpen) fail.Add($"the dock did not come back after the settings at {width}");
        }
        DebugResize(1600, 900);
        await Task.Delay(300);
        return fail;
    }
}
