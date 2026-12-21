using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Entities;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Extensions.DependencyInjection;
using S = DocumentFormat.OpenXml.Spreadsheet;

/// <summary>
/// آزمون بخش آشپزخانه:
///   ● ثبت آمار روزانه، چاپ، تغییر بعد از چاپ (سابقه + علامت اصلاحیه)
///   ● ساخت برگهٔ A5 و اعتبارسنجی ساختار فایل Word
///   ● سفارشات ماه
///   ● پر کردن اکسل ماهانه: فقط خانه‌های ورودی برگه‌های کارگاه تغییر کند؛ هیچ خانهٔ دیگری
///     (مبلغ، جمع، برگهٔ مجموع، قالب) عوض نشود؛ جمع کارگاه‌های هم‌برگه درست باشد.
/// </summary>
static class KitchenTest
{
    static T Get<T>() where T : notnull => Child.Services.GetRequiredService<T>();

    static void Ok(bool cond, string what)
    {
        Console.WriteLine((cond ? "PASS  " : "FAIL  ") + what);
        if (!cond) Environment.ExitCode = 2;
    }

    static readonly string[] SheetNames =
        { "آمادگاه پشتیبانی", "اسکله نفتی", "جنوب شرق", "سینکرولیفت", "ستاد بندرعباس", "اسکله حقانی" };

    public static async Task Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var k = Get<IKitchenService>();

        // ---- کارگاه‌ها: ۸ کارگاه پیش‌فرض؛ سه کارگاه به برگهٔ کارگاه دیگر وصل می‌شوند
        var ws = (await k.GetWorkshopsAsync(true)).ToList();
        Ok(ws.Count == 8, $"۸ کارگاه پیش‌فرض ساخته شد ({ws.Count})");
        ws.Single(w => w.Name == "اجاره شناورها").SheetName = "جنوب شرق";
        ws.Single(w => w.Name == "پردیس۲").SheetName = "سینکرولیفت";
        ws.Single(w => w.Name == "پردیس۵").SheetName = "اسکله حقانی";
        var save = await k.SaveWorkshopsAsync(ws, Array.Empty<long>());
        Ok(save.IsSuccess, "ذخیرهٔ اتصال کارگاه‌ها به برگه‌ها");
        ws = (await k.GetWorkshopsAsync(true)).ToList();
        var order = ws.Select(w => w.Name).ToList();

        // ---- سه روز آمار: صبحانه=۱۰k+i، ناهار=۲۰k+i، شام=۳۰k+i
        for (var day = 1; day <= 3; day++)
        {
            var sheet = await k.GetDayAsync($"1404/10/{day:00}");
            for (var i = 0; i < sheet.Rows.Count; i++)
            {
                sheet.Rows[i].Breakfast = 10 * day + i;
                sheet.Rows[i].Lunch = 20 * day + i;
                sheet.Rows[i].Dinner = 30 * day + i;
            }
            sheet.Note = day == 1 ? "غذای ویژه برای ناهار حقانی" : "";
            var r = await k.SaveDayAsync(sheet, "QA");
            Ok(r.IsSuccess && r.Value.IsSaved, $"ثبت آمار 1404/10/{day:00}");
        }

        // ---- چاپ و تغییر بعد از چاپ
        await k.MarkPrintedAsync("1404/10/01");
        var d1 = await k.GetDayAsync("1404/10/01");
        Ok(d1.PrintCount == 1 && !d1.EditedAfterPrint, "روز اول «چاپ شده» ثبت شد");
        d1.Rows[0].Breakfast = 99;
        var edited = await k.SaveDayAsync(d1, "QA");
        var changes = await k.GetChangesAsync("1404/10/01");
        Ok(edited.IsSuccess && edited.Value.EditedAfterPrint && changes.Count == 1 &&
           changes[0].OldValues == "10/20/30" && changes[0].NewValues == "99/20/30",
            $"تغییر بعد از چاپ در سابقه ثبت شد ({changes.FirstOrDefault()?.OldValues} ← {changes.FirstOrDefault()?.NewValues})");

        // ---- برگهٔ A5
        var doc = await k.BuildPrintDocumentAsync("1404/10/01");
        Ok(doc.IsSuccess, "ساخت برگهٔ A5: " + (doc.IsSuccess ? doc.Value : doc.Error));
        if (doc.IsSuccess)
        {
            File.Copy(doc.Value, Path.Combine(outDir, "kitchen-sheet.docx"), true);
            using var w = WordprocessingDocument.Open(doc.Value, false);
            var errors = new OpenXmlValidator().Validate(w).ToList();
            foreach (var e in errors.Take(5)) Console.WriteLine("    docx: " + e.Description + " @ " + e.Path?.XPath);
            var text = w.MainDocumentPart!.Document.Body!.InnerText.Replace("\u200E", "");
            Ok(errors.Count == 0, $"ساختار فایل Word برگه معتبر است ({errors.Count} خطا)");
            Ok(text.Contains("اصلاحیه") && text.Contains("۱۴۰۴/۱۰/۰۱") && text.Contains("۹۹") && text.Contains("غذای ویژه"),
                "برگه: عنوان اصلاحیه، تاریخ، عدد اصلاح‌شده و توضیحات روز");
        }
        await k.MarkPrintedAsync("1404/10/01");
        Ok(!(await k.GetDayAsync("1404/10/01")).EditedAfterPrint, "پس از چاپ دوباره، علامت «تغییر بعد از چاپ» برداشته شد");

        // ---- سفارشات
        int Mask(params (KitchenMeal m, KitchenExtra e)[] items) => items.Aggregate(0, (acc, x) => KitchenExtras.Set(acc, x.m, x.e, true));
        var mask1 = Mask((KitchenMeal.Lunch, KitchenExtra.Doogh), (KitchenMeal.Dinner, KitchenExtra.Soda), (KitchenMeal.Dinner, KitchenExtra.Pickle));
        var mask2 = Mask((KitchenMeal.Lunch, KitchenExtra.Soda), (KitchenMeal.Lunch, KitchenExtra.Yogurt));
        var ex = await k.SaveExtrasAsync(new Dictionary<string, int> { ["1404/10/01"] = mask1, ["1404/10/02"] = mask2 }, "QA");
        Ok(ex.IsSuccess, "ذخیرهٔ سفارشات");
        var month = await k.GetMonthAsync(1404, 10);
        Ok(month.Count == 30 && month.Count(m => m.HasData) == 3 && month[0].ExtrasMask == mask1,
            $"فهرست ماه: ۳۰ روز، ۳ روز با آمار ({month.Count(m => m.HasData)})");

        // ---- اکسل ماهانه (الگو مثل فایل مرجع: تاریخ‌های ماه قبل، برگه‌های دیگر تاریخ را با فرمول از برگهٔ اول می‌گیرند)
        var src = Path.Combine(outDir, "monthly-template.xlsx");
        BuildMonthlyWorkbook(src);
        var exporter = Get<IKitchenExcelExporter>();
        var analysis = exporter.Analyze(src);
        Ok(analysis.IsSuccess && analysis.Value.Sheets.Count(s => s.Role == KitchenSheetRole.Workshop) == 6 &&
           analysis.Value.Sheets.Single(s => s.SheetName == "مجموع").Role == KitchenSheetRole.Totals &&
           analysis.Value.Sheets.Single(s => s.SheetName == "اطلاعات").Role == KitchenSheetRole.Other &&
           analysis.Value.MinDayRows == 30 && analysis.Value.CurrentMonthInFile == "1404/09",
            $"بررسی الگو: ۶ برگهٔ کارگاه، «مجموع»، ۳۰ ردیف روز، ماه فعلی الگو آذر ({(analysis.IsSuccess ? analysis.Value.MinDayRows + " " + analysis.Value.CurrentMonthInFile : analysis.Error)})");

        var tooLong = await exporter.FillAsync(src, Path.Combine(outDir, "farvardin.xlsx"), 1405, 1);
        Console.WriteLine("    پیام: " + tooLong.Error);
        Ok(tooLong.IsFailure && (tooLong.Error!.Contains("31") || tooLong.Error.Contains("۳۱")) && tooLong.Error.Contains("ردیف"),
            "ماه ۳۱ روزه با الگوی ۳۰ ردیفه: پیام روشن و بدون ساخت فایل" + (tooLong.IsFailure ? "" : " (ساخته شد!)"));
        Ok(!File.Exists(Path.Combine(outDir, "farvardin.xlsx")), "فایل ناقص ساخته نشد");

        var dst = Path.Combine(outDir, "monthly-filled.xlsx");
        var fill = await exporter.FillAsync(src, dst, 1404, 10);
        Ok(fill.IsSuccess, "ساخت اکسل دی ۱۴۰۴: " + (fill.IsSuccess ? $"{fill.Value.SheetsFilled} برگه، {fill.Value.CellsWritten} خانه" : fill.Error));
        if (!fill.IsSuccess) return;
        foreach (var wmsg in fill.Value.Warnings) Console.WriteLine("    هشدار: " + wmsg);

        var totals = exporter.GetMonthTotals(1404, 10);
        Ok(totals.Sum(t => t.Breakfast) == Enumerable.Range(1, 3).Sum(d => Enumerable.Range(0, 8).Sum(i => d == 1 && i == 0 ? 99 : 10 * d + i)),
            "جمع ماه (پیش‌نمایش) با آمار روزها برابر است");

        // انتظار
        int Idx(string n) => order.IndexOf(n);
        var expected = new Dictionary<string, string>();   // کلید → «f=|v=…»
        var mapped = SheetNames.ToDictionary(sn => sn, sn => ws.Where(w => w.SheetName == sn).Select(w => Idx(w.Name)).ToList());
        var masks = new[] { mask1, mask2, 0 };
        var cols = new[] { "G", "H", "I", "J" };
        (int b, int l, int d) Sum(int day, IEnumerable<int> idxs)
        {
            int b = 0, l = 0, dd = 0;
            foreach (var i in idxs)
            {
                b += day == 1 && i == 0 ? 99 : 10 * day + i;
                l += 20 * day + i;
                dd += 30 * day + i;
            }
            return (b, l, dd);
        }
        for (var day = 1; day <= 30; day++)
        {
            var row = day + 2;
            var date = $"1404/10/{day:00}";
            expected[$"{SheetNames[0]}!B{row}"] = $"f=|v={date}";
            expected[$"{SheetNames[0]}!C{row}"] = $"f=|v={CertificateAutomation.Domain.Common.PersianDate.WeekDayName(date)}";
            expected[$"مجموع!A{row}"] = $"f=|v={date}";
            expected[$"مجموع!B{row}"] = $"f=|v={CertificateAutomation.Domain.Common.PersianDate.WeekDayName(date)}";

            foreach (var sn in SheetNames)
            {
                if (day <= 3)
                {
                    var (b, l, d) = Sum(day, mapped[sn]);
                    expected[$"{sn}!D{row}"] = $"f=|v={b}"; expected[$"{sn}!E{row}"] = $"f=|v={l}"; expected[$"{sn}!F{row}"] = $"f=|v={d}";
                    for (var e = 0; e < 4; e++)
                    {
                        var n = KitchenExtras.Count(masks[day - 1], (KitchenExtra)e, b, l, d);
                        expected[$"{sn}!{cols[e]}{row}"] = n > 0 ? $"f=|v={n}" : "f=|v=";
                    }
                }
                else
                {
                    foreach (var c in new[] { "D", "E", "F", "G", "H", "I", "J" }) expected[$"{sn}!{c}{row}"] = "f=|v=";
                }
            }

            var all = Sum(day, Enumerable.Range(0, 8));
            var tcols = new[] { "C", "D", "E", "F", "G", "H", "I" };
            if (day <= 3)
            {
                expected[$"مجموع!C{row}"] = $"f=|v={all.b}"; expected[$"مجموع!D{row}"] = $"f=|v={all.l}"; expected[$"مجموع!E{row}"] = $"f=|v={all.d}";
                for (var e = 0; e < 4; e++)
                {
                    var n = KitchenExtras.Count(masks[day - 1], (KitchenExtra)e, all.b, all.l, all.d);
                    expected[$"مجموع!{tcols[3 + e]}{row}"] = n > 0 ? $"f=|v={n}" : "f=|v=";
                }
            }
            else
            {
                foreach (var c in tcols) expected[$"مجموع!{c}{row}"] = "f=|v=";
            }
        }

        var before = Snapshot(src);
        var after = Snapshot(dst);
        var unexpected = new List<string>();
        foreach (var key in before.Keys.Union(after.Keys))
        {
            if (expected.ContainsKey(key)) continue;
            before.TryGetValue(key, out var b0);
            after.TryGetValue(key, out var a0);
            if (b0 != a0) unexpected.Add($"{key}: [{b0}] → [{a0}]");
        }
        foreach (var u in unexpected.Take(8)) Console.WriteLine("    تغییر ناخواسته: " + u);
        Ok(unexpected.Count == 0, $"هیچ خانهٔ دیگری (مبلغ، قیمت، فرمول‌ها، ردیف جمع، تاریخ‌های فرمولی برگه‌های دیگر، قالب) تغییر نکرد ({unexpected.Count} تغییر ناخواسته)");

        var wrong = new List<string>();
        foreach (var (key, want) in expected)
        {
            after.TryGetValue(key, out var a0);
            var got = a0 is null ? "f=|v=" : a0.Substring(0, a0.LastIndexOf("|s=", StringComparison.Ordinal));
            if (got != want) wrong.Add($"{key}: انتظار [{want}] ولی [{got}]");
            if (a0 is not null && before.TryGetValue(key, out var b0) && b0.Split('|').Last() != a0.Split('|').Last())
                wrong.Add($"{key}: قالب خانه عوض شد");
        }
        foreach (var x in wrong.Take(10)) Console.WriteLine("    " + x);
        Ok(wrong.Count == 0, $"تاریخ، روز هفته، تعدادها و سفارشات در برگه‌های کارگاه و «مجموع» درست نوشته شد ({expected.Count} خانه، {wrong.Count} اشتباه)");

        using (var x = SpreadsheetDocument.Open(dst, false))
        {
            var errors = new OpenXmlValidator().Validate(x).ToList();
            using var s0 = SpreadsheetDocument.Open(src, false);
            var errors0 = new OpenXmlValidator().Validate(s0).Count();
            foreach (var e in errors.Take(3)) Console.WriteLine("    xlsx: " + e.Description);
            Ok(errors.Count <= errors0, $"ساختار فایل اکسل خروجی معتبر است ({errors.Count} خطا؛ الگو {errors0})");
            Ok(x.WorkbookPart!.CalculationChainPart is null && x.WorkbookPart.Workbook.CalculationProperties?.FullCalculationOnLoad?.Value == true,
                "Excel هنگام باز کردن همه‌چیز را دوباره حساب می‌کند");
        }

        // ---- فایل مرجع واقعی (نسخهٔ بی‌نام: قیمت‌ها حذف شده) با همهٔ جزئیاتش (فرمول‌های مشترک، calcChain، قالب‌ها)
        var refSrc = Path.Combine(AppContext.BaseDirectory, "fixtures", "reference-anon.xlsx");
        if (File.Exists(refSrc))
        {
            var refCopy = Path.Combine(outDir, "reference-template.xlsx");
            File.Copy(refSrc, refCopy, true);
            var refOut = Path.Combine(outDir, "reference-filled-1404-10.xlsx");
            var ra = exporter.Analyze(refCopy);
            Ok(ra.IsSuccess && ra.Value.Sheets.Count(x => x.Role == KitchenSheetRole.Workshop) == 6 &&
               ra.Value.Sheets.Count(x => x.Role == KitchenSheetRole.Totals) == 1 && ra.Value.MinDayRows == 30,
                "فایل مرجع: ۶ برگهٔ کارگاه + مجموع، ۳۰ ردیف روز");
            var rf = await exporter.FillAsync(refCopy, refOut, 1404, 10);
            Ok(rf.IsSuccess, "فایل مرجع پر شد: " + (rf.IsSuccess ? $"{rf.Value.CellsWritten} خانه" : rf.Error));
            if (rf.IsSuccess)
            {
                var rb = Snapshot(refCopy);
                var rAfter = Snapshot(refOut);
                bool Allowed(string key)
                {
                    var sheet = key[..key.IndexOf('!')];
                    var cell = key[(key.IndexOf('!') + 1)..];
                    if (cell.StartsWith("#")) return false;
                    var col = new string(cell.TakeWhile(char.IsLetter).ToArray());
                    var row = int.Parse(new string(cell.SkipWhile(char.IsLetter).ToArray()));
                    if (row < 3 || row > 32) return false;
                    if (sheet == "مجموع") return "ABCDEFGHI".Contains(col) && col.Length == 1;
                    if (sheet == "اطلاعات") return false;
                    return col.Length == 1 && "BCDEFGHIJ".Contains(col);
                }
                var bad = rb.Keys.Union(rAfter.Keys)
                    .Where(k => (rb.TryGetValue(k, out var x0) ? x0 : null) != (rAfter.TryGetValue(k, out var y0) ? y0 : null) && !Allowed(k))
                    .ToList();
                foreach (var u in bad.Take(8)) Console.WriteLine($"    مرجع، تغییر ناخواسته: {u}: [{rb.GetValueOrDefault(u)}] → [{rAfter.GetValueOrDefault(u)}]");
                Ok(bad.Count == 0, $"فایل مرجع: هیچ خانه‌ای بیرون از ستون‌های آماری تغییر نکرد ({bad.Count})");
                var formulasKept = rb.Where(kv => kv.Value.StartsWith("f=") && !kv.Value.StartsWith("f=|"))
                    .All(kv => !Allowed(kv.Key) ? rAfter.GetValueOrDefault(kv.Key) == kv.Value : true);
                Ok(formulasKept, "فایل مرجع: همهٔ فرمول‌های مبلغ و جمع سر جایشان‌اند");
                Ok(rAfter.GetValueOrDefault("آمادگاه پشتیبانی!B3")?.StartsWith("f=|v=1404/10/01|") == true &&
                   rAfter.GetValueOrDefault("اسکله نفتی!B3")?.StartsWith("f='آمادگاه پشتیبانی'!B3|") == true &&
                   rAfter.GetValueOrDefault("مجموع!A3")?.StartsWith("f=|v=1404/10/01|") == true,
                    "فایل مرجع: تاریخ‌ها نوشته شد و تاریخ فرمولی برگه‌های دیگر ماند");
                using var rx = SpreadsheetDocument.Open(refOut, false);
                using var r0 = SpreadsheetDocument.Open(refCopy, false);
                var e1 = new OpenXmlValidator().Validate(rx).Count();
                var e0 = new OpenXmlValidator().Validate(r0).Count();
                Ok(e1 <= e0, $"فایل مرجع: ساختار معتبر ({e1} خطا؛ اصل {e0})");
            }
        }
        else
        {
            Ok(false, "فایل مرجع پیدا نشد: " + refSrc);
        }

        var again = Snapshot(src);
        Ok(again.Count == before.Count && again.All(kv => before.TryGetValue(kv.Key, out var v) && v == kv.Value), "فایل الگو تغییری نکرد");
    }

    /// <summary>همهٔ خانه‌های همهٔ برگه‌ها: «برگه!خانه» → «f=فرمول|v=مقدار|s=قالب»</summary>
    static Dictionary<string, string> Snapshot(string path)
    {
        var map = new Dictionary<string, string>();
        using var doc = SpreadsheetDocument.Open(path, false);
        var wb = doc.WorkbookPart!;
        var sst = wb.SharedStringTablePart?.SharedStringTable;
        foreach (var sheet in wb.Workbook.Sheets!.Elements<S.Sheet>())
        {
            var part = (WorksheetPart)wb.GetPartById(sheet.Id!);
            foreach (var c in part.Worksheet.Descendants<S.Cell>())
            {
                var v = c.CellValue?.Text ?? "";
                if (c.DataType?.Value == S.CellValues.SharedString && sst is not null && int.TryParse(v, out var i))
                    v = sst.ElementAt(i).InnerText;
                else if (c.DataType?.Value == S.CellValues.InlineString)
                    v = c.InlineString?.InnerText ?? "";
                map[$"{sheet.Name}!{c.CellReference}"] = $"f={c.CellFormula?.Text}|v={v}|s={c.StyleIndex?.Value}";
            }
            // ادغام‌ها، عرض ستون‌ها و راست‌به‌چپ هم باید بمانند
            var merges = string.Join(",", part.Worksheet.Descendants<S.MergeCell>().Select(m => m.Reference?.Value));
            var colsXml = part.Worksheet.GetFirstChild<S.Columns>()?.OuterXml ?? "";
            var view = part.Worksheet.GetFirstChild<S.SheetViews>()?.OuterXml ?? "";
            map[$"{sheet.Name}!#layout"] = merges + "|" + colsXml.GetHashCode() + "|" + view;
        }
        return map;
    }

    /// <summary>الگوی ماهانه با همان ساختار فایل مرجع (رفرنس اصلی): تاریخ‌های آذر، برگه‌های دیگر با فرمول از برگهٔ اول.</summary>
    static void BuildMonthlyWorkbook(string path)
    {
        using var wb = new XLWorkbook();
        string[] meals = { "صبحانه", "ناهار", "شام", "نوشابه", "دوغ", "ماست ", "ترشی" };
        string[] money = { "صبحانه", "ناهار", "شام", "سفارشات", "مجموع" };
        var first = SheetNames[0];

        foreach (var name in SheetNames)
        {
            var ws = wb.AddWorksheet(name);
            ws.RightToLeft = true;
            ws.Cell("B1").Value = "تاریخ"; ws.Range("B1:B2").Merge();
            ws.Cell("C1").Value = "روز"; ws.Range("C1:C2").Merge();
            ws.Cell("D1").Value = "تعداد"; ws.Range("D1:J1").Merge();
            ws.Cell("K1").Value = "مبلغ (ريال)"; ws.Range("K1:O1").Merge();
            for (var i = 0; i < meals.Length; i++) ws.Cell(2, 4 + i).Value = meals[i];
            for (var i = 0; i < money.Length; i++) ws.Cell(2, 11 + i).Value = money[i];
            ws.Range("B1:O2").Style.Font.Bold = true;
            ws.Range("B1:O2").Style.Fill.BackgroundColor = XLColor.LightSteelBlue;

            for (var d = 1; d <= 30; d++)
            {
                var r = d + 2;
                if (name == first)
                {
                    ws.Cell(r, 2).Value = $"1404/09/{d:00}";
                    ws.Cell(r, 3).Value = "روز قدیمی";
                }
                else
                {
                    ws.Cell(r, 2).FormulaA1 = $"'{first}'!B{r}";
                    ws.Cell(r, 3).FormulaA1 = $"'{first}'!C{r}";
                }
                // عددهای ماه قبل که باید پاک شوند
                ws.Cell(r, 4).Value = 1; ws.Cell(r, 5).Value = 2; ws.Cell(r, 6).Value = 3; ws.Cell(r, 7).Value = 4;
                ws.Cell(r, 11).FormulaA1 = $"D{r}*350000";
                ws.Cell(r, 12).FormulaA1 = $"E{r}*1050000";
                ws.Cell(r, 13).FormulaA1 = $"F{r}*700000";
                ws.Cell(r, 14).FormulaA1 = $"(G{r}*180000)+(H{r}*170000)+(I{r}*75000)+(J{r}*75000)";
                ws.Cell(r, 15).FormulaA1 = $"SUM(K{r}:M{r})";
                ws.Range(r, 4, r, 10).Style.Fill.BackgroundColor = XLColor.LightYellow;
            }
            ws.Cell(33, 2).Value = "مجموع";
            ws.Cell(33, 3).Value = "***";
            for (var c = 4; c <= 15; c++)
            {
                var col = XLHelper.GetColumnLetterFromNumber(c);
                ws.Cell(33, c).FormulaA1 = $"SUM({col}3:{col}32)";
            }
            ws.Column(2).Width = 14;
        }

        var total = wb.AddWorksheet("مجموع");
        total.RightToLeft = true;
        total.Cell("A1").Value = "تاریخ"; total.Range("A1:A2").Merge();
        total.Cell("B1").Value = "روز"; total.Range("B1:B2").Merge();
        total.Cell("C1").Value = "تعداد"; total.Range("C1:E1").Merge();
        total.Cell("F1").Value = "سفارشات"; total.Range("F1:I1").Merge();
        total.Cell("J1").Value = "مبلغ (ريال)"; total.Range("J1:Q1").Merge();
        string[] th = { "صبحانه", "ناهار", "شام", "نوشابه", "دوغ", "ماست", "ترشی", "صبحانه", "ناهار", "شام", "نوشابه", "دوغ", "ماست", "ترشی", "مجموع" };
        for (var i = 0; i < th.Length; i++) total.Cell(2, 3 + i).Value = th[i];
        for (var d = 1; d <= 30; d++)
        {
            var r = d + 2;
            total.Cell(r, 1).Value = $"1404/09/{d:00}";
            total.Cell(r, 2).Value = "پنج شنبه";
            total.Range(r, 3, r, 9).Style.Fill.BackgroundColor = XLColor.LightGreen;
            total.Cell(r, 10).FormulaA1 = $"C{r}*490000";
            total.Cell(r, 11).FormulaA1 = $"D{r}*1610000";
            total.Cell(r, 12).FormulaA1 = $"E{r}*1050000";
            total.Cell(r, 13).FormulaA1 = $"F{r}*230000";
            total.Cell(r, 14).FormulaA1 = $"G{r}*220000";
            total.Cell(r, 15).FormulaA1 = $"H{r}*105000";
            total.Cell(r, 16).FormulaA1 = $"I{r}*105000";
            total.Cell(r, 17).FormulaA1 = $"SUM(J{r}:P{r})";
        }
        total.Cell(33, 1).Value = "مجموع"; total.Range("A33:B33").Merge();
        for (var c = 3; c <= 17; c++)
        {
            var col = XLHelper.GetColumnLetterFromNumber(c);
            total.Cell(33, c).FormulaA1 = $"SUM({col}3:{col}32)";
        }

        var info = wb.AddWorksheet("اطلاعات");
        info.Cell("A1").Value = "هزینه میانگین هر وعده غذایی";
        info.Cell("A2").Value = "صبحانه"; info.Cell("A3").Value = 350000;

        wb.SaveAs(path);
    }
}
