using System.Buffers.Binary;

namespace Glowline.Security;

public sealed record ZipEntryInfo(
    string Name,
    int Method,
    long CompressedSize,
    long Size,
    uint Crc,
    long LocalOffset,
    long DataOffset);

/// <summary>
/// Reads a zip's directory by hand and refuses anything a normal package never
/// has: bytes before, between or after the entries, zip64, encryption, links,
/// comments and extra fields that could hide data, names that differ between
/// the central directory and the local header, and overlapping entries.
/// A package that passes here has no unaccounted-for byte in it.
/// </summary>
public static class ZipGuard
{
    const uint EocdSig = 0x06054b50;
    const uint Zip64LocatorSig = 0x07064b50;
    const uint CentralSig = 0x02014b50;
    const uint LocalSig = 0x04034b50;
    const uint DescriptorSig = 0x08074b50;

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static List<ZipEntryInfo> Read(Stream s, int maxEntries = GlowLimits.MaxEntries)
    {
        var length = s.Length;
        if (length < 22 + 30) throw Bad("The file is too small to be a .glow package.");
        if (length > GlowLimits.MaxFileBytes)
            throw new GlowSecurityException(GlowThreat.Size,
                $"The file exceeds the {GlowLimits.MaxFileBytes / (1024 * 1024)} MB limit.");

        // The end-of-central-directory record must close the file exactly.
        var tailLength = (int)Math.Min(length, 22 + 65535);
        var tail = ReadExact(s, length - tailLength, tailLength);
        var eocd = -1;
        for (var i = tailLength - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) != EocdSig) continue;
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20));
            if (i + 22 + commentLength == tailLength) { eocd = i; break; }
        }
        if (eocd < 0) throw Bad("The package has no valid end record, or has data after it.");

        var eocdPosition = length - tailLength + eocd;
        var disk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocd + 4));
        var cdDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocd + 6));
        var entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocd + 8));
        var entriesTotal = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocd + 10));
        var cdSize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd + 12));
        var cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd + 16));
        var archiveComment = tail.AsSpan(eocd + 22, tailLength - eocd - 22);

        if (disk != 0 || cdDisk != 0 || entriesOnDisk != entriesTotal)
            throw Bad("Multi-part packages are not allowed.");
        if (entriesTotal == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF)
            throw Bad("Zip64 packages are not allowed.");
        if (eocd >= 20 && BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocd - 20)) == Zip64LocatorSig)
            throw Bad("Zip64 packages are not allowed.");
        if (entriesTotal == 0 || entriesTotal > maxEntries)
            throw Bad($"The package must have between 1 and {maxEntries} entries (it has {entriesTotal}).");
        if (archiveComment.Length > GlowLimits.MaxArchiveCommentBytes)
            throw Bad("The package comment is too long.");
        foreach (var b in archiveComment)
            if (b < 0x20 || b > 0x7E) throw Bad("The package comment has unprintable bytes.");
        if (cdSize > GlowLimits.MaxCentralDirectoryBytes)
            throw Bad("The package directory is too large.");
        if (cdOffset + cdSize != eocdPosition)
            throw Bad("There are unaccounted bytes between the directory and the end record.");

        var cd = ReadExact(s, cdOffset, (int)cdSize);
        var entries = new List<(ZipEntryInfo Info, int Flags)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pos = 0;
        for (var n = 0; n < entriesTotal; n++)
        {
            if (pos + 46 > cd.Length || BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos)) != CentralSig)
                throw Bad("The package directory is damaged.");
            var madeBy = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 4));
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 8));
            var method = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 10));
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 16));
            var csize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 20));
            var usize = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 24));
            int nlen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 28));
            int elen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 30));
            int clen = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 32));
            var startDisk = BinaryPrimitives.ReadUInt16LittleEndian(cd.AsSpan(pos + 34));
            var extAttr = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 38));
            var localOffset = BinaryPrimitives.ReadUInt32LittleEndian(cd.AsSpan(pos + 42));

            if (pos + 46 + nlen + elen + clen > cd.Length) throw Bad("The package directory is damaged.");
            if ((flags & (1 | (1 << 6) | (1 << 13))) != 0) throw Bad("Encrypted entries are not allowed.");
            if (method is not (0 or 8)) throw Bad("Only stored and deflated entries are allowed.");
            if (startDisk != 0) throw Bad("Multi-part packages are not allowed.");
            if (csize == 0xFFFFFFFF || usize == 0xFFFFFFFF || localOffset == 0xFFFFFFFF)
                throw Bad("Zip64 packages are not allowed.");
            if (clen != 0) throw Bad("Entry comments are not allowed.");
            if (method == 0 && csize != usize) throw Bad("A stored entry has mismatched sizes.");
            if ((madeBy >> 8) == 3)
            {
                var mode = (int)(extAttr >> 16) & 0xF000;
                if (mode is not (0 or 0x8000)) throw Bad("Links, devices and folders are not allowed.");
            }
            else if ((extAttr & 0x10) != 0)
            {
                throw Bad("Folders are not allowed.");
            }

            var name = ReadName(cd.AsSpan(pos + 46, nlen));
            CheckEntryName(name);
            if (!names.Add(name)) throw Bad($"Duplicate entry name: '{name}'.");
            CheckExtra(cd.AsSpan(pos + 46 + nlen, elen));

            if (usize > GlowLimits.MaxTotalBytes)
                throw new GlowSecurityException(GlowThreat.Size, "An entry exceeds the allowed uncompressed size.");
            if (method == 8 && usize > GlowLimits.RatioCheckFloorBytes &&
                usize > (long)Math.Max(csize, 1u) * GlowLimits.MaxRatio)
                throw new GlowSecurityException(GlowThreat.Compression,
                    $"'{name}' compresses far more than real media does (possible decompression bomb).");

            entries.Add((new ZipEntryInfo(name, method, csize, usize, crc, localOffset, 0), flags));
            pos += 46 + nlen + elen + clen;
        }
        if (pos != cd.Length) throw Bad("The package directory has unaccounted bytes.");

        // Walk the local headers in file order; every byte up to the directory must belong to an entry.
        var ordered = entries.OrderBy(e => e.Info.LocalOffset).ToList();
        long cursor = 0;
        var resolved = new Dictionary<string, ZipEntryInfo>(StringComparer.Ordinal);
        foreach (var (info, flags) in ordered)
        {
            if (info.LocalOffset != cursor)
                throw Bad("The package has bytes outside its entries (hidden data, a prefix or overlapping entries).");
            var header = ReadExact(s, info.LocalOffset, 30);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalSig)
                throw Bad("An entry header is damaged.");
            var lflags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6));
            var lmethod = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
            var lcrc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(14));
            var lcsize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(18));
            var lusize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22));
            int lnlen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
            int lelen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
            if (lflags != flags || lmethod != info.Method) throw Bad($"'{info.Name}' disagrees with its own header.");
            if (lnlen != info.Name.Length || lelen > GlowLimits.MaxExtraFieldBytes)
                throw Bad($"'{info.Name}' has a different name in its local header.");
            var localTail = ReadExact(s, info.LocalOffset + 30, lnlen + lelen);
            if (ReadName(localTail.AsSpan(0, lnlen)) != info.Name)
                throw Bad($"'{info.Name}' has a different name in its local header.");
            CheckExtra(localTail.AsSpan(lnlen, lelen));

            var hasDescriptor = (flags & (1 << 3)) != 0;
            if (!hasDescriptor && (lcrc != info.Crc || lcsize != info.CompressedSize || lusize != info.Size))
                throw Bad($"'{info.Name}' has sizes that differ from the directory.");

            var dataOffset = info.LocalOffset + 30 + lnlen + lelen;
            var dataEnd = dataOffset + info.CompressedSize;
            if (dataEnd > cdOffset) throw Bad($"'{info.Name}' runs past the directory.");
            var spanEnd = dataEnd;
            if (hasDescriptor)
            {
                var d = ReadExact(s, dataEnd, (int)Math.Min(16, cdOffset - dataEnd));
                var offset = 0;
                if (d.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(d) == DescriptorSig) offset = 4;
                if (d.Length < offset + 12) throw Bad($"'{info.Name}' has a damaged descriptor.");
                if (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(offset)) != info.Crc ||
                    BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(offset + 4)) != info.CompressedSize ||
                    BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(offset + 8)) != info.Size)
                    throw Bad($"'{info.Name}' has a descriptor that differs from the directory.");
                spanEnd += offset + 12;
            }
            cursor = spanEnd;
            resolved[info.Name] = info with { DataOffset = dataOffset };
        }
        if (cursor != cdOffset) throw Bad("There are unaccounted bytes before the directory.");

        return entries.Select(e => resolved[e.Info.Name]).ToList();
    }

    static string ReadName(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            if (b < 0x21 || b > 0x7E) throw new GlowSecurityException(GlowThreat.EntryName,
                "Entry names may only use plain ASCII letters, digits and punctuation.");
            chars[i] = (char)b;
        }
        return new string(chars);
    }

    static void CheckEntryName(string name)
    {
        if (name.Length is 0 or > GlowLimits.MaxEntryNameLength)
            throw new GlowSecurityException(GlowThreat.EntryName, "An entry name has an invalid length.");
        if (name.Contains("..") || name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|', '~', '%' }) >= 0)
            throw new GlowSecurityException(GlowThreat.EntryName, $"Path not allowed inside the package: '{name}'.");
        if (name[0] == '.' || name[^1] == '.')
            throw new GlowSecurityException(GlowThreat.EntryName, $"Path not allowed inside the package: '{name}'.");
        var stem = name.Split('.')[0];
        if (ReservedNames.Contains(stem))
            throw new GlowSecurityException(GlowThreat.EntryName, $"Reserved device name in the package: '{name}'.");
    }

    // Extra fields can carry arbitrary bytes, so only the tiny timestamp/owner ones are accepted.
    static void CheckExtra(ReadOnlySpan<byte> extra)
    {
        var pos = 0;
        while (pos < extra.Length)
        {
            if (pos + 4 > extra.Length) throw Bad("An extra field is damaged.");
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra[pos..]);
            int size = BinaryPrimitives.ReadUInt16LittleEndian(extra[(pos + 2)..]);
            if (id is not (0x5455 or 0x7875 or 0x000A) || size > GlowLimits.MaxExtraFieldBytes ||
                pos + 4 + size > extra.Length)
                throw Bad("An entry carries an extra field that is not allowed.");
            pos += 4 + size;
        }
    }

    static byte[] ReadExact(Stream s, long position, int count)
    {
        if (position < 0 || count < 0 || position + count > s.Length) throw Bad("The package is truncated.");
        var buffer = new byte[count];
        s.Position = position;
        var read = 0;
        while (read < count)
        {
            var n = s.Read(buffer, read, count - read);
            if (n <= 0) throw Bad("The package is truncated.");
            read += n;
        }
        return buffer;
    }

    static GlowSecurityException Bad(string message) => new(GlowThreat.Archive, message);
}
