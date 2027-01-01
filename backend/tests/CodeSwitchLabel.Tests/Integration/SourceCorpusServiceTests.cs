using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CodeSwitchLabel.Api.Controllers;
using CodeSwitchLabel.Api.BackgroundJobs;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using CodeSwitchLabel.Services.Reviews;
using CodeSwitchLabel.Services.WorkTasks;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Luồng corpus hội thoại: gửi link, Reviewer giữ video, chốt câu, cắt clip, xuất ZIP.
/// Chạy trên PostgreSQL thật vì phần khó nhất nằm ở câu SQL giữ hàng
/// (<c>FOR UPDATE SKIP LOCKED</c>) và ràng buộc duy nhất của lược đồ.
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class SourceCorpusServiceTests : IntegrationTestBase
{
    private readonly ISourceVideoService _corpus;

    [Fact]
    public async Task Upload_CancelledBeforeCommit_RemovesStoredInput()
    {
        await CommitTestTransactionAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var storage = new Mock<IObjectStorage>();
        string? key = null;
        storage.Setup(s => s.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), cancellation.Token))
            .Callback<string, string, string, CancellationToken>((path, _, _, _) =>
            {
                key = path;
                cancellation.Cancel();
            }).Returns(Task.CompletedTask);
        var service = CreateCorpus(storage: storage.Object);
        using var input = new MemoryStream("ID3cancelled-upload"u8.ToArray());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.UploadAsync(input, ".mp3", SpeakerUserId, cancellation.Token));
        Assert.NotNull(key);
        storage.Verify(s => s.DeleteAsync(key, CancellationToken.None), Times.Once);
    }
    private readonly StubLabelingHandler _labeling = new();

    private readonly string connectionString;

    public SourceCorpusServiceTests(DatabaseFixture fixture) : base(fixture)
    {
        connectionString = fixture.ConnectionString;
        _corpus = CreateCorpus();
    }

    private SourceVideoService CreateCorpus(IAudioProcessor? audio = null, IObjectStorage? storage = null,
        SourceCorpusOptions? options = null, ITimedAsrClient? timed = null)
    {
        return new SourceVideoService(
            Db,
            storage ?? Services.GetRequiredService<IObjectStorage>(),
            audio ?? Services.GetRequiredService<IAudioProcessor>(),
            timed ?? Services.GetRequiredService<ITimedAsrClient>(),
            CreateLabelPipeline(),
            Services.GetRequiredService<ITaskProgressTracker>(),
            options is null ? Services.GetRequiredService<IOptions<SourceCorpusOptions>>() : Options.Create(options),
            Services.GetRequiredService<TimeProvider>(),
            Services.GetRequiredService<ILogger<SourceVideoService>>());
    }

    [Fact]
    public async Task SegmentAuditOnlyChecksRequestedRowAndDoesNotChangeReviewerWork()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("auditvideo1", ct);
        var segment = new SourceSegment
        {
            SourceVideoId = video.SourceVideoId, Position = 62, StartSec = 0, EndSec = 3,
            Text = "Xin chào", TaggedText = "[vi]Xin chào", Language = "vi",
            TranscriptReviewedBy = ReviewerUserId, LabelsReviewedBy = ReviewerUserId,
            LabelSuggestionSource = "reviewer", LabelNeedsReview = false
        };
        Db.SourceSegments.Add(segment);
        await Db.SaveChangesAsync(ct);
        var result = await _corpus.AuditSegmentAsync(video.SourceVideoId, segment.SourceSegmentId, ct);
        Assert.True(result.Confirmed);
        Assert.Empty(_labeling.InitialSegments);
        Assert.Equal(["Xin chào"], _labeling.CrossCheckSegments);
        Assert.False(Db.ChangeTracker.HasChanges());
        var saved = await Db.SourceSegments.AsNoTracking().SingleAsync(s => s.SourceSegmentId == segment.SourceSegmentId, ct);
        Assert.Equal("[vi]Xin chào", saved.TaggedText);
        Assert.Equal("reviewer", saved.LabelSuggestionSource);
        Assert.Equal(ReviewerUserId, saved.LabelsReviewedBy);
        Assert.Equal(ReviewerUserId, saved.TranscriptReviewedBy);
        Assert.False(saved.LabelNeedsReview);
    }

    [Fact]
    public async Task VideoTaskAllowsFourVideosWithOneAssignedReviewer()
    {
        var ct = TestContext.Current.CancellationToken;
        var videos = new List<SourceVideo>();
        for (var i = 0; i < 4; i++)
            videos.Add(await SeedReadyVideoAsync($"vdo{i:D8}", ct));

        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video, Deadline = DateTimeOffset.UtcNow.AddDays(1),
            VideoIds = [.. videos.Select(video => video.SourceVideoId)]
        }, ManagerUserId, false, ct);
        var controller = TaskVideosControllerFor(AdminUserId, "Admin");
        await controller.Set(task.Summary.TaskId, new SetTaskVideosRequest
        {
            Videos = videos.Select(v => new AssignTaskVideoRequest
                { SourceVideoId = v.SourceVideoId, ReviewerUserId = ReviewerUserId }).ToList()
        }, ct);
        Assert.Equal(4, await Db.TaskVideos.CountAsync(v => v.TaskId == task.Summary.TaskId &&
            v.TranscriptReviewerUserId == ReviewerUserId && v.LabelsReviewerUserId == ReviewerUserId, ct));
    }

    [Fact]
    public async Task VideoUpdateRejectsMachineAndEmptyTaskButRetainsCompletedVideos()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("videorules1", ct);
        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video, Deadline = DateTimeOffset.UtcNow.AddDays(1), VideoIds = [video.SourceVideoId]
        }, ManagerUserId, false, ct);
        var id = task.Summary.TaskId;
        var controller = TaskVideosControllerFor(AdminUserId, "Admin");
        var ai = await Db.AppUsers.SingleAsync(u => u.Email == AiReviewer.Email, ct);
        var invalid = await Assert.ThrowsAsync<UnprocessableException>(() => controller.Set(id, new()
        {
            Videos = [new() { SourceVideoId = video.SourceVideoId, ReviewerUserId = ai.UserId }]
        }, ct));
        Assert.Equal("reviewer_invalid", invalid.Code);
        var empty = await Assert.ThrowsAsync<UnprocessableException>(() => controller.Set(id, new(), ct));
        Assert.Equal("video_task_size_invalid", empty.Code);
        var row = await Db.TaskVideos.SingleAsync(v => v.TaskId == id, ct);
        Assert.Equal(TaskVideoStatus.Queued, row.Status);
        row.Status = TaskVideoStatus.Reviewed;
        await Db.SaveChangesAsync(ct);
        await controller.Set(id, new(), ct);
        var saved = await Db.WorkTasks.AsNoTracking().SingleAsync(t => t.TaskId == id, ct);
        Assert.Equal(1, saved.TargetQty);
        Assert.Equal(WorkTaskStatus.Completed, saved.Status);
    }

    [Fact]
    public async Task VideoUpdateWritesTargetEvenWhenTrackedTaskIsStale()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("videostale1", ct);
        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video, Deadline = DateTimeOffset.UtcNow.AddDays(1), VideoIds = [video.SourceVideoId]
        }, ManagerUserId, false, ct);
        var rows = Db.WorkTasks.Where(t => t.TaskId == task.Summary.TaskId);
        Assert.Equal(1, (await rows.SingleAsync(ct)).TargetQty);
        // Simulate another writer changing the target after the original entity was loaded.
        await rows.ExecuteUpdateAsync(set => set.SetProperty(t => t.TargetQty, 2), ct);
        await TaskVideosControllerFor(AdminUserId, "Admin").Set(task.Summary.TaskId, new()
        {
            Videos = [new() { SourceVideoId = video.SourceVideoId, ReviewerUserId = ReviewerUserId }]
        }, ct);
        Assert.Equal(1, await rows.Select(t => t.TargetQty).SingleAsync(ct));
    }

    [Fact]
    public async Task VideoTaskRejectsOversizedSelection()
    {
        var error = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(
            new CreateTaskRequest
            {
                TaskType = TaskType.Video, Deadline = DateTimeOffset.UtcNow.AddDays(1),
                VideoIds = Enumerable.Range(1, 1001).Select(i => (long)i).ToList()
            }, ManagerUserId, false, TestContext.Current.CancellationToken));
        Assert.Equal("video_task_size_invalid", error.Code);
    }

    [Fact]
    public async Task SegmentApprovalRequiresBothStepsAndPublishesWithoutInventingChecklistAnswers()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("segmenttest", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Combined);
        var saved = await _corpus.SaveCombinedReviewAsync(video.SourceVideoId, ReviewerUserId,
            new SaveCombinedSourceVideoReviewRequest
            {
                Segments = [new CombinedSourceSegmentInput
                    { Position = 1, StartSec = 0, EndSec = 2, Text = "Xin chào", TaggedText = "[vi]Xin chào" }]
            }, ct);
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            _corpus.ApproveSegmentsAsync(video.SourceVideoId, ReviewerUserId, ct));
        Assert.Equal("source_segments_incomplete", error.Code);
        await _corpus.SetSegmentProgressAsync(video.SourceVideoId, saved.Segments[0].SourceSegmentId, ReviewerUserId,
            new SetSourceSegmentProgressRequest { Stage = SourceVideoReviewStage.Combined, Completed = true }, ct);
        var audio = new Mock<IAudioProcessor>();
        audio.Setup(x => x.CutAsync(It.IsAny<string>(), It.IsAny<string>(), 0, 2, ct))
            .Returns((string _, string path, decimal _, decimal _, CancellationToken token) =>
                File.WriteAllBytesAsync(path, [1], token));
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.OpenReadAsync(video.AudioKey!, ct)).ReturnsAsync(new MemoryStream([1]));
        var approved = await CreateCorpus(audio.Object, storage.Object).ApproveSegmentsAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.NotNull(approved.ApprovedAt);
        Assert.Null(approved.QualityChecklistResults);
    }

    [Fact]
    public async Task VideoTask_AllowsOneVideo()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("onevideo001", ct);

        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video,
            Deadline = DateTimeOffset.UtcNow.AddDays(1),
            VideoIds = [video.SourceVideoId]
        }, ManagerUserId, false, ct);

        Assert.Equal(1, task.Summary.Progress.TargetQty);
        Assert.Single(task.Items!);
    }

    [Fact]
    public async Task VideoTask_RejectsZeroTarget()
    {
        var ct = TestContext.Current.CancellationToken;

        var error = await Assert.ThrowsAsync<UnprocessableException>(() => TaskService.CreateAsync(
            new CreateTaskRequest
            {
                TaskType = TaskType.Video,
                TargetQty = 0,
                Deadline = DateTimeOffset.UtcNow.AddDays(1)
            }, ManagerUserId, false, ct));

        Assert.Equal("video_task_size_invalid", error.Code);
    }

    [Fact]
    public async Task CreateVideoTask_AutoFillsTarget_RespectingIncludedAndExcludedVideos()
    {
        var ct = TestContext.Current.CancellationToken;
        var included = await SeedReadyVideoAsync(Guid.NewGuid().ToString("N")[..11], ct);
        var excluded = await SeedReadyVideoAsync(Guid.NewGuid().ToString("N")[..11], ct);
        await SeedReadyVideoAsync(Guid.NewGuid().ToString("N")[..11], ct);
        await SeedReadyVideoAsync(Guid.NewGuid().ToString("N")[..11], ct);

        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video,
            TargetQty = 3,
            VideoIds = [included.SourceVideoId],
            ExcludedVideoIds = [excluded.SourceVideoId],
            Deadline = DateTimeOffset.UtcNow.AddDays(1)
        }, ManagerUserId, false, ct);

        var assignedIds = await Db.TaskVideos
            .Where(item => item.TaskId == task.Summary.TaskId)
            .Select(item => item.SourceVideoId)
            .ToListAsync(ct);

        Assert.Equal(3, assignedIds.Count);
        Assert.Contains(included.SourceVideoId, assignedIds);
        Assert.DoesNotContain(excluded.SourceVideoId, assignedIds);
    }

    [Theory]
    [InlineData(".mp3", "ID3abcdefghijk")]
    [InlineData(".mp4", "0000ftypisom")]
    public async Task Upload_UsesStorageAndExistingTranscriptionQueue(string extension, string signature)
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = System.Text.Encoding.ASCII.GetBytes(signature);
        var storage = new Mock<IObjectStorage>();
        storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(bytes));
        var audio = new Mock<IAudioProcessor>();
        audio.Setup(a => a.ProbeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AudioProbeResult(5, 16000, 1, "pcm_s16le"));
        var asr = new Mock<ITimedAsrClient>();
        asr.Setup(a => a.TranscribeFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AsrTranscript("Xin chào", "test", [new AsrSegment(0, 3, "Xin chào")]));
        var service = CreateCorpus(audio.Object, storage.Object, timed: asr.Object);
        await Assert.ThrowsAsync<UnprocessableException>(() =>
            service.UploadAsync(new MemoryStream(new byte[20]), extension, SpeakerUserId, ct));
        var dto = await service.UploadAsync(new MemoryStream(bytes), extension, SpeakerUserId, ct);
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.UploadAsync(new MemoryStream(bytes), extension, SpeakerUserId, ct));
        var video = await Db.SourceVideos.SingleAsync(x => x.SourceVideoId == dto.SourceVideoId, ct);
        var key = $"source-input/{video.SourceVideoId}";
        storage.Verify(s => s.UploadAsync(key, It.IsAny<string>(), It.IsAny<string>(), ct), Times.Once);
        video.Status = SourceVideoStatus.Processing;
        video.ProcessingToken = Guid.NewGuid();
        await Db.SaveChangesAsync(ct);
        await service.ProcessAsync(video, ct);
        Assert.Null(video.ProcessingToken);
        storage.Verify(s => s.OpenReadAsync(key, ct), Times.Once);
        Assert.Equal(SourceVideoStatus.ReadyForTranscriptReview, video.Status);
        Assert.Equal("Xin chào", video.Transcript);
    }

    [Fact]
    public async Task ReclaimedVideo_RejectsLatePublishAndDeletesOnlyStagedAudio()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("lateowner01", ct);
        var oldToken = Guid.NewGuid();
        var newToken = Guid.NewGuid();
        video.Status = SourceVideoStatus.Processing;
        video.ProcessingToken = oldToken;
        video.YoutubeUrl = "upload://late.mp3";
        await Db.SaveChangesAsync(ct);
        var storage = new Mock<IObjectStorage>();
        storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(() => new MemoryStream([1, 2, 3]));
        var audio = new Mock<IAudioProcessor>();
        audio.Setup(a => a.ProbeAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AudioProbeResult(5, 16000, 1, "pcm_s16le"));
        var asr = new Mock<ITimedAsrClient>();
        asr.Setup(a => a.TranscribeFileAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AsrTranscript("Late", "test", [new AsrSegment(0, 3, "Late")]));
        // Simulate a new worker claiming the row while the old worker still has its tracked copy.
        await Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE source_video SET processing_token={newToken} WHERE source_video_id={video.SourceVideoId}", ct);
        await CreateCorpus(audio.Object, storage.Object, timed: asr.Object).ProcessAsync(video, ct);
        await Db.Entry(video).ReloadAsync(ct);
        Assert.Equal(newToken, video.ProcessingToken);
        Assert.Equal("source-audio/test.wav", video.AudioKey);
        Assert.False(await Db.SourceSegments.AnyAsync(s => s.SourceVideoId == video.SourceVideoId, ct));
        storage.Verify(s => s.DeleteAsync($"source-audio/{video.SourceVideoId}/{oldToken:N}.wav",
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task AlternativeLinks_KeepOnlyCanonicalPublicVideoUrls()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var link in new[] { "https://www.facebook.com/reel/123456", "https://www.tiktok.com/@demo/video/123456" })
        {
            var result = await _corpus.SubmitAsync(new() { YoutubeUrl = link + "?ref=ignored" }, SpeakerUserId, ct);
            Assert.Equal(link, result.YoutubeUrl);
        }
        Assert.Null(SourceCorpusRules.AlternativeUrl("https://facebook.com.example.org/reel/123456"));
        Assert.Null(SourceCorpusRules.AlternativeUrl("http://localhost/reel/123456"));
    }

    [Fact]
    public async Task Queue_SkipsDelayedAndLiveClaimsAndRecoversExpiredOwner()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateCorpus(options: new SourceCorpusOptions { YtDlpPath = Guid.NewGuid().ToString() });
        // Other tests may have committed videos in the shared fixture. Isolate this transaction.
        await Db.Database.ExecuteSqlRawAsync("UPDATE source_video SET status = 'failed' WHERE status IN ('queued','processing')", ct);
        var first = await service.SubmitAsync(new() { YoutubeUrl = "https://youtu.be/aaaaaaaaaaa" }, SpeakerUserId, ct);
        var second = await service.SubmitAsync(new() { YoutubeUrl = "https://youtu.be/bbbbbbbbbbb" }, SpeakerUserId, ct);
        var delayed = await Db.SourceVideos.FindAsync([first.SourceVideoId], ct);
        delayed!.NextRetryAt = DateTimeOffset.UtcNow.AddHours(1);
        var active = await Db.SourceVideos.FindAsync([second.SourceVideoId], ct);
        active!.Status = SourceVideoStatus.Processing;
        active.ProcessingToken = Guid.NewGuid();
        active.HeartbeatAt = DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync(ct);
        Assert.False(await service.ProcessNextAsync(ct));

        var previous = active.ProcessingToken;
        active.HeartbeatAt = DateTimeOffset.UtcNow.AddHours(-1);
        await Db.SaveChangesAsync(ct);
        Guid? claimed = null;
        Assert.True(await service.ProcessNextAsync(ct, (_, owner) => claimed = owner));
        Assert.NotNull(claimed);
        Assert.NotEqual(previous, claimed);
        Assert.Null(active.ProcessingToken);
        Assert.Null(active.HeartbeatAt);
        Assert.True(active.NextRetryAt > DateTimeOffset.UtcNow);
        Assert.Equal(0, delayed.Attempts);
        Assert.False(await service.ProcessNextAsync(ct));
    }

    [Theory]
    [InlineData("source_rate_limited", true)]
    [InlineData("source_video_unavailable", false)]
    [InlineData("source_download_timeout", true)]
    public async Task Queue_ClassifiesFailures(string code, bool retry)
    {
        var ct = TestContext.Current.CancellationToken;
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.OpenReadAsync(It.IsAny<string>(), ct))
            .ThrowsAsync(new UnprocessableException(code, "Test failure"));
        var service = CreateCorpus(storage: storage.Object);
        var video = await SeedReadyVideoAsync("retrycase01", ct);
        video.YoutubeUrl = "upload://test.mp3";
        video.Status = SourceVideoStatus.Processing;
        video.Attempts = 1;
        video.ProcessingToken = Guid.NewGuid();
        await Db.SaveChangesAsync(ct);
        await service.ProcessAsync(video, ct);
        await Db.Entry(video).ReloadAsync(ct);
        Assert.Equal(retry ? SourceVideoStatus.Queued : SourceVideoStatus.Failed, video.Status);
        Assert.Equal(retry, video.NextRetryAt.HasValue);
        Assert.Null(video.ProcessingToken);
    }

    private sealed class AsrErrorHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public async Task TimedClientFailuresRespectRetryPolicy(HttpStatusCode status, bool retry)
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient(new AsrErrorHandler(status));
        var client = new WhisperAsrClient(http, new AsrOptions { Endpoint = "https://asr.test", Model = "test" },
            NullLogger<WhisperAsrClient>.Instance);
        var storage = new Mock<IObjectStorage>();
        storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), ct)).ReturnsAsync(() => new MemoryStream([1, 2, 3]));
        var audio = new Mock<IAudioProcessor>();
        audio.Setup(a => a.ProbeAsync(It.IsAny<string>(), ct))
            .ReturnsAsync(new AudioProbeResult(5, 16000, 1, "pcm_s16le"));
        audio.Setup(a => a.ConvertToMp3Async(It.IsAny<string>(), It.IsAny<string>(), ct, It.IsAny<int?>()))
            .Returns((string _, string path, CancellationToken token, int? _) => File.WriteAllBytesAsync(path, [1], token));
        var video = await SeedReadyVideoAsync("asrstatus01", ct);
        video.YoutubeUrl = "upload://test.mp3";
        video.Status = SourceVideoStatus.Processing;
        video.Attempts = 1;
        video.ProcessingToken = Guid.NewGuid();
        await Db.SaveChangesAsync(ct);
        await CreateCorpus(audio.Object, storage.Object, timed: client).ProcessAsync(video, ct);
        await Db.Entry(video).ReloadAsync(ct);
        Assert.Contains(((int)status).ToString(), video.ErrorMessage);
        Assert.Equal(retry ? SourceVideoStatus.Queued : SourceVideoStatus.Failed, video.Status);
        Assert.Equal(retry, video.NextRetryAt.HasValue);
    }

    [Fact]
    public async Task PausedTimedClientLeavesQueuedUploadUntouched()
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        var client = new WhisperAsrClient(http, new AsrOptions(), NullLogger<WhisperAsrClient>.Instance);
        client.Cooldown.Pause(TimeSpan.FromMinutes(5));
        var video = await SeedReadyVideoAsync("cooldown002", ct);
        video.YoutubeUrl = "upload://test.mp3";
        video.Status = SourceVideoStatus.Queued;
        await Db.SaveChangesAsync(ct);
        Assert.False(await CreateCorpus(timed: client).ProcessNextAsync(ct, (_, _) => Assert.Fail("Unexpected claim")));
        await Db.Entry(video).ReloadAsync(ct);
        Assert.Equal(SourceVideoStatus.Queued, video.Status);
        Assert.Equal(0, video.Attempts);
        Assert.Null(video.ProcessingToken);
    }

    [Fact]
    public async Task LocalCooldownPreservesLastAttempt()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new AsrCooldown();
        gate.Pause(TimeSpan.FromMinutes(5));
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.OpenReadAsync(It.IsAny<string>(), ct))
            .ThrowsAsync(Assert.Throws<AsrCooldownException>(() => gate.Enter()));
        var service = CreateCorpus(storage: storage.Object, options: new SourceCorpusOptions { MaxAttempts = 3 });
        var video = await SeedReadyVideoAsync("cooldown001", ct);
        video.YoutubeUrl = "upload://test.mp3";
        video.Status = SourceVideoStatus.Processing;
        video.Attempts = 3;
        video.ProcessingToken = Guid.NewGuid();
        await Db.SaveChangesAsync(ct);
        await service.ProcessAsync(video, ct);
        await Db.Entry(video).ReloadAsync(ct);
        Assert.Equal(SourceVideoStatus.Queued, video.Status);
        Assert.Equal(2, video.Attempts);
        Assert.Equal(gate.Until!.Value.ToUnixTimeMilliseconds(), video.NextRetryAt!.Value.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task Worker_RenewsHeartbeatAndCancelsJobAfterOwnershipChanges()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var jobs = new Mock<ISourceVideoService>();
        await using var provider = new ServiceCollection()
            .AddDbContext<CodeSwitchLabelDbContext>(o => o.UseNpgsql(connectionString))
            .AddSingleton(jobs.Object).BuildServiceProvider();
        await using var scope = Services.CreateAsyncScope();
        var observer = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var owner = Guid.NewGuid();
        var video = new SourceVideo
        {
            YoutubeUrl = "https://youtu.be/heartbeat01", YoutubeVideoId = "heartbeat01",
            SubmittedBy = await observer.AppUsers.MinAsync(u => u.UserId, ct),
            Status = SourceVideoStatus.Processing, ProcessingToken = owner,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        jobs.Setup(x => x.ProcessNextAsync(It.IsAny<CancellationToken>(), It.IsAny<Action<long, Guid>>()))
            .Returns(async (CancellationToken job, Action<long, Guid> claim) =>
            {
                claim(video.SourceVideoId, owner);
                while (video.HeartbeatAt == null)
                {
                    await Task.Delay(100, ct);
                    await observer.Entry(video).ReloadAsync(ct);
                }
                Assert.False(job.IsCancellationRequested);
                video.ProcessingToken = Guid.NewGuid();
                await observer.SaveChangesAsync(ct);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(Timeout.Infinite, job));
                ct.ThrowIfCancellationRequested();
                return true;
            });
        var worker = new SourceVideoWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new SourceCorpusOptions { HeartbeatSeconds = 1 }), NullLogger<SourceVideoWorker>.Instance);
        observer.SourceVideos.Add(video);
        await observer.SaveChangesAsync(ct);
        try { Assert.True(await worker.TryProcessAsync(0, ct)); }
        finally
        {
            await observer.SourceVideos.Where(v => v.SourceVideoId == video.SourceVideoId)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Worker_SlotsAreSharedAcrossSessionsAndIndependentOfExports()
    {
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = new Mock<ISourceVideoService>();
        jobs.Setup(x => x.ProcessNextAsync(It.IsAny<CancellationToken>(), It.IsAny<Action<long, Guid>>()))
            .Returns(() => { entered.TrySetResult(); return resume.Task; });
        await using var provider = new ServiceCollection()
            .AddDbContext<CodeSwitchLabelDbContext>(o => o.UseNpgsql(connectionString))
            .AddSingleton(jobs.Object).BuildServiceProvider();
        SourceVideoWorker CreateWorker() => new(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new SourceCorpusOptions { GlobalSlots = 2 }), NullLogger<SourceVideoWorker>.Instance);

        await Db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(431509, 2)", ct);
        var first = CreateWorker().TryProcessAsync(0, ct);
        try
        {
            await Task.WhenAny(entered.Task, first).WaitAsync(TimeSpan.FromSeconds(15), ct);
            if (first.IsCompleted) Assert.True(await first);
            Assert.False(await CreateWorker().TryProcessAsync(0, ct));
            resume.SetResult(true);
            Assert.True(await CreateWorker().TryProcessAsync(1, ct));
        }
        finally { resume.TrySetResult(true); }
        Assert.True(await first);
        Assert.True(await CreateWorker().TryProcessAsync(0, ct));
    }

    [Fact]
    public async Task DownloadFailure_UsesRetryBudgetAndAllowsManualRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateCorpus(options: new SourceCorpusOptions
        {
            MaxAttempts = 2,
            YtDlpPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing")
        });
        var created = await service.SubmitAsync(
            new SubmitSourceVideoRequest { YoutubeUrl = "https://youtu.be/dQw4w9WgXcQ" }, SpeakerUserId, ct);
        var video = await Db.SourceVideos.SingleAsync(v => v.SourceVideoId == created.SourceVideoId, ct);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            video.Status = SourceVideoStatus.Processing;
            video.Attempts = attempt;
            await Db.SaveChangesAsync(ct);
            await service.ProcessAsync(video, ct);
            await Db.Entry(video).ReloadAsync(ct);
            Assert.Equal(attempt == 1 ? SourceVideoStatus.Queued : SourceVideoStatus.Failed, video.Status);
            Assert.False(string.IsNullOrWhiteSpace(video.ErrorMessage));
            Assert.Null(video.AudioKey);
            Assert.Null(video.Transcript);
        }
        await service.RetryAsync(video.SourceVideoId, ct);
        await Db.Entry(video).ReloadAsync(ct);
        Assert.Equal(SourceVideoStatus.Queued, video.Status);
        Assert.Equal(0, video.Attempts);
        Assert.Null(video.ErrorMessage);
        await Assert.ThrowsAsync<ConflictException>(() => service.RetryAsync(video.SourceVideoId, ct));
    }

    [Fact]
    public async Task ShutdownOnFinalAttempt_RequeuesWithoutSpendingRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await _corpus.SubmitAsync(
            new SubmitSourceVideoRequest { YoutubeUrl = "https://youtu.be/dQw4w9WgXcQ" }, SpeakerUserId, ct);
        var video = await Db.SourceVideos.SingleAsync(v => v.SourceVideoId == created.SourceVideoId, ct);
        var limit = Services.GetRequiredService<IOptions<SourceCorpusOptions>>().Value.MaxAttempts;
        video.Status = SourceVideoStatus.Processing;
        video.Attempts = limit;
        await Db.SaveChangesAsync(ct);
        using var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ((SourceVideoService)_corpus).ProcessAsync(video, shutdown.Token));
        await Db.Entry(video).ReloadAsync(ct);
        Assert.Equal(SourceVideoStatus.Queued, video.Status);
        Assert.Equal(limit - 1, video.Attempts);
        Assert.Null(video.AudioKey);
    }

    [Fact]
    public async Task Submit_ChuanHoaLink_VaChanGuiTrung()
    {
        var ct = TestContext.Current.CancellationToken;

        var created = await _corpus.SubmitAsync(
            new SubmitSourceVideoRequest { YoutubeUrl = "https://youtu.be/dQw4w9WgXcQ?t=3" },
            SpeakerUserId, ct);

        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", created.YoutubeUrl);
        Assert.Equal(SourceVideoStatus.Queued, created.Status);

        var trung = await Assert.ThrowsAsync<ConflictException>(() => _corpus.SubmitAsync(
            new SubmitSourceVideoRequest { YoutubeUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ" },
            SpeakerUserId, ct));

        Assert.Equal("source_video_exists", trung.Code);
    }

    [Fact]
    public async Task MovingLastVideoRemovesPreviousReviewerDuty()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("abcdefghijk", ct);
        var next = await AddSecondReviewerAsync(ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        Db.TaskAssignments.Add(new TaskAssignment { TaskId = task.TaskId, UserId = ReviewerUserId,
            TargetQty = 1, AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
        await Db.SaveChangesAsync(ct);
        var item = await Db.TaskVideos.SingleAsync(v => v.TaskId == task.TaskId, ct);
        item.TranscriptReviewerUserId = item.LabelsReviewerUserId = null;
        video.TranscriptAssignedTo = video.LabelsAssignedTo = null;
        await Db.SaveChangesAsync(ct);
        Assert.DoesNotContain(await Tasks.GetDutiesAsync(ManagerUserId, false, ct), d => d.TaskId == task.TaskId);
        await _corpus.AssignReviewerAsync(video.SourceVideoId,
            new AssignSourceVideoReviewerRequest { ReviewerId = next, Stage = SourceVideoReviewStage.Transcript }, ct);
        var duty = Assert.Single(await Tasks.GetDutiesAsync(ManagerUserId, false, ct), d => d.TaskId == task.TaskId);
        Assert.Equal(next, duty.UserId);
        Assert.True(duty.Doing);

        task.CreatedAt = DateTimeOffset.UtcNow.AddDays(-2);
        task.Deadline = DateTimeOffset.UtcNow.AddDays(-1);
        await Db.SaveChangesAsync(ct);
        Assert.False(Assert.Single(await Tasks.GetDutiesAsync(ManagerUserId, false, ct),
            d => d.TaskId == task.TaskId).Doing);
        video.ClaimedBy = next;
        video.Status = SourceVideoStatus.TranscriptInReview;
        video.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
        await Db.SaveChangesAsync(ct);
        Assert.True(Assert.Single(await Tasks.GetDutiesAsync(ManagerUserId, false, ct),
            d => d.TaskId == task.TaskId).Doing);
    }

    [Fact]
    public async Task Duyet_CatClipRoiMoiXuatHienTrongExportTheoVideo()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("abcdefghijk", ct);
        var secondReviewerId = await AddSecondReviewerAsync(ct);

        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        var assignment = await Db.TaskVideos.SingleAsync(
            item => item.TaskId == task.TaskId && item.SourceVideoId == video.SourceVideoId, ct);
        assignment.LabelsReviewerUserId = secondReviewerId;
        video.LabelsAssignedTo = secondReviewerId;
        await Db.SaveChangesAsync(ct);
        Assert.DoesNotContain(await Tasks.GetDutiesAsync(ManagerUserId, false, ct), d => d.TaskId == task.TaskId);

        await _corpus.AssignReviewerAsync(video.SourceVideoId,
            new AssignSourceVideoReviewerRequest
            {
                ReviewerId = ReviewerUserId,
                Stage = SourceVideoReviewStage.Transcript
            }, ct);
        Assert.Equal(ReviewerUserId, assignment.TranscriptReviewerUserId);
        Assert.Equal(ReviewerUserId, assignment.LabelsReviewerUserId);

        var notAssigned = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _corpus.ClaimNextAsync(secondReviewerId, task.TaskId, ct, SourceVideoReviewStage.Transcript));
        Assert.Equal("video_task_not_assigned", notAssigned.Code);

        var claimed = await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);

        Assert.NotNull(claimed);
        Assert.Equal(video.SourceVideoId, claimed.SourceVideoId);
        Assert.Equal(SourceVideoStatus.TranscriptInReview, claimed.Status);
        Assert.NotNull(claimed.AudioUrl);

        var prematureLabelApproval = await Assert.ThrowsAsync<ConflictException>(
            () => _corpus.ApproveAsync(video.SourceVideoId, secondReviewerId, ct));
        Assert.Equal("source_video_not_in_review", prematureLabelApproval.Code);

        var segmentRequest = new SaveSourceSegmentsRequest
        {
            Segments =
            [
                new SourceSegmentInput
                {
                    StartSec = 0, EndSec = 2.5m, Text = "Xin chào", Language = "vi"
                },
                new SourceSegmentInput
                {
                    StartSec = 2.5m, EndSec = 6, Text = "hello", Language = "en"
                }
            ]
        };
        var saved = await _corpus.SaveSegmentsAsync(
            video.SourceVideoId, ReviewerUserId,
            segmentRequest, ct);

        Assert.Equal(2, saved.Segments.Count);
        var checkedSegment = await _corpus.SetSegmentProgressAsync(
            video.SourceVideoId, saved.Segments[0].SourceSegmentId, ReviewerUserId,
            new SetSourceSegmentProgressRequest
            {
                Stage = SourceVideoReviewStage.Transcript,
                Completed = true
            }, ct);
        Assert.Equal(ReviewerUserId, checkedSegment.Segments[0].TranscriptReviewedBy);
        Assert.True(checkedSegment.Segments[0].TranscriptCompleted);
        Assert.False(checkedSegment.Segments[0].LabelsCompleted);

        var savedAgain = await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId, segmentRequest, ct);
        Assert.Equal(ReviewerUserId, savedAgain.Segments[0].TranscriptReviewedBy);
        Assert.True(savedAgain.Segments[0].TranscriptCompleted);
        var claimedVideo = await Db.SourceVideos.SingleAsync(v => v.SourceVideoId == video.SourceVideoId, ct);
        claimedVideo.ClaimExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-61);
        await Db.SaveChangesAsync(ct);

        var resumed = await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        Assert.Equal(video.SourceVideoId, resumed?.SourceVideoId);
        Assert.Equal(ReviewerUserId, resumed?.Segments[0].TranscriptReviewedBy);

        var transcriptApproved = await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal(["vi", "en"], transcriptApproved.Segments.Select(segment => segment.Language));
        var labelsClaim = await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        Assert.NotNull(labelsClaim);
        Assert.Equal(video.SourceVideoId, labelsClaim.SourceVideoId);
        SaveSourceSegmentLabelsRequest Labels(string target) => new()
        {
            Segments =
            [
                new SourceSegmentLabelInput { Position = 1, Language = "vi" },
                new SourceSegmentLabelInput { Position = 2, Language = "en", Alignment = [new() { Source = "hello", Target = target }] }
            ]
        };
        await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId, Labels(""), ct);
        var missing = await Assert.ThrowsAsync<UnprocessableException>(() =>
            _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct));
        Assert.Equal("source_alignment_incomplete", missing.Code);
        Assert.Contains("hello", missing.Message);
        await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId, Labels("xin chào"), ct);

        var approved = await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal(SourceVideoStatus.Approved, approved.Status);
        Assert.Equal(ReviewerUserId, approved.TranscriptReviewedBy);
        Assert.Equal(ReviewerUserId, approved.LabelsReviewedBy);

        var clips = await Db.SourceSegments.AsNoTracking()
            .Where(s => s.SourceVideoId == video.SourceVideoId)
            .OrderBy(s => s.Position)
            .ToListAsync(ct);

        Assert.All(clips, clip => Assert.NotNull(clip.ClipKey));

        var file = await _corpus.ExportAsync(ct);
        file.Content.Position = 0;

        using var zip = new ZipArchive(file.Content, ZipArchiveMode.Read);
        var jsonEntry = zip.Entries.Single(e => e.FullName.EndsWith(
            $"/{video.SourceVideoId:D3}/video{video.SourceVideoId}.json", StringComparison.Ordinal));
        var prefix = jsonEntry.FullName[..^5];
        using var srt = new StreamReader(zip.GetEntry($"{prefix}.srt")!.Open());
        Assert.Equal("1\n00:00:00,000 --> 00:00:02,500\nXin chào\n\n2\n00:00:02,500 --> 00:00:06,000\nhello\n",
            await srt.ReadToEndAsync(ct));
        Assert.NotNull(zip.GetEntry($"{prefix}.tsv"));
        Assert.NotNull(zip.GetEntry($"{prefix}.txt"));
        using var vtt = new StreamReader(zip.GetEntry($"{prefix}.vtt")!.Open());
        Assert.Equal("WEBVTT\n\n00:00:00.000 --> 00:00:02.500\nXin chào\n\n00:00:02.500 --> 00:00:06.000\nhello\n",
            await vtt.ReadToEndAsync(ct));
        Assert.NotNull(zip.GetEntry($"{prefix}.wav"));

        using var json = await JsonDocument.ParseAsync(jsonEntry.Open(), cancellationToken: ct);
        var exportedSegments = json.RootElement.GetProperty("segments").EnumerateArray().ToList();
        Assert.Equal(2, exportedSegments.Count);
        Assert.Equal("vi", exportedSegments[0].GetProperty("language").GetString());
        Assert.Equal("en", exportedSegments[1].GetProperty("language").GetString());
        Assert.Equal("Xin chào", exportedSegments[0].GetProperty("text").GetString());
        var folder = jsonEntry.FullName[..jsonEntry.FullName.LastIndexOf('/')];
        const string segmentId = "segment_00001";
        var segmentWav = zip.GetEntry($"{folder}/{segmentId}.wav");
        var segmentTxt = zip.GetEntry($"{folder}/{segmentId}.txt");
        Assert.NotNull(segmentWav);
        Assert.NotNull(segmentTxt);
        Assert.True(segmentWav!.Length > 0);
        using var txtReader = new StreamReader(segmentTxt!.Open());
        Assert.Equal("Xin chào", await txtReader.ReadToEndAsync(ct));
        var manifestEntry = zip.GetEntry("manifest.json");
        Assert.NotNull(manifestEntry);
        using var manifest = await JsonDocument.ParseAsync(manifestEntry!.Open(), cancellationToken: ct);
        var manifestVideo = manifest.RootElement.EnumerateArray().Single();
        Assert.Equal(video.YoutubeVideoId, manifestVideo.GetProperty("youtube_video_id").GetString());
        var manifestSegment = manifestVideo.GetProperty("segments").EnumerateArray().First();
        Assert.Equal(1, manifestSegment.GetProperty("position").GetInt32());
        Assert.Equal("vi", manifestSegment.GetProperty("language").GetString());
        Assert.Equal("segment_00001.wav", manifestSegment.GetProperty("wav").GetString());

        var otherVideo = await SeedReadyVideoAsync("otherexport01", ct);
        var otherTask = await CreateVideoTaskAsync(otherVideo, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, otherTask.TaskId, ct);
        await _corpus.SaveSegmentsAsync(otherVideo.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Another video" }]
            }, ct);
        await _corpus.ApproveTranscriptAsync(otherVideo.SourceVideoId, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, otherTask.TaskId, ct, SourceVideoReviewStage.Labels);
        await _corpus.ApproveAsync(otherVideo.SourceVideoId, ReviewerUserId, ct);

        var videoFile = await _corpus.ExportVideoAsync(video.SourceVideoId, ct);
        Assert.Equal($"source-video-{video.SourceVideoId}.zip", videoFile.FileName);
        using (videoFile.Content)
        using (var videoZip = new ZipArchive(videoFile.Content, ZipArchiveMode.Read))
        {
            Assert.DoesNotContain(videoZip.Entries, entry =>
                entry.FullName.Contains($"/{otherVideo.SourceVideoId:D3}/", StringComparison.Ordinal));
            using var videoManifest = await JsonDocument.ParseAsync(
                videoZip.GetEntry("manifest.json")!.Open(), cancellationToken: ct);
            var exportedVideo = Assert.Single(videoManifest.RootElement.EnumerateArray().ToList());
            Assert.Equal(video.YoutubeVideoId, exportedVideo.GetProperty("youtube_video_id").GetString());
        }

        var pendingVideo = await SeedReadyVideoAsync("pendingvid1", ct);
        await Assert.ThrowsAsync<ConflictException>(() => _corpus.ExportVideoAsync(pendingVideo.SourceVideoId, ct));

        file = await _corpus.ExportAsync(ct);
        file.Content.Position = 0;
        using var filteredZip = new ZipArchive(file.Content, ZipArchiveMode.Read);
        Assert.DoesNotContain(filteredZip.Entries, entry =>
            entry.FullName.Contains($"/{pendingVideo.SourceVideoId:D3}/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApproveTranscript_AutoSuggestsLabelsBeforeReviewerApprovesThem()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("zyxwvutsrqp", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        await _corpus.SaveSegmentsAsync(
            video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments =
                [
                    new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Xin chào" }
                ]
            }, ct);
        var transcript = await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal("vi", Assert.Single(transcript.Segments).Language);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);

        var approved = await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal(SourceVideoStatus.Approved, approved.Status);
        Assert.Equal(ReviewerUserId, approved.LabelsReviewedBy);
    }

    [Fact]
    public async Task ApproveTranscript_CrossChecksAllSegmentsAndSendsOnlyIncompleteOnesToInitialModel()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("selective001", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments =
                [
                    new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Tiếng Việt" },
                    new SourceSegmentInput { StartSec = 2, EndSec = 4, Text = "ban" },
                    new SourceSegmentInput { StartSec = 4, EndSec = 6, Text = "Hello" }
                ]
            }, ct);

        var transcript = await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);

        Assert.Equal(["Tiếng Việt", "ban", "Hello"], _labeling.CrossCheckSegments);
        Assert.Equal(["ban", "Hello"], _labeling.InitialSegments);
        Assert.Equal(["vi", "vi", "en"], transcript.Segments.Select(segment => segment.Language));
        Assert.Equal(["[vi]Tiếng Việt", "[vi]ban", "[en]Hello"],
            transcript.Segments.Select(segment => segment.TaggedText));
    }

    [Fact]
    public async Task TranscriptProgress_DoesNotOverwriteAnEditMadeWhileModelsRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("racevideo01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        var saved = await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Hello!" }]
            }, ct);
        var segmentId = Assert.Single(saved.Segments).SourceSegmentId;
        _labeling.OnInitialRequest = async token =>
        {
            await Db.SourceSegments.Where(segment => segment.SourceSegmentId == segmentId)
                .ExecuteUpdateAsync(update => update.SetProperty(segment => segment.Text, "Đã sửa."), token);
        };

        var error = await Assert.ThrowsAsync<ConflictException>(() => _corpus.SetSegmentProgressAsync(
            video.SourceVideoId, segmentId, ReviewerUserId,
            new SetSourceSegmentProgressRequest { Stage = SourceVideoReviewStage.Transcript, Completed = true }, ct));

        Assert.Equal("source_video_review_changed", error.Code);
        var current = await Db.SourceSegments.AsNoTracking().SingleAsync(segment => segment.SourceSegmentId == segmentId, ct);
        Assert.Equal("Đã sửa.", current.Text);
        Assert.Null(current.TaggedText);
        Assert.Null(current.TranscriptReviewedBy);
    }

    [Fact]
    public async Task Approve_RecordsLearnedWordVoteFromLlm()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("learnvote01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Mình ko rảnh." }]
            }, ct);

        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);

        await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);

        var learned = await Db.LearnedWords.SingleAsync(word => word.Word == "ko", ct);
        Assert.Equal(1, learned.ViVotes);
    }

    [Fact]
    public async Task Approve_DoesNotRecordVoteForReviewerEditedLabel()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("learnedit01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Mình ko rảnh." }]
            }, ct);

        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);
        await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentLabelsRequest
            {
                Segments =
                [
                    new SourceSegmentLabelInput
                    {
                        Position = 1,
                        Language = "vi",
                        TaggedText = "[vi]Mình [en]ko [vi]rảnh.",
                        Alignment = [new() { Source = "ko", Target = "không" }]
                    }
                ]
            }, ct);

        await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);

        Assert.Null(await Db.LearnedWords.FindAsync(["ko"], ct));
    }

    [Fact]
    public async Task Approve_CountsOneVotePerWordPerVideo()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("learncap01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments =
                [
                    new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Mình ko rảnh." },
                    new SourceSegmentInput { StartSec = 2, EndSec = 4, Text = "Mình ko ib." }
                ]
            }, ct);

        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);

        await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);

        var learned = await Db.LearnedWords.SingleAsync(word => word.Word == "ko", ct);
        Assert.Equal(1, learned.ViVotes);
        var second = await Db.LearnedWords.SingleAsync(word => word.Word == "ib", ct);
        Assert.Equal(1, second.ViVotes);
    }

    [Fact]
    public async Task RecordLearnedWords_ConflictingRolesInOneRunAreSkipped()
    {
        var ct = TestContext.Current.CancellationToken;

        await LearnedWordStore.RecordAsync(Db,
            [("ko", LearnedWordRole.Vietnamese), ("ko", LearnedWordRole.English)], ct);

        Assert.Null(await Db.LearnedWords.FindAsync(["ko"], ct));
    }

    [Fact]
    public async Task ApproveTranscript_UsesLearnedWordAndStripsPunctuation()
    {
        var ct = TestContext.Current.CancellationToken;
        Db.LearnedWords.Add(new LearnedWord
        {
            Word = "ko", ViVotes = 2, UpdatedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);

        var video = await SeedReadyVideoAsync("learnskip01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Mình ko rảnh." }]
            }, ct);

        var transcript = await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);

        var segment = Assert.Single(transcript.Segments);
        Assert.Equal("[vi]Mình ko rảnh", segment.TaggedText);
        Assert.Equal("vi", segment.Language);
        Assert.Equal(LabelingPipeline.RulesComplete, segment.LabelSuggestionSource);
        Assert.False(segment.LabelNeedsReview);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);
        await _corpus.SetSegmentProgressAsync(video.SourceVideoId, segment.SourceSegmentId, ReviewerUserId,
            new SetSourceSegmentProgressRequest { Stage = SourceVideoReviewStage.Labels, Completed = true }, ct);
        var reopened = await _corpus.SetSegmentProgressAsync(video.SourceVideoId, segment.SourceSegmentId, ReviewerUserId,
            new SetSourceSegmentProgressRequest { Stage = SourceVideoReviewStage.Labels, Completed = false }, ct);
        Assert.False(Assert.Single(reopened.Segments).LabelNeedsReview);
        var retried = await _corpus.SuggestLabelsAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal(LabelingPipeline.RulesComplete, Assert.Single(retried.Segments).LabelSuggestionSource);
        Assert.Empty(_labeling.InitialSegments);
        Assert.Equal(["Mình ko rảnh"], _labeling.CrossCheckSegments);

        await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal(2, await Db.LearnedWords.Where(word => word.Word == "ko").Select(word => word.ViVotes).SingleAsync(ct));
    }

    [Fact]
    public async Task SuggestLabels_CrossChecksPendingSegments()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("suggestonly1", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments =
                [
                    new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Mình dùng Jira" },
                    new SourceSegmentInput { StartSec = 2, EndSec = 4, Text = "Mình ko rảnh." }
                ]
            }, ct);
        var transcript = await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal("proper_noun", Assert.Single(transcript.Segments[0].Alignment!).Relation);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);

        var segments = await Db.SourceSegments
            .Where(segment => segment.SourceVideoId == video.SourceVideoId)
            .OrderBy(segment => segment.Position)
            .ToListAsync(ct);
        foreach (var segment in segments)
        {
            segment.Language = null;
            segment.TaggedText = null;
            segment.Alignment = null;
        }
        await Db.SaveChangesAsync(ct);

        var labeled = await _corpus.SuggestLabelsAsync(video.SourceVideoId, ReviewerUserId, ct);

        Assert.Equal(["Mình dùng Jira", "Mình ko rảnh"], _labeling.InitialSegments);
        Assert.Equal(["llm_cross_checked", "llm_cross_checked"],
            labeled.Segments.Select(segment => segment.LabelSuggestionSource));
        Assert.Equal(["vi", "vi"], labeled.Segments.Select(segment => segment.Language));
        Assert.Equal(["[vi]Mình dùng Jira", "[vi]Mình ko rảnh"],
            labeled.Segments.Select(segment => segment.TaggedText));
        var pair = Assert.Single(labeled.Segments[0].Alignment!);
        Assert.Equal(("Jira", "Jira", "proper_noun"), (pair.Source, pair.Target, pair.Relation));

        segments[0].LabelSuggestionSource = LabelingPipeline.InitialOnly;
        segments[0].LabelNeedsReview = true;
        await Db.SaveChangesAsync(ct);
        _labeling.OnInitialRequest = _ => throw new InvalidDataException("The saved draft should bypass the first model.");

        var retried = await _corpus.SuggestLabelsAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal(["Mình dùng Jira"], _labeling.CrossCheckSegments);
        Assert.Equal(LabelingPipeline.Verified, retried.Segments[0].LabelSuggestionSource);
        Assert.False(retried.Segments[0].LabelNeedsReview);
        Assert.Equal(pair, Assert.Single(retried.Segments[0].Alignment!));

        await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);
        var reopened = await _corpus.GetAsync(video.SourceVideoId, SpeakerUserId, isAdmin: false, ct);
        Assert.Equal(pair, Assert.Single(reopened.Segments[0].Alignment!));
    }

    [Fact]
    public async Task EditingTranscriptDuringLabelReviewReturnsVideoToTranscriptReview()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("editlabel01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Transcript);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Hello" }]
            }, ct);
        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);

        var updated = await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentLabelsRequest
            {
                Segments =
                [
                    new SourceSegmentLabelInput
                    {
                        Position = 1, Language = "en", Text = "Hello there", StartSec = 0, EndSec = 2
                    },
                    new SourceSegmentLabelInput
                    {
                        Position = 2, Language = "vi", Text = "Xin chào", StartSec = 2, EndSec = 4
                    }
                ]
            }, ct);

        Assert.Equal(SourceVideoStatus.ReadyForTranscriptReview, updated.Status);
        Assert.Null(updated.TranscriptReviewedBy);
        Assert.Null(updated.TranscriptReviewedAt);
        Assert.Null(updated.Segments[0].TranscriptReviewedBy);
        Assert.Equal(TaskVideoStatus.Queued,
            await Db.TaskVideos.Where(item => item.SourceVideoId == video.SourceVideoId)
                .Select(item => item.Status).SingleAsync(ct));

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Transcript);
        var reapproved = await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        Assert.Equal(ReviewerUserId, reapproved.TranscriptReviewedBy);
    }

    [Fact]
    public async Task SaveLabels_UpdatesInlineTagsAndOnlyResetsProgressWhenTheyChange()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("taggedlabel01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Transcript);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Hello" }]
            }, ct);
        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);

        var labels = new SaveSourceSegmentLabelsRequest
        {
            Segments = [new SourceSegmentLabelInput { Position = 1, Language = "en", TaggedText = "[en] Hello" }]
        };
        var tagged = await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId, labels, ct);
        Assert.Equal("[en]Hello", tagged.Segments[0].TaggedText);

        var completed = await _corpus.SetSegmentProgressAsync(
            video.SourceVideoId, tagged.Segments[0].SourceSegmentId, ReviewerUserId,
            new SetSourceSegmentProgressRequest { Stage = SourceVideoReviewStage.Labels, Completed = true }, ct);
        Assert.True(completed.Segments[0].LabelsCompleted);

        var unchanged = await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId, labels, ct);
        Assert.True(unchanged.Segments[0].LabelsCompleted);

        var punctuationOnly = await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentLabelsRequest
            {
                Segments = [new SourceSegmentLabelInput { Position = 1, Language = "en", TaggedText = "[en] Hello!" }]
            }, ct);
        Assert.Equal("[en]Hello", punctuationOnly.Segments[0].TaggedText);
        Assert.True(punctuationOnly.Segments[0].LabelsCompleted);

        var changed = await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentLabelsRequest
            {
                Segments = [new SourceSegmentLabelInput { Position = 1, Language = "vi", TaggedText = "[vi] Hello!" }]
            }, ct);
        Assert.Equal("[vi]Hello", changed.Segments[0].TaggedText);
        Assert.False(changed.Segments[0].LabelsCompleted);

        var suggestedAgain = await _corpus.SuggestLabelsAsync(video.SourceVideoId, ReviewerUserId, ct);
        var kept = Assert.Single(suggestedAgain.Segments);
        Assert.Equal("reviewer", kept.LabelSuggestionSource);
        Assert.Equal("[vi]Hello", kept.TaggedText);
    }

    [Fact]
    public async Task CombinedReviewSkipsMalformedStoredLabelsAndRejectsNewOnes()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("badlabels01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Combined);
        var input = new CombinedSourceSegmentInput { Position = 1, StartSec = 0, EndSec = 2,
            Text = "Hello", TaggedText = "[en]Hello" };
        await _corpus.SaveCombinedReviewAsync(video.SourceVideoId, ReviewerUserId,
            new SaveCombinedSourceVideoReviewRequest { Segments = [input] }, ct);
        var segment = await Db.SourceSegments.FirstAsync(s => s.SourceVideoId == video.SourceVideoId, ct);
        segment.Alignment = """[null,{},{"source":null},{"source":"coffee","target":"cà phê"}]""";
        await Db.SaveChangesAsync(ct);
        var detail = await _corpus.GetAsync(video.SourceVideoId, SpeakerUserId, isAdmin: true, ct);
        var row = Assert.Single(detail.Segments, s => s.SourceSegmentId == segment.SourceSegmentId);
        Assert.Equal("coffee", Assert.Single(row.Alignment!).Source);
        input = input with { Alignment = [null!] };
        var error = await Assert.ThrowsAsync<UnprocessableException>(() => _corpus.SaveCombinedReviewAsync(
            video.SourceVideoId, ReviewerUserId, new SaveCombinedSourceVideoReviewRequest { Segments = [input] }, ct));
        Assert.Equal("source_alignment_invalid", error.Code);
    }

    [Fact]
    public async Task SaveCombinedReview_PreservesApprovalWhenOnlyAnotherSegmentChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("keepapproval", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Combined);

        var first = new CombinedSourceSegmentInput
        {
            Position = 1, StartSec = 0, EndSec = 2, Text = "Hello", TaggedText = "[en]Hello",
            Alignment = [new AlignmentItem { Source = "Hello", Target = "Xin chào", Relation = "semantic_equivalent" }]
        };
        var second = new CombinedSourceSegmentInput { Position = 2, StartSec = 2, EndSec = 4, Text = "Chào bạn" };
        var saved = await _corpus.SaveCombinedReviewAsync(video.SourceVideoId, ReviewerUserId,
            new SaveCombinedSourceVideoReviewRequest { Segments = [first, second] }, ct);

        await _corpus.SetSegmentProgressAsync(video.SourceVideoId, saved.Segments[0].SourceSegmentId, ReviewerUserId,
            new SetSourceSegmentProgressRequest { Stage = SourceVideoReviewStage.Combined, Completed = true }, ct);

        Db.ChangeTracker.Clear();
        var edited = await _corpus.SaveCombinedReviewAsync(video.SourceVideoId, ReviewerUserId,
            new SaveCombinedSourceVideoReviewRequest { Segments = [first, second with { Text = "Chào các bạn" }] }, ct);

        Assert.True(edited.Segments[0].LabelsCompleted);
        Assert.Equal("Chào các bạn", edited.Segments[1].Text);
    }

    [Fact]
    public async Task ApproveCombined_RejectsTimingEditMadeWhileCuttingClips()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("timing-edit", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Combined);
        await _corpus.SaveCombinedReviewAsync(video.SourceVideoId, ReviewerUserId,
            new SaveCombinedSourceVideoReviewRequest
            {
                Segments = [new CombinedSourceSegmentInput
                    { Position = 1, StartSec = 0, EndSec = 2, Text = "Xin chào", TaggedText = "[vi]Xin chào" }]
            }, ct);

        var audio = new Mock<IAudioProcessor>();
        audio.Setup(x => x.CutAsync(It.IsAny<string>(), It.IsAny<string>(), 0, 2, ct))
            .Returns(async (string _, string path, decimal _, decimal _, CancellationToken token) =>
            {
                // Give the edit its own row version inside the test's rollback transaction.
                var transaction = Db.Database.CurrentTransaction!;
                await transaction.CreateSavepointAsync("concurrent_edit", token);
                await Db.SourceSegments.Where(s => s.SourceVideoId == video.SourceVideoId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.EndSec, 3), token);
                await Db.SourceVideos.Where(v => v.SourceVideoId == video.SourceVideoId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(v => v.UpdatedAt, DateTimeOffset.UtcNow), token);
                await transaction.ReleaseSavepointAsync("concurrent_edit", token);
                await File.WriteAllBytesAsync(path, [1], token);
            });
        var storage = new Mock<IObjectStorage>();
        storage.Setup(x => x.OpenReadAsync(video.AudioKey!, ct)).ReturnsAsync(new MemoryStream([1]));
        storage.Setup(x => x.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), "audio/wav", ct))
            .Returns(Task.CompletedTask);
        storage.Setup(x => x.DeleteAsync(It.IsAny<string>(), CancellationToken.None)).Returns(Task.CompletedTask);
        var corpus = CreateCorpus(audio.Object, storage.Object);

        var error = await Assert.ThrowsAsync<ConflictException>(() => corpus.ApproveCombinedAsync(
            video.SourceVideoId, ReviewerUserId, new ApproveCombinedSourceVideoReviewRequest
            {
                ChecklistVersion = SourceVideoQualityChecklist.CurrentVersion,
                ChecklistResults = SourceVideoQualityChecklist.Items.ToDictionary(item => item.Id, _ => (bool?)true)
            }, ct));

        Assert.Equal("source_video_review_changed", error.Code);
        var current = await Db.SourceVideos.AsNoTracking().SingleAsync(v => v.SourceVideoId == video.SourceVideoId, ct);
        var segment = await Db.SourceSegments.AsNoTracking().SingleAsync(s => s.SourceVideoId == video.SourceVideoId, ct);
        Assert.Equal(SourceVideoStatus.CombinedInReview, current.Status);
        Assert.Equal(3, segment.EndSec);
        Assert.Null(segment.ClipKey);
        storage.Verify(x => x.DeleteAsync(It.IsAny<string>(), CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task VideoTask_CompletesOnlyAfterBothReviewStages()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("videotask01", ct);
        var now = DateTimeOffset.UtcNow;
        var task = new WorkTask
        {
            TaskType = TaskType.Video,
            Domain = "ItTechnology",
            TargetQty = 1,
            Deadline = now.AddDays(1),
            Status = WorkTaskStatus.InProgress,
            CreatedBy = ManagerUserId,
            CreatedAt = now
        };
        Db.WorkTasks.Add(task);
        video.TranscriptAssignedTo = ReviewerUserId;
        video.LabelsAssignedTo = ReviewerUserId;
        Db.TaskVideos.Add(new TaskVideo
        {
            Task = task,
            Video = video,
            TranscriptReviewerUserId = ReviewerUserId,
            LabelsReviewerUserId = ReviewerUserId,
            Status = TaskVideoStatus.Queued,
            IncludedAt = now
        });
        await Db.SaveChangesAsync(ct);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Transcript);
        await _corpus.SaveSegmentsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentsRequest
            {
                Segments = [new SourceSegmentInput { StartSec = 0, EndSec = 2, Text = "Xin chào" }]
            }, ct);
        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);

        Assert.Equal(WorkTaskStatus.InProgress,
            await Db.WorkTasks.Where(t => t.TaskId == task.TaskId).Select(t => t.Status).SingleAsync(ct));

        var progress = await ReviewService.GetProgressAsync(ReviewerUserId, ct);
        var taskProgress = Assert.Single(progress.ActiveTasks, item => item.TaskId == task.TaskId);
        Assert.Equal(task.TaskId, taskProgress.TaskId);
        Assert.Equal(1, taskProgress.TargetQty);
        Assert.Equal(0, taskProgress.Done);
        Assert.Equal(TaskType.Video, taskProgress.TaskType);
        Assert.Null(taskProgress.Stage);

        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);
        await _corpus.SaveLabelsAsync(video.SourceVideoId, ReviewerUserId,
            new SaveSourceSegmentLabelsRequest
            {
                Segments = [new SourceSegmentLabelInput { Position = 1, Language = "vi" }]
            }, ct);
        await _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct);

        Assert.Equal(WorkTaskStatus.Completed,
            await Db.WorkTasks.Where(t => t.TaskId == task.TaskId).Select(t => t.Status).SingleAsync(ct));
        var completedProgress = await ReviewService.GetProgressAsync(ReviewerUserId, ct);
        Assert.Equal(1, Assert.Single(completedProgress.ActiveTasks, item => item.TaskId == task.TaskId).Done);
    }

    [Fact]
    public async Task ReviewerCanReadOnlyTheirAssignedTaskVideos()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("reviewer-task01", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        var otherVideo = await SeedReadyVideoAsync("reviewer-task02", ct);
        var otherReviewerId = await AddSecondReviewerAsync(ct);
        var now = DateTimeOffset.UtcNow;
        otherVideo.TranscriptAssignedTo = otherReviewerId;
        otherVideo.LabelsAssignedTo = otherReviewerId;
        Db.TaskVideos.Add(new TaskVideo
        {
            TaskId = task.TaskId,
            SourceVideoId = otherVideo.SourceVideoId,
            TranscriptReviewerUserId = otherReviewerId,
            LabelsReviewerUserId = otherReviewerId,
            Status = TaskVideoStatus.Queued,
            IncludedAt = now
        });
        await Db.SaveChangesAsync(ct);

        var assignedController = TaskVideosControllerFor(ReviewerUserId);
        var result = await assignedController.Get(task.TaskId, ct);
        var response = Assert.IsType<OkObjectResult>(result.Result);
        var assignedVideos = Assert.IsAssignableFrom<IReadOnlyList<TaskVideoDto>>(response.Value);
        Assert.Equal(video.SourceVideoId, Assert.Single(assignedVideos).SourceVideoId);

        var deniedController = TaskVideosControllerFor(otherReviewerId);
        var otherResult = await deniedController.Get(task.TaskId, ct);
        var otherResponse = Assert.IsType<OkObjectResult>(otherResult.Result);
        var otherVideos = Assert.IsAssignableFrom<IReadOnlyList<TaskVideoDto>>(otherResponse.Value);
        Assert.Equal(otherVideo.SourceVideoId, Assert.Single(otherVideos).SourceVideoId);

        var unassignedReviewerId = await AddSecondReviewerAsync(ct);
        var unassignedController = TaskVideosControllerFor(unassignedReviewerId);
        var denied = await Assert.ThrowsAsync<ForbiddenException>(() => unassignedController.Get(task.TaskId, ct));
        Assert.Equal("task_not_assigned", denied.Code);

        var progress = await ReviewService.GetProgressAsync(ReviewerUserId, ct);
        var taskProgress = Assert.Single(progress.ActiveTasks, item => item.TaskId == task.TaskId);
        Assert.Equal(1, taskProgress.TargetQty);
    }

    [Fact]
    public async Task SetTaskVideos_RejectsDifferentReviewersForTranscriptAndLabels()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("split-reviewer", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ct);
        var otherReviewerId = await AddSecondReviewerAsync(ct);
        var controller = TaskVideosControllerFor(ReviewerUserId);

        var error = await Assert.ThrowsAsync<UnprocessableException>(() => controller.Set(
            task.TaskId,
            new SetTaskVideosRequest
            {
                Videos =
                [
                    new AssignTaskVideoRequest
                    {
                        SourceVideoId = video.SourceVideoId,
                        TranscriptReviewerUserId = ReviewerUserId,
                        LabelsReviewerUserId = otherReviewerId
                    },
                    new AssignTaskVideoRequest { SourceVideoId = video.SourceVideoId + 1 }
                ]
            },
            ct));

        Assert.Equal("video_single_reviewer_required", error.Code);
    }

    private async Task<SourceVideo> SeedReadyVideoAsync(string videoId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var video = new SourceVideo
        {
            YoutubeUrl = $"https://www.youtube.com/watch?v={videoId}",
            YoutubeVideoId = videoId,
            Title = "Hội thoại thử",
            DurationSec = 6,
            AudioKey = "source-audio/test.wav",
            Transcript = "Xin chào hello",
            Status = SourceVideoStatus.ReadyForTranscriptReview,
            SubmittedBy = SpeakerUserId,
            CreatedAt = now,
            UpdatedAt = now
        };

        Db.SourceVideos.Add(video);
        await Db.SaveChangesAsync(ct);
        return video;
    }

    private async Task<WorkTask> CreateVideoTaskAsync(
        SourceVideo video, long reviewerId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var task = new WorkTask
        {
            TaskType = TaskType.Video,
            Domain = "ItTechnology",
            TargetQty = 1,
            Deadline = now.AddDays(1),
            Status = WorkTaskStatus.InProgress,
            CreatedBy = ManagerUserId,
            CreatedAt = now
        };
        video.TranscriptAssignedTo = reviewerId;
        video.LabelsAssignedTo = reviewerId;
        Db.WorkTasks.Add(task);
        Db.TaskVideos.Add(new TaskVideo
        {
            Task = task,
            Video = video,
            TranscriptReviewerUserId = reviewerId,
            LabelsReviewerUserId = reviewerId,
            Status = TaskVideoStatus.Queued,
            IncludedAt = now
        });
        await Db.SaveChangesAsync(ct);
        return task;
    }

    private async Task<long> AddSecondReviewerAsync(CancellationToken ct)
    {
        var role = await Db.Roles.SingleAsync(r => r.RoleName == RoleName.Reviewer, ct);
        var user = new AppUser
        {
            RoleId = role.RoleId,
            FullName = "Second reviewer",
            Email = $"second-reviewer-{Guid.NewGuid():N}@test.local",
            PasswordHash = "not-used",
            Status = UserStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Db.AppUsers.Add(user);
        await Db.SaveChangesAsync(ct);
        return user.UserId;
    }

    private TaskVideosController TaskVideosControllerFor(long reviewerId, string role = "Reviewer")
    {
        var controller = new TaskVideosController(Db, TimeProvider.System);
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, reviewerId.ToString()),
            new Claim(ClaimTypes.Role, role)
        ], "test");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
        return controller;
    }

    private LabelingPipeline CreateLabelPipeline()
    {
        var monitor = new Mock<IOptionsMonitor<LlmOptions>>();
        monitor.Setup(item => item.Get(LlmOptions.CrossCheckSectionName))
            .Returns(new LlmOptions { Endpoint = "https://test.example/v1", Model = "cross-check" });
        var transport = new LlmTransport(new HttpClient(_labeling), TimeProvider.System,
            Services.GetRequiredService<ILogger<LlmTransport>>());
        return new LabelingPipeline(transport,
            new LlmConfigStore(Options.Create(new LlmOptions { Endpoint = "https://test.example/v1", Model = "initial" }),
            monitor.Object), Services.GetRequiredService<ILogger<LabelingPipeline>>());
    }

    private sealed class StubLabelingHandler : HttpMessageHandler
    {
        public string[] InitialSegments { get; private set; } = [];
        public string[] CrossCheckSegments { get; private set; } = [];
        public Func<CancellationToken, Task>? OnInitialRequest { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = payload.RootElement;
            using var batch = JsonDocument.Parse(root.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var segments = batch.RootElement.EnumerateArray().Select(item => new
            {
                id = item.GetProperty("id").GetInt32(),
                tokens = item.GetProperty("tokens").EnumerateArray().Select(token => token.GetString()!).ToArray()
            }).ToArray();
            var texts = segments.Select(segment => string.Join(' ', segment.tokens)).ToArray();
            if (root.GetProperty("model").GetString() == "initial")
            {
                InitialSegments = texts;
                if (OnInitialRequest is not null) await OnInitialRequest(ct);
            }
            else CrossCheckSegments = texts;

            var answer = segments.Select((segment, index) => new
            {
                segment.id,
                labels = segment.tokens.Select(_ =>
                    texts[index].Contains("hello", StringComparison.OrdinalIgnoreCase) ? "en" : "vi"),
                alignment = texts[index] == "Mình dùng Jira"
                    ? new[] { new AlignmentItem { Source = "Jira", Target = "Jira", Relation = "proper_noun" } }
                    : []
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = JsonSerializer.Serialize(answer) } } } })
            };
        }
    }
}
