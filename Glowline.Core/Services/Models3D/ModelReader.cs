using System.Globalization;
using System.Numerics;

namespace Glowline.Services;

/// <summary>
/// Opens the model files people have: glTF (.glb, .gltf), OBJ with its materials and STL. Nothing in a file is trusted:
/// every count, offset and index is checked, sizes are capped and only surfaces and their pictures are taken.
/// </summary>
public static class ModelReader
{
    public static readonly IReadOnlyList<string> Extensions = new[] { ".glb", ".gltf", ".obj", ".stl" };

    public static bool IsModel(string? fileName) => Extensions.Contains(Path.GetExtension(fileName ?? "").ToLowerInvariant());

    /// <summary>Opens a file of the user, with the files next to it that it mentions (materials, pictures, data).</summary>
    public static SolidModel ReadFile(string path, IModelPictures pictures)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new ModelException(ModelProblem.MissingFile, "The file does not exist.");
        if (info.Length > ModelLimits.MaxSourceBytes) throw new ModelException(ModelProblem.TooBig, $"The file is larger than {ModelLimits.MaxSourceBytes / (1024 * 1024)} MB.");
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return Read(File.ReadAllBytes(path), info.Extension, pictures, name => Beside(folder, name));
    }

    /// <summary>A file named inside a model, only when it is in the same folder or below it.</summary>
    static byte[]? Beside(string folder, string name)
    {
        name = name.Trim().Trim('"').Replace('\\', '/');
        if (name.Length is 0 or > 260 || name.Contains(':') || name.StartsWith('/') || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        var full = Path.GetFullPath(Path.Combine(folder, name));
        if (!full.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            // Paths of the computer where it was made: the file itself is often right here.
            full = Path.Combine(folder, Path.GetFileName(name));
        }
        if (!File.Exists(full)) full = Path.Combine(folder, Path.GetFileName(name));
        if (!File.Exists(full)) return null;
        if (new FileInfo(full).Length > ModelLimits.MaxSourceBytes) throw new ModelException(ModelProblem.TooBig, "A file of the model is too large.");
        return File.ReadAllBytes(full);
    }

    /// <param name="beside">Gives the other files it mentions; without it a model has to be complete by itself.</param>
    public static SolidModel Read(byte[] bytes, string extension, IModelPictures pictures, Func<string, byte[]?>? beside = null)
    {
        try
        {
            return extension.ToLowerInvariant() switch
            {
                ".glb" or ".gltf" => GltfFile.Read(bytes, pictures, beside),
                ".obj" => Obj(bytes, pictures, beside),
                ".stl" => Stl(bytes),
                _ => throw new ModelException(ModelProblem.NotAModel, $"'{extension}' files are not supported."),
            };
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new ModelException(ModelProblem.Damaged, "The file is damaged.", ex);
        }
    }

    // ------------------------------------------------------------------ STL

    static SolidModel Stl(byte[] b)
    {
        var builder = new SolidBuilder();
        var material = builder.AddMaterial(new SolidMaterial(0, 0.5f, default, 0, -1, SolidAlpha.Solid, 0.5f));
        var gray = new Vector4(0.6f, 0.6f, 0.6f, 1);
        Span<Vector3> p = stackalloc Vector3[3];
        ReadOnlySpan<int> order = stackalloc int[] { 0, 1, 2 };
        // These files have Z pointing up.
        static Vector3 Up(float x, float y, float z) => new(x, z, -y);
        if (b.Length >= 84 && BitConverter.ToUInt32(b, 80) is var count && 84 + 50L * count == b.Length)
        {
            if (count > ModelLimits.MaxTriangles) throw new ModelException(ModelProblem.TooBig, $"The model has more than {ModelLimits.MaxTriangles:N0} triangles.");
            for (var i = 0; i < count; i++)
            {
                for (var k = 0; k < 3; k++)
                {
                    var at = 84 + i * 50 + 12 + k * 12;
                    p[k] = Up(BitConverter.ToSingle(b, at), BitConverter.ToSingle(b, at + 4), BitConverter.ToSingle(b, at + 8));
                }
                builder.Add(material, p, default, default, default, order, gray, false);
            }
            return builder.Build();
        }
        if (b.Length < 5 || !System.Text.Encoding.ASCII.GetString(b, 0, 5).Equals("solid", StringComparison.OrdinalIgnoreCase))
            throw new ModelException(ModelProblem.NotAModel, "This is not an STL file.");
        var corner = 0;
        foreach (var line in Lines(b))
        {
            var rest = line.AsSpan().Trim();
            if (!rest.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            rest = rest[6..];
            p[corner++] = Up(Number(ref rest), Number(ref rest), Number(ref rest));
            if (corner < 3) continue;
            corner = 0;
            builder.Add(material, p, default, default, default, order, gray, false);
        }
        return builder.Build();
    }

    static IEnumerable<string> Lines(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false));
        while (reader.ReadLine() is { } line)
        {
            while (line.EndsWith('\\') && line.Length < 100_000 && reader.ReadLine() is { } more) line = line[..^1] + " " + more;
            yield return line;
        }
    }

    static ReadOnlySpan<char> Word(ref ReadOnlySpan<char> rest)
    {
        rest = rest.TrimStart();
        var end = rest.IndexOfAny(' ', '\t');
        var word = end < 0 ? rest : rest[..end];
        rest = end < 0 ? default : rest[end..];
        return word;
    }

    static float Number(ref ReadOnlySpan<char> rest, float missing = float.NaN)
    {
        var word = Word(ref rest);
        if (word.IsEmpty) return float.IsNaN(missing) ? throw new ModelException(ModelProblem.Damaged, "A number is missing.") : missing;
        return float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw new ModelException(ModelProblem.Damaged, "A number can't be read.");
    }

    // ------------------------------------------------------------------ OBJ

    sealed class Paint
    {
        public Vector4 Color = new(0.6f, 0.6f, 0.6f, 1);
        public Vector3 Glow;
        public float Metal, Roughness = 0.5f;
        public string Picture = "";
        public int Material = -1;
    }

    static SolidModel Obj(byte[] bytes, IModelPictures pictures, Func<string, byte[]?>? beside)
    {
        const int most = ModelLimits.MaxTriangles * 3;
        var builder = new SolidBuilder();
        var paints = new Dictionary<string, Paint>(StringComparer.Ordinal);
        var (places, colors, uvs, normals) = (new List<Vector3>(), new List<Vector4>(), new List<Vector2>(), new List<Vector3>());
        var paint = new Paint();
        var (p, n, t, c) = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>(), new List<Vector4>());
        var order = new List<int>();

        void Full(int count) { if (count > most) throw new ModelException(ModelProblem.TooBig, "The model has too many corners."); }
        int At(ReadOnlySpan<char> word, int count)
        {
            if (word.IsEmpty) return -1;
            if (!int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)) throw new ModelException(ModelProblem.Damaged, "A surface can't be read.");
            i = i < 0 ? count + i : i - 1;
            return i >= 0 && i < count ? i : throw new ModelException(ModelProblem.Damaged, "A surface points to a corner that does not exist.");
        }

        foreach (var line in Lines(bytes))
        {
            ReadOnlySpan<char> rest = line;
            var kind = Word(ref rest);
            switch (kind)
            {
                case "v":
                    Full(places.Count);
                    places.Add(new Vector3(Number(ref rest), Number(ref rest), Number(ref rest)));
                    var (r, g, b) = (Number(ref rest, -1), Number(ref rest, -1), Number(ref rest, -1));
                    colors.Add(b < 0 ? Vector4.One : new Vector4(Light(r), Light(g), Light(b), 1));
                    break;
                case "vt":
                    Full(uvs.Count);
                    uvs.Add(new Vector2(Number(ref rest), 1 - Number(ref rest, 0)));
                    break;
                case "vn":
                    Full(normals.Count);
                    normals.Add(new Vector3(Number(ref rest), Number(ref rest), Number(ref rest)));
                    break;
                case "f":
                    (p, n, t, c) = (Clear(p), Clear(n), Clear(t), Clear(c));
                    while (true)
                    {
                        var word = Word(ref rest);
                        if (word.IsEmpty || word[0] == '#') break;
                        var slash = word.IndexOf('/');
                        var first = slash < 0 ? word : word[..slash];
                        var others = slash < 0 ? default : word[(slash + 1)..];
                        var second = others.IndexOf('/');
                        var i = At(first, places.Count);
                        if (i < 0) throw new ModelException(ModelProblem.Damaged, "A surface can't be read.");
                        var uv = At(second < 0 ? others : others[..second], uvs.Count);
                        var normal = second < 0 ? -1 : At(others[(second + 1)..], normals.Count);
                        p.Add(places[i]);
                        c.Add(colors[i]);
                        t.Add(uv < 0 ? default : uvs[uv]);
                        n.Add(normal < 0 ? default : normals[normal]);
                        if (p.Count > 4096) throw new ModelException(ModelProblem.TooBig, "A surface has too many corners.");
                    }
                    if (p.Count < 3) break;
                    order.Clear();
                    for (var k = 2; k < p.Count; k++) { order.Add(0); order.Add(k - 1); order.Add(k); }
                    if (paint.Material < 0) paint.Material = Make(builder, paint, pictures, beside);
                    builder.Add(paint.Material, Span(p), Span(n), Span(t), Span(c), Span(order), paint.Color, false);
                    break;
                case "mtllib":
                    if (beside?.Invoke(rest.Trim().ToString()) is { } file) Paints(file, paints);
                    break;
                case "usemtl":
                    paint = paints.TryGetValue(rest.Trim().ToString(), out var known) ? known : new Paint();
                    break;
            }
        }
        return builder.Build();

        static List<T> Clear<T>(List<T> list) { list.Clear(); return list; }
        static ReadOnlySpan<T> Span<T>(List<T> list) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);
    }

    static float Light(float v) => v <= 0.04045f ? Math.Max(0, v) / 12.92f : MathF.Pow((Math.Min(v, 1) + 0.055f) / 1.055f, 2.4f);

    static int Make(SolidBuilder builder, Paint paint, IModelPictures pictures, Func<string, byte[]?>? beside)
    {
        var picture = -1;
        if (paint.Picture.Length > 0 && beside?.Invoke(paint.Picture) is { } raw && pictures.Clean(raw) is { } clean)
        {
            picture = builder.AddPicture(clean);
            // The plain color is only a stand-in for the picture.
            paint.Color = new Vector4(1, 1, 1, paint.Color.W);
        }
        return builder.AddMaterial(new SolidMaterial(paint.Metal, paint.Roughness, paint.Glow, 0, picture, paint.Color.W < 0.99f ? SolidAlpha.Blend : SolidAlpha.Solid, 0.5f));
    }

    static void Paints(byte[] file, Dictionary<string, Paint> paints)
    {
        Paint? paint = null;
        foreach (var line in Lines(file))
        {
            ReadOnlySpan<char> rest = line;
            var kind = Word(ref rest).ToString().ToLowerInvariant();
            if (kind == "newmtl")
            {
                if (paints.Count >= 4096) return;
                paints[rest.Trim().ToString()] = paint = new Paint();
            }
            if (paint is null) continue;
            switch (kind)
            {
                case "kd": paint.Color = new Vector4(Light(Number(ref rest)), Light(Number(ref rest)), Light(Number(ref rest)), paint.Color.W); break;
                case "ke": paint.Glow = new Vector3(Light(Number(ref rest)), Light(Number(ref rest)), Light(Number(ref rest))); break;
                case "d": paint.Color.W = Math.Clamp(Number(ref rest, 1), 0, 1); break;
                case "tr": paint.Color.W = 1 - Math.Clamp(Number(ref rest, 0), 0, 1); break;
                case "ns": paint.Roughness = Math.Clamp(1 - MathF.Sqrt(Math.Clamp(Number(ref rest, 100), 0, 1000) / 1000), 0.05f, 1); break;
                case "pm": paint.Metal = Math.Clamp(Number(ref rest, 0), 0, 1); break;
                case "pr": paint.Roughness = Math.Clamp(Number(ref rest, 0.5f), 0, 1); break;
                case "map_kd":
                    // Options come first, each with its numbers; the name is what is left and may have spaces.
                    while (rest.TrimStart() is { Length: > 0 } ahead && ahead[0] == '-')
                    {
                        Word(ref rest);
                        while (true)
                        {
                            var look = rest;
                            var value = Word(ref look);
                            if (value is not ("on" or "off") && !float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) break;
                            rest = look;
                        }
                    }
                    paint.Picture = rest.Trim().ToString();
                    break;
            }
        }
    }
}
