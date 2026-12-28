using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CertificateAutomation.Domain.Common;

namespace CertificateAutomation.UI.Controls;

/// <summary>
/// تقویم شمسی برای انتخاب بازهٔ تاریخ با دو کلیک: کلیک اول = شروع، کلیک دوم = پایان.
/// بازه رنگی دیده می‌شود و جمعه‌ها با رنگ متفاوت نشان داده می‌شوند.
/// </summary>
public sealed class JalaliRangeCalendar : UserControl
{
    private static readonly PersianCalendar Pc = new();
    private static readonly string[] MonthNames =
    {
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    };
    private static readonly string[] WeekDays = { "ش", "ی", "د", "س", "چ", "پ", "ج" };

    public static readonly DependencyProperty FromDateProperty = DependencyProperty.Register(
        nameof(FromDate), typeof(string), typeof(JalaliRangeCalendar),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDatesChanged));

    public static readonly DependencyProperty ToDateProperty = DependencyProperty.Register(
        nameof(ToDate), typeof(string), typeof(JalaliRangeCalendar),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDatesChanged));

    public string FromDate { get => (string)GetValue(FromDateProperty); set => SetValue(FromDateProperty, value); }
    public string ToDate { get => (string)GetValue(ToDateProperty); set => SetValue(ToDateProperty, value); }

    private readonly TextBlock _title = new();
    private readonly TextBlock _hint = new();
    private readonly Border[] _cells = new Border[42];
    private readonly TextBlock[] _texts = new TextBlock[42];
    private readonly DateTime?[] _cellDates = new DateTime?[42];

    private int _year;
    private int _month;
    private bool _awaitingEnd;
    private DateTime? _hover;
    private bool _internalSet;

    public JalaliRangeCalendar()
    {
        FlowDirection = FlowDirection.RightToLeft;
        var today = DateTime.Today;
        _year = Pc.GetYear(today);
        _month = Pc.GetMonth(today);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // سربرگ: ماه قبل / عنوان / ماه بعد / امروز
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        var prev = NavButton("▶", -1, "ماه قبل");
        var next = NavButton("◀", +1, "ماه بعد");
        DockPanel.SetDock(prev, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        header.Children.Add(prev);
        header.Children.Add(next);
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.FontSize = 15;
        _title.FontWeight = FontWeights.SemiBold;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        _title.Cursor = Cursors.Hand;
        _title.ToolTip = "برگشت به ماه جاری";
        _title.MouseLeftButtonUp += (_, _) => { var t = DateTime.Today; _year = Pc.GetYear(t); _month = Pc.GetMonth(t); Render(); };
        header.Children.Add(_title);
        root.Children.Add(header);

        // روزهای هفته
        var week = new UniformGrid7();
        for (var i = 0; i < 7; i++)
        {
            var tb = new TextBlock
            {
                Text = WeekDays[i],
                HorizontalAlignment = HorizontalAlignment.Center,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 4)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, i == 6 ? "DangerBrush" : "TextSecondary");
            week.Add(tb, i, 0);
        }
        Grid.SetRow(week, 1);
        root.Children.Add(week);

        // خانه‌های روز
        var days = new UniformGrid7(rows: 6);
        for (var i = 0; i < 42; i++)
        {
            var idx = i;
            var text = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            var cell = new Border
            {
                Height = 32,
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = text,
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1.5)
            };
            cell.MouseLeftButtonUp += (_, e) => { OnCellClick(idx); e.Handled = true; };
            cell.MouseEnter += (_, _) => { if (_awaitingEnd) { _hover = _cellDates[idx]; Paint(); } };
            _cells[i] = cell;
            _texts[i] = text;
            days.Add(cell, i % 7, i / 7);
        }
        days.MouseLeave += (_, _) => { if (_hover is not null) { _hover = null; Paint(); } };
        Grid.SetRow(days, 2);
        root.Children.Add(days);

        _hint.Margin = new Thickness(2, 6, 2, 0);
        _hint.FontSize = 11.5;
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        Grid.SetRow(_hint, 3);
        root.Children.Add(_hint);

        Content = root;
        Render();
    }

    private Button NavButton(string text, int delta, string tip)
    {
        var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(12, 2, 12, 4), FontSize = 11, MinWidth = 0 };
        b.SetResourceReference(StyleProperty, "GhostButton");
        b.Click += (_, _) =>
        {
            _month += delta;
            if (_month < 1) { _month = 12; _year--; }
            if (_month > 12) { _month = 1; _year++; }
            Render();
        };
        return b;
    }

    private static void OnDatesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var c = (JalaliRangeCalendar)d;
        if (c._internalSet) return;
        // تغییر از بیرون (مثلاً دکمه‌های «امروز»/«۲ روز»): انتخاب تمام شده حساب می‌شود و ماه شروع نمایش داده می‌شود.
        c._awaitingEnd = false;
        c._hover = null;
        if (e.Property == FromDateProperty && PersianDate.TryParse(c.FromDate, out var f))
        {
            c._year = Pc.GetYear(f);
            c._month = Pc.GetMonth(f);
        }
        c.Render();
    }

    private void OnCellClick(int idx)
    {
        if (_cellDates[idx] is not DateTime d) return;
        var s = PersianDate.ToPersian(d);
        _internalSet = true;
        try
        {
            if (!_awaitingEnd)
            {
                FromDate = s;
                ToDate = s;
                _awaitingEnd = true;
            }
            else
            {
                if (PersianDate.TryParse(FromDate, out var from) && d.Date < from.Date)
                {
                    ToDate = FromDate;
                    FromDate = s;
                }
                else
                {
                    ToDate = s;
                }
                _awaitingEnd = false;
                _hover = null;
            }
        }
        finally { _internalSet = false; }

        // اگر روز کلیک‌شده از ماه دیگری بود، به همان ماه برو
        if (Pc.GetMonth(d) != _month) { _year = Pc.GetYear(d); _month = Pc.GetMonth(d); }
        Render();
    }

    private void Render()
    {
        _title.Text = $"{MonthNames[_month - 1]} {PersianDate.ToPersianDigits(_year.ToString())}";
        var first = Pc.ToDateTime(_year, _month, 1, 0, 0, 0, 0);
        var offset = ((int)first.DayOfWeek + 1) % 7; // شنبه = ۰
        var start = first.AddDays(-offset);
        for (var i = 0; i < 42; i++)
        {
            var d = start.AddDays(i);
            _cellDates[i] = d;
            _texts[i].Text = PersianDate.ToPersianDigits(Pc.GetDayOfMonth(d).ToString());
        }
        Paint();
    }

    private void Paint()
    {
        DateTime? from = PersianDate.TryParse(FromDate, out var f) ? f.Date : null;
        DateTime? to = PersianDate.TryParse(ToDate, out var t) ? t.Date : null;
        if (_awaitingEnd && _hover is DateTime h && from is DateTime ff)
        {
            to = h.Date < ff ? ff : h.Date;
            if (h.Date < ff) from = h.Date;
        }
        var today = DateTime.Today;

        for (var i = 0; i < 42; i++)
        {
            var d = _cellDates[i]!.Value.Date;
            var inMonth = Pc.GetMonth(d) == _month;
            var isEdge = d == from || d == to;
            var inRange = from is not null && to is not null && d > from && d < to;
            var cell = _cells[i];
            var text = _texts[i];

            text.FontWeight = isEdge || d == today ? FontWeights.Bold : FontWeights.Normal;
            if (isEdge)
            {
                cell.SetResourceReference(Border.BackgroundProperty, "PrimaryBrush");
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextOnPrimary");
            }
            else if (inRange)
            {
                cell.SetResourceReference(Border.BackgroundProperty, "PrimarySoftBrush");
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            }
            else
            {
                cell.Background = Brushes.Transparent;
                text.SetResourceReference(TextBlock.ForegroundProperty,
                    d.DayOfWeek == DayOfWeek.Friday ? "DangerBrush" : inMonth ? "TextPrimary" : "TextMuted");
            }
            text.Opacity = inMonth || isEdge || inRange ? 1 : 0.45;

            if (d == today && !isEdge) cell.SetResourceReference(Border.BorderBrushProperty, "PrimaryBrush");
            else cell.BorderBrush = Brushes.Transparent;
        }

        _hint.Text = _awaitingEnd
            ? "حالا روز پایان را بزنید (اگر یک‌روزه است، همان روز را دوباره بزنید)."
            : "برای انتخاب بازه: اول روز شروع، بعد روز پایان را بزنید.";
    }

    /// <summary>شبکهٔ ساده‌ی ۷ ستونی.</summary>
    private sealed class UniformGrid7 : Grid
    {
        public UniformGrid7(int rows = 1)
        {
            for (var c = 0; c < 7; c++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var r = 0; r < rows; r++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        public void Add(UIElement e, int col, int row)
        {
            SetColumn(e, col);
            SetRow(e, row);
            Children.Add(e);
        }
    }
}
