using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Api.BackgroundJobs;

/// <summary>
/// Tải YouTube và phiên âm chạy nền: request chỉ ghi một hàng rồi trả về ngay, nên
/// tải video dài không bị cắt theo timeout HTTP. Job nằm trong database, API khởi động
/// lại vẫn làm tiếp; lỗi được ghi vào chính hàng đó để Admin thấy và thử lại.
/// </summary>
public sealed class SourceVideoWorker(
    IServiceScopeFactory scopes,
    IOptions<SourceCorpusOptions> options,
    ILogger<SourceVideoWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, options.Value.GlobalSlots)
            .Select(slot => RunAsync(slot, stoppingToken)));

    private async Task RunAsync(int slot, CancellationToken ct)
    {
        var idle = TimeSpan.FromSeconds(Math.Max(1, options.Value.PollSeconds));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await TryProcessAsync(slot, ct)) continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Video worker slot {Slot} failed.", slot);
            }
            await Task.Delay(idle, ct);
        }
    }

    internal async Task<bool> TryProcessAsync(int slot, CancellationToken ct)
    {
        // Dedicated session and namespace. No transaction spans download or inference.
        await using var session = scopes.CreateAsyncScope();
        var db = session.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(431510, {slot}) AS \"Value\"")
                .SingleAsync(ct)) return false;
            try
            {
                await using var job = scopes.CreateAsyncScope();
                var service = job.ServiceProvider.GetRequiredService<ISourceVideoService>();
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var heartbeat = Task.CompletedTask;
                try
                {
                    return await service.ProcessNextAsync(stop.Token, (id, token) =>
                        heartbeat = RenewAsync(db, id, token, stop));
                }
                finally
                {
                    await stop.CancelAsync();
                    await heartbeat;
                }
            }
            finally
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_unlock(431510, {slot})", CancellationToken.None);
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task RenewAsync(CodeSwitchLabelDbContext db, long id, Guid token, CancellationTokenSource stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.HeartbeatSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE source_video SET heartbeat_at = now()
                    WHERE source_video_id = {id} AND processing_token = {token} AND status = 'processing'
                    """, stop.Token);
                if (changed == 0) break;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { await stop.CancelAsync(); }
    }
}
