namespace Glowline.Models;

/// <summary>The parts of a song an element can be shown in. They come from the synced lyrics, so one design fits every song.</summary>
[Flags]
public enum SongMoments
{
    None = 0,
    Intro = 1,
    Verses = 2,
    Breaks = 4,
    Outro = 8,
    All = Intro | Verses | Breaks | Outro,
}

/// <summary>A stretch of the song, in seconds.</summary>
public readonly record struct SongSection(SongMoments Kind, double Start, double End)
{
    public double Length => End - Start;
}

/// <summary>
/// Splits a song into intro, verses, instrumental breaks and ending from the times of its lyric lines.
/// It has no UI and no clock, so the timeline and the renderer always agree on where each part is.
/// </summary>
public static class SongSections
{
    public const double IntroSeconds = 7;
    public const double BreakSeconds = 12;
    public const double OutroSeconds = 6;
    /// <summary>How long an element takes to come in or go away.</summary>
    public const double FadeSeconds = 0.5;

    /// <summary>When the singing of a line is over: the same rule the interlude animation uses.</summary>
    public static double LineEnd(IReadOnlyList<LrcLine> lines, int index)
    {
        if (index < 0 || index >= lines.Count) return 0;
        var line = lines[index];
        var finish = line.Time + 4;
        if (line.Words is { Count: > 0 }) finish = Math.Max(line.Time + 1, line.Words[^1].Time + 0.6);
        return index + 1 < lines.Count ? Math.Min(finish, lines[index + 1].Time) : finish;
    }

    /// <summary>The parts in order, with no holes between them; empty when the song has no synced lyrics.</summary>
    public static IReadOnlyList<SongSection> Build(IReadOnlyList<LrcLine> lines, double duration)
    {
        var result = new List<SongSection>();
        if (lines.Count == 0) return result;
        var last = LineEnd(lines, lines.Count - 1);
        var end = double.IsFinite(duration) && duration > last ? duration : last;
        var from = 0.0;
        if (lines[0].Time >= IntroSeconds)
        {
            result.Add(new SongSection(SongMoments.Intro, 0, lines[0].Time));
            from = lines[0].Time;
        }
        for (var i = 0; i + 1 < lines.Count; i++)
        {
            var finish = LineEnd(lines, i);
            if (lines[i + 1].Time - finish <= BreakSeconds) continue;
            result.Add(new SongSection(SongMoments.Verses, from, finish));
            result.Add(new SongSection(SongMoments.Breaks, finish, lines[i + 1].Time));
            from = lines[i + 1].Time;
        }
        if (end - last >= OutroSeconds)
        {
            result.Add(new SongSection(SongMoments.Verses, from, last));
            result.Add(new SongSection(SongMoments.Outro, last, end));
        }
        else result.Add(new SongSection(SongMoments.Verses, from, end));
        return result;
    }

    public static int IndexAt(IReadOnlyList<SongSection> sections, double position)
    {
        for (var i = sections.Count - 1; i >= 0; i--)
            if (position >= sections[i].Start) return i;
        return sections.Count > 0 ? 0 : -1;
    }

    /// <summary>
    /// How present an element is right now, 0 to 1. It fades in at the start of its part and is gone by the time
    /// the part ends. Without synced lyrics there are no parts, so everything stays on screen.
    /// </summary>
    public static double Presence(SongMoments moments, IReadOnlyList<SongSection> sections, double position)
    {
        if ((moments & SongMoments.All) == SongMoments.All || sections.Count == 0) return 1;
        var i = IndexAt(sections, position);
        var here = (sections[i].Kind & moments) != 0;
        if (!here) return 0;
        var presence = 1.0;
        if (i > 0 && (sections[i - 1].Kind & moments) == 0)
            presence = Math.Min(presence, (position - sections[i].Start) / FadeSeconds);
        if (i + 1 < sections.Count && (sections[i + 1].Kind & moments) == 0)
            presence = Math.Min(presence, (sections[i].End - position) / FadeSeconds);
        presence = Math.Clamp(presence, 0, 1);
        return presence * presence * (3 - 2 * presence);
    }
}
