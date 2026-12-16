using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Glowline.Models;

namespace Glowline.Services;

public sealed record VisualizerLibraryEntry(string Id, string Name, byte[]? PreviewPng, DateTime SavedAt, bool Has3D = false);

/// <summary>
/// The user's saved visualizers: each one is a .glow package holding the
/// visualizer settings, its background file and a small preview picture.
/// Kept apart from the design library so applying one never touches the
/// regular design settings.
/// </summary>
public sealed class VisualizerLibraryService
{
    public const int MaxNameLength = 48;

    public string LibraryDirectory { get; }

    /// <summary>Glowline and Glowline Director show the same designs, so both use this folder.</summary>
    public static string SharedDirectory => App.IsDirector && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GLOWLINE_DATA_DIR"))
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Glowline", "visualizers")
        : Path.Combine(SettingsService.DataDir, "visualizers");

    public VisualizerLibraryService() : this(SharedDirectory)
    {
    }

    public VisualizerLibraryService(string libraryDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryDirectory);
        LibraryDirectory = Path.GetFullPath(libraryDirectory);
    }

    public async Task<VisualizerLibraryEntry> SaveAsync(string name, DesignVisualizer visualizer, byte[]? previewPng,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(visualizer);
        Directory.CreateDirectory(LibraryDirectory);
        var id = NewId();
        var target = Path.Combine(LibraryDirectory, id + ".glow");
        var clean = await ExportAsync(name, visualizer, previewPng, target, ct).ConfigureAwait(false);
        return new VisualizerLibraryEntry(id, clean, previewPng, File.GetLastWriteTimeUtc(target), visualizer.Stage.HasObjects);
    }

    /// <summary>Writes a visualizer as a .glow file anywhere (to share it); returns the name it got.</summary>
    public static async Task<string> ExportAsync(string name, DesignVisualizer visualizer, byte[]? previewPng, string path,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(visualizer);
        var clean = CleanName(name);
        var profile = new DesignProfile { Id = Guid.NewGuid().ToString("N"), Name = clean };
        profile.Visualizer.CopyFrom(visualizer);
        profile.Visualizer.Enabled = true;
        await GlowPackageService.ExportAsync(profile, previewPng, path, ct).ConfigureAwait(false);
        return clean;
    }

    /// <summary>
    /// Adds a .glow someone shared. It is fully checked first (a broken or hostile file
    /// is refused), then copied into the library as is.
    /// </summary>
    public async Task<VisualizerLibraryEntry> ImportAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        // A shared file is checked end to end (and the user is asked about videos and fonts) before it is kept.
        await GlowPackageService.VerifyAsync(path, ct).ConfigureAwait(false);
        var pkg = await GlowPackageService.ImportAsync(path, ct, includeBackground: false).ConfigureAwait(false);
        Directory.CreateDirectory(LibraryDirectory);
        var id = NewId();
        var target = Path.Combine(LibraryDirectory, id + ".glow");
        await Task.Run(() => File.Copy(path, target), ct).ConfigureAwait(false);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
        return new VisualizerLibraryEntry(id, CleanName(pkg.Profile.Name), pkg.PreviewPng, File.GetLastWriteTimeUtc(target), pkg.Profile.Visualizer.Stage.HasObjects);
    }

    /// <summary>Gives a saved visualizer a new name (its settings and files stay the same).</summary>
    public async Task RenameAsync(string id, string name, CancellationToken ct = default)
    {
        var path = PathFor(id);
        var pkg = await GlowPackageService.ImportAsync(path, ct).ConfigureAwait(false);
        var written = File.GetLastWriteTimeUtc(path);
        await ExportAsync(name, pkg.Profile.Visualizer, pkg.PreviewPng, path, ct).ConfigureAwait(false);
        // Renaming keeps its place in the list.
        File.SetLastWriteTimeUtc(path, written);
    }

    /// <summary>Overwrites a saved visualizer with new settings, keeping its name.</summary>
    public async Task ReplaceAsync(string id, DesignVisualizer visualizer, byte[]? previewPng, CancellationToken ct = default)
    {
        var path = PathFor(id);
        var pkg = await GlowPackageService.ImportAsync(path, ct, includeBackground: false).ConfigureAwait(false);
        await ExportAsync(pkg.Profile.Name, visualizer, previewPng, path, ct).ConfigureAwait(false);
    }

    public async Task<VisualizerLibraryEntry> DuplicateAsync(string id, string copyName, CancellationToken ct = default)
    {
        var pkg = await GlowPackageService.ImportAsync(PathFor(id), ct).ConfigureAwait(false);
        return await SaveAsync(copyName, pkg.Profile.Visualizer, pkg.PreviewPng, ct).ConfigureAwait(false);
    }

    /// <summary>Copies a saved visualizer's file somewhere else (to share it).</summary>
    public Task CopyToAsync(string id, string destination, CancellationToken ct = default)
    {
        var source = PathFor(id);
        return Task.Run(() => File.Copy(source, destination, overwrite: true), ct);
    }

    static string NewId() => "viz-" + Guid.NewGuid().ToString("N")[..16];

    /// <summary>Saved visualizers, newest first. Backgrounds are not unpacked here.</summary>
    public async Task<IReadOnlyList<VisualizerLibraryEntry>> ListAsync(CancellationToken ct = default)
    {
        var result = new List<VisualizerLibraryEntry>();
        if (!Directory.Exists(LibraryDirectory)) return result;

        foreach (var file in Directory.GetFiles(LibraryDirectory, "*.glow")
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var pkg = await GlowPackageService.ImportAsync(file, ct, includeBackground: false).ConfigureAwait(false);
                result.Add(new VisualizerLibraryEntry(Path.GetFileNameWithoutExtension(file), pkg.Profile.Name,
                    pkg.PreviewPng, File.GetLastWriteTimeUtc(file), pkg.Profile.Visualizer.Stage.HasObjects));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
                // One broken file must not hide the rest of the library.
                Log.Write($"[VisualizerLibrary] Skipping '{Path.GetFileName(file)}': {ex.Message}");
            }
        }
        return result;
    }

    /// <summary>Loads a saved visualizer with its background copied into the media folder.</summary>
    public async Task<DesignVisualizer> LoadAsync(string id, CancellationToken ct = default)
    {
        var pkg = await GlowPackageService.ImportAsync(PathFor(id), ct).ConfigureAwait(false);
        return pkg.Profile.Visualizer;
    }

    public Task DeleteAsync(string id, CancellationToken ct = default)
    {
        var path = PathFor(id);
        return Task.Run(() =>
        {
            if (File.Exists(path)) File.Delete(path);
        }, ct);
    }

    public static string CleanName(string? name)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > MaxNameLength) clean = clean[..MaxNameLength].TrimEnd();
        return clean.Length == 0 ? "Visualizer" : clean;
    }

    /// <summary>The file of a saved design.</summary>
    public string FileOf(string id) => PathFor(id);

    /// <summary>The saved design a file is, or null when it is not one of this library.</summary>
    public string? IdOf(string path)
    {
        var full = Path.GetFullPath(path);
        return string.Equals(Path.GetDirectoryName(full), LibraryDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetExtension(full), ".glow", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(full) : null;
    }

    string PathFor(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var trimmed = id.Trim();
        if (trimmed.Contains("..") || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"Invalid visualizer id: '{trimmed}'.", nameof(id));
        return Path.Combine(LibraryDirectory, trimmed + ".glow");
    }
}
