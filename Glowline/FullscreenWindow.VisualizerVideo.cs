using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Glowline.Services;

namespace Glowline;

// Looping the background video as a straight cut: no transition, no frozen frame, nothing skipped.
//
// Why it is done this way (measured with docs/handoff-opus/tools, 2026-12-06): a MediaElement that is
// rewound, or started from pause, shows no picture for ~130 ms while Media Foundation restarts its
// decoder. Rewinding one player always lets that gap reach the screen (black), and holding a still frame
// over it reads as a stutter. What does not interrupt the picture is changing the playback *rate* of a
// player that is already running. So the second player is started early, behind the first one, at a
// crawl (so it is still on its first frames when the first one ends) and set to full speed shortly before the cut, still hidden
// (a rate change blanks the picture for a frame). The cut only shows or hides the upper player: changing
// the layer order also blanks the picture for a frame. The finished one is rewound while nobody sees it.
public partial class FullscreenWindow
{
    // When the waiting player starts crawling, before the end of the playing one (real seconds).
    const double VideoArmLeadSeconds = 0.45;
    // Its speed while it waits: it is still on its first frame when it is primed.
    const double VideoCrawlRate = 0.02;
    // When it is switched to full speed, still hidden: a rate change blanks its picture for one frame
    // 65-90 ms later, which must pass before the cut. So the next loop starts ~0.12 s into the video.
    const double VideoPrimeLeadSeconds = 0.12;
    // The cut itself happens this close to the end (checked every rendered frame).
    const double VideoCutLeadSeconds = 0.012;
    // How long the old player stays as it is before it is rewound (it is behind the new one by then).
    const int VideoRewindDelayMs = 500;
    // Shorter than this there is no room for two players to take turns: the plain restart is used.
    const double VideoMinLoopSeconds = 1.6;

    MediaElement? _videoB;
    int _videoCurrent;
    bool _videoArmed;
    bool _videoPrimed;
    TimeSpan _videoLength;
    bool _videoLoopHooked;
    DispatcherTimer? _videoRewindTimer;
    MediaElement? _videoToRewind;

    bool VideoLoaded => VisualizerVideo.Source is not null;

    MediaElement VideoOf(int index) => index == 0 ? VisualizerVideo : EnsureVideoB();

    /// <summary>The player showing the video right now (what the contrast sampler looks at).</summary>
    MediaElement ActiveVideo => VideoOf(_videoCurrent);

    MediaElement StandbyVideo => VideoOf(1 - _videoCurrent);

    MediaElement EnsureVideoB()
    {
        if (_videoB is not null) return _videoB;
        var b = new MediaElement
        {
            Stretch = Stretch.Fill,
            Opacity = 0,
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            IsMuted = true,
            Volume = 0,
            ScrubbingEnabled = true,
            IsHitTestVisible = false,
        };
        b.MediaOpened += (_, __) =>
        {
            // Opened by Play(); it waits on its first frame until its turn.
            if (!ReferenceEquals(b, ActiveVideo))
            {
                b.Pause();
                b.Position = TimeSpan.Zero;
            }
            LayoutVisualizerBackground();
        };
        b.MediaEnded += VisualizerVideo_MediaEnded;
        Panel.SetZIndex(b, 0);
        VisualizerMediaCanvas.Children.Add(b);
        _videoB = b;
        return b;
    }

    void StartVisualizerVideo(string path)
    {
        _videoCurrent = 0;
        _videoArmed = false;
        _videoPrimed = false;
        _videoLength = TimeSpan.Zero;
        CancelVideoRewind();
        var uri = new Uri(path);
        VisualizerVideo.Source = uri;
        Panel.SetZIndex(VisualizerVideo, 1);
        // Play() opens the media; MediaOpened pauses it again if the window is minimized.
        VisualizerVideo.Play();
        _visualizerVideoPlaying = true;
        var b = EnsureVideoB();
        b.Opacity = 0;
        Panel.SetZIndex(b, 0);
        b.Source = uri;
        b.Play();
    }

    void StopVisualizerVideo()
    {
        UnhookVideoLoop();
        CancelVideoRewind();
        _videoCurrent = 0;
        _videoArmed = false;
        _videoPrimed = false;
        _videoLength = TimeSpan.Zero;
        foreach (var player in new[] { VisualizerVideo, _videoB })
        {
            if (player is null) continue;
            player.BeginAnimation(OpacityProperty, null);
            player.Opacity = 0;
            player.Stop();
            player.Source = null;
        }
    }

    /// <summary>Lays the second player exactly over the first one.</summary>
    void LayoutVideoStandby()
    {
        if (_videoB is null) return;
        _videoB.Width = VisualizerVideo.Width;
        _videoB.Height = VisualizerVideo.Height;
        Canvas.SetLeft(_videoB, Canvas.GetLeft(VisualizerVideo));
        Canvas.SetTop(_videoB, Canvas.GetTop(VisualizerVideo));
    }

    /// <summary>Called when the first player knows how long the video is.</summary>
    void VideoOpenedFirst()
    {
        _videoLength = VisualizerVideo.NaturalDuration.HasTimeSpan ? VisualizerVideo.NaturalDuration.TimeSpan : TimeSpan.Zero;
        Log.Write($"visualizer video: length {_videoLength.TotalSeconds:0.0}s, speed {VideoSpeed():0.##}x");
        if (ShouldRunVisualizer()) HookVideoLoop();
    }

    void HookVideoLoop()
    {
        if (_videoLoopHooked || _videoLength.TotalSeconds < VideoMinLoopSeconds) return;
        CompositionTarget.Rendering += VideoLoopFrame;
        _videoLoopHooked = true;
    }

    void UnhookVideoLoop()
    {
        if (!_videoLoopHooked) return;
        CompositionTarget.Rendering -= VideoLoopFrame;
        _videoLoopHooked = false;
    }

    void VideoPauseAll()
    {
        UnhookVideoLoop();
        VisualizerVideo.Pause();
        _videoB?.Pause();
        Disarm();
    }

    void VideoResumeAll()
    {
        ActiveVideo.SpeedRatio = VideoSpeed();
        ActiveVideo.Play();
        HookVideoLoop();
    }

    /// <summary>Puts the waiting player back on its first frame, paused (after a pause or a speed change).</summary>
    void Disarm()
    {
        if (!_videoArmed) return;
        _videoArmed = false;
        _videoPrimed = false;
        var standby = StandbyVideo;
        standby.Pause();
        standby.Position = TimeSpan.Zero;
    }

    internal void VideoSetSpeed(double speed)
    {
        if (!VideoLoaded) return;
        ActiveVideo.SpeedRatio = speed;
        Disarm();
    }

    double VideoSpeed() => Math.Clamp(Visualizer.BackgroundSpeed, 0.25, 2);

    void VideoLoopFrame(object? sender, EventArgs e)
    {
        if (!_visualizerVideoPlaying || !VideoLoaded || _videoLength.TotalSeconds < VideoMinLoopSeconds) return;
        var active = ActiveVideo;
        var remaining = (_videoLength - active.Position).TotalSeconds / VideoSpeed();

        if (!_videoArmed && remaining <= VideoArmLeadSeconds && remaining > VideoCutLeadSeconds)
        {
            // The waiting player starts moving (behind the playing one), so its picture is live at the cut.
            var standby = StandbyVideo;
            if (standby.Source is null) return;
            CancelVideoRewind();
            // The lower player can be fully visible: the upper one still covers it. The upper one stays
            // hidden until the cut.
            if (ReferenceEquals(standby, _videoB)) SetVideoOpacity(standby, 1);
            standby.SpeedRatio = VideoCrawlRate;
            standby.Play();
            _videoArmed = true;
            return;
        }

        if (_videoArmed && !_videoPrimed && remaining <= VideoPrimeLeadSeconds)
        {
            StandbyVideo.SpeedRatio = VideoSpeed();
            _videoPrimed = true;
        }

        if (remaining <= VideoCutLeadSeconds) CutToNextVideo();
    }

    /// <summary>The restart: the crawling player comes to the front at full speed; the finished one steps back.</summary>
    void CutToNextVideo()
    {
        var finished = ActiveVideo;
        var next = StandbyVideo;
        if (next.Source is null) return;
        if (!_videoArmed)
        {
            // Never armed (the end came too soon): start it now; this one may show the decoder gap.
            next.Position = TimeSpan.Zero;
            next.Play();
        }
        if (!_videoPrimed) next.SpeedRatio = VideoSpeed();
        // The layers never change order (re-ordering them blanks the picture for a frame): the first player
        // is always on top, and the cut shows it or hides it.
        if (ReferenceEquals(next, VisualizerVideo)) SetVideoOpacity(next, 1);
        else
        {
            SetVideoOpacity(next, 1);
            SetVideoOpacity(finished, 0);
        }
        finished.Pause();
        _videoArmed = false;
        _videoPrimed = false;
        _videoCurrent = 1 - _videoCurrent;
        InvalidateVisualizerContrast();

        // Rewound later, once the new one has been on screen for a while (rewinding empties its picture,
        // which is fine only once it is hidden behind the other).
        _videoToRewind = finished;
        _videoRewindTimer ??= CreateRewindTimer();
        _videoRewindTimer.Stop();
        _videoRewindTimer.Start();
    }

    static void SetVideoOpacity(MediaElement player, double value)
    {
        // The first player fades in when the video opens; that animation would hold its value.
        player.BeginAnimation(OpacityProperty, null);
        player.Opacity = value;
    }

    DispatcherTimer CreateRewindTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(VideoRewindDelayMs) };
        timer.Tick += (_, __) =>
        {
            timer.Stop();
            var player = _videoToRewind;
            _videoToRewind = null;
            if (player is null || ReferenceEquals(player, ActiveVideo) || player.Source is null) return;
            player.SpeedRatio = VideoSpeed();
            player.Position = TimeSpan.Zero;
        };
        return timer;
    }

    void CancelVideoRewind()
    {
        _videoRewindTimer?.Stop();
        var player = _videoToRewind;
        _videoToRewind = null;
        if (player is not null && !ReferenceEquals(player, ActiveVideo) && player.Source is not null)
            player.Position = TimeSpan.Zero;
    }

    void VisualizerVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (sender is not MediaElement element || !ReferenceEquals(element, ActiveVideo) || !ShouldRunVisualizer()) return;
        if (_videoLength.TotalSeconds >= VideoMinLoopSeconds)
        {
            CutToNextVideo();
            return;
        }
        // Too short for two players: the plain restart.
        InvalidateVisualizerContrast();
        element.Position = TimeSpan.Zero;
        element.Play();
    }
}
