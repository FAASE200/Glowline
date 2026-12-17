using System.Windows;
using System.Windows.Data;
using Glowline.Models;

namespace Glowline;

/// <summary>
/// The animated cover background (Apple Music style) for the regular designs and for the visualizer. Each one follows
/// the blurred cover picture the window already keeps up to date, and moves faster on the beat.
/// </summary>
public partial class FullscreenWindow
{
    bool _coverFlowsReady;
    /// <summary>The beat as SoundSense hands it to the background right now (0 when it is off).</summary>
    double _senseLevel;

    void EnsureCoverFlows()
    {
        if (_coverFlowsReady) return;
        _coverFlowsReady = true;
        DarkCoverFlow.Follow(BackdropImage);
        LightCoverFlow.Follow(LightBackdropImage);
        VisualizerCoverFlow.Follow(BackdropImage);
        // The regular ones fade in and out with the still picture they replace.
        DarkCoverFlow.SetBinding(OpacityProperty, new Binding(nameof(Opacity)) { Source = BackdropImage });
        LightCoverFlow.SetBinding(OpacityProperty, new Binding(nameof(Opacity)) { Source = LightBackdropImage });
    }

    /// <summary>The blurred cover of the regular designs moves (Apple Music style) instead of standing still.</summary>
    bool DesignCoverFlowOn()
    {
        var background = App.Designs.Active.Background;
        return background.Kind == BackgroundKind.CoverBlur && background.Animated && !App.LowResources;
    }

    void ApplyDesignCoverFlow()
    {
        EnsureCoverFlows();
        var on = DesignCoverFlowOn();
        var flow = on ? Visibility.Visible : Visibility.Collapsed;
        DarkCoverFlow.Visibility = flow;
        LightCoverFlow.Visibility = flow;
        // The still picture stays (its opacity drives the fade) but is not drawn under the moving one.
        BackdropImage.Visibility = on ? Visibility.Hidden : Visibility.Visible;
        LightBackdropImage.Visibility = on ? Visibility.Hidden : Visibility.Visible;
    }

    /// <summary>1 while the song plays; slows down to 0 when it is paused, and then nothing is drawn any more.</summary>
    double _flowPace = 1;

    bool CoverFlowSettling => !_lyrics.IsPlaying && _flowPace > 0 &&
        (DarkCoverFlow.IsVisible || LightCoverFlow.IsVisible || VisualizerCoverFlow.IsVisible);

    void AdvanceCoverFlows(double dt)
    {
        _flowPace = System.Math.Clamp(_flowPace + (_lyrics.IsPlaying ? dt : -dt) / 1.2, 0, 1);
        if (_flowPace <= 0) return;
        // Eased, so that it neither stops nor starts dead.
        dt *= _flowPace * _flowPace * (3 - 2 * _flowPace);
        if (!_coverFlowsReady) return;
        var calm = App.Designs.Active.ReduceMotion;
        var step = calm ? 0 : dt;
        if (DarkCoverFlow.IsVisible || LightCoverFlow.IsVisible)
        {
            var speed = CoverFlow.Speed(_senseLevel, 2.5);
            var zoom = 1 + 0.05 * _senseLevel;
            if (DarkCoverFlow.IsVisible) DarkCoverFlow.Advance(step, speed, zoom);
            if (LightCoverFlow.IsVisible) LightCoverFlow.Advance(step, speed, zoom);
        }
        if (_visualizerActive && VisualizerCoverFlow.IsVisible)
        {
            // In the visualizer it follows the background's own reaction to the music.
            VisualizerCoverFlow.Advance(step, _bgSpeedBoost, _bgMotion.Zoom);
        }
    }
}
