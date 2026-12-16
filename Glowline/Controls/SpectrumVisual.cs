using System;
using System.Windows;
using System.Windows.Media;
using Glowline.Models;

namespace Glowline.Controls;

/// <summary>
/// Draws the music as a row of bars, a mirrored row, a ring, a wave or columns of
/// dots. It only draws: <see cref="Feed"/> hands it the analyzer's bands and it
/// keeps its own smoothed levels, so it looks fluid at any frame rate.
/// </summary>
public sealed class SpectrumVisual : FrameworkElement
{
    float[] _levels = new float[48];
    Pen?[] _pens = new Pen?[48];
    SpectrumStyle _style = SpectrumStyle.Bars;
    Color _color1 = Colors.White;
    Color _color2 = Colors.White;
    double _barRatio = 0.7;
    double _roundness = 0.5;
    double _sensitivity = 1;
    double _smoothing = 0.5;
    double _scale = 1;
    bool _brushesDirty = true;
    Pen?[] _ringPens = new Pen?[48];
    double _ringThickness;
    Pen? _wavePen;
    double _waveThickness;
    Brush _fill = Brushes.White;
    Brush[] _barFills = Array.Empty<Brush>();

    public void Configure(SpectrumStyle style, int bands, Color color1, Color color2, double barRatio,
        double roundness, double sensitivity, double smoothing, double scale)
    {
        bands = Math.Clamp(bands, SceneLimits.MinBands, SceneLimits.MaxBands);
        if (bands != _levels.Length)
        {
            _levels = new float[bands];
            _pens = new Pen?[bands];
            _ringPens = new Pen?[bands];
            _ringThickness = 0;
            _brushesDirty = true;
        }
        if (style != _style || color1 != _color1 || color2 != _color2 || Math.Abs(scale - _scale) > 0.001) _brushesDirty = true;
        _style = style;
        _color1 = color1;
        _color2 = color2;
        _barRatio = barRatio;
        _roundness = roundness;
        _sensitivity = sensitivity;
        _smoothing = smoothing;
        _scale = scale;
        InvalidateVisual();
    }

    /// <summary>Takes the analyzer's bands (low to high) and moves the bars toward them.</summary>
    public void Feed(ReadOnlySpan<float> bands, double dt)
    {
        var count = _levels.Length;
        var source = bands.Length;
        var attack = (float)(1 - Math.Pow(_smoothing * 0.6, Math.Max(dt, 0.001) * 60));
        var release = (float)(1 - Math.Pow(0.55 + _smoothing * 0.4, Math.Max(dt, 0.001) * 60));
        var changed = false;
        for (var i = 0; i < count; i++)
        {
            var target = 0f;
            if (source > 0)
            {
                var from = (int)((long)i * source / count);
                var to = Math.Max(from + 1, (int)((long)(i + 1) * source / count));
                for (var k = from; k < Math.Min(to, source); k++) target = Math.Max(target, bands[k]);
                target = (float)Math.Clamp(Math.Pow(target, 1.35) * _sensitivity, 0, 1);
            }
            var level = _levels[i];
            level += (target - level) * (target > level ? Math.Max(attack, 0.15f) : Math.Max(release, 0.04f));
            if (level < 0.002f) level = 0;
            if (Math.Abs(level - _levels[i]) > 0.0005f) changed = true;
            _levels[i] = level;
        }
        if (changed) InvalidateVisual();
    }

    void RebuildBrushes()
    {
        _brushesDirty = false;
        _ringThickness = 0;
        _wavePen = null;
        var n = _levels.Length;
        _barFills = new Brush[n];
        for (var i = 0; i < n; i++)
        {
            var t = n <= 1 ? 0 : (double)i / (n - 1);
            if (_style == SpectrumStyle.Rays) t = 1 - Math.Abs(2 * t - 1);
            var brush = new SolidColorBrush(Lerp(_color1, _color2, t));
            brush.Freeze();
            _barFills[i] = brush;
            var pen = new Pen(brush, 1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            _pens[i] = pen;
        }
        _fill = new LinearGradientBrush(_color1, _color2, new Point(0, 0), new Point(1, 0));
        _fill.Freeze();
    }

    static Color Lerp(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 2 || h < 2) return;
        if (_brushesDirty) RebuildBrushes();
        var n = _levels.Length;
        switch (_style)
        {
            case SpectrumStyle.Bars:
            case SpectrumStyle.Mirror:
                DrawBars(dc, w, h, n, mirror: _style == SpectrumStyle.Mirror);
                break;
            case SpectrumStyle.Circle:
                DrawCircle(dc, w, h, n);
                break;
            case SpectrumStyle.Wave:
                DrawWave(dc, w, h, n);
                break;
            case SpectrumStyle.Dots:
                DrawDots(dc, w, h, n);
                break;
            case SpectrumStyle.Area:
                DrawArea(dc, w, h, n);
                break;
            case SpectrumStyle.Blocks:
                DrawBlocks(dc, w, h, n);
                break;
            case SpectrumStyle.Rays:
                DrawCircle(dc, w, h, n, rays: true);
                break;
        }
    }

    void DrawBars(DrawingContext dc, double w, double h, int n, bool mirror)
    {
        var slot = w / n;
        var barW = Math.Max(1, slot * _barRatio);
        var radius = _roundness * barW / 2;
        var baseline = mirror ? h / 2 : h;
        var room = mirror ? h / 2 : h;
        for (var i = 0; i < n; i++)
        {
            var len = Math.Max(Math.Min(2 * _scale + barW * 0.2, room), _levels[i] * room);
            var x = i * slot + (slot - barW) / 2;
            if (mirror)
                dc.DrawRoundedRectangle(_barFills[i], null, new Rect(x, baseline - len, barW, len * 2), radius, radius);
            else
                dc.DrawRoundedRectangle(_barFills[i], null, new Rect(x, baseline - len, barW, len), radius, radius);
        }
    }

    /// <summary>A soft landscape over the bottom edge.</summary>
    void DrawArea(DrawingContext dc, double w, double h, int n)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var step = w / (n - 1);
            ctx.BeginFigure(new Point(0, h), true, true);
            ctx.LineTo(new Point(0, h - Math.Max(0.02, _levels[0]) * h), true, false);
            for (var i = 1; i < n; i++)
            {
                var (x0, x1) = ((i - 1) * step, i * step);
                var (y0, y1) = (h - Math.Max(0.02, _levels[i - 1]) * h, h - Math.Max(0.02, _levels[i]) * h);
                ctx.BezierTo(new Point((x0 + x1) / 2, y0), new Point((x0 + x1) / 2, y1), new Point(x1, y1), true, true);
            }
            ctx.LineTo(new Point(w, h), true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(_fill, null, geometry);
    }

    /// <summary>The lights of a stereo: what is off can still be seen.</summary>
    void DrawBlocks(DrawingContext dc, double w, double h, int n)
    {
        var slot = w / n;
        var wide = Math.Max(1, slot * _barRatio);
        var rows = Math.Clamp((int)(h / Math.Max(4, wide * 0.6)), 4, 24);
        var tall = h / rows;
        var radius = _roundness * Math.Min(wide, tall * 0.7) / 2;
        for (var i = 0; i < n; i++)
        {
            var lit = Math.Max(1, (int)Math.Round(_levels[i] * rows));
            for (var r = 0; r < lit; r++)
                dc.DrawRoundedRectangle(_barFills[i], null, new Rect(i * slot + (slot - wide) / 2, h - (r + 1) * tall + tall * 0.15, wide, tall * 0.7), radius, radius);
        }
    }

    void DrawCircle(DrawingContext dc, double w, double h, int n, bool rays = false)
    {
        var size = Math.Min(w, h);
        var cx = w / 2;
        var cy = h / 2;
        var inner = size * 0.30;
        var room = size * 0.20;
        var thickness = Math.Max(1.5, 2 * Math.PI * inner / n * _barRatio);
        if (Math.Abs(thickness - _ringThickness) > 0.05)
        {
            _ringThickness = thickness;
            Array.Clear(_ringPens);
        }
        for (var i = 0; i < n; i++)
        {
            var angle = -Math.PI / 2 + 2 * Math.PI * i / n;
            // Rays go both ways round, so the low notes are at the top and both sides are the same.
            var level = _levels[rays ? Math.Min(i, n - i) * 2 % n : i];
            var len = Math.Max(thickness * 0.6, level * room);
            var c = Math.Cos(angle);
            var s = Math.Sin(angle);
            var pen = _ringPens[i];
            if (pen is null)
            {
                pen = new Pen(_barFills[i], thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                _ringPens[i] = pen;
            }
            dc.DrawLine(pen, new Point(cx + c * inner, cy + s * inner), new Point(cx + c * (inner + len), cy + s * (inner + len)));
        }
    }

    void DrawWave(DrawingContext dc, double w, double h, int n)
    {
        var mid = h / 2;
        var amp = h * 0.45;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var step = w / (n - 1);
            ctx.BeginFigure(new Point(0, mid - _levels[0] * amp), false, false);
            for (var i = 1; i < n; i++)
            {
                var up = i % 2 == 0 ? 1 : -1;
                var x0 = (i - 1) * step;
                var x1 = i * step;
                var y1 = mid + up * _levels[i] * amp;
                ctx.BezierTo(new Point((x0 + x1) / 2, mid + (i % 2 == 0 ? -1 : 1) * _levels[i - 1] * amp),
                    new Point((x0 + x1) / 2, y1), new Point(x1, y1), true, true);
            }
        }
        geometry.Freeze();
        var width = Math.Max(2, _barRatio * 6 * _scale);
        if (_wavePen is null || Math.Abs(width - _waveThickness) > 0.05)
        {
            _waveThickness = width;
            _wavePen = new Pen(_fill, width) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            _wavePen.Freeze();
        }
        dc.DrawGeometry(null, _wavePen, geometry);
    }

    void DrawDots(DrawingContext dc, double w, double h, int n)
    {
        var slot = w / n;
        var dot = Math.Max(2, Math.Min(slot * _barRatio, h / 12));
        var rows = Math.Max(1, (int)(h / (dot * 1.6)));
        for (var i = 0; i < n; i++)
        {
            var lit = Math.Max(1, (int)Math.Round(_levels[i] * rows));
            var x = i * slot + slot / 2;
            for (var r = 0; r < lit; r++)
            {
                var y = h - dot / 2 - r * dot * 1.6;
                dc.DrawEllipse(_barFills[i], null, new Point(x, y), dot / 2, dot / 2);
            }
        }
    }
}
