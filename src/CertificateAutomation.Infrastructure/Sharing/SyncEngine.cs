using System.Text.Json;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Infrastructure.Data;
using Dapper;
using Microsoft.Data.Sqlite;

namespace CertificateAutomation.Infrastructure.Sharing;

/// <summary>
/// انتقال کارهای حالت اضطراری به پوشهٔ مشترک پس از وصل شدن دوباره.
///
/// تضمین‌ها:
///   ● اتمیک: همهٔ ردیف‌ها در یک تراکنش روی دیتابیس مشترک ثبت می‌شوند؛ یا همه یا هیچ.
///   ● بدون تکرار: شناسهٔ دسته (BatchId) در جدول SyncBatches همان تراکنش ثبت می‌شود؛
///     اگر برق یا شبکه وسط کار قطع شود و دوباره اجرا شود، دسته دو بار ثبت نمی‌شود.
///   ● شماره‌ها دست نمی‌خورند: نامه‌های حالت اضطراری با همان شمارهٔ چاپ‌شده (با پیش‌شمارهٔ سیستم) ثبت می‌شوند
///     و شمارهٔ عادی سیستم‌های دیگر هم هیچ تغییری نمی‌کند.
///   ● خروجی‌ها (Word/PDF و پوشه‌های پذیرش) پیش از ثبت دیتابیس به پوشهٔ خروجی مشترک کپی می‌شوند.
/// </summary>
internal static class SyncEngine
{
    private class PendingExcelEntry
    {
        public string JalaliDate { get; set; } = string.Empty;
        public string Time { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
        public int Year { get; set; }
        public int Serial { get; set; }
        public string Description { get; set; } = string.Empty;
    }

    private static string PendingExcelFile => Path.Combine(AppPaths.Root, "offline-excel-pending.json");

    /// <summary>
    /// اجرای همگام‌سازی. باید داخل قفل Replica صدا زده شود و پوشهٔ مشترک در دسترس باشد.
    /// </summary>
    public static SyncReport Run(OfflineSession session, Func<string, Microsoft.Data.Sqlite.SqliteConnection> openShared,
        Action ensureSharedSchema, IAppLogger logger)
    {
        var report = new SyncReport();

        // ۰) اسکیمای دیتابیس مشترک با نسخهٔ همین برنامه هماهنگ باشد.
        ensureSharedSchema();

        string sharedOutput;
        using (var probe = openShared(DataLocation.SharedDatabaseFile))
        {
            var configured = DataLocation.Expand(probe.ExecuteScalar<string?>("SELECT Value FROM Settings WHERE Key = @k;",
                new { k = SettingKeys.OutputFolder }));
            sharedOutput = configured.Length > 0 && !IsUnderOfflineFolder(configured)
                ? configured
                : DataLocation.SharedOutputFolder;
        }

        // ۱) خروجی‌ها اول کپی می‌شوند (تکرارش بی‌خطر است) تا مسیرهای ثبت‌شده در دیتابیس واقعاً فایل داشته باشند.
        report.FileCount = FileTree.CopyNewer(DataLocation.OfflineOutputFolder, sharedOutput);

        string Rewrite(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !IsUnderOfflineFolder(path)) return path ?? string.Empty;
            var rel = Path.GetRelativePath(DataLocation.OfflineOutputFolder, path);
            return Path.Combine(sharedOutput, rel);
        }

        var excelEntries = new List<PendingExcelEntry>();

        // ۲) کپی محلی قفل می‌شود (BEGIN IMMEDIATE) تا تا پایان کار هیچ نوشتن جدیدی روی آن انجام نشود.
        using (var rep = SqliteConnectionFactory.Open(DataLocation.ReplicaDatabaseFile, wal: false, create: false))
        using (var repTx = rep.BeginTransaction())
        {
            // کپی دوباره پس از قفل: فایلی که بین کپی اول و قفل ساخته شده هم حتماً منتقل شود.
            report.FileCount += FileTree.CopyNewer(DataLocation.OfflineOutputFolder, sharedOutput);

            if (!session.DatabaseApplied)
            {
                using var sh = openShared(DataLocation.SharedDatabaseFile);
                using var shTx = sh.BeginTransaction();

                var already = sh.ExecuteScalar<long>("SELECT COUNT(*) FROM SyncBatches WHERE BatchId = @b;",
                    new { b = session.BatchId }, shTx) > 0;

                if (!already)
                {
                    Apply(rep, repTx, sh, shTx, session, Rewrite, report, excelEntries);

                    sh.Execute(@"
INSERT INTO SyncBatches (BatchId, StationId, AppliedAtUtc, LetterCount, Details)
VALUES (@b, @s, @now, @c, @d);",
                        new
                        {
                            b = session.BatchId,
                            s = session.StationId,
                            now = DateTime.UtcNow.ToString("o"),
                            c = report.LetterCount,
                            d = JsonSerializer.Serialize(report.Numbers)
                        }, shTx);
                }
                else
                {
                    logger.Info($"دستهٔ {session.BatchId} قبلاً ثبت شده بود؛ تکرار نشد.");
                }

                // سطرهای اکسل ثبت‌های دستی پیش از Commit روی دیسک ذخیره می‌شوند (ادغام با سطرهای قبلی و
                // بدون تکرار)، تا اگر برنامه درست بعد از Commit بسته شود هم گم نشوند.
                if (excelEntries.Count > 0)
                    MergePendingExcel(excelEntries);

                shTx.Commit();

                session.DatabaseApplied = true;
                DataLocation.WriteSession(session);
            }

            // ۳) حصار: هر نوشتن دیرهنگام روی کپی محلی رد می‌شود؛ سپس جلسه بسته می‌شود.
            rep.Execute(ReplicaManager.FenceTriggersSql(), transaction: repTx);
            DataLocation.DeleteSession();
            repTx.Commit();
        }

        // ۴) نسخهٔ ایمنی خروجی‌های حالت اضطراری روی همین سیستم بایگانی می‌شود.
        var batchName = $"{DateTime.Now:yyyyMMdd-HHmm}_{session.BatchId[..8]}";
        try
        {
            FileTree.MoveContents(DataLocation.OfflineOutputFolder, DataLocation.OfflineArchiveFolder, batchName);
            if (File.Exists(DataLocation.OfflineManualExcelFile))
                File.Move(DataLocation.OfflineManualExcelFile,
                    Path.Combine(DataLocation.OfflineArchiveFolder, batchName + "_ManualNumbers.xlsx"), overwrite: true);
        }
        catch (Exception ex)
        {
            logger.Warn($"بایگانی خروجی‌های حالت اضطراری ناموفق بود (اثری بر داده‌ها ندارد): {ex.Message}");
        }

        logger.Info($"همگام‌سازی حالت اضطراری انجام شد: {report.LetterCount} نامه، {report.OnboardingCount} پذیرش، {report.FileCount} فایل.");
        return report;
    }

    private static bool IsUnderOfflineFolder(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var root = Path.GetFullPath(DataLocation.OfflineOutputFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private sealed class KitchenDayRow
    {
        public long Id { get; set; }
        public string Day { get; set; } = string.Empty;
        public string Note { get; set; } = string.Empty;
        public long ExtrasMask { get; set; }
        public long PrintCount { get; set; }
        public string? LastPrintedAt { get; set; }
        public long EditedAfterPrint { get; set; }
        public string UpdatedAtUtc { get; set; } = string.Empty;
        public string? UpdatedBy { get; set; }
    }

    private static void MergeKitchen(SqliteConnection rep, SqliteTransaction repTx, SqliteConnection sh, SqliteTransaction shTx,
        OfflineSession session, SyncReport report)
    {
        var hasTable = rep.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='KitchenDays';", transaction: repTx) > 0;
        if (!hasTable) return;

        var since = session.StartedAtUtc;
        foreach (var d in rep.Query<KitchenDayRow>("SELECT * FROM KitchenDays WHERE UpdatedAtUtc >= @since ORDER BY Day;", new { since }, repTx).ToList())
        {
            var shared = sh.QueryFirstOrDefault<KitchenDayRow>("SELECT * FROM KitchenDays WHERE Day = @day;", new { day = d.Day }, shTx);
            var fa = CertificateAutomation.Domain.Common.PersianDate.ToPersianDigits(d.Day);

            if (shared is not null && string.CompareOrdinal(shared.UpdatedAtUtc, since) >= 0)
            {
                if (string.CompareOrdinal(shared.UpdatedAtUtc, d.UpdatedAtUtc) > 0)
                {
                    report.Warnings.Add($"آمار غذای {fa} در زمان قطع شبکه روی سیستم دیگری هم تغییر کرده بود؛ نسخهٔ جدیدتر (سیستم دیگر) نگه داشته شد.");
                    continue;
                }
                report.Warnings.Add($"آمار غذای {fa} در زمان قطع شبکه روی سیستم دیگری هم تغییر کرده بود؛ نسخهٔ جدیدتر (همین سیستم) نگه داشته شد.");
            }

            long dayId;
            if (shared is null)
            {
                dayId = sh.ExecuteScalar<long>(@"
INSERT INTO KitchenDays (Day, Note, ExtrasMask, PrintCount, LastPrintedAt, EditedAfterPrint, UpdatedAtUtc, UpdatedBy)
VALUES (@Day, @Note, @ExtrasMask, @PrintCount, @LastPrintedAt, @EditedAfterPrint, @UpdatedAtUtc, @UpdatedBy);
SELECT last_insert_rowid();", d, shTx);
            }
            else
            {
                dayId = shared.Id;
                sh.Execute(@"
UPDATE KitchenDays SET Note = @Note, ExtrasMask = @ExtrasMask, PrintCount = MAX(PrintCount, @PrintCount),
       LastPrintedAt = COALESCE(@LastPrintedAt, LastPrintedAt), EditedAfterPrint = @EditedAfterPrint,
       UpdatedAtUtc = @UpdatedAtUtc, UpdatedBy = @UpdatedBy
WHERE Id = @SharedId;",
                    new { d.Note, d.ExtrasMask, d.PrintCount, d.LastPrintedAt, d.EditedAfterPrint, d.UpdatedAtUtc, d.UpdatedBy, SharedId = shared.Id }, shTx);
                sh.Execute("DELETE FROM KitchenCounts WHERE DayId = @dayId;", new { dayId }, shTx);
            }

            foreach (var c in rep.Query<(long WorkshopId, string WorkshopName, long SortOrder, long Breakfast, long Lunch, long Dinner)>(
                         "SELECT WorkshopId, WorkshopName, SortOrder, Breakfast, Lunch, Dinner FROM KitchenCounts WHERE DayId = @id;",
                         new { id = d.Id }, repTx))
            {
                sh.Execute(@"
INSERT INTO KitchenCounts (DayId, WorkshopId, WorkshopName, SortOrder, Breakfast, Lunch, Dinner)
VALUES (@dayId, @w, @n, @o, @b, @l, @dn);",
                    new { dayId, w = c.WorkshopId, n = c.WorkshopName, o = c.SortOrder, b = c.Breakfast, l = c.Lunch, dn = c.Dinner }, shTx);
            }

            report.KitchenDayCount++;
        }

        foreach (var ch in rep.Query<(string Day, string WorkshopName, string OldValues, string NewValues, string ChangedAtUtc, string? ChangedBy)>(
                     "SELECT Day, WorkshopName, OldValues, NewValues, ChangedAtUtc, ChangedBy FROM KitchenChanges WHERE ChangedAtUtc >= @since ORDER BY Id;",
                     new { since }, repTx))
        {
            sh.Execute(@"
INSERT INTO KitchenChanges (Day, WorkshopName, OldValues, NewValues, ChangedAtUtc, ChangedBy)
VALUES (@Day, @WorkshopName, @OldValues, @NewValues, @ChangedAtUtc, @ChangedBy);",
                new { ch.Day, ch.WorkshopName, ch.OldValues, ch.NewValues, ch.ChangedAtUtc, ch.ChangedBy }, shTx);
        }
    }

    private static void Apply(SqliteConnection rep, SqliteTransaction repTx, SqliteConnection sh, SqliteTransaction shTx,
        OfflineSession session, Func<string?, string> rewrite, SyncReport report, List<PendingExcelEntry> excel)
    {
        long W(string table) => session.Watermarks.TryGetValue(table, out var v) ? v : 0;

        HashSet<string> Cols(string table) =>
            new(sh.Query<string>("SELECT name FROM pragma_table_info(@t);", new { t = table }, shTx), StringComparer.OrdinalIgnoreCase);

        bool Exists(string table, object? id) =>
            id is not null && sh.ExecuteScalar<long>($"SELECT COUNT(*) FROM {table} WHERE Id = @id;", new { id }, shTx) > 0;

        // ---- نامه‌ها
        var letterMap = new Dictionary<long, long>();
        var letterCols = Cols("Letters");
        foreach (IDictionary<string, object?> row in rep.Query($"SELECT * FROM Letters WHERE Id > {W("Letters")} ORDER BY Id;", transaction: repTx))
        {
            var oldId = Convert.ToInt64(row["Id"]);
            var values = new Dictionary<string, object?>(row, StringComparer.OrdinalIgnoreCase);
            values.Remove("Id");

            if (!Exists("Employees", values.GetValueOrDefault("EmployeeId"))) values["EmployeeId"] = null;
            if (!Exists("LetterTemplates", values.GetValueOrDefault("TemplateId"))) values["TemplateId"] = null;
            values["ArchivePdfPath"] = NullIfEmpty(rewrite(values.GetValueOrDefault("ArchivePdfPath") as string));

            // لایهٔ اطمینان: شماره‌ها با پیش‌شمارهٔ سیستم هرگز نباید تکراری باشند؛ اگر به هر دلیلی بود،
            // نامه گم نمی‌شود و با یک پسوند ثبت و در گزارش اعلام می‌شود.
            var number = Convert.ToString(values["LetterNumber"]) ?? string.Empty;
            if (sh.ExecuteScalar<long>("SELECT COUNT(*) FROM Letters WHERE LetterNumber = @n;", new { n = number }, shTx) > 0)
            {
                var renamed = number + "-R" + oldId;
                report.Warnings.Add($"شمارهٔ {number} در پوشهٔ مشترک وجود داشت؛ با شمارهٔ {renamed} ثبت شد.");
                values["LetterNumber"] = number = renamed;
            }

            var year = Convert.ToInt64(values["JalaliYear"]);
            var serial = Convert.ToInt64(values["Serial"]);
            if (sh.ExecuteScalar<long>("SELECT COUNT(*) FROM Letters WHERE JalaliYear = @y AND Serial = @s;",
                    new { y = year, s = serial }, shTx) > 0)
            {
                values["Serial"] = Math.Min(-1, sh.ExecuteScalar<long>(
                    "SELECT MIN(Serial) FROM Letters WHERE JalaliYear = @y;", new { y = year }, shTx) - 1);
            }

            letterMap[oldId] = Insert(sh, shTx, "Letters", values, letterCols);
            report.LetterCount++;
            report.Numbers.Add(number);

            if (Convert.ToInt64(values.GetValueOrDefault("IsManualEntry") ?? 0L) == 1)
            {
                excel.Add(new PendingExcelEntry
                {
                    JalaliDate = Convert.ToString(values["JalaliDate"]) ?? string.Empty,
                    Time = Convert.ToString(values["IssuedTime"]) ?? string.Empty,
                    Number = number,
                    Year = (int)year,
                    Serial = Services.NumberGenerator.DisplaySerial((int)serial),
                    Description = Convert.ToString(values.GetValueOrDefault("Description")) ?? string.Empty
                });
            }
        }

        // مسیر PDF نامه‌های قدیمی‌تر که در حالت اضطراری خروجی گرفته‌اند
        // نامه‌های قدیمی‌تر با «شماره» پیدا می‌شوند، نه شناسه؛ چون اگر کپی محلی پس از همگام‌سازی قبلی
        // تازه نشده باشد، شناسه‌های آن با پوشهٔ مشترک یکی نیست.
        long? SharedLetterIdFor(long replicaId)
        {
            var number = rep.ExecuteScalar<string?>("SELECT LetterNumber FROM Letters WHERE Id = @id;", new { id = replicaId }, repTx);
            if (string.IsNullOrEmpty(number)) return null;
            return sh.ExecuteScalar<long?>("SELECT Id FROM Letters WHERE LetterNumber = @n ORDER BY Id LIMIT 1;", new { n = number }, shTx);
        }

        foreach (var row in rep.Query<(long Id, string Path)>(
                     $"SELECT Id, ArchivePdfPath FROM Letters WHERE Id <= {W("Letters")} AND ArchivePdfPath IS NOT NULL;", transaction: repTx))
        {
            if (!IsUnderOfflineFolder(row.Path)) continue;
            if (SharedLetterIdFor(row.Id) is not long target) continue;
            sh.Execute("UPDATE Letters SET ArchivePdfPath = @p WHERE Id = @id;", new { p = rewrite(row.Path), id = target }, shTx);
        }

        // ---- سوابق چاپ
        var printCols = Cols("PrintJobs");
        foreach (IDictionary<string, object?> row in rep.Query($"SELECT * FROM PrintJobs WHERE Id > {W("PrintJobs")} ORDER BY Id;", transaction: repTx))
        {
            var values = new Dictionary<string, object?>(row, StringComparer.OrdinalIgnoreCase);
            values.Remove("Id");

            var letterId = Convert.ToInt64(values["LetterId"]);
            var isNewLetter = letterMap.TryGetValue(letterId, out var mapped);
            if (isNewLetter) values["LetterId"] = mapped;
            else if (SharedLetterIdFor(letterId) is long target) values["LetterId"] = letterId = target;
            else continue;

            Insert(sh, shTx, "PrintJobs", values, printCols);
            report.PrintCount++;

            // شمارندهٔ چاپ نامه‌های جدید همراه خود ردیف نامه آمده؛ برای نامه‌های قدیمی‌تر اینجا اضافه می‌شود.
            if (!isNewLetter && string.Equals(Convert.ToString(values["Status"]), "Success", StringComparison.Ordinal))
            {
                sh.Execute("UPDATE Letters SET PrintCount = PrintCount + 1, LastPrintedAt = @t WHERE Id = @id;",
                    new { t = values["PrintedAt"], id = letterId }, shTx);
            }
        }

        // ---- آشپزخانه: روزهایی که در حالت قطع شبکه ثبت یا اصلاح شده‌اند، با «تاریخ» ادغام می‌شوند.
        // اگر همان روز در این فاصله روی سیستم دیگری هم تغییر کرده باشد، تغییر جدیدتر می‌ماند و هشدار داده می‌شود.
        MergeKitchen(rep, repTx, sh, shTx, session, report);

        // ---- سوابق پذیرش نیروی جدید
        var onboardingMap = new Dictionary<long, long>();
        var onbCols = Cols("OnboardingRecords");
        foreach (IDictionary<string, object?> row in rep.Query($"SELECT * FROM OnboardingRecords WHERE Id > {W("OnboardingRecords")} ORDER BY Id;", transaction: repTx))
        {
            var oldId = Convert.ToInt64(row["Id"]);
            var values = new Dictionary<string, object?>(row, StringComparer.OrdinalIgnoreCase);
            values.Remove("Id");
            values["OutputFolder"] = NullIfEmpty(rewrite(values.GetValueOrDefault("OutputFolder") as string));
            if (!Exists("OnboardingGroups", values.GetValueOrDefault("GroupId"))) values["GroupId"] = null;

            onboardingMap[oldId] = Insert(sh, shTx, "OnboardingRecords", values, onbCols);
            report.OnboardingCount++;
        }

        // ---- حکم‌های مأموریت (شناسهٔ نامه به شناسهٔ پوشهٔ مشترک و مسیر فایل به خروجی مشترک برگردانده می‌شود)
        if (sh.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Missions';", transaction: shTx) > 0)
        {
            var missionCols = Cols("Missions");
            foreach (IDictionary<string, object?> row in rep.Query($"SELECT * FROM Missions WHERE Id > {W("Missions")} ORDER BY Id;", transaction: repTx))
            {
                var values = new Dictionary<string, object?>(row, StringComparer.OrdinalIgnoreCase);
                values.Remove("Id");
                if (values.GetValueOrDefault("LetterId") is { } lid)
                {
                    var id = Convert.ToInt64(lid);
                    values["LetterId"] = letterMap.TryGetValue(id, out var nl) ? nl : SharedLetterIdFor(id);
                }
                values["DocPath"] = NullIfEmpty(rewrite(values.GetValueOrDefault("DocPath") as string));
                Insert(sh, shTx, "Missions", values, missionCols);
                report.MissionCount++;
            }
        }

        // ---- گزارش فعالیت‌ها
        var auditCols = Cols("AuditLog");
        foreach (IDictionary<string, object?> row in rep.Query($"SELECT * FROM AuditLog WHERE Id > {W("AuditLog")} ORDER BY Id;", transaction: repTx))
        {
            var values = new Dictionary<string, object?>(row, StringComparer.OrdinalIgnoreCase);
            values.Remove("Id");

            if (values.GetValueOrDefault("EntityId") is { } eid)
            {
                var id = Convert.ToInt64(eid);
                var entity = Convert.ToString(values.GetValueOrDefault("EntityType"));
                if (entity == "Letter" && letterMap.TryGetValue(id, out var nl)) values["EntityId"] = nl;
                else if (entity == "Letter") values["EntityId"] = SharedLetterIdFor(id);
                else if (entity == "Onboarding" && onboardingMap.TryGetValue(id, out var no)) values["EntityId"] = no;
            }

            values["Details"] = (Convert.ToString(values.GetValueOrDefault("Details")) ?? string.Empty) +
                                $" [ثبت‌شده در حالت قطع شبکه — سیستم {session.StationId:000}]";
            Insert(sh, shTx, "AuditLog", values, auditCols);
        }

        // ---- یادآورها (فقط «انجام شد» و «اعلان شد»؛ تکراری‌ها نادیده گرفته می‌شوند)
        foreach (var row in rep.Query<(long ReminderId, string YearMonth, string CompletedAt, string? CompletedBy)>(
                     $"SELECT ReminderId, YearMonth, CompletedAt, CompletedBy FROM ReminderCompletions WHERE Id > {W("ReminderCompletions")};",
                     transaction: repTx))
        {
            if (!Exists("Reminders", row.ReminderId)) continue;
            sh.Execute(@"INSERT OR IGNORE INTO ReminderCompletions (ReminderId, YearMonth, CompletedAt, CompletedBy)
VALUES (@ReminderId, @YearMonth, @CompletedAt, @CompletedBy);",
                new { row.ReminderId, row.YearMonth, row.CompletedAt, row.CompletedBy }, shTx);
        }

        foreach (var row in rep.Query<(long ReminderId, string YearMonth, string NotifiedAt)>(
                     "SELECT ReminderId, YearMonth, NotifiedAt FROM ReminderNotifications WHERE NotifiedAt >= @s;",
                     new { s = session.StartedAtUtc }, repTx))
        {
            if (!Exists("Reminders", row.ReminderId)) continue;
            sh.Execute(@"INSERT OR IGNORE INTO ReminderNotifications (ReminderId, YearMonth, NotifiedAt)
VALUES (@ReminderId, @YearMonth, @NotifiedAt);",
                new { row.ReminderId, row.YearMonth, row.NotifiedAt }, shTx);
        }

        // ---- شمارندهٔ حالت اضطراری این سیستم (تا دفعهٔ بعد از ادامه‌اش شروع شود)
        foreach (var row in rep.Query<(long StationId, long JalaliYear, long LastSerial)>(
                     "SELECT StationId, JalaliYear, LastSerial FROM OfflineSequences;", transaction: repTx))
        {
            sh.Execute(@"
INSERT INTO OfflineSequences (StationId, JalaliYear, LastSerial) VALUES (@StationId, @JalaliYear, @LastSerial)
ON CONFLICT(StationId, JalaliYear) DO UPDATE SET LastSerial = MAX(LastSerial, excluded.LastSerial);",
                new { row.StationId, row.JalaliYear, row.LastSerial }, shTx);
        }
    }

    private static object? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static long Insert(SqliteConnection db, SqliteTransaction tx, string table,
        IDictionary<string, object?> values, HashSet<string> targetColumns)
    {
        var cols = values.Keys.Where(targetColumns.Contains).ToList();
        var p = new DynamicParameters();
        var names = new List<string>();
        for (var i = 0; i < cols.Count; i++)
        {
            var pn = "p" + i;
            names.Add("@" + pn);
            p.Add(pn, values[cols[i]]);
        }

        db.Execute($"INSERT INTO {table} ({string.Join(", ", cols)}) VALUES ({string.Join(", ", names)});", p, tx);
        return db.ExecuteScalar<long>("SELECT last_insert_rowid();", transaction: tx);
    }

    private static List<PendingExcelEntry> ReadPendingExcel()
    {
        try
        {
            return File.Exists(PendingExcelFile)
                ? JsonSerializer.Deserialize<List<PendingExcelEntry>>(File.ReadAllText(PendingExcelFile)) ?? new List<PendingExcelEntry>()
                : new List<PendingExcelEntry>();
        }
        catch
        {
            return new List<PendingExcelEntry>();
        }
    }

    private static void WritePendingExcel(List<PendingExcelEntry> entries)
    {
        if (entries.Count == 0)
        {
            if (File.Exists(PendingExcelFile)) File.Delete(PendingExcelFile);
            return;
        }

        var tmp = PendingExcelFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entries));
        if (File.Exists(PendingExcelFile)) File.Replace(tmp, PendingExcelFile, null);
        else File.Move(tmp, PendingExcelFile);
    }

    /// <summary>افزودن سطرها به فهرست انتظار؛ سطر با شمارهٔ تکراری دو بار اضافه نمی‌شود.</summary>
    private static void MergePendingExcel(List<PendingExcelEntry> added)
    {
        var all = ReadPendingExcel();
        var known = new HashSet<string>(all.Select(e => e.Number), StringComparer.Ordinal);
        all.AddRange(added.Where(e => known.Add(e.Number)));
        WritePendingExcel(all);
    }

    /// <summary>
    /// ثبت سطرهای اکسل ثبت‌های دستی حالت اضطراری در فایل اکسل مشترک.
    /// اگر فایل اکسل باز باشد، دفعهٔ بعد دوباره تلاش می‌شود (چیزی گم نمی‌شود).
    /// زیر قفل بین‌پردازه‌ای اجرا می‌شود تا برنامهٔ اصلی و ابزار شناور سطرها را دو بار ثبت نکنند.
    /// </summary>
    public static void FlushPendingExcel(IManualNumberLogService excelLog, IAppLogger logger)
    {
        if (!File.Exists(PendingExcelFile) || DataLocation.IsOffline) return;

        try
        {
            DataLocation.WithReplicaLock(TimeSpan.FromSeconds(5), () =>
            {
                var entries = ReadPendingExcel();
                var remaining = new List<PendingExcelEntry>();
                for (var i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    var r = excelLog.AppendEntry(e.JalaliDate, e.Time, e.Number, e.Year, e.Serial, e.Description,
                        $"(قطع شبکه) سیستم {DataLocation.StationId:000}");
                    if (r.IsFailure)
                    {
                        // فایل اکسل باز یا قفل است؛ بقیه هم دفعهٔ بعد.
                        remaining.AddRange(entries.Skip(i));
                        break;
                    }

                    // پس از هر سطر موفق فهرست به‌روز می‌شود تا اگر برنامه وسط کار بسته شد، سطری تکرار نشود.
                    WritePendingExcel(entries.Skip(i + 1).ToList());
                }

                WritePendingExcel(remaining);
            });
        }
        catch (Exception ex)
        {
            logger.Warn($"ثبت سطرهای اکسل ثبت‌های دستی حالت اضطراری فعلاً ممکن نشد: {ex.Message}");
        }
    }
}
