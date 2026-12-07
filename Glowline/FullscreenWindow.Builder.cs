using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The builder dock: a panel on the right of the visualizer while it is being edited.
// "Layers" lists everything on screen (lyrics and credits included) and edits the selected
// layer; "Scene" holds the background, the library and the sound settings.
public partial class FullscreenWindow
{
    const double DockWidth = 334;

    Border? _dock;
    ScrollViewer? _dockScroll;
    StackPanel? _dockBody;
    RadioButton? _dockTabLayers;
    RadioButton? _dockTabScene;
    int _dockTab;
    bool _dockOpen;
    bool _dockHiddenByUser;
    // The dock steps aside (and comes back) when a menu or the quick settings need the space.
    bool _dockSuspendedByMenu;
    bool _dockSuspendedBySettings;
    bool _dockBuilding;
    readonly List<Action> _dockLoaders = new();
    SceneReaction? _openReaction;

    internal bool BuilderDockOpen => _dockOpen;

    /// <summary>The panel button in the edit bar: hides the dock to see the whole scene, or brings it back.</summary>
    void ToggleBuilderDock()
    {
        if (!_visualizerEditing) return;
        // The button was pressed while a menu or the settings had pushed the dock aside: bring the dock back.
        if (_dockSuspendedBySettings) { CloseSettingsPanel(); return; }
        if (_dockSuspendedByMenu) { CloseVisualizerMenu(); return; }
        _dockHiddenByUser = _dockOpen;
        ShowBuilderDock(!_dockHiddenByUser);
        VisualizerDockButton.Opacity = _dockHiddenByUser ? 0.55 : 1;
    }

    // ------------------------------------------------------------------ frame

    void ShowBuilderDock(bool open)
    {
        if (open == _dockOpen && (_dock is not null || !open)) return;
        _dockOpen = open;
        if (open)
        {
            EnsureDock();
            _dock!.Visibility = Visibility.Visible;
            VisualizerEditBar.Margin = new Thickness(0, 0, DockWidth + 44, 46);
            RebuildDock();
        }
        else
        {
            if (_dock is not null) _dock.Visibility = Visibility.Collapsed;
            VisualizerEditBar.Margin = new Thickness(0, 0, 0, 46);
            _dockLoaders.Clear();
            CloseColorPicker();
        }
        LayoutVisualizer();
        KeepVisualizerMenuClearOfDock();
    }

    /// <summary>Room the dock takes on the right, including its margin.</summary>
    double DockFootprint => _dockOpen ? DockWidth + 22 : 0;

    /// <summary>The dock and the edit menus never overlap: the menu slides left of the dock, or the dock waits when there is no room.</summary>
    void KeepVisualizerMenuClearOfDock()
    {
        if (VisualizerMenu.Visibility != Visibility.Visible) return;
        var w = VisualizerCanvas.ActualWidth;
        if (_dockOpen && w - DockFootprint - 16 < VisualizerMenu.Width + 16)
        {
            // Not both: the menu opened last, so it takes the space and the dock closes behind it.
            CloseVisualizerMenu();
            return;
        }
        var left = Canvas.GetLeft(VisualizerMenu);
        var top = Canvas.GetTop(VisualizerMenu);
        if (double.IsNaN(left) || double.IsNaN(top)) return;
        PlaceVisualizerMenu(left, top, VisualizerMenu.ActualWidth, VisualizerMenu.ActualHeight, w, VisualizerCanvas.ActualHeight);
    }

    void EnsureDock()
    {
        if (_dock is not null) return;
        _dockTabLayers = new RadioButton { Content = Loc.T("SceneTabLayers"), GroupName = "BuilderDockTab", IsChecked = true, Style = (Style)FindResource("SettingsSegment") };
        _dockTabScene = new RadioButton { Content = Loc.T("SceneTabScene"), GroupName = "BuilderDockTab", Style = (Style)FindResource("SettingsSegment") };
        _dockTabLayers.Checked += (_, __) => SwitchDockTab(0);
        _dockTabScene.Checked += (_, __) => SwitchDockTab(1);
        var tabs = new Border
        {
            Style = (Style)FindResource("SettingsSegmentBar"),
            Child = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Children = { _dockTabLayers, _dockTabScene } },
        };

        _dockBody = new StackPanel { Margin = new Thickness(0, 0, 10, 14) };
        _dockScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = _dockBody,
        };
        _dockScroll.PreviewMouseWheel += (_, e) =>
        {
            // A slider under the wheel must not swallow the scroll.
            if (e.Handled) return;
            e.Handled = true;
            _dockScroll.ScrollToVerticalOffset(_dockScroll.VerticalOffset - e.Delta);
        };

        var layout = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top);
        tabs.Margin = new Thickness(0, 0, 10, 10);
        layout.Children.Add(tabs);
        layout.Children.Add(_dockScroll);

        _dock = new Border
        {
            Width = DockWidth,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 76, 22, 22),
            Padding = new Thickness(14, 14, 4, 0),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = layout,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 10, Opacity = 0.35, Color = Colors.Black, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance },
        };
        _dock.SetResourceReference(Border.CornerRadiusProperty, "UiRadiusMenu");
        // Opaque: whatever sits behind the dock must not show through it.
        _dock.SetResourceReference(Border.BackgroundProperty, "SettingsPaper");
        _dock.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");
        _dock.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "SettingsInk");
        _dock.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "UiFontFamily");
        Panel.SetZIndex(_dock, 40);
        VisualizerLayer.Children.Add(_dock);
    }

    void SwitchDockTab(int tab)
    {
        if (_dockBuilding || _dockTab == tab) return;
        _dockTab = tab;
        RebuildDock();
    }

    // ------------------------------------------------------------------ hooks used by the editor

    internal void BuilderRefresh(bool structure)
    {
        if (!_dockOpen || _dock is null) return;
        if (structure) RebuildDock();
        else RefreshDockValues();
    }

    internal void BuilderSelectionChanged()
    {
        if (!_dockOpen) return;
        _openReaction = null;
        RebuildDock();
        // Bring the selected row into view when it was picked on the canvas.
        _dockBody?.UpdateLayout();
    }

    internal void BuilderValuesChanged()
    {
        if (!_dockOpen || _dockBuilding) return;
        RefreshDockValues();
    }

    void RefreshDockValues()
    {
        var was = _loadingVisualizerMenu;
        _loadingVisualizerMenu = true;
        try
        {
            foreach (var load in _dockLoaders) load();
        }
        finally
        {
            _loadingVisualizerMenu = was;
        }
    }

    /// <summary>Builds a part of the dock with the shared control helpers feeding the dock's own loaders.</summary>
    void BuildDock(Action build)
    {
        var saved = _visualizerLoaders;
        _visualizerLoaders = _dockLoaders;
        var was = _loadingVisualizerMenu;
        _loadingVisualizerMenu = true;
        _dockBuilding = true;
        try
        {
            build();
            foreach (var load in _dockLoaders) load();
        }
        finally
        {
            _visualizerLoaders = saved;
            _loadingVisualizerMenu = was;
            _dockBuilding = false;
        }
    }

    void RebuildDock()
    {
        if (_dockBody is null || _dockScroll is null) return;
        var offset = _dockScroll.VerticalOffset;
        CloseColorPicker();
        _dockLoaders.Clear();
        _dockBody.Children.Clear();
        _dockBuilding = true;
        if (_dockTabLayers is not null && _dockTabScene is not null)
        {
            _dockTabLayers.IsChecked = _dockTab == 0;
            _dockTabScene.IsChecked = _dockTab == 1;
        }
        _dockBuilding = false;
        BuildDock(() =>
        {
            if (_dockTab == 0) BuildLayersTab(_dockBody);
            else BuildSceneTab(_dockBody);
        });
        _dockScroll.UpdateLayout();
        _dockScroll.ScrollToVerticalOffset(offset);
    }

    // ------------------------------------------------------------------ layers tab

    void BuildLayersTab(StackPanel host)
    {
        host.Children.Add(DockHeading("SceneAddLayer", first: true));
        var add = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5, Margin = new Thickness(0, 6, 0, 0) };
        add.Children.Add(AddButton("", "SceneKindCover", () => AddSceneLayer(SceneLayerKind.Cover)));
        add.Children.Add(AddButton("", "SceneKindImage", () => _ = PickSceneImageAsync()));
        add.Children.Add(AddButton("", "SceneKindText", () => AddSceneLayer(SceneLayerKind.Text)));
        add.Children.Add(AddButton("", "SceneKindShape", () => AddSceneLayer(SceneLayerKind.Shape)));
        add.Children.Add(AddButton("", "SceneKindSpectrum", () => AddSceneLayer(SceneLayerKind.Spectrum)));
        host.Children.Add(add);

        var stack = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var entries = StackEntries();
        entries.Reverse(); // front first, like any design tool
        foreach (var (key, _) in entries) stack.Children.Add(BuildStackRow(key));
        host.Children.Add(stack);

        var layer = SelectedLayer;
        if (layer is null)
        {
            host.Children.Add(DockHint("SceneInspectorEmpty"));
            return;
        }
        BuildInspector(host, layer);
    }

    Button AddButton(string glyph, string labelKey, Action click)
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new TextBlock { Text = glyph, FontSize = 16, FontFamily = IconFontFamily, HorizontalAlignment = HorizontalAlignment.Center });
        content.Children.Add(new TextBlock { Text = Loc.T(labelKey), FontSize = 10, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(2, 8, 2, 7),
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = Loc.T(labelKey),
            Style = (Style)FindResource("SettingsAction"),
        };
        button.Click += (_, __) => click();
        return button;
    }

    Grid BuildStackRow(string key)
    {
        var v = Visualizer;
        var builtIn = key is StackLyrics or StackCredits;
        var layer = builtIn ? null : v.Layers.FirstOrDefault(l => l.Id == key);
        var selected = layer is not null && layer.Id == _selectedLayerId;

        var row = new Grid { Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand, MinHeight = 34, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var back = new Border { CornerRadius = new CornerRadius(8), Opacity = selected ? 1 : 0 };
        back.SetResourceReference(Border.BackgroundProperty, "SettingsGlassFillActive");
        Grid.SetColumnSpan(back, 5);
        row.Children.Add(back);
        row.MouseEnter += (_, __) => { if (!selected) back.Opacity = 0.55; };
        row.MouseLeave += (_, __) => { if (!selected) back.Opacity = 0; };

        string title;
        string subtitle;
        string glyph;
        if (builtIn)
        {
            title = Loc.T(key == StackLyrics ? "VisualizerLyrics" : "VisualizerCredits");
            subtitle = "";
            glyph = key == StackLyrics ? "" : "";
        }
        else if (layer is not null)
        {
            title = layer.Name.Length > 0 ? layer.Name : LayerKindName(layer.Kind);
            subtitle = LayerKindName(layer.Kind);
            glyph = layer.Visible ? "" : "";
        }
        else return row;

        var eye = new Button
        {
            Content = glyph,
            Width = 28,
            Height = 28,
            FontFamily = IconFontFamily,
            Style = (Style)FindResource("SettingsIconAction"),
            ToolTip = builtIn ? title : Loc.T("SceneToggleVisible"),
            IsHitTestVisible = !builtIn,
            Margin = new Thickness(2, 0, 0, 0),
        };
        if (layer is not null)
        {
            eye.Opacity = layer.Visible ? 1 : 0.55;
            eye.Click += (_, e) =>
            {
                layer.Visible = !layer.Visible;
                SceneLayerEdited(layer);
                UpdateSceneSelection();
                RebuildDock();
                e.Handled = true;
            };
        }
        else eye.Opacity = 0.7;
        Grid.SetColumn(eye, 0);
        row.Children.Add(eye);

        var text = new StackPanel { Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal };
        text.Children.Add(name);
        if (subtitle.Length > 0 && !string.Equals(subtitle, title, StringComparison.CurrentCultureIgnoreCase))
        {
            var sub = new TextBlock { Text = subtitle, FontSize = 10.5 };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
            text.Children.Add(sub);
        }
        if (layer is { Visible: false }) text.Opacity = 0.55;
        Grid.SetColumn(text, 1);
        row.Children.Add(text);

        if (layer is not null)
        {
            var lockButton = SmallIcon(layer.Locked ? "" : "", "SceneToggleLock", () =>
            {
                layer.Locked = !layer.Locked;
                SceneLayerEdited(layer);
                SetSceneEditing(true);
                UpdateSceneSelection();
                RebuildDock();
            });
            lockButton.Opacity = layer.Locked ? 1 : 0.4;
            Grid.SetColumn(lockButton, 2);
            row.Children.Add(lockButton);
        }
        var up = SmallIcon("", "SceneMoveFront", () => ReorderStack(key, +1));
        var down = SmallIcon("", "SceneMoveBack", () => ReorderStack(key, -1));
        Grid.SetColumn(up, 3);
        Grid.SetColumn(down, 4);
        row.Children.Add(up);
        row.Children.Add(down);

        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            if (layer is not null) SelectLayer(layer.Id);
            else
            {
                SelectLayer(null);
                OpenVisualizerMenu(key == StackLyrics ? VisualizerMenuKind.Lyrics : VisualizerMenuKind.Credits,
                    key == StackLyrics ? VisualizerLyricsBox : VisualizerCreditsBox);
            }
            e.Handled = true;
        };
        return row;
    }

    static readonly FontFamily IconFontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    Button SmallIcon(string glyph, string tipKey, Action click)
    {
        var button = new Button
        {
            Content = glyph,
            Width = 26,
            Height = 28,
            FontSize = 11,
            FontFamily = IconFontFamily,
            Style = (Style)FindResource("SettingsIconAction"),
            ToolTip = Loc.T(tipKey),
        };
        button.Click += (_, e) =>
        {
            click();
            e.Handled = true;
        };
        return button;
    }

    TextBlock DockHeading(string key, bool first = false)
    {
        var heading = new TextBlock { Text = Loc.T(key), Margin = new Thickness(0, first ? 2 : 20, 0, 0), Style = (Style)FindResource("SettingsSection") };
        return heading;
    }

    TextBlock DockHint(string key) => VizHint(key);

    // ------------------------------------------------------------------ scene tab

    void BuildSceneTab(StackPanel host)
    {
        host.Children.Add(DockHeading("SceneElementsTitle", first: true));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
        grid.Children.Add(SceneTabButton("VisualizerBackground", () => OpenVisualizerMenu(VisualizerMenuKind.Background, VisualizerEditBar), left: true));
        grid.Children.Add(SceneTabButton("VisualizerLibrary", () => OpenVisualizerMenu(VisualizerMenuKind.Library, VisualizerEditBar), left: false));
        grid.Children.Add(SceneTabButton("VisualizerLyrics", () => OpenVisualizerMenu(VisualizerMenuKind.Lyrics, VisualizerLyricsBox), left: true));
        grid.Children.Add(SceneTabButton("VisualizerCredits", () => OpenVisualizerMenu(VisualizerMenuKind.Credits, VisualizerCreditsBox), left: false));
        host.Children.Add(grid);

        host.Children.Add(DockHeading("SceneSoundTitle"));
        VizSwitch(host, "SceneListen",
            () => _settings.Settings.SoundSenseEnabled,
            on =>
            {
                _settings.Settings.SoundSenseEnabled = on;
                _settings.ScheduleSave();
                App.SoundSense?.SetEnabled(on && !App.LowResources);
                App.MainWindowRef?.RefreshSettingsUi();
            }, "SceneListenTip");
        host.Children.Add(VizHint("SceneListenTip"));
        VizSwitch(host, "SceneDemo", () => _sceneDemoForced, on => _sceneDemoForced = on, "SceneDemoTip");
        host.Children.Add(VizHint("SceneDemoTip"));

        host.Children.Add(DockHeading("InterfaceStyle"));
        VizSegments(host, null, new (InterfaceStyle, object)[]
        {
            (InterfaceStyle.Apple, Loc.T("InterfaceStyleApple")),
            (InterfaceStyle.Classic, Loc.T("InterfaceStyleClassic")),
            (InterfaceStyle.Studio, Loc.T("InterfaceStyleStudio")),
            (InterfaceStyle.Terminal, Loc.T("InterfaceStyleTerminal")),
        }, 4, () => _settings.Settings.InterfaceStyle, style =>
        {
            _settings.Settings.InterfaceStyle = style;
            _settings.ScheduleSave();
            InterfaceStyleService.Apply(style);
            ApplyInterfaceTheme();
            App.MainWindowRef?.RefreshSettingsUi();
        });

        host.Children.Add(DockHeading("SceneShortcutsTitle"));
        host.Children.Add(VizHint("SceneShortcuts"));
    }

    Button SceneTabButton(string key, Action click, bool left)
    {
        var button = new Button
        {
            Content = Loc.T(key),
            Padding = new Thickness(8, 9, 8, 9),
            Margin = new Thickness(left ? 0 : 3, 0, left ? 3 : 0, 6),
            Style = (Style)FindResource("SettingsAction"),
        };
        button.Click += (_, __) => click();
        return button;
    }
}
