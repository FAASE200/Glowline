using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Glowline.Models;
using Glowline.Security;
using L = Glowline.Models.LyricsStudioLimits;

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
    /// <summary>Written only for designs with loops or layers of a part of the song, so older versions say they can't open them instead of showing half a design.</summary>
    public const int DirectorSchemaVersion = 2;

    const long MaxPreviewBytes = 8L * 1024 * 1024;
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
        // design looks the same on another computer. It is cleaned and checked the
        // same way an import would, so what is exported can always be imported.
        var backgroundPath = VisualizerMediaStore.Resolve(profile.Visualizer?.BackgroundFile);
        string? backgroundEntry = null;
        byte[]? backgroundBytes = null;
        if (backgroundPath is not null)
        {
            var extension = Path.GetExtension(backgroundPath).ToLowerInvariant();
            var kind = extension == ".bmp" ? GlowMediaKind.Png : MediaValidator.KindForExtension(extension);
            if (kind is null or GlowMediaKind.Font)
                throw new InvalidDataException(
                    "This background format cannot travel inside a .glow. Use PNG, JPG, GIF, WebP, MP4 or WebM.");
            var bgKind = VisualizerMediaStore.KindForFile(backgroundPath) ?? VisualizerBackgroundKind.Image;
            if (new FileInfo(backgroundPath).Length > VisualizerMediaStore.MaxBytesFor(bgKind))
                throw new InvalidDataException("The visualizer background exceeds the maximum allowed size.");
            try
            {
                if (extension == ".bmp")
                {
                    backgroundBytes = MediaSanitizer.ToPng(backgroundPath);
                    backgroundEntry = BackgroundPrefix + ".png";
                }
                else if (MediaSanitizer.Clean(backgroundPath, kind.Value) is { } cleaned)
                {
                    backgroundBytes = cleaned.Bytes;
                    backgroundEntry = BackgroundPrefix + cleaned.Extension;
                }
                else
                {
                    using var check = new FileStream(backgroundPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    MediaValidator.Validate(kind.Value, check);
                    backgroundEntry = BackgroundPrefix + extension;
                }
            }
            catch (GlowSecurityException ex)
            {
                throw new InvalidDataException("This background cannot be shared: " + ex.Message, ex);
            }
        }

        // A visualizer font of the user's own travels the same way, when it is a plain, well-formed font.
        var fontPath = VisualizerMediaStore.ResolveFont(profile.Visualizer?.LyricsFontFile);
        if (fontPath is not null)
        {
            try
            {
                if (new FileInfo(fontPath).Length > VisualizerMediaStore.MaxFontBytes)
                    throw new GlowSecurityException(GlowThreat.Size, "The visualizer font exceeds the maximum allowed size.");
                using var check = new FileStream(fontPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                FontValidator.Validate(check);
            }
            catch (GlowSecurityException ex)
            {
                // Not shareable (unusual tables or a bad checksum): the design keeps the family name only.
                Log.Write($"[glow] font not exported ({ex.Message})");
                fontPath = null;
            }
        }
        var fontEntry = fontPath is null ? null : FontPrefix + Path.GetExtension(fontPath).ToLowerInvariant();

        var layerAssets = profile.Visualizer is null
            ? new Dictionary<string, (string Entry, byte[] Bytes)>()
            : PrepareLayerAssets(profile.Visualizer);
        var layerEntries = layerAssets.ToDictionary(a => a.Key, a => a.Value.Entry, StringComparer.Ordinal);
        var json = BuildManifestJson(profile, backgroundEntry, fontEntry, layerEntries);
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
                if (backgroundEntry is not null)
                {
                    // Images and videos are already compressed: storing them is faster and no bigger.
                    var entry = zip.CreateEntry(backgroundEntry, CompressionLevel.NoCompression);
                    using var target = entry.Open();
                    if (backgroundBytes is not null)
                        await target.WriteAsync(backgroundBytes, ct).ConfigureAwait(false);
                    else
                    {
                        using var source = new FileStream(backgroundPath!, FileMode.Open, FileAccess.Read,
                            FileShare.Read, 0x10000, useAsync: true);
                        await source.CopyToAsync(target, ct).ConfigureAwait(false);
                    }
                }
                foreach (var (_, asset) in layerAssets)
                {
                    var assetEntry = zip.CreateEntry(asset.Entry, CompressionLevel.NoCompression);
                    using var assetTarget = assetEntry.Open();
                    await assetTarget.WriteAsync(asset.Bytes, ct).ConfigureAwait(false);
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

    /// <summary>What a package carries, shown to the user before it is imported.</summary>
    public sealed class GlowImportReport
    {
        public string Name { get; init; } = "";
        public string Author { get; init; } = "";
        public int Images { get; init; }
        public int Videos { get; init; }
        public int Fonts { get; init; }
        public bool AntivirusChecked { get; init; }
        public string AntivirusNote { get; init; } = "";

        /// <summary>Videos and fonts are decoded by the system, and an unchecked package has no antivirus verdict.</summary>
        public bool NeedsConfirmation => Videos > 0 || Fonts > 0 || !AntivirusChecked;
    }

    /// <summary>
    /// Set by the app to show a package's contents and ask whether to go on (true = import).
    /// Packages that live in the app's own data folder were confirmed when they were added.
    /// </summary>
    public static Func<GlowImportReport, bool>? ConfirmImport { get; set; }

    static string StagingBase => Path.Combine(SettingsService.DataDir, "staging");

    static bool IsInsideDataFolder(string path)
    {
        var data = Path.GetFullPath(SettingsService.DataDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(data, StringComparison.OrdinalIgnoreCase);
    }

    static bool Confirm(string path, GlowImportReport report)
    {
        if (!report.NeedsConfirmation || IsInsideDataFolder(path)) return true;
        var ask = ConfirmImport;
        if (ask is null) return true;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        return dispatcher is null ? ask(report) : dispatcher.Invoke(() => ask(report));
    }

    static GlowImportReport BuildReport(DesignProfile profile, GlowExtraction extraction)
    {
        var videos = extraction.Media.Count(m => m.Kind is GlowMediaKind.Mp4 or GlowMediaKind.WebM);
        var fonts = extraction.Media.Count(m => m.Role == GlowEntryRole.Font);
        var images = extraction.Media.Count(m => m.Role is GlowEntryRole.Image or GlowEntryRole.Background
                                                  && m.Kind is not (GlowMediaKind.Mp4 or GlowMediaKind.WebM));
        return new GlowImportReport
        {
            Name = profile.Name,
            Author = profile.Author,
            Images = images,
            Videos = videos,
            Fonts = fonts,
            AntivirusChecked = extraction.AntivirusChecked,
            AntivirusNote = extraction.AntivirusNote,
        };
    }

    /// <summary>
    /// Opens and fully checks a package without keeping anything. Used before a shared file is
    /// added to the library: it either returns what the package carries or throws.
    /// </summary>
    public static async Task<GlowImportReport> VerifyAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using var scanner = new AmsiContentScanner();
            using var extraction = await Task.Run(() => GlowArchiveReader.Extract(path, StagingBase, scanner, ct), ct)
                .ConfigureAwait(false);
            var profile = ParseManifest(extraction.ManifestJson);
            var report = BuildReport(profile, extraction);
            if (!Confirm(path, report)) throw new OperationCanceledException("The import was declined.");
            return report;
        }
        catch (GlowSecurityException ex)
        {
            Log.Write($"[glow] refused '{Path.GetFileName(path)}' ({ex.Threat}): {ex.Message}");
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    /// <param name="includeBackground">
    /// When true the package is unpacked into a private staging folder, checked end to end
    /// (structure, content, antivirus), and its media is cleaned and copied into the visualizer
    /// media folder. Listing the library passes false: only the manifest and the preview are
    /// read, and no large media file is touched.
    /// </param>
    public static async Task<GlowPackage> ImportAsync(string path, CancellationToken ct = default,
        bool includeBackground = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The design package does not exist.", fullPath);
        try
        {
            return includeBackground
                ? await ImportFullAsync(fullPath, ct).ConfigureAwait(false)
                : await Task.Run(() => ImportListing(fullPath), ct).ConfigureAwait(false);
        }
        catch (GlowSecurityException ex)
        {
            Log.Write($"[glow] refused '{Path.GetFileName(fullPath)}' ({ex.Threat}): {ex.Message}");
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    static GlowPackage ImportListing(string fullPath)
    {
        var peek = GlowArchiveReader.Peek(fullPath);
        var profile = ParseManifest(peek.ManifestJson);
        var v = profile.Visualizer;
        if (v.BackgroundFile.Length > 0 && !peek.EntryNames.Contains(v.BackgroundFile))
        {
            v.BackgroundFile = "";
            v.BackgroundKind = VisualizerBackgroundKind.Color;
        }
        if (v.LyricsFontFile.Length > 0 && !peek.EntryNames.Contains(v.LyricsFontFile))
        {
            v.LyricsFontFile = "";
            v.LyricsFont = "";
        }
        foreach (var layer in v.Layers)
            if (layer.Asset.Length > 0 && !peek.EntryNames.Contains(layer.Asset)) layer.Asset = "";
        var preview = peek.Preview is null ? null : MediaSanitizer.CleanPng(peek.Preview);
        return new GlowPackage { Profile = profile, PreviewPng = preview };
    }

    static async Task<GlowPackage> ImportFullAsync(string fullPath, CancellationToken ct)
    {
        using var scanner = new AmsiContentScanner();
        using var extraction = await Task.Run(() => GlowArchiveReader.Extract(fullPath, StagingBase, scanner, ct), ct)
            .ConfigureAwait(false);
        var profile = ParseManifest(extraction.ManifestJson);
        if (!Confirm(fullPath, BuildReport(profile, extraction)))
            throw new OperationCanceledException("The import was declined.");

        var visualizer = profile.Visualizer;
        var background = visualizer.BackgroundFile.Length > 0
            ? extraction.Media.FirstOrDefault(m => m.Name == visualizer.BackgroundFile)
            : null;
        if (background is null)
        {
            // Without its file the visualizer falls back to its solid color (the animated cover needs none).
            visualizer.BackgroundFile = "";
            if (visualizer.BackgroundKind != VisualizerBackgroundKind.Cover)
                visualizer.BackgroundKind = VisualizerBackgroundKind.Color;
        }
        else
        {
            var cleaned = await Task.Run(() => MediaSanitizer.Clean(background.Path, background.Kind), ct).ConfigureAwait(false);
            var extension = cleaned?.Extension ?? Path.GetExtension(background.Name);
            var kind = VisualizerMediaStore.KindForFile(extension) ?? VisualizerBackgroundKind.Image;
            Stream source = cleaned is { } c
                ? new MemoryStream(c.Bytes)
                : new FileStream(background.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000, useAsync: true);
            await using (source.ConfigureAwait(false))
                visualizer.BackgroundFile = await VisualizerMediaStore.StoreAsync(source, extension,
                    VisualizerMediaStore.MaxBytesFor(kind), ct).ConfigureAwait(false);
            visualizer.BackgroundKind = kind;
        }

        var stored = new Dictionary<string, string>(StringComparer.Ordinal);
        async Task<string> Picture(string asset)
        {
            if (asset.Length == 0) return "";
            if (stored.TryGetValue(asset, out var known)) return known;
            if (extraction.Media.FirstOrDefault(m => m.Name == asset && m.Role == GlowEntryRole.Image) is not { } entry) return "";
            var cleaned = await Task.Run(() => MediaSanitizer.Clean(entry.Path, entry.Kind), ct).ConfigureAwait(false);
            var extension = cleaned?.Extension ?? Path.GetExtension(entry.Name);
            Stream source = cleaned is { } c
                ? new MemoryStream(c.Bytes)
                : new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000, useAsync: true);
            await using (source.ConfigureAwait(false))
                return stored[asset] = await VisualizerMediaStore.StoreAsync(source, extension, VisualizerMediaStore.MaxImageBytes, ct).ConfigureAwait(false);
        }
        foreach (var layer in visualizer.Layers) layer.Asset = await Picture(layer.Asset).ConfigureAwait(false);

        var font = visualizer.LyricsFontFile.Length > 0
            ? extraction.Media.FirstOrDefault(m => m.Name == visualizer.LyricsFontFile)
            : null;
        if (font is null)
        {
            if (visualizer.LyricsFontFile.Length > 0)
            {
                // Without its file the font falls back to the design's own.
                visualizer.LyricsFontFile = "";
                visualizer.LyricsFont = "";
            }
        }
        else
        {
            await using var fontStream = new FileStream(font.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000, useAsync: true);
            visualizer.LyricsFontFile = await VisualizerMediaStore.StoreFontAsync(fontStream,
                Path.GetExtension(font.Name), ct).ConfigureAwait(false);
        }

        var preview = extraction.Preview is null ? null : MediaSanitizer.CleanPng(extraction.Preview);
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

    static string BuildManifestJson(DesignProfile p, string? backgroundEntry, string? fontEntry = null,
        IReadOnlyDictionary<string, string>? layerEntries = null)
    {
        var sb = new StringBuilder(2048);
        sb.Append('{');
        Str(sb, "format", FormatId); sb.Append(',');
        sb.Append("\"schemaVersion\":").Append(NeedsDirector(p) ? DirectorSchemaVersion : SchemaVersion).Append(',');
        sb.Append("\"exportedAt\":\"").Append(DateTimeOffset.UtcNow.ToString("O")).Append("\",");
        sb.Append("\"profile\":");
        AppendProfile(sb, p, backgroundEntry, fontEntry, layerEntries);
        sb.Append('}');
        return sb.ToString();
    }

    static bool NeedsDirector(DesignProfile p) =>
        p.Visualizer.Layers.Any(l => l.NeedsDirector);

    static void AppendProfile(StringBuilder sb, DesignProfile p, string? backgroundEntry, string? fontEntry,
        IReadOnlyDictionary<string, string>? layerEntries)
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
        Bool(sb, "beatReactive", p.Background.BeatReactive); sb.Append(',');
        Bool(sb, "animated", p.Background.Animated);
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
        // The animated cover needs no file: it shows the cover of whatever song is playing.
        var writtenKind = backgroundEntry is not null ? v.BackgroundKind
            : v.BackgroundKind == VisualizerBackgroundKind.Cover ? VisualizerBackgroundKind.Cover : VisualizerBackgroundKind.Color;
        Str(sb, "backgroundKind", writtenKind.ToString()); sb.Append(',');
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
        Str(sb, "creditsCase", v.CreditsCase.ToString()); sb.Append(',');
        Num(sb, "lyricsOrder", v.LyricsOrder); sb.Append(',');
        Num(sb, "creditsOrder", v.CreditsOrder); sb.Append(',');
        Num(sb, "lyricsDistanceFade", v.LyricsDistanceFade); sb.Append(',');
        Num(sb, "lyricsInactiveScale", v.LyricsInactiveScale); sb.Append(',');
        Num(sb, "lyricsDistanceBlur", v.LyricsDistanceBlur); sb.Append(',');
        Bool(sb, "lyricsDimUnsung", v.LyricsDimUnsung); sb.Append(',');
        Bool(sb, "lyricsBleed", v.LyricsBleed); sb.Append(',');
        Bool(sb, "lyricsMirrorX", v.LyricsMirrorX); sb.Append(',');
        Bool(sb, "lyricsMirrorY", v.LyricsMirrorY); sb.Append(',');
        Num(sb, "lyricsRotation", v.LyricsRotation); sb.Append(',');
        Num(sb, "lyricsSkew", v.LyricsSkew); sb.Append(',');
        Num(sb, "lyricsBlur", v.LyricsBlur); sb.Append(',');
        Num(sb, "lyricsCondense", v.LyricsCondense); sb.Append(',');
        Bool(sb, "lyricsPageMode", v.LyricsPageMode); sb.Append(',');
        Num(sb, "lyricsPageLines", v.LyricsPageLines); sb.Append(',');
        Str(sb, "lyricsHighlightStyle", v.LyricsHighlightStyle.ToString()); sb.Append(',');
        Str(sb, "lyricsMarkerColor", v.LyricsMarkerColor); sb.Append(',');
        Num(sb, "lyricsMarkerPadding", v.LyricsMarkerPadding); sb.Append(',');
        Num(sb, "lyricsMarkerRadius", v.LyricsMarkerRadius); sb.Append(',');
        Str(sb, "backgroundColor2", v.BackgroundColor2); sb.Append(',');
        Num(sb, "backgroundGradientAngle", v.BackgroundGradientAngle); sb.Append(',');
        Num(sb, "backgroundGrain", v.BackgroundGrain); sb.Append(',');
        Bool(sb, "lyricsReveal", v.LyricsReveal); sb.Append(',');
        Bool(sb, "lyricsNoGlide", v.LyricsNoGlide); sb.Append(',');
        Str(sb, "backgroundReactSource", v.BackgroundReactSource.ToString()); sb.Append(',');
        Num(sb, "backgroundReactZoom", v.BackgroundReactZoom); sb.Append(',');
        Num(sb, "backgroundReactSpeed", v.BackgroundReactSpeed); sb.Append(',');
        Num(sb, "backgroundReactFlash", v.BackgroundReactFlash); sb.Append(',');
        Num(sb, "backgroundReactShake", v.BackgroundReactShake); sb.Append(',');
        Num(sb, "backgroundReactSmooth", v.BackgroundReactSmooth);
        AppendLayers(sb, v, layerEntries);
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
            if (schema is not (SchemaVersion or DirectorSchemaVersion))
                throw new InvalidDataException($"schemaVersion {schema} is not supported (expected {SchemaVersion} or {DirectorSchemaVersion}).");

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
                profile.Background.Animated = GetBool(bg, "animated", profile.Background.Animated);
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
                var declaredKind = GetEnum<VisualizerBackgroundKind>(vis, "backgroundKind", v.BackgroundKind);
                v.BackgroundColor = GetColor(vis, "backgroundColor", v.BackgroundColor);
                // Inside a package the file is always the package's own background entry.
                var file = GetString(vis, "backgroundFile", "");
                if (file.Length > 0 && !IsBackgroundEntryName(file))
                    throw new InvalidDataException($"The visualizer background '{file}' is not a valid package entry.");
                v.BackgroundFile = file;
                if (file.Length == 0)
                    v.BackgroundKind = declaredKind == VisualizerBackgroundKind.Cover ? VisualizerBackgroundKind.Cover : VisualizerBackgroundKind.Color;
                else v.BackgroundKind = VisualizerMediaStore.KindForFile(file) ?? VisualizerBackgroundKind.Color;
                v.BackgroundDim = GetDouble(vis, "backgroundDim", 0, 0.85, v.BackgroundDim);
                v.ShowCredits = GetBool(vis, "showCredits", v.ShowCredits);
                v.CreditsSize = GetDouble(vis, "creditsSize", 12, 48, v.CreditsSize);
                v.CreditsAnimation = GetEnum<VisualizerCreditsAnimation>(vis, "creditsAnimation", v.CreditsAnimation);
                v.LyricsX = GetDouble(vis, "lyricsX", L.X.Min, L.X.Max, v.LyricsX);
                v.LyricsY = GetDouble(vis, "lyricsY", L.Y.Min, L.Y.Max, v.LyricsY);
                v.LyricsWidthPercent = GetDouble(vis, "lyricsWidthPercent", L.WidthPercent.Min, L.WidthPercent.Max, v.LyricsWidthPercent);
                v.LyricsScale = GetDouble(vis, "lyricsScale", L.Scale.Min, L.Scale.Max, v.LyricsScale);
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
                v.LyricsHeightPercent = GetDouble(vis, "lyricsHeightPercent", L.HeightPercent.Min, L.HeightPercent.Max, v.LyricsHeightPercent);
                v.LyricsLineHeight = GetDouble(vis, "lyricsLineHeight", L.LineHeight.Min, L.LineHeight.Max, v.LyricsLineHeight);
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
                v.LyricsOrder = GetDouble(vis, "lyricsOrder", -1000, 1000, v.LyricsOrder);
                v.CreditsOrder = GetDouble(vis, "creditsOrder", -1000, 1000, v.CreditsOrder);
                v.LyricsDistanceFade = GetDouble(vis, "lyricsDistanceFade", L.DistanceFade.Min, L.DistanceFade.Max, v.LyricsDistanceFade);
                v.LyricsInactiveScale = GetDouble(vis, "lyricsInactiveScale", L.InactiveScale.Min, L.InactiveScale.Max, v.LyricsInactiveScale);
                v.LyricsDistanceBlur = GetDouble(vis, "lyricsDistanceBlur", L.DistanceBlur.Min, L.DistanceBlur.Max, v.LyricsDistanceBlur);
                v.LyricsDimUnsung = GetBool(vis, "lyricsDimUnsung", v.LyricsDimUnsung);
                v.LyricsBleed = GetBool(vis, "lyricsBleed", v.LyricsBleed);
                v.LyricsMirrorX = GetBool(vis, "lyricsMirrorX", v.LyricsMirrorX);
                v.LyricsMirrorY = GetBool(vis, "lyricsMirrorY", v.LyricsMirrorY);
                v.LyricsRotation = GetDouble(vis, "lyricsRotation", L.Rotation.Min, L.Rotation.Max, v.LyricsRotation);
                v.LyricsSkew = GetDouble(vis, "lyricsSkew", L.Skew.Min, L.Skew.Max, v.LyricsSkew);
                v.LyricsBlur = GetDouble(vis, "lyricsBlur", L.Blur.Min, L.Blur.Max, v.LyricsBlur);
                v.LyricsCondense = GetDouble(vis, "lyricsCondense", L.Condense.Min, L.Condense.Max, v.LyricsCondense);
                v.LyricsPageMode = GetBool(vis, "lyricsPageMode", v.LyricsPageMode);
                v.LyricsPageLines = (int)GetIntInRange(vis, "lyricsPageLines", L.MinPageLines, L.MaxPageLines, v.LyricsPageLines);
                v.LyricsHighlightStyle = GetEnum<LyricsHighlightStyle>(vis, "lyricsHighlightStyle", v.LyricsHighlightStyle);
                v.LyricsMarkerColor = GetColor(vis, "lyricsMarkerColor", v.LyricsMarkerColor);
                v.LyricsMarkerPadding = GetDouble(vis, "lyricsMarkerPadding", L.MarkerPadding.Min, L.MarkerPadding.Max, v.LyricsMarkerPadding);
                v.LyricsMarkerRadius = GetDouble(vis, "lyricsMarkerRadius", L.MarkerRadius.Min, L.MarkerRadius.Max, v.LyricsMarkerRadius);
                v.BackgroundColor2 = GetOptionalColor(vis, "backgroundColor2", v.BackgroundColor2);
                v.BackgroundGradientAngle = GetDouble(vis, "backgroundGradientAngle", L.GradientAngle.Min, L.GradientAngle.Max, v.BackgroundGradientAngle);
                v.BackgroundGrain = GetDouble(vis, "backgroundGrain", L.Grain.Min, L.Grain.Max, v.BackgroundGrain);
                v.LyricsReveal = GetBool(vis, "lyricsReveal", v.LyricsReveal);
                v.LyricsNoGlide = GetBool(vis, "lyricsNoGlide", v.LyricsNoGlide);
                v.BackgroundReactSource = GetEnum<ReactionSource>(vis, "backgroundReactSource", v.BackgroundReactSource);
                v.BackgroundReactZoom = GetDouble(vis, "backgroundReactZoom", BackgroundReaction.Zoom.Min, BackgroundReaction.Zoom.Max, v.BackgroundReactZoom);
                v.BackgroundReactSpeed = GetDouble(vis, "backgroundReactSpeed", BackgroundReaction.Speed.Min, BackgroundReaction.Speed.Max, v.BackgroundReactSpeed);
                v.BackgroundReactFlash = GetDouble(vis, "backgroundReactFlash", BackgroundReaction.Flash.Min, BackgroundReaction.Flash.Max, v.BackgroundReactFlash);
                v.BackgroundReactShake = GetDouble(vis, "backgroundReactShake", BackgroundReaction.Shake.Min, BackgroundReaction.Shake.Max, v.BackgroundReactShake);
                v.BackgroundReactSmooth = GetDouble(vis, "backgroundReactSmooth", BackgroundReaction.Smooth.Min, BackgroundReaction.Smooth.Max, v.BackgroundReactSmooth);
                ParseLayers(vis, v);
                // Designs of a test version can also have a 3D "stage". It is left out; the rest opens as it was.
            }

            return profile;
        }
    }


    // ------------------------------------------------------------------ scene layers

    static readonly Regex LayerEntryName = new(@"^img-\d{1,3}\.(png|jpg|jpeg|gif|webp)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    static void AppendLayers(StringBuilder sb, DesignVisualizer v, IReadOnlyDictionary<string, string>? entries)
    {
        sb.Append(",\"layers\":[");
        var first = true;
        foreach (var l in v.Layers.Take(SceneLimits.MaxLayers))
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('{');
            Str(sb, "id", l.Id); sb.Append(',');
            Str(sb, "name", l.Name); sb.Append(',');
            Str(sb, "kind", l.Kind.ToString()); sb.Append(',');
            Bool(sb, "visible", l.Visible); sb.Append(',');
            Bool(sb, "locked", l.Locked); sb.Append(',');
            Num(sb, "order", l.Order); sb.Append(',');
            if (l.Moments != SongMoments.All) { Num(sb, "moments", (int)l.Moments); sb.Append(','); }
            Num(sb, "x", l.X); sb.Append(',');
            Num(sb, "y", l.Y); sb.Append(',');
            Num(sb, "width", l.Width); sb.Append(',');
            Num(sb, "height", l.Height); sb.Append(',');
            Num(sb, "rotation", l.Rotation); sb.Append(',');
            Num(sb, "opacity", l.Opacity); sb.Append(',');
            Num(sb, "cornerRadius", l.CornerRadius); sb.Append(',');
            Num(sb, "blur", l.Blur); sb.Append(',');
            Num(sb, "shadowOpacity", l.ShadowOpacity); sb.Append(',');
            Num(sb, "shadowBlur", l.ShadowBlur); sb.Append(',');
            Str(sb, "shadowColor", l.ShadowColor); sb.Append(',');
            Num(sb, "borderThickness", l.BorderThickness); sb.Append(',');
            Str(sb, "borderColor", l.BorderColor); sb.Append(',');
            // Out of a package the names are the ones of the media folder.
            Str(sb, "asset", entries is null ? l.Asset : entries.TryGetValue(l.Asset, out var entry) ? entry : ""); sb.Append(',');
            Str(sb, "fit", l.Fit.ToString()); sb.Append(',');
            Str(sb, "text", l.Text); sb.Append(',');
            Str(sb, "font", l.Font); sb.Append(',');
            Str(sb, "weight", l.Weight); sb.Append(',');
            Num(sb, "fontSize", l.FontSize); sb.Append(',');
            Str(sb, "color", l.Color); sb.Append(',');
            Str(sb, "align", l.Align.ToString()); sb.Append(',');
            Str(sb, "case", l.Case.ToString()); sb.Append(',');
            Bool(sb, "italic", l.Italic); sb.Append(',');
            Str(sb, "shape", l.Shape.ToString()); sb.Append(',');
            Str(sb, "fill", l.Fill); sb.Append(',');
            Str(sb, "fill2", l.Fill2); sb.Append(',');
            Num(sb, "gradientAngle", l.GradientAngle); sb.Append(',');
            Str(sb, "spectrum", l.Spectrum.ToString()); sb.Append(',');
            Num(sb, "bands", l.Bands); sb.Append(',');
            Num(sb, "barRatio", l.BarRatio); sb.Append(',');
            Num(sb, "roundness", l.Roundness); sb.Append(',');
            Num(sb, "sensitivity", l.Sensitivity); sb.Append(',');
            Num(sb, "smoothing", l.Smoothing); sb.Append(',');
            AppendNewer(sb, l);
            if (l.Loop is { } loop) AppendLoop(sb, "loop", loop);
            AppendReactions(sb, l.Reactions);
            sb.Append('}');
        }
        sb.Append(']');
    }

    static readonly SceneLayer PlainLayer = new();

    /// <summary>What came with the Director is only written when it is used, so that a simple design still opens in older versions.</summary>
    static void AppendNewer(StringBuilder sb, SceneLayer l)
    {
        var p = PlainLayer;
        void N(string key, double value, double plain) { if (value != plain) { Num(sb, key, value); sb.Append(','); } }
        void S(string key, string value, string plain) { if (value != plain) { Str(sb, key, value); sb.Append(','); } }
        void B(string key, bool value) { if (value) { Bool(sb, key, value); sb.Append(','); } }
        N("shadowX", l.ShadowX, p.ShadowX);
        N("shadowY", l.ShadowY, p.ShadowY);
        B("coverColors", l.CoverColors);
        S("filter", l.Filter.ToString(), p.Filter.ToString());
        B("flipX", l.FlipX);
        S("color2", l.Color2, p.Color2);
        N("outline", l.Outline, p.Outline);
        S("outlineColor", l.OutlineColor, p.OutlineColor);
        N("spacing", l.Spacing, p.Spacing);
        N("lineHeight", l.LineHeight, p.LineHeight);
        N("curve", l.Curve, p.Curve);
        B("radial", l.Radial);
        N("fillOpacity", l.FillOpacity, p.FillOpacity);
        S("pattern", l.Pattern.ToString(), p.Pattern.ToString());
        N("patternSize", l.PatternSize, p.PatternSize);
        S("progress", l.Progress.ToString(), p.Progress.ToString());
        S("particles", l.Particles.ToString(), p.Particles.ToString());
        N("count", l.Count, p.Count);
        N("size", l.Size, p.Size);
        N("speed", l.Speed, p.Speed);
    }

    static void AppendReactions(StringBuilder sb, IEnumerable<SceneReaction> reactions)
    {
        sb.Append("\"reactions\":[");
        var first = true;
        foreach (var r in reactions.Take(SceneLimits.MaxReactionsPerLayer))
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('{');
            Str(sb, "source", r.Source.ToString()); sb.Append(',');
            Str(sb, "target", r.Target.ToString()); sb.Append(',');
            Num(sb, "amount", r.Amount); sb.Append(',');
            Num(sb, "smooth", r.Smooth); sb.Append(',');
            Num(sb, "threshold", r.Threshold); sb.Append(',');
            Bool(sb, "invert", r.Invert);
            sb.Append('}');
        }
        sb.Append(']');
    }

    // ------------------------------------------------------------------ layers on their own

    /// <summary>The layers as they are written in a .glow.</summary>
    internal static string LayersJson(DesignVisualizer v)
    {
        var sb = new StringBuilder();
        AppendLayers(sb, v, null);
        return "{" + sb.ToString()[1..] + "}";
    }

    /// <summary>Reads layers with the checks of an imported .glow.</summary>
    internal static List<SceneLayer> ReadLayers(System.Text.Json.Nodes.JsonObject layers)
    {
        using var json = JsonDocument.Parse(layers.ToJsonString());
        var v = new DesignVisualizer();
        ParseLayers(json.RootElement, v, packed: false);
        DesignService.NormalizeLayers(v);
        return v.Layers;
    }

    static void AppendLoop(StringBuilder sb, string name, LoopAnimation loop)
    {
        sb.Append('"').Append(name).Append("\":{");
        Num(sb, "seconds", loop.Seconds); sb.Append(',');
        Str(sb, "mode", loop.Mode.ToString()); sb.Append(',');
        Num(sb, "shift", loop.Shift); sb.Append(',');
        sb.Append("\"keys\":[");
        var first = true;
        foreach (var k in loop.Keys.Take(LoopLimits.MaxKeys))
        {
            sb.Append(first ? "{" : ",{");
            first = false;
            Num(sb, "at", k.At); sb.Append(',');
            Str(sb, "ease", k.Ease.ToString());
            // Only what moves: most keys change one or two things.
            void Value(string key, double value, double rest)
            {
                if (value == rest) return;
                sb.Append(',');
                Num(sb, key, value);
            }
            Value("x", k.X, 0);
            Value("y", k.Y, 0);
            Value("rotationX", k.RotationX, 0);
            Value("rotationY", k.RotationY, 0);
            Value("rotationZ", k.RotationZ, 0);
            Value("scale", k.Scale, 1);
            Value("opacity", k.Opacity, 1);
            Value("glow", k.Glow, 0);
            sb.Append('}');
        }
        sb.Append("]},");
    }

    static LoopAnimation? ParseLoop(JsonElement parent, string name)
    {
        if (!TryGetObject(parent, name, out var el)) return null;
        var loop = new LoopAnimation
        {
            Seconds = InRange(el, "seconds", LoopLimits.Seconds),
            Mode = GetEnum(el, "mode", LoopMode.Repeat),
            Shift = InRange(el, "shift", LoopLimits.Shift),
        };
        if (!el.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array || keys.GetArrayLength() is 0 or > LoopLimits.MaxKeys)
            throw new InvalidDataException($"'{name}' needs a list of 1 to {LoopLimits.MaxKeys} keys.");
        foreach (var key in keys.EnumerateArray())
        {
            RequireObject(key, "key");
            loop.Keys.Add(new LoopKey
            {
                At = InRange(key, "at", LoopLimits.At), Ease = GetEnum(key, "ease", LoopEase.Smooth),
                X = InRange(key, "x", LoopLimits.Offset), Y = InRange(key, "y", LoopLimits.Offset),
                RotationX = InRange(key, "rotationX", LoopLimits.Turn), RotationY = InRange(key, "rotationY", LoopLimits.Turn), RotationZ = InRange(key, "rotationZ", LoopLimits.Turn),
                Scale = InRange(key, "scale", LoopLimits.Scale), Opacity = InRange(key, "opacity", LoopLimits.Opacity), Glow = InRange(key, "glow", LoopLimits.Glow),
            });
        }
        return loop.Normalize() ? loop : null;
    }

    static double InRange(JsonElement el, string key, StudioRange range) => GetDouble(el, key, range.Min, range.Max, range.Default);

    static SongMoments GetMoments(JsonElement el) =>
        (SongMoments)GetIntInRange(el, "moments", 0, (int)SongMoments.All, (int)SongMoments.All);

    static void ParseReactions(JsonElement el, List<SceneReaction> into)
    {
        if (!el.TryGetProperty("reactions", out var reactions) || reactions.ValueKind == JsonValueKind.Null) return;
        if (reactions.ValueKind != JsonValueKind.Array) throw new InvalidDataException("'reactions' must be an array.");
        if (reactions.GetArrayLength() > SceneLimits.MaxReactionsPerLayer)
            throw new InvalidDataException($"A layer may have at most {SceneLimits.MaxReactionsPerLayer} reactions.");
        foreach (var rel in reactions.EnumerateArray())
        {
            RequireObject(rel, "reaction");
            into.Add(new SceneReaction
            {
                Source = GetEnum(rel, "source", ReactionSource.Bass),
                Target = GetEnum(rel, "target", ReactionTarget.Scale),
                Amount = GetDouble(rel, "amount", -3, 3, 0.25),
                Smooth = GetDouble(rel, "smooth", 0, 1, 0.4),
                Threshold = GetDouble(rel, "threshold", 0, 0.9, 0),
                Invert = GetBool(rel, "invert", false),
            });
        }
    }

    /// <param name="packed">In a package a picture is named by its entry; anywhere else by its name in the media folder.</param>
    static void ParseLayers(JsonElement vis, DesignVisualizer v, bool packed = true)
    {
        v.Layers = new List<SceneLayer>();
        if (!vis.TryGetProperty("layers", out var array) || array.ValueKind == JsonValueKind.Null) return;
        if (array.ValueKind != JsonValueKind.Array) throw new InvalidDataException("'layers' must be an array.");
        if (array.GetArrayLength() > SceneLimits.MaxLayers)
            throw new InvalidDataException($"A design may have at most {SceneLimits.MaxLayers} layers.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var el in array.EnumerateArray())
        {
            RequireObject(el, "layer");
            var l = new SceneLayer();
            var id = GetString(el, "id", "");
            l.Id = id.Length is > 0 and <= 24 && id.All(char.IsAsciiLetterOrDigit) && ids.Add(id) ? id : SceneLayer.NewId();
            ids.Add(l.Id);
            l.Name = ClampLength(GetString(el, "name", ""), SceneLimits.MaxNameLength);
            l.Kind = GetEnum(el, "kind", SceneLayerKind.Image);
            l.Visible = GetBool(el, "visible", true);
            l.Locked = GetBool(el, "locked", false);
            l.Order = GetDouble(el, "order", -1000, 1000, 0);
            l.Moments = GetMoments(el);
            l.X = GetDouble(el, "x", -0.5, 1.5, 0.5);
            l.Y = GetDouble(el, "y", -0.5, 1.5, 0.5);
            l.Width = GetDouble(el, "width", 0.005, 2, 0.2);
            l.Height = GetDouble(el, "height", 0.005, 2, 0.2);
            l.Rotation = GetDouble(el, "rotation", -360, 360, 0);
            l.Opacity = GetDouble(el, "opacity", 0, 1, 1);
            l.CornerRadius = GetDouble(el, "cornerRadius", 0, 0.5, 0);
            l.Blur = GetDouble(el, "blur", 0, SceneLimits.MaxBlur, 0);
            l.ShadowOpacity = GetDouble(el, "shadowOpacity", 0, 1, 0);
            l.ShadowBlur = GetDouble(el, "shadowBlur", 0, 80, 24);
            l.ShadowColor = GetColor(el, "shadowColor", l.ShadowColor);
            l.BorderThickness = GetDouble(el, "borderThickness", 0, 24, 0);
            l.BorderColor = GetColor(el, "borderColor", l.BorderColor);
            var asset = GetString(el, "asset", "");
            if (packed && asset.Length > 0 && !LayerEntryName.IsMatch(asset))
                throw new InvalidDataException($"The layer picture '{ClampLength(asset, 40)}' is not a valid package entry.");
            l.Asset = asset;
            l.Fit = GetEnum(el, "fit", SceneFit.Cover);
            var text = GetString(el, "text", "");
            if (text.Length > SceneLimits.MaxTextLength) throw new InvalidDataException("A layer's text is too long.");
            l.Text = text;
            l.Font = VisualizerMediaStore.SanitizeFontName(GetString(el, "font", ""));
            var weight = GetString(el, "weight", l.Weight);
            if (!ValidFontWeights.Contains(weight)) throw new InvalidDataException($"Unknown font weight: '{ClampLength(weight, 20)}'.");
            l.Weight = weight;
            l.FontSize = GetDouble(el, "fontSize", SceneLimits.MinFontSize, SceneLimits.MaxFontSize, 48);
            l.Color = GetColor(el, "color", l.Color);
            l.Align = GetEnum(el, "align", VisualizerTextAlign.Center);
            l.Case = GetEnum(el, "case", VisualizerTextCase.Normal);
            l.Italic = GetBool(el, "italic", false);
            l.Shape = GetEnum(el, "shape", SceneShape.Rectangle);
            l.Fill = GetColor(el, "fill", l.Fill);
            l.Fill2 = GetOptionalColor(el, "fill2", "");
            l.GradientAngle = GetDouble(el, "gradientAngle", 0, 360, 90);
            l.Spectrum = GetEnum(el, "spectrum", SpectrumStyle.Bars);
            l.Bands = (int)GetIntInRange(el, "bands", SceneLimits.MinBands, SceneLimits.MaxBands, 48);
            l.BarRatio = GetDouble(el, "barRatio", 0.1, 1, 0.7);
            l.Roundness = GetDouble(el, "roundness", 0, 1, 0.5);
            l.Sensitivity = GetDouble(el, "sensitivity", 0.2, 4, 1);
            l.Smoothing = GetDouble(el, "smoothing", 0, 0.95, 0.5);

            l.ShadowX = GetDouble(el, "shadowX", -SceneLimits.MaxShadowOffset, SceneLimits.MaxShadowOffset, 0);
            l.ShadowY = GetDouble(el, "shadowY", -SceneLimits.MaxShadowOffset, SceneLimits.MaxShadowOffset, 0);
            l.CoverColors = GetBool(el, "coverColors", false);
            l.Filter = GetEnum(el, "filter", SceneFilter.None);
            l.FlipX = GetBool(el, "flipX", false);
            l.Color2 = GetOptionalColor(el, "color2", "");
            l.Outline = GetDouble(el, "outline", 0, SceneLimits.MaxOutline, 0);
            l.OutlineColor = GetColor(el, "outlineColor", l.OutlineColor);
            l.Spacing = GetDouble(el, "spacing", SceneLimits.MinSpacing, SceneLimits.MaxSpacing, 0);
            l.LineHeight = GetDouble(el, "lineHeight", SceneLimits.MinLineHeight, SceneLimits.MaxLineHeight, 1);
            l.Curve = GetDouble(el, "curve", -SceneLimits.MaxCurve, SceneLimits.MaxCurve, 0);
            l.Radial = GetBool(el, "radial", false);
            l.FillOpacity = GetDouble(el, "fillOpacity", 0, 1, 1);
            l.Pattern = GetEnum(el, "pattern", ScenePattern.None);
            l.PatternSize = GetDouble(el, "patternSize", SceneLimits.MinPatternSize, SceneLimits.MaxPatternSize, 40);
            l.Progress = GetEnum(el, "progress", ProgressStyle.Bar);
            l.Particles = GetEnum(el, "particles", ParticleStyle.Snow);
            l.Count = (int)GetIntInRange(el, "count", SceneLimits.MinParticles, SceneLimits.MaxParticles, 60);
            l.Size = GetDouble(el, "size", SceneLimits.MinParticleSize, SceneLimits.MaxParticleSize, 10);
            l.Speed = GetDouble(el, "speed", SceneLimits.MinParticleSpeed, SceneLimits.MaxParticleSpeed, 1);

            l.Loop = ParseLoop(el, "loop");
            ParseReactions(el, l.Reactions);
            v.Layers.Add(l);
        }
    }

    /// <summary>The package entries (img-N.ext) a design's layer pictures will travel as, keyed by their media-folder name.</summary>
    static Dictionary<string, (string Entry, byte[] Bytes)> PrepareLayerAssets(DesignVisualizer v)
    {
        var result = new Dictionary<string, (string, byte[])>(StringComparer.Ordinal);
        var n = 0;
        foreach (var asset in v.Layers.Take(SceneLimits.MaxLayers).Select(l => l.Asset))
        {
            if (asset.Length == 0 || result.ContainsKey(asset)) continue;
            var path = VisualizerMediaStore.Resolve(asset);
            if (path is null || n >= GlowLimits.MaxImages) continue;
            var extension = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                byte[] bytes;
                string entryExtension;
                if (extension == ".bmp") { bytes = MediaSanitizer.ToPng(path); entryExtension = ".png"; }
                else
                {
                    var kind = MediaValidator.KindForExtension(extension);
                    if (kind is not (GlowMediaKind.Png or GlowMediaKind.Jpeg or GlowMediaKind.Gif or GlowMediaKind.WebP)) continue;
                    var cleaned = MediaSanitizer.Clean(path, kind.Value);
                    if (cleaned is { } c) { bytes = c.Bytes; entryExtension = c.Extension; }
                    else
                    {
                        bytes = File.ReadAllBytes(path);
                        MediaValidator.Validate(kind.Value, new MemoryStream(bytes));
                        entryExtension = extension;
                    }
                }
                n++;
                result[asset] = ($"img-{n}{entryExtension}", bytes);
            }
            catch (GlowSecurityException ex)
            {
                Log.Write($"[glow] layer picture not exported ({ex.Message})");
            }
        }
        return result;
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
            throw new InvalidDataException(FormattableString.Invariant($"The field '{name}' is out of range [{min}, {max}] (value: {v})."));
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
