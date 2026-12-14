namespace CertificateAutomation.Infrastructure.Sharing;

/// <summary>کپی و آینه‌سازی پوشه‌ها (برای قالب‌ها، فایل‌های پذیرش و خروجی‌ها).</summary>
internal static class FileTree
{
    /// <summary>
    /// کپی همهٔ فایل‌های src به dst (با زیرپوشه‌ها). فایلی که در مقصد با همان اندازه وجود دارد
    /// دوباره کپی نمی‌شود؛ بنابراین تکرار این کار بی‌خطر است. تعداد فایل‌های کپی‌شده را برمی‌گرداند.
    /// </summary>
    public static int CopyNewer(string src, string dst)
    {
        if (!Directory.Exists(src)) return 0;
        Directory.CreateDirectory(dst);

        var count = 0;
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            if (rel.StartsWith("~$", StringComparison.Ordinal) || Path.GetFileName(file).StartsWith("~$", StringComparison.Ordinal))
                continue; // فایل موقت Word

            var target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            var srcInfo = new FileInfo(file);
            var dstInfo = new FileInfo(target);
            if (dstInfo.Exists && dstInfo.Length == srcInfo.Length && dstInfo.LastWriteTimeUtc >= srcInfo.LastWriteTimeUtc)
                continue;

            File.Copy(file, target, overwrite: true);
            count++;
        }

        return count;
    }

    /// <summary>آینه‌سازی: مثل CopyNewer، به‌علاوهٔ حذف فایل‌هایی از dst که دیگر در src نیستند.</summary>
    public static void Mirror(string src, string dst)
    {
        if (!Directory.Exists(src)) return;
        CopyNewer(src, dst);

        foreach (var file in Directory.EnumerateFiles(dst, "*", SearchOption.AllDirectories).ToList())
        {
            var rel = Path.GetRelativePath(dst, file);
            if (!File.Exists(Path.Combine(src, rel)))
            {
                try { File.Delete(file); } catch { /* فایل باز است؛ دفعهٔ بعد */ }
            }
        }
    }

    /// <summary>انتقال محتوای یک پوشه به پوشهٔ بایگانی (برای نگه‌داشتن نسخهٔ ایمنی خروجی‌های حالت اضطراری).</summary>
    public static void MoveContents(string src, string archiveRoot, string batchName)
    {
        if (!Directory.Exists(src)) return;
        if (!Directory.EnumerateFileSystemEntries(src).Any()) return;

        var target = Path.Combine(archiveRoot, batchName);
        Directory.CreateDirectory(archiveRoot);
        if (Directory.Exists(target)) target += "_" + DateTime.Now.ToString("HHmmss");
        Directory.Move(src, target);
        Directory.CreateDirectory(src);
    }
}
