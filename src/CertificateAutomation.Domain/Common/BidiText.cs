using System.Linq;
using System.Text.RegularExpressions;

namespace CertificateAutomation.Domain.Common;

/// <summary>
/// جلوگیری از برعکس شدن تاریخ و شماره در متن راست‌به‌چپ Word.
///
/// Word در متن فارسی (Run راست‌به‌چپ) عبارتی مثل «۱۴۰۵/۰۵/۰۱» یا «1405/00012» را تکه‌تکه و از راست به چپ
/// می‌چیند و «۰۱/۰۵/۱۴۰۵» نشان می‌دهد. با گذاشتن نویسهٔ نامرئی LRM (U+200E) دو طرف هر «/» و دو سر عبارت،
/// کل عبارت یک تکهٔ چپ‌به‌راست می‌شود و همان‌طور که نوشته شده نمایش داده و چاپ می‌شود.
/// این نویسه دیده نمی‌شود و چیزی را در چاپ تغییر نمی‌دهد.
/// </summary>
public static class BidiText
{
    public const char Lrm = '\u200E';

    // عدد / عدد (/ عدد ...) با ارقام فارسی، عربی یا انگلیسی؛ جداکننده: / - .
    private static readonly Regex NumberGroup = new(
        @"[0-9\u06F0-\u06F9\u0660-\u0669]+(?:\u200E*[/\-.]\u200E*[0-9\u06F0-\u06F9\u0660-\u0669]+)+",
        RegexOptions.Compiled);

    /// <summary>تاریخ‌ها و شماره‌های «/»دار داخل متن را برای Word ایمن می‌کند.</summary>
    public static string ProtectNumbers(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        return NumberGroup.Replace(text, m =>
        {
            var clean = m.Value.Replace(Lrm.ToString(), string.Empty);
            var parts = Regex.Split(clean, @"([/\-.])");
            return Lrm + string.Concat(parts.Select(p => p is "/" or "-" or "." ? $"{Lrm}{p}{Lrm}" : p)) + Lrm;
        });
    }

    /// <summary>حذف نویسه‌های LRM (برای مقایسه یا جستجو).</summary>
    public static string Strip(string? text) => (text ?? string.Empty).Replace(Lrm.ToString(), string.Empty);
}
