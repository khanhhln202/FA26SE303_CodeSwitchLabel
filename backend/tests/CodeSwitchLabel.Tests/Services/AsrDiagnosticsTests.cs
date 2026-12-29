using System.Net;
using System.Security.Claims;
using CodeSwitchLabel.Api.Controllers;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public class AsrDiagnosticsTests
{
    [Fact]
    public async Task OnlyAdminCanSeeSanitizedFallbackHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        var config = new AsrOptions
        {
            Endpoint = "https://openrouter.ai/private-path?token=private-query",
            ApiKey = "private-key", Model = "whisper",
            Fallback = new() { Endpoint = "http://asr:8000/v1", Model = "local" }
        };
        var diagnostics = new AsrDiagnostics(Options.Create(config), TimeProvider.System);
        using var http = new HttpClient(new Handler());
        WhisperAsrClient Client(AsrOptions o) => new(http, o, NullLogger<WhisperAsrClient>.Instance);
        var client = new FallbackAsrClient(Client(config), Client(config.Fallback),
            NullLogger<FallbackAsrClient>.Instance, diagnostics);

        await client.TranscribeAsync([1], "private-file.wav", ct);
        var snapshot = diagnostics.Snapshot();
        Assert.True(snapshot.Primary.KeyPresent);
        Assert.Equal("asr", snapshot.Fallback?.Host);
        var run = Assert.Single(snapshot.Recent);
        Assert.Equal("http_402", run.FallbackReason);
        Assert.Equal("fallback", run.Route);
        Assert.Null(run.Failure);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(diagnostics);
        builder.Services.AddAuthentication("Cookies").AddCookie();
        builder.Services.AddControllers().AddApplicationPart(typeof(AsrDiagnosticsController).Assembly);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("TestRole", out var role))
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.Role, role.ToString())], "test"));
            await next();
        });
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync(ct);
        using var api = app.GetTestClient();
        const string url = "/api/admin/asr/diagnostics";
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync(url, ct)).StatusCode);
        api.DefaultRequestHeaders.Add("TestRole", "TaskManager");
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync(url, ct)).StatusCode);
        api.DefaultRequestHeaders.Remove("TestRole");
        api.DefaultRequestHeaders.Add("TestRole", "Admin");
        var json = await api.GetStringAsync(url, ct);
        Assert.Contains("http_402", json);
        Assert.DoesNotContain("private-", json);
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(request.RequestUri!.Host == "openrouter.ai"
                ? new HttpResponseMessage(HttpStatusCode.PaymentRequired) { Content = new StringContent("private-body") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"text":"private-text"}""") });
    }
}
