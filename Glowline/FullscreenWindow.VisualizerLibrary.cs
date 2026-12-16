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
                SetVisualizerFont(family, "");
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
            var selected = v.LyricsFontFile.Length == 0 &&
                           string.Equals((string)chip.Tag, v.LyricsFont, StringComparison.OrdinalIgnoreCase);
            chip.BorderThickness = new Thickness(selected ? 2 : 1);
            chip.BorderBrush = selected
                ? (Brush)FindResource("SettingsInk")
                : (Brush)FindResource("SettingsGlassBorder");
        }
        // A font from the full list or from a file has no chip: name it under the chips.
        var known = v.LyricsFontFile.Length == 0 && VisualizerFontChoices.Any(c =>
            string.Equals(c.Family, v.LyricsFont, StringComparison.OrdinalIgnoreCase));
        VisualizerFontCurrent.Text = known ? "" : string.Format(
            Loc.T(v.LyricsFontFile.Length > 0 ? "VisualizerFontFromFile" : "VisualizerFontCurrent"), v.LyricsFont);
        VisualizerFontCurrent.Visibility = known ? Visibility.Collapsed : Visibility.Visible;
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
        VisualizerLibrarySaveButton.Click += async (_, __) => await SaveVisualizerToLibraryAsync();
        VisualizerLibraryImportButton.Click += async (_, __) => await PickGlowFilesAsync();
        VisualizerLibraryExportButton.Click += async (_, __) => await ExportCurrentVisualizerAsync();
        foreach (var template in VisualizerTemplates.All)
            VisualizerTemplateItems.Children.Add(CreateTemplateCard(template));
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

        if (OpenDesign.Id.Length > 0 && entries.FirstOrDefault(e => e.Id == OpenDesign.Id) is { } open && open.Name != OpenDesign.Name)
        {
            OpenDesign.Name = open.Name;
            UpdateDirectorSong();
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
        return Loc.F("DesignNameNumber", count + 1);
    }

    /// <summary>A built-in template: a small drawn sample of its look; a click puts it on screen.</summary>
    FrameworkElement CreateTemplateCard(VisualizerTemplate template)
    {
        const double cardWidth = 126;
        var look = template.Create();
        var title = Loc.T("VisualizerTemplate" + template.Id);
        Brush background = VisualizerMediaStore.IsHexColor(look.BackgroundColor2)
            ? new LinearGradientBrush(ParseColor(look.BackgroundColor), ParseColor(look.BackgroundColor2), 20)
            : new SolidColorBrush(ParseColor(look.BackgroundColor));
        var sample = new TextBlock
        {
            Text = look.LyricsCase switch
            {
                VisualizerTextCase.Upper => "LYRICS",
                VisualizerTextCase.Lower => "lyrics",
                _ => "Lyrics",
            },
            FontFamily = new FontFamily(look.LyricsFont.Length > 0 ? look.LyricsFont : "Segoe UI"),
            FontSize = 22,
            Foreground = new SolidColorBrush(ParseColor(look.LyricsColor)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 1),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform((look.LyricsMirrorX ? -1 : 1) * look.LyricsCondense, 1),
        };
        if (look.LyricsHighlightStyle == LyricsHighlightStyle.Marker)
            sample.Background = new SolidColorBrush(ParseColor(look.LyricsMarkerColor));
        var thumb = new Border
        {
            Width = cardWidth,
            Height = Math.Round(cardWidth * 9 / 16),
            CornerRadius = new CornerRadius(8),
            Background = background,
            BorderBrush = (Brush)FindResource("SettingsGlassBorder"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = sample,
        };
        var card = new StackPanel { Width = cardWidth, Margin = new Thickness(0, 0, 8, 8) };
        card.Children.Add(thumb);
        card.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            Margin = new Thickness(2, 4, 2, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)FindResource("SettingsInk"),
        });
        var button = new Button
        {
            Content = card,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = Loc.F("VisualizerTemplateApply", title),
            Template = CreatePlainButtonTemplate(),
        };
        button.Click += async (_, __) => await ApplyVisualizerTemplate(template);
        return button;
    }

    async Task ApplyVisualizerTemplate(VisualizerTemplate template)
    {
        if (_visualizerLibraryBusy || !await LeaveDesignAsync()) return;
        RecordVisualizerUndo();
        var wasEnabled = Visualizer.Enabled;
        Visualizer.CopyFrom(template.Create());
        Visualizer.Enabled = true;
        // A template starts a design of its own: it is never saved over the one that was open.
        _openDesign = new DesignFile();
        SetActiveDesignId("");
        if (!wasEnabled) OnDesignChanged();
        Log.Write($"visualizer template: applied '{template.Id}'");
        ReapplyWholeVisualizer();
    }

    /// <summary>The mark of a design with 3D, over its picture. It stays readable on any picture.</summary>
    static Border Badge3D() => new()
    {
        Child = new TextBlock { Text = "3D", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White },
        Background = new SolidColorBrush(Color.FromArgb(0xC4, 0x0C, 0x0C, 0x12)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 1, 5, 2), Margin = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
        ToolTip = Loc.T("Design3DTip"),
    };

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
            Content = "",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 9,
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
        var more = new Button
        {
            Content = "",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 11,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 30, 0),
            ToolTip = Loc.T("VisualizerLibraryMore"),
            Style = (Style)FindResource("SettingsAction"),
            Visibility = Visibility.Hidden,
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
        var picture = new Grid { Children = { thumb, more, delete } };
        if (entry.Has3D) picture.Children.Add(Badge3D());
        stack.Children.Add(picture);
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
        card.MouseEnter += (_, __) => delete.Visibility = more.Visibility = Visibility.Visible;
        card.MouseLeave += (_, __) => delete.Visibility = more.Visibility = Visibility.Hidden;
        card.Click += async (_, __) => await ApplyVisualizerFromLibraryAsync(entry);
        card.ContextMenu = CreateLibraryCardMenu(entry, stack, name);
        more.Click += (_, e) =>
        {
            e.Handled = true;
            card.ContextMenu.PlacementTarget = more;
            card.ContextMenu.IsOpen = true;
        };
        return card;
    }

    ContextMenu CreateLibraryCardMenu(VisualizerLibraryEntry entry, StackPanel card, TextBlock name)
    {
        var menu = new ContextMenu();
        MenuItem Item(string key, Func<Task> action)
        {
            var item = new MenuItem { Header = Loc.T(key) };
            item.Click += async (_, __) => await action();
            menu.Items.Add(item);
            return item;
        }
        Item("VisualizerLibraryApply", () => ApplyVisualizerFromLibraryAsync(entry));
        Item("VisualizerLibraryRename", () =>
        {
            BeginRenameLibraryCard(entry, card, name);
            return Task.CompletedTask;
        });
        Item("VisualizerLibraryDuplicate", () => RunLibraryActionAsync(() =>
            _visualizerLibrary.DuplicateAsync(entry.Id, VisualizerLibraryService.CleanName(
                string.Format(Loc.T("VisualizerLibraryCopyName"), entry.Name)))));
        Item("VisualizerLibraryReplace", () => RunLibraryActionAsync(async () =>
        {
            var json = VisualizerJson(Visualizer);
            await _visualizerLibrary.ReplaceAsync(entry.Id, Visualizer, CaptureVisualizerPreview());
            if (entry.Id == OpenDesign.Id) OpenDesign.Saved = json;
            UpdateDirectorSong();
        }));
        Item("VisualizerLibraryExportOne", () => ExportLibraryEntryAsync(entry));
        menu.Items.Add(new Separator());
        Item("VisualizerLibraryDelete", () => DeleteVisualizerFromLibraryAsync(entry));
        return menu;
    }

    async Task RunLibraryActionAsync(Func<Task> action)
    {
        if (_visualizerLibraryBusy) return;
        _visualizerLibraryBusy = true;
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Write("visualizer library: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _visualizerLibraryBusy = false;
        }
        await RefreshVisualizerLibraryAsync();
    }

    /// <summary>Swaps the card's name for a text box; Enter or leaving it saves, Esc cancels.</summary>
    void BeginRenameLibraryCard(VisualizerLibraryEntry entry, StackPanel card, TextBlock name)
    {
        var box = new TextBox
        {
            Text = entry.Name,
            MaxLength = VisualizerLibraryService.MaxNameLength,
            FontSize = 11.5,
            Width = name.MaxWidth,
            Margin = new Thickness(0, 3, 0, 0),
            Padding = new Thickness(4, 1, 4, 1),
        };
        box.SetResourceReference(BackgroundProperty, "SettingsGlassFill");
        box.SetResourceReference(ForegroundProperty, "SettingsInk");
        box.SetResourceReference(TextBox.CaretBrushProperty, "SettingsInk");
        box.SetResourceReference(BorderBrushProperty, "SettingsGlassBorder");
        var index = card.Children.IndexOf(name);
        card.Children.RemoveAt(index);
        card.Children.Insert(index, box);
        var done = false;
        async Task Finish(bool save)
        {
            if (done) return;
            done = true;
            var newName = VisualizerLibraryService.CleanName(box.Text);
            if (save && newName != entry.Name)
                await RunLibraryActionAsync(() => _visualizerLibrary.RenameAsync(entry.Id, newName));
            else
                await RefreshVisualizerLibraryAsync();
        }
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await Finish(true); }
            else if (e.Key == Key.Escape) { e.Handled = true; await Finish(false); }
        };
        box.LostKeyboardFocus += async (_, __) => await Finish(true);
        // The card is a button: clicks in the box must not apply the visualizer.
        box.PreviewMouseLeftButtonDown += (_, e) => e.Handled = !box.IsKeyboardFocusWithin && FocusBox(box);
        box.MouseLeftButtonUp += (_, e) => e.Handled = true;
        Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    static bool FocusBox(TextBox box)
    {
        box.Focus();
        return true;
    }

    async Task PickGlowFilesAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Glowline (*.glow)|*.glow",
            Multiselect = true,
            Title = Loc.T("VisualizerLibraryImport"),
        };
        if (dialog.ShowDialog(this) != true) return;
        var imported = await ImportGlowFilesAsync(dialog.FileNames);
        if (imported.Count == 1) await ApplyVisualizerFromLibraryAsync(imported[0]);
        Activate();
    }

    /// <summary>A .glow file opened from Explorer: it goes through the same checks as an import, then is shown right away.</summary>
    internal async Task OpenGlowFileAsync(string path)
    {
        if (!IsGlowFile(path) || !File.Exists(path)) return;
        ShowPrimaryWindow();
        Log.Write($"open .glow: '{Path.GetFileName(path)}'");
        // A design of the library that comes from the other program: it is already here.
        if (_visualizerLibrary.IdOf(path) is { } own)
        {
            if ((await _visualizerLibrary.ListAsync()).FirstOrDefault(e => e.Id == own) is { } entry) await ApplyVisualizerFromLibraryAsync(entry);
            return;
        }
        var imported = await ImportGlowFilesAsync(new[] { path });
        if (imported.Count == 1) await ApplyVisualizerFromLibraryAsync(imported[0]);
    }

    /// <summary>Adds shared .glow files to the library; a broken one is reported and skipped.</summary>
    internal async Task<List<VisualizerLibraryEntry>> ImportGlowFilesAsync(IEnumerable<string> paths)
    {
        var imported = new List<VisualizerLibraryEntry>();
        var failed = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                imported.Add(await _visualizerLibrary.ImportAsync(path));
                Log.Write($"visualizer library: imported '{Path.GetFileName(path)}'");
            }
            catch (OperationCanceledException)
            {
                Log.Write($"visualizer library import '{Path.GetFileName(path)}': declined");
            }
            catch (Exception ex)
            {
                Log.Write($"visualizer library import '{Path.GetFileName(path)}': {ex.Message}");
                failed.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }
        await RefreshVisualizerLibraryAsync();
        if (failed.Count > 0 && !App.SnapshotMode)
            MessageBox.Show(this, Loc.T("VisualizerLibraryImportFailed") + "\n\n" + string.Join("\n", failed),
                Loc.T("VisualizerLibrary"), MessageBoxButton.OK, MessageBoxImage.Warning);
        return imported;
    }

    async Task ExportCurrentVisualizerAsync()
    {
        var name = VisualizerLibraryService.CleanName(VisualizerLibraryName.Text);
        var path = AskExportPath(name);
        if (path is null) return;
        await RunLibraryActionAsync(() => VisualizerLibraryService.ExportAsync(name, Visualizer, CaptureVisualizerPreview(), path));
        Log.Write($"visualizer exported: {Path.GetFileName(path)}");
    }

    async Task ExportLibraryEntryAsync(VisualizerLibraryEntry entry)
    {
        var path = AskExportPath(entry.Name);
        if (path is null) return;
        await RunLibraryActionAsync(() => _visualizerLibrary.CopyToAsync(entry.Id, path));
    }

    string? AskExportPath(string name)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Glowline (*.glow)|*.glow",
            FileName = (safe.Length == 0 ? "Visualizer" : safe) + ".glow",
            Title = Loc.T("VisualizerLibraryExport"),
        };
        var ok = dialog.ShowDialog(this) == true;
        Activate();
        return ok ? dialog.FileName : null;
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
            var saved = await _visualizerLibrary.SaveAsync(name, Visualizer, preview);
            // The same design goes on, now with a file: what can be undone belongs to it too.
            if (OpenDesign.Id.Length == 0) OpenDesign.Id = saved.Id;
            SetActiveDesignId(saved.Id);
            (OpenDesign.Name, OpenDesign.Saved) = (saved.Name, VisualizerJson(Visualizer));
            UpdateDirectorSong();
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
        if (_visualizerLibraryBusy || !await LeaveDesignAsync()) return;
        _visualizerLibraryBusy = true;
        try
        {
            var saved = await _visualizerLibrary.LoadAsync(entry.Id);
            RecordVisualizerUndo();
            Visualizer.CopyFrom(saved);
            var wasEnabled = Visualizer.Enabled;
            Visualizer.Enabled = true;
            _openDesign = new DesignFile { Id = entry.Id, Name = entry.Name, Saved = VisualizerJson(Visualizer) };
            SetActiveDesignId(entry.Id);
            UpdateDirectorSong();
            if (!wasEnabled) OnDesignChanged();
            Log.Write($"visualizer library: applied '{entry.Name}' ({Visualizer.BackgroundKind})");
            ReapplyWholeVisualizer();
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
    bool _capturing;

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
        Hide(VisualizerLyricsHandle);
        Hide(VisualizerCreditsHandle);
        if (_selBox is not null) Hide(_selBox);
        // The picture is taken at its own size, not at the one it has inside the Director, and the 3D stage
        // lends an ordinary bitmap: a picture that lives in the graphics card cannot be copied this way.
        var transform = VisualizerLayer.RenderTransform;
        var clip = VisualizerLayer.Clip;
        VisualizerLayer.RenderTransform = Transform.Identity;
        VisualizerLayer.Clip = null;
        // From the 3D view the stage goes back to the design for a moment, seen by its own camera.
        var (free, layer) = (_view3D, VisualizerLayer.Visibility);
        _capturing = true;
        if (_stage is not null && _visualizerEditing)
        {
            _view3D = false;
            VisualizerLayer.Visibility = Visibility.Visible;
            PlaceStageSurface();
            (_stageSize, _stageWait, _stageDirty, _stageQuiet) = (default, 1, true, 0);
            UpdateStage(AudioFrame.Silence(_sceneTime), 0, calm: false);
        }
        var stageSource = _stage?.Source;
        if (_stage is { Live: true }) _stage.Source = _stage.Still();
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
            VisualizerLayer.RenderTransform = transform;
            VisualizerLayer.Clip = clip;
            if (_stage is not null) _stage.Source = stageSource;
            (_capturing, _view3D, VisualizerLayer.Visibility) = (false, free, layer);
            PlaceStageSurface();
            (_stageSize, _stageDirty) = (free ? default : _stageSize, true);
        }
    }

    // QA hooks
    /// <summary>Puts a built-in template on screen, as a click on its card does; false for an unknown id.</summary>
    internal bool DebugApplyTemplate(string id)
    {
        var template = VisualizerTemplates.All.FirstOrDefault(t => t.Id == id);
        if (template is null) return false;
        _ = ApplyVisualizerTemplate(template);
        return true;
    }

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
