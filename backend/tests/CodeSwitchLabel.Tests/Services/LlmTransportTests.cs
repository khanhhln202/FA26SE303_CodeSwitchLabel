using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchLabel.Tests.Services;

public class LlmTransportTests
{
    [Fact]
    public async Task TriesBackupsInOrderAndSkipsRateLimitedKeyUntilRetryAfter()
    {
        var clock = new TestClock();
        var targets = Targets();
        var calls = new List<(string? Key, string? Model)>();
        using var http = new HttpClient(new Handler(async (request, ct) =>
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var key = request.Headers.Authorization?.Parameter;
            calls.Add((key, payload.RootElement.GetProperty("model").GetString()));
            if (key == "first-secret")
            {
                var limited = Response(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(15));
                limited.Headers.Add("x-ratelimit-remaining-requests", "0");
                limited.Headers.Add("x-ratelimit-reset-requests", "1s250ms");
                return limited;
            }
            return key == "second-secret" ? Response(HttpStatusCode.PaymentRequired) :
                Response(HttpStatusCode.OK, """{"model":"resolved-backup"}""");
        }));
        var transport = new LlmTransport(http, clock, NullLogger<LlmTransport>.Instance);

        await transport.CompleteAsync(targets, model => new { model }, TestContext.Current.CancellationToken, retryTransient: true);
        Assert.Equal(new (string?, string?)[] { ("first-secret", "first"), ("second-secret", "first"), ("third-secret", "backup") }, calls);
        var rows = await transport.GetUsageAsync(targets, TestContext.Current.CancellationToken);
        Assert.Equal(0L, rows[0].Requests?.Remaining);
        Assert.Equal(clock.Now.AddMilliseconds(1250), rows[0].Requests?.ResetsAt);
        Assert.Null(rows[1].Requests);
        Assert.Equal("resolved-backup", rows[2].ReportedModel);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(rows));
        Assert.DoesNotContain("provider.example", JsonSerializer.Serialize(rows));

        clock.Now = clock.Now.AddSeconds(2);
        calls.Clear();
        await transport.CompleteAsync(targets, model => new { model }, TestContext.Current.CancellationToken, retryTransient: true);
        Assert.Equal(new (string?, string?)[] { ("second-secret", "first"), ("third-secret", "backup") }, calls);
        Assert.True((await transport.GetUsageAsync(targets, TestContext.Current.CancellationToken))[0].Requests?.Stale);

        clock.Now = clock.Now.AddSeconds(14);
        calls.Clear();
        await transport.CompleteAsync(targets, model => new { model }, TestContext.Current.CancellationToken, retryTransient: true);
        Assert.Equal(("first-secret", "first"), calls[0]);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, 1)]
    [InlineData(HttpStatusCode.BadRequest, 1)]
    [InlineData(HttpStatusCode.PaymentRequired, 3)]
    public async Task StopsAfterSuccessOrInvalidRequestAndReportsExhaustion(HttpStatusCode status, int expectedCalls)
    {
        var calls = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            calls++;
            return Task.FromResult(Response(status));
        }));
        var transport = new LlmTransport(http, new TestClock(), NullLogger<LlmTransport>.Instance);
        if (status == HttpStatusCode.OK)
            await transport.CompleteAsync(Targets(), model => new { model }, TestContext.Current.CancellationToken, retryTransient: true);
        else
            await Assert.ThrowsAsync<UnprocessableException>(() =>
                transport.CompleteAsync(Targets(), model => new { model }, TestContext.Current.CancellationToken, retryTransient: true));
        Assert.Equal(expectedCalls, calls);
    }

    [Fact]
    public async Task OpenRouterForbiddenFallsBackOnlyForExplicitQuotaError()
    {
        var calls = 0;
        var body = """{"error":{"metadata":{"limit_source":"openrouter_key_limit"}}}""";
        using var http = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            return Task.FromResult(request.RequestUri?.Host == "openrouter.ai"
                ? Response(HttpStatusCode.Forbidden, body) : Response(HttpStatusCode.OK));
        }));
        var transport = new LlmTransport(http, new TestClock(), NullLogger<LlmTransport>.Instance);
        LlmTarget[] targets =
        [
            new("initial", 1, "primary", "https://openrouter.ai/api/v1", "one", "first", 5),
            Targets()[0]
        ];
        var cancellationToken = TestContext.Current.CancellationToken;
        await transport.CompleteAsync(targets, model => new { model }, cancellationToken, retryTransient: true);
        Assert.Equal(2, calls);

        body = """{"error":{"message":"Forbidden"}}""";
        calls = 0;
        await Assert.ThrowsAsync<UnprocessableException>(() =>
            transport.CompleteAsync(targets, model => new { model }, cancellationToken, retryTransient: true));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CallerCancellationStopsBeforeBackup()
    {
        using var cts = new CancellationTokenSource();
        var calls = 0;
        using var http = new HttpClient(new Handler((_, ct) =>
        {
            calls++;
            cts.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(ct);
        }));
        var transport = new LlmTransport(http, new TestClock(), NullLogger<LlmTransport>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            transport.CompleteAsync(Targets(), model => new { model }, cts.Token, retryTransient: true));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ReadsAndCachesOpenRouterBudgetPerKeyWithoutCompletionCalls()
    {
        var clock = new TestClock();
        var keys = new List<string?>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://openrouter.ai/api/v1/key", request.RequestUri?.AbsoluteUri);
            var key = request.Headers.Authorization?.Parameter;
            lock (keys) keys.Add(key);
            return Task.FromResult(key == "good" ? Response(HttpStatusCode.OK, """{"data":{"limit_remaining":0}}""") :
                Response(HttpStatusCode.InternalServerError));
        }));
        var transport = new LlmTransport(http, clock, NullLogger<LlmTransport>.Instance);
        LlmTarget[] targets =
        [
            new("initial", 1, "primary", "https://openrouter.ai/api/v1", "one", "good", 5),
            new("initial", 2, "backup", "https://openrouter.ai/api/v1", "two", "good", 5),
            new("initial", 3, "other", "https://openrouter.ai/api/v1", "three", "bad", 5)
        ];
        var rows = await transport.GetUsageAsync(targets, TestContext.Current.CancellationToken);
        Assert.Equal(0m, rows[0].KeyBudgetRemainingUsd);
        Assert.Equal(0m, rows[1].KeyBudgetRemainingUsd);
        Assert.Equal("unavailable", rows[2].KeyBudgetStatus);
        Assert.Null(rows[2].KeyBudgetRemainingUsd);
        Assert.Equal(2, keys.Count);
        await transport.GetUsageAsync(targets, TestContext.Current.CancellationToken);
        Assert.Equal(2, keys.Count);
        clock.Now = clock.Now.AddMinutes(1);
        await transport.GetUsageAsync(targets, TestContext.Current.CancellationToken);
        Assert.Equal(4, keys.Count);
    }

    private static LlmTarget[] Targets() =>
        new LlmOptions
        {
            Endpoint = "https://provider.example/v1",
            Model = "first",
            ApiKey = "first-secret",
            Fallbacks =
            [
                new() { Name = "second-key", Endpoint = "https://provider.example/v1", Model = "first", ApiKey = "second-secret" },
                new() { Name = "other-model", Endpoint = "https://provider.example/v1", Model = "backup", ApiKey = "third-secret" }
            ]
        }.Targets("initial").ToArray();

    private static HttpResponseMessage Response(HttpStatusCode status, string body = "{}") =>
        new(status) { Content = new StringContent(body) };

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
