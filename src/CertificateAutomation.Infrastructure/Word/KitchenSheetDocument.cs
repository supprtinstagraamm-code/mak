using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace CertificateAutomation.Infrastructure.Word;

/// <summary>
/// برگهٔ A5 «آمار روزانه غذا» برای آشپزخانه، به همان شکل برگهٔ کاغذی فعلی:
/// عنوان، روز و تاریخ، جدول کارگاه‌ها (صبحانه/ناهار/شام)، توضیحات روز، ردیف جمع و توضیحات ۱ تا ۴.
/// به‌صورت فایل Word ساخته می‌شود تا با همان مسیر چاپ و PDF برنامه چاپ شود.
/// </summary>
internal static class KitchenSheetDocument
{
    private const string Font = "B Nazanin";

    // A5 عمودی: ۱۴۸×۲۱۰ میلی‌متر
    private const uint PageWidth = 8391;
    private const uint PageHeight = 11906;
    private const int Margin = 680;

    private const int NameWidth = 2350;
    private const int MealWidth = 1540;
    private static int TableWidth => NameWidth + 3 * MealWidth;

    /// <summary>
    /// راست‌چین در Word: در پاراگراف راست‌به‌چپ (w:bidi)، Word مقدار w:jc را نسبت به جهت پاراگراف می‌خواند؛
    /// یعنی «left» = شروع سطر = سمت راست صفحه. اگر «right» بنویسیم، متن فارسی چپ‌چین دیده می‌شود.
    /// </summary>
    private static readonly JustificationValues VisualRight = JustificationValues.Left;

    public static void Build(string path, KitchenDaySheet sheet, KitchenNotes notes, bool isReprintAfterEdit)
    {
        var tmp = path + ".tmp";
        using (var doc = WordprocessingDocument.Create(tmp, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();

            var title = sheet.EditedAfterPrint ? "آمار روزانه غذا (اصلاحیه)" : "آمار روزانه غذا";
            body.Append(Para(title, 32, bold: true, spacingAfter: 240));

            body.Append(BuildTable(sheet, notes));

            body.Append(new SectionProperties(
                new PageSize { Width = PageWidth, Height = PageHeight },
                new PageMargin
                {
                    Top = Margin, Bottom = Margin, Left = (uint)Margin, Right = (uint)Margin,
                    Header = 300, Footer = 300, Gutter = 0
                },
                new BiDi()));

            main.Document = new Document(body);
            main.Document.Save();
        }

        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    private static Table BuildTable(KitchenDaySheet sheet, KitchenNotes notes)
    {
        var table = new Table();
        table.Append(new TableProperties(
            new BiDiVisual(),
            new TableWidth { Width = TableWidth.ToString(), Type = TableWidthUnitValues.Dxa },
            new TableJustification { Val = TableRowAlignmentValues.Center },
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 10 },
                new LeftBorder { Val = BorderValues.Single, Size = 10 },
                new BottomBorder { Val = BorderValues.Single, Size = 10 },
                new RightBorder { Val = BorderValues.Single, Size = 10 },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 6 },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 6 }),
            new TableLayout { Type = TableLayoutValues.Fixed },
            new TableCellMarginDefault(
                new TopMargin { Width = "30", Type = TableWidthUnitValues.Dxa },
                new TableCellLeftMargin { Width = 90, Type = TableWidthValues.Dxa },
                new BottomMargin { Width = "30", Type = TableWidthUnitValues.Dxa },
                new TableCellRightMargin { Width = 90, Type = TableWidthValues.Dxa })));

        table.Append(new TableGrid(
            new GridColumn { Width = NameWidth.ToString() },
            new GridColumn { Width = MealWidth.ToString() },
            new GridColumn { Width = MealWidth.ToString() },
            new GridColumn { Width = MealWidth.ToString() }));

        // ردیف ۱: روز هفته | تاریخ
        table.Append(Row(400,
            Cell(sheet.WeekDay, NameWidth, bold: true, size: 22),
            Cell(Fa(sheet.Day), 3 * MealWidth, bold: true, size: 24, span: 3, ltr: true)));

        // ردیف ۲: عنوان ستون‌ها (خانهٔ اول با خط مورب، مثل برگهٔ فعلی)
        var corner = Cell(string.Empty, NameWidth, diagonal: true);
        table.Append(Row(400, corner,
            Cell("صبحانه", MealWidth, bold: true),
            Cell("ناهار", MealWidth, bold: true),
            Cell("شام", MealWidth, bold: true)));

        foreach (var r in sheet.Rows)
        {
            table.Append(Row(470,
                Cell(r.WorkshopName, NameWidth, bold: true, align: VisualRight),
                Cell(Num(r.Breakfast), MealWidth, bold: true),
                Cell(Num(r.Lunch), MealWidth, bold: true),
                Cell(Num(r.Dinner), MealWidth, bold: true)));
        }

        // توضیحات روز (جای کافی برای نوشتن دستی هم دارد)
        table.Append(Row(820,
            Cell("توضیحات :  " + (sheet.Note ?? string.Empty), TableWidth, bold: true, size: 20,
                span: 4, align: VisualRight, vAlign: TableVerticalAlignmentValues.Top)));

        // جمع
        table.Append(Row(400,
            Cell("جمع", NameWidth, bold: true, shade: true, size: 24),
            Cell(Num(sheet.TotalBreakfast), MealWidth, bold: true, shade: true),
            Cell(Num(sheet.TotalLunch), MealWidth, bold: true, shade: true),
            Cell(Num(sheet.TotalDinner), MealWidth, bold: true, shade: true)));

        // توضیحات ثابت ۱ تا ۴
        for (var i = 0; i < 4; i++)
        {
            var text = notes.Lines.ElementAtOrDefault(i) ?? string.Empty;
            table.Append(Row(420,
                Cell($"توضیحات{Fa((i + 1).ToString())} :  {text}", TableWidth, bold: true, size: 19,
                    span: 4, align: VisualRight)));
        }

        return table;
    }

    private static string Fa(string s) => PersianDate.ToPersianDigits(s);
    private static string Num(int n) => Fa(n.ToString());

    private static TableRow Row(int height, params TableCell[] cells)
    {
        var row = new TableRow(new TableRowProperties(
            new TableRowHeight { Val = (uint)height, HeightType = HeightRuleValues.AtLeast },
            new CantSplit()));
        row.Append(cells);
        return row;
    }

    private static TableCell Cell(string text, int width, bool bold = false, int size = 22, int span = 1,
        JustificationValues? align = null, TableVerticalAlignmentValues? vAlign = null, bool shade = false,
        bool diagonal = false, bool ltr = false)
    {
        // ترتیب عناصر طبق استاندارد Word: tcW، gridSpan، tcBorders، shd، vAlign
        var props = new TableCellProperties(new TableCellWidth { Width = width.ToString(), Type = TableWidthUnitValues.Dxa });
        if (span > 1) props.Append(new GridSpan { Val = span });
        if (diagonal)
            props.Append(new TableCellBorders(new TopLeftToBottomRightCellBorder { Val = BorderValues.Single, Size = 6 }));
        if (shade) props.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = "EDEDED", Color = "auto" });
        props.Append(new TableCellVerticalAlignment { Val = vAlign ?? TableVerticalAlignmentValues.Center });

        return new TableCell(props, Para(text, size, bold, align ?? JustificationValues.Center, ltr: ltr));
    }

    /// <param name="ltr">
    /// برای تاریخ: متن چپ‌به‌راست نوشته می‌شود تا Word ترتیب «سال/ماه/روز» را برعکس نکند
    /// (در Run راست‌به‌چپ، Word تاریخ را ۲۲/۰۸/۱۴۰۵ نشان می‌دهد).
    /// </param>
    private static Paragraph Para(string text, int size, bool bold, JustificationValues? align = null, int spacingAfter = 0,
        bool ltr = false)
    {
        var runProps = new RunProperties(
            new RunFonts { Ascii = Font, HighAnsi = Font, ComplexScript = Font, EastAsia = Font },
            new FontSize { Val = size.ToString() },
            new FontSizeComplexScript { Val = size.ToString() });
        if (!ltr) runProps.Append(new RightToLeftText());
        else text = BidiText.ProtectNumbers(text);
        if (bold)
        {
            runProps.InsertAt(new Bold(), 1);
            runProps.InsertAt(new BoldComplexScript(), 2);
        }

        return new Paragraph(
            new ParagraphProperties(
                new BiDi(),
                new SpacingBetweenLines { Before = "0", After = spacingAfter.ToString(), Line = "240", LineRule = LineSpacingRuleValues.Auto },
                new Justification { Val = align ?? JustificationValues.Center }),
            new Run(runProps, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }
}
