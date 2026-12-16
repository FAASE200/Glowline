using System.Numerics;

namespace Glowline.Models;

// Saved as numbers: new values go at the end.
public enum LoopMode { Repeat, PingPong }
/// <summary>How an element goes from one key to the next.</summary>
public enum LoopEase { Smooth, Flow, Linear, Hold, In, Out }
/// <summary>Ready-made loops. They only write keys, so everything in them can be changed afterwards.</summary>
public enum LoopPreset { Spin, Tumble, Float, Swing, Pulse, Bounce, Orbit, Blink, Shake, Slide }

/// <summary>Where an element is at one moment of its loop: an offset from the place it has in the design.</summary>
/// <param name="X">Stage units in 3D, a share of the picture on a flat layer.</param>
/// <param name="Scale">Multiplies its size.</param>
/// <param name="Opacity">Multiplies how visible it is.</param>
public readonly record struct LoopPose(double X, double Y, double Z, double RotationX, double RotationY, double RotationZ, double Scale, double Opacity, double Glow)
{
    public static readonly LoopPose Rest = new(0, 0, 0, 0, 0, 0, 1, 1, 0);
}

/// <summary>One diamond of the timeline: the whole pose at a moment of the loop, and how it goes on from there.</summary>
public sealed class LoopKey
{
    /// <summary>The moment, as a share of the loop (0 to 1).</summary>
    public double At { get; set; }
    public LoopEase Ease { get; set; } = LoopEase.Smooth;
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double RotationX { get; set; }
    public double RotationY { get; set; }
    public double RotationZ { get; set; }
    public double Scale { get; set; } = 1;
    public double Opacity { get; set; } = 1;
    public double Glow { get; set; }

    public LoopPose Pose => new(X, Y, Z, RotationX, RotationY, RotationZ, Scale, Opacity, Glow);

    public LoopKey Clone() => (LoopKey)MemberwiseClone();

    public void Set(in LoopPose p)
    {
        (X, Y, Z, RotationX, RotationY, RotationZ) = (Math.Round(p.X, 4), Math.Round(p.Y, 4), Math.Round(p.Z, 4), Math.Round(p.RotationX, 2), Math.Round(p.RotationY, 2), Math.Round(p.RotationZ, 2));
        (Scale, Opacity, Glow) = (Math.Round(p.Scale, 4), Math.Round(p.Opacity, 4), Math.Round(p.Glow, 4));
    }

    public void Normalize()
    {
        if (!Enum.IsDefined(Ease)) Ease = LoopEase.Smooth;
        At = LoopLimits.At.Clamp(At);
        X = LoopLimits.Offset.Clamp(X);
        Y = LoopLimits.Offset.Clamp(Y);
        Z = LoopLimits.Offset.Clamp(Z);
        RotationX = LoopLimits.Turn.Clamp(RotationX);
        RotationY = LoopLimits.Turn.Clamp(RotationY);
        RotationZ = LoopLimits.Turn.Clamp(RotationZ);
        Scale = LoopLimits.Scale.Clamp(Scale);
        Opacity = LoopLimits.Opacity.Clamp(Opacity);
        Glow = LoopLimits.Glow.Clamp(Glow);
    }
}

public static class LoopLimits
{
    public const int MaxKeys = 32;
    /// <summary>Two keys never share a moment; closer than this they are the same one.</summary>
    public const double Closest = 0.002;
    public static readonly StudioRange Seconds = new(0.2, 60, 4);
    public static readonly StudioRange Shift = new(0, 1, 0);
    public static readonly StudioRange At = new(0, 1, 0);
    public static readonly StudioRange Offset = new(-16, 16, 0);
    public static readonly StudioRange Turn = new(-3600, 3600, 0);
    public static readonly StudioRange Scale = new(0.01, 10, 1);
    public static readonly StudioRange Opacity = new(0, 1, 1);
    public static readonly StudioRange Glow = new(0, 6, 0);
}

/// <summary>
/// An animation that repeats forever on a clock of its own: it has a length and keys, and nothing to do with the
/// song. The same one moves flat layers, 3D objects and the 3D camera.
/// </summary>
public sealed class LoopAnimation
{
    public double Seconds { get; set; } = LoopLimits.Seconds.Default;
    public LoopMode Mode { get; set; } = LoopMode.Repeat;
    /// <summary>Where in the loop it starts, so two elements with the same loop don't move as one.</summary>
    public double Shift { get; set; }
    public List<LoopKey> Keys { get; set; } = new();

    public LoopAnimation Clone()
    {
        var copy = (LoopAnimation)MemberwiseClone();
        copy.Keys = Keys.Select(k => k.Clone()).ToList();
        return copy;
    }

    /// <summary>Puts everything inside the limits; false when nothing is left to animate.</summary>
    public bool Normalize()
    {
        Seconds = LoopLimits.Seconds.Clamp(Seconds);
        Shift = LoopLimits.Shift.Clamp(Shift);
        if (!Enum.IsDefined(Mode)) Mode = LoopMode.Repeat;
        var kept = new List<LoopKey>();
        foreach (var key in (Keys ?? new List<LoopKey>()).Where(k => k is not null).Take(LoopLimits.MaxKeys)) key.Normalize();
        foreach (var key in (Keys ?? new List<LoopKey>()).Where(k => k is not null).Take(LoopLimits.MaxKeys).OrderBy(k => k.At))
            if (kept.Count == 0 || key.At - kept[^1].At >= LoopLimits.Closest) kept.Add(key);
        Keys = kept;
        return Keys.Count > 0;
    }

    public void Sort() => Keys.Sort((a, b) => a.At.CompareTo(b.At));

    /// <summary>The moment of the loop (0 to 1) at a time of the clock.</summary>
    public double Phase(double time)
    {
        var turns = time / Math.Max(0.01, Seconds) + Shift;
        if (!double.IsFinite(turns)) return 0;
        if (Mode == LoopMode.Repeat) return turns - Math.Floor(turns);
        var there = turns - 2 * Math.Floor(turns / 2);
        return there <= 1 ? there : 2 - there;
    }

    /// <summary>The time of the clock, close to <paramref name="near"/>, at which the loop is at a moment.</summary>
    public double TimeAt(double phase, double near)
    {
        var period = Seconds * (Mode == LoopMode.Repeat ? 1 : 2);
        var time = (phase - Shift) * Seconds;
        time += Math.Round((near - time) / period) * period;
        while (time < 0) time += period;
        return time;
    }

    public LoopPose At(double time) => PoseAt(Phase(time));

    /// <summary>The pose at a moment of the loop.</summary>
    public LoopPose PoseAt(double phase)
    {
        var n = Keys.Count;
        if (n == 0) return LoopPose.Rest;
        if (n == 1) return Keys[0].Pose;
        var i = n - 1;
        while (i >= 0 && Keys[i].At > phase) i--;
        var round = Mode == LoopMode.Repeat;
        if (!round && (i < 0 || i == n - 1)) return Keys[i < 0 ? 0 : n - 1].Pose;
        if (i < 0) { i = n - 1; phase += 1; }
        var (a, b) = (Keys[i], Keys[(i + 1) % n]);
        var length = b.At - a.At + (i == n - 1 ? 1 : 0);
        // The last key at the end and the first at the start meet: the loop starts over there.
        if (length < LoopLimits.Closest / 2) return a.Pose;
        var t = Math.Clamp((phase - a.At) / length, 0, 1);
        if (a.Ease == LoopEase.Hold) return a.Pose;
        if (a.Ease == LoopEase.Flow)
        {
            var (before, gapBefore) = Beside(i, -1);
            var (after, gapAfter) = Beside((i + 1) % n, +1);
            return Curve(before, a.Pose, b.Pose, after, gapBefore, length, gapAfter, t);
        }
        t = a.Ease switch { LoopEase.Linear => t, LoopEase.In => t * t * t, LoopEase.Out => 1 - Math.Pow(1 - t, 3), _ => t * t * (3 - 2 * t) };
        return Mix(a.Pose, b.Pose, t);
    }

    // The key next to another one and how far it is; 0 when there is none (an end, or where the loop starts over).
    (LoopPose Pose, double Gap) Beside(int i, int direction)
    {
        var (n, at) = (Keys.Count, i + direction);
        var over = at < 0 || at >= n;
        if (over && Mode != LoopMode.Repeat) return (Keys[i].Pose, 0);
        at = (at + n) % n;
        var gap = direction * (Keys[at].At - Keys[i].At) + (over ? 1 : 0);
        return (Keys[at].Pose, gap < LoopLimits.Closest / 2 ? 0 : gap);
    }

    static LoopPose Mix(in LoopPose a, in LoopPose b, double t)
    {
        double M(double x, double y) => x + (y - x) * t;
        return new(M(a.X, b.X), M(a.Y, b.Y), M(a.Z, b.Z), M(a.RotationX, b.RotationX), M(a.RotationY, b.RotationY), M(a.RotationZ, b.RotationZ),
            M(a.Scale, b.Scale), M(a.Opacity, b.Opacity), M(a.Glow, b.Glow));
    }

    /// <summary>A curve through the keys, without a stop in any of them.</summary>
    static LoopPose Curve(in LoopPose p, in LoopPose a, in LoopPose b, in LoopPose q, double before, double length, double after, double t)
    {
        var (t2, t3) = (t * t, t * t * t);
        var (h0, h1, h2, h3) = (2 * t3 - 3 * t2 + 1, t3 - 2 * t2 + t, 3 * t2 - 2 * t3, t3 - t2);
        double C(double vp, double va, double vb, double vq)
        {
            var straight = (vb - va) / length;
            var from = before > 0 ? (vb - vp) / (length + before) : straight;
            var to = after > 0 ? (vq - va) / (length + after) : straight;
            return h0 * va + h1 * length * from + h2 * vb + h3 * length * to;
        }
        return new(C(p.X, a.X, b.X, q.X), C(p.Y, a.Y, b.Y, q.Y), C(p.Z, a.Z, b.Z, q.Z),
            C(p.RotationX, a.RotationX, b.RotationX, q.RotationX), C(p.RotationY, a.RotationY, b.RotationY, q.RotationY), C(p.RotationZ, a.RotationZ, b.RotationZ, q.RotationZ),
            Math.Max(LoopLimits.Scale.Min, C(p.Scale, a.Scale, b.Scale, q.Scale)), Math.Clamp(C(p.Opacity, a.Opacity, b.Opacity, q.Opacity), 0, 1),
            Math.Max(0, C(p.Glow, a.Glow, b.Glow, q.Glow)));
    }

    // ------------------------------------------------------------------ editing

    /// <summary>The key at a moment; a new one takes the pose the loop has there, so adding it changes nothing.</summary>
    public LoopKey KeyAt(double at)
    {
        at = Math.Clamp(at, 0, 1);
        if (Keys.Count > 0 && Keys.MinBy(k => Math.Abs(k.At - at)) is { } near && Math.Abs(near.At - at) < 0.012) return near;
        if (Keys.Count >= LoopLimits.MaxKeys) return Keys.MinBy(k => Math.Abs(k.At - at))!;
        var key = new LoopKey { At = Math.Round(at, 4), Ease = Keys.LastOrDefault(k => k.At <= at)?.Ease ?? Keys.LastOrDefault()?.Ease ?? LoopEase.Smooth };
        key.Set(PoseAt(at));
        Keys.Add(key);
        Sort();
        return key;
    }

    /// <summary>Moves a key; it never goes past the ones beside it.</summary>
    public void MoveKey(LoopKey key, double at)
    {
        var i = Keys.IndexOf(key);
        if (i < 0) return;
        const double room = 0.01;
        var from = i > 0 ? Keys[i - 1].At + room : 0;
        var to = i < Keys.Count - 1 ? Keys[i + 1].At - room : 1;
        if (from <= to) key.At = Math.Round(Math.Clamp(at, from, to), 4);
    }

    /// <summary>A ready-made loop. On a flat layer distances are shares of the picture and the turns stay flat.</summary>
    public static LoopAnimation Create(LoopPreset preset, bool flat)
    {
        static LoopKey K(double at, LoopEase ease, Action<LoopKey>? set = null)
        {
            var key = new LoopKey { At = at, Ease = ease };
            set?.Invoke(key);
            return key;
        }
        LoopAnimation Of(double seconds, params LoopKey[] keys) => new() { Seconds = seconds, Keys = keys.ToList() };
        // A share of the picture is about 4.5 units of the stage, and it grows down instead of up.
        var (x, y) = flat ? (0.16, -0.22) : (1.0, 1.0);
        const LoopEase smooth = LoopEase.Smooth, flow = LoopEase.Flow, linear = LoopEase.Linear;
        switch (preset)
        {
            case LoopPreset.Spin:
                return flat ? Of(6, K(0, linear), K(1, linear, k => k.RotationZ = 360)) : Of(6, K(0, linear), K(1, linear, k => k.RotationY = 360));
            case LoopPreset.Tumble:
                return flat ? Of(4, K(0, smooth), K(0.5, smooth, k => k.RotationZ = 180), K(1, smooth, k => k.RotationZ = 360))
                    : Of(8, K(0, linear), K(1, linear, k => (k.RotationX, k.RotationY) = (360, 720)));
            case LoopPreset.Float:
                return Of(4, K(0, smooth, k => k.Y = -0.15 * y), K(0.5, smooth, k => (k.Y, k.RotationZ) = (0.15 * y, 3)));
            case LoopPreset.Swing:
                return Of(3, K(0, smooth, k => k.RotationZ = -18), K(0.5, smooth, k => k.RotationZ = 18));
            case LoopPreset.Pulse:
                return Of(1.2, K(0, smooth), K(0.5, smooth, k => k.Scale = 1.18));
            case LoopPreset.Bounce:
                return Of(1, K(0, LoopEase.Out), K(0.5, LoopEase.In, k => k.Y = 0.8 * y));
            case LoopPreset.Orbit:
                return flat
                    ? Of(6, K(0, flow, k => k.X = x), K(0.25, flow, k => k.Y = 0.12), K(0.5, flow, k => k.X = -x), K(0.75, flow, k => k.Y = -0.12))
                    : Of(6, K(0, flow, k => k.Z = 1.2), K(0.25, flow, k => k.X = 1.6), K(0.5, flow, k => k.Z = -1.2), K(0.75, flow, k => k.X = -1.6));
            case LoopPreset.Blink:
                return Of(2, K(0, smooth), K(0.5, smooth, k => k.Opacity = 0.1));
            case LoopPreset.Shake:
                return Of(0.5, K(0, linear), K(0.2, linear, k => (k.X, k.RotationZ) = (0.08 * x, 2)), K(0.4, linear, k => (k.X, k.Y) = (-0.07 * x, 0.05 * y)),
                    K(0.6, linear, k => (k.X, k.RotationZ) = (0.05 * x, -2)), K(0.8, linear, k => (k.X, k.Y) = (-0.05 * x, -0.04 * y)));
            default:
                return Of(5, K(0, smooth, k => k.X = -1.5 * x), K(0.5, smooth, k => k.X = 1.5 * x));
        }
    }

    /// <summary>Puts the pose of this moment on an object of the stage.</summary>
    public static Matrix4x4 Place(in Matrix4x4 world, in LoopPose p)
    {
        const double deg = Math.PI / 180;
        static float Turn(double degrees) => (float)(degrees % 360 * deg);
        return Matrix4x4.CreateScale((float)p.Scale) * Matrix4x4.CreateRotationX(Turn(p.RotationX)) * Matrix4x4.CreateRotationY(Turn(p.RotationY))
            * Matrix4x4.CreateRotationZ(Turn(p.RotationZ)) * world * Matrix4x4.CreateTranslation((float)p.X, (float)p.Y, (float)p.Z);
    }
}
