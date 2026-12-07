using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Glowline.Controls;

/// <summary>
/// A compact color picker: a hue/saturation wheel, a brightness bar, and hex
/// and RGB boxes. Every change raises <see cref="ColorChanged"/> right away,
/// so whatever it colors updates live.
/// </summary>
public sealed class ColorWheelPicker : StackPanel
{
    const int WheelSize = 168;
    static BitmapSource? _wheelBitmap;

    readonly Grid _wheelHost;
    readonly Ellipse _wheelShade;
    readonly Ellipse _wheelThumb;
    readonly Border _valueTrack;
    readonly Ellipse _valueThumb;
    readonly Border _preview;
    readonly TextBox _hex;
    readonly TextBox _red;
    readonly TextBox _green;
    readonly TextBox _blue;
    double _hue;
    double _saturation;
    double _value = 1;
    bool _updating;
    bool _draggingWheel;
    bool _draggingValue;

    public event Action<Color>? ColorChanged;

    public ColorWheelPicker()
    {
        Margin = new Thickness(0, 8, 0, 4);

        _wheelShade = new Ellipse { Fill = Brushes.Black, IsHitTestVisible = false };
        _wheelThumb = new Ellipse
        {
            Width = 14,
            Height = 14,
            Stroke = Brushes.White,
            StrokeThickness = 2,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = 0.8 },
        };
        _wheelHost = new Grid
        {
            Width = WheelSize,
            Height = WheelSize,
            Background = Brushes.Transparent,
            Cursor = Cursors.Cross,
        };
        _wheelHost.Children.Add(new Image { Source = WheelBitmap(), Width = WheelSize, Height = WheelSize });
        _wheelHost.Children.Add(_wheelShade);
        _wheelHost.Children.Add(_wheelThumb);
        _wheelHost.MouseLeftButtonDown += (_, e) =>
        {
            _draggingWheel = true;
            _wheelHost.CaptureMouse();
            PickWheel(e.GetPosition(_wheelHost));
            e.Handled = true;
        };
        _wheelHost.MouseMove += (_, e) =>
        {
            if (_draggingWheel) PickWheel(e.GetPosition(_wheelHost));
        };
        _wheelHost.MouseLeftButtonUp += (_, __) =>
        {
            _draggingWheel = false;
            _wheelHost.ReleaseMouseCapture();
        };

        _preview = new Border
        {
            Width = 44,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
            Margin = new Thickness(14, 0, 0, 0),
        };

        var top = new DockPanel { LastChildFill = false };
        top.Children.Add(_wheelHost);
        top.Children.Add(_preview);
        Children.Add(top);

        _valueThumb = new Ellipse
        {
            Width = 16,
            Height = 16,
            Fill = Brushes.White,
            Stroke = new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x36)),
            StrokeThickness = 1.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsHitTestVisible = false,
        };
        _valueTrack = new Border { Height = 12, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        var valueHost = new Grid { Height = 20, Margin = new Thickness(0, 12, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        valueHost.Children.Add(_valueTrack);
        valueHost.Children.Add(_valueThumb);
        valueHost.MouseLeftButtonDown += (_, e) =>
        {
            _draggingValue = true;
            valueHost.CaptureMouse();
            PickValue(e.GetPosition(valueHost).X, valueHost.ActualWidth);
            e.Handled = true;
        };
        valueHost.MouseMove += (_, e) =>
        {
            if (_draggingValue) PickValue(e.GetPosition(valueHost).X, valueHost.ActualWidth);
        };
        valueHost.MouseLeftButtonUp += (_, __) =>
        {
            _draggingValue = false;
            valueHost.ReleaseMouseCapture();
        };
        valueHost.SizeChanged += (_, __) => PlaceThumbs();
        Children.Add(valueHost);

        _hex = Box(84);
        _red = Box(44);
        _green = Box(44);
        _blue = Box(44);
        var boxes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        boxes.Children.Add(_hex);
        boxes.Children.Add(Label("R"));
        boxes.Children.Add(_red);
        boxes.Children.Add(Label("G"));
        boxes.Children.Add(_green);
        boxes.Children.Add(Label("B"));
        boxes.Children.Add(_blue);
        Children.Add(boxes);

        _hex.LostKeyboardFocus += (_, __) => CommitHex();
        _hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitHex(); e.Handled = true; } };
        foreach (var box in new[] { _red, _green, _blue })
        {
            box.LostKeyboardFocus += (_, __) => CommitRgb();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitRgb(); e.Handled = true; } };
        }

        SetColor(Colors.White);
    }

    /// <summary>The color now shown.</summary>
    public Color Color => FromHsv(_hue, _saturation, _value);

    /// <summary>Shows a color without raising <see cref="ColorChanged"/>.</summary>
    public void SetColor(Color color)
    {
        ToHsv(color, out var h, out var s, out var v);
        // Keep the hue of grays where it was, so the thumb doesn't jump.
        if (s > 0.001) _hue = h;
        _saturation = s;
        _value = v;
        Refresh(fromCode: true);
    }

    TextBox Box(double width)
    {
        var box = new TextBox
        {
            Width = width,
            FontSize = 12,
            Padding = new Thickness(5, 3, 5, 3),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        box.SetResourceReference(Control.BackgroundProperty, "SettingsGlassFill");
        box.SetResourceReference(Control.ForegroundProperty, "SettingsInk");
        box.SetResourceReference(TextBox.CaretBrushProperty, "SettingsInk");
        box.SetResourceReference(Control.BorderBrushProperty, "SettingsGlassBorder");
        return box;
    }

    static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 11, Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        return label;
    }

    void PickWheel(Point p)
    {
        var r = WheelSize / 2.0;
        var dx = p.X - r;
        var dy = p.Y - r;
        var distance = Math.Sqrt(dx * dx + dy * dy);
        _saturation = Math.Clamp(distance / r, 0, 1);
        _hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
        // A dark color would leave the wheel looking empty: picking a hue brings the light back.
        if (_value < 0.15) _value = 1;
        Refresh(fromCode: false);
    }

    void PickValue(double x, double width)
    {
        if (width < 1) return;
        _value = Math.Clamp(x / width, 0, 1);
        Refresh(fromCode: false);
    }

    void CommitHex()
    {
        if (_updating) return;
        var text = _hex.Text.Trim();
        if (!text.StartsWith('#')) text = "#" + text;
        if (text.Length == 7 && int.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            var color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            ToHsv(color, out var h, out var s, out var v);
            if (s > 0.001) _hue = h;
            _saturation = s;
            _value = v;
            Refresh(fromCode: false);
        }
        else
        {
            Refresh(fromCode: true);
        }
    }

    void CommitRgb()
    {
        if (_updating) return;
        if (byte.TryParse(_red.Text, out var r) && byte.TryParse(_green.Text, out var g) && byte.TryParse(_blue.Text, out var b))
        {
            ToHsv(Color.FromRgb(r, g, b), out var h, out var s, out var v);
            if (s > 0.001) _hue = h;
            _saturation = s;
            _value = v;
            Refresh(fromCode: false);
        }
        else
        {
            Refresh(fromCode: true);
        }
    }

    void Refresh(bool fromCode)
    {
        _updating = true;
        var color = Color;
        _preview.Background = new SolidColorBrush(color);
        _wheelShade.Opacity = 1 - _value;
        var pure = FromHsv(_hue, _saturation, 1);
        _valueTrack.Background = new LinearGradientBrush(Colors.Black, pure, 0);
        _hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _red.Text = color.R.ToString(CultureInfo.InvariantCulture);
        _green.Text = color.G.ToString(CultureInfo.InvariantCulture);
        _blue.Text = color.B.ToString(CultureInfo.InvariantCulture);
        PlaceThumbs();
        _updating = false;
        if (!fromCode) ColorChanged?.Invoke(color);
    }

    void PlaceThumbs()
    {
        var r = WheelSize / 2.0;
        var angle = _hue * Math.PI / 180;
        var x = r + Math.Cos(angle) * _saturation * r;
        var y = r + Math.Sin(angle) * _saturation * r;
        _wheelThumb.Margin = new Thickness(x - 7, y - 7, 0, 0);
        _wheelThumb.Fill = new SolidColorBrush(Color);
        var width = _valueTrack.ActualWidth;
        _valueThumb.Margin = new Thickness(Math.Max(0, _value * width - 8), 0, 0, 0);
    }

    static BitmapSource WheelBitmap()
    {
        if (_wheelBitmap is not null) return _wheelBitmap;
        const int size = WheelSize * 2;
        var pixels = new byte[size * size * 4];
        var r = size / 2.0;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var dx = x + 0.5 - r;
            var dy = y + 0.5 - r;
            var distance = Math.Sqrt(dx * dx + dy * dy);
            var alpha = Math.Clamp(r - distance, 0, 1);
            if (alpha <= 0) continue;
            var hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
            var c = FromHsv(hue, Math.Min(1, distance / r), 1);
            var i = (y * size + x) * 4;
            // Premultiplied BGRA: the soft edge keeps the circle smooth.
            pixels[i] = (byte)(c.B * alpha);
            pixels[i + 1] = (byte)(c.G * alpha);
            pixels[i + 2] = (byte)(c.R * alpha);
            pixels[i + 3] = (byte)(255 * alpha);
        }
        var bitmap = BitmapSource.Create(size, size, 192, 192, PixelFormats.Pbgra32, null, pixels, size * 4);
        bitmap.Freeze();
        _wheelBitmap = bitmap;
        return bitmap;
    }

    public static Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    public static void ToHsv(Color color, out double h, out double s, out double v)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        v = max;
        s = max <= 0 ? 0 : delta / max;
        if (delta <= 0) { h = 0; return; }
        if (max == r) h = 60 * ((g - b) / delta % 6);
        else if (max == g) h = 60 * ((b - r) / delta + 2);
        else h = 60 * ((r - g) / delta + 4);
        if (h < 0) h += 360;
    }
}
