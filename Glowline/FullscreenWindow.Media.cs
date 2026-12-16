using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The user's own pictures in the Director. Everything imported stays in the Files tab, ready to be used again in any design.
public partial class FullscreenWindow
{
    const string PictureFilter = "*.png;*.jpg;*.jpeg;*.webp;*.gif";
    // More would only make the tab slow; the newest are the ones that get used.
    const int MediaShown = 60;

    /// <summary>A file that can be an element of the design.</summary>
    static bool IsPicture(string file) =>
        VisualizerMediaStore.KindForFile(file) is VisualizerBackgroundKind.Image or VisualizerBackgroundKind.Gif && !Path.GetExtension(file).Equals(".bmp", StringComparison.OrdinalIgnoreCase);

    async Task PickPicturesAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = $"{Loc.T("DirectorTabMedia")}|{PictureFilter}", Title = Loc.T("MediaImport"), Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        await ImportPicturesAsync(dialog.FileNames);
        Activate();
    }

    async Task ImportPicturesAsync(IEnumerable<string> files)
    {
        foreach (var file in files.Where(IsPicture)) await AddSceneImageAsync(file);
        if (_directorTab == DirectorTab.Media) RebuildLibrary();
    }

    // ------------------------------------------------------------------ the Files tab

    void BuildMediaTab(Panel host)
    {
        host.Children.Add(VizHint("MediaHint"));
        var import = new Button { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("SettingsPrimaryAction") };
        var words = new StackPanel { Orientation = Orientation.Horizontal };
        words.Children.Add(new TextBlock { Text = "", FontFamily = IconFontFamily, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        words.Children.Add(new TextBlock { Text = Loc.T("MediaImport"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        import.Content = words;
        import.Click += (_, __) => _ = PickPicturesAsync();
        host.Children.Add(import);
        host.Children.Add(VizHint("MediaFormats"));

        var pictures = new List<FileInfo>();
        try
        {
            var folder = new DirectoryInfo(VisualizerMediaStore.Directory);
            if (folder.Exists) pictures.AddRange(folder.EnumerateFiles().Where(f => IsPicture(f.Name)).OrderByDescending(f => f.LastWriteTimeUtc).Take(MediaShown));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("media list: " + ex.Message);
        }
        if (pictures.Count == 0)
        {
            host.Children.Add(VizHint("MediaEmpty"));
            return;
        }
        host.Children.Add(DockHeading("MediaPictures"));
        host.Children.Add(VizHint("MediaUse"));
        var grid = TileGrid();
        foreach (var file in pictures) grid.Children.Add(MediaCard(file));
        host.Children.Add(grid);
    }

    /// <summary>One picture of the user: a click adds it to the design, and it can be the background too.</summary>
    Border MediaCard(FileInfo file)
    {
        var picture = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(4) };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        _ = ShowThumbAsync(picture, file.Name);
        var top = new Border { Height = 72, Child = picture, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Loc.T("MediaAddTip") };
        top.MouseLeftButtonUp += (_, e) => { _ = AddStoredImageAsync(file.Name); e.Handled = true; };
        var back = new Button { Content = Loc.T("MediaBackground"), ToolTip = Loc.T("MediaBackgroundTip"), Padding = new Thickness(6, 3, 6, 4), Margin = new Thickness(4, 0, 4, 4), FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("SettingsAction") };
        back.Click += (_, __) => _ = SetVisualizerBackgroundFileAsync(file.FullName);
        var card = new Border { Child = new StackPanel { Children = { top, back } }, Margin = new Thickness(0, 0, 6, 6), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.CornerRadiusProperty, "UiRadiusSegment");
        card.SetResourceReference(Border.BackgroundProperty, "SettingsGlassFill");
        card.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");
        return card;
    }

    static async Task ShowThumbAsync(Image picture, string asset)
    {
        try
        {
            picture.Source = await Task.Run(() =>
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
        }
        catch (Exception ex)
        {
            Log.Write("media thumbnail: " + ex.Message);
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

    Button WideButton(string key, Action click)
    {
        var button = new Button { Content = Loc.T(key), Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10, 6, 10, 7), FontSize = 12, Style = (Style)FindResource("SettingsAction") };
        button.Click += (_, __) => click();
        return button;
    }
}
