using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Glowline;

/// <summary>Files made on the spot for the self-test and the snapshots, as a user would bring them.</summary>
static class QaFiles
{
    /// <summary>A see-through picture: a star with a hole and a gradient.</summary>
    public static string Picture(string folder, string name = "star.png", int size = 400)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var star = new StreamGeometry { FillRule = FillRule.EvenOdd };
            using (var g = star.Open())
            {
                Point At(int i) => new(size / 2.0 + Math.Sin(i * Math.PI / 5) * size * (i % 2 == 0 ? 0.48 : 0.24), size / 2.0 - Math.Cos(i * Math.PI / 5) * size * (i % 2 == 0 ? 0.48 : 0.24));
                g.BeginFigure(At(0), true, true);
                for (var i = 1; i < 10; i++) g.LineTo(At(i), true, false);
            }
            var ring = new CombinedGeometry(GeometryCombineMode.Exclude, star, new EllipseGeometry(new Point(size / 2.0, size / 2.0), size * 0.1, size * 0.1));
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(0xFF, 0xC4, 0x3D), Color.FromRgb(0xFF, 0x4F, 0x8B), 60), null, ring);
        }
        return Save(folder, name, visual, size, size);
    }

    /// <summary>A solid wide picture: stripes and a sun.</summary>
    public static string Poster(string folder, string name = "poster.png", int width = 640, int height = 400)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x1B, 0x2A, 0x6B), Color.FromRgb(0xE8, 0x5D, 0x75), 90), null, new Rect(0, 0, width, height));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xFF, 0xD9, 0x8A)), null, new Point(width * 0.62, height * 0.52), height * 0.24, height * 0.24);
            for (var i = 0; i < 6; i++) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0x1B, 0x14, 0x3A)), null, new Rect(0, height * (0.62 + i * 0.07), width, height * 0.025));
        }
        return Save(folder, name, visual, width, height);
    }

    static string Save(string folder, string name, DrawingVisual visual, int width, int height)
    {
        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        var path = Path.Combine(folder, name);
        using var file = File.Create(path);
        png.Save(file);
        return path;
    }
}
