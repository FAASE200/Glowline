using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Glowline.Controls;
using Glowline.Localization;

namespace Glowline;

// The settings window is a set of pages picked from the sidebar, plus a search over every setting.
public partial class MainWindow
{
    static readonly TimeSpan PageTime = TimeSpan.FromMilliseconds(240);
    static readonly TimeSpan NavTime = TimeSpan.FromMilliseconds(260);
    const int MaxSearchResults = 12;

    StackPanel? _currentPage;
    DispatcherTimer? _highlightTimer;

    static bool StillMotion => App.Designs?.Active is { ReduceMotion: true };

    IEnumerable<StackPanel> Pages => PageHost.Children.OfType<StackPanel>();

    IEnumerable<RadioButton> NavItems => NavList.Children.OfType<RadioButton>();

    void InitNavigation()
    {
        NavPlayback.IsChecked = true;
        ShowPage(PagePlayback, animate: false);
        Loaded += (_, __) => Dispatcher.BeginInvoke(new Action(() => MoveNavSelection(animate: false)), DispatcherPriority.Loaded);
        NavList.SizeChanged += (_, __) => MoveNavSelection(animate: false);
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { CommandParameter: string name } || FindName(name) is not StackPanel page) return;
        if (!IsLoaded && _currentPage is null) return;
        ShowPage(page, animate: true);
        MoveNavSelection(animate: true);
    }

    void ShowPage(StackPanel page, bool animate)
    {
        if (ReferenceEquals(page, _currentPage)) return;
        foreach (var other in Pages)
            if (!ReferenceEquals(other, page)) other.Visibility = Visibility.Collapsed;
        page.Visibility = Visibility.Visible;
        _currentPage = page;
        PageScroll.ScrollToVerticalOffset(0);
        if (!animate || StillMotion)
        {
            page.BeginAnimation(OpacityProperty, null);
            page.Opacity = 1;
            if (page.RenderTransform is TranslateTransform { IsFrozen: false } still) still.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, PageTime) { EasingFunction = ease });
        if (page.RenderTransform is not TranslateTransform move || move.IsFrozen)
            page.RenderTransform = move = new TranslateTransform();
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, PageTime) { EasingFunction = ease });
    }

    /// <summary>The highlight behind the checked sidebar item glides to it.</summary>
    void MoveNavSelection(bool animate)
    {
        var item = NavItems.FirstOrDefault(n => n.IsChecked == true);
        if (item is null || !item.IsLoaded || SearchResultsList.Visibility == Visibility.Visible)
        {
            NavSelection.Opacity = 0;
            return;
        }
        double y;
        try
        {
            y = item.TransformToAncestor(NavList).Transform(new Point(0, 0)).Y;
        }
        catch (InvalidOperationException)
        {
            return;
        }
        NavSelection.Opacity = 1;
        NavIndicator.Margin = new Thickness(0, 0, 0, 0);
        if (!animate || StillMotion || NavSelectionMove.Y == y)
        {
            NavSelectionMove.BeginAnimation(TranslateTransform.YProperty, null);
            NavSelectionMove.Y = y;
            return;
        }
        NavSelectionMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, NavTime)
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.18 },
        });
        // The accent bar stretches while it travels, then settles.
        var stretch = new DoubleAnimationUsingKeyFrames { Duration = NavTime };
        stretch.KeyFrames.Add(new EasingDoubleKeyFrame(26, KeyTime.FromPercent(0.35)));
        stretch.KeyFrames.Add(new EasingDoubleKeyFrame(16, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseOut }));
        NavIndicator.BeginAnimation(HeightProperty, stretch);
    }

    void GoToPage(StackPanel page)
    {
        var nav = NavItems.FirstOrDefault(n => n.CommandParameter as string == page.Name);
        if (nav is not null && nav.IsChecked != true) nav.IsChecked = true;
        else ShowPage(page, animate: false);
    }

    StackPanel? PageOf(DependencyObject element)
    {
        for (var node = element; node is not null; node = LogicalTreeHelper.GetParent(node) ?? VisualTreeHelper.GetParent(node))
            if (node is StackPanel panel && ReferenceEquals(LogicalTreeHelper.GetParent(panel), PageHost)) return panel;
        return null;
    }

    /// <summary>Opens the page that holds an element and scrolls it into view.</summary>
    void Reveal(FrameworkElement element, bool highlight = false)
    {
        if (PageOf(element) is { } page) GoToPage(page);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            element.BringIntoView(new Rect(0, -60, element.ActualWidth, element.ActualHeight + 120));
            if (highlight && element is SettingRow row) Highlight(row);
        }), DispatcherPriority.Loaded);
    }

    void Highlight(SettingRow row)
    {
        row.IsHighlighted = false;
        row.IsHighlighted = true;
        _highlightTimer?.Stop();
        _highlightTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        _highlightTimer.Tick += (_, __) =>
        {
            _highlightTimer?.Stop();
            row.IsHighlighted = false;
        };
        _highlightTimer.Start();
    }

    // ------------------------------------------------------------------
    // Search

    static string Fold(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    IEnumerable<SettingRow> AllRows()
    {
        var found = new List<SettingRow>();
        void Walk(DependencyObject node)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is not DependencyObject d) continue;
                if (d is SettingRow row) found.Add(row);
                Walk(d);
            }
        }
        Walk(PageHost);
        return found;
    }

    void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = SettingsSearchBox.Text.Trim();
        SettingsSearchPlaceholder.Visibility = SettingsSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsSearchClear.Visibility = SettingsSearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (query.Length < 2)
        {
            SearchResultsList.Children.Clear();
            SearchResultsList.Visibility = Visibility.Collapsed;
            NavList.Visibility = Visibility.Visible;
            MoveNavSelection(animate: false);
            return;
        }

        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = AllRows()
            .Select(row => (Row: row, Title: row.TitleText, Text: Fold(row.SearchText)))
            .Where(m => m.Row.IsSearchable && m.Title.Length > 0 && words.All(w => m.Text.Contains(w)))
            .OrderBy(m => Fold(m.Title).Contains(words[0]) ? 0 : 1)
            .Take(MaxSearchResults)
            .ToList();

        SearchResultsList.Children.Clear();
        NavList.Visibility = Visibility.Collapsed;
        NavSelection.Opacity = 0;
        SearchResultsList.Visibility = Visibility.Visible;
        if (matches.Count == 0)
        {
            SearchResultsList.Children.Add(new TextBlock
            {
                Text = Loc.T("SettingsSearchEmpty"),
                Foreground = (Brush)FindResource("Muted"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 8, 8, 0),
            });
            return;
        }
        foreach (var match in matches)
        {
            var pageTitle = PageOf(match.Row) is { } page ? NavItems.FirstOrDefault(n => n.CommandParameter as string == page.Name)?.Content as string : null;
            var text = new StackPanel();
            text.Children.Add(new TextBlock
            {
                Text = match.Title,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrEmpty(pageTitle))
            {
                text.Children.Add(new TextBlock
                {
                    Text = pageTitle,
                    FontSize = 11.5,
                    Foreground = (Brush)FindResource("Muted"),
                    Margin = new Thickness(0, 1, 0, 0),
                });
            }
            var content = new DockPanel();
            var icon = new TextBlock
            {
                Text = match.Row.Icon,
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 14,
                Width = 18,
                Margin = new Thickness(0, 1, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "IconInk");
            DockPanel.SetDock(icon, Dock.Left);
            content.Children.Add(icon);
            content.Children.Add(text);
            var result = new Button
            {
                Style = (Style)FindResource("SearchResult"),
                Content = content,
                Tag = match.Row,
            };
            result.Click += (_, __) => Reveal(match.Row, highlight: true);
            SearchResultsList.Children.Add(result);
        }
    }

    void SettingsSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SettingsSearchBox.Text.Length > 0)
        {
            SettingsSearchBox.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && SearchResultsList.Children.OfType<Button>().FirstOrDefault() is { Tag: SettingRow row })
        {
            Reveal(row, highlight: true);
            e.Handled = true;
        }
    }

    void SettingsSearchClear_Click(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Clear();
        SettingsSearchBox.Focus();
    }

    // ------------------------------------------------------------------
    // Snapshot QA

    public IReadOnlyList<string> DebugPageNames() => Pages.Select(p => p.Name).ToList();

    public void DebugShowPage(string name)
    {
        if (FindName(name) is StackPanel page) GoToPage(page);
    }

    public void DebugSearch(string text) => SettingsSearchBox.Text = text;
}
