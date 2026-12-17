using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering;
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
        LayerEdits.Check(arguments, info.Schema["properties"]!.AsObject().Select(p => p.Key).ToList(), tool);
        switch (tool)
        {
            case McpTools.Guide:
                return new McpAnswer(McpTools.GuideText());

            case McpTools.GetDesign:
                return new McpAnswer(DescribeDesign().ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

            case McpTools.AddElements:
            {
                var (layers, ids) = LayerEdits.Add(Visualizer.Layers, arguments, NextStackOrder());
                return await AiEditAsync(v => v.Layers = layers, $"Added. Ids: {string.Join(", ", ids)}. Look at it with preview.");
            }
            case McpTools.UpdateElements:
            {
                var layers = LayerEdits.Update(Visualizer.Layers, arguments);
                return await AiEditAsync(v => v.Layers = layers, "Changed. Look at it with preview.");
            }
            case McpTools.RemoveElements:
            {
                var layers = LayerEdits.Remove(Visualizer.Layers, arguments);
                return await AiEditAsync(v => v.Layers = layers, $"Removed. {layers.Count} left.");
            }
            case McpTools.SetLyrics:
            {
                var edits = LyricsEdits(arguments);
                return await AiEditAsync(v => edits.ForEach(e => e(v)), "Done.");
            }
            case McpTools.SetBackground:
            {
                var edits = new List<Action<DesignVisualizer>>();
                if (arguments["color"] is { } color)
                {
                    var hex = ColorOf(color, "color");
                    edits.Add(v => v.BackgroundColor = hex);
                }
                if (arguments["color2"] is { } second)
                {
                    var hex = second is JsonValue text && text.TryGetValue<string>(out var none) && none.Length == 0 ? "" : ColorOf(second, "color2");
                    edits.Add(v => v.BackgroundColor2 = hex);
                }
                if (arguments["gradientAngle"] is { } angle) { var n = NumberOf(angle, "gradientAngle", 0, 360); edits.Add(v => v.BackgroundGradientAngle = n); }
                if (arguments["grain"] is { } grain) { var n = NumberOf(grain, "grain", 0, 1); edits.Add(v => v.BackgroundGrain = n); }
                if (arguments["kind"] is { } kind)
                {
                    var name = LayerEdits.TextOf(kind, "kind");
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
                    fresh.ShowCredits = FlagOf(credits, "credits");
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
                var id = LayerEdits.TextOf(arguments["id"], "id");
                var entry = (await _visualizerLibrary.ListAsync()).FirstOrDefault(e => e.Id == id) ?? throw new InvalidDataException("There is no design with that id. Use list_designs.");
                var saved = await _visualizerLibrary.LoadAsync(entry.Id);
                var answer = await AiEditAsync(v => v.CopyFrom(saved), $"'{entry.Name}' is on the screen.", replaces: true);
                AiDesignIsFile(entry.Id, entry.Name);
                return answer;
            }
            case McpTools.SaveDesign:
            {
                var name = VisualizerLibraryService.CleanName(LayerEdits.TextOf(arguments["name"], "name"));
                var picture = CaptureVisualizerPreview();
                // Only what was saved from here is replaced; the designs of the user are never written over.
                if (_aiSavedId.Length > 0 && _aiSavedName == name && (await _visualizerLibrary.ListAsync()).Any(e => e.Id == _aiSavedId && e.Name == name))
                    await _visualizerLibrary.ReplaceAsync(_aiSavedId, Visualizer, picture);
                else
                    (_aiSavedId, _aiSavedName) = ((await _visualizerLibrary.SaveAsync(name, Visualizer, picture)).Id, name);
                AiDesignIsFile(_aiSavedId, name);
                await RefreshVisualizerLibraryAsync();
                return new McpAnswer($"Saved in the library as '{name}'.");
            }
        }
        throw new InvalidDataException("Glowline has no tool with that name.");
    }

    static string ColorOf(JsonNode node, string key)
    {
        var hex = LayerEdits.TextOf(node, key);
        return VisualizerMediaStore.IsHexColor(hex) ? hex : throw new InvalidDataException($"'{key}' must be a color like #1A2B3C.");
    }

    static bool FlagOf(JsonNode node, string key) =>
        node is JsonValue v && v.TryGetValue<bool>(out var on) ? on : throw new InvalidDataException($"'{key}' must be true or false.");

    /// <summary>What set_lyrics asks for, checked before anything is changed.</summary>
    static List<Action<DesignVisualizer>> LyricsEdits(JsonObject arguments)
    {
        var edits = new List<Action<DesignVisualizer>>();
        void Number(string key, StudioRange range, Action<DesignVisualizer, double> set, double scale = 1)
        {
            if (arguments[key] is not { } node) return;
            var n = NumberOf(node, key, range.Min / scale, range.Max / scale) * scale;
            edits.Add(v => set(v, n));
        }
        Number("x", LyricsStudioLimits.X, (v, n) => v.LyricsX = n);
        Number("y", LyricsStudioLimits.Y, (v, n) => v.LyricsY = n);
        Number("width", LyricsStudioLimits.WidthPercent, (v, n) => v.LyricsWidthPercent = n, 100);
        Number("height", LyricsStudioLimits.HeightPercent, (v, n) => v.LyricsHeightPercent = n, 100);
        Number("scale", LyricsStudioLimits.Scale, (v, n) => v.LyricsScale = n);
        Number("order", new StudioRange(-1000, 1000, 0), (v, n) => v.LyricsOrder = n);
        if (arguments["align"] is { } align)
        {
            var name = LayerEdits.TextOf(align, "align");
            var chosen = name is "Left" or "Center" or "Right" ? Enum.Parse<VisualizerTextAlign>(name) : throw new InvalidDataException("'align' must be Left, Center or Right.");
            edits.Add(v => v.LyricsAlign = chosen);
        }
        if (arguments["font"] is { } font)
        {
            var family = VisualizerMediaStore.SanitizeFontName(LayerEdits.TextOf(font, "font"));
            if (family.Length == 0) throw new InvalidDataException("'font' must be the name of a font.");
            edits.Add(v => (v.LyricsFont, v.LyricsFontFile) = (family, ""));
        }
        if (arguments["color"] is { } color)
        {
            var auto = LayerEdits.TextOf(color, "color") == "Auto";
            var hex = auto ? "" : ColorOf(color, "color");
            edits.Add(v =>
            {
                v.LyricsColorMode = auto ? VisualizerLyricsColorMode.Auto : VisualizerLyricsColorMode.Custom;
                if (!auto) v.LyricsColor = hex;
            });
        }
        if (arguments["credits"] is { } credits)
        {
            var on = FlagOf(credits, "credits");
            edits.Add(v => v.ShowCredits = on);
        }
        return edits.Count > 0 ? edits : throw new InvalidDataException("Nothing to change was given.");
    }

    static double NumberOf(JsonNode? node, string key, double min, double max) =>
        node is JsonValue v && v.TryGetValue<double>(out var n) && n >= min && n <= max ? n
            : throw new InvalidDataException(FormattableString.Invariant($"'{key}' must be a number from {min} to {max}."));

    /// <summary>What is on the screen is this design of the library, so saving by hand goes on in the same file.</summary>
    void AiDesignIsFile(string id, string name)
    {
        _openDesign = new DesignFile { Id = id, Name = name, Saved = VisualizerJson(Visualizer) };
        SetActiveDesignId(id);
        UpdateDirectorSong();
    }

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
        var lyrics = new JsonObject
        {
            ["x"] = v.LyricsX, ["y"] = v.LyricsY, ["width"] = v.LyricsWidthPercent / 100, ["height"] = v.LyricsHeightPercent / 100, ["scale"] = v.LyricsScale,
            ["align"] = v.LyricsAlign.ToString(), ["font"] = v.LyricsFont, ["order"] = v.LyricsOrder,
            ["color"] = v.LyricsColorMode == VisualizerLyricsColorMode.Custom ? v.LyricsColor : v.LyricsColorMode.ToString(),
        };
        // Names only: the pictures themselves are never sent.
        var pictures = new JsonArray();
        try
        {
            var folder = new DirectoryInfo(VisualizerMediaStore.Directory);
            if (folder.Exists)
                foreach (var file in folder.EnumerateFiles().Where(f => IsPicture(f.Name)).OrderByDescending(f => f.LastWriteTimeUtc).Take(20)) pictures.Add((JsonNode)file.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("mcp: media list: " + ex.Message);
        }
        var background = new JsonObject { ["kind"] = v.BackgroundKind.ToString(), ["color"] = v.BackgroundColor, ["color2"] = v.BackgroundColor2, ["gradientAngle"] = v.BackgroundGradientAngle, ["grain"] = v.BackgroundGrain, ["dim"] = v.BackgroundDim, ["blur"] = v.BackgroundBlur, ["vignette"] = v.BackgroundVignette };
        if (v.BackgroundKind is not (VisualizerBackgroundKind.Color or VisualizerBackgroundKind.Cover)) background["note"] = "A file of the user. Changing the kind hides it.";
        var screen = VisualizerLayer.ActualHeight > 1 ? VisualizerLayer.ActualWidth / VisualizerLayer.ActualHeight : 16 / 9.0;
        return new JsonObject
        {
            ["onScreen"] = v.Enabled,
            ["screenWidthOverHeight"] = Math.Round(screen, 2),
            ["background"] = background,
            ["lyrics"] = lyrics,
            ["credits"] = v.ShowCredits ? new JsonObject { ["left"] = v.CreditsX, ["top"] = v.CreditsY, ["order"] = v.CreditsOrder } : false,
            ["elements"] = LayerEdits.Describe(v.Layers),
            ["picturesForImages"] = pictures,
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
        var part = arguments["part"] is { } given ? LayerEdits.PartOf(given) : SongMoments.Verses;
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
        var start = AiSong.First(s => s.Kind == part).Start;
        var pictures = seconds.Select(second => DrawForAi(design, width, height, start + Math.Min(second, 59.9), second)).ToArray();
        var moments = string.Join(", ", seconds.Select(s => s.ToString("0.##", CultureInfo.InvariantCulture) + " s"));
        var note = design.BackgroundKind is VisualizerBackgroundKind.Color ? "" :
            design.BackgroundKind is VisualizerBackgroundKind.Cover ? " The background is a made-up cover." : " The background is a file of the user and is not shown.";
        return new McpAnswer($"{part}, {moments} into it. The song, the lyrics, the cover and the pictures are made up.{note}", Pictures: pictures);
    }

    /// <summary>
    /// The design at one moment, drawn with the same elements as on the screen but apart from it, and with nothing of the
    /// user in it: the title, the lyrics, the cover and the pictures are made up.
    /// </summary>
    byte[] DrawForAi(DesignVisualizer v, int width, int height, double place, double second)
    {
        // Small enough for the apps that limit the size of an answer.
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(DrawDesign(v, width, height, place, second)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    bool _debugNoWords;

    /// <summary>For the website: the design and its screen with no words of a song in them.</summary>
    internal void DebugNoWords()
    {
        _debugNoWords = true;
        VisualizerLyricsSlot.Visibility = Visibility.Hidden;
    }

    internal byte[] DebugDesignPicture(DesignVisualizer v, int width, int height)
    {
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(DrawDesign(v, width, height, 30, 3)) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    BitmapSource DrawDesign(DesignVisualizer v, int width, int height, double place, double second)
    {
        var own = _coverColors;
        try
        {
            _coverColors = CoverColors.Of(SampleCover());
            return DrawDesignWith(SampleCover(), v, width, height, place, second);
        }
        finally
        {
            _coverColors = own;
        }
    }

    BitmapSource DrawDesignWith(BitmapSource cover, DesignVisualizer v, int width, int height, double place, double second)
    {
        // As long as a usual title, so that what is placed around it has the room it needs.
        const string title = "A Song for Later", artist = "The Example Band";
        var all = new Rect(0, 0, width, height);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen())
        {
            if (v.BackgroundKind == VisualizerBackgroundKind.Color)
                dc.DrawRectangle(v.BackgroundColor2.Length > 0 ? new LinearGradientBrush(Hex(v.BackgroundColor), Hex(v.BackgroundColor2), v.BackgroundGradientAngle) : new SolidColorBrush(Hex(v.BackgroundColor)), null, all);
            else
            {
                // Made tiny and drawn large again: as soft as the blur of the screen, without its cost.
                var tiny = v.BackgroundBlur < 1 ? 1 : Math.Clamp(240 / v.BackgroundBlur, 6, 200) / cover.PixelWidth;
                BitmapSource behind = tiny < 1 ? new TransformedBitmap(cover, new ScaleTransform(tiny, tiny)) : cover;
                dc.DrawRectangle(v.BackgroundKind == VisualizerBackgroundKind.Cover ? new ImageBrush(behind) { Stretch = Stretch.UniformToFill } : new SolidColorBrush(Color.FromRgb(0x50, 0x50, 0x58)), null, all);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(255 * v.BackgroundDim), 0, 0, 0)), null, all);
            }
        }

        var canvas = new Canvas { Width = width, Height = height, ClipToBounds = true };
        var stack = new List<(double Order, UIElement Element)>();
        var bands = new float[SpectrumAnalyzer.Bands];
        FillDemoBands(1.2, bands);
        foreach (var layer in v.Layers.Where(l => l.Visible))
        {
            var presence = SongSections.Presence(layer.Moments, AiSong, place);
            if (presence <= 0.002) continue;
            var copy = layer.Clone();
            if (copy.Kind == SceneLayerKind.Image) (copy.Kind, copy.Asset) = (SceneLayerKind.Cover, "");
            var item = CreateSceneItem(copy);
            item.Presence = presence;
            StyleSceneItem(item);
            if (item.Picture is not null)
            {
                SetPicture(item, cover);
                ShowPlaceholder(item, false);
            }
            if (item.Label is not null)
                ShowText(item, CaseText(copy.Text.Replace("{line}", "La la la la la la", StringComparison.OrdinalIgnoreCase).Replace("{next}", "La la la la", StringComparison.OrdinalIgnoreCase)
                    .Replace("{previous}", "La la la la", StringComparison.OrdinalIgnoreCase).Replace("{position}", "1:24", StringComparison.OrdinalIgnoreCase).Replace("{left}", "1:36", StringComparison.OrdinalIgnoreCase)
                    .Replace("{duration}", "3:00", StringComparison.OrdinalIgnoreCase).Replace("{clock}", "9:41", StringComparison.OrdinalIgnoreCase).Replace("{date}", "21 June", StringComparison.OrdinalIgnoreCase).Replace("\\n", "\n").Replace("{title}", title, StringComparison.OrdinalIgnoreCase)
                    .Replace("{artist}", artist, StringComparison.OrdinalIgnoreCase).Replace("{album}", title, StringComparison.OrdinalIgnoreCase), copy.Case));
            LayoutSceneItem(item, width, height, height / 1080.0);
            for (var i = 0; i < 30; i++) item.Spectrum?.Feed(bands, 0.1);
            item.Progress?.Show(0.47);
            item.Particles?.Show(second);
            item.Loop = copy.Loop?.At(second) ?? LoopPose.Rest;
            ApplyPose(item, LayerPose.Neutral, width, height);
            stack.Add((copy.Order, item.Root));
        }

        var ink = new SolidColorBrush(v.LyricsColorMode switch
        {
            VisualizerLyricsColorMode.Custom => Hex(v.LyricsColor),
            VisualizerLyricsColorMode.Black => Colors.Black,
            VisualizerLyricsColorMode.White => Colors.White,
            _ => v.BackgroundKind == VisualizerBackgroundKind.Color && Bright(Hex(v.BackgroundColor)) ? Colors.Black : Colors.White,
        });
        var family = v.LyricsFont.Length > 0 && v.LyricsFontFile.Length == 0 ? new FontFamily(v.LyricsFont + ", Segoe UI") : new FontFamily("Segoe UI");
        var lines = new StackPanel { Width = Math.Max(1, v.LyricsWidthPercent / 100 * width) };
        var size = Math.Clamp(height * 0.052 * v.LyricsScale, 8, height * 0.3);
        for (var i = -1; i <= 1; i++)
            lines.Children.Add(new TextBlock
            {
                Text = _debugNoWords ? " " : "La la la la la la la la", FontFamily = family, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = ink, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, size * 0.25, 0, size * 0.25), Opacity = i == 0 ? 1 : Math.Clamp(v.LyricsInactiveOpacity, 0, 1),
                TextAlignment = v.LyricsAlign switch { VisualizerTextAlign.Left => TextAlignment.Left, VisualizerTextAlign.Right => TextAlignment.Right, _ => TextAlignment.Center },
            });
        lines.Measure(new Size(lines.Width, double.PositiveInfinity));
        Canvas.SetLeft(lines, v.LyricsX * width - lines.Width / 2);
        Canvas.SetTop(lines, v.LyricsY * height - lines.DesiredSize.Height / 2);
        stack.Add((v.LyricsOrder, lines));
        if (v.ShowCredits)
        {
            var credits = new TextBlock { Text = $"{title} - {artist}", FontFamily = family, FontSize = height * 0.024, Foreground = ink };
            Canvas.SetLeft(credits, v.CreditsX * width);
            Canvas.SetTop(credits, v.CreditsY * height);
            stack.Add((v.CreditsOrder, credits));
        }
        foreach (var (_, element) in stack.OrderBy(s => s.Order)) canvas.Children.Add(element);
        canvas.Measure(all.Size);
        canvas.Arrange(all);
        canvas.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(back);
        bitmap.Render(canvas);
        return bitmap;
    }

    /// <summary>A made-up cover: two colors and a sun.</summary>
    static BitmapSource SampleCover()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x5A, 0x46, 0xC8), Color.FromRgb(0xF0, 0x6E, 0x8C), 45), null, new Rect(0, 0, 400, 400));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x78)), null, new Point(250, 165), 80, 80);
        }
        var bitmap = new RenderTargetBitmap(400, 400, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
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
