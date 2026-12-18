using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;

namespace CertificateAutomation.Application.Abstractions;

/// <summary>یک ردیف برگهٔ آمار روزانه: کارگاه و تعداد سه وعده.</summary>
public class KitchenDayRow
{
    public long WorkshopId { get; set; }
    public string WorkshopName { get; set; } = string.Empty;
    public int Breakfast { get; set; }
    public int Lunch { get; set; }
    public int Dinner { get; set; }
}

/// <summary>آمار غذای یک روز (همان برگهٔ A5 آشپزخانه).</summary>
public class KitchenDaySheet
{
    /// <summary>تاریخ شمسی yyyy/MM/dd (ارقام انگلیسی).</summary>
    public string Day { get; set; } = string.Empty;
    public string WeekDay { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public int ExtrasMask { get; set; }
    public List<KitchenDayRow> Rows { get; set; } = new();

    /// <summary>آیا این روز قبلاً ذخیره شده است؟</summary>
    public bool IsSaved { get; set; }
    public int PrintCount { get; set; }
    public string? LastPrintedAt { get; set; }

    /// <summary>بعد از چاپ، عددی تغییر کرده است (نسخهٔ آشپزخانه با سامانه فرق دارد مگر دوباره چاپ شود).</summary>
    public bool EditedAfterPrint { get; set; }
    public string? UpdatedBy { get; set; }
    public string? UpdatedAt { get; set; }

    public int TotalBreakfast => Rows.Sum(r => r.Breakfast);
    public int TotalLunch => Rows.Sum(r => r.Lunch);
    public int TotalDinner => Rows.Sum(r => r.Dinner);
}

/// <summary>خلاصهٔ یک روز در فهرست ماهانه.</summary>
public class KitchenDaySummary
{
    public string Day { get; set; } = string.Empty;
    public string WeekDay { get; set; } = string.Empty;
    public bool HasData { get; set; }
    public int Breakfast { get; set; }
    public int Lunch { get; set; }
    public int Dinner { get; set; }
    public int ExtrasMask { get; set; }
    public int PrintCount { get; set; }
    public bool EditedAfterPrint { get; set; }
}

/// <summary>یک تغییر عدد پس از چاپ (برای سابقه).</summary>
public class KitchenChange
{
    public string Day { get; set; } = string.Empty;
    public string WorkshopName { get; set; } = string.Empty;
    public string OldValues { get; set; } = string.Empty;
    public string NewValues { get; set; } = string.Empty;
    public string ChangedAt { get; set; } = string.Empty;
    public string? ChangedBy { get; set; }
}

/// <summary>توضیحات ثابت پایین برگه (توضیحات ۱ تا ۴).</summary>
public class KitchenNotes
{
    public string[] Lines { get; set; } = { "", "", "", "" };
}

public interface IKitchenService
{
    Task<IReadOnlyList<KitchenWorkshop>> GetWorkshopsAsync(bool includeInactive, CancellationToken ct = default);

    /// <summary>ذخیرهٔ فهرست کارگاه‌ها (افزودن، ویرایش، ترتیب). کارگاهی که سابقه دارد حذف نمی‌شود، غیرفعال می‌شود.</summary>
    Task<Result> SaveWorkshopsAsync(IReadOnlyList<KitchenWorkshop> workshops, IReadOnlyCollection<long> removedIds, CancellationToken ct = default);

    KitchenNotes GetNotes();
    Task<Result> SaveNotesAsync(KitchenNotes notes, CancellationToken ct = default);

    /// <summary>آمار یک روز؛ اگر ثبت نشده، برگهٔ خالی با کارگاه‌های فعال.</summary>
    Task<KitchenDaySheet> GetDayAsync(string day, CancellationToken ct = default);

    /// <summary>ذخیرهٔ آمار یک روز. اگر قبلاً چاپ شده و عددی تغییر کرده، سابقهٔ تغییر ثبت می‌شود.</summary>
    Task<Result<KitchenDaySheet>> SaveDayAsync(KitchenDaySheet sheet, string? user, CancellationToken ct = default);

    /// <summary>ساخت فایل Word برگهٔ A5 آشپزخانه؛ مسیر فایل برمی‌گردد.</summary>
    Task<Result<string>> BuildPrintDocumentAsync(string day, CancellationToken ct = default);

    /// <summary>ثبت «چاپ شد» برای یک روز.</summary>
    Task MarkPrintedAsync(string day, CancellationToken ct = default);

    Task<IReadOnlyList<KitchenDaySummary>> GetMonthAsync(int year, int month, CancellationToken ct = default);

    /// <summary>ذخیرهٔ سفارشات (اقلام هر وعده) برای چند روز.</summary>
    Task<Result> SaveExtrasAsync(IReadOnlyDictionary<string, int> masksByDay, string? user, CancellationToken ct = default);

    Task<IReadOnlyList<KitchenChange>> GetChangesAsync(string day, CancellationToken ct = default);

    /// <summary>آمار همان روز هفتهٔ قبل (برای هشدار عدد غیرعادی).</summary>
    Task<KitchenDaySheet?> GetSavedDayAsync(string day, CancellationToken ct = default);
}

/// <summary>نقش یک برگه در اکسل ماهانه.</summary>
public enum KitchenSheetRole
{
    /// <summary>برگه‌ای که برنامه به آن دست نمی‌زند (مثل «اطلاعات»).</summary>
    Other,
    /// <summary>برگهٔ آمار یک کارگاه.</summary>
    Workshop,
    /// <summary>برگهٔ «مجموع»: جمع همهٔ کارگاه‌ها در هر روز.</summary>
    Totals
}

/// <summary>وضعیت یک برگهٔ اکسل ماهانه.</summary>
public class KitchenExcelSheetInfo
{
    public string SheetName { get; set; } = string.Empty;
    public KitchenSheetRole Role { get; set; }
    public bool IsWorkshopSheet => Role == KitchenSheetRole.Workshop;
    public string Reason { get; set; } = string.Empty;
    /// <summary>تعداد ردیف‌های روز (ردیف‌های بین سرستون و ردیف «مجموع»).</summary>
    public int DayRowCount { get; set; }
    public bool HasExtrasColumns { get; set; }
}

/// <summary>نتیجهٔ بررسی فایل اکسل پیش از پر کردن.</summary>
public class KitchenExcelAnalysis
{
    public string FilePath { get; set; } = string.Empty;
    public List<KitchenExcelSheetInfo> Sheets { get; } = new();
    /// <summary>کمترین تعداد ردیف روز در برگه‌های آمار (باید حداقل به تعداد روزهای ماه باشد).</summary>
    public int MinDayRows { get; set; }
    /// <summary>ماهی که الان در فایل نوشته شده (از روی تاریخ اولین ردیف)، اگر خوانا باشد.</summary>
    public string? CurrentMonthInFile { get; set; }
}

/// <summary>نتیجهٔ پر کردن اکسل.</summary>
public class KitchenExcelResult
{
    public string OutputPath { get; set; } = string.Empty;
    public int SheetsFilled { get; set; }
    public int CellsWritten { get; set; }
    public List<string> Warnings { get; } = new();
}

/// <summary>جمع ماهانهٔ یک کارگاه (برای پیش‌نمایش پیش از ساخت اکسل).</summary>
public class KitchenWorkshopMonthTotal
{
    public long WorkshopId { get; set; }
    public string WorkshopName { get; set; } = string.Empty;
    public string SheetName { get; set; } = string.Empty;
    public int Breakfast { get; set; }
    public int Lunch { get; set; }
    public int Dinner { get; set; }
    public int Soda { get; set; }
    public int Doogh { get; set; }
    public int Yogurt { get; set; }
    public int Pickle { get; set; }
}

public interface IKitchenExcelExporter
{
    Result<KitchenExcelAnalysis> Analyze(string filePath);

    /// <summary>
    /// ساخت اکسل ماه year/month از روی فایل الگو. در برگه‌های کارگاه و برگهٔ «مجموع» فقط ستون‌های آماری
    /// نوشته می‌شود: تاریخ و روز هفته (اگر فرمول نباشند)، تعداد صبحانه/ناهار/شام و سفارشات.
    /// ستون‌های مبلغ و جمع، فرمول‌ها، قیمت‌ها و ظاهر فایل دست نمی‌خورد. فایل الگو تغییر نمی‌کند.
    /// </summary>
    Task<Result<KitchenExcelResult>> FillAsync(string sourcePath, string outputPath, int year, int month, CancellationToken ct = default);

    /// <summary>جمع ماهانهٔ هر کارگاه (تعداد وعده‌ها و سفارشات).</summary>
    IReadOnlyList<KitchenWorkshopMonthTotal> GetMonthTotals(int year, int month);
}
