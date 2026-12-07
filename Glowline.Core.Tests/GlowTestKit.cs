using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Glowline.Security;

namespace Glowline.Core.Tests;

// Builders for packages and media, plus deliberately hostile variants. Nothing
// here is a working exploit: these are inert files that imitate the *shape* of
// well-known tricks (hidden trailers, lying headers, disguised programs) so the
// importer can be shown refusing them. They are made in memory and never kept.

sealed class ZipEntrySpec
{
    public required string Name { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
    public bool Deflate { get; init; }
    public uint? CrcOverride { get; init; }
    public uint? SizeOverride { get; init; }
    public ushort Flags { get; init; }
    public byte[] Extra { get; init; } = Array.Empty<byte>();
    public byte[]? LocalExtra { get; init; }
    public string? LocalName { get; init; }
    public uint ExternalAttributes { get; init; }
    public ushort MadeBy { get; init; } = 20;
    public byte[]? RawStream { get; init; }
}

sealed class ZipSpec
{
    public List<ZipEntrySpec> Entries { get; } = new();
    public byte[] Prefix { get; init; } = Array.Empty<byte>();
    public byte[] Trailing { get; init; } = Array.Empty<byte>();
    public byte[] Comment { get; init; } = Array.Empty<byte>();
    public Dictionary<int, byte[]> GapAfter { get; } = new();
}

static class GlowTestKit
{
    public static string Work(string name)
    {
        var dir = Path.Combine(Path.GetTempPath(), "glow-tests", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ------------------------------------------------------------- zip writer

    public static byte[] BuildZip(ZipSpec spec)
    {
        var ms = new MemoryStream();
        ms.Write(spec.Prefix);
        var central = new MemoryStream();
        for (var i = 0; i < spec.Entries.Count; i++)
        {
            var e = spec.Entries[i];
            var offset = (uint)ms.Position;
            var stream = e.RawStream ?? (e.Deflate ? DeflateRaw(e.Data) : e.Data);
            var crc = e.CrcOverride ?? Crc32.Compute(e.Data);
            var usize = e.SizeOverride ?? (uint)e.Data.Length;
            var method = (ushort)(e.Deflate || e.RawStream is not null ? 8 : 0);
            var name = Encoding.ASCII.GetBytes(e.Name);
            var localName = Encoding.ASCII.GetBytes(e.LocalName ?? e.Name);
            var localExtra = e.LocalExtra ?? e.Extra;

            var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
            w.Write(0x04034b50u); w.Write((ushort)20); w.Write(e.Flags); w.Write(method);
            w.Write((ushort)0); w.Write((ushort)0x21); w.Write(crc); w.Write((uint)stream.Length); w.Write(usize);
            w.Write((ushort)localName.Length); w.Write((ushort)localExtra.Length);
            w.Write(localName); w.Write(localExtra); w.Write(stream);

            var c = new BinaryWriter(central, Encoding.ASCII, leaveOpen: true);
            c.Write(0x02014b50u); c.Write(e.MadeBy); c.Write((ushort)20); c.Write(e.Flags); c.Write(method);
            c.Write((ushort)0); c.Write((ushort)0x21); c.Write(crc); c.Write((uint)stream.Length); c.Write(usize);
            c.Write((ushort)name.Length); c.Write((ushort)e.Extra.Length); c.Write((ushort)0);
            c.Write((ushort)0); c.Write((ushort)0); c.Write(e.ExternalAttributes); c.Write(offset);
            c.Write(name); c.Write(e.Extra);

            if (spec.GapAfter.TryGetValue(i, out var gap)) ms.Write(gap);
        }
        var cdOffset = (uint)ms.Position;
        ms.Write(central.ToArray());
        var cdSize = (uint)central.Length;
        var end = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        end.Write(0x06054b50u); end.Write((ushort)0); end.Write((ushort)0);
        end.Write((ushort)spec.Entries.Count); end.Write((ushort)spec.Entries.Count);
        end.Write(cdSize); end.Write(cdOffset); end.Write((ushort)spec.Comment.Length);
        end.Write(spec.Comment);
        ms.Write(spec.Trailing);
        return ms.ToArray();
    }

    public static byte[] DeflateRaw(byte[] data)
    {
        var ms = new MemoryStream();
        using (var d = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true)) d.Write(data);
        return ms.ToArray();
    }

    public static string WriteFile(string dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ----------------------------------------------------------------- media

    public static byte[] Png(int width = 16, int height = 16, Action<MemoryStream>? beforeEnd = null, byte[]? trailer = null,
        bool badCrc = false, string? extraChunk = null, byte[]? extraChunkData = null)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8; ihdr[9] = 2;
        PngChunk(ms, "IHDR", ihdr, badCrc);
        var raw = new byte[Math.Min((long)height * (1 + width * 3), 4096)];
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true)) zs.Write(raw);
        PngChunk(ms, "IDAT", z.ToArray());
        if (extraChunk is not null) PngChunk(ms, extraChunk, extraChunkData ?? Array.Empty<byte>());
        beforeEnd?.Invoke(ms);
        PngChunk(ms, "IEND", Array.Empty<byte>());
        if (trailer is not null) ms.Write(trailer);
        return ms.ToArray();
    }

    public static void PngChunk(Stream s, string type, byte[] data, bool badCrc = false)
    {
        var head = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(head, (uint)data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(head, 4);
        s.Write(head);
        s.Write(data);
        var crc = Crc32.Update(Crc32.Compute(head.AsSpan(4, 4)), data);
        if (badCrc) crc ^= 0xDEADBEEF;
        var tail = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        s.Write(tail);
    }

    public static byte[] Jpeg(int width = 16, int height = 16, byte[]? trailer = null, byte[]? comment = null, int commentRepeat = 1)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0xFF, 0xD8 });
        ms.Write(new byte[] { 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0 });
        for (var r = 0; comment is not null && r < commentRepeat; r++)
        {
            ms.Write(new byte[] { 0xFF, 0xFE, (byte)((comment.Length + 2) >> 8), (byte)(comment.Length + 2) });
            ms.Write(comment);
        }
        ms.Write(new byte[] { 0xFF, 0xC0, 0x00, 0x0B, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 1, 0x11, 0 });
        ms.Write(new byte[] { 0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 0x3F, 0 });
        ms.Write(new byte[] { 0x12, 0x34, 0xFF, 0x00, 0x56, 0xFF, 0xD0, 0x78 });
        ms.Write(new byte[] { 0xFF, 0xD9 });
        if (trailer is not null) ms.Write(trailer);
        return ms.ToArray();
    }

    public static byte[] Gif(int width = 8, int height = 8, byte[]? trailer = null, int frames = 1)
    {
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("GIF89a"));
        ms.Write(new byte[] { (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0, 0, 0 });
        for (var i = 0; i < frames; i++)
        {
            ms.Write(new byte[] { 0x2C, 0, 0, 0, 0, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0 });
            ms.Write(new byte[] { 2, 2, 0x44, 0x01, 0 });
        }
        ms.WriteByte(0x3B);
        if (trailer is not null) ms.Write(trailer);
        return ms.ToArray();
    }

    public static byte[] WebP(int sizeDelta = 0, byte[]? trailer = null, string chunk = "VP8L")
    {
        var body = new MemoryStream();
        body.Write(Encoding.ASCII.GetBytes("WEBP"));
        body.Write(Encoding.ASCII.GetBytes(chunk));
        body.Write(new byte[] { 10, 0, 0, 0 });
        body.Write(new byte[] { 0x2F, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("RIFF"));
        var size = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(body.Length + sizeDelta));
        ms.Write(size);
        ms.Write(body.ToArray());
        if (trailer is not null) ms.Write(trailer);
        return ms.ToArray();
    }

    public static byte[] Mp4(string? extraBox = null, bool ftypFirst = true)
    {
        var ms = new MemoryStream();
        void Box(string type, byte[] payload)
        {
            var head = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(head, (uint)(8 + payload.Length));
            Encoding.ASCII.GetBytes(type).CopyTo(head, 4);
            ms.Write(head); ms.Write(payload);
        }
        if (ftypFirst) Box("ftyp", Encoding.ASCII.GetBytes("isom").Concat(new byte[4]).ToArray());
        else Box("mdat", new byte[4]);
        Box("moov", new byte[8]);
        Box("mdat", new byte[16]);
        if (extraBox is not null) Box(extraBox, new byte[8]);
        return ms.ToArray();
    }

    public static byte[] WebM(string docType = "webm")
    {
        var doc = Encoding.ASCII.GetBytes(docType);
        var inner = new byte[] { 0x42, 0x82, (byte)(0x80 | doc.Length) }.Concat(doc).ToArray();
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, (byte)(0x80 | inner.Length) });
        ms.Write(inner);
        ms.Write(new byte[] { 0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
        ms.Write(new byte[16]);
        return ms.ToArray();
    }

    /// <summary>A tiny but structurally complete TrueType font (every checksum correct).</summary>
    public static byte[] Font(string? forbiddenTable = null, byte[]? trailer = null, bool badChecksum = false,
        int misalignBy = 0, bool overlap = false, bool hiddenGap = false)
    {
        var tags = new List<string> { "cmap", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "name" };
        if (forbiddenTable is not null) tags.Add(forbiddenTable);
        tags.Sort(StringComparer.Ordinal);
        var tables = new Dictionary<string, byte[]>();
        foreach (var t in tags)
        {
            var data = new byte[t == "head" ? 54 : t == "maxp" ? 32 : 16];
            if (t == "maxp") BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 3);
            tables[t] = data;
        }
        var dirEnd = 12 + 16 * tags.Count;
        var body = new MemoryStream();
        var records = new List<(string Tag, uint Sum, int Offset, int Length)>();
        if (hiddenGap) { body.Write(new byte[] { 1, 2, 3, 4 }); }
        foreach (var t in tags)
        {
            var offset = dirEnd + (int)body.Position + (t == tags[0] ? misalignBy : 0);
            var data = tables[t];
            records.Add((t, Sum(data, t == "head"), offset, data.Length));
            body.Write(data);
            var pad = (4 - data.Length % 4) % 4;
            body.Write(new byte[pad]);
        }
        if (overlap && records.Count > 1) records[1] = records[1] with { Offset = records[0].Offset };
        var ms = new MemoryStream();
        var head = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(head, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(4), (ushort)tags.Count);
        ms.Write(head);
        foreach (var r in records)
        {
            var rec = new byte[16];
            Encoding.ASCII.GetBytes(r.Tag).CopyTo(rec, 0);
            BinaryPrimitives.WriteUInt32BigEndian(rec.AsSpan(4), badChecksum && r.Tag == "cmap" ? r.Sum ^ 1 : r.Sum);
            BinaryPrimitives.WriteUInt32BigEndian(rec.AsSpan(8), (uint)r.Offset);
            BinaryPrimitives.WriteUInt32BigEndian(rec.AsSpan(12), (uint)r.Length);
            ms.Write(rec);
        }
        ms.Write(body.ToArray());
        if (trailer is not null) ms.Write(trailer);
        return ms.ToArray();
    }

    static uint Sum(byte[] data, bool head)
    {
        uint sum = 0;
        var padded = new byte[(data.Length + 3) & ~3];
        data.CopyTo(padded, 0);
        for (var i = 0; i < padded.Length; i += 4)
        {
            var w = BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(i));
            if (head && i == 8) w = 0;
            sum += w;
        }
        return sum;
    }

    // -------------------------------------------------------------- packages

    public const string ManifestText = "{\"format\":\"glowline.glow\",\"schemaVersion\":1,\"exportedAt\":\"2026-01-01T00:00:00Z\",\"profile\":{\"name\":\"Test\"}}";

    public static ZipSpec ValidSpec()
    {
        var spec = new ZipSpec();
        spec.Entries.Add(new ZipEntrySpec { Name = "manifest.json", Data = Encoding.UTF8.GetBytes(ManifestText), Deflate = true });
        spec.Entries.Add(new ZipEntrySpec { Name = "preview.png", Data = Png(), Deflate = true });
        spec.Entries.Add(new ZipEntrySpec { Name = "img-1.png", Data = Png(32, 32), Deflate = false });
        spec.Entries.Add(new ZipEntrySpec { Name = "img-2.jpg", Data = Jpeg() });
        spec.Entries.Add(new ZipEntrySpec { Name = "img-3.gif", Data = Gif() });
        spec.Entries.Add(new ZipEntrySpec { Name = "img-4.webp", Data = WebP() });
        spec.Entries.Add(new ZipEntrySpec { Name = "vid-1.mp4", Data = Mp4() });
        spec.Entries.Add(new ZipEntrySpec { Name = "font.ttf", Data = Font() });
        return spec;
    }

    /// <summary>Runs the full importer on bytes and returns the outcome (a threat, or null when accepted).</summary>
    public static GlowThreat? TryExtract(byte[] zip, string work, IContentScanner? scanner = null)
    {
        var path = WriteFile(work, "in-" + Guid.NewGuid().ToString("N")[..6] + ".glow", zip);
        var staging = Path.Combine(work, "staging");
        try
        {
            using var result = GlowArchiveReader.Extract(path, staging, scanner);
            return null;
        }
        catch (GlowSecurityException ex)
        {
            return ex.Threat;
        }
    }

    public static int LeftoverStaging(string work)
    {
        var staging = Path.Combine(work, "staging");
        return Directory.Exists(staging) ? Directory.GetDirectories(staging).Length : 0;
    }
}
