using System.Text.Json;
using System.Security.Cryptography;
using static CodeSwitchLabel.Services.WorkTasks.CoordinationRules;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.WorkTasks;

public sealed partial class CoordinationService(CodeSwitchLabelDbContext db, ITaskRepository tasks,
    TimeProvider clock, IWaveRepository waves, Abstractions.ISystemConfigService config)
{
    async Task<WorkTask> Load(long id, long? actor, bool admin, CancellationToken ct, bool forUpdate = true)
    {
        var t = forUpdate
            ? await tasks.GetForUpdateAsync(id, ct)
            : await tasks.GetSnapshotAsync(id, ct);
        if (t == null) throw new NotFoundException("task_not_found", "Không tìm thấy nhiệm vụ.");
        if (!admin && (actor == null || (t.WaveId is { } wave
            ? !await db.Waves.AnyAsync(w => w.WaveId == wave && w.AssignedTo == actor, ct)
            : t.CreatedBy != actor && t.AssignedManagerId != actor)))
            throw new ForbiddenException("task_not_owned", "Không có quyền điều phối nhiệm vụ này.");
        if (t.ParentTaskId != null || t.TaskType is not (TaskType.Recording or TaskType.Contribution))
            throw Invalid("Chọn nhiệm vụ gốc ghi âm hoặc đóng góp.");
        return t;
    }

    public async Task<ContributionSchedule> Schedule(long id, ContributionSchedule? request, long actor, bool admin, CancellationToken ct)
    {
        await using var tx = request == null ? null : await tasks.BeginTransactionAsync(ct);
        var t = await Load(id, actor, admin, ct, forUpdate: request != null);
        if (request != null)
        {
            var oldReview = t.ReviewUntil;
            SetContribution(t, request, clock.GetUtcNow());
            await ExtendChildren(t, null, null, oldReview, ct);
            await AllowLateReview(id, ct);
            await db.SaveChangesAsync(ct);
        }
        if (t.WriteUntil == null) throw Invalid("Chưa thiết lập lịch đóng góp.");
        if (tx != null) await tx.CommitAsync(ct);
        return new(t.WriteUntil.Value, t.ReviewUntil!.Value, t.Version);
    }

    // Match the partial review indexes without wrapping foreign keys in COALESCE.
    IQueryable<WorkTask> LinkedReviews(long[] sourceIds) =>
        db.WorkTasks.Where(t => t.TaskType == TaskType.Review &&
            ((t.RecordingTaskId.HasValue && sourceIds.Contains(t.RecordingTaskId.Value)) ||
             (t.ContributionTaskId.HasValue && sourceIds.Contains(t.ContributionTaskId.Value))));

    internal async Task ExtendChildren(WorkTask root, DateTimeOffset? oldRetake,
        DateTimeOffset? oldFinalReview, DateTimeOffset? oldEnd, CancellationToken ct)
    {
        if (oldEnd == null) return;
        var reports = await db.WorkTasks.SingleOrDefaultAsync(t => t.ReportRootTaskId == root.TaskId &&
            t.Status == WorkTaskStatus.InProgress, ct);
        if (reports != null)
            reports.Deadline = reports.Deadline == oldEnd ? root.ReserveUntil
                : reports.Deadline == oldFinalReview ? root.FinalReviewUntil : root.ReviewUntil;
        var children = await db.WorkTasks.Where(t => t.ParentTaskId == root.TaskId &&
            t.Status == WorkTaskStatus.InProgress).ToDictionaryAsync(t => t.TaskId, ct);
        if (children.Count == 0) return;
        var ids = children.Keys.ToArray();
        var reviews = await LinkedReviews(ids).Where(t => t.Status == WorkTaskStatus.InProgress).ToListAsync(ct);
        // Preserve shorter deadlines set explicitly for individual assignments.
        foreach (var child in children.Values)
        {
            var retake = child.ChildKind == "Retake";
            if (child.Deadline == (retake ? oldRetake : oldEnd))
                child.Deadline = retake ? root.RetakeUntil : root.Deadline;
        }
        foreach (var review in reviews)
        {
            var child = children[review.RecordingTaskId ?? review.ContributionTaskId!.Value];
            var retake = child.ChildKind == "Retake";
            if (review.Deadline == (retake ? oldFinalReview : oldEnd))
                review.Deadline = retake ? root.FinalReviewUntil : root.Deadline;
        }
    }

    public async Task AllowLateReview(long id, CancellationToken ct)
    {
        var paired = await LinkedReviews([id]).SingleOrDefaultAsync(ct);
        if (paired != null) paired.EnforceDeadline = false;
    }

    public async Task<CoordinationResult> Execute(long id, object command, long? actor, bool admin, CancellationToken ct,
        Abstractions.ITaskService? assignmentService = null)
    {
        await using var tx = await tasks.BeginTransactionAsync(ct);
        var root = await Load(id, actor, admin, ct);
        var now = clock.GetUtcNow();
        var key = command switch
        {
            AdvanceRequest a => a.RequestId,
            ChangeReviewersRequest change => change.RequestId,
            ReserveRequest r => r.RequestId,
            ChildRequest c => c.RequestId,
            SplitChildrenRequest split => split.RequestId,
            CloseShortRequest close => close.RequestId,
            _ => throw Invalid("Thao tác không hợp lệ.")
        };
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128) throw Invalid("Cần requestId tối đa 128 ký tự.");
        var action = command.GetType().Name + (actor == null ? ".auto" : "");
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command)));
        var previous = await db.CoordinationEvents.SingleOrDefaultAsync(e =>
            e.TaskId == id && e.Action == action && e.RequestId == key, ct);
        if (previous != null)
        {
            if (previous.PayloadHash != hash || previous.ActorId != actor)
                throw new ConflictException("request_id_reused", "requestId đã dùng cho yêu cầu khác.");
            return JsonSerializer.Deserialize<CoordinationResult>(previous.Result)!;
        }
        var ordinaryReserve = root.CoordinationStage == null && root.TaskType == TaskType.Recording && command is ReserveRequest;
        if ((!ordinaryReserve && root.CoordinationStage == null) || root.Status != WorkTaskStatus.InProgress)
            throw new ConflictException("task_inactive", "Nhiệm vụ chưa có lịch hoặc đã kết thúc.");
        var state = await Read(root, ct);
        var children = new List<long>();
        var assigned = 0;
        long[]? reviewTaskIds = null;
        switch (command)
        {
            case ChangeReviewersRequest change:
                if (assignmentService == null || actor == null) throw Invalid("Thiếu người điều phối.");
                reviewTaskIds = await ReplaceReviewers(root, change, assignmentService, actor.Value, admin, ct);
                break;
            case AdvanceRequest a:
                if (a.Version != root.Version || a.ExpectedStage != root.CoordinationStage)
                    throw new ConflictException("stale_stage", "Giai đoạn hoặc phiên bản đã thay đổi.");
                var due = Until(root) <= now;
                if (!due && root.CoordinationStage == "Contribution" &&
                    state.Progress.Submitted < state.Progress.TargetQty &&
                    !await db.TaskAssignments.AnyAsync(x => x.TaskId == id &&
                        (x.AssignmentStatus == AssignmentStatus.Active || x.AssignmentStatus == AssignmentStatus.Completed), ct))
                    throw new ConflictException("stage_incomplete", "Cần chia việc trước khi chuyển sang kiểm duyệt.");
                var next = Next(root, state.Progress);
                root.CoordinationStage = next;
                if (root.TaskType == TaskType.Recording && next != "Finished")
                {
                    await EnsureReportReview(root, ct);
                    await CarryForward(root, state, now, ct);
                }
                if (next == "Retake" && root.RetakeUntil > now)
                    await AutoRetake(root, state, children, ct);
                if (next == "Reserve")
                    await ReleaseExpired(root, now, ct);
                break;
            case ReserveRequest r:
                assigned = await AddReserve(root, r.ScriptIds, ct);
                break;
            case CloseShortRequest close:
                await CloseShort(root, state, close, now, ct);
                break;
            case SplitChildrenRequest split:
                if (split.Version != root.Version)
                    throw new ConflictException("stale_stage", "Phiên bản đã thay đổi.");
                if (split.Splits is not { Count: >= 1 and <= 100 } || split.Splits.Any(s => s?.Assignment == null))
                    throw Invalid("Danh sách phân công không hợp lệ.");
                foreach (var part in split.Splits)
                {
                    var request = new ChildRequest(part.Kind, [part.Assignment], part.Deadline, key,
                        part.TaskScriptIds, part.FromUserId);
                    // Re-evaluate eligibility after each split within the same root lock and transaction.
                    children.Add(await Assign(root, request, children.Count == 0 ? state : await Read(root, ct), ct));
                }
                break;
            case ChildRequest c:
                children.Add(await Assign(root, c, state, ct));
                break;
        }
        root.Version++;
        await db.SaveChangesAsync(ct);
        var current = command is CloseShortRequest
            ? state.Progress with { ReserveRemaining = 0, UnassignedQty = 0 }
            : ordinaryReserve ? (await Read(root, ct)).Progress
            : await Refresh(root, ct, enteringReserve: command is AdvanceRequest && root.CoordinationStage == "Reserve");
        var child = children.Count == 1 ? (await Family([children[0]], ct))[children[0]] : null;
        var result = new CoordinationResult(id, root.CoordinationStage, root.Version, now, current, children.ToArray(), assigned, child,
            (command as CloseShortRequest)?.Reason.Trim(), reviewTaskIds);
        db.CoordinationEvents.Add(new CoordinationEvent
        {
            TaskId = id,
            ActorId = actor,
            Action = action,
            RequestId = key,
            PayloadHash = hash,
            Result = JsonSerializer.Serialize(result),
            CreatedAt = now
        });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return result;
    }

    async Task<CoordinationResult?> ShortClosure(WorkTask root, CancellationToken ct)
    {
        if (root.CoordinationStage != "Finished" || root.Status != WorkTaskStatus.Completed) return null;
        var json = await db.CoordinationEvents.Where(e => e.TaskId == root.TaskId && e.Action == nameof(CloseShortRequest))
            .Select(e => e.Result).SingleOrDefaultAsync(ct);
        return json == null ? null : JsonSerializer.Deserialize<CoordinationResult>(json);
    }

    async Task CloseShort(WorkTask root, Snapshot state, CloseShortRequest close, DateTimeOffset now, CancellationToken ct)
    {
        if (root.Version != close.Version || root.CoordinationStage != close.ExpectedStage)
            throw new ConflictException("stale_stage", "Giai đoạn hoặc phiên bản đã thay đổi.");
        if (string.IsNullOrWhiteSpace(close.Reason) || close.Reason.Length > 500 ||
            root.CoordinationStage != (root.TaskType == TaskType.Recording ? "Reserve" : "Review") ||
            state.Progress.MissingQty == 0)
            throw Invalid("Chỉ chốt thiếu ở bước cuối và phải ghi lý do.");
        if (state.Progress.PendingReview > 0 || state.PartialTakes.Count > 0 ||
            (await ReportSummary(root.TaskId, ct))?.Waiting > 0 ||
            state.Children.Any(c => c.Status == WorkTaskStatus.InProgress && c.Deadline > now))
            throw new ConflictException("stage_incomplete", "Còn nhiệm vụ con, bản ghi chưa đủ cặp hoặc bài chờ duyệt.");

        var ids = state.Children.Select(c => c.TaskId).Append(root.TaskId).ToArray();
        await ReleaseExpired(root, now, ct);
        // Retain task_script keys for rework history while freeing the warehouse reservations.
        var reservations = await db.TaskScripts.Where(s => ids.Contains(s.TaskId) &&
            (s.Status == TaskScriptStatus.Pending || s.Status == TaskScriptStatus.Buffer ||
             s.Status == TaskScriptStatus.Skipped || s.Status == TaskScriptStatus.Reported)).ToListAsync(ct);
        foreach (var row in reservations)
            if (row.Status == TaskScriptStatus.Buffer) db.TaskScripts.Remove(row);
            else row.Status = TaskScriptStatus.Rejected;

        root.CoordinatedSubmitted = state.Progress.Submitted;
        root.CoordinatedDone = root.TaskType == TaskType.Recording ? state.Progress.Approved : state.Progress.Submitted;
        root.CoordinationStage = "Finished";
        root.Status = WorkTaskStatus.Completed;
        foreach (var child in state.Children) child.Status = WorkTaskStatus.Completed;
        var reviews = await LinkedReviews(ids).Where(t => t.Status == WorkTaskStatus.InProgress).ToListAsync(ct);
        foreach (var review in reviews) review.Status = WorkTaskStatus.Completed;
        await db.SaveChangesAsync(ct);
        if (root.WaveId.HasValue) await waves.RefreshStatusAsync(root.WaveId.Value, ct);
    }

    // A recording source has a unique paired review (uq_task_review_recording_pair).
    // Move its queue in place so existing votes retain their task and recording IDs.
    async Task CarryForward(WorkTask root, Snapshot state, DateTimeOffset now, CancellationToken ct)
    {
        var deadline = Until(root);
        var reports = await db.WorkTasks.SingleOrDefaultAsync(t => t.ReportRootTaskId == root.TaskId &&
            t.Status == WorkTaskStatus.InProgress, ct);
        if (reports != null) reports.Deadline = deadline;
        if (root.CoordinationStage == "Review") return;

        var ids = state.Children.Select(c => c.TaskId).Append(root.TaskId).ToArray();
        var panels = await LinkedReviews(ids).Where(t => t.Status != WorkTaskStatus.Cancelled &&
            t.TaskRecordings.Any(r => r.Status == TaskRecordingStatus.Queued)).OrderBy(t => t.TaskId).ToListAsync(ct);
        foreach (var panel in panels)
        {
            panel.Deadline = deadline;
            panel.Status = WorkTaskStatus.InProgress;
        }
        if (root.CoordinationStage != "Reserve") return;
        var retiring = state.Children.Where(c => c.ChildKind == "Retake").ToArray();
        foreach (var child in retiring)
            child.Status = WorkTaskStatus.Completed;
        var retiringIds = retiring.Select(c => c.TaskId).ToArray();
        var entries = await db.Rework.Where(r => r.RootTaskId == root.TaskId && r.State == "Assigned" &&
            retiringIds.Contains(r.ChildTaskId!.Value)).ToListAsync(ct);
        foreach (var entry in entries)
        {
            entry.State = "Released";
            entry.ResolvedAt = now;
        }
        var finished = await LinkedReviews(retiringIds).Where(t => t.Status == WorkTaskStatus.InProgress &&
            !t.TaskRecordings.Any(r => r.Status == TaskRecordingStatus.Queued)).ToListAsync(ct);
        foreach (var panel in finished) panel.Status = WorkTaskStatus.Completed;
        await db.SaveChangesAsync(ct);
    }

    IQueryable<WorkTask> CurrentPanels(WorkTask root)
    {
        var sources = db.WorkTasks.Where(t => t.ParentTaskId == root.TaskId && t.Status != WorkTaskStatus.Cancelled);
        return db.WorkTasks.Where(t => t.TaskType == TaskType.Review && t.Status == WorkTaskStatus.InProgress &&
            (t.RecordingTaskId == root.TaskId || sources.Any(c => c.TaskId == t.RecordingTaskId)) &&
            (t.TaskRecordings.Any(r => r.Status == TaskRecordingStatus.Queued && r.Recording.Status == RecordingStatus.PendingReview) ||
             (root.CoordinationStage == "Review" && t.RecordingTaskId == root.TaskId) ||
             sources.Any(c => c.TaskId == t.RecordingTaskId && c.ChildKind == root.CoordinationStage &&
                c.Status == WorkTaskStatus.InProgress)));
    }

    async Task<long[]> ReplaceReviewers(WorkTask root, ChangeReviewersRequest change,
        Abstractions.ITaskService service, long actor, bool admin, CancellationToken ct)
    {
        if (change.Version != root.Version || change.ExpectedStage != root.CoordinationStage)
            throw new ConflictException("stale_stage", "Giai đoạn hoặc phiên bản đã thay đổi.");
        if (root.TaskType != TaskType.Recording || root.CoordinationStage is not ("Review" or "Retake" or "Reserve") ||
            change.Reviewers is not { Count: > 0 } || change.Reviewers.Any(r => r == null) ||
            change.Scope is not ("selected" or "stage") ||
            (change.Scope == "selected" ? change.TaskIds is not { Count: > 0 } : change.TaskIds != null))
            throw Invalid("Chọn phạm vi và danh sách người duyệt hợp lệ.");

        var panels = CurrentPanels(root);
        if (change.TaskIds is { } selected) panels = panels.Where(t => selected.Contains(t.TaskId));
        var ids = await panels.OrderBy(t => t.TaskId).Select(t => t.TaskId).ToArrayAsync(ct);
        if (ids.Length == 0 || change.TaskIds != null && ids.Length != change.TaskIds.Count)
            throw Invalid("Chọn nhiệm vụ duyệt đang hoạt động của giai đoạn này.");
        var request = new SetTaskAssignmentsRequest
        {
            Assignments = change.Reviewers
        };
        foreach (var id in ids)
            await service.SetAssignmentsAsync(id, request, ct, actor, admin, false);
        return ids;
    }

    public async Task Tick(long id, CancellationToken ct)
    {
        await using var tx = await tasks.BeginTransactionAsync(ct);
        var root = await Load(id, null, true, ct);
        var now = clock.GetUtcNow();
        if (root.Status != WorkTaskStatus.InProgress) return;
        await ReleaseExpired(root, now, ct);
        if (root.TaskType == TaskType.Recording && root.CoordinationStage is "Review" or "Retake" or "Reserve")
            await EnsureReportReview(root, ct);
        await Refresh(root, ct);
        if (root.Status == WorkTaskStatus.InProgress && Until(root) <= now &&
            (root.CoordinationStage is "Recording" or "Contribution" or "Retake" ||
             root.CoordinationStage == "Review" && root.TaskType == TaskType.Recording))
            await Execute(id, new AdvanceRequest(root.CoordinationStage!, root.Version, $"deadline-{root.Version}"), null, true, ct);
        if (tx != null) await tx.CommitAsync(ct);
    }
}
