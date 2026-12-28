using System.Text.Json;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Infrastructure.Data;
using Dapper;
using Microsoft.Data.Sqlite;

namespace CertificateAutomation.Infrastructure.Sharing;

/// <summary>
/// نگه‌داری «کپی محلی» از داده‌های پوشهٔ مشترک، برای ادامهٔ کار در حالت اضطراری:
///   ● دیتابیس (با Backup API خود SQLite؛ کپی همیشه سالم و یکپارچه است)
///   ● قالب‌های Word و فایل‌های پذیرش نیروی جدید (آینه‌سازی)
///   ● یک نسخهٔ پشتیبان روزانه از دیتابیس مشترک روی همین سیستم (۱۴ روز اخیر)
/// و شروع «جلسهٔ اضطراری» با قفل‌گذاری تغییراتی که پس از اتصال قابل ادغام نیستند.
/// </summary>
internal static class ReplicaManager
{
    /// <summary>جدول‌هایی که ردیف‌های جدیدشان در حالت اضطراری ثبت و بعداً منتقل می‌شوند.</summary>
    public static readonly string[] TrackedTables =
        { "Letters", "PrintJobs", "OnboardingRecords", "AuditLog", "ReminderCompletions", "Missions" };

    /// <summary>جدول‌هایی که در حالت اضطراری فقط‌خواندنی‌اند (تغییرشان بعداً قابل ادغام نیست).</summary>
    private static readonly string[] LockedTables =
    {
        "Settings", "Employees", "ColumnMappings", "LetterTemplates", "TemplatePlaceholders",
        "NumberSequences", "AppUsers", "OnboardingGroups", "OnboardingFiles", "OnboardingGroupFiles",
        "Reminders", "Stations", "SyncBatches", "KitchenWorkshops", "MissionWorkshops"
    };

    /// <summary>
    /// جدول‌های آشپزخانه: در حالت اضطراری قابل ثبت و اصلاح‌اند و پس از اتصال با «تاریخ روز» ادغام می‌شوند.
    /// </summary>
    private static readonly string[] KitchenTables = { "KitchenDays", "KitchenCounts", "KitchenChanges" };

    public const string LockedMessage =
        "در حالت قطع شبکه (حالت اضطراری) این تغییر ممکن نیست. پس از برقراری ارتباط با پوشهٔ مشترک دوباره انجام دهید.";

    public const string FenceMessage =
        "ارتباط با پوشهٔ مشترک همین الان برقرار شد. لطفاً عملیات را دوباره انجام دهید.";

    private class ReplicaState
    {
        public string? DbStamp { get; set; }
        public string? DbRefreshedUtc { get; set; }
        public string? FilesMirroredUtc { get; set; }
    }

    private static ReplicaState LoadState()
    {
        try
        {
            if (File.Exists(DataLocation.ReplicaStateFile))
                return JsonSerializer.Deserialize<ReplicaState>(File.ReadAllText(DataLocation.ReplicaStateFile)) ?? new ReplicaState();
        }
        catch { /* ignore */ }
        return new ReplicaState();
    }

    private static void SaveState(ReplicaState state)
    {
        Directory.CreateDirectory(DataLocation.ReplicaFolder);
        File.WriteAllText(DataLocation.ReplicaStateFile, JsonSerializer.Serialize(state));
    }

    /// <summary>دفعهٔ بعد کپی محلی حتماً از نو ساخته شود.</summary>
    public static void MarkStale()
    {
        try
        {
            var state = LoadState();
            state.DbStamp = null;
            state.DbRefreshedUtc = null;
            SaveState(state);
        }
        catch { /* ignore */ }
    }

    public static bool ReplicaExists => File.Exists(DataLocation.ReplicaDatabaseFile);

    public static DateTime? LastRefreshUtc
    {
        get
        {
            var s = LoadState().DbRefreshedUtc;
            return DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null;
        }
    }

    /// <summary>
    /// تازه‌سازی کپی محلی از روی پوشهٔ مشترک. باید داخل قفل Replica و فقط وقتی جلسهٔ اضطراری
    /// وجود ندارد صدا زده شود. اگر دیتابیس مشترک از آخرین بار تغییری نکرده باشد، کپی تکرار نمی‌شود.
    /// </summary>
    public static void Refresh(bool force, IAppLogger logger)
    {
        if (File.Exists(DataLocation.SessionFile)) return;

        var state = LoadState();
        var info = new FileInfo(DataLocation.SharedDatabaseFile);
        if (!info.Exists) return;

        var stamp = $"{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        var refreshedLongAgo = !DateTime.TryParse(state.DbRefreshedUtc, null,
                                   System.Globalization.DateTimeStyles.RoundtripKind, out var last)
                               || DateTime.UtcNow - last > TimeSpan.FromMinutes(30);

        Directory.CreateDirectory(DataLocation.ReplicaFolder);

        string? templatesSource = null;

        if (force || !ReplicaExists || state.DbStamp != stamp || refreshedLongAgo)
        {
            using (var src = SqliteConnectionFactory.Open(DataLocation.SharedDatabaseFile, wal: false, create: false))
            {
                templatesSource = src.ExecuteScalar<string?>("SELECT Value FROM Settings WHERE Key = @k;",
                    new { k = SettingKeys.TemplatesFolder });

                using var dst = SqliteConnectionFactory.Open(DataLocation.ReplicaDatabaseFile, wal: false);
                src.BackupDatabase(dst);
            }

            state.DbStamp = stamp;
            state.DbRefreshedUtc = DateTime.UtcNow.ToString("o");
            logger.Debug("کپی محلی دیتابیس مشترک به‌روز شد.");

            TakeDailySnapshot(logger);
        }

        var filesDue = force || !DateTime.TryParse(state.FilesMirroredUtc, null,
                           System.Globalization.DateTimeStyles.RoundtripKind, out var lastFiles)
                       || DateTime.UtcNow - lastFiles > TimeSpan.FromMinutes(5);

        if (filesDue)
        {
            if (templatesSource is null)
            {
                using var src = SqliteConnectionFactory.Open(DataLocation.SharedDatabaseFile, wal: false, readOnly: true);
                templatesSource = src.ExecuteScalar<string?>("SELECT Value FROM Settings WHERE Key = @k;",
                    new { k = SettingKeys.TemplatesFolder });
            }

            templatesSource = DataLocation.Expand(templatesSource);
            var tplSrc = !string.IsNullOrWhiteSpace(templatesSource) && Directory.Exists(templatesSource)
                ? templatesSource!
                : DataLocation.SharedTemplatesFolder;

            FileTree.Mirror(tplSrc, DataLocation.ReplicaTemplatesFolder);
            FileTree.Mirror(DataLocation.SharedOnboardingFolder, DataLocation.ReplicaOnboardingFolder);
            state.FilesMirroredUtc = DateTime.UtcNow.ToString("o");
        }

        SaveState(state);
    }

    /// <summary>یک نسخهٔ پشتیبان در روز از دیتابیس مشترک روی همین سیستم؛ ۱۴ نسخهٔ آخر نگه داشته می‌شود.</summary>
    private static void TakeDailySnapshot(IAppLogger logger)
    {
        try
        {
            Directory.CreateDirectory(DataLocation.SnapshotsFolder);
            var today = Path.Combine(DataLocation.SnapshotsFolder, $"certdb-{DateTime.Now:yyyyMMdd}.sqlite");
            if (!File.Exists(today))
            {
                File.Copy(DataLocation.ReplicaDatabaseFile, today);
                logger.Info($"نسخهٔ پشتیبان روزانه از دیتابیس مشترک ذخیره شد: {today}");
            }

            foreach (var old in Directory.GetFiles(DataLocation.SnapshotsFolder, "certdb-*.sqlite")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(14))
            {
                try { File.Delete(old); } catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            logger.Warn($"ذخیرهٔ نسخهٔ پشتیبان روزانه ناموفق بود: {ex.Message}");
        }
    }

    /// <summary>
    /// شروع جلسهٔ اضطراری. باید داخل قفل Replica صدا زده شود.
    /// بیشترین شناسهٔ هر جدول ثبت می‌شود (هر ردیف جدیدتر یعنی «در حالت اضطراری ساخته شده») و
    /// تغییراتی که بعداً قابل ادغام نیستند، با Trigger روی کپی محلی ممنوع می‌شوند.
    /// </summary>
    public static string? BeginSession(bool manual, IAppLogger logger)
    {
        if (File.Exists(DataLocation.SessionFile)) return null;

        if (!ReplicaExists)
            return "هنوز هیچ کپی محلی از داده‌های پوشهٔ مشترک روی این سیستم ساخته نشده است؛ " +
                   "کار در حالت قطع شبکه ممکن نیست. لطفاً ارتباط با پوشهٔ مشترک را بررسی کنید.";

        var session = new OfflineSession
        {
            StationId = DataLocation.StationId,
            Manual = manual,
            StartedAtUtc = DateTime.UtcNow.ToString("o")
        };

        using (var db = SqliteConnectionFactory.Open(DataLocation.ReplicaDatabaseFile, wal: false, create: false))
        using (var tx = db.BeginTransaction())
        {
            // اگر کپی محلی پس از همگام‌سازی قبلی تازه نشده باشد (مثلاً شبکه دوباره بلافاصله قطع شده)،
            // حصار پایان جلسهٔ قبل هنوز رویش است؛ برداشته می‌شود تا کار ادامه پیدا کند. ردیف‌های جلسهٔ قبل
            // زیر Watermark جدید قرار می‌گیرند و دوباره منتقل نمی‌شوند.
            db.Execute(DropFenceTriggersSql(), transaction: tx);
            DbInitializer.EnsureMissionSchema(db, tx);

            foreach (var table in TrackedTables)
                session.Watermarks[table] = db.ExecuteScalar<long?>($"SELECT MAX(Id) FROM {table};", transaction: tx) ?? 0;

            db.Execute(GuardTriggersSql(session.Watermarks), transaction: tx);
            tx.Commit();
        }

        DataLocation.WriteSession(session);
        logger.Warn(manual
            ? "حالت اضطراری به‌صورت دستی شروع شد."
            : "پوشهٔ مشترک در دسترس نیست؛ حالت اضطراری شروع شد (کار روی کپی محلی).");
        return null;
    }

    private static string GuardTriggersSql(IReadOnlyDictionary<string, long> wm)
    {
        var sb = new System.Text.StringBuilder();
        var msg = LockedMessage.Replace("'", "''");

        foreach (var table in LockedTables)
        {
            foreach (var op in new[] { "INSERT", "UPDATE", "DELETE" })
            {
                sb.Append($@"
DROP TRIGGER IF EXISTS offline_guard_{table}_{op};
CREATE TRIGGER offline_guard_{table}_{op} BEFORE {op} ON {table}
BEGIN SELECT RAISE(ABORT, '{msg}'); END;");
            }
        }

        // نامه‌ها: حذف ممنوع؛ ویرایش نامه‌های قبلی فقط برای شمارندهٔ چاپ و مسیر PDF مجاز است.
        sb.Append($@"
DROP TRIGGER IF EXISTS offline_guard_Letters_DELETE;
CREATE TRIGGER offline_guard_Letters_DELETE BEFORE DELETE ON Letters
BEGIN SELECT RAISE(ABORT, '{msg}'); END;
DROP TRIGGER IF EXISTS offline_guard_Letters_UPDATE;
CREATE TRIGGER offline_guard_Letters_UPDATE BEFORE UPDATE ON Letters
WHEN OLD.Id <= {wm["Letters"]} AND (
     NEW.IsDeleted IS NOT OLD.IsDeleted OR NEW.LetterNumber IS NOT OLD.LetterNumber OR
     NEW.DataSnapshotJson IS NOT OLD.DataSnapshotJson OR NEW.Description IS NOT OLD.Description)
BEGIN SELECT RAISE(ABORT, '{msg}'); END;");

        foreach (var table in new[] { "PrintJobs", "OnboardingRecords" })
        {
            sb.Append($@"
DROP TRIGGER IF EXISTS offline_guard_{table}_UPDATE;
CREATE TRIGGER offline_guard_{table}_UPDATE BEFORE UPDATE ON {table}
WHEN OLD.Id <= {wm[table]} BEGIN SELECT RAISE(ABORT, '{msg}'); END;
DROP TRIGGER IF EXISTS offline_guard_{table}_DELETE;
CREATE TRIGGER offline_guard_{table}_DELETE BEFORE DELETE ON {table}
WHEN OLD.Id <= {wm[table]} BEGIN SELECT RAISE(ABORT, '{msg}'); END;");
        }

        // برداشتن تیک یادآورهای قبلی (حذف ردیف تکمیل) بعداً قابل ادغام نیست.
        sb.Append($@"
DROP TRIGGER IF EXISTS offline_guard_ReminderCompletions_DELETE;
CREATE TRIGGER offline_guard_ReminderCompletions_DELETE BEFORE DELETE ON ReminderCompletions
WHEN OLD.Id <= {wm["ReminderCompletions"]} BEGIN SELECT RAISE(ABORT, '{msg}'); END;");

        return sb.ToString();
    }

    /// <summary>
    /// «حصار» پایان جلسه: پس از انتقال داده‌ها، هر نوشتن دیرهنگام روی کپی محلی رد می‌شود
    /// تا هیچ چیزی در فاصلهٔ بین همگام‌سازی و تازه‌سازی کپی محلی گم نشود.
    /// </summary>
    public static string FenceTriggersSql()
    {
        var sb = new System.Text.StringBuilder();
        var msg = FenceMessage.Replace("'", "''");
        foreach (var table in TrackedTables.Concat(new[] { "ReminderNotifications", "OfflineSequences" }))
        {
            sb.Append($@"
DROP TRIGGER IF EXISTS offline_fence_{table};
CREATE TRIGGER offline_fence_{table} BEFORE INSERT ON {table}
BEGIN SELECT RAISE(ABORT, '{msg}'); END;");
        }
        foreach (var table in KitchenTables)
        {
            foreach (var op in new[] { "INSERT", "UPDATE", "DELETE" })
            {
                sb.Append($@"
DROP TRIGGER IF EXISTS offline_fence_{table}_{op};
CREATE TRIGGER offline_fence_{table}_{op} BEFORE {op} ON {table}
BEGIN SELECT RAISE(ABORT, '{msg}'); END;");
            }
        }
        return sb.ToString();
    }

    public static string DropFenceTriggersSql() => string.Concat(
        TrackedTables.Concat(new[] { "ReminderNotifications", "OfflineSequences" })
            .Select(t => $"DROP TRIGGER IF EXISTS offline_fence_{t};\n")
            .Concat(KitchenTables.SelectMany(t => new[] { "INSERT", "UPDATE", "DELETE" }
                .Select(op => $"DROP TRIGGER IF EXISTS offline_fence_{t}_{op};\n"))));

    /// <summary>تعداد ردیف‌های ثبت‌شده در حالت اضطراری (برای نمایش «در انتظار همگام‌سازی»).</summary>
    public static int CountPending(OfflineSession session)
    {
        try
        {
            using var db = SqliteConnectionFactory.Open(DataLocation.ReplicaDatabaseFile, wal: false, readOnly: true);
            var letters = db.ExecuteScalar<long>("SELECT COUNT(*) FROM Letters WHERE Id > @w;",
                new { w = session.Watermarks.TryGetValue("Letters", out var a) ? a : 0 });
            var onboarding = db.ExecuteScalar<long>("SELECT COUNT(*) FROM OnboardingRecords WHERE Id > @w;",
                new { w = session.Watermarks.TryGetValue("OnboardingRecords", out var b) ? b : 0 });
            var kitchen = db.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='KitchenDays';") > 0
                ? db.ExecuteScalar<long>("SELECT COUNT(*) FROM KitchenDays WHERE UpdatedAtUtc >= @s;", new { s = session.StartedAtUtc })
                : 0;
            return (int)(letters + onboarding + kitchen);
        }
        catch
        {
            return 0;
        }
    }
}
