using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Glowline.Models;
using Glowline.Security;
using Glowline.Services;

namespace Glowline.Core.Tests;

// The model files people bring: they open as they look, and broken or hostile ones are refused with a clear reason.
static class ModelTests
{
    sealed class AnyPicture : IModelPictures
    {
        public byte[]? Clean(byte[] picture) => picture.Length > 8 ? picture : null;
        public Vector4? Average(byte[] picture) => new Vector4(0, 0.5f, 0.25f, 1);
    }

    static readonly IModelPictures Pictures = new AnyPicture();

    static SolidModel Obj(string text, Func<string, byte[]?>? beside = null) => ModelReader.Read(Encoding.UTF8.GetBytes(text), ".obj", Pictures, beside);

    const string Cube = """
        v 0 0 0
        v 4 0 0
        v 4 2 0
        v 0 2 0
        v 0 0 2
        v 4 0 2
        v 4 2 2
        v 0 2 2
        f 4 3 2 1
        f 5 6 7 8
        f 1 2 6 5
        f 2 3 7 6
        f 3 4 8 7
        f 4 1 5 8
        """;

    static void Problem(ModelProblem expected, Action act)
    {
        try { act(); }
        catch (ModelException ex)
        {
            if (ex.Problem != expected) throw new AssertionException($"Expected {expected} but it was {ex.Problem}: {ex.Message}");
            return;
        }
        throw new AssertionException($"Expected {expected} but it was accepted.");
    }

    static Vector3 Place(SolidModel m, int i) => new(m.Corners[i * SolidModel.Stride], m.Corners[i * SolidModel.Stride + 1], m.Corners[i * SolidModel.Stride + 2]);
    static Vector3 Normal(SolidModel m, int i) => new(m.Corners[i * SolidModel.Stride + 3], m.Corners[i * SolidModel.Stride + 4], m.Corners[i * SolidModel.Stride + 5]);

    static void Healthy(SolidModel m)
    {
        var corners = m.Corners.Length / SolidModel.Stride;
        Assert.True(m.Parts.Count > 0 && m.Parts.Sum(p => p.Indices) == m.Indices.Length && m.Indices.Length % 3 == 0);
        Assert.True(m.Indices.All(i => i < corners));
        foreach (var part in m.Parts)
        {
            Assert.True(part.Material.Picture < m.Pictures.Count);
            for (var i = part.FirstIndex; i < part.FirstIndex + part.Indices; i++) Assert.True(m.Indices[i] >= part.FirstCorner && m.Indices[i] < part.FirstCorner + part.Corners);
        }
        for (var i = 0; i < corners; i++)
        {
            Assert.Near(1, Normal(m, i).Length(), 0.01);
            var p = Vector3.Abs(Place(m, i));
            Assert.True(p.X <= 1.001f && p.Y <= 1.001f && p.Z <= 1.001f);
        }
    }

    [Test]
    static void ACubeIsCenteredSizedAndKeepsItsSharpEdges()
    {
        var m = Obj(Cube);
        Healthy(m);
        Assert.Equal(12, m.Triangles);
        Assert.Equal(24, m.Corners.Length / SolidModel.Stride);
        Assert.Near(1, m.Max.X, 1e-5);
        Assert.Near(0.5, m.Max.Y, 1e-5);
        Assert.Near(-0.5, m.Min.Z, 1e-5);
        for (var t = 0; t < m.Indices.Length; t += 3)
        {
            var (a, b, c) = ((int)m.Indices[t], (int)m.Indices[t + 1], (int)m.Indices[t + 2]);
            Assert.True(Vector3.Dot(Vector3.Cross(Place(m, b) - Place(m, a), Place(m, c) - Place(m, a)), Normal(m, a)) > 0);
            Assert.True(Vector3.Dot(Place(m, a), Normal(m, a)) > 0);
        }
    }

    [Test]
    static void RoundSurfacesWithoutNormalsLookRound()
    {
        var text = new StringBuilder();
        const int around = 32, up = 16;
        for (var i = 0; i <= up; i++)
            for (var j = 0; j < around; j++)
            {
                var (a, b) = (Math.PI * i / up, Math.Tau * j / around);
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"v {Math.Sin(a) * Math.Cos(b):F6} {Math.Cos(a):F6} {Math.Sin(a) * Math.Sin(b):F6}"));
            }
        for (var i = 0; i < up; i++)
            for (var j = 0; j < around; j++)
                text.AppendLine($"f {i * around + j + 1} {i * around + (j + 1) % around + 1} {(i + 1) * around + (j + 1) % around + 1} {(i + 1) * around + j + 1}");
        var m = Obj(text.ToString());
        Healthy(m);
        for (var i = 0; i < m.Corners.Length / SolidModel.Stride; i++)
            Assert.True(Vector3.Dot(Vector3.Normalize(Place(m, i)), Normal(m, i)) > 0.99f);
    }

    [Test]
    static void AnObjectFileBringsItsMaterialsAndPictures()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["look.mtl"] = Encoding.UTF8.GetBytes("newmtl red\nKd 1 0 0\nNs 1000\nnewmtl wood\nKd 0.8 0.8 0.8\nmap_Kd -s 2 2 1 -clamp on my wood.png\nnewmtl glass\nKd 0 0 1\nd 0.3\nnewmtl lost\nmap_Kd nowhere.png\nKd 0 1 0\n"),
            ["my wood.png"] = GlowTestKit.Png(),
        };
        var m = Obj("mtllib look.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nvt 0 0\nvt 1 0\nvt 0 1\nusemtl red\nf 1 2 3\nusemtl wood\nf 1/1 2/2 4/3\nusemtl glass\nf -4 -2 -1\nusemtl lost\nf 2 3 4\nusemtl unknown\nf 2 4 3\n",
            name => files.GetValueOrDefault(name));
        Healthy(m);
        Assert.Equal(1, m.Pictures.Count);
        var wood = m.Parts.Single(p => p.Material.Picture == 0);
        Assert.Near(1, m.Corners[wood.FirstCorner * SolidModel.Stride + 7]); // the bottom of the picture
        Assert.Equal(1, m.Parts.Count(p => p.Material.Alpha == SolidAlpha.Blend));
        var colors = Enumerable.Range(0, m.Corners.Length / SolidModel.Stride).Select(i => SolidModel.Unpack(BitConverter.SingleToUInt32Bits(m.Corners[i * SolidModel.Stride + 8]))).ToList();
        Assert.True(colors.Any(c => c.X > 0.99f && c.Y < 0.01f) && colors.Any(c => c.Y > 0.99f && c.X < 0.01f) && colors.Any(c => Math.Abs(c.W - 0.3f) < 0.01f));
    }

    [Test]
    static void BothKindsOfPrintFilesOpenTheRightWayUp()
    {
        var text = "solid x\nfacet normal 0 0 1\nouter loop\nvertex 0 0 5\nvertex 1 0 5\nvertex 0 1 5\nendloop\nendfacet\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 0 5\nendloop\nendfacet\nendsolid";
        var ascii = ModelReader.Read(Encoding.ASCII.GetBytes(text), ".stl", Pictures);
        Healthy(ascii);
        Assert.Near(1, ascii.Max.Y, 1e-5); // it was tall along Z
        var b = new byte[84 + 50];
        b[80] = 1;
        BitConverter.GetBytes(1f).CopyTo(b, 84 + 24);
        BitConverter.GetBytes(3f).CopyTo(b, 84 + 44);
        var binary = ModelReader.Read(b, ".STL", Pictures);
        Assert.Equal(1, binary.Triangles);
        Assert.Near(1, binary.Max.Y, 1e-5);
        Problem(ModelProblem.NotAModel, () => ModelReader.Read(new byte[200], ".stl", Pictures));
    }

    [Test]
    static void WhatIsStoredIsTheSameModel()
    {
        var files = new Dictionary<string, byte[]> { ["a.mtl"] = Encoding.UTF8.GetBytes("newmtl p\nmap_Kd p.png\nKe 3 1 0\nnewmtl q\nKd 0.2 0.4 0.6\nPm 1\nd 0.5"), ["p.png"] = GlowTestKit.Png() };
        var m = Obj("mtllib a.mtl\nvt 0.25 0.5\nusemtl p\n" + Cube.Replace("f 5 6 7 8", "f 5/1 6/1 7/1 8/1\nusemtl q"), name => files.GetValueOrDefault(name));
        var file = GltfFile.Write(m);
        var again = ModelReader.Read(file, ".glb", Pictures);
        Healthy(again);
        Assert.Equal(m.Triangles, again.Triangles);
        Assert.Equal(m.Corners.Length, again.Corners.Length);
        Assert.Equal(2, again.Parts.Count);
        Assert.True(again.Pictures.Count == 1 && again.Pictures[0].SequenceEqual(files["p.png"]));
        for (var i = 0; i < m.Parts.Count; i++)
        {
            var (a, b) = (m.Parts[i].Material, again.Parts[i].Material);
            Assert.True(Math.Abs(a.Metal - b.Metal) < 1e-4 && Math.Abs(a.Roughness - b.Roughness) < 1e-4 && a.Picture == b.Picture && a.Alpha == b.Alpha && Vector3.Distance(a.Glow, b.Glow) < 1e-3f);
        }
        for (var i = 0; i < m.Corners.Length / SolidModel.Stride; i++)
        {
            Assert.True(Vector3.Distance(Place(m, i), Place(again, i)) < 1e-4f && Vector3.Distance(Normal(m, i), Normal(again, i)) < 1e-3f);
            Assert.Near(m.Corners[i * SolidModel.Stride + 6], again.Corners[i * SolidModel.Stride + 6], 1e-5);
            Assert.Equal(BitConverter.SingleToUInt32Bits(m.Corners[i * SolidModel.Stride + 8]), BitConverter.SingleToUInt32Bits(again.Corners[i * SolidModel.Stride + 8]));
        }
        Assert.True(MediaValidator.Validate(GlowMediaKind.Model, new MemoryStream(file)).Frames == 12);
    }

    // ------------------------------------------------------------------ glTF written by hand

    static string Gltf(string nodes, string extra = "", string attributes = "", string primitive = "")
    {
        // Three corners, their order (bytes), bones and weights.
        var data = new MemoryStream();
        var w = new BinaryWriter(data);
        foreach (var v in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) w.Write(v);
        w.Write(new byte[] { 0, 1, 2, 0 });
        for (var i = 0; i < 3; i++) w.Write(new byte[] { 1, 0, 0, 0 });
        for (var i = 0; i < 3; i++) w.Write(new byte[] { 255, 0, 0, 0 });
        return $$"""
            {"asset":{"version":"2.0"}, "scene":0, "scenes":[{"nodes":[0]}], "nodes":{{nodes}},
             "meshes":[{"primitives":[{"attributes":{"POSITION":0{{attributes}}},"indices":1{{primitive}}}]}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5121,"count":3,"type":"SCALAR"},
                          {"bufferView":2,"componentType":5121,"count":3,"type":"VEC4"},{"bufferView":3,"componentType":5121,"normalized":true,"count":3,"type":"VEC4"}],
             "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":4},{"buffer":0,"byteOffset":40,"byteLength":12},{"buffer":0,"byteOffset":52,"byteLength":12}],
             "buffers":[{"byteLength":64,"uri":"data:application/octet-stream;base64,{{Convert.ToBase64String(data.ToArray())}}"}]{{extra}}}
            """;
    }

    static SolidModel Read(string json, Func<string, byte[]?>? beside = null) => ModelReader.Read(Encoding.UTF8.GetBytes(json), ".gltf", Pictures, beside);

    [Test]
    static void PiecesStandWhereTheirParentsPutThem()
    {
        var m = Read(Gltf("""[{"children":[1,2],"scale":[1,2,1]},{"mesh":0},{"mesh":0,"translation":[9,0,0],"rotation":[0,0.7071068,0,0.7071068]}]"""));
        Healthy(m);
        Assert.Equal(2, m.Triangles);
        Assert.Near(1, m.Max.X, 1e-5);
        Assert.Near(2 / 9.0, m.Max.Y, 1e-4);
        Assert.Near(1 / 9.0, m.Max.Z, 1e-4);
        // A mirrored piece keeps facing out.
        var mirrored = Read(Gltf("""[{"mesh":0,"scale":[-1,1,1]}]"""));
        var (a, b, c) = ((int)mirrored.Indices[0], (int)mirrored.Indices[1], (int)mirrored.Indices[2]);
        Assert.True(Vector3.Cross(Place(mirrored, b) - Place(mirrored, a), Place(mirrored, c) - Place(mirrored, a)).Z > 0);
    }

    [Test]
    static void ABodyWithBonesStandsInItsPose()
    {
        var m = Read(Gltf("""[{"children":[1,2,3]},{"mesh":0,"skin":0,"translation":[50,0,0]},{},{"scale":[1,3,1]}]""", """, "skins":[{"joints":[2,3]}]""", ""","JOINTS_0":2,"WEIGHTS_0":3"""));
        Assert.Near(1, m.Max.Y, 1e-5);
        Assert.Near(1 / 3.0, m.Max.X, 1e-4);
    }

    [Test]
    static void HostileModelsAreRefusedWithTheirReason()
    {
        const string node = """[{"mesh":0}]""";
        Read(Gltf(node));
        Problem(ModelProblem.Damaged, () => Read(Gltf("""[{"children":[1]},{"children":[0],"mesh":0}]""")));
        Problem(ModelProblem.Damaged, () => Read(Gltf("""[{"children":[7]}]""")));
        Problem(ModelProblem.Damaged, () => Read(Gltf("""[{"mesh":3}]""")));
        Problem(ModelProblem.Damaged, () => Read(Gltf("""[{"mesh":-2147483648}]""").Replace("\"count\":3,\"type\":\"VEC3\"", "\"count\":4,\"type\":\"VEC3\"").Replace("-2147483648", "0")));
        Problem(ModelProblem.Damaged, () => Read(Gltf(node).Replace("\"byteLength\":36", "\"byteLength\":36,\"byteStride\":2000000000")));
        Problem(ModelProblem.Damaged, () => Read(Gltf(node).Replace("\"byteOffset\":36", "\"byteOffset\":2147483647")));
        Problem(ModelProblem.Damaged, () => Read(Gltf("""[{"mesh":0,"scale":[1,1]}]""")));
        Problem(ModelProblem.TooBig, () => Read(Gltf(node).Replace("\"count\":3,\"type\":\"SCALAR\"", "\"count\":900000000,\"type\":\"SCALAR\"")));
        Problem(ModelProblem.Compressed, () => Read(Gltf(node, """, "extensionsRequired":["KHR_draco_mesh_compression"]""")));
        Problem(ModelProblem.Compressed, () => Read(Gltf(node, primitive: ""","extensions":{"KHR_draco_mesh_compression":{}}""")));
        Problem(ModelProblem.Unsupported, () => Read(Gltf(node, """, "extensionsRequired":["EVIL_run_code"]""")));
        Problem(ModelProblem.Empty, () => Read(Gltf("[{}]")));
        Problem(ModelProblem.NotAModel, () => ModelReader.Read(Encoding.UTF8.GetBytes("hello"), ".glb", Pictures));
        Problem(ModelProblem.NotAModel, () => ModelReader.Read(new byte[10], ".exe", Pictures));
        // Another file only comes from the user's own folder, and never from inside a package.
        var outside = System.Text.RegularExpressions.Regex.Replace(Gltf(node), "data:[^\"]*", "../secret.bin");
        Problem(ModelProblem.MissingFile, () => Read(outside));
        Problem(ModelProblem.Damaged, () => Obj("v 0 0 0\nf 1 2 3"));
        Problem(ModelProblem.Damaged, () => Obj("v 0 0 0\nv 1 0 0\nv 0 1 nan\nf 1 2 3"));
        Problem(ModelProblem.Damaged, () => Obj("v 0 0 zero"));
        Problem(ModelProblem.Empty, () => Obj("v 1 1 1\nv 1 1 1\nv 1 1 1\nf 1 2 3"));
        var many = new StringBuilder("v 0 0 0\nv 1 0 0\nv 0 1 0\n");
        for (var i = 0; i <= ModelLimits.MaxTriangles; i++) many.Append("f 1 2 3\n");
        Problem(ModelProblem.TooBig, () => Obj(many.ToString()));
    }

    [Test]
    static void FilesOfAModelOnlyComeFromItsFolder()
    {
        var work = GlowTestKit.Work("model");
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(work, "mine")).FullName;
            Directory.CreateDirectory(Path.Combine(folder, "textures"));
            File.WriteAllBytes(Path.Combine(work, "secret.png"), GlowTestKit.Png());
            File.WriteAllBytes(Path.Combine(folder, "textures", "in.png"), GlowTestKit.Png());
            SolidModel With(string name)
            {
                File.WriteAllText(Path.Combine(folder, "m.mtl"), $"newmtl a\nmap_Kd {name}\n");
                File.WriteAllText(Path.Combine(folder, "m.obj"), "mtllib m.mtl\nusemtl a\n" + Cube);
                return ModelReader.ReadFile(Path.Combine(folder, "m.obj"), Pictures);
            }
            Assert.Equal(1, With("textures/in.png").Pictures.Count);
            Assert.Equal(1, With("textures\\in.png").Pictures.Count);
            foreach (var name in new[] { "../secret.png", "..\\secret.png", Path.Combine(work, "secret.png"), "\\\\server\\share\\x.png", "http://x/y.png", "NUL", "textures" })
                Assert.Equal(0, With(name).Pictures.Count);
        }
        finally { Directory.Delete(work, true); }
    }

    [Test]
    static void DamagedModelsOnlyEverRaiseTheirOwnException()
    {
        var random = new Random(31);
        var files = new Dictionary<string, byte[]> { ["a.mtl"] = Encoding.UTF8.GetBytes("newmtl p\nmap_Kd p.png"), ["p.png"] = GlowTestKit.Png() };
        var solid = Obj("mtllib a.mtl\nusemtl p\n" + Cube, name => files.GetValueOrDefault(name));
        var samples = new (string Kind, byte[] Data)[]
        {
            (".glb", GltfFile.Write(solid)), (".gltf", Encoding.UTF8.GetBytes(Gltf("""[{"children":[1]},{"mesh":0,"skin":0},{}]""", """, "skins":[{"joints":[0,2]}]""", ""","JOINTS_0":2,"WEIGHTS_0":3"""))),
            (".obj", Encoding.UTF8.GetBytes(Cube)), (".stl", Encoding.UTF8.GetBytes("solid\nvertex 0 0 5\nvertex 1 0 5\nvertex 0 1 5\n")),
        };
        var watch = Stopwatch.StartNew();
        var opened = 0;
        foreach (var (kind, data) in samples)
            for (var i = 0; i < 4000; i++)
            {
                var bytes = (byte[])data.Clone();
                for (var k = 0; k < 1 + random.Next(4); k++) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                if (random.Next(6) == 0) bytes = bytes[..random.Next(1, bytes.Length)];
                try { Healthy(ModelReader.Read(bytes, kind, Pictures)); opened++; }
                catch (ModelException) { }
                catch (Exception ex) { throw new AssertionException($"{kind} mutation {i} raised {ex.GetType().Name}: {ex}"); }
                if (kind != ".glb") continue;
                try { MediaValidator.Validate(GlowMediaKind.Model, new MemoryStream(bytes)); }
                catch (GlowSecurityException) { }
            }
        Assert.True(opened > 500);
        if (watch.Elapsed > TimeSpan.FromSeconds(60)) throw new AssertionException($"Too slow: {watch.Elapsed}.");
    }

    [Test]
    static void AHeavyModelOpensQuickly()
    {
        var text = new StringBuilder();
        const int side = 380;
        for (var y = 0; y <= side; y++)
            for (var x = 0; x <= side; x++) text.Append("v ").Append(x).Append(' ').Append(x * y % 7).Append(' ').Append(y).Append('\n');
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var a = y * (side + 1) + x + 1;
                text.Append("f ").Append(a).Append(' ').Append(a + 1).Append(' ').Append(a + side + 2).Append(' ').Append(a + side + 1).Append('\n');
            }
        var watch = Stopwatch.StartNew();
        var m = Obj(text.ToString());
        var file = GltfFile.Write(m);
        Assert.Equal(side * side * 2, m.Triangles);
        Assert.Equal(m.Triangles, ModelReader.Read(file, ".glb", Pictures).Triangles);
        if (watch.Elapsed > TimeSpan.FromSeconds(12)) throw new AssertionException($"Too slow: {watch.Elapsed}.");
    }

    // ------------------------------------------------------------------ in packages

    [Test]
    static void APackageCarriesModelsWithTheSameChecks()
    {
        var work = GlowTestKit.Work("glb");
        GlowThreat? With(params (string Name, byte[] Data)[] files)
        {
            var spec = GlowTestKit.ValidSpec();
            foreach (var (name, data) in files) spec.Entries.Add(new ZipEntrySpec { Name = name, Data = data });
            return GlowTestKit.TryExtract(GlowTestKit.BuildZip(spec), work);
        }
        try
        {
            var good = GltfFile.Write(Obj(Cube));
            Assert.True(With(("model-1.glb", good)) is null);
            Assert.Equal<GlowThreat?>(GlowThreat.Content, With(("model-1.glb", good.Concat(new byte[] { 1 }).ToArray())));
            Assert.Equal<GlowThreat?>(GlowThreat.Content, With(("model-1.glb", Encoding.UTF8.GetBytes(Cube))));
            Assert.Equal<GlowThreat?>(GlowThreat.EntryName, With(("model-1.obj", Encoding.UTF8.GetBytes(Cube))));
            Assert.Equal<GlowThreat?>(GlowThreat.EntryName, With(("model-1.gltf", good)));
            Assert.Equal<GlowThreat?>(GlowThreat.Size, With(Enumerable.Range(1, GlowLimits.MaxModels + 1).Select(i => ($"model-{i}.glb", good)).ToArray()));
            // A picture inside the model is checked like any other one.
            var files = new Dictionary<string, byte[]> { ["a.mtl"] = Encoding.UTF8.GetBytes("newmtl p\nmap_Kd p.png"), ["p.png"] = GlowTestKit.Png(trailer: new byte[] { 1, 2, 3 }) };
            Assert.Equal<GlowThreat?>(GlowThreat.Content, With(("model-1.glb", GltfFile.Write(Obj("mtllib a.mtl\nusemtl p\n" + Cube, n => files.GetValueOrDefault(n))))));
            files["p.png"] = GlowTestKit.Png(4096, 16);
            Assert.Equal<GlowThreat?>(GlowThreat.Size, With(("model-1.glb", GltfFile.Write(Obj("mtllib a.mtl\nusemtl p\n" + Cube, n => files.GetValueOrDefault(n))))));
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
}
