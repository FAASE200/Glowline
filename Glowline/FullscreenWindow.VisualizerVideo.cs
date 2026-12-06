using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Glowline.Services;

namespace Glowline;

// Looping the background video as a plain restart, without the empty frame. A MediaElement that restarts
// shows one empty frame, and over the lyrics and credits that frame is a black block. So two players take
// turns: the second starts, hidden, a moment before the first ends, and at the end it is simply put in front
// (a straight cut, like a restart). The one that ended waits, paused and hidden, for its next turn.
public partial class FullscreenWindow
{
    // How long before the end the second player starts, so it already has frames when it takes over.
    // (It needs roughly 0.15 s to get going; the video continues from there, so only a few frames are skipped.)
    const double VideoPrerollSeconds = 0.22;
    const double VideoMinLoopSeconds = 1.6;

    MediaElement? _videoB;
    int _videoCurrent;
    bool _videoCrossing;
    bool _videoActiveEnded;
    long _videoEndedAt;
    TimeSpan _videoLength;
    DispatcherTimer? _videoLoopTimer;

    bool VideoLoaded => VisualizerVideo.Source is not null;

    MediaElement VideoOf(int index) => index == 0 ? VisualizerVideo : EnsureVideoB();

    /// <summary>The player showing the video right now (what the contrast sampler and the layout look at).</summary>
    MediaElement ActiveVideo => VideoOf(_videoCurrent);

    MediaElement EnsureVideoB()
    {
        if (_videoB is not null) return _videoB;
        var b = new MediaElement
        {
            Stretch = System.Windows.Media.Stretch.Fill,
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
            if (!_videoCrossing && _videoCurrent == 0) b.Pause();
            ApplyVisualizerSpeed();
            LayoutVisualizerBackground();
        };
        b.MediaEnded += VisualizerVideo_MediaEnded;
        VisualizerMediaCanvas.Children.Add(b);
        _videoB = b;
        return b;
    }

    void StartVisualizerVideo(string path)
    {
        _videoCurrent = 0;
        _videoCrossing = false;
        _videoActiveEnded = false;
        _videoLength = TimeSpan.Zero;
        var uri = new Uri(path);
        VisualizerVideo.Source = uri;
        // Play() opens the media; MediaOpened pauses it again if the window is minimized.
        VisualizerVideo.Play();
        _visualizerVideoPlaying = true;
        var b = EnsureVideoB();
        b.BeginAnimation(OpacityProperty, null);
        b.Opacity = 0;
        b.Source = uri;
        b.Play();
    }

    void StopVisualizerVideo()
    {
        _videoLoopTimer?.Stop();
        _videoCrossing = false;
        _videoActiveEnded = false;
        _videoCurrent = 0;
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

    /// <summary>Called when the first player knows how long the video is.</summary>
    void VideoOpenedFirst()
    {
        _videoLength = VisualizerVideo.NaturalDuration.HasTimeSpan ? VisualizerVideo.NaturalDuration.TimeSpan : TimeSpan.Zero;
        Log.Write($"visualizer video: length {_videoLength.TotalSeconds:0.0}s, speed {VideoSpeed():0.##}x");
        if (_videoLoopTimer is null)
        {
            _videoLoopTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
            _videoLoopTimer.Tick += (_, __) => VideoLoopTick();
        }
        if (_videoLength.TotalSeconds >= VideoMinLoopSeconds && ShouldRunVisualizer()) _videoLoopTimer.Start();
    }

    void VideoPauseAll()
    {
        _videoLoopTimer?.Stop();
        VisualizerVideo.Pause();
        _videoB?.Pause();
    }

    void VideoResumeAll()
    {
        ActiveVideo.Play();
        if (_videoCrossing) VideoOf(1 - _videoCurrent).Play();
        if (_videoLength.TotalSeconds >= VideoMinLoopSeconds) _videoLoopTimer?.Start();
    }

    internal void VideoSetSpeed(double speed)
    {
        if (!VideoLoaded) return;
        VisualizerVideo.SpeedRatio = speed;
        if (_videoB is not null) _videoB.SpeedRatio = speed;
    }

    double VideoSpeed() => Math.Clamp(Visualizer.BackgroundSpeed, 0.25, 2);

    void VideoLoopTick()
    {
        if (!_visualizerVideoPlaying || _videoLength.TotalSeconds < VideoMinLoopSeconds) return;
        var current = ActiveVideo;
        var speed = VideoSpeed();
        var remaining = (_videoLength - current.Position).TotalSeconds / speed;
        if (!_videoCrossing)
        {
            if (remaining <= VideoPrerollSeconds) StartVideoPreroll();
            return;
        }
        // The cut waits until the second player is really running, so what appears is video and not an
        // empty frame. The first player holds its last frame meanwhile.
        var next = VideoOf(1 - _videoCurrent);
        var ready = next.Position.TotalSeconds >= 0.06 * speed;
        var late = _videoActiveEnded && Environment.TickCount64 - _videoEndedAt > 1500;
        if ((remaining <= 0.02 || _videoActiveEnded) && (ready || late)) CutToNextVideo();
    }

    /// <summary>The second player starts from the top, hidden, a little before the first one ends.</summary>
    void StartVideoPreroll()
    {
        var next = VideoOf(1 - _videoCurrent);
        next.BeginAnimation(OpacityProperty, null);
        next.Opacity = 0;
        next.Position = TimeSpan.Zero;
        next.SpeedRatio = VideoSpeed();
        Panel.SetZIndex(next, 2);
        Panel.SetZIndex(ActiveVideo, 1);
        next.Play();
        _videoCrossing = true;
        _videoActiveEnded = false;
    }

    /// <summary>The restart itself: the second player is put in front and the first one steps back, hidden.</summary>
    void CutToNextVideo()
    {
        var finished = ActiveVideo;
        var next = VideoOf(1 - _videoCurrent);
        next.BeginAnimation(OpacityProperty, null);
        next.Opacity = 1;
        finished.Pause();
        finished.BeginAnimation(OpacityProperty, null);
        finished.Opacity = 0;
        finished.Position = TimeSpan.Zero;
        _videoCurrent = 1 - _videoCurrent;
        _videoCrossing = false;
        _videoActiveEnded = false;
    }

    void VisualizerVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        InvalidateVisualizerContrast();
        if (sender is not MediaElement element) return;
        if (_videoCrossing && ReferenceEquals(element, ActiveVideo))
        {
            // Ended before the cut: the timer takes over as soon as the second player is running.
            _videoActiveEnded = true;
            _videoEndedAt = Environment.TickCount64;
            return;
        }
        if (!ReferenceEquals(element, ActiveVideo) || !ShouldRunVisualizer()) return;
        // Too short to cross-fade, or the timer missed it: the plain restart.
        element.Position = TimeSpan.Zero;
        element.Play();
    }
}
