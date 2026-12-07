namespace Glowline.Models;

/// <summary>
/// Finds the tempo of the music from a stream of 10 ms loudness readings. It looks at
/// how the sound rises (onsets), not at the loudness itself, so a held note or a loud
/// chorus doesn't pass for a beat. It has no audio device and no clock, so it can be
/// checked with a synthetic click track.
/// </summary>
public sealed class TempoEstimator
{
    /// <summary>Readings per second.</summary>
    public const int Rate = 100;
    public const double MinBpm = 60;
    public const double MaxBpm = 200;

    const double SameTempo = 0.04;
    const double MinConfidence = 0.08;
    const double FoldLow = 75;
    const double FoldHigh = 165;

    readonly int _size;
    readonly float[] _onsets;
    readonly double[] _scratch;
    readonly double[] _acf;
    int _index;
    int _count;
    double _previousLevel;
    bool _hasPrevious;
    double _candidate;
    int _candidateVotes;

    public TempoEstimator(double seconds = 8)
    {
        _size = Math.Max(Rate * 3, (int)(seconds * Rate));
        _onsets = new float[_size];
        _scratch = new double[_size];
        _acf = new double[LagFor(MinBpm) * 2 + 2];
    }

    /// <summary>The settled tempo, 0 until one is found.</summary>
    public double Bpm { get; private set; }

    /// <summary>How clearly the last estimate stood out (0 to 1).</summary>
    public double Confidence { get; private set; }

    /// <summary>Seconds of music heard so far (up to the window length).</summary>
    public double Seconds => (double)_count / Rate;

    static int LagFor(double bpm) => (int)Math.Round(60.0 * Rate / bpm);

    /// <summary>Adds one 10 ms reading: the overall loudness and the bass loudness (RMS).</summary>
    public void Push(double energy, double bass)
    {
        // Bass carries the kick; the rest adds snares and hats. Log so a quiet song beats like a loud one.
        var level = Math.Log(1e-5 + energy * 0.3 + bass * 0.7);
        var onset = _hasPrevious ? Math.Max(0, level - _previousLevel) : 0;
        _previousLevel = level;
        _hasPrevious = true;
        _onsets[_index] = (float)onset;
        _index = (_index + 1) % _size;
        if (_count < _size) _count++;
    }

    public void Reset()
    {
        Array.Clear(_onsets);
        _index = 0;
        _count = 0;
        _hasPrevious = false;
        _candidate = 0;
        _candidateVotes = 0;
        Bpm = 0;
        Confidence = 0;
    }

    /// <summary>Estimates the tempo from what was heard. Returns true when <see cref="Bpm"/> changed.</summary>
    public bool Update()
    {
        var maxLag = LagFor(MinBpm);
        var minLag = LagFor(MaxBpm);
        var n = _count;
        if (n < maxLag * 2 + Rate) return false;

        var x = _scratch;
        var mean = 0.0;
        for (var i = 0; i < n; i++)
        {
            x[i] = _onsets[(_index - n + i + _size * 2) % _size];
            mean += x[i];
        }
        mean /= n;
        var zero = 0.0;
        for (var i = 0; i < n; i++)
        {
            x[i] -= mean;
            zero += x[i] * x[i];
        }
        if (zero < 1e-12) return false;
        zero /= n;

        var top = Math.Min(_acf.Length - 1, n - Rate);
        for (var lag = minLag; lag <= top; lag++)
        {
            double acc = 0;
            for (var i = lag; i < n; i++) acc += x[i] * x[i - lag];
            _acf[lag] = acc / (n - lag);
        }

        // Score each tempo by its own period plus twice that period (a true beat repeats),
        // weighted toward common tempos so a song isn't read at half or double speed.
        var best = double.MinValue;
        var bestLag = 0;
        for (var lag = minLag; lag <= maxLag; lag++)
        {
            var score = Score(lag, top);
            if (score > best)
            {
                best = score;
                bestLag = lag;
            }
        }
        if (bestLag == 0) return false;

        Confidence = Math.Clamp(_acf[bestLag] / zero, 0, 1);
        if (Confidence < MinConfidence) return false;

        // Parabolic fit around the peak: tempo between two whole lags.
        var fine = (double)bestLag;
        if (bestLag > minLag && bestLag < maxLag)
        {
            var a = Score(bestLag - 1, top);
            var b = best;
            var c = Score(bestLag + 1, top);
            var curve = a - 2 * b + c;
            if (curve < 0) fine += Math.Clamp(0.5 * (a - c) / curve, -0.5, 0.5);
        }
        // Read in the range most music is felt in: a 170 BPM song pulses on every other beat
        // (85), a 64 BPM ballad on every half beat (128). Both stay in step with the music.
        var bpm = 60.0 * Rate / fine;
        while (bpm < FoldLow) bpm *= 2;
        while (bpm > FoldHigh) bpm /= 2;
        return Settle(bpm);
    }

    double Score(int lag, int top)
    {
        var score = _acf[lag];
        if (lag * 2 <= top) score += 0.5 * _acf[lag * 2];
        var bpm = 60.0 * Rate / lag;
        var octaves = Math.Log2(bpm / 120.0);
        return score * Math.Exp(-0.5 * octaves * octaves / 0.8);
    }

    static bool Near(double a, double b) => Math.Abs(a - b) <= b * SameTempo;

    bool Settle(double bpm)
    {
        if (Bpm <= 0)
        {
            Bpm = bpm;
            return true;
        }
        if (Near(bpm, Bpm))
        {
            _candidateVotes = 0;
            var next = Bpm * 0.7 + bpm * 0.3;
            var changed = Math.Abs(next - Bpm) > 0.05;
            Bpm = next;
            return changed;
        }
        // Half or double the settled tempo is the same song read differently: keep it.
        if (Near(bpm * 2, Bpm) || Near(bpm / 2, Bpm)) return false;

        // A real tempo change has to be heard twice in a row before the tempo moves.
        if (_candidateVotes > 0 && Near(bpm, _candidate))
        {
            _candidateVotes++;
            _candidate = _candidate * 0.5 + bpm * 0.5;
        }
        else
        {
            _candidate = bpm;
            _candidateVotes = 1;
        }
        if (_candidateVotes < 2) return false;
        Bpm = _candidate;
        _candidateVotes = 0;
        return true;
    }
}
