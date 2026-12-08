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
            contributionTask.TaskId, new PageRequest { Page = 1, PageSize = 100 }, AdminUserId, isAdmin: true, ct);

        Assert.Contains(domainScripts.Items, s => s.ScriptId == freeScript.ScriptId);
        Assert.Contains(domainScripts.Items, s => s.ScriptId == migratedScript.ScriptId);
        Assert.DoesNotContain(domainScripts.Items, s => s.ScriptId == taskScript.ScriptId);

        Assert.Contains(taskPools, p => p.TaskId == contributionTask.TaskId);
        Assert.Contains(taskPoolScripts.Items, s => s.ScriptId == taskScript.ScriptId);
    }

    [Fact]
    public async Task RecordingTask_CanPullFromFreeDomainPoolOrTaskPool_Separately()
    {
        var ct = TestContext.Current.CancellationToken;
        var taskService = Services.GetRequiredService<ITaskService>();
        var scriptService = Services.GetRequiredService<IScriptService>();
        var freeService = Services.GetRequiredService<IFreeBatchService>();
        var queue = Services.GetRequiredService<IScriptQueueService>();
        var uid = Guid.NewGuid().ToString("N")[..8];

        var contributionTask = new WorkTask
        {
            TaskType = TaskType.Contribution,
            Domain = "Education",
            Description = $"Task dong gop {uid}",
            TargetQty = 5,
            Deadline = DateTimeOffset.UtcNow.AddDays(5),
            CreatedBy = AdminUserId
        };
        Db.WorkTasks.Add(contributionTask);
        await Db.SaveChangesAsync(ct);

        var freeScript = await CreateValidatedScriptAsync(
            $"[vi]Câu tự do [en]quiz {uid}",
            $"[vi]Câu tự do đố {uid}",
            "Education",
            AdminUserId,
            enWordCount: 1);

        var toDeactivate = await CreateValidatedScriptAsync(
            $"[vi]Câu lỗi [en]error {uid}",
            $"[vi]Câu lỗi bỏ {uid}",
            "Education",
            AdminUserId,
            enWordCount: 1);

        var taskScript = await CreateValidatedScriptAsync(
            $"[vi]Câu theo task [en]exam {uid}",
            $"[vi]Câu theo task thi {uid}",
            "Education",
            AdminUserId,
            enWordCount: 1);
        taskScript.ContributionTaskId = contributionTask.TaskId;
        await Db.SaveChangesAsync(ct);

        // Xóa bỏ câu lỗi -> tự động loại khỏi kho tự do
        await scriptService.DeactivateAsync(toDeactivate.ScriptId, ct);
        var eduPoolScripts = await freeService.GetDomainPoolScriptsAsync(
            "Education", new PageRequest { Page = 1, PageSize = 100 }, ct);
        Assert.DoesNotContain(eduPoolScripts.Items, s => s.ScriptId == toDeactivate.ScriptId);

        // Tạo task ghi âm từ Kho tự do theo Domain
        var freeTask = await taskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Recording,
            Domain = "Education",
            Description = $"Ghi âm tự do {uid}",
            TargetQty = 1,
            FreePoolOnly = true,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(3)
        }, AdminUserId, isAdmin: true, ct);

        Assert.Equal("Education", freeTask.Summary.Domain);
        var freeTaskScriptIds = Db.TaskScripts
            .Where(ts => ts.TaskId == freeTask.Summary.TaskId)
            .Select(ts => ts.ScriptId)
            .ToList();
        Assert.Single(freeTaskScriptIds);
        var pickedFreeScript = await Db.Scripts.FindAsync([freeTaskScriptIds[0]], ct);
        Assert.NotNull(pickedFreeScript);
        Assert.Null(pickedFreeScript!.WaveId);
        Assert.Null(pickedFreeScript.ImportBatchId);
        Assert.Null(pickedFreeScript.ContributionTaskId);
        Assert.DoesNotContain(toDeactivate.ScriptId, freeTaskScriptIds);
        Assert.DoesNotContain(taskScript.ScriptId, freeTaskScriptIds);

        // Tạo task ghi âm từ Kho đóng góp theo Task
        var contribRecordingTask = await taskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Recording,
            Domain = "Education",
            Description = $"Ghi âm từ task {uid}",
            TargetQty = 1,
            SourceContributionTaskId = contributionTask.TaskId,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(3)
        }, AdminUserId, isAdmin: true, ct);

        var contribScriptIds = Db.TaskScripts
            .Where(ts => ts.TaskId == contribRecordingTask.Summary.TaskId)
            .Select(ts => ts.ScriptId)
            .ToList();
        Assert.Single(contribScriptIds);
        Assert.Equal(taskScript.ScriptId, contribScriptIds[0]);
    }

    [Fact]
    public async Task ApprovedContributionTaskScripts_GoIntoWave_AndFreeContributionGoesIntoDomainPool()
    {
        var ct = TestContext.Current.CancellationToken;
        var taskService = Services.GetRequiredService<ITaskService>();
        var scriptService = Services.GetRequiredService<IScriptService>();
        var freeService = Services.GetRequiredService<IFreeBatchService>();
        var queue = Services.GetRequiredService<IScriptQueueService>();
        var uid = Guid.NewGuid().ToString("N")[..8];

        // 1. Task đóng góp gắn sẵn WaveId -> câu duyệt xong vào đúng Wave đó
        var targetWave = new Wave
        {
            WaveName = $"Kho sẵn {uid}",
            Domain = "Education",
            TargetQty = 0,
            BufferQty = 0,
            Status = WaveStatus.Open,
            CreatedBy = AdminUserId,
            AssignedTo = ManagerUserId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Db.Waves.Add(targetWave);
        await Db.SaveChangesAsync(ct);

        var contribInWave = await taskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = targetWave.WaveId,
            TaskType = TaskType.Contribution,
            Domain = "Education",
            Description = $"Đóng góp vào kho sẵn {uid}",
            TargetQty = 2,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(5),
            ManagerId = ManagerUserId
        }, AdminUserId, isAdmin: true, ct);

        await taskService.SetAssignmentsAsync(contribInWave.Summary.TaskId, new SetTaskAssignmentsRequest
        {
            Assignments = [new AssignmentQuotaRequest { UserId = SpeakerUserId, TargetQty = 2 }]
        }, ct);

        var reviewTask1 = await taskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = targetWave.WaveId,
            TaskType = TaskType.Review,
            Domain = "Education",
            ContributionTaskId = contribInWave.Summary.TaskId,
            Description = $"Duyệt đóng góp {uid} 1",
            TargetQty = 2,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(5),
            ManagerId = ManagerUserId
        }, AdminUserId, isAdmin: true, ct);
        await taskService.SetAssignmentsAsync(reviewTask1.Summary.TaskId, new SetTaskAssignmentsRequest
        {
            Assignments = [new AssignmentQuotaRequest { UserId = ReviewerUserId, TargetQty = 2 }]
        }, ct);

        var s1 = await scriptService.ContributeAsync(new CreateScriptRequest
        {
            CsRaw = $"Học bài lesson {uid} một",
            ViRaw = $"Học bài học {uid} một",
            Domain = "Education",
            TaskId = contribInWave.Summary.TaskId
        }, SpeakerUserId, ct);

        await queue.ClaimNextForTextReviewAsync(ReviewerUserId, reviewTask1.Summary.TaskId, ct);
        await scriptService.ReviewAsync(s1.ScriptId, ReviewerUserId,
            new ReviewScriptRequest { Action = ScriptReviewAction.Accepted }, ct);

        var dbS1 = await Db.Scripts.FindAsync([s1.ScriptId], ct);
        Assert.NotNull(dbS1);
        Assert.Equal(targetWave.WaveId, dbS1!.WaveId);

        // 2. Task đóng góp không gắn WaveId -> câu duyệt xong vào Kho tự do theo Domain (WaveId == null)
        var contribNoWave = await taskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = null,
            TaskType = TaskType.Contribution,
            Domain = "ItTechnology",
            Description = $"Đóng góp vào kho tự do {uid}",
            TargetQty = 2,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(5),
            ManagerId = ManagerUserId
        }, AdminUserId, isAdmin: true, ct);

        await taskService.SetAssignmentsAsync(contribNoWave.Summary.TaskId, new SetTaskAssignmentsRequest
        {
            Assignments = [new AssignmentQuotaRequest { UserId = SpeakerUserId, TargetQty = 2 }]
        }, ct);

        var reviewTask2 = await taskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Review,
            Domain = "ItTechnology",
            ContributionTaskId = contribNoWave.Summary.TaskId,
            Description = $"Duyệt đóng góp {uid} 2",
            TargetQty = 2,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(5),
            ManagerId = ManagerUserId
        }, AdminUserId, isAdmin: true, ct);
        await taskService.SetAssignmentsAsync(reviewTask2.Summary.TaskId, new SetTaskAssignmentsRequest
        {
            Assignments = [new AssignmentQuotaRequest { UserId = ReviewerUserId, TargetQty = 2 }]
        }, ct);

        var s2 = await scriptService.ContributeAsync(new CreateScriptRequest
        {
            CsRaw = $"Viết code {uid} hai",
            ViRaw = $"Viết mã {uid} hai",
            Domain = "ItTechnology",
            TaskId = contribNoWave.Summary.TaskId
        }, SpeakerUserId, ct);

        await queue.ClaimNextForTextReviewAsync(ReviewerUserId, reviewTask2.Summary.TaskId, ct);
        await scriptService.ReviewAsync(s2.ScriptId, ReviewerUserId,
            new ReviewScriptRequest { Action = ScriptReviewAction.Accepted }, ct);

        var dbS2 = await Db.Scripts.FindAsync([s2.ScriptId], ct);
        var updatedTask = await Db.WorkTasks.FindAsync([contribNoWave.Summary.TaskId], ct);
        Assert.Null(dbS2!.WaveId);
        Assert.Null(updatedTask!.WaveId);
        var itDomainPool = await freeService.GetDomainPoolScriptsAsync(
            "ItTechnology", new PageRequest { Page = 1, PageSize = 100 }, ct);
        Assert.DoesNotContain(itDomainPool.Items, x => x.ScriptId == s2.ScriptId);
        var contribPool = await freeService.GetTaskPoolScriptsAsync(
            contribNoWave.Summary.TaskId, new PageRequest { Page = 1, PageSize = 100 }, AdminUserId, isAdmin: true, ct);
        Assert.Contains(contribPool.Items, x => x.ScriptId == s2.ScriptId);

        // 3. Đóng góp tự do (không task) -> duyệt xong vào Kho tự do theo Domain, WaveId == null
        var freeContrib = await scriptService.ContributeAsync(new CreateScriptRequest
        {
            CsRaw = $"Đóng góp tự do note {uid} ba",
            ViRaw = $"Đóng góp tự do ghi chú {uid} ba",
            Domain = "Education",
            TaskId = null
        }, SpeakerUserId, ct);

        await queue.ClaimNextForTextReviewAsync(ReviewerUserId, null, ct);

        await scriptService.ReviewAsync(freeContrib.ScriptId, ReviewerUserId,
            new ReviewScriptRequest { Action = ScriptReviewAction.Accepted }, ct);

        var dbFree = await Db.Scripts.FindAsync([freeContrib.ScriptId], ct);
        Assert.Null(dbFree!.WaveId);
        var domainPool = await freeService.GetDomainPoolScriptsAsync(
            "Education", new PageRequest { Page = 1, PageSize = 100 }, ct);
        Assert.Contains(domainPool.Items, x => x.ScriptId == freeContrib.ScriptId);
    }
}
