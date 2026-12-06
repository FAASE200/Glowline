using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Glowline.Models;
using Glowline.Security;
using Glowline.Services;

namespace Glowline;

// Hostile-package checks that need the real app: the antivirus hook and the full import pipeline.
// The files are inert imitations (the standard antivirus test string, appended data, a fake
// program header) built in memory, and nothing here is ever run.
internal static partial class SelfTest
{
    static void RunSecurityChecks(Action<bool, string> check)
    {
        using var amsi = new AmsiContentScanner();
        if (amsi.IsAvailable)
        {
            var eicar = Encoding.ASCII.GetBytes(ContentSignatures.EicarText());
            check(amsi.ScanBytes(eicar, "eicar.txt").Outcome == ScanOutcome.Blocked,
                "Windows antivirus (AMSI) flags the standard test string");
            check(amsi.ScanBytes(Encoding.ASCII.GetBytes("just some harmless text"), "plain.txt").Outcome == ScanOutcome.Clean,
                "Windows antivirus (AMSI) accepts harmless text");
        }
        else
        {
            Console.WriteLine("NOTE antivirus interface unavailable: AMSI checks skipped");
        }

        var root = Path.Combine(Path.GetTempPath(), "glowline-security-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        var previousMedia = VisualizerMediaStore.Directory;
        VisualizerMediaStore.Directory = Path.Combine(root, "media");
        try
        {
            var good = Path.Combine(root, "good.glow");
            GlowPackageService.ExportAsync(new DesignProfile { Name = "Safe" }, null, good).GetAwaiter().GetResult();
            check(GlowPackageService.ImportAsync(good).GetAwaiter().GetResult().Profile.Name == "Safe",
                "an ordinary package still imports");

            // A scene with a picture layer and reactions travels in a package and comes back intact.
            var pngBytes = Png();
            string stored;
            using (var ms = new MemoryStream(pngBytes))
                stored = VisualizerMediaStore.StoreAsync(ms, ".png", VisualizerMediaStore.MaxImageBytes).GetAwaiter().GetResult();
            var scene = new DesignProfile { Name = "Scene" };
            scene.Visualizer.Enabled = true;
            var pictureLayer = new SceneLayer { Name = "Logo", Kind = SceneLayerKind.Image, Asset = stored, X = 0.25, Y = 0.75, Width = 0.3, Height = 0.4, Rotation = 12, Order = 3 };
            pictureLayer.Reactions.Add(new SceneReaction { Source = ReactionSource.Bass, Target = ReactionTarget.Scale, Amount = 0.6, Smooth = 0.2, Threshold = 0.1, Invert = true });
            var textLayer = new SceneLayer { Name = "Title", Kind = SceneLayerKind.Text, Text = "{title} ♪ {artist}", FontSize = 64, Color = "#FFD54F", Order = 4 };
            var spectrumLayer = new SceneLayer { Name = "Bars", Kind = SceneLayerKind.Spectrum, Spectrum = SpectrumStyle.Circle, Bands = 64, Fill2 = "#FF7AB6", Order = 5 };
            scene.Visualizer.Layers.AddRange(new[] { pictureLayer, textLayer, spectrumLayer });
            scene.Visualizer.LyricsOrder = 10;
            var scenePath = Path.Combine(root, "scene.glow");
            GlowPackageService.ExportAsync(scene, null, scenePath).GetAwaiter().GetResult();
            VisualizerMediaStore.Directory = Path.Combine(root, "media-elsewhere");
            var sceneBack = GlowPackageService.ImportAsync(scenePath).GetAwaiter().GetResult().Profile.Visualizer;
            check(sceneBack.Layers.Count == 3 && sceneBack.Layers[0].Name == "Logo" && sceneBack.Layers[1].Text == "{title} ♪ {artist}" &&
                  sceneBack.Layers[2].Spectrum == SpectrumStyle.Circle && sceneBack.Layers[2].Fill2 == "#FF7AB6" && sceneBack.LyricsOrder == 10,
                "a scene with layers round-trips through a package");
            var back0 = sceneBack.Layers[0];
            check(back0.Reactions.Count == 1 && back0.Reactions[0].Invert && Math.Abs(back0.Reactions[0].Amount - 0.6) < 1e-9 &&
                  Math.Abs(back0.Rotation - 12) < 1e-9 && VisualizerMediaStore.Resolve(back0.Asset) is not null,
                "layer reactions and pictures round-trip through a package");
            VisualizerMediaStore.Directory = Path.Combine(root, "media");

            bool Refused(string label, Action<ZipArchive> tamper)
            {
                var path = Path.Combine(root, Guid.NewGuid().ToString("N")[..6] + ".glow");
                File.Copy(good, path);
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) tamper(zip);
                try { GlowPackageService.ImportAsync(path).GetAwaiter().GetResult(); }
                catch (InvalidDataException) { return true; }
                Console.WriteLine("  accepted: " + label);
                return false;
            }

            static void Put(ZipArchive zip, string name, byte[] data)
            {
                zip.GetEntry(name)?.Delete();
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }

            var eiPng = Png(extraChunk: "tEXt", data: Encoding.ASCII.GetBytes("c\0" + ContentSignatures.EicarText()));
            check(Refused("eicar in preview", z => Put(z, "preview.png", eiPng)),
                "a package hiding the antivirus test string inside its preview is refused");
            check(Refused("trailer", z => Put(z, "preview.png", Png().Concat(Encoding.ASCII.GetBytes("MZ appended")).ToArray())),
                "a picture with data appended after its end is refused");
            check(Refused("exe entry", z => Put(z, "evil.exe", new byte[] { 0x4D, 0x5A, 0, 0 })),
                "a package carrying a program file is refused");
            var fakeProgram = new byte[1024];
            fakeProgram[0] = (byte)'M'; fakeProgram[1] = (byte)'Z';
            check(Refused("mz as png", z => Put(z, "img-2.png", fakeProgram)),
                "a program disguised as a picture is refused");

            var leftovers = Directory.Exists(Path.Combine(SettingsService.DataDir, "staging"))
                ? Directory.GetDirectories(Path.Combine(SettingsService.DataDir, "staging")).Length
                : 0;
            check(leftovers == 0, $"refused packages leave nothing in the staging folder (found {leftovers})");
        }
        finally
        {
            VisualizerMediaStore.Directory = previousMedia;
            try { Directory.Delete(root, true); } catch { }
        }
    }

    static byte[] Png(string? extraChunk = null, byte[]? data = null)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        void Chunk(string type, byte[] body)
        {
            var len = new byte[] { (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length };
            var t = Encoding.ASCII.GetBytes(type);
            ms.Write(len); ms.Write(t); ms.Write(body);
            var crc = Crc32.Update(Crc32.Compute(t), body);
            ms.Write(new[] { (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc });
        }
        Chunk("IHDR", new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0 });
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true)) zs.Write(new byte[] { 0, 255, 255, 255, 255 });
        Chunk("IDAT", z.ToArray());
        if (extraChunk is not null) Chunk(extraChunk, data ?? Array.Empty<byte>());
        Chunk("IEND", Array.Empty<byte>());
        return ms.ToArray();
    }
}
