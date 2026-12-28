using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace CertificateAutomation.Infrastructure.Word;

/// <summary>
/// قالب پیش‌فرض «حکم مأموریت» (A5، با کادر دور صفحه) به شکل نمونهٔ فعلی؛ با فیلدهای {{...}}.
/// فقط وقتی ساخته می‌شود که پوشهٔ قالب‌های مأموریت خالی باشد. کاربر می‌تواند آن را در Word ویرایش کند
/// یا قالب خودش را جایگزین کند.
/// </summary>
internal static class MissionTemplateDocument
{
    public const string DefaultFileName = "حکم مأموریت.docx";

    private const string Font = "B Nazanin";

    // در پاراگراف راست‌به‌چپ، Word «left» را «شروع سطر» (سمت راست) می‌خواند.
    private static readonly JustificationValues VisualRight = JustificationValues.Left;
    private static readonly JustificationValues VisualLeft = JustificationValues.Right;

    public static void Build(string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();

        body.Append(P(new[] { ("بسمه تعالی", true) }, 24, JustificationValues.Center, after: 60));
        body.Append(P(new[] { ("تاریخ: ", true), ("{{تاریخ}}", true) }, 24, VisualLeft, after: 60));
        body.Append(P(new[] { ("شماره: ", true), ("{{شماره_نامه}}", true) }, 24, VisualLeft, after: 300));
        body.Append(P(new[] { ("حکم مأموریت", true) }, 32, JustificationValues.Center, after: 300));

        body.Append(P(new[]
        {
            ("به موجب این حکم به برادر ", false), ("{{نام_کامل}}", true), (" فرزند ", false), ("{{نام_پدر}}", true)
        }, 24, VisualRight));
        body.Append(P(new[]
        {
            ("دارای شماره شناسنامه ", false), ("{{شماره_شناسنامه}}", true), (" نوع عضویت ", false), ("{{نوع_عضویت}}", true),
            (" مأموریت داده می‌شود به مدت ", false), ("{{مدت}}", true), ("/ ", false), ("{{مدت_حروف}}", true),
            (" روز از تاریخ ", false), ("{{از_تاریخ}}", true), (" لغایت ", false), ("{{تا_تاریخ}}", true)
        }, 24, JustificationValues.Both));
        body.Append(P(new[] { ("به منظور: ", false), ("{{منظور}}", false) }, 24, VisualRight));
        body.Append(P(new[] { ("به مقصد: ", true), ("{{مسیر}}", true) }, 24, VisualRight));
        body.Append(P(new[] { ("عزیمت نموده و پس از مراجعت گزارش کار خود را به مسئول ذیربط ارائه نماید.", false) }, 24, VisualRight));
        body.Append(P(new[] { ("همراهان: ", false), ("{{همراهان}}", false) }, 24, VisualRight));
        body.Append(P(new[]
        {
            ("وسیله مسافرت:   ", true), ("زمینی ", false), ("{{زمینی}}", false), ("      هوایی ", false), ("{{هوایی}}", false),
            ("      دریایی ", false), ("{{دریایی}}", false)
        }, 24, VisualRight));
        body.Append(P(new[] { ("شماره پلاک: ", true), ("{{پلاک}}", true) }, 24, VisualRight));
        body.Append(P(new[] { ("توضیحات: ", true), ("{{توضیحات}}", false) }, 24, VisualRight, after: 500));

        body.Append(P(new[] { ("{{ریاست}}", true) }, 24, VisualLeft, after: 60, indentFromLeft: 600));
        body.Append(P(new[] { ("{{رئیس}}", true) }, 24, VisualLeft, indentFromLeft: 800));

        // A5 عمودی با کادر دور صفحه
        body.Append(new SectionProperties(
            new PageSize { Width = 8391, Height = 11906 },
            new PageMargin { Top = 850, Bottom = 850, Left = 900U, Right = 900U, Header = 400, Footer = 400, Gutter = 0 },
            new PageBorders(
                new TopBorder { Val = BorderValues.Single, Size = 8, Space = 18, Color = "8B3A3A" },
                new LeftBorder { Val = BorderValues.Single, Size = 8, Space = 18, Color = "8B3A3A" },
                new BottomBorder { Val = BorderValues.Single, Size = 8, Space = 18, Color = "8B3A3A" },
                new RightBorder { Val = BorderValues.Single, Size = 8, Space = 18, Color = "8B3A3A" })
            { OffsetFrom = PageBorderOffsetValues.Text },
            new BiDi()));

        main.Document = new Document(body);
        main.Document.Save();
    }

    private static Paragraph P((string Text, bool Bold)[] runs, int size, JustificationValues align, int after = 160,
        int indentFromLeft = 0)
    {
        var pPr = new ParagraphProperties(
            new BiDi(),
            new SpacingBetweenLines { Before = "0", After = after.ToString(), Line = "360", LineRule = LineSpacingRuleValues.Auto });
        if (indentFromLeft > 0)
            pPr.Append(new Indentation { Right = indentFromLeft.ToString() }); // در متن راست‌به‌چپ «Right» = فاصله از لبهٔ چپ
        pPr.Append(new Justification { Val = align });

        var p = new Paragraph(pPr);
        foreach (var (text, bold) in runs)
        {
            var rPr = new RunProperties(new RunFonts { Ascii = Font, HighAnsi = Font, ComplexScript = Font, EastAsia = Font });
            if (bold)
            {
                rPr.Append(new Bold());
                rPr.Append(new BoldComplexScript());
            }
            rPr.Append(new FontSize { Val = size.ToString() });
            rPr.Append(new FontSizeComplexScript { Val = size.ToString() });
            rPr.Append(new RightToLeftText());
            p.Append(new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
        }
        return p;
    }
}
