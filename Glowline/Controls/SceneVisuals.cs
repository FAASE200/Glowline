using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Rendering;

namespace Glowline.Controls;

/// <summary>
/// Text with an outline, a gradient, room between the letters or a curve. The letters become one drawing when something
/// changes, so it costs nothing while it is still. Plain text keeps using an ordinary text block.
/// </summary>
sealed class SceneTextVisual : FrameworkElement
{
    Geometry? _letters;
    Size _builtFor;
    string _text = "";
    SceneLayer _layer = new();
    FontFamily _family = new("Segoe UI");
    FontWeight _weight = FontWeights.SemiBold;
    double _k = 1;
    Brush _fill = Brushes.White;
    Pen? _outline;

    /// <summary>What an ordinary text block cannot draw.</summary>
    public static bool Needed(SceneLayer l) =>
        l.Color2.Length > 0 || l.Outline > 0 || l.Spacing != 0 || l.LineHeight != 1 || l.Curve != 0 || l.FillOpacity != 1;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            Rebuild();
        }
    }

    public void Configure(SceneLayer layer, FontFamily family, FontWeight weight, Color first, Color second, double k)
    {
        (_layer, _family, _weight, _k) = (layer, family, weight, k);
        _fill = SceneShapes.Gradient(first, layer.Color2.Length > 0 ? second : null, layer.GradientAngle, radial: false);
        _fill.Opacity = layer.FillOpacity;
        _fill.Freeze();
        _outline = null;
        if (layer.Outline > 0)
        {
            var color = (Color)ColorConverter.ConvertFromString(layer.OutlineColor);
            // A filled letter hides the half that falls inside; a hollow one shows it all.
            _outline = new Pen(new SolidColorBrush(color), layer.Outline * k * (layer.FillOpacity < 0.05 ? 1 : 2)) { LineJoin = PenLineJoin.Round };
            _outline.Freeze();
        }
        Rebuild();
    }

    void Rebuild()
    {
        _letters = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        if (size.Width < 2 || _text.Length == 0) return;
        if (_letters is null || _builtFor != size)
        {
            _letters = Build(size);
            _builtFor = size;
        }
        if (_outline is not null) dc.DrawGeometry(null, _outline, _letters);
        if (_layer.FillOpacity > 0) dc.DrawGeometry(_fill, null, _letters);
    }

    FormattedText Measure(string text) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(_family, _layer.Italic ? FontStyles.Italic : FontStyles.Normal, _weight, FontStretches.Normal), Math.Max(4, _layer.FontSize * _k), Brushes.White, 1);

    Geometry Build(Size box)
    {
        var all = new GeometryGroup { FillRule = FillRule.Nonzero };
        var gap = _layer.Spacing * _k;
        var lineHeight = Measure("Ag").Height * _layer.LineHeight;

        // Letter by letter only when it has to be: on its own a letter loses its kerning and its joins.
        static List<string> Letters(string line)
        {
            var list = new List<string>();
            for (var e = StringInfo.GetTextElementEnumerator(line); e.MoveNext();) list.Add(e.GetTextElement());
            return list;
        }
        double Wide(string line) => gap == 0 ? Measure(line).WidthIncludingTrailingWhitespace
            : Letters(line).Sum(c => Measure(c).WidthIncludingTrailingWhitespace + gap) - gap;

        if (_layer.Curve != 0)
        {
            var line = Letters(_text.Replace('\n', ' '));
            var sizes = line.Select(c => Measure(c)).ToList();
            var total = sizes.Sum(s => s.WidthIncludingTrailingWhitespace + gap) - gap;
            // The width of the box goes around that much of a circle.
            var turn = _layer.Curve * Math.PI / 180;
            var radius = Math.Abs(turn) > Math.PI ? Math.Sign(turn) * box.Width / 2 : box.Width / 2 / Math.Sin(turn / 2);
            var high = sizes.Count > 0 ? sizes[0].Height : 0;
            // Half a circle and more is centered by the circle, less by the letters.
            var centerY = Math.Abs(turn) > Math.PI ? box.Height / 2
                : box.Height / 2 + radius * (1 + Math.Cos(Math.Min(Math.Abs(turn), Math.Abs(total / radius)) / 2)) / 2;
            var along = -total / 2;
            for (var i = 0; i < line.Count; i++)
            {
                var wide = sizes[i].WidthIncludingTrailingWhitespace;
                var angle = (along + wide / 2) / radius;
                along += wide + gap;
                var letter = sizes[i].BuildGeometry(new Point(-wide / 2, -high / 2));
                if (letter.IsEmpty()) continue;
                var at = new TransformGroup { Children = { new RotateTransform(angle * 180 / Math.PI), new TranslateTransform(box.Width / 2 + radius * Math.Sin(angle), centerY - radius * Math.Cos(angle)) } };
                letter = letter.Clone();
                letter.Transform = new MatrixTransform((letter.Transform?.Value ?? Matrix.Identity) * at.Value);
                all.Children.Add(letter);
            }
            all.Freeze();
            return all;
        }

        var lines = new List<string>();
        foreach (var paragraph in _text.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var longer = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Wide(longer) > box.Width) { lines.Add(line); line = word; }
                else line = longer;
            }
            lines.Add(line);
        }
        var top = (box.Height - lines.Count * lineHeight) / 2;
        foreach (var line in lines)
        {
            var whole = Measure(line);
            var width = Wide(line);
            var x = _layer.Align switch { VisualizerTextAlign.Left => 0, VisualizerTextAlign.Right => box.Width - width, _ => (box.Width - width) / 2 };
            var y = top + (lineHeight - whole.Height) / 2;
            if (gap == 0) all.Children.Add(whole.BuildGeometry(new Point(x, y)));
            else
                foreach (var c in Letters(line))
                {
                    var letter = Measure(c);
                    var g = letter.BuildGeometry(new Point(x, y));
                    if (!g.IsEmpty()) all.Children.Add(g);
                    x += letter.WidthIncludingTrailingWhitespace + gap;
                }
            top += lineHeight;
        }
        all.Freeze();
        return all;
    }
}

/// <summary>How much of the song has played.</summary>
sealed class ProgressVisual : FrameworkElement
{
    SceneLayer _layer = new();
    Brush _played = Brushes.White, _left = Brushes.Gray;
    Color _first, _second;
    double _at = -1, _k = 1;

    public void Configure(SceneLayer layer, Color first, Color second, double k)
    {
        (_layer, _first, _second, _k) = (layer, first, second, k);
        // Without a color of its own, what is left is the same one, faint.
        var rest = layer.Fill2.Length > 0 ? second : Color.FromArgb(0x38, first.R, first.G, first.B);
        (_played, _left) = (new SolidColorBrush(first), new SolidColorBrush(rest));
        _played.Freeze();
        _left.Freeze();
        InvalidateVisual();
    }

    /// <param name="share">0 to 1.</param>
    public void Show(double share)
    {
        share = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
        // A change nobody can see is not drawn.
        if (_at >= 0 && RenderSize.Width > 0 && Math.Abs(share - _at) * Math.Max(RenderSize.Width, RenderSize.Height) * 3 < 0.5) return;
        _at = share;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (w, h) = (RenderSize.Width, RenderSize.Height);
        if (w < 2 || h < 2) return;
        var at = Math.Max(0, _at);
        switch (_layer.Progress)
        {
            case ProgressStyle.Ring:
            {
                var thick = Math.Max(1.5, Math.Min(w, h) / 2 * _layer.BarRatio);
                var (center, rx, ry) = (new Point(w / 2, h / 2), (w - thick) / 2, (h - thick) / 2);
                dc.DrawEllipse(null, new Pen(_left, thick), center, rx, ry);
                if (at <= 0) return;
                var pen = new Pen(_played, thick);
                if (_layer.Roundness > 0.3) pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
                if (at > 0.999) { dc.DrawEllipse(null, pen, center, rx, ry); return; }
                var end = -Math.PI / 2 + at * Math.PI * 2;
                var arc = new StreamGeometry();
                using (var ctx = arc.Open())
                {
                    ctx.BeginFigure(new Point(center.X, center.Y - ry), false, false);
                    ctx.ArcTo(new Point(center.X + Math.Cos(end) * rx, center.Y + Math.Sin(end) * ry), new Size(rx, ry), 0, at > 0.5, SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, pen, arc);
                break;
            }
            case ProgressStyle.Blocks:
            {
                var n = _layer.Bands;
                var slot = w / n;
                var wide = Math.Max(1, slot * _layer.BarRatio);
                var round = _layer.Roundness * Math.Min(wide, h) / 2;
                for (var i = 0; i < n; i++)
                    dc.DrawRoundedRectangle((i + 0.5) / n <= at ? _played : _left, null, new Rect(i * slot + (slot - wide) / 2, 0, wide, h), round, round);
                break;
            }
            default:
            {
                var knob = _layer.Progress == ProgressStyle.Knob;
                var bar = knob ? Math.Max(2, h * 0.35) : h;
                var (round, y) = (_layer.Roundness * bar / 2, (h - bar) / 2);
                dc.DrawRoundedRectangle(_left, null, new Rect(0, y, w, bar), round, round);
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, w * at, h)));
                dc.DrawRoundedRectangle(_played, null, new Rect(0, y, w, bar), round, round);
                dc.Pop();
                if (knob) dc.DrawEllipse(_played, null, new Point(Math.Clamp(w * at, h / 2, Math.Max(h / 2, w - h / 2)), h / 2), h / 2, h / 2);
                break;
            }
        }
    }
}

/// <summary>
/// Snow, stars, sparks… Where each one is depends only on the time, so nothing is kept between frames and any moment
/// can be drawn on its own.
/// </summary>
sealed class ParticlesVisual : FrameworkElement
{
    const int Levels = 6;
    static readonly Geometry Note = Geometry.Parse("M9,0 L22,0 L22,5 L12,5 L12,18 C12,21 9,24 5.5,24 C2,24 0,22 0,19.5 C0,16.5 3,14.5 6,14.5 C7,14.5 8,14.7 9,15.2 Z");
    static readonly Geometry HeartShape = SceneShapes.Of(SceneShape.Heart, new Rect(0, 0, 24, 22), 0);

    SceneLayer _layer = new();
    readonly Brush[,] _colors = new Brush[2, Levels];
    readonly Pen[,] _rims = new Pen[2, Levels];
    double _k = 1, _time;
    int _count;

    static ParticlesVisual() => Note.Freeze();

    public ParticlesVisual() => ClipToBounds = true;

    public void Configure(SceneLayer layer, Color first, Color second, double k, bool fewer)
    {
        (_layer, _k, _count) = (layer, k, fewer ? Math.Max(1, layer.Count / 3) : layer.Count);
        for (var i = 0; i < Levels; i++)
            foreach (var (n, c) in new[] { (0, first), (1, layer.Fill2.Length > 0 ? second : first) })
            {
                _colors[n, i] = new SolidColorBrush(Color.FromArgb((byte)(c.A * (i + 1) / Levels), c.R, c.G, c.B));
                _colors[n, i].Freeze();
                _rims[n, i] = new Pen(_colors[n, i], Math.Max(1, layer.Size * k * 0.065));
                _rims[n, i].Freeze();
            }
        InvalidateVisual();
    }

    public void Show(double time)
    {
        if (time == _time) return;
        // Stars only shine where they are: a few steps per second look the same as every refresh.
        if (_layer.Particles == ParticleStyle.Stars && Math.Abs(time - _time) * _layer.Speed < 0.045) return;
        _time = time;
        InvalidateVisual();
    }

    /// <summary>A number from 0 to 1 that is always the same for the same particle.</summary>
    static double Luck(int i, int what)
    {
        var x = Math.Sin(i * 127.1 + what * 311.7) * 43758.5453;
        return x - Math.Floor(x);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (w, h) = (RenderSize.Width, RenderSize.Height);
        if (w < 4 || h < 4 || _colors[0, 0] is null) return;
        var style = _layer.Particles;
        var up = style is ParticleStyle.Bubbles or ParticleStyle.Sparks or ParticleStyle.Notes or ParticleStyle.Hearts;
        // They already fill the place at the first moment.
        var t = _time * _layer.Speed + 100;
        for (var i = 0; i < _count; i++)
        {
            var size = Math.Max(1, _layer.Size * _k * (0.45 + 0.9 * Luck(i, 1)));
            var (x0, pace, phase) = (Luck(i, 2), 0.6 + 0.8 * Luck(i, 3), Luck(i, 4));
            var color = Luck(i, 5) < 0.5 ? 0 : 1;
            if (style == ParticleStyle.Stars)
            {
                var shine = 0.5 + 0.5 * Math.Sin(t * pace * 1.6 + phase * 6.3);
                var r = size / 2 * (0.6 + 0.4 * shine);
                dc.DrawEllipse(Level(color, 0.15 + 0.85 * shine * shine), null, new Point(x0 * w, phase * h), r, r);
                continue;
            }
            var seconds = style switch { ParticleStyle.Sparks => 5.0, ParticleStyle.Confetti => 7, ParticleStyle.Snow => 11, _ => 10 };
            var life = t * pace / seconds + phase;
            var turn = (int)Math.Floor(life);
            life -= turn;
            // Every time around it comes out somewhere else.
            x0 = Luck(i + turn * 211, 2);
            var sway = Math.Sin(life * 6.3 * (1 + Luck(i, 6)) + phase * 6.3) * (style == ParticleStyle.Sparks ? 0.012 : 0.025);
            var at = new Point((x0 + sway) * w, up ? h + size - life * (h + size * 2) : life * (h + size * 2) - size);
            var fade = Math.Min(1, Math.Min(life, 1 - life) * 8);
            switch (style)
            {
                case ParticleStyle.Snow:
                    dc.DrawEllipse(Level(color, fade * (0.5 + 0.5 * Luck(i, 7))), null, at, size / 2, size / 2);
                    break;
                case ParticleStyle.Sparks:
                    var glow = (1 - life) * (0.65 + 0.35 * Math.Sin(t * 9 + i));
                    dc.DrawEllipse(Level(color, Math.Min(glow * 1.4, life * 12)), null, at, size / 2 * (1 - life * 0.6), size / 2 * (1 - life * 0.6));
                    break;
                case ParticleStyle.Bubbles:
                    dc.DrawEllipse(Level(color, fade * 0.18), _rims[color, Step(fade * 0.8)], at, size, size);
                    dc.DrawEllipse(Level(color, fade * 0.9), null, new Point(at.X - size * 0.38, at.Y - size * 0.38), size * 0.16, size * 0.16);
                    break;
                case ParticleStyle.Confetti:
                    dc.PushTransform(new TranslateTransform(at.X, at.Y));
                    dc.PushTransform(new RotateTransform(360 * (phase + life * 2 * pace)));
                    // It shows its edge and its face by turns.
                    dc.PushTransform(new ScaleTransform(1, Math.Cos(life * 25 * pace + phase * 6)));
                    dc.DrawRectangle(Level(color, fade), null, new Rect(-size / 2, -size / 4, size, size / 2));
                    dc.Pop();
                    dc.Pop();
                    dc.Pop();
                    break;
                default:
                    var scale = size * 1.6 / 24;
                    dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, at.X - size * 0.8, at.Y - size * 0.8));
                    dc.DrawGeometry(Level(color, fade), null, style == ParticleStyle.Notes ? Note : HeartShape);
                    dc.Pop();
                    break;
            }
        }
    }

    static int Step(double strength) => Math.Clamp((int)(strength * Levels), 0, Levels - 1);

    Brush Level(int color, double strength) => _colors[color, Step(strength)];
}
