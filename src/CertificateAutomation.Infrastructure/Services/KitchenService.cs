using System.Data;
using System.Globalization;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CertificateAutomation.Infrastructure.Data;
using CertificateAutomation.Infrastructure.Word;
using Dapper;

namespace CertificateAutomation.Infrastructure.Services;

/// <summary>
/// بخش «آشپزخانه»: ثبت آمار روزانهٔ غذای کارگاه‌ها، برگهٔ چاپی A5 برای آشپزخانه، سفارشات ماهانه.
/// آمار هر روز یک بار ثبت و همان چاپ می‌شود؛ آخر ماه همین داده‌ها در اکسل مالی نوشته می‌شود
/// (بدون ورود دوباره).
/// </summary>
public sealed class KitchenService : IKitchenService
{
    public const string NoteKeyPrefix = "Kitchen.Note";

    /// <summary>توضیحات پیش‌فرض (از برگهٔ فعلی)؛ در تنظیمات آشپزخانه قابل تغییر است.</summary>
    private static readonly string[] DefaultNotes =
    {
        "(صبحانه و ناهار و شام) اجاره شناورها تحویل کارگاه جنوب شرق گردد.",
        "(صبحانه و ناهار و شام) پردیس۲ تحویل خوابگاه سینکرولیفت گردد.",
        "(سه پرس صبحانه و شام) پردیس۵ تحویل خوابگاه حقانی جهت نفرات کرین بارج گردد.",
        ""
    };

    private readonly ISqliteConnectionFactory _factory;
    private readonly ISettingsService _settings;
    private readonly IAppLogger _logger;

    public KitchenService(ISqliteConnectionFactory factory, ISettingsService settings, IAppLogger logger)
    {
        _factory = factory;
        _settings = settings;
        _logger = logger;
    }

    // ------------------------------------------------------------------ کارگاه‌ها

    public Task<IReadOnlyList<KitchenWorkshop>> GetWorkshopsAsync(bool includeInactive, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var list = db.Query<KitchenWorkshop>(
            "SELECT Id, Name, SheetName, SortOrder, IsActive FROM KitchenWorkshops " +
            (includeInactive ? "" : "WHERE IsActive = 1 ") +
            "ORDER BY SortOrder, Id;").ToList();
        return Task.FromResult<IReadOnlyList<KitchenWorkshop>>(list);
    }

    public Task<Result> SaveWorkshopsAsync(IReadOnlyList<KitchenWorkshop> workshops, IReadOnlyCollection<long> removedIds,
        CancellationToken ct = default)
    {
        var names = workshops.Select(w => (w.Name ?? string.Empty).Trim()).ToList();
        if (names.Any(string.IsNullOrWhiteSpace))
            return Task.FromResult(Result.Failure("نام همهٔ کارگاه‌ها را وارد کنید."));
        var dup = names.GroupBy(n => n).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null)
            return Task.FromResult(Result.Failure($"نام کارگاه «{dup.Key}» تکراری است."));

        try
        {
            using var db = _factory.Create();
            using var tx = db.BeginTransaction();

            foreach (var id in removedIds)
            {
                // کارگاهی که آمار ثبت‌شده دارد حذف نمی‌شود (سوابق ماه‌های قبل)، فقط غیرفعال می‌شود.
                var used = db.ExecuteScalar<long>("SELECT COUNT(*) FROM KitchenCounts WHERE WorkshopId = @id;", new { id }, tx) > 0;
                db.Execute(used
                    ? "UPDATE KitchenWorkshops SET IsActive = 0 WHERE Id = @id;"
                    : "DELETE FROM KitchenWorkshops WHERE Id = @id;", new { id }, tx);
            }

            for (var i = 0; i < workshops.Count; i++)
            {
                var w = workshops[i];
                var name = w.Name.Trim();
                var sheet = string.IsNullOrWhiteSpace(w.SheetName) ? name : w.SheetName.Trim();
                if (w.Id > 0)
                {
                    db.Execute("UPDATE KitchenWorkshops SET Name = @name, SheetName = @sheet, SortOrder = @o, IsActive = @a WHERE Id = @id;",
                        new { name, sheet, o = i + 1, a = w.IsActive ? 1 : 0, id = w.Id }, tx);
                }
                else
                {
                    w.Id = db.ExecuteScalar<long>(
                        "INSERT INTO KitchenWorkshops (Name, SheetName, SortOrder, IsActive) VALUES (@name, @sheet, @o, @a); SELECT last_insert_rowid();",
                        new { name, sheet, o = i + 1, a = w.IsActive ? 1 : 0 }, tx);
                }
            }

            tx.Commit();
            return Task.FromResult(Result.Success());
        }
        catch (Exception ex)
        {
            _logger.Error("ذخیرهٔ کارگاه‌های آشپزخانه ناموفق بود.", ex);
            return Task.FromResult(Result.Failure(ex.Message));
        }
    }

    // ------------------------------------------------------------------ توضیحات ثابت

    public KitchenNotes GetNotes()
    {
        var notes = new KitchenNotes();
        for (var i = 0; i < 4; i++)
            notes.Lines[i] = _settings.Get(NoteKeyPrefix + (i + 1), DefaultNotes[i]);
        return notes;
    }

    public async Task<Result> SaveNotesAsync(KitchenNotes notes, CancellationToken ct = default)
    {
        try
        {
            var values = new Dictionary<string, string>();
            for (var i = 0; i < 4; i++)
                values[NoteKeyPrefix + (i + 1)] = (notes.Lines.ElementAtOrDefault(i) ?? string.Empty).Trim();
            await _settings.SetManyAsync(values, ct);
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure(ex.Message);
        }
    }

    // ------------------------------------------------------------------ آمار روزانه

    private sealed class DayRow
    {
        public long Id { get; set; }
        public string Day { get; set; } = string.Empty;
        public string Note { get; set; } = string.Empty;
        public int ExtrasMask { get; set; }
        public int PrintCount { get; set; }
        public string? LastPrintedAt { get; set; }
        public int EditedAfterPrint { get; set; }
        public string UpdatedAtUtc { get; set; } = string.Empty;
        public string? UpdatedBy { get; set; }
    }

    private static string Normalize(string day)
        => PersianDate.TryNormalize(day, out var n) ? n : throw new ArgumentException("تاریخ نامعتبر است: " + day);

    public Task<KitchenDaySheet?> GetSavedDayAsync(string day, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        return Task.FromResult(LoadDay(db, Normalize(day)));
    }

    private static KitchenDaySheet? LoadDay(IDbConnection db, string day, IDbTransaction? tx = null)
    {
        var row = db.QueryFirstOrDefault<DayRow>("SELECT * FROM KitchenDays WHERE Day = @day;", new { day }, tx);
        if (row is null) return null;

        var sheet = ToSheet(row);
        sheet.Rows = db.Query<KitchenDayRow>(
            "SELECT WorkshopId, WorkshopName, Breakfast, Lunch, Dinner FROM KitchenCounts WHERE DayId = @id ORDER BY SortOrder, WorkshopId;",
            new { id = row.Id }, tx).ToList();
        return sheet;
    }

    private static KitchenDaySheet ToSheet(DayRow row) => new()
    {
        Day = row.Day,
        WeekDay = PersianDate.WeekDayName(row.Day),
        Note = row.Note,
        ExtrasMask = row.ExtrasMask,
        IsSaved = true,
        PrintCount = row.PrintCount,
        LastPrintedAt = row.LastPrintedAt,
        EditedAfterPrint = row.EditedAfterPrint != 0,
        UpdatedBy = row.UpdatedBy,
        UpdatedAt = row.UpdatedAtUtc
    };

    public async Task<KitchenDaySheet> GetDayAsync(string day, CancellationToken ct = default)
    {
        day = Normalize(day);
        var active = await GetWorkshopsAsync(includeInactive: false, ct);

        using var db = _factory.Create();
        var saved = LoadDay(db, day);
        if (saved is null)
        {
            return new KitchenDaySheet
            {
                Day = day,
                WeekDay = PersianDate.WeekDayName(day),
                Rows = active.Select(w => new KitchenDayRow { WorkshopId = w.Id, WorkshopName = w.Name }).ToList()
            };
        }

        // کارگاهی که بعد از ثبت این روز فعال شده هم (با صفر) نمایش داده می‌شود.
        foreach (var w in active.Where(w => saved.Rows.All(r => r.WorkshopId != w.Id)))
            saved.Rows.Add(new KitchenDayRow { WorkshopId = w.Id, WorkshopName = w.Name });
        return saved;
    }

    private static string Values(KitchenDayRow r) => $"{r.Breakfast}/{r.Lunch}/{r.Dinner}";

    public Task<Result<KitchenDaySheet>> SaveDayAsync(KitchenDaySheet sheet, string? user, CancellationToken ct = default)
    {
        if (!PersianDate.TryNormalize(sheet.Day, out var day))
            return Task.FromResult(Result.Failure<KitchenDaySheet>("تاریخ نامعتبر است."));
        if (sheet.Rows.Any(r => r.Breakfast < 0 || r.Lunch < 0 || r.Dinner < 0))
            return Task.FromResult(Result.Failure<KitchenDaySheet>("تعداد نمی‌تواند منفی باشد."));

        try
        {
            using var db = _factory.Create();
            using var tx = db.BeginTransaction();
            var now = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            var before = LoadDay(db, day, tx);

            long dayId;
            var editedAfterPrint = before?.EditedAfterPrint ?? false;

            if (before is null)
            {
                dayId = db.ExecuteScalar<long>(@"
INSERT INTO KitchenDays (Day, Note, ExtrasMask, UpdatedAtUtc, UpdatedBy) VALUES (@day, @note, @mask, @now, @user);
SELECT last_insert_rowid();",
                    new { day, note = sheet.Note?.Trim() ?? string.Empty, mask = sheet.ExtrasMask, now, user }, tx);
            }
            else
            {
                dayId = db.ExecuteScalar<long>("SELECT Id FROM KitchenDays WHERE Day = @day;", new { day }, tx);

                // اگر این روز قبلاً چاپ شده و عددی عوض شده، سابقه ثبت می‌شود.
                if (before.PrintCount > 0)
                {
                    var oldById = before.Rows.ToDictionary(r => r.WorkshopId);
                    foreach (var r in sheet.Rows)
                    {
                        oldById.TryGetValue(r.WorkshopId, out var old);
                        var oldText = old is null ? "0/0/0" : Values(old);
                        if (oldText == Values(r)) continue;
                        db.Execute(@"
INSERT INTO KitchenChanges (Day, WorkshopName, OldValues, NewValues, ChangedAtUtc, ChangedBy)
VALUES (@day, @name, @o, @n, @now, @user);",
                            new { day, name = r.WorkshopName, o = oldText, n = Values(r), now, user }, tx);
                        editedAfterPrint = true;
                    }
                }

                db.Execute(@"
UPDATE KitchenDays SET Note = @note, ExtrasMask = @mask, EditedAfterPrint = @e, UpdatedAtUtc = @now, UpdatedBy = @user
WHERE Id = @dayId;",
                    new { note = sheet.Note?.Trim() ?? string.Empty, mask = sheet.ExtrasMask, e = editedAfterPrint ? 1 : 0, now, user, dayId }, tx);
                db.Execute("DELETE FROM KitchenCounts WHERE DayId = @dayId;", new { dayId }, tx);
            }

            for (var i = 0; i < sheet.Rows.Count; i++)
            {
                var r = sheet.Rows[i];
                db.Execute(@"
INSERT INTO KitchenCounts (DayId, WorkshopId, WorkshopName, SortOrder, Breakfast, Lunch, Dinner)
VALUES (@dayId, @wid, @name, @o, @b, @l, @d);",
                    new { dayId, wid = r.WorkshopId, name = r.WorkshopName, o = i + 1, b = r.Breakfast, l = r.Lunch, d = r.Dinner }, tx);
            }

            var saved = LoadDay(db, day, tx)!;
            tx.Commit();
            return Task.FromResult(Result.Success(saved));
        }
        catch (Exception ex)
        {
            _logger.Error("ذخیرهٔ آمار غذا ناموفق بود.", ex);
            return Task.FromResult(Result.Failure<KitchenDaySheet>(ex.Message));
        }
    }

    public Task MarkPrintedAsync(string day, CancellationToken ct = default)
    {
        day = Normalize(day);
        using var db = _factory.Create();
        db.Execute(@"
UPDATE KitchenDays SET PrintCount = PrintCount + 1, LastPrintedAt = @at, EditedAfterPrint = 0, UpdatedAtUtc = @now
WHERE Day = @day;",
            new { day, at = $"{PersianDate.Today()} {PersianDate.CurrentTime()}", now = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) });
        return Task.CompletedTask;
    }

    public async Task<Result<string>> BuildPrintDocumentAsync(string day, CancellationToken ct = default)
    {
        try
        {
            day = Normalize(day);
            KitchenDaySheet? sheet;
            using (var db = _factory.Create())
                sheet = LoadDay(db, day);
            if (sheet is null) return Result.Failure<string>("آمار این روز هنوز ذخیره نشده است.");

            var output = _settings.Get(SettingKeys.OutputFolder);
            if (string.IsNullOrWhiteSpace(output))
                output = Path.Combine(AppPaths.Root, "Output");
            var folder = Path.Combine(output, "آشپزخانه", day.Substring(0, 7).Replace('/', '-'));
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"آمار غذا {day.Replace('/', '-')}.docx");

            KitchenSheetDocument.Build(path, sheet, GetNotes(), isReprintAfterEdit: sheet.PrintCount > 0);
            return await Task.FromResult(Result.Success(path));
        }
        catch (IOException ex)
        {
            return Result.Failure<string>("فایل برگهٔ چاپ در حال استفاده است (شاید در Word باز باشد). آن را ببندید و دوباره تلاش کنید.\n" + ex.Message);
        }
        catch (Exception ex)
        {
            _logger.Error("ساخت برگهٔ آمار غذا ناموفق بود.", ex);
            return Result.Failure<string>(ex.Message);
        }
    }

    // ------------------------------------------------------------------ ماهانه و سفارشات

    public Task<IReadOnlyList<KitchenDaySummary>> GetMonthAsync(int year, int month, CancellationToken ct = default)
    {
        var prefix = $"{year:0000}/{month:00}/";
        using var db = _factory.Create();
        var saved = db.Query<(string Day, int Mask, int PrintCount, int Edited, long B, long L, long D)>(@"
SELECT d.Day, d.ExtrasMask, d.PrintCount, d.EditedAfterPrint,
       COALESCE(SUM(c.Breakfast),0), COALESCE(SUM(c.Lunch),0), COALESCE(SUM(c.Dinner),0)
FROM KitchenDays d LEFT JOIN KitchenCounts c ON c.DayId = d.Id
WHERE d.Day LIKE @p
GROUP BY d.Id;", new { p = prefix + "%" }).ToDictionary(x => x.Day);

        var list = new List<KitchenDaySummary>();
        for (var d = 1; d <= PersianDate.DaysInMonth(year, month); d++)
        {
            var day = $"{prefix}{d:00}";
            var s = new KitchenDaySummary { Day = day, WeekDay = PersianDate.WeekDayName(day) };
            if (saved.TryGetValue(day, out var x))
            {
                s.HasData = true;
                s.ExtrasMask = x.Mask;
                s.PrintCount = x.PrintCount;
                s.EditedAfterPrint = x.Edited != 0;
                s.Breakfast = (int)x.B;
                s.Lunch = (int)x.L;
                s.Dinner = (int)x.D;
            }
            list.Add(s);
        }
        return Task.FromResult<IReadOnlyList<KitchenDaySummary>>(list);
    }

    public Task<Result> SaveExtrasAsync(IReadOnlyDictionary<string, int> masksByDay, string? user, CancellationToken ct = default)
    {
        try
        {
            using var db = _factory.Create();
            using var tx = db.BeginTransaction();
            var now = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            var skipped = 0;
            foreach (var (rawDay, mask) in masksByDay)
            {
                var day = Normalize(rawDay);
                var n = db.Execute(
                    "UPDATE KitchenDays SET ExtrasMask = @mask, UpdatedAtUtc = @now, UpdatedBy = @user WHERE Day = @day AND ExtrasMask <> @mask;",
                    new { day, mask, now, user }, tx);
                if (n == 0 && mask != 0 &&
                    db.ExecuteScalar<long>("SELECT COUNT(*) FROM KitchenDays WHERE Day = @day;", new { day }, tx) == 0)
                    skipped++;
            }
            tx.Commit();
            return Task.FromResult(skipped == 0
                ? Result.Success()
                : Result.Failure($"{skipped} روز آمار ثبت‌شده نداشت و سفارشاتش ذخیره نشد."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result.Failure(ex.Message));
        }
    }

    public Task<IReadOnlyList<KitchenChange>> GetChangesAsync(string day, CancellationToken ct = default)
    {
        day = Normalize(day);
        using var db = _factory.Create();
        var list = db.Query<KitchenChange>(
            "SELECT Day, WorkshopName, OldValues, NewValues, ChangedAtUtc AS ChangedAt, ChangedBy FROM KitchenChanges WHERE Day = @day ORDER BY Id;",
            new { day }).ToList();
        return Task.FromResult<IReadOnlyList<KitchenChange>>(list);
    }
}
