using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Implementations;

public sealed class ScriptImportJobService(
    CodeSwitchLabelDbContext db,
    IObjectStorage storage,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<ScriptImportJobService> logger) : IScriptImportJobService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ScriptImportJobDto> EnqueueAsync(
        Stream file, string fileName, long submittedBy, string? batchName, string? domain,
        long? waveId, int? bufferQty, CancellationToken ct = default, bool createsWave = false)
    {
        var safeName = Path.GetFileName(fileName);
        if (safeName.Length > 255) safeName = safeName[^255..];
        var key = $"script-import-jobs/{Guid.NewGuid():N}/{safeName}";
        var tempPath = Path.GetTempFileName();
        var saving = false;
        try
        {
            await using (var output = File.Create(tempPath))
                await file.CopyToAsync(output, ct);

            await storage.UploadAsync(key, tempPath, "application/octet-stream", ct);

            var now = clock.GetUtcNow();
            var job = new ScriptImportJob
            {
                SubmittedBy = submittedBy,
                FileName = safeName,
                FileKey = key,
                BatchName = batchName,
                Domain = domain,
                WaveId = waveId,
                InitialWaveVersion = createsWave
                    ? await db.Database.SqlQuery<string>($"""
                        SELECT xmin::text AS "Value" FROM wave WHERE wave_id = {waveId}
                        """).SingleAsync(ct)
                    : null,
                BufferQty = bufferQty,
                AvailableAt = now,
                Status = "Queued",
                CreatedAt = now,
                UpdatedAt = now
            };
            db.ScriptImportJobs.Add(job);
            saving = true;
            await db.SaveChangesAsync(ct);
            return Map(job, null);
        }
        catch (Exception ex)
        {
            await UploadCleanup.AfterFailureAsync(scopes, storage, key, saving ? ex : null,
                fresh => fresh.ScriptImportJobs.AnyAsync(x => x.FileKey == key));
            throw;
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    public async Task<IReadOnlyList<ScriptImportJobDto>> ListAsync(long submittedBy, CancellationToken ct = default)
    {
        var jobs = await db.ScriptImportJobs.AsNoTracking()
            .Where(x => x.SubmittedBy == submittedBy)
            .OrderByDescending(x => x.CreatedAt)
            .Take(20)
            .ToListAsync(ct);
        return jobs.Select(x => Map(x, ReadResult(x))).ToArray();
    }

    public async Task<ScriptImportJobDetailDto> GetAsync(long jobId, long submittedBy, CancellationToken ct = default)
    {
        var job = await db.ScriptImportJobs.AsNoTracking()
            .FirstOrDefaultAsync(x => x.JobId == jobId && x.SubmittedBy == submittedBy, ct)
            ?? throw new NotFoundException("import_job_not_found", "Không tìm thấy tác vụ import.");
        var result = ReadResult(job);
        return new ScriptImportJobDetailDto(Map(job, result), result);
    }

    public async Task RecoverInterruptedAsync(CancellationToken ct = default)
    {
        await db.ScriptImportJobs.Where(x => x.Status == "Processing")
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.Status, x => x.Attempts >= 3 ? "Failed" : "Queued")
                .SetProperty(x => x.ClaimId, (Guid?)null)
                .SetProperty(x => x.Error, x => x.Attempts >= 3 ? "Tác vụ bị gián đoạn nhiều lần." : null)
                .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
    }

    public async Task RetryPayloadCleanupAsync(CancellationToken ct = default)
    {
        var retryBefore = clock.GetUtcNow().AddMinutes(-1);
        var job = await db.ScriptImportJobs
            .Where(x => (x.Status == "Completed" || x.Status == "Failed") &&
                x.FileKey != "" && x.UpdatedAt < retryBefore)
            .OrderBy(x => x.UpdatedAt).ThenBy(x => x.JobId)
            .FirstOrDefaultAsync(ct);
        if (job is not null) await CleanupPayloadAsync(job, ct);
    }

    public async Task<bool> ProcessNextAsync(CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await db.ScriptImportJobs
            .FromSqlRaw("SELECT * FROM script_import_job WHERE status = 'Queued' AND available_at <= now() ORDER BY created_at, job_id LIMIT 1 FOR UPDATE SKIP LOCKED")
            .FirstOrDefaultAsync(ct);
        if (job is null)
        {
            await transaction.CommitAsync(ct);
            return false;
        }

        var claim = Guid.NewGuid();
        job.ClaimId = claim;
        job.Attempts++;
        job.Status = "Processing";
        job.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        try
        {
            await using var source = await storage.OpenReadAsync(job.FileKey, ct);
            await using var scope = scopes.CreateAsyncScope();
            var scripts = scope.ServiceProvider.GetRequiredService<IScriptService>();
            var ext = Path.GetExtension(job.FileName).ToLowerInvariant();
            if (ext == ".txt")
                await scripts.ImportRawAsync(source, job.FileName, job.SubmittedBy, job.Domain!, job.WaveId, ct,
                    job.BatchName, (done, total, token) => SetProgressAsync(job.JobId, claim, done, total, token), job.JobId, job.BufferQty, claim);
            else
                await scripts.ImportAsync(source, job.FileName, job.SubmittedBy, job.WaveId, ct,
                    job.BatchName, job.Domain, (done, total, token) => SetProgressAsync(job.JobId, claim, done, total, token), job.JobId, job.BufferQty, claim);

            await db.Entry(job).ReloadAsync(ct);
            if (job.Status is not ("Completed" or "Failed"))
                throw new InvalidOperationException($"Import job {job.JobId} did not complete with its import transaction.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await db.Entry(job).ReloadAsync(ct);
            if (job.Status != "Completed" && job.ClaimId != claim) return true;
            if (job.Status == "Completed")
            {
                logger.LogError(ex, "Import job {JobId} committed, but a follow-up step failed.", job.JobId);
            }
            else
            {
                logger.LogError(ex, "Import job {JobId} failed.", job.JobId);
                job.ClaimId = null;
                if (job.Attempts < 3 && ex is IOException or TimeoutException or Npgsql.NpgsqlException { IsTransient: true })
                {
                    job.Status = "Queued";
                    job.AvailableAt = clock.GetUtcNow().AddSeconds(15 * job.Attempts);
                    job.UpdatedAt = clock.GetUtcNow();
                    await db.SaveChangesAsync(ct);
                    return true;
                }
                job.Status = "Failed";
                job.Error = ex is AppException app ? app.Message : "Import thất bại do lỗi xử lý. Vui lòng thử lại.";
                job.UpdatedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }
        }

        await CleanupPayloadAsync(job, ct);
        return true;
    }

    public Task UpdateProgressAsync(long jobId, int processed, int total, CancellationToken ct = default) =>
        SetProgressAsync(jobId, null, processed, total, ct);

    private async Task SetProgressAsync(long jobId, Guid? claim, int processed, int total, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var progressDb = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        await progressDb.ScriptImportJobs
            .Where(x => x.JobId == jobId && x.Status == "Processing" && x.ClaimId == claim)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.Total, total)
                .SetProperty(x => x.Processed, processed)
                .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
    }

    private async Task CleanupPayloadAsync(ScriptImportJob job, CancellationToken ct)
    {
        // Only the combined create-and-import endpoint owns the lifetime of its new wave.
        if (job.Status == "Failed" && job.InitialWaveVersion is string version && job.WaveId is long waveId)
        {
            // PostgreSQL changes xmin on every update, including a rename or reassignment.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM wave w
                WHERE w.wave_id = {waveId} AND w.xmin::text = {version} AND w.created_by = {job.SubmittedBy}
                  AND w.imported_qty = 0 AND w.merged_into_wave_id IS NULL
                  AND NOT EXISTS (SELECT FROM script WHERE wave_id = w.wave_id)
                  AND NOT EXISTS (SELECT FROM task WHERE wave_id = w.wave_id)
                  AND NOT EXISTS (SELECT FROM wave_registration WHERE wave_id = w.wave_id)
                  AND NOT EXISTS (SELECT FROM free_batch_source WHERE source_wave_id = w.wave_id)
                  AND NOT EXISTS (SELECT FROM script_import_job WHERE wave_id = w.wave_id AND job_id <> {job.JobId})
                """, ct);
        }
        if (string.IsNullOrWhiteSpace(job.FileKey)) return;
        try
        {
            await storage.DeleteAsync(job.FileKey, ct);
            job.FileKey = string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not delete import payload for job {JobId}.", job.JobId);
        }

        job.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    private static ImportResultDto? ReadResult(ScriptImportJob job)
    {
        if (string.IsNullOrWhiteSpace(job.ResultJson)) return null;
        var result = JsonSerializer.Deserialize<ImportResultDto>(job.ResultJson, JsonOptions);
        // Older failed jobs stored the ID of a discarded batch.
        return result is { Imported: 0, BatchId: not null } ? result with { BatchId = null } : result;
    }

    private static ScriptImportJobDto Map(ScriptImportJob job, ImportResultDto? result) => new(
        job.JobId, job.FileName, job.Status, job.Total, job.Processed,
        result?.Imported ?? 0, result?.Skipped.Count ?? 0, job.Error,
        result?.BatchId, result?.BatchName, job.CreatedAt, job.UpdatedAt);
}
