using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Glowline.Services;

namespace Glowline;

/// <summary>
/// The window shown while Glowline starts. It lives on its own thread, so its progress bar keeps
/// moving while the main thread builds the app, and it is built from scratch in code so it
/// does not wait for any of the app's resources.
/// </summary>
internal static class SplashScreen
{
    const int MinimumVisibleMs = 500;

    static Thread? _thread;
    static Dispatcher? _dispatcher;
    static Window? _window;
    static long _shownAt;
    static readonly ManualResetEventSlim Ready = new();

    public static void Show()
    {
        try
        {
            _shownAt = Environment.TickCount64;
            _thread = new Thread(Run) { IsBackground = true, Name = "Glowline splash" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Ready.Wait(1500);
        }
        catch (Exception ex)
        {
            Log.Write("splash: " + ex.Message);
        }
    }

    /// <summary>Fades the splash out once it has been visible long enough to read as intentional.</summary>
    public static void Close()
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null) return;
        _dispatcher = null;
        var wait = (int)Math.Max(0, MinimumVisibleMs - (Environment.TickCount64 - _shownAt));
        _ = Task.Delay(wait).ContinueWith(_ =>
        {
            try
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    var window = _window;
                    if (window is null)
                    {
                        dispatcher.InvokeShutdown();
                        return;
                    }
                    var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
                    fade.Completed += (_, __) =>
                    {
                        window.Close();
                        dispatcher.InvokeShutdown();
                    };
                    window.BeginAnimation(UIElement.OpacityProperty, fade);
                }));
            }
            catch
            {
            }
        });
    }

    static void Run()
    {
        try
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _window = Build();
            _window.Show();
            CaptureForQa(_window);
        }
        catch (Exception ex)
        {
            Log.Write("splash build: " + ex.Message);
            _dispatcher = null;
        }
        finally
        {
            Ready.Set();
        }
        if (_dispatcher is not null) Dispatcher.Run();
    }

    /// <summary>
    /// GLOWLINE_QA_SPLASH=&lt;png&gt; saves what the splash looks like, for visual checks: one picture
    /// once it has settled, and a few more (name-2.png, name-3.png...) through the logo's wave.
    /// </summary>
    static void CaptureForQa(Window window)
    {
        var path = Environment.GetEnvironmentVariable("GLOWLINE_QA_SPLASH");
        if (string.IsNullOrWhiteSpace(path)) return;
        var shot = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, __) =>
        {
            timer.Interval = TimeSpan.FromMilliseconds(190);
            var target = shot == 0 ? path : System.IO.Path.ChangeExtension(path, null) + $"-{shot + 1}.png";
            try
            {
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render((Visual)window.Content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(target);
                encoder.Save(stream);
            }
            catch (Exception ex)
            {
                Log.Write("splash capture: " + ex.Message);
            }
            if (++shot >= 6) timer.Stop();
        };
        timer.Start();
    }

    static bool UseDarkTheme()
    {
        try
        {
            var path = System.IO.Path.Combine(SettingsService.DataDir, "settings.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("InterfaceTheme", out var theme))
                {
                    if (theme.ValueKind == JsonValueKind.String) return !string.Equals(theme.GetString(), "Light", StringComparison.OrdinalIgnoreCase);
                    if (theme.ValueKind == JsonValueKind.Number) return theme.GetInt32() != 0;
                }
            }
        }
        catch
        {
        }
        return true;
    }

    static Window Build()
    {
        var dark = UseDarkTheme();
        var surface = dark ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Colors.White;
        var ink = dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F);
        var muted = dark ? Color.FromRgb(0x98, 0x98, 0x9D) : Color.FromRgb(0x6E, 0x6E, 0x73);
        var track = dark ? Color.FromRgb(0x3A, 0x3A, 0x3C) : Color.FromRgb(0xE5, 0xE5, 0xEA);
        var line = dark ? Color.FromRgb(0x38, 0x38, 0x3A) : Color.FromRgb(0xE5, 0xE5, 0xEA);
        var blue = dark ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x00, 0x7A, 0xFF);

        var icon = BuildAnimatedLogo(96);

        var version = typeof(SplashScreen).Assembly.GetName().Version;
        var name = new TextBlock
        {
            Text = App.ProductName,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ink),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0),
        };
        var number = new TextBlock
        {
            Text = version is null ? "" : $"{version.Major}.{version.Minor}.{version.Build}",
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 12.5,
            Foreground = new SolidColorBrush(muted),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0),
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        stack.Children.Add(icon);
        stack.Children.Add(name);
        stack.Children.Add(number);

        var card = new Border
        {
            Margin = new Thickness(28),
            CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(surface),
            BorderBrush = new SolidColorBrush(line),
            BorderThickness = new Thickness(1),
            Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Opacity = 0.28, Color = Colors.Black },
        };

        // The card settles in, then the name rises under the logo.
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var grow = new ScaleTransform(0.94, 0.94);
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        card.RenderTransform = grow;
        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease });
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease });
        foreach (var (text, delay) in new[] { (name, 120), (number, 200) })
        {
            var lift = new TranslateTransform(0, 8);
            text.RenderTransform = lift;
            text.Opacity = 0;
            var start = TimeSpan.FromMilliseconds(delay);
            text.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = start, EasingFunction = ease });
            lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(380)) { BeginTime = start, EasingFunction = ease });
        }

        return new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Width = 380,
            Height = 330,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = card,
            Title = App.ProductName,
        };
    }

    /// <summary>
    /// The app icon drawn as shapes (sharp at any size), with its five bars rising and falling
    /// in a wave that runs from left to right while Glowline loads.
    /// </summary>
    static FrameworkElement BuildAnimatedLogo(double size)
    {
        // Measured on the 256 px app icon.
        const double unit = 256;
        var scale = size / unit;
        var tile = new Border
        {
            Width = 242 * scale,
            Height = 242 * scale,
            CornerRadius = new CornerRadius(46 * scale),
            Background = new SolidColorBrush(Color.FromRgb(0x08, 0x08, 0x0A)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var canvas = new Canvas { Width = size, Height = size, ClipToBounds = false };
        canvas.Children.Add(tile);
        Canvas.SetLeft(tile, 7 * scale);
        Canvas.SetTop(tile, 7 * scale);

        var white = Color.FromRgb(0xF5, 0xF5, 0xF7);
        var red = Color.FromRgb(0xFF, 0x3B, 0x30);
        var lefts = new[] { 44.0, 81, 117, 154, 191 };
        var heights = new[] { 57.0, 113, 173, 113, 57 };
        var period = TimeSpan.FromMilliseconds(1150);
        for (var i = 0; i < lefts.Length; i++)
        {
            var bar = new Rectangle
            {
                Width = 22 * scale,
                Height = heights[i] * scale,
                Fill = new SolidColorBrush(i == 2 ? red : white),
                RenderTransformOrigin = new Point(0.5, 0.5),
                SnapsToDevicePixels = false,
            };
            Canvas.SetLeft(bar, lefts[i] * scale);
            Canvas.SetTop(bar, (128 - heights[i] / 2) * scale);
            canvas.Children.Add(bar);

            // Each bar follows the one on its left a little later: the crest travels across.
            var stretch = new ScaleTransform(1, 1);
            bar.RenderTransform = stretch;
            var wave = new DoubleAnimationUsingKeyFrames
            {
                Duration = period,
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(i * 120),
            };
            var sine = new SineEase { EasingMode = EasingMode.EaseInOut };
            wave.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
            wave.KeyFrames.Add(new EasingDoubleKeyFrame(i == 2 ? 1.18 : 1.45, KeyTime.FromPercent(0.3), sine));
            wave.KeyFrames.Add(new EasingDoubleKeyFrame(0.55, KeyTime.FromPercent(0.7), sine));
            wave.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), sine));
            stretch.BeginAnimation(ScaleTransform.ScaleYProperty, wave);

            var glow = new DoubleAnimationUsingKeyFrames
            {
                Duration = period,
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(i * 120),
            };
            glow.KeyFrames.Add(new EasingDoubleKeyFrame(0.8, KeyTime.FromPercent(0)));
            glow.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.3), sine));
            glow.KeyFrames.Add(new EasingDoubleKeyFrame(0.6, KeyTime.FromPercent(0.7), sine));
            glow.KeyFrames.Add(new EasingDoubleKeyFrame(0.8, KeyTime.FromPercent(1), sine));
            bar.BeginAnimation(UIElement.OpacityProperty, glow);
        }
        return new Viewbox
        {
            Width = size,
            Height = size,
            Child = canvas,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }
}
