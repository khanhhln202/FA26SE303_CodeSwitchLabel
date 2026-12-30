using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// V17 — lượt giao chuyển Completed khi người nhận đạt quota riêng.
///
/// Luật đang ghim ở đây:
///   • done >= quota → Completed; done < quota → Active
///   • Completed KHÔNG phải trạng thái cuối và không khoá công việc (TEAM_016):
///     người nhận vẫn mở được task và nhận thêm việc
///   • nâng chỉ tiêu làm quota tăng thì lượt giao tự mở lại Active
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class AssignmentQuotaCompletionTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    private ITaskProgressTracker Tracker =>
        Scope.ServiceProvider.GetRequiredService<ITaskProgressTracker>();

    [Fact]
    public async Task GhiAm_DatQuotaRieng_ChuyenCompleted_VaVanNhanViec()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, assignment) = await TaoGhiAmAsync(quota: 1, done: 1, ct);

        await Tracker.RefreshStatusAsync(task.TaskId, ct);

        Assert.Equal(AssignmentStatus.Completed, assignment.AssignmentStatus);

        var saved = await Db.WorkTasks.AsNoTracking()
            .SingleAsync(t => t.TaskId == task.TaskId, ct);
        Assert.Equal(WorkTaskStatus.Completed, saved.Status);

        // Completed chỉ nói "đã đạt phần của mình", không phải bị gỡ khỏi task.
        Assert.True(await Tasks.IsActiveTaskOfAsync(
            task.TaskId, SpeakerUserId, TaskType.Recording, ct));
    }

    [Fact]
    public async Task GhiAm_ChuaDatQuota_GiuActive()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, assignment) = await TaoGhiAmAsync(quota: 2, done: 1, ct);

        await Tracker.RefreshStatusAsync(task.TaskId, ct);

        Assert.Equal(AssignmentStatus.Active, assignment.AssignmentStatus);
        Assert.Equal(WorkTaskStatus.InProgress, (await Db.WorkTasks.AsNoTracking()
            .SingleAsync(t => t.TaskId == task.TaskId, ct)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverdueSpeakerDutyMatchesUploadLock(bool enforce)
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, _) = await TaoGhiAmAsync(1, 0, ct);
        task.Deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        task.EnforceDeadline = enforce;
        await Db.SaveChangesAsync(ct);
        var duty = Assert.Single(await Tasks.GetDutiesAsync(ManagerUserId, false, ct),
            d => d.TaskId == task.TaskId && d.UserId == SpeakerUserId);
        Assert.Equal(!enforce, duty.Doing);
    }

    [Fact]
    public async Task LegacySpeakerTargetsShareTheRemainderInNameOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, first) = await TaoGhiAmAsync(5, 0, ct);
        first.TargetQty = null;
        var other = await CreateUserAsync(NewUniqueEmail(), RoleName.Speaker);
        other.FullName = "AAA";
        Db.TaskAssignments.Add(new TaskAssignment { TaskId = task.TaskId, UserId = other.UserId,
            AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
        await Db.SaveChangesAsync(ct);
        var duties = await Tasks.GetDutiesAsync(ManagerUserId, false, ct);
        Assert.Equal(3, Assert.Single(duties, d => d.TaskId == task.TaskId && d.UserId == other.UserId).Target);
        Assert.Equal(2, Assert.Single(duties, d => d.TaskId == task.TaskId && d.UserId == SpeakerUserId).Target);
    }

    [Fact]
    public async Task FirstCompletionUsesPendingPairAndRejectedTakeReopensWorkload()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, assignment) = await TaoGhiAmAsync(1, 0, ct);
        var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em thử {Guid.NewGuid():N} câu.", "ItTechnology", AdminUserId);
        var item = new TaskScript { TaskId = task.TaskId, AssigneeUserId = SpeakerUserId,
            ScriptId = script.ScriptId, Status = TaskScriptStatus.Pending, IncludedAt = DateTimeOffset.UtcNow };
        Db.TaskScripts.Add(item);
        var cs = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        cs.TaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);
        await Tracker.OnRecordingSubmittedAsync(cs, ct);
        Assert.Null(assignment.FirstCompletedAt);

        var vi = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        vi.TaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);
        await Tracker.OnRecordingSubmittedAsync(vi, ct);
        var submitted = assignment.FirstCompletedAt;
        Assert.NotNull(submitted);
        Assert.Equal(AssignmentStatus.Active, assignment.AssignmentStatus);

        vi.Status = RecordingStatus.Rejected;
        await Db.SaveChangesAsync(ct);
        var duties = await Tasks.GetDutiesAsync(ManagerUserId, false, ct);
        Assert.Contains(duties, d => d.TaskId == task.TaskId && d.UserId == SpeakerUserId && d.Doing && d.Done == 0);

        vi.Status = cs.Status = RecordingStatus.Approved;
        item.Status = TaskScriptStatus.Completed;
        await Db.SaveChangesAsync(ct);
        await Tracker.RefreshStatusAsync(task.TaskId, ct);
        Assert.Equal(AssignmentStatus.Completed, assignment.AssignmentStatus);
        Assert.Equal(submitted, assignment.FirstCompletedAt);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task LegacyPendingPairKeepsUnknownTimeUntilQuotaCrossing(int quota, bool legacyTarget)
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, assignment) = await TaoGhiAmAsync(quota, 1, ct);
        if (legacyTarget) assignment.TargetQty = null;
        var item = await Db.TaskScripts.SingleAsync(s => s.TaskId == task.TaskId, ct);
        item.AssigneeUserId = SpeakerUserId;
        item.Status = TaskScriptStatus.Pending;
        var takes = await Db.Recordings.Where(r => r.ScriptId == item.ScriptId).ToListAsync(ct);
        foreach (var take in takes)
        {
            take.Status = RecordingStatus.PendingReview;
            take.TaskId = task.TaskId;
        }
        await Db.SaveChangesAsync(ct);
        await Tracker.OnReviewSubmittedAsync(takes[0], RecordingStatus.PendingReview, null, ct);
        Assert.Null(assignment.FirstCompletedAt);
        if (quota == 1)
        {
            var old = takes[0];
            old.Status = RecordingStatus.Rejected;
            await Db.SaveChangesAsync(ct);
            var replacement = await CreateRecordingAsync(item.ScriptId, SpeakerUserId, old.SentenceVariant);
            replacement.TaskId = task.TaskId;
            await Db.SaveChangesAsync(ct);
            await Tracker.OnRecordingSubmittedAsync(replacement, ct, replacement: true);
            Assert.Null(assignment.FirstCompletedAt);
        }
        else
        {
            await AddAvailableScriptAsync(task, ct);
            var detail = await TaskService.UpdateAsync(task.TaskId, new UpdateTaskRequest { TargetQty = 1 }, ct, ManagerUserId);
            Assert.NotNull(Assert.Single(detail.Assignments).FirstCompletedAt);
        }
    }

    private async Task AddAvailableScriptAsync(WorkTask task, CancellationToken ct)
    {
        var next = await CreateValidatedScriptAsync(
            $"[vi]Em [en]thêm {Guid.NewGuid():N} [vi]một câu.",
            $"[vi]Em thêm {Guid.NewGuid():N} một câu.",
            "ItTechnology", AdminUserId);
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = task.TaskId,
            ScriptId = next.ScriptId,
            Status = TaskScriptStatus.Pending,
            IncludedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);
    }

    [Fact]
    public async Task GhiAm_NangChiTieu_LuotGiaoMoLaiActive()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, assignment) = await TaoGhiAmAsync(quota: 1, done: 1, ct);
        assignment.FirstCompletedAt = DateTimeOffset.UtcNow.AddHours(-1);
        await Db.SaveChangesAsync(ct);

        await Tracker.RefreshStatusAsync(task.TaskId, ct);
        Assert.Equal(AssignmentStatus.Completed, assignment.AssignmentStatus);

        var firstCompletion = assignment.FirstCompletedAt;
        Assert.NotNull(firstCompletion);

        // Nâng chỉ tiêu lên 2 cần thêm một cặp còn làm được; nếu không UpdateAsync
        // chặn đúng theo target_exceeds_items.
        await AddAvailableScriptAsync(task, ct);

        var detail = await TaskService.UpdateAsync(
            task.TaskId, new UpdateTaskRequest { TargetQty = 2 }, ct, ManagerUserId);

        Assert.Equal(WorkTaskStatus.InProgress, detail.Summary.Status);
        var mine = Assert.Single(detail.Assignments, a => a.UserId == SpeakerUserId);
        Assert.Equal(AssignmentStatus.Active, mine.Status);
        Assert.Equal(2, mine.TargetQty);
        Assert.Equal(firstCompletion!.Value.ToUnixTimeMilliseconds(), mine.FirstCompletedAt!.Value.ToUnixTimeMilliseconds());
        Assert.Contains(detail.Summary.Assignees, a => a.UserId == SpeakerUserId);
    }

    [Fact]
    public async Task Duyet_DatQuotaRieng_ChuyenCompleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Review, 1, ManagerUserId);
        var assignment = new TaskAssignment
        {
            TaskId = task.TaskId,
            UserId = ReviewerUserId,
            TargetQty = 1,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow
        };
        Db.TaskAssignments.Add(assignment);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Em [en]duyệt {Guid.NewGuid():N} [vi]câu này.",
            $"[vi]Em duyệt {Guid.NewGuid():N} câu này.",
            "ItTechnology", AdminUserId);
        var recording = await CreateRecordingAsync(
            script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        Db.TaskRecordings.Add(new TaskRecording
        {
            TaskId = task.TaskId,
            RecordingId = recording.RecordingId,
            Status = TaskRecordingStatus.Queued,
            IncludedAt = DateTimeOffset.UtcNow
        });
        Db.Reviews.Add(new Review
        {
            RecordingId = recording.RecordingId,
            ReviewerId = ReviewerUserId,
            TaskId = task.TaskId,
            ReviewRound = 1,
            Decision = ReviewDecision.Approved,
            IsBlind = true,
            ReviewedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);

        await Tracker.RefreshStatusAsync(task.TaskId, ct);

        Assert.Equal(AssignmentStatus.Completed, assignment.AssignmentStatus);
        Assert.True(await Tasks.IsActiveTaskOfAsync(
            task.TaskId, ReviewerUserId, TaskType.Review, ct));
    }

    /// <summary>
    /// Dựng task thu âm + một người nhận có quota riêng, kèm <paramref name="done"/>
    /// cặp câu đã duyệt đạt. Không đi qua API để test tập trung vào đúng bước chấm
    /// trạng thái của TaskProgressTracker.
    /// </summary>
    private async Task<(WorkTask Task, TaskAssignment Assignment)> TaoGhiAmAsync(
        int quota, int done, CancellationToken ct)
    {
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, quota, ManagerUserId);
        var assignment = new TaskAssignment
        {
            TaskId = task.TaskId,
            UserId = SpeakerUserId,
            TargetQty = quota,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow
        };
        Db.TaskAssignments.Add(assignment);

        for (var i = 0; i < done; i++)
        {
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var script = await CreateValidatedScriptAsync(
                $"[vi]Em [en]test {suffix} [vi]câu {i}.",
                $"[vi]Em câu {suffix} {i}.",
                "ItTechnology", AdminUserId);

            var cs = await CreateRecordingAsync(
                script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
            cs.Status = RecordingStatus.Approved;
            var vi = await CreateRecordingAsync(
                script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
            vi.Status = RecordingStatus.Approved;

            Db.TaskScripts.Add(new TaskScript
            {
                TaskId = task.TaskId,
                ScriptId = script.ScriptId,
                Status = TaskScriptStatus.Completed,
                IncludedAt = DateTimeOffset.UtcNow
            });
            await Db.SaveChangesAsync(ct);
        }

        return (task, assignment);
    }
}
