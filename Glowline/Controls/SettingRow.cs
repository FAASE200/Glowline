using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Glowline.Controls;

/// <summary>
/// One setting in the settings window: an icon, a title, an optional description, the control on the
/// right (Content) and optional extra controls under the text (Below). Clicking anywhere on a row whose
/// control is a switch flips it, so the whole row is the target, not only the small switch.
/// The look comes from the implicit style in MainWindow.xaml.
/// </summary>
public class SettingRow : ContentControl
{
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.Register(nameof(Icon), typeof(string), typeof(SettingRow), new PropertyMetadata(""));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(object), typeof(SettingRow), new PropertyMetadata(null, OnTitleChanged));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(object), typeof(SettingRow), new PropertyMetadata(null, OnDescriptionChanged));

    static readonly DependencyPropertyKey HasDescriptionKey =
        DependencyProperty.RegisterReadOnly(nameof(HasDescription), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    /// <summary>False when the description is missing or empty (a TextBlock the code leaves blank), so the row stays compact.</summary>
    public static readonly DependencyProperty HasDescriptionProperty = HasDescriptionKey.DependencyProperty;

    public static readonly DependencyProperty BelowProperty =
        DependencyProperty.Register(nameof(Below), typeof(object), typeof(SettingRow), new PropertyMetadata(null, OnBelowChanged));

    static readonly DependencyPropertyKey HasBelowKey =
        DependencyProperty.RegisterReadOnly(nameof(HasBelow), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    /// <summary>False when there is nothing to show under the text (no Below, or a panel whose parts are all hidden).</summary>
    public static readonly DependencyProperty HasBelowProperty = HasBelowKey.DependencyProperty;

    public static readonly DependencyProperty IsHighlightedProperty =
        DependencyProperty.Register(nameof(IsHighlighted), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    /// <summary>True for the first visible row of its card: it draws no line above itself.</summary>
    public static readonly DependencyProperty IsFirstRowProperty =
        DependencyProperty.Register(nameof(IsFirstRow), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

    /// <summary>The corners of the hover and highlight fills, rounded like the card at its first and last row.</summary>
    public static readonly DependencyProperty FillCornerProperty =
        DependencyProperty.Register(nameof(FillCorner), typeof(CornerRadius), typeof(SettingRow), new PropertyMetadata(default(CornerRadius)));

    /// <summary>False for rows that show a status rather than a setting: the settings search skips them.</summary>
    public static readonly DependencyProperty IsSearchableProperty =
        DependencyProperty.Register(nameof(IsSearchable), typeof(bool), typeof(SettingRow), new PropertyMetadata(true));

    public bool IsSearchable
    {
        get => (bool)GetValue(IsSearchableProperty);
        set => SetValue(IsSearchableProperty, value);
    }

    static SettingRow()
    {
        FocusableProperty.OverrideMetadata(typeof(SettingRow), new FrameworkPropertyMetadata(false));
    }

    public SettingRow()
    {
        Loaded += (_, __) =>
        {
            UpdateGroup(Parent as Panel);
            // XAML hands a panel to Below before its children are added, so the parts are only all there now.
            WatchBelow(Below, Below);
        };
    }

    void WatchBelow(object? oldBelow, object? newBelow)
    {
        foreach (var part in PartsOf(oldBelow)) VisibilityDescriptor.RemoveValueChanged(part, BelowPartChanged);
        foreach (var part in PartsOf(newBelow)) VisibilityDescriptor.AddValueChanged(part, BelowPartChanged);
        BelowPartChanged(null, EventArgs.Empty);
    }

    public bool IsFirstRow
    {
        get => (bool)GetValue(IsFirstRowProperty);
        set => SetValue(IsFirstRowProperty, value);
    }

    public CornerRadius FillCorner
    {
        get => (CornerRadius)GetValue(FillCornerProperty);
        set => SetValue(FillCornerProperty, value);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == VisibilityProperty) UpdateGroup(Parent as Panel);
    }

    /// <summary>Marks the first and last visible rows of a card (a row hidden by code changes which one that is).</summary>
    public static void UpdateGroup(Panel? panel)
    {
        if (panel is null) return;
        var visible = new System.Collections.Generic.List<UIElement>();
        foreach (UIElement child in panel.Children)
            if (child.Visibility != Visibility.Collapsed) visible.Add(child);
        var radius = panel.TryFindResource("UiRadiusSection") is CornerRadius r ? Math.Max(0, r.TopLeft - 1) : 0;
        foreach (UIElement child in panel.Children)
        {
            if (child is not SettingRow row) continue;
            var index = visible.IndexOf(row);
            var first = index == 0;
            var last = index >= 0 && index == visible.Count - 1;
            row.IsFirstRow = first;
            row.FillCorner = new CornerRadius(first ? radius : 0, first ? radius : 0, last ? radius : 0, last ? radius : 0);
        }
    }

    /// <summary>After an interface style change (the card radius changes with it).</summary>
    public static void UpdateAll(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject d) continue;
            if (d is Panel panel && panel.Children.Count > 0 && panel.Children[0] is SettingRow) UpdateGroup(panel);
            UpdateAll(d);
        }
    }

    /// <summary>A Segoe Fluent Icons glyph.</summary>
    public string Icon
    {
        get => (string)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>Text, or an element whose text changes (a TextBlock the code updates).</summary>
    public object? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public object? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public object? Below
    {
        get => GetValue(BelowProperty);
        set => SetValue(BelowProperty, value);
    }

    /// <summary>Briefly true when the settings search jumps to this row.</summary>
    public bool IsHighlighted
    {
        get => (bool)GetValue(IsHighlightedProperty);
        set => SetValue(IsHighlightedProperty, value);
    }

    /// <summary>The words the settings search looks at.</summary>
    public string SearchText => $"{TextOf(Title)} {TextOf(Description)}";

    public string TitleText => TextOf(Title);

    public bool HasDescription => (bool)GetValue(HasDescriptionProperty);

    public bool HasBelow => (bool)GetValue(HasBelowProperty);

    static readonly System.ComponentModel.DependencyPropertyDescriptor VisibilityDescriptor =
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(UIElement));

    static void OnBelowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((SettingRow)d).WatchBelow(e.OldValue, e.NewValue);
    }

    static System.Collections.Generic.IEnumerable<UIElement> PartsOf(object? below) => below switch
    {
        Panel panel => System.Linq.Enumerable.Prepend(System.Linq.Enumerable.OfType<UIElement>(panel.Children), panel),
        UIElement element => new[] { element },
        _ => System.Array.Empty<UIElement>(),
    };

    void BelowPartChanged(object? sender, EventArgs e) =>
        SetValue(HasBelowKey, Below switch
        {
            null => false,
            Panel panel => panel.Visibility != Visibility.Collapsed
                && System.Linq.Enumerable.Any(System.Linq.Enumerable.OfType<UIElement>(panel.Children), c => c.Visibility != Visibility.Collapsed),
            UIElement element => element.Visibility != Visibility.Collapsed,
            _ => true,
        });

    static readonly System.ComponentModel.DependencyPropertyDescriptor TextDescriptor =
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));

    static void OnDescriptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (SettingRow)d;
        if (e.OldValue is TextBlock oldText) TextDescriptor.RemoveValueChanged(oldText, row.DescriptionTextChanged);
        if (e.NewValue is TextBlock newText) TextDescriptor.AddValueChanged(newText, row.DescriptionTextChanged);
        row.DescriptionTextChanged(null, EventArgs.Empty);
    }

    void DescriptionTextChanged(object? sender, EventArgs e) =>
        SetValue(HasDescriptionKey, Description switch
        {
            string text => text.Length > 0,
            TextBlock block => block.Text.Length > 0 || block.Inlines.Count > 1,
            null => false,
            _ => true,
        });

    static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingRow row && e.NewValue is string text)
            System.Windows.Automation.AutomationProperties.SetName(row, text);
    }

    static string TextOf(object? value) => value switch
    {
        string s => s,
        TextBlock t => t.Text,
        _ => "",
    };

    bool _pressed;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _pressed = Content is ToggleButton { IsEnabled: true } && !IsInsideControl(e.OriginalSource as DependencyObject);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_pressed) return;
        _pressed = false;
        if (Content is not ToggleButton { IsEnabled: true } toggle || IsInsideControl(e.OriginalSource as DependencyObject)) return;
        if (!IsMouseOver) return;
        toggle.IsChecked = toggle.IsChecked != true;
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _pressed = false;
    }

    /// <summary>True when the click landed on a control of its own (the switch itself, a button, a slider).</summary>
    bool IsInsideControl(DependencyObject? source)
    {
        for (var node = source; node is not null && !ReferenceEquals(node, this); node = ParentOf(node))
            if (node is ButtonBase or RangeBase or Selector or TextBoxBase) return true;
        return false;
    }

    static DependencyObject? ParentOf(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
}
