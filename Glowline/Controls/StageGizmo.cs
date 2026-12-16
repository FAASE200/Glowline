using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using Glowline.Models;
using Vector = System.Windows.Vector;

namespace Glowline.Controls;

public enum StageTool { Move, Rotate, Scale }

/// <summary>Something the pointer can grab over the 3D picture.</summary>
public enum GizmoPart
{
    None, X, Y, Z,
    /// <summary>The plane without one axis: PlaneY moves over the ground.</summary>
    PlaneX, PlaneY, PlaneZ,
    /// <summary>The white ring: along the view, or all sizes at once.</summary>
    Free,
    // The ball of axes in the corner.
    BallX, BallY, BallZ, BallBackX, BallBackY, BallBackZ, Ball,
    Camera, Aim,
}

/// <summary>Everything the layer draws. It is drawn again only when something here changes.</summary>
public readonly record struct GizmoScene(
    StageView View, Rect Area, bool Shown, Vector3 Center, Matrix4x4 Axes, StageTool Tool, GizmoPart Hover, GizmoPart Active, bool Ball,
    StageView? Camera, Vector3 Aim, bool CameraSelected, (Vector3 Min, Vector3 Max, Matrix4x4 World)? Box, bool Locked, string Note);

/// <summary>
/// The handles of the 3D editor over the picture: arrows to move, rings to turn and boxes to size, the camera of the design
/// as a wire, and the ball of axes that turns the view.
/// </summary>
public sealed class StageGizmo : FrameworkElement
{
    public static readonly Color[] AxisColors = { Color.FromRgb(0xF2, 0x4B, 0x5E), Color.FromRgb(0x7E, 0xC2, 0x2E), Color.FromRgb(0x3F, 0x8C, 0xFF) };
    static readonly Color Chosen = Color.FromRgb(0xFF, 0xC2, 0x4A);
    static readonly Color Orange = Color.FromRgb(0xFF, 0x9A, 0x3C);
    static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    const double Length = 92, Grab = 9, BallRadius = 44;

    GizmoScene _scene;
    static readonly Dictionary<(Color, double, bool), Pen> Pens = new();

    /// <summary>Takes every click of its surface: the free view. Otherwise only what can be grabbed.</summary>
    public bool Solid { get; set; }
    /// <summary>A change with the keyboard is going on: the whole surface follows the pointer.</summary>
    public bool Busy { get; set; }

    public GizmoScene Scene
    {
        get => _scene;
        set
        {
            if (_scene == value) return;
            _scene = value;
            InvalidateVisual();
        }
    }

    Point BallCenter => new(ActualWidth - BallRadius - 22, BallRadius + 22);

    protected override HitTestResult? HitTestCore(PointHitTestParameters p) =>
        Solid || Busy || Over(p.HitPoint) != GizmoPart.None ? new PointHitTestResult(this, p.HitPoint) : null;

    // ------------------------------------------------------------------ where things are

    public Point? Screen(Vector3 world) => _scene.View.Project(world) is { } p ? new Point(_scene.Area.X + p.X * _scene.Area.Width, _scene.Area.Y + p.Y * _scene.Area.Height) : null;

    /// <summary>The ray under a point of this layer.</summary>
    public (Vector3 Origin, Vector3 Direction) Ray(Point p) =>
        _scene.View.Ray((p.X - _scene.Area.X) / Math.Max(1, _scene.Area.Width), (p.Y - _scene.Area.Y) / Math.Max(1, _scene.Area.Height));

    Vector3 Right => new(_scene.View.View.M11, _scene.View.View.M21, _scene.View.View.M31);
    Vector3 Up => new(_scene.View.View.M12, _scene.View.View.M22, _scene.View.View.M32);
    /// <summary>From the stage towards the one who looks.</summary>
    public Vector3 Toward => new(_scene.View.View.M13, _scene.View.View.M23, _scene.View.View.M33);

    /// <summary>The length on the stage that takes one pixel next to the center of the handles.</summary>
    public float UnitsPerPixel
    {
        get
        {
            if (Screen(_scene.Center) is not { } a || Screen(_scene.Center + Right * 0.1f) is not { } b) return 0;
            var pixels = (b - a).Length;
            return pixels > 1e-4 ? (float)(0.1 / pixels) : 0;
        }
    }

    public Vector3 Axis(int i) => Vector3.Normalize(i switch
    {
        0 => new Vector3(_scene.Axes.M11, _scene.Axes.M12, _scene.Axes.M13),
        1 => new Vector3(_scene.Axes.M21, _scene.Axes.M22, _scene.Axes.M23),
        _ => new Vector3(_scene.Axes.M31, _scene.Axes.M32, _scene.Axes.M33),
    });

    static double Apart(Point p, Point a, Point b)
    {
        var (ab, ap) = (b - a, p - a);
        var t = ab.LengthSquared < 1e-6 ? 0 : Math.Clamp((ap.X * ab.X + ap.Y * ab.Y) / ab.LengthSquared, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    List<(Point At, bool Front)> Ring(int axis, float radius)
    {
        var (u, v) = (Axis((axis + 1) % 3), Axis((axis + 2) % 3));
        var points = new List<(Point, bool)>(65);
        for (var i = 0; i <= 64; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 64);
            var out3 = u * cos + v * sin;
            if (Screen(_scene.Center + out3 * radius) is { } p) points.Add((p, Vector3.Dot(out3, Toward) > -0.03f));
        }
        return points;
    }

    /// <summary>What is under a point, the smallest things first.</summary>
    public GizmoPart Over(Point p)
    {
        if (_scene.Ball)
        {
            var from = p - BallCenter;
            if (from.Length < BallRadius + 10)
            {
                foreach (var (part, at, _, _) in BallSpots().Reverse()) if ((p - at).Length < 11) return part;
                return GizmoPart.Ball;
            }
        }
        if (_scene.Shown && Screen(_scene.Center) is { } c && UnitsPerPixel is var unit and > 0)
        {
            var reach = (float)(Length * unit);
            if (_scene.Tool == StageTool.Rotate)
            {
                var (best, near) = (GizmoPart.None, Grab);
                for (var i = 0; i < 3; i++)
                {
                    var ring = Ring(i, reach);
                    for (var k = 1; k < ring.Count; k++)
                        if (ring[k].Front && Apart(p, ring[k - 1].At, ring[k].At) is var d && d < near) (best, near) = (GizmoPart.X + i, d);
                }
                if (best != GizmoPart.None) return best;
                if (Math.Abs((p - c).Length - Length * 1.2) < 7) return GizmoPart.Free;
            }
            else
            {
                if ((p - c).Length < 13) return GizmoPart.Free;
                var (best, near) = (GizmoPart.None, Grab);
                for (var i = 0; i < 3; i++)
                {
                    if (Math.Abs(Vector3.Dot(Axis(i), Toward)) > 0.97f) continue;
                    if (Screen(_scene.Center + Axis(i) * reach * 0.2f) is { } a && Screen(_scene.Center + Axis(i) * reach * 1.12f) is { } b && Apart(p, a, b) is var d && d < near) (best, near) = (GizmoPart.X + i, d);
                }
                // Right on an arrow, the arrow; next to it, the squares.
                if (best != GizmoPart.None && near < 4) return best;
                if (_scene.Tool == StageTool.Move)
                    for (var i = 0; i < 3; i++)
                        if (Square(i, reach) is { } corners && Inside(p, corners)) return GizmoPart.PlaneX + i;
                if (best != GizmoPart.None) return best;
            }
        }
        if (_scene.Camera is not null && CameraLines() is { } wire)
        {
            if (_scene.CameraSelected && Screen(_scene.Aim) is { } aim && (p - aim).Length < 11) return GizmoPart.Aim;
            if (wire.Any(l => Apart(p, l.A, l.B) < 6)) return GizmoPart.Camera;
        }
        return GizmoPart.None;
    }

    Point[]? Square(int normal, float reach)
    {
        // Seen from its edge it could not be grabbed.
        if (Math.Abs(Vector3.Dot(Axis(normal), Toward)) < 0.12f) return null;
        var (u, v) = (Axis((normal + 1) % 3) * reach, Axis((normal + 2) % 3) * reach);
        var corners = new Point[4];
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (i is 0 or 3 ? 0.32f : 0.52f, i < 2 ? 0.32f : 0.52f);
            if (Screen(_scene.Center + u * a + v * b) is not { } p) return null;
            corners[i] = p;
        }
        return corners;
    }

    static bool Inside(Point p, Point[] polygon)
    {
        var inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            if (polygon[i].Y > p.Y != polygon[j].Y > p.Y && p.X < (polygon[j].X - polygon[i].X) * (p.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X) inside = !inside;
        return inside;
    }

    /// <summary>The camera of the design: from its eye to a frame that shows what it sees.</summary>
    List<(Point A, Point B)>? CameraLines()
    {
        if (_scene.Camera is not { } camera) return null;
        var size = Math.Clamp(Vector3.Distance(camera.Eye, _scene.View.Eye) * 0.07f, 0.35f, 1.1f);
        var corners = new Vector3[4];
        for (var i = 0; i < 4; i++)
        {
            var (_, along) = camera.Ray(i is 1 or 2 ? 1 : 0, i < 2 ? 0 : 1);
            corners[i] = camera.Eye + along * size;
        }
        var lines = new List<(Point, Point)>();
        void Add(Vector3 a, Vector3 b) { if (Screen(a) is { } p && Screen(b) is { } q) lines.Add((p, q)); }
        for (var i = 0; i < 4; i++)
        {
            Add(camera.Eye, corners[i]);
            Add(corners[i], corners[(i + 1) % 4]);
        }
        // The little roof says which side is up.
        var up = Vector3.Normalize(corners[0] - corners[3]) * size * 0.16f;
        var side = (corners[1] - corners[0]) * 0.2f;
        var top = (corners[0] + corners[1]) / 2 + up;
        Add(top - side, top + side);
        Add(top - side, top + up * 1.6f);
        Add(top + side, top + up * 1.6f);
        return lines;
    }

    IEnumerable<(GizmoPart Part, Point At, int Axis, bool Front)> BallSpots()
    {
        var spots = new List<(GizmoPart Part, Point At, int Axis, bool Front, float Depth)>();
        for (var i = 0; i < 3; i++)
        {
            var axis = i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
            foreach (var sign in new[] { 1, -1 })
            {
                var to = axis * sign;
                var at = BallCenter + new Vector(Vector3.Dot(to, Right), -Vector3.Dot(to, Up)) * (BallRadius - 10);
                spots.Add(((sign > 0 ? GizmoPart.BallX : GizmoPart.BallBackX) + i, at, i, sign > 0, Vector3.Dot(to, Toward)));
            }
        }
        return spots.OrderBy(s => s.Depth).Select(s => (s.Part, s.At, s.Axis, s.Front));
    }

    // ------------------------------------------------------------------ drawing

    static Pen PenOf(Color color, double thickness, bool dashed = false)
    {
        if (Pens.TryGetValue((color, thickness, dashed), out var pen)) return pen;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (dashed) pen.DashStyle = new DashStyle(new double[] { 3, 4 }, 0);
        pen.Freeze();
        return Pens[(color, thickness, dashed)] = pen;
    }

    static Color Faded(Color c, double amount) => Color.FromArgb((byte)(255 * Math.Clamp(amount, 0, 1)), c.R, c.G, c.B);

    static Brush Paint(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Solid || Busy) dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_scene.Area.Width < 2) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        if (_scene.Camera is not null) DrawCamera(dc);
        if (_scene.Box is { } box) DrawBox(dc, box.Min, box.Max, box.World);
        if (_scene.Shown) DrawHandles(dc);
        if (_scene.Ball) DrawBall(dc);
        dc.Pop();
        if (_scene.Note.Length > 0) DrawNote(dc);
    }

    void DrawCamera(DrawingContext dc)
    {
        var over = _scene.Hover == GizmoPart.Camera;
        var pen = PenOf(_scene.CameraSelected ? Orange : over ? Colors.White : Color.FromArgb(0xD0, 0xC6, 0xCA, 0xD2), _scene.CameraSelected ? 1.8 : 1.3);
        foreach (var (a, b) in CameraLines()!) dc.DrawLine(pen, a, b);
        if (!_scene.CameraSelected || Screen(_scene.Aim) is not { } aim || Screen(_scene.Camera!.Value.Eye) is not { } eye) return;
        dc.DrawLine(PenOf(Faded(Orange, 0.6), 1.2, dashed: true), eye, aim);
        var ring = PenOf(_scene.Hover == GizmoPart.Aim ? Colors.White : Orange, 1.8);
        dc.DrawEllipse(Brushes.Transparent, ring, aim, 7, 7);
        dc.DrawLine(ring, aim + new Vector(-11, 0), aim + new Vector(11, 0));
        dc.DrawLine(ring, aim + new Vector(0, -11), aim + new Vector(0, 11));
    }

    void DrawBox(DrawingContext dc, Vector3 min, Vector3 max, Matrix4x4 world)
    {
        var corners = new Point?[8];
        for (var i = 0; i < 8; i++)
            corners[i] = Screen(Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), world));
        var pen = PenOf(Faded(Orange, 0.85), 1.4, dashed: _scene.Locked);
        for (var i = 0; i < 8; i++)
            for (var bit = 1; bit < 8; bit <<= 1)
                if ((i & bit) == 0 && corners[i] is { } a && corners[i | bit] is { } b)
                {
                    // Only the corners of the box, so that the object itself is not crossed by lines.
                    var ab = b - a;
                    var piece = Math.Min(0.5, 14 / Math.Max(1, ab.Length));
                    dc.DrawLine(pen, a, a + ab * piece);
                    dc.DrawLine(pen, b, b - ab * piece);
                }
    }

    void DrawHandles(DrawingContext dc)
    {
        if (Screen(_scene.Center) is not { } c || UnitsPerPixel is not (> 0 and var unit)) return;
        var reach = (float)(Length * unit);
        var (active, tool) = (_scene.Active, _scene.Tool);
        // While one handle is in use the others leave, and its axis crosses the view.
        if (active != GizmoPart.None)
        {
            for (var i = 0; i < 3; i++)
            {
                var alone = active == GizmoPart.X + i;
                var plane = active is >= GizmoPart.PlaneX and <= GizmoPart.PlaneZ && active != GizmoPart.PlaneX + i;
                if (!alone && !plane) continue;
                if (Screen(_scene.Center - Axis(i) * reach * 14) is { } a && Screen(_scene.Center + Axis(i) * reach * 14) is { } b) dc.DrawLine(PenOf(Faded(AxisColors[i], 0.75), 1.3), a, b);
                else if (Screen(_scene.Center + Axis(i) * reach) is { } one) dc.DrawLine(PenOf(Faded(AxisColors[i], 0.75), 1.3), c, one);
            }
            dc.DrawEllipse(Paint(Chosen), null, c, 3.5, 3.5);
            return;
        }
        Color Tint(GizmoPart part, Color normal) => _scene.Hover == part ? Chosen : normal;
        if (tool == StageTool.Rotate)
        {
            for (var i = 0; i < 3; i++)
            {
                var color = Tint(GizmoPart.X + i, AxisColors[i]);
                var ring = Ring(i, reach);
                for (var k = 1; k < ring.Count; k++)
                    dc.DrawLine(ring[k].Front ? PenOf(color, _scene.Hover == GizmoPart.X + i ? 4 : 2.8) : PenOf(Faded(color, 0.2), 1.2), ring[k - 1].At, ring[k].At);
            }
            dc.DrawEllipse(null, PenOf(Tint(GizmoPart.Free, Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), 1.8), c, Length * 1.2, Length * 1.2);
            return;
        }
        if (tool == StageTool.Move)
            for (var i = 0; i < 3; i++)
                if (Square(i, reach) is { } s)
                {
                    var color = Tint(GizmoPart.PlaneX + i, AxisColors[i]);
                    var shape = new StreamGeometry();
                    using (var g = shape.Open())
                    {
                        g.BeginFigure(s[0], true, true);
                        g.PolyLineTo(s[1..], true, true);
                    }
                    dc.DrawGeometry(Paint(Faded(color, 0.45)), PenOf(color, 1.2), shape);
                }
        // The axes that point away go first.
        foreach (var i in Enumerable.Range(0, 3).OrderBy(i => Vector3.Dot(Axis(i), Toward)))
        {
            var facing = Math.Abs(Vector3.Dot(Axis(i), Toward));
            if (facing > 0.97f || Screen(_scene.Center + Axis(i) * reach * 0.2f) is not { } a || Screen(_scene.Center + Axis(i) * reach) is not { } b) continue;
            var color = Faded(Tint(GizmoPart.X + i, AxisColors[i]), facing > 0.88f ? 0.45 : 1);
            dc.DrawLine(PenOf(color, _scene.Hover == GizmoPart.X + i ? 4 : 2.8), a, b);
            var along = b - a;
            if (along.Length < 1) continue;
            along.Normalize();
            var across = new Vector(-along.Y, along.X);
            var tip = new StreamGeometry();
            using (var g = tip.Open())
            {
                if (tool == StageTool.Move)
                {
                    g.BeginFigure(b + along * 15, true, true);
                    g.PolyLineTo(new[] { b + across * 6.5, b - across * 6.5 }, true, true);
                }
                else
                {
                    g.BeginFigure(b + across * 6, true, true);
                    g.PolyLineTo(new[] { b + across * 6 + along * 12, b - across * 6 + along * 12, b - across * 6 }, true, true);
                }
            }
            dc.DrawGeometry(Paint(color), null, tip);
        }
        dc.DrawEllipse(Brushes.Transparent, PenOf(Tint(GizmoPart.Free, Colors.White), 2), c, 10, 10);
    }

    void DrawBall(DrawingContext dc)
    {
        if (_scene.Hover is >= GizmoPart.BallX and <= GizmoPart.Ball) dc.DrawEllipse(Paint(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)), null, BallCenter, BallRadius + 4, BallRadius + 4);
        foreach (var (part, at, axis, front) in BallSpots())
        {
            var color = AxisColors[axis];
            var over = _scene.Hover == part;
            if (front)
            {
                dc.DrawLine(PenOf(color, 2.4), BallCenter, at);
                dc.DrawEllipse(Paint(over ? Colors.White : color), null, at, 9.5, 9.5);
                var letter = new FormattedText("XYZ"[axis].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, Paint(Color.FromRgb(0x14, 0x15, 0x18)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(letter, at - new Vector(letter.Width / 2, letter.Height / 2));
            }
            else dc.DrawEllipse(Paint(over ? color : Faded(color, 0.28)), PenOf(Faded(color, 0.9), 1.3), at, 7.5, 7.5);
        }
    }

    void DrawNote(DrawingContext dc)
    {
        var text = new FormattedText(_scene.Note, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var at = new Point(12, ActualHeight - text.Height - 18);
        dc.DrawRoundedRectangle(Paint(Color.FromArgb(0xC8, 0x12, 0x13, 0x16)), null, new Rect(at.X - 2, at.Y - 5, text.Width + 18, text.Height + 10), 4, 4);
        dc.DrawText(text, new Point(at.X + 7, at.Y));
    }
}
