using System.Text;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Tests.Infrastructure;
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
            Db, storage.Object, Services.GetRequiredService<IServiceScopeFactory>(), Waves,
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
}
