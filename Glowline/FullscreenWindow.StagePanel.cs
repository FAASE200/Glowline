using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering.Stage;
using Glowline.Services;

namespace Glowline;

// The Director's 3D tab (objects to add, the camera and the light, and how well this computer draws it all)
// and the settings of one selected 3D object.
public partial class FullscreenWindow
{
    enum StageSection { Objects, Scene, Quality }

    StageSection _stageSection;

    static bool StageSampleText(StagePreset preset) => preset.Key is "StageText" or "StageSongTitle" or "StageNeonText" or "StageLyrics";

    void ShowStageSection(StageSection section)
    {
        _stageSection = section;
        ShowDirectorTab(DirectorTab.Stage);
    }

    void BuildStageTab(Panel host)
    {
        VizSegments(host, null, new (StageSection, object)[]
        {
            (StageSection.Objects, Loc.T("StageTabObjects")),
            (StageSection.Scene, Loc.T("StageTabScene")),
            (StageSection.Quality, Loc.T("StageTabQuality")),
        }, 3, () => _stageSection, v =>
        {
            _stageSection = v;
            Dispatcher.BeginInvoke(() => { RebuildLibrary(); DirectorLibraryScroll.ScrollToTop(); });
        });
        switch (_stageSection)
        {
            case StageSection.Objects:
                host.Children.Add(VizHint("StageObjectsHint"));
                host.Children.Add(DockHeading("StageYours"));
                var yours = TileGrid();
                yours.Children.Add(Tile("StagePicture", Glyph("\uE91B"), () => _ = PickFilesAsync(ImportAs.Solid)));
                yours.Children.Add(Tile("StageModel", Glyph("\uF158"), () => _ = PickFilesAsync(ImportAs.Model)));
                host.Children.Add(yours);
                host.Children.Add(DockHeading("DirectorAdd"));
                BuildStageTiles(host, _ => true);
                break;
            case StageSection.Scene:
                BuildStageScene(host);
                break;
            default:
                BuildStageQuality(host);
                break;
        }
    }

    // ------------------------------------------------------------------ objects to add

    static readonly Dictionary<string, BitmapSource> StageSamples = new();
    static Task? _stageSampling;

    /// <param name="among2D">Shown among flat things: they carry the 3D mark, and the engine is not started only to draw them.</param>
    void BuildStageTiles(Panel host, Func<StagePreset, bool> which, bool among2D = false)
    {
        var grid = TileGrid();
        foreach (var preset in StagePresets.Where(which))
        {
            var picture = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(2) };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            picture.Source = StageSamples.GetValueOrDefault(preset.Key);
            var body = new Grid();
            body.Children.Add(picture);
            if (among2D)
            {
                if (picture.Source is null) body.Children.Add(Glyph(StageGlyph(preset.Create())));
                var mark = Badge3D();
                (mark.Margin, mark.VerticalAlignment, mark.ToolTip) = (new Thickness(5), VerticalAlignment.Top, null);
                body.Children.Add(mark);
            }
            var tile = Tile(preset.Key, body, () => AddStageObject(preset));
            // The mark goes in the corner of the tile, whatever its width.
            if (among2D) tile.SizeChanged += (_, e) => body.Width = Math.Max(0, e.NewSize.Width - 4);
            grid.Children.Add(tile);
            if (picture.Source is null && !among2D) _ = ShowSampleAsync(picture, preset.Key);
        }
        host.Children.Add(grid);
    }

    async Task ShowSampleAsync(Image picture, string key)
    {
        await (_stageSampling ??= DrawStageSamplesAsync());
        picture.Source = StageSamples.GetValueOrDefault(key);
    }

    /// <summary>Real pictures of every object, drawn once with the same engine, away from the window.</summary>
    static async Task DrawStageSamplesAsync()
    {
        const int width = 240, height = 144;
        // The names come from the interface's language, so the objects are made here.
        var objects = StagePresets.Select(p => (p.Key, Object: p.Create())).ToList();
        try
        {
            var software = StageQualityService.NoCard;
            var pictures = await Task.Run(() =>
            {
                var result = new List<(string, BitmapSource)>();
                using var renderer = new StageRenderer(software);
                renderer.Resize(width, height, new StageSettings { Resolution = 1, Antialiasing = 4, Shadows = 0, Glow = true }, shared: false);
                renderer.SetCover(SampleCover(), 64, 64);
                foreach (var (key, o) in objects)
                {
                    var stage = new Stage3D { Distance = 6.2, Pitch = 12, Yaw = o.Cover ? 0 : 14, Move = StageCameraMove.Still };
                    o.Scale *= o.Kind == StageKind.Text ? (key == "StageSongTitle" ? 1.45 : 2.3) : 1.7;
                    var text = o.Kind == StageKind.Text ? (key == "StageSongTitle" ? Loc.T("StageSampleTitle") : "Aa") : "";
                    if (o.SpinY != 0 && o.RotationY == 0) o.RotationY = 24;
                    if (o.Kind == StageKind.Lyrics) (o.Scale, o.OtherLines, o.LineGap) = (2.1, 0.6, 0.15);
                    var world = StageMath.World(o, LayerPose.Neutral, 0, still: true);
                    IReadOnlyList<StageItem> items = o.Kind == StageKind.Lyrics
                        ? LyricStage.Sample(o, "La la la/La la/La la la".Split('/').Select(t => new LrcLine { Text = t }).ToList(), 1, world)
                        : new[] { new StageItem(o, key, () => StageMesh.For(o, text), world, (float)o.Glow, 1) };
                    renderer.Render(stage, StageMath.Camera(stage, (double)width / height, 0, 0, still: true), items);
                    var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, renderer.Read(), width * 4);
                    picture.Freeze();
                    result.Add((key, picture));
                }
                return result;
            });
            foreach (var (key, picture) in pictures) StageSamples[key] = picture;
        }
        catch (Exception ex)
        {
            Log.Write("3D samples: " + ex.Message);
        }
    }

    /// <summary>A made-up cover for the samples: two colors and a disc.</summary>
    static byte[] SampleCover()
    {
        var pixels = new byte[64 * 64 * 4];
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
            {
                var t = (x + y) / 126.0;
                var disc = Math.Pow(x - 40, 2) + Math.Pow(y - 26, 2) < 170;
                var i = (y * 64 + x) * 4;
                pixels[i] = (byte)(disc ? 120 : 200 - 60 * t);
                pixels[i + 1] = (byte)(disc ? 214 : 70 + 40 * t);
                pixels[i + 2] = (byte)(disc ? 255 : 90 + 150 * t);
                pixels[i + 3] = 255;
            }
        return pixels;
    }

    // ------------------------------------------------------------------ camera and light

    void BuildStageScene(Panel host)
    {
        void Edited() => StageEdited();
        if (!Stage.HasObjects) host.Children.Add(VizHint("StageSceneEmpty"));
        VizSwitch(host, "StageVisible", () => Stage.Visible, on =>
        {
            Stage.Visible = on;
            SyncScene();
            Edited();
            RebuildTimeline();
        });

        host.Children.Add(DockHeading("StageCamera"));
        VizSlider(host, "StageDistance", 200, 2000, () => Stage.Distance * 100, v => { Stage.Distance = v / 100; Edited(); }, v => (v / 100).ToString("0.0", CultureInfo.CurrentCulture));
        VizSlider(host, "StageYaw", -180, 180, () => Stage.Yaw, v => { Stage.Yaw = Math.Round(v); Edited(); }, Degrees);
        VizSlider(host, "StagePitch", -80, 80, () => Stage.Pitch, v => { Stage.Pitch = Math.Round(v); Edited(); }, Degrees);
        VizSlider(host, "StageFov", 15, 90, () => Stage.Fov, v => { Stage.Fov = Math.Round(v); Edited(); }, Degrees, "StageFovTip");

        var loop = new Button { Content = Loc.T("LoopCameraAnimate"), Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(10, 7, 10, 7), IsEnabled = Stage.HasObjects, Style = (Style)FindResource("SettingsAction") };
        loop.Click += (_, __) => SelectRow(RowCamera);
        host.Children.Add(loop);

        host.Children.Add(DockHeading("StageMoveTitle"));
        VizSegments(host, null, new (StageCameraMove, object)[]
        {
            (StageCameraMove.Still, Loc.T("StageMoveStill")),
            (StageCameraMove.Sway, Loc.T("StageMoveSway")),
            (StageCameraMove.Orbit, Loc.T("StageMoveOrbit")),
            (StageCameraMove.Push, Loc.T("StageMovePush")),
            (StageCameraMove.Drift, Loc.T("StageMoveDrift")),
        }, 3, () => Stage.Move, v => { Stage.Move = v; Edited(); });
        VizSlider(host, "StageMoveSpeed", 10, 300, () => Stage.MoveSpeed * 100, v => { Stage.MoveSpeed = v / 100; Edited(); }, Percent);
        VizSlider(host, "StageMoveAmount", 0, 100, () => Stage.MoveAmount * 100, v => { Stage.MoveAmount = v / 100; Edited(); }, Percent);
        VizSlider(host, "StageBeatPush", 0, 100, () => Stage.BeatPush * 100, v => { Stage.BeatPush = v / 100; Edited(); }, Percent, "StageBeatPushTip");

        host.Children.Add(DockHeading("StageLightTitle"));
        VizSegments(host, null, new (StageLight, object)[]
        {
            (StageLight.Studio, Loc.T("StageLightStudio")),
            (StageLight.Sunset, Loc.T("StageLightSunset")),
            (StageLight.Neon, Loc.T("StageLightNeon")),
            (StageLight.Ice, Loc.T("StageLightIce")),
            (StageLight.Soft, Loc.T("StageLightSoft")),
        }, 3, () => Stage.Light, v => { Stage.Light = v; Edited(); });
        DockColor(host, "StageLightColor", () => Stage.LightColor, hex => { Stage.LightColor = hex; Edited(); }, autoKey: "StageLightAuto");
        VizSlider(host, "StageLightPower", 0, 300, () => Stage.LightPower * 100, v => { Stage.LightPower = v / 100; Edited(); }, Percent);
        VizSlider(host, "StageLightAngle", -180, 180, () => Stage.LightAngle, v => { Stage.LightAngle = Math.Round(v); Edited(); }, Degrees);
        VizSlider(host, "StageBloom", 0, 200, () => Stage.Bloom * 100, v => { Stage.Bloom = v / 100; Edited(); }, Percent);

        var reset = new Button { Content = Loc.T("StageSceneReset"), Margin = new Thickness(0, 18, 0, 0), Padding = new Thickness(10, 8, 10, 8), Style = (Style)FindResource("SettingsAction") };
        reset.Click += (_, __) =>
        {
            var fresh = new Stage3D { Objects = Stage.Objects, Order = Stage.Order };
            Visualizer.Stage = fresh;
            SyncScene();
            Edited();
            RefreshDockValues();
            RebuildTimeline();
        };
        host.Children.Add(reset);
    }

    // ------------------------------------------------------------------ quality for this computer

    static string QualityName(StageQualityLevel level) => Loc.T(level switch
    {
        StageQualityLevel.Auto => "StageQualityAuto",
        StageQualityLevel.Still => "StageQualityStill",
        StageQualityLevel.Low => "StageQualityLow",
        StageQualityLevel.Medium => "StageQualityMedium",
        StageQualityLevel.High => "StageQualityHigh",
        StageQualityLevel.Ultra => "StageQualityUltra",
        _ => "StageQualityCustom",
    });

    /// <summary>The quality in use changed: the button at the top and the open panel say the new one.</summary>
    void DirectorQualityChanged()
    {
        if (!_directorOpen) return;
        var automatic = StageQualityService.Choice == StageQualityLevel.Auto;
        DirectorQualityButton.Content = StageQualityService.Measuring && StageQualityService.Best is null ? Loc.T("StageQualityMeasuring")
            : automatic ? Loc.F("StageQualityButtonAuto", QualityName(StageQualityService.Level))
            : Loc.F("StageQualityButton", QualityName(StageQualityService.Level));
        if (_directorTab == DirectorTab.Stage && _stageSection == StageSection.Quality && !_qualityEditing)
        {
            var offset = DirectorLibraryScroll.VerticalOffset;
            RebuildLibrary();
            DirectorLibraryScroll.UpdateLayout();
            DirectorLibraryScroll.ScrollToVerticalOffset(offset);
        }
    }

    // A slider being dragged must not be rebuilt under the pointer.
    bool _qualityEditing;

    void BuildStageQuality(Panel host)
    {
        host.Children.Add(VizHint("StageQualityIntro"));

        var card = new Border { Margin = new Thickness(0, 10, 0, 4), Padding = new Thickness(12, 10, 12, 11), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.CornerRadiusProperty, "UiRadiusControl");
        card.SetResourceReference(Border.BackgroundProperty, "SettingsGlassFill");
        card.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");
        var about = new StackPanel();
        card.Child = about;
        var hw = StageQualityService.Hardware;
        about.Children.Add(new TextBlock { Text = Loc.T("StageYourPc"), FontSize = 12.5, FontWeight = FontWeights.SemiBold });
        var facts = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), LineHeight = 17 };
        facts.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        facts.Text = hw is null || StageQualityService.Measuring
            ? Loc.T("StageQualityMeasuring")
            : string.Join(Environment.NewLine, new[]
            {
                StageQualityService.NoCard ? Loc.T("StageNoCard") : hw.Adapter,
                $"{hw.Width} × {hw.Height}, {hw.RefreshRate} Hz",
                StageQualityService.Best is { } best ? Loc.F("StageRecommended", QualityName(best)) : "",
                StageQualityService.WasLowered ? Loc.F("StageLowered", QualityName(StageQualityService.Level)) : "",
            }.Where(line => line.Length > 0));
        about.Children.Add(facts);
        host.Children.Add(card);

        foreach (var level in new[] { StageQualityLevel.Auto, StageQualityLevel.Ultra, StageQualityLevel.High, StageQualityLevel.Medium, StageQualityLevel.Low, StageQualityLevel.Still, StageQualityLevel.Custom })
        {
            var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            text.Children.Add(new TextBlock { Text = QualityName(level), FontSize = 12.5, FontWeight = FontWeights.SemiBold });
            var what = new TextBlock { Text = Loc.T($"StageQuality{level}Hint"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
            what.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
            text.Children.Add(what);
            var option = new RadioButton
            {
                Content = text,
                GroupName = "StageQuality",
                IsChecked = StageQualityService.Choice == level,
                Style = (Style)FindResource("DirectorChoice"),
            };
            option.Checked += (_, __) => { if (!_loadingVisualizerMenu) Dispatcher.BeginInvoke(() => StageQualityService.Choose(level)); };
            host.Children.Add(option);
        }

        host.Children.Add(DockHeading("StageDetails"));
        host.Children.Add(VizHint("StageDetailsHint"));
        void Detail(Action<StageSettings> change)
        {
            var custom = StageQualityService.Choice == StageQualityLevel.Custom;
            _qualityEditing = true;
            try { StageQualityService.Edit(change); }
            finally { _qualityEditing = false; }
            // The list above moves to "Custom" once the drag is over.
            if (!custom) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, CheckCustomQuality);
        }
        VizSlider(host, "StageResolution", 40, 100, () => StageQualityService.Settings.Resolution * 100, v => Detail(s => s.Resolution = Math.Round(v) / 100), Percent);
        VizSegments(host, "StageAntialiasing", new (int, object)[] { (1, Loc.T("StageOff")), (2, "2×"), (4, "4×"), (8, "8×") }, 4,
            () => StageQualityService.Settings.Antialiasing, v => Detail(s => s.Antialiasing = v));
        VizSegments(host, "StageShadows", new (int, object)[]
        {
            (0, Loc.T("StageOff")), (1024, Loc.T("StageQualityLow")), (2048, Loc.T("StageQualityHigh")), (4096, Loc.T("StageQualityUltra")),
        }, 4, () => StageQualityService.Settings.Shadows, v => Detail(s => s.Shadows = v));
        VizSegments(host, "StageFrames", new (int, object)[] { (30, "30"), (60, "60"), (120, "120"), (0, Loc.T("StageFramesApp")) }, 4,
            () => StageQualityService.Settings.FramesPerSecond, v => Detail(s => s.FramesPerSecond = v), "StageFramesTip");
        VizSwitch(host, "StageGlowEffect", () => StageQualityService.Settings.Glow, v => Detail(s => s.Glow = v));

        var again = new Button
        {
            Content = Loc.T(StageQualityService.Measuring ? "StageQualityMeasuring" : "StageMeasureAgain"),
            IsEnabled = !StageQualityService.Measuring && !StageQualityService.NoCard,
            Margin = new Thickness(0, 18, 0, 0),
            Padding = new Thickness(10, 8, 10, 8),
            Style = (Style)FindResource("SettingsAction"),
        };
        again.Click += (_, __) => MeasureStageQuality(again: true);
        host.Children.Add(again);
    }

    void CheckCustomQuality()
    {
        var was = _loadingVisualizerMenu;
        _loadingVisualizerMenu = true;
        foreach (var option in DirectorDynamic.Children.OfType<RadioButton>())
            if (option.GroupName == "StageQuality") option.IsChecked = false;
        if (DirectorDynamic.Children.OfType<RadioButton>().LastOrDefault(o => o.GroupName == "StageQuality") is { } custom) custom.IsChecked = true;
        _loadingVisualizerMenu = was;
    }

    // ------------------------------------------------------------------ one object

    static string StageShapeName(StageShape shape) => Loc.T(shape switch
    {
        StageShape.Cube => "StageCube",
        StageShape.Sphere => "StageSphere",
        StageShape.Torus => "StageRing",
        StageShape.Cylinder => "StageCylinder",
        StageShape.Cone => "StageCone",
        StageShape.Capsule => "StageCapsule",
        StageShape.Gem => "StageGem",
        StageShape.Star => "StageStar",
        StageShape.Heart => "StageHeart",
        StageShape.Card => "StageCard",
        StageShape.Disc => "StageDisc",
        _ => "StageKnot",
    });

    // What sound can change on a solid object (blur and corners only exist on flat layers).
    static readonly ReactionTarget[] StageReactionTargets =
    {
        ReactionTarget.Scale, ReactionTarget.ScaleX, ReactionTarget.ScaleY, ReactionTarget.Opacity, ReactionTarget.OffsetX,
        ReactionTarget.OffsetY, ReactionTarget.Rotation, ReactionTarget.Glow, ReactionTarget.Shake,
    };

    void BuildStageInspector(Panel host, StageObject o)
    {
        void Edited() => StageEdited();
        BuildNameBox(host, () => o.Name, name => o.Name = name);
        BuildDockPages(host);
        if (_dockMotion)
        {
            BuildStageMotion(host, o);
            return;
        }

        void Weights() => VizSegments(host, "VisualizerWeight", new (string, object)[]
        {
            ("Light", WeightSample(FontWeights.Light)), ("Normal", WeightSample(FontWeights.Normal)), ("Medium", WeightSample(FontWeights.Medium)),
            ("SemiBold", WeightSample(FontWeights.SemiBold)), ("Bold", WeightSample(FontWeights.Bold)), ("Black", WeightSample(FontWeights.Black)),
        }, 6, () => o.Weight, v => { o.Weight = v; Edited(); });

        if (o.Kind == StageKind.Lyrics)
        {
            host.Children.Add(VizHint("StageLyricsHint"));
            VizSwitch(host, "StageHideFlat", () => o.HideFlat, v => { o.HideFlat = v; Edited(); });
            VizSegments(host, "StageLineMotion", new (StageLineMotion, object)[]
            {
                (StageLineMotion.Slide, Loc.T("StageLineSlide")), (StageLineMotion.Tunnel, Loc.T("StageLineTunnel")),
                (StageLineMotion.Drum, Loc.T("StageLineDrum")), (StageLineMotion.Cut, Loc.T("StageLineCut")),
            }, 2, () => o.LineMotion, v => { o.LineMotion = v; Edited(); });
            VizSegments(host, "StageLines", Enumerable.Range(1, StageLimits.MaxLines).Select(n => (n, (object)n.ToString(CultureInfo.CurrentCulture))).ToArray(),
                StageLimits.MaxLines, () => o.Lines, v => { o.Lines = v; Edited(); });
            VizSlider(host, "StageOtherLines", 0, 100, () => o.OtherLines * 100, v => { o.OtherLines = v / 100; Edited(); }, Percent);
            VizSlider(host, "StageLineGap", 0, 200, () => o.LineGap * 100, v => { o.LineGap = Math.Round(v) / 100; Edited(); }, v => Math.Round(v).ToString("0", CultureInfo.CurrentCulture));
            VizSlider(host, "StageLineWidth", 200, 1200, () => o.LineWidth * 100, v => { o.LineWidth = Math.Round(v / 10) / 10; Edited(); }, v => (v / 100).ToString("0.0", CultureInfo.CurrentCulture));

            host.Children.Add(DockHeading("StageSungTitle"));
            DockColor(host, "StageSungColor", () => o.SungColor, hex => { o.SungColor = hex; Edited(); });
            VizSlider(host, "StageSungGlow", 0, 400, () => o.SungGlow * 100, v => { o.SungGlow = v / 100; Edited(); }, Percent);
            VizSlider(host, "StageSungLift", 0, 100, () => o.SungLift * 100, v => { o.SungLift = v / 100; Edited(); }, Percent);

            host.Children.Add(DockHeading("StageLetters"));
            BuildFontPicker(host, () => o.Font, font => { o.Font = font; Edited(); });
            Weights();
            VizSegments(host, "VisualizerAlign", AlignOptions(), 3, () => o.LineAlign, v => { o.LineAlign = v; Edited(); });
            VizSegments(host, "VisualizerCase", CaseOptions(), 3, () => o.Case, v => { o.Case = v; Edited(); });
        }
        else if (o.Kind == StageKind.Text)
        {
            host.Children.Add(VizLabel("SceneText"));
            var box = MakeTextBox(false, StageLimits.MaxTextLength);
            box.TextChanged += (_, __) =>
            {
                if (_loadingVisualizerMenu) return;
                o.Text = box.Text;
                Edited();
            };
            _dockLoaders.Add(() => { if (!box.IsKeyboardFocusWithin && box.Text != o.Text) box.Text = o.Text; });
            host.Children.Add(box);
            host.Children.Add(VizHint("VisualizerCreditsFormatHint"));
            BuildFontPicker(host, () => o.Font, font => { o.Font = font; Edited(); });
            Weights();
            VizSegments(host, "VisualizerCase", CaseOptions(), 3, () => o.Case, v => { o.Case = v; Edited(); });
        }
        else if (o.Kind == StageKind.Picture) BuildStagePicture(host, o);
        else if (o.Kind == StageKind.Model) BuildStageModel(host, o);
        else
        {
            VizSegments(host, "SceneKindShape", Enum.GetValues<StageShape>().Select(s => (s, (object)StageShapeName(s))).ToArray(), 3, () => o.Shape, v =>
            {
                o.Shape = v;
                Edited();
                Dispatcher.BeginInvoke(() => { RebuildDock(); RebuildTimeline(); });
            });
            BuildStageSkin(host, o);
        }
        var sheet = o.Kind == StageKind.Picture ? o.PictureStyle != StagePictureStyle.Clear : o.Kind is StageKind.Text or StageKind.Lyrics;
        if (sheet || o.Kind == StageKind.Shape && o.Shape is StageShape.Star or StageShape.Heart or StageShape.Card or StageShape.Disc or StageShape.Torus)
            VizSlider(host, "StageDepth", 2, 150, () => o.Depth * 100, v => { o.Depth = Math.Round(v) / 100; Edited(); }, v => Math.Round(v).ToString("0", CultureInfo.CurrentCulture));
        if (sheet || o.Kind == StageKind.Shape && o.Shape is StageShape.Cube or StageShape.Star or StageShape.Heart or StageShape.Card or StageShape.Disc or StageShape.Cylinder)
            VizSlider(host, "StageBevel", 0, 100, () => o.Bevel * 100, v => { o.Bevel = Math.Round(v) / 100; Edited(); }, Percent);

        host.Children.Add(DockHeading("StageMaterial"));
        var own = o is { Kind: StageKind.Model, OwnLook: true };
        if (!own) VizSegments(host, null, new (StageFinish, object)[]
        {
            (StageFinish.Matte, Loc.T("StageFinishMatte")), (StageFinish.Plastic, Loc.T("StageFinishPlastic")), (StageFinish.Metal, Loc.T("StageFinishMetal")),
            (StageFinish.Chrome, Loc.T("StageFinishChrome")), (StageFinish.Neon, Loc.T("StageFinishNeon")), (StageFinish.Glass, Loc.T("StageFinishGlass")),
        }, 3, () => o.Finish, v => { o.Finish = v; Edited(); });
        DockColor(host, own ? "StageTint" : o.Kind == StageKind.Picture ? "StageEdgeColor" : "VisualizerColor", () => o.Color, hex => { o.Color = hex; Edited(); });
        if (!own) VizSlider(host, "StageRoughness", 0, 100, () => o.Roughness * 100, v => { o.Roughness = v / 100; Edited(); }, Percent);
        VizSlider(host, "StageGlow", 0, 600, () => o.Glow * 100, v => { o.Glow = v / 100; Edited(); }, Percent);
        VizSlider(host, "SceneOpacity", 0, 100, () => o.Opacity * 100, v => { o.Opacity = v / 100; Edited(); }, Percent);

        host.Children.Add(DockHeading("SceneSectionLayout"));
        BuildMoments(host, () => o.Moments, m => { o.Moments = m; Edited(); RebuildTimeline(); });
        if (o.Kind != StageKind.Lyrics)
            VizSegments(host, "StageClipEnter", Enum.GetValues<StageEnter>().Select(e => (e, (object)Loc.T("StageEnter" + e))).ToArray(), DockColumns, () => o.Enter, v => { o.Enter = v; Edited(); }, "StageClipEnterTip");
        static string Units(double v) => (v / 100).ToString("0.00", CultureInfo.CurrentCulture);
        VizSlider(host, "VisualizerPositionX", -800, 800, () => o.X * 100, v => { o.X = v / 100; Edited(); }, Units);
        VizSlider(host, "VisualizerPositionY", -800, 800, () => o.Y * 100, v => { o.Y = v / 100; Edited(); }, Units);
        VizSlider(host, "StagePositionZ", -800, 800, () => o.Z * 100, v => { o.Z = v / 100; Edited(); }, Units, "StagePositionZTip");
        VizSlider(host, "SceneFontSize", 5, 600, () => o.Scale * 100, v => { o.Scale = v / 100; Edited(); }, Percent);
        if (o.Kind != StageKind.Lyrics)
        {
            VizSlider(host, "VisualizerWidth", 10, 400, () => o.StretchX * 100, v => { o.StretchX = Math.Round(v) / 100; Edited(); }, Percent, "StageStretchTip");
            VizSlider(host, "VisualizerHeight", 10, 400, () => o.StretchY * 100, v => { o.StretchY = Math.Round(v) / 100; Edited(); }, Percent, "StageStretchTip");
            VizSlider(host, "StageStretchZ", 10, 400, () => o.StretchZ * 100, v => { o.StretchZ = Math.Round(v) / 100; Edited(); }, Percent, "StageStretchTip");
        }
        VizSlider(host, "StageTurnX", -180, 180, () => o.RotationX, v => { o.RotationX = Math.Round(v); Edited(); }, Degrees);
        VizSlider(host, "StageTurnY", -180, 180, () => o.RotationY, v => { o.RotationY = Math.Round(v); Edited(); }, Degrees);
        VizSlider(host, "StageTurnZ", -180, 180, () => o.RotationZ, v => { o.RotationZ = Math.Round(v); Edited(); }, Degrees);

        BuildElementActions(host, o.Kind == StageKind.Lyrics ? null : () => DuplicateStageObject(o.Id), () => DeleteStageObject(o.Id));
    }

    void BuildStageMotion(Panel host, StageObject o)
    {
        void Edited() => StageEdited();
        if (o.Kind != StageKind.Lyrics) BuildLoopEditor(host, o.Id, LoopOwner.Object);

        host.Children.Add(DockHeading("StageMotion"));
        static string PerSecond(double v) => Math.Round(v).ToString("0", CultureInfo.CurrentCulture) + "°/s";
        VizSlider(host, "StageSpinY", -180, 180, () => o.SpinY, v => { o.SpinY = Math.Round(v); Edited(); }, PerSecond);
        VizSlider(host, "StageSpinX", -180, 180, () => o.SpinX, v => { o.SpinX = Math.Round(v); Edited(); }, PerSecond);
        VizSlider(host, "StageSpinZ", -180, 180, () => o.SpinZ, v => { o.SpinZ = Math.Round(v); Edited(); }, PerSecond);
        VizSlider(host, "StageSway", 0, 100, () => o.Sway * 100, v => { o.Sway = v / 100; Edited(); }, Percent);
        VizSlider(host, "StageBob", 0, 100, () => o.Bob * 100, v => { o.Bob = v / 100; Edited(); }, Percent);

        BuildReactions(host, o.Reactions, StageReactionTargets, Edited);
        BuildElementActions(host, o.Kind == StageKind.Lyrics ? null : () => DuplicateStageObject(o.Id), () => DeleteStageObject(o.Id));
    }
}
