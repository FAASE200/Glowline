using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Glowline.Models;

namespace Glowline;

// Hooks for the snapshot run: starting, saving and opening designs, and going from Glowline to the Director.
public partial class FullscreenWindow
{
    public string DebugStart() => $"{Title} {WindowStyle} {WindowState} {ActualWidth:F0}x{ActualHeight:F0} editing={_visualizerEditing} open='{OpenDesign.Name}' changed={DesignChanged} tour={TourActive} focus={System.Windows.Input.Keyboard.FocusedElement?.GetType().Name}";

    public void DebugPreview(bool on)
    {
        _tour?.Finish(completed: false);
        if (on) EndVisualizerEditing();
        else HandleDirectorPreviewKey(Key.Escape);
    }

    /// <summary>Every template, every look, shape and filter, and the options of each kind.</summary>
    public async Task DebugGalleryAsync(Action<string> shot)
    {
        foreach (var template in VisualizerTemplates.All)
        {
            await ApplyVisualizerTemplate(template);
            await Task.Delay(700);
            shot("template-" + template.Id.ToLowerInvariant());
        }
        void Clear()
        {
            Visualizer.CopyFrom(new DesignVisualizer { Enabled = true, BackgroundKind = VisualizerBackgroundKind.Color, BackgroundColor = "#26324A", ShowCredits = false, LyricsY = 1.3 });
            ReapplyWholeVisualizer();
        }
        async Task Sheet(string name, SceneLayerKind kind, IReadOnlyList<Action<SceneLayer>> ways, int columns)
        {
            Clear();
            var rows = (ways.Count + columns - 1) / columns;
            for (var i = 0; i < ways.Count; i++)
                Visualizer.Layers.Add(new SceneLayer { Kind = kind, Order = i });
            for (var i = 0; i < ways.Count; i++)
            {
                var l = Visualizer.Layers[i];
                (l.X, l.Y, l.Width, l.Height) = ((i % columns + 0.5) / columns, (i / columns + 0.5) / rows, 0.8 / columns, 0.74 / rows);
                (l.Text, l.FontSize, l.Fill) = ("Glowline", 70, "#FF8A3D");
                ways[i](l);
                l.Normalize(_ => true, _ => true, f => f);
            }
            SceneStructureChanged(Visualizer.Layers[0].Id);
            await Task.Delay(700);
            shot(name);
        }
        foreach (var kind in new[] { SceneLayerKind.Text, SceneLayerKind.Cover, SceneLayerKind.Shape })
            await Sheet("looks-" + kind.ToString().ToLowerInvariant(), kind, SceneLooks.For(kind).Select(k => (Action<SceneLayer>)(l => SceneLooks.Wear(l, k))).ToList(), 3);
        await Sheet("shapes", SceneLayerKind.Shape, Enum.GetValues<SceneShape>().Select(s => (Action<SceneLayer>)(l => (l.Shape, l.CornerRadius, l.BorderThickness, l.Fill2, l.Height) = (s, 0.05, 5, "#FF3D9A", s == SceneShape.Line ? 0.02 : l.Height))).ToList(), 4);
        await Sheet("masks", SceneLayerKind.Cover, Enum.GetValues<SceneShape>().Where(s => s != SceneShape.Line).Select(s => (Action<SceneLayer>)(l => (l.Shape, l.BorderThickness, l.FlipX) = (s, 4, s > SceneShape.Star))).ToList(), 5);
        await Sheet("filters", SceneLayerKind.Cover, Enum.GetValues<SceneFilter>().Select(f => (Action<SceneLayer>)(l => (l.Filter, l.Fill, l.Fill2) = (f, "#16161D", "#FFE66B"))).ToList(), 4);
        await Sheet("patterns", SceneLayerKind.Shape, Enum.GetValues<ScenePattern>().Select(p => (Action<SceneLayer>)(l => (l.Pattern, l.Fill2, l.GradientAngle) = (p, "#FFF1E0", p == ScenePattern.Stripes ? 45 : 90))).ToList(), 3);
        await Sheet("spectrums", SceneLayerKind.Spectrum, Enum.GetValues<SpectrumStyle>().Select(s => (Action<SceneLayer>)(l => (l.Spectrum, l.Fill2) = (s, "#7C9BFF"))).ToList(), 3);
        await Sheet("particles", SceneLayerKind.Particles, Enum.GetValues<ParticleStyle>().Select(s => (Action<SceneLayer>)(l => (l.Particles, l.Count, l.Size, l.Fill2) = (s, 30, 18, "#FFFFFF"))).ToList(), 3);
        await Sheet("progress", SceneLayerKind.Progress, Enum.GetValues<ProgressStyle>().Select(s => (Action<SceneLayer>)(l => (l.Progress, l.Height, l.BarRatio) = (s, s == ProgressStyle.Ring ? 0.4 : 0.06, s == ProgressStyle.Ring ? 0.15 : 0.7))).ToList(), 2);
        await Sheet("texts", SceneLayerKind.Text, new Action<SceneLayer>[]
        {
            l => l.Text = "{line}", l => l.Text = "{position} / {duration}", l => l.Text = "{clock}\n{date}", l => (l.Curve, l.Text) = (180, "Half a circle"), l => (l.Curve, l.Text) = (-90, "A big smile"),
            l => (l.Curve, l.Text, l.FontSize, l.Width) = (360, "All the way around the ring ", 34, l.Height * VisualizerLayer.ActualHeight / VisualizerLayer.ActualWidth), l => (l.Text, l.Spacing) = ("Words that wrap and have room", 12),
            l => (l.Text, l.LineHeight) = ("Two lines that are close", 0.75), l => (l.Text, l.Outline, l.Align) = ("Right side", 4, VisualizerTextAlign.Right),
        }, 3);
        foreach (var kind in new[] { SceneLayerKind.Text, SceneLayerKind.Shape, SceneLayerKind.Cover, SceneLayerKind.Progress, SceneLayerKind.Particles })
        {
            Clear();
            AddWith(kind, l => { if (kind == SceneLayerKind.Cover) l.Filter = SceneFilter.Duotone; });
            await Task.Delay(500);
            shot("options-" + kind.ToString().ToLowerInvariant());
            DebugScrollInspector(520);
            await Task.Delay(200);
            shot("options-" + kind.ToString().ToLowerInvariant() + "-2");
        }
        await ApplyVisualizerTemplate(VisualizerTemplates.All.First(t => t.Id == "Orbit"));
        WholeDesign(ScenePalette.All.First(p => p.Id == "Sunset").Paint);
        await Task.Delay(600);
        shot("palette-sunset");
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
        AddWith(SceneLayerKind.Text, l => (l.Text, l.X, l.Rotation) = ("{title}", 0.1234, 12.5));
        AddWith(SceneLayerKind.Shape, l => l.Loop = LoopAnimation.Create(LoopPreset.Orbit));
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
}
