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
