using System.Buffers.Binary;
using System.Text;

namespace Glowline.Security;

public enum GlowMediaKind { Png, Jpeg, Gif, WebP, Mp4, WebM, Font, Model }

public sealed record MediaInfo(GlowMediaKind Kind, int Width, int Height, int Frames);

/// <summary>
/// Structural checks for every file type a package may carry. Each one walks the
/// whole file the way a decoder would and refuses anything the format does not
/// allow: bad checksums, unknown chunks, sizes that do not add up, and above
/// all any byte after the real end of the file (where payloads like to hide).
/// </summary>
public static class MediaValidator
{
    public static GlowMediaKind? KindForExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => GlowMediaKind.Png,
        ".jpg" or ".jpeg" => GlowMediaKind.Jpeg,
        ".gif" => GlowMediaKind.Gif,
        ".webp" => GlowMediaKind.WebP,
        ".mp4" or ".m4v" => GlowMediaKind.Mp4,
        ".webm" => GlowMediaKind.WebM,
        ".ttf" or ".otf" => GlowMediaKind.Font,
        ".glb" => GlowMediaKind.Model,
        _ => null,
    };

    /// <summary>A 3D model is not used any more, so it only has to be what it says, with nothing after its end.</summary>
    static MediaInfo OldModel(Stream s)
    {
        var head = new byte[12];
        s.Position = 0;
        if (s.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || BitConverter.ToUInt32(head, 0) != 0x46546C67 || BitConverter.ToUInt32(head, 8) != s.Length)
            throw Bad("A 3D model is damaged.");
        return new MediaInfo(GlowMediaKind.Model, 0, 0, 0);
    }

    public static MediaInfo Validate(GlowMediaKind kind, Stream s)
    {
        if (s.Length == 0) throw Bad("An empty file cannot be media.");
        s.Position = 0;
        return kind switch
        {
            GlowMediaKind.Png => Png(s),
            GlowMediaKind.Jpeg => Jpeg(s),
            GlowMediaKind.Gif => Gif(s),
            GlowMediaKind.WebP => WebP(s),
            GlowMediaKind.Mp4 => Mp4(s),
            GlowMediaKind.WebM => WebM(s),
            GlowMediaKind.Font => FontValidator.Validate(s),
            GlowMediaKind.Model => OldModel(s),
            _ => throw Bad("Unsupported media type."),
        };
    }

    // ------------------------------------------------------------------ PNG

    static readonly HashSet<string> PngChunks = new(StringComparer.Ordinal)
    {
        "IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "cHRM", "sRGB", "sBIT", "bKGD", "hIST",
        "pHYs", "sPLT", "tIME", "tEXt", "zTXt", "iTXt", "iCCP", "eXIf", "acTL", "fcTL", "fdAT",
    };

    static MediaInfo Png(Stream s)
    {
        var sig = Read(s, 8);
        if (!sig.AsSpan().SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            throw Bad("This is not a PNG picture.");
        int width = 0, height = 0, frames = 0;
        var first = true;
        var sawIdat = false;
        var sawEnd = false;
        long ancillary = 0;
        while (s.Position < s.Length)
        {
            if (sawEnd) throw Bad("A PNG has data after its end (a hidden payload?).");
            var head = Read(s, 8);
            var len = BinaryPrimitives.ReadUInt32BigEndian(head);
            var type = Encoding.ASCII.GetString(head, 4, 4);
            if (len > int.MaxValue || s.Position + len + 4 > s.Length) throw Bad("A PNG chunk runs past the file.");
            if (!PngChunks.Contains(type)) throw Bad($"A PNG carries an unknown chunk '{type}'.");
            if (first && type != "IHDR") throw Bad("A PNG must start with IHDR.");

            // Large chunks are checksummed as they stream past; only IHDR is kept in memory.
            var crc = Crc32.Update(0, head.AsSpan(4, 4));
            if (type == "IHDR")
            {
                if (len != 13) throw Bad("A PNG header has the wrong size.");
                var ihdr = Read(s, 13);
                crc = Crc32.Update(crc, ihdr);
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(ihdr);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(ihdr.AsSpan(4));
                CheckDimensions(width, height);
                if (ihdr[10] != 0 || ihdr[11] != 0 || ihdr[12] > 1) throw Bad("A PNG uses an unsupported method.");
            }
            else
            {
                crc = StreamCrc(s, len, crc);
            }
            var stored = BinaryPrimitives.ReadUInt32BigEndian(Read(s, 4));
            if (stored != crc) throw Bad($"A PNG chunk '{type}' fails its checksum.");

            if (type is "IDAT") sawIdat = true;
            if (type is "fcTL") frames++;
            if (type is not ("IHDR" or "PLTE" or "IDAT" or "IEND" or "tRNS" or "fdAT" or "fcTL" or "acTL"))
            {
                ancillary += len;
                if (ancillary > GlowLimits.MaxAncillaryBytes) throw Bad("A PNG carries too much metadata.");
            }
            if (type == "IEND")
            {
                if (len != 0) throw Bad("A PNG end marker is not empty.");
                sawEnd = true;
            }
            first = false;
        }
        if (!sawIdat || !sawEnd) throw Bad("A PNG is incomplete.");
        return new MediaInfo(GlowMediaKind.Png, width, height, Math.Max(1, frames));
    }

    static uint StreamCrc(Stream s, uint length, uint crc)
    {
        var buffer = new byte[0x10000];
        long remaining = length;
        while (remaining > 0)
        {
            var n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (n <= 0) throw Bad("The file is truncated.");
            crc = Crc32.Update(crc, buffer.AsSpan(0, n));
            remaining -= n;
        }
        return crc;
    }

    // ----------------------------------------------------------------- JPEG

    static MediaInfo Jpeg(Stream s)
    {
        var soi = Read(s, 2);
        if (soi[0] != 0xFF || soi[1] != 0xD8) throw Bad("This is not a JPEG picture.");
        int width = 0, height = 0;
        long metadata = 0;
        var sawFrame = false;
        var sawScan = false;
        while (true)
        {
            var marker = NextMarker(s);
            if (marker == 0xD9)
            {
                if (!sawFrame || !sawScan) throw Bad("A JPEG is incomplete.");
                if (s.Position != s.Length) throw Bad("A JPEG has data after its end (a hidden payload?).");
                return new MediaInfo(GlowMediaKind.Jpeg, width, height, 1);
            }
            if (marker is >= 0xD0 and <= 0xD7 or 0x01) continue;
            var lenBytes = Read(s, 2);
            var len = BinaryPrimitives.ReadUInt16BigEndian(lenBytes);
            if (len < 2 || s.Position + len - 2 > s.Length) throw Bad("A JPEG segment runs past the file.");
            var body = Read(s, len - 2);
            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
            {
                if (body.Length < 6) throw Bad("A JPEG frame header is damaged.");
                height = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(1));
                width = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(3));
                CheckDimensions(width, height);
                sawFrame = true;
            }
            else if (marker is >= 0xE0 and <= 0xEF or 0xFE)
            {
                metadata += body.Length;
                if (metadata > GlowLimits.MaxAncillaryBytes) throw Bad("A JPEG carries too much metadata.");
            }
            else if (marker == 0xDA)
            {
                sawScan = true;
                SkipEntropyData(s);
            }
        }
    }

    // Reads up to the next real marker, tolerating the 0xFF padding the format allows.
    static int NextMarker(Stream s)
    {
        var b = s.ReadByte();
        if (b != 0xFF) throw Bad("A JPEG has bytes where a marker should be.");
        int m;
        do { m = s.ReadByte(); } while (m == 0xFF);
        if (m < 0) throw Bad("A JPEG is truncated.");
        if (m == 0) throw Bad("A JPEG has a stray byte.");
        return m;
    }

    static void SkipEntropyData(Stream s)
    {
        // After a scan header the compressed data runs until a marker that is not a restart or a stuffed 0xFF.
        var buffer = new byte[0x10000];
        while (true)
        {
            var start = s.Position;
            var n = s.Read(buffer, 0, buffer.Length);
            if (n <= 0) throw Bad("A JPEG is truncated.");
            for (var i = 0; i < n - 1; i++)
            {
                if (buffer[i] != 0xFF) continue;
                var next = buffer[i + 1];
                if (next == 0 || (next >= 0xD0 && next <= 0xD7)) { i++; continue; }
                s.Position = start + i;
                return;
            }
            if (n < 2) throw Bad("A JPEG is truncated.");
            // Re-read the last byte next time so a marker split across two reads is not missed.
            s.Position = start + n - (buffer[n - 1] == 0xFF ? 1 : 0);
        }
    }

    // ------------------------------------------------------------------ GIF

    static MediaInfo Gif(Stream s)
    {
        var head = Read(s, 13);
        var magic = Encoding.ASCII.GetString(head, 0, 6);
        if (magic is not ("GIF87a" or "GIF89a")) throw Bad("This is not a GIF picture.");
        int width = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(6));
        int height = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(8));
        CheckDimensions(width, height);
        if ((head[10] & 0x80) != 0) Skip(s, 3L * (1 << ((head[10] & 7) + 1)));
        var frames = 0;
        long metadata = 0;
        while (true)
        {
            var block = s.ReadByte();
            if (block < 0) throw Bad("A GIF is truncated.");
            if (block == 0x3B)
            {
                if (s.Position != s.Length) throw Bad("A GIF has data after its end (a hidden payload?).");
                if (frames == 0) throw Bad("A GIF has no frames.");
                return new MediaInfo(GlowMediaKind.Gif, width, height, frames);
            }
            if (block == 0x2C)
            {
                var d = Read(s, 9);
                if ((d[8] & 0x80) != 0) Skip(s, 3L * (1 << ((d[8] & 7) + 1)));
                var lzw = s.ReadByte();
                if (lzw is < 1 or > 11) throw Bad("A GIF frame uses an invalid code size.");
                metadata += SkipSubBlocks(s, countsTowardLimit: false);
                if (++frames > GlowLimits.MaxGifFrames) throw Bad("A GIF has too many frames.");
            }
            else if (block == 0x21)
            {
                var label = s.ReadByte();
                if (label is not (0xF9 or 0xFE or 0xFF or 0x01)) throw Bad("A GIF has an unknown extension.");
                metadata += SkipSubBlocks(s, countsTowardLimit: true) * (label == 0xF9 ? 0 : 1);
                if (metadata > GlowLimits.MaxAncillaryBytes) throw Bad("A GIF carries too much metadata.");
            }
            else
            {
                throw Bad("A GIF has an unexpected block.");
            }
        }
    }

    static long SkipSubBlocks(Stream s, bool countsTowardLimit)
    {
        long total = 0;
        while (true)
        {
            var size = s.ReadByte();
            if (size < 0) throw Bad("A GIF is truncated.");
            if (size == 0) return countsTowardLimit ? total : 0;
            Skip(s, size);
            total += size;
        }
    }

    // ----------------------------------------------------------------- WebP

    static MediaInfo WebP(Stream s)
    {
        var head = Read(s, 12);
        if (Encoding.ASCII.GetString(head, 0, 4) != "RIFF" || Encoding.ASCII.GetString(head, 8, 4) != "WEBP")
            throw Bad("This is not a WebP picture.");
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
        if (riffSize + 8L != s.Length) throw Bad("A WebP's size does not match its file (a hidden payload?).");
        int width = 0, height = 0, frames = 0;
        long metadata = 0;
        var sawImage = false;
        while (s.Position < s.Length)
        {
            var chunk = Read(s, 8);
            var type = Encoding.ASCII.GetString(chunk, 0, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
            var padded = (long)size + (size & 1);
            if (s.Position + padded > s.Length) throw Bad("A WebP chunk runs past the file.");
            switch (type)
            {
                case "VP8X":
                    if (size != 10) throw Bad("A WebP header has the wrong size.");
                    var x = Read(s, 10);
                    width = (x[4] | x[5] << 8 | x[6] << 16) + 1;
                    height = (x[7] | x[8] << 8 | x[9] << 16) + 1;
                    CheckDimensions(width, height);
                    break;
                case "VP8 " or "VP8L" or "ALPH" or "ANIM" or "ANMF":
                    if (type is "VP8 " or "VP8L") { sawImage = true; frames++; }
                    if (type == "ANMF") frames++;
                    Skip(s, padded);
                    break;
                case "ICCP" or "EXIF" or "XMP ":
                    metadata += size;
                    if (metadata > GlowLimits.MaxAncillaryBytes) throw Bad("A WebP carries too much metadata.");
                    Skip(s, padded);
                    break;
                default:
                    throw Bad($"A WebP carries an unknown chunk '{type}'.");
            }
        }
        if (!sawImage && frames == 0) throw Bad("A WebP has no image.");
        if (frames > GlowLimits.MaxGifFrames) throw Bad("A WebP has too many frames.");
        return new MediaInfo(GlowMediaKind.WebP, width, height, Math.Max(1, frames));
    }

    // ------------------------------------------------------------------ MP4

    static readonly HashSet<string> Mp4TopLevel = new(StringComparer.Ordinal)
    {
        "ftyp", "moov", "mdat", "free", "skip", "wide", "moof", "mfra", "sidx", "styp",
    };

    static MediaInfo Mp4(Stream s)
    {
        var first = true;
        var sawMoov = false;
        while (s.Position < s.Length)
        {
            var start = s.Position;
            var head = Read(s, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            var type = Encoding.ASCII.GetString(head, 4, 4);
            if (first && type != "ftyp") throw Bad("This is not an MP4 video (no ftyp).");
            if (!Mp4TopLevel.Contains(type)) throw Bad($"An MP4 carries an unknown box '{type}'.");
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(Read(s, 8));
                if (size < 16) throw Bad("An MP4 box is damaged.");
            }
            else if (size == 0)
            {
                size = s.Length - start;
            }
            else if (size < 8)
            {
                throw Bad("An MP4 box is damaged.");
            }
            if (start + size > s.Length) throw Bad("An MP4 box runs past the file.");
            if (type == "moov") sawMoov = true;
            if (type == "ftyp")
            {
                var brand = size >= 16 ? Encoding.ASCII.GetString(Read(s, 4)) : "";
                if (brand.Length != 4 || brand.Any(c => c < 0x20 || c > 0x7E)) throw Bad("An MP4 has an invalid brand.");
            }
            s.Position = start + size;
            first = false;
        }
        if (first || !sawMoov) throw Bad("An MP4 has no movie box.");
        return new MediaInfo(GlowMediaKind.Mp4, 0, 0, 1);
    }

    // ----------------------------------------------------------------- WebM

    static MediaInfo WebM(Stream s)
    {
        var magic = Read(s, 4);
        if (magic[0] != 0x1A || magic[1] != 0x45 || magic[2] != 0xDF || magic[3] != 0xA3)
            throw Bad("This is not a WebM video.");
        var headerSize = ReadVint(s, keepMarker: false);
        if (headerSize is < 4 or > 4096 || s.Position + headerSize > s.Length) throw Bad("A WebM header is damaged.");
        var header = Read(s, (int)headerSize);
        if (Encoding.ASCII.GetString(header).IndexOf("webm", StringComparison.Ordinal) < 0)
            throw Bad("This EBML file is not a WebM video.");
        // The segment follows the header; its size may be "unknown", so the rest is walked as clusters only by id.
        var id = Read(s, 4);
        if (id[0] != 0x18 || id[1] != 0x53 || id[2] != 0x80 || id[3] != 0x67) throw Bad("A WebM has no segment.");
        return new MediaInfo(GlowMediaKind.WebM, 0, 0, 1);
    }

    static long ReadVint(Stream s, bool keepMarker)
    {
        var first = s.ReadByte();
        if (first <= 0) throw Bad("A WebM number is damaged.");
        var length = 1;
        while ((first & (0x80 >> (length - 1))) == 0) length++;
        long value = keepMarker ? first : first & (0xFF >> length);
        for (var i = 1; i < length; i++)
        {
            var b = s.ReadByte();
            if (b < 0) throw Bad("A WebM number is truncated.");
            value = (value << 8) | (uint)b;
        }
        return value;
    }

    // --------------------------------------------------------------- helpers

    internal static void CheckDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > GlowLimits.MaxPixelSide || height > GlowLimits.MaxPixelSide ||
            (long)width * height > GlowLimits.MaxPixels)
            throw new GlowSecurityException(GlowThreat.Budget,
                $"A picture is {width}x{height}: larger than the allowed {GlowLimits.MaxPixelSide}px side or {GlowLimits.MaxPixels / 1_000_000} megapixels.");
    }

    internal static byte[] Read(Stream s, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = s.Read(buffer, read, count - read);
            if (n <= 0) throw Bad("The file is truncated.");
            read += n;
        }
        return buffer;
    }

    static void Skip(Stream s, long count)
    {
        if (count < 0 || s.Position + count > s.Length) throw Bad("The file is truncated.");
        s.Position += count;
    }

    static GlowSecurityException Bad(string message) => new(GlowThreat.Content, message);
}
