using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

/// <summary>
/// Glow Run, the easter egg behind three taps on the quick menu's logo, drawn as thin vector
/// lines on black. Glim, a small one-eyed creature with a glowing antenna, walks along a line that
/// the desktop's sound bends into obstacles; Up, Down, Left and Right clear the four kinds.
/// Its sounds are made in code (<see cref="GlowRunSound"/>) and have their own volume.
/// </summary>
public sealed class GlowRunWindow : Window
{
    static GlowRunWindow? _current;

    readonly GlowRun _game = new();
    readonly RunView _view;
    readonly VolumeLine _volumeLine;
    readonly GlowRunSound _sound;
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
        Background = Brushes.Black;
        ShowInTaskbar = false;

        _sound = new GlowRunSound(App.Settings.Settings.GlowRunVolume);
        _view = new RunView(this, Readable(accent));
        _volumeLine = new VolumeLine(App.Settings.Settings.GlowRunVolume)
        {
            Width = 190,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 36, 26),
            ToolTip = Loc.T("RunVolume"),
        };
        System.Windows.Automation.AutomationProperties.SetName(_volumeLine, Loc.T("RunVolume"));
        _volumeLine.ValueChanged += value =>
        {
            _sound.Volume = value;
            App.Settings.Settings.GlowRunVolume = Math.Round(value, 2);
            App.Settings.ScheduleSave();
        };
        // Let go of the volume and it plays a chime at the new level.
        _volumeLine.Released += () => Cue(RunCue.Good);
        var layout = new Grid();
        layout.Children.Add(_view);
        layout.Children.Add(_volumeLine);
        Content = layout;

        // The road is made from the desktop's sound: SoundSense listens while the game is open, even when it is off.
        _soundSenseWasOn = App.SoundSenseOn;
        App.SoundSense?.SetEnabled(true);

        // Preview: the keys are the game's whatever has focus inside the window.
        PreviewKeyDown += OnKey;
        Loaded += (_, __) =>
        {
            StartRendering();
            Keyboard.Focus(this);
        };
        // After switching away and back, the window must hold the keyboard again or the keys go nowhere.
        Activated += (_, __) => Keyboard.Focus(this);
        Closed += (_, __) =>
        {
            StopRendering();
            SaveBest();
            _sound.Dispose();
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
        // The tap on the logo that opened the game is still being handled and can win the focus back
        // from a window activated this early: ask again once the app is idle.
        window.Dispatcher.BeginInvoke(new Action(window.TakeFocus), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    void TakeFocus()
    {
        if (!IsVisible) return;
        if (!IsActive) Activate();
        Keyboard.Focus(this);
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

    /// <summary>The cover's color, light enough to glow on black (Glim's antenna and the sparks).</summary>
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

    void OnFrame(object? sender, EventArgs e)
    {
        var now = Now;
        _game.Update(now, Music());
        PlayCues();
        if (_game.Phase == RunPhase.Over) SaveBest();
        _view.InvalidateVisual();
    }

    void PlayCues()
    {
        foreach (var cue in _game.TakeCues()) Cue(cue);
    }

    void Cue(RunCue cue)
    {
        var length = _sound.Play(cue);
        // The game's sounds come back through the desktop: don't let them make obstacles.
        if (length > 0) _game.QuietUntil = Math.Max(_game.QuietUntil, Now + length + 0.15);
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

    /// <summary>The game clock at the moment the key went down, from the input event's own timestamp.</summary>
    double PressTime(KeyEventArgs e)
    {
        var late = unchecked(Environment.TickCount - e.Timestamp) / 1000.0;
        return Now - Math.Clamp(late, 0, 0.15);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.IsRepeat) return;
        if (e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
        {
            _volumeLine.Nudge(e.Key is Key.OemPlus or Key.Add ? 0.1 : -0.1);
            e.Handled = true;
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var obstacle = KeyOf(key);
        var start = obstacle != RunObstacle.None || key is Key.Enter or Key.Space;
        switch (_game.Phase)
        {
            case RunPhase.Ready when start:
            case RunPhase.Over when key is Key.Enter or Key.Space && Now - _game.EndedAt > 0.8:
                _game.Start(Now);
                PlayCues();
                break;
            case RunPhase.Playing when obstacle != RunObstacle.None:
                // Judged when the key went down, not when this handler got to run (a busy frame can delay it).
                var pressedAt = PressTime(e);
                _game.Press(obstacle, pressedAt);
                _view.Pressed(pressedAt);
                PlayCues();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------
    // Snapshot support
    // ------------------------------------------------------------------

    /// <summary>Plays <paramref name="seconds"/> on a stopped clock with a steady beat, clearing most obstacles.</summary>
    public void DebugPlay(double seconds, double missEvery = 12)
    {
        StopRendering();
        // The clock stands still from here on, so the picture shows exactly this moment.
        _clockOffset += _clock.Elapsed.TotalSeconds;
        _clock.Reset();
        if (_game.Phase != RunPhase.Playing) _game.Start(Now);
        var beat = 60 / 112.0;
        var count = 0;
        var pressed = new Dictionary<RunHazard, RunObstacle>();
        var skipped = new HashSet<RunHazard>();
        for (var t = 0.0; t < seconds && _game.Phase == RunPhase.Playing; t += 1.0 / 60)
        {
            _clockOffset += 1.0 / 60;
            var now = Now;
            // A beat in the bass, a voice every two bars, a sharp high now and then.
            var bar = now % (beat * 8);
            var mid = bar < beat * 0.3 ? 0.85 : 0.2;
            var treble = now % (beat * 3) < 0.05 ? 0.9 : 0.15;
            _game.Update(now, new RunMusic(112, now % beat, 0.6, mid, treble, 0.7));
            _game.TakeCues();
            foreach (var hazard in _game.Hazards)
            {
                if (hazard.Result != RunJudgement.None || skipped.Contains(hazard) || now < hazard.Time - 0.01) continue;
                if (!pressed.ContainsKey(hazard) && ++count % missEvery == 0)
                {
                    skipped.Add(hazard);
                    continue;
                }
                // A double can be merged in after its first key, so press whatever it still needs.
                pressed.TryGetValue(hazard, out var done);
                foreach (var kind in new[] { RunObstacle.Step, RunObstacle.Gap, RunObstacle.Spin, RunObstacle.Ripple })
                    if ((hazard.Kind & kind) != 0 && (done & kind) == 0 && hazard.Result == RunJudgement.None)
                    {
                        done |= kind;
                        _game.Press(kind, now);
                        _view.Pressed(now);
                    }
                pressed[hazard] = done;
            }
        }
        _game.TakeCues();
        _view.InvalidateVisual();
    }

    /// <summary>Ends the run, as if every life was lost.</summary>
    public void DebugLose() => DebugPlay(400, missEvery: 1);

    // ------------------------------------------------------------------
    // The game's volume: a thin line with a diamond, in the same drawing style
    // ------------------------------------------------------------------

    sealed class VolumeLine : FrameworkElement
    {
        static readonly Pen Line = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)), 1.6));
        static readonly Pen Faint = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0xF5, 0xF5, 0xF7)), 1.2));
        double _value;
        bool _dragging;

        public VolumeLine(double value)
        {
            _value = Math.Clamp(value, 0, 1);
            Focusable = false;
            Cursor = Cursors.Hand;
        }

        public event Action<double>? ValueChanged;
        public event Action? Released;

        const double TrackLeft = 34;

        public void Nudge(double delta)
        {
            Set(_value + delta);
            Released?.Invoke();
        }

        void Set(double value)
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _value) < 1e-4) return;
            _value = value;
            ValueChanged?.Invoke(value);
            InvalidateVisual();
        }

        void SetFromPoint(Point p) => Set((p.X - TrackLeft) / Math.Max(1, ActualWidth - TrackLeft - 8));

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            _dragging = CaptureMouse();
            SetFromPoint(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) SetFromPoint(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            Released?.Invoke();
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            Nudge(e.Delta > 0 ? 0.05 : -0.05);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var mid = ActualHeight / 2;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            // The speaker, then one, two or three waves for the level.
            var speaker = new StreamGeometry();
            using (var g = speaker.Open())
            {
                g.BeginFigure(new Point(4, mid - 4), true, true);
                g.LineTo(new Point(9, mid - 4), true, false);
                g.LineTo(new Point(15, mid - 9), true, false);
                g.LineTo(new Point(15, mid + 9), true, false);
                g.LineTo(new Point(9, mid + 4), true, false);
                g.LineTo(new Point(4, mid + 4), true, false);
            }
            speaker.Freeze();
            dc.DrawGeometry(null, Line, speaker);
            if (_value < 0.005)
            {
                dc.DrawLine(Line, new Point(19, mid - 4), new Point(26, mid + 4));
                dc.DrawLine(Line, new Point(26, mid - 4), new Point(19, mid + 4));
            }
            else
            {
                var waves = _value < 0.34 ? 1 : _value < 0.67 ? 2 : 3;
                for (var i = 0; i < waves; i++)
                {
                    var r = 4 + i * 4;
                    dc.DrawLine(Line, new Point(17 + i * 4, mid - r * 0.8), new Point(19 + i * 4, mid));
                    dc.DrawLine(Line, new Point(19 + i * 4, mid), new Point(17 + i * 4, mid + r * 0.8));
                }
            }
            var right = ActualWidth - 8;
            var x = TrackLeft + (right - TrackLeft) * _value;
            dc.DrawLine(Faint, new Point(x, mid), new Point(right, mid));
            dc.DrawLine(Line, new Point(TrackLeft, mid), new Point(x, mid));
            var diamond = new StreamGeometry();
            using (var g = diamond.Open())
            {
                g.BeginFigure(new Point(x, mid - 7), true, true);
                g.LineTo(new Point(x + 7, mid), true, false);
                g.LineTo(new Point(x, mid + 7), true, false);
                g.LineTo(new Point(x - 7, mid), true, false);
            }
            diamond.Freeze();
            dc.DrawGeometry(Brushes.Black, Line, diamond);
        }

        static Pen Frozen(Pen pen)
        {
            pen.Freeze();
            return pen;
        }
    }

    // ------------------------------------------------------------------
    // Drawing
    // ------------------------------------------------------------------

    sealed class RunView : FrameworkElement
    {
        static readonly Color Ink = Color.FromRgb(0xF5, 0xF5, 0xF7);
        static readonly Color Muted = Color.FromRgb(0x8E, 0x8E, 0x93);
        static readonly Color Red = Color.FromRgb(0xFF, 0x45, 0x3A);
        static readonly FontFamily Face = new("Bahnschrift, Segoe UI");
        static readonly Typeface Light = new(Face, FontStyles.Normal, FontWeights.Light, FontStretches.Normal);
        static readonly Typeface Regular = new(Face, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        static readonly Typeface Heavy = new(Face, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        readonly GlowRunWindow _owner;
        readonly Color _accent;
        readonly Pen _ink;
        readonly Pen _thin;
        readonly Pen _red;
        readonly Pen _accentPen;
        readonly float[] _bands = new float[SpectrumAnalyzer.Bands];
        double _pressedAt = double.NegativeInfinity;
        double _scale = 1;

        public RunView(GlowRunWindow owner, Color accent)
        {
            _owner = owner;
            _accent = accent;
            _ink = Pen(Ink, 2);
            _thin = Pen(Color.FromArgb(0x99, Ink.R, Ink.G, Ink.B), 1.3);
            _red = Pen(Red, 2);
            _accentPen = Pen(accent, 1.6);
            Focusable = false;
        }

        static Pen Pen(Color color, double width)
        {
            var pen = new Pen(new SolidColorBrush(color), width) { LineJoin = PenLineJoin.Miter, MiterLimit = 4, StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
            pen.Freeze();
            return pen;
        }

        public void Pressed(double now) => _pressedAt = now;

        double _stride;
        double _strideAt = double.NaN;

        /// <summary>Glim takes one step per beat: the phase is added up frame by frame so a tempo change never makes a jump.</summary>
        double StridePhase(GlowRun game, double now)
        {
            var dt = double.IsNaN(_strideAt) ? 0 : Math.Clamp(now - _strideAt, 0, 0.1);
            _strideAt = now;
            // The legs' phase turns half a circle per step; the game's period is a beat (a longer one when the song is fast).
            _stride += dt * Math.PI / Math.Max(0.2, 60 / game.Bpm);
            return _stride;
        }

        /// <summary>Vector screens redraw a little unevenly: each point shivers, twelve times a second.</summary>
        double Shiver(double x, double y, double now, int salt)
        {
            if (ReduceMotion) return 0;
            var frame = Math.Floor(now * 12);
            var h = Math.Sin(x * 12.9898 + y * 78.233 + frame * 37.719 + salt * 4.1) * 43758.5453;
            return (h - Math.Floor(h) - 0.5) * 1.2 * _scale;
        }

        Point P(double x, double y, double now, int salt = 0) =>
            new(x + Shiver(x, y, now, salt), y + Shiver(y, x, now, salt + 1));

        protected override void OnRender(DrawingContext dc)
        {
            var width = ActualWidth;
            var height = ActualHeight;
            if (width < 10 || height < 10) return;
            _scale = Math.Clamp(Math.Min(width / 1280, height / 720), 0.6, 2.2);
            var game = _owner.Game;
            var now = _owner.Now;
            var calm = ReduceMotion;
            var sense = App.SoundSense;
            if (sense is not null && !calm) sense.CopyBands(_bands);

            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));

            var lineY = height * 0.62;
            var runnerX = width * 0.2;
            var speed = (width - runnerX + 80 * _scale) / game.Lead;
            var shake = !calm && game.LastJudgement == RunJudgement.Miss && now - game.LastJudgementAt < 0.25
                ? Math.Sin((now - game.LastJudgementAt) * 90) * 5 * _scale * (1 - (now - game.LastJudgementAt) / 0.25)
                : 0;
            dc.PushTransform(new TranslateTransform(shake, 0));
            DrawSky(dc, game, now, lineY, runnerX, speed);
            DrawRoad(dc, game, now, width, lineY, runnerX, speed);
            DrawGlim(dc, game, now, runnerX, lineY);
            dc.Pop();
            DrawHud(dc, game, now, width, height, lineY, runnerX);
        }

        // ---------------- the road ----------------

        /// <summary>How far the line is pushed up (negative) at <paramref name="x"/>, and whether it is open there.</summary>
        double Offset(GlowRun game, double now, double x, double runnerX, double speed, out bool open)
        {
            open = false;
            var offset = 0.0;
            var s = _scale;
            foreach (var hazard in game.Hazards)
            {
                var center = runnerX + (hazard.Time - now) * speed;
                var dx = x - center;
                if (Math.Abs(dx) > 70 * s) continue;
                var fade = Fade(hazard, now);
                if (fade <= 0) continue;
                var size = (0.8 + 0.4 * hazard.Strength) * fade;
                if ((hazard.Kind & RunObstacle.Step) != 0 && Math.Abs(dx) <= 30 * s)
                    offset -= 46 * s * size;
                if ((hazard.Kind & RunObstacle.Ripple) != 0 && Math.Abs(dx) < 48 * s)
                {
                    // A zigzag: four sharp teeth.
                    var u = (dx + 48 * s) / (96 * s) * 4;
                    var tooth = 1 - 2 * Math.Abs(u - Math.Floor(u) - 0.5) * 2;
                    offset += tooth * 17 * s * size;
                }
                if ((hazard.Kind & RunObstacle.Gap) != 0 && Math.Abs(dx) < 26 * s * fade && fade > 0.05)
                    open = true;
            }
            return offset;
        }

        /// <summary>A cleared obstacle folds flat as the runner goes over it.</summary>
        static double Fade(RunHazard hazard, double now) =>
            hazard.Result is RunJudgement.Perfect or RunJudgement.Good
                ? Math.Clamp(1 - (now - hazard.ResultAt) / 0.2, 0, 1)
                : 1;

        void DrawRoad(DrawingContext dc, GlowRun game, double now, double width, double lineY, double runnerX, double speed)
        {
            var s = _scale;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var started = false;
                var step = 7.0 * s;
                // The points sit on a grid that moves with the road, so the corners don't swim.
                var shift = (now * speed) % step;
                for (var x = -step - shift; x <= width + step; x += step)
                {
                    var y = lineY + Offset(game, now, x, runnerX, speed, out var open);
                    var hazardEdge = false;
                    // Ahead of the runner the line shivers with the desktop's sound.
                    if (!ReduceMotion && x > runnerX + 30 * s)
                    {
                        var band = _bands[Math.Clamp((int)((x - runnerX) / (width - runnerX) * _bands.Length), 0, _bands.Length - 1)];
                        // A soft swell, never sharp enough to pass for an obstacle.
                        y += Math.Sin((x + now * speed) * 0.035 + now * 5) * 3 * band * s;
                    }
                    if (open)
                    {
                        started = false;
                        continue;
                    }
                    // Steps get exact vertical sides.
                    foreach (var hazard in game.Hazards)
                    {
                        if ((hazard.Kind & RunObstacle.Step) == 0 || Fade(hazard, now) <= 0) continue;
                        var center = runnerX + (hazard.Time - now) * speed;
                        foreach (var side in new[] { center - 30 * s, center + 30 * s })
                            if (side > x - step && side <= x && started)
                            {
                                var before = lineY + Offset(game, now, side - 0.5, runnerX, speed, out _);
                                var after = lineY + Offset(game, now, side + 0.5, runnerX, speed, out _);
                                g.LineTo(P(side, before, now), true, false);
                                g.LineTo(P(side, after, now), true, false);
                                hazardEdge = true;
                            }
                    }
                    var point = P(x, y, now);
                    if (!started)
                    {
                        g.BeginFigure(point, false, false);
                        started = true;
                    }
                    else
                    {
                        g.LineTo(point, true, !hazardEdge);
                    }
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, _ink, geometry);

            foreach (var hazard in game.Hazards)
            {
                var center = runnerX + (hazard.Time - now) * speed;
                if (center < -90 * s || center > width + 90 * s) continue;
                var fade = Fade(hazard, now);
                var missed = hazard.Result == RunJudgement.Miss;
                var pen = missed ? _red : _ink;

                if ((hazard.Kind & RunObstacle.Spin) != 0 && fade > 0)
                {
                    // A ring of straight sides the line climbs around.
                    var radius = 30 * s * (0.8 + 0.4 * hazard.Strength) * fade;
                    var lift = (hazard.Kind & RunObstacle.Step) != 0 ? 46 * s : 0;
                    var cy = lineY - lift - radius;
                    var ring = new StreamGeometry();
                    using (var g = ring.Open())
                    {
                        const int sides = 13;
                        for (var i = 0; i <= sides; i++)
                        {
                            var a = Math.PI / 2 + i * 2 * Math.PI / sides;
                            var p = P(center + Math.Cos(a) * radius, cy + Math.Sin(a) * radius, now, 3);
                            if (i == 0) g.BeginFigure(p, false, false);
                            else g.LineTo(p, true, false);
                        }
                    }
                    ring.Freeze();
                    dc.DrawGeometry(null, pen, ring);
                }
                if ((hazard.Kind & RunObstacle.Gap) != 0 && fade > 0.05)
                {
                    // The ends of the line bend down into the hole.
                    var half = 26 * s * fade;
                    dc.DrawLine(pen, P(center - half, lineY, now, 5), P(center - half + 7 * s, lineY + 24 * s, now, 6));
                    dc.DrawLine(pen, P(center + half, lineY, now, 7), P(center + half - 7 * s, lineY + 24 * s, now, 8));
                }
                if (missed && (hazard.Kind & (RunObstacle.Step | RunObstacle.Ripple)) != 0)
                {
                    // Redraw the bent part in red.
                    var bent = new StreamGeometry();
                    using (var g = bent.Open())
                    {
                        var first = true;
                        for (var x = center - 50 * s; x <= center + 50 * s; x += 3 * s)
                        {
                            var p = new Point(x, lineY + Offset(game, now, x, runnerX, speed, out _));
                            if (first) g.BeginFigure(p, false, false);
                            else g.LineTo(p, true, false);
                            first = false;
                        }
                    }
                    bent.Freeze();
                    dc.DrawGeometry(null, _red, bent);
                }

                // The key to press, as a small vector arrow under each obstacle still to come.
                if (hazard.Result == RunJudgement.None && center > runnerX + 20 * s)
                {
                    var keys = new List<RunObstacle>();
                    foreach (var kind in new[] { RunObstacle.Step, RunObstacle.Gap, RunObstacle.Spin, RunObstacle.Ripple })
                        if ((hazard.Kind & kind) != 0) keys.Add(kind);
                    var opacity = Math.Clamp((center - runnerX) / (200 * s), 0.3, 0.75);
                    var arrowPen = Pen(Color.FromArgb((byte)(255 * opacity), Muted.R, Muted.G, Muted.B), 1.4);
                    for (var i = 0; i < keys.Count; i++)
                        Arrow(dc, arrowPen, keys[i], center + (i - (keys.Count - 1) / 2.0) * 22 * s, lineY + 46 * s, 8 * s);
                }
            }
        }

        static void Arrow(DrawingContext dc, Pen pen, RunObstacle kind, double x, double y, double r)
        {
            var (dx, dy) = kind switch
            {
                RunObstacle.Step => (0.0, -1.0),
                RunObstacle.Gap => (0.0, 1.0),
                RunObstacle.Spin => (-1.0, 0.0),
                _ => (1.0, 0.0),
            };
            var tip = new Point(x + dx * r, y + dy * r);
            dc.DrawLine(pen, new Point(x - dx * r, y - dy * r), tip);
            dc.DrawLine(pen, tip, new Point(tip.X - dx * r * 0.6 + dy * r * 0.55, tip.Y - dy * r * 0.6 + dx * r * 0.55));
            dc.DrawLine(pen, tip, new Point(tip.X - dx * r * 0.6 - dy * r * 0.55, tip.Y - dy * r * 0.6 - dx * r * 0.55));
        }

        // ---------------- the sky: shapes thrown up by clears ----------------

        void DrawSky(DrawingContext dc, GlowRun game, double now, double lineY, double runnerX, double speed)
        {
            if (ReduceMotion) return;
            var s = _scale;
            foreach (var hazard in game.Hazards)
            {
                if (hazard.Result is not (RunJudgement.Perfect or RunJudgement.Good)) continue;
                var age = now - hazard.ResultAt;
                if (age < 0 || age > 1.1) continue;
                var center = runnerX + (hazard.Time - now) * speed;
                var count = hazard.Result == RunJudgement.Perfect ? 7 : 4;
                for (var i = 0; i < count; i++)
                {
                    var seed = Math.Abs(Math.Sin(hazard.Time * 91.7 + i * 13.3));
                    var angle = -Math.PI * (0.2 + 0.6 * seed);
                    var distance = (30 + 160 * seed) * s * Math.Sqrt(age / 1.1);
                    var p = new Point(center + Math.Cos(angle) * distance, lineY - 30 * s + Math.Sin(angle) * distance - age * 40 * s);
                    var alpha = (byte)(220 * (1 - age / 1.1));
                    var color = i % 3 == 0 ? _accent : Ink;
                    var pen = Pen(Color.FromArgb(alpha, color.R, color.G, color.B), 1.4);
                    var r = (4 + 3 * seed) * s;
                    var spin = age * (2 + seed * 4);
                    Shape(dc, pen, i % 3, p, r, spin);
                }
            }
        }

        /// <summary>A small outline: a triangle, a plus or a square, turned by <paramref name="turn"/>.</summary>
        static void Shape(DrawingContext dc, Pen pen, int kind, Point c, double r, double turn)
        {
            Point At(double a, double d) => new(c.X + Math.Cos(a + turn) * d, c.Y + Math.Sin(a + turn) * d);
            switch (kind)
            {
                case 0:
                    dc.DrawLine(pen, At(-Math.PI / 2, r), At(Math.PI / 6, r));
                    dc.DrawLine(pen, At(Math.PI / 6, r), At(5 * Math.PI / 6, r));
                    dc.DrawLine(pen, At(5 * Math.PI / 6, r), At(-Math.PI / 2, r));
                    break;
                case 1:
                    dc.DrawLine(pen, At(0, r), At(Math.PI, r));
                    dc.DrawLine(pen, At(Math.PI / 2, r), At(-Math.PI / 2, r));
                    break;
                default:
                    for (var i = 0; i < 4; i++) dc.DrawLine(pen, At(Math.PI / 4 + i * Math.PI / 2, r), At(Math.PI / 4 + (i + 1) * Math.PI / 2, r));
                    break;
            }
        }

        // ---------------- Glim ----------------

        /// <summary>
        /// Glim: a round body with one big eye, two thin legs and an antenna whose bulb glows with the
        /// cover's color, dimmer with each life lost. It hops over what it clears and flinches on a miss.
        /// </summary>
        void DrawGlim(DrawingContext dc, GlowRun game, double now, double x, double lineY)
        {
            var s = _scale;
            var calm = ReduceMotion;
            var hop = 0.0;
            if (game.LastJudgement is RunJudgement.Perfect or RunJudgement.Good && now - game.LastJudgementAt is >= 0 and < 0.34)
            {
                var p = (now - game.LastJudgementAt) / 0.34;
                hop = Math.Sin(p * Math.PI) * (game.LastJudgement == RunJudgement.Perfect ? 54 : 40) * s;
            }
            var hurt = game.LastJudgement == RunJudgement.Miss && now - game.LastJudgementAt is >= 0 and < 0.5;
            if (hurt && !calm && Math.Floor(now * 20) % 2 == 0) return;
            var walking = game.Phase == RunPhase.Playing && !calm;
            var pen = hurt ? _red : _ink;
            var stride = walking ? StridePhase(game, now) : 0;
            var bob = walking ? Math.Abs(Math.Sin(stride)) * 2.5 * s : 0;
            var lean = now - _pressedAt is >= 0 and < 0.12 ? 3 * s : 0;

            var footY = lineY - hop;
            var legLength = 16 * s;
            var hipY = footY - legLength - bob;
            var bodyR = 15 * s;
            var bodyC = new Point(x + lean, hipY - bodyR * 0.85);

            // Legs: a thigh and a shin each, swinging in turn; tucked in mid-hop.
            for (var leg = 0; leg < 2; leg++)
            {
                var phase = stride + leg * Math.PI;
                var swing = hop > 1 ? (leg == 0 ? -0.5 : 0.5) : Math.Sin(phase) * 0.55;
                var hip = new Point(x + lean + (leg == 0 ? -5 : 5) * s, hipY);
                var knee = new Point(hip.X + Math.Sin(swing) * legLength * 0.55, hip.Y + Math.Cos(swing) * legLength * 0.5);
                var foot = new Point(hip.X + Math.Sin(swing) * legLength * 0.9 + (hop > 1 ? 4 * s : 0),
                    hop > 1 ? hip.Y + legLength * 0.7 : footY - Math.Max(0, Math.Sin(phase)) * 5 * s);
                dc.DrawLine(pen, P(hip.X, hip.Y, now, 10 + leg), P(knee.X, knee.Y, now, 12 + leg));
                dc.DrawLine(pen, P(knee.X, knee.Y, now, 12 + leg), P(foot.X, foot.Y, now, 14 + leg));
                dc.DrawLine(pen, P(foot.X, foot.Y, now, 14 + leg), P(foot.X + 6 * s, foot.Y, now, 16 + leg));
            }

            // Body: a nine-sided outline.
            var body = new StreamGeometry();
            using (var g = body.Open())
            {
                const int sides = 9;
                for (var i = 0; i <= sides; i++)
                {
                    var a = -Math.PI / 2 + i * 2 * Math.PI / sides;
                    var p = P(bodyC.X + Math.Cos(a) * bodyR, bodyC.Y + Math.Sin(a) * bodyR * 1.05, now, 20);
                    if (i == 0) g.BeginFigure(p, true, true);
                    else g.LineTo(p, true, false);
                }
            }
            body.Freeze();
            dc.DrawGeometry(Brushes.Black, pen, body);

            // The eye looks ahead, squints on a miss.
            var eye = new Point(bodyC.X + 5 * s, bodyC.Y - 2 * s);
            if (hurt)
            {
                dc.DrawLine(pen, new Point(eye.X - 5 * s, eye.Y - 3 * s), new Point(eye.X + 5 * s, eye.Y + 3 * s));
                dc.DrawLine(pen, new Point(eye.X - 5 * s, eye.Y + 3 * s), new Point(eye.X + 5 * s, eye.Y - 3 * s));
            }
            else
            {
                dc.DrawEllipse(null, _thin, eye, 6 * s, 6 * s);
                var blink = !calm && now % 3.7 < 0.12;
                if (blink) dc.DrawLine(pen, new Point(eye.X - 4 * s, eye.Y), new Point(eye.X + 4 * s, eye.Y));
                else dc.DrawEllipse(new SolidColorBrush(Ink), null, new Point(eye.X + 2 * s, eye.Y), 2.4 * s, 2.4 * s);
            }

            // The antenna sways back as it runs; its bulb is Glim's glow.
            var sway = walking ? Math.Sin(now * 4.5) * 3 * s - 4 * s : 0;
            var root = new Point(bodyC.X - 3 * s, bodyC.Y - bodyR);
            var tip = new Point(root.X + sway - 6 * s, root.Y - 18 * s + (hop > 1 ? 4 * s : 0));
            dc.DrawLine(_thin, P(root.X, root.Y, now, 30), P(tip.X, tip.Y, now, 31));
            var life = game.Phase == RunPhase.Ready ? 1 : game.Health / (double)GlowRun.MaxHealth;
            var beat = calm ? 0 : App.SoundSense?.Beat ?? 0;
            var glowAlpha = (byte)(40 + 120 * life * (0.6 + 0.4 * beat));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(glowAlpha, _accent.R, _accent.G, _accent.B)), null, tip, 9 * s * (0.6 + 0.4 * life), 9 * s * (0.6 + 0.4 * life));
            dc.DrawEllipse(life > 0 ? new SolidColorBrush(_accent) : Brushes.Black, _accentPen, tip, 3.4 * s, 3.4 * s);
        }

        // ---------------- text ----------------

        void DrawHud(DrawingContext dc, GlowRun game, double now, double width, double height, double lineY, double runnerX)
        {
            var s = _scale;
            var dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var margin = 40 * s;

            if (game.Phase != RunPhase.Ready)
            {
                var score = Text(game.Score.ToString("D6", CultureInfo.InvariantCulture), Light, 32 * s, Ink, dip);
                dc.DrawText(score, new Point(margin, margin));
                // Lives: five small diamonds, outlined when lost.
                for (var i = 0; i < GlowRun.MaxHealth; i++)
                {
                    var c = new Point(margin + 7 * s + i * 20 * s, margin + score.Height + 14 * s);
                    var diamond = new StreamGeometry();
                    using (var g = diamond.Open())
                    {
                        g.BeginFigure(new Point(c.X, c.Y - 6 * s), true, true);
                        g.LineTo(new Point(c.X + 6 * s, c.Y), true, false);
                        g.LineTo(new Point(c.X, c.Y + 6 * s), true, false);
                        g.LineTo(new Point(c.X - 6 * s, c.Y), true, false);
                    }
                    diamond.Freeze();
                    dc.DrawGeometry(i < game.Health ? new SolidColorBrush(_accent) : null, i < game.Health ? _accentPen : _thin, diamond);
                }
                if (game.Combo >= 2)
                {
                    var combo = Text(Loc.F("RunCombo", game.Combo), Regular, 14 * s, Muted, dip);
                    dc.DrawText(combo, new Point(margin, margin + score.Height + 28 * s));
                }
            }

            var music = GlowRunWindow.Music();
            var status = game.Phase == RunPhase.Playing ? game.FollowingMusic : music.HasBeat || music.Energy > 0.04;
            var statusText = Text(status
                    ? music.HasBeat ? Loc.F("RunBpm", Math.Round(music.Bpm)) : Loc.T("RunListening")
                    : Loc.T("RunWaiting"),
                Regular, 13 * s, Muted, dip);
            statusText.TextAlignment = TextAlignment.Right;
            statusText.MaxTextWidth = width * 0.45;
            dc.DrawText(statusText, new Point(width - margin - statusText.MaxTextWidth, margin + 10 * s));

            if (game.Phase == RunPhase.Playing && game.LastJudgement != RunJudgement.None && now - game.LastJudgementAt is >= 0 and < 0.6)
            {
                var p = (now - game.LastJudgementAt) / 0.6;
                var (key, color) = game.LastJudgement switch
                {
                    RunJudgement.Perfect => ("RunPerfect", _accent),
                    RunJudgement.Good => ("RunGood", Ink),
                    _ => ("RunMiss", Red),
                };
                var text = Text(Loc.T(key).ToUpper(CultureInfo.CurrentCulture), Heavy, 15 * s, Color.FromArgb((byte)(255 * (1 - p * p)), color.R, color.G, color.B), dip);
                dc.DrawText(text, new Point(runnerX - text.Width / 2, lineY - 140 * s - 12 * s * p));
            }

            // The keys, quiet, at the bottom left (the volume sits at the bottom right).
            var legendX = margin;
            var legendY = height - margin + 4 * s;
            var legendPen = Pen(Muted, 1.3);
            foreach (var (kind, key) in new[] { (RunObstacle.Step, "RunStep"), (RunObstacle.Gap, "RunGap"), (RunObstacle.Spin, "RunSpin"), (RunObstacle.Ripple, "RunRipple") })
            {
                Arrow(dc, legendPen, kind, legendX + 6 * s, legendY, 6 * s);
                var label = Text(Loc.T(key), Regular, 13 * s, Muted, dip);
                dc.DrawText(label, new Point(legendX + 18 * s, legendY - label.Height / 2));
                legendX += 18 * s + label.Width + 22 * s;
            }
            var exit = Text(Loc.T("RunExit"), Regular, 13 * s, Muted, dip);
            dc.DrawText(exit, new Point(legendX + 8 * s, legendY - exit.Height / 2));

            if (game.Phase == RunPhase.Ready)
            {
                Card(dc, width, height, dip, "GLOW RUN", Loc.T("RunHint"), Loc.T("RunStart"));
            }
            else if (game.Phase == RunPhase.Over)
            {
                var lines = Loc.F("RunScore", game.Score.ToString("N0", CultureInfo.CurrentCulture)) + "   ·   " +
                            Loc.F("RunBest", _owner.Best.ToString("N0", CultureInfo.CurrentCulture)) + "   ·   " +
                            Loc.F("RunBestCombo", game.BestCombo);
                Card(dc, width, height, dip, Loc.T("RunOver").ToUpper(CultureInfo.CurrentCulture), lines, Loc.T("RunAgain"));
            }
        }

        void Card(DrawingContext dc, double width, double height, double dip, string title, string body, string action)
        {
            var s = _scale;
            var titleText = Text(title, Light, 46 * s, Ink, dip);
            var bodyText = Text(body, Regular, 15 * s, Muted, dip);
            bodyText.MaxTextWidth = Math.Min(580 * s, width - 80 * s);
            bodyText.TextAlignment = TextAlignment.Center;
            var actionText = Text(action, Regular, 15 * s, _accent, dip);
            var top = height * 0.17;
            dc.DrawText(titleText, new Point((width - titleText.Width) / 2, top));
            // A rule under the title, in the same thin line as everything else.
            var ruleY = top + titleText.Height + 8 * s;
            dc.DrawLine(_thin, new Point(width / 2 - 60 * s, ruleY), new Point(width / 2 + 60 * s, ruleY));
            dc.DrawText(bodyText, new Point((width - bodyText.MaxTextWidth) / 2, ruleY + 16 * s));
            dc.DrawText(actionText, new Point((width - actionText.Width) / 2, ruleY + bodyText.Height + 34 * s));
        }

        static FormattedText Text(string text, Typeface face, double size, Color color, double dip) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, new SolidColorBrush(color), dip);
    }
}
