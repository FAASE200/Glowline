using System.Buffers.Binary;
using System.Text;

namespace Glowline.Security;

/// <summary>
/// A TrueType/OpenType file is a small database of tables. Font parsers have a
/// history of memory-safety bugs, so before a package's font ever reaches the
/// system's parser this checks that the directory and every table are
/// consistent, that only ordinary tables are present, and that nothing hides
/// in the gaps.
/// </summary>
public static class FontValidator
{
    // Tables ordinary text fonts use. Embedded bitmaps, SVG, Graphite and anything unknown are refused.
    static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "glyf", "loca", "CFF ", "CFF2",
        "kern", "GPOS", "GSUB", "GDEF", "fpgm", "prep", "cvt ", "gasp", "DSIG", "hdmx", "LTSH", "VDMX",
        "vhea", "vmtx", "VORG", "BASE", "JSTF", "MATH", "STAT", "avar", "fvar", "gvar", "HVAR", "MVAR",
        "VVAR", "cvar", "COLR", "CPAL", "meta", "PCLT", "MERG", "trak",
    };

    static readonly string[] Required = { "cmap", "head", "hhea", "hmtx", "maxp", "name" };
    const int MaxTables = 40;
    const int MaxGlyphs = 65535;

    public static MediaInfo Validate(Stream s)
    {
        var length = s.Length;
        if (length < 12 + 16 || length > GlowLimits.MaxFontBytes) throw Bad("The font size is not valid.");
        s.Position = 0;
        var head = MediaValidator.Read(s, 12);
        var version = BinaryPrimitives.ReadUInt32BigEndian(head);
        var isCff = version == 0x4F54544F; // "OTTO"
        if (version != 0x00010000 && !isCff && version != 0x74727565) throw Bad("This is not a TrueType or OpenType font.");
        int count = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4));
        if (count is < 1 or > MaxTables) throw Bad("The font has an invalid number of tables.");

        var directoryEnd = 12L + 16 * count;
        if (directoryEnd > length) throw Bad("The font directory runs past the file.");
        var records = new List<(string Tag, uint Checksum, long Offset, long Length)>();
        var dir = MediaValidator.Read(s, 16 * count);
        for (var i = 0; i < count; i++)
        {
            var r = dir.AsSpan(i * 16, 16);
            var tag = Encoding.ASCII.GetString(r[..4]);
            foreach (var c in tag) if (c < 0x20 || c > 0x7E) throw Bad("A font table has an unprintable name.");
            if (!Allowed.Contains(tag)) throw Bad($"The font carries a table that is not allowed: '{tag}'.");
            var checksum = BinaryPrimitives.ReadUInt32BigEndian(r[4..]);
            long offset = BinaryPrimitives.ReadUInt32BigEndian(r[8..]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(r[12..]);
            if (offset < directoryEnd || offset + size > length || (offset & 3) != 0)
                throw Bad($"The font table '{tag}' is out of bounds or misaligned.");
            if (records.Any(x => x.Tag == tag)) throw Bad($"The font repeats the table '{tag}'.");
            records.Add((tag, checksum, offset, size));
        }
        foreach (var tag in Required)
            if (!records.Any(r => r.Tag == tag)) throw Bad($"The font is missing the table '{tag}'.");
        if (!isCff && (!records.Any(r => r.Tag == "glyf") || !records.Any(r => r.Tag == "loca")) &&
            !records.Any(r => r.Tag == "CFF " || r.Tag == "CFF2"))
            throw Bad("The font has no glyph outlines.");

        // Tables in file order may not overlap, and nothing but zero padding may sit between or after them.
        long cursor = directoryEnd;
        foreach (var r in records.OrderBy(r => r.Offset))
        {
            if (r.Offset < cursor) throw Bad("Two font tables overlap.");
            if (!IsZero(s, cursor, r.Offset - cursor)) throw Bad("The font has hidden bytes between its tables.");
            cursor = r.Offset + r.Length;
            var padded = (cursor + 3) & ~3L;
            if (padded > length) padded = length;
            if (!IsZero(s, cursor, padded - cursor)) throw Bad("The font has hidden bytes after a table.");
            cursor = padded;
        }
        if (cursor != length) throw Bad("The font has data after its last table (a hidden payload?).");

        // Every table's checksum must match (the head table's own field is excluded by the format).
        foreach (var r in records)
        {
            var sum = TableChecksum(s, r.Offset, r.Length, skipHeadAdjustment: r.Tag == "head");
            if (sum != r.Checksum) throw Bad($"The font table '{r.Tag}' fails its checksum.");
        }

        var maxp = records.First(r => r.Tag == "maxp");
        if (maxp.Length < 6) throw Bad("The font's glyph table is too short.");
        s.Position = maxp.Offset + 4;
        var glyphs = BinaryPrimitives.ReadUInt16BigEndian(MediaValidator.Read(s, 2));
        if (glyphs == 0 || glyphs > MaxGlyphs) throw Bad("The font has an invalid glyph count.");
        return new MediaInfo(GlowMediaKind.Font, 0, 0, 1);
    }

    static uint TableChecksum(Stream s, long offset, long length, bool skipHeadAdjustment)
    {
        s.Position = offset;
        uint sum = 0;
        var buffer = new byte[0x10000];
        long remaining = length;
        long position = 0;
        var carry = new byte[4];
        var carryLen = 0;
        while (remaining > 0)
        {
            var n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (n <= 0) throw Bad("The font is truncated.");
            for (var i = 0; i < n; i++)
            {
                carry[carryLen++] = buffer[i];
                position++;
                if (carryLen == 4)
                {
                    var word = BinaryPrimitives.ReadUInt32BigEndian(carry);
                    // checkSumAdjustment sits at byte 8 of 'head' and is treated as zero.
                    if (skipHeadAdjustment && position == 12) word = 0;
                    sum += word;
                    carryLen = 0;
                }
            }
            remaining -= n;
        }
        if (carryLen > 0)
        {
            Array.Clear(carry, carryLen, 4 - carryLen);
            sum += BinaryPrimitives.ReadUInt32BigEndian(carry);
        }
        return sum;
    }

    static bool IsZero(Stream s, long offset, long count)
    {
        if (count <= 0) return true;
        s.Position = offset;
        var buffer = new byte[(int)Math.Min(count, 0x10000)];
        while (count > 0)
        {
            var n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (n <= 0) return false;
            for (var i = 0; i < n; i++) if (buffer[i] != 0) return false;
            count -= n;
        }
        return true;
    }

    static GlowSecurityException Bad(string message) => new(GlowThreat.Font, message);
}
