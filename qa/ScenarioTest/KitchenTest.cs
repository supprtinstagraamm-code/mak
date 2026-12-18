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
            var text = w.MainDocumentPart!.Document.Body!.InnerText;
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

        // ---- اکسل ماهانه
        var src = Path.Combine(outDir, "monthly-source.xlsx");
        BuildMonthlyWorkbook(src);
        var exporter = Get<IKitchenExcelExporter>();
        var analysis = exporter.Analyze(src);
        Ok(analysis.IsSuccess && analysis.Value.Sheets.Count(s => s.IsWorkshopSheet) == 6 &&
           !analysis.Value.Sheets.Single(s => s.SheetName == "مجموع").IsWorkshopSheet &&
           analysis.Value.Year == 1404 && analysis.Value.Month == 10,
            "بررسی اکسل: ۶ برگهٔ کارگاه، «مجموع» برگهٔ جمع شناخته شد، ماه دی ۱۴۰۴");

        var dst = Path.Combine(outDir, "monthly-filled.xlsx");
        var fill = await exporter.FillAsync(src, dst);
        Ok(fill.IsSuccess, "ساخت اکسل پرشده: " + (fill.IsSuccess ? $"{fill.Value.SheetsFilled} برگه، {fill.Value.CellsWritten} خانه" : fill.Error));
        if (!fill.IsSuccess) return;
        foreach (var wmsg in fill.Value.Warnings) Console.WriteLine("    هشدار: " + wmsg);

        // انتظار
        int Idx(string n) => order.IndexOf(n);
        var expected = new Dictionary<string, int?>();
        var mapped = SheetNames.ToDictionary(sn => sn, sn => ws.Where(w => w.SheetName == sn).Select(w => Idx(w.Name)).ToList());
        var masks = new[] { mask1, mask2, 0 };
        foreach (var sn in SheetNames)
        {
            for (var day = 1; day <= 3; day++)
            {
                var row = day + 2;
                int b = 0, l = 0, d = 0;
                foreach (var i in mapped[sn])
                {
                    b += day == 1 && i == 0 ? 99 : 10 * day + i;
                    l += 20 * day + i;
                    d += 30 * day + i;
                }
                expected[$"{sn}!D{row}"] = b;
                expected[$"{sn}!E{row}"] = l;
                expected[$"{sn}!F{row}"] = d;
                var cols = new[] { "G", "H", "I", "J" };
                for (var e = 0; e < 4; e++)
                {
                    var n = KitchenExtras.Count(masks[day - 1], (KitchenExtra)e, b, l, d);
                    expected[$"{sn}!{cols[e]}{row}"] = n > 0 ? n : null;
                }
            }
        }

        var before = Snapshot(src);
        var after = Snapshot(dst);
        var unexpected = new List<string>();
        foreach (var key in before.Keys.Union(after.Keys))
        {
            before.TryGetValue(key, out var b0);
            after.TryGetValue(key, out var a0);
            if (expected.ContainsKey(key)) continue;
            if (b0 != a0) unexpected.Add($"{key}: [{b0}] → [{a0}]");
        }
        foreach (var u in unexpected.Take(8)) Console.WriteLine("    تغییر ناخواسته: " + u);
        Ok(unexpected.Count == 0, $"هیچ خانهٔ دیگری (مبلغ، جمع، برگهٔ مجموع، روزهای بی‌آمار، قالب) تغییر نکرد ({unexpected.Count} تغییر ناخواسته)");

        var wrong = new List<string>();
        foreach (var (key, value) in expected)
        {
            after.TryGetValue(key, out var a0);
            var want = value is null ? "f=|v=" : $"f=|v={value}";
            if (a0 is null || !a0.StartsWith(want + "|")) wrong.Add($"{key}: انتظار {want} ولی [{a0}]");
            if (a0 is not null && before.TryGetValue(key, out var b0) && b0.Split('|').Last() != a0.Split('|').Last())
                wrong.Add($"{key}: قالب خانه عوض شد");
        }
        foreach (var x in wrong.Take(8)) Console.WriteLine("    " + x);
        Ok(wrong.Count == 0, $"عددهای صبحانه/ناهار/شام و سفارشات درست نوشته شد، قالب خانه‌ها حفظ شد ({expected.Count} خانه، {wrong.Count} اشتباه)");
        Ok(after.TryGetValue("سینکرولیفت!D3", out var sk) && sk.StartsWith($"f=|v={(10 + Idx("سینکرولیفت")) + (10 + Idx("پردیس۲"))}|"),
            "سینکرولیفت + پردیس۲ در برگهٔ سینکرولیفت جمع شدند");

        using (var x = SpreadsheetDocument.Open(dst, false))
        {
            var errors = new OpenXmlValidator().Validate(x).ToList();
            using var s0 = SpreadsheetDocument.Open(src, false);
            var errors0 = new OpenXmlValidator().Validate(s0).Count();
            Ok(errors.Count <= errors0, $"ساختار فایل اکسل خروجی معتبر است ({errors.Count} خطا؛ فایل اصلی {errors0})");
            Ok(x.WorkbookPart!.CalculationChainPart is null && x.WorkbookPart.Workbook.CalculationProperties?.FullCalculationOnLoad?.Value == true,
                "Excel هنگام باز کردن همه‌چیز را دوباره حساب می‌کند");
        }

        // فایل اصلی دست نخورده
        var again = Snapshot(src);
        Ok(again.Count == before.Count && again.All(kv => before.TryGetValue(kv.Key, out var v) && v == kv.Value), "فایل اصلی تغییری نکرد");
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

    /// <summary>اکسل نمونه با همان ساختار اکسل ماهانهٔ واقعی (برگهٔ هر کارگاه + «مجموع» + «اطلاعات»).</summary>
    static void BuildMonthlyWorkbook(string path)
    {
        using var wb = new XLWorkbook();
        string[] meals = { "صبحانه", "ناهار", "شام", "نوشابه", "دوغ", "ماست ", "ترشی" };
        string[] money = { "صبحانه", "ناهار", "شام", "سفارشات", "مجموع" };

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
                ws.Cell(r, 2).Value = $"1404/10/{d:00}";
                ws.Cell(r, 3).Value = "روز";
                ws.Cell(r, 4).Value = 1; ws.Cell(r, 5).Value = 2; ws.Cell(r, 6).Value = 3;
                ws.Cell(r, 7).FormulaA1 = $"F{r}";
                ws.Cell(r, 8).FormulaA1 = $"E{r}";
                ws.Cell(r, 11).FormulaA1 = $"D{r}*350000";
                ws.Cell(r, 12).FormulaA1 = $"E{r}*1050000";
                ws.Cell(r, 13).FormulaA1 = $"F{r}*700000";
                ws.Cell(r, 14).FormulaA1 = $"(G{r}*180000)+(H{r}*170000)+(I{r}*75000)+(J{r}*75000)";
                ws.Cell(r, 15).FormulaA1 = $"SUM(K{r}:M{r})";
                ws.Range(r, 4, r, 10).Style.Fill.BackgroundColor = XLColor.LightYellow;
            }
            ws.Cell(33, 2).Value = "مجموع";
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
        total.Cell("C1").Value = "تعداد"; total.Range("C1:E1").Merge();
        total.Cell("C2").Value = "صبحانه"; total.Cell("D2").Value = "ناهار"; total.Cell("E2").Value = "شام";
        total.Cell("J2").Value = "صبحانه"; total.Cell("K2").Value = "ناهار";
        for (var d = 1; d <= 30; d++)
        {
            var r = d + 2;
            total.Cell(r, 1).Value = $"1404/10/{d:00}";
            string Sum(string col) => string.Join("+", SheetNames.Select(n => $"'{n}'!{col}{r}"));
            total.Cell(r, 3).FormulaA1 = Sum("D");
            total.Cell(r, 4).FormulaA1 = Sum("E");
            total.Cell(r, 5).FormulaA1 = Sum("F");
            total.Cell(r, 10).FormulaA1 = $"C{r}*490000";
            total.Cell(r, 11).FormulaA1 = $"D{r}*1610000";
        }

        var info = wb.AddWorksheet("اطلاعات");
        info.Cell("A1").Value = "هزینه میانگین هر وعده غذایی";
        info.Cell("A2").Value = "صبحانه"; info.Cell("A3").Value = 350000;

        wb.SaveAs(path);
    }
}
