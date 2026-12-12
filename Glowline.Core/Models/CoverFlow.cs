using System;

namespace Glowline.Models;

/// <summary>
/// The motion of the animated cover background (the Apple Music style): a few large copies of the cover drift on
/// slow orbits and turn, each at its own pace, under a heavy blur. Positions come from time alone, so the motion is
/// smooth at any frame rate and can be tested without a window.
/// </summary>
public static class CoverFlow
{
    /// <summary>Where one copy of the cover is: center (0..1 of the stage), size (share of the stage width) and angle in degrees.</summary>
    public readonly record struct Piece(double X, double Y, double Size, double Angle);

    readonly record struct Path(double Cx, double Cy, double Radius, double OrbitSeconds, double Phase, double DegreesPerSecond, double Size);

    // A big slow base that covers everything, then four blobs in the corners on their own orbits.
    static readonly Path[] Paths =
    {
        new(0.50, 0.50, 0.04, 61, 0.0, 3.2, 1.45),
        new(0.24, 0.28, 0.13, 37, 0.7, 7.5, 0.78),
        new(0.78, 0.26, 0.11, 43, 2.1, -6.0, 0.72),
        new(0.28, 0.78, 0.14, 53, 4.0, 5.0, 0.80),
        new(0.76, 0.74, 0.12, 31, 5.3, -8.0, 0.74),
    };

    public static int Count => Paths.Length;

    /// <param name="time">Seconds of motion so far (the music can make it run faster).</param>
    public static Piece At(int index, double time)
    {
        var p = Paths[Math.Clamp(index, 0, Paths.Length - 1)];
        if (!double.IsFinite(time)) time = 0;
        var a = p.Phase + time * 2 * Math.PI / p.OrbitSeconds;
        // An ellipse a little wider than tall, like the window.
        var x = p.Cx + p.Radius * Math.Cos(a);
        var y = p.Cy + p.Radius * 0.8 * Math.Sin(a * 1.3);
        var angle = (p.Phase * 57.3 + time * p.DegreesPerSecond) % 360;
        // A slow breathing of the size keeps the blobs from looking pasted on.
        var size = p.Size * (1 + 0.06 * Math.Sin(a * 0.7 + p.Phase));
        return new Piece(x, y, size, angle);
    }

    /// <summary>How fast the motion runs with the music: 1 when calm, up to 1 + <paramref name="boost"/> on a hit.</summary>
    public static double Speed(double level, double boost)
    {
        level = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        boost = double.IsFinite(boost) ? Math.Clamp(boost, 0, 6) : 0;
        return 1 + boost * level;
    }
}
