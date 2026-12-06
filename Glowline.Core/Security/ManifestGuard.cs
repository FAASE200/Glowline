using System.Text;
using System.Text.Json;

namespace Glowline.Security;

/// <summary>
/// First look at a package's manifest, before any value is read from it: valid
/// UTF-8, a bounded size, depth and number of tokens, no repeated keys (a
/// classic way to make two parsers disagree), tame key names, finite numbers
/// and text without spoofing characters. Values are then range-checked by the
/// reader that builds the design.
/// </summary>
public static class ManifestGuard
{
    public const int MaxDepth = 16;
    public const int MaxTokens = 60_000;
    public const int MaxStringLength = 4096;
    public const int MaxKeyLength = 48;
    public const int MaxArrayLength = 2048;

    public static string Check(byte[] utf8)
    {
        if (utf8.Length == 0) throw Bad("The manifest is empty.");
        if (utf8.Length > GlowLimits.MaxManifestBytes) throw Bad("The manifest is too large.");
        var span = utf8.AsSpan();
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) span = span[3..];

        string text;
        try { text = new UTF8Encoding(false, true).GetString(span); }
        catch (DecoderFallbackException ex) { throw Bad("The manifest is not valid UTF-8.", ex); }
        if (text.Contains('\0')) throw Bad("The manifest contains a NUL character.");

        var reader = new Utf8JsonReader(span, new JsonReaderOptions
        {
            MaxDepth = MaxDepth,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        });
        var scopes = new Stack<HashSet<string>?>();
        var arrayCounts = new Stack<int>();
        var tokens = 0;
        try
        {
            while (reader.Read())
            {
                if (++tokens > MaxTokens) throw Bad("The manifest has too many values.");
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        CountElement(scopes, arrayCounts);
                        scopes.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        scopes.Pop();
                        break;
                    case JsonTokenType.StartArray:
                        CountElement(scopes, arrayCounts);
                        scopes.Push(null);
                        arrayCounts.Push(0);
                        break;
                    case JsonTokenType.EndArray:
                        scopes.Pop();
                        arrayCounts.Pop();
                        break;
                    case JsonTokenType.PropertyName:
                        var key = reader.GetString() ?? "";
                        if (key.Length is 0 or > MaxKeyLength) throw Bad("The manifest has a key with an invalid length.");
                        foreach (var c in key)
                            if (!(char.IsAsciiLetterOrDigit(c) || c == '_'))
                                throw Bad($"The manifest has an invalid key: '{TextSafety.Clean(key, 32)}'.");
                        if (!scopes.Peek()!.Add(key)) throw Bad($"The manifest repeats the key '{key}'.");
                        break;
                    case JsonTokenType.String:
                        CountElement(scopes, arrayCounts);
                        var value = reader.GetString() ?? "";
                        if (value.Length > MaxStringLength) throw Bad("The manifest has a text that is too long.");
                        if (!TextSafety.IsSafe(value))
                            throw new GlowSecurityException(GlowThreat.Text,
                                "The manifest has a text with control or direction-changing characters.");
                        break;
                    case JsonTokenType.Number:
                        CountElement(scopes, arrayCounts);
                        if (!reader.TryGetDouble(out var d) || !double.IsFinite(d))
                            throw Bad("The manifest has a number that is not finite.");
                        break;
                    default:
                        CountElement(scopes, arrayCounts);
                        break;
                }
            }
        }
        catch (JsonException ex)
        {
            throw Bad("The manifest is not valid JSON.", ex);
        }
        catch (InvalidOperationException ex)
        {
            // Raised for text the reader cannot represent, such as an unpaired surrogate escape.
            throw new GlowSecurityException(GlowThreat.Text, "The manifest has text that is not valid Unicode.", ex);
        }
        return text;
    }

    static void CountElement(Stack<HashSet<string>?> scopes, Stack<int> arrayCounts)
    {
        // Only a value that sits directly inside an array counts toward that array's length.
        if (scopes.Count == 0 || scopes.Peek() is not null) return;
        var n = arrayCounts.Pop() + 1;
        if (n > MaxArrayLength) throw Bad("The manifest has an array that is too long.");
        arrayCounts.Push(n);
    }

    static GlowSecurityException Bad(string message, Exception? inner = null) =>
        new(GlowThreat.Manifest, message, inner);
}
