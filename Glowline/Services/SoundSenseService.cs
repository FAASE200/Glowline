using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Glowline.Localization;
using Glowline.Models;
using NAudio.Wave;

namespace Glowline.Services;

public sealed class SoundSenseService : IDisposable
{
    const int HistoryHz = TempoEstimator.Rate;
    static readonly bool SoundLog = Environment.GetEnvironmentVariable("GLOWLINE_SOUND_LOG") == "1";

    readonly object _gate = new();
    // Tempo from the onsets of the last 8 s, re-estimated every second.
    readonly TempoEstimator _tempo = new();

    WasapiLoopbackCapture? _capture;
    bool _enabled;
    bool _disposed;
    volatile bool _disposedFlag;
    long _lastStartAttempt;
    long _lastSignalAt;
    long _lastBeatAt;
    long _lastBpmAt;

    float _fastBass;
    float _slowBass;
    float _bpm;
    double _lp1;
    double _lp2;
    double _bassAlpha;
    double _bandLow;
    double _bandMid;
    double _bandLowAlpha;
    double _bandMidAlpha;
    float _bassLevel;
    float _midLevel;
    float _trebleLevel;
    float _energyLevel;
    float _bassPeak;
    float _midPeak;
    float _treblePeak;
    float _energyPeak;
    // One reading is exactly 10 ms of audio, even when the device hands over buffers of other sizes.
    double _accSum;
    double _accBass;
    double _accMid;
    double _accTreble;
    int _accCount;
    int _sampleRate;
    int _channels;
    int _bytesPerSample;
    int _chunkFrames;
    bool _floatFormat;
    string? _deviceErrorKey;
    long _diagAt;
    int _diagBeats;
    float _diagMaxRatio;
    readonly SpectrumAnalyzer _spectrum = new();
    readonly float[] _rawBands = new float[SpectrumAnalyzer.Bands];
    readonly float[] _bands = new float[SpectrumAnalyzer.Bands];
    long _lastFftAt;
    long _bandsWantedAt;

    public double Bpm
    {
        get
        {
            lock (_gate)
            {
                if (!_enabled || !HasSignalLocked()) return 0;
                return _bpm;
            }
        }
    }

    public string Status
    {
        get
        {
            lock (_gate)
            {
                if (_disposed || !_enabled) return Loc.T("SenseDisabled");
                if (_capture is null)
                    return _deviceErrorKey is { } key ? Loc.T(key) : Loc.T("SenseStarting");
                if (!HasSignalLocked()) return Loc.T("SenseWaitingAudio");
                if (_bpm < 20) return Loc.T("SenseDetectingBpm");
                return Loc.T("SenseBeatActive");
            }
        }
    }

    public float Beat
    {
        get
        {
            if (_disposedFlag) return 0;
            lock (_gate) if (!_enabled || _bpm < 20 || !HasSignalLocked()) return 0;
            var last = Interlocked.Read(ref _lastBeatAt);
            if (last == 0) return 0;
            var ms = (Stopwatch.GetTimestamp() - last) * 1000.0 / Stopwatch.Frequency;
            if (ms < 0 || ms > 1400) return 0;
            return (float)Math.Exp(-ms / 170.0);
        }
    }

    /// <summary>Seconds since the last beat heard, or infinity when there is no beat to follow.</summary>
    public double SecondsSinceBeat
    {
        get
        {
            if (_disposedFlag) return double.PositiveInfinity;
            lock (_gate) if (!_enabled || _bpm < 20 || !HasSignalLocked()) return double.PositiveInfinity;
            var last = Interlocked.Read(ref _lastBeatAt);
            if (last == 0) return double.PositiveInfinity;
            return (Stopwatch.GetTimestamp() - last) / (double)Stopwatch.Frequency;
        }
    }

    public float BassLevel
    {
        get
        {
            if (_disposedFlag) return 0;
            lock (_gate) return _enabled && HasSignalLocked() ? _bassLevel : 0;
        }
    }

    public float MidLevel
    {
        get
        {
            if (_disposedFlag) return 0;
            lock (_gate) return _enabled && HasSignalLocked() ? _midLevel : 0;
        }
    }

    public float TrebleLevel
    {
        get
        {
            if (_disposedFlag) return 0;
            lock (_gate) return _enabled && HasSignalLocked() ? _trebleLevel : 0;
        }
    }

    public float EnergyLevel
    {
        get
        {
            if (_disposedFlag) return 0;
            lock (_gate) return _enabled && HasSignalLocked() ? _energyLevel : 0;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed) return;
        if (enabled)
        {
            lock (_gate)
            {
                _enabled = true;
                _deviceErrorKey = null;
            }
            EnsureStarted();
            return;
        }

        lock (_gate) _enabled = false;
        StopCapture();
        lock (_gate)
        {
            ResetAnalyzerLocked();
            _deviceErrorKey = null;
        }
    }

    public void EnsureStarted()
    {
        if (_disposed) return;
        lock (_gate) if (!_enabled || _capture is not null) return;

        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref _lastStartAttempt);
        if (last != 0 && now - last < Stopwatch.Frequency * 3) return;
        Interlocked.Exchange(ref _lastStartAttempt, now);

        lock (_gate)
        {
            if (_disposed || !_enabled || _capture is not null) return;
            try
            {
                var capture = new WasapiLoopbackCapture();
                var format = capture.WaveFormat;
                _sampleRate = Math.Max(8000, format.SampleRate);
                _channels = Math.Max(1, format.Channels);
                _bytesPerSample = Math.Max(1, format.BitsPerSample / 8);
                _floatFormat = format.Encoding == WaveFormatEncoding.IeeeFloat;
                _chunkFrames = Math.Max(64, _sampleRate / HistoryHz);
                _bassAlpha = 1 - Math.Exp(-2 * Math.PI * 120.0 / _sampleRate);
                _bandLowAlpha = 1 - Math.Exp(-2 * Math.PI * 180.0 / _sampleRate);
                _bandMidAlpha = 1 - Math.Exp(-2 * Math.PI * 2600.0 / _sampleRate);
                capture.DataAvailable += OnDataAvailable;
                capture.RecordingStopped += OnRecordingStopped;
                _capture = capture;
                capture.StartRecording();
                _deviceErrorKey = null;
                ResetAnalyzerLocked();
                Log.Write($"SoundSense: capture started ({_sampleRate} Hz, {_channels} ch, {format.BitsPerSample} bits)");
            }
            catch (Exception ex)
            {
                _capture = null;
                _deviceErrorKey = "SenseNoDevice";
                ResetAnalyzerLocked();
                Log.Write("SoundSense: " + ex.Message);
            }
        }
    }

    void StopCapture()
    {
        WasapiLoopbackCapture? capture;
        lock (_gate)
        {
            capture = _capture;
            _capture = null;
        }
        if (capture is null) return;
        try { capture.StopRecording(); } catch { }
        try
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            capture.Dispose();
        }
        catch { }
    }

    void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _capture)) return;
            _capture = null;
            _deviceErrorKey = e.Exception is null ? "SenseCaptureStopped" : "SenseNoDevice";
            ResetAnalyzerLocked();
        }
        if (!_disposed && Volatile.Read(ref _enabled))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                EnsureStarted();
            });
        }
    }

    void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || _channels <= 0 || _bytesPerSample <= 0) return;
        var frameBytes = _bytesPerSample * _channels;
        var frames = e.BytesRecorded / frameBytes;
        if (frames <= 0) return;

        var buffer = e.Buffer;
        for (var frame = 0; frame < frames; frame++)
        {
            double sample = 0;
            for (var ch = 0; ch < _channels; ch++)
                sample += ReadSample(buffer, (frame * _channels + ch) * _bytesPerSample);
            sample /= _channels;
            _spectrum.Push((float)sample);
            _accSum += sample * sample;
            _lp1 += (sample - _lp1) * _bassAlpha;
            _lp2 += (_lp1 - _lp2) * _bassAlpha;
            _accBass += _lp2 * _lp2;
            _bandLow += (sample - _bandLow) * _bandLowAlpha;
            _bandMid += (sample - _bandMid) * _bandMidAlpha;
            var mid = _bandMid - _bandLow;
            var treble = sample - _bandMid;
            _accMid += mid * mid;
            _accTreble += treble * treble;
            if (++_accCount < _chunkFrames) continue;
            var count = (double)_accCount;
            ProcessChunk((float)Math.Sqrt(_accSum / count), (float)Math.Sqrt(_accBass / count),
                (float)Math.Sqrt(_accMid / count), (float)Math.Sqrt(_accTreble / count));
            _accSum = _accBass = _accMid = _accTreble = 0;
            _accCount = 0;
        }
        UpdateSpectrum();
    }

    void UpdateSpectrum()
    {
        var now = Stopwatch.GetTimestamp();
        if (now - _lastFftAt < Stopwatch.Frequency / 70) return;
        // Only a spectrum looks at the bands; without one there is nothing to work out.
        if (now - Volatile.Read(ref _bandsWantedAt) > Stopwatch.Frequency) return;
        _lastFftAt = now;
        _spectrum.Compute(_sampleRate, _rawBands);
        lock (_gate)
        {
            if (!_enabled) return;
            for (var i = 0; i < _bands.Length; i++)
            {
                var target = _rawBands[i];
                var current = _bands[i];
                _bands[i] = current + (target - current) * (target > current ? 0.6f : 0.16f);
            }
        }
    }

    /// <summary>Copies the current frequency bands (0..1, low to high). Returns how many were written; 0 when nothing is playing.</summary>
    public int CopyBands(Span<float> destination)
    {
        Volatile.Write(ref _bandsWantedAt, Stopwatch.GetTimestamp());
        if (_disposedFlag)
        {
            destination.Clear();
            return 0;
        }
        lock (_gate)
        {
            if (!_enabled || !HasSignalLocked())
            {
                destination.Clear();
                return 0;
            }
            var count = Math.Min(destination.Length, _bands.Length);
            _bands.AsSpan(0, count).CopyTo(destination);
            destination[count..].Clear();
            return count;
        }
    }

    /// <summary>The music right now, in the form the scene's reactions read it.</summary>
    public AudioFrame Frame(double time) => new(BassLevel, MidLevel, TrebleLevel, EnergyLevel, Beat, Bpm, time);

    double ReadSample(byte[] buffer, int index)
    {
        if (index < 0 || index + _bytesPerSample > buffer.Length) return 0;
        if (_floatFormat && _bytesPerSample >= 4)
            return BitConverter.ToSingle(buffer, index);
        if (_bytesPerSample == 2)
            return BitConverter.ToInt16(buffer, index) / 32768.0;
        if (_bytesPerSample == 3)
        {
            var v = buffer[index] | (buffer[index + 1] << 8) | (buffer[index + 2] << 16);
            if ((v & 0x800000) != 0) v |= ~0xFFFFFF;
            return v / 8388608.0;
        }
        if (_bytesPerSample >= 4)
            return BitConverter.ToInt32(buffer, index) / 2147483648.0;
        return 0;
    }

    void ProcessChunk(float rms, float bassRms, float midRms, float trebleRms)
    {
        var now = Stopwatch.GetTimestamp();

        lock (_gate)
        {
            if (!_enabled) return;

            if (rms > 0.0015f) Interlocked.Exchange(ref _lastSignalAt, now);

            UpdateVisualBandsLocked(rms, bassRms, midRms, trebleRms);

            // Beats are measured on the bass channel (~120 Hz low-pass),
            // so a voice doesn't trigger the glow as if it were a hit.
            _fastBass += (bassRms - _fastBass) * 0.5f;
            _slowBass += (bassRms - _slowBass) * 0.012f;
            if (_slowBass <= 0f) _slowBass = bassRms;

            var minGap = _bpm >= 20 ? 60000.0 / _bpm * 0.55 : 140.0;
            var sinceBeat = (now - Interlocked.Read(ref _lastBeatAt)) * 1000.0 / Stopwatch.Frequency;
            if (_tempo.Seconds >= 2 &&
                _fastBass > _slowBass * 1.35f && _fastBass > 0.0025f && _slowBass > 0.0005f &&
                sinceBeat > minGap)
            {
                Interlocked.Exchange(ref _lastBeatAt, now);
                _diagBeats++;
            }

            if (SoundLog)
            {
                var ratio = _slowBass > 1e-6f ? _fastBass / _slowBass : 0;
                if (ratio > _diagMaxRatio) _diagMaxRatio = ratio;
                if (_diagAt == 0) _diagAt = now;
                if (now - _diagAt >= Stopwatch.Frequency * 5)
                {
                    Log.Write($"SoundSense: {_diagBeats} beats/5s, ratio max {_diagMaxRatio:F2}, bass {_fastBass:F4}");
                    _diagAt = now;
                    _diagBeats = 0;
                    _diagMaxRatio = 0;
                }
            }

            _tempo.Push(rms, bassRms);
            if (now - _lastBpmAt >= Stopwatch.Frequency)
            {
                _lastBpmAt = now;
                if (_tempo.Update())
                {
                    _bpm = (float)_tempo.Bpm;
                    Log.Write($"SoundSense: {_bpm:F1} BPM (confidence {_tempo.Confidence:F2})");
                }
            }
        }
    }

    void UpdateVisualBandsLocked(float rms, float bassRms, float midRms, float trebleRms)
    {
        // Slow per-band auto-gain: the visualizer gets 0..1 levels relative
        // to the recent peak, not absolute amplitudes that change with the volume.
        _bassPeak = Math.Max(bassRms, _bassPeak * 0.9985f);
        _midPeak = Math.Max(midRms, _midPeak * 0.9985f);
        _treblePeak = Math.Max(trebleRms, _treblePeak * 0.9985f);
        _energyPeak = Math.Max(rms, _energyPeak * 0.9985f);

        var bass = NormalizeBand(bassRms, _bassPeak);
        var mid = NormalizeBand(midRms, _midPeak);
        var treble = NormalizeBand(trebleRms, _treblePeak);
        var energy = NormalizeBand(rms, _energyPeak);

        _bassLevel = SmoothLevel(_bassLevel, bass);
        _midLevel = SmoothLevel(_midLevel, mid);
        _trebleLevel = SmoothLevel(_trebleLevel, treble);
        _energyLevel = SmoothLevel(_energyLevel, energy);
    }

    static float NormalizeBand(float value, float peak)
    {
        if (peak < 0.00035f) return 0;
        var ratio = Math.Clamp(value / peak, 0f, 1f);
        return (float)Math.Pow(ratio, 0.62);
    }

    static float SmoothLevel(float current, float target) =>
        current + (target - current) * (target > current ? 0.38f : 0.075f);

    bool HasSignalLocked()
    {
        var last = Interlocked.Read(ref _lastSignalAt);
        if (last == 0) return false;
        return (Stopwatch.GetTimestamp() - last) < Stopwatch.Frequency * 2;
    }

    void ResetAnalyzerLocked()
    {
        _fastBass = 0;
        _slowBass = 0;
        _lp1 = 0;
        _lp2 = 0;
        _bandLow = 0;
        _bandMid = 0;
        _bpm = 0;
        _bassLevel = 0;
        _midLevel = 0;
        _trebleLevel = 0;
        _energyLevel = 0;
        _bassPeak = 0;
        _midPeak = 0;
        _treblePeak = 0;
        _energyPeak = 0;
        _diagAt = 0;
        _diagBeats = 0;
        _diagMaxRatio = 0;
        _accSum = _accBass = _accMid = _accTreble = 0;
        _accCount = 0;
        _tempo.Reset();
        _lastBpmAt = 0;
        Interlocked.Exchange(ref _lastSignalAt, 0);
        Interlocked.Exchange(ref _lastBeatAt, 0);
        Array.Clear(_bands);
        _spectrum.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _disposedFlag = true;
        lock (_gate) _enabled = false;
        StopCapture();
        lock (_gate) ResetAnalyzerLocked();
    }
}
