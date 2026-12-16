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

// The 3D part of the Director: objects to add, the light and the camera, how well this computer draws it all,
// and the settings of one selected 3D object.
public partial class FullscreenWindow
{
    enum SettingsSection { Quality, Sound, Ai }

    SettingsSection _settingsSection;

    static bool StageSampleText(StagePreset preset) => preset.Key is "StageText" or "StageSongTitle" or "StageNeonText" or "StageLyrics";

    void ShowSettingsSection(SettingsSection section)
    {
        _settingsSection = section;
        ShowDirectorTab(DirectorTab.Settings);
        RebuildLibrary();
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

    // ------------------------------------------------------------------ light and camera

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

        host.Children.Add(DockHeading("StageLightTitle"));
        VizSegments(host, null, new (StageLight, object)[]
        {
            (StageLight.Studio, Loc.T("StageLightStudio")),
            (StageLight.Sunset, Loc.T("StageLightSunset")),
            (StageLight.Neon, Loc.T("StageLightNeon")),
            (StageLight.Ice, Loc.T("StageLightIce")),
            (StageLight.Soft, Loc.T("StageLightSoft")),
        }, 3, () => Stage.Light, v => { Stage.Light = v; Edited(); });
        VizSlider(host, "StageLightPower", 0, 300, () => Stage.LightPower * 100, v => { Stage.LightPower = v / 100; Edited(); }, Percent);
        VizSlider(host, "StageLightAngle", -180, 180, () => Stage.LightAngle, v => { Stage.LightAngle = Math.Round(v, 1); Edited(); }, Degrees);
        VizSlider(host, "StageBloom", 0, 200, () => Stage.Bloom * 100, v => { Stage.Bloom = v / 100; Edited(); }, Percent);
        DockColor(host, "StageLightColor", () => Stage.LightColor, hex => { Stage.LightColor = hex; Edited(); }, autoKey: "StageLightAuto");

        host.Children.Add(DockHeading("StageCamera"));
        host.Children.Add(WideButton("DirectorCameraSettings", () => SelectRow(RowCamera)));

        host.Children.Add(DockHeading("StageMotion"));
        host.Children.Add(VizHint("MotionStopAllHint"));
        host.Children.Add(WideButton("MotionStopAll", StopAllMotion));

        host.Children.Add(DockHeading("DirectorStartOver"));
        host.Children.Add(WideButton("StageSceneReset", () =>
        {
            var fresh = new Stage3D { Objects = Stage.Objects, Order = Stage.Order };
            Visualizer.Stage = fresh;
            SyncScene();
            Edited();
            RefreshDockValues();
            RebuildTimeline();
        }));
    }

    static string Units(double v) => (v / 100).ToString("0.00", CultureInfo.CurrentCulture);

    /// <summary>The camera as an element of its own: where it is, what it looks at and how it moves.</summary>
    void BuildCameraInspector(Panel host)
    {
        void Edited() => StageEdited();
        var here = WideButton("DirectorCameraHere", CameraFromView);
        (here.Margin, here.ToolTip) = (new Thickness(0, 0, 0, 2), Loc.T("DirectorCameraHereTip"));
        host.Children.Add(here);
        Section(host, "DirectorCameraView", true, body =>
        {
            VizSlider(body, "StageDistance", 200, 2000, () => Stage.Distance * 100, v => { Stage.Distance = v / 100; Edited(); }, Units);
            VizSlider(body, "StageYaw", -180, 180, () => Stage.Yaw, v => { Stage.Yaw = Math.Round(v, 1); Edited(); }, Degrees);
            VizSlider(body, "StagePitch", -80, 80, () => Stage.Pitch, v => { Stage.Pitch = Math.Round(v, 1); Edited(); }, Degrees);
            VizSlider(body, "StageFov", 15, 90, () => Stage.Fov, v => { Stage.Fov = Math.Round(v, 1); Edited(); }, Degrees, "StageFovTip");
            VizVector(body, "DirectorLookAt", -800, 800, Units, Xyz, new Func<double>[] { () => Stage.TargetX * 100, () => Stage.TargetY * 100, () => Stage.TargetZ * 100 },
                new Action<double>[] { v => { Stage.TargetX = v / 100; Edited(); }, v => { Stage.TargetY = v / 100; Edited(); }, v => { Stage.TargetZ = v / 100; Edited(); } }, step: 5, tipKey: "DirectorLookAtTip");
        });
        Section(host, "StageMoveTitle", false, body =>
        {
            VizSegments(body, null, new (StageCameraMove, object)[]
            {
                (StageCameraMove.Still, Loc.T("StageMoveStill")),
                (StageCameraMove.Sway, Loc.T("StageMoveSway")),
                (StageCameraMove.Orbit, Loc.T("StageMoveOrbit")),
                (StageCameraMove.Push, Loc.T("StageMovePush")),
                (StageCameraMove.Drift, Loc.T("StageMoveDrift")),
            }, 3, () => Stage.Move, v =>
            {
                Stage.Move = v;
                // Chosen to be seen.
                if (v != StageCameraMove.Still && !LoopsRun) ToggleLoops();
                Edited();
            });
            VizSlider(body, "StageMoveSpeed", 10, 300, () => Stage.MoveSpeed * 100, v => { Stage.MoveSpeed = v / 100; Edited(); }, Percent);
            VizSlider(body, "StageMoveAmount", 0, 100, () => Stage.MoveAmount * 100, v => { Stage.MoveAmount = v / 100; Edited(); }, Percent);
            VizSlider(body, "StageBeatPush", 0, 100, () => Stage.BeatPush * 100, v => { Stage.BeatPush = v / 100; Edited(); }, Percent, "StageBeatPushTip");
        });
        Section(host, SectionMotion, false, body => BuildLoopEditor(body, RowCamera, LoopOwner.Camera));
    }

    static readonly string[] Xyz = { "X", "Y", "Z" };

    // ------------------------------------------------------------------ settings

    void BuildSettingsTab(Panel host)
    {
        VizSegments(host, null, new (SettingsSection, object)[]
        {
            (SettingsSection.Quality, Loc.T("StageTabQuality")), (SettingsSection.Sound, Loc.T("SceneSoundTitle")), (SettingsSection.Ai, Loc.T("DirectorTabAi")),
        }, 3, () => _settingsSection, v =>
        {
            _settingsSection = v;
            Dispatcher.BeginInvoke(() => { RebuildLibrary(); DirectorLibraryScroll.ScrollToTop(); });
        });
        switch (_settingsSection)
        {
            case SettingsSection.Quality: BuildStageQuality(host); break;
            case SettingsSection.Sound: BuildSoundTab(host); break;
            default: BuildAiTab(host); break;
        }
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
        if (_directorTab == DirectorTab.Settings && _settingsSection == SettingsSection.Quality && !_qualityEditing)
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
        _dockHasKey = false;
        BuildNameBox(host, () => o.Name, name => o.Name = name);

        Section(host, "DirectorTransform", true, host =>
        {
            VizVector(host, "DirectorPosition", -800, 800, Units, Xyz, new Func<double>[] { () => o.X * 100, () => o.Y * 100, () => o.Z * 100 },
                new Action<double>[] { v => { o.X = v / 100; Edited(); }, v => { o.Y = v / 100; Edited(); }, v => { o.Z = v / 100; Edited(); } }, step: 5, tipKey: "StagePositionTip");
            VizVector(host, "DirectorRotation", -180, 180, Degrees, Xyz, new Func<double>[] { () => o.RotationX, () => o.RotationY, () => o.RotationZ },
                new Action<double>[] { v => { o.RotationX = Math.Round(v, 1); Edited(); }, v => { o.RotationY = Math.Round(v, 1); Edited(); }, v => { o.RotationZ = Math.Round(v, 1); Edited(); } }, perPixel: 0.5);
            if (o.Kind != StageKind.Lyrics)
                VizVector(host, "DirectorScale", 10, 400, Units, Xyz, new Func<double>[] { () => o.StretchX * 100, () => o.StretchY * 100, () => o.StretchZ * 100 },
                    new Action<double>[] { v => { o.StretchX = Math.Round(v, 1) / 100; Edited(); }, v => { o.StretchY = Math.Round(v, 1) / 100; Edited(); }, v => { o.StretchZ = Math.Round(v, 1) / 100; Edited(); } }, step: 5, perPixel: 0.5, tipKey: "StageStretchTip");
            VizSlider(host, "DirectorSize", 5, 600, () => o.Scale * 100, v => { o.Scale = v / 100; Edited(); }, Percent);
        });

        Section(host, o.Kind switch { StageKind.Lyrics => "StageLyrics", StageKind.Text => "SceneKindText", StageKind.Picture => "DirectorPicture", StageKind.Model => "StageModel", _ => "SceneKindShape" }, true, host =>
        {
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
                VizSlider(host, "StageLineGap", 0, 200, () => o.LineGap * 100, v => { o.LineGap = Math.Round(v, 1) / 100; Edited(); }, v => v.ToString("0.#", CultureInfo.CurrentCulture));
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
                VizSlider(host, "StageDepth", 2, 150, () => o.Depth * 100, v => { o.Depth = Math.Round(v, 1) / 100; Edited(); }, v => v.ToString("0.#", CultureInfo.CurrentCulture));
            if (sheet || o.Kind == StageKind.Shape && o.Shape is StageShape.Cube or StageShape.Star or StageShape.Heart or StageShape.Card or StageShape.Disc or StageShape.Cylinder)
                VizSlider(host, "StageBevel", 0, 100, () => o.Bevel * 100, v => { o.Bevel = Math.Round(v, 1) / 100; Edited(); }, Percent);

        });

        Section(host, "StageMaterial", true, host =>
        {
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

        });

        Section(host, SectionParts, false, host =>
        {
            BuildMoments(host, () => o.Moments, m => { o.Moments = m; Edited(); RebuildTimeline(); });
            if (o.Kind != StageKind.Lyrics)
                VizSegments(host, "StageClipEnter", Enum.GetValues<StageEnter>().Select(e => (e, (object)Loc.T("StageEnter" + e))).ToArray(), DockColumns, () => o.Enter, v => { o.Enter = v; Edited(); }, "StageClipEnterTip");
        });

        Section(host, SectionMotion, false, host =>
        {
            if (o.Kind != StageKind.Lyrics) BuildLoopEditor(host, o.Id, LoopOwner.Object);
            host.Children.Add(VizLabel("StageMotion"));
            static string PerSecond(double v) => v.ToString("0.#", CultureInfo.CurrentCulture) + "°/s";
            VizSlider(host, "StageSpinX", -180, 180, () => o.SpinX, v => { o.SpinX = Math.Round(v, 1); Edited(); }, PerSecond);
            VizSlider(host, "StageSpinY", -180, 180, () => o.SpinY, v => { o.SpinY = Math.Round(v, 1); Edited(); }, PerSecond);
            VizSlider(host, "StageSpinZ", -180, 180, () => o.SpinZ, v => { o.SpinZ = Math.Round(v, 1); Edited(); }, PerSecond);
            VizSlider(host, "StageSway", 0, 100, () => o.Sway * 100, v => { o.Sway = v / 100; Edited(); }, Percent);
            VizSlider(host, "StageBob", 0, 100, () => o.Bob * 100, v => { o.Bob = v / 100; Edited(); }, Percent);
        });
        Section(host, "SceneSectionReactions", false, host => BuildReactions(host, o.Reactions, StageReactionTargets, Edited));
        BuildElementActions(host, o.Kind == StageKind.Lyrics ? null : () => DuplicateStageObject(o.Id), () => DeleteStageObject(o.Id));
    }
}
