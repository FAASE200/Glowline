using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Glowline.Models;
using Glowline.Services.Mcp;

namespace Glowline;

internal static partial class SelfTest
{
    /// <summary>What an AI app sends goes through the checks of a shared .glow, and the rest of the stage stays as it was.</summary>
    static void RunAiChecks(Action<bool, string> check)
    {
        static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();
        static bool Refused(Action edit)
        {
            try { edit(); return false; }
            catch (InvalidDataException) { return true; }
        }

        var stage = new Stage3D { Distance = 9 };
        stage.Objects.Add(new StageObject { Id = "mine", Kind = StageKind.Shape, Locked = true, Color = "#123456" });
        var (added, ids) = StageEdits.Add(stage, Json("""
            {"objects":[{"id":"a","kind":"Shape","shape":"Gem","parts":["Intro","Breaks"],"clips":[{"part":"Breaks","enter":"Fly"}]},{"kind":"Text","text":"{title}"}]}
            """));
        check(added.Objects.Count == 3 && ids.Count == 2 && ids[0] == "a" && added.Distance == 9 && added.Objects[0].Color == "#123456" &&
              added.Objects[1].Moments == (SongMoments.Intro | SongMoments.Breaks) && added.Objects[1].Clips[0].Enter == StageEnter.Fly,
            "an AI app adds 3D objects and leaves the rest alone");
        var normal = new StageObject();
        var plain = added.Objects[2];
        check(plain.Roughness == normal.Roughness && plain.Scale == normal.Scale && plain.Opacity == normal.Opacity && plain.Depth == normal.Depth &&
              plain.Bevel == normal.Bevel && plain.Moments == normal.Moments,
            "fields an AI app leaves out keep their normal values");
        var moved = StageEdits.Update(added, Json("""{"objects":[{"id":"a","x":2}]}"""));
        check(moved.Objects[1].X == 2 && moved.Objects[1].Shape == StageShape.Gem && moved.Objects[1].Clips.Count == 1 && added.Objects[1].X == 0,
            "a change of an AI app touches only its field");
        check(StageEdits.Scene(added, Json("""{"yaw":30}""")) is { Yaw: 30, Distance: 9, Objects.Count: 3 }, "an AI app changes the camera alone");
        check(StageEdits.Remove(added, Json("""{"ids":["a"]}""")).Objects.Count == 2 && added.Objects.Count == 3, "an AI app removes an object");
        var told = StageEdits.Describe(added);
        check(told["objects"]!.AsArray().Count == 3 && told["distance"]!.GetValue<double>() == 9 && told["fov"] is null &&
              told["objects"]![1]!["parts"]!.AsArray().Count == 2 && told["objects"]![1]!["text"] is null,
            "the design is described without its default values");

        foreach (var (name, edit) in new (string, Action)[]
        {
            ("a change to a locked object", () => StageEdits.Update(added, Json("""{"objects":[{"id":"mine","x":1}]}"""))),
            ("removing a locked object", () => StageEdits.Remove(added, Json("""{"ids":["mine"]}"""))),
            ("an unknown field", () => StageEdits.Add(added, Json("""{"objects":[{"kind":"Shape","size":2}]}"""))),
            ("a value out of range", () => StageEdits.Add(added, Json("""{"objects":[{"kind":"Shape","z":900}]}"""))),
            ("an empty value", () => StageEdits.Scene(added, Json("""{"yaw":null}"""))),
            ("too many objects", () => StageEdits.Add(added, new JsonObject { ["objects"] = new JsonArray(Enumerable.Range(0, 22).Select(_ => (JsonNode)new JsonObject { ["kind"] = "Shape" }).ToArray()) })),
            ("a repeated id", () => StageEdits.Add(added, Json("""{"objects":[{"id":"a","kind":"Shape"}]}"""))),
            ("an id that is a path", () => StageEdits.Add(added, Json("""{"objects":[{"id":"../x","kind":"Shape"}]}"""))),
            ("an object that is not one", () => StageEdits.Add(added, Json("""{"objects":["cube"]}"""))),
        })
            check(Refused(edit), "refused from an AI app: " + name);

        check(McpTools.All.All(t => t.Schema["type"]!.GetValue<string>() == "object" && t.Schema["properties"] is not null && t.Description.Length > 10) &&
              McpTools.GuideText().Contains("{title}") && !McpTools.GuideText().Contains("{{"),
            "every AI tool has its schema and the guide is complete");

        // The line between the process the AI app starts and this one.
        static async Task<(McpAnswer? Good, McpAnswer? Bad, McpAnswer? Closed)> Talk()
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            McpAnswer? good, bad;
            using (new McpBridge((tool, arguments) => tool == "echo"
                ? Task.FromResult(new McpAnswer((string?)arguments["text"] ?? "", Pictures: new[] { new byte[300_000] }))
                : throw new InvalidDataException("no such tool")))
            {
                good = await McpBridge.AskAsync("echo", new JsonObject { ["text"] = "línea 1\nlínea 2 ♪" }, limit.Token);
                bad = await McpBridge.AskAsync("other", new JsonObject(), limit.Token);
            }
            await Task.Delay(200, limit.Token);
            return (good, bad, await McpBridge.AskAsync("echo", new JsonObject(), limit.Token));
        }
        var (good, bad, closed) = Task.Run(Talk).GetAwaiter().GetResult();
        check(good is { Error: false, Text: "línea 1\nlínea 2 ♪", Pictures: { Length: 1 } } && good.Pictures[0].Length == 300_000, "the AI line carries texts and pictures");
        check(bad is { Error: true, Text: "no such tool" }, "the AI line carries the reason of a refusal");
        check(closed is null, "nobody answers on the AI line when access is off");
    }
}
