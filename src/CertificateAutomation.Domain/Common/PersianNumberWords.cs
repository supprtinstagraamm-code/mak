using System.Collections.Generic;

namespace CertificateAutomation.Domain.Common;

/// <summary>عدد به حروف فارسی (مثلاً ۲ → «دو»، ۱۵ → «پانزده»، ۱۲۰ → «یکصد و بیست»).</summary>
public static class PersianNumberWords
{
    private static readonly string[] Ones = { "صفر", "یک", "دو", "سه", "چهار", "پنج", "شش", "هفت", "هشت", "نه" };
    private static readonly string[] Teens = { "ده", "یازده", "دوازده", "سیزده", "چهارده", "پانزده", "شانزده", "هفده", "هجده", "نوزده" };
    private static readonly string[] Tens = { "", "", "بیست", "سی", "چهل", "پنجاه", "شصت", "هفتاد", "هشتاد", "نود" };
    private static readonly string[] Hundreds = { "", "یکصد", "دویست", "سیصد", "چهارصد", "پانصد", "ششصد", "هفتصد", "هشتصد", "نهصد" };

    public static string ToWords(int n)
    {
        if (n == 0) return Ones[0];
        if (n < 0) return "منفی " + ToWords(-n);
        var parts = new List<string>();
        if (n >= 1000)
        {
            var th = n / 1000;
            parts.Add(th == 1 ? "یک هزار" : ToWords(th) + " هزار");
            n %= 1000;
        }
        if (n >= 100) { parts.Add(Hundreds[n / 100]); n %= 100; }
        if (n >= 20)
        {
            parts.Add(Tens[n / 10]);
            n %= 10;
            if (n > 0) parts.Add(Ones[n]);
        }
        else if (n >= 10) parts.Add(Teens[n - 10]);
        else if (n > 0) parts.Add(Ones[n]);
        return string.Join(" و ", parts);
    }
}
