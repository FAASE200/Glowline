using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering.Stage;
using Glowline.Services;

namespace Glowline;

// The 3D stage inside the visualizer: it is drawn between the flat layers, follows the song and, while editing,
// its objects are picked, moved, resized and turned right on the picture. With no objects nothing is created.
public partial class FullscreenWindow
{
    StageSurface? _stage;
    bool _stageDirty = true;
    string? _selectedStageId;
    double _stageTime;
    double _stageWait;
    double _stageElapsed;
    (int Width, int Height) _stageSize;
    (int Width, int Height) _stageWanted;
    double _stageWantedFor;
    string _stageStillKey = "";
    double _stageQuiet;
    StageView _stageView;
    readonly List<StageItem> _stageItems = new();
    readonly ReactionEngine _stageReactions = new();
    readonly StageGovernor _stageGovernor = new();

    // The 3D lyrics: where they are now (for picking and framing) and whether the flat ones stepped aside.
    LyricStage? _lyricStage;
    Matrix4x4 _lyricWorld = Matrix4x4.Identity;
    bool _lyricShown;
    /// <summary>Made-up lyrics for the snapshot run.</summary>
    Func<(IReadOnlyList<LrcLine> Lines, double Position)>? _lyricProbe;
    bool _flatLyricsHidden;
    double _lyricMissing;
    (string Font, string File, FontFamily Family) _stageFont = ("", "", new FontFamily("Segoe UI"));
    (string Text, IReadOnlyList<LrcLine> Lines) _lyricSample = ("", Array.Empty<LrcLine>());

    // The parts of the song that is playing, shared by the layers, the stage and the timeline.
    IReadOnlyList<SongSection> _sections = Array.Empty<SongSection>();
    (int Count, double First, double Last, double Duration) _sectionsKey = (-1, 0, 0, 0);

    Stage3D Stage => Visualizer.Stage;

    internal StageObject? SelectedStageObject =>
        _selectedStageId is null ? null : Stage.Objects.FirstOrDefault(o => o.Id == _selectedStageId);

    // ------------------------------------------------------------------ the song

    double SongDuration() => _lyrics.Track?.DurationSeconds ?? _media.LastSnapshot?.DurationSeconds ?? 0;

    /// <summary>Intro, verses, breaks and ending of the current song (cached until the lyrics or the length change).</summary>
    IReadOnlyList<SongSection> Sections()
    {
        var synced = _lyrics.State == LyricsState.Synced && _lines.Count > 0;
        var key = synced ? (_lines.Count, _lines[0].Time, _lines[^1].Time, SongDuration()) : (0, 0.0, 0.0, 0.0);
        if (key == _sectionsKey) return _sections;
        _sectionsKey = key;
        return _sections = synced ? SongSections.Build(_lines, SongDuration()) : Array.Empty<SongSection>();
    }

    /// <summary>How present something is now. While editing, what is selected never disappears completely.</summary>
    double PresenceNow(SongMoments moments, bool selected, double? at = null)
    {
        if ((moments & SongMoments.All) == SongMoments.All || _view3D && _directorOpen) return 1;
        var presence = SongSections.Presence(moments, Sections(), at ?? _lyrics.GetAdjustedPosition());
        return _visualizerEditing && selected ? Math.Max(0.3, presence) : presence;
    }

    // ------------------------------------------------------------------ life of the stage

    /// <summary>Creates or removes the stage so it matches the design.</summary>
    void SyncStage()
    {
        // The 3D view has a floor to show even when it is still empty.
        var on = _visualizerActive && (Stage is { HasObjects: true, Visible: true } || _view3D && _directorOpen);
        if (!on)
        {
            CloseStage();
            UpdateStageSelection();
            return;
        }
        if (_stage is null)
        {
            _stage = new StageSurface(new WindowInteropHelper(this).EnsureHandle()) { Grabs = p => _visualizerEditing && PickStage(p) is not null };
            _stage.SetCover(_sceneArt);
            _stage.MouseLeftButtonDown += Stage_MouseDown;
            _stage.Cursor = Cursors.SizeAll;
            _stageSize = default;
            PlaceStageSurface();
            MeasureStageQuality();
        }
        _stage.Forgive();
        _stageReactions.Prune(Stage.Objects.SelectMany(o => o.Reactions));
        StageAssets.Keep(Stage);
        _stageDirty = true;
    }

    void CloseStage()
    {
        CloseStageLyrics();
        if (_stage is null) return;
        (_stage.Parent as System.Windows.Controls.Panel)?.Children.Remove(_stage);
        _stage.Dispose();
        _stage = null;
        _stageItems.Clear();
        _stageReactions.Reset();
        StageAssets.Keep(null);
        if (!_visualizerActive || !Stage.HasObjects) _selectedStageId = null;
    }

    void OnStageQualityChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnStageQualityChanged);
            return;
        }
        _stageDirty = true;
        _stageWait = 1;
        _stageGovernor.Reset();
        _stage?.Forgive();
        DirectorQualityChanged();
    }

    /// <summary>Looks for the best 3D quality of this computer (in the background, once per graphics card and screen).</summary>
    void MeasureStageQuality(bool again = false)
    {
        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).EnsureHandle()).Bounds;
        _ = StageQualityService.EnsureAsync(screen.Width, screen.Height, again);
    }

    void LayoutStage(double w, double h)
    {
        if (_stage is null || _stage.Parent != VisualizerCanvas) return;
        _stage.Width = w;
        _stage.Height = h;
        Canvas.SetLeft(_stage, 0);
        Canvas.SetTop(_stage, 0);
        _stageDirty = true;
    }

    /// <summary>Letters of the stage without a font of their own use the one of the lyrics.</summary>
    FontFamily StageFont()
    {
        var v = Visualizer;
        if (_stageFont.Font != v.LyricsFont || _stageFont.File != v.LyricsFontFile)
            _stageFont = (v.LyricsFont, v.LyricsFontFile, VisualizerFontFamily() ?? new FontFamily("Segoe UI"));
        return _stageFont.Family;
    }

    static string StageMeshKey(StageObject o, string text, FontFamily font) => o.Kind switch
    {
        StageKind.Text => string.Create(CultureInfo.InvariantCulture, $"t|{text}|{(o.Font.Length > 0 ? o.Font : font.Source)}|{o.Weight}|{o.Depth:F3}|{o.Bevel:F3}"),
        StageKind.Picture => string.Create(CultureInfo.InvariantCulture, $"p|{o.Asset}|{o.PictureStyle}|{o.Depth:F3}|{o.Bevel:F3}|{o.Corner:F3}"),
        StageKind.Model => "m|" + o.Asset,
        _ => string.Create(CultureInfo.InvariantCulture, $"s|{o.Shape}|{o.Depth:F3}|{o.Bevel:F3}"),
    };

    /// <summary>An object ready to draw; null while its file is being opened, or when a model is missing.</summary>
    static StageItem? StageItemFor(StageObject o, string text, FontFamily font, in Matrix4x4 world, in LoopPose loop, double glow, double opacity)
    {
        if (!StageAssets.IsReady(o) || o.Kind == StageKind.Model && StageAssets.Model(o.Asset) is null) return null;
        return new StageItem(o, StageMeshKey(o, text, font), () => StageMesh.For(o, text, font), world, (float)(glow + loop.Glow), (float)(opacity * loop.Opacity));
    }

    void OnStageFileReady() => Dispatcher.BeginInvoke(() =>
    {
        _stageDirty = true;
        // What the file is (its size, its materials) decides what can be set.
        if (_directorOpen && SelectedStageObject is { Asset.Length: > 0 }) RebuildDock();
    });

    /// <summary>Puts every object where it is at this moment and draws the picture when it is due.</summary>
    void UpdateStage(in AudioFrame frame, double dt, bool calm)
    {
        AdvanceOrbit(dt);
        if (_stage is not null && ShouldRunVisualizer()) MoveStage(frame, dt, calm);
    }

    // Apart, so that a design without 3D does not even load the libraries this method speaks of.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void MoveStage(in AudioFrame frame, double dt, bool calm)
    {
        if (_stage is null) return;
        // The first measurement takes less than a second and uses the card: wait for it.
        if (StageQualityService.Measuring && StageQualityService.Best is null) return;

        var level = StageQualityService.Level;
        var noCard = StageQualityService.NoCard;
        var live = !calm && !noCard && level != StageQualityLevel.Still;
        var settings = StageQualityService.Settings;
        if (!StageSizeReady(settings.Resolution, dt)) return;

        _stageWait += dt;
        _stageElapsed += dt;
        // While something is put in its place nothing moves by itself.
        var held = _visualizerEditing && !LoopsRun;
        if (held) _stageTime = 0;
        if (live)
        {
            if (!held && _handling is null) _stageTime += dt;
            var step = settings.FramesPerSecond > 0 ? 1.0 / settings.FramesPerSecond : 0;
            if (_stageWait < step - 0.002)
            {
                _stage.KeepRhythm();
                return;
            }
            // What is left over counts for the next one, so the average is the rate that was asked for.
            _stageWait = Math.Clamp(_stageWait - step, 0, step);
        }
        else _stageWait = 0;
        var elapsed = _stageElapsed;
        _stageElapsed = 0;

        var still = !live;
        var rest = still || held;
        var free = _view3D && _directorOpen;
        var area = StageArea;
        var aspect = area.Width / area.Height;
        var sections = Sections();
        var place = _lyrics.GetAdjustedPosition();
        // A still picture shows the start of every loop, unless the editor is at another moment of one.
        var clock = still && LoopsRun ? 0 : _loopTime;
        _stageView = free ? _orbit.View(aspect) : StageAnimation.Camera(Stage, aspect, _stageTime, rest ? 0 : frame.Beat, rest, Stage.CameraLoop?.At(clock));
        if (_stage.Renderer is { } drawing) drawing.Time = rest ? 0 : _stageTime;
        _stageItems.Clear();
        var font = StageFont();
        var lyricsReady = false;
        _lyricShown = false;
        foreach (var o in Stage.Objects)
        {
            if (!o.Visible) continue;
            if (o.Kind == StageKind.Lyrics)
            {
                // Lit word by word, they need motion: a still picture leaves the flat lyrics in their place.
                if (live) lyricsReady = AddStageLyrics(o, font, frame, elapsed);
                continue;
            }
            var presence = PresenceNow(o.Moments, o.Id == _selectedStageId, place);
            if (still) presence = presence > 0.5 ? 1 : presence > 0.2 ? 0.3 : 0;
            if (presence <= 0.002) continue;
            var pose = rest || o.Reactions.Count == 0 ? LayerPose.Neutral : _stageReactions.Evaluate(o.Reactions, frame, elapsed);
            var text = o.Kind == StageKind.Text ? SongText(o.Text, o.Case).Replace('\n', ' ') : "";
            if (text.Length > 80) text = text[..80];
            var loop = o.Loop?.At(clock) ?? LoopPose.Rest;
            var world = StageMath.World(o, pose, _stageTime, presence, rest);
            world = rest ? o.Loop is null ? world : LoopAnimation.Place(world, loop) : StageAnimation.Apply(world, o, loop, sections, place);
            if (StageItemFor(o, text, font, world, loop, o.Glow + pose.Glow * 1.5, Math.Clamp(o.Opacity + pose.OpacityAdd, 0, 1) * presence) is { } item) _stageItems.Add(item);
        }

        if (rest)
        {
            // A still picture is drawn again only when something in it changed. The 3D lyrics change with the song, and settle in a moment.
            var key = string.Create(CultureInfo.InvariantCulture, $"{(_lyricShown ? _lyrics.GetAdjustedPosition() : 0):F2}|")
                + string.Join(',', _stageItems.Select(i => i.Object.Id + (held ? i.Opacity.ToString("F2", CultureInfo.InvariantCulture) : i.Opacity > 0.5 ? "" : "-")));
            SyncFlatLyrics(lyricsReady, still ? 1 : elapsed);
            _stageQuiet = _stageDirty || key != _stageStillKey ? 0 : _stageQuiet + elapsed;
            _stageStillKey = key;
            if (_stageQuiet > (_lyricShown ? 1 : 0))
            {
                if (live) _stage.KeepRhythm();
                return;
            }
        }
        _stageDirty = false;
        // In the 3D view there is a floor, and a line around what is selected; on the design only that line.
        StageGuides? guides = _visualizerEditing && !_capturing
            ? new StageGuides(free, _selectedStageId, _orbit.Target, Math.Clamp(_orbit.Distance * 5, 12, 120),
                !free || Math.Abs(_orbit.Pitch) > 1 || !_orbit.Flat ? StageFloor.Ground : Math.Abs(Math.Abs(_orbit.Yaw) - 90) < 1 ? StageFloor.Side : Math.Abs(_orbit.Yaw) < 1 || Math.Abs(_orbit.Yaw) > 179 ? StageFloor.Front : StageFloor.Ground,
                _stageSize.Width / Math.Max(1, area.Width * (free ? 1 : _editorScale)))
            : null;
        if (!_stage.Draw(Stage, _stageView, _stageItems, _stageSize.Width, _stageSize.Height, settings, live, software: noCard, guides))
        {
            _stageDirty = true;
            if (_stage.GaveUp) lyricsReady = false;
        }
        SyncFlatLyrics(lyricsReady, elapsed);
        if (_visualizerEditing) UpdateStageSelection();

        if (live && !held && _lyrics.IsPlaying && StageQualityService.Choice == StageQualityLevel.Auto && _stage.Renderer is { } renderer)
        {
            var frameMs = FrameRate.IntervalMs(App.Settings.Settings.FrameRateLimit);
            if (frameMs <= 0) frameMs = FrameRate.RefreshMs;
            if (settings.FramesPerSecond > 0) frameMs = Math.Max(frameMs, 1000.0 / settings.FramesPerSecond);
            if (_stageGovernor.ShouldLower(renderer.GpuMilliseconds, frameMs, elapsed)) StageQualityService.Lower();
        }
    }

    /// <summary>The picture follows the size on screen, but only once it stops changing (a window being dragged, an animation).</summary>
    bool StageSizeReady(double resolution, double dt)
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var area = StageArea;
        var scale = dpi * (_view3D && _directorOpen ? 1 : _editorScale) * resolution;
        // Even numbers, and steps of 2 pixels: rounding never makes it jump back and forth.
        var wanted = ((int)Math.Round(area.Width * scale / 2) * 2, (int)Math.Round(area.Height * scale / 2) * 2);
        if (wanted.Item1 < 2 || wanted.Item2 < 2) return false;
        if (wanted == _stageSize) return true;
        if (wanted != _stageWanted)
        {
            _stageWanted = wanted;
            _stageWantedFor = 0;
        }
        _stageWantedFor += dt;
        if (_stageSize.Width > 0 && _stageWantedFor < 0.14) return true;
        _stageSize = wanted;
        _stageDirty = true;
        return true;
    }

    // ------------------------------------------------------------------ 3D lyrics

    /// <summary>Adds the lyric lines of this moment. False when there is nothing to take the place of the flat lyrics.</summary>
    bool AddStageLyrics(StageObject o, FontFamily font, in AudioFrame frame, double elapsed)
    {
        var lines = _lines;
        var position = _lyrics.GetAdjustedPosition();
        var index = -1;
        if (_lyricProbe is { } probe)
        {
            (lines, position) = probe();
            index = lines.TakeWhile(l => l.Time <= position).Count() - 1;
        }
        else if (_lyrics.State == LyricsState.Synced && lines.Count > 0) index = _lyrics.GetLineIndex(position);
        else if (_visualizerEditing)
        {
            // Without a song there is still something to work on.
            var text = Loc.T("StageLyricsSample");
            if (_lyricSample.Text != text) _lyricSample = (text, text.Split('/').Select(t => new LrcLine { Text = t.Trim() }).ToList());
            (lines, index) = (_lyricSample.Lines, _lyricSample.Lines.Count / 2);
        }
        else return false;

        var pose = o.Reactions.Count == 0 ? LayerPose.Neutral : _stageReactions.Evaluate(o.Reactions, frame, elapsed);
        var presence = PresenceNow(o.Moments, o.Id == _selectedStageId);
        _lyricWorld = StageMath.World(o, pose, _stageTime, presence);
        _lyricShown = true;
        _lyricStage ??= new LyricStage(CaseText);
        var style = new LyricStyle(o.Font.Length > 0 ? new FontFamily(o.Font + ", Segoe UI") : font, o.Weight, (float)o.Depth, (float)o.Bevel, (float)o.LineWidth, o.LineAlign, o.Case);
        return _lyricStage.Fill(_stageItems, o, style, lines, index, position, elapsed, _lyricWorld,
            (float)(o.Glow + pose.Glow * 1.5), (float)(Math.Clamp(o.Opacity + pose.OpacityAdd, 0, 1) * presence));
    }

    void CloseStageLyrics()
    {
        _lyricStage?.Dispose();
        _lyricStage = null;
        _lyricShown = false;
        ShowFlatLyrics(true);
    }

    /// <summary>The flat lyrics leave when the solid ones are there, and come back when they are missing for a moment.</summary>
    void SyncFlatLyrics(bool ready, double dt)
    {
        _lyricMissing = ready ? 0 : _lyricMissing + dt;
        if (ready && Stage.Lyrics is { HideFlat: true }) ShowFlatLyrics(false);
        else if (_lyricMissing > 0.3 || Stage.Lyrics is not { HideFlat: true, Visible: true }) ShowFlatLyrics(true);
    }

    void ShowFlatLyrics(bool shown)
    {
        if (_flatLyricsHidden == !shown) return;
        _flatLyricsHidden = !shown;
        VisualizerLyricsFx.Opacity = VisualizerLyricsVeil.Opacity = shown ? 1 : 0;
        // What is not seen is not clicked either.
        VisualizerLyricsFx.IsHitTestVisible = shown;
        VisualizerLyricsHandle.Visibility = shown && _visualizerEditing ? Visibility.Visible : Visibility.Collapsed;
        RebuildTimeline();
    }

    // ------------------------------------------------------------------ picking

    /// <summary>The box of an object and its place in the stage; null while it is not drawn.</summary>
    (Vector3 Min, Vector3 Max, Matrix4x4 World)? StageBox(string id)
    {
        if (_lyricShown && Stage.Lyrics is { } lyrics && lyrics.Id == id)
        {
            var (min, max) = LyricStage.Box(lyrics);
            return (min, max, _lyricWorld);
        }
        var index = _stageItems.FindIndex(i => i.Object.Id == id);
        return index >= 0 && _stage?.Renderer?.Bounds(_stageItems[index].MeshKey) is { } box ? (box.Min, box.Max, _stageItems[index].World) : null;
    }

    /// <summary>The object under a point of the picture, the nearest one first.</summary>
    string? PickStage(Point p)
    {
        if (_stage?.Renderer is not { } renderer) return null;
        var area = StageArea;
        var (origin, direction) = _stageView.Ray(p.X / area.Width, p.Y / area.Height);
        string? best = null;
        var distance = float.MaxValue;
        foreach (var item in _stageItems)
        {
            if (item.Object.Locked || renderer.Bounds(item.MeshKey) is not { } box) continue;
            if (StageMath.HitBox(origin, direction, item.World, box.Min, box.Max) is not { } at || at >= distance) continue;
            distance = at;
            best = item.Object.Id;
        }
        // Between its words the lyrics can be grabbed too, unless something else is there.
        if (best is null && _lyricShown && Stage.Lyrics is { Locked: false } lyrics && StageBox(lyrics.Id) is { } words
            && StageMath.HitBox(origin, direction, words.World, words.Min, words.Max) is not null) best = lyrics.Id;
        return best;
    }

    // ------------------------------------------------------------------ on the design itself

    void Stage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_visualizerEditing || _stage is null || _gizmo is null || PickStage(e.GetPosition(_stage)) is not { } id) return;
        SelectStage(id);
        StartHandling(StageTool.Move, GizmoPart.Free, e.GetPosition(_gizmo), modal: false);
        e.Handled = true;
    }

    static double Around(double degrees)
    {
        degrees %= 360;
        return Math.Round(degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees, 1);
    }

    bool HandleStageKey(KeyEventArgs e)
    {
        if (SelectedStageObject is not { } o) return false;
        var keys = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Delete or Key.Back or Key.X when keys == ModifierKeys.None:
                DeleteStageObject(o.Id);
                return true;
            case Key.D when keys is ModifierKeys.Control or ModifierKeys.Shift:
                DuplicateStageObject(o.Id);
                return true;
            case Key.Escape:
                SelectLayer(null);
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ objects

    internal void SelectStage(string? id)
    {
        if (id is null || Stage.Objects.All(o => o.Id != id))
        {
            SelectLayer(null);
            return;
        }
        var changed = _selectedStageId != id;
        _selectedLayerId = null;
        _cameraSelected = false;
        _visualizerMenu = VisualizerMenuKind.None;
        _selectedStageId = id;
        _stageDirty = true;
        UpdateSceneSelection();
        UpdateStageSelection();
        if (changed) BuilderSelectionChanged();
    }

    /// <summary>What the 3D library offers: the text key of its name and how the object starts.</summary>
    internal sealed record StagePreset(string Key, Func<StageObject> Create);

    internal static IReadOnlyList<StagePreset> StagePresets { get; } = new StagePreset[]
    {
        new("StageText", () => new StageObject { Text = Loc.T("StageTextDefault"), Finish = StageFinish.Metal, Color = "#FFC46B", Roughness = 0.2 }),
        new("StageSongTitle", () => new StageObject { Text = "{title}", Finish = StageFinish.Chrome, Color = "#E8ECFF", Roughness = 0.3 }),
        new("StageNeonText", () => new StageObject { Text = Loc.T("StageTextDefault"), Finish = StageFinish.Neon, Color = "#FF3D9A", Depth = 0.1, Weight = "Bold" }),
        new("StageLyrics", () => new StageObject { Kind = StageKind.Lyrics, Weight = "Bold", Color = "#8E97B8", SungColor = "#FFB638", Roughness = 0.3, Depth = 0.2 }),
        new("StageCover", () => Solid(StageShape.Card, StageFinish.Plastic, "#1B1D26", o => { o.Cover = true; o.RotationY = -18; o.Depth = 0.3; })),
        new("StageRecord", () => Solid(StageShape.Disc, StageFinish.Plastic, "#17171C", o => { o.Cover = true; o.RotationY = -24; o.Roughness = 0.45; })),
        new("StageCoverCube", () => Solid(StageShape.Cube, StageFinish.Plastic, "#1B1D26", o => { o.Cover = true; o.RotationX = 18; o.RotationY = 30; o.Bevel = 0.2; })),
        new("StageCube", () => Solid(StageShape.Cube, StageFinish.Plastic, "#5B6CFF", o => { o.RotationX = 20; o.RotationY = 30; })),
        new("StageSphere", () => Solid(StageShape.Sphere, StageFinish.Chrome, "#DCE3F5", o => o.Scale = 0.8)),
        new("StageRing", () => Solid(StageShape.Torus, StageFinish.Neon, "#3DC8FF", o => { o.Depth = 0.06; o.RotationX = 62; })),
        new("StageKnot", () => Solid(StageShape.Knot, StageFinish.Metal, "#FF8A5B", o => { o.Roughness = 0.2; })),
        new("StageGem", () => Solid(StageShape.Gem, StageFinish.Glass, "#9FE8FF", o => { o.RotationY = 24; o.RotationX = 14; o.Scale = 0.9; })),
        new("StageStar", () => Solid(StageShape.Star, StageFinish.Metal, "#FFD166", o => { o.Depth = 0.4; o.RotationY = -22; o.Bevel = 0.8; })),
        new("StageHeart", () => Solid(StageShape.Heart, StageFinish.Plastic, "#FF4D6D", o => { o.Depth = 0.6; o.Bevel = 1; o.Roughness = 0.15; o.RotationY = -18; })),
        new("StageCylinder", () => Solid(StageShape.Cylinder, StageFinish.Matte, "#7EE0B5", o => { o.RotationX = 24; })),
        new("StageCone", () => Solid(StageShape.Cone, StageFinish.Matte, "#FFB36B", o => { o.RotationZ = 16; })),
        new("StageCapsule", () => Solid(StageShape.Capsule, StageFinish.Glass, "#C9A7FF", o => { o.RotationZ = 35; })),
    };

    static StageObject Solid(StageShape shape, StageFinish finish, string color, Action<StageObject> more)
    {
        var o = new StageObject { Kind = StageKind.Shape, Shape = shape, Finish = finish, Color = color };
        more(o);
        return o;
    }

    /// <summary>Adds an object in the middle of the stage and selects it.</summary>
    internal StageObject? AddStageObject(StagePreset preset)
    {
        // The lyrics are there once: asking again goes to them.
        if (preset.Key == "StageLyrics" && Stage.Lyrics is { } already)
        {
            already.Visible = Stage.Visible = true;
            StageStructureChanged(already.Id);
            return already;
        }
        return PlaceStageObject(preset.Create(), preset.Key, "");
    }

    /// <summary>Puts a new object on the stage, with a name of its own, and selects it.</summary>
    StageObject? PlaceStageObject(StageObject o, string nameKey, string name)
    {
        if (StageIsFull()) return null;
        if (name.Length == 0) name = Loc.T(nameKey);
        var same = Stage.Objects.Count(x => x.Name.StartsWith(name, StringComparison.CurrentCulture)) + 1;
        o.Name = same == 1 ? name : $"{name} {same}";
        // Each new one lands a little aside, so it never hides inside the one before.
        var step = Stage.Objects.Count % 5;
        if (o.Kind != StageKind.Lyrics) (o.X, o.Y) = (step * 0.35, step * -0.2);
        // The first one brings the stage in right behind the lyrics, in front of the rest.
        if (Stage.Objects.Count == 0) Stage.Order = StageLimits.Order.Clamp(Visualizer.LyricsOrder - 0.5);
        Stage.Objects.Add(o);
        Stage.Visible = true;
        StageStructureChanged(o.Id);
        return o;
    }

    bool StageIsFull()
    {
        if (Stage.Objects.Count < StageLimits.MaxObjects) return false;
        if (App.SnapshotMode) return true;
        System.Media.SystemSounds.Beep.Play();
        MessageBox.Show(this, Loc.F("SceneLimitReached", StageLimits.MaxObjects), Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }

    internal void DeleteStageObject(string id)
    {
        var index = Stage.Objects.FindIndex(o => o.Id == id);
        if (index < 0) return;
        Stage.Objects.RemoveAt(index);
        StageStructureChanged(Stage.Objects.Count == 0 ? null : Stage.Objects[Math.Min(index, Stage.Objects.Count - 1)].Id);
    }

    internal void DuplicateStageObject(string id)
    {
        if (Stage.Objects.FirstOrDefault(o => o.Id == id) is not { } source || source.Kind == StageKind.Lyrics || StageIsFull()) return;
        var copy = source.Clone();
        copy.Id = SceneLayer.NewId();
        copy.X = StageLimits.Position.Clamp(copy.X + 0.5);
        copy.Y = StageLimits.Position.Clamp(copy.Y - 0.2);
        copy.Locked = false;
        Stage.Objects.Add(copy);
        StageStructureChanged(copy.Id);
    }

    void StageStructureChanged(string? select)
    {
        _selectedStageId = select;
        if (select is not null) _cameraSelected = false;
        _selectedLayerId = null;
        if (select is not null) _visualizerMenu = VisualizerMenuKind.None;
        SyncScene();
        UpdateSceneSelection();
        PersistVisualizer();
        BuilderRefresh(structure: true);
    }

    /// <summary>A setting of the stage or of one of its objects changed.</summary>
    void StageEdited(bool persist = true)
    {
        _stageDirty = true;
        if (persist) PersistVisualizer();
    }
}
