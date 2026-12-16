using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Services;
using LibTessDotNet;

namespace Glowline.Rendering.Stage;

/// <summary>A solid body made of triangles. Built by the processor; it knows nothing about graphics cards.</summary>
public sealed class StageMesh
{
    /// <summary>Floats per corner: place (3), direction (3), picture place (2), how much of the picture it wears (1), color (4 bytes in 1).</summary>
    public const int Stride = 10;

    /// <summary>Letters wider than this shrink to fit, so a long song title never leaves the picture.</summary>
    public const float MaxTextWidth = 6.2f;

    readonly List<float> _corners = new();
    readonly List<uint> _triangles = new();

    // A model comes complete.
    readonly float[]? _allCorners;
    readonly uint[]? _allTriangles;

    /// <summary>A stretch of a model with its own look.</summary>
    public readonly record struct Part(uint First, uint Count, SolidMaterial Look);

    public StageMesh() { }

    StageMesh(float[] corners, uint[] triangles, IReadOnlyList<Part> parts, Vector3 min, Vector3 max) =>
        (_allCorners, _allTriangles, Parts, Min, Max) = (corners, triangles, parts, min, max);

    /// <summary>Empty when the whole body looks the same.</summary>
    public IReadOnlyList<Part> Parts { get; } = Array.Empty<Part>();
    public float[] Corners => _allCorners ?? _corners.ToArray();
    public uint[] Triangles => _allTriangles ?? _triangles.ToArray();
    public int TriangleCount => (_allTriangles?.Length ?? _triangles.Count) / 3;
    /// <summary>How much memory it takes, in numbers of 4 bytes.</summary>
    public int Size => (_allCorners?.Length ?? _corners.Count) + TriangleCount * 3;
    public Vector3 Min { get; private set; } = new(float.MaxValue);
    public Vector3 Max { get; private set; } = new(float.MinValue);
    public bool IsEmpty => TriangleCount == 0;

    static readonly float White = BitConverter.UInt32BitsToSingle(uint.MaxValue);

    uint Corner(Vector3 p, Vector3 n, Vector2 uv = default, float cover = 0)
    {
        var index = (uint)(_corners.Count / Stride);
        _corners.AddRange(new[] { p.X, p.Y, p.Z, n.X, n.Y, n.Z, uv.X, uv.Y, cover, White });
        Min = Vector3.Min(Min, p);
        Max = Vector3.Max(Max, p);
        return index;
    }

    void Triangle(uint a, uint b, uint c) { _triangles.Add(a); _triangles.Add(b); _triangles.Add(c); }

    void Quad(uint a, uint b, uint c, uint d) { Triangle(a, b, c); Triangle(a, c, d); }

    /// <param name="font">The font of letters that don't choose their own.</param>
    public static StageMesh For(StageObject o, string text, FontFamily? font = null) => o.Kind switch
    {
        StageKind.Text => Text(text, o.Font.Length > 0 || font is null ? new FontFamily(o.Font.Length > 0 ? o.Font : "Segoe UI") : font, o.Weight, (float)o.Depth, (float)o.Bevel),
        StageKind.Picture => Picture(o, StageAssets.Picture(o.Asset)),
        StageKind.Model => StageAssets.Model(o.Asset)?.Mesh ?? new StageMesh(),
        _ => Shape(o.Shape, (float)o.Depth, (float)o.Bevel),
    };

    // ------------------------------------------------------------------
    // The user's own pictures and models

    /// <summary>A picture as a solid panel, cut out along its own edge, or alone in the air. Its longest side is 2 units.</summary>
    /// <param name="picture">Null for the song's cover, which is square.</param>
    static StageMesh Picture(StageObject o, StagePicture? picture)
    {
        var aspect = picture?.Aspect ?? 1;
        var half = aspect >= 1 ? new Vector2(1, 1 / aspect) : new Vector2(aspect, 1);
        Vector2 Uv(Vector2 p, float facing) => new(0.5f + p.X * facing / half.X / 2, 0.5f - p.Y / half.Y / 2);
        var (depth, bevel) = (Math.Max(0.02f, (float)o.Depth), (float)o.Bevel * Math.Min(0.06f, Math.Min(half.X, half.Y) * 0.2f));
        switch (o.PictureStyle)
        {
            case StagePictureStyle.Clear:
                var mesh = new StageMesh();
                var line = RoundedRect(half, (float)o.Corner, steps: 12);
                for (var facing = -1; facing <= 1; facing += 2)
                {
                    var n = new Vector3(0, 0, facing);
                    var middle = mesh.Corner(default, n, new Vector2(0.5f), 1);
                    var first = middle + 1;
                    foreach (var p in line) mesh.Corner(new Vector3(p, 0), n, Uv(p, facing), 1);
                    for (uint i = 0; i < line.Length; i++)
                    {
                        var next = first + (i + 1) % (uint)line.Length;
                        if (facing > 0) mesh.Triangle(middle, first + i, next);
                        else mesh.Triangle(middle, next, first + i);
                    }
                }
                return mesh;
            case StagePictureStyle.Cutout when picture is { Outline.Count: > 0 }:
                // Both sides show the picture, turned so each half of it stays over its own place.
                return Extrude(picture.Outline.Select(c => c.Select(p => new Vector2(p.X * 2 * half.X, p.Y * 2 * half.Y)).ToArray()).ToList(),
                    depth, bevel * 0.6f, rings: 2, (p, _) => Uv(p, 1));
            default:
                return Extrude(new[] { RoundedRect(half, (float)o.Corner, steps: 12) }, depth, bevel, rings: 3, Uv);
        }
    }

    static Vector2[] RoundedRect(Vector2 half, float corner, int steps)
    {
        var radius = Math.Clamp(corner, 0.002f, 0.5f) * 2 * Math.Min(half.X, half.Y) * 0.999f;
        var points = new List<Vector2>();
        for (var c = 0; c < 4; c++)
        {
            var center = new Vector2(c is 0 or 3 ? half.X - radius : radius - half.X, c < 2 ? half.Y - radius : radius - half.Y);
            for (var i = 0; i <= steps; i++)
            {
                var a = (c + i / (float)steps) * MathF.PI / 2;
                points.Add(center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius);
            }
        }
        return points.ToArray();
    }

    /// <summary>A model that was already opened, as it is.</summary>
    public static StageMesh From(SolidModel m)
    {
        var count = m.Corners.Length / SolidModel.Stride;
        var corners = new float[count * Stride];
        for (var i = 0; i < count; i++)
        {
            Array.Copy(m.Corners, i * SolidModel.Stride, corners, i * Stride, 8);
            corners[i * Stride + 8] = 1;
            corners[i * Stride + 9] = m.Corners[i * SolidModel.Stride + 8];
        }
        return new StageMesh(corners, m.Indices, m.Parts.Select(p => new Part((uint)p.FirstIndex, (uint)p.Indices, p.Material)).ToList(), m.Min, m.Max);
    }

    public static StageMesh Shape(StageShape shape, float depth, float bevel) => shape switch
    {
        StageShape.Sphere => Lathe(Arc(0, 0, 1, -90, 90, 48), 96, cover: 1),
        StageShape.Torus => Tube(t => new Vector3(MathF.Cos(t), MathF.Sin(t), 0) * 0.82f, 0.1f + depth * 0.5f, 160, 32),
        StageShape.Knot => Tube(Trefoil, 0.08f + depth * 0.45f, 360, 24),
        StageShape.Cylinder => Lathe(RoundedCylinder(0.7f, 0.9f, bevel * 0.3f), 96),
        StageShape.Cone => Lathe(RoundedCone(0.85f, 0.95f, 0.02f + bevel * 0.2f), 96),
        StageShape.Capsule => Lathe(CapsuleLine(0.5f, 0.55f), 64),
        StageShape.Gem => Gem(),
        StageShape.Star => Extrude(new[] { StarLine() }, Math.Max(0.06f, depth), bevel * 0.16f, rings: 4),
        StageShape.Heart => Extrude(new[] { HeartLine() }, Math.Max(0.06f, depth), bevel * 0.24f, rings: 5),
        StageShape.Card => Extrude(new[] { CardLine(0.04f + bevel * 0.3f) }, Math.Max(0.02f, depth * 0.35f), 0.03f, rings: 3),
        StageShape.Disc => Disc(),
        _ => RoundedCube(0.75f, bevel * 0.35f),
    };

    // ------------------------------------------------------------------
    // Solid letters

    /// <summary>Solid letters: the outline comes from the font, overlaps are merged and the edges are rounded.</summary>
    public static StageMesh Text(string text, FontFamily font, string weight, float depth, float bevel)
    {
        if (string.IsNullOrWhiteSpace(text)) return new StageMesh();
        var flat = Lay(text, Face(font, weight)).BuildGeometry(new System.Windows.Point(0, 0))?.GetFlattenedPathGeometry(0.15, ToleranceType.Absolute);
        if (flat is null || flat.Bounds.IsEmpty) return new StageMesh();
        var middle = new System.Windows.Point((flat.Bounds.Left + flat.Bounds.Right) / 2, (flat.Bounds.Top + flat.Bounds.Bottom) / 2);
        return Letters(flat, middle, Math.Min(1, MaxTextWidth / Math.Max(0.01, flat.Bounds.Width / em)), weight, depth, bevel, rings: 3);
    }

    /// <summary>One word of the lyrics: it starts at 0 and stands on its base line, so words make a row. Lighter than a title.</summary>
    public static StageMesh Word(string text, Typeface face, string weight, float depth, float bevel)
    {
        var laid = Lay(text, face);
        var flat = laid.BuildGeometry(new System.Windows.Point(0, 0))?.GetFlattenedPathGeometry(0.3, ToleranceType.Absolute);
        return flat is null || flat.Bounds.IsEmpty ? new StageMesh() : Letters(flat, new System.Windows.Point(0, laid.Baseline), 1, weight, depth, bevel, rings: 2);
    }

    /// <summary>How far a text reaches, in letter sizes, spaces included.</summary>
    public static float Advance(string text, Typeface face) => (float)(Lay(text, face).WidthIncludingTrailingWhitespace / em);

    public static Typeface Face(FontFamily font, string weight) => new(font, FontStyles.Normal, WeightOf(weight), FontStretches.Normal);

    const double em = 100;

    static FormattedText Lay(string text, Typeface face) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, em, Brushes.Black, 1);

    static StageMesh Letters(PathGeometry flat, System.Windows.Point origin, double fit, string weight, float depth, float bevel, int rings)
    {
        var (cx, cy) = (origin.X, origin.Y);
        var tess = new Tess();
        foreach (var figure in flat.Figures)
        {
            var points = new List<ContourVertex>();
            void Put(System.Windows.Point p) => points.Add(Vertex((float)((p.X - cx) / em * fit), (float)((cy - p.Y) / em * fit)));
            Put(figure.StartPoint);
            foreach (var segment in figure.Segments)
            {
                if (segment is PolyLineSegment poly) foreach (var p in poly.Points) Put(p);
                else if (segment is LineSegment line) Put(line.Point);
            }
            if (points.Count > 2) tess.AddContour(points.ToArray());
        }
        tess.Tessellate(WindingRule.NonZero, ElementType.BoundaryContours, 0, null, new Vec3 { X = 0, Y = 0, Z = 1 });

        var contours = new List<Vector2[]>();
        for (var e = 0; e < tess.ElementCount; e++)
        {
            var start = tess.Elements[e * 2];
            var c = new List<Vector2>();
            for (var i = 0; i < tess.Elements[e * 2 + 1]; i++)
            {
                var p = new Vector2(tess.Vertices[start + i].Position.X, tess.Vertices[start + i].Position.Y);
                if (c.Count == 0 || Vector2.DistanceSquared(c[^1], p) > 1e-8f) c.Add(p);
            }
            if (c.Count > 2 && Vector2.DistanceSquared(c[^1], c[0]) < 1e-8f) c.RemoveAt(c.Count - 1);
            if (c.Count >= 3) contours.Add(c.ToArray());
        }
        // A thin letter cannot hold a wide round edge.
        var room = weight switch { "Light" => 0.016f, "Normal" => 0.026f, "Medium" => 0.032f, "SemiBold" => 0.038f, _ => 0.046f };
        return Extrude(contours, Math.Max(0.02f, depth) * (float)fit, bevel * room * (float)fit, rings);
    }

    static FontWeight WeightOf(string weight) => weight switch
    {
        "Light" => FontWeights.Light,
        "Normal" => FontWeights.Normal,
        "Medium" => FontWeights.Medium,
        "SemiBold" => FontWeights.SemiBold,
        "Bold" => FontWeights.Bold,
        _ => FontWeights.Black,
    };

    static ContourVertex Vertex(float x, float y) => new() { Position = new Vec3 { X = x, Y = y, Z = 0 } };

    // ------------------------------------------------------------------
    // Flat outlines given a body, with rounded edges

    /// <param name="picture">Where a point of the front (+1) or the back (-1) is on the picture it wears.</param>
    static StageMesh Extrude(IReadOnlyList<Vector2[]> contours, float depth, float bevel, int rings, Func<Vector2, float, Vector2>? picture = null)
    {
        var mesh = new StageMesh();
        if (contours.Count == 0) return mesh;
        float area = 0;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var c in contours)
            for (var i = 0; i < c.Length; i++)
            {
                var q = c[(i + 1) % c.Length];
                area += c[i].X * q.Y - q.X * c[i].Y;
                min = Vector2.Min(min, c[i]);
                max = Vector2.Max(max, c[i]);
            }
        if (area < 0) foreach (var c in contours) Array.Reverse(c);

        var half = depth / 2;
        bevel = Math.Min(bevel, half * 0.98f);
        if (bevel < 0.0015f) { bevel = 0; rings = 0; }
        var size = max - min;
        var side = Math.Max(size.X, size.Y);
        var middle = (min + max) / 2;
        // The cover keeps its shape: the picture is a square around the outline.
        Vector2 Uv(Vector2 p, float facing) => picture?.Invoke(p, facing) ?? new((p.X - middle.X) * facing / side + 0.5f, 0.5f - (p.Y - middle.Y) / side);

        var caps = new Tess();
        foreach (var c in contours)
        {
            var n = c.Length;
            var edge = new Vector2[n];
            for (var i = 0; i < n; i++)
            {
                var d = Vector2.Normalize(c[(i + 1) % n] - c[i]);
                edge[i] = new Vector2(d.Y, -d.X);
            }
            var move = new Vector2[n];
            var smooth = new Vector2[n];
            var soft = new bool[n];
            for (var i = 0; i < n; i++)
            {
                var a = edge[(i + n - 1) % n];
                var b = edge[i];
                var mid = a + b;
                mid = mid.LengthSquared() < 1e-6f ? b : Vector2.Normalize(mid);
                smooth[i] = mid;
                soft[i] = Vector2.Dot(a, b) > 0.8f;
                move[i] = mid * Math.Min(1.8f, 1 / Math.Max(0.35f, Vector2.Dot(mid, b)));
            }
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                var ni = new Vector3(soft[i] ? smooth[i] : edge[i], 0);
                var nj = new Vector3(soft[j] ? smooth[j] : edge[i], 0);
                var wall = half - bevel;
                mesh.Quad(mesh.Corner(new(c[i], -wall), ni), mesh.Corner(new(c[j], -wall), nj),
                    mesh.Corner(new(c[j], wall), nj), mesh.Corner(new(c[i], wall), ni));
                for (var facing = -1; facing <= 1; facing += 2)
                {
                    for (var r = 0; r < rings; r++)
                    {
                        var (s0, c0) = MathF.SinCos(r * MathF.PI / 2 / rings);
                        var (s1, c1) = MathF.SinCos((r + 1) * MathF.PI / 2 / rings);
                        var z = new Vector3(0, 0, facing);
                        uint Ring(int k, Vector3 normal, float sin, float cos) =>
                            mesh.Corner(new(c[k] - move[k] * (bevel * (1 - cos)), facing * (wall + bevel * sin)), Vector3.Normalize(normal * cos + z * sin));
                        var q = (Ring(i, ni, s0, c0), Ring(j, nj, s0, c0), Ring(j, nj, s1, c1), Ring(i, ni, s1, c1));
                        if (facing > 0) mesh.Quad(q.Item1, q.Item2, q.Item3, q.Item4);
                        else mesh.Quad(q.Item4, q.Item3, q.Item2, q.Item1);
                    }
                }
            }
            var cap = new ContourVertex[n];
            for (var i = 0; i < n; i++)
            {
                var p = c[i] - move[i] * bevel;
                cap[i] = Vertex(p.X, p.Y);
            }
            caps.AddContour(cap);
        }
        caps.Tessellate(WindingRule.Positive, ElementType.Polygons, 3, null, new Vec3 { X = 0, Y = 0, Z = 1 });
        for (var facing = -1; facing <= 1; facing += 2)
        {
            var first = (uint)(mesh._corners.Count / Stride);
            for (var i = 0; i < caps.VertexCount; i++)
            {
                var p = new Vector2(caps.Vertices[i].Position.X, caps.Vertices[i].Position.Y);
                mesh.Corner(new(p, facing * half), new(0, 0, facing), Uv(p, facing), 1);
            }
            for (var i = 0; i < caps.ElementCount; i++)
            {
                var (a, b, c) = (caps.Elements[i * 3], caps.Elements[i * 3 + 1], caps.Elements[i * 3 + 2]);
                if (a < 0 || b < 0 || c < 0) continue;
                if (facing > 0) mesh.Triangle(first + (uint)a, first + (uint)b, first + (uint)c);
                else mesh.Triangle(first + (uint)a, first + (uint)c, first + (uint)b);
            }
        }
        return mesh.Outward();
    }

    static Vector2[] StarLine()
    {
        var points = new Vector2[10];
        for (var i = 0; i < 10; i++)
        {
            var a = MathF.PI / 2 + i * MathF.PI / 5;
            points[i] = new Vector2(MathF.Cos(a), MathF.Sin(a)) * (i % 2 == 0 ? 1f : 0.48f);
        }
        return points;
    }

    static Vector2[] HeartLine()
    {
        // The right half, from the cleft down to the tip. The tip is a small arc: a sharp one has no room for a rounded edge.
        const int dense = 2000;
        const float tip = 0.25f;
        static Vector2 At(float t)
        {
            var s = MathF.Sin(t);
            return new Vector2(16 * s * s * s, 13 * MathF.Cos(t) - 5 * MathF.Cos(2 * t) - 2 * MathF.Cos(3 * t) - MathF.Cos(4 * t) + 2.5f) / 17;
        }
        var line = new List<Vector2>();
        for (var i = 0; i <= dense; i++) line.Add(At(i * MathF.PI / dense));
        // Back from the tip to where a circle centered on the axis touches the side with the wanted radius.
        var last = dense - 1;
        Vector2 normal = default;
        float radius = 0;
        for (; last > dense / 2; last--)
        {
            var d = Vector2.Normalize(line[last + 1] - line[last - 1]);
            normal = new Vector2(-d.Y, d.X);
            if (normal.X < 0) normal = -normal;
            radius = normal.X > 1e-4f ? line[last].X / normal.X : 0;
            if (radius >= tip) break;
        }
        var lengths = new float[last + 1];
        for (var i = 1; i <= last; i++) lengths[i] = lengths[i - 1] + Vector2.Distance(line[i], line[i - 1]);
        // Evenly spaced, so no two points crowd together.
        const int steps = 56;
        var half = new List<Vector2>();
        for (int k = 0, at = 1; k < steps; k++)
        {
            var want = (k + 0.5f) / steps * lengths[last];
            while (at < last && lengths[at] < want) at++;
            half.Add(Vector2.Lerp(line[at - 1], line[at], (want - lengths[at - 1]) / Math.Max(1e-6f, lengths[at] - lengths[at - 1])));
        }
        var center = line[last] - normal * radius;
        var from = MathF.Atan2(normal.Y, normal.X);
        for (var k = 0; k < 8; k++)
        {
            var a = from + (-MathF.PI / 2 - from) * k / 8;
            half.Add(center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius);
        }
        var points = new List<Vector2>(half) { new(0, center.Y - radius) };
        for (var k = half.Count - 1; k >= 0; k--) points.Add(new Vector2(-half[k].X, half[k].Y));
        return points.ToArray();
    }

    static Vector2[] CardLine(float radius)
    {
        const int steps = 12;
        const float half = 0.95f;
        var points = new List<Vector2>();
        for (var corner = 0; corner < 4; corner++)
        {
            var center = new Vector2(corner is 0 or 3 ? half - radius : radius - half, corner < 2 ? half - radius : radius - half);
            for (var i = 0; i <= steps; i++)
            {
                var a = (corner + i / (float)steps) * MathF.PI / 2;
                points.Add(center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius);
            }
        }
        return points.ToArray();
    }

    // ------------------------------------------------------------------
    // Bodies of revolution (around Y)

    readonly record struct Rim(float Radius, float Y, Vector2 Normal);

    static List<Rim> Arc(float cx, float cy, float radius, float from, float to, int steps)
    {
        var line = new List<Rim>();
        for (var i = 0; i <= steps; i++)
        {
            var a = (from + (to - from) * i / steps) * MathF.PI / 180;
            var n = new Vector2(MathF.Cos(a), MathF.Sin(a));
            line.Add(new Rim(Math.Max(0, cx + n.X * radius), cy + n.Y * radius, n));
        }
        return line;
    }

    static List<Rim> RoundedCylinder(float radius, float half, float edge)
    {
        edge = Math.Clamp(edge, 0.004f, radius * 0.9f);
        var line = new List<Rim> { new(0, -half, new(0, -1)) };
        line.AddRange(Arc(radius - edge, edge - half, edge, -90, 0, 10));
        line.AddRange(Arc(radius - edge, half - edge, edge, 0, 90, 10));
        line.Add(new Rim(0, half, new(0, 1)));
        return line;
    }

    static List<Rim> RoundedCone(float radius, float half, float edge)
    {
        var slope = MathF.Atan2(2 * half, radius) * 180 / MathF.PI;
        var tilt = 90 - slope;
        var line = new List<Rim> { new(0, -half, new(0, -1)) };
        line.AddRange(Arc(radius - edge, edge - half, edge, -90, tilt, 12));
        var top = Math.Min(0.06f, edge);
        line.AddRange(Arc(0, half - top, top, tilt, 90, 10));
        return line;
    }

    static List<Rim> CapsuleLine(float radius, float straight)
    {
        var line = Arc(0, -straight, radius, -90, 0, 20);
        line.AddRange(Arc(0, straight, radius, 0, 90, 20));
        return line;
    }

    static StageMesh Lathe(IReadOnlyList<Rim> line, int around, float cover = 1)
    {
        var mesh = new StageMesh();
        var length = 0f;
        for (var i = 1; i < line.Count; i++) length += Vector2.Distance(new(line[i].Radius, line[i].Y), new(line[i - 1].Radius, line[i - 1].Y));
        var run = 0f;
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0) run += Vector2.Distance(new(line[i].Radius, line[i].Y), new(line[i - 1].Radius, line[i - 1].Y));
            for (var j = 0; j <= around; j++)
            {
                // The seam is at the back.
                var a = j * MathF.Tau / around - MathF.PI / 2;
                var (sin, cos) = MathF.SinCos(a);
                var n = new Vector3(line[i].Normal.X * -cos, line[i].Normal.Y, line[i].Normal.X * sin);
                mesh.Corner(new Vector3(line[i].Radius * -cos, line[i].Y, line[i].Radius * sin), n,
                    new Vector2(2f * j / around, 1 - run / Math.Max(0.001f, length)), cover);
            }
        }
        for (var i = 0; i + 1 < line.Count; i++)
        for (var j = 0; j < around; j++)
        {
            var a = (uint)(i * (around + 1) + j);
            var b = a + (uint)(around + 1);
            mesh.Quad(a, a + 1, b + 1, b);
        }
        return mesh.Outward();
    }

    static StageMesh Tube(Func<float, Vector3> path, float radius, int along, int around)
    {
        var mesh = new StageMesh();
        radius = Math.Min(radius, 0.5f);
        for (var i = 0; i <= along; i++)
        {
            var t = i * MathF.Tau / along;
            var p = path(t);
            var forward = Vector3.Normalize(path(t + 0.002f) - path(t - 0.002f));
            var bend = path(t + 0.01f) + path(t - 0.01f) - 2 * p;
            bend -= forward * Vector3.Dot(bend, forward);
            var normal = -Vector3.Normalize(bend);
            var side = Vector3.Cross(forward, normal);
            for (var j = 0; j <= around; j++)
            {
                var (sin, cos) = MathF.SinCos(j * MathF.Tau / around);
                var n = normal * cos + side * sin;
                mesh.Corner(p + n * radius, n, new Vector2(4f * i / along, (float)j / around), 1);
            }
        }
        for (var i = 0; i < along; i++)
        for (var j = 0; j < around; j++)
        {
            var a = (uint)(i * (around + 1) + j);
            var b = a + (uint)(around + 1);
            mesh.Quad(a, b, b + 1, a + 1);
        }
        return mesh.Outward();
    }

    static Vector3 Trefoil(float t) => new Vector3(MathF.Sin(t) + 2 * MathF.Sin(2 * t), MathF.Cos(t) - 2 * MathF.Cos(2 * t), -MathF.Sin(3 * t) * 1.3f) * 0.33f;

    // ------------------------------------------------------------------
    // The rest

    static StageMesh RoundedCube(float half, float edge)
    {
        var mesh = new StageMesh();
        edge = Math.Clamp(edge, 0.004f, half);
        var inner = half - edge;
        const int round = 8;
        var line = new List<float>();
        for (var i = 0; i <= round; i++) line.Add(-inner - edge * MathF.Tan((1 - i / (float)round) * MathF.PI / 4));
        for (var i = 0; i <= round; i++) line.Add(inner + edge * MathF.Tan(i / (float)round * MathF.PI / 4));
        var axes = new[]
        {
            (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
            (Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY), (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ), (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
        };
        foreach (var (front, right, up) in axes)
        {
            var first = (uint)(mesh._corners.Count / Stride);
            foreach (var v in line)
            foreach (var u in line)
            {
                var raw = front * half + right * u + up * v;
                var core = Vector3.Clamp(raw, new Vector3(-inner), new Vector3(inner));
                var out_ = raw - core;
                var n = out_.LengthSquared() < 1e-12f ? front : Vector3.Normalize(out_);
                mesh.Corner(core + n * edge, n, new Vector2(u / half * 0.5f + 0.5f, 0.5f - v / half * 0.5f), 1);
            }
            var w = (uint)line.Count;
            for (uint y = 0; y + 1 < w; y++)
            for (uint x = 0; x + 1 < w; x++)
                mesh.Quad(first + y * w + x, first + y * w + x + 1, first + (y + 1) * w + x + 1, first + (y + 1) * w + x);
        }
        return mesh.Outward();
    }

    /// <summary>A cut stone: flat facets, so every one catches the light on its own.</summary>
    static StageMesh Gem()
    {
        var mesh = new StageMesh();
        const int sides = 8;
        Vector3 On(float radius, float y, float turn)
        {
            var a = turn * MathF.Tau / sides;
            return new Vector3(MathF.Sin(a) * radius, y, MathF.Cos(a) * radius);
        }
        void Facet(params Vector3[] p)
        {
            var n = Vector3.Normalize(Vector3.Cross(p[1] - p[0], p[2] - p[0]));
            if (Vector3.Dot(n, p[0] + p[1] + p[2]) < 0) { n = -n; Array.Reverse(p); }
            var first = mesh.Corner(p[0], n, new(0.5f, 0), 1);
            mesh.Corner(p[1], n, new(0, 1), 1);
            for (var i = 2; i < p.Length; i++)
            {
                var last = mesh.Corner(p[i], n, new(1, 1), 1);
                mesh.Triangle(first, last - 1, last);
            }
        }
        var table = new Vector3[sides];
        for (var i = 0; i < sides; i++)
        {
            Vector3 t0 = On(0.55f, 0.55f, i), t1 = On(0.55f, 0.55f, i + 1), mid = On(0.86f, 0.36f, i + 0.5f);
            Vector3 g0 = On(1, 0.12f, i), g1 = On(1, 0.12f, i + 1);
            table[i] = t0;
            Facet(t0, t1, mid);
            Facet(t0, mid, g0);
            Facet(t1, g1, mid);
            Facet(mid, g1, g0);
            var low = On(0.52f, -0.45f, i + 0.5f);
            Facet(g0, g1, low);
            Facet(low, On(0.52f, -0.45f, i - 0.5f), g0);
            Facet(low, new Vector3(0, -0.95f, 0), On(0.52f, -0.45f, i - 0.5f));
        }
        Facet(table);
        return mesh;
    }

    /// <summary>A record: grooves in the object's color and the cover on its label.</summary>
    static StageMesh Disc()
    {
        var mesh = new StageMesh();
        const int around = 128;
        const float half = 0.02f, label = 0.36f, hole = 0.03f;
        void Rings(IReadOnlyList<(float R, float Z, Vector2 N)> line, float cover)
        {
            var first = (uint)(mesh._corners.Count / Stride);
            foreach (var (r, z, n) in line)
                for (var j = 0; j <= around; j++)
                {
                    var (sin, cos) = MathF.SinCos(j * MathF.Tau / around);
                    var facing = z < 0 ? -1 : 1;
                    mesh.Corner(new Vector3(cos * r, sin * r, z), Vector3.Normalize(new Vector3(cos * n.X, sin * n.X, n.Y)),
                        new Vector2(0.5f + facing * cos * r / label * 0.5f, 0.5f - sin * r / label * 0.5f), cover);
                }
            for (var i = 0; i + 1 < line.Count; i++)
            for (var j = 0; j < around; j++)
            {
                var a = first + (uint)(i * (around + 1) + j);
                var b = a + around + 1;
                mesh.Quad(a, b, b + 1, a + 1);
            }
        }
        for (var facing = -1; facing <= 1; facing += 2)
        {
            Rings(new[] { (hole, facing * (half + 0.004f), new Vector2(0, facing)), (label, facing * (half + 0.004f), new Vector2(0, facing)) }, 1);
            var grooves = new List<(float, float, Vector2)>();
            const int count = 60;
            for (var i = 0; i <= count; i++)
            {
                var r = label + (0.97f - label) * i / count;
                // A wider flat band now and then, like the gap between two songs.
                var wave = i % 15 == 0 ? 0 : i % 2 == 0 ? 0.16f : -0.16f;
                grooves.Add((r, facing * half, Vector2.Normalize(new Vector2(wave, facing))));
            }
            Rings(grooves, 0);
        }
        Rings(new[] { (0.97f, half, new Vector2(0.7f, 0.7f)), (1f, 0f, new Vector2(1, 0.001f)), (0.97f, -half, new Vector2(0.7f, -0.7f)) }, 0);
        Rings(new[] { (hole, -half - 0.004f, new Vector2(-1, 0)), (hole, half + 0.004f, new Vector2(-1, 0)) }, 0);
        return mesh.Outward();
    }

    /// <summary>Turns every triangle so its front is the side its corners point to.</summary>
    StageMesh Outward()
    {
        Vector3 At(uint i, int offset) => new(_corners[(int)i * Stride + offset], _corners[(int)i * Stride + offset + 1], _corners[(int)i * Stride + offset + 2]);
        for (var i = 0; i < _triangles.Count; i += 3)
        {
            var (a, b, c) = (_triangles[i], _triangles[i + 1], _triangles[i + 2]);
            var face = Vector3.Cross(At(b, 0) - At(a, 0), At(c, 0) - At(a, 0));
            if (Vector3.Dot(face, At(a, 3) + At(b, 3) + At(c, 3)) < 0) (_triangles[i + 1], _triangles[i + 2]) = (c, b);
        }
        return this;
    }
}
