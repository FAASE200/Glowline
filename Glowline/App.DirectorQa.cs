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
            for (var i = 0; i < 32 && Lyrics.State is LyricsState.Idle or LyricsState.Searching; i++) await Task.Delay(250);
            Designs.Active.Visualizer.Enabled = true;
            var fullscreen = new FullscreenWindow(Settings, Media, Lyrics, CoverArt, AnimatedCover);
            fullscreen.OpenForSnapshot();
            await Task.Delay(500);
            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: false));
            await Task.Delay(700);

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

            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_ENGINE") == "1") await SnapshotEngineAsync(fullscreen);
            // GLOWLINE_QA_VIEW=1 uses the 3D view and captures it with each tool.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_VIEW") == "1") await SnapshotViewAsync(fullscreen, dir);
            // GLOWLINE_QA_DIRECTOR=1 captures the Director with a 3D design: every tab, every shape and finish, both themes, playing.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_DIRECTOR") == "1") await SnapshotDirectorAsync(fullscreen, dir);
            // GLOWLINE_QA_MCP=1 opens the line for AI apps until the file "stop" appears in the folder of the pictures.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_MCP") == "1") await SnapshotMcpAsync(fullscreen, dir);

            // GLOWLINE_QA_LYRICS3D=1 captures the 3D lyrics: every change of line, several scripts and how smooth they run.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_LYRICS3D") == "1") await SnapshotLyrics3DAsync(fullscreen, dir);
            // GLOWLINE_QA_FILES_CHECK=1 saves and opens designs.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_FILES_CHECK") == "1")
            {
                fullscreen.DebugSetVisualizer(true, "", editing: true);
                await Task.Delay(400);
                var failures = await fullscreen.DebugFileChecksAsync();
                Log.Write(failures.Count == 0 ? "FILES-QA OK" : "FILES-QA FAIL: " + string.Join(" | ", failures));
            }
            // GLOWLINE_QA_MENUS=1 captures every option of the panels that are not about 3D.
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

    static async Task SnapshotViewAsync(FullscreenWindow window, string dir)
    {
        void Shot(string name)
        {
            using (window.DebugStillStage())
            {
                window.UpdateLayout();
                SnapshotWindow(window, Path.Combine(dir, $"view-{name}.png"), Colors.Black);
            }
        }
        window.DebugResize(1600, 900);
        window.DebugSetVisualizer(true, "", editing: true);
        window.DebugDirectorTab("Add:3D");
        window.DebugSetStage(DemoStage(), 1);
        await Task.Delay(3000);
        Shot("design");
        window.DebugView(true);
        await Task.Delay(900);
        Shot("move");
        window.DebugView(true, "Rotate");
        await Task.Delay(400);
        Shot("rotate");
        window.DebugView(true, "Scale");
        window.DebugSelectStage(0);
        await Task.Delay(400);
        Shot("scale");
        window.DebugView(true);
        foreach (var key in new[] { System.Windows.Input.Key.G, System.Windows.Input.Key.X, System.Windows.Input.Key.D1 }) window.DebugViewKey(key);
        await Task.Delay(400);
        Shot("grab");
        window.DebugViewKey(System.Windows.Input.Key.Escape);
        window.DebugSelectCamera();
        window.DebugViewKey(System.Windows.Input.Key.Home);
        await Task.Delay(700);
        Shot("camera");
        window.DebugViewKey(System.Windows.Input.Key.D7);
        window.DebugViewKey(System.Windows.Input.Key.D5);
        await Task.Delay(700);
        Shot("top");
        window.DebugViewKey(System.Windows.Input.Key.D5);
        window.DebugSetStage(new Stage3D());
        await Task.Delay(900);
        Shot("empty");
        var failures = await window.DebugViewChecksAsync();
        Log.Write(failures.Count == 0 ? "VIEW-QA OK" : "VIEW-QA FAIL: " + string.Join(" | ", failures));
    }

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
        // The timeline of the loops: an element, one of its keys, then the camera.
        window.DebugSelectLoop(DemoTitle);
        await Task.Delay(1400);
        Shot("loop-object");
        window.DebugDockPage(motion: true);
        await Task.Delay(400);
        Shot("loop-inspector");
        window.DebugSelectLoop(DemoTitle, key: 1);
        await Task.Delay(600);
        Shot("loop-key");
        window.DebugScrollInspector(5000);
        await Task.Delay(300);
        Shot("loop-key-inspector");
        window.DebugSelectLoop("#camera");
        await Task.Delay(1400);
        Shot("loop-camera");

        // Files of the user: pictures in 2D and 3D, and a model.
        var files = Path.Combine(dir, "files");
        Directory.CreateDirectory(files);
        window.DebugSetStage(new Stage3D { Distance = 7, Move = StageCameraMove.Still });
        foreach (var (file, solid) in new[] { (QaFiles.Poster(files), true), (QaFiles.Picture(files), true), (QaFiles.Model(files), true), (QaFiles.Picture(files, "sticker.png"), false) })
            await window.DebugImportAsync(file, solid);
        foreach (var extra in (Environment.GetEnvironmentVariable("GLOWLINE_QA_FILES") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)) await window.DebugImportAsync(extra, true);
        window.DebugEditStage(s =>
        {
            for (var i = 0; i < s.Objects.Count; i++) s.Objects[i].X = (i - (s.Objects.Count - 1) / 2.0) * 2.1;
        });
        window.DebugDirectorTab("Media");
        await Task.Delay(2500);
        Shot("files");
        window.DebugDockPage(motion: false);
        window.DebugSelectLoop("1");
        await Task.Delay(700);
        Shot("files-picture");
        window.DebugSelectLoop("2");
        await Task.Delay(700);
        Shot("files-model");
        window.DebugEditVisualizer(v => v.Layers[^1].Loop = LoopAnimation.Create(LoopPreset.Swing, flat: true));
        window.DebugSelectLoop("layer", key: 1);
        await Task.Delay(700);
        Shot("files-flat-loop");
        window.DebugEditVisualizer(v => v.Layers.Clear());
        window.DebugDockPage(motion: false);
        window.DebugSetStage(DemoStage(), 0);
        foreach (var tab in new[] { "Designs", "Background", "Add:3D", "Add:2D", "Scene", "Settings:Quality", "Settings:Sound", "Settings:Ai" })
        {
            window.DebugDirectorTab(tab);
            await Task.Delay(1100);
            Shot("tab-" + tab.Replace(":", "-").ToLowerInvariant());
        }
        window.DebugDirectorTab("Settings:Quality");
        window.DebugScrollLibrary(5000);
        await Task.Delay(300);
        Shot("tab-settings-quality-bottom");
        window.DebugDirectorTab("Add:3D");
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

        // Editing in small windows.
        window.DebugSetVisualizer(true, null, editing: true);
        window.DebugSetStage(DemoStage(), 1);
        window.DebugDirectorTab("Add:3D");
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

    /// <summary>GLOWLINE_QA_ENGINE=1: the 3D engine must not be in memory until a design has something in 3D.</summary>
    static async Task SnapshotEngineAsync(FullscreenWindow window)
    {
        void Tell(string when) => Log.Write($"engine {when}: {FullscreenWindow.DebugEngine()} | {window.DebugStage()}");
        Tell("start");
        window.DebugSetVisualizer(true, "", editing: false);
        await Task.Delay(2500);
        Tell("design without 3D");
        window.DebugSetVisualizer(true, "", editing: true);
        foreach (var tab in new[] { "Designs", "Media", "Background", "Add:2D", "Scene", "Settings:Sound" })
        {
            window.DebugDirectorTab(tab);
            await Task.Delay(900);
            Tell("editing without 3D, " + tab);
        }
        window.DebugEditVisualizer(v => v.Layers.Add(new SceneLayer { Kind = SceneLayerKind.Shape, Loop = LoopAnimation.Create(LoopPreset.Spin, flat: true) }));
        await Task.Delay(1500);
        Tell("a flat loop");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        window.DebugSetStage(DemoStage(), 0);
        while (!window.DebugStageDrawn && clock.ElapsedMilliseconds < 8000) await Task.Delay(15);
        Log.Write($"engine: first 3D picture after {clock.ElapsedMilliseconds} ms");
        await Task.Delay(2500);
        Tell("with 3D");
        window.DebugSetStage(new Stage3D());
        await Task.Delay(2500);
        Tell("3D removed");
        window.DebugSetVisualizer(false, null, editing: false);
    }

    /// <summary>Made-up verses, with a time for every word when asked.</summary>
    static IReadOnlyList<LrcLine> DemoLyrics(bool timed, params string[] verses) => verses.Select((verse, i) =>
    {
        var start = 2 + i * 2.4;
        var words = verse.Split(' ');
        return new LrcLine
        {
            Time = start, Text = verse,
            Words = timed ? words.Select((w, k) => new LrcWord { Time = start + k * 1.9 / words.Length, Text = w + " " }).ToList() : null,
        };
    }).ToList();

    static async Task SnapshotLyrics3DAsync(FullscreenWindow window, string dir)
    {
        void Shot(string name)
        {
            using (window.DebugStillStage())
            {
                window.UpdateLayout();
                SnapshotWindow(window, Path.Combine(dir, $"lyrics3d-{name}.png"), Colors.Black);
            }
            Log.Write($"lyrics3d {name}: flat hidden={window.DebugFlatLyricsHidden} {window.DebugStage()}");
        }

        var english = DemoLyrics(true, "Paper boats are sailing home", "Over rooftops made of light", "Every window hums a little tune for anyone still walking in the rain tonight",
            "Hold the lantern", "Count the sparks", "Morning keeps a chair for you", "Paper boats are sailing home", "Nobody is late", "Here we go");
        var lines = english;
        var position = 9.0;
        window.DebugStageLyrics(() => (lines, position));
        window.DebugSetVisualizer(true, "", editing: false);
        window.DebugEditVisualizer(v => v.Layers.Clear());
        window.DebugResize(1600, 900);

        static Stage3D Scene(Action<StageObject>? more = null)
        {
            var stage = new Stage3D();
            var o = new StageObject { Name = "Lyrics", Kind = StageKind.Lyrics, Weight = "Bold", Color = "#8E97B8", SungColor = "#FFB638", Roughness = 0.3, Depth = 0.2, Sway = 0.15 };
            more?.Invoke(o);
            stage.Objects.Add(o);
            return stage;
        }

        window.DebugSetStage(Scene());
        await Task.Delay(1500);
        foreach (var (at, name) in new[] { (0.5, "intro"), (3.0, "slide"), (4.7, "change"), (7.9, "long") })
        {
            position = at;
            await Task.Delay(1100);
            Shot(name);
        }
        position = 10.1;
        foreach (var motion in Enum.GetValues<StageLineMotion>())
        {
            window.DebugSetStage(Scene(o => { o.LineMotion = motion; o.Lines = motion == StageLineMotion.Cut ? 1 : 5; o.Scale = motion == StageLineMotion.Cut ? 1.6 : 1; }));
            await Task.Delay(900);
            Shot("motion-" + motion.ToString().ToLowerInvariant());
        }
        foreach (var finish in Enum.GetValues<StageFinish>())
        {
            window.DebugSetStage(Scene(o => { o.Finish = finish; o.Lines = 3; o.Scale = 1.2; o.RotationY = -18; }));
            await Task.Delay(700);
            Shot("finish-" + finish.ToString().ToLowerInvariant());
        }

        position = 5.4;
        window.DebugSetStage(Scene());
        foreach (var (name, timed, verses) in new[]
        {
            ("japanese", false, new[] { "紙の舟が帰る", "屋根の上の光の中を、ゆっくりと進んでいく。だれもいない夜の町", "歌が聞こえる" }),
            ("chinese", false, new[] { "纸船慢慢回家", "穿过屋顶上的灯光", "窗户轻轻唱歌" }),
            ("korean", true, new[] { "종이배가 집으로 가네", "지붕 위 불빛을 지나", "창문이 노래하네" }),
            ("russian", true, new[] { "Бумажный кораблик плывёт домой", "Над крышами из света", "Окно тихонько поёт" }),
            ("arabic", true, new[] { "قارب من ورق يعود", "فوق سطوح من نور", "نافذة تغني" }),
            ("spanish", true, new[] { "¿Quién dejó la luz?", "Barquitos de papel, ¡volvé, mañana!", "Ñandú y pingüino" }),
        })
        {
            lines = DemoLyrics(timed, verses);
            await Task.Delay(900);
            Shot(name);
        }

        // While the song plays: the pace, and one picture in the middle of a change of line.
        lines = english;
        foreach (var motion in new[] { StageLineMotion.Slide, StageLineMotion.Tunnel, StageLineMotion.Drum })
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            window.DebugStageLyrics(() => (lines, clock.Elapsed.TotalSeconds * 2));
            window.DebugSetStage(Scene(o => { o.LineMotion = motion; o.Lines = 5; }));
            Log.Write($"lyrics3d pace {motion}: " + await window.DebugStagePaceAsync(8000));
        }
        position = 4.3;
        window.DebugStageLyrics(() => (lines, position));
        await Task.Delay(800);
        position = 4.5;
        await Task.Delay(130);
        Shot("between");

        // A song nobody synced, and the still picture: the flat lyrics are there.
        StageQualityService.Choose(StageQualityLevel.Still);
        await Task.Delay(1200);
        Shot("still-quality");
        StageQualityService.Choose(StageQualityLevel.Auto);

        // With a cover and in the Director.
        var full = DemoStage();
        full.Objects.RemoveAt(0);
        full.Objects.Insert(0, Scene(o => { o.X = 1.1; o.LineWidth = 4.4; o.LineAlign = VisualizerTextAlign.Left; o.LineMotion = StageLineMotion.Drum; }).Objects[0]);
        full.Objects.RemoveAll(o => o.Name == "Ring");
        position = 5.6;
        window.DebugSetVisualizer(true, null, editing: true);
        window.DebugSetStage(full, 0);
        window.DebugDirectorTab("Add:3D");
        await Task.Delay(2500);
        Shot("director");
        window.DebugScrollInspector(520);
        await Task.Delay(300);
        Shot("director-scrolled");
        window.DebugDirectorTab("Add:2D");
        window.DebugResize(960, 680);
        await Task.Delay(1000);
        Shot("director-960x680");
        window.DebugStageLyrics(null);
        window.DebugSetStage(new Stage3D());
        window.DebugSetVisualizer(false, null, editing: false);
        await Task.Delay(400);
        Log.Write("lyrics3d flat back: " + !window.DebugFlatLyricsHidden);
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
        using (window.DebugStillStage())
        {
            window.UpdateLayout();
            SnapshotWindow(window, Path.Combine(dir, "mcp-result.png"), Colors.Black);
        }
        Settings.Settings.AiAccess = false;
        window.SyncAiAccess();
    }

    const string DemoTitle = "demotitle";

    static Stage3D DemoStage()
    {
        var stage = new Stage3D();
        stage.CameraLoop = new LoopAnimation { Seconds = 8, Keys = { new LoopKey { RotationY = -10 }, new LoopKey { At = 0.5, RotationY = 10, Scale = 1.1 } } };
        stage.Objects.Add(new StageObject { Id = DemoTitle, Name = "Title", Text = "{title}", Finish = StageFinish.Metal, Color = "#FFC46B", Roughness = 0.2, Y = 1.15, Sway = 0.4,
            Loop = new LoopAnimation { Seconds = 4, Keys = { new LoopKey { Y = -0.1 }, new LoopKey { At = 0.35, Y = 0.15, RotationZ = 3 }, new LoopKey { At = 0.7, RotationZ = -3 } } } });
        stage.Objects.Add(new StageObject { Name = "Cover", Kind = StageKind.Shape, Shape = StageShape.Card, Cover = true, X = -2.3, Y = -0.5, RotationY = 24, Depth = 0.3, Scale = 1.1, Bob = 0.4 });
        stage.Objects.Add(new StageObject { Name = "Ring", Kind = StageKind.Shape, Shape = StageShape.Torus, Finish = StageFinish.Neon, Color = "#3DC8FF", Depth = 0.06, X = 2.4, Y = -0.6, RotationX = 60, SpinZ = 20, Enter = StageEnter.Fly, Loop = LoopAnimation.Create(LoopPreset.Pulse, flat: false) });
        stage.Objects.Add(new StageObject { Name = "Gem", Kind = StageKind.Shape, Shape = StageShape.Gem, Finish = StageFinish.Glass, Color = "#9FE8FF", X = 2.4, Y = -0.6, Scale = 0.7, SpinY = 30, Moments = SongMoments.Intro | SongMoments.Breaks });
        return stage;
    }
}
