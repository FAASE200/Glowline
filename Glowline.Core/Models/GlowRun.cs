using System;
using System.Collections.Generic;

namespace Glowline.Models;

/// <summary>The four kinds of obstacle on the road; a double obstacle combines two of them.</summary>
[Flags]
public enum RunObstacle
{
    None = 0,
    /// <summary>A raised block: Up.</summary>
    Step = 1,
    /// <summary>A hole in the line: Down.</summary>
    Gap = 2,
    /// <summary>A ring the line turns around: Left.</summary>
    Spin = 4,
    /// <summary>A stretch of waves: Right.</summary>
    Ripple = 8,
}

public enum RunJudgement { None, Perfect, Good, Miss }

public enum RunPhase { Ready, Playing, Over }

/// <summary>One obstacle, due at <see cref="Time"/> (seconds on the game clock).</summary>
public sealed class RunHazard
{
    public double Time { get; init; }
    public RunObstacle Kind { get; init; }
    public RunObstacle Pressed { get; set; }
    public RunJudgement Result { get; set; }
    public double ResultAt { get; set; }
    /// <summary>The loudness when it was placed (0..1), so the road can draw louder parts bigger.</summary>
    public double Strength { get; init; }
}

/// <summary>What the music is doing right now, as SoundSense hears it.</summary>
public readonly record struct RunMusic(double Bpm, double SecondsSinceBeat, double Bass, double Mid, double Treble, double Energy)
{
    public static RunMusic Silent => new(0, double.PositiveInfinity, 0, 0, 0, 0);
    public bool HasBeat => Bpm >= 40 && Bpm <= 240;
}

/// <summary>
/// The Glow Run easter egg: a line runs to the left; obstacles are placed on the coming beats of
/// the music that is playing, chosen by what sounds loudest (bass, voices, highs), and are cleared
/// by pressing their key as they reach the runner. A miss costs one of the five bars of the
/// runner; clearing eight in a row gives one back. With no music it keeps a steady practice beat.
/// </summary>
public sealed class GlowRun
{
    /// <summary>How long an obstacle is on screen before it reaches the runner.</summary>
    public const double LeadSeconds = 2.2;
    public const double PerfectWindow = 0.07;
    public const double GoodWindow = 0.16;
    public const int MaxHealth = 5;
    public const int StreakForHealth = 8;
    public const double PracticeBpm = 96;

    readonly List<RunHazard> _hazards = new();
    readonly Random _random;
    double _nextBeat = double.NaN;
    double _lastPlaced = double.NegativeInfinity;
    double _period = 60 / PracticeBpm;
    int _placedSinceDouble;

    public GlowRun(int seed = 0) => _random = seed == 0 ? new Random() : new Random(seed);

    public RunPhase Phase { get; private set; } = RunPhase.Ready;
    public IReadOnlyList<RunHazard> Hazards => _hazards;
    public int Health { get; private set; } = MaxHealth;
    public int Score { get; private set; }
    public int Combo { get; private set; }
    public int BestCombo { get; private set; }
    public int Cleared { get; private set; }
    public int Missed { get; private set; }
    /// <summary>True while the beat comes from the music; false on the practice beat.</summary>
    public bool FollowingMusic { get; private set; }
    public double Bpm => 60 / _period;
    /// <summary>The last judgement and when it happened, for the feedback under the runner.</summary>
    public RunJudgement LastJudgement { get; private set; }
    public double LastJudgementAt { get; private set; } = double.NegativeInfinity;
    public double StartedAt { get; private set; }
    public double EndedAt { get; private set; }

    public void Start(double now)
    {
        _hazards.Clear();
        Health = MaxHealth;
        Score = Combo = BestCombo = Cleared = Missed = 0;
        LastJudgement = RunJudgement.None;
        LastJudgementAt = double.NegativeInfinity;
        _nextBeat = double.NaN;
        _lastPlaced = double.NegativeInfinity;
        _placedSinceDouble = 0;
        StartedAt = now;
        Phase = RunPhase.Playing;
    }

    /// <summary>Moves the game to <paramref name="now"/>: places the coming obstacles and misses the ones gone by.</summary>
    public void Update(double now, RunMusic music)
    {
        if (Phase != RunPhase.Playing) return;
        FollowBeat(now, music);

        // The first obstacles come after a short run-up, never at once.
        var earliest = StartedAt + 1.6;
        while (_nextBeat <= now + LeadSeconds)
        {
            if (_nextBeat >= earliest) Place(_nextBeat, music);
            _nextBeat += _period;
        }

        foreach (var hazard in _hazards)
        {
            if (hazard.Result != RunJudgement.None || now <= hazard.Time + GoodWindow) continue;
            Judge(hazard, RunJudgement.Miss, hazard.Time + GoodWindow);
            if (Phase != RunPhase.Playing) return;
        }

        _hazards.RemoveAll(h => h.Result != RunJudgement.None && now - h.ResultAt > 1.5);
    }

    /// <summary>A key went down. Returns the obstacle it was for, if any.</summary>
    public RunHazard? Press(RunObstacle key, double now)
    {
        if (Phase != RunPhase.Playing || key == RunObstacle.None) return null;
        RunHazard? target = null;
        foreach (var hazard in _hazards)
        {
            if (hazard.Result != RunJudgement.None) continue;
            if (Math.Abs(now - hazard.Time) > GoodWindow) continue;
            if (target is null || Math.Abs(now - hazard.Time) < Math.Abs(now - target.Time)) target = hazard;
        }
        // A key with nothing to clear does no harm: only the obstacles decide.
        if (target is null) return null;

        if ((target.Kind & key) == 0)
        {
            Judge(target, RunJudgement.Miss, now);
            return target;
        }
        target.Pressed |= key;
        if (target.Pressed == target.Kind)
        {
            var off = Math.Abs(now - target.Time);
            Judge(target, off <= PerfectWindow ? RunJudgement.Perfect : RunJudgement.Good, now);
        }
        return target;
    }

    void Judge(RunHazard hazard, RunJudgement result, double now)
    {
        hazard.Result = result;
        hazard.ResultAt = now;
        LastJudgement = result;
        LastJudgementAt = now;
        if (result == RunJudgement.Miss)
        {
            Combo = 0;
            Missed++;
            Health--;
            if (Health <= 0)
            {
                Health = 0;
                Phase = RunPhase.Over;
                EndedAt = now;
            }
            return;
        }

        Cleared++;
        Combo++;
        BestCombo = Math.Max(BestCombo, Combo);
        var points = result == RunJudgement.Perfect ? 100 : 50;
        if ((hazard.Kind & (hazard.Kind - 1)) != 0) points *= 2;
        Score += points * (10 + Math.Min(Combo, 40)) / 10;
        if (Combo % StreakForHealth == 0 && Health < MaxHealth) Health++;
    }

    /// <summary>Keeps the coming beats on the music's beat, or on the practice beat when there is none.</summary>
    void FollowBeat(double now, RunMusic music)
    {
        FollowingMusic = music.HasBeat;
        var period = music.HasBeat ? 60 / music.Bpm : 60 / PracticeBpm;
        // Fast songs get an obstacle every other beat, so there is time to read them.
        while (period < 0.36) period *= 2;
        _period = period;

        if (double.IsNaN(_nextBeat))
        {
            _nextBeat = now + LeadSeconds;
        }
        if (!music.HasBeat || double.IsInfinity(music.SecondsSinceBeat) || music.SecondsSinceBeat > 2) return;

        // Where the beat grid says the next unplaced beat should be, from the last beat heard.
        var lastBeat = now - music.SecondsSinceBeat;
        var steps = Math.Ceiling((_nextBeat - lastBeat) / period);
        var onGrid = lastBeat + steps * period;
        var shift = onGrid - _nextBeat;
        if (shift > period / 2) shift -= period;
        if (shift < -period / 2) shift += period;
        // Small corrections only, so a stray hit can't throw the road off.
        _nextBeat += Math.Clamp(shift * 0.5, -0.06, 0.06);
        if (_nextBeat < _lastPlaced + 0.3) _nextBeat = _lastPlaced + 0.3;
    }

    void Place(double time, RunMusic music)
    {
        var energy = music.HasBeat ? Math.Clamp(music.Energy, 0, 1) : 0.45;
        var elapsed = time - StartedAt;
        // Quiet parts leave room to breathe; loud parts fill the road. It gets busier over the first minute.
        var ramp = Math.Clamp(elapsed / 60, 0, 1);
        var chance = 0.35 + 0.45 * energy + 0.15 * ramp;
        var gap = time - _lastPlaced;
        if (gap < _period * 0.99) return;
        if (gap < _period * 1.99 && _random.NextDouble() > chance * 0.6) return;
        if (_random.NextDouble() > chance && gap < _period * 3.99) return;

        var kind = KindFor(music);
        _placedSinceDouble++;
        if (energy > 0.55 && elapsed > 20 && _placedSinceDouble > 5 && _random.NextDouble() < 0.12 + 0.2 * ramp)
        {
            var second = KindFor(music, kind);
            if (second != kind)
            {
                kind |= second;
                _placedSinceDouble = 0;
            }
        }

        _hazards.Add(new RunHazard { Time = time, Kind = kind, Strength = energy });
        _lastPlaced = time;
    }

    /// <summary>Bass puts steps and gaps on the road, voices put spins, the highs put ripples.</summary>
    RunObstacle KindFor(RunMusic music, RunObstacle not = RunObstacle.None)
    {
        Span<double> weight = stackalloc double[4];
        var total = music.Bass + music.Mid + music.Treble;
        if (!music.HasBeat || total < 1e-3)
        {
            weight[0] = weight[1] = weight[2] = weight[3] = 1;
        }
        else
        {
            weight[0] = 0.15 + music.Bass / total;
            weight[1] = 0.15 + music.Bass / total * 0.8;
            weight[2] = 0.15 + music.Mid / total;
            weight[3] = 0.15 + music.Treble / total;
        }
        for (var i = 0; i < 4; i++)
            if (((RunObstacle)(1 << i) & not) != 0) weight[i] = 0;
        var sum = weight[0] + weight[1] + weight[2] + weight[3];
        var pick = _random.NextDouble() * sum;
        for (var i = 0; i < 4; i++)
        {
            pick -= weight[i];
            if (pick <= 0) return (RunObstacle)(1 << i);
        }
        return not == RunObstacle.Ripple ? RunObstacle.Step : RunObstacle.Ripple;
    }

    /// <summary>For tests and the snapshot: puts an obstacle on the road at a given time.</summary>
    public void AddForTest(double time, RunObstacle kind) =>
        _hazards.Add(new RunHazard { Time = time, Kind = kind, Strength = 0.5 });
}
