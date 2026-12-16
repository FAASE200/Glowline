using System.Numerics;

namespace Glowline.Models;

// Saved as numbers: new values go at the end.
/// <summary>How a 3D object comes in when its part of the song starts (and goes, the other way round).</summary>
public enum StageEnter { Fade, Zoom, Rise, Drop, Flip, Spin, Fly }
/// <summary>What a 3D object does during a part of the song.</summary>
public enum StageMotion { None, Spin, Tumble, Float, Swing, Pulse, Bounce, Orbit }

/// <summary>The animation of an object in one part of the song.</summary>
public sealed class StageClip
{
    public SongMoments Part { get; set; } = SongMoments.Verses;
    public StageEnter Enter { get; set; } = StageEnter.Fade;
    public StageMotion Motion { get; set; } = StageMotion.None;
    public double Amount { get; set; } = StageLimits.Unit.Default;
    public double Speed { get; set; } = StageLimits.ClipSpeed.Default;

    public bool IsPlain => Enter == StageEnter.Fade && Motion == StageMotion.None;

    public StageClip Clone() => (StageClip)MemberwiseClone();

    public bool SameMotion(StageClip other) => Motion == other.Motion && Amount == other.Amount && Speed == other.Speed;

    public void Normalize()
    {
        if (!Enum.IsDefined(Enter)) Enter = StageEnter.Fade;
        if (!Enum.IsDefined(Motion)) Motion = StageMotion.None;
        Amount = StageLimits.Unit.Clamp(Amount);
        Speed = StageLimits.ClipSpeed.Clamp(Speed);
    }
}

/// <summary>Where the camera is and how it moves in one part of the song.</summary>
public sealed class StageCameraClip
{
    public SongMoments Part { get; set; } = SongMoments.Verses;
    public StageCameraMove Move { get; set; } = StageCameraMove.Sway;
    public double MoveSpeed { get; set; } = StageLimits.MoveSpeed.Default;
    public double MoveAmount { get; set; } = StageLimits.MoveAmount.Default;
    public double Distance { get; set; } = StageLimits.Distance.Default;
    public double Yaw { get; set; }
    public double Pitch { get; set; } = StageLimits.Pitch.Default;

    public StageCameraClip Clone() => (StageCameraClip)MemberwiseClone();

    /// <summary>A clip that starts as the camera the stage has now.</summary>
    public static StageCameraClip From(Stage3D s, SongMoments part) => new()
    { Part = part, Move = s.Move, MoveSpeed = s.MoveSpeed, MoveAmount = s.MoveAmount, Distance = s.Distance, Yaw = s.Yaw, Pitch = s.Pitch };

    public void Normalize()
    {
        if (!Enum.IsDefined(Move)) Move = StageCameraMove.Sway;
        MoveSpeed = StageLimits.MoveSpeed.Clamp(MoveSpeed);
        MoveAmount = StageLimits.MoveAmount.Clamp(MoveAmount);
        Distance = StageLimits.Distance.Clamp(Distance);
        Yaw = StageLimits.Yaw.Clamp(Yaw);
        Pitch = StageLimits.Pitch.Clamp(Pitch);
    }
}

/// <summary>
/// The animation of the stage. It only depends on the place in the song, so dragging the timeline shows exactly
/// what will be seen there, and a design fits every song: the clips belong to the parts, not to seconds.
/// </summary>
public static class StageAnimation
{
    public const double EnterSeconds = 0.8;
    public const double BlendSeconds = 0.7;
    public const double CameraSeconds = 1.4;
    const float Deg = MathF.PI / 180;

    // Songs without synced lyrics are one long verse.
    static readonly IReadOnlyList<SongSection> Whole = new[] { new SongSection(SongMoments.Verses, 0, double.MaxValue) };

    public static bool IsPart(SongMoments part) => part is SongMoments.Intro or SongMoments.Verses or SongMoments.Breaks or SongMoments.Outro;

    static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    struct Pose
    {
        public float Scale, TurnX, TurnY, TurnZ;
        public Vector3 Offset;
    }

    /// <summary>Adds the animation of this moment to an object's place.</summary>
    public static Matrix4x4 Apply(in Matrix4x4 world, StageObject o, IReadOnlyList<SongSection> sections, double position)
    {
        if (o.Clips.Count == 0) return world;
        if (sections.Count == 0) sections = Whole;
        StageClip? At(int i) => o.Clips.FirstOrDefault(c => c.Part == sections[i].Kind);
        bool Same(int a, int b) => (At(a), At(b)) switch { (null, null) => true, ({ } x, { } y) => x.SameMotion(y), var (x, y) => (x ?? y)!.Motion == StageMotion.None };
        int RunStart(int i)
        {
            while (i > 0 && Same(i - 1, i)) i--;
            return i;
        }

        var pose = new Pose { Scale = 1 };
        var here = SongSections.IndexAt(sections, position);
        // Neighbouring parts with the same motion are one: it goes on without starting over.
        var first = RunStart(here);
        var since = position - sections[first].Start;
        var come = first == 0 ? 1 : Smooth(since / BlendSeconds);
        if (At(here) is { } clip) Move(ref pose, clip, Math.Max(0, since), come, leaving: false);
        if (first > 0 && since < BlendSeconds && At(first - 1) is { } before)
        {
            var start = sections[RunStart(first - 1)].Start;
            var spins = before.Motion is StageMotion.Spin or StageMotion.Tumble;
            Move(ref pose, before, spins ? sections[first].Start - start : position - start, 1 - come, leaving: true);
        }

        Enter(ref pose, o, sections, here, position);
        var local = Matrix4x4.CreateScale(pose.Scale) * Matrix4x4.CreateRotationX(pose.TurnX * Deg)
            * Matrix4x4.CreateRotationY(pose.TurnY * Deg) * Matrix4x4.CreateRotationZ(pose.TurnZ * Deg);
        return local * world * Matrix4x4.CreateTranslation(pose.Offset);
    }

    static float Around(double degrees)
    {
        degrees %= 360;
        return (float)(degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees);
    }

    static void Move(ref Pose p, StageClip c, double time, double weight, bool leaving)
    {
        var (a, t, w) = (c.Amount, time * c.Speed, (float)weight);
        // A turn starts from 0, so it needs no run-up; when it ends it comes back the short way.
        var turn = leaving ? w : 1;
        switch (c.Motion)
        {
            case StageMotion.Spin:
                p.TurnY += Around(t * (40 + 140 * a)) * turn;
                break;
            case StageMotion.Tumble:
                p.TurnX += Around(t * (25 + 90 * a)) * turn;
                p.TurnY += Around(t * (40 + 130 * a)) * turn;
                break;
            case StageMotion.Float:
                p.Offset.Y += (float)((0.08 + 0.5 * a) * Math.Sin(t * 1.6)) * w;
                p.TurnZ += (float)((2 + 8 * a) * Math.Sin(t * 1.1)) * w;
                break;
            case StageMotion.Swing:
                p.TurnZ += (float)((8 + 37 * a) * Math.Sin(t * 2)) * w;
                break;
            case StageMotion.Pulse:
                p.Scale *= 1 + (float)((0.05 + 0.35 * a) * (0.5 - 0.5 * Math.Cos(t * 5.5))) * w;
                break;
            case StageMotion.Bounce:
                p.Offset.Y += (float)((0.12 + 0.9 * a) * Math.Abs(Math.Sin(t * 2.6))) * w;
                break;
            case StageMotion.Orbit:
                var radius = 0.3 + 1.7 * a;
                p.Offset.X += (float)(radius * Math.Sin(t * 1.2)) * w;
                p.Offset.Z += (float)(radius * (Math.Cos(t * 1.2) - 1)) * w;
                break;
        }
    }

    static void Enter(ref Pose p, StageObject o, IReadOnlyList<SongSection> sections, int here, double position)
    {
        bool Shown(int i) => i >= 0 && i < sections.Count && (sections[i].Kind & o.Moments) != 0;
        if (!Shown(here) || o.Clips.FirstOrDefault(c => c.Part == sections[here].Kind) is not { Enter: not StageEnter.Fade } clip) return;
        var done = 1.0;
        if (!Shown(here - 1)) done = Math.Min(done, (position - sections[here].Start) / EnterSeconds);
        if (here + 1 < sections.Count && !Shown(here + 1)) done = Math.Min(done, (sections[here].End - position) / EnterSeconds);
        if (done >= 1) return;
        done = Math.Max(0, done);
        // It lands softly: fast at first, slow at the end.
        var left = (float)Math.Pow(1 - done, 3);
        switch (clip.Enter)
        {
            case StageEnter.Zoom: p.Scale *= 1 - 0.95f * left; break;
            case StageEnter.Rise: p.Offset.Y -= 1.8f * left; break;
            case StageEnter.Drop: p.Offset.Y += 2.4f * left; break;
            case StageEnter.Flip: p.TurnX -= 110 * left; break;
            case StageEnter.Spin: p.TurnY -= 270 * left; p.Scale *= 1 - 0.5f * left; break;
            case StageEnter.Fly: p.Offset.Z -= 9 * left; break;
        }
    }

    // ------------------------------------------------------------------ camera

    /// <summary>The camera of this moment: the clip of its part, or the camera of the stage where there is none.</summary>
    public static StageView Camera(Stage3D s, double aspect, IReadOnlyList<SongSection> sections, double position, double time, double beat = 0, bool still = false)
    {
        if (s.CameraClips.Count == 0) return StageMath.Camera(s, aspect, time, beat, still);
        if (sections.Count == 0) sections = Whole;
        StageCameraClip? At(int i) => s.CameraClips.FirstOrDefault(c => c.Part == sections[i].Kind);
        StageMath.CameraPose PoseAt(int i, double when) => At(i) is { } c
            ? StageMath.Pose(c.Move, c.MoveSpeed, c.MoveAmount, c.Yaw, c.Pitch, c.Distance, when, still)
            : StageMath.Pose(s.Move, s.MoveSpeed, s.MoveAmount, s.Yaw, s.Pitch, s.Distance, when, still);
        var here = SongSections.IndexAt(sections, position);
        var now = PoseAt(here, time);
        var since = position - sections[here].Start;
        if (here > 0 && since < CameraSeconds && !still && At(here) != At(here - 1))
        {
            var before = PoseAt(here - 1, time);
            // The way round is chosen once, where the change starts, so the camera never turns back halfway.
            var (a, b) = (PoseAt(here - 1, time - since), PoseAt(here, time - since));
            var gap = Around((b.Yaw - a.Yaw) / Deg) * Deg + (now.Yaw - b.Yaw) - (before.Yaw - a.Yaw);
            var w = (float)Smooth(since / CameraSeconds);
            now = new StageMath.CameraPose(before.Yaw + gap * w, float.Lerp(before.Pitch, now.Pitch, w), float.Lerp(before.Distance, now.Distance, w),
                Vector3.Lerp(before.Target, now.Target, w));
        }
        return StageMath.View(s, now, aspect, beat, still);
    }
}
