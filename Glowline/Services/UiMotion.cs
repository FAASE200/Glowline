using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Glowline.Services;

/// <summary>
/// Soft motion for the settings controls of every interface style, without touching their templates:
/// the switch thumb slides (and stretches while pressed) and its track color cross-fades, the active
/// segment slides to the new option, and hover/pressed layers fade instead of switching.
///
/// The templates keep their triggers; this only animates from the old look to the new one after a trigger
/// has applied, using transforms and opacity only (cheap, no effects), and stays still with Reduce motion.
/// </summary>
public static class UiMotion
{
    // Template parts this knows about (FullscreenWindow and MainWindow styles).
    static readonly string[] ThumbParts = { "Thumb", "SwThumb" };
    static readonly string[] TrackParts = { "Track", "SwTrack" };
    static readonly string[] PillParts = { "Active", "Fill" };
    static readonly string[] HoverParts = { "Hl", "Idle", "Track", "SwTrack", "Bd" };

    static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(230);
    static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(200);
    static readonly TimeSpan HoverTime = TimeSpan.FromMilliseconds(130);
    static readonly TimeSpan PressTime = TimeSpan.FromMilliseconds(120);

    static readonly IEasingFunction SlideEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };
    static readonly IEasingFunction SoftEase = new CubicEase { EasingMode = EasingMode.EaseOut };

    // Last settled opacity of a hover layer, to fade from it once the trigger has set the new one.
    static readonly ConditionalWeakTable<UIElement, StrongBox<double>> Settled = new();

    static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        var type = typeof(ToggleButton);
        EventManager.RegisterClassHandler(type, ToggleButton.CheckedEvent, new RoutedEventHandler(OnToggled), true);
        EventManager.RegisterClassHandler(type, ToggleButton.UncheckedEvent, new RoutedEventHandler(OnToggled), true);
        foreach (var t in new[] { typeof(ButtonBase) })
        {
            EventManager.RegisterClassHandler(t, UIElement.MouseEnterEvent, new MouseEventHandler(OnHover), true);
            EventManager.RegisterClassHandler(t, UIElement.MouseLeaveEvent, new MouseEventHandler(OnHover), true);
            EventManager.RegisterClassHandler(t, UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnPress), true);
            EventManager.RegisterClassHandler(t, UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnPress), true);
            EventManager.RegisterClassHandler(t, FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded), true);
        }
    }

    static bool Still => App.Designs?.Active is { ReduceMotion: true };

    static T? Part<T>(Control control, string[] names) where T : FrameworkElement
    {
        if (control.Template is null) return null;
        foreach (var name in names)
            if (control.Template.FindName(name, control) is T found) return found;
        return null;
    }

    static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Control control) return;
        if (control is RadioButton { IsChecked: true } && VisualTreeHelper.GetParent(control) is Panel row)
            control.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => RememberPill(row));
        foreach (var name in HoverParts)
            if (control.Template?.FindName(name, control) is UIElement part)
                Remember(part, part.Opacity);
    }

    static void Remember(UIElement part, double value)
    {
        if (Settled.TryGetValue(part, out var box)) box.Value = value;
        else Settled.Add(part, new StrongBox<double>(value));
    }

    // ------------------------------------------------------------------
    // Hover and pressed: fade the layer the trigger just changed.

    static void OnHover(object sender, MouseEventArgs e) => FadeLayersSoon(sender as Control);

    static void FadeLayersSoon(Control? control)
    {
        if (control is null) return;
        // After the triggers have run, before the frame is drawn.
        control.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => FadeLayers(control));
    }

    static void FadeLayers(Control control)
    {
        if (control.Template is null) return;
        foreach (var name in HoverParts)
        {
            if (control.Template.FindName(name, control) is not UIElement part) continue;
            var target = (double)part.GetAnimationBaseValue(UIElement.OpacityProperty);
            var from = Settled.TryGetValue(part, out var box) ? box.Value : target;
            if (part.HasAnimatedProperties) from = part.Opacity;
            Remember(part, target);
            if (Still || Math.Abs(from - target) < 0.004) continue;
            part.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, target, HoverTime)
            {
                EasingFunction = SoftEase,
                FillBehavior = FillBehavior.Stop,
            });
        }
    }

    // ------------------------------------------------------------------
    // Pressed: the switch thumb stretches toward where it will go (iOS).

    static void OnPress(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ToggleButton toggle) return;
        FadeLayersSoon(toggle);
        if (Still || Part<FrameworkElement>(toggle, ThumbParts) is not { } thumb) return;
        var down = e.ButtonState == MouseButtonState.Pressed;
        var (scale, _) = ThumbTransforms(thumb);
        thumb.RenderTransformOrigin = new Point(toggle.IsChecked == true ? 1 : 0, 0.5);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(down ? 1.22 : 1, PressTime) { EasingFunction = SoftEase });
    }

    static (ScaleTransform Scale, TranslateTransform Move) ThumbTransforms(FrameworkElement thumb)
    {
        if (thumb.RenderTransform is TransformGroup { Children.Count: 2 } g &&
            g.Children[0] is ScaleTransform s && g.Children[1] is TranslateTransform t)
            return (s, t);
        var scale = new ScaleTransform();
        var move = new TranslateTransform();
        thumb.RenderTransform = new TransformGroup { Children = { scale, move } };
        return (scale, move);
    }

    // ------------------------------------------------------------------
    // Checked / unchecked

    static void OnToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || !toggle.IsLoaded || !toggle.IsVisible) return;
        var on = toggle.IsChecked == true;

        if (Part<FrameworkElement>(toggle, ThumbParts) is { } thumb)
        {
            SlideThumb(toggle, thumb, on);
            return;
        }

        if (toggle is RadioButton && Part<FrameworkElement>(toggle, PillParts) is { } ownPill &&
            VisualTreeHelper.GetParent(toggle) is Panel row)
        {
            // The option being left is where the pill starts, if the row was never seen settled before.
            if (!on && !PillAt.TryGetValue(row, out _) && RectIn(ownPill, row) is { IsEmpty: false } left)
                PillAt.Add(row, new StrongBox<Rect>(left));
            if (!PendingRows.Add(row)) return;
            // Several checked/unchecked events can arrive for one change (the app may re-check options while
            // it applies one): look once, after all of them, at which option ended up checked.
            toggle.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                PendingRows.Remove(row);
                SlidePill(row);
            });
        }
    }

    static readonly HashSet<Panel> PendingRows = new();
    // Where the active pill of each segment row was last seen, in the row's own space.
    static readonly ConditionalWeakTable<Panel, StrongBox<Rect>> PillAt = new();

    static (RadioButton Option, FrameworkElement Pill)? CheckedOption(Panel row)
    {
        foreach (var child in row.Children)
            if (child is RadioButton { IsChecked: true } option && Part<FrameworkElement>(option, PillParts) is { } pill)
                return (option, pill);
        return null;
    }

    static Rect RectIn(FrameworkElement element, Visual row)
    {
        if (element.ActualWidth < 1) return Rect.Empty;
        try
        {
            return element.TransformToAncestor(row).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }
    }

    static void RememberPill(Panel row)
    {
        if (CheckedOption(row) is not { } current) return;
        var rect = RectIn(current.Pill, row);
        if (rect.IsEmpty) return;
        if (PillAt.TryGetValue(row, out var box)) box.Value = rect;
        else PillAt.Add(row, new StrongBox<Rect>(rect));
    }

    static void SlideThumb(ToggleButton toggle, FrameworkElement thumb, bool on)
    {
        var track = Part<Border>(toggle, TrackParts);
        // The old track color, to fade out over the new one.
        var oldBrush = track?.Background;
        toggle.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (Still) return;
            if (thumb.Parent is not FrameworkElement host || host.ActualWidth < 1) return;
            // Where the thumb sits now and where it sat: the template mirrors it, so the distance is the slack.
            var slack = host.ActualWidth - thumb.ActualWidth - thumb.Margin.Left - thumb.Margin.Right;
            if (slack <= 0) return;
            var (scale, move) = ThumbTransforms(thumb);
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(on ? -slack : slack, 0, SlideTime)
            {
                EasingFunction = SlideEase,
            });
            thumb.RenderTransformOrigin = new Point(on ? 1 : 0, 0.5);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, PressTime) { EasingFunction = SoftEase });

            if (track?.Parent is Panel panel && oldBrush is not null && !ReferenceEquals(oldBrush, track.Background))
            {
                var ghost = new Border
                {
                    Background = oldBrush,
                    CornerRadius = track.CornerRadius,
                    IsHitTestVisible = false,
                    Opacity = track.Opacity,
                };
                panel.Children.Insert(panel.Children.IndexOf(track) + 1, ghost);
                var fade = new DoubleAnimation(0, FadeTime) { EasingFunction = SoftEase };
                fade.Completed += (_, __) => panel.Children.Remove(ghost);
                ghost.BeginAnimation(UIElement.OpacityProperty, fade);
            }
        });
    }

    static void SlidePill(Panel row)
    {
        if (CheckedOption(row) is not { } current) return;
        var pill = current.Pill;
        var now = RectIn(pill, row);
        var had = PillAt.TryGetValue(row, out var box) ? box.Value : Rect.Empty;
        RememberPill(row);
        if (Still || now.IsEmpty || had == now) return;
        if (had.IsEmpty || Math.Abs(had.Top - now.Top) > 2)
        {
            pill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, pill.Opacity, FadeTime)
            {
                EasingFunction = SoftEase,
                FillBehavior = FillBehavior.Stop,
            });
            return;
        }

        var scale = new ScaleTransform(had.Width / now.Width, 1);
        var move = new TranslateTransform(had.Left - now.Left, 0);
        pill.RenderTransformOrigin = new Point(0, 0.5);
        pill.RenderTransform = new TransformGroup { Children = { scale, move } };
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        // While it travels the pill passes under the other options' labels, not over them.
        var option = current.Option;
        Panel.SetZIndex(option, -1);
        var grow = new DoubleAnimation(1, SlideTime) { EasingFunction = ease };
        grow.Completed += (_, __) => option.ClearValue(Panel.ZIndexProperty);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, SlideTime) { EasingFunction = ease });
    }
}
