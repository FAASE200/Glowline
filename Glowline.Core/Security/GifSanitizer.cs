namespace Glowline.Security;

/// <summary>
/// Rebuilds a GIF from its own blocks and drops everything that is not needed
/// to show it: comments, plain-text overlays and unknown application
/// extensions. Only the frames, their palettes, their timing and the standard
/// "loop forever" marker are copied. The input must already have passed
/// <see cref="MediaValidator"/>.
/// </summary>
public static class GifSanitizer
{
    public static byte[] Rebuild(Stream input)
    {
        input.Position = 0;
        var output = new MemoryStream();
        var head = MediaValidator.Read(input, 13);
        output.Write(head);
        if ((head[10] & 0x80) != 0) Copy(input, output, 3L * (1 << ((head[10] & 7) + 1)));

        while (true)
        {
            var block = input.ReadByte();
            if (block < 0) throw new GlowSecurityException(GlowThreat.Content, "A GIF is truncated.");
            if (block == 0x3B)
            {
                output.WriteByte(0x3B);
                return output.ToArray();
            }
            if (block == 0x2C)
            {
                output.WriteByte(0x2C);
                var d = MediaValidator.Read(input, 9);
                output.Write(d);
                if ((d[8] & 0x80) != 0) Copy(input, output, 3L * (1 << ((d[8] & 7) + 1)));
                output.WriteByte((byte)input.ReadByte());
                CopySubBlocks(input, output);
            }
            else if (block == 0x21)
            {
                var label = input.ReadByte();
                if (label == 0xF9)
                {
                    output.WriteByte(0x21); output.WriteByte(0xF9);
                    CopySubBlocks(input, output);
                }
                else if (label == 0xFF)
                {
                    var size = input.ReadByte();
                    var id = size > 0 ? MediaValidator.Read(input, size) : Array.Empty<byte>();
                    var keep = size == 11 && System.Text.Encoding.ASCII.GetString(id) is "NETSCAPE2.0";
                    if (keep)
                    {
                        output.WriteByte(0x21); output.WriteByte(0xFF); output.WriteByte(11); output.Write(id);
                        CopySubBlocks(input, output);
                    }
                    else
                    {
                        SkipSubBlocks(input);
                    }
                }
                else
                {
                    SkipSubBlocks(input);
                }
            }
            else
            {
                throw new GlowSecurityException(GlowThreat.Content, "A GIF has an unexpected block.");
            }
        }
    }

    static void Copy(Stream input, Stream output, long count)
    {
        var data = MediaValidator.Read(input, checked((int)count));
        output.Write(data);
    }

    static void CopySubBlocks(Stream input, Stream output)
    {
        while (true)
        {
            var size = input.ReadByte();
            if (size < 0) throw new GlowSecurityException(GlowThreat.Content, "A GIF is truncated.");
            output.WriteByte((byte)size);
            if (size == 0) return;
            Copy(input, output, size);
        }
    }

    static void SkipSubBlocks(Stream input)
    {
        while (true)
        {
            var size = input.ReadByte();
            if (size < 0) throw new GlowSecurityException(GlowThreat.Content, "A GIF is truncated.");
            if (size == 0) return;
            input.Position += size;
        }
    }
}
