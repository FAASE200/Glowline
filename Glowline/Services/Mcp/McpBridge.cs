using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Glowline.Services.Mcp;

/// <summary>What a tool gives back: a text, and pictures (JPEG) if it has any.</summary>
public sealed record McpAnswer(string Text, bool Error = false, byte[][]? Pictures = null);

/// <summary>
/// The private line between the small process an AI app starts (Glowline.exe mcp) and the Glowline that is open:
/// a named pipe that only this Windows user can open. There is no network port. One call per connection, one line each way.
/// </summary>
public sealed class McpBridge : IDisposable
{
    const int MaxRequest = 512 * 1024;
    const int MaxAnswer = 16 * 1024 * 1024;
    const int Listeners = 3;

    readonly Func<string, JsonObject, Task<McpAnswer>> _run;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _turn = new(1, 1);

    // Every data folder has its own line, so a test copy never answers for the real one.
    static string PipeName => "Glowline.Mcp." + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(SettingsService.DataDir).ToUpperInvariant())))[..16];

    public McpBridge(Func<string, JsonObject, Task<McpAnswer>> run)
    {
        _run = run;
        for (var i = 0; i < Listeners; i++) _ = Task.Run(ListenAsync);
        Log.Write("mcp: access on");
    }

    async Task ListenAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                // Whoever connects and says nothing does not keep the line busy.
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(token);
                patience.CancelAfter(TimeSpan.FromSeconds(10));
                if (await ReadLineAsync(pipe, MaxRequest, patience.Token) is not { } line) continue;
                var answer = await AnswerAsync(line, token);
                using var patienceToWrite = CancellationTokenSource.CreateLinkedTokenSource(token);
                patienceToWrite.CancelAfter(TimeSpan.FromSeconds(30));
                await WriteLineAsync(pipe, JsonSerializer.Serialize(answer), patienceToWrite.Token);
                // The other side closes once it has read everything.
                await pipe.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, patienceToWrite.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
            catch (Exception ex)
            {
                Log.Write("mcp: " + ex.Message);
                try { await Task.Delay(2000, token); } catch (OperationCanceledException) { }
            }
        }
    }

    async Task<McpAnswer> AnswerAsync(string line, CancellationToken token)
    {
        await _turn.WaitAsync(token);
        try
        {
            var request = JsonNode.Parse(line) as JsonObject ?? throw new InvalidDataException("The request is not valid.");
            var tool = (string?)request["tool"] ?? "";
            var answer = await _run(tool, request["arguments"] as JsonObject ?? new JsonObject());
            Log.Write($"mcp: {(tool.Length > 40 ? "?" : tool)} {(answer.Error ? "refused" : "ok")}");
            return answer;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            Log.Write("mcp: refused: " + ex.Message);
            return new McpAnswer(ex.Message, Error: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write("mcp: " + ex);
            return new McpAnswer("Glowline could not do it: " + ex.Message, Error: true);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>Asks the Glowline that is open. Null when there is none, or it does not allow it.</summary>
    public static async Task<McpAnswer?> AskAsync(string tool, JsonObject arguments, CancellationToken token)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(1500, token);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        await WriteLineAsync(pipe, new JsonObject { ["tool"] = tool, ["arguments"] = arguments.DeepClone() }.ToJsonString(), token);
        var line = await ReadLineAsync(pipe, MaxAnswer, token) ?? throw new IOException("the connection was closed.");
        return JsonSerializer.Deserialize<McpAnswer>(line);
    }

    static async Task WriteLineAsync(Stream stream, string line, CancellationToken token)
    {
        // JSON never has a line break of its own here, so one marks the end.
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), token);
        await stream.FlushAsync(token);
    }

    static async Task<string?> ReadLineAsync(Stream stream, int max, CancellationToken token)
    {
        using var all = new MemoryStream();
        var part = new byte[16 * 1024];
        while (true)
        {
            var count = await stream.ReadAsync(part, token);
            if (count == 0) return null;
            var end = Array.IndexOf(part, (byte)'\n', 0, count);
            all.Write(part, 0, end < 0 ? count : end);
            if (all.Length > max) throw new InvalidDataException("The message is too long.");
            if (end >= 0) return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        Log.Write("mcp: access off");
    }
}
