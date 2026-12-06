using System;
using System.Collections.Generic;
using System.IO;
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

// Visualizer lyrics style (font, verse transition) and the library of saved visualizers.
public partial class FullscreenWindow
{
    // Fonts offered for the visualizer lyrics. "" keeps the design's own font.
    // Every one ships with Windows 10 and 11; a missing one falls back to Segoe UI.
    static readonly (string Family, string Label)[] VisualizerFontChoices =
    {
        ("", ""),
        ("Segoe UI Variable Display", "Segoe"),
        ("Bahnschrift", "Bahnschrift"),
        ("Georgia", "Georgia"),
        ("Palatino Linotype", "Palatino"),
        ("Cascadia Mono, Consolas", "Cascadia"),
        ("Ink Free", "Ink Free"),
        ("Impact", "Impact"),
    };

    const int PreviewWidth = 384;

    readonly VisualizerLibraryService _visualizerLibrary = new();
    bool _visualizerLibraryBusy;

    // ------------------------------------------------------------------
    // Lyrics font and verse transition

    void WireVisualizerStyleOptions()
    {
        foreach (var (family, label) in VisualizerFontChoices)
        {
            var chip = new Button
            {
                Content = family.Length == 0 ? Loc.T("VisualizerFontDesign") : label,
                FontFamily = new FontFamily(family.Length == 0 ? "Segoe UI Variable Display, Segoe UI" : family + ", Segoe UI"),
                FontSize = 13,
                Padding = new Thickness(10, 4, 10, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Tag = family,
                Style = (Style)FindResource("SettingsAction"),
            };
            chip.Click += (_, __) =>
            {
                if (_loadingVisualizerMenu) return;
                Visualizer.LyricsFont = family;
                ApplyVisualizerCreditsStyle();
                ApplyTextStyle(force: true);
                LayoutVisualizer();
                PersistVisualizer();
                LoadVisualizerStyleOptions();
            };
            VisualizerFonts.Children.Add(chip);
        }

        void Verse(RadioButton button, VisualizerVerseTransition kind) =>
            button.Checked += (_, __) =>
            {
                if (_loadingVisualizerMenu) return;
                Visualizer.VerseTransition = kind;
                PersistVisualizer();
                // Plays the new transition once so the choice is visible right away.
                AnimateVerseTransition();
            };
        Verse(VisualizerVerseFade, VisualizerVerseTransition.Fade);
        Verse(VisualizerVerseSlide, VisualizerVerseTransition.Slide);
        Verse(VisualizerVerseRise, VisualizerVerseTransition.Rise);
        Verse(VisualizerVerseScale, VisualizerVerseTransition.Scale);
        Verse(VisualizerVerseBlur, VisualizerVerseTransition.Blur);
        Verse(VisualizerVerseNone, VisualizerVerseTransition.None);
    }

    void LoadVisualizerStyleOptions()
    {
        var v = Visualizer;
        foreach (var child in VisualizerFonts.Children)
        {
            if (child is not Button chip) continue;
            var selected = string.Equals((string)chip.Tag, v.LyricsFont, StringComparison.OrdinalIgnoreCase);
            chip.BorderThickness = new Thickness(selected ? 2 : 1);
            chip.BorderBrush = selected
                ? (Brush)FindResource("SettingsInk")
                : (Brush)FindResource("SettingsGlassBorder");
        }
        VisualizerVerseFade.IsChecked = v.VerseTransition == VisualizerVerseTransition.Fade;
        VisualizerVerseSlide.IsChecked = v.VerseTransition == VisualizerVerseTransition.Slide;
        VisualizerVerseRise.IsChecked = v.VerseTransition == VisualizerVerseTransition.Rise;
        VisualizerVerseScale.IsChecked = v.VerseTransition == VisualizerVerseTransition.Scale;
        VisualizerVerseBlur.IsChecked = v.VerseTransition == VisualizerVerseTransition.Blur;
        VisualizerVerseNone.IsChecked = v.VerseTransition == VisualizerVerseTransition.None;
    }

    // ------------------------------------------------------------------
    // Library

    void WireVisualizerLibrary()
    {
        VisualizerLibraryButton.Click += (_, __) =>
        {
            if (_visualizerMenu == VisualizerMenuKind.Library) CloseVisualizerMenu();
            else OpenVisualizerMenu(VisualizerMenuKind.Library, VisualizerEditBar);
        };
        VisualizerLibrarySaveButton.Click += async (_, __) => await SaveVisualizerToLibraryAsync();
        VisualizerLibraryName.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SaveVisualizerToLibraryAsync();
        };
    }

    async Task RefreshVisualizerLibraryAsync()
    {
        if (string.IsNullOrWhiteSpace(VisualizerLibraryName.Text))
            VisualizerLibraryName.Text = SuggestVisualizerName();
        IReadOnlyList<VisualizerLibraryEntry> entries;
        try
        {
            entries = await _visualizerLibrary.ListAsync();
        }
        catch (Exception ex)
        {
            Log.Write("visualizer library list: " + ex.Message);
            entries = Array.Empty<VisualizerLibraryEntry>();
        }

        VisualizerLibraryItems.Children.Clear();
        foreach (var entry in entries) VisualizerLibraryItems.Children.Add(CreateLibraryCard(entry));
        VisualizerLibraryEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    string SuggestVisualizerName()
    {
        var count = VisualizerLibraryItems.Children.Count;
        try
        {
            if (Directory.Exists(_visualizerLibrary.LibraryDirectory))
                count = Directory.GetFiles(_visualizerLibrary.LibraryDirectory, "*.glow").Length;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return $"Visualizer {count + 1}";
    }

    FrameworkElement CreateLibraryCard(VisualizerLibraryEntry entry)
    {
        const double cardWidth = 126;
        var thumb = new Border
        {
            Width = cardWidth,
            Height = Math.Round(cardWidth * 9 / 16),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x18)),
            BorderBrush = (Brush)FindResource("SettingsGlassBorder"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
        };
        if (DecodePreview(entry.PreviewPng) is { } preview)
            thumb.Background = new ImageBrush(preview) { Stretch = Stretch.UniformToFill };

        var delete = new Button
        {
            Content = "✕",
            FontSize = 10,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 4, 0),
            ToolTip = Loc.T("VisualizerLibraryDelete"),
            Style = (Style)FindResource("SettingsAction"),
            Visibility = Visibility.Hidden,
        };
        delete.Click += async (_, e) =>
        {
            e.Handled = true;
            await DeleteVisualizerFromLibraryAsync(entry);
        };

        var name = new TextBlock
        {
            Text = entry.Name,
            FontSize = 11.5,
            Margin = new Thickness(2, 5, 2, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = cardWidth,
        };

        var stack = new StackPanel();
        stack.Children.Add(new Grid { Children = { thumb, delete } });
        stack.Children.Add(name);

        var card = new Button
        {
            Content = stack,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 10, 10),
            Cursor = Cursors.Hand,
            ToolTip = Loc.T("VisualizerLibraryApply"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Template = CreatePlainButtonTemplate(),
        };
        card.MouseEnter += (_, __) => delete.Visibility = Visibility.Visible;
        card.MouseLeave += (_, __) => delete.Visibility = Visibility.Hidden;
        card.Click += async (_, __) => await ApplyVisualizerFromLibraryAsync(entry);
        return card;
    }

    static ControlTemplate CreatePlainButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = presenter;
        return template;
    }

    static BitmapSource? DecodePreview(byte[]? png)
    {
        if (png is not { Length: > 0 }) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = PreviewWidth / 2 * 2;
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException)
        {
            return null;
        }
    }

    async Task SaveVisualizerToLibraryAsync()
    {
        if (_visualizerLibraryBusy) return;
        _visualizerLibraryBusy = true;
        VisualizerLibrarySaveButton.IsEnabled = false;
        try
        {
            var preview = CaptureVisualizerPreview();
            var name = VisualizerLibraryService.CleanName(VisualizerLibraryName.Text);
            await _visualizerLibrary.SaveAsync(name, Visualizer, preview);
            Log.Write($"visualizer library: saved '{name}' preview={(preview?.Length ?? 0)} bytes");
            VisualizerLibraryName.Text = "";
            await RefreshVisualizerLibraryAsync();
        }
        catch (Exception ex)
        {
            Log.Write("visualizer library save: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            VisualizerLibrarySaveButton.IsEnabled = true;
            _visualizerLibraryBusy = false;
        }
    }

    async Task ApplyVisualizerFromLibraryAsync(VisualizerLibraryEntry entry)
    {
        if (_visualizerLibraryBusy) return;
        _visualizerLibraryBusy = true;
        try
        {
            var saved = await _visualizerLibrary.LoadAsync(entry.Id);
            Visualizer.CopyFrom(saved);
            Visualizer.Enabled = true;
            Log.Write($"visualizer library: applied '{entry.Name}' ({Visualizer.BackgroundKind})");
            _visualizerCreditsText = "";
            OnVisualizerEdited(reloadBackground: true);
            ApplyTextStyle(force: true);
            LoadVisualizerMenu();
        }
        catch (Exception ex)
        {
            Log.Write("visualizer library apply: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _visualizerLibraryBusy = false;
        }
    }

    async Task DeleteVisualizerFromLibraryAsync(VisualizerLibraryEntry entry)
    {
        var answer = MessageBox.Show(this,
            string.Format(Loc.T("VisualizerLibraryDeleteConfirm"), entry.Name),
            Loc.T("VisualizerLibrary"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            await _visualizerLibrary.DeleteAsync(entry.Id);
        }
        catch (Exception ex)
        {
            Log.Write("visualizer library delete: " + ex.Message);
        }
        await RefreshVisualizerLibraryAsync();
    }

    /// <summary>A small PNG of the visualizer as it looks now, without the editing tools.</summary>
    byte[]? CaptureVisualizerPreview()
    {
        var w = VisualizerLayer.ActualWidth;
        var h = VisualizerLayer.ActualHeight;
        if (w < 2 || h < 2) return null;

        var hidden = new List<(UIElement Element, Visibility Was)>();
        void Hide(UIElement element)
        {
            hidden.Add((element, element.Visibility));
            if (element.Visibility == Visibility.Visible) element.Visibility = Visibility.Hidden;
        }
        Hide(VisualizerMenu);
        Hide(VisualizerEditBar);
        Hide(VisualizerLyricsHandle);
        Hide(VisualizerCreditsHandle);
        try
        {
            VisualizerLayer.UpdateLayout();
            var pw = PreviewWidth;
            var ph = (int)Math.Round(PreviewWidth * h / w);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(VisualizerLayer) { Stretch = Stretch.Fill }, null, new Rect(0, 0, pw, ph));
            }
            var bitmap = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception ex)
        {
            Log.Write("visualizer preview: " + ex.Message);
            return null;
        }
        finally
        {
            foreach (var (element, was) in hidden) element.Visibility = was;
        }
    }

    // QA hooks
    internal Task DebugSaveVisualizerAsync(string name)
    {
        VisualizerLibraryName.Text = name;
        return SaveVisualizerToLibraryAsync();
    }

    internal async Task<int> DebugApplyFirstLibraryVisualizerAsync()
    {
        var entries = await _visualizerLibrary.ListAsync();
        if (entries.Count == 0) return 0;
        await ApplyVisualizerFromLibraryAsync(entries[^1]);
        return entries.Count;
    }
}
