using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Glowline.Localization;
using Glowline.Models;

namespace Glowline;

/// <summary>
/// Glow Run, the easter egg behind three taps on the quick menu's logo: the Glowline mark runs
/// along a glowing line, and the music that is playing (through SoundSense) puts obstacles on the
/// coming beats. Up, Down, Left and Right clear the four kinds; double obstacles take two keys.
/// </summary>
public sealed class GlowRunWindow : Window
{
    static GlowRunWindow? _current;

    readonly GlowRun _game = new();
    readonly RunView _view;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly bool _soundSenseWasOn;
    double _clockOffset;
    bool _rendering;

    public static GlowRunWindow? Current => _current;

    GlowRunWindow(Color accent)
    {
        Title = "Glow Run";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x08, 0x08, 0x0A));
        ShowInTaskbar = false;
        _view = new RunView(this, Readable(accent));
        Content = _view;

        // The road is drawn from the music: SoundSense listens while the game is open, even when it is off.
        _soundSenseWasOn = App.SoundSenseOn;
        App.SoundSense?.SetEnabled(true);

        KeyDown += OnKey;
        Loaded += (_, __) => StartRendering();
        Closed += (_, __) =>
        {
            StopRendering();
            SaveBest();
            if (!_soundSenseWasOn) App.SoundSense?.SetEnabled(App.SoundSenseOn);
            if (ReferenceEquals(_current, this)) _current = null;
            Owner?.Activate();
        };
    }

    internal GlowRun Game => _game;
    internal double Now => _clockOffset + _clock.Elapsed.TotalSeconds;
    internal static bool ReduceMotion => App.Designs.Active.ReduceMotion || !SystemParameters.ClientAreaAnimation;
    internal int Best => Math.Max(App.Settings.Settings.GlowRunBest, _game.Score);

    /// <summary>Opens the game over <paramref name="owner"/>, filling the screen it is on.</summary>
    public static void Open(Window? owner, Color accent)
    {
        if (_current is { } open)
        {
            open.Activate();
            return;
        }
        var window = new GlowRunWindow(accent);
        if (owner is { IsVisible: true } && owner.WindowState != WindowState.Minimized)
        {
            window.Owner = owner;
            var screen = ScreenOf(owner);
            window.Left = screen.Left;
            window.Top = screen.Top;
            window.Width = screen.Width;
            window.Height = screen.Height;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.WindowState = WindowState.Maximized;
            window.Topmost = true;
        }
        _current = window;
        window.Show();
        window.Activate();
    }

    /// <summary>The bounds of the monitor the window is on, in device-independent units.</summary>
    static Rect ScreenOf(Window owner)
    {
        if (owner.WindowState == WindowState.Maximized || owner.WindowStyle == WindowStyle.None)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
            var screen = System.Windows.Forms.Screen.FromHandle(handle).Bounds;
            var dpi = VisualTreeHelper.GetDpi(owner);
            return new Rect(screen.Left / dpi.DpiScaleX, screen.Top / dpi.DpiScaleY,
                screen.Width / dpi.DpiScaleX, screen.Height / dpi.DpiScaleY);
        }
        return new Rect(owner.Left, owner.Top, owner.ActualWidth, owner.ActualHeight);
    }

    /// <summary>The cover's color, light enough to glow on black.</summary>
    static Color Readable(Color c)
    {
        var luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        if (c.A < 200 || luminance < 0.08) return Color.FromRgb(0xFF, 0x3B, 0x30);
        if (luminance < 0.45)
        {
            var k = 0.45 / Math.Max(luminance, 0.01);
            c = Color.FromRgb((byte)Math.Min(255, c.R * k), (byte)Math.Min(255, c.G * k), (byte)Math.Min(255, c.B * k));
        }
        return c;
    }

    void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e) => Step();

    void Step()
    {
        var now = Now;
        var before = _game.Phase;
        _game.Update(now, Music());
        if (before == RunPhase.Playing && _game.Phase == RunPhase.Over) SaveBest();
        _view.InvalidateVisual();
    }

    internal static RunMusic Music()
    {
        var sense = App.SoundSense;
        if (sense is null) return RunMusic.Silent;
        return new RunMusic(sense.Bpm, sense.SecondsSinceBeat, sense.BassLevel, sense.MidLevel, sense.TrebleLevel, sense.EnergyLevel);
    }

    void SaveBest()
    {
        if (_game.Score <= App.Settings.Settings.GlowRunBest) return;
        App.Settings.Settings.GlowRunBest = _game.Score;
        App.Settings.ScheduleSave();
    }

    static RunObstacle KeyOf(Key key) => key switch
    {
        Key.Up or Key.W => RunObstacle.Step,
        Key.Down or Key.S => RunObstacle.Gap,
        Key.Left or Key.A => RunObstacle.Spin,
        Key.Right or Key.D => RunObstacle.Ripple,
        _ => RunObstacle.None,
    };

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.IsRepeat) return;
        var obstacle = KeyOf(e.Key);
        var start = obstacle != RunObstacle.None || e.Key is Key.Enter or Key.Space;
        switch (_game.Phase)
        {
            case RunPhase.Ready when start:
            case RunPhase.Over when e.Key is Key.Enter or Key.Space && Now - _game.EndedAt > 0.8:
                _game.Start(Now);
                break;
            case RunPhase.Playing when obstacle != RunObstacle.None:
                _game.Press(obstacle, Now);
                _view.Pressed(obstacle, Now);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------
    // Snapshot support
    // ------------------------------------------------------------------

    /// <summary>Plays <paramref name="seconds"/> on a fake clock with a steady beat, clearing most obstacles.</summary>
    public void DebugPlay(double seconds, double missEvery = 7)
    {
        StopRendering();
        // The clock stands still from here on, so the picture shows exactly this moment.
        _clockOffset += _clock.Elapsed.TotalSeconds;
        _clock.Reset();
        if (_game.Phase != RunPhase.Playing) _game.Start(Now);
        var music = new RunMusic(112, 0, 0.6, 0.4, 0.3, 0.7);
        var beat = 60 / music.Bpm;
        var count = 0;
        var pressed = new HashSet<RunHazard>();
        for (var t = 0.0; t < seconds && _game.Phase == RunPhase.Playing; t += 1.0 / 60)
        {
            _clockOffset += 1.0 / 60;
            var now = Now;
            _game.Update(now, music with { SecondsSinceBeat = now % beat });
            foreach (var hazard in _game.Hazards)
            {
                if (hazard.Result != RunJudgement.None || pressed.Contains(hazard) || now < hazard.Time - 0.01) continue;
                pressed.Add(hazard);
                if (++count % missEvery == 0) continue;
                foreach (var kind in new[] { RunObstacle.Step, RunObstacle.Gap, RunObstacle.Spin, RunObstacle.Ripple })
                    if ((hazard.Kind & kind) != 0)
                    {
                        _game.Press(kind, now);
                        _view.Pressed(kind, now);
                    }
            }
        }
        _view.InvalidateVisual();
    }

    /// <summary>Ends the run, as if every bar was lost.</summary>
    public void DebugLose()
    {
        DebugPlay(400, missEvery: 1);
    }

    // ------------------------------------------------------------------
    // Drawing
    // ------------------------------------------------------------------

    sealed class RunView : FrameworkElement
    {
        static readonly Color Ink = Color.FromRgb(0xF5, 0xF5, 0xF7);
        static readonly Color Muted = Color.FromRgb(0x98, 0x98, 0x9D);
        static readonly Color Red = Color.FromRgb(0xFF, 0x45, 0x3A);
        static readonly Typeface Regular = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        static readonly Typeface Bold = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Typeface Symbols = new(new FontFamily("Segoe UI Symbol, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        readonly GlowRunWindow _owner;
        readonly Color _accent;
        readonly Pen _glowPen;
        readonly Pen _linePen;
        readonly Pen _missPen;
        readonly float[] _bands = new float[Glowline.Models.SpectrumAnalyzer.Bands];
        double _pressedAt = double.NegativeInfinity;

        public RunView(GlowRunWindow owner, Color accent)
        {
            _owner = owner;
            _accent = accent;
            _glowPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x55, accent.R, accent.G, accent.B)), 9) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
            _linePen = Freeze(new Pen(new SolidColorBrush(Ink), 2.6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
            _missPen = Freeze(new Pen(new SolidColorBrush(Red), 2.6) { LineJoin = PenLineJoin.Round });
            Focusable = false;
        }

        static Pen Freeze(Pen pen)
        {
            pen.Freeze();
            return pen;
        }

        public void Pressed(RunObstacle kind, double now) => _pressedAt = now;

        double Scale => Math.Clamp(Math.Min(ActualWidth / 1280, ActualHeight / 720), 0.6, 2.2);

        protected override void OnRender(DrawingContext dc)
        {
            var width = ActualWidth;
            var height = ActualHeight;
            if (width < 10 || height < 10) return;
            var game = _owner.Game;
            var now = _owner.Now;
            var scale = Scale;
            var calm = ReduceMotion;
            var sense = App.SoundSense;
            var beat = calm ? 0 : sense?.Beat ?? 0;
            var energy = sense?.EnergyLevel ?? 0;

            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x08, 0x08, 0x0A)), null, new Rect(0, 0, width, height));
            // A low glow of the cover's color that breathes with the beat.
            var glow = new RadialGradientBrush(
                Color.FromArgb((byte)(40 + 50 * beat), _accent.R, _accent.G, _accent.B), Color.FromArgb(0, _accent.R, _accent.G, _accent.B))
            {
                Center = new Point(0.5, 1.05), GradientOrigin = new Point(0.5, 1.05), RadiusX = 0.75, RadiusY = 0.7,
            };
            dc.DrawRectangle(glow, null, new Rect(0, 0, width, height));

            var lineY = height * 0.6;
            var runnerX = width * 0.22;
            var speed = (width - runnerX + 80 * scale) / GlowRun.LeadSeconds;
            var shake = !calm && game.LastJudgement == RunJudgement.Miss && now - game.LastJudgementAt < 0.25
                ? Math.Sin((now - game.LastJudgementAt) * 90) * 6 * scale * (1 - (now - game.LastJudgementAt) / 0.25)
                : 0;
            dc.PushTransform(new TranslateTransform(shake, 0));

            if (sense is not null && !calm) sense.CopyBands(_bands);
            DrawRoad(dc, game, now, width, lineY, runnerX, speed, scale, calm, energy);
            DrawRunner(dc, game, now, runnerX, lineY, scale, beat, calm);
            dc.Pop();

            DrawHud(dc, game, now, width, height, scale, lineY, runnerX);
        }

        /// <summary>How far the line is pushed up (negative) at <paramref name="x"/>, and whether it is open there.</summary>
        double Offset(GlowRun game, double now, double x, double runnerX, double speed, double scale, out bool open)
        {
            open = false;
            var offset = 0.0;
            foreach (var hazard in game.Hazards)
            {
                var center = runnerX + (hazard.Time - now) * speed;
                var dx = x - center;
                if (Math.Abs(dx) > 60 * scale) continue;
                // A cleared obstacle flattens out as the runner goes past it.
                var fade = hazard.Result is RunJudgement.Perfect or RunJudgement.Good
                    ? Math.Clamp(1 - (now - hazard.ResultAt) / 0.22, 0, 1)
                    : 1;
                if (fade <= 0) continue;
                var size = (0.85 + 0.3 * hazard.Strength) * fade;
                if ((hazard.Kind & RunObstacle.Step) != 0)
                {
                    var half = 26 * scale;
                    var edge = 7 * scale;
                    var t = Math.Clamp((half + edge - Math.Abs(dx)) / edge, 0, 1);
                    offset -= 40 * scale * size * t * t * (3 - 2 * t);
                }
                if ((hazard.Kind & RunObstacle.Ripple) != 0 && Math.Abs(dx) < 44 * scale)
                {
                    var envelope = Math.Cos(dx / (44 * scale) * Math.PI / 2);
                    offset += Math.Sin(dx / (44 * scale) * Math.PI * 3) * 15 * scale * size * envelope;
                }
                if ((hazard.Kind & RunObstacle.Gap) != 0 && Math.Abs(dx) < 24 * scale * Math.Max(fade, 0.01) && fade > 0.05)
                    open = true;
            }
            return offset;
        }

        void DrawRoad(DrawingContext dc, GlowRun game, double now, double width, double lineY, double runnerX, double speed,
            double scale, bool calm, double energy)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var started = false;
                var step = 3.0;
                for (var x = -10.0; x <= width + 10; x += step)
                {
                    var y = lineY + Offset(game, now, x, runnerX, speed, scale, out var open);
                    // Ahead of the runner the line trembles with the music.
                    if (!calm && x > runnerX + 30 * scale)
                    {
                        var band = _bands[Math.Clamp((int)((x - runnerX) / (width - runnerX) * _bands.Length), 0, _bands.Length - 1)];
                        y += Math.Sin(x * 0.11 + now * 14) * 2.2 * band * scale * Math.Clamp((x - runnerX) / (200 * scale), 0, 1);
                    }
                    if (open)
                    {
                        started = false;
                        continue;
                    }
                    if (!started)
                    {
                        g.BeginFigure(new Point(x, y), false, false);
                        started = true;
                    }
                    else
                    {
                        g.LineTo(new Point(x, y), true, false);
                    }
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, _glowPen, geometry);
            dc.DrawGeometry(null, _linePen, geometry);

            var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var hazard in game.Hazards)
            {
                var center = runnerX + (hazard.Time - now) * speed;
                if (center < -80 * scale || center > width + 80 * scale) continue;
                var cleared = hazard.Result is RunJudgement.Perfect or RunJudgement.Good;
                var fade = cleared ? Math.Clamp(1 - (now - hazard.ResultAt) / 0.22, 0, 1) : 1;
                var missed = hazard.Result == RunJudgement.Miss;

                if ((hazard.Kind & RunObstacle.Spin) != 0 && fade > 0)
                {
                    var radius = 24 * scale * (0.85 + 0.3 * hazard.Strength) * fade;
                    var ring = new Point(center, lineY - radius - ((hazard.Kind & RunObstacle.Step) != 0 ? 40 * scale : 0));
                    dc.DrawEllipse(null, _glowPen, ring, radius, radius);
                    dc.DrawEllipse(null, missed ? _missPen : _linePen, ring, radius, radius);
                }
                if ((hazard.Kind & RunObstacle.Gap) != 0 && fade > 0.05)
                {
                    var half = 24 * scale * fade;
                    var pen = missed ? _missPen : _linePen;
                    dc.DrawLine(pen, new Point(center - half, lineY), new Point(center - half + 4 * scale, lineY + 16 * scale));
                    dc.DrawLine(pen, new Point(center + half, lineY), new Point(center + half - 4 * scale, lineY + 16 * scale));
                }
                if (missed && (hazard.Kind & (RunObstacle.Step | RunObstacle.Ripple)) != 0)
                {
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x60, Red.R, Red.G, Red.B)), null,
                        new Point(center, lineY - 14 * scale), 22 * scale, 22 * scale);
                }

                // The keys to press, quiet, under each obstacle that is still to come.
                if (hazard.Result == RunJudgement.None)
                {
                    var hint = Arrows(hazard.Kind);
                    var opacity = Math.Clamp((center - runnerX) / (160 * scale), 0.25, 0.7);
                    var text = Text(hint, Symbols, 17 * scale, Color.FromArgb((byte)(255 * opacity), Muted.R, Muted.G, Muted.B), dip);
                    dc.DrawText(text, new Point(center - text.Width / 2, lineY + 26 * scale));
                }

                if (cleared && now >= hazard.ResultAt && now - hazard.ResultAt < 0.4 && !ReduceMotion)
                {
                    // A few sparks where it was cleared.
                    var p = (now - hazard.ResultAt) / 0.4;
                    var brush = new SolidColorBrush(Color.FromArgb((byte)(255 * (1 - p)), _accent.R, _accent.G, _accent.B));
                    for (var i = 0; i < 6; i++)
                    {
                        var angle = -Math.PI * (0.15 + 0.7 * i / 5.0);
                        var distance = (12 + 46 * p) * scale;
                        dc.DrawEllipse(brush, null, new Point(center + Math.Cos(angle) * distance, lineY - 10 * scale + Math.Sin(angle) * distance),
                            2.4 * scale, 2.4 * scale);
                    }
                }
            }
        }

        static string Arrows(RunObstacle kind)
        {
            var parts = new List<string>();
            if ((kind & RunObstacle.Step) != 0) parts.Add("↑");
            if ((kind & RunObstacle.Gap) != 0) parts.Add("↓");
            if ((kind & RunObstacle.Spin) != 0) parts.Add("←");
            if ((kind & RunObstacle.Ripple) != 0) parts.Add("→");
            return string.Join(" ", parts);
        }

        /// <summary>The runner: the five bars of the Glowline mark, one for each bar of life left.</summary>
        void DrawRunner(DrawingContext dc, GlowRun game, double now, double x, double lineY, double scale, double beat, bool calm)
        {
            var hop = 0.0;
            if (game.LastJudgement is RunJudgement.Perfect or RunJudgement.Good && now - game.LastJudgementAt < 0.32)
            {
                var p = (now - game.LastJudgementAt) / 0.32;
                hop = Math.Sin(p * Math.PI) * (game.LastJudgement == RunJudgement.Perfect ? 34 : 24) * scale;
            }
            var hurt = game.LastJudgement == RunJudgement.Miss && now - game.LastJudgementAt < 0.4;
            var lean = !calm && now - _pressedAt < 0.12 ? 3 * scale : 0;
            double[] heights = { 14, 26, 38, 26, 14 };
            // Bars go from the outside in, the red one last.
            int[] lostOrder = { 0, 4, 1, 3, 2 };
            var lost = GlowRun.MaxHealth - game.Health;
            var barWidth = 5.5 * scale;
            var gap = 3.2 * scale;
            var total = 5 * barWidth + 4 * gap;
            var left = x - total / 2 + lean;
            var running = game.Phase == RunPhase.Playing && !calm;
            for (var i = 0; i < 5; i++)
            {
                var gone = Array.IndexOf(lostOrder, i) < lost;
                // While running, each bar steps a little after the one before it.
                var stride = running ? Math.Sin(now * 14 - i * 0.9) * 0.12 : 0;
                var h = heights[i] * scale * (1 + 0.18 * beat + stride);
                var rect = new Rect(left + i * (barWidth + gap), lineY - h - 4 * scale - hop, barWidth, h);
                Color color = i == 2 ? Color.FromRgb(0xFF, 0x3B, 0x30) : Ink;
                if (hurt) color = Red;
                if (gone)
                {
                    var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x50, Muted.R, Muted.G, Muted.B)), 1);
                    dc.DrawRoundedRectangle(null, pen, rect, 1.5 * scale, 1.5 * scale);
                }
                else
                {
                    dc.DrawRoundedRectangle(new SolidColorBrush(color), null, rect, 1.5 * scale, 1.5 * scale);
                }
            }
        }

        void DrawHud(DrawingContext dc, GlowRun game, double now, double width, double height, double scale, double lineY, double runnerX)
        {
            var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var margin = 40 * scale;

            if (game.Phase != RunPhase.Ready)
            {
                var score = Text(game.Score.ToString("N0", CultureInfo.CurrentCulture), Bold, 34 * scale, Ink, dip);
                dc.DrawText(score, new Point(margin, margin));
                if (game.Combo >= 2)
                {
                    var combo = Text(Loc.F("RunCombo", game.Combo), Regular, 15 * scale, Muted, dip);
                    dc.DrawText(combo, new Point(margin, margin + score.Height));
                }
            }

            var status = game.FollowingMusic || (game.Phase == RunPhase.Ready && GlowRunWindow.Music().HasBeat)
                ? Loc.F("RunBpm", Math.Round(game.Phase == RunPhase.Ready ? GlowRunWindow.Music().Bpm : game.Bpm))
                : Loc.T("RunWaiting");
            var statusText = Text(status, Regular, 14 * scale, Muted, dip);
            statusText.TextAlignment = TextAlignment.Right;
            statusText.MaxTextWidth = width * 0.45;
            dc.DrawText(statusText, new Point(width - margin - statusText.MaxTextWidth, margin + 8 * scale));

            if (game.Phase == RunPhase.Playing && game.LastJudgement != RunJudgement.None && now - game.LastJudgementAt < 0.6)
            {
                var p = (now - game.LastJudgementAt) / 0.6;
                var (key, color) = game.LastJudgement switch
                {
                    RunJudgement.Perfect => ("RunPerfect", _accent),
                    RunJudgement.Good => ("RunGood", Ink),
                    _ => ("RunMiss", Red),
                };
                var text = Text(Loc.T(key), Bold, 18 * scale, Color.FromArgb((byte)(255 * (1 - p * p)), color.R, color.G, color.B), dip);
                dc.DrawText(text, new Point(runnerX - text.Width / 2, lineY - 118 * scale - 14 * scale * p));
            }

            // The keys, always at the bottom.
            var legend = Text($"↑ {Loc.T("RunStep")}    ↓ {Loc.T("RunGap")}    ← {Loc.T("RunSpin")}    → {Loc.T("RunRipple")}    ·    {Loc.T("RunExit")}",
                Regular, 13 * scale, Muted, dip);
            dc.DrawText(legend, new Point((width - legend.Width) / 2, height - margin - legend.Height));

            if (game.Phase == RunPhase.Ready)
            {
                Card(dc, width, height, scale, dip, "Glow Run", Loc.T("RunHint"), Loc.T("RunStart"), null);
            }
            else if (game.Phase == RunPhase.Over)
            {
                var best = _owner.Best;
                var lines = Loc.F("RunScore", game.Score.ToString("N0", CultureInfo.CurrentCulture)) + "   ·   " +
                            Loc.F("RunBest", best.ToString("N0", CultureInfo.CurrentCulture)) + "   ·   " +
                            Loc.F("RunBestCombo", game.BestCombo);
                Card(dc, width, height, scale, dip, Loc.T("RunOver"), lines, Loc.T("RunAgain"), null);
            }
        }

        void Card(DrawingContext dc, double width, double height, double scale, double dip, string title, string body, string action, string? extra)
        {
            var titleText = Text(title, Bold, 44 * scale, Ink, dip);
            var bodyText = Text(body, Regular, 16 * scale, Muted, dip);
            bodyText.MaxTextWidth = Math.Min(560 * scale, width - 80 * scale);
            bodyText.TextAlignment = TextAlignment.Center;
            var actionText = Text(action, Bold, 15 * scale, _accent, dip);
            var top = height * 0.2;
            dc.DrawText(titleText, new Point((width - titleText.Width) / 2, top));
            dc.DrawText(bodyText, new Point((width - bodyText.MaxTextWidth) / 2, top + titleText.Height + 10 * scale));
            dc.DrawText(actionText, new Point((width - actionText.Width) / 2, top + titleText.Height + bodyText.Height + 28 * scale));
        }

        static FormattedText Text(string text, Typeface face, double size, Color color, double dip) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, new SolidColorBrush(color), dip);
    }
}
