using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

public partial class App : Application
{
    Mutex? _mutex;
    EventWaitHandle? _showEvent;
    Thread? _showThread;
    bool _restoreDesignOnExit;
    DesignProfile? _originalDesign;

    public static bool IsExiting { get; set; }
    public static bool SnapshotMode { get; private set; }
    public static SettingsService Settings { get; private set; } = null!;
    public static DesignService Designs { get; private set; } = null!;
    public static LrcLibClient Client { get; private set; } = null!;
    public static LyricsService Lyrics { get; private set; } = null!;
    public static MediaSessionService Media { get; private set; } = null!;
    public static CoverArtService CoverArt { get; private set; } = null!;
    public static AnimatedArtworkService AnimatedCover { get; private set; } = null!;
    public static UpdateService? Updates { get; private set; }
    public static SoundSenseService? SoundSense { get; private set; }
    public static MainWindow? MainWindowRef { get; private set; }
    public static FullscreenWindow? Primary { get; private set; }
    public static GlobalHotkeyService? Hotkeys { get; private set; }
    public static NowPlayingHub? NowPlaying { get; private set; }

    /// <summary>Low resources mode: blur, glow, particles, SoundSense and animated covers stay off and the frame rate is capped.</summary>
    public static bool LowResources => Settings?.Settings.LowResourceMode == true;

    public static bool SoundSenseOn => Settings.Settings.SoundSenseEnabled && !LowResources;

    public static bool AnimatedCoversOn => Settings.Settings.AnimatedCoversEnabled && !LowResources;

    public static event Action? LowResourcesChanged;

    public static void SetLowResources(bool on)
    {
        if (Settings.Settings.LowResourceMode == on) return;
        Settings.Settings.LowResourceMode = on;
        Settings.Settings.LowResourceModeDecided = true;
        Settings.ScheduleSave();
        Log.Write($"low resources mode {(on ? "on" : "off")}");
        SoundSense?.SetEnabled(SoundSenseOn);
        LowResourcesChanged?.Invoke();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Avoid blocking gen2 collections while lyrics animate; the app's heap is small.
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        var dataDirOverride = Environment.GetEnvironmentVariable("GLOWLINE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(dataDirOverride))
            StoragePaths.DataDirectory = dataDirOverride;
        if (Services.Mcp.McpProcess.Asked(e.Args))
        {
            // Started by an AI app: no window and no settings, only its standard input and output.
            try { Task.Run(Services.Mcp.McpProcess.RunAsync).GetAwaiter().GetResult(); }
            catch (Exception ex) { Log.Write("mcp process: " + ex.Message); }
            Environment.Exit(0);
            return;
        }
        if (string.IsNullOrWhiteSpace(dataDirOverride)) LegacyMigration.Run();
        Loc.Initialize(AppLanguage.English);

        var applyTarget = GetArgValue(e.Args, "--apply-update");
        if (!string.IsNullOrEmpty(applyTarget))
        {
            UpdateService.RunApplyUpdate(
                applyTarget,
                GetArgValue(e.Args, "--wait-pid"),
                e.Args.Any(a => string.Equals(a, "--restart", StringComparison.OrdinalIgnoreCase)));
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var code = SelfTest.Run();
            Shutdown(code);
            return;
        }

        var snapshotDir = GetArgValue(e.Args, "--snapshot");
        SnapshotMode = snapshotDir is not null;
        var seekProbe = e.Args.Any(a => string.Equals(a, "--seekprobe", StringComparison.OrdinalIgnoreCase));

        if (!SnapshotMode && !seekProbe)
        {
            _mutex = new Mutex(true, "Glowline_SingleInstance", out var createdNew);
            if (!createdNew)
            {
                // Started by double-clicking a .glow file while Glowline is running: hand the file over.
                var requested = GlowFileAssociation.FromArguments(e.Args);
                if (requested is not null) GlowOpenRequests.Post(requested);
                for (var i = 0; i < 20; i++)
                {
                    try
                    {
                        using var show = EventWaitHandle.OpenExisting("Glowline_Show");
                        show.Set();
                        break;
                    }
                    catch (WaitHandleCannotBeOpenedException)
                    {
                        Thread.Sleep(50);
                    }
                    catch
                    {
                        break;
                    }
                }
                Shutdown();
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Glowline_Show");
            _showThread = new Thread(() =>
            {
                try
                {
                    while (_showEvent.WaitOne())
                    {
                        if (IsExiting) break;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            ShowPrimaryWindow();
                            foreach (var file in GlowOpenRequests.TakeAll())
                                if (Primary is { } window) _ = window.OpenGlowFileAsync(file);
                        }));
                    }
                }
                catch
                {
                }
            })
            {
                IsBackground = true,
            };
            _showThread.Start();
        }

        // A short loading screen, unless this is a tool run (probes, snapshots) or a quiet start with Windows.
        var toolRun = e.Args.Any(a => a.StartsWith("--", StringComparison.Ordinal) &&
            !a.Equals("--soft", StringComparison.OrdinalIgnoreCase) && !a.Equals("--hard", StringComparison.OrdinalIgnoreCase));
        if (!SnapshotMode && !seekProbe && !toolRun) SplashScreen.Show();
        var openOnStart = GlowFileAssociation.FromArguments(e.Args);

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write("Unhandled: " + args.Exception);
            args.Handled = true;
        };

        Settings = new SettingsService();
        ThemePaletteService.SetInterfaceTheme(Settings.Settings.InterfaceTheme);
        ThemePaletteService.SetEnabled(Settings.Settings.CoverPaletteEnabled);
        var migrated = false;
        if (Settings.Settings.SchemaVersion < 3)
        {
            if (Settings.Settings.LyricsSource != LyricSource.Lrclib)
                Settings.Settings.LyricsSource = LyricSource.Lrcmux;
            Settings.Settings.SchemaVersion = 3;
            migrated = true;
        }
        if (Settings.Settings.SchemaVersion < 4)
        {
            // The previous version turned on software rendering by default,
            // which on most machines only lowers the frame rate.
            if (Settings.Settings.SoftwareRendering)
            {
                Settings.Settings.SoftwareRendering = false;
                Log.Write("settings: software rendering turned off during migration");
            }
            Settings.Settings.SchemaVersion = 4;
            migrated = true;
        }
        if (migrated) Settings.Save();

        if (Settings.IsFirstRun && !SnapshotMode)
        {
            // A new install speaks the language Windows is set to, when Glowline has it.
            Settings.Settings.Language = Loc.FromCulture(System.Globalization.CultureInfo.CurrentUICulture);
            Settings.ScheduleSave();
            Log.Write($"language: {Settings.Settings.Language} from Windows ({System.Globalization.CultureInfo.CurrentUICulture.Name})");
        }
        Loc.SetLanguage(Settings.Settings.Language);
        if (!Settings.Settings.LowResourceModeDecided && !SnapshotMode)
        {
            // First launch: pick the mode that suits this computer. The user can change it in the settings.
            Settings.Settings.LowResourceMode = DeviceProfile.IsLowEnd(out var device);
            Settings.Settings.LowResourceModeDecided = true;
            Settings.ScheduleSave();
            Log.Write($"low resources mode {(Settings.Settings.LowResourceMode ? "on" : "off")} for this device ({device})");
        }
        UiMotion.Register();
        var qaLanguage = Environment.GetEnvironmentVariable("GLOWLINE_QA_LANG");
        if (!string.IsNullOrWhiteSpace(qaLanguage))
        {
            var option = Loc.Languages.FirstOrDefault(l =>
                string.Equals(l.Code, qaLanguage, StringComparison.OrdinalIgnoreCase));
            if (option is not null) Loc.SetLanguage(option.Language);
        }
        Designs = new DesignService(Settings.Settings.ActiveDesign);
        GlowPackageService.ConfirmImport = ImportConsent.Ask;
        _restoreDesignOnExit = SnapshotMode;
        _originalDesign = Settings.Settings.ActiveDesign is null
            ? null
            : DesignService.Clone(Settings.Settings.ActiveDesign);
        var designPreset = GetArgValue(e.Args, "--designpreset");
        if (int.TryParse(designPreset, out var presetIndex) && presetIndex is >= 0 and <= 4)
        {
            var preset = Designs.CloneActive();
            PresetLibrary.Apply(preset, presetIndex);
            Designs.Apply(preset);
            Log.Write($"design preset {presetIndex}: {Designs.Active.Layout}");
        }
        Updates = new UpdateService(Settings);

        var forceSoft = e.Args.Any(a => string.Equals(a, "--soft", StringComparison.OrdinalIgnoreCase));
        var forceHard = e.Args.Any(a => string.Equals(a, "--hard", StringComparison.OrdinalIgnoreCase));
        if (forceSoft || (Settings.Settings.SoftwareRendering && !forceHard))
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        Client = new LrcLibClient();
        Lyrics = new LyricsService(Settings, Client);
        Media = new MediaSessionService(Settings);
        CoverArt = new CoverArtService(new DesktopMediaArtworkProvider(Media), new DesktopImageDecoder());
        AnimatedCover = new AnimatedArtworkService(CoverArt);
        Media.SnapshotChanged += Lyrics.OnSnapshot;

        SoundSense = new SoundSenseService();
        if (!SnapshotMode && SoundSenseOn)
            SoundSense.SetEnabled(true);

        var coverProbe = GetArgValue(e.Args, "--coverprobe");
        if (coverProbe is not null || e.Args.Any(a => a == "--coverprobe"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunCoverProbeAsync(coverProbe);
            return;
        }

        var animProbe = GetArgValue(e.Args, "--animprobe");
        if (animProbe is not null || e.Args.Any(a => a == "--animprobe"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunAnimProbeAsync(animProbe);
            return;
        }

        var animFrame = GetArgValue(e.Args, "--animframe");
        if (animFrame is not null || e.Args.Any(a => a == "--animframe"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunAnimFrameProbeAsync(animFrame);
            return;
        }

        if (seekProbe)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunSeekProbeAsync();
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--fscycle", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = RunFullscreenCycleAsync();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        MainWindowRef = new MainWindow(Settings, Media, Lyrics, CoverArt, AnimatedCover);

        if (snapshotDir is not null)
        {
            Directory.CreateDirectory(snapshotDir);
            MainWindowRef.ShowActivated = false;
            MainWindowRef.Left = -20000;
            MainWindowRef.Top = -20000;
            MainWindowRef.Show();
            _ = RunSnapshotAsync(snapshotDir);
            return;
        }

        Primary = new FullscreenWindow(Settings, Media, Lyrics, CoverArt, AnimatedCover);
        Primary.OpenPrimary();
        SplashScreen.Close();
        if (!SnapshotMode) Primary.SyncAiAccess();
        if (!SnapshotMode) ScheduleOnboarding();
        if (!SnapshotMode)
        {
            GlowFileAssociation.EnsureRegistered();
            if (openOnStart is not null) _ = Primary.OpenGlowFileAsync(openOnStart);
        }
        _ = InitMediaAsync();
        Updates.StartAutoChecks();
        StartExtras();
    }

    /// <summary>
    /// New installs get the tour. Updates get the What's new card once; people coming from a
    /// 0.x version also get the tour once, people already on 1.x don't.
    /// </summary>
    void ScheduleOnboarding()
    {
        var s = Settings.Settings;
        var current = UpdateService.CurrentVersion;
        var fresh = Settings.IsFirstRun;
        Version.TryParse(s.LastRunVersion, out var last);
        // Before 1.0.0 the last version wasn't recorded: an existing settings file means 0.x.
        var fromZero = !fresh && (last is null || last.Major == 0);
        var updated = !fresh && (last is null || last < current);
        var tutorial = !s.TutorialDone && (fresh || fromZero);
        if (!fresh && !fromZero) s.TutorialDone = true;
        s.LastRunVersion = UpdateService.CurrentVersionText;
        Settings.ScheduleSave();
        Log.Write($"onboarding: last={(last?.ToString(3) ?? "none")} fresh={fresh} whatsNew={updated} tour={tutorial}");
        if (!updated && !tutorial) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        timer.Tick += (_, __) =>
        {
            timer.Stop();
            Primary?.StartOnboarding(updated, tutorial);
        };
        timer.Start();
    }

    // 0.9.40 extras: global shortcuts, OBS and Discord.
    // Each one fails on its own without affecting the rest of the app.
    void StartExtras()
    {
        try
        {
            Hotkeys = new GlobalHotkeyService();
            Hotkeys.Apply(Settings.Settings.GlobalHotkeysEnabled);
        }
        catch (Exception ex)
        {
            Log.Write("hotkeys: " + ex.Message);
        }

        try
        {
            NowPlaying = new NowPlayingHub();
            NowPlaying.Apply(Settings.Settings);
        }
        catch (Exception ex)
        {
            Log.Write("integrations: " + ex.Message);
        }

        try
        {
            FloatingOverlayWindow.Sync();
        }
        catch (Exception ex)
        {
            Log.Write("floating overlay: " + ex.Message);
        }

        MainWindowRef?.RefreshExtrasUi();
    }

    public static void ShowPrimaryWindow()
    {
        if (MainWindowRef is not null)
        {
            MainWindowRef.Topmost = false;
            MainWindowRef.Hide();
        }
        Primary?.ShowPrimaryWindow();
    }

    async Task RunCoverProbeAsync(string? spec)
    {
        NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
        try
        {
            TrackInfo? track = null;
            if (spec is not null)
            {
                var parts = spec.Split('|');
                track = new TrackInfo
                {
                    Artist = parts.ElementAtOrDefault(0) ?? "",
                    Title = parts.ElementAtOrDefault(1) ?? "",
                    Album = parts.ElementAtOrDefault(2) ?? "",
                    DurationSeconds = double.TryParse(parts.ElementAtOrDefault(3), out var duration)
                        ? duration : null,
                };
            }
            else
            {
                await Media.InitializeAsync();
                await Task.Delay(500);
                track = Media.LastSnapshot?.Track;
            }

            if (track is null)
            {
                Console.WriteLine("coverprobe: no track");
            }
            else
            {
                var art = await CoverArt.GetAsync(track, CancellationToken.None);
                Console.WriteLine($"coverprobe: {track.DisplayName} -> {art.Source} " +
                                  $"{art.PixelWidth}x{art.PixelHeight} " +
                                  $"{(art.Bytes?.Length ?? 0)} bytes");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("coverprobe: " + ex);
        }

        IsExiting = true;
        Shutdown(0);
    }

    async Task RunAnimProbeAsync(string? spec)
    {
        NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
        try
        {
            var parts = (spec ?? "Linkin Park|Living Things").Split('|');
            var artist = parts.ElementAtOrDefault(0) ?? "Linkin Park";
            var album = parts.ElementAtOrDefault(1) ?? "Living Things";
            var result = await AnimatedCover.GetAsync(new TrackInfo
            {
                Artist = artist,
                Album = album,
            }, CancellationToken.None);
            Console.WriteLine(result.Available
                ? $"animprobe: {artist} — {album} -> {result.Source} {result.Path}"
                : $"animprobe: {artist} — {album} -> no animation ({result.ErrorKey ?? "none"})");
        }
        catch (Exception ex)
        {
            Console.WriteLine("animprobe: " + ex);
        }

        IsExiting = true;
        Shutdown(0);
    }

    async Task RunAnimFrameProbeAsync(string? path)
    {
        NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                Console.WriteLine("animframe: file not found");
                IsExiting = true;
                Shutdown(1);
                return;
            }

            var player = new MediaPlayer { ScrubbingEnabled = true, Volume = 0, IsMuted = true };
            var opened = new TaskCompletionSource<bool>();
            player.MediaOpened += (_, __) => opened.TrySetResult(true);
            player.MediaFailed += (_, __) => opened.TrySetResult(false);
            player.Open(new Uri(path));
            player.Play();
            if (await Task.WhenAny(opened.Task, Task.Delay(5000)) != opened.Task || !opened.Task.Result)
            {
                Console.WriteLine("animframe: could not open");
                player.Close();
                IsExiting = true;
                Shutdown(2);
                return;
            }

            player.Play();
            await Task.Delay(200);
            player.Pause();
            player.Position = TimeSpan.FromSeconds(1.5);
            await Task.Delay(350);
            var sample = new DrawingVisual();
            var w = player.NaturalVideoWidth > 0 ? player.NaturalVideoWidth : 960;
            var h = player.NaturalVideoHeight > 0 ? player.NaturalVideoHeight : 960;
            using (var dc = sample.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                dc.DrawVideo(player, new Rect(0, 0, w, h));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(sample);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            var outPath = Path.GetFullPath("animframe.png");
            using (var stream = File.Create(outPath)) encoder.Save(stream);

            var conv = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
            var stride = w * 4;
            var buffer = new byte[stride * h];
            conv.CopyPixels(buffer, stride, 0);
            var rr = 0L; var gg = 0L; var bb = 0L; var n = 0L;
            const int band = 8;
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    if (x >= band && x < w - band && y >= band && y < h - band) continue;
                    var i = y * stride + x * 4;
                    bb += buffer[i]; gg += buffer[i + 1]; rr += buffer[i + 2]; n++;
                }
            }
            var center = (h / 2) * stride + (w / 2) * 4;
            Console.WriteLine($"animframe: {w}x{h} border=({rr / n},{gg / n},{bb / n}) " +
                              $"centro=({buffer[center + 2]},{buffer[center + 1]},{buffer[center]}) -> {outPath}");
            player.Close();
        }
        catch (Exception ex)
        {
            Console.WriteLine("animframe: " + ex);
        }

        IsExiting = true;
        Shutdown(0);
    }

    async Task RunSeekProbeAsync()
    {
        NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
        try
        {
            await Media.InitializeAsync();
            await Task.Delay(500);
            var snap = Media.LastSnapshot;
            var (found, slider) = await AppleMusicSeeker.ProbeAsync();
            var line = $"seekprobe: UI found={found} slider={slider:F1}s " +
                       $"sm='{snap?.Track?.DisplayName ?? "-"}' pos={snap?.PositionSeconds ?? 0:F1}s " +
                       $"src={snap?.SourceAppId ?? "-"}";
            Log.Write(line);
            Console.WriteLine(line);
        }
        catch (Exception ex)
        {
            Log.Write("seekprobe: " + ex);
            Console.WriteLine("seekprobe: " + ex);
        }

        IsExiting = true;
        Shutdown(0);
    }

    async Task RunFullscreenCycleAsync()
    {
        NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
        try
        {
            for (var round = 1; round <= 2; round++)
            {
                var window = new FullscreenWindow(Settings, Media, Lyrics, CoverArt, AnimatedCover)
                {
                    Opacity = 0,
                    ShowActivated = false,
                };
                window.OpenFullscreen();
                await Task.Delay(650);
                var line = $"fscycle {round}: state={window.WindowState} " +
                           $"actual={window.ActualWidth:F0}x{window.ActualHeight:F0} " +
                           $"work={SystemParameters.WorkArea.Width:F0}x{SystemParameters.WorkArea.Height:F0}";
                Log.Write(line);
                Console.WriteLine(line);
                window.CloseFullscreen();
                await Task.Delay(250);
            }
        }
        catch (Exception ex)
        {
            Log.Write("fscycle: " + ex);
            Console.WriteLine("fscycle: " + ex);
        }

        IsExiting = true;
        Shutdown(0);
    }

    async Task RunSnapshotAsync(string dir)
    {
        try
        {
            var fusionProbeArt = Environment.GetEnvironmentVariable("GLOWLINE_QA_ART");
            var qaTrack = Environment.GetEnvironmentVariable("GLOWLINE_QA_TRACK");
            var qaPosition = double.TryParse(Environment.GetEnvironmentVariable("GLOWLINE_QA_POS"),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                out var parsedPosition)
                ? parsedPosition
                : (double?)null;
            var track = new TrackInfo
            {
                Title = "Espresso",
                Artist = "Sabrina Carpenter",
                Album = "Short n' Sweet",
                DurationSeconds = 175,
            };
            if (!string.IsNullOrWhiteSpace(qaTrack))
            {
                var parts = qaTrack.Split('|');
                track = new TrackInfo
                {
                    Title = parts.ElementAtOrDefault(0) ?? track.Title,
                    Artist = parts.ElementAtOrDefault(1) ?? track.Artist,
                    Album = parts.ElementAtOrDefault(2) ?? "",
                    DurationSeconds = double.TryParse(parts.ElementAtOrDefault(3),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                        out var qaDuration)
                        ? qaDuration
                        : track.DurationSeconds,
                };
            }

            SessionSnapshot Fake(double positionSeconds) => new()
            {
                Track = track,
                DurationSeconds = track.DurationSeconds ?? 175,
                PositionSeconds = qaPosition ?? positionSeconds,
                PlaybackStatus = "Paused",
                CapturedAt = DateTimeOffset.Now,
            };

            Lyrics.OnSnapshot(Fake(18));

            for (var i = 0; i < 32 && Lyrics.State is LyricsState.Idle or LyricsState.Searching; i++)
                await Task.Delay(250);
            await Task.Delay(400);

            var fullscreen = new FullscreenWindow(Settings, Media, Lyrics, CoverArt, AnimatedCover);
            fullscreen.OpenForSnapshot();
            await Task.Delay(500);
            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: false));
            await Task.Delay(700);
            Log.Write("fullscreen state: " + fullscreen.DebugState());
            Log.Write("fullscreen backdrop: " + fullscreen.DebugBackdrop());

            SnapshotWindow(MainWindowRef!, Path.Combine(dir, "main.png"), Color.FromRgb(0x0A, 0x0A, 0x0C));
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen.png"), Colors.Black);

            fullscreen.DebugSetPlaying(true, animate: false);
            await Task.Delay(120);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-pause.png"), Colors.Black);
            fullscreen.DebugSetChrome(false);
            await Task.Delay(140);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-chrome-hiding.png"), Colors.Black);
            fullscreen.DebugSetChrome(true);
            await Task.Delay(380);
            fullscreen.DebugSetPlaying(false, animate: false);

            if (!string.IsNullOrWhiteSpace(fusionProbeArt) && File.Exists(fusionProbeArt))
            {
                fullscreen.DebugApplyArt(File.ReadAllBytes(fusionProbeArt));
                await Task.Delay(900);
                Log.Write("fusion probe from lateral: " + fullscreen.DebugState() + " | " + fullscreen.DebugHorizontalLayout());
                SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-fusion-from-lateral.png"), Colors.Black);
                fullscreen.DebugApplyArt(MakeTestArt(whiteCover: false));
                await Task.Delay(900);
            }

            MainWindowRef!.DebugApplySnapshot(new SessionSnapshot
            {
                Track = new TrackInfo
                {
                    Title = "An extraordinarily long song title that does not fit on a single line",
                    Artist = "An artist with a very long name and an even longer collaboration",
                    Album = "An album with a name just as endless as the rest",
                    DurationSeconds = 3725,
                },
                DurationSeconds = 3725,
                PositionSeconds = 1234,
                PlaybackStatus = "Playing",
                IsPlaying = true,
                CapturedAt = DateTimeOffset.Now,
            });
            MainWindowRef.Height = 1500;
            MainWindowRef.UpdateLayout();
            await Task.Delay(500);
            SnapshotWindow(MainWindowRef, Path.Combine(dir, "main-full.png"), Color.FromRgb(0x0A, 0x0A, 0x0C));

            MainWindowRef.Height = 840;
            MainWindowRef.UpdateLayout();
            await Task.Delay(300);
            SnapshotWindow(MainWindowRef, Path.Combine(dir, "main-840.png"), Color.FromRgb(0x0A, 0x0A, 0x0C));

            MainWindowRef.DebugScrollToEnd();
            await Task.Delay(500);
            SnapshotWindow(MainWindowRef, Path.Combine(dir, "main-840-bottom.png"), Color.FromRgb(0x0A, 0x0A, 0x0C));

            MainWindowRef.DebugShowUpdateNotes("0.9.22", """
                - Release notes now appear before installing an update.
                - New "Star on GitHub" button opens the public repository.
                - Update checks keep the notes visible while the installer downloads,
                  even when a long line needs to wrap inside the panel.
                - Download failures no longer hide the changes for the target version.
                """);
            await Task.Delay(600);
            SnapshotWindow(MainWindowRef, Path.Combine(dir, "main-updates.png"), Color.FromRgb(0x0A, 0x0A, 0x0C));
            MainWindowRef.DebugHideUpdateNotes();

            Lyrics.OnSnapshot(Fake(59));
            await Task.Delay(700);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-background.png"), Colors.Black);

            Lyrics.OnSnapshot(Fake(3));
            await Task.Delay(450);
            Log.Write("intro state: " + fullscreen.DebugState());
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-intro.png"), Colors.Black);

            Lyrics.OnSnapshot(Fake(6.5));
            await Task.Delay(450);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-intro-late.png"), Colors.Black);

            Lyrics.OnSnapshot(Fake(7.4));
            await Task.Delay(150);
            Log.Write("lyrics start state: " + fullscreen.DebugState());
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-transition.png"), Colors.Black);

            Lyrics.OnSnapshot(Fake(18));
            await Task.Delay(350);

            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: true));
            await Task.Delay(120);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-enter.png"), Colors.White);
            await Task.Delay(780);
            Log.Write("fullscreen light state: " + fullscreen.DebugState());
            Log.Write("fullscreen light horizontal: " + fullscreen.DebugHorizontalLayout());
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light.png"), Colors.White);

            var originalWordAnimation = Settings.Settings.WordAnimation;
            foreach (var style in new[] { WordAnimationStyle.Slide, WordAnimationStyle.Zoom, WordAnimationStyle.Bounce })
            {
                Settings.Settings.WordAnimation = style;
                await Task.Delay(450);
                SnapshotWindow(fullscreen, Path.Combine(dir, $"fullscreen-light-{style.ToString().ToLowerInvariant()}.png"), Colors.White);
            }
            Settings.Settings.WordAnimation = originalWordAnimation;
            await Task.Delay(450);

            fullscreen.DebugSetSettingsPanel(true);
            await Task.Delay(300);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-settings.png"), Colors.White);
            fullscreen.DebugSetSettingsPanel(false);
            await Task.Delay(200);

            fullscreen.DebugApplyArt(MakeTestArt(
                whiteCover: true,
                backgroundOverride: Color.FromRgb(0xE3, 0xEC, 0xF7),
                accentOverride: Color.FromRgb(0x4C, 0x6F, 0xA8)));
            await Task.Delay(120);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-recolor-start.png"), Colors.White);
            await Task.Delay(780);
            Log.Write("fullscreen light recolor horizontal: " + fullscreen.DebugHorizontalLayout());
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-recolor.png"), Colors.White);

            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: true));
            await Task.Delay(900);

            Lyrics.OnSnapshot(Fake(59));
            await Task.Delay(600);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-background.png"), Colors.White);

            Lyrics.OnSnapshot(Fake(3));
            await Task.Delay(450);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-intro.png"), Colors.White);

            Lyrics.OnSnapshot(Fake(6.5));
            await Task.Delay(450);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-intro-late.png"), Colors.White);

            Lyrics.OnSnapshot(Fake(6.9));
            await Task.Delay(300);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-intro-swell.png"), Colors.White);

            if (!string.IsNullOrWhiteSpace(fusionProbeArt) && File.Exists(fusionProbeArt))
            {
                fullscreen.DebugApplyArt(File.ReadAllBytes(fusionProbeArt));
                await Task.Delay(120);
                SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-fusion-dark-enter.png"), Colors.Black);
                await Task.Delay(780);
                Log.Write("fusion probe dark: " + fullscreen.DebugState() + " | " + fullscreen.DebugHorizontalLayout());
                SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-fusion-dark.png"), Colors.Black);
                fullscreen.DebugSetSettingsPanel(true);
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-fusion-dark-settings.png"), Colors.Black);
                fullscreen.DebugSetSettingsPanel(false);
                await Task.Delay(200);

                fullscreen.DebugResize(1912, 1079);
                await Task.Delay(400);
                Log.Write("fusion probe 1912: " + fullscreen.DebugState() + " | " + fullscreen.DebugHorizontalLayout());
                SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-fusion-dark-1912.png"), Colors.Black);
                fullscreen.DebugResize(1600, 900);
                await Task.Delay(400);
            }

            SessionSnapshot FakeGap(double positionSeconds) => new()
            {
                Track = new TrackInfo
                {
                    Title = "Bohemian Rhapsody",
                    Artist = "Queen",
                    Album = "A Night at the Opera",
                    DurationSeconds = 355,
                },
                DurationSeconds = 355,
                PositionSeconds = positionSeconds,
                PlaybackStatus = "Paused",
                CapturedAt = DateTimeOffset.Now,
            };

            Lyrics.OnSnapshot(FakeGap(105));
            for (var i = 0; i < 40 && Lyrics.State is LyricsState.Idle or LyricsState.Searching; i++)
                await Task.Delay(250);
            await Task.Delay(400);
            Log.Write("gap105: " + fullscreen.DebugGap());

            Lyrics.OnSnapshot(FakeGap(170));
            await Task.Delay(500);

            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: false));
            await Task.Delay(900);
            Log.Write("gap state: " + fullscreen.DebugState() + " | " + fullscreen.DebugGap());
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-gap.png"), Colors.Black);

            var originalScale = Settings.Settings.FontScale;
            Settings.Settings.FontScale = 1.6;
            await Task.Delay(400);
            Settings.Settings.FontScale = originalScale;
            await Task.Delay(250);

            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: true));
            await Task.Delay(900);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-gap.png"), Colors.White);

            fullscreen.DebugResize(1366, 768);
            await Task.Delay(500);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-1366x768.png"), Colors.White);

            fullscreen.DebugResize(1024, 720);
            await Task.Delay(500);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-light-1024x720.png"), Colors.White);

            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: false));
            await Task.Delay(900);
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-dark-1024x720.png"), Colors.Black);

            SessionSnapshot FakeHooka(double positionSeconds) => new()
            {
                Track = new TrackInfo
                {
                    Title = "Hooka (feat. Plan B)",
                    Artist = "Don Omar & Plan B",
                    Album = "Meet the Orphans",
                    DurationSeconds = 237,
                },
                DurationSeconds = 238,
                PositionSeconds = positionSeconds,
                PlaybackStatus = "Paused",
                CapturedAt = DateTimeOffset.Now,
            };

            fullscreen.DebugResize(1600, 900);
            Lyrics.OnSnapshot(FakeHooka(90));
            for (var i = 0; i < 40 && !string.Equals(Lyrics.Found?.TrackName, "Hooka", StringComparison.OrdinalIgnoreCase); i++)
                await Task.Delay(250);
            await Task.Delay(500);
            fullscreen.DebugApplyArt(MakeTestArt(whiteCover: false));
            await Task.Delay(800);
            Log.Write("hooka layout: " + fullscreen.DebugState() + " | " + fullscreen.DebugLayout());
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-hooka.png"), Colors.Black);

            Lyrics.OnSnapshot(Fake(18));
            await Task.Delay(250);

            var coverBefore = fullscreen.DebugCoverSides();
            var animatedSetting = Settings.Settings.AnimatedCoversEnabled;
            Settings.Settings.AnimatedCoversEnabled = true;
            fullscreen.DebugSetAnimatedReady(true);
            await Task.Delay(350);
            Log.Write("cover size static: " + coverBefore);
            Log.Write("cover size animated: " + fullscreen.DebugCoverSides());
            SnapshotWindow(fullscreen, Path.Combine(dir, "fullscreen-animated-size.png"), Colors.Black);
            fullscreen.DebugSetAnimatedReady(false);
            Settings.Settings.AnimatedCoversEnabled = animatedSetting;
            await Task.Delay(350);
            Log.Write("cover size reverted: " + fullscreen.DebugCoverSides());

            // GLOWLINE_QA_SCENE=1 captures the builder: layers, the dock, the inspector and the sound reactions.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_SCENE") == "1")
            {
                fullscreen.DebugSetVisualizer(true, "", editing: true);
                await Task.Delay(500);
                fullscreen.DebugBuildScene();
                await Task.Delay(700);
                Log.Write("scene: " + fullscreen.DebugScene());
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit.png"), Colors.Black);
                var sceneFailures = await fullscreen.DebugSceneChecksAsync();
                Log.Write(sceneFailures.Count == 0 ? "SCENE-QA OK" : "SCENE-QA FAIL: " + string.Join(" | ", sceneFailures));
                var overlaps = await fullscreen.DebugOverlapChecksAsync();
                Log.Write(overlaps.Count == 0 ? "OVERLAP-QA OK" : "OVERLAP-QA FAIL: " + string.Join(" | ", overlaps));
                fullscreen.DebugSelectLayer(1);
                await Task.Delay(400);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit-text.png"), Colors.Black);
                fullscreen.DebugScrollInspector(fullscreen.DebugInspectorExtent());
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit-text-bottom.png"), Colors.Black);
                fullscreen.DebugSelectLayer(2);
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-edit-shape.png"), Colors.Black);
                fullscreen.DebugDirectorTab("Sound");
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-tab.png"), Colors.Black);
                fullscreen.DebugDirectorTab("Elements");
                fullscreen.DebugNudgeSelected(-0.05, 0.02);
                fullscreen.DebugUndo();
                await Task.Delay(300);
                fullscreen.DebugSetVisualizer(true, null, editing: false);
                await Task.Delay(700);
                Log.Write("scene (play): " + fullscreen.DebugScene());
                SnapshotWindow(fullscreen, Path.Combine(dir, "scene-play.png"), Colors.Black);
                fullscreen.DebugSetVisualizer(false, null, editing: false);
                await Task.Delay(500);
                Log.Write("scene (off): " + fullscreen.DebugScene());
            }

            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_ENGINE") == "1") await SnapshotEngineAsync(fullscreen);
            // GLOWLINE_QA_DIRECTOR=1 captures the Director with a 3D design: every tab, every shape and finish, both themes, playing.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_DIRECTOR") == "1") await SnapshotDirectorAsync(fullscreen, dir);
            // GLOWLINE_QA_MCP=1 opens the line for AI apps until the file "stop" appears in the folder of the pictures.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_MCP") == "1") await SnapshotMcpAsync(fullscreen, dir);

            // GLOWLINE_QA_LYRICS3D=1 captures the 3D lyrics: every change of line, several scripts and how smooth they run.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_LYRICS3D") == "1") await SnapshotLyrics3DAsync(fullscreen, dir);

            // GLOWLINE_QA_STYLES=1 captures the quick menu, the advanced menu and the builder in each theme.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_STYLES") == "1")
            {
                var previousTheme = Settings.Settings.InterfaceTheme;
                foreach (var theme in new[] { InterfaceTheme.Light, InterfaceTheme.Dark })
                {
                    Settings.Settings.InterfaceTheme = theme;
                    ThemePaletteService.SetInterfaceTheme(theme);
                    MainWindowRef!.ApplyInterfaceThemeSettings();
                    fullscreen.ApplyInterfaceTheme();
                    await Task.Delay(500);
                    var tag = theme.ToString().ToLowerInvariant();
                    var ground = theme == InterfaceTheme.Light ? Colors.White : Colors.Black;
                    MainWindowRef.Height = 1400;
                    MainWindowRef.UpdateLayout();
                    foreach (var page in MainWindowRef.DebugPageNames())
                    {
                        MainWindowRef.DebugShowPage(page);
                        await Task.Delay(450);
                        SnapshotWindow(MainWindowRef, Path.Combine(dir, $"style-{tag}-{page.ToLowerInvariant()}.png"), ground);
                    }
                    MainWindowRef.DebugSearch("letra");
                    await Task.Delay(350);
                    SnapshotWindow(MainWindowRef, Path.Combine(dir, $"style-{tag}-search.png"), ground);
                    MainWindowRef.DebugSearch("");
                    MainWindowRef.DebugShowPage("PagePlayback");
                    MainWindowRef.Height = 780;
                    MainWindowRef.UpdateLayout();
                    await Task.Delay(400);
                    SnapshotWindow(MainWindowRef, Path.Combine(dir, $"style-{tag}-advanced.png"), ground);
                    MainWindowRef.Height = 840;
                    fullscreen.DebugSetSettingsPanel(true);
                    await Task.Delay(400);
                    SnapshotWindow(fullscreen, Path.Combine(dir, $"style-{tag}-quick.png"), ground);
                    fullscreen.DebugSetSettingsPanel(false);
                    fullscreen.DebugSetVisualizer(true, "", editing: true);
                    await Task.Delay(500);
                    fullscreen.DebugBuildScene();
                    fullscreen.DebugSelectLayer(1);
                    await Task.Delay(700);
                    SnapshotWindow(fullscreen, Path.Combine(dir, $"style-{tag}-builder.png"), ground);
                    foreach (var menu in new[] { "background", "lyrics", "credits" })
                    {
                        // GLOWLINE_QA_MENU_BG names a background file already in the visualizer media folder.
                        fullscreen.DebugSetVisualizer(true, Environment.GetEnvironmentVariable("GLOWLINE_QA_MENU_BG"), editing: true, menu: menu);
                        await Task.Delay(600);
                        SnapshotWindow(fullscreen, Path.Combine(dir, $"style-{tag}-menu-{menu}.png"), ground);
                    }
                    // A saved design, so the next quick menu shows a card beside the default one.
                    await fullscreen.DebugEnsureSavedDesignAsync("Neon");
                    fullscreen.DebugSetVisualizer(false, null, editing: false);
                    await Task.Delay(400);
                }
                Settings.Settings.InterfaceTheme = previousTheme;
                ThemePaletteService.SetInterfaceTheme(previousTheme);
                MainWindowRef!.ApplyInterfaceThemeSettings();
                fullscreen.ApplyInterfaceTheme();
            }

            // GLOWLINE_QA_RUN=1 captures Glow Run: the start card, a run in progress and the end.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_RUN") == "1")
            {
                fullscreen.OpenGlowRun();
                await Task.Delay(1200);
                if (GlowRunWindow.Current is { } run)
                {
                    SnapshotWindow(run, Path.Combine(dir, "run-ready.png"), Colors.Black);
                    run.DebugPlay(26.3);
                    await Task.Delay(300);
                    SnapshotWindow(run, Path.Combine(dir, "run-playing.png"), Colors.Black);
                    run.DebugPlay(0.12);
                    await Task.Delay(300);
                    SnapshotWindow(run, Path.Combine(dir, "run-playing-2.png"), Colors.Black);
                    run.DebugLose();
                    await Task.Delay(300);
                    SnapshotWindow(run, Path.Combine(dir, "run-over.png"), Colors.Black);
                    run.Close();
                }
            }

            // GLOWLINE_QA_SHARE=1 captures the share sheet (three lines picked) in both themes, and the image it makes.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_SHARE") == "1")
            {
                var previousTheme = Settings.Settings.InterfaceTheme;
                foreach (var theme in new[] { InterfaceTheme.Light, InterfaceTheme.Dark })
                {
                    ThemePaletteService.SetInterfaceTheme(theme);
                    fullscreen.ShareLine(6);
                    await Task.Delay(1500);
                    if (ShareSheetWindow.Current is { } sheet)
                    {
                        sheet.DebugPick(7);
                        sheet.DebugPick(8);
                        await Task.Delay(700);
                        SnapshotWindow(sheet, Path.Combine(dir, $"share-sheet-{theme.ToString().ToLowerInvariant()}.png"), Colors.Gray);
                        if (theme == InterfaceTheme.Dark) sheet.DebugSaveImage(Path.Combine(dir, "share-image.png"));
                        sheet.Close();
                    }
                }
                ThemePaletteService.SetInterfaceTheme(previousTheme);
            }

            // GLOWLINE_QA_TOUR=1 captures every step of both tours, the What's new card and a new design.
            if (Environment.GetEnvironmentVariable("GLOWLINE_QA_TOUR") == "1")
            {
                fullscreen.DebugWhatsNew(true);
                await Task.Delay(600);
                SnapshotWindow(fullscreen, Path.Combine(dir, "tour-whatsnew.png"), Colors.Black);
                fullscreen.DebugWhatsNew(false);
                for (var step = 0; step < 7; step++)
                {
                    fullscreen.DebugTour("app", step);
                    await Task.Delay(900);
                    SnapshotWindow(fullscreen, Path.Combine(dir, $"tour-app-{step + 1}.png"), Colors.Black);
                }
                fullscreen.DebugCloseTour();
                fullscreen.DebugSetVisualizer(true, "", editing: true);
                await Task.Delay(900);
                SnapshotWindow(fullscreen, Path.Combine(dir, "tour-new-design.png"), Colors.Black);
                for (var step = 0; step < 7; step++)
                {
                    fullscreen.DebugTour("design", step);
                    await Task.Delay(900);
                    SnapshotWindow(fullscreen, Path.Combine(dir, $"tour-design-{step + 1}.png"), Colors.Black);
                }
                fullscreen.DebugCloseTour();
                fullscreen.DebugSetVisualizer(false, null, editing: false);
                await Task.Delay(400);
            }

            // GLOWLINE_QA_VISUALIZER=<image, GIF or video> also captures the visualizer mode.
            var qaVisualizer = Environment.GetEnvironmentVariable("GLOWLINE_QA_VISUALIZER");
            if (!string.IsNullOrWhiteSpace(qaVisualizer))
            {
                string? stored = null;
                if (File.Exists(qaVisualizer))
                    stored = await VisualizerMediaStore.ImportFileAsync(qaVisualizer);
                fullscreen.DebugSetVisualizer(true, stored ?? "", editing: false);
                await Task.Delay(1500);
                Log.Write("visualizer: " + fullscreen.DebugVisualizer());
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer.png"), Colors.Black);
                Log.Write("visualizer contrast (auto): " + fullscreen.DebugContrast());
                // Readability on its own: white text forced, then with and without the backdrop.
                fullscreen.DebugSetLyricsInk(VisualizerLyricsColorMode.White, backdrop: false);
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-white-nobackdrop.png"), Colors.Black);
                fullscreen.DebugSetLyricsInk(VisualizerLyricsColorMode.White, backdrop: true);
                await Task.Delay(300);
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-white-backdrop.png"), Colors.Black);
                fullscreen.DebugSetLyricsInk(VisualizerLyricsColorMode.Auto, backdrop: true);
                await Task.Delay(300);
                // A frame from the middle of the letter-by-letter credits animation.
                Log.Write("visualizer credits letters: " + fullscreen.DebugCreditLetters(0.45));
                await Task.Delay(200);
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-credits-letters.png"), Colors.Black);
                fullscreen.DebugCreditLetters(1);
                fullscreen.DebugSetVisualizer(true, null, editing: true);
                await Task.Delay(400);
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-edit.png"), Colors.Black);
                Log.Write("visualizer background motion: " + fullscreen.DebugBackgroundMotion());
                foreach (var menu in new[] { "background", "lyrics", "credits" })
                {
                    fullscreen.DebugSetVisualizer(true, null, editing: true, menu: menu);
                    await Task.Delay(350);
                    SnapshotWindow(fullscreen, Path.Combine(dir, $"visualizer-menu-{menu}.png"), Colors.Black);
                }
                // Library: save the current look, then show the library menu with its card.
                await fullscreen.DebugSaveVisualizerAsync("QA visualizer");
                fullscreen.DebugSetVisualizer(true, null, editing: true, menu: "library");
                await Task.Delay(600);
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-menu-library.png"), Colors.Black);
                // GLOWLINE_QA_TEMPLATES=1: each built-in template on screen, then the look from before comes back.
                if (Environment.GetEnvironmentVariable("GLOWLINE_QA_TEMPLATES") == "1")
                {
                    fullscreen.DebugSetVisualizer(true, null, editing: false);
                    foreach (var template in VisualizerTemplates.All)
                    {
                        fullscreen.DebugApplyTemplate(template.Id);
                        await Task.Delay(1200);
                        SnapshotWindow(fullscreen, Path.Combine(dir, $"visualizer-template-{template.Id}.png"), Colors.Black);
                    }
                    await fullscreen.DebugApplyFirstLibraryVisualizerAsync();
                    await Task.Delay(300);
                }
                fullscreen.DebugSetVisualizer(true, null, editing: false);
                fullscreen.DebugMoveVisualizerLyrics(0.3, 0.7);
                await Task.Delay(400);
                Log.Write("visualizer moved: " + fullscreen.DebugVisualizer());
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-moved.png"), Colors.Black);
                fullscreen.DebugSetVisualizer(true, "", editing: false);
                await Task.Delay(400);
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-color.png"), Colors.Black);
                var libraryCount = await fullscreen.DebugApplyFirstLibraryVisualizerAsync();
                await Task.Delay(900);
                Log.Write($"visualizer library applied ({libraryCount} saved): " + fullscreen.DebugVisualizer());
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-library-applied.png"), Colors.Black);

                // GLOWLINE_QA_SQUARE=<square picture>: how a 1:1 background fits a 16:9 window.
                var qaSquare = Environment.GetEnvironmentVariable("GLOWLINE_QA_SQUARE");
                if (!string.IsNullOrWhiteSpace(qaSquare) && File.Exists(qaSquare))
                {
                    var square = await VisualizerMediaStore.ImportFileAsync(qaSquare);
                    fullscreen.DebugSetVisualizer(true, square, editing: false);
                    foreach (var fit in new[] { VisualizerBackgroundFit.Cover, VisualizerBackgroundFit.Contain, VisualizerBackgroundFit.Stretch })
                    {
                        fullscreen.DebugEditVisualizer(v => { v.BackgroundFit = fit; v.BackgroundZoom = 1; v.BackgroundFocusX = 0.5; v.BackgroundFocusY = 0.5; });
                        await Task.Delay(900);
                        SnapshotWindow(fullscreen, Path.Combine(dir, $"visualizer-square-{fit.ToString().ToLowerInvariant()}.png"), Colors.Black);
                    }
                    fullscreen.DebugEditVisualizer(v => { v.BackgroundFit = VisualizerBackgroundFit.Contain; v.BackgroundBlurredBars = false; v.BackgroundColor = "#1B2A3A"; });
                    await Task.Delay(600);
                    SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-square-contain-color.png"), Colors.Black);
                    fullscreen.DebugEditVisualizer(v => { v.BackgroundFit = VisualizerBackgroundFit.Cover; v.BackgroundBlurredBars = true; v.BackgroundZoom = 1.4; v.BackgroundFocusY = 0.15; v.BackgroundVignette = 0.6; });
                    await Task.Delay(600);
                    SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-square-framed.png"), Colors.Black);
                }

                // GLOWLINE_QA_FONT=<.ttf/.otf>: the user's own font with custom colors and layout.
                var qaFont = Environment.GetEnvironmentVariable("GLOWLINE_QA_FONT");
                if (!string.IsNullOrWhiteSpace(qaFont) && File.Exists(qaFont))
                {
                    var fontOk = await fullscreen.DebugImportFontAsync(qaFont);
                    fullscreen.DebugEditVisualizer(v =>
                    {
                        v.LyricsColorMode = VisualizerLyricsColorMode.Custom;
                        v.LyricsColor = "#FFE7B3";
                        v.LyricsHighlightColor = "#FF8A3D";
                        v.LyricsAlign = VisualizerTextAlign.Left;
                        v.LyricsX = 0.08;
                        v.VeilWidth = 1.6;
                        v.VeilColor = "#2A0E3A";
                        v.CreditsX = 0.5;
                        v.CreditsY = 0.93;
                        v.CreditsAlign = VisualizerTextAlign.Center;
                        v.CreditsFormat = "{title}\\n{artist}";
                        v.CreditsColor = "#FFD27A";
                    });
                    await Task.Delay(1500);
                    Log.Write($"visualizer custom font ({fontOk}): " + fullscreen.DebugVisualizer());
                    SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-custom-font.png"), Colors.Black);
                }

                // Every option of each menu, unfolded and scrolled.
                foreach (var menu in new[] { "background", "lyrics", "credits" })
                {
                    fullscreen.DebugSetVisualizer(true, null, editing: true, menu: menu);
                    await Task.Delay(300);
                    fullscreen.DebugExpandVisualizerOptions();
                    await Task.Delay(300);
                    var extent = fullscreen.DebugVisualizerMenuExtent();
                    for (var page = 0; page < 4; page++)
                    {
                        fullscreen.DebugScrollVisualizerMenu(page * 520);
                        await Task.Delay(150);
                        SnapshotWindow(fullscreen, Path.Combine(dir, $"visualizer-menu-{menu}-all-{page + 1}.png"), Colors.Black);
                        if ((page + 1) * 520 >= extent - 400) break;
                    }
                }

                // A small window: everything stays proportional and centered.
                fullscreen.DebugSetVisualizer(true, null, editing: false);
                var (oldW, oldH) = (fullscreen.Width, fullscreen.Height);
                fullscreen.Width = 980;
                fullscreen.Height = 690;
                await Task.Delay(1200);
                Log.Write("visualizer small: " + fullscreen.DebugVisualizer());
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-small.png"), Colors.Black);
                fullscreen.DebugSetVisualizer(true, null, editing: true, menu: "lyrics");
                await Task.Delay(500);
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-small-menu.png"), Colors.Black);
                fullscreen.DebugSetVisualizer(true, null, editing: false);
                fullscreen.Width = oldW;
                fullscreen.Height = oldH;
                await Task.Delay(500);

                fullscreen.DebugSetVisualizer(false, null, editing: false);
                await Task.Delay(900);
                Log.Write("visualizer off: " + fullscreen.DebugVisualizer() + " | " + fullscreen.DebugState());
                SnapshotWindow(fullscreen, Path.Combine(dir, "visualizer-off.png"), Colors.Black);
            }

            fullscreen.CloseForSnapshot();
        }
        catch (Exception ex)
        {
            Log.Write("snapshot: " + ex);
        }

        IsExiting = true;
        Shutdown(0);
    }

    static byte[] MakeTestArt(bool whiteCover, Color? backgroundOverride = null, Color? accentOverride = null)
    {
        const int size = 480;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (whiteCover)
            {
                var background = backgroundOverride ?? Colors.White;
                var accent = accentOverride ?? Color.FromRgb(0xE8, 0x5A, 0x3C);
                dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, size, size));
                dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(240, 255), 95, 95);
                dc.DrawRectangle(new SolidColorBrush(accent), null, new Rect(145, 118, 190, 10));
            }
            else
            {
                var gradient = new LinearGradientBrush(
                    Color.FromRgb(0x23, 0x1B, 0x54),
                    Color.FromRgb(0xC9, 0x5F, 0xA4),
                    45);
                dc.DrawRectangle(gradient, null, new Rect(0, 0, size, size));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), null, new Point(240, 240), 120, 120);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xD1, 0x66)), null, new Point(240, 240), 60, 60);
            }
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    static string? GetArgValue(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    static void SnapshotWindow(Window window, string path, Color backdrop)
    {
        if (window.Content is not FrameworkElement element) return;
        var width = (int)Math.Ceiling(element.ActualWidth + element.Margin.Left + element.Margin.Right);
        var height = (int)Math.Ceiling(element.ActualHeight + element.Margin.Top + element.Margin.Bottom);
        if (width <= 0 || height <= 0) return;

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(backdrop), null, new Rect(0, 0, width, height));
        }
        rtb.Render(visual);
        rtb.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    async Task InitMediaAsync()
    {
        await Media.InitializeAsync();
        MainWindowRef?.RefreshPlayersFromSessions();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Each step is independent: one failing must not skip saving the settings
        // or releasing the single-instance mutex.
        try { Updates?.ApplyPendingOnExit(restart: false); } catch (Exception ex) { Log.Write("exit updates: " + ex.Message); }
        try { Hotkeys?.Dispose(); } catch (Exception ex) { Log.Write("exit hotkeys: " + ex.Message); }
        try { NowPlaying?.Dispose(); } catch (Exception ex) { Log.Write("exit nowplaying: " + ex.Message); }
        try { SoundSense?.Dispose(); } catch (Exception ex) { Log.Write("exit soundsense: " + ex.Message); }
        try { Media?.Dispose(); } catch (Exception ex) { Log.Write("exit media: " + ex.Message); }
        try
        {
            if (Designs is not null)
                Settings.Settings.ActiveDesign = _restoreDesignOnExit ? _originalDesign : Designs.CloneActive();
        }
        catch (Exception ex) { Log.Write("exit design: " + ex.Message); }
        try { Settings?.Save(); } catch (Exception ex) { Log.Write("exit settings: " + ex.Message); }
        try { _showEvent?.Dispose(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
