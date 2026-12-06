using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Glowline.Services;

/// <summary>
/// Makes a double click on a .glow file in Explorer open Glowline with that visualizer loaded.
/// It only writes this user's own file-type keys (HKCU\Software\Classes) and never touches the machine-wide ones.
/// </summary>
public static class GlowFileAssociation
{
    const string Extension = ".glow";
    const string ProgId = "Glowline.Visualizer";

    public static bool IsGlowPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first .glow file named in the command line, as a full path, or null.</summary>
    public static string? FromArguments(string[] args)
    {
        foreach (var arg in args.Where(IsGlowPath))
        {
            try
            {
                var full = Path.GetFullPath(arg);
                if (File.Exists(full)) return full;
            }
            catch
            {
                // A malformed path is simply not a file to open.
            }
        }
        return null;
    }

    /// <summary>True for a development build, which must not become the program that opens .glow files.</summary>
    static bool IsDevelopmentBuild(string exe)
    {
        var folder = Path.GetDirectoryName(exe) ?? "";
        return folder.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) ||
               folder.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase);
    }

    public static void EnsureRegistered()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe) || IsDevelopmentBuild(exe)) return;
            if (!string.Equals(Path.GetFileName(exe), "Glowline.exe", StringComparison.OrdinalIgnoreCase)) return;

            var command = $"\"{exe}\" \"%1\"";
            var changed = false;
            changed |= Set($@"Software\Classes\{Extension}", null, ProgId);
            changed |= Set($@"Software\Classes\{ProgId}", null, "Glowline visualizer");
            changed |= Set($@"Software\Classes\{ProgId}\DefaultIcon", null, $"\"{exe}\",0");
            changed |= Set($@"Software\Classes\{ProgId}\shell\open\command", null, command);
            if (changed)
            {
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
                Log.Write("file association: .glow opens with " + exe);
            }
        }
        catch (Exception ex)
        {
            Log.Write("file association: " + ex.Message);
        }
    }

    static bool Set(string subKey, string? name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey);
        if (key is null) return false;
        if (key.GetValue(name) is string current && string.Equals(current, value, StringComparison.Ordinal)) return false;
        key.SetValue(name, value);
        return true;
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}

/// <summary>
/// A second copy of Glowline (started by double-clicking a .glow file while the app is already running)
/// leaves the file name here and wakes the first copy, which loads it.
/// </summary>
public static class GlowOpenRequests
{
    static string Folder => Path.Combine(SettingsService.DataDir, "open-requests");

    public static void Post(string path)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(temp, path);
            File.Move(temp, Path.ChangeExtension(temp, ".request"));
        }
        catch (Exception ex)
        {
            Log.Write("open request: " + ex.Message);
        }
    }

    /// <summary>Takes every waiting request (oldest first); only real .glow files are returned.</summary>
    public static string[] TakeAll()
    {
        try
        {
            if (!Directory.Exists(Folder)) return Array.Empty<string>();
            var result = new System.Collections.Generic.List<string>();
            foreach (var file in new DirectoryInfo(Folder).GetFiles("*.request").OrderBy(f => f.CreationTimeUtc).Take(8))
            {
                try
                {
                    var path = File.ReadAllText(file.FullName).Trim();
                    file.Delete();
                    if (GlowFileAssociation.IsGlowPath(path) && File.Exists(path)) result.Add(Path.GetFullPath(path));
                }
                catch
                {
                }
            }
            return result.ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
