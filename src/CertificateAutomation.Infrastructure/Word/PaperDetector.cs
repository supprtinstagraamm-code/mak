using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CertificateAutomation.Domain.Entities;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace CertificateAutomation.Infrastructure.Word;

/// <summary>
/// تشخیص خودکار اندازهٔ کاغذ (A4 یا A5) یک فایل، برای جدا کردن دستهٔ چاپ‌ها.
/// Word: از تنظیمات صفحه (pgSz) خود فایل خوانده می‌شود. PDF: از MediaBox اولین صفحه.
/// اگر قابل تشخیص نباشد null برمی‌گرداند (و صدازننده A4 را پیش‌فرض می‌گیرد).
/// </summary>
public static class PaperDetector
{
    // ضلع کوتاه A4 = ۱۱۹۰۶ و A5 = ۸۳۹۱ تویپ (twip)؛ مرز میانی برای تشخیص.
    private const double DocxShortSideBoundaryTwips = 10150;

    // ضلع کوتاه A4 = ۵۹۵ و A5 = ۴۲۰ پوینت؛ مرز میانی.
    private const double PdfShortSideBoundaryPoints = 508;

    private static readonly Regex MediaBoxRegex = new Regex(
        @"/MediaBox\s*\[\s*(-?[\d\.]+)\s+(-?[\d\.]+)\s+(-?[\d\.]+)\s+(-?[\d\.]+)\s*\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>خروجی: <see cref="OnboardingFile.PaperA4"/> یا <see cref="OnboardingFile.PaperA5"/>، یا null.</summary>
    public static int? Detect(string path)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".docx" || ext == ".dotx") return DetectDocx(path);
            if (ext == ".pdf") return DetectPdf(path);
        }
        catch
        {
            // فایل خراب یا قفل؛ قابل تشخیص نیست.
        }

        return null;
    }

    private static int? DetectDocx(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return null;

        // اولین بخش سند (صفحهٔ اول) ملاک است.
        var section = body.Descendants<SectionProperties>().FirstOrDefault();
        var size = section?.GetFirstChild<PageSize>();
        if (size is null) return null;

        double w = size.Width?.Value ?? 0u;
        double h = size.Height?.Value ?? 0u;
        if (w <= 0 || h <= 0) return null;

        var shortSide = Math.Min(w, h);
        return shortSide < DocxShortSideBoundaryTwips ? OnboardingFile.PaperA5 : OnboardingFile.PaperA4;
    }

    private static int? DetectPdf(string path)
    {
        // فقط ابتدای فایل را می‌خوانیم؛ MediaBox معمولاً در شیء صفحهٔ اول و به‌صورت متن ساده است.
        const int maxBytes = 3 * 1024 * 1024;
        byte[] buffer;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var length = (int)Math.Min(fs.Length, maxBytes);
            buffer = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = fs.Read(buffer, read, length - read);
                if (n <= 0) break;
                read += n;
            }
        }

        var text = Encoding.Latin1.GetString(buffer);
        var m = MediaBoxRegex.Match(text);
        if (!m.Success) return null;

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, inv, out var x1) ||
            !double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, inv, out var y1) ||
            !double.TryParse(m.Groups[3].Value, System.Globalization.NumberStyles.Float, inv, out var x2) ||
            !double.TryParse(m.Groups[4].Value, System.Globalization.NumberStyles.Float, inv, out var y2))
            return null;

        var w = Math.Abs(x2 - x1);
        var h = Math.Abs(y2 - y1);
        if (w <= 0 || h <= 0) return null;

        var shortSide = Math.Min(w, h);
        return shortSide < PdfShortSideBoundaryPoints ? OnboardingFile.PaperA5 : OnboardingFile.PaperA4;
    }
}
