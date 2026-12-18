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
        public int[] MealCols = { -1, -1, -1 };
        public int[] ExtraCols = { -1, -1, -1, -1 };
        public bool IsWorkshop;
        public string Reason = string.Empty;
        /// <summary>تاریخ (yyyy/MM/dd) → شمارهٔ ردیف.</summary>
        public Dictionary<string, uint> DateRows = new();
        public bool HasExtras => ExtraCols.All(c => c >= 0);
    }

    private static string NormalizeHeader(string? s)
        => (s ?? string.Empty).Replace('ي', 'ی').Replace('ك', 'ک').Replace("\u200C", "").Replace(" ", "").Trim();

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

    private static string CellText(Cell cell, SharedStringTable? sst)
    {
        if (cell.DataType?.Value == CellValues.SharedString)
        {
            if (sst is null || !int.TryParse(cell.CellValue?.Text, out var i)) return string.Empty;
            return sst.ElementAtOrDefault(i)?.InnerText ?? string.Empty;
        }
        if (cell.DataType?.Value == CellValues.InlineString)
            return cell.InlineString?.InnerText ?? string.Empty;
        return cell.CellValue?.Text ?? string.Empty;
    }

    private static List<SheetLayout> ReadLayouts(SpreadsheetDocument doc)
    {
        var wb = doc.WorkbookPart!;
        var sst = wb.SharedStringTablePart?.SharedStringTable;
        var result = new List<SheetLayout>();

        foreach (var sheet in wb.Workbook.Sheets!.Elements<Sheet>())
        {
            if (wb.GetPartById(sheet.Id!) is not WorksheetPart part) continue;
            var layout = new SheetLayout { Name = sheet.Name?.Value ?? string.Empty, Part = part };
            result.Add(layout);

            var rows = part.Worksheet.GetFirstChild<SheetData>()?.Elements<Row>().ToList() ?? new List<Row>();

            // سرستون‌ها در چند ردیف اول؛ اولین (چپ‌ترین شمارهٔ ستون) «صبحانه/ناهار/شام» ستون تعداد است،
            // چون ستون‌های مبلغ (با همان عنوان‌ها) بعد از آن‌ها می‌آیند.
            uint headerEnd = 0;
            foreach (var row in rows.Where(r => (r.RowIndex?.Value ?? 0) <= 6))
            {
                foreach (var cell in row.Elements<Cell>().OrderBy(c => ColumnIndex(c.CellReference?.Value ?? "")))
                {
                    var text = NormalizeHeader(CellText(cell, sst));
                    if (text.Length == 0) continue;
                    var col = ColumnIndex(cell.CellReference?.Value ?? "");
                    var hit = false;
                    if (text == "تاریخ" && layout.DateCol < 0) { layout.DateCol = col; hit = true; }
                    for (var i = 0; i < 3; i++)
                        if (text == MealHeaders[i] && layout.MealCols[i] < 0) { layout.MealCols[i] = col; hit = true; }
                    for (var i = 0; i < 4; i++)
                        if (text == ExtraHeaders[i] && layout.ExtraCols[i] < 0) { layout.ExtraCols[i] = col; hit = true; }
                    if (hit) headerEnd = Math.Max(headerEnd, row.RowIndex?.Value ?? 0);
                }
            }

            if (layout.DateCol < 0 || layout.MealCols.Any(c => c < 0))
            {
                layout.Reason = "ستون تاریخ یا صبحانه/ناهار/شام پیدا نشد";
                continue;
            }

            var crossSheet = false;
            foreach (var row in rows.Where(r => (r.RowIndex?.Value ?? 0) > headerEnd))
            {
                var dateCell = row.Elements<Cell>().FirstOrDefault(c => ColumnIndex(c.CellReference?.Value ?? "") == layout.DateCol);
                if (dateCell is null) continue;
                if (!PersianDate.TryNormalize(CellText(dateCell, sst), out var day)) continue;
                layout.DateRows[day] = row.RowIndex!.Value;

                // اگر خانهٔ صبحانهٔ این ردیف فرمولی از برگهٔ دیگر دارد، این برگهٔ «جمع» است، نه برگهٔ کارگاه.
                var meal = row.Elements<Cell>().FirstOrDefault(c => ColumnIndex(c.CellReference?.Value ?? "") == layout.MealCols[0]);
                if (meal?.CellFormula?.Text?.Contains('!') == true) crossSheet = true;
            }

            if (crossSheet || NormalizeHeader(layout.Name) == "مجموع")
            {
                layout.Reason = "برگهٔ جمع (از برگه‌های دیگر جمع می‌زند) — دست نمی‌خورد";
                continue;
            }
            if (layout.DateRows.Count == 0)
            {
                layout.Reason = "ردیف تاریخ‌دار ندارد";
                continue;
            }

            layout.IsWorkshop = true;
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
            var days = new SortedSet<string>(StringComparer.Ordinal);

            foreach (var l in ReadLayouts(doc))
            {
                analysis.Sheets.Add(new KitchenExcelSheetInfo
                {
                    SheetName = l.Name,
                    IsWorkshopSheet = l.IsWorkshop,
                    Reason = l.Reason,
                    DateRowCount = l.DateRows.Count,
                    HasExtrasColumns = l.HasExtras
                });
                if (l.IsWorkshop) foreach (var d in l.DateRows.Keys) days.Add(d);
            }

            analysis.Days.AddRange(days);
            var month = days.GroupBy(d => d.Substring(0, 7)).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            if (month is not null)
            {
                analysis.Year = int.Parse(month.Substring(0, 4), CultureInfo.InvariantCulture);
                analysis.Month = int.Parse(month.Substring(5, 2), CultureInfo.InvariantCulture);
            }

            if (!analysis.Sheets.Any(s => s.IsWorkshopSheet))
                return Result.Failure<KitchenExcelAnalysis>(
                    "در این فایل هیچ برگهٔ آمار کارگاه پیدا نشد (برگه‌ای با ستون «تاریخ» و «صبحانه/ناهار/شام» و ردیف‌های تاریخ‌دار).");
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

    // ------------------------------------------------------------------ پر کردن

    private sealed class DayData
    {
        public int Mask;
        /// <summary>WorkshopId → (صبحانه، ناهار، شام)</summary>
        public Dictionary<long, (int B, int L, int D)> Counts = new();
    }

    public Task<Result<KitchenExcelResult>> FillAsync(string sourcePath, string outputPath, CancellationToken ct = default)
        => Task.Run(() => Fill(sourcePath, outputPath), ct);

    private Result<KitchenExcelResult> Fill(string sourcePath, string outputPath)
    {
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
            return Result.Failure<KitchenExcelResult>("فایل خروجی نباید همان فایل اصلی باشد.");

        var tmp = outputPath + ".tmp";
        try
        {
            using (var src = OpenShared(sourcePath))
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                src.CopyTo(dst);

            var result = new KitchenExcelResult { OutputPath = outputPath };

            // داده‌های برنامه
            List<KitchenWorkshop> workshops;
            var data = new Dictionary<string, DayData>(StringComparer.Ordinal);
            using (var db = _factory.Create())
            {
                workshops = db.Query<KitchenWorkshop>("SELECT Id, Name, SheetName, SortOrder, IsActive FROM KitchenWorkshops ORDER BY SortOrder, Id;").ToList();
                foreach (var d in db.Query<(long Id, string Day, int Mask)>("SELECT Id, Day, ExtrasMask FROM KitchenDays;"))
                    data[d.Day] = new DayData { Mask = d.Mask };
                foreach (var c in db.Query<(string Day, long WorkshopId, int B, int L, int D)>(@"
SELECT d.Day, c.WorkshopId, c.Breakfast, c.Lunch, c.Dinner FROM KitchenCounts c JOIN KitchenDays d ON d.Id = c.DayId;"))
                    data[c.Day].Counts[c.WorkshopId] = (c.B, c.L, c.D);
            }

            using (var doc = SpreadsheetDocument.Open(tmp, true))
            {
                var layouts = ReadLayouts(doc);
                var workshopSheets = layouts.Where(l => l.IsWorkshop).ToList();
                var fileDays = workshopSheets.SelectMany(l => l.DateRows.Keys).Distinct().OrderBy(d => d).ToList();

                // سفارشات فقط وقتی نوشته می‌شود که برای روزهای این فایل چیزی ثبت شده باشد؛
                // وگرنه ستون‌های سفارشات (و فرمول‌های دستی‌شان) دست نمی‌خورد.
                var writeExtras = fileDays.Any(d => data.TryGetValue(d, out var x) && x.Mask != 0);
                result.ExtrasWritten = writeExtras;
                if (!writeExtras)
                    result.Warnings.Add("سفارشات (نوشابه، دوغ، ماست، ترشی) برای این ماه ثبت نشده؛ آن ستون‌ها دست نخورد.");

                var missingDays = fileDays.Where(d => !data.ContainsKey(d)).ToList();
                if (missingDays.Count > 0)
                    result.Warnings.Add($"{missingDays.Count} روز در برنامه آمار ثبت‌شده ندارد و ردیفش دست نخورد: " +
                                        string.Join("، ", missingDays.Select(d => PersianDate.ToPersianDigits(d.Substring(5)))));

                // کارگاه‌هایی که در این ماه آمار دارند ولی برگه‌شان در فایل نیست
                var sheetKeys = workshopSheets.ToDictionary(l => NormalizeSheetName(l.Name));
                var usedIds = fileDays.Where(data.ContainsKey).SelectMany(d => data[d].Counts.Where(c => c.Value != (0, 0, 0)).Select(c => c.Key)).ToHashSet();
                foreach (var w in workshops.Where(w => usedIds.Contains(w.Id) && !sheetKeys.ContainsKey(NormalizeSheetName(w.SheetName))))
                    result.Warnings.Add($"برگهٔ «{w.SheetName}» برای کارگاه «{w.Name}» در فایل پیدا نشد؛ آمار این کارگاه در اکسل نوشته نشد.");

                foreach (var layout in workshopSheets)
                {
                    var key = NormalizeSheetName(layout.Name);
                    var mapped = workshops.Where(w => NormalizeSheetName(w.SheetName) == key).Select(w => w.Id).ToHashSet();
                    if (mapped.Count == 0)
                    {
                        result.Warnings.Add($"به برگهٔ «{layout.Name}» هیچ کارگاهی وصل نیست؛ این برگه دست نخورد.");
                        continue;
                    }

                    var writer = new SheetWriter(layout.Part);
                    var plan = new List<(uint Row, int Col, int? Value)>();

                    foreach (var (day, rowIndex) in layout.DateRows)
                    {
                        if (!data.TryGetValue(day, out var dd)) continue;
                        int b = 0, l = 0, d = 0;
                        foreach (var (wid, v) in dd.Counts)
                        {
                            if (!mapped.Contains(wid)) continue;
                            b += v.B; l += v.L; d += v.D;
                        }

                        plan.Add((rowIndex, layout.MealCols[0], b));
                        plan.Add((rowIndex, layout.MealCols[1], l));
                        plan.Add((rowIndex, layout.MealCols[2], d));

                        if (writeExtras && layout.HasExtras)
                        {
                            for (var e = 0; e < 4; e++)
                            {
                                var n = KitchenExtras.Count(dd.Mask, (KitchenExtra)e, b, l, d);
                                plan.Add((rowIndex, layout.ExtraCols[e], n > 0 ? n : null));
                            }
                        }
                    }

                    var skipped = writer.Apply(plan);
                    foreach (var s in skipped)
                        result.Warnings.Add($"برگهٔ «{layout.Name}»، خانهٔ {s}: فرمول مشترک با خانه‌های دیگر دارد و دست نخورد.");

                    result.CellsWritten += plan.Count - skipped.Count;
                    result.SheetsFilled++;
                    layout.Part.Worksheet.Save();
                }

                // Excel هنگام باز کردن همه‌چیز را دوباره حساب کند (مبلغ‌ها و جمع‌ها با عددهای جدید).
                var wb = doc.WorkbookPart!;
                if (wb.CalculationChainPart is not null)
                    wb.DeletePart(wb.CalculationChainPart);
                var calc = wb.Workbook.CalculationProperties;
                if (calc is null)
                {
                    calc = new CalculationProperties();
                    // جای درست در ساختار workbook: بعد از definedNames / externalReferences / sheets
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
            return Result.Failure<KitchenExcelResult>("فایل خروجی ساخته نشد (شاید همان فایل در Excel باز است): " + ex.Message);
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

    /// <summary>نوشتن عدد در خانه‌ها با حفظ قالب (StyleIndex) و بدون دست زدن به خانه‌های دیگر.</summary>
    private sealed class SheetWriter
    {
        private readonly SheetData _data;

        public SheetWriter(WorksheetPart part)
        {
            _data = part.Worksheet.GetFirstChild<SheetData>() ?? part.Worksheet.AppendChild(new SheetData());
        }

        /// <summary>اعمال؛ خانه‌هایی که سرِ یک فرمول مشترک‌اند و بقیهٔ گروهشان بازنویسی نمی‌شود، رد می‌شوند.</summary>
        public List<string> Apply(List<(uint Row, int Col, int? Value)> plan)
        {
            var targets = new HashSet<string>(plan.Select(p => ColumnName(p.Col) + p.Row));
            var skipped = new List<string>();

            foreach (var (row, col, value) in plan)
            {
                var reference = ColumnName(col) + row;
                var cell = GetOrCreate(row, col, reference);

                var f = cell.CellFormula;
                if (f?.FormulaType?.Value == CellFormulaValues.Shared && f.Reference?.Value is { } range &&
                    !RangeCells(range).All(targets.Contains))
                {
                    skipped.Add(reference);
                    continue;
                }

                cell.CellFormula = null;
                cell.DataType = null;
                cell.CellValue = value is null ? null : new CellValue(value.Value.ToString(CultureInfo.InvariantCulture));
            }

            return skipped;
        }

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

        private Cell GetOrCreate(uint rowIndex, int col, string reference)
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
