using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Glowline.Localization;

namespace Glowline.Models;

public sealed class TrackInfo
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public double? DurationSeconds { get; init; }
    public string SourceAppId { get; init; } = "";

    string? _key;

    // Computed once: the full-screen view reads it every frame (per-track
    // offset) and normalizing it with a regex is not free.
    public string Key => _key ??= TrackKey.Make(Artist, Title, DurationSeconds);

    public string DisplayName => Artist.Length > 0 ? $"{Artist} — {Title}" : Title;
}

public static class TrackKey
{
    static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    public static string Make(string artist, string title, double? durationSeconds)
    {
        var d = durationSeconds is > 0 and < 86400
            ? ((int)Math.Round(durationSeconds.Value)).ToString()
            : "0";
        return $"{Normalize(artist)}|{Normalize(title)}|{d}";
    }

    public static string Normalize(string? s)
    {
        var text = s ?? "";
        if (text.Length > 1024) text = text[..1024];
        return Whitespace.Replace(text.Trim().ToLowerInvariant(), " ");
    }
}

public sealed class LrcLine
{
    public double Time { get; init; }
    public string Text { get; init; } = "";
    public string Background { get; init; } = "";
    public IReadOnlyList<LrcWord>? Words { get; init; }
    public IReadOnlyList<LrcWord>? BackgroundWords { get; init; }
    /// <summary>Pronunciation in Latin letters (empty when not applicable).</summary>
    public string Romanized { get; init; } = "";
    /// <summary>Translation into the app language (empty when off or not needed).</summary>
    public string Translation { get; init; } = "";
    /// <summary>Original time from the source, before per-line adjustments.</summary>
    public double SourceTime { get; init; } = double.NaN;
}

public sealed class LrcWord
{
    public double Time { get; init; }
    public string Text { get; init; } = "";
}

public sealed class LrclibTrack
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("trackName")] public string TrackName { get; set; } = "";
    [JsonPropertyName("artistName")] public string ArtistName { get; set; } = "";
    [JsonPropertyName("albumName")] public string AlbumName { get; set; } = "";
    [JsonPropertyName("duration")] public double? Duration { get; set; }
    [JsonPropertyName("instrumental")] public bool Instrumental { get; set; }
    [JsonPropertyName("hasWordSync")] public bool HasWordSync { get; set; }
    [JsonPropertyName("plainLyrics")] public string? PlainLyrics { get; set; }
    [JsonPropertyName("syncedLyrics")] public string? SyncedLyrics { get; set; }
    [JsonPropertyName("lyricsfile")] public string? LyricsFile { get; set; }
    public string Source { get; set; } = "LRCLIB";
    /// <summary>Service that provided the lyrics (LRCLIB, Lrcmux or LyricsPlus).</summary>
    [JsonPropertyName("provider")] public string Provider { get; set; } = "";

    [JsonIgnore] public bool HasSynced => !string.IsNullOrWhiteSpace(SyncedLyrics);
    [JsonIgnore] public bool HasPlain => !string.IsNullOrWhiteSpace(PlainLyrics);
}

public enum LyricSource
{
    Lrcmux,
    LyricsPlus,
    Lrclib,
}

public enum InterfaceTheme
{
    Light,
    Dark,
}

public enum WordAnimationStyle
{
    Fade,
    Slide,
    Zoom,
    Bounce,
    Rise,
    Blur,
    Elastic,
    Pulse,
    Wave,
}

public enum RomanizationMode
{
    Auto,
    On,
    Off,
}

public sealed class AppSettings
{
    public double FontScale { get; set; } = 1.0;
    public int GlobalOffsetMs { get; set; }
    public Dictionary<string, int> PerTrackOffsetMs { get; set; } = new();
    /// <summary>Extra lyrics offset for each player app (the source app id), e.g. a browser that reports its position late.</summary>
    public Dictionary<string, int> PerAppOffsetMs { get; set; } = new();
    public Dictionary<string, long> ManualOverrides { get; set; } = new();
    public string? PreferredSourceAppId { get; set; }
    public bool SoftwareRendering { get; set; }
    public bool CoverPaletteEnabled { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public InterfaceTheme InterfaceTheme { get; set; } = InterfaceTheme.Dark;
    public bool InterfaceGlassEnabled { get; set; } = true;
    public bool SoundSenseEnabled { get; set; } = true;
    public double SoundSenseIntensity { get; set; } = 0.7;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LyricSource LyricsSource { get; set; } = LyricSource.Lrcmux;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WordAnimationStyle WordAnimation { get; set; } = WordAnimationStyle.Fade;
    public double WordMotionStrength { get; set; } = 0.65;
    public bool IntroDotsEnabled { get; set; } = true;
    public bool InterludeAnimationEnabled { get; set; } = true;

    /// <summary>The lyrics hold still and glide down when the first word of the next verse appears, easing in and out equally.</summary>
    public bool TimedLyricScroll { get; set; } = true;
    public bool AnimatedCoversEnabled { get; set; }
    public bool AutoUpdateEnabled { get; set; } = true;
    public int SchemaVersion { get; set; }
    public string LyricsFontFamily { get; set; } = "Segoe UI Variable Display";
    public string LyricsFontWeight { get; set; } = "SemiBold";
    public int AnimationSoftness { get; set; } = 50;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppLanguage Language { get; set; } = AppLanguage.English;
    public DesignProfile? ActiveDesign { get; set; }
    public int MobilePresetIndex { get; set; } = 1;

    // ---- 0.9.40 ----
    /// <summary>Per-line timing: track → (original time in ms → offset in ms).</summary>
    public Dictionary<string, Dictionary<string, int>> PerLineOffsetMs { get; set; } = new();
    /// <summary>Lyrics picked by hand from Lrcmux or LyricsPlus (track → provider).</summary>
    public Dictionary<string, string> ManualPins { get; set; } = new();
    /// <summary>Pronunciation in Latin letters under each line: automatic by default (only for an alphabet the app language doesn't use).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RomanizationMode Romanization { get; set; } = RomanizationMode.Auto;
    public bool GlobalHotkeysEnabled { get; set; } = true;
    public bool ObsOverlayEnabled { get; set; } = false;
    public int ObsOverlayPort { get; set; } = 7531;
    /// <summary>Look of the OBS overlay, 1 to 3 (see <see cref="Glowline.Services.OverlayDesigns"/>).</summary>
    public int ObsOverlayDesign { get; set; } = 1;
    /// <summary>The floating lyrics window on the desktop (Ctrl+Alt+Shift+M).</summary>
    public bool FloatingOverlayEnabled { get; set; } = false;
    public int FloatingOverlayDesign { get; set; } = 1;
    public double? FloatingOverlayLeft { get; set; }
    public double? FloatingOverlayTop { get; set; }
    public bool DiscordPresenceEnabled { get; set; }

    // ---- 0.9.41 ----
    /// <summary>Show the current lyric line in the Discord status.</summary>
    public bool DiscordShowLyrics { get; set; }
    /// <summary>Translate the lyrics into the app language (sends the text to Google Translate).</summary>
    public bool TranslationEnabled { get; set; }
    /// <summary>Look of the share image: 0 cover, 1 gradient, 2 light.</summary>
    public int ShareStyle { get; set; }
    /// <summary>Shape of the share image: 0 portrait 4:5, 1 story 9:16, 2 square 1:1.</summary>
    public int ShareFormat { get; set; } = 1;
    /// <summary>The best score in Glow Run, the easter egg behind the quick menu's logo.</summary>
    public int GlowRunBest { get; set; }
    /// <summary>Glow Run's own sound volume (0..1), apart from the desktop's.</summary>
    public double GlowRunVolume { get; set; } = 0.6;

    // ---- 1.0.0 ----
    /// <summary>Turns off the heavy effects (blur, glow, particles, SoundSense, animated covers) and caps the frame rate.</summary>
    public bool LowResourceMode { get; set; }
    /// <summary>Whether the low resources mode was already chosen for this computer (on the first launch, or by the user).</summary>
    public bool LowResourceModeDecided { get; set; }
    /// <summary>Frame rate limit of the full-screen lyrics: 0 = automatic (half of the screen's refresh rate on fast screens), -1 = none (every refresh), otherwise frames per second.</summary>
    public int FrameRateLimit { get; set; }
    /// <summary>The saved design (from the designs library) that is in use; empty for the default look.</summary>
    public string ActiveDesignId { get; set; } = "";
    /// <summary>The version that ran last time ("" before 1.0.0): decides the tour and the What's new card.</summary>
    public string LastRunVersion { get; set; } = "";
    /// <summary>The guided tour of the app was shown (finished or skipped).</summary>
    public bool TutorialDone { get; set; }
    /// <summary>The tour of the design editor was shown.</summary>
    public bool DesignTutorialDone { get; set; }

    // ---- Director ----
    /// <summary>How well the 3D stage is drawn here; Auto picks the best this computer can hold.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StageQualityLevel StageQuality { get; set; } = StageQualityLevel.Auto;
    /// <summary>The details picked by hand (used by the Custom level).</summary>
    public StageSettings StageCustom { get; set; } = new();
    /// <summary>What Auto found: the graphics card and screen it was measured on, the level and the measured time.</summary>
    public string StageAutoKey { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StageQualityLevel StageAutoLevel { get; set; } = StageQualityLevel.Auto;
    public double StageAutoMs { get; set; }
    /// <summary>The tour of the Director was shown (it replaced the older design editor).</summary>
    public bool DirectorTourDone { get; set; }

    /// <summary>AI apps on this computer may edit the visualizer (the MCP server). Off until the user turns it on.</summary>
    public bool AiAccess { get; set; }
}
