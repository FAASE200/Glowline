using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glowline.Services;

namespace Glowline;

// Looping the background video.
//
// Root cause of the "black box" at the loop point (measured with a local frame detector, 2026-12-06):
// a MediaElement that is rewound, or resumed from pause, presents no picture for 2-4 render frames
// (~130 ms) while Media Foundation restarts its decoder and swaps its video surface. Every restart
// technique we tried (one player rewound, two players taking turns, MediaTimeline repeat) goes through
// one of those two steps, so the empty video surface always reached the screen: as a black frame
// behind the text, seen through the lyrics veil and around the shadows of the lyrics and credits.
//
// The fix keeps the picture on screen instead of trying to avoid the gap: one frame of the video
// (captured once, early in the first play) is held in an Image above the player while it is rewound,
// and taken away as soon as the player is past that frame again. The restart reads as a straight cut.
// The cover goes up two frames before the rewind: in the same frame it still let a dark frame through.
// Verified with docs/handoff-opus/tools/boxcap.py: 0 dark frames over 30+ restarts, 5 videos, 1x/2x,
// hardware and --soft rendering.
public partial class FullscreenWindow
{
    // How long before the end the cut happens (the check runs every rendered frame).
    const double VideoCutLeadSeconds = 0.075;
    // Rendered frames the cover is on screen before the player rewinds under it.
    const int VideoCoverRaiseFrames = 2;
    // Where the cover frame is taken from: early in the video, in its first play.
    const double VideoCoverFrom = 0.10;
    // The cover goes away once the player is past the covered frame (no step back) and has had this long
    // (real time) to present again: the empty surface lasts ~130 ms after a rewind.
    const double VideoCoverRevealAfter = 0.04;
    const double VideoCoverMinHold = 0.18;
    const double VideoCoverMaxSeconds = 1.2;
    // Shorter than this, a frozen cover would be a large part of the clip: the plain restart is used.
    const double VideoMinLoopSeconds = 1.0;

    Image? _videoCover;
    BitmapSource? _videoCoverBitmap;
    TimeSpan _videoCoverAt;
    TimeSpan _videoLength;
    bool _videoCoverShown;
    int _videoCoverRaisedFrames;
    bool _videoLoopHooked;
    DateTime _videoCoverSince;

    bool VideoLoaded => VisualizerVideo.Source is not null;

    /// <summary>The element showing the video right now (what the contrast sampler looks at).</summary>
    FrameworkElement ActiveVideo => _videoCoverShown && _videoCover is not null ? _videoCover : VisualizerVideo;

    Image EnsureVideoCover()
    {
        if (_videoCover is not null) return _videoCover;
        _videoCover = new Image
        {
            Stretch = Stretch.Fill,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(_videoCover, BitmapScalingMode.Linear);
        Panel.SetZIndex(_videoCover, 3);
        VisualizerMediaCanvas.Children.Add(_videoCover);
        return _videoCover;
    }

    void StartVisualizerVideo(string path)
    {
        _videoLength = TimeSpan.Zero;
        DropVideoCover();
        VisualizerVideo.Source = new Uri(path);
        // Play() opens the media; MediaOpened pauses it again if the window is minimized.
        VisualizerVideo.Play();
        _visualizerVideoPlaying = true;
    }

    void StopVisualizerVideo()
    {
        UnhookVideoLoop();
        _videoLength = TimeSpan.Zero;
        DropVideoCover();
        VisualizerVideo.Opacity = 0;
        VisualizerVideo.Stop();
        VisualizerVideo.Source = null;
    }

    void DropVideoCover()
    {
        _videoCoverShown = false;
        _videoCoverRaisedFrames = 0;
        _videoCoverBitmap = null;
        _videoCoverAt = TimeSpan.Zero;
        if (_videoCover is null) return;
        _videoCover.Visibility = Visibility.Collapsed;
        _videoCover.Source = null;
    }

    /// <summary>Called when the player knows how long the video is.</summary>
    void VideoOpenedFirst()
    {
        _videoLength = VisualizerVideo.NaturalDuration.HasTimeSpan ? VisualizerVideo.NaturalDuration.TimeSpan : TimeSpan.Zero;
        Log.Write($"visualizer video: length {_videoLength.TotalSeconds:0.0}s, speed {VideoSpeed():0.##}x");
        if (ShouldRunVisualizer()) HookVideoLoop();
    }

    // The loop check runs with the render loop: a 30 ms timer could miss the end by a frame or two.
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
    }

    void VideoResumeAll()
    {
        VisualizerVideo.Play();
        HookVideoLoop();
    }

    internal void VideoSetSpeed(double speed)
    {
        if (!VideoLoaded) return;
        VisualizerVideo.SpeedRatio = speed;
    }

    double VideoSpeed() => Math.Clamp(Visualizer.BackgroundSpeed, 0.25, 2);

    void VideoLoopFrame(object? sender, EventArgs e)
    {
        if (!_visualizerVideoPlaying || !VideoLoaded) return;
        var position = VisualizerVideo.Position;

        if (_videoCoverRaisedFrames > 0)
        {
            // The cover is up; once it has been on screen for a couple of frames the player rewinds under it.
            if (++_videoCoverRaisedFrames > VideoCoverRaiseFrames) RewindUnderCover();
            return;
        }

        if (_videoCoverShown)
        {
            // Past the covered frame again (and never stuck if the clock does not move): show the player.
            var held = (DateTime.UtcNow - _videoCoverSince).TotalSeconds;
            if (held >= VideoCoverMinHold && position >= _videoCoverAt + TimeSpan.FromSeconds(VideoCoverRevealAfter)
                    && position < _videoLength - TimeSpan.FromSeconds(0.2)
                || held > VideoCoverMaxSeconds)
            {
                _videoCoverShown = false;
                _videoCover!.Visibility = Visibility.Collapsed;
            }
            return;
        }

        if (_videoCoverBitmap is null && position.TotalSeconds >= VideoCoverFrom && position.TotalSeconds <= VideoCoverMaxSeconds * 0.5)
            CaptureVideoCover(position);

        var remaining = (_videoLength - position).TotalSeconds / VideoSpeed();
        if (remaining <= VideoCutLeadSeconds) RestartVideo();
    }

    /// <summary>Keeps one real frame of the video (from its start) to hold on screen while the player rewinds.</summary>
    void CaptureVideoCover(TimeSpan position)
    {
        var w = VisualizerVideo.NaturalVideoWidth;
        var h = VisualizerVideo.NaturalVideoHeight;
        if (w < 2 || h < 2) return;
        // Natural size, capped: it is stretched like the player, so it lines up at any zoom or fit.
        var scale = Math.Min(1, 1920.0 / Math.Max(w, h));
        var pw = Math.Max(2, (int)Math.Round(w * scale));
        var ph = Math.Max(2, (int)Math.Round(h * scale));
        try
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(VisualizerVideo) { Stretch = Stretch.Fill }, null, new Rect(0, 0, pw, ph));
            var bitmap = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            // A frame that is still empty (the player has not drawn yet) is no use: try again next frame.
            var probe = new byte[4 * 16];
            var empty = true;
            for (var i = 1; i <= 4 && empty; i++)
            {
                bitmap.CopyPixels(new Int32Rect(pw * i / 5, ph / 2, 16, 1), probe, 4 * 16, 0);
                for (var k = 0; k < probe.Length; k += 4)
                    if (probe[k + 3] > 0 && (probe[k] > 3 || probe[k + 1] > 3 || probe[k + 2] > 3)) { empty = false; break; }
            }
            if (empty) return;
            _videoCoverBitmap = Opaque(bitmap);
            _videoCoverAt = position;
            var cover = EnsureVideoCover();
            cover.Source = bitmap;
            LayoutVideoCover();
        }
        catch (Exception ex)
        {
            Log.Write("visualizer video cover: " + ex.Message);
            _videoCoverAt = TimeSpan.FromSeconds(VideoCoverMaxSeconds); // stop trying
            _videoCoverBitmap = null;
        }
    }

    /// <summary>
    /// The copy of a video frame can come back partly transparent (software rendering hands the frame over
    /// with alpha below 1). Over the empty player that reads as a dark frame, so the pixels are made opaque.
    /// </summary>
    static BitmapSource Opaque(BitmapSource source)
    {
        var w = source.PixelWidth;
        var h = source.PixelHeight;
        var pixels = new byte[w * h * 4];
        source.CopyPixels(pixels, w * 4, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            int a = pixels[i + 3];
            if (a == 255) continue;
            if (a == 0)
            {
                pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
            }
            else
            {
                pixels[i] = (byte)Math.Min(255, pixels[i] * 255 / a);
                pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] * 255 / a);
                pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] * 255 / a);
            }
            pixels[i + 3] = 255;
        }
        var opaque = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
        opaque.Freeze();
        return opaque;
    }

    /// <summary>The cover sits exactly where the player is.</summary>
    void LayoutVideoCover()
    {
        if (_videoCover is null) return;
        _videoCover.Width = VisualizerVideo.Width;
        _videoCover.Height = VisualizerVideo.Height;
        Canvas.SetLeft(_videoCover, Canvas.GetLeft(VisualizerVideo));
        Canvas.SetTop(_videoCover, Canvas.GetTop(VisualizerVideo));
    }

    /// <summary>
    /// The restart itself, in two steps: the held frame goes on top first, and the player rewinds a couple of
    /// frames later. Rewinding in the same frame as the cover appears lets one dark frame through (the new
    /// image is not on screen yet when the player empties its surface; measured with software rendering).
    /// </summary>
    void RestartVideo()
    {
        if (_videoCoverBitmap is null || _videoCover is null)
        {
            RewindVideo();
            return;
        }
        if (_videoCoverRaisedFrames > 0 || _videoCoverShown) return;
        LayoutVideoCover();
        _videoCover.Visibility = Visibility.Visible;
        _videoCoverRaisedFrames = 1;
    }

    void RewindUnderCover()
    {
        _videoCoverRaisedFrames = 0;
        _videoCoverShown = true;
        _videoCoverSince = DateTime.UtcNow;
        RewindVideo();
    }

    void RewindVideo()
    {
        VisualizerVideo.Position = TimeSpan.Zero;
        VisualizerVideo.Play();
    }

    void VisualizerVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        InvalidateVisualizerContrast();
        if (!ShouldRunVisualizer()) return;
        // Normally the render-loop check has already restarted it; this is the fallback (and short clips).
        if (_videoCoverRaisedFrames > 0) RewindUnderCover();
        else if (!_videoCoverShown) RewindVideo();
    }
}
