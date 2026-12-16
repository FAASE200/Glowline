using System.Numerics;

namespace Glowline.Models;

// Saved as numbers: new values go at the end.
/// <summary>How a 3D object comes in when it appears during a song (and goes, the other way round).</summary>
public enum StageEnter { Fade, Zoom, Rise, Drop, Flip, Spin, Fly }

/// <summary>
/// What moves the stage on top of where everything stands: the loop of each object and of the camera, which run on the
/// design's own clock, and the way an object comes in when it is only shown in some parts of a song.
/// </summary>
public static class StageAnimation
{
    public const double EnterSeconds = 0.8;
    const float Deg = MathF.PI / 180;

    /// <param name="world">Where the object is without its loop.</param>
    /// <param name="loop">The pose of its loop at this moment (<see cref="LoopPose.Rest"/> without one).</param>
    /// <param name="position">The place in the song, for coming in and going.</param>
    public static Matrix4x4 Apply(in Matrix4x4 world, StageObject o, in LoopPose loop, IReadOnlyList<SongSection> sections, double position)
    {
        var place = o.Loop is null ? world : LoopAnimation.Place(world, loop);
        return o.Enter == StageEnter.Fade || (o.Moments & SongMoments.All) == SongMoments.All ? place : Enter(place, o, sections, position);
    }

    static Matrix4x4 Enter(in Matrix4x4 world, StageObject o, IReadOnlyList<SongSection> sections, double position)
    {
        var here = SongSections.IndexAt(sections, position);
        bool Shown(int i) => i >= 0 && i < sections.Count && (sections[i].Kind & o.Moments) != 0;
        if (!Shown(here)) return world;
        var done = 1.0;
        if (!Shown(here - 1)) done = Math.Min(done, (position - sections[here].Start) / EnterSeconds);
        if (here + 1 < sections.Count && !Shown(here + 1)) done = Math.Min(done, (sections[here].End - position) / EnterSeconds);
        if (done >= 1) return world;
        // It lands softly: fast at first, slow at the end.
        var left = (float)Math.Pow(1 - Math.Max(0, done), 3);
        return o.Enter switch
        {
            StageEnter.Zoom => Matrix4x4.CreateScale(1 - 0.95f * left) * world,
            StageEnter.Rise => world * Matrix4x4.CreateTranslation(0, -1.8f * left, 0),
            StageEnter.Drop => world * Matrix4x4.CreateTranslation(0, 2.4f * left, 0),
            StageEnter.Flip => Matrix4x4.CreateRotationX(-110 * Deg * left) * world,
            StageEnter.Spin => Matrix4x4.CreateScale(1 - 0.5f * left) * Matrix4x4.CreateRotationY(-270 * Deg * left) * world,
            StageEnter.Fly => world * Matrix4x4.CreateTranslation(0, 0, -9 * left),
            _ => world,
        };
    }

    /// <summary>The camera at this moment, its loop included: turns go around the stage, size brings it closer.</summary>
    public static StageView Camera(Stage3D s, double aspect, double time, double beat = 0, bool still = false, LoopPose? loop = null)
    {
        var pose = StageMath.Pose(s, time, still);
        if (s.CameraLoop is { } own)
        {
            var p = loop ?? own.At(still ? 0 : time);
            pose = new StageMath.CameraPose(pose.Yaw + (float)(p.RotationY % 360) * Deg, pose.Pitch + (float)(p.RotationX % 360) * Deg,
                pose.Distance / (float)Math.Max(0.05, p.Scale), pose.Target + new Vector3((float)p.X, (float)p.Y, (float)p.Z));
        }
        return StageMath.View(s, pose, aspect, beat, still);
    }
}
