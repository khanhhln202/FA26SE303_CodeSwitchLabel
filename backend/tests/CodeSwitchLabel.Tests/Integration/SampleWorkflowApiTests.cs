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
public sealed class SampleWorkflowApiTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task CreateWaveLeavesScriptsInPoolAndFillClaimsAvailableInventory()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await CreateValidatedScriptAsync(
            $"[vi]Câu {Guid.NewGuid():N} [en]wavefirst.", "[vi]Câu đầu.", "ItTechnology", AdminUserId);
        var second = await CreateValidatedScriptAsync(
            $"[vi]Câu {Guid.NewGuid():N} [en]wavesecond.", "[vi]Câu sau.", "ItTechnology", AdminUserId);
        AddEnglishWord(first, "wavefirst");
        AddEnglishWord(second, "wavesecond");
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();
        await ProposalService.CreateAsync(first.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "spelling"
        }, ct);
        long? waveId = null;
        string? spareScriptId = null;
        try
        {
            var wave = await WaveService.CreateAsync(new CreateWaveRequest
            {
                WaveName = $"Wave fill {Guid.NewGuid():N}",
                Domain = "ItTechnology",
                TargetQty = 2000,
            }, AdminUserId, ct);
            waveId = wave.WaveId;

            Assert.Null(await Db.Scripts.Where(s => s.ScriptId == first.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Null(await Db.Scripts.Where(s => s.ScriptId == second.ScriptId).Select(s => s.WaveId).SingleAsync(ct));

            Script spare;
            await using (var setup = await Db.Database.BeginTransactionAsync(ct))
            {
                spare = await CreateValidatedScriptAsync(
                    $"[vi]Câu {Guid.NewGuid():N} [en]wavespare.", "[vi]Câu dự phòng.", "ItTechnology", AdminUserId);
                spareScriptId = spare.ScriptId;
                AddEnglishWord(spare, "wavespare");
                await Db.SaveChangesAsync(ct);
                await setup.CommitAsync(ct);
            }

            var scopeFactory = Services.GetRequiredService<IServiceScopeFactory>();
            var expected = await Waves.CountAvailableScriptsAsync("ItTechnology", ct);
            using var scope1 = scopeFactory.CreateScope();
            using var scope2 = scopeFactory.CreateScope();
            var fill1 = scope1.ServiceProvider.GetRequiredService<IWaveService>()
                .FillAvailableScriptsAsync(wave.WaveId, ct);
            var fill2 = scope2.ServiceProvider.GetRequiredService<IWaveService>()
                .FillAvailableScriptsAsync(wave.WaveId, ct);
            var results = await Task.WhenAll(fill1, fill2);

            Assert.Equal(expected, results.Sum(r => r.Added));
            Assert.Equal(wave.WaveId, await Db.Scripts.Where(s => s.ScriptId == second.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Equal(wave.WaveId, await Db.Scripts.Where(s => s.ScriptId == spare.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Equal(await Db.Scripts.CountAsync(s => s.WaveId == wave.WaveId, ct), results[0].ScriptCount);
            Assert.All(results, result => Assert.Equal(result.ScriptCount, result.Capacity));
        }
        finally
        {
            Db.ChangeTracker.Clear();
            await using var cleanup = await Db.Database.BeginTransactionAsync(ct);
            var scriptIds = new List<string> { first.ScriptId, second.ScriptId };
            if (spareScriptId is not null) scriptIds.Add(spareScriptId);
            await Db.ScriptProposals.Where(p => scriptIds.Contains(p.ScriptId)).ExecuteDeleteAsync(ct);
            await Db.ScriptReviews.Where(r => scriptIds.Contains(r.ScriptId)).ExecuteDeleteAsync(ct);
            await Db.ScriptWords.Where(w => scriptIds.Contains(w.ScriptId)).ExecuteDeleteAsync(ct);
            await Db.Scripts.Where(s => scriptIds.Contains(s.ScriptId)).ExecuteDeleteAsync(ct);
            if (waveId.HasValue)
                await Db.Waves.Where(w => w.WaveId == waveId.Value).ExecuteDeleteAsync(ct);
            await cleanup.CommitAsync(ct);
        }
    }

    [Fact]
    public async Task MergeWaves_MovesOnlyReadyScriptsFromSelectedSources()
    {
        var ct = TestContext.Current.CancellationToken;
        var sourceWave = await CreateWaveAsync(
            $"Open source {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)), AdminUserId);

        var waveScript = await CreateValidatedScriptAsync(
            $"[vi]Câu {Guid.NewGuid():N} [en]sourcewave.", "[vi]Câu wave.", "ItTechnology", AdminUserId);
        waveScript.WaveId = sourceWave.WaveId;
        AddEnglishWord(waveScript, "sourcewave");
        var recordedScript = await CreateValidatedScriptAsync(
            $"[vi]Câu {Guid.NewGuid():N} [en]alreadyrecorded.", "[vi]Câu đã ghi âm.", "ItTechnology", AdminUserId);
        recordedScript.WaveId = sourceWave.WaveId;
        AddEnglishWord(recordedScript, "alreadyrecorded");
        await CreateRecordingAsync(recordedScript.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        var batch = new ImportBatch
        {
            ImportedBy = AdminUserId,
            FileName = "merge-source.json",
            BatchName = "Merge source",
            ScriptCount = 1,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Db.ImportBatches.Add(batch);
        await Db.SaveChangesAsync(ct);
        var batchScript = await CreateValidatedScriptAsync(
            $"[vi]Câu {Guid.NewGuid():N} [en]sourcebatch.", "[vi]Câu batch.", "ItTechnology", AdminUserId);
        batchScript.ImportBatchId = batch.BatchId;
        AddEnglishWord(batchScript, "sourcebatch");
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();
        long? mergedWaveId = null;
        try
        {
            var merged = await WaveService.MergeAsync(new MergeWavesRequest
            {
                WaveName = $"Merged {Guid.NewGuid():N}",
                Domain = "ItTechnology",
                TargetQty = 2000,
                WaveIds = [sourceWave.WaveId],
                BatchIds = [batch.BatchId]
            }, AdminUserId, ct);
            mergedWaveId = merged.WaveId;

            Assert.Equal(merged.WaveId, await Db.Scripts.Where(s => s.ScriptId == waveScript.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Equal(sourceWave.WaveId, await Db.Scripts.Where(s => s.ScriptId == recordedScript.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Equal(merged.WaveId, await Db.Scripts.Where(s => s.ScriptId == batchScript.ScriptId).Select(s => s.WaveId).SingleAsync(ct));
            Assert.Equal(1, merged.ImportedQty);
            var detail = await WaveService.GetAsync(merged.WaveId, ct: ct);
            Assert.Equal(2, detail.Counts?.Available);
        }
        finally
        {
            Db.ChangeTracker.Clear();
            var scriptIds = new[] { waveScript.ScriptId, recordedScript.ScriptId, batchScript.ScriptId };
            await using var cleanup = await Db.Database.BeginTransactionAsync(ct);
            await Db.Recordings.Where(r => scriptIds.Contains(r.ScriptId)).ExecuteDeleteAsync(ct);
            await Db.ScriptReviews.Where(r => scriptIds.Contains(r.ScriptId)).ExecuteDeleteAsync(ct);
            await Db.ScriptWords.Where(w => scriptIds.Contains(w.ScriptId)).ExecuteDeleteAsync(ct);
            await Db.Scripts.Where(s => scriptIds.Contains(s.ScriptId)).ExecuteDeleteAsync(ct);
            await Db.ImportBatches.Where(b => b.BatchId == batch.BatchId).ExecuteDeleteAsync(ct);
            if (mergedWaveId.HasValue)
                await Db.Waves.Where(w => w.WaveId == mergedWaveId.Value).ExecuteDeleteAsync(ct);
            await Db.Waves.Where(w => w.WaveId == sourceWave.WaveId).ExecuteDeleteAsync(ct);
            await cleanup.CommitAsync(ct);
        }
    }

    [Fact]
    public async Task MergeWaves_MovesTasksFromInProgressWaveEvenWithoutReadyScripts()
    {
        var ct = TestContext.Current.CancellationToken;
        var inProgress = await CreateWaveAsync(
            $"In progress {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
            AdminUserId, WaveStatus.InProgress);
        await WaveService.AssignAsync(inProgress.WaveId, ManagerUserId, ct);
        var other = await CreateWaveAsync(
            $"Other {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)), AdminUserId);
        await WaveService.AssignAsync(other.WaveId, ManagerUserId, ct);
        var task = await CreateTaskAsync(inProgress.WaveId, TaskType.Recording, 1, ManagerUserId);
        await CommitTestTransactionAsync();
        long? mergedWaveId = null;
        try
        {
            var merged = await WaveService.MergeAsync(new MergeWavesRequest
            {
                WaveName = $"Merged {Guid.NewGuid():N}",
                Domain = "ItTechnology",
                WaveIds = [inProgress.WaveId, other.WaveId]
            }, AdminUserId, ct);
            mergedWaveId = merged.WaveId;

            Assert.Equal((long?)merged.WaveId, await Db.WorkTasks
                .Where(t => t.TaskId == task.TaskId)
                .Select(t => t.WaveId)
                .SingleAsync(ct));
            Assert.Equal(WaveStatus.Open, await Db.Waves
                .Where(w => w.WaveId == inProgress.WaveId)
                .Select(w => w.Status)
                .SingleAsync(ct));
        }
        finally
        {
            Db.ChangeTracker.Clear();
            await Db.WorkTasks.Where(t => t.TaskId == task.TaskId).ExecuteDeleteAsync(ct);
            await Db.Waves
                .Where(w => w.WaveId == inProgress.WaveId || w.WaveId == other.WaveId || w.WaveId == mergedWaveId)
                .ExecuteDeleteAsync(ct);
        }
    }

    [Fact]
    public async Task MergeWaves_AllowsAdminToMoveTasksAcrossManagersAndKeepsTaskCreator()
    {
        var ct = TestContext.Current.CancellationToken;
        var otherManager = await CreateUserAsync($"tm-merge-{Guid.NewGuid():N}@test.local", RoleName.TaskManager);
        var first = await CreateWaveAsync(
            $"First manager wave {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)), AdminUserId);
        var second = await CreateWaveAsync(
            $"Second manager wave {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)), AdminUserId);
        await WaveService.AssignAsync(first.WaveId, ManagerUserId, ct);
        await WaveService.AssignAsync(second.WaveId, otherManager.UserId, ct);
        var firstTask = await CreateTaskAsync(first.WaveId, TaskType.Recording, 1, ManagerUserId);
        var secondTask = await CreateTaskAsync(second.WaveId, TaskType.Recording, 1, otherManager.UserId);
        await CommitTestTransactionAsync();

        long? mergedWaveId = null;
        try
        {
            var missingAssignee = await Assert.ThrowsAsync<UnprocessableException>(() =>
                WaveService.MergeAsync(new MergeWavesRequest
                {
                    WaveName = $"Merged {Guid.NewGuid():N}",
                    Domain = "ItTechnology",
                    WaveIds = [first.WaveId, second.WaveId]
                }, AdminUserId, ct));
            Assert.Equal("wave_merge_manager_required", missingAssignee.Code);

            var merged = await WaveService.MergeAsync(new MergeWavesRequest
            {
                WaveName = $"Merged {Guid.NewGuid():N}",
                Domain = "ItTechnology",
                AssignedToUserId = otherManager.UserId,
                WaveIds = [first.WaveId, second.WaveId]
            }, AdminUserId, ct);
            mergedWaveId = merged.WaveId;

            Assert.Equal(otherManager.UserId, merged.AssignedTo);
            foreach (var task in new[] { firstTask, secondTask })
            {
                Assert.Equal((long?)merged.WaveId, await Db.WorkTasks
                    .Where(t => t.TaskId == task.TaskId)
                    .Select(t => t.WaveId)
                    .SingleAsync(ct));
            }
            Assert.Equal(ManagerUserId, await Db.WorkTasks
                .Where(t => t.TaskId == firstTask.TaskId)
                .Select(t => t.CreatedBy)
                .SingleAsync(ct));
        }
        finally
        {
            Db.ChangeTracker.Clear();
            await Db.WorkTasks.Where(t => t.TaskId == firstTask.TaskId || t.TaskId == secondTask.TaskId).ExecuteDeleteAsync(ct);
            await Db.Waves.Where(w => w.WaveId == first.WaveId || w.WaveId == second.WaveId || w.WaveId == mergedWaveId).ExecuteDeleteAsync(ct);
        }
    }

    [Fact]
    public async Task MergeImportBatches_MovesAvailableScriptsAndSetsMergedInto()
    {
        var ct = TestContext.Current.CancellationToken;
        var scriptService = Services.GetRequiredService<IScriptService>();

        var b1 = new ImportBatch { ImportedBy = AdminUserId, FileName = "b1.json", BatchName = "Đợt 1", ScriptCount = 1, CreatedAt = DateTimeOffset.UtcNow };
        var b2 = new ImportBatch { ImportedBy = AdminUserId, FileName = "b2.json", BatchName = "Đợt 2", ScriptCount = 1, CreatedAt = DateTimeOffset.UtcNow };
        Db.ImportBatches.AddRange(b1, b2);
        await Db.SaveChangesAsync(ct);

        var s1 = await CreateValidatedScriptAsync($"[vi]Câu [en]alpha {Guid.NewGuid():N}.", $"[vi]Câu alpha {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        var s2 = await CreateValidatedScriptAsync($"[vi]Câu [en]beta {Guid.NewGuid():N}.", $"[vi]Câu beta {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        await Db.Scripts.Where(s => s.ScriptId == s1.ScriptId).ExecuteUpdateAsync(x => x.SetProperty(s => s.ImportBatchId, b1.BatchId), ct);
        await Db.Scripts.Where(s => s.ScriptId == s2.ScriptId).ExecuteUpdateAsync(x => x.SetProperty(s => s.ImportBatchId, b2.BatchId), ct);

        var merged = await scriptService.MergeBatchesAsync(new MergeImportBatchesRequest
        {
            BatchIds = [b1.BatchId, b2.BatchId],
            BatchName = "Đợt gộp"
        }, AdminUserId, ct);

        Assert.Equal(2, merged.ScriptCount);
        Assert.Equal("ItTechnology", merged.Domain);
        Assert.Equal(2, merged.Counts?.Available);

        var page = await scriptService.ListBatchesAsync(new PageRequest { Page = 1, PageSize = 50 }, ct);
        var old1 = Assert.Single(page.Items, x => x.BatchId == b1.BatchId);
        Assert.Equal("Đợt gộp", old1.MergedInto);
        Assert.Equal(0, old1.Counts?.Available);
        var sourceDetail = await ScriptService.GetBatchAsync(b1.BatchId, ct);
        Assert.Equal(old1.MergedInto, sourceDetail.MergedInto);
        Assert.Equal(old1.Counts, sourceDetail.Counts);
        var mergedDetail = await ScriptService.GetBatchAsync(merged.BatchId, ct);
        Assert.Equal(merged.Domain, mergedDetail.Domain);
        Assert.Equal(merged.Counts, mergedDetail.Counts);
    }

    private void AddEnglishWord(Script script, string word) => Db.ScriptWords.Add(new ScriptWord
    {
        ScriptId = script.ScriptId,
        WordPosition = 1,
        EnWord = word,
        ViWord = word,
        Relation = ScriptWordRelation.SemanticEquivalent
    });

    [Fact]
    public async Task PairedContributionReviewCountsDecisionsOnlyForItsOwnSource()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = await CreateTaskAsync(WaveId, TaskType.Contribution, 3, ManagerUserId);
        var reviewId = await CreateAssignedReviewTaskAsync(targetQty: 3);
        var review = await Db.WorkTasks.SingleAsync(t => t.TaskId == reviewId, ct);
        review.ContributionTaskId = root.TaskId;
        var accepted = await CreateValidatedScriptAsync($"[vi]Câu [en]test {Guid.NewGuid():N}.",
            $"[vi]Câu đóng góp {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        accepted.ContributionTaskId = root.TaskId;
        await CreateValidatedScriptAsync($"[vi]Câu [en]other {Guid.NewGuid():N}.",
            $"[vi]Câu ngoài {Guid.NewGuid():N}.", "ItTechnology", SpeakerUserId);
        await Db.SaveChangesAsync(ct);
        var summary = (await TaskService.GetAsync(reviewId, AdminUserId, true, ct)).Summary;
        Assert.Equal(1, summary.Progress.Done);
        Assert.Equal(1, summary.Progress.TotalItems);
        Assert.Equal("cặp câu", summary.Progress.Unit);
        var reviewer = Assert.Single(summary.Assignees);
        Assert.Equal(1, reviewer.Done);
        Assert.Equal(0, reviewer.Failed);
    }

    [Fact]
    public async Task RecordingFiltersRespectTaskWaveAndSpeakerBeforePaging()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        var script = await CreateValidatedScriptAsync($"[vi]Câu [en]test {Guid.NewGuid():N}.",
            $"[vi]Câu kiểm thử {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        take.TaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);
        var query = new RecordingSearchRequest { TaskId = task.TaskId, WaveId = WaveId, PageSize = 1 };
        var page = await RecordingService.SearchAsync(query, SpeakerUserId, ct);
        Assert.Equal(take.RecordingId, Assert.Single(page.Items).RecordingId);
        Assert.Equal(0, (await RecordingService.SearchAsync(query with { WaveId = WaveId + 1 }, SpeakerUserId, ct)).Total);
        Assert.Equal(0, (await RecordingService.SearchAsync(query with { TaskId = task.TaskId + 1 }, null, ct)).Total);
        Assert.Equal(0, (await RecordingService.SearchAsync(query with { SpeakerId = SpeakerUserId }, ReviewerUserId, ct)).Total);

        Db.TaskScripts.Add(new TaskScript { TaskId = task.TaskId, ScriptId = script.ScriptId,
            AssigneeUserId = SpeakerUserId, Status = TaskScriptStatus.Pending, IncludedAt = DateTimeOffset.UtcNow });
        var vi = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        Assert.Equal(0, (await TaskService.GetAsync(task.TaskId, AdminUserId, true, ct)).Summary.Progress.SubmittedPairs);
        vi.TaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);
        var progress = (await TaskService.GetAsync(task.TaskId, AdminUserId, true, ct)).Summary.Progress;
        Assert.Equal(2, progress.Submitted);
        Assert.Equal(1, progress.SubmittedPairs);
    }

    [Fact]
    public async Task GetBatchScripts_ReturnsPagedProcessingHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        var batch = new ImportBatch
        {
            ImportedBy = AdminUserId,
            FileName = "detail.json",
            BatchName = "Batch chi tiết",
            ScriptCount = 1,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Db.ImportBatches.Add(batch);
        await Db.SaveChangesAsync(ct);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Câu [en]detail {Guid.NewGuid():N}.",
            $"[vi]Câu chi tiết {Guid.NewGuid():N}.",
            "ItTechnology",
            AdminUserId);
        script.ImportBatchId = batch.BatchId;

        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = task.TaskId,
            ScriptId = script.ScriptId,
            AssigneeUserId = SpeakerUserId,
            Status = TaskScriptStatus.Pending,
            IncludedAt = DateTimeOffset.UtcNow
        });
        var recording = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        recording.TaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);

        var result = await ScriptService.GetBatchScriptsAsync(
            batch.BatchId, new PageRequest { Page = 1, PageSize = 1 }, ct);

        var item = Assert.Single(result.Items);
        Assert.Equal(1, result.Total);
        Assert.Equal(script.ScriptId, item.ScriptId);
        Assert.Equal(task.TaskId, item.TaskId);
        Assert.Equal("Test Speaker", item.SpeakerName);
        Assert.Equal("PendingReview", item.InventoryStatus);
        Assert.Equal(recording.RecordingId, Assert.Single(item.Recordings).RecordingId);
        var query = new BatchScriptQuery { Query = "test speaker", Group = "inTask", PageSize = 1 };
        Assert.Equal(1, (await ScriptService.GetBatchScriptsAsync(batch.BatchId, query, ct)).Total);
        Assert.Equal(0, (await ScriptService.GetBatchScriptsAsync(batch.BatchId, query with { Group = "available" }, ct)).Total);
        Assert.Equal(1, (await ScriptService.GetBatchScriptsAsync(batch.BatchId, query with { Query = "Câu detail" }, ct)).Total);
        Assert.Contains(item.History, e => e.Type == "Imported");
        Assert.Contains(item.History, e => e.Type == "Task");
        Assert.Contains(item.History, e => e.Type == "Recording");
    }

    [Fact]
    public async Task CreateTaskFromBatchAndSplitWithReviewers_WorksEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;

        var batch = new ImportBatch { ImportedBy = AdminUserId, FileName = "batch.json", BatchName = "Đợt nguồn", ScriptCount = 2, CreatedAt = DateTimeOffset.UtcNow };
        Db.ImportBatches.Add(batch);
        await Db.SaveChangesAsync(ct);

        var s1 = await CreateValidatedScriptAsync($"[vi]Câu [en]one {Guid.NewGuid():N}.", $"[vi]Câu một {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        var s2 = await CreateValidatedScriptAsync($"[vi]Câu [en]two {Guid.NewGuid():N}.", $"[vi]Câu hai {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
        await Db.Scripts.Where(s => s.ScriptId == s1.ScriptId || s.ScriptId == s2.ScriptId)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.ImportBatchId, batch.BatchId), ct);

        var created = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Recording,
            BatchId = batch.BatchId,
            ManagerId = ManagerUserId,
            Description = "Ghi âm từ đợt",
            TargetQty = 2,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(3)
        }, AdminUserId, true, ct);

        Assert.Equal(batch.BatchId, created.Summary.BatchId);
        Assert.Equal(ManagerUserId, created.Summary.ManagerId);
        Assert.Equal(2, created.Items.Count);

        var split = await TaskService.SetAssignmentsAsync(created.Summary.TaskId, new SetTaskAssignmentsRequest
        {
            Assignments = [new AssignmentQuotaRequest { UserId = SpeakerUserId, TargetQty = 2 }],
            Reviewers = [new AssignmentQuotaRequest { UserId = ReviewerUserId, TargetQty = 2 }]
        }, ct, ManagerUserId, false);

        Assert.Single(split.Summary.Assignees);
        Assert.NotNull(split.Summary.Reviewers);
        Assert.Single(split.Summary.Reviewers!);
    }

    [Fact]
    public async Task CreateVideoTask_AttachesSelectedVideos()
    {
        var ct = TestContext.Current.CancellationToken;

        var v1 = new SourceVideo
        {
            YoutubeUrl = $"https://youtube.com/watch?v={Guid.NewGuid():N}"[..40],
            Title = "Video hội thoại 1",
            DurationSec = 120,
            Status = SourceVideoStatus.ReadyForTranscriptReview,
            SubmittedBy = AdminUserId,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        Db.SourceVideos.Add(v1);
        var v2 = new SourceVideo
        {
            YoutubeUrl = "https://youtu.be/task_video_2",
            YoutubeVideoId = "task_video_2",
            Status = SourceVideoStatus.ReadyForTranscriptReview,
            SubmittedBy = AdminUserId,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        Db.SourceVideos.Add(v2);
        var extra = Enumerable.Range(0, 2).Select(_ => new SourceVideo
        {
            YoutubeUrl = $"https://youtu.be/{Guid.NewGuid():N}",
            Status = SourceVideoStatus.ReadyForTranscriptReview,
            SubmittedBy = AdminUserId, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        }).ToArray();
        Db.SourceVideos.AddRange(extra);
        await Db.SaveChangesAsync(ct);

        var created = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video,
            ManagerId = ManagerUserId,
            Description = "Duyệt video mẫu",
            VideoIds = [v1.SourceVideoId, v2.SourceVideoId, .. extra.Select(v => v.SourceVideoId)],
            Deadline = DateTimeOffset.UtcNow.AddDays(5)
        }, AdminUserId, true, ct);

        Assert.Equal(TaskType.Video, created.Summary.TaskType);
        Assert.Equal(4, created.Summary.Progress.TargetQty);
        Assert.Equal(4, await Db.TaskVideos.CountAsync(tv => tv.TaskId == created.Summary.TaskId, ct));
    }

    [Fact]
    public async Task CreateTaskFromBatchRejectsDomainMismatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var batch = new ImportBatch
        {
            ImportedBy = AdminUserId,
            FileName = "mismatch.json",
            BatchName = "Đợt mismatched",
            ScriptCount = 1,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Db.ImportBatches.Add(batch);
        await Db.SaveChangesAsync(ct);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Câu [en]mismatch {Guid.NewGuid():N}.",
            $"[vi]Câu lệch chủ đề {Guid.NewGuid():N}.",
            "ItTechnology",
            AdminUserId);
        await Db.Scripts.Where(s => s.ScriptId == script.ScriptId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ImportBatchId, batch.BatchId), ct);

        await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(
            new CreateTaskRequest
            {
                TaskType = TaskType.Recording,
                BatchId = batch.BatchId,
                Domain = "Education",
                ManagerId = ManagerUserId,
                TargetQty = 1,
                Deadline = DateTimeOffset.UtcNow.AddDays(3)
            },
            AdminUserId,
            true,
            ct));
    }

    [Fact]
    public async Task TwoBatchTasksCannotReserveTheSameScript()
    {
        var ct = TestContext.Current.CancellationToken;
        var batch = new ImportBatch
        {
            ImportedBy = AdminUserId,
            FileName = "single.json",
            BatchName = "Đợt một câu",
            ScriptCount = 1,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Db.ImportBatches.Add(batch);
        await Db.SaveChangesAsync(ct);

        var script = await CreateValidatedScriptAsync(
            $"[vi]Câu [en]single {Guid.NewGuid():N}.",
            $"[vi]Câu duy nhất {Guid.NewGuid():N}.",
            "ItTechnology",
            AdminUserId);
        await Db.Scripts.Where(s => s.ScriptId == script.ScriptId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ImportBatchId, batch.BatchId), ct);

        await TaskService.CreateAsync(
            new CreateTaskRequest
            {
                TaskType = TaskType.Recording,
                BatchId = batch.BatchId,
                ManagerId = ManagerUserId,
                TargetQty = 1,
                Deadline = DateTimeOffset.UtcNow.AddDays(3)
            },
            AdminUserId,
            true,
            ct);

        await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(
            new CreateTaskRequest
            {
                TaskType = TaskType.Recording,
                BatchId = batch.BatchId,
                ManagerId = ManagerUserId,
                TargetQty = 1,
                Deadline = DateTimeOffset.UtcNow.AddDays(3)
            },
            AdminUserId,
            true,
            ct));
    }
}
