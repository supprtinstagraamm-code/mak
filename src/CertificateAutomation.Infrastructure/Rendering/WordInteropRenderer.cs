using System.Runtime.Versioning;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Enums;

namespace CertificateAutomation.Infrastructure.Rendering;

/// <summary>
/// تبدیل و چاپ با Microsoft Word از طریق COM (late-binding با Reflection تا نیازی به
/// ارجاع Interop در زمان کامپایل نباشد؛ این باعث می‌شود برنامه روی سیستم بدون Word هم
/// کامپایل و اجرا شود و فقط این Renderer در دسترس نباشد).
///
/// بالاترین کیفیت خروجی را دارد، اما نیازمند نصب Word است. اگر Word نصب نباشد،
/// IsAvailable برابر false است و CompositeRenderer سراغ گزینهٔ بعدی می‌رود.
/// </summary>
[SupportedOSPlatform("windows")]
public class WordInteropRenderer : IDocumentRenderer
{
    private readonly IAppLogger _logger;

    public WordInteropRenderer(IAppLogger logger) => _logger = logger;

    public RendererKind Kind => RendererKind.WordInterop;
    public bool IsAvailable => RendererDetection.IsWordAvailable();

    // ثابت‌های Word برای فرمت خروجی و رفتار
    private const int WdFormatPDF = 17;
    private const int WdDoNotSaveChanges = 0;

    public async Task<Result<string>> ConvertToPdfAsync(string docxPath, string pdfPath, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            return await RunSta(() => ConvertCore(docxPath, pdfPath));
        }
        finally
        {
            Gate.Release();
        }
    }

    private Result<string> ConvertCore(string docxPath, string pdfPath)
    {
        {
            if (!File.Exists(docxPath))
                return Result.Failure<string>($"فایل ورودی یافت نشد:\n{docxPath}");

            object? word = null;
            object? doc = null;

            try
            {
                var wordType = Type.GetTypeFromProgID("Word.Application");
                if (wordType is null)
                    return Result.Failure<string>("Microsoft Word روی این سیستم یافت نشد.");

                word = Activator.CreateInstance(wordType);
                SetProperty(word!, "Visible", false);
                SetProperty(word!, "DisplayAlerts", 0);

                var documents = GetProperty(word!, "Documents");
                doc = Invoke(documents!, "Open", docxPath);

                // ExportAsFixedFormat یا SaveAs2 با فرمت PDF
                Invoke(doc!, "SaveAs2", pdfPath, WdFormatPDF);

                Invoke(doc!, "Close", WdDoNotSaveChanges);
                doc = null;
                Invoke(word!, "Quit");
                word = null;

                return File.Exists(pdfPath)
                    ? Result.Success(pdfPath)
                    : Result.Failure<string>("Word فایل PDF را تولید نکرد.");
            }
            catch (Exception ex)
            {
                _logger.Error("تبدیل به PDF با Word ناموفق بود.", ex);
                return Result.Failure<string>($"تبدیل به PDF با Word ممکن نشد: {ex.Message}");
            }
            finally
            {
                // آزادسازی حتمی پروسهٔ Word تا در حافظه نماند.
                SafeQuit(doc, word);
            }
        }
    }

    /// <summary>
    /// فقط یک کار چاپ/تبدیل Word در هر لحظه. قبلاً هر فایل یک Word جدا باز می‌کرد و Word را بلافاصله
    /// بعد از فرمان چاپ می‌بست؛ چون Word چاپ را در پس‌زمینه انجام می‌دهد، با چند فایل پشت‌سرهم پیام
    /// «Word در حال چاپ است، لطفاً صبر کنید» (پنهان) ظاهر می‌شد و چاپ‌ها در صف گیر می‌کردند.
    /// </summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>حداکثر زمان انتظار برای تحویل یک سند به صف چاپ ویندوز.</summary>
    private static readonly TimeSpan SpoolTimeout = TimeSpan.FromMinutes(2);

    public async Task<Result> PrintAsync(string documentPath, string? printerName, int copies, CancellationToken ct = default)
        => (await PrintManyAsync(new[] { new PrintItem(documentPath, copies) }, printerName, ct))[0];

    /// <summary>
    /// چاپ چند فایل با یک بار باز کردن Word:
    /// - چاپ «غیر پس‌زمینه» (Background=false): Word تا تحویل کامل سند به صف چاپ ویندوز صبر می‌کند
    ///   و بعد سراغ فایل بعدی می‌رود؛
    /// - پیش از بستن Word صبر می‌کند تا هیچ چاپی در جریان نباشد؛
    /// - چاپگر پیش‌فرض ویندوز پس از کار به حالت قبل برمی‌گردد (Word با تعیین چاپگر آن را عوض می‌کند).
    /// </summary>
    public async Task<IReadOnlyList<Result>> PrintManyAsync(IReadOnlyList<PrintItem> items, string? printerName, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            return await RunSta(() => PrintManyCore(items, printerName, ct));
        }
        finally
        {
            Gate.Release();
        }
    }

    private IReadOnlyList<Result> PrintManyCore(IReadOnlyList<PrintItem> items, string? printerName, CancellationToken ct)
    {
        var results = new Result?[items.Count];
        object? word = null;
        string? originalPrinter = null;

        try
        {
            var wordType = Type.GetTypeFromProgID("Word.Application");
            if (wordType is null)
                return Fill(results, Result.Failure("Microsoft Word روی این سیستم یافت نشد."));

            word = Activator.CreateInstance(wordType);
            SetProperty(word!, "Visible", false);
            SetProperty(word!, "DisplayAlerts", 0);

            if (!string.IsNullOrWhiteSpace(printerName))
            {
                try
                {
                    originalPrinter = GetProperty(word!, "ActivePrinter") as string;
                    if (!string.Equals(originalPrinter, printerName, StringComparison.OrdinalIgnoreCase))
                        SetProperty(word!, "ActivePrinter", printerName);
                    else
                        originalPrinter = null;
                }
                catch
                {
                    originalPrinter = null;
                    _logger.Warn($"تنظیم چاپگر «{printerName}» ممکن نشد؛ چاپگر پیش‌فرض استفاده می‌شود.");
                }
            }

            var documents = GetProperty(word!, "Documents")!;

            for (var i = 0; i < items.Count; i++)
            {
                if (ct.IsCancellationRequested)
                {
                    results[i] = Result.Failure("چاپ لغو شد.");
                    continue;
                }

                var item = items[i];
                if (!File.Exists(item.Path))
                {
                    results[i] = Result.Failure($"فایل یافت نشد:\n{item.Path}");
                    continue;
                }

                object? doc = null;
                try
                {
                    // Open(FileName, ConfirmConversions, ReadOnly, AddToRecentFiles)
                    doc = Invoke(documents, "Open", item.Path, false, true, false);
                    PrintOutForeground(doc!, Math.Max(1, item.Copies));
                    WaitForSpool(word!);
                    results[i] = Result.Success();
                }
                catch (Exception ex)
                {
                    _logger.Error($"چاپ با Word ناموفق بود: {item.Path}", ex);
                    results[i] = Result.Failure($"چاپ با Word ممکن نشد: {ex.Message}");
                }
                finally
                {
                    if (doc is not null)
                    {
                        try { Invoke(doc, "Close", WdDoNotSaveChanges); } catch { /* ignore */ }
                        try { System.Runtime.InteropServices.Marshal.ReleaseComObject(doc); } catch { /* ignore */ }
                    }
                }
            }

            return Fill(results, Result.Failure("چاپ انجام نشد."));
        }
        catch (Exception ex)
        {
            _logger.Error("چاپ با Word ناموفق بود.", ex);
            return Fill(results, Result.Failure($"چاپ با Word ممکن نشد: {ex.Message}"));
        }
        finally
        {
            if (word is not null)
            {
                try { WaitForSpool(word); } catch { /* ignore */ }
                if (originalPrinter is not null)
                {
                    try { SetProperty(word, "ActivePrinter", originalPrinter); } catch { /* ignore */ }
                }
            }
            SafeQuit(null, word);
        }
    }

    /// <summary>
    /// PrintOut با Background=false و تعداد نسخه (پارامترهای ۱ و ۸ متد PrintOut در Word).
    /// اگر نسخهٔ Word این شکل را نپذیرفت، هر نسخه جداگانه (باز هم غیر پس‌زمینه) چاپ می‌شود.
    /// </summary>
    private static void PrintOutForeground(object doc, int copies)
    {
        var missing = System.Reflection.Missing.Value;
        try
        {
            // Background, Append, Range, OutputFileName, From, To, Item, Copies
            Invoke(doc, "PrintOut", false, missing, missing, missing, missing, missing, missing, copies);
        }
        catch (System.Reflection.TargetInvocationException)
        {
            for (var i = 0; i < copies; i++)
                Invoke(doc, "PrintOut", false);
        }
    }

    /// <summary>صبر تا Word هیچ چاپ پس‌زمینه‌ای در جریان نداشته باشد (حداکثر دو دقیقه).</summary>
    private static void WaitForSpool(object word)
    {
        var until = DateTime.UtcNow + SpoolTimeout;
        while (DateTime.UtcNow < until)
        {
            int pending;
            try { pending = Convert.ToInt32(GetProperty(word, "BackgroundPrintingStatus")); }
            catch { return; }
            if (pending <= 0) return;
            Thread.Sleep(300);
        }
    }

    private static IReadOnlyList<Result> Fill(Result?[] results, Result fallback)
        => results.Select(r => r ?? fallback).ToList();

    /// <summary>کار COM روی یک رشتهٔ STA اختصاصی (مدل رشته‌ای که Word انتظار دارد).</summary>
    private static Task<T> RunSta<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        })
        {
            IsBackground = true,
            Name = "WordPrint"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    // ---- کمک‌کننده‌های Reflection برای فراخوانی COM ----

    private static object? GetProperty(object obj, string name)
        => obj.GetType().InvokeMember(name,
            System.Reflection.BindingFlags.GetProperty, null, obj, null);

    private static void SetProperty(object obj, string name, object value)
        => obj.GetType().InvokeMember(name,
            System.Reflection.BindingFlags.SetProperty, null, obj, new[] { value });

    private static object? Invoke(object obj, string name, params object[] args)
        => obj.GetType().InvokeMember(name,
            System.Reflection.BindingFlags.InvokeMethod, null, obj, args);

    /// <summary>آزادسازی تضمین‌شدهٔ اشیای COM حتی در صورت خطا.</summary>
    private void SafeQuit(object? doc, object? word)
    {
        try
        {
            if (doc is not null)
            {
                Invoke(doc, "Close", WdDoNotSaveChanges);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(doc);
            }
        }
        catch { /* ignore */ }

        try
        {
            if (word is not null)
            {
                Invoke(word, "Quit");
                System.Runtime.InteropServices.Marshal.ReleaseComObject(word);
            }
        }
        catch { /* ignore */ }
    }
}
