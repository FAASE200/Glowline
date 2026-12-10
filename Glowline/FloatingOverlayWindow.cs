using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

/// <summary>
/// The lyrics floating over the desktop: a small always-on-top window that never takes the focus and has no taskbar
/// button, for playing, coding or watching something else. It draws the lyrics with the same engine as the full-screen
/// view (glide, focus blur, word-by-word highlight, waiting dots, glow with the beat) in one of five looks, the same
/// ones the OBS overlay has. It steps aside while the full-screen view is in front.
/// </summary>
public sealed class FloatingOverlayWindow : Window
{
    static FloatingOverlayWindow? _instance;

    /// <summary>How each look is made up. There are no panels: only letters over whatever is behind the window.</summary>
    sealed record Look(int Width, StageLook Stage, bool Header, double CoverSize, Thickness Padding, double ListHeight, double Shadow);

    // 1 List, 2 Subtitles, 3 Card (as in the OBS page), 4 Compact and 5 Edge (only here).
    static Look LookOf(int design) => OverlayDesigns.Clamp(design) switch
    {
        2 => new Look(720, new StageLook(0, 0, true, TextAlignment.Center, 0.8, Colors.White, Colors.White),
            false, 0, new Thickness(12, 6, 12, 6), 0, 1.0),
        3 => new Look(560, new StageLook(0, 1, true, TextAlignment.Left, 0.9, Colors.White, Colors.White),
            true, 58, new Thickness(12, 8, 12, 8), 0, 0.85),
        4 => new Look(460, new StageLook(0, 0, true, TextAlignment.Left, 0.7, Colors.White, Colors.White),
            true, 30, new Thickness(12, 6, 12, 6), 0, 0.9),
        5 => new Look(520, new StageLook(1, 2, false, TextAlignment.Right, 1.0, Colors.White, Colors.White),
            false, 0, new Thickness(12, 8, 12, 8), 270, 0.85),
        _ => new Look(560, new StageLook(1, 2, false, TextAlignment.Center, 1.0, Colors.White, Colors.White),
            true, 40, new Thickness(12, 8, 12, 8), 270, 0.85),
    };

    const double FontBase = 26;
    const double ShadowRoom = 18;

    readonly Grid _root = new() { Margin = new Thickness(ShadowRoom) };
    readonly Grid _content = new();
    readonly Image _cover = new() { Stretch = Stretch.UniformToFill };
    readonly Border _coverFrame = new() { ClipToBounds = true, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 12, 0) };
    readonly TextBlock _title = new() { FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White };
    readonly TextBlock _artist = new() { TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromArgb(0xBB, 0xFF, 0xFF, 0xFF)) };
    readonly Grid _header = new() { Margin = new Thickness(0, 0, 0, 12) };
    readonly LyricsStageView _stage = new();
    readonly TextBlock _message = new()
    {
        Foreground = new SolidColorBrush(Color.FromArgb(0xBB, 0xFF, 0xFF, 0xFF)), FontSize = 16, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        Margin = new Thickness(0, 8, 0, 8),
    };
    readonly Button _close;
    readonly DispatcherTimer _watch;

    Look _look;
    int _design;
    string _trackKey = "";
    IReadOnlyList<LrcLine>? _lines;
    LyricsState _state = LyricsState.Idle;
    bool _rendering;
    DateTime _lastFrame = DateTime.UtcNow;
    CancellationTokenSource? _coverCts;

    /// <summary>Shows, hides or restyles the window according to the saved settings.</summary>
    public static void Sync()
    {
        var settings = App.Settings.Settings;
        if (settings.FloatingOverlayEnabled && !App.SnapshotMode)
        {
            _instance ??= new FloatingOverlayWindow();
            _instance.ApplyDesign(settings.FloatingOverlayDesign);
            if (!_instance.IsVisible) _instance.Show();
        }
        else if (_instance is not null)
        {
            _instance.Close();
            _instance = null;
        }
    }

    public static void Toggle()
    {
        App.Settings.Settings.FloatingOverlayEnabled = !App.Settings.Settings.FloatingOverlayEnabled;
        App.Settings.ScheduleSave();
        Sync();
        App.MainWindowRef?.RefreshExtrasUi();
    }

    FloatingOverlayWindow()
    {
        Title = "Glowline overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        _look = LookOf(1);
        _design = 0;
        Width = _look.Width + ShadowRoom * 2;
        var area = SystemParameters.WorkArea;
        Left = App.Settings.Settings.FloatingOverlayLeft ?? area.Right - Width - 12;
        Top = App.Settings.Settings.FloatingOverlayTop ?? area.Bottom - 340;

        // The cover and the title above the lyrics (the looks with a header).
        _coverFrame.Child = _cover;
        _coverFrame.VerticalAlignment = VerticalAlignment.Center;
        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(_title);
        meta.Children.Add(_artist);
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(meta, 1);
        _header.Children.Add(_coverFrame);
        _header.Children.Add(meta);

        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_stage, 1);
        Grid.SetRow(_message, 1);
        _content.Children.Add(_header);
        _content.Children.Add(_stage);
        _content.Children.Add(_message);

        _close = new Button
        {
            Content = "✕", Width = 24, Height = 24, FontSize = 11, Padding = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Opacity = 0, Focusable = false, Margin = new Thickness(0, 4, 4, 0),
            ToolTip = Loc.T("FloatingOverlayHide"),
        };
        _close.Click += (_, __) => Toggle();

        _root.Children.Add(_content);
        _root.Children.Add(_close);
        Content = _root;
        _root.Cursor = Cursors.SizeAll;
        _root.Background = Brushes.Transparent;

        _stage.LayoutChanged += FitStage;
        MouseEnter += (_, __) => _close.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
        MouseLeave += (_, __) => _close.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(150)));
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            var (left, top) = (Left, Top);
            try { DragMove(); }
            catch (InvalidOperationException) { }
            // A click without moving must not pin the window to where it happens to be.
            if (Math.Abs(Left - left) > 0.5 || Math.Abs(Top - top) > 0.5) SavePosition();
        };
        MouseRightButtonUp += (_, e) => { ShowMenu(); e.Handled = true; };

        _watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _watch.Tick += (_, __) => Refresh(false);
        App.Lyrics.Changed += OnLyricsChanged;
        SourceInitialized += (_, __) => MakeToolWindow();
        Loaded += (_, __) => PlaceWindow();
        // The height follows the look and the lines; when the window has not been placed by hand it stays on the corner,
        // and it never ends up below the work area.
        SizeChanged += (_, e) =>
        {
            if (!IsLoaded) return;
            var area = SystemParameters.WorkArea;
            if (App.Settings.Settings.FloatingOverlayLeft is null && e.WidthChanged) Left = area.Right - ActualWidth - 12;
            if (!e.HeightChanged) return;
            if (App.Settings.Settings.FloatingOverlayTop is null) Top = area.Bottom - ActualHeight - 12;
            else if (Top + ActualHeight > area.Bottom + ShadowRoom) Top = Math.Max(area.Top, area.Bottom + ShadowRoom - ActualHeight);
        };
        Closed += (_, __) =>
        {
            _watch.Stop();
            StopRendering();
            App.Lyrics.Changed -= OnLyricsChanged;
            _coverCts?.Cancel();
        };
        _watch.Start();
    }

    void OnLyricsChanged() => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Refresh(false)));

    void ApplyDesign(int design)
    {
        design = OverlayDesigns.Clamp(design);
        if (design == _design) return;
        _design = design;
        _look = LookOf(design);
        Width = _look.Width + ShadowRoom * 2;

        _content.Margin = _look.Padding;
        // Without a panel behind them the letters need a soft dark shadow to be read over anything.
        _content.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 9, ShadowDepth = 1.5, Direction = 270, Opacity = _look.Shadow, RenderingBias = RenderingBias.Performance };

        _header.Visibility = _look.Header ? Visibility.Visible : Visibility.Collapsed;
        _coverFrame.Width = _coverFrame.Height = _look.CoverSize;
        _coverFrame.CornerRadius = new CornerRadius(_look.CoverSize > 50 ? 14 : 9);
        _title.FontSize = _look.CoverSize > 50 ? 17 : _look.CoverSize > 35 ? 14 : 12;
        _artist.FontSize = _look.CoverSize > 50 ? 13 : _look.CoverSize > 35 ? 12 : 11;

        _stage.BaseFontSize = FontBase;
        _stage.Look = _look.Stage;
        _stage.SetDotsBrush(new SolidColorBrush(_look.Stage.Sung));
        // The list fades its top and bottom lines into nothing; the compact looks show whole lines.
        _stage.OpacityMask = _look.Stage.Compact
            ? null
            : new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, 0, 0, 0), 0), new(Colors.Black, 0.16), new(Colors.Black, 0.84), new(Color.FromArgb(0, 0, 0, 0), 1),
            }, new Point(0, 0), new Point(0, 1));
        FitStage();
        Refresh(forceReload: true);
    }

    /// <summary>The list has a height of its own; the compact looks take what their lines need.</summary>
    void FitStage()
    {
        _stage.Height = _look.ListHeight > 0 ? _look.ListHeight : Math.Max(_stage.DesiredStageHeight, FontBase * _look.Stage.FontScale * 1.5);
    }

    bool ShouldBeHidden(TrackInfo? track) => App.Primary?.IsShowingFullscreen == true || track is null;

    void Refresh(bool forceReload = false)
    {
        var lyrics = App.Lyrics;
        var track = lyrics.Track;
        var hidden = ShouldBeHidden(track);
        var visibility = hidden ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != visibility) Visibility = visibility;
        if (hidden || track is null)
        {
            StopRendering();
            return;
        }

        if (track.Key != _trackKey)
        {
            _trackKey = track.Key;
            _title.Text = track.Title;
            _artist.Text = track.Artist;
            LoadCover(track);
        }
        if (forceReload || !ReferenceEquals(_lines, lyrics.Lines) || _state != lyrics.State)
        {
            _lines = lyrics.Lines;
            _state = lyrics.State;
            var synced = lyrics.State == LyricsState.Synced && lyrics.Lines.Count > 0;
            if (synced)
            {
                _message.Visibility = Visibility.Collapsed;
                _stage.Visibility = Visibility.Visible;
                _stage.SetLyrics(lyrics.Lines, App.Designs.Active.Lyrics.ShowBackingVocals);
            }
            else
            {
                _stage.SetLyrics(null, true);
                _stage.Visibility = Visibility.Collapsed;
                _message.Text = lyrics.State switch
                {
                    LyricsState.Searching => Loc.T("FloatingOverlaySearching"),
                    LyricsState.Instrumental => "♪",
                    LyricsState.Plain => Loc.T("FloatingOverlayNotSynced"),
                    _ => Loc.T("FloatingOverlayNoLyrics"),
                };
                _message.Visibility = Visibility.Visible;
            }
        }

        if (_message.Visibility == Visibility.Visible) StopRendering();
        else StartRendering();
    }

    async void LoadCover(TrackInfo track)
    {
        _coverCts?.Cancel();
        var cts = new CancellationTokenSource();
        _coverCts = cts;
        _cover.Source = null;
        _coverFrame.Visibility = Visibility.Collapsed;
        if (!_look.Header || _look.CoverSize <= 0) return;
        try
        {
            var result = await App.CoverArt.GetAsync(track, cts.Token);
            if (cts.IsCancellationRequested || !result.HasImage) return;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 160;
            bmp.StreamSource = new System.IO.MemoryStream(result.Bytes!);
            bmp.EndInit();
            bmp.Freeze();
            _cover.Source = bmp;
            _coverFrame.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Write("floating cover: " + ex.Message);
        }
    }

    void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        _lastFrame = DateTime.UtcNow;
        CompositionTarget.Rendering += OnRender;
    }

    void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRender;
    }

    void OnRender(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastFrame).TotalMilliseconds;
        // About 60 frames a second is plenty for a small window, whatever the screen's rate.
        if (elapsed < 16.0 - FrameRate.RefreshMs * 0.5) return;
        _lastFrame = now;
        var settings = App.Settings.Settings;
        var lyrics = App.Lyrics;
        var reduce = App.Designs.Active.ReduceMotion;
        double beat = 0;
        try
        {
            if (App.SoundSenseOn && App.SoundSense is { } sense)
                beat = Math.Clamp(sense.Beat * Math.Clamp(settings.SoundSenseIntensity, 0, 1), 0, 1);
        }
        catch
        {
            beat = 0;
        }
        _stage.Beat = reduce ? 0 : beat;
        _stage.Frame(now, elapsed / 1000.0, lyrics.GetAdjustedPosition(), reduce);
    }

    void ShowMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _root };
        var open = new MenuItem { Header = Loc.T("TrayOpen") };
        open.Click += (_, __) => App.ShowPrimaryWindow();
        menu.Items.Add(open);
        var share = new MenuItem { Header = Loc.T("LineMenuShare") };
        share.Click += (_, __) => App.Primary?.ShareLine();
        menu.Items.Add(share);
        menu.Items.Add(new Separator());
        var looks = new MenuItem { Header = Loc.T("FloatingOverlayLook") };
        for (var i = 1; i <= OverlayDesigns.Count; i++)
        {
            var number = i;
            var item = new MenuItem { Header = Loc.T(OverlayDesigns.NameKey(i)), IsCheckable = true, IsChecked = number == _design };
            item.Click += (_, __) =>
            {
                App.Settings.Settings.FloatingOverlayDesign = number;
                App.Settings.ScheduleSave();
                ApplyDesign(number);
                App.MainWindowRef?.RefreshExtrasUi();
            };
            looks.Items.Add(item);
        }
        menu.Items.Add(looks);
        menu.Items.Add(new Separator());
        var hide = new MenuItem { Header = Loc.T("FloatingOverlayHide") };
        hide.Click += (_, __) => Toggle();
        menu.Items.Add(hide);
        menu.IsOpen = true;
    }

    void PlaceWindow()
    {
        var settings = App.Settings.Settings;
        var area = SystemParameters.WorkArea;
        var left = settings.FloatingOverlayLeft ?? area.Right - Width - 12;
        var top = settings.FloatingOverlayTop ?? area.Bottom - ActualHeight - 12;
        // If the screens changed and the saved position is off-screen, go back to the corner.
        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        if (left < virtualLeft - 40 || left > virtualLeft + SystemParameters.VirtualScreenWidth - 80 ||
            top < virtualTop - 40 || top > virtualTop + SystemParameters.VirtualScreenHeight - 40)
        {
            left = area.Right - Width - 12;
            top = area.Bottom - ActualHeight - 12;
        }
        Left = left;
        Top = top;
    }

    void SavePosition()
    {
        App.Settings.Settings.FloatingOverlayLeft = Left;
        App.Settings.Settings.FloatingOverlayTop = Top;
        App.Settings.ScheduleSave();
    }

    void MakeToolWindow()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLong(handle, GwlExStyle);
        // No taskbar button, no Alt+Tab entry and no focus taken from what the person is doing.
        SetWindowLong(handle, GwlExStyle, style | WsExToolWindow | WsExNoActivate);
    }

    const int GwlExStyle = -20;
    const int WsExToolWindow = 0x00000080;
    const int WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
