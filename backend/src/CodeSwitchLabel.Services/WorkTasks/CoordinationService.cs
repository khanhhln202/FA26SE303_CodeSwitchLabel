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
    TimeProvider clock, IWaveRepository waves)
{
    async Task<WorkTask> Load(long id, long? actor, bool admin, CancellationToken ct)
    {
        var t = await tasks.GetForUpdateAsync(id, ct) ?? throw new NotFoundException("task_not_found", "Không tìm thấy nhiệm vụ.");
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
        await using var tx = await tasks.BeginTransactionAsync(ct);
        var t = await Load(id, actor, admin, ct);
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
        var reviews = await db.WorkTasks.Where(t => t.Status == WorkTaskStatus.InProgress &&
            (ids.Contains(t.RecordingTaskId ?? -1) || ids.Contains(t.ContributionTaskId ?? -1))).ToListAsync(ct);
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
        var paired = await db.WorkTasks.SingleOrDefaultAsync(t => t.RecordingTaskId == id || t.ContributionTaskId == id, ct);
        if (paired != null) paired.EnforceDeadline = false;
    }

    public async Task<CoordinationResult> Execute(long id, object command, long? actor, bool admin, CancellationToken ct)
    {
        await using var tx = await tasks.BeginTransactionAsync(ct);
        var root = await Load(id, actor, admin, ct);
        var now = clock.GetUtcNow();
        var key = command switch
        {
            AdvanceRequest a => a.RequestId,
            ReserveRequest r => r.RequestId,
            ChildRequest c => c.RequestId,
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
        switch (command)
        {
            case AdvanceRequest a:
                if (a.Version != root.Version || a.ExpectedStage != root.CoordinationStage)
                    throw new ConflictException("stale_stage", "Giai đoạn hoặc phiên bản đã thay đổi.");
                var due = Until(root) <= now;
                if (!due && root.CoordinationStage is "Recording" or "Contribution" &&
                    state.Progress.Submitted < state.Progress.TargetQty &&
                    !await db.TaskAssignments.AnyAsync(x => x.TaskId == id &&
                        (x.AssignmentStatus == AssignmentStatus.Active || x.AssignmentStatus == AssignmentStatus.Completed), ct))
                    throw new ConflictException("stage_incomplete", "Cần chia việc trước khi chuyển sang kiểm duyệt.");
                var next = Next(root, state.Progress, due);
                root.CoordinationStage = next;
                if (next == "Review" && root.TaskType == TaskType.Recording)
                    await EnsureReportReview(root, ct);
                if (next == "Retake" && root.RetakeUntil > now)
                    await AutoRetake(root, state, children, ct);
                if (next == "Reserve")
                    await ReleaseExpired(root, now, ct);
                break;
            case ReserveRequest r:
                assigned = await AddReserve(root, r.ScriptIds, ct);
                break;
            case ChildRequest c:
                children.Add(await Assign(root, c, state, ct));
                break;
        }
        root.Version++;
        await db.SaveChangesAsync(ct);
        var current = ordinaryReserve ? (await Read(root, ct)).Progress : await Refresh(root, ct);
        var child = children.Count == 1 ? (await Family([children[0]], ct))[children[0]] : null;
        var result = new CoordinationResult(id, root.CoordinationStage, root.Version, now, current, children.ToArray(), assigned, child);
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
