using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Glowline.Services.Mcp;

/// <summary>
/// "Glowline.exe mcp": what an AI app starts. It has no window, talks MCP through its standard input and output
/// and passes every call to the Glowline that is open. It ends when the AI app closes the line.
/// </summary>
public static class McpProcess
{
    const string NotReachable =
        "Glowline is not open, or it does not allow AI apps yet. Ask the user to open Glowline, open the design editor (Glowline Director), " +
        "go to its AI tab and turn on the switch there. Then try again.";

    public static bool Asked(IReadOnlyList<string> args) => args.Count > 0 && args[0] is "mcp" or "--mcp";

    public static async Task RunAsync()
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "glowline", Title = "Glowline", Version = UpdateService.CurrentVersionText },
            ServerInstructions = McpTools.Instructions,
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = McpTools.All.Select(Describe).ToList() }),
                CallToolHandler = (request, token) => CallAsync(request.Params, token),
            },
        };
        await using var server = McpServer.Create(new StdioServerTransport("glowline"), options);
        await server.RunAsync();
    }

    static Tool Describe(McpToolInfo tool) => new()
    {
        Name = tool.Name,
        Title = tool.Title,
        Description = tool.Description,
        InputSchema = JsonSerializer.SerializeToElement(tool.Schema),
        Annotations = new ToolAnnotations { Title = tool.Title, ReadOnlyHint = tool.ReadOnly, DestructiveHint = tool.Destructive, OpenWorldHint = false },
    };

    static async ValueTask<CallToolResult> CallAsync(CallToolRequestParams? call, CancellationToken token)
    {
        McpAnswer answer;
        if (call is null || McpTools.All.All(t => t.Name != call.Name)) answer = new McpAnswer("Glowline has no tool with that name.", Error: true);
        else if (call.Name == McpTools.Guide) answer = new McpAnswer(McpTools.GuideText());
        else
        {
            try
            {
                var arguments = new JsonObject();
                if (call.Arguments is not null)
                    foreach (var (key, value) in call.Arguments) arguments[key] = JsonNode.Parse(value.GetRawText());
                answer = await McpBridge.AskAsync(call.Name, arguments, token) ?? new McpAnswer(NotReachable, Error: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                answer = new McpAnswer("Glowline did not answer: " + ex.Message, Error: true);
            }
        }
        var content = new List<ContentBlock> { new TextContentBlock { Text = answer.Text } };
        foreach (var picture in answer.Pictures ?? Array.Empty<byte[]>()) content.Add(ImageContentBlock.FromBytes(picture, "image/jpeg"));
        return new CallToolResult { Content = content, IsError = answer.Error };
    }
}
