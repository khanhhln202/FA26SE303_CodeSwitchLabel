using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CodeSwitchLabel.Services.Common;

internal static class UploadCleanup
{
    // A lost commit acknowledgement can leave a durable row behind. Never use the
    // failed context or the cancelled request token to decide whether to delete.
    internal static async Task AfterFailureAsync(IServiceScopeFactory scopes, IObjectStorage storage,
        string? key, Exception? saveError, Func<CodeSwitchLabelDbContext, Task<bool>> isReferenced)
    {
        if (key is null) return;
        ILogger? logger = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("UploadCleanup");
            if (saveError is not null)
            {
                var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
                if (await isReferenced(db)) return;
                // A missing row may still be committing. Delete only on a confirmed constraint failure.
                if (saveError.GetBaseException() is not PostgresException pg ||
                    !pg.SqlState.StartsWith("23", StringComparison.Ordinal))
                {
                    logger?.LogWarning("Commit outcome unknown. Retaining upload {Key}", key);
                    return;
                }
            }
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not verify or remove upload {Key}", key);
        }
    }

    internal static async Task ConsentAsync(IServiceScopeFactory scopes, IObjectStorage storage,
        string? signatureKey, Exception? saveError, string? documentKey = null)
    {
        await AfterFailureAsync(scopes, storage, documentKey, saveError,
            db => db.UserConsents.AnyAsync(c => c.DocumentKey == documentKey));
        await AfterFailureAsync(scopes, storage, signatureKey, saveError,
            db => db.UserConsentSignatures.AnyAsync(s => s.SignatureKey == signatureKey));
    }
}
