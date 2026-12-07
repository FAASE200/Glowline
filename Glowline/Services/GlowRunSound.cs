using System;
using System.Collections.Generic;
using Glowline.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Glowline.Services;

/// <summary>
/// The sounds of Glow Run, made in code when the game opens (no audio files to ship): short
/// chimes for clears, a buzz for a miss, a little arpeggio to start. They play through their own
/// output with the game's volume, which leaves the desktop's volume alone.
/// </summary>
public sealed class GlowRunSound : IDisposable
{
    readonly MixingSampleProvider? _mixer;
    readonly VolumeSampleProvider? _volume;
    readonly WasapiOut? _output;
    readonly Dictionary<RunCue, float[]> _sounds = new();
    readonly int _rate = 48000;

    public GlowRunSound(double volume)
    {
        try
        {
            using (var devices = new MMDeviceEnumerator())
            using (var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                _rate = device.AudioClient.MixFormat.SampleRate;

            _mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(_rate, 1)) { ReadFully = true };
            _volume = new VolumeSampleProvider(_mixer) { Volume = (float)Math.Clamp(volume, 0, 1) };
            _output = new WasapiOut(AudioClientShareMode.Shared, true, 40);
            _output.Init(new MonoToStereoSampleProvider(_volume));
            _output.Play();
        }
        catch (Exception ex)
        {
            Log.Write("glow run sound: " + ex.Message);
            _output?.Dispose();
            _output = null;
        }

        _sounds[RunCue.Start] = Join(Tone(523.25, 0.07, Wave.Square, 0.22), Tone(659.25, 0.07, Wave.Square, 0.22), Tone(783.99, 0.14, Wave.Square, 0.22));
        _sounds[RunCue.Perfect] = Mix(Tone(1318.5, 0.13, Wave.Sine, 0.38), Tone(1975.5, 0.09, Wave.Sine, 0.14));
        _sounds[RunCue.Good] = Tone(987.8, 0.09, Wave.Triangle, 0.32);
        _sounds[RunCue.Miss] = Mix(Sweep(140, 70, 0.2, Wave.Square, 0.24), Noise(0.12, 0.16));
        _sounds[RunCue.LifeBack] = Join(Tone(783.99, 0.07, Wave.Triangle, 0.3), Tone(1046.5, 0.16, Wave.Triangle, 0.3));
        _sounds[RunCue.Over] = Sweep(440, 82, 0.75, Wave.Square, 0.24);
    }

    public bool Available => _output is not null;

    public double Volume
    {
        get => _volume?.Volume ?? 0;
        set
        {
            if (_volume is not null) _volume.Volume = (float)Math.Clamp(value, 0, 1);
        }
    }

    /// <summary>Plays the sound for <paramref name="cue"/>; returns how long it lasts (0 when nothing plays).</summary>
    public double Play(RunCue cue)
    {
        if (_mixer is null || _output is null || Volume < 0.005 || !_sounds.TryGetValue(cue, out var samples)) return 0;
        _mixer.AddMixerInput(new Clip(samples, _mixer.WaveFormat));
        return samples.Length / (double)_rate;
    }

    public void Dispose()
    {
        try
        {
            _output?.Stop();
            _output?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write("glow run sound: " + ex.Message);
        }
    }

    enum Wave { Sine, Square, Triangle }

    static double Oscillator(Wave wave, double phase) => wave switch
    {
        Wave.Square => phase % 1 < 0.5 ? 0.6 : -0.6,
        Wave.Triangle => 4 * Math.Abs(phase % 1 - 0.5) - 1,
        _ => Math.Sin(phase * 2 * Math.PI),
    };

    /// <summary>A short attack and an exponential fall, so nothing clicks.</summary>
    static double Envelope(double t, double length)
    {
        var attack = Math.Min(1, t / 0.004);
        var release = Math.Min(1, (length - t) / 0.01);
        return attack * Math.Max(0, release) * Math.Exp(-3.2 * t / length);
    }

    float[] Tone(double frequency, double seconds, Wave wave, double gain) => Sweep(frequency, frequency, seconds, wave, gain);

    float[] Sweep(double from, double to, double seconds, Wave wave, double gain)
    {
        var count = (int)(seconds * _rate);
        var samples = new float[count];
        var phase = 0.0;
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)_rate;
            var frequency = from * Math.Pow(to / from, t / seconds);
            phase += frequency / _rate;
            samples[i] = (float)(Oscillator(wave, phase) * Envelope(t, seconds) * gain);
        }
        return samples;
    }

    float[] Noise(double seconds, double gain)
    {
        var random = new Random(7);
        var count = (int)(seconds * _rate);
        var samples = new float[count];
        for (var i = 0; i < count; i++)
            samples[i] = (float)((random.NextDouble() * 2 - 1) * Envelope(i / (double)_rate, seconds) * gain);
        return samples;
    }

    static float[] Join(params float[][] parts)
    {
        var total = 0;
        foreach (var part in parts) total += part.Length;
        var joined = new float[total];
        var at = 0;
        foreach (var part in parts)
        {
            part.CopyTo(joined, at);
            at += part.Length;
        }
        return joined;
    }

    static float[] Mix(params float[][] parts)
    {
        var length = 0;
        foreach (var part in parts) length = Math.Max(length, part.Length);
        var mixed = new float[length];
        foreach (var part in parts)
            for (var i = 0; i < part.Length; i++) mixed[i] += part[i];
        return mixed;
    }

    /// <summary>One sound, read once; the mixer drops it when it ends.</summary>
    sealed class Clip : ISampleProvider
    {
        readonly float[] _samples;
        int _position;

        public Clip(float[] samples, WaveFormat format)
        {
            _samples = samples;
            WaveFormat = format;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            var n = Math.Min(count, _samples.Length - _position);
            if (n <= 0) return 0;
            Array.Copy(_samples, _position, buffer, offset, n);
            _position += n;
            return n;
        }
    }
}
