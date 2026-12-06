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
    const int MinimumVisibleMs = 900;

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

    /// <summary>GLOWLINE_QA_SPLASH=&lt;png&gt; saves what the splash looks like, for visual checks.</summary>
    static void CaptureForQa(Window window)
    {
        var path = Environment.GetEnvironmentVariable("GLOWLINE_QA_SPLASH");
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render((Visual)window.Content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }
        catch (Exception ex)
        {
            Log.Write("splash capture: " + ex.Message);
        }
    }

    static bool UseDarkTheme()
    {
        try
        {
            var path = Path.Combine(SettingsService.DataDir, "settings.json");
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

        var icon = new Image { Width = 84, Height = 84, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri("pack://application:,,,/app.ico");
            bitmap.DecodePixelWidth = 168;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            icon.Source = bitmap;
        }
        catch
        {
            icon.Visibility = Visibility.Collapsed;
        }

        var version = typeof(SplashScreen).Assembly.GetName().Version;
        var name = new TextBlock
        {
            Text = "Glowline",
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(ink),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0),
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

        var mover = new TranslateTransform(-70, 0);
        var bar = new Border
        {
            Width = 70,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(blue),
            HorizontalAlignment = HorizontalAlignment.Left,
            RenderTransform = mover,
        };
        var rail = new Border
        {
            Width = 168,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(track),
            ClipToBounds = true,
            Child = bar,
            Margin = new Thickness(0, 26, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        mover.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-70, 168, TimeSpan.FromMilliseconds(1100))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(icon);
        stack.Children.Add(name);
        stack.Children.Add(number);
        stack.Children.Add(rail);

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
            Title = "Glowline",
        };
    }
}
