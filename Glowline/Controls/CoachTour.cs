using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Glowline.Localization;
using Glowline.Services;

namespace Glowline.Controls;

/// <summary>One stop of a guided tour.</summary>
public sealed class TourStep
{
    /// <summary>The element to point at; null (or hidden) shows the card in the middle.</summary>
    public Func<FrameworkElement?>? Target { get; init; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    /// <summary>Runs before the step shows (open a panel, scroll something into view).</summary>
    public Action? Enter { get; init; }
    /// <summary>The tour moves on when the highlighted element is clicked.</summary>
    public bool AdvanceOnClick { get; init; }
}

/// <summary>
/// A guided tour drawn over a window: the screen dims except for a lit hole around the
/// element being explained, with a card that says what it does. The hole lets clicks
/// through, so the person tries the real control while the tour waits.
/// </summary>
public sealed class CoachTour
{
    const double HolePadding = 8;
    const double CardWidth = 330;
    const double Gap = 14;
    static readonly TimeSpan MoveTime = TimeSpan.FromMilliseconds(280);

    readonly Panel _host;
    readonly IReadOnlyList<TourStep> _steps;
    readonly Action<bool> _finished;
    readonly bool _still;
    readonly Grid _layer = new();
    readonly RectangleGeometry _hole = new(new Rect(0, 0, 0, 0), 12, 12);
    readonly RectangleGeometry _screen = new();
    readonly Border _ring = new();
    readonly Border _card = new();
    readonly TextBlock _counter = new();
    readonly TextBlock _title = new();
    readonly TextBlock _body = new();
    readonly TextBlock _hint = new();
    readonly Button _back = new();
    readonly Button _next = new();
    readonly Button _skip = new();
    readonly DispatcherTimer _follow;
    int _index = -1;
    FrameworkElement? _target;
    Rect _lastHole = Rect.Empty;
    bool _placed;
    bool _done;

    public CoachTour(Panel host, IReadOnlyList<TourStep> steps, bool reduceMotion, Action<bool> finished)
    {
        _host = host;
        _steps = steps;
        _still = reduceMotion;
        _finished = finished;
        _follow = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        _follow.Tick += (_, __) => Place(animate: true);
        Build();
    }

    public bool IsOpen => !_done && _index >= 0;

    void Build()
    {
        Panel.SetZIndex(_layer, 5000);
        Grid.SetRowSpan(_layer, 99);
        Grid.SetColumnSpan(_layer, 99);
        _layer.SetResourceReference(TextElement.FontFamilyProperty, "UiFontFamily");

        // The dim layer is the whole screen minus the hole; the hole lets clicks through.
        var dim = new Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x9E, 0x04, 0x04, 0x08)),
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, _screen, _hole),
        };
        _layer.Children.Add(dim);

        _ring.BorderThickness = new Thickness(2);
        _ring.CornerRadius = new CornerRadius(14);
        _ring.HorizontalAlignment = HorizontalAlignment.Left;
        _ring.VerticalAlignment = VerticalAlignment.Top;
        _ring.IsHitTestVisible = false;
        _ring.SetResourceReference(Border.BorderBrushProperty, "SettingsAccent");
        _layer.Children.Add(_ring);

        _counter.FontSize = 11.5;
        _counter.FontWeight = FontWeights.SemiBold;
        _counter.SetResourceReference(TextBlock.ForegroundProperty, "SettingsAccent");
        _title.FontSize = 17;
        _title.FontWeight = FontWeights.SemiBold;
        _title.TextWrapping = TextWrapping.Wrap;
        _title.Margin = new Thickness(0, 6, 0, 0);
        _title.SetResourceReference(TextBlock.ForegroundProperty, "SettingsInk");
        _body.FontSize = 13;
        _body.LineHeight = 19;
        _body.TextWrapping = TextWrapping.Wrap;
        _body.Margin = new Thickness(0, 6, 0, 0);
        _body.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        _hint.FontSize = 12;
        _hint.FontWeight = FontWeights.SemiBold;
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.Margin = new Thickness(0, 10, 0, 0);
        _hint.Text = Loc.T("TourTryIt");
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "SettingsAccent");

        _skip.Content = Loc.T("TourSkip");
        _skip.Style = (Style)_host.FindResource("SettingsAction");
        _skip.Padding = new Thickness(12, 7, 12, 7);
        _skip.Background = Brushes.Transparent;
        _skip.BorderBrush = Brushes.Transparent;
        _skip.SetResourceReference(Control.ForegroundProperty, "SettingsMuted");
        _skip.Click += (_, __) => Finish(completed: false);
        _back.Content = Loc.T("TourBack");
        _back.Style = (Style)_host.FindResource("SettingsAction");
        _back.Padding = new Thickness(14, 7, 14, 7);
        _back.Margin = new Thickness(0, 0, 8, 0);
        _back.Click += (_, __) => Show(_index - 1);
        _next.Style = (Style)_host.FindResource("SettingsPrimaryAction");
        _next.Padding = new Thickness(16, 7, 16, 7);
        _next.Click += (_, __) => Advance();

        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_skip, Dock.Left);
        buttons.Children.Add(_skip);
        DockPanel.SetDock(_next, Dock.Right);
        buttons.Children.Add(_next);
        DockPanel.SetDock(_back, Dock.Right);
        buttons.Children.Add(_back);

        var content = new StackPanel();
        content.Children.Add(_counter);
        content.Children.Add(_title);
        content.Children.Add(_body);
        content.Children.Add(_hint);
        content.Children.Add(buttons);

        _card.Width = CardWidth;
        _card.Padding = new Thickness(20, 16, 16, 14);
        _card.CornerRadius = new CornerRadius(16);
        _card.BorderThickness = new Thickness(1);
        _card.HorizontalAlignment = HorizontalAlignment.Left;
        _card.VerticalAlignment = VerticalAlignment.Top;
        _card.SetResourceReference(Border.BackgroundProperty, "SettingsGlassSurface");
        _card.SetResourceReference(Border.BorderBrushProperty, "SettingsGlassBorder");
        _card.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 40, ShadowDepth = 10, Opacity = 0.45, Color = Colors.Black,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
        };
        _card.Child = content;
        _layer.Children.Add(_card);
    }

    public void Start()
    {
        if (_index >= 0 || _done) return;
        _host.Children.Add(_layer);
        _host.SizeChanged += OnHostSizeChanged;
        if (Window.GetWindow(_host) is { } window) window.PreviewKeyDown += OnKeyDown;
        _follow.Start();
        Show(0);
    }

    void OnHostSizeChanged(object sender, SizeChangedEventArgs e) => Place(animate: false);

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsOpen) return;
        switch (e.Key)
        {
            case Key.Escape:
                Finish(completed: false);
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Right:
                Advance();
                e.Handled = true;
                break;
            case Key.Left when _index > 0:
                Show(_index - 1);
                e.Handled = true;
                break;
        }
    }

    void Advance()
    {
        if (_index >= _steps.Count - 1) Finish(completed: true);
        else Show(_index + 1);
    }

    void Show(int index)
    {
        if (_done || index < 0 || index >= _steps.Count) return;
        Unhook();
        _index = index;
        var step = _steps[index];
        try
        {
            step.Enter?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write("tour step: " + ex.Message);
        }

        _counter.Text = Loc.F("TourCounter", index + 1, _steps.Count);
        _title.Text = step.Title;
        _body.Text = step.Body;
        _back.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
        _next.Content = Loc.T(index == _steps.Count - 1 ? "TourDone" : "TourNext");
        _placed = false;

        // Panels opened by Enter need a layout pass before the target can be measured.
        _host.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_index != index || _done) return;
            _target = step.Target?.Invoke();
            _hint.Visibility = step.AdvanceOnClick && Visible(_target) ? Visibility.Visible : Visibility.Collapsed;
            if (step.AdvanceOnClick && _target is not null) Hook(_target);
            Place(animate: true);
            if (!_still)
            {
                _card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            }
        }), DispatcherPriority.Loaded);
    }

    void Hook(FrameworkElement target)
    {
        if (target is ButtonBase button) button.Click += OnTargetClicked;
        else target.PreviewMouseLeftButtonUp += OnTargetClicked;
    }

    void Unhook()
    {
        if (_target is ButtonBase button) button.Click -= OnTargetClicked;
        else if (_target is not null) _target.PreviewMouseLeftButtonUp -= OnTargetClicked;
        _target = null;
    }

    void OnTargetClicked(object sender, RoutedEventArgs e)
    {
        var index = _index;
        // Let the control do its own work first, then move on.
        _host.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_index == index) Advance();
        }), DispatcherPriority.Background);
    }

    static bool Visible(FrameworkElement? element) =>
        element is { IsVisible: true, ActualWidth: > 1, ActualHeight: > 1 };

    void Place(bool animate)
    {
        if (!IsOpen) return;
        var w = _host.ActualWidth;
        var h = _host.ActualHeight;
        if (w < 1 || h < 1) return;
        _screen.Rect = new Rect(0, 0, w, h);

        Rect hole;
        if (Visible(_target))
        {
            try
            {
                var box = _target!.TransformToAncestor(_host)
                    .TransformBounds(new Rect(0, 0, _target.ActualWidth, _target.ActualHeight));
                box.Inflate(HolePadding, HolePadding);
                box.Intersect(new Rect(4, 4, w - 8, h - 8));
                hole = box.IsEmpty ? Rect.Empty : box;
            }
            catch (InvalidOperationException)
            {
                hole = Rect.Empty;
            }
        }
        else
        {
            hole = Rect.Empty;
        }

        if (_placed && hole == _lastHole && animate) return;
        var first = !_placed && _lastHole.IsEmpty;
        _placed = true;
        _lastHole = hole;

        var shown = hole.IsEmpty ? new Rect(w / 2, h / 2, 0, 0) : hole;
        if (animate && !_still && !first)
        {
            _hole.BeginAnimation(RectangleGeometry.RectProperty,
                new RectAnimation(shown, MoveTime) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        else
        {
            _hole.BeginAnimation(RectangleGeometry.RectProperty, null);
            _hole.Rect = shown;
        }
        _ring.Visibility = hole.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        _ring.Margin = new Thickness(shown.X, shown.Y, 0, 0);
        _ring.Width = shown.Width;
        _ring.Height = shown.Height;

        _card.Measure(new Size(CardWidth, double.PositiveInfinity));
        var cardH = _card.DesiredSize.Height;
        double x, y;
        if (hole.IsEmpty)
        {
            x = (w - CardWidth) / 2;
            y = (h - cardH) / 2;
        }
        else if (hole.Bottom + Gap + cardH <= h - 12)
        {
            x = hole.Left + hole.Width / 2 - CardWidth / 2;
            y = hole.Bottom + Gap;
        }
        else if (hole.Top - Gap - cardH >= 12)
        {
            x = hole.Left + hole.Width / 2 - CardWidth / 2;
            y = hole.Top - Gap - cardH;
        }
        else if (hole.Left - Gap - CardWidth >= 12)
        {
            x = hole.Left - Gap - CardWidth;
            y = hole.Top + hole.Height / 2 - cardH / 2;
        }
        else
        {
            x = hole.Right + Gap;
            y = hole.Top + hole.Height / 2 - cardH / 2;
        }
        x = Math.Clamp(x, 12, Math.Max(12, w - CardWidth - 12));
        y = Math.Clamp(y, 12, Math.Max(12, h - cardH - 12));
        _card.Margin = new Thickness(Math.Round(x), Math.Round(y), 0, 0);
    }

    internal void DebugShow(int index) => Show(Math.Clamp(index, 0, _steps.Count - 1));

    public void Finish(bool completed)
    {
        if (_done) return;
        _done = true;
        Unhook();
        _follow.Stop();
        _host.SizeChanged -= OnHostSizeChanged;
        if (Window.GetWindow(_host) is { } window) window.PreviewKeyDown -= OnKeyDown;
        _host.Children.Remove(_layer);
        _finished(completed);
    }
}
