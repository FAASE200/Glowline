using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

/// <summary>
/// Share lyrics the way Apple Music does: pick the lines (next to each other, up to
/// 150 characters), see the image as it will look, then copy, save or share it.
/// </summary>
public sealed class ShareSheetWindow : Window
{
    static ShareSheetWindow? _current;

    /// <summary>The open sheet, if any.</summary>
    public static ShareSheetWindow? Current => _current;

    readonly List<LrcLine> _lines;
    readonly TrackInfo _track;
    readonly BitmapSource? _cover;
    readonly Color _accent;
    readonly ThemePalette _palette;
    readonly FontFamily _font;
    readonly List<Border> _rows = new();
    readonly List<Border> _styleChips = new();
    readonly List<Border> _formatChips = new();
    readonly DispatcherTimer _previewTimer;
    readonly TextBlock _heading;
    readonly TextBlock _counter;
    readonly TextBlock _status;
    readonly Image _preview;
    readonly ScrollViewer _scroll;
    int _start = -1;
    int _end = -1;
    BitmapSource? _image;
    string? _sharePath;
    bool _shareHooked;

    ShareSheetWindow(List<LrcLine> lines, int initial, TrackInfo track, byte[]? art, Color accent)
    {
        _lines = lines;
        _track = track;
        _cover = ShareCardService.DecodeCover(art);
        _accent = accent;
        _palette = ThemePalette.Standard(ThemePaletteService.Current);
        _font = Application.Current.TryFindResource("UiFontFamily") as FontFamily ?? new FontFamily("Segoe UI");
        if (initial >= 0 && initial < lines.Count) _start = _end = initial;

        Title = Loc.T("ShareSheetTitle");
        Width = 940;
        Height = 720;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontFamily = _font;
        UseLayoutRounding = true;

        var sheet = new Border
        {
            Margin = new Thickness(24),
            CornerRadius = new CornerRadius(18),
            Background = Brush(_palette.Paper),
            BorderBrush = Brush(_palette.Line),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 6, Direction = 270, Opacity = 0.35 },
        };
        Content = sheet;
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sheet.Child = layout;

        // Header: the cover, how many lines and characters, and the close button.
        var header = new DockPanel { Margin = new Thickness(24, 20, 20, 16), Background = Brushes.Transparent };
        header.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) DragMove(); };
        var close = IconButton("", Loc.T("ShareSheetClose"), Close);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        if (_cover is not null)
        {
            var thumb = new Border
            {
                Width = 52,
                Height = 52,
                CornerRadius = new CornerRadius(8),
                Background = new ImageBrush(_cover) { Stretch = Stretch.UniformToFill },
                Margin = new Thickness(0, 0, 14, 0),
            };
            DockPanel.SetDock(thumb, Dock.Left);
            header.Children.Add(thumb);
        }
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _heading = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brush(_palette.Ink) };
        _counter = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), Foreground = Brush(_palette.Muted) };
        titles.Children.Add(_heading);
        titles.Children.Add(_counter);
        header.Children.Add(titles);
        layout.Children.Add(header);

        // Body: the lines on the left, the image on the right.
        var body = new Grid { Margin = new Thickness(24, 0, 24, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        var list = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        for (var i = 0; i < _lines.Count; i++) list.Children.Add(LineRow(i));
        _scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        };
        body.Children.Add(_scroll);

        var side = new StackPanel { Width = 280, Margin = new Thickness(20, 0, 0, 0) };
        Grid.SetColumn(side, 1);
        body.Children.Add(side);
        _preview = new Image { Height = 320, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(_preview, BitmapScalingMode.HighQuality);
        side.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Brush(_palette.Canvas),
            Padding = new Thickness(12),
            Child = _preview,
        });
        side.Children.Add(Label(Loc.T("ShareSheetStyle")));
        side.Children.Add(ChipRow(_styleChips, new[]
        {
            (Loc.T("ShareStyleCover"), Loc.T("ShareStyleCover")),
            (Loc.T("ShareSheetColors"), Loc.T("ShareStyleGradient")),
            (Loc.T("ShareStyleLight"), Loc.T("ShareStyleLight")),
        }, ChangeStyle));
        side.Children.Add(Label(Loc.T("ShareSheetFormat")));
        side.Children.Add(ChipRow(_formatChips, new[]
        {
            ("9:16", Loc.T("ShareFormatStory")),
            ("4:5", Loc.T("ShareFormatPortrait")),
            ("1:1", Loc.T("ShareFormatSquare")),
        }, ChangeFormat));

        // Footer: what happened last, and the actions.
        var footer = new DockPanel { Margin = new Thickness(24, 16, 24, 20) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        actions.Children.Add(ActionButton("", Loc.T("ShareSheetCopy"), false, CopyImage));
        actions.Children.Add(ActionButton("", Loc.T("ShareSheetSave"), false, SaveImage));
        actions.Children.Add(ActionButton("", Loc.T("ShareSheetShare"), true, ShareImage));
        footer.Children.Add(actions);
        _status = new TextBlock
        {
            FontSize = 12.5,
            Foreground = Brush(_palette.Muted),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 16, 0),
        };
        footer.Children.Add(_status);
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);

        _previewTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _previewTimer.Tick += (_, __) =>
        {
            _previewTimer.Stop();
            RenderPreview();
        };

        KeyDown += OnKey;
        Loaded += (_, __) =>
        {
            Refresh();
            RenderPreview();
            if (_start >= 0) _rows[_start].BringIntoView();
        };
        Closed += (_, __) =>
        {
            if (ReferenceEquals(_current, this)) _current = null;
            _previewTimer.Stop();
        };
    }

    /// <summary>Opens the sheet over <paramref name="owner"/> with the line at <paramref name="index"/> picked.</summary>
    public static void Open(Window? owner, IReadOnlyList<LrcLine> lines, int index, TrackInfo track, byte[]? art, Color accent)
    {
        var shown = new List<LrcLine>();
        var initial = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            if (ShareCardService.TextOf(lines[i]).Length == 0) continue;
            if (i == index) initial = shown.Count;
            shown.Add(lines[i]);
        }
        if (shown.Count == 0) return;
        if (initial < 0 && index >= 0)
        {
            // An empty line (a pause) was picked: start with the next line that has words.
            initial = Enumerable.Range(0, shown.Count).FirstOrDefault(i => shown[i].Time >= lines[Math.Min(index, lines.Count - 1)].Time);
        }

        _current?.Close();
        var sheet = new ShareSheetWindow(shown, initial, track, art, accent);
        if (owner is { IsVisible: true } && owner.WindowState != WindowState.Minimized)
        {
            sheet.Owner = owner;
            sheet.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            sheet.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            sheet.Topmost = true;
        }
        _current = sheet;
        sheet.Show();
        sheet.Activate();
    }

    // ------------------------------------------------------------------
    // Picking lines
    // ------------------------------------------------------------------

    int SelectedCharacters(int start, int end)
    {
        if (start < 0) return 0;
        var total = 0;
        for (var i = start; i <= end; i++) total += ShareCardService.TextOf(_lines[i]).Length;
        return total;
    }

    /// <summary>
    /// The picked lines stay together: a line next to them joins, an end line leaves,
    /// and any other line starts a new pick. A pick never goes past the character limit.
    /// </summary>
    internal static (int Start, int End, bool Refused) Toggle(int start, int end, int index, Func<int, int, int> characters)
    {
        if (start < 0) return (index, index, false);
        if (index == start - 1 || index == end + 1)
        {
            var (s, e) = (Math.Min(start, index), Math.Max(end, index));
            return characters(s, e) > ShareCardService.MaxCharacters ? (start, end, true) : (s, e, false);
        }
        if (start == end && index == start) return (-1, -1, false);
        if (index == start) return (start + 1, end, false);
        if (index == end) return (start, end - 1, false);
        return (index, index, false);
    }

    void Pick(int index)
    {
        var (start, end, refused) = Toggle(_start, _end, index, SelectedCharacters);
        if (refused)
        {
            _status.Text = Loc.F("ShareSheetLimit", ShareCardService.MaxCharacters);
            _counter.Foreground = Brush(Color.FromRgb(0xFF, 0x45, 0x3A));
            return;
        }
        _start = start;
        _end = end;
        _status.Text = "";
        Refresh();
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    void Refresh()
    {
        var count = _start < 0 ? 0 : _end - _start + 1;
        _heading.Text = count switch
        {
            0 => Loc.T("ShareSheetPick"),
            1 => Loc.T("ShareSheetOneLine"),
            _ => Loc.F("ShareSheetLines", count),
        };
        _counter.Text = Loc.F("ShareSheetCharacters", SelectedCharacters(_start, _end), ShareCardService.MaxCharacters);
        _counter.Foreground = Brush(_palette.Muted);
        var fill = Brush(SelectionColor());
        for (var i = 0; i < _rows.Count; i++)
        {
            var selected = _start >= 0 && i >= _start && i <= _end;
            var row = _rows[i];
            row.Background = selected ? fill : Brushes.Transparent;
            ((TextBlock)row.Child).Foreground = selected ? Brushes.White : Brush(_palette.Muted);
            row.Tag = selected;
        }
        var settings = App.Settings.Settings;
        for (var i = 0; i < _styleChips.Count; i++) PaintChip(_styleChips[i], i == Math.Clamp(settings.ShareStyle, 0, 2));
        var format = FormatIndex(settings.ShareFormat);
        for (var i = 0; i < _formatChips.Count; i++) PaintChip(_formatChips[i], i == format);
    }

    /// <summary>The cover's color, dark enough for white text, like Apple Music's picked lines.</summary>
    Color SelectionColor()
    {
        var c = _accent;
        var luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        if (c == Colors.White || luminance > 0.55) c = Color.FromRgb((byte)(c.R * 0.45), (byte)(c.G * 0.45), (byte)(c.B * 0.45));
        else if (luminance > 0.38) c = Color.FromRgb((byte)(c.R * 0.7), (byte)(c.G * 0.7), (byte)(c.B * 0.7));
        return c;
    }

    // The chips list the shapes story first; the setting keeps its older order (portrait, story, square).
    static readonly int[] FormatOrder = { 1, 0, 2 };

    static int FormatIndex(int setting) => Array.IndexOf(FormatOrder, Math.Clamp(setting, 0, 2));

    void ChangeStyle(int index)
    {
        App.Settings.Settings.ShareStyle = index;
        App.Settings.ScheduleSave();
        App.MainWindowRef?.RefreshExtrasUi();
        Refresh();
        RenderPreview();
    }

    void ChangeFormat(int index)
    {
        App.Settings.Settings.ShareFormat = FormatOrder[index];
        App.Settings.ScheduleSave();
        App.MainWindowRef?.RefreshExtrasUi();
        Refresh();
        RenderPreview();
    }

    // ------------------------------------------------------------------
    // The image
    // ------------------------------------------------------------------

    IReadOnlyList<LrcLine> Selection() =>
        _start < 0 ? Array.Empty<LrcLine>() : _lines.GetRange(_start, _end - _start + 1);

    /// <summary>
    /// The preview is drawn small, so picking a line stays instant; the full-size image is
    /// only made when it is copied, saved or shared.
    /// </summary>
    void RenderPreview()
    {
        _image = null;
        try
        {
            _preview.Source = _start < 0 ? null : RenderImage(PreviewScale());
        }
        catch (Exception ex)
        {
            Log.Write("share preview: " + ex.Message);
            _preview.Source = null;
        }
    }

    BitmapSource RenderImage(double scale)
    {
        var settings = App.Settings.Settings;
        var format = (ShareCardService.CardFormat)Math.Clamp(settings.ShareFormat, 0, 2);
        return ShareCardService.Render(Selection(), _track, _cover, _accent,
            (ShareCardService.CardStyle)Math.Clamp(settings.ShareStyle, 0, 2), format, scale);
    }

    /// <summary>Just enough pixels for the preview box on this screen.</summary>
    double PreviewScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        var (_, height) = ShareCardService.SizeOf((ShareCardService.CardFormat)Math.Clamp(App.Settings.Settings.ShareFormat, 0, 2));
        return Math.Min(1, _preview.Height * dpi / height);
    }

    BitmapSource? ReadyImage()
    {
        if (_start < 0)
        {
            _status.Text = Loc.T("ShareSheetPick");
            return null;
        }
        if (_previewTimer.IsEnabled)
        {
            _previewTimer.Stop();
            RenderPreview();
        }
        if (_image is null)
        {
            try
            {
                _image = RenderImage(1);
            }
            catch (Exception ex)
            {
                Log.Write("share image: " + ex.Message);
            }
        }
        if (_image is null) _status.Text = Loc.T("ShareFailed");
        return _image;
    }

    void CopyImage()
    {
        if (ReadyImage() is not { } image) return;
        _status.Text = ShareCardService.Copy(image) ? Loc.T("ShareSheetCopied") : Loc.T("ShareFailed");
    }

    string? SaveToPictures()
    {
        if (ReadyImage() is not { } image) return null;
        try
        {
            return ShareCardService.Save(image, _track);
        }
        catch (Exception ex)
        {
            Log.Write("share save: " + ex.Message);
            _status.Text = Loc.T("ShareFailed");
            return null;
        }
    }

    void SaveImage()
    {
        if (SaveToPictures() is not { } path) return;
        _status.Text = Loc.F("ShareSheetSaved", path);
    }

    /// <summary>Hands the saved image to the Windows share window (Nearby Share, mail, WhatsApp and other apps).</summary>
    void ShareImage()
    {
        if (SaveToPictures() is not { } path) return;
        _sharePath = path;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!_shareHooked)
            {
                var manager = Windows.ApplicationModel.DataTransfer.DataTransferManagerInterop.GetForWindow(hwnd);
                manager.DataRequested += OnShareRequested;
                _shareHooked = true;
            }
            Windows.ApplicationModel.DataTransfer.DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
            _status.Text = Loc.F("ShareSheetSaved", path);
        }
        catch (Exception ex)
        {
            // No share window on this system: show the file instead.
            Log.Write("share window: " + ex.Message);
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
            }
            catch
            {
            }
            _status.Text = Loc.F("ShareSheetSaved", path);
        }
    }

    async void OnShareRequested(Windows.ApplicationModel.DataTransfer.DataTransferManager sender,
        Windows.ApplicationModel.DataTransfer.DataRequestedEventArgs args)
    {
        var deferral = args.Request.GetDeferral();
        try
        {
            if (_sharePath is null) return;
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(_sharePath);
            var data = args.Request.Data;
            data.Properties.Title = $"{_track.Title} — {_track.Artist}";
            data.SetStorageItems(new Windows.Storage.IStorageItem[] { file });
            data.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(file));
        }
        catch (Exception ex)
        {
            Log.Write("share request: " + ex.Message);
            args.Request.FailWithDisplayText(Loc.T("ShareFailed"));
        }
        finally
        {
            deferral.Complete();
        }
    }

    public void DebugPick(int index) => Pick(index);

    public void DebugSaveImage(string path)
    {
        if (ReadyImage() is not { } image) return;
        using var stream = System.IO.File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopyImage();
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SaveImage();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------
    // Parts
    // ------------------------------------------------------------------

    static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    Border LineRow(int index)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 11, 16, 12),
            Margin = new Thickness(0, 0, 0, 4),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = new TextBlock
            {
                Text = ShareCardService.TextOf(_lines[index]),
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            },
        };
        row.MouseEnter += (_, __) => { if (row.Tag is not true) row.Background = Brush(_palette.GlassFill); };
        row.MouseLeave += (_, __) => { if (row.Tag is not true) row.Background = Brushes.Transparent; };
        row.MouseLeftButtonUp += (_, __) => Pick(index);
        _rows.Add(row);
        return row;
    }

    TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = Brush(_palette.Muted),
        Margin = new Thickness(2, 16, 0, 6),
    };

    UIElement ChipRow(List<Border> chips, (string Text, string Tip)[] choices, Action<int> pick)
    {
        var bar = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = Brush(_palette.GlassFill),
            Padding = new Thickness(2),
        };
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        bar.Child = grid;
        for (var i = 0; i < choices.Length; i++)
        {
            var index = i;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 6, 6, 7),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = choices[i].Text,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            chip.ToolTip = choices[i].Tip;
            chip.MouseLeftButtonUp += (_, __) => pick(index);
            chips.Add(chip);
            grid.Children.Add(chip);
        }
        return bar;
    }

    void PaintChip(Border chip, bool on)
    {
        chip.Background = on ? Brush(_palette.SegmentActive ?? _palette.Thumb) : Brushes.Transparent;
        chip.Effect = on ? Application.Current.TryFindResource("UiGlow") as Effect : null;
        ((TextBlock)chip.Child).Foreground = Brush(on ? _palette.Ink : _palette.Muted);
    }

    Button ActionButton(string glyph, string text, bool primary, Action click)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock { Text = text, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var button = new Button
        {
            Content = content,
            Margin = new Thickness(8, 0, 0, 0),
            Template = PillTemplate(),
            Background = Brush(primary ? _palette.Accent : _palette.GlassFill),
            Foreground = Brush(primary ? Colors.White : _palette.Ink),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(16, 9, 16, 10),
            Cursor = Cursors.Hand,
        };
        button.Click += (_, __) => click();
        return button;
    }

    Button IconButton(string glyph, string tip, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Width = 34,
            Height = 34,
            Template = PillTemplate(17),
            Background = Brush(_palette.GlassFill),
            Foreground = Brush(_palette.Ink),
            ToolTip = tip,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, __) => click();
        return button;
    }

    /// <summary>A rounded button that dims a little under the mouse and when pressed.</summary>
    static ControlTemplate PillTemplate(double radius = 10)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(OpacityProperty, 0.88, "Bd"));
        var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(OpacityProperty, 0.72, "Bd"));
        template.Triggers.Add(hover);
        template.Triggers.Add(pressed);
        return template;
    }
}
