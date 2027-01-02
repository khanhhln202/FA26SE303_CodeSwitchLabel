using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Reviews;
using CodeSwitchLabel.Services.WorkTasks;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Implementations;

internal static class ReviewMapper
{
    public static ReviewDto ToDto(this Review v, bool includeReviewer) =>
        new(v.ReviewId,
            v.ReviewRound,
            includeReviewer ? v.ReviewerId : null,
            v.Decision,
            v.IsBlind,
            v.Comment,
            [.. v.RejectionReasons.Select(rr =>
                new ReviewReasonDto(rr.Reason.ReasonCode, rr.Reason.Category, rr.Reason.Description))],
            v.ReviewedAt,
            v.ChecklistVersion,
            DeserializeChecklist(v.ChecklistResults));

    private static IReadOnlyDictionary<string, bool?>? DeserializeChecklist(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<Dictionary<string, bool?>>(json); }
        catch (JsonException) { return null; }
    }
}

public class ReviewService(
    IReviewRepository reviews,
    ITaskRepository tasks,
    CodeSwitchLabelDbContext db,
    IRecordingRepository recordings,
    IScriptRepository scripts,
    IObjectStorage storage,
    ISystemConfigService config,
    ITaskProgressTracker taskTracker,
    ITaskService taskService,
    TimeProvider clock,
    ILogger<ReviewService> logger) : IReviewService
{
    public async Task<ReviewChecklistDto> GetChecklistAsync(CancellationToken ct = default) =>
        ReviewChecklist.Build(await config.GetAllAsync(ct));

    public async Task<NextReviewDto?> GetNextAsync(
        long reviewerId, long? taskId, long? speakerId, bool random, CancellationToken ct = default)
    {
        if (taskId.HasValue && !await reviews.IsActiveReviewTaskOfAsync(taskId.Value, reviewerId, ct))
        {
            throw new ForbiddenException(
                "task_not_reviewable", $"Task #{taskId} không phải task duyệt đang giao cho bạn.");
        }

        if (taskId.HasValue && await db.WorkTasks.AnyAsync(t =>
            t.TaskId == taskId && t.RecordingTaskId != null, ct))
        {
            speakerId = null;
            random = true;
        }

        var roundsRequired = await RoundsRequiredAsync(ct);

        var recording = await reviews.GetNextForReviewerAsync(
            reviewerId, taskId, speakerId, random, roundsRequired,
            await HideTiesNewerThanAsync(ct), ct);

        if (recording is null) return null;

        var siblings = await reviews.GetByScriptAsync(recording.ScriptId, recording.SpeakerId, ct);
        var existing = siblings.Single(r => r.RecordingId == recording.RecordingId).Reviews;

        return await BuildPayloadAsync(recording, siblings, existing.Count, roundsRequired, reviewerId, ct);
    }

    public async Task<PagedResult<TaskReviewItemDto>> GetTaskRecordingsAsync(
        long taskId, long reviewerId, TaskReviewQuery query, CancellationToken ct = default)
    {
        var isActive = await reviews.IsActiveReviewTaskOfAsync(taskId, reviewerId, ct);
        var isAssignedVideoTask = await reviews.IsVideoReviewTaskOfAsync(taskId, reviewerId, ct);

        // History remains readable when the assignment no longer accepts votes.
        if (!isActive && !isAssignedVideoTask && !await reviews.IsReviewTaskOfAsync(taskId, reviewerId, ct))
        {
            throw new ForbiddenException(
                "task_not_reviewable", $"Task #{taskId} không phải task duyệt đang giao cho bạn.");
        }

        var roundsRequired = await RoundsRequiredAsync(ct);

        List<TaskReviewRow> rows;
        int total;
        List<TaskReviewPairKey>? thuTuCap = null;

        // Cùng một mốc cho cả hai nhánh VÀ cho GET next: đọc hai lần ở hai thời điểm thì mốc
        // lệch nhau vài mili giây, đủ để một bản ghi hiện ở chỗ này mà mất ở chỗ kia.
        var anHoaMoiHon = await HideTiesNewerThanAsync(ct);

        if (query.GroupBy == TaskReviewGrouping.Pair)
        {
            (rows, total, thuTuCap) = await reviews.GetTaskReviewPairsAsync(
                taskId, reviewerId, query.OnlyReviewable, roundsRequired, anHoaMoiHon,
                query.Page, query.PageSize,
                query.ToSort<TaskReviewSortField>(), ct);
        }
        else
        {
            (rows, total) = await reviews.GetTaskReviewRowsAsync(
                taskId, reviewerId, query.OnlyReviewable, roundsRequired, anHoaMoiHon,
                query.Page, query.PageSize,
                query.ToSort<TaskReviewSortField>(), ct);
        }

        // Một lần lấy đủ hai bản của mọi cặp câu trên trang, thay vì gọi N lần cho từng dòng.
        // Ưu tiên bản đang hiệu lực, sau đó mới lấy lần thu gần nhất.
        var pairs = (await reviews.GetSummariesByScriptsAsync(
                [.. rows.Select(r => r.ScriptId).Distinct()], reviewerId, taskId, ct))
            .GroupBy(r => (r.SpeakerId, r.ScriptId))
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(r => r.Status is RecordingStatus.PendingReview or RecordingStatus.Approved)
                    .ThenByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId)
                    .GroupBy(r => r.SentenceVariant)
                    .ToDictionary(v => v.Key, v => v.First()));

        // Gom theo cặp: mỗi cặp một dòng, mang bản ĐANG CẦN TAY người duyệt. Bản kia nằm ở
        // `sibling` với đủ trạng thái riêng của nó. Trước đây mỗi bản một dòng, nên màn hình
        // vẽ mỗi dòng thành một thẻ cặp là cặp nào cũng hiện hai lần, nội dung y hệt.
        if (thuTuCap is not null)
        {
            var theoCap = rows.GroupBy(r => (r.SpeakerId, r.ScriptId))
                .ToDictionary(g => g.Key, g => g.ToList());

            rows = [.. thuTuCap
                .Where(cap => theoCap.ContainsKey((cap.SpeakerId, cap.ScriptId)))
                .Select(cap => ChonBanDaiDien(
                    theoCap[(cap.SpeakerId, cap.ScriptId)], reviewerId, roundsRequired))];
        }

        var items = rows
            .Select(x =>
            {
                var other = x.SentenceVariant == SentenceVariant.CodeSwitching
                    ? SentenceVariant.PureVietnamese
                    : SentenceVariant.CodeSwitching;
                var hasQcFailedSibling = pairs.TryGetValue((x.SpeakerId, x.ScriptId), out var pair)
                    && pair.TryGetValue(other, out var sibling)
                    && sibling.Status == RecordingStatus.QcFailed;

                return new TaskReviewItemDto(
                    x.RecordingId,
                    x.SpeakerId,
                    x.ScriptId,
                    x.SentenceVariant,
                    CodeSwitchText.Strip(x.ScriptTagged),
                    x.DurationSec,
                    x.Status,
                    x.QueueStatus,
                    x.ReviewsDone,
                    roundsRequired,
                    x.MyReviewDone,
                    ReviewRules.BlockerFor(
                        x.SpeakerId == reviewerId, x.MyReviewDone, x.Status, x.ReviewsDone,
                        roundsRequired, hasQcFailedSibling,
                        inQueue: isActive && x.WithinQuota && x.QueueStatus == TaskRecordingStatus.Queued),
                    pair is not null && pair.TryGetValue(other, out sibling)
                        ? new ReviewSiblingDto(
                            sibling.RecordingId, sibling.SentenceVariant,
                            CodeSwitchText.Strip(sibling.ScriptTagged),
                            sibling.Status, sibling.ReviewsDone,
                            sibling.MyReviewDone,
                            ReviewRules.BlockerFor(
                                x.SpeakerId == reviewerId, sibling.MyReviewDone,
                                sibling.Status, sibling.ReviewsDone, roundsRequired,
                                x.Status == RecordingStatus.QcFailed, inQueue: isActive && sibling.InQueue))
                        : null);
            })
            .ToList();

        return new PagedResult<TaskReviewItemDto>(items, query.Page, query.PageSize, total);
    }

    public async Task<TaskDetailDto> GetTaskAsync(
        long taskId, long reviewerId, CancellationToken ct = default)
    {
        if (!await reviews.IsReviewTaskOfAsync(taskId, reviewerId, ct) &&
            !await reviews.IsVideoReviewTaskOfAsync(taskId, reviewerId, ct))
            throw new ForbiddenException(
                "task_not_reviewable", $"Task #{taskId} không phải task duyệt được giao cho bạn.");

        var members = await reviews.GetRetakeGroupAsync(taskId, reviewerId, ct);
        var detail = members.Count == 0 ? await taskService.GetAsync(taskId, ct: ct)
            : await LoadRetakesAsync(members, reviewerId, ct);
        if (detail.RecordingTaskId == null) return detail;
        var ids = members.Select(m => m.TaskId).ToArray();
        var stats = await Participation.LoadAsync(db, ids.Length > 0 ? ids : [taskId], ct, combine: true);
        return detail with { Summary = detail.Summary with
        {
            Assignees = detail.Summary.Assignees.Select(a => a.UserId == reviewerId
                ? Participation.Apply(stats, taskId, a) : a).ToList()
        }};
    }

    private async Task<TaskDetailDto> LoadRetakesAsync(
        List<ReviewTaskProgress> members, long reviewerId, CancellationToken ct)
    {
        var ids = members.Select(m => m.TaskId).ToArray();
        var rows = (await tasks.GetRowsAsync(ids, ct)).ToDictionary(r => r.TaskId);
        var histories = (await tasks.GetAssignmentHistoryAsync(ids, ct)).ToLookup(a => a.TaskId);
        var recordings = (await tasks.GetRecordingItemsAsync(ids, ct)).ToLookup(i => i.TaskId);
        var now = clock.GetUtcNow();

        // Read member details in batches: TaskService.GetAsync would lock every child row.
        var details = members.Select(member =>
        {
            var row = rows.TryGetValue(member.TaskId, out var found)
                ? found
                : throw new NotFoundException("task_not_found", $"Không tìm thấy task #{member.TaskId}.");
            return new TaskDetailDto(
                row.ToListItem(now),
                [.. histories[member.TaskId].Select(a => new TaskAssignmentDto(
                    a.AssignmentId, a.UserId, a.User.FullName, a.TargetQty, a.AssignmentStatus, a.AssignedAt, a.FirstCompletedAt))],
                [.. recordings[member.TaskId].Select(i => new TaskItemDto(
                    i.RecordingId, i.Status.ToString(), i.RecordingPreview(), i.IncludedAt))],
                row.ImportedQty, row.RecordingTaskId, row.ContributionTaskId);
        }).ToList();

        var first = details[0];
        if (rows[members[0].TaskId].RecordingTaskId is long sourceId &&
            await tasks.ScheduledRecordingAsync(sourceId, ct) is { } scheduled)
            first = first with { RecordingStage = TaskService.CurrentStage(scheduled, now) };

        var group = CombineRetakes(members);
        var progress = first.Summary.Progress with
        {
            TargetQty = group.TargetQty, Done = group.Done,
            Percent = TaskStateMachine.ReviewerPercent(group.Done, group.TargetQty),
            Submitted = details.Sum(d => d.Summary.Progress.Submitted),
            UsableItems = details.Sum(d => d.Summary.Progress.UsableItems),
            TotalItems = details.Sum(d => d.Summary.Progress.TotalItems)
        };
        return first with
        {
            Summary = first.Summary with
            {
                Progress = progress,
                Status = details.Any(d => d.Summary.Status == WorkTaskStatus.InProgress)
                    ? WorkTaskStatus.InProgress : first.Summary.Status,
                Assignees = details.SelectMany(d => d.Summary.Assignees)
                    .GroupBy(a => a.UserId)
                    .Select(g => g.First() with { TargetQty = g.Key == reviewerId ? group.TargetQty : g.Sum(a => a.TargetQty ?? 0),
                        Done = g.Sum(a => a.Done), Failed = g.Sum(a => a.Failed) }).ToList()
            },
            Assignments = [.. details.SelectMany(d => d.Assignments)],
            Items = [.. details.SelectMany(d => d.Items).DistinctBy(i => i.Id)],
            ImportedQty = details.Sum(d => d.ImportedQty)
        };
    }

    private async Task EnsureReviewStageAsync(Recording recording, CancellationToken ct)
    {
        if (recording.TaskId is long id && await reviews.IsReviewStageBlockedAsync(id, ct))
            throw new ConflictException("review_stage_closed", "Nhiệm vụ chưa mở hoặc đã đóng giai đoạn duyệt.");
    }

    public async Task<NextReviewDto> GetForReviewAsync(
        string recordingId, long reviewerId, CancellationToken ct = default)
    {
        var recording = await reviews.GetWithScriptAsync(recordingId, ct)
                        ?? throw new NotFoundException(
                            "recording_not_found", $"Không tìm thấy bản ghi {recordingId}.");

        await EnsureReviewStageAsync(recording, ct);
        var siblings = await reviews.GetByScriptAsync(recording.ScriptId, recording.SpeakerId, ct);
        var existing = siblings.Single(r => r.RecordingId == recordingId).Reviews;
        var roundsRequired = await RoundsRequiredAsync(ct);
        var siblingQcFailed = HasQcFailedSibling(recording, siblings);

        var blocker = ReviewRules.BlockerFor(
            recording.SpeakerId == reviewerId,
            existing.Any(v => v.ReviewerId == reviewerId),
            recording.Status,
            existing.Count,
            roundsRequired,
            siblingQcFailed);

        // Tách mã lỗi theo từng lý do, trùng với mã mà POST reviews trả về, để FE xử lý một kiểu
        // cho cả hai chỗ: 403 là không có quyền, 409 là người khác đã làm trước.
        switch (blocker)
        {
            case ReviewBlocker.OwnRecording:
                throw new ForbiddenException(
                    "self_review_forbidden", "Bạn không được duyệt bản ghi do chính mình thu.");

            case ReviewBlocker.AlreadyReviewedByMe:
                throw new ConflictException(
                    "already_reviewed",
                    $"Bạn đã duyệt bản ghi {recordingId} rồi. Mỗi người chỉ được duyệt một lần.");

            case ReviewBlocker.NotPendingReview:
                throw new ConflictException(
                    "recording_not_reviewable",
                    $"Bản ghi {recordingId} đang ở trạng thái {recording.Status}, không còn chờ duyệt.");

            case ReviewBlocker.RoundsFull:
                throw new ConflictException(
                    "no_more_rounds", $"Bản ghi {recordingId} đã đủ {roundsRequired} lượt duyệt.");

            case ReviewBlocker.PairQcFailed:
                throw new ConflictException(
                    "pair_qc_failed",
                    "Bản còn lại của cặp bị lỗi chất lượng; cần thu lại bản lỗi trước khi duyệt cặp câu.");
        }

        if (await db.TaskRecordings.AnyAsync(q => q.RecordingId == recordingId &&
            q.Task.RecordingTaskId != null && q.Status == TaskRecordingStatus.Queued, ct))
            await ResolveTaskAsync(null, reviewerId, recordingId, ct, lockQuota: false);
        return await BuildPayloadAsync(recording, siblings, existing.Count, roundsRequired, reviewerId, ct);
    }

    public async Task<SubmitReviewResult> SubmitAsync(
        string recordingId, long reviewerId, SubmitReviewRequest request, CancellationToken ct = default)
    {
        try
        {
            return await SubmitCoreAsync(recordingId, reviewerId, request, ct);
        }
        catch (AppException ex)
        {
            // Chẩn đoán ca "tạo comment/duyệt không được": ghi đủ ngữ cảnh (ai, bản nào,
            // quyết định gì, mã lỗi gì) để tra log thay vì phải hỏi lại đang ở màn hình
            // nào và dùng role nào.
            logger.LogWarning(ex,
                "Từ chối lượt duyệt: recording {RecordingId}, reviewer {ReviewerId}, decision {Decision}, task {TaskId}: {Code}",
                recordingId, reviewerId, request.Decision, request.TaskId, ex.Code);
            throw;
        }
    }

    private async Task<SubmitReviewResult> SubmitCoreAsync(
        string recordingId, long reviewerId, SubmitReviewRequest request, CancellationToken ct)
    {
        var decision = request.Decision!.Value;

        ValidateChecklist(request, decision);

        var codes = NormalizeReasonCodes(request.RejectionReasonCodes);

        // Kiểm phần không cần database trước, trước cả khi mở transaction.
        if (decision == ReviewDecision.Rejected && codes.Length == 0)
        {
            throw new UnprocessableException(
                "rejection_reason_required", "Từ chối bản ghi thì phải chọn ít nhất một lý do.");
        }

        if (decision == ReviewDecision.Approved && codes.Length > 0)
        {
            throw new UnprocessableException(
                "reasons_not_allowed", "Duyệt đạt thì không được kèm lý do từ chối.");
        }

        List<RejectionReason> reasons = codes.Length == 0 ? [] : await LoadActiveReasonsAsync(codes, ct);
        var roundsRequired = await RoundsRequiredAsync(ct);

        // Lỗi ném ra ở bất kỳ đâu bên dưới → transaction bị huỷ khi thoát khối, không ghi gì cả.
        await using var transaction = await reviews.BeginTransactionAsync(ct);

        var recording = await reviews.LockRecordingAsync(recordingId, ct)
                        ?? throw new NotFoundException(
                            "recording_not_found", $"Không tìm thấy bản ghi {recordingId}.");

        if (recording.Status != RecordingStatus.PendingReview)
        {
            throw new ConflictException(
                "recording_not_reviewable",
                $"Bản ghi {recordingId} đang ở trạng thái {recording.Status}, không còn chờ duyệt.");
        }

        await EnsureReviewStageAsync(recording, ct);
        var pairRecordings = await reviews.GetByScriptAsync(recording.ScriptId, recording.SpeakerId, ct);
        if (HasQcFailedSibling(recording, pairRecordings))
        {
            throw new ConflictException(
                "pair_qc_failed",
                "Bản còn lại của cặp bị lỗi chất lượng; cần thu lại bản lỗi trước khi duyệt cặp câu.");
        }

        // Kiểm ở đây để trả lỗi rõ ràng. Trigger trg_review_no_self dưới database là lưới chắn cuối.
        if (recording.SpeakerId == reviewerId)
        {
            throw new ForbiddenException("self_review_forbidden", "Bạn không được duyệt bản ghi do chính mình thu.");
        }

        var previous = pairRecordings.Single(r => r.RecordingId == recordingId).Reviews;
        if (previous.Any(v => v.ReviewerId == reviewerId))
        {
            throw new ConflictException(
                "already_reviewed",
                $"Bạn đã duyệt bản ghi {recordingId} rồi. Mỗi người chỉ được duyệt một lần.");
        }

        // Recheck under the recording lock. AI may only cast the deciding third vote.
        if (request.IsMachineVote && (roundsRequired != 3 || previous.Count != 2 ||
            previous.Count(v => v.Decision == ReviewDecision.Approved) != 1))
            throw new ConflictException("ai_review_not_tiebreak", "AI chỉ phân xử khi hai người duyệt bất đồng.");

        var round = ReviewRules.NextRound(previous.Count);

        if (round > roundsRequired)
        {
            throw new ConflictException(
                "no_more_rounds", $"Bản ghi {recordingId} đã đủ {roundsRequired} lượt duyệt.");
        }

        // Khoá hàng ở trên chỉ bảo đảm hai người không ghi CÙNG LÚC; nó không biết người đến sau
        // đang nhìn thấy vòng mấy. Thiếu bước so này thì quyết định của họ bị ghi sang vòng khác.
        if (request.ExpectedRound != round)
        {
            throw new ConflictException(
                "round_changed",
                $"Bản ghi {recordingId} đã chuyển sang vòng {round} trong lúc bạn duyệt vòng {request.ExpectedRound}. " +
                "Hãy lấy lại bản ghi.");
        }

        // Settle the human queue item, but never attribute an AI vote to its panel.
        var taskRecording = request.IsMachineVote
            ? (await reviews.GetQueuedItemsAsync(recordingId, ct))
                .FirstOrDefault(q => previous.Any(v => v.TaskId == q.TaskId))
            : await ResolveTaskAsync(request.TaskId, reviewerId, recordingId, ct);

        var review = new Review
        {
            RecordingId = recordingId,
            ReviewerId = reviewerId,
            TaskId = request.IsMachineVote ? null : taskRecording?.TaskId,
            ReviewRound = (short)round,
            Decision = decision,
            IsBlind = await config.GetBoolAsync(ConfigKeys.ReviewDefaultBlind, true, ct),
            Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim(),
            ChecklistVersion = request.ChecklistVersion,
            ChecklistResults = JsonSerializer.Serialize(request.ChecklistResults),
            ReviewedAt = clock.GetUtcNow(),
            RejectionReasons = [.. reasons.Select(r => new ReviewRejectionReason { ReasonId = r.ReasonId })]
        };

        reviews.Add(review);

        await reviews.SaveChangesAsync(ct);

        // KHÔNG tự đặt trạng thái bản ghi: trigger trg_review_majority của database vừa làm việc đó
        // nếu đã đủ lượt. Đọc lại để biết kết quả — thực thể đang theo dõi vẫn giữ giá trị cũ.
        var status = await reviews.GetRecordingStatusAsync(recordingId, ct);

        // Lô chỉ coi là XONG với bản ghi này khi không còn ai trong lô duyệt được nữa — mọi
        // người nhận lô đã bỏ phiếu, hoặc bản ghi đã chốt.
        //
        // Trước đây đánh 'reviewed' ngay lượt đầu. Lô giao cho một người thì không sao, nhưng
        // lô giao cho ba người thì người thứ hai gửi kèm taskId sẽ bị GetQueuedTaskRecordingAsync
        // chặn, nên bản ghi mắc kẹt ở 1/3 và không bao giờ chốt — trong khi danh sách của chính
        // lô đó vẫn liệt kê bản ghi là duyệt được. Đồng thời tiến độ lô đếm số dòng 'reviewed'
        // nên lô bị tính đủ chỉ tiêu và tự chuyển 'completed' khi mới có phiếu vòng 1.
        if (taskRecording is not null &&
            (status != RecordingStatus.PendingReview ||
             !await reviews.HasEligibleReviewerLeftAsync(
                 taskRecording.TaskId, recordingId, recording.SpeakerId, ct)))
        {
            taskRecording.Status = TaskRecordingStatus.Reviewed;
            await reviews.SaveChangesAsync(ct);
        }

        await taskTracker.OnReviewSubmittedAsync(recording, status, taskRecording?.TaskId, ct);

        // Từ chối là từ chối CẢ CẶP. Bản còn lại cũng phải thu lại, nếu không người đọc chỉ
        // thu một nửa và cặp vẫn không dùng được: bộ dữ liệu cần cả câu chen tiếng Anh lẫn
        // câu thuần Việt tương đương, cùng một giọng, mới thành một mẫu.
        if (status == RecordingStatus.Rejected)
        {
            await LoaiBanConLaiCuaCapAsync(recording, reviewerId, ct);
        }

        if (transaction is not null) await transaction.CommitAsync(ct);

        return new SubmitReviewResult(
            review.ReviewId, round, roundsRequired, previous.Count + 1,
            status, status != RecordingStatus.PendingReview);
    }

    private static void ValidateChecklist(SubmitReviewRequest request, ReviewDecision decision)
    {
        if (!string.Equals(request.ChecklistVersion, ReviewChecklist.CurrentVersion, StringComparison.Ordinal))
        {
            throw new ConflictException(
                "review_checklist_changed",
                "Checklist đã được cập nhật. Tải lại tiêu chí trước khi gửi phiếu.");
        }

        var answers = request.ChecklistResults;
        var required = request.IsMachineVote
            ? ReviewChecklist.MachineItemIds
            : ReviewChecklist.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);

        if (answers is null || answers.Count != required.Count ||
            answers.Keys.Any(id => !required.Contains(id)) ||
            required.Any(id => !answers.TryGetValue(id, out var result) || !result.HasValue))
        {
            throw new UnprocessableException(
                "review_checklist_incomplete",
                "Phải đánh dấu đạt hoặc không đạt cho mọi tiêu chí checklist bắt buộc.");
        }

        var hasFailure = answers.Values.Any(result => result == false);
        if ((decision == ReviewDecision.Approved && hasFailure) ||
            (decision == ReviewDecision.Rejected && !hasFailure))
        {
            throw new UnprocessableException(
                "review_checklist_decision_mismatch",
                "Phiếu duyệt phải có tất cả tiêu chí đạt; phiếu từ chối phải có ít nhất một tiêu chí không đạt.");
        }
    }

    public async Task<RejectAudioResult> RejectAudioAsync(
        string recordingId, long reviewerId, RejectAudioRequest request, CancellationToken ct = default)
    {
        var codes = NormalizeReasonCodes(request.RejectionReasonCodes);
        if (codes.Length == 0)
        {
            throw new UnprocessableException(
                "rejection_reason_required", "Bỏ audio thì phải chọn ít nhất một lý do.");
        }

        await using var transaction = await reviews.BeginTransactionAsync(ct);

        var recording = await reviews.LockRecordingAsync(recordingId, ct)
                        ?? throw new NotFoundException(
                            "recording_not_found", $"Không tìm thấy bản ghi {recordingId}.");

        EnsureReviewable(recording, reviewerId);
        await EnsureReviewStageAsync(recording, ct);

        var reasons = await LoadActiveReasonsAsync(codes, ct);

        var taskRecording = await ResolveTaskAsync(
            request.TaskId, reviewerId, recordingId, ct);

        // Chỉ xoá AUDIO. Câu văn bản giữ nguyên status 'validated', và câu quay về
        // hàng đợi ghi âm. Bản 'rejected' không chặn ai: người cũ thu lại được, và
        // Speaker khác vẫn có bản riêng trên cùng cặp câu.
        recording.Status = RecordingStatus.Rejected;

        if (taskRecording is not null) taskRecording.Status = TaskRecordingStatus.Reviewed;

        // Ghi lại lý do loại. Cố ý KHÔNG thêm hàng `review`: đây là quyết định dứt điểm,
        // không phải phiếu bầu — thêm vào sẽ lệch bộ đếm 3 lượt và kích hoạt
        // trg_review_majority, có thể kéo câu về hàng đợi duyệt nội dung ngoài ý muốn.
        recording.DiscardedAt = clock.GetUtcNow();
        recording.DiscardedBy = reviewerId;
        recording.DiscardNote = BuildDiscardNote(reasons, request.Comment);

        await reviews.SaveChangesAsync(ct);

        await taskTracker.OnRecordingReturnedAsync(recording, taskRecording?.TaskId, ct);
        if (taskRecording?.Task.RecordingTaskId != null)
            await LoaiBanConLaiCuaCapAsync(recording, reviewerId, ct);

        if (transaction is not null) await transaction.CommitAsync(ct);

        return new RejectAudioResult(recordingId, recording.ScriptId, recording.SpeakerId, recording.Status);
    }

    public async Task<DiscardPairResult> DiscardPairAsync(
        string recordingId, long reviewerId, DiscardPairRequest request, CancellationToken ct = default)
    {
        var codes = NormalizeReasonCodes(request.RejectionReasonCodes);
        if (codes.Length == 0)
        {
            throw new UnprocessableException(
                "rejection_reason_required", "Xoá cặp câu thì phải chọn ít nhất một lý do.");
        }

        await using var transaction = await reviews.BeginTransactionAsync(ct);

        var target = await recordings.GetAsync(recordingId, ct)
                     ?? throw new NotFoundException("recording_not_found", $"Không tìm thấy bản ghi {recordingId}.");
        var script = await scripts.GetForUpdateAsync(target.ScriptId, ct)
                     ?? throw NotFoundException.Script(target.ScriptId);
        if (await recordings.LockAndCheckDatasetMembershipAsync(target.ScriptId, ct))
            throw new ConflictException("recording_locked_in_dataset",
                "Không thể xoá câu có bản ghi trong dataset đã phát hành hoặc lưu trữ.");

        var recording = await reviews.LockRecordingAsync(recordingId, ct)
                        ?? throw new NotFoundException(
                            "recording_not_found", $"Không tìm thấy bản ghi {recordingId}.");

        EnsureReviewable(recording, reviewerId);
        await EnsureReviewStageAsync(recording, ct);

        var reasons = await LoadActiveReasonsAsync(codes, ct);

        await ResolveTaskAsync(null, reviewerId, recordingId, ct);

        // Xoá mềm: câu chuyển sang 'deactivated' nên trigger fn_script_queue_sync rút nó
        // khỏi MỌI chặng — không ai nhận lại được nữa, không quay vòng trong kho.
        script.Status = ScriptStatus.Deactivated;
        script.UpdatedAt = clock.GetUtcNow();

        var removed = await recordings.MarkAllRejectedAsync(recording.ScriptId, ct);

        recording.DiscardedAt = clock.GetUtcNow();
        recording.DiscardedBy = reviewerId;
        recording.DiscardNote = BuildDiscardNote(reasons, request.Comment);

        await taskTracker.OnPairDiscardedAsync(recording.ScriptId, ct);

        if (transaction is not null) await transaction.CommitAsync(ct);

        return new DiscardPairResult(recordingId, recording.ScriptId, script.Status, removed);
    }

    /// <summary>
    /// Loại nốt bản còn lại khi một bản của cặp đã bị từ chối để Speaker thu lại cả cặp.
    ///
    /// Không ghi thêm phiếu duyệt nào cho bản đó — đây là hệ quả của quyết định đã có, không
    /// phải một lá phiếu mới; thêm phiếu sẽ làm lệch bộ đếm vòng và kích hoạt lại trigger chốt
    /// đa số. Giữ dòng bản ghi cùng thông tin người gỡ và lý do, rồi mở lại mục trong gói.
    ///
    /// Bản còn lại đang trống (chưa thu, hoặc đã bị loại trước đó) thì không có gì để làm.
    /// </summary>
    private async Task LoaiBanConLaiCuaCapAsync(
        Recording recording, long reviewerId, CancellationToken ct)
    {
        var banConLai = recording.SentenceVariant == SentenceVariant.CodeSwitching
            ? SentenceVariant.PureVietnamese
            : SentenceVariant.CodeSwitching;

        var kia = await recordings.GetActiveTakeAsync(
            recording.ScriptId, banConLai, recording.SpeakerId, ct);
        if (kia is null) return;

        kia.Status = RecordingStatus.Rejected;
        kia.DiscardedAt = clock.GetUtcNow();
        kia.DiscardedBy = reviewerId;
        kia.DiscardNote = $"Loại theo cặp: bản {recording.RecordingId} bị từ chối nên thu lại cả cặp.";

        await recordings.SaveChangesAsync(ct);

        await taskTracker.OnRecordingReturnedAsync(kia, kia.TaskId, ct);
    }

    /// <summary>Gộp mã lý do và bình luận thành một chuỗi để lưu vào cột discard_note.</summary>
    private static string BuildDiscardNote(IReadOnlyList<RejectionReason> reasons, string? comment)
    {
        var codes = string.Join(", ", reasons.Select(r => r.ReasonCode));
        var text = string.IsNullOrWhiteSpace(comment) ? codes : $"{codes} — {comment.Trim()}";
        return text.Length <= 1000 ? text : text[..1000];
    }

    /// <summary>Điều kiện chung cho hai nút xử lý bản ghi đang chờ.</summary>
    private static void EnsureReviewable(Recording recording, long reviewerId)
    {
        if (recording.Status != RecordingStatus.PendingReview)
        {
            throw new ConflictException(
                "recording_not_reviewable",
                $"Bản ghi {recording.RecordingId} đang ở trạng thái {recording.Status}, không xử lý được nữa.");
        }

        if (recording.SpeakerId == reviewerId)
        {
            throw new ForbiddenException(
                "self_review_forbidden", "Bạn không được duyệt bản ghi do chính mình thu.");
        }
    }

    public async Task<IReadOnlyList<ReviewDto>> GetHistoryAsync(
        string recordingId, long viewerId, ViewerRole role, CancellationToken ct = default)
    {
        var recording = await recordings.GetAsync(recordingId, ct);

        // Speaker hỏi bản không phải của mình thì trả 404 như thể không tồn tại.
        if (recording is null || (role == ViewerRole.Speaker && recording.SpeakerId != viewerId))
        {
            throw new NotFoundException("recording_not_found", $"Không tìm thấy bản ghi {recordingId}.");
        }

        var all = await reviews.GetReviewsAsync(recordingId, ct);
        var isFinal = recording.Status is RecordingStatus.Approved or RecordingStatus.Rejected;

        IEnumerable<Review> visible = role switch
        {
            ViewerRole.Manager => all,

            // Mọi vòng đều duyệt mù, nên khi bản ghi còn đang duyệt thì Reviewer chỉ thấy lượt của mình.
            ViewerRole.Reviewer => isFinal ? all : all.Where(v => v.ReviewerId == viewerId),

            // Speaker chỉ thấy kết quả sau khi đã chốt, để biết vì sao bị từ chối mà thu lại cho đúng.
            ViewerRole.Speaker => isFinal ? all : [],

            _ => []
        };

        // Speaker không được biết ai đã duyệt bản của mình.
        return [.. visible.Select(v => v.ToDto(includeReviewer: role != ViewerRole.Speaker))];
    }

    private static ReviewTaskProgress CombineRetakes(IEnumerable<ReviewTaskProgress> members)
    {
        var first = members.MinBy(m => m.TaskId)!;
        if (first.RetakeRootId == null) return first;
        return first with
        {
            TargetQty = members.Sum(m => m.TargetQty),
            Done = members.Sum(m => m.Done)
        };
    }

    public async Task<ReviewerProgressDto> GetProgressAsync(long reviewerId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var tasks = (await reviews.GetActiveTaskProgressAsync(reviewerId, now, ct))
            .GroupBy(t => (t.RetakeRootId, SingleId: t.RetakeRootId == null ? t.TaskId : 0))
            .Select(CombineRetakes)
            .Concat(await reviews.GetActiveContributionTaskProgressAsync(reviewerId, now, ct))
            .Concat(await reviews.GetActiveVideoTaskProgressAsync(reviewerId, now, ct))
            .ToList();

        var items = tasks
            .Select(t => new ReviewTaskProgressDto(
                t.TaskId,
                t.Description,
                t.TargetQty,
                t.Done,
                WorkTasks.TaskStateMachine.ReviewerPercent(t.Done, t.TargetQty),
                t.Deadline,
                t.Deadline.HasValue ? Math.Round((t.Deadline.Value - now).TotalHours, 1) : null,
                t.Deadline.HasValue && t.Deadline.Value < now)
            {
                TaskType = t.TaskType,
                Stage = t.Stage,
                RecordingTaskId = t.RecordingTaskId,
                ContributionTaskId = t.ContributionTaskId
            })
            .ToList();

        return new ReviewerProgressDto(await reviews.CountReviewsByAsync(reviewerId, ct), items);
    }

    // ----------------------------------------------------------------- nội bộ

    /// <summary>
    /// Dữ liệu một Reviewer cần để duyệt: câu đối chiếu và link nghe tạm. Dùng chung cho bản do
    /// hệ thống phát (GET next) và bản người ta tự chọn trong task — hai đường vào phải trả y như nhau.
    /// Kèm luôn cặp câu đầy đủ (bản cs + bản vi) để người duyệt nghe được cả hai với một lần gọi.
    /// </summary>
    private async Task<NextReviewDto> BuildPayloadAsync(
        Recording recording, List<Recording> siblings, int reviewsSoFar, int roundsRequired, long reviewerId, CancellationToken ct)
    {
        var key = storage.GetObjectKey(recording.CloudLink);

        if (key is null)
        {
            throw new UnprocessableException(
                "external_recording",
                $"Bản ghi {recording.RecordingId} trỏ tới kho lưu trữ khác, không nghe được qua hệ thống.");
        }

        var (url, expiresAt) = await storage.GetDownloadUrlAsync(key, ct);

        // Bản cs đọc câu chen tiếng Anh, bản vi đọc câu thuần Việt — đưa đúng câu cần đối chiếu.
        var tagged = TextOf(recording);

        // Only feedback from the original task is visible during blind re-review.
        List<RetakeFeedback>? reasons = null;
        if (recording.TaskId is long taskId &&
            await db.WorkTasks.Where(t => t.TaskId == taskId && t.ChildKind == "Retake")
                .Select(t => t.ParentTaskId).SingleOrDefaultAsync(ct) is long root)
        {
            var feedback = await RetakeFeedbackQuery.LoadAsync(db, root, recording.SpeakerId, [recording.ScriptId], ct);
            reasons = feedback.GetValueOrDefault(recording.ScriptId) ?? [];
        }

        return new NextReviewDto(
            recording.RecordingId,
            recording.SpeakerId,
            ReviewRules.NextRound(reviewsSoFar),
            roundsRequired,
            await config.GetBoolAsync(ConfigKeys.ReviewDefaultBlind, true, ct),
            recording.ScriptId,
            recording.SentenceVariant,
            CodeSwitchText.Strip(tagged),
            tagged,
            recording.DurationSec,
            url,
            expiresAt,
            await BuildPairAsync(recording, siblings, reviewerId, url, expiresAt, ct), reasons);
    }

    /// <summary>
    /// Gom hai bản ghi của cùng cặp câu thành một danh sách, đúng thứ tự cs rồi vi.
    /// Bản chưa thu vẫn có mặt với <c>Status = null</c> để giao diện biết cặp câu còn thiếu gì.
    /// </summary>
    private async Task<IReadOnlyList<ReviewVariantDto>> BuildPairAsync(
        Recording recording, List<Recording> siblings, long reviewerId,
        string currentUrl, DateTimeOffset currentExpiresAt,
        CancellationToken ct)
    {
        var variants = new List<ReviewVariantDto>(2);

        foreach (var variant in new[] { SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese })
        {
            // A failed retake does not supersede the active recording.
            var row = siblings.Where(r => r.SentenceVariant == variant)
                .OrderByDescending(r => r.RecordingId == recording.RecordingId)
                .ThenByDescending(r => r.Status is RecordingStatus.PendingReview or RecordingStatus.Approved)
                .ThenByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId)
                .FirstOrDefault();

            if (row is null)
            {
                // Chưa có bản ghi nào cho biến thể này: vẫn hiện câu tương ứng để người duyệt
                // thấy cặp câu còn thiếu đúng bản nào, thay vì một ô trống không rõ lý do.
                var pendingText = variant == SentenceVariant.CodeSwitching
                    ? recording.Script.CsContent
                    : recording.Script.ViContent;

                variants.Add(new ReviewVariantDto(
                    "", variant, CodeSwitchText.Strip(pendingText), pendingText,
                    null, null, null, null, 0, false));
                continue;
            }

            // Bản đang mở đã có link nghe rồi, dùng lại để khỏi gọi kho lưu trữ hai lần.
            var isCurrent = row.RecordingId == recording.RecordingId;
            string? audioUrl = isCurrent ? currentUrl : null;
            DateTimeOffset? audioExpiresAt = isCurrent ? currentExpiresAt : null;

            if (!isCurrent)
            {
                var siblingKey = storage.GetObjectKey(row.CloudLink);
                if (siblingKey is not null)
                {
                    // Bản kia hỏng link không được làm hỏng cả câu đang duyệt — bỏ ô nghe thôi.
                    try { (audioUrl, audioExpiresAt) = await storage.GetDownloadUrlAsync(siblingKey, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Cannot sign sibling audio {RecordingId}", row.RecordingId);
                    }
                }
            }

            var done = row.Reviews;
            var text = TextOf(row);

            variants.Add(new ReviewVariantDto(
                row.RecordingId,
                row.SentenceVariant,
                CodeSwitchText.Strip(text),
                text,
                row.DurationSec,
                audioUrl,
                audioExpiresAt,
                row.Status,
                done.Count,
                done.Any(v => v.ReviewerId == reviewerId)));
        }

        return variants;
    }


    /// <summary>
    /// Bản đại diện cho một cặp khi gom theo cặp: ưu tiên bản người đang xem BẤM DUYỆT ĐƯỢC
    /// NGAY, rồi tới bản còn chờ duyệt, cuối cùng mới tới bản chen tiếng Anh.
    ///
    /// Lấy bừa một bản thì gặp cảnh dòng hiện `canReview: false` trong khi bản kia của chính
    /// cặp đó đang chờ chính người này duyệt — màn hình sẽ bảo "không duyệt được" một cách sai.
    /// Mỗi biến thể lấy lần thu MỚI NHẤT; các dòng đã được xếp mới nhất trước từ repository.
    /// </summary>
    private static TaskReviewRow ChonBanDaiDien(
        List<TaskReviewRow> cuaCap, long reviewerId, int roundsRequired)
    {
        var moiNhat = cuaCap
            .GroupBy(r => r.SentenceVariant)
            .Select(g => g.First())
            .ToList();

        return moiNhat.FirstOrDefault(r => ReviewRules.BlockerFor(
                   r.SpeakerId == reviewerId, r.MyReviewDone, r.Status, r.ReviewsDone, roundsRequired)
               == ReviewBlocker.None)
               ?? moiNhat.FirstOrDefault(r => r.Status == RecordingStatus.PendingReview)
               ?? moiNhat.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.CodeSwitching)
               ?? moiNhat[0];
    }

    /// <summary>Câu của bản ghi này, tuỳ biến thể: cs đọc câu chen, vi đọc câu thuần Việt.</summary>
    private static string TextOf(Recording r) =>
        r.SentenceVariant == SentenceVariant.CodeSwitching ? r.Script.CsContent : r.Script.ViContent;

    private static bool HasQcFailedSibling(Recording recording, IEnumerable<Recording> pairRecordings) =>
        pairRecordings
            .Where(r => r.SentenceVariant != recording.SentenceVariant)
            .OrderByDescending(r => r.Status is RecordingStatus.PendingReview or RecordingStatus.Approved)
            .ThenByDescending(r => r.RecordedAt)
            .ThenByDescending(r => r.RecordingId)
            .FirstOrDefault()?.Status == RecordingStatus.QcFailed;

    /// <summary>
    /// Số lượt duyệt cần có, đọc từ `system_config` — cùng tham số mà trigger
    /// `trg_review_majority` đọc, nên không có chuyện hai bên lệch nhau.
    /// </summary>
    private Task<int> RoundsRequiredAsync(CancellationToken ct) =>
        config.GetIntAsync(ConfigKeys.ReviewRoundsRequired, ReviewRules.DefaultRoundsRequired, ct);

    /// <summary>
    /// Mốc để giấu thế hoà khỏi người duyệt, đọc từ công tắc của máy duyệt.
    /// Xem <see cref="ReviewRules.HideTiesNewerThan"/> cho lý do và cho cái van an toàn.
    /// </summary>
    private Task<DateTimeOffset?> HideTiesNewerThanAsync(CancellationToken ct) =>
        HideTiesNewerThanAsync(config, clock, ct);

    internal static async Task<DateTimeOffset?> HideTiesNewerThanAsync(
        ISystemConfigService config, TimeProvider clock, CancellationToken ct)
    {
        // Một lần đọc cho cả hai nhóm cấu hình: GetAllAsync trả về trọn bảng system_config.
        var cauHinh = await config.GetAllAsync(ct);

        if (!AiReviewSettings.SupportsTieBreak(cauHinh)) return null;
        var mayDuyet = AiReviewSettings.From(cauHinh);
        var tuDong = AiReviewAutoSettings.From(cauHinh);

        return ReviewRules.HideTiesNewerThan(
            mayDuyet.Enabled,
            tuDong.Enabled,
            tuDong.Interval,
            AiReviewRetryBudget.DefaultMaxAttempts,
            clock.GetUtcNow());
    }

    private async Task<TaskRecording?> ResolveTaskAsync(
        long? taskId, long reviewerId, string recordingId, CancellationToken ct, bool lockQuota = true)
    {
        // Serialize claims for different pairs against the same remaining quota.
        // The next query sees the preceding transaction's votes under READ COMMITTED.
        if (lockQuota) await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT t.task_id FROM task t JOIN task_recording q ON t.task_id = q.task_id
            WHERE q.recording_id = {recordingId} AND t.recording_task_id IS NOT NULL
              AND q.status = 'queued' ORDER BY t.task_id FOR UPDATE OF t
            """, ct);
        bool IsExpired(TaskRecording item) =>
            item.Task.EnforceDeadline && item.Task.Deadline < clock.GetUtcNow();

        if (taskId.HasValue)
        {
            var assigned = await reviews.GetQueuedTaskRecordingAsync(taskId.Value, reviewerId, recordingId, ct);
            // The client submits both takes sequentially. A negative vote can finish the
            // pair for this reviewer before the second request reaches the queue.
            if (assigned == null && await reviews.IsPairAlreadyRejectedAsync(taskId.Value, reviewerId, recordingId, ct))
                throw new ConflictException("recording_not_reviewable", "Bạn đã từ chối cặp bản ghi này.");
            if (assigned == null)
                throw new ForbiddenException(
                       "task_not_reviewable",
                       $"Task #{taskId} không phải task duyệt đang giao cho bạn, hoặc bản ghi {recordingId} không còn chờ trong task đó.");
            if (IsExpired(assigned))
                throw new ConflictException("task_deadline_passed", "Nhiệm vụ duyệt đã quá hạn.");
            return assigned;
        }

        // Không gửi taskId nhưng bản ghi đang Queued trong task của chính reviewer
        // thì tự gắn vào task đó để tiến độ Done không bị lệch (spot-check chỉ khi
        // bản ghi không nằm trong task nào của người này).
        var queued = await reviews.GetQueuedItemsAsync(recordingId, ct);
        var expired = false;

        foreach (var item in queued)
        {
            if (await reviews.IsActiveReviewTaskOfAsync(item.TaskId, reviewerId, ct))
            {
                var mine = await reviews.GetQueuedTaskRecordingAsync(item.TaskId, reviewerId, recordingId, ct);
                if (mine is null) continue;
                if (!IsExpired(mine)) return mine;
                expired = true;
            }
        }

        if (queued.Any(q => q.Task?.RecordingTaskId != null))
            throw new ForbiddenException("task_not_reviewable", "Bạn không được phân công duyệt bản ghi này.");
        if (expired)
            throw new ConflictException("task_deadline_passed", "Nhiệm vụ duyệt đã quá hạn.");
        return null;
    }

    private static string[] NormalizeReasonCodes(IEnumerable<string> codes) =>
        [.. codes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct()];

    private async Task<List<RejectionReason>> LoadActiveReasonsAsync(string[] codes, CancellationToken ct)
    {
        var found = await reviews.GetReasonsByCodesAsync(codes, ct);

        var unknown = codes.Except(found.Select(r => r.ReasonCode)).ToList();
        if (unknown.Count > 0)
        {
            throw new UnprocessableException(
                "rejection_reason_unknown", $"Không có lý do nào mang mã: {string.Join(", ", unknown)}.");
        }

        var inactive = found.Where(r => !r.IsActive).Select(r => r.ReasonCode).ToList();
        if (inactive.Count > 0)
        {
            throw new UnprocessableException(
                "rejection_reason_inactive", $"Lý do đã bị ẩn, không dùng được nữa: {string.Join(", ", inactive)}.");
        }

        return found;
    }
}

        // Bản rejected không chặn lần thu tiếp theo của cùng Speaker và biến thể.
