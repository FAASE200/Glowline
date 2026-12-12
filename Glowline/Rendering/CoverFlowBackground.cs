using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Glowline.Models;

namespace Glowline.Rendering;

/// <summary>
/// The animated cover background, in the style of Apple Music: a few big copies of the cover, saturated, drifting and
/// turning under a heavy blur. Everything is drawn on a tiny stage (a few hundred pixels) that is cached and then
/// stretched over the window, so the blur and the motion cost almost nothing; when it is hidden it does no work.
/// </summary>
public sealed class CoverFlowBackground : Grid
{
    // The stage is drawn larger than what is shown, so the blur never pulls the dark outside in at the edges.
    const double ShowW = 192, ShowH = 108, Margin = 28;
    const double StageW = ShowW + 2 * Margin, StageH = ShowH + 2 * Margin;
    const double BlurRadius = 18;
    const int SourceSide = 160;

    // Every copy is laid out once at this size; it is only moved, turned and scaled afterwards, by transforms,
    // so a frame never asks WPF for a new layout.
    const double PieceSide = 100;
    // The motion is slow and blurred: 30 updates a second look the same as 60 or 144 and cost half or less.
    const double MinStep = 1.0 / 30;

    readonly Canvas _stage;
    readonly Image[] _pieces;
    readonly ScaleTransform[] _sizes;
    readonly RotateTransform[] _rotations;
    readonly TranslateTransform[] _moves;
    readonly ScaleTransform _pulse = new();
    double _time;
    double _sincePlaced;
    ImageSource? _followed;
    Image? _follow;

    public CoverFlowBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;

        _stage = new Canvas
        {
            Width = StageW,
            Height = StageH,
            Background = Brushes.Black,
            Effect = new BlurEffect { Radius = BlurRadius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance },
        };
        _pieces = new Image[CoverFlow.Count];
        _sizes = new ScaleTransform[CoverFlow.Count];
        _rotations = new RotateTransform[CoverFlow.Count];
        _moves = new TranslateTransform[CoverFlow.Count];
        for (var i = 0; i < _pieces.Length; i++)
        {
            _sizes[i] = new ScaleTransform();
            _rotations[i] = new RotateTransform();
            _moves[i] = new TranslateTransform();
            var transform = new TransformGroup();
            transform.Children.Add(_sizes[i]);
            transform.Children.Add(_rotations[i]);
            transform.Children.Add(_moves[i]);
            var piece = new Image
            {
                Width = PieceSide,
                Height = PieceSide,
                Stretch = Stretch.UniformToFill,
                // Turned and scaled around its own middle.
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = transform,
            };
            RenderOptions.SetBitmapScalingMode(piece, BitmapScalingMode.Linear);
            _pieces[i] = piece;
            _stage.Children.Add(piece);
        }

        // The window that shows the middle of the stage; cached as one small bitmap (blur included).
        var window = new Canvas { Width = ShowW, Height = ShowH, ClipToBounds = true };
        Canvas.SetLeft(_stage, -Margin);
        Canvas.SetTop(_stage, -Margin);
        window.Children.Add(_stage);
        var cached = new Border
        {
            Child = window,
            CacheMode = new BitmapCache { RenderAtScale = 1, SnapsToDevicePixels = false },
        };
        RenderOptions.SetBitmapScalingMode(cached, BitmapScalingMode.Linear);
        var box = new Viewbox
        {
            Stretch = Stretch.UniformToFill,
            Child = cached,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _pulse,
        };
        Children.Add(box);
        Place();
    }

    /// <summary>True once there is a cover to show.</summary>
    public bool HasSource => _pieces[0].Source is not null;

    /// <summary>Shows this cover (any size): it is made small and more colorful first. Null clears it.</summary>
    public void SetSource(ImageSource? source)
    {
        var (prepared, average) = PrepareShared(source as BitmapSource);
        foreach (var piece in _pieces) piece.Source = prepared;
        _stage.Background = prepared is null ? Brushes.Black : average;
        _sincePlaced = MinStep;
    }

    // The window has up to three of these following the same picture: the work is done once for all.
    static BitmapSource? _lastSource;
    static (BitmapSource? Image, Brush Average) _lastPrepared = (null, Brushes.Black);

    static (BitmapSource? Image, Brush Average) PrepareShared(BitmapSource? source)
    {
        if (source is null) return (null, Brushes.Black);
        if (ReferenceEquals(source, _lastSource)) return _lastPrepared;
        var prepared = Prepare(source);
        Brush average = Brushes.Black;
        if (prepared is not null)
        {
            average = new SolidColorBrush(Average(prepared));
            average.Freeze();
        }
        _lastSource = source;
        _lastPrepared = (prepared, average);
        return _lastPrepared;
    }

    /// <summary>Keeps showing whatever picture <paramref name="image"/> shows, and fades with it.</summary>
    public void Follow(Image image)
    {
        _follow = image;
        DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image))
            .AddValueChanged(image, (_, __) => SyncFollowed());
        SyncFollowed();
    }

    void SyncFollowed()
    {
        if (_follow is null || ReferenceEquals(_follow.Source, _followed)) return;
        _followed = _follow.Source;
        SetSource(_followed);
    }

    /// <summary>Moves the copies on. <paramref name="speed"/> 1 is the calm pace; <paramref name="zoom"/> 1 is no pulse.</summary>
    public void Advance(double dt, double speed, double zoom)
    {
        if (Visibility != Visibility.Visible || !HasSource) return;
        if (double.IsFinite(dt) && double.IsFinite(speed))
        {
            dt = Math.Clamp(dt, 0, 0.25);
            _time += dt * Math.Clamp(speed, 0, 8);
            _sincePlaced += dt;
        }
        if (_time > 1e6) _time = 0;
        var z = double.IsFinite(zoom) ? Math.Clamp(zoom, 0.5, 3) : 1;
        var pulseChanged = Math.Abs(_pulse.ScaleX - z) > 0.002;
        // Redrawn at most 30 times a second, unless the beat is pushing it.
        if (_sincePlaced < MinStep && !pulseChanged) return;
        _sincePlaced = 0;
        Place();
        if (pulseChanged) _pulse.ScaleX = _pulse.ScaleY = z;
    }

    void Place()
    {
        for (var i = 0; i < _pieces.Length; i++)
        {
            var p = CoverFlow.At(i, _time);
            var scale = p.Size * ShowW / PieceSide;
            _sizes[i].ScaleX = _sizes[i].ScaleY = scale;
            _rotations[i].Angle = p.Angle;
            // The piece sits at the stage's origin; this puts its middle on the path.
            _moves[i].X = Margin + p.X * ShowW - PieceSide / 2;
            _moves[i].Y = Margin + p.Y * ShowH - PieceSide / 2;
        }
    }

    /// <summary>A small square copy with livelier colors (the blur washes them out otherwise).</summary>
    static BitmapSource? Prepare(BitmapSource source)
    {
        try
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new ImageBrush(source) { Stretch = Stretch.UniformToFill }, null, new Rect(0, 0, SourceSide, SourceSide));
            var rtb = new RenderTargetBitmap(SourceSide, SourceSide, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var pixels = new byte[SourceSide * SourceSide * 4];
            rtb.CopyPixels(pixels, SourceSide * 4, 0);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                double b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                var gray = 0.299 * r + 0.587 * g + 0.114 * b;
                const double saturation = 1.45;
                pixels[i] = (byte)Math.Clamp(gray + (b - gray) * saturation, 0, 255);
                pixels[i + 1] = (byte)Math.Clamp(gray + (g - gray) * saturation, 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(gray + (r - gray) * saturation, 0, 255);
                pixels[i + 3] = 255;
            }
            var result = BitmapSource.Create(SourceSide, SourceSide, 96, 96, PixelFormats.Pbgra32, null, pixels, SourceSide * 4);
            result.Freeze();
            return result;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static Color Average(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        long b = 0, g = 0, r = 0;
        var n = pixels.Length / 4;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            b += pixels[i];
            g += pixels[i + 1];
            r += pixels[i + 2];
        }
        return n == 0 ? Colors.Black : Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }
}
