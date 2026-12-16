using System;
using System.Collections.Generic;
using System.Linq;
using Glowline.Models;

namespace Glowline.Services;

/// <summary>A made-up song for Glowline Director: a design can be edited, and seen in motion, with no music playing.</summary>
public sealed class SampleSong
{
    /// <summary>Where it waits: in the middle of a verse, with lines above and below.</summary>
    public const double Rest = 12.6;

    public TrackInfo Track { get; } = new() { Title = "Song title", Artist = "Artist", Album = "Album", DurationSeconds = 52 };

    public IReadOnlyList<LrcLine> Lines { get; } = new (double At, double Long, string Text)[]
    {
        (3, 3, "This is a sample song"),
        (7, 3.4, "Your lyrics will look like this"),
        (11.5, 3.2, "Line by line and word by word"),
        (15.5, 3.4, "Play your music to see the real ones"),
        (19.5, 2.8, "Here comes the chorus"),
        (23, 3, "Here comes the chorus"),
        (38, 3.2, "And after a long break"),
        (42, 3.4, "The last words of the song"),
    }.Select(l =>
    {
        var words = l.Text.Split(' ');
        return new LrcLine { Time = l.At, Text = l.Text, Words = words.Select((w, i) => new LrcWord { Time = l.At + l.Long * i / words.Length, Text = w }).ToList() };
    }).ToList();

    double _from = Rest;
    DateTimeOffset _since = DateTimeOffset.Now;

    public bool Playing { get; private set; }

    /// <summary>It starts again when it ends.</summary>
    public double Position(DateTimeOffset now) => Playing ? (_from + Math.Max(0, (now - _since).TotalSeconds)) % Track.DurationSeconds!.Value : _from;

    public void Play(bool playing, double? from = null)
    {
        var now = DateTimeOffset.Now;
        (_from, _since, Playing) = (from ?? Position(now), now, playing);
    }

    internal SessionSnapshot Snapshot()
    {
        var now = DateTimeOffset.Now;
        return new() { Track = Track, DurationSeconds = Track.DurationSeconds, PositionSeconds = Position(now), IsPlaying = Playing, PlaybackStatus = Playing ? "Playing" : "Paused", CapturedAt = now };
    }
}
