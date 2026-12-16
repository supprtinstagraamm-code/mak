using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Application.Dtos;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CertificateAutomation.Infrastructure.Data;
using CertificateAutomation.Infrastructure.Word;
using Dapper;

namespace CertificateAutomation.Infrastructure.Services;

/// <inheritdoc />
public class OnboardingService : IOnboardingService
{
    private readonly IOnboardingRepository _repo;
    private readonly ITemplateEngine _engine;
    private readonly ITemplateScanner _scanner;
    private readonly IPrintService _printService;
    private readonly ISettingsService _settings;
    private readonly IAuditRepository _audit;
    private readonly IAppLogger _logger;
    private readonly ISqliteConnectionFactory _factory;
    private readonly IAtomicSerialAllocator _allocator;

    public OnboardingService(
        IOnboardingRepository repo,
        ITemplateEngine engine,
        ITemplateScanner scanner,
        IPrintService printService,
        ISettingsService settings,
        IAuditRepository audit,
        IAppLogger logger,
        ISqliteConnectionFactory factory,
        IAtomicSerialAllocator allocator)
    {
        _factory = factory;
        _allocator = allocator;
        _repo = repo;
        _engine = engine;
        _scanner = scanner;
        _printService = printService;
        _settings = settings;
        _audit = audit;
        _logger = logger;
    }

    public string StorageFolder => AppPaths.OnboardingFilesFolder;

    public string OutputBaseFolder
    {
        get
        {
            var configured = _settings.Get(SettingKeys.OutputFolder);
            var root = string.IsNullOrWhiteSpace(configured) ? AppPaths.DefaultOutputFolder : configured;
            return Path.Combine(root, "Onboarding");
        }
    }

    public string GetStoredPath(OnboardingFile file) => Path.Combine(StorageFolder, file.StoredFileName);

    // ------------------------------------------------------------------ کتابخانه

    public async Task<Result<OnboardingAddFileResult>> AddFileAsync(string sourcePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return Result.Failure<OnboardingAddFileResult>($"فایل یافت نشد:\n{sourcePath}");

        var fileName = Path.GetFileName(sourcePath);
        if (fileName.StartsWith("~$", StringComparison.Ordinal))
            return Result.Failure<OnboardingAddFileResult>("این یک فایل موقت Word است؛ فایل اصلی را انتخاب کنید.");

        try
        {
            Directory.CreateDirectory(StorageFolder);

            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            var storedName = Guid.NewGuid().ToString("N") + ext;
            var storedPath = Path.Combine(StorageFolder, storedName);
            File.Copy(sourcePath, storedPath, overwrite: false);

            var file = new OnboardingFile
            {
                Title = Path.GetFileNameWithoutExtension(sourcePath),
                StoredFileName = storedName,
                OriginalFileName = fileName,
                Extension = ext,
                Kind = OnboardingFile.KindStatic,
                Paper = OnboardingFile.PaperA4,
                Copies = 1,
                CreatedAt = DateTime.UtcNow.ToString("o")
            };

            var notes = new List<string>();

            // نوع فایل: فقط Word (.docx) که حداقل یک {{فیلد}} داشته باشد «پرشدنی» است.
            if (ext == ".docx")
            {
                var scan = _scanner.ScanPlaceholders(storedPath);
                if (scan.IsSuccess && scan.Value.Count > 0)
                {
                    file.Kind = OnboardingFile.KindFillable;
                    file.PlaceholdersText = string.Join("|", scan.Value);
                }
                else if (scan.IsSuccess)
                {
                    notes.Add("در این فایل Word هیچ فیلد {{...}} پیدا نشد؛ به‌عنوان «بدون پر کردن» ثبت شد.");
                }
                else
                {
                    notes.Add("خواندن فیلدهای فایل Word ممکن نشد؛ به‌عنوان «بدون پر کردن» ثبت شد.");
                }
            }
            else if (ext == ".doc")
            {
                notes.Add("فایل با پسوند .doc قابل پر شدن خودکار نیست؛ آن را در Word به .docx ذخیره کنید. فعلاً «بدون پر کردن» ثبت شد.");
            }

            // اندازهٔ کاغذ
            var detected = PaperDetector.Detect(storedPath);
            var paperDetected = detected.HasValue;
            file.Paper = detected ?? OnboardingFile.PaperA4;
            if (!paperDetected)
                notes.Add("اندازهٔ کاغذ خودکار تشخیص داده نشد؛ A4 فرض شد. اگر A5 است، در بخش جزئیات تغییر دهید.");

            file.Id = await _repo.AddFileAsync(file, ct);

            return Result.Success(new OnboardingAddFileResult
            {
                File = file,
                PaperDetected = paperDetected,
                Note = notes.Count == 0 ? null : string.Join(" ", notes)
            });
        }
        catch (Exception ex)
        {
            _logger.Error($"افزودن فایل پذیرش ناموفق بود: {sourcePath}", ex);
            return Result.Failure<OnboardingAddFileResult>($"افزودن فایل ممکن نشد.\n\nشرح فنی: {ex.Message}");
        }
    }

    public async Task<Result> RemoveFileAsync(long fileId, CancellationToken ct = default)
    {
        try
        {
            var file = await _repo.GetFileAsync(fileId, ct);
            if (file is null) return Result.Success();

            await _repo.DeleteFileAsync(fileId, ct);

            try
            {
                var path = GetStoredPath(file);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                _logger.Warn($"حذف فایل ذخیره‌شده از دیسک ممکن نشد: {ex.Message}");
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.Error("حذف فایل پذیرش ناموفق بود.", ex);
            return Result.Failure($"حذف فایل ممکن نشد: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<string>>> RescanFileAsync(long fileId, CancellationToken ct = default)
    {
        var file = await _repo.GetFileAsync(fileId, ct);
        if (file is null) return Result.Failure<IReadOnlyList<string>>("فایل یافت نشد.");
        if (!string.Equals(file.Extension, ".docx", StringComparison.OrdinalIgnoreCase))
            return Result.Success<IReadOnlyList<string>>(new List<string>());

        var scan = _scanner.ScanPlaceholders(GetStoredPath(file));
        if (scan.IsFailure) return scan;

        file.PlaceholdersText = scan.Value.Count == 0 ? null : string.Join("|", scan.Value);
        await _repo.UpdateFileAsync(file, ct);
        return scan;
    }

    // ------------------------------------------------------------------ ساخت فایل‌ها

    public async Task<Result<OnboardingBatch>> GenerateAsync(OnboardingRequest request, CancellationToken ct = default)
    {
        if (request.Files.Count == 0)
            return Result.Failure<OnboardingBatch>("هیچ فایلی برای ساخت انتخاب نشده است.");

        try
        {
            var values = BuildValues(request);

            values.TryGetValue(OnboardingFieldCatalog.FirstName, out var first);
            values.TryGetValue(OnboardingFieldCatalog.LastName, out var last);
            var fullName = $"{first} {last}".Trim();
            if (fullName.Length == 0) fullName = "بدون-نام";

            var folder = Path.Combine(OutputBaseFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}_{SafeName(fullName)}");
            Directory.CreateDirectory(folder);

            var outputs = new List<OnboardingOutputFile>();
            var warnings = new List<string>();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in request.Files)
            {
                ct.ThrowIfCancellationRequested();

                var src = GetStoredPath(file);
                if (!File.Exists(src))
                {
                    warnings.Add($"«{file.Title}»: فایل در کتابخانه پیدا نشد و رد شد.");
                    continue;
                }

                var ext = string.IsNullOrEmpty(file.Extension) ? Path.GetExtension(src) : file.Extension;
                var dest = Path.Combine(folder, UniqueName(usedNames, SafeName(file.Title), ext));

                string? letterNumber = null;

                // فیلدها هنگام ساخت دوباره از خود فایل خوانده می‌شوند (نه فقط فهرستی که هنگام افزودن
                // ذخیره شده)، تا هر فایل Word که {{...}} دارد حتماً پر شود.
                var keys = ReadKeys(file, src, ext);
                var hasFields = keys.Count > 0;

                if (hasFields && keys.Any(OnboardingFieldCatalog.IsNumberKey))
                {
                    // این فایل {{شماره_نامه}} دارد: شمارهٔ رسمی از همان شمارندهٔ مشترک نامه‌ها گرفته و
                    // در سوابق نامه‌ها ثبت می‌شود؛ رزرو شماره و ساخت فایل در یک تراکنش‌اند
                    // (اگر ساخت فایل شکست بخورد، شماره مصرف نمی‌شود).
                    var numbered = FillWithOfficialNumber(file, src, dest, values, request, fullName);
                    if (numbered.IsFailure)
                    {
                        warnings.Add($"«{file.Title}»: {numbered.Error}");
                        continue;
                    }
                    letterNumber = numbered.Value;
                }
                else if (hasFields)
                {
                    var fill = _engine.Fill(src, dest, values);
                    if (fill.IsFailure)
                    {
                        warnings.Add($"«{file.Title}»: {fill.Error}");
                        continue;
                    }
                }
                else
                {
                    File.Copy(src, dest, overwrite: true);
                }

                outputs.Add(new OnboardingOutputFile
                {
                    SourceFileId = file.Id,
                    Title = file.Title,
                    Path = dest,
                    Paper = file.Paper,
                    IsFillable = file.IsFillable || hasFields,
                    Copies = Math.Max(1, file.Copies),
                    LetterNumber = letterNumber
                });
            }

            if (outputs.Count == 0)
                return Result.Failure<OnboardingBatch>(
                    "هیچ فایلی ساخته نشد.\n" + string.Join("\n", warnings));

            // ثبت سابقه (فقط مقادیر واردشدهٔ کاربر، نه کلیدهای خودکار)
            values.TryGetValue(OnboardingFieldCatalog.NationalId, out var nid);
            var record = new OnboardingRecord
            {
                GroupId = request.GroupId == 0 ? (long?)null : request.GroupId,
                GroupName = request.GroupName,
                FullName = fullName,
                NationalId = string.IsNullOrWhiteSpace(nid) ? null : nid,
                FieldsJson = JsonSerializer.Serialize(request.Values),
                FilesJson = JsonSerializer.Serialize(outputs.Select(o => new
                {
                    o.Title,
                    Paper = o.PaperLabel,
                    Kind = o.IsFillable ? "پرشدنی" : "بدون پر کردن",
                    Number = o.LetterNumber
                })),
                OutputFolder = folder,
                FileCount = outputs.Count,
                CreatedAt = DateTime.UtcNow.ToString("o"),
                CreatedBy = request.CreatedBy
            };
            var recordId = await _repo.AddRecordAsync(record, ct);

            await SafeAuditAsync("Onboarding", recordId,
                $"پذیرش «{fullName}» در گروه «{request.GroupName}» — {outputs.Count} فایل", ct);

            return Result.Success(new OnboardingBatch
            {
                Folder = folder,
                RecordId = recordId,
                Files = outputs,
                Warnings = warnings
            });
        }
        catch (Exception ex)
        {
            _logger.Error("ساخت فایل‌های پذیرش ناموفق بود.", ex);
            return Result.Failure<OnboardingBatch>(
                $"ساخت فایل‌ها ممکن نشد. اگر فایلی از این پذیرش در Word باز است، آن را ببندید.\n\nشرح فنی: {ex.Message}");
        }
    }

    /// <summary>فیلدهای {{...}} یک فایل Word؛ برای فایل‌های غیر Word فهرست خالی.</summary>
    private List<string> ReadKeys(OnboardingFile file, string src, string ext)
    {
        if (!string.Equals(ext, ".docx", StringComparison.OrdinalIgnoreCase)) return new List<string>();

        var scan = _scanner.ScanPlaceholders(src);
        if (scan.IsSuccess) return scan.Value.ToList();

        _logger.Warn($"خواندن فیلدهای «{file.Title}» ممکن نشد؛ فهرست ذخیره‌شده استفاده می‌شود: {scan.Error}");
        return (file.PlaceholdersText ?? string.Empty)
            .Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>
    /// رزرو شمارهٔ رسمی + ثبت در سوابق نامه‌ها + ساخت فایل، همه در یک تراکنش.
    /// در حالت اضطراری همان شمارهٔ با پیش‌شمارهٔ سیستم گرفته می‌شود.
    /// </summary>
    private Result<string> FillWithOfficialNumber(
        OnboardingFile file, string src, string dest, Dictionary<string, string> baseValues,
        OnboardingRequest request, string fullName)
    {
        using var db = _factory.Create();
        using var tx = db.BeginTransaction();
        try
        {
            var year = PersianDate.CurrentYear;
            var (allocYear, serial, number) = _allocator.AllocateSerialInTransaction(db, tx, year);

            var values = new Dictionary<string, string>(baseValues, StringComparer.Ordinal);
            foreach (var alias in OnboardingFieldCatalog.NumberAliases)
                values[alias] = number;

            values.TryGetValue(OnboardingFieldCatalog.FirstName, out var first);
            values.TryGetValue(OnboardingFieldCatalog.LastName, out var last);
            values.TryGetValue(OnboardingFieldCatalog.NationalId, out var nid);

            var fill = _engine.Fill(src, dest, values);
            if (fill.IsFailure)
            {
                tx.Rollback();
                return Result.Failure<string>(fill.Error!);
            }

            db.Execute(@"
INSERT INTO Letters
(LetterNumber, JalaliYear, Serial, IssuedAtUtc, JalaliDate, IssuedTime,
 SnapFirstName, SnapLastName, SnapNationalId, SnapTemplateTitle, DataSnapshotJson,
 PrintCount, ArchivePdfPath, Description, IsManualEntry, IsDeleted, OfflineStation)
VALUES
(@LetterNumber, @JalaliYear, @Serial, @IssuedAtUtc, @JalaliDate, @IssuedTime,
 @First, @Last, @Nid, @Title, @Json,
 0, @Path, @Description, 0, 0, @OfflineStation);",
                new
                {
                    LetterNumber = number,
                    JalaliYear = allocYear,
                    Serial = serial,
                    IssuedAtUtc = DateTime.UtcNow.ToString("o"),
                    JalaliDate = values.TryGetValue("تاریخ", out var d) ? d : PersianDate.Today(),
                    IssuedTime = PersianDate.CurrentTime(),
                    First = first,
                    Last = last,
                    Nid = string.IsNullOrWhiteSpace(nid) ? null : nid,
                    Title = LetterIssueService.OnboardingTitlePrefix + file.Title,
                    Json = JsonSerializer.Serialize(values),
                    Path = dest,
                    Description = $"پذیرش «{fullName}» — گروه {request.GroupName}",
                    OfflineStation = DataLocation.OfflineStationFor(db)
                }, tx);

            tx.Commit();
            _logger.Info($"شمارهٔ {number} برای فایل پذیرش «{file.Title}» ({fullName}) ثبت شد.");
            return Result.Success(number);
        }
        catch (Exception ex)
        {
            try { tx.Rollback(); } catch { /* ignore */ }
            _logger.Error($"ثبت شمارهٔ رسمی برای فایل پذیرش «{file.Title}» ناموفق بود.", ex);
            try { if (File.Exists(dest)) File.Delete(dest); } catch { /* ignore */ }
            return Result.Failure<string>($"گرفتن شمارهٔ رسمی ممکن نشد و این فایل ساخته نشد: {ex.Message}");
        }
    }

    /// <summary>مقادیر فرم + کلیدهای خودکار (نام کامل، تاریخ امروز، نوع نیرو و ...).</summary>
    private static Dictionary<string, string> BuildValues(OnboardingRequest request)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in request.Values)
        {
            // کلیدهای خودکار (شماره، تاریخ، ...) را همیشه خود برنامه پر می‌کند.
            if (OnboardingFieldCatalog.AutoKeys.Any(k => OnboardingFieldCatalog.Normalize(k) == OnboardingFieldCatalog.Normalize(kv.Key)))
                continue;
            values[kv.Key] = (kv.Value ?? string.Empty).Trim();
        }

        values.TryGetValue(OnboardingFieldCatalog.FirstName, out var first);
        values.TryGetValue(OnboardingFieldCatalog.LastName, out var last);

        values["نام_کامل"] = $"{first} {last}".Trim();
        // تاریخ صدور با همهٔ نام‌های رایج ({{تاریخ}}، {{تاریخ_امروز}}، {{تاریخ نامه}}، ...)
        var today = PersianDate.Today();
        foreach (var alias in OnboardingFieldCatalog.DateAliases)
            values[alias] = today;
        values["ساعت"] = PersianDate.CurrentTime();
        values["نوع_نیرو"] = request.GroupName;
        values["گروه"] = request.GroupName;

        // قالب‌های قدیمی که «تاریخ_استخدام» دارند هم پر شوند.
        if (values.TryGetValue(OnboardingFieldCatalog.StartDate, out var start) && !values.ContainsKey("تاریخ_استخدام"))
            values["تاریخ_استخدام"] = start;

        return values;
    }

    // ------------------------------------------------------------------ چاپ

    public async Task<Result> PrintAsync(
        IReadOnlyList<OnboardingOutputFile> files, string? printerName, CancellationToken ct = default)
    {
        var failures = new List<string>();

        // فایل‌های Word پشت‌سرهم در یک نوبت چاپ می‌شوند (یک بار باز شدن Word و انتظار برای تحویل
        // هر سند به صف چاپ)، تا چاپ‌ها در صف گیر نکنند. ترتیب فایل‌ها حفظ می‌شود.
        var wordBatch = new List<OnboardingOutputFile>();

        async Task FlushWordAsync()
        {
            if (wordBatch.Count == 0) return;
            var items = wordBatch.Select(w => new PrintItem(w.Path, Math.Max(1, w.Copies))).ToList();
            var results = await _printService.PrintManyAsync(items, printerName, ct);
            for (var i = 0; i < wordBatch.Count; i++)
                if (results[i].IsFailure)
                    failures.Add($"«{wordBatch[i].Title}»: {results[i].Error}");
            wordBatch.Clear();
        }

        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();

            if (!File.Exists(f.Path))
            {
                failures.Add($"«{f.Title}»: فایل پیدا نشد.");
                continue;
            }

            var ext = Path.GetExtension(f.Path).ToLowerInvariant();
            if (ext == ".docx" || ext == ".doc")
            {
                wordBatch.Add(f);
                continue;
            }

            await FlushWordAsync();
            var result = await PrintViaShellAsync(f.Path, printerName, Math.Max(1, f.Copies), ct);
            if (result.IsFailure)
                failures.Add($"«{f.Title}»: {result.Error}");
        }

        await FlushWordAsync();

        return failures.Count == 0
            ? Result.Success()
            : Result.Failure("بعضی فایل‌ها چاپ نشدند:\n" + string.Join("\n", failures));
    }

    /// <summary>
    /// چاپ فایل‌های غیر Word (مثل PDF) با برنامهٔ پیش‌فرض ویندوز. اول «printto» (با نام چاپگر)،
    /// و اگر برنامهٔ پیش‌فرض آن را پشتیبانی نکرد «print».
    /// </summary>
    private async Task<Result> PrintViaShellAsync(string path, string? printerName, int copies, CancellationToken ct)
    {
        try
        {
            for (var i = 0; i < copies; i++)
            {
                var started = false;

                if (!string.IsNullOrWhiteSpace(printerName))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = path,
                            Verb = "printto",
                            Arguments = "\"" + printerName + "\"",
                            UseShellExecute = true,
                            CreateNoWindow = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        });
                        started = true;
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn($"چاپ با printto ممکن نشد ({ex.Message}); روش print امتحان می‌شود.");
                    }
                }

                if (!started)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = path,
                        Verb = "print",
                        UseShellExecute = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }

                // به برنامهٔ نمایشگر PDF فرصت می‌دهیم کار را تحویل چاپگر دهد، تا فایل‌ها روی هم نیفتند.
                await Task.Delay(4000, ct);
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.Error($"چاپ فایل با روش پیش‌فرض ویندوز ناموفق بود: {path}", ex);
            return Result.Failure(
                $"چاپ خودکار ممکن نشد (برنامه‌ای برای چاپ این نوع فایل تنظیم نیست). فایل را دستی باز و چاپ کنید:\n{path}");
        }
    }

    // ------------------------------------------------------------------ کمکی

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? string.Empty).Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (cleaned.Length > 60) cleaned = cleaned.Substring(0, 60).Trim();
        return cleaned.Length == 0 ? "file" : cleaned;
    }

    private static string UniqueName(HashSet<string> used, string baseName, string ext)
    {
        var candidate = baseName + ext;
        var n = 2;
        while (!used.Add(candidate))
            candidate = $"{baseName}_{n++}{ext}";
        return candidate;
    }

    private async Task SafeAuditAsync(string action, long id, string details, CancellationToken ct)
    {
        try
        {
            await _audit.WriteAsync(new AuditEntry
            {
                ActionType = action,
                EntityType = "Onboarding",
                EntityId = id,
                UserName = "کاربر",
                OccurredAt = DateTime.UtcNow,
                Details = details
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.Warn($"ثبت ممیزی پذیرش ناموفق بود: {ex.Message}");
        }
    }
}
