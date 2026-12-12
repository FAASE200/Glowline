using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Glowline.Localization;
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

            // The lyric studio options travel in a package and come back exactly.
            var studio = new DesignProfile { Name = "Studio" };
            var sv = studio.Visualizer;
            sv.LyricsScale = 3.4; sv.LyricsLineHeight = 0.7; sv.LyricsX = 1.1; sv.LyricsY = -0.1; sv.LyricsWidthPercent = 130;
            sv.LyricsHeightPercent = 140; sv.LyricsDistanceFade = 0; sv.LyricsInactiveScale = 1; sv.LyricsDistanceBlur = 0;
            sv.LyricsDimUnsung = false; sv.LyricsBleed = true; sv.LyricsMirrorX = true; sv.LyricsRotation = -6; sv.LyricsSkew = 4;
            sv.LyricsBlur = 1.5; sv.LyricsCondense = 0.82; sv.LyricsPageMode = true; sv.LyricsPageLines = 7;
            sv.LyricsHighlightStyle = LyricsHighlightStyle.Marker; sv.LyricsMarkerColor = "#F2E600"; sv.LyricsMarkerPadding = 0.2;
            sv.LyricsMarkerRadius = 0.5; sv.BackgroundColor2 = "#FF6A3C"; sv.BackgroundGradientAngle = 30; sv.BackgroundGrain = 0.35;
            var studioPath = Path.Combine(root, "studio.glow");
            GlowPackageService.ExportAsync(studio, null, studioPath).GetAwaiter().GetResult();
            var sb2 = GlowPackageService.ImportAsync(studioPath).GetAwaiter().GetResult().Profile.Visualizer;
            check(sb2.LyricsScale == 3.4 && sb2.LyricsLineHeight == 0.7 && sb2.LyricsX == 1.1 && sb2.LyricsY == -0.1 &&
                  sb2.LyricsWidthPercent == 130 && sb2.LyricsHeightPercent == 140 && sb2.LyricsDistanceFade == 0 &&
                  sb2.LyricsInactiveScale == 1 && sb2.LyricsDistanceBlur == 0 && !sb2.LyricsDimUnsung && sb2.LyricsBleed &&
                  sb2.LyricsMirrorX && !sb2.LyricsMirrorY && sb2.LyricsRotation == -6 && sb2.LyricsSkew == 4 && sb2.LyricsBlur == 1.5 &&
                  sb2.LyricsCondense == 0.82 && sb2.LyricsPageMode && sb2.LyricsPageLines == 7 &&
                  sb2.LyricsHighlightStyle == LyricsHighlightStyle.Marker && sb2.LyricsMarkerColor == "#F2E600" &&
                  sb2.LyricsMarkerPadding == 0.2 && sb2.LyricsMarkerRadius == 0.5 && sb2.BackgroundColor2 == "#FF6A3C" &&
                  sb2.BackgroundGradientAngle == 30 && sb2.BackgroundGrain == 0.35,
                "the lyric studio options round-trip through a package");

            // A package whose manifest asks for studio values out of range is refused, not clamped silently.
            bool RefusedManifest(string label, string key, string value)
            {
                var path = Path.Combine(root, Guid.NewGuid().ToString("N")[..6] + ".glow");
                using (var source = ZipFile.OpenRead(good))
                using (var target = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    foreach (var entry in source.Entries)
                    {
                        byte[] data;
                        using (var s = entry.Open())
                        using (var ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
                        if (entry.FullName == "manifest.json")
                        {
                            var json = Encoding.UTF8.GetString(data);
                            var edited = System.Text.RegularExpressions.Regex.Replace(json,
                                "\"" + key + "\":(\"[^\"]*\"|[^,}]*)", "\"" + key + "\":" + value);
                            if (edited == json) { Console.WriteLine("  key not found: " + key); return false; }
                            data = Encoding.UTF8.GetBytes(edited);
                        }
                        using var t = target.CreateEntry(entry.FullName, CompressionLevel.SmallestSize).Open();
                        t.Write(data);
                    }
                }
                try { GlowPackageService.ImportAsync(path).GetAwaiter().GetResult(); }
                catch (InvalidDataException) { return true; }
                Console.WriteLine("  accepted: " + label);
                return false;
            }
            check(RefusedManifest("huge scale", "lyricsScale", "99") &&
                  RefusedManifest("negative blur", "lyricsBlur", "-1") &&
                  RefusedManifest("unknown highlight", "lyricsHighlightStyle", "\"Laser\"") &&
                  RefusedManifest("bad marker color", "lyricsMarkerColor", "\"url(x)\"") &&
                  RefusedManifest("too many page lines", "lyricsPageLines", "5000") &&
                  RefusedManifest("text grain", "backgroundGrain", "\"lots\"") &&
                  RefusedManifest("box far away", "lyricsX", "40") &&
                  RefusedManifest("wide box", "lyricsWidthPercent", "1e9") &&
                  RefusedManifest("background racing", "backgroundReactSpeed", "99") &&
                  RefusedManifest("background zoom", "backgroundReactZoom", "-1") &&
                  RefusedManifest("unknown music source", "backgroundReactSource", "\"Laser\"") &&
                  RefusedManifest("unknown alignment", "lyricsAlign", "\"Diagonal\"") &&
                  RefusedManifest("glide as text", "lyricsNoGlide", "\"maybe\"") &&
                  RefusedManifest("unknown background", "backgroundKind", "\"Webcam\""),
                "a package asking for lyric studio values out of range is refused");

            // Every built-in template can be shared as a .glow and comes back the same. The files are kept in the
            // (test) data folder, as examples of what the builder makes.
            var templatesDir = Path.Combine(SettingsService.DataDir, "templates");
            Directory.CreateDirectory(templatesDir);
            var templatesOk = true;
            foreach (var template in VisualizerTemplates.All)
            {
                var original = template.Create();
                var path = Path.Combine(templatesDir, template.Id + ".glow");
                VisualizerLibraryService.ExportAsync(Loc.T("VisualizerTemplate" + template.Id), original, null, path)
                    .GetAwaiter().GetResult();
                GlowPackageService.VerifyAsync(path).GetAwaiter().GetResult();
                var back = GlowPackageService.ImportAsync(path).GetAwaiter().GetResult().Profile.Visualizer;
                templatesOk &= System.Text.Json.JsonSerializer.Serialize(back) == System.Text.Json.JsonSerializer.Serialize(original);
            }
            check(templatesOk, "the built-in templates round-trip through a package");

            // The animated cover needs no file, so it travels as it is (and never asks for a path).
            var cover = VisualizerTemplates.All[0].Create();
            cover.BackgroundKind = VisualizerBackgroundKind.Cover;
            cover.LyricsNoGlide = true;
            var coverPath = Path.Combine(templatesDir, "cover-test.glow");
            VisualizerLibraryService.ExportAsync("cover", cover, null, coverPath).GetAwaiter().GetResult();
            var coverBack = GlowPackageService.ImportAsync(coverPath).GetAwaiter().GetResult().Profile.Visualizer;
            check(coverBack.BackgroundKind == VisualizerBackgroundKind.Cover && coverBack.BackgroundFile.Length == 0 &&
                  coverBack.LyricsNoGlide, "an animated cover background round-trips through a package");
            File.Delete(coverPath);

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
