using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Glowline.Models;

namespace Glowline.Controls;

/// <summary>One row of the Director's timeline.</summary>
/// <param name="Fixed">It is always on screen: the background, the lyrics.</param>
public sealed record TimelineRow(string Key, SongMoments Moments, Color Hue, bool Selected, bool Visible, bool Lyrics, bool Fixed);

/// <summary>What the timeline shows and which stretch of the song is in view. The ruler and the rows share one.</summary>
public sealed class TimelineModel
{
    public double Duration { get; set; } = 180;
    public IReadOnlyList<SongSection> Sections { get; set; } = Array.Empty<SongSection>();
    public IReadOnlyList<(double Start, double End, string Text)> Lines { get; set; } = Array.Empty<(double, double, string)>();
    public IReadOnlyList<TimelineRow> Rows { get; set; } = Array.Empty<TimelineRow>();
    public Func<SongMoments, string> PartName { get; set; } = _ => "";

    /// <summary>Seconds in view.</summary>
    public double Span { get; private set; } = 180;
    public double From { get; private set; }
    double _zoom;

    const double ClosestSpan = 8;

    /// <summary>0 shows the whole song, 1 a few seconds.</summary>
    public double Zoom => _zoom;

    /// <param name="anchor">The second that stays where it is.</param>
    public void SetZoom(double zoom, double anchor)
    {
        var share = Span > 0 ? (anchor - From) / Span : 0.5;
        _zoom = Math.Clamp(zoom, 0, 1);
        Span = Duration <= ClosestSpan ? Duration : Duration * Math.Pow(ClosestSpan / Duration, _zoom);
        MoveTo(anchor - share * Span);
    }

    public void SetDuration(double duration)
    {
        if (Math.Abs(duration - Duration) < 0.01) return;
        Duration = duration;
        SetZoom(_zoom, From);
    }

    public void MoveTo(double from) => From = Math.Clamp(from, 0, Math.Max(0, Duration - Span));

    public double X(double seconds, double width) => (seconds - From) / Math.Max(0.001, Span) * width;
    public double Time(double x, double width) => From + x / Math.Max(1, width) * Span;
}

/// <summary>Shared drawing for the two halves of the timeline.</summary>
public abstract class TimelinePart : FrameworkElement
{
    protected TimelineModel Model { get; }

    protected TimelinePart(TimelineModel model)
    {
        Model = model;
        SnapsToDevicePixels = true;
        ClipToBounds = true;
    }

    protected Brush Tone(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    protected static SolidColorBrush Tint(Color color, double alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    protected FormattedText Words(string text, double size, Brush brush, double maxWidth, FontWeight? weight = null)
    {
        var family = TryFindResource("UiFontFamily") as FontFamily ?? new FontFamily("Segoe UI");
        return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal), size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
    }

    /// <summary>A part of the song as a rectangle of this element; null when it is out of view.</summary>
    protected Rect? Span(double start, double end, double top, double height)
    {
        var left = Math.Max(-20, Model.X(start, ActualWidth));
        var right = Math.Min(ActualWidth + 20, Model.X(end, ActualWidth));
        return right <= 0 || left >= ActualWidth || right - left < 1 ? null : new Rect(left, top, Math.Max(1, right - left), height);
    }

    public static Color PartColor(SongMoments part) => part switch
    {
        SongMoments.Intro => Color.FromRgb(0x3D, 0xB8, 0xA5),
        SongMoments.Verses => Color.FromRgb(0x5B, 0x7C, 0xFF),
        SongMoments.Breaks => Color.FromRgb(0xE0, 0x9B, 0x3D),
        _ => Color.FromRgb(0xC7, 0x6B, 0xD9),
    };
}

/// <summary>The seconds and the parts of the song. Press or drag anywhere on it to move the song.</summary>
public sealed class TimelineRuler : TimelinePart
{
    static readonly double[] Steps = { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600 };

    /// <summary>The second under the pointer, and whether the drag is over.</summary>
    public event Action<double, bool>? Scrubbed;

    public TimelineRuler(TimelineModel model) : base(model)
    {
        Cursor = Cursors.Hand;
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); Report(e, false); e.Handled = true; };
        MouseMove += (_, e) => { if (IsMouseCaptured) Report(e, false); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (!IsMouseCaptured) return;
            Report(e, true);
            ReleaseMouseCapture();
            e.Handled = true;
        };
    }

    void Report(MouseEventArgs e, bool done) =>
        Scrubbed?.Invoke(Math.Clamp(Model.Time(e.GetPosition(this).X, ActualWidth), 0, Model.Duration), done);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var muted = Tone("SettingsMuted");
        var pen = new Pen(Tone("SettingsLine"), 1);
        var step = Steps[^1];
        foreach (var candidate in Steps)
            if (candidate / Model.Span * ActualWidth >= 62) { step = candidate; break; }
        for (var t = Math.Floor(Model.From / step) * step; t <= Model.From + Model.Span; t += step)
        {
            var x = Math.Round(Model.X(t, ActualWidth)) + 0.5;
            dc.DrawLine(pen, new Point(x, 12), new Point(x, 18));
            var total = (int)Math.Round(t);
            var words = Words($"{total / 60}:{total % 60:00}", 10, muted, 60);
            if (x + 4 + words.Width <= ActualWidth) dc.DrawText(words, new Point(x + 4, 1));
        }

        foreach (var part in Model.Sections)
        {
            if (Span(part.Start, part.End, 21, 18) is not { } rect) continue;
            rect = new Rect(rect.X + 0.5, rect.Y, Math.Max(1, rect.Width - 1.5), rect.Height);
            var hue = PartColor(part.Kind);
            dc.DrawRoundedRectangle(Tint(hue, 0.26), null, rect, 4, 4);
            var left = Math.Max(rect.Left, 0);
            if (rect.Right - left > 34)
                dc.DrawText(Words(Model.PartName(part.Kind), 10.5, Tone("SettingsInk"), rect.Right - left - 12, FontWeights.SemiBold), new Point(left + 7, rect.Top + 2));
        }
    }
}

/// <summary>One bar per element: solid in the parts of the song where it is shown, an outline where it is not.</summary>
public sealed class TimelineLanes : TimelinePart
{
    public const double RowHeight = 30;

    public event Action<string>? RowPressed;
    /// <summary>A double click on an element's part.</summary>
    public event Action<string, SongMoments>? PartToggled;
    /// <summary>A double click on a line of the lyrics.</summary>
    public event Action<double>? LinePicked;

    public TimelineLanes(TimelineModel model) : base(model)
    {
        Cursor = Cursors.Hand;
        MouseLeftButtonDown += (_, e) =>
        {
            var at = e.GetPosition(this);
            var index = (int)(at.Y / RowHeight);
            if (index < 0 || index >= Model.Rows.Count) return;
            e.Handled = true;
            var row = Model.Rows[index];
            if (e.ClickCount < 2)
            {
                RowPressed?.Invoke(row.Key);
                return;
            }
            var time = Model.Time(at.X, ActualWidth);
            if (row.Lyrics)
            {
                foreach (var line in Model.Lines)
                    if (time >= line.Start && time < line.End) { LinePicked?.Invoke(line.Start); return; }
                return;
            }
            if (row.Fixed) return;
            var part = SongSections.IndexAt(Model.Sections, time);
            if (part >= 0) PartToggled?.Invoke(row.Key, Model.Sections[part].Kind);
        };
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 0 : available.Width, Model.Rows.Count * RowHeight);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var ink = Tone("SettingsInk");
        var track = Tone("SettingsGlassFill");
        for (var i = 0; i < Model.Rows.Count; i++)
        {
            var row = Model.Rows[i];
            var top = i * RowHeight + 3;
            const double height = RowHeight - 6;
            if (!row.Visible) dc.PushOpacity(0.35);
            if (row.Lyrics && Model.Lines.Count > 0)
            {
                dc.DrawRoundedRectangle(track, null, new Rect(0, top, ActualWidth, height), 5, 5);
                foreach (var (start, end, text) in Model.Lines)
                {
                    if (Span(start, end, top, height) is not { } rect) continue;
                    rect = new Rect(rect.X, rect.Y, Math.Max(1, rect.Width - 1.5), rect.Height);
                    dc.DrawRoundedRectangle(Tint(row.Hue, row.Selected ? 0.55 : 0.34), null, rect, 4, 4);
                    var left = Math.Max(rect.Left, 0);
                    if (rect.Right - left > 26) dc.DrawText(Words(text, 10.5, ink, rect.Right - left - 10), new Point(left + 5, top + 5));
                }
            }
            else if (row.Fixed || Model.Sections.Count == 0 || row.Moments == SongMoments.All)
            {
                if (Span(0, Model.Duration, top, height) is { } rect) Bar(dc, rect, row);
            }
            else
            {
                // Neighbouring parts that match read as one bar.
                var sections = Model.Sections;
                for (var s = 0; s < sections.Count;)
                {
                    var on = (sections[s].Kind & row.Moments) != 0;
                    var last = s;
                    while (last + 1 < sections.Count && ((sections[last + 1].Kind & row.Moments) != 0) == on) last++;
                    if (Span(sections[s].Start, sections[last].End, top, height) is { } rect)
                    {
                        if (on) Bar(dc, rect, row);
                        else
                        {
                            var pen = new Pen(Tint(row.Hue, 0.4), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
                            if (rect.Width > 4) dc.DrawRoundedRectangle(null, pen, new Rect(rect.X + 1.5, rect.Y + 0.5, rect.Width - 3, rect.Height - 1), 5, 5);
                        }
                    }
                    s = last + 1;
                }
            }
            if (!row.Visible) dc.Pop();
        }
    }

    void Bar(DrawingContext dc, Rect rect, TimelineRow row)
    {
        rect = new Rect(rect.X, rect.Y, Math.Max(2, rect.Width - 1.5), rect.Height);
        var pen = row.Selected ? new Pen(Tint(row.Hue, 1), 1.5) : null;
        dc.DrawRoundedRectangle(Tint(row.Hue, row.Selected ? 0.55 : 0.32), pen, pen is null ? rect : Rect.Inflate(rect, -0.75, -0.75), 5, 5);
        if (rect.Left > -6 && rect.Width > 8)
            dc.DrawRoundedRectangle(Tint(row.Hue, 1), null, new Rect(rect.Left + 3, rect.Top + 6, 2.5, rect.Height - 12), 1.25, 1.25);
    }
}
