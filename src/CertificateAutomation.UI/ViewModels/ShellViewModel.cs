using System.Linq;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CertificateAutomation.UI.ViewModels;

/// <summary>
/// ViewModel پنجره اصلی. مسئول ناوبری بین صفحه‌ها و تعویض تم.
/// صفحه‌ها یک‌بار ساخته و نگهداری می‌شوند تا جابه‌جایی سریع باشد.
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    private readonly ThemeManager _theme;
    private readonly ISettingsService _settings;
    private readonly IUserSession _session;

    private readonly DashboardViewModel _dashboard;
    private readonly EmployeesViewModel _employees;
    private readonly IssueLetterViewModel _issue;
    private readonly HistoryViewModel _history;
    private readonly TemplatesViewModel _templates;
    private readonly SettingsViewModel _settingsPage;
    private readonly StatisticsViewModel _statistics;
    private readonly RemindersViewModel _reminders;
    private readonly IReminderService _reminderService;
    private readonly OnboardingViewModel _onboarding;
    private readonly KitchenViewModel _kitchen;
    private readonly MissionViewModel _mission;
    private readonly ISharedDataService _sharing;

    public ShellViewModel(
        ThemeManager theme,
        ISettingsService settings,
        IUserSession session,
        DashboardViewModel dashboard,
        EmployeesViewModel employees,
        IssueLetterViewModel issue,
        HistoryViewModel history,
        TemplatesViewModel templates,
        SettingsViewModel settingsPage,
        StatisticsViewModel statistics,
        RemindersViewModel reminders,
        IReminderService reminderService,
        OnboardingViewModel onboarding,
        KitchenViewModel kitchen,
        MissionViewModel mission,
        ISharedDataService sharing)
    {
        _sharing = sharing;
        _theme = theme;
        _settings = settings;
        _session = session;
        _dashboard = dashboard;
        _employees = employees;
        _issue = issue;
        _history = history;
        _templates = templates;
        _settingsPage = settingsPage;
        _statistics = statistics;
        _reminders = reminders;
        _reminderService = reminderService;
        _onboarding = onboarding;
        _kitchen = kitchen;
        _mission = mission;

        // وقتی مدیر تنظیمات (از جمله لوگو) را ذخیره کرد، نوار کناری فوری به‌روز شود.
        _settingsPage.OnSettingsSaved = RefreshHeader;

        _currentPage = dashboard;

        // وضعیت پوشهٔ مشترک / حالت اضطراری (رویدادها از رشتهٔ پس‌زمینه می‌آیند)
        _sharing.StatusChanged += (_, status) => OnUi(() => ApplySharingStatus(status));
        _sharing.Synced += (_, report) => OnUi(() => _ = OnSyncedAsync(report));
        ApplySharingStatus(_sharing.GetStatus());
    }

    private static void OnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    // ------------------------------------------------------------------ پوشهٔ مشترک و حالت اضطراری

    [ObservableProperty] private bool _isShared;
    [ObservableProperty] private bool _isOffline;
    [ObservableProperty] private string _sharingPillText = string.Empty;
    [ObservableProperty] private string _offlineBannerText = string.Empty;
    [ObservableProperty] private bool _isSyncing;

    private SharingMode _lastMode = SharingMode.Standalone;

    private void ApplySharingStatus(SharingStatus status)
    {
        var wasOffline = _lastMode == SharingMode.Offline;
        _lastMode = status.Mode;

        IsShared = status.Mode != SharingMode.Standalone;
        IsOffline = status.Mode == SharingMode.Offline;

        SharingPillText = status.Mode switch
        {
            SharingMode.Online => $"متصل به پوشهٔ مشترک • سیستم {Fa(status.StationPrefix)}",
            SharingMode.Offline => "حالت قطع شبکه",
            _ => string.Empty
        };

        var pending = status.PendingCount > 0
            ? $" {Fa(status.PendingCount.ToString())} مورد منتظر انتقال است."
            : string.Empty;

        OfflineBannerText = status.IsManualOffline
            ? $"حالت قطع شبکه (دستی) فعال است. نامه‌ها با پیش‌شمارهٔ {Fa(status.StationPrefix)} صادر می‌شوند.{pending} " +
              "برای انتقال و برگشت به حالت عادی، «اتصال و همگام‌سازی» را بزنید."
            : $"ارتباط با پوشهٔ مشترک قطع است؛ کار روی کپی همین سیستم ادامه دارد و نامه‌ها با پیش‌شمارهٔ " +
              $"{Fa(status.StationPrefix)} صادر می‌شوند.{pending} به‌محض وصل شدن، همه‌چیز خودکار منتقل می‌شود.";

        // اگر حالت عوض شد، صفحهٔ فعلی با داده‌های درست دوباره بارگذاری شود
        if (wasOffline != IsOffline)
            _ = CurrentPage.OnNavigatedToAsync();
    }

    private static string Fa(string text) => CertificateAutomation.Domain.Common.PersianDate.ToPersianDigits(text);

    private async Task OnSyncedAsync(SyncReport report)
    {
        await _settings.LoadAsync();
        RefreshHeader();
        await CurrentPage.OnNavigatedToAsync();

        if (report.LetterCount + report.OnboardingCount + report.PrintCount + report.KitchenDayCount + report.MissionCount == 0) return;

        var msg = "ارتباط با پوشهٔ مشترک برقرار شد و کارهای زمان قطع شبکه منتقل شد:\n\n" +
                  $"• نامه و شمارهٔ ثبت‌شده: {Fa(report.LetterCount.ToString())}\n" +
                  $"• پذیرش نیروی جدید: {Fa(report.OnboardingCount.ToString())}\n" +
                  $"• سابقهٔ چاپ: {Fa(report.PrintCount.ToString())}\n" +
                  $"• روزهای آمار غذا (آشپزخانه): {Fa(report.KitchenDayCount.ToString())}\n" +
                  $"• حکم مأموریت: {Fa(report.MissionCount.ToString())}\n" +
                  $"• فایل خروجی کپی‌شده: {Fa(report.FileCount.ToString())}";

        if (report.Numbers.Count > 0)
            msg += "\n\nشماره‌ها (بدون تغییر، با پیش‌شمارهٔ همین سیستم):\n" +
                   string.Join("، ", report.Numbers.Take(20).Select(Fa)) +
                   (report.Numbers.Count > 20 ? $" و {Fa((report.Numbers.Count - 20).ToString())} مورد دیگر" : string.Empty);

        if (report.Warnings.Count > 0)
            msg += "\n\nتوجه:\n" + string.Join("\n", report.Warnings);

        System.Windows.MessageBox.Show(msg, "همگام‌سازی انجام شد",
            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information,
            System.Windows.MessageBoxResult.OK,
            System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
    }

    /// <summary>دکمهٔ نوار حالت اضطراری: تلاش فوری برای اتصال و انتقال.</summary>
    [RelayCommand]
    private async Task SyncNowAsync()
    {
        if (IsSyncing) return;
        try
        {
            IsSyncing = true;
            var result = await _sharing.SyncNowAsync();
            if (result.IsFailure)
            {
                System.Windows.MessageBox.Show(result.Error, "اتصال به پوشهٔ مشترک",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning,
                    System.Windows.MessageBoxResult.OK,
                    System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
            }
        }
        finally
        {
            IsSyncing = false;
            ApplySharingStatus(_sharing.GetStatus());
        }
    }

    [ObservableProperty] private PageViewModelBase _currentPage;

    /// <summary>تعداد یادآورهایی که روزشان رسیده یا گذشته و هنوز این ماه انجام نشده‌اند.</summary>
    [ObservableProperty] private int _dueReminderCount;

    public string CompanyName => _settings.Get(SettingKeys.CompanyName, "شرکت شما");

    /// <summary>نام توسعه‌دهندگان (در تنظیمات و با رمز ثبت می‌شود) برای نمایش در پایین برنامه.</summary>
    public string DeveloperText
    {
        get
        {
            var names = _settings.Get(SettingKeys.DeveloperNames).Trim();
            return names.Length == 0 ? string.Empty : "طراحی و توسعه: " + names;
        }
    }

    public bool HasDeveloperText => DeveloperText.Length > 0;

    public string AppVersion => "نسخه ۱٫۴٫۰";

    /// <summary>تاریخ شمسی امروز برای نمایش در نوار بالا.</summary>
    public string TodayText => CertificateAutomation.Domain.Common.PersianDate.ToPersianDigits(
        CertificateAutomation.Domain.Common.PersianDate.Today());

    /// <summary>تصویر لوگو برای نمایش در بالای نوار کناری.</summary>
    [ObservableProperty] private System.Windows.Media.ImageSource? _logoImage;

    /// <summary>آیا لوگویی برای نمایش وجود دارد.</summary>
    public bool HasLogo => LogoImage is not null;

    partial void OnLogoImageChanged(System.Windows.Media.ImageSource? value)
        => OnPropertyChanged(nameof(HasLogo));

    /// <summary>
    /// بارگذاری لوگو از مسیر تنظیم‌شده. تصویر به‌صورت کامل در حافظه خوانده می‌شود
    /// (BitmapCacheOption.OnLoad) تا فایل قفل نماند و مدیر بتواند بعداً آن را عوض کند.
    /// این متد از بخش تنظیمات هم پس از تغییر لوگو صدا زده می‌شود تا فوری اعمال شود.
    /// </summary>
    public void RefreshHeader()
    {
        OnPropertyChanged(nameof(CompanyName));
        OnPropertyChanged(nameof(CurrentUserName));
        OnPropertyChanged(nameof(DeveloperText));
        OnPropertyChanged(nameof(HasDeveloperText));

        var path = _settings.Get(SettingKeys.LogoPath);
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
        {
            LogoImage = null;
            return;
        }

        try
        {
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            LogoImage = bitmap;
        }
        catch
        {
            // اگر فایل خراب بود یا فرمت پشتیبانی نمی‌شد، لوگو نمایش داده نمی‌شود (بدون خطا).
            LogoImage = null;
        }
    }

    /// <summary>بارگذاری اولیه پس از نمایش پنجره.</summary>
    public async Task InitializeAsync()
    {
        RefreshHeader();
        await RefreshReminderBadgeAsync();
        await CurrentPage.OnNavigatedToAsync();
    }

    /// <summary>
    /// به‌روزرسانی نشان تعداد یادآورهای «رسیده و انجام‌نشده» روی آیتم نوار کناری.
    /// از بیرون (مثلاً پس از تیک زدن یک یادآور، یا با تایمر دوره‌ای) هم صدا زده می‌شود.
    /// </summary>
    public async Task RefreshReminderBadgeAsync()
    {
        try
        {
            var list = await _reminderService.GetChecklistAsync();
            var today = DateTime.Now;

            DueReminderCount = list.Count(r =>
                r.IsActive && !r.IsCompletedThisMonth &&
                Math.Min(r.DayOfMonth, DateTime.DaysInMonth(today.Year, today.Month)) <= today.Day);
        }
        catch
        {
            // نشان صرفاً یک کمک بصری است؛ خطا نباید مانع بالا آمدن برنامه شود.
        }
    }

    [RelayCommand]
    private async Task NavigateAsync(string? key)
    {
        _session.Touch();

        PageViewModelBase target = key switch
        {
            "employees" => _employees,
            "issue" => _issue,
            "history" => _history,
            "templates" => _templates,
            "statistics" => _statistics,
            "reminders" => _reminders,
            "onboarding" => _onboarding,
            "kitchen" => _kitchen,
            "mission" => _mission,
            "settings" => _settingsPage,
            _ => _dashboard
        };

        if (ReferenceEquals(target, CurrentPage)) return;

        CurrentPage = target;
        await target.OnNavigatedToAsync();
        await RefreshReminderBadgeAsync();
    }

    /// <summary>نام کاربر جاری برای نمایش در نوار بالا.</summary>
    public string CurrentUserName =>
        _session.IsAdmin ? $"مدیر: {_session.UserName}" : "کاربر عادی";

    /// <summary>
    /// از سوی ShellWindow تزریق می‌شود تا خروج واقعی (نه فقط مخفی‌شدن در سینی سیستم)
    /// از طریق پنجره انجام شود.
    /// </summary>
    public Action? RequestExit { get; set; }

    /// <summary>بستن برنامه، با گرفتن تأیید از کاربر.</summary>
    [RelayCommand]
    private void Exit()
    {
        var answer = System.Windows.MessageBox.Show(
            "از برنامه خارج می‌شوید؟ (یادآورهای ماهانه دیگر بررسی نمی‌شوند تا دفعهٔ بعد که برنامه را باز کنید.)",
            "خروج",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question,
            System.Windows.MessageBoxResult.No,
            System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);

        if (answer != System.Windows.MessageBoxResult.Yes) return;

        if (RequestExit is not null) RequestExit.Invoke();
        else System.Windows.Application.Current?.Shutdown();
    }
}
