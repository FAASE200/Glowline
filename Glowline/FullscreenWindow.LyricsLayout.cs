using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering;
using Glowline.Services;

namespace Glowline;

// Building, measuring and scrolling the lyric lines.
public partial class FullscreenWindow
{
    void RebuildLyrics(bool animate)
    {
        animate &= !App.Designs.Active.ReduceMotion;
        LinesLayer.Children.Clear();
        _blocks.Clear();
        _lineActive.Clear();
        _lineBlur.Clear();
        _linePage.Clear();
        _pageKey = (int.MinValue, -1, -1, -1, -1);
        _heights.Clear();
        _tops.Clear();
        _wordLine = null;
        _currentLine = int.MinValue;
        _hoverLine = -1;
        _interludeGapLine = -1;
        _interludeGap = 0;
        _lines = _lyrics.Lines;

        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            var lineIndex = i;
            var block = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontFamily = _fontFamily,
                Foreground = new SolidColorBrush(_blockText),
                FontWeight = _fontWeight,
                FontSize = _baseFontSize,
                TextAlignment = CurrentLyricAlignment(),
                Padding = LyricsBlockPadding(),
                Background = Brushes.Transparent,
                Opacity = 0,
                Visibility = Visibility.Hidden,
                Cursor = Cursors.Hand,
            };
            LyricRender.SetPlain(block, EffectiveLine(line), _backgroundVocal);
            block.MouseLeftButtonDown += (_, e) =>
            {
                _ = SeekToLineAsync(lineIndex);
                e.Handled = true;
            };
            block.MouseRightButtonUp += (_, e) =>
            {
                ShowLineMenu(block, lineIndex);
                e.Handled = true;
            };
            block.MouseEnter += (_, __) => _hoverLine = lineIndex;
            block.MouseLeave += (_, __) =>
            {
                if (_hoverLine == lineIndex) _hoverLine = -1;
            };
            Canvas.SetLeft(block, 0);
            Canvas.SetTop(block, 0);
            LinesLayer.Children.Add(block);
            _blocks.Add(block);
            _heights.Add(0);
            _tops.Add(0);
        }

        StatusMessage.Visibility = Visibility.Collapsed;
        PlainScrollFull.Visibility = Visibility.Collapsed;
        LyricsCanvas.Visibility = Visibility.Visible;

        ApplyCurrentLine(_lyrics.GetLineIndex(_lyrics.GetAdjustedPosition()));
        LayoutBlocks();
        if (_visualizerActive) UpdateVisualizerVeil(animate: false);
        if (LayoutLog) Log.Write("layout rebuild " + DebugLayout());
        _scrollOffset = CenterTarget();
        ScrollTransform.Y = _scrollOffset;
        _scrollInit = LyricsCanvas.ActualHeight > 1;

        if (animate)
        {
            LyricsCanvas.Opacity = 0;
            LyricsCanvas.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
        }
        else
        {
            LyricsCanvas.Opacity = 1;
        }
    }

    void ApplyCurrentLine(int index)
    {
        EnsureBlockWidths();
        if (index == _currentLine) return;
        var previous = _currentLine;
        _currentLine = index;

        if (previous >= 0 && previous < _blocks.Count)
        {
            SetBlockPlain(previous);
            // With the line emphasis on, the effect of the line that just ended is swapped by ApplyLineEmphasis in this
            // same frame (glow to blur, which starts at zero): dropping it here showed the text for a frame in another
            // rendering path, a faint flicker at every verse change.
            if (!TimedScrollOn) _blocks[previous].Effect = null;
            MeasureBlock(previous);
        }

        // The highlighter mark of the line that just ended goes with it.
        _wordLine?.Marker?.Clear();
        _wordLine = null;
        if (index >= 0 && index < _blocks.Count)
        {
            var block = _blocks[index];
            // With the line emphasis on, ApplyLineEmphasis fades the glow in (and the previous line's out) and
            // hands the lines over to their blur; without it the glow is simply put on.
            if (!TimedScrollOn) block.Effect = CurrentLineGlow;
            var highlight = new WordHighlightLine(
                block,
                _wordDim,
                _wordBright,
                _wordFade)
            {
                // Revealed lyrics: the backing vocals also show up only as they are sung, not ahead of time.
                BackgroundColor = RevealOn ? WithAlpha(_wordBright, 0) : _backgroundVocal,
                // Backing vocals used to light up in plain white, invisible on light backgrounds.
                BackgroundBrightColor = _wordBright,
                Style = LyricWordStyle(App.Designs.Active.Animations.WordAnimation),
                MotionStrength = Math.Clamp(App.Designs.Active.Animations.WordIntensity, 0, 1),
                // Revealed lyrics start from nothing: no fade from the line's resting color.
                EnterFrom = App.Designs.Active.ReduceMotion || RevealOn ? null : _blockText,
            };
            highlight.SetLine(EffectiveLine(_lines[index]));
            if (MarkerStyle != LyricsHighlightStyle.Color)
            {
                var v = Visualizer;
                highlight.EnableMarker(MarkerStyle,
                    VisualizerMediaStore.IsHexColor(v.LyricsMarkerColor) ? ParseColor(v.LyricsMarkerColor) : ParseColor(LyricsStudioLimits.DefaultMarkerColor),
                    LyricsStudioLimits.MarkerPadding.Clamp(v.LyricsMarkerPadding), LyricsStudioLimits.MarkerRadius.Clamp(v.LyricsMarkerRadius));
            }
            _wordLine = highlight;
            MeasureBlock(index);
        }

        if (previous >= 0 || index >= 0)
        {
            UpdateBlockTops();
            AnimateVerseTransition();
        }
        if (_visualizerActive) UpdateVisualizerVeil();
    }

    /// <summary>Words show up only as they are sung and the lines still to come stay hidden (visualizer only).</summary>
    bool RevealOn => _visualizerActive && Visualizer.LyricsReveal;

    /// <summary>The visualizer's highlighter style; the plain color change everywhere else.</summary>
    LyricsHighlightStyle MarkerStyle => _visualizerActive ? Visualizer.LyricsHighlightStyle : LyricsHighlightStyle.Color;

    /// <summary>The word animation in use: a highlighter mark needs words laid out as plain text runs.</summary>
    WordAnimationStyle LyricWordStyle(LyricAnimation animation) =>
        MarkerStyle == LyricsHighlightStyle.Color ? EffectiveWordStyle(animation) : WordAnimationStyle.Fade;

    /// <summary>Room around every line for the highlighter mark's rounded ends (none without a mark).</summary>
    Thickness LyricsBlockPadding()
    {
        if (MarkerStyle == LyricsHighlightStyle.Color) return default;
        var room = LyricsMarker.SideRoom(_baseFontSize, LyricsStudioLimits.MarkerPadding.Clamp(Visualizer.LyricsMarkerPadding));
        return new Thickness(room, room * 0.4, room, room * 0.4);
    }

    Effect? CurrentLineGlow => App.LowResources ? null : _centeredTheme ? _fusionGlow : _darkGlow;

    void AnimateVerseTransition()
    {
        var design = App.Designs.Active;
        _verseShift.BeginAnimation(TranslateTransform.YProperty, null);
        _verseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _verseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _verseShift.Y = 0;
        _verseScale.ScaleX = _verseScale.ScaleY = 1;
        if (_verseBlur is not null)
        {
            _verseBlur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, null);
            LyricsCanvas.Effect = null;
            _verseBlur = null;
        }
        if (_visualizerActive)
        {
            AnimateVisualizerVerseTransition(design);
            return;
        }
        if (design.ReduceMotion || design.Animations.VerseTransition == VerseTransition.None) return;
        // The list already travels to the next verse; a lift on top of that would move it twice.
        if (TimedScrollOn && design.Animations.VerseTransition is VerseTransition.Slide or VerseTransition.Roll) return;

        var duration = TimeSpan.FromMilliseconds(Math.Clamp(design.Animations.TransitionDurationMs, 80, 1200));
        var ease = CreateDesignEasing(design.Animations.Easing);
        if (design.Animations.VerseTransition is VerseTransition.Slide or VerseTransition.Roll)
        {
            var from = design.Animations.VerseTransition == VerseTransition.Slide ? 10 : 24;
            _verseShift.Y = from;
            _verseShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(from, 0, duration) { EasingFunction = ease });
        }
        else if (design.Animations.VerseTransition == VerseTransition.Scale)
        {
            const double from = 0.965;
            _verseScale.ScaleX = _verseScale.ScaleY = from;
            _verseScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(from, 1, duration) { EasingFunction = ease });
            _verseScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(from, 1, duration) { EasingFunction = ease });
        }
        else if (design.Animations.VerseTransition == VerseTransition.Fade)
        {
            LyricsCanvas.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.86, 1, duration) { EasingFunction = ease });
        }
    }

    System.Windows.Media.Effects.BlurEffect? _verseBlur;

    /// <summary>Verse-to-verse motion while the visualizer is on (its own setting, not the design's).</summary>
    void AnimateVisualizerVerseTransition(DesignProfile design)
    {
        var kind = Visualizer.VerseTransition;
        if (design.ReduceMotion || NoGlide || kind == VisualizerVerseTransition.None) return;
        // The list already travels to the next verse; the lift from below would move it twice.
        if (TimedScrollOn && kind is VisualizerVerseTransition.Slide or VisualizerVerseTransition.Rise) return;
        var duration = TimeSpan.FromMilliseconds(Math.Clamp(design.Animations.TransitionDurationMs, 200, 900));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        switch (kind)
        {
            case VisualizerVerseTransition.Slide:
                _verseShift.Y = 14;
                _verseShift.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(14, 0, duration) { EasingFunction = ease });
                break;
            case VisualizerVerseTransition.Rise:
                // A taller lift with a soft fade: the lines float up into place.
                _verseShift.Y = 38;
                _verseShift.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(38, 0, duration) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
                LyricsCanvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, duration) { EasingFunction = ease });
                break;
            case VisualizerVerseTransition.Scale:
                _verseScale.ScaleX = _verseScale.ScaleY = 0.94;
                _verseScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
                _verseScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
                break;
            case VisualizerVerseTransition.Blur:
            {
                // The blur only lives for the transition, then the effect is removed
                // so the lyrics are not re-rendered through it every frame.
                var blur = new System.Windows.Media.Effects.BlurEffect
                {
                    Radius = 10,
                    RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
                };
                _verseBlur = blur;
                LyricsCanvas.Effect = blur;
                var anim = new DoubleAnimation(10, 0, duration) { EasingFunction = ease };
                anim.Completed += (_, __) =>
                {
                    if (!ReferenceEquals(_verseBlur, blur)) return;
                    LyricsCanvas.Effect = null;
                    _verseBlur = null;
                };
                blur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, anim);
                LyricsCanvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0.7, 1, duration) { EasingFunction = ease });
                break;
            }
            default:
                LyricsCanvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0.7, 1, duration) { EasingFunction = ease });
                break;
        }
    }

    static IEasingFunction CreateDesignEasing(EasingKind kind) => kind switch
    {
        EasingKind.EaseInOut => new CubicEase { EasingMode = EasingMode.EaseInOut },
        EasingKind.Linear => new SineEase { EasingMode = EasingMode.EaseInOut },
        EasingKind.Spring => new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 5 },
        EasingKind.Bounce => new BounceEase { EasingMode = EasingMode.EaseOut, Bounciness = 2 },
        _ => new CubicEase { EasingMode = EasingMode.EaseOut },
    };

    void SetBlockPlain(int index)
    {
        LyricRender.SetPlain(_blocks[index], EffectiveLine(_lines[index]), _backgroundVocal);
    }

    async System.Threading.Tasks.Task SeekToLineAsync(int index)
    {
        var lines = _lyrics.Lines;
        if (index < 0 || index >= lines.Count) return;
        var position = _lyrics.GetSeekPosition(lines[index].Time);
        if (await _media.SeekAsync(position))
            _lyrics.NotifySeek(position);
    }

    void EnsureBlockWidths()
    {
        if (_blocks.Count == 0) return;
        var width = Math.Max(200, LyricsCanvas.ActualWidth);
        foreach (var block in _blocks)
        {
            if (double.IsNaN(block.Width) || Math.Abs(block.Width - width) > 0.5)
            {
                Log.Write($"lyrics widths refreshed: canvas={width:F0} first={block.Width:F0}");
                LayoutBlocks();
                return;
            }
        }
    }

    void MeasureBlock(int index)
    {
        if (index < 0 || index >= _blocks.Count) return;
        var block = _blocks[index];
        var collapsed = block.Visibility == Visibility.Collapsed;
        if (collapsed) block.Visibility = Visibility.Hidden;
        var width = Math.Max(200, LyricsCanvas.ActualWidth);
        block.Width = width;
        block.Measure(new Size(width, double.PositiveInfinity));
        _heights[index] = block.DesiredSize.Height;
        if (collapsed) block.Visibility = Visibility.Collapsed;
    }

    void LayoutBlocks()
    {
        if (_blocks.Count == 0) return;
        var width = Math.Max(200, LyricsCanvas.ActualWidth);

        // Collapsed elements always measure 0; reveal them for measurement so a
        // relayout doesn't shrink the off-screen lines to zero height.
        var collapsed = new List<int>();
        for (var i = 0; i < _blocks.Count; i++)
        {
            if (_blocks[i].Visibility != Visibility.Collapsed) continue;
            _blocks[i].Visibility = Visibility.Hidden;
            collapsed.Add(i);
        }

        double y = 0;
        for (var i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            block.Width = width;
            block.Measure(new Size(width, double.PositiveInfinity));
            var height = block.DesiredSize.Height;
            _heights[i] = height;
            _tops[i] = y;
            Canvas.SetTop(block, y);
            y += height + _spacing + GapExtra(i);
        }

        foreach (var i in collapsed) _blocks[i].Visibility = Visibility.Collapsed;
    }

    double LineFinishedAt(int index)
    {
        if (index < 0 || index >= _lines.Count) return 0;
        var line = _lines[index];
        var finish = line.Time + 4.0;
        if (line.Words is { Count: > 0 })
            finish = Math.Max(line.Time + 1.0, line.Words[^1].Time + 0.6);
        if (index + 1 < _lines.Count)
            finish = Math.Min(finish, _lines[index + 1].Time);
        return finish;
    }

    bool IsInterludeGap(int index)
    {
        if (index < 0 || index + 1 >= _lines.Count) return false;
        return _lines[index + 1].Time - LineFinishedAt(index) > 12.0;
    }

    double GapExtra(int index) =>
        index == _interludeGapLine ? InterludeGap * _interludeGap : 0.0;

    void UpdateBlockTops()
    {
        if (_blocks.Count == 0 || _tops.Count != _blocks.Count) return;
        double y = 0;
        for (var i = 0; i < _blocks.Count; i++)
        {
            _tops[i] = y;
            Canvas.SetTop(_blocks[i], y);
            y += _heights[i] + _spacing + GapExtra(i);
        }
    }

    void AdvanceInterludeGap(bool active, int gapLine, double dt)
    {
        if (active)
        {
            if (_interludeGapLine != gapLine)
                Log.Write($"interlude gap open line={gapLine}");
            _interludeGapLine = gapLine;
        }
        else if (_interludeGapLine < 0)
        {
            return;
        }

        var target = active ? 1.0 : 0.0;
        var next = _interludeGap + (target - _interludeGap) * (1 - Math.Exp(-10 * dt));
        if (!active && next < 0.005)
        {
            next = 0;
            _interludeGapLine = -1;
            Log.Write("interlude gap closed");
        }

        if (Math.Abs(next - _interludeGap) < 0.0005) return;
        _interludeGap = next;
        UpdateBlockTops();
    }

    bool TryGetInterlude(double position, out int current, out double start, out double end)
    {
        current = _lyrics.GetLineIndex(position);
        start = 0;
        end = 0;
        if (current < 0 || current + 1 >= _lines.Count || !IsInterludeGap(current)) return false;

        start = LineFinishedAt(current);
        end = _lines[current + 1].Time;
        return position >= start && position < end;
    }

    double CenterTarget() => PageModeOn ? PageTarget() : CenterTargetFor(_currentLine);

    // ------------------------------------------------------------------
    // Page mode: a whole page of lines holds still in the middle of the box; when the song leaves it the next
    // page glides in and the old lines fade out. A long pause also starts a new page.

    bool PageModeOn => _visualizerActive && Visualizer.LyricsPageMode;

    (int Current, int Count, int PerPage, double Room, double Layout) _pageKey = (int.MinValue, -1, -1, -1, -1);
    (int First, int Last) _page = (0, -1);
    readonly List<double> _linePage = new();

    /// <summary>The first and last line of the page being sung (cached: it only changes with the current line).</summary>
    (int First, int Last) CurrentPage()
    {
        var count = Math.Min(Math.Min(_lines.Count, _tops.Count), _heights.Count);
        // A page never runs taller than the lyrics box: long, wrapped lines push the next one to a new page.
        var room = LyricsCanvas.ActualHeight;
        var layout = 0.0;
        for (var i = 0; i < count; i++) layout += _heights[i];
        var key = (Math.Max(_currentLine, 0), count, Visualizer.LyricsPageLines, Math.Round(room), Math.Round(layout));
        if (key == _pageKey) return _page;
        _pageKey = key;
        _page = LyricsStudioLimits.PageOf(key.Item1, count, key.Item3, IsInterludeGap,
            (a, b) => _tops[b] + _heights[b] - _tops[a], room * 0.96);
        return _page;
    }

    double PageTarget()
    {
        var (first, last) = CurrentPage();
        if (first < 0 || last < first || last >= _tops.Count) return CenterTargetFor(_currentLine);
        var top = _tops[first];
        var bottom = _tops[last] + _heights[last];
        var room = LyricsCanvas.ActualHeight;
        // A page taller than the box (one huge line) starts at the top instead of spilling over both edges.
        if (bottom - top > room) return -top;
        return room / 2 - (top + bottom) / 2;
    }

    /// <summary>
    /// How much of a line shows in page mode (1 on the current page, easing to 0 off it). Lines out of view
    /// jump straight to their value; with page mode off every line is 1 and nothing is kept.
    /// </summary>
    double StepPageAlpha(int index, bool onScreen, double dt, (int First, int Last) page)
    {
        if (_linePage.Count != _blocks.Count)
        {
            _linePage.Clear();
            for (var i = 0; i < _blocks.Count; i++) _linePage.Add(i >= page.First && i <= page.Last ? 1 : 0);
        }
        var target = index >= page.First && index <= page.Last ? 1.0 : 0.0;
        var a = _linePage[index];
        if (!onScreen || App.Designs.Active.ReduceMotion || NoGlide) a = target;
        else if (a != target)
        {
            a += (target - a) * (1 - Math.Exp(-dt / 0.09));
            if (Math.Abs(target - a) < 0.004) a = target;
        }
        _linePage[index] = a;
        return a;
    }

    double CenterTargetFor(int index)
    {
        if (index < 0 && _lines.Count > 0) index = 0;
        if (index < 0 || index >= _tops.Count) return 0;
        return LyricsCanvas.ActualHeight / 2 - (_tops[index] + _heights[index] / 2) +
               App.Designs.Active.Lyrics.VerticalOffset;
    }

    /// <summary>
    /// How long a glide runs before it is considered settled. The motion itself is a spring (Apple Music's feel):
    /// a quick start and a long, soft settle with a barely visible overshoot; after this it is within a hundredth of a pixel.
    /// </summary>
    const double TimedScrollGlide = 0.9;

    // The spring: natural frequency (rad/s) and damping ratio. 0.82 overshoots by about 1 % of the distance.
    const double GlideSpringOmega = 11.5;
    const double GlideSpringDamping = 0.82;

    /// <summary>Each line below the current one sets off this much later than the one above it (Apple Music's cascade).</summary>
    const double GlideStagger = 0.042;

    /// <summary>The cascade only runs down this many lines; the rest move together with the last of them.</summary>
    const int GlideStaggerLines = 5;

    bool TimedScrollOn => _settings.Settings.TimedLyricScroll && !App.Designs.Active.ReduceMotion && !NoGlide;

    /// <summary>The visualizer asks for no motion between verses: the lines jump straight into place.</summary>
    bool NoGlide => _visualizerActive && Visualizer.LyricsNoGlide;

    // The list holds still on the current verse. When the first word of the next one appears it starts to
    // move, with the same soft push at the start as the soft stop at the end, and the lines below follow
    // one after another, a few milliseconds apart.
    bool _glideActive;
    bool _glideSpread;
    double _glideFrom;
    DateTime _glideStart;

    /// <summary>Step response of an underdamped spring: 0 at the start, 1 once settled. <paramref name="t"/> in seconds.</summary>
    static double GlideSpring(double t)
    {
        if (t <= 0) return 0;
        if (t >= TimedScrollGlide) return 1;
        const double z = GlideSpringDamping;
        const double w = GlideSpringOmega;
        var wd = w * Math.Sqrt(1 - z * z);
        return 1 - Math.Exp(-z * w * t) * (Math.Cos(wd * t) + z / Math.Sqrt(1 - z * z) * Math.Sin(wd * t));
    }

    void BeginGlide(DateTime now)
    {
        _glideFrom = _scrollOffset;
        _glideStart = now;
        _glideActive = true;
    }

    /// <summary>Moves the list one frame. Returns the new offset.</summary>
    double StepScroll(DateTime now, double dt, bool intro, bool interlude, double target)
    {
        if (_glideActive && (intro || interlude || !TimedScrollOn)) _glideActive = false;
        if (NoGlide) return target;
        if (_glideActive)
        {
            var t = (now - _glideStart).TotalSeconds;
            if (t >= TimedScrollGlide + GlideStagger * GlideStaggerLines)
            {
                _glideActive = false;
                return target;
            }
            return _glideFrom + (target - _glideFrom) * GlideSpring(t);
        }
        var diff = target - _scrollOffset;
        return _scrollOffset + (Math.Abs(diff) < 0.3 ? diff : diff * (1 - Math.Exp(-_scrollRate * dt)));
    }

    /// <summary>
    /// The cascade: the list as a whole follows the current line, and every line below it is shifted back by
    /// the little it is behind, so it arrives a moment later than the one above it.
    /// </summary>
    void ApplyGlideSpread(DateTime now, double target)
    {
        if (!_glideActive)
        {
            if (!_glideSpread) return;
            _glideSpread = false;
            for (var i = 0; i < _blocks.Count && i < _tops.Count; i++) Canvas.SetTop(_blocks[i], _tops[i]);
            return;
        }
        _glideSpread = true;
        var t = (now - _glideStart).TotalSeconds;
        var distance = target - _glideFrom;
        var lead = GlideSpring(t);
        for (var i = 0; i < _blocks.Count && i < _tops.Count; i++)
        {
            var delay = i <= _currentLine ? 0 : GlideStagger * Math.Min(i - _currentLine, GlideStaggerLines);
            var own = GlideSpring(t - delay);
            Canvas.SetTop(_blocks[i], _tops[i] + distance * (own - lead));
        }
    }

    // Apple Music style: the line being sung brightens and grows a little as it becomes current, and the one
    // before it dims and settles back, both over ~0.3 s instead of switching in one frame.
    const double LineActivityTime = 0.11;   // time constant of the ease (settles in about three of these)
    const double InactiveLineScale = 0.96;

    /// <summary>Size of the lines not being sung; the visualizer has its own.</summary>
    double InactiveScale => _visualizerActive ? Math.Clamp(Visualizer.LyricsInactiveScale, 0.5, 1) : InactiveLineScale;

    /// <summary>How strongly lines blur with their distance from the current one (1 = the default look).</summary>
    double DistanceBlurStrength => _visualizerActive ? Math.Clamp(Visualizer.LyricsDistanceBlur, 0, 2) : 1;

    readonly List<double> _lineActive = new();

    // Lines away from the current one are softly out of focus, more the farther they are (Apple Music).
    const double BlurPerLine = 1.1;
    const double MaxLineBlur = 4.5;
    readonly List<double> _lineBlur = new();
    readonly List<BlurEffect?> _lineBlurEffects = new();
    readonly List<DropShadowEffect?> _lineGlows = new();

    bool LineBlurOn => TimedScrollOn && !App.LowResources && RenderOptions.ProcessRenderMode != System.Windows.Interop.RenderMode.SoftwareOnly &&
                       (RenderCapability.Tier >> 16) >= 2;

    /// <summary>Eases every line toward being current (1) or not (0). Returns whether lines are scaled.</summary>
    bool StepLineActivity(double dt, bool intro)
    {
        var snap = App.Designs.Active.ReduceMotion;
        if (_lineActive.Count != _blocks.Count)
        {
            _lineActive.Clear();
        _lineBlur.Clear();
            for (var i = 0; i < _blocks.Count; i++) _lineActive.Add(!intro && i == _currentLine ? 1 : 0);
        }
        if (_lineBlur.Count != _blocks.Count)
        {
            _lineBlur.Clear();
            _lineBlurEffects.Clear();
            _lineGlows.Clear();
            for (var i = 0; i < _blocks.Count; i++)
            {
                _lineBlur.Add(0);
                _lineBlurEffects.Add(null);
                _lineGlows.Add(null);
            }
        }
        var k = snap || NoGlide ? 1 : 1 - Math.Exp(-dt / LineActivityTime);
        var blurStrength = DistanceBlurStrength;
        var blurOn = LineBlurOn && blurStrength > 0;
        var focus = Math.Max(_currentLine, 0);
        for (var i = 0; i < _lineActive.Count; i++)
        {
            var target = !intro && i == _currentLine ? 1.0 : 0.0;
            var a = _lineActive[i];
            if (a != target)
            {
                a += (target - a) * k;
                if (Math.Abs(target - a) < 0.002) a = target;
                _lineActive[i] = a;
            }

            var blurTarget = blurOn && !(i == _currentLine && !intro) ? Math.Min(MaxLineBlur, BlurPerLine * Math.Abs(i - focus)) * blurStrength : 0;
            var b = _lineBlur[i];
            if (b != blurTarget)
            {
                b += (blurTarget - b) * k;
                if (Math.Abs(blurTarget - b) < 0.02) b = blurTarget;
                _lineBlur[i] = b;
            }
        }
        var emphasis = TimedScrollOn;
        if (!emphasis && _linesScaled)
        {
            _linesScaled = false;
            for (var i = 0; i < _blocks.Count; i++)
            {
                _blocks[i].RenderTransform = null;
                _blocks[i].Effect = i == _currentLine ? CurrentLineGlow : null;
            }
        }
        _linesScaled |= emphasis;
        return emphasis;
    }

    bool _linesScaled;

    void ApplyLineEmphasis(int index, TextBlock block, double active)
    {
        // The glow of the beat follows how current a line is (it fades in on the new line and out on the old one instead of
        // switching at once, which showed as a flash at every verse change); the blur takes over where the glow
        // is gone. Neither effect jumps: each hands over while the other is still (nearly) invisible.
        if (index < _lineBlur.Count)
        {
            var shared = CurrentLineGlow as DropShadowEffect;
            var weight = shared is null ? 0 : Math.Clamp((active - 0.5) / 0.5, 0, 1);
            var radius = _lineBlur[index];
            if (weight > 0 && shared is not null)
            {
                var glow = _lineGlows[index] ??= new DropShadowEffect { ShadowDepth = 0, RenderingBias = RenderingBias.Performance };
                if (glow.Color != shared.Color) glow.Color = shared.Color;
                if (glow.BlurRadius != shared.BlurRadius) glow.BlurRadius = shared.BlurRadius;
                var opacity = shared.Opacity * weight;
                if (Math.Abs(glow.Opacity - opacity) > 0.002) glow.Opacity = opacity;
                if (!ReferenceEquals(block.Effect, glow)) block.Effect = glow;
            }
            else if (radius > 0)
            {
                var blur = _lineBlurEffects[index] ??= new BlurEffect { RenderingBias = RenderingBias.Performance };
                // Every change of radius makes WPF rebuild the blur: steps of an eighth of a pixel look the same.
                radius = Math.Round(radius * 8) / 8;
                if (Math.Abs(blur.Radius - radius) > 0.01) blur.Radius = radius;
                if (!ReferenceEquals(block.Effect, blur)) block.Effect = blur;
            }
            else if (block.Effect is not null)
            {
                block.Effect = null;
            }
        }
        var inactiveScale = InactiveScale;
        var scale = inactiveScale + (1 - inactiveScale) * active;
        if (block.RenderTransform is not ScaleTransform st)
        {
            st = new ScaleTransform();
            block.RenderTransform = st;
        }
        var originX = block.TextAlignment switch { TextAlignment.Left => 0.0, TextAlignment.Right => 1.0, _ => 0.5 };
        if (block.RenderTransformOrigin.X != originX) { block.RenderTransformOrigin = new Point(originX, 0.5); }
        if (Math.Abs(st.ScaleX - scale) > 0.0004) { st.ScaleX = st.ScaleY = scale; }
    }

    void OnHostResized()
    {
        if (!_isOpen) return;
        UpdateSettingsPanelSize();
        // During a size transition the reflow is deferred to the end so it doesn't
        // rebuild every block on every frame.
        if (_coverSizeAnimating) return;
        LayoutBlocks();
        _scrollOffset = CenterTarget();
        ScrollTransform.Y = _scrollOffset;
        _scrollInit = true;
        UpdateLightArtSize();
        if (_visualizerActive) UpdateVisualizerVeil(animate: false);
    }
}

