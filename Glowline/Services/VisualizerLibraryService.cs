using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Glowline.Models;

namespace Glowline.Services;

public sealed record VisualizerLibraryEntry(string Id, string Name, byte[]? PreviewPng, DateTime SavedAt);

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

    public VisualizerLibraryService() : this(Path.Combine(SettingsService.DataDir, "visualizers"))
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
        var clean = CleanName(name);
        var id = "viz-" + Guid.NewGuid().ToString("N")[..16];
        var profile = new DesignProfile { Id = id, Name = clean };
        profile.Visualizer.CopyFrom(visualizer);
        profile.Visualizer.Enabled = true;
        var target = Path.Combine(LibraryDirectory, id + ".glow");
        await GlowPackageService.ExportAsync(profile, previewPng, target, ct).ConfigureAwait(false);
        return new VisualizerLibraryEntry(id, clean, previewPng, File.GetLastWriteTimeUtc(target));
    }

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
                    pkg.PreviewPng, File.GetLastWriteTimeUtc(file)));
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

    string PathFor(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var trimmed = id.Trim();
        if (trimmed.Contains("..") || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"Invalid visualizer id: '{trimmed}'.", nameof(id));
        return Path.Combine(LibraryDirectory, trimmed + ".glow");
    }
}
