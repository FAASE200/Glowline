using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Glowline.Models;

namespace Glowline.Controls;

/// <summary>How a <see cref="LyricsStageView"/> looks: the lines around the current one, alignment, size and colors.</summary>
public sealed record StageLook(int Before, int After, bool Compact, TextAlignment Align, double FontScale, Color Sung, Color Glow, double BaseGlow = 0);

/// <summary>
/// The lyrics of the floating window: a few lines around the current one that glide, brighten and highlight word by
/// word the way the full-screen view does (same spring, same easing, same entry of the words), with the waiting dots
/// of the intro and of long breaks and a glow that follows the beat. It is driven from outside: SetLyrics when the song
/// or its lines change, Frame once per frame.
/// </summary>
public sealed class LyricsStageView : Canvas
{
    // The motion constants are the full-screen view's own (FullscreenWindow.LyricsLayout.cs).
    const double Glide = 0.9, Omega = 11.5, Damping = 0.82, Stagger = 0.042;
    const int StaggerLines = 5;
    const double ActiveTau = 0.11, InactiveScale = 0.96, InactiveOpacity = 0.42;
    const double IntroThreshold = 7, InterludeMin = 12;

    sealed class Item
    {
        public TextBlock Block = null!;
        public LrcLine Line = null!;
        public ScaleTransform Scale = new(1, 1);
        public TranslateTransform Move = new();
        public double Time, Finish, Height, Top;
        public double Active, Vis;
        public bool IsCurrent;
        public WordHighlightLine? Words;
        public DropShadowEffect? Glow;
        public BlurEffect? BlurFx;
        public double Blur;
    }

    readonly List<Item> _items = new();
    readonly IntroDots _dots = new();
    StageLook _look = new(1, 2, false, TextAlignment.Center, 1, Colors.White, Colors.White);
    double _fontSize = 26;
    double _spacing, _tallest;
    int _current = -2;
    double _scroll, _glideFrom, _lastPosition = -1, _gapAmount, _pulse;
    DateTime _glideStart;
    bool _gliding;
    int _gapLine = -1;
    bool _backing = true;

    /// <summary>The beat, 0 to 1 (already scaled by the SoundSense intensity); the view smooths it itself.</summary>
    public double Beat { get; set; }

    public LyricsStageView()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        Children.Add(_dots);
        SizeChanged += (_, e) => { if (e.WidthChanged) Relayout(); };
    }

    public StageLook Look
    {
        get => _look;
        set
        {
            _look = value;
            Rebuild(_lines);
        }
    }

    public double BaseFontSize
    {
        get => _fontSize;
        set { _fontSize = value; Rebuild(_lines); }
    }

    IReadOnlyList<LrcLine>? _lines;

    /// <summary>The height this look needs to show its lines (the list takes whatever it is given).</summary>
    public double DesiredStageHeight =>
        _look.Compact ? Math.Max(_tallest, FontPx * 1.4) * (_look.Before + _look.After + 1) + _spacing * (_look.Before + _look.After) + VPad * 2 : 0;

    /// <summary>Room above and below a compact look so the glow and the tails of the letters are never cut.</summary>
    double VPad => _look.Compact ? FontPx * 0.3 : 0;

    public void SetLyrics(IReadOnlyList<LrcLine>? lines, bool showBackingVocals)
    {
        _backing = showBackingVocals;
        Rebuild(lines);
    }

    double FontPx => _fontSize * _look.FontScale;

    void Rebuild(IReadOnlyList<LrcLine>? lines)
    {
        _lines = lines;
        foreach (var item in _items) Children.Remove(item.Block);
        _items.Clear();
        _current = -2;
        _gliding = false;
        _gapLine = -1;
        _gapAmount = 0;
        _lastPosition = -1;
        if (lines is null || lines.Count == 0) { _tallest = 0; return; }

        var bg = Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = Effective(lines[i]);
            var item = new Item { Line = line, Time = line.Time, Finish = FinishOf(lines, i) };
            var group = new TransformGroup();
            group.Children.Add(item.Scale);
            group.Children.Add(item.Move);
            item.Block = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = FontPx,
                Foreground = Brushes.White,
                TextAlignment = _look.Align,
                Padding = new Thickness(10, 0, 10, 0),
                RenderTransform = group,
                RenderTransformOrigin = new Point(_look.Align switch { TextAlignment.Left => 0, TextAlignment.Right => 1, _ => 0.5 }, 0.5),
                Visibility = Visibility.Collapsed,
                Opacity = 0,
                IsHitTestVisible = false,
            };
            LyricRender.SetPlain(item.Block, line, bg);
            Children.Add(item.Block);
            _items.Add(item);
        }
        Relayout();
    }

    LrcLine Effective(LrcLine line)
    {
        if (_backing || line.Background.Length == 0) return line;
        return new LrcLine { Time = line.Time, Text = line.Text, Words = line.Words, Romanized = line.Romanized, Translation = line.Translation, SourceTime = line.SourceTime };
    }

    static double FinishOf(IReadOnlyList<LrcLine> lines, int index)
    {
        var line = lines[index];
        var finish = line.Time + 4.0;
        if (line.Words is { Count: > 0 })
            finish = Math.Max(line.Time + 1.0, line.Words[^1].Time + 0.6);
        if (index + 1 < lines.Count) finish = Math.Min(finish, lines[index + 1].Time);
        return finish;
    }

    void Relayout()
    {
        if (_items.Count == 0) return;
        var width = Math.Max(120, ActualWidth);
        _spacing = Math.Round(FontPx * 0.55);
        double y = 0;
        _tallest = 0;
        foreach (var item in _items)
        {
            item.Block.Width = width;
            item.Block.FontSize = FontPx;
            var shown = item.Block.Visibility;
            if (shown == Visibility.Collapsed) item.Block.Visibility = Visibility.Hidden;
            item.Block.Measure(new Size(width, double.PositiveInfinity));
            item.Height = item.Block.DesiredSize.Height;
            if (shown == Visibility.Collapsed) item.Block.Visibility = Visibility.Collapsed;
            item.Top = y;
            _tallest = Math.Max(_tallest, item.Height);
            y += item.Height + _spacing;
        }
        _scroll = TargetScroll();
        LayoutChanged?.Invoke();
    }

    /// <summary>Raised when the lines were measured again (the window sizes itself to a compact look then).</summary>
    public event Action? LayoutChanged;

    double Anchor() => _look.Compact
        ? VPad + _look.Before * (_tallest + _spacing) + _tallest / 2
        : ActualHeight / 2;

    double TargetScroll()
    {
        var i = Math.Max(_current, 0);
        if (i >= _items.Count) return 0;
        return Anchor() - (_items[i].Top + _items[i].Height / 2);
    }

    static double Spring(double t)
    {
        if (t <= 0) return 0;
        if (t >= Glide) return 1;
        var root = Math.Sqrt(1 - Damping * Damping);
        var wd = Omega * root;
        return 1 - Math.Exp(-Damping * Omega * t) * (Math.Cos(wd * t) + Damping / root * Math.Sin(wd * t));
    }

    static double Smooth(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    int LineIndex(double pos)
    {
        int lo = 0, hi = _items.Count - 1, answer = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (_items[mid].Time <= pos) { answer = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return answer;
    }

    void SetCurrent(int next, DateTime now)
    {
        var previous = _current;
        _current = next;
        var plainBg = Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF);
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var isCurrent = i == _current;
            if (isCurrent == item.IsCurrent) continue;
            item.IsCurrent = isCurrent;
            if (isCurrent)
            {
                item.Words = new WordHighlightLine(item.Block, Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), _look.Sung, TimeSpan.FromMilliseconds(110))
                {
                    BackgroundColor = plainBg,
                    BackgroundBrightColor = Colors.White,
                    EnterFrom = Colors.White,
                };
                item.Words.SetLine(item.Line);
            }
            else
            {
                item.Words = null;
                LyricRender.SetPlain(item.Block, item.Line, plainBg);
            }
            var width = Math.Max(120, ActualWidth);
            var shown = item.Block.Visibility;
            if (shown == Visibility.Collapsed) item.Block.Visibility = Visibility.Hidden;
            item.Block.Measure(new Size(width, double.PositiveInfinity));
            item.Height = item.Block.DesiredSize.Height;
            if (shown == Visibility.Collapsed) item.Block.Visibility = Visibility.Collapsed;
        }
        // A line that has just become current is built from words and can wrap differently from the plain one.
        double y = 0, tallest = 0;
        foreach (var item in _items) { item.Top = y; y += item.Height + _spacing; tallest = Math.Max(tallest, item.Height); }
        if (tallest > _tallest + 0.5)
        {
            _tallest = tallest;
            LayoutChanged?.Invoke();
        }

        var distance = Math.Abs(TargetScroll() - _scroll);
        if (previous >= 0 && next >= 0 && distance < ActualHeight * 1.5 + _tallest * 2)
        {
            _glideFrom = _scroll;
            _glideStart = now;
            _gliding = true;
        }
        else
        {
            _gliding = false;
            _scroll = TargetScroll();
        }
    }

    (string Kind, int Line, double Start, double End)? Waiting(double pos)
    {
        if (_items.Count == 0) return null;
        if (_items[0].Time >= IntroThreshold && pos >= 0 && pos < _items[0].Time) return ("intro", -1, 0, _items[0].Time);
        var c = _current;
        if (c >= 0 && c + 1 < _items.Count)
        {
            var start = _items[c].Finish;
            var end = _items[c + 1].Time;
            if (end - start > InterludeMin && pos >= start && pos < end) return ("gap", c, start, end);
        }
        return null;
    }

    /// <summary>One frame: <paramref name="position"/> is the adjusted position of the lyrics, <paramref name="dt"/> in seconds.</summary>
    public void Frame(DateTime now, double dt, double position, bool reduceMotion)
    {
        if (_items.Count == 0 || ActualWidth < 10)
        {
            _dots.Apply(false, 0, 0, 0);
            return;
        }
        dt = Math.Clamp(dt, 0.001, 0.1);
        var index = LineIndex(position);
        if (_current == -2) { _current = -3; SetCurrent(index, now); }
        else if (index != _current) SetCurrent(index, now);
        if (_current >= 0) _items[_current].Words?.Paint(position, animate: !reduceMotion);
        _lastPosition = position;

        var wait = Waiting(position);
        var wantGap = wait is { Kind: "gap" } ? 1.0 : 0.0;
        if (wait is { Kind: "gap" } w) _gapLine = w.Line;
        _gapAmount += (wantGap - _gapAmount) * (1 - Math.Exp(-10 * dt));
        if (wantGap == 0 && _gapAmount < 0.005) { _gapAmount = 0; _gapLine = -1; }
        var quiet = _look.Compact && (wait is not null);

        var target = TargetScroll();
        double distance = 0, lead = 0, t = 0;
        if (_gliding)
        {
            t = (now - _glideStart).TotalSeconds;
            if (t >= Glide + Stagger * StaggerLines) { _gliding = false; _scroll = target; }
            else { distance = target - _glideFrom; lead = Spring(t); _scroll = _glideFrom + distance * lead; }
        }
        else _scroll = target;

        _pulse += (Beat - _pulse) * (1 - Math.Exp(-16 * dt));
        if (_pulse < 0.001) _pulse = 0;

        var k = reduceMotion ? 1 : 1 - Math.Exp(-dt / ActiveTau);
        var focus = Math.Max(_current, 0);
        var height = ActualHeight;
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var inWindow = i >= focus - _look.Before && i <= focus + _look.After && !quiet;
            var visTarget = inWindow ? 1.0 : 0.0;
            if (item.Vis == 0 && visTarget == 0) continue;
            item.Vis += (visTarget - item.Vis) * k;
            if (Math.Abs(visTarget - item.Vis) < 0.004) item.Vis = visTarget;

            var activeTarget = i == _current ? 1.0 : 0.0;
            if (item.Active != activeTarget)
            {
                item.Active += (activeTarget - item.Active) * k;
                if (Math.Abs(activeTarget - item.Active) < 0.002) item.Active = activeTarget;
            }
            if (i == _current) item.Words?.SetEntry(item.Active, InactiveOpacity);
            var blurTarget = i == _current || reduceMotion ? 0 : Math.Min(4.5, 1.1 * Math.Abs(i - focus));
            if (item.Blur != blurTarget)
            {
                item.Blur += (blurTarget - item.Blur) * k;
                if (Math.Abs(blurTarget - item.Blur) < 0.02) item.Blur = blurTarget;
            }

            var y = item.Top + _scroll;
            if (_gliding)
            {
                var delay = i <= _current ? 0 : Stagger * Math.Min(i - _current, StaggerLines);
                y += distance * (Spring(t - delay) - lead);
            }
            if (_gapLine >= 0 && i > _gapLine && !_look.Compact) y += FontPx * 0.85 * _gapAmount;
            var centre = y + item.Height / 2;
            var fade = _look.Compact || height < 1 ? 1 : Math.Clamp(1 - Math.Abs(centre - height / 2) / (height * 0.42), 0, 1);
            var opacity = (InactiveOpacity + (1 - InactiveOpacity) * item.Active) * fade * item.Vis;
            if (opacity <= 0.004)
            {
                if (item.Block.Visibility != Visibility.Collapsed) item.Block.Visibility = Visibility.Collapsed;
                continue;
            }
            if (item.Block.Visibility != Visibility.Visible) item.Block.Visibility = Visibility.Visible;
            if (Math.Abs(item.Block.Opacity - opacity) > 0.003) item.Block.Opacity = opacity;
            var scale = InactiveScale + (1 - InactiveScale) * item.Active;
            if (Math.Abs(item.Scale.ScaleX - scale) > 0.0004) item.Scale.ScaleX = item.Scale.ScaleY = scale;
            if (Math.Abs(item.Move.Y - y) > 0.02) item.Move.Y = y;

            // The glow with the beat follows how current the line is (it fades in on the new line and out on the old one).
            var weight = Smooth((item.Active - 0.3) / 0.7);
            var glowOpacity = Math.Min(0.9, Math.Max(_look.BaseGlow, _pulse * 0.95) * weight);
            if (glowOpacity > 0.02)
            {
                var glow = item.Glow ??= new DropShadowEffect { ShadowDepth = 0, BlurRadius = Math.Max(10, FontPx * 0.5), RenderingBias = RenderingBias.Performance };
                if (glow.Color != _look.Glow) glow.Color = _look.Glow;
                if (Math.Abs(glow.Opacity - glowOpacity) > 0.01) glow.Opacity = glowOpacity;
                if (!ReferenceEquals(item.Block.Effect, glow)) item.Block.Effect = glow;
            }
            else
            {
                // The glow hands over to the blur (and the blur to nothing) so no effect pops in or out.
                var radius = Math.Round(item.Blur * 8) / 8;
                if (radius > 0.06)
                {
                    var blur = item.BlurFx ??= new BlurEffect { RenderingBias = RenderingBias.Performance, KernelType = KernelType.Gaussian };
                    if (Math.Abs(blur.Radius - radius) > 0.01) blur.Radius = radius;
                    if (!ReferenceEquals(item.Block.Effect, blur)) item.Block.Effect = blur;
                }
                else if (item.Block.Effect is not null) item.Block.Effect = null;
            }
        }

        // The waiting dots: above the first line, in the gap under the line just sung, or alone in the middle of a compact look.
        if (wait is { } dots)
        {
            double dotY;
            var dotSize = 10.0;
            if (_look.Compact) dotY = Anchor() - dotSize / 2;
            else if (dots.Kind == "intro") dotY = _items[0].Top + _scroll - FontPx * 0.65 - dotSize / 2;
            else dotY = _items[dots.Line].Top + _items[dots.Line].Height + _scroll + (_spacing + FontPx * 0.85 * _gapAmount) / 2 - dotSize / 2;
            SetTop(_dots, dotY);
            const double dotsWidth = 60;
            SetLeft(_dots, _look.Align switch { TextAlignment.Left => 0, TextAlignment.Right => Math.Max(0, ActualWidth - dotsWidth), _ => Math.Max(0, (ActualWidth - dotsWidth) / 2) });
            _dots.Apply(true, position, dots.Start, dots.End);
        }
        else
        {
            _dots.Apply(false, 0, 0, 0);
        }
    }

    public void SetDotsBrush(Brush brush) => _dots.SetBrush(brush);
}
