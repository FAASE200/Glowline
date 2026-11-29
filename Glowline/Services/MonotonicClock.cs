using System;
using System.Diagnostics;

namespace Glowline.Services;

/// <summary>
/// A clock for measuring intervals (timers, frame time, retry delays). It looks
/// like <see cref="DateTime.Now"/> but never jumps: a daylight-saving change,
/// a time sync or a manual clock change can't make a deadline wait for hours
/// or skip it. Don't use it to show the time of day.
/// </summary>
public static class MonotonicClock
{
    static readonly DateTime Origin = DateTime.UtcNow;
    static readonly long Start = Stopwatch.GetTimestamp();

    public static DateTime Now => Origin + Stopwatch.GetElapsedTime(Start);
}
