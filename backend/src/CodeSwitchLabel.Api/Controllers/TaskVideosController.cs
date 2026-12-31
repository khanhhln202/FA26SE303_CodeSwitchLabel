using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/tasks/{id:long}/videos")]
[Authorize]
[Tags(ApiTags.Tasks)]
public class TaskVideosController(CodeSwitchLabelDbContext db, TimeProvider clock) : ControllerBase
{
    /// <summary>Xem các video đã gắn với task video.</summary>
    /// <remarks>
    /// Reviewer chỉ thấy video được giao cho mình trong task. Task Manager chỉ xem được task do mình phụ trách.
    ///
    /// Đọc danh sách trong ngữ cảnh task hiện tại. Cùng một nhiệm vụ, hai Reviewer được chia các video khác
    /// nhau có thể nhận hai danh sách khác nhau.
    /// </remarks>
    [HttpGet]
    [Authorize(Roles = "TaskManager,Admin,Reviewer")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskVideoDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<TaskVideoDto>>> Get(long id, CancellationToken ct)
    {
        var exists = await db.WorkTasks.AsNoTracking().AnyAsync(t => t.TaskId == id, ct);
        if (!exists) return NotFound();

        if (User.IsInRole("Reviewer"))
        {
            var reviewerId = User.GetUserId();
            var assigned = await db.TaskVideos.AsNoTracking().AnyAsync(tv =>
                tv.TaskId == id &&
                tv.Task.TaskType == TaskType.Video &&
                tv.Task.Status != WorkTaskStatus.Cancelled &&
                tv.Status != TaskVideoStatus.Reassigned &&
                tv.Status != TaskVideoStatus.Cancelled &&
                tv.TranscriptReviewerUserId == reviewerId &&
                tv.LabelsReviewerUserId == reviewerId, ct);
            if (!assigned)
                throw new ForbiddenException("task_not_assigned", $"Task Video #{id} không được giao cho bạn.");
            return Ok(await LoadTaskVideosAsync(id, reviewerId, ct));
        }

        if (User.IsInRole("TaskManager") && !await ManagerOwnsTask(id, ct))
            throw new ForbiddenException("task_not_owned", "Bạn không phụ trách nhiệm vụ video này.");
        return Ok(await LoadTaskVideosAsync(id, null, ct));
    }

    /// <summary>Gán mỗi video cho một Reviewer chịu trách nhiệm cả transcript và nhãn.</summary>
    /// <remarks>
    /// Task Manager chỉ cập nhật được task do mình phụ trách và chỉ thêm được video đủ điều kiện trong kho của mình. Tiến độ task chỉ tính video đã hoàn tất cả hai bước.
    ///
    /// Đọc danh sách hiện hành trước khi thay đổi. Kiểm tra từng video và người được giao sau khi lưu để phát
    /// hiện mục bị bỏ sót.
    /// </remarks>
    [HttpPut]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskVideoDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<IReadOnlyList<TaskVideoDto>>> Set(
        long id, [FromBody] SetTaskVideosRequest request, CancellationToken ct)
    {
        if (request.Videos.Any(v => v == null))
            throw new UnprocessableException("video_invalid", "Danh sách video có phần tử trống.");
        var duplicate = request.Videos.GroupBy(v => v.SourceVideoId).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new UnprocessableException("video_duplicate", $"Video #{duplicate.Key} bị chọn nhiều lần.");

        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var task = await db.WorkTasks
            .FromSqlInterpolated($"SELECT * FROM task WHERE task_id = {id} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (task is null) return NotFound();
        if (task.TaskType != TaskType.Video)
            throw new UnprocessableException("task_not_video", "Task này không phải task Video.");
        var managerId = User.IsInRole("TaskManager") ? User.GetUserId() : (long?)null;
        if (managerId.HasValue && !await ManagerOwnsTask(id, ct))
            throw new ForbiddenException("task_not_owned", "Bạn không phụ trách nhiệm vụ video này.");
        var now = clock.GetUtcNow();
        var requested = request.Videos.ToDictionary(v => v.SourceVideoId);
        var current = await db.TaskVideos
            .Where(tv => tv.TaskId == id && tv.Status != TaskVideoStatus.Reassigned &&
                tv.Status != TaskVideoStatus.Cancelled)
            .ToListAsync(ct);
        var currentById = current.ToDictionary(tv => tv.SourceVideoId);
        var completedNotIncluded = current.Count(tv =>
            tv.Status == TaskVideoStatus.Reviewed && !requested.ContainsKey(tv.SourceVideoId));
        var targetQty = request.Videos.Count + completedNotIncluded;
        if (targetQty is < 1 or > CreateTaskRequest.MaxVideos)
            throw new UnprocessableException(
                "video_task_size_invalid", "Nhiệm vụ duyệt video phải gồm từ 1 đến 1000 video.");

        // Lock in ID order even when two managers submit overlapping selections in different orders.
        var videoIds = requested.Keys.Union(currentById.Keys).ToArray();
        var locked = await db.SourceVideos.FromSqlInterpolated(
            $"SELECT * FROM source_video WHERE source_video_id = ANY({videoIds}) ORDER BY source_video_id FOR UPDATE")
            .ToDictionaryAsync(v => v.SourceVideoId, ct);
        var busy = await db.TaskVideos.Where(tv => videoIds.Contains(tv.SourceVideoId) &&
                tv.TaskId != id && tv.Status != TaskVideoStatus.Reviewed &&
                tv.Status != TaskVideoStatus.Reassigned && tv.Status != TaskVideoStatus.Cancelled)
            .Select(tv => tv.SourceVideoId).ToHashSetAsync(ct);
        var available = managerId.HasValue
            ? await TaskRepository.AssignableWarehouseVideos(db, managerId)
                .Where(v => videoIds.Contains(v.SourceVideoId)).Select(v => v.SourceVideoId).ToHashSetAsync(ct)
            : null;
        var selectedReviewers = request.Videos
            .SelectMany(v => new[] { v.ReviewerUserId, v.TranscriptReviewerUserId, v.LabelsReviewerUserId })
            .OfType<long>().Distinct().ToArray();
        var reviewers = await db.AppUsers.Where(u => selectedReviewers.Contains(u.UserId) &&
            u.Email != AiReviewer.Email && u.Status == UserStatus.Active && u.Role.RoleName == RoleName.Reviewer)
            .Select(u => u.UserId).ToHashSetAsync(ct);

        foreach (var item in request.Videos)
        {
            var reviewerIds = new[] { item.ReviewerUserId, item.TranscriptReviewerUserId, item.LabelsReviewerUserId }
                .Where(userId => userId.HasValue)
                .Select(userId => userId!.Value)
                .Distinct()
                .ToArray();
            if (reviewerIds.Length > 1)
                throw new UnprocessableException(
                    "video_single_reviewer_required",
                    $"Video #{item.SourceVideoId} phải giao cùng một Reviewer cho cả hai bước.");

            var reviewerId = reviewerIds.FirstOrDefault();
            var hasReviewer = reviewerIds.Length > 0;
            if (hasReviewer && !reviewers.Contains(reviewerId))
                throw new UnprocessableException("reviewer_invalid", "Reviewer không tồn tại, không hoạt động hoặc sai vai.");

            if (!locked.TryGetValue(item.SourceVideoId, out var video))
                throw new UnprocessableException("video_not_found", $"Không tìm thấy video #{item.SourceVideoId}.");
            if (busy.Contains(item.SourceVideoId))
                throw new UnprocessableException("video_already_assigned", $"Video #{item.SourceVideoId} đã thuộc task Video đang hoạt động.");

            var existing = currentById.GetValueOrDefault(item.SourceVideoId);
            if (existing is null && (video.Status != SourceVideoStatus.ReadyForTranscriptReview ||
                (available != null && !available.Contains(item.SourceVideoId))))
                throw new UnprocessableException("video_stage_unavailable", $"Video #{item.SourceVideoId} không khả dụng cho nhiệm vụ này.");
            if (video.ClaimedBy is not null &&
                (video.TranscriptAssignedTo != (hasReviewer ? reviewerId : null) ||
                 video.LabelsAssignedTo != (hasReviewer ? reviewerId : null)))
                throw new ConflictException("source_video_claim_active", $"Video #{item.SourceVideoId} đang được Reviewer giữ.");

            if (existing?.Status == TaskVideoStatus.Reviewed)
                continue;

            if (hasReviewer)
            {
                video.TranscriptAssignedTo = reviewerId;
                video.LabelsAssignedTo = reviewerId;
            }
            else
            {
                if (existing is not null && video.TranscriptAssignedTo == existing.TranscriptReviewerUserId)
                    video.TranscriptAssignedTo = null;
                if (existing is not null && video.LabelsAssignedTo == existing.LabelsReviewerUserId)
                    video.LabelsAssignedTo = null;
            }
            video.UpdatedAt = now;
            if (existing is null)
                db.TaskVideos.Add(new TaskVideo
                {
                    TaskId = id,
                    SourceVideoId = item.SourceVideoId,
                    TranscriptReviewerUserId = hasReviewer ? reviewerId : null,
                    LabelsReviewerUserId = hasReviewer ? reviewerId : null,
                    Status = TaskVideoStatus.Queued,
                    IncludedAt = now
                });
            else
            {
                existing.TranscriptReviewerUserId = hasReviewer ? reviewerId : null;
                existing.LabelsReviewerUserId = hasReviewer ? reviewerId : null;
            }
        }

        foreach (var row in current.Where(tv => !requested.ContainsKey(tv.SourceVideoId) &&
                     tv.Status != TaskVideoStatus.Reviewed))
        {
            var video = locked[row.SourceVideoId];
            if (video.ClaimedBy is not null)
                throw new ConflictException("source_video_claim_active", $"Video #{row.SourceVideoId} đang được Reviewer giữ.");

            row.Status = TaskVideoStatus.Reassigned;
            if (video.TranscriptAssignedTo == row.TranscriptReviewerUserId) video.TranscriptAssignedTo = null;
            if (video.LabelsAssignedTo == row.LabelsReviewerUserId) video.LabelsAssignedTo = null;
        }

        var status = current.Count(tv => tv.Status == TaskVideoStatus.Reviewed) >= targetQty
            ? WorkTaskStatus.Completed
            : WorkTaskStatus.InProgress;
        await db.SaveChangesAsync(ct);
        await db.WorkTasks.Where(t => t.TaskId == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(t => t.TargetQty, targetQty).SetProperty(t => t.Status, status), ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Ok(await LoadTaskVideosAsync(id, null, ct));
    }

    private Task<bool> ManagerOwnsTask(long taskId, CancellationToken ct)
    {
        var managerId = User.GetUserId();
        return db.WorkTasks.AnyAsync(t => t.TaskId == taskId && (t.WaveId.HasValue
            ? t.Wave!.AssignedTo == managerId : t.CreatedBy == managerId || t.AssignedManagerId == managerId), ct);
    }

    private Task<List<TaskVideoDto>> LoadTaskVideosAsync(long taskId, long? reviewerId, CancellationToken ct)
    {
        var query = db.TaskVideos.AsNoTracking().Where(tv => tv.TaskId == taskId);
        if (reviewerId.HasValue)
            query = query.Where(tv =>
                tv.TranscriptReviewerUserId == reviewerId.Value &&
                tv.LabelsReviewerUserId == reviewerId.Value);

        return query
            .Include(tv => tv.Video)
            .Include(tv => tv.TranscriptReviewer)
            .Include(tv => tv.LabelsReviewer)
            .OrderBy(tv => tv.IncludedAt)
            .Select(tv => new TaskVideoDto(
                tv.SourceVideoId, tv.Video.YoutubeUrl, tv.Video.Title, tv.Status,
                tv.TranscriptReviewerUserId,
                tv.TranscriptReviewer != null ? tv.TranscriptReviewer.FullName : null,
                tv.IncludedAt,
                tv.TranscriptReviewerUserId,
                tv.TranscriptReviewer != null ? tv.TranscriptReviewer.FullName : null,
                tv.LabelsReviewerUserId,
                tv.LabelsReviewer != null ? tv.LabelsReviewer.FullName : null,
                (int)(tv.Video.DurationSec ?? 0),
                tv.Video.Segments.Count,
                tv.Video.Segments.Count(s => s.TranscriptReviewedBy != null),
                tv.Video.Segments.Count(s => s.LabelsReviewedBy != null)))
            .ToListAsync(ct);
    }
}
