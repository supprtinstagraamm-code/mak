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
        return Open(path, useWal, readOnly: false, create: mayCreate);
    }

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
