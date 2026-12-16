using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Glowline.Localization;
using Glowline.Services;

namespace Glowline;

// Designs in the quick settings: the default look (cover and lyrics) and every saved design,
// each shown with a picture, picked with one click.
public partial class FullscreenWindow
{
    const double QuickDesignCardHeight = 92;

    int _quickDesignsVersion;

    void SetActiveDesignId(string id)
    {
        if (OpenDesign.Id != id) _openDesign = new DesignFile { Id = id };
        if (_settings.Settings.ActiveDesignId == id) return;
        _settings.Settings.ActiveDesignId = id;
        _settings.ScheduleSave();
    }

    async Task RefreshQuickDesignsAsync()
    {
        var version = ++_quickDesignsVersion;
        IReadOnlyList<VisualizerLibraryEntry> entries;
        try
        {
            entries = await _visualizerLibrary.ListAsync();
        }
        catch (Exception ex)
        {
            Log.Write("quick designs list: " + ex.Message);
            entries = Array.Empty<VisualizerLibraryEntry>();
        }
        if (version != _quickDesignsVersion) return;

        var custom = Visualizer.Enabled;
        var activeId = _settings.Settings.ActiveDesignId;
        QuickDesignsList.Children.Clear();
        QuickDesignsList.Children.Add(CreateQuickDesignCard(Loc.T("DesignDefault"), BuildDefaultDesignPreview(),
            selected: !custom, ApplyDefaultDesignAsync));
        foreach (var entry in entries)
        {
            var preview = DecodePreview(entry.PreviewPng) is { } image
                ? new Image { Source = image, Stretch = Stretch.UniformToFill }
                : (UIElement)new TextBlock
                {
                    Text = "",
                    FontFamily = (FontFamily)FindResource("IconFont"),
                    FontSize = 22,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            QuickDesignsList.Children.Add(CreateQuickDesignCard(entry.Name, preview,
                selected: custom && entry.Id == activeId, () => ApplyQuickDesignAsync(entry), entry.Has3D));
        }
        SettingsEditVisualizerText.Text = Loc.T(custom ? "VisualizerEdit" : "DesignCreate");
    }

    FrameworkElement CreateQuickDesignCard(string name, UIElement preview, bool selected, Func<Task> apply, bool has3D = false)
    {
        var picture = new Border
        {
            Height = QuickDesignCardHeight,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x1A)),
            ClipToBounds = true,
            Child = preview,
        };
        // Rounded clip: ClipToBounds alone leaves square corners on the picture.
        picture.SizeChanged += (_, __) => picture.Clip = new RectangleGeometry(
            new Rect(0, 0, picture.ActualWidth, picture.ActualHeight), 9, 9);

        var ring = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(2),
            Padding = new Thickness(2),
            Child = picture,
        };
        if (selected) ring.SetResourceReference(Border.BorderBrushProperty, "SettingsAccent");
        else ring.SetResourceReference(Border.BorderBrushProperty, "SettingsGroupBorder");

        var frame = new Grid();
        frame.Children.Add(ring);
        if (has3D)
        {
            var solid = Badge3D();
            solid.Margin = new Thickness(10);
            frame.Children.Add(solid);
        }
        if (selected)
        {
            var badge = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 8, 0),
                Child = new TextBlock
                {
                    Text = "",
                    FontFamily = (FontFamily)FindResource("IconFont"),
                    FontSize = 10,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            badge.SetResourceReference(Border.BackgroundProperty, "SettingsAccent");
            frame.Children.Add(badge);
        }

        var label = new TextBlock
        {
            Text = name,
            FontSize = 12,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 6, 4, 0),
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, selected ? "SettingsInk" : "SettingsMuted");

        var content = new StackPanel();
        content.Children.Add(frame);
        content.Children.Add(label);

        var card = new Button
        {
            Style = (Style)FindResource("QuickDesignCard"),
            Content = content,
            Margin = new Thickness(5),
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = name,
        };
        System.Windows.Automation.AutomationProperties.SetName(card, has3D ? name + ", 3D" : name);
        card.Click += async (_, __) =>
        {
            if (selected) return;
            await apply();
            await RefreshQuickDesignsAsync();
        };
        return card;
    }

    /// <summary>A small drawing of the default look: the current cover beside a few lyric lines.</summary>
    UIElement BuildDefaultDesignPreview()
    {
        var tint = _detectedFusionColor ?? Color.FromRgb(0x2A, 0x2A, 0x34);
        var grid = new Grid
        {
            Background = new LinearGradientBrush(
                Darken(tint, 0.55), Darken(tint, 0.25), new Point(0, 0), new Point(1, 1)),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(QuickDesignCardHeight - 4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cover = new Border
        {
            Width = 54,
            Height = 54,
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
        };
        if ((CoverA.Source ?? CoverB.Source) is ImageSource art)
            cover.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
        else
            cover.Child = new TextBlock
            {
                Text = "",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 18,
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        grid.Children.Add(cover);

        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
        foreach (var (width, alpha) in new[] { (46.0, 0x55), (58.0, 0xF2), (40.0, 0x55) })
        {
            lines.Children.Add(new Rectangle
            {
                Width = width,
                Height = 6,
                RadiusX = 3,
                RadiusY = 3,
                Margin = new Thickness(0, 3, 0, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Fill = new SolidColorBrush(Color.FromArgb((byte)alpha, 0xFF, 0xFF, 0xFF)),
            });
        }
        Grid.SetColumn(lines, 1);
        grid.Children.Add(lines);
        return grid;
    }

    static Color Darken(Color color, double amount) => Color.FromRgb(
        (byte)(color.R * (1 - amount)), (byte)(color.G * (1 - amount)), (byte)(color.B * (1 - amount)));

    Task ApplyDefaultDesignAsync()
    {
        SetActiveDesignId("");
        if (_visualizerEditing) EndVisualizerEditing();
        SetVisualizerEnabled(false);
        return Task.CompletedTask;
    }

    internal async Task DebugEnsureSavedDesignAsync(string name)
    {
        if ((await _visualizerLibrary.ListAsync()).Count > 0) return;
        await _visualizerLibrary.SaveAsync(name, Visualizer, CaptureVisualizerPreview());
    }

    async Task ApplyQuickDesignAsync(VisualizerLibraryEntry entry)
    {
        await ApplyVisualizerFromLibraryAsync(entry);
    }
}
