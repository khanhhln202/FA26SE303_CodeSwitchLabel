using CodeSwitchLabel.Api.BackgroundJobs;
using Npgsql;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Abstractions;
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
    public async Task SplitReservesCanBeCancelledIndependentlyAndClosedShort()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 2, ManagerUserId);
        root.CoordinationStage = "Reserve";
        root.ReserveUntil = root.Deadline = DateTimeOffset.UtcNow.AddDays(2);
        var users = new[] { await CreateUserAsync(NewUniqueEmail(), RoleName.Speaker),
            await CreateUserAsync(NewUniqueEmail(), RoleName.Speaker) };
        var splits = new List<ReworkSplit>();
        foreach (var user in users)
        {
            var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
                $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
            var item = new TaskScript { TaskId = root.TaskId, ScriptId = script.ScriptId, AssigneeUserId = SpeakerUserId,
                Status = TaskScriptStatus.Pending, IncludedAt = DateTimeOffset.UtcNow };
            Db.TaskScripts.Add(item);
            await Db.SaveChangesAsync(ct);
            splits.Add(new("Reserve", new() { UserId = user.UserId, TargetQty = 1 },
                DateTimeOffset.UtcNow.AddHours(3), [item.TaskScriptId], SpeakerUserId));
        }
        var command = new SplitChildrenRequest(splits, "split", root.Version);
        var result = await Service.Execute(root.TaskId, command, ManagerUserId, false, ct);
        Assert.Equal(2, result.ChildTaskIds.Length);
        Assert.Equal(result.ChildTaskIds, (await Service.Execute(root.TaskId, command, ManagerUserId, false, ct)).ChildTaskIds);
        await TaskService.CancelAsync(result.ChildTaskIds[0], ct, ManagerUserId, false);
        var close = new CloseShortRequest("Reserve", root.Version, "close", "Out of time");
        await Assert.ThrowsAsync<ConflictException>(() => Service.Execute(root.TaskId, close, ManagerUserId, false, ct));
        await TaskService.CancelAsync(result.ChildTaskIds[1], ct, ManagerUserId, false);
        close = close with { Version = root.Version };
        var finished = await Service.Execute(root.TaskId, close, ManagerUserId, false, ct);
        Assert.Equal("Finished", finished.Stage);
        Assert.Equal(2, finished.Progress.MissingQty);
        Assert.Equal(0, finished.Progress.Approved);
        Assert.Equal(finished.Version, (await Service.Execute(root.TaskId, close, ManagerUserId, false, ct)).Version);
        await Service.Refresh(root, ct);
        Assert.Equal(WorkTaskStatus.Completed, root.Status);
        Assert.False(await Db.TaskScripts.AnyAsync(s => s.TaskId == root.TaskId && s.Status == TaskScriptStatus.Pending, ct));
        var page = await Service.Page(root.TaskId, ManagerUserId, false, null, null, null, 1, 10, ct);
        Assert.Equal(close.Reason, page.CloseReason);
        Assert.All(page.Items, row => Assert.Equal("Released", row.Status));
    }

    [Theory]
    [InlineData(TaskType.Recording)]
    [InlineData(TaskType.Contribution)]
    public async Task ManagerCanStopAssignedWorkEarlyWithoutFillingMissingSlots(TaskType type)
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        var root = await CreateTaskAsync(WaveId, type, 4, ManagerUserId);
        if (type == TaskType.Recording)
            CoordinationRules.SetRecording(root, new(now.AddDays(1), now.AddDays(2), now.AddDays(3),
                now.AddDays(4), now.AddDays(5)), now);
        else
            CoordinationRules.SetContribution(root, new(now.AddDays(1), now.AddDays(2)), now);
        await Db.SaveChangesAsync(ct);
        var request = new AdvanceRequest(root.CoordinationStage!, root.Version, "early");
        if (type == TaskType.Contribution)
            await Assert.ThrowsAsync<ConflictException>(() =>
                Service.Execute(root.TaskId, request, ManagerUserId, false, ct));
        root.Assignments.Add(new() { UserId = SpeakerUserId, TargetQty = 4, AssignedAt = now,
            AssignmentStatus = AssignmentStatus.Active });
        if (type == TaskType.Contribution)
        {
            var pair = await CreateTaskAsync(WaveId, TaskType.Review, 4, ManagerUserId);
            pair.ContributionTaskId = root.TaskId;
            pair.Assignments.Add(new() { UserId = ReviewerUserId, TargetQty = 2, AssignedAt = now,
                AssignmentStatus = AssignmentStatus.Active });
            var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
                $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
            script.ContributionTaskId = root.TaskId;
        }
        await Db.SaveChangesAsync(ct);
        Assert.Contains((await TaskService.GetSpeakerProgressAsync(SpeakerUserId, ct)).ActiveTasks,
            t => t.TaskId == root.TaskId);
        Assert.False(await Tasks.IsHardLockedAsync(root.TaskId, now, ct));
        var result = await Service.Execute(root.TaskId, request, ManagerUserId, false, ct);
        Assert.Equal("Review", result.Stage);
        Assert.DoesNotContain((await TaskService.GetSpeakerProgressAsync(SpeakerUserId, ct)).ActiveTasks,
            t => t.TaskId == root.TaskId);
        Assert.True(await Tasks.IsHardLockedAsync(root.TaskId, now, ct));
        Assert.Equal(type == TaskType.Recording ? 4 : 3, result.Progress.MissingQty);
        if (type == TaskType.Contribution)
        {
            var page = await Service.Page(root.TaskId, ManagerUserId, false, null, null, null, 1, 50, ct);
            Assert.Equal(1, Assert.Single(page.Reviewers).TargetQty);
        }
    }

    [Fact]
    public async Task ReportGroupingAssignmentAndResolutionRespectRootAndReviewer()
    {
        var ct = TestContext.Current.CancellationToken;
        var other = await CreateUserAsync($"{Guid.NewGuid():N}@test.com", RoleName.Speaker);
        var second = await CreateUserAsync($"{Guid.NewGuid():N}@test.com", RoleName.Reviewer);
        var reason = await Db.ScriptErrorReasons.FirstAsync(x => x.IsActive, ct);
        var now = DateTimeOffset.UtcNow;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 4, ManagerUserId);
        var foreign = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        var audio = await CreateAssignedReviewTaskAsync();
        (await Db.WorkTasks.SingleAsync(t => t.TaskId == audio, ct)).RecordingTaskId = root.TaskId;
        foreach (var task in new[] { root, foreign })
        {
            task.CoordinationStage = "Recording";
            task.RecordingUntil = now.AddHours(1);
            task.ReviewUntil = now.AddHours(2);
            task.RetakeUntil = now.AddHours(3);
            task.FinalReviewUntil = now.AddHours(4);
            task.ReserveUntil = task.Deadline = now.AddHours(5);
            foreach (var user in new[] { SpeakerUserId, other.UserId })
                task.Assignments.Add(new TaskAssignment { UserId = user, AssignedAt = now,
                    TargetQty = 2, AssignmentStatus = AssignmentStatus.Active });
        }
        async Task<string> Pair(params long[] users)
        {
            var s = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
                $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
            foreach (var user in users) root.TaskScripts.Add(new TaskScript { ScriptId = s.ScriptId,
                AssigneeUserId = user, Status = TaskScriptStatus.Pending, IncludedAt = now });
            return s.ScriptId;
        }
        for (int i = 0; i < 4; i++)
            root.TaskScripts.Add(new TaskScript { ScriptId = await Pair(), IncludedAt = now, Status = TaskScriptStatus.Buffer });
        var shared = await Pair(SpeakerUserId, other.UserId);
        var one = await Pair(SpeakerUserId);
        var two = await Pair(other.UserId);
        foreign.TaskScripts.Add(new TaskScript { ScriptId = shared, AssigneeUserId = SpeakerUserId,
            Status = TaskScriptStatus.Pending, IncludedAt = now });
        await Db.SaveChangesAsync(ct);
        ContributeOrReportRequest Report(string script, string key) =>
            new("report", null, null, null, null, root.TaskId, script, reason.ReasonCode, key, RequestId: key);
        var first = await ProposalService.CreateUnifiedAsync(Report(shared, "a"), SpeakerUserId, ct);
        var merged = await ProposalService.CreateUnifiedAsync(Report(shared, "b"), other.UserId, ct);
        Assert.NotNull(first.ReplacementTaskScriptId);
        Assert.NotNull(merged.ReplacementTaskScriptId);
        Assert.NotEqual(first.ReplacementTaskScriptId, merged.ReplacementTaskScriptId);
        Assert.True(merged.Merged);
        Assert.Equal(first.ProposalId, merged.ProposalId);
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => ProposalService.CreateUnifiedAsync(
            Report(shared, "foreign") with { TaskId = foreign.TaskId }, SpeakerUserId, ct));
        Assert.Equal("proposal_pending_exists", conflict.Code);
        Assert.Equal(TaskScriptStatus.Pending, await Db.TaskScripts.Where(i => i.TaskId == foreign.TaskId)
            .Select(i => i.Status).SingleAsync(ct));
        Assert.False(await Db.Set<ScriptReportOccurrence>().AnyAsync(r => r.RootTaskId == foreign.TaskId, ct));
        await ProposalService.CreateUnifiedAsync(Report(one, "c"), SpeakerUserId, ct);
        await ProposalService.CreateUnifiedAsync(Report(two, "d"), other.UserId, ct);
        Assert.Equal(4, await Db.TaskScripts.CountAsync(i => i.TaskId == root.TaskId && i.RootTaskScriptId != null, ct));
        Assert.Equal(4, await Db.Set<ScriptReportOccurrence>().CountAsync(r => r.RootTaskId == root.TaskId, ct));
        // The second speaker joined the oldest proposal after filing their own report.
        var occurrence = await Db.Set<ScriptReportOccurrence>().SingleAsync(r =>
            r.ProposalId == first.ProposalId && r.SpeakerId == other.UserId, ct);
        occurrence.CreatedAt = now.AddMinutes(1);
        await Db.SaveChangesAsync(ct);
        var history = await ProposalService.ListForProposerAsync(other.UserId, new() { PageSize = 1 }, ct);
        var oldest = await ProposalService.ListForProposerAsync(other.UserId,
            new() { PageSize = 1, Sort = "CreatedAt", Dir = "asc" }, ct);
        Assert.Equal("d", Assert.Single(oldest.Items).Comment);
        Assert.Equal("b", history.Items.Single(p => p.ProposalId == first.ProposalId).Comment);
        Assert.Equal(0, (await Service.Reports(root.TaskId, ManagerUserId, false, "unassigned", 1, 20, ct)).Total);
        root.RecordingUntil = now.AddMinutes(-1);
        await Db.SaveChangesAsync(ct);
        await Service.Execute(root.TaskId, new AdvanceRequest("Recording", root.Version, "advance"), ManagerUserId, false, ct);
        var review = await Db.WorkTasks.SingleAsync(t => t.ReportRootTaskId == root.TaskId, ct);
        Assert.Equal($"(Câu báo lỗi) {root.Description ?? root.Domain}", review.Description);
        Assert.Equal(3, review.TargetQty);
        await Service.Tick(root.TaskId, ct);
        var waiting = await Service.Reports(root.TaskId, ManagerUserId, false, "unassigned", 1, 20, ct);
        Assert.Equal(3, waiting.Total);
        foreach (var ids in new List<long>?[] { null, [] })
            await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.SetAssignmentsAsync(review.TaskId,
                new() { ProposalIds = ids, Assignments = [new() { UserId = ReviewerUserId }] }, ct, ManagerUserId));
        var invalid = new SetTaskAssignmentsRequest
        {
            ProposalIds = [first.ProposalId!.Value, long.MaxValue],
            Assignments = [new() { UserId = ReviewerUserId }]
        };
        await Assert.ThrowsAsync<ConflictException>(() =>
            TaskService.SetAssignmentsAsync(review.TaskId, invalid, ct, ManagerUserId));
        Assert.Equal(3, (await Service.Reports(root.TaskId, ManagerUserId, false, "unassigned", 1, 20, ct)).Total);
        await TaskService.SetAssignmentsAsync(review.TaskId, new SetTaskAssignmentsRequest
        {
            ProposalIds = [first.ProposalId!.Value],
            Assignments = [new() { UserId = ReviewerUserId }]
        }, ct, ManagerUserId);
        Assert.Equal(2, (await Service.Reports(root.TaskId, ManagerUserId, false, "unassigned", 1, 20, ct)).Total);
        var reportTask = Assert.Single((await ReviewService.GetProgressAsync(ReviewerUserId, ct)).ActiveTasks,
            t => t.TaskId == review.TaskId);
        Assert.Equal("Report", System.Text.Json.JsonSerializer.SerializeToElement(reportTask)
            .GetProperty("taskType").GetString());
        var query = new ProposalQueueQuery { ReviewTaskId = review.TaskId };
        Assert.Equal(1, (await ProposalService.ListAsync(query, ct, ReviewerUserId)).Total);
        var assignRemaining = new SetTaskAssignmentsRequest
        {
            ProposalIds = waiting.Items.Where(p => p.ProposalId != first.ProposalId).Select(p => p.ProposalId).ToList(),
            Assignments = [new() { UserId = second.UserId }, new() { UserId = ReviewerUserId }]
        };
        await TaskService.SetAssignmentsAsync(review.TaskId, assignRemaining, ct, ManagerUserId);
        await TaskService.SetAssignmentsAsync(review.TaskId, assignRemaining, ct, ManagerUserId);
        Assert.Equal(ReviewerUserId, await Db.ScriptProposals.AsNoTracking()
            .Where(p => p.ProposalId == first.ProposalId).Select(p => p.AssignedReviewerId).SingleAsync(ct));
        var people = await TaskService.GetPeopleAsync(RoleName.Reviewer, ManagerUserId, false, ct);
        foreach (var (user, quota) in new[] { (ReviewerUserId, 2), (second.UserId, 1) })
        {
            var person = Assert.Single(people, p => p.UserId == user);
            var duty = Assert.Single(person.Tasks, t => t.TaskId == root.TaskId);
            Assert.True(duty.Report);
            Assert.Equal(("doing", 0, quota), (duty.State, duty.Done, duty.Target));
        }
        var mine = await ProposalService.ListAsync(query, ct, ReviewerUserId);
        Assert.Equal(2, mine.Total);
        Assert.Equal(2, mine.Items.Single(p => p.ProposalId == first.ProposalId).Reports!.Count);
        Assert.Equal(1, (await ProposalService.ListAsync(query, ct, second.UserId)).Total);
        var decision = new ResolveProposalRequest { ReviewTaskId = review.TaskId,
            Decision = ProposalDecision.Rejected, Comment = "Giữ nguyên" };
        await Assert.ThrowsAsync<ForbiddenException>(() => ProposalService.SaveDraftAsync(
            first.ProposalId!.Value, second.UserId, new() { ReviewTaskId = review.TaskId }, ct));
        await Assert.ThrowsAsync<ForbiddenException>(() => ProposalService.ResolveAsync(
            first.ProposalId!.Value, second.UserId, decision, ct));
        await ProposalService.ResolveAsync(first.ProposalId!.Value, ReviewerUserId, decision, ct);
        Assert.Equal(1, (await ProposalService.ListAsync(query, ct, ReviewerUserId)).Total);
        Assert.Equal(1, (await Tasks.GetRowAsync(review.TaskId, ct))!.Done);
        await TaskService.SetAssignmentsAsync(review.TaskId, new SetTaskAssignmentsRequest
        {
            ProposalIds = mine.Items.Where(p => p.ProposalId != first.ProposalId).Select(p => p.ProposalId).ToList(),
            Assignments = [new() { UserId = second.UserId }]
        }, ct, ManagerUserId);
        Assert.Equal(2, (await ProposalService.ListAsync(query, ct, second.UserId)).Total);
        Assert.Equal(0, (await ProposalService.ListAsync(query, ct, ReviewerUserId)).Total);
        var after = await TaskService.GetPeopleAsync(RoleName.Reviewer, ManagerUserId, false, ct);
        var audioOnly = Assert.Single(after.Single(p => p.UserId == ReviewerUserId).Tasks, t => t.TaskId == root.TaskId);
        Assert.Equal(("waiting", 0, false), (audioOnly.State, audioOnly.Target, audioOnly.Report));
        var page = await Service.Page(root.TaskId, ManagerUserId, false, null, null, null, 1, 20, ct);
        Assert.Equal(1, page.ReportReview!.Done);
        Assert.Equal(2, page.ReportReview.Waiting);
        Assert.False(await Db.TaskAssignments.AnyAsync(a => a.TaskId == review.TaskId &&
            a.UserId == ReviewerUserId && a.AssignmentStatus != AssignmentStatus.Reassigned, ct));
        Assert.Equal(ReviewerUserId, (await Db.ScriptProposals.SingleAsync(p => p.ProposalId == first.ProposalId, ct)).DecidedBy);
    }

    [Fact]
    public async Task RetakeReturnsOriginalFeedbackAndInheritsAudioPanel()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        var audio = await CreateAssignedReviewTaskAsync();
        var review = await Db.WorkTasks.SingleAsync(t => t.TaskId == audio, ct);
        review.RecordingTaskId = root.TaskId;
        for (int i = 0; i < 2; i++)
        {
            var reviewer = await CreateUserAsync(NewUniqueEmail(), RoleName.Reviewer);
            review.Assignments.Add(new TaskAssignment { UserId = reviewer.UserId, TargetQty = 2,
                AssignmentStatus = AssignmentStatus.Active, AssignedAt = DateTimeOffset.UtcNow });
        }
        var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        root.CoordinationStage = "Review";
        root.ReviewUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        root.RetakeUntil = DateTimeOffset.UtcNow.AddHours(1);
        root.FinalReviewUntil = DateTimeOffset.UtcNow.AddHours(2);
        root.ReserveUntil = root.Deadline = DateTimeOffset.UtcNow.AddHours(3);
        root.TaskScripts.Add(new TaskScript { AssigneeUserId = SpeakerUserId, ScriptId = script.ScriptId,
            Status = TaskScriptStatus.Pending, IncludedAt = DateTimeOffset.UtcNow });
        var recording = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        recording.TaskId = root.TaskId;
        recording.Status = RecordingStatus.Rejected;
        recording.DiscardNote = "noise — Thu lại ở nơi yên tĩnh";
        var sibling = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        sibling.TaskId = root.TaskId;
        sibling.Status = RecordingStatus.Rejected;
        sibling.DiscardNote = $"Loại theo cặp: bản {recording.RecordingId} bị từ chối nên thu lại cả cặp.";
        await Db.SaveChangesAsync(ct);
        var page = await Service.Page(root.TaskId, ManagerUserId, false, null, null, null, 1, 10, ct);
        var rejected = Assert.Single(page.Items);
        Assert.Equal(script.CsContent, rejected.Preview);
        Assert.Equal("noise", Assert.Single(rejected.RetakeReasons!).Code);
        var result = await Service.Execute(root.TaskId, new AdvanceRequest("Review", root.Version, "retake"), ManagerUserId, false, ct);
        var child = Assert.Single(result.ChildTaskIds);
        var package = await ScriptAssignmentService.GetPackageAsync(SpeakerUserId, child, ct);
        Assert.Equal(new RetakeFeedback("noise", "Thu lại ở nơi yên tĩnh"),
            Assert.Single(Assert.Single(package.Items).RetakeReasons!));
        var childReview = await Db.WorkTasks.SingleAsync(t => t.RecordingTaskId == child, ct);
        Assert.Equal(1, childReview.TargetQty);
        Assert.Equal(new int?[] { 0, 1, 1 }, await Db.TaskAssignments.Where(a => a.TaskId == childReview.TaskId)
            .OrderBy(a => a.TargetQty).Select(a => a.TargetQty).ToArrayAsync(ct));
        var reviewers = await Db.TaskAssignments.Where(a => a.Task.RecordingTaskId == child)
            .Select(a => a.UserId).ToListAsync(ct);
        Assert.Equal(3, reviewers.Count);
        Assert.Equal(review.Assignments.Select(a => a.UserId).Order(), reviewers.Order());

        var reviewId = await Db.WorkTasks.Where(t => t.RecordingTaskId == child).Select(t => t.TaskId).SingleAsync(ct);
        var cs = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        foreach (var take in new[] { cs, vi })
        {
            take.TaskId = child;
            Db.TaskRecordings.Add(new TaskRecording { TaskId = reviewId, RecordingId = take.RecordingId,
                Status = TaskRecordingStatus.Queued });
        }
        await Db.SaveChangesAsync(ct);
        var detail = await ReviewService.GetForReviewAsync(cs.RecordingId, reviewers[0], ct);
        Assert.Equal(package.Items.Single().RetakeReasons, detail.RetakeReasons);

        var replacement = await CreateUserAsync(NewUniqueEmail(), RoleName.Reviewer);
        var panel = reviewers.Skip(1).Append(replacement.UserId)
            .Select(id => new AssignmentQuotaRequest { UserId = id }).ToList();
        panel[0] = panel[0] with { TargetQty = 0 };
        panel[1] = panel[1] with { TargetQty = 1 };
        panel[2] = panel[2] with { TargetQty = 1 };
        var change = new ChangeReviewersRequest("Retake", root.Version, "one", "selected", panel, [reviewId]);
        var changed = await Service.Execute(root.TaskId, change, ManagerUserId, false, ct, TaskService);
        Assert.Equal(reviewId, Assert.Single(changed.ReviewTaskIds!));
        var retained = panel[0].UserId;
        Assert.Equal(0, await Db.TaskAssignments.Where(a => a.TaskId == reviewId && a.UserId == retained)
            .Select(a => a.TargetQty).SingleAsync(ct));
        Assert.False(await Reviews.IsActiveReviewTaskOfAsync(reviewId, reviewers[0], ct));
        Assert.True(await Reviews.IsActiveReviewTaskOfAsync(reviewId, replacement.UserId, ct));
        var advance = new AdvanceRequest("Retake", root.Version, "early-reserve");
        var reserve = await Service.Execute(root.TaskId, advance, ManagerUserId, false, ct);
        Assert.Equal("Reserve", reserve.Stage);
        Assert.Equal(1, reserve.Progress.PendingReview);
        Assert.Equal(reserve.Version, (await Service.Execute(root.TaskId, advance, ManagerUserId, false, ct)).Version);
        await Service.Tick(root.TaskId, ct);
        Assert.Equal(WorkTaskStatus.Completed, (await Db.WorkTasks.SingleAsync(t => t.TaskId == child, ct)).Status);
        Assert.Contains((await ReviewService.GetProgressAsync(replacement.UserId, ct)).ActiveTasks, t => t.TaskId == reviewId);
        var all = change with { ExpectedStage = "Reserve", Version = root.Version, RequestId = "all",
            Scope = "stage", TaskIds = null, Reviewers = reviewers.Select(id => new AssignmentQuotaRequest { UserId = id }).ToList() };
        await Service.Execute(root.TaskId, all, ManagerUserId, false, ct, TaskService);
        Assert.False(await Reviews.IsActiveReviewTaskOfAsync(reviewId, replacement.UserId, ct));
        Assert.Equal(2, await Db.TaskRecordings.CountAsync(r => r.TaskId == reviewId && r.Status == TaskRecordingStatus.Queued, ct));
    }

    [Fact]
    public async Task ConcurrentReportsShareOneProposalAcrossIndependentTransactions()
    {
        var ct = TestContext.Current.CancellationToken;
        var other = await CreateUserAsync(NewUniqueEmail(), RoleName.Speaker);
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 2, ManagerUserId);
        var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        // The two scopes need committed data, including the deferred word-count constraint.
        Db.ScriptWords.Add(new ScriptWord { ScriptId = script.ScriptId, WordPosition = 1,
            EnWord = "test", ViWord = "thử" });
        var now = DateTimeOffset.UtcNow;
        task.CoordinationStage = "Recording";
        task.RecordingUntil = now.AddDays(1);
        task.ReviewUntil = now.AddDays(2);
        task.RetakeUntil = now.AddDays(3);
        task.FinalReviewUntil = now.AddDays(4);
        task.ReserveUntil = task.Deadline = now.AddDays(5);
        foreach (var speaker in new[] { SpeakerUserId, other.UserId })
        {
            task.TaskScripts.Add(new TaskScript { ScriptId = script.ScriptId, AssigneeUserId = speaker,
                IncludedAt = now, Status = TaskScriptStatus.Pending });
            task.Assignments.Add(new TaskAssignment { UserId = speaker, TargetQty = 1,
                AssignedAt = now, AssignmentStatus = AssignmentStatus.Active });
        }
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();
        async Task<UnifiedContributionResult> Submit(long speaker)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IScriptProposalService>()
                .CreateUnifiedAsync(new("report", null, null, null, null, task.TaskId, script.ScriptId,
                    "other", null, RequestId: $"submit-{speaker}"), speaker, ct);
        }
        try
        {
            var results = await Task.WhenAll(Submit(SpeakerUserId), Submit(other.UserId));
            Assert.Single(results, x => x.Merged);
            Assert.Equal(results[0].ProposalId, results[1].ProposalId);
            Assert.Equal(2, await Db.Set<ScriptReportOccurrence>().CountAsync(r => r.RootTaskId == task.TaskId, ct));
        }
        finally
        {
            await Db.ScriptProposals.Where(p => p.ScriptId == script.ScriptId).ExecuteDeleteAsync(ct);
            await Db.CoordinationEvents.Where(e => e.TaskId == task.TaskId).ExecuteDeleteAsync(ct);
            await Db.TaskScripts.Where(s => s.TaskId == task.TaskId).ExecuteDeleteAsync(ct);
            await Db.TaskAssignments.Where(a => a.TaskId == task.TaskId).ExecuteDeleteAsync(ct);
            await Db.WorkTasks.Where(t => t.TaskId == task.TaskId).ExecuteDeleteAsync(ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportIsIdempotentAndMissingItemCanBeReplenished(bool scheduled)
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
        if (scheduled)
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
        var spare = await Pair();
        spare.WaveId = WaveId;
        await Db.SaveChangesAsync(ct);
        await Service.Execute(root.TaskId, new ReserveRequest([spare.ScriptId], "spare"), ManagerUserId, false, ct);
        var again = await ProposalService.CreateUnifiedAsync(request with
        {
            ScriptId = next.ScriptId, RequestId = "report-2"
        }, SpeakerUserId, ct);
        Assert.NotNull(again.ReplacementTaskScriptId);
        Assert.Equal(0, again.MissingQty);
        Assert.Equal(0, (await Tasks.GetRowAsync(root.TaskId, ct))!.Done);
        var active = (await TaskService.GetSpeakerProgressAsync(SpeakerUserId, ct)).ActiveTasks
            .Single(t => t.TaskId == root.TaskId);
        Assert.Equal(1, active.MyProgress.TotalItems);
        Assert.Equal(1, active.MyProgress.UsableItems);
        Assert.Equal(0, active.MyProgress.Done);
        var package = await ScriptAssignmentService.GetPackageAsync(SpeakerUserId, root.TaskId, ct);
        Assert.Equal(2, package.Items.Count(i => i.Status == SpeakerScriptStatus.Reported));
        Assert.Equal(spare.ScriptId, Assert.Single(package.Items, i => i.Status == SpeakerScriptStatus.Pending).ScriptId);
    }

    [Fact]
    public async Task RecoverReportedSlotOnceAndReplaceAgainFromWarehouse()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        async Task<Script> Pair()
        {
            var script = await CreateValidatedScriptAsync(
                $"[vi]Tôi [en]report {Guid.NewGuid():N} [vi]câu.",
                $"[vi]Tôi báo lỗi câu {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
            script.WaveId = WaveId;
            await Db.SaveChangesAsync(ct);
            return script;
        }
        var original = await Pair();
        await TaskService.AddItemsAsync(root.TaskId, new AddTaskItemsRequest { Ids = [original.ScriptId] }, ct, ManagerUserId);
        await TaskService.AssignAsync(root.TaskId, [SpeakerUserId], ct, ManagerUserId);
        var slot = await Db.TaskScripts.SingleAsync(i => i.TaskId == root.TaskId, ct);
        slot.Status = TaskScriptStatus.Reported;
        await Db.SaveChangesAsync(ct);
        await Pair();
        async Task<SpeakerTaskScriptItemDto> Open() =>
            Assert.Single((await ScriptAssignmentService.GetPackageAsync(SpeakerUserId, root.TaskId, ct)).Items,
                item => item.Status == SpeakerScriptStatus.Pending);
        var current = await Open();
        Assert.NotEqual(original.ScriptId, current.ScriptId);
        Assert.Equal(current.TaskScriptId, (await Open()).TaskScriptId);
        var reason = await Db.ScriptErrorReasons.FirstAsync(x => x.IsActive, ct);
        for (var i = 0; i < 2; i++)
        {
            await Pair();
            var result = await ProposalService.CreateUnifiedAsync(new ContributeOrReportRequest(
                "report", null, null, null, null, root.TaskId, current.ScriptId, reason.ReasonCode, "test",
                TaskScriptId: current.TaskScriptId, RequestId: $"repeat-{i}"), SpeakerUserId, ct);
            var package = await ScriptAssignmentService.GetPackageAsync(SpeakerUserId, root.TaskId, ct);
            Assert.Equal(i + 2, package.Items.Count(item => item.Status == SpeakerScriptStatus.Reported));
            var next = Assert.Single(package.Items, item => item.Status == SpeakerScriptStatus.Pending);
            Assert.Equal(result.ReplacementTaskScriptId, next.TaskScriptId);
            Assert.NotEqual(current.ScriptId, next.ScriptId);
            current = next;
        }
        Assert.Equal(4, await Db.TaskScripts.CountAsync(i => i.TaskId == root.TaskId, ct));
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
        Assert.DoesNotContain((await ReviewService.GetProgressAsync(ReviewerUserId, ct)).ActiveTasks,
            t => t.TaskId == pair.TaskId);
        await Service.Tick(task.TaskId, ct);
        Assert.Equal("Review", task.CoordinationStage);
        Assert.Contains((await ReviewService.GetProgressAsync(ReviewerUserId, ct)).ActiveTasks,
            t => t.TaskId == pair.TaskId);
        var request = new ChildRequest("Supplement", [new() { UserId = SpeakerUserId, TargetQty = 20 }],
            task.ReviewUntil.Value.AddHours(-5), "supplement");
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(task.TaskId,
            request with { Deadline = task.ReviewUntil.Value.AddTicks(10) }, ManagerUserId, false, ct));
        var result = await Service.Execute(task.TaskId, request, ManagerUserId, false, ct);
        Assert.Equal(task.TaskId, result.Child?.ParentTaskId);
        Assert.NotNull(result.Child!.ReviewTaskId);
        var duty = Assert.Single(await Tasks.GetDutiesAsync(ManagerUserId, false, ct),
            d => d.UserId == SpeakerUserId && d.TaskId == task.TaskId);
        Assert.True(duty.Doing);
        Assert.Equal(request.Deadline.ToUnixTimeMilliseconds(), duty.Deadline!.Value.ToUnixTimeMilliseconds());
        Assert.Contains((await TaskService.GetSpeakerProgressAsync(SpeakerUserId, ct)).ActiveTasks,
            t => t.TaskId == result.Child.TaskId);
        Assert.Contains((await ReviewService.GetProgressAsync(ReviewerUserId, ct)).ActiveTasks,
            t => t.TaskId == result.Child.ReviewTaskId);
        Assert.Equal(ReviewerUserId, Assert.Single(result.Child.Reviewers!).UserId);
        Assert.Equal($"(Đóng góp bổ sung) {task.Description ?? task.Domain}", result.Child.Description);
        Assert.Equal($"(Duyệt đóng góp bổ sung) {task.Description ?? task.Domain}",
            (await Db.WorkTasks.SingleAsync(t => t.TaskId == result.Child.ReviewTaskId, ct)).Description);
        var page = await Service.Page(task.TaskId, ManagerUserId, false, null, null, null, 1, 50, ct);
        Assert.Equal(result.Child.ReviewTaskId, Assert.Single(page.Children).ReviewTaskId);
        Assert.Equal(0, result.Progress.UnassignedQty);
        var repeat = await Service.Execute(task.TaskId, request, ManagerUserId, false, ct);
        Assert.Equal(result.ChildTaskIds, repeat.ChildTaskIds);
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(task.TaskId,
            request with { RequestId = "other" }, ManagerUserId, false, ct));
        await Assert.ThrowsAsync<ForbiddenException>(() => Service.Page(task.TaskId, SpeakerUserId, false, null, null, null, 1, 20, ct));

        async Task<bool> ReviewerDoingAsync() => Assert.Single(await Tasks.GetDutiesAsync(ManagerUserId, false, ct),
            d => d.UserId == ReviewerUserId && d.TaskId == task.TaskId).Doing;
        Assert.False(await ReviewerDoingAsync());
        var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em thử {Guid.NewGuid():N} câu.", "ItTechnology", SpeakerUserId);
        script.ContributionTaskId = result.Child.TaskId;
        script.Status = ScriptStatus.PendingValidation;
        await Db.SaveChangesAsync(ct);
        Assert.True(await ReviewerDoingAsync());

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
    public async Task CompletedTargetStillAdvancesInOrder()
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
        var retake = await Service.Execute(root.TaskId, new AdvanceRequest("Review", 0, "retake"), ManagerUserId, false, ct);
        Assert.Equal("Retake", retake.Stage);
        var reserve = await Service.Execute(root.TaskId, new AdvanceRequest("Retake", retake.Version, "reserve"), ManagerUserId, false, ct);
        Assert.Equal("Reserve", reserve.Stage);
        var result = await Service.Execute(root.TaskId, new AdvanceRequest("Reserve", reserve.Version, "finish"), ManagerUserId, false, ct);
        Assert.Equal(0, result.Progress.ReserveRemaining);
        Assert.Contains(spare.ScriptId, await Tasks.GetAvailableSelectedScriptIdsAsync([spare.ScriptId], root.Domain, WaveId, null, null, false, ct));
        Assert.Equal("Finished", result.Stage);
        Assert.Equal(WorkTaskStatus.Completed, root.Status);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task RetakeClosesWithItsReviewAfterReassignment(bool partialPair, bool expired)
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
            var old = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
            old.TaskId = root.TaskId;
            old.Status = RecordingStatus.Rejected;
            old.DiscardedBy = SpeakerUserId;
            old.DiscardedAt = DateTimeOffset.UtcNow;
            old.DiscardNote = "Speaker thu lại, thay bằng bản mới.";
            await Db.SaveChangesAsync(ct);
            take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
            take.TaskId = root.TaskId;
        }
        root.ReviewUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync(ct);
        var retake = await Service.Execute(root.TaskId, new AdvanceRequest("Review", 0, "retake"), ManagerUserId, false, ct);
        var child = await Db.WorkTasks.SingleAsync(t => t.TaskId == retake.Child!.TaskId, ct);
        Assert.Equal($"(Ghi âm lại) {root.Description ?? root.Domain}", child.Description);
        Assert.Equal(SpeakerUserId, (await Db.TaskScripts.SingleAsync(i => i.TaskId == child.TaskId, ct)).AssigneeUserId);
        Assert.Equal(partialPair ? 1 : 0, retake.Progress.PendingReview);
        var package = await ScriptAssignmentService.GetPackageAsync(SpeakerUserId, child.TaskId, ct);
        Assert.Empty(Assert.Single(package.Items).RetakeReasons!);
        var review = await Db.WorkTasks.SingleAsync(t => t.RecordingTaskId == child.TaskId, ct);
        Assert.Equal($"(Duyệt lại ghi âm) {root.Description ?? root.Domain}", review.Description);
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
        if (expired)
        {
            child.Deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
            root.RetakeUntil = child.Deadline;
        }
        await Db.SaveChangesAsync(ct);
        var early = new ChildRequest("Reserve", [new() { UserId = other.UserId, TargetQty = 1 }],
            root.ReserveUntil.Value, "early", [item.TaskScriptId]);
        await Assert.ThrowsAsync<UnprocessableException>(() => Service.Execute(root.TaskId, early, ManagerUserId, false, ct));
        var moved = await Service.Execute(root.TaskId, new AdvanceRequest("Retake", root.Version, "move"), ManagerUserId, false, ct);
        Assert.Equal("Reserve", moved.Stage);
        Assert.Equal(1, moved.Progress.UnassignedQty);
        Assert.Single((await Service.Page(root.TaskId, ManagerUserId, false, null, null, "Reserve", 1, 50, ct)).Items);
        Assert.Empty((await Service.Page(root.TaskId, ManagerUserId, false, null, null, "Retake", 1, 50, ct)).Items);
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
        Assert.Equal($"(Ghi âm lại) {root.Description ?? root.Domain}", result.Child!.Description);
        Assert.Equal($"(Duyệt lại ghi âm) {root.Description ?? root.Domain}",
            (await Db.WorkTasks.SingleAsync(t => t.RecordingTaskId == result.Child.TaskId, ct)).Description);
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
        Assert.Equal("Retake", root.CoordinationStage);
        Assert.Equal(WorkTaskStatus.InProgress, root.Status);
    }
}
