using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Application.Dtos;
using CertificateAutomation.Domain.Entities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace CertificateAutomation.UI.ViewModels;

/// <summary>یک فیلد فرم پذیرش (ثابت یا اختصاصی فایل).</summary>
public partial class OnboardingField : ObservableObject
{
    public OnboardingField(string key, string label, string section, bool required)
    {
        Key = key;
        Label = label;
        Section = section;
        Required = required;
    }

    public string Key { get; }
    public string Label { get; }
    public string Section { get; }
    public bool Required { get; }

    [ObservableProperty]
    private string _value = string.Empty;
}

/// <summary>یک فایل از گروه که کاربر می‌تواند برای این پذیرش تیک بزند یا بردارد.</summary>
public partial class OnboardingSelectable : ObservableObject
{
    public OnboardingSelectable(OnboardingFile model) => Model = model;
    public OnboardingFile Model { get; }

    [ObservableProperty]
    private bool _isSelected = true;
}

/// <summary>یک ردیف کتابخانهٔ فایل‌ها، قابل ویرایش.</summary>
public partial class OnboardingLibraryItem : ObservableObject
{
    public OnboardingLibraryItem(OnboardingFile model)
    {
        Model = model;
        _title = model.Title;
        _paperIndex = model.Paper == OnboardingFile.PaperA5 ? 1 : 0;
        _kindIndex = model.Kind == OnboardingFile.KindStatic ? 1 : 0;
        _copies = model.Copies < 1 ? 1 : model.Copies;
    }

    public OnboardingFile Model { get; }
    public string OriginalFileName => Model.OriginalFileName;
    public string FieldsSummary =>
        string.IsNullOrWhiteSpace(Model.PlaceholdersText)
            ? "—"
            : string.Join("، ", Model.PlaceholdersText!.Split('|', StringSplitOptions.RemoveEmptyEntries));

    [ObservableProperty] private string _title;
    [ObservableProperty] private int _paperIndex;
    [ObservableProperty] private int _kindIndex;
    [ObservableProperty] private int _copies;
    [ObservableProperty] private bool _inGroup;
}

/// <summary>
/// بخش «پذیرش نیروی جدید»: انتخاب گروه، ورود مشخصات، ساخت فایل‌های پرشده و چاپ جداگانهٔ A4 و A5،
/// به‌علاوهٔ مدیریت کتابخانهٔ فایل‌ها و گروه‌ها و سابقهٔ پذیرش‌ها.
/// </summary>
public partial class OnboardingViewModel : PageViewModelBase
{
    private readonly IOnboardingRepository _repo;
    private readonly IOnboardingService _service;
    private readonly IPrintService _printService;
    private readonly ISettingsService _settings;
    private readonly IUserSession _session;
    private readonly IAppLogger _logger;

    private readonly Dictionary<string, string> _extraValues = new Dictionary<string, string>();
    private bool _loadingGroup;

    public OnboardingViewModel(
        IOnboardingRepository repo,
        IOnboardingService service,
        IPrintService printService,
        ISettingsService settings,
        IUserSession session,
        IAppLogger logger)
    {
        _repo = repo;
        _service = service;
        _printService = printService;
        _settings = settings;
        _session = session;
        _logger = logger;

        foreach (var def in OnboardingFieldCatalog.Fixed)
            FixedFields.Add(new OnboardingField(def.Key, def.Label, def.Section, def.Required));
    }

    public override string Title => "پذیرش نیروی جدید";
    public override string Subtitle => "ورود مشخصات، ساخت و چاپ پروندهٔ نیروی جدید؛ فایل‌های A4 و A5 جداگانه چاپ می‌شوند";

    // ------------------------------------------------------------------ وضعیت

    public ObservableCollection<OnboardingGroup> Groups { get; } = new ObservableCollection<OnboardingGroup>();
    public ObservableCollection<OnboardingField> FixedFields { get; } = new ObservableCollection<OnboardingField>();
    public ObservableCollection<OnboardingField> ExtraFields { get; } = new ObservableCollection<OnboardingField>();

    public ObservableCollection<OnboardingSelectable> FillableA4 { get; } = new ObservableCollection<OnboardingSelectable>();
    public ObservableCollection<OnboardingSelectable> FillableA5 { get; } = new ObservableCollection<OnboardingSelectable>();
    public ObservableCollection<OnboardingSelectable> StaticFiles { get; } = new ObservableCollection<OnboardingSelectable>();

    public ObservableCollection<OnboardingLibraryItem> Library { get; } = new ObservableCollection<OnboardingLibraryItem>();
    public ObservableCollection<OnboardingRecord> Records { get; } = new ObservableCollection<OnboardingRecord>();
    public ObservableCollection<string> Printers { get; } = new ObservableCollection<string>();

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private OnboardingGroup? _selectedGroup;
    [ObservableProperty] private string? _selectedPrinter;
    [ObservableProperty] private string _newGroupName = string.Empty;
    [ObservableProperty] private string _groupNameEdit = string.Empty;
    [ObservableProperty] private bool _hasExtraFields;
    [ObservableProperty] private string _selectionSummary = string.Empty;
    [ObservableProperty] private bool _groupHasNoFiles;

    public bool HasFillableA4 => FillableA4.Count > 0;
    public bool HasFillableA5 => FillableA5.Count > 0;
    public bool HasStatic => StaticFiles.Count > 0;

    partial void OnSelectedGroupChanged(OnboardingGroup? value)
    {
        GroupNameEdit = value?.Name ?? string.Empty;
        _ = ReloadGroupFilesSafeAsync();
    }

    // ------------------------------------------------------------------ بارگذاری

    public override async Task OnNavigatedToAsync()
    {
        try
        {
            IsBusy = true;
            LoadPrinters();
            await LoadGroupsAsync(SelectedGroup?.Id);
            await LoadLibraryAsync();
            await LoadRecordsAsync();
        }
        catch (Exception ex)
        {
            _logger.Error("بارگذاری بخش پذیرش ناموفق بود.", ex);
            StatusMessage = "بارگذاری اطلاعات با خطا مواجه شد. جزئیات در فایل لاگ ثبت شد.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void LoadPrinters()
    {
        try
        {
            var previous = SelectedPrinter;
            Printers.Clear();
            foreach (var p in _printService.GetPrinters()) Printers.Add(p);

            var configured = _settings.Get(SettingKeys.DefaultPrinter);
            if (!string.IsNullOrWhiteSpace(previous) && Printers.Contains(previous))
                SelectedPrinter = previous;
            else if (!string.IsNullOrWhiteSpace(configured) && Printers.Contains(configured))
                SelectedPrinter = configured;
            else
                SelectedPrinter = _printService.GetSystemDefaultPrinter();
        }
        catch (Exception ex)
        {
            _logger.Warn($"بارگذاری چاپگرها ناموفق بود: {ex.Message}");
        }
    }

    private async Task LoadGroupsAsync(long? keepId)
    {
        var groups = await _repo.GetGroupsAsync();
        _loadingGroup = true;
        try
        {
            Groups.Clear();
            foreach (var g in groups.Where(g => g.IsActive)) Groups.Add(g);
        }
        finally { _loadingGroup = false; }

        var pick = Groups.FirstOrDefault(g => g.Id == keepId) ?? Groups.FirstOrDefault();
        if (ReferenceEquals(pick, SelectedGroup))
            await ReloadGroupFilesAsync();
        else
            SelectedGroup = pick;
    }

    private async Task ReloadGroupFilesSafeAsync()
    {
        try { await ReloadGroupFilesAsync(); }
        catch (Exception ex) { _logger.Error("بارگذاری فایل‌های گروه ناموفق بود.", ex); }
    }

    private async Task ReloadGroupFilesAsync()
    {
        if (_loadingGroup) return;

        FillableA4.Clear();
        FillableA5.Clear();
        StaticFiles.Clear();

        if (SelectedGroup != null)
        {
            var files = await _repo.GetFilesForGroupAsync(SelectedGroup.Id);
            foreach (var f in files.Where(f => f.IsActive).OrderBy(f => f.Title))
            {
                var item = new OnboardingSelectable(f);
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(OnboardingSelectable.IsSelected)) OnSelectionChanged();
                };

                if (!f.IsFillable) StaticFiles.Add(item);
                else if (f.IsA5) FillableA5.Add(item);
                else FillableA4.Add(item);
            }
        }

        GroupHasNoFiles = FillableA4.Count + FillableA5.Count + StaticFiles.Count == 0;
        OnPropertyChanged(nameof(HasFillableA4));
        OnPropertyChanged(nameof(HasFillableA5));
        OnPropertyChanged(nameof(HasStatic));
        OnSelectionChanged();
        await SyncLibraryMembershipAsync();
    }

    private async Task LoadLibraryAsync()
    {
        var files = await _repo.GetFilesAsync();
        Library.Clear();
        foreach (var f in files.OrderBy(f => f.Title))
            Library.Add(new OnboardingLibraryItem(f));
        await SyncLibraryMembershipAsync();
    }

    private async Task SyncLibraryMembershipAsync()
    {
        HashSet<long> ids = new HashSet<long>();
        if (SelectedGroup != null)
            ids = new HashSet<long>(await _repo.GetGroupFileIdsAsync(SelectedGroup.Id));
        foreach (var item in Library) item.InGroup = ids.Contains(item.Model.Id);
    }

    private async Task LoadRecordsAsync()
    {
        var records = await _repo.GetRecordsAsync();
        Records.Clear();
        foreach (var r in records) Records.Add(r);
    }

    // ------------------------------------------------------------------ فیلدهای اختصاصی و خلاصهٔ انتخاب

    private IEnumerable<OnboardingSelectable> AllGroupFiles => FillableA4.Concat(FillableA5).Concat(StaticFiles);

    private void OnSelectionChanged()
    {
        RebuildExtraFields();

        var a4 = FillableA4.Count(x => x.IsSelected) + StaticFiles.Count(x => x.IsSelected && !x.Model.IsA5);
        var a5 = FillableA5.Count(x => x.IsSelected) + StaticFiles.Count(x => x.IsSelected && x.Model.IsA5);
        SelectionSummary = $"{a4} فایل A4 و {a5} فایل A5 انتخاب شده است";
    }

    private void RebuildExtraFields()
    {
        // مقادیر قبلی را نگه می‌داریم تا با تیک زدن/برداشتن فایل‌ها از دست نروند.
        foreach (var e in ExtraFields) _extraValues[e.Key] = e.Value;

        var keys = new List<string>();
        foreach (var s in FillableA4.Concat(FillableA5).Where(x => x.IsSelected))
        {
            var text = s.Model.PlaceholdersText;
            if (string.IsNullOrWhiteSpace(text)) continue;
            foreach (var k in text!.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                if (OnboardingFieldCatalog.IsKnownKey(k)) continue;
                if (!keys.Contains(k)) keys.Add(k);
            }
        }

        ExtraFields.Clear();
        foreach (var k in keys)
        {
            var field = new OnboardingField(k, k.Replace('_', ' '), "اطلاعات تکمیلی (مخصوص فایل‌های انتخاب‌شده)", false);
            if (_extraValues.TryGetValue(k, out var v)) field.Value = v;
            ExtraFields.Add(field);
        }
        HasExtraFields = ExtraFields.Count > 0;
    }

    // ------------------------------------------------------------------ پذیرش و چاپ

    [RelayCommand]
    private async Task CreateAsync() => await RunAdmissionAsync(print: false);

    [RelayCommand]
    private async Task CreateAndPrintAsync() => await RunAdmissionAsync(print: true);

    [RelayCommand]
    private void ClearForm()
    {
        foreach (var f in FixedFields) f.Value = string.Empty;
        _extraValues.Clear();
        foreach (var f in ExtraFields) f.Value = string.Empty;
        StatusMessage = null;
    }

    [RelayCommand]
    private void SelectAllFiles(string? mode)
    {
        var on = mode != "none";
        foreach (var s in AllGroupFiles) s.IsSelected = on;
    }

    private async Task RunAdmissionAsync(bool print)
    {
        if (SelectedGroup == null)
        {
            ShowMessage("ابتدا گروه نیرو را انتخاب کنید.", "گروه انتخاب نشده", MessageBoxImage.Information);
            return;
        }

        var missing = FixedFields.Where(f => f.Required && string.IsNullOrWhiteSpace(f.Value)).Select(f => f.Label).ToList();
        if (missing.Count > 0)
        {
            ShowMessage("این فیلدها را پر کنید:\n• " + string.Join("\n• ", missing), "اطلاعات ناقص", MessageBoxImage.Warning);
            return;
        }

        var chosen = AllGroupFiles.Where(x => x.IsSelected).Select(x => x.Model).ToList();
        if (chosen.Count == 0)
        {
            ShowMessage("هیچ فایلی انتخاب نشده است.", "فایلی انتخاب نشده", MessageBoxImage.Information);
            return;
        }

        if (print && string.IsNullOrWhiteSpace(SelectedPrinter))
        {
            ShowMessage("چاپگری انتخاب نشده است.", "چاپگر", MessageBoxImage.Warning);
            return;
        }

        var a4Count = chosen.Count(f => !f.IsA5);
        var a5Count = chosen.Count(f => f.IsA5);
        if (print)
        {
            var ask = MessageBox.Show(
                $"{a4Count} فایل A4 و {a5Count} فایل A5 برای «{FixedFields[0].Value} {FixedFields[1].Value}» ساخته و روی چاپگر «{SelectedPrinter}» چاپ می‌شود.\n\n" +
                "ابتدا همهٔ فایل‌های A4 چاپ می‌شود؛ سپس برنامه صبر می‌کند تا کاغذ A5 را در چاپگر بگذارید.\n\nادامه می‌دهید؟",
                "تأیید چاپ", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.Yes, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            if (ask != MessageBoxResult.Yes) return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "در حال ساخت فایل‌ها...";

            foreach (var e in ExtraFields) _extraValues[e.Key] = e.Value;
            var values = new Dictionary<string, string>();
            foreach (var f in FixedFields) values[f.Key] = f.Value ?? string.Empty;
            foreach (var f in ExtraFields) values[f.Key] = f.Value ?? string.Empty;

            var result = await _service.GenerateAsync(new OnboardingRequest
            {
                GroupId = SelectedGroup.Id,
                GroupName = SelectedGroup.Name,
                Values = values,
                Files = chosen,
                CreatedBy = _session.UserName
            });

            if (result.IsFailure)
            {
                ShowMessage(result.Error!, "خطا", MessageBoxImage.Error);
                return;
            }

            var batch = result.Value;
            var notes = new List<string>();

            var numbered = batch.Files.Where(f => !string.IsNullOrEmpty(f.LetterNumber)).ToList();
            if (numbered.Count > 0)
                notes.Add("شماره‌های رسمی ثبت‌شده در سوابق نامه‌ها:\n• " +
                          string.Join("\n• ", numbered.Select(f => $"{f.Title}: {f.LetterNumber}")));
            if (batch.Warnings.Count > 0)
                notes.Add("هشدارها:\n• " + string.Join("\n• ", batch.Warnings));

            if (print)
            {
                var a4 = batch.Files.Where(f => !f.IsA5).ToList();
                var a5 = batch.Files.Where(f => f.IsA5).ToList();

                if (a4.Count > 0)
                {
                    StatusMessage = $"در حال چاپ {a4.Count} فایل A4...";
                    var r = await _service.PrintAsync(a4, SelectedPrinter);
                    if (r.IsFailure) notes.Add("A4: " + r.Error);
                }

                if (a5.Count > 0)
                {
                    if (a4.Count > 0)
                    {
                        MessageBox.Show(
                            "چاپ فایل‌های A4 تمام شد.\n\nلطفاً کاغذ A5 را داخل چاپگر بگذارید (و در صورت نیاز تنظیم کاغذ چاپگر را عوض کنید)، سپس تأیید را بزنید.",
                            "تعویض کاغذ", MessageBoxButton.OK, MessageBoxImage.Information,
                            MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                    }

                    StatusMessage = $"در حال چاپ {a5.Count} فایل A5...";
                    var r = await _service.PrintAsync(a5, SelectedPrinter);
                    if (r.IsFailure) notes.Add("A5: " + r.Error);
                }
            }

            await LoadRecordsAsync();

            var head = print
                ? $"پذیرش ثبت و {batch.Files.Count} فایل برای چاپ ارسال شد."
                : $"پذیرش ثبت و {batch.Files.Count} فایل ساخته شد.";
            var body = head + "\n\nپوشهٔ فایل‌ها:\n" + batch.Folder +
                       (notes.Count > 0 ? "\n\n" + string.Join("\n\n", notes) : string.Empty);

            ShowMessage(body, "پذیرش نیروی جدید",
                notes.Count > (numbered.Count > 0 ? 1 : 0) ? MessageBoxImage.Warning : MessageBoxImage.Information);

            if (!print) OpenPath(batch.Folder);
            StatusMessage = head;
        }
        catch (Exception ex)
        {
            _logger.Error("پذیرش نیروی جدید با خطا متوقف شد.", ex);
            ShowMessage($"عملیات با خطای غیرمنتظره متوقف شد:\n{ex.Message}", "خطا", MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ------------------------------------------------------------------ گروه‌ها

    [RelayCommand]
    private async Task AddGroupAsync()
    {
        var name = (NewGroupName ?? string.Empty).Trim();
        if (name.Length == 0) return;
        if (Groups.Any(g => g.Name == name))
        {
            ShowMessage("گروهی با این نام وجود دارد.", "نام تکراری", MessageBoxImage.Warning);
            return;
        }

        try
        {
            var id = await _repo.AddGroupAsync(name);
            NewGroupName = string.Empty;
            await LoadGroupsAsync(id);
        }
        catch (Exception ex)
        {
            _logger.Error("افزودن گروه ناموفق بود.", ex);
            ShowMessage("افزودن گروه ممکن نشد: " + ex.Message, "خطا", MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task RenameGroupAsync()
    {
        if (SelectedGroup == null) return;
        var name = (GroupNameEdit ?? string.Empty).Trim();
        if (name.Length == 0 || name == SelectedGroup.Name) return;

        try
        {
            var id = SelectedGroup.Id;
            await _repo.RenameGroupAsync(id, name);
            await LoadGroupsAsync(id);
        }
        catch (Exception ex)
        {
            _logger.Error("تغییر نام گروه ناموفق بود.", ex);
            ShowMessage("تغییر نام ممکن نشد: " + ex.Message, "خطا", MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteGroupAsync()
    {
        if (SelectedGroup == null) return;
        var ask = MessageBox.Show(
            $"گروه «{SelectedGroup.Name}» حذف شود؟\n\nخود فایل‌ها در کتابخانه می‌مانند و فقط ارتباطشان با این گروه برداشته می‌شود.",
            "حذف گروه", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        if (ask != MessageBoxResult.Yes) return;

        try
        {
            await _repo.DeleteGroupAsync(SelectedGroup.Id);
            await LoadGroupsAsync(null);
        }
        catch (Exception ex)
        {
            _logger.Error("حذف گروه ناموفق بود.", ex);
            ShowMessage("حذف گروه ممکن نشد: " + ex.Message, "خطا", MessageBoxImage.Error);
        }
    }

    // ------------------------------------------------------------------ کتابخانهٔ فایل‌ها

    [RelayCommand]
    private async Task AddFilesAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "انتخاب فایل‌های پذیرش",
            Multiselect = true,
            Filter = "فایل‌های پذیرش (Word, PDF)|*.docx;*.doc;*.pdf|همهٔ فایل‌ها|*.*"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            IsBusy = true;
            var report = new List<string>();
            var addedIds = new List<long>();

            foreach (var path in dialog.FileNames)
            {
                var r = await _service.AddFileAsync(path);
                if (r.IsFailure)
                {
                    report.Add($"✗ {Path.GetFileName(path)}: {r.Error}");
                    continue;
                }

                var f = r.Value.File;
                addedIds.Add(f.Id);
                var line = $"✓ {f.Title} — {f.KindLabel}، {f.PaperLabel}";
                if (!string.IsNullOrWhiteSpace(r.Value.Note)) line += "\n   " + r.Value.Note;
                report.Add(line);

                // فایل جدید به‌طور پیش‌فرض به گروه جاری هم اضافه می‌شود.
                if (SelectedGroup != null)
                    await _repo.AddFileToGroupAsync(SelectedGroup.Id, f.Id);
            }

            await LoadLibraryAsync();
            await ReloadGroupFilesAsync();

            ShowMessage(
                (SelectedGroup != null ? $"فایل‌ها به گروه «{SelectedGroup.Name}» هم اضافه شدند.\n\n" : string.Empty) +
                string.Join("\n", report),
                "افزودن فایل", MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _logger.Error("افزودن فایل‌ها ناموفق بود.", ex);
            ShowMessage("افزودن فایل ممکن نشد: " + ex.Message, "خطا", MessageBoxImage.Error);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveFileAsync(OnboardingLibraryItem? item)
    {
        if (item == null) return;
        var title = (item.Title ?? string.Empty).Trim();
        if (title.Length == 0)
        {
            ShowMessage("عنوان فایل نمی‌تواند خالی باشد.", "عنوان", MessageBoxImage.Warning);
            return;
        }

        try
        {
            var m = item.Model;
            m.Title = title;
            m.Paper = item.PaperIndex == 1 ? OnboardingFile.PaperA5 : OnboardingFile.PaperA4;
            var wantFillable = item.KindIndex == 0;
            if (wantFillable && !string.Equals(m.Extension, ".docx", StringComparison.OrdinalIgnoreCase))
            {
                ShowMessage("فقط فایل Word با پسوند .docx قابل پر شدن است. این فایل «بدون پر کردن» می‌ماند.",
                    "نوع فایل", MessageBoxImage.Information);
                wantFillable = false;
                item.KindIndex = 1;
            }
            m.Kind = wantFillable ? OnboardingFile.KindFillable : OnboardingFile.KindStatic;
            m.Copies = Math.Max(1, item.Copies);

            await _repo.UpdateFileAsync(m);
            await ReloadGroupFilesAsync();
            StatusMessage = $"«{title}» ذخیره شد.";
        }
        catch (Exception ex)
        {
            _logger.Error("ذخیرهٔ فایل ناموفق بود.", ex);
            ShowMessage("ذخیره ممکن نشد: " + ex.Message, "خطا", MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task RescanFileAsync(OnboardingLibraryItem? item)
    {
        if (item == null) return;
        var r = await _service.RescanFileAsync(item.Model.Id);
        if (r.IsFailure)
        {
            ShowMessage(r.Error!, "خطا", MessageBoxImage.Error);
            return;
        }

        await LoadLibraryAsync();
        await ReloadGroupFilesAsync();
        ShowMessage(r.Value.Count == 0
                ? "در این فایل هیچ فیلد {{...}} پیدا نشد."
                : "فیلدهای پیداشده:\n" + string.Join("، ", r.Value),
            "اسکن فیلدها", MessageBoxImage.Information);
    }

    [RelayCommand]
    private async Task DeleteFileAsync(OnboardingLibraryItem? item)
    {
        if (item == null) return;
        var ask = MessageBox.Show(
            $"فایل «{item.Title}» از کتابخانه و همهٔ گروه‌ها حذف شود؟",
            "حذف فایل", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        if (ask != MessageBoxResult.Yes) return;

        var r = await _service.RemoveFileAsync(item.Model.Id);
        if (r.IsFailure) { ShowMessage(r.Error!, "خطا", MessageBoxImage.Error); return; }

        await LoadLibraryAsync();
        await ReloadGroupFilesAsync();
    }

    [RelayCommand]
    private async Task ToggleMembershipAsync(OnboardingLibraryItem? item)
    {
        if (item == null || SelectedGroup == null) return;
        try
        {
            if (item.InGroup) await _repo.AddFileToGroupAsync(SelectedGroup.Id, item.Model.Id);
            else await _repo.RemoveFileFromGroupAsync(SelectedGroup.Id, item.Model.Id);
            await ReloadGroupFilesAsync();
        }
        catch (Exception ex)
        {
            _logger.Error("تغییر عضویت فایل در گروه ناموفق بود.", ex);
            ShowMessage("ذخیره ممکن نشد: " + ex.Message, "خطا", MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void OpenLibraryFile(OnboardingLibraryItem? item)
    {
        if (item == null) return;
        OpenPath(_service.GetStoredPath(item.Model));
    }

    // ------------------------------------------------------------------ سابقه

    [RelayCommand]
    private void OpenRecordFolder(OnboardingRecord? record)
    {
        if (record?.OutputFolder is null) return;
        if (!Directory.Exists(record.OutputFolder))
        {
            ShowMessage("این پوشه دیگر وجود ندارد.", "پوشه یافت نشد", MessageBoxImage.Information);
            return;
        }
        OpenPath(record.OutputFolder);
    }

    [RelayCommand]
    private void LoadRecord(OnboardingRecord? record)
    {
        if (record == null) return;
        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(record.FieldsJson)
                         ?? new Dictionary<string, string>();

            foreach (var f in FixedFields)
                f.Value = values.TryGetValue(f.Key, out var v) ? v : string.Empty;

            _extraValues.Clear();
            foreach (var kv in values) _extraValues[kv.Key] = kv.Value;
            foreach (var f in ExtraFields)
                f.Value = _extraValues.TryGetValue(f.Key, out var v) ? v : string.Empty;

            var g = Groups.FirstOrDefault(x => x.Id == record.GroupId);
            if (g != null) SelectedGroup = g;

            SelectedTab = 0;
            StatusMessage = $"مشخصات «{record.FullName}» در فرم بارگذاری شد.";
        }
        catch (Exception ex)
        {
            _logger.Error("بارگذاری سابقه در فرم ناموفق بود.", ex);
            ShowMessage("خواندن اطلاعات این سابقه ممکن نشد.", "خطا", MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteRecordAsync(OnboardingRecord? record)
    {
        if (record == null) return;
        var ask = MessageBox.Show(
            $"سابقهٔ «{record.FullName}» حذف شود؟ (فایل‌های ساخته‌شده روی دیسک حذف نمی‌شوند)",
            "حذف سابقه", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        if (ask != MessageBoxResult.Yes) return;

        await _repo.DeleteRecordAsync(record.Id);
        await LoadRecordsAsync();
    }

    [RelayCommand]
    private void OpenOutputBase()
    {
        var folder = _service.OutputBaseFolder;
        try { Directory.CreateDirectory(folder); } catch { /* ignore */ }
        OpenPath(folder);
    }

    // ------------------------------------------------------------------ کمکی

    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.Warn($"باز کردن مسیر ناموفق بود: {ex.Message}");
        }
    }

    private static void ShowMessage(string message, string title, MessageBoxImage icon)
        => MessageBox.Show(message, title, MessageBoxButton.OK, icon,
            MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
}
