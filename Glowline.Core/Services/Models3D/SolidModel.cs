using System.Numerics;
using System.Runtime.InteropServices;

namespace Glowline.Services;

public enum ModelProblem { NotAModel, Damaged, Empty, TooBig, Compressed, Unsupported, MissingFile }

/// <summary>Why a model file could not be opened. The problem is what the app explains; the message has the detail.</summary>
public sealed class ModelException : Exception
{
    public ModelProblem Problem { get; }
    public ModelException(ModelProblem problem, string message, Exception? inner = null) : base(message, inner) => Problem = problem;
}

public static class ModelLimits
{
    /// <summary>The file the user picks (text formats are much larger than what is kept of them).</summary>
    public const long MaxSourceBytes = 96L * 1024 * 1024;
    /// <summary>What is kept in the media folder and travels in a .glow.</summary>
    public const long MaxStoredBytes = 32L * 1024 * 1024;
    public const int MaxTriangles = 300_000;
    public const int MaxMaterials = 96;
    public const int MaxPictures = 24;
    public const int MaxNodes = 8192;
}

/// <summary>What is needed from pictures, which the core can't decode by itself.</summary>
public interface IModelPictures
{
    /// <summary>A clean PNG or JPEG no larger than the stage uses, or null when the picture can't be used.</summary>
    byte[]? Clean(byte[] picture);
    /// <summary>The average color, 0 to 1, as it is written in the file; null when it can't be read.</summary>
    Vector4? Average(byte[] picture);
}

public enum SolidAlpha { Solid, Cut, Blend }

/// <summary>How a part of a model looks. Its plain color is in its corners.</summary>
/// <param name="Glow">Light it gives off by itself.</param>
/// <param name="Self">How much of its own color shines without any light.</param>
/// <param name="Picture">The picture it wears, or -1.</param>
public readonly record struct SolidMaterial(float Metal, float Roughness, Vector3 Glow, float Self, int Picture, SolidAlpha Alpha, float Cutoff);

/// <summary>A stretch of the model with one material.</summary>
public readonly record struct SolidPart(SolidMaterial Material, int FirstCorner, int Corners, int FirstIndex, int Indices);

/// <summary>
/// A model ready for the stage: centered, its longest side 2 units long, with one part for each material. It only holds
/// what is drawn; everything else a file may carry (names, scripts, animations, other data) is left behind.
/// </summary>
public sealed class SolidModel
{
    /// <summary>Numbers per corner: place, normal, picture place and color (four bytes, the square root of the light).</summary>
    public const int Stride = 9;

    public required float[] Corners { get; init; }
    public required uint[] Indices { get; init; }
    public required IReadOnlyList<SolidPart> Parts { get; init; }
    /// <summary>PNG or JPEG files.</summary>
    public required IReadOnlyList<byte[]> Pictures { get; init; }
    public Vector3 Min { get; init; }
    public Vector3 Max { get; init; }
    public int Triangles => Indices.Length / 3;

    public static uint Pack(Vector4 linear)
    {
        static uint B(float v) => (uint)Math.Round(Math.Sqrt(Math.Clamp(float.IsFinite(v) ? v : 1, 0, 1)) * 255);
        return B(linear.X) | B(linear.Y) << 8 | B(linear.Z) << 16 | (uint)Math.Round(Math.Clamp(float.IsFinite(linear.W) ? linear.W : 1, 0, 1) * 255) << 24;
    }

    public static Vector4 Unpack(uint color)
    {
        static float L(uint b) => b / 255f * (b / 255f);
        return new Vector4(L(color & 255), L(color >> 8 & 255), L(color >> 16 & 255), (color >> 24) / 255f);
    }
}

/// <summary>Collects triangles in any order and turns them into a <see cref="SolidModel"/>.</summary>
sealed class SolidBuilder
{
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Corner(Vector3 Place, Vector3 Normal, Vector2 Uv, uint Color);

    readonly List<SolidMaterial> _materials = new();
    readonly List<List<Corner>> _triangles = new();
    readonly List<byte[]> _pictures = new();
    int _count;

    public int AddPicture(byte[] picture)
    {
        for (var i = 0; i < _pictures.Count; i++) if (_pictures[i].AsSpan().SequenceEqual(picture)) return i;
        if (_pictures.Count >= ModelLimits.MaxPictures) throw new ModelException(ModelProblem.TooBig, $"The model has more than {ModelLimits.MaxPictures} pictures.");
        _pictures.Add(picture);
        return _pictures.Count - 1;
    }

    /// <summary>Materials that only differ in their color are the same: the color goes in the corners.</summary>
    public int AddMaterial(SolidMaterial m)
    {
        static float Step(float v) => MathF.Round(Math.Clamp(float.IsFinite(v) ? v : 0.5f, 0, 1) * 20) / 20;
        var glow = new Vector3(Math.Clamp(Finite(m.Glow.X), 0, 8), Math.Clamp(Finite(m.Glow.Y), 0, 8), Math.Clamp(Finite(m.Glow.Z), 0, 8));
        m = m with { Metal = Step(m.Metal), Roughness = Step(m.Roughness), Glow = glow, Self = Math.Clamp(Finite(m.Self), 0, 4), Cutoff = m.Alpha == SolidAlpha.Cut ? Step(m.Cutoff) : 0.5f };
        var i = _materials.IndexOf(m);
        if (i >= 0) return i;
        if (_materials.Count >= ModelLimits.MaxMaterials) throw new ModelException(ModelProblem.TooBig, $"The model has more than {ModelLimits.MaxMaterials} materials.");
        _materials.Add(m);
        _triangles.Add(new List<Corner>());
        return _materials.Count - 1;
    }

    static float Finite(float v) => float.IsFinite(v) ? v : 0;

    /// <param name="normals">Null, or zero in some corners, when they have to be worked out.</param>
    /// <param name="color">The plain color of the material, over the one of each corner.</param>
    public void Add(int material, ReadOnlySpan<Vector3> places, ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector2> uvs, ReadOnlySpan<Vector4> colors, ReadOnlySpan<int> indices, Vector4 color, bool flip)
    {
        var into = _triangles[material];
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            var (a, b, c) = (indices[t], indices[t + 1], indices[t + 2]);
            if ((uint)a >= places.Length || (uint)b >= places.Length || (uint)c >= places.Length) throw new ModelException(ModelProblem.Damaged, "A triangle points to a corner that does not exist.");
            if (flip) (b, c) = (c, b);
            var (p, q, r) = (places[a], places[b], places[c]);
            if (!Good(p) || !Good(q) || !Good(r)) throw new ModelException(ModelProblem.Damaged, "The model has corners that are not numbers.");
            if (p == q || q == r || p == r) continue;
            if (++_count > ModelLimits.MaxTriangles) throw new ModelException(ModelProblem.TooBig, $"The model has more than {ModelLimits.MaxTriangles:N0} triangles.");
            into.Add(At(a, p, normals, uvs, colors, color));
            into.Add(At(b, q, normals, uvs, colors, color));
            into.Add(At(c, r, normals, uvs, colors, color));
        }
    }

    static bool Good(Vector3 v) => float.IsFinite(v.X + v.Y + v.Z) && MathF.Abs(v.X) < 1e12f && MathF.Abs(v.Y) < 1e12f && MathF.Abs(v.Z) < 1e12f;

    static Corner At(int i, Vector3 place, ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector2> uvs, ReadOnlySpan<Vector4> colors, Vector4 color)
    {
        var n = i < normals.Length ? normals[i] : default;
        var length = n.Length();
        var uv = i < uvs.Length ? uvs[i] : default;
        return new Corner(place, float.IsFinite(length) && length > 1e-12f ? n / length : default,
            float.IsFinite(uv.X + uv.Y) ? Vector2.Clamp(uv, new Vector2(-1000), new Vector2(1000)) : default, SolidModel.Pack(i < colors.Length ? colors[i] * color : color));
    }

    public SolidModel Build()
    {
        if (_count == 0) throw new ModelException(ModelProblem.Empty, "The model has no surfaces.");
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var list in _triangles)
            foreach (var corner in list) (min, max) = (Vector3.Min(min, corner.Place), Vector3.Max(max, corner.Place));
        var (middle, size) = (min / 2 + max / 2, max - min);
        var longest = Math.Max(size.X, Math.Max(size.Y, size.Z));
        if (!(longest > 1e-9f)) throw new ModelException(ModelProblem.Empty, "The model has no size.");
        var fit = 2 / longest;

        foreach (var list in _triangles)
        {
            var corners = CollectionsMarshal.AsSpan(list);
            for (var i = 0; i < corners.Length; i++) corners[i] = corners[i] with { Place = (corners[i].Place - middle) * fit };
        }
        Smooth();

        var all = new List<float>();
        var indices = new List<uint>(_count * 3);
        var parts = new List<SolidPart>();
        var seen = new Dictionary<Corner, uint>();
        for (var m = 0; m < _triangles.Count; m++)
        {
            if (_triangles[m].Count == 0) continue;
            seen.Clear();
            var (firstCorner, firstIndex) = (all.Count / SolidModel.Stride, indices.Count);
            foreach (var c in _triangles[m])
            {
                if (!seen.TryGetValue(c, out var index))
                {
                    seen[c] = index = (uint)(all.Count / SolidModel.Stride);
                    all.Add(c.Place.X); all.Add(c.Place.Y); all.Add(c.Place.Z);
                    all.Add(c.Normal.X); all.Add(c.Normal.Y); all.Add(c.Normal.Z);
                    all.Add(c.Uv.X); all.Add(c.Uv.Y);
                    all.Add(BitConverter.UInt32BitsToSingle(c.Color));
                }
                indices.Add(index);
            }
            parts.Add(new SolidPart(_materials[m], firstCorner, all.Count / SolidModel.Stride - firstCorner, firstIndex, indices.Count - firstIndex));
        }
        // Only the pictures some part wears.
        var used = parts.Where(p => p.Material.Picture >= 0).Select(p => p.Material.Picture).Distinct().ToList();
        return new SolidModel
        {
            Corners = all.ToArray(), Indices = indices.ToArray(), Pictures = used.Select(i => _pictures[i]).ToList(),
            Parts = parts.Select(p => p with { Material = p.Material with { Picture = used.IndexOf(p.Material.Picture) } }).ToList(),
            Min = size * -fit / 2, Max = size * fit / 2,
        };
    }

    /// <summary>Corners without a normal get one: round surfaces look round and edges stay sharp.</summary>
    void Smooth()
    {
        const int most = 48;
        var missing = _triangles.Any(list => list.Any(c => c.Normal == default));
        if (!missing) return;
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 50000), (int)MathF.Round(p.Y * 50000), (int)MathF.Round(p.Z * 50000));
        var faces = new Dictionary<(int, int, int), List<Vector3>>();
        foreach (var list in _triangles)
            for (var i = 0; i + 2 < list.Count; i += 3)
            {
                var face = Vector3.Cross(list[i + 1].Place - list[i].Place, list[i + 2].Place - list[i].Place);
                if (!(face.LengthSquared() > 0)) continue;
                for (var k = 0; k < 3; k++)
                {
                    if (!faces.TryGetValue(Key(list[i + k].Place), out var around)) faces[Key(list[i + k].Place)] = around = new List<Vector3>(6);
                    if (around.Count < most) around.Add(face);
                }
            }
        foreach (var list in _triangles)
        {
            var corners = CollectionsMarshal.AsSpan(list);
            for (var i = 0; i + 2 < corners.Length; i += 3)
            {
                if (corners[i].Normal != default && corners[i + 1].Normal != default && corners[i + 2].Normal != default) continue;
                var face = Vector3.Cross(corners[i + 1].Place - corners[i].Place, corners[i + 2].Place - corners[i].Place);
                var flat = face.LengthSquared() > 0 ? Vector3.Normalize(face) : Vector3.UnitY;
                for (var k = 0; k < 3; k++)
                {
                    if (corners[i + k].Normal != default) continue;
                    var sum = Vector3.Zero;
                    if (faces.TryGetValue(Key(corners[i + k].Place), out var around))
                        foreach (var other in around)
                            if (Vector3.Dot(other, flat) > 0.76f * other.Length()) sum += other;
                    var n = sum.LengthSquared() > 0 ? Vector3.Normalize(sum) : flat;
                    // Rounded, so corners that should be one end up being one.
                    corners[i + k] = corners[i + k] with { Normal = new Vector3(MathF.Round(n.X * 4096) / 4096, MathF.Round(n.Y * 4096) / 4096, MathF.Round(n.Z * 4096) / 4096) };
                }
            }
        }
    }
}
