using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Reviews;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodeSwitchLabel.Services.Implementations;

internal static class TaskMapper
{
    /// <param name="doneOverride">
    /// Contribution tính ngay khi gửi; ghi âm và task duyệt vẫn tính theo việc đã hoàn tất.
    /// </param>
    public static TaskProgressDto ProgressOf(
        this TaskRow r, DateTimeOffset now, int? doneOverride = null,
        int? submittedOverride = null, int? targetOverride = null)
    {
        var done = doneOverride ?? r.Done;
        var target = targetOverride ?? r.TargetQty;

        return new(r.TaskType switch
            {
                TaskType.Review when r.RecordingTaskId == null && r.ContributionTaskId == null => "bản ghi",
                TaskType.Video => "video",
                _ => "cặp câu"
            },
            target,
            done,
            submittedOverride ?? r.Started,
            r.UsableItems,
            r.TotalItems,
            TaskStateMachine.Percent(done, target),
            r.Deadline.HasValue ? Math.Round((r.Deadline.Value - now).TotalHours, 1) : null,
            r.Deadline.HasValue && r.Deadline.Value < now && TaskStateMachine.AcceptsWork(r.Status))
        {
            SubmittedPairs = r.TaskType == TaskType.Recording ? submittedOverride ?? r.SubmittedPairs : null
        };
    }

    // Tính toán khả năng xoá của task (đã gỡ khỏi đợt + chưa có dữ liệu nộp thật)
    public static (bool CanDelete, string? Reason) EvaluateCanDelete(this TaskRow r)
    {
        if (r.WaveId.HasValue)
            return (false, $"Nhiệm vụ đang nằm trong đợt \"{r.WaveName ?? ("#" + r.WaveId)}\". Hãy gỡ khỏi đợt trước khi xoá.");

        if (r.Status == WorkTaskStatus.Completed)
            return (false, "Nhiệm vụ đã hoàn thành, không xoá được.");

        if (r.Started > 0)
            return (false, "Nhiệm vụ đã có dữ liệu nộp/duyệt. Dùng chức năng Huỷ để giữ dấu vết.");

        return (true, null);
    }

    public static TaskListItemDto ToListItem(this TaskRow r, DateTimeOffset now)
    {
        var (canDelete, reason) = r.EvaluateCanDelete();
        return new(r.TaskId,
            r.WaveId,
            r.WaveName,
            r.TaskType,
            r.Domain,
            r.Description,
            r.Status,
            [.. r.Assignees.Select(a => new TaskAssigneeDto(a.UserId, a.FullName, a.TargetQty, a.Done, a.Failed))],
            r.Deadline,
            r.CreatedAt,
            r.ProgressOf(now),
            canDelete,
            reason,
            r.StartDate,
            r.ManagerId,
            r.ManagerName,
            r.BatchId,
            r.BatchName,
            r.Reviewers?.Select(a => new TaskAssigneeDto(a.UserId, a.FullName, a.TargetQty, a.Done, a.Failed)).ToList(),
            r.RecordingTaskId, r.ContributionTaskId, r.ParentTaskId, r.ChildKind, r.Stage);
    }

    public static string RecordingPreview(this TaskRecording i) =>
        $"{i.Recording.SentenceVariant} · {i.Recording.Status} · {i.Recording.DurationSec:0.##} giây";

    // Speaker thấy task của chính mình nên không cần thời điểm tạo.
    // Tiến độ đếm cặp câu đã THU ĐỦ, không đợi duyệt: gửi xong hai bản là cộng 1.
    //
    // task có thể giao cho nhiều người, nên trả CẢ HAI bộ số:
    //   MyDone   — việc của riêng người đang xem (để biết mình còn bao nhiêu)
    //   TeamDone — việc của cả nhóm (để biết cả đợt còn bao nhiêu)
    // Chỉ trả một bộ thì hoặc người đó tưởng mình làm cả nhiệm vụ, hoặc tưởng nhóm
    // mình không làm gì cả.
    public static SpeakerActiveTaskDto ToSpeakerActiveTask(
        this TaskRow r, DateTimeOffset now, int mySubmitted, int myTargetQty, int teamSubmitted) =>
        new(r.TaskId,
            r.Domain,
            r.Description,
            r.Description,
            r.WaveName,
            r.TaskType,
            r.Status,
            r.Deadline,
            // Cả 'done' lẫn 'submitted' đều phải là của riêng người xem. Trước đây chỉ đè
            // 'done', nên task có ba người nhận thì cả ba cùng thấy tổng số bản ghi của nhóm
            // nằm trong myProgress — ai cũng tưởng mình nộp bằng đó.
            //
            // V12: chỉ tiêu của riêng người nhận nằm ở task_assignment.target_qty, không
            // còn lấy chỉ tiêu của cả nhóm cho myProgress.
            r.ProgressOf(now, mySubmitted, mySubmitted, myTargetQty),
            r.ProgressOf(now, teamSubmitted, teamSubmitted),
            [.. r.Assignees.Select(a => new TaskAssigneeDto(a.UserId, a.FullName, a.TargetQty, a.Done, a.Failed))],r.ParentTaskId,r.ChildKind,r.Stage);
}

public class TaskService(
    ITaskRepository tasks,
    IWaveRepository waves,
    ITaskProgressTracker tracker,
    IDomainService domains,
    ISystemConfigService config,
    TimeProvider clock,
    CoordinationService? coordination = null,
    SharedQuery<int, TaskManagerOverviewDto>? overviews = null) : ITaskService
{
    // Múi giờ Việt Nam (UTC+7 / Asia/Ho_Chi_Minh) thống nhất với database

    public async Task<TaskDetailDto> CreateAsync(
        CreateTaskRequest request, long createdById, bool isAdmin = false, CancellationToken ct = default, bool includeItems = true)
    {
        // Keep task, assignments, and selected recording pairs atomic. The repository
        // locks candidate script rows until commit so another create cannot pick them.
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        if (request.CreateWaveFromTaskName && (request.TaskType != TaskType.Contribution || request.WaveId.HasValue ||
            string.IsNullOrWhiteSpace(request.Domain) || Clean(request.Description) is not { Length: >= 1 and <= 255 }))
            throw new UnprocessableException("task_wave_input_invalid", "Cần tên nhiệm vụ từ 1 đến 255 ký tự và chủ đề để tạo đợt đóng góp.");
        if (request.CreateWaveFromTaskName && !isAdmin)
            request = request with { ManagerId = createdById };
        if (request.CreateWaveFromTaskName && !request.ManagerId.HasValue)
            throw new UnprocessableException("manager_required", "Chọn Task Manager phụ trách đợt đóng góp.");
        if (request.WarehouseWaveOnly && (request.TaskType != TaskType.Recording || !request.WaveId.HasValue ||
            request.FreePoolOnly || request.BatchId.HasValue || request.SourceContributionTaskId.HasValue))
            throw new UnprocessableException("task_wave_source_required", "Chọn một đợt nguồn cho nhiệm vụ ghi âm.");

        var videoAssignments = request.VideoAssignments;
        if (videoAssignments is not null &&
            (request.TaskType != TaskType.Video || videoAssignments.Count is < 1 or > CreateTaskRequest.MaxVideos ||
             videoAssignments.Any(a => a is null || a.SourceVideoId <= 0 || a.ReviewerUserId <= 0) ||
             videoAssignments.Select(a => a.SourceVideoId).Distinct().Count() != videoAssignments.Count ||
             request.VideoIds is not null || request.ExcludedVideoIds is not null ||
             request.AssigneeUserIds is not null ||
             (request.TargetQty.HasValue && request.TargetQty != videoAssignments.Count)))
            throw new UnprocessableException("video_assignments_invalid", "Chọn từ 1 đến 1000 video khác nhau và một Reviewer cho mỗi video.");

        var reviewerByVideo = videoAssignments?.ToDictionary(a => a.SourceVideoId, a => a.ReviewerUserId);
        var videoIds = reviewerByVideo?.Keys.ToList() ?? request.VideoIds?.Distinct().ToList() ?? [];
        if (request.WarehouseVideoOnly && (request.TaskType != TaskType.Video || videoIds.Count == 0 ||
            (request.TargetQty.HasValue && request.TargetQty.Value != videoIds.Count)))
            throw new UnprocessableException("warehouse_video_selection_required", "Chọn video cụ thể từ kho video.");
        var excludedVideoIds = request.ExcludedVideoIds?.Distinct().ToList() ?? [];
        if (request.TaskType != TaskType.Video && excludedVideoIds.Count > 0)
            throw new UnprocessableException("video_exclusions_only_for_video_task", "Chỉ task Video mới dùng được excludedVideoIds.");
        if (request.TaskType == TaskType.Video && videoIds.Intersect(excludedVideoIds).Any())
            throw new UnprocessableException("video_selection_conflict", "Không thể vừa chọn vừa loại cùng một video.");

        if (request.TaskType == TaskType.Video && videoIds.Count == 0 && !request.TargetQty.HasValue)
            throw new UnprocessableException("target_required", "Phải chọn ít nhất 1 video hoặc đặt chỉ tiêu.");
        if (request.TaskType != TaskType.Video && !request.TargetQty.HasValue)
            throw new UnprocessableException("target_required", "Phải đặt chỉ tiêu.");

        var targetQty = request.TaskType == TaskType.Video && videoIds.Count > 0
            ? request.TargetQty ?? videoIds.Count
            : request.TargetQty!.Value;
        if (request.RecordingTaskId.HasValue && request.ContributionTaskId.HasValue)
            throw new UnprocessableException("review_source_ambiguous", "Task Review chỉ được ghép với một task nguồn.");
        var sourceTaskId = request.RecordingTaskId ?? request.ContributionTaskId;
        WorkTask? sourceTask = null;
        if (sourceTaskId.HasValue)
        {
            if (request.TaskType != TaskType.Review)
                throw new UnprocessableException("review_source_task_type_invalid", "Chỉ task Review mới được ghép với task nguồn.");

            sourceTask = await tasks.GetForUpdateAsync(sourceTaskId.Value, ct)
                ?? throw new NotFoundException("source_task_not_found", $"Không tìm thấy task nguồn #{sourceTaskId}.");
            var expectedSourceType = request.RecordingTaskId.HasValue ? TaskType.Recording : TaskType.Contribution;
            if (sourceTask.TaskType != expectedSourceType)
                throw new UnprocessableException("review_source_task_type_mismatch", "Loại task nguồn không khớp.");
            if (request.RecordingTaskId.HasValue && targetQty == 2L * sourceTask.TargetQty)
                targetQty = sourceTask.TargetQty;
            if (sourceTask.WaveId != request.WaveId)
                throw new UnprocessableException("review_source_wave_mismatch", "Task Review và task nguồn phải cùng đợt.");
            if (!isAdmin && !sourceTask.WaveId.HasValue &&
                sourceTask.CreatedBy != createdById && sourceTask.AssignedManagerId != createdById)
                throw new ForbiddenException("source_task_not_owned", "Bạn không được ghép task Review với task nguồn của người khác.");
        }
        if (request.TaskType == TaskType.Video && targetQty is < 1 or > CreateTaskRequest.MaxVideos)
        {
            throw new UnprocessableException(
                "video_task_size_invalid",
                "Nhiệm vụ duyệt video phải gồm từ 1 đến 1000 video.");
        }
        var deadline = ToUtcFuture(request.Deadline!.Value, now);
        if (request.StartDate.HasValue && request.StartDate.Value > VietnamTime.Today(deadline))
            throw new UnprocessableException("task_dates_invalid", "Ngày bắt đầu task phải trước hoặc bằng hạn hoàn thành.");

        if (request.ManagerId.HasValue)
        {
            var manager = await tasks.GetUserWithRoleAsync(request.ManagerId.Value, ct);
            if (manager is null || manager.Status != UserStatus.Active || manager.Role.RoleName != RoleName.TaskManager)
                throw new UnprocessableException("manager_invalid", "Task Manager không tồn tại, không hoạt động hoặc sai vai.");
        }

        // phân công thành viên ngay lúc tạo (tùy chọn)
        List<long> assigneeUserIds = (reviewerByVideo?.Values.AsEnumerable() ?? request.AssigneeUserIds)?.Distinct().ToList() ?? [];
        int[]? assignmentQuotas = null;

        if (assigneeUserIds.Count > 0)
        {
            foreach (var userId in assigneeUserIds)
            {
                await EnsureEligibleAssigneeAsync(userId, request.TaskType!.Value, ct);
            }

            var perReviewerRecordingQuota = request.RecordingTaskId.HasValue;
            var rounds = perReviewerRecordingQuota ? await RoundsRequiredAsync(ct) : 0;
            var minimumReviewers = MinimumRecordingReviewers(rounds);
            if (perReviewerRecordingQuota && assigneeUserIds.Count < minimumReviewers)
                throw new UnprocessableException(
                    "recording_review_requires_reviewers_for_each_round",
                    $"Task duyệt recording cần ít nhất {minimumReviewers} Reviewer để xử lý đủ số lượt duyệt.");
            if (!perReviewerRecordingQuota && targetQty < assigneeUserIds.Count)
            {
                throw new UnprocessableException(
                    "target_less_than_assignees",
                    $"Chỉ tiêu {targetQty} nhỏ hơn số người nhận ({assigneeUserIds.Count}). Mỗi người nhận cần ít nhất 1 mục.");
            }

            assignmentQuotas = perReviewerRecordingQuota
                ? ReviewShares(targetQty, assigneeUserIds.Count, ReviewRules.MajorityOf(rounds))
                : reviewerByVideo is not null
                    ? assigneeUserIds.Select(id => reviewerByVideo.Values.Count(reviewerId => reviewerId == id)).ToArray()
                    : SplitQuota(targetQty, assigneeUserIds.Count);
        }

        // waveId null = task độc lập (C1): bỏ qua mọi kiểm tra chiến dịch.
        // Trigger phân quyền creator RETURN NEW ngay khi NEW.wave_id IS NULL.
        var requestedDomain = request.Domain is null
            ? null
            : await domains.ResolveActiveAsync(request.Domain, ct);

        Wave? wave = null;
        if (request.WaveId.HasValue)
        {
            var waveId = request.WaveId.Value;

            wave = await (request.WarehouseWaveOnly ? waves.GetForUpdateAsync(waveId, ct) : waves.GetAsync(waveId, ct))
                ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");

            if (request.WarehouseWaveOnly && wave.AssignedTo.HasValue &&
                request.ManagerId.HasValue && request.ManagerId != wave.AssignedTo)
                throw new UnprocessableException("wave_manager_mismatch", "Chọn quản lý đang phụ trách đợt nguồn. Có thể giao đợt trong kho câu.");
            if (!isAdmin && wave.AssignedTo != createdById)
            {
                throw new ForbiddenException(
                    "wave_not_assigned_to_manager",
                    wave.AssignedTo is null
                        ? $"Chiến dịch #{waveId} chưa được giao cho Task Manager nào nên chưa nhận task. Nhờ Admin giao chiến dịch trước."
                        : $"Chiến dịch #{waveId} đang giao cho người khác — bạn chỉ tạo được task trong chiến dịch của mình.");
            }

            // bỏ luật "đợt đã đóng thì không nhận thêm task". Trước đây đợt `Completed`
            // nghĩa là đã chốt kết quả; giờ nó chỉ có nghĩa là mọi task đã xong, và gắn task mới
            // vào thì đợt tự quay lại `InProgress`. Chặn ở đây sẽ thành vòng luẩn quanh: đợt xong
            // → không gắn được → không bao giờ mở lại được nữa.

            var domain = requestedDomain ?? wave.Domain;

            // Nhiệm vụ phải cùng chủ đề với chiến dịch
            if (domain != wave.Domain)
            {
                throw new UnprocessableException(
                    "task_domain_mismatch_wave",
                    $"Chủ đề nhiệm vụ ({domain}) không khớp với chủ đề của chiến dịch #{waveId} ({wave.Domain}).");
            }

        }

        string? batchDomain = null;
        if (request.BatchId.HasValue)
        {
            if (request.TaskType != TaskType.Recording)
                throw new UnprocessableException("batch_only_for_recording", "Chỉ task Ghi âm mới lấy câu từ đợt nhập.");
            var (batch, bDomain) = await tasks.GetImportBatchWithDomainAsync(request.BatchId.Value, ct);
            if (batch is null)
                throw new NotFoundException("batch_not_found", $"Không tìm thấy đợt #{request.BatchId.Value}.");
            if (!string.IsNullOrWhiteSpace(requestedDomain) &&
                !requestedDomain.Equals(bDomain, StringComparison.OrdinalIgnoreCase))
                throw new UnprocessableException(
                    "task_domain_mismatch_batch",
                    $"Chủ đề nhiệm vụ ({requestedDomain}) không khớp chủ đề của đợt nhập #{request.BatchId.Value} ({bDomain}).");
            batchDomain = bDomain;
        }

        string? sourceContribDomain = null;
        if (request.SourceContributionTaskId.HasValue)
        {
            if (request.TaskType != TaskType.Recording)
                throw new UnprocessableException("source_pool_only_for_recording", "Chỉ task Ghi âm mới lấy câu từ kho đóng góp theo task.");
            if (request.BatchId.HasValue || request.FreePoolOnly)
                throw new UnprocessableException("conflicting_script_sources", "Chỉ chọn một nguồn câu cho task Ghi âm.");
            var contribTask = await tasks.GetForUpdateAsync(request.SourceContributionTaskId.Value, ct)
                ?? throw new NotFoundException("task_not_found", $"Không tìm thấy task đóng góp #{request.SourceContributionTaskId.Value}.");
            if (contribTask.TaskType != TaskType.Contribution)
                throw new UnprocessableException("source_task_not_contribution", $"Task #{contribTask.TaskId} không phải task đóng góp.");
            if (!string.IsNullOrWhiteSpace(requestedDomain) &&
                !requestedDomain.Equals(contribTask.Domain, StringComparison.OrdinalIgnoreCase))
                throw new UnprocessableException(
                    "task_domain_mismatch_contribution_pool",
                    $"Chủ đề nhiệm vụ ({requestedDomain}) không khớp chủ đề của task đóng góp #{contribTask.TaskId} ({contribTask.Domain}).");
            if (!isAdmin && contribTask.CreatedBy != createdById && contribTask.AssignedManagerId != createdById)
                throw new ForbiddenException("contribution_pool_forbidden", "Bạn không phụ trách kho đóng góp này.");
            sourceContribDomain = contribTask.Domain;
        }
        else if (request.FreePoolOnly && request.BatchId.HasValue)
        {
            throw new UnprocessableException("conflicting_script_sources", "Chỉ chọn một nguồn câu cho task Ghi âm.");
        }

        // Không gửi domain cũng phải kiểm tra active: không tạo task mới trên chủ đề đã xóa.
        var taskDomain = requestedDomain
            ?? (batchDomain is not null ? await domains.ResolveActiveAsync(batchDomain, ct) : null)
            ?? (sourceContribDomain is not null ? await domains.ResolveActiveAsync(sourceContribDomain, ct) : null)
            ?? await domains.ResolveActiveAsync(wave?.Domain ?? "ItTechnology", ct);
        if (sourceTask is not null && sourceTask.Domain != taskDomain)
            throw new UnprocessableException("review_source_domain_mismatch", "Task Review và task nguồn phải cùng chủ đề.");

        // Task thu âm: lấy danh sách câu RIÊNG cho từng Speaker. Hai Speaker được nhận
        // cùng một câu, nên kho câu ít hơn chỉ tiêu vẫn tạo task — mỗi người chỉ nhận
        // tối đa số câu mình còn thu được.
        List<List<string>>? recordingScriptsByUser = null;
        List<string> recordingBufferScripts = [];
        List<string>? unassignedRecordingScripts = null;
        if (request.TaskType == TaskType.Recording)
        {
            var selected = request.ScriptIds?
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList() ?? [];

            if (request.WarehouseWaveOnly)
            {
                var found = await tasks.GetWarehouseWaveScriptIdsAsync(wave!.WaveId, taskDomain, targetQty,
                    selected.Count > 0 ? [.. selected] : null, ct);
                if (found.Count < targetQty || (selected.Count > 0 && found.Count != selected.Count))
                    throw new UnprocessableException("wave_insufficient_scripts",
                        $"Đợt chỉ có {found.Count} câu phù hợp với lựa chọn hiện tại. Vui lòng tải lại đợt.");
                var ordered = selected.Count > 0 ? selected : found;
                var activeScripts = ordered.Take(targetQty).ToList();
                recordingBufferScripts = ordered.Skip(targetQty).ToList();
                if (assigneeUserIds.Count > 0)
                    recordingScriptsByUser = SplitScripts(activeScripts, assignmentQuotas!);
                else
                    unassignedRecordingScripts = activeScripts;
            }
            else if (selected.Count > 0)
            {
                // Chọn từ kho Admin: chỉ nhận câu đã duyệt nội dung, đúng chủ đề task.
                var found = await tasks.GetAvailableSelectedScriptIdsAsync(
                    selected, taskDomain, request.WaveId, request.BatchId,
                    request.SourceContributionTaskId, request.FreePoolOnly, ct);

                var invalid = selected.Where(id => !found.Contains(id)).Take(10).ToList();
                if (invalid.Count > 0)
                {
                    throw new UnprocessableException(
                        "scripts_not_recordable",
                        $"Có câu không còn khả dụng hoặc không thuộc nguồn đã chọn: {string.Join(", ", invalid)}.");
                }

                // Chia phần đủ quota cho Speaker; câu dư được giữ làm dự phòng và chỉ
                // mở khi câu đang làm bị loại khỏi task.
                if (selected.Count < targetQty)
                    throw new UnprocessableException("scripts_insufficient", "Số câu đã chọn ít hơn chỉ tiêu thu âm.");

                var activeScripts = selected.Take(targetQty).ToList();
                recordingBufferScripts = selected.Skip(targetQty).ToList();
                if (assigneeUserIds.Count > 0)
                    recordingScriptsByUser = SplitScripts(activeScripts, assignmentQuotas!);
                else
                    unassignedRecordingScripts = activeScripts;
            }
            else if (request.BatchId.HasValue)
            {
                var batchScripts = await tasks.GetAvailableScriptIdsInBatchAsync(request.BatchId.Value, targetQty, ct);
                if (batchScripts.Count < targetQty)
                    throw new UnprocessableException(
                        "batch_insufficient_scripts",
                        $"Đợt nhập chỉ còn {batchScripts.Count} câu sẵn sàng (cần {targetQty}).");
                if (assigneeUserIds.Count > 0)
                    recordingScriptsByUser = SplitScripts(batchScripts, assignmentQuotas!);
                else
                    unassignedRecordingScripts = batchScripts;
            }
            else if (request.SourceContributionTaskId.HasValue)
            {
                var poolScripts = await tasks.GetAvailableScriptIdsInContributionTaskAsync(
                    request.SourceContributionTaskId.Value, taskDomain, targetQty, ct);
                if (poolScripts.Count < targetQty)
                    throw new UnprocessableException(
                        "task_pool_insufficient_scripts",
                        $"Kho đóng góp của task #{request.SourceContributionTaskId.Value} chỉ còn {poolScripts.Count} câu sẵn sàng (cần {targetQty}).");
                if (assigneeUserIds.Count > 0)
                    recordingScriptsByUser = SplitScripts(poolScripts, assignmentQuotas!);
                else
                    unassignedRecordingScripts = poolScripts;
            }
            else if (request.FreePoolOnly)
            {
                var freeScripts = await tasks.GetAvailableScriptIdsInFreeDomainPoolAsync(taskDomain, targetQty, ct);
                if (freeScripts.Count < targetQty)
                    throw new UnprocessableException(
                        "free_pool_insufficient_scripts",
                        $"Kho tự do chủ đề {taskDomain} chỉ còn {freeScripts.Count} câu sẵn sàng (cần {targetQty}).");
                if (assigneeUserIds.Count > 0)
                    recordingScriptsByUser = SplitScripts(freeScripts, assignmentQuotas!);
                else
                    unassignedRecordingScripts = freeScripts;
            }
            else if (assigneeUserIds.Count > 0)
            {
                recordingScriptsByUser = [];
                foreach (var userId in assigneeUserIds)
                {
                    recordingScriptsByUser.Add(await tasks.GetRecordableScriptIdsByDomainAsync(
                        taskDomain, userId, targetQty, ct));
                }
            }
        }

        List<SourceVideo>? assignableVideos = null;
        if (request.TaskType == TaskType.Video && videoIds.Count > 0)
        {
            assignableVideos = await tasks.GetAssignableVideosByIdsAsync(videoIds, ct,
                warehouseOnly: request.WarehouseVideoOnly || (reviewerByVideo is not null && !isAdmin),
                managerId: isAdmin ? null : createdById);
            if (reviewerByVideo is not null && assignableVideos.Any(v =>
                v.ClaimedBy != null || v.TranscriptAssignedTo != null || v.LabelsAssignedTo != null))
                throw new ConflictException("video_already_assigned", "Video đang được Reviewer khác xử lý.");

            if (assignableVideos.Count != videoIds.Count)
                throw new UnprocessableException("videos_not_assignable", "Có video không tồn tại, chưa sẵn sàng duyệt, hoặc đang thuộc task khác.");
        }

        if (request.TaskType == TaskType.Video && targetQty > videoIds.Count)
        {
            var autoFilledVideos = await tasks.GetAssignableVideosForAutoFillAsync(
                targetQty - videoIds.Count, [.. videoIds, .. excludedVideoIds], ct);
            assignableVideos = [.. assignableVideos ?? [], .. autoFilledVideos];
        }

        if (request.TaskType == TaskType.Video &&
            (assignableVideos?.Count ?? videoIds.Count) != targetQty)
        {
            throw new UnprocessableException(
                "video_task_insufficient_videos",
                $"Task duyệt video cần đủ {targetQty} video sẵn sàng; số video tìm được không đủ.");
        }

        if (request.CreateWaveFromTaskName)
        {
            wave = new Wave
            {
                WaveName = Clean(request.Description)!,
                Domain = taskDomain,
                CreatedBy = createdById,
                AssignedTo = request.ManagerId,
                Status = WaveStatus.Open,
                CreatedAt = now
            };
            waves.Add(wave);
            await waves.SaveChangesAsync(ct);
        }

        var task = new WorkTask
        {
            WaveId = wave?.WaveId,
            WarehouseWaveOnly = request.WarehouseWaveOnly,
            CreatedBy = createdById,
            AssignedManagerId = request.ManagerId,
            ImportBatchId = request.BatchId,
            RecordingTaskId = request.RecordingTaskId,
            ContributionTaskId = request.ContributionTaskId,
            TaskType = request.TaskType!.Value,
            Domain = taskDomain, // TEAM_007
            Description = Clean(request.Description),
            TargetQty = targetQty,
            StartDate = request.StartDate,
            Deadline = deadline,
            EnforceDeadline = request.EnforceDeadline,
            // còn ba trạng thái (InProgress/Completed/Cancelled). Task vừa tạo chưa
            // có việc gì nhưng KHÔNG còn trạng thái nháp nữa — chờ người nhận thì vẫn là
            // InProgress, và chỉ tiêu vẫn được đặt trước rồi thêm mục vào sau.
            Status = WorkTaskStatus.InProgress,
            CreatedAt = now
        };

        tasks.Add(task);
        await SaveTasksAsync(ct);

        if (assignableVideos is { Count: > 0 })
        {
            if (reviewerByVideo is not null)
            {
                foreach (var video in assignableVideos)
                {
                    var reviewerId = reviewerByVideo[video.SourceVideoId];
                    video.TranscriptAssignedTo = reviewerId;
                    video.LabelsAssignedTo = reviewerId;
                    video.UpdatedAt = now;
                }
            }

            tasks.AddTaskVideos(assignableVideos.Select(v => new TaskVideo
            {
                TaskId = task.TaskId,
                SourceVideoId = v.SourceVideoId,
                TranscriptReviewerUserId = reviewerByVideo?.GetValueOrDefault(v.SourceVideoId),
                LabelsReviewerUserId = reviewerByVideo?.GetValueOrDefault(v.SourceVideoId),
                Status = TaskVideoStatus.Queued,
                IncludedAt = now
            }));
            await SaveTasksAsync(ct);
        }

        // tạo phân công cùng lúc với task
        if (assigneeUserIds.Count > 0)
        {
            var scriptItems = new List<TaskScript>();

            for (var i = 0; i < assigneeUserIds.Count; i++)
            {
                var userId = assigneeUserIds[i];

                // Cộng ticks để thứ tự chọn được giữ nguyên khi đọc lại (ORDER BY assigned_at).
                tasks.AddAssignment(new TaskAssignment
                {
                    TaskId = task.TaskId,
                    UserId = userId,
                    AssignedAt = now.AddTicks(i),
                    AssignmentStatus = AssignmentStatus.Active,
                    TargetQty = assignmentQuotas![i]
                });

                // Recording: mỗi người nhận các câu CHÍNH HỌ chưa thu, tối đa quota.
                // Danh sách của hai Speaker có thể trùng nhau — đó là chủ ý.
                if (recordingScriptsByUser is not null)
                {
                    var scripts = recordingScriptsByUser[i];
                    for (var j = 0; j < assignmentQuotas[i] && j < scripts.Count; j++)
                    {
                        scriptItems.Add(new TaskScript
                        {
                            TaskId = task.TaskId,
                            ScriptId = scripts[j],
                            AssigneeUserId = userId,
                            Status = TaskScriptStatus.Pending,
                            IncludedAt = now
                        });
                    }
                }
            }

            scriptItems.AddRange(recordingBufferScripts.Select(scriptId => new TaskScript
            {
                TaskId = task.TaskId,
                ScriptId = scriptId,
                Status = TaskScriptStatus.Buffer,
                IncludedAt = now
            }));

            if (scriptItems.Count > 0) tasks.AddScriptItems(scriptItems);

            await SaveTasksAsync(ct);
        }
        else if (unassignedRecordingScripts is { Count: > 0 } || recordingBufferScripts.Count > 0)
        {
            tasks.AddScriptItems(
                (unassignedRecordingScripts ?? []).Select(scriptId => new TaskScript
                {
                    TaskId = task.TaskId,
                    ScriptId = scriptId,
                    Status = TaskScriptStatus.Pending,
                    IncludedAt = now
                }).Concat(recordingBufferScripts.Select(scriptId => new TaskScript
                {
                    TaskId = task.TaskId,
                    ScriptId = scriptId,
                    Status = TaskScriptStatus.Buffer,
                    IncludedAt = now
                })));
            await SaveTasksAsync(ct);
        }

        // đợt vừa nhận nhiệm vụ đầu tiên thì phải rời Open.
        if (wave is not null) await waves.RefreshStatusAsync(wave.WaveId, ct);

        var detail = await LoadDetailAsync(task.TaskId, ct, includeItems);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return detail;
    }

    /// <summary>Gắn task vào chiến dịch (attach/move), hoặc gỡ ra (detach) khi waveId = null.</summary>
    public async Task<TaskDetailDto> AttachAsync(
        long taskId, long? waveId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await LoadEditableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        // đợt cũ cũng phải được tính lại — rút task ra khỏi đợt xong thì đợt có
        // thể hết nhiệm vụ (về lại Open) hoặc mọi task còn lại đều xong (về Completed).
        var previousWaveId = task.WaveId;
        if (task.WarehouseWaveOnly && waveId != previousWaveId)
            throw new UnprocessableException("task_wave_source_required", "Nhiệm vụ ghi âm phải giữ đợt nguồn đã chọn.");

        if (waveId.HasValue)
        {
            var wave = await waves.GetAsync(waveId.Value, ct)
                ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");

            if (callerId.HasValue && !isAdmin && wave.AssignedTo != callerId.Value)
            {
                throw new ForbiddenException(
                    "task_not_owned",
                    $"Chiến dịch #{waveId} không giao cho bạn nên không gắn task vào được.");
            }

            // bỏ luật chặn nhận thêm task vào đợt đã đóng — xem ở CreateAsync.

            // Nhiệm vụ phải cùng chủ đề với chiến dịch
            if (task.Domain != wave.Domain)
            {
                throw new UnprocessableException(
                    "task_domain_mismatch_wave",
                    $"Chủ đề nhiệm vụ ({task.Domain}) không khớp với chủ đề của chiến dịch #{waveId.Value} ({wave.Domain}).");
            }

        }

        task.WaveId = waveId;
        await SaveTasksAsync(ct);

        if (waveId.HasValue) await waves.RefreshStatusAsync(waveId.Value, ct);
        if (previousWaveId.HasValue && previousWaveId != waveId)
        {
            await waves.RefreshStatusAsync(previousWaveId.Value, ct);
        }

        if (transaction is not null) await transaction.CommitAsync(ct);

        return await LoadDetailAsync(taskId, ct, includeItems);
    }

    /// <summary>Xoá vĩnh viễn task khỏi chiến dịch. Không chặn task đã hoàn thành hoặc đã có việc.</summary>
    /// <remarks>
    /// Lượt giao, mục công việc, hàng đợi và liên kết task_recording xoá theo task (ON DELETE CASCADE).
    /// Bản ghi thu âm và lượt duyệt ở lại, task_id chuyển NULL (ON DELETE SET NULL).
    /// </remarks>
    public async Task DeleteFromWaveAsync(
        long waveId, long taskId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await tasks.GetForUpdateAsync(taskId, ct) ?? throw NotFound(taskId);

        if (task.WaveId != waveId)
        {
            throw new NotFoundException(
                "task_not_found", $"Task #{taskId} không thuộc chiến dịch #{waveId}.");
        }

        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        tasks.RemoveTask(task);
        await SaveTasksAsync(ct);
        await waves.RefreshStatusAsync(waveId, ct);

        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task<PagedResult<TaskListItemDto>> SearchAsync(
        TaskSearchRequest request, long? callerId = null, bool isAdmin = false, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var overdue = request.Overdue;

        // Speaker/Reviewer nhận task và Task Manager quản lý phải không còn nhìn task đã quá hạn.
        // Admin vẫn xem được để gia hạn hoặc xử lý. explicit overdue=true vẫn ưu tiên cho luồng quản trị.
        if (callerId.HasValue && !isAdmin && overdue is null && !request.IncludeOverdue)
            overdue = false;

        // Truyền request.Domain xuống repository
        var (rows, total) = await tasks.SearchAsync(
            request.TaskType, request.Status, request.AssigneeId, request.Domain, overdue,
            now, request.Page, request.PageSize, request.ToSort<TaskSortField>(),
            callerId, isAdmin, ct, request.ManagerId);

        return new PagedResult<TaskListItemDto>(
            [.. rows.Select(r => r.ToListItem(now))], request.Page, request.PageSize, total);
    }

    public async Task<TaskDetailDto> GetAsync(
        long taskId, long? callerId = null, bool isAdmin = false, CancellationToken ct = default)
    {
        var task = await tasks.GetForUpdateAsync(taskId, ct) ?? throw NotFound(taskId);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);
        return await LoadDetailAsync(taskId, ct);
    }

    /// <summary>
    /// Lấy task thu âm duy nhất của chiến dịch; chưa có thì tạo với chỉ tiêu riêng trong request.
    /// Idempotent: gọi lại không tạo task thứ hai. <paramref name="autoFill"/> tự lấp các cặp câu
    /// đã duyệt nội dung cho tới khi đủ chỉ tiêu hoặc hết câu phù hợp.
    /// </summary>
    public async Task<TaskDetailDto> GetOrCreateRecordingTaskAsync(
        long waveId, CreateRecordingTaskRequest request, bool autoFill, long callerId, bool isAdmin,
        CancellationToken ct = default)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);

        // Khoá dòng wave để hai request đồng thời không tạo hai task.
        var wave = await waves.GetForUpdateAsync(waveId, ct)
            ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");

        if (!isAdmin && wave.AssignedTo != callerId)
        {
            throw new ForbiddenException(
                "wave_not_owned",
                $"Chiến dịch #{waveId} đang giao cho người khác — bạn chỉ tạo được task trong chiến dịch của mình.");
        }

        var task = await tasks.GetRecordingTaskForWaveAsync(waveId, ct);
        var now = clock.GetUtcNow();

        if (task is null)
        {
            if (request.TargetQty is not > 0)
                throw new UnprocessableException("target_required", "Phải đặt chỉ tiêu task lớn hơn 0.");
            if (request.StartDate is null || request.Deadline is null)
                throw new UnprocessableException("task_dates_required", "Phải đặt ngày bắt đầu và hạn hoàn thành cho task.");

            var deadline = ToUtcFuture(request.Deadline.Value, now);
            if (request.StartDate.Value > VietnamTime.Today(deadline))
                throw new UnprocessableException("task_dates_invalid", "Ngày bắt đầu task phải trước hoặc bằng hạn hoàn thành.");

            task = new WorkTask
            {
                WaveId = waveId,
                CreatedBy = callerId,
                TaskType = TaskType.Recording,
                Domain = wave.Domain,
                Description = wave.WaveName,
                TargetQty = request.TargetQty.Value,
                StartDate = request.StartDate.Value,
                ImportedQty = wave.ImportedQty,
                Deadline = deadline,
                Status = WorkTaskStatus.InProgress,
                CreatedAt = now
            };

            tasks.Add(task);
            await SaveTasksAsync(ct);
            await waves.RefreshStatusAsync(waveId, ct);
        }

        var taskId = task.TaskId;
        if (task.ImportedQty != wave.ImportedQty)
        {
            task.ImportedQty = wave.ImportedQty;
            await SaveTasksAsync(ct);
        }

        if (autoFill && task.Status == WorkTaskStatus.InProgress)
        {
            var row = await tasks.GetRowAsync(taskId, ct);
            var totalItems = row?.TotalItems ?? 0;

            // AddItemsAsync chỉ nhận tối đa 1000 mục/lần (AutoFillCriteria.Count).
            while (totalItems < task.TargetQty)
            {
                var count = Math.Min(1000, task.TargetQty - totalItems);
                var added = await AddItemsAsync(
                    taskId,
                    new AddTaskItemsRequest
                    {
                        AutoFill = new AutoFillCriteria { Count = count, Domain = wave.Domain }
                    },
                    ct, callerId, isAdmin);

                if (added.Added <= 0) break;
                totalItems += added.Added;
            }
        }

        if (transaction is not null) await transaction.CommitAsync(ct);

        return await LoadDetailAsync(taskId, ct);
    }

    public async Task<RecordingStage> ScheduleAsync(long id, RecordingSchedule? schedule, long callerId,
        bool isAdmin, CancellationToken ct)
    {
        await using var tx = schedule == null ? null : await tasks.BeginTransactionAsync(ct);
        var task = schedule is null
            ? await tasks.GetSnapshotAsync(id, ct) ?? throw NotFound(id)
            : await LoadEditableAsync(id, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);
        if (task.TaskType != TaskType.Recording || task.ParentTaskId!=null)
            throw new UnprocessableException("recording_task_required", "Chỉ đặt lịch cho nhiệm vụ ghi âm.");
        var now = clock.GetUtcNow();
        if (schedule is not null)
        {
            if (schedule.ReserveUntil.HasValue || task.CoordinationStage != null)
            {
                var oldRetake = task.RetakeUntil;
                var oldReview = task.FinalReviewUntil;
                var oldReserve = task.ReserveUntil;
                CoordinationRules.SetRecording(task, schedule, now);
                if (coordination != null)
                {
                    await coordination.AllowLateReview(id, ct);
                    await coordination.ExtendChildren(task, oldRetake, oldReview, oldReserve, ct);
                }
                await tasks.SaveChangesAsync(ct);
                if (tx is not null) await tx.CommitAsync(ct);
                return CurrentStage(task, now);
            }
            var ends = new[] { schedule.RecordingUntil, schedule.ReviewUntil, schedule.RetakeUntil, schedule.FinalReviewUntil };
            // PostgreSQL timestamps store whole microseconds.
            for (var i = 0; i < ends.Length; i++)
                ends[i] = ends[i].ToUniversalTime().AddTicks(-(ends[i].Ticks % TimeSpan.TicksPerMicrosecond));
            var previous = new[] { task.RecordingUntil, task.ReviewUntil, task.RetakeUntil, task.FinalReviewUntil };
            for (var i = 0; i < ends.Length; i++)
            {
                if ((i > 0 && ends[i] <= ends[i - 1]) ||
                    (ends[i] != previous[i] && (ends[i] <= now || previous[i] <= now || ends[i] < previous[i])) ||
                    (i == 0 && task.StartDate is { } start &&
                     ends[i] <= VietnamTime.StartOfDay(start)))
                    throw new UnprocessableException("invalid_stage_deadline",
                        "Các hạn phải tăng dần. Chỉ được gia hạn giai đoạn chưa kết thúc.");
            }
            task.RecordingUntil = ends[0].ToUniversalTime();
            task.ReviewUntil = ends[1].ToUniversalTime();
            task.RetakeUntil = ends[2].ToUniversalTime();
            task.FinalReviewUntil = ends[3].ToUniversalTime();
            task.Deadline = task.FinalReviewUntil;
            await tasks.SaveChangesAsync(ct);
            await tracker.RefreshStatusAsync(id, ct);
        }
        if (tx is not null) await tx.CommitAsync(ct);
        return CurrentStage(task, now);
    }

    internal static RecordingStage CurrentStage(WorkTask task, DateTimeOffset now)
    {
        var plan = task.RecordingUntil is null ? null : new RecordingSchedule(task.RecordingUntil.Value,
            task.ReviewUntil!.Value, task.RetakeUntil!.Value, task.FinalReviewUntil!.Value, task.ReserveUntil, task.Version);
        var stage = plan is null ? "Unscheduled" : task.StartDate > VietnamTime.Today(now) ? "Scheduled"
            : task.CoordinationStage ?? (now < plan.RecordingUntil ? "Recording" : now < plan.ReviewUntil ? "Review"
            : now < plan.RetakeUntil ? "Retake" : now < plan.FinalReviewUntil ? "FinalReview" : "Closed");
        return new(task.TaskId, task.Status == WorkTaskStatus.Cancelled ? "Cancelled" : stage, plan);
    }

    public async Task<TaskDetailDto> UpdateAsync(
        long taskId, UpdateTaskRequest request, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await LoadEditableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        if ((task.ParentTaskId != null || task.CoordinationStage != null) &&
            (request.TargetQty.HasValue || request.Status.HasValue || request.Deadline.HasValue ||
             request.EnforceDeadline.HasValue || request.StartDate.HasValue))
            throw new ConflictException("coordinated_task", "Dùng API điều phối để thay đổi lịch và tiến độ.");
        if (request.Description is not null) task.Description = Clean(request.Description);

        if (task.RecordingUntil.HasValue &&
            ((request.Deadline.HasValue && request.Deadline != task.FinalReviewUntil) ||
             (request.StartDate.HasValue && request.StartDate != task.StartDate)))
            throw new ConflictException("scheduled_task", "Hãy điều chỉnh hạn trong lịch ghi âm.");
        var updatedStartDate = request.StartDate ?? task.StartDate;
        var updatedDeadline = request.Deadline.HasValue
            ? ToUtcFuture(request.Deadline.Value, clock.GetUtcNow())
            : task.Deadline;
        if (updatedStartDate.HasValue && updatedDeadline.HasValue
            && updatedStartDate.Value > VietnamTime.Today(updatedDeadline.Value))
        {
            throw new UnprocessableException("task_dates_invalid", "Ngày bắt đầu task phải trước hoặc bằng hạn hoàn thành.");
        }

        if (request.StartDate.HasValue) task.StartDate = request.StartDate.Value;

        // Cập nhật chủ đề (nếu task đang gắn chiến dịch thì phải khớp chủ đề chiến dịch)
        if (request.Domain is not null)
        {
            // Chỉ giữ được chủ đề hiện tại nếu nó đã bị xóa mềm; đổi sang chủ đề khác phải còn hoạt động.
            var newDomain = await domains.ResolveActiveAsync(
                request.Domain, ct, allowInactiveCodes: [task.Domain]);
            if (task.WaveId.HasValue)
            {
                var wave = await waves.GetAsync(task.WaveId.Value, ct);
                if (wave is not null && wave.Domain != newDomain)
                {
                    throw new UnprocessableException(
                        "task_domain_mismatch_wave",
                        $"Chủ đề nhiệm vụ ({newDomain}) không khớp với chủ đề của chiến dịch #{task.WaveId.Value} ({wave.Domain}).");
                }
            }
            task.Domain = newDomain;
        }

        if (request.Deadline.HasValue)
        {
            task.Deadline = updatedDeadline;
        }

        if (request.EnforceDeadline.HasValue) task.EnforceDeadline = request.EnforceDeadline.Value;

        if (request.TargetQty.HasValue)
        {
            // trước đây nhánh này bỏ qua khi task còn ở trạng thái `Draft`
            // (chưa giao cho ai). `Draft` đã bị bỏ, nên điều kiện được hỏi lại đúng bằng nghĩa
            // cũ: CHƯA CÓ NGƯỜI NHẬN thì cứ đặt chỉ tiêu trước, thêm mục vào sau.
            var active = await tasks.GetOpenAssignmentsAsync(taskId, ct);
            if (active.Count > 0)
            {
                if (!IsRecordingReviewTask(task) && request.TargetQty.Value < active.Count)
                {
                    throw new UnprocessableException(
                        "target_below_assignee_count",
                        $"Chỉ tiêu {request.TargetQty.Value} nhỏ hơn {active.Count} người đang nhận task. " +
                        "Gỡ bớt người hoặc đặt chỉ tiêu ít nhất bằng số người nhận.");
                }

                var quotas = IsRecordingReviewTask(task)
                    ? await RecordingQuotasAsync(task, active.Select(a => a.UserId).ToArray(), ct, request.TargetQty.Value)
                    : SplitQuota(request.TargetQty.Value, active.Count);
                if (RequiresItemsToAssign(task))
                {
                    var (workable, blocked) = await CountWorkableAsync(task, active, null, ct);

                    // task duyệt trong đợt được nâng chỉ tiêu trước khi có bản ghi.
                    if (quotas.Max() > workable)
                    {
                        throw new UnprocessableException(
                            "target_exceeds_items",
                            DescribeShortfall(quotas.Max(), workable, blocked) + " Thêm mục hoặc hạ chỉ tiêu.");
                    }
                }

                // Đổi chỉ tiêu thì chia lại quota cho những người đang nhận, nếu không
                // tổng quota cũ sẽ lệch với target mới và Speaker thấy mục tiêu sai.
                await RecordQuotaReductionsAsync(task, active, (_, i) => quotas[i], ct);
                for (var i = 0; i < active.Count; i++) active[i].TargetQty = quotas[i];
            }

            task.TargetQty = request.TargetQty.Value;
        }

        await SaveTasksAsync(ct);

        if (request.TargetQty.HasValue && IsRecordingReviewTask(task)) await AllocatePairsAsync(taskId, ct);

        // Task Manager bấm tay đổi trạng thái. Giá trị này được giữ nguyên —
        // cố ý KHÔNG gọi tracker ở đây, vì tracker sẽ tính lại từ số liệu và ghi đè mất
        // lựa chọn của người ngay lập tức. Trạng thái bấm tay chỉ bị tính lại khi có việc
        // thật xảy ra sau đó (nộp bản ghi, duyệt, đổi chỉ tiêu...).
        if (request.Status.HasValue) await ApplyManualStatusAsync(task, request.Status.Value, ct);

        // Chỉ đổi CHỈ TIÊU mới là việc thật có ảnh hưởng tới trạng thái: nâng thì task
        // đang xong phải mở lại, hạ thì task có thể xong ngay.
        //
        // Trước TEAM_013, tracker chạy ở MỌI lần PATCH — nên chỉ sửa mô tả cũng làm trạng
        // thái Task Manager vừa bấm tay biến mất. Sửa tên, đổi hạn, đổi chủ đề đều không
        // đụng tới số liệu nên không có lý do gì để tính lại.
        if (!request.Status.HasValue && request.TargetQty.HasValue)
        {
            await tracker.RefreshStatusAsync(taskId, ct);
        }

        if (task.WaveId.HasValue) await waves.RefreshStatusAsync(task.WaveId.Value, ct);

        if (transaction is not null) await transaction.CommitAsync(ct);

        return await LoadDetailAsync(taskId, ct, includeItems);
    }

    /// <summary>
    /// dùng chung cho nút Huỷ và cho việc Task Manager chọn `Cancelled` tay,
    /// để hai đường không lệch nhau. Các mục giữ nguyên để còn dấu vết công việc; lượt giao
    /// đang hoạt động thì chuyển sang `cancelled` — task đã dừng thì giữ chỗ là vô nghĩa.
    /// </summary>
    private async Task ApplyManualStatusAsync(WorkTask task, WorkTaskStatus status, CancellationToken ct)
    {
        if (task.Status == status) return;

        task.Status = status;

        if (status == WorkTaskStatus.Cancelled)
        {
            if (task.TaskType == TaskType.Video && !await tasks.TryCancelVideoItemsAsync(task.TaskId, ct))
                throw new ConflictException("source_video_claim_active", "Video trong task đang được Reviewer giữ.");

            foreach (var assignment in await tasks.GetOpenAssignmentsAsync(task.TaskId, ct))
            {
                assignment.AssignmentStatus = AssignmentStatus.Cancelled;
            }
        }

        await SaveTasksAsync(ct);
    }

    public async Task<AddTaskItemsResult> AddItemsAsync(
        long taskId, AddTaskItemsRequest request, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await LoadMutableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);
        if(task.ParentTaskId!=null || task.CoordinationStage!=null)
            throw new ConflictException("coordinated_items","Dùng kho dự phòng hoặc giao lại qua nhiệm vụ gốc.");

        if (task.TaskType == TaskType.Contribution)
        {
            throw new UnprocessableException(
                "contribution_items_automatic",
                "Task đóng góp nhận câu từ tình nguyện viên, không thêm mục thủ công.");
        }

        if (request.Ids is null || request.Ids.Any(string.IsNullOrWhiteSpace))
            throw new UnprocessableException("invalid_item_id", "Mã mục trong danh sách ids không được để trống.");

        var hasIds = request.Ids.Count > 0;
        var hasAutoFill = request.AutoFill is not null;

        if (hasIds == hasAutoFill)
        {
            throw new UnprocessableException(
                "items_source_required",
                "Chọn đúng một cách: gửi danh sách ids, hoặc gửi điều kiện autoFill.");
        }

        // nhóm người nhận, không phải một người. Mọi luật "câu này thuộc về
        // người nhận task" giờ áp cho bất kỳ ai trong nhóm. Reviewer cũng có thể
        // được gán vào task thu âm để duyệt, nhưng không nhận mục câu.
        var assignees = await tasks.GetOpenAssignmentsAsync(taskId, ct);
        if (task.TaskType == TaskType.Recording)
            assignees = [.. assignees.Where(a => a.User?.Role?.RoleName == RoleName.Speaker)];
        var assigneeIds = assignees.Select(a => a.UserId).ToArray();

        var skipped = new List<SkippedItemDto>();
        var now = clock.GetUtcNow();
        List<string> accepted;

        if (task.TaskType == TaskType.Recording)
        {
            if (task.WarehouseWaveOnly)
            {
                if (!task.WaveId.HasValue)
                    throw new UnprocessableException("task_wave_source_required", "Nhiệm vụ ghi âm cần đợt nguồn.");
                var ids = hasIds ? request.Ids.Distinct().ToArray() : null;
                var count = ids?.Length ?? request.AutoFill!.Count;
                accepted = await tasks.GetWarehouseWaveScriptIdsAsync(
                    task.WaveId.Value, task.Domain, count, ids, ct, excludeTaskId: taskId);
                if (accepted.Count < count)
                    throw new UnprocessableException("wave_insufficient_scripts", "Đợt không còn đủ câu sẵn sàng để bổ sung.");
            }
            else if (hasIds)
            {
                accepted = await FilterScriptsAsync(
                    taskId, task.Domain, [.. request.Ids.Distinct()], skipped, ct);
            }
            else
            {
                accepted = [];
                var excludedIds = new HashSet<string>();
                var criteria = request.AutoFill!;
                var criteriaDomain = criteria.Domain is null
                    ? null
                    : await domains.ResolveActiveAsync(criteria.Domain, ct);

                if (criteriaDomain is not null && criteriaDomain != task.Domain)
                {
                    throw new UnprocessableException(
                        "auto_fill_domain_mismatch",
                        $"Chủ đề tự lấp ({criteriaDomain}) không khớp với chủ đề nhiệm vụ ({task.Domain}).");
                }

                while (accepted.Count < criteria.Count)
                {
                    var ids = await tasks.FindScriptCandidatesAsync(
                        taskId, assigneeIds, criteriaDomain ?? task.Domain,
                        criteria.Count - accepted.Count, [.. excludedIds], ct);
                    if (ids.Count == 0) break;

                    excludedIds.UnionWith(ids);
                    accepted.AddRange(await FilterScriptsAsync(
                        taskId, task.Domain, [.. ids], skipped, ct));
                }
            }

            var existingScripts = await tasks.GetScriptItemsTrackedAsync(taskId, ct);
            var activeCount = existingScripts.Count(ts =>
                ts.Status is not (TaskScriptStatus.Buffer or TaskScriptStatus.Rejected));
            var newItems = new List<TaskScript>(accepted.Count);
            foreach (var id in accepted)
            {
                newItems.Add(new TaskScript
                {
                    TaskId = taskId,
                    ScriptId = id,
                    Status = activeCount < task.TargetQty ? TaskScriptStatus.Pending : TaskScriptStatus.Buffer,
                    IncludedAt = now
                });
                if (activeCount < task.TargetQty) activeCount++;
            }
            tasks.AddScriptItems(newItems);
        }
        else
        {
            var roundsRequired = await RoundsRequiredAsync(ct);
            if (hasIds)
            {
                accepted = await FilterRecordingsAsync(
                    taskId, [.. request.Ids.Distinct()], assigneeIds, roundsRequired, skipped, ct);
            }
            else
            {
                accepted = [];
                var excludedIds = new HashSet<string>();
                var criteria = request.AutoFill!;
                while (accepted.Count < criteria.Count)
                {
                    var ids = await tasks.FindRecordingCandidatesAsync(
                        taskId, assigneeIds, criteria.SpeakerId,
                        criteria.Count - accepted.Count, roundsRequired, [.. excludedIds], ct);
                    if (ids.Count == 0) break;

                    excludedIds.UnionWith(ids);
                    accepted.AddRange(await FilterRecordingsAsync(
                        taskId, [.. ids], assigneeIds, roundsRequired, skipped, ct));
                }
            }

            tasks.AddRecordingItems(accepted.Select(id => new TaskRecording
            {
                TaskId = taskId,
                RecordingId = id,
                Status = TaskRecordingStatus.Queued,
                IncludedAt = now
            }));
        }

        await SaveTasksAsync(ct);

        if (IsRecordingReviewTask(task)) await AllocatePairsAsync(taskId, ct);

        // Mục mới phải nằm trong gói cố định của một Speaker, không để assignee null.
        // Task chưa có người nhận thì để nguyên — chưa ai có gói.
        if (task.TaskType == TaskType.Recording && assignees.Count > 0)
        {
            var fallbackQuota = Math.Max(0, task.TargetQty / assignees.Count);
            var quotas = assignees
                .Select(a => (a.UserId, Quota: a.TargetQty ?? fallbackQuota))
                .ToList();

            await RedistributeRecordingScriptsAsync(taskId, quotas, ct);
            await SaveTasksAsync(ct);
        }

        await tracker.RefreshStatusAsync(taskId, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return new AddTaskItemsResult(accepted.Count, skipped, await LoadDetailAsync(taskId, ct, includeItems));
    }

    public async Task<TaskDetailDto> RemoveItemAsync(
        long taskId, string itemId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await LoadMutableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);
        if(task.ParentTaskId!=null || task.CoordinationStage!=null)
            throw new ConflictException("coordinated_items","Dùng kho dự phòng hoặc giao lại qua nhiệm vụ gốc.");

        if (task.TaskType == TaskType.Contribution)
        {
            throw new UnprocessableException(
                "contribution_items_automatic",
                "Task đóng góp nhận câu từ tình nguyện viên, không gỡ mục thủ công.");
        }

        if (task.TaskType == TaskType.Recording)
        {
            // Mục câu giờ có khoá thay thế: một cặp câu có thể có nhiều dòng cho nhiều
            // Speaker. Client cũ gửi script_id thì lấy dòng đầu tiên như trước.
            var item = long.TryParse(itemId, out var taskScriptId)
                ? await tasks.GetScriptItemByIdAsync(taskId, taskScriptId, ct)
                : await tasks.GetScriptItemAsync(taskId, itemId, ct);
            if (item is null) throw ItemNotFound(taskId, itemId);

            if (item.Status is not (TaskScriptStatus.Pending or TaskScriptStatus.Buffer or TaskScriptStatus.Skipped))
            {
                throw ItemNotRemovable(item.ScriptId, item.Status.ToString());
            }

            // Mục vẫn Pending trong lúc bản ghi của nó chờ duyệt — nhìn trạng thái mục thôi chưa đủ.
            // Chỉ xét bản của đúng Speaker nhận mục này; bản của Speaker khác không giữ mục.
            if (await tasks.HasSubmittedRecordingAsync(item.ScriptId, item.AssigneeUserId, ct))
            {
                throw new ConflictException(
                    "task_item_not_removable",
                    $"Cặp câu {item.ScriptId} đã có bản ghi nộp và đang chờ duyệt, không gỡ được — gỡ đi là mất dấu công việc đã làm.");
            }

            if (item.Status is TaskScriptStatus.Pending or TaskScriptStatus.Skipped)
            {
                await EnsureRemovalKeepsTargetAsync(task, item.TaskScriptId.ToString(), ct);
                await tasks.PromoteBufferScriptAsync(taskId, item.AssigneeUserId, ct);
            }
            tasks.Remove(item);
        }
        else
        {
            var item = await tasks.GetRecordingItemAsync(taskId, itemId, ct)
                       ?? throw ItemNotFound(taskId, itemId);

            if (item.Status != TaskRecordingStatus.Queued)
            {
                throw ItemNotRemovable(itemId, item.Status.ToString());
            }

            await EnsureRemovalKeepsTargetAsync(task, itemId, ct);
            tasks.Remove(item);
        }

        await SaveTasksAsync(ct);
        if (IsRecordingReviewTask(task)) await AllocatePairsAsync(taskId, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return await LoadDetailAsync(taskId, ct, includeItems);
    }

    /// <summary>
    /// giao task cho NHIỀU người cùng lúc. Trước đây giao là ĐUỔI người cũ
    /// (chuyển lượt giao của họ sang Reassigned) — đúng khi mỗi task chỉ một người,
    /// nhưng sai ngay khi cho phép nhiều người. Giờ giao thêm, không đuổi ai.
    /// </summary>
    public async Task<TaskDetailDto> AssignAsync(
        long taskId, long[] userIds, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        var wanted = userIds.Distinct().ToArray();

        if (wanted.Length == 0)
        {
            throw new UnprocessableException("assignee_required", "Phải chọn ít nhất một người nhận.");
        }

        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await LoadMutableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        if (task.ReportRootTaskId != null)
            throw new ConflictException("report_assignments_required", "Dùng PUT assignments để chia lại các câu chưa duyệt.");
        if(task.ParentTaskId!=null) throw new ConflictException("child_assignment_fixed","Hãy giao lại qua nhiệm vụ gốc.");
        var current = await tasks.GetOpenAssignmentsAsync(taskId, ct);
        var already = current.Select(a => a.UserId).ToHashSet();
        var recordingReview = IsRecordingReviewTask(task);

        var toAdd = wanted.Where(id => !already.Contains(id)).ToArray();
        var finalCount = already.Union(wanted).Count();
        var minimumReviewers = recordingReview ? await GetMinimumRecordingReviewersAsync(ct) : 0;
        if (recordingReview && finalCount < minimumReviewers)
            throw new UnprocessableException(
                "recording_review_requires_reviewers_for_each_round",
                $"Task duyệt recording cần ít nhất {minimumReviewers} Reviewer để xử lý đủ số lượt duyệt.");

        if (toAdd.Length == 0)
        {
            // không có người mới để thêm → coi như thành công (no-op),
            // tránh ném ConflictException khi frontend gửi lại danh sách không đổi.
            await tracker.RefreshStatusAsync(taskId, ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return await LoadDetailAsync(taskId, ct, includeItems);
        }

        var fresh = new List<AppUser>(toAdd.Length);

        foreach (var userId in toAdd)
        {
            fresh.Add(await EnsureEligibleAssigneeAsync(userId, task.TaskType, ct));
        }

        if (!recordingReview && task.TargetQty < finalCount)
        {
            throw new UnprocessableException(
                "target_below_assignee_count",
                $"Task chỉ có {task.TargetQty} chỉ tiêu nhưng đang có {finalCount} người nhận. " +
                "Nâng chỉ tiêu trước khi giao thêm người.");
        }

        var quotas = recordingReview
            ? await RecordingQuotasAsync(task, current.Select(a => a.UserId).Concat(toAdd).ToArray(), ct)
            : SplitQuota(task.TargetQty, finalCount);
        if (RequiresItemsToAssign(task))
        {
            var afterAssigning = new List<TaskAssignment>(current);
            afterAssigning.AddRange(fresh.Select(f => new TaskAssignment { TaskId = taskId, UserId = f.UserId }));
            var (workable, blocked) = await CountWorkableAsync(task, afterAssigning, null, ct);

            // task duyệt trong đợt nhận việc qua đường tự đẩy lúc Speaker nộp, nên hàng
            // chờ rỗng lúc giao KHÔNG phải lỗi — giao reviewer trước, bản ghi tự tới sau là luồng
            // chính. Task thu âm và task duyệt ngoài đợt vẫn phải đủ mục trước khi giao.
            if (quotas.Max() > workable)
            {
                throw new UnprocessableException(
                    "target_exceeds_items",
                    DescribeShortfall(quotas.Max(), workable, blocked) +
                    $" Mỗi người cần khoảng {quotas.Max()}/{task.TargetQty} mục (chia cho {finalCount} người nhận). " +
                    "Thêm mục, gỡ các mục đó, hoặc hạ chỉ tiêu.");
            }
        }

        var now = clock.GetUtcNow();

        // Giao thêm người là chia lại quota cho cả nhóm; người cũ cũng nhận quota mới.
        await RecordQuotaReductionsAsync(task, current, (_, i) => quotas[i], ct);
        for (var i = 0; i < current.Count; i++) current[i].TargetQty = quotas[i];

        for (var i = 0; i < fresh.Count; i++)
        {
            tasks.AddAssignment(new TaskAssignment
            {
                TaskId = taskId,
                UserId = fresh[i].UserId,
                AssignedAt = now.AddTicks(current.Count + i),
                AssignmentStatus = AssignmentStatus.Active,
                TargetQty = quotas[current.Count + i]
            });
        }

        // task thu âm chia lại các cặp CHƯA bắt đầu theo quota mới.
        // Cặp đã có bản ghi/đang thu giữ nguyên người nhận.
        if (task.TaskType == TaskType.Recording && task.ParentTaskId==null)
        {
            var fillOrder = current
                .Select((a, i) => (a.UserId, Quota: quotas[i]))
                .Concat(fresh.Select((f, i) => (f.UserId, Quota: quotas[current.Count + i])))
                .ToList();

            await RedistributeRecordingScriptsAsync(taskId, fillOrder, ct);
        }

        await SaveTasksAsync(ct);
        if (IsRecordingReviewTask(task)) await AllocatePairsAsync(taskId, ct);

        // giao task không còn đổi trạng thái (task đã là InProgress từ lúc tạo),
        // nhưng tracker vẫn chạy để một task bị Task Manager bấm tay về Completed rồi
        // được giao thêm người sẽ tính lại đúng theo số liệu.
        await tracker.RefreshStatusAsync(taskId, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return await LoadDetailAsync(taskId, ct, includeItems);
    }

    /// <summary>
    /// Thay danh sách người nhận đang hoạt động bằng danh sách mới và đặt quota từng người.
    /// Khác <see cref="AssignAsync"/> (chỉ giao thêm): người không còn trong danh sách bị
    /// chuyển sang `reassigned`, nên dùng được cho màn hình sửa cả bảng phân công.
    /// </summary>
    public async Task<TaskDetailDto> SetAssignmentsAsync(
        long taskId, SetTaskAssignmentsRequest request, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        // Uploads lock the Recording task before adding items to its Review task.
        var source = request.RecordingTaskId is { } sourceTaskId
            ? await tasks.GetForUpdateAsync(sourceTaskId, ct)
            : null;
        var task = await LoadMutableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        if (request.RecordingTaskId.HasValue)
        {
            if (task.TaskType != TaskType.Review || task.ContributionTaskId.HasValue)
                throw new UnprocessableException("review_source_task_type_invalid", "Chỉ Review task chưa ghép nguồn mới được gắn với task Recording.");

            if (source is null)
                throw new NotFoundException("source_task_not_found", $"Không tìm thấy task nguồn #{request.RecordingTaskId.Value}.");
            if (source.TaskType != TaskType.Recording || source.WaveId != task.WaveId || source.Domain != task.Domain)
                throw new UnprocessableException("review_source_task_mismatch", "Task Review và task Recording phải cùng đợt, cùng chủ đề.");
            if (!isAdmin && callerId.HasValue && !source.WaveId.HasValue && source.CreatedBy != callerId.Value)
                throw new ForbiddenException("source_task_not_owned", "Bạn không được ghép task Review với task ghi âm của người khác.");
            if (task.RecordingTaskId.HasValue && task.RecordingTaskId != source.TaskId)
                throw new ConflictException("review_source_already_set", "Task Review đã được ghép với task Recording khác.");

            task.RecordingTaskId = source.TaskId;
        }

        var requested = request.Assignments ?? [];
        if (requested.Count == 0)
        {
            throw new UnprocessableException("assignee_required", "Phải chọn ít nhất một người nhận.");
        }

        var duplicate = requested
            .GroupBy(a => a.UserId)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new UnprocessableException(
                "assignment_duplicate_user",
                $"Người #{duplicate.Key} xuất hiện nhiều lần trong danh sách giao việc.");
        }

        foreach (var item in requested)
        {
            var user = await EnsureEligibleAssigneeAsync(item.UserId, task.TaskType, ct);
            if ((task.TaskType is TaskType.Recording or TaskType.Contribution) &&
                user.Role.RoleName != RoleName.Speaker)
                throw new UnprocessableException(
                    "assignee_role_mismatch", $"Người #{item.UserId} phải là Speaker trong danh sách Speaker.");
        }

        if (request.ProposalIds != null && task.ReportRootTaskId == null)
            throw new UnprocessableException("report_assignment_invalid", "Chỉ dùng proposalIds cho nhiệm vụ báo lỗi.");
        if (task.ReportRootTaskId != null)
        {
            if (request.PairedReviewers != null || request.RecordingTaskId != null || request.Reviewers is { Count: > 0 } || coordination == null)
                throw new UnprocessableException("report_assignment_invalid", "Chỉ gửi danh sách reviewer trong assignments.");
            if (task.Deadline <= clock.GetUtcNow())
                throw new ConflictException("task_deadline_passed", "Đã hết hạn duyệt báo lỗi.");
            await coordination.AssignReports(task, requested.Select(a => a.UserId).ToList(), request.ProposalIds, ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return await LoadDetailAsync(taskId, ct, includeItems);
        }

        var activeAll = await tasks.GetOpenAssignmentsAsync(taskId, ct);
        var reviewersRequested = request.Reviewers is { Count: > 0 };
        var supportsReviewers = task.TaskType is TaskType.Recording or TaskType.Contribution;
        if (reviewersRequested && !supportsReviewers)
            throw new UnprocessableException("reviewers_not_supported", "Chỉ task Ghi âm hoặc Đóng góp mới chia thêm Reviewer.");

        var reviewerAssignments = supportsReviewers
            ? reviewersRequested
                ? request.Reviewers!
                : activeAll
                .Where(a => a.User?.Role?.RoleName == RoleName.Reviewer)
                .Select(a => new AssignmentQuotaRequest { UserId = a.UserId, TargetQty = a.TargetQty })
                .ToList()
            : [];

        if (reviewersRequested)
        {
            var dupRev = reviewerAssignments.GroupBy(r => r.UserId).FirstOrDefault(g => g.Count() > 1);
            if (dupRev is not null)
                throw new UnprocessableException("assignment_duplicate_user", $"Reviewer #{dupRev.Key} xuất hiện nhiều lần.");

            var overlap = reviewerAssignments.Select(r => r.UserId).FirstOrDefault(id => requested.Any(a => a.UserId == id));
            if (overlap != 0)
                throw new UnprocessableException("assignment_duplicate_user", $"Người #{overlap} không thể vừa là Speaker vừa là Reviewer.");

            foreach (var reviewer in reviewerAssignments)
                await EnsureEligibleAssigneeAsync(reviewer.UserId, TaskType.Review, ct);
        }

        var allRequested = requested.Concat(reviewerAssignments).ToList();
        var duplicateAcrossRoles = allRequested
            .GroupBy(a => a.UserId)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateAcrossRoles is not null)
            throw new UnprocessableException(
                "assignment_duplicate_user",
                $"Người #{duplicateAcrossRoles.Key} không thể vừa là Speaker vừa là Reviewer.");

        var recordingReviewTask = IsRecordingReviewTask(task);
        var minimumReviewers = recordingReviewTask ? await GetMinimumRecordingReviewersAsync(ct) : 0;
        if (recordingReviewTask && requested.Count < minimumReviewers)
            throw new UnprocessableException(
                "recording_review_requires_reviewers_for_each_round",
                $"Task duyệt recording cần ít nhất {minimumReviewers} Reviewer để xử lý đủ số lượt duyệt.");

        var quotas = recordingReviewTask
            ? await RecordingQuotasAsync(task, requested.Select(a => a.UserId).ToArray(), ct, requested: requested,
                existing: activeAll)
            : ResolveAssignmentQuotas(task.TargetQty, requested);
        var active = (task.TaskType == TaskType.Recording || task.TaskType == TaskType.Contribution)
            ? activeAll.Where(a => a.User?.Role?.RoleName != RoleName.Reviewer).ToList()
            : activeAll;

        if(task.ParentTaskId!=null || task.CoordinationStage!=null)
        {
            if (task.ParentTaskId!=null && (active.Count!=requested.Count ||
                active.Any(a=>!requested.Select((r,i)=>(r.UserId,Quota:quotas[i])).Contains((a.UserId,a.TargetQty??0)))))
                throw new ConflictException("child_assignment_fixed","Thu hồi và giao lại để thay Speaker của nhiệm vụ con.");
            var submitted=await tasks.GetAssigneeSubmittedAsync(taskId, task.TaskType,ct);
            var limits=requested.Select((a,i)=>(a.UserId,Qty:quotas[i])).ToDictionary(a=>a.UserId,a=>a.Qty);
            if (submitted.Any(pair=>pair.Value>limits.GetValueOrDefault(pair.Key)))
                throw new ConflictException("quota_below_submitted","Không thể giảm chỉ tiêu dưới số đã nộp.");
        }
        var revQuotas = reviewerAssignments.Count == 0
            ? []
            : ResolveAssignmentQuotas(task.TargetQty, reviewerAssignments);

        // Đếm trên đúng danh sách mới: người bị thay ra không còn giữ chỗ, người mới
        // chưa có mục nào là chuyện bình thường với task duyệt trong đợt.
        if (task.TaskType == TaskType.Recording)
        {
            var afterAssigning = requested
                .Select(a => new TaskAssignment { TaskId = taskId, UserId = a.UserId })
                .ToList();
            var (workable, blocked) = await CountWorkableAsync(task, afterAssigning, null, ct);

            // task duyệt nhận việc qua đường tự đẩy, nên hàng chờ rỗng lúc sửa
            // phân công không phải lỗi. Chỉ task thu âm mới phải đủ cặp câu đã gán.
            if (quotas.Sum() > workable)
            {
                throw new UnprocessableException(
                    "target_exceeds_items",
                    DescribeShortfall(quotas.Sum(), workable, blocked) +
                    " Tổng quota của những người nhận không được vượt số mục họ làm được.");
            }
        }

        var wanted = requested.Select(a => a.UserId).ToHashSet();
        var byUser = active.ToDictionary(a => a.UserId);

        var now = clock.GetUtcNow();
        var quotaByUser = requested
            .Select((a, i) => new { a.UserId, TargetQty = quotas[i] })
            .ToDictionary(x => x.UserId, x => x.TargetQty);

        await RecordQuotaReductionsAsync(task, active, (a, _) => quotaByUser.GetValueOrDefault(a.UserId), ct);
        foreach (var assignment in active)
        {
            if (wanted.Contains(assignment.UserId))
            {
                assignment.TargetQty = quotaByUser[assignment.UserId];
            }
            else
            {
                assignment.AssignmentStatus = AssignmentStatus.Reassigned;
            }
        }

        // Người mới được thêm theo đúng thứ tự trong request; cộng ticks để giữ thứ tự
        // khi GetOpenAssignmentsAsync đọc lại bằng assigned_at.
        var nextOrder = active.Count;
        foreach (var item in requested.Where(a => !byUser.ContainsKey(a.UserId)))
        {
            tasks.AddAssignment(new TaskAssignment
            {
                TaskId = taskId,
                UserId = item.UserId,
                AssignedAt = now.AddTicks(nextOrder++),
                AssignmentStatus = AssignmentStatus.Active,
                TargetQty = quotaByUser[item.UserId]
            });
        }

        if (reviewerAssignments.Count > 0)
        {
            var revActive = activeAll.Where(a => a.User?.Role?.RoleName == RoleName.Reviewer).ToList();
            var revWanted = reviewerAssignments.Select(r => r.UserId).ToHashSet();
            var revByUser = revActive.ToDictionary(a => a.UserId);
            var revQuotaByUser = reviewerAssignments
                .Select((r, i) => new { r.UserId, TargetQty = revQuotas[i] })
                .ToDictionary(x => x.UserId, x => x.TargetQty);

            foreach (var a in revActive)
            {
                if (revWanted.Contains(a.UserId))
                    a.TargetQty = revQuotaByUser[a.UserId];
                else
                    a.AssignmentStatus = AssignmentStatus.Reassigned;
            }

            foreach (var rev in reviewerAssignments.Where(r => !revByUser.ContainsKey(r.UserId)))
            {
                tasks.AddAssignment(new TaskAssignment
                {
                    TaskId = taskId,
                    UserId = rev.UserId,
                    AssignedAt = now.AddTicks(nextOrder++),
                    AssignmentStatus = AssignmentStatus.Active,
                    TargetQty = revQuotaByUser[rev.UserId]
                });
            }
        }

        if (task.TaskType == TaskType.Recording && task.ParentTaskId==null)
        {
            var fillOrder = requested
                .Select((a, i) => (a.UserId, Quota: quotas[i]))
                .ToList();

            await RedistributeRecordingScriptsAsync(taskId, fillOrder, ct);
        }

        await SaveTasksAsync(ct);
        if (recordingReviewTask) await AllocatePairsAsync(taskId, ct);
        await tracker.RefreshStatusAsync(taskId, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return await LoadDetailAsync(taskId, ct, includeItems);
    }

    /// <summary>
    /// Chia quota cho danh sách giao việc: số gửi kèm được giữ, ô trống chia đều phần còn lại.
    /// Không còn ô trống thì tổng các quota phải đúng bằng chỉ tiêu task.
    /// </summary>
    private static int[] ResolveAssignmentQuotas(
        int targetQty, IReadOnlyList<AssignmentQuotaRequest> assignments)
    {
        if (assignments.Any(a => a.TargetQty is < 1))
        {
            throw new UnprocessableException(
                "assignee_quota_invalid", "Chỉ tiêu của mỗi người nhận phải từ 1 trở lên.");
        }

        var explicitSum = assignments.Where(a => a.TargetQty.HasValue).Sum(a => a.TargetQty!.Value);
        if (explicitSum > targetQty)
        {
            throw new UnprocessableException(
                "assignment_quota_exceeds_target",
                $"Tổng quota {explicitSum} vượt quá chỉ tiêu {targetQty} của task.");
        }

        var autoCount = assignments.Count(a => !a.TargetQty.HasValue);
        if (autoCount == 0)
        {
            if (explicitSum != targetQty)
            {
                throw new UnprocessableException(
                    "assignment_quota_not_equal_target",
                    $"Tổng quota đã đặt là {explicitSum}, phải bằng đúng chỉ tiêu {targetQty} của task.");
            }

            return [.. assignments.Select(a => a.TargetQty!.Value)];
        }

        var remaining = targetQty - explicitSum;
        if (remaining < autoCount)
        {
            throw new UnprocessableException(
                "assignment_quota_not_enough",
                $"Còn {remaining} chỉ tiêu cho {autoCount} người chưa đặt quota; mỗi người cần ít nhất 1.");
        }

        var autoQuotas = SplitQuota(remaining, autoCount);
        var result = new int[assignments.Count];
        var next = 0;

        for (var i = 0; i < assignments.Count; i++)
        {
            result[i] = assignments[i].TargetQty ?? autoQuotas[next++];
        }

        return result;
    }

    public async Task<IReadOnlyList<ReviewerQuotaChange>> RecalculateRecordingQuotasAsync(
        long taskId, bool apply, CancellationToken ct = default)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await tasks.GetForUpdateAsync(taskId, ct);
        if (task == null || task.Status != WorkTaskStatus.InProgress || !IsRecordingReviewTask(task)) return [];
        var panel = (await tasks.GetOpenAssignmentsAsync(taskId, ct))
            .Where(a => a.User.Email != AiReviewer.Email)
            .OrderBy(a => a.AssignedAt).ThenBy(a => a.AssignmentId).ToArray();
        if (panel.Length == 0) return [];
        var targets = await RecordingQuotasAsync(task, panel.Select(a => a.UserId).ToArray(), ct);
        var changes = new List<ReviewerQuotaChange>();
        for (int j = 0; j < panel.Length; j++)
        {
            var member = panel[j];
            if (member.TargetQty == targets[j]) continue;
            changes.Add(new(taskId, member.AssignmentId, member.TargetQty, targets[j]));
            if (apply) member.TargetQty = targets[j];
        }
        if (apply && changes.Count > 0)
        {
            await tasks.SaveChangesAsync(ct);
            await AllocatePairsAsync(taskId, ct);
        }
        if (transaction != null) await transaction.CommitAsync(ct);
        return changes;
    }

    private async Task AllocatePairsAsync(long taskId, CancellationToken ct)
    {
        if (!await tasks.AllocateReviewPairsAsync(taskId, ReviewRules.MajorityOf(await RoundsRequiredAsync(ct)), ct))
            throw new UnprocessableException("recording_review_quota_must_match_target",
                "Không thể chia đủ người duyệt cho từng cặp. Hãy điều chỉnh chỉ tiêu.");
    }

    internal static int[] ReviewShares(int pairs, int people, int majority) =>
        SplitQuota(checked(pairs * Math.Min(majority, people)), people);

    private async Task<int[]> RecordingQuotasAsync(WorkTask task, long[] users, CancellationToken ct,
        int? newTarget = null, List<AssignmentQuotaRequest>? requested = null, List<TaskAssignment>? existing = null)
    {
        var target = newTarget ?? task.TargetQty;
        var majority = ReviewRules.MajorityOf(await RoundsRequiredAsync(ct));
        if (requested != null && existing != null)
        {
            var old = existing.ToDictionary(a => a.UserId, a => a.TargetQty ?? target);
            var retained = users.ToHashSet();
            var removed = old.Keys.Where(id => !retained.Contains(id)).ToArray();
            var manual = requested.Any(a => a.TargetQty.HasValue);
            var replaceOne = old.Count == users.Length && removed.Length == 1;
            if (manual || replaceOne)
            {
                var done = await tasks.GetAssigneeSubmittedAsync(task.TaskId, TaskType.Review, ct);
                if (!manual)
                {
                    // A replacement inherits only the unfinished pairs. Historical votes
                    // stay with their author, including when a former reviewer returns.
                    var outgoing = removed[0];
                    var left = Math.Max(0, old[outgoing] - done.GetValueOrDefault(outgoing));
                    var incoming = users.Single(id => !old.ContainsKey(id));
                    var inherited = done.GetValueOrDefault(incoming) + left;
                    if (inherited > target)
                        throw new UnprocessableException("recording_review_quota_must_match_target",
                            "Người thay đã duyệt một phần nhiệm vụ. Hãy chia lại chỉ tiêu cho cả nhóm.");
                    return users.Select(id => id == incoming ? inherited : old[id]).ToArray();
                }
                return ManualReviewQuotas(target, majority, requested, done);
            }
        }
        var (untouched, started, pending) = await tasks.RecordingReviewPoolAsync(task.TaskId, ct);
        var source = await tasks.ScheduledRecordingAsync(task.RecordingTaskId!.Value, ct);
        var stageTwo = started.Count > 0 || (source != null && CurrentStage(source, clock.GetUtcNow()).Stage == "Review");
        // Preserve quotas by reviewer even if the client sorts the roster.
        int[]? initial = null;
        if (existing != null && users.ToHashSet().SetEquals(existing.Select(a => a.UserId)))
        {
            var previous = existing.ToDictionary(a => a.UserId, a => a.TargetQty ?? target);
            initial = users.Select(id => previous[id]).ToArray();
        }
        if (!stageTwo || (started.Count == 0 && untouched == 0))
        {
            return initial ?? ReviewShares(target, users.Length, majority);
        }
        if (initial != null) return initial;

        // Budget the votes needed for a majority. Tie breaks stay in the shared queue.
        var shares = ReviewShares(untouched, users.Length, majority);
        foreach (var group in pending)
        {
            var remaining = majority - group.Voters.Length;
            if (remaining <= 0) continue;
            var eligible = Enumerable.Range(0, users.Length).Where(i => !group.Voters.Contains(users[i]))
                .OrderBy(i => shares[i]).ToArray();
            var extra = ReviewShares(group.Pairs, eligible.Length, remaining);
            for (int i = 0; i < eligible.Length; i++) shares[eligible[i]] += extra[i];
        }
        return users.Select((id, index) => started.GetValueOrDefault(id) + shares[index]).ToArray();
    }

    // Quotas count reviewer/pair credits, not audio files. With three rounds
    // each pair needs two credits. A tie-break is handled by the shared queue.
    private static int[] ManualReviewQuotas(int target, int majority, List<AssignmentQuotaRequest> requested,
        Dictionary<long, int> completed)
    {
        var quota = new int[requested.Count];
        var automatic = new List<int>();
        var budget = (long)target * Math.Min(majority, requested.Count);
        var remaining = budget - completed.Values.Sum(x => (long)x);
        for (int i = 0; i < requested.Count; i++)
        {
            var item = requested[i];
            var done = completed.GetValueOrDefault(item.UserId);
            quota[i] = item.TargetQty ?? done;
            if (quota[i] < done || quota[i] > target)
                throw new UnprocessableException("recording_review_quota_must_match_target",
                    $"Chỉ tiêu của Reviewer #{item.UserId} phải từ {done} đến {target} cặp.");
            remaining -= quota[i] - done;
            if (!item.TargetQty.HasValue) automatic.Add(i);
        }
        // Fill the most constrained slots first so an almost-finished reviewer
        // never receives more pairs than exist.
        int slots = automatic.Count;
        foreach (var i in automatic.OrderByDescending(i => quota[i]))
        {
            if (remaining <= 0) break;
            var extra = (int)Math.Min(target - quota[i], (remaining + slots - 1) / slots);
            quota[i] += extra;
            remaining -= extra;
            slots--;
        }
        if (remaining != 0)
            throw new UnprocessableException("recording_review_quota_must_match_target",
                $"Chỉ tiêu người duyệt cần đủ {budget} lượt tính cả các cặp đã duyệt.");
        return quota;
    }

    private static bool IsRecordingReviewTask(WorkTask task) =>
        task.TaskType == TaskType.Review && task.RecordingTaskId.HasValue;

    /// <summary>
    /// gỡ một người khỏi task, giữ lịch sử (lượt giao chuyển sang Reassigned).
    ///
    /// Không cho gỡ người CUỐI CÙNG khi task đã có việc: task sẽ không còn ai làm tiếp,
    /// dữ liệu đã làm thì còn nguyên nhưng không ai dùng được nữa. Muốn dừng hẳn thì dùng Huỷ.
    ///
    /// trước đây lý do cụ thể hơn là "task rơi về Draft, mà Draft không nhận việc
    /// nữa" — trạng thái `Draft` đã bị bỏ nên luật này giữ nguyên vì lý do thật của nó.
    /// </summary>
    public async Task<TaskDetailDto> UnassignAsync(
        long taskId, long userId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await LoadEditableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        if (task.ReportRootTaskId != null)
            throw new ConflictException("report_assignments_required", "Dùng PUT assignments để chia lại các câu chưa duyệt.");
        if(task.ParentTaskId!=null) throw new ConflictException("child_assignment_fixed","Hãy thu hồi qua nhiệm vụ con.");
        var active = await tasks.GetOpenAssignmentsAsync(taskId, ct);
        var mine = active.FirstOrDefault(a => a.UserId == userId);

        if (mine is null)
        {
            throw new NotFoundException(
                "assignee_not_found", $"Người #{userId} không nhận task #{taskId}.");
        }

        if (IsRecordingReviewTask(task) && active.Count - 1 < await GetMinimumRecordingReviewersAsync(ct))
            throw new ConflictException(
                "recording_review_requires_reviewers_for_each_round",
                "Không thể gỡ Reviewer nếu task còn ít người hơn số lượt duyệt cần có.");

        if (active.Count == 1)
        {
            var row = await tasks.GetRowAsync(taskId, ct);

            if (row is not null && (row.Started > 0 || row.TotalItems > 0))
            {
                throw new ConflictException(
                    "cannot_remove_last_assignee",
                    $"Đây là người nhận cuối cùng của task #{taskId} mà task đã có việc. " +
                    "Gỡ người lúc này thì không ai làm tiếp được, dữ liệu đã làm thì còn nguyên " +
                    "nhưng không ai dùng. Dùng chức năng Huỷ nếu muốn dừng hẳn.");
            }
        }

        mine.AssignmentStatus = AssignmentStatus.Reassigned;

        var remaining = active.Where(a => !ReferenceEquals(a, mine)).ToList();
        if (remaining.Count > 0 && IsRecordingReviewTask(task))
        {
            var quotas = await RecordingQuotasAsync(task, remaining.Select(a => a.UserId).ToArray(), ct);
            for (var i = 0; i < remaining.Count; i++) remaining[i].TargetQty = quotas[i];
        }
        else if (remaining.Count > 0 && task.TargetQty >= remaining.Count)
        {
            var quotas = SplitQuota(task.TargetQty, remaining.Count);
            await RecordQuotaReductionsAsync(task, remaining, (_, i) => quotas[i], ct);
            for (var i = 0; i < remaining.Count; i++) remaining[i].TargetQty = quotas[i];

            if (task.TaskType == TaskType.Recording)
            {
                var fillOrder = remaining
                    .Select((a, i) => (a.UserId, Quota: quotas[i]))
                    .ToList();

                await RedistributeRecordingScriptsAsync(taskId, fillOrder, ct);
            }
        }

        await SaveTasksAsync(ct);
        if (IsRecordingReviewTask(task)) await AllocatePairsAsync(taskId, ct);

        await tracker.RefreshStatusAsync(taskId, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return await LoadDetailAsync(taskId, ct, includeItems);
    }

    /// <summary>
    /// chia lại các mục câu CHƯA bắt đầu của task thu âm theo danh sách người
    /// nhận và quota mới. Mục đã có bản ghi, đã xong hoặc Speaker đã bỏ qua
    /// giữ nguyên người nhận — dữ liệu đã làm không đổi chủ.
    ///
    /// Một Speaker không bao giờ nhận hai mục của cùng một cặp câu; hai Speaker khác
    /// nhau nhận cùng cặp là hợp lệ.
    /// </summary>
    private async Task RedistributeRecordingScriptsAsync(
        long taskId, IReadOnlyList<(long UserId, int Quota)> assignments, CancellationToken ct)
    {
        var items = await tasks.GetScriptItemsTrackedAsync(taskId, ct);
        items.RemoveAll(i=>i.Status==TaskScriptStatus.Buffer);
        if (items.Count == 0) return;

        var startedIds = await tasks.GetStartedTaskScriptIdsAsync(taskId, clock.GetUtcNow(), ct);

        var quotaByUser = assignments.ToDictionary(a => a.UserId, a => a.Quota);

        // Mục đã bắt đầu giữ nguyên người nhận và tính vào quota của họ.
        var startedByUser = new Dictionary<long, int>();
        var currentScripts = new Dictionary<long, HashSet<string>>();
        foreach (var item in items)
        {
            if (item.AssigneeUserId is not { } userId) continue;

            if (!currentScripts.TryGetValue(userId, out var scripts))
            {
                currentScripts[userId] = scripts = [];
            }

            scripts.Add(item.ScriptId);

            if (startedIds.Contains(item.TaskScriptId))
            {
                startedByUser[userId] = startedByUser.GetValueOrDefault(userId) + 1;
            }
        }

        // Giữ các mục chưa bắt đầu của người còn nhận việc, tối đa phần quota còn lại.
        // Phần dư (và mục của người bị gỡ) trôi vào danh sách tự do.
        var keptByUser = new Dictionary<long, int>();
        var free = new List<TaskScript>();
        foreach (var item in items
                     .Where(i => !startedIds.Contains(i.TaskScriptId))
                     .OrderBy(i => i.IncludedAt).ThenBy(i => i.ScriptId).ThenBy(i => i.TaskScriptId))
        {
            if (item.AssigneeUserId is { } userId && quotaByUser.TryGetValue(userId, out var quota))
            {
                var budget = Math.Max(0, quota - startedByUser.GetValueOrDefault(userId));
                if (keptByUser.GetValueOrDefault(userId) < budget)
                {
                    keptByUser[userId] = keptByUser.GetValueOrDefault(userId) + 1;
                    continue;
                }
            }

            free.Add(item);
        }

        // Không đặt mục về null hàng loạt: hai dòng cùng câu sẽ đụng
        // uq_task_script_unassigned giữa chừng. Chỉ gán thẳng cho người chưa giữ
        // câu đó — mỗi lần ghi vẫn là một khoá (task, script, speaker) duy nhất.
        var taken = new HashSet<long>();

        foreach (var (userId, quota) in assignments)
        {
            var need = Math.Max(0,
                quota - startedByUser.GetValueOrDefault(userId) - keptByUser.GetValueOrDefault(userId));
            if (!currentScripts.TryGetValue(userId, out var scripts))
            {
                currentScripts[userId] = scripts = [];
            }

            foreach (var item in free)
            {
                if (need == 0) break;
                if (taken.Contains(item.TaskScriptId) || scripts.Contains(item.ScriptId)) continue;

                if (item.AssigneeUserId != userId) item.PronunciationFlagged = false;
                item.AssigneeUserId = userId;
                scripts.Add(item.ScriptId);
                taken.Add(item.TaskScriptId);
                need--;
            }
        }

        // Mục thừa (task có nhiều mục hơn tổng quota): chia vòng tròn cho người
        // chưa có cặp đó; không còn ai hợp lệ thì để trống thay vì giao trùng.
        var next = 0;
        foreach (var item in free)
        {
            if (taken.Contains(item.TaskScriptId) || assignments.Count == 0) continue;

            for (var k = 0; k < assignments.Count; k++)
            {
                var userId = assignments[(next + k) % assignments.Count].UserId;
                if (currentScripts[userId].Contains(item.ScriptId)) continue;

                if (item.AssigneeUserId != userId) item.PronunciationFlagged = false;
                item.AssigneeUserId = userId;
                currentScripts[userId].Add(item.ScriptId);
                taken.Add(item.TaskScriptId);
                next = (next + k + 1) % assignments.Count;
                break;
            }
        }

        // Mục còn lại không ai nhận: giữ đúng một dòng trống cho mỗi câu, xoá phần dư
        // để không đụng uq_task_script_unassigned.
        foreach (var group in free
                     .Where(i => !taken.Contains(i.TaskScriptId))
                     .GroupBy(i => i.ScriptId))
        {
            var keep = group.FirstOrDefault(i => i.AssigneeUserId is null) ?? group.First();
            foreach (var item in group)
            {
                if (ReferenceEquals(item, keep))
                {
                    item.AssigneeUserId = null;
                    item.PronunciationFlagged = false;
                }
                else
                    tasks.Remove(item);
            }
        }
    }

    /// <summary>
    /// Chia <paramref name="targetQty"/> cho <paramref name="count"/> người theo kiểu
    /// "phần nguyên + dư": người đầu nhận thêm 1 cho tới khi hết phần dư. Tổng luôn đúng
    /// bằng chỉ tiêu task; không dùng ceil vì ceil làm tổng vượt chỉ tiêu.
    /// </summary>
    private static int[] SplitQuota(int targetQty, int count)
    {
        if (count <= 0) return [];

        var baseQty = targetQty / count;
        var remainder = targetQty % count;
        var quotas = new int[count];

        for (var i = 0; i < count; i++)
        {
            quotas[i] = baseQty + (i < remainder ? 1 : 0);
        }

        return quotas;
    }

    /// <summary>
    /// Chia danh sách câu đã chọn thành các phần rời nhau theo quota từng người.
    /// Câu thừa (vượt quota) không giao cho ai; câu thiếu thì người cuối nhận ít hơn.
    /// </summary>
    private static List<List<string>> SplitScripts(IReadOnlyList<string> pool, int[] quotas)
    {
        var result = new List<List<string>>(quotas.Length);
        var index = 0;

        foreach (var quota in quotas)
        {
            var take = Math.Min(quota, Math.Max(0, pool.Count - index));
            result.Add([.. pool.Skip(index).Take(take)]);
            index += take;
        }

        return result;
    }

    /// <summary>
    /// quota hiển thị cho lượt giao cũ chưa có target_qty (dữ liệu trước V12).
    /// Lấy đúng phần của người ở vị trí <paramref name="index"/> trong mảng đã sắp xếp
    /// (cùng thứ tự <see cref="SplitQuota"/> dùng khi chia), để tổng các phần hiển thị
    /// đúng bằng chỉ tiêu task. Min 1 cho dữ liệu cũ bất thường (target &lt; số người),
    /// cùng công thức backfill V12.
    /// </summary>
    internal static int SplitQuotaAt(int targetQty, int count, int index) =>
        TaskRepository.SplitQuotaAt(targetQty, count, index);

    /// <summary>
    /// task duyệt trong đợt nhận việc qua đường tự đẩy lúc Speaker nộp, nên hàng chờ
    /// rỗng lúc giao KHÔNG phải lỗi — giao reviewer trước, bản ghi tự tới sau là luồng chính.
    /// Task thu âm và task duyệt ngoài đợt vẫn phải đủ mục trước khi giao/nâng chỉ tiêu.
    /// </summary>
    private static bool RequiresItemsToAssign(WorkTask task) =>
        task.TaskType == TaskType.Recording ||
        (task.TaskType == TaskType.Review && task.WaveId is null &&
         !task.RecordingTaskId.HasValue && !task.ContributionTaskId.HasValue);
    public async Task<TaskDetailDto> CancelAsync(
        long taskId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await LoadEditableAsync(taskId, ct);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        if (task.Status == WorkTaskStatus.Completed)
        {
            throw new ConflictException("task_completed", $"Task #{taskId} đã hoàn thành, không huỷ được.");
        }

        if (coordination!=null) await coordination.Cancel(task,ct);

        // đi qua helper chung với đường "Task Manager chọn Cancelled tay" ở
        // UpdateAsync — một nơi ghi trạng thái, một nơi huỷ lượt giao.
        await ApplyManualStatusAsync(task, WorkTaskStatus.Cancelled, ct);

        // Các mục giữ nguyên để còn dấu vết. Task đã huỷ không giữ chỗ gì nữa:
        // truy vấn tự lấp chỉ tránh những mục đang nằm trong task còn chạy.
        if (task.WaveId.HasValue) await waves.RefreshStatusAsync(task.WaveId.Value, ct);

        if (transaction is not null) await transaction.CommitAsync(ct);

        return await LoadDetailAsync(taskId, ct, includeItems);
    }

    // Xoá cứng task đã gỡ khỏi đợt và chưa có dữ liệu nộp thật
    public async Task DeleteAsync(
        long taskId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false)
    {
        await using var transaction = await tasks.BeginTransactionAsync(ct);
        var task = await tasks.GetForUpdateAsync(taskId, ct) ?? throw NotFound(taskId);
        await EnsureWaveOwnerAsync(task, callerId, isAdmin, ct);

        // 1. Chặn xoá khi task vẫn đang nằm trong chiến dịch
        if (task.WaveId.HasValue)
        {
            var cName = (await waves.GetAsync(task.WaveId.Value, ct))?.WaveName;
            throw new ConflictException(
                "task_in_wave",
                $"Nhiệm vụ đang nằm trong đợt \"{cName ?? ("#" + task.WaveId)}\". Hãy gỡ khỏi đợt trước khi xoá.");
        }

        // 2. Chặn xoá khi task đã hoàn thành
        if (task.Status == WorkTaskStatus.Completed)
        {
            throw new ConflictException("task_completed", $"Nhiệm vụ #{taskId} đã hoàn thành, không xoá được.");
        }

        // 3. Chặn xoá khi task đã có dữ liệu nộp/duyệt thật (bản ghi nộp về, lượt duyệt).
        //    Lượt giao và hàng chờ chỉ là sổ sách — task_assignment / task_script /
        //    task_recording xoá theo task (ON DELETE CASCADE).
        if(task.ParentTaskId!=null || task.CoordinationStage!=null)
            throw new ConflictException("coordinated_task","Không thể xóa lịch sử nhiệm vụ điều phối.");
        var hasSubmitted = await tasks.HasSubmittedWorkAsync(taskId, ct);
        if (hasSubmitted)
        {
            throw new ConflictException(
                "task_has_work",
                $"Nhiệm vụ #{taskId} đã có dữ liệu nộp/duyệt. Dùng chức năng Huỷ nếu không làm nữa để giữ dấu vết.");
        }

        tasks.RemoveTask(task);
        await SaveTasksAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<AssigneeSummaryDto>> GetAssigneeSummaryAsync(CancellationToken ct = default)
    {
        var rows = await tasks.GetAssigneeSummaryAsync(clock.GetUtcNow(), ct);

        return [.. rows.Select(r => new AssigneeSummaryDto(
            r.UserId,
            r.FullName,
            r.Role.ToString(),
            r.ActiveTasks,
            r.TotalTarget,
            r.TotalDone,
            TaskStateMachine.Percent(r.TotalDone, r.TotalTarget),
            r.OverdueTasks))];
    }

    public async Task<SpeakerProgressDto> GetSpeakerProgressAsync(
        long speakerId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var recordingRows = await tasks.GetActiveRowsForAssigneeAsync(speakerId, TaskType.Recording, ct);
        var contributionRows = await tasks.GetActiveRowsForAssigneeAsync(speakerId, TaskType.Contribution, ct);
        var rows = recordingRows.Concat(contributionRows)
            .Where(row => row.Deadline is null || row.Deadline > now)
            .ToList();

        var active = new List<SpeakerActiveTaskDto>(rows.Count);

        foreach (var row in rows)
        {
            // đếm riêng phần việc của người này. Task có 3 người nhận thì
            // cả ba sẽ thấy cùng TaskRow.Done nếu không tra riêng.
            var nop = await tasks.GetAssigneeSubmittedAsync(row.TaskId, row.TaskType, ct);

            // V12: quota nằm trên lượt giao. Dữ liệu cũ chưa có quota thì lấy đúng phần
            // của người này trong phép chia (cùng thứ tự Assignees đã sắp xếp), để tổng
            // hiển thị đúng bằng chỉ tiêu task.
            var myIndex = row.Assignees.ToList().FindIndex(a => a.UserId == speakerId);
            var myTarget = row.Assignees.FirstOrDefault(a => a.UserId == speakerId)?.TargetQty
                           ?? SplitQuotaAt(row.TargetQty, row.Assignees.Count, myIndex);

            active.Add(row.ToSpeakerActiveTask(
                now, nop.GetValueOrDefault(speakerId), myTarget, nop.Values.Sum()));
        }

        var (submitted, approved) = await tasks.GetSpeakerTotalsAsync(speakerId, ct);

        return new SpeakerProgressDto(submitted, approved, active);
    }

    public async Task<IReadOnlyList<TaskPersonDto>> GetPeopleAsync(RoleName role, long actor, bool admin, CancellationToken ct)
    {
        var users = await tasks.GetAssignableUsersAsync(role, clock.GetUtcNow(), ct);
        var duties = (await GetDutiesAsync(actor, admin, ct)).ToLookup(d => d.UserId);
        return users.Where(u => !string.Equals(u.Email, "ai-reviewer@codeswitchlabel.local", StringComparison.OrdinalIgnoreCase))
            .Select(u =>
            {
                var all = duties[u.UserId];
                var visible = all.Where(d => d.Visible)
                    .OrderByDescending(d => d.Doing).ThenBy(d => d.Deadline ?? DateTimeOffset.MaxValue)
                    .Select(d => new PersonTaskDto(d.TaskId, d.Name, d.Type, d.Stage, d.Deadline,
                        d.Done, d.Target, d.Report, d.Doing ? "doing" : "waiting")).ToArray();
                return new TaskPersonDto(u.UserId, u.FullName, u.Role, all.Count(d => d.Doing),
                    all.Count(d => !d.Doing), u.ReviewedCount, u.ApprovedCount, u.ApprovalRatePct, visible);
            }).ToArray();
    }

    public async Task<IReadOnlyList<AssignableUserDto>> GetAssignableUsersAsync(
        TaskType taskType, CancellationToken ct = default)
    {
        var role = taskType is TaskType.Review or TaskType.Video ? RoleName.Reviewer : RoleName.Speaker;

        // rows arrive ranked-first from repository
        // (approval DESC, overdue ASC, load ASC); keep that order for Task Manager UI.
        var roles = taskType == TaskType.Contribution
            ? new[] { RoleName.Speaker, RoleName.Reviewer }
            : [role];
        var rows = new List<AssignableUserRow>();
        foreach (var assignableRole in roles)
            rows.AddRange(await tasks.GetAssignableUsersAsync(assignableRole, clock.GetUtcNow(), ct));

        var duties = (await GetDutiesAsync(null, false, ct)).ToLookup(d => d.UserId);
        return [.. rows.Select(r => new AssignableUserDto(
            r.UserId, r.FullName, r.Email, r.Phone, r.Role, r.ActiveTasks,
            r.TotalTarget, r.ApprovalRatePct, r.OverdueTasks, r.ActiveVideoCount, r.ReviewedCount, r.ApprovedCount,
            duties[r.UserId].Count(d => d.Doing), duties[r.UserId].Count(d => !d.Doing)))];
    }

    public async Task<int> GetMinimumRecordingReviewersAsync(CancellationToken ct = default)
        => MinimumRecordingReviewers(await RoundsRequiredAsync(ct));

    private static int MinimumRecordingReviewers(int rounds) =>
        rounds == ReviewRules.DefaultRoundsRequired ? 2 : Math.Max(2, rounds);

    public async Task<TaskManagerOverviewDto> GetManagerOverviewAsync(
        long managerId, bool isAdmin, CancellationToken ct = default)
    {
        var overview = overviews == null || System.Transactions.Transaction.Current != null
            ? await LoadAsync()
            : await overviews.RunAsync(0, LoadAsync, ct);
        return isAdmin ? overview : overview with
        {
            MyWaves = overview.MyWaves.Where(w => w.AssignedTo == managerId).ToArray()
        };

        async Task<TaskManagerOverviewDto> LoadAsync()
        {
            var progress = await waves.GetProgressAsync(null, ct);
            var all = progress.Select(p => new WaveProgressDto(
                p.WaveId, p.WaveName, p.Domain, p.WaveTargetQty,
                p.WaveStatus, p.AssignedTo, p.AllocatedTaskQty, p.RemainingTaskQty,
                p.TaskCount, p.CompletedTaskCount)).ToList();
            var byAssignee = await GetAssigneeSummaryAsync(ct);
            var counts = await tasks.OverviewCountsAsync(clock.GetUtcNow(), ct);
            return new(all, byAssignee, counts.Recording, counts.Reviews, counts.Overdue);
        }
    }

    // ----------------------------------------------------------------- nội bộ

    /// <returns>Danh sách id được nhận vào task.</returns>
    private async Task<List<string>> FilterScriptsAsync(
        long taskId, string taskDomain, string[] ids, List<SkippedItemDto> skipped,
        CancellationToken ct)
    {
        var existing = (await tasks.GetScriptItemsAsync(taskId, ct)).Select(i => i.ScriptId).ToHashSet();
        var found = (await tasks.GetScriptsAsync(ids, ct)).ToDictionary(s => s.ScriptId);
        var accepted = new List<string>();

        foreach (var id in ids)
        {
            if (existing.Contains(id))
                skipped.Add(new SkippedItemDto(id, "Đã có trong task."));
            else if (!found.TryGetValue(id, out var script))
                skipped.Add(new SkippedItemDto(id, "Không tồn tại."));
            else if (script.Status != ScriptStatus.Validated)
                skipped.Add(new SkippedItemDto(id, $"Đang ở trạng thái {script.Status}, chỉ nhận câu đã duyệt nội dung."));
            else if (script.Domain != taskDomain)
                skipped.Add(new SkippedItemDto(id, $"Chủ đề câu ({script.Domain}) không khớp với chủ đề nhiệm vụ ({taskDomain})."));
            // Không còn chặn vì "người đọc khác đã thu": nhiều Speaker được dùng chung
            // một cặp câu, mỗi người có bản ghi riêng.
            else
                accepted.Add(id);
        }

        return accepted;
    }

    private async Task<List<string>> FilterRecordingsAsync(
        long taskId, string[] ids, long[] assigneeIds, int roundsRequired,
        List<SkippedItemDto> skipped, CancellationToken ct)
    {
        var existing = (await tasks.GetRecordingItemsAsync(taskId, ct)).Select(i => i.RecordingId).ToHashSet();
        var found = (await tasks.GetRecordingsWithReviewsAsync(ids, ct)).ToDictionary(r => r.RecordingId);
        var queuedElsewhere = await tasks.FindRecordingsQueuedInOtherActiveTasksAsync(ids, taskId, ct);
        var accepted = new List<string>();

        foreach (var id in ids)
        {
            if (existing.Contains(id))
                skipped.Add(new SkippedItemDto(id, "Đã có trong task."));
            else if (!found.TryGetValue(id, out var recording))
                skipped.Add(new SkippedItemDto(id, "Không tồn tại."));
            else if (recording.Status != RecordingStatus.PendingReview)
                skipped.Add(new SkippedItemDto(id, $"Đang ở trạng thái {recording.Status}, không còn chờ duyệt."));
            else if (recording.Reviews.Count >= roundsRequired)
                skipped.Add(new SkippedItemDto(id, $"Đã đủ {roundsRequired} lượt duyệt."));
            // Loại bản ghi nếu người thu nằm trong nhóm nhận task để tránh tự duyệt.
            else if (assigneeIds.Length > 0 && assigneeIds.Contains(recording.SpeakerId))
                skipped.Add(new SkippedItemDto(id, "Người nhận task chính là người thu bản ghi này."));
            else if (assigneeIds.Length > 0 &&
                     recording.Reviews.Any(v => assigneeIds.Contains(v.ReviewerId)))
                skipped.Add(new SkippedItemDto(id, "Người nhận task đã duyệt bản ghi này rồi."));
            else if (queuedElsewhere.Contains(id))
                skipped.Add(new SkippedItemDto(id, "Bản ghi đang nằm trong một task duyệt khác đang chạy."));
            else
                accepted.Add(id);
        }

        return accepted;
    }

    private async Task EnsureRemovalKeepsTargetAsync(WorkTask task, string itemId, CancellationToken ct)
    {
        // cùng nghĩa với nhánh `Draft` cũ — chưa giao cho ai thì chưa có mục nào
        // để kiểm tra, cứ để Task Manager sửa tiếp.
        var active = await tasks.GetOpenAssignmentsAsync(task.TaskId, ct);
        if (active.Count == 0 || !RequiresItemsToAssign(task)) return;

        var (workable, blocked) = await CountWorkableAsync(task, active, itemId, ct);

        // task duyệt trong đợt tự đầy lại khi có bản ghi mới, nên gỡ một mục
        // không làm task kẹt — cùng lý do với RequiresItemsToAssign ở đường giao việc.
        if (task.TargetQty > workable)
        {
            throw new ConflictException(
                "target_exceeds_items",
                $"Gỡ mục {itemId} thì task không còn đủ mục. " +
                DescribeShortfall(task.TargetQty, workable, blocked) + " Hạ chỉ tiêu trước.");
        }
    }

    /// <summary>
    /// Số mục nhóm người nhận còn làm được: bỏ mục đã loại, và bỏ mục mà KHÔNG AI
    /// trong nhóm làm được — cặp câu của người đọc khác, hoặc bản ghi do chính người
    /// nhận task thu (người duyệt không được duyệt bản của mình).
    ///
    /// trước đây đếm theo MỘT người nhận. Nhiều người thì phải hỏi "cả nhóm
    /// còn làm được bao nhiêu", không phải "người này còn làm được bao nhiêu" — nếu
    /// tính theo một người thì có thể báo thiếu mục trong khi người khác vẫn làm được.
    ///
    /// <c>Blocked</c> trả về mọi mục bị ít nhất một người chặn, để thông báo
    /// lỗi nói rõ vấn đề nằm ở đâu; số trừ vào chỉ tiêu là <c>BlockedForEveryone</c>.
    /// </summary>
    private async Task<(int Workable, List<string> Blocked)> CountWorkableAsync(
        WorkTask task, List<TaskAssignment> active, string? excludingItemId, CancellationToken ct)
    {
        var row = await tasks.GetRowAsync(task.TaskId, ct) ?? throw NotFound(task.TaskId);

        var usable = row.UsableItems - (excludingItemId is not null ? 1 : 0);

        if (active.Count == 0)
        {
            // Chưa giao cho ai: mọi mục còn dùng được thì ai nhận vào cũng làm được.
            return (Math.Max(usable, 0), []);
        }

        var perUser = new List<HashSet<string>>(active.Count);

        foreach (var assignment in active)
        {
            var own = await tasks.GetBlockedItemIdsAsync(task.TaskId, assignment.UserId, task.TaskType, ct);

            perUser.Add([.. own.Where(id => id != excludingItemId)]);
        }

        var blocked = perUser.SelectMany(s => s).Distinct().ToList();

        // Giao các danh sách chặn: mục nào xuất hiện ở MỌI người thì mới thật sự
        // không ai làm được. Chỉ một người chặn thì người khác vẫn nhận phần việc đó.
        var blockedForEveryone = perUser[0].Count(id => perUser.All(set => set.Contains(id)));

        return (Math.Max(usable - blockedForEveryone, 0), blocked);
    }

    private static string DescribeShortfall(int target, int workable, List<string> blocked)
    {
        var message = $"Chỉ tiêu {target} vượt quá {Math.Max(workable, 0)} mục người nhận làm được.";

        if (blocked.Count > 0)
        {
            message += $" Có {blocked.Count} mục người nhận không làm được: {string.Join(", ", blocked)}.";
        }

        return message;
    }

    private async Task RecordQuotaReductionsAsync(WorkTask task, IReadOnlyList<TaskAssignment> assignments,
        Func<TaskAssignment, int, int?> newQuota, CancellationToken ct)
    {
        if (task.TaskType != TaskType.Recording) return;
        // Read the original team before assignment changes are saved. The tracker uses the same name order.
        var team = assignments.Any(a => a.TargetQty == null)
            ? (await tasks.GetRowAsync(task.TaskId, ct))?.Assignees : null;
        var legacy = team?.Select((a, index) => (a.UserId, Target: SplitQuotaAt(task.TargetQty, team.Count, index)))
            .ToDictionary(x => x.UserId, x => x.Target);
        Dictionary<long, int>? counts = null;
        for (var i = 0; i < assignments.Count; i++)
        {
            var assignment = assignments[i];
            var target = newQuota(assignment, i);
            var previous = assignment.TargetQty ?? legacy?.GetValueOrDefault(assignment.UserId);
            if (assignment.AssignmentStatus != AssignmentStatus.Active || assignment.FirstCompletedAt != null ||
                !(target > 0 && target < previous)) continue;
            counts ??= await tasks.GetAssigneeSubmittedAsync(task.TaskId, task.TaskType, ct);
            var count = counts.GetValueOrDefault(assignment.UserId);
            if (count >= target && count < previous) assignment.FirstCompletedAt = clock.GetUtcNow();
        }
    }

    private async Task<List<PersonDuty>> GetDutiesAsync(long? actor, bool admin, CancellationToken ct) =>
        await tasks.GetDutiesAsync(actor, admin, ct, await RoundsRequiredAsync(ct),
            await ReviewService.HideTiesNewerThanAsync(config, clock, ct));

    private Task<int> RoundsRequiredAsync(CancellationToken ct) =>
        config.GetIntAsync(ConfigKeys.ReviewRoundsRequired, ReviewRules.DefaultRoundsRequired, ct);

    private async Task<WorkTask> LoadEditableAsync(long taskId, CancellationToken ct)
    {
        var task = await tasks.GetForUpdateAsync(taskId, ct) ?? throw NotFound(taskId);

        if (task.Status == WorkTaskStatus.Cancelled)
        {
            throw new ConflictException("task_cancelled", $"Task #{taskId} đã bị huỷ, không sửa được nữa.");
        }

        return task;
    }

    /// <summary>
    /// Task đã Completed thì không giao/thêm/gỡ mục nữa — muốn làm tiếp thì Task Manager
    /// nâng chỉ tiêu qua PATCH để task tự mở lại. Update và Cancel dùng LoadEditableAsync riêng.
    /// </summary>
    private async Task<WorkTask> LoadMutableAsync(long taskId, CancellationToken ct)
    {
        var task = await LoadEditableAsync(taskId, ct);

        if (task.Status == WorkTaskStatus.Completed)
        {
            throw new ConflictException(
                "task_completed",
                $"Task #{taskId} đã hoàn thành. Muốn thêm việc thì nâng chỉ tiêu trước, task sẽ tự mở lại.");
        }

        return task;
    }

    /// <summary>
    /// Chỉ Task Manager sở hữu chiến dịch (wave.AssignedTo) hoặc Admin được sửa task.
    /// Task độc lập (wave_id NULL): người tạo, Task Manager được giao phụ trách hoặc Admin được sửa.
    /// callerId null nghĩa là caller cũ (test) — bỏ qua để tương thích ngược.
    /// </summary>
    private async Task EnsureWaveOwnerAsync(WorkTask task, long? callerId, bool isAdmin, CancellationToken ct)
    {
        if (!callerId.HasValue) return;
        if (isAdmin) return;

        if (!task.WaveId.HasValue)
        {
            if (task.CreatedBy != callerId.Value && task.AssignedManagerId != callerId.Value)
            {
                throw new ForbiddenException(
                    "task_not_owned",
                    $"Task #{task.TaskId} là task độc lập do người khác tạo nên bạn không sửa được.");
            }
            return;
        }

        var wave = await waves.GetAsync(task.WaveId.Value, ct)
            ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{task.WaveId}.");

        if (wave.AssignedTo != callerId.Value)
        {
            throw new ForbiddenException(
                "task_not_owned",
                $"Task #{task.TaskId} thuộc chiến dịch #{wave.WaveId} không giao cho bạn.");
        }
    }

    /// <summary>
    /// Người nhận task phải đang hoạt động và đúng vai: Speaker cho task thu âm,
    /// Reviewer cho task duyệt. Dùng chung cho tạo task, giao thêm và sửa phân công.
    /// </summary>
    private async Task<AppUser> EnsureEligibleAssigneeAsync(
        long userId, TaskType taskType, CancellationToken ct)
    {
        var requiredRole = taskType == TaskType.Review || taskType == TaskType.Video
            ? RoleName.Reviewer
            : RoleName.Speaker;
        var user = await tasks.GetUserWithRoleAsync(userId, ct)
                   ?? throw new NotFoundException("user_not_found", $"Không tìm thấy tài khoản #{userId}.");

        if (user.Email == AiReviewer.Email)
            throw new UnprocessableException("machine_not_assignable", "Tài khoản AI không nhận nhiệm vụ.");

        if (user.Status != UserStatus.Active)
        {
            throw new UnprocessableException("user_inactive", $"Tài khoản {user.Email} đang bị vô hiệu hoá.");
        }

        var roleIsEligible = taskType == TaskType.Contribution
            ? user.Role.RoleName is RoleName.Speaker or RoleName.Reviewer
            : user.Role.RoleName == requiredRole;
        if (!roleIsEligible)
        {
            var allowedRoles = taskType == TaskType.Contribution
                ? "Speaker hoặc Reviewer"
                : requiredRole.ToString();
            throw new UnprocessableException(
                "assignee_role_mismatch",
                $"Task {taskType} chỉ giao được cho {allowedRoles}, còn {user.Email} là {user.Role.RoleName}.");
        }

        return user;
    }


    /// <summary>
    /// Lưu thay đổi task, dịch lỗi thô của trigger PostgreSQL thành lỗi nghiệp vụ.
    /// </summary>
    private async Task SaveTasksAsync(CancellationToken ct)
    {
        try
        {
            await tasks.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (MapTriggerException(ex) is not null)
        {
            throw MapTriggerException(ex)!;
        }
    }

    private static AppException? MapTriggerException(DbUpdateException ex)
    {
        var message = ex.InnerException?.Message ?? ex.Message;

        if (message.Contains("no assigned task manager", StringComparison.OrdinalIgnoreCase)
            || message.Contains("must be the assigned task manager", StringComparison.OrdinalIgnoreCase))
        {
            return new UnprocessableException(
                "wave_not_assigned_to_manager",
                "Chiến dịch chưa được giao cho bạn nên chưa nhận task. Nhờ Admin giao chiến dịch trước.");
        }

        return null;
    }

    private async Task<TaskDetailDto> LoadDetailAsync(long taskId, CancellationToken ct, bool includeItems = true)
    {
        var now = clock.GetUtcNow();
        var row = await tasks.GetRowAsync(taskId, ct) ?? throw NotFound(taskId);
        var history = await tasks.GetAssignmentHistoryAsync(taskId, ct);
        List<TaskVideo> videos = row.TaskType == TaskType.Video
            ? await tasks.GetTaskVideoItemsAsync(taskId, ct)
            : [];

        IReadOnlyList<TaskItemDto> items = !includeItems ? [] :
            row.TaskType == TaskType.Recording
                ? [.. (await tasks.GetScriptItemsAsync(taskId, ct)).Select(i =>
                    new TaskItemDto(
                        i.ScriptId, i.Status.ToString(), Preview(i.Script.CsContent),
                        i.IncludedAt, i.AssigneeUserId, i.TaskScriptId))]
                : row.TaskType == TaskType.Contribution
                    ? [.. (await tasks.GetContributionItemsAsync(taskId, ct)).Select(s =>
                        new TaskItemDto(
                            s.ScriptId, s.Status.ToString(), Preview(s.CsContent), s.CreatedAt))]
                    : row.TaskType == TaskType.Video
                        ? [.. videos.Select(v => new TaskItemDto(
                            v.SourceVideoId.ToString(), v.Status.ToString(),
                            v.Video.Title ?? v.Video.YoutubeUrl, v.IncludedAt,
                            TranscriptReviewerUserId: v.TranscriptReviewerUserId,
                            TranscriptReviewerName: v.TranscriptReviewer?.FullName,
                            LabelsReviewerUserId: v.LabelsReviewerUserId,
                            LabelsReviewerName: v.LabelsReviewer?.FullName))]
                        : [.. (await tasks.GetRecordingItemsAsync(taskId, ct)).Select(i =>
                        new TaskItemDto(
                            i.RecordingId,
                            i.Status.ToString(),
                            i.RecordingPreview(),
                            i.IncludedAt))];

        var summary = row.ToListItem(now);
        if (row.TaskType == TaskType.Video)
        {
            var activeVideos = videos
                .Where(v => v.Status != TaskVideoStatus.Reassigned && v.Status != TaskVideoStatus.Cancelled)
                .ToList();
            var reviewers = activeVideos
                .SelectMany(v => new[] { v.TranscriptReviewer, v.LabelsReviewer })
                .Where(u => u is not null)
                .DistinctBy(u => u!.UserId)
                .Select(u => new TaskAssigneeDto(
                    u!.UserId,
                    u.FullName,
                    activeVideos.Count(v => v.TranscriptReviewerUserId == u.UserId || v.LabelsReviewerUserId == u.UserId),
                    activeVideos.Count(v => v.Status == TaskVideoStatus.Reviewed &&
                        (v.TranscriptReviewerUserId == u.UserId || v.LabelsReviewerUserId == u.UserId))))
                .ToList();
            summary = summary with { Assignees = reviewers, Reviewers = reviewers };
        }

        var recordingTaskId = row.TaskType == TaskType.Recording ? taskId : row.RecordingTaskId;
        var scheduled = recordingTaskId is long sourceId ? await tasks.ScheduledRecordingAsync(sourceId, ct) : null;
        return new TaskDetailDto(
            summary,
            [.. history.Select(a => new TaskAssignmentDto(
                a.AssignmentId, a.UserId, a.User.FullName, a.TargetQty, a.AssignmentStatus, a.AssignedAt, a.FirstCompletedAt))],
            items,
            row.ImportedQty,
            row.RecordingTaskId,
            row.ContributionTaskId)
        {
            RecordingStage = scheduled is null ? null : CurrentStage(scheduled, now),
            ReserveRemaining = row.TaskType==TaskType.Recording && includeItems ? items.Count(i=>i.Status=="Buffer") : null
        };
    }

    /// <summary>
    /// Kiểu timestamptz qua Npgsql CHỈ nhận DateTimeOffset có offset 0, nên phải đổi sang UTC.
    /// </summary>
    private static DateTimeOffset ToUtcFuture(DateTimeOffset deadline, DateTimeOffset now)
    {
        var utc = deadline.ToUniversalTime();

        if (utc <= now)
        {
            throw new UnprocessableException("deadline_in_past", "Hạn hoàn thành phải nằm trong tương lai.");
        }

        return utc;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Preview(string content)
    {
        string plain;
        try { plain = CodeSwitchText.Strip(content); }
        catch (FormatException) { plain = content; }

        return plain.Length <= 80 ? plain : plain[..77] + "...";
    }

    private static NotFoundException NotFound(long taskId) =>
        new("task_not_found", $"Không tìm thấy task #{taskId}.");

    private static NotFoundException ItemNotFound(long taskId, string itemId) =>
        new("task_item_not_found", $"Mục {itemId} không nằm trong task #{taskId}.");

    private static ConflictException ItemNotRemovable(string itemId, string status) =>
        new("task_item_not_removable",
            $"Mục {itemId} đã ở trạng thái {status}, không gỡ được — gỡ đi là mất dấu công việc đã làm.");
}
