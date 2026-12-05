using System.Text;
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
        var before = (await Waves.GetAsync(WaveId, TestContext.Current.CancellationToken))!.ImportedQty;

        await using var file = new MemoryStream(bytes);
        var job = await service.EnqueueAsync(file, "job.json", AdminUserId, null, "ItTechnology", WaveId, 7,
            TestContext.Current.CancellationToken);
        await CommitTestTransactionAsync();

        Assert.True(await service.ProcessNextAsync(TestContext.Current.CancellationToken));

        var completed = await service.GetAsync(job.JobId, AdminUserId, TestContext.Current.CancellationToken);
        var wave = await Waves.GetAsync(WaveId, TestContext.Current.CancellationToken);
        Assert.Equal("Completed", completed.Job.Status);
        Assert.Equal(before + 1, wave!.ImportedQty);
        Assert.Equal(7, wave.BufferQty);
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
