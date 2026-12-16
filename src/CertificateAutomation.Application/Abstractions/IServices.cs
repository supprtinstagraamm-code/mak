using CertificateAutomation.Application.Dtos;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CertificateAutomation.Domain.Enums;

namespace CertificateAutomation.Application.Abstractions;

/// <summary>بارگذاری اطلاعات کارکنان از فایل Excel.</summary>
public interface IEmployeeImportService
{
    Task<Result<ImportResult>> ImportAsync(string excelPath, CancellationToken ct = default);
}

/// <summary>اسکن قالب‌های Word و شناسایی Placeholderها.</summary>
public interface ITemplateScanner
{
    /// <summary>استخراج کلیدهای {{...}} از یک فایل Word.</summary>
    Result<IReadOnlyList<string>> ScanPlaceholders(string docxPath);

    /// <summary>همگام‌سازی پوشه قالب‌ها با پایگاه داده.</summary>
    Task<Result<int>> SyncTemplatesFolderAsync(string folder, CancellationToken ct = default);
}

/// <summary>موتور جایگزینی Placeholder در فایل Word.</summary>
public interface ITemplateEngine
{
    /// <summary>
    /// یک کپی از قالب می‌سازد و تمام Placeholderها را با مقادیر داده‌شده جایگزین می‌کند.
    /// کلیدها بدون آکولاد ارسال می‌شوند.
    /// </summary>
    Result<string> Fill(string templatePath, string outputPath, IReadOnlyDictionary<string, string> values);
}

/// <summary>تولید شماره نامه به‌صورت اتمیک و بدون تکرار.</summary>
public interface INumberGenerator
{
    /// <summary>شماره بعدی را بدون مصرف کردن آن، فقط برای نمایش، برمی‌گرداند.</summary>
    Task<string> PeekNextAsync(CancellationToken ct = default);

    /// <summary>آخرین سریال ثبت‌شده سال جاری.</summary>
    Task<int> GetLastSerialAsync(int jalaliYear, CancellationToken ct = default);

    /// <summary>تغییر دستی شمارنده. فقط برای مدیر.</summary>
    Task<Result> SetLastSerialAsync(int jalaliYear, int lastSerial, string byUser, CancellationToken ct = default);

    /// <summary>ساخت رشتهٔ شمارهٔ نامه از سال و سریال، با همان قالب تنظیمات (برای نمایش پیش‌نمایش).</summary>
    string FormatNumber(int jalaliYear, int serial);

    /// <summary>
    /// true یعنی برنامه در حالت اضطراری است و شماره‌ها با پیش‌شمارهٔ همین سیستم و از شمارندهٔ
    /// جداگانهٔ آن صادر می‌شوند (تغییر دستی شماره با + و − در این حالت معنا ندارد).
    /// </summary>
    bool IsOfflineNumbering { get; }
}

/// <summary>سرویس اصلی صدور نامه: شماره‌گذاری، تولید سند، ثبت سابقه و چاپ.</summary>
public interface ILetterIssueService
{
    /// <summary>ساخت فهرست فیلدهای یک قالب برای یک شخص، جهت نمایش پیش‌نمایش.</summary>
    Task<Result<IReadOnlyList<PlaceholderField>>> BuildFieldsAsync(long employeeId, long templateId, CancellationToken ct = default);

    /// <summary>صدور نهایی نامه. شماره فقط در همین مرحله مصرف می‌شود.</summary>
    Task<Result<IssuedLetterResult>> IssueAsync(IssueLetterRequest request, CancellationToken ct = default);

    /// <summary>چاپ مجدد یک نامه با همان شماره و همان مقادیر قبلی.</summary>
    Task<Result<IssuedLetterResult>> ReprintAsync(long letterId, string? printerName, int copies, string? letterNumber = null, CancellationToken ct = default);

    /// <summary>چاپ یک سند تولیدشده و ثبت سابقهٔ چاپ. شمارندهٔ چاپ نامه افزایش می‌یابد.</summary>
    /// <param name="letterNumber">
    /// شمارهٔ نامه؛ اگر داده شود، نامه با شماره‌اش پیدا می‌شود (نه فقط شناسه). این برای وقتی است که
    /// بین صدور و چاپ، کارهای حالت قطع شبکه به پوشهٔ مشترک منتقل شده و شناسهٔ نامه عوض شده باشد.
    /// </param>
    Task<Result> PrintDocumentAsync(long letterId, string documentPath, string? printerName, int copies, string? letterNumber = null, CancellationToken ct = default);

    /// <summary>ساخت خروجی PDF از یک نامه و ذخیرهٔ مسیر آن.</summary>
    Task<Result<string>> ExportPdfAsync(long letterId, string docxPath, string? letterNumber = null, CancellationToken ct = default);

    /// <summary>
    /// «ثبت دستی شماره»: فقط شمارهٔ بعدی را به‌صورت اتمیک رزرو و در سوابق ثبت می‌کند،
    /// بدون کارمند، قالب یا سند Word. برای نامه‌هایی که بیرون از این سامانه (دستی) نوشته
    /// شده‌اند؛ تا شمارنده یکی باقی بماند و در «سوابق نامه‌ها» هم دیده شود.
    /// همچنین یک سطر به فایل اکسل ثبت‌های دستی اضافه می‌کند (در صورت دسترس بودن فایل).
    /// </summary>
    Task<Result<ManualNumberResult>> IssueManualNumberAsync(string description, string? registeredBy, CancellationToken ct = default);
}

/// <summary>تبدیل سند Word به PDF و چاپ آن.</summary>
public interface IDocumentRenderer
{
    /// <summary>موتور موجود روی این سیستم.</summary>
    RendererKind Kind { get; }

    /// <summary>آیا این موتور روی سیستم فعلی قابل استفاده است.</summary>
    bool IsAvailable { get; }

    Task<Result<string>> ConvertToPdfAsync(string docxPath, string pdfPath, CancellationToken ct = default);
    Task<Result> PrintAsync(string documentPath, string? printerName, int copies, CancellationToken ct = default);

    /// <summary>
    /// چاپ چند فایل پشت‌سرهم در یک نوبت (مثلاً پروندهٔ پذیرش). نتیجه به ترتیب فایل‌ها برمی‌گردد.
    /// پیش‌فرض: یکی‌یکی با PrintAsync؛ موتور Word همه را با یک بار باز کردن Word چاپ می‌کند.
    /// </summary>
    async Task<IReadOnlyList<Result>> PrintManyAsync(IReadOnlyList<PrintItem> items, string? printerName, CancellationToken ct = default)
    {
        var results = new List<Result>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await PrintAsync(item.Path, printerName, item.Copies, ct));
        }
        return results;
    }
}

/// <summary>یک فایل برای چاپ دسته‌ای.</summary>
public sealed record PrintItem(string Path, int Copies);

/// <summary>دسترسی به چاپگرهای ویندوز.</summary>
public interface IPrintService
{
    IReadOnlyList<string> GetPrinters();
    string? GetSystemDefaultPrinter();
    Task<Result> PrintAsync(string documentPath, string? printerName, int copies, CancellationToken ct = default);

    /// <summary>چاپ چند فایل Word پشت‌سرهم در یک نوبت؛ نتیجه به ترتیب فایل‌ها.</summary>
    Task<IReadOnlyList<Result>> PrintManyAsync(IReadOnlyList<PrintItem> items, string? printerName, CancellationToken ct = default);
}

/// <summary>تهیه و بازیابی نسخه پشتیبان.</summary>
public interface IBackupService
{
    Task<Result<string>> CreateBackupAsync(string? targetFolder = null, CancellationToken ct = default);
    Task<Result> RestoreBackupAsync(string zipPath, CancellationToken ct = default);
    IReadOnlyList<string> ListBackups(string folder);
}

/// <summary>
/// ثبت سطر «ثبت دستی شماره» در یک فایل اکسل مجزا (ManualNumbers.xlsx)، به‌عنوان
/// سابقهٔ قابل‌پیگیری و قابل‌چاپ بیرون از دیتابیس. اگر فایل در لحظهٔ نوشتن باز باشد
/// (مثلاً کاربر در حال نگاه کردن به آن در Excel است)، خطا را برمی‌گرداند ولی
/// باعث شکست خودِ ثبت شماره نمی‌شود — صدا زننده این را فقط به‌صورت هشدار نشان می‌دهد.
/// </summary>
public interface IManualNumberLogService
{
    /// <summary>مسیر کامل فایل اکسل.</summary>
    string ExcelFilePath { get; }

    Result AppendEntry(
        string jalaliDate, string time, string letterNumber,
        int jalaliYear, int serial, string description, string? registeredBy);
}

/// <summary>هش و بررسی رمز عبور.</summary>
public interface IPasswordHasher
{
    (string Hash, string Salt) Hash(string password);
    bool Verify(string password, string hash, string salt);
}

/// <summary>وضعیت ورود مدیر در جلسه جاری.</summary>
public interface IUserSession
{
    AppUser? CurrentUser { get; }
    bool IsAdmin { get; }
    string UserName { get; }

    Task<Result> LoginAsync(string username, string password, CancellationToken ct = default);
    void Logout();

    /// <summary>تمدید مهلت قفل خودکار پس از بی‌فعالیتی.</summary>
    void Touch();

    event EventHandler? SessionChanged;
}

/// <summary>
/// سرویس آمار و تحلیل داده‌های پرسنل.
/// همهٔ ستون‌های موجود (ثابت + ستون‌های Excel) را برای تحلیل در دسترس قرار می‌دهد.
/// </summary>
public interface IStatisticsService
{
    /// <summary>فهرست تمام فیلدهای قابل تحلیل، به‌همراه نام نمایشی.</summary>
    Task<IReadOnlyList<(string Key, string DisplayName)>> GetAvailableFieldsAsync(CancellationToken ct = default);

    /// <summary>بارگذاری همهٔ ردیف‌های تحلیلی (یک ردیف به ازای هر شخص فعال).</summary>
    Task<IReadOnlyList<Dtos.AnalyticsRow>> GetRowsAsync(CancellationToken ct = default);

    /// <summary>
    /// تحلیل یک یا دو فیلد. اگر فقط fieldX داده شود: توزیع فراوانی و در صورت عددی بودن،
    /// خلاصهٔ آماری. اگر fieldY هم داده شود: مقایسه/همبستگی دو متغیر.
    /// با filterField/filterValue می‌توان تحلیل را به یک زیرمجموعه محدود کرد (مثلاً یک پروژه).
    /// </summary>
    Task<Dtos.AnalysisResult> AnalyzeAsync(
        string fieldX, string? fieldY = null, int histogramBins = 8,
        string? filterField = null, string? filterValue = null, CancellationToken ct = default);

    /// <summary>
    /// چند آمار کلیدی آماده برای نمایش سریع در بالای صفحه.
    /// در صورت تعیین فیلتر، آمارها فقط برای همان زیرمجموعه محاسبه می‌شوند.
    /// </summary>
    Task<IReadOnlyList<(string Label, string Value)>> GetHighlightsAsync(
        string? filterField = null, string? filterValue = null, CancellationToken ct = default);

    /// <summary>مقادیر متمایز یک فیلد، برای ساخت فهرست فیلتر (مثلاً فهرست پروژه‌ها).</summary>
    Task<IReadOnlyList<string>> GetDistinctValuesAsync(string field, CancellationToken ct = default);
}

/// <summary>
/// مدیریت یادآورهای ماهانهٔ تکرارشونده: ساخت یک‌بار، تکرار خودکار هر ماه،
/// و تشخیص اینکه امروز باید کدام یادآورها اعلان شوند.
/// </summary>
public interface IReminderService
{
    /// <summary>فهرست همهٔ یادآورها به‌همراه وضعیت انجام‌شدن در ماه جاری.</summary>
    Task<IReadOnlyList<Domain.Entities.Reminder>> GetChecklistAsync(CancellationToken ct = default);

    Task<long> AddAsync(string title, string? description, int dayOfMonth, CancellationToken ct = default);
    Task UpdateAsync(long id, string title, string? description, int dayOfMonth, bool isActive, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);

    /// <summary>علامت زدن یادآور به‌عنوان انجام‌شده برای ماه جاری.</summary>
    Task MarkDoneAsync(long id, string byUser, CancellationToken ct = default);

    /// <summary>برداشتن علامت انجام‌شده برای ماه جاری.</summary>
    Task UnmarkDoneAsync(long id, CancellationToken ct = default);

    /// <summary>
    /// یادآورهایی که «امروز» باید اعلان شوند: روزشان با امروز تطبیق دارد، هنوز برای این ماه
    /// انجام‌شده علامت نخورده‌اند، و قبلاً در همین ماه اعلانشان نمایش داده نشده است.
    /// فراخوانی این متد، یادآورهای برگردانده‌شده را «اعلان‌شده» علامت می‌زند.
    /// </summary>
    Task<IReadOnlyList<Domain.Entities.Reminder>> GetDueForNotificationAsync(CancellationToken ct = default);
}

/// <summary>
/// ساخت خروجی گزارش (Excel یا PDF) از یک تحلیل آماری، با چیدمان کاملاً راست‌چین
/// و در صورت وجود، تصویر نمودار جاسازی‌شده در همان فایل.
/// </summary>
public interface IReportExportService
{
    Task<Result<string>> ExportExcelAsync(Dtos.ReportExportRequest request, CancellationToken ct = default);
    Task<Result<string>> ExportPdfAsync(Dtos.ReportExportRequest request, CancellationToken ct = default);
}
