using Microsoft.Extensions.Caching.Memory;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Implementations;

public sealed partial class LlmTransport(HttpClient http, TimeProvider clock, ILogger<LlmTransport> logger,
    Npgsql.NpgsqlDataSource? database = null)
{
    private readonly LlmModelHealthService health = new(database, clock);

    internal Task<LlmModelHealthService.Block?> GetBlockAsync(LlmTarget target, CancellationToken ct) =>
        health.ReadAsync(target, ct);

    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 4096 });
    private readonly Lock gate = new();

    private T Remember<T>(object key, T value) =>
        cache.Set(key, value, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromHours(24) });

    private void Observe(object key, Observation next, Func<Observation, Observation> merge)
    {
        lock (gate)
            Remember(key, cache.Get<Observation>(key) is { } old ? merge(old) : next);
    }

    public sealed record RateLimit(long Remaining, DateTimeOffset ObservedAt, DateTimeOffset? ResetsAt, bool Stale);
    public sealed record UsageRow(string Name, string Stage, int Priority, string Model, string? ReportedModel,
        int? LastHttpStatus, DateTimeOffset? ObservedAt, DateTimeOffset? RetryAt, RateLimit? Requests,
        RateLimit? Tokens, string? KeyBudgetStatus, decimal? KeyBudgetRemainingUsd, DateTimeOffset? KeyBudgetObservedAt,
        ProbeResult? LastTest, string? LastError, DateTimeOffset? LastErrorAt,
        bool IsBlocked, string? BlockReason, DailyUsage? Daily);

    private sealed record Observation(int Status, DateTimeOffset At,
        string? ReportedModel, RateLimit? Requests, RateLimit? Tokens);

    private sealed class KeyBudget
    {
        public SemaphoreSlim Gate { get; } = new(1);
        public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.MinValue;
        public decimal? Remaining { get; set; }
        public string Status { get; set; } = "unknown";
    }

    internal async Task<string> CompleteAsync(IEnumerable<LlmTarget> targets, Func<string, object> payload,
        CancellationToken cancellationToken, bool retryTransient, Action<int>? reportProbeStatus = null)
    {
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var identity = Identity(target);
            if (reportProbeStatus is null && await GetBlockAsync(target, cancellationToken) is not null)
                continue;

            var body = payload(target.Model);
            var attempts = retryTransient ? 2 : 1;
            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(target.TimeoutSeconds));
                DateOnly? sentDay = null;
                long? tokens = null;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, identity.Endpoint + "/chat/completions")
                    {
                        Content = JsonContent.Create(body)
                    };
                    Authorize(request, target.ApiKey);
                    sentDay = UsageDay();
                    using var response = await http.SendAsync(request, timeout.Token);
                    var at = clock.GetUtcNow();
                    var status = (int)response.StatusCode;
                    reportProbeStatus?.Invoke(status);
                    var responseBody = await response.Content.ReadAsStringAsync(timeout.Token);
                    var reportedModel = ReadResponse(responseBody, out tokens);
                    var retryAt = status == 429 ? GetRetryAt(response.Headers.RetryAfter, at) : null;
                    if (IsOpenRouter(target) && reportProbeStatus is null)
                    {
                        var limitKey = ("openrouter-429", identity);
                        if (response.IsSuccessStatusCode) cache.Remove(limitKey);
                        if (status == 429)
                        {
                            var minutes = Math.Min(60, Math.Max(5, cache.Get<int>(limitKey) * 2));
                            Remember(limitKey, minutes);
                            var reset = RouterReset(response.Headers, responseBody);
                            if (reset > at && !(retryAt > reset)) retryAt = reset;
                            if (!(retryAt > at)) retryAt = at.AddMinutes(minutes);
                        }
                    }
                    var observation = new Observation(status, at,
                        response.IsSuccessStatusCode ? reportedModel : null,
                        ReadRateLimit(response.Headers, "requests", at),
                        ReadRateLimit(response.Headers, "tokens", at));
                    Observe(identity, observation, old => at < old.At ? old : observation with
                    {
                        ReportedModel = observation.ReportedModel ?? old.ReportedModel,
                        Requests = observation.Requests ?? old.Requests,
                        Tokens = observation.Tokens ?? old.Tokens
                    });

                    if (response.IsSuccessStatusCode) return responseBody;
                    Remember(("error", identity), ($"HTTP {status} · {Describe(status)}", at));
                    if (reportProbeStatus is null && (status < 500 || attempt == attempts))
                        await health.BlockAsync(target, status, retryAt, cancellationToken);
                    if (status is 402 or 429 || (status == 403 && IsOpenRouter(target) && HasOpenRouterQuotaError(responseBody)))
                    {
                        logger.LogWarning("LLM {Stage}/{Priority} reached a provider limit ({Status}).",
                            target.Stage, target.Priority, status);
                        break;
                    }

                    if (status >= 500 && attempt < attempts) continue;
                    break;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                    ex is HttpRequestException or OperationCanceledException)
                {
                    logger.LogWarning("LLM {Stage}/{Priority} request failed ({ErrorType}).",
                        target.Stage, target.Priority, ex.GetType().Name);
                    var at = clock.GetUtcNow();
                    var status = ex is OperationCanceledException ? -1 : 0;
                    reportProbeStatus?.Invoke(status);
                    Remember(("error", identity), (Describe(status), at));
                    Observe(identity, new Observation(status, at, null, null, null),
                        old => old with { Status = status, At = at });
                    if (attempt == attempts && reportProbeStatus is null)
                        await health.BlockAsync(target, status, null, cancellationToken);
                }
                finally
                {
                    if (sentDay is { } day)
                        await RecordUsageAsync(identity.Key, day, tokens);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new UnprocessableException("llm_failed", "Không còn mô hình khả dụng. Kiểm tra hạn mức và kết nối.");
    }

    public sealed record ProbeResult(Guid Id, bool Ok, int? Status, long ElapsedMs, DateTimeOffset At, string Message);

    private static string Describe(int? status) => status switch
    {
        -1 => "Hết thời gian chờ", 0 => "Không kết nối được",
        401 or 403 => "Kiểm tra khóa và quyền truy cập", 402 or 429 => "Đã hết hạn mức",
        >= 500 => "Dịch vụ tạm thời gặp lỗi", _ => "Kiểm tra endpoint và model"
    };

    private readonly SemaphoreSlim probes = new(3);

    public async Task<ProbeResult> TestAsync(Guid id, LlmTarget target, CancellationToken ct)
    {
        await probes.WaitAsync(ct);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int? probeStatus = null;
        ProbeResult Result(bool ok, int? status, string message)
        {
            var result = new ProbeResult(id, ok, status, watch.ElapsedMilliseconds, clock.GetUtcNow(), message);
            Remember((id, Identity(target)), result);
            if (!ok && status is >= 200 and < 300) Remember(("error", Identity(target)), (message, result.At));
            return result;
        }
        try
        {
            var body = await CompleteAsync([target], model => new
            {
                model, messages = new[] { new { role = "user", content = "Reply only OK." } }
            }, ct, false, status => probeStatus = status);
            using var json = JsonDocument.Parse(body);
            var content = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content");
            return string.IsNullOrWhiteSpace(content.GetString())
                ? Result(false, probeStatus, "Phản hồi trống") : Result(true, probeStatus, "Kết nối thành công");
        }
        catch (UnprocessableException)
        {
            return Result(false, probeStatus, Describe(probeStatus));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            return Result(false, probeStatus, "Phản hồi không đúng định dạng Chat Completions");
        }
        finally { probes.Release(); }
    }

    public async Task<string[]> ModelsAsync(LlmTarget target, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(target.TimeoutSeconds));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target.Endpoint + "/models");
            Authorize(request, target.ApiKey);
            using var response = await http.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return json.RootElement.GetProperty("data").EnumerateArray()
                .Select(x => x.GetProperty("id").GetString()).OfType<string>().Distinct().Order().ToArray();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException
            or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new UnprocessableException("llm_models", "Không tải được danh sách. Hãy nhập model ID trực tiếp.");
        }
    }

    public Task<UsageRow[]> GetUsageAsync(IEnumerable<LlmTarget> targets, CancellationToken cancellationToken) =>
        Task.WhenAll(targets.Select(target => GetUsageRowAsync(target, cancellationToken)));

    private async Task<UsageRow> GetUsageRowAsync(LlmTarget target, CancellationToken cancellationToken)
    {
        var (budgetStatus, remaining, checkedAt) = IsOpenRouter(target) && !string.IsNullOrWhiteSpace(target.ApiKey)
            ? await GetKeyBudgetAsync(target.ApiKey, cancellationToken)
            : ((string?)null, (decimal?)null, (DateTimeOffset?)null);
        var identity = Identity(target);
        var blocked = await health.ReadAsync(target, cancellationToken);
        var observed = cache.Get<Observation>(identity);
        var test = cache.Get<ProbeResult>((target.ConfigId, identity));
        var hasError = cache.TryGetValue(("error", identity), out (string Error, DateTimeOffset At) lastError);
        var now = clock.GetUtcNow();
        return new(target.Name, target.Stage, target.Priority, target.Model, observed?.ReportedModel,
            observed?.Status, observed?.At, blocked?.Until,
            MarkStale(observed?.Requests, now), MarkStale(observed?.Tokens, now), budgetStatus, remaining, checkedAt,
            test, blocked?.Reason ?? lastError.Error, blocked?.At ?? (hasError ? lastError.At : null),
            blocked is not null, blocked?.Reason, await ReadUsageAsync(identity.Key, cancellationToken));
    }

    private async Task<(string?, decimal?, DateTimeOffset?)> GetKeyBudgetAsync(string apiKey, CancellationToken ct)
    {
        var key = Fingerprint(apiKey);
        KeyBudget budget;
        lock (gate)
            budget = cache.Get<KeyBudget>(key) ?? Remember(key, new KeyBudget());
        await budget.Gate.WaitAsync(ct);
        try
        {
            if (clock.GetUtcNow() - budget.CheckedAt >= TimeSpan.FromSeconds(60))
            {
                budget.Status = "unavailable";
                budget.Remaining = null;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/key");
                    Authorize(request, apiKey);
                    using var response = await http.SendAsync(request, timeout.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                        var value = document.RootElement.GetProperty("data").GetProperty("limit_remaining");
                        budget.Remaining = value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var dollars)
                            ? dollars : null;
                        budget.Status = value.ValueKind is JsonValueKind.Null or JsonValueKind.Number
                            ? "observed" : "unavailable";
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is
                    (HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException))
                {
                    logger.LogWarning("OpenRouter key budget lookup failed ({ErrorType}).", ex.GetType().Name);
                }
                budget.CheckedAt = clock.GetUtcNow();
            }

            return (budget.Status, budget.Remaining, budget.CheckedAt);
        }
        finally
        {
            budget.Gate.Release();
        }
    }

    private static (string Endpoint, string Model, string Key) Identity(LlmTarget target) =>
        (target.Endpoint.TrimEnd('/'), target.Model, Fingerprint(target.ApiKey));

    private static string Fingerprint(string key) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));

    private static bool IsOpenRouter(LlmTarget target) =>
        target.Endpoint.TrimEnd('/').Equals("https://openrouter.ai/api/v1", StringComparison.OrdinalIgnoreCase);

    private static void Authorize(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }

    private static DateTimeOffset? RouterReset(HttpResponseHeaders headers, string body)
    {
        var value = Header(headers, "X-RateLimit-Reset");
        if (value is null)
        {
            try
            {
                using var json = JsonDocument.Parse(body);
                var limits = json.RootElement.GetProperty("error").GetProperty("metadata").GetProperty("headers");
                foreach (var entry in limits.EnumerateObject())
                    if (entry.Name.Equals("X-RateLimit-Reset", StringComparison.OrdinalIgnoreCase))
                        value = entry.Value.ToString();
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return null;
            }
        }
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var epoch)) return null;
        return epoch switch
        {
            > 0 and < 10_000_000_000 => DateTimeOffset.FromUnixTimeSeconds(epoch),
            >= 1_000_000_000_000 and <= 253_402_300_799_999 => DateTimeOffset.FromUnixTimeMilliseconds(epoch),
            _ => null
        };
    }

    private static bool HasOpenRouterQuotaError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.GetProperty("error").GetProperty("metadata").GetProperty("limit_source")
                .GetString() is "openrouter_key_limit";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static string? ReadResponse(string body, out long? tokens)
    {
        tokens = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                static long? Count(JsonElement usage, string field) =>
                    usage.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number &&
                    value.TryGetInt32(out var n) && n >= 0 ? n : null;

                tokens = Count(usage, "total_tokens") ??
                    (Count(usage, "prompt_tokens") + Count(usage, "completion_tokens"));
            }
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String
                ? model.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static RateLimit? ReadRateLimit(HttpResponseHeaders headers, string dimension, DateTimeOffset at)
    {
        var remaining = Header(headers, $"x-ratelimit-remaining-{dimension}");
        var reset = ParseReset(Header(headers, $"x-ratelimit-reset-{dimension}"), at);
        return long.TryParse(remaining, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? new(count, at, reset, false) : null;
    }

    private static string? Header(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    private static RateLimit? MarkStale(RateLimit? limit, DateTimeOffset now) =>
        limit is null ? null : limit with { Stale = limit.ResetsAt <= now };

    private static DateTimeOffset? GetRetryAt(RetryConditionHeaderValue? retry, DateTimeOffset at) =>
        retry?.Delta is { } delta && delta.TotalSeconds <= (DateTimeOffset.MaxValue - at).TotalSeconds
            ? at.Add(delta) : retry?.Date;

    private static DateTimeOffset? ParseReset(string? value, DateTimeOffset at)
    {
        if (string.IsNullOrEmpty(value) || !ResetDuration().IsMatch(value)) return null;
        var seconds = 0d;
        foreach (Match part in ResetPart().Matches(value))
        {
            var scale = part.Groups[2].Value switch
            {
                "d" => 86400d,
                "h" => 3600d,
                "m" => 60d,
                "ms" => 0.001d,
                _ => 1d
            };
            seconds += double.Parse(part.Groups[1].Value, CultureInfo.InvariantCulture) * scale;
        }
        return seconds < (DateTimeOffset.MaxValue - at).TotalSeconds ? at.AddSeconds(seconds) : null;
    }

    [GeneratedRegex(@"\A(?:[0-9]+(?:\.[0-9]+)?(?:ms|[dhms]))+\z")]
    private static partial Regex ResetDuration();

    [GeneratedRegex(@"([0-9]+(?:\.[0-9]+)?)(ms|[dhms])")]
    private static partial Regex ResetPart();
}
