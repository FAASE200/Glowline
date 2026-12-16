using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Glowline.Models;

namespace Glowline.Controls;

/// <summary>One row of the Director's timeline: an element that has a loop.</summary>
/// <param name="KeyAt">The moment of the key being edited, when it is one of this row.</param>
public sealed record TimelineRow(string Key, LoopAnimation Loop, Color Hue, bool Selected, bool Visible, double? KeyAt);

/// <summary>What the timeline shows: the seconds of the loops, which all start at 0. The ruler and the rows share one.</summary>
public sealed class TimelineModel
{
    public IReadOnlyList<TimelineRow> Rows { get; set; } = Array.Empty<TimelineRow>();

    /// <summary>All there is to see: the longest loop and a bit of what comes after it.</summary>
    public double Length { get; private set; } = 5;
    /// <summary>Seconds in view.</summary>
    public double Span { get; private set; } = 5;
    public double From { get; private set; }
    double _zoom;

    const double ClosestSpan = 0.5;
    // Room for half a diamond at both ends.
    const double Edge = 9;

    /// <summary>0 shows every loop whole, 1 half a second.</summary>
    public double Zoom => _zoom;

    /// <param name="anchor">The second that stays where it is.</param>
    public void SetZoom(double zoom, double anchor)
    {
        var share = Span > 0 ? (anchor - From) / Span : 0.5;
        _zoom = Math.Clamp(zoom, 0, 1);
        Span = Length <= ClosestSpan ? Length : Length * Math.Pow(ClosestSpan / Length, _zoom);
        MoveTo(anchor - share * Span);
    }

    /// <summary>Takes the length of the loops there are now.</summary>
    public void Fit()
    {
        var length = Math.Max(1, Rows.Count == 0 ? 5 : Rows.Max(r => r.Loop.Seconds) * 1.25);
        if (Math.Abs(length - Length) < 1e-6) return;
        Length = length;
        SetZoom(_zoom, From);
    }

    public void MoveTo(double from) => From = Math.Clamp(from, 0, Math.Max(0, Length - Span));

    public double X(double seconds, double width) => Edge + (seconds - From) / Math.Max(0.001, Span) * Math.Max(1, width - 2 * Edge);
    public double Time(double x, double width) => From + (x - Edge) / Math.Max(1, width - 2 * Edge) * Span;
}

/// <summary>Shared drawing for the parts of the timeline.</summary>
public abstract class TimelinePart : FrameworkElement
{
    protected TimelineModel Model { get; }

    protected TimelinePart(TimelineModel model)
    {
        Model = model;
        ClipToBounds = true;
    }

    protected Brush Tone(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    protected static SolidColorBrush Tint(Color color, double alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    protected FormattedText Words(string text, double size, Brush brush, double maxWidth)
    {
        var family = TryFindResource("UiFontFamily") as FontFamily ?? new FontFamily("Segoe UI");
        return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(1, maxWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
    }

    protected static Geometry Shape(Point start, params Point[] rest)
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(start, true, true);
            g.PolyLineTo(rest, true, true);
        }
        shape.Freeze();
        return shape;
    }
}

/// <summary>The seconds of the loops. Press or drag anywhere on it to go to a moment.</summary>
public sealed class TimelineRuler : TimelinePart
{
    static readonly double[] Steps = { 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 20 };

    /// <summary>The second under the pointer.</summary>
    public event Action<double>? Scrubbed;

    public TimelineRuler(TimelineModel model) : base(model)
    {
        Cursor = Cursors.Hand;
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); Report(e); e.Handled = true; };
        MouseMove += (_, e) => { if (IsMouseCaptured) Report(e); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            e.Handled = true;
        };
    }

    void Report(MouseEventArgs e) => Scrubbed?.Invoke(Math.Clamp(Model.Time(e.GetPosition(this).X, ActualWidth), 0, Model.Length));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var muted = Tone("SettingsMuted");
        var pen = new Pen(Tone("SettingsLine"), 1);
        var step = Steps[^1];
        foreach (var candidate in Steps)
            if (candidate / Model.Span * ActualWidth >= 58) { step = candidate; break; }
        for (var i = (int)Math.Floor(Model.From / step); i * step <= Model.From + Model.Span + 1e-9; i++)
        {
            var x = Math.Round(Model.X(i * step, ActualWidth)) + 0.5;
            dc.DrawLine(pen, new Point(x, ActualHeight - 7), new Point(x, ActualHeight));
            var half = Math.Round(Model.X((i + 0.5) * step, ActualWidth)) + 0.5;
            dc.DrawLine(pen, new Point(half, ActualHeight - 4), new Point(half, ActualHeight));
            var words = Words((i * step).ToString("0.##", CultureInfo.CurrentCulture) + " s", 10, muted, 60);
            if (x - 3 + words.Width <= ActualWidth) dc.DrawText(words, new Point(Math.Max(0, x - 3), ActualHeight - 22));
        }
    }
}

/// <summary>One bar per loop with a diamond for each key: drag a diamond to move it, the end of the bar to change how long the loop is.</summary>
public sealed class TimelineLanes : TimelinePart
{
    public const double RowHeight = 32;

    /// <summary>A press on a bar: the row and the moment of its loop.</summary>
    public event Action<string, double>? MomentPressed;
    /// <summary>A double click on a bar asks for a key there.</summary>
    public event Action<string, double>? KeyAsked;
    public event Action<string, LoopKey>? KeyPressed;
    /// <summary>A diamond dragged to another moment; true when the drag is over.</summary>
    public event Action<string, LoopKey, double, bool>? KeyMoved;
    /// <summary>A new length in seconds; true when the drag is over.</summary>
    public event Action<string, double, bool>? LengthChanged;

    string? _row;
    LoopKey? _key;
    bool _end, _moved;
    double _pressedAt;

    public TimelineLanes(TimelineModel model) : base(model)
    {
        MouseLeftButtonDown += Down;
        MouseMove += Move;
        MouseLeftButtonUp += (_, e) =>
        {
            if (!IsMouseCaptured) return;
            if (_moved) Drag(e.GetPosition(this).X, true);
            ReleaseMouseCapture();
            e.Handled = true;
        };
        LostMouseCapture += (_, __) => (_row, _key, _end) = (null, null, false);
    }

    /// <summary>What is under a point: a key, the end of the loop, or only its bar.</summary>
    internal (TimelineRow? Row, LoopKey? Key, bool End) Find(Point at)
    {
        var index = (int)Math.Floor(at.Y / RowHeight);
        if (index < 0 || index >= Model.Rows.Count) return (null, null, false);
        var row = Model.Rows[index];
        var key = row.Loop.Keys.Select(k => (Key: k, Away: Math.Abs(Model.X(k.At * row.Loop.Seconds, ActualWidth) - at.X)))
            .Where(k => k.Away < 8).OrderBy(k => k.Away).FirstOrDefault().Key;
        var end = Model.X(row.Loop.Seconds, ActualWidth);
        // A key at the very end leaves the outer side of the bar to pull its length.
        if (key is not null && at.X <= end + 3) return (row, key, false);
        return (row, null, at.X > end - 6 && at.X < end + 12);
    }

    void Down(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(this);
        var (row, key, end) = Find(at);
        if (row is null) return;
        e.Handled = true;
        CaptureMouse();
        (_row, _key, _end, _moved, _pressedAt) = (row.Key, key, end, false, at.X);
        if (key is not null) KeyPressed?.Invoke(row.Key, key);
        else if (!end)
        {
            var moment = Math.Clamp(Model.Time(at.X, ActualWidth) / row.Loop.Seconds, 0, 1);
            if (e.ClickCount == 2) KeyAsked?.Invoke(row.Key, moment);
            else MomentPressed?.Invoke(row.Key, moment);
        }
    }

    void Move(object sender, MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (!IsMouseCaptured || _row is null)
        {
            var (row, key, end) = Find(at);
            Cursor = row is null ? Cursors.Arrow : end || key is not null ? Cursors.SizeWE : Cursors.Hand;
            return;
        }
        if (!_moved && Math.Abs(at.X - _pressedAt) < 3) return;
        _moved = true;
        Drag(at.X, false);
    }

    void Drag(double x, bool done)
    {
        if (_row is not { } name || Model.Rows.FirstOrDefault(r => r.Key == name) is not { } row) return;
        var seconds = Math.Max(0, Model.Time(x, ActualWidth));
        if (_end) LengthChanged?.Invoke(name, seconds, done);
        else if (_key is { } key) KeyMoved?.Invoke(name, key, seconds / row.Loop.Seconds, done);
        else MomentPressed?.Invoke(name, Math.Clamp(seconds / row.Loop.Seconds, 0, 1));
    }

    protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 0 : available.Width, Model.Rows.Count * RowHeight);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var ink = Tone("SettingsInk");
        for (var i = 0; i < Model.Rows.Count; i++)
        {
            var row = Model.Rows[i];
            var (top, middle) = (i * RowHeight + 5, i * RowHeight + RowHeight / 2);
            const double height = RowHeight - 10;
            if (!row.Visible) dc.PushOpacity(0.35);
            var seconds = row.Loop.Seconds;
            var (left, right) = (Model.X(0, ActualWidth), Model.X(seconds, ActualWidth));
            // What comes after: the same again, fading out.
            var length = right - left;
            for (var (n, x) = (1, right); n < 40 && x < ActualWidth && length > 3; n++, x += length)
                dc.DrawRoundedRectangle(Tint(row.Hue, 0.16 / n), null, new Rect(x + 1.5, top + 3, length - 1.5, height - 6), 4, 4);
            dc.DrawRoundedRectangle(Tint(row.Hue, row.Selected ? 0.42 : 0.26), row.Selected ? new Pen(Tint(row.Hue, 1), 1.25) : null,
                new Rect(left, top, Math.Max(4, right - left), height), 5, 5);
            dc.DrawRoundedRectangle(Tint(row.Hue, 1), null, new Rect(right - 3, top + 4, 3, height - 8), 1.5, 1.5);

            foreach (var key in row.Loop.Keys)
            {
                var x = Model.X(key.At * seconds, ActualWidth);
                if (x < -9 || x > ActualWidth + 9) continue;
                var chosen = row.KeyAt is { } at && Math.Abs(at - key.At) < 1e-6;
                var size = chosen ? 7.5 : 5.5;
                dc.DrawGeometry(chosen ? ink : Tint(row.Hue, 1), new Pen(chosen ? Tint(row.Hue, 1) : ink, chosen ? 2 : 1),
                    Shape(new Point(x, middle - size), new Point(x + size, middle), new Point(x, middle + size), new Point(x - size, middle)));
            }
            if (!row.Visible) dc.Pop();
        }
    }
}

/// <summary>Where every loop is now: a line on each bar, and the one of the selected element on the ruler. The only part drawn all the time.</summary>
public sealed class TimelineHeads : TimelinePart
{
    readonly bool _ruler;
    double[] _drawn = Array.Empty<double>();
    double[] _places = Array.Empty<double>();

    public TimelineHeads(TimelineModel model, bool ruler) : base(model)
    {
        _ruler = ruler;
        IsHitTestVisible = false;
    }

    /// <param name="time">The clock of the loops.</param>
    public void Show(double time)
    {
        var rows = Model.Rows;
        var count = _ruler ? Math.Min(1, rows.Count) : rows.Count;
        if (_places.Length != count)
        {
            (_places, _drawn) = (new double[count], new double[count]);
            Array.Fill(_drawn, double.NaN);
            InvalidateVisual();
        }
        var still = true;
        for (var i = 0; i < count; i++)
        {
            var row = _ruler ? rows.FirstOrDefault(r => r.Selected) ?? rows[0] : rows[i];
            _places[i] = Model.X(row.Loop.Phase(time) * row.Loop.Seconds, ActualWidth);
            still &= Math.Abs(_places[i] - _drawn[i]) < 0.2;
        }
        if (still) return;
        _places.CopyTo(_drawn, 0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var ink = Tone("SettingsInk");
        for (var i = 0; i < _places.Length; i++)
        {
            var x = _places[i];
            if (!(x >= -1 && x <= ActualWidth + 1)) continue;
            if (_ruler)
            {
                var tip = ActualHeight - 6;
                dc.DrawGeometry(ink, null, Shape(new Point(x - 5, tip - 12), new Point(x + 5, tip - 12), new Point(x + 5, tip - 5), new Point(x, tip), new Point(x - 5, tip - 5)));
                dc.DrawRectangle(ink, null, new Rect(x - 0.75, tip - 1, 1.5, 7));
            }
            else dc.DrawRoundedRectangle(ink, null, new Rect(x - 0.75, i * TimelineLanes.RowHeight + 2, 1.5, TimelineLanes.RowHeight - 4), 0.75, 0.75);
        }
    }
}
