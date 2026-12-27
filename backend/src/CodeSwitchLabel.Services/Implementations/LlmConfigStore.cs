using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CodeSwitchLabel.Services.Implementations;

public sealed record LlmEntry(Guid Id, string Name, string Provider, string Endpoint, string Model,
    string Stage, int TimeoutSeconds, bool IsEnabled, string? ApiKey = null);
public sealed record LlmSave(long Version, LlmEntry[] Items);

public sealed class LlmConfigStore
{
    private readonly NpgsqlDataSource? db;
    private readonly ILogger<LlmConfigStore>? logger;
    private readonly IOptions<LlmOptions> initial;
    private readonly IOptionsMonitor<LlmOptions> options;
    private readonly Dictionary<Guid, string> encrypted = new();
    private readonly IOptions<JwtOptions>? jwt;

    public LlmConfigStore(NpgsqlDataSource db, IOptions<LlmOptions> initial, IOptionsMonitor<LlmOptions> options,
        ILogger<LlmConfigStore>? logger = null, IOptions<JwtOptions>? jwt = null)
        : this(initial, options) => (this.db, this.logger, this.jwt) = (db, logger, jwt);

    internal LlmConfigStore(IOptions<LlmOptions> initial, IOptionsMonitor<LlmOptions> options)
        => (this.initial, this.options) = (initial, options);

    private sealed record Snapshot(long Version, LlmEntry[] Items);
    private Snapshot? current;
    private Snapshot Current => current ??= Read();

    public object View()
    {
        var snapshot = Current;
        return new
        {
            snapshot.Version, source = snapshot.Version == 0 ? ".env" : "Database",
            items = snapshot.Items.Select(x => new
            {
                x.Id, x.Name, x.Provider, x.Endpoint, x.Model, x.Stage, x.TimeoutSeconds, x.IsEnabled,
                hasKey = encrypted.ContainsKey(x.Id) || !string.IsNullOrEmpty(x.ApiKey)
            }).ToArray()
        };
    }

    public IEnumerable<LlmTarget> Targets(string stage)
    {
        var priority = 0;
        foreach (var entry in Current.Items.Where(x => x.IsEnabled && x.Stage == stage))
        {
            priority++;
            string endpoint;
            string? key;
            try
            {
                endpoint = LlmHttpClient.Normalize(entry.Endpoint);
                key = Key(entry);
            }
            catch (UnprocessableException ex) when (ex.Code is "llm_key" or "llm_endpoint")
            {
                logger?.LogWarning("Skipping LLM configuration {ConfigId} due to {ErrorCode}.", entry.Id, ex.Code);
                continue;
            }
            yield return Target(entry with { Endpoint = endpoint, ApiKey = key }, priority);
        }
    }

    private static LlmTarget Target(LlmEntry x, int priority) =>
        new(x.Stage, priority, x.Name, x.Endpoint, x.Model, x.ApiKey ?? "", x.TimeoutSeconds) { ConfigId = x.Id };

    private string? Key(LlmEntry entry)
    {
        if (!encrypted.TryGetValue(entry.Id, out var value)) return entry.ApiKey;
        try { return Crypt(value, entry.Id, entry.Endpoint, false, jwt); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or UnprocessableException)
        {
            throw new UnprocessableException("llm_key", "Không thể giải mã API key. Hãy kiểm tra khóa mã hóa hoặc nhập lại hay xóa API key.");
        }
    }

    // Load before entering the synchronous target selection code. A busy pool
    // must not block the request threads that return its connections.
    internal async Task LoadAsync(CancellationToken ct)
    {
        if (current != null || db == null) return;
        await using var cmd = ConfigCommand();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        current = ReadRows(reader);
    }

    private Snapshot Read()
    {
        if (db is null) return EnvironmentSnapshot();
        using var cmd = ConfigCommand();
        using var reader = cmd.ExecuteReader();
        return ReadRows(reader);
    }

    private NpgsqlCommand ConfigCommand() =>
        db!.CreateCommand("""
            SELECT s.version,c.id,c.name,c.provider,c.endpoint,c.model,c.stage,c.timeout_seconds,
                   c.is_enabled,c.api_key_encrypted
            FROM llm_config_state s LEFT JOIN llm_configs c ON true
            ORDER BY c.stage DESC,c.priority
            """);

    private Snapshot ReadRows(NpgsqlDataReader reader)
    {
        if (!reader.Read()) throw new InvalidOperationException("Missing LLM configuration state.");
        var version = reader.GetInt64(0);
        if (version == 0) return EnvironmentSnapshot();
        List<LlmEntry> items = [];
        do
        {
            if (reader.IsDBNull(1)) break;
            var id = reader.GetGuid(1);
            var endpoint = reader.GetString(4);
            if (!reader.IsDBNull(9)) encrypted.Add(id, reader.GetString(9));
            items.Add(new(id, reader.GetString(2), reader.GetString(3), endpoint, reader.GetString(5),
                reader.GetString(6), reader.GetInt32(7), reader.GetBoolean(8)));
        } while (reader.Read());
        return new(version, items.ToArray());
    }

    private Snapshot EnvironmentSnapshot()
    {
        var env = initial.Value.Targets("initial")
            .Concat(options.Get(LlmOptions.CrossCheckSectionName).Targets("crossCheck"));
        return new(0, env.Select(t => new LlmEntry(
            new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{t.Stage}/{t.Priority}/{t.Endpoint}")).AsSpan(0,16)),
            string.IsNullOrWhiteSpace(t.Name) ? t.Model : t.Name, "Custom", t.Endpoint.Trim(), t.Model,
            t.Stage, t.TimeoutSeconds, true, t.ApiKey)).ToArray());
    }

    internal static string Crypt(string value, Guid id, string endpoint, bool encrypt,
        IOptions<JwtOptions>? jwt = null)
    {
        // Unprefixed ciphertext uses the original dedicated key.
        const string prefix = "jwt-v1:";
        var configured = Environment.GetEnvironmentVariable("LLM_ENCRYPTION_KEY");
        var derived = encrypt ? string.IsNullOrEmpty(configured) : value.StartsWith(prefix, StringComparison.Ordinal);
        var key = new byte[32];
        if (derived)
        {
            if (jwt?.Value.Key is not { Length: >= 32 } secret || string.IsNullOrWhiteSpace(secret))
                throw new UnprocessableException("llm_key", "Thiếu khóa mã hóa LLM và khóa ký JWT hợp lệ.");
            HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), key.AsSpan(), salt: default,
                info: "CodeSwitchLabel/llm/api-key/v1"u8);
            if (!encrypt) value = value[prefix.Length..];
        }
        else if (!Convert.TryFromBase64String(configured ?? "",
                key, out var size) || size != 32)
            throw new UnprocessableException("llm_key", "Cần cấu hình LLM_ENCRYPTION_KEY (32 byte dạng Base64).");
        using var aes = new AesGcm(key, 16);
        CryptographicOperations.ZeroMemory(key);
        var aad = Encoding.UTF8.GetBytes($"{id}/{endpoint}");
        if (encrypt)
        {
            var plain = Encoding.UTF8.GetBytes(value);
            var bytes = new byte[28 + plain.Length];
            RandomNumberGenerator.Fill(bytes.AsSpan(0,12));
            aes.Encrypt(bytes.AsSpan(0,12), plain, bytes.AsSpan(28), bytes.AsSpan(12,16), aad);
            return (derived ? prefix : "") + Convert.ToBase64String(bytes);
        }
        var data = Convert.FromBase64String(value);
        if (data.Length < 28) throw new FormatException();
        var result = new byte[data.Length - 28];
        aes.Decrypt(data.AsSpan(0,12), data.AsSpan(28), data.AsSpan(12,16), result, aad);
        return Encoding.UTF8.GetString(result);
    }

    private LlmEntry Resolve(LlmEntry x, bool listing = false)
    {
        if (x is null || x.Id == Guid.Empty || x.Stage is not ("initial" or "crossCheck") ||
            x.TimeoutSeconds is < 1 or > 600 || string.IsNullOrWhiteSpace(x.Endpoint) || x.Endpoint.Length > 2048 ||
            !listing && (string.IsNullOrWhiteSpace(x.Name) || x.Name.Length > 128 ||
                string.IsNullOrWhiteSpace(x.Provider) || x.Provider.Length > 64 ||
                string.IsNullOrWhiteSpace(x.Model) || x.Model.Length > 256))
            throw new UnprocessableException("llm_config", "Kiểm tra tên, provider, model và timeout (1–600 giây).");
        var endpoint = LlmHttpClient.Normalize(x.Endpoint.Trim());
        var old = x.ApiKey is null ? Current.Items.FirstOrDefault(o => o.Id == x.Id) : null;
        var key = x.ApiKey?.Trim() ?? (old is null ? null : Key(old));
        if (x.ApiKey is null && !string.IsNullOrEmpty(key) &&
            LlmHttpClient.Normalize(old!.Endpoint) != endpoint)
            throw new UnprocessableException("llm_key", "Hãy nhập khóa mới hoặc xóa khóa cũ khi đổi endpoint.");
        if (key?.Length > 8192 || key?.Any(c => c < 33 || c > 126) == true)
            throw new UnprocessableException("llm_key", "API key không hợp lệ.");
        return x with { Endpoint = endpoint, ApiKey = key, Name = x.Name.Trim(),
            Provider = x.Provider.Trim(), Model = x.Model.Trim() };
    }

    public LlmTarget Probe(LlmEntry x, bool listing = false) => Target(Resolve(x, listing), 1);

    public async Task SetKeyAsync(Guid id, long version, string apiKey, long actor, CancellationToken ct)
    {
        await LoadAsync(ct);
        var items = Current.Items.ToArray();
        var index = Array.FindIndex(items, x => x.Id == id);
        if (index < 0)
            throw new NotFoundException("llm_config", "Không tìm thấy cấu hình LLM.");
        items[index] = items[index] with { ApiKey = apiKey };
        await SaveAsync(new LlmSave(version, items), actor, ct);
    }

    public async Task SaveAsync(LlmSave input, long actor, CancellationToken ct)
    {
        if (input.Items.Length > 100 || input.Items.Any(x => x is null) ||
            input.Items.DistinctBy(x => x.Id).Count() != input.Items.Length)
            throw new UnprocessableException("llm_config", "Tối đa 100 cấu hình và ID không được trùng.");
        await LoadAsync(ct);
        if (input.Version != Current.Version)
            throw new ConflictException("llm_version", "Cấu hình đã thay đổi. Hãy tải lại trang.");
        var items = input.Items.Select(x => Resolve(x)).ToArray();
        if (db is null) throw new InvalidOperationException("Database required to save configurations.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var update = new NpgsqlCommand("""
            UPDATE llm_config_state SET version=version+1, activated_at=coalesce(activated_at,now()),updated_by=$1
            WHERE version=$2
            """, conn, tx);
        update.Parameters.AddWithValue(actor);
        update.Parameters.AddWithValue(input.Version);
        if (await update.ExecuteNonQueryAsync(ct) != 1)
            throw new ConflictException("llm_version", "Cấu hình đã thay đổi. Hãy tải lại trang.");
        await using var remove = new NpgsqlCommand("DELETE FROM llm_configs WHERE NOT(id=ANY($1))", conn, tx);
        remove.Parameters.AddWithValue(items.Select(x => x.Id).ToArray());
        await remove.ExecuteNonQueryAsync(ct);
        foreach (var group in items.GroupBy(x => x.Stage))
        {
            var priority = 0;
            foreach (var x in group)
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO llm_configs(id,name,provider,endpoint,model,stage,timeout_seconds,is_enabled,
                        updated_by,priority,api_key_encrypted)
                    VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,NULLIF($11,''))
                    ON CONFLICT(id) DO UPDATE SET name=$2,provider=$3,endpoint=$4,model=$5,stage=$6,
                        timeout_seconds=$7,is_enabled=$8,updated_by=$9,priority=$10,
                        api_key_encrypted=excluded.api_key_encrypted,updated_at=now()
                    """, conn, tx);
                object[] values = [x.Id,x.Name,x.Provider,x.Endpoint,x.Model,x.Stage,x.TimeoutSeconds,
                    x.IsEnabled,actor,++priority,string.IsNullOrEmpty(x.ApiKey) ? "" : Crypt(x.ApiKey,x.Id,x.Endpoint,true,jwt)];
                foreach (var value in values) cmd.Parameters.AddWithValue(value);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        await using var wake = new NpgsqlCommand("""
            UPDATE llm_label_retry SET next_attempt_at=now()
            WHERE lease_id IS NULL AND next_attempt_at>now()
            """, conn, tx);
        await wake.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        encrypted.Clear();
        current = new(input.Version + 1, items);
    }
}
