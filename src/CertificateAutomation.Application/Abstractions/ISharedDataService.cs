using CertificateAutomation.Domain.Common;

namespace CertificateAutomation.Application.Abstractions;

/// <summary>حالت دسترسی به داده‌ها، برای نمایش در رابط کاربری.</summary>
public enum SharingMode
{
    /// <summary>فقط همین سیستم (پوشهٔ مشترک تنظیم نشده).</summary>
    Standalone,

    /// <summary>متصل به پوشهٔ مشترک.</summary>
    Online,

    /// <summary>حالت اضطراری: پوشهٔ مشترک در دسترس نیست؛ کار روی کپی محلی ادامه دارد.</summary>
    Offline
}

/// <summary>وضعیت فعلی اشتراک داده.</summary>
public class SharingStatus
{
    public SharingMode Mode { get; set; }
    public string? SharedFolder { get; set; }
    public int? StationId { get; set; }
    public string? StationName { get; set; }

    /// <summary>تعداد نامه‌ها/سوابقی که در حالت اضطراری ثبت شده‌اند و منتظر انتقال‌اند.</summary>
    public int PendingCount { get; set; }

    /// <summary>کاربر دستی وارد حالت اضطراری شده است (همگام‌سازی فقط با دستور خودش).</summary>
    public bool IsManualOffline { get; set; }

    public string? LastSyncText { get; set; }
    public string? LastError { get; set; }

    /// <summary>پیش‌شمارهٔ این سیستم در حالت اضطراری، مثلاً 002.</summary>
    public string StationPrefix => StationId is int id ? id.ToString("000") : "—";
}

/// <summary>یکی از سیستم‌های متصل به پوشهٔ مشترک.</summary>
public class StationInfo
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? MachineName { get; set; }
    public string? LastSeenText { get; set; }
    public bool IsOnline { get; set; }
    public bool IsThisStation { get; set; }
    public string Prefix => Id.ToString("000");
}

/// <summary>نتیجهٔ آزمایش یک پوشهٔ شبکه.</summary>
public class FolderTestResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;

    /// <summary>در این پوشه قبلاً دادهٔ برنامه (دیتابیس مشترک) وجود دارد.</summary>
    public bool HasExistingData { get; set; }
}

/// <summary>گزارش یک همگام‌سازی پس از وصل شدن دوباره.</summary>
public class SyncReport
{
    public int LetterCount { get; set; }
    public int OnboardingCount { get; set; }
    public int PrintCount { get; set; }
    public int FileCount { get; set; }
    /// <summary>روزهای آمار غذای آشپزخانه که در حالت قطع شبکه ثبت یا اصلاح شده‌اند.</summary>
    public int KitchenDayCount { get; set; }

    /// <summary>حکم‌های مأموریت منتقل‌شده.</summary>
    public int MissionCount { get; set; }
    public List<string> Numbers { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// کار چند سیستم روی یک پوشهٔ مشترک شبکه + حالت اضطراری (قطع شبکه) و همگام‌سازی خودکار.
/// بدون نصب، بدون سرویس و بدون باز کردن پورت: فقط خواندن و نوشتن فایل در پوشهٔ مشترک.
/// </summary>
public interface ISharedDataService
{
    SharingStatus GetStatus();

    /// <summary>هر بار که وضعیت عوض می‌شود (از رشتهٔ پس‌زمینه).</summary>
    event EventHandler<SharingStatus>? StatusChanged;

    /// <summary>پس از هر همگام‌سازی موفق (از رشتهٔ پس‌زمینه).</summary>
    event EventHandler<SyncReport>? Synced;

    /// <summary>
    /// پیش از باز شدن دیتابیس در شروع برنامه صدا زده می‌شود و حالت را تعیین می‌کند
    /// (اگر پوشهٔ مشترک در دسترس نباشد و کپی محلی موجود باشد، حالت اضطراری شروع می‌شود).
    /// </summary>
    Result PrepareAtStartup();

    /// <summary>شروع بررسی دوره‌ای اتصال، تازه‌سازی کپی محلی و همگام‌سازی خودکار.</summary>
    void Start();

    Task<FolderTestResult> TestFolderAsync(string folder);

    /// <summary>اتصال این سیستم به پوشهٔ مشترک (در صورت نیاز انتقال داده‌های همین سیستم). پس از آن برنامه باید دوباره باز شود.</summary>
    Task<Result<string>> ConnectAsync(string folder, string stationName);

    /// <summary>قطع اتصال و برگشت به حالت مستقل (با کپی آخرین داده‌ها روی همین سیستم). پس از آن برنامه باید دوباره باز شود.</summary>
    Task<Result<string>> DisconnectAsync();

    /// <summary>تلاش فوری برای اتصال و انتقال کارهای حالت اضطراری.</summary>
    Task<Result<SyncReport>> SyncNowAsync();

    /// <summary>ورود دستی به حالت اضطراری (مثلاً وقتی شبکه خیلی کند یا ناپایدار است).</summary>
    Task<Result> EnterOfflineManuallyAsync();

    Task<IReadOnlyList<StationInfo>> GetStationsAsync();

    Task<Result> RenameStationAsync(string name);
}
