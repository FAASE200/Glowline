using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering.Stage;
using Glowline.Services;
using Glowline.Services.Mcp;

namespace Glowline;

// What AI apps can do here through the MCP server, and the Director's tab that turns it on and explains how to connect.
public partial class FullscreenWindow
{
    McpBridge? _aiBridge;
    readonly List<DesignVisualizer> _aiUndo = new();
    // How the AI left the design: when it is different now, the user has changed it.
    string _aiLeft = "";
    string _aiKept = "";
    string _aiSavedId = "";
    string _aiSavedName = "";
    DateTime? _aiLastChange;
    TextBlock? _aiStatus;

    /// <summary>Opens or closes the line for AI apps, as the setting says.</summary>
    internal void SyncAiAccess()
    {
        if (_settings.Settings.AiAccess == _aiBridge is not null) return;
        if (_aiBridge is not null)
        {
            _aiBridge.Dispose();
            _aiBridge = null;
            return;
        }
        _aiBridge = new McpBridge((tool, arguments) => Dispatcher.InvokeAsync(() => RunAiToolAsync(tool, arguments)).Task.Unwrap());
    }

    // ------------------------------------------------------------------ tools

    async Task<McpAnswer> RunAiToolAsync(string tool, JsonObject arguments)
    {
        var info = McpTools.All.FirstOrDefault(t => t.Name == tool) ?? throw new InvalidDataException("Glowline has no tool with that name.");
        StageEdits.Check(arguments, info.Schema["properties"]!.AsObject().Select(p => p.Key).ToList(), tool);
        switch (tool)
        {
            case McpTools.Guide:
                return new McpAnswer(McpTools.GuideText());

            case McpTools.GetDesign:
                return new McpAnswer(DescribeDesign().ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

            case McpTools.SetScene:
            {
                var stage = StageEdits.Scene(Stage, arguments);
                return await AiEditAsync(v => v.Stage = stage, "Done.");
            }
            case McpTools.AddObjects:
            {
                var (stage, ids) = StageEdits.Add(Stage, arguments);
                return await AiEditAsync(v => v.Stage = stage, $"Added. Ids: {string.Join(", ", ids)}. Look at it with preview.");
            }
            case McpTools.AddModel:
            {
                var text = StageEdits.TextOf(arguments["obj"], "obj");
                if (text.Length > McpTools.MaxModelText) throw new InvalidDataException($"The model is too long: at most {McpTools.MaxModelText} characters.");
                try
                {
                    var (name, triangles) = await Task.Run(() =>
                    {
                        var model = ModelReader.Read(System.Text.Encoding.UTF8.GetBytes(text), ".obj", new ModelPictures());
                        return (VisualizerMediaStore.StoreModel(model), model.Triangles);
                    });
                    return new McpAnswer($"Made, with {triangles} triangles. Its name is {name}. Use it as the asset of an object of kind Model.");
                }
                catch (ModelException ex)
                {
                    throw new InvalidDataException("This OBJ cannot be used: " + ex.Message, ex);
                }
            }
            case McpTools.UpdateObjects:
            {
                var stage = StageEdits.Update(Stage, arguments);
                return await AiEditAsync(v => v.Stage = stage, "Changed. Look at it with preview.");
            }
            case McpTools.RemoveObjects:
            {
                var stage = StageEdits.Remove(Stage, arguments);
                return await AiEditAsync(v => v.Stage = stage, $"Removed. {stage.Objects.Count} left.");
            }
            case McpTools.SetBackground:
            {
                var edits = new List<Action<DesignVisualizer>>();
                if (arguments["color"] is { } color)
                {
                    var hex = ColorOf(color, "color");
                    edits.Add(v => v.BackgroundColor = hex);
                }
                if (arguments["kind"] is { } kind)
                {
                    var name = StageEdits.TextOf(kind, "kind");
                    var chosen = name is "Color" or "Cover" ? Enum.Parse<VisualizerBackgroundKind>(name) : throw new InvalidDataException("'kind' must be Color or Cover.");
                    edits.Add(v => v.BackgroundKind = chosen);
                }
                if (arguments["dim"] is { } dim) { var n = NumberOf(dim, "dim", 0, 0.85); edits.Add(v => v.BackgroundDim = n); }
                if (arguments["blur"] is { } blur) { var n = NumberOf(blur, "blur", 0, 30); edits.Add(v => v.BackgroundBlur = n); }
                if (arguments["vignette"] is { } corners) { var n = NumberOf(corners, "vignette", 0, 1); edits.Add(v => v.BackgroundVignette = n); }
                if (edits.Count == 0) throw new InvalidDataException("Nothing to change was given.");
                return await AiEditAsync(v => edits.ForEach(e => e(v)), "Done.");
            }
            case McpTools.NewDesign:
            {
                var fresh = new DesignVisualizer { Enabled = true };
                if (arguments["backgroundColor"] is { } color) fresh.BackgroundColor = ColorOf(color, "backgroundColor");
                if (arguments["credits"] is { } credits)
                    fresh.ShowCredits = credits is JsonValue value && value.TryGetValue<bool>(out var on) ? on : throw new InvalidDataException("'credits' must be true or false.");
                return await AiEditAsync(v => v.CopyFrom(fresh), "A new empty design is on the screen.", replaces: true);
            }
            case McpTools.Undo:
            {
                if (_aiUndo.Count == 0) throw new InvalidDataException("There is nothing of yours to undo.");
                if (VisualizerJson(Visualizer) != _aiLeft) throw new InvalidDataException("The user has changed the design since your last change, so it cannot be undone from here.");
                var before = _aiUndo[^1];
                _aiUndo.RemoveAt(_aiUndo.Count - 1);
                ApplyAiDesign(v => v.CopyFrom(before));
                return new McpAnswer("Undone.");
            }
            case McpTools.Preview:
                return await PreviewForAiAsync(arguments);

            case McpTools.ListDesigns:
            {
                var list = new JsonArray();
                foreach (var entry in await _visualizerLibrary.ListAsync())
                    list.Add((JsonNode)new JsonObject { ["id"] = entry.Id, ["name"] = entry.Name, ["onScreen"] = Visualizer.Enabled && entry.Id == _settings.Settings.ActiveDesignId });
                return new McpAnswer(list.Count == 0 ? "The library is empty." : list.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            case McpTools.UseDesign:
            {
                var id = StageEdits.TextOf(arguments["id"], "id");
                var entry = (await _visualizerLibrary.ListAsync()).FirstOrDefault(e => e.Id == id) ?? throw new InvalidDataException("There is no design with that id. Use list_designs.");
                var saved = await _visualizerLibrary.LoadAsync(entry.Id);
                var answer = await AiEditAsync(v => v.CopyFrom(saved), $"'{entry.Name}' is on the screen.", replaces: true);
                SetActiveDesignId(entry.Id);
                return answer;
            }
            case McpTools.SaveDesign:
            {
                var name = VisualizerLibraryService.CleanName(StageEdits.TextOf(arguments["name"], "name"));
                var picture = CaptureVisualizerPreview();
                // Only what was saved from here is replaced; the designs of the user are never written over.
                if (_aiSavedId.Length > 0 && _aiSavedName == name && (await _visualizerLibrary.ListAsync()).Any(e => e.Id == _aiSavedId && e.Name == name))
                    await _visualizerLibrary.ReplaceAsync(_aiSavedId, Visualizer, picture);
                else
                    (_aiSavedId, _aiSavedName) = ((await _visualizerLibrary.SaveAsync(name, Visualizer, picture)).Id, name);
                SetActiveDesignId(_aiSavedId);
                await RefreshVisualizerLibraryAsync();
                return new McpAnswer($"Saved in the library as '{name}'.");
            }
        }
        throw new InvalidDataException("Glowline has no tool with that name.");
    }

    static string ColorOf(JsonNode node, string key)
    {
        var hex = StageEdits.TextOf(node, key);
        return VisualizerMediaStore.IsHexColor(hex) ? hex : throw new InvalidDataException($"'{key}' must be a color like #1A2B3C.");
    }

    static double NumberOf(JsonNode? node, string key, double min, double max) =>
        node is JsonValue v && v.TryGetValue<double>(out var n) && n >= min && n <= max ? n
            : throw new InvalidDataException(FormattableString.Invariant($"'{key}' must be a number from {min} to {max}."));

    /// <summary>Changes the design on the screen, keeping what was there so nobody loses a design to an AI.</summary>
    async Task<McpAnswer> AiEditAsync(Action<DesignVisualizer> edit, string done, bool replaces = false)
    {
        var kept = await KeepDesignAsync(replaces);
        _aiUndo.Add(CloneVisualizer(Visualizer));
        if (_aiUndo.Count > 30) _aiUndo.RemoveAt(0);
        if (replaces)
        {
            _openDesign = new DesignFile();
            SetActiveDesignId("");
        }
        ApplyAiDesign(edit);
        return new McpAnswer(kept.Length == 0 ? done : $"{done} The design that was there is in the library as '{kept}'.");
    }

    void ApplyAiDesign(Action<DesignVisualizer> edit)
    {
        var v = Visualizer;
        // Every change of the AI is a step of its own in the Director's undo.
        _visualizerLastChange = default;
        edit(v);
        v.Enabled = true;
        ReapplyWholeVisualizer();
        _visualizerLastChange = default;
        _aiLeft = VisualizerJson(v);
        _aiLastChange = DateTime.Now;
        ShowAiStatus();
    }

    /// <summary>Saves the present design in the library if it is nowhere else. Returns its name there, or nothing.</summary>
    async Task<string> KeepDesignAsync(bool replaces)
    {
        static string Same(DesignVisualizer v)
        {
            var copy = CloneVisualizer(v);
            copy.Enabled = true;
            return VisualizerJson(copy);
        }
        // Small changes on top of its own work are covered by undo; what is kept is the work of the user.
        if (!replaces && VisualizerJson(Visualizer) == _aiLeft) return "";
        var now = Same(Visualizer);
        if (now == _aiKept || now == Same(new DesignVisualizer())) return "";
        if (_settings.Settings.ActiveDesignId is { Length: > 0 } id)
        {
            try
            {
                if (Same(await _visualizerLibrary.LoadAsync(id)) == now) return "";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Write("mcp: library design: " + ex.Message);
            }
        }
        var name = VisualizerLibraryService.CleanName(string.Format(Loc.T("AiKeptName"), DateTime.Now.ToString("g", CultureInfo.CurrentCulture)));
        await _visualizerLibrary.SaveAsync(name, Visualizer, _visualizerActive ? CaptureVisualizerPreview() : null);
        _aiKept = now;
        await RefreshVisualizerLibraryAsync();
        return name;
    }

    JsonObject DescribeDesign()
    {
        var v = Visualizer;
        static JsonObject Box(double x, double y, double w, double h) => new()
        { ["left"] = Math.Round(x - w / 2, 3), ["top"] = Math.Round(y - h / 2, 3), ["width"] = Math.Round(w, 3), ["height"] = Math.Round(h, 3) };
        var flat = new JsonArray();
        foreach (var layer in v.Layers.Where(l => l.Visible))
        {
            var item = Box(layer.X, layer.Y, layer.Width, layer.Height);
            item["kind"] = layer.Kind.ToString();
            flat.Add((JsonNode)item);
        }
        var background = new JsonObject { ["kind"] = v.BackgroundKind.ToString(), ["color"] = v.BackgroundColor, ["dim"] = v.BackgroundDim, ["blur"] = v.BackgroundBlur, ["vignette"] = v.BackgroundVignette };
        if (v.BackgroundKind is not (VisualizerBackgroundKind.Color or VisualizerBackgroundKind.Cover)) background["note"] = "A file of the user. Changing the kind hides it.";
        var screen = VisualizerLayer.ActualHeight > 1 ? VisualizerLayer.ActualWidth / VisualizerLayer.ActualHeight : 16 / 9.0;
        return new JsonObject
        {
            ["onScreen"] = v.Enabled,
            ["screenWidthOverHeight"] = Math.Round(screen, 2),
            ["background"] = background,
            ["flatLyricsBox"] = Box(v.LyricsX, v.LyricsY, v.LyricsWidthPercent / 100, v.LyricsHeightPercent / 100),
            ["flatLyricsHiddenBy3DLyrics"] = v.Stage.Lyrics is { HideFlat: true, Visible: true },
            ["credits"] = v.ShowCredits ? new JsonObject { ["left"] = v.CreditsX, ["top"] = v.CreditsY } : false,
            ["flatElements"] = flat,
            ["scene"] = StageEdits.Describe(v.Stage),
        };
    }

    // ------------------------------------------------------------------ pictures for the AI

    // A song nobody owns, with every part.
    static readonly IReadOnlyList<SongSection> AiSong = new SongSection[]
    {
        new(SongMoments.Intro, 0, 60), new(SongMoments.Verses, 60, 120), new(SongMoments.Breaks, 120, 180), new(SongMoments.Verses, 180, 240), new(SongMoments.Outro, 240, 300),
    };

    async Task<McpAnswer> PreviewForAiAsync(JsonObject arguments)
    {
        var part = arguments["part"] is { } given ? StageEdits.PartOf(given) : SongMoments.Verses;
        var seconds = new List<double> { 3 };
        if (arguments["seconds"] is { } wanted)
        {
            var list = wanted as JsonArray ?? new JsonArray(wanted.DeepClone());
            if (list.Count is 0 or > McpTools.MaxPreviews) throw new InvalidDataException($"'seconds' can have from 1 to {McpTools.MaxPreviews} moments.");
            seconds = list.Select(n => NumberOf(n, "seconds", 0, McpTools.MaxPreviewSeconds)).ToList();
        }
        const int width = 960;
        var aspect = VisualizerLayer.ActualHeight > 1 ? VisualizerLayer.ActualWidth / VisualizerLayer.ActualHeight : 16 / 9.0;
        var height = (int)Math.Clamp(Math.Round(width / aspect / 2) * 2, 300, 1200);

        var design = CloneVisualizer(Visualizer);
        var stage = design.Stage;
        // The pictures of the user stay here: a made-up one takes their place.
        foreach (var o in stage.Objects.Where(o => o.Kind != StageKind.Model && o.Asset.Length > 0)) (o.Asset, o.Cover) = ("", true);
        var font = StageFont();
        // As long as a usual title, so that what is placed around it has the room it needs.
        const string title = "A Song for Later", artist = "The Example Band";
        var start = AiSong.First(s => s.Kind == part).Start;
        var software = StageQualityService.NoCard;
        string Words(StageObject o) => CaseText(o.Text.Replace("\\n", " ").Replace("{title}", title, StringComparison.OrdinalIgnoreCase)
            .Replace("{artist}", artist, StringComparison.OrdinalIgnoreCase).Replace("{album}", title, StringComparison.OrdinalIgnoreCase), o.Case);

        var solid = new List<byte[]>();
        if (stage is { HasObjects: true, Visible: true })
            solid = await Task.Run(() =>
            {
                var result = new List<byte[]>();
                using var files = StageAssets.Pin(stage);
                StageAssets.LoadAsync(stage).Wait();
                using var renderer = new StageRenderer(software);
                renderer.Resize(width, height, new StageSettings { Resolution = 1, Antialiasing = 4, Shadows = 1024, Glow = true }, shared: false);
                renderer.SetCover(SampleCover(), 64, 64);
                foreach (var second in seconds)
                {
                    var place = start + Math.Min(second, 59.9);
                    var items = new List<StageItem>();
                    foreach (var o in stage.Objects.Where(o => o.Visible))
                    {
                        var presence = SongSections.Presence(o.Moments, AiSong, place);
                        if (presence <= 0.002) continue;
                        var world = StageMath.World(o, LayerPose.Neutral, place, presence);
                        if (o.Kind == StageKind.Lyrics)
                        {
                            items.AddRange(LyricStage.Sample(o, Enumerable.Repeat("La la la la la la la la", 5).Select(t => new LrcLine { Text = t }).Take(Math.Max(3, o.Lines)).ToList(), Math.Max(3, o.Lines) / 2, world));
                            continue;
                        }
                        var text = o.Kind == StageKind.Text ? Words(o) : "";
                        var loop = o.Loop?.At(second) ?? LoopPose.Rest;
                        if (StageItemFor(o, text, font, StageAnimation.Apply(world, o, loop, AiSong, place), loop, o.Glow, o.Opacity * presence) is { } item) items.Add(item);
                    }
                    renderer.Render(stage, StageAnimation.Camera(stage, (double)width / height, place, loop: stage.CameraLoop?.At(second)), items);
                    result.Add((byte[])renderer.Read().Clone());
                }
                return result;
            });

        var pictures = seconds.Select((_, i) => ComposeAiPicture(design, solid.Count > i ? solid[i] : null, width, height, title, artist)).ToArray();
        var moments = string.Join(", ", seconds.Select(s => s.ToString("0.##", CultureInfo.InvariantCulture) + " s"));
        var note = design.BackgroundKind is VisualizerBackgroundKind.Color ? "" :
            design.BackgroundKind is VisualizerBackgroundKind.Cover ? " The background is a made-up cover." : " The background is a file of the user and is not shown.";
        var boxes = design.Layers.Any(l => l.Visible) ? " Dashed boxes are flat elements of the user." : "";
        return new McpAnswer($"{part}, {moments} into it. The song and the lyrics are made up.{note}{boxes}", Pictures: pictures);
    }

    /// <summary>The 3D picture over the background, with stand-ins for the flat lyrics and the flat elements.</summary>
    static byte[] ComposeAiPicture(DesignVisualizer v, byte[]? solid, int width, int height, string title, string artist)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var all = new Rect(0, 0, width, height);
            if (v.BackgroundKind == VisualizerBackgroundKind.Color)
                dc.DrawRectangle(new SolidColorBrush(Hex(v.BackgroundColor)), null, all);
            else
            {
                dc.DrawRectangle(v.BackgroundKind == VisualizerBackgroundKind.Cover
                    ? new LinearGradientBrush(Color.FromRgb(0x5A, 0x46, 0xC8), Color.FromRgb(0xF0, 0x6E, 0x8C), 45) : new SolidColorBrush(Color.FromRgb(0x50, 0x50, 0x58)), null, all);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(255 * v.BackgroundDim), 0, 0, 0)), null, all);
            }
            if (solid is not null)
                dc.DrawImage(BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, solid, width * 4), all);
            var ink = new SolidColorBrush(v.LyricsColorMode switch
            {
                VisualizerLyricsColorMode.Custom => Hex(v.LyricsColor),
                VisualizerLyricsColorMode.Black => Colors.Black,
                VisualizerLyricsColorMode.White => Colors.White,
                _ => v.BackgroundKind == VisualizerBackgroundKind.Color && Bright(Hex(v.BackgroundColor)) ? Colors.Black : Colors.White,
            });
            FormattedText Line(string text, double size) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, ink, 1);

            var dashes = new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0x80, 0x80, 0x80)), 1) { DashStyle = DashStyles.Dash };
            foreach (var layer in v.Layers.Where(l => l.Visible))
            {
                var box = new Rect((layer.X - layer.Width / 2) * width, (layer.Y - layer.Height / 2) * height, layer.Width * width, layer.Height * height);
                dc.DrawRectangle(null, dashes, box);
                dc.DrawText(Line(layer.Kind.ToString(), 11), new Point(box.X + 4, box.Y + 2));
            }
            if (v.Stage is not { Visible: true, Lyrics: { Visible: true, HideFlat: true } })
            {
                var size = Math.Clamp(height * 0.052 * v.LyricsScale, 8, height * 0.3);
                for (var i = -1; i <= 1; i++)
                {
                    var line = Line("La la la la la la la la", size);
                    dc.PushOpacity(i == 0 ? 1 : Math.Clamp(v.LyricsInactiveOpacity, 0, 1));
                    dc.DrawText(line, new Point(v.LyricsX * width - line.Width / 2, v.LyricsY * height + i * size * 1.9 - line.Height / 2));
                    dc.Pop();
                }
            }
            if (v.ShowCredits) dc.DrawText(Line($"{title} - {artist}", height * 0.024), new Point(v.CreditsX * width, v.CreditsY * height));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        // Small enough for the apps that limit the size of an answer.
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    static Color Hex(string hex) => VisualizerMediaStore.IsHexColor(hex) ? (Color)ColorConverter.ConvertFromString(hex) : Colors.Black;

    static bool Bright(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 150;

    // ------------------------------------------------------------------ the tab

    void BuildAiTab(Panel host)
    {
        host.Children.Add(VizHint("AiHint"));
        VizSwitch(host, "AiAccess", () => _settings.Settings.AiAccess, on =>
        {
            _settings.Settings.AiAccess = on;
            _settings.ScheduleSave();
            SyncAiAccess();
            ShowAiStatus();
        });
        _aiStatus = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        _aiStatus.SetResourceReference(TextBlock.ForegroundProperty, "SettingsInk");
        host.Children.Add(_aiStatus);
        host.Children.Add(VizHint("AiPrivacy"));
        ShowAiStatus();

        var exe = Environment.ProcessPath ?? "Glowline.exe";
        host.Children.Add(DockHeading("AiConnect"));
        host.Children.Add(VizSubhead("AiClaudeCode"));
        host.Children.Add(VizHint("AiClaudeCodeHint"));
        host.Children.Add(CopyButton(Loc.T("AiCopyCommand"), $"claude mcp add --scope user glowline \"{exe}\" mcp"));
        host.Children.Add(VizSubhead("AiOtherApps"));
        host.Children.Add(VizHint("AiOtherAppsHint"));
        var config = new JsonObject { ["mcpServers"] = new JsonObject { ["glowline"] = new JsonObject { ["command"] = exe, ["args"] = new JsonArray("mcp") } } };
        host.Children.Add(CopyButton(Loc.T("AiCopyConfig"),
            config.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));

        host.Children.Add(DockHeading("AiIdeas"));
        host.Children.Add(VizHint("AiIdeasHint"));
        foreach (var key in new[] { "AiIdea1", "AiIdea2", "AiIdea3" }) host.Children.Add(CopyButton(Loc.T(key), Loc.T(key)));
    }

    void ShowAiStatus()
    {
        if (_aiStatus is null) return;
        _aiStatus.Text = !_settings.Settings.AiAccess ? Loc.T("AiOff")
            : _aiLastChange is { } at ? string.Format(Loc.T("AiLastChange"), at.ToString("t", CultureInfo.CurrentCulture)) : Loc.T("AiWaiting");
    }

    /// <summary>A button that copies a text and says so for a moment.</summary>
    Button CopyButton(string label, string text)
    {
        var words = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
        var button = new Button
        {
            Content = words,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(12, 7, 12, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = label == text ? null : text,
            Style = (Style)FindResource("SettingsAction"),
        };
        button.Click += async (_, __) =>
        {
            try
            {
                Clipboard.SetText(text);
                words.Text = Loc.T("AiCopied");
            }
            catch (System.Runtime.InteropServices.ExternalException ex)
            {
                // Another program has the clipboard open.
                Log.Write("clipboard: " + ex.Message);
                return;
            }
            await Task.Delay(1400);
            words.Text = label;
        };
        return button;
    }
}
