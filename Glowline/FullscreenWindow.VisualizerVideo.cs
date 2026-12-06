using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Glowline.Services;

namespace Glowline;

// Looping the background video as a plain restart, without the empty frame. A MediaElement that restarts
// shows one empty frame, and over the lyrics and credits that frame is a black block. So two players take
// turns: the second waits hidden, paused on its first frame, and when the first ends it is put in front and
// starts (a straight cut, like a restart). The one that ended is rewound and waits, paused and hidden.
public partial class FullscreenWindow
{
    // The cut happens this close to the end (the timer ticks every 30 ms).
    const double VideoCutLeadSeconds = 0.012;
    // How long the new player gets to put its first frames on screen before the old one is rewound.
    const int VideoRewindDelayMs = 450;
    const double VideoMinLoopSeconds = 1.6;

    MediaElement? _videoB;
    int _videoCurrent;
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
            if (_videoCurrent == 0)
            {
                b.Pause();
                b.Position = TimeSpan.Zero;
            }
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
        _videoLength = TimeSpan.Zero;
        var uri = new Uri(path);
        VisualizerVideo.Source = uri;
        // Play() opens the media; MediaOpened pauses it again if the window is minimized.
        VisualizerVideo.Play();
        _visualizerVideoPlaying = true;
        var b = EnsureVideoB();
        b.BeginAnimation(OpacityProperty, null);
        b.Opacity = 0;
        Panel.SetZIndex(VisualizerVideo, 1);
        Panel.SetZIndex(b, 0);
        b.Source = uri;
        b.Play();
    }

    void StopVisualizerVideo()
    {
        _videoLoopTimer?.Stop();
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
        // The waiting player is shown too, just behind the other one: a player that is not drawn does not keep
        // its picture, and it must have one ready. It joins in once the first one has finished fading in.
        if (_videoB is { Opacity: < 1 } waiting && VisualizerVideo.Opacity >= 0.999)
        {
            waiting.BeginAnimation(OpacityProperty, null);
            waiting.Opacity = 1;
        }
        var remaining = (_videoLength - ActiveVideo.Position).TotalSeconds / VideoSpeed();
        if (remaining <= VideoCutLeadSeconds) CutToNextVideo();
    }

    /// <summary>
    /// The restart itself. The other player has been waiting, paused on the first frame, so it already shows
    /// real picture: it is brought to the front and starts, and the one that finished steps back behind it and is rewound.
    /// </summary>
    void CutToNextVideo()
    {
        var finished = ActiveVideo;
        var next = VideoOf(1 - _videoCurrent);
        if (next.Source is null) return;
        next.SpeedRatio = VideoSpeed();
        Panel.SetZIndex(next, 2);
        Panel.SetZIndex(finished, 1);
        next.Play();
        finished.Pause();
        // The one that finished keeps its last frame on screen until the new one is really drawing, then it is
        // rewound (that makes it blank, which is why it must already be hidden behind the other one).
        var rewind = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(VideoRewindDelayMs) };
        rewind.Tick += (_, __) =>
        {
            rewind.Stop();
            if (!ReferenceEquals(finished, ActiveVideo)) finished.Position = TimeSpan.Zero;
        };
        rewind.Start();
        _videoCurrent = 1 - _videoCurrent;
    }

    void VisualizerVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        InvalidateVisualizerContrast();
        if (sender is not MediaElement element) return;
        if (!ReferenceEquals(element, ActiveVideo) || !ShouldRunVisualizer()) return;
        if (_videoLength.TotalSeconds >= VideoMinLoopSeconds)
        {
            CutToNextVideo();
            return;
        }
        // Too short for two players: the plain restart.
        element.Position = TimeSpan.Zero;
        element.Play();
    }
}
