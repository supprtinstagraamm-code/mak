using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Entities;
using CertificateAutomation.Infrastructure.Data;
using Dapper;

namespace CertificateAutomation.Infrastructure.Repositories;

/// <inheritdoc />
public class OnboardingRepository : IOnboardingRepository
{
    private const string FileColumns =
        "f.Id, f.Title, f.StoredFileName, f.OriginalFileName, f.Extension, f.Kind, f.Paper, " +
        "f.Copies, f.IsActive, f.PlaceholdersText, f.CreatedAt";

    private const string RecordColumns =
        "Id, GroupId, GroupName, FullName, NationalId, FieldsJson, FilesJson, OutputFolder, " +
        "FileCount, CreatedAt, CreatedBy";

    private readonly ISqliteConnectionFactory _factory;

    public OnboardingRepository(ISqliteConnectionFactory factory) => _factory = factory;

    // ---------------- گروه‌ها ----------------

    public Task<IReadOnlyList<OnboardingGroup>> GetGroupsAsync(CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var rows = db.Query<OnboardingGroup>(
            "SELECT Id, Name, SortOrder, IsActive FROM OnboardingGroups WHERE IsActive = 1 ORDER BY SortOrder, Id;")
            .ToList();
        return Task.FromResult<IReadOnlyList<OnboardingGroup>>(rows);
    }

    public Task<long> AddGroupAsync(string name, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var id = db.ExecuteScalar<long>(@"
INSERT INTO OnboardingGroups (Name, SortOrder, IsActive)
VALUES (@name, (SELECT COALESCE(MAX(SortOrder), 0) + 1 FROM OnboardingGroups), 1);
SELECT last_insert_rowid();", new { name });
        return Task.FromResult(id);
    }

    public Task RenameGroupAsync(long id, string name, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        db.Execute("UPDATE OnboardingGroups SET Name = @name WHERE Id = @id;", new { id, name });
        return Task.CompletedTask;
    }

    public Task DeleteGroupAsync(long id, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        // پیوندهای فایل‌ها با ON DELETE CASCADE پاک می‌شوند؛ خودِ فایل‌ها در کتابخانه می‌مانند.
        db.Execute("DELETE FROM OnboardingGroupFiles WHERE GroupId = @id;", new { id });
        db.Execute("DELETE FROM OnboardingGroups WHERE Id = @id;", new { id });
        return Task.CompletedTask;
    }

    // ---------------- فایل‌ها ----------------

    public Task<IReadOnlyList<OnboardingFile>> GetFilesAsync(CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var rows = db.Query<OnboardingFile>(
            $"SELECT {FileColumns} FROM OnboardingFiles f WHERE f.IsActive = 1 ORDER BY f.Kind, f.Title;")
            .ToList();
        return Task.FromResult<IReadOnlyList<OnboardingFile>>(rows);
    }

    public Task<OnboardingFile?> GetFileAsync(long id, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var row = db.QueryFirstOrDefault<OnboardingFile>(
            $"SELECT {FileColumns} FROM OnboardingFiles f WHERE f.Id = @id;", new { id });
        return Task.FromResult<OnboardingFile?>(row);
    }

    public Task<IReadOnlyList<OnboardingFile>> GetFilesForGroupAsync(long groupId, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var rows = db.Query<OnboardingFile>($@"
SELECT {FileColumns}
FROM OnboardingFiles f
JOIN OnboardingGroupFiles gf ON gf.FileId = f.Id
WHERE gf.GroupId = @groupId AND f.IsActive = 1
ORDER BY f.Kind, f.Title;", new { groupId }).ToList();
        return Task.FromResult<IReadOnlyList<OnboardingFile>>(rows);
    }

    public Task<long> AddFileAsync(OnboardingFile file, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var id = db.ExecuteScalar<long>(@"
INSERT INTO OnboardingFiles
    (Title, StoredFileName, OriginalFileName, Extension, Kind, Paper, Copies, IsActive, PlaceholdersText, CreatedAt)
VALUES
    (@Title, @StoredFileName, @OriginalFileName, @Extension, @Kind, @Paper, @Copies, 1, @PlaceholdersText, @CreatedAt);
SELECT last_insert_rowid();",
            new
            {
                file.Title,
                file.StoredFileName,
                file.OriginalFileName,
                file.Extension,
                file.Kind,
                file.Paper,
                file.Copies,
                file.PlaceholdersText,
                CreatedAt = string.IsNullOrEmpty(file.CreatedAt) ? DateTime.UtcNow.ToString("o") : file.CreatedAt
            });
        return Task.FromResult(id);
    }

    public Task UpdateFileAsync(OnboardingFile file, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        db.Execute(@"
UPDATE OnboardingFiles
SET Title = @Title, Kind = @Kind, Paper = @Paper, Copies = @Copies, PlaceholdersText = @PlaceholdersText
WHERE Id = @Id;",
            new { file.Title, file.Kind, file.Paper, file.Copies, file.PlaceholdersText, file.Id });
        return Task.CompletedTask;
    }

    public Task DeleteFileAsync(long id, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        db.Execute("DELETE FROM OnboardingGroupFiles WHERE FileId = @id;", new { id });
        db.Execute("DELETE FROM OnboardingFiles WHERE Id = @id;", new { id });
        return Task.CompletedTask;
    }

    // ---------------- عضویت فایل در گروه ----------------

    public Task<IReadOnlyList<long>> GetGroupFileIdsAsync(long groupId, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var rows = db.Query<long>("SELECT FileId FROM OnboardingGroupFiles WHERE GroupId = @groupId;", new { groupId })
            .ToList();
        return Task.FromResult<IReadOnlyList<long>>(rows);
    }

    public Task AddFileToGroupAsync(long groupId, long fileId, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        db.Execute("INSERT OR IGNORE INTO OnboardingGroupFiles (GroupId, FileId) VALUES (@groupId, @fileId);",
            new { groupId, fileId });
        return Task.CompletedTask;
    }

    public Task RemoveFileFromGroupAsync(long groupId, long fileId, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        db.Execute("DELETE FROM OnboardingGroupFiles WHERE GroupId = @groupId AND FileId = @fileId;",
            new { groupId, fileId });
        return Task.CompletedTask;
    }

    // ---------------- سوابق ----------------

    public Task<long> AddRecordAsync(OnboardingRecord record, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var id = db.ExecuteScalar<long>(@"
INSERT INTO OnboardingRecords
    (GroupId, GroupName, FullName, NationalId, FieldsJson, FilesJson, OutputFolder, FileCount, CreatedAt, CreatedBy)
VALUES
    (@GroupId, @GroupName, @FullName, @NationalId, @FieldsJson, @FilesJson, @OutputFolder, @FileCount, @CreatedAt, @CreatedBy);
SELECT last_insert_rowid();",
            new
            {
                record.GroupId,
                record.GroupName,
                record.FullName,
                record.NationalId,
                record.FieldsJson,
                record.FilesJson,
                record.OutputFolder,
                record.FileCount,
                CreatedAt = string.IsNullOrEmpty(record.CreatedAt) ? DateTime.UtcNow.ToString("o") : record.CreatedAt,
                record.CreatedBy
            });
        return Task.FromResult(id);
    }

    public Task<IReadOnlyList<OnboardingRecord>> GetRecordsAsync(int limit = 300, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var rows = db.Query<OnboardingRecord>(
            $"SELECT {RecordColumns} FROM OnboardingRecords ORDER BY Id DESC LIMIT @limit;", new { limit })
            .ToList();
        return Task.FromResult<IReadOnlyList<OnboardingRecord>>(rows);
    }

    public Task<OnboardingRecord?> GetRecordAsync(long id, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        var row = db.QueryFirstOrDefault<OnboardingRecord>(
            $"SELECT {RecordColumns} FROM OnboardingRecords WHERE Id = @id;", new { id });
        return Task.FromResult<OnboardingRecord?>(row);
    }

    public Task DeleteRecordAsync(long id, CancellationToken ct = default)
    {
        using var db = _factory.Create();
        db.Execute("DELETE FROM OnboardingRecords WHERE Id = @id;", new { id });
        return Task.CompletedTask;
    }
}
