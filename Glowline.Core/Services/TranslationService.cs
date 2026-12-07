using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Glowline.Localization;

namespace Glowline.Services;

/// <summary>
/// Translates the lyrics line by line into the app language. Off by default:
/// turning it on sends the lyrics text to Google Translate. Each line is sent as
/// its own entry of one request, so the translations always line up with the
/// lyrics and every line gets its own language: in a song that mixes Korean and
/// Spanish, only the Korean lines are translated for a Spanish reader. Results are
/// cached on disk per song and language, so each song is sent only once.
/// </summary>
public static class TranslationService
{
    const int MaxChunkChars = 1800;
    const int MaxChunkLines = 60;
    const long MaxResponseBytes = 1L * 1024 * 1024;
    const int CacheVersion = 1;

    static readonly ExternalHostPolicy Hosts = ExternalHostPolicy.Of("translate.googleapis.com");
    static readonly HttpClient Http = ExternalHttp.CreateClient(
        TimeSpan.FromSeconds(20), AppInfo.UserAgent, "application/json");

    sealed class CacheFile
    {
        public int Version { get; set; }
        public string Language { get; set; } = "";
        public List<string> Lines { get; set; } = new();
    }

    /// <summary>Language code used by the translation service for an app language.</summary>
    public static string LanguageCode(AppLanguage language) => language switch
    {
        AppLanguage.Spanish => "es",
        AppLanguage.English => "en",
        AppLanguage.PortugueseBrazil => "pt",
        AppLanguage.French => "fr",
        AppLanguage.German => "de",
        AppLanguage.Italian => "it",
        AppLanguage.Japanese => "ja",
        AppLanguage.Korean => "ko",
        AppLanguage.ChineseSimplified => "zh-CN",
        AppLanguage.Russian => "ru",
        _ => "en",
    };

    static string BaseLanguage(string code) =>
        code.Split('-')[0].ToLowerInvariant();

    /// <summary>
    /// Translates <paramref name="texts"/>. The result has the same length:
    /// "" where a line has nothing to translate. Returns an empty list when
    /// the lyrics are already in the target language, and null when the
    /// service could not be reached.
    /// </summary>
    public static async Task<IReadOnlyList<string>?> TranslateAsync(
        string trackKey, IReadOnlyList<string> texts, string targetLanguage, CancellationToken ct)
    {
        if (texts.Count == 0) return Array.Empty<string>();

        var cached = LoadCache(trackKey, targetLanguage, texts.Count);
        if (cached is not null) return cached;

        try
        {
            var result = new string[texts.Count];
            Array.Fill(result, "");

            var index = 0;
            while (index < texts.Count)
            {
                ct.ThrowIfCancellationRequested();
                var batch = new List<int>();
                var chars = 0;
                for (; index < texts.Count && batch.Count < MaxChunkLines; index++)
                {
                    var clean = Flatten(texts[index]);
                    if (clean.Length == 0) continue;
                    if (batch.Count > 0 && chars + clean.Length > MaxChunkChars) break;
                    batch.Add(index);
                    chars += clean.Length + 1;
                }
                if (batch.Count == 0) continue;

                var lines = await TranslateBatchAsync(texts, batch, targetLanguage, ct).ConfigureAwait(false);
                for (var i = 0; i < batch.Count; i++)
                {
                    var (translated, detected) = lines[i];
                    var original = Flatten(texts[batch[i]]);
                    // A line already in the reader's language, or that the service gave back
                    // unchanged (a name, an interjection), needs no translation under it.
                    var readable = detected is not null && BaseLanguage(detected) == BaseLanguage(targetLanguage);
                    result[batch[i]] = readable || string.Equals(original, translated, StringComparison.OrdinalIgnoreCase)
                        ? ""
                        : translated;
                }
            }

            SaveCache(trackKey, targetLanguage, result);
            // Nothing to show: the lyrics are already in the app language.
            return Array.TrueForAll(result, string.IsNullOrEmpty) ? Array.Empty<string>() : result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Write("translate: " + ex.Message);
            return null;
        }
    }

    static async Task<(string Text, string? Detected)[]> TranslateBatchAsync(
        IReadOnlyList<string> texts, List<int> batch, string target, CancellationToken ct)
    {
        var lines = batch.ConvertAll(i => Flatten(texts[i]));
        try
        {
            return await RequestLinesAsync(lines, target, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write("translate (lines): " + ex.Message);
        }

        // Fallback: the whole verse as one text, which keeps the context, split back into lines.
        var (text, detected) = await RequestGoogleAsync(string.Join("\n", lines), target, ct).ConfigureAwait(false);
        var split = SplitLines(text, lines.Count);
        var result = new (string, string?)[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (split is not null)
            {
                result[i] = (split[i], detected);
                continue;
            }
            // The service merged or split lines: ask for each one on its own.
            var (one, oneDetected) = await RequestGoogleAsync(lines[i], target, ct).ConfigureAwait(false);
            result[i] = (Flatten(one), oneDetected);
        }
        return result;
    }

    /// <summary>One request with every line as its own entry: one translation and one language per line.</summary>
    static async Task<(string Text, string? Detected)[]> RequestLinesAsync(
        List<string> lines, string target, CancellationToken ct)
    {
        var uri = Hosts.Require(
            "https://translate.googleapis.com/translate_a/t?client=gtx&sl=auto&tl=" + Uri.EscapeDataString(target));
        var form = lines.ConvertAll(line => new KeyValuePair<string, string>("q", line));
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new FormUrlEncodedContent(form) };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ExternalDataException("Translation service answered " + (int)response.StatusCode + ".");
        var body = await ExternalHttp.ReadStringAsync(response, MaxResponseBytes, ct).ConfigureAwait(false);
        return ParseLines(body, lines.Count);
    }

    /// <summary>
    /// Reads the per-line reply: one entry per line, either the text alone or [text, detected language].
    /// Throws when the count doesn't match, so no translation lands under the wrong line.
    /// </summary>
    internal static (string Text, string? Detected)[] ParseLines(string json, int expected)
    {
        using var doc = JsonDocument.Parse(json, ExternalHttp.JsonOptions);
        var root = doc.RootElement;
        // A single line may come back as a bare entry instead of a list of one.
        if (expected == 1 && root.ValueKind == JsonValueKind.Array && root.GetArrayLength() == 2 &&
            root[0].ValueKind == JsonValueKind.String && root[1].ValueKind == JsonValueKind.String)
            return new[] { (Flatten(root[0].GetString() ?? ""), root[1].GetString()) };
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != expected)
            throw new ExternalDataException("Unexpected translation reply.");
        var result = new (string, string?)[expected];
        var i = 0;
        foreach (var entry in root.EnumerateArray())
        {
            result[i++] = entry.ValueKind switch
            {
                JsonValueKind.String => (Flatten(entry.GetString() ?? ""), null),
                JsonValueKind.Array when entry.GetArrayLength() > 0 && entry[0].ValueKind == JsonValueKind.String =>
                    (Flatten(entry[0].GetString() ?? ""),
                     entry.GetArrayLength() > 1 && entry[1].ValueKind == JsonValueKind.String ? entry[1].GetString() : null),
                _ => throw new ExternalDataException("Unexpected translation reply."),
            };
        }
        return result;
    }

    static async Task<(string Text, string? Detected)> RequestGoogleAsync(
        string text, string target, CancellationToken ct)
    {
        var uri = Hosts.Require(
            "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&dt=t&tl=" +
            Uri.EscapeDataString(target));
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", text) }),
        };
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ExternalDataException("Translation service answered " + (int)response.StatusCode + ".");
        var body = await ExternalHttp.ReadStringAsync(response, MaxResponseBytes, ct).ConfigureAwait(false);
        return ParseResponse(body);
    }

    /// <summary>Reads the text and the detected language out of the service's reply.</summary>
    internal static (string Text, string? Detected) ParseResponse(string json)
    {
        using var doc = JsonDocument.Parse(json, ExternalHttp.JsonOptions);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0 ||
            root[0].ValueKind != JsonValueKind.Array)
            throw new ExternalDataException("Unexpected translation reply.");

        var text = new StringBuilder();
        foreach (var segment in root[0].EnumerateArray())
        {
            if (segment.ValueKind == JsonValueKind.Array && segment.GetArrayLength() > 0 &&
                segment[0].ValueKind == JsonValueKind.String)
                text.Append(segment[0].GetString());
        }

        string? detected = null;
        if (root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String)
            detected = root[2].GetString();
        return (text.ToString(), detected);
    }

    /// <summary>Splits the translated text back into lines; null if the count differs.</summary>
    internal static string[]? SplitLines(string text, int expected)
    {
        var parts = text.Replace("\r", "").Split('\n');
        if (parts.Length != expected) return null;
        for (var i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
        return parts;
    }

    static string Flatten(string text) =>
        text.Replace("\r", " ").Replace("\n", " ").Trim();

    // ------------------------------------------------------------------
    // Disk cache
    // ------------------------------------------------------------------

    static string CachePath(string trackKey, string language, int count)
    {
        var hash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{trackKey}|{language}|{count}")))[..24];
        return Path.Combine(StoragePaths.CacheDirectory, "translations", hash + ".json");
    }

    static IReadOnlyList<string>? LoadCache(string trackKey, string language, int count)
    {
        try
        {
            var path = CachePath(trackKey, language, count);
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > 512 * 1024) return null;
            var file = JsonSerializer.Deserialize<CacheFile>(File.ReadAllBytes(path));
            if (file is null || file.Version != CacheVersion || file.Language != language) return null;
            // All empty = the lyrics were already in this language.
            if (file.Lines.TrueForAll(string.IsNullOrEmpty)) return Array.Empty<string>();
            return file.Lines.Count == count ? file.Lines : null;
        }
        catch
        {
            return null;
        }
    }

    static void SaveCache(string trackKey, string language, IReadOnlyList<string> lines)
    {
        try
        {
            var path = CachePath(trackKey, language, lines.Count);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var file = new CacheFile { Version = CacheVersion, Language = language };
            foreach (var line in lines) file.Lines.Add(line ?? "");
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(file));
            Prune(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex)
        {
            Log.Write("translate cache: " + ex.Message);
        }
    }

    // Keeps the folder small: only the 300 newest translations stay.
    static void Prune(string directory)
    {
        try
        {
            var files = new DirectoryInfo(directory).GetFiles("*.json");
            if (files.Length <= 300) return;
            Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (var i = 300; i < files.Length; i++) files[i].Delete();
        }
        catch
        {
        }
    }
}
