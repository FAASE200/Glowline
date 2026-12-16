using System;
using System.Collections.Generic;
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
    /// <summary>What an AI app sends goes through the checks of a shared .glow, and the rest of the design stays as it was.</summary>
    static void RunAiChecks(Action<bool, string> check)
    {
        static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();
        static bool Refused(Action edit)
        {
            try { edit(); return false; }
            catch (InvalidDataException) { return true; }
        }

        var layers = new List<SceneLayer> { new() { Id = "mine", Kind = SceneLayerKind.Shape, Locked = true, Fill = "#123456", Order = 3 } };
        var (added, ids) = LayerEdits.Add(layers, Json("""
            {"elements":[{"id":"a","kind":"Shape","shape":"Ellipse","parts":["Intro","Breaks"],"loop":{"seconds":6,"keys":[{"at":0},{"at":0.5,"rotationZ":90,"scale":1.5}]}},{"kind":"Text","text":"{title}"}]}
            """), 10);
        check(added.Count == 3 && ids.Count == 2 && ids[0] == "a" && added[0].Fill == "#123456" && added[0].Locked && added[1].Order == 10 && added[2].Order == 11 &&
              added[1].Moments == (SongMoments.Intro | SongMoments.Breaks) && added[1] is { Shape: SceneShape.Ellipse, Loop: { Seconds: 6, Keys: [{ Scale: 1 }, { RotationZ: 90, Scale: 1.5 }] } },
            "an AI app adds elements and leaves the rest alone");
        var normal = new SceneLayer();
        var plain = added[2];
        check(plain.Opacity == normal.Opacity && plain.FontSize == normal.FontSize && plain.ShadowBlur == normal.ShadowBlur && plain.Color == normal.Color && plain.Moments == normal.Moments && plain.Visible && !plain.Locked,
            "fields an AI app leaves out keep their normal values");
        var moved = LayerEdits.Update(added, Json("""{"elements":[{"id":"a","x":0.2}]}"""));
        check(moved[1].X == 0.2 && moved[1].Shape == SceneShape.Ellipse && moved[1].Loop?.Keys.Count == 2 && added[1].X == 0.5, "a change of an AI app touches only its field");
        check(LayerEdits.Update(added, Json("""{"elements":[{"id":"a","loop":{"keys":[]}}]}"""))[1].Loop is null, "an empty list of keys removes the loop");
        check(LayerEdits.Remove(added, Json("""{"ids":["a"]}""")).Count == 2 && added.Count == 3, "an AI app removes an element");
        var told = LayerEdits.Describe(added);
        check(told.Count == 3 && told[1]!["parts"]!.AsArray().Count == 2 && told[1]!["text"] is null && told[1]!["opacity"] is null && told[2]!["text"] is not null && told[2]!["shape"] is null,
            "the design is described without its default values: " + told.ToJsonString());

        foreach (var (name, edit) in new (string, Action)[]
        {
            ("a change to a locked element", () => LayerEdits.Update(added, Json("""{"elements":[{"id":"mine","x":1}]}"""))),
            ("removing a locked element", () => LayerEdits.Remove(added, Json("""{"ids":["mine"]}"""))),
            ("an unknown field", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Shape","size":2}]}"""), 1)),
            ("a value out of range", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Shape","x":900}]}"""), 1)),
            ("an empty value", () => LayerEdits.Update(added, Json("""{"elements":[{"id":"a","x":null}]}"""))),
            ("too many elements", () => LayerEdits.Add(added, new JsonObject { ["elements"] = new JsonArray(Enumerable.Range(0, SceneLimits.MaxLayers - 2).Select(_ => (JsonNode)new JsonObject { ["kind"] = "Shape" }).ToArray()) }, 1)),
            ("a repeated id", () => LayerEdits.Add(added, Json("""{"elements":[{"id":"a","kind":"Shape"}]}"""), 1)),
            ("an id that is a path", () => LayerEdits.Add(added, Json("""{"elements":[{"id":"../x","kind":"Shape"}]}"""), 1)),
            ("a key with an unknown field", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Shape","loop":{"keys":[{"at":0,"part":"Intro"}]}}]}"""), 1)),
            ("a loop out of range", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Shape","loop":{"seconds":0,"keys":[{"at":0}]}}]}"""), 1)),
            ("a kind that does not exist", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Model"}]}"""), 1)),
            ("a setting of another kind", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Shape","text":"hi"}]}"""), 1)),
            ("a picture without its file", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Image"}]}"""), 1)),
            ("a file that is a path", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Image","asset":"..\\..\\secret.png"}]}"""), 1)),
            ("a file that does not exist", () => LayerEdits.Add(added, Json("""{"elements":[{"kind":"Image","asset":"bg-123.png"}]}"""), 1)),
            ("an element that is not one", () => LayerEdits.Add(added, Json("""{"elements":["cube"]}"""), 1)),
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
