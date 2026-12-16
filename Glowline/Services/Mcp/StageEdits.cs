using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Glowline.Models;

namespace Glowline.Services.Mcp;

/// <summary>
/// Changes to a 3D stage written as JSON. Everything goes through the parser of the .glow files, so a wrong value is
/// refused with its reason and the stage that comes out is always one the app could have loaded.
/// </summary>
public static class StageEdits
{
    static readonly HashSet<string> SceneKeys = Keys(McpTools.SetScene);
    static readonly HashSet<string> ObjectKeys = Keys(McpTools.AddObjects, "objects");
    static readonly HashSet<string> LoopKeys = new() { "seconds", "mode", "shift", "keys" };
    static readonly HashSet<string> KeyKeys = new() { "at", "ease", "x", "y", "z", "rotationX", "rotationY", "rotationZ", "scale", "opacity", "glow" };
    static readonly HashSet<string> LyricKeys = new() { "lines", "lineWidth", "lineGap", "lineAlign", "lineMotion", "otherLines", "sungColor", "sungGlow", "sungLift", "hideFlat" };

    static HashSet<string> Keys(string tool, string? list = null)
    {
        var schema = McpTools.All.First(t => t.Name == tool).Schema["properties"]!.AsObject();
        if (list is not null) schema = schema[list]!["items"]!["properties"]!.AsObject();
        return schema.Select(p => p.Key).ToHashSet();
    }

    static JsonObject Json(Stage3D stage) => JsonNode.Parse(GlowPackageService.StageJson(stage))!.AsObject();

    /// <summary>An unknown field is an error the AI can correct, not something to drop in silence.</summary>
    public static void Check(JsonObject given, IReadOnlyCollection<string> known, string what)
    {
        foreach (var (key, value) in given)
        {
            if (!known.Contains(key)) throw new InvalidDataException($"{what} has no field '{Short(key)}'. It can have: {string.Join(", ", known)}.");
            if (value is null) throw new InvalidDataException($"The field '{key}' has no value.");
        }
    }

    static string Short(string text) => text.Length > 40 ? text[..40] : text;

    static JsonArray ListOf(JsonObject arguments, string key) =>
        arguments[key] is JsonArray { Count: > 0 } list ? list : throw new InvalidDataException($"'{key}' must be a list with at least one item.");

    public static string TextOf(JsonNode? node, string key) =>
        node is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0 ? text : throw new InvalidDataException($"'{key}' must be a text.");

    static void Merge(JsonObject into, JsonObject fields)
    {
        foreach (var (key, value) in fields)
        {
            if (key == "parts")
            {
                var moments = SongMoments.None;
                foreach (var part in value as JsonArray ?? throw new InvalidDataException("'parts' must be a list."))
                    moments |= PartOf(part);
                into["moments"] = (int)moments;
            }
            else if (key is "loop" or "cameraLoop")
            {
                var loop = value as JsonObject ?? throw new InvalidDataException($"'{key}' must be a JSON object.");
                Check(loop, LoopKeys, $"'{key}'");
                var keys = loop["keys"] as JsonArray ?? throw new InvalidDataException($"'{key}' needs its 'keys'. An empty list removes it.");
                foreach (var one in keys) Check(one as JsonObject ?? throw new InvalidDataException("Every key must be a JSON object."), KeyKeys, "A key");
                if (keys.Count == 0) into.Remove(key);
                else into[key] = loop.DeepClone();
            }
            else if (key == "asset")
            {
                var name = value is JsonValue v && v.TryGetValue<string>(out var text) ? text : throw new InvalidDataException("'asset' must be a text.");
                if (name.Length > 0 && VisualizerMediaStore.Resolve(name) is null && VisualizerMediaStore.ResolveModel(name) is null)
                    throw new InvalidDataException($"Glowline has no file called '{Short(name)}'. Use the name that add_model gave or one that get_design shows.");
                into[key] = name;
            }
            else into[key] = value!.DeepClone();
        }
    }

    public static SongMoments PartOf(JsonNode? node)
    {
        var name = TextOf(node, "part");
        return McpTools.Parts.Contains(name) ? Enum.Parse<SongMoments>(name)
            : throw new InvalidDataException("The parts of a song are: " + string.Join(", ", McpTools.Parts) + ".");
    }

    public static Stage3D Scene(Stage3D now, JsonObject fields)
    {
        Check(fields, SceneKeys, "The scene");
        var json = Json(now);
        Merge(json, fields);
        return GlowPackageService.ReadStage(json);
    }

    public static (Stage3D Stage, IReadOnlyList<string> Ids) Add(Stage3D now, JsonObject arguments)
    {
        var list = ListOf(arguments, "objects");
        if (now.Objects.Count + list.Count > StageLimits.MaxObjects)
            throw new InvalidDataException($"A 3D scene may have at most {StageLimits.MaxObjects} objects and this one has {now.Objects.Count}.");
        var json = Json(now);
        var used = now.Objects.Select(o => o.Id).ToHashSet();
        var ids = new List<string>();
        foreach (var node in list)
        {
            var fields = node as JsonObject ?? throw new InvalidDataException("Every object must be a JSON object.");
            Check(fields, ObjectKeys, "An object");
            if (!fields.ContainsKey("kind")) throw new InvalidDataException("An object needs its 'kind': Text, Shape, Lyrics, Picture or Model.");
            var id = fields.ContainsKey("id") ? TextOf(fields["id"], "id") : SceneLayer.NewId();
            if (id.Length > 24 || !id.All(char.IsAsciiLetterOrDigit)) throw new InvalidDataException("An id may only have up to 24 letters and digits.");
            if (!used.Add(id)) throw new InvalidDataException($"There is already an object with the id '{id}'.");
            CheckKind(fields, TextOf(fields["kind"], "kind"));
            if ((string?)fields["kind"] == nameof(StageKind.Model) && (fields["asset"] is not { } model || TextOrNothing(model).Length == 0))
                throw new InvalidDataException("A Model needs its 'asset': make one with add_model.");
            var item = new JsonObject();
            Merge(item, fields);
            item["id"] = id;
            json["objects"]!.AsArray().Add((JsonNode)item);
            ids.Add(id);
        }
        return (GlowPackageService.ReadStage(json), ids);
    }

    public static Stage3D Update(Stage3D now, JsonObject arguments)
    {
        var json = Json(now);
        foreach (var node in ListOf(arguments, "objects"))
        {
            var fields = node as JsonObject ?? throw new InvalidDataException("Every object must be a JSON object.");
            Check(fields, ObjectKeys, "An object");
            var o = Find(now, TextOf(fields["id"], "id"));
            CheckKind(fields, fields["kind"] is { } kind ? TextOf(kind, "kind") : o.Kind.ToString());
            Merge(json["objects"]!.AsArray().First(i => (string?)i!["id"] == o.Id)!.AsObject(), fields);
        }
        return GlowPackageService.ReadStage(json);
    }

    public static Stage3D Remove(Stage3D now, JsonObject arguments)
    {
        var stage = now.Clone();
        foreach (var id in ListOf(arguments, "ids").Select(i => TextOf(i, "ids")).Distinct().ToList())
        {
            var o = Find(now, id);
            stage.Objects.RemoveAll(s => s.Id == o.Id);
        }
        return stage;
    }

    /// <summary>Lyric settings on something else would be dropped in silence.</summary>
    static void CheckKind(JsonObject fields, string kind)
    {
        if (kind != nameof(StageKind.Lyrics) && fields.FirstOrDefault(f => LyricKeys.Contains(f.Key)).Key is { } key)
            throw new InvalidDataException($"'{key}' is only for objects of kind Lyrics.");
        if (kind == nameof(StageKind.Lyrics) && fields.ContainsKey("loop"))
            throw new InvalidDataException("The Lyrics object follows the song by itself and has no loop; use 'lineMotion'.");
        foreach (var (field, owner) in new[] { ("ownLook", nameof(StageKind.Model)), ("pictureStyle", nameof(StageKind.Picture)), ("corner", nameof(StageKind.Picture)) })
            if (fields.ContainsKey(field) && kind != owner) throw new InvalidDataException($"'{field}' is only for objects of kind {owner}.");
        if (fields["asset"] is { } asset && TextOrNothing(asset) is { Length: > 0 } file)
        {
            if (kind is not (nameof(StageKind.Model) or nameof(StageKind.Picture) or nameof(StageKind.Shape))) throw new InvalidDataException("'asset' is only for objects of kind Model, Picture or Shape.");
            if (VisualizerMediaStore.SanitizeModelName(file).Length > 0 != (kind == nameof(StageKind.Model))) throw new InvalidDataException("A Model needs a model, and a Picture or a Shape needs a picture.");
        }
    }

    static string TextOrNothing(JsonNode node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";

    static StageObject Find(Stage3D stage, string id)
    {
        var o = stage.Objects.FirstOrDefault(s => s.Id == id)
            ?? throw new InvalidDataException($"There is no object with the id '{Short(id)}'. The ids are: {string.Join(", ", stage.Objects.Select(s => s.Id))}.");
        if (o.Locked) throw new InvalidDataException($"The user has locked the object '{id}', so it cannot be changed.");
        return o;
    }

    /// <summary>The stage as the tools write it: names of the parts, and only what is not at its default.</summary>
    public static JsonObject Describe(Stage3D stage)
    {
        var plain = Json(new Stage3D());
        var json = Json(stage);
        foreach (var (key, value) in plain)
            if (key != "objects" && JsonNode.DeepEquals(json[key], value)) json.Remove(key);
        json.Remove("order");
        foreach (var (node, o) in json["objects"]!.AsArray().Zip(stage.Objects))
        {
            var item = node!.AsObject();
            var normal = Json(new Stage3D { Objects = { new StageObject { Kind = o.Kind } } })["objects"]![0]!.AsObject();
            foreach (var (key, value) in normal)
                if (key is not ("id" or "kind" or "text" or "shape") && JsonNode.DeepEquals(item[key], value)) item.Remove(key);
            if (item.Remove("moments"))
                item["parts"] = new JsonArray(McpTools.Parts.Where(p => (o.Moments & Enum.Parse<SongMoments>(p)) != 0).Select(p => (JsonNode)p).ToArray());
            if (o.Kind != StageKind.Text) item.Remove("text");
            if (o.Kind != StageKind.Shape) { item.Remove("shape"); item.Remove("cover"); }
        }
        return json;
    }
}
