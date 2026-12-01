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
            Assignments = [new AssignmentQuotaRequest { UserId = SpeakerUserId, TargetQty = 1 }],
            Reviewers = [new AssignmentQuotaRequest { UserId = ReviewerUserId, TargetQty = 1 }]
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
        await Db.SaveChangesAsync(ct);

        var created = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video,
            ManagerId = ManagerUserId,
            Description = "Duyệt video mẫu",
            VideoIds = [v1.SourceVideoId, v2.SourceVideoId],
            Deadline = DateTimeOffset.UtcNow.AddDays(5)
        }, AdminUserId, true, ct);

        Assert.Equal(TaskType.Video, created.Summary.TaskType);
        Assert.Equal(2, created.Summary.Progress.TargetQty);
        Assert.Equal(2, await Db.TaskVideos.CountAsync(tv => tv.TaskId == created.Summary.TaskId, ct));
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
