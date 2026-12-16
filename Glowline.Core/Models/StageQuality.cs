namespace Glowline.Models;

/// <summary>How well the 3D stage is drawn. It belongs to the computer, never to a design.</summary>
public enum StageQualityLevel { Auto, Still, Low, Medium, High, Ultra, Custom }

/// <summary>What each level turns on. FramesPerSecond 0 follows the app's own frame rate.</summary>
public sealed class StageSettings
{
    /// <summary>Picture size of the stage against the screen's (0.4 to 1).</summary>
    public double Resolution { get; set; } = 1;
    /// <summary>Smooth edges: samples per pixel (1, 2, 4 or 8).</summary>
    public int Antialiasing { get; set; } = 4;
    /// <summary>Side of the shadow picture; 0 without shadows.</summary>
    public int Shadows { get; set; } = 2048;
    public bool Glow { get; set; } = true;
    public int FramesPerSecond { get; set; }

    public StageSettings Clone() => (StageSettings)MemberwiseClone();

    public bool SameAs(StageSettings o) => Math.Abs(Resolution - o.Resolution) < 0.001 && Antialiasing == o.Antialiasing
        && Shadows == o.Shadows && Glow == o.Glow && FramesPerSecond == o.FramesPerSecond;

    public void Normalize()
    {
        Resolution = double.IsFinite(Resolution) ? Math.Clamp(Resolution, 0.4, 1) : 1;
        Antialiasing = Antialiasing >= 8 ? 8 : Antialiasing >= 4 ? 4 : Antialiasing >= 2 ? 2 : 1;
        Shadows = Shadows <= 0 ? 0 : Shadows <= 512 ? 512 : Shadows <= 1024 ? 1024 : Shadows <= 2048 ? 2048 : 4096;
        FramesPerSecond = FramesPerSecond <= 0 ? 0 : Math.Clamp(FramesPerSecond, 15, 240);
    }
}

/// <summary>What the app knows about this computer's graphics.</summary>
/// <param name="MeasuredMs">Time the graphics card took for one test picture at High, at this screen size; 0 when not measured.</param>
public sealed record StageHardware(string Adapter, bool Software, long DedicatedMemory, int Cores, long Memory,
    int Width, int Height, int RefreshRate, double MeasuredMs)
{
    public double Pixels => Math.Max(1.0, (double)Width * Height);
}

/// <summary>Picks the best settings a computer can hold. Pure rules, apart from the graphics card, so they can be tested.</summary>
public static class StageQuality
{
    const long GB = 1024L * 1024 * 1024;

    public static StageSettings Preset(StageQualityLevel level) => level switch
    {
        StageQualityLevel.Low => new() { Resolution = 0.6, Antialiasing = 2, Shadows = 0, Glow = false, FramesPerSecond = 30 },
        StageQualityLevel.Medium => new() { Resolution = 0.8, Antialiasing = 2, Shadows = 1024, Glow = true, FramesPerSecond = 60 },
        StageQualityLevel.Ultra => new() { Resolution = 1, Antialiasing = 8, Shadows = 4096, Glow = true, FramesPerSecond = 0 },
        _ => new() { Resolution = 1, Antialiasing = 4, Shadows = 2048, Glow = true, FramesPerSecond = 0 },
    };

    /// <summary>
    /// The level for this computer. A measured time decides; the hardware only sets the ceiling, or an
    /// estimate when nothing could be measured. The stage may use about a sixth of a frame, because the lyrics,
    /// the background and other programs need the card too.
    /// </summary>
    public static StageQualityLevel Recommend(StageHardware hw)
    {
        if (hw.Software) return StageQualityLevel.Still;
        var ceiling = hw.Cores <= 2 || hw.Memory is > 0 and < 4 * GB ? StageQualityLevel.Low
            : hw.DedicatedMemory < GB ? StageQualityLevel.High
            : StageQualityLevel.Ultra;
        StageQualityLevel level;
        if (hw.MeasuredMs > 0 && double.IsFinite(hw.MeasuredMs))
        {
            var budget = 1000.0 / Math.Clamp(FrameRate(hw.RefreshRate), 30, 240) / 6;
            level = hw.MeasuredMs <= budget * 0.4 ? StageQualityLevel.Ultra
                : hw.MeasuredMs <= budget ? StageQualityLevel.High
                : hw.MeasuredMs <= budget * 2.5 ? StageQualityLevel.Medium
                : hw.MeasuredMs <= budget * 12 ? StageQualityLevel.Low
                : StageQualityLevel.Still;
        }
        else
        {
            var big = hw.Pixels > 2560.0 * 1440 * 1.1;
            level = hw.DedicatedMemory >= 6 * GB ? (big ? StageQualityLevel.High : StageQualityLevel.Ultra)
                : hw.DedicatedMemory >= 3 * GB ? (big ? StageQualityLevel.Medium : StageQualityLevel.High)
                : hw.DedicatedMemory >= GB ? StageQualityLevel.Medium
                : big || hw.Cores <= 4 ? StageQualityLevel.Low : StageQualityLevel.Medium;
        }
        return level > ceiling ? ceiling : level;
    }

    /// <summary>The app draws at half the refresh rate on fast screens.</summary>
    static double FrameRate(int refresh) => refresh <= 0 ? 60 : refresh >= 100 ? refresh / 2.0 : refresh;

    /// <summary>One step down, for a card that cannot keep up while a song plays.</summary>
    public static StageQualityLevel Lower(StageQualityLevel level) => level switch
    {
        StageQualityLevel.Ultra => StageQualityLevel.High,
        StageQualityLevel.High => StageQualityLevel.Medium,
        StageQualityLevel.Medium => StageQualityLevel.Low,
        _ => StageQualityLevel.Still,
    };
}

/// <summary>
/// Watches how long the card takes and says when the level is too much. One slow moment is not enough:
/// most pictures of a whole window of time must be late.
/// </summary>
public sealed class StageGovernor
{
    const double WindowSeconds = 4;
    int _frames, _late;
    double _time;

    public void Reset() { _frames = _late = 0; _time = 0; }

    public bool ShouldLower(double pictureMs, double frameMs, double elapsedSeconds)
    {
        if (!double.IsFinite(pictureMs) || !double.IsFinite(elapsedSeconds) || frameMs <= 0) return false;
        _frames++;
        if (pictureMs > frameMs * 0.5) _late++;
        _time += Math.Clamp(elapsedSeconds, 0, 0.5);
        if (_time < WindowSeconds) return false;
        var lower = _frames >= 20 && _late > _frames * 0.6;
        Reset();
        return lower;
    }
}
