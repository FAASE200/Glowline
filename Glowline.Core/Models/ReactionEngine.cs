namespace Glowline.Models;

/// <summary>One moment of the music, as the audio analyzer sees it. Every level is 0 to 1.</summary>
public readonly record struct AudioFrame(float Bass, float Mid, float Treble, float Energy, float Beat, double Bpm, double Time)
{
    public static AudioFrame Silence(double time = 0) => new(0, 0, 0, 0, 0, 0, time);
}

/// <summary>What a layer looks like right now once its reactions are applied.</summary>
public struct LayerPose
{
    public double ScaleX, ScaleY, OpacityAdd, OffsetX, OffsetY, Rotation, Blur, Glow, CornerAdd, Shake;

    public static LayerPose Neutral => new() { ScaleX = 1, ScaleY = 1 };
}

/// <summary>
/// Turns audio into motion. Each reaction keeps its own smoothed signal, fast to
/// rise and slow to fall, so a layer snaps to a kick and settles gently after it.
/// It has no UI and no clock of its own: time comes in with every call, which
/// keeps it deterministic and easy to test.
/// </summary>
public sealed class ReactionEngine
{
    readonly Dictionary<SceneReaction, double> _state = new(ReferenceEqualityComparer.Instance);

    public double Level(SceneReaction r) => _state.TryGetValue(r, out var v) ? v : 0;

    public void Reset() => _state.Clear();

    /// <summary>Drops the state of reactions that no longer exist.</summary>
    public void Prune(IEnumerable<SceneReaction> alive)
    {
        var keep = new HashSet<SceneReaction>(alive, ReferenceEqualityComparer.Instance);
        foreach (var key in _state.Keys.Where(k => !keep.Contains(k)).ToList()) _state.Remove(key);
    }

    public static double Signal(ReactionSource source, in AudioFrame a) => source switch
    {
        ReactionSource.Bass => a.Bass,
        ReactionSource.Mid => a.Mid,
        ReactionSource.Treble => a.Treble,
        ReactionSource.Energy => a.Energy,
        ReactionSource.Beat => a.Beat,
        // A smooth pulse locked to the detected tempo: strong right on the beat, easing off between beats.
        ReactionSource.Pulse => a.Bpm >= 20 && a.Bpm <= 300
            ? Math.Pow(1 - Frac(a.Time * a.Bpm / 60.0), 3)
            : 0,
        _ => 0,
    };

    static double Frac(double v) => v - Math.Floor(v);

    public LayerPose Evaluate(SceneLayer layer, in AudioFrame audio, double dt) => Evaluate(layer.Reactions, audio, dt);

    public LayerPose Evaluate(IReadOnlyList<SceneReaction> reactions, in AudioFrame audio, double dt)
    {
        var pose = LayerPose.Neutral;
        dt = double.IsFinite(dt) ? Math.Clamp(dt, 0, 0.25) : 0;
        foreach (var r in reactions)
        {
            var signal = Signal(r.Source, audio);
            var raw = double.IsFinite(signal) ? Math.Clamp(signal, 0, 1) : 0;
            var shaped = r.Threshold <= 0 ? raw : Math.Max(0, (raw - r.Threshold) / (1 - r.Threshold));
            var current = Level(r);
            // Quick attack; the release gets longer as Smooth grows (0.02 s up to about half a second).
            var tau = shaped > current ? 0.015 : 0.02 + r.Smooth * 0.5;
            var k = dt <= 0 ? 0 : 1 - Math.Exp(-dt / tau);
            current += (shaped - current) * k;
            if (current < 0.0005) current = 0;
            _state[r] = current;

            var strength = r.Invert ? 1 - current : current;
            var e = r.Amount * strength;
            switch (r.Target)
            {
                case ReactionTarget.Scale: pose.ScaleX += e; pose.ScaleY += e; break;
                case ReactionTarget.ScaleX: pose.ScaleX += e; break;
                case ReactionTarget.ScaleY: pose.ScaleY += e; break;
                case ReactionTarget.Opacity: pose.OpacityAdd += e; break;
                case ReactionTarget.OffsetX: pose.OffsetX += e * 0.1; break;
                case ReactionTarget.OffsetY: pose.OffsetY += e * 0.1; break;
                case ReactionTarget.Rotation: pose.Rotation += e * 30; break;
                case ReactionTarget.Blur: pose.Blur += e * 30; break;
                case ReactionTarget.Glow: pose.Glow += e; break;
                case ReactionTarget.CornerRadius: pose.CornerAdd += e * 0.5; break;
                case ReactionTarget.Shake: pose.Shake += Math.Abs(e) * 0.02; break;
            }
        }
        pose.ScaleX = Math.Clamp(pose.ScaleX, 0.05, 6);
        pose.ScaleY = Math.Clamp(pose.ScaleY, 0.05, 6);
        pose.Blur = Math.Clamp(pose.Blur, 0, SceneLimits.MaxBlur);
        pose.Glow = Math.Clamp(pose.Glow, 0, 3);
        pose.OffsetX = Math.Clamp(pose.OffsetX, -1, 1);
        pose.OffsetY = Math.Clamp(pose.OffsetY, -1, 1);
        pose.Rotation = Math.Clamp(pose.Rotation, -360, 360);
        pose.CornerAdd = Math.Clamp(pose.CornerAdd, -0.5, 0.5);
        pose.Shake = Math.Clamp(pose.Shake, 0, 0.1);
        return pose;
    }

    /// <summary>Deterministic jitter for the Shake reaction, from time alone.</summary>
    public static (double X, double Y) ShakeOffset(double amount, double time) =>
        amount <= 0
            ? (0, 0)
            : (amount * Math.Sin(time * 61.7) * Math.Cos(time * 23.3), amount * Math.Sin(time * 47.1 + 1.3) * Math.Cos(time * 31.9));
}
