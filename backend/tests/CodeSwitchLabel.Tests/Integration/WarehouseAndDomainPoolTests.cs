using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class WarehouseAndDomainPoolTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task DomainFreePool_SeparatesFreeContributionAndMigratedFreeBatchFromTaskPool()
    {
        var ct = TestContext.Current.CancellationToken;
        var freeService = Services.GetRequiredService<IFreeBatchService>();
        var uid = Guid.NewGuid().ToString("N")[..8];

        var contributionTask = new WorkTask
        {
            TaskType = TaskType.Contribution,
            Domain = "ItTechnology",
            Description = $"Task dong gop {uid}",
            TargetQty = 5,
            Deadline = DateTimeOffset.UtcNow.AddDays(5),
            CreatedBy = AdminUserId
        };
        Db.WorkTasks.Add(contributionTask);
        await Db.SaveChangesAsync(ct);

        var freeScript = await CreateValidatedScriptAsync(
            $"[vi]Câu tự do [en]code {uid}",
            $"[vi]Câu tự do mã {uid}",
            "ItTechnology",
            AdminUserId,
            enWordCount: 1);

        var taskScript = await CreateValidatedScriptAsync(
            $"[vi]Câu theo task [en]build {uid}",
            $"[vi]Câu theo task dựng {uid}",
            "ItTechnology",
            AdminUserId,
            enWordCount: 1);
        taskScript.ContributionTaskId = contributionTask.TaskId;

        var migratedScript = await CreateValidatedScriptAsync(
            $"[vi]Câu di trú [en]batch {uid}",
            $"[vi]Câu di trú lô {uid}",
            "ItTechnology",
            AdminUserId,
            enWordCount: 1);
        var legacyBatch = new FreeBatch
        {
            Name = $"Legacy {uid}",
            Domain = "ItTechnology",
            CreatedBy = AdminUserId,
            MigratedAt = DateTimeOffset.UtcNow
        };
        Db.FreeBatches.Add(legacyBatch);
        await Db.SaveChangesAsync(ct);
        Db.FreeBatchScripts.Add(new FreeBatchScript
        {
            FreeBatchId = legacyBatch.FreeBatchId,
            ScriptId = migratedScript.ScriptId
        });
        await Db.SaveChangesAsync(ct);

        var domainScripts = await freeService.GetDomainPoolScriptsAsync(
            "ItTechnology", new PageRequest { Page = 1, PageSize = 100 }, ct);
        var taskPools = await freeService.GetTaskPoolsAsync(AdminUserId, isAdmin: true, ct);
        var taskPoolScripts = await freeService.GetTaskPoolScriptsAsync(
            contributionTask.TaskId, new PageRequest { Page = 1, PageSize = 100 }, ct);

        Assert.Contains(domainScripts.Items, s => s.ScriptId == freeScript.ScriptId);
        Assert.Contains(domainScripts.Items, s => s.ScriptId == migratedScript.ScriptId);
        Assert.DoesNotContain(domainScripts.Items, s => s.ScriptId == taskScript.ScriptId);

        Assert.Contains(taskPools, p => p.TaskId == contributionTask.TaskId);
        Assert.Contains(taskPoolScripts.Items, s => s.ScriptId == taskScript.ScriptId);
    }
}
