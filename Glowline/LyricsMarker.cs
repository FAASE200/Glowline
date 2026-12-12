using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

/// <summary>
/// A highlighter mark (or an underline) that grows behind the words already sung on the current line, like a
/// marker pen on a page. It is drawn as the line's own background brush, so it follows the line's position, scale,
/// opacity and effects with no extra element. The shape is only rebuilt when a word starts or while the newest word
/// is being swept (a few steps per word); on any other frame <see cref="Update"/> does nothing.
/// </summary>
public sealed class LyricsMarker
{
    /// <summary>How many steps the sweep over one word takes.</summary>
    const int SweepSteps = 12;

    /// <summary>The sweep over a word never takes longer than this, so slow words are still marked briskly.</summary>
    const double MaxSweepSeconds = 0.28;

    readonly TextBlock _block;
    readonly IReadOnlyList<LrcWord> _words;
    readonly List<(TextPointer Start, TextPointer End)> _ranges;
    readonly LyricsHighlightStyle _style;
    readonly Brush _fill;
    readonly double _padding;
    readonly double _roundness;
    readonly bool _wholeLine;

    readonly List<List<Rect>?> _wordRects = new();
    double _measuredWidth = -1;
    double _measuredSize = -1;
    int _shownWord = int.MinValue;
    int _shownStep = -1;

    /// <param name="ranges">The text of every word, in order; for a line without word timing, one range for the whole line.</param>
    /// <param name="padding">Room around the words, as a share of the font size.</param>
    /// <param name="roundness">0 for square corners, 1 for a pill.</param>
    public LyricsMarker(TextBlock block, IReadOnlyList<LrcWord> words, List<(TextPointer Start, TextPointer End)> ranges,
        LyricsHighlightStyle style, Color color, double padding, double roundness)
    {
        _block = block;
        _words = words;
        _ranges = ranges;
        _style = style;
        var fill = new SolidColorBrush(color);
        fill.Freeze();
        _fill = fill;
        _padding = padding;
        _roundness = roundness;
        _wholeLine = words.Count == 0;
        for (var i = 0; i < ranges.Count; i++) _wordRects.Add(null);
    }

    /// <summary>The room the marker needs on each side of the text, so its rounded ends are not cut by the line's edge.</summary>
    public static double SideRoom(double fontSize, double padding) => Math.Round(fontSize * padding * 1.2);

    public void Update(double position)
    {
        if (_ranges.Count == 0) return;
        var (word, step) = Progress(position);
        var width = _block.ActualWidth;
        var size = _block.FontSize;
        if (Math.Abs(width - _measuredWidth) > 0.5 || Math.Abs(size - _measuredSize) > 0.01)
        {
            // The line was laid out again (new width or text size): every word must be measured again.
            _measuredWidth = width;
            _measuredSize = size;
            for (var i = 0; i < _wordRects.Count; i++) _wordRects[i] = null;
            _shownWord = int.MinValue;
        }
        if (word == _shownWord && step == _shownStep) return;
        _shownWord = word;
        _shownStep = step;
        Draw(word, step / (double)SweepSteps);
    }

    /// <summary>Removes the mark from the line (when the line stops being the current one).</summary>
    public void Clear()
    {
        _block.Background = Brushes.Transparent;
        _shownWord = int.MinValue;
    }

    (int Word, int Step) Progress(double position)
    {
        if (_wholeLine) return (0, SweepSteps);
        var word = -1;
        for (var i = 0; i < _words.Count && i < _ranges.Count; i++)
        {
            if (_words[i].Time <= position) word = i;
            else break;
        }
        if (word < 0) return (-1, 0);
        var start = _words[word].Time;
        var next = word + 1 < _words.Count ? _words[word + 1].Time : start + MaxSweepSeconds;
        var span = Math.Clamp(next - start, 0.05, MaxSweepSeconds);
        var progress = Math.Clamp((position - start) / span, 0, 1);
        return (word, (int)Math.Ceiling(progress * SweepSteps));
    }

    void Draw(int lastWord, double lastProgress)
    {
        var width = _block.ActualWidth;
        var height = _block.ActualHeight;
        if (lastWord < 0 || width < 1 || height < 1)
        {
            _block.Background = Brushes.Transparent;
            return;
        }

        // One rectangle per visual line: the words marked so far on it, from the first one's start to the last one's end.
        var rows = new List<Rect>();
        for (var i = 0; i <= lastWord && i < _ranges.Count; i++)
        {
            var rects = _wordRects[i] ??= Measure(_ranges[i].Start, _ranges[i].End);
            for (var r = 0; r < rects.Count; r++)
            {
                var rect = rects[r];
                if (i == lastWord && lastProgress < 1)
                {
                    // The newest word is swept from its start to its end.
                    var total = 0.0;
                    foreach (var piece in rects) total += piece.Width;
                    var before = 0.0;
                    for (var k = 0; k < r; k++) before += rects[k].Width;
                    var shown = Math.Clamp(total * lastProgress - before, 0, rect.Width);
                    if (shown <= 0) continue;
                    rect = new Rect(rect.X, rect.Y, shown, rect.Height);
                }
                Merge(rows, rect);
            }
        }
        if (rows.Count == 0)
        {
            _block.Background = Brushes.Transparent;
            return;
        }

        var pad = _block.FontSize * _padding;
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var row in rows)
        {
            Rect shape;
            if (_style == LyricsHighlightStyle.Underline)
            {
                var thickness = Math.Max(2, _block.FontSize * 0.09);
                shape = new Rect(row.X - pad * 0.3, row.Bottom - thickness * 1.2, row.Width + pad * 0.6, thickness);
            }
            else
            {
                var vertical = pad * 0.35;
                shape = new Rect(row.X - pad, row.Y - vertical, row.Width + 2 * pad, row.Height + 2 * vertical);
            }
            var radius = Math.Min(shape.Height, shape.Width) / 2 * Math.Clamp(_roundness, 0, 1);
            group.Children.Add(new RectangleGeometry(shape, radius, radius));
        }
        group.Freeze();

        var drawing = new GeometryDrawing(_fill, null, group);
        var brush = new DrawingBrush(drawing)
        {
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            // The drawing is in the line's own coordinates: map its whole area one to one.
            Viewbox = new Rect(0, 0, width, height),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, width, height),
            ViewportUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        _block.Background = brush;
    }

    /// <summary>Adds a rectangle to the row it sits on (same top), or starts a new row.</summary>
    static void Merge(List<Rect> rows, Rect rect)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (Math.Abs(row.Y - rect.Y) > row.Height * 0.4) continue;
            rows[i] = Rect.Union(row, rect);
            return;
        }
        rows.Add(rect);
    }

    /// <summary>The area the text between two positions covers, one rectangle per visual line it is laid out on.</summary>
    static List<Rect> Measure(TextPointer start, TextPointer end)
    {
        var result = new List<Rect>();
        var first = start.GetInsertionPosition(LogicalDirection.Forward);
        var pointer = first;
        Rect? row = null;
        var guard = 0;
        while (pointer is not null && pointer.CompareTo(end) < 0 && guard++ < 4000)
        {
            var next = pointer.GetNextInsertionPosition(LogicalDirection.Forward);
            if (next is null || next.CompareTo(end) > 0) next = end;
            var a = pointer.GetCharacterRect(LogicalDirection.Forward);
            var b = next.GetCharacterRect(LogicalDirection.Backward);
            if (!a.IsEmpty && !b.IsEmpty)
            {
                // A character whose end sits on another line (a wrap) only counts on the line it starts on.
                var right = Math.Abs(b.Top - a.Top) < a.Height * 0.4 ? b.Left : a.Left;
                var glyph = new Rect(Math.Min(a.Left, right), a.Top, Math.Abs(right - a.Left), a.Height);
                if (row is { } current && Math.Abs(current.Y - glyph.Y) < current.Height * 0.4)
                {
                    row = Rect.Union(current, glyph);
                }
                else
                {
                    if (row is { } done && done.Width > 0.5) result.Add(done);
                    row = glyph;
                }
            }
            if (ReferenceEquals(next, end) || next.CompareTo(end) >= 0) break;
            pointer = next;
        }
        if (row is { } last && last.Width > 0.5) result.Add(last);
        return result;
    }
}
