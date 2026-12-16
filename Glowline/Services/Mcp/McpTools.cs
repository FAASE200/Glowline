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
    public const string Guide = "glowline_guide", GetDesign = "get_design", NewDesign = "new_design", SetScene = "set_scene",
        AddObjects = "add_objects", UpdateObjects = "update_objects", RemoveObjects = "remove_objects", SetBackground = "set_background",
        AddModel = "add_model", Preview = "preview", Undo = "undo", SaveDesign = "save_design", ListDesigns = "list_designs", UseDesign = "use_design";

    public const int MaxPreviews = 4;
    public const double MaxPreviewSeconds = 60;
    public const int MaxModelText = 400_000;

    public const string Instructions =
        "Glowline shows the lyrics of the song that is playing over a visualizer. These tools create and edit its 3D visualizer live, in Glowline Director, the app where its designs are made. " +
        "Call glowline_guide first. Work in steps: build the scene, look at it with preview, and correct what you see before saying it is done. " +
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

    static JsonObject Color(string description) => new() { ["type"] = "string", ["pattern"] = "^#[0-9A-Fa-f]{6}$", ["description"] = description };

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
            ["x"] = Number(LoopLimits.Offset, "Added to its place."),
            ["y"] = Number(LoopLimits.Offset, "Added to its place."),
            ["z"] = Number(LoopLimits.Offset, "Added to its place."),
            ["rotationX"] = Number(LoopLimits.Turn, "Degrees added."),
            ["rotationY"] = Number(LoopLimits.Turn, "Degrees added. From 0 to 360 is one whole turn."),
            ["rotationZ"] = Number(LoopLimits.Turn, "Degrees added."),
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

    static JsonObject ObjectFields(bool update)
    {
        var p = new JsonObject
        {
            ["id"] = Text(update ? "The id of the object to change." : "Optional id of your own (letters and digits), to change it later.", 24),
            ["kind"] = Choice<StageKind>("Text: solid letters. Shape: a solid shape. Lyrics: the synced lyrics of the song as solid letters (one per scene). Picture: a picture as a panel. Model: a 3D model, with the name that add_model gave or one that get_design shows."),
            ["name"] = Text("The name the user sees in the editor.", SceneLimits.MaxNameLength),
            ["visible"] = Flag("Shown at all."),
            ["parts"] = List(Part(), 4, "The parts of the song where it is shown. Default: all."),
            ["text"] = Text("Text only. {title}, {artist} and {album} become the ones of the song that is playing.", StageLimits.MaxTextLength),
            ["font"] = Text("Text and Lyrics: a font installed on Windows. Empty uses the font of the lyrics."),
            ["weight"] = Choice(new[] { "Light", "Normal", "Medium", "SemiBold", "Bold", "Black" }, "Text and Lyrics."),
            ["case"] = Choice<VisualizerTextCase>("Text and Lyrics: letter case."),
            ["shape"] = Choice<StageShape>("Shape only."),
            ["cover"] = Flag("Shape only: it wears the cover of the song that is playing. Best on Card, Disc and Cube."),
            ["asset"] = Text("Model, Picture and Shape: the name of a file that is already in Glowline, from add_model or get_design. A Picture without one wears the cover of the song.", 96),
            ["pictureStyle"] = Choice<StagePictureStyle>("Picture only. Panel: a board with rounded corners. Cutout: the solid follows the outline of a see-through picture. Clear: only the picture, without thickness."),
            ["corner"] = Number(StageLimits.Corner, "Picture only: how round the corners are."),
            ["ownLook"] = Flag("Model only: keep the materials of the file (true) or use finish and color (false). Default true."),
            ["stretchX"] = Number(StageLimits.Stretch, "Width, multiplied."),
            ["stretchY"] = Number(StageLimits.Stretch, "Height, multiplied."),
            ["stretchZ"] = Number(StageLimits.Stretch, "Depth, multiplied."),
            ["finish"] = Choice<StageFinish>("The material. Neon shines with its own color; Glass is see-through; Metal and Chrome mirror the light."),
            ["color"] = Color("Main color, #RRGGBB."),
            ["roughness"] = Number(StageLimits.Roughness, "0 polished, 1 rough."),
            ["glow"] = Number(StageLimits.Glow, "Light of its own, spread by the bloom of the scene. 1 to 3 for neon."),
            ["opacity"] = Number(StageLimits.Opacity, "0 to 1."),
            ["depth"] = Number(StageLimits.Depth, "Thickness of letters and flat shapes."),
            ["bevel"] = Number(StageLimits.Bevel, "How rounded the edges are."),
            ["x"] = Number(StageLimits.Position, "Right is positive."),
            ["y"] = Number(StageLimits.Position, "Up is positive."),
            ["z"] = Number(StageLimits.Position, "Towards the viewer is positive."),
            ["scale"] = Number(StageLimits.Scale, "Size. See the guide."),
            ["rotationX"] = Number(StageLimits.Angle, "Degrees."),
            ["rotationY"] = Number(StageLimits.Angle, "Degrees."),
            ["rotationZ"] = Number(StageLimits.Angle, "Degrees."),
            ["spinX"] = Number(StageLimits.Spin, "Endless turn, degrees per second. For anything else use loop."),
            ["spinY"] = Number(StageLimits.Spin, "Endless turn, degrees per second."),
            ["spinZ"] = Number(StageLimits.Spin, "Endless turn, degrees per second."),
            ["sway"] = Number(StageLimits.Sway, "Soft swing from side to side."),
            ["bob"] = Number(StageLimits.Sway, "Soft up and down."),
            ["enter"] = Choice<StageEnter>("How it comes in when a part of the song where it is shown starts. Only seen when 'parts' leaves some out."),
            ["loop"] = Loop("Its animation: it repeats on a clock of its own, whatever the song does. Not for Lyrics. This replaces the whole loop."),
            ["reactions"] = List(Reaction(), SceneLimits.MaxReactionsPerLayer, "How it moves with the sound. This replaces the whole list."),
            ["lines"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = StageLimits.MaxLines, ["default"] = StageLimits.DefaultLines, ["description"] = "Lyrics only: lines shown at once." },
            ["lineWidth"] = Number(StageLimits.LineWidth, "Lyrics only: longer lines wrap at this width."),
            ["lineGap"] = Number(StageLimits.LineGap, "Lyrics only: space between lines."),
            ["lineAlign"] = Choice(new[] { "Left", "Center", "Right" }, "Lyrics only."),
            ["lineMotion"] = Choice<StageLineMotion>("Lyrics only: how a line gives way to the next."),
            ["otherLines"] = Number(StageLimits.OtherLines, "Lyrics only: how visible the lines that are not being sung are."),
            ["sungColor"] = Color("Lyrics only: the color of the words already sung."),
            ["sungGlow"] = Number(StageLimits.SungGlow, "Lyrics only: glow of the sung words."),
            ["sungLift"] = Number(StageLimits.SungLift, "Lyrics only: how much a word jumps as it is sung."),
            ["hideFlat"] = Flag("Lyrics only: hide the flat lyrics while these are shown. Default true."),
        };
        return Shape(p, update ? "id" : "kind");
    }

    static JsonObject SceneFields() => Shape(new JsonObject
    {
        ["visible"] = Flag("Shows or hides the whole 3D scene."),
        ["fov"] = Number(StageLimits.Fov, "Camera field of view in degrees."),
        ["distance"] = Number(StageLimits.Distance, "From the camera to the point it looks at."),
        ["yaw"] = Number(StageLimits.Yaw, "Camera angle around the scene, degrees."),
        ["pitch"] = Number(StageLimits.Pitch, "Camera height angle, degrees."),
        ["targetX"] = Number(StageLimits.Position, "The point the camera looks at and goes around."),
        ["targetY"] = Number(StageLimits.Position, "The same, up."),
        ["targetZ"] = Number(StageLimits.Position, "The same, towards the viewer."),
        ["move"] = Choice<StageCameraMove>("Camera movement. Still unless the user asks for motion."),
        ["moveSpeed"] = Number(StageLimits.MoveSpeed, "Speed of that movement."),
        ["moveAmount"] = Number(StageLimits.MoveAmount, "Size of that movement."),
        ["beatPush"] = Number(StageLimits.Sway, "The beat pushes the camera in a little."),
        ["light"] = Choice<StageLight>("The light of the scene, which also sets what metals mirror."),
        ["lightColor"] = Text("#RRGGBB, or empty for the color of the chosen light."),
        ["lightPower"] = Number(StageLimits.LightPower, "Strength of the light."),
        ["lightAngle"] = Number(StageLimits.LightAngle, "Where the main light comes from, degrees."),
        ["bloom"] = Number(StageLimits.Bloom, "How much glowing things spread."),
        ["cameraLoop"] = Loop("An animation of the camera that repeats: x, y and z move what it looks at, rotationY goes around the scene, rotationX up and down, and scale above 1 comes closer. This replaces the whole loop."),
    });

    static JsonObject Nothing() => Shape(new JsonObject());

    public static readonly IReadOnlyList<McpToolInfo> All = new McpToolInfo[]
    {
        new(Guide, "Read the guide", "How the 3D scene works: coordinates, parts of the song, looks and advice. Read it once before creating anything.", Nothing(), ReadOnly: true),
        new(GetDesign, "Read the current design", "The visualizer as it is now: background, 3D scene, objects with their ids, and where the flat elements are. Fields at their default value are left out.", Nothing(), ReadOnly: true),
        new(NewDesign, "Start a new design", "Replaces the current visualizer with an empty one. The user's present design is kept in their library first.",
            Shape(new JsonObject { ["backgroundColor"] = Color("Background color. Default #101018."), ["credits"] = Flag("Show the title and the artist as small flat text. Default true.") })),
        new(SetScene, "Set camera and light", "Changes the camera and the light. Only the fields you send change.", SceneFields()),
        new(AddObjects, "Add 3D objects", $"Adds objects to the 3D scene (at most {StageLimits.MaxObjects} in all). Returns their ids.",
            Shape(new JsonObject { ["objects"] = List(ObjectFields(update: false), StageLimits.MaxObjects, "The objects to add.", min: 1) }, "objects")),
        new(AddModel, "Add a 3D model", $"Makes a 3D model of your own, written as the text of an OBJ file (v, vn, vt, f; a color after the three numbers of a v is kept). Returns its name, to use it as the asset of objects of kind Model. It is centered, and its longest side becomes 2 units. At most {StageLimits.MaxModels} different models in a scene.",
            Shape(new JsonObject { ["obj"] = Text("The text of the OBJ file.", MaxModelText) }, "obj")),
        new(UpdateObjects, "Change 3D objects", "Changes objects that exist. Only the fields you send change.",
            Shape(new JsonObject { ["objects"] = List(ObjectFields(update: true), StageLimits.MaxObjects, "The changes, each with the id of its object.", min: 1) }, "objects")),
        new(RemoveObjects, "Remove 3D objects", "Removes objects from the 3D scene.",
            Shape(new JsonObject { ["ids"] = List(Text("An id.", 24), StageLimits.MaxObjects, "The ids to remove.", min: 1) }, "ids"), Destructive: true),
        new(SetBackground, "Set the background", "What is behind the scene: a color, or the cover of the song. Only the fields you send change.",
            Shape(new JsonObject
            {
                ["kind"] = Choice(new[] { "Color", "Cover" }, "Cover uses the cover of the song that is playing."),
                ["color"] = Color("For Color."),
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
        # Glowline 3D visualizer

        Glowline shows synced lyrics over a visualizer. A design must work with every song: never write the words, title or length of one song into it. Use {title}, {artist} and {album} in texts, and "cover": true on a shape.

        ## Space
        - The middle of the scene is 0,0,0. x goes right, y goes up, z comes towards the viewer.
        - With the default camera (distance {{StageLimits.Distance.Default}}, fov {{StageLimits.Fov.Default}}) the screen shows about 8 units across and 4.5 from top to bottom at z = 0. Keep what matters inside x ±3.5, y ±1.9. Further back (negative z) more fits.
        - At scale 1 a shape is about 1 to 1.5 units wide. A capital letter is about 0.7 tall and 0.6 wide, so a text of 8 letters fills more than half of the screen.
        - A song title can be long. Give {title} a scale of about 0.6 to 0.9 and plenty of room.

        ## Parts of the song
        Glowline finds these parts in any song from its synced lyrics:
        - Intro: before the first line. Verses: while there is singing (most of the song). Breaks: long instrumental pauses. Outro: after the last line.
        - A song without synced lyrics counts as one long Verses part, and many songs have no Breaks, so the design must look complete in Verses.
        - "parts" says where an object is shown and "enter" how it comes in. An entrance in Breaks needs Verses left out of "parts".

        ## Animation
        - Animations are loops: an object has a "loop" with keys, and repeats it on its own clock. It is not tied to the song. The user sees the keys in the timeline of the app and can change them.
        - Every key is an offset from the place of the object, so a key with only "at" is the object where it stands.
        - Float: seconds 4, keys [{"at":0,"y":-0.15},{"at":0.5,"y":0.15}]. Endless turn: seconds 8, keys [{"at":0,"ease":"Linear"},{"at":1,"ease":"Linear","rotationY":360}]. Around a circle: four keys at 0, 0.25, 0.5 and 0.75 with ease Flow.
        - For a loop without a jump, the key at 1 must look like the one at 0, or leave out the key at 1.
        - Keep it calm around the lyrics, so they can be read. Give equal objects different "seconds" or "shift". Do not animate everything.
        - Reactions follow the sound: Bass to Scale with 0.15 and Beat to Glow with 0.8 are good first choices.

        ## Lyrics
        - The flat lyrics are always on the screen, in the box that get_design gives (fractions of the screen, from the top left). Keep solid objects out of that box, or use the Lyrics object, which takes their place.
        - The Lyrics object needs the middle of the screen: put it at z 0 with a scale of 0.8 to 1, and the rest behind it (z -2 or less) or around it.

        ## Pictures and models
        - A Picture without an asset is a panel with the cover of the song. Its longest side is 2 units at scale 1.
        - add_model makes solids that no shape can: write clean OBJ with the front towards +z and y up, a few hundred to a few thousand faces, and normals where it should look smooth.
        - In the preview the pictures of the user are replaced by a made-up one.

        ## Looks that work
        - Few objects, one clear main one, and 2 or 3 colors. Contrast between the background and the letters.
        - Neon: finish Neon with glow 1.5 to 3, bloom 1 to 1.4, dark background.
        - Metal: finish Metal or Chrome, roughness 0.1 to 0.3, light Studio or Sunset, a color like #FFD27A.
        - Depth: small shapes at z -3 to -6, spread around, with a slow float or turn.
        - A scene of 5 to 12 objects runs well on every computer. The limit is {{StageLimits.MaxObjects}}.

        ## How to work
        1. get_design, to see what is there.
        2. new_design when the user wants something new.
        3. set_background, set_scene, add_objects.
        4. preview in Verses with several "seconds" of the loops, and in every part that shows something else.
        5. Correct overlaps, things cut off and texts that cannot be read.
        6. save_design with a short name.

        Objects the user has locked cannot be changed. The preview uses a made-up song and cover, and does not show the reactions to the sound.
        """);
}
