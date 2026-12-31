using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Quota theo từng người nhận task và luồng tạo task thu âm duy nhất cho chiến dịch.
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class TaskAssignmentQuotaTests : IntegrationTestBase
{
    public TaskAssignmentQuotaTests(DatabaseFixture fixture) : base(fixture)
    {
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ReviewItems_RejectInvalidIdBeforeLookup(string? invalidId)
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Review, 1, ManagerUserId);
        var error = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.AddItemsAsync(
            task.TaskId, new AddTaskItemsRequest { Ids = ["unknown", invalidId!] }, ct, ManagerUserId));
        Assert.Equal("invalid_item_id", error.Code);
    }

    [Fact]
    public async Task WaveRecordingTask_GoiLai_KhongTaoTaskThuHai()
    {
        var ct = TestContext.Current.CancellationToken;
        var request = new CreateRecordingTaskRequest
        {
            TargetQty = 2000,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(30)
        };

        var first = await WaveService.GetOrCreateRecordingTaskAsync(
            WaveId, request, autoFill: false, ManagerUserId, isAdmin: false, ct);
        var second = await WaveService.GetOrCreateRecordingTaskAsync(
            WaveId, request, autoFill: false, ManagerUserId, isAdmin: false, ct);

        Assert.Equal(first.Summary.TaskId, second.Summary.TaskId);
        Assert.Equal(TaskType.Recording, second.Summary.TaskType);
        Assert.Equal(WaveId, second.Summary.WaveId);
        Assert.Equal(2000, second.Summary.Progress.TargetQty);
        Assert.Equal("Test Wave", second.Summary.Description);

        var count = await Db.WorkTasks.CountAsync(
            t => t.WaveId == WaveId && t.TaskType == TaskType.Recording, ct);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task AddItems_CauBiTuChoiVanCoTheThuLai()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = await CreateUserWithBuilderAsync(RoleName.Speaker, NewUniqueEmail("add-owner"), "Add Owner");
        var assignee = await CreateUserWithBuilderAsync(RoleName.Speaker, NewUniqueEmail("add-assignee"), "Add Assignee");

        var script = await CreateValidatedScriptAsync(
            "[vi]Câu [en]add [vi]này", "[vi]Câu add này",
            "ItTechnology", owner.UserId);

        var rejected = await CreateRecordingAsync(script.ScriptId, owner.UserId, SentenceVariant.CodeSwitching);
        rejected.Status = RecordingStatus.Rejected;
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        Db.TaskAssignments.Add(new TaskAssignment
        {
            TaskId = task.TaskId, UserId = assignee.UserId,
            AssignmentStatus = AssignmentStatus.Active, AssignedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);

        var result = await TaskService.AddItemsAsync(task.TaskId,
            new AddTaskItemsRequest { Ids = [script.ScriptId] }, ct, ManagerUserId);

        Assert.Equal(1, result.Added);
        Assert.Contains(result.Task.Items, item => item.Id == script.ScriptId);
    }

    [Fact]
    public async Task SetAssignments_ThayDanhSach_ChiaQuotaVaGiuLichSu()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Review, 10, ManagerUserId);
        var reviewers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer A"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer B"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer C")
        };

        var detail = await TaskService.SetAssignmentsAsync(
            task.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments =
                [
                    new AssignmentQuotaRequest { UserId = reviewers[0].UserId },
                    new AssignmentQuotaRequest { UserId = reviewers[1].UserId },
                    new AssignmentQuotaRequest { UserId = reviewers[2].UserId }
                ]
            },
            ct, ManagerUserId, isAdmin: false);

        Assert.Equal(4, QuotaOf(detail, reviewers[0].UserId));
        Assert.Equal(3, QuotaOf(detail, reviewers[1].UserId));
        Assert.Equal(3, QuotaOf(detail, reviewers[2].UserId));

        // Giữ reviewer B với quota 6, để trống reviewer A -> phần còn lại 4.
        detail = await TaskService.SetAssignmentsAsync(
            task.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments =
                [
                    new AssignmentQuotaRequest { UserId = reviewers[1].UserId, TargetQty = 6 },
                    new AssignmentQuotaRequest { UserId = reviewers[0].UserId }
                ]
            },
            ct, ManagerUserId, isAdmin: false);

        Assert.Equal(4, QuotaOf(detail, reviewers[0].UserId));
        Assert.Equal(6, QuotaOf(detail, reviewers[1].UserId));

        var active = detail.Assignments.Where(a => a.Status == AssignmentStatus.Active).ToList();
        Assert.Equal(2, active.Count);
        Assert.DoesNotContain(active, a => a.UserId == reviewers[2].UserId);

        var reassigned = Assert.Single(
            detail.Assignments,
            a => a.UserId == reviewers[2].UserId && a.Status == AssignmentStatus.Reassigned);
        Assert.Equal(3, reassigned.TargetQty);
    }

    [Fact]
    public async Task Assign_ThemNguoi_ChiaLaiQuotaCaNhom()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Review, 10, ManagerUserId);
        var reviewers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer D"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer E"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer F")
        };

        var detail = await TaskService.AssignAsync(
            task.TaskId, [reviewers[0].UserId, reviewers[1].UserId],
            ct, ManagerUserId, isAdmin: false);

        Assert.Equal(5, QuotaOf(detail, reviewers[0].UserId));
        Assert.Equal(5, QuotaOf(detail, reviewers[1].UserId));

        detail = await TaskService.AssignAsync(
            task.TaskId, [reviewers[2].UserId], ct, ManagerUserId, isAdmin: false);

        var quotas = new[]
        {
            QuotaOf(detail, reviewers[0].UserId),
            QuotaOf(detail, reviewers[1].UserId),
            QuotaOf(detail, reviewers[2].UserId)
        }.Order().ToArray();

        Assert.Equal([3, 3, 4], quotas);
        Assert.Equal(10, quotas.Sum());
    }

    [Fact]
    public async Task SetAssignments_DatDuQuotaNhungTongKhacChiTieu_BaoLoi()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Review, 10, ManagerUserId);
        var reviewers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer G"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Reviewer H")
        };

        // Thiếu 1: tổng 9 nhưng chỉ tiêu 10.
        var thieu = await Assert.ThrowsAsync<UnprocessableException>(() =>
            TaskService.SetAssignmentsAsync(
                task.TaskId,
                new SetTaskAssignmentsRequest
                {
                    Assignments =
                    [
                        new AssignmentQuotaRequest { UserId = reviewers[0].UserId, TargetQty = 4 },
                        new AssignmentQuotaRequest { UserId = reviewers[1].UserId, TargetQty = 5 }
                    ]
                },
                ct, ManagerUserId, isAdmin: false));

        Assert.Equal("assignment_quota_not_equal_target", thieu.Code);

        // Thừa 1: tổng 11, vượt chỉ tiêu.
        var thua = await Assert.ThrowsAsync<UnprocessableException>(() =>
            TaskService.SetAssignmentsAsync(
                task.TaskId,
                new SetTaskAssignmentsRequest
                {
                    Assignments =
                    [
                        new AssignmentQuotaRequest { UserId = reviewers[0].UserId, TargetQty = 4 },
                        new AssignmentQuotaRequest { UserId = reviewers[1].UserId, TargetQty = 7 }
                    ]
                },
                ct, ManagerUserId, isAdmin: false));

        Assert.Equal("assignment_quota_exceeds_target", thua.Code);
    }

    [Fact]
    public async Task Assign_TaskThuAm_MoiSpeakerNhanQuotaRieng()
    {
        var ct = TestContext.Current.CancellationToken;
        var scriptIds = new List<string>();

        for (var i = 0; i < 4; i++)
        {
            var script = await CreateValidatedScriptAsync(
                $"[vi]Em nên [en]scan{i} [vi]tài liệu này.",
                $"[vi]Em nên quét tài liệu này {i}.",
                "ItTechnology", AdminUserId);

            scriptIds.Add(script.ScriptId);
        }

        var created = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            Description = "Quota riêng cho Speaker",
            TargetQty = 4,
            Deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, ManagerUserId, false, ct);

        await TaskService.AddItemsAsync(
            created.Summary.TaskId,
            new AddTaskItemsRequest { Ids = scriptIds },
            ct, ManagerUserId, isAdmin: false);

        var speakers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Speaker Q1"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Speaker Q2")
        };

        var detail = await TaskService.AssignAsync(
            created.Summary.TaskId, [speakers[0].UserId, speakers[1].UserId],
            ct, ManagerUserId, isAdmin: false);

        Assert.Equal(2, QuotaOf(detail, speakers[0].UserId));
        Assert.Equal(2, QuotaOf(detail, speakers[1].UserId));
    }

    [Fact]
    public async Task CreateRecording_WithAssignees_10Target3Speakers_4_3_3_AndQueueIsolation()
    {
        var ct = TestContext.Current.CancellationToken;
        var scriptIds = new List<string>();
        for (var i = 0; i < 10; i++)
        {
            var s = await CreateValidatedScriptAsync(
                $"[vi]Em [en]test{i} [vi]câu này.", $"[vi]Em câu này {i}.", "ItTechnology", AdminUserId);
            scriptIds.Add(s.ScriptId);
        }
        var speakers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp A"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp B"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp C")
        };

        var detail = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            Description = "Ghi âm 10 cặp 3 người",
            TargetQty = 10,
            Deadline = DateTimeOffset.UtcNow.AddDays(7),
            AssigneeUserIds = [speakers[0].UserId, speakers[1].UserId, speakers[2].UserId]
        }, ManagerUserId, false, ct);

        Assert.Equal(10, detail.Summary.Progress.TargetQty);
        Assert.Equal(3, detail.Assignments.Count(a => a.Status == AssignmentStatus.Active));
        Assert.Equal(4, QuotaOf(detail, speakers[0].UserId));
        Assert.Equal(3, QuotaOf(detail, speakers[1].UserId));
        Assert.Equal(3, QuotaOf(detail, speakers[2].UserId));

        var items = await Db.TaskScripts
            .Where(ts => ts.TaskId == detail.Summary.TaskId)
            .ToListAsync(ct);
        Assert.Equal(10, items.Count);
        Assert.Equal(4, items.Count(i => i.AssigneeUserId == speakers[0].UserId));
        Assert.Equal(3, items.Count(i => i.AssigneeUserId == speakers[1].UserId));
        Assert.Equal(3, items.Count(i => i.AssigneeUserId == speakers[2].UserId));
    }

    [Fact]
    public async Task CreateReview_WithAssignees_10Target3Reviewers_4_3_3_EmptyQueue()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Rv A"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Rv B"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Rv C")
        };
        var detail = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Review,
            Description = "Duyệt 10 bản ghi 3 người",
            TargetQty = 10,
            Deadline = DateTimeOffset.UtcNow.AddDays(7),
            AssigneeUserIds = [reviewers[0].UserId, reviewers[1].UserId, reviewers[2].UserId]
        }, ManagerUserId, false, ct);

        Assert.Equal(3, detail.Assignments.Count(a => a.Status == AssignmentStatus.Active));
        Assert.Equal(4, QuotaOf(detail, reviewers[0].UserId));
        Assert.Equal(3, QuotaOf(detail, reviewers[1].UserId));
        Assert.Equal(3, QuotaOf(detail, reviewers[2].UserId));
    }

    [Fact]
    public async Task CreateContribution_WithSpeakersAndReviewers_SplitsTargetAcrossAllAssignees()
    {
        var ct = TestContext.Current.CancellationToken;
        var speakers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Contribution speaker A"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Contribution speaker B")
        };
        var reviewers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Contribution reviewer A"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Contribution reviewer B"),
            await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Contribution reviewer C")
        };

        var detail = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Contribution,
            TargetQty = 1500,
            Deadline = DateTimeOffset.UtcNow.AddDays(7),
            AssigneeUserIds = [.. speakers.Select(s => s.UserId), .. reviewers.Select(r => r.UserId)]
        }, ManagerUserId, false, ct);

        Assert.Equal(300, QuotaOf(detail, speakers[0].UserId));
        Assert.Equal(300, QuotaOf(detail, speakers[1].UserId));
        Assert.Equal(300, QuotaOf(detail, reviewers[0].UserId));
        Assert.Equal(300, QuotaOf(detail, reviewers[1].UserId));
        Assert.Equal(300, QuotaOf(detail, reviewers[2].UserId));
        Assert.Equal(1500, detail.Assignments
            .Where(a => a.Status == AssignmentStatus.Active)
            .Sum(a => a.TargetQty));

        var assignable = await TaskService.GetAssignableUsersAsync(TaskType.Contribution, ct);
        Assert.Contains(assignable, user => user.UserId == speakers[0].UserId && user.Role == RoleName.Speaker);
        Assert.Contains(assignable, user => user.UserId == reviewers[0].UserId && user.Role == RoleName.Reviewer &&
            user.Doing == 1);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    public async Task TextReviewWorkloadFollowsPendingContributions(bool scheduled, int reviewers)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Contribution, 2 * reviewers, ManagerUserId);
        if (scheduled)
        {
            root.WriteUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
            root.ReviewUntil = DateTimeOffset.UtcNow.AddDays(1);
            root.CoordinationStage = "Review";
        }
        var review = await CreateTaskAsync(WaveId, TaskType.Review, 2 * reviewers, ManagerUserId);
        review.ContributionTaskId = root.TaskId;
        if (reviewers == 3)
        {
            var third = await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Third text reviewer");
            review.Assignments.Add(new TaskAssignment { UserId = third.UserId, TargetQty = 2,
                AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
        }
        var other = await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Other text reviewer");
        Db.UserDomains.Add(new UserDomain { UserId = other.UserId, Domain = "ItTechnology",
            AssignedAt = DateTimeOffset.UtcNow });
        review.Assignments.Add(new TaskAssignment { UserId = other.UserId, TargetQty = 2,
            AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
        review.Assignments.Add(new TaskAssignment { UserId = ReviewerUserId, TargetQty = 2,
            AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
        await Db.SaveChangesAsync(ct);
        async Task<bool> DoingAsync() => Assert.Single(await Tasks.GetDutiesAsync(ManagerUserId, false, ct),
            d => d.TaskId == root.TaskId && d.UserId == ReviewerUserId).Doing;
        Assert.False(await DoingAsync());
        var script = await CreateScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]câu.",
            $"[vi]Em thử {Guid.NewGuid():N} câu.", "ItTechnology", SpeakerUserId);
        script.ContributionTaskId = root.TaskId;
        script.Status = ScriptStatus.PendingValidation;
        // The database enqueues the script when it enters PendingValidation.
        await Db.SaveChangesAsync(ct);
        Assert.True(await DoingAsync());
        Db.ScriptReviews.Add(new ScriptReview { ScriptId = script.ScriptId, UserId = other.UserId,
            Action = ScriptReviewAction.Accepted, ReviewedAt = DateTimeOffset.UtcNow });
        await Db.SaveChangesAsync(ct);
        script.Status = ScriptStatus.Validated;
        await Db.SaveChangesAsync(ct);
        Assert.False(await DoingAsync());
    }

    [Fact]
    public async Task SetAssignments_ForPairedContributionAndReview_GivesEachTaskFullTarget()
    {
        var ct = TestContext.Current.CancellationToken;
        var speakers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Paired contribution speaker A"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Paired contribution speaker B"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Paired contribution speaker C"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Paired contribution speaker D")
        };
        var reviewer = await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Paired review reviewer");
        var contribution = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Contribution,
            TargetQty = 1000,
            Deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, ManagerUserId, false, ct);
        var review = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Review,
            TargetQty = 1000,
            Deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, ManagerUserId, false, ct);

        var contributionDetail = await TaskService.SetAssignmentsAsync(
            contribution.Summary.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments = speakers.Select(s => new AssignmentQuotaRequest { UserId = s.UserId }).ToList()
            },
            ct, ManagerUserId, isAdmin: false);
        var reviewDetail = await TaskService.SetAssignmentsAsync(
            review.Summary.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments = [new AssignmentQuotaRequest { UserId = reviewer.UserId }]
            },
            ct, ManagerUserId, isAdmin: false);

        Assert.All(speakers, speaker => Assert.Equal(250, QuotaOf(contributionDetail, speaker.UserId)));
        Assert.Equal(1000, QuotaOf(reviewDetail, reviewer.UserId));
    }

    [Fact]
    public async Task ReorderedPanelPreservesUnevenQuotasBeforeVoting()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = await CreateTaskAsync(WaveId, TaskType.Recording, 10, ManagerUserId);
        var review = await CreateTaskAsync(WaveId, TaskType.Review, 10, ManagerUserId);
        review.RecordingTaskId = source.TaskId;
        var users = new List<long>();
        for (int i = 0; i < 3; i++)
            users.Add((await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: $"Panel {i}")).UserId);
        await Db.SaveChangesAsync(ct);
        var original = await TaskService.AssignAsync(review.TaskId, users.ToArray(), ct, ManagerUserId);
        Assert.Equal(new int?[] { 7, 7, 6 }, users.Select(id => QuotaOf(original, id)).ToArray());
        users.Reverse();
        foreach (var explicitTargets in new[] { true, false })
        {
            var saved = await TaskService.SetAssignmentsAsync(review.TaskId, new()
            {
                Assignments = users.Select(id => new AssignmentQuotaRequest
                    { UserId = id, TargetQty = explicitTargets ? QuotaOf(original, id) : null }).ToList()
            }, ct, ManagerUserId);
            Assert.All(users, id => Assert.Equal(QuotaOf(original, id), QuotaOf(saved, id)));
        }
    }

    [Fact]
    public async Task ConcurrentPanelChangesAndQuotaUpgradePreserveHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = await CreateTaskAsync(WaveId, TaskType.Recording, 10, ManagerUserId);
        var review = await CreateTaskAsync(WaveId, TaskType.Review, 10, ManagerUserId);
        review.RecordingTaskId = source.TaskId;
        var users = new List<long>();
        for (int j = 0; j < 4; j++)
            users.Add((await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: $"Roster {j}")).UserId);
        await Db.SaveChangesAsync(ct);
        var id = review.TaskId;
        await TaskService.AssignAsync(id, users.Take(2).ToArray(), ct, ManagerUserId);
        await CommitTestTransactionAsync();
        try
        {
            async Task Add(long user)
            {
                await using var scope = Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ITaskService>()
                    .AssignAsync(id, [user], ct, ManagerUserId);
            }
            await Task.WhenAll(Add(users[2]), Add(users[3]));
            Db.ChangeTracker.Clear();
            var rows = Db.TaskAssignments.Where(a => a.TaskId == id);
            Assert.Equal(new int?[] { 5, 5, 5, 5 }, await rows.Select(a => a.TargetQty).ToArrayAsync(ct));
            await rows.ExecuteUpdateAsync(q => q.SetProperty(a => a.TargetQty, 10), ct);
            Assert.Equal(4, (await TaskService.RecalculateRecordingQuotasAsync(id, false, ct)).Count);
            Assert.Equal(40, await rows.SumAsync(a => a.TargetQty, ct));
            Assert.Equal(4, (await TaskService.RecalculateRecordingQuotasAsync(id, true, ct)).Count);
            Assert.Empty(await TaskService.RecalculateRecordingQuotasAsync(id, true, ct));
            Assert.Equal(20, await rows.SumAsync(a => a.TargetQty, ct));
        }
        finally
        {
            await Db.WorkTasks.Where(w => w.TaskId == id).ExecuteDeleteAsync(ct);
            await Db.WorkTasks.Where(w => w.TaskId == source.TaskId).ExecuteDeleteAsync(ct);
        }
    }

    [Fact]
    public async Task SetAssignments_ForRecordingReview_UsesFullPoolForEveryReviewer()
    {
        var ct = TestContext.Current.CancellationToken;
        const int targetQty = 10;
        var recording = await CreateTaskAsync(WaveId, TaskType.Recording, targetQty, ManagerUserId);
        var minimumReviewers = await TaskService.GetMinimumRecordingReviewersAsync(ct);
        var reviewers = new List<AppUser>();
        for (var i = 0; i < minimumReviewers; i++)
            reviewers.Add(await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: $"Recording reviewer {i}"));
        var review = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            RecordingTaskId = recording.TaskId,
            TaskType = TaskType.Review,
            TargetQty = targetQty,
            Deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, ManagerUserId, false, ct);

        var tooFew = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.SetAssignmentsAsync(
            review.Summary.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments = reviewers.Take(minimumReviewers - 1)
                    .Select(r => new AssignmentQuotaRequest { UserId = r.UserId }).ToList()
            },
            ct, ManagerUserId, isAdmin: false));
        Assert.Equal("recording_review_requires_reviewers_for_each_round", tooFew.Code);

        var detail = await TaskService.SetAssignmentsAsync(
            review.Summary.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments = reviewers.Select(r => new AssignmentQuotaRequest { UserId = r.UserId }).ToList()
            },
            ct, ManagerUserId, isAdmin: false);

        Assert.All(reviewers, reviewer => Assert.Equal(targetQty, QuotaOf(detail, reviewer.UserId)));
        var error = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.SetAssignmentsAsync(
            review.Summary.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments = reviewers.Select((r, i) => new AssignmentQuotaRequest
                {
                    UserId = r.UserId,
                    TargetQty = i == 0 ? targetQty - 1 : targetQty
                }).ToList()
            },
            ct, ManagerUserId, isAdmin: false));
        Assert.Equal("recording_review_quota_must_match_target", error.Code);
    }

    [Fact]
    public async Task SetAssignments_WithoutReviewers_Succeeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Contribution speaker");
        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Contribution,
            TargetQty = 10,
            Deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, ManagerUserId, false, ct);

        var detail = await TaskService.SetAssignmentsAsync(
            task.Summary.TaskId,
            new SetTaskAssignmentsRequest
            {
                Assignments = [new AssignmentQuotaRequest { UserId = speaker.UserId }]
            },
            ct, ManagerUserId, isAdmin: false);

        Assert.Equal(10, QuotaOf(detail, speaker.UserId));
        Assert.Single(detail.Assignments);
    }

    [Fact]
    public async Task CreateRecording_SupplyBelowTarget_VanTaoTaskVaChiGiaoCauCoSan()
    {
        var ct = TestContext.Current.CancellationToken;
        for (var i = 0; i < 2; i++)
        {
            await CreateValidatedScriptAsync(
                $"[vi]Em [en]p{i} [vi]t.", $"[vi]Em t {i}.", "ItTechnology", AdminUserId);
        }
        var speaker = await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp Only");
        var availableCount = await Db.Scripts.CountAsync(
            s => s.Status == ScriptStatus.Validated && s.Domain == "ItTechnology", ct);
        var targetQty = Math.Max(10, availableCount + 1);

        // Kho câu ít hơn chỉ tiêu: vẫn tạo task, mỗi Speaker nhận tối đa số câu còn thu được.
        var detail = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            TargetQty = targetQty,
            Deadline = DateTimeOffset.UtcNow.AddDays(7),
            AssigneeUserIds = [speaker.UserId]
        }, ManagerUserId, false, ct);

        var items = await Db.TaskScripts
            .Where(ts => ts.TaskId == detail.Summary.TaskId)
            .ToListAsync(ct);

        Assert.True(availableCount < targetQty);
        Assert.Equal(availableCount, items.Count);
        Assert.All(items, i => Assert.Equal(speaker.UserId, i.AssigneeUserId));
    }

    [Fact]
    public async Task CreateRecording_HaiSpeakerDungChungCau_MoiNguoiKhongTrungCau()
    {
        var ct = TestContext.Current.CancellationToken;
        for (var i = 0; i < 2; i++)
        {
            await CreateValidatedScriptAsync(
                $"[vi]Chung [en]c{i} [vi]câu.", $"[vi]Chung câu {i}.", "ItTechnology", AdminUserId);
        }

        var speakers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp Share A"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp Share B")
        };

        var detail = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            TargetQty = 6,
            Deadline = DateTimeOffset.UtcNow.AddDays(7),
            AssigneeUserIds = [speakers[0].UserId, speakers[1].UserId]
        }, ManagerUserId, false, ct);

        var items = await Db.TaskScripts
            .Where(ts => ts.TaskId == detail.Summary.TaskId)
            .ToListAsync(ct);

        Assert.Equal(6, items.Count);
        var sets = new List<HashSet<string>>();
        foreach (var speaker in speakers)
        {
            var mine = items.Where(i => i.AssigneeUserId == speaker.UserId).Select(i => i.ScriptId).ToList();
            Assert.Equal(3, mine.Count);
            Assert.Equal(mine.Count, mine.Distinct().Count());
            sets.Add([.. mine]);
        }

        // Hai người nhận cùng danh sách câu — dùng chung câu là chủ ý.
        Assert.Equal(sets[0], sets[1]);
    }

    [Fact]
    public async Task CreateTask_TargetBelowAssigneeCount_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp Only2");
        var speaker2 = await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp Only3");

        var ex = await Assert.ThrowsAsync<UnprocessableException>(() =>
            TaskService.CreateAsync(new CreateTaskRequest
            {
                WaveId = WaveId,
                TaskType = TaskType.Recording,
                TargetQty = 1,
                Deadline = DateTimeOffset.UtcNow.AddDays(7),
                AssigneeUserIds = [speaker.UserId, speaker2.UserId]
            }, ManagerUserId, false, ct));
        Assert.Equal("target_less_than_assignees", ex.Code);
    }

    [Fact]
    public async Task CreateTask_InvalidMember_RoleMismatch_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewer = await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Rv Bad");
        var ex = await Assert.ThrowsAsync<UnprocessableException>(() =>
            TaskService.CreateAsync(new CreateTaskRequest
            {
                WaveId = WaveId,
                TaskType = TaskType.Recording,
                TargetQty = 5,
                Deadline = DateTimeOffset.UtcNow.AddDays(7),
                AssigneeUserIds = [reviewer.UserId]
            }, ManagerUserId, false, ct));
        Assert.Equal("assignee_role_mismatch", ex.Code);
    }

    [Fact]
    public async Task EditRecording_AssigneeChanged_ReassignsUnstartedPairs_KeepsSubmitted()
    {
        var ct = TestContext.Current.CancellationToken;
        var scriptIds = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var s = await CreateValidatedScriptAsync(
                $"[vi]Em [en]e{i} [vi]t.", $"[vi]Em t {i}.", "ItTechnology", AdminUserId);
            scriptIds.Add(s.ScriptId);
        }
        var speakers = new[]
        {
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp A"),
            await CreateUserWithBuilderAsync(RoleName.Speaker, fullName: "Sp B")
        };

        // Tạo task trước, thêm đúng 4 câu, rồi mới giao — CreateAsync kèm người nhận
        // sẽ tự lấp câu từ kho tự do và làm bẩn phép đếm của test này.
        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Recording,
            TargetQty = 4,
            Deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, ManagerUserId, false, ct);

        await TaskService.AddItemsAsync(
            task.Summary.TaskId, new AddTaskItemsRequest { Ids = scriptIds }, ct, ManagerUserId, isAdmin: false);

        await TaskService.AssignAsync(
            task.Summary.TaskId, [speakers[0].UserId, speakers[1].UserId], ct, ManagerUserId, isAdmin: false);

        // Gói câu được ghim: mỗi mục thuộc đúng một Speaker.
        var items = await Db.TaskScripts
            .Where(ts => ts.TaskId == task.Summary.TaskId)
            .ToListAsync(ct);
        Assert.All(items, ts => Assert.NotNull(ts.AssigneeUserId));

        // A đã nộp một câu trong gói của mình.
        var submitted = items.First(ts => ts.AssigneeUserId == speakers[0].UserId);
        var recording = await CreateRecordingAsync(
            submitted.ScriptId, speakers[0].UserId, SentenceVariant.CodeSwitching);

        // Act — sửa bảng phân công chỉ còn B.
        var detail = await TaskService.SetAssignmentsAsync(task.Summary.TaskId, new SetTaskAssignmentsRequest
        {
            Assignments = [new AssignmentQuotaRequest { UserId = speakers[1].UserId }]
        }, ct, ManagerUserId, isAdmin: false);

        Assert.Equal(speakers[1].UserId, Assert.Single(detail.Summary.Assignees).UserId);

        // Mục đã nộp vẫn của A — dữ liệu đã làm không đổi chủ...
        await Db.Entry(submitted).ReloadAsync(ct);
        Assert.Equal(speakers[0].UserId, submitted.AssigneeUserId);
        Assert.NotNull(await Db.Recordings.AsNoTracking()
            .FirstOrDefaultAsync(r => r.RecordingId == recording.RecordingId, ct));

        // ...các mục chưa bắt đầu chuyển hết về B.
        var untouched = await Db.TaskScripts.AsNoTracking()
            .Where(ts => ts.TaskId == task.Summary.TaskId && ts.TaskScriptId != submitted.TaskScriptId)
            .ToListAsync(ct);
        Assert.All(untouched, ts => Assert.Equal(speakers[1].UserId, ts.AssigneeUserId));
    }

    [Fact]
    public async Task Legacy_NoSelection_KeepsCurrentFlow()
    {
        var ct = TestContext.Current.CancellationToken;
        var result = await TaskService.CreateAsync(new CreateTaskRequest
        {
            WaveId = WaveId,
            TaskType = TaskType.Review,
            Description = "Legacy no assignee",
            TargetQty = 5,
            Deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, ManagerUserId, false, ct);
        Assert.Empty(result.Assignments);
        Assert.Equal(5, result.Summary.Progress.TargetQty);
    }

    private static int? QuotaOf(TaskDetailDto detail, long userId) =>
        Assert.Single(detail.Assignments, a =>
            a.UserId == userId && a.Status == AssignmentStatus.Active).TargetQty;
}
