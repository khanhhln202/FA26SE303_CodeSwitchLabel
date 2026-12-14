using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class WarehouseAndDomainPoolTests : IntegrationTestBase
{
    private readonly DatabaseFixture fixture;

    public WarehouseAndDomainPoolTests(DatabaseFixture fixture) : base(fixture) => this.fixture = fixture;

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
    public async Task DomainPoolExtractionMovesReadyScriptOnceAndMergeKeepsHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        var domain = $"Warehouse{Guid.NewGuid():N}";
        Db.Domains.Add(new Domain { Code = domain, Name = domain, IdDigit = "9", IsActive = true });
        Db.UserDomains.Add(new UserDomain { UserId = ReviewerUserId, Domain = domain, AssignedAt = DateTimeOffset.UtcNow });
        await Db.SaveChangesAsync(ct);
        var ready = await CreateValidatedScriptAsync("[vi]Một câu có [en]code.", "[vi]Một câu có mã.", domain, SpeakerUserId);
        var pending = await CreateScriptAsync("[vi]Một câu có [en]test.", "[vi]Một câu có bài thử.", domain, SpeakerUserId);
        Db.ScriptWords.AddRange(
            new ScriptWord { ScriptId = ready.ScriptId, WordPosition = 1, EnWord = "code", ViWord = "mã", Relation = ScriptWordRelation.SemanticEquivalent },
            new ScriptWord { ScriptId = pending.ScriptId, WordPosition = 1, EnWord = "test", ViWord = "bài thử", Relation = ScriptWordRelation.SemanticEquivalent });
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();

        try
        {
            using var manager = fixture.CreateClientWithAuth(await fixture.GetManagerTokenAsync());
            using var admin = fixture.CreateClientWithAuth(await fixture.GetAdminTokenAsync());
            var pool = await manager.GetFromJsonAsync<PagedResult<FreeBatchScriptDto>>(
                $"/api/free-batches/domain-pools/{domain}/scripts", ct);
            Assert.Contains(pool!.Items, s => s.ScriptId == pending.ScriptId && s.IsPending && !s.IsAvailable);

            var responses = await Task.WhenAll(
                manager.PostAsJsonAsync("/api/waves/from-domain-pool", new { WaveName = "Extract A", Domain = domain }, ct),
                manager.PostAsJsonAsync("/api/waves/from-domain-pool", new { WaveName = "Extract B", Domain = domain }, ct));
            using var success = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            using var shortage = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.UnprocessableEntity);
            var source = (await success.Content.ReadFromJsonAsync<WaveDto>(ApiJson, ct))!;
            Assert.Equal(1, await Db.Waves.CountAsync(w => w.Domain == domain, ct));
            Assert.Null(await Db.Scripts.Where(s => s.ScriptId == pending.ScriptId).Select(s => s.WaveId).SingleAsync(ct));

            using var adminOwned = await admin.PostAsJsonAsync("/api/waves", new { WaveName = "Admin only", Domain = domain }, ct);
            var privateWave = (await adminOwned.Content.ReadFromJsonAsync<WaveDto>(ApiJson, ct))!;
            using var denied = await manager.PostAsJsonAsync("/api/waves/merge",
                new { WaveName = "Denied", Domain = domain, WaveIds = new[] { privateWave.WaveId }, IncludeDomainPool = true }, ct);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

            Script freeScript;
            await using (var seed = await Db.Database.BeginTransactionAsync(ct))
            {
                freeScript = await CreateValidatedScriptAsync("[vi]Bạn viết [en]code.", "[vi]Bạn viết mã.", domain, SpeakerUserId);
                Db.ScriptWords.Add(new ScriptWord
                {
                    ScriptId = freeScript.ScriptId, WordPosition = 1, EnWord = "code", ViWord = "mã",
                    Relation = ScriptWordRelation.SemanticEquivalent
                });
                await Db.SaveChangesAsync(ct);
                await seed.CommitAsync(ct);
            }
            var mergeRequest = new { WaveName = "Merged", Domain = domain, WaveIds = new[] { source.WaveId }, IncludeDomainPool = true };
            var assignedManager = Assert.IsType<long>(source.AssignedTo);
            var task = new WorkTask
            {
                TaskType = TaskType.Contribution, Domain = domain, WaveId = source.WaveId,
                TargetQty = 1, CreatedBy = assignedManager, Deadline = DateTimeOffset.UtcNow.AddDays(2)
            };
            Db.WorkTasks.Add(task);
            await Db.SaveChangesAsync(ct);

            await using (var edit = await Db.Database.BeginTransactionAsync(ct))
            {
                await Db.WorkTasks.FromSqlInterpolated($"SELECT * FROM task WHERE task_id = {task.TaskId} FOR UPDATE")
                    .SingleAsync(ct);
                using var mergeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                mergeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var busy = await manager.PostAsJsonAsync("/api/waves/merge", mergeRequest, mergeTimeout.Token);
                Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
                var problem = await busy.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal("wave_merge_tasks_busy", problem.GetProperty("code").GetString());
                Assert.Null(await Db.Scripts.Where(s => s.ScriptId == freeScript.ScriptId).Select(s => s.WaveId).SingleAsync(ct));

                await TaskService.UpdateAsync(task.TaskId, new UpdateTaskRequest { Description = "Saved during merge" }, ct, assignedManager);
                await edit.CommitAsync(ct);
            }

            await using (var poolEdit = await Db.Database.BeginTransactionAsync(ct))
            {
                await Db.Scripts.FromSqlInterpolated($"SELECT * FROM script WHERE script_id = {freeScript.ScriptId} FOR UPDATE")
                    .SingleAsync(ct);
                using var mergeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                mergeTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var busy = await manager.PostAsJsonAsync("/api/waves/merge", mergeRequest, mergeTimeout.Token);
                Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
                var problem = await busy.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal("wave_merge_domain_pool_busy", problem.GetProperty("code").GetString());
                Assert.Null(await Db.Waves.Where(w => w.WaveId == source.WaveId)
                    .Select(w => w.MergedIntoWaveId).SingleAsync(ct));
                Assert.False(await Db.Waves.AnyAsync(w => w.Domain == domain && w.WaveName == "Merged", ct));
                Assert.Equal(source.WaveId, await Db.Scripts.Where(s => s.ScriptId == ready.ScriptId)
                    .Select(s => s.WaveId).SingleAsync(ct));
                Assert.Equal(source.WaveId, await Db.WorkTasks.Where(t => t.TaskId == task.TaskId)
                    .Select(t => t.WaveId).SingleAsync(ct));
                await poolEdit.RollbackAsync(ct);
            }

            using var merged = await manager.PostAsJsonAsync("/api/waves/merge", mergeRequest, ct);
            Assert.Equal(HttpStatusCode.Created, merged.StatusCode);
            var destination = (await merged.Content.ReadFromJsonAsync<WaveDto>(ApiJson, ct))!;
            Assert.Equal(assignedManager, destination.AssignedTo);
            Assert.Equal(destination.WaveId, await Db.Scripts.Where(s => s.ScriptId == ready.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Equal(destination.WaveId, await Db.Scripts.Where(s => s.ScriptId == freeScript.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Null(await Db.Scripts.Where(s => s.ScriptId == pending.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            var movedTask = await Db.WorkTasks.AsNoTracking().SingleAsync(t => t.TaskId == task.TaskId, ct);
            Assert.Equal(destination.WaveId, movedTask.WaveId);
            Assert.Equal("Saved during merge", movedTask.Description);

            using var retry = await manager.PostAsJsonAsync("/api/waves/merge", mergeRequest, ct);
            Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
            var retryProblem = await retry.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("wave_already_merged", retryProblem.GetProperty("code").GetString());
            Assert.Equal(1, await Db.Waves.CountAsync(w => w.Domain == domain && w.WaveName == "Merged", ct));

            var list = await manager.GetFromJsonAsync<PagedResult<WaveListItemDto>>("/api/waves?pageSize=100", ApiJson, ct);
            Assert.Contains(list!.Items, w => w.WaveId == source.WaveId && w.MergedIntoWaveId == destination.WaveId && w.ScriptCount == 0);
            Assert.Contains(list.Items, w => w.WaveId == destination.WaveId && w.ScriptCount == 2);
            var pools = await manager.GetFromJsonAsync<DomainPoolDto[]>("/api/free-batches/domain-pools", ct);
            Assert.Contains(pools!, p => p.Domain == domain && p.PendingCount == 1 && p.AvailableCount == 0);
        }
        finally
        {
            await Db.ScriptReviews.Where(r => r.Script.Domain == domain).ExecuteDeleteAsync(ct);
            await Db.Scripts.Where(s => s.Domain == domain).ExecuteDeleteAsync(ct);
            await Db.WorkTasks.Where(t => t.Domain == domain).ExecuteDeleteAsync(ct);
            await Db.Waves.Where(w => w.Domain == domain).ExecuteDeleteAsync(ct);
            await Db.UserDomains.Where(d => d.Domain == domain).ExecuteDeleteAsync(ct);
            await Db.Domains.Where(d => d.Code == domain).ExecuteDeleteAsync(ct);
        }
    }

    [Fact]
    public async Task ContributionCreatesItsOwnWaveAndStrictRecordingRejectsOtherStock()
    {
        var ct = TestContext.Current.CancellationToken;
        var name = $"Đóng góp {Guid.NewGuid():N}";
        var contribution = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Contribution,
            CreateWaveFromTaskName = true,
            Description = name,
            Domain = "ItTechnology",
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(2),
            TargetQty = 3
        }, ManagerUserId, false, ct);
        var waveId = Assert.IsType<long>(contribution.Summary.WaveId);
        var wave = await Db.Waves.SingleAsync(w => w.WaveId == waveId, ct);
        Assert.Equal(name, wave.WaveName);
        Assert.Equal(ManagerUserId, wave.AssignedTo);
        var outside = await CreateValidatedScriptAsync("[vi]Bên ngoài có [en]code.", "[vi]Bên ngoài có mã.", wave.Domain, SpeakerUserId);
        var request = new CreateTaskRequest
        {
            TaskType = TaskType.Recording, WarehouseWaveOnly = true, WaveId = waveId, Domain = wave.Domain,
            TargetQty = 1, StartDate = DateOnly.FromDateTime(DateTime.UtcNow), Deadline = DateTimeOffset.UtcNow.AddDays(2)
        };

        var shortage = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(request, ManagerUserId, false, ct));
        Assert.Equal("wave_insufficient_scripts", shortage.Code);
        var inside = await CreateValidatedScriptAsync("[vi]Trong đợt có [en]test.", "[vi]Trong đợt có bài thử.", wave.Domain, SpeakerUserId);
        inside.WaveId = waveId;
        await Db.SaveChangesAsync(ct);
        var recording = await TaskService.CreateAsync(request, ManagerUserId, false, ct);
        Assert.Equal(inside.ScriptId, Assert.Single(recording.Items).Id);
        await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.AddItemsAsync(
            recording.Summary.TaskId, new AddTaskItemsRequest { Ids = [outside.ScriptId] }, ct, ManagerUserId));
        Assert.False(await Db.TaskScripts.AnyAsync(s => s.ScriptId == outside.ScriptId, ct));
    }

    [Fact]
    public async Task StrictRecordingUsesOnlyScriptsMatchingTheWaveTopic()
    {
        var ct = TestContext.Current.CancellationToken;
        var wave = await WaveService.CreateAsync(new CreateWaveRequest
        {
            WaveName = "Changed warehouse topic", Domain = "Education", AssignedToUserId = ManagerUserId
        }, ManagerUserId, ct);
        var oldTopic = await CreateValidatedScriptAsync("[vi]Một câu có [en]quiz.", "[vi]Một câu có bài kiểm tra.", "Education", SpeakerUserId);
        oldTopic.WaveId = wave.WaveId;
        await Db.SaveChangesAsync(ct);
        await WaveService.UpdateAsync(wave.WaveId, new UpdateWaveRequest { Domain = "ItTechnology" }, ManagerUserId, false, ct);

        var request = new CreateTaskRequest
        {
            TaskType = TaskType.Recording, WarehouseWaveOnly = true, WaveId = wave.WaveId,
            TargetQty = 1, StartDate = DateOnly.FromDateTime(DateTime.UtcNow), Deadline = DateTimeOffset.UtcNow.AddDays(2)
        };
        var shortage = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(request, ManagerUserId, false, ct));
        Assert.Equal("wave_insufficient_scripts", shortage.Code);

        var newTopic = await CreateValidatedScriptAsync("[vi]Một câu có [en]code.", "[vi]Một câu có mã.", "ItTechnology", SpeakerUserId);
        newTopic.WaveId = wave.WaveId;
        await Db.SaveChangesAsync(ct);
        var recording = await TaskService.CreateAsync(request, ManagerUserId, false, ct);
        Assert.Equal(newTopic.ScriptId, Assert.Single(recording.Items).Id);

        var topUp = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.AddItemsAsync(
            recording.Summary.TaskId, new AddTaskItemsRequest { Ids = [oldTopic.ScriptId] }, ct, ManagerUserId));
        Assert.Equal("wave_insufficient_scripts", topUp.Code);
        Assert.False(await Db.TaskScripts.AnyAsync(s => s.ScriptId == oldTopic.ScriptId, ct));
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
