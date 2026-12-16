using System;
using System.Collections.Generic;
using System.Linq;
using CertificateAutomation.Domain.Entities;

namespace CertificateAutomation.Application.Dtos;

/// <summary>تعریف یک فیلد ثابت فرم پذیرش.</summary>
public class OnboardingFieldDef
{
    public OnboardingFieldDef(string key, string label, bool required = false, string section = "اطلاعات هویتی")
    {
        Key = key;
        Label = label;
        Required = required;
        Section = section;
    }

    /// <summary>کلید Placeholder در فایل Word؛ بدون آکولاد، مثلاً «کد_ملی».</summary>
    public string Key { get; }
    public string Label { get; }
    public bool Required { get; }
    public string Section { get; }
}

/// <summary>فهرست فیلدهای ثابت و کلیدهای خودکار پذیرش.</summary>
public static class OnboardingFieldCatalog
{
    public const string FirstName = "نام";
    public const string LastName = "نام_خانوادگی";
    public const string NationalId = "کد_ملی";
    public const string StartDate = "تاریخ_شروع";

    public static readonly IReadOnlyList<OnboardingFieldDef> Fixed = new List<OnboardingFieldDef>
    {
        new OnboardingFieldDef(FirstName, "نام", true),
        new OnboardingFieldDef(LastName, "نام خانوادگی", true),
        new OnboardingFieldDef("نام_پدر", "نام پدر"),
        new OnboardingFieldDef(NationalId, "کد ملی"),
        new OnboardingFieldDef("شماره_شناسنامه", "شمارهٔ شناسنامه"),
        new OnboardingFieldDef("محل_صدور", "محل صدور"),
        new OnboardingFieldDef("تاریخ_تولد", "تاریخ تولد"),
        new OnboardingFieldDef("محل_تولد", "محل تولد"),
        new OnboardingFieldDef("شماره_تماس", "شمارهٔ تماس"),
        new OnboardingFieldDef("آدرس", "نشانی"),
        new OnboardingFieldDef("سمت", "سمت", false, "اطلاعات شغلی"),
        new OnboardingFieldDef("واحد", "واحد", false, "اطلاعات شغلی"),
        new OnboardingFieldDef("کد_پرسنلی", "کد پرسنلی", false, "اطلاعات شغلی"),
        new OnboardingFieldDef(StartDate, "تاریخ شروع به کار", false, "اطلاعات شغلی"),
    };

    /// <summary>کلید شمارهٔ رسمی نامه در فایل‌های Word.</summary>
    public const string NumberKey = "شماره_نامه";

    /// <summary>
    /// نام‌های دیگری که برای شمارهٔ نامه پذیرفته می‌شوند (همه شمارهٔ رسمی می‌گیرند).
    /// </summary>
    public static readonly IReadOnlyList<string> NumberAliases = new List<string>
    {
        NumberKey, "شماره", "شماره_رسمی", "شماره_صدور", "شماره_گواهی", "شماره_مدرک", "ش_نامه"
    };

    /// <summary>نام‌هایی که برای تاریخ صدور (امروز) پذیرفته می‌شوند.</summary>
    public static readonly IReadOnlyList<string> DateAliases = new List<string>
    {
        "تاریخ", "تاریخ_امروز", "تاریخ_نامه", "تاریخ_صدور", "تاریخ_گواهی", "تاریخ_روز"
    };

    /// <summary>کلیدهایی که برنامه خودش می‌سازد و در فرم نمایش داده نمی‌شوند.</summary>
    public static readonly IReadOnlyList<string> AutoKeys =
        new[] { "نام_کامل", "ساعت", "نوع_نیرو", "گروه", "تاریخ_استخدام" }
            .Concat(NumberAliases).Concat(DateAliases).ToList();

    public static bool IsNumberKey(string key) => NumberAliases.Any(a => Normalize(a) == Normalize(key));

    /// <summary>آیا این کلید جزو فیلدهای ثابت یا خودکار است (پس فیلد اختصاصی فایل نیست).</summary>
    public static bool IsKnownKey(string key)
    {
        var k = Normalize(key);
        return Fixed.Any(f => Normalize(f.Key) == k) || AutoKeys.Any(a => Normalize(a) == k);
    }

    public static string Normalize(string key) => CertificateAutomation.Domain.Common.PlaceholderKey.Normalize(key);
}

/// <summary>یک فایل ساخته‌شدهٔ آمادهٔ چاپ.</summary>
public class OnboardingOutputFile
{
    public long SourceFileId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int Paper { get; set; }
    public bool IsFillable { get; set; }
    public int Copies { get; set; } = 1;

    /// <summary>اگر این فایل شمارهٔ رسمی گرفته باشد، همان شماره (وگرنه null).</summary>
    public string? LetterNumber { get; set; }

    public bool IsA5 => Paper == OnboardingFile.PaperA5;
    public string PaperLabel => IsA5 ? "A5" : "A4";
}

/// <summary>نتیجهٔ ساخت فایل‌های یک پذیرش.</summary>
public class OnboardingBatch
{
    public string Folder { get; set; } = string.Empty;
    public long RecordId { get; set; }
    public IReadOnlyList<OnboardingOutputFile> Files { get; set; } = new List<OnboardingOutputFile>();
    public IReadOnlyList<string> Warnings { get; set; } = new List<string>();
}

/// <summary>درخواست ساخت فایل‌های یک پذیرش.</summary>
public class OnboardingRequest
{
    public long GroupId { get; set; }
    public string GroupName { get; set; } = string.Empty;
    public IReadOnlyDictionary<string, string> Values { get; set; } = new Dictionary<string, string>();
    public IReadOnlyList<OnboardingFile> Files { get; set; } = new List<OnboardingFile>();
    public string? CreatedBy { get; set; }
}

/// <summary>نتیجهٔ افزودن یک فایل به کتابخانه.</summary>
public class OnboardingAddFileResult
{
    public OnboardingFile File { get; set; } = new OnboardingFile();
    public bool PaperDetected { get; set; } = true;
    public string? Note { get; set; }
}
