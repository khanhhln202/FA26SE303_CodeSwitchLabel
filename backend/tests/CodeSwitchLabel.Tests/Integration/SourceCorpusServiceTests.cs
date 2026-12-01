using System.IO.Compression;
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

    public SourceCorpusServiceTests(DatabaseFixture fixture) : base(fixture)
    {
        _corpus = Services.GetRequiredService<ISourceVideoService>();
    }

    [Fact]
    public async Task VideoTask_AllowsMoreThanThreeVideos()
    {
        var ct = TestContext.Current.CancellationToken;
        var videos = new List<SourceVideo>();
        for (var i = 0; i < 4; i++)
            videos.Add(await SeedReadyVideoAsync($"vdo{i:D8}", ct));

        var task = await TaskService.CreateAsync(new CreateTaskRequest
        {
            TaskType = TaskType.Video,
            Deadline = DateTimeOffset.UtcNow.AddDays(1),
            VideoIds = [.. videos.Select(video => video.SourceVideoId)],
            AssigneeUserIds = [ReviewerUserId]
        }, ManagerUserId, false, ct);

        var assignedCount = await Db.TaskVideos.CountAsync(
            item => item.TaskId == task.Summary.TaskId, ct);
        Assert.Equal(videos.Count, assignedCount);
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
    public async Task Duyet_CatClipRoiMoiXuatHienTrongExportTheoVideo()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("abcdefghijk", ct);
        var secondReviewerId = await AddSecondReviewerAsync(ct);

        var task = await CreateVideoTaskAsync(video, ReviewerUserId, secondReviewerId, ct);
        await _corpus.AssignReviewerAsync(video.SourceVideoId,
            new AssignSourceVideoReviewerRequest
            {
                ReviewerId = ReviewerUserId,
                Stage = SourceVideoReviewStage.Transcript
            }, ct);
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

        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        var labelsClaim = await _corpus.ClaimNextAsync(
            secondReviewerId, task.TaskId, ct, SourceVideoReviewStage.Labels);
        Assert.NotNull(labelsClaim);
        Assert.Equal(video.SourceVideoId, labelsClaim.SourceVideoId);
        await _corpus.SaveLabelsAsync(
            video.SourceVideoId, secondReviewerId,
            new SaveSourceSegmentLabelsRequest
            {
                Segments =
                [
                    new SourceSegmentLabelInput { Position = 1, Language = "vi" },
                    new SourceSegmentLabelInput { Position = 2, Language = "en" }
                ]
            }, ct);

        var approved = await _corpus.ApproveAsync(video.SourceVideoId, secondReviewerId, ct);
        Assert.Equal(SourceVideoStatus.Approved, approved.Status);
        Assert.Equal(ReviewerUserId, approved.TranscriptReviewedBy);
        Assert.Equal(secondReviewerId, approved.LabelsReviewedBy);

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
        Assert.NotNull(zip.GetEntry($"{prefix}.srt"));
        Assert.NotNull(zip.GetEntry($"{prefix}.tsv"));
        Assert.NotNull(zip.GetEntry($"{prefix}.txt"));
        Assert.NotNull(zip.GetEntry($"{prefix}.vtt"));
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

        var pendingVideo = await SeedReadyVideoAsync("pendingvid1", ct);
        file = await _corpus.ExportAsync(ct);
        file.Content.Position = 0;
        using var filteredZip = new ZipArchive(file.Content, ZipArchiveMode.Read);
        Assert.DoesNotContain(filteredZip.Entries, entry =>
            entry.FullName.Contains($"/{pendingVideo.SourceVideoId:D3}/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Approve_ConCauChuaGanNhan_ThiChanVaGiuNguyenTrangThai()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("zyxwvutsrqp", ct);
        var task = await CreateVideoTaskAsync(video, ReviewerUserId, ReviewerUserId, ct);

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
        await _corpus.ApproveTranscriptAsync(video.SourceVideoId, ReviewerUserId, ct);
        await _corpus.ClaimNextAsync(ReviewerUserId, task.TaskId, ct, SourceVideoReviewStage.Labels);

        var loi = await Assert.ThrowsAsync<UnprocessableException>(
            () => _corpus.ApproveAsync(video.SourceVideoId, ReviewerUserId, ct));

        Assert.Equal("source_segment_language_required", loi.Code);

        var status = await Db.SourceVideos.AsNoTracking()
            .Where(v => v.SourceVideoId == video.SourceVideoId)
            .Select(v => v.Status)
            .SingleAsync(ct);

        Assert.Equal(SourceVideoStatus.LabelInReview, status);
    }

    [Fact]
    public async Task VideoTask_CompletesOnlyAfterBothReviewStages()
    {
        var ct = TestContext.Current.CancellationToken;
        var video = await SeedReadyVideoAsync("videotask01", ct);
        var labelsReviewerId = await AddSecondReviewerAsync(ct);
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
        video.LabelsAssignedTo = labelsReviewerId;
        Db.TaskVideos.Add(new TaskVideo
        {
            Task = task,
            Video = video,
            TranscriptReviewerUserId = ReviewerUserId,
            LabelsReviewerUserId = labelsReviewerId,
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

        await _corpus.ClaimNextAsync(labelsReviewerId, task.TaskId, ct, SourceVideoReviewStage.Labels);
        await _corpus.SaveLabelsAsync(video.SourceVideoId, labelsReviewerId,
            new SaveSourceSegmentLabelsRequest
            {
                Segments = [new SourceSegmentLabelInput { Position = 1, Language = "vi" }]
            }, ct);
        await _corpus.ApproveAsync(video.SourceVideoId, labelsReviewerId, ct);

        Assert.Equal(WorkTaskStatus.Completed,
            await Db.WorkTasks.Where(t => t.TaskId == task.TaskId).Select(t => t.Status).SingleAsync(ct));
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
        SourceVideo video, long transcriptReviewerId, long labelsReviewerId, CancellationToken ct)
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
        video.TranscriptAssignedTo = transcriptReviewerId;
        video.LabelsAssignedTo = labelsReviewerId;
        Db.WorkTasks.Add(task);
        Db.TaskVideos.Add(new TaskVideo
        {
            Task = task,
            Video = video,
            TranscriptReviewerUserId = transcriptReviewerId,
            LabelsReviewerUserId = labelsReviewerId,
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
}
