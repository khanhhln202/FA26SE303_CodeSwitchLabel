using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Api.BackgroundJobs;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class ExportJobTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task ReportIsDeduplicatedIsolatedAndDownloadable()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = fixture.CreateClientWithAuth(await fixture.GetAdminTokenAsync());
        using var speaker = fixture.CreateClientWithAuth(await fixture.GetSpeakerTokenAsync());
        const string path = "/api/admin/jobs";
        Assert.Equal(HttpStatusCode.Forbidden, (await speaker.GetAsync(path + "?kind=report", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(path, new { kind = "dataset" }, ct)).StatusCode);
        async Task<long> Submit()
        {
            var response = await admin.PostAsJsonAsync(path, new { kind = "report" }, ct);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetInt64();
        }
        var id = await Submit();
        Assert.Equal(id, await Submit());
        var url = $"{path}/{id}/download";
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(url, ct)).StatusCode);

        await using var scope = fixture.ApiServices.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<CodeSwitchLabelDbContext>();
        Assert.False(await db.ScriptImportJobs.AnyAsync(x => x.JobId == id, ct));
        using var worker = new ExportWorker(services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<ILogger<ExportWorker>>());
        // A live replica holds the slot. Another poller cannot reset or run its job.
        await using (var owner = fixture.ApiServices.CreateAsyncScope())
        {
            var other = owner.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
            await using var tx = await other.Database.BeginTransactionAsync(ct);
            await other.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(431509, 4)", ct);
            Assert.False(await worker.ProcessAsync(services, "report", 4, ct));
        }
        var oldClaim = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE background_job SET status = 'Processing', claim_id = {oldClaim}, attempts = 1
            WHERE job_id = {id}
            """, ct);
        Assert.True(await worker.ProcessAsync(services, "report", 4, ct));
        Assert.Equal(0, await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE background_job SET error = 'late' WHERE job_id = {id} AND claim_id = {oldClaim}
            """, ct));
        Assert.False(await worker.ProcessAsync(services, "report", 4, ct));
        var rows = await admin.GetFromJsonAsync<JsonElement>(path + "?kind=report", ct);
        Assert.Equal("Completed", rows[0].GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await speaker.GetAsync(url, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url, ct)).StatusCode);
    }
}
