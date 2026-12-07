using System;
using System.Buffers.Binary;
using System.IO;

namespace Glowline.Services;

/// <summary>
/// The exact length of an MP4/MOV/M4V file, read from its movie header ('moov' → 'mvhd').
/// MediaElement.NaturalDuration is rounded to whole seconds for these files (an 18.75 s video reports 18 s),
/// which is not precise enough to loop on the last frame.
/// </summary>
public static class VideoDuration
{
    public static TimeSpan? TryRead(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".mp4" or ".m4v" or ".mov")) return null;
        try
        {
            using var file = File.OpenRead(path);
            var moov = FindBox(file, 0, file.Length, "moov");
            if (moov is null) return null;
            var mvhd = FindBox(file, moov.Value.Body, moov.Value.End, "mvhd");
            if (mvhd is null) return null;
            file.Position = mvhd.Value.Body;
            Span<byte> head = stackalloc byte[32];
            if (file.Read(head) < 32) return null;
            ulong timescale, duration;
            if (head[0] == 1)
            {
                // version, flags, creation (8), modification (8), timescale (4), duration (8)
                timescale = BinaryPrimitives.ReadUInt32BigEndian(head[20..]);
                duration = BinaryPrimitives.ReadUInt64BigEndian(head[24..]);
            }
            else
            {
                // version, flags, creation (4), modification (4), timescale (4), duration (4)
                timescale = BinaryPrimitives.ReadUInt32BigEndian(head[12..]);
                duration = BinaryPrimitives.ReadUInt32BigEndian(head[16..]);
            }
            if (timescale == 0 || duration == 0 || duration == uint.MaxValue || duration == ulong.MaxValue) return null;
            var seconds = (double)duration / timescale;
            return seconds is > 0 and < 24 * 3600 ? TimeSpan.FromSeconds(seconds) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    readonly record struct Box(long Body, long End);

    static Box? FindBox(Stream file, long start, long end, string type)
    {
        Span<byte> header = stackalloc byte[16];
        var at = start;
        while (at + 8 <= end)
        {
            file.Position = at;
            if (file.Read(header[..8]) < 8) return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerSize = 8;
            if (size == 1)
            {
                if (file.Read(header[8..16]) < 8) return null;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - at;
            }
            if (size < headerSize || at + size > end) return null;
            if (header[4] == type[0] && header[5] == type[1] && header[6] == type[2] && header[7] == type[3])
                return new Box(at + headerSize, at + size);
            at += size;
        }
        return null;
    }
}
