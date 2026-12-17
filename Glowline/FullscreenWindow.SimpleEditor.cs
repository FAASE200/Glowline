using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The small editor of Glowline: a panel over the design itself with what most people change. Everything else (layers,
// animations, effects) is in Glowline Director, which has a card of its own here.
public partial class FullscreenWindow
{
    internal enum SimpleTab { Look, Background, Lyrics, Song }

    internal const string DirectorPage = "https://www.glowline.download/director";

    Border? _simpleEditor;
    SimpleTab _simpleTab = SimpleTab.Look;
    readonly Dictionary<SimpleTab, StackPanel> _simplePages = new();
    ScrollViewer? _simpleScroll;
    Button? _simpleUndo, _simpleRedo;
    /// <summary>How everything was when the editor was opened, for "Discard".</summary>
    (DesignVisualizer Design, DesignFile File)? _simpleStart;
    Task _simpleSave = Task.CompletedTask;

    /// <summary>The pencil of Glowline: edits the design on the screen, or starts one when there is none.</summary>
    void OpenSimpleEditor()
    {
        if (App.IsDirector || _visualizerEditing) return;
        _simpleStart = (CloneVisualizer(Visualizer), OpenDesign);
        if (!Visualizer.Enabled)
        {
            Visualizer.CopyFrom(new DesignVisualizer { BackgroundKind = VisualizerBackgroundKind.Cover });
            Visualizer.Enabled = true;
            _openDesign = new DesignFile();
            SetActiveDesignId("");
            App.PersistActiveDesign();
            OnDesignChanged();
            ReapplyWholeVisualizer();
        }
        BeginVisualizerEditing();
    }

    void ShowSimpleEditor(bool open)
    {
        if (App.IsDirector || open == (_simpleEditor is not null)) return;
        CloseColorPicker();
        _visualizerLoaders.Clear();
        if (!open)
        {
            ChromeLayer.Children.Remove(_simpleEditor);
            _simpleEditor = null;
            _simplePages.Clear();
            (_simpleScroll, _simpleUndo, _simpleRedo, _simpleStart) = (null, null, null, null);
            // What was done in one round is not undone in the next.
            _visualizerUndo.Clear();
            _visualizerRedo.Clear();
            (_visualizerLastState, _visualizerLastFile, _visualizerLastJson) = (null, null, "");
            return;
        }
        _simpleEditor = BuildSimpleEditor();
        ChromeLayer.Children.Add(_simpleEditor);
        ShowSimpleTab(_simpleTab);
        UpdateUndoButtons();
    }

    Border BuildSimpleEditor()
    {
        var undo = _simpleUndo = IconButton("", "VisualizerUndoTip", UndoVisualizer);
        var redo = _simpleRedo = IconButton("", "DirectorRedoTip", RedoVisualizer);
        var side = IconButton("", "SimpleSide", () =>
        {
            if (_simpleEditor is { } panel) PlaceSimpleEditor(panel, right: panel.HorizontalAlignment == HorizontalAlignment.Left);
        });
        var head = new DockPanel();
        foreach (var button in new[] { side, redo, undo })
        {
            DockPanel.SetDock(button, Dock.Right);
            head.Children.Add(button);
        }
        head.Children.Add(new TextBlock { Text = Loc.T("VisualizerEdit"), FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

        var tabs = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        VizSegments(tabs, null, new (SimpleTab, object)[]
        {
            (SimpleTab.Look, Loc.T("SimpleTabLook")),
            (SimpleTab.Background, Loc.T("VisualizerBackground")),
            (SimpleTab.Lyrics, Loc.T("VisualizerLyrics")),
            (SimpleTab.Song, Loc.T("SimpleTabSong")),
        }, 4, () => _simpleTab, ShowSimpleTab);

        var pages = new StackPanel { Margin = new Thickness(0, 0, 12, 4) };
        foreach (var (tab, build) in new (SimpleTab, Action<Panel>)[]
                 {
                     (SimpleTab.Look, BuildSimpleLook), (SimpleTab.Background, BuildSimpleBackground),
                     (SimpleTab.Lyrics, BuildSimpleLyrics), (SimpleTab.Song, BuildSimpleSong),
                 })
        {
            var page = new StackPanel { Visibility = Visibility.Collapsed };
            build(page);
            _simplePages[tab] = page;
            pages.Children.Add(page);
        }
        _simpleScroll = new ScrollViewer
        {
            Content = pages, Margin = new Thickness(0, 4, -12, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
        };

        var discard = new Button { Content = Loc.T("SimpleDiscard"), ToolTip = Loc.T("SimpleDiscardTip"), Padding = new Thickness(10, 8, 10, 9), Margin = new Thickness(0, 0, 4, 0), FontSize = 13, Style = (Style)FindResource("SettingsAction") };
        var done = new Button { Content = Loc.T("TourDone"), Padding = new Thickness(10, 8, 10, 9), Margin = new Thickness(4, 0, 0, 0), FontSize = 13, Style = (Style)FindResource("SettingsPrimaryAction") };
        discard.Click += (_, __) => DiscardSimpleEdit();
        done.Click += (_, __) => EndVisualizerEditing();
        var foot = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 0), Children = { discard, done } };

        var body = new DockPanel { Margin = new Thickness(18, 14, 18, 16) };
        foreach (var (part, dock) in new (UIElement, Dock)[] { (head, Dock.Top), (tabs, Dock.Top), (foot, Dock.Bottom), (DirectorCard(), Dock.Bottom) })
        {
            DockPanel.SetDock(part, dock);
            body.Children.Add(part);
        }
        body.Children.Add(_simpleScroll);

        var panel = new Border
        {
            Width = 372, VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1), Child = body,
            Effect = new DropShadowEffect { BlurRadius = 50, ShadowDepth = 12, Opacity = 0.4, Color = Colors.Black, RenderingBias = RenderingBias.Performance },
        };
        panel.SetResourceReference(Border.BackgroundProperty, "SettingsPaper");
        panel.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");
        panel.SetResourceReference(Border.CornerRadiusProperty, "UiRadiusPanel");
        panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "SettingsInk");
        panel.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "UiFontFamily");
        Panel.SetZIndex(panel, 20);
        PlaceSimpleEditor(panel, right: true);
        return panel;
    }

    /// <summary>On either side, so that it never has to cover what is being placed.</summary>
    static void PlaceSimpleEditor(Border panel, bool right)
    {
        panel.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        panel.Margin = new Thickness(22, right ? 74 : 22, 22, 22);
    }

    Button IconButton(string glyph, string tipKey, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13 },
            Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), ToolTip = Loc.T(tipKey), Style = (Style)FindResource("SettingsAction"),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, Loc.T(tipKey));
        button.Click += (_, __) => click();
        return button;
    }

    void ShowSimpleTab(SimpleTab tab)
    {
        if (_simplePages.Count == 0) return;
        CloseColorPicker();
        _simpleTab = tab;
        foreach (var (key, page) in _simplePages) page.Visibility = key == tab ? Visibility.Visible : Visibility.Collapsed;
        _simpleScroll?.ScrollToTop();
        RefreshVisualizerLoaders();
    }

    // ------------------------------------------------------------------ the four pages

    void BuildSimpleLook(Panel host)
    {
        host.Children.Add(VizLabel("VisualizerTemplates", "VisualizerTemplatesTip"));
        var templates = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var template in VisualizerTemplates.All) templates.Children.Add(CreateTemplateCard(template, 100));
        host.Children.Add(templates);
        ShowTemplatePictures(templates);

        host.Children.Add(VizLabel("SimpleColors"));
        var palettes = new UniformGrid { Columns = 4, Margin = new Thickness(0, 6, -5, 0) };
        foreach (var palette in ScenePalette.All) palettes.Children.Add(SmallPalette(palette));
        host.Children.Add(palettes);
    }

    void BuildSimpleBackground(Panel host)
    {
        void Use(VisualizerBackgroundKind kind)
        {
            Visualizer.BackgroundFile = "";
            Visualizer.BackgroundKind = kind;
            OnVisualizerEdited(reloadBackground: true);
            RefreshVisualizerLoaders();
        }
        var pick = WideButton("VisualizerPickFile", () => _ = PickVisualizerBackgroundAsync());
        pick.Margin = new Thickness(0, 12, 0, 0);
        host.Children.Add(pick);
        host.Children.Add(VizHint("VisualizerPickFileHint"));
        var cover = WideButton("VisualizerCover", () => Use(VisualizerBackgroundKind.Cover));
        cover.ToolTip = Loc.T("VisualizerCoverTip");
        cover.Margin = new Thickness(0, 10, 0, 0);
        _visualizerLoaders.Add(() => MarkSelected(cover, Visualizer.BackgroundKind == VisualizerBackgroundKind.Cover, 2));
        host.Children.Add(cover);
        DockColor(host, "VisualizerColor", () => Visualizer.BackgroundKind == VisualizerBackgroundKind.Color ? Visualizer.BackgroundColor : "", hex =>
        {
            Visualizer.BackgroundColor = hex;
            // One plain color, not half of the gradient of a template.
            Visualizer.BackgroundColor2 = "";
            Use(VisualizerBackgroundKind.Color);
        });
        VizSlider(host, "VisualizerDim", 0, 85, () => Visualizer.BackgroundDim * 100, value =>
        {
            Visualizer.BackgroundDim = Math.Round(value) / 100;
            VisualizerDim.Opacity = Visualizer.BackgroundDim;
            PersistVisualizer();
        }, Percent);
        var picture = new StackPanel();
        VizSlider(picture, "VisualizerBackgroundBlur", 0, 30, () => Visualizer.BackgroundBlur, value =>
        {
            Visualizer.BackgroundBlur = Math.Round(value);
            BackgroundOptionChanged();
        }, v => v.ToString("0", CultureInfo.CurrentCulture));
        VizSlider(picture, "VisualizerZoom", 100, 300, () => Visualizer.BackgroundZoom * 100, value =>
        {
            Visualizer.BackgroundZoom = value / 100;
            BackgroundOptionChanged();
        }, Percent);
        picture.Children.Add(VizHint("VisualizerFrameHint"));
        _visualizerLoaders.Add(() => picture.Visibility =
            Visualizer.BackgroundKind != VisualizerBackgroundKind.Cover && VisualizerHasFile() ? Visibility.Visible : Visibility.Collapsed);
        host.Children.Add(picture);
    }

    void BuildSimpleLyrics(Panel host)
    {
        VizSlider(host, "Size", LyricsStudioLimits.Scale.Min * 100, LyricsStudioLimits.Scale.Max * 100, () => Visualizer.LyricsScale * 100, value =>
        {
            Visualizer.LyricsScale = Math.Round(value) / 100;
            ApplyTextStyle(force: false);
            PersistVisualizer();
        }, Percent);
        host.Children.Add(VizLabel("VisualizerLyricsFont"));
        var fonts = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var chips = new List<(Button Chip, string Family)>();
        foreach (var (family, label) in VisualizerFontChoices)
        {
            var chip = new Button
            {
                Content = family.Length == 0 ? Loc.T("VisualizerFontDesign") : label,
                FontFamily = new FontFamily(family.Length == 0 ? "Segoe UI Variable Display, Segoe UI" : family + ", Segoe UI"),
                FontSize = 13, Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(0, 0, 6, 6), Style = (Style)FindResource("SettingsAction"),
            };
            chip.Click += (_, __) =>
            {
                SetVisualizerFont(family, "");
                RefreshVisualizerLoaders();
            };
            chips.Add((chip, family));
            fonts.Children.Add(chip);
        }
        _visualizerLoaders.Add(() =>
        {
            foreach (var (chip, family) in chips)
                MarkSelected(chip, Visualizer.LyricsFontFile.Length == 0 && string.Equals(family, Visualizer.LyricsFont, StringComparison.OrdinalIgnoreCase), 2);
        });
        host.Children.Add(fonts);
        VizSegments(host, "VisualizerAlign", AlignOptions(), 3, () => Visualizer.LyricsAlign, value =>
        {
            Visualizer.LyricsAlign = value;
            LyricsTextOptionChanged();
        });
        DockColor(host, "VisualizerTextColor", LyricsInkHex, SetLyricsInk, "VisualizerTextAuto");
        VizSwitch(host, "VisualizerBackdrop", () => Visualizer.LyricsBackdrop, SetVisualizerBackdrop, "VisualizerBackdropTip");
        var center = WideButton("VisualizerCenterLyrics", () =>
        {
            (Visualizer.LyricsX, Visualizer.LyricsY) = (0.5, 0.55);
            LayoutVisualizer();
            PersistVisualizer();
        });
        center.Margin = new Thickness(0, 14, 0, 0);
        host.Children.Add(center);
        host.Children.Add(VizHint("VisualizerDragHint"));
    }

    void BuildSimpleSong(Panel host)
    {
        VizSwitch(host, "VisualizerShowCredits", () => Visualizer.ShowCredits, SetCreditsVisible);
        VizSlider(host, "Size", 12, 48, () => Visualizer.CreditsSize, value =>
        {
            Visualizer.CreditsSize = Math.Round(value);
            ApplyVisualizerCreditsStyle();
            PersistVisualizer();
        }, Pixels);
        DockColor(host, "VisualizerCreditsColor", () => Visualizer.CreditsColor, hex =>
        {
            Visualizer.CreditsColor = hex;
            ApplyVisualizerCreditsStyle();
            PersistVisualizer();
        }, "VisualizerSameAsText");
        host.Children.Add(VizHint("SimpleSongHint"));
    }

    // ------------------------------------------------------------------ Glowline Director

    /// <summary>A quiet word about the big editor: a link to its page, and a button when it is on this computer.</summary>
    Border DirectorCard()
    {
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = "Glowline Director", FontSize = 13, FontWeight = FontWeights.SemiBold });
        var about = new TextBlock { Text = Loc.T("DirectorAdBody"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        about.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        words.Children.Add(about);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        Button Add(string key, Action click)
        {
            var button = new Button { Content = Loc.T(key), FontSize = 12, Padding = new Thickness(12, 5, 12, 6), Margin = new Thickness(0, 0, 6, 0), Style = (Style)FindResource("SettingsAction") };
            button.Click += (_, __) => click();
            actions.Children.Add(button);
            return button;
        }
        Add("DirectorAdMore", OpenDirectorPage).ToolTip = "www.glowline.download";
        if (AppPair.Find(AppPair.Editor) is not null) Add("DirectorAdOpen", () => _ = LeaveForDirectorAsync());
        words.Children.Add(actions);
        var card = new Border { Padding = new Thickness(14, 11, 14, 12), Margin = new Thickness(0, 12, 0, 0), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = words };
        card.SetResourceReference(Border.BackgroundProperty, "SettingsGlassFill");
        card.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");
        return card;
    }

    static void OpenDirectorPage()
    {
        if (App.SnapshotMode) return;
        try
        {
            using var started = Process.Start(new ProcessStartInfo(DirectorPage) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write("Director page: " + ex.Message);
        }
    }

    async Task LeaveForDirectorAsync()
    {
        await FinishSimpleEditAsync();
        await EditInDirectorAsync();
    }

    // ------------------------------------------------------------------ the end

    Task FinishSimpleEditAsync()
    {
        EndVisualizerEditing();
        return _simpleSave;
    }

    /// <summary>Keeps in the library what was changed: over the design that was open, or as a new one.</summary>
    async Task KeepSimpleEditAsync(DesignVisualizer before, DesignVisualizer now, DesignFile file, byte[]? preview)
    {
        if (before.Enabled && file.Id.Length > 0 && VisualizerJson(before) == VisualizerJson(now)) return;
        try
        {
            if (file.Id.Length > 0 && File.Exists(_visualizerLibrary.FileOf(file.Id))) await _visualizerLibrary.ReplaceAsync(file.Id, now, preview);
            else
            {
                var saved = await _visualizerLibrary.SaveAsync(SuggestVisualizerName(), now, preview);
                // Another design may have been chosen while this one was being written.
                if (ReferenceEquals(OpenDesign, file)) SetActiveDesignId(saved.Id);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write("keep design: " + ex.Message);
            App.Tray?.Say(ex.Message);
        }
    }

    /// <summary>Everything as it was before the editor was opened.</summary>
    void DiscardSimpleEdit()
    {
        if (_simpleStart is not { } start) return;
        _visualizerUndoing = true;
        try
        {
            Visualizer.CopyFrom(start.Design);
            Visualizer.Enabled = start.Design.Enabled;
            _openDesign = start.File;
            SetActiveDesignId(start.File.Id);
            if (start.Design.Enabled) ReapplyWholeVisualizer();
            EndVisualizerEditing(persist: false);
            if (!start.Design.Enabled) OnDesignChanged();
        }
        finally
        {
            _visualizerUndoing = false;
        }
        App.PersistActiveDesign();
    }

    // ------------------------------------------------------------------ checks

    internal void DebugSimpleTab(string tab) => ShowSimpleTab(Enum.Parse<SimpleTab>(tab));

    internal void DebugSimpleOpen() => OpenSimpleEditor();

    internal Task DebugSimpleDone() => FinishSimpleEditAsync();

    internal async Task<List<string>> DebugSimpleAsync()
    {
        var fail = new List<string>();
        void Check(bool ok, string what) { if (!ok) fail.Add(what); }
        async Task<int> Count() => (await _visualizerLibrary.ListAsync()).Count;
        void Nothing()
        {
            Visualizer.CopyFrom(new DesignVisualizer());
            Visualizer.Enabled = false;
            SetActiveDesignId("");
            OnDesignChanged();
        }
        Nothing();
        var had = await Count();

        OpenSimpleEditor();
        Check(_visualizerEditing && _visualizerActive && _simpleEditor is not null && !_directorOpen, "the small editor opens over the design");
        Check(Visualizer.BackgroundKind == VisualizerBackgroundKind.Cover, "a new design starts from the cover");
        Check(_simplePages.Count == 4 && _simplePages.Values.Count(p => p.Visibility == Visibility.Visible) == 1, "one page at a time");
        DiscardSimpleEdit();
        Check(!_visualizerEditing && !Visualizer.Enabled && !_visualizerActive && _simpleEditor is null, "discard goes back to the default look");
        Check(await Count() == had, "and keeps nothing");

        OpenSimpleEditor();
        await ApplyVisualizerTemplate(VisualizerTemplates.All[0]);
        Check(_visualizerEditing && _visualizerUndo.Count > 0 && _simpleUndo!.IsEnabled, "a template can be undone");
        await Task.Delay(800);
        var ink = LyricsInkHex();
        SetLyricsInk("#FFD54F");
        Check(LyricsInkHex() == "#FFD54F", "color of the lyrics");
        UndoVisualizer();
        Check(LyricsInkHex() == ink, "undo");
        RedoVisualizer();
        Check(LyricsInkHex() == "#FFD54F", "redo");
        Check(_scene.Values.All(item => !item.Root.IsHitTestVisible), "the layers are not taken by the mouse");
        await FinishSimpleEditAsync();
        Check(!_visualizerEditing && _visualizerActive && await Count() == had + 1 && OpenDesign.Id.Length > 0, "done keeps it in the library");

        var id = OpenDesign.Id;
        OpenSimpleEditor();
        await FinishSimpleEditAsync();
        Check(await Count() == had + 1, "nothing changed, nothing kept");
        OpenSimpleEditor();
        Visualizer.BackgroundDim = 0.42;
        PersistVisualizer();
        await FinishSimpleEditAsync();
        Check(await Count() == had + 1 && OpenDesign.Id == id && Math.Abs((await _visualizerLibrary.LoadAsync(id)).BackgroundDim - 0.42) < 1e-9, "changes go over the same design");
        OpenSimpleEditor();
        Visualizer.BackgroundDim = 0.1;
        PersistVisualizer();
        DiscardSimpleEdit();
        Check(_visualizerActive && Math.Abs(Visualizer.BackgroundDim - 0.42) < 1e-9 && OpenDesign.Id == id, "discard brings the design back");
        Nothing();
        return fail;
    }
}
