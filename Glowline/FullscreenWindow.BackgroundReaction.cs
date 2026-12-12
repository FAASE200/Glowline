using System;
using System.Windows;
using System.Windows.Media;
using Glowline.Models;
using Glowline.Services;

namespace Glowline;

/// <summary>
/// The background moving with the music: zoom, faster playback, a flash and a shake, all from one smoothed level.
/// While the design asks for none of it, nothing here runs.
/// </summary>
public partial class FullscreenWindow
{
    double _bgLevel;
    /// <summary>The music's multiplier of the background playback speed (1 = as set).</summary>
    double _bgSpeedBoost = 1;
    double _bgSpeedSince;
    BackgroundMotion _bgMotion = BackgroundMotion.Still;
    ScaleTransform? _bgScale;
    TranslateTransform? _bgMove;

    bool BackgroundReactsOn => _visualizerActive && BackgroundReaction.IsOn(Visualizer) && !App.Designs.Active.ReduceMotion;

    /// <summary>The speed the background plays at right now: the design's speed times the music's push.</summary>
    double BackgroundPlaybackRate() =>
        Math.Clamp(Math.Clamp(Visualizer.BackgroundSpeed, 0.25, 2) * _bgSpeedBoost, 0.25, BackgroundReaction.MaxPlaybackRate);

    void UpdateBackgroundReaction(in AudioFrame frame, double dt)
    {
        if (!BackgroundReactsOn)
        {
            if (_bgLevel != 0 || _bgSpeedBoost != 1 || _bgMotion != BackgroundMotion.Still) ResetBackgroundReaction();
            return;
        }
        var v = Visualizer;
        _bgLevel = BackgroundReaction.Step(_bgLevel, ReactionEngine.Signal(v.BackgroundReactSource, frame), dt, v.BackgroundReactSmooth);
        var motion = BackgroundReaction.Motion(v, _bgLevel);
        ApplyBackgroundMotion(motion);

        // Playback speed: changed in steps and at most ~12 times a second, so the players are not flooded.
        _bgSpeedSince += dt;
        var boost = Math.Round(motion.Speed * 20) / 20;
        if (Math.Abs(boost - _bgSpeedBoost) >= 0.1 && _bgSpeedSince >= 0.08 || boost == 1 && _bgSpeedBoost != 1)
        {
            _bgSpeedBoost = boost;
            _bgSpeedSince = 0;
            PushBackgroundSpeed();
        }
    }

    void ApplyBackgroundMotion(BackgroundMotion motion)
    {
        if (motion == _bgMotion) return;
        _bgMotion = motion;
        var still = Math.Abs(motion.Zoom - 1) < 0.0005 && motion.Shake <= 0;
        if (still)
        {
            if (VisualizerMediaCanvas.RenderTransform is not MatrixTransform { Matrix.IsIdentity: true })
                VisualizerMediaCanvas.RenderTransform = Transform.Identity;
        }
        else
        {
            if (_bgScale is null)
            {
                _bgScale = new ScaleTransform();
                _bgMove = new TranslateTransform();
            }
            var group = VisualizerMediaCanvas.RenderTransform as TransformGroup;
            if (group is null || group.Children.Count != 2 || !ReferenceEquals(group.Children[0], _bgScale))
            {
                VisualizerMediaCanvas.RenderTransformOrigin = new Point(0.5, 0.5);
                VisualizerMediaCanvas.RenderTransform = new TransformGroup { Children = { _bgScale, _bgMove! } };
            }
            _bgScale.ScaleX = _bgScale.ScaleY = motion.Zoom;
            var (sx, sy) = ReactionEngine.ShakeOffset(motion.Shake, _sceneTime);
            _bgMove!.X = sx * VisualizerLayer.ActualWidth;
            _bgMove.Y = sy * VisualizerLayer.ActualHeight;
        }

        if (motion.Flash > 0.002)
        {
            VisualizerFlash.Opacity = Math.Clamp(motion.Flash, 0, 1);
            if (VisualizerFlash.Visibility != Visibility.Visible) VisualizerFlash.Visibility = Visibility.Visible;
        }
        else if (VisualizerFlash.Visibility != Visibility.Collapsed)
        {
            VisualizerFlash.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Hands the current speed to a playing video (not during its loop hand-over) and to the GIF timer.</summary>
    void PushBackgroundSpeed()
    {
        try
        {
            if (VideoLoaded && !_videoArmed) ActiveVideo.SpeedRatio = VideoSpeed();
        }
        catch (Exception ex)
        {
            Log.Write("background speed: " + ex.Message);
        }
        // The GIF timer picks the new speed up at its next frame (GifDelay).
    }

    internal string DebugBackgroundMotion() =>
        $"on={BackgroundReactsOn} level={_bgLevel:0.00} zoom={_bgMotion.Zoom:0.000} flash={_bgMotion.Flash:0.00} shake={_bgMotion.Shake:0.000} rate={BackgroundPlaybackRate():0.00}";

    void ResetBackgroundReaction()
    {
        _bgLevel = 0;
        ApplyBackgroundMotion(BackgroundMotion.Still);
        if (_bgSpeedBoost != 1)
        {
            _bgSpeedBoost = 1;
            PushBackgroundSpeed();
        }
    }
}
