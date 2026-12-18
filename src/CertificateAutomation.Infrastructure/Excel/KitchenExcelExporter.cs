using System.Globalization;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CertificateAutomation.Infrastructure.Data;
using Dapper;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace CertificateAutomation.Infrastructure.Excel;

/// <summary>
/// پر کردن اکسل ماهانهٔ آمار غذا از روی آمار روزانهٔ ثبت‌شده.
///
/// قاعدهٔ اصلی: فقط «خانه‌های ورودی» برگه‌های کارگاه نوشته می‌شوند، یعنی در ردیف هر تاریخ:
///   ● تعداد صبحانه، ناهار و شام؛
///   ● و اگر سفارشات این ماه ثبت شده باشد، تعداد نوشابه، دوغ، ماست و ترشی.
/// ستون‌های مبلغ و جمع، ردیف جمع، برگهٔ «مجموع» (یا هر برگه‌ای که از برگه‌های دیگر جمع می‌زند)،
/// قالب‌بندی، رنگ‌ها، عرض ستون‌ها و هر چیز دیگری دست نمی‌خورد. فایل اصلی هم تغییر نمی‌کند؛
/// نسخهٔ پرشده کنار آن ساخته می‌شود و Excel هنگام باز کردن، همهٔ فرمول‌ها را دوباره حساب می‌کند.
///
/// مستقیم با OpenXML کار می‌کند (نه بازنویسی کل فایل) تا هیچ چیز دیگری از فایل عوض نشود.
/// </summary>
public sealed class KitchenExcelExporter : IKitchenExcelExporter
{
    private static readonly string[] MealHeaders = { "صبحانه", "ناهار", "شام" };
    private static readonly string[] ExtraHeaders = { "نوشابه", "دوغ", "ماست", "ترشی" };

    private readonly ISqliteConnectionFactory _factory;
    private readonly IAppLogger _logger;

    public KitchenExcelExporter(ISqliteConnectionFactory factory, IAppLogger logger)
    {
        _factory = factory;
        _logger = logger;
    }

    // ------------------------------------------------------------------ ساختار برگه

    private sealed class SheetLayout
    {
        public string Name = string.Empty;
        public WorksheetPart Part = null!;
        public int DateCol = -1;
        public int WeekDayCol = -1;
        public int[] MealCols = { -1, -1, -1 };
        public int[] ExtraCols = { -1, -1, -1, -1 };
        public KitchenSheetRole Role;
        public string Reason = string.Empty;
        /// <summary>شمارهٔ ردیف‌های روز به ترتیب (ردیف اول = روز ۱).</summary>
        public List<uint> DayRows = new();
        public string? FirstDateText;
        public bool HasExtras => ExtraCols.All(c => c >= 0);
    }

    private static string NormalizeHeader(string? s)
        => (s ?? string.Empty).Replace('ي', 'ی').Replace('ك', 'ک').Replace("\u200C", "").Replace("\u00A0", "").Replace(" ", "").Trim();

    public static string NormalizeSheetName(string? s) => PlaceholderKey.Normalize(s);

    private static int ColumnIndex(string cellRef)
    {
        var col = 0;
        foreach (var ch in cellRef)
        {
            if (ch < 'A' || ch > 'Z') break;
            col = col * 26 + (ch - 'A' + 1);
        }
        return col;
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        while (index > 0)
        {
            var m = (index - 1) % 26;
            name = (char)('A' + m) + name;
            index = (index - 1) / 26;
        }
        return name;
    }

    private static uint RowIndexOf(string cellRef)
        => uint.Parse(new string(cellRef.SkipWhile(char.IsLetter).ToArray()), CultureInfo.InvariantCulture);

    private static string CellText(Cell? cell, SharedStringTable? sst)
    {
        if (cell is null) return string.Empty;
        if (cell.DataType?.Value == CellValues.SharedString)
        {
            if (sst is null || !int.TryParse(cell.CellValue?.Text, out var i)) return string.Empty;
            return sst.ElementAtOrDefault(i)?.InnerText ?? string.Empty;
        }
        if (cell.DataType?.Value == CellValues.InlineString)
            return cell.InlineString?.InnerText ?? string.Empty;
        return cell.CellValue?.Text ?? string.Empty;
    }

    private static Cell? CellAt(Row? row, int col)
        => row?.Elements<Cell>().FirstOrDefault(c => ColumnIndex(c.CellReference?.Value ?? "") == col);

    private static List<SheetLayout> ReadLayouts(SpreadsheetDocument doc)
    {
        var wb = doc.WorkbookPart!;
        var sst = wb.SharedStringTablePart?.SharedStringTable;
        var result = new List<SheetLayout>();

        foreach (var sheet in wb.Workbook.Sheets!.Elements<Sheet>())
        {
            if (wb.GetPartById(sheet.Id!) is not WorksheetPart part) continue;
            var layout = new SheetLayout { Name = sheet.Name?.Value ?? string.Empty, Part = part, Role = KitchenSheetRole.Other };
            result.Add(layout);

            var rows = part.Worksheet.GetFirstChild<SheetData>()?.Elements<Row>()
                .Where(r => r.RowIndex is not null).ToDictionary(r => r.RowIndex!.Value) ?? new Dictionary<uint, Row>();

            // سرستون‌ها در چند ردیف اول؛ اولین «صبحانه/ناهار/شام» (چپ‌ترین شمارهٔ ستون) ستون تعداد است،
            // چون ستون‌های مبلغ با همان عنوان‌ها بعد از آن‌ها می‌آیند.
            uint headerEnd = 0;
            foreach (var row in rows.Values.Where(r => r.RowIndex!.Value <= 6).OrderBy(r => r.RowIndex!.Value))
            {
                foreach (var cell in row.Elements<Cell>().OrderBy(c => ColumnIndex(c.CellReference?.Value ?? "")))
                {
                    var text = NormalizeHeader(CellText(cell, sst));
                    if (text.Length == 0) continue;
                    var col = ColumnIndex(cell.CellReference?.Value ?? "");
                    var hit = false;
                    if (text == "تاریخ" && layout.DateCol < 0) { layout.DateCol = col; hit = true; }
                    if (text == "روز" && layout.WeekDayCol < 0) { layout.WeekDayCol = col; hit = true; }
                    for (var i = 0; i < 3; i++)
                        if (text == MealHeaders[i] && layout.MealCols[i] < 0) { layout.MealCols[i] = col; hit = true; }
                    for (var i = 0; i < 4; i++)
                        if (text == ExtraHeaders[i] && layout.ExtraCols[i] < 0) { layout.ExtraCols[i] = col; hit = true; }
                    if (hit) headerEnd = Math.Max(headerEnd, row.RowIndex!.Value);
                }
            }

            if (layout.DateCol < 0 || layout.MealCols.Any(c => c < 0))
            {
                layout.Reason = "ستون تاریخ یا صبحانه/ناهار/شام ندارد — دست نمی‌خورد";
                continue;
            }

            // ردیف‌های روز: از زیر سرستون تا پیش از ردیف «مجموع» (یا ردیفی که جمع ستون را می‌گیرد).
            var lastRow = rows.Count == 0 ? headerEnd : rows.Keys.Max();
            uint? stop = null;
            for (var r = headerEnd + 1; r <= lastRow; r++)
            {
                rows.TryGetValue(r, out var row);
                var label = row?.Elements<Cell>()
                    .Where(c => ColumnIndex(c.CellReference?.Value ?? "") <= Math.Max(layout.DateCol, layout.WeekDayCol))
                    .Select(c => NormalizeHeader(CellText(c, sst))).FirstOrDefault(t => t.Length > 0);
                var mealFormula = CellAt(row, layout.MealCols[0])?.CellFormula?.Text ?? string.Empty;
                if (label == "مجموع" || label == "جمع" || mealFormula.Contains("SUM(", StringComparison.OrdinalIgnoreCase))
                {
                    stop = r;
                    break;
                }
            }

            var end = stop.HasValue ? stop.Value - 1 : lastRow;
            for (var r = headerEnd + 1; r <= end; r++) layout.DayRows.Add(r);
            if (!stop.HasValue)
            {
                // بدون ردیف جمع: فقط تا آخرین ردیفی که تاریخ (یا فرمول تاریخ) دارد.
                while (layout.DayRows.Count > 0)
                {
                    rows.TryGetValue(layout.DayRows[^1], out var lr);
                    var dc = CellAt(lr, layout.DateCol);
                    if (dc?.CellFormula is not null || CellText(dc, sst).Trim().Length > 0) break;
                    layout.DayRows.RemoveAt(layout.DayRows.Count - 1);
                }
            }

            if (layout.DayRows.Count == 0)
            {
                layout.Reason = "ردیف روز ندارد — دست نمی‌خورد";
                continue;
            }

            rows.TryGetValue(layout.DayRows[0], out var firstRow);
            layout.FirstDateText = CellText(CellAt(firstRow, layout.DateCol), sst);

            // برگهٔ «مجموع»: نامش «مجموع» است یا تعدادهایش از برگه‌های دیگر جمع زده می‌شود.
            var crossSheet = CellAt(firstRow, layout.MealCols[0])?.CellFormula?.Text?.Contains('!') == true;
            layout.Role = crossSheet || NormalizeHeader(layout.Name) == "مجموع" ? KitchenSheetRole.Totals : KitchenSheetRole.Workshop;
        }

        return result;
    }

    private static Stream OpenShared(string path)
        => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public Result<KitchenExcelAnalysis> Analyze(string filePath)
    {
        try
        {
            using var stream = OpenShared(filePath);
            using var doc = SpreadsheetDocument.Open(stream, false);
            var analysis = new KitchenExcelAnalysis { FilePath = filePath };
            var layouts = ReadLayouts(doc);

            foreach (var l in layouts)
            {
                analysis.Sheets.Add(new KitchenExcelSheetInfo
                {
                    SheetName = l.Name,
                    Role = l.Role,
                    Reason = l.Reason,
                    DayRowCount = l.DayRows.Count,
                    HasExtrasColumns = l.HasExtras
                });
            }

            var stat = layouts.Where(l => l.Role != KitchenSheetRole.Other).ToList();
            if (!stat.Any(l => l.Role == KitchenSheetRole.Workshop))
                return Result.Failure<KitchenExcelAnalysis>(
                    "در این فایل هیچ برگهٔ آمار کارگاه پیدا نشد (برگه‌ای با ستون «تاریخ» و «صبحانه/ناهار/شام» و ردیف‌های روز).");

            analysis.MinDayRows = stat.Min(l => l.DayRows.Count);
            var firstDate = stat.Select(l => l.FirstDateText).FirstOrDefault(t => PersianDate.TryNormalize(t, out _));
            if (firstDate is not null && PersianDate.TryNormalize(firstDate, out var fd))
                analysis.CurrentMonthInFile = fd.Substring(0, 7);
            return Result.Success(analysis);
        }
        catch (IOException ex)
        {
            return Result.Failure<KitchenExcelAnalysis>("فایل باز نشد: " + ex.Message);
        }
        catch (Exception ex)
        {
            _logger.Error("بررسی اکسل آمار غذا ناموفق بود.", ex);
            return Result.Failure<KitchenExcelAnalysis>("این فایل اکسل خوانده نشد (فقط xlsx پشتیبانی می‌شود): " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ داده‌های برنامه

    private sealed class DayData
    {
        public int Mask;
        /// <summary>WorkshopId → (صبحانه، ناهار، شام)</summary>
        public Dictionary<long, (int B, int L, int D)> Counts = new();
    }

    private (List<KitchenWorkshop> Workshops, Dictionary<string, DayData> Days) LoadMonth(int year, int month)
    {
        var prefix = $"{year:0000}/{month:00}/";
        var days = new Dictionary<string, DayData>(StringComparer.Ordinal);
        using var db = _factory.Create();
        var workshops = db.Query<KitchenWorkshop>("SELECT Id, Name, SheetName, SortOrder, IsActive FROM KitchenWorkshops ORDER BY SortOrder, Id;").ToList();
        foreach (var d in db.Query<(string Day, int Mask)>("SELECT Day, ExtrasMask FROM KitchenDays WHERE Day LIKE @p;", new { p = prefix + "%" }))
            days[d.Day] = new DayData { Mask = d.Mask };
        foreach (var c in db.Query<(string Day, long WorkshopId, int B, int L, int D)>(@"
SELECT d.Day, c.WorkshopId, c.Breakfast, c.Lunch, c.Dinner FROM KitchenCounts c JOIN KitchenDays d ON d.Id = c.DayId
WHERE d.Day LIKE @p;", new { p = prefix + "%" }))
            days[c.Day].Counts[c.WorkshopId] = (c.B, c.L, c.D);
        return (workshops, days);
    }

    public IReadOnlyList<KitchenWorkshopMonthTotal> GetMonthTotals(int year, int month)
    {
        var (workshops, days) = LoadMonth(year, month);
        var list = new List<KitchenWorkshopMonthTotal>();
        foreach (var w in workshops)
        {
            var t = new KitchenWorkshopMonthTotal { WorkshopId = w.Id, WorkshopName = w.Name, SheetName = w.SheetName };
            foreach (var d in days.Values)
            {
                if (!d.Counts.TryGetValue(w.Id, out var v)) continue;
                t.Breakfast += v.B; t.Lunch += v.L; t.Dinner += v.D;
                t.Soda += KitchenExtras.Count(d.Mask, KitchenExtra.Soda, v.B, v.L, v.D);
                t.Doogh += KitchenExtras.Count(d.Mask, KitchenExtra.Doogh, v.B, v.L, v.D);
                t.Yogurt += KitchenExtras.Count(d.Mask, KitchenExtra.Yogurt, v.B, v.L, v.D);
                t.Pickle += KitchenExtras.Count(d.Mask, KitchenExtra.Pickle, v.B, v.L, v.D);
            }
            if (w.IsActive || t.Breakfast + t.Lunch + t.Dinner > 0) list.Add(t);
        }
        return list;
    }

    // ------------------------------------------------------------------ پر کردن

    public Task<Result<KitchenExcelResult>> FillAsync(string sourcePath, string outputPath, int year, int month, CancellationToken ct = default)
        => Task.Run(() => Fill(sourcePath, outputPath, year, month), ct);

    private Result<KitchenExcelResult> Fill(string sourcePath, string outputPath, int year, int month)
    {
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
            return Result.Failure<KitchenExcelResult>("فایل خروجی نباید همان فایل الگو باشد.");

        var tmp = outputPath + ".tmp";
        try
        {
            using (var src = OpenShared(sourcePath))
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                src.CopyTo(dst);

            var result = new KitchenExcelResult { OutputPath = outputPath };
            var (workshops, data) = LoadMonth(year, month);
            var daysInMonth = PersianDate.DaysInMonth(year, month);
            var dates = Enumerable.Range(1, daysInMonth).Select(d => $"{year:0000}/{month:00}/{d:00}").ToList();

            using (var doc = SpreadsheetDocument.Open(tmp, true))
            {
                var layouts = ReadLayouts(doc).Where(l => l.Role != KitchenSheetRole.Other).ToList();
                var tooShort = layouts.Where(l => l.DayRows.Count < daysInMonth).ToList();
                if (tooShort.Count > 0)
                {
                    doc.Dispose();
                    TryDelete(tmp);
                    return Result.Failure<KitchenExcelResult>(PersianDate.ToPersianDigits(
                        $"این ماه {daysInMonth} روز دارد ولی برگه‌های زیر فقط {tooShort.Min(l => l.DayRows.Count)} ردیف روز دارند:\n" +
                        string.Join("، ", tooShort.Select(l => l.Name)) +
                        "\n\nبرای ماه‌های ۳۱ روزه، در فایل الگو یک ردیف روز (پیش از ردیف «مجموع») اضافه کنید."));
                }

                var missing = dates.Where(d => !data.ContainsKey(d)).ToList();
                if (missing.Count > 0)
                    result.Warnings.Add($"{missing.Count} روز آمار ثبت‌شده ندارد و ردیفش خالی ماند: " +
                                        string.Join("، ", missing.Select(d => PersianDate.ToPersianDigits(d.Substring(5)))));

                var sheetKeys = layouts.Where(l => l.Role == KitchenSheetRole.Workshop).Select(l => NormalizeSheetName(l.Name)).ToHashSet();
                var used = data.Values.SelectMany(d => d.Counts.Where(c => c.Value != (0, 0, 0)).Select(c => c.Key)).ToHashSet();
                foreach (var w in workshops.Where(w => used.Contains(w.Id) && !sheetKeys.Contains(NormalizeSheetName(w.SheetName))))
                    result.Warnings.Add($"برگهٔ «{w.SheetName}» برای کارگاه «{w.Name}» در فایل نیست؛ آمار این کارگاه فقط در «مجموع» حساب شد.");

                foreach (var layout in layouts)
                {
                    HashSet<long>? mapped = null;
                    if (layout.Role == KitchenSheetRole.Workshop)
                    {
                        var key = NormalizeSheetName(layout.Name);
                        mapped = workshops.Where(w => NormalizeSheetName(w.SheetName) == key).Select(w => w.Id).ToHashSet();
                        if (mapped.Count == 0)
                            result.Warnings.Add($"به برگهٔ «{layout.Name}» هیچ کارگاهی وصل نیست؛ فقط تاریخ‌هایش نوشته شد.");
                    }

                    var plan = new List<SheetWriter.Write>();
                    for (var i = 0; i < layout.DayRows.Count; i++)
                    {
                        var row = layout.DayRows[i];
                        var day = i < dates.Count ? dates[i] : null;

                        // تاریخ و روز هفته (اگر فرمول باشند، مثل برگه‌هایی که تاریخ را از برگهٔ اول می‌گیرند، دست نمی‌خورند)
                        plan.Add(SheetWriter.Write.Text(row, layout.DateCol, day, keepFormula: true));
                        if (layout.WeekDayCol > 0)
                            plan.Add(SheetWriter.Write.Text(row, layout.WeekDayCol, day is null ? null : PersianDate.WeekDayName(day), keepFormula: true));

                        int? b = null, l = null, d = null;
                        var extras = new int?[4];
                        if (day is not null && data.TryGetValue(day, out var dd))
                        {
                            int sb = 0, sl = 0, sd = 0;
                            foreach (var (wid, v) in dd.Counts)
                            {
                                if (mapped is not null && !mapped.Contains(wid)) continue;
                                sb += v.B; sl += v.L; sd += v.D;
                            }
                            b = sb; l = sl; d = sd;
                            for (var e = 0; e < 4; e++)
                            {
                                var n = KitchenExtras.Count(dd.Mask, (KitchenExtra)e, sb, sl, sd);
                                extras[e] = n > 0 ? n : null;
                            }
                        }

                        // در برگهٔ «مجموع» اگر خانه‌ای فرمول داشته باشد (خودش جمع می‌زند)، دست نمی‌خورد.
                        var keep = layout.Role == KitchenSheetRole.Totals;
                        plan.Add(SheetWriter.Write.Number(row, layout.MealCols[0], b, keep));
                        plan.Add(SheetWriter.Write.Number(row, layout.MealCols[1], l, keep));
                        plan.Add(SheetWriter.Write.Number(row, layout.MealCols[2], d, keep));
                        if (layout.HasExtras)
                            for (var e = 0; e < 4; e++)
                                plan.Add(SheetWriter.Write.Number(row, layout.ExtraCols[e], extras[e], keep));
                    }

                    var writer = new SheetWriter(layout.Part);
                    var (written, skipped) = writer.Apply(plan);
                    foreach (var sref in skipped)
                        result.Warnings.Add($"برگهٔ «{layout.Name}»، خانهٔ {sref}: فرمول مشترک با خانه‌های دیگر دارد و دست نخورد.");
                    result.CellsWritten += written;
                    result.SheetsFilled++;
                    layout.Part.Worksheet.Save();
                }

                // Excel هنگام باز کردن همه‌چیز را دوباره حساب کند (مبلغ‌ها، جمع‌ها و تاریخ‌های فرمولی).
                var wb = doc.WorkbookPart!;
                if (wb.CalculationChainPart is not null)
                    wb.DeletePart(wb.CalculationChainPart);
                var calc = wb.Workbook.CalculationProperties;
                if (calc is null)
                {
                    calc = new CalculationProperties();
                    DocumentFormat.OpenXml.OpenXmlElement? anchor =
                        (DocumentFormat.OpenXml.OpenXmlElement?)wb.Workbook.DefinedNames
                        ?? (DocumentFormat.OpenXml.OpenXmlElement?)wb.Workbook.ExternalReferences
                        ?? (DocumentFormat.OpenXml.OpenXmlElement?)wb.Workbook.FunctionGroups
                        ?? wb.Workbook.Sheets;
                    wb.Workbook.InsertAfter(calc, anchor);
                }
                calc.FullCalculationOnLoad = true;
                wb.Workbook.Save();
            }

            if (File.Exists(outputPath)) File.Delete(outputPath);
            File.Move(tmp, outputPath);
            return Result.Success(result);
        }
        catch (IOException ex)
        {
            TryDelete(tmp);
            return Result.Failure<KitchenExcelResult>("فایل خروجی ساخته نشد (شاید فایلی با همین نام در Excel باز است): " + ex.Message);
        }
        catch (Exception ex)
        {
            TryDelete(tmp);
            _logger.Error("پر کردن اکسل آمار غذا ناموفق بود.", ex);
            return Result.Failure<KitchenExcelResult>(ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }

    /// <summary>نوشتن در خانه‌ها با حفظ قالب (StyleIndex) و بدون دست زدن به خانه‌های دیگر.</summary>
    private sealed class SheetWriter
    {
        public sealed record Write(uint Row, int Col, string? TextValue, int? NumberValue, bool IsText, bool KeepFormula)
        {
            public static Write Text(uint row, int col, string? value, bool keepFormula) => new(row, col, value, null, true, keepFormula);
            public static Write Number(uint row, int col, int? value, bool keepFormula) => new(row, col, null, value, false, keepFormula);
        }

        private readonly SheetData _data;

        public SheetWriter(WorksheetPart part)
        {
            _data = part.Worksheet.GetFirstChild<SheetData>() ?? part.Worksheet.AppendChild(new SheetData());
        }

        /// <summary>
        /// اعمال. خانه‌ای که فرمول دارد و KeepFormula خواسته شده، دست نمی‌خورد؛ خانه‌ای که سرِ یک فرمول مشترک است
        /// و بقیهٔ گروهش بازنویسی نمی‌شود هم رد می‌شود (تا فرمول خانه‌های دیگر خراب نشود).
        /// </summary>
        public (int Written, List<string> Skipped) Apply(List<Write> plan)
        {
            var targets = new HashSet<string>(plan.Select(p => ColumnName(p.Col) + p.Row));
            var skipped = new List<string>();
            var written = 0;

            foreach (var w in plan)
            {
                var reference = ColumnName(w.Col) + w.Row;
                var existing = Find(w.Row, reference);

                if (existing?.CellFormula is { } f)
                {
                    if (w.KeepFormula) continue;
                    if (f.FormulaType?.Value == CellFormulaValues.Shared && f.Reference?.Value is { } range &&
                        !RangeCells(range).All(targets.Contains))
                    {
                        skipped.Add(reference);
                        continue;
                    }
                }

                var empty = w.IsText ? string.IsNullOrEmpty(w.TextValue) : w.NumberValue is null;
                if (existing is null && empty) continue; // خانهٔ نبوده و خالی می‌ماند

                var cell = existing ?? Create(w.Row, w.Col, reference);
                cell.CellFormula = null;
                cell.InlineString = null;
                cell.CellValue = null;
                cell.DataType = null;
                if (!empty)
                {
                    if (w.IsText)
                    {
                        cell.DataType = CellValues.InlineString;
                        cell.InlineString = new InlineString(new Text(w.TextValue!));
                    }
                    else
                    {
                        cell.CellValue = new CellValue(w.NumberValue!.Value.ToString(CultureInfo.InvariantCulture));
                    }
                }
                written++;
            }

            return (written, skipped);
        }

        private Cell? Find(uint rowIndex, string reference)
            => _data.Elements<Row>().FirstOrDefault(r => r.RowIndex?.Value == rowIndex)?
                .Elements<Cell>().FirstOrDefault(c => c.CellReference?.Value == reference);

        private static IEnumerable<string> RangeCells(string range)
        {
            var parts = range.Split(':');
            if (parts.Length != 2) { yield return range; yield break; }
            int c1 = ColumnIndex(parts[0]), c2 = ColumnIndex(parts[1]);
            uint r1 = RowIndexOf(parts[0]), r2 = RowIndexOf(parts[1]);
            for (var c = c1; c <= c2; c++)
                for (var r = r1; r <= r2; r++)
                    yield return ColumnName(c) + r;
        }

        private Cell Create(uint rowIndex, int col, string reference)
        {
            var row = _data.Elements<Row>().FirstOrDefault(r => r.RowIndex?.Value == rowIndex);
            if (row is null)
            {
                row = new Row { RowIndex = rowIndex };
                var after = _data.Elements<Row>().FirstOrDefault(r => (r.RowIndex?.Value ?? 0) > rowIndex);
                if (after is null) _data.Append(row); else _data.InsertBefore(row, after);
            }

            var cell = row.Elements<Cell>().FirstOrDefault(c => c.CellReference?.Value == reference);
            if (cell is not null) return cell;

            cell = new Cell { CellReference = reference };

            // قالب همان ستون از ردیف بالا (تا خانهٔ تازه شکل بقیه را داشته باشد)
            var above = _data.Elements<Row>().Where(r => (r.RowIndex?.Value ?? 0) < rowIndex).Reverse()
                .Select(r => r.Elements<Cell>().FirstOrDefault(c => ColumnIndex(c.CellReference?.Value ?? "") == col))
                .FirstOrDefault(c => c is not null);
            if (above?.StyleIndex is not null) cell.StyleIndex = above.StyleIndex.Value;

            var next = row.Elements<Cell>().FirstOrDefault(c => ColumnIndex(c.CellReference?.Value ?? "") > col);
            if (next is null) row.Append(cell); else row.InsertBefore(cell, next);

            // «spans» فقط راهنمای سرعت است؛ چون خانهٔ تازه ممکن است بیرونش باشد، برداشته می‌شود.
            row.Spans = null;
            return cell;
        }
    }
}
