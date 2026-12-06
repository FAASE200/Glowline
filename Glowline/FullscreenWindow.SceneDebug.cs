using System;
using System.Linq;
using Glowline.Models;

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
}
