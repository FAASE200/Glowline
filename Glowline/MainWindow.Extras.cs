using System;
using System.Linq;
using System.Windows;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// Settings for the "Extras" section (0.9.40) and romanization.
public partial class MainWindow
{
    /// <summary>Shows the current state of the extras in the UI.</summary>
    public void RefreshExtrasUi()
    {
        var s = _settings.Settings;
        var loading = _loading;
        _loading = true;
        RomanizationAutoRadio.IsChecked = s.Romanization == RomanizationMode.Auto;
        RomanizationOnRadio.IsChecked = s.Romanization == RomanizationMode.On;
        RomanizationOffRadio.IsChecked = s.Romanization == RomanizationMode.Off;
        HotkeysCheck.IsChecked = s.GlobalHotkeysEnabled;
        ObsCheck.IsChecked = s.ObsOverlayEnabled;
        ObsDesignPicker.Design = s.ObsOverlayDesign;
        ObsDesignPicker.Reveal(s.ObsOverlayEnabled, _revealAnimated);
        FloatingCheck.IsChecked = s.FloatingOverlayEnabled;
        FloatingDesignPicker.Design = s.FloatingOverlayDesign;
        FloatingDesignPicker.Reveal(s.FloatingOverlayEnabled, _revealAnimated);
        if (!_overlayPickersWired)
        {
            _overlayPickersWired = true;
            ObsDesignPicker.DesignChanged += n =>
            {
                _settings.Settings.ObsOverlayDesign = n;
                _settings.ScheduleSave();
                App.NowPlaying?.Apply(_settings.Settings);
            };
            FloatingDesignPicker.DesignChanged += n =>
            {
                _settings.Settings.FloatingOverlayDesign = n;
                _settings.ScheduleSave();
                FloatingOverlayWindow.Sync();
            };
        }
        DiscordCheck.IsChecked = s.DiscordPresenceEnabled && DiscordPresence.IsConfigured;
        DiscordCheck.IsEnabled = DiscordPresence.IsConfigured;
        DiscordLyricsCheck.IsChecked = s.DiscordShowLyrics;
        DiscordLyricsCheck.IsEnabled = DiscordPresence.IsConfigured;
        TranslationCheck.IsChecked = s.TranslationEnabled;
        FillChoices(ShareStyleCombo, s.ShareStyle, "ShareStyleCover", "ShareStyleGradient", "ShareStyleLight");
        FillChoices(ShareFormatCombo, s.ShareFormat, "ShareFormatPortrait", "ShareFormatStory", "ShareFormatSquare");
        _loading = loading;

        DiscordHint.Text = DiscordPresence.IsConfigured
            ? Loc.T("DiscordPresenceHint")
            : Loc.T("DiscordPresenceUnavailable");

        var hotkeys = App.Hotkeys;
        HotkeysList.Text = hotkeys is null
            ? ""
            : string.Join("\n", hotkeys.Hotkeys.Select(h =>
                $"{h.Gesture}  —  {Loc.T(h.LabelKey)}" +
                (s.GlobalHotkeysEnabled && !hotkeys.IsRegistered(h) ? "  " + Loc.T("HotkeyTaken") : "")));

        var overlay = App.NowPlaying?.Overlay;
        if (s.ObsOverlayEnabled && overlay is { IsRunning: true })
        {
            ObsUrlText.Text = overlay.Url;
            ObsCopyButton.IsEnabled = true;
        }
        else if (s.ObsOverlayEnabled && overlay?.LastError is { } error)
        {
            ObsUrlText.Text = Loc.F("ObsOverlayError", s.ObsOverlayPort);
            ObsCopyButton.IsEnabled = false;
            Log.Write("overlay ui: " + error);
        }
        else
        {
            ObsUrlText.Text = Loc.T("ObsOverlayOff");
            ObsCopyButton.IsEnabled = false;
        }
    }

    static void FillChoices(System.Windows.Controls.ComboBox combo, int selected, params string[] keys)
    {
        combo.Items.Clear();
        foreach (var key in keys) combo.Items.Add(Loc.T(key));
        combo.SelectedIndex = Math.Clamp(selected, 0, keys.Length - 1);
    }

    void Translation_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Settings.TranslationEnabled = TranslationCheck.IsChecked == true;
        _settings.ScheduleSave();
        _lyrics.RefreshTranslation();
    }

    void DiscordLyrics_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Settings.DiscordShowLyrics = DiscordLyricsCheck.IsChecked == true;
        _settings.ScheduleSave();
        App.NowPlaying?.Apply(_settings.Settings);
    }

    void ShareStyle_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || ShareStyleCombo.SelectedIndex < 0) return;
        _settings.Settings.ShareStyle = ShareStyleCombo.SelectedIndex;
        _settings.ScheduleSave();
    }

    void ShareFormat_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || ShareFormatCombo.SelectedIndex < 0) return;
        _settings.Settings.ShareFormat = ShareFormatCombo.SelectedIndex;
        _settings.ScheduleSave();
    }

    void Romanization_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Settings.Romanization = RomanizationOnRadio.IsChecked == true ? RomanizationMode.On
            : RomanizationOffRadio.IsChecked == true ? RomanizationMode.Off
            : RomanizationMode.Auto;
        _settings.ScheduleSave();
        _lyrics.RefreshDisplayLines();
    }

    void Hotkeys_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Settings.GlobalHotkeysEnabled = HotkeysCheck.IsChecked == true;
        _settings.ScheduleSave();
        App.Hotkeys?.Apply(_settings.Settings.GlobalHotkeysEnabled);
        RefreshExtrasUi();
    }

    void ShareFolder_Click(object sender, RoutedEventArgs e) => FullscreenWindow.OpenShareFolder();

    void ShareNow_Click(object sender, RoutedEventArgs e) => App.Primary?.ShareLine();

    void Obs_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Settings.ObsOverlayEnabled = ObsCheck.IsChecked == true;
        _settings.ScheduleSave();
        App.NowPlaying?.Apply(_settings.Settings);
        _revealAnimated = true;
        RefreshExtrasUi();
        _revealAnimated = false;
    }

    bool _overlayPickersWired, _revealAnimated;

    void Floating_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Settings.FloatingOverlayEnabled = FloatingCheck.IsChecked == true;
        _settings.ScheduleSave();
        FloatingOverlayWindow.Sync();
        _revealAnimated = true;
        RefreshExtrasUi();
        _revealAnimated = false;
    }

    void ObsCopy_Click(object sender, RoutedEventArgs e)
    {
        var overlay = App.NowPlaying?.Overlay;
        if (overlay is not { IsRunning: true }) return;
        try
        {
            Clipboard.SetText(overlay.Url);
            App.Tray?.Say(Loc.T("ObsLinkCopied"));
        }
        catch (Exception ex)
        {
            Log.Write("obs copy: " + ex.Message);
        }
    }

    void Discord_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Settings.DiscordPresenceEnabled = DiscordCheck.IsChecked == true;
        _settings.ScheduleSave();
        App.NowPlaying?.Apply(_settings.Settings);
    }
}
