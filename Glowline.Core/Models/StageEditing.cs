using System.Numerics;

namespace Glowline.Models;

/// <summary>
/// The free camera of the 3D editor: it goes around a point, as in a modelling program, and has nothing to do with the
/// camera of the design. Angles are in degrees.
/// </summary>
public sealed class StageOrbit
{
    const float Deg = MathF.PI / 180;
    public const float MinDistance = 0.6f, MaxDistance = 60;

    public float Yaw { get; set; } = 32;
    public float Pitch { get; set; } = 22;
    public float Distance { get; set; } = 11;
    public Vector3 Target { get; set; }
    /// <summary>Without perspective: what is far is as big as what is near.</summary>
    public bool Flat { get; set; }
    public float Fov { get; set; } = 40;

    public Vector3 Back => new(MathF.Sin(Yaw * Deg) * MathF.Cos(Pitch * Deg), MathF.Sin(Pitch * Deg), MathF.Cos(Yaw * Deg) * MathF.Cos(Pitch * Deg));

    public StageOrbit Clone() => (StageOrbit)MemberwiseClone();

    public void CopyFrom(StageOrbit o) => (Yaw, Pitch, Distance, Target, Flat, Fov) = (o.Yaw, o.Pitch, o.Distance, o.Target, o.Flat, o.Fov);

    public StageView View(double aspect)
    {
        var ratio = (float)(double.IsFinite(aspect) && aspect > 0.05 ? Math.Min(aspect, 20) : 16.0 / 9);
        var fov = Fov * Deg;
        // Without perspective the eye steps far back: how big things are only depends on the height of the view.
        var away = Flat ? 100 : Distance;
        var eye = Target + Back * away;
        var view = Matrix4x4.CreateLookAt(eye, Target, Vector3.UnitY);
        var tall = 2 * Distance * MathF.Tan(fov / 2);
        var lens = Flat ? Matrix4x4.CreateOrthographic(tall * ratio, tall, 0.1f, 260) : Matrix4x4.CreatePerspectiveFieldOfView(fov, ratio, MathF.Max(0.05f, Distance * 0.02f), 260);
        return new StageView(eye, view, view * lens, fov, ratio);
    }

    public void Turn(double yaw, double pitch)
    {
        Yaw = Around(Yaw + (float)yaw);
        Pitch = Math.Clamp(Pitch + (float)pitch, -89.9f, 89.9f);
    }

    /// <summary>Moves sideways by fractions of the height of the view, so what is under the pointer stays there.</summary>
    public void Pan(double right, double up)
    {
        var view = View(1).View;
        var tall = 2 * Distance * MathF.Tan(Fov * Deg / 2);
        var to = Target + new Vector3(view.M11, view.M21, view.M31) * (float)right * tall + new Vector3(view.M12, view.M22, view.M32) * (float)up * tall;
        Target = Vector3.Clamp(to, new Vector3(-40), new Vector3(40));
    }

    public void Zoom(double factor) => Distance = Math.Clamp(Distance * (float)factor, MinDistance, MaxDistance);

    /// <summary>Puts a ball of the stage in the middle, filling the view.</summary>
    public void Frame(Vector3 center, float radius, double aspect)
    {
        Target = center;
        var narrow = MathF.Min(1, (float)Math.Max(0.2, aspect));
        Distance = Math.Clamp(Math.Max(0.4f, radius) * 1.25f / (MathF.Sin(Fov * Deg / 2) * narrow), MinDistance, MaxDistance);
    }

    /// <summary>Between two places, the short way round.</summary>
    public static StageOrbit Between(StageOrbit a, StageOrbit b, float t) => new()
    {
        Yaw = Around(a.Yaw + Around(b.Yaw - a.Yaw) * t), Pitch = a.Pitch + (b.Pitch - a.Pitch) * t,
        Distance = a.Distance * MathF.Pow(b.Distance / a.Distance, t), Target = Vector3.Lerp(a.Target, b.Target, t), Flat = b.Flat, Fov = b.Fov,
    };

    static float Around(float degrees)
    {
        degrees %= 360;
        return degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees;
    }
}

/// <summary>What the handles of the 3D editor need to know: where a ray meets an axis or a plane, and how turns add up.</summary>
public static class StageHandles
{
    const float Deg = MathF.PI / 180;

    /// <summary>How far along an axis the point closest to a ray is; null when both run side by side.</summary>
    public static float? AlongAxis(Vector3 origin, Vector3 direction, Vector3 through, Vector3 axis)
    {
        var (d, a) = (Vector3.Normalize(direction), Vector3.Normalize(axis));
        var b = Vector3.Dot(a, d);
        var slope = 1 - b * b;
        if (slope < 1e-3f) return null;
        var w = through - origin;
        return (b * Vector3.Dot(d, w) - Vector3.Dot(a, w)) / slope;
    }

    /// <summary>Where a ray meets a plane; null when it never does or the plane is seen from its edge.</summary>
    public static Vector3? OnPlane(Vector3 origin, Vector3 direction, Vector3 through, Vector3 normal)
    {
        var slope = Vector3.Dot(Vector3.Normalize(direction), Vector3.Normalize(normal));
        if (MathF.Abs(slope) < 0.02f) return null;
        var along = Vector3.Dot(through - origin, Vector3.Normalize(normal)) / slope;
        return along > 0 ? origin + Vector3.Normalize(direction) * along : null;
    }

    /// <summary>The turn of an object as a matrix, in the order the stage applies it.</summary>
    public static Matrix4x4 Rotation(double x, double y, double z) =>
        Matrix4x4.CreateRotationX((float)x * Deg) * Matrix4x4.CreateRotationY((float)y * Deg) * Matrix4x4.CreateRotationZ((float)z * Deg);

    /// <summary>The three angles of a turn. Every turn has two answers: the one closest to <paramref name="near"/> is given, so the numbers never jump.</summary>
    public static Vector3 Angles(in Matrix4x4 m, Vector3 near = default)
    {
        var sinY = Math.Clamp(-m.M13, -1, 1);
        Vector3 a;
        if (MathF.Abs(sinY) > 0.99999f)
        {
            // Looking straight up or down X and Z are the same turn: all of it goes to X.
            var z = near.Z * Deg;
            var rest = m * Matrix4x4.CreateRotationZ(-z);
            a = new Vector3(MathF.Atan2(-rest.M32, rest.M22) / Deg, MathF.Asin(sinY) / Deg, near.Z);
            return new Vector3(Near(a.X, near.X), Near(a.Y, near.Y), a.Z);
        }
        a = new Vector3(MathF.Atan2(m.M23, m.M33), MathF.Asin(sinY), MathF.Atan2(m.M12, m.M11)) / Deg;
        var b = new Vector3(a.X + 180, 180 - a.Y, a.Z + 180);
        a = new Vector3(Near(a.X, near.X), Near(a.Y, near.Y), Near(a.Z, near.Z));
        b = new Vector3(Near(b.X, near.X), Near(b.Y, near.Y), Near(b.Z, near.Z));
        return Vector3.DistanceSquared(a, near) <= Vector3.DistanceSquared(b, near) + 0.01f ? a : b;
    }

    static float Near(float angle, float near) => angle + 360 * MathF.Round((near - angle) / 360);

    /// <summary>The angles after turning around an axis of the stage.</summary>
    public static Vector3 Turned(Vector3 angles, Vector3 axis, double degrees) =>
        Angles(Rotation(angles.X, angles.Y, angles.Z) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), (float)degrees * Deg), angles);

    /// <summary>The nearest step, for snapping.</summary>
    public static double Snap(double value, double step) => step > 0 ? Math.Round(value / step) * step : value;
}
