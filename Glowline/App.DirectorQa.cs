using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The Director's part of the snapshot run (GLOWLINE_QA_DIRECTOR).
public partial class App
{
    static async Task SnapshotDirectorAsync(FullscreenWindow window, string dir)
    {
        void Shot(string name)
        {
            using (window.DebugStillStage())
            {
                window.UpdateLayout();
                SnapshotWindow(window, Path.Combine(dir, $"director-{name}.png"), Colors.Black);
            }
            Log.Write($"director {name}: {window.DebugStage()}");
        }

        window.DebugResize(1920, 1080);
        window.DebugSetVisualizer(true, "", editing: true);
        await Task.Delay(3500);
        Shot("empty");

        window.DebugSetStage(DemoStage(), 0);
        await Task.Delay(1200);
        foreach (var tab in new[] { "Designs", "Background", "Elements", "Text", "Stage:Objects", "Stage:Scene", "Stage:Quality", "Sound" })
        {
            window.DebugDirectorTab(tab);
            await Task.Delay(1100);
            Shot("tab-" + tab.Replace(":", "-").ToLowerInvariant());
        }
        window.DebugDirectorTab("Stage:Quality");
        window.DebugScrollLibrary(5000);
        await Task.Delay(300);
        Shot("tab-stage-quality-bottom");
        window.DebugDirectorTab("Stage:Objects");
        window.DebugScrollInspector(700);
        await Task.Delay(300);
        Shot("inspector-middle");
        window.DebugScrollInspector(5000);
        await Task.Delay(300);
        Shot("inspector-bottom");

        // Every shape in a grid, then every finish on one shape and every light.
        var shapes = new Stage3D { Move = StageCameraMove.Still, Pitch = 8, Distance = 8.5 };
        var all = Enum.GetValues<StageShape>();
        for (var i = 0; i < all.Length; i++)
            shapes.Objects.Add(new StageObject
            {
                Kind = StageKind.Shape, Shape = all[i], X = (i % 4 - 1.5) * 2.4, Y = (1 - i / 4) * 1.9, Scale = 0.75, RotationX = 18, RotationY = 28,
                Cover = all[i] is StageShape.Card or StageShape.Disc, Color = new[] { "#5B6CFF", "#FF6B8A", "#3DC8A5", "#FFB36B" }[i % 4], Depth = 0.35,
            });
        window.DebugSetStage(shapes);
        window.DebugSetVisualizer(true, "", editing: false);
        await Task.Delay(900);
        Shot("shapes");
        var finishes = new Stage3D { Move = StageCameraMove.Still, Pitch = 6, Distance = 8 };
        var looks = Enum.GetValues<StageFinish>();
        for (var i = 0; i < looks.Length; i++)
        {
            finishes.Objects.Add(new StageObject { Kind = StageKind.Shape, Shape = StageShape.Knot, Finish = looks[i], Color = "#FF8A5B", X = (i - 2.5) * 1.8, Y = 0.9, Scale = 0.8 });
            finishes.Objects.Add(new StageObject { Text = looks[i].ToString(), Finish = looks[i], Color = "#7C9BFF", X = (i - 2.5) * 1.8, Y = -1.1, Scale = 0.45 });
        }
        foreach (var light in Enum.GetValues<StageLight>())
        {
            finishes.Light = light;
            window.DebugSetStage(finishes);
            await Task.Delay(700);
            Shot("finishes-" + light.ToString().ToLowerInvariant());
        }

        // As it plays, at every level.
        window.DebugSetStage(DemoStage());
        foreach (var level in new[] { StageQualityLevel.Auto, StageQualityLevel.Still, StageQualityLevel.Low, StageQualityLevel.Medium, StageQualityLevel.High, StageQualityLevel.Ultra })
        {
            StageQualityService.Choose(level);
            await Task.Delay(1500);
            Shot("play-" + level.ToString().ToLowerInvariant());
            Log.Write($"director pace {level}: " + await window.DebugStagePaceAsync());
        }
        StageQualityService.Choose(StageQualityLevel.Auto);

        // Editing in the light theme and in small windows.
        ThemePaletteService.SetInterfaceTheme(InterfaceTheme.Light);
        window.ApplyInterfaceTheme();
        window.DebugSetVisualizer(true, null, editing: true);
        window.DebugSetStage(DemoStage(), 1);
        window.DebugDirectorTab("Stage:Objects");
        await Task.Delay(1000);
        Shot("light");
        ThemePaletteService.SetInterfaceTheme(InterfaceTheme.Dark);
        window.ApplyInterfaceTheme();
        foreach (var (w, h) in new[] { (1366, 768), (960, 680) })
        {
            window.DebugResize(w, h);
            await Task.Delay(900);
            Shot($"{w}x{h}");
        }
        window.DebugResize(1600, 900);
        await Task.Delay(500);
        Log.Write("director pace editing: " + await window.DebugStagePaceAsync());
        // The picture of a saved design has its 3D in it.
        await window.DebugSaveVisualizerAsync("Con 3D");
        window.DebugDirectorTab("Designs");
        await Task.Delay(900);
        Shot("saved");
        window.DebugSetStage(new Stage3D());
        window.DebugSetVisualizer(false, null, editing: false);
        await Task.Delay(400);
    }

    static Stage3D DemoStage()
    {
        var stage = new Stage3D();
        stage.Objects.Add(new StageObject { Name = "Title", Text = "{title}", Finish = StageFinish.Metal, Color = "#FFC46B", Roughness = 0.2, Y = 1.15, Sway = 0.4 });
        stage.Objects.Add(new StageObject { Name = "Cover", Kind = StageKind.Shape, Shape = StageShape.Card, Cover = true, X = -2.3, Y = -0.5, RotationY = 24, Depth = 0.3, Scale = 1.1, Bob = 0.4 });
        stage.Objects.Add(new StageObject { Name = "Ring", Kind = StageKind.Shape, Shape = StageShape.Torus, Finish = StageFinish.Neon, Color = "#3DC8FF", Depth = 0.06, X = 2.4, Y = -0.6, RotationX = 60, SpinZ = 20, Moments = SongMoments.Verses });
        stage.Objects.Add(new StageObject { Name = "Gem", Kind = StageKind.Shape, Shape = StageShape.Gem, Finish = StageFinish.Glass, Color = "#9FE8FF", X = 2.4, Y = -0.6, Scale = 0.7, SpinY = 30, Moments = SongMoments.Intro | SongMoments.Breaks });
        return stage;
    }
}
