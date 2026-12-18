using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace CertificateAutomation.UI.ViewModels;

/// <summary>یک ردیف ورود آمار روزانه (یک کارگاه).</summary>
public partial class KitchenRowItem : ObservableObject
{
    public long WorkshopId { get; init; }
    public string Name { get; init; } = string.Empty;

    [ObservableProperty] private string _breakfastText = string.Empty;
    [ObservableProperty] private string _lunchText = string.Empty;
    [ObservableProperty] private string _dinnerText = string.Empty;
    [ObservableProperty] private string? _hint;

    public int Breakfast => Parse(BreakfastText);
    public int Lunch => Parse(LunchText);
    public int Dinner => Parse(DinnerText);

    public bool IsValid => IsNumber(BreakfastText) && IsNumber(LunchText) && IsNumber(DinnerText);

    private static bool IsNumber(string? s)
        => string.IsNullOrWhiteSpace(s) || int.TryParse(PersianDate.ToEnglishDigits(s.Trim()), out var n) && n >= 0;

    private static int Parse(string? s)
        => int.TryParse(PersianDate.ToEnglishDigits((s ?? string.Empty).Trim()), out var n) && n >= 0 ? n : 0;

    public static string Show(int n) => PersianDate.ToPersianDigits(n.ToString());
}

/// <summary>یک روز در جدول سفارشات ماه (۱۲ تیک: ۳ وعده × ۴ قلم).</summary>
public partial class KitchenMonthDayItem : ObservableObject
{
    private int _mask;

    public string Day { get; init; } = string.Empty;
    public string DayLabel { get; init; } = string.Empty;
    public string WeekDay { get; init; } = string.Empty;
    public bool HasData { get; init; }
    public string Totals { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public int OriginalMask { get; init; }

    public int Mask
    {
        get => _mask;
        set
        {
            if (_mask == value) return;
            _mask = value;
            OnPropertyChanged(string.Empty); // همهٔ تیک‌ها
        }
    }

    public bool IsChanged => Mask != OriginalMask;

    private bool Get(KitchenMeal m, KitchenExtra e) => KitchenExtras.Has(_mask, m, e);
    private void Set(KitchenMeal m, KitchenExtra e, bool v) => Mask = KitchenExtras.Set(_mask, m, e, v);

    public bool BSoda { get => Get(KitchenMeal.Breakfast, KitchenExtra.Soda); set => Set(KitchenMeal.Breakfast, KitchenExtra.Soda, value); }
    public bool BDoogh { get => Get(KitchenMeal.Breakfast, KitchenExtra.Doogh); set => Set(KitchenMeal.Breakfast, KitchenExtra.Doogh, value); }
    public bool BYogurt { get => Get(KitchenMeal.Breakfast, KitchenExtra.Yogurt); set => Set(KitchenMeal.Breakfast, KitchenExtra.Yogurt, value); }
    public bool BPickle { get => Get(KitchenMeal.Breakfast, KitchenExtra.Pickle); set => Set(KitchenMeal.Breakfast, KitchenExtra.Pickle, value); }
    public bool LSoda { get => Get(KitchenMeal.Lunch, KitchenExtra.Soda); set => Set(KitchenMeal.Lunch, KitchenExtra.Soda, value); }
    public bool LDoogh { get => Get(KitchenMeal.Lunch, KitchenExtra.Doogh); set => Set(KitchenMeal.Lunch, KitchenExtra.Doogh, value); }
    public bool LYogurt { get => Get(KitchenMeal.Lunch, KitchenExtra.Yogurt); set => Set(KitchenMeal.Lunch, KitchenExtra.Yogurt, value); }
    public bool LPickle { get => Get(KitchenMeal.Lunch, KitchenExtra.Pickle); set => Set(KitchenMeal.Lunch, KitchenExtra.Pickle, value); }
    public bool DSoda { get => Get(KitchenMeal.Dinner, KitchenExtra.Soda); set => Set(KitchenMeal.Dinner, KitchenExtra.Soda, value); }
    public bool DDoogh { get => Get(KitchenMeal.Dinner, KitchenExtra.Doogh); set => Set(KitchenMeal.Dinner, KitchenExtra.Doogh, value); }
    public bool DYogurt { get => Get(KitchenMeal.Dinner, KitchenExtra.Yogurt); set => Set(KitchenMeal.Dinner, KitchenExtra.Yogurt, value); }
    public bool DPickle { get => Get(KitchenMeal.Dinner, KitchenExtra.Pickle); set => Set(KitchenMeal.Dinner, KitchenExtra.Pickle, value); }
}

/// <summary>یک کارگاه در تنظیمات آشپزخانه.</summary>
public partial class KitchenWorkshopItem : ObservableObject
{
    public long Id { get; set; }
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _sheetName = string.Empty;
    [ObservableProperty] private bool _isActive = true;
    [ObservableProperty] private string? _sheetStatus;
}

/// <summary>وضعیت یک برگهٔ اکسل برای نمایش.</summary>
public sealed class KitchenSheetStatusItem
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public bool IsWorkshop { get; init; }
}

/// <summary>
/// بخش «آشپزخانه»: آمار روزانهٔ غذای کارگاه‌ها و چاپ برگهٔ A5، سفارشات ماه، پر کردن اکسل ماهانهٔ مالی،
/// و تنظیمات (کارگاه‌ها و توضیحات ثابت).
/// </summary>
public partial class KitchenViewModel : PageViewModelBase
{
    private readonly IKitchenService _kitchen;
    private readonly IKitchenExcelExporter _excel;
    private readonly IPrintService _printService;
    private readonly ISettingsService _settings;
    private readonly IUserSession _session;
    private readonly IAppLogger _logger;

    private KitchenDaySheet? _loaded;
    private bool _suppressDirty;

    /// <summary>روزی که الان روی صفحه است (DayText فقط خانهٔ ورود تاریخ است).</summary>
    private string _currentDay = string.Empty;
    private bool _settingDayText;

    public KitchenViewModel(
        IKitchenService kitchen,
        IKitchenExcelExporter excel,
        IPrintService printService,
        ISettingsService settings,
        IUserSession session,
        IAppLogger logger)
    {
        _kitchen = kitchen;
        _excel = excel;
        _printService = printService;
        _settings = settings;
        _session = session;
        _logger = logger;

        var (y, m) = PersianDate.YearMonth(DateTime.Now);
        for (var i = y - 2; i <= y + 1; i++) Years.Add(i);
        _monthYear = y;
        _monthNumber = m;
        _dayText = PersianDate.ToPersian(DateTime.Now.AddDays(1));
    }

    public override string Title => "آشپزخانه";
    public override string Subtitle => "آمار روزانهٔ غذای کارگاه‌ها، برگهٔ چاپی آشپزخانه و اکسل ماهانهٔ مالی";

    [ObservableProperty] private int _selectedTab;

    public override async Task OnNavigatedToAsync()
    {
        LoadPrinters();
        LoadNotes();
        await LoadWorkshopsAsync();
        await LoadDayAsync();
        await LoadMonthAsync();
    }

    private static string Fa(string s) => PersianDate.ToPersianDigits(s);

    private static void Info(string text, string title = "آشپزخانه")
        => MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Information,
            MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    private static void Warn(string text, string title = "آشپزخانه")
        => MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Warning,
            MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    private static bool Ask(string text, string title = "آشپزخانه")
        => MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == MessageBoxResult.Yes;

    // ================================================================== تب ۱: آمار روزانه

    public ObservableCollection<KitchenRowItem> Rows { get; } = new();
    public ObservableCollection<string> Warnings { get; } = new();
    public ObservableCollection<string> Changes { get; } = new();
    public ObservableCollection<string> Printers { get; } = new();

    [ObservableProperty] private string _dayText;
    [ObservableProperty] private string _dayTitle = string.Empty;
    [ObservableProperty] private string _note = string.Empty;
    [ObservableProperty] private string _dayStatus = string.Empty;
    [ObservableProperty] private bool _dayStatusIsWarning;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _totalBreakfast = "۰";
    [ObservableProperty] private string _totalLunch = "۰";
    [ObservableProperty] private string _totalDinner = "۰";
    [ObservableProperty] private string? _selectedPrinter;
    [ObservableProperty] private int _copies = 2;
    [ObservableProperty] private string _fixedNotesPreview = string.Empty;

    public bool HasWarnings => Warnings.Count > 0;
    public bool HasChanges => Changes.Count > 0;

    partial void OnNoteChanged(string value) => MarkDirty();

    private void LoadPrinters()
    {
        try
        {
            var previous = SelectedPrinter;
            Printers.Clear();
            foreach (var p in _printService.GetPrinters()) Printers.Add(p);
            var configured = _settings.Get(SettingKeys.DefaultPrinter);
            SelectedPrinter = !string.IsNullOrWhiteSpace(previous) && Printers.Contains(previous) ? previous
                : !string.IsNullOrWhiteSpace(configured) && Printers.Contains(configured) ? configured
                : _printService.GetSystemDefaultPrinter() ?? Printers.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _logger.Warn("فهرست چاپگرها خوانده نشد: " + ex.Message);
        }
    }

    private void MarkDirty()
    {
        if (_suppressDirty) return;
        IsDirty = true;
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(KitchenRowItem.Hint)) return;
        MarkDirty();
        RecalcTotals();
    }

    private void RecalcTotals()
    {
        TotalBreakfast = Fa(Rows.Sum(r => r.Breakfast).ToString());
        TotalLunch = Fa(Rows.Sum(r => r.Lunch).ToString());
        TotalDinner = Fa(Rows.Sum(r => r.Dinner).ToString());
    }

    private void SetDayText(string value)
    {
        _settingDayText = true;
        try { DayText = value; }
        finally { _settingDayText = false; }
    }

    // تاریخ تایپ‌شده (با Enter یا خروج از خانه) همان لحظه باز می‌شود.
    partial void OnDayTextChanged(string value)
    {
        if (_settingDayText || string.IsNullOrEmpty(_currentDay)) return;
        _ = GoToDayAsync();
    }

    [RelayCommand]
    private async Task ChangeDayAsync(string? delta)
    {
        if (!await ConfirmLeaveAsync()) return;
        var current = string.IsNullOrEmpty(_currentDay) ? PersianDate.ToPersian(DateTime.Now) : _currentDay;
        SetDayText(delta switch
        {
            "tomorrow" => PersianDate.ToPersian(DateTime.Now.AddDays(1)),
            "today" => PersianDate.ToPersian(DateTime.Now),
            _ => PersianDate.AddDays(current, int.TryParse(delta, out var d) ? d : 0)
        });
        await LoadDayAsync();
    }

    [RelayCommand]
    private async Task GoToDayAsync()
    {
        if (!PersianDate.TryNormalize(DayText, out var day))
        {
            Warn("تاریخ را به شکل ۱۴۰۵/۰۸/۲۲ وارد کنید.");
            SetDayText(_currentDay);
            return;
        }
        if (day == _currentDay)
        {
            SetDayText(day);
            return;
        }
        if (!await ConfirmLeaveAsync())
        {
            SetDayText(_currentDay);
            return;
        }
        SetDayText(day);
        await LoadDayAsync();
    }

    private Task<bool> ConfirmLeaveAsync()
    {
        if (!IsDirty) return Task.FromResult(true);
        return Task.FromResult(Ask("تغییرات این روز ذخیره نشده است. بدون ذخیره ادامه می‌دهید؟"));
    }

    private async Task LoadDayAsync()
    {
        try
        {
            if (!PersianDate.TryNormalize(DayText, out var day))
                day = PersianDate.ToPersian(DateTime.Now.AddDays(1));

            var sheet = await _kitchen.GetDayAsync(day);
            _loaded = sheet;
            _suppressDirty = true;

            foreach (var r in Rows) r.PropertyChanged -= OnRowChanged;
            Rows.Clear();
            foreach (var r in sheet.Rows)
            {
                var item = new KitchenRowItem
                {
                    WorkshopId = r.WorkshopId,
                    Name = r.WorkshopName,
                    BreakfastText = sheet.IsSaved ? KitchenRowItem.Show(r.Breakfast) : string.Empty,
                    LunchText = sheet.IsSaved ? KitchenRowItem.Show(r.Lunch) : string.Empty,
                    DinnerText = sheet.IsSaved ? KitchenRowItem.Show(r.Dinner) : string.Empty
                };
                item.PropertyChanged += OnRowChanged;
                Rows.Add(item);
            }

            _currentDay = day;
            SetDayText(day);
            DayTitle = $"{sheet.WeekDay}  {Fa(day)}";
            Note = sheet.Note;
            RecalcTotals();
            UpdateDayStatus(sheet);
            await LoadChangesAsync(day);
            await UpdateWarningsAsync();
        }
        catch (Exception ex)
        {
            _logger.Error("بارگذاری آمار غذا ناموفق بود.", ex);
            Warn("بارگذاری آمار این روز ممکن نشد:\n" + ex.Message);
        }
        finally
        {
            _suppressDirty = false;
            IsDirty = false;
        }
    }

    private void UpdateDayStatus(KitchenDaySheet sheet)
    {
        DayStatusIsWarning = false;
        if (!sheet.IsSaved)
        {
            DayStatus = "هنوز ثبت نشده";
            return;
        }

        var printed = sheet.PrintCount > 0
            ? $"چاپ شده ({Fa(sheet.PrintCount.ToString())} بار، آخرین: {Fa(sheet.LastPrintedAt ?? "")})"
            : "ذخیره شده، چاپ نشده";

        if (sheet.EditedAfterPrint)
        {
            DayStatus = "بعد از چاپ تغییر کرده — برگهٔ آشپزخانه با سامانه فرق دارد؛ دوباره چاپ کنید (با عنوان «اصلاحیه»)";
            DayStatusIsWarning = true;
        }
        else
        {
            DayStatus = printed;
        }
    }

    private async Task LoadChangesAsync(string day)
    {
        Changes.Clear();
        foreach (var c in await _kitchen.GetChangesAsync(day))
        {
            var when = DateTime.TryParse(c.ChangedAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                ? PersianDate.ToPersian(t.ToLocalTime()) + " " + t.ToLocalTime().ToString("HH:mm")
                : c.ChangedAt;
            Changes.Add(Fa($"{c.WorkshopName}: {c.OldValues} ← {c.NewValues}  ({when}{(string.IsNullOrEmpty(c.ChangedBy) ? "" : " — " + c.ChangedBy)})"));
        }
        OnPropertyChanged(nameof(HasChanges));
    }

    /// <summary>هشدارها: کارگاه بدون آمار، و عدد خیلی متفاوت با همان روزِ هفتهٔ قبل (احتمال اشتباه تایپ).</summary>
    private async Task UpdateWarningsAsync()
    {
        Warnings.Clear();
        foreach (var r in Rows) r.Hint = null;

        var weekAgo = await _kitchen.GetSavedDayAsync(PersianDate.AddDays(_currentDay, -7));
        // «آمار وارد نشده» فقط وقتی کنار ردیف می‌آید که ورود آمار این روز شروع شده باشد.
        var started = Rows.Any(r => !string.IsNullOrWhiteSpace(r.BreakfastText) || !string.IsNullOrWhiteSpace(r.LunchText) ||
                                    !string.IsNullOrWhiteSpace(r.DinnerText));
        foreach (var r in Rows)
        {
            if (!r.IsValid)
            {
                r.Hint = "عدد نامعتبر";
                continue;
            }

            if (string.IsNullOrWhiteSpace(r.BreakfastText) && string.IsNullOrWhiteSpace(r.LunchText) && string.IsNullOrWhiteSpace(r.DinnerText))
            {
                if (started) r.Hint = "آمار وارد نشده";
                continue;
            }

            var prev = weekAgo?.Rows.FirstOrDefault(x => x.WorkshopId == r.WorkshopId);
            if (prev is null) continue;
            var notes = new List<string>();
            void Check(string meal, int now, int before)
            {
                var diff = Math.Abs(now - before);
                if (diff >= 10 && diff > before * 0.3)
                    notes.Add($"{meal} {Fa(now.ToString())} (هفتهٔ قبل {Fa(before.ToString())})");
            }
            Check("صبحانه", r.Breakfast, prev.Breakfast);
            Check("ناهار", r.Lunch, prev.Lunch);
            Check("شام", r.Dinner, prev.Dinner);
            if (notes.Count > 0)
                r.Hint = "بررسی شود: " + string.Join("، ", notes);
        }

        var empty = Rows.Where(r => r.Hint == "آمار وارد نشده").Select(r => r.Name).ToList();
        if (empty.Count > 0 && empty.Count < Rows.Count)
            Warnings.Add("این کارگاه‌ها هنوز آمار نداده‌اند: " + string.Join("، ", empty));
        var odd = Rows.Count(r => r.Hint?.StartsWith("بررسی") == true);
        if (odd > 0)
            Warnings.Add($"{Fa(odd.ToString())} عدد با همان روزِ هفتهٔ قبل خیلی فرق دارد؛ کنار ردیف‌ها مشخص شده است.");
        OnPropertyChanged(nameof(HasWarnings));
    }

    [RelayCommand]
    private async Task CheckAsync() => await UpdateWarningsAsync();

    /// <summary>پر کردن با آمار آخرین روزِ ثبت‌شدهٔ قبل از این روز (برای شروع سریع).</summary>
    [RelayCommand]
    private async Task CopyPreviousAsync()
    {
        KitchenDaySheet? prev = null;
        for (var i = 1; i <= 14 && prev is null; i++)
            prev = await _kitchen.GetSavedDayAsync(PersianDate.AddDays(_currentDay, -i));
        if (prev is null)
        {
            Info("در دو هفتهٔ قبل از این روز آماری ثبت نشده است.");
            return;
        }

        foreach (var r in Rows)
        {
            var p = prev.Rows.FirstOrDefault(x => x.WorkshopId == r.WorkshopId);
            if (p is null) continue;
            r.BreakfastText = KitchenRowItem.Show(p.Breakfast);
            r.LunchText = KitchenRowItem.Show(p.Lunch);
            r.DinnerText = KitchenRowItem.Show(p.Dinner);
        }
        StatusMessage = $"آمار روز {Fa(prev.Day)} ({prev.WeekDay}) کپی شد؛ عددهای تغییرکرده را اصلاح و ذخیره کنید.";
        await UpdateWarningsAsync();
    }

    private KitchenDaySheet BuildSheet() => new()
    {
        Day = _currentDay,
        Note = Note ?? string.Empty,
        ExtrasMask = _loaded?.ExtrasMask ?? 0,
        Rows = Rows.Select(r => new KitchenDayRow
        {
            WorkshopId = r.WorkshopId,
            WorkshopName = r.Name,
            Breakfast = r.Breakfast,
            Lunch = r.Lunch,
            Dinner = r.Dinner
        }).ToList()
    };

    private async Task<bool> SaveCoreAsync()
    {
        if (Rows.Any(r => !r.IsValid))
        {
            await UpdateWarningsAsync();
            Warn("بعضی خانه‌ها عدد درستی ندارند (کنار ردیف مشخص شده). فقط عدد صحیح و مثبت وارد کنید.");
            return false;
        }
        if (Rows.Count == 0)
        {
            Warn("هیچ کارگاهی تعریف نشده است. از تب «تنظیمات آشپزخانه» کارگاه‌ها را اضافه کنید.");
            return false;
        }

        if (_loaded is { PrintCount: > 0 } && IsDirty &&
            !Ask("آمار این روز قبلاً برای آشپزخانه چاپ شده است.\n\nتغییر ذخیره و در سابقه ثبت می‌شود و این روز «تغییر بعد از چاپ» علامت می‌خورد. ادامه می‌دهید؟"))
            return false;

        var result = await _kitchen.SaveDayAsync(BuildSheet(), _session.UserName);
        if (result.IsFailure)
        {
            Warn("ذخیره ممکن نشد:\n" + result.Error);
            return false;
        }

        await LoadDayAsync();
        return true;
    }

    [RelayCommand]
    private async Task SaveDayAsync()
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            if (await SaveCoreAsync())
                StatusMessage = $"آمار {DayTitle} ذخیره شد.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveAndPrintAsync()
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            if (IsDirty || _loaded is not { IsSaved: true })
                if (!await SaveCoreAsync()) return;

            if (string.IsNullOrWhiteSpace(SelectedPrinter))
            {
                Warn("چاپگری انتخاب نشده است.");
                return;
            }

            StatusMessage = "در حال ساخت برگهٔ چاپی...";
            var doc = await _kitchen.BuildPrintDocumentAsync(_currentDay);
            if (doc.IsFailure)
            {
                Warn(doc.Error!);
                return;
            }

            StatusMessage = $"در حال چاپ ({Fa(Copies.ToString())} نسخه)...";
            var print = await _printService.PrintAsync(doc.Value, SelectedPrinter, Math.Clamp(Copies, 1, 10));
            if (print.IsFailure)
            {
                Warn("چاپ انجام نشد:\n" + print.Error + "\n\nفایل برگه ساخته شده است:\n" + doc.Value);
                return;
            }

            await _kitchen.MarkPrintedAsync(_currentDay);
            await LoadDayAsync();
            StatusMessage = $"برگهٔ آمار {DayTitle} چاپ شد ({Fa(Copies.ToString())} نسخه).";
        }
        catch (Exception ex)
        {
            _logger.Error("چاپ آمار غذا ناموفق بود.", ex);
            Warn(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>ساخت و باز کردن فایل برگه (برای دیدن پیش از چاپ یا چاپ دستی).</summary>
    [RelayCommand]
    private async Task OpenSheetFileAsync()
    {
        if (IsDirty || _loaded is not { IsSaved: true })
            if (!await SaveCoreAsync()) return;

        var doc = await _kitchen.BuildPrintDocumentAsync(_currentDay);
        if (doc.IsFailure)
        {
            Warn(doc.Error!);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(doc.Value) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn("فایل ساخته شد ولی باز نشد:\n" + doc.Value + "\n\n" + ex.Message);
        }
    }

    // ================================================================== تب ۲: سفارشات ماه

    public ObservableCollection<int> Years { get; } = new();
    public IReadOnlyList<string> MonthNames { get; } = new[]
    {
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    };

    public ObservableCollection<KitchenMonthDayItem> MonthDays { get; } = new();

    [ObservableProperty] private int _monthYear;
    [ObservableProperty] private int _monthNumber;
    [ObservableProperty] private string _monthSummary = string.Empty;

    public int MonthIndex
    {
        get => MonthNumber - 1;
        set
        {
            if (value < 0 || value > 11 || value == MonthNumber - 1) return;
            MonthNumber = value + 1;
            OnPropertyChanged();
            _ = LoadMonthAsync();
        }
    }

    partial void OnMonthYearChanged(int value) => _ = LoadMonthAsync();

    [RelayCommand]
    private async Task LoadMonthAsync()
    {
        try
        {
            var days = await _kitchen.GetMonthAsync(MonthYear, MonthNumber);
            MonthDays.Clear();
            foreach (var d in days)
            {
                var item = new KitchenMonthDayItem
                {
                    Day = d.Day,
                    DayLabel = Fa(d.Day.Substring(5)),
                    WeekDay = d.WeekDay,
                    HasData = d.HasData,
                    Totals = d.HasData ? Fa($"{d.Breakfast} / {d.Lunch} / {d.Dinner}") : "ثبت نشده",
                    Status = !d.HasData ? "" : d.EditedAfterPrint ? "تغییر بعد از چاپ" : d.PrintCount > 0 ? "چاپ شده" : "چاپ نشده",
                    OriginalMask = d.ExtrasMask,
                    Mask = d.ExtrasMask
                };
                item.PropertyChanged += (_, _) => UpdateMonthSummary();
                MonthDays.Add(item);
            }
            UpdateMonthSummary();
        }
        catch (Exception ex)
        {
            _logger.Error("بارگذاری ماه ناموفق بود.", ex);
        }
    }

    private void UpdateMonthSummary()
    {
        var withData = MonthDays.Count(d => d.HasData);
        var withExtras = MonthDays.Count(d => d.HasData && d.Mask != 0);
        var changed = MonthDays.Count(d => d.IsChanged);
        MonthSummary = Fa($"{withData} روز از {MonthDays.Count} روز آمار دارد • سفارشات برای {withExtras} روز ثبت شده") +
                       (changed > 0 ? Fa($" • {changed} روز تغییر ذخیره‌نشده") : string.Empty);
    }

    /// <summary>روزهایی که هنوز سفارشی ندارند، از همان روزِ هفتهٔ قبل کپی می‌شوند.</summary>
    [RelayCommand]
    private void CopyExtrasFromLastWeek()
    {
        var byDay = MonthDays.ToDictionary(d => d.Day);
        var copied = 0;
        foreach (var d in MonthDays.Where(d => d.HasData && d.Mask == 0))
        {
            if (byDay.TryGetValue(PersianDate.AddDays(d.Day, -7), out var prev) && prev.Mask != 0)
            {
                d.Mask = prev.Mask;
                copied++;
            }
        }
        StatusMessage = copied > 0
            ? Fa($"سفارشات {copied} روز از همان روزِ هفتهٔ قبل کپی شد. بررسی و ذخیره کنید.")
            : "روزی برای کپی پیدا نشد (فقط روزهای بدون تیک، از هفتهٔ قبلِ همین ماه پر می‌شوند).";
    }

    [RelayCommand]
    private async Task SaveExtrasAsync()
    {
        var changed = MonthDays.Where(d => d.IsChanged && d.HasData).ToDictionary(d => d.Day, d => d.Mask);
        if (changed.Count == 0)
        {
            StatusMessage = "تغییری برای ذخیره نیست.";
            return;
        }
        var result = await _kitchen.SaveExtrasAsync(changed, _session.UserName);
        if (result.IsFailure) Warn(result.Error!);
        await LoadMonthAsync();
        StatusMessage = Fa($"سفارشات {changed.Count} روز ذخیره شد.");
    }

    // ================================================================== تب ۳: اکسل ماهانهٔ مالی

    public ObservableCollection<KitchenSheetStatusItem> ExcelSheets { get; } = new();
    public ObservableCollection<string> SheetNames { get; } = new();
    public ObservableCollection<string> ExcelWarnings { get; } = new();

    [ObservableProperty] private string? _excelPath;
    [ObservableProperty] private string _excelInfo = "فایل اکسل ماه (همان فایلی که به مالی می‌دهید) را انتخاب کنید.";
    [ObservableProperty] private bool _excelReady;
    [ObservableProperty] private string? _lastExcelOutput;

    public bool HasExcelWarnings => ExcelWarnings.Count > 0;

    [RelayCommand]
    private async Task BrowseExcelAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "انتخاب اکسل ماهانهٔ آمار غذا",
            Filter = "فایل Excel (*.xlsx)|*.xlsx",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        ExcelPath = dialog.FileName;
        await AnalyzeExcelAsync();
    }

    [RelayCommand]
    private async Task AnalyzeExcelAsync()
    {
        ExcelSheets.Clear();
        SheetNames.Clear();
        ExcelWarnings.Clear();
        ExcelReady = false;
        LastExcelOutput = null;
        if (string.IsNullOrWhiteSpace(ExcelPath)) return;

        var analysis = await Task.Run(() => _excel.Analyze(ExcelPath!));
        if (analysis.IsFailure)
        {
            ExcelInfo = analysis.Error!;
            OnPropertyChanged(nameof(HasExcelWarnings));
            return;
        }

        var a = analysis.Value;
        foreach (var s in a.Sheets)
        {
            ExcelSheets.Add(new KitchenSheetStatusItem
            {
                Name = s.SheetName,
                IsWorkshop = s.IsWorkshopSheet,
                Status = s.IsWorkshopSheet
                    ? Fa($"برگهٔ کارگاه • {s.DateRowCount} روز") + (s.HasExtrasColumns ? " • ستون سفارشات دارد" : "")
                    : s.Reason
            });
            if (s.IsWorkshopSheet) SheetNames.Add(s.SheetName);
        }

        var monthName = a.Month is >= 1 and <= 12 ? MonthNames[a.Month - 1] : "?";
        ExcelInfo = Fa($"ماه فایل: {monthName} {a.Year} • {a.Days.Count} روز • {SheetNames.Count} برگهٔ کارگاه");

        // اتصال کارگاه‌ها به برگه‌ها
        var keys = SheetNames.ToDictionary(n => PlaceholderKey.Normalize(n), n => n);
        foreach (var w in Workshops)
        {
            w.SheetStatus = keys.ContainsKey(PlaceholderKey.Normalize(w.SheetName)) ? "✓" : "برگه پیدا نشد";
        }

        var month = await _kitchen.GetMonthAsync(a.Year, a.Month);
        var fileDays = a.Days.ToHashSet();
        var missing = month.Where(d => fileDays.Contains(d.Day) && !d.HasData).Select(d => Fa(d.Day.Substring(5))).ToList();
        if (missing.Count > 0)
            ExcelWarnings.Add($"{Fa(missing.Count.ToString())} روز آمار ثبت‌شده ندارد و ردیفش دست نمی‌خورد: {string.Join("، ", missing)}");
        if (!month.Any(d => fileDays.Contains(d.Day) && d.ExtrasMask != 0))
            ExcelWarnings.Add("سفارشات این ماه ثبت نشده؛ ستون‌های نوشابه/دوغ/ماست/ترشی دست نمی‌خورد. (از تب «سفارشات ماه» ثبت کنید.)");
        foreach (var w in Workshops.Where(w => w.IsActive && w.SheetStatus != "✓"))
            ExcelWarnings.Add($"برگهٔ «{w.SheetName}» برای کارگاه «{w.Name}» در این فایل نیست؛ در جدول پایین، برگهٔ درست را انتخاب کنید.");
        foreach (var n in SheetNames.Where(n => !Workshops.Any(w => PlaceholderKey.Normalize(w.SheetName) == PlaceholderKey.Normalize(n))))
            ExcelWarnings.Add($"به برگهٔ «{n}» هیچ کارگاهی وصل نیست؛ این برگه دست نمی‌خورد.");

        OnPropertyChanged(nameof(HasExcelWarnings));
        ExcelReady = true;
    }

    [RelayCommand]
    private async Task SaveMappingAsync()
    {
        if (await SaveWorkshopsCoreAsync())
        {
            StatusMessage = "اتصال کارگاه‌ها به برگه‌های اکسل ذخیره شد.";
            await AnalyzeExcelAsync();
        }
    }

    [RelayCommand]
    private async Task FillExcelAsync()
    {
        if (!ExcelReady || string.IsNullOrWhiteSpace(ExcelPath)) return;

        var folder = Path.GetDirectoryName(ExcelPath)!;
        var dialog = new SaveFileDialog
        {
            Title = "ذخیرهٔ اکسل پرشده",
            Filter = "فایل Excel (*.xlsx)|*.xlsx",
            InitialDirectory = folder,
            FileName = Path.GetFileNameWithoutExtension(ExcelPath) + " - پرشده.xlsx"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            IsBusy = true;
            var result = await _excel.FillAsync(ExcelPath!, dialog.FileName);
            if (result.IsFailure)
            {
                Warn(result.Error!);
                return;
            }

            var r = result.Value;
            LastExcelOutput = r.OutputPath;
            var msg = Fa($"اکسل پرشده ساخته شد:\n{r.OutputPath}\n\n{r.SheetsFilled} برگهٔ کارگاه پر شد ({r.CellsWritten} خانه).") +
                      "\nستون‌های مبلغ و جمع و برگهٔ «مجموع» دست نخورده‌اند و با باز کردن فایل در Excel دوباره حساب می‌شوند." +
                      "\nفایل اصلی شما تغییری نکرده است.";
            if (r.Warnings.Count > 0) msg += "\n\nتوجه:\n• " + string.Join("\n• ", r.Warnings);
            Info(msg, "اکسل ماهانه");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenExcelOutput()
    {
        if (string.IsNullOrWhiteSpace(LastExcelOutput) || !File.Exists(LastExcelOutput)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{LastExcelOutput}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
        }
    }

    // ================================================================== تب ۴: تنظیمات آشپزخانه

    public ObservableCollection<KitchenWorkshopItem> Workshops { get; } = new();
    private readonly List<long> _removedWorkshops = new();

    [ObservableProperty] private KitchenWorkshopItem? _selectedWorkshop;
    [ObservableProperty] private string _note1 = string.Empty;
    [ObservableProperty] private string _note2 = string.Empty;
    [ObservableProperty] private string _note3 = string.Empty;
    [ObservableProperty] private string _note4 = string.Empty;

    private async Task LoadWorkshopsAsync()
    {
        Workshops.Clear();
        _removedWorkshops.Clear();
        foreach (var w in await _kitchen.GetWorkshopsAsync(includeInactive: true))
            Workshops.Add(new KitchenWorkshopItem { Id = w.Id, Name = w.Name, SheetName = w.SheetName, IsActive = w.IsActive });
    }

    private void LoadNotes()
    {
        var notes = _kitchen.GetNotes();
        Note1 = notes.Lines[0];
        Note2 = notes.Lines[1];
        Note3 = notes.Lines[2];
        Note4 = notes.Lines[3];
        FixedNotesPreview = string.Join("\n", notes.Lines
            .Select((t, i) => string.IsNullOrWhiteSpace(t) ? null : Fa($"توضیحات {i + 1}: ") + t)
            .Where(t => t is not null));
    }

    [RelayCommand]
    private void AddWorkshop()
    {
        var item = new KitchenWorkshopItem { Name = "کارگاه جدید", SheetName = "کارگاه جدید" };
        Workshops.Add(item);
        SelectedWorkshop = item;
    }

    [RelayCommand]
    private void RemoveWorkshop()
    {
        if (SelectedWorkshop is null) return;
        if (!Ask($"کارگاه «{SelectedWorkshop.Name}» از فهرست برداشته شود؟\n\nاگر آمار ثبت‌شده داشته باشد، سوابقش می‌ماند و فقط غیرفعال می‌شود."))
            return;
        if (SelectedWorkshop.Id > 0) _removedWorkshops.Add(SelectedWorkshop.Id);
        Workshops.Remove(SelectedWorkshop);
    }

    [RelayCommand]
    private void MoveWorkshop(string? direction)
    {
        if (SelectedWorkshop is null) return;
        var i = Workshops.IndexOf(SelectedWorkshop);
        var j = direction == "up" ? i - 1 : i + 1;
        if (j < 0 || j >= Workshops.Count) return;
        Workshops.Move(i, j);
    }

    private async Task<bool> SaveWorkshopsCoreAsync()
    {
        var list = Workshops.Select(w => new KitchenWorkshop
        {
            Id = w.Id,
            Name = w.Name,
            SheetName = w.SheetName,
            IsActive = w.IsActive
        }).ToList();

        var result = await _kitchen.SaveWorkshopsAsync(list, _removedWorkshops.ToList());
        if (result.IsFailure)
        {
            Warn("ذخیره ممکن نشد:\n" + result.Error);
            return false;
        }
        await LoadWorkshopsAsync();
        return true;
    }

    [RelayCommand]
    private async Task SaveKitchenSettingsAsync()
    {
        if (!await SaveWorkshopsCoreAsync()) return;

        var notes = new KitchenNotes { Lines = new[] { Note1, Note2, Note3, Note4 } };
        var saved = await _kitchen.SaveNotesAsync(notes);
        if (saved.IsFailure)
        {
            Warn("ذخیرهٔ توضیحات ممکن نشد:\n" + saved.Error);
            return;
        }

        LoadNotes();
        if (!IsDirty) await LoadDayAsync();
        StatusMessage = "تنظیمات آشپزخانه ذخیره شد.";
    }
}
