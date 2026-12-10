using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Glowline.Models;

namespace Glowline.Services;

/// <summary>
/// The lyrics of the current song as the OBS overlay page receives them: every line with the time it starts,
/// its words (time, text, whether a space follows), the backing vocals, the pronunciation and the translation.
/// The page keeps its own clock and animates from this, so nothing has to be sent while the song plays.
/// </summary>
public static class OverlayLyricsJson
{
    public static string Empty { get; } = "{\"key\":\"\",\"lines\":[]}";

    public static string Build(string key, IReadOnlyList<LrcLine> lines, bool showBackingVocals)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("key", key);
            json.WriteStartArray("lines");
            foreach (var line in lines)
            {
                json.WriteStartObject();
                json.WriteNumber("t", Math.Round(line.Time, 3));
                json.WriteString("x", line.Text);
                WriteWords(json, "w", line.Words);
                if (showBackingVocals && line.Background.Length > 0)
                {
                    json.WriteString("b", line.Background);
                    WriteWords(json, "bw", line.BackgroundWords);
                }
                if (line.Romanized.Length > 0) json.WriteString("r", line.Romanized);
                if (line.Translation.Length > 0) json.WriteString("tr", line.Translation);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static void WriteWords(Utf8JsonWriter json, string name, IReadOnlyList<LrcWord>? words)
    {
        if (words is not { Count: > 0 }) return;
        var gaps = WordSpacing.GapAfter(words);
        json.WriteStartArray(name);
        for (var i = 0; i < words.Count; i++)
        {
            var text = words[i].Text.TrimEnd();
            if (text.Length == 0) text = " ";
            json.WriteStartArray();
            json.WriteNumberValue(Math.Round(words[i].Time, 3));
            json.WriteStringValue(text);
            json.WriteBooleanValue(i < words.Count - 1 && gaps[i]);
            json.WriteEndArray();
        }
        json.WriteEndArray();
    }
}
