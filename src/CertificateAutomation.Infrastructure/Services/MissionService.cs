using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Application.Dtos;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CertificateAutomation.Infrastructure.Data;
using CertificateAutomation.Infrastructure.Word;
using Dapper;

namespace CertificateAutomation.Infrastructure.Services;

/// <inheritdoc />
public class MissionService : IMissionService
{
    public const string FolderName = "مأموریت";
    public const string Checked = "■";
    public const string Unchecked = "□";

    private readonly ISqliteConnectionFactory _factory;
    private readonly IAtomicSerialAllocator _allocator;
    private readonly IEmployeeRepository _employees;
    private readonly ITemplateEngine _engine;
    private readonly ITemplateScanner _scanner;
    private readonly ISettingsService _settings;
    private readonly IAuditRepository _audit;
    private readonly IAppLogger _logger;

    public MissionService(ISqliteConnectionFactory factory, IAtomicSerialAllocator allocator, IEmployeeRepository employees,
        ITemplateEngine engine, ITemplateScanner scanner, ISettingsService settings, IAuditRepository audit, IAppLogger logger)
    {
        _factory = factory;
        _allocator = allocator;
        _employees = employees;
        _engine = engine;
        _scanner = scanner;
        _settings = settings;
        _audit = audit;
        _logger = logger;
    }

    // ------------------------------------------------------------ فیلدها

    private static readonly (string Key, string Description)[] Help =
    {
        ("شماره_نامه", "شمارهٔ رسمی حکم (هنگام صدور)"),
        ("تاریخ", "تاریخ صدور حکم"),
        ("نام_کامل", "نام و نام خانوادگی"),
        ("نام / نام_خانوادگی / نام_پدر / کد_ملی / ...", "اطلاعات فرد، مثل بقیهٔ نامه‌ها"),
        ("از_تاریخ", "شروع مأموریت"),
        ("تا_تاریخ", "پایان مأموریت"),
        ("مدت", "تعداد روز با عدد (۲)"),
        ("مدت_حروف", "تعداد روز با حروف (دو)"),
        ("مبدا", "مبدأ"),
        ("مقصد", "مقصد"),
        ("مسیر", "«مبدأ به مقصد و بالعکس» (یا بدون «و بالعکس»)"),
        ("منظور", "به منظور ..."),
        ("همراهان", "همراهان"),
        ("وسیله", "وسیله‌های تیک‌خورده با متن (زمینی، هوایی)"),
        ("زمینی / هوایی / دریایی", "علامت ■ یا □"),
        ("پلاک", "پلاک کامل خودرو (فقط زمینی)"),
        ("پلاک_دو_رقم / پلاک_حرف / پلاک_سه_رقم / پلاک_ایران", "بخش‌های جدای پلاک"),
        ("کارگاه", "نام کارگاه"),
        ("رئیس", "نام رئیس کارگاه"),
        ("ریاست", "«ریاست کارگاه ...»"),
        ("توضیحات", "توضیحات"),
    };

    public IReadOnlyList<(string Key, string Description)> FieldHelp => Help;

    /// <summary>کلیدهایی که خود برنامه برای حکم مأموریت پر می‌کند.</summary>
    private static readonly string[] MissionKeys =
    {
        "نام_کامل", "از_تاریخ", "تا_تاریخ", "مدت", "مدت_حروف", "مبدا", "مبدأ", "مقصد", "مسیر", "منظور", "به_منظور",
        "همراهان", "وسیله", "وسیله_مسافرت", "زمینی", "هوایی", "دریایی", "پلاک", "شماره_پلاک", "پلاک_دو_رقم", "پلاک_حرف",
        "پلاک_سه_رقم", "پلاک_ایران", "کارگاه", "رئیس", "ریاست", "نام_رئیس", "توضیحات", "ساعت", "نام_شرکت"
    };

    private static readonly string[] EmployeeKeys =
    {
        "کد_پرسنلی", "شماره_عضویت", "نام", "نام_خانوادگی", "نام_پدر", "کد_ملی", "سمت", "واحد", "شماره_تماس", "تاریخ_استخدام"
    };

    private static bool IsAutoKey(string key)
    {
        var n = PlaceholderKey.Normalize(key);
        return MissionKeys.Any(k => PlaceholderKey.Normalize(k) == n) ||
               OnboardingFieldCatalog.NumberAliases.Any(k => PlaceholderKey.Normalize(k) == n) ||
               OnboardingFieldCatalog.DateAliases.Any(k => PlaceholderKey.Normalize(k) == n);
    }

    // ------------------------------------------------------------ کارگاه‌ها

    public async Task<IReadOnlyList<MissionWorkshop>> GetWorkshopsAsync(bool includeInactive, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var rows = await db.QueryAsync<MissionWorkshop>(
            "SELECT Id, Name, HeadName, SortOrder, IsActive FROM MissionWorkshops " +
            (includeInactive ? "" : "WHERE IsActive = 1 ") + "ORDER BY SortOrder, Id;");
        return rows.ToList();
    }

    public Task<Result> SaveWorkshopsAsync(IReadOnlyList<MissionWorkshop> workshops, IReadOnlyCollection<long> removedIds,
        CancellationToken ct = default)
    {
        if (workshops.Any(w => string.IsNullOrWhiteSpace(w.Name)))
            return Task.FromResult(Result.Failure("نام همهٔ کارگاه‌ها را وارد کنید."));
        if (DataLocation.IsOffline)
            return Task.FromResult(Result.Failure("در حالت آفلاین فهرست کارگاه‌ها قابل تغییر نیست. بعد از وصل شدن شبکه دوباره امتحان کنید."));
        try
        {
            using var db = _factory.Create();
            using var tx = db.BeginTransaction();
            foreach (var id in removedIds)
                db.Execute("DELETE FROM MissionWorkshops WHERE Id = @id;", new { id }, tx);
            for (var i = 0; i < workshops.Count; i++)
            {
                var w = workshops[i];
                var p = new { name = w.Name.Trim(), head = (w.HeadName ?? string.Empty).Trim(), o = i + 1, a = w.IsActive ? 1 : 0, id = w.Id };
                if (w.Id > 0)
                    db.Execute("UPDATE MissionWorkshops SET Name = @name, HeadName = @head, SortOrder = @o, IsActive = @a WHERE Id = @id;", p, tx);
                else
                    w.Id = db.ExecuteScalar<long>(
                        "INSERT INTO MissionWorkshops (Name, HeadName, SortOrder, IsActive) VALUES (@name, @head, @o, @a); SELECT last_insert_rowid();", p, tx);
            }
            tx.Commit();
            return Task.FromResult(Result.Success());
        }
        catch (Exception ex)
        {
            _logger.Error("ذخیرهٔ کارگاه‌های مأموریت ناموفق بود.", ex);
            return Task.FromResult(Result.Failure("ذخیره ممکن نشد: " + ex.Message));
        }
    }

    // ------------------------------------------------------------ قالب‌ها

    public string TemplatesFolder
    {
        get
        {
            var root = _settings.Get(SettingKeys.TemplatesFolder);
            if (string.IsNullOrWhiteSpace(root)) root = AppPaths.DefaultTemplatesFolder;
            return Path.Combine(root, FolderName);
        }
    }

    public IReadOnlyList<string> GetTemplates()
    {
        var folder = TemplatesFolder;
        try
        {
            Directory.CreateDirectory(folder);
            var files = List(folder);
            if (files.Count == 0)
            {
                MissionTemplateDocument.Build(Path.Combine(folder, MissionTemplateDocument.DefaultFileName));
                files = List(folder);
            }
            return files;
        }
        catch (Exception ex)
        {
            _logger.Error("خواندن قالب‌های مأموریت ناموفق بود.", ex);
            return Array.Empty<string>();
        }

        static List<string> List(string f) => Directory.GetFiles(f, "*.docx")
            .Select(Path.GetFileName)
            .Where(n => n is not null && !n.StartsWith("~$", StringComparison.Ordinal))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.CurrentCulture)
            .ToList();
    }

    public Result<string> ImportTemplate(string sourcePath)
    {
        try
        {
            if (!File.Exists(sourcePath)) return Result.Failure<string>("فایل پیدا نشد.");
            if (!string.Equals(Path.GetExtension(sourcePath), ".docx", StringComparison.OrdinalIgnoreCase))
                return Result.Failure<string>("فقط فایل Word با پسوند docx پذیرفته می‌شود.");
            var scan = _scanner.ScanPlaceholders(sourcePath);
            if (scan.IsFailure) return Result.Failure<string>(scan.Error!);
            Directory.CreateDirectory(TemplatesFolder);
            var name = Path.GetFileName(sourcePath);
            File.Copy(sourcePath, Path.Combine(TemplatesFolder, name), overwrite: true);
            return Result.Success(name);
        }
        catch (Exception ex)
        {
            return Result.Failure<string>("افزودن قالب ممکن نشد: " + ex.Message);
        }
    }

    private string? TemplatePath(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var path = Path.Combine(TemplatesFolder, Path.GetFileName(name));
        return File.Exists(path) ? path : null;
    }

    public async Task<Result<IReadOnlyList<MissionExtraField>>> GetExtraFieldsAsync(string templateName, long? employeeId,
        CancellationToken ct = default)
    {
        var path = TemplatePath(templateName);
        if (path is null) return Result.Failure<IReadOnlyList<MissionExtraField>>("فایل قالب پیدا نشد.");
        var scan = _scanner.ScanPlaceholders(path);
        if (scan.IsFailure) return Result.Failure<IReadOnlyList<MissionExtraField>>(scan.Error!);

        Employee? emp = employeeId is long id ? await _employees.GetByIdAsync(id, ct) : null;
        var empValues = emp is null ? new Dictionary<string, string>() : EmployeeValues(emp);
        var byNorm = empValues.GroupBy(kv => PlaceholderKey.Normalize(kv.Key))
            .ToDictionary(g => g.Key, g => g.First().Value);

        var list = new List<MissionExtraField>();
        var seen = new HashSet<string>();
        foreach (var key in scan.Value!)
        {
            var n = PlaceholderKey.Normalize(key);
            if (!seen.Add(n) || IsAutoKey(key)) continue;
            byNorm.TryGetValue(n, out var value);
            // کلیدی که از اطلاعات فرد مقدار دارد خودکار پر می‌شود؛ فقط کلیدهای ناشناخته یا خالی در فرم می‌آیند.
            if (!string.IsNullOrWhiteSpace(value) && emp is not null) continue;
            list.Add(new MissionExtraField
            {
                Key = key,
                Value = value ?? string.Empty,
                Source = EmployeeKeys.Any(k => PlaceholderKey.Normalize(k) == n) ? "اطلاعات فرد (خالی)" : "فیلد قالب"
            });
        }
        return Result.Success<IReadOnlyList<MissionExtraField>>(list);
    }

    private Dictionary<string, string> EmployeeValues(Employee emp)
    {
        var v = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["کد_پرسنلی"] = emp.PersonnelCode ?? "",
            ["شماره_عضویت"] = emp.MembershipNo ?? "",
            ["نام"] = emp.FirstName,
            ["نام_خانوادگی"] = emp.LastName,
            ["نام_پدر"] = emp.FatherName ?? "",
            ["کد_ملی"] = emp.NationalId ?? "",
            ["سمت"] = emp.Position ?? "",
            ["واحد"] = emp.Unit ?? "",
            ["شماره_تماس"] = emp.Phone ?? "",
            ["تاریخ_استخدام"] = emp.HireDate ?? "",
        };
        if (!string.IsNullOrWhiteSpace(emp.ExtraDataJson))
        {
            try
            {
                var extra = JsonSerializer.Deserialize<Dictionary<string, string>>(emp.ExtraDataJson);
                if (extra is not null)
                    foreach (var kv in extra)
                        if (!v.ContainsKey(kv.Key)) v[kv.Key] = kv.Value ?? "";
            }
            catch (JsonException) { /* نادیده */ }
        }
        return v;
    }

    // ------------------------------------------------------------ پرکاربردها

    public async Task<MissionRecents> GetRecentsAsync(CancellationToken ct = default)
    {
        var r = new MissionRecents();
        try
        {
            using var db = _factory.Create();
            var rows = (await db.QueryAsync<MissionRecord>(
                "SELECT Origin, Destination, Purpose, Companions, Plate, WorkshopName, TemplateName FROM Missions ORDER BY Id DESC LIMIT 300;")).ToList();

            static List<string> Top(IEnumerable<string?> items, int n) => items
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim())
                .GroupBy(s => s).OrderByDescending(g => g.Count()).ThenBy(g => 0)
                .Select(g => g.Key).Take(n).ToList();

            // ترکیب «تکرار» و «تازگی»: ۸ مورد آخر به ترتیب تازگی، بعد پرتکرارها
            static List<string> Recent(IEnumerable<string?> items, int n)
            {
                var list = items.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
                var result = new List<string>();
                foreach (var s in list.Take(40)) if (!result.Contains(s)) result.Add(s);
                foreach (var s in Top(list, n)) if (!result.Contains(s)) result.Add(s);
                return result.Take(n).ToList();
            }

            r.Origins = Recent(rows.Select(x => x.Origin), 8);
            r.Destinations = Recent(rows.Select(x => x.Destination), 8);
            r.Purposes = Recent(rows.Select(x => x.Purpose), 6);
            r.Companions = Recent(rows.Select(x => x.Companions), 5);
            r.Plates = rows.Select(x => x.Plate).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct()
                .Select(VehiclePlate.Parse).Where(p => !p.IsEmpty).Take(5).ToList();
            r.LastPlate = r.Plates.FirstOrDefault();
            r.LastTemplate = rows.FirstOrDefault()?.TemplateName;
            var lastWs = rows.FirstOrDefault()?.WorkshopName;
            if (!string.IsNullOrWhiteSpace(lastWs))
                r.LastWorkshopId = db.ExecuteScalar<long?>("SELECT Id FROM MissionWorkshops WHERE Name = @n AND IsActive = 1 LIMIT 1;", new { n = lastWs });
        }
        catch (Exception ex)
        {
            _logger.Error("خواندن پرکاربردهای مأموریت ناموفق بود.", ex);
        }
        return r;
    }

    // ------------------------------------------------------------ ساخت مقادیر

    private sealed class Prepared
    {
        public Employee Employee = null!;
        public string TemplatePath = "";
        public int Days;
        public string Vehicles = "";
        public MissionWorkshop? Workshop;
        public Dictionary<string, string> Values = new(StringComparer.Ordinal);
    }

    private async Task<Result<Prepared>> PrepareAsync(MissionRequest r, CancellationToken ct)
    {
        var emp = await _employees.GetByIdAsync(r.EmployeeId, ct);
        if (emp is null) return Result.Failure<Prepared>("شخص انتخاب نشده است.");
        var path = TemplatePath(r.TemplateName);
        if (path is null) return Result.Failure<Prepared>("قالب حکم انتخاب نشده یا فایل آن پیدا نشد.");

        if (!PersianDate.TryParse(r.FromDate, out var from)) return Result.Failure<Prepared>("تاریخ شروع مأموریت درست نیست.");
        if (!PersianDate.TryParse(r.ToDate, out var to)) return Result.Failure<Prepared>("تاریخ پایان مأموریت درست نیست.");
        if (to.Date < from.Date) return Result.Failure<Prepared>("تاریخ پایان نباید قبل از تاریخ شروع باشد.");
        var days = MissionDays.Count(r.FromDate, r.ToDate);
        if (days > 366) return Result.Failure<Prepared>("مدت مأموریت بیش از یک سال است؛ تاریخ‌ها را بررسی کنید.");

        if (string.IsNullOrWhiteSpace(r.Origin)) return Result.Failure<Prepared>("مبدأ را وارد کنید.");
        if (string.IsNullOrWhiteSpace(r.Destination)) return Result.Failure<Prepared>("مقصد را وارد کنید.");
        if (!r.Land && !r.Air && !r.Sea) return Result.Failure<Prepared>("وسیلهٔ مسافرت (زمینی، هوایی یا دریایی) را تیک بزنید.");

        var plate = r.Land ? r.Plate ?? new VehiclePlate() : new VehiclePlate();
        plate.TwoDigits = PersianDate.ToEnglishDigits(plate.TwoDigits?.Trim() ?? "");
        plate.ThreeDigits = PersianDate.ToEnglishDigits(plate.ThreeDigits?.Trim() ?? "");
        plate.Region = PersianDate.ToEnglishDigits(plate.Region?.Trim() ?? "");
        plate.Letter = plate.Letter?.Trim() ?? "";
        if (!plate.IsEmpty && !plate.IsComplete)
            return Result.Failure<Prepared>("پلاک ناقص است: دو رقم، حرف، سه رقم و دو رقم «ایران» را کامل وارد کنید (یا همه را خالی بگذارید).");

        MissionWorkshop? ws = null;
        if (r.WorkshopId is long wid && wid > 0)
        {
            using var db = _factory.Create();
            ws = db.QueryFirstOrDefault<MissionWorkshop>("SELECT Id, Name, HeadName, SortOrder, IsActive FROM MissionWorkshops WHERE Id = @wid;", new { wid });
        }

        var vehicles = string.Join("، ", new[] { r.Land ? "زمینی" : null, r.Air ? "هوایی" : null, r.Sea ? "دریایی" : null }.Where(x => x is not null));
        var v = new Dictionary<string, string>(StringComparer.Ordinal);
        void Put(string value, params string[] keys) { foreach (var k in keys) v[k] = value ?? string.Empty; }

        foreach (var kv in EmployeeValues(emp)) v[kv.Key] = kv.Value;
        foreach (var kv in r.ExtraValues)
            if (!string.IsNullOrWhiteSpace(kv.Key)) v[kv.Key] = kv.Value ?? string.Empty;

        Put(PersianDate.Today(), OnboardingFieldCatalog.DateAliases.ToArray());
        Put(PersianDate.CurrentTime(), "ساعت");
        Put(_settings.Get(SettingKeys.CompanyName, "شرکت"), "نام_شرکت");
        Put(emp.FullName, "نام_کامل");
        Put(PersianDate.ToPersianDigits(PersianDate.TryNormalize(r.FromDate, out var f) ? f : r.FromDate), "از_تاریخ");
        Put(PersianDate.ToPersianDigits(PersianDate.TryNormalize(r.ToDate, out var t) ? t : r.ToDate), "تا_تاریخ");
        Put(PersianDate.ToPersianDigits(days.ToString()), "مدت");
        Put(PersianNumberWords.ToWords(days), "مدت_حروف");
        Put(r.Origin.Trim(), "مبدا", "مبدأ");
        Put(r.Destination.Trim(), "مقصد");
        Put(r.RoundTrip ? $"{r.Origin.Trim()} به {r.Destination.Trim()} و بالعکس" : $"{r.Origin.Trim()} به {r.Destination.Trim()}", "مسیر");
        Put(r.Purpose?.Trim() ?? "", "منظور", "به_منظور");
        Put(r.Companions?.Trim() ?? "", "همراهان");
        Put(vehicles, "وسیله", "وسیله_مسافرت");
        Put(r.Land ? Checked : Unchecked, "زمینی");
        Put(r.Air ? Checked : Unchecked, "هوایی");
        Put(r.Sea ? Checked : Unchecked, "دریایی");
        Put(PersianDate.ToPersianDigits(plate.ToDocumentText()), "پلاک", "شماره_پلاک");
        Put(PersianDate.ToPersianDigits(plate.TwoDigits), "پلاک_دو_رقم");
        Put(plate.Letter, "پلاک_حرف");
        Put(PersianDate.ToPersianDigits(plate.ThreeDigits), "پلاک_سه_رقم");
        Put(PersianDate.ToPersianDigits(plate.Region), "پلاک_ایران");
        Put(ws?.Name ?? "", "کارگاه");
        Put(ws?.HeadName ?? "", "رئیس", "نام_رئیس");
        Put(ws is null ? "" : (ws.Name.TrimStart().StartsWith("ریاست", StringComparison.Ordinal) ? ws.Name.Trim() : "ریاست " + ws.Name.Trim()), "ریاست");
        Put(r.Notes?.Trim() ?? "", "توضیحات");

        r.Plate = plate;
        // حکم یک نامهٔ فارسی است: همهٔ ارقام (تاریخ صدور، کد ملی، شماره شناسنامه و ...) فارسی نوشته می‌شوند.
        foreach (var key in v.Keys.ToList()) v[key] = PersianDate.ToPersianDigits(v[key]);
        return Result.Success(new Prepared { Employee = emp, TemplatePath = path, Days = days, Vehicles = vehicles, Workshop = ws, Values = v });
    }

    public async Task<Result<string>> PreviewAsync(MissionRequest request, CancellationToken ct = default)
    {
        var prep = await PrepareAsync(request, ct);
        if (prep.IsFailure) return Result.Failure<string>(prep.Error!);
        var p = prep.Value!;
        foreach (var alias in OnboardingFieldCatalog.NumberAliases) p.Values[alias] = "(پیش‌نمایش)";
        var folder = Path.Combine(AppPaths.TempFolder, "MissionPreview");
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(folder, $"پیش‌نمایش حکم مأموریت {DateTime.Now:HHmmss}.docx");
        var fill = _engine.Fill(p.TemplatePath, dest, p.Values);
        return fill.IsFailure ? Result.Failure<string>(fill.Error!) : Result.Success(dest);
    }

    private string OutputFolderFor(string jalaliDate)
    {
        var configured = _settings.Get(SettingKeys.OutputFolder);
        var root = string.IsNullOrWhiteSpace(configured) ? AppPaths.DefaultOutputFolder : configured;
        var ym = PersianDate.ToEnglishDigits(jalaliDate).Length >= 7 ? PersianDate.ToEnglishDigits(jalaliDate)[..7].Replace('/', '-') : "other";
        return Path.Combine(root, FolderName, ym);
    }

    private static string SafeName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '-');
        return s.Trim();
    }

    public async Task<Result<MissionIssueResult>> IssueAsync(MissionRequest request, CancellationToken ct = default)
    {
        var prep = await PrepareAsync(request, ct);
        if (prep.IsFailure) return Result.Failure<MissionIssueResult>(prep.Error!);
        var p = prep.Value!;
        var emp = p.Employee;
        var today = PersianDate.Today();
        var folder = OutputFolderFor(today);
        string? dest = null;

        try
        {
            Directory.CreateDirectory(folder);
            using var db = _factory.Create();
            using var tx = db.BeginTransaction();
            try
            {
                var (allocYear, serial, number) = _allocator.AllocateSerialInTransaction(db, tx, PersianDate.CurrentYear);
                foreach (var alias in OnboardingFieldCatalog.NumberAliases) p.Values[alias] = PersianDate.ToPersianDigits(number);

                dest = Path.Combine(folder, SafeName($"{number} - مأموریت {emp.FullName} - {request.Destination}") + ".docx");
                var n = 2;
                while (File.Exists(dest)) dest = Path.Combine(folder, SafeName($"{number} - مأموریت {emp.FullName} ({n++})") + ".docx");

                var fill = _engine.Fill(p.TemplatePath, dest, p.Values);
                if (fill.IsFailure)
                {
                    tx.Rollback();
                    return Result.Failure<MissionIssueResult>(fill.Error!);
                }

                var route = p.Values["مسیر"];
                var letterId = db.ExecuteScalar<long>(@"
INSERT INTO Letters
(LetterNumber, JalaliYear, Serial, IssuedAtUtc, JalaliDate, IssuedTime, EmployeeId,
 SnapFirstName, SnapLastName, SnapNationalId, SnapMembershipNo, SnapPosition, SnapUnit, SnapTemplateTitle, DataSnapshotJson,
 PrintCount, ArchivePdfPath, Description, IsManualEntry, IsDeleted, OfflineStation)
VALUES
(@LetterNumber, @JalaliYear, @Serial, @IssuedAtUtc, @JalaliDate, @IssuedTime, @EmployeeId,
 @First, @Last, @Nid, @Mem, @Pos, @Unit, @Title, @Json,
 0, @Path, @Description, 0, 0, @OfflineStation);
SELECT last_insert_rowid();",
                    new
                    {
                        LetterNumber = number,
                        JalaliYear = allocYear,
                        Serial = serial,
                        IssuedAtUtc = DateTime.UtcNow.ToString("o"),
                        JalaliDate = today,
                        IssuedTime = PersianDate.CurrentTime(),
                        EmployeeId = emp.Id,
                        First = emp.FirstName,
                        Last = emp.LastName,
                        Nid = emp.NationalId,
                        Mem = emp.MembershipNo,
                        Pos = emp.Position,
                        Unit = emp.Unit,
                        Title = LetterIssueService.MissionTitlePrefix + route,
                        Json = JsonSerializer.Serialize(p.Values),
                        Path = dest,
                        Description = $"حکم مأموریت «{emp.FullName}» — {route} — {PersianDate.ToPersianDigits(p.Days.ToString())} روز",
                        OfflineStation = DataLocation.OfflineStationFor(db)
                    }, tx);

                var missionId = db.ExecuteScalar<long>(@"
INSERT INTO Missions
(LetterId, LetterNumber, IssueDate, EmployeeId, FullName, NationalId, FromDate, ToDate, Days, Origin, Destination, RoundTrip,
 Purpose, Companions, Vehicles, Plate, WorkshopName, HeadName, Notes, TemplateName, DocPath, CreatedAtUtc, CreatedBy)
VALUES
(@LetterId, @LetterNumber, @IssueDate, @EmployeeId, @FullName, @NationalId, @FromDate, @ToDate, @Days, @Origin, @Destination, @RoundTrip,
 @Purpose, @Companions, @Vehicles, @Plate, @WorkshopName, @HeadName, @Notes, @TemplateName, @DocPath, @CreatedAtUtc, @CreatedBy);
SELECT last_insert_rowid();",
                    new
                    {
                        LetterId = letterId,
                        LetterNumber = number,
                        IssueDate = today,
                        EmployeeId = emp.Id,
                        FullName = emp.FullName,
                        NationalId = emp.NationalId,
                        FromDate = PersianDate.TryNormalize(request.FromDate, out var f) ? f : request.FromDate,
                        ToDate = PersianDate.TryNormalize(request.ToDate, out var t) ? t : request.ToDate,
                        Days = p.Days,
                        Origin = request.Origin.Trim(),
                        Destination = request.Destination.Trim(),
                        RoundTrip = request.RoundTrip ? 1 : 0,
                        Purpose = NullIfEmpty(request.Purpose),
                        Companions = NullIfEmpty(request.Companions),
                        Vehicles = p.Vehicles,
                        Plate = NullIfEmpty(request.Plate.Serialize()),
                        WorkshopName = p.Workshop?.Name,
                        HeadName = p.Workshop?.HeadName,
                        Notes = NullIfEmpty(request.Notes),
                        TemplateName = Path.GetFileName(p.TemplatePath),
                        DocPath = dest,
                        CreatedAtUtc = DateTime.UtcNow.ToString("o"),
                        CreatedBy = request.CreatedBy
                    }, tx);

                tx.Commit();
                _logger.Info($"حکم مأموریت {number} برای «{emp.FullName}» ({route}) صادر شد.");
                await SafeAuditAsync(missionId, $"حکم مأموریت {number} — {emp.FullName} — {route}", ct);
                return Result.Success(new MissionIssueResult { MissionId = missionId, LetterNumber = number, DocPath = dest });
            }
            catch
            {
                try { tx.Rollback(); } catch { /* ignore */ }
                throw;
            }
        }
        catch (Exception ex)
        {
            _logger.Error("صدور حکم مأموریت ناموفق بود.", ex);
            try { if (dest is not null && File.Exists(dest)) File.Delete(dest); } catch { /* ignore */ }
            return Result.Failure<MissionIssueResult>("صدور حکم ممکن نشد: " + ex.Message);
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ------------------------------------------------------------ سوابق

    private const string SelectCols = @"SELECT Id, LetterId, LetterNumber, IssueDate, EmployeeId, FullName, NationalId, FromDate, ToDate, Days,
 Origin, Destination, RoundTrip, Purpose, Companions, Vehicles, Plate, WorkshopName, HeadName, Notes, TemplateName, DocPath,
 CreatedAtUtc, CreatedBy FROM Missions";

    public async Task<IReadOnlyList<MissionRecord>> GetHistoryAsync(string? search, int limit = 300, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var rows = (await db.QueryAsync<MissionRecord>(SelectCols + " ORDER BY Id DESC LIMIT @limit;",
            new { limit = string.IsNullOrWhiteSpace(search) ? limit : 5000 })).ToList();
        if (string.IsNullOrWhiteSpace(search)) return rows;

        var words = PlaceholderKey.Normalize(PersianDate.ToEnglishDigits(search)).Split('_', StringSplitOptions.RemoveEmptyEntries);
        return rows.Where(m =>
        {
            var hay = PlaceholderKey.Normalize(PersianDate.ToEnglishDigits(string.Join(" ",
                m.LetterNumber, m.FullName, m.NationalId, m.Origin, m.Destination, m.Purpose, m.Companions,
                m.WorkshopName, m.HeadName, m.FromDate, m.ToDate, m.Plate?.Replace("|", " "))));
            return words.All(w => hay.Contains(w, StringComparison.Ordinal));
        }).Take(limit).ToList();
    }

    public async Task<MissionRecord?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        return await db.QueryFirstOrDefaultAsync<MissionRecord>(SelectCols + " WHERE Id = @id;", new { id });
    }

    private async Task SafeAuditAsync(long id, string details, CancellationToken ct)
    {
        try
        {
            await _audit.WriteAsync(new AuditEntry
            {
                ActionType = "Mission",
                EntityType = "Mission",
                EntityId = id,
                UserName = "کاربر",
                OccurredAt = DateTime.UtcNow,
                Details = details
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.Error("ثبت گزارش فعالیت مأموریت ناموفق بود.", ex);
        }
    }
}
