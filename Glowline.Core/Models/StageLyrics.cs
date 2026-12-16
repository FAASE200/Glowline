using System.Globalization;
using System.Numerics;
using System.Text;
using Glowline.Services;

namespace Glowline.Models;

/// <summary>A piece of a lyric line that lights up on its own: a word, a syllable or one CJK character.</summary>
/// <param name="From">When it starts to be sung; NaN when the line has no word times (it lights up whole).</param>
/// <param name="Gap">A space follows.</param>
/// <param name="Break">The line may continue below after it.</param>
public readonly record struct LyricPiece(string Text, double From, double To, bool Gap, bool Break);

/// <summary>Where a lyric line is on the stage now and how visible it is.</summary>
public readonly record struct LyricPlace(Matrix4x4 Matrix, float Opacity);

/// <summary>
/// The 3D lyrics apart from any font or graphics card: how a line splits into pieces, how much of each piece is
/// sung, how rows are filled and where every line stands. Everything depends only on what comes in.
/// </summary>
public static class StageLyrics
{
    /// <summary>Size of the letters before the object's own scale, in stage units.</summary>
    public const float LetterSize = 0.42f;
    public const float RowHeight = 0.5f;
    public const int MaxRows = 3;
    const int MaxPieces = 80;
    const int MaxLetters = 240;

    // ------------------------------------------------------------------ pieces

    /// <summary>Splits a line. Lines in right-to-left scripts keep whole words, since their letters join.</summary>
    public static List<LyricPiece> Pieces(LrcLine line, out bool rightToLeft)
    {
        var raw = line.Words is { Count: > 0 } words ? Timed(words) : Untimed(line.Text);
        rightToLeft = raw.Any(p => p.Text.EnumerateRunes().Any(IsRightToLeft));
        if (!rightToLeft) return raw;
        var joined = new List<LyricPiece>();
        foreach (var p in raw)
        {
            if (joined.Count > 0 && !joined[^1].Gap) joined[^1] = p with { Text = joined[^1].Text + p.Text, From = joined[^1].From };
            else joined.Add(p);
        }
        return joined;
    }

    static List<LyricPiece> Timed(IReadOnlyList<LrcWord> words)
    {
        var gaps = WordSpacing.GapAfter(words);
        var pieces = new List<LyricPiece>();
        var letters = 0;
        for (var i = 0; i < words.Count && pieces.Count < MaxPieces; i++)
        {
            var text = words[i].Text.Trim();
            if (text.Length == 0)
            {
                // A lone space still separates its neighbors.
                if (pieces.Count > 0) pieces[^1] = pieces[^1] with { Gap = true, Break = true };
                continue;
            }
            letters += text.Length;
            if (letters > MaxLetters) break;
            var from = words[i].Time;
            var until = i + 1 < words.Count ? words[i + 1].Time : from + 0.45;
            var next = i + 1 < words.Count ? words[i + 1].Text.TrimStart() : "";
            pieces.Add(new LyricPiece(text, from, from + Math.Clamp(until - from, 0.08, 0.7), gaps[i], gaps[i] || CanBreak(text, next)));
        }
        return pieces;
    }

    static List<LyricPiece> Untimed(string line)
    {
        var pieces = new List<LyricPiece>();
        if (line.Length > MaxLetters) line = line[..(char.IsHighSurrogate(line[MaxLetters - 1]) ? MaxLetters - 1 : MaxLetters)];
        foreach (var token in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = new List<string>();
            var runes = new StringBuilder();
            Rune last = default;
            foreach (var rune in token.EnumerateRunes())
            {
                if (runes.Length > 0 && CanBreak(last, rune))
                {
                    parts.Add(runes.ToString());
                    runes.Clear();
                }
                runes.Append(rune);
                last = rune;
            }
            parts.Add(runes.ToString());
            for (var i = 0; i < parts.Count && pieces.Count < MaxPieces; i++)
                pieces.Add(new LyricPiece(parts[i], double.NaN, double.NaN, i == parts.Count - 1, true));
        }
        return pieces;
    }

    static bool CanBreak(string text, string next) =>
        next.Length > 0 && Rune.DecodeLastFromUtf16(text, out var last, out _) == System.Buffers.OperationStatus.Done
        && Rune.DecodeFromUtf16(next, out var first, out _) == System.Buffers.OperationStatus.Done && CanBreak(last, first);

    /// <summary>Chinese and Japanese break between any two characters, but never before a closing mark.</summary>
    static bool CanBreak(Rune last, Rune next) =>
        (IsIdeographic(last) || IsIdeographic(next))
        && Rune.GetUnicodeCategory(next) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.ClosePunctuation or UnicodeCategory.FinalQuotePunctuation)
        && Rune.GetUnicodeCategory(last) is not (UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation)
        && !"、。，．・！？：；…ー～!?,.:;ぁぃぅぇぉっゃゅょァィゥェォッャュョ".Contains(next.ToString());

    static bool IsIdeographic(Rune r) => r.Value is >= 0x2E80 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

    static bool IsRightToLeft(Rune r) => r.Value is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFC;

    // ------------------------------------------------------------------ time

    /// <summary>How much of a piece is sung (0..1).</summary>
    public static double Sung(in LyricPiece p, double position) =>
        double.IsNaN(p.From) ? 1 : Math.Clamp((position - p.From) / Math.Max(0.01, p.To - p.From), 0, 1);

    /// <summary>The little jump of a word as it is sung: quick up, slow down, then nothing.</summary>
    public static double Jump(in LyricPiece p, double position)
    {
        if (double.IsNaN(p.From)) return 0;
        var t = position - p.From;
        if (t <= 0 || t >= 0.8) return 0;
        return t < 0.12 ? Smooth(t / 0.12) : 1 - Smooth((t - 0.12) / 0.68);
    }

    /// <summary>How lit a line is: the current one comes on at once and the one before fades out.</summary>
    public static double Lit(int line, int current, double position, double currentStart) =>
        line == current ? Smooth(Math.Clamp((position - currentStart) / 0.12, 0, 1))
        : line == current - 1 ? 1 - Smooth(Math.Clamp((position - currentStart) / 0.35, 0, 1)) : 0;

    static double Smooth(double t) => t * t * (3 - 2 * t);

    // ------------------------------------------------------------------ rows

    /// <summary>
    /// Fills rows no wider than asked, as even as possible. Returns which row each piece is in and the size
    /// (1 or less) that makes everything fit in <see cref="MaxRows"/> rows.
    /// </summary>
    public static (int[] Row, int Rows, double Fit) Wrap(IReadOnlyList<LyricPiece> pieces, IReadOnlyList<double> widths, double space, double width)
    {
        var row = new int[pieces.Count];
        if (pieces.Count == 0) return (row, 1, 1);
        // Pieces that must stay together count as one.
        var blocks = new List<(int First, int Last, double Width)>();
        var first = 0;
        double size = 0;
        for (var i = 0; i < pieces.Count; i++)
        {
            size += widths[i];
            if (pieces[i].Break || i == pieces.Count - 1) { blocks.Add((first, i, size)); first = i + 1; size = 0; }
            else if (pieces[i].Gap) size += space;
        }
        int Fill(double limit)
        {
            var at = 0;
            double used = 0;
            for (var b = 0; b < blocks.Count; b++)
            {
                var lead = b > 0 && pieces[blocks[b - 1].Last].Gap ? space : 0;
                if (b > 0 && used + lead + blocks[b].Width > limit + 1e-6) { at++; used = blocks[b].Width; }
                else used += (b > 0 ? lead : 0) + blocks[b].Width;
                for (var i = blocks[b].First; i <= blocks[b].Last; i++) row[i] = at;
            }
            return at + 1;
        }
        var widest = blocks.Max(b => b.Width);
        // More room than asked is the same as smaller letters.
        var room = Math.Max(Math.Max(0.1, width), widest);
        while (Fill(room) > MaxRows) room *= 1.08;
        var rows = Fill(room);
        double low = widest, high = room;
        for (var i = 0; i < 12 && rows > 1; i++)
        {
            var middle = (low + high) / 2;
            if (Fill(middle) <= rows) high = middle;
            else low = middle;
        }
        Fill(high);
        return (row, rows, Math.Min(1, width / room));
    }

    // ------------------------------------------------------------------ place

    /// <summary>How many lines show before and after the current one.</summary>
    public static (int Before, int After) Around(int lines) => ((lines - 1) / 2, lines / 2);

    /// <summary>Where a line stands.</summary>
    /// <param name="distance">Lines away from the current one: negative is already sung.</param>
    /// <param name="y">Its height when the lines simply hang one under the other.</param>
    /// <param name="others">How visible the lines around the current one are.</param>
    public static LyricPlace Place(StageLineMotion motion, double distance, double y, int lines, double others)
    {
        var (before, after) = Around(lines);
        var away = Math.Abs(distance);
        var shown = Math.Clamp(((distance >= 0 ? after : before) + 0.75 - away) / 0.5, 0, 1);
        var opacity = shown * (1 + (others - 1) * Math.Min(1, away));
        var place = Matrix4x4.Identity;
        switch (motion)
        {
            case StageLineMotion.Tunnel:
                // What comes waits far behind; what is sung flies past the camera.
                if (distance >= 0) place = Matrix4x4.CreateTranslation(0, (float)(-1.15 * y), (float)(-2.4 * distance));
                else
                {
                    place = Matrix4x4.CreateTranslation(0, (float)(0.5 * distance), (float)(-2.2 * distance));
                    opacity *= Math.Clamp(1 + distance * 1.4, 0, 1);
                }
                break;
            case StageLineMotion.Drum:
                const float radius = 2.1f;
                var angle = (float)Math.Clamp(-y / radius, -1.6, 1.6);
                place = Matrix4x4.CreateTranslation(0, 0, radius) * Matrix4x4.CreateRotationX(angle) * Matrix4x4.CreateTranslation(0, 0, -radius);
                // Letters seen almost from the edge cannot be read: they go before that.
                opacity *= Math.Clamp((MathF.Cos(angle) - 0.45) / 0.3, 0, 1);
                break;
            default:
                place = Matrix4x4.CreateTranslation(0, (float)y, (float)(-0.3 * Math.Min(away, 3)));
                break;
        }
        return new LyricPlace(place, (float)opacity);
    }
}
