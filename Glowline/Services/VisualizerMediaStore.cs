using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Glowline.Models;

namespace Glowline.Services;

/// <summary>
/// Folder that holds the user's own visualizer backgrounds (image, GIF or
/// video). Files are named after a hash of their content, so the same
/// background imported twice is stored once and a design only needs to keep
/// the bare file name.
/// </summary>
public static class VisualizerMediaStore
{
    public const long MaxImageBytes = 40L * 1024 * 1024;
    public const long MaxVideoBytes = 150L * 1024 * 1024;

    static readonly Dictionary<string, VisualizerBackgroundKind> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = VisualizerBackgroundKind.Image,
        [".jpg"] = VisualizerBackgroundKind.Image,
        [".jpeg"] = VisualizerBackgroundKind.Image,
        [".bmp"] = VisualizerBackgroundKind.Image,
        [".webp"] = VisualizerBackgroundKind.Image,
        [".gif"] = VisualizerBackgroundKind.Gif,
        [".mp4"] = VisualizerBackgroundKind.Video,
        [".m4v"] = VisualizerBackgroundKind.Video,
        [".mov"] = VisualizerBackgroundKind.Video,
        [".wmv"] = VisualizerBackgroundKind.Video,
        [".webm"] = VisualizerBackgroundKind.Video,
        [".avi"] = VisualizerBackgroundKind.Video,
    };

    static string? _directoryOverride;

    public static string Directory
    {
        get => _directoryOverride ?? Path.Combine(SettingsService.DataDir, "visualizer");
        set => _directoryOverride = value;
    }

    public static IEnumerable<string> SupportedExtensions => Extensions.Keys;

    public static string OpenFileFilter =>
        "Images, GIF, video|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.mp4;*.m4v;*.mov;*.wmv;*.webm;*.avi";

    public static VisualizerBackgroundKind? KindForFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        return Extensions.TryGetValue(Path.GetExtension(fileName), out var kind) ? kind : null;
    }

    public static long MaxBytesFor(VisualizerBackgroundKind kind) =>
        kind == VisualizerBackgroundKind.Video ? MaxVideoBytes : MaxImageBytes;

    /// <summary>Returns the name unchanged when it is a plain, supported file name; otherwise "".</summary>
    public static string SanitizeFileName(string? fileName)
    {
        var name = fileName?.Trim() ?? "";
        if (name.Length is 0 or > 96) return "";
        if (name.Contains("..") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
            return "";
        return KindForFile(name) is null ? "" : name;
    }

    /// <summary>Full path of a stored background, or null when it is missing.</summary>
    public static string? Resolve(string? fileName)
    {
        var name = SanitizeFileName(fileName);
        if (name.Length == 0) return null;
        var path = Path.Combine(Directory, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>A font family list such as "Georgia" or "Cascadia Mono, Consolas"; "" when it is not plausible.</summary>
    public static string SanitizeFontName(string? value)
    {
        var name = value?.Trim() ?? "";
        if (name.Length is 0 or > 96) return "";
        foreach (var c in name)
            if (char.IsControl(c) || c is '/' or '\\' or '#' or '"' or '<' or '>') return "";
        return name;
    }

    public static bool IsHexColor(string? value)
    {
        if (value is null || value.Length is not (7 or 9) || value[0] != '#') return false;
        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
        }
        return true;
    }

    /// <summary>Copies a user-picked file into the media folder and returns its stored name.</summary>
    public static async Task<string> ImportFileAsync(string sourcePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (KindForFile(extension) is not { } kind)
            throw new InvalidDataException("This file type is not supported as a visualizer background.");
        var info = new FileInfo(sourcePath);
        if (!info.Exists) throw new FileNotFoundException("The background file does not exist.", sourcePath);
        if (info.Length <= 0 || info.Length > MaxBytesFor(kind))
            throw new InvalidDataException(
                $"The background file must be smaller than {MaxBytesFor(kind) / (1024 * 1024)} MB.");

        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            0x10000, useAsync: true);
        return await StoreAsync(source, extension, MaxBytesFor(kind), ct).ConfigureAwait(false);
    }

    /// <summary>Writes a stream into the media folder (hash-named) and returns the stored name.</summary>
    public static async Task<string> StoreAsync(Stream source, string extension, long maxBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        extension = extension.ToLowerInvariant();
        if (KindForFile(extension) is null)
            throw new InvalidDataException($"Unsupported background type '{extension}'.");

        System.IO.Directory.CreateDirectory(Directory);
        var temp = Path.Combine(Directory, $".incoming-{Guid.NewGuid():N}.tmp");
        try
        {
            string hash;
            using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             0x10000, useAsync: true))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[0x10000];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                        throw new InvalidDataException(
                            $"The background file must be smaller than {maxBytes / (1024 * 1024)} MB.");
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                if (total == 0) throw new InvalidDataException("The background file is empty.");
                hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant()[..24];
            }

            var name = "bg-" + hash + extension;
            var final = Path.Combine(Directory, name);
            if (File.Exists(final)) File.Delete(temp);
            else File.Move(temp, final);
            temp = null;
            return name;
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); } catch { /* the temp file may not exist */ }
            }
        }
    }
}
