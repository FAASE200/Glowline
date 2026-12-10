using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Glowline.Localization;
using Glowline.Services;

namespace Glowline.Controls;

/// <summary>
/// The choice of the five overlay looks: a row of segments with a line that says what the chosen one is. It unfolds
/// under the switch that turns the overlay on (see <see cref="Reveal"/>).
/// </summary>
public sealed class OverlayDesignPicker : StackPanel
{
    RadioButton[] _buttons = new RadioButton[OverlayDesigns.Count];
    readonly TextBlock _hint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0) };
    readonly string _group = "OverlayDesign" + Guid.NewGuid().ToString("N");
    bool _built, _silent;
    int _design = 1;
    Border? _bar;
    WrapPanel? _row;

    /// <summary>How many looks it offers (set before it is shown).</summary>
    public int Count
    {
        get => _buttons.Length;
        set => _buttons = new RadioButton[Math.Clamp(value, 1, OverlayDesigns.Count)];
    }

    /// <summary>Raised when the person picks a look.</summary>
    public event Action<int>? DesignChanged;

    public OverlayDesignPicker()
    {
        Visibility = Visibility.Collapsed;
        ClipToBounds = true;
        Loaded += (_, __) => Build();
    }

    public int Design
    {
        get => _design;
        set
        {
            _design = OverlayDesigns.Clamp(value, _buttons.Length);
            _silent = true;
            if (_built) _buttons[_design - 1].IsChecked = true;
            _silent = false;
            UpdateHint();
        }
    }

    void Build()
    {
        if (_built) return;
        _built = true;
        _row = new WrapPanel { Orientation = Orientation.Horizontal };
        _bar = new Border { HorizontalAlignment = HorizontalAlignment.Left, Child = _row };
        if (TryFindResource("SegmentBar") is Style bar) _bar.Style = bar;
        var segment = TryFindResource("SegmentRadio") as Style;
        for (var i = 0; i < _buttons.Length; i++)
        {
            var number = i + 1;
            var button = new RadioButton { GroupName = _group, Content = Loc.T(OverlayDesigns.NameKey(number)) };
            if (segment is not null) button.Style = segment;
            button.Checked += (_, __) =>
            {
                if (_silent) return;
                _design = number;
                UpdateHint();
                DesignChanged?.Invoke(number);
            };
            _buttons[i] = button;
            _row.Children.Add(button);
        }
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Children.Add(_bar);
        Children.Add(_hint);
        _silent = true;
        _buttons[_design - 1].IsChecked = true;
        _silent = false;
        UpdateHint();
    }

    void UpdateHint() => _hint.Text = Loc.T(OverlayDesigns.NameKey(_design) + "Hint");

    /// <summary>Unfolds or folds the picker with a short slide, without moving the rest of the page abruptly.</summary>
    public void Reveal(bool show, bool animate)
    {
        BeginAnimation(MaxHeightProperty, null);
        if (show == (Visibility == Visibility.Visible)) { if (show) ClearValue(MaxHeightProperty); return; }
        if (!animate || !IsLoaded)
        {
            Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ClearValue(MaxHeightProperty);
            Opacity = 1;
            return;
        }
        if (show)
        {
            Visibility = Visibility.Visible;
            Measure(new Size(Math.Max(100, ActualWidth > 0 ? ActualWidth : 600), double.PositiveInfinity));
            var height = Math.Max(DesiredSize.Height, 40);
            var grow = new DoubleAnimation(0, height, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            grow.Completed += (_, __) => { BeginAnimation(MaxHeightProperty, null); ClearValue(MaxHeightProperty); };
            BeginAnimation(MaxHeightProperty, grow);
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        }
        else
        {
            var shrink = new DoubleAnimation(ActualHeight, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            shrink.Completed += (_, __) =>
            {
                BeginAnimation(MaxHeightProperty, null);
                Visibility = Visibility.Collapsed;
                ClearValue(MaxHeightProperty);
                Opacity = 1;
            };
            BeginAnimation(MaxHeightProperty, shrink);
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200)));
        }
    }
}
