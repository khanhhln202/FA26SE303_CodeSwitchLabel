using CodeSwitchLabel.Services.Abstractions;

namespace CodeSwitchLabel.Api.BackgroundJobs;

public sealed class ScriptImportWorker(
    IServiceScopeFactory scopes,
    ILogger<ScriptImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IScriptImportJobService>()
                .RecoverInterruptedAsync(stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Could not recover interrupted script import jobs.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                using var scope = scopes.CreateScope();
                worked = await scope.ServiceProvider.GetRequiredService<IScriptImportJobService>()
                    .ProcessNextAsync(stoppingToken);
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
