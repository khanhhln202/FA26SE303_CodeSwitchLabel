using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.AspNetCore.Http;
using System.Net;
using System.Net.Http.Json;
using CodeSwitchLabel.Api.Controllers;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class ManagerWarehouseTests : IntegrationTestBase
{
    private readonly DatabaseFixture fixture;

    public ManagerWarehouseTests(DatabaseFixture fixture) : base(fixture)
    {
        this.fixture = fixture;
    }

    [Fact]
    public async Task CsvPagesKeepTheSameSnapshotWhenAnotherWriterChangesTheFilter()
    {
        var ct = TestContext.Current.CancellationToken;
        var batch = new ImportBatch { ImportedBy = AdminUserId, FileName = "snapshot.json", BatchName = "before",
            ScriptCount = 101, CreatedAt = DateTimeOffset.UtcNow };
        Db.ImportBatches.Add(batch);
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();
        var response = new DefaultHttpContext().Response;
        using var output = new MemoryStream();
        response.Body = output;
        await BatchCsv.WriteAsync(Db, response, "test", new(), async page =>
        {
            var rows = Db.ImportBatches.Where(b => b.BatchId == batch.BatchId);
            var name = await rows.Select(b => b.BatchName).SingleAsync(ct);
            if (page.Page == 1)
            {
                await using var scope = Services.CreateAsyncScope();
                var writer = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
                await writer.ImportBatches.Where(b => b.BatchId == batch.BatchId)
                    .ExecuteUpdateAsync(set => set.SetProperty(b => b.BatchName, "after"), ct);
            }
            var items = Enumerable.Range(1, 101).Where(i => i > 1 || name == "before")
                .Skip((page.Page - 1) * page.PageSize).Take(page.PageSize)
                .Select(i => new ImportBatchScriptDto($"row-{i}", "", "", ScriptStatus.Validated, "Available",
                    "", default, null, null, null, null, null, [], [])).ToList();
            return new PagedResult<ImportBatchScriptDto>(items, page.Page, page.PageSize, name == "before" ? 101 : 100);
        }, ct);
        Assert.Contains("row-101", System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }

    [Fact]
    public async Task BatchExportUsesFiltersAcrossPagesAndRequiresManagementRole()
    {
        var ct = TestContext.Current.CancellationToken;
        var batch = new ImportBatch { ImportedBy = AdminUserId, FileName = "csv.json", BatchName = "CSV",
            ScriptCount = 2, CreatedAt = DateTimeOffset.UtcNow };
        Db.ImportBatches.Add(batch);
        await Db.SaveChangesAsync(ct);
        foreach (var word in new[] { "export", "other" })
        {
            var script = await CreateValidatedScriptAsync($"[vi]Câu, [en]{word} {Guid.NewGuid():N}.",
                $"[vi]Câu tiếng Việt {Guid.NewGuid():N}.", "ItTechnology", AdminUserId);
            script.ImportBatchId = batch.BatchId;
            Db.ScriptWords.Add(new ScriptWord { ScriptId = script.ScriptId, WordPosition = 1, EnWord = word, ViWord = "từ" });
            await Db.SaveChangesAsync(ct);
        }
        await CommitTestTransactionAsync();
        using var manager = fixture.CreateClientWithAuth(await fixture.GetManagerTokenAsync());
        using var speaker = fixture.CreateClientWithAuth(await fixture.GetSpeakerTokenAsync());
        var path = $"/api/scripts/import/batches/{batch.BatchId}/scripts.csv?group=available&query=export&page=2&pageSize=1";
        Assert.Equal(HttpStatusCode.Forbidden, (await speaker.GetAsync(path, ct)).StatusCode);
        var result = await manager.GetAsync(path, ct);
        result.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", result.Content.Headers.ContentType?.MediaType);
        var csv = await result.Content.ReadAsStringAsync(ct);
        Assert.Contains("\"[vi]Câu, [en]export", csv);
        Assert.DoesNotContain("[en]other", csv);
    }

    [Fact]
    public async Task VideoGroupsCountVisibleSourcesBeforeFilteringAndPaging()
    {
        var ct = TestContext.Current.CancellationToken;
        var warehouse = new ManagerWarehouseController(Db);
        var before = await warehouse.Videos(new PageRequest(), false, ct, WarehouseVideoGroup.InReview);
        void AddClaimed(long submitter, SourceVideoStatus status)
        {
            var video = AddVideo(submitter);
            video.Status = status;
            video.ClaimedBy = ReviewerUserId;
        }
        AddClaimed(AdminUserId, SourceVideoStatus.TranscriptInReview);
        AddClaimed(AdminUserId, SourceVideoStatus.LabelInReview);
        AddClaimed(SpeakerUserId, SourceVideoStatus.CombinedInReview);
        AddVideo(AdminUserId).Status = SourceVideoStatus.ReadyForLabelReview;
        await Db.SaveChangesAsync(ct);

        var page = await warehouse.Videos(new PageRequest { PageSize = 1 }, false, ct, WarehouseVideoGroup.InReview);
        Assert.Equal(before.Total + 2, page.Total);
        Assert.Equal(page.Total, page.StatusCounts[WarehouseVideoGroup.InReview]);
        Assert.Equal(before.StatusCounts.GetValueOrDefault(WarehouseVideoGroup.ReadyForTranscriptReview) + 1,
            page.StatusCounts[WarehouseVideoGroup.ReadyForTranscriptReview]);
        Assert.Single(page.Items);
        Assert.True(page.HasNext);
    }

    [Fact]
    public async Task AdminWarehouse_VideoAssignmentSetsBothStagesAndRemovesVideoFromPicker()
    {
        var ct = TestContext.Current.CancellationToken;
        var adminVideo = AddVideo(AdminUserId);
        var speakerVideo = AddVideo(SpeakerUserId);
        adminVideo.DurationSec = 4;
        var firstSegment = adminVideo.Segments.Single(s => s.Position == 1);
        firstSegment.Text = "Viết code.";
        firstSegment.Language = "vi";
        firstSegment.TaggedText = "[vi]Viết [en]code.";
        firstSegment.Alignment = """[{"source":"code","source_lang":"en","target":"mã","target_lang":"vi"}]""";
        firstSegment.LabelNeedsReview = false;
        await Db.SaveChangesAsync(ct);

        var warehouse = new ManagerWarehouseController(Db);
        var page = await warehouse.Videos(new PageRequest(), assignableOnly: true, ct);
        Assert.Contains(page.Items, v => v.SourceVideoId == adminVideo.SourceVideoId && v.SegmentCount == 2);
        Assert.DoesNotContain(page.Items, v => v.SourceVideoId == speakerVideo.SourceVideoId);
        var result = await warehouse.Video(adminVideo.SourceVideoId, ct);
        var detail = Assert.IsType<WarehouseVideoDetailDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(detail.Segments.Count, detail.Video.SegmentCount);
        Assert.Equal(4m, detail.Video.DurationSec);
        Assert.Equal(new[] { "Viết code.", "Second sentence." }, detail.Segments.Select(s => s.Text));
        var labeled = detail.Segments[0];
        Assert.Equal(firstSegment.SourceSegmentId, labeled.SourceSegmentId);
        Assert.Equal("vi", labeled.Language);
        Assert.Equal("[vi]Viết [en]code.", labeled.TaggedText);
        var alignment = Assert.Single(labeled.Alignment!);
        Assert.Equal("code", alignment.Source);
        Assert.Equal("mã", alignment.Target);
        Assert.False(labeled.LabelNeedsReview);
        Assert.Null(detail.Segments[1].Alignment);
        Assert.IsType<NotFoundResult>((await warehouse.Video(speakerVideo.SourceVideoId, ct)).Result);

        var request = new CreateTaskRequest
        {
            TaskType = TaskType.Video,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(2),
            VideoAssignments = [new(adminVideo.SourceVideoId, SpeakerUserId)]
        };
        await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(request, ManagerUserId, false, ct));

        request = request with { VideoAssignments = [new(adminVideo.SourceVideoId, ReviewerUserId)] };
        var task = await TaskService.CreateAsync(request, ManagerUserId, false, ct);
        var assigned = await Db.TaskVideos.SingleAsync(v => v.TaskId == task.Summary.TaskId, ct);
        Assert.Equal(ReviewerUserId, assigned.TranscriptReviewerUserId);
        Assert.Equal(ReviewerUserId, assigned.LabelsReviewerUserId);
        Assert.Equal(ReviewerUserId, adminVideo.TranscriptAssignedTo);
        var otherManager = new ManagerWarehouseController(Db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                        [new("sub", (ManagerUserId + 100).ToString()), new(System.Security.Claims.ClaimTypes.Role, "TaskManager")], "test"))
                }
            }
        };
        var hidden = (await otherManager.Videos(new PageRequest(), false, ct)).Items
            .Single(v => v.SourceVideoId == adminVideo.SourceVideoId);
        Assert.False(hidden.IsAssignable);
        Assert.Null(hidden.AssignedTaskId);
        var assignedPage = await warehouse.Videos(new PageRequest(), false, ct);
        Assert.Equal(task.Summary.TaskId, assignedPage.Items.Single(v => v.SourceVideoId == adminVideo.SourceVideoId).AssignedTaskId);
        Assert.DoesNotContain((await warehouse.Videos(new PageRequest(), true, ct)).Items,
            v => v.SourceVideoId == adminVideo.SourceVideoId);
        await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(request, ManagerUserId, false, ct));

        await TaskService.CancelAsync(task.Summary.TaskId, ct, ManagerUserId);
        Assert.Equal(TaskVideoStatus.Cancelled, assigned.Status);
        Assert.Null((await warehouse.Videos(new PageRequest(), true, ct)).Items
            .Single(v => v.SourceVideoId == adminVideo.SourceVideoId).AssignedTaskId);
        Assert.Null(adminVideo.TranscriptAssignedTo);
        Assert.Null(adminVideo.LabelsAssignedTo);
        Assert.Contains((await warehouse.Videos(new PageRequest(), true, ct)).Items,
            v => v.SourceVideoId == adminVideo.SourceVideoId);
        await TaskService.CreateAsync(request, ManagerUserId, false, ct);
    }

    [Fact]
    public async Task StandaloneRecordingPackage_RejectsUnavailableScriptsAndRoutesToItsPairedReview()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreateValidatedScriptAsync("[vi]Câu có [en]code.", "[vi]Câu có mã.", "ItTechnology", AdminUserId, enWordCount: 1);
        var request = new CreateTaskRequest
        {
            TaskType = TaskType.Recording,
            Domain = script.Domain,
            TargetQty = 1,
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Deadline = DateTimeOffset.UtcNow.AddDays(2),
            FreePoolOnly = true,
            ScriptIds = [script.ScriptId],
            AssigneeUserIds = [SpeakerUserId]
        };
        var recordingTask = await TaskService.CreateAsync(request, ManagerUserId, false, ct);
        var package = await ScriptAssignmentService.GetPackageAsync(
            SpeakerUserId, recordingTask.Summary.TaskId, ct);
        Assert.Equal(script.ScriptId, Assert.Single(package.Items).ScriptId);
        await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(request, ManagerUserId, false, ct));
        var review = await TaskService.CreateAsync(request with
        {
            TaskType = TaskType.Review,
            TargetQty = 2,
            RecordingTaskId = recordingTask.Summary.TaskId,
            FreePoolOnly = false,
            ScriptIds = null,
            AssigneeUserIds = null
        }, ManagerUserId, false, ct);
        Assert.Equal(1, review.Summary.Progress.TargetQty);
        var recording = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        recording.TaskId = recordingTask.Summary.TaskId;
        await Db.SaveChangesAsync(ct);

        await Services.GetRequiredService<ITaskProgressTracker>().OnRecordingSubmittedAsync(recording, ct);

        Assert.Equal(review.Summary.TaskId, await Db.TaskRecordings.Where(r => r.RecordingId == recording.RecordingId)
            .Select(r => r.TaskId).SingleAsync(ct));
    }

    [Fact]
    public async Task ConcurrentVideoAssignment_OnlyOneRequestCommitsAndWarehouseRequiresManagerRole()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = AddVideo(ManagerUserId);
        var otherManager = await CreateUserAsync($"manager-{Guid.NewGuid():N}@test.local", RoleName.TaskManager);
        var privateVideo = AddVideo(otherManager.UserId);
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();

        using var manager = fixture.CreateClientWithAuth(await CreateAccessTokenAsync(ManagerUserId, RoleName.TaskManager));
        using var speaker = fixture.CreateClientWithAuth(await fixture.GetSpeakerTokenAsync());
        using var reviewer = fixture.CreateClientWithAuth(await fixture.GetReviewerTokenAsync());
        var videoPath = $"/api/task-manager/source-videos/{video.SourceVideoId}";
        using var allowed = await manager.GetAsync(videoPath, ct);
        using var otherManagerVideo = await manager.GetAsync($"/api/task-manager/source-videos/{privateVideo.SourceVideoId}", ct);
        Assert.Equal(HttpStatusCode.NotFound, otherManagerVideo.StatusCode);
        using var speakerDenied = await speaker.GetAsync(videoPath, ct);
        using var reviewerDenied = await reviewer.GetAsync(videoPath, ct);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, speakerDenied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, reviewerDenied.StatusCode);

        var payload = new
        {
            taskType = "Video",
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(2),
            videoAssignments = new[] { new { sourceVideoId = video.SourceVideoId, reviewerUserId = ReviewerUserId } }
        };
        var responses = await Task.WhenAll(
            manager.PostAsJsonAsync("/api/tasks", payload, ct),
            manager.PostAsJsonAsync("/api/tasks", payload, ct));
        using var first = responses[0];
        using var second = responses[1];
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Contains(responses, response => response.StatusCode == HttpStatusCode.UnprocessableEntity);
        Assert.Equal(1, await Db.TaskVideos.CountAsync(v => v.SourceVideoId == video.SourceVideoId, ct));
        var detail = await manager.GetFromJsonAsync<WarehouseVideoDetailDto>(videoPath, ApiJson, ct);
        Assert.NotNull(detail!.Video.AssignedTaskId);
        Assert.False(detail.Video.IsAssignable);
        var list = await manager.GetFromJsonAsync<WarehouseVideoPage>(
            "/api/task-manager/source-videos?statusGroup=ReadyForTranscriptReview&pageSize=1", ApiJson, ct);
        Assert.Equal(list!.Total, list.StatusCounts[WarehouseVideoGroup.ReadyForTranscriptReview]);
    }

    [Fact]
    public async Task RecordingReviewRequest_RollsBackRecordingTaskWhenReviewerIsInvalid()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreateValidatedScriptAsync("[vi]Tôi viết [en]code.", "[vi]Tôi viết mã.", "ItTechnology", AdminUserId, enWordCount: 1);
        Db.ScriptWords.Add(new ScriptWord
        {
            ScriptId = script.ScriptId, WordPosition = 1, EnWord = "code", ViWord = "mã"
        });
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();

        var description = $"Rollback {Guid.NewGuid():N}";
        var startDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var deadline = DateTimeOffset.UtcNow.AddDays(2);
        using var manager = fixture.CreateClientWithAuth(await fixture.GetManagerTokenAsync());
        using var response = await manager.PostAsJsonAsync("/api/tasks/recording-review", new
        {
            recording = new
            {
                taskType = "Recording", script.Domain, description, startDate, deadline,
                targetQty = 1, freePoolOnly = true, scriptIds = new[] { script.ScriptId },
                assigneeUserIds = new[] { SpeakerUserId }
            },
            review = new
            {
                taskType = "Review", script.Domain, startDate, deadline, targetQty = 2,
                assigneeUserIds = new[] { SpeakerUserId }
            }
        }, ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ProblemDetails>(ct);
        Assert.EndsWith("/assignee_role_mismatch", error?.Type);
        Assert.False(await Db.WorkTasks.AnyAsync(t => t.Description == description, ct));
        Assert.False(await Db.TaskScripts.AnyAsync(s => s.ScriptId == script.ScriptId, ct));
    }

    [Fact]
    public async Task RecordingReviewWithSelectedWaveScriptsKeepsItsWarehouseSource()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync($"wave-speaker-{Guid.NewGuid():N}@test.local", RoleName.Speaker);
        var wave = await WaveService.CreateAsync(new CreateWaveRequest
        {
            WaveName = $"Recording package {Guid.NewGuid():N}",
            Domain = "ItTechnology",
            AssignedToUserId = ManagerUserId
        }, ManagerUserId, ct);
        var inside = await CreateValidatedScriptAsync("[vi]Gói ghi âm trong đợt có [en]code.", "[vi]Gói ghi âm trong đợt có mã.", wave.Domain, AdminUserId);
        inside.WaveId = wave.WaveId;
        var outside = await CreateValidatedScriptAsync("[vi]Gói ghi âm ngoài đợt có [en]code.", "[vi]Gói ghi âm ngoài đợt có mã.", wave.Domain, AdminUserId);
        foreach (var script in new[] { inside, outside })
            Db.ScriptWords.Add(new ScriptWord { ScriptId = script.ScriptId, WordPosition = 1, EnWord = "code", ViWord = "mã" });
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();

        using var manager = fixture.CreateClientWithAuth(await CreateAccessTokenAsync(ManagerUserId, RoleName.TaskManager));
        var startDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var deadline = DateTimeOffset.UtcNow.AddDays(2);
        using var response = await manager.PostAsJsonAsync("/api/tasks/recording-review", new
        {
            recording = new
            {
                taskType = "Recording", wave.WaveId, wave.Domain, startDate, deadline,
                targetQty = 1, scriptIds = new[] { inside.ScriptId }, assigneeUserIds = new[] { speaker.UserId }
            },
            review = new { taskType = "Review", wave.WaveId, wave.Domain, startDate, deadline, targetQty = 2 }
        }, ct);

        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(ct));
        var pair = await response.Content.ReadFromJsonAsync<RecordingReviewTasksDto>(ApiJson, ct);
        Assert.NotNull(pair);
        Assert.Equal(inside.ScriptId, Assert.Single(pair.Recording.Items).Id);
        var taskId = pair.Recording.Summary.TaskId;
        Assert.True(await Db.WorkTasks.AnyAsync(t => t.TaskId == taskId && t.WarehouseWaveOnly, ct));

        using var topUp = await manager.PostAsJsonAsync($"/api/tasks/{taskId}/items",
            new { ids = new[] { outside.ScriptId } }, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, topUp.StatusCode);
        var error = await topUp.Content.ReadFromJsonAsync<ProblemDetails>(ct);
        Assert.EndsWith("/wave_insufficient_scripts", error?.Type);
    }

    [Fact]
    public async Task PairedAssignmentRollsBackSpeakerChangesWhenReviewerIsInvalid()
    {
        var ct = TestContext.Current.CancellationToken;
        var description = $"Contribution {Guid.NewGuid():N}";
        await CommitTestTransactionAsync();
        using var manager = fixture.CreateClientWithAuth(await fixture.GetManagerTokenAsync());
        var contribution = new
        {
            taskType = "Contribution", createWaveFromTaskName = true, description,
            domain = "ItTechnology", targetQty = 1, startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(2)
        };
        using var failedCreate = await manager.PostAsJsonAsync("/api/tasks/contribution-review", new
        {
            contribution,
            review = new
            {
                taskType = "Review", domain = "ItTechnology", targetQty = 1, contribution.startDate,
                contribution.deadline, assigneeUserIds = new[] { SpeakerUserId }
            }
        }, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failedCreate.StatusCode);
        Assert.False(await Db.WorkTasks.AnyAsync(t => t.Description == description, ct));
        Assert.False(await Db.Waves.AnyAsync(w => w.WaveName == description, ct));

        using var created = await manager.PostAsJsonAsync("/api/tasks", contribution, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var task = (await created.Content.ReadFromJsonAsync<TaskDetailDto>(ApiJson, ct))!.Summary;

        try
        {
            using var invalid = await manager.PutAsJsonAsync($"/api/tasks/{task.TaskId}/assignments", new
            {
                assignments = new[] { new { userId = SpeakerUserId, targetQty = 1 } },
                pairedReviewers = new[] { new { userId = SpeakerUserId, targetQty = 1 } }
            }, ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            Assert.False(await Db.TaskAssignments.AnyAsync(a => a.TaskId == task.TaskId, ct));
            Assert.False(await Db.WorkTasks.AnyAsync(t => t.ContributionTaskId == task.TaskId, ct));

            using var valid = await manager.PutAsJsonAsync($"/api/tasks/{task.TaskId}/assignments", new
            {
                assignments = new[] { new { userId = SpeakerUserId, targetQty = 1 } },
                pairedReviewers = new[] { new { userId = ReviewerUserId, targetQty = 1 } }
            }, ct);
            Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
            var review = await Db.WorkTasks.SingleAsync(t => t.ContributionTaskId == task.TaskId, ct);
            Assert.Equal(task.WaveId, review.WaveId);
            Assert.True(await Db.TaskAssignments.AnyAsync(a => a.TaskId == review.TaskId && a.UserId == ReviewerUserId, ct));
        }
        finally
        {
            await Db.WorkTasks.Where(t => t.ContributionTaskId == task.TaskId).ExecuteDeleteAsync(ct);
            await Db.WorkTasks.Where(t => t.TaskId == task.TaskId).ExecuteDeleteAsync(ct);
            await Db.Waves.Where(w => w.WaveId == task.WaveId).ExecuteDeleteAsync(ct);
        }
    }

    [Fact]
    public async Task AdminAndManagerCanSubmitYouTubeVideos()
    {
        var ct = TestContext.Current.CancellationToken;
        var sourceVideos = Services.GetRequiredService<ISourceVideoService>();
        foreach (var userId in new[] { AdminUserId, ManagerUserId })
        {
            var videoId = Guid.NewGuid().ToString("N")[..11];
            var result = await sourceVideos.SubmitAsync(new SubmitSourceVideoRequest
            {
                YoutubeUrl = $"https://www.youtube.com/watch?v={videoId}"
            }, userId, ct);

            var saved = await Db.SourceVideos.SingleAsync(v => v.SourceVideoId == result.SourceVideoId, ct);
            Assert.Equal(userId, saved.SubmittedBy);
            Assert.Equal(SourceVideoStatus.Queued, saved.Status);
        }
    }

    private SourceVideo AddVideo(long submitter)
    {
        var now = DateTimeOffset.UtcNow;
        var video = new SourceVideo
        {
            YoutubeUrl = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Status = SourceVideoStatus.ReadyForTranscriptReview,
            SubmittedBy = submitter,
            CreatedAt = now,
            UpdatedAt = now,
            Segments =
            [
                new() { Position = 2, StartSec = 2, EndSec = 4, Text = "Second sentence." },
                new() { Position = 1, StartSec = 0, EndSec = 2, Text = "First sentence." }
            ]
        };
        Db.SourceVideos.Add(video);
        return video;
    }
}
