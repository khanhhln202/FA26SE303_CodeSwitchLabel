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
    public async Task DailyUsageGroupsByKeyAndRollsOverAtVietnamMidnight()
    {
        var clock = new TestClock { Now = new(2026, 12, 14, 16, 59, 59, TimeSpan.Zero) };
        var ct = TestContext.Current.CancellationToken;
        var calls = 0;
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(++calls switch
        {
            1 => Response(HttpStatusCode.ServiceUnavailable),
            2 => Response(HttpStatusCode.OK, """{"usage":{"total_tokens":12}}"""),
            _ => Response(HttpStatusCode.OK, """{"usage":{"prompt_tokens":4,"completion_tokens":3}}""")
        })));
        var transport = new LlmTransport(http, clock, NullLogger<LlmTransport>.Instance);
        var targets = Targets();
        targets[2] = new("crossCheck", 1, "other", targets[0].Endpoint, "other", targets[0].ApiKey, 10);
        await transport.CompleteAsync(targets, model => new { model }, ct, true);
        await transport.CompleteAsync([targets[2]], model => new { model }, ct, false);
        var rows = await transport.GetUsageAsync(targets, ct);
        Assert.Equal(rows[0].Daily, rows[2].Daily);
        Assert.Equal(3, rows[0].Daily!.Requests);
        Assert.Equal(19, rows[0].Daily!.Tokens);
        Assert.Equal(1, rows[0].Daily!.MissingTokens);
        Assert.Equal(0, rows[1].Daily!.Requests);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(0, (await transport.GetUsageAsync(targets, ct))[0].Daily!.Requests);
    }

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
        Assert.Equal(new (string?, string?)[] { ("third-secret", "backup") }, calls);
        Assert.True((await transport.GetUsageAsync(targets, TestContext.Current.CancellationToken))[0].Requests?.Stale);

        clock.Now = clock.Now.AddSeconds(14);
        calls.Clear();
        await transport.CompleteAsync(targets, model => new { model }, TestContext.Current.CancellationToken, retryTransient: true);
        Assert.Equal(("first-secret", "first"), calls[0]);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, 1)]
    [InlineData(HttpStatusCode.BadRequest, 3)]
    [InlineData(HttpStatusCode.PaymentRequired, 3)]
    public async Task StopsAfterSuccessOrReportsExhaustion(HttpStatusCode status, int expectedCalls)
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
    public async Task OpenRouterForbiddenFallsBackAndSkipsBlockedTarget()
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
        await transport.CompleteAsync(targets, model => new { model }, cancellationToken, retryTransient: true);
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

    [Theory]
    [InlineData(503)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task TransientFailuresRetryThenUseNextKey(int status)
    {
        var calls = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            if (request.Headers.Authorization!.Parameter == "second-secret")
                return Task.FromResult(Response(HttpStatusCode.OK, "backup"));
            if (status == 0) throw new HttpRequestException();
            if (status == -1) throw new TaskCanceledException();
            return Task.FromResult(Response((HttpStatusCode)status));
        }));
        var transport = new LlmTransport(http, new TestClock(), NullLogger<LlmTransport>.Instance);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("backup", await transport.CompleteAsync(Targets(), model => new { model }, ct, true));
        Assert.Equal(3, calls);
        var probe = await transport.TestAsync(Guid.NewGuid(), Targets()[0], ct);
        Assert.False(probe.Ok);
        Assert.Equal(status, probe.Status);
        Assert.Equal(4, calls);
    }

    [Theory]
    [InlineData("http://example.org")]
    [InlineData("https://user:pass@example.org")]
    [InlineData("https://169.254.169.254")]
    [InlineData("https://[::ffff:127.0.0.1]")]
    [InlineData("https://example.org?api_key=foo")]
    public void RejectsUnsafeEndpoints(string endpoint) =>
        Assert.Throws<UnprocessableException>(() => LlmHttpClient.Normalize(endpoint));

    [Fact]
    public async Task EmptyProbePreservesNoContentStatusAndRecordsFailure()
    {
        using var http = new HttpClient(new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))));
        var transport = new LlmTransport(http, new TestClock(), NullLogger<LlmTransport>.Instance);
        var ct = TestContext.Current.CancellationToken;
        var target = Targets()[0];
        var probe = await transport.TestAsync(Guid.NewGuid(), target, ct);
        Assert.False(probe.Ok);
        Assert.Equal(204, probe.Status);
        Assert.Equal(probe.Message, Assert.Single(await transport.GetUsageAsync([target], ct)).LastError);
    }

    [Fact]
    public async Task ConcurrentProbesKeepTheirOwnStatusWhenCacheHasNewerObservation()
    {
        var clock = new TestClock();
        var ct = TestContext.Current.CancellationToken;
        var first = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var http = new HttpClient(new Handler((_, token) =>
            Interlocked.Increment(ref calls) == 1 ? first.Task.WaitAsync(token)
                : Task.FromResult(Response(HttpStatusCode.OK, """{"choices":[{"message":{"content":"OK"}}]}"""))));
        var transport = new LlmTransport(http, clock, NullLogger<LlmTransport>.Instance);
        var target = Targets()[0];
        var limited = transport.TestAsync(Guid.NewGuid(), target, ct);
        var healthy = await transport.TestAsync(Guid.NewGuid(), target, ct);
        Assert.True(healthy.Ok);
        // Keep the successful observation newer than the delayed response.
        clock.Now = clock.Now.AddSeconds(-1);
        first.SetResult(Response(HttpStatusCode.TooManyRequests));
        Assert.Equal(429, (await limited).Status);
    }

    [Fact]
    public async Task ListsModelsAndKeepsLastFailureAfterSuccessfulProbe()
    {
        var clock = new TestClock();
        var probes = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            Assert.Equal("first-secret", request.Headers.Authorization?.Parameter);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/v1/models", request.RequestUri?.AbsolutePath);
                return Task.FromResult(Response(HttpStatusCode.OK, """{"data":[{"id":"demo"}]}"""));
            }
            return Task.FromResult(++probes == 1 ? Response(HttpStatusCode.ServiceUnavailable)
                : Response(HttpStatusCode.OK, """{"choices":[{"message":{"content":"OK"}}]}"""));
        }));
        var transport = new LlmTransport(http, clock, NullLogger<LlmTransport>.Instance);
        var ct = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        var model = new LlmTarget("initial", 1, "first", "https://provider.example/v1", "first", "first-secret", 10)
            { ConfigId = id };
        Assert.Equal("demo", Assert.Single(await transport.ModelsAsync(model, ct)));
        Assert.False((await transport.TestAsync(id, model, ct)).Ok);
        clock.Now = clock.Now.AddMinutes(1);
        Assert.True((await transport.TestAsync(id, model, ct)).Ok);
        var usage = Assert.Single(await transport.GetUsageAsync([model], ct));
        Assert.Contains("503", usage.LastError);
        Assert.True(usage.LastTest?.Ok);
        Assert.Equal(id, usage.LastTest!.Id);
        var other = Assert.Single(await transport.GetUsageAsync([Targets()[0]], ct));
        Assert.Null(other.LastTest);
        Assert.Equal(clock.Now, usage.LastTest?.At);
        Assert.Equal(clock.Now.AddMinutes(-1), usage.LastErrorAt);
    }

    [Fact]
    public void BlockedEnvironmentProviderLeavesOtherStageAndAdminViewAvailable()
    {
        var initial = Microsoft.Extensions.Options.Options.Create(new LlmOptions
            { Endpoint = "https://provider.example/v1/", Model = "demo" });
        var monitor = new Moq.Mock<Microsoft.Extensions.Options.IOptionsMonitor<LlmOptions>>();
        monitor.Setup(x => x.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions
            { Endpoint = "http://blocked.example/v1", Model = "blocked" });
        var store = new LlmConfigStore(initial, monitor.Object);
        Assert.Equal("https://provider.example/v1", Assert.Single(store.Targets("initial")).Endpoint);
        Assert.Empty(store.Targets("crossCheck"));
        Assert.Contains("blocked.example", JsonSerializer.Serialize(store.View()));
    }

    [Fact]
    public void RejectsMixedDnsAnswersUnlessTrustedAndDisablesRedirects()
    {
        using var handler = LlmHttpClient.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.NotNull(handler.ConnectCallback);
        var trusted = new HashSet<string> { "local.example" };
        var external = IPAddress.Parse("8.8.8.8");
        var local = IPAddress.Parse("192.168.1.2");
        LlmHttpClient.ValidateAddresses("provider.example", [external], trusted);
        LlmHttpClient.ValidateAddresses("local.example", [local], trusted);
        Assert.Throws<HttpRequestException>(() =>
            LlmHttpClient.ValidateAddresses("provider.example", [local], trusted));
        Assert.Throws<HttpRequestException>(() =>
            LlmHttpClient.ValidateAddresses("provider.example", [external, local], trusted));
    }

    [Theory]
    [InlineData(403, 1800)]
    [InlineData(404, 1800)]
    [InlineData(429, 300)]
    [InlineData(500, 60)]
    [InlineData(-1, 60)]
    [InlineData(-2, 30)]
    public async Task CooldownExpiresAtBoundary(int status, int seconds)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var health = new LlmModelHealthService(null, clock);
        await health.BlockAsync(Targets()[0], status, null, ct);
        clock.Now = clock.Now.AddSeconds(seconds - 1);
        Assert.NotNull(await health.ReadAsync(Targets()[0], ct));
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Null(await health.ReadAsync(Targets()[0], ct));
    }

    [Fact]
    public async Task OpenRouterUsesProviderResetThenBacksOffWithoutRetryingLimitedRequests()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var reset = clock.Now.AddHours(2);
        var target = new LlmTarget("initial", 1, "router", "https://openrouter.ai/api/v1", "openrouter/free", "", 10);
        var calls = 0;
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(
            Response(HttpStatusCode.TooManyRequests, ++calls == 1
                ? JsonSerializer.Serialize(new { error = new { metadata = new { headers = new Dictionary<string, long>
                    { ["X-RateLimit-Reset"] = reset.ToUnixTimeMilliseconds() } } } }) : "{}"))));
        var transport = new LlmTransport(http, clock, NullLogger<LlmTransport>.Instance);
        Task<string> Run() => transport.CompleteAsync([target], model => new { model }, ct, true);
        await Assert.ThrowsAsync<UnprocessableException>(Run);
        Assert.Equal(reset, (await transport.GetBlockAsync(target, ct))?.Until);
        await Assert.ThrowsAsync<UnprocessableException>(Run);
        Assert.Equal(1, calls);
        clock.Now = reset;
        await Assert.ThrowsAsync<UnprocessableException>(Run);
        Assert.Equal(2, calls);
        Assert.Equal(reset.AddMinutes(10), (await transport.GetBlockAsync(target, ct))?.Until);
    }

    [Fact]
    public async Task PartialAnswersKeepOriginalIdsAndOnlySendMissingSegments()
    {
        var ct = TestContext.Current.CancellationToken;
        var requests = new List<int[]>();
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            using var batch = JsonDocument.Parse(payload.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            requests.Add(batch.RootElement.EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToArray());
            var content = requests.Count switch
            {
                1 => """[{"id":1,"labels":["en"],"alignment":[{"source":"alpha","target":"an-pha"}]},{"id":2,"labels":["bad"]},{"id":888,"labels":["vi"]}]""",
                2 => "broken",
                5 => """[{"id":1,"labels":["en"],"alignment":[{"source":"alpha","target":"an-pha"}]}]""",
                _ => """[{"id":2,"labels":["vi"]}]"""
            };
            return Response(HttpStatusCode.OK, JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }));
        }));
        var options = new LlmOptions
        {
            Endpoint = "https://test.example/v1", Model = "a",
            Fallbacks = [new() { Endpoint = "https://test.example/v1", Model = "b" },
                         new() { Endpoint = "https://test.example/v1", Model = "c" }]
        };
        var monitor = new Mock<Microsoft.Extensions.Options.IOptionsMonitor<LlmOptions>>();
        monitor.Setup(x => x.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions());
        var store = new LlmConfigStore(Microsoft.Extensions.Options.Options.Create(options), monitor.Object);
        var transport = new LlmTransport(http, new TestClock(), NullLogger<LlmTransport>.Instance);
        var pipeline = new LabelingPipeline(transport, store, NullLogger<LabelingPipeline>.Instance);
        var result = await pipeline.SuggestAsync([(1,"alpha"),(2,"beta"),(3,"gamma")],
            new Dictionary<string, LearnedWordRole>(), ct);
        Assert.Equal(5, requests.Count);
        Assert.Equal(new[] { 2 }, requests[3]); // a checks the draft produced by c.
        Assert.Equal(new[] { 1 }, requests[4]); // c checks the draft produced by a.
        Assert.Equal(new[] { 1, 2, 3 }, requests[0]);
        Assert.Equal(new[] { 2, 3 }, requests[1]);
        Assert.Equal(new[] { 2, 3 }, requests[2]);
        Assert.Null(result[1].PendingStage);
        Assert.Null(result[2].PendingStage);
        Assert.Equal("initial", result[3].PendingStage);
        Assert.True(pipeline.IsInvalid(pipeline.InitialTargets[1]));
        Assert.Null(await transport.GetBlockAsync(pipeline.InitialTargets[1], ct));
    }

    [Fact]
    public async Task ExhaustedModelsKeepEightyAnswersAndMarkOnlyTwentyForRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        var calls = 0;
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            calls++;
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            using var input = JsonDocument.Parse(payload.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var ids = input.RootElement.EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToArray();
            if (ids[0] > 80) return Response(HttpStatusCode.TooManyRequests);
            var content = JsonSerializer.Serialize(ids.Select(id => new { id, labels = new[] { "en" } }));
            return Response(HttpStatusCode.OK, JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }));
        }));
        var monitor = new Mock<Microsoft.Extensions.Options.IOptionsMonitor<LlmOptions>>();
        monitor.Setup(x => x.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions());
        var store = new LlmConfigStore(Microsoft.Extensions.Options.Options.Create(new LlmOptions
            { Endpoint = "https://test.example/v1", Model = "a" }), monitor.Object);
        var clock = new TestClock();
        var pipeline = new LabelingPipeline(new LlmTransport(http, clock, NullLogger<LlmTransport>.Instance),
            store, NullLogger<LabelingPipeline>.Instance);
        var result = await pipeline.SuggestAsync(Enumerable.Range(1, 100).Select(i => (i, "alpha")),
            new Dictionary<string, LearnedWordRole>(), ct);
        Assert.Equal(100, result.Count);
        Assert.All(result.Where(x => x.Key <= 80), x => Assert.Null(x.Value.PendingStage));
        Assert.All(result.Where(x => x.Key > 80), x => Assert.Equal("initial", x.Value.PendingStage));
        Assert.Equal(11, calls); // Five batches with a second pass, then one blocked batch.
        Assert.Equal(clock.Now.AddMinutes(5), await pipeline.BlockedUntilAsync("initial", clock.Now, ct));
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
