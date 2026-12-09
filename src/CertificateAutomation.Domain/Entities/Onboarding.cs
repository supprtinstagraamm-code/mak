using System;

namespace CertificateAutomation.Domain.Entities;

/// <summary>
/// یک گروه نیرو در بخش «پذیرش نیروی جدید»، مثلاً «قراردادی» یا «کارشناس وظیفه».
/// هر گروه مجموعهٔ فایل‌های مخصوص خودش را دارد.
/// </summary>
public class OnboardingGroup
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// یک فایل کتابخانهٔ پذیرش. دو نوع دارد: «پرشدنی» (Word با {{...}}) که با مشخصات نیرو پر و چاپ می‌شود،
/// و «بدون پر کردن» (مثلاً PDF) که همان‌طور که هست چاپ می‌شود تا خود شخص پر کند.
/// اندازهٔ کاغذ (A4 / A5) برای جدا کردن دستهٔ چاپ‌ها ذخیره می‌شود.
/// </summary>
public class OnboardingFile
{
    public const int KindFillable = 0;
    public const int KindStatic = 1;
    public const int PaperA4 = 0;
    public const int PaperA5 = 1;

    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;

    /// <summary>نام فایل ذخیره‌شده در پوشهٔ داخلی برنامه.</summary>
    public string StoredFileName { get; set; } = string.Empty;

    /// <summary>نام فایل اصلی هنگام افزودن (برای نمایش).</summary>
    public string OriginalFileName { get; set; } = string.Empty;

    public string Extension { get; set; } = string.Empty;

    /// <summary>0 = پرشدنی، 1 = بدون پر کردن.</summary>
    public int Kind { get; set; }

    /// <summary>0 = A4، 1 = A5.</summary>
    public int Paper { get; set; }

    public int Copies { get; set; } = 1;
    public bool IsActive { get; set; } = true;

    /// <summary>کلیدهای {{...}} شناسایی‌شده در فایل، با «|» جدا شده‌اند (فقط برای پرشدنی‌ها).</summary>
    public string? PlaceholdersText { get; set; }

    public string? CreatedAt { get; set; }

    public bool IsFillable => Kind == KindFillable;
    public bool IsA5 => Paper == PaperA5;
    public string PaperLabel => IsA5 ? "A5" : "A4";
    public string KindLabel => IsFillable ? "پرشدنی" : "بدون پر کردن";
}

/// <summary>سابقهٔ یک پذیرش: چه کسی، در کدام گروه، با چه مشخصاتی، و فایل‌ها کجا ساخته شدند.</summary>
public class OnboardingRecord
{
    public long Id { get; set; }
    public long? GroupId { get; set; }
    public string GroupName { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? NationalId { get; set; }

    /// <summary>مقادیر فرم به‌صورت JSON.</summary>
    public string FieldsJson { get; set; } = "{}";

    /// <summary>فهرست فایل‌های چاپ‌شده (عنوان، اندازه) به‌صورت JSON.</summary>
    public string FilesJson { get; set; } = "[]";

    public string? OutputFolder { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }

    public int FileCount { get; set; }
}
