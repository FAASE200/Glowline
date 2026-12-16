namespace Glowline.Security;

/// <summary>What kind of problem a rejected .glow package had.</summary>
public enum GlowThreat
{
    Archive,
    EntryName,
    Size,
    Compression,
    Content,
    Manifest,
    Text,
    Font,
    Scan,
    Budget,
}

/// <summary>
/// Thrown when a .glow package (or something inside it) is refused. The app's
/// importer re-throws it as an <see cref="InvalidDataException"/> so existing
/// callers keep working.
/// </summary>
public sealed class GlowSecurityException : Exception
{
    public GlowThreat Threat { get; }

    public GlowSecurityException(GlowThreat threat, string message, Exception? inner = null)
        : base(message, inner)
    {
        Threat = threat;
    }
}

/// <summary>Every cap the importer enforces, in one place.</summary>
public static class GlowLimits
{
    public const long MaxFileBytes = 320L * 1024 * 1024;
    public const long MaxTotalBytes = 300L * 1024 * 1024;
    public const int MaxEntries = 64;
    public const long MaxManifestBytes = 1024 * 1024;
    public const long MaxPreviewBytes = 8L * 1024 * 1024;
    public const long MaxImageBytes = 40L * 1024 * 1024;
    public const long MaxVideoBytes = 150L * 1024 * 1024;
    public const long MaxFontBytes = 20L * 1024 * 1024;
    public const int MaxImages = 48;
    public const int MaxVideos = 2;
    public const int MaxFonts = 4;
    /// <summary>3D models of designs made with a test version of the Director: allowed in the package, never used.</summary>
    public const int MaxModels = 6;
    public const long MaxModelBytes = 32L * 1024 * 1024;
    public const int MaxPixelSide = 16384;
    public const long MaxPixels = 64L * 1000 * 1000;
    public const int MaxGifFrames = 500;
    public const int MaxCentralDirectoryBytes = 64 * 1024;
    public const int MaxEntryNameLength = 96;
    public const int MaxExtraFieldBytes = 32;
    public const int MaxArchiveCommentBytes = 64;
    public const long RatioCheckFloorBytes = 2L * 1024 * 1024;
    public const int MaxRatio = 50;
    public const long MaxAncillaryBytes = 256L * 1024;
}

/// <summary>CRC-32 (the zip and PNG polynomial), computed by hand so Core needs no extra package.</summary>
public static class Crc32
{
    static readonly uint[] Table = BuildTable();

    static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        var c = ~crc;
        foreach (var b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => Update(0, data);
}

/// <summary>Result of asking an antivirus engine about a staged file.</summary>
public enum ScanOutcome { Clean, Blocked, Unavailable }

public readonly record struct ScanVerdict(ScanOutcome Outcome, string Detail = "")
{
    public static ScanVerdict Clean => new(ScanOutcome.Clean);
    public static ScanVerdict Unavailable(string why = "") => new(ScanOutcome.Unavailable, why);
    public static ScanVerdict Blocked(string why) => new(ScanOutcome.Blocked, why);
}

/// <summary>An antivirus hook (Windows Defender through AMSI in the app, a stub in tests).</summary>
public interface IContentScanner
{
    ScanVerdict Scan(string path, string displayName);
}
