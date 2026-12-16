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
using System.Windows.Shapes;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering.Stage;
using Glowline.Services;

namespace Glowline;

// The 3D stage inside the visualizer: it is drawn between the flat layers, follows the song and, while editing,
// its objects are picked, moved, resized and turned right on the picture. With no objects nothing is created.
public partial class FullscreenWindow
{
    enum StageDragMode { None, Move, Scale, Turn }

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
        if ((moments & SongMoments.All) == SongMoments.All) return 1;
        var presence = SongSections.Presence(moments, Sections(), at ?? _lyrics.GetAdjustedPosition());
        return _visualizerEditing && selected ? Math.Max(0.3, presence) : presence;
    }

    // ------------------------------------------------------------------ life of the stage

    /// <summary>Creates or removes the stage so it matches the design.</summary>
    void SyncStage()
    {
        var on = _visualizerActive && Stage is { HasObjects: true, Visible: true };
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
            _stage.MouseMove += (_, e) => DragStage(e);
            _stage.MouseLeftButtonUp += (_, e) => { EndStageDrag(); _stage?.ReleaseMouseCapture(); e.Handled = true; };
            _stage.LostMouseCapture += (_, __) => EndStageDrag();
            _stage.MouseWheel += Stage_MouseWheel;
            _stage.Cursor = Cursors.SizeAll;
            _stageSize = default;
            VisualizerCanvas.Children.Add(_stage);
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
        VisualizerCanvas.Children.Remove(_stage);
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
        if (_stage is null) return;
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
        if (_stage is null || !ShouldRunVisualizer()) return;
        // The first measurement takes less than a second and uses the card: wait for it.
        if (StageQualityService.Measuring && StageQualityService.Best is null) return;

        var level = StageQualityService.Level;
        var noCard = StageQualityService.NoCard;
        var live = !calm && !noCard && level != StageQualityLevel.Still;
        var settings = StageQualityService.Settings;
        if (!StageSizeReady(settings.Resolution, dt)) return;

        _stageWait += dt;
        _stageElapsed += dt;
        if (live)
        {
            if (_stageDrag == StageDragMode.None) _stageTime += dt;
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
        var aspect = VisualizerLayer.ActualWidth / Math.Max(1, VisualizerLayer.ActualHeight);
        var sections = Sections();
        var place = _lyrics.GetAdjustedPosition();
        // A still picture shows the start of every loop, unless the editor is at another moment of one.
        var clock = still && LoopsRun ? 0 : _loopTime;
        _stageView = StageAnimation.Camera(Stage, aspect, _stageTime, frame.Beat, still, Stage.CameraLoop?.At(clock));
        if (_stage.Renderer is { } drawing) drawing.Time = still ? 0 : _stageTime;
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
            var pose = still || o.Reactions.Count == 0 ? LayerPose.Neutral : _stageReactions.Evaluate(o.Reactions, frame, elapsed);
            var text = o.Kind == StageKind.Text ? SongText(o.Text, o.Case).Replace('\n', ' ') : "";
            if (text.Length > 80) text = text[..80];
            var loop = o.Loop?.At(clock) ?? LoopPose.Rest;
            var world = StageMath.World(o, pose, _stageTime, presence, still);
            world = still ? o.Loop is null ? world : LoopAnimation.Place(world, loop) : StageAnimation.Apply(world, o, loop, sections, place);
            if (StageItemFor(o, text, font, world, loop, o.Glow + pose.Glow * 1.5, Math.Clamp(o.Opacity + pose.OpacityAdd, 0, 1) * presence) is { } item) _stageItems.Add(item);
        }

        if (still)
        {
            // A still picture is drawn again only when something in it changed.
            var key = string.Join(',', _stageItems.Select(i => i.Object.Id + (i.Opacity > 0.5 ? "" : "-")));
            SyncFlatLyrics(false, 1);
            if (!_stageDirty && key == _stageStillKey) return;
            _stageStillKey = key;
        }
        _stageDirty = false;
        if (!_stage.Draw(Stage, _stageView, _stageItems, _stageSize.Width, _stageSize.Height, settings, live, software: noCard))
        {
            _stageDirty = true;
            if (_stage.GaveUp) lyricsReady = false;
        }
        SyncFlatLyrics(lyricsReady, elapsed);
        if (_visualizerEditing) UpdateStageSelection();

        if (live && _lyrics.IsPlaying && StageQualityService.Choice == StageQualityLevel.Auto && _stage.Renderer is { } renderer)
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
        var scale = dpi * _editorScale * resolution;
        // Even numbers, and steps of 2 pixels: rounding never makes it jump back and forth.
        var wanted = ((int)Math.Round(VisualizerLayer.ActualWidth * scale / 2) * 2, (int)Math.Round(VisualizerLayer.ActualHeight * scale / 2) * 2);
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
        var (origin, direction) = _stageView.Ray(p.X / Math.Max(1, VisualizerLayer.ActualWidth), p.Y / Math.Max(1, VisualizerLayer.ActualHeight));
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
        if (best is null && _lyricShown && Stage.Lyrics is { Locked: false } lyrics && StageBox(lyrics.Id) is { } area
            && StageMath.HitBox(origin, direction, area.World, area.Min, area.Max) is not null) best = lyrics.Id;
        return best;
    }

    // ------------------------------------------------------------------ selection frame

    Canvas? _stageFrame;
    Rectangle? _stageOutline;
    Border? _stageTurn;
    Line? _stageStem;
    readonly List<(Border Handle, int Sx, int Sy)> _stageHandles = new();
    Rect _stageRect;

    void EnsureStageFrame()
    {
        if (_stageFrame is not null) return;
        var accent = new SolidColorBrush(EditorAccent);
        _stageFrame = new Canvas { Visibility = Visibility.Collapsed };
        Panel.SetZIndex(_stageFrame, 801);
        _stageOutline = new Rectangle { Stroke = accent, IsHitTestVisible = false };
        _stageStem = new Line { Stroke = accent, IsHitTestVisible = false };
        _stageFrame.Children.Add(_stageOutline);
        _stageFrame.Children.Add(_stageStem);
        foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            var handle = MakeHandle(sx == sy ? Cursors.SizeNWSE : Cursors.SizeNESW, round: false);
            _stageFrame.Children.Add(handle);
            _stageHandles.Add((handle, sx, sy));
            WireStageHandle(handle, StageDragMode.Scale);
        }
        _stageTurn = MakeHandle(Cursors.ScrollAll, round: true);
        _stageTurn.ToolTip = Loc.T("StageTurnTip");
        _stageFrame.Children.Add(_stageTurn);
        WireStageHandle(_stageTurn, StageDragMode.Turn);
        VisualizerCanvas.Children.Add(_stageFrame);
    }

    void WireStageHandle(Border handle, StageDragMode mode)
    {
        handle.MouseLeftButtonDown += (_, e) =>
        {
            if (SelectedStageObject is not { Locked: false } o) return;
            BeginStageDrag(o, mode, e);
            handle.CaptureMouse();
            e.Handled = true;
        };
        handle.MouseMove += (_, e) => DragStage(e);
        handle.MouseLeftButtonUp += (_, e) => { EndStageDrag(); handle.ReleaseMouseCapture(); e.Handled = true; };
        handle.LostMouseCapture += (_, __) => EndStageDrag();
    }

    /// <summary>The frame follows the object as the camera and the object move.</summary>
    void UpdateStageSelection()
    {
        if (!_visualizerEditing || !_visualizerActive || SelectedStageObject is not { } selected || StageBox(selected.Id) is not { } box)
        {
            if (_stageFrame is not null) _stageFrame.Visibility = Visibility.Collapsed;
            return;
        }
        EnsureStageFrame();
        var (w, h) = (VisualizerLayer.ActualWidth, VisualizerLayer.ActualHeight);
        var rect = Rect.Empty;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            if (_stageView.Project(Vector3.Transform(corner, box.World)) is { } p) rect.Union(new Point(p.X * w, p.Y * h));
        }
        if (rect.IsEmpty || !double.IsFinite(rect.Width + rect.Height) || rect.Width > w * 20)
        {
            _stageFrame!.Visibility = Visibility.Collapsed;
            return;
        }
        var pad = 4 / _editorScale;
        rect.Inflate(pad, pad);
        _stageRect = rect;
        var size = HandleSize / _editorScale;
        var locked = selected.Locked;
        _stageOutline!.Width = rect.Width;
        _stageOutline.Height = rect.Height;
        _stageOutline.StrokeThickness = 1.5 / _editorScale;
        _stageOutline.StrokeDashArray = locked ? new DoubleCollection { 4, 3 } : null;
        Canvas.SetLeft(_stageOutline, rect.X);
        Canvas.SetTop(_stageOutline, rect.Y);
        var shown = locked ? Visibility.Collapsed : Visibility.Visible;
        // Handles stay inside the picture even when the object leaves it.
        double InX(double x) => Math.Clamp(x, size, w - size) - size / 2;
        double InY(double y) => Math.Clamp(y, size, h - size) - size / 2;
        foreach (var (handle, sx, sy) in _stageHandles)
        {
            handle.Visibility = shown;
            SizeHandle(handle, round: false);
            Canvas.SetLeft(handle, InX(sx < 0 ? rect.Left : rect.Right));
            Canvas.SetTop(handle, InY(sy < 0 ? rect.Top : rect.Bottom));
        }
        var reach = 24 / _editorScale;
        var middle = (rect.Left + rect.Right) / 2;
        SizeHandle(_stageTurn!, round: true);
        _stageTurn!.Visibility = _stageStem!.Visibility = shown;
        Canvas.SetLeft(_stageTurn, InX(middle));
        Canvas.SetTop(_stageTurn, InY(rect.Bottom + reach));
        _stageStem.X1 = _stageStem.X2 = middle;
        _stageStem.Y1 = Math.Min(rect.Bottom, h);
        _stageStem.Y2 = Math.Min(rect.Bottom + reach, h - size);
        _stageStem.StrokeThickness = 1.2 / _editorScale;
        _stageFrame!.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ dragging

    StageDragMode _stageDrag;
    StageObject? _stageDragStart;
    Point _stageMouse0;
    Vector3 _stagePoint0;
    bool _stageDragMoved;

    void Stage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_visualizerEditing || _stage is null || PickStage(e.GetPosition(_stage)) is not { } id) return;
        SelectStage(id);
        if (SelectedStageObject is { } o)
        {
            BeginStageDrag(o, StageDragMode.Move, e);
            _stage.CaptureMouse();
        }
        e.Handled = true;
    }

    void Stage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_visualizerEditing || SelectedStageObject is not { Locked: false } o) return;
        var by = e.Delta > 0 ? 1.06 : 1 / 1.06;
        if (SelectedLoopKey is { } key) key.Scale = LoopLimits.Scale.Clamp(key.Scale * by);
        else o.Scale = StageLimits.Scale.Clamp(o.Scale * by);
        StageEdited();
        BuilderValuesChanged();
        e.Handled = true;
    }

    void BeginStageDrag(StageObject o, StageDragMode mode, MouseEventArgs e)
    {
        _stageDrag = mode;
        _stageDragStart = o.Clone();
        _stageMouse0 = e.GetPosition(VisualizerCanvas);
        _stageDragMoved = false;
        BeginKeyDrag();
        var (origin, direction) = _stageView.Ray(_stageMouse0.X / Math.Max(1, VisualizerLayer.ActualWidth), _stageMouse0.Y / Math.Max(1, VisualizerLayer.ActualHeight));
        _stagePoint0 = StageMath.HitFacingPlane(origin, direction, _stageView, new Vector3((float)o.X, (float)o.Y, (float)o.Z)) ?? default;
        CloseColorPicker();
    }

    void DragStage(MouseEventArgs e)
    {
        if (_stageDrag == StageDragMode.None || _stageDragStart is not { } s || SelectedStageObject is not { } o) return;
        var m = e.GetPosition(VisualizerCanvas);
        if (!_stageDragMoved)
        {
            if ((Math.Abs(m.X - _stageMouse0.X) + Math.Abs(m.Y - _stageMouse0.Y)) * _editorScale < 3) return;
            _stageDragMoved = true;
        }
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        switch (_stageDrag)
        {
            case StageDragMode.Move:
                var (origin, direction) = _stageView.Ray(m.X / Math.Max(1, VisualizerLayer.ActualWidth), m.Y / Math.Max(1, VisualizerLayer.ActualHeight));
                var start = new Vector3((float)s.X, (float)s.Y, (float)s.Z);
                if (StageMath.HitFacingPlane(origin, direction, _stageView, start) is not { } now) return;
                var moved = now - _stagePoint0;
                if (shift) moved = Math.Abs(moved.Y) > new Vector2(moved.X, moved.Z).Length() ? new(0, moved.Y, 0) : new(moved.X, 0, moved.Z);
                if (DragStageKey(moved, 1, 0, 0, 0)) break;
                var place = start + moved;
                // The middle of the stage pulls, like the guides of the flat layers.
                if (!alt && Math.Abs(place.X) < 0.07f) place.X = 0;
                if (!alt && Math.Abs(place.Y) < 0.07f) place.Y = 0;
                o.X = Math.Round(StageLimits.Position.Clamp(place.X), 3);
                o.Y = Math.Round(StageLimits.Position.Clamp(place.Y), 3);
                o.Z = Math.Round(StageLimits.Position.Clamp(place.Z), 3);
                break;
            case StageDragMode.Scale:
                var center = new Point((_stageRect.Left + _stageRect.Right) / 2, (_stageRect.Top + _stageRect.Bottom) / 2);
                var from = (_stageMouse0 - center).Length;
                if (from < 1) return;
                if (DragStageKey(default, (m - center).Length / from, 0, 0, 0)) break;
                o.Scale = Math.Round(StageLimits.Scale.Clamp(s.Scale * (m - center).Length / from), 3);
                break;
            case StageDragMode.Turn:
                var turn = 0.45 * _editorScale;
                var (across, down) = ((m.X - _stageMouse0.X) * turn, (m.Y - _stageMouse0.Y) * turn);
                if (DragStageKey(default, 1, shift ? 0 : down, shift ? 0 : across, shift ? -across : 0)) break;
                if (shift) o.RotationZ = Around(s.RotationZ - (m.X - _stageMouse0.X) * turn);
                else
                {
                    o.RotationY = Around(s.RotationY + (m.X - _stageMouse0.X) * turn);
                    o.RotationX = Around(s.RotationX + (m.Y - _stageMouse0.Y) * turn);
                }
                break;
        }
        _stageDirty = true;
        BuilderValuesChanged();
    }

    static double Around(double degrees)
    {
        degrees %= 360;
        return Math.Round(degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees, 1);
    }

    void EndStageDrag()
    {
        if (_stageDrag == StageDragMode.None) return;
        _stageDrag = StageDragMode.None;
        _stageDragStart = null;
        if (!_stageDragMoved) return;
        PersistVisualizer();
        BuilderValuesChanged();
    }

    bool HandleStageKey(KeyEventArgs e)
    {
        if (SelectedStageObject is not { } o) return false;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.25 : 0.03;
        switch (e.Key)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down when !o.Locked:
                o.X = StageLimits.Position.Clamp(o.X + (e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0));
                o.Y = StageLimits.Position.Clamp(o.Y + (e.Key == Key.Down ? -step : e.Key == Key.Up ? step : 0));
                StageEdited();
                BuilderValuesChanged();
                return true;
            case Key.Delete or Key.Back:
                DeleteStageObject(o.Id);
                return true;
            case Key.D when ctrl:
                DuplicateStageObject(o.Id);
                return true;
            case Key.PageUp:
                ReorderStack(StackStage, +1);
                return true;
            case Key.PageDown:
                ReorderStack(StackStage, -1);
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
        new("StageText", () => new StageObject { Text = Loc.T("StageTextDefault"), Finish = StageFinish.Metal, Color = "#FFC46B", Roughness = 0.2, Sway = 0.4 }),
        new("StageSongTitle", () => new StageObject { Text = "{title}", Finish = StageFinish.Chrome, Color = "#E8ECFF", Roughness = 0.3, Sway = 0.4 }),
        new("StageNeonText", () => new StageObject { Text = Loc.T("StageTextDefault"), Finish = StageFinish.Neon, Color = "#FF3D9A", Depth = 0.1, Weight = "Bold", Sway = 0.3 }),
        new("StageLyrics", () => new StageObject { Kind = StageKind.Lyrics, Weight = "Bold", Color = "#8E97B8", SungColor = "#FFB638", Roughness = 0.3, Depth = 0.2, Sway = 0.15 }),
        new("StageCover", () => Solid(StageShape.Card, StageFinish.Plastic, "#1B1D26", o => { o.Cover = true; o.RotationY = -18; o.Sway = 0.5; o.Bob = 0.4; o.Depth = 0.3; })),
        new("StageRecord", () => Solid(StageShape.Disc, StageFinish.Plastic, "#17171C", o => { o.Cover = true; o.RotationY = -24; o.SpinZ = -40; o.Roughness = 0.45; })),
        new("StageCoverCube", () => Solid(StageShape.Cube, StageFinish.Plastic, "#1B1D26", o => { o.Cover = true; o.RotationX = 18; o.SpinY = 24; o.Bevel = 0.2; })),
        new("StageCube", () => Solid(StageShape.Cube, StageFinish.Plastic, "#5B6CFF", o => { o.RotationX = 20; o.SpinY = 24; })),
        new("StageSphere", () => Solid(StageShape.Sphere, StageFinish.Chrome, "#DCE3F5", o => o.Scale = 0.8)),
        new("StageRing", () => Solid(StageShape.Torus, StageFinish.Neon, "#3DC8FF", o => { o.Depth = 0.06; o.RotationX = 62; o.SpinZ = 20; })),
        new("StageKnot", () => Solid(StageShape.Knot, StageFinish.Metal, "#FF8A5B", o => { o.Roughness = 0.2; o.SpinY = 24; })),
        new("StageGem", () => Solid(StageShape.Gem, StageFinish.Glass, "#9FE8FF", o => { o.SpinY = 30; o.RotationX = 14; o.Scale = 0.9; })),
        new("StageStar", () => Solid(StageShape.Star, StageFinish.Metal, "#FFD166", o => { o.Depth = 0.4; o.SpinY = 40; o.Bevel = 0.8; })),
        new("StageHeart", () => Solid(StageShape.Heart, StageFinish.Plastic, "#FF4D6D", o => { o.Depth = 0.6; o.Bevel = 1; o.Roughness = 0.15; o.Sway = 0.8; })),
        new("StageCylinder", () => Solid(StageShape.Cylinder, StageFinish.Matte, "#7EE0B5", o => { o.RotationX = 24; o.SpinX = 20; })),
        new("StageCone", () => Solid(StageShape.Cone, StageFinish.Matte, "#FFB36B", o => { o.RotationZ = 16; o.SpinY = 24; })),
        new("StageCapsule", () => Solid(StageShape.Capsule, StageFinish.Glass, "#C9A7FF", o => { o.RotationZ = 35; o.SpinX = 24; })),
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
