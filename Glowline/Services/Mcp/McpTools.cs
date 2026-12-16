using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Glowline.Models;

namespace Glowline.Services.Mcp;

/// <summary>One tool an AI app can call. The texts are for the AI, so they are in English and not translated.</summary>
public sealed record McpToolInfo(string Name, string Title, string Description, JsonObject Schema, bool ReadOnly = false, bool Destructive = false);

/// <summary>
/// The tools of Glowline's MCP server. The limits come from the same table that checks a shared .glow,
/// so what the AI is told and what the app accepts can never differ.
/// </summary>
public static class McpTools
{
    public const string Guide = "glowline_guide", GetDesign = "get_design", NewDesign = "new_design", SetLyrics = "set_lyrics",
        AddElements = "add_elements", UpdateElements = "update_elements", RemoveElements = "remove_elements", SetBackground = "set_background",
        Preview = "preview", Undo = "undo", SaveDesign = "save_design", ListDesigns = "list_designs", UseDesign = "use_design";

    public const int MaxPreviews = 4;
    public const double MaxPreviewSeconds = 60;

    public const string Instructions =
        "Glowline shows the lyrics of the song that is playing over a visualizer. These tools create and edit the visualizer live, in Glowline Director, the app where its designs are made. " +
        "Call glowline_guide first. Work in steps: build the design, look at it with preview, and correct what you see before saying it is done. " +
        "The user's designs are theirs: call new_design to start something new, and edit the current one only when asked to.";

    static JsonObject Text(string description, int max = 0)
    {
        var o = new JsonObject { ["type"] = "string", ["description"] = description };
        if (max > 0) o["maxLength"] = max;
        return o;
    }

    static JsonObject Flag(string description) => new() { ["type"] = "boolean", ["description"] = description };

    static JsonObject Number(StudioRange range, string description) => Number(range.Min, range.Max, range.Default, description);

    static JsonObject Number(double min, double max, double normal, string description) => new()
    { ["type"] = "number", ["minimum"] = min, ["maximum"] = max, ["default"] = normal, ["description"] = description };

    static JsonObject Choice(IEnumerable<string> values, string description) => new()
    { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()), ["description"] = description };

    static JsonObject Choice<T>(string description) where T : struct, Enum => Choice(Enum.GetNames<T>(), description);

    static JsonObject Color(string description) => new() { ["type"] = "string", ["pattern"] = "^#([0-9A-Fa-f]{2})?[0-9A-Fa-f]{6}$", ["description"] = description };

    static JsonObject List(JsonObject item, int max, string description, int min = 0)
    {
        var o = new JsonObject { ["type"] = "array", ["items"] = item, ["maxItems"] = max, ["description"] = description };
        if (min > 0) o["minItems"] = min;
        return o;
    }

    static JsonObject Shape(JsonObject properties, params string[] required)
    {
        var o = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        if (required.Length > 0) o["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray());
        return o;
    }

    public static readonly string[] Parts = { nameof(SongMoments.Intro), nameof(SongMoments.Verses), nameof(SongMoments.Breaks), nameof(SongMoments.Outro) };

    static JsonObject Part() => Choice(Parts, "The part of the song.");

    static JsonObject Loop(string what) => new(Shape(new JsonObject
    {
        ["seconds"] = Number(LoopLimits.Seconds, "How long one round takes."),
        ["mode"] = Choice<LoopMode>("Repeat goes from the last key on to the first one, so it never jumps. PingPong goes there and back."),
        ["shift"] = Number(LoopLimits.Shift, "Where in the loop it starts, as a share. Different values keep equal loops from moving as one."),
        ["keys"] = List(Shape(new JsonObject
        {
            ["at"] = Number(LoopLimits.At, "The moment, as a share of the loop. Every key needs its own."),
            ["ease"] = Choice<LoopEase>("How it goes on to the next key. Smooth stops softly at each key, Flow passes through them, Linear is constant (for endless turns), Hold jumps."),
            ["x"] = Number(LoopLimits.Offset, "Added to its place, as a share of the width of the screen. 0.02 to 0.1 is a natural move."),
            ["y"] = Number(LoopLimits.Offset, "Added to its place, as a share of the height. Down is positive."),
            ["rotationX"] = Number(LoopLimits.Turn, "Flips it over its horizontal axis, degrees."),
            ["rotationY"] = Number(LoopLimits.Turn, "Flips it like a coin, degrees. At 90 it is seen from its edge, so it cannot be seen."),
            ["rotationZ"] = Number(LoopLimits.Turn, "Degrees turned, clockwise. From 0 to 360 is one whole turn."),
            ["scale"] = Number(LoopLimits.Scale, "Multiplies the size."),
            ["opacity"] = Number(LoopLimits.Opacity, "Multiplies how visible it is."),
            ["glow"] = Number(LoopLimits.Glow, "Glow added."),
        }, "at"), LoopLimits.MaxKeys, "The keys. An empty list removes the loop."),
    }, "keys").ToDictionary(p => p.Key, p => p.Value?.DeepClone())) { ["description"] = what };

    static JsonObject Reaction() => Shape(new JsonObject
    {
        ["source"] = Choice<ReactionSource>("What it listens to in the music."),
        ["target"] = Choice<ReactionTarget>("What moves."),
        ["amount"] = Number(-3, 3, 0.25, "How much at full signal. 0.1 to 0.4 is natural for Scale."),
        ["smooth"] = Number(0, 1, 0.4, "0 follows the signal at once, 1 fades slowly."),
        ["threshold"] = Number(0, 0.9, 0, "Signal below this is ignored."),
        ["invert"] = Flag("Strongest in silence."),
    }, "source", "target");

    static JsonObject ElementFields(bool update)
    {
        var p = new JsonObject
        {
            ["id"] = Text(update ? "The id of the element to change." : "Optional id of your own (letters and digits), to change it later.", 24),
            ["kind"] = Choice<SceneLayerKind>("Cover: the cover of the song that is playing. Text: words. Shape: a rectangle, an ellipse or a line. Spectrum: bars that move with the music. Progress: how much of the song has played. Particles: snow, stars, sparks and others. Image: a picture the user already has in Glowline."),
            ["name"] = Text("The name the user sees in the editor.", SceneLimits.MaxNameLength),
            ["visible"] = Flag("Shown at all."),
            ["parts"] = List(Part(), 4, "The parts of the song where it is shown; it fades in and out. Default: all."),
            ["order"] = Number(-1000, 1000, 0, "The stack: higher is in front. get_design gives the order of the lyrics and the credits. A new element goes in front of everything unless you say otherwise."),
            ["x"] = Number(-0.5, 1.5, 0.5, "The middle of the element, as a share of the width of the screen: 0 left, 1 right."),
            ["y"] = Number(-0.5, 1.5, 0.5, "The middle of the element, as a share of the height: 0 top, 1 bottom."),
            ["width"] = Number(0.005, 2, 0.2, "As a share of the width of the screen."),
            ["height"] = Number(0.005, 2, 0.2, "As a share of the height of the screen. For a square, height = width x screenWidthOverHeight."),
            ["rotation"] = Number(-360, 360, 0, "Degrees, clockwise."),
            ["opacity"] = Number(0, 1, 1, "0 to 1."),
            ["cornerRadius"] = Number(0, 0.5, 0, "Cover, Image and rectangles: 0 square, 0.5 round like a disc."),
            ["blur"] = Number(0, SceneLimits.MaxBlur, 0, "A big blur turns a shape into a soft light."),
            ["shadowOpacity"] = Number(0, 1, 0, "The shadow around it. With a bright color it is a neon glow."),
            ["shadowBlur"] = Number(0, 80, 24, "How soft that shadow is."),
            ["shadowColor"] = Color("Color of the shadow."),
            ["shadowX"] = Number(-SceneLimits.MaxShadowOffset, SceneLimits.MaxShadowOffset, 0, "Pixels to the right. With shadowBlur 0 it is a hard, retro shadow."),
            ["shadowY"] = Number(-SceneLimits.MaxShadowOffset, SceneLimits.MaxShadowOffset, 0, "Pixels down."),
            ["coverColors"] = Flag("Its colors are taken from the cover of each song, instead of the ones written here."),
            ["filter"] = Choice<SceneFilter>("Cover and Image. Duotone and Halftone use fill for the dark parts and fill2 for the light ones."),
            ["flipX"] = Flag("Cover and Image: mirrored."),
            ["color2"] = Color("Text: the second color of a gradient."),
            ["outline"] = Number(0, SceneLimits.MaxOutline, 0, "Text: thickness of the outline, pixels."),
            ["outlineColor"] = Color("Text: color of the outline."),
            ["spacing"] = Number(SceneLimits.MinSpacing, SceneLimits.MaxSpacing, 0, "Text: extra pixels between letters."),
            ["lineHeight"] = Number(SceneLimits.MinLineHeight, SceneLimits.MaxLineHeight, 1, "Text: 1 is the natural one."),
            ["curve"] = Number(-SceneLimits.MaxCurve, SceneLimits.MaxCurve, 0, "Text: degrees of a circle that its width goes around. 110 is an arch, -110 a smile, 360 a whole ring as wide as the box (make the box square)."),
            ["radial"] = Flag("Shape: the gradient goes from the middle to the edge. With a fill2 like #00FF4F8B it is a soft light."),
            ["fillOpacity"] = Number(0, 1, 1, "Shape and Text: 0 leaves only the border or the outline."),
            ["pattern"] = Choice<ScenePattern>("Shape: a drawing that repeats, in fill over fill2. Without fill2 the rest is see-through."),
            ["patternSize"] = Number(SceneLimits.MinPatternSize, SceneLimits.MaxPatternSize, 40, "Shape: pixels of each piece of the pattern."),
            ["progress"] = Choice<ProgressStyle>("Progress only. A Ring needs a square box, and barRatio is its thickness (0.1 is thin)."),
            ["particles"] = Choice<ParticleStyle>("Particles only. Usually with x 0.5, y 0.5, width 1, height 1 and a low order."),
            ["count"] = new JsonObject { ["type"] = "integer", ["minimum"] = SceneLimits.MinParticles, ["maximum"] = SceneLimits.MaxParticles, ["default"] = 60, ["description"] = "Particles: how many." },
            ["size"] = Number(SceneLimits.MinParticleSize, SceneLimits.MaxParticleSize, 10, "Particles: pixels."),
            ["speed"] = Number(SceneLimits.MinParticleSpeed, SceneLimits.MaxParticleSpeed, 1, "Particles: 1 is normal."),
            ["borderThickness"] = Number(0, 24, 0, "Pixels. Not for Spectrum."),
            ["borderColor"] = Color("Color of the border."),
            ["asset"] = Text("Image only: the name of a picture, as get_design shows it.", 96),
            ["fit"] = Choice<SceneFit>("Cover and Image: how the picture fills its box."),
            ["text"] = Text("Text only. {title}, {artist} and {album} become the ones of the song that is playing; {line}, {next} and {previous} the lyrics at that moment; {position}, {left} and {duration} its times; {clock} and {date} the ones of the computer. A line break starts a new line.", SceneLimits.MaxTextLength),
            ["font"] = Text("Text: a font installed on Windows. Left out, the font of the lyrics."),
            ["weight"] = Choice(new[] { "Light", "Normal", "Medium", "SemiBold", "Bold", "Black" }, "Text only."),
            ["fontSize"] = Number(SceneLimits.MinFontSize, SceneLimits.MaxFontSize, 48, "Text: pixels on a screen 1080 tall. Long lines wrap inside the width."),
            ["color"] = Color("Text: its color."),
            ["align"] = Choice(new[] { "Left", "Center", "Right" }, "Text only."),
            ["case"] = Choice<VisualizerTextCase>("Text: letter case."),
            ["italic"] = Flag("Text only."),
            ["shape"] = Choice<SceneShape>("Shape, and the cut of a Cover or an Image (not Line)."),
            ["fill"] = Color("The color of every kind but Text. For Progress, what has played. Eight digits (#AARRGGBB) make it see-through."),
            ["fill2"] = Color("The second color: of the gradient, of the particles, or of what is left of the song."),
            ["gradientAngle"] = Number(0, 360, 90, "Shape and Text: direction of the gradient, degrees. 90 goes down."),
            ["spectrum"] = Choice<SpectrumStyle>("Spectrum only."),
            ["bands"] = new JsonObject { ["type"] = "integer", ["minimum"] = SceneLimits.MinBands, ["maximum"] = SceneLimits.MaxBands, ["default"] = 48, ["description"] = "Spectrum and Progress Blocks: how many." },
            ["barRatio"] = Number(0.1, 1, 0.7, "Spectrum: width of a bar as a share of its room."),
            ["roundness"] = Number(0, 1, 0.5, "Spectrum: how round the bars are."),
            ["sensitivity"] = Number(0.2, 4, 1, "Spectrum: how high the bars go."),
            ["smoothing"] = Number(0, 0.95, 0.5, "Spectrum: 0 nervous, 0.95 slow."),
            ["loop"] = Loop("Its animation: it repeats on a clock of its own, whatever the song does. This replaces the whole loop."),
            ["reactions"] = List(Reaction(), SceneLimits.MaxReactionsPerLayer, "How it moves with the sound. This replaces the whole list."),
        };
        return Shape(p, update ? "id" : "kind");
    }

    static JsonObject Nothing() => Shape(new JsonObject());

    public static readonly IReadOnlyList<McpToolInfo> All = new McpToolInfo[]
    {
        new(Guide, "Read the guide", "How a design works: coordinates, parts of the song, looks and advice. Read it once before creating anything.", Nothing(), ReadOnly: true),
        new(GetDesign, "Read the current design", "The visualizer as it is now: background, lyrics, credits, elements with their ids, and the names of the pictures the user has in Glowline. Fields at their default value are left out.", Nothing(), ReadOnly: true),
        new(NewDesign, "Start a new design", "Replaces the current visualizer with an empty one. The user's present design is kept in their library first.",
            Shape(new JsonObject { ["backgroundColor"] = Color("Background color. Default #101018."), ["credits"] = Flag("Show the title and the artist as small text. Default true.") })),
        new(AddElements, "Add elements", $"Adds elements to the design (at most {SceneLimits.MaxLayers} in all). Returns their ids.",
            Shape(new JsonObject { ["elements"] = List(ElementFields(update: false), SceneLimits.MaxLayers, "The elements to add, from back to front.", min: 1) }, "elements")),
        new(UpdateElements, "Change elements", "Changes elements that exist. Only the fields you send change.",
            Shape(new JsonObject { ["elements"] = List(ElementFields(update: true), SceneLimits.MaxLayers, "The changes, each with the id of its element.", min: 1) }, "elements")),
        new(RemoveElements, "Remove elements", "Removes elements from the design.",
            Shape(new JsonObject { ["ids"] = List(Text("An id.", 24), SceneLimits.MaxLayers, "The ids to remove.", min: 1) }, "ids"), Destructive: true),
        new(SetLyrics, "Place the lyrics", "Where the lyrics of the song are and how they look. They are always on the screen. Only the fields you send change.",
            Shape(new JsonObject
            {
                ["x"] = Number(LyricsStudioLimits.X, "The middle of their box, as a share of the width of the screen."),
                ["y"] = Number(LyricsStudioLimits.Y, "The middle of their box, as a share of the height."),
                ["width"] = Number(LyricsStudioLimits.WidthPercent.Min / 100, LyricsStudioLimits.WidthPercent.Max / 100, LyricsStudioLimits.WidthPercent.Default / 100, "Width of the box; longer lines wrap."),
                ["height"] = Number(LyricsStudioLimits.HeightPercent.Min / 100, LyricsStudioLimits.HeightPercent.Max / 100, LyricsStudioLimits.HeightPercent.Default / 100, "Height of the box: how many lines are seen."),
                ["scale"] = Number(LyricsStudioLimits.Scale, "Size of the letters."),
                ["align"] = Choice(new[] { "Left", "Center", "Right" }, "How the lines are aligned."),
                ["font"] = Text("A font installed on Windows. Elements of kind Text without a font use it too."),
                ["color"] = Text("#RRGGBB, or Auto for white or dark, whichever is easier to read over the background."),
                ["order"] = Number(-1000, 1000, 0, "Their place in the stack: higher is in front."),
                ["credits"] = Flag("Show the title and the artist as small text, apart from the elements."),
            })),
        new(SetBackground, "Set the background", "What is behind everything: a color, two colors, or the cover of the song. Only the fields you send change.",
            Shape(new JsonObject
            {
                ["kind"] = Choice(new[] { "Color", "Cover" }, "Cover uses the cover of the song that is playing."),
                ["color"] = Color("For Color."),
                ["color2"] = Text("For Color: a second color makes a gradient. Empty goes back to one."),
                ["gradientAngle"] = Number(LyricsStudioLimits.GradientAngle, "Direction of the gradient, degrees."),
                ["grain"] = Number(LyricsStudioLimits.Grain, "Still film grain."),
                ["dim"] = Number(0, 0.85, 0.3, "How much a picture behind is darkened, so that things stand out."),
                ["blur"] = Number(0, 30, 0, "Blur of the picture behind."),
                ["vignette"] = Number(0, 1, 0, "Darker corners."),
            })),
        new(Preview, "Look at the design", "Draws the design and returns pictures, with a made-up song and cover, so nothing of the user's music is sent. Use several moments to check an animation.",
            Shape(new JsonObject
            {
                ["part"] = Choice(Parts, "The part of the song to look at. Default Verses."),
                ["seconds"] = List(Number(0, MaxPreviewSeconds, 3, "Seconds since that part started."), MaxPreviews, $"Up to {MaxPreviews} moments, one picture each. Default [3].", min: 1),
            }), ReadOnly: true),
        new(Undo, "Undo your last change", "Goes back one change made with these tools.", Nothing()),
        new(SaveDesign, "Save in the library", "Saves the current visualizer in the user's library. Saving again with the same name replaces the one you saved before.",
            Shape(new JsonObject { ["name"] = Text("The name of the design.", VisualizerLibraryService.MaxNameLength) }, "name")),
        new(ListDesigns, "List saved designs", "The designs of the user's library, with their ids.", Nothing(), ReadOnly: true),
        new(UseDesign, "Show a saved design", "Shows a design of the library. The present one is kept in the library first.",
            Shape(new JsonObject { ["id"] = Text("The id from list_designs.") }, "id")),
    };

    public static string GuideText() => FormattableString.Invariant($$"""
        # Glowline visualizer

        Glowline shows synced lyrics over a visualizer. A design must work with every song: never write the words, title or length of one song into it. Use {title}, {artist} and {album} in texts, and an element of kind Cover for the cover.

        ## Space
        - Everything is flat and measured in shares of the screen: x 0 is the left edge and 1 the right one, y 0 is the top and 1 the bottom. x and y are the middle of the element.
        - Screens are wider than tall. For something square or round, height = width x screenWidthOverHeight (get_design gives it, usually 1.78).
        - fontSize is in pixels of a screen 1080 tall. A song title can be long: give {title} a wide box (0.5 or more) and room for two lines, or a smaller size.
        - order is the stack. Elements go in front of the lyrics unless their order is lower than the one of the lyrics.

        ## Parts of the song
        Glowline finds these parts in any song from its synced lyrics:
        - Intro: before the first line. Verses: while there is singing (most of the song). Breaks: long instrumental pauses. Outro: after the last line.
        - A song without synced lyrics counts as one long Verses part, and many songs have no Breaks, so the design must look complete in Verses.
        - "parts" says where an element is shown. It fades in and out by itself.

        ## Animation
        - Animations are loops: an element has a "loop" with keys, and repeats it on its own clock. It is not tied to the song. The user sees the keys in the timeline of the app and can change them.
        - Every key is an offset from the place of the element, so a key with only "at" is the element where it stands.
        - Float: seconds 5, keys [{"at":0,"y":0.02},{"at":0.5,"y":-0.02}]. A record that turns: kind Cover, cornerRadius 0.5, seconds 8, keys [{"at":0,"ease":"Linear"},{"at":1,"ease":"Linear","rotationZ":360}].
        - For a loop without a jump, the key at 1 must look like the one at 0, or leave out the key at 1.
        - Keep it calm around the lyrics, so they can be read. Give equal elements different "seconds" or "shift". Do not animate everything.
        - Reactions follow the sound: Bass to Scale with 0.1 and Beat to Glow with 0.6 are good first choices.

        ## Lyrics
        - The lyrics are always on the screen, in the box that get_design gives. Plan the design around them: keep elements out of that box, or behind it with little contrast. set_lyrics moves and sizes them.

        ## Looks that work
        - Few elements, one clear main one, and 2 or 3 colors. Contrast between the background and the letters.
        - Neon: dark background, bright text with a shadow of the same color, shadowOpacity 1 and shadowBlur 30.
        - Soft light: an Ellipse with radial true, fill #FF4F8B and fill2 #00FF4F8B, low opacity and a slow loop, behind the lyrics. It is lighter than a big blur.
        - Record: a Cover with shape Ellipse and a loop that turns, over a larger dark Ellipse, with a Text of curve 360 around it.
        - Comic: filter Halftone, a Burst behind, thick borders, hard shadows (shadowBlur 0, shadowX and shadowY 10).
        - Paper: a light background with a pattern of Dots, a Cover with a thick white border and a small rotation.
        - coverColors makes a design look new with every song. Use it in lights, spectrums and progress.
        - Glass card: a Rectangle with fill #33FFFFFF, cornerRadius 0.06 and a thin border #59FFFFFF, behind the cover and the title.
        - Cover as the background with blur and dim 0.5, and the sharp cover on one side with the lyrics on the other.
        - 4 to 10 elements are plenty. The limit is {{SceneLimits.MaxLayers}}. Many big blurs make slow computers work.

        ## How to work
        1. get_design, to see what is there and the shape of the screen.
        2. new_design when the user wants something new.
        3. set_background, set_lyrics, add_elements.
        4. preview in Verses with several "seconds" of the loops, and in every part that shows something else.
        5. Correct overlaps, things cut off and texts that cannot be read.
        6. save_design with a short name.

        Elements the user has locked cannot be changed. The preview uses a made-up song, cover and pictures. It does not show the reactions to the sound.
        """);
}
