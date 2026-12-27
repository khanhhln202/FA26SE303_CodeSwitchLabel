using System.Text;
using System.Text.Json;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Api.BackgroundJobs;

public sealed class ExportWorker(IServiceScopeFactory scopes, ILogger<ExportWorker> log) : BackgroundService
{
    public sealed record Claim(long Id, string Payload, int Attempts);

    protected override Task ExecuteAsync(CancellationToken ct) =>
        Task.WhenAll(Run("dataset", 2, ct), Run("corpus", 3, ct), Run("report", 4, ct));

    private async Task Run(string kind, int slot, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await ProcessAsync(scope.ServiceProvider, kind, slot, ct)) continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "Queue failure for {Kind}", kind); }
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
    }

    // One session lock per workload across replicas. No transaction stays open during file I/O.
    // Session loss releases the slot. A unique claim fences any late writes by the previous owner.
    internal async Task<bool> ProcessAsync(IServiceProvider services, string kind, int slot, CancellationToken ct)
    {
        var db = services.GetRequiredService<CodeSwitchLabelDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(431509, {slot}) AS \"Value\"").SingleAsync(ct))
                return false;
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE background_job SET claim_id = NULL, updated_at = now(), processed = 0,
                        status = CASE WHEN attempts >= 3 THEN 'Failed' ELSE 'Queued' END,
                        error = CASE WHEN attempts >= 3 THEN 'Tác vụ bị gián đoạn nhiều lần.' END
                    WHERE kind = {kind} AND status = 'Processing'
                    """, ct);
                var token = Guid.NewGuid();
                var rows = await db.Database.SqlQuery<Claim>($"""
                    UPDATE background_job SET status = 'Processing', claim_id = {token},
                        attempts = attempts + 1, updated_at = now()
                    WHERE job_id = (SELECT job_id FROM background_job
                        WHERE kind = {kind} AND status = 'Queued' AND available_at <= now()
                        ORDER BY available_at, job_id LIMIT 1 FOR UPDATE SKIP LOCKED)
                    RETURNING job_id AS "Id", request::text AS "Payload", attempts AS "Attempts"
                    """).ToListAsync(ct);
                if (rows.Count == 0) return false;
                await Generate(services, db, kind, rows.Single(), token, ct);
                return true;
            }
            finally
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(431509, {slot})", CancellationToken.None);
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task Generate(IServiceProvider services, CodeSwitchLabelDbContext db, string kind,
        Claim job, Guid token, CancellationToken ct)
    {
        var path = Path.GetTempFileName();
        try
        {
            var file = kind switch
            {
                "dataset" => await services.GetRequiredService<IDatasetService>().ExportSpeakersAsync(
                    JsonSerializer.Deserialize<ExportSpeakerDataRequest>(job.Payload)!, ct),
                "corpus" => await services.GetRequiredService<ISourceVideoService>().ExportAsync(ct),
                "report" => await Report(db, ct),
                _ => throw new InvalidOperationException()
            };
            await using (var source = file.Content)
            await using (var output = File.Create(path))
                await source.CopyToAsync(output, ct);
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE background_job SET processed = 1, updated_at = now()
                WHERE job_id = {job.Id} AND claim_id = {token}
                """, ct) != 1) return;
            var key = $"job-results/{job.Id}/{token:N}.{(kind == "report" ? "csv" : "zip")}";
            var storage = services.GetRequiredService<IObjectStorage>();
            await storage.UploadAsync(key, path, file.ContentType, ct);
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE background_job SET processed = total, status = 'Completed', updated_at = now(),
                    file_key = {key}, file_name = {file.FileName}, claim_id = NULL
                WHERE job_id = {job.Id} AND claim_id = {token}
                """, ct) == 0) await storage.DeleteAsync(key, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogError(e, "Failed job {Id} attempt {Attempt}", job.Id, job.Attempts);
            var retry = job.Attempts < 3 && e is not AppException { StatusCode: < 500 };
            var status = retry ? "Queued" : "Failed";
            string? message = retry ? null : (e as AppException)?.Message ?? "Không thể tạo tệp. Vui lòng thử lại.";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE background_job SET status = {status}, processed = 0, claim_id = NULL,
                    updated_at = now(), available_at = now() + {job.Attempts} * interval '15 seconds', error = {message}
                WHERE job_id = {job.Id} AND claim_id = {token}
                """, ct);
        }
        finally { File.Delete(path); }
    }

    private static async Task<DatasetFileDto> Report(CodeSwitchLabelDbContext db, CancellationToken ct)
    {
        var rows = await db.Database.SqlQueryRaw<string>("""
            SELECT concat(status::text, ',', sentence_variant::text, ',', count(*)) AS "Value"
            FROM recording GROUP BY status, sentence_variant ORDER BY status, sentence_variant
            """).ToListAsync(ct);
        var csv = "status,variant,count\r\n" + string.Join("\r\n", rows) + "\r\n";
        return new DatasetFileDto("recordings.csv", "text/csv", new MemoryStream(Encoding.UTF8.GetBytes(csv)));
    }
}
