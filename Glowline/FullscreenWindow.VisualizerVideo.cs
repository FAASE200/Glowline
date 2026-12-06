using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Glowline;

// Looping the background video without a gap. A MediaElement that restarts shows one empty frame,
// and over the lyrics and credits that frame is a black block. So two players take turns: the second
// starts a moment before the first ends and fades in over it, and the one that just ended waits,
// paused and hidden, until its turn comes round again.
public partial class FullscreenWindow
{
    const double VideoFadeSeconds = 0.4;
    const double VideoMinLoopSeconds = 1.6;

    MediaElement? _videoB;
    int _videoCurrent;
    bool _videoCrossing;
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
        var remaining = (_videoLength - current.Position).TotalSeconds / VideoSpeed();
        if (!_videoCrossing)
        {
            if (remaining <= VideoFadeSeconds + 0.05) StartVideoCrossfade();
        }
        else if (remaining <= 0.03)
        {
            FinishVideoCrossfade();
        }
    }

    void StartVideoCrossfade()
    {
        var current = ActiveVideo;
        var next = VideoOf(1 - _videoCurrent);
        next.Position = TimeSpan.Zero;
        next.SpeedRatio = VideoSpeed();
        Panel.SetZIndex(next, 2);
        Panel.SetZIndex(current, 1);
        next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(VideoFadeSeconds)));
        next.Play();
        _videoCrossing = true;
    }

    void FinishVideoCrossfade()
    {
        var finished = ActiveVideo;
        var next = VideoOf(1 - _videoCurrent);
        next.BeginAnimation(OpacityProperty, null);
        next.Opacity = 1;
        // The one that just ended is hidden under the other, back at its first frame for next time.
        finished.Pause();
        finished.BeginAnimation(OpacityProperty, null);
        finished.Opacity = 0;
        finished.Position = TimeSpan.Zero;
        _videoCurrent = 1 - _videoCurrent;
        _videoCrossing = false;
    }

    void VisualizerVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        InvalidateVisualizerContrast();
        if (sender is not MediaElement element) return;
        if (_videoCrossing && ReferenceEquals(element, ActiveVideo))
        {
            FinishVideoCrossfade();
            return;
        }
        if (!ReferenceEquals(element, ActiveVideo) || !ShouldRunVisualizer()) return;
        // Too short to cross-fade, or the timer missed it: the plain restart.
        element.Position = TimeSpan.Zero;
        element.Play();
    }
}
