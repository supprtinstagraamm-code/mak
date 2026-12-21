using System.Data;
using Microsoft.Data.Sqlite;

namespace CertificateAutomation.Infrastructure.Data;

/// <summary>سازنده اتصال پایگاه داده. تعویض SQLite با موتور دیگر فقط از همین‌جا انجام می‌شود.</summary>
public interface ISqliteConnectionFactory
{
    /// <summary>یک اتصال باز برمی‌گرداند. فراخوان مسئول Dispose است.</summary>
    IDbConnection Create();

    string DatabasePath { get; }
}

/// <inheritdoc />
public class SqliteConnectionFactory : ISqliteConnectionFactory
{
    private readonly string? _fixedPath;

    /// <param name="databasePath">
    /// اگر داده شود همیشه همان فایل باز می‌شود (برای کارهای داخلی مثل همگام‌سازی).
    /// اگر null باشد، مسیر در هر بار ساخت اتصال از روی حالت فعلی (مستقل / مشترک / اضطراری) تعیین می‌شود.
    /// </param>
    public SqliteConnectionFactory(string? databasePath = null) => _fixedPath = databasePath;

    public string DatabasePath => _fixedPath ?? DataLocation.CurrentDatabaseFile;

    public IDbConnection Create()
    {
        var path = DatabasePath;

        // حالت مستقل (یک سیستم، دیسک محلی): WAL سریع‌تر است.
        // پوشهٔ مشترک شبکه و کپی محلیِ آن: حالت DELETE، چون WAL روی درایو شبکه کار نمی‌کند
        // و کپی محلی هم با Backup API از روی نسخهٔ شبکه بازنویسی می‌شود.
        var useWal = _fixedPath is null
            ? DataLocation.Mode == DataMode.Standalone
            : string.Equals(Path.GetFullPath(path), Path.GetFullPath(AppPaths.LocalDatabaseFile), StringComparison.OrdinalIgnoreCase)
              && !DataLocation.IsSharedConfigured;

        // فقط دیتابیس محلی حالت مستقل اجازهٔ «ساخته شدن» دارد. اگر فایل مشترک یا کپی محلی
        // موقتاً پیدا نشود، به‌جای ساختن یک دیتابیس خالی (و شروع دوبارهٔ شماره‌ها از ۱) خطا می‌دهیم.
        var mayCreate = string.Equals(Path.GetFullPath(path), Path.GetFullPath(AppPaths.LocalDatabaseFile), StringComparison.OrdinalIgnoreCase);

        if (_fixedPath is null && DataLocation.Mode == DataMode.SharedOnline)
            return OpenSharedOrFallBack(path);

        return Open(path, useWal, readOnly: false, create: mayCreate);
    }

    /// <summary>
    /// حداکثر زمان باز کردن دیتابیس پوشهٔ مشترک. در شبکهٔ سالم کمتر از یک ثانیه طول می‌کشد؛
    /// اگر شبکه قطع شده باشد، ویندوز ممکن است ده‌ها ثانیه منتظر بماند و برنامه «هنگ» کند.
    /// </summary>
    private static readonly TimeSpan ShareOpenTimeout = TimeSpan.FromSeconds(6);

    /// <summary>
    /// باز کردن دیتابیس مشترک با سقف زمانی. اگر شبکه قطع باشد (خطا یا طول کشیدن)، همان لحظه به حالت
    /// قطع شبکه می‌رود و اتصال روی کپی محلی برمی‌گردد؛ برنامه منتظر بررسی دوره‌ای نمی‌ماند.
    /// </summary>
    private static IDbConnection OpenSharedOrFallBack(string sharedPath)
    {
        if (!DataLocation.ShareDown)
        {
            var task = Task.Run(() => Open(sharedPath, wal: false, readOnly: false, create: false));
            try
            {
                if (task.Wait(ShareOpenTimeout)) return task.Result;

                // دیر رسید: اگر بعداً باز شد، آزادش می‌کنیم.
                task.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); },
                    TaskScheduler.Default);
            }
            catch (AggregateException ex) when (IsShareUnavailable(ex.InnerException))
            {
                // پوشه یا فایل در دسترس نیست
            }

            DataLocation.ShareDown = true;
        }

        // اگر بررسی دوره‌ای همان لحظه کپی محلی را در دست دارد، چند بار کوتاه دوباره تلاش می‌شود.
        string? error = "سرویس اشتراک آماده نیست.";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (DataLocation.Mode == DataMode.Offline)
                return Open(DataLocation.ReplicaDatabaseFile, wal: false, readOnly: false, create: false);
            if (DataLocation.GoOfflineNow is null) break;
            error = DataLocation.GoOfflineNow();
            if (error is null && DataLocation.Mode == DataMode.Offline)
                return Open(DataLocation.ReplicaDatabaseFile, wal: false, readOnly: false, create: false);
            if (error is not null && error.Contains("کپی محلی از داده‌ها ندارد")) break;
            Thread.Sleep(700);
        }

        throw new SharedFolderUnavailableException(
            "ارتباط با پوشهٔ مشترک قطع است و برنامه در حال رفتن به «حالت قطع شبکه» است.\n" +
            "چند ثانیه دیگر دوباره تلاش کنید.\n\n" + error);
    }

    private static bool IsShareUnavailable(Exception? ex) => ex switch
    {
        // ۱۴ = CANTOPEN، ۱۰ = IOERR، ۲۶ = NOTADB (خواندن ناقص از شبکه)
        SqliteException se => se.SqliteErrorCode is 14 or 10 or 26,
        IOException or UnauthorizedAccessException => true,
        _ => false
    };

    /// <summary>باز کردن یک فایل مشخص با تنظیمات امن برنامه.</summary>
    public static SqliteConnection Open(string path, bool wal, bool readOnly = false, bool create = true)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : (create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite),
            Cache = SqliteCacheMode.Private,
            // بدون Pool: فایل بلافاصله پس از Dispose آزاد می‌شود. برای پوشهٔ شبکه و جایگزینی
            // کپی محلی ضروری است؛ برای برنامهٔ رومیزی تفاوت سرعت محسوسی ندارد.
            Pooling = false,
            ForeignKeys = true,
            // اگر پایگاه داده (مثلاً روی شبکه) قفل باشد، به‌جای خطای فوری منتظر می‌مانیم.
            DefaultTimeout = 20
        };

        var connection = new SqliteConnection(builder.ToString());
        connection.Open();

        using var pragma = connection.CreateCommand();
        pragma.CommandText = readOnly
            ? "PRAGMA busy_timeout = 20000;"
            : (wal
                ? "PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 20000; PRAGMA foreign_keys = ON;"
                : "PRAGMA journal_mode = DELETE; PRAGMA synchronous = FULL; PRAGMA busy_timeout = 20000; PRAGMA foreign_keys = ON;");
        pragma.ExecuteNonQuery();

        return connection;
    }
}

/// <summary>پوشهٔ مشترک در دسترس نیست و رفتن به حالت قطع شبکه هنوز ممکن نشده است.</summary>
public sealed class SharedFolderUnavailableException : IOException
{
    public SharedFolderUnavailableException(string message) : base(message) { }
}
