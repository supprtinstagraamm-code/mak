using System.Text.Json;

namespace CertificateAutomation.Infrastructure.Data;

/// <summary>حالت دسترسی برنامه به داده‌ها.</summary>
public enum DataMode
{
    /// <summary>همه‌چیز روی همین سیستم (رفتار قبلی برنامه).</summary>
    Standalone = 0,

    /// <summary>متصل به پوشهٔ مشترک شبکه؛ همهٔ سیستم‌ها روی یک دیتابیس کار می‌کنند.</summary>
    SharedOnline = 1,

    /// <summary>
    /// حالت اضطراری: پوشهٔ مشترک در دسترس نیست. برنامه روی کپی محلی (Replica) کار می‌کند و
    /// کارهای انجام‌شده پس از وصل شدن دوباره به‌صورت خودکار به پوشهٔ مشترک منتقل می‌شوند.
    /// </summary>
    Offline = 2
}

/// <summary>
/// تعیین می‌کند داده‌ها «الان» کجا هستند. قانون ساده و یکسان برای همهٔ پردازه‌ها
/// (برنامهٔ اصلی و ابزار شناور):
///   ● پوشهٔ مشترک تنظیم نشده      → Standalone
///   ● فایل «جلسهٔ اضطراری» وجود دارد → Offline (کار روی کپی محلی)
///   ● در غیر این صورت               → SharedOnline
/// چون حالت از روی وجود یک فایل محلی خوانده می‌شود، هر دو برنامه همیشه هم‌حالت‌اند.
/// </summary>
public static class DataLocation
{
    private static int _lastMode = -1;

    /// <summary>وقتی حالت عوض می‌شود (در هر رشته‌ای) صدا زده می‌شود.</summary>
    public static event Action<DataMode>? ModeChanged;

    public static BootstrapConfig Config => AppPaths.LoadConfig();

    public static bool IsSharedConfigured => !string.IsNullOrWhiteSpace(Config.SharedFolder);

    public static string? SharedFolder => IsSharedConfigured ? Config.SharedFolder!.Trim() : null;

    public static int? StationId => Config.StationId;

    /// <summary>
    /// مسیرهای داخل پوشهٔ مشترک در تنظیمات به‌صورت نسبی و با این نشانه ذخیره می‌شوند
    /// (مثلاً {shared}\Templates)، چون هر سیستم ممکن است پوشهٔ مشترک را با مسیر متفاوتی ببیند
    /// (مثلاً سیستم میزبان با D:\Share و بقیه با \\PC1\Share).
    /// </summary>
    public const string SharedToken = "{shared}";

    /// <summary>تبدیل نشانهٔ {shared} به مسیر پوشهٔ مشترک از دید همین سیستم.</summary>
    public static string Expand(string? value)
    {
        if (string.IsNullOrEmpty(value) || !value.StartsWith(SharedToken, StringComparison.OrdinalIgnoreCase))
            return value ?? string.Empty;
        var shared = SharedFolder;
        if (shared is null) return value;
        var rest = value.Substring(SharedToken.Length).TrimStart('\\', '/');
        return rest.Length == 0 ? shared : Path.Combine(shared, rest);
    }

    /// <summary>عکس Expand: مسیر داخل پوشهٔ مشترک را به شکل نسبی {shared}\... ذخیره می‌کند.</summary>
    public static string Collapse(string? value)
    {
        var shared = SharedFolder;
        if (string.IsNullOrEmpty(value) || shared is null) return value ?? string.Empty;
        var root = shared.TrimEnd('\\', '/');
        if (string.Equals(value.TrimEnd('\\', '/'), root, StringComparison.OrdinalIgnoreCase)) return SharedToken;
        if (value.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) || value.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
            return SharedToken + "\\" + value.Substring(root.Length + 1);
        return value;
    }

    public static DataMode Mode
    {
        get
        {
            var mode = !IsSharedConfigured
                ? DataMode.Standalone
                : File.Exists(SessionFile) ? DataMode.Offline : DataMode.SharedOnline;

            var previous = Interlocked.Exchange(ref _lastMode, (int)mode);
            if (previous != -1 && previous != (int)mode)
            {
                try { ModeChanged?.Invoke(mode); } catch { /* رویداد نباید دسترسی به داده را خراب کند */ }
            }

            return mode;
        }
    }

    public static bool IsOffline => Mode == DataMode.Offline;

    // ----------------------------------------------------------------- پوشهٔ مشترک

    private static string Shared(string sub) => Path.Combine(SharedFolder ?? string.Empty, sub);

    public static string SharedDataFolder => Shared("Data");
    public static string SharedDatabaseFile => Path.Combine(SharedDataFolder, "certdb.sqlite");
    public static string SharedTemplatesFolder => Shared("Templates");
    public static string SharedOnboardingFolder => Shared("OnboardingFiles");
    public static string SharedOutputFolder => Shared("Output");
    public static string SharedManualExcelFile => Shared("ManualNumbers.xlsx");

    // ----------------------------------------------------------------- کپی محلی و حالت اضطراری

    public static string ReplicaFolder => Path.Combine(AppPaths.Root, "Replica");
    public static string ReplicaDatabaseFile => Path.Combine(ReplicaFolder, "certdb.sqlite");
    public static string ReplicaTemplatesFolder => Path.Combine(ReplicaFolder, "Templates");
    public static string ReplicaOnboardingFolder => Path.Combine(ReplicaFolder, "OnboardingFiles");
    public static string ReplicaStateFile => Path.Combine(ReplicaFolder, "state.json");

    /// <summary>خروجی‌های ساخته‌شده در حالت اضطراری؛ پس از اتصال به پوشهٔ مشترک کپی می‌شوند.</summary>
    public static string OfflineOutputFolder => Path.Combine(AppPaths.Root, "OfflineOutput");
    public static string OfflineArchiveFolder => Path.Combine(AppPaths.Root, "OfflineOutput-Synced");
    public static string OfflineManualExcelFile => Path.Combine(AppPaths.Root, "ManualNumbers-Offline.xlsx");

    /// <summary>وجود این فایل یعنی «حالت اضطراری فعال است و کارهایی منتظر همگام‌سازی‌اند».</summary>
    public static string SessionFile => Path.Combine(AppPaths.Root, "offline-session.json");

    /// <summary>نسخه‌های روزانهٔ پشتیبان از دیتابیس مشترک روی همین سیستم.</summary>
    public static string SnapshotsFolder => Path.Combine(AppPaths.Root, "Backups", "SharedSnapshots");

    // ----------------------------------------------------------------- مسیرهای «فعلی»

    public static string CurrentDatabaseFile => Mode switch
    {
        DataMode.SharedOnline => SharedDatabaseFile,
        DataMode.Offline => ReplicaDatabaseFile,
        _ => AppPaths.LocalDatabaseFile
    };

    public static string CurrentOnboardingFolder => Mode switch
    {
        DataMode.SharedOnline => SharedOnboardingFolder,
        DataMode.Offline => ReplicaOnboardingFolder,
        _ => AppPaths.LocalOnboardingFilesFolder
    };

    public static string CurrentManualExcelFile => Mode switch
    {
        DataMode.SharedOnline => SharedManualExcelFile,
        DataMode.Offline => OfflineManualExcelFile,
        _ => AppPaths.LocalManualNumbersExcelFile
    };

    /// <summary>
    /// در حالت اضطراری، شمارهٔ سیستم برای ثبت در ستون Letters.OfflineStation؛ در غیر این صورت null.
    /// </summary>
    public static int? OfflineStationForInsert => Mode == DataMode.Offline ? StationId : null;

    /// <summary>
    /// آیا این اتصال روی کپی محلی (حالت اضطراری) باز شده است؟ تصمیم «شمارهٔ عادی یا پیش‌شماره‌دار»
    /// از روی خود اتصال گرفته می‌شود، نه حالت لحظه‌ای برنامه؛ چون اتصالی که کمی قبل از تغییر حالت
    /// باز شده باید با همان دیتابیسی که رویش باز است سازگار بماند.
    /// </summary>
    public static bool IsReplicaConnection(System.Data.IDbConnection db)
    {
        var source = (db as Microsoft.Data.Sqlite.SqliteConnection)?.DataSource;
        if (string.IsNullOrEmpty(source)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(source), Path.GetFullPath(ReplicaDatabaseFile), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>شمارهٔ سیستم برای ستون Letters.OfflineStation، بر اساس دیتابیسی که اتصال رویش باز است.</summary>
    public static int? OfflineStationFor(System.Data.IDbConnection db) => IsReplicaConnection(db) ? StationId : null;

    // ----------------------------------------------------------------- جلسهٔ اضطراری

    public static OfflineSession? ReadSession()
    {
        try
        {
            if (!File.Exists(SessionFile)) return null;
            return JsonSerializer.Deserialize<OfflineSession>(File.ReadAllText(SessionFile));
        }
        catch
        {
            return null;
        }
    }

    public static void WriteSession(OfflineSession session)
    {
        Directory.CreateDirectory(AppPaths.Root);
        var tmp = SessionFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(session, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(SessionFile)) File.Replace(tmp, SessionFile, null);
        else File.Move(tmp, SessionFile);
    }

    public static void DeleteSession()
    {
        if (File.Exists(SessionFile)) File.Delete(SessionFile);
    }

    /// <summary>نام قفل بین‌پردازه‌ای برای کارهای روی کپی محلی (همگام‌سازی، شروع جلسه، تازه‌سازی).</summary>
    public const string ReplicaMutexName = "Global\\CertificateAutomation_ReplicaLock";

    /// <summary>اجرای یک کار با قفل بین‌پردازه‌ای. اگر قفل در زمان مقرر گرفته نشد false برمی‌گرداند.</summary>
    /// <summary>
    /// باز کردن پوشهٔ مشترک همین الان شکست خورده یا بیش از حد طول کشیده (احتمالاً شبکه قطع شده است).
    /// تا بررسی دوره‌ای دوباره پوشه را در دسترس ببیند، هیچ اتصالی منتظر پوشهٔ مشترک نمی‌ماند.
    /// </summary>
    public static volatile bool ShareDown;

    /// <summary>
    /// رفتن فوری به حالت قطع شبکه (شروع جلسه روی کپی محلی) با انتظار کوتاه برای قفل.
    /// سرویس اشتراک آن را تنظیم می‌کند. خروجی: null یعنی الان در حالت قطع شبکه هستیم؛ وگرنه پیام خطا.
    /// </summary>
    public static Func<string?>? GoOfflineNow;

    public static bool WithReplicaLock(TimeSpan timeout, Action action)
    {
        using var mutex = new Mutex(false, ReplicaMutexName);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            // پردازهٔ قبلی بدون آزاد کردن قفل بسته شده؛ قفل حالا مال ماست.
            acquired = true;
        }

        if (!acquired) return false;
        try
        {
            action();
            return true;
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { /* ignore */ }
        }
    }

    /// <summary>آیا مسیر روی پوشهٔ شبکه (UNC یا درایو نگاشت‌شده) است؟ فقط برای پیام‌ها.</summary>
    public static bool LooksLikeNetworkPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root)) return false;
            return new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>اطلاعات جلسهٔ اضطراری (فایل offline-session.json).</summary>
public class OfflineSession
{
    /// <summary>شناسهٔ یکتای این دسته؛ برای اینکه همگام‌سازی هرگز دو بار اعمال نشود.</summary>
    public string BatchId { get; set; } = Guid.NewGuid().ToString("N");

    public int? StationId { get; set; }
    public string StartedAtUtc { get; set; } = DateTime.UtcNow.ToString("o");

    /// <summary>اگر کاربر دستی وارد حالت اضطراری شده، همگام‌سازی فقط با دستور خودش انجام می‌شود.</summary>
    public bool Manual { get; set; }

    /// <summary>بیشترین شناسهٔ هر جدول در لحظهٔ شروع؛ ردیف‌های بزرگ‌تر یعنی «ساخته‌شده در حالت اضطراری».</summary>
    public Dictionary<string, long> Watermarks { get; set; } = new(StringComparer.Ordinal);

    /// <summary>مرحلهٔ دیتابیس همگام‌سازی انجام شده (برای ادامهٔ امن پس از قطع در میانهٔ کار).</summary>
    public bool DatabaseApplied { get; set; }

    /// <summary>ثبت سطرهای اکسل ثبت‌های دستی انجام شده.</summary>
    public bool ExcelApplied { get; set; }
}
