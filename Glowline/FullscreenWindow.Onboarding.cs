using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Glowline.Controls;
using Glowline.Localization;
using Glowline.Services;

namespace Glowline;

// First-run help: the guided tour of the app, the tour of the design editor and the
// "What's new" card shown once after an update.
public partial class FullscreenWindow
{
    CoachTour? _tour;
    Grid? _whatsNew;

    bool TourActive => _tour?.IsOpen == true || _whatsNew is not null;

    /// <summary>What each version brings, as (icon, text key). A version with no entry shows no card.</summary>
    static readonly Dictionary<string, (string Icon, string Key)[]> WhatsNewByVersion = new()
    {
        ["1.0.2"] = new[]
        {
            ("\ue91b", "WhatsNew102Cover"),
            ("\ue70f", "WhatsNew102Studio"),
            ("\ue8d6", "WhatsNew102Music"),
            ("\ue771", "WhatsNew102Lime"),
            ("\ue790", "WhatsNew102More"),
        },
        ["1.0.1"] = new[]
        {
            ("\ue8a7", "WhatsNew101Floating"),
            ("\ue714", "WhatsNew101Obs"),
            ("\ue916", "WhatsNew101FrameRate"),
            ("\ue945", "WhatsNew101Light"),
            ("\ue823", "WhatsNew101Offset"),
            ("\ue7fc", "WhatsNew101GlowRun"),
            ("\ue790", "WhatsNew101Palette"),
            ("\ue73e", "WhatsNew101Fixes"),
        },
    };

    /// <summary>Shown once after start: first the news of an update, then the tour for new users.</summary>
    public void StartOnboarding(bool whatsNew, bool tutorial)
    {
        if (!_isOpen) return;
        void Tour()
        {
            if (tutorial) StartAppTour();
        }
        if (whatsNew && ShowWhatsNew(Tour)) return;
        Tour();
    }

    // ------------------------------------------------------------------
    // What's new

    bool ShowWhatsNew(Action? closed)
    {
        var version = UpdateService.CurrentVersionText;
        if (!WhatsNewByVersion.TryGetValue(version, out var items) || _whatsNew is not null) return false;
        WakeChrome();

        var list = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (var (icon, key) in items)
        {
            var tile = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = icon,
                    FontFamily = (FontFamily)FindResource("IconFont"),
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            tile.SetResourceReference(Border.BackgroundProperty, "SettingsIconTile");
            ((TextBlock)tile.Child).SetResourceReference(TextBlock.ForegroundProperty, "SettingsIconInk");
            var text = new TextBlock
            {
                Text = Loc.T(key),
                FontSize = 13.5,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "SettingsInk");
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(tile, Dock.Left);
            row.Children.Add(tile);
            row.Children.Add(text);
            list.Children.Add(row);
        }

        var title = new TextBlock
        {
            Text = Loc.T("WhatsNewTitle"),
            FontSize = 26,
            FontWeight = FontWeights.Bold,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "SettingsInk");
        title.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplayFont");
        var subtitle = new TextBlock
        {
            Text = Loc.F("WhatsNewVersion", version),
            FontSize = 12.5,
            Margin = new Thickness(0, 3, 0, 0),
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        var ok = new Button
        {
            Content = Loc.T("WhatsNewContinue"),
            Style = (Style)FindResource("SettingsPrimaryAction"),
            Padding = new Thickness(22, 9, 22, 9),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            IsDefault = true,
        };

        var content = new StackPanel();
        content.Children.Add(CreateWhatsNewLogo());
        content.Children.Add(title);
        content.Children.Add(subtitle);
        content.Children.Add(list);
        content.Children.Add(ok);

        var card = new Border
        {
            Width = 470,
            Padding = new Thickness(30, 26, 30, 24),
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 60, ShadowDepth = 14, Opacity = 0.45, Color = Colors.Black,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
            },
        };
        card.SetResourceReference(Border.BackgroundProperty, "SettingsGlassSurface");
        card.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");

        var layer = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x9E, 0x04, 0x04, 0x08)) };
        layer.SetResourceReference(TextElement.FontFamilyProperty, "UiFontFamily");
        Panel.SetZIndex(layer, 5000);
        Grid.SetRowSpan(layer, 99);
        Grid.SetColumnSpan(layer, 99);
        layer.Children.Add(card);
        _whatsNew = layer;
        RootGrid.Children.Add(layer);

        if (!App.Designs.Active.ReduceMotion)
        {
            var shift = new TranslateTransform(0, 16);
            card.RenderTransform = shift;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            layer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
        }

        void Close()
        {
            if (_whatsNew is null) return;
            RootGrid.Children.Remove(layer);
            _whatsNew = null;
            PreviewKeyDown -= Keys;
            closed?.Invoke();
        }
        void Keys(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Escape or Key.Enter)) return;
            e.Handled = true;
            Close();
        }
        ok.Click += (_, __) => Close();
        PreviewKeyDown += Keys;
        Dispatcher.BeginInvoke(new Action(() => ok.Focus()), System.Windows.Threading.DispatcherPriority.Loaded);
        return true;
    }

    static FrameworkElement CreateWhatsNewLogo()
    {
        var logo = new PulseLogo
        {
            Width = 40,
            Height = 40,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-4, 0, 0, 10),
        };
        logo.SetResourceReference(PulseLogo.BarBrushProperty, "SettingsInk");
        logo.SetResourceReference(PulseLogo.AccentBrushProperty, "SettingsAccent");
        return logo;
    }

    // ------------------------------------------------------------------
    // Tours

    void StartTour(IReadOnlyList<TourStep> steps, Action<bool> finished)
    {
        if (TourActive) return;
        _idleTimer.Stop();
        WakeChrome();
        _tour = new CoachTour(RootGrid, steps, App.Designs.Active.ReduceMotion, completed =>
        {
            _tour = null;
            finished(completed);
            WakeChrome();
        });
        _tour.Start();
    }

    FrameworkElement? VisibleTransport() =>
        DarkTransportButtons.IsVisible ? DarkTransportButtons
        : LightTransportButtons.IsVisible ? LightTransportButtons
        : null;

    /// <summary>The tour of the main screen: lyrics, player, quick settings and designs.</summary>
    public void StartAppTour()
    {
        if (_visualizerEditing) EndVisualizerEditing();
        var steps = new List<TourStep>
        {
            new() { Title = Loc.T("TourWelcomeTitle"), Body = Loc.T("TourWelcomeBody"),
                    Enter = CloseSettingsPanel },
            new() { Title = Loc.T("TourLyricsTitle"), Body = Loc.T("TourLyricsBody"),
                    Target = () => _visualizerActive ? VisualizerLyricsBox : LyricsHost },
            new() { Title = Loc.T("TourPlayerTitle"), Body = Loc.T("TourPlayerBody"),
                    Target = VisibleTransport },
            new() { Title = Loc.T("TourSettingsTitle"), Body = Loc.T("TourSettingsBody"),
                    Target = () => SettingsButton, AdvanceOnClick = true, Enter = CloseSettingsPanel },
            new() { Title = Loc.T("TourDesignsTitle"), Body = Loc.T("TourDesignsBody"),
                    Target = () => QuickDesignsGroup,
                    Enter = () =>
                    {
                        OpenSettingsPanel();
                        SettingsScroll.ScrollToTop();
                    } },
            new() { Title = Loc.T("TourMoreTitle"), Body = Loc.T("TourMoreBody"),
                    Target = () => SettingsAdvancedButton,
                    Enter = () =>
                    {
                        OpenSettingsPanel();
                        SettingsAdvancedButton.BringIntoView();
                    } },
            new() { Title = Loc.T("TourKeysTitle"), Body = Loc.T("TourKeysBody"),
                    Enter = CloseSettingsPanel },
        };
        StartTour(steps, completed =>
        {
            _settings.Settings.TutorialDone = true;
            _settings.ScheduleSave();
            Log.Write($"tour: app tour {(completed ? "completed" : "skipped")}");
        });
    }

    /// <summary>The tour of the design editor, the first time someone edits a design.</summary>
    public void StartDesignTour()
    {
        if (!_visualizerEditing) return;
        var steps = new List<TourStep>
        {
            new() { Title = Loc.T("DesignTourWelcomeTitle"), Body = Loc.T("DesignTourWelcomeBody") },
            new() { Title = Loc.T("DesignTourBackgroundTitle"), Body = Loc.T("DesignTourBackgroundBody"),
                    Target = () => DirectorLibrary, Enter = () => ShowDirectorTab(DirectorTab.Background) },
            new() { Title = Loc.T("DirectorTour3DTitle"), Body = Loc.T("DirectorTour3DBody"),
                    Target = () => DirectorLibrary, Enter = () => ShowDirectorTab(DirectorTab.Stage) },
            new() { Title = Loc.T("DesignTourLyricsTitle"), Body = Loc.T("DesignTourLyricsBody"),
                    Target = () => VisualizerLyricsHandle, Enter = CloseVisualizerMenu },
            new() { Title = Loc.T("DesignTourCreditsTitle"), Body = Loc.T("DesignTourCreditsBody"),
                    Target = () => VisualizerCreditsHandle, Enter = CloseVisualizerMenu },
            new() { Title = Loc.T("DesignTourLayersTitle"), Body = Loc.T("DesignTourLayersBody"),
                    Target = () => DirectorInspector, Enter = () => OpenVisualizerMenu(VisualizerMenuKind.Lyrics) },
            new() { Title = Loc.T("DirectorTourTimelineTitle"), Body = Loc.T("DirectorTourTimelineBody"),
                    Target = () => DirectorInspector, Enter = () =>
                    {
                        _dockMotion = true;
                        if (Visualizer.Layers.FirstOrDefault() is { } layer) SelectLayer(layer.Id);
                        else CloseVisualizerMenu();
                    } },
            new() { Title = Loc.T("DesignTourSaveTitle"), Body = Loc.T("DesignTourSaveBody"),
                    Target = () => DirectorLibrary, Enter = () => ShowDirectorTab(DirectorTab.Designs) },
            new() { Title = Loc.T("DesignTourDoneTitle"), Body = Loc.T("DesignTourDoneBody"),
                    Target = () => VisualizerDoneButton, Enter = CloseVisualizerMenu },
        };
        StartTour(steps, completed =>
        {
            _settings.Settings.DesignTutorialDone = true;
            _settings.Settings.DirectorTourDone = true;
            _settings.ScheduleSave();
            Log.Write($"tour: design tour {(completed ? "completed" : "skipped")}");
        });
    }

    /// <summary>Snapshot QA: opens a tour at a given step.</summary>
    internal void DebugTour(string which, int step)
    {
        _tour?.Finish(completed: false);
        if (which == "design") StartDesignTour();
        else StartAppTour();
        _tour?.DebugShow(step);
    }

    internal void DebugWhatsNew(bool open)
    {
        if (open) ShowWhatsNew(null);
        else if (_whatsNew is not null)
        {
            RootGrid.Children.Remove(_whatsNew);
            _whatsNew = null;
        }
    }

    internal void DebugCloseTour() => _tour?.Finish(completed: false);
}
