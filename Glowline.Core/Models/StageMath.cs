using System.Numerics;

namespace Glowline.Models;

/// <summary>Where the camera is and what it sees.</summary>
public readonly record struct StageView(Vector3 Eye, Matrix4x4 View, Matrix4x4 ViewProjection, float FovY, float Aspect)
{
    /// <summary>A point of the stage as fractions of the picture (0,0 top left); null behind the camera.</summary>
    public Vector2? Project(Vector3 world)
    {
        var p = Vector4.Transform(new Vector4(world, 1), ViewProjection);
        if (p.W <= 1e-4f) return null;
        return new Vector2(p.X / p.W * 0.5f + 0.5f, 0.5f - p.Y / p.W * 0.5f);
    }

    /// <summary>The ray through a point of the picture.</summary>
    public (Vector3 Origin, Vector3 Direction) Ray(double x, double y)
    {
        Matrix4x4.Invert(ViewProjection, out var inverse);
        Vector3 At(float z)
        {
            var v = Vector4.Transform(new Vector4((float)(x * 2 - 1), (float)(1 - y * 2), z, 1), inverse);
            return new Vector3(v.X, v.Y, v.Z) / v.W;
        }
        var near = At(0);
        return (near, Vector3.Normalize(At(1) - near));
    }
}

/// <summary>
/// The geometry of the stage, apart from any graphics card: the editor uses it to pick and drag and the renderer
/// to draw, so both always agree. Time comes in with every call, which keeps it deterministic.
/// </summary>
public static class StageMath
{
    const float Deg = MathF.PI / 180;

    /// <summary>Where a camera is around the stage (angles in radians).</summary>
    public readonly record struct CameraPose(float Yaw, float Pitch, float Distance, Vector3 Target);

    public static StageView Camera(Stage3D s, double aspect, double time, double beat = 0, bool still = false) =>
        View(s, Pose(s.Move, s.MoveSpeed, s.MoveAmount, s.Yaw, s.Pitch, s.Distance, time, still), aspect, beat, still);

    /// <summary>A camera place with its own movement at a moment.</summary>
    public static CameraPose Pose(StageCameraMove move, double speed, double amount, double yawDegrees, double pitchDegrees, double away, double time, bool still)
    {
        var t = (float)(time * speed);
        var a = still ? 0 : (float)amount;
        var yaw = (float)yawDegrees * Deg;
        var pitch = (float)pitchDegrees * Deg;
        var distance = (float)away;
        var target = Vector3.Zero;
        switch (move)
        {
            case StageCameraMove.Sway:
                yaw += 0.5f * a * MathF.Sin(t * 0.45f);
                pitch += 0.12f * a * MathF.Sin(t * 0.31f + 1);
                break;
            case StageCameraMove.Orbit:
                if (!still) yaw += t * (0.1f + 0.5f * a);
                break;
            case StageCameraMove.Push:
                distance *= 1 - 0.3f * a * (0.5f - 0.5f * MathF.Cos(t * 0.35f));
                break;
            case StageCameraMove.Drift:
                target += new Vector3(0.5f * MathF.Sin(t * 0.37f), 0.25f * MathF.Sin(t * 0.53f + 2), 0) * a;
                yaw += 0.16f * a * MathF.Sin(t * 0.29f);
                break;
        }
        return new CameraPose(yaw, pitch, distance, target);
    }

    public static StageView View(Stage3D s, in CameraPose pose, double aspect, double beat, bool still)
    {
        var (yaw, pitch, distance, target) = pose;
        if (!still) distance *= 1 - 0.14f * (float)(s.BeatPush * Math.Clamp(beat, 0, 1));
        distance = MathF.Max(1, distance);
        pitch = Math.Clamp(pitch, -85 * Deg, 85 * Deg);
        var eye = target + distance * new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
        var fov = (float)s.Fov * Deg;
        var ratio = (float)(double.IsFinite(aspect) && aspect > 0.05 ? Math.Min(aspect, 20) : 16.0 / 9);
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        return new StageView(eye, view, view * Matrix4x4.CreatePerspectiveFieldOfView(fov, ratio, 0.1f, 60), fov, ratio);
    }

    /// <summary>Puts an object in its place: size, turn, its own motion and what the music does to it.</summary>
    public static Matrix4x4 World(StageObject o, in LayerPose pose, double time, double presence = 1, bool still = false)
    {
        var t = still ? 0 : (float)time;
        var sway = still ? 0 : (float)o.Sway;
        var bob = still ? 0 : (float)o.Bob;
        // It grows a little as it comes in, so an appearance reads as motion and not only as a fade.
        var grow = (float)(0.75 + 0.25 * Math.Clamp(presence, 0, 1));
        var scale = (float)o.Scale * grow;
        var (shakeX, shakeY) = ReactionEngine.ShakeOffset(pose.Shake, time);
        return Matrix4x4.CreateScale((float)pose.ScaleX * scale, (float)pose.ScaleY * scale, scale * (float)Math.Sqrt(Math.Max(0, pose.ScaleX * pose.ScaleY)))
            * Matrix4x4.CreateRotationX(((float)(o.RotationX + o.SpinX * t) % 360) * Deg + sway * 0.18f * MathF.Sin(t * 0.7f))
            * Matrix4x4.CreateRotationY(((float)(o.RotationY + o.SpinY * t + pose.Rotation) % 360) * Deg + sway * 0.6f * MathF.Sin(t * 0.9f))
            * Matrix4x4.CreateRotationZ(((float)(o.RotationZ + o.SpinZ * t) % 360) * Deg)
            * Matrix4x4.CreateTranslation(
                (float)(o.X + (pose.OffsetX + shakeX) * 4),
                (float)(o.Y - (pose.OffsetY + shakeY) * 4) + bob * 0.22f * MathF.Sin(t * 1.3f + (float)o.X),
                (float)o.Z);
    }

    /// <summary>Distance along a ray to a box that travels with an object; null when it misses.</summary>
    public static float? HitBox(Vector3 origin, Vector3 direction, in Matrix4x4 world, Vector3 min, Vector3 max)
    {
        if (!Matrix4x4.Invert(world, out var inverse)) return null;
        var o = Vector3.Transform(origin, inverse);
        var d = Vector3.TransformNormal(direction, inverse);
        float near = 0, far = float.MaxValue;
        for (var axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(d[axis]) < 1e-9f)
            {
                if (o[axis] < min[axis] || o[axis] > max[axis]) return null;
                continue;
            }
            var a = (min[axis] - o[axis]) / d[axis];
            var b = (max[axis] - o[axis]) / d[axis];
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            if (near > far) return null;
        }
        return near;
    }

    /// <summary>Where a ray meets the plane that faces the camera through a point; null when it never does.</summary>
    public static Vector3? HitFacingPlane(Vector3 origin, Vector3 direction, in StageView view, Vector3 through)
    {
        var normal = new Vector3(view.View.M13, view.View.M23, view.View.M33);
        var slope = Vector3.Dot(direction, normal);
        if (MathF.Abs(slope) < 1e-6f) return null;
        var along = Vector3.Dot(through - origin, normal) / slope;
        return along > 0 ? origin + direction * along : null;
    }
}
