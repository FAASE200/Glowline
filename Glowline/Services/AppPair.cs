using System;
using System.Diagnostics;
using System.IO;

namespace Glowline.Services;

/// <summary>
/// Glowline and Glowline Director are two programs that share the library of designs. This is how each one finds and
/// opens the other: next to itself, or where the other one was the last time it ran.
/// </summary>
public static class AppPair
{
    public const string Player = "Glowline.exe", Editor = "GlowlineDirector.exe";

    static string NoteFor(string exe) => Path.Combine(Path.GetDirectoryName(VisualizerLibraryService.SharedDirectory)!, "apps", Path.ChangeExtension(exe, ".path"));

    /// <summary>Leaves word of where this program is.</summary>
    public static void RememberMe()
    {
        try
        {
            if (Environment.ProcessPath is not { } me || !IsOne(me, App.IsDirector ? Editor : Player)) return;
            var note = NoteFor(Path.GetFileName(me));
            if (File.Exists(note) && File.ReadAllText(note).Trim() == me) return;
            Directory.CreateDirectory(Path.GetDirectoryName(note)!);
            File.WriteAllText(note, me);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write("app pair: " + ex.Message);
        }
    }

    /// <summary>Where the other program is, or null.</summary>
    public static string? Find(string exe)
    {
        if (Path.GetDirectoryName(Environment.ProcessPath) is { } here && Path.Combine(here, exe) is var beside && File.Exists(beside)) return beside;
        try
        {
            var note = NoteFor(exe);
            // Only a program with that very name is ever started.
            return File.Exists(note) && File.ReadAllText(note).Trim() is { Length: < 400 } path && IsOne(path, exe) && File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write("app pair: " + ex.Message);
            return null;
        }
    }

    internal static bool IsOne(string path, string exe) => Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && string.Equals(Path.GetFileName(path), exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens the other program, with a design when one is given. False when it is not on this computer.</summary>
    public static bool Open(string exe, string? design)
    {
        if (Find(exe) is not { } path) return false;
        try
        {
            var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
            if (design is not null) start.ArgumentList.Add(design);
            using var started = Process.Start(start);
            Log.Write($"app pair: opened {exe}");
            return started is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Write("app pair: " + ex.Message);
            return false;
        }
    }
}
