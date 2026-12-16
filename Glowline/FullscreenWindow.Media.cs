using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Rendering.Stage;
using Glowline.Services;

namespace Glowline;

// The user's own files in the Director: pictures, as flat layers or as solid things on the stage, and 3D models.
// Everything imported stays in the Files tab, ready to be used again in any design.
public partial class FullscreenWindow
{
    enum ImportAs { Flat, Solid, Model }

    const string PictureFilter = "*.png;*.jpg;*.jpeg;*.webp;*.gif";
    const string ModelFilter = "*.glb;*.gltf;*.obj;*.stl";
    // More would only make the tab slow; the newest are the ones that get used.
    const int MediaShown = 60;

    static string ModelProblemText(ModelProblem problem) => Loc.T("ModelProblem" + problem);

    async Task PickFilesAsync(ImportAs how)
    {
        var filter = how switch
        {
            ImportAs.Model => $"{Loc.T("StageModel")} (GLB, glTF, OBJ, STL)|{ModelFilter}",
            ImportAs.Solid => $"{Loc.T("StagePicture")}|{PictureFilter}",
            _ => $"{Loc.T("DirectorTabMedia")}|{PictureFilter};{ModelFilter}",
        };
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, Title = Loc.T("MediaImport"), Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        await ImportFilesAsync(dialog.FileNames, how == ImportAs.Model ? ImportAs.Solid : how);
        Activate();
    }

    /// <summary>Brings files into the design. A model is always solid; a picture is what <paramref name="how"/> says.</summary>
    async Task ImportFilesAsync(IEnumerable<string> files, ImportAs how)
    {
        foreach (var file in files)
        {
            if (ModelReader.IsModel(file)) await AddStageModelAsync(file);
            else if (VisualizerMediaStore.KindForFile(file) is not (VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif)) continue;
            else if (how == ImportAs.Flat) await AddSceneImageAsync(file);
            else await AddStagePictureAsync(file);
        }
        if (_directorTab == DirectorTab.Media) RebuildLibrary();
    }

    static string NameOf(string path) => Security.TextSafety.Clean(Path.GetFileNameWithoutExtension(path), SceneLimits.MaxNameLength);

    internal async Task<bool> AddStagePictureAsync(string path)
    {
        if (await StorePictureAsync(path) is not { } asset) return false;
        return AddStagePicture(asset, NameOf(path)) is not null;
    }

    async Task<string?> StorePictureAsync(string path)
    {
        try
        {
            if (VisualizerMediaStore.KindForFile(path) is not (VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif) || Path.GetExtension(path).Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("SceneImageUnsupported"));
            return await VisualizerMediaStore.ImportFileAsync(path);
        }
        catch (Exception ex)
        {
            ImportFailed(path, ex);
            return null;
        }
    }

    StageObject? AddStagePicture(string asset, string name) =>
        // A cut-out is a panel until its picture turns out to have see-through parts, so it is always the right choice.
        PlaceStageObject(new StageObject { Kind = StageKind.Picture, Asset = asset, PictureStyle = StagePictureStyle.Cutout, Color = "#F4F4F8", Depth = 0.1, Roughness = 0.4, Glow = 0.25, RotationY = -16 }, "StagePicture", name);

    internal async Task<bool> AddStageModelAsync(string path)
    {
        Mouse.OverrideCursor = App.SnapshotMode ? null : Cursors.Wait;
        try
        {
            var asset = await VisualizerMediaStore.ImportModelAsync(path, new ModelPictures());
            Log.Write($"3D model: imported {Path.GetExtension(path)} as {asset}");
            return AddStageModel(asset, NameOf(path)) is not null;
        }
        catch (Exception ex)
        {
            ImportFailed(path, ex);
            return false;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    StageObject? AddStageModel(string asset, string name)
    {
        var others = Stage.Objects.Where(o => o.Kind == StageKind.Model).Select(o => o.Asset).Distinct().ToList();
        if (others.Count >= StageLimits.MaxModels && !others.Contains(asset))
        {
            if (!App.SnapshotMode) MessageBox.Show(this, Loc.F("ModelLimitReached", StageLimits.MaxModels), Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        return PlaceStageObject(new StageObject { Kind = StageKind.Model, Asset = asset, RotationY = 20, Scale = 1.3 }, "StageModel", name);
    }

    void ImportFailed(string path, Exception ex)
    {
        Log.Write($"import '{Path.GetExtension(path)}': {ex.Message}");
        if (App.SnapshotMode) return;
        Mouse.OverrideCursor = null;
        var why = ex is ModelException model ? ModelProblemText(model.Problem) : ex.Message;
        MessageBox.Show(this, Path.GetFileName(path) + "\n\n" + why, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ------------------------------------------------------------------ the Files tab

    void BuildMediaTab(Panel host)
    {
        host.Children.Add(VizHint("MediaHint"));
        var import = new Button { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("SettingsPrimaryAction") };
        var words = new StackPanel { Orientation = Orientation.Horizontal };
        words.Children.Add(new TextBlock { Text = "", FontFamily = IconFontFamily, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        words.Children.Add(new TextBlock { Text = Loc.T("MediaImport"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        import.Content = words;
        import.Click += (_, __) => _ = PickFilesAsync(ImportAs.Flat);
        host.Children.Add(import);
        host.Children.Add(VizHint("MediaFormats"));

        var (pictures, models) = (new List<FileInfo>(), new List<FileInfo>());
        try
        {
            var folder = new DirectoryInfo(VisualizerMediaStore.Directory);
            if (folder.Exists)
                foreach (var file in folder.EnumerateFiles().OrderByDescending(f => f.LastWriteTimeUtc))
                {
                    if (VisualizerMediaStore.SanitizeModelName(file.Name).Length > 0) models.Add(file);
                    else if (VisualizerMediaStore.KindForFile(file.Name) is VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif && !file.Extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase)) pictures.Add(file);
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("media list: " + ex.Message);
        }
        if (pictures.Count + models.Count == 0)
        {
            host.Children.Add(VizHint("MediaEmpty"));
            return;
        }
        void Group(string title, List<FileInfo> files, Func<FileInfo, FrameworkElement> card)
        {
            if (files.Count == 0) return;
            host.Children.Add(DockHeading(title));
            var grid = TileGrid();
            foreach (var file in files.Take(MediaShown)) grid.Children.Add(card(file));
            host.Children.Add(grid);
        }
        Group("MediaModels", models, file => MediaCard(file.Name, ModelThumbAsync, ("3D", "MediaUse3D", () => AddStageModel(file.Name, ""))));
        Group("MediaPictures", pictures, file => MediaCard(file.Name, PictureThumbAsync,
            ("2D", "MediaUse2D", () => _ = AddStoredImageAsync(file.Name)), ("3D", "MediaUse3D", () => AddStagePicture(file.Name, ""))));
    }

    /// <summary>One file: its picture and what it can become. A click on the picture does the first thing.</summary>
    Border MediaCard(string asset, Func<string, Task<BitmapSource?>> thumb, params (string Text, string TipKey, Action Click)[] uses)
    {
        var picture = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(4) };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        _ = ShowThumbAsync(picture, thumb, asset);
        var stage = new Border { Height = 72, Child = picture, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Loc.T(uses[0].TipKey) };
        stage.MouseLeftButtonUp += (_, e) => { uses[0].Click(); e.Handled = true; };
        var buttons = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(4, 0, 0, 4) };
        foreach (var (text, tip, click) in uses)
        {
            var button = new Button { Content = text, ToolTip = Loc.T(tip), Padding = new Thickness(0, 3, 0, 4), Margin = new Thickness(0, 0, 4, 0), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Style = (Style)FindResource("SettingsAction") };
            button.Click += (_, __) => click();
            buttons.Children.Add(button);
        }
        var stack = new StackPanel();
        stack.Children.Add(stage);
        stack.Children.Add(buttons);
        var card = new Border { Child = stack, Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.CornerRadiusProperty, "UiRadiusSegment");
        card.SetResourceReference(Border.BackgroundProperty, "SettingsGlassFill");
        card.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");
        return card;
    }

    static async Task ShowThumbAsync(Image picture, Func<string, Task<BitmapSource?>> thumb, string asset)
    {
        try { picture.Source = await thumb(asset); }
        catch (Exception ex) { Log.Write("media thumbnail: " + ex.Message); }
    }

    static Task<BitmapSource?> PictureThumbAsync(string asset) => Task.Run<BitmapSource?>(() =>
    {
        if (VisualizerMediaStore.Resolve(asset) is not { } path) return null;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelHeight = 144;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    });

    static readonly SemaphoreSlim ThumbGate = new(1);

    /// <summary>A picture of a model. It is drawn once and kept next to it, so the 3D engine is not needed to show the list again.</summary>
    static async Task<BitmapSource?> ModelThumbAsync(string asset)
    {
        if (VisualizerMediaStore.ResolveModel(asset) is not { } path) return null;
        var kept = Path.ChangeExtension(path, ".thumb");
        await ThumbGate.WaitAsync();
        try
        {
            return await Task.Run<BitmapSource?>(async () =>
            {
                if (File.Exists(kept) && DecodePreview(File.ReadAllBytes(kept)) is { } known) return known;
                const int width = 240, height = 144;
                var stage = new Stage3D { Distance = 6.2, Pitch = 14, Move = StageCameraMove.Still };
                stage.Objects.Add(new StageObject { Kind = StageKind.Model, Asset = asset, RotationY = 28, Scale = 1.75 });
                using var files = StageAssets.Pin(stage);
                await StageAssets.LoadAsync(stage);
                if (StageItemFor(stage.Objects[0], "", new FontFamily("Segoe UI"), StageMath.World(stage.Objects[0], LayerPose.Neutral, 0, still: true), LoopPose.Rest, 0, 1) is not { } item) return null;
                using var renderer = new StageRenderer(StageQualityService.NoCard);
                renderer.Resize(width, height, new StageSettings { Resolution = 1, Antialiasing = 4, Shadows = 1024, Glow = true }, shared: false);
                renderer.Render(stage, StageMath.Camera(stage, (double)width / height, 0, 0, still: true), new[] { item });
                var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, renderer.Read(), width * 4);
                picture.Freeze();
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
                using (var file = File.Create(kept)) png.Save(file);
                return picture;
            });
        }
        finally
        {
            ThumbGate.Release();
        }
    }

    async Task AddStoredImageAsync(string asset)
    {
        var aspect = await Task.Run(() =>
        {
            try
            {
                using var file = File.OpenRead(VisualizerMediaStore.Resolve(asset)!);
                var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                return Math.Clamp((double)frame.PixelWidth / Math.Max(1, frame.PixelHeight), 0.1, 10);
            }
            catch (Exception ex)
            {
                Log.Write("scene picture size: " + ex.Message);
                return 1;
            }
        });
        AddSceneLayer(SceneLayerKind.Image, asset, aspect);
    }

    // ------------------------------------------------------------------ inspector

    Button WideButton(string key, Action click)
    {
        var button = new Button { Content = Loc.T(key), Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10, 6, 10, 7), FontSize = 12, Style = (Style)FindResource("SettingsAction") };
        button.Click += (_, __) => click();
        return button;
    }

    async Task ReplaceStagePictureAsync(StageObject o)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = $"{Loc.T("StagePicture")}|{PictureFilter}", Title = Loc.T("SceneReplacePicture") };
        if (dialog.ShowDialog(this) == true && await StorePictureAsync(dialog.FileName) is { } asset)
        {
            (o.Asset, o.Cover) = (asset, false);
            StageEdited();
        }
        Activate();
        RebuildDock();
    }

    async Task ReplaceStageModelAsync(StageObject o)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = $"{Loc.T("StageModel")} (GLB, glTF, OBJ, STL)|{ModelFilter}", Title = Loc.T("ModelReplace") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            o.Asset = await VisualizerMediaStore.ImportModelAsync(dialog.FileName, new ModelPictures());
            StageEdited();
        }
        catch (Exception ex)
        {
            ImportFailed(dialog.FileName, ex);
        }
        Activate();
        RebuildDock();
    }

    void BuildStagePicture(Panel host, StageObject o)
    {
        void Edited() => StageEdited();
        host.Children.Add(WideButton("SceneReplacePicture", () => _ = ReplaceStagePictureAsync(o)));
        if (o.Asset.Length > 0) host.Children.Add(WideButton("StageUseCover", () => { o.Asset = ""; Edited(); RebuildDock(); }));
        VizSegments(host, "StagePictureBody", new (StagePictureStyle, object)[]
        {
            (StagePictureStyle.Panel, Loc.T("StagePicturePanel")), (StagePictureStyle.Cutout, Loc.T("StagePictureCutout")), (StagePictureStyle.Clear, Loc.T("StagePictureClear")),
        }, DockColumns, () => o.PictureStyle, v =>
        {
            o.PictureStyle = v;
            Edited();
            Dispatcher.BeginInvoke(RebuildDock);
        }, "StagePictureBodyTip");
        var outlined = o.PictureStyle == StagePictureStyle.Cutout && o.Asset.Length > 0 && (!StageAssets.IsReady(o) || StageAssets.Picture(o.Asset) is { SeeThrough: true });
        if (o.PictureStyle == StagePictureStyle.Cutout && !outlined) host.Children.Add(VizHint("StagePictureSolid"));
        if (!outlined) VizSlider(host, "SceneCorners", 0, 50, () => o.Corner * 100, v => { o.Corner = Math.Round(v) / 100; Edited(); }, Percent);
    }

    void BuildStageModel(Panel host, StageObject o)
    {
        var loaded = StageAssets.IsReady(o) ? StageAssets.Model(o.Asset) : null;
        var about = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        about.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        about.Text = loaded is not null ? Loc.F("ModelAbout", loaded.Triangles.ToString("N0", CultureInfo.CurrentCulture), loaded.Mesh.Parts.Count, loaded.Pictures.Count)
            : Loc.T(StageAssets.IsReady(o) ? "ModelProblemMissingFile" : "ModelOpening");
        host.Children.Add(about);
        host.Children.Add(WideButton("ModelReplace", () => _ = ReplaceStageModelAsync(o)));
        VizSwitch(host, "ModelOwnLook", () => o.OwnLook, v =>
        {
            o.OwnLook = v;
            StageEdited();
            Dispatcher.BeginInvoke(RebuildDock);
        }, "ModelOwnLookTip");
    }

    /// <summary>What covers a shape: its color, the song's cover or a picture of the user.</summary>
    void BuildStageSkin(Panel host, StageObject o)
    {
        VizSegments(host, "StageSkin", new (int, object)[] { (0, Loc.T("StageSkinColor")), (1, Loc.T("StageSkinCover")), (2, Loc.T("StageSkinPicture")) }, 3,
            () => o.Asset.Length > 0 ? 2 : o.Cover ? 1 : 0, v =>
            {
                if (v == 2)
                {
                    _ = ReplaceStagePictureAsync(o);
                    return;
                }
                (o.Asset, o.Cover) = ("", v == 1);
                StageEdited();
            });
    }
}
