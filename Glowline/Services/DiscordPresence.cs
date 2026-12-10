using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Glowline.Services;

/// <summary>
/// Shows the song that's playing on your Discord profile ("Listening to ...").
/// Talks to the Discord app on the same computer through its local pipe
/// (discord-ipc-N); it doesn't use the internet or ask you to sign in.
/// Discord rate-limits status changes, so with lyrics on each status carries
/// the lyrics up to the next change instead of a single line.
/// </summary>
public sealed class DiscordPresence : IDisposable
{
    /// <summary>
    /// Id of the "Glowline" application in the Discord developer portal.
    /// It is not a secret. Empty = feature unavailable.
    /// </summary>
    public const string ClientId = "1575888637562982603";

    public static bool IsConfigured => ClientId.Length > 0;

    /// <summary>Discord accepts about 5 status changes every 20 s, so one goes out at most this often.</summary>
    static readonly TimeSpan SendInterval = TimeSpan.FromSeconds(4);

    /// <summary>How much of the song one status covers: the wait between sends plus Discord's own delay in showing it.</summary>
    public const double UpdateSeconds = 4.5;

    /// <summary>Discord's limit for a line of text in the status.</summary>
    const int MaxText = 128;

    readonly SemaphoreSlim _gate = new(1, 1);
    NamedPipeClientStream? _pipe;
    bool _enabled;
    NowPlayingHub.Snapshot? _pending;
    DateTime _lastSent = DateTime.MinValue;
    DateTime _nextConnectAttempt = DateTime.MinValue;
    int _sending;

    /// <summary>Show the current lyric line instead of the artist (changes are rate-limited).</summary>
    public bool ShowLyrics { get; set; }

    public bool IsConnected => _pipe?.IsConnected == true;

    public bool IsEnabled => _enabled;

    public void SetEnabled(bool enabled)
    {
        enabled &= IsConfigured;
        if (_enabled == enabled) return;
        _enabled = enabled;
        if (!enabled) _ = ClearAndCloseAsync();
    }

    public void Update(NowPlayingHub.Snapshot snapshot)
    {
        if (!_enabled) return;
        _pending = snapshot;
        if (Interlocked.Exchange(ref _sending, 1) == 1) return;
        _ = Task.Run(SendLoopAsync);
    }

    async Task SendLoopAsync()
    {
        try
        {
            // Discord accepts at most ~5 updates every 20 s: wait between sends
            // and only send the latest pending state.
            var wait = SendInterval - (DateTime.UtcNow - _lastSent);
            if (wait > TimeSpan.Zero) await Task.Delay(wait).ConfigureAwait(false);
            var snapshot = Interlocked.Exchange(ref _pending, null);
            if (snapshot is null || !_enabled) return;
            await SendActivityAsync(snapshot).ConfigureAwait(false);
            _lastSent = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Log.Write("discord: " + ex.Message);
            Close();
        }
        finally
        {
            Interlocked.Exchange(ref _sending, 0);
            if (_pending is not null && _enabled && Interlocked.Exchange(ref _sending, 1) == 0)
                _ = Task.Run(SendLoopAsync);
        }
    }

    async Task SendActivityAsync(NowPlayingHub.Snapshot s)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!await EnsureConnectedAsync().ConfigureAwait(false)) return;

            object? activity = null;
            if (s.Title.Length > 0 && s.Playing)
            {
                // Measure from when the position was read, not from when it is sent:
                // sends can wait several seconds for Discord's rate limit, and using
                // the send time would make the progress bar run behind by that wait.
                var captured = s.CapturedAt == default ? DateTimeOffset.UtcNow : s.CapturedAt;
                var start = captured - TimeSpan.FromSeconds(Math.Max(0, s.Position));
                long? end = s.Duration is > 0 ? (start + TimeSpan.FromSeconds(s.Duration.Value)).ToUnixTimeMilliseconds() : null;
                // "Apple Music · Glowline": the header of the card is always the
                // Discord application's name, so the player goes in the line below.
                var badge = s.Player.Length > 0 ? $"{s.Player} · Glowline" : "Glowline";
                var artist = s.Artist.Length > 0 ? s.Artist : "Glowline";
                // With lyrics on, the lyrics take both lines under the title (the second
                // line is the cover's text); the artist only shows between verses.
                var lyrics = ShowLyrics && s.HasLyrics ? s.DiscordLyrics.Trim() : "";
                var (first, rest) = SplitText(lyrics);
                var coverText = lyrics.Length > 0 ? rest : s.Album.Length > 0 ? s.Album : s.Title;
                var assets = new System.Collections.Generic.Dictionary<string, string>();
                // The song's cover when it has a public address, with the Glowline
                // icon as a small badge; otherwise just the Glowline icon.
                if (IsUsableImageUrl(s.CoverUrl))
                {
                    assets["large_image"] = s.CoverUrl;
                    assets["small_image"] = "glowline";
                    assets["small_text"] = Clip(badge);
                }
                else
                {
                    assets["large_image"] = "glowline";
                    if (lyrics.Length == 0) coverText = s.Album.Length > 0 ? s.Album : badge;
                }
                if (coverText.Length > 0) assets["large_text"] = Clip(coverText);
                activity = new
                {
                    type = 2, // "Listening to"
                    details = Clip(s.Title),
                    state = Clip(lyrics.Length > 0 ? first : artist),
                    timestamps = end is null
                        ? (object)new { start = start.ToUnixTimeMilliseconds() }
                        : new { start = start.ToUnixTimeMilliseconds(), end = end.Value },
                    assets,
                };
            }

            await WriteFrameAsync(1, new
            {
                cmd = "SET_ACTIVITY",
                args = new { pid = Environment.ProcessId, activity },
                nonce = Guid.NewGuid().ToString(),
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    async Task<bool> EnsureConnectedAsync()
    {
        if (_pipe?.IsConnected == true) return true;
        if (DateTime.UtcNow < _nextConnectAttempt) return false;
        _nextConnectAttempt = DateTime.UtcNow.AddSeconds(15);
        Close();

        // Waiting for a pipe that isn't there makes ConnectAsync spin a core for its whole timeout, and with
        // Discord closed that was ten tries every attempt: look at which pipes exist first.
        var existing = ExistingPipes();
        for (var i = 0; i < 10; i++)
        {
            if (existing is not null && !existing.Contains("discord-ipc-" + i)) continue;
            var pipe = new NamedPipeClientStream(".", "discord-ipc-" + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(250).ConfigureAwait(false);
                _pipe = pipe;
                await WriteFrameAsync(0, new { v = 1, client_id = ClientId }).ConfigureAwait(false);
                await ReadFrameAsync().ConfigureAwait(false); // READY
                _ = Task.Run(DrainAsync);
                Log.Write("discord: connected to discord-ipc-" + i);
                return true;
            }
            catch
            {
                pipe.Dispose();
                _pipe = null;
            }
        }
        return false;
    }

    /// <summary>The names of the pipes open on this computer, or null if the list can't be read (then every one is tried).</summary>
    static System.Collections.Generic.HashSet<string>? ExistingPipes()
    {
        try
        {
            var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.EnumerateFileSystemEntries(@"\\.\pipe\"))
                names.Add(Path.GetFileName(path));
            return names;
        }
        catch
        {
            return null;
        }
    }

    // Discord replies to every command; the replies must be read so the
    // pipe doesn't fill up.
    async Task DrainAsync()
    {
        try
        {
            while (_pipe?.IsConnected == true) await ReadFrameAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    async Task WriteFrameAsync(int opcode, object payload)
    {
        var pipe = _pipe ?? throw new IOException("Discord is not connected.");
        var body = JsonSerializer.SerializeToUtf8Bytes(payload);
        var header = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), body.Length);
        await pipe.WriteAsync(header).ConfigureAwait(false);
        await pipe.WriteAsync(body).ConfigureAwait(false);
        await pipe.FlushAsync().ConfigureAwait(false);
    }

    async Task ReadFrameAsync()
    {
        var pipe = _pipe ?? throw new IOException("Discord is not connected.");
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > 64 * 1024) throw new InvalidDataException("Invalid response from Discord.");
        var body = new byte[length];
        await pipe.ReadExactlyAsync(body).ConfigureAwait(false);
        var opcode = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (opcode == 2) throw new IOException("Discord closed the connection: " + Encoding.UTF8.GetString(body));
    }

    async Task ClearAndCloseAsync()
    {
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_pipe?.IsConnected == true)
                {
                    await WriteFrameAsync(1, new
                    {
                        cmd = "SET_ACTIVITY",
                        args = new { pid = Environment.ProcessId, activity = (object?)null },
                        nonce = Guid.NewGuid().ToString(),
                    }).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch
        {
        }
        Close();
    }

    // Discord accepts external images as https links of up to 256 characters.
    internal static bool IsUsableImageUrl(string url) =>
        url.Length is > 0 and <= 256 &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    static string Clip(string text) => text.Length <= MaxText ? (text.Length < 2 ? text + "  " : text) : text[..(MaxText - 1)].TrimEnd() + "…";

    /// <summary>Splits text over the two lines of the status, at a space so no word is cut in half.</summary>
    internal static (string First, string Second) SplitText(string text)
    {
        text = text.Trim();
        if (text.Length <= MaxText) return (text, "");
        var cut = text.LastIndexOf(' ', MaxText);
        if (cut < MaxText / 2) cut = MaxText;
        return (text[..cut].TrimEnd(), text[cut..].Trim());
    }

    void Close()
    {
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
    }

    public void Dispose()
    {
        _enabled = false;
        Close();
    }
}
