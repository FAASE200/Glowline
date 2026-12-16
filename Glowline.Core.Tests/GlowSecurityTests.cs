using System.Diagnostics;
using System.Text;
using Glowline.Security;

namespace Glowline.Core.Tests;

// The importer against hostile packages. Each test builds an inert imitation of
// a known trick in memory and checks that the importer refuses it for the right
// reason, leaves nothing behind in the staging folder, and never throws
// anything but its own security exception.

static class GlowSecurityTests
{
    static void Refused(string name, ZipSpec spec, GlowThreat expected)
    {
        var work = GlowTestKit.Work(name);
        try
        {
            var outcome = GlowTestKit.TryExtract(GlowTestKit.BuildZip(spec), work);
            if (outcome != expected)
                throw new AssertionException($"{name}: expected {expected} but the outcome was {(outcome?.ToString() ?? "ACCEPTED")}");
            Assert.Equal(0, GlowTestKit.LeftoverStaging(work));
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    static ZipSpec WithEntry(ZipEntrySpec extra, bool replaceManifestOrder = false)
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries.Add(extra);
        return spec;
    }

    // ------------------------------------------------------------ the happy path

    [Test]
    static void AValidPackageIsAcceptedAndCleanedUp()
    {
        var work = GlowTestKit.Work("valid");
        try
        {
            var path = GlowTestKit.WriteFile(work, "ok.glow", GlowTestKit.BuildZip(GlowTestKit.ValidSpec()));
            string staging;
            using (var result = GlowArchiveReader.Extract(path, Path.Combine(work, "staging")))
            {
                staging = result.StagingDirectory;
                Assert.Equal(7, result.Media.Count);
                Assert.True(result.Preview is { Length: > 0 });
                Assert.True(result.ManifestJson.Contains("glowline.glow"));
                Assert.True(File.Exists(Path.Combine(staging, "img-1.png")));
                Assert.False(result.AntivirusChecked);
            }
            Assert.False(Directory.Exists(staging));
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    // ------------------------------------------------------------ models of test versions

    static byte[] OldModel(int extra = 0, uint magic = 0x46546C67)
    {
        var data = new byte[12 + extra];
        BitConverter.GetBytes(magic).CopyTo(data, 0);
        BitConverter.GetBytes(2u).CopyTo(data, 4);
        BitConverter.GetBytes(12u).CopyTo(data, 8);
        return data;
    }

    [Test]
    static void TheModelOfAnOldTestDesignIsAcceptedOnlyIfItIsOne()
    {
        var work = GlowTestKit.Work("old-model");
        try
        {
            Assert.True(GlowTestKit.TryExtract(GlowTestKit.BuildZip(WithEntry(new ZipEntrySpec { Name = "model-1.glb", Data = OldModel() })), work) is null);
            foreach (var bad in new[]
            {
                new ZipEntrySpec { Name = "model-1.glb", Data = OldModel(magic: 0x00905A4D) },
                new ZipEntrySpec { Name = "model-1.glb", Data = OldModel(extra: 40) },
                new ZipEntrySpec { Name = "model-1.glb", Data = new byte[5] },
                new ZipEntrySpec { Name = "model-1.obj", Data = OldModel() },
            })
                Assert.True(GlowTestKit.TryExtract(GlowTestKit.BuildZip(WithEntry(bad)), work) is not null);
            var many = GlowTestKit.ValidSpec();
            for (var i = 1; i <= GlowLimits.MaxModels + 1; i++) many.Entries.Add(new ZipEntrySpec { Name = $"model-{i}.glb", Data = OldModel() });
            Assert.True(GlowTestKit.TryExtract(GlowTestKit.BuildZip(many), work) is not null);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    // ------------------------------------------------------------ archive tricks

    [Test]
    static void ProgramPrefixedToAZipIsRefused()
    {
        var spec = GlowTestKit.ValidSpec();
        var prefixed = new ZipSpec { Prefix = Encoding.ASCII.GetBytes("MZ\u0090\0 stub that is not a real program") };
        prefixed.Entries.AddRange(spec.Entries);
        Refused(nameof(ProgramPrefixedToAZipIsRefused), prefixed, GlowThreat.Archive);
    }

    [Test]
    static void DataAfterTheEndOfTheArchiveIsRefused()
    {
        var spec = new ZipSpec { Trailing = Encoding.ASCII.GetBytes("appended payload") };
        spec.Entries.AddRange(GlowTestKit.ValidSpec().Entries);
        Refused(nameof(DataAfterTheEndOfTheArchiveIsRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void HiddenBytesBetweenEntriesAreRefused()
    {
        var spec = new ZipSpec();
        spec.Entries.AddRange(GlowTestKit.ValidSpec().Entries);
        spec.GapAfter[2] = Encoding.ASCII.GetBytes("hidden between entries");
        Refused(nameof(HiddenBytesBetweenEntriesAreRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void ArchiveCommentsAreLimited()
    {
        var spec = new ZipSpec { Comment = new byte[200] };
        spec.Entries.AddRange(GlowTestKit.ValidSpec().Entries);
        Refused(nameof(ArchiveCommentsAreLimited) + "-long", spec, GlowThreat.Archive);
        var binary = new ZipSpec { Comment = new byte[] { 1, 2, 3 } };
        binary.Entries.AddRange(GlowTestKit.ValidSpec().Entries);
        Refused(nameof(ArchiveCommentsAreLimited) + "-binary", binary, GlowThreat.Archive);
    }

    [Test]
    static void ExtraFieldsThatCouldCarryDataAreRefused()
    {
        var extra = new byte[] { 0x99, 0x99, 0x04, 0x00, 1, 2, 3, 4 };
        var spec = GlowTestKit.ValidSpec();
        spec.Entries[2] = new ZipEntrySpec { Name = "img-1.png", Data = GlowTestKit.Png(), Extra = extra };
        Refused(nameof(ExtraFieldsThatCouldCarryDataAreRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void EncryptedEntriesAreRefused()
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries[2] = new ZipEntrySpec { Name = "img-1.png", Data = GlowTestKit.Png(), Flags = 1 };
        Refused(nameof(EncryptedEntriesAreRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void SymbolicLinksAreRefused()
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries[2] = new ZipEntrySpec
        {
            Name = "img-1.png", Data = Encoding.ASCII.GetBytes("C:\\Windows\\System32\\config\\SAM"),
            MadeBy = (3 << 8) | 20, ExternalAttributes = 0xA1FFu << 16,
        };
        Refused(nameof(SymbolicLinksAreRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void PathTricksInEntryNamesAreRefused()
    {
        var names = new[]
        {
            "../evil.exe", "..\\evil.exe", "sub/img-1.png", "C:evil.png", "img-1.png:payload.exe", "CON.png",
            "NUL", "img-1.png.", ".hidden", "img-1.png ", "IMG-1.PNG", "img-1.exe", "evil.dll", "img-1.png.exe",
            "img%2e%2e.png", "~1evil.png", "img-1.glow", "nested.zip", "autorun.inf", "run.bat", "a.lnk",
        };
        foreach (var name in names)
        {
            var spec = GlowTestKit.ValidSpec();
            spec.Entries.Add(new ZipEntrySpec { Name = name, Data = GlowTestKit.Png() });
            var work = GlowTestKit.Work("name");
            try
            {
                byte[] bytes;
                try { bytes = GlowTestKit.BuildZip(spec); }
                catch (ArgumentException) { continue; }
                var outcome = GlowTestKit.TryExtract(bytes, work);
                if (outcome is null) throw new AssertionException($"The entry name '{name}' was accepted.");
                Assert.Equal(0, GlowTestKit.LeftoverStaging(work));
            }
            finally { try { Directory.Delete(work, true); } catch { } }
        }
    }

    [Test]
    static void NonAsciiAndDirectionTricksInNamesAreRefused()
    {
        // Built by hand: a right-to-left override makes "img-1\u202Egnp.exe" display as "img-1exe.png".
        var spec = GlowTestKit.ValidSpec();
        var name = "img-9\u202Egnp.exe";
        var bytes = GlowTestKit.BuildZip(spec);
        var work = GlowTestKit.Work("rlo");
        try
        {
            // Replace the last entry's name bytes with UTF-8 containing the override (same length trick is not needed: sizes are rebuilt).
            var tricked = new ZipSpec();
            tricked.Entries.AddRange(spec.Entries);
            tricked.Entries.Add(new ZipEntrySpec { Name = "img-9XXXXXXXXX", Data = GlowTestKit.Png() });
            var raw = GlowTestKit.BuildZip(tricked);
            var needle = Encoding.ASCII.GetBytes("img-9XXXXXXXXX");
            var replacement = Encoding.UTF8.GetBytes("img-9\u202Egnp.ex");
            Assert.Equal(needle.Length, replacement.Length);
            var count = 0;
            for (var i = 0; i + needle.Length <= raw.Length; i++)
            {
                if (!raw.AsSpan(i, needle.Length).SequenceEqual(needle)) continue;
                replacement.CopyTo(raw, i);
                count++;
            }
            Assert.Equal(2, count);
            Assert.True(GlowTestKit.TryExtract(raw, work) is not null);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
        _ = name;
    }

    [Test]
    static void NamesThatDifferOnlyByCaseCollide()
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "img-1.PNG", Data = GlowTestKit.Png() });
        Refused(nameof(NamesThatDifferOnlyByCaseCollide), spec, GlowThreat.Archive);
    }

    [Test]
    static void DuplicateNamesAreRefused()
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "img-1.png", Data = GlowTestKit.Png() });
        Refused(nameof(DuplicateNamesAreRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void LocalHeaderNamesMustMatchTheDirectory()
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries[2] = new ZipEntrySpec { Name = "img-1.png", Data = GlowTestKit.Png(), LocalName = "img-9.png" };
        Refused(nameof(LocalHeaderNamesMustMatchTheDirectory), spec, GlowThreat.Archive);
    }

    [Test]
    static void TheManifestMustComeFirst()
    {
        var spec = new ZipSpec();
        var valid = GlowTestKit.ValidSpec().Entries;
        spec.Entries.Add(valid[1]);
        spec.Entries.Add(valid[0]);
        Refused(nameof(TheManifestMustComeFirst), spec, GlowThreat.Archive);
    }

    [Test]
    static void APackageWithoutAManifestIsRefused()
    {
        var spec = new ZipSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "preview.png", Data = GlowTestKit.Png() });
        Refused(nameof(APackageWithoutAManifestIsRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void TooManyEntriesAreRefused()
    {
        var spec = new ZipSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "manifest.json", Data = Encoding.UTF8.GetBytes(GlowTestKit.ManifestText) });
        for (var i = 1; i <= GlowLimits.MaxEntries + 2; i++)
            spec.Entries.Add(new ZipEntrySpec { Name = $"img-{i}.png", Data = GlowTestKit.Png() });
        Refused(nameof(TooManyEntriesAreRefused), spec, GlowThreat.Archive);
    }

    [Test]
    static void TooManyImagesAreRefusedEvenUnderTheEntryLimit()
    {
        var spec = new ZipSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "manifest.json", Data = Encoding.UTF8.GetBytes(GlowTestKit.ManifestText) });
        for (var i = 1; i <= GlowLimits.MaxImages + 2; i++)
            spec.Entries.Add(new ZipEntrySpec { Name = $"img-{i}.png", Data = GlowTestKit.Png() });
        Refused(nameof(TooManyImagesAreRefusedEvenUnderTheEntryLimit), spec, GlowThreat.Size);
    }

    [Test]
    static void TruncatedAndEmptyFilesAreRefused()
    {
        var work = GlowTestKit.Work("trunc");
        try
        {
            var good = GlowTestKit.BuildZip(GlowTestKit.ValidSpec());
            foreach (var cut in new[] { 0, 1, 10, 30, good.Length / 2, good.Length - 30, good.Length - 1 })
            {
                var outcome = GlowTestKit.TryExtract(good.AsSpan(0, cut).ToArray(), work);
                if (outcome is null) throw new AssertionException($"A package cut at {cut} bytes was accepted.");
            }
            Assert.Equal(0, GlowTestKit.LeftoverStaging(work));
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Test]
    static void NotAZipAtAllIsRefused()
    {
        var work = GlowTestKit.Work("notzip");
        try
        {
            foreach (var bytes in new[]
                     {
                         Encoding.ASCII.GetBytes("not a zip, just text that is long enough to pass the size floor........"),
                         GlowTestKit.Png(64, 64), new byte[4096], Enumerable.Repeat((byte)0xFF, 4096).ToArray(),
                     })
                Assert.True(GlowTestKit.TryExtract(bytes, work) is not null);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    // ------------------------------------------------------------- size and bombs

    [Test]
    static void ADeclaredHugeEntryIsRefusedWithoutUnpacking()
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries[2] = new ZipEntrySpec
        {
            Name = "img-1.png", Data = GlowTestKit.Png(), SizeOverride = 900_000_000, Deflate = true,
        };
        Refused(nameof(ADeclaredHugeEntryIsRefusedWithoutUnpacking), spec, GlowThreat.Size);
    }

    [Test]
    static void ACompressionBombIsRefusedByItsRatio()
    {
        var zeros = new byte[60 * 1024 * 1024];
        var spec = GlowTestKit.ValidSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "vid-2.mp4", Data = zeros, Deflate = true });
        Refused(nameof(ACompressionBombIsRefusedByItsRatio), spec, GlowThreat.Compression);
    }

    [Test]
    static void AHeaderThatLiesAboutTheSizeIsCaught()
    {
        // The directory says 40 bytes; the deflate stream really holds 8 MB of zeros.
        var real = new byte[8 * 1024 * 1024];
        var spec = GlowTestKit.ValidSpec();
        spec.Entries.Add(new ZipEntrySpec
        {
            Name = "img-9.png", Data = new byte[40], SizeOverride = 40, RawStream = GlowTestKit.DeflateRaw(real),
            CrcOverride = Crc32.Compute(new byte[40]),
        });
        // .NET stops reading at the declared size, so the lie is defused and what is left fails the picture check.
        var work = GlowTestKit.Work("lie");
        try
        {
            Assert.True(GlowTestKit.TryExtract(GlowTestKit.BuildZip(spec), work) is not null);
            Assert.Equal(0, GlowTestKit.LeftoverStaging(work));
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Test]
    static void AWrongChecksumIsCaught()
    {
        var spec = GlowTestKit.ValidSpec();
        spec.Entries[2] = new ZipEntrySpec { Name = "img-1.png", Data = GlowTestKit.Png(), CrcOverride = 0x12345678 };
        Refused(nameof(AWrongChecksumIsCaught), spec, GlowThreat.Compression);
    }

    // --------------------------------------------------------- disguised content

    [Test]
    static void AProgramDisguisedAsAPictureIsRefused()
    {
        var program = new byte[2048];
        program[0] = (byte)'M'; program[1] = (byte)'Z';
        program[0x3C] = 0x80;
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(program, 0x80);
        Encoding.ASCII.GetBytes("This program cannot be run in DOS mode.").CopyTo(program, 0x4E);
        foreach (var name in new[] { "img-9.png", "img-9.jpg", "img-9.gif", "img-9.webp", "vid-9.mp4", "vid-9.webm", "font-9.ttf" })
        {
            var spec = GlowTestKit.ValidSpec();
            spec.Entries.Add(new ZipEntrySpec { Name = name, Data = program, Deflate = true });
            Refused(nameof(AProgramDisguisedAsAPictureIsRefused) + name, spec, name.StartsWith("font") ? GlowThreat.Font : GlowThreat.Content);
        }
    }

    [Test]
    static void APayloadAfterThePictureEndsIsRefused()
    {
        var payload = Encoding.ASCII.GetBytes("MZ-ish payload appended after the image data");
        var cases = new (string Name, byte[] Data)[]
        {
            ("img-9.png", GlowTestKit.Png(trailer: payload)),
            ("img-9.jpg", GlowTestKit.Jpeg(trailer: payload)),
            ("img-9.gif", GlowTestKit.Gif(trailer: payload)),
            ("img-9.webp", GlowTestKit.WebP(trailer: payload)),
            ("font-9.ttf", GlowTestKit.Font(trailer: payload)),
        };
        foreach (var (name, data) in cases)
        {
            var spec = GlowTestKit.ValidSpec();
            spec.Entries.Add(new ZipEntrySpec { Name = name, Data = data });
            Refused(nameof(APayloadAfterThePictureEndsIsRefused) + name, spec, name.EndsWith("ttf") ? GlowThreat.Font : GlowThreat.Content);
        }
    }

    [Test]
    static void AProgramHiddenInsideAPngMetadataChunkIsRefused()
    {
        var pe = new byte[600];
        pe[0] = (byte)'M'; pe[1] = (byte)'Z'; pe[0x3C] = 0x80;
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(pe, 0x80);
        var spec = GlowTestKit.ValidSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "img-9.png", Data = GlowTestKit.Png(extraChunk: "tEXt", extraChunkData: pe) });
        Refused(nameof(AProgramHiddenInsideAPngMetadataChunkIsRefused), spec, GlowThreat.Content);
    }

    [Test]
    static void TheStandardAntivirusTestStringHiddenInAPictureIsRefused()
    {
        var text = Encoding.ASCII.GetBytes("Comment\0" + ContentSignatures.EicarText());
        var spec = GlowTestKit.ValidSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "img-9.png", Data = GlowTestKit.Png(extraChunk: "tEXt", extraChunkData: text) });
        Refused(nameof(TheStandardAntivirusTestStringHiddenInAPictureIsRefused), spec, GlowThreat.Content);
    }

    [Test]
    static void ScriptsHiddenInMetadataAreRefused()
    {
        foreach (var script in new[]
                 {
                     "<script>alert(1)</script>", "powershell -enc AAAA", "cmd.exe /c calc", "#!/bin/sh\nrm -rf",
                     "<?php system($_GET[0]); ?>", "WScript.Shell", "mshta http://x", "vbscript:msgbox",
                     "javascript:void(0)", "<SCRIPT SRC=x>",
                 })
        {
            var spec = GlowTestKit.ValidSpec();
            spec.Entries.Add(new ZipEntrySpec
            {
                Name = "img-9.jpg", Data = GlowTestKit.Jpeg(comment: Encoding.ASCII.GetBytes(script)),
            });
            Refused(nameof(ScriptsHiddenInMetadataAreRefused), spec, GlowThreat.Content);
        }
    }

    [Test]
    static void ExecutableHeadersSplitAcrossChunksAreStillFound()
    {
        // A PE header placed so it straddles the 1 MB read boundary of the scanner.
        var ms = new MemoryStream();
        var filler = new byte[(1 << 20) - 20];
        ms.Write(filler);
        var pe = new byte[300];
        pe[0] = (byte)'M'; pe[1] = (byte)'Z'; pe[0x3C] = 0x40;
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(pe, 0x40);
        ms.Write(pe);
        ms.Position = 0;
        Assert.True(ContentSignatures.Find(ms) is not null);
    }

    [Test]
    static void OrdinaryMediaIsNotFlaggedBySignatures()
    {
        foreach (var data in new[]
                 {
                     GlowTestKit.Png(), GlowTestKit.Png(2000, 2000), GlowTestKit.Jpeg(), GlowTestKit.Gif(),
                     GlowTestKit.WebP(), GlowTestKit.Mp4(), GlowTestKit.WebM(), GlowTestKit.Font(),
                 })
            Assert.Null(ContentSignatures.Find(new MemoryStream(data)));
        var random = new byte[4 * 1024 * 1024];
        new Random(7).NextBytes(random);
        Assert.Null(ContentSignatures.Find(new MemoryStream(random)));
    }

    // ----------------------------------------------------------------- picture rules

    static void MediaRefused(string label, GlowMediaKind kind, byte[] data)
    {
        try
        {
            MediaValidator.Validate(kind, new MemoryStream(data));
        }
        catch (GlowSecurityException)
        {
            return;
        }
        throw new AssertionException($"{label}: the file was accepted.");
    }

    [Test]
    static void DamagedPicturesAreRefused()
    {
        MediaRefused("png bad crc", GlowMediaKind.Png, GlowTestKit.Png(badCrc: true));
        MediaRefused("png unknown chunk", GlowMediaKind.Png, GlowTestKit.Png(extraChunk: "evIL", extraChunkData: new byte[8]));
        MediaRefused("png huge", GlowMediaKind.Png, GlowTestKit.Png(70000, 70000));
        MediaRefused("png too many pixels", GlowMediaKind.Png, GlowTestKit.Png(16000, 16000));
        MediaRefused("png metadata flood", GlowMediaKind.Png, GlowTestKit.Png(extraChunk: "tEXt", extraChunkData: new byte[400_000]));
        MediaRefused("png truncated", GlowMediaKind.Png, GlowTestKit.Png()[..40]);
        MediaRefused("jpeg huge", GlowMediaKind.Jpeg, GlowTestKit.Jpeg(60000, 60000));
        MediaRefused("jpeg metadata flood", GlowMediaKind.Jpeg, GlowTestKit.Jpeg(comment: new byte[60000], commentRepeat: 6));
        MediaRefused("jpeg truncated", GlowMediaKind.Jpeg, GlowTestKit.Jpeg()[..30]);
        MediaRefused("gif frames", GlowMediaKind.Gif, GlowTestKit.Gif(frames: GlowLimits.MaxGifFrames + 5));
        MediaRefused("gif huge", GlowMediaKind.Gif, GlowTestKit.Gif(60000, 60000));
        MediaRefused("webp lying size", GlowMediaKind.WebP, GlowTestKit.WebP(sizeDelta: 40));
        MediaRefused("webp unknown chunk", GlowMediaKind.WebP, GlowTestKit.WebP(chunk: "EVIL"));
        MediaRefused("mp4 uuid box", GlowMediaKind.Mp4, GlowTestKit.Mp4(extraBox: "uuid"));
        MediaRefused("mp4 no ftyp", GlowMediaKind.Mp4, GlowTestKit.Mp4(ftypFirst: false));
        MediaRefused("webm wrong doctype", GlowMediaKind.WebM, GlowTestKit.WebM("zzzz"));
    }

    [Test]
    static void ValidPicturesPassTheirChecks()
    {
        Assert.Equal(16, MediaValidator.Validate(GlowMediaKind.Png, new MemoryStream(GlowTestKit.Png())).Width);
        Assert.Equal(16, MediaValidator.Validate(GlowMediaKind.Jpeg, new MemoryStream(GlowTestKit.Jpeg())).Height);
        Assert.Equal(3, MediaValidator.Validate(GlowMediaKind.Gif, new MemoryStream(GlowTestKit.Gif(frames: 3))).Frames);
        MediaValidator.Validate(GlowMediaKind.WebP, new MemoryStream(GlowTestKit.WebP()));
        MediaValidator.Validate(GlowMediaKind.Mp4, new MemoryStream(GlowTestKit.Mp4()));
        MediaValidator.Validate(GlowMediaKind.WebM, new MemoryStream(GlowTestKit.WebM()));
    }

    // ------------------------------------------------------------------ fonts

    [Test]
    static void DamagedFontsAreRefused()
    {
        MediaRefused("font svg table", GlowMediaKind.Font, GlowTestKit.Font(forbiddenTable: "SVG "));
        MediaRefused("font bitmap table", GlowMediaKind.Font, GlowTestKit.Font(forbiddenTable: "EBDT"));
        MediaRefused("font unknown table", GlowMediaKind.Font, GlowTestKit.Font(forbiddenTable: "evil"));
        MediaRefused("font trailer", GlowMediaKind.Font, GlowTestKit.Font(trailer: new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
        MediaRefused("font bad checksum", GlowMediaKind.Font, GlowTestKit.Font(badChecksum: true));
        MediaRefused("font misaligned", GlowMediaKind.Font, GlowTestKit.Font(misalignBy: 2));
        MediaRefused("font overlapping", GlowMediaKind.Font, GlowTestKit.Font(overlap: true));
        MediaRefused("font hidden gap", GlowMediaKind.Font, GlowTestKit.Font(hiddenGap: true));
        MediaRefused("font too short", GlowMediaKind.Font, new byte[20]);
        MediaRefused("font wrong magic", GlowMediaKind.Font, Encoding.ASCII.GetBytes("wOFF" + new string('x', 60)));
    }

    [Test]
    static void AWellFormedFontPasses()
    {
        var info = MediaValidator.Validate(GlowMediaKind.Font, new MemoryStream(GlowTestKit.Font()));
        Assert.Equal(GlowMediaKind.Font, info.Kind);
    }

    // --------------------------------------------------------------- manifests

    static void ManifestRefused(string label, byte[] bytes)
    {
        try { ManifestGuard.Check(bytes); }
        catch (GlowSecurityException) { return; }
        throw new AssertionException($"{label}: the manifest was accepted.");
    }

    [Test]
    static void HostileManifestsAreRefused()
    {
        ManifestRefused("empty", Array.Empty<byte>());
        ManifestRefused("not json", Encoding.UTF8.GetBytes("{not json"));
        ManifestRefused("invalid utf8", new byte[] { (byte)'{', 0xC3, 0x28, (byte)'}' });
        ManifestRefused("duplicate key", Encoding.UTF8.GetBytes("{\"a\":1,\"a\":2}"));
        ManifestRefused("duplicate key nested", Encoding.UTF8.GetBytes("{\"x\":{\"a\":1,\"b\":2,\"a\":3}}"));
        ManifestRefused("too deep", Encoding.UTF8.GetBytes(new string('[', 200) + new string(']', 200)));
        ManifestRefused("huge string", Encoding.UTF8.GetBytes("{\"a\":\"" + new string('x', 10_000) + "\"}"));
        ManifestRefused("override char", Encoding.UTF8.GetBytes("{\"name\":\"photo\u202Egnp.exe\"}"));
        ManifestRefused("zero width", Encoding.UTF8.GetBytes("{\"name\":\"a\u200Bb\"}"));
        ManifestRefused("control char", Encoding.UTF8.GetBytes("{\"name\":\"a\\u0007b\"}"));
        ManifestRefused("lone surrogate", Encoding.UTF8.GetBytes("{\"name\":\"a\\ud800b\"}"));
        ManifestRefused("odd key", Encoding.UTF8.GetBytes("{\"a b\":1}"));
        ManifestRefused("path key", Encoding.UTF8.GetBytes("{\"..\\\\x\":1}"));
        ManifestRefused("overflow number", Encoding.UTF8.GetBytes("{\"a\":1e999}"));
        ManifestRefused("comment", Encoding.UTF8.GetBytes("{/*x*/\"a\":1}"));
        ManifestRefused("trailing comma", Encoding.UTF8.GetBytes("{\"a\":1,}"));
        ManifestRefused("long array", Encoding.UTF8.GetBytes("{\"a\":[" + string.Join(",", Enumerable.Repeat("1", 3000)) + "]}"));
        ManifestRefused("too large", Encoding.UTF8.GetBytes("{\"a\":\"" + new string('x', 100) + "\"}" + new string(' ', 1_100_000)));
        ManifestRefused("nul", Encoding.UTF8.GetBytes("{\"a\":\"x\\u0000y\"}"));
    }

    [Test]
    static void OrdinaryManifestsAreAccepted()
    {
        ManifestGuard.Check(Encoding.UTF8.GetBytes(GlowTestKit.ManifestText));
        ManifestGuard.Check(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("{\"name\":\"Canción de mañana ♪ 日本語\"}")).ToArray());
        var layers = "{\"layers\":[" + string.Join(",", Enumerable.Range(0, 400).Select(i => $"{{\"id\":{i},\"x\":0.5,\"y\":0.5,\"name\":\"L{i}\"}}")) + "]}";
        ManifestGuard.Check(Encoding.UTF8.GetBytes(layers));
    }

    // ------------------------------------------------------------------ text

    [Test]
    static void TextCleaningRemovesSpoofingCharacters()
    {
        Assert.Equal("photoexe", TextSafety.Clean("photo\u202E\u200Bexe", 50));
        Assert.Equal("abc", TextSafety.Clean("a\u0007b\0c", 50));
        Assert.Equal("ab", TextSafety.Clean("abcdef", 2));
        Assert.Equal("a\nb", TextSafety.Clean("a\nb", 50, allowNewline: true));
        Assert.Equal("ab", TextSafety.Clean("a\nb", 50));
        Assert.Equal("a😀b", TextSafety.Clean("a😀b", 50));
        Assert.Equal("ab", TextSafety.Clean("a\ud800b", 50));
        Assert.False(TextSafety.IsSafe("x\u202Ey"));
        Assert.True(TextSafety.IsSafe("Canción ♪"));
    }

    // --------------------------------------------------------------- scanners

    sealed class FakeScanner(ScanOutcome outcome, string detail = "") : IContentScanner
    {
        public int Calls;
        public ScanVerdict Scan(string path, string displayName)
        {
            Calls++;
            return new ScanVerdict(outcome, detail);
        }
    }

    [Test]
    static void AnAntivirusVerdictOfBlockedRefusesTheWholePackage()
    {
        var work = GlowTestKit.Work("av");
        try
        {
            var scanner = new FakeScanner(ScanOutcome.Blocked, "Trojan:Fake/Test");
            var outcome = GlowTestKit.TryExtract(GlowTestKit.BuildZip(GlowTestKit.ValidSpec()), work, scanner);
            Assert.Equal(GlowThreat.Scan, outcome);
            Assert.Equal(0, GlowTestKit.LeftoverStaging(work));
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Test]
    static void ACleanVerdictOnEveryFileIsReported()
    {
        var work = GlowTestKit.Work("avclean");
        try
        {
            var path = GlowTestKit.WriteFile(work, "ok.glow", GlowTestKit.BuildZip(GlowTestKit.ValidSpec()));
            var scanner = new FakeScanner(ScanOutcome.Clean);
            using var result = GlowArchiveReader.Extract(path, Path.Combine(work, "staging"), scanner);
            Assert.True(result.AntivirusChecked);
            Assert.Equal(8, scanner.Calls);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Test]
    static void AnUnavailableAntivirusIsReportedHonestly()
    {
        var work = GlowTestKit.Work("avnone");
        try
        {
            var path = GlowTestKit.WriteFile(work, "ok.glow", GlowTestKit.BuildZip(GlowTestKit.ValidSpec()));
            using var result = GlowArchiveReader.Extract(path, Path.Combine(work, "staging"),
                new FakeScanner(ScanOutcome.Unavailable, "Defender is off."));
            Assert.False(result.AntivirusChecked);
            Assert.True(result.AntivirusNote.Contains("Defender"));
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    // ------------------------------------------------------------------ fuzzing

    [Test]
    static void MutatedPackagesNeverCrashOrEscape()
    {
        var work = GlowTestKit.Work("fuzz");
        try
        {
            var good = GlowTestKit.BuildZip(GlowTestKit.ValidSpec());
            var random = new Random(20260610);
            var watch = Stopwatch.StartNew();
            var accepted = 0;
            var refused = 0;
            for (var i = 0; i < 1500; i++)
            {
                var bytes = (byte[])good.Clone();
                var kind = random.Next(6);
                switch (kind)
                {
                    case 0: // flip a few bytes
                        for (var k = 0; k < 1 + random.Next(6); k++) bytes[random.Next(bytes.Length)] ^= (byte)(1 << random.Next(8));
                        break;
                    case 1: // overwrite a run
                        var at = random.Next(bytes.Length - 16);
                        for (var k = 0; k < 1 + random.Next(16); k++) bytes[at + k] = (byte)random.Next(256);
                        break;
                    case 2: // truncate
                        bytes = bytes[..random.Next(bytes.Length)];
                        break;
                    case 3: // insert garbage
                        var pos = random.Next(bytes.Length);
                        var junk = new byte[1 + random.Next(40)];
                        random.NextBytes(junk);
                        bytes = bytes[..pos].Concat(junk).Concat(bytes[pos..]).ToArray();
                        break;
                    case 4: // delete a slice
                        var from = random.Next(bytes.Length - 8);
                        bytes = bytes[..from].Concat(bytes[(from + 1 + random.Next(8))..]).ToArray();
                        break;
                    default: // aim at the header area of the first entries
                        bytes[random.Next(Math.Min(bytes.Length, 400))] = (byte)random.Next(256);
                        break;
                }
                var outcome = GlowTestKit.TryExtract(bytes, work);
                if (outcome is null) accepted++; else refused++;
                if (GlowTestKit.LeftoverStaging(work) != 0)
                    throw new AssertionException($"Mutation {i} (kind {kind}) left a staging folder behind.");
            }
            if (watch.Elapsed > TimeSpan.FromSeconds(120))
                throw new AssertionException($"Fuzzing was too slow: {watch.Elapsed}.");
            Assert.True(refused > 800);
            Assert.True(accepted + refused == 1500);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Test]
    static void MutatedMediaOnlyEverRaisesTheSecurityException()
    {
        var random = new Random(77);
        var samples = new (GlowMediaKind Kind, byte[] Data)[]
        {
            (GlowMediaKind.Png, GlowTestKit.Png()), (GlowMediaKind.Jpeg, GlowTestKit.Jpeg()),
            (GlowMediaKind.Gif, GlowTestKit.Gif(frames: 2)), (GlowMediaKind.WebP, GlowTestKit.WebP()),
            (GlowMediaKind.Mp4, GlowTestKit.Mp4()), (GlowMediaKind.WebM, GlowTestKit.WebM()),
            (GlowMediaKind.Font, GlowTestKit.Font()),
        };
        var watch = Stopwatch.StartNew();
        foreach (var (kind, data) in samples)
        {
            for (var i = 0; i < 3000; i++)
            {
                var bytes = (byte[])data.Clone();
                for (var k = 0; k < 1 + random.Next(4); k++) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                if (random.Next(5) == 0) bytes = bytes[..random.Next(1, bytes.Length)];
                try { MediaValidator.Validate(kind, new MemoryStream(bytes)); }
                catch (GlowSecurityException) { }
                catch (Exception ex)
                {
                    throw new AssertionException($"{kind} mutation {i} raised {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        if (watch.Elapsed > TimeSpan.FromSeconds(60)) throw new AssertionException($"Too slow: {watch.Elapsed}.");
    }

    [Test]
    static void MutatedManifestsOnlyEverRaiseTheSecurityException()
    {
        var random = new Random(5);
        var sample = Encoding.UTF8.GetBytes("{\"format\":\"glowline.glow\",\"layers\":[{\"id\":1,\"name\":\"a\",\"x\":0.5},{\"id\":2}],\"ok\":true,\"n\":null}");
        for (var i = 0; i < 5000; i++)
        {
            var bytes = (byte[])sample.Clone();
            for (var k = 0; k < 1 + random.Next(4); k++) bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            try { ManifestGuard.Check(bytes); }
            catch (GlowSecurityException) { }
            catch (Exception ex)
            {
                throw new AssertionException($"Manifest mutation {i} raised {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    [Test]
    static void NothingIsEverWrittenOutsideTheStagingFolder()
    {
        var work = GlowTestKit.Work("outside");
        try
        {
            var before = Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(work)!, "*", SearchOption.TopDirectoryOnly).Count();
            var path = GlowTestKit.WriteFile(work, "ok.glow", GlowTestKit.BuildZip(GlowTestKit.ValidSpec()));
            using (var result = GlowArchiveReader.Extract(path, Path.Combine(work, "staging")))
            {
                foreach (var media in result.Media)
                    Assert.True(Path.GetFullPath(media.Path).StartsWith(Path.GetFullPath(result.StagingDirectory), StringComparison.OrdinalIgnoreCase));
            }
            var after = Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(work)!, "*", SearchOption.TopDirectoryOnly).Count();
            Assert.Equal(before, after);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
}
