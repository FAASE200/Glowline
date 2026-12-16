using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The Director's timeline is for the loops of the 2D and 3D elements and of the camera: one bar for each, with its keys.
// It has nothing to do with the song and it is only there while something has a loop. Every element is listed in its tab.
public partial class FullscreenWindow
{
    const string RowBackground = "#background";
    const string RowCamera = "#camera";

    bool _cameraSelected;
    StackPanel? _elementList;

    readonly TimelineModel _timeline = new();
    TimelineRuler? _ruler;
    TimelineLanes? _lanes;
    TimelineHeads? _rulerHead, _laneHeads;
    PlayPauseIcon? _loopIcon;
    TextBlock? _loopClock;
    Button? _keyAdd, _keyDelete;
    string _directorTrack = "";

    static readonly Color HueLyrics = Color.FromRgb(0x5B, 0x7C, 0xFF);
    static readonly Color HueCredits = Color.FromRgb(0x3D, 0xB8, 0xA5);
    static readonly Color HueLayer = Color.FromRgb(0xE8, 0x7B, 0x9D);
    static readonly Color HueStage = Color.FromRgb(0x9B, 0x6B, 0xF2);
    static readonly Color HueCamera = Color.FromRgb(0xE0, 0x9B, 0x3D);
    static readonly Color HueBackground = Color.FromRgb(0x8A, 0x93, 0xA6);

    void WireTimeline()
    {
        _ruler = new TimelineRuler(_timeline);
        _rulerHead = new TimelineHeads(_timeline, ruler: true);
        _lanes = new TimelineLanes(_timeline);
        _laneHeads = new TimelineHeads(_timeline, ruler: false);
        DirectorRulerHost.Children.Add(_ruler);
        DirectorRulerHost.Children.Add(_rulerHead);
        DirectorLanesHost.Children.Add(_lanes);
        DirectorLanesHost.Children.Add(_laneHeads);

        _loopIcon = new PlayPauseIcon { Width = 14, Height = 14 };
        var play = new Button { Content = _loopIcon, Width = 32, Height = 28, Style = (Style)FindResource("SettingsIconAction"), ToolTip = Loc.T("LoopPlayTip") };
        play.Click += (_, __) => ToggleLoops();
        _loopClock = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 1), MinWidth = 78 };
        System.Windows.Documents.Typography.SetNumeralAlignment(_loopClock, FontNumeralAlignment.Tabular);
        _loopClock.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        Button Tool(string key, Action click)
        {
            var button = new Button { Content = Loc.T(key), Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0), Style = (Style)FindResource("SettingsAction"), ToolTip = Loc.T(key + "Tip") };
            button.Click += (_, __) => click();
            return button;
        }
        _keyAdd = Tool("LoopKeyAdd", AddLoopKeyHere);
        _keyDelete = Tool("LoopKeyDelete", () => DeleteLoopKey());
        foreach (var one in new UIElement[] { play, _loopClock, _keyAdd, _keyDelete }) DirectorTimelineTools.Children.Add(one);

        _ruler.Scrubbed += seconds =>
        {
            if ((_timeline.Rows.FirstOrDefault(r => r.Selected) ?? _timeline.Rows.FirstOrDefault()) is not { } row) return;
            _keyAt = null;
            _loopHeld = true;
            GoToMoment(row.Loop, Math.Min(1, seconds / row.Loop.Seconds));
            KeyChanged();
        };
        _lanes.MomentPressed += (key, at) =>
        {
            SelectRow(key);
            if (LoopOf(key) is not { } loop) return;
            _keyAt = null;
            _loopHeld = true;
            GoToMoment(loop, at);
            KeyChanged();
        };
        _lanes.KeyPressed += SelectLoopKey;
        _lanes.KeyAsked += (key, at) =>
        {
            SelectRow(key);
            AddLoopKey(key, at);
        };
        _lanes.KeyMoved += (key, one, at, done) =>
        {
            if (LoopOf(key) is not { } loop) return;
            // Sticks to the start, the end, the middle and the quarters, unless Alt is held.
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && Math.Round(at * 4) / 4 is var near && Math.Abs(at - near) < 0.012) at = near;
            loop.MoveKey(one, at);
            _keyAt = one.At;
            GoToMoment(loop, one.At);
            LoopEdited(key, done);
            UpdateKeyInRows();
            BuilderValuesChanged();
        };
        _lanes.LengthChanged += (key, seconds, done) =>
        {
            if (LoopOf(key) is not { } loop) return;
            loop.Seconds = LoopLimits.Seconds.Clamp(Math.Round(seconds / 0.05) * 0.05);
            LoopEdited(key, done);
            _lanes.InvalidateVisual();
            BuilderValuesChanged();
            if (done) RebuildTimeline();
        };
        DirectorZoom.ValueChanged += (_, e) =>
        {
            if (!_loadingVisualizerMenu) ZoomTimeline(e.NewValue, _timeline.From + _timeline.Span / 2);
        };
        DirectorTimeline.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                ZoomTimeline(_timeline.Zoom + (e.Delta > 0 ? 0.08 : -0.08), _timeline.Time(Mouse.GetPosition(_ruler).X, _ruler.ActualWidth));
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                _timeline.MoveTo(_timeline.From - Math.Sign(e.Delta) * _timeline.Span * 0.12);
                RedrawTimeline();
            }
            else return;
            e.Handled = true;
        };
        DirectorTimelineHint.Text = Loc.T("LoopTimelineHint");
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

    /// <summary>Every frame while the Director is open: the clock of the song under the picture and the loops.</summary>
    void UpdateTimeline()
    {
        var track = _lyrics.Track is { } t ? t.Title + "\n" + t.Artist : "";
        if (track != _directorTrack)
        {
            _directorTrack = track;
            UpdateDirectorSong();
        }
        var length = SongDuration();
        var time = length > 0 ? $"{FormatClock(Math.Max(0, _lyrics.GetDisplayPosition()))}  /  {FormatClock(length)}" : "";
        if (DirectorTime.Text != time) DirectorTime.Text = time;
        var sections = Sections();
        var name = SongSections.IndexAt(sections, _lyrics.GetAdjustedPosition()) is var part and >= 0 ? MomentName(sections[part].Kind) : "";
        if (DirectorPart.Text != name) DirectorPart.Text = name;
        if (DirectorPlayIcon.Playing != _lyrics.IsPlaying) DirectorPlayIcon.Playing = _lyrics.IsPlaying;

        if (_timeline.Rows.Count == 0) return;
        _rulerHead!.Show(_loopTime);
        _laneHeads!.Show(_loopTime);
        if (_loopIcon!.Playing != LoopsRun) _loopIcon.Playing = LoopsRun;
        var row = _timeline.Rows.FirstOrDefault(r => r.Selected) ?? _timeline.Rows[0];
        var clock = string.Create(CultureInfo.CurrentCulture, $"{(row.KeyAt ?? row.Loop.Phase(_loopTime)) * row.Loop.Seconds:0.00} / {row.Loop.Seconds:0.##} s");
        if (_loopClock!.Text != clock) _loopClock.Text = clock;
    }

    // ------------------------------------------------------------------ rows

    /// <summary>Rebuilds the rows: what is in front first and the camera at the end. Without loops there is no timeline and the picture takes its room.</summary>
    void RebuildTimeline()
    {
        if (!_directorOpen || _lanes is null) return;
        FillElementList();
        var rows = new List<TimelineRow>();
        DirectorRowLabels.Children.Clear();
        void Add(string key, LoopAnimation loop, Color hue, bool selected, bool visible, FrameworkElement label)
        {
            rows.Add(new TimelineRow(key, loop, hue, selected, visible, selected ? SelectedLoopKey?.At : null));
            DirectorRowLabels.Children.Add(label);
        }
        for (var i = Stage.Objects.Count - 1; i >= 0; i--)
            if (Stage.Objects[i] is { Loop: { } loop } o) Add(o.Id, loop, HueStage, o.Id == _selectedStageId, o.Visible && Stage.Visible, StageRowLabel(o));
        foreach (var layer in Visualizer.Layers.OrderByDescending(l => l.Order))
            if (layer.Loop is { } loop) Add(layer.Id, loop, HueLayer, layer.Id == _selectedLayerId, layer.Visible, LayerRowLabel(layer));
        if (Stage is { HasObjects: true, CameraLoop: { } around }) Add(RowCamera, around, HueCamera, _cameraSelected, Stage.Visible, CameraRowLabel());

        var before = _timeline.Rows.Count;
        _timeline.Rows = rows;
        _timeline.Fit();
        _lanes.InvalidateMeasure();
        RedrawTimeline();
        UpdateKeyTools();
        if (before != rows.Count) LayoutDirector(animate: before == 0 != (rows.Count == 0));
    }

    /// <summary>The height the timeline needs; 0 while nothing has a loop.</summary>
    double TimelineHeight(double window) => _timeline.Rows.Count == 0 ? 0
        : Math.Round(Math.Min(38 + 30 + _timeline.Rows.Count * TimelineLanes.RowHeight + 26, Math.Max(168, window * 0.32)));

    /// <summary>Only the key in use changed: the diamonds are drawn again without touching the labels.</summary>
    void UpdateKeyInRows()
    {
        _timeline.Rows = _timeline.Rows.Select(r => r with { KeyAt = r.Selected ? SelectedLoopKey?.At : null }).ToList();
        _lanes?.InvalidateVisual();
        UpdateKeyTools();
    }

    void UpdateKeyTools()
    {
        if (_keyAdd is null) return;
        var loop = SelectedLoop;
        _keyAdd.IsEnabled = loop is not null && loop.Keys.Count < LoopLimits.MaxKeys && SelectedLoopKey is null;
        _keyDelete!.IsEnabled = SelectedLoopKey is not null && loop!.Keys.Count > 1;
    }

    FrameworkElement StageRowLabel(StageObject o) =>
        BuildRowLabel(o.Id, StageGlyph(o), StageObjectName(o), HueStage, o.Id == _selectedStageId, o.Visible && Stage.Visible,
            () => { o.Visible = !o.Visible; if (o.Visible) Stage.Visible = true; SyncScene(); StageEdited(); BuilderRefresh(structure: true); },
            o.Locked, () => { o.Locked = !o.Locked; StageEdited(); UpdateStageSelection(); RebuildTimeline(); }, StackStage);

    FrameworkElement LayerRowLabel(SceneLayer layer) =>
        BuildRowLabel(layer.Id, LayerGlyph(layer.Kind), layer.Name.Length > 0 ? layer.Name : LayerKindName(layer.Kind), HueLayer, layer.Id == _selectedLayerId, layer.Visible,
            () => { layer.Visible = !layer.Visible; SceneLayerEdited(layer); UpdateSceneSelection(); RebuildTimeline(); },
            layer.Locked, () => { layer.Locked = !layer.Locked; SceneLayerEdited(layer); SetSceneEditing(true); RebuildTimeline(); }, layer.Id);

    FrameworkElement CameraRowLabel() => BuildRowLabel(RowCamera, "\uE714", Loc.T("StageCamera"), HueCamera, _cameraSelected, Stage.Visible, null, false, null, null);

    /// <summary>Everything the design has, what is in front first.</summary>
    void FillElementList()
    {
        if (_elementList is null) return;
        var v = Visualizer;
        _elementList.Children.Clear();
        var entries = StackEntries();
        entries.Reverse();
        // In the 3D view what is in it comes first.
        if (_view3D) entries = entries.OrderBy(e => e.Key == StackStage ? 0 : 1).ToList();
        foreach (var (key, _) in entries)
        {
            if (key == StackLyrics)
                _elementList.Children.Add(BuildRowLabel(key, "\uE8D6", Loc.T("VisualizerLyrics"), HueLyrics, _visualizerMenu == VisualizerMenuKind.Lyrics, !_flatLyricsHidden,
                    Stage.Lyrics is not { } solid ? null : () => { solid.HideFlat = !solid.HideFlat; StageEdited(); BuilderValuesChanged(); }, false, null, key));
            else if (key == StackCredits)
                _elementList.Children.Add(BuildRowLabel(key, "\uE8EC", Loc.T("VisualizerCredits"), HueCredits, _visualizerMenu == VisualizerMenuKind.Credits, v.ShowCredits,
                    () => { SetCreditsVisible(!v.ShowCredits); LoadVisualizerMenu(); RebuildTimeline(); }, false, null, key));
            else if (key == StackStage)
            {
                for (var i = Stage.Objects.Count - 1; i >= 0; i--) _elementList.Children.Add(StageRowLabel(Stage.Objects[i]));
                if (Stage.HasObjects) _elementList.Children.Add(CameraRowLabel());
            }
            else if (v.Layers.FirstOrDefault(l => l.Id == key) is { } layer) _elementList.Children.Add(LayerRowLabel(layer));
        }
        if (!Stage.HasObjects && _view3D) _elementList.Children.Insert(0, CameraRowLabel());
        _elementList.Children.Add(BuildRowLabel(RowBackground, "\uE91B", Loc.T("VisualizerBackground"), HueBackground, false, true, null, false, null, null));
    }

    // ------------------------------------------------------------------ labels

    /// <summary>What was picked on the picture comes into view in the rows.</summary>
    void ShowSelectedRow()
    {
        if (_elementList?.Children.OfType<FrameworkElement>().FirstOrDefault(r => r.Tag is true) is { } picked)
        {
            _elementList.UpdateLayout();
            picked.BringIntoView();
        }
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
        SceneLayerKind.Cover => "\uE93C",
        SceneLayerKind.Image => "\uE91B",
        SceneLayerKind.Text => "\uE8D2",
        SceneLayerKind.Shape => "\uF158",
        _ => "\uE9D9",
    };

    static string StageObjectName(StageObject o) => o.Name.Length > 0 ? o.Name : StageKindName(o);

    static string StageKindName(StageObject o) => o.Kind switch
    {
        StageKind.Text => Loc.T("StageText"),
        StageKind.Lyrics => Loc.T("StageLyrics"),
        StageKind.Picture => Loc.T("StagePicture"),
        StageKind.Model => Loc.T("StageModel"),
        _ => StageShapeName(o.Shape),
    };

    static string StageGlyph(StageObject o) => o.Kind switch { StageKind.Text => "\uE8D2", StageKind.Lyrics => "\uE8D6", StageKind.Picture => "\uE91B", _ => "\uF158" };

    FrameworkElement BuildRowLabel(string key, string glyph, string title, Color hue, bool selected, bool visible,
        Action? toggleVisible, bool locked, Action? toggleLock, string? stack)
    {
        var row = new Grid { Height = TimelineLanes.RowHeight, Margin = new Thickness(8, 0, 6, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = title, Tag = selected };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = new Border { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 0, 1), Opacity = selected ? 1 : 0 };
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
            hover.Add(RowButton("\uE70E", "SceneMoveFront", () => ReorderStack(stack, +1)));
            hover.Add(RowButton("\uE70D", "SceneMoveBack", () => ReorderStack(stack, -1)));
        }
        if (toggleLock is not null)
        {
            var button = RowButton(locked ? "\uE72E" : "\uE785", "SceneToggleLock", toggleLock);
            if (!locked) hover.Add(button);
            else tools.Children.Add(button);
        }
        for (var i = 0; i < hover.Count; i++) tools.Children.Insert(i, hover[i]);
        if (toggleVisible is not null) tools.Children.Add(RowButton(visible ? "\uE7B3" : "\uED1A", "SceneToggleVisible", toggleVisible));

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
        if (key == RowCamera)
        {
            if (_cameraSelected) return;
            SelectLayer(null);
            (_cameraSelected, _aimSelected) = (true, false);
            BuilderSelectionChanged();
        }
        else if (key == StackLyrics) OpenVisualizerMenu(VisualizerMenuKind.Lyrics);
        else if (key == StackCredits) OpenVisualizerMenu(VisualizerMenuKind.Credits);
        else if (key == RowBackground)
        {
            SelectLayer(null);
            ShowDirectorTab(DirectorTab.Background);
        }
        else if (Stage.Objects.Any(o => o.Id == key)) SelectStage(key);
        else SelectLayer(key);
    }
}
