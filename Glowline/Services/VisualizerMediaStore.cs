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

    static readonly string[] FontWeights = { "Light", "Normal", "Medium", "SemiBold", "Bold", "Black" };

    public static string SanitizeFontWeight(string? value)
    {
        foreach (var weight in FontWeights)
            if (string.Equals(weight, value, StringComparison.Ordinal)) return weight;
        return "SemiBold";
    }

    /// <summary>"" (automatic) or a valid hex color.</summary>
    public static string OptionalColor(string? value) => IsHexColor(value) ? value! : "";

    public const int MaxCreditsFormatLength = 120;

    /// <summary>A credits template; an empty or invalid one falls back to the default.</summary>
    public static string SanitizeCreditsFormat(string? value)
    {
        var text = value ?? "";
        if (text.Length > MaxCreditsFormatLength) text = text[..MaxCreditsFormatLength];
        var clean = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
            if (c == '\n' || !char.IsControl(c)) clean.Append(c);
        var result = clean.ToString();
        return result.Trim().Length == 0 ? DesignVisualizer.DefaultCreditsFormat : result;
    }

    // ------------------------------------------------------------------
    // The user's own font files (TrueType / OpenType)

    public const long MaxFontBytes = 20L * 1024 * 1024;

    public static string FontFileFilter => "Fonts|*.ttf;*.otf";

    public static bool IsFontExtension(string? fileNameOrExtension)
    {
        var ext = Path.GetExtension(fileNameOrExtension ?? "");
        if (ext.Length == 0) ext = fileNameOrExtension ?? "";
        return string.Equals(ext, ".ttf", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".otf", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns the name unchanged when it is a plain .ttf/.otf file name; otherwise "".</summary>
    public static string SanitizeFontFileName(string? fileName)
    {
        var name = fileName?.Trim() ?? "";
        if (name.Length is 0 or > 96) return "";
        if (name.Contains("..") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.IndexOfAny(new[] { '/', '\\', ':', '#' }) >= 0)
            return "";
        return IsFontExtension(name) ? name : "";
    }

    /// <summary>Full path of a stored font file, or null when it is missing.</summary>
    public static string? ResolveFont(string? fileName)
    {
        var name = SanitizeFontFileName(fileName);
        if (name.Length == 0) return null;
        var path = Path.Combine(Directory, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>True when the bytes start like a TrueType or OpenType font.</summary>
    public static bool LooksLikeFont(ReadOnlySpan<byte> head) =>
        head.Length >= 4 &&
        ((head[0] == 0 && head[1] == 1 && head[2] == 0 && head[3] == 0) ||
         (head[0] == 'O' && head[1] == 'T' && head[2] == 'T' && head[3] == 'O') ||
         (head[0] == 't' && head[1] == 'r' && head[2] == 'u' && head[3] == 'e'));

    /// <summary>Copies a font file into the media folder (hash-named) and returns its stored name.</summary>
    public static async Task<string> StoreFontAsync(Stream source, string extension, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        extension = extension.ToLowerInvariant();
        if (!IsFontExtension(extension)) throw new InvalidDataException("Only .ttf and .otf fonts are supported.");
        using var buffer = new MemoryStream();
        var chunk = new byte[0x10000];
        int read;
        while ((read = await source.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxFontBytes)
                throw new InvalidDataException($"The font file must be smaller than {MaxFontBytes / (1024 * 1024)} MB.");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        if (!LooksLikeFont(bytes)) throw new InvalidDataException("This file is not a TrueType or OpenType font.");

        System.IO.Directory.CreateDirectory(Directory);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..24];
        var name = "font-" + hash + extension;
        var final = Path.Combine(Directory, name);
        if (!File.Exists(final))
        {
            var temp = Path.Combine(Directory, $".incoming-{Guid.NewGuid():N}.tmp");
            await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
            try { File.Move(temp, final); }
            catch (IOException) when (File.Exists(final)) { File.Delete(temp); }
        }
        return name;
    }

    // ------------------------------------------------------------------
    // 3D models: whatever the user brings is kept as one plain .glb

    /// <summary>Returns the name unchanged when it is the plain name of a stored model; otherwise "".</summary>
    public static string SanitizeModelName(string? fileName)
    {
        var name = fileName?.Trim() ?? "";
        if (name.Length is < 5 or > 96 || name.Contains("..") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(new[] { '/', '\\', ':', '#' }) >= 0) return "";
        return name.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) ? name : "";
    }

    /// <summary>Full path of a stored model, or null when it is missing.</summary>
    public static string? ResolveModel(string? fileName)
    {
        var name = SanitizeModelName(fileName);
        if (name.Length == 0) return null;
        var path = Path.Combine(Directory, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Opens a model file of the user and keeps only what is drawn of it. Throws <see cref="ModelException"/> when it can't.</summary>
    public static Task<string> ImportModelAsync(string path, IModelPictures pictures) =>
        Task.Run(() => StoreModel(ModelReader.ReadFile(path, pictures)));

    /// <summary>Writes a model into the media folder (hash-named) and returns its stored name.</summary>
    public static string StoreModel(SolidModel model)
    {
        var bytes = GltfFile.Write(model);
        System.IO.Directory.CreateDirectory(Directory);
        var name = "model-" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..24] + ".glb";
        var final = Path.Combine(Directory, name);
        if (File.Exists(final)) return name;
        var temp = Path.Combine(Directory, $".incoming-{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(temp, bytes);
        try { File.Move(temp, final); }
        catch (IOException) when (File.Exists(final)) { File.Delete(temp); }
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
