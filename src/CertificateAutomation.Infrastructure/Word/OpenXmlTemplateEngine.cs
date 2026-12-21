using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace CertificateAutomation.Infrastructure.Word;

/// <summary>
/// موتور جایگزینی Placeholder در فایل Word با DocumentFormat.OpenXml.
///
/// چالش اصلی: Word یک عبارت مثل «{{کد_ملی}}» را اغلب بین چند Run جدا تقسیم می‌کند
/// (به‌دلیل غلط‌گیر املایی، تغییر قالب‌بندی، یا صرفاً نحوه تایپ). بنابراین جایگزینی ساده
/// متنِ هر Run شکست می‌خورد.
///
/// راه‌حل «ادغام Run»: در هر پاراگراف، متن تمام Runها به‌هم چسبانده می‌شود، جایگزینی روی
/// رشته کامل انجام می‌گیرد، سپس نتیجه در اولین Run نوشته و متن بقیه Runها خالی می‌شود.
/// قالب‌بندی اولین Run (فونت، اندازه، رنگ) حفظ می‌ماند.
///
/// پوشش کامل: بدنه سند + سربرگ (Header) + پاصفحه (Footer)، که شامل جدول‌ها و کادرهای متن هم می‌شود
/// چون OpenXML همه این‌ها را به‌صورت درختی از Paragraphها نگه می‌دارد.
/// </summary>
public class OpenXmlTemplateEngine : ITemplateEngine
{
    private readonly IAppLogger _logger;

    public OpenXmlTemplateEngine(IAppLogger logger) => _logger = logger;

    public Result<string> Fill(
        string templatePath,
        string outputPath,
        IReadOnlyDictionary<string, string> values)
    {
        if (!File.Exists(templatePath))
            return Result.Failure<string>($"فایل قالب یافت نشد:\n{templatePath}");

        try
        {
            // قالب اصلی دست‌نخورده می‌ماند؛ روی یک کپی کار می‌کنیم.
            var dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(templatePath, outputPath, overwrite: true);

            using var doc = WordprocessingDocument.Open(outputPath, isEditable: true);
            var main = doc.MainDocumentPart
                ?? throw new InvalidOperationException("سند Word بخش اصلی ندارد (فایل ممکن است خراب باشد).");

            // ۱) بدنه سند
            if (main.Document?.Body is not null)
                ReplaceInElement(main.Document.Body, values);

            // ۲) همه سربرگ‌ها (اول/زوج/فرد)
            foreach (var header in main.HeaderParts)
                if (header.Header is not null)
                    ReplaceInElement(header.Header, values);

            // ۳) همه پاصفحه‌ها
            foreach (var footer in main.FooterParts)
                if (footer.Footer is not null)
                    ReplaceInElement(footer.Footer, values);

            main.Document?.Save();
            return Result.Success(outputPath);
        }
        catch (Exception ex)
        {
            _logger.Error($"جایگزینی Placeholder در قالب ناموفق بود: {templatePath}", ex);
            return Result.Failure<string>(
                $"ساخت سند از قالب ممکن نشد. اگر فایل خروجی در برنامه دیگری باز است آن را ببندید.\n\nشرح فنی: {ex.Message}");
        }
    }

    /// <summary>اعمال جایگزینی روی تمام پاراگراف‌های زیرمجموعه یک عنصر (بدنه، سربرگ یا پاصفحه).</summary>
    private static void ReplaceInElement(OpenXmlElement root, IReadOnlyDictionary<string, string> values)
    {
        var normalized = PlaceholderScanner.BuildNormalized(values);
        foreach (var paragraph in root.Descendants<Paragraph>().ToList())
            ReplaceInParagraph(paragraph, values, normalized);
    }

    /// <summary>
    /// جایگزینی در یک پاراگراف، در سطح تک‌تک قطعه‌های متن (w:t).
    ///
    /// همهٔ متن‌های این پاراگراف دیده می‌شوند، حتی اگر داخل پیوند (Hyperlink)، کنترل محتوا
    /// (Content Control)، تغییرات ردیابی‌شده (Track Changes) یا SmartTag باشند؛ قبلاً فقط Runهای مستقیم
    /// دیده می‌شد و فیلدی مثل {{شماره_نامه}} داخل این‌ها پر نمی‌شد.
    ///
    /// فقط همان تکه‌هایی که یک {{فیلد}} رویشان افتاده تغییر می‌کنند؛ بقیهٔ متن پاراگراف و قالب‌بندی
    /// هر بخش (فونت، پررنگ، رنگ) دست نمی‌خورد. مقدار در اولین تکهٔ فیلد نوشته می‌شود و قالب آن را می‌گیرد.
    /// متن کادرهای متنی داخل این پاراگراف جزو پاراگراف‌های خودشان‌اند و جداگانه پردازش می‌شوند.
    /// </summary>
    private static void ReplaceInParagraph(
        Paragraph paragraph,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string> normalized)
    {
        var nodes = paragraph.Descendants<Text>()
            .Where(t => ReferenceEquals(t.Ancestors<Paragraph>().FirstOrDefault(), paragraph))
            .ToList();
        if (nodes.Count == 0) return;

        var texts = nodes.Select(n => n.Text ?? string.Empty).ToArray();
        var fullText = string.Concat(texts);
        if (!fullText.Contains("{{")) return;

        var matches = PlaceholderScanner.Pattern.Matches(fullText).Cast<System.Text.RegularExpressions.Match>().ToList();
        if (matches.Count == 0) return;

        // محل شروع هر تکه در متن کامل (بر اساس متن اولیه)
        var starts = new int[texts.Length];
        for (int i = 0, pos = 0; i < texts.Length; i++)
        {
            starts[i] = pos;
            pos += texts[i].Length;
        }

        // از آخر به اول، تا جایگزینی یک فیلد محل فیلدهای قبلی را جابه‌جا نکند.
        for (var m = matches.Count - 1; m >= 0; m--)
        {
            var match = matches[m];
            // تاریخ و شماره‌های «/»دار (مثل ۱۴۰۵/۰۵/۰۱ یا 1405/00012) در متن فارسی Word برعکس نشوند.
            var replacement = CertificateAutomation.Domain.Common.BidiText.ProtectNumbers(
                PlaceholderScanner.Resolve(match, values, normalized));
            int s = match.Index, e = match.Index + match.Length;
            var first = true;

            for (var i = 0; i < texts.Length; i++)
            {
                var nodeStart = starts[i];
                var nodeEnd = nodeStart + texts[i].Length;
                if (nodeEnd <= s || nodeStart >= e) continue;

                var localStart = Math.Max(s, nodeStart) - nodeStart;
                var localEnd = Math.Min(e, nodeEnd) - nodeStart;
                var current = texts[i];
                texts[i] = current.Substring(0, localStart) + (first ? replacement : string.Empty) + current.Substring(localEnd);
                first = false;
            }

            // طول تکه‌ها عوض شده؛ محل‌ها برای فیلدهای قبلی (که همه قبل از این فیلدند) همچنان درست است،
            // چون فقط بخش‌های بعد از شروع این فیلد تغییر کرده‌اند.
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Text == texts[i]) continue;
            nodes[i].Text = texts[i];
            nodes[i].Space = SpaceProcessingModeValues.Preserve;
        }
    }
}
