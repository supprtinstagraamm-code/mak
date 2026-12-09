using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CertificateAutomation.Application.Dtos;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;

namespace CertificateAutomation.Application.Abstractions;

/// <summary>دسترسی به گروه‌ها، فایل‌ها و سوابق «پذیرش نیروی جدید».</summary>
public interface IOnboardingRepository
{
    Task<IReadOnlyList<OnboardingGroup>> GetGroupsAsync(CancellationToken ct = default);
    Task<long> AddGroupAsync(string name, CancellationToken ct = default);
    Task RenameGroupAsync(long id, string name, CancellationToken ct = default);
    Task DeleteGroupAsync(long id, CancellationToken ct = default);

    Task<IReadOnlyList<OnboardingFile>> GetFilesAsync(CancellationToken ct = default);
    Task<OnboardingFile?> GetFileAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<OnboardingFile>> GetFilesForGroupAsync(long groupId, CancellationToken ct = default);
    Task<long> AddFileAsync(OnboardingFile file, CancellationToken ct = default);
    Task UpdateFileAsync(OnboardingFile file, CancellationToken ct = default);
    Task DeleteFileAsync(long id, CancellationToken ct = default);

    Task<IReadOnlyList<long>> GetGroupFileIdsAsync(long groupId, CancellationToken ct = default);
    Task AddFileToGroupAsync(long groupId, long fileId, CancellationToken ct = default);
    Task RemoveFileFromGroupAsync(long groupId, long fileId, CancellationToken ct = default);

    Task<long> AddRecordAsync(OnboardingRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<OnboardingRecord>> GetRecordsAsync(int limit = 300, CancellationToken ct = default);
    Task<OnboardingRecord?> GetRecordAsync(long id, CancellationToken ct = default);
    Task DeleteRecordAsync(long id, CancellationToken ct = default);
}

/// <summary>منطق «پذیرش نیروی جدید»: کتابخانهٔ فایل، ساخت فایل‌های پرشده و چاپ جداگانهٔ A4 و A5.</summary>
public interface IOnboardingService
{
    /// <summary>پوشهٔ داخلی نگهداری فایل‌های کتابخانه.</summary>
    string StorageFolder { get; }

    /// <summary>مسیر کامل فایل ذخیره‌شدهٔ یک آیتم کتابخانه.</summary>
    string GetStoredPath(OnboardingFile file);

    /// <summary>افزودن یک فایل به کتابخانه (کپی داخل برنامه، تشخیص نوع، اسکن فیلدها و تشخیص A4/A5).</summary>
    Task<Result<OnboardingAddFileResult>> AddFileAsync(string sourcePath, CancellationToken ct = default);

    /// <summary>حذف فایل از کتابخانه و از دیسک.</summary>
    Task<Result> RemoveFileAsync(long fileId, CancellationToken ct = default);

    /// <summary>اسکن دوبارهٔ فیلدهای یک فایل پرشدنی (پس از ویرایش فایل Word).</summary>
    Task<Result<IReadOnlyList<string>>> RescanFileAsync(long fileId, CancellationToken ct = default);

    /// <summary>
    /// ساخت فایل‌های پرشده (برای نوع پرشدنی) و کپی فایل‌های بدون پر کردن در یک پوشهٔ مخصوص این پذیرش،
    /// و ثبت سابقه. هنوز چیزی چاپ نمی‌شود.
    /// </summary>
    Task<Result<OnboardingBatch>> GenerateAsync(OnboardingRequest request, CancellationToken ct = default);

    /// <summary>چاپ فهرستی از فایل‌های ساخته‌شده به‌ترتیب. اگر بعضی شکست بخورند، بقیه ادامه می‌یابند.</summary>
    Task<Result> PrintAsync(IReadOnlyList<OnboardingOutputFile> files, string? printerName, CancellationToken ct = default);

    /// <summary>پوشهٔ پایهٔ خروجی پذیرش‌ها.</summary>
    string OutputBaseFolder { get; }
}
