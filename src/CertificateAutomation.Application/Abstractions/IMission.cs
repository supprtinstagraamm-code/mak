using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;

namespace CertificateAutomation.Application.Abstractions;

/// <summary>درخواست صدور حکم مأموریت.</summary>
public class MissionRequest
{
    public long EmployeeId { get; set; }
    public string TemplateName { get; set; } = string.Empty;
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
    public bool RoundTrip { get; set; } = true;
    public string Purpose { get; set; } = string.Empty;
    public string Companions { get; set; } = string.Empty;
    public bool Land { get; set; }
    public bool Air { get; set; }
    public bool Sea { get; set; }
    public VehiclePlate Plate { get; set; } = new();
    public long? WorkshopId { get; set; }
    public string Notes { get; set; } = string.Empty;
    /// <summary>فیلدهای اضافهٔ قالب که در فرم پر شده‌اند (کلید → مقدار).</summary>
    public Dictionary<string, string> ExtraValues { get; set; } = new();
    public string? CreatedBy { get; set; }
}

/// <summary>نتیجهٔ صدور.</summary>
public class MissionIssueResult
{
    public long MissionId { get; set; }
    public string LetterNumber { get; set; } = string.Empty;
    public string DocPath { get; set; } = string.Empty;
}

/// <summary>یک فیلد قالب که برنامه خودش پر نمی‌کند (یا مقدارش از اطلاعات فرد خالی است).</summary>
public class MissionExtraField
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
}

/// <summary>پرکاربردهای اخیر برای انتخاب سریع.</summary>
public class MissionRecents
{
    public List<string> Origins { get; set; } = new();
    public List<string> Destinations { get; set; } = new();
    public List<string> Purposes { get; set; } = new();
    public List<string> Companions { get; set; } = new();
    public long? LastWorkshopId { get; set; }
    public string? LastTemplate { get; set; }
    public VehiclePlate? LastPlate { get; set; }
    public List<VehiclePlate> Plates { get; set; } = new();
}

public interface IMissionService
{
    /// <summary>کلیدهایی که خود برنامه پر می‌کند (برای راهنما).</summary>
    IReadOnlyList<(string Key, string Description)> FieldHelp { get; }

    Task<IReadOnlyList<MissionWorkshop>> GetWorkshopsAsync(bool includeInactive, CancellationToken ct = default);
    Task<Result> SaveWorkshopsAsync(IReadOnlyList<MissionWorkshop> workshops, IReadOnlyCollection<long> removedIds, CancellationToken ct = default);

    /// <summary>پوشهٔ قالب‌های حکم (Templates\مأموریت). اگر خالی باشد، قالب پیش‌فرض ساخته می‌شود.</summary>
    string TemplatesFolder { get; }
    IReadOnlyList<string> GetTemplates();
    Result<string> ImportTemplate(string sourcePath);

    /// <summary>فیلدهای قالب که باید در فرم پر شوند (با مقدار پیش‌فرض از اطلاعات فرد).</summary>
    Task<Result<IReadOnlyList<MissionExtraField>>> GetExtraFieldsAsync(string templateName, long? employeeId, CancellationToken ct = default);

    Task<MissionRecents> GetRecentsAsync(CancellationToken ct = default);

    /// <summary>ساخت فایل پیش‌نمایش (بدون گرفتن شماره).</summary>
    Task<Result<string>> PreviewAsync(MissionRequest request, CancellationToken ct = default);

    /// <summary>صدور: شمارهٔ رسمی، ساخت فایل، ثبت در سوابق نامه‌ها و سوابق مأموریت.</summary>
    Task<Result<MissionIssueResult>> IssueAsync(MissionRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<MissionRecord>> GetHistoryAsync(string? search, int limit = 300, CancellationToken ct = default);
    Task<MissionRecord?> GetByIdAsync(long id, CancellationToken ct = default);
}

/// <summary>محاسبهٔ مدت مأموریت (روز اول و آخر هر دو حساب می‌شوند).</summary>
public static class MissionDays
{
    public static int Count(string from, string to)
    {
        if (!PersianDate.TryParse(from, out var a) || !PersianDate.TryParse(to, out var b)) return 0;
        var days = (int)(b.Date - a.Date).TotalDays + 1;
        return days < 1 ? 0 : days;
    }
}
