using System.IO;
using System.Windows;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace CertificateAutomation.UI.ViewModels;

/// <summary>
/// تنظیمات برنامه — بخش محافظت‌شده با رمز مدیر.
/// تا زمانی که مدیر وارد نشده باشد، فرم تنظیمات نمایش داده نمی‌شود.
/// </summary>
public partial class SettingsViewModel : PageViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly IUserSession _session;
    private readonly IBackupService _backup;
    private readonly IPrintService _printService;
    private readonly INumberGenerator _numbers;
    private readonly IPasswordHasher _hasher;
    private readonly IUserRepository _users;
    private readonly IAppLogger _logger;
    private readonly ISharedDataService _sharing;

    /// <summary>تابعی که دیالوگ ورود را نمایش می‌دهد (از سوی View تزریق می‌شود).</summary>
    public Func<bool>? ShowLoginDialog { get; set; }

    /// <summary>نمایش پنجرهٔ لاگ فعالیت‌ها (از سوی View تزریق می‌شود).</summary>
    public Action? ShowActivityLog { get; set; }

    /// <summary>دیالوگ ویرایش نام توسعه‌دهندگان؛ نام فعلی را می‌گیرد و نام جدید (یا null در صورت انصراف) برمی‌گرداند.</summary>
    public Func<string, string?>? ShowDeveloperDialog { get; set; }

    /// <summary>پس از ذخیرهٔ تنظیمات صدا زده می‌شود (مثلاً برای به‌روزرسانی لوگوی نوار کناری).</summary>
    public Action? OnSettingsSaved { get; set; }

    public SettingsViewModel(
        ISettingsService settings,
        IUserSession session,
        IBackupService backup,
        IPrintService printService,
        INumberGenerator numbers,
        IPasswordHasher hasher,
        IUserRepository users,
        IAppLogger logger,
        ISharedDataService sharing)
    {
        _sharing = sharing;
        _sharing.StatusChanged += (_, st) =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => ApplySharing(st)));
        _settings = settings;
        _session = session;
        _backup = backup;
        _printService = printService;
        _numbers = numbers;
        _hasher = hasher;
        _users = users;
        _logger = logger;
    }

    // ------------------------------------------------------------------ اشتراک بین سیستم‌ها

    [ObservableProperty] private string _sharedFolderInput = string.Empty;
    [ObservableProperty] private string _stationNameInput = string.Empty;
    [ObservableProperty] private string _sharingStatusText = string.Empty;
    [ObservableProperty] private string _folderTestMessage = string.Empty;
    [ObservableProperty] private bool _isSharedConnected;
    [ObservableProperty] private bool _isSharedOffline;
    [ObservableProperty] private bool _isSharingBusy;

    public bool IsStandalone => !IsSharedConnected;

    partial void OnIsSharedConnectedChanged(bool value) => OnPropertyChanged(nameof(IsStandalone));

    public System.Collections.ObjectModel.ObservableCollection<StationInfo> Stations { get; } = new();

    private void ApplySharing(SharingStatus st)
    {
        IsSharedConnected = st.Mode != SharingMode.Standalone;
        IsSharedOffline = st.Mode == SharingMode.Offline;
        if (IsSharedConnected)
        {
            SharedFolderInput = st.SharedFolder ?? string.Empty;
            if (string.IsNullOrWhiteSpace(StationNameInput)) StationNameInput = st.StationName ?? string.Empty;
        }

        var fa = (Func<string, string>)CertificateAutomation.Domain.Common.PersianDate.ToPersianDigits;
        SharingStatusText = st.Mode switch
        {
            SharingMode.Online =>
                $"این سیستم به پوشهٔ مشترک وصل است (سیستم شمارهٔ {fa(st.StationPrefix)}). همهٔ سیستم‌های متصل روی یک دادهٔ مشترک کار می‌کنند." +
                (st.LastSyncText is null ? string.Empty : $"\nآخرین همگام‌سازی پس از قطع شبکه: {fa(st.LastSyncText)}"),
            SharingMode.Offline =>
                $"حالت قطع شبکه فعال است؛ کار روی کپی همین سیستم ادامه دارد و نامه‌ها با پیش‌شمارهٔ {fa(st.StationPrefix)} صادر می‌شوند. " +
                $"{fa(st.PendingCount.ToString())} مورد منتظر انتقال است.",
            _ => "این سیستم مستقل کار می‌کند (به پوشهٔ مشترک وصل نیست)."
        };
    }

    private async Task LoadSharingAsync()
    {
        ApplySharing(_sharing.GetStatus());
        Stations.Clear();
        foreach (var st in await _sharing.GetStationsAsync()) Stations.Add(st);
    }

    [RelayCommand]
    private void BrowseSharedFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "انتخاب پوشهٔ مشترک شبکه" };
        if (dialog.ShowDialog() == true) SharedFolderInput = dialog.FolderName;
    }

    [RelayCommand]
    private async Task TestSharedFolderAsync()
    {
        if (!EnsureAdmin()) return;
        try
        {
            IsSharingBusy = true;
            FolderTestMessage = "در حال آزمایش پوشه...";
            var r = await _sharing.TestFolderAsync(SharedFolderInput);
            FolderTestMessage = (r.Success ? "✓ " : "✗ ") + r.Message;
        }
        finally { IsSharingBusy = false; }
    }

    [RelayCommand]
    private async Task ConnectSharedAsync()
    {
        if (!EnsureAdmin()) return;
        if (string.IsNullOrWhiteSpace(SharedFolderInput))
        {
            ShowMessage("مسیر پوشهٔ مشترک را وارد کنید.", "پوشهٔ مشترک", MessageBoxImage.Information);
            return;
        }

        try
        {
            IsSharingBusy = true;
            var test = await _sharing.TestFolderAsync(SharedFolderInput);
            FolderTestMessage = (test.Success ? "✓ " : "✗ ") + test.Message;
            if (!test.Success) return;

            var question = test.HasExistingData
                ? "در این پوشه از قبل داده‌های برنامه وجود دارد.\n\nاین سیستم به همان داده‌ها وصل می‌شود " +
                  "(داده‌های فعلی همین سیستم ادغام نمی‌شوند، ولی پاک هم نمی‌شوند و با «قطع اتصال» دوباره در دسترس‌اند).\n\nادامه می‌دهید؟"
                : "این پوشه خالی است.\n\nهمهٔ داده‌های همین سیستم (سوابق، شماره‌ها، کارکنان، قالب‌ها و فایل‌های پذیرش) " +
                  "به این پوشه منتقل می‌شود و از این به بعد سیستم‌های دیگر هم به همین داده‌ها وصل می‌شوند.\n\nادامه می‌دهید؟";

            if (MessageBox.Show(question, "اتصال به پوشهٔ مشترک", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != MessageBoxResult.Yes)
                return;

            // ابزار شناور در حین انتقال داده‌ها نباید روی دیتابیس قبلی شماره ثبت کند.
            StopNumberStamp();
            var result = await _sharing.ConnectAsync(SharedFolderInput, StationNameInput);
            if (result.IsFailure)
            {
                StartNumberStamp();
                ShowMessage(result.Error!, "اتصال ناموفق", MessageBoxImage.Error);
                return;
            }

            ShowMessage(result.Value + "\n\nبرنامه (و ابزار شناور) اکنون دوباره باز می‌شود.", "اتصال انجام شد", MessageBoxImage.Information);
            RestartApplication();
        }
        finally { IsSharingBusy = false; }
    }

    [RelayCommand]
    private async Task DisconnectSharedAsync()
    {
        if (!EnsureAdmin()) return;
        if (MessageBox.Show(
                "اتصال این سیستم به پوشهٔ مشترک قطع شود؟\n\nآخرین داده‌های پوشهٔ مشترک روی همین سیستم کپی می‌شود و " +
                "این سیستم از این به بعد مستقل کار می‌کند. سیستم‌های دیگر همچنان به پوشهٔ مشترک وصل می‌مانند.",
                "قطع اتصال", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != MessageBoxResult.Yes)
            return;

        try
        {
            IsSharingBusy = true;
            StopNumberStamp();
            var result = await _sharing.DisconnectAsync();
            if (result.IsFailure)
            {
                StartNumberStamp();
                ShowMessage(result.Error!, "قطع اتصال ناموفق", MessageBoxImage.Warning);
                return;
            }

            ShowMessage(result.Value + "\n\nبرنامه (و ابزار شناور) اکنون دوباره باز می‌شود.", "قطع اتصال", MessageBoxImage.Information);
            RestartApplication();
        }
        finally { IsSharingBusy = false; }
    }

    [RelayCommand]
    private async Task SyncSharedNowAsync()
    {
        try
        {
            IsSharingBusy = true;
            var r = await _sharing.SyncNowAsync();
            if (r.IsFailure) ShowMessage(r.Error!, "اتصال به پوشهٔ مشترک", MessageBoxImage.Warning);
            await LoadSharingAsync();
        }
        finally { IsSharingBusy = false; }
    }

    [RelayCommand]
    private async Task EnterOfflineAsync()
    {
        if (!EnsureAdmin()) return;
        if (MessageBox.Show(
                "حالت قطع شبکه به‌صورت دستی شروع شود؟\n\nاین کار برای وقتی است که شبکه خیلی کند یا ناپایدار است. " +
                "نامه‌ها با پیش‌شمارهٔ این سیستم صادر می‌شوند و تا وقتی «اتصال و همگام‌سازی» را نزنید، منتقل نمی‌شوند.",
                "حالت قطع شبکه", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) != MessageBoxResult.Yes)
            return;

        var r = await _sharing.EnterOfflineManuallyAsync();
        if (r.IsFailure) ShowMessage(r.Error!, "حالت قطع شبکه", MessageBoxImage.Warning);
        await LoadSharingAsync();
    }

    [RelayCommand]
    private async Task RenameStationAsync()
    {
        if (!EnsureAdmin()) return;
        var r = await _sharing.RenameStationAsync(StationNameInput);
        if (r.IsFailure) ShowMessage(r.Error!, "نام سیستم", MessageBoxImage.Warning);
        await LoadSharingAsync();
    }

    [RelayCommand]
    private Task RefreshStationsAsync() => LoadSharingAsync();

    private bool EnsureAdmin()
    {
        if (_session.IsAdmin) return true;
        ShowMessage("این کار فقط برای مدیر ممکن است. ابتدا وارد شوید.", "ورود مدیر", MessageBoxImage.Information);
        return false;
    }

    private static void StopNumberStamp()
    {
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("NumberStamp"))
        {
            try { p.Kill(); p.WaitForExit(3000); } catch { /* ignore */ }
            finally { p.Dispose(); }
        }
    }

    private void StartNumberStamp()
    {
        try
        {
            var stamp = System.IO.Path.Combine(AppContext.BaseDirectory, "NumberStamp.exe");
            if (System.IO.File.Exists(stamp))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(stamp) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.Warn($"باز کردن ابزار شناور ناموفق بود: {ex.Message}");
        }
    }

    /// <summary>باز کردن دوبارهٔ برنامه و ابزار شناور تا تنظیم جدید پوشهٔ مشترک در هر دو اعمال شود.</summary>
    private void RestartApplication()
    {
        try
        {
            StopNumberStamp();
            StartNumberStamp();

            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.Warn($"باز کردن دوبارهٔ برنامه ناموفق بود: {ex.Message}");
            ShowMessage("لطفاً برنامه را خودتان ببندید و دوباره باز کنید.", "باز کردن دوباره", MessageBoxImage.Information);
        }

        if (System.Windows.Application.Current?.MainWindow is Views.ShellWindow shell) shell.AllowClose = true;
        System.Windows.Application.Current?.Shutdown();
    }

    public override string Title => "تنظیمات";
    public override string Subtitle => "مسیرها، چاپگر، قالب شماره و نسخهٔ پشتیبان — نیازمند ورود مدیر";

    public bool IsUnlocked => _session.IsAdmin;
    public bool IsLocked => !_session.IsAdmin;

    // تنظیمات قابل ویرایش
    [ObservableProperty] private string _companyName = string.Empty;
    [ObservableProperty] private string _logoPath = string.Empty;
    [ObservableProperty] private string _excelPath = string.Empty;
    [ObservableProperty] private string _templatesFolder = string.Empty;
    [ObservableProperty] private string _outputFolder = string.Empty;
    [ObservableProperty] private string _backupFolder = string.Empty;
    [ObservableProperty] private string _numberFormat = string.Empty;
    [ObservableProperty] private string? _selectedPrinter;
    [ObservableProperty] private bool _usePersianDigits;
    [ObservableProperty] private bool _archivePdfEnabled;
    [ObservableProperty] private bool _autoStartEnabled;
    [ObservableProperty] private int _currentSerial;
    [ObservableProperty] private string _rendererInfo = string.Empty;

    public System.Collections.ObjectModel.ObservableCollection<string> Printers { get; } = new();

    public override Task OnNavigatedToAsync()
    {
        // اگر مدیر وارد نشده، درخواست ورود
        if (!_session.IsAdmin)
            PromptLogin();
        else
            LoadSettings();

        return Task.CompletedTask;
    }

    [RelayCommand]
    private void Login() => PromptLogin();

    private void PromptLogin()
    {
        var ok = ShowLoginDialog?.Invoke() ?? false;
        NotifyLockState();
        if (ok) LoadSettings();
    }

    [RelayCommand]
    private void Logout()
    {
        _session.Logout();
        NotifyLockState();
    }

    private void NotifyLockState()
    {
        OnPropertyChanged(nameof(IsUnlocked));
        OnPropertyChanged(nameof(IsLocked));
    }

    private void LoadSettings()
    {
        CompanyName = _settings.Get(SettingKeys.CompanyName);
        LogoPath = _settings.Get(SettingKeys.LogoPath);
        ExcelPath = _settings.Get(SettingKeys.ExcelPath);
        TemplatesFolder = _settings.Get(SettingKeys.TemplatesFolder);
        OutputFolder = _settings.Get(SettingKeys.OutputFolder);
        BackupFolder = _settings.Get(SettingKeys.BackupFolder);
        NumberFormat = _settings.Get(SettingKeys.NumberFormat, "{year}/{serial:00000}");
        UsePersianDigits = _settings.GetBool(SettingKeys.UsePersianDigits, true);
        ArchivePdfEnabled = _settings.GetBool(SettingKeys.ArchivePdfEnabled, true);
        AutoStartEnabled = Services.WindowsAutoStart.IsEnabled();

        Printers.Clear();
        foreach (var p in _printService.GetPrinters()) Printers.Add(p);
        var configured = _settings.Get(SettingKeys.DefaultPrinter);
        SelectedPrinter = !string.IsNullOrWhiteSpace(configured) && Printers.Contains(configured)
            ? configured : _printService.GetSystemDefaultPrinter();

        _ = LoadSerialAsync();
        _ = LoadSharingAsync();
    }

    private async Task LoadSerialAsync()
    {
        CurrentSerial = await _numbers.GetLastSerialAsync(PersianDate.CurrentYear);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!_session.IsAdmin) return;

        try
        {
            IsBusy = true;
            var values = new Dictionary<string, string>
            {
                [SettingKeys.CompanyName] = CompanyName,
                [SettingKeys.LogoPath] = LogoPath,
                [SettingKeys.ExcelPath] = ExcelPath,
                [SettingKeys.TemplatesFolder] = TemplatesFolder,
                [SettingKeys.OutputFolder] = OutputFolder,
                [SettingKeys.BackupFolder] = BackupFolder,
                [SettingKeys.NumberFormat] = NumberFormat,
                [SettingKeys.DefaultPrinter] = SelectedPrinter ?? string.Empty,
                [SettingKeys.UsePersianDigits] = UsePersianDigits.ToString(),
                [SettingKeys.ArchivePdfEnabled] = ArchivePdfEnabled.ToString()
            };
            await _settings.SetManyAsync(values);

            // اعمال فوری تنظیم ارقام فارسی
            Converters.PersianDigitsConverter.Enabled = UsePersianDigits;

            // اجرای خودکار هنگام روشن شدن ویندوز (برای اینکه یادآورها همیشه بررسی شوند)
            Services.WindowsAutoStart.SetEnabled(AutoStartEnabled);

            // اطلاع به نوار کناری برای به‌روزرسانی فوری لوگو و نام شرکت
            OnSettingsSaved?.Invoke();

            ShowMessage("تنظیمات ذخیره شد.\n\nتوجه: تغییر نمایش ارقام فارسی پس از باز کردن دوبارهٔ صفحه‌ها کامل اعمال می‌شود.",
                "ذخیره", MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _logger.Error("ذخیرهٔ تنظیمات ناموفق بود.", ex);
            ShowMessage($"ذخیره با خطا مواجه شد:\n{ex.Message}", "خطا", MessageBoxImage.Error);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenActivityLog() => ShowActivityLog?.Invoke();

    [RelayCommand]
    private async Task EditDevelopersAsync()
    {
        var current = _settings.Get(SettingKeys.DeveloperNames);
        var result = ShowDeveloperDialog?.Invoke(current);
        if (result is null) return;

        await _settings.SetAsync(SettingKeys.DeveloperNames, result);
        OnSettingsSaved?.Invoke();
        ShowMessage(result.Length == 0 ? "نام توسعه‌دهندگان حذف شد." : "نام توسعه‌دهندگان ذخیره شد و در پایین برنامه نمایش داده می‌شود.",
            "توسعه‌دهندگان", MessageBoxImage.Information);
    }

    // --- انتخاب مسیرها ---
    [RelayCommand] private void BrowseLogo() => LogoPath = PickFile("تصاویر|*.png;*.jpg;*.jpeg;*.bmp", LogoPath) ?? LogoPath;
    [RelayCommand] private void BrowseExcel() => ExcelPath = PickFile("Excel|*.xlsx;*.xlsm", ExcelPath) ?? ExcelPath;
    [RelayCommand] private void BrowseTemplates() => TemplatesFolder = PickFolder(TemplatesFolder) ?? TemplatesFolder;
    [RelayCommand] private void BrowseOutput() => OutputFolder = PickFolder(OutputFolder) ?? OutputFolder;
    [RelayCommand] private void BrowseBackup() => BackupFolder = PickFolder(BackupFolder) ?? BackupFolder;

    // --- تغییر شمارنده (فقط مدیر) ---
    [RelayCommand]
    private async Task UpdateSerialAsync()
    {
        if (!_session.IsAdmin) return;

        var result = await _numbers.SetLastSerialAsync(PersianDate.CurrentYear, CurrentSerial, _session.UserName);
        if (result.IsFailure)
        {
            ShowMessage(result.Error!, "خطا در تغییر شماره", MessageBoxImage.Warning);
            await LoadSerialAsync(); // بازگردانی مقدار درست
            return;
        }
        ShowMessage($"شمارندهٔ سال {PersianDate.CurrentYear} به {CurrentSerial} تنظیم شد.\nنامهٔ بعدی از شمارهٔ {CurrentSerial + 1} خواهد بود.",
            "تغییر شماره", MessageBoxImage.Information);
    }

    // --- نسخهٔ پشتیبان ---
    [RelayCommand]
    private async Task CreateBackupAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "در حال تهیهٔ نسخهٔ پشتیبان...";
            var result = await _backup.CreateBackupAsync();

            if (result.IsSuccess)
                ShowMessage($"نسخهٔ پشتیبان با موفقیت ساخته شد:\n\n{result.Value}", "پشتیبان‌گیری", MessageBoxImage.Information);
            else
                ShowMessage(result.Error!, "خطا", MessageBoxImage.Error);
        }
        finally { IsBusy = false; StatusMessage = null; }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync()
    {
        if (!_session.IsAdmin) return;

        var dialog = new OpenFileDialog
        {
            Title = "انتخاب فایل پشتیبان",
            Filter = "فایل پشتیبان|Backup_*.zip|همهٔ فایل‌ها|*.*",
            InitialDirectory = Directory.Exists(BackupFolder) ? BackupFolder : ""
        };
        if (dialog.ShowDialog() != true) return;

        var confirm = MessageBox.Show(
            "بازیابی، اطلاعات فعلی را با نسخهٔ پشتیبان جایگزین می‌کند.\n\n" +
            "پیش از بازیابی، یک نسخهٔ ایمنی خودکار از وضعیت فعلی گرفته می‌شود.\n\nادامه می‌دهید؟",
            "تأیید بازیابی", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            StatusMessage = "در حال بازیابی...";
            var result = await _backup.RestoreBackupAsync(dialog.FileName);

            if (result.IsSuccess)
                ShowMessage("بازیابی با موفقیت انجام شد.\n\nلطفاً برنامه را ببندید و دوباره باز کنید تا تغییرات کامل اعمال شود.",
                    "بازیابی", MessageBoxImage.Information);
            else
                ShowMessage(result.Error!, "خطا", MessageBoxImage.Error);
        }
        finally { IsBusy = false; StatusMessage = null; }
    }

    private string? PickFile(string filter, string current)
    {
        var d = new OpenFileDialog { Filter = filter };
        if (!string.IsNullOrWhiteSpace(current) && File.Exists(current)) d.FileName = current;
        return d.ShowDialog() == true ? d.FileName : null;
    }

    private string? PickFolder(string current)
    {
        // استفاده از OpenFolderDialog (موجود در .NET 8)
        var d = new OpenFolderDialog();
        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current)) d.InitialDirectory = current;
        return d.ShowDialog() == true ? d.FolderName : null;
    }

    private static void ShowMessage(string message, string title, MessageBoxImage icon)
        => MessageBox.Show(message, title, MessageBoxButton.OK, icon,
            MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
}
