using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Models;

namespace Glowline.Rendering;

/// <summary>The outlines of the shapes, at the size they are drawn.</summary>
static class SceneShapes
{
    static readonly Geometry HeartPath = Frozen("M50,92 C20,68 4,50 4,30 C4,14 16,5 28,5 C38,5 46,11 50,20 C54,11 62,5 72,5 C84,5 96,14 96,30 C96,50 80,68 50,92 Z");
    static readonly Geometry CloudPath = Frozen("M24,80 C10,80 2,70 2,58 C2,46 11,38 21,38 C22,22 34,12 48,12 C61,12 71,20 74,32 C88,31 98,42 98,56 C98,70 88,80 75,80 Z");

    static Geometry Frozen(string path)
    {
        var g = Geometry.Parse(path);
        g.Freeze();
        return g;
    }

    /// <param name="radius">Pixels; rounds the corners of every shape that has them.</param>
    public static Geometry Of(SceneShape shape, Rect box, double radius)
    {
        Geometry geometry = shape switch
        {
            SceneShape.Ellipse => new EllipseGeometry(box),
            SceneShape.Rectangle => new RectangleGeometry(box, radius, radius),
            SceneShape.Line => new RectangleGeometry(box, Math.Min(box.Width, box.Height) / 2, Math.Min(box.Width, box.Height) / 2),
            SceneShape.Heart => Fit(HeartPath, box),
            SceneShape.Cloud => Fit(CloudPath, box),
            _ => Polygon(Corners(shape).Select(p => new Point(box.X + p.X * box.Width, box.Y + p.Y * box.Height)).ToArray(), radius),
        };
        geometry.Freeze();
        return geometry;
    }

    static Geometry Fit(Geometry path, Rect box)
    {
        var (g, b) = (path.Clone(), path.Bounds);
        g.Transform = new MatrixTransform(box.Width / b.Width, 0, 0, box.Height / b.Height, box.X - b.X * box.Width / b.Width, box.Y - b.Y * box.Height / b.Height);
        return g;
    }

    static IEnumerable<Point> Corners(SceneShape shape)
    {
        static IEnumerable<Point> Rays(int tips, double inner)
        {
            var points = Enumerable.Range(0, tips * 2).Select(i =>
            {
                var (a, r) = (-Math.PI / 2 + Math.PI * i / tips, i % 2 == 0 ? 1 : inner);
                return new Point(Math.Cos(a) * r, Math.Sin(a) * r);
            }).ToList();
            var (x0, x1, y0, y1) = (points.Min(p => p.X), points.Max(p => p.X), points.Min(p => p.Y), points.Max(p => p.Y));
            return points.Select(p => new Point((p.X - x0) / (x1 - x0), (p.Y - y0) / (y1 - y0)));
        }
        return shape switch
        {
            SceneShape.Triangle => new Point[] { new(0.5, 0), new(1, 1), new(0, 1) },
            SceneShape.Diamond => new Point[] { new(0.5, 0), new(1, 0.5), new(0.5, 1), new(0, 0.5) },
            SceneShape.Hexagon => new Point[] { new(0.25, 0), new(0.75, 0), new(1, 0.5), new(0.75, 1), new(0.25, 1), new(0, 0.5) },
            SceneShape.Star => Rays(5, 0.45),
            SceneShape.Burst => Rays(14, 0.78),
            _ => new Point[] { new(0, 0.3), new(0.55, 0.3), new(0.55, 0), new(1, 0.5), new(0.55, 1), new(0.55, 0.7), new(0, 0.7) },
        };
    }

    static Geometry Polygon(Point[] points, double radius)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        var n = points.Length;
        for (var i = 0; i < n; i++)
        {
            var (corner, before, after) = (points[i], points[(i + n - 1) % n] - points[i], points[(i + 1) % n] - points[i]);
            var cut = Math.Min(radius, Math.Min(before.Length, after.Length) * 0.48);
            before.Normalize();
            after.Normalize();
            var (from, to) = (corner + before * cut, corner + after * cut);
            if (i == 0) ctx.BeginFigure(from, true, true);
            else ctx.LineTo(from, true, true);
            if (cut > 0.3) ctx.QuadraticBezierTo(corner, to, true, true);
        }
        return g;
    }

    /// <summary>The color, gradient or drawing that fills a shape.</summary>
    /// <param name="k">Pixels of the screen for each one of a screen 1080 tall.</param>
    public static Brush Fill(SceneLayer l, Color first, Color second, double k)
    {
        Brush brush;
        if (l.Pattern != ScenePattern.None) brush = Pattern(l, first, l.Fill2.Length > 0 ? second : null, k);
        else brush = Gradient(first, l.Fill2.Length > 0 ? second : null, l.GradientAngle, l.Radial);
        brush.Opacity = l.FillOpacity;
        brush.Freeze();
        return brush;
    }

    public static Brush Gradient(Color first, Color? second, double angle, bool radial)
    {
        if (second is not { } other) return new SolidColorBrush(first);
        if (radial) return new RadialGradientBrush(first, other);
        var a = angle * Math.PI / 180;
        var (dx, dy) = (Math.Cos(a) / 2, Math.Sin(a) / 2);
        return new LinearGradientBrush(first, other, new Point(0.5 - dx, 0.5 - dy), new Point(0.5 + dx, 0.5 + dy));
    }

    static Brush Pattern(SceneLayer l, Color first, Color? second, double k)
    {
        // A tile of one by one, as many times as it takes.
        var ink = new SolidColorBrush(first);
        Geometry g = l.Pattern switch
        {
            ScenePattern.Dots => new GeometryGroup { FillRule = FillRule.Nonzero, Children = { new EllipseGeometry(new Point(0.25, 0.25), 0.16, 0.16), new EllipseGeometry(new Point(0.75, 0.75), 0.16, 0.16) } },
            ScenePattern.Stripes => new RectangleGeometry(new Rect(0, 0, 0.5, 1)),
            ScenePattern.Grid => new GeometryGroup { FillRule = FillRule.Nonzero, Children = { new RectangleGeometry(new Rect(0, 0, 1, 0.045)), new RectangleGeometry(new Rect(0, 0, 0.045, 1)) } },
            ScenePattern.Checker => new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 0.5, 0.5)), new RectangleGeometry(new Rect(0.5, 0.5, 0.5, 0.5)) } },
            _ => Geometry.Parse("M0,0.4 L0.5,0.1 L1,0.4 L1,0.75 L0.5,0.45 L0,0.75 Z"),
        };
        var drawing = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(0, 0, 1, 1)) };
        drawing.Children.Add(new GeometryDrawing(second is { } back ? new SolidColorBrush(back) : Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
        drawing.Children.Add(new GeometryDrawing(ink, null, g));
        var size = Math.Max(2, l.PatternSize * k);
        // Straight is how it looks at the angle every shape starts with.
        return new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile, Viewport = new Rect(0, 0, size, size), ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 1, 1), ViewboxUnits = BrushMappingMode.Absolute, Transform = new RotateTransform(l.GradientAngle - 90),
        };
    }
}

/// <summary>Two colors that stand for a cover.</summary>
readonly record struct CoverColors(string First, string Second)
{
    public static readonly CoverColors None = new("#8FA3FF", "#FF9EC6");

    public static CoverColors Of(BitmapSource art)
    {
        const int size = 32;
        var small = new FormatConvertedBitmap(new TransformedBitmap(art, new ScaleTransform((double)size / art.PixelWidth, (double)size / art.PixelHeight)), PixelFormats.Bgra32, null, 0);
        var (w, h) = (small.PixelWidth, small.PixelHeight);
        var px = new byte[w * h * 4];
        small.CopyPixels(px, w * 4, 0);
        // Lively colors win over the ones that only cover more.
        var weight = new double[24];
        var sum = new (double R, double G, double B)[24];
        for (var i = 0; i < px.Length; i += 4)
        {
            var (b, g, r) = (px[i], px[i + 1], px[i + 2]);
            var (hue, s, v) = Hsv(r, g, b);
            var score = s * s * v + 0.0005;
            var at = (int)(hue / 15) % 24;
            weight[at] += score;
            sum[at] = (sum[at].R + r * score, sum[at].G + g * score, sum[at].B + b * score);
        }
        int Best(Func<int, double> bonus) => Enumerable.Range(0, 24).MaxBy(i => weight[i] * bonus(i));
        var first = Best(_ => 1);
        // The second one has to be another color, unless the cover has only one.
        var second = Best(i => { var apart = Math.Min((i - first + 24) % 24, (first - i + 24) % 24); return apart < 2 ? 0.02 : 0.4 + apart / 12.0; });
        var gray = weight.Sum() < w * h * 0.01;
        string Pick(int i, double light)
        {
            if (gray) return light > 0.9 ? "#FFFFFF" : "#B9C0CC";
            var c = sum[i];
            var (hue, s, _) = Hsv(c.R / weight[i], c.G / weight[i], c.B / weight[i]);
            return Hex(hue, Math.Clamp(s, 0.35, 0.85), light);
        }
        return new CoverColors(Pick(first, 1), Pick(second, 0.88));
    }

    static (double H, double S, double V) Hsv(double r, double g, double b)
    {
        var (max, min) = (Math.Max(r, Math.Max(g, b)), Math.Min(r, Math.Min(g, b)));
        var d = max - min;
        var h = d < 1e-6 ? 0 : max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (((h * 60) + 360) % 360, max < 1e-6 ? 0 : d / max, max / 255);
    }

    static string Hex(double h, double s, double v)
    {
        double F(double n) { var k = (n + h / 60) % 6; return v - v * s * Math.Max(0, Math.Min(k, Math.Min(4 - k, 1))); }
        return $"#{(int)(F(5) * 255):X2}{(int)(F(3) * 255):X2}{(int)(F(1) * 255):X2}";
    }
}

/// <summary>Changes the colors of a picture once; after that it is an ordinary picture and costs nothing.</summary>
static class SceneFilters
{
    const int Longest = 1400;

    public static BitmapSource Apply(BitmapSource picture, SceneFilter filter, Color dark, Color light)
    {
        if (filter == SceneFilter.None) return picture;
        BitmapSource source = picture;
        var scale = (double)Longest / Math.Max(picture.PixelWidth, picture.PixelHeight);
        if (scale < 1) source = new TransformedBitmap(picture, new ScaleTransform(scale, scale));
        source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var (w, h) = (source.PixelWidth, source.PixelHeight);
        var px = new byte[w * h * 4];
        source.CopyPixels(px, w * 4, 0);
        if (filter == SceneFilter.Pixels) Blocks(px, w, h, Math.Max(2, Math.Max(w, h) / 36));
        else if (filter == SceneFilter.Halftone) (px, w, h) = Dots(px, w, h, dark, light);
        else
            for (var i = 0; i < px.Length; i += 4)
            {
                var (b, g, r) = (px[i], px[i + 1], px[i + 2]);
                var y = (r * 54 + g * 183 + b * 19) >> 8;
                (px[i], px[i + 1], px[i + 2]) = filter switch
                {
                    SceneFilter.Gray => ((byte)y, (byte)y, (byte)y),
                    SceneFilter.Sepia => ((byte)(y * 0.72), (byte)(y * 0.89), (byte)Math.Min(255, y * 1.08)),
                    SceneFilter.Invert => ((byte)(255 - b), (byte)(255 - g), (byte)(255 - r)),
                    SceneFilter.Duotone => (Mix(dark.B, light.B, y), Mix(dark.G, light.G, y), Mix(dark.R, light.R, y)),
                    _ => (Step(b), Step(g), Step(r)),
                };
            }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        result.Freeze();
        return result;
    }

    static byte Mix(byte a, byte b, int t) => (byte)(a + (b - a) * t / 255);
    static byte Step(byte v) => (byte)((v + 32) / 64 * 255 / 4);

    static void Blocks(byte[] px, int w, int h, int block)
    {
        for (var by = 0; by < h; by += block)
            for (var bx = 0; bx < w; bx += block)
            {
                var (x1, y1) = (Math.Min(w, bx + block), Math.Min(h, by + block));
                int b = 0, g = 0, r = 0, a = 0, n = (x1 - bx) * (y1 - by);
                for (var y = by; y < y1; y++)
                    for (var x = bx; x < x1; x++) { var i = (y * w + x) * 4; b += px[i]; g += px[i + 1]; r += px[i + 2]; a += px[i + 3]; }
                for (var y = by; y < y1; y++)
                    for (var x = bx; x < x1; x++) { var i = (y * w + x) * 4; (px[i], px[i + 1], px[i + 2], px[i + 3]) = ((byte)(b / n), (byte)(g / n), (byte)(r / n), (byte)(a / n)); }
            }
    }

    /// <summary>The picture printed with dots: the darker, the bigger.</summary>
    static (byte[] Pixels, int W, int H) Dots(byte[] px, int w, int h, Color ink, Color paper)
    {
        // Always the same amount of dots, drawn large enough to be round.
        var scale = 900.0 / Math.Max(w, h);
        var (nw, nh) = (Math.Max(1, (int)(w * scale)), Math.Max(1, (int)(h * scale)));
        const int cell = 20;
        var to = new byte[nw * nh * 4];
        for (var y = 0; y < nh; y++)
            for (var x = 0; x < nw; x++)
            {
                // Rows of dots shifted by half, as printed ones.
                var row = y / cell;
                var shift = row % 2 * cell / 2;
                var (cx, cy) = ((x + shift) / cell * cell + cell / 2 - shift, row * cell + cell / 2);
                var at = (Math.Clamp((int)(cy / scale), 0, h - 1) * w + Math.Clamp((int)(cx / scale), 0, w - 1)) * 4;
                var light = (px[at + 2] * 54 + px[at + 1] * 183 + px[at] * 19) / 65280.0;
                var radius = Math.Sqrt(1 - light) * cell * 0.66;
                var cover = Math.Clamp(radius - Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) + 0.5, 0, 1);
                var i = (y * nw + x) * 4;
                var t = (int)(cover * 255);
                (to[i], to[i + 1], to[i + 2], to[i + 3]) = (Mix(paper.B, ink.B, t), Mix(paper.G, ink.G, t), Mix(paper.R, ink.R, t), px[at + 3]);
            }
        return (to, nw, nh);
    }
}
