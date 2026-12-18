using System;

namespace CertificateAutomation.Domain.Entities;

/// <summary>
/// یک کارگاه در بخش «آشپزخانه» (ردیف برگهٔ «آمار روزانه غذا»).
/// SheetName: نام برگهٔ اکسل ماهانه‌ای که آمار این کارگاه آخر ماه در آن نوشته می‌شود.
/// اگر چند کارگاه یک برگه داشته باشند، آمارشان در آن برگه جمع زده می‌شود.
/// </summary>
public class KitchenWorkshop
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SheetName { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>وعده‌های غذایی.</summary>
public enum KitchenMeal
{
    Breakfast = 0,
    Lunch = 1,
    Dinner = 2
}

/// <summary>اقلام سفارشات (به تعداد همان وعده‌ای که با آن داده شده).</summary>
public enum KitchenExtra
{
    Soda = 0,
    Doogh = 1,
    Yogurt = 2,
    Pickle = 3
}

/// <summary>
/// سفارشات یک روز: برای هر وعده، کدام اقلام داده شده. به شکل یک عدد بیتی ذخیره می‌شود
/// (بیت شمارهٔ وعده×۴+قلم).
/// </summary>
public static class KitchenExtras
{
    public static readonly string[] MealNames = { "صبحانه", "ناهار", "شام" };
    public static readonly string[] ExtraNames = { "نوشابه", "دوغ", "ماست", "ترشی" };

    public static int Bit(KitchenMeal meal, KitchenExtra extra) => 1 << ((int)meal * 4 + (int)extra);

    public static bool Has(int mask, KitchenMeal meal, KitchenExtra extra) => (mask & Bit(meal, extra)) != 0;

    public static int Set(int mask, KitchenMeal meal, KitchenExtra extra, bool on)
        => on ? mask | Bit(meal, extra) : mask & ~Bit(meal, extra);

    /// <summary>
    /// تعداد یک قلم سفارش = جمع تعداد وعده‌هایی که آن قلم با آن‌ها داده شده.
    /// سفارشات فقط با ناهار و شام داده می‌شود؛ صبحانه حساب نمی‌شود.
    /// </summary>
    public static int Count(int mask, KitchenExtra extra, int breakfast, int lunch, int dinner)
        => (Has(mask, KitchenMeal.Lunch, extra) ? lunch : 0)
         + (Has(mask, KitchenMeal.Dinner, extra) ? dinner : 0);

    /// <summary>متن کوتاه، مثلاً «ناهار: دوغ، ماست — شام: نوشابه».</summary>
    public static string Describe(int mask)
    {
        var parts = new System.Collections.Generic.List<string>();
        for (var m = 1; m < 3; m++)
        {
            var items = new System.Collections.Generic.List<string>();
            for (var e = 0; e < 4; e++)
                if (Has(mask, (KitchenMeal)m, (KitchenExtra)e)) items.Add(ExtraNames[e]);
            if (items.Count > 0) parts.Add($"{MealNames[m]}: {string.Join("، ", items)}");
        }
        return string.Join(" — ", parts);
    }
}
