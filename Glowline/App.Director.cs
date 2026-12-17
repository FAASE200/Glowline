using System;
using System.Globalization;
using System.IO;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// This project makes two programs. Glowline plays the lyrics and the designs; Glowline Director makes the designs.
// They keep their settings apart and share the library.
public partial class App
{
#if DIRECTOR
    public static bool IsDirector => true;
#else
    public static bool IsDirector => false;
#endif

    public static string ProductName => IsDirector ? "Glowline Director" : "Glowline";

    static string InstanceName => IsDirector ? "GlowlineDirector_SingleInstance" : "Glowline_SingleInstance";
    static string ShowEventName => IsDirector ? "GlowlineDirector_Show" : "Glowline_Show";

    /// <summary>The Director keeps its settings in a folder of its own and is always in English.</summary>
    static void PrepareDirector(string? dataDirOverride)
    {
        if (string.IsNullOrWhiteSpace(dataDirOverride))
            StoragePaths.DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glowline Director");
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = english;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = english;
    }

    /// <summary>A tool for work has smaller corners than the player.</summary>
    void TightenCorners()
    {
        foreach (var (key, radius) in new[] { ("Panel", 8), ("Menu", 8), ("Window", 8), ("Control", 5), ("Segment", 4), ("SegmentBar", 6), ("Thumb", 6), ("Section", 6), ("Button", 5), ("Check", 4) })
            Resources["UiRadius" + key] = new System.Windows.CornerRadius(radius);
    }

    /// <summary>Saves the design on the screen as the one to open next time.</summary>
    public static void PersistActiveDesign()
    {
        if (SnapshotMode) return;
        Settings.Settings.ActiveDesign = DesignService.Clone(Designs.Active);
        Settings.ScheduleSave();
    }

    public static void Quit(bool restartUpdate = false)
    {
        IsExiting = true;
        Settings.Save();
        Updates?.ApplyPendingOnExit(restartUpdate);
        Tray?.Dispose();
        Tray = null;
        Current.Shutdown();
    }

    void StartDirector(string? open)
    {
        // Something to edit from the first moment.
        Designs.Active.Visualizer.Enabled = true;
        Primary = new FullscreenWindow(Settings, Media, Lyrics, CoverArt, AnimatedCover);
        Lyrics.Sample = new SampleSong();
        Lyrics.OnSnapshot(new SessionSnapshot());
        Primary.OpenDirector();
        SplashScreen.Close();
        Primary.SyncAiAccess();
        AppPair.RememberMe();
        if (open is not null) _ = Primary.OpenGlowFileAsync(open);
        _ = InitMediaAsync();
        if (Environment.GetEnvironmentVariable("GLOWLINE_QA_START") is { Length: > 0 } folder) _ = CheckStartAsync(folder);
    }

    /// <summary>GLOWLINE_QA_START=folder: an ordinary start, pictures of the editor and of the preview, and an ordinary exit.</summary>
    static async System.Threading.Tasks.Task CheckStartAsync(string folder)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(5000);
            Directory.CreateDirectory(folder);
            SnapshotWindow(Primary!, Path.Combine(folder, "start.png"), System.Windows.Media.Colors.Black);
            Log.Write("start: " + Primary!.DebugStart());
            Primary.DebugPreview(true);
            await System.Threading.Tasks.Task.Delay(1500);
            SnapshotWindow(Primary, Path.Combine(folder, "preview.png"), System.Windows.Media.Colors.Black);
            Log.Write("preview: " + Primary.DebugStart());
            Primary.DebugPreview(false);
            await System.Threading.Tasks.Task.Delay(1000);
            SnapshotWindow(Primary, Path.Combine(folder, "back.png"), System.Windows.Media.Colors.Black);
            Log.Write("back: " + Primary.DebugStart());
        }
        catch (Exception ex)
        {
            Log.Write("start check: " + ex);
        }
        Quit();
    }
}
