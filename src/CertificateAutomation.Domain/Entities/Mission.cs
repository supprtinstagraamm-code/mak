using System;

namespace CertificateAutomation.Domain.Entities;

/// <summary>کارگاه/واحد صادرکنندهٔ حکم مأموریت و نام رئیس امضاکننده.</summary>
public class MissionWorkshop
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string HeadName { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>یک حکم مأموریت صادرشده (سابقه).</summary>
public class MissionRecord
{
    public long Id { get; set; }
    public long? LetterId { get; set; }
    public string LetterNumber { get; set; } = string.Empty;
    public string IssueDate { get; set; } = string.Empty;
    public long? EmployeeId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string? NationalId { get; set; }
    public string FromDate { get; set; } = string.Empty;
    public string ToDate { get; set; } = string.Empty;
    public int Days { get; set; }
    public string Origin { get; set; } = string.Empty;
    public string Destination { get; set; } = string.Empty;
    public bool RoundTrip { get; set; }
    public string? Purpose { get; set; }
    public string? Companions { get; set; }
    public string Vehicles { get; set; } = string.Empty;
    public string? Plate { get; set; }
    public string? WorkshopName { get; set; }
    public string? HeadName { get; set; }
    public string? Notes { get; set; }
    public string? TemplateName { get; set; }
    public string? DocPath { get; set; }
    public string CreatedAtUtc { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
}

/// <summary>پلاک خودرو ایرانی: ۱۲ ب ۳۴۵ ایران ۶۷.</summary>
public sealed class VehiclePlate
{
    public string TwoDigits { get; set; } = string.Empty;
    public string Letter { get; set; } = string.Empty;
    public string ThreeDigits { get; set; } = string.Empty;
    public string Region { get; set; } = string.Empty;

    public bool IsEmpty => string.IsNullOrWhiteSpace(TwoDigits) && string.IsNullOrWhiteSpace(Letter) &&
                           string.IsNullOrWhiteSpace(ThreeDigits) && string.IsNullOrWhiteSpace(Region);

    public bool IsComplete => TwoDigits.Length == 2 && Letter.Length >= 1 && ThreeDigits.Length == 3 && Region.Length == 2;

    /// <summary>
    /// متن پلاک برای متن فارسی (راست‌به‌چپ)، به ترتیبی که در سطر فارسی شکل پلاک واقعی دیده شود:
    /// از راست «ایران ۶۷»، بعد «۳۴۵»، «ب» و در چپ «۱۲».
    /// </summary>
    public string ToDocumentText()
    {
        if (IsEmpty) return string.Empty;
        const char rlm = '\u200F';
        return $"{rlm}ایران {Region}{rlm}  {rlm}{ThreeDigits}{rlm} {Letter} {rlm}{TwoDigits}{rlm}";
    }

    /// <summary>ذخیره در پایگاه داده: «12|ب|345|67».</summary>
    public string Serialize() => IsEmpty ? string.Empty : $"{TwoDigits}|{Letter}|{ThreeDigits}|{Region}";

    public static VehiclePlate Parse(string? stored)
    {
        var parts = (stored ?? string.Empty).Split('|');
        if (parts.Length != 4) return new VehiclePlate();
        return new VehiclePlate { TwoDigits = parts[0], Letter = parts[1], ThreeDigits = parts[2], Region = parts[3] };
    }

    /// <summary>حروف مجاز پلاک خودروهای شخصی/دولتی/عمومی.</summary>
    public static readonly string[] Letters =
    {
        "الف", "ب", "پ", "ت", "ث", "ج", "د", "ز", "س", "ش", "ص", "ط", "ع", "ق", "ک", "گ", "ل", "م", "ن", "و", "ه", "ی", "ژ", "D", "S"
    };

    /// <summary>نمایش کوتاه برای سوابق: 12 ب 345 - 67</summary>
    public override string ToString() => IsEmpty ? string.Empty : $"{TwoDigits} {Letter} {ThreeDigits} - {Region}";
}
