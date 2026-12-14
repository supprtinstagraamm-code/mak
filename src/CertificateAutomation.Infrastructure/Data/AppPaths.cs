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
    public static void ReloadConfig() { lock (ConfigLock) { _config = null; _configStamp = DateTime.MinValue; } }

    private static readonly object ConfigLock = new();
    private static DateTime _configStamp = DateTime.MinValue;
    private static long _configCheckedTicks;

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

    /// <summary>
    /// تنظیمات راه‌انداز. اگر پردازهٔ دیگری (مثلاً برنامهٔ اصلی هنگام اتصال به پوشهٔ مشترک) فایل را
    /// عوض کند، این پردازه هم حداکثر پس از یک ثانیه تنظیم جدید را می‌خواند.
    /// </summary>
    public static BootstrapConfig LoadConfig()
    {
        lock (ConfigLock)
        {
            var now = Environment.TickCount64;
            if (_config is not null && now - _configCheckedTicks < 1000) return _config;
            _configCheckedTicks = now;

            DateTime stamp;
            try { stamp = File.Exists(BootstrapFile) ? File.GetLastWriteTimeUtc(BootstrapFile) : DateTime.MinValue; }
            catch { stamp = _configStamp; }

            if (_config is not null && stamp == _configStamp) return _config;

            BootstrapConfig? loaded = null;
            var readOk = true;
            try
            {
                if (File.Exists(BootstrapFile))
                    loaded = JsonSerializer.Deserialize<BootstrapConfig>(File.ReadAllText(BootstrapFile));
            }
            catch
            {
                // فایل در حال نوشته شدن یا خراب است؛ تنظیم قبلی را نگه می‌داریم و دفعهٔ بعد دوباره می‌خوانیم.
                readOk = false;
            }

            if (!readOk && _config is not null) return _config;

            _config = loaded ?? new BootstrapConfig { DatabaseFolder = Path.Combine(Root, "Data") };
            if (string.IsNullOrWhiteSpace(_config.DatabaseFolder))
                _config.DatabaseFolder = Path.Combine(Root, "Data");
            _configStamp = readOk ? stamp : DateTime.MinValue;
            return _config;
        }
    }

    public static void SaveConfig(BootstrapConfig config)
    {
        Directory.CreateDirectory(Root);
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        // نوشتن اتمیک: پردازهٔ دیگر هرگز فایل نیمه‌نوشته نمی‌بیند.
        var tmp = BootstrapFile + ".tmp";
        File.WriteAllText(tmp, json);
        if (File.Exists(BootstrapFile)) File.Replace(tmp, BootstrapFile, null);
        else File.Move(tmp, BootstrapFile);
        lock (ConfigLock)
        {
            _config = config;
            _configStamp = File.GetLastWriteTimeUtc(BootstrapFile);
            _configCheckedTicks = Environment.TickCount64;
        }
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
