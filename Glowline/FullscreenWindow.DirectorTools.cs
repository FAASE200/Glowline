using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The strip over the picture (line things up, snap, guides), the line of hints and the Settings tab of the Director.
public partial class FullscreenWindow
{
    enum AlignTo { Left, Center, Right, Top, Middle, Bottom }
    enum SettingsSection { Sound, Ai }

    // The room of the picture, for what has to fit over it.
    double _pictureRoom;
    bool _snapping = true;
    SettingsSection _settingsSection;

    void WireDirectorTools()
    {
        // A line where things go, and two bars against it.
        foreach (var (where, picture) in new[]
        {
            (AlignTo.Left, "M0,0H1.5V14H0Z M3.5,2.5H14V6H3.5Z M3.5,8H10V11.5H3.5Z"),
            (AlignTo.Center, "M6.25,0H7.75V2.5H13V6H7.75V8H11V11.5H7.75V14H6.25V11.5H3V8H6.25V6H1V2.5H6.25Z"),
            (AlignTo.Right, "M12.5,0H14V14H12.5Z M0,2.5H10.5V6H0Z M4,8H10.5V11.5H4Z"),
            (AlignTo.Top, "M0,0V1.5H14V0Z M2.5,3.5V14H6V3.5Z M8,3.5V10H11.5V3.5Z"),
            (AlignTo.Middle, "M0,6.25V7.75H2.5V13H6V7.75H8V11H11.5V7.75H14V6.25H11.5V3H8V6.25H6V1H2.5V6.25Z"),
            (AlignTo.Bottom, "M0,12.5V14H14V12.5Z M2.5,0V10.5H6V0Z M8,4V10.5H11.5V4Z"),
        })
        {
            var icon = new Path { Data = Geometry.Parse(picture), Width = 14, Height = 14, SnapsToDevicePixels = true };
            var button = new Button { Content = icon, Width = 32, Height = 26, Padding = new Thickness(0), Style = (Style)FindResource("DirectorMenu"), ToolTip = Loc.T("Align" + where) };
            icon.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = button });
            System.Windows.Automation.AutomationProperties.SetName(button, Loc.T("Align" + where));
            button.Click += (_, __) => AlignSelected(where);
            DirectorAlignTools.Children.Add(button);
        }
        DirectorSnapButton.IsChecked = _snapping;
        DirectorSnapButton.Click += (_, __) => _snapping = DirectorSnapButton.IsChecked == true;
        DirectorGuidesButton.Click += (_, __) => ShowPictureGuides(DirectorGuidesButton.IsChecked == true);
        // A button that was clicked gives the keyboard back: the arrows and the space bar belong to the design.
        Director.AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((_, __) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase) Focus();
        })), handledEventsToo: true);
    }

    /// <summary>In a narrow window the strip over the picture keeps what is used the most.</summary>
    void FitToolStrip()
    {
        var leave = new FrameworkElement[] { DirectorMotionText, DirectorSwitchGroup };
        foreach (var part in leave) part.Visibility = Visibility.Visible;
        foreach (var part in leave)
        {
            DirectorTools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            DirectorMotionButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (DirectorTools.DesiredSize.Width + DirectorMotionButton.DesiredSize.Width + 8 <= _pictureRoom) break;
            part.Visibility = Visibility.Collapsed;
        }
    }

    // ------------------------------------------------------------------ lining up

    /// <summary>What can be lined up right now: a layer that is not locked, or the lyrics.</summary>
    bool CanAlign => SelectedLayer is { Locked: false } || _visualizerMenu == VisualizerMenuKind.Lyrics;

    /// <summary>Puts what is selected against an edge of the picture, or in its middle.</summary>
    void AlignSelected(AlignTo where)
    {
        // A turned element is as wide as the box around it.
        static (double Width, double Height) BoxOf(SceneLayer l, double aspect)
        {
            var (sin, cos) = (Math.Abs(Math.Sin(l.Rotation * Math.PI / 180)), Math.Abs(Math.Cos(l.Rotation * Math.PI / 180)));
            return (l.Width * cos + l.Height * sin / aspect, l.Height * cos + l.Width * sin * aspect);
        }
        static double Place(AlignTo where, double size) => where switch
        {
            AlignTo.Left or AlignTo.Top => size / 2,
            AlignTo.Right or AlignTo.Bottom => 1 - size / 2,
            _ => 0.5,
        };
        var across = where is AlignTo.Left or AlignTo.Center or AlignTo.Right;
        if (SelectedLayer is { Locked: false } layer)
        {
            var (width, height) = BoxOf(layer, VisualizerCanvas.ActualWidth / Math.Max(1, VisualizerCanvas.ActualHeight));
            if (across) layer.X = Place(where, width);
            else layer.Y = Place(where, height);
            SceneLayerEdited(layer, restyle: false);
            UpdateSceneSelection();
        }
        else if (_visualizerMenu == VisualizerMenuKind.Lyrics)
        {
            var v = Visualizer;
            if (across) v.LyricsX = Place(where, v.LyricsWidthPercent / 100);
            else v.LyricsY = Place(where, v.LyricsHeightPercent / 100);
            OnVisualizerEdited(reloadBackground: false);
        }
        BuilderValuesChanged();
    }

    // ------------------------------------------------------------------ guides

    Canvas? _pictureGuides;

    bool GuidesShown => _pictureGuides is { Visibility: Visibility.Visible };

    /// <summary>The thirds and the middle of the picture. They are only for the editor and things snap to them.</summary>
    void ShowPictureGuides(bool on)
    {
        DirectorGuidesButton.IsChecked = on;
        if (_pictureGuides is null)
        {
            if (!on) return;
            _pictureGuides = new Canvas { IsHitTestVisible = false };
            Panel.SetZIndex(_pictureGuides, 780);
            VisualizerCanvas.Children.Add(_pictureGuides);
        }
        _pictureGuides.Visibility = on && _directorOpen ? Visibility.Visible : Visibility.Collapsed;
        LayoutPictureGuides();
    }

    void LayoutPictureGuides()
    {
        if (_pictureGuides is not { Visibility: Visibility.Visible } guides) return;
        guides.Children.Clear();
        var (w, h) = (VisualizerLayer.ActualWidth, VisualizerLayer.ActualHeight);
        void Line(double x1, double y1, double x2, double y2, byte strength)
        {
            // Light over dark, so it can be seen on any picture.
            foreach (var (color, width) in new[] { (Colors.Black, 3.0), (Colors.White, 1.0) })
                guides.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = width / _editorScale, Stroke = new SolidColorBrush(Color.FromArgb(color == Colors.Black ? (byte)(strength / 3) : strength, color.R, color.G, color.B)) });
        }
        foreach (var at in new[] { 1 / 3.0, 2 / 3.0, 0.5 })
        {
            var strength = (byte)(at == 0.5 ? 0x90 : 0x55);
            Line(w * at, 0, w * at, h, strength);
            Line(0, h * at, w, h * at, strength);
        }
    }

    // ------------------------------------------------------------------ hints and settings

    /// <summary>The line at the bottom says which keys do something right now.</summary>
    void ShowHints()
    {
        if (!_directorOpen) return;
        DirectorAlignTools.IsEnabled = CanAlign;
        DirectorAlignTools.Opacity = CanAlign ? 1 : 0.4;
        DirectorHints.Text = Loc.T(SelectedLoopKey is not null ? "HintKey"
            : SelectedLayer is not null ? "HintLayer"
            : _visualizerMenu != VisualizerMenuKind.None ? "HintSong"
            : "HintDesign");
    }

    void BuildSettingsTab(Panel host)
    {
        VizSegments(host, null, new (SettingsSection, object)[] { (SettingsSection.Sound, Loc.T("SceneSoundTitle")), (SettingsSection.Ai, Loc.T("DirectorTabAi")) }, 2, () => _settingsSection, v =>
        {
            _settingsSection = v;
            Dispatcher.BeginInvoke(() => { RebuildLibrary(); DirectorLibraryScroll.ScrollToTop(); });
        });
        if (_settingsSection == SettingsSection.Sound) BuildSoundTab(host);
        else BuildAiTab(host);
    }

    // ------------------------------------------------------------------ the parts of the song

    IReadOnlyList<SongSection> _sections = Array.Empty<SongSection>();
    (int Count, double First, double Last, double Duration) _sectionsKey = (-1, 0, 0, 0);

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
    double PresenceNow(SongMoments moments, bool selected)
    {
        if ((moments & SongMoments.All) == SongMoments.All) return 1;
        var presence = SongSections.Presence(moments, Sections(), _lyrics.GetAdjustedPosition());
        return _visualizerEditing && selected ? Math.Max(0.3, presence) : presence;
    }

    static double Around(double degrees)
    {
        degrees %= 360;
        return Math.Round(degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees, 1);
    }
}
