using System.Net.Http.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.WorkTasks;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Reviews;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Lô duyệt giao cho NHIỀU người, và lượt duyệt hiện trong lịch sử của người đọc.
///
/// Bản ghi cần ba lượt duyệt độc lập. Trước đây dòng task_recording bị đánh 'reviewed' ngay
/// lượt đầu, nên lô giao cho ba Reviewer thì người thứ hai gửi kèm taskId sẽ bị chặn — bản ghi
/// kẹt ở 1/3 và không bao giờ chốt, trong khi danh sách của chính lô đó vẫn liệt kê bản ghi là
/// duyệt được. Luật đúng: lô chỉ xong với một bản ghi khi không còn ai trong lô duyệt được nữa.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class SharedReviewTaskTests : IntegrationTestBase
{
    private readonly DatabaseFixture fixture;
    public SharedReviewTaskTests(DatabaseFixture fixture) : base(fixture, new ReviewClock()) => this.fixture = fixture;

    private sealed class ReviewClock : TimeProvider
    {
        public DateTimeOffset? Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now ?? DateTimeOffset.UtcNow;
    }

    [Theory]
    [InlineData(ReviewDecision.Approved)]
    [InlineData(ReviewDecision.Rejected)]
    public async Task FinalPairViaHttp(ReviewDecision decision)
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        root.CoordinationStage = "Retake";
        var reviewer = await CreateUserAsync(NewUniqueEmail("http"), RoleName.Reviewer);
        var (child, task, first) = await TaoConRetakeAsync(wave.WaveId, manager.UserId, root.TaskId,
            reviewer.UserId, SpeakerUserId, ct);
        var second = await CreateRecordingAsync(first.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        second.TaskId = child.TaskId;
        await Db.SaveChangesAsync(ct);
        var page = await ReviewService.GetTaskRecordingsAsync(task.TaskId, reviewer.UserId, new(), ct);
        Assert.False(Assert.Single(page.Items).Sibling!.CanReview);
        Db.TaskRecordings.Add(new() { TaskId = task.TaskId, RecordingId = second.RecordingId,
            Status = TaskRecordingStatus.Queued });
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();
        using var client = fixture.CreateClientWithAuth(await fixture.GetAccessTokenAsync(reviewer.Email));
        async Task<HttpResponseMessage> Vote(string id) =>
            await client.PostAsJsonAsync($"/api/recordings/{id}/reviews", new SubmitReviewRequest
            {
                Decision = decision,
                ExpectedRound = 1,
                TaskId = task.TaskId,
                RejectionReasonCodes = decision == ReviewDecision.Rejected ? ["background_noise"] : [],
                ChecklistVersion = ReviewChecklist.CurrentVersion,
                ChecklistResults = Checklist(decision)
            }, ct);
        using var a = await Vote(first.RecordingId);
        Assert.True(a.IsSuccessStatusCode, await a.Content.ReadAsStringAsync(ct));
        using var b = await Vote(second.RecordingId);
        if (decision == ReviewDecision.Approved)
            Assert.True(b.IsSuccessStatusCode, await b.Content.ReadAsStringAsync(ct));
        else
        {
            Assert.Equal(System.Net.HttpStatusCode.Conflict, b.StatusCode);
            Assert.Contains("recording_not_reviewable", await b.Content.ReadAsStringAsync(ct));
        }
        using var next = await client.GetAsync($"/api/reviewer/recordings/next?taskId={task.TaskId}", ct);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, next.StatusCode);
    }

    [Theory]
    [InlineData(ReviewDecision.Approved)]
    [InlineData(ReviewDecision.Rejected)]
    public async Task FinalPairOnlyOffersQueuedTakesAndHandlesSecondSubmission(ReviewDecision decision)
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        root.CoordinationStage = "Retake";
        var (child, task, first) = await TaoConRetakeAsync(wave.WaveId, manager.UserId, root.TaskId,
            ReviewerUserId, SpeakerUserId, ct);
        var second = await CreateRecordingAsync(first.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        second.TaskId = child.TaskId;
        await Db.SaveChangesAsync(ct);
        var page = await ReviewService.GetTaskRecordingsAsync(task.TaskId, ReviewerUserId, new(), ct);
        Assert.False(Assert.Single(page.Items).Sibling!.CanReview);
        Db.TaskRecordings.Add(new() { TaskId = task.TaskId, RecordingId = second.RecordingId,
            Status = TaskRecordingStatus.Queued });
        await Db.SaveChangesAsync(ct);
        await DuyetAsync(first.RecordingId, ReviewerUserId, task.TaskId, 1, ct, decision);
        if (decision == ReviewDecision.Approved)
            await DuyetAsync(second.RecordingId, ReviewerUserId, task.TaskId, 1, ct, decision);
        else
            Assert.Equal("recording_not_reviewable", (await Assert.ThrowsAsync<ConflictException>(() =>
                DuyetAsync(second.RecordingId, ReviewerUserId, task.TaskId, 1, ct, decision))).Code);
        Assert.Equal(decision == ReviewDecision.Approved ? 2 : 1,
            await Db.Reviews.CountAsync(r => r.TaskId == task.TaskId && r.ReviewerId == ReviewerUserId, ct));
        Assert.Null(await Reviews.GetNextForReviewerAsync(ReviewerUserId, task.TaskId, null, false, 3, null, ct));
    }

    [Fact]
    public async Task RetakesShareProgressAndRouteVotesToTheOwningTask()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var reviewer = await CreateUserAsync(NewUniqueEmail("retake-review"), RoleName.Reviewer);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 2, manager.UserId);
        var id = reviewer.UserId;

        async Task<(WorkTask Review, Recording Take)> AddAsync(long speaker)
        {
            var child = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
            child.ParentTaskId = root.TaskId;
            child.ChildKind = "Retake";
            var script = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
                "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", speaker);
            var take = await CreateRecordingAsync(script.ScriptId, speaker, SentenceVariant.CodeSwitching);
            take.TaskId = child.TaskId;
            var review = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, take.RecordingId, [id], 1, ct);
            review.RecordingTaskId = child.TaskId;
            await Db.SaveChangesAsync(ct);
            return (review, take);
        }

        var first = await AddAsync(SpeakerUserId);
        var second = await AddAsync((await CreateUserAsync(NewUniqueEmail("retake"), RoleName.Speaker)).UserId);
        var key = first.Review.TaskId;
        root.CoordinationStage = "Review";
        await Db.SaveChangesAsync(ct);
        Assert.Empty((await ReviewService.GetProgressAsync(id, ct)).ActiveTasks);
        Assert.Equal(2, (await ReviewService.GetTaskAsync(key, id, ct)).Summary.Progress.TargetQty);
        root.CoordinationStage = "Retake";
        await Db.SaveChangesAsync(ct);
        var duty = Assert.Single(await Tasks.GetDutiesAsync(manager.UserId, false, ct),
            d => d.TaskId == root.TaskId && d.UserId == id);
        Assert.True(duty.Doing);
        Assert.Equal(2, duty.Target);
        var initial = Assert.Single((await ReviewService.GetProgressAsync(id, ct)).ActiveTasks);
        Assert.Equal((key, 0, 2), (initial.TaskId, initial.Done, initial.TargetQty));
        var detail = await ReviewService.GetTaskAsync(second.Review.TaskId, id, ct);
        Assert.Equal(key, detail.Summary.TaskId);
        Assert.Equal(2, detail.Summary.Progress.TargetQty);
        var page = await ReviewService.GetTaskRecordingsAsync(key, id,
            new TaskReviewQuery { PageSize = 1, GroupBy = TaskReviewGrouping.Recording }, ct);
        Assert.Equal(2, page.Total);
        Assert.Single(page.Items);
        await Assert.ThrowsAsync<ForbiddenException>(() => ReviewService.GetTaskAsync(key, ReviewerUserId, ct));

        // The assignment exists before the second recording enters the review queue.
        var pending = await Db.TaskRecordings.SingleAsync(tr => tr.TaskId == second.Review.TaskId, ct);
        Db.TaskRecordings.Remove(pending);
        await Db.SaveChangesAsync(ct);
        await DuyetAsync(first.Take.RecordingId, id, key, 1, ct, ReviewDecision.Rejected);
        var waiting = Assert.Single((await ReviewService.GetProgressAsync(id, ct)).ActiveTasks);
        Assert.Equal((key, 1, 2), (waiting.TaskId, waiting.Done, waiting.TargetQty));
        Assert.Null(await Reviews.GetNextForReviewerAsync(id, key, null, false, 3, null, ct));
        root.CoordinationStage = "Reserve";
        await Db.SaveChangesAsync(ct);
        Assert.Empty((await ReviewService.GetProgressAsync(id, ct)).ActiveTasks);
        Assert.Equal(1, (await ReviewService.GetTaskAsync(key, id, ct)).Summary.Progress.Done);
        root.CoordinationStage = "Retake";
        Db.TaskRecordings.Add(pending);
        await Db.SaveChangesAsync(ct);
        var next = await Reviews.GetNextForReviewerAsync(id, key, null, false, 3, null, ct);
        Assert.Equal(second.Take.RecordingId, next?.RecordingId);
        await DuyetAsync(second.Take.RecordingId, id, key, 1, ct, ReviewDecision.Rejected);
        var completed = Assert.Single((await ReviewService.GetProgressAsync(id, ct)).ActiveTasks);
        Assert.Equal((key, 2, 2), (completed.TaskId, completed.Done, completed.TargetQty));
        Assert.True(await Db.Reviews.AnyAsync(v => v.TaskId == second.Review.TaskId && v.ReviewerId == id, ct));
        root.CoordinationStage = "Reserve";
        await Db.SaveChangesAsync(ct);
        Assert.Empty((await ReviewService.GetProgressAsync(id, ct)).ActiveTasks);
    }

    [Fact]
    public async Task RetakeGroup_StaysMergedPastDeadlineAndOutsideReviewStage()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var reviewer = await CreateUserAsync(NewUniqueEmail("retake-past"), RoleName.Reviewer);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 2, manager.UserId);
        var id = reviewer.UserId;

        var first = await TaoConRetakeAsync(wave.WaveId, manager.UserId, root.TaskId, id, SpeakerUserId, ct);
        var speaker2 = await CreateUserAsync(NewUniqueEmail("retake-past-sp"), RoleName.Speaker);
        var second = await TaoConRetakeAsync(wave.WaveId, manager.UserId, root.TaskId, id, speaker2.UserId, ct);
        var deadline = DateTimeOffset.UtcNow.AddDays(-1);
        root.FinalReviewUntil = deadline;
        root.CoordinationStage = "Reserve";
        first.Review.Deadline = deadline;
        second.Review.Deadline = deadline;
        await Db.SaveChangesAsync(ct);

        var detail = await ReviewService.GetTaskAsync(second.Review.TaskId, id, ct);
        Assert.Equal(first.Review.TaskId, detail.Summary.TaskId);
        Assert.Equal(2, detail.Summary.Progress.TargetQty);
        Assert.Equal(0, detail.Summary.Progress.Done);
        Assert.All(detail.Items, i => Assert.Contains(" · ", i.Preview));
        var page = await ReviewService.GetTaskRecordingsAsync(first.Review.TaskId, id,
            new TaskReviewQuery { PageSize = 10, GroupBy = TaskReviewGrouping.Recording }, ct);
        Assert.Equal(2, page.Total);
        Assert.NotNull(await Reviews.GetNextForReviewerAsync(id, first.Review.TaskId, null, false, 3, null, ct));
    }

    [Fact]
    public async Task UploadAndReviewerChangeKeepOneReservationPerReviewerForBothTakes()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        var panel = await CreateTaskAsync(wave.WaveId, TaskType.Review, 1, manager.UserId);
        panel.RecordingTaskId = source.TaskId;
        var reviewers = new List<long>();
        for (var i = 0; i < 4; i++)
            reviewers.Add((await CreateUserAsync(NewUniqueEmail("race"), RoleName.Reviewer)).UserId);
        var word = $"screen{Dau()}";
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]{word} [vi]đi.",
            $"[vi]Mở màn hình {Dau()}.", "ItTechnology", SpeakerUserId);
        Db.ScriptWords.Add(new() { ScriptId = script.ScriptId, WordPosition = 1, EnWord = word, ViWord = "màn hình" });
        var first = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        var second = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        first.TaskId = second.TaskId = source.TaskId;
        await Db.SaveChangesAsync(ct);
        SetTaskAssignmentsRequest Panel(long owner) => new()
        {
            Assignments = [new() { UserId = owner, TargetQty = 1 }, new() { UserId = reviewers[1], TargetQty = 1 },
                new() { UserId = reviewers[2], TargetQty = 0 }]
        };
        await TaskService.SetAssignmentsAsync(panel.TaskId, Panel(reviewers[0]), ct, manager.UserId);
        await CommitTestTransactionAsync();

        async Task Upload(Recording take)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await scope.ServiceProvider.GetRequiredService<ITaskProgressTracker>().OnRecordingSubmittedAsync(take, ct);
            await tx.CommitAsync(ct);
        }
        using var change = Services.CreateScope();
        await Task.WhenAll(Upload(first), change.ServiceProvider.GetRequiredService<ITaskService>()
            .SetAssignmentsAsync(panel.TaskId, Panel(reviewers[3]), ct, manager.UserId));
        await Upload(second);
        var slots = await Db.Set<ReviewPairSlot>().Where(s => s.TaskId == panel.TaskId).ToListAsync(ct);
        Assert.Equal(new[] { reviewers[1], reviewers[3] }.Order(), slots.Select(s => s.ReviewerId).Order());
        Assert.All(slots, s => Assert.Equal((SpeakerUserId, script.ScriptId), (s.SpeakerId, s.ScriptId)));
        Assert.Equal(2, await Db.TaskRecordings.CountAsync(q => q.TaskId == panel.TaskId, ct));
    }

    [Fact]
    public async Task ChangingQuotasRebalancesUnstartedPairs()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 3, manager.UserId);
        var task = await CreateTaskAsync(wave.WaveId, TaskType.Review, 3, manager.UserId);
        task.RecordingTaskId = source.TaskId;
        var id = task.TaskId;
        var rv = new List<long>();
        for (var i = 0; i < 3; i++)
            rv.Add((await CreateUserAsync(NewUniqueEmail("slot"), RoleName.Reviewer)).UserId);
        for (var i = 0; i < 3; i++)
        {
            var script = await CreateValidatedScriptAsync($"[vi]Mở [en]screen{Dau()} [vi]đi.",
                $"[vi]Mở màn hình {Dau()}.", "ItTechnology", SpeakerUserId);
            foreach (var variant in new[] { SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese })
            {
                var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, variant);
                take.TaskId = source.TaskId;
                Db.TaskRecordings.Add(new() { TaskId = id, RecordingId = take.RecordingId });
            }
        }
        await Db.SaveChangesAsync(ct);
        Task<TaskDetailDto> Assign(params int[] quotas) => TaskService.SetAssignmentsAsync(id, new()
        {
            Assignments = rv.Select((user, i) => new AssignmentQuotaRequest { UserId = user, TargetQty = quotas[i] }).ToList()
        }, ct, manager.UserId);
        await Assign(2, 2, 2);
        await Assign(1, 2, 3);
        var slots = await Db.Set<ReviewPairSlot>().AsNoTracking().Where(s => s.TaskId == id).ToListAsync(ct);
        Assert.Equal(new[] { 1, 2, 3 }, rv.Select(user => slots.Count(s => s.ReviewerId == user)));
        Assert.Equal(3, slots.GroupBy(s => s.ScriptId).Count());
        Assert.All(slots.GroupBy(s => s.ScriptId), pair => Assert.Equal(2, pair.Count()));

        // Two first votes cannot be moved to make room for a quota of one.
        var started = slots.Where(s => s.ReviewerId == rv[1]).Select(s => s.ScriptId).ToArray();
        var takes = await Db.Recordings.Where(t => t.TaskId == source.TaskId && started.Contains(t.ScriptId)
            && t.SentenceVariant == SentenceVariant.CodeSwitching).ToListAsync(ct);
        foreach (var take in takes)
            Db.Reviews.Add(new() { RecordingId = take.RecordingId, TaskId = id, ReviewerId = rv[1],
                Decision = ReviewDecision.Approved, ReviewRound = 1, ReviewedAt = DateTimeOffset.UtcNow });
        await Db.SaveChangesAsync(ct);
        var error = await Assert.ThrowsAsync<UnprocessableException>(() => Assign(2, 1, 3));
        Assert.Equal("recording_review_quota_must_match_target", error.Code);
        Assert.Equal(6, await Db.Set<ReviewPairSlot>().CountAsync(s => s.TaskId == id, ct));
    }

    [Fact]
    public async Task HandoffReservesExactly46Of100PairsAndKeepsOtherReviewers()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 100, manager.UserId);
        var task = await CreateTaskAsync(wave.WaveId, TaskType.Review, 100, manager.UserId);
        task.RecordingTaskId = source.TaskId;
        var id = task.TaskId;
        var rv = new List<long>();
        for (var i = 0; i < 4; i++)
            rv.Add((await CreateUserAsync(NewUniqueEmail("slot"), RoleName.Reviewer)).UserId);
        for (var i = 0; i < 100; i++)
        {
            var script = await CreateValidatedScriptAsync($"[vi]Mở [en]screen{Dau()} [vi]đi.",
                $"[vi]Mở màn hình {Dau()}.", "ItTechnology", SpeakerUserId);
            foreach (var variant in new[] { SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese })
            {
                var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, variant);
                take.TaskId = source.TaskId;
                Db.TaskRecordings.Add(new() { TaskId = id, RecordingId = take.RecordingId });
            }
        }
        await Db.SaveChangesAsync(ct);
        Task<TaskDetailDto> Assign(long third) => TaskService.SetAssignmentsAsync(id, new()
        {
            Assignments = [new() { UserId = rv[0] }, new() { UserId = rv[1] }, new() { UserId = third }]
        }, ct, manager.UserId);
        Task<List<string>> Slots(long user) => Db.Set<ReviewPairSlot>().AsNoTracking()
            .Where(s => s.TaskId == id && s.ReviewerId == user).OrderBy(s => s.ScriptId)
            .Select(s => s.ScriptId).ToListAsync(ct);
        await Assign(rv[2]);
        var first = await Slots(rv[0]);
        var second = await Slots(rv[1]);
        var third = await Slots(rv[2]);
        Assert.Equal((67, 67, 66), (first.Count, second.Count, third.Count));
        var done = third.Take(20).ToArray();
        var takes = await Db.Recordings.Where(r => r.TaskId == source.TaskId && done.Contains(r.ScriptId)).ToListAsync(ct);
        foreach (var take in takes)
            Db.Reviews.Add(new() { RecordingId = take.RecordingId, TaskId = id, ReviewerId = rv[2],
                Decision = ReviewDecision.Approved, ReviewRound = 1, ReviewedAt = DateTimeOffset.UtcNow });
        await Db.SaveChangesAsync(ct);
        var updated = await Assign(rv[3]);
        Assert.Equal(46, updated.Assignments.Single(a => a.UserId == rv[3]).TargetQty);
        Assert.Equal(first, await Slots(rv[0]));
        Assert.Equal(second, await Slots(rv[1]));
        Assert.Empty(await Slots(rv[2]));
        Assert.Equal(third.Skip(20), await Slots(rv[3]));
        var page = await ReviewService.GetTaskRecordingsAsync(id, rv[3], new() { OnlyReviewable = true }, ct);
        Assert.Equal(46, page.Total);
        var reserved = third[20];
        var excluded = first.Contains(reserved) ? rv[1] : rv[0];
        var recording = await Db.Recordings.FirstAsync(r => r.TaskId == source.TaskId && r.ScriptId == reserved, ct);
        await Assert.ThrowsAsync<ForbiddenException>(() => ReviewService.GetForReviewAsync(recording.RecordingId, excluded, ct));
        await Assert.ThrowsAsync<ForbiddenException>(() => DuyetAsync(recording.RecordingId, excluded, id, 1, ct));
        await DuyetAsync(recording.RecordingId, rv[3], id, 1, ct);
    }

    [Fact]
    public async Task LegacyVotesReserveSecondTakeWithoutUsingOtherReviewers()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 2, manager.UserId);
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]screen{Dau()} [vi]đi.",
            $"[vi]Mở màn hình {Dau()}.", "ItTechnology", SpeakerUserId);
        var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        take.TaskId = source.TaskId;
        var users = new List<long>();
        for (int i = 0; i < 4; i++)
            users.Add((await CreateUserAsync(NewUniqueEmail("legacy"), RoleName.Reviewer)).UserId);
        var task = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, take.RecordingId, [.. users], 2, ct);
        task.RecordingTaskId = source.TaskId;
        foreach (var a in await Db.TaskAssignments.Where(a => a.TaskId == task.TaskId).ToListAsync(ct))
            a.TargetQty = 1;
        await Db.SaveChangesAsync(ct);
        for (int i = 0; i < 2; i++)
            await DuyetAsync(take.RecordingId, users[i], task.TaskId, i + 1, ct);
        Assert.False(await Db.Set<ReviewPairSlot>().AnyAsync(s => s.TaskId == task.TaskId, ct));
        var sibling = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        sibling.TaskId = source.TaskId;
        Db.TaskRecordings.Add(new() { TaskId = task.TaskId, RecordingId = sibling.RecordingId });
        await Db.SaveChangesAsync(ct);
        await Tasks.AllocateIncomingPairAsync(task.TaskId, SpeakerUserId, script.ScriptId, ct);
        var other = await CreateValidatedScriptAsync($"[vi]Mở [en]file{Dau()} [vi]đi.",
            $"[vi]Mở tệp {Dau()}.", "ItTechnology", SpeakerUserId);
        await Tasks.AllocateIncomingPairAsync(task.TaskId, SpeakerUserId, other.ScriptId, ct);
        var slots = await Db.Set<ReviewPairSlot>().Where(s => s.TaskId == task.TaskId).ToListAsync(ct);
        Assert.Equal(users.Take(2), slots.Where(s => s.ScriptId == script.ScriptId).Select(s => s.ReviewerId).Order());
        Assert.Equal(users.Skip(2), slots.Where(s => s.ScriptId == other.ScriptId).Select(s => s.ReviewerId).Order());
    }

    [Fact]
    public async Task ZeroQuotaAllowsOnlyAnActualTieBreak()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 2, manager.UserId);
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]screen{Dau()} [vi]đi.",
            $"[vi]Mở màn hình {Dau()}.", "ItTechnology", SpeakerUserId);
        var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        take.TaskId = source.TaskId;
        var first = (await CreateUserAsync(NewUniqueEmail("first"), RoleName.Reviewer)).UserId;
        var next = (await CreateUserAsync(NewUniqueEmail("second"), RoleName.Reviewer)).UserId;
        var task = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, take.RecordingId,
            [first, next, ReviewerUserId], 2, ct);
        task.RecordingTaskId = source.TaskId;
        var sibling = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        sibling.TaskId = source.TaskId;
        Db.TaskRecordings.Add(new() { TaskId = task.TaskId, RecordingId = sibling.RecordingId });
        var myAssignment = await Db.TaskAssignments.SingleAsync(a => a.TaskId == task.TaskId &&
            a.UserId == ReviewerUserId, ct);
        myAssignment.TargetQty = 0;
        await Db.SaveChangesAsync(ct);
        await Tasks.AllocateIncomingPairAsync(task.TaskId, SpeakerUserId, script.ScriptId, ct);
        await Tasks.AllocateIncomingPairAsync(task.TaskId, SpeakerUserId, script.ScriptId, ct);
        Assert.Equal(2, await Db.Set<ReviewPairSlot>().CountAsync(s => s.TaskId == task.TaskId, ct));
        var id = take.RecordingId;
        Assert.Null(await Reviews.GetNextForReviewerAsync(ReviewerUserId, task.TaskId, null, false, 3, null, ct));
        await Assert.ThrowsAsync<ForbiddenException>(() => ReviewService.SubmitAsync(id, ReviewerUserId, new()
        {
            Decision = ReviewDecision.Approved, ExpectedRound = 1, ChecklistVersion = ReviewChecklist.CurrentVersion,
            ChecklistResults = Checklist(ReviewDecision.Approved)
        }, ct));
        await DuyetAsync(id, first, task.TaskId, 1, ct);
        Assert.Null(await Reviews.GetQueuedTaskRecordingAsync(task.TaskId, ReviewerUserId, id, ct));
        await DuyetAsync(id, next, task.TaskId, 2, ct, ReviewDecision.Rejected);
        Assert.NotNull(await Reviews.GetQueuedTaskRecordingAsync(task.TaskId, ReviewerUserId, id, ct));
        var result = await DuyetAsync(id, ReviewerUserId, task.TaskId, 3, ct, ReviewDecision.Rejected);
        Assert.Equal(RecordingStatus.Rejected, result.RecordingStatus);
        var credits = await Tasks.GetAssigneeSubmittedAsync(task.TaskId, TaskType.Review, ct);
        Assert.Equal(0, credits.GetValueOrDefault(ReviewerUserId));
        var replacement = await CreateUserAsync(NewUniqueEmail("replacement"), RoleName.Reviewer);
        await TaskService.SetAssignmentsAsync(task.TaskId, new()
        {
            Assignments = [new() { UserId = first, TargetQty = 2 }, new() { UserId = next, TargetQty = 2 },
                new() { UserId = replacement.UserId, TargetQty = 0 }]
        }, ct, manager.UserId);
    }

    [Fact]
    public async Task RetakeGroupStopsAtQuota()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var reviewer = await CreateUserAsync(NewUniqueEmail("retake-cap"), RoleName.Reviewer);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 2, manager.UserId);
        var id = reviewer.UserId;
        var (child, review, take) = await TaoConRetakeAsync(wave.WaveId, manager.UserId, root.TaskId, id, SpeakerUserId, ct);

        var script2 = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var take2 = await CreateRecordingAsync(script2.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        take2.TaskId = child.TaskId;
        Db.TaskRecordings.Add(new TaskRecording
        {
            TaskId = review.TaskId,
            RecordingId = take2.RecordingId,
            Status = TaskRecordingStatus.Queued
        });
        root.CoordinationStage = "Retake";
        await Db.SaveChangesAsync(ct);
        await DuyetAsync(take.RecordingId, id, review.TaskId, 1, ct, ReviewDecision.Rejected);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            DuyetAsync(take2.RecordingId, id, review.TaskId, 1, ct, ReviewDecision.Rejected));
        Assert.Null(await Reviews.GetNextForReviewerAsync(id, review.TaskId, null, false, 3, null, ct));
        var page = await ReviewService.GetTaskRecordingsAsync(review.TaskId, id,
            new TaskReviewQuery { OnlyReviewable = true }, ct);
        Assert.Empty(page.Items);
        var detail = await ReviewService.GetTaskAsync(review.TaskId, id, ct);
        Assert.Equal(1, detail.Summary.Progress.Done);
        Assert.Equal(100, detail.Summary.Progress.Percent);
    }

    [Theory]
    [InlineData(1, -1, false)]
    [InlineData(1, 0, true)]
    [InlineData(1, 1, true)]
    [InlineData(2, -1, true)]
    [InlineData(2, 0, false)]
    [InlineData(2, 1, false)]
    [InlineData(3, -1, false)]
    [InlineData(3, 0, true)]
    [InlineData(3, 1, true)]
    [InlineData(4, -1, true)]
    [InlineData(4, 0, false)]
    [InlineData(4, 1, false)]
    public async Task SubmitReview_RespectsSchedule(int day, int microseconds, bool allowed)
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var task = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        var script = await CreateValidatedScriptAsync("[vi]Mở [en]dashboard [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        take.TaskId = task.TaskId;
        var review = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, take.RecordingId, [ReviewerUserId], 1, ct);
        review.RecordingTaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var plan = new RecordingSchedule(start.AddDays(1).AddTicks(7), start.AddDays(2), start.AddDays(3), start.AddDays(4));
        await TaskService.ScheduleAsync(task.TaskId, plan, manager.UserId, false, ct);
        Db.ChangeTracker.Clear();
        var clock = (ReviewClock)Services.GetRequiredService<TimeProvider>();
        clock.Now = start.AddDays(day).AddMicroseconds(microseconds);
        var duty = Assert.Single(await Tasks.GetDutiesAsync(manager.UserId, false, ct),
            d => d.TaskId == task.TaskId && d.UserId == ReviewerUserId);
        Assert.Equal(allowed, duty.Doing);
        if (day == 1 && microseconds == 0)
        {
            Assert.Equal(2, duty.Stage);
            Assert.Equal(plan.ReviewUntil, duty.Deadline);
        }
        if (day == 2 && microseconds == 0)
            await TaskService.ScheduleAsync(task.TaskId, plan with { FinalReviewUntil = start.AddDays(5) },
                manager.UserId, false, ct);

        Task<SubmitReviewResult> Submit() => DuyetAsync(take.RecordingId, ReviewerUserId, review.TaskId, 1, ct);
        if (allowed)
            Assert.Equal(1, (await Submit()).Round);
        else
            Assert.Equal("review_stage_closed", (await Assert.ThrowsAsync<ConflictException>(Submit)).Code);
    }

    private ISpeakerRoundsService Rounds =>
        Scope.ServiceProvider.GetRequiredService<ISpeakerRoundsService>();

    private static string Dau() => Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task RecordingSchedule_RequiresTimeAfterVietnamMidnight()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var task = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        var start = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2));
        task.StartDate = start;
        await Db.SaveChangesAsync(ct);
        var midnight = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7));
        var plan = new RecordingSchedule(midnight, midnight.AddDays(1), midnight.AddDays(2), midnight.AddDays(3));
        await Assert.ThrowsAsync<UnprocessableException>(() =>
            TaskService.ScheduleAsync(task.TaskId, plan, manager.UserId, false, ct));
        await TaskService.ScheduleAsync(task.TaskId, plan with { RecordingUntil = midnight.AddMicroseconds(1) },
            manager.UserId, false, ct);
    }

    [Fact]
    public async Task RecordingSchedule_EnforcesWindowsOwnershipAndExtension()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var task = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        var id = task.TaskId;
        var now = DateTimeOffset.UtcNow;
        var plan = new RecordingSchedule(now.AddDays(1), now.AddDays(2), now.AddDays(3), now.AddDays(4));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            TaskService.ScheduleAsync(id, plan, ReviewerUserId, false, ct));
        await Assert.ThrowsAsync<UnprocessableException>(() =>
            TaskService.ScheduleAsync(id, plan with { ReviewUntil = plan.RecordingUntil }, manager.UserId, false, ct));
        var result = await TaskService.ScheduleAsync(id, plan, manager.UserId, false, ct);
        Assert.Equal("Recording", result.Stage);
        Assert.True(await Reviews.IsReviewStageBlockedAsync(id, ct));
        Assert.False(await Tasks.IsHardLockedAsync(id, now, ct));
        Assert.True(await Tasks.IsHardLockedAsync(id, plan.RecordingUntil, ct));
        Assert.False(await Tasks.IsHardLockedAsync(id, plan.ReviewUntil, ct));
        Assert.True(await Tasks.IsHardLockedAsync(id, plan.RetakeUntil, ct));
        var extension = plan with { RecordingUntil = plan.RecordingUntil.AddHours(2) };
        await TaskService.ScheduleAsync(id, extension, manager.UserId, false, ct);
        Assert.False(await Tasks.IsHardLockedAsync(id, plan.RecordingUntil, ct));
        task.RecordingUntil = now.AddHours(-1);
        await Db.SaveChangesAsync(ct);
        Assert.False(await Reviews.IsReviewStageBlockedAsync(id, ct));
        var review = await TaskService.ScheduleAsync(id, null, manager.UserId, false, ct);
        Assert.Equal("Review", review.Stage);
        task.Status = WorkTaskStatus.Cancelled;
        await Db.SaveChangesAsync(ct);
        var cancelled = await TaskService.ScheduleAsync(id, null, manager.UserId, false, ct);
        Assert.Equal("Cancelled", cancelled.Stage);
        Assert.Equal(review.Schedule, cancelled.Schedule);
        Assert.Equal("task_cancelled", (await Assert.ThrowsAsync<ConflictException>(() =>
            TaskService.ScheduleAsync(id, extension, manager.UserId, false, ct))).Code);
    }

    [Fact]
    public async Task RejectAudio_RequiresReasonAndValidAssignment()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreateValidatedScriptAsync("[vi]Mở [en]dashboard [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        var id = take.RecordingId;
        var blank = await Assert.ThrowsAsync<UnprocessableException>(() =>
            ReviewService.RejectAudioAsync(id, ReviewerUserId, new() { RejectionReasonCodes = [" "] }, ct));
        Assert.Equal("rejection_reason_required", blank.Code);
        await Assert.ThrowsAsync<UnprocessableException>(() =>
            ReviewService.DiscardPairAsync(id, ReviewerUserId, new() { RejectionReasonCodes = [" "] }, ct));
        var denied = await Assert.ThrowsAsync<ForbiddenException>(() =>
            ReviewService.RejectAudioAsync(id, ReviewerUserId,
                new() { TaskId = long.MaxValue, RejectionReasonCodes = ["background_noise"] }, ct));
        Assert.Equal("task_not_reviewable", denied.Code);
        Assert.Equal(RecordingStatus.PendingReview, await Reviews.GetRecordingStatusAsync(id, ct));
    }

    [Fact]
    public async Task GeneralQueueSkipsAnotherReviewersLinkedWorkButAllowsSpotChecks()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        var speaker = await CreateUserAsync(NewUniqueEmail("queue-speaker"), RoleName.Speaker);
        var other = await CreateUserAsync(NewUniqueEmail("queue-reviewer"), RoleName.Reviewer);
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var take = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        take.TaskId = source.TaskId;
        var task = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, take.RecordingId, [ReviewerUserId], 1, ct);
        task.RecordingTaskId = source.TaskId;
        await Db.SaveChangesAsync(ct);

        Task<Recording?> Next(long user) => Reviews.GetNextForReviewerAsync(user, null, speaker.UserId, false, 3, null, ct);
        Assert.Equal(take.RecordingId, (await Next(ReviewerUserId))?.RecordingId);
        Assert.Null(await Next(other.UserId));

        var free = await CreateValidatedScriptAsync($"[vi]Mở [en]file{Dau()} [vi]giúp mình.",
            "[vi]Mở tệp giúp mình.", "ItTechnology", SpeakerUserId);
        var spot = await CreateRecordingAsync(free.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        Assert.Equal(spot.RecordingId, (await Next(other.UserId))?.RecordingId);
    }

    [Fact]
    public async Task ClosedQueueEntryRemainsInHistoryForNewReviewer()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var first = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        var second = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        var task = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, first.RecordingId, [ReviewerUserId], 2, ct);
        Db.TaskRecordings.Add(new TaskRecording { TaskId = task.TaskId, RecordingId = second.RecordingId,
            Status = TaskRecordingStatus.Queued });
        await Db.SaveChangesAsync(ct);
        await DuyetAsync(first.RecordingId, ReviewerUserId, task.TaskId, 1, ct);
        var other = await CreateUserAsync(NewUniqueEmail("later-reviewer"), RoleName.Reviewer);
        Db.TaskAssignments.Add(new TaskAssignment { TaskId = task.TaskId, UserId = other.UserId, TargetQty = 1,
            AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
        await Db.SaveChangesAsync(ct);

        async Task<int> CountAsync(bool onlyReviewable) =>
            (await ReviewService.GetTaskRecordingsAsync(task.TaskId, other.UserId,
                new TaskReviewQuery { OnlyReviewable = onlyReviewable, GroupBy = TaskReviewGrouping.Recording }, ct)).Total;
        Assert.Equal(2, await CountAsync(false));
        Assert.Equal(1, await CountAsync(true));
        Assert.Equal(second.RecordingId, (await ReviewService.GetNextAsync(other.UserId, task.TaskId, null, false, ct))?.RecordingId);
    }

    [Fact]
    public async Task Review_HardDeadlineAppliesEvenWhenTaskIdIsOmitted()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var script = await CreateValidatedScriptAsync("[vi]Mở [en]dashboard [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var speaker = await CreateUserAsync(NewUniqueEmail("deadline-speaker"), RoleName.Speaker);
        var take = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var id = take.RecordingId;
        var task = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, id, [ReviewerUserId], 1, ct);
        task.Deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        task.EnforceDeadline = true;
        await Db.SaveChangesAsync(ct);
        async Task<bool> IsDoingAsync() => Assert.Single(await Tasks.GetDutiesAsync(manager.UserId, false, ct),
            d => d.TaskId == task.TaskId && d.UserId == ReviewerUserId).Doing;
        Assert.False(await IsDoingAsync());
        async Task<int> CountAsync(bool onlyReviewable) =>
            (await ReviewService.GetTaskRecordingsAsync(task.TaskId, ReviewerUserId,
                new TaskReviewQuery { OnlyReviewable = onlyReviewable }, ct)).Total;
        Assert.Null(await ReviewService.GetNextAsync(ReviewerUserId, task.TaskId, null, false, ct));
        Assert.Null(await ReviewService.GetNextAsync(ReviewerUserId, null, speaker.UserId, false, ct));
        Assert.Equal(0, await CountAsync(true));
        Assert.Equal(1, await CountAsync(false));
        var expired = await Assert.ThrowsAsync<ConflictException>(() =>
            DuyetAsync(id, ReviewerUserId, task.TaskId, 1, ct));
        Assert.Equal("task_deadline_passed", expired.Code);
        var implicitTask = await Assert.ThrowsAsync<ConflictException>(() =>
            ReviewService.RejectAudioAsync(id, ReviewerUserId,
                new() { RejectionReasonCodes = ["background_noise"] }, ct));
        Assert.Equal(expired.Code, implicitTask.Code);
        task.EnforceDeadline = false;
        await Db.SaveChangesAsync(ct);
        Assert.True(await IsDoingAsync());
        Assert.NotNull(await ReviewService.GetNextAsync(ReviewerUserId, task.TaskId, null, false, ct));
        Assert.NotNull(await ReviewService.GetNextAsync(ReviewerUserId, null, speaker.UserId, false, ct));
        Assert.Equal(1, await CountAsync(true));
        Assert.Equal(1, (await DuyetAsync(id, ReviewerUserId, task.TaskId, 1, ct)).Round);
    }

    private static Dictionary<string, bool?> Checklist(ReviewDecision decision) => new()
    {
        ["transcript_match"] = decision != ReviewDecision.Rejected,
        ["language_tags"] = true,
        ["audio_qc"] = true,
        ["speech_clarity"] = true,
        ["background_noise"] = true,
        ["pronunciation"] = true
    };

    private Task<TaskRecordingStatus> TrangThaiLoAsync(long taskId, string recordingId, CancellationToken ct) =>
        Db.TaskRecordings.AsNoTracking()
            .Where(tr => tr.TaskId == taskId && tr.RecordingId == recordingId)
            .Select(tr => tr.Status)
            .SingleAsync(ct);

    /// <summary>Đợt + Task Manager phụ trách — lược đồ không cho tạo nhiệm vụ khi đợt chưa có ai phụ trách.</summary>
    private async Task<(AppUser Manager, Wave Wave)> TaoDotAsync(string dau, CancellationToken ct)
    {
        var manager = await CreateUserAsync($"tm-{dau}@test.local", RoleName.TaskManager);

        var wave = await CreateWaveAsync($"Đợt duyệt {dau}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), manager.UserId);

        wave.AssignedTo = manager.UserId;
        await Db.SaveChangesAsync(ct);

        return (manager, wave);
    }

    private async Task<WorkTask> TaoLoDuyetAsync(
        long waveId, long managerId, string recordingId, long[] reviewerIds,
        int targetQty, CancellationToken ct)
    {
        var task = await CreateTaskAsync(waveId, TaskType.Review, targetQty,
            managerId, DateTimeOffset.UtcNow.AddDays(10));

        Db.TaskRecordings.Add(new TaskRecording
        {
            TaskId = task.TaskId,
            RecordingId = recordingId,
            Status = TaskRecordingStatus.Queued
        });

        foreach (var reviewerId in reviewerIds)
        {
            Db.TaskAssignments.Add(new TaskAssignment
            {
                TaskId = task.TaskId,
                UserId = reviewerId,
                AssignmentStatus = AssignmentStatus.Active,
                AssignedAt = DateTimeOffset.UtcNow
            });
        }

        await Db.SaveChangesAsync(ct);
        return task;
    }

    private async Task<(WorkTask Child, WorkTask Review, Recording Take)> TaoConRetakeAsync(
        long waveId, long managerId, long rootId, long reviewerId, long speakerId, CancellationToken ct)
    {
        var child = await CreateTaskAsync(waveId, TaskType.Recording, 1, managerId);
        child.ParentTaskId = rootId;
        child.ChildKind = "Retake";
        var word = $"dashboard{Dau()}";
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]{word} [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", speakerId);
        Db.ScriptWords.Add(new ScriptWord { ScriptId = script.ScriptId, WordPosition = 1,
            EnWord = word, ViWord = "bảng điều khiển" });
        var take = await CreateRecordingAsync(script.ScriptId, speakerId, SentenceVariant.CodeSwitching);
        take.TaskId = child.TaskId;
        var review = await TaoLoDuyetAsync(waveId, managerId, take.RecordingId, [reviewerId], 1, ct);
        review.RecordingTaskId = child.TaskId;
        await Db.SaveChangesAsync(ct);
        return (child, review, take);
    }

    [Fact]
    public async Task FourRoundsBudgetThreeReviewersAndExcludePriorVoters()
    {
        var ct = TestContext.Current.CancellationToken;
        await SystemConfigService.UpdateAsync(ConfigKeys.ReviewRoundsRequired, "4", AdminUserId, ct);
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 10, manager.UserId);
        var users = new List<long> { ReviewerUserId };
        for (int i = 0; i < 4; i++)
            users.Add((await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: $"Four rounds {i}")).UserId);
        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = wave.WaveId, TaskType = TaskType.Review, RecordingTaskId = source.TaskId,
            TargetQty = 10, Deadline = DateTimeOffset.UtcNow.AddDays(7), AssigneeUserIds = users.Take(4).ToList()
        }, manager.UserId, false, ct);
        Assert.Equal(30, task.Assignments.Sum(a => a.TargetQty));
        var id = task.Summary.TaskId;
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        take.TaskId = source.TaskId;
        Db.TaskRecordings.Add(new TaskRecording { TaskId = id, RecordingId = take.RecordingId });
        await Db.SaveChangesAsync(ct);
        await DuyetAsync(take.RecordingId, users[0], id, 1, ct);
        await DuyetAsync(take.RecordingId, users[1], id, 2, ct);
        var updated = await TaskService.AssignAsync(id, [users.Last()], ct, manager.UserId);
        Assert.Equal(3, updated.Assignments.Sum(a => a.TargetQty));
        Assert.All(updated.Assignments, a => Assert.InRange(a.TargetQty!.Value, 0, 1));
        Assert.All(users.Take(2), user => Assert.Equal(1, updated.Assignments.Single(a => a.UserId == user).TargetQty));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task PanelChangeIncludesOutstandingSecondReviews(bool replace, bool manual)
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 10, manager.UserId);
        var users = new List<long> { ReviewerUserId };
        for (var n = 0; n < 3; n++)
            users.Add((await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: $"Panel {n}")).UserId);
        WorkTask? review = null;
        for (var n = 0; n < 4; n++)
        {
            var script = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
                "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
            var cs = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
            var vi = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
            cs.TaskId = vi.TaskId = source.TaskId;
            if (review == null)
            {
                review = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, cs.RecordingId, users.Take(3).ToArray(), 10, ct);
                review.RecordingTaskId = source.TaskId;
            }
            else Db.TaskRecordings.Add(new TaskRecording { TaskId = review.TaskId, RecordingId = cs.RecordingId });
            Db.TaskRecordings.Add(new TaskRecording { TaskId = review.TaskId, RecordingId = vi.RecordingId });
            await Db.SaveChangesAsync(ct);
            if (n < 2) await DuyetAsync(cs.RecordingId, ReviewerUserId, review.TaskId, 1, ct);
            if (n == 0) await DuyetAsync(vi.RecordingId, ReviewerUserId, review.TaskId, 1, ct);
        }
        var id = review!.TaskId;
        if (manual)
        {
            // One complete pair and one single vote. The latter still needs a reviewer.
            var request = new SetTaskAssignmentsRequest
            {
                Assignments = [new() { UserId = users[0], TargetQty = 5 },
                    new() { UserId = users[1], TargetQty = 8 }, new() { UserId = users[2] }]
            };
            var belowDone = request with
            {
                Assignments = [request.Assignments[0] with { TargetQty = 0 },
                    request.Assignments[1] with { TargetQty = 10 }, request.Assignments[2] with { TargetQty = 10 }]
            };
            var error = await Assert.ThrowsAsync<UnprocessableException>(() =>
                TaskService.SetAssignmentsAsync(id, belowDone, ct, manager.UserId));
            Assert.Equal("recording_review_quota_must_match_target", error.Code);
            var manualPanel = await TaskService.SetAssignmentsAsync(id, request, ct, manager.UserId);
            Assert.Equal(7, manualPanel.Assignments.Single(a => a.UserId == users[2]).TargetQty);
            var changed = await TaskService.SetAssignmentsAsync(id, new()
            {
                Assignments = users.Skip(1).Select(u => new AssignmentQuotaRequest { UserId = u }).ToList()
            }, ct, manager.UserId);
            Assert.Equal(8, changed.Assignments.Single(a => a.UserId == users[1]).TargetQty);
            Assert.Equal(7, changed.Assignments.Single(a => a.UserId == users[2]).TargetQty);
            Assert.Equal(4, changed.Assignments.Single(a => a.UserId == users[3]).TargetQty);
            Assert.Equal(3, await Db.Reviews.CountAsync(v => v.TaskId == id && v.ReviewerId == users[0], ct));
            Assert.False(await Reviews.IsActiveReviewTaskOfAsync(id, users[0], ct));
            return;
        }
        var detail = replace
            ? await TaskService.SetAssignmentsAsync(id, new SetTaskAssignmentsRequest
                { Assignments = users.Select(u => new AssignmentQuotaRequest { UserId = u }).ToList() }, ct, manager.UserId)
            : await TaskService.AssignAsync(id, [users.Last()], ct, manager.UserId);
        // Both started pairs need another reviewer, even when both variants have a vote.
        Assert.Equal(3, detail.Assignments.Single(a => a.UserId == ReviewerUserId).TargetQty);
        Assert.Equal(new int?[] { 1, 2, 2 }, detail.Assignments.Where(a => a.UserId != ReviewerUserId)
            .Select(a => a.TargetQty).Order().ToArray());
        Assert.Equal(3, await Db.Reviews.CountAsync(v => v.TaskId == id, ct));
        var retry = await TaskService.SetAssignmentsAsync(id, new()
            { Assignments = users.Select(u => new AssignmentQuotaRequest { UserId = u }).ToList() }, ct, manager.UserId);
        Assert.Equal(8, retry.Assignments.Sum(a => a.TargetQty));
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("reject")]
    [InlineData("remove")]
    public async Task LinkedReviewCountsOneSentencePerReviewer(string action)
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 4, manager.UserId);
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var cs = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        cs.TaskId = vi.TaskId = source.TaskId;
        var task = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, cs.RecordingId, [ReviewerUserId], 4, ct);
        task.RecordingTaskId = source.TaskId;
        Db.TaskRecordings.Add(new TaskRecording { TaskId = task.TaskId, RecordingId = vi.RecordingId,
            Status = TaskRecordingStatus.Queued });
        await Db.SaveChangesAsync(ct);

        async Task Check(int expected)
        {
            var progress = Assert.Single((await ReviewService.GetProgressAsync(ReviewerUserId, ct)).ActiveTasks,
                p => p.TaskId == task.TaskId);
            Assert.Equal(4, progress.TargetQty);
            Assert.Equal(expected, progress.Done);
            var row = (await Tasks.GetRowAsync(task.TaskId, ct))!;
            Assert.Equal(expected, Assert.Single(row.Assignees).Done);
            var detail = await ReviewService.GetTaskAsync(task.TaskId, ReviewerUserId, ct);
            var self = Assert.Single(detail.Summary.Assignees);
            Assert.Equal(expected, self.CompletedReviews);
            Assert.Equal(0.6m * expected, self.SuggestedMinimum);
            Assert.False(self.BelowMinimum);
        }

        await Check(0);
        var duties = await Tasks.GetDutiesAsync(manager.UserId, false, ct);
        Assert.Contains(duties, d => d.TaskId == source.TaskId && d.UserId == ReviewerUserId && d.Doing);
        var mixed = await ReviewService.GetNextAsync(ReviewerUserId, task.TaskId, -1, false, ct);
        Assert.Equal(SpeakerUserId, mixed?.SpeakerId);
        if (action == "remove")
            await ReviewService.RejectAudioAsync(cs.RecordingId, ReviewerUserId,
                new() { TaskId = task.TaskId, RejectionReasonCodes = ["background_noise"] }, ct);
        else if (action == "reject")
            await DuyetAsync(cs.RecordingId, ReviewerUserId, task.TaskId, 1, ct, ReviewDecision.Rejected);
        else
        {
            await DuyetAsync(cs.RecordingId, ReviewerUserId, task.TaskId, 1, ct);
            await Check(0);
            await DuyetAsync(vi.RecordingId, ReviewerUserId, task.TaskId, 1, ct);
        }
        await Check(1);
        if (action != "approve")
        {
            Assert.Null(await Reviews.GetQueuedTaskRecordingAsync(task.TaskId, ReviewerUserId, vi.RecordingId, ct));
            Assert.Null(await Reviews.GetNextForReviewerAsync(ReviewerUserId, task.TaskId, null, false, 3, null, ct));
        }
    }

    [Fact]
    public async Task LinkedReview_PreviousRejectionDoesNotBlockRetake()
    {
        var ct = TestContext.Current.CancellationToken;
        var (manager, wave) = await TaoDotAsync(Dau(), ct);
        var source = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 1, manager.UserId);
        var script = await CreateValidatedScriptAsync($"[vi]Mở [en]dashboard{Dau()} [vi]giúp mình.",
            "[vi]Mở bảng điều khiển giúp mình.", "ItTechnology", SpeakerUserId);
        var first = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        first.TaskId = source.TaskId;
        var other = await CreateUserAsync(NewUniqueEmail("retake"), RoleName.Reviewer);
        var task = await TaoLoDuyetAsync(wave.WaveId, manager.UserId, first.RecordingId,
            [ReviewerUserId, other.UserId], 1, ct);
        task.RecordingTaskId = source.TaskId;
        await Db.SaveChangesAsync(ct);
        await DuyetAsync(first.RecordingId, ReviewerUserId, task.TaskId, 1, ct, ReviewDecision.Rejected);
        await DuyetAsync(first.RecordingId, other.UserId, task.TaskId, 2, ct, ReviewDecision.Rejected);

        var retake = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        retake.TaskId = source.TaskId;
        Db.TaskRecordings.Add(new TaskRecording { TaskId = task.TaskId, RecordingId = retake.RecordingId,
            Status = TaskRecordingStatus.Queued });
        await Db.SaveChangesAsync(ct);
        await DuyetAsync(retake.RecordingId, ReviewerUserId, task.TaskId, 1, ct);
        var result = await DuyetAsync(retake.RecordingId, other.UserId, task.TaskId, 2, ct);
        Assert.Equal(RecordingStatus.Approved, result.RecordingStatus);
    }

    private Task<SubmitReviewResult> DuyetAsync(
        string recordingId, long reviewerId, long taskId, int vong, CancellationToken ct,
        ReviewDecision quyetDinh = ReviewDecision.Approved) =>
        ReviewService.SubmitAsync(recordingId, reviewerId, new SubmitReviewRequest
        {
            Decision = quyetDinh,
            ExpectedRound = vong,
            TaskId = taskId,
            RejectionReasonCodes = quyetDinh == ReviewDecision.Rejected ? ["background_noise"] : [],
            ChecklistVersion = ReviewChecklist.CurrentVersion,
            ChecklistResults = Checklist(quyetDinh)
        }, ct);

    [Fact]
    public async Task BanConLaiLoiQc_ReviewerKhongTheDuyetBanDangCho()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair-qc"), RoleName.Speaker);
        var reviewer = await CreateUserAsync(NewUniqueEmail("pair-qc-rv"), RoleName.Reviewer);
        var script = await CreateValidatedScriptAsync(
            "[vi]Mở [en]dashboard [vi]giúp mình.", "[vi]Mở bảng điều khiển giúp mình.",
            "ItTechnology", speaker.UserId);
        var cs = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        vi.Status = RecordingStatus.QcFailed;
        await Db.SaveChangesAsync(ct);

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            ReviewService.SubmitAsync(cs.RecordingId, reviewer.UserId, new SubmitReviewRequest
            {
                Decision = ReviewDecision.Approved,
                ExpectedRound = 1,
                ChecklistVersion = ReviewChecklist.CurrentVersion,
                ChecklistResults = Checklist(ReviewDecision.Approved)
            }, ct));

        Assert.Equal("pair_qc_failed", error.Code);
        Assert.Empty(await Db.Reviews.Where(r => r.RecordingId == cs.RecordingId).ToListAsync(ct));
    }

    /// <summary>
    /// Ba Reviewer cùng một lô duyệt đủ ba vòng cho một bản ghi. Đây chính là tình huống đội
    /// frontend gặp: 0/3 thì ai duyệt cũng được, 1/3 thì những người còn lại bị báo lỗi.
    /// </summary>
    [Fact]
    public async Task BaNguoiMotLo_DuyetDuDuocBaVong_LoChiXongODuoiCung()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-{dau}@test.local", RoleName.Speaker);

        var rv1 = await CreateUserAsync($"rv1-{dau}@test.local", RoleName.Reviewer);
        var rv2 = await CreateUserAsync($"rv2-{dau}@test.local", RoleName.Reviewer);
        var rv3 = await CreateUserAsync($"rv3-{dau}@test.local", RoleName.Reviewer);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Em nhớ [en]upload{dau} [vi]tài liệu nhé.", $"[vi]Em nhớ tải tài liệu lên nhé {dau}.",
            "ItTechnology", speaker.UserId);

        var recording = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);

        var task = await TaoLoDuyetAsync(
            wave.WaveId, manager.UserId, recording.RecordingId,
            [rv1.UserId, rv2.UserId, rv3.UserId], 1, ct);

        var vong1 = await DuyetAsync(recording.RecordingId, rv1.UserId, task.TaskId, 1, ct);
        Assert.Equal(1, vong1.Round);
        Assert.False(vong1.IsFinal);

        // Mấu chốt: lô vẫn còn chờ, vì hai người kia chưa bỏ phiếu.
        Assert.Equal(TaskRecordingStatus.Queued, await TrangThaiLoAsync(task.TaskId, recording.RecordingId, ct));

        // Phiếu thứ hai NGƯỢC phiếu đầu: 1-1 thì chưa bên nào quá bán, nên mới có vòng ba.
        var vong2 = await DuyetAsync(
            recording.RecordingId, rv2.UserId, task.TaskId, 2, ct, ReviewDecision.Rejected);
        Assert.Equal(2, vong2.Round);
        Assert.False(vong2.IsFinal);
        Assert.Equal(TaskRecordingStatus.Queued, await TrangThaiLoAsync(task.TaskId, recording.RecordingId, ct));

        var vong3 = await DuyetAsync(recording.RecordingId, rv3.UserId, task.TaskId, 3, ct);

        Assert.Equal(3, vong3.Round);
        Assert.True(vong3.IsFinal, "Hai phiếu đạt trên ba vòng là quá bán, trigger phải chốt.");
        Assert.Equal(RecordingStatus.Approved, vong3.RecordingStatus);

        // Hết người duyệt được và bản ghi đã chốt — giờ lô mới xong với bản ghi này.
        Assert.Equal(TaskRecordingStatus.Reviewed, await TrangThaiLoAsync(task.TaskId, recording.RecordingId, ct));
    }

    /// <summary>
    /// Lô giao cho MỘT người thì không đổi so với trước: người đó duyệt xong là lô hết việc
    /// với bản ghi đó, dù bản ghi còn chờ hai lượt nữa từ nơi khác.
    /// </summary>
    [Fact]
    public async Task MotNguoiMotLo_DuyetXongLaLoHetViecVoiBanGhiDo()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-{dau}@test.local", RoleName.Speaker);
        var reviewer = await CreateUserAsync($"rv-{dau}@test.local", RoleName.Reviewer);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Chiều nay nhóm mình [en]meeting{dau} [vi]nhé.", $"[vi]Chiều nay nhóm mình họp nhé {dau}.",
            "ItTechnology", speaker.UserId);

        var recording = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);

        var task = await TaoLoDuyetAsync(
            wave.WaveId, manager.UserId, recording.RecordingId, [reviewer.UserId], 1, ct);

        var ketQua = await DuyetAsync(recording.RecordingId, reviewer.UserId, task.TaskId, 1, ct);

        Assert.False(ketQua.IsFinal);
        Assert.Equal(TaskRecordingStatus.Reviewed, await TrangThaiLoAsync(task.TaskId, recording.RecordingId, ct));
    }

    /// <summary>
    /// Hai phiếu giống nhau trên ba vòng là quá bán — chốt NGAY, không bắt người đọc chờ lượt
    /// thứ ba vốn không lật được kết quả. Lô cũng xong theo, và lượt thứ ba bị từ chối.
    /// </summary>
    [Fact]
    public async Task HaiPhieuTuChoi_ChotTruotNgay_KhongChoLuotThuBa()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-{dau}@test.local", RoleName.Speaker);
        var rv1 = await CreateUserAsync($"rv1-{dau}@test.local", RoleName.Reviewer);
        var rv2 = await CreateUserAsync($"rv2-{dau}@test.local", RoleName.Reviewer);
        var rv3 = await CreateUserAsync($"rv3-{dau}@test.local", RoleName.Reviewer);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Tối nay bên kỹ thuật sẽ [en]update{dau} [vi]máy chủ.",
            $"[vi]Tối nay bên kỹ thuật sẽ cập nhật máy chủ {dau}.",
            "ItTechnology", speaker.UserId);

        var recording = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);

        var task = await TaoLoDuyetAsync(
            wave.WaveId, manager.UserId, recording.RecordingId,
            [rv1.UserId, rv2.UserId, rv3.UserId], 1, ct);

        var vong1 = await DuyetAsync(
            recording.RecordingId, rv1.UserId, task.TaskId, 1, ct, ReviewDecision.Rejected);
        Assert.False(vong1.IsFinal);

        var vong2 = await DuyetAsync(
            recording.RecordingId, rv2.UserId, task.TaskId, 2, ct, ReviewDecision.Rejected);

        Assert.True(vong2.IsFinal, "Hai phiếu từ chối trên ba vòng là quá bán.");
        Assert.Equal(RecordingStatus.Rejected, vong2.RecordingStatus);

        // Lô hết việc với bản ghi này, dù người thứ ba chưa bỏ phiếu. Là Skipped chứ không
        // phải Reviewed vì bản ghi bị LOẠI: lượt duyệt của nó không còn đóng góp cho chỉ tiêu
        // của lô nữa (TEAM_010, yêu cầu 4.2 — chỉ tiêu phải tụt khi bản ghi bị loại).
        Assert.Equal(TaskRecordingStatus.Skipped, await TrangThaiLoAsync(task.TaskId, recording.RecordingId, ct));

        // Mỗi request thật có DbContext riêng, còn test dùng chung một cái — không xoá bộ nhớ
        // theo dõi thì service đọc lại đúng thực thể cũ và không thấy trạng thái trigger vừa ghi.
        Db.ChangeTracker.Clear();

        var muon = await Assert.ThrowsAsync<ConflictException>(
            () => DuyetAsync(recording.RecordingId, rv3.UserId, task.TaskId, 3, ct, ReviewDecision.Approved));
        Assert.Equal("recording_not_reviewable", muon.Code);
    }

    /// <summary>
    /// Lịch sử ghi âm hiện lượt duyệt NGAY, không chờ bản ghi chốt — và lượt từ chối không kèm
    /// bình luận vẫn có lý do để hiện (ghép từ mã lý do đã chọn).
    /// </summary>
    [Fact]
    public async Task LichSuGhiAm_HienLuotDuyetKhiChuaChot_KemLyDoVaSoVong()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-{dau}@test.local", RoleName.Speaker);
        var reviewer = await CreateUserAsync($"rv-{dau}@test.local", RoleName.Reviewer);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Nhớ gửi [en]report{dau} [vi]trước hạn nhé.", $"[vi]Nhớ gửi báo cáo trước hạn nhé {dau}.",
            "ItTechnology", speaker.UserId);

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);

        var task = await TaoLoDuyetAsync(
            wave.WaveId, manager.UserId, cs.RecordingId, [reviewer.UserId], 2, ct);

        // Từ chối KHÔNG kèm bình luận: lý do phải lấy từ mã đã chọn, nếu không FE nhận null.
        await ReviewService.SubmitAsync(cs.RecordingId, reviewer.UserId, new SubmitReviewRequest
        {
            Decision = ReviewDecision.Rejected,
            ExpectedRound = 1,
            RejectionReasonCodes = ["background_noise"],
            TaskId = task.TaskId,
            ChecklistVersion = ReviewChecklist.CurrentVersion,
            ChecklistResults = Checklist(ReviewDecision.Rejected)
        }, ct);

        var trang = await Rounds.GetRecordingHistoryAsync(
            speaker.UserId, new SpeakerHistoryQuery { PageSize = 50 }, ct);

        var dong = Assert.Single(trang.Items, i => i.ScriptId == script.ScriptId);

        Assert.Equal(3, dong.RoundsRequired);

        // Bản vi chưa ai duyệt, nên tiến độ của CẶP vẫn là 0 — cặp chỉ xong khi cả hai bản xong.
        Assert.Equal(0, dong.ReviewedRounds);

        var luot = Assert.Single(dong.Reviews);
        Assert.Equal(1, luot.Round);
        Assert.Equal("Rejected", luot.Decision);
        Assert.Equal(cs.RecordingId, luot.RecordingId);
        Assert.NotNull(luot.ReviewedAt);
        Assert.False(string.IsNullOrWhiteSpace(luot.Reason), "Từ chối không có bình luận thì phải ghép lý do đã chọn.");

        // Bản ghi vẫn đang chờ hai lượt nữa — lượt duyệt hiện ra không có nghĩa là đã chốt.
        Assert.Equal(RecordingStatus.PendingReview, dong.Status);
        Assert.Equal(vi.RecordingId, dong.ViRecordingId);

        // Bản đã bỏ nhãn để Speaker đọc được ngay trong lịch sử.
        Assert.DoesNotContain("[vi]", dong.CsPlain);
        Assert.DoesNotContain("[en]", dong.CsPlain);
        Assert.Contains($"report{dau}", dong.CsPlain);
        Assert.DoesNotContain("[", dong.ViPlain);
        Assert.Contains("báo cáo", dong.ViPlain);
    }

    /// <summary>
    /// `groupBy=pair` gom hai bản của một cặp vào MỘT dòng. Mặc định mỗi bản một dòng, nên màn
    /// hình nào vẽ mỗi dòng thành một thẻ cặp sẽ thấy cặp nào cũng hiện hai lần — đúng chỗ đội
    /// frontend báo. Dòng gom phải mang bản đang cần tay người duyệt, không phải bản bất kỳ.
    /// </summary>
    [Fact]
    public async Task GomTheoCap_MoiCapMotDong_MangBanDangCanDuyet()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-gom-{dau}@test.local", RoleName.Speaker);
        var reviewer = await CreateUserAsync($"rv-gom-{dau}@test.local", RoleName.Reviewer);

        var task = await CreateTaskAsync(wave.WaveId, TaskType.Review, 4,
            manager.UserId, DateTimeOffset.UtcNow.AddDays(10));

        Db.TaskAssignments.Add(new TaskAssignment
        {
            TaskId = task.TaskId,
            UserId = reviewer.UserId,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow
        });

        var scriptIds = new List<string>();
        var nguoiCuaBanGhi = new Dictionary<string, long>();

        foreach (var i in new[] { 1, 2 })
        {
            var script = await CreateValidatedScriptAsync(
                $"[vi]Cả nhóm đã [en]deploy{dau}{i} [vi]xong rồi.",
                $"[vi]Cả nhóm đã triển khai xong rồi {dau}{i}.",
                "ItTechnology", speaker.UserId);

            scriptIds.Add(script.ScriptId);

            foreach (var variant in new[] { SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese })
            {
                var recording = await CreateRecordingAsync(script.ScriptId, speaker.UserId, variant);
                nguoiCuaBanGhi[recording.RecordingId] = speaker.UserId;

                Db.TaskRecordings.Add(new TaskRecording
                {
                    TaskId = task.TaskId,
                    RecordingId = recording.RecordingId,
                    Status = TaskRecordingStatus.Queued
                });
            }
        }

        // Người thứ hai đọc CÙNG câu 1: đó là một cặp nữa, không phải bản phụ của cặp đầu.
        var speaker2 = await CreateUserAsync($"sp-gom2-{dau}@test.local", RoleName.Speaker);
        Recording? cs2 = null;

        foreach (var variant in new[] { SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese })
        {
            var recording = await CreateRecordingAsync(scriptIds[0], speaker2.UserId, variant);
            nguoiCuaBanGhi[recording.RecordingId] = speaker2.UserId;
            if (variant == SentenceVariant.CodeSwitching) cs2 = recording;

            Db.TaskRecordings.Add(new TaskRecording
            {
                TaskId = task.TaskId,
                RecordingId = recording.RecordingId,
                Status = TaskRecordingStatus.Queued
            });
        }

        await Db.SaveChangesAsync(ct);

        // groupBy=recording: ba cặp ra SÁU dòng — hình dạng cũ, giờ phải hỏi đích danh.
        var theoBanGhi = await ReviewService.GetTaskRecordingsAsync(
            task.TaskId, reviewer.UserId,
            new TaskReviewQuery { PageSize = 50, GroupBy = TaskReviewGrouping.Recording }, ct);

        Assert.Equal(6, theoBanGhi.Total);
        Assert.Equal(6, theoBanGhi.Items.Count);
        Assert.Equal(2, theoBanGhi.Items.Select(i => i.ScriptId).Distinct().Count());
        Assert.Equal(2, theoBanGhi.Items.Select(i => i.SpeakerId).Distinct().Count());

        // MẶC ĐỊNH gom theo cặp: ba cặp ra BA dòng, và tổng cũng đếm theo cặp.
        var theoCap = await ReviewService.GetTaskRecordingsAsync(
            task.TaskId, reviewer.UserId, new TaskReviewQuery { PageSize = 50 }, ct);

        Assert.Equal(3, theoCap.Total);
        Assert.Equal(3, theoCap.Items.Count);
        Assert.Equal(2, theoCap.Items.Select(i => i.ScriptId).Distinct().Count());
        Assert.Equal(
            new HashSet<long> { speaker.UserId, speaker2.UserId },
            theoCap.Items.Select(i => i.SpeakerId).ToHashSet());

        foreach (var dong in theoCap.Items)
        {
            // Dòng mang bản duyệt được ngay, và bản còn lại nằm trong sibling với trạng thái riêng.
            Assert.True(dong.CanReview);
            Assert.Equal(ReviewBlocker.None, dong.Blocker);

            var kia = Assert.IsType<ReviewSiblingDto>(dong.Sibling);
            Assert.NotEqual(dong.SentenceVariant, kia.SentenceVariant);
            Assert.NotEqual(dong.RecordingId, kia.RecordingId);
            Assert.False(kia.MyReviewDone);
            Assert.True(kia.CanReview);

            // Cả hai ô phải là bản của CÙNG người đọc — đây là chỗ hai người chung câu bị trộn.
            Assert.Equal(dong.SpeakerId, nguoiCuaBanGhi[dong.RecordingId]);
            Assert.Equal(dong.SpeakerId, nguoiCuaBanGhi[kia.RecordingId]);
        }

        // Mở thẳng một bản cũng phải ghép đúng cặp của người đó, không lấy bản mới nhất của người khác.
        var mo = await ReviewService.GetForReviewAsync(cs2!.RecordingId, reviewer.UserId, ct);

        Assert.Equal(speaker2.UserId, mo.SpeakerId);
        Assert.All(
            mo.Pair.Where(v => v.RecordingId.Length > 0),
            v => Assert.Equal(speaker2.UserId, nguoiCuaBanGhi[v.RecordingId]));
    }

    /// <summary>
    /// Từ chối là từ chối CẢ CẶP: bản còn lại cũng bị loại để người đọc thu lại nguyên cặp.
    /// Ca khó nhất ở đây — bản còn lại ĐÃ ĐẠT rồi vẫn phải bị gỡ, vì cặp chỉ dùng được khi có
    /// đủ hai bản cùng một giọng; giữ lại nửa đã đạt thì nửa mới thu sẽ lệch điều kiện thu.
    /// </summary>
    [Fact]
    public async Task TuChoiMotBan_BanConLaiDuDaDat_CungBiLoaiDeThuLaiCaCap()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-cap-{dau}@test.local", RoleName.Speaker);
        var rv1 = await CreateUserAsync($"rv1-cap-{dau}@test.local", RoleName.Reviewer);
        var rv2 = await CreateUserAsync($"rv2-cap-{dau}@test.local", RoleName.Reviewer);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Làm ơn mở [en]Teams{dau} [vi]giúp em.", $"[vi]Làm ơn mở ứng dụng giúp em {dau}.",
            "ItTechnology", speaker.UserId);

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);

        var task = await TaoLoDuyetAsync(
            wave.WaveId, manager.UserId, cs.RecordingId, [rv1.UserId, rv2.UserId], 2, ct);

        Db.TaskRecordings.Add(new TaskRecording
        {
            TaskId = task.TaskId,
            RecordingId = vi.RecordingId,
            Status = TaskRecordingStatus.Queued
        });
        await Db.SaveChangesAsync(ct);

        // Bản thuần Việt được duyệt ĐẠT trước: hai phiếu là quá bán, chốt ngay.
        await DuyetAsync(vi.RecordingId, rv1.UserId, task.TaskId, 1, ct);
        var detail = await ReviewService.GetForReviewAsync(cs.RecordingId, rv1.UserId, ct);
        var sibling = Assert.Single(detail.Pair, item => item.RecordingId == vi.RecordingId);
        Assert.Equal(1, sibling.ReviewsDone);
        Assert.True(sibling.MyReviewDone);
        Assert.Equal(1, detail.Round);
        var viChot = await DuyetAsync(vi.RecordingId, rv2.UserId, task.TaskId, 2, ct);

        Assert.Equal(RecordingStatus.Approved, viChot.RecordingStatus);

        // Rồi bản chen tiếng Anh bị từ chối.
        await DuyetAsync(cs.RecordingId, rv1.UserId, task.TaskId, 1, ct, ReviewDecision.Rejected);
        var csChot = await DuyetAsync(cs.RecordingId, rv2.UserId, task.TaskId, 2, ct, ReviewDecision.Rejected);

        Assert.Equal(RecordingStatus.Rejected, csChot.RecordingStatus);

        // Bản đã đạt bị gỡ theo cặp, có ghi rõ ai gỡ và vì sao.
        Db.ChangeTracker.Clear();
        var viSau = await Db.Recordings.AsNoTracking()
            .SingleAsync(r => r.RecordingId == vi.RecordingId, ct);

        Assert.Equal(RecordingStatus.Rejected, viSau.Status);
        Assert.NotNull(viSau.DiscardedAt);
        Assert.Equal(rv2.UserId, viSau.DiscardedBy);
        Assert.Contains(cs.RecordingId, viSau.DiscardNote!, StringComparison.Ordinal);

        // Câu vẫn còn dùng được — chỉ hai bản thu bị gỡ, không phải loại câu khỏi kho.
        var cauSau = await Db.Scripts.AsNoTracking()
            .SingleAsync(s => s.ScriptId == script.ScriptId, ct);
        Assert.Equal(ScriptStatus.Validated, cauSau.Status);

        // Người đọc nợ lại CẢ HAI bản: không bản nào của cặp còn hiệu lực.
        var conHieuLuc = await Db.Recordings.AsNoTracking()
            .CountAsync(r => r.ScriptId == script.ScriptId &&
                        (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved), ct);
        Assert.Equal(0, conHieuLuc);
    }

    /// <summary>
    /// Bản ghi bị từ chối vì "đọc thiếu / sai văn bản" là lỗi của BẢN GHI, không phải của câu:
    /// câu phải ở nguyên `Validated` để người đọc thu lại ngay.
    ///
    /// Trước V12, lý do đó thuộc nhóm `content` nên trigger đẩy câu về `PendingValidation`, và
    /// tầng ghi âm chặn "chỉ thu âm được câu đã duyệt nội dung" — người đọc kẹt, không thu lại
    /// được bản nào. Câu viết sai thật thì đi đường đề xuất báo lỗi / sửa câu.
    /// </summary>
    [Fact]
    public async Task TuChoiVoiLyDoDocSai_CauVanValidated_ThuLaiDuocNgay()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-nd-{dau}@test.local", RoleName.Speaker);
        var rv1 = await CreateUserAsync($"rv1-nd-{dau}@test.local", RoleName.Reviewer);
        var rv2 = await CreateUserAsync($"rv2-nd-{dau}@test.local", RoleName.Reviewer);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Cô giáo dặn cả lớp vào [en]Coursera{dau} [vi]trước thứ Sáu.",
            $"[vi]Cô giáo dặn cả lớp vào trang học trước thứ Sáu {dau}.",
            "ItTechnology", speaker.UserId);

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);

        var task = await TaoLoDuyetAsync(
            wave.WaveId, manager.UserId, cs.RecordingId, [rv1.UserId, rv2.UserId], 1, ct);

        // Hai phiếu từ chối với đúng lý do thuộc nhóm nội dung.
        foreach (var (reviewer, vong) in new[] { (rv1, 1), (rv2, 2) })
        {
            await ReviewService.SubmitAsync(cs.RecordingId, reviewer.UserId, new SubmitReviewRequest
            {
                Decision = ReviewDecision.Rejected,
                ExpectedRound = vong,
                RejectionReasonCodes = ["content_mismatch"],
                TaskId = task.TaskId,
                ChecklistVersion = ReviewChecklist.CurrentVersion,
                ChecklistResults = Checklist(ReviewDecision.Rejected)
            }, ct);
        }

        Db.ChangeTracker.Clear();

        var banGhi = await Db.Recordings.AsNoTracking()
            .SingleAsync(r => r.RecordingId == cs.RecordingId, ct);
        Assert.Equal(RecordingStatus.Rejected, banGhi.Status);

        // Mấu chốt: câu KHÔNG bị đẩy về duyệt nội dung.
        var cauSau = await Db.Scripts.AsNoTracking()
            .SingleAsync(s => s.ScriptId == script.ScriptId, ct);
        Assert.Equal(ScriptStatus.Validated, cauSau.Status);

        // Mục trong task thu âm cũng còn đó để người đọc thu lại.
        var muc = await Db.TaskScripts.AsNoTracking()
            .SingleOrDefaultAsync(ts => ts.ScriptId == script.ScriptId, ct);
        if (muc is not null) Assert.NotEqual(TaskScriptStatus.Rejected, muc.Status);
    }

    /// <summary>
    /// Danh sách "câu chờ ghi âm lại" phải trả MỘT dòng cho mỗi cặp, kèm cả hai bản thu cũ.
    /// Từ khi từ chối là từ chối cả cặp, trả theo từng bản thu làm cặp nào cũng hiện hai dòng
    /// trùng nội dung — đúng chỗ đội frontend báo.
    /// </summary>
    [Fact]
    public async Task DanhSachChoThuLai_MotCapMotDong_KemCaHaiBanCu()
    {
        var ct = TestContext.Current.CancellationToken;
        var dau = Dau();

        var (manager, wave) = await TaoDotAsync(dau, ct);
        var speaker = await CreateUserAsync($"sp-cho-{dau}@test.local", RoleName.Speaker);
        var other = await CreateUserAsync($"sp-cho2-{dau}@test.local", RoleName.Speaker);
        var rv1 = await CreateUserAsync($"rv1-cho-{dau}@test.local", RoleName.Reviewer);
        var rv2 = await CreateUserAsync($"rv2-cho-{dau}@test.local", RoleName.Reviewer);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Hôm nay mình cần cài đặt [en]Excel{dau} [vi]cho kịp giờ.",
            $"[vi]Hôm nay mình cần cài đặt bảng tính cho kịp giờ {dau}.",
            "ItTechnology", speaker.UserId);

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);

        var task = await TaoLoDuyetAsync(
            wave.WaveId, manager.UserId, cs.RecordingId, [rv1.UserId, rv2.UserId], 2, ct);
        var recordingTask = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 2, manager.UserId);
        cs.TaskId = recordingTask.TaskId;
        vi.TaskId = recordingTask.TaskId;
        Db.TaskAssignments.AddRange(new[] { speaker.UserId, other.UserId }.Select(userId => new TaskAssignment
        {
            TaskId = recordingTask.TaskId,
            UserId = userId,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow,
            TargetQty = 1
        }));
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = recordingTask.TaskId,
            ScriptId = script.ScriptId,
            AssigneeUserId = speaker.UserId,
            Status = TaskScriptStatus.Pending,
            IncludedAt = DateTimeOffset.UtcNow
        });

        Db.TaskRecordings.Add(new TaskRecording
        {
            TaskId = task.TaskId,
            RecordingId = vi.RecordingId,
            Status = TaskRecordingStatus.Queued
        });
        await Db.SaveChangesAsync(ct);

        // Hai phiếu từ chối chốt bản cs; bản vi bị gỡ theo cặp.
        await DuyetAsync(cs.RecordingId, rv1.UserId, task.TaskId, 1, ct, ReviewDecision.Rejected);
        await DuyetAsync(cs.RecordingId, rv2.UserId, task.TaskId, 2, ct, ReviewDecision.Rejected);

        Db.ChangeTracker.Clear();

        var originalPackage = await ScriptAssignmentService.GetPackageAsync(speaker.UserId, recordingTask.TaskId, ct);
        Assert.Equal(SpeakerScriptStatus.Pending, Assert.Single(originalPackage.Items).Status);
        Assert.Empty((await ScriptAssignmentService.GetPackageAsync(other.UserId, recordingTask.TaskId, ct)).Items);

        // Người thứ hai cũng bị từ chối đúng câu đó, bản mới hơn. Danh sách của người thứ nhất
        // không được lấy bản của người thứ hai chỉ vì nó mới hơn.
        var csKhac = await CreateRecordingAsync(script.ScriptId, other.UserId, SentenceVariant.CodeSwitching);
        var viKhac = await CreateRecordingAsync(script.ScriptId, other.UserId, SentenceVariant.PureVietnamese);
        csKhac.Status = RecordingStatus.Rejected;
        viKhac.Status = RecordingStatus.Rejected;
        csKhac.RecordedAt = DateTimeOffset.UtcNow.AddMinutes(1);
        viKhac.RecordedAt = DateTimeOffset.UtcNow.AddMinutes(1);
        await Db.SaveChangesAsync(ct);

        var cho = await Rounds.GetRejectedAsync(speaker.UserId, 20, ct);

        // MỘT dòng cho cả cặp, không phải hai — và là cặp của chính người hỏi.
        var dong = Assert.Single(cho, x => x.ScriptId == script.ScriptId);

        Assert.Contains("Excel", dong.CsText, StringComparison.Ordinal);
        Assert.Contains("bảng tính", dong.ViText, StringComparison.Ordinal);
        Assert.DoesNotContain("[vi]", dong.CsPlain);
        Assert.DoesNotContain("[en]", dong.CsPlain);
        Assert.Contains($"Excel{dau}", dong.CsPlain);
        Assert.DoesNotContain("[", dong.ViPlain);

        // Nợ cả hai bản, và cả hai bản cũ đều có mặt để nghe lại.
        Assert.Equal(
            [SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese],
            dong.RemainingVariants);

        Assert.Equal(cs.RecordingId, dong.Cs!.RecordingId);
        Assert.Equal(vi.RecordingId, dong.Vi!.RecordingId);

        // Câu vẫn duyệt rồi nên thu lại được ngay — V12.
        Assert.Equal(ScriptStatus.Validated, dong.ScriptStatus);
        Assert.True(dong.CanRecord);
    }
}
