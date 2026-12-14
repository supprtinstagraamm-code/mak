using System.Text.Json;

namespace CertificateAutomation.Infrastructure.Data;

/// <summary>
/// مسیرهای برنامه. مسیر پایگاه داده خودش یک تنظیم است، بنابراین نمی‌تواند داخل پایگاه داده
/// نگهداری شود؛ برای همین در یک فایل کوچک bootstrap.json کنار برنامه ذخیره می‌شود.
/// همه مسیرها زیر %ProgramData% هستند تا کاربر بدون دسترسی Administrator هم بتواند بنویسد.
/// </summary>
public static class AppPaths
{
    private const string AppFolderName = "CertificateAutomation";

    /// <summary>پوشه ریشه داده‌های برنامه.</summary>
    /// (متغیر محیطی CERTAUTO_DATA_ROOT فقط برای آزمون خودکار است و در استفادهٔ عادی تنظیم نمی‌شود.)
    public static string Root { get; } =
        Environment.GetEnvironmentVariable("CERTAUTO_DATA_ROOT") is { Length: > 0 } overrideRoot
            ? overrideRoot
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppFolderName);

    public static string BootstrapFile => Path.Combine(Root, "bootstrap.json");
    public static string LogsFolder => Path.Combine(Root, "logs");
    public static string TempFolder => Path.Combine(Root, "temp");
    public static string DefaultTemplatesFolder => Path.Combine(Root, "Templates");
    public static string DefaultOutputFolder => Path.Combine(Root, "Output");
    public static string DefaultBackupFolder => Path.Combine(Root, "Backups");

    /// <summary>کتابخانهٔ فایل‌های «پذیرش نیروی جدید» — بسته به حالت (مستقل / مشترک / اضطراری).</summary>
    public static string OnboardingFilesFolder => DataLocation.CurrentOnboardingFolder;

    /// <summary>فایل اکسل سوابق «ثبت دستی شماره» — بسته به حالت (مستقل / مشترک / اضطراری).</summary>
    public static string ManualNumbersExcelFile => DataLocation.CurrentManualExcelFile;

    /// <summary>مسیرهای محلی حالت مستقل (رفتار قبلی برنامه).</summary>
    public static string LocalOnboardingFilesFolder => Path.Combine(Root, "OnboardingFiles");
    public static string LocalManualNumbersExcelFile => Path.Combine(Root, "ManualNumbers.xlsx");
    public static string LocalDatabaseFile => Path.Combine(LoadConfig().DatabaseFolder, "certdb.sqlite");

    /// <summary>تنظیمات مخصوص همین سیستم (چاپگر، جای ابزار شناور) که نباید بین سیستم‌ها مشترک باشد.</summary>
    public static string MachineSettingsFile => Path.Combine(Root, "machine-settings.json");

    private static BootstrapConfig? _config;

    /// <summary>مسیر کامل فایل پایگاه دادهٔ «فعلی» (محلی، مشترک یا کپی اضطراری).</summary>
    public static string DatabaseFile => DataLocation.CurrentDatabaseFile;

    /// <summary>بارگذاری دوبارهٔ bootstrap.json (مثلاً وقتی برنامهٔ دیگری آن را عوض کرده).</summary>
    public static void ReloadConfig() => _config = null;

    /// <summary>ساخت تمام پوشه‌های موردنیاز در اولین اجرا.</summary>
    public static void EnsureFolders()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsFolder);
        Directory.CreateDirectory(TempFolder);
        Directory.CreateDirectory(DefaultTemplatesFolder);
        Directory.CreateDirectory(DefaultOutputFolder);
        Directory.CreateDirectory(DefaultBackupFolder);
        Directory.CreateDirectory(LocalOnboardingFilesFolder);
        Directory.CreateDirectory(LoadConfig().DatabaseFolder);

        // در حالت مشترک/اضطراری پوشه‌های مربوط هم ساخته می‌شوند (اگر در دسترس باشند).
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DatabaseFile)!);
            Directory.CreateDirectory(OnboardingFilesFolder);
        }
        catch
        {
            // پوشهٔ شبکه در دسترس نیست؛ تصمیمش با بخش اتصال است.
        }
    }

    public static BootstrapConfig LoadConfig()
    {
        if (_config is not null) return _config;

        try
        {
            if (File.Exists(BootstrapFile))
            {
                var json = File.ReadAllText(BootstrapFile);
                _config = JsonSerializer.Deserialize<BootstrapConfig>(json);
            }
        }
        catch
        {
            // فایل خراب: به مقادیر پیش‌فرض برمی‌گردیم تا برنامه بالا بیاید.
            _config = null;
        }

        _config ??= new BootstrapConfig { DatabaseFolder = Path.Combine(Root, "Data") };
        return _config;
    }

    public static void SaveConfig(BootstrapConfig config)
    {
        Directory.CreateDirectory(Root);
        _config = config;
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(BootstrapFile, json);
    }
}

/// <summary>تنظیمات پایه که پیش از باز شدن پایگاه داده لازم‌اند.</summary>
public class BootstrapConfig
{
    public string DatabaseFolder { get; set; } = string.Empty;

    /// <summary>پوشهٔ مشترک شبکه (مثلاً \\PC1\Share\CertAuto). خالی = حالت مستقل.</summary>
    public string? SharedFolder { get; set; }

    /// <summary>شمارهٔ این سیستم در فهرست سیستم‌های پوشهٔ مشترک (۱، ۲، ۳ ...).</summary>
    public int? StationId { get; set; }

    /// <summary>شناسهٔ یکتای این سیستم (برای پیدا کردن ردیفش در جدول Stations).</summary>
    public string? StationKey { get; set; }

    /// <summary>نام نمایشی این سیستم.</summary>
    public string? StationName { get; set; }
}
