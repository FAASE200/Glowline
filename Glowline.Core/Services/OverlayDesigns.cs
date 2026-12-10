using System;

namespace Glowline.Services;

/// <summary>
/// The looks of the overlays: 1 List, 2 Subtitles, 3 Card (both the OBS page and the floating window) and, only for the
/// floating window on the desktop, 4 Compact and 5 Edge.
/// </summary>
public static class OverlayDesigns
{
    /// <summary>Looks of the floating window.</summary>
    public const int Count = 5;

    /// <summary>Looks of the OBS page.</summary>
    public const int ObsCount = 3;

    public static int Clamp(int design, int max = Count) => Math.Clamp(design, 1, max);

    /// <summary>Key of the design in the language files: OverlayDesign{n}, OverlayDesign{n}Hint.</summary>
    public static string NameKey(int design) => "OverlayDesign" + Clamp(design);
}
