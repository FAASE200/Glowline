using System;
using System.Windows.Media;

namespace Glowline.Services;

/// <summary>Decides, on the first launch, whether this computer should start in low resources mode.</summary>
public static class DeviceProfile
{
    const long LowMemoryBytes = 6L * 1024 * 1024 * 1024;

    /// <summary>True for machines that struggle with blur, glow and 120 fps lyrics: few cores, little RAM or no GPU acceleration.</summary>
    public static bool IsLowEnd(out string reason)
    {
        var cores = Environment.ProcessorCount;
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var tier = RenderCapability.Tier >> 16;
        reason = $"cores={cores} ram={memory / (1024 * 1024)}MB tier={tier}";
        return cores <= 4 || (memory > 0 && memory < LowMemoryBytes) || tier < 2;
    }
}
