using System.Buffers.Binary;
using System.Text;

namespace Glowline.Security;

/// <summary>
/// A small built-in check that does not depend on any antivirus: it looks
/// inside every staged file for the unmistakable markers of programs and
/// scripts (a Windows executable header, an ELF header, the DOS stub text,
/// script tags, the standard AV test string). Media never contains these, so a
/// hit means something was hidden inside it. Windows Defender (through AMSI)
/// is asked on top of this.
/// </summary>
public static class ContentSignatures
{
    const int Chunk = 1 << 20;
    const int Overlap = 8192;

    // Assembled at run time so this source file itself is not mistaken for the test file.
    internal static string EicarText() =>
        "X5O!P%@AP[4\\PZX54(P^)7CC)7}$" + "EICAR-STANDARD-ANTIVIRUS-" + "TEST-FILE!$H+H*";

    static readonly (string Name, byte[] Pattern)[] TextPatterns =
    {
        ("EICAR antivirus test string", Encoding.ASCII.GetBytes(EicarText())),
        ("a Windows program (DOS stub text)", Encoding.ASCII.GetBytes("this program cannot be run in dos mode")),
        ("a script tag", Encoding.ASCII.GetBytes("<script")),
        ("PowerShell", Encoding.ASCII.GetBytes("powershell")),
        ("a command prompt call", Encoding.ASCII.GetBytes("cmd.exe")),
        ("Windows Script Host", Encoding.ASCII.GetBytes("wscript.")),
        ("mshta", Encoding.ASCII.GetBytes("mshta")),
        ("a shell script header", Encoding.ASCII.GetBytes("#!/bin/")),
        ("a PHP tag", Encoding.ASCII.GetBytes("<?php")),
        ("a javascript: address", Encoding.ASCII.GetBytes("javascript:")),
        ("a vbscript: address", Encoding.ASCII.GetBytes("vbscript:")),
    };

    // Patterns are matched against a lower-cased copy, except the EICAR one which needs the original case.
    static readonly byte[] EicarOriginal = Encoding.ASCII.GetBytes(EicarText());

    /// <summary>Returns what was found, or null when the stream looks like plain media.</summary>
    public static string? Find(Stream s)
    {
        s.Position = 0;
        var buffer = new byte[Chunk + Overlap];
        var lower = new byte[Chunk + Overlap];
        var carry = 0;
        while (true)
        {
            var read = 0;
            while (read < Chunk)
            {
                var n = s.Read(buffer, carry + read, Chunk - read);
                if (n <= 0) break;
                read += n;
            }
            var length = carry + read;
            if (length == 0) return null;
            var span = buffer.AsSpan(0, length);

            if (span.IndexOf(EicarOriginal) >= 0) return TextPatterns[0].Name;
            for (var i = 0; i < length; i++)
            {
                var b = buffer[i];
                lower[i] = b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
            }
            var lowerSpan = lower.AsSpan(0, length);
            for (var p = 1; p < TextPatterns.Length; p++)
                if (lowerSpan.IndexOf(TextPatterns[p].Pattern) >= 0) return TextPatterns[p].Name;

            // ELF: 7F 'E' 'L' 'F', then class (1|2) and byte order (1|2).
            var elf = new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' };
            for (var at = span.IndexOf(elf); at >= 0 && at + 6 <= length;)
            {
                if (span[at + 4] is 1 or 2 && span[at + 5] is 1 or 2) return "a Linux program (ELF header)";
                var next = span[(at + 1)..].IndexOf(elf);
                at = next < 0 ? -1 : at + 1 + next;
            }

            // Windows PE: "MZ" whose header pointer lands on "PE\0\0".
            var mz = new byte[] { (byte)'M', (byte)'Z' };
            for (var at = span.IndexOf(mz); at >= 0;)
            {
                if (at + 0x40 <= length)
                {
                    var pe = BinaryPrimitives.ReadUInt32LittleEndian(span[(at + 0x3C)..]);
                    if (pe is >= 0x40 and <= 4096 && at + pe + 4 <= length &&
                        span[(int)(at + pe)] == 'P' && span[(int)(at + pe) + 1] == 'E' &&
                        span[(int)(at + pe) + 2] == 0 && span[(int)(at + pe) + 3] == 0)
                        return "a Windows program (PE header)";
                }
                var next = span[(at + 1)..].IndexOf(mz);
                at = next < 0 ? -1 : at + 1 + next;
            }

            if (read < Chunk) return null;
            // Keep the tail so a signature split across two chunks is still seen.
            Buffer.BlockCopy(buffer, length - Overlap, buffer, 0, Overlap);
            carry = Overlap;
        }
    }
}
