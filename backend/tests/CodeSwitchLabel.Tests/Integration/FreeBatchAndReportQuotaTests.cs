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
    public async Task AdminMergesCompletedWaveAndFreeBatch_KeepingOnlyReadyScriptsAndSourceLinks()
    {
        var ct = TestContext.Current.CancellationToken;
        var wave = await CreateWaveAsync(
            $"Completed wave {Guid.NewGuid():N}", 2000, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today.AddDays(1)), AdminUserId, WaveStatus.Completed);
        var waveReady = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]wave_ready {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu wave sẵn sàng {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        waveReady.WaveId = wave.WaveId;
        var waveRecorded = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]wave_recorded {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu wave đã thu {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        waveRecorded.WaveId = wave.WaveId;
        await Db.SaveChangesAsync(ct);
        await CreateRecordingAsync(waveRecorded.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        var batchScript = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]batch_ready {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu lô sẵn sàng {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var service = Services.GetRequiredService<IFreeBatchService>();
        var sourceBatch = await service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Wave merge source", ScriptIds = [batchScript.ScriptId] },
            AdminUserId, ct);

        var merged = await service.MergeAsync(new MergeFreeBatchesRequest
        {
            Name = "Wave and batch",
            BatchIds = [sourceBatch.FreeBatchId],
            WaveIds = [wave.WaveId],
            Domain = "ItTechnology"
        }, AdminUserId, ct);

        Assert.Equal(2, merged.ScriptCount);
        Assert.Contains(merged.Scripts!, s => s.ScriptId == waveReady.ScriptId && s.IsAvailable);
        Assert.Contains(merged.Scripts!, s => s.ScriptId == batchScript.ScriptId && s.IsAvailable);
        Assert.DoesNotContain(merged.Scripts!, s => s.ScriptId == waveRecorded.ScriptId);
        Assert.Equal([sourceBatch.FreeBatchId], merged.SourceFreeBatchIds);
        Assert.Equal([wave.WaveId], merged.SourceWaveIds);
        Assert.Empty((await service.GetAsync(sourceBatch.FreeBatchId, ct)).Scripts!);
    }

    [Fact]
    public async Task MergeRejectsIncompleteOrWrongDomainWaves()
    {
        var ct = TestContext.Current.CancellationToken;
        var incompleteWave = await CreateWaveAsync(
            $"Incomplete wave {Guid.NewGuid():N}", 2000, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today.AddDays(1)), AdminUserId, WaveStatus.Open);
        var itScript = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]incomplete {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu chưa hoàn thành {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        itScript.WaveId = incompleteWave.WaveId;
        await Db.SaveChangesAsync(ct);

        var educationWave = await CreateWaveAsync(
            $"Education wave {Guid.NewGuid():N}", 2000, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today.AddDays(1)), AdminUserId, WaveStatus.Completed);
        educationWave.Domain = "Education";
        await Db.SaveChangesAsync(ct);
        var educationScript = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]education {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu giáo dục {Guid.NewGuid():N}.", "Education", SpeakerUserId);
        var service = Services.GetRequiredService<IFreeBatchService>();
        var educationBatch = await service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Education source", ScriptIds = [educationScript.ScriptId] },
            AdminUserId, ct);
        var completedItWave = await CreateWaveAsync(
            $"Wrong-domain wave {Guid.NewGuid():N}", 2000, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today.AddDays(1)), AdminUserId, WaveStatus.Completed);

        await Assert.ThrowsAsync<UnprocessableException>(() => service.MergeAsync(
            new MergeFreeBatchesRequest
            {
                Name = "Incomplete",
                BatchIds = [educationBatch.FreeBatchId],
                WaveIds = [incompleteWave.WaveId],
                Domain = "Education"
            }, AdminUserId, ct));
        await Assert.ThrowsAsync<UnprocessableException>(() => service.MergeAsync(
            new MergeFreeBatchesRequest
            {
                Name = "Wrong topic",
                BatchIds = [educationBatch.FreeBatchId],
                WaveIds = [completedItWave.WaveId],
                Domain = "Education"
            }, AdminUserId, ct));
    }

    [Fact]
    public async Task ContributionPoolReturnsOnlyAcceptedFreeUnrecordedOutsideTaskByDomain()
    {
        var ct = TestContext.Current.CancellationToken;
        var ready = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]pool_ready {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu tự do {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var pending = await CreateScriptAsync(
            $"[vi]Tôi [en]pool_pending {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu chờ duyệt {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var tasked = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]pool_task {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu trong task {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var contributionTask = await CreateTaskAsync(WaveId, TaskType.Contribution, 1, ManagerUserId);
        tasked.ContributionTaskId = contributionTask.TaskId;
        var recorded = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]pool_recorded {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu đã thu {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        await Db.SaveChangesAsync(ct);
        await CreateRecordingAsync(recorded.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        var batched = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]pool_batched {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu đã vào lô {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var service = Services.GetRequiredService<IFreeBatchService>();
        await service.CreateAsync(
            new CreateFreeBatchRequest { Name = "Already batched", ScriptIds = [batched.ScriptId] },
            AdminUserId, ct);
        var otherDomain = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]pool_other {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu chủ đề khác {Guid.NewGuid():N}.", "Education", SpeakerUserId);

        var page = await service.GetContributionPoolAsync(
            new ContributionPoolQuery { Domain = "ItTechnology", PageSize = 100 }, ct);

        Assert.Contains(page.Items, s => s.ScriptId == ready.ScriptId);
        Assert.DoesNotContain(page.Items, s => s.ScriptId == pending.ScriptId);
        Assert.DoesNotContain(page.Items, s => s.ScriptId == tasked.ScriptId);
        Assert.DoesNotContain(page.Items, s => s.ScriptId == recorded.ScriptId);
        // FreeBatch scripts are migrated into the Domain free pool rather than hidden from it.
        Assert.Contains(page.Items, s => s.ScriptId == batched.ScriptId);
        Assert.DoesNotContain(page.Items, s => s.ScriptId == otherDomain.ScriptId);
    }

    [Fact]
    public async Task CorrectedReportBeforeFirstTake_ReturnsToSameSpeaker()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreateValidatedScriptAsync("[vi]Tôi [en]accept [vi]câu.",
            "[vi]Tôi chấp nhận câu.", "ItTechnology", AdminUserId);
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        await TaskService.AddItemsAsync(task.TaskId, new AddTaskItemsRequest { Ids = [script.ScriptId] }, ct, ManagerUserId);
        await TaskService.AssignAsync(task.TaskId, [SpeakerUserId], ct, ManagerUserId);
        var report = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId,
            new CreateProposalRequest { Kind = ProposalKind.Report, ErrorReasonCode = "spelling", TaskId = task.TaskId }, ct);
        await ProposalService.ResolveAsync(report.ProposalId, ReviewerUserId, new ResolveProposalRequest
        {
            Decision = ProposalDecision.Accepted,
            ReviewTaskId = await CreateAssignedReviewTaskAsync(),
            AppliedCsContent = "[vi]Tôi [en]accept [vi]câu mới.",
            AppliedViContent = "[vi]Tôi chấp nhận câu mới.",
            AppliedAlignment = [new AlignmentItem { Source = "accept", Target = "chấp nhận" }]
        }, ct);
        var item = await Db.TaskScripts.AsNoTracking().SingleAsync(x => x.TaskId == task.TaskId, ct);
        Assert.Equal(SpeakerUserId, item.AssigneeUserId);
        Assert.Equal(TaskScriptStatus.Pending, item.Status);
        Assert.Equal(0, (await Tasks.GetRowAsync(task.TaskId, ct))!.Done);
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
            Comment = "not a reportable issue",
            ReviewTaskId = await CreateAssignedReviewTaskAsync(targetQty: 1)
        };
        await ProposalService.ResolveAsync(proposalId, ReviewerUserId, decision, ct);
        var reviewTask = await Db.WorkTasks.SingleAsync(x => x.TaskId == decision.ReviewTaskId, ct);
        Assert.Equal(WorkTaskStatus.Completed, reviewTask.Status);
        Assert.Equal(AssignmentStatus.Completed,
            (await Db.TaskAssignments.SingleAsync(x => x.TaskId == reviewTask.TaskId, ct)).AssignmentStatus);
        Assert.Equal(1, (await Tasks.GetRowAsync(reviewTask.TaskId, ct))!.Done);
        Assert.Equal(ReviewerUserId, (await Db.ScriptProposals
            .SingleAsync(x => x.ProposalId == proposalId, ct)).DecidedBy);

        var stats = Services.GetRequiredService<IStatisticsService>();
        Assert.Equal(1, (await stats.GetReviewerQualityAsync(ct))
            .Single(x => x.UserId == ReviewerUserId).ReportsProcessed);

        await Assert.ThrowsAsync<ConflictException>(() =>
            ProposalService.ResolveAsync(proposalId, ReviewerUserId, decision, ct));
        Assert.Equal(1, (await stats.GetReviewerQualityAsync(ct))
            .Single(x => x.UserId == ReviewerUserId).ReportsProcessed);
        // Report bị từ chối trả câu về gói: việc của task mở lại, không còn tính là xong.
        Assert.Equal(0, (await Tasks.GetRowAsync(task.TaskId, ct))!.Done);
        Assert.Equal(WorkTaskStatus.InProgress,
            (await Db.WorkTasks.SingleAsync(x => x.TaskId == task.TaskId, ct)).Status);
        Assert.Equal(AssignmentStatus.Active,
            (await Db.TaskAssignments.SingleAsync(x => x.TaskId == task.TaskId, ct)).AssignmentStatus);
        Assert.Equal(TaskScriptStatus.Pending, (await Db.TaskScripts
            .SingleAsync(x => x.TaskId == task.TaskId, ct)).Status);
    }

    [Fact]
    public async Task ReviewerReportResolutionRequiresAssignedReviewTask_AndCreditsEveryFinalOutcome()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewTaskId = await CreateAssignedReviewTaskAsync(targetQty: 3);
        var missingTaskScript = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]missing_task {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu thiếu task {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var missingTaskProposal = await ProposalService.CreateAsync(
            missingTaskScript.ScriptId, SpeakerUserId,
            new CreateProposalRequest { Kind = ProposalKind.Report, ErrorReasonCode = "spelling" }, ct);
        await Assert.ThrowsAsync<UnprocessableException>(() => ProposalService.ResolveAsync(
            missingTaskProposal.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Rejected,
                Comment = "Required task omitted"
            }, ct));

        var otherReviewer = await CreateUserAsync(
            $"other-reviewer-{Guid.NewGuid():N}@test.local", RoleName.Reviewer);
        var notAssignedTaskId = await CreateAssignedReviewTaskAsync(otherReviewer.UserId);
        await Assert.ThrowsAsync<ForbiddenException>(() => ProposalService.ResolveAsync(
            missingTaskProposal.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Rejected,
                Comment = "Not my task",
                ReviewTaskId = notAssignedTaskId
            }, ct));
        Assert.Equal(0, (await Tasks.GetRowAsync(reviewTaskId, ct))!.Done);

        var rejectedScript = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]reject {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu từ chối {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var acceptedScript = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]accept [vi]câu {Guid.NewGuid():N}.",
            $"[vi]Tôi chấp nhận câu {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var deletedScript = await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]delete {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Câu loại bỏ {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        var rejected = await ProposalService.CreateAsync(rejectedScript.ScriptId, SpeakerUserId,
            new CreateProposalRequest { Kind = ProposalKind.Report, ErrorReasonCode = "spelling" }, ct);
        var accepted = await ProposalService.CreateAsync(acceptedScript.ScriptId, SpeakerUserId,
            new CreateProposalRequest { Kind = ProposalKind.Report, ErrorReasonCode = "spelling" }, ct);
        var deleted = await ProposalService.CreateAsync(deletedScript.ScriptId, SpeakerUserId,
            new CreateProposalRequest { Kind = ProposalKind.Report, ErrorReasonCode = "spelling" }, ct);

        await ProposalService.ResolveAsync(rejected.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Rejected,
                Comment = "Keep the original",
                ReviewTaskId = reviewTaskId
            }, ct);
        await ProposalService.ResolveAsync(accepted.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Accepted,
                ReviewTaskId = reviewTaskId,
                AppliedCsContent = "[vi]Tôi [en]accept [vi]câu mới.",
                AppliedViContent = "[vi]Tôi chấp nhận câu mới.",
                AppliedAlignment = [new AlignmentItem { Source = "accept", Target = "chấp nhận" }]
            }, ct);
        await ProposalService.ResolveAsync(deleted.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Deleted,
                ReviewTaskId = reviewTaskId
            }, ct);

        Assert.Equal(3, (await Tasks.GetRowAsync(reviewTaskId, ct))!.Done);
        Assert.Equal(3, (await Tasks.GetAssigneeDoneAsync(reviewTaskId, TaskType.Review, ct))
            .GetValueOrDefault(ReviewerUserId));
        Assert.All(await Db.ScriptProposals.AsNoTracking()
            .Where(p => p.ProposalId == rejected.ProposalId ||
                        p.ProposalId == accepted.ProposalId ||
                        p.ProposalId == deleted.ProposalId)
            .ToListAsync(ct), p => Assert.Equal(reviewTaskId, p.ReviewTaskId));

        await Assert.ThrowsAsync<ConflictException>(() => ProposalService.ResolveAsync(
            accepted.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Accepted,
                ReviewTaskId = reviewTaskId,
                AppliedCsContent = "[vi]Tôi [en]accept [vi]câu mới.",
                AppliedViContent = "[vi]Tôi chấp nhận câu mới.",
                AppliedAlignment = [new AlignmentItem { Source = "accept", Target = "chấp nhận" }]
            }, ct));
        Assert.Equal(3, (await Tasks.GetRowAsync(reviewTaskId, ct))!.Done);
    }
}
