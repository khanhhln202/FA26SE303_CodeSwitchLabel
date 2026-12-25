using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Options;
using CodeSwitchLabel.Services.Reviews;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Services.Implementations;

public partial class SourceVideoService(
    CodeSwitchLabelDbContext db,
    IObjectStorage storage,
    IAudioProcessor audio,
    ITimedAsrClient asr,
    LabelingPipeline labeling,
    ITaskProgressTracker taskProgress,
    IOptions<SourceCorpusOptions> options,
    TimeProvider clock,
    ILogger<SourceVideoService> logger) : ISourceVideoService
{
    private const int MaxQueuedVideosPerSpeaker = 3;

    private SourceCorpusOptions Options => options.Value;

    public async Task<SourceVideoDto> SubmitAsync(
        SubmitSourceVideoRequest request, long userId, CancellationToken ct = default)
    {
        if (!SourceCorpusRules.TryParseYouTubeUrl(
                request.YoutubeUrl, out var videoId, out var canonicalUrl))
        {
            canonicalUrl = SourceCorpusRules.AlternativeUrl(request.YoutubeUrl)
                ?? throw new UnprocessableException("invalid_youtube_url",
                    "Cần link một video YouTube, TikTok hoặc Facebook.");
            return await EnqueueAsync(canonicalUrl, null, null, userId, ct);
        }
        return await EnqueueAsync(canonicalUrl, videoId, null, userId, ct);
    }

    public async Task<SourceVideoDto> UploadAsync(Stream input, string extension, long userId, CancellationToken ct = default)
    {
        extension = extension.ToLowerInvariant();
        if (extension is not (".mp3" or ".mp4"))
            throw new UnprocessableException("invalid_media", "Chỉ nhận MP3 hoặc MP4.");
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        try
        {
            string hash;
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                var block = new byte[81920];
                int read;
                while ((read = await input.ReadAsync(block, ct)) > 0)
                {
                    if (file.Length + read > 24_000_000)
                        throw new UnprocessableException("media_too_large", "File vượt quá 24 MB.");
                    await file.WriteAsync(block.AsMemory(0, read), ct);
                }
                file.Position = 0;
                var header = new byte[12];
                if (file.Length < header.Length)
                    throw new UnprocessableException("invalid_media", "File quá ngắn.");
                await file.ReadExactlyAsync(header, ct);
                var valid = extension == ".mp4" ? header.AsSpan(4, 4).SequenceEqual("ftyp"u8)
                    : header.AsSpan(0, 3).SequenceEqual("ID3"u8) || (header[0] == 255 && (header[1] & 0xe0) == 0xe0);
                if (!valid) throw new UnprocessableException("invalid_media", "Nội dung không khớp định dạng.");
                file.Position = 0;
                hash = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(file, ct));
            }
            return await EnqueueAsync($"upload://{hash}{extension}", null, path, userId, ct);
        }
        finally { File.Delete(path); }
    }

    private async Task<SourceVideoDto> EnqueueAsync(string canonicalUrl, string? videoId,
        string? uploadPath, long userId, CancellationToken ct)
    {
        var existing = await db.SourceVideos.AsNoTracking()
            .FirstOrDefaultAsync(
                v => v.YoutubeUrl == canonicalUrl || (videoId != null && v.YoutubeVideoId == videoId), ct);

        if (existing is not null)
        {
            throw new ConflictException(
                "source_video_exists",
                $"Video này đã có trong hàng đợi (#{existing.SourceVideoId}).");
        }

        var now = clock.GetUtcNow();
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

        // Serialize this user's submissions so parallel requests cannot pass the queue cap together.
        var submitter = await db.AppUsers
            .FromSqlInterpolated($"SELECT * FROM app_user WHERE user_id = {userId} FOR UPDATE")
            .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("user_not_found", "Không tìm thấy tài khoản gửi video.");
        var role = await db.Roles.AsNoTracking()
            .Where(x => x.RoleId == submitter.RoleId)
            .Select(x => x.RoleName)
            .SingleAsync(ct);

        if (role == RoleName.Speaker)
        {
            var queued = await db.SourceVideos.CountAsync(v =>
                v.SubmittedBy == userId &&
                (v.Status == SourceVideoStatus.Queued || v.Status == SourceVideoStatus.Processing), ct);
            if (queued >= MaxQueuedVideosPerSpeaker)
            {
                throw new ConflictException(
                    "source_video_queue_limit",
                    $"Bạn đã có {MaxQueuedVideosPerSpeaker} video đang chờ xử lý. Hãy đợi video được xử lý rồi gửi tiếp.");
            }
        }

        var video = new SourceVideo
        {
            YoutubeUrl = canonicalUrl,
            YoutubeVideoId = videoId,
            Status = SourceVideoStatus.Queued,
            SubmittedBy = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.SourceVideos.Add(video);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (
            ex.InnerException?.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase) == true)
        {
            // Hai người gửi cùng video đúng lúc: kiểm tra phía trên đã lọt, unique index chặn.
            throw new ConflictException(
                "source_video_exists", "Video này đã có trong hàng đợi.");
        }

        var key = $"source-input/{video.SourceVideoId}";
        var committing = false;
        try
        {
            if (uploadPath is not null)
                await storage.UploadAsync(key, uploadPath,
                    uploadPath.EndsWith(".mp3", StringComparison.Ordinal) ? "audio/mpeg" : "video/mp4", ct);
            if (transaction is not null)
            {
                ct.ThrowIfCancellationRequested();
                committing = true;
                await transaction.CommitAsync(CancellationToken.None);
            }
        }
        catch when (uploadPath is not null)
        {
            try
            {
                // A lost commit response does not prove rollback. Check outside the transaction.
                if (committing) await transaction!.DisposeAsync();
                if (!committing || !await db.SourceVideos.AnyAsync(v => v.SourceVideoId == video.SourceVideoId, CancellationToken.None))
                    await storage.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not verify or clean up source upload {Key}.", key);
            }
            throw;
        }

        return await ToDtoAsync(video, ct);
    }

    public async Task<SourceVideoDto> GetAsync(
        long sourceVideoId, long userId, bool isAdmin, CancellationToken ct = default)
    {
        var video = await db.SourceVideos.AsNoTracking()
            .FirstOrDefaultAsync(v => v.SourceVideoId == sourceVideoId, ct)
            ?? throw new NotFoundException(
                "source_video_not_found", $"Không tìm thấy video nguồn #{sourceVideoId}.");

        if (!isAdmin && video.SubmittedBy != userId)
        {
            throw new ForbiddenException(
                "source_video_forbidden", "Bạn chỉ xem được video do mình gửi.");
        }

        return await ToDtoAsync(video, ct);
    }

    public async Task<SourceVideoDto> AssignReviewerAsync(
        long sourceVideoId, AssignSourceVideoReviewerRequest request, CancellationToken ct = default)
    {
        var reviewerExists = await db.AppUsers.AnyAsync(
            u => u.UserId == request.ReviewerId
                 && u.Status == UserStatus.Active
                 && u.Role.RoleName == RoleName.Reviewer, ct);
        if (!reviewerExists)
        {
            throw new UnprocessableException(
                "source_video_reviewer_invalid", "Reviewer không tồn tại, không hoạt động hoặc sai vai.");
        }

        var rows = await db.SourceVideos
            .FromSqlInterpolated($"SELECT * FROM source_video WHERE source_video_id = {sourceVideoId} FOR UPDATE")
            .ToListAsync(ct);
        var video = rows.FirstOrDefault()
            ?? throw new NotFoundException(
                "source_video_not_found", $"Không tìm thấy video nguồn #{sourceVideoId}.");
        var assignment = await db.TaskVideos.SingleOrDefaultAsync(tv =>
            tv.SourceVideoId == sourceVideoId &&
            tv.Task.TaskType == TaskType.Video &&
            tv.Task.Status != WorkTaskStatus.Cancelled &&
            tv.Status != TaskVideoStatus.Reassigned &&
            tv.Status != TaskVideoStatus.Cancelled, ct);
        if (assignment is null)
            throw new ConflictException(
                "source_video_task_required", "Video phải thuộc một task Video trước khi giao Reviewer.");

        var now = clock.GetUtcNow();
        switch (request.Stage)
        {
            case SourceVideoReviewStage.Transcript:
                if (video.Status is not (SourceVideoStatus.ReadyForTranscriptReview
                    or SourceVideoStatus.TranscriptInReview))
                {
                    throw new ConflictException(
                        "source_video_stage_unavailable", "Video chưa sẵn sàng cho bước transcript.");
                }

                if (video.ClaimedBy is not null)
                {
                    throw new ConflictException(
                        "source_video_claim_active", "Không thể đổi Reviewer khi video còn đang được giữ.");
                }

                video.TranscriptAssignedTo = request.ReviewerId;
                video.LabelsAssignedTo = request.ReviewerId;
                assignment.TranscriptReviewerUserId = request.ReviewerId;
                assignment.LabelsReviewerUserId = request.ReviewerId;
                video.Status = SourceVideoStatus.ReadyForTranscriptReview;
                break;
            case SourceVideoReviewStage.Labels:
                if (video.Status is not (SourceVideoStatus.ReadyForLabelReview
                    or SourceVideoStatus.LabelInReview))
                {
                    throw new ConflictException(
                        "source_video_stage_unavailable", "Video chưa sẵn sàng cho bước duyệt nhãn.");
                }

                if (video.ClaimedBy is not null)
                {
                    throw new ConflictException(
                        "source_video_claim_active", "Không thể đổi Reviewer khi video còn đang được giữ.");
                }

                video.TranscriptAssignedTo = request.ReviewerId;
                video.LabelsAssignedTo = request.ReviewerId;
                assignment.TranscriptReviewerUserId = request.ReviewerId;
                assignment.LabelsReviewerUserId = request.ReviewerId;
                video.Status = SourceVideoStatus.ReadyForLabelReview;
                break;
            case SourceVideoReviewStage.Combined:
                if (video.Status is not (SourceVideoStatus.ReadyForTranscriptReview
                    or SourceVideoStatus.ReadyForLabelReview
                    or SourceVideoStatus.CombinedInReview))
                    throw new ConflictException(
                        "source_video_stage_unavailable", "Video chưa sẵn sàng cho lượt duyệt kết hợp.");
                if (video.ClaimedBy is not null)
                    throw new ConflictException(
                        "source_video_claim_active", "Không thể đổi Reviewer khi video còn đang được giữ.");
                video.TranscriptAssignedTo = request.ReviewerId;
                video.LabelsAssignedTo = request.ReviewerId;
                assignment.TranscriptReviewerUserId = request.ReviewerId;
                assignment.LabelsReviewerUserId = request.ReviewerId;
                video.Status = video.Status == SourceVideoStatus.ReadyForLabelReview
                    ? SourceVideoStatus.ReadyForLabelReview
                    : SourceVideoStatus.ReadyForTranscriptReview;
                break;
            default:
                throw new UnprocessableException(
                    "source_review_stage_invalid", "Bước duyệt không hợp lệ.");
        }

        video.ClaimedBy = null;
        video.ClaimExpiresAt = null;
        video.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(video, ct);
    }

    public async Task<PagedResult<SourceVideoListItem>> ListAsync(
        PageRequest page, SourceVideoStatus? status, CancellationToken ct = default)
    {
        var query = db.SourceVideos.AsNoTracking();

        if (status is { } wanted) query = query.Where(v => v.Status == wanted);

        var total = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(v => v.CreatedAt)
            .ThenByDescending(v => v.SourceVideoId)
            .Skip((page.Page - 1) * page.PageSize)
            .Take(page.PageSize)
            .Select(v => new SourceVideoListItem(
                v.SourceVideoId,
                v.YoutubeUrl,
                v.Title,
                v.DurationSec,
                v.Status,
                v.ErrorMessage,
                v.Attempts,
                v.Segments.Count,
                v.Submitter.FullName,
                v.CreatedAt,
                v.ApprovedAt,
                v.TranscriptAssignedTo,
                v.LabelsAssignedTo))
            .ToListAsync(ct);

        return new PagedResult<SourceVideoListItem>(items, page.Page, page.PageSize, total);
    }

    public async Task<SourceVideoDto?> ClaimNextAsync(
        long reviewerId, long? taskId, CancellationToken ct = default,
        SourceVideoReviewStage? stage = null, long? sourceVideoId = null)
    {
        var now = clock.GetUtcNow();
        var assignmentQuery = db.TaskVideos.AsNoTracking()
            .Where(tv => tv.Task.TaskType == TaskType.Video &&
                         tv.Task.Status != WorkTaskStatus.Cancelled &&
                         tv.Status != TaskVideoStatus.Reassigned &&
                         tv.Status != TaskVideoStatus.Cancelled &&
                         tv.TranscriptReviewerUserId == reviewerId &&
                         tv.LabelsReviewerUserId == reviewerId);
        if (taskId.HasValue)
            assignmentQuery = assignmentQuery.Where(tv => tv.TaskId == taskId.Value);

        if (!await assignmentQuery.AnyAsync(ct))
        {
            if (!taskId.HasValue) return null;
            throw new ForbiddenException(
                "video_task_not_assigned", $"Task Video #{taskId} không được giao cho bạn.");
        }

        // Transaction của riêng mình khi chạy thật; trong test tích hợp đã có transaction
        // bao ngoài thì dùng luôn, vì EF không mở transaction lồng nhau.
        var tx = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

        try
        {
            // Khóa hàng rồi mới đổi trạng thái: hai Reviewer bấm cùng lúc thì người sau
            // nhận video kế tiếp, không bao giờ cùng một video.
            // ToListAsync chứ không FirstOrDefaultAsync: câu SQL đã có LIMIT 1, để EF ghép thêm
            // LIMIT lần nữa quanh một câu có FOR UPDATE là chỗ dễ sinh SQL không hợp lệ.
            var stages = stage.HasValue
                ? new[] { stage.Value }
                : new[] { SourceVideoReviewStage.Labels, SourceVideoReviewStage.Transcript };
            var filterByTaskId = taskId.HasValue;
            var requestedTaskId = taskId.GetValueOrDefault();

            foreach (var reviewStage in stages)
            {
                if (reviewStage is not (SourceVideoReviewStage.Transcript or SourceVideoReviewStage.Labels or SourceVideoReviewStage.Combined))
                    throw new UnprocessableException("source_review_stage_invalid", "Bước duyệt không hợp lệ.");

                List<SourceVideo> rows;
                if (reviewStage == SourceVideoReviewStage.Combined)
                {
                    rows = await db.SourceVideos.FromSqlInterpolated($"""
                        SELECT * FROM source_video
                        WHERE (status IN ('ready_for_transcript_review', 'ready_for_label_review')
                               OR (status = 'combined_in_review' AND claimed_by = {reviewerId})
                               OR (status IN ('transcript_in_review', 'label_in_review') AND claimed_by = {reviewerId}))
                          AND (transcript_assigned_to = {reviewerId} OR labels_assigned_to = {reviewerId})
                          AND (CAST({sourceVideoId} AS bigint) IS NULL OR source_video_id = {sourceVideoId})
                          AND EXISTS (
                              SELECT 1
                              FROM task_video tv JOIN task t ON t.task_id = tv.task_id
                              WHERE tv.source_video_id = source_video.source_video_id
                                AND ({filterByTaskId} = false OR tv.task_id = {requestedTaskId})
                                AND tv.reviewer_user_id = {reviewerId}
                                AND tv.labels_reviewer_user_id = {reviewerId}
                                AND tv.status IN ('queued', 'in_review')
                                AND t.task_type = 'video'
                                AND t.status = 'in_progress'
                                AND (t.deadline IS NULL OR t.deadline > {now}
                                     OR source_video.claimed_by = {reviewerId}))
                        ORDER BY (claimed_by = {reviewerId}) DESC, created_at, source_video_id
                        FOR UPDATE SKIP LOCKED
                        LIMIT 1
                        """).ToListAsync(ct);
                }
                else rows = reviewStage == SourceVideoReviewStage.Transcript
                    ? await db.SourceVideos.FromSqlInterpolated($"""
                        SELECT * FROM source_video
                        WHERE (status = 'ready_for_transcript_review'
                               OR (status = 'transcript_in_review' AND claimed_by = {reviewerId}))
                          AND transcript_assigned_to = {reviewerId}
                          AND (CAST({sourceVideoId} AS bigint) IS NULL OR source_video_id = {sourceVideoId})
                          AND EXISTS (
                              SELECT 1
                              FROM task_video tv JOIN task t ON t.task_id = tv.task_id
                              WHERE tv.source_video_id = source_video.source_video_id
                                AND ({filterByTaskId} = false OR tv.task_id = {requestedTaskId})
                                AND tv.reviewer_user_id = {reviewerId}
                                AND tv.labels_reviewer_user_id = {reviewerId}
                                AND tv.status IN ('queued', 'in_review')
                                AND t.task_type = 'video'
                                AND t.status = 'in_progress'
                                AND (t.deadline IS NULL OR t.deadline > {now}
                                     OR (source_video.status = 'transcript_in_review'
                                         AND source_video.claimed_by = {reviewerId})))
                        ORDER BY (claimed_by = {reviewerId}) DESC, created_at, source_video_id
                        FOR UPDATE SKIP LOCKED
                        LIMIT 1
                        """).ToListAsync(ct)
                    : await db.SourceVideos.FromSqlInterpolated($"""
                        SELECT * FROM source_video
                        WHERE (status = 'ready_for_label_review'
                               OR (status = 'label_in_review' AND claimed_by = {reviewerId}))
                          AND labels_assigned_to = {reviewerId}
                          AND (CAST({sourceVideoId} AS bigint) IS NULL OR source_video_id = {sourceVideoId})
                          AND EXISTS (
                              SELECT 1
                              FROM task_video tv JOIN task t ON t.task_id = tv.task_id
                              WHERE tv.source_video_id = source_video.source_video_id
                                AND ({filterByTaskId} = false OR tv.task_id = {requestedTaskId})
                                AND tv.labels_reviewer_user_id = {reviewerId}
                                AND tv.reviewer_user_id = {reviewerId}
                                AND tv.status IN ('queued', 'in_review')
                                AND t.task_type = 'video'
                                AND t.status = 'in_progress'
                                AND (t.deadline IS NULL OR t.deadline > {now}
                                     OR (source_video.status = 'label_in_review'
                                         AND source_video.claimed_by = {reviewerId})))
                        ORDER BY (claimed_by = {reviewerId}) DESC, created_at, source_video_id
                        FOR UPDATE SKIP LOCKED
                        LIMIT 1
                        """).ToListAsync(ct);

                var video = rows.FirstOrDefault();
                if (video is null) continue;

                video.Status = reviewStage switch
                {
                    SourceVideoReviewStage.Transcript => SourceVideoStatus.TranscriptInReview,
                    SourceVideoReviewStage.Labels => SourceVideoStatus.LabelInReview,
                    _ => SourceVideoStatus.CombinedInReview
                };
                video.ClaimedBy = reviewerId;
                video.ClaimExpiresAt = null;
                video.UpdatedAt = now;
                await SetTaskVideoStatusAsync(video.SourceVideoId, TaskVideoStatus.InReview, ct);

                await db.SaveChangesAsync(ct);
                if (tx is not null) await tx.CommitAsync(ct);

                return await ToDtoAsync(video, ct);
            }

            if (tx is not null) await tx.CommitAsync(ct);
            return null;
        }
        finally
        {
            if (tx is not null) await tx.DisposeAsync();
        }
    }

    public async Task<SourceVideoDto> SaveSegmentsAsync(
        long sourceVideoId, long reviewerId, SaveSourceSegmentsRequest request,
        CancellationToken ct = default)
    {
        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedAsync(
            sourceVideoId, reviewerId, SourceVideoReviewStage.Transcript, ct);

        SourceCorpusRules.ValidateSegments(request.Segments);

        var existing = await db.SourceSegments
            .Where(s => s.SourceVideoId == sourceVideoId)
            .OrderBy(s => s.Position)
            .ToListAsync(ct);
        var existingByPosition = existing.ToDictionary(s => s.Position);

        for (var i = 0; i < request.Segments.Count; i++)
        {
            var input = request.Segments[i];
            var position = i + 1;
            var start = Math.Round(input.StartSec, 3);
            var end = Math.Round(input.EndSec, 3);
            var text = input.Text.Trim();
            var language = SourceCorpusRules.NormalizeLanguage(input.Language, position);
            var segment = existingByPosition.GetValueOrDefault(position);

            if (segment is null)
            {
                db.SourceSegments.Add(new SourceSegment
                {
                    SourceVideoId = sourceVideoId,
                    Position = position,
                    StartSec = start,
                    EndSec = end,
                    Text = text,
                    Language = language
                });
                continue;
            }

            if (segment.Text == text && language is null) language = segment.Language;
            var unchanged = segment.StartSec == start && segment.EndSec == end &&
                            segment.Text == text && segment.Language == language;
            segment.StartSec = start;
            segment.EndSec = end;
            if (segment.Text != text)
            {
                segment.TaggedText = null;
                segment.Alignment = null;
                segment.LabelSuggestionSource = null;
                segment.LabelNeedsReview = true;
            }
            segment.Text = text;
            segment.Language = language;
            if (!unchanged)
            {
                segment.TranscriptReviewedBy = null;
                segment.LabelsReviewedBy = null;
            }
        }

        db.SourceSegments.RemoveRange(existing.Where(s => s.Position > request.Segments.Count));
        video.UpdatedAt = clock.GetUtcNow();
        await SaveReviewChangesAsync(sourceVideoId, version, ct);

        return await ToDtoAsync(video, ct);
    }

    public async Task<SourceVideoDto> SetSegmentProgressAsync(
        long sourceVideoId, long segmentId, long reviewerId,
        SetSourceSegmentProgressRequest request, CancellationToken ct = default)
    {
        if (request.Stage is not (SourceVideoReviewStage.Transcript or SourceVideoReviewStage.Labels or SourceVideoReviewStage.Combined))
            throw new UnprocessableException("source_review_stage_invalid", "Bước duyệt không hợp lệ.");

        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedForProgressAsync(sourceVideoId, reviewerId, request.Stage, ct);
        var segment = await db.SourceSegments.SingleOrDefaultAsync(
            s => s.SourceVideoId == sourceVideoId && s.SourceSegmentId == segmentId, ct)
            ?? throw new NotFoundException(
                "source_segment_not_found", $"Không tìm thấy câu #{segmentId} trong video #{sourceVideoId}.");

        if (request.Stage is SourceVideoReviewStage.Transcript or SourceVideoReviewStage.Combined)
        {
            if (request.Completed)
            {
                segment.TranscriptReviewedBy = reviewerId;
                RequireLabelableText(segment);
                await SuggestSegmentLabelsAsync([segment], ct);
            }
            else if (segment.TranscriptReviewedBy == reviewerId || video.Status == SourceVideoStatus.CombinedInReview)
            {
                segment.TranscriptReviewedBy = null;
                segment.LabelsReviewedBy = null;
            }
        }
        if (request.Stage is SourceVideoReviewStage.Labels or SourceVideoReviewStage.Combined)
        {
            if (request.Completed)
            {
                if (string.IsNullOrWhiteSpace(segment.TaggedText))
                    throw new UnprocessableException("source_segment_tagged_text_invalid", "Câu chưa có nội dung gán nhãn.");
                ValidateTaggedSegment(segment.Text, segment.TaggedText, segment.Position);
                segment.LabelsReviewedBy = reviewerId;
                segment.LabelNeedsReview = false;
            }
            else if (segment.LabelsReviewedBy == reviewerId || video.Status == SourceVideoStatus.CombinedInReview)
            {
                segment.LabelsReviewedBy = null;
                if (segment.LabelSuggestionSource is not (null or "reviewer" or LabelingPipeline.Verified
                    or LabelingPipeline.RulesComplete))
                    segment.LabelNeedsReview = true;
            }
        }

        video.UpdatedAt = clock.GetUtcNow();
        await SaveReviewChangesAsync(sourceVideoId, version, ct);
        return await ToDtoAsync(video, ct);
    }

    public async Task<SourceVideoDto> ApproveTranscriptAsync(
        long sourceVideoId, long reviewerId, CancellationToken ct = default)
    {
        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedAsync(
            sourceVideoId, reviewerId, SourceVideoReviewStage.Transcript, ct);
        var segments = await db.SourceSegments
            .Where(s => s.SourceVideoId == sourceVideoId)
            .OrderBy(s => s.Position)
            .ToListAsync(ct);

        if (segments.Count == 0)
        {
            throw new ConflictException(
                "source_segments_empty", "Chưa có câu nào nên không thể hoàn tất bước transcript.");
        }

        SourceCorpusRules.ValidateSegments(segments.Select(s => new SourceSegmentInput
        {
            StartSec = s.StartSec,
            EndSec = s.EndSec,
            Text = s.Text,
            Language = s.Language
        }).ToList());

        foreach (var segment in segments) RequireLabelableText(segment);
        await SuggestSegmentLabelsAsync(segments, ct);

        var now = clock.GetUtcNow();
        video.Transcript = string.Join(" ", segments.Select(s => s.Text.Trim()));
        foreach (var segment in segments)
            segment.TranscriptReviewedBy = reviewerId;
        video.TranscriptReviewedBy = reviewerId;
        video.TranscriptReviewedAt = now;
        video.Status = SourceVideoStatus.ReadyForLabelReview;
        video.ClaimedBy = null;
        video.ClaimExpiresAt = null;
        video.UpdatedAt = now;
        await SetTaskVideoStatusAsync(sourceVideoId, TaskVideoStatus.Queued, ct);
        await SaveReviewChangesAsync(sourceVideoId, version, ct);

        return await ToDtoAsync(video, ct);
    }

    public async Task<SourceVideoDto> SaveLabelsAsync(
        long sourceVideoId, long reviewerId, SaveSourceSegmentLabelsRequest request,
        CancellationToken ct = default)
    {
        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedAsync(
            sourceVideoId, reviewerId, SourceVideoReviewStage.Labels, ct);
        var segments = await db.SourceSegments
            .Where(s => s.SourceVideoId == sourceVideoId)
            .OrderBy(s => s.Position)
            .ToListAsync(ct);

        if (request.Segments.Count < segments.Count
            || request.Segments.Select(s => s.Position).Distinct().Count() != request.Segments.Count
            || !request.Segments.Select(s => s.Position).Order().SequenceEqual(
                Enumerable.Range(1, request.Segments.Count)))
        {
            throw new UnprocessableException(
                "source_segment_labels_mismatch",
                "Phải gửi đủ các câu theo thứ tự, không trùng hoặc bỏ vị trí.");
        }

        var labels = request.Segments.ToDictionary(s => s.Position);
        var transcriptChanged = false;
        foreach (var segment in segments)
        {
            if (!labels.TryGetValue(segment.Position, out var input))
            {
                throw new UnprocessableException(
                    "source_segment_labels_mismatch",
                    $"Thiếu nhãn cho segment {segment.Position}.");
            }

            var labelEdited = false;
            if (input.StartSec is not null || input.EndSec is not null)
            {
                if (input.StartSec is null || input.EndSec is null)
                    throw new UnprocessableException("source_segment_time_invalid", $"Câu {segment.Position} cần đủ hai mốc thời gian.");
                var start = Math.Round(input.StartSec.Value, 3);
                var end = Math.Round(input.EndSec.Value, 3);
                if (segment.StartSec != start || segment.EndSec != end)
                {
                    transcriptChanged = true;
                    segment.TranscriptReviewedBy = null;
                    segment.LabelsReviewedBy = null;
                }
                segment.StartSec = start;
                segment.EndSec = end;
            }
            if (input.Text is not null && segment.Text != input.Text.Trim())
            {
                transcriptChanged = true;
                segment.Text = input.Text.Trim();
                segment.TaggedText = null;
                segment.Alignment = null;
                segment.Language = null;
                segment.LabelSuggestionSource = null;
                segment.LabelNeedsReview = true;
                segment.TranscriptReviewedBy = null;
                segment.LabelsReviewedBy = null;
            }
            if (input.TaggedText is not null && segment.TaggedText != input.TaggedText.Trim())
            {
                var canonical = CanonicalTaggedSegment(segment.Text, input.TaggedText, segment.Position);
                if (segment.TaggedText != canonical)
                {
                    segment.TaggedText = canonical;
                    segment.Language = LanguageFromTags(canonical);
                    if (input.Alignment is null) segment.Alignment = null;
                    segment.LabelsReviewedBy = null;
                    labelEdited = true;
                }
            }
            if (input.Alignment is not null)
            {
                var serializedAlignment = SerializeAlignment(input.Alignment);
                if (!SameAlignment(segment.Alignment, input.Alignment))
                {
                    segment.Alignment = serializedAlignment;
                    segment.LabelsReviewedBy = null;
                    labelEdited = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(input.Language))
            {
                var normalized = SourceCorpusRules.NormalizeLanguage(input.Language, segment.Position)
                    ?? throw new UnprocessableException(
                        "source_segment_language_required", $"Câu {segment.Position} chưa có nhãn vi/en.");
                if (segment.Language != normalized)
                {
                    if (input.TaggedText is not null && segment.TaggedText is not null &&
                        normalized != ValidateTaggedSegment(segment.Text, segment.TaggedText, segment.Position))
                        throw new UnprocessableException("source_segment_language_mismatch",
                            $"Nhãn câu {segment.Position} không khớp với taggedText.");
                    segment.LabelsReviewedBy = null;
                    labelEdited = true;
                }
                segment.Language = normalized;
            }

            if (labelEdited)
            {
                segment.LabelSuggestionSource = "reviewer";
                segment.LabelNeedsReview = false;
            }
        }

        for (var position = segments.Count + 1; position <= request.Segments.Count; position++)
        {
            transcriptChanged = true;
            var input = labels[position];
            if (string.IsNullOrWhiteSpace(input.Text) || input.StartSec is null || input.EndSec is null)
                throw new UnprocessableException(
                    "source_segment_fields_required", $"Câu mới {position} cần nội dung và hai mốc thời gian.");
            var language = SourceCorpusRules.NormalizeLanguage(input.Language, position);
            var taggedText = input.TaggedText is null ? null : CanonicalTaggedSegment(input.Text, input.TaggedText, position);
            db.SourceSegments.Add(new SourceSegment
            {
                SourceVideoId = sourceVideoId,
                Position = position,
                StartSec = Math.Round(input.StartSec.Value, 3),
                EndSec = Math.Round(input.EndSec.Value, 3),
                Text = input.Text.Trim(),
                Language = taggedText is null ? language : LanguageFromTags(taggedText),
                TaggedText = taggedText,
                LabelSuggestionSource = input.TaggedText is not null || language is not null ? "reviewer" : null,
                LabelNeedsReview = input.TaggedText is null && language is null
            });
        }

        SourceCorpusRules.ValidateSegments(request.Segments.Select(input => new SourceSegmentInput
        {
            StartSec = Math.Round(input.StartSec ?? segments[input.Position - 1].StartSec, 3),
            EndSec = Math.Round(input.EndSec ?? segments[input.Position - 1].EndSec, 3),
            Text = input.Text ?? segments[input.Position - 1].Text,
            Language = input.Language
        }).ToList());

        if (transcriptChanged)
        {
            video.Transcript = string.Join(" ", request.Segments
                .OrderBy(input => input.Position)
                .Select(input => (input.Text ?? segments[input.Position - 1].Text).Trim()));
            video.TranscriptReviewedBy = null;
            video.TranscriptReviewedAt = null;
            video.Status = SourceVideoStatus.ReadyForTranscriptReview;
            video.ClaimedBy = null;
            video.ClaimExpiresAt = null;
            await SetTaskVideoStatusAsync(sourceVideoId, TaskVideoStatus.Queued, ct);
        }

        video.UpdatedAt = clock.GetUtcNow();
        await SaveReviewChangesAsync(sourceVideoId, version, ct);
        return await ToDtoAsync(video, ct);
    }

    public async Task<SourceVideoDto> SaveCombinedReviewAsync(
        long sourceVideoId, long reviewerId, SaveCombinedSourceVideoReviewRequest request,
        CancellationToken ct = default)
    {
        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedAsync(
            sourceVideoId, reviewerId, SourceVideoReviewStage.Combined, ct);
        if (request.Segments.Count > 5000 ||
            request.Segments.Select(segment => segment.Position).Distinct().Count() != request.Segments.Count ||
            !request.Segments.Select(segment => segment.Position)
                .SequenceEqual(Enumerable.Range(1, request.Segments.Count)))
        {
            throw new UnprocessableException(
                "source_segment_review_mismatch", "Phải gửi đủ các câu theo thứ tự, không trùng hoặc bỏ vị trí.");
        }

        SourceVideoQualityChecklist.ValidatePartial(request.ChecklistVersion, request.ChecklistResults);
        var existing = await db.SourceSegments
            .Where(segment => segment.SourceVideoId == sourceVideoId)
            .OrderBy(segment => segment.Position)
            .ToListAsync(ct);
        var existingByPosition = existing.ToDictionary(segment => segment.Position);
        var validationInputs = new List<SourceSegmentInput>(request.Segments.Count);
        var changed = false;

        foreach (var input in request.Segments)
        {
            var position = input.Position;
            var segment = existingByPosition.GetValueOrDefault(position);
            var text = input.Text.Trim();
            var start = Math.Round(input.StartSec, 3);
            var end = Math.Round(input.EndSec, 3);
            var textChanged = segment is not null && segment.Text != text;
            var taggedText = input.TaggedText?.Trim();
            if (taggedText is null && !textChanged) taggedText = segment?.TaggedText;
            else if (taggedText is not null && (textChanged || taggedText != segment?.TaggedText))
                taggedText = CanonicalTaggedSegment(text, taggedText, position);

            string? language;
            if (taggedText is not null)
            {
                var taggedLanguage = ValidateTaggedSegment(text, taggedText, position);
                language = SourceCorpusRules.NormalizeLanguage(input.Language, position) ?? taggedLanguage;
                if (language != taggedLanguage)
                    throw new UnprocessableException(
                        "source_segment_language_mismatch", $"Nhãn câu {position} không khớp với nhãn trong taggedText.");
            }
            else
            {
                language = textChanged
                    ? null
                    : SourceCorpusRules.NormalizeLanguage(input.Language, position) ?? segment?.Language;
            }

            validationInputs.Add(new SourceSegmentInput
            {
                StartSec = start,
                EndSec = end,
                Text = text,
                Language = language
            });

            var serializedAlignment = input.Alignment is not null
                ? SerializeAlignment(input.Alignment)
                : (!textChanged ? segment?.Alignment : null);

            if (segment is null)
            {
                db.SourceSegments.Add(new SourceSegment
                {
                    SourceVideoId = sourceVideoId,
                    Position = position,
                    StartSec = start,
                    EndSec = end,
                    Text = text,
                    Language = language,
                    TaggedText = taggedText,
                    Alignment = serializedAlignment,
                    LabelSuggestionSource = taggedText is null ? null : "reviewer",
                    LabelNeedsReview = taggedText is null
                });
                changed = true;
                continue;
            }

            var labelsChanged = segment.Language != language || segment.TaggedText != taggedText ||
                                 (input.Alignment is not null && !SameAlignment(segment.Alignment, input.Alignment));
            var segmentChanged = segment.StartSec != start || segment.EndSec != end ||
                                 segment.Text != text || labelsChanged;
            if (segmentChanged)
            {
                if (segment.StartSec != start || segment.EndSec != end || segment.Text != text)
                    segment.TranscriptReviewedBy = null;
                segment.LabelsReviewedBy = null;
                changed = true;
            }

            segment.StartSec = start;
            segment.EndSec = end;
            if (segment.Text != text && input.Alignment is null) segment.Alignment = null;
            segment.Text = text;
            segment.Language = language;
            segment.TaggedText = taggedText;
            if (taggedText is null)
            {
                segment.Alignment = null;
                segment.LabelSuggestionSource = null;
                segment.LabelNeedsReview = true;
            }
            else if (labelsChanged)
            {
                segment.Alignment = serializedAlignment;
                segment.LabelSuggestionSource = "reviewer";
                segment.LabelNeedsReview = false;
            }
        }

        SourceCorpusRules.ValidateSegments(validationInputs);
        db.SourceSegments.RemoveRange(existing.Where(segment => segment.Position > request.Segments.Count));
        if (existing.Any(segment => segment.Position > request.Segments.Count)) changed = true;

        video.Transcript = string.Join(" ", request.Segments.Select(segment => segment.Text.Trim()));
        if (changed && request.ChecklistResults is null)
        {
            video.QualityChecklistVersion = null;
            video.QualityChecklistResults = null;
        }
        if (request.ChecklistResults is not null)
        {
            video.QualityChecklistVersion = request.ChecklistVersion;
            video.QualityChecklistResults = JsonSerializer.Serialize(request.ChecklistResults);
        }

        video.UpdatedAt = clock.GetUtcNow();
        await SaveReviewChangesAsync(sourceVideoId, version, ct);
        return await ToDtoAsync(video, ct);
    }

    private static string ValidateTaggedSegment(string text, string taggedText, int position) =>
        LanguageFromTags(CanonicalTaggedSegment(text, taggedText, position));

    private static string LanguageFromTags(string canonical)
    {
        var spans = CodeSwitchText.Parse(canonical);
        var words = spans.Select(span => (span.IsEnglish,
            Count: span.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)).ToArray();
        return words.Where(span => span.IsEnglish).Sum(span => span.Count) > words.Sum(span => span.Count) / 2
            ? "en" : "vi";
    }

    private static string CanonicalTaggedSegment(string text, string taggedText, int position)
    {
        try
        {
            var canonical = LabelingPipeline.Canonicalize(taggedText);
            if (canonical.Length == 0 ||
                !string.Equals(CodeSwitchText.Strip(canonical), LabelingPipeline.Normalize(text), StringComparison.Ordinal))
                throw new FormatException("Bản có nhãn phải giữ nguyên các từ trong transcript.");
            return canonical;
        }
        catch (FormatException ex)
        {
            throw new UnprocessableException(
                "source_segment_tagged_text_invalid", $"Câu {position} có nhãn không hợp lệ: {ex.Message}");
        }
    }

    private static void RequireLabelableText(SourceSegment segment)
    {
        if (LabelingPipeline.Normalize(segment.Text).Length == 0)
            throw new UnprocessableException("source_segment_text_required", $"Câu {segment.Position} cần nội dung để gán nhãn.");
    }

    public async Task<SourceVideoDto> SuggestLabelsAsync(
        long sourceVideoId, long reviewerId, CancellationToken ct = default)
    {
        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedForLabelsOrCombinedAsync(sourceVideoId, reviewerId, ct);
        var segments = await db.SourceSegments
            .Where(s => s.SourceVideoId == sourceVideoId)
            .OrderBy(s => s.Position)
            .ToListAsync(ct);

        if (await SuggestSegmentLabelsAsync(segments, ct, retry: true))
        {
            video.UpdatedAt = clock.GetUtcNow();
            await SaveReviewChangesAsync(sourceVideoId, version, ct);
        }
        return await ToDtoAsync(video, ct);
    }

    internal async Task<bool> SuggestSegmentLabelsAsync(
        IEnumerable<SourceSegment> segments, CancellationToken ct, bool retry = false, bool background = false,
        CancellationToken workerBudget = default)
    {
        var candidates = segments.ToArray();
        if (!background)
        {
            var ids = candidates.Select(s => s.SourceSegmentId).ToArray();
            await db.Set<LabelRetry>().Where(j => ids.Contains(j.SourceSegmentId)).LoadAsync(ct);
        }
        var retryCrossCheck = retry && labeling.CanCrossCheck;
        var pending = candidates.Where(segment => segment.LabelsReviewedBy is null &&
            (background || !(segment.PendingRetry?.LeaseUntil > clock.GetUtcNow())) &&
            (segment.LabelSuggestionSource != "reviewer" || string.IsNullOrWhiteSpace(segment.TaggedText)) &&
            (segment.Language is null || string.IsNullOrWhiteSpace(segment.TaggedText) ||
             segment.LabelSuggestionSource == "llm" ||
             (retry && (segment.PendingRetry is not null ||
                 (retryCrossCheck && segment.LabelSuggestionSource == LabelingPipeline.InitialOnly) ||
                 segment.LabelSuggestionSource is LabelingPipeline.CrossCheckOnly or LabelingPipeline.Fallback or LabelingPipeline.RulesUnchecked)))).ToArray();
        if (pending.Length == 0) return false;

        var learned = await LearnedWordStore.LoadDictionaryAsync(db, ct);
        var savedDrafts = retry
            ? pending.Where(segment => segment.LabelSuggestionSource is LabelingPipeline.InitialOnly or LabelingPipeline.RulesUnchecked &&
                    !string.IsNullOrWhiteSpace(segment.TaggedText))
                .ToDictionary(segment => segment.Position, segment => new LabelingPipeline.SavedDraft(
                    segment.TaggedText!, AlignmentItem.Deserialize(segment.Alignment) ?? []))
            : null;
        // Leave time for the database write and response before the client's 30-second timeout.
        using var modelBudget = background ? null : new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var suggestions = await labeling.SuggestAsync(pending.Select(s => (s.Position, s.Text)), learned, ct,
            modelBudget?.Token ?? workerBudget, savedDrafts);
        var updated = false;
        foreach (var segment in pending)
        {
            if (!suggestions.TryGetValue(segment.Position, out var result)) continue;
            if (result.PendingStage is { } stage)
            {
                var job = segment.PendingRetry ??= new LabelRetry();
                job.Stage = stage;
                job.LastError = "no_valid_answer";
                job.InputHash = InputHash(segment);
                job.NextAttemptAt = clock.GetUtcNow().AddSeconds(30);
                updated = true;
                if (stage == "initial") continue;
            }
            else if (segment.PendingRetry is not null)
            {
                segment.PendingRetry = null;
                updated = true;
            }
            if (segment.TaggedText is not null && segment.Language is not null &&
                (segment.LabelSuggestionSource == LabelingPipeline.InitialOnly &&
                 result.Source is LabelingPipeline.Fallback or LabelingPipeline.CrossCheckOnly or LabelingPipeline.RulesUnchecked ||
                 segment.LabelSuggestionSource == LabelingPipeline.CrossCheckOnly &&
                 result.Source == LabelingPipeline.Fallback)) continue;

            segment.Language = result.Language;
            segment.TaggedText = result.TaggedText;
            segment.Alignment = result.Alignment.Count == 0 ? null : JsonSerializer.Serialize(result.Alignment);
            segment.LabelSuggestionSource = result.Source;
            segment.LabelNeedsReview = result.NeedsReview;
            updated = true;
        }
        return updated;
    }

    private Task<string?> ReadReviewVersionAsync(long sourceVideoId, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""
            SELECT xmin::text AS "Value" FROM source_video WHERE source_video_id = {sourceVideoId}
            """).SingleOrDefaultAsync(ct);

    private async Task SaveReviewChangesAsync(long sourceVideoId, string? version, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

        // Lock only during the write. Review traffic can continue while the models run.
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT xmin::text AS "Value" FROM source_video WHERE source_video_id = {sourceVideoId} FOR UPDATE
            """).ToListAsync(ct);
        if (rows.Count != 1 || rows[0] != version)
            throw ReviewChanged();

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ReviewChanged();
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    private static ConflictException ReviewChanged() =>
        new("source_video_review_changed", "Video vừa được cập nhật. Hãy tải lại để tiếp tục duyệt.");

    /// <summary>
    /// Record vocabulary votes from cross-checked suggestions confirmed by the reviewer.
    /// </summary>
    private async Task RecordLearnedVotesAsync(
        IReadOnlyList<SourceSegment> segments, long sourceVideoId, CancellationToken ct)
    {
        var votes = new List<(string Word, LearnedWordRole Role)>();

        foreach (var segment in segments)
        {
            if (segment.LabelSuggestionSource != LabelingPipeline.Verified || segment.TaggedText is null) continue;

            List<AlignmentItem> alignment = [];
            if (segment.Alignment is not null)
            {
                try
                {
                    alignment = JsonSerializer.Deserialize<List<AlignmentItem>>(segment.Alignment) ?? [];
                }
                catch (JsonException)
                {
                    logger.LogWarning(
                        "Bỏ qua alignment hỏng của segment #{SourceSegmentId}.", segment.SourceSegmentId);
                    continue;
                }
            }

            votes.AddRange(RuleBasedLabeler.LlmWordVotes(LabelingPipeline.Normalize(segment.Text), segment.TaggedText, alignment));
        }

        if (votes.Count == 0) return;

        try
        {
            await LearnedWordStore.RecordAsync(db, votes, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Học từ vựng là việc phụ; video đã duyệt xong nên không trả lỗi cho Reviewer.
            logger.LogWarning(ex, "Không ghi được phiếu từ vựng cho video #{SourceVideoId}.", sourceVideoId);
        }
    }

    public async Task<SourceVideoDto> ApproveAsync(
        long sourceVideoId, long reviewerId, CancellationToken ct = default)
    {
        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedAsync(
            sourceVideoId, reviewerId, SourceVideoReviewStage.Labels, ct);

        if (video.TranscriptReviewedAt is null || video.TranscriptReviewedBy is null)
        {
            throw new ConflictException(
                "source_transcript_not_reviewed", "Bước sửa transcript chưa được hoàn tất.");
        }

        var segments = await db.SourceSegments
            .Where(s => s.SourceVideoId == sourceVideoId)
            .OrderBy(s => s.Position)
            .ToListAsync(ct);

        if (segments.Count == 0)
        {
            throw new ConflictException(
                "source_segments_empty", "Chưa có câu nào nên không duyệt được.");
        }

        var unlabeled = segments.FirstOrDefault(s => s.Language is not ("vi" or "en"));
        if (unlabeled is not null)
        {
            throw new UnprocessableException(
                "source_segment_language_required",
                $"Câu {unlabeled.Position} chưa có nhãn vi/en.");
        }

        if (video.AudioKey is not { } audioKey)
        {
            throw new ConflictException(
                "source_audio_missing", "Video chưa có file âm thanh nguồn để cắt clip.");
        }

        await PublishApprovalAsync(video, segments, audioKey, reviewerId, version, ct);
        await RecordLearnedVotesAsync(segments, sourceVideoId, ct);
        return await ToDtoAsync(video, ct);
    }

    public async Task<SourceVideoDto> ApproveCombinedAsync(
        long sourceVideoId, long reviewerId, ApproveCombinedSourceVideoReviewRequest request,
        CancellationToken ct = default)
    {
        var version = await ReadReviewVersionAsync(sourceVideoId, ct);
        var video = await LoadClaimedAsync(
            sourceVideoId, reviewerId, SourceVideoReviewStage.Combined, ct);
        SourceVideoQualityChecklist.ValidateForApproval(request.ChecklistVersion, request.ChecklistResults);

        var segments = await db.SourceSegments
            .Where(segment => segment.SourceVideoId == sourceVideoId)
            .OrderBy(segment => segment.Position)
            .ToListAsync(ct);
        if (segments.Count == 0)
            throw new ConflictException("source_segments_empty", "Chưa có câu nào nên không thể duyệt video.");

        SourceCorpusRules.ValidateSegments(segments.Select(segment => new SourceSegmentInput
        {
            StartSec = segment.StartSec,
            EndSec = segment.EndSec,
            Text = segment.Text,
            Language = segment.Language
        }).ToList());

        foreach (var segment in segments)
        {
            if (segment.Language is not ("vi" or "en"))
                throw new UnprocessableException(
                    "source_segment_language_required", $"Câu {segment.Position} chưa có nhãn vi/en.");
            if (string.IsNullOrWhiteSpace(segment.TaggedText))
                throw new UnprocessableException(
                    "source_segment_tagged_text_required", $"Câu {segment.Position} chưa có taggedText.");

            var taggedLanguage = ValidateTaggedSegment(segment.Text, segment.TaggedText, segment.Position);
            if (taggedLanguage != segment.Language)
                throw new UnprocessableException(
                    "source_segment_language_mismatch", $"Nhãn câu {segment.Position} không khớp với taggedText.");
        }

        if (video.AudioKey is not { } audioKey)
            throw new ConflictException("source_audio_missing", "Video chưa có file âm thanh nguồn để cắt clip.");

        var now = clock.GetUtcNow();
        foreach (var segment in segments) segment.TranscriptReviewedBy = reviewerId;
        video.Transcript = string.Join(" ", segments.Select(segment => segment.Text.Trim()));
        video.TranscriptReviewedBy = reviewerId;
        video.TranscriptReviewedAt = now;
        video.QualityChecklistVersion = request.ChecklistVersion;
        video.QualityChecklistResults = JsonSerializer.Serialize(request.ChecklistResults);

        await PublishApprovalAsync(video, segments, audioKey, reviewerId, version, ct);
        await RecordLearnedVotesAsync(segments, sourceVideoId, ct);
        return await ToDtoAsync(video, ct);
    }

    private async Task PublishApprovalAsync(
        SourceVideo video, IReadOnlyList<SourceSegment> segments, string audioKey, long reviewerId, string? version,
        CancellationToken ct)
    {
        var tempDir = Directory.CreateTempSubdirectory("csl-clips-");
        var keys = new List<string>(segments.Count);
        var attempt = Guid.NewGuid().ToString("N");
        var commitStarted = false;
        try
        {
            var sourcePath = Path.Combine(tempDir.FullName, "source.wav");
            await using (var source = await storage.OpenReadAsync(audioKey, ct))
            await using (var target = File.Create(sourcePath))
                await source.CopyToAsync(target, ct);

            foreach (var segment in segments)
            {
                var file = $"clip-{segment.Position.ToString("D4", CultureInfo.InvariantCulture)}.wav";
                var clipPath = Path.Combine(tempDir.FullName, file);
                await audio.CutAsync(sourcePath, clipPath, segment.StartSec, segment.EndSec, ct);
                var key = $"source-clips/{video.SourceVideoId}/{attempt}/{file}";
                keys.Add(key);
                await storage.UploadAsync(key, clipPath, "audio/wav", ct);
                File.Delete(clipPath);
                segment.ClipKey = key;
                segment.LabelsReviewedBy = reviewerId;
                segment.LabelNeedsReview = false;
            }

            await using var transaction = db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
            var taskIds = await db.TaskVideos
                .Where(tv => tv.SourceVideoId == video.SourceVideoId &&
                             tv.Status != TaskVideoStatus.Reassigned &&
                             tv.Status != TaskVideoStatus.Cancelled)
                .Select(tv => tv.TaskId)
                .OrderBy(id => id)
                .ToArrayAsync(ct);
            // Assignment changes lock the task before locking the video.
            await db.WorkTasks.FromSqlInterpolated($"""
                SELECT * FROM task WHERE task_id = ANY({taskIds}) ORDER BY task_id FOR UPDATE
                """).LoadAsync(ct);

            var now = clock.GetUtcNow();
            video.Status = SourceVideoStatus.Approved;
            video.LabelsReviewedBy = reviewerId;
            video.LabelsReviewedAt = now;
            video.ApprovedAt = now;
            video.ClaimedBy = null;
            video.ClaimExpiresAt = null;
            video.UpdatedAt = now;
            await SetTaskVideoStatusAsync(video.SourceVideoId, TaskVideoStatus.Reviewed, ct);
            await SaveReviewChangesAsync(video.SourceVideoId, version, ct);
            foreach (var taskId in taskIds)
                await taskProgress.RefreshStatusAsync(taskId, ct);

            if (transaction is not null)
            {
                // The database can commit even if the response is lost.
                commitStarted = true;
                await transaction.CommitAsync(ct);
            }
        }
        catch
        {
            if (!commitStarted)
            {
                foreach (var key in keys)
                {
                    try { await storage.DeleteAsync(key, CancellationToken.None); }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Could not delete unpublished source clip {Key}.", key);
                    }
                }
            }
            throw;
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    public async Task RetryAsync(long sourceVideoId, CancellationToken ct = default)
    {
        var video = await db.SourceVideos
            .FirstOrDefaultAsync(v => v.SourceVideoId == sourceVideoId, ct)
            ?? throw new NotFoundException(
                "source_video_not_found", $"Không tìm thấy video nguồn #{sourceVideoId}.");

        if (video.Status != SourceVideoStatus.Failed)
        {
            throw new ConflictException(
                "source_video_not_failed", "Chỉ thử lại được video đang ở trạng thái Failed.");
        }

        video.Status = SourceVideoStatus.Queued;
        video.ErrorMessage = null;
        video.Attempts = 0;
        video.UpdatedAt = clock.GetUtcNow();

        await db.SaveChangesAsync(ct);
    }

    public Task<DatasetFileDto> ExportAsync(CancellationToken ct = default) =>
        ExportApprovedVideosAsync(null, ct);

    public async Task<DatasetFileDto> ExportVideoAsync(long sourceVideoId, CancellationToken ct = default)
    {
        var video = await db.SourceVideos.AsNoTracking()
            .Where(v => v.SourceVideoId == sourceVideoId)
            .Select(v => new { v.SourceVideoId, v.Status })
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException(
                "source_video_not_found", $"Không tìm thấy video nguồn #{sourceVideoId}.");

        if (video.Status != SourceVideoStatus.Approved)
        {
            throw new ConflictException(
                "source_video_not_approved", "Chỉ tải được video đã duyệt.");
        }

        return await ExportApprovedVideosAsync(sourceVideoId, ct);
    }

    private async Task<DatasetFileDto> ExportApprovedVideosAsync(long? sourceVideoId, CancellationToken ct)
    {
        var videoQuery = db.SourceVideos.AsNoTracking()
            .Where(v => v.Status == SourceVideoStatus.Approved);
        if (sourceVideoId.HasValue)
        {
            videoQuery = videoQuery.Where(v => v.SourceVideoId == sourceVideoId.Value);
        }

        var videos = await videoQuery
            .OrderBy(v => v.SourceVideoId)
            .Select(v => new
            {
                v.SourceVideoId,
                v.YoutubeUrl,
                v.Title,
                v.DurationSec,
                v.YoutubeVideoId,
                v.AudioKey,
                SubmitterName = v.Submitter.FullName,
                v.CreatedAt
            })
            .ToListAsync(ct);

        var ids = videos.Select(v => v.SourceVideoId).ToList();

        var segments = ids.Count == 0
            ? new List<SourceSegment>()
            : await db.SourceSegments.AsNoTracking()
                .Where(s => ids.Contains(s.SourceVideoId))
                .OrderBy(s => s.SourceVideoId)
                .ThenBy(s => s.Position)
                .ToListAsync(ct);
        var manifest = new List<object>();

        var stream = new FileStream(
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.DeleteOnClose);

        try
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var video in videos)
                {
                    var folder = $"{SanitizeFileNamePart(video.SubmitterName)}/{video.SourceVideoId:D3}";
                    var stem = $"video{video.SourceVideoId.ToString(CultureInfo.InvariantCulture)}";
                    var videoSegments = segments.Where(s => s.SourceVideoId == video.SourceVideoId).ToList();
                    var manifestSegments = new List<object>();
                    var entries = videoSegments.Select(s => new
                    {
                        start = decimal.ToInt64(decimal.Round(s.StartSec * 1000, 0)),
                        end = decimal.ToInt64(decimal.Round(s.EndSec * 1000, 0)),
                        text = s.Text,
                        tagged_text = s.TaggedText,
                        language = s.Language
                    }).ToList();
                    var json = JsonSerializer.Serialize(new
                    {
                        video_id = video.YoutubeVideoId,
                        language = videoSegments.Select(s => s.Language).Distinct().Count() == 1
                            ? videoSegments.FirstOrDefault()?.Language : null,
                        segments = entries
                    }, new JsonSerializerOptions { WriteIndented = true });
                    await WriteZipTextAsync(zip, $"{folder}/{stem}.json", json, ct);
                    await WriteZipTextAsync(zip, $"{folder}/{stem}.tsv",
                        "start\tend\ttext\n" + string.Join("\n", videoSegments.Select(s =>
                            $"{(s.StartSec * 1000).ToString(CultureInfo.InvariantCulture)}\t{(s.EndSec * 1000).ToString(CultureInfo.InvariantCulture)}\t{s.Text}")), ct);
                    await WriteZipTextAsync(zip, $"{folder}/{stem}.srt", BuildSubtitle(videoSegments, vtt: false), ct);
                    await WriteZipTextAsync(zip, $"{folder}/{stem}.vtt", BuildSubtitle(videoSegments, vtt: true), ct);
                    await WriteZipTextAsync(zip, $"{folder}/{stem}.txt",
                        string.Join(" ", videoSegments.Select(s => s.Text)), ct);

                    if (video.AudioKey is not null)
                    {
                        await using var source = await storage.OpenReadAsync(video.AudioKey, ct);
                        var entry = zip.CreateEntry($"{folder}/{stem}.wav", CompressionLevel.NoCompression);
                        await using var target = entry.Open();
                        await source.CopyToAsync(target, ct);
                    }

                    foreach (var segment in videoSegments)
                    {
                        if (segment.ClipKey is null)
                        {
                            throw new InvalidOperationException(
                                $"Approved video #{video.SourceVideoId} has no clip for segment {segment.Position}.");
                        }

                        var segmentId = $"segment_{segment.Position.ToString("D5", CultureInfo.InvariantCulture)}";
                        await using var clip = await storage.OpenReadAsync(segment.ClipKey, ct);
                        var wavEntry = zip.CreateEntry($"{folder}/{segmentId}.wav", CompressionLevel.NoCompression);
                        await using (var wav = wavEntry.Open())
                        {
                            await clip.CopyToAsync(wav, ct);
                        }

                        await WriteZipTextAsync(zip, $"{folder}/{segmentId}.txt", segment.Text, ct);
                        manifestSegments.Add(new
                        {
                            position = segment.Position,
                            start_sec = segment.StartSec,
                            end_sec = segment.EndSec,
                            language = segment.Language,
                            text = segment.Text,
                            tagged_text = segment.TaggedText,
                            wav = $"{segmentId}.wav",
                            text_file = $"{segmentId}.txt"
                        });
                    }

                    manifest.Add(new
                    {
                        source_video_id = video.SourceVideoId,
                        youtube_video_id = video.YoutubeVideoId,
                        youtube_url = video.YoutubeUrl,
                        title = video.Title,
                        directory = folder,
                        segments = manifestSegments
                    });
                }

                await WriteZipTextAsync(zip, "manifest.json",
                    JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
            }

            stream.Position = 0;
            var fileName = sourceVideoId.HasValue
                ? $"source-video-{sourceVideoId.Value.ToString(CultureInfo.InvariantCulture)}.zip"
                : "source-corpus.zip";
            return new DatasetFileDto(fileName, "application/zip", stream);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private static async Task WriteZipTextAsync(
        ZipArchive zip, string path, string content, CancellationToken ct)
    {
        var entry = zip.CreateEntry(path);
        await using var output = entry.Open();
        await using var writer = new StreamWriter(output, new UTF8Encoding(false));
        await writer.WriteAsync(content.AsMemory(), ct);
    }

    private static string BuildSubtitle(IReadOnlyList<SourceSegment> segments, bool vtt)
    {
        var lines = new List<string>();
        if (vtt) lines.Add("WEBVTT");
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            if (!vtt) lines.Add((i + 1).ToString(CultureInfo.InvariantCulture));
            lines.Add($"{FormatTimestamp(segment.StartSec, vtt)} --> {FormatTimestamp(segment.EndSec, vtt)}");
            lines.Add(segment.Text);
            lines.Add(string.Empty);
        }
        return string.Join("\n", lines);
    }

    private static string FormatTimestamp(decimal seconds, bool vtt)
    {
        var milliseconds = decimal.ToInt64(decimal.Round(seconds * 1000, 0));
        var hours = milliseconds / 3_600_000;
        var minutes = milliseconds / 60_000 % 60;
        var remainder = milliseconds % 60_000;
        var separator = vtt ? '.' : ',';
        return $"{hours:00}:{minutes:00}:{remainder / 1000:00}{separator}{remainder % 1000:000}";
    }

    private static string SanitizeFileNamePart(string value)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var safe = new string(value.Select(c => invalidChars.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "unknown" : safe;
    }

    public async Task<bool> ProcessNextAsync(CancellationToken ct = default)
    {
        var video = await ClaimForProcessingAsync(ct);
        if (video is null) return false;

        await ProcessAsync(video, ct);
        return true;
    }

    private async Task<SourceVideo?> ClaimForProcessingAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        // Job "processing" cũ hơn trần xử lý là dấu hiệu API đã chết giữa chừng;
        // nhận lại để không kẹt vĩnh viễn. SourceVideoWorker giữ khóa liên tiến trình khi xử lý.
        var staleBefore = now.AddSeconds(-(Options.ProcessTimeoutSeconds + 120));

        var tx = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

        try
        {
            var rows = await db.SourceVideos.FromSqlInterpolated($"""
                SELECT * FROM source_video
                WHERE status = 'queued'
                   OR (status = 'processing' AND updated_at < {staleBefore})
                ORDER BY created_at, source_video_id
                FOR UPDATE SKIP LOCKED
                LIMIT 1
                """).ToListAsync(ct);

            var video = rows.FirstOrDefault();

            if (video is null)
            {
                if (tx is not null) await tx.CommitAsync(ct);
                return null;
            }

            video.Status = SourceVideoStatus.Processing;
            video.Attempts += 1;
            video.ErrorMessage = null;
            video.UpdatedAt = now;

            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            return video;
        }
        finally
        {
            if (tx is not null) await tx.DisposeAsync();
        }
    }

    internal async Task ProcessAsync(SourceVideo video, CancellationToken ct)
    {
        var claimed = db.Entry(video).CurrentValues.Clone();
        DirectoryInfo? tempDir = null;

        try
        {
            ct.ThrowIfCancellationRequested();
            tempDir = Directory.CreateTempSubdirectory("csl-source-");
            var inputPath = await DownloadAsync(video, tempDir.FullName, ct);
            var wavPath = Path.Combine(tempDir.FullName, "audio.wav");

            await audio.ConvertToWavAsync(
                inputPath, wavPath, ct, Options.ProcessTimeoutSeconds);

            var probe = await audio.ProbeAsync(wavPath, ct);
            video.DurationSec = probe.DurationSec;

            var transcript = await TranscribeSourceAsync(audio, asr, wavPath, probe.DurationSec,
                Options.ProcessTimeoutSeconds, ct);
            var segments = BuildSegments(transcript, probe.DurationSec);

            if (segments.Count == 0)
            {
                throw new UnprocessableException(
                    "source_transcript_empty",
                    "Dịch vụ nhận dạng không trả về câu nào cho video này.");
            }

            await SuggestSegmentLabelsAsync(segments, ct, background: true);

            var key = $"source-audio/{video.SourceVideoId}.wav";
            await storage.UploadAsync(key, wavPath, "audio/wav", ct);

            await using var transaction = db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(ct)
                : null;
            var hasExistingSegments = await db.SourceSegments
                .AnyAsync(s => s.SourceVideoId == video.SourceVideoId, ct);

            video.AudioKey = key;
            if (!hasExistingSegments)
            {
                video.Transcript = transcript.Text;
                foreach (var segment in segments)
                {
                    segment.SourceVideoId = video.SourceVideoId;
                    db.SourceSegments.Add(segment);
                }
            }

            video.Status = SourceVideoStatus.ReadyForTranscriptReview;
            video.ErrorMessage = null;
            video.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // API đang tắt: trả job về hàng đợi để lần khởi động sau làm tiếp.
            db.Entry(video).CurrentValues.SetValues(claimed);
            video.Attempts = Math.Max(0, video.Attempts - 1);
            await MarkFailedOrRequeueAsync(
                video, "Tiến trình nền dừng giữa chừng; job sẽ chạy lại.", CancellationToken.None, interrupted: true);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex, "Xử lý video nguồn #{SourceVideoId} hỏng (lần {Attempts}).",
                video.SourceVideoId, video.Attempts);

            db.Entry(video).CurrentValues.SetValues(claimed);
            await MarkFailedOrRequeueAsync(video, ex.Message, CancellationToken.None,
                rateLimited: ex is UnprocessableException { Code: "source_rate_limited" });
        }
        finally
        {
            if (tempDir is not null) TryDelete(tempDir);
        }
    }

    private async Task MarkFailedOrRequeueAsync(
        SourceVideo video, string error, CancellationToken ct, bool interrupted = false, bool rateLimited = false)
    {
        // Lần lưu thành công thất bại có thể còn câu mới trong change tracker;
        // bỏ chúng đi để không ghi dữ liệu dở dang kèm trạng thái lỗi.
        foreach (var entry in db.ChangeTracker.Entries<SourceSegment>()
                     .Where(e => e.State == EntityState.Added && e.Entity.SourceVideoId == video.SourceVideoId).ToList())
        {
            entry.State = EntityState.Detached;
        }

        video.Status = rateLimited || (!interrupted && video.Attempts >= Math.Max(1, Options.MaxAttempts))
            ? SourceVideoStatus.Failed
            : SourceVideoStatus.Queued;
        video.ErrorMessage = Truncate(error, 2000);
        video.UpdatedAt = clock.GetUtcNow();

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Không ghi được trạng thái lỗi cho video #{SourceVideoId}.", video.SourceVideoId);
        }
    }

    private async Task<string> DownloadAsync(
        SourceVideo video, string directory, CancellationToken ct)
    {
        if (video.YoutubeUrl.StartsWith("upload://", StringComparison.Ordinal))
        {
            var mediaPath = Path.Combine(directory, video.YoutubeUrl.EndsWith(".mp3", StringComparison.Ordinal)
                ? "input.mp3" : "input.mp4");
            await using var source = await storage.OpenReadAsync($"source-input/{video.SourceVideoId}", ct);
            await using var output = File.Create(mediaPath);
            await source.CopyToAsync(output, ct);
            return mediaPath;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = Options.YtDlpPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory
        };

        void Add(string value) => startInfo.ArgumentList.Add(value);

        Add("--ignore-config");
        Add("--no-playlist");
        Add("--no-progress");
        Add("--newline");
        Add("--print-json");
        Add("-f");
        Add("bestaudio/best");
        Add("-o");
        Add(Path.Combine(directory, "audio.%(ext)s"));

        if (!string.IsNullOrWhiteSpace(Options.JsRuntimes))
        {
            Add("--js-runtimes");
            Add(Options.JsRuntimes);
        }

        // Thiếu file cookie thì bỏ qua: máy chủ chưa cấu hình vẫn tải như trước.
        // yt-dlp ghi đè file cookie khi thoát, nên chép sang thư mục tạm: file nguồn
        // được mount read-only và container không sửa được cookie trên máy chủ.
        if (video.YoutubeVideoId is not null && !string.IsNullOrWhiteSpace(Options.CookiesPath)
            && File.Exists(Options.CookiesPath))
        {
            var cookies = Path.Combine(directory, "cookies.txt");
            File.Copy(Options.CookiesPath, cookies, overwrite: true);
            Add("--cookies");
            Add(cookies);
        }

        Add(video.YoutubeUrl);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                throw new UnprocessableException(
                    "source_download_failed", "Không khởi động được yt-dlp.");
            }
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Không tìm thấy '{Options.YtDlpPath}'. Cài yt-dlp hoặc đặt SourceCorpus:YtDlpPath.", ex);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, Options.ProcessTimeoutSeconds)));

        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);

            if (ct.IsCancellationRequested) throw;

            throw new UnprocessableException(
                "source_download_timeout",
                $"Tải video quá {Options.ProcessTimeoutSeconds} giây nên đã bị dừng.");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            logger.LogWarning("yt-dlp thoát với mã {Code}: {Error}", process.ExitCode, stderr.Trim());
            throw DownloadError(stderr);
        }

        ReadMetadata(stdout, video);

        return Directory.GetFiles(directory, "audio.*")
            .Where(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                        && !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                        && !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new UnprocessableException(
                "source_download_failed", "yt-dlp chạy xong nhưng không để lại file âm thanh.");
    }

    /// <summary>
    /// Lỗi hay gặp nhất là video riêng tư / bị chặn / đã xoá. Tách mã riêng để người gửi
    /// biết sửa link thay vì bấm thử lại vô ích.
    /// </summary>
    private static UnprocessableException DownloadError(string stderr)
    {
        var lower = stderr.ToLowerInvariant();
        if (lower.Contains("http error 429") || lower.Contains("too many requests"))
            return new UnprocessableException("source_rate_limited",
                "Nguồn giới hạn lượt tải (HTTP 429). Thử lại sau hoặc tải tệp MP3/MP4 lên.");

        // IP datacenter bị YouTube chặn: nói rõ để người trực biết phải làm mới cookie,
        // không phải đi tìm link khác.
        if (lower.Contains("sign in to confirm"))
        {
            return new UnprocessableException(
                "source_video_unavailable",
                "YouTube yêu cầu đăng nhập từ máy chủ. Cookie yt-dlp thiếu hoặc đã hết hạn.");
        }

        if (lower.Contains("private video")
            || lower.Contains("video unavailable")
            || lower.Contains("not available in your country")
            || lower.Contains("this video is unavailable"))
        {
            return new UnprocessableException(
                "source_video_unavailable",
                "Video không truy cập được (riêng tư, bị chặn hoặc đã xoá).");
        }

        var lastLine = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault()?.Trim();

        return new UnprocessableException(
            "source_download_failed",
            string.IsNullOrWhiteSpace(lastLine)
                ? "yt-dlp không tải được video."
                : $"yt-dlp không tải được video: {Truncate(lastLine, 500)}");
    }

    private static void ReadMetadata(string stdout, SourceVideo video)
    {
        var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(l => l.TrimStart().StartsWith('{'));

        if (line is null) return;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            if (root.TryGetProperty("title", out var title))
            {
                video.Title = Truncate(title.GetString() ?? string.Empty, 500);
            }

            if (root.TryGetProperty("duration", out var duration)
                && duration.ValueKind == JsonValueKind.Number
                && duration.TryGetDecimal(out var seconds))
            {
                video.DurationSec = Math.Round(seconds, 2);
            }
        }
        catch (JsonException)
        {
            // Metadata chỉ để hiển thị; thiếu nó không chặn việc phiên âm.
        }
    }

    /// <summary>Dấu kết câu, kèm ngoặc kép/ngoặc đóng dính ngay sau dấu.</summary>
    private static readonly Regex SentenceEnd =
        new(@"[.!?…][""'”’)\]]*$", RegexOptions.Compiled);

    /// <summary>Tách câu trong text ASR khi nhà cung cấp không trả mốc thời gian từng từ.</summary>
    private static readonly Regex SentenceBreak =
        new(@"(?<=[.!?…][""'”’)\]]*)\s+", RegexOptions.Compiled);

    /// <summary>Viết tắt hay gặp trong hội thoại vi/en — dấu chấm ở đây không kết câu.</summary>
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr.", "mrs.", "ms.", "dr.", "prof.", "sr.", "jr.", "st.", "vs.", "etc.",
        "e.g.", "i.e.", "ts.", "ths.", "pgs.", "gs.", "ks.", "tp.", "q."
    };

    internal static async Task<AsrTranscript> TranscribeSourceAsync(
        IAudioProcessor audio, ITimedAsrClient asr, string wavPath, decimal duration,
        int timeoutSeconds, CancellationToken ct)
    {
        const int window = 120;
        if (duration <= window)
        {
            var mp3 = Path.Combine(Path.GetDirectoryName(wavPath)!, "recognition.mp3");
            await audio.ConvertToMp3Async(wavPath, mp3, ct, timeoutSeconds);
            return await asr.TranscribeFileAsync(mp3, ct);
        }

        // Reuse one WAV in this job's temporary directory. Bound ASR memory and avoid MP3 padding.
        var clip = Path.Combine(Path.GetDirectoryName(wavPath)!, "recognition.wav");
        var segments = new List<AsrSegment>();
        var words = new List<AsrWord>();
        var texts = new List<string>();
        var completeWords = true;
        var model = "";
        duration = Math.Round(duration, 3);
        for (decimal start = 0; start < duration; start += window)
        {
            ct.ThrowIfCancellationRequested();
            var end = Math.Min(start + window, duration);
            await audio.CutAsync(wavPath, clip, start, end, ct);
            var part = await asr.TranscribeFileAsync(clip, ct);
            model = part.Model;
            if (!part.Segments.Any(s => !string.IsNullOrWhiteSpace(s.Text)))
            {
                if (string.IsNullOrWhiteSpace(part.Text)) continue;
                throw new UnprocessableException("source_timed_transcript_missing",
                    $"ASR không trả mốc thời gian cho đoạn {start}–{end} giây.");
            }

            texts.Add(part.Text.Trim());
            decimal Offset(decimal time) => Math.Clamp(start + time, start, end);
            foreach (var s in part.Segments)
                segments.Add(new AsrSegment(Offset(s.StartSec), Offset(s.EndSec), s.Text));

            // BuildSegments prefers words. A partial word list would silently drop entire clips.
            if (part.Words is not { Count: > 0 }) completeWords = false;
            else if (completeWords)
                foreach (var w in part.Words)
                    words.Add(new AsrWord(Offset(w.StartSec), Offset(w.EndSec), w.Text));
        }
        return new AsrTranscript(string.Join(" ", texts), model, segments, completeWords ? words : null);
    }

    internal static List<SourceSegment> BuildSegments(AsrTranscript transcript, decimal duration)
    {
        if (duration <= 0)
        {
            throw new UnprocessableException(
                "source_duration_invalid", "Âm thanh tải về không có thời lượng hợp lệ.");
        }

        var asrSegments = new List<SourceSegment>();

        foreach (var item in transcript.Segments.OrderBy(s => s.StartSec).ThenBy(s => s.EndSec))
        {
            var start = Math.Round(Math.Max(0, item.StartSec), 3);
            var end = Math.Round(Math.Min(item.EndSec, duration), 3);

            if (string.IsNullOrWhiteSpace(item.Text)) continue;
            if (end <= start)
            {
                throw new UnprocessableException(
                    "source_timestamp_invalid", "ASR trả về segment có mốc thời gian không hợp lệ.");
            }

            if (asrSegments.Count > 0 && start < asrSegments[^1].EndSec)
            {
                throw new UnprocessableException(
                    "source_segments_overlap", "ASR trả về các segment bị chồng thời gian.");
            }

            if (asrSegments.Count == 15000)
            {
                throw new UnprocessableException(
                    "source_segments_too_many", "ASR trả về quá 15000 segment cho một video.");
            }

            asrSegments.Add(new SourceSegment
            {
                Position = asrSegments.Count + 1,
                StartSec = start,
                EndSec = end,
                Text = item.Text.Trim()
            });
        }

        if (asrSegments.Count == 0)
        {
            throw new UnprocessableException(
                "source_timed_transcript_missing",
                "ASR không trả về segment có timestamp; không thể gán toàn bộ video thành một câu.");
        }

        var words = transcript.Words ?? [];
        var segments = words.Count > 0 ? FromWords(words, duration) : [];
        if (segments.Count == 0) segments = FromAsrSegments(asrSegments);

        // Attach very short fragments only to nearby speech, never across a long silence.
        for (var i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (s.EndSec - s.StartSec >= 1) continue;
            var left = i > 0 && CanJoin(segments[i - 1], s) ? i - 1 : i;
            if (left == i && (i + 1 == segments.Count || !CanJoin(s, segments[i + 1]))) continue;
            segments[left].Text += " " + segments[left + 1].Text;
            segments[left].EndSec = segments[left + 1].EndSec;
            segments.RemoveAt(left + 1);
            i = left - 1;
        }
        for (var i = 0; i < segments.Count; i++) segments[i].Position = i + 1;
        return segments;

        static bool CanJoin(SourceSegment a, SourceSegment b) =>
            b.StartSec - a.EndSec < 0.5m && b.EndSec - a.StartSec <= MaxSegmentSeconds;
    }

    private const decimal MaxSegmentSeconds = 15m;

    /// <summary>
    /// Mỗi câu một segment. Mốc thời gian lấy từ mốc từng từ của ASR, nên câu có thể
    /// vắt qua nhiều segment ASR mà vẫn cắt đúng chỗ.
    /// </summary>
    private static List<SourceSegment> FromWords(IReadOnlyList<AsrWord> words, decimal duration)
    {
        var ordered = words
            .Select(word => new AsrWord(
                Math.Round(Math.Max(0, word.StartSec), 3),
                Math.Round(Math.Min(word.EndSec, duration), 3),
                word.Text.Trim()))
            .Where(word => word.Text.Length > 0 && word.EndSec > word.StartSec)
            .OrderBy(word => word.StartSec)
            .ThenBy(word => word.EndSec)
            .ToList();

        var segments = new List<SourceSegment>();
        var current = new List<AsrWord>();
        decimal previousEnd = 0;

        foreach (var word in ordered)
        {
            if (current.Count > 0)
            {
                var last = current[^1];
                var elapsed = last.EndSec - current[0].StartSec;
                var naturalBreak = word.StartSec - last.EndSec >= 0.4m ||
                    last.Text.EndsWith(',') || last.Text.EndsWith(';') || last.Text.EndsWith('，');
                if (word.EndSec - current[0].StartSec > MaxSegmentSeconds ||
                    (elapsed >= 10m && naturalBreak))
                    AddSentence();
            }
            current.Add(word);
            if (EndsSentence(word.Text)) AddSentence();
        }

        if (current.Count > 0) AddSentence();
        return segments;

        void AddSentence()
        {
            var start = Math.Max(current[0].StartSec, previousEnd);
            // An anomalously long single word has no internal timestamp to split on.
            var end = Math.Min(current[^1].EndSec, start + MaxSegmentSeconds);

            if (end <= start)
            {
                end = Math.Min(start + 0.001m, duration);
                if (end <= start)
                {
                    current.Clear();
                    return;
                }
            }

            segments.Add(new SourceSegment
            {
                Position = segments.Count + 1,
                StartSec = start,
                EndSec = end,
                Text = string.Join(" ", current.Select(word => word.Text))
            });
            previousEnd = end;
            current.Clear();
        }
    }

    /// <summary>
    /// Dự phòng khi ASR không trả mốc từng từ: tách text từng segment ASR theo dấu câu,
    /// chia thời lượng theo số ký tự. Mốc là ước lượng, Reviewer chỉnh lại nếu cần.
    /// </summary>
    private static List<SourceSegment> FromAsrSegments(IReadOnlyList<SourceSegment> asrSegments)
    {
        var segments = new List<SourceSegment>();
        var group = new List<SourceSegment>();

        foreach (var asrSegment in asrSegments)
        {
            if (group.Count > 0 && asrSegment.EndSec - group[0].StartSec > MaxSegmentSeconds)
                AddGroup();
            group.Add(asrSegment);
            var elapsed = group[^1].EndSec - group[0].StartSec;
            if (EndsSentence(group[^1].Text) || elapsed >= MaxSegmentSeconds)
                AddGroup();
        }

        if (group.Count > 0) AddGroup();
        return segments;

        void AddGroup()
        {
            var sentences = SplitSentences(string.Join(" ", group.Select(segment => segment.Text.Trim())));
            var totalChars = sentences.Sum(sentence => sentence.Length);
            var consumed = 0;
            var cursor = group[0].StartSec;

            for (var i = 0; i < sentences.Count; i++)
            {
                consumed += sentences[i].Length;
                var end = i == sentences.Count - 1
                    ? group[^1].EndSec
                    : Math.Round(
                        group[0].StartSec +
                        (group[^1].EndSec - group[0].StartSec) * consumed / totalChars, 3);

                if (end <= cursor) end = Math.Min(cursor + 0.001m, group[^1].EndSec);
                if (end <= cursor) continue;

                if (end - cursor > MaxSegmentSeconds)
                {
                    // Without word timestamps, estimate boundaries within this sentence only.
                    var tokens = sentences[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var step = (end - cursor) / tokens.Length;
                    var estimated = tokens.Select((text, index) => new AsrWord(
                        cursor + index * step, cursor + (index + 1) * step, text)).ToList();
                    segments.AddRange(FromWords(estimated, end));
                    cursor = end;
                    continue;
                }

                segments.Add(new SourceSegment
                {
                    Position = segments.Count + 1,
                    StartSec = cursor,
                    EndSec = end,
                    Text = sentences[i]
                });
                cursor = end;
            }

            group.Clear();
        }
    }

    private static List<string> SplitSentences(string text)
    {
        var parts = SentenceBreak.Split(text)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .ToList();

        // "Mr. Smith" bị regex cắt sau "Mr." — gộp lại khi từ cuối là viết tắt.
        for (var i = parts.Count - 2; i >= 0; i--)
        {
            var lastWord = parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (lastWord is null || !IsAbbreviation(lastWord)) continue;

            parts[i] = parts[i] + " " + parts[i + 1];
            parts.RemoveAt(i + 1);
        }

        return parts;
    }

    private static bool EndsSentence(string text) =>
        SentenceEnd.IsMatch(text) && !IsAbbreviation(text);

    private static bool IsAbbreviation(string text)
    {
        var word = text.Trim().TrimEnd('"', '\'', '”', '’', ')', ']', '}');
        return word.EndsWith('.') && Abbreviations.Contains(word);
    }

    private async Task SetTaskVideoStatusAsync(
        long sourceVideoId, TaskVideoStatus status, CancellationToken ct)
    {
        var rows = await db.TaskVideos
            .Where(tv => tv.SourceVideoId == sourceVideoId &&
                         tv.Status != TaskVideoStatus.Reassigned &&
                         tv.Status != TaskVideoStatus.Cancelled)
            .ToListAsync(ct);
        foreach (var row in rows) row.Status = status;
    }

    private async Task<SourceVideo> LoadClaimedAsync(
        long sourceVideoId, long reviewerId, SourceVideoReviewStage stage, CancellationToken ct)
    {
        var video = await db.SourceVideos
            .FirstOrDefaultAsync(v => v.SourceVideoId == sourceVideoId, ct)
            ?? throw new NotFoundException(
                "source_video_not_found", $"Không tìm thấy video nguồn #{sourceVideoId}.");

        var expectedStatus = stage switch
        {
            SourceVideoReviewStage.Transcript => SourceVideoStatus.TranscriptInReview,
            SourceVideoReviewStage.Labels => SourceVideoStatus.LabelInReview,
            SourceVideoReviewStage.Combined => SourceVideoStatus.CombinedInReview,
            _ => throw new UnprocessableException("source_review_stage_invalid", "Bước duyệt không hợp lệ.")
        };

        if (video.Status != expectedStatus)
        {
            throw new ConflictException(
                "source_video_not_in_review",
                $"Video không ở trạng thái đang duyệt bước {stage}.");
        }

        if (video.ClaimedBy != reviewerId)
        {
            throw new ConflictException(
                "source_video_not_claimed",
                "Bạn không giữ video này hoặc video đã được giao cho Reviewer khác.");
        }

        var taskVideo = await db.TaskVideos
            .AsNoTracking()
            .Where(tv => tv.SourceVideoId == sourceVideoId &&
                         tv.Status == TaskVideoStatus.InReview &&
                         tv.Task.TaskType == TaskType.Video &&
                         tv.Task.Status != WorkTaskStatus.Cancelled)
            .Select(tv => new
            {
                tv.TranscriptReviewerUserId,
                tv.LabelsReviewerUserId
            })
            .FirstOrDefaultAsync(ct);
        if (taskVideo is null ||
            taskVideo.TranscriptReviewerUserId != reviewerId ||
            taskVideo.LabelsReviewerUserId != reviewerId)
            throw new ForbiddenException(
                "video_task_not_assigned", "Cả hai bước của video phải được giao cho bạn.");

        return video;
    }

    private async Task<SourceVideo> LoadClaimedForProgressAsync(
        long sourceVideoId, long reviewerId, SourceVideoReviewStage requestedStage, CancellationToken ct)
    {
        var status = await db.SourceVideos.AsNoTracking()
            .Where(video => video.SourceVideoId == sourceVideoId)
            .Select(video => (SourceVideoStatus?)video.Status)
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException(
                "source_video_not_found", $"Không tìm thấy video nguồn #{sourceVideoId}.");

        var stage = status == SourceVideoStatus.CombinedInReview
            ? SourceVideoReviewStage.Combined
            : requestedStage;
        return await LoadClaimedAsync(sourceVideoId, reviewerId, stage, ct);
    }

    private async Task<SourceVideo> LoadClaimedForLabelsOrCombinedAsync(
        long sourceVideoId, long reviewerId, CancellationToken ct)
    {
        var status = await db.SourceVideos.AsNoTracking()
            .Where(video => video.SourceVideoId == sourceVideoId)
            .Select(video => (SourceVideoStatus?)video.Status)
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException(
                "source_video_not_found", $"Không tìm thấy video nguồn #{sourceVideoId}.");

        var stage = status == SourceVideoStatus.CombinedInReview
            ? SourceVideoReviewStage.Combined
            : SourceVideoReviewStage.Labels;
        return await LoadClaimedAsync(sourceVideoId, reviewerId, stage, ct);
    }

    private async Task<SourceVideoDto> ToDtoAsync(
        SourceVideo video, CancellationToken ct)
    {
        var rawSegments = await db.SourceSegments.AsNoTracking()
            .Where(s => s.SourceVideoId == video.SourceVideoId)
            .OrderBy(s => s.Position)
            .ToListAsync(ct);

        var segments = rawSegments
            .Select(s => new SourceSegmentDto(
                s.SourceSegmentId, s.Position, s.StartSec, s.EndSec, s.Text, s.Language, s.TaggedText,
                s.TranscriptReviewedBy, s.LabelsReviewedBy, s.LabelSuggestionSource, s.LabelNeedsReview,
                AlignmentItem.Deserialize(s.Alignment)))
            .ToList();

        string? audioUrl = null;
        DateTimeOffset? expiresAt = null;

        if (video.AudioKey is not null)
        {
            try
            {
                (audioUrl, expiresAt) = await storage.GetDownloadUrlAsync(video.AudioKey, ct);
            }
            catch (Exception ex)
            {
                // Kho lưu trữ trục trặc thì vẫn trả transcript để Reviewer đọc;
                // chỉ mất nút nghe. Lỗi này không nên làm hỏng cả trang.
                logger.LogWarning(
                    ex, "Không tạo được link nghe cho video #{SourceVideoId}.", video.SourceVideoId);
            }
        }

        return new SourceVideoDto(
            video.SourceVideoId,
            video.YoutubeUrl,
            video.Title,
            video.DurationSec,
            video.Status,
            video.ErrorMessage,
            video.Attempts,
            audioUrl,
            expiresAt,
            video.Transcript,
            segments,
            video.SubmittedBy,
            video.CreatedAt,
            video.ApprovedAt,
            video.TranscriptAssignedTo,
            video.LabelsAssignedTo,
            video.TranscriptReviewedBy,
            video.TranscriptReviewedAt,
            video.LabelsReviewedBy,
            video.LabelsReviewedAt,
            SourceCorpusRules.FindUncoveredGaps(segments),
            video.QualityChecklistVersion,
            DeserializeChecklist(video.QualityChecklistResults));
    }

    private static string? SerializeAlignment(IReadOnlyList<AlignmentItem>? alignment)
    {
        if (alignment is null || alignment.Count == 0) return null;
        return JsonSerializer.Serialize(alignment);
    }

    private static bool SameAlignment(string? stored, IReadOnlyList<AlignmentItem> requested) =>
        (AlignmentItem.Deserialize(stored) ?? []).SequenceEqual(requested);

    private static IReadOnlyDictionary<string, bool?>? DeserializeChecklist(string? value)
    {
        if (value is null) return null;
        try { return JsonSerializer.Deserialize<Dictionary<string, bool?>>(value); }
        catch (JsonException) { return null; }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Tiến trình vừa tự thoát — không cần làm gì.
        }
    }

    private static void TryDelete(DirectoryInfo directory)
    {
        try
        {
            directory.Delete(recursive: true);
        }
        catch (IOException)
        {
            // File tạm bị giữ bởi tiến trình khác thì để hệ điều hành dọn.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}
