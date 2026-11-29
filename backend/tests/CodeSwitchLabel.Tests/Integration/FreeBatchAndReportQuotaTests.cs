using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class FreeBatchAndReportQuotaTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task AdminCreatesFreeBatch_KeepingOriginalScriptIdsAndProvenance()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]upload {Guid.NewGuid():N} [vi]tài liệu.",
            $"[vi]Tôi tải tài liệu {Guid.NewGuid():N}.",
            "ItTechnology", AdminUserId);
        var service = Services.GetRequiredService<IFreeBatchService>();

        var batch = await service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Ready scripts", ScriptIds = [script.ScriptId] },
            AdminUserId, ct);

        Assert.Equal(1, batch.ScriptCount);
        Assert.Equal(1, batch.AvailableCount);
        var item = Assert.Single(batch.Scripts!);
        Assert.Equal(script.ScriptId, item.ScriptId);
        Assert.Equal(script.CreatedBy, item.CreatedBy);
        Assert.Equal(script.ImportBatchId, item.ImportBatchId);
        Assert.True(item.IsAvailable);

        var listed = await service.ListAsync(ct);
        Assert.Contains(listed, x => x.FreeBatchId == batch.FreeBatchId && x.AvailableCount == 1);
        await Assert.ThrowsAsync<UnprocessableException>(() => service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Duplicate", ScriptIds = [item.ScriptId] },
            AdminUserId, ct));
        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            Domain = "ItTechnology",
            TargetQty = 1,
            Deadline = DateTimeOffset.UtcNow.AddDays(1),
            ScriptIds = [item.ScriptId]
        }, ManagerUserId, false, ct);
        Assert.Contains(task.Items, x => x.Id == script.ScriptId);

        var unused = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]unused {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Tôi có câu chưa dùng {Guid.NewGuid():N}.",
            "ItTechnology", AdminUserId);
        var completedTask = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        await TaskService.AddItemsAsync(completedTask.TaskId,
            new AddTaskItemsRequest { Ids = [unused.ScriptId] }, ct, ManagerUserId);
        var completedEntity = await Db.WorkTasks.SingleAsync(x => x.TaskId == completedTask.TaskId, ct);
        completedEntity.Status = WorkTaskStatus.Completed;
        await Db.SaveChangesAsync(ct);

        var completedPool = await service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Completed task leftovers", ScriptIds = [unused.ScriptId] },
            AdminUserId, ct);
        Assert.Equal(1, completedPool.AvailableCount);
    }

    [Fact]
    public async Task FreeBatchRejectsRecordedOrActivelyTaskedScripts()
    {
        var ct = TestContext.Current.CancellationToken;
        var recorded = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]recorded {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Tôi đã ghi câu {Guid.NewGuid():N}.",
            "ItTechnology", AdminUserId);
        await CreateRecordingAsync(recorded.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        var tasked = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]tasked {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Tôi có task câu {Guid.NewGuid():N}.",
            "ItTechnology", AdminUserId);
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        await TaskService.AddItemsAsync(task.TaskId,
            new AddTaskItemsRequest { Ids = [tasked.ScriptId] }, ct, ManagerUserId);

        var service = Services.GetRequiredService<IFreeBatchService>();
        await Assert.ThrowsAsync<UnprocessableException>(() => service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Invalid", ScriptIds = [recorded.ScriptId] },
            AdminUserId, ct));
        await Assert.ThrowsAsync<UnprocessableException>(() => service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Invalid", ScriptIds = [tasked.ScriptId] },
            AdminUserId, ct));
    }

    [Fact]
    public async Task AdminMergesFreeBatches_AndMergedScriptsRemainAvailableToTasks()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]merge_one {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu gộp một {Guid.NewGuid():N}.",
            "ItTechnology", AdminUserId);
        var second = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]merge_two {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu gộp hai {Guid.NewGuid():N}.",
            "ItTechnology", AdminUserId);
        var service = Services.GetRequiredService<IFreeBatchService>();

        var firstBatch = await service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Merge batch one", ScriptIds = [first.ScriptId] },
            AdminUserId, ct);
        var secondBatch = await service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Merge batch two", ScriptIds = [second.ScriptId] },
            AdminUserId, ct);

        var merged = await service.MergeAsync(
            new MergeFreeBatchesRequest
            {
                Name = "Merged batch",
                BatchIds = [firstBatch.FreeBatchId, secondBatch.FreeBatchId],
                Domain = "ItTechnology"
            },
            AdminUserId,
            ct);

        Assert.Equal(2, merged.ScriptCount);
        Assert.Equal(2, merged.AvailableCount);
        Assert.Equal(2, await Db.FreeBatchScripts.CountAsync(ct));

        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            Domain = "ItTechnology",
            TargetQty = 1,
            Deadline = DateTimeOffset.UtcNow.AddDays(1)
        }, ManagerUserId, false, ct);

        var addResult = await TaskService.AddItemsAsync(
            task.Summary.TaskId,
            new AddTaskItemsRequest { Ids = [first.ScriptId] },
            ct, ManagerUserId);
        Assert.Equal(1, addResult.Added);
        Assert.Contains(addResult.Task.Items, x => x.Id == first.ScriptId);
    }

    [Fact]
    public async Task SpeakerReportCreditsTaskOnce_AndReviewerRetryCannotRecount()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]report {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Tôi báo lỗi câu {Guid.NewGuid():N}.",
            "ItTechnology", AdminUserId);
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        await TaskService.AddItemsAsync(task.TaskId,
            new AddTaskItemsRequest { Ids = [script.ScriptId] }, ct, ManagerUserId);
        await TaskService.AssignAsync(task.TaskId, [SpeakerUserId], ct, ManagerUserId);
        var reason = await Db.ScriptErrorReasons.AsNoTracking().FirstAsync(x => x.IsActive, ct);

        var result = await ProposalService.CreateUnifiedAsync(new ContributeOrReportRequest(
            "report", null, null, null, null, null, script.ScriptId,
            reason.ReasonCode, "incorrect sentence"), SpeakerUserId, ct);

        Assert.Equal("report", result.Type);
        var item = await Db.TaskScripts.SingleAsync(x => x.TaskId == task.TaskId, ct);
        Assert.Equal(TaskScriptStatus.Reported, item.Status);
        var row = await Tasks.GetRowAsync(task.TaskId, ct);
        Assert.Equal(1, row!.Done);
        Assert.Equal(WorkTaskStatus.Completed, row.Status);
        Assert.Equal(AssignmentStatus.Completed,
            (await Db.TaskAssignments.SingleAsync(x => x.TaskId == task.TaskId, ct)).AssignmentStatus);
        Assert.True(await Tasks.HasSubmittedWorkAsync(task.TaskId, ct));

        await Assert.ThrowsAsync<ConflictException>(() => ProposalService.CreateUnifiedAsync(
            new ContributeOrReportRequest("report", null, null, null, null, null,
                script.ScriptId, reason.ReasonCode, "retry"), SpeakerUserId, ct));

        var proposalId = await Db.ScriptProposals.Where(x => x.ScriptId == script.ScriptId)
            .Select(x => x.ProposalId).SingleAsync(ct);
        var decision = new ResolveProposalRequest
        {
            Decision = ProposalDecision.Rejected,
            Comment = "not a reportable issue"
        };
        await ProposalService.ResolveAsync(proposalId, ReviewerUserId, decision, ct);
        var stats = Services.GetRequiredService<IStatisticsService>();
        Assert.Equal(1, (await stats.GetReviewerQualityAsync(ct))
            .Single(x => x.UserId == ReviewerUserId).ReportsProcessed);

        await Assert.ThrowsAsync<ConflictException>(() =>
            ProposalService.ResolveAsync(proposalId, ReviewerUserId, decision, ct));
        Assert.Equal(1, (await stats.GetReviewerQualityAsync(ct))
            .Single(x => x.UserId == ReviewerUserId).ReportsProcessed);
        Assert.Equal(1, (await Tasks.GetRowAsync(task.TaskId, ct))!.Done);
    }
}
