using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Glowline.Models;

namespace Glowline.Services;

public sealed class GlowPackage
{
    public required DesignProfile Profile { get; init; }
    public byte[]? PreviewPng { get; init; }
}

/// <summary>
/// Reads and writes the .glow format (ZIP: manifest.json + optional preview.png
/// + optional background.&lt;ext&gt; and font.&lt;ext&gt; with the visualizer's own files).
/// Validation is strict on purpose: an imported package must never be able
/// to carry impossible values or malicious paths into the active design.
/// </summary>
public static class GlowPackageService
{
    public const string FormatId = "glowline.glow";
    public const int SchemaVersion = 1;

    // A visualizer background (a looped video at most) is the only large entry.
    const long MaxZipBytes = VisualizerMediaStore.MaxVideoBytes + 25L * 1024 * 1024;
    const long MaxUncompressedBytes = VisualizerMediaStore.MaxVideoBytes + 64L * 1024 * 1024;
    const long MaxManifestBytes = 1024 * 1024;
    const long MaxPreviewBytes = 8L * 1024 * 1024;
    const int MaxEntries = 32;
    const string ManifestName = "manifest.json";
    const string PreviewName = "preview.png";
    const string BackgroundPrefix = "background";
    const string FontPrefix = "font";
    static readonly HashSet<string> ValidFontWeights = new(StringComparer.Ordinal)
    {
        "Light", "Normal", "Medium", "SemiBold", "Bold", "Black",
    };

    public static async Task ExportAsync(DesignProfile profile, byte[]? previewPng, string path, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (profile.Name.Length > 200 || profile.Author.Length > 200 || profile.Description.Length > 2000)
            throw new InvalidDataException("The design name, author or description exceeds the maximum allowed length.");

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(dir)) throw new IOException($"Invalid destination path: '{path}'.");
        Directory.CreateDirectory(dir);

        if (previewPng is { Length: > 0 })
        {
            if (previewPng.Length > MaxPreviewBytes)
                throw new InvalidDataException("The preview image exceeds the maximum allowed size.");
            if (!IsPng(previewPng))
                throw new InvalidDataException("The preview image is not a valid PNG.");
        }

        // The visualizer's background travels inside the package so a shared
        // design looks the same on another computer.
        var backgroundPath = VisualizerMediaStore.Resolve(profile.Visualizer?.BackgroundFile);
        var backgroundEntry = backgroundPath is null
            ? null
            : BackgroundPrefix + Path.GetExtension(backgroundPath).ToLowerInvariant();
        if (backgroundPath is not null &&
            new FileInfo(backgroundPath).Length > VisualizerMediaStore.MaxBytesFor(
                VisualizerMediaStore.KindForFile(backgroundPath) ?? VisualizerBackgroundKind.Image))
            throw new InvalidDataException("The visualizer background exceeds the maximum allowed size.");

        // A visualizer font of the user's own travels the same way.
        var fontPath = VisualizerMediaStore.ResolveFont(profile.Visualizer?.LyricsFontFile);
        var fontEntry = fontPath is null ? null : FontPrefix + Path.GetExtension(fontPath).ToLowerInvariant();
        if (fontPath is not null && new FileInfo(fontPath).Length > VisualizerMediaStore.MaxFontBytes)
            throw new InvalidDataException("The visualizer font exceeds the maximum allowed size.");

        var json = BuildManifestJson(profile, backgroundEntry, fontEntry);
        ParseManifest(json);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       0x10000, useAsync: true))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false))
            {
                await WriteEntryAsync(zip, ManifestName, Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                if (previewPng is { Length: > 0 })
                    await WriteEntryAsync(zip, PreviewName, previewPng, ct).ConfigureAwait(false);
                if (backgroundPath is not null && backgroundEntry is not null)
                {
                    // Images and videos are already compressed: storing them is faster and no bigger.
                    var entry = zip.CreateEntry(backgroundEntry, CompressionLevel.NoCompression);
                    using var target = entry.Open();
                    using var source = new FileStream(backgroundPath, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 0x10000, useAsync: true);
                    await source.CopyToAsync(target, ct).ConfigureAwait(false);
                }
                if (fontPath is not null && fontEntry is not null)
                    await WriteEntryAsync(zip, fontEntry, await File.ReadAllBytesAsync(fontPath, ct).ConfigureAwait(false), ct)
                        .ConfigureAwait(false);
            }

            if (File.Exists(path)) File.Replace(tempPath, path, null, ignoreMetadataErrors: true);
            else File.Move(tempPath, path);
            tempPath = null;
        }
        finally
        {
            if (tempPath is not null)
            {
                try { File.Delete(tempPath); } catch { /* el temporal puede no haberse creado */ }
            }
        }
    }

    /// <param name="includeBackground">
    /// When true the visualizer background is copied into the visualizer media
    /// folder and the profile points at it. Listing the library passes false
    /// so it never touches large media files.
    /// </param>
    public static async Task<GlowPackage> ImportAsync(string path, CancellationToken ct = default,
        bool includeBackground = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The design package does not exist.", fullPath);

        var info = new FileInfo(fullPath);
        if (info.Length > MaxZipBytes)
            throw new InvalidDataException($"The file exceeds the {MaxZipBytes / (1024 * 1024)} MB limit.");

        // The archive is read straight from disk (a background video can be large).
        // Nothing is extracted unless every entry passed validation.
        using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            0x10000, useAsync: true);
        using var zip = OpenValidatedArchive(file, ct);

        var manifestEntry = zip.Entries[0]; // OpenValidatedArchive guarantees that entry 0 is manifest.json
        string manifestJson;
        using (var reader = new StreamReader(ReadEntryCapped(manifestEntry, MaxManifestBytes, ManifestName), Encoding.UTF8))
            manifestJson = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

        var profile = ParseManifest(manifestJson);

        byte[]? preview = null;
        var previewEntry = zip.GetEntry(PreviewName);
        if (previewEntry is not null)
        {
            using (var stream = ReadEntryCapped(previewEntry, MaxPreviewBytes, PreviewName))
                preview = stream.ToArray();
            if (!IsPng(preview))
                throw new InvalidDataException("preview.png is not a valid PNG.");
        }

        var visualizer = profile.Visualizer;
        var backgroundEntry = visualizer.BackgroundFile.Length > 0 ? zip.GetEntry(visualizer.BackgroundFile) : null;
        if (backgroundEntry is null || !includeBackground)
        {
            // Without its file the visualizer falls back to its solid color.
            if (backgroundEntry is null)
            {
                visualizer.BackgroundFile = "";
                visualizer.BackgroundKind = VisualizerBackgroundKind.Color;
            }
        }
        else
        {
            var extension = Path.GetExtension(backgroundEntry.FullName);
            var kind = VisualizerMediaStore.KindForFile(extension) ?? VisualizerBackgroundKind.Image;
            using var entryStream = backgroundEntry.Open();
            visualizer.BackgroundFile = await VisualizerMediaStore.StoreAsync(entryStream, extension,
                VisualizerMediaStore.MaxBytesFor(kind), ct).ConfigureAwait(false);
            visualizer.BackgroundKind = kind;
        }

        var fontEntry = visualizer.LyricsFontFile.Length > 0 ? zip.GetEntry(visualizer.LyricsFontFile) : null;
        if (fontEntry is null)
        {
            if (visualizer.LyricsFontFile.Length > 0)
            {
                // Without its file the font falls back to the design's own.
                visualizer.LyricsFontFile = "";
                visualizer.LyricsFont = "";
            }
        }
        else if (includeBackground)
        {
            using var fontStream = fontEntry.Open();
            visualizer.LyricsFontFile = await VisualizerMediaStore.StoreFontAsync(fontStream,
                Path.GetExtension(fontEntry.FullName), ct).ConfigureAwait(false);
        }

        return new GlowPackage { Profile = profile, PreviewPng = preview };
    }

    static bool IsBackgroundEntryName(string name) =>
        name.StartsWith(BackgroundPrefix + ".", StringComparison.Ordinal) &&
        name.Length > BackgroundPrefix.Length + 1 &&
        string.Equals(name, BackgroundPrefix + Path.GetExtension(name).ToLowerInvariant(), StringComparison.Ordinal) &&
        VisualizerMediaStore.KindForFile(name) is not null;

    static bool IsFontEntryName(string name) =>
        name is "font.ttf" or "font.otf";

    static async Task WriteEntryAsync(ZipArchive zip, string name, byte[] data, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
        using var stream = entry.Open();
        await stream.WriteAsync(data, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    static ZipArchive OpenValidatedArchive(Stream ms, CancellationToken ct)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The file is not a valid .glow package.", ex);
        }

        using (zip)
        {
            if (zip.Entries.Count == 0 || zip.Entries.Count > MaxEntries)
                throw new InvalidDataException($"The package must have between 1 and {MaxEntries} entries (it has {zip.Entries.Count}).");

            if (!string.Equals(zip.Entries[0].FullName, ManifestName, StringComparison.Ordinal))
                throw new InvalidDataException($"The first entry must be '{ManifestName}'.");

            long total = 0;
            var backgrounds = 0;
            var fonts = 0;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                if (name.Contains("..") || name.Contains('\\') || name.Contains('/')
                    || (name.IndexOf(':') >= 0) || !names.Add(name))
                    throw new InvalidDataException($"Path not allowed inside the package: '{name}'.");
                var isBackground = IsBackgroundEntryName(name);
                var isFont = IsFontEntryName(name);
                if (!string.Equals(name, ManifestName, StringComparison.Ordinal)
                    && !string.Equals(name, PreviewName, StringComparison.Ordinal)
                    && !isBackground && !isFont)
                    throw new InvalidDataException($"Unknown entry in the package: '{name}'.");
                if (isFont)
                {
                    if (++fonts > 1)
                        throw new InvalidDataException("The package carries more than one visualizer font.");
                    if (entry.Length > VisualizerMediaStore.MaxFontBytes)
                        throw new InvalidDataException("The visualizer font exceeds the maximum allowed size.");
                }
                else if (isBackground)
                {
                    if (++backgrounds > 1)
                        throw new InvalidDataException("The package carries more than one visualizer background.");
                    var kind = VisualizerMediaStore.KindForFile(name) ?? VisualizerBackgroundKind.Image;
                    if (entry.Length > VisualizerMediaStore.MaxBytesFor(kind))
                        throw new InvalidDataException("The visualizer background exceeds the maximum allowed size.");
                }
                else if (entry.Length > MaxPreviewBytes + MaxManifestBytes)
                {
                    throw new InvalidDataException("An entry exceeds the allowed uncompressed size.");
                }
                if (entry.Length > MaxUncompressedBytes)
                    throw new InvalidDataException("An entry exceeds the allowed uncompressed size.");
                total += entry.Length;
                ct.ThrowIfCancellationRequested();
            }
            if (total > MaxUncompressedBytes)
                throw new InvalidDataException($"The uncompressed content exceeds the {MaxUncompressedBytes / (1024 * 1024)} MB limit.");
        }

        // The using block above only validated; it is reopened for the actual read.
        ms.Position = 0;
        return new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true);
    }

    static MemoryStream ReadEntryCapped(ZipArchiveEntry entry, long cap, string label)
    {
        var buffer = new MemoryStream();
        using (var stream = entry.Open())
        {
            var chunk = new byte[0x10000];
            long read = 0;
            int n;
            while ((n = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                read += n;
                if (read > cap)
                    throw new InvalidDataException($"'{label}' exceeds the maximum allowed size.");
                buffer.Write(chunk, 0, n);
            }
        }
        buffer.Position = 0;
        return buffer;
    }

    static string BuildManifestJson(DesignProfile p, string? backgroundEntry, string? fontEntry = null)
    {
        var sb = new StringBuilder(2048);
        sb.Append('{');
        Str(sb, "format", FormatId); sb.Append(',');
        sb.Append("\"schemaVersion\":").Append(SchemaVersion).Append(',');
        sb.Append("\"exportedAt\":\"").Append(DateTimeOffset.UtcNow.ToString("O")).Append("\",");
        sb.Append("\"profile\":");
        AppendProfile(sb, p, backgroundEntry, fontEntry);
        sb.Append('}');
        return sb.ToString();
    }

    static void AppendProfile(StringBuilder sb, DesignProfile p, string? backgroundEntry, string? fontEntry)
    {
        sb.Append('{');
        Num(sb, "schemaVersion", p.SchemaVersion); sb.Append(',');
        Str(sb, "id", p.Id); sb.Append(',');
        Str(sb, "name", p.Name); sb.Append(',');
        Str(sb, "author", p.Author); sb.Append(',');
        Str(sb, "description", p.Description); sb.Append(',');
        Str(sb, "layout", p.Layout.ToString()); sb.Append(',');

        sb.Append("\"palette\":{");
        Str(sb, "backgroundColor", p.Palette.BackgroundColor); sb.Append(',');
        Str(sb, "backgroundSecondaryColor", p.Palette.BackgroundSecondaryColor); sb.Append(',');
        Num(sb, "gradientAngle", p.Palette.GradientAngle); sb.Append(',');
        Str(sb, "textColor", p.Palette.TextColor); sb.Append(',');
        Str(sb, "secondaryTextColor", p.Palette.SecondaryTextColor); sb.Append(',');
        Str(sb, "accentColor", p.Palette.AccentColor); sb.Append(',');
        Str(sb, "lyricActiveColor", p.Palette.LyricActiveColor); sb.Append(',');
        Str(sb, "lyricInactiveColor", p.Palette.LyricInactiveColor); sb.Append(',');
        Bool(sb, "autoContrast", p.Palette.AutoContrast); sb.Append(',');
        Bool(sb, "coverFusion", p.Palette.CoverFusion);
        sb.Append("},\"typography\":{");
        Str(sb, "fontFamily", p.Typography.FontFamily); sb.Append(',');
        Str(sb, "fontWeight", p.Typography.FontWeight); sb.Append(',');
        Num(sb, "titleSize", p.Typography.TitleSize); sb.Append(',');
        Num(sb, "artistSize", p.Typography.ArtistSize); sb.Append(',');
        Num(sb, "lyricSize", p.Typography.LyricSize); sb.Append(',');
        Num(sb, "lineHeight", p.Typography.LineHeight);
        sb.Append("},\"lyrics\":{");
        Str(sb, "alignment", p.Lyrics.Alignment.ToString()); sb.Append(',');
        Num(sb, "widthPercent", p.Lyrics.WidthPercent); sb.Append(',');
        Num(sb, "spacing", p.Lyrics.Spacing); sb.Append(',');
        Num(sb, "verticalOffset", p.Lyrics.VerticalOffset); sb.Append(',');
        Num(sb, "inactiveOpacity", p.Lyrics.InactiveOpacity); sb.Append(',');
        Bool(sb, "showBackingVocals", p.Lyrics.ShowBackingVocals); sb.Append(',');
        Bool(sb, "introDots", p.Lyrics.IntroDots); sb.Append(',');
        Bool(sb, "interludeSeparation", p.Lyrics.InterludeSeparation);
        sb.Append("},\"artwork\":{");
        Bool(sb, "visible", p.Artwork.Visible); sb.Append(',');
        Num(sb, "sizePercent", p.Artwork.SizePercent); sb.Append(',');
        Num(sb, "animatedSizePercent", p.Artwork.AnimatedSizePercent); sb.Append(',');
        Num(sb, "cornerRadius", p.Artwork.CornerRadius); sb.Append(',');
        Num(sb, "borderThickness", p.Artwork.BorderThickness); sb.Append(',');
        Num(sb, "shadowOpacity", p.Artwork.ShadowOpacity); sb.Append(',');
        Bool(sb, "fusion", p.Artwork.Fusion);
        sb.Append("},\"background\":{");
        Str(sb, "kind", p.Background.Kind.ToString()); sb.Append(',');
        Num(sb, "blur", p.Background.Blur); sb.Append(',');
        Num(sb, "dim", p.Background.Dim); sb.Append(',');
        Num(sb, "coverScale", p.Background.CoverScale); sb.Append(',');
        Str(sb, "particles", p.Background.Particles.ToString()); sb.Append(',');
        Num(sb, "particleIntensity", p.Background.ParticleIntensity); sb.Append(',');
        Bool(sb, "beatReactive", p.Background.BeatReactive);
        sb.Append("},\"animations\":{");
        Str(sb, "wordAnimation", p.Animations.WordAnimation.ToString()); sb.Append(',');
        Num(sb, "wordDurationMs", p.Animations.WordDurationMs); sb.Append(',');
        Num(sb, "wordIntensity", p.Animations.WordIntensity); sb.Append(',');
        Str(sb, "verseTransition", p.Animations.VerseTransition.ToString()); sb.Append(',');
        Num(sb, "transitionDurationMs", p.Animations.TransitionDurationMs); sb.Append(',');
        Str(sb, "coverAnimation", p.Animations.CoverAnimation.ToString()); sb.Append(',');
        Num(sb, "coverIntensity", p.Animations.CoverIntensity); sb.Append(',');
        Str(sb, "easing", p.Animations.Easing.ToString());
        sb.Append("},\"controls\":{");
        Bool(sb, "showTransport", p.Controls.ShowTransport); sb.Append(',');
        Bool(sb, "showProgress", p.Controls.ShowProgress); sb.Append(',');
        Bool(sb, "showMetadata", p.Controls.ShowMetadata); sb.Append(',');
        Bool(sb, "showTitle", p.Controls.ShowTitle); sb.Append(',');
        Num(sb, "cornerRadius", p.Controls.CornerRadius); sb.Append(',');
        Str(sb, "chromeStyle", p.Controls.ChromeStyle.ToString());
        sb.Append("},\"visualizer\":{");
        var v = p.Visualizer ?? new DesignVisualizer();
        Bool(sb, "enabled", v.Enabled); sb.Append(',');
        Str(sb, "backgroundKind", (backgroundEntry is null ? VisualizerBackgroundKind.Color : v.BackgroundKind).ToString()); sb.Append(',');
        Str(sb, "backgroundColor", v.BackgroundColor); sb.Append(',');
        Str(sb, "backgroundFile", backgroundEntry ?? ""); sb.Append(',');
        Num(sb, "backgroundDim", v.BackgroundDim); sb.Append(',');
        Bool(sb, "showCredits", v.ShowCredits); sb.Append(',');
        Num(sb, "creditsSize", v.CreditsSize); sb.Append(',');
        Str(sb, "creditsAnimation", v.CreditsAnimation.ToString()); sb.Append(',');
        Num(sb, "lyricsX", v.LyricsX); sb.Append(',');
        Num(sb, "lyricsY", v.LyricsY); sb.Append(',');
        Num(sb, "lyricsWidthPercent", v.LyricsWidthPercent); sb.Append(',');
        Num(sb, "lyricsScale", v.LyricsScale); sb.Append(',');
        Str(sb, "lyricsFont", v.LyricsFont); sb.Append(',');
        Str(sb, "verseTransition", v.VerseTransition.ToString()); sb.Append(',');
        Str(sb, "lyricsColorMode", v.LyricsColorMode.ToString()); sb.Append(',');
        Str(sb, "lyricsColor", v.LyricsColor); sb.Append(',');
        Bool(sb, "lyricsBackdrop", v.LyricsBackdrop); sb.Append(',');
        Str(sb, "backgroundFit", v.BackgroundFit.ToString()); sb.Append(',');
        Num(sb, "backgroundZoom", v.BackgroundZoom); sb.Append(',');
        Num(sb, "backgroundFocusX", v.BackgroundFocusX); sb.Append(',');
        Num(sb, "backgroundFocusY", v.BackgroundFocusY); sb.Append(',');
        Num(sb, "backgroundBlur", v.BackgroundBlur); sb.Append(',');
        Num(sb, "backgroundVignette", v.BackgroundVignette); sb.Append(',');
        Num(sb, "backgroundSpeed", v.BackgroundSpeed); sb.Append(',');
        Bool(sb, "backgroundBlurredBars", v.BackgroundBlurredBars); sb.Append(',');
        Str(sb, "lyricsFontFile", fontEntry ?? ""); sb.Append(',');
        Str(sb, "lyricsWeight", v.LyricsWeight); sb.Append(',');
        Str(sb, "lyricsAlign", v.LyricsAlign.ToString()); sb.Append(',');
        Str(sb, "lyricsCase", v.LyricsCase.ToString()); sb.Append(',');
        Num(sb, "lyricsHeightPercent", v.LyricsHeightPercent); sb.Append(',');
        Num(sb, "lyricsLineHeight", v.LyricsLineHeight); sb.Append(',');
        Num(sb, "lyricsSpacing", v.LyricsSpacing); sb.Append(',');
        Num(sb, "lyricsInactiveOpacity", v.LyricsInactiveOpacity); sb.Append(',');
        Str(sb, "lyricsHighlightColor", v.LyricsHighlightColor); sb.Append(',');
        Num(sb, "lyricsShadow", v.LyricsShadow); sb.Append(',');
        Num(sb, "veilOpacity", v.VeilOpacity); sb.Append(',');
        Num(sb, "veilWidth", v.VeilWidth); sb.Append(',');
        Num(sb, "veilHeight", v.VeilHeight); sb.Append(',');
        Num(sb, "veilSoftness", v.VeilSoftness); sb.Append(',');
        Str(sb, "veilColor", v.VeilColor); sb.Append(',');
        Num(sb, "creditsX", v.CreditsX); sb.Append(',');
        Num(sb, "creditsY", v.CreditsY); sb.Append(',');
        Str(sb, "creditsAlign", v.CreditsAlign.ToString()); sb.Append(',');
        Str(sb, "creditsFormat", v.CreditsFormat); sb.Append(',');
        Str(sb, "creditsColor", v.CreditsColor); sb.Append(',');
        Num(sb, "creditsSpeed", v.CreditsSpeed); sb.Append(',');
        Str(sb, "creditsCase", v.CreditsCase.ToString());
        sb.Append("},");
        Bool(sb, "reduceMotion", p.ReduceMotion);
        sb.Append('}');
    }

    static void Str(StringBuilder sb, string key, string value)
    {
        sb.Append('"').Append(key).Append("\":\"");
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    static void Num(StringBuilder sb, string key, double value)
    {
        sb.Append('"').Append(key).Append("\":")
          .Append(value.ToString("R", CultureInfo.InvariantCulture));
    }

    static void Bool(StringBuilder sb, string key, bool value)
    {
        sb.Append('"').Append(key).Append("\":").Append(value ? "true" : "false");
    }

    static DesignProfile ParseManifest(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, ExternalHttp.JsonOptions); }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The manifest is not valid JSON.", ex);
        }

        using (doc)
        {
            var root = RequireObject(doc.RootElement, "$");

            var format = GetRequiredString(root, "format");
            if (!string.Equals(format, FormatId, StringComparison.Ordinal) &&
                !string.Equals(format, LegacyMigration.FormerGlowFormatId, StringComparison.Ordinal))
                throw new InvalidDataException($"Unrecognized format: '{format}'.");

            var schema = GetRequiredInt(root, "schemaVersion");
            if (schema != SchemaVersion)
                throw new InvalidDataException($"schemaVersion {schema} is not supported (expected {SchemaVersion}).");

            _ = GetRequiredString(root, "exportedAt");

            if (!root.TryGetProperty("profile", out var profileElement))
                throw new InvalidDataException("The manifest is missing the required 'profile' object.");
            var p = RequireObject(profileElement, "profile");
            var profile = new DesignProfile
            {
                SchemaVersion = SchemaVersion,
                Id = SafeDesignId(GetString(p, "id", "")),
                Name = ClampLength(GetString(p, "name", "Mi diseño"), 200),
                Author = ClampLength(GetString(p, "author", ""), 200),
                Description = ClampLength(GetString(p, "description", ""), 2000),
                Layout = GetEnum<DesignLayout>(p, "layout", DesignLayout.Adaptive),
                ReduceMotion = GetBool(p, "reduceMotion", false),
            };

            if (TryGetObject(p, "palette", out var palette))
            {
                profile.Palette.BackgroundColor = GetColor(palette, "backgroundColor", profile.Palette.BackgroundColor);
                profile.Palette.BackgroundSecondaryColor = GetColor(palette, "backgroundSecondaryColor", profile.Palette.BackgroundSecondaryColor);
                profile.Palette.GradientAngle = GetDouble(palette, "gradientAngle", 0, 360, profile.Palette.GradientAngle);
                profile.Palette.TextColor = GetColor(palette, "textColor", profile.Palette.TextColor);
                profile.Palette.SecondaryTextColor = GetColor(palette, "secondaryTextColor", profile.Palette.SecondaryTextColor);
                profile.Palette.AccentColor = GetColor(palette, "accentColor", profile.Palette.AccentColor);
                profile.Palette.LyricActiveColor = GetColor(palette, "lyricActiveColor", profile.Palette.LyricActiveColor);
                profile.Palette.LyricInactiveColor = GetColor(palette, "lyricInactiveColor", profile.Palette.LyricInactiveColor);
                profile.Palette.AutoContrast = GetBool(palette, "autoContrast", profile.Palette.AutoContrast);
                profile.Palette.CoverFusion = GetBool(palette, "coverFusion", profile.Palette.CoverFusion);
            }

            if (TryGetObject(p, "typography", out var typo))
            {
                profile.Typography.FontFamily = ClampLength(GetString(typo, "fontFamily", profile.Typography.FontFamily), 128);
                var weight = GetString(typo, "fontWeight", profile.Typography.FontWeight);
                profile.Typography.FontWeight = ValidFontWeights.Contains(weight)
                    ? weight
                    : profile.Typography.FontWeight;
                profile.Typography.TitleSize = GetDouble(typo, "titleSize", 14, 48, profile.Typography.TitleSize);
                profile.Typography.ArtistSize = GetDouble(typo, "artistSize", 10, 32, profile.Typography.ArtistSize);
                profile.Typography.LyricSize = GetDouble(typo, "lyricSize", 16, 64, profile.Typography.LyricSize);
                profile.Typography.LineHeight = GetDouble(typo, "lineHeight", 0.8, 2.0, profile.Typography.LineHeight);
            }

            if (TryGetObject(p, "lyrics", out var lyrics))
            {
                profile.Lyrics.Alignment = GetEnum<DesignAlignment>(lyrics, "alignment", profile.Lyrics.Alignment);
                profile.Lyrics.WidthPercent = GetDouble(lyrics, "widthPercent", 20, 100, profile.Lyrics.WidthPercent);
                profile.Lyrics.Spacing = GetDouble(lyrics, "spacing", 0, 80, profile.Lyrics.Spacing);
                profile.Lyrics.VerticalOffset = GetDouble(lyrics, "verticalOffset", -200, 200, profile.Lyrics.VerticalOffset);
                profile.Lyrics.InactiveOpacity = GetDouble(lyrics, "inactiveOpacity", 0, 1, profile.Lyrics.InactiveOpacity);
                profile.Lyrics.ShowBackingVocals = GetBool(lyrics, "showBackingVocals", profile.Lyrics.ShowBackingVocals);
                profile.Lyrics.IntroDots = GetBool(lyrics, "introDots", profile.Lyrics.IntroDots);
                profile.Lyrics.InterludeSeparation = GetBool(lyrics, "interludeSeparation", profile.Lyrics.InterludeSeparation);
            }

            if (TryGetObject(p, "artwork", out var artwork))
            {
                profile.Artwork.Visible = GetBool(artwork, "visible", profile.Artwork.Visible);
                profile.Artwork.SizePercent = GetDouble(artwork, "sizePercent", 10, 60, profile.Artwork.SizePercent);
                profile.Artwork.AnimatedSizePercent = GetDouble(artwork, "animatedSizePercent", 10, 60, profile.Artwork.SizePercent);
                profile.Artwork.CornerRadius = GetDouble(artwork, "cornerRadius", 0, 60, profile.Artwork.CornerRadius);
                profile.Artwork.BorderThickness = GetDouble(artwork, "borderThickness", 0, 8, profile.Artwork.BorderThickness);
                profile.Artwork.ShadowOpacity = GetDouble(artwork, "shadowOpacity", 0, 1, profile.Artwork.ShadowOpacity);
                profile.Artwork.Fusion = GetBool(artwork, "fusion", profile.Artwork.Fusion);
            }

            if (TryGetObject(p, "background", out var bg))
            {
                profile.Background.Kind = GetEnum<BackgroundKind>(bg, "kind", profile.Background.Kind);
                profile.Background.Blur = GetDouble(bg, "blur", 0, 120, profile.Background.Blur);
                profile.Background.Dim = GetDouble(bg, "dim", 0, 1, profile.Background.Dim);
                profile.Background.CoverScale = GetDouble(bg, "coverScale", 0.5, 2, profile.Background.CoverScale);
                profile.Background.Particles = GetEnum<ParticleKind>(bg, "particles", profile.Background.Particles);
                profile.Background.ParticleIntensity = GetDouble(bg, "particleIntensity", 0, 2, profile.Background.ParticleIntensity);
                profile.Background.BeatReactive = GetBool(bg, "beatReactive", profile.Background.BeatReactive);
            }

            if (TryGetObject(p, "animations", out var anim))
            {
                profile.Animations.WordAnimation = GetEnum<LyricAnimation>(anim, "wordAnimation", profile.Animations.WordAnimation);
                profile.Animations.WordDurationMs = (int)GetIntInRange(anim, "wordDurationMs", 40, 400, profile.Animations.WordDurationMs);
                profile.Animations.WordIntensity = GetDouble(anim, "wordIntensity", 0, 1, profile.Animations.WordIntensity);
                profile.Animations.VerseTransition = GetEnum<VerseTransition>(anim, "verseTransition", profile.Animations.VerseTransition);
                profile.Animations.TransitionDurationMs = (int)GetIntInRange(anim, "transitionDurationMs", 100, 1200, profile.Animations.TransitionDurationMs);
                profile.Animations.CoverAnimation = GetEnum<CoverAnimation>(anim, "coverAnimation", profile.Animations.CoverAnimation);
                profile.Animations.CoverIntensity = GetDouble(anim, "coverIntensity", 0, 2, profile.Animations.CoverIntensity);
                profile.Animations.Easing = GetEnum<EasingKind>(anim, "easing", profile.Animations.Easing);
            }

            if (TryGetObject(p, "controls", out var ctl))
            {
                profile.Controls.ShowTransport = GetBool(ctl, "showTransport", profile.Controls.ShowTransport);
                profile.Controls.ShowProgress = GetBool(ctl, "showProgress", profile.Controls.ShowProgress);
                profile.Controls.ShowMetadata = GetBool(ctl, "showMetadata", profile.Controls.ShowMetadata);
                profile.Controls.ShowTitle = GetBool(ctl, "showTitle", profile.Controls.ShowTitle);
                profile.Controls.CornerRadius = GetDouble(ctl, "cornerRadius", 0, 999, profile.Controls.CornerRadius);
                profile.Controls.ChromeStyle = GetEnum<ChromeStyle>(ctl, "chromeStyle", profile.Controls.ChromeStyle);
            }

            if (TryGetObject(p, "visualizer", out var vis))
            {
                var v = profile.Visualizer;
                v.Enabled = GetBool(vis, "enabled", v.Enabled);
                v.BackgroundKind = GetEnum<VisualizerBackgroundKind>(vis, "backgroundKind", v.BackgroundKind);
                v.BackgroundColor = GetColor(vis, "backgroundColor", v.BackgroundColor);
                // Inside a package the file is always the package's own background entry.
                var file = GetString(vis, "backgroundFile", "");
                if (file.Length > 0 && !IsBackgroundEntryName(file))
                    throw new InvalidDataException($"The visualizer background '{file}' is not a valid package entry.");
                v.BackgroundFile = file;
                if (file.Length == 0) v.BackgroundKind = VisualizerBackgroundKind.Color;
                else v.BackgroundKind = VisualizerMediaStore.KindForFile(file) ?? VisualizerBackgroundKind.Color;
                v.BackgroundDim = GetDouble(vis, "backgroundDim", 0, 0.85, v.BackgroundDim);
                v.ShowCredits = GetBool(vis, "showCredits", v.ShowCredits);
                v.CreditsSize = GetDouble(vis, "creditsSize", 12, 48, v.CreditsSize);
                v.CreditsAnimation = GetEnum<VisualizerCreditsAnimation>(vis, "creditsAnimation", v.CreditsAnimation);
                v.LyricsX = GetDouble(vis, "lyricsX", 0, 1, v.LyricsX);
                v.LyricsY = GetDouble(vis, "lyricsY", 0, 1, v.LyricsY);
                v.LyricsWidthPercent = GetDouble(vis, "lyricsWidthPercent", 25, 95, v.LyricsWidthPercent);
                v.LyricsScale = GetDouble(vis, "lyricsScale", 0.6, 1.8, v.LyricsScale);
                v.LyricsFont = VisualizerMediaStore.SanitizeFontName(GetString(vis, "lyricsFont", v.LyricsFont));
                v.VerseTransition = GetEnum<VisualizerVerseTransition>(vis, "verseTransition", v.VerseTransition);
                v.LyricsColorMode = GetEnum<VisualizerLyricsColorMode>(vis, "lyricsColorMode", v.LyricsColorMode);
                v.LyricsColor = GetColor(vis, "lyricsColor", v.LyricsColor);
                v.LyricsBackdrop = GetBool(vis, "lyricsBackdrop", v.LyricsBackdrop);
                v.BackgroundFit = GetEnum<VisualizerBackgroundFit>(vis, "backgroundFit", v.BackgroundFit);
                v.BackgroundZoom = GetDouble(vis, "backgroundZoom", 1, 3, v.BackgroundZoom);
                v.BackgroundFocusX = GetDouble(vis, "backgroundFocusX", 0, 1, v.BackgroundFocusX);
                v.BackgroundFocusY = GetDouble(vis, "backgroundFocusY", 0, 1, v.BackgroundFocusY);
                v.BackgroundBlur = GetDouble(vis, "backgroundBlur", 0, 30, v.BackgroundBlur);
                v.BackgroundVignette = GetDouble(vis, "backgroundVignette", 0, 1, v.BackgroundVignette);
                v.BackgroundSpeed = GetDouble(vis, "backgroundSpeed", 0.25, 2, v.BackgroundSpeed);
                v.BackgroundBlurredBars = GetBool(vis, "backgroundBlurredBars", v.BackgroundBlurredBars);
                // Like the background, a font file is always the package's own font entry.
                var font = GetString(vis, "lyricsFontFile", "");
                if (font.Length > 0 && !IsFontEntryName(font))
                    throw new InvalidDataException($"The visualizer font '{font}' is not a valid package entry.");
                v.LyricsFontFile = font;
                var weight = GetString(vis, "lyricsWeight", v.LyricsWeight);
                if (!ValidFontWeights.Contains(weight))
                    throw new InvalidDataException($"Unknown font weight: '{weight}'.");
                v.LyricsWeight = weight;
                v.LyricsAlign = GetEnum<VisualizerTextAlign>(vis, "lyricsAlign", v.LyricsAlign);
                v.LyricsCase = GetEnum<VisualizerTextCase>(vis, "lyricsCase", v.LyricsCase);
                v.LyricsHeightPercent = GetDouble(vis, "lyricsHeightPercent", 20, 90, v.LyricsHeightPercent);
                v.LyricsLineHeight = GetDouble(vis, "lyricsLineHeight", 0.8, 2, v.LyricsLineHeight);
                v.LyricsSpacing = GetDouble(vis, "lyricsSpacing", 0, 80, v.LyricsSpacing);
                v.LyricsInactiveOpacity = GetDouble(vis, "lyricsInactiveOpacity", 0.05, 1, v.LyricsInactiveOpacity);
                v.LyricsHighlightColor = GetOptionalColor(vis, "lyricsHighlightColor", v.LyricsHighlightColor);
                v.LyricsShadow = GetDouble(vis, "lyricsShadow", 0, 1, v.LyricsShadow);
                v.VeilOpacity = GetDouble(vis, "veilOpacity", 0.05, 1, v.VeilOpacity);
                v.VeilWidth = GetDouble(vis, "veilWidth", 0.2, 3, v.VeilWidth);
                v.VeilHeight = GetDouble(vis, "veilHeight", 0.2, 3, v.VeilHeight);
                v.VeilSoftness = GetDouble(vis, "veilSoftness", 0, 1, v.VeilSoftness);
                v.VeilColor = GetOptionalColor(vis, "veilColor", v.VeilColor);
                v.CreditsX = GetDouble(vis, "creditsX", 0, 1, v.CreditsX);
                v.CreditsY = GetDouble(vis, "creditsY", 0, 1, v.CreditsY);
                v.CreditsAlign = GetEnum<VisualizerTextAlign>(vis, "creditsAlign", v.CreditsAlign);
                var creditsFormat = GetString(vis, "creditsFormat", v.CreditsFormat);
                if (creditsFormat.Length > VisualizerMediaStore.MaxCreditsFormatLength)
                    throw new InvalidDataException("The credits format is too long.");
                v.CreditsFormat = VisualizerMediaStore.SanitizeCreditsFormat(creditsFormat);
                v.CreditsColor = GetOptionalColor(vis, "creditsColor", v.CreditsColor);
                v.CreditsSpeed = GetDouble(vis, "creditsSpeed", 0.5, 2.5, v.CreditsSpeed);
                v.CreditsCase = GetEnum<VisualizerTextCase>(vis, "creditsCase", v.CreditsCase);
            }

            return profile;
        }
    }

    static JsonElement RequireObject(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"'{name}' must be a JSON object.");
        return el;
    }

    static bool TryGetObject(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        if (!parent.TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Null) return false;
        RequireObject(el, name);
        value = el;
        return true;
    }

    static string GetRequiredString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"The manifest is missing the required field '{name}'.");
        return el.GetString()!;
    }

    static int GetRequiredInt(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number
            || !el.TryGetInt32(out var v))
            throw new InvalidDataException($"The field '{name}' must be an integer.");
        return v;
    }

    static string GetString(JsonElement parent, string name, string fallback)
    {
        if (!parent.TryGetProperty(name, out var el)) return fallback;
        return el.ValueKind == JsonValueKind.String ? el.GetString() ?? fallback : fallback;
    }

    static bool GetBool(JsonElement parent, string name, bool fallback)
    {
        if (!parent.TryGetProperty(name, out var el)) return fallback;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidDataException($"The field '{name}' must be a boolean."),
        };
    }

    static double GetDouble(JsonElement parent, string name, double min, double max, double fallback)
    {
        if (!parent.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out var v) || !double.IsFinite(v))
            throw new InvalidDataException($"The field '{name}' must be a finite number.");
        if (v < min || v > max)
            throw new InvalidDataException($"The field '{name}' is out of range [{min}, {max}] (value: {v.ToString(CultureInfo.InvariantCulture)}).");
        return v;
    }

    static long GetIntInRange(JsonElement parent, string name, long min, long max, long fallback)
    {
        if (!parent.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt64(out var v))
            throw new InvalidDataException($"The field '{name}' must be an integer.");
        if (v < min || v > max)
            throw new InvalidDataException($"The field '{name}' is out of range [{min}, {max}].");
        return v;
    }

    static TEnum GetEnum<TEnum>(JsonElement parent, string name, TEnum fallback) where TEnum : struct, Enum
    {
        var raw = GetString(parent, name, "");
        if (raw.Length == 0) return fallback;
        if (Enum.TryParse<TEnum>(raw, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed))
            return parsed;
        throw new InvalidDataException($"Unknown enum value for '{name}': '{raw}'.");
    }

    static string GetColor(JsonElement parent, string name, string fallback)
    {
        var value = GetString(parent, name, fallback);
        if (!IsValidHexColor(value))
            throw new InvalidDataException($"The field '{name}' is not a valid hex color: '{value}'.");
        return value;
    }

    /// <summary>"" (automatic) or a valid hex color.</summary>
    static string GetOptionalColor(JsonElement parent, string name, string fallback)
    {
        var value = GetString(parent, name, fallback);
        if (value.Length == 0) return "";
        if (!IsValidHexColor(value))
            throw new InvalidDataException($"The field '{name}' is not a valid hex color: '{value}'.");
        return value;
    }

    static bool IsValidHexColor(string value)
    {
        if (value.Length is not (7 or 9) || value[0] != '#') return false;
        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
        }
        return true;
    }

    static bool IsPng(byte[] data) =>
        data is { Length: > 24 } &&
        data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
        data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A;

    static string ClampLength(string value, int max) => value.Length <= max ? value : value[..max];

    static string SafeDesignId(string value) =>
        Guid.TryParseExact(value, "N", out var id) ? id.ToString("N") : Guid.NewGuid().ToString("N");
}
