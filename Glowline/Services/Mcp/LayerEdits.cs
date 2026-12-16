using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Glowline.Models;

namespace Glowline.Services.Mcp;

/// <summary>
/// Changes to the elements of a design written as JSON. Everything goes through the parser of the .glow files, so a wrong
/// value is refused with its reason and what comes out is always something the app could have loaded.
/// </summary>
public static class LayerEdits
{
    static readonly HashSet<string> ElementKeys =
        McpTools.All.First(t => t.Name == McpTools.AddElements).Schema["properties"]!["elements"]!["items"]!["properties"]!.AsObject().Select(p => p.Key).ToHashSet();
    static readonly HashSet<string> LoopKeys = new() { "seconds", "mode", "shift", "keys" };
    static readonly HashSet<string> KeyKeys = new() { "at", "ease", "x", "y", "rotationX", "rotationY", "rotationZ", "scale", "opacity", "glow" };

    // Settings that only some kinds use: anywhere else they would be dropped in silence.
    static readonly (SceneLayerKind[] Kinds, string[] Keys)[] Owners =
    {
        (new[] { SceneLayerKind.Text }, new[] { "text", "font", "weight", "fontSize", "color", "align", "case", "italic", "color2", "outline", "outlineColor", "spacing", "lineHeight", "curve" }),
        (new[] { SceneLayerKind.Shape }, new[] { "radial", "pattern", "patternSize" }),
        (new[] { SceneLayerKind.Shape, SceneLayerKind.Text }, new[] { "gradientAngle", "fillOpacity" }),
        (new[] { SceneLayerKind.Shape, SceneLayerKind.Cover, SceneLayerKind.Image }, new[] { "shape" }),
        (new[] { SceneLayerKind.Shape, SceneLayerKind.Spectrum, SceneLayerKind.Progress, SceneLayerKind.Particles, SceneLayerKind.Cover, SceneLayerKind.Image }, new[] { "fill", "fill2" }),
        (new[] { SceneLayerKind.Image }, new[] { "asset" }),
        (new[] { SceneLayerKind.Image, SceneLayerKind.Cover }, new[] { "fit", "filter", "flipX" }),
        (new[] { SceneLayerKind.Image, SceneLayerKind.Cover, SceneLayerKind.Shape }, new[] { "cornerRadius" }),
        (new[] { SceneLayerKind.Spectrum }, new[] { "spectrum", "sensitivity", "smoothing" }),
        (new[] { SceneLayerKind.Spectrum, SceneLayerKind.Progress }, new[] { "bands", "barRatio", "roundness" }),
        (new[] { SceneLayerKind.Progress }, new[] { "progress" }),
        (new[] { SceneLayerKind.Particles }, new[] { "particles", "count", "size", "speed" }),
    };

    static JsonObject Json(IEnumerable<SceneLayer> layers) =>
        JsonNode.Parse(GlowPackageService.LayersJson(new DesignVisualizer { Layers = layers.ToList() }))!.AsObject();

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
            else if (key == "loop")
            {
                var loop = value as JsonObject ?? throw new InvalidDataException("'loop' must be a JSON object.");
                Check(loop, LoopKeys, "'loop'");
                var keys = loop["keys"] as JsonArray ?? throw new InvalidDataException("'loop' needs its 'keys'. An empty list removes it.");
                foreach (var one in keys) Check(one as JsonObject ?? throw new InvalidDataException("Every key must be a JSON object."), KeyKeys, "A key");
                if (keys.Count == 0) into.Remove(key);
                else into[key] = loop.DeepClone();
            }
            else if (key == "asset")
            {
                var name = TextOf(value, "asset");
                if (!DesignService.IsLayerAsset(name) || VisualizerMediaStore.Resolve(name) is null)
                    throw new InvalidDataException($"Glowline has no picture called '{Short(name)}'. Use a name that get_design shows.");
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

    /// <param name="order">Where the first new one goes in the stack; the rest follow in front.</param>
    public static (List<SceneLayer> Layers, IReadOnlyList<string> Ids) Add(IReadOnlyList<SceneLayer> now, JsonObject arguments, double order)
    {
        var list = ListOf(arguments, "elements");
        if (now.Count + list.Count > SceneLimits.MaxLayers)
            throw new InvalidDataException($"A design may have at most {SceneLimits.MaxLayers} elements and this one has {now.Count}.");
        var json = Json(now);
        var used = now.Select(l => l.Id).ToHashSet();
        var ids = new List<string>();
        foreach (var node in list)
        {
            var fields = node as JsonObject ?? throw new InvalidDataException("Every element must be a JSON object.");
            Check(fields, ElementKeys, "An element");
            if (!fields.ContainsKey("kind")) throw new InvalidDataException("An element needs its 'kind': " + string.Join(", ", Enum.GetNames<SceneLayerKind>()) + ".");
            var id = fields.ContainsKey("id") ? TextOf(fields["id"], "id") : SceneLayer.NewId();
            if (id.Length > 24 || !id.All(char.IsAsciiLetterOrDigit)) throw new InvalidDataException("An id may only have up to 24 letters and digits.");
            if (!used.Add(id)) throw new InvalidDataException($"There is already an element with the id '{id}'.");
            var kind = CheckKind(fields, TextOf(fields["kind"], "kind"));
            if (kind == SceneLayerKind.Image && !fields.ContainsKey("asset"))
                throw new InvalidDataException("An Image needs its 'asset', the name of a picture that get_design shows. Use Cover for the cover of the song.");
            if (kind == SceneLayerKind.Text && !fields.ContainsKey("text")) throw new InvalidDataException("A Text needs its 'text'.");
            var item = new JsonObject { ["order"] = Math.Min(1000, order++) };
            Merge(item, fields);
            item["id"] = id;
            json["layers"]!.AsArray().Add((JsonNode)item);
            ids.Add(id);
        }
        return (GlowPackageService.ReadLayers(json), ids);
    }

    public static List<SceneLayer> Update(IReadOnlyList<SceneLayer> now, JsonObject arguments)
    {
        var json = Json(now);
        foreach (var node in ListOf(arguments, "elements"))
        {
            var fields = node as JsonObject ?? throw new InvalidDataException("Every element must be a JSON object.");
            Check(fields, ElementKeys, "An element");
            var layer = Find(now, TextOf(fields["id"], "id"));
            CheckKind(fields, fields["kind"] is { } kind ? TextOf(kind, "kind") : layer.Kind.ToString());
            Merge(json["layers"]!.AsArray().First(i => (string?)i!["id"] == layer.Id)!.AsObject(), fields);
        }
        return GlowPackageService.ReadLayers(json);
    }

    public static List<SceneLayer> Remove(IReadOnlyList<SceneLayer> now, JsonObject arguments)
    {
        var gone = ListOf(arguments, "ids").Select(i => Find(now, TextOf(i, "ids")).Id).ToHashSet();
        return now.Where(l => !gone.Contains(l.Id)).Select(l => l.Clone()).ToList();
    }

    static SceneLayerKind CheckKind(JsonObject fields, string name)
    {
        if (!Enum.GetNames<SceneLayerKind>().Contains(name)) throw new InvalidDataException("The kinds are: " + string.Join(", ", Enum.GetNames<SceneLayerKind>()) + ".");
        var kind = Enum.Parse<SceneLayerKind>(name);
        foreach (var (kinds, keys) in Owners)
            if (!kinds.Contains(kind) && keys.FirstOrDefault(fields.ContainsKey) is { } key)
                throw new InvalidDataException($"'{key}' is only for elements of kind {string.Join(" or ", kinds)}.");
        return kind;
    }

    static SceneLayer Find(IReadOnlyList<SceneLayer> layers, string id)
    {
        var layer = layers.FirstOrDefault(l => l.Id == id)
            ?? throw new InvalidDataException($"There is no element with the id '{Short(id)}'. The ids are: {string.Join(", ", layers.Select(l => l.Id))}.");
        if (layer.Locked) throw new InvalidDataException($"The user has locked the element '{id}', so it cannot be changed.");
        return layer;
    }

    /// <summary>The elements as the tools write them: names of the parts, and only what is not at its default.</summary>
    public static JsonArray Describe(IReadOnlyList<SceneLayer> layers)
    {
        // What an element has when nothing is said about it.
        var plain = Json(GlowPackageService.ReadLayers(new JsonObject { ["layers"] = new JsonArray(new JsonObject()) }))["layers"]![0]!.AsObject();
        var list = Json(layers)["layers"]!.AsArray();
        foreach (var (node, layer) in list.Zip(layers))
        {
            var item = node!.AsObject();
            foreach (var (key, value) in plain)
                if (key is not ("id" or "kind" or "x" or "y" or "width" or "height" or "order") && JsonNode.DeepEquals(item[key], value)) item.Remove(key);
            foreach (var (kinds, keys) in Owners)
                if (!kinds.Contains(layer.Kind)) foreach (var key in keys) item.Remove(key);
            if (item.Remove("moments"))
                item["parts"] = new JsonArray(McpTools.Parts.Where(p => (layer.Moments & Enum.Parse<SongMoments>(p)) != 0).Select(p => (JsonNode)p).ToArray());
        }
        return (JsonArray)list.DeepClone();
    }
}
