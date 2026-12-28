using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace CertificateAutomation.UI.ViewModels;

/// <summary>یک فیلد اضافهٔ قالب در فرم حکم.</summary>
public partial class MissionFieldItem : ObservableObject
{
    public string Key { get; init; } = string.Empty;
    public string Label => Key.Replace('_', ' ');
    public string Source { get; init; } = string.Empty;
    [ObservableProperty] private string _value = string.Empty;
}

/// <summary>یک کارگاه در تنظیمات مأموریت.</summary>
public partial class MissionWorkshopItem : ObservableObject
{
    public long Id { get; set; }
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _headName = string.Empty;
    [ObservableProperty] private bool _isActive = true;
}

/// <summary>یک ردیف سوابق مأموریت.</summary>
public sealed class MissionHistoryItem
{
    public MissionRecord Model { get; init; } = null!;
    private static string Fa(string? s) => PersianDate.ToPersianDigits(s ?? string.Empty);
    public string Number => Fa(Model.LetterNumber);
    public string Issued => Fa(Model.IssueDate);
    public string Range => Model.FromDate == Model.ToDate ? Fa(Model.FromDate) : $"{Fa(Model.FromDate)}  تا  {Fa(Model.ToDate)}";
    public string Days => Fa(Model.Days.ToString()) + " روز";
    public string Route => Model.RoundTrip ? $"{Model.Origin} ⇄ {Model.Destination}" : $"{Model.Origin} ← {Model.Destination}";
    public string Plate => Fa(VehiclePlate.Parse(Model.Plate).ToString());
    public string Workshop => string.IsNullOrWhiteSpace(Model.HeadName) ? Model.WorkshopName ?? "" : $"{Model.WorkshopName} ({Model.HeadName})";
}

/// <summary>یک گزینهٔ «پلاک اخیر».</summary>
public sealed class PlateChip
{
    public VehiclePlate Plate { get; init; } = new();
    public string Text => PersianDate.ToPersianDigits($"{Plate.TwoDigits} {Plate.Letter} {Plate.ThreeDigits} - ایران {Plate.Region}");
}

public partial class MissionViewModel : PageViewModelBase
{
    private readonly IMissionService _missions;
    private readonly IEmployeeRepository _employees;
    private readonly IPrintService _printService;
    private readonly ISettingsService _settings;
    private readonly IUserSession _session;
    private readonly IAppLogger _logger;
    private CancellationTokenSource? _searchCts;
    private readonly List<long> _removedWorkshops = new();

    public MissionViewModel(IMissionService missions, IEmployeeRepository employees, IPrintService printService,
        ISettingsService settings, IUserSession session, IAppLogger logger)
    {
        _missions = missions;
        _employees = employees;
        _printService = printService;
        _settings = settings;
        _session = session;
        _logger = logger;
        _fromDate = PersianDate.Today();
        _toDate = PersianDate.Today();
    }

    public override string Title => "مأموریت";
    public override string Subtitle => "صدور حکم مأموریت با شمارهٔ رسمی، تاریخ و مسیر سریع، و سوابق مأموریت‌ها";

    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedTabChanged(int value)
    {
        if (value == 1) _ = LoadHistoryAsync();
        if (value == 2) _ = LoadSettingsAsync();
    }

    public override async Task OnNavigatedToAsync()
    {
        LoadPrinters();
        await LoadEmployeesAsync(EmployeeSearch);
        await LoadWorkshopsAsync();
        LoadTemplates();
        await LoadRecentsAsync();
        if (SelectedTab == 1) await LoadHistoryAsync();
        if (SelectedTab == 2) await LoadSettingsAsync();
    }

    private static string Fa(string s) => PersianDate.ToPersianDigits(s);

    private static void Info(string text, string title = "مأموریت")
        => MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Information,
            MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    private static void Warn(string text, string title = "مأموریت")
        => MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Warning,
            MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

    private static bool Ask(string text, string title = "مأموریت")
        => MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == MessageBoxResult.Yes;

    // ============================================================ شخص

    public ObservableCollection<Employee> Employees { get; } = new();
    [ObservableProperty] private string _employeeSearch = string.Empty;
    [ObservableProperty] private Employee? _selectedEmployee;

    partial void OnEmployeeSearchChanged(string value) => _ = DebouncedSearchAsync(value);

    partial void OnSelectedEmployeeChanged(Employee? value)
    {
        OnPropertyChanged(nameof(PersonSummary));
        OnPropertyChanged(nameof(HasPerson));
        _ = LoadExtraFieldsAsync();
    }

    public bool HasPerson => SelectedEmployee is not null;

    public string PersonSummary
    {
        get
        {
            var e = SelectedEmployee;
            if (e is null) return "هنوز کسی انتخاب نشده است.";
            var parts = new List<string> { e.FullName };
            if (!string.IsNullOrWhiteSpace(e.FatherName)) parts.Add("فرزند " + e.FatherName);
            if (!string.IsNullOrWhiteSpace(e.NationalId)) parts.Add("کد ملی " + Fa(e.NationalId));
            if (!string.IsNullOrWhiteSpace(e.Position)) parts.Add(e.Position!);
            return string.Join("  ·  ", parts);
        }
    }

    private async Task DebouncedSearchAsync(string term)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(200, cts.Token);
            await LoadEmployeesAsync(term);
        }
        catch (TaskCanceledException) { }
    }

    private async Task LoadEmployeesAsync(string term)
    {
        try
        {
            var keep = SelectedEmployee;
            var list = string.IsNullOrWhiteSpace(term) ? await _employees.GetAllAsync() : await _employees.SearchAsync(term, 200);
            Employees.Clear();
            foreach (var e in list.Take(500)) Employees.Add(e);
            if (keep is not null)
                SelectedEmployee = Employees.FirstOrDefault(e => e.Id == keep.Id) ?? keep;
            if (Employees.Count == 0 && string.IsNullOrWhiteSpace(term))
                StatusMessage = "فهرست کارکنان خالی است. ابتدا از بخش «کارکنان» فایل Excel را بارگذاری کنید.";
        }
        catch (Exception ex)
        {
            _logger.Error("جستجوی کارکنان (مأموریت) ناموفق بود.", ex);
        }
    }

    // ============================================================ تاریخ

    [ObservableProperty] private string _fromDate;
    [ObservableProperty] private string _toDate;

    partial void OnFromDateChanged(string value) => RaiseDays();
    partial void OnToDateChanged(string value) => RaiseDays();

    private void RaiseDays()
    {
        OnPropertyChanged(nameof(DaysCount));
        OnPropertyChanged(nameof(DaysText));
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(DatesValid));
    }

    public int DaysCount => MissionDays.Count(FromDate, ToDate);
    public bool DatesValid => DaysCount > 0;

    public string DaysText => DaysCount > 0
        ? $"{Fa(DaysCount.ToString())} روز ({PersianNumberWords.ToWords(DaysCount)} روز)"
        : "بازهٔ تاریخ درست نیست";

    public string RangeText
    {
        get
        {
            if (!PersianDate.TryParse(FromDate, out _) || !PersianDate.TryParse(ToDate, out _)) return "—";
            var f = $"{PersianDate.WeekDayName(FromDate)} {Fa(FromDate)}";
            if (FromDate == ToDate) return f;
            return $"از {f}  تا  {PersianDate.WeekDayName(ToDate)} {Fa(ToDate)}";
        }
    }

    /// <summary>شروع: 0 = امروز، 1 = فردا، 2 = پس‌فردا (مدت حفظ می‌شود).</summary>
    [RelayCommand]
    private void QuickStart(string offset)
    {
        var days = Math.Max(1, DaysCount);
        var start = PersianDate.AddDays(PersianDate.Today(), int.TryParse(offset, out var n) ? n : 0);
        FromDate = start;
        ToDate = PersianDate.AddDays(start, days - 1);
    }

    /// <summary>مدت (روز) از تاریخ شروع.</summary>
    [RelayCommand]
    private void QuickDuration(object? days)
    {
        if (!int.TryParse(days?.ToString(), out var n) || n < 1) return;
        if (!PersianDate.TryParse(FromDate, out _)) FromDate = PersianDate.Today();
        ToDate = PersianDate.AddDays(FromDate, n - 1);
    }

    public int[] DurationChoices { get; } = { 1, 2, 3, 4, 5, 7, 10, 15 };

    // ============================================================ مسیر

    [ObservableProperty] private string _origin = string.Empty;
    [ObservableProperty] private string _destination = string.Empty;
    [ObservableProperty] private bool _roundTrip = true;

    partial void OnOriginChanged(string value) => OnPropertyChanged(nameof(RouteText));
    partial void OnDestinationChanged(string value) => OnPropertyChanged(nameof(RouteText));
    partial void OnRoundTripChanged(bool value) => OnPropertyChanged(nameof(RouteText));

    public string RouteText => string.IsNullOrWhiteSpace(Origin) || string.IsNullOrWhiteSpace(Destination)
        ? "مبدأ و مقصد را انتخاب کنید"
        : RoundTrip ? $"{Origin.Trim()} به {Destination.Trim()} و بالعکس" : $"{Origin.Trim()} به {Destination.Trim()}";

    public ObservableCollection<string> RecentOrigins { get; } = new();
    public ObservableCollection<string> RecentDestinations { get; } = new();
    public ObservableCollection<string> RecentPurposes { get; } = new();
    public ObservableCollection<string> RecentCompanions { get; } = new();
    public ObservableCollection<PlateChip> RecentPlates { get; } = new();

    [RelayCommand] private void PickOrigin(string? s) { if (!string.IsNullOrWhiteSpace(s)) Origin = s; }
    [RelayCommand] private void PickDestination(string? s) { if (!string.IsNullOrWhiteSpace(s)) Destination = s; }
    [RelayCommand] private void PickPurpose(string? s) { if (!string.IsNullOrWhiteSpace(s)) Purpose = s; }
    [RelayCommand] private void PickCompanions(string? s) { if (!string.IsNullOrWhiteSpace(s)) Companions = s; }

    [RelayCommand]
    private void SwapRoute() => (Origin, Destination) = (Destination, Origin);

    private async Task LoadRecentsAsync()
    {
        var r = await _missions.GetRecentsAsync();
        void Fill(ObservableCollection<string> c, IEnumerable<string> items) { c.Clear(); foreach (var i in items) c.Add(i); }
        Fill(RecentOrigins, r.Origins);
        Fill(RecentDestinations, r.Destinations);
        Fill(RecentPurposes, r.Purposes);
        Fill(RecentCompanions, r.Companions);
        RecentPlates.Clear();
        foreach (var p in r.Plates) RecentPlates.Add(new PlateChip { Plate = p });
        OnPropertyChanged(nameof(HasRecentPlates));

        // پیش‌فرض‌های فرم خالی: مبدأ پرکاربرد، آخرین کارگاه و قالب
        if (string.IsNullOrWhiteSpace(Origin) && r.Origins.Count > 0) Origin = r.Origins[0];
        if (SelectedWorkshop is null || SelectedWorkshop.Id == 0)
        {
            var ws = Workshops.FirstOrDefault(w => w.Id == r.LastWorkshopId);
            if (ws is not null) SelectedWorkshop = ws;
        }
        if (!string.IsNullOrWhiteSpace(r.LastTemplate) && Templates.Contains(r.LastTemplate) && SelectedTemplate != r.LastTemplate)
            SelectedTemplate = r.LastTemplate;
    }

    // ============================================================ وسیله و پلاک

    [ObservableProperty] private bool _land = true;
    [ObservableProperty] private bool _air;
    [ObservableProperty] private bool _sea;

    partial void OnLandChanged(bool value) => OnPropertyChanged(nameof(PlateVisible));

    public bool PlateVisible => Land;

    [ObservableProperty] private string _plateTwo = string.Empty;
    [ObservableProperty] private string _plateLetter = string.Empty;
    [ObservableProperty] private string _plateThree = string.Empty;
    [ObservableProperty] private string _plateRegion = string.Empty;

    public string[] PlateLetters => VehiclePlate.Letters;
    public bool HasRecentPlates => RecentPlates.Count > 0;

    [RelayCommand]
    private void UsePlate(PlateChip? chip)
    {
        if (chip is null) return;
        PlateTwo = chip.Plate.TwoDigits;
        PlateLetter = chip.Plate.Letter;
        PlateThree = chip.Plate.ThreeDigits;
        PlateRegion = chip.Plate.Region;
    }

    [RelayCommand]
    private void ClearPlate() { PlateTwo = PlateLetter = PlateThree = PlateRegion = string.Empty; }

    // ============================================================ سایر

    [ObservableProperty] private string _purpose = string.Empty;
    [ObservableProperty] private string _companions = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;

    public ObservableCollection<MissionWorkshop> Workshops { get; } = new();
    [ObservableProperty] private MissionWorkshop? _selectedWorkshop;

    private static readonly MissionWorkshop NoWorkshop = new() { Id = 0, Name = "— بدون کارگاه / رئیس —" };

    private async Task LoadWorkshopsAsync()
    {
        try
        {
            var keep = SelectedWorkshop?.Id;
            var list = await _missions.GetWorkshopsAsync(includeInactive: false);
            Workshops.Clear();
            Workshops.Add(NoWorkshop);
            foreach (var w in list) Workshops.Add(w);
            SelectedWorkshop = Workshops.FirstOrDefault(w => w.Id == keep) ?? NoWorkshop;
        }
        catch (Exception ex)
        {
            _logger.Error("خواندن کارگاه‌های مأموریت ناموفق بود.", ex);
        }
    }

    public ObservableCollection<string> Templates { get; } = new();
    [ObservableProperty] private string? _selectedTemplate;

    partial void OnSelectedTemplateChanged(string? value) => _ = LoadExtraFieldsAsync();

    private void LoadTemplates()
    {
        var keep = SelectedTemplate;
        Templates.Clear();
        foreach (var t in _missions.GetTemplates()) Templates.Add(t);
        SelectedTemplate = keep is not null && Templates.Contains(keep) ? keep : Templates.FirstOrDefault();
        OnPropertyChanged(nameof(HasManyTemplates));
    }

    public bool HasManyTemplates => Templates.Count > 1;

    public ObservableCollection<MissionFieldItem> ExtraFields { get; } = new();
    public bool HasExtraFields => ExtraFields.Count > 0;

    private async Task LoadExtraFieldsAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedTemplate)) { ExtraFields.Clear(); OnPropertyChanged(nameof(HasExtraFields)); return; }
        var old = ExtraFields.ToDictionary(f => f.Key, f => f.Value);
        var res = await _missions.GetExtraFieldsAsync(SelectedTemplate, SelectedEmployee?.Id);
        ExtraFields.Clear();
        if (res.IsSuccess)
            foreach (var f in res.Value!)
                ExtraFields.Add(new MissionFieldItem
                {
                    Key = f.Key,
                    Source = f.Source,
                    Value = !string.IsNullOrWhiteSpace(f.Value) ? f.Value : old.TryGetValue(f.Key, out var v) ? v : string.Empty
                });
        OnPropertyChanged(nameof(HasExtraFields));
    }

    // ============================================================ چاپ و صدور

    public ObservableCollection<string> Printers { get; } = new();
    [ObservableProperty] private string? _selectedPrinter;
    [ObservableProperty] private int _copies = 1;
    [ObservableProperty] private string? _lastIssued;
    [ObservableProperty] private string? _lastIssuedPath;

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

    private MissionRequest BuildRequest() => new()
    {
        EmployeeId = SelectedEmployee?.Id ?? 0,
        TemplateName = SelectedTemplate ?? string.Empty,
        FromDate = FromDate,
        ToDate = ToDate,
        Origin = Origin ?? string.Empty,
        Destination = Destination ?? string.Empty,
        RoundTrip = RoundTrip,
        Purpose = Purpose ?? string.Empty,
        Companions = Companions ?? string.Empty,
        Land = Land,
        Air = Air,
        Sea = Sea,
        Plate = new VehiclePlate { TwoDigits = PlateTwo ?? "", Letter = PlateLetter ?? "", ThreeDigits = PlateThree ?? "", Region = PlateRegion ?? "" },
        WorkshopId = SelectedWorkshop is { Id: > 0 } w ? w.Id : null,
        Notes = Notes ?? string.Empty,
        ExtraValues = ExtraFields.ToDictionary(f => f.Key, f => f.Value ?? string.Empty),
        CreatedBy = _session.UserName
    };

    private string? Validate()
    {
        if (SelectedEmployee is null) return "اول شخص را از فهرست انتخاب کنید.";
        if (!DatesValid) return "بازهٔ تاریخ مأموریت درست نیست.";
        if (string.IsNullOrWhiteSpace(Origin)) return "مبدأ را وارد کنید.";
        if (string.IsNullOrWhiteSpace(Destination)) return "مقصد را وارد کنید.";
        if (!Land && !Air && !Sea) return "وسیلهٔ مسافرت را تیک بزنید.";
        if (string.IsNullOrWhiteSpace(SelectedTemplate)) return "قالب حکم پیدا نشد (تب «تنظیمات مأموریت»).";
        return null;
    }

    [RelayCommand]
    private async Task PreviewAsync()
    {
        var err = Validate();
        if (err is not null) { Warn(err); return; }
        IsBusy = true;
        try
        {
            var res = await _missions.PreviewAsync(BuildRequest());
            if (res.IsFailure) { Warn(res.Error!); return; }
            Process.Start(new ProcessStartInfo(res.Value!) { UseShellExecute = true });
            StatusMessage = "پیش‌نمایش باز شد (بدون شماره؛ چیزی ثبت نشد).";
        }
        catch (Exception ex)
        {
            Warn("باز کردن پیش‌نمایش ممکن نشد: " + ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task IssueAsync() => IssueCoreAsync(print: false);

    [RelayCommand]
    private Task IssueAndPrintAsync() => IssueCoreAsync(print: true);

    private async Task IssueCoreAsync(bool print)
    {
        var err = Validate();
        if (err is not null) { Warn(err); return; }
        if (Land && string.IsNullOrWhiteSpace(PlateTwo + PlateLetter + PlateThree + PlateRegion) &&
            !Ask("وسیلهٔ «زمینی» تیک خورده ولی پلاک وارد نشده است.\nحکم بدون پلاک صادر شود؟")) return;

        if (!Ask($"صدور حکم مأموریت با شمارهٔ رسمی:\n\n{SelectedEmployee!.FullName}\n{RouteText}\n{RangeText}\n{DaysText}\n\nادامه می‌دهید؟"))
            return;

        IsBusy = true;
        try
        {
            var res = await _missions.IssueAsync(BuildRequest());
            if (res.IsFailure) { Warn(res.Error!); return; }
            var r = res.Value!;
            LastIssued = $"حکم شمارهٔ {Fa(r.LetterNumber)} برای {SelectedEmployee.FullName} صادر شد.";
            LastIssuedPath = r.DocPath;
            StatusMessage = LastIssued;

            if (print)
            {
                var p = await _printService.PrintAsync(r.DocPath, SelectedPrinter, Math.Clamp(Copies, 1, 10));
                if (p.IsFailure) Warn("حکم صادر و ذخیره شد ولی چاپ نشد:\n" + p.Error + "\n\nاز «باز کردن فایل» یا سوابق دوباره چاپ کنید.");
                else StatusMessage = LastIssued + " و برای چاپ فرستاده شد.";
            }
            await LoadRecentsAsync();
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenLast()
    {
        if (string.IsNullOrWhiteSpace(LastIssuedPath) || !File.Exists(LastIssuedPath)) return;
        try { Process.Start(new ProcessStartInfo(LastIssuedPath) { UseShellExecute = true }); }
        catch (Exception ex) { Warn("باز کردن فایل ممکن نشد: " + ex.Message); }
    }

    /// <summary>فرم برای نفر بعدی: شخص و پلاک پاک می‌شوند؛ مسیر، تاریخ و سایر موارد می‌مانند (معمولاً چند نفر با هم می‌روند).</summary>
    [RelayCommand]
    private void NextPerson()
    {
        SelectedEmployee = null;
        EmployeeSearch = string.Empty;
        LastIssued = null;
        LastIssuedPath = null;
        StatusMessage = "شخص بعدی را انتخاب کنید؛ مسیر و تاریخ همان قبلی است.";
    }

    [RelayCommand]
    private void ClearForm()
    {
        SelectedEmployee = null;
        EmployeeSearch = string.Empty;
        FromDate = ToDate = PersianDate.Today();
        Destination = Purpose = Companions = Notes = string.Empty;
        RoundTrip = true;
        Land = true; Air = false; Sea = false;
        ClearPlate();
        foreach (var f in ExtraFields) f.Value = string.Empty;
        LastIssued = null;
        LastIssuedPath = null;
        StatusMessage = null;
    }

    // ============================================================ سوابق

    public ObservableCollection<MissionHistoryItem> History { get; } = new();
    [ObservableProperty] private string _historySearch = string.Empty;
    [ObservableProperty] private MissionHistoryItem? _selectedHistory;
    [ObservableProperty] private string _historyCount = string.Empty;
    private CancellationTokenSource? _historyCts;

    partial void OnHistorySearchChanged(string value) => _ = DebouncedHistoryAsync();

    private async Task DebouncedHistoryAsync()
    {
        _historyCts?.Cancel();
        var cts = _historyCts = new CancellationTokenSource();
        try { await Task.Delay(250, cts.Token); await LoadHistoryAsync(); }
        catch (TaskCanceledException) { }
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            var rows = await _missions.GetHistoryAsync(HistorySearch);
            History.Clear();
            foreach (var r in rows) History.Add(new MissionHistoryItem { Model = r });
            HistoryCount = Fa(History.Count.ToString()) + " حکم" + (string.IsNullOrWhiteSpace(HistorySearch) ? " (آخرین‌ها)" : "");
        }
        catch (Exception ex)
        {
            _logger.Error("خواندن سوابق مأموریت ناموفق بود.", ex);
        }
    }

    [RelayCommand]
    private void OpenHistoryDoc(MissionHistoryItem? item)
    {
        item ??= SelectedHistory;
        var path = item?.Model.DocPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { Warn("فایل این حکم پیدا نشد.\n" + path); return; }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Warn("باز کردن فایل ممکن نشد: " + ex.Message); }
    }

    [RelayCommand]
    private async Task ReprintHistoryAsync(MissionHistoryItem? item)
    {
        item ??= SelectedHistory;
        var path = item?.Model.DocPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { Warn("فایل این حکم پیدا نشد.\n" + path); return; }
        IsBusy = true;
        try
        {
            var p = await _printService.PrintAsync(path, SelectedPrinter, 1);
            if (p.IsFailure) Warn("چاپ نشد:\n" + p.Error);
            else StatusMessage = $"حکم {item!.Number} برای چاپ فرستاده شد.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenHistoryFolder(MissionHistoryItem? item)
    {
        item ??= SelectedHistory;
        var path = item?.Model.DocPath;
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Warn(ex.Message); }
    }

    /// <summary>کپی اطلاعات یک حکم قبلی در فرم صدور (برای مأموریت تکراری؛ تاریخ از امروز).</summary>
    [RelayCommand]
    private async Task CopyToFormAsync(MissionHistoryItem? item)
    {
        item ??= SelectedHistory;
        if (item is null) return;
        var m = item.Model;
        if (m.EmployeeId is long id)
        {
            var emp = await _employees.GetByIdAsync(id);
            if (emp is not null)
            {
                if (!Employees.Any(e => e.Id == emp.Id)) Employees.Insert(0, emp);
                SelectedEmployee = Employees.First(e => e.Id == emp.Id);
            }
        }
        Origin = m.Origin;
        Destination = m.Destination;
        RoundTrip = m.RoundTrip;
        Purpose = m.Purpose ?? string.Empty;
        Companions = m.Companions ?? string.Empty;
        Notes = m.Notes ?? string.Empty;
        Land = m.Vehicles.Contains("زمینی");
        Air = m.Vehicles.Contains("هوایی");
        Sea = m.Vehicles.Contains("دریایی");
        var plate = VehiclePlate.Parse(m.Plate);
        PlateTwo = plate.TwoDigits; PlateLetter = plate.Letter; PlateThree = plate.ThreeDigits; PlateRegion = plate.Region;
        var ws = Workshops.FirstOrDefault(w => w.Name == m.WorkshopName);
        SelectedWorkshop = ws ?? NoWorkshop;
        if (!string.IsNullOrWhiteSpace(m.TemplateName) && Templates.Contains(m.TemplateName)) SelectedTemplate = m.TemplateName;
        var days = Math.Max(1, m.Days);
        FromDate = PersianDate.Today();
        ToDate = PersianDate.AddDays(FromDate, days - 1);
        SelectedTab = 0;
        StatusMessage = "اطلاعات حکم قبلی در فرم آمد؛ تاریخ از امروز گذاشته شد. بررسی و صادر کنید.";
    }

    // ============================================================ تنظیمات

    public ObservableCollection<MissionWorkshopItem> WorkshopItems { get; } = new();
    [ObservableProperty] private MissionWorkshopItem? _selectedWorkshopItem;
    public IReadOnlyList<(string Key, string Description)> FieldHelp => _missions.FieldHelp;
    public IEnumerable<string> FieldHelpLines => _missions.FieldHelp.Select(h => $"{{{{{h.Key}}}}}   ←   {h.Description}");
    public string TemplatesFolderPath => _missions.TemplatesFolder;

    private async Task LoadSettingsAsync()
    {
        _removedWorkshops.Clear();
        WorkshopItems.Clear();
        foreach (var w in await _missions.GetWorkshopsAsync(includeInactive: true))
            WorkshopItems.Add(new MissionWorkshopItem { Id = w.Id, Name = w.Name, HeadName = w.HeadName, IsActive = w.IsActive });
        LoadTemplates();
        OnPropertyChanged(nameof(TemplatesFolderPath));
    }

    [RelayCommand]
    private void AddWorkshop()
    {
        var item = new MissionWorkshopItem { Name = "کارگاه جدید" };
        WorkshopItems.Add(item);
        SelectedWorkshopItem = item;
    }

    [RelayCommand]
    private void RemoveWorkshop(MissionWorkshopItem? item)
    {
        item ??= SelectedWorkshopItem;
        if (item is null) return;
        if (item.Id > 0) _removedWorkshops.Add(item.Id);
        WorkshopItems.Remove(item);
    }

    [RelayCommand]
    private void MoveWorkshop(string dir)
    {
        var item = SelectedWorkshopItem;
        if (item is null) return;
        var i = WorkshopItems.IndexOf(item);
        var j = dir == "up" ? i - 1 : i + 1;
        if (j < 0 || j >= WorkshopItems.Count) return;
        WorkshopItems.Move(i, j);
    }

    [RelayCommand]
    private async Task SaveWorkshopsAsync()
    {
        var list = WorkshopItems.Select(w => new MissionWorkshop { Id = w.Id, Name = w.Name, HeadName = w.HeadName, IsActive = w.IsActive }).ToList();
        var res = await _missions.SaveWorkshopsAsync(list, _removedWorkshops.ToList());
        if (res.IsFailure) { Warn(res.Error!); return; }
        StatusMessage = "فهرست کارگاه‌ها و رؤسا ذخیره شد.";
        await LoadSettingsAsync();
        await LoadWorkshopsAsync();
    }

    [RelayCommand]
    private void ImportTemplate()
    {
        var dlg = new OpenFileDialog { Filter = "فایل Word (*.docx)|*.docx", Title = "انتخاب قالب حکم مأموریت" };
        if (dlg.ShowDialog() != true) return;
        var res = _missions.ImportTemplate(dlg.FileName);
        if (res.IsFailure) { Warn(res.Error!); return; }
        LoadTemplates();
        SelectedTemplate = res.Value;
        StatusMessage = $"قالب «{res.Value}» اضافه شد.";
    }

    [RelayCommand]
    private void EditTemplate()
    {
        var name = SelectedTemplate;
        if (string.IsNullOrWhiteSpace(name)) return;
        var path = Path.Combine(_missions.TemplatesFolder, name);
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Warn("باز کردن قالب ممکن نشد: " + ex.Message); }
    }

    [RelayCommand]
    private void OpenTemplatesFolder()
    {
        try
        {
            Directory.CreateDirectory(_missions.TemplatesFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_missions.TemplatesFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Warn(ex.Message); }
    }

    [RelayCommand]
    private void RefreshTemplates()
    {
        LoadTemplates();
        _ = LoadExtraFieldsAsync();
        StatusMessage = "فهرست قالب‌ها تازه شد.";
    }
}
