using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Glowline.Security;

public enum GlowEntryRole { Manifest, Preview, Background, Image, Video, Font, Model }

public sealed record ExtractedEntry(
    string Name,
    GlowEntryRole Role,
    GlowMediaKind Kind,
    string Path,
    long Size,
    string Sha256,
    MediaInfo Info);

/// <summary>What a package held, after every check. Dispose it to delete the staging folder.</summary>
public sealed class GlowExtraction : IDisposable
{
    public required string StagingDirectory { get; init; }
    public required string ManifestJson { get; init; }
    public byte[]? Preview { get; init; }
    public required IReadOnlyList<ExtractedEntry> Media { get; init; }

    /// <summary>True when an antivirus engine looked at every file and found nothing.</summary>
    public bool AntivirusChecked { get; init; }

    public string AntivirusNote { get; init; } = "";

    public void Dispose()
    {
        try { Directory.Delete(StagingDirectory, recursive: true); }
        catch { /* the folder may already be gone */ }
    }
}

/// <summary>
/// Opens a .glow package without trusting anything in it. The zip structure is
/// checked byte for byte (<see cref="ZipGuard"/>), then every entry is
/// decompressed with a hard cap and a checksum into a private staging folder,
/// walked as the format it claims to be, searched for hidden programs and
/// scripts, and offered to the antivirus. Nothing reaches the app's own folders
/// until all of it passes; any failure deletes the staging folder.
/// </summary>
public static class GlowArchiveReader
{
    static readonly Regex NameRule = new(
        @"^(?:(?<manifest>manifest\.json)|(?<preview>preview\.png)|(?<bg>background\.(?<bgext>png|jpg|jpeg|gif|webp|mp4|m4v|webm))|(?<img>img-\d{1,3}\.(?<imgext>png|jpg|jpeg|gif|webp))|(?<vid>vid-\d{1,3}\.(?<vidext>mp4|m4v|webm))|(?<font>font(?:-\d{1,2})?\.(?<fontext>ttf|otf))|(?<model>model-\d{1,2}\.glb))$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));

    public static GlowExtraction Extract(string path, string stagingBase, IContentScanner? scanner = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingBase);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The design package does not exist.", fullPath);

        Directory.CreateDirectory(stagingBase);
        var staging = Path.Combine(Path.GetFullPath(stagingBase), "glow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            return ExtractInto(fullPath, staging, scanner, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { Directory.Delete(staging, recursive: true); } catch { /* best effort */ }
            throw new GlowSecurityException(GlowThreat.Scan,
                "A file could not be read while it was being checked. An antivirus may have quarantined it.", ex);
        }
        catch
        {
            try { Directory.Delete(staging, recursive: true); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>What a library listing needs: the manifest and the preview, validated, without unpacking any media.</summary>
    public sealed record PackagePeek(string ManifestJson, byte[]? Preview, IReadOnlyList<string> EntryNames);

    public static PackagePeek Peek(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The design package does not exist.", fullPath);
        using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000);
        var entries = ZipGuard.Read(file);
        foreach (var e in entries)
        {
            var (role, kind) = Classify(e.Name);
            if (e.Size > CapFor(role, kind))
                throw new GlowSecurityException(GlowThreat.Size, $"'{e.Name}' is larger than allowed.");
        }
        if (entries[0].Name != "manifest.json" || entries[0].LocalOffset != 0)
            throw new GlowSecurityException(GlowThreat.Archive, "The first entry must be 'manifest.json'.");

        ZipArchive zip;
        try { zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true); }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new GlowSecurityException(GlowThreat.Archive, "The file is not a valid .glow package.", ex);
        }
        using (zip)
        {
            var manifest = ReadSmall(zip, entries.First(e => e.Name == "manifest.json"));
            var manifestJson = ManifestGuard.Check(manifest);
            byte[]? preview = null;
            var previewInfo = entries.FirstOrDefault(e => e.Name == "preview.png");
            if (previewInfo is not null)
            {
                preview = ReadSmall(zip, previewInfo);
                MediaValidator.Validate(GlowMediaKind.Png, new MemoryStream(preview));
                if (ContentSignatures.Find(new MemoryStream(preview)) is { } hit)
                    throw new GlowSecurityException(GlowThreat.Content, $"The preview hides {hit}.");
            }
            return new PackagePeek(manifestJson, preview, entries.Select(e => e.Name).ToList());
        }
    }

    static byte[] ReadSmall(ZipArchive zip, ZipEntryInfo info)
    {
        var entry = zip.GetEntry(info.Name)
            ?? throw new GlowSecurityException(GlowThreat.Archive, $"'{info.Name}' is missing from the package.");
        var ms = new MemoryStream();
        long total = 0;
        uint crc = 0;
        try
        {
            using var input = entry.Open();
            var buffer = new byte[0x10000];
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += n;
                if (total > info.Size)
                    throw new GlowSecurityException(GlowThreat.Compression, $"'{info.Name}' expands past its declared size.");
                crc = Crc32.Update(crc, buffer.AsSpan(0, n));
                ms.Write(buffer, 0, n);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            throw new GlowSecurityException(GlowThreat.Compression, $"'{info.Name}' could not be unpacked.", ex);
        }
        if (total != info.Size || crc != info.Crc)
            throw new GlowSecurityException(GlowThreat.Compression, $"'{info.Name}' is damaged.");
        return ms.ToArray();
    }

    static GlowExtraction ExtractInto(string fullPath, string staging, IContentScanner? scanner, CancellationToken ct)
    {
        using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000);
        var entries = ZipGuard.Read(file);

        // Names decide the role; nothing else is allowed in.
        var roles = new Dictionary<string, (GlowEntryRole Role, GlowMediaKind Kind)>(StringComparer.Ordinal);
        int images = 0, videos = 0, fonts = 0, models = 0;
        long declaredTotal = 0;
        foreach (var e in entries)
        {
            var (role, kind) = Classify(e.Name);
            roles[e.Name] = (role, kind);
            switch (role)
            {
                case GlowEntryRole.Image or GlowEntryRole.Preview: images++; break;
                case GlowEntryRole.Video: videos++; break;
                case GlowEntryRole.Font: fonts++; break;
                case GlowEntryRole.Model: models++; break;
                case GlowEntryRole.Background:
                    if (kind is GlowMediaKind.Mp4 or GlowMediaKind.WebM) videos++; else images++;
                    break;
            }
            declaredTotal += e.Size;
            var cap = CapFor(role, kind);
            if (e.Size > cap)
                throw new GlowSecurityException(GlowThreat.Size,
                    $"'{e.Name}' is {e.Size / (1024 * 1024)} MB; the limit for this kind is {cap / (1024 * 1024)} MB.");
        }
        if (images > GlowLimits.MaxImages + 1 || videos > GlowLimits.MaxVideos || fonts > GlowLimits.MaxFonts || models > GlowLimits.MaxModels)
            throw new GlowSecurityException(GlowThreat.Size, "The package carries more media than a design may use.");
        if (declaredTotal > GlowLimits.MaxTotalBytes)
            throw new GlowSecurityException(GlowThreat.Size,
                $"The uncompressed content exceeds the {GlowLimits.MaxTotalBytes / (1024 * 1024)} MB limit.");
        if (entries[0].Name != "manifest.json" || entries[0].LocalOffset != 0)
            throw new GlowSecurityException(GlowThreat.Archive, "The first entry must be 'manifest.json'.");
        if (!entries.Any(e => roles[e.Name].Role == GlowEntryRole.Manifest))
            throw new GlowSecurityException(GlowThreat.Archive, "The package has no manifest.");

        ZipArchive zip;
        try { zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true); }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new GlowSecurityException(GlowThreat.Archive, "The file is not a valid .glow package.", ex);
        }

        using (zip)
        {
            if (zip.Entries.Count != entries.Count)
                throw new GlowSecurityException(GlowThreat.Archive, "The package directory is inconsistent.");

            string manifestJson = "";
            byte[]? preview = null;
            var media = new List<ExtractedEntry>();
            var scanNotes = new List<string>();
            var scannedAll = scanner is not null;

            foreach (var info in entries)
            {
                ct.ThrowIfCancellationRequested();
                var (role, kind) = roles[info.Name];
                var staged = Path.Combine(staging, info.Name);
                var sha = ExtractEntry(zip, info, staged);

                if (role == GlowEntryRole.Manifest)
                {
                    var bytes = File.ReadAllBytes(staged);
                    manifestJson = ManifestGuard.Check(bytes);
                }
                else
                {
                    MediaInfo mediaInfo;
                    using (var stream = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000))
                    {
                        mediaInfo = MediaValidator.Validate(kind, stream);
                        var hit = ContentSignatures.Find(stream);
                        if (hit is not null)
                            throw new GlowSecurityException(GlowThreat.Content,
                                $"'{info.Name}' hides {hit}. The package was refused.");
                    }
                    if (role == GlowEntryRole.Preview) preview = File.ReadAllBytes(staged);
                    media.Add(new ExtractedEntry(info.Name, role, kind, staged, info.Size, sha, mediaInfo));
                }

                if (scanner is not null)
                {
                    var verdict = scanner.Scan(staged, info.Name);
                    if (verdict.Outcome == ScanOutcome.Blocked)
                        throw new GlowSecurityException(GlowThreat.Scan,
                            $"The antivirus flagged '{info.Name}': {verdict.Detail}");
                    if (verdict.Outcome == ScanOutcome.Unavailable)
                    {
                        scannedAll = false;
                        if (verdict.Detail.Length > 0 && !scanNotes.Contains(verdict.Detail)) scanNotes.Add(verdict.Detail);
                    }
                }
            }

            var note = scanner is null ? "No antivirus engine was available." : string.Join(" ", scanNotes);
            return new GlowExtraction
            {
                StagingDirectory = staging,
                ManifestJson = manifestJson,
                Preview = preview,
                Media = media,
                AntivirusChecked = scannedAll,
                AntivirusNote = note,
            };
        }
    }

    static (GlowEntryRole Role, GlowMediaKind Kind) Classify(string name)
    {
        Match m;
        try { m = NameRule.Match(name); }
        catch (RegexMatchTimeoutException)
        {
            throw new GlowSecurityException(GlowThreat.EntryName, $"Unknown entry in the package: '{name}'.");
        }
        if (!m.Success)
            throw new GlowSecurityException(GlowThreat.EntryName,
                $"Unknown entry in the package: '{TextSafety.Clean(name, 40)}'.");
        if (m.Groups["manifest"].Success) return (GlowEntryRole.Manifest, GlowMediaKind.Png);
        if (m.Groups["preview"].Success) return (GlowEntryRole.Preview, GlowMediaKind.Png);
        if (m.Groups["bg"].Success) return (GlowEntryRole.Background, KindOf(m.Groups["bgext"].Value));
        if (m.Groups["img"].Success) return (GlowEntryRole.Image, KindOf(m.Groups["imgext"].Value));
        if (m.Groups["vid"].Success) return (GlowEntryRole.Video, KindOf(m.Groups["vidext"].Value));
        if (m.Groups["model"].Success) return (GlowEntryRole.Model, GlowMediaKind.Model);
        return (GlowEntryRole.Font, GlowMediaKind.Font);
    }

    static GlowMediaKind KindOf(string ext) =>
        MediaValidator.KindForExtension("." + ext) ?? throw new GlowSecurityException(GlowThreat.EntryName, "Unsupported media type.");

    static long CapFor(GlowEntryRole role, GlowMediaKind kind) => role switch
    {
        GlowEntryRole.Manifest => GlowLimits.MaxManifestBytes,
        GlowEntryRole.Preview => GlowLimits.MaxPreviewBytes,
        GlowEntryRole.Font => GlowLimits.MaxFontBytes,
        GlowEntryRole.Model => GlowLimits.MaxModelBytes,
        _ => kind is GlowMediaKind.Mp4 or GlowMediaKind.WebM ? GlowLimits.MaxVideoBytes : GlowLimits.MaxImageBytes,
    };

    // Decompresses into a file with a hard cap, a size match and the stored checksum.
    static string ExtractEntry(ZipArchive zip, ZipEntryInfo info, string target)
    {
        var entry = zip.GetEntry(info.Name)
            ?? throw new GlowSecurityException(GlowThreat.Archive, $"'{info.Name}' is missing from the package.");
        uint crc = 0;
        long total = 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0x10000);
            var buffer = new byte[0x10000];
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += n;
                if (total > info.Size)
                    throw new GlowSecurityException(GlowThreat.Compression,
                        $"'{info.Name}' expands past the size it declared (decompression bomb).");
                crc = Crc32.Update(crc, buffer.AsSpan(0, n));
                sha.AppendData(buffer, 0, n);
                output.Write(buffer, 0, n);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            throw new GlowSecurityException(GlowThreat.Compression, $"'{info.Name}' could not be unpacked.", ex);
        }
        if (total != info.Size)
            throw new GlowSecurityException(GlowThreat.Compression, $"'{info.Name}' is shorter than it declared.");
        if (crc != info.Crc)
            throw new GlowSecurityException(GlowThreat.Compression, $"'{info.Name}' fails its checksum.");
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }
}
