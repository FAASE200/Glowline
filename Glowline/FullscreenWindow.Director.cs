using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

// The two programs: here is what the window of Glowline Director does that the one of Glowline does not (a normal window
// that opens straight into editing), and how a design goes from one to the other.
public partial class FullscreenWindow
{
    /// <summary>The design that is open. Every step that can be undone knows which one it belongs to, so that going back never saves over another.</summary>
    sealed class DesignFile
    {
        /// <summary>Its place in the library; empty until it is saved.</summary>
        public string Id = "", Name = "";
        /// <summary>How it was when it was saved or opened.</summary>
        public string? Saved;
    }

    DesignFile? _openDesign;
    DesignFile OpenDesign => _openDesign ??= new DesignFile { Id = _settings.Settings.ActiveDesignId };

    static readonly string EmptyDesign = VisualizerJson(new DesignVisualizer { Enabled = true });

    /// <summary>There is something in the design that is not in its file.</summary>
    bool DesignChanged => _visualizerEditing && _visualizerLastJson.Length > 0 && _visualizerLastJson != (OpenDesign.Saved ?? EmptyDesign);

    /// <summary>Before another design takes the place of this one. False when the user would rather stay.</summary>
    async Task<bool> LeaveDesignAsync()
    {
        if (!App.IsDirector || App.SnapshotMode) return true;
        RecordVisualizerUndo();
        if (!DesignChanged) return true;
        var name = OpenDesign.Name.Length > 0 ? OpenDesign.Name : Loc.T("DirectorUntitled");
        return MessageBox.Show(this, Loc.F("DirectorLeave", name), App.ProductName, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => await SaveDesignAsync() is not null,
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    /// <summary>After a start, what the open design looks like in its file.</summary>
    async Task ReadOpenDesignAsync()
    {
        var file = OpenDesign;
        if (file.Id.Length == 0 || !File.Exists(_visualizerLibrary.FileOf(file.Id))) return;
        try
        {
            var saved = CloneVisualizer(await _visualizerLibrary.LoadAsync(file.Id));
            saved.Enabled = true;
            file.Saved ??= VisualizerJson(saved);
            UpdateDirectorSong();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Write("open design: " + ex.Message);
        }
    }

    public void OpenDirector()
    {
        if (_isOpen) return;
        _isOpen = true;
        _windowed = true;
        SyncFrameLoop();
        Title = App.ProductName;
        (WindowStyle, ResizeMode, Topmost, ShowInTaskbar) = (WindowStyle.SingleBorderWindow, ResizeMode.CanResize, false, true);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        (Width, Height) = (1440, 900);
        Show();
        WindowState = WindowState.Maximized;
        ApplyDarkTitleBar();
        // What belongs to the player is not here.
        ShareButton.Visibility = SettingsButton.Visibility = CloseButton.Visibility = Visibility.Collapsed;
        RefreshPrimaryContent();
        UpdateWindowModeUi();
        BeginVisualizerEditing();
        Activate();
        _ = ReadOpenDesignAsync();
    }

    /// <summary>The design over the whole screen, as it plays; Esc brings the editor back.</summary>
    void ShowWholeScreen(bool on)
    {
        if (!App.IsDirector || App.SnapshotMode) return;
        if (_lyrics.OnSample) _lyrics.PlaySample(on || LoopsRun, on ? 0 : SampleSong.Rest);
        var state = WindowState;
        WindowState = WindowState.Normal;
        WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = on ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = on || _wasMaximized ? WindowState.Maximized : WindowState.Normal;
        if (on) _wasMaximized = state == WindowState.Maximized;
        else ApplyDarkTitleBar();
    }

    bool _wasMaximized = true;

    /// <summary>The keys of the Director outside the editor: every one that leaves goes back to it.</summary>
    bool HandleDirectorPreviewKey(Key key)
    {
        if (_visualizerEditing) return key is Key.Escape;
        if (key is not (Key.Escape or Key.F11 or Key.Enter)) return key is Key.Left or Key.Right or Key.Space;
        BeginVisualizerEditing();
        return true;
    }

    // ------------------------------------------------------------------ files

    async Task NewDesignAsync()
    {
        EndHandling(keep: false);
        if (!await LeaveDesignAsync()) return;
        RecordVisualizerUndo();
        var fresh = new DesignVisualizer { Enabled = true };
        Visualizer.CopyFrom(fresh);
        _openDesign = new DesignFile();
        SetActiveDesignId("");
        SelectLayer(null);
        ReapplyWholeVisualizer();
        UpdateDirectorSong();
        Say(Loc.T("DirectorNewDone"));
    }

    /// <summary>Saves over the design that is open, or as a new one the first time. Returns where it is, or null.</summary>
    async Task<string?> SaveDesignAsync()
    {
        if (_visualizerLibraryBusy) return null;
        EndHandling(keep: true);
        var id = _settings.Settings.ActiveDesignId;
        var path = id.Length > 0 ? _visualizerLibrary.FileOf(id) : null;
        if (path is null || !File.Exists(path))
        {
            if (string.IsNullOrWhiteSpace(VisualizerLibraryName.Text)) VisualizerLibraryName.Text = SuggestVisualizerName();
            await SaveVisualizerToLibraryAsync();
            id = _settings.Settings.ActiveDesignId;
            path = id.Length > 0 ? _visualizerLibrary.FileOf(id) : null;
        }
        else await RunLibraryActionAsync(async () =>
        {
            var json = VisualizerJson(Visualizer);
            await _visualizerLibrary.ReplaceAsync(id, Visualizer, CaptureVisualizerPreview());
            OpenDesign.Saved = json;
        });
        if (path is null || !File.Exists(path) || OpenDesign.Saved != VisualizerJson(Visualizer)) return null;
        UpdateDirectorSong();
        Say(Loc.F("DirectorSaved", OpenDesign.Name));
        return path;
    }

    /// <summary>Saves the design and shows it in Glowline.</summary>
    async Task SendToGlowlineAsync()
    {
        if (await SaveDesignAsync() is not { } path || App.SnapshotMode) return;
        if (AppPair.Open(AppPair.Player, path)) Say(Loc.F("DirectorSent", OpenDesign.Name));
        else MessageBox.Show(this, Loc.T("DirectorNoGlowline"), App.ProductName, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    System.Windows.Threading.DispatcherTimer? _sayTimer;

    /// <summary>A short word in the bar at the bottom; the keys come back after a moment.</summary>
    void Say(string text)
    {
        if (!_directorOpen) return;
        _sayTimer?.Stop();
        DirectorHints.Text = text;
        DirectorHints.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "SettingsInk");
        _sayTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _sayTimer.Tick += (_, __) =>
        {
            _sayTimer?.Stop();
            _sayTimer = null;
            ShowHints();
        };
        _sayTimer.Start();
    }

    // ------------------------------------------------------------------ from Glowline to the Director

    bool _openingDirector;

    /// <summary>In Glowline: opens the Director with the design on the screen, which is saved first if it is nowhere else.</summary>
    async Task EditInDirectorAsync()
    {
        if (_openingDirector) return;
        _openingDirector = true;
        try
        {
            string? path = null;
            if (Visualizer.Enabled)
            {
                var id = _settings.Settings.ActiveDesignId;
                if (id.Length == 0 || !File.Exists(_visualizerLibrary.FileOf(id)) || !await SameAsSavedAsync(id))
                {
                    var saved = await _visualizerLibrary.SaveAsync(SuggestVisualizerName(), Visualizer, _visualizerActive ? CaptureVisualizerPreview() : null);
                    SetActiveDesignId(id = saved.Id);
                }
                path = _visualizerLibrary.FileOf(id);
            }
            if (App.SnapshotMode) return;
            if (AppPair.Open(AppPair.Editor, path))
            {
                // The editor would open behind a window that stays in front of everything.
                if (!_windowed) SetFullscreenMode(false);
                return;
            }
            MessageBox.Show(this, Loc.T("EditorMissing"), Loc.T("AppName"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Write("edit in the Director: " + ex.Message);
            MessageBox.Show(this, ex.Message, Loc.T("Designer.Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _openingDirector = false;
        }
    }

    /// <summary>The design on the screen is the one saved under this name, with no change since.</summary>
    async Task<bool> SameAsSavedAsync(string id)
    {
        static string Same(DesignVisualizer v)
        {
            var copy = CloneVisualizer(v);
            copy.Enabled = true;
            return VisualizerJson(copy);
        }
        try
        {
            return Same(await _visualizerLibrary.LoadAsync(id)) == Same(Visualizer);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Write("saved design: " + ex.Message);
            return false;
        }
    }
}
