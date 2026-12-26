using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Api.BackgroundJobs;

public sealed class ScriptImportWorker(
    IServiceScopeFactory scopes,
    ILogger<ScriptImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                // Keep the import queue single-worker across API instances. Use a separate
                // connection so the lock survives the job claim and import transactions.
                await using var lockScope = scopes.CreateAsyncScope();
                var db = lockScope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
                await using var queueLock = await db.Database.BeginTransactionAsync(stoppingToken);
                var ownsQueue = await db.Database.SqlQueryRaw<bool>(
                    "SELECT pg_try_advisory_xact_lock(431509, 1) AS \"Value\"")
                    .SingleAsync(stoppingToken);
                if (ownsQueue)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var jobs = scope.ServiceProvider.GetRequiredService<IScriptImportJobService>();
                    await jobs.RecoverInterruptedAsync(stoppingToken);
                    try
                    {
                        // Failed cleanup can leave tracked changes. Keep them out of the next job.
                        await using var cleanupScope = scopes.CreateAsyncScope();
                        var cleanup = cleanupScope.ServiceProvider.GetRequiredService<IScriptImportJobService>();
                        await cleanup.RetryPayloadCleanupAsync(stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Import cleanup failed. Continuing with queued imports.");
                    }
                    worked = await jobs.ProcessNextAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Script import worker failed; it will retry the next job.");
            }

            if (!worked)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}
