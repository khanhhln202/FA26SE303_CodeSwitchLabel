using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CodeSwitchLabel.Services.Implementations;

public sealed partial class LlmTransport
{
    public sealed record DailyUsage(string KeyId, DateOnly Day, long Requests, long Tokens, long MissingTokens);

    private DateOnly UsageDay() => DateOnly.FromDateTime(clock.GetUtcNow().AddHours(7).DateTime);

    private async Task RecordUsageAsync(string key, DateOnly day, long? tokens)
    {
        var missing = tokens.HasValue ? 0 : 1;
        if (database is null)
        {
            lock (gate)
            {
                var old = cache.Get<DailyUsage>((key, day)) ?? new(key[..8], day, 0, 0, 0);
                Remember((key, day), old with
                {
                    Requests = old.Requests + 1,
                    Tokens = old.Tokens + (tokens ?? 0),
                    MissingTokens = old.MissingTokens + missing
                });
            }
            return;
        }

        // A cancelled caller may already have consumed quota. Never retry a completion for a metrics failure.
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await using var cmd = database.CreateCommand("""
                INSERT INTO llm_key_daily_usage AS d(key_hash, usage_day, requests, tokens, missing_tokens)
                VALUES ($1, $2, 1, $3, $4)
                ON CONFLICT (key_hash, usage_day) DO UPDATE SET
                    requests = d.requests + 1,
                    tokens = d.tokens + excluded.tokens,
                    missing_tokens = d.missing_tokens + excluded.missing_tokens
                """);
            cmd.Parameters.AddWithValue(key);
            cmd.Parameters.AddWithValue(day);
            cmd.Parameters.AddWithValue(tokens ?? 0);
            cmd.Parameters.AddWithValue(missing);
            await cmd.ExecuteNonQueryAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is NpgsqlException or OperationCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Could not record daily LLM usage.");
        }
    }

    private async Task<DailyUsage?> ReadUsageAsync(string key, CancellationToken ct)
    {
        var day = UsageDay();
        var empty = new DailyUsage(key[..8], day, 0, 0, 0);
        if (database is null) return cache.Get<DailyUsage>((key, day)) ?? empty;

        try
        {
            await using var cmd = database.CreateCommand("""
                SELECT requests, tokens, missing_tokens FROM llm_key_daily_usage
                WHERE key_hash = $1 AND usage_day = $2
                """);
            cmd.Parameters.AddWithValue(key);
            cmd.Parameters.AddWithValue(day);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct)
                ? new(key[..8], day, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2))
                : empty;
        }
        catch (NpgsqlException ex)
        {
            logger.LogWarning(ex, "Could not read daily LLM usage.");
            return null;
        }
    }
}
