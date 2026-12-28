using System.Data;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using Dapper;

namespace CertificateAutomation.Infrastructure.Data;

/// <summary>
/// ساخت پایگاه داده در اولین اجرا و اعمال به‌روزرسانی‌های بعدی اسکیما.
/// این کلاس تنها جایی است که ساختار جدول‌ها تعریف می‌شود.
/// </summary>
public class DbInitializer
{
    /// <summary>نسخه فعلی اسکیما. با هر تغییر ساختار، یک واحد افزایش می‌یابد.</summary>
    public const int CurrentSchemaVersion = 7;

    private readonly ISqliteConnectionFactory _factory;
    private readonly IPasswordHasher _hasher;
    private readonly IAppLogger _logger;

    public DbInitializer(ISqliteConnectionFactory factory, IPasswordHasher hasher, IAppLogger logger)
    {
        _factory = factory;
        _hasher = hasher;
        _logger = logger;
    }

    /// <summary>ساخت/به‌روزرسانی پایگاه داده. در صورت خطا برنامه نباید بالا بیاید.</summary>
    public Result Initialize()
    {
        try
        {
            AppPaths.EnsureFolders();

            using var db = _factory.Create();
            var version = GetSchemaVersion(db);

            if (version == 0)
            {
                _logger.Info("پایگاه داده یافت نشد؛ ساخت اسکیما اولیه آغاز شد.");
                CreateSchema(db);
                SeedData(db);
                SetSchemaVersion(db, CurrentSchemaVersion);
                _logger.Info("پایگاه داده با موفقیت ساخته شد.");
            }
            else if (version > CurrentSchemaVersion)
            {
                // دیتابیس (احتمالاً روی پوشهٔ مشترک) با نسخهٔ جدیدتری از برنامه ارتقا یافته است.
                return Result.Failure(
                    "پایگاه داده با نسخهٔ جدیدتری از برنامه ساخته شده است. " +
                    "لطفاً روی این سیستم هم همان نسخهٔ جدید برنامه را قرار دهید.");
            }
            else if (version < CurrentSchemaVersion)
            {
                _logger.Info($"ارتقای اسکیما از نسخه {version} به {CurrentSchemaVersion}.");
                // داخل یک تراکنش انحصاری: اگر چند سیستم هم‌زمان دیتابیس مشترک را ارتقا دهند،
                // فقط اولی ارتقا می‌دهد و بقیه نسخهٔ جدید را می‌بینند.
                db.Execute("BEGIN IMMEDIATE;");
                try
                {
                    var current = GetSchemaVersion(db);
                    if (current < CurrentSchemaVersion)
                    {
                        Migrate(db, current);
                        SetSchemaVersion(db, CurrentSchemaVersion);
                    }
                    db.Execute("COMMIT;");
                }
                catch
                {
                    try { db.Execute("ROLLBACK;"); } catch { /* ignore */ }
                    throw;
                }
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.Error("ساخت پایگاه داده ناموفق بود.", ex);
            return Result.Failure($"ساخت پایگاه داده ناموفق بود: {ex.Message}");
        }
    }

    private static int GetSchemaVersion(IDbConnection db)
    {
        var exists = db.ExecuteScalar<string?>(
            "SELECT name FROM sqlite_master WHERE type='table' AND name='SchemaVersion';");
        return exists is null ? 0 : db.ExecuteScalar<int>("SELECT Version FROM SchemaVersion LIMIT 1;");
    }

    private static void SetSchemaVersion(IDbConnection db, int version)
    {
        db.Execute("DELETE FROM SchemaVersion;");
        db.Execute("INSERT INTO SchemaVersion(Version) VALUES (@version);", new { version });
    }

    /// <summary>محل اعمال تغییرات اسکیما در نسخه‌های بعدی.</summary>
    private void Migrate(IDbConnection db, int fromVersion)
    {
        if (fromVersion < 2)
        {
            // افزودن جدول‌های یادآور برای دیتابیس‌های ساخته‌شده پیش از این نسخه.
            db.Execute(@"
CREATE TABLE IF NOT EXISTS Reminders (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    Title       TEXT NOT NULL,
    Description TEXT,
    DayOfMonth  INTEGER NOT NULL,
    IsActive    INTEGER NOT NULL DEFAULT 1,
    CreatedAt   TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS ReminderCompletions (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    ReminderId  INTEGER NOT NULL,
    YearMonth   TEXT NOT NULL,
    CompletedAt TEXT NOT NULL,
    CompletedBy TEXT,
    FOREIGN KEY (ReminderId) REFERENCES Reminders(Id) ON DELETE CASCADE,
    UNIQUE(ReminderId, YearMonth)
);
CREATE TABLE IF NOT EXISTS ReminderNotifications (
    ReminderId    INTEGER NOT NULL,
    YearMonth     TEXT NOT NULL,
    NotifiedAt    TEXT NOT NULL,
    PRIMARY KEY (ReminderId, YearMonth),
    FOREIGN KEY (ReminderId) REFERENCES Reminders(Id) ON DELETE CASCADE
);");
        }

        if (fromVersion < 3)
        {
            // ستون جدید برای ردیف‌های «ثبت دستی شماره» که از ابزار شناور (خارج از صدور نامه)
            // یا از خود برنامه، بدون کارمند/قالب ثبت می‌شوند. فقط برای رزرو/مستندسازی شماره.
            db.Execute("ALTER TABLE Letters ADD COLUMN IsManualEntry INTEGER NOT NULL DEFAULT 0;");
        }

        if (fromVersion < 4)
        {
            // بخش «پذیرش نیروی جدید»: گروه‌ها، کتابخانهٔ فایل‌ها، پیوند فایل‌ها به گروه‌ها و سوابق پذیرش.
            db.Execute(OnboardingSchemaSql);
            SeedOnboardingGroups(db);
        }

        if (fromVersion < 5)
        {
            // کار چند سیستم و حالت اضطراری (ستون OfflineStation و جدول‌های همگام‌سازی).
            ApplySharingSchema(db);
        }

        if (fromVersion < 6)
        {
            // بخش «آشپزخانه»: کارگاه‌ها، آمار روزانهٔ غذا، سفارشات و سابقهٔ تغییرات پس از چاپ.
            ApplyKitchenSchema(db);
        }

        if (fromVersion < 7)
        {
            // بخش «مأموریت»: کارگاه‌ها/رؤسا و سوابق حکم‌های مأموریت.
            ApplyMissionSchema(db);
        }
    }

    /// <summary>گروه‌های پیش‌فرض پذیرش؛ فقط اگر هیچ گروهی وجود نداشته باشد.</summary>
    private static void SeedOnboardingGroups(IDbConnection db)
    {
        var count = db.ExecuteScalar<long>("SELECT COUNT(*) FROM OnboardingGroups;");
        if (count > 0) return;

        db.Execute("INSERT INTO OnboardingGroups (Name, SortOrder, IsActive) VALUES ('نیروی قراردادی', 1, 1);");
        db.Execute("INSERT INTO OnboardingGroups (Name, SortOrder, IsActive) VALUES ('کارشناس وظیفه', 2, 1);");
    }

    private static void CreateSchema(IDbConnection db)
    {
        db.Execute(SchemaSql);
        db.Execute(OnboardingSchemaSql);
        ApplySharingSchema(db);
        ApplyKitchenSchema(db);
        ApplyMissionSchema(db);
    }

    /// <summary>
    /// اطمینان از وجود جدول‌های مأموریت (برای کپی محلی قدیمی‌تر هنگام شروع حالت قطع شبکه). بی‌خطر و تکرارپذیر.
    /// </summary>
    public static void EnsureMissionSchema(IDbConnection db, IDbTransaction? tx) => ApplyMissionSchema(db, tx);

    /// <summary>نسخهٔ ۷: بخش مأموریت.</summary>
    private static void ApplyMissionSchema(IDbConnection db, IDbTransaction? tx = null)
    {
        db.Execute(@"
CREATE TABLE IF NOT EXISTS MissionWorkshops (
    Id        INTEGER PRIMARY KEY AUTOINCREMENT,
    Name      TEXT NOT NULL,
    HeadName  TEXT NOT NULL DEFAULT '',
    SortOrder INTEGER NOT NULL DEFAULT 0,
    IsActive  INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS Missions (
    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
    LetterId     INTEGER,
    LetterNumber TEXT NOT NULL,
    IssueDate    TEXT NOT NULL,
    EmployeeId   INTEGER,
    FullName     TEXT NOT NULL,
    NationalId   TEXT,
    FromDate     TEXT NOT NULL,
    ToDate       TEXT NOT NULL,
    Days         INTEGER NOT NULL,
    Origin       TEXT NOT NULL,
    Destination  TEXT NOT NULL,
    RoundTrip    INTEGER NOT NULL DEFAULT 1,
    Purpose      TEXT,
    Companions   TEXT,
    Vehicles     TEXT NOT NULL DEFAULT '',
    Plate        TEXT,
    WorkshopName TEXT,
    HeadName     TEXT,
    Notes        TEXT,
    TemplateName TEXT,
    DocPath      TEXT,
    CreatedAtUtc TEXT NOT NULL,
    CreatedBy    TEXT
);
CREATE INDEX IF NOT EXISTS IX_Missions_FromDate ON Missions(FromDate);", transaction: tx);
    }

    /// <summary>
    /// نسخهٔ ۶: بخش آشپزخانه.
    ///   ● KitchenWorkshops: کارگاه‌ها و نام برگهٔ اکسل ماهانهٔ هرکدام.
    ///   ● KitchenDays: یک ردیف برای هر روز (توضیحات، سفارشات، وضعیت چاپ).
    ///   ● KitchenCounts: تعداد صبحانه/ناهار/شام هر کارگاه در هر روز.
    ///   ● KitchenChanges: سابقهٔ عددهایی که بعد از چاپ تغییر کرده‌اند.
    /// </summary>
    private static void ApplyKitchenSchema(IDbConnection db)
    {
        db.Execute(@"
CREATE TABLE IF NOT EXISTS KitchenWorkshops (
    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
    Name       TEXT NOT NULL,
    SheetName  TEXT NOT NULL DEFAULT '',
    SortOrder  INTEGER NOT NULL DEFAULT 0,
    IsActive   INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS KitchenDays (
    Id               INTEGER PRIMARY KEY AUTOINCREMENT,
    Day              TEXT NOT NULL UNIQUE,
    Note             TEXT NOT NULL DEFAULT '',
    ExtrasMask       INTEGER NOT NULL DEFAULT 0,
    PrintCount       INTEGER NOT NULL DEFAULT 0,
    LastPrintedAt    TEXT,
    EditedAfterPrint INTEGER NOT NULL DEFAULT 0,
    UpdatedAtUtc     TEXT NOT NULL,
    UpdatedBy        TEXT
);

CREATE TABLE IF NOT EXISTS KitchenCounts (
    DayId        INTEGER NOT NULL REFERENCES KitchenDays(Id) ON DELETE CASCADE,
    WorkshopId   INTEGER NOT NULL,
    WorkshopName TEXT NOT NULL,
    SortOrder    INTEGER NOT NULL DEFAULT 0,
    Breakfast    INTEGER NOT NULL DEFAULT 0,
    Lunch        INTEGER NOT NULL DEFAULT 0,
    Dinner       INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (DayId, WorkshopId)
);

CREATE TABLE IF NOT EXISTS KitchenChanges (
    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
    Day          TEXT NOT NULL,
    WorkshopName TEXT NOT NULL,
    OldValues    TEXT NOT NULL,
    NewValues    TEXT NOT NULL,
    ChangedAtUtc TEXT NOT NULL,
    ChangedBy    TEXT
);
CREATE INDEX IF NOT EXISTS IX_KitchenChanges_Day ON KitchenChanges(Day);");

        // کارگاه‌های پیش‌فرض (از برگهٔ آمار روزانهٔ فعلی)؛ فقط اگر هیچ کارگاهی تعریف نشده باشد.
        if (db.ExecuteScalar<long>("SELECT COUNT(*) FROM KitchenWorkshops;") == 0)
        {
            var names = new[]
            {
                "آمادگاه پشتیبانی", "اسکله نفتی", "اجاره شناورها", "سینکرولیفت",
                "ستاد بندرعباس", "پردیس۵", "پردیس۲", "اسکله حقانی"
            };
            for (var i = 0; i < names.Length; i++)
                db.Execute("INSERT INTO KitchenWorkshops (Name, SheetName, SortOrder, IsActive) VALUES (@n, @n, @o, 1);",
                    new { n = names[i], o = i + 1 });
        }
    }

    /// <summary>
    /// نسخهٔ ۵: کار چند سیستم روی پوشهٔ مشترک و حالت اضطراری.
    ///   ● Letters.OfflineStation: شمارهٔ سیستمی که نامه را در حالت اضطراری صادر کرده (وگرنه NULL).
    ///   ● Stations: فهرست سیستم‌های متصل (شمارهٔ ۱، ۲، ۳ ...).
    ///   ● OfflineSequences: شمارندهٔ جداگانهٔ هر سیستم برای حالت اضطراری.
    ///   ● SyncBatches: دسته‌های همگام‌شده؛ تضمین می‌کند هیچ دسته‌ای دو بار ثبت نشود.
    /// </summary>
    private static void ApplySharingSchema(IDbConnection db)
    {
        var hasColumn = db.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM pragma_table_info('Letters') WHERE name = 'OfflineStation';");
        if (hasColumn == 0)
            db.Execute("ALTER TABLE Letters ADD COLUMN OfflineStation INTEGER;");

        db.Execute(@"
CREATE TABLE IF NOT EXISTS Stations (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    StationKey  TEXT NOT NULL UNIQUE,
    Name        TEXT,
    MachineName TEXT,
    LastSeenUtc TEXT,
    AppVersion  TEXT,
    CreatedAt   TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS OfflineSequences (
    StationId  INTEGER NOT NULL,
    JalaliYear INTEGER NOT NULL,
    LastSerial INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (StationId, JalaliYear)
);

CREATE TABLE IF NOT EXISTS SyncBatches (
    BatchId      TEXT PRIMARY KEY,
    StationId    INTEGER,
    AppliedAtUtc TEXT NOT NULL,
    LetterCount  INTEGER NOT NULL DEFAULT 0,
    Details      TEXT
);");
    }

    private void SeedData(IDbConnection db)
    {
        // کاربر مدیر پیش‌فرض؛ برنامه در اولین ورود، تغییر رمز را اجباری می‌کند.
        var (hash, salt) = _hasher.Hash("admin123");
        db.Execute(@"
INSERT INTO AppUsers (Username, PasswordHash, Salt, Role, IsActive, CreatedAt)
VALUES ('admin', @hash, @salt, 'Admin', 1, @now);",
            new { hash, salt, now = DateTime.UtcNow.ToString("o") });

        // تنظیمات پیش‌فرض
        var defaults = new Dictionary<string, string>
        {
            [SettingKeys.CompanyName] = "شرکت نمونه",
            [SettingKeys.LogoPath] = "",
            [SettingKeys.ExcelPath] = "",
            [SettingKeys.TemplatesFolder] = AppPaths.DefaultTemplatesFolder,
            [SettingKeys.OutputFolder] = AppPaths.DefaultOutputFolder,
            [SettingKeys.BackupFolder] = AppPaths.DefaultBackupFolder,
            [SettingKeys.DefaultPrinter] = "",
            [SettingKeys.NumberFormat] = "{year}/{serial:00000}",
            [SettingKeys.Theme] = "Light",
            [SettingKeys.UsePersianDigits] = "true",
            [SettingKeys.ArchivePdfEnabled] = "true",
            [SettingKeys.AutoImportOnStartup] = "false",
            [SettingKeys.AdminLockMinutes] = "15",
            [SettingKeys.MustChangePassword] = "true"
        };

        foreach (var kv in defaults)
        {
            db.Execute("INSERT INTO Settings (Key, Value, UpdatedAt) VALUES (@Key, @Value, @Now);",
                new { Key = kv.Key, Value = kv.Value, Now = DateTime.UtcNow.ToString("o") });
        }

        // نگاشت ستون‌های استاندارد Excel به کلیدهای Placeholder
        var mappings = new (string Header, string Key, string Display, bool Core, int Sort)[]
        {
            ("کد پرسنلی",    "کد_پرسنلی",    "کد پرسنلی",    true, 1),
            ("شماره عضویت",  "شماره_عضویت",  "شماره عضویت",  true, 2),
            ("نام",          "نام",          "نام",          true, 3),
            ("نام خانوادگی", "نام_خانوادگی", "نام خانوادگی", true, 4),
            ("نام پدر",      "نام_پدر",      "نام پدر",      true, 5),
            ("کد ملی",       "کد_ملی",       "کد ملی",       true, 6),
            ("سمت",          "سمت",          "سمت",          true, 7),
            ("واحد",         "واحد",         "واحد",         true, 8),
            ("شماره تماس",   "شماره_تماس",   "شماره تماس",   true, 9),
            ("تاریخ استخدام","تاریخ_استخدام","تاریخ استخدام",true, 10),
            // فیلدهای اضافی پرکاربرد در قالب‌های گواهی عضویت و حکم ماموریت
            // (غیر Core: در ExtraDataJson ذخیره می‌شوند و در قالب‌ها قابل استفاده‌اند)
            ("محل صدور",     "محل_صدور",     "محل صدور",     false, 11),
            ("تاریخ تولد",   "تاریخ_تولد",   "تاریخ تولد",   false, 12),
            ("شماره شناسنامه","شماره_شناسنامه","شماره شناسنامه",false, 13),
            ("نوع عضویت",    "نوع_عضویت",    "نوع عضویت",    false, 14)
        };

        foreach (var m in mappings)
        {
            db.Execute(@"
INSERT INTO ColumnMappings (ExcelHeader, PlaceholderKey, DisplayName, IsCore, SortOrder)
VALUES (@Header, @Key, @Display, @Core, @Sort);",
                new { m.Header, m.Key, m.Display, Core = m.Core ? 1 : 0, m.Sort });
        }

        // شمارنده سال جاری
        db.Execute(@"
INSERT INTO NumberSequences (JalaliYear, LastSerial, Format, UpdatedAt)
VALUES (@year, 0, '{year}/{serial:00000}', @now);",
            new { year = PersianDate.CurrentYear, now = DateTime.UtcNow.ToString("o") });

        SeedOnboardingGroups(db);
    }

    /// <summary>جدول‌های بخش «پذیرش نیروی جدید» (هم برای نصب تازه و هم برای ارتقا).</summary>
    private const string OnboardingSchemaSql = @"
CREATE TABLE IF NOT EXISTS OnboardingGroups (
    Id        INTEGER PRIMARY KEY AUTOINCREMENT,
    Name      TEXT NOT NULL,
    SortOrder INTEGER NOT NULL DEFAULT 0,
    IsActive  INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS OnboardingFiles (
    Id               INTEGER PRIMARY KEY AUTOINCREMENT,
    Title            TEXT NOT NULL,
    StoredFileName   TEXT NOT NULL,
    OriginalFileName TEXT NOT NULL,
    Extension        TEXT NOT NULL,
    Kind             INTEGER NOT NULL DEFAULT 0,
    Paper            INTEGER NOT NULL DEFAULT 0,
    Copies           INTEGER NOT NULL DEFAULT 1,
    IsActive         INTEGER NOT NULL DEFAULT 1,
    PlaceholdersText TEXT,
    CreatedAt        TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS OnboardingGroupFiles (
    GroupId INTEGER NOT NULL REFERENCES OnboardingGroups(Id) ON DELETE CASCADE,
    FileId  INTEGER NOT NULL REFERENCES OnboardingFiles(Id)  ON DELETE CASCADE,
    PRIMARY KEY (GroupId, FileId)
);

CREATE TABLE IF NOT EXISTS OnboardingRecords (
    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
    GroupId      INTEGER,
    GroupName    TEXT NOT NULL,
    FullName     TEXT NOT NULL,
    NationalId   TEXT,
    FieldsJson   TEXT NOT NULL,
    FilesJson    TEXT NOT NULL,
    OutputFolder TEXT,
    FileCount    INTEGER NOT NULL DEFAULT 0,
    CreatedAt    TEXT NOT NULL,
    CreatedBy    TEXT
);
CREATE INDEX IF NOT EXISTS IX_OnbRec_Date ON OnboardingRecords(CreatedAt);
";

    /// <summary>اسکریپت کامل ساخت اسکیما.</summary>
    private const string SchemaSql = @"
CREATE TABLE SchemaVersion (Version INTEGER NOT NULL);

CREATE TABLE Employees (
    Id              INTEGER PRIMARY KEY AUTOINCREMENT,
    PersonnelCode   TEXT,
    MembershipNo    TEXT,
    FirstName       TEXT NOT NULL,
    LastName        TEXT NOT NULL,
    FatherName      TEXT,
    NationalId      TEXT,
    Position        TEXT,
    Unit            TEXT,
    Phone           TEXT,
    HireDate        TEXT,
    ExtraDataJson   TEXT,
    RowHash         TEXT,
    IsActive        INTEGER NOT NULL DEFAULT 1,
    ImportedAt      TEXT NOT NULL
);
CREATE INDEX IX_Emp_National   ON Employees(NationalId);
CREATE INDEX IX_Emp_Membership ON Employees(MembershipNo);
CREATE INDEX IX_Emp_Name       ON Employees(LastName, FirstName);

CREATE TABLE ColumnMappings (
    Id             INTEGER PRIMARY KEY AUTOINCREMENT,
    ExcelHeader    TEXT NOT NULL UNIQUE,
    PlaceholderKey TEXT NOT NULL,
    DisplayName    TEXT NOT NULL,
    IsCore         INTEGER NOT NULL DEFAULT 0,
    SortOrder      INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE LetterTemplates (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    Title         TEXT NOT NULL,
    FileName      TEXT NOT NULL,
    Category      TEXT,
    DefaultCopies INTEGER NOT NULL DEFAULT 1,
    IsActive      INTEGER NOT NULL DEFAULT 1,
    LastScannedAt TEXT,
    CreatedAt     TEXT NOT NULL
);
CREATE UNIQUE INDEX IX_Tpl_File ON LetterTemplates(FileName);

CREATE TABLE TemplatePlaceholders (
    Id             INTEGER PRIMARY KEY AUTOINCREMENT,
    TemplateId     INTEGER NOT NULL REFERENCES LetterTemplates(Id) ON DELETE CASCADE,
    PlaceholderKey TEXT NOT NULL,
    IsRequired     INTEGER NOT NULL DEFAULT 1,
    UNIQUE(TemplateId, PlaceholderKey)
);

CREATE TABLE NumberSequences (
    JalaliYear  INTEGER PRIMARY KEY,
    LastSerial  INTEGER NOT NULL DEFAULT 0,
    Format      TEXT    NOT NULL DEFAULT '{year}/{serial:00000}',
    UpdatedAt   TEXT    NOT NULL
);

CREATE TABLE Letters (
    Id                INTEGER PRIMARY KEY AUTOINCREMENT,
    LetterNumber      TEXT    NOT NULL UNIQUE,
    JalaliYear        INTEGER NOT NULL,
    Serial            INTEGER NOT NULL,
    IssuedAtUtc       TEXT    NOT NULL,
    JalaliDate        TEXT    NOT NULL,
    IssuedTime        TEXT    NOT NULL,
    EmployeeId        INTEGER REFERENCES Employees(Id) ON DELETE SET NULL,
    SnapFirstName     TEXT,
    SnapLastName      TEXT,
    SnapNationalId    TEXT,
    SnapMembershipNo  TEXT,
    SnapPosition      TEXT,
    SnapUnit          TEXT,
    TemplateId        INTEGER REFERENCES LetterTemplates(Id) ON DELETE SET NULL,
    SnapTemplateTitle TEXT NOT NULL,
    DataSnapshotJson  TEXT,
    PrintCount        INTEGER NOT NULL DEFAULT 0,
    LastPrintedAt     TEXT,
    ArchivePdfPath    TEXT,
    Description       TEXT,
    IsManualEntry     INTEGER NOT NULL DEFAULT 0,
    IsDeleted         INTEGER NOT NULL DEFAULT 0,
    DeletedAt         TEXT,
    DeletedBy         TEXT,
    UNIQUE(JalaliYear, Serial)
);
CREATE INDEX IX_Let_Date ON Letters(JalaliDate);
CREATE INDEX IX_Let_Nid  ON Letters(SnapNationalId);
CREATE INDEX IX_Let_Tpl  ON Letters(TemplateId);

CREATE TABLE PrintJobs (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    LetterId    INTEGER NOT NULL REFERENCES Letters(Id) ON DELETE CASCADE,
    PrinterName TEXT,
    Copies      INTEGER NOT NULL DEFAULT 1,
    PrintedAt   TEXT NOT NULL,
    Status      TEXT NOT NULL,
    ErrorText   TEXT
);

CREATE TABLE Settings (
    Key       TEXT PRIMARY KEY,
    Value     TEXT,
    UpdatedAt TEXT
);

CREATE TABLE AppUsers (
    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
    Username     TEXT NOT NULL UNIQUE,
    PasswordHash TEXT NOT NULL,
    Salt         TEXT NOT NULL,
    Role         TEXT NOT NULL,
    IsActive     INTEGER NOT NULL DEFAULT 1,
    CreatedAt    TEXT NOT NULL
);

CREATE TABLE AuditLog (
    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
    ActionType TEXT NOT NULL,
    EntityType TEXT,
    EntityId   INTEGER,
    UserName   TEXT,
    OccurredAt TEXT NOT NULL,
    Details    TEXT
);
CREATE INDEX IX_Audit_Date ON AuditLog(OccurredAt);

-- یادآورهای ماهانهٔ تکرارشونده (مثلاً «روز ۲۰ هر ماه: پر کردن فرم سپهر»)
CREATE TABLE Reminders (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    Title       TEXT NOT NULL,
    Description TEXT,
    DayOfMonth  INTEGER NOT NULL,   -- ۱ تا ۳۱؛ اگر ماه کوتاه‌تر بود، آخرین روز ماه در نظر گرفته می‌شود
    IsActive    INTEGER NOT NULL DEFAULT 1,
    CreatedAt   TEXT NOT NULL
);

-- ثبت انجام‌شدن هر یادآور در هر ماه به‌طور جداگانه؛ با شروع ماه جدید خودکار پاک (تیک نخورده) دیده می‌شود
CREATE TABLE ReminderCompletions (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    ReminderId  INTEGER NOT NULL,
    YearMonth   TEXT NOT NULL,      -- قالب ""YYYY-MM"" میلادی، فقط برای کلید یکتای داخلی
    CompletedAt TEXT NOT NULL,
    CompletedBy TEXT,
    FOREIGN KEY (ReminderId) REFERENCES Reminders(Id) ON DELETE CASCADE,
    UNIQUE(ReminderId, YearMonth)
);

-- آخرین باری که هر یادآور به کاربر نمایش/اعلان داده شده، تا در یک ماه دوبار مزاحم نشود
CREATE TABLE ReminderNotifications (
    ReminderId    INTEGER NOT NULL,
    YearMonth     TEXT NOT NULL,
    NotifiedAt    TEXT NOT NULL,
    PRIMARY KEY (ReminderId, YearMonth),
    FOREIGN KEY (ReminderId) REFERENCES Reminders(Id) ON DELETE CASCADE
);
";
}
