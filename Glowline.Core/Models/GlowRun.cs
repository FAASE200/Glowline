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
    /// <summary>A stretch of zigzag: Right.</summary>
    Ripple = 8,
}

public enum RunJudgement { None, Perfect, Good, Miss }

public enum RunPhase { Ready, Playing, Over }

/// <summary>Something the game wants heard: the window plays a sound for each.</summary>
public enum RunCue { Start, Perfect, Good, Miss, LifeBack, Over }

/// <summary>One obstacle, due at <see cref="Time"/> (seconds on the game clock).</summary>
public sealed class RunHazard
{
    public double Time { get; init; }
    public RunObstacle Kind { get; set; }
    public RunObstacle Pressed { get; set; }
    public RunJudgement Result { get; set; }
    public double ResultAt { get; set; }
    /// <summary>How loud the sound that made it was (0..1): louder sounds make bigger obstacles.</summary>
    public double Strength { get; init; }
    /// <summary>When the sound that made it was heard.</summary>
    public double HeardAt { get; init; }
}

/// <summary>What the desktop's sound is doing right now, as SoundSense hears it.</summary>
public readonly record struct RunMusic(double Bpm, double SecondsSinceBeat, double Bass, double Mid, double Treble, double Energy)
{
    public static RunMusic Silent => new(0, double.PositiveInfinity, 0, 0, 0, 0);
    public bool HasBeat => Bpm >= 40 && Bpm <= 240;
    public bool HasBeatTime => HasBeat && SecondsSinceBeat >= 0 && SecondsSinceBeat < 2;
}

/// <summary>
/// Glow Run, the easter egg behind the quick menu's logo. The road is made live from the sound
/// on the desktop: every hit that is heard (a beat in the bass, a voice coming in, a sharp high)
/// becomes an obstacle at the right edge, which reaches the runner <see cref="Lead"/> later,
/// on the beat. The faster the song, the faster the road scrolls (<see cref="Lead"/> is a fixed number of
/// beats, not a fixed time). Bass makes steps and gaps, voices make spins, highs make zigzags; quiet passages
/// leave the road empty. Each kind has its key; double obstacles take two keys at once. A miss
/// costs a life, eight clears in a row give one back. With nothing playing, a practice beat runs.
/// </summary>
public sealed class GlowRun
{
    /// <summary>How long an obstacle is on screen before it reaches the runner until the song's tempo is known.</summary>
    public const double LeadSeconds = 2.2;
    /// <summary>The road is this many beats long: an obstacle is on screen for this many beats before it arrives.</summary>
    public const double BeatsAhead = 4;
    public const double MinLead = 1.5;
    public const double MaxLead = 3.2;
    /// <summary>
    /// A key pressed in time is judged by when it went down, but the game only learns of it a moment
    /// later: an obstacle is given this much extra time before it counts as missed.
    /// </summary>
    public const double MissGrace = 0.06;
    public const double PerfectWindow = 0.07;
    public const double GoodWindow = 0.16;
    public const int MaxHealth = 5;
    public const int StreakForHealth = 8;
    public const double PracticeBpm = 96;
    /// <summary>Obstacles are never closer than this, so each one can be read and answered.</summary>
    public const double MinSpacing = 0.34;
    const double RunUp = 1.6;

    readonly List<RunHazard> _hazards = new();
    readonly List<RunCue> _cues = new();
    readonly Random _random;
    // Mid and treble: a slow average to compare each reading with, the previous reading, the last hit.
    readonly double[] _slow = new double[3];
    readonly double[] _previous = new double[3];
    readonly double[] _lastHit = { double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity };
    double _lastUpdate = double.NaN;
    double _lastSinceBeat = double.PositiveInfinity;
    double _lastHeard = double.NegativeInfinity;
    double _practiceNext = double.NaN;
    double _period = 60 / PracticeBpm;
    double _lead = LeadSeconds;
    bool _leadInit;

    public GlowRun(int seed = 0) => _random = seed == 0 ? new Random() : new Random(seed);

    public RunPhase Phase { get; private set; } = RunPhase.Ready;
    public IReadOnlyList<RunHazard> Hazards => _hazards;
    public int Health { get; private set; } = MaxHealth;
    public int Score { get; private set; }
    public int Combo { get; private set; }
    public int BestCombo { get; private set; }
    public int Cleared { get; private set; }
    public int Missed { get; private set; }
    /// <summary>True while sound is coming from the desktop; false on the practice beat.</summary>
    public bool FollowingMusic { get; private set; }
    public double Bpm => 60 / _period;
    /// <summary>Seconds an obstacle takes from the right edge to the runner: set by the tempo, so a faster song scrolls faster.</summary>
    public double Lead => _lead;

    /// <summary>The lead for a tempo: <see cref="BeatsAhead"/> beats, so the road's speed is proportional to the BPM.</summary>
    public static double LeadFor(double bpm) =>
        double.IsFinite(bpm) && bpm > 0 ? Math.Clamp(BeatsAhead * 60 / bpm, MinLead, MaxLead) : LeadSeconds;
    public RunJudgement LastJudgement { get; private set; }
    public double LastJudgementAt { get; private set; } = double.NegativeInfinity;
    public double StartedAt { get; private set; }
    public double EndedAt { get; private set; }
    /// <summary>Hits heard before this time are ignored: the game's own sounds come back through the desktop.</summary>
    public double QuietUntil { get; set; } = double.NegativeInfinity;

    public void Start(double now)
    {
        _hazards.Clear();
        Health = MaxHealth;
        Score = Combo = BestCombo = Cleared = Missed = 0;
        LastJudgement = RunJudgement.None;
        LastJudgementAt = double.NegativeInfinity;
        _practiceNext = double.NaN;
        _lastUpdate = double.NaN;
        _leadInit = false;
        StartedAt = now;
        Phase = RunPhase.Playing;
        _cues.Add(RunCue.Start);
    }

    /// <summary>The sounds to play since the last call.</summary>
    public RunCue[] TakeCues()
    {
        var cues = _cues.ToArray();
        _cues.Clear();
        return cues;
    }

    /// <summary>Moves the game to <paramref name="now"/>: turns the hits heard into obstacles and misses the ones gone by.</summary>
    public void Update(double now, RunMusic music)
    {
        if (Phase != RunPhase.Playing) return;
        var dt = double.IsNaN(_lastUpdate) ? 0 : Math.Clamp(now - _lastUpdate, 0, 0.1);
        _lastUpdate = now;

        var period = music.HasBeat ? 60 / music.Bpm : 60 / PracticeBpm;
        // Fast songs get obstacles on every other beat at most, so there is time to read them.
        while (period < MinSpacing) period *= 2;
        _period = period;

        // The road's speed follows the tempo, eased so a wrong reading for a moment doesn't jerk it.
        var targetLead = LeadFor(music.HasBeat ? music.Bpm : PracticeBpm);
        _lead = _leadInit ? _lead + (targetLead - _lead) * Math.Min(1, dt / 3) : targetLead;
        _leadInit = true;

        if (music.HasBeat || music.Energy > 0.04) _lastHeard = now;
        FollowingMusic = now - _lastHeard < 3;

        if (FollowingMusic)
        {
            _practiceNext = double.NaN;
            Listen(now, dt, music);
        }
        else
        {
            Practice(now);
        }
        _lastSinceBeat = music.HasBeatTime ? music.SecondsSinceBeat : double.PositiveInfinity;

        foreach (var hazard in _hazards)
        {
            if (hazard.Result != RunJudgement.None || now <= hazard.Time + GoodWindow + MissGrace) continue;
            Judge(hazard, RunJudgement.Miss, hazard.Time + GoodWindow);
            if (Phase != RunPhase.Playing) return;
        }

        _hazards.RemoveAll(h => h.Result != RunJudgement.None && now - h.ResultAt > 1.5);
    }

    /// <summary>Finds the hits in the sound heard right now.</summary>
    void Listen(double now, double dt, RunMusic music)
    {
        Span<double> levels = stackalloc double[] { music.Bass, music.Mid, music.Treble };
        var listening = now >= QuietUntil && now >= StartedAt + 0.3;

        // The bass hit is SoundSense's own beat: a new beat restarts the count since the last one.
        var newBeat = music.HasBeatTime && music.SecondsSinceBeat + 0.05 < _lastSinceBeat;
        if (listening && newBeat) Heard(0, now, music, music.Bass);

        for (var band = 0; band < 3; band++)
        {
            var level = levels[band];
            var rise = level - _previous[band];
            // Without a beat to follow, the bass is read like the other two.
            var watch = band > 0 || !music.HasBeat;
            if (listening && watch && level > _slow[band] + 0.12 && rise > 0.05 && now - _lastHit[band] > 0.2)
                Heard(band, now, music, level);
            _slow[band] += (level - _slow[band]) * Math.Min(1, dt * 3);
            _previous[band] = level;
        }
    }

    /// <summary>A hit in <paramref name="band"/> (0 bass, 1 voices, 2 highs) becomes an obstacle on the coming beat.</summary>
    void Heard(int band, double now, RunMusic music, double strength)
    {
        _lastHit[band] = now;
        var time = now + _lead;
        if (music.HasBeatTime)
        {
            // It reaches the runner on the beat nearest to when it would arrive.
            var lastBeat = now - music.SecondsSinceBeat;
            time = lastBeat + Math.Round((time - lastBeat) / _period) * _period;
        }
        if (time < StartedAt + RunUp) return;

        var kind = band switch
        {
            0 => _random.NextDouble() < 0.55 ? RunObstacle.Step : RunObstacle.Gap,
            1 => RunObstacle.Spin,
            _ => RunObstacle.Ripple,
        };

        foreach (var other in _hazards)
        {
            if (other.Result != RunJudgement.None || Math.Abs(other.Time - time) >= MinSpacing) continue;
            // Two sounds together on the same beat make a double obstacle once the run is going.
            var together = Math.Abs(other.Time - time) < 0.02 && (other.Kind & kind) == 0 &&
                           (other.Kind & (other.Kind - 1)) == 0 && now - StartedAt > 15 &&
                           strength > 0.5 && _random.NextDouble() < 0.45;
            if (together) other.Kind |= kind;
            return;
        }

        _hazards.Add(new RunHazard { Time = time, Kind = kind, Strength = Math.Clamp(strength, 0, 1), HeardAt = now });
    }

    /// <summary>With nothing playing, a steady beat keeps the road going.</summary>
    void Practice(double now)
    {
        if (double.IsNaN(_practiceNext)) _practiceNext = Math.Max(now + _lead, StartedAt + RunUp);
        while (_practiceNext <= now + _lead)
        {
            if (_random.NextDouble() < 0.7)
            {
                var kind = (RunObstacle)(1 << _random.Next(4));
                _hazards.Add(new RunHazard { Time = _practiceNext, Kind = kind, Strength = 0.5, HeardAt = _practiceNext - _lead });
            }
            _practiceNext += _period;
        }
    }

    /// <summary>
    /// A key went down at <paramref name="now"/>. Returns the obstacle it was for, if any. With two obstacles
    /// in reach the key goes to the one it can clear; only when it fits none does it cost a life.
    /// </summary>
    public RunHazard? Press(RunObstacle key, double now)
    {
        if (Phase != RunPhase.Playing || key == RunObstacle.None) return null;
        RunHazard? target = null, wrong = null, again = null;
        foreach (var hazard in _hazards)
        {
            if (hazard.Result != RunJudgement.None) continue;
            var off = Math.Abs(now - hazard.Time);
            if (off > GoodWindow) continue;
            if ((hazard.Kind & key) == 0)
            {
                if (wrong is null || off < Math.Abs(now - wrong.Time)) wrong = hazard;
            }
            else if ((hazard.Pressed & key) != 0)
            {
                again = hazard;
            }
            else if (target is null || off < Math.Abs(now - target.Time))
            {
                target = hazard;
            }
        }

        if (target is null)
        {
            // The same key twice on a double obstacle: already answered, no harm done.
            if (again is not null) return again;
            // A key with nothing to clear does no harm: only the obstacles decide.
            if (wrong is null) return null;
            Judge(wrong, RunJudgement.Miss, now);
            return wrong;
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
                _cues.Add(RunCue.Over);
            }
            else
            {
                _cues.Add(RunCue.Miss);
            }
            return;
        }

        Cleared++;
        Combo++;
        BestCombo = Math.Max(BestCombo, Combo);
        var points = result == RunJudgement.Perfect ? 100 : 50;
        if ((hazard.Kind & (hazard.Kind - 1)) != 0) points *= 2;
        Score += points * (10 + Math.Min(Combo, 40)) / 10;
        _cues.Add(result == RunJudgement.Perfect ? RunCue.Perfect : RunCue.Good);
        if (Combo % StreakForHealth == 0 && Health < MaxHealth)
        {
            Health++;
            _cues.Add(RunCue.LifeBack);
        }
    }

    /// <summary>For tests and the snapshot: puts an obstacle on the road at a given time.</summary>
    public void AddForTest(double time, RunObstacle kind) =>
        _hazards.Add(new RunHazard { Time = time, Kind = kind, Strength = 0.5, HeardAt = time - _lead });
}
