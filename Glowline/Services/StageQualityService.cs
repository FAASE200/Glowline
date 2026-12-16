using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Rendering.Stage;

namespace Glowline.Services;

/// <summary>
/// The 3D quality of this computer. Automatic is the default: it looks at the graphics card, times a hidden test
/// picture once and remembers the answer until the card or the screen changes. The user can pick any level instead.
/// </summary>
public static class StageQualityService
{
    static StageHardware? _hardware;
    static bool _measuring;
    // The level the card could really hold while playing; it lasts until the app closes or the choice changes.
    static StageQualityLevel? _lowered;

    /// <summary>The settings in use changed (a choice, the measurement finished or the card could not keep up).</summary>
    public static event Action? Changed;

    static AppSettings Saved => App.Settings.Settings;

    public static StageHardware? Hardware => _hardware;
    public static bool Measuring => _measuring;
    public static StageQualityLevel Choice => Enum.IsDefined(Saved.StageQuality) ? Saved.StageQuality : StageQualityLevel.Auto;

    /// <summary>The best level for this computer, or null while it is not known yet.</summary>
    public static StageQualityLevel? Best =>
        Saved.StageAutoLevel is > StageQualityLevel.Auto and < StageQualityLevel.Custom && Saved.StageAutoKey.Length > 0 ? Saved.StageAutoLevel : null;

    /// <summary>The level being drawn right now.</summary>
    public static StageQualityLevel Level
    {
        get
        {
            var level = Choice;
            if (level == StageQualityLevel.Auto)
            {
                // The low resources mode asks for nothing heavy; a level picked by hand still wins.
                if (App.LowResources) return StageQualityLevel.Still;
                // Until the test finishes, start from the safe middle.
                level = Best ?? StageQualityLevel.Medium;
                if (_lowered is { } low && low < level) level = low;
            }
            return level;
        }
    }

    public static bool WasLowered => Choice == StageQualityLevel.Auto && _lowered is { } low && low < (Best ?? StageQualityLevel.Medium);

    public static StageSettings Settings
    {
        get
        {
            if (Level != StageQualityLevel.Custom) return StageQuality.Preset(Level);
            Saved.StageCustom ??= new StageSettings();
            Saved.StageCustom.Normalize();
            return Saved.StageCustom;
        }
    }

    /// <summary>WPF itself draws with the processor: there is no card to share pictures with.</summary>
    public static bool NoCard => RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly || RenderCapability.Tier >> 16 < 2
        || _hardware is { Software: true };

    public static void Choose(StageQualityLevel level)
    {
        if (level == StageQualityLevel.Custom && Choice != StageQualityLevel.Custom) Saved.StageCustom = Settings.Clone();
        Saved.StageQuality = level;
        _lowered = null;
        Save();
    }

    /// <summary>Changes one detail: the level becomes Custom, starting from what was on screen.</summary>
    public static void Edit(Action<StageSettings> change)
    {
        var settings = Settings.Clone();
        change(settings);
        settings.Normalize();
        Saved.StageCustom = settings;
        Saved.StageQuality = StageQualityLevel.Custom;
        _lowered = null;
        Save();
    }

    static void Save()
    {
        App.Settings.ScheduleSave();
        Changed?.Invoke();
    }

    /// <summary>The card cannot keep up while a song plays: one step down, only in Automatic.</summary>
    public static void Lower()
    {
        if (Choice != StageQualityLevel.Auto || Level <= StageQualityLevel.Still) return;
        _lowered = StageQuality.Lower(Level);
        Log.Write($"3D quality lowered to {_lowered}: the graphics card was falling behind");
        Changed?.Invoke();
    }

    /// <summary>Finds the best level for this computer once (and again when the card or the screen is another one).</summary>
    public static async Task EnsureAsync(int width, int height, bool again = false)
    {
        if (_measuring) return;
        _measuring = true;
        try
        {
            // The long side first, so turning a tablet does not count as another screen.
            var (w, h) = (Math.Max(width, height), Math.Min(width, height));
            var hardware = await Task.Run(() => StageProbe.Read(w, h, NativeMethods.PrimaryRefreshRate()));
            _hardware = hardware;
            var key = $"{hardware.Adapter}|{w}x{h}@{hardware.RefreshRate}|1";
            if (!again && key == Saved.StageAutoKey && Best is not null)
            {
                _hardware = hardware with { MeasuredMs = Saved.StageAutoMs };
                return;
            }
            if (again) Changed?.Invoke();
            if (!NoCard) hardware = await Task.Run(() => StageProbe.Measure(hardware));
            _hardware = hardware;
            _lowered = null;
            Saved.StageAutoLevel = NoCard ? StageQualityLevel.Still : StageQuality.Recommend(hardware);
            Saved.StageAutoMs = Math.Round(hardware.MeasuredMs, 3);
            Saved.StageAutoKey = key;
            App.Settings.ScheduleSave();
            Log.Write(FormattableString.Invariant($"3D quality for this computer: {Saved.StageAutoLevel} ({hardware.Adapter}, {hardware.DedicatedMemory >> 20} MB, {w}x{h}@{hardware.RefreshRate}, test picture {hardware.MeasuredMs:F2} ms)"));
        }
        catch (Exception ex)
        {
            Log.Write("3D quality: " + ex.Message);
        }
        finally
        {
            _measuring = false;
            Changed?.Invoke();
        }
    }
}
