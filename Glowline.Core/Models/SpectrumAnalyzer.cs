namespace Glowline.Models;

/// <summary>
/// Turns a stream of mono samples into a row of log-spaced frequency bands
/// (40 Hz to 16 kHz), each 0 to 1. It has no audio device and no clock, so it
/// can be checked with a plain sine wave.
/// </summary>
public sealed class SpectrumAnalyzer
{
    public const int FftSize = 2048;
    public const int Bands = 96;
    public const double LowHz = 40;
    public const double HighHz = 16000;

    readonly float[] _ring = new float[FftSize];
    readonly double[] _window = new double[FftSize];
    readonly double[] _re = new double[FftSize];
    readonly double[] _im = new double[FftSize];
    readonly double[] _cos = new double[FftSize / 2];
    readonly double[] _sin = new double[FftSize / 2];
    int _pos;

    public SpectrumAnalyzer()
    {
        for (var i = 0; i < FftSize; i++)
            _window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1));
        for (var i = 0; i < FftSize / 2; i++)
        {
            _cos[i] = Math.Cos(-2 * Math.PI * i / FftSize);
            _sin[i] = Math.Sin(-2 * Math.PI * i / FftSize);
        }
    }

    public void Push(float sample)
    {
        _ring[_pos] = float.IsFinite(sample) ? sample : 0;
        _pos = (_pos + 1) & (FftSize - 1);
    }

    public void Clear()
    {
        Array.Clear(_ring);
        _pos = 0;
    }

    /// <summary>Frequency (Hz) at the start of a band.</summary>
    public static double BandEdge(int index) => LowHz * Math.Pow(HighHz / LowHz, (double)index / Bands);

    /// <summary>Fills <paramref name="bands"/> (up to <see cref="Bands"/> values) from the latest samples.</summary>
    public void Compute(int sampleRate, Span<float> bands)
    {
        bands.Clear();
        if (sampleRate < 8000) return;

        for (var i = 0; i < FftSize; i++)
        {
            _re[i] = _ring[(_pos + i) & (FftSize - 1)] * _window[i];
            _im[i] = 0;
        }
        Fft();

        var count = Math.Min(bands.Length, Bands);
        var binHz = (double)sampleRate / FftSize;
        for (var b = 0; b < count; b++)
        {
            var lo = BandEdge(b);
            var hi = BandEdge(b + 1);
            var first = (int)Math.Floor(lo / binHz);
            var last = Math.Max(first + 1, (int)Math.Ceiling(hi / binHz));
            if (first >= FftSize / 2) break;
            last = Math.Min(last, FftSize / 2);
            var peak = 0.0;
            for (var k = Math.Max(1, first); k < last; k++)
            {
                var mag = Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]);
                if (mag > peak) peak = mag;
            }
            // A full-scale sine under a Hann window reads N/4; the tilt keeps highs from vanishing next to bass.
            var amplitude = peak / (FftSize / 4.0);
            var db = 20 * Math.Log10(amplitude + 1e-9);
            var center = Math.Sqrt(lo * hi);
            db += Math.Max(0, 3.0 * Math.Log2(center / 200.0));
            bands[b] = (float)Math.Clamp((db + 90) / 80, 0, 1);
        }
    }

    // In-place radix-2 FFT of _re/_im.
    void Fft()
    {
        var n = FftSize;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (_re[i], _re[j]) = (_re[j], _re[i]);
                (_im[i], _im[j]) = (_im[j], _im[i]);
            }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var half = len >> 1;
            var step = n / len;
            for (var start = 0; start < n; start += len)
            {
                for (var k = 0; k < half; k++)
                {
                    var wr = _cos[k * step];
                    var wi = _sin[k * step];
                    var a = start + k;
                    var b = a + half;
                    var tr = _re[b] * wr - _im[b] * wi;
                    var ti = _re[b] * wi + _im[b] * wr;
                    _re[b] = _re[a] - tr;
                    _im[b] = _im[a] - ti;
                    _re[a] += tr;
                    _im[a] += ti;
                }
            }
        }
    }
}
