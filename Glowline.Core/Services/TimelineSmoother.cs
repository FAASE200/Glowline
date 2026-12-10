using System;

namespace Glowline.Services;

public sealed class TimelineSmoother
{
    const double RawChangeEpsilon = 0.2;
    const double MaxTrustedAgeSeconds = 10;
    /// <summary>A report this many seconds apart from what the whole-second window allows is a jump, not noise.</summary>
    const double WindowSlack = 0.1;
    /// <summary>Whole-number readings in a row that mean the player only reports whole seconds.</summary>
    const int WholeRunsForWindow = 2;
    static readonly TimeSpan SeekGuard = TimeSpan.FromMilliseconds(1500);

    bool _initialized;
    bool _lastPlaying;
    string _signature = "";
    double _lastRaw = double.NaN;
    double _anchorRaw;
    DateTimeOffset _anchorAt;
    DateTimeOffset _seekGuardUntil = DateTimeOffset.MinValue;

    // Players like Apple Music report the position cut down to whole seconds. The reading's own time
    // is exact, so "position minus time" (the clock constant, k) is known to within one second:
    // each report says k lies in [sample, sample + 1). Reports are not exactly one second apart, so
    // the cut-off creeps and, report after report, the intersection of those ranges closes in on k.
    // Taking raw + age (as if the cut-off was zero) instead is up to a second late, and the error
    // creeps and then jumps by a whole second, which moves the lyrics back and forth.
    int _wholeRuns;
    bool _windowValid;
    double _windowLow;
    double _windowHigh;

    public double Update(
        double rawSeconds, bool playing, DateTimeOffset lastUpdated, DateTimeOffset now, string signature)
    {
        rawSeconds = double.IsFinite(rawSeconds) ? Math.Max(0, rawSeconds) : 0;
        var trackChanged = !string.Equals(signature, _signature, StringComparison.Ordinal);
        var playbackChanged = playing != _lastPlaying;
        var rawChanged = !double.IsNaN(_lastRaw) && Math.Abs(rawSeconds - _lastRaw) >= RawChangeEpsilon;

        if (!_initialized || trackChanged || playbackChanged || (rawChanged && now >= _seekGuardUntil))
        {
            _initialized = true;
            _anchorRaw = rawSeconds;
            _anchorAt = playing ? now - TrustedAge(lastUpdated, now) : now;
        }

        TrackWholeSeconds(rawSeconds);
        if (trackChanged || playbackChanged || !playing || _wholeRuns < WholeRunsForWindow) _windowValid = false;
        var inGuard = now < _seekGuardUntil;
        if (playing && !inGuard && _wholeRuns >= WholeRunsForWindow) FeedWindow(rawSeconds, lastUpdated, now);

        _lastRaw = rawSeconds;
        _lastPlaying = playing;
        _signature = signature;

        double position;
        if (playing && _windowValid && !inGuard)
            position = Seconds(now) + (_windowLow + _windowHigh) / 2;
        else if (playing)
            position = _anchorRaw + Math.Max(0, (now - _anchorAt).TotalSeconds);
        else if (inGuard)
            position = _anchorRaw;
        else
            position = rawSeconds;

        return double.IsFinite(position) ? Math.Max(0, position) : 0;
    }

    public void NotifySeek(double targetSeconds, DateTimeOffset now)
    {
        targetSeconds = double.IsFinite(targetSeconds) ? Math.Max(0, targetSeconds) : 0;
        _initialized = true;
        _anchorRaw = targetSeconds;
        _anchorAt = now;
        _lastRaw = targetSeconds;
        _seekGuardUntil = now + SeekGuard;
        _windowValid = false;
        _wholeRuns = 0;
    }

    /// <summary>Counts different whole-second readings in a row: a player with fractions never gets there.</summary>
    void TrackWholeSeconds(double rawSeconds)
    {
        if (Math.Abs(rawSeconds - Math.Round(rawSeconds)) > 1e-6)
            _wholeRuns = 0;
        else if (double.IsNaN(_lastRaw) || rawSeconds != _lastRaw)
            _wholeRuns++;
    }

    void FeedWindow(double rawSeconds, DateTimeOffset lastUpdated, DateTimeOffset now)
    {
        var age = (now - lastUpdated).TotalSeconds;
        // A reading whose time can't be trusted says nothing about the clock.
        if (age < -0.25 || age >= MaxTrustedAgeSeconds) return;

        var sample = rawSeconds - Seconds(lastUpdated);
        if (!_windowValid)
        {
            _windowLow = sample;
            _windowHigh = sample + 1;
            _windowValid = true;
            return;
        }

        var low = Math.Max(_windowLow, sample);
        var high = Math.Min(_windowHigh, sample + 1);
        if (low > high + WindowSlack)
        {
            // Out of step with everything so far: the player jumped, or its clock drifted. Start over.
            _windowLow = sample;
            _windowHigh = sample + 1;
            return;
        }
        // Slack can leave the ends crossed by a hair: keep the range a proper one.
        if (low > high) low = high = (low + high) / 2;
        _windowLow = low;
        _windowHigh = high;
    }

    static double Seconds(DateTimeOffset time) => (time - DateTimeOffset.UnixEpoch).TotalSeconds;

    static TimeSpan TrustedAge(DateTimeOffset lastUpdated, DateTimeOffset now)
    {
        var age = (now - lastUpdated).TotalSeconds;
        return age is > 0.05 and < MaxTrustedAgeSeconds ? TimeSpan.FromSeconds(age) : TimeSpan.Zero;
    }
}
