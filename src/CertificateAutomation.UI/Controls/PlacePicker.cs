using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CertificateAutomation.Domain.Common;

namespace CertificateAutomation.UI.Controls;

/// <summary>یک گزینهٔ مکان (شهر یا استان).</summary>
public sealed class PlaceOption
{
    public string Name { get; init; } = string.Empty;
    public string Province { get; init; } = string.Empty;
    public bool IsProvince { get; init; }
    internal string Key { get; init; } = string.Empty;
    internal string ProvinceKey { get; init; } = string.Empty;
    public string Display => IsProvince ? $"استان {Name}" : $"{Name}   ·   {Province}";
}

/// <summary>
/// جعبهٔ متن با فهرست پیشنهادی شهرها و استان‌های ایران. با نوشتن چند حرف فهرست فیلتر می‌شود؛
/// با ↑/↓ و Enter یا کلیک انتخاب می‌شود. نوشتن آزاد هم مجاز است (هر متنی، همان در حکم می‌آید).
/// </summary>
public sealed class PlacePicker : UserControl
{
    private static readonly List<PlaceOption> All = BuildAll();

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(PlacePicker),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(PlacePicker), new PropertyMetadata(string.Empty, (d, e) =>
            ((PlacePicker)d)._placeholder.Text = e.NewValue as string ?? string.Empty));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Placeholder { get => (string)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }

    private readonly TextBox _box = new();
    private readonly TextBlock _placeholder = new();
    private readonly Popup _popup = new();
    private readonly ListBox _list = new();
    private bool _syncing;

    public PlacePicker()
    {
        FlowDirection = FlowDirection.RightToLeft;
        _box.SetResourceReference(StyleProperty, "AppTextBox");
        _box.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            Text = _box.Text;
            _syncing = false;
            UpdatePlaceholder();
            if (_box.IsKeyboardFocusWithin) Filter(_box.Text);
        };
        _box.PreviewKeyDown += OnBoxKey;
        _box.GotKeyboardFocus += (_, _) => { if (string.IsNullOrWhiteSpace(_box.Text)) return; _box.SelectAll(); };
        _box.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is DependencyObject n && IsInside(n, _list)) return;
            _popup.IsOpen = false;
        };

        _placeholder.IsHitTestVisible = false;
        _placeholder.Margin = new Thickness(12, 0, 12, 0);
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.Opacity = 0.7;
        _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        _list.MaxHeight = 280;
        _list.MinWidth = 260;
        _list.FontSize = 13;
        _list.DisplayMemberPath = nameof(PlaceOption.Display);
        _list.BorderThickness = new Thickness(0);
        _list.SetResourceReference(BackgroundProperty, "CardBackground");
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is ListBoxItem item &&
                item.DataContext is PlaceOption p)
                Pick(p);
        };
        _list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is PlaceOption p) { Pick(p); e.Handled = true; }
            else if (e.Key == Key.Escape) { _popup.IsOpen = false; _box.Focus(); e.Handled = true; }
        };

        var frame = new Border
        {
            Child = _list,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
            Margin = new Thickness(0, 2, 0, 0)
        };
        frame.SetResourceReference(Border.BackgroundProperty, "CardBackground");
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrushStrong");

        _popup.Child = frame;
        _popup.PlacementTarget = _box;
        _popup.Placement = PlacementMode.Bottom;
        _popup.StaysOpen = false;
        _popup.AllowsTransparency = true;
        _popup.FlowDirection = FlowDirection.RightToLeft;

        var grid = new Grid();
        grid.Children.Add(_box);
        grid.Children.Add(_placeholder);
        grid.Children.Add(_popup);
        Content = grid;
        UpdatePlaceholder();
    }

    /// <summary>فوکوس روی جعبهٔ متن.</summary>
    public void FocusBox() => _box.Focus();

    private static bool IsInside(DependencyObject child, DependencyObject parent)
    {
        for (var d = child; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, parent)) return true;
        return false;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var p = (PlacePicker)d;
        if (p._syncing) return;
        p._syncing = true;
        p._box.Text = e.NewValue as string ?? string.Empty;
        p._box.CaretIndex = p._box.Text.Length;
        p._syncing = false;
        p.UpdatePlaceholder();
    }

    private void UpdatePlaceholder() =>
        _placeholder.Visibility = string.IsNullOrEmpty(_box.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void OnBoxKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                if (!_popup.IsOpen) Filter(_box.Text, showAllWhenEmpty: true);
                if (_list.Items.Count > 0)
                {
                    _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1);
                    _list.ScrollIntoView(_list.SelectedItem);
                }
                e.Handled = true;
                break;
            case Key.Up:
                if (_popup.IsOpen && _list.Items.Count > 0)
                {
                    _list.SelectedIndex = Math.Max(_list.SelectedIndex - 1, 0);
                    _list.ScrollIntoView(_list.SelectedItem);
                }
                e.Handled = true;
                break;
            case Key.Enter:
                if (_popup.IsOpen && _list.SelectedItem is PlaceOption p) { Pick(p); e.Handled = true; }
                else _popup.IsOpen = false;
                break;
            case Key.Escape:
                _popup.IsOpen = false;
                break;
        }
    }

    private void Pick(PlaceOption p)
    {
        _popup.IsOpen = false;
        _syncing = true;
        _box.Text = p.Name;
        _box.CaretIndex = p.Name.Length;
        Text = p.Name;
        _syncing = false;
        UpdatePlaceholder();
        _box.Focus();
        // رفتن به خانهٔ بعدی فرم
        _box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    private void Filter(string text, bool showAllWhenEmpty = false)
    {
        var q = Norm(text);
        IEnumerable<PlaceOption> results;
        if (q.Length == 0)
        {
            if (!showAllWhenEmpty) { _popup.IsOpen = false; return; }
            results = All.Where(p => p.IsProvince);
        }
        else
        {
            results = All
                .Select(p => (p, rank: Rank(p, q)))
                .Where(x => x.rank < 9)
                .OrderBy(x => x.rank).ThenBy(x => x.p.IsProvince).ThenBy(x => x.p.Name.Length)
                .Select(x => x.p)
                .Take(40);
        }

        var list = results.ToList();
        // اگر دقیقاً همان مکان نوشته شده و تنها گزینه است، فهرست لازم نیست
        if (list.Count == 0 || list.Count == 1 && list[0].Key == q && !showAllWhenEmpty)
        {
            _popup.IsOpen = false;
            return;
        }
        _list.ItemsSource = list;
        _list.SelectedIndex = q.Length > 0 ? 0 : -1;
        _popup.Width = Math.Max(_box.ActualWidth, 260);
        _popup.IsOpen = true;
    }

    private static int Rank(PlaceOption p, string q)
    {
        if (p.Key == q) return 0;
        if (p.Key.StartsWith(q, StringComparison.Ordinal)) return 1;
        if (p.Key.Replace("بندر", "").Trim().StartsWith(q, StringComparison.Ordinal)) return 2;
        if (p.Key.Contains(q, StringComparison.Ordinal)) return 3;
        if (!p.IsProvince && p.ProvinceKey.StartsWith(q, StringComparison.Ordinal)) return 5;
        return 9;
    }

    /// <summary>یکسان‌سازی برای جستجو: ی/ک عربی، فاصله و نیم‌فاصله، «آ»، «أ».</summary>
    internal static string Norm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var t = s.Trim()
            .Replace('ي', 'ی').Replace('ى', 'ی').Replace('ك', 'ک')
            .Replace('آ', 'ا').Replace('أ', 'ا').Replace('إ', 'ا').Replace('ة', 'ه').Replace('ۀ', 'ه')
            .Replace("\u200C", "").Replace(" ", "").Replace("-", "");
        return t;
    }

    private static List<PlaceOption> BuildAll()
    {
        var list = new List<PlaceOption>();
        foreach (var (city, prov) in IranPlaces.Cities)
            list.Add(new PlaceOption { Name = city, Province = prov, Key = Norm(city), ProvinceKey = Norm(prov) });
        foreach (var prov in IranPlaces.Provinces)
            list.Add(new PlaceOption { Name = prov, Province = prov, IsProvince = true, Key = Norm(prov), ProvinceKey = Norm(prov) });
        return list;
    }
}
