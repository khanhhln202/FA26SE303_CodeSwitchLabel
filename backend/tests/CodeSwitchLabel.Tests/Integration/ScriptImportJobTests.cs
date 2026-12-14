using System.Text;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class ScriptImportJobTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task ImportJob_IsDurableAndVisibleOnlyToItsAdmin()
    {
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var service = new ScriptImportJobService(
            Db, storage.Object, Services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, Mock.Of<ILogger<ScriptImportJobService>>());

        await using var file = new MemoryStream(Encoding.UTF8.GetBytes("[]"));
        var job = await service.EnqueueAsync(file, "input.json", AdminUserId, null, null, null, null,
            TestContext.Current.CancellationToken);

        Assert.Equal("Queued", job.Status);
        Assert.Single(await service.ListAsync(AdminUserId, TestContext.Current.CancellationToken));
        Assert.Empty(await service.ListAsync(SpeakerUserId, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.GetAsync(job.JobId, SpeakerUserId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ImportJob_ProcessingCommitsWaveCountsWithImport()
    {
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var uid = Guid.NewGuid().ToString("N");
        var json = $$"""
            [{
              "id":"job-{{uid}}",
              "domain":"ItTechnology",
              "cs_transcript":"[vi]Em nên [en]scan [vi]tài liệu mã {{uid}} này.",
              "vi_equivalent":"[vi]Em nên quét tài liệu mã {{uid}} này.",
              "alignment":[{"source":"scan","source_lang":"en","target":"quét","target_lang":"vi","relation":"semantic_equivalent"}]
            }]
            """;
        var bytes = Encoding.UTF8.GetBytes(json);
        storage.Setup(x => x.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken _) => Task.FromResult<Stream>(new MemoryStream(bytes)));
        var service = new ScriptImportJobService(
            Db, storage.Object, Services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, Mock.Of<ILogger<ScriptImportJobService>>());
        var waveBefore = (await Waves.GetAsync(WaveId, TestContext.Current.CancellationToken))!;
        var importedBefore = waveBefore.ImportedQty;
        var bufferBefore = waveBefore.BufferQty;

        await using var file = new MemoryStream(bytes);
        var job = await service.EnqueueAsync(file, "job.json", AdminUserId, null, "ItTechnology", WaveId, 7,
            TestContext.Current.CancellationToken);
        await CommitTestTransactionAsync();

        try
        {
            Assert.True(await service.ProcessNextAsync(TestContext.Current.CancellationToken));

            var completed = await service.GetAsync(job.JobId, AdminUserId, TestContext.Current.CancellationToken);
            var wave = await Waves.GetAsync(WaveId, TestContext.Current.CancellationToken);
            Assert.Equal("Completed", completed.Job.Status);
            Assert.Equal(importedBefore + 1, wave!.ImportedQty);
            Assert.Equal(7, wave.BufferQty);

            var script = await Db.Scripts.AsNoTracking().SingleAsync(
                s => s.CsContent.Contains(uid), TestContext.Current.CancellationToken);
            Assert.Equal(ScriptStatus.Validated, script.Status);
            var review = Assert.Single(await Db.ScriptReviews.AsNoTracking()
                .Where(r => r.ScriptId == script.ScriptId).ToListAsync(TestContext.Current.CancellationToken));
            Assert.Equal(AdminUserId, review.UserId);
            Assert.Equal(ScriptReviewAction.Accepted, review.Action);
        }
        finally
        {
            Db.ChangeTracker.Clear();
            await using var cleanup = await Db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            var scriptIds = await Db.Scripts.Where(s => s.CsContent.Contains(uid))
                .Select(s => s.ScriptId).ToArrayAsync(TestContext.Current.CancellationToken);
            var batchIds = await Db.Scripts.Where(s => scriptIds.Contains(s.ScriptId) && s.ImportBatchId.HasValue)
                .Select(s => s.ImportBatchId!.Value).Distinct().ToArrayAsync(TestContext.Current.CancellationToken);
            await Db.ScriptReviews.Where(r => scriptIds.Contains(r.ScriptId)).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
            await Db.ScriptWords.Where(w => scriptIds.Contains(w.ScriptId)).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
            await Db.Scripts.Where(s => scriptIds.Contains(s.ScriptId)).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
            await Db.ImportBatches.Where(b => batchIds.Contains(b.BatchId)).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
            await Db.ScriptImportJobs.Where(j => j.JobId == job.JobId).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
            await Db.Waves.Where(w => w.WaveId == WaveId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(w => w.ImportedQty, importedBefore)
                    .SetProperty(w => w.BufferQty, bufferBefore), TestContext.Current.CancellationToken);
            await cleanup.CommitAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ImportJob_FailedPayloadDeletionKeepsKeyForRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), ct))
            .Returns(Task.CompletedTask);
        storage.SetupSequence(x => x.DeleteAsync(It.IsAny<string>(), ct))
            .ThrowsAsync(new IOException("Storage temporarily unavailable"))
            .Returns(Task.CompletedTask);
        var clock = new Mock<TimeProvider>();
        var now = DateTimeOffset.UtcNow;
        clock.Setup(x => x.GetUtcNow()).Returns(() => now);
        var service = new ScriptImportJobService(Db, storage.Object,
            Services.GetRequiredService<IServiceScopeFactory>(), clock.Object, Mock.Of<ILogger<ScriptImportJobService>>());

        await using var file = new MemoryStream(Encoding.UTF8.GetBytes("[]"));
        var job = await service.EnqueueAsync(file, "input.json", AdminUserId, null, null, null, null, ct);
        await Db.ScriptImportJobs.Where(x => x.JobId == job.JobId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "Completed"), ct);
        Db.ChangeTracker.Clear();

        now = now.AddMinutes(2);
        await service.RetryPayloadCleanupAsync(ct);
        var key = await Db.ScriptImportJobs.Where(x => x.JobId == job.JobId).Select(x => x.FileKey).SingleAsync(ct);
        Assert.NotEmpty(key);

        now = now.AddMinutes(2);
        await service.RetryPayloadCleanupAsync(ct);
        Assert.Empty(await Db.ScriptImportJobs.Where(x => x.JobId == job.JobId).Select(x => x.FileKey).SingleAsync(ct));
        storage.Verify(x => x.DeleteAsync(key, ct), Times.Exactly(2));
    }

    [Fact]
    public async Task ImportJob_RecoveryRequeuesInterruptedWork()
    {
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var service = new ScriptImportJobService(
            Db, storage.Object, Services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, Mock.Of<ILogger<ScriptImportJobService>>());
        await using var file = new MemoryStream(Encoding.UTF8.GetBytes("[]"));
        var job = await service.EnqueueAsync(file, "input.json", AdminUserId, null, null, null, null,
            TestContext.Current.CancellationToken);
        await Db.ScriptImportJobs.Where(x => x.JobId == job.JobId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "Processing"), TestContext.Current.CancellationToken);

        await service.RecoverInterruptedAsync(TestContext.Current.CancellationToken);

        var recovered = await service.GetAsync(job.JobId, AdminUserId, TestContext.Current.CancellationToken);
        Assert.Equal("Queued", recovered.Job.Status);
    }
}
