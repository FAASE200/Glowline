using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The Director's timeline: the song with its parts and lyric lines, and one row per element that says when it is shown.
public partial class FullscreenWindow
{
    const string RowBackground = "#background";

    readonly TimelineModel _timeline = new();
    TimelineRuler? _ruler;
    TimelineLanes? _lanes;
    Canvas? _playhead;
    readonly TranslateTransform _playheadShift = new();
    double? _scrubbing;
    DateTime _scrubSeekAt;
    (int Count, double First, double Last, double Duration) _timelineKey = (-1, 0, 0, 0);
    string _timelineTrack = "";

    static readonly Color HueLyrics = Color.FromRgb(0x5B, 0x7C, 0xFF);
    static readonly Color HueCredits = Color.FromRgb(0x3D, 0xB8, 0xA5);
    static readonly Color HueLayer = Color.FromRgb(0xE8, 0x7B, 0x9D);
    static readonly Color HueStage = Color.FromRgb(0x9B, 0x6B, 0xF2);
    static readonly Color HueBackground = Color.FromRgb(0x8A, 0x93, 0xA6);

    void WireTimeline()
    {
        _timeline.PartName = MomentName;
        // Close enough to read the words, with a good stretch of the song in view.
        _timeline.SetZoom(0.25, 0);
        DirectorZoom.Value = _timeline.Zoom;
        _ruler = new TimelineRuler(_timeline);
        _lanes = new TimelineLanes(_timeline);
        DirectorRulerHost.Children.Add(_ruler);
        DirectorLanesHost.Children.Add(_lanes);

        // The playhead crosses the ruler and every row.
        _playhead = new Canvas { RenderTransform = _playheadShift };
        var line = new Rectangle { Width = 1.5, Height = 4000 };
        var head = new Polygon { Points = new PointCollection { new(-5, 0), new(6.5, 0), new(6.5, 7), new(0.75, 13), new(-5, 7) } };
        line.SetResourceReference(Shape.FillProperty, "SettingsInk");
        head.SetResourceReference(Shape.FillProperty, "SettingsInk");
        _playhead.Children.Add(line);
        _playhead.Children.Add(head);
        DirectorPlayheadHost.Children.Add(_playhead);

        _ruler.Scrubbed += (time, done) =>
        {
            _scrubbing = done ? null : time;
            // While dragging, the player follows a few times per second; the last place always counts.
            if (!done && (DateTime.UtcNow - _scrubSeekAt).TotalMilliseconds < 180) return;
            _scrubSeekAt = DateTime.UtcNow;
            _ = SeekToAsync(time);
        };
        _lanes.RowPressed += SelectRow;
        _lanes.LinePicked += time => _ = SeekToAsync(time);
        _lanes.PartToggled += ToggleRowPart;
        DirectorZoom.ValueChanged += (_, e) =>
        {
            if (_loadingVisualizerMenu) return;
            ZoomTimeline(e.NewValue, _lyrics.GetAdjustedPosition());
        };
        DirectorTimeline.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                var x = Mouse.GetPosition(_ruler).X;
                ZoomTimeline(_timeline.Zoom + (e.Delta > 0 ? 0.08 : -0.08), _timeline.Time(x, _ruler.ActualWidth));
            }
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                _timeline.MoveTo(_timeline.From - Math.Sign(e.Delta) * _timeline.Span * 0.12);
                RedrawTimeline();
            }
            else return;
            e.Handled = true;
        };
    }

    async System.Threading.Tasks.Task SeekToAsync(double lyricsTime)
    {
        if (App.SnapshotMode) return;
        var position = _lyrics.GetSeekPosition(lyricsTime);
        if (await _media.SeekAsync(position)) _lyrics.NotifySeek(position);
    }

    void ZoomTimeline(double zoom, double anchor)
    {
        _timeline.SetZoom(zoom, Math.Clamp(anchor, _timeline.From, _timeline.From + _timeline.Span));
        var was = _loadingVisualizerMenu;
        _loadingVisualizerMenu = true;
        DirectorZoom.Value = _timeline.Zoom;
        _loadingVisualizerMenu = was;
        RedrawTimeline();
    }

    void RedrawTimeline()
    {
        _ruler?.InvalidateVisual();
        _lanes?.InvalidateVisual();
    }

    // ------------------------------------------------------------------ the song

    /// <summary>Takes the length, the parts and the lines of the song that is playing; true when something changed.</summary>
    bool SyncTimelineSong()
    {
        var sections = Sections();
        var duration = SongDuration();
        var synced = sections.Count > 0;
        if (duration <= 0) duration = synced ? sections[^1].End : 180;
        var key = synced ? (_lines.Count, _lines[0].Time, _lines[^1].Time, duration) : (0, 0.0, 0.0, duration);
        if (key == _timelineKey) return false;
        _timelineKey = key;
        _timeline.Sections = sections;
        var lines = new List<(double, double, string)>();
        if (synced)
            for (var i = 0; i < _lines.Count; i++)
            {
                var text = _lines[i].Text?.Trim() ?? "";
                if (text.Length > 0) lines.Add((_lines[i].Time, SongSections.LineEnd(_lines, i), text));
            }
        _timeline.Lines = lines;
        _timeline.SetDuration(duration);
        DirectorTimelineHint.Text = Loc.T(synced ? "DirectorTimelineHint" : "DirectorTimelineNoSync");
        return true;
    }

    /// <summary>Every frame while the Director is open: the clock, the playhead and a song that changed.</summary>
    void UpdateTimeline()
    {
        if (_ruler is null || _playhead is null) return;
        var track = _lyrics.Track is { } t ? t.Title + "\n" + t.Artist : "";
        if (track != _timelineTrack)
        {
            _timelineTrack = track;
            UpdateDirectorSong();
        }
        if (SyncTimelineSong()) RedrawTimeline();

        var position = _scrubbing ?? _lyrics.GetAdjustedPosition();
        var width = _ruler.ActualWidth;
        if (_scrubbing is null && _lyrics.IsPlaying && !_ruler.IsMouseOver && !(_lanes?.IsMouseOver ?? false)
            && (position < _timeline.From || position > _timeline.From + _timeline.Span * 0.97) && _timeline.Span < _timeline.Duration)
        {
            // It turns the page instead of sliding, so the bars stay still while the song plays.
            _timeline.MoveTo(position - _timeline.Span * 0.04);
            RedrawTimeline();
        }
        var x = _timeline.X(Math.Clamp(position, 0, _timeline.Duration), width);
        var shown = x >= -1 && x <= width + 1 ? Visibility.Visible : Visibility.Hidden;
        if (_playhead.Visibility != shown) _playhead.Visibility = shown;
        if (Math.Abs(_playheadShift.X - x) > 0.2) _playheadShift.X = x;

        var clock = _scrubbing is { } to ? _lyrics.GetSeekPosition(to) : _lyrics.GetDisplayPosition();
        var time = $"{FormatClock(Math.Max(0, clock))}  /  {FormatClock(_timeline.Duration)}";
        if (DirectorTime.Text != time) DirectorTime.Text = time;
        var part = SongSections.IndexAt(_timeline.Sections, position);
        var name = part < 0 ? "" : MomentName(_timeline.Sections[part].Kind);
        if (DirectorPart.Text != name) DirectorPart.Text = name;
        if (DirectorPlayIcon.Playing != _lyrics.IsPlaying) DirectorPlayIcon.Playing = _lyrics.IsPlaying;
    }

    // ------------------------------------------------------------------ rows

    /// <summary>Rebuilds the rows: whatever is in front on the picture is on top here, like in any editor.</summary>
    void RebuildTimeline()
    {
        if (!_directorOpen || _lanes is null) return;
        SyncTimelineSong();
        var v = Visualizer;
        var rows = new List<TimelineRow>();
        DirectorRowLabels.Children.Clear();

        void Add(string key, string glyph, string title, Color hue, SongMoments moments, bool selected, bool visible,
            Action? toggleVisible = null, bool locked = false, Action? toggleLock = null, string? stack = null, bool alwaysOn = false)
        {
            rows.Add(new TimelineRow(key, moments, hue, selected, visible, key == StackLyrics, alwaysOn));
            DirectorRowLabels.Children.Add(BuildRowLabel(key, glyph, title, hue, selected, visible, toggleVisible, locked, toggleLock, stack));
        }

        var entries = StackEntries();
        entries.Reverse();
        foreach (var (key, _) in entries)
        {
            if (key == StackLyrics)
                Add(key, "", Loc.T("VisualizerLyrics"), HueLyrics, SongMoments.All, _visualizerMenu == VisualizerMenuKind.Lyrics, !_flatLyricsHidden,
                    Stage.Lyrics is not { } solid ? null : () => { solid.HideFlat = !solid.HideFlat; StageEdited(); BuilderValuesChanged(); }, stack: key, alwaysOn: true);
            else if (key == StackCredits)
                Add(key, "", Loc.T("VisualizerCredits"), HueCredits, SongMoments.All, _visualizerMenu == VisualizerMenuKind.Credits, v.ShowCredits,
                    () => { SetCreditsVisible(!v.ShowCredits); LoadVisualizerMenu(); RebuildTimeline(); }, stack: key, alwaysOn: true);
            else if (key == StackStage)
            {
                for (var i = Stage.Objects.Count - 1; i >= 0; i--)
                {
                    var o = Stage.Objects[i];
                    Add(o.Id, StageGlyph(o), StageObjectName(o), HueStage, o.Moments, o.Id == _selectedStageId, o.Visible && Stage.Visible,
                        () => { o.Visible = !o.Visible; if (o.Visible) Stage.Visible = true; SyncScene(); StageEdited(); BuilderRefresh(structure: true); },
                        o.Locked, () => { o.Locked = !o.Locked; StageEdited(); UpdateStageSelection(); RebuildTimeline(); }, stack: key);
                }
            }
            else if (v.Layers.FirstOrDefault(l => l.Id == key) is { } layer)
            {
                Add(key, LayerGlyph(layer.Kind), layer.Name.Length > 0 ? layer.Name : LayerKindName(layer.Kind), HueLayer, layer.Moments, layer.Id == _selectedLayerId, layer.Visible,
                    () => { layer.Visible = !layer.Visible; SceneLayerEdited(layer); UpdateSceneSelection(); RebuildTimeline(); },
                    layer.Locked, () => { layer.Locked = !layer.Locked; SceneLayerEdited(layer); SetSceneEditing(true); RebuildTimeline(); }, stack: key);
            }
        }
        Add(RowBackground, "", Loc.T("VisualizerBackground"), HueBackground, SongMoments.All, false, true, alwaysOn: true);

        _timeline.Rows = rows;
        _lanes.InvalidateMeasure();
        RedrawTimeline();
    }

    /// <summary>What was picked on the picture comes into view in the rows.</summary>
    void ShowSelectedRow()
    {
        var index = _timeline.Rows.ToList().FindIndex(r => r.Selected);
        if (index < 0) return;
        DirectorRowsScroll.UpdateLayout();
        var top = index * TimelineLanes.RowHeight;
        if (top < DirectorRowsScroll.VerticalOffset) DirectorRowsScroll.ScrollToVerticalOffset(top);
        else if (top + TimelineLanes.RowHeight > DirectorRowsScroll.VerticalOffset + DirectorRowsScroll.ViewportHeight)
            DirectorRowsScroll.ScrollToVerticalOffset(top + TimelineLanes.RowHeight - DirectorRowsScroll.ViewportHeight);
    }

    static string LayerGlyph(SceneLayerKind kind) => kind switch
    {
        SceneLayerKind.Cover => "",
        SceneLayerKind.Image => "",
        SceneLayerKind.Text => "",
        SceneLayerKind.Shape => "",
        _ => "",
    };

    static string StageObjectName(StageObject o) => o.Name.Length > 0 ? o.Name : StageKindName(o);

    static string StageKindName(StageObject o) => o.Kind switch
    {
        StageKind.Text => Loc.T("StageText"),
        StageKind.Lyrics => Loc.T("StageLyrics"),
        _ => StageShapeName(o.Shape),
    };

    static string StageGlyph(StageObject o) => o.Kind switch { StageKind.Text => "\uE8D2", StageKind.Lyrics => "\uE8D6", _ => "\uF158" };

    FrameworkElement BuildRowLabel(string key, string glyph, string title, Color hue, bool selected, bool visible,
        Action? toggleVisible, bool locked, Action? toggleLock, string? stack)
    {
        var row = new Grid { Height = TimelineLanes.RowHeight, Margin = new Thickness(8, 0, 6, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = title };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 2, 0, 2), Opacity = selected ? 1 : 0 };
        back.SetResourceReference(Border.BackgroundProperty, "SettingsGlassFillActive");
        Grid.SetColumnSpan(back, 3);
        row.Children.Add(back);

        var icon = new TextBlock
        {
            Text = glyph, FontFamily = IconFontFamily, FontSize = 12, Foreground = new SolidColorBrush(hue),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = visible ? 1 : 0.5,
        };
        row.Children.Add(icon);
        var name = new TextBlock
        {
            Text = title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, Opacity = visible ? 1 : 0.5,
        };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tools, 2);
        row.Children.Add(tools);
        // The order buttons only show on the row in use: the names need the room.
        var hover = new List<UIElement>();
        if (stack is not null)
        {
            hover.Add(RowButton("", "SceneMoveFront", () => ReorderStack(stack, +1)));
            hover.Add(RowButton("", "SceneMoveBack", () => ReorderStack(stack, -1)));
        }
        if (toggleLock is not null)
        {
            var button = RowButton(locked ? "" : "", "SceneToggleLock", toggleLock);
            if (!locked) hover.Add(button);
            else tools.Children.Add(button);
        }
        for (var i = 0; i < hover.Count; i++) tools.Children.Insert(i, hover[i]);
        if (toggleVisible is not null) tools.Children.Add(RowButton(visible ? "" : "", "SceneToggleVisible", toggleVisible));

        void Show(bool on)
        {
            foreach (var button in hover) button.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!selected) back.Opacity = on ? 0.55 : 0;
        }
        Show(false);
        row.MouseEnter += (_, __) => Show(true);
        row.MouseLeave += (_, __) => Show(false);
        row.MouseLeftButtonUp += (_, e) => { if (!e.Handled) SelectRow(key); e.Handled = true; };
        return row;
    }

    Button RowButton(string glyph, string tipKey, Action click)
    {
        var button = SmallIcon(glyph, tipKey, click);
        button.Width = 22;
        button.Height = 24;
        return button;
    }

    void SelectRow(string key)
    {
        if (key == StackLyrics) OpenVisualizerMenu(VisualizerMenuKind.Lyrics);
        else if (key == StackCredits) OpenVisualizerMenu(VisualizerMenuKind.Credits);
        else if (key == RowBackground)
        {
            SelectLayer(null);
            ShowDirectorTab(DirectorTab.Background);
        }
        else if (Stage.Objects.Any(o => o.Id == key)) SelectStage(key);
        else SelectLayer(key);
    }

    void ToggleRowPart(string key, SongMoments part)
    {
        if (Stage.Objects.FirstOrDefault(o => o.Id == key) is { } o)
        {
            o.Moments ^= part;
            StageEdited();
        }
        else if (Visualizer.Layers.FirstOrDefault(l => l.Id == key) is { } layer)
        {
            layer.Moments ^= part;
            SceneLayerEdited(layer, restyle: false);
        }
        else return;
        BuilderValuesChanged();
        RebuildTimeline();
    }
}
