using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CodeSwitchLabel.Services.Options;
using Npgsql;

namespace CodeSwitchLabel.Services.Implementations;

internal sealed class LlmModelHealthService(NpgsqlDataSource? db, TimeProvider clock)
{
    internal sealed record Block(DateTimeOffset At, DateTimeOffset? Until, string Reason);
    private readonly ConcurrentDictionary<string, Block> local = new();

    // Changing priority or re-encrypting the same key must not clear a 401.
    private static string Identity(LlmTarget target) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{target.ConfigId}\n{target.Endpoint}\n{target.Model}\n{target.ApiKey}")));

    internal async Task<Block?> ReadAsync(LlmTarget target, CancellationToken ct)
    {
        var id = Identity(target);
        var now = clock.GetUtcNow();
        if (db is null)
            return local.TryGetValue(id, out var block) && !(block.Until <= now) ? block : null;

        await using var cmd = db.CreateCommand("""
            SELECT failed_at,retry_at,reason FROM llm_model_health
            WHERE identity_hash=$1 AND (retry_at IS NULL OR retry_at>$2)
            """);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(now);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new(reader.GetDateTime(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1), reader.GetString(2));
    }

    internal async Task BlockAsync(LlmTarget target, int status, DateTimeOffset? retryAt, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        DateTimeOffset? until = status switch
        {
            401 => null,
            403 or 404 => now.AddMinutes(30),
            429 or 402 => retryAt > now ? retryAt : now.AddMinutes(5),
            -2 => now.AddSeconds(30),
            _ => now.AddMinutes(1)
        };
        var reason = status switch
        {
            -2 => "Phản hồi không hợp lệ",
            -1 => "Hết thời gian chờ",
            0 => "Không kết nối được",
            401 => "HTTP 401 · Cần thay khóa",
            _ => $"HTTP {status}"
        };
        var id = Identity(target);
        if (db is null)
        {
            local[id] = new(now, until, reason);
            return;
        }
        await using var cmd = db.CreateCommand("""
            INSERT INTO llm_model_health(identity_hash,failed_at,retry_at,reason)
            VALUES ($1,$2,$3,$4)
            ON CONFLICT(identity_hash) DO UPDATE SET failed_at=$2,retry_at=$3,reason=$4
            WHERE llm_model_health.retry_at IS NOT NULL
              AND ($3 IS NULL OR llm_model_health.retry_at < $3)
            """);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(now);
        cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.TimestampTz, (object?)until ?? DBNull.Value);
        cmd.Parameters.AddWithValue(reason);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
