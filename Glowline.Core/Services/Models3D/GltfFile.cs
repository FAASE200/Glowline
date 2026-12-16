using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Glowline.Services;

/// <summary>Reads glTF 2 (.glb and .gltf) and writes the plain .glb the app keeps of every imported model.</summary>
public static class GltfFile
{
    const uint Magic = 0x46546C67, JsonChunk = 0x4E4F534A, DataChunk = 0x004E4942;
    const int MaxJson = 24 * 1024 * 1024;

    static ModelException Bad(string message) => new(ModelProblem.Damaged, message);

    public static SolidModel Read(byte[] b, IModelPictures pictures, Func<string, byte[]?>? beside = null)
    {
        ReadOnlyMemory<byte> json = b, data = default;
        if (b.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(b) == Magic)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)) != 2) throw new ModelException(ModelProblem.Unsupported, "Only version 2 of this format is supported.");
            var length = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8));
            if (length > b.Length || length < 20) throw Bad("The file is cut off.");
            json = default;
            for (long at = 12; at + 8 <= length;)
            {
                var size = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)at));
                var kind = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)at + 4));
                if (at + 8 + size > length) throw Bad("A part of the file is cut off.");
                var chunk = b.AsMemory((int)at + 8, (int)size);
                if (kind == JsonChunk && json.IsEmpty) json = chunk;
                else if (kind == DataChunk && data.IsEmpty) data = chunk;
                at += 8 + size;
            }
        }
        else if (b.Length < 2 || Array.IndexOf(b, (byte)'{', 0, Math.Min(64, b.Length)) < 0) throw new ModelException(ModelProblem.NotAModel, "This is not a glTF file.");
        if (json.IsEmpty || json.Length > MaxJson) throw Bad("The description of the model is missing or too long.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new ModelException(ModelProblem.Damaged, "The description of the model can't be read.", ex); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Bad("The description of the model can't be read.");
            return new Reader(doc.RootElement, data, pictures, beside).Build();
        }
    }

    sealed class Reader
    {
        readonly JsonElement _root;
        readonly ReadOnlyMemory<byte> _data;
        readonly IModelPictures _pictures;
        readonly Func<string, byte[]?>? _beside;
        readonly SolidBuilder _builder = new();
        readonly Dictionary<int, ReadOnlyMemory<byte>> _buffers = new();
        readonly Dictionary<int, byte[]?> _images = new();
        readonly Dictionary<int, (int Material, Vector4 Color, int UvSet, Matrix3x2 Uv)> _materials = new();
        readonly List<Matrix4x4> _world = new();
        long _read;

        public Reader(JsonElement root, ReadOnlyMemory<byte> data, IModelPictures pictures, Func<string, byte[]?>? beside) =>
            (_root, _data, _pictures, _beside) = (root, data, pictures, beside);

        // ---------------------------------------------------------- small readers

        static bool Has(JsonElement e, string key, out JsonElement value)
        {
            value = default;
            return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out value) && value.ValueKind != JsonValueKind.Null;
        }

        static int Int(JsonElement e, string key, int missing = -1)
        {
            if (!Has(e, key, out var v)) return missing;
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var d) || d != Math.Floor(d) || Math.Abs(d) > int.MaxValue) throw Bad($"'{key}' is not a whole number.");
            return (int)d;
        }

        static float Float(JsonElement e, string key, float missing) => Has(e, key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? (float)d : missing;

        static string Text(JsonElement e, string key) => Has(e, key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

        static float[]? Numbers(JsonElement e, string key, int count)
        {
            if (!Has(e, key, out var v)) return null;
            if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != count) throw Bad($"'{key}' has the wrong length.");
            var values = new float[count];
            for (var i = 0; i < count; i++)
                if (v[i].ValueKind != JsonValueKind.Number || !v[i].TryGetSingle(out values[i]) || !float.IsFinite(values[i])) throw Bad($"'{key}' has something that is not a number.");
            return values;
        }

        JsonElement Item(string list, int index)
        {
            if (!Has(_root, list, out var v) || v.ValueKind != JsonValueKind.Array || index < 0 || index >= v.GetArrayLength() || v[index].ValueKind != JsonValueKind.Object)
                throw Bad($"The model mentions something in '{list}' that is not there.");
            return v[index];
        }

        int Count(string list) => Has(_root, list, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0;

        // ---------------------------------------------------------- data

        ReadOnlyMemory<byte> File(string uri)
        {
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = uri.IndexOf(',');
                if (comma < 0 || !uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) throw Bad("A piece of data can't be read.");
                return Convert.FromBase64String(uri[(comma + 1)..]);
            }
            return _beside?.Invoke(Uri.UnescapeDataString(uri)) ?? throw new ModelException(ModelProblem.MissingFile, $"The file '{Security.TextSafety.Clean(uri, 80)}' of the model is missing.");
        }

        ReadOnlyMemory<byte> View(int index)
        {
            var view = Item("bufferViews", index);
            if (Has(view, "extensions", out var ext) && (Has(ext, "EXT_meshopt_compression", out _) || Has(ext, "KHR_meshopt_compression", out _)))
                throw new ModelException(ModelProblem.Compressed, "The model is compressed with meshopt.");
            var buffer = Int(view, "buffer");
            if (!_buffers.TryGetValue(buffer, out var bytes))
            {
                var uri = Text(Item("buffers", buffer), "uri");
                _buffers[buffer] = bytes = uri.Length > 0 ? File(uri) : buffer == 0 ? _data : throw Bad("The data of the model is missing.");
            }
            long from = Int(view, "byteOffset", 0), length = Int(view, "byteLength");
            if (from < 0 || length < 0 || from + length > bytes.Length) throw Bad("The model points past its data.");
            return bytes.Slice((int)from, (int)length);
        }

        /// <summary>A table of numbers, as fractions when it says so.</summary>
        float[] Table(int index, int columns, out int rows)
        {
            var a = Item("accessors", index);
            if (Has(a, "sparse", out _)) throw new ModelException(ModelProblem.Unsupported, "The model uses sparse data.");
            var wide = Text(a, "type") switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 0 };
            rows = Int(a, "count", 0);
            if (wide == 0 || wide < columns || rows < 0) throw Bad("A table of the model has the wrong shape.");
            if (rows > ModelLimits.MaxTriangles * 3) throw new ModelException(ModelProblem.TooBig, "The model has too many corners.");
            if ((_read += (long)rows * columns) > 60_000_000) throw new ModelException(ModelProblem.TooBig, "The model has too much data.");
            var values = new float[rows * columns];
            if (!Has(a, "bufferView", out _)) return values;
            var bytes = View(Int(a, "bufferView")).Span;
            var kind = Int(a, "componentType");
            var size = kind switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw Bad("A table of the model has an unknown type.") };
            var stride = Int(Item("bufferViews", Int(a, "bufferView")), "byteStride", 0);
            if (stride == 0) stride = wide * size;
            long start = Int(a, "byteOffset", 0);
            if (start < 0 || stride < wide * size || stride > 1024 || rows > 0 && start + (long)(rows - 1) * stride + wide * size > bytes.Length) throw Bad("The model points past its data.");
            var fraction = Has(a, "normalized", out var norm) && norm.ValueKind == JsonValueKind.True;
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < columns; c++)
                {
                    var at = bytes[(int)(start + (long)r * stride + c * size)..];
                    values[r * columns + c] = kind switch
                    {
                        5120 => fraction ? Math.Max(-1, (sbyte)at[0] / 127f) : (sbyte)at[0],
                        5121 => fraction ? at[0] / 255f : at[0],
                        5122 => fraction ? Math.Max(-1, BinaryPrimitives.ReadInt16LittleEndian(at) / 32767f) : BinaryPrimitives.ReadInt16LittleEndian(at),
                        5123 => fraction ? BinaryPrimitives.ReadUInt16LittleEndian(at) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(at),
                        5125 => BinaryPrimitives.ReadUInt32LittleEndian(at),
                        _ => BinaryPrimitives.ReadSingleLittleEndian(at),
                    };
                }
            return values;
        }

        int[] Indices(int index)
        {
            var a = Item("accessors", index);
            var count = Int(a, "count", 0);
            if (count < 0 || count > ModelLimits.MaxTriangles * 3) throw new ModelException(ModelProblem.TooBig, $"The model has more than {ModelLimits.MaxTriangles:N0} triangles.");
            if (Has(a, "sparse", out _) || !Has(a, "bufferView", out _)) throw new ModelException(ModelProblem.Unsupported, "The model uses sparse data.");
            var bytes = View(Int(a, "bufferView")).Span;
            var kind = Int(a, "componentType");
            var size = kind switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw Bad("The surfaces of the model have an unknown type.") };
            long start = Int(a, "byteOffset", 0);
            if (start < 0 || start + (long)count * size > bytes.Length) throw Bad("The model points past its data.");
            var values = new int[count];
            for (var i = 0; i < count; i++)
            {
                var at = bytes[(int)(start + (long)i * size)..];
                values[i] = kind switch { 5121 => at[0], 5123 => BinaryPrimitives.ReadUInt16LittleEndian(at), _ => unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(at)) };
            }
            return values;
        }

        static Vector3[] Vectors3(float[] v)
        {
            var result = new Vector3[v.Length / 3];
            for (var i = 0; i < result.Length; i++) result[i] = new Vector3(v[i * 3], v[i * 3 + 1], v[i * 3 + 2]);
            return result;
        }

        // ---------------------------------------------------------- look

        byte[]? ImageOf(JsonElement texture)
        {
            var t = Item("textures", Int(texture, "index"));
            var source = Int(t, "source");
            if (source < 0 && Has(t, "extensions", out var ext) && Has(ext, "EXT_texture_webp", out var webp)) source = Int(webp, "source");
            if (source < 0) return null;
            if (_images.TryGetValue(source, out var known)) return known;
            var image = Item("images", source);
            byte[]? raw = null;
            if (Has(image, "bufferView", out _)) raw = View(Int(image, "bufferView")).ToArray();
            else if (Text(image, "uri") is { Length: > 0 } uri)
                // A picture that got lost is no reason to refuse the model.
                try { raw = File(uri).ToArray(); } catch (ModelException ex) when (ex.Problem == ModelProblem.MissingFile) { }
            return _images[source] = raw;
        }

        (int Material, Vector4 Color, int UvSet, Matrix3x2 Uv) Look(int index)
        {
            if (_materials.TryGetValue(index, out var known)) return known;
            var (color, metal, rough, glow, self, picture, alpha, cutoff, set, uv) = (Vector4.One, 1f, 1f, Vector3.Zero, 0f, -1, SolidAlpha.Solid, 0.5f, 0, Matrix3x2.Identity);
            if (index < 0) (metal, rough, color) = (0, 0.5f, new Vector4(0.6f, 0.6f, 0.6f, 1));
            else
            {
                var m = Item("materials", index);
                Has(m, "extensions", out var ext);
                JsonElement wears = default;
                if (Has(m, "pbrMetallicRoughness", out var pbr))
                {
                    if (Numbers(pbr, "baseColorFactor", 4) is { } f) color = new Vector4(f[0], f[1], f[2], f[3]);
                    Has(pbr, "baseColorTexture", out wears);
                    (metal, rough) = (Float(pbr, "metallicFactor", 1), Float(pbr, "roughnessFactor", 1));
                    if (Has(pbr, "metallicRoughnessTexture", out var both) && ImageOf(both) is { } map && _pictures.Average(map) is { } average)
                        (metal, rough) = (metal * average.Z, rough * average.Y);
                }
                else if (Has(ext, "KHR_materials_pbrSpecularGlossiness", out var old))
                {
                    if (Numbers(old, "diffuseFactor", 4) is { } f) color = new Vector4(f[0], f[1], f[2], f[3]);
                    Has(old, "diffuseTexture", out wears);
                    (metal, rough) = (0, 1 - Math.Clamp(Float(old, "glossinessFactor", 1), 0, 1) * 0.6f);
                }
                if (wears.ValueKind == JsonValueKind.Object && ImageOf(wears) is { } raw && _pictures.Clean(raw) is { } clean)
                {
                    picture = _builder.AddPicture(clean);
                    set = Int(wears, "texCoord", 0);
                    if (Has(wears, "extensions", out var more) && Has(more, "KHR_texture_transform", out var move))
                    {
                        set = Int(move, "texCoord", set);
                        var offset = Numbers(move, "offset", 2) ?? new float[] { 0, 0 };
                        var scale = Numbers(move, "scale", 2) ?? new float[] { 1, 1 };
                        uv = Matrix3x2.CreateScale(scale[0], scale[1]) * Matrix3x2.CreateRotation(-Float(move, "rotation", 0)) * Matrix3x2.CreateTranslation(offset[0], offset[1]);
                    }
                }
                if (Numbers(m, "emissiveFactor", 3) is { } e)
                {
                    glow = new Vector3(e[0], e[1], e[2]);
                    if (Has(ext, "KHR_materials_emissive_strength", out var strong)) glow *= Math.Clamp(Float(strong, "emissiveStrength", 1), 0, 8);
                    if (Has(m, "emissiveTexture", out var shines))
                    {
                        // The same picture shining is its own light; another one only shines in places, so it is left out.
                        if (wears.ValueKind == JsonValueKind.Object && Int(shines, "index") == Int(wears, "index")) self = glow.X;
                        glow = default;
                    }
                }
                if (Has(ext, "KHR_materials_unlit", out _)) (metal, rough, self) = (0, 1, 0.7f);
                if (Has(m, "extras", out var own) && own.ValueKind == JsonValueKind.Object) self = Math.Max(self, Float(own, "self", 0));
                alpha = Text(m, "alphaMode") switch { "MASK" => SolidAlpha.Cut, "BLEND" => SolidAlpha.Blend, _ => SolidAlpha.Solid };
                cutoff = Float(m, "alphaCutoff", 0.5f);
            }
            return _materials[index] = (_builder.AddMaterial(new SolidMaterial(metal, rough, glow, self, picture, alpha, cutoff)), color, Math.Clamp(set, 0, 7), uv);
        }

        // ---------------------------------------------------------- surfaces

        static Matrix4x4 Place(JsonElement node)
        {
            if (Numbers(node, "matrix", 16) is { } m)
                return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
            var s = Numbers(node, "scale", 3) ?? new float[] { 1, 1, 1 };
            var r = Numbers(node, "rotation", 4) ?? new float[] { 0, 0, 0, 1 };
            var t = Numbers(node, "translation", 3) ?? new float[] { 0, 0, 0 };
            return Matrix4x4.CreateScale(s[0], s[1], s[2]) * Matrix4x4.CreateFromQuaternion(new Quaternion(r[0], r[1], r[2], r[3])) * Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
        }

        public SolidModel Build()
        {
            if (Has(_root, "extensionsRequired", out var required) && required.ValueKind == JsonValueKind.Array)
                foreach (var one in required.EnumerateArray())
                    if (one.ValueKind == JsonValueKind.String && one.GetString() is { } name)
                    {
                        if (name is "KHR_draco_mesh_compression" or "EXT_meshopt_compression" or "KHR_meshopt_compression" or "KHR_texture_basisu")
                            throw new ModelException(ModelProblem.Compressed, $"The model is compressed ({name}).");
                        if (!name.StartsWith("KHR_materials_", StringComparison.Ordinal) && name is not ("KHR_mesh_quantization" or "KHR_texture_transform" or "EXT_texture_webp" or "KHR_lights_punctual"))
                            throw new ModelException(ModelProblem.Unsupported, $"The model needs '{Security.TextSafety.Clean(name, 60)}'.");
                    }

            var nodes = Count("nodes");
            if (nodes > ModelLimits.MaxNodes) throw new ModelException(ModelProblem.TooBig, "The model has too many pieces.");
            var children = new bool[nodes];
            for (var i = 0; i < nodes; i++)
                foreach (var child in Children(i)) children[child] = true;
            List<int> roots;
            if (Count("scenes") > 0)
            {
                var scene = Item("scenes", Math.Max(0, Int(_root, "scene", 0)));
                roots = Has(scene, "nodes", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(Index).ToList() : new List<int>();
            }
            else roots = Enumerable.Range(0, nodes).Where(i => !children[i]).ToList();

            for (var i = 0; i < nodes; i++) _world.Add(Matrix4x4.Identity);
            var seen = new bool[nodes];
            var order = new List<int>();
            var stack = new Stack<(int Node, Matrix4x4 Parent)>(roots.Select(r => (r, Matrix4x4.Identity)));
            while (stack.Count > 0)
            {
                var (node, parent) = stack.Pop();
                if (seen[node]) throw Bad("A piece of the model is inside itself.");
                seen[node] = true;
                _world[node] = Place(Item("nodes", node)) * parent;
                order.Add(node);
                foreach (var child in Children(node)) stack.Push((child, _world[node]));
            }
            // With the places of every piece known (a body is bent by its bones), the surfaces can be taken.
            foreach (var node in order)
            {
                var n = Item("nodes", node);
                if (Int(n, "mesh") is var mesh and >= 0) AddMesh(mesh, _world[node], Int(n, "skin"));
            }
            return _builder.Build();

            int Index(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var i) && i >= 0 && i < nodes ? i : throw Bad("The model mentions a piece that is not there.");
            IEnumerable<int> Children(int i) => Has(Item("nodes", i), "children", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(Index) : Enumerable.Empty<int>();
        }

        Matrix4x4[]? Bones(int skin)
        {
            if (skin < 0) return null;
            var s = Item("skins", skin);
            if (!Has(s, "joints", out var joints) || joints.ValueKind != JsonValueKind.Array || joints.GetArrayLength() > ModelLimits.MaxNodes) throw Bad("The bones of the model can't be read.");
            var inverse = Has(s, "inverseBindMatrices", out _) ? Table(Int(s, "inverseBindMatrices"), 16, out _) : null;
            var bones = new Matrix4x4[joints.GetArrayLength()];
            for (var i = 0; i < bones.Length; i++)
            {
                if (!joints[i].TryGetInt32(out var node) || node < 0 || node >= _world.Count) throw Bad("The bones of the model can't be read.");
                var rest = Matrix4x4.Identity;
                if (inverse is not null && (i + 1) * 16 <= inverse.Length)
                {
                    var m = inverse.AsSpan(i * 16, 16);
                    rest = new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
                }
                bones[i] = rest * _world[node];
            }
            return bones;
        }

        void AddMesh(int index, Matrix4x4 world, int skin)
        {
            if (!Has(Item("meshes", index), "primitives", out var primitives) || primitives.ValueKind != JsonValueKind.Array) return;
            var bones = Bones(skin);
            foreach (var p in primitives.EnumerateArray())
            {
                if (Has(p, "extensions", out var ext) && Has(ext, "KHR_draco_mesh_compression", out _)) throw new ModelException(ModelProblem.Compressed, "The model is compressed with Draco.");
                var mode = Int(p, "mode", 4);
                if (mode is < 4 or > 6 || !Has(p, "attributes", out var attributes) || !Has(attributes, "POSITION", out _)) continue;
                var places = Vectors3(Table(Int(attributes, "POSITION"), 3, out var rows));
                var normals = Int(attributes, "NORMAL") is var n and >= 0 ? Vectors3(Table(n, 3, out _)) : null;
                var look = Look(Int(p, "material"));

                var uvs = Array.Empty<Vector2>();
                if (Int(attributes, $"TEXCOORD_{look.UvSet}") is var t and >= 0)
                {
                    var table = Table(t, 2, out var count);
                    uvs = new Vector2[count];
                    for (var i = 0; i < count; i++) uvs[i] = Vector2.Transform(new Vector2(table[i * 2], table[i * 2 + 1]), look.Uv);
                }
                var colors = Array.Empty<Vector4>();
                if (Int(attributes, "COLOR_0") is var c and >= 0)
                {
                    var wide = Text(Item("accessors", c), "type") == "VEC4" ? 4 : 3;
                    var table = Table(c, wide, out var count);
                    colors = new Vector4[count];
                    for (var i = 0; i < count; i++) colors[i] = new Vector4(table[i * wide], table[i * wide + 1], table[i * wide + 2], wide == 4 ? table[i * wide + 3] : 1);
                }

                var flip = false;
                if (bones is { Length: > 0 } && Int(attributes, "JOINTS_0") is var j and >= 0 && Int(attributes, "WEIGHTS_0") is var w and >= 0)
                {
                    var (joints, weights) = (Table(j, 4, out var many), Table(w, 4, out var heavy));
                    for (var i = 0; i < rows && i < many && i < heavy; i++)
                    {
                        var (place, normal, sum) = (Vector3.Zero, Vector3.Zero, 0f);
                        for (var k = 0; k < 4; k++)
                        {
                            var weight = weights[i * 4 + k];
                            if (!(weight > 0)) continue;
                            var bone = (int)joints[i * 4 + k];
                            if (bone < 0 || bone >= bones.Length) throw Bad("The model mentions a bone that is not there.");
                            place += Vector3.Transform(places[i], bones[bone]) * weight;
                            if (normals is not null && i < normals.Length) normal += Vector3.TransformNormal(normals[i], bones[bone]) * weight;
                            sum += weight;
                        }
                        if (sum <= 0) continue;
                        places[i] = place / sum;
                        if (normals is not null && i < normals.Length) normals[i] = normal;
                    }
                }
                else
                {
                    flip = world.GetDeterminant() < 0;
                    var turn = Matrix4x4.Invert(world, out var back) ? Matrix4x4.Transpose(back) : world;
                    for (var i = 0; i < places.Length; i++) places[i] = Vector3.Transform(places[i], world);
                    for (var i = 0; normals is not null && i < normals.Length; i++) normals[i] = Vector3.TransformNormal(normals[i], turn);
                }

                int[] order;
                if (Int(p, "indices") is var ids and >= 0) order = Indices(ids);
                else
                {
                    order = new int[rows];
                    for (var i = 0; i < rows; i++) order[i] = i;
                }
                if (mode != 4)
                {
                    var flat = new List<int>();
                    for (var i = 2; i < order.Length; i++)
                        flat.AddRange(mode == 6 ? new[] { order[0], order[i - 1], order[i] } : i % 2 == 0 ? new[] { order[i - 2], order[i - 1], order[i] } : new[] { order[i - 1], order[i - 2], order[i] });
                    order = flat.ToArray();
                }
                _builder.Add(look.Material, places, normals, uvs, colors, order, look.Color, flip);
            }
        }
    }

    // ------------------------------------------------------------------ writing

    /// <summary>The model as a .glb with nothing in it but what is drawn.</summary>
    public static byte[] Write(SolidModel m)
    {
        var data = new MemoryStream();
        var w = new BinaryWriter(data);
        JsonArray views = new(), accessors = new(), primitives = new(), materials = new(), images = new(), textures = new();
        int View(Action write, int stride = 0)
        {
            while (data.Length % 4 != 0) w.Write((byte)0);
            var from = data.Length;
            write();
            w.Flush();
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = from, ["byteLength"] = data.Length - from };
            if (stride > 0) view["byteStride"] = stride;
            views.Add(view);
            return views.Count - 1;
        }
        int Table(int view, int offset, int kind, int count, string type, bool fraction = false, JsonArray? min = null, JsonArray? max = null)
        {
            var a = new JsonObject { ["bufferView"] = view, ["byteOffset"] = offset, ["componentType"] = kind, ["count"] = count, ["type"] = type };
            if (fraction) a["normalized"] = true;
            if (min is not null) (a["min"], a["max"]) = (min, max);
            accessors.Add(a);
            return accessors.Count - 1;
        }

        foreach (var picture in m.Pictures)
        {
            var view = View(() => w.Write(picture));
            images.Add(new JsonObject { ["bufferView"] = view, ["mimeType"] = picture.Length > 2 && picture[0] == 0xFF ? "image/jpeg" : "image/png" });
            textures.Add(new JsonObject { ["source"] = images.Count - 1 });
        }
        var c = m.Corners;
        foreach (var part in m.Parts)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            var painted = false;
            for (var i = part.FirstCorner; i < part.FirstCorner + part.Corners; i++)
            {
                var place = new Vector3(c[i * SolidModel.Stride], c[i * SolidModel.Stride + 1], c[i * SolidModel.Stride + 2]);
                (min, max) = (Vector3.Min(min, place), Vector3.Max(max, place));
                painted |= BitConverter.SingleToUInt32Bits(c[i * SolidModel.Stride + 8]) != uint.MaxValue;
            }
            var stride = painted ? 36 : 28;
            var corners = View(() =>
            {
                for (var i = part.FirstCorner; i < part.FirstCorner + part.Corners; i++)
                {
                    var at = i * SolidModel.Stride;
                    w.Write(c[at]); w.Write(c[at + 1]); w.Write(c[at + 2]);
                    for (var k = 3; k < 6; k++) w.Write((short)Math.Round(Math.Clamp(c[at + k], -1, 1) * 32767));
                    w.Write((short)0);
                    w.Write(c[at + 6]); w.Write(c[at + 7]);
                    if (!painted) continue;
                    var color = SolidModel.Unpack(BitConverter.SingleToUInt32Bits(c[at + 8]));
                    for (var k = 0; k < 4; k++) w.Write((ushort)Math.Round(color[k] * 65535));
                }
            }, stride);
            var attributes = new JsonObject
            {
                ["POSITION"] = Table(corners, 0, 5126, part.Corners, "VEC3", false, new JsonArray(min.X, min.Y, min.Z), new JsonArray(max.X, max.Y, max.Z)),
                ["NORMAL"] = Table(corners, 12, 5122, part.Corners, "VEC3", true),
                ["TEXCOORD_0"] = Table(corners, 20, 5126, part.Corners, "VEC2"),
            };
            if (painted) attributes["COLOR_0"] = Table(corners, 28, 5123, part.Corners, "VEC4", true);
            var triangles = View(() => { for (var i = part.FirstIndex; i < part.FirstIndex + part.Indices; i++) w.Write(m.Indices[i] - (uint)part.FirstCorner); });

            var look = part.Material;
            var pbr = new JsonObject { ["metallicFactor"] = look.Metal, ["roughnessFactor"] = look.Roughness };
            if (look.Picture >= 0) pbr["baseColorTexture"] = new JsonObject { ["index"] = look.Picture };
            var material = new JsonObject { ["pbrMetallicRoughness"] = pbr };
            var strong = Math.Max(1, Math.Max(look.Glow.X, Math.Max(look.Glow.Y, look.Glow.Z)));
            if (look.Glow != default) material["emissiveFactor"] = new JsonArray(look.Glow.X / strong, look.Glow.Y / strong, look.Glow.Z / strong);
            if (strong > 1) material["extensions"] = new JsonObject { ["KHR_materials_emissive_strength"] = new JsonObject { ["emissiveStrength"] = strong } };
            if (look.Self > 0) material["extras"] = new JsonObject { ["self"] = look.Self };
            if (look.Alpha != SolidAlpha.Solid) material["alphaMode"] = look.Alpha == SolidAlpha.Cut ? "MASK" : "BLEND";
            if (look.Alpha == SolidAlpha.Cut) material["alphaCutoff"] = look.Cutoff;
            materials.Add(material);
            primitives.Add(new JsonObject { ["attributes"] = attributes, ["indices"] = Table(triangles, 0, 5125, part.Indices, "SCALAR"), ["material"] = materials.Count - 1 });
        }
        while (data.Length % 4 != 0) w.Write((byte)0);

        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "Glowline" },
            ["extensionsUsed"] = new JsonArray("KHR_mesh_quantization", "KHR_materials_emissive_strength"),
            ["extensionsRequired"] = new JsonArray("KHR_mesh_quantization"),
            ["scene"] = 0, ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0 }),
            ["meshes"] = new JsonArray(new JsonObject { ["primitives"] = primitives }),
            ["materials"] = materials, ["accessors"] = accessors, ["bufferViews"] = views,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = data.Length }),
        };
        if (images.Count > 0) (root["images"], root["textures"]) = (images, textures);
        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        var pad = (4 - json.Length % 4) % 4;
        var total = 12 + 8 + json.Length + pad + 8 + data.Length;
        if (total > ModelLimits.MaxStoredBytes) throw new ModelException(ModelProblem.TooBig, $"The model takes more than {ModelLimits.MaxStoredBytes / (1024 * 1024)} MB.");
        var file = new MemoryStream((int)total);
        var o = new BinaryWriter(file);
        o.Write(Magic); o.Write(2u); o.Write((uint)total);
        o.Write((uint)(json.Length + pad)); o.Write(JsonChunk); o.Write(json);
        for (var i = 0; i < pad; i++) o.Write((byte)' ');
        o.Write((uint)data.Length); o.Write(DataChunk);
        o.Flush();
        data.WriteTo(file);
        return file.ToArray();
    }
}
