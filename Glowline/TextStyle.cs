using System;
using Glowline.Models;

namespace Glowline;

public static class TextStyle
{
    public static double ScrollRate(AppSettings settings) =>
        Math.Max(5, 18 - Math.Clamp(settings.AnimationSoftness, 0, 100) * 0.12);
}
