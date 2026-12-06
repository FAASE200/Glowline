using System.Text;

namespace Glowline.Security;

/// <summary>
/// Text that comes from a package ends up on screen and in file dialogs. These
/// helpers drop the characters used to spoof or hide things: control codes,
/// right-to-left overrides that flip a file name, zero-width characters and
/// unpaired surrogates.
/// </summary>
public static class TextSafety
{
    public static bool IsUnsafe(char c) =>
        (char.IsControl(c) && c != '\n') ||
        (c >= '​' && c <= '‏') ||
        (c >= '‪' && c <= '‮') ||
        (c >= '⁠' && c <= '⁤') ||
        (c >= '⁦' && c <= '⁩') ||
        c == '﻿' || c == '᠎' || (c >= '￹' && c <= '￻') || c == '￾' || c == '￿';

    public static bool IsSafe(string? value)
    {
        if (value is null) return true;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])) return false;
                i++;
                continue;
            }
            if (char.IsLowSurrogate(c) || IsUnsafe(c)) return false;
        }
        return true;
    }

    /// <summary>Removes unsafe characters, collapses nothing else, and cuts to <paramref name="max"/> characters.</summary>
    public static string Clean(string? value, int max, bool allowNewline = false)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(Math.Min(value.Length, max));
        for (var i = 0; i < value.Length && sb.Length < max; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) && sb.Length + 2 <= max)
                {
                    sb.Append(c).Append(value[i + 1]);
                    i++;
                }
                continue;
            }
            if (char.IsLowSurrogate(c) || IsUnsafe(c)) continue;
            if (c == '\n' && !allowNewline) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
