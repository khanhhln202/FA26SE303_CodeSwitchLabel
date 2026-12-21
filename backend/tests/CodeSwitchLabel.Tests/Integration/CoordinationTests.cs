using CodeSwitchLabel.Api.BackgroundJobs;
using Npgsql;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public class CoordinationTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    readonly string connectionString = fixture.ConnectionString;
    CoordinationService Service => Scope.ServiceProvider.GetRequiredService<CoordinationService>();
    [Fact]
    public async Task ReportIsIdempotentAndMissingItemCanBeReplenished()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        async Task<Script> Pair() => await CreateValidatedScriptAsync(
            $"[vi]Tôi [en]report {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Tôi báo lỗi câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        var original = await Pair();
        await TaskService.AddItemsAsync(root.TaskId, new AddTaskItemsRequest { Ids = [original.ScriptId] }, ct, ManagerUserId);
        await TaskService.AssignAsync(root.TaskId, [SpeakerUserId], ct, ManagerUserId);
        var now = DateTimeOffset.UtcNow;
        await TaskService.ScheduleAsync(root.TaskId, new RecordingSchedule(now.AddDays(1), now.AddDays(2),
            now.AddDays(3), now.AddDays(4), now.AddDays(5)), ManagerUserId, false, ct);
        var reason = await Db.ScriptErrorReasons.FirstAsync(x => x.IsActive, ct);
        var request = new ContributeOrReportRequest("report", null, null, null, null, root.TaskId, original.ScriptId,
            reason.ReasonCode, "test", RequestId: "report-1");
        var first = await ProposalService.CreateUnifiedAsync(request, SpeakerUserId, ct);
        Assert.Equal(1, first.MissingQty);
        Assert.Null(first.ReplacementTaskScriptId);
        var retry = await ProposalService.CreateUnifiedAsync(request, SpeakerUserId, ct);
        Assert.Equal(first.CreatedAt, retry.CreatedAt);
        var next = await Pair();
        Assert.Empty(await Tasks.GetAvailableSelectedScriptIdsAsync([next.ScriptId], root.Domain, WaveId, null, null, false, ct));
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(root.TaskId,
            new ReserveRequest([next.ScriptId], "outside"), ManagerUserId, false, ct));
        next.WaveId = WaveId;
        await Db.SaveChangesAsync(ct);
        var result = await Service.Execute(root.TaskId, new ReserveRequest([next.ScriptId], "refill"), ManagerUserId, false, ct);
        Assert.Equal(1, result.AssignedQty);
        Assert.Equal(0, result.Progress.ReserveRemaining);
        Assert.Equal(1, result.Progress.TargetQty);
        Assert.Equal(0, result.Progress.Approved);
        Assert.Equal(WorkTaskStatus.InProgress, root.Status);
        Assert.True(await Db.TaskScripts.AnyAsync(i => i.ScriptId == next.ScriptId && i.AssigneeUserId == SpeakerUserId, ct));
    }

    [Fact]
    public async Task ContributionDeadlineAllowsOnlyMissingQuantityAndReplaysChild()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Contribution, 20, ManagerUserId);
        task.WriteUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        task.ReviewUntil = DateTimeOffset.UtcNow.AddDays(1);
        task.CoordinationStage = "Contribution";
        var pair = await CreateTaskAsync(WaveId, TaskType.Review, 20, ManagerUserId);
        pair.ContributionTaskId = task.TaskId;
        pair.Assignments.Add(new TaskAssignment
        {
            UserId = ReviewerUserId, TargetQty = 20, AssignedAt = DateTimeOffset.UtcNow,
            AssignmentStatus = AssignmentStatus.Active
        });
        await Db.SaveChangesAsync(ct);
        await Service.Tick(task.TaskId, ct);
        Assert.Equal("Review", task.CoordinationStage);
        var request = new ChildRequest("Supplement", [new() { UserId = SpeakerUserId, TargetQty = 20 }],
            task.ReviewUntil.Value, "supplement");
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(task.TaskId,
            request with { Deadline = task.ReviewUntil.Value.AddTicks(10) }, ManagerUserId, false, ct));
        var result = await Service.Execute(task.TaskId, request, ManagerUserId, false, ct);
        Assert.Equal(task.TaskId, result.Child?.ParentTaskId);
        Assert.NotNull(result.Child!.ReviewTaskId);
        Assert.Equal(ReviewerUserId, Assert.Single(result.Child.Reviewers!).UserId);
        var page = await Service.Page(task.TaskId, ManagerUserId, false, null, null, null, 1, 50, ct);
        Assert.Equal(result.Child.ReviewTaskId, Assert.Single(page.Children).ReviewTaskId);
        Assert.Equal(0, result.Progress.UnassignedQty);
        var repeat = await Service.Execute(task.TaskId, request, ManagerUserId, false, ct);
        Assert.Equal(result.ChildTaskIds, repeat.ChildTaskIds);
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(task.TaskId,
            request with { RequestId = "other" }, ManagerUserId, false, ct));
        await Assert.ThrowsAsync<ForbiddenException>(() => Service.Page(task.TaskId, SpeakerUserId, false, null, null, null, 1, 20, ct));

        var supplement = await Db.WorkTasks.SingleAsync(t => t.TaskId == result.Child!.TaskId, ct);
        supplement.Deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync(ct);
        Assert.True(await CoordinationWorker.DueRoots(Db, DateTimeOffset.UtcNow).ContainsAsync(task.TaskId, ct));
        await Service.Tick(task.TaskId, ct);
        Assert.Equal("Released", (await Db.Rework.SingleAsync(r => r.ChildTaskId == supplement.TaskId, ct)).State);
        Assert.Equal("Review", task.CoordinationStage);
        Assert.False(await CoordinationWorker.DueRoots(Db, DateTimeOffset.UtcNow).ContainsAsync(task.TaskId, ct));
    }

    [Fact]
    public async Task CancellationWhileSubmittingRejectsSupplement()
    {
        var ct = TestContext.Current.CancellationToken;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var wave = await CreateWaveAsync($"Cancel {Guid.NewGuid():N}", 100, today, today.AddDays(7), AdminUserId);
        wave.AssignedTo = ManagerUserId;
        await Db.SaveChangesAsync(ct);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Contribution, 1, ManagerUserId);
        var child = await CreateTaskAsync(wave.WaveId, TaskType.Contribution, 1, ManagerUserId, DateTimeOffset.UtcNow.AddDays(1));
        child.ParentTaskId = root.TaskId;
        child.ChildKind = "Supplement";
        child.Assignments.Add(new TaskAssignment
        {
            UserId = SpeakerUserId, TargetQty = 1, AssignedAt = DateTimeOffset.UtcNow,
            AssignmentStatus = AssignmentStatus.Active
        });
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();

        await using var other = new NpgsqlConnection(connectionString);
        await other.OpenAsync(ct);
        await using var tx = await other.BeginTransactionAsync(ct);
        await using var cancel = new NpgsqlCommand("UPDATE task SET status = 'cancelled' WHERE task_id = $1", other, tx);
        cancel.Parameters.AddWithValue(child.TaskId);
        Assert.Equal(1, await cancel.ExecuteNonQueryAsync(ct));
        var submit = ScriptService.ContributeAsync(new CreateScriptRequest
        {
            CsContent = "[vi]Mở [en]supplement [vi]trên màn hình.",
            ViContent = "[vi]Mở phần bổ sung trên màn hình.",
            Domain = "ItTechnology",
            Alignment = [new AlignmentItem { Source = "supplement", Target = "phần bổ sung" }],
            TaskId = child.TaskId
        }, SpeakerUserId, ct);
        await using var waiting = new NpgsqlCommand(
            "SELECT EXISTS (SELECT FROM pg_locks WHERE NOT granted AND pg_backend_pid() = ANY(pg_blocking_pids(pid)))", other, tx);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (await waiting.ExecuteScalarAsync(timeout.Token) is not true)
            await Task.Delay(20, timeout.Token);
        await tx.CommitAsync(ct);
        await Assert.ThrowsAsync<ForbiddenException>(() => submit);
        Assert.False(await Db.Scripts.AnyAsync(s => s.ContributionTaskId == child.TaskId, ct));
    }

    [Fact]
    public async Task ChildLockAlsoProtectsRootFromConcurrentRefill()
    {
        var ct = TestContext.Current.CancellationToken;
        // The lock check needs committed rows. Keep them out of the shared fixture wave.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var wave = await CreateWaveAsync($"Lock {Guid.NewGuid():N}", 100, today, today.AddDays(7), AdminUserId);
        wave.AssignedTo = ManagerUserId;
        await Db.SaveChangesAsync(ct);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, ManagerUserId);
        var child = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, ManagerUserId);
        child.ParentTaskId = root.TaskId;
        child.ChildKind = "Retake";
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();

        await using var tx = await Db.Database.BeginTransactionAsync(ct);
        Assert.Equal(child.TaskId, (await Tasks.GetForUpdateAsync(child.TaskId, ct))!.TaskId);
        await using var other = new NpgsqlConnection(connectionString);
        await other.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT task_id FROM task WHERE task_id = $1 FOR UPDATE NOWAIT", other);
        command.Parameters.AddWithValue(root.TaskId);
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync(ct));
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
    }

    [Fact]
    public async Task EarlyFinishUpdatesStageAndTaskStatusTogether()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        root.CoordinationStage = "Review";
        var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = root.TaskId, ScriptId = script.ScriptId, AssigneeUserId = SpeakerUserId,
            Status = TaskScriptStatus.Completed, IncludedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);
        var spare = await CreateValidatedScriptAsync($"[vi]Em [en]spare {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        spare.WaveId = WaveId;
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = root.TaskId, ScriptId = spare.ScriptId, Status = TaskScriptStatus.Buffer, IncludedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);
        Assert.Empty(await Tasks.GetAvailableSelectedScriptIdsAsync([spare.ScriptId], root.Domain, WaveId, null, null, false, ct));
        var result = await Service.Execute(root.TaskId, new AdvanceRequest("Review", 0, "finish"), ManagerUserId, false, ct);
        Assert.Equal(0, result.Progress.ReserveRemaining);
        Assert.Contains(spare.ScriptId, await Tasks.GetAvailableSelectedScriptIdsAsync([spare.ScriptId], root.Domain, WaveId, null, null, false, ct));
        Assert.Equal("Finished", result.Stage);
        Assert.Equal(WorkTaskStatus.Completed, root.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiredRetakeClosesWithItsReviewAfterReassignment(bool partialPair)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        root.CoordinationStage = "Review";
        root.RetakeUntil = DateTimeOffset.UtcNow.AddHours(1);
        root.FinalReviewUntil = DateTimeOffset.UtcNow.AddHours(2);
        root.ReserveUntil = DateTimeOffset.UtcNow.AddHours(3);
        var other = await CreateUserAsync($"{Guid.NewGuid():N}@test.com", RoleName.Speaker);
        var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        var item = new TaskScript
        {
            TaskId = root.TaskId, ScriptId = script.ScriptId, AssigneeUserId = SpeakerUserId,
            Status = TaskScriptStatus.Pending, IncludedAt = DateTimeOffset.UtcNow
        };
        Db.TaskScripts.Add(item);
        await Db.SaveChangesAsync(ct);
        Recording? take = null;
        if (partialPair)
        {
            take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
            take.TaskId = root.TaskId;
        }
        root.ReviewUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync(ct);
        var retake = await Service.Execute(root.TaskId, new AdvanceRequest("Review", 0, "retake"), ManagerUserId, false, ct);
        var child = await Db.WorkTasks.SingleAsync(t => t.TaskId == retake.Child!.TaskId, ct);
        Assert.Equal($"[Ghi âm lại] {root.Description ?? root.Domain}", child.Description);
        Assert.Equal(SpeakerUserId, (await Db.TaskScripts.SingleAsync(i => i.TaskId == child.TaskId, ct)).AssigneeUserId);
        Assert.Equal(partialPair ? 1 : 0, retake.Progress.PendingReview);
        var review = await Db.WorkTasks.SingleAsync(t => t.RecordingTaskId == child.TaskId, ct);
        Assert.Equal(root.FinalReviewUntil, review.Deadline);
        var original = root.RetakeUntil.Value;
        root.RecordingUntil = root.ReviewUntil!.Value.AddDays(-1);
        await Db.SaveChangesAsync(ct);
        await Db.Entry(root).ReloadAsync(ct);
        await Db.Entry(child).ReloadAsync(ct);
        await Db.Entry(review).ReloadAsync(ct);
        var plan = new RecordingSchedule(root.RecordingUntil.Value, root.ReviewUntil.Value,
            original.AddHours(1), root.FinalReviewUntil!.Value.AddHours(1), root.ReserveUntil!.Value.AddHours(1));
        await TaskService
            .ScheduleAsync(root.TaskId, plan, ManagerUserId, true, ct);
        Assert.Equal(root.FinalReviewUntil, review.Deadline);
        Assert.False(await Tasks
            .IsHardLockedAsync(child.TaskId, original.AddMinutes(1), ct));
        if (take != null)
        {
            var old = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
            old.TaskId = root.TaskId;
            old.Status = RecordingStatus.Rejected;
            await Db.SaveChangesAsync(ct);
            var failed = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
            failed.TaskId = child.TaskId;
            failed.Status = RecordingStatus.QcFailed;
        }
        child.Deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        root.RetakeUntil = child.Deadline;
        await Db.SaveChangesAsync(ct);
        var early = new ChildRequest("Reserve", [new() { UserId = other.UserId, TargetQty = 1 }],
            root.ReserveUntil.Value, "early", [item.TaskScriptId]);
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(root.TaskId, early, ManagerUserId, false, ct));
        root.CoordinationStage = "Reserve";
        await Db.SaveChangesAsync(ct);
        Assert.Empty((await Service.Page(root.TaskId, ManagerUserId, false, null, null, "Reserve", 1, 50, ct)).Items);
        Assert.Single((await Service.Page(root.TaskId, ManagerUserId, false, null, null, "Retake", 1, 50, ct)).Items);
        var request = new ChildRequest("Reserve", [new() { UserId = other.UserId, TargetQty = 1 }],
            root.ReserveUntil.Value, "reserve", [item.TaskScriptId]);
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(root.TaskId,
            request with { Deadline = request.Deadline.AddTicks(10) }, ManagerUserId, false, ct));
        var replacement = await Service.Execute(root.TaskId, request, ManagerUserId, false, ct);
        if (take != null)
        {
            await Db.Entry(take).ReloadAsync(ct);
            Assert.Equal(RecordingStatus.Rejected, take.Status);
            Assert.NotNull(take.DiscardedAt);
        }
        var row = await Db.TaskScripts.SingleAsync(i => i.TaskId == replacement.Child!.TaskId, ct);
        row.Status = TaskScriptStatus.Completed;
        await Db.SaveChangesAsync(ct);
        await Service.Refresh(root, ct);
        Assert.Equal(WorkTaskStatus.Completed, root.Status);
        Assert.Equal(WorkTaskStatus.Completed, child.Status);
        Assert.Equal(WorkTaskStatus.Completed, (await Db.WorkTasks.SingleAsync(t => t.RecordingTaskId == child.TaskId, ct)).Status);
    }

    [Fact]
    public async Task ReserveCannotReuseAnotherSpeakersCompletedSlot()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 2, ManagerUserId);
        root.CoordinationStage = "Reserve";
        root.ReserveUntil = DateTimeOffset.UtcNow.AddDays(1);
        var missed = await CreateUserAsync($"{Guid.NewGuid():N}@test.com", RoleName.Speaker);
        var third = await CreateUserAsync($"{Guid.NewGuid():N}@test.com", RoleName.Speaker);
        var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        var slot = new TaskScript
        {
            TaskId = root.TaskId, ScriptId = script.ScriptId, AssigneeUserId = missed.UserId,
            Status = TaskScriptStatus.Pending, IncludedAt = DateTimeOffset.UtcNow
        };
        Db.TaskScripts.AddRange(slot, new TaskScript
        {
            TaskId = root.TaskId, ScriptId = script.ScriptId, AssigneeUserId = SpeakerUserId,
            Status = TaskScriptStatus.Completed, IncludedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);
        ChildRequest AssignTo(long user) => new("Reserve", [new() { UserId = user, TargetQty = 1 }],
            root.ReserveUntil.Value, $"reserve-{user}", [slot.TaskScriptId]);
        await Assert.ThrowsAsync<UnprocessableException>(() =>
            Service.Execute(root.TaskId, AssignTo(SpeakerUserId), ManagerUserId, false, ct));
        var result = await Service.Execute(root.TaskId, AssignTo(third.UserId), ManagerUserId, false, ct);
        Assert.Equal(1, result.Progress.Approved);
        Assert.Equal(third.UserId, (await Db.TaskScripts.SingleAsync(i => i.TaskId == result.Child!.TaskId, ct)).AssigneeUserId);
    }

    [Fact]
    public async Task ReplaceFromBufferOnceAndRollUpByOriginalItem()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        root.CoordinationStage = "Recording";
        var items = new List<TaskScript>();
        for (int i = 0; i < 2; i++)
        {
            var key = Guid.NewGuid().ToString("N")[..8];
            var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {key} [vi]câu.",
                $"[vi]Em câu {key}.", "ItTechnology", AdminUserId);
            items.Add(new TaskScript
            {
                TaskId = root.TaskId,
                ScriptId = script.ScriptId,
                AssigneeUserId = i == 0 ? SpeakerUserId : null,
                IncludedAt = DateTimeOffset.UtcNow,
                Status = i == 0 ? TaskScriptStatus.Reported : TaskScriptStatus.Buffer
            });
        }
        Db.TaskScripts.AddRange(items);
        await Db.SaveChangesAsync(ct);
        var newId = await Service.Replace(items[0], ct);
        Assert.NotNull(newId);
        Assert.Null(await Service.Replace(items[0], ct));
        var page = await Service.Page(root.TaskId, ManagerUserId, false, null, null, null, 1, 10, ct);
        Assert.Equal(0, page.Progress.ReserveRemaining);
        Assert.Equal(items[0].TaskScriptId, Assert.Single(page.Items).TaskScriptId);
        root.CoordinationStage = "Review";
        root.RetakeUntil = DateTimeOffset.UtcNow.AddDays(2);
        root.FinalReviewUntil = DateTimeOffset.UtcNow.AddDays(3);
        await Db.SaveChangesAsync(ct);
        var result = await Service.Execute(root.TaskId, new AdvanceRequest("Review", 0, "test"), ManagerUserId, false, ct);
        Assert.Equal("Retake", result.Stage);
        var child = Assert.Single(result.ChildTaskIds);
        var row = await Db.TaskScripts.SingleAsync(i => i.TaskId == child, ct);
        row.Status = TaskScriptStatus.Completed;
        await Db.SaveChangesAsync(ct);
        await Scope.ServiceProvider.GetRequiredService<ITaskProgressTracker>().RefreshStatusAsync(child, ct);
        Assert.Equal(AssignmentStatus.Completed, (await Db.TaskAssignments.SingleAsync(a => a.TaskId == child, ct)).AssignmentStatus);
        var progress = await Service.Refresh(root, ct);
        Assert.Equal(1, progress.Approved);
        Assert.Equal(WorkTaskStatus.Completed, root.Status);
    }
}
