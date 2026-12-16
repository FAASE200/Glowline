using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Glowline.Controls;

/// <summary>
/// A number the way modelling programs show it: one compact bar with its name and its value. Drag it sideways, use the
/// arrow keys, or click it and type. Shift makes every way ten times finer and Ctrl ten times bigger.
/// </summary>
public sealed class NumberField : Border
{
    readonly Grid _body = new();
    readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
    readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false };
    readonly Func<double, string> _format;
    readonly double _min, _max, _shown;
    readonly bool _bar;
    TextBox? _box;
    double _value, _dragFrom, _dragValue;
    bool _down, _dragging;

    /// <summary>The user changed the number.</summary>
    public event Action<double>? Changed;

    /// <summary>What one press of an arrow adds.</summary>
    public double Step { get; init; }
    /// <summary>What one pixel of a drag adds; by default the whole range fits in the width of the bar.</summary>
    public double PerPixel { get; init; }

    /// <param name="bar">Shows how far the value is between its limits.</param>
    /// <param name="axis">The color of an axis, for the fields of a position.</param>
    public NumberField(string label, double min, double max, Func<double, string> format, bool bar = true, Color? axis = null)
    {
        (_min, _max, _format, _bar) = (min, max, format, bar);
        // The number on screen can be a hundred times smaller than the one inside: what is typed is read in the units on screen.
        var probe = Math.Abs(max) >= Math.Abs(min) ? max : min;
        _shown = probe != 0 && Read(format(probe)) is { } seen && seen != 0 ? seen / probe : 1;
        Step = Math.Abs(_shown) < 0.1 ? 5 : 1;
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.SizeWE;
        Height = 26;
        Margin = new Thickness(0, 4, 0, 0);
        CornerRadius = new CornerRadius(4);
        BorderThickness = new Thickness(1);
        SnapsToDevicePixels = true;
        SetResourceReference(BackgroundProperty, "FieldFill");
        BorderBrush = Brushes.Transparent;
        _fill.CornerRadius = new CornerRadius(3);
        _fill.SetResourceReference(BackgroundProperty, "FieldBar");
        _label.Text = label;
        _label.FontSize = _text.FontSize = 11.5;
        _label.Margin = new Thickness(axis is null ? 8 : 6, 0, 52, 1);
        _text.Margin = new Thickness(0, 0, axis is null ? 8 : 5, 1);
        _label.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        _text.SetResourceReference(TextBlock.ForegroundProperty, "SettingsInk");
        if (axis is { } color)
        {
            _label.Foreground = new SolidColorBrush(color);
            _label.FontWeight = FontWeights.Bold;
            _label.Margin = new Thickness(6, 0, 0, 1);
        }
        _body.Children.Add(_fill);
        _body.Children.Add(_label);
        _body.Children.Add(_text);
        Child = _body;
        _body.Background = Brushes.Transparent;
        SizeChanged += (_, __) => ShowBar();
        MouseEnter += (_, __) => Dress();
        MouseLeave += (_, __) => Dress();
        GotKeyboardFocus += (_, __) => Dress();
        LostKeyboardFocus += (_, __) => Dress();
        System.Windows.Automation.AutomationProperties.SetName(this, label);
    }

    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(double.IsFinite(value) ? value : 0, _min, _max);
            _text.Text = _format(_value);
            ShowBar();
        }
    }

    /// <summary>This field uses the key: the shortcuts of the window leave it alone.</summary>
    public bool Wants(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Enter or Key.F2 or Key.Escape or Key.OemMinus or Key.Subtract or Key.OemPeriod or Key.Decimal or Key.OemComma
        or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9;

    void Dress()
    {
        SetResourceReference(BackgroundProperty, IsMouseOver || _dragging ? "FieldFillHover" : "FieldFill");
        if (IsKeyboardFocused) SetResourceReference(BorderBrushProperty, "SettingsAccent");
        else BorderBrush = Brushes.Transparent;
    }

    void ShowBar()
    {
        if (!_bar || _max <= _min) return;
        // A range with zero inside grows from the zero, to both sides.
        var room = Math.Max(0, ActualWidth - 2);
        double Place(double v) => (v - _min) / (_max - _min) * room;
        var zero = _min < 0 && _max > 0 ? Place(0) : 0;
        var here = Place(_value);
        _fill.Margin = new Thickness(Math.Min(zero, here), 0, 0, 0);
        _fill.Width = Math.Max(Math.Abs(here - zero), _min < 0 ? 2 : 0);
    }

    static double Finer(double by) => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? by / 10 : Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? by * 10 : by;

    void Set(double value)
    {
        var before = _value;
        Value = value;
        if (_value != before) Changed?.Invoke(_value);
    }

    /// <summary>One step with an arrow key.</summary>
    public void Nudge(int direction) => Set(_value + direction * Finer(Step));

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_box is not null) return;
        Focus();
        (_down, _dragging, _dragFrom, _dragValue) = (true, false, e.GetPosition(this).X, _value);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_down) return;
        var x = e.GetPosition(this).X;
        if (!_dragging && Math.Abs(x - _dragFrom) < 3) return;
        _dragging = true;
        // Little by little, so pressing Shift in the middle of a drag never makes it jump.
        _dragValue += Finer((x - _dragFrom) * (PerPixel > 0 ? PerPixel : (_max - _min) / Math.Max(60, ActualWidth)));
        _dragValue = Math.Clamp(_dragValue, _min, _max);
        _dragFrom = x;
        Set(_dragValue);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_down) return;
        var typed = !_dragging;
        (_down, _dragging) = (false, false);
        ReleaseMouseCapture();
        Dress();
        e.Handled = true;
        if (typed) Edit("");
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => (_down, _dragging) = (false, false);

    // ------------------------------------------------------------------ keyboard

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_box is not null || !IsKeyboardFocused) return;
        switch (e.Key)
        {
            case Key.Right or Key.Up: Nudge(+1); break;
            case Key.Left or Key.Down: Nudge(-1); break;
            case Key.Enter or Key.F2: Edit(""); break;
            case Key.Escape: Keyboard.ClearFocus(); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (_box is not null || !IsKeyboardFocused || e.Text.Length != 1 || !"0123456789.,-".Contains(e.Text[0])) return;
        Edit(e.Text);
        e.Handled = true;
    }

    /// <summary>Turns the bar into a box to type in.</summary>
    void Edit(string start)
    {
        var box = _box = new TextBox
        {
            Text = start.Length > 0 ? start : Clean(_text.Text), FontSize = 12, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Padding = new Thickness(4, 0, 4, 1), MaxLength = 16,
        };
        box.SetResourceReference(Control.ForegroundProperty, "SettingsInk");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "SettingsInk");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty, "SettingsAccent");
        _text.Visibility = _fill.Visibility = Visibility.Hidden;
        _body.Children.Add(box);
        var over = false;
        void Finish(bool keep, bool back)
        {
            if (over) return;
            over = true;
            _body.Children.Remove(box);
            _box = null;
            _text.Visibility = _fill.Visibility = Visibility.Visible;
            if (keep && Read(box.Text) is { } typed) Set(typed / _shown);
            if (back) Focus();
            Dress();
        }
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape or Key.Tab)) return;
            Finish(e.Key != Key.Escape, back: e.Key != Key.Tab);
            // Tab goes on to the next number.
            if (e.Key == Key.Tab) MoveFocus(new TraversalRequest(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            e.Handled = true;
        };
        box.LostKeyboardFocus += (_, __) => Finish(keep: true, back: false);
        box.Loaded += (_, __) =>
        {
            box.Focus();
            if (start.Length > 0) box.CaretIndex = box.Text.Length;
            else box.SelectAll();
        };
    }

    static string Clean(string text) => new(text.Where(c => char.IsAsciiDigit(c) || c is '.' or ',' or '-').ToArray());

    /// <summary>The number in a text with units, with a point or a comma; null when there is none.</summary>
    public static double? Read(string text) =>
        double.TryParse(Clean(text).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
}
