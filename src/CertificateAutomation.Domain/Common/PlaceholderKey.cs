using System.Text;

namespace CertificateAutomation.Domain.Common;

/// <summary>
/// یکسان‌سازی نام فیلدهای {{...}} تا شکل‌های مختلف تایپ در Word یکی شناخته شوند:
/// «ي/ك» عربی، فاصله، نیم‌فاصله، فاصلهٔ نشکن، کشیده (ـ) و نویسه‌های نامرئی جهت متن (RLM/LRM)
/// که Word گاهی در متن فارسی می‌گذارد.
/// مثلاً «شماره نامه»، «شماره‌نامه»، «شماره_نامه» و «شمارهٔ نامه» همه «شماره_نامه» می‌شوند.
/// </summary>
public static class PlaceholderKey
{
    public static string Normalize(string? key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;

        var sb = new StringBuilder(key.Length);
        foreach (var ch in key)
        {
            switch (ch)
            {
                // نویسه‌های نامرئی جهت متن و کشیده: حذف
                case '‎': case '‏': case '‪': case '‫': case '‬':
                case '‭': case '‮': case '⁦': case '⁧': case '⁨':
                case '⁩': case 'ـ': case '﻿': case '​': case '‍':
                // «ـٔ» همزهٔ بالای «ه» (شمارهٔ): حذف
                case 'ٔ':
                    continue;
                case 'ي': case 'ى': sb.Append('ی'); break;
                case 'ك': sb.Append('ک'); break;
                case 'ۀ': sb.Append('ه'); break;
                // فاصله، نیم‌فاصله، فاصلهٔ نشکن و خط تیره → زیرخط
                case ' ': case '‌': case ' ': case '\t': case '-': case '‑':
                    sb.Append('_'); break;
                default: sb.Append(ch); break;
            }
        }

        // زیرخط‌های پشت‌سرهم و ابتدا/انتها
        var s = sb.ToString();
        while (s.Contains("__")) s = s.Replace("__", "_");
        return s.Trim('_');
    }
}
