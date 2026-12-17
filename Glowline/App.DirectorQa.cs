using System;
using System.Collections.Generic;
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
    /// <summary>The snapshot run of the Director: a made-up song, and the parts that are asked for.</summary>
    async Task RunDirectorSnapshotAsync(string dir)
    {
        try
        {
            var track = new TrackInfo { Title = "Espresso", Artist = "Sabrina Carpenter", Album = "Short n' Sweet", DurationSeconds = 175 };
            Lyrics.OnSnapshot(new SessionSnapshot { Track = track, DurationSeconds = 175, PositionSeconds = 18, PlaybackStatus = "Paused", CapturedAt = DateTimeOffset.Now });
            PerfMark("services ready");
            for (var i = 0; i < 32 && !PerfRun && Lyrics.State is LyricsState.Idle or LyricsState.Searching; i++) await Task.Delay(250);
            Designs.Active.Visualizer.Enabled = true;
            var fullscreen = new FullscreenWindow(Settings, Media, Lyrics, CoverArt, AnimatedCover);
            PerfMark("window built");
            fullscreen.OpenForSnapshot();
            PerfMark("window open");
            await Task.Delay(500);
            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: false));
            await Task.Delay(700);
            if (PerfRun)
            {
                await RunPerfAsync(dir, fullscreen);
                return;
            }

            // GLOWLINE_QA_WEB=1 makes the pictures for the website, with the sample song only.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_WEB") == "1")
            {
                Lyrics.Sample = new SampleSong();
                fullscreen.DebugNoWords();
                Lyrics.OnSnapshot(new SessionSnapshot());
                fullscreen.DebugEditVisualizer(v => v.CopyFrom(VisualizerTemplates.All.First(t => t.Id == "Vinyl").Create()));
                fullscreen.DebugSetVisualizer(true, null, editing: true);
                await Task.Delay(6000);
                foreach (var layer in new[] { 0, 1, 2, 3 })
                {
                    fullscreen.DebugSelectLayer(layer);
                    await Task.Delay(600);
                    SnapshotWindow(fullscreen, Path.Combine(dir, $"web-editor-{layer}.png"), Colors.Black);
                }
                foreach (var template in VisualizerTemplates.All)
                    File.WriteAllBytes(Path.Combine(dir, $"web-{template.Id.ToLowerInvariant()}.png"), fullscreen.DebugDesignPicture(template.Create(), 1280, 720));
            }

            // GLOWLINE_QA_SCENE=1 captures the builder: layers, the dock, the inspector and the sound reactions.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_SCENE") == "1")
            {
                fullscreen.DebugSetVisualizer(true, "", editing: true);
                await Task.Delay(500);
                fullscreen.DebugBuildScene();
                await Task.Delay(700);
                Log.Write("scene: " + fullscreen.DebugScene());
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit.png"), Colors.Black);
                var sceneFailures = await fullscreen.DebugSceneChecksAsync();
                Log.Write(sceneFailures.Count == 0 ? "SCENE-QA OK" : "SCENE-QA FAIL: " + string.Join(" | ", sceneFailures));
                var overlaps = await fullscreen.DebugOverlapChecksAsync();
                Log.Write(overlaps.Count == 0 ? "OVERLAP-QA OK" : "OVERLAP-QA FAIL: " + string.Join(" | ", overlaps));
                fullscreen.DebugSelectLayer(1);
                await Task.Delay(400);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit-text.png"), Colors.Black);
                fullscreen.DebugScrollInspector(fullscreen.DebugInspectorExtent());
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit-text-bottom.png"), Colors.Black);
                fullscreen.DebugSelectLayer(2);
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit-shape.png"), Colors.Black);
                fullscreen.DebugDirectorTab("Settings:Sound");
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-tab.png"), Colors.Black);
                fullscreen.DebugDirectorTab("Add");
                fullscreen.DebugNudgeSelected(-0.05, 0.02);
                fullscreen.DebugUndo();
                await Task.Delay(300);
                fullscreen.DebugSetVisualizer(true, null, editing: false);
                await Task.Delay(700);
                Log.Write("scene (play): " + fullscreen.DebugScene());
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-play.png"), Colors.Black);
                fullscreen.DebugSetVisualizer(false, null, editing: false);
                await Task.Delay(500);
                Log.Write("scene (off): " + fullscreen.DebugScene());
            }

            // GLOWLINE_QA_DIRECTOR=1 captures the Director with a design: every tab, the loops, both themes, playing.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_DIRECTOR") == "1") await SnapshotDirectorAsync(fullscreen, dir);
            // GLOWLINE_QA_MCP=1 opens the line for AI apps until the file "stop" appears in the folder of the pictures.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_MCP") == "1") await SnapshotMcpAsync(fullscreen, dir);

            // GLOWLINE_QA_FILES_CHECK=1 saves and opens designs.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_FILES_CHECK") == "1")
            {
                fullscreen.DebugSetVisualizer(true, "", editing: true);
                await Task.Delay(400);
                var failures = await fullscreen.DebugFileChecksAsync();
                Log.Write(failures.Count == 0 ? "FILES-QA OK" : "FILES-QA FAIL: " + string.Join(" | ", failures));
            }
            // GLOWLINE_QA_MENUS=1 captures every option of the panels.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_MENUS") == "1")
            {
                fullscreen.DebugSetVisualizer(true, "", editing: true);
                await Task.Delay(400);
                // Every option of each menu, unfolded and scrolled.
                foreach (var menu in new[] { "background", "lyrics", "credits" })
                {
                    fullscreen.DebugSetVisualizer(true, null, editing: true, menu: menu);
                    await Task.Delay(300);
                    fullscreen.DebugExpandVisualizerOptions();
                    await Task.Delay(300);
                    var extent = fullscreen.DebugVisualizerMenuExtent();
                    for (var page = 0; page < 4; page++)
                    {
                        fullscreen.DebugScrollVisualizerMenu(page * 520);
                        await Task.Delay(150);
                        SnapshotWindow(fullscreen, Path.Combine(dir, $"visualizer-menu-{menu}-all-{page + 1}.png"), Colors.Black);
                        if ((page + 1) * 520 >= extent - 400) break;
                    }
                }
            }

            // GLOWLINE_QA_TOUR=1 captures every step of the tour.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_TOUR") == "1")
            {
                fullscreen.DebugSetVisualizer(true, "", editing: true);
                await Task.Delay(900);
                for (var step = 0; step < 8; step++)
                {
                    fullscreen.DebugTour("design", step);
                    await Task.Delay(900);
                    SnapshotWindow(fullscreen, Path.Combine(dir, $"tour-design-{step + 1}.png"), Colors.Black);
                }
                fullscreen.DebugCloseTour();
            }
            fullscreen.CloseForSnapshot();
        }
        catch (Exception ex)
        {
            Log.Write("snapshot: " + ex);
        }
        IsExiting = true;
        Shutdown(0);
    }

    static async Task SnapshotDirectorAsync(FullscreenWindow window, string dir)
    {
        void Shot(string name)
        {
            window.UpdateLayout();
            SnapshotWindow(window, Path.Combine(dir, $"director-{name}.png"), Colors.Black);
            Log.Write($"director {name}: {window.DebugScene()}");
        }

        window.DebugResize(1920, 1080);
        window.DebugSetVisualizer(true, "", editing: true);
        window.DebugDirectorTab("Add");
        await Task.Delay(1500);
        Shot("empty");

        window.DebugEditVisualizer(DemoDesign);
        await Task.Delay(900);
        Shot("design");
        // The timeline of the loops: an element, then one of its keys.
        window.DebugSelectLoop(1);
        window.DebugDockPage(motion: true);
        await Task.Delay(600);
        Shot("loop");
        window.DebugSelectLoop(1, key: 1);
        await Task.Delay(600);
        Shot("loop-key");
        window.DebugDockPage(motion: false);
        window.DebugGuides(true);
        window.DebugSelectLayer(2);
        await Task.Delay(400);
        Shot("guides");
        window.DebugGuides(false);

        // Files of the user.
        var files = Path.Combine(dir, "files");
        Directory.CreateDirectory(files);
        foreach (var file in new[] { QaFiles.Poster(files), QaFiles.Picture(files) }) await window.DebugImportAsync(file);
        window.DebugDirectorTab("Media");
        await Task.Delay(900);
        Shot("files");
        window.DebugEditVisualizer(DemoDesign);
        foreach (var tab in new[] { "Designs", "Background", "Add", "Colors", "Settings:Sound", "Settings:Ai" })
        {
            window.DebugDirectorTab(tab);
            await Task.Delay(900);
            Shot("tab-" + tab.Replace(":", "-").ToLowerInvariant());
        }
        window.DebugDirectorTab("Add");
        foreach (var (name, at) in new[] { ("middle", 560), ("lower", 1120), ("bottom", 5000) })
        {
            window.DebugScrollLibrary(at);
            await Task.Delay(200);
            Shot("tab-add-" + name);
        }
        await window.DebugGalleryAsync(Shot);
        window.DebugEditVisualizer(DemoDesign);

        foreach (var (w, h) in new[] { (1366, 768), (960, 680) })
        {
            window.DebugResize(w, h);
            await Task.Delay(900);
            Shot($"{w}x{h}");
        }
        window.DebugResize(1600, 900);
        await Task.Delay(500);
        await window.DebugSaveVisualizerAsync("Night drive");
        window.DebugDirectorTab("Designs");
        await Task.Delay(900);
        Shot("saved");
        window.DebugSetVisualizer(true, null, editing: false);
        await Task.Delay(1500);
        Shot("play");
        window.DebugSetVisualizer(false, null, editing: false);
        await Task.Delay(400);
    }

    static async Task SnapshotMcpAsync(FullscreenWindow window, string dir)
    {
        window.DebugResize(1920, 1080);
        window.DebugSetVisualizer(true, "", editing: true);
        window.DebugDirectorTab("Settings:Ai");
        await Task.Delay(1500);
        Settings.Settings.AiAccess = true;
        window.SyncAiAccess();
        window.DebugDirectorTab("Settings:Ai");
        File.WriteAllText(Path.Combine(dir, "ready"), "");
        for (var i = 0; i < 1800 && !File.Exists(Path.Combine(dir, "stop")); i++) await Task.Delay(100);
        await Task.Delay(1500);
        window.UpdateLayout();
        SnapshotWindow(window, Path.Combine(dir, "mcp-result.png"), Colors.Black);
        Settings.Settings.AiAccess = false;
        window.SyncAiAccess();
    }

    /// <summary>A design with a bit of everything: a glass card, the cover as a record, the title, soft lights and a spectrum.</summary>
    static void DemoDesign(DesignVisualizer v)
    {
        (v.BackgroundKind, v.BackgroundColor, v.BackgroundColor2, v.BackgroundGradientAngle) = (VisualizerBackgroundKind.Color, "#15132B", "#4A1D4F", 60);
        (v.LyricsX, v.LyricsY, v.LyricsWidthPercent, v.LyricsScale, v.LyricsOrder, v.ShowCredits) = (0.68, 0.46, 52, 1.2, 5, false);
        const double aspect = 16 / 9.0;
        v.Layers.Clear();
        v.Layers.Add(new SceneLayer { Name = "Light", Kind = SceneLayerKind.Shape, Shape = SceneShape.Ellipse, Fill = "#FF4F8B", Opacity = 0.5, Blur = 60, X = 0.18, Y = 0.3, Width = 0.42, Height = 0.6, Order = 1, Loop = LoopAnimation.Create(LoopPreset.Float) });
        v.Layers.Add(new SceneLayer { Name = "Record", Kind = SceneLayerKind.Cover, CornerRadius = 0.5, BorderThickness = 10, BorderColor = "#141418", ShadowOpacity = 0.6, X = 0.21, Y = 0.4, Width = 0.24, Height = 0.24 * aspect, Order = 2, Loop = LoopAnimation.Create(LoopPreset.Spin) });
        v.Layers.Add(new SceneLayer { Name = "Title", Kind = SceneLayerKind.Text, Text = "{title}", Weight = "Bold", FontSize = 64, ShadowColor = "#FF3D9A", ShadowBlur = 34, ShadowOpacity = 1, X = 0.21, Y = 0.72, Width = 0.36, Height = 0.1, Order = 3 });
        v.Layers.Add(new SceneLayer { Name = "Artist", Kind = SceneLayerKind.Text, Text = "{artist}", Weight = "Normal", FontSize = 32, Opacity = 0.8, X = 0.21, Y = 0.79, Width = 0.36, Height = 0.06, Order = 4 });
        v.Layers.Add(new SceneLayer { Name = "Music", Kind = SceneLayerKind.Spectrum, Spectrum = SpectrumStyle.Mirror, Fill = "#FF8AB8", Fill2 = "#7C9BFF", X = 0.68, Y = 0.88, Width = 0.5, Height = 0.12, Order = 6 });
    }
}
