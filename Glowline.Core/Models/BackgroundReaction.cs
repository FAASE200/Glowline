using System;

namespace Glowline.Models;

/// <summary>What the music does to the background right now.</summary>
/// <param name="Zoom">Scale of the background (1 = as set).</param>
/// <param name="Speed">Multiplier of the video or GIF playback speed (1 = as set).</param>
/// <param name="Flash">Opacity of a white flash over the background (0 = none).</param>
/// <param name="Shake">How far the background may jitter, as a share of the window.</param>
public readonly record struct BackgroundMotion(double Zoom, double Speed, double Flash, double Shake)
{
    public static BackgroundMotion Still => new(1, 1, 0, 0);
}

/// <summary>
/// The background's own reaction to the music: one smoothed level from one part of the music (the beat, the bass,
/// the tempo...) drives a zoom, a faster playback, a flash and a shake. With every amount at zero it is off and the
/// renderer does no work for it. No UI, no clock: time comes in with every call.
/// </summary>
public static class BackgroundReaction
{
    public static readonly StudioRange Zoom = new(0, 0.5, 0);
    public static readonly StudioRange Speed = new(0, 3, 0);
    public static readonly StudioRange Flash = new(0, 1, 0);
    public static readonly StudioRange Shake = new(0, 1, 0);
    public static readonly StudioRange Smooth = new(0, 1, 0.35);

    /// <summary>The fastest a video may play once the music speeds it up (players stutter beyond this).</summary>
    public const double MaxPlaybackRate = 4;

    public static bool IsOn(DesignVisualizer v) =>
        v.BackgroundReactZoom > 0 || v.BackgroundReactSpeed > 0 || v.BackgroundReactFlash > 0 || v.BackgroundReactShake > 0;

    public static void Normalize(DesignVisualizer v)
    {
        if (!Enum.IsDefined(v.BackgroundReactSource)) v.BackgroundReactSource = ReactionSource.Beat;
        v.BackgroundReactZoom = Zoom.Clamp(v.BackgroundReactZoom);
        v.BackgroundReactSpeed = Speed.Clamp(v.BackgroundReactSpeed);
        v.BackgroundReactFlash = Flash.Clamp(v.BackgroundReactFlash);
        v.BackgroundReactShake = Shake.Clamp(v.BackgroundReactShake);
        v.BackgroundReactSmooth = Smooth.Clamp(v.BackgroundReactSmooth);
    }

    /// <summary>
    /// Moves the smoothed level toward the music's signal: quick to rise, slower to fall (longer as
    /// <paramref name="smooth"/> grows), like the layer reactions.
    /// </summary>
    public static double Step(double level, double signal, double dt, double smooth)
    {
        if (!double.IsFinite(level)) level = 0;
        var target = double.IsFinite(signal) ? Math.Clamp(signal, 0, 1) : 0;
        dt = double.IsFinite(dt) ? Math.Clamp(dt, 0, 0.25) : 0;
        if (dt <= 0) return Math.Clamp(level, 0, 1);
        var tau = target > level ? 0.015 : 0.03 + Smooth.Clamp(smooth) * 0.6;
        level += (target - level) * (1 - Math.Exp(-dt / tau));
        return level < 0.0005 ? 0 : Math.Clamp(level, 0, 1);
    }

    /// <summary>What a level (0 to 1) does to the background with this design's amounts.</summary>
    public static BackgroundMotion Motion(DesignVisualizer v, double level)
    {
        level = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        var shake = Shake.Clamp(v.BackgroundReactShake) * level * 0.02;
        // A shaking background zooms in a little more so its edges never show.
        var zoom = 1 + Zoom.Clamp(v.BackgroundReactZoom) * level + shake * 2;
        var speed = 1 + Speed.Clamp(v.BackgroundReactSpeed) * level;
        return new BackgroundMotion(zoom, speed, Flash.Clamp(v.BackgroundReactFlash) * level * 0.6, shake);
    }
}
