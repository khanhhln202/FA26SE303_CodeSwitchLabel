using static CodeSwitchLabel.Services.WorkTasks.CoordinationRules;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.WorkTasks;

public sealed partial class CoordinationService
{
    async Task ReleaseExpired(WorkTask root, DateTimeOffset now, CancellationToken ct)
    {
        var expired = db.WorkTasks.Where(t => t.ParentTaskId == root.TaskId &&
            (t.Deadline <= now || t.Status == WorkTaskStatus.Cancelled)).Select(t => t.TaskId);
        var entries = await db.Rework.Where(r => r.RootTaskId == root.TaskId && r.State == "Assigned" &&
            expired.Contains(r.ChildTaskId!.Value)).ToListAsync(ct);
        foreach (var entry in entries)
        {
            entry.State = "Released";
            entry.ResolvedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    async Task AutoRetake(WorkTask root, Snapshot state, List<long> children, CancellationToken ct)
    {
        var eligible = state.Items.Where(i => i.UserId != null && (i.Status is "Missing" or "Rejected" or "Partial")).ToList();
        var idsToCheck = eligible.Select(i => i.UserId!.Value).Distinct().ToArray();
        var active = (await db.AppUsers.Where(u => idsToCheck.Contains(u.UserId) &&
            u.Status == UserStatus.Active && u.Role.RoleName == RoleName.Speaker).Select(u => u.UserId).ToListAsync(ct)).ToHashSet();
        // Người đã nghỉ không được nhận lượt mới. Câu thiếu vẫn có thể giao trong giai đoạn dự phòng.
        var batch = new List<WorkTask>();
        var lookup = eligible.ToDictionary(i => i.TaskScriptId!.Value);
        foreach (var group in eligible.Where(i => active.Contains(i.UserId!.Value)).GroupBy(i => i.UserId!.Value))
        {
            var ids = group.Select(i => i.TaskScriptId!.Value).ToList();
            var request = new ChildRequest("Retake", [new() { UserId = group.Key, TargetQty = ids.Count }],
                root.RetakeUntil!.Value, "auto", ids, group.Key);
            batch.Add(BuildChild(root, request, lookup, ids.Count, clock.GetUtcNow()));
        }
        if (batch.Count > 0)
        {
            await ReleaseExpired(root, clock.GetUtcNow(), ct);
            await SaveChildren(root, batch, lookup, null, ct);
            children.AddRange(batch.Select(c => c.TaskId));
        }
    }

    async Task<long> Assign(WorkTask root, ChildRequest request, Snapshot state, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (request.Assignments.Any(a => a is null))
            throw Invalid("Danh sách phân công có phần tử trống.");
        bool recording = root.TaskType == TaskType.Recording;
        var kind = recording ? (root.CoordinationStage == "Reserve" ? "Reserve" : "Retake") : "Supplement";
        var limit = kind switch
        {
            "Retake" => root.RetakeUntil,
            "Reserve" => root.ReserveUntil,
            _ => root.ReviewUntil
        };
        if (request.Kind != kind || (recording ? root.CoordinationStage is not ("Reserve" or "Retake") :
            root.CoordinationStage != "Review") || request.Deadline <= now ||
            limit == null || request.Deadline > limit)
            throw Invalid("Loại công việc hoặc hạn giao không khớp giai đoạn.");
        var recipients = request.Assignments;
        var users = recipients.Select(a => a.UserId).Distinct().ToList();
        if (users.Count == 0 || users.Count != recipients.Count || recipients.Any(a => a.TargetQty is null or <= 0) ||
            await db.AppUsers.CountAsync(u => users.Contains(u.UserId) && u.Status == UserStatus.Active &&
                u.Role.RoleName == RoleName.Speaker, ct) != users.Count)
            throw Invalid("Cần Speaker đang hoạt động, không trùng và có chỉ tiêu dương.");
        var qty = recipients.Sum(a => (long)a.TargetQty!.Value);
        var ids = request.TaskScriptIds ?? [];
        if (qty > root.TargetQty || (recording ? ids.Distinct().Count() != qty || ids.Count != qty :
            ids.Count != 0 || qty > state.Progress.UnassignedQty))
            throw Invalid("Số lượng vượt phần thiếu hoặc danh sách câu không hợp lệ.");
        await ReleaseExpired(root, now, ct);
        var open = state.Children.Where(c => c.Status == WorkTaskStatus.InProgress && c.Deadline > now).Select(c => c.TaskId).ToHashSet();
        var eligible = state.Items.Where(i => i.TaskScriptId != null && (i.Status is "Missing" or "Rejected" or "Partial") &&
            !open.Contains(i.TaskId) && (request.FromUserId == null || request.FromUserId == i.UserId))
            .ToDictionary(i => i.TaskScriptId!.Value);
        if (ids.Any(i => !eligible.ContainsKey(i))) throw new ConflictException("item_unavailable", "Câu đã giao hoặc đang chờ duyệt.");
        var child = BuildChild(root, request, eligible, (int)qty, now);
        if (kind == "Reserve")
        {
            var stranded = ids.Where(state.PartialTakes.ContainsKey).Select(id => state.PartialTakes[id]).ToArray();
            if (stranded.Length > 0)
            {
                var retired = await db.Recordings.Where(r => stranded.Contains(r.RecordingId) &&
                    r.Status == RecordingStatus.PendingReview).ExecuteUpdateAsync(update => update
                        .SetProperty(r => r.Status, RecordingStatus.Rejected)
                        .SetProperty(r => r.DiscardedAt, now)
                        .SetProperty(r => r.DiscardNote, "Giao lại cặp ghi âm chưa đủ hai bản trong giai đoạn dự phòng."), ct);
                if (retired != stranded.Length)
                    throw new ConflictException("item_unavailable", "Bản ghi đã thay đổi. Tải lại trước khi giao.");
                await db.TaskRecordings.Where(r => stranded.Contains(r.RecordingId) && r.Status == TaskRecordingStatus.Queued)
                    .ExecuteUpdateAsync(update => update.SetProperty(r => r.Status, TaskRecordingStatus.Skipped), ct);
            }
            var occupied = state.Items.Select(i => (i.UserId, i.ScriptId)).ToHashSet();
            var scripts = child.TaskScripts.Select(i => i.ScriptId).Distinct().ToArray();
            var active = await db.Recordings.Where(r => users.Contains(r.SpeakerId) && scripts.Contains(r.ScriptId) &&
                (r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview))
                .Select(r => new { r.SpeakerId, r.ScriptId }).ToListAsync(ct);
            foreach (var take in active) occupied.Add((take.SpeakerId, take.ScriptId));
            if (child.TaskScripts.Any(i => occupied.Contains((i.AssigneeUserId, i.ScriptId))))
                throw Invalid("Speaker đã được giao hoặc đã ghi câu này. Chọn Speaker khác.");
        }
        await SaveChildren(root, [child], eligible, request.FromUserId, ct);
        return child.TaskId;
    }

    static WorkTask BuildChild(WorkTask root, ChildRequest request, Dictionary<long, CoordinationItem> eligible,
        int qty, DateTimeOffset now)
    {
        var kind = request.Kind;
        var recipients = request.Assignments;
        var ids = request.TaskScriptIds ?? [];
        var recording = root.TaskType == TaskType.Recording;
        var child = new WorkTask
        {
            ParentTaskId = root.TaskId,
            ChildKind = kind,
            TaskType = root.TaskType,
            WaveId = root.WaveId,
            CreatedBy = root.CreatedBy,
            AssignedManagerId = root.AssignedManagerId,
            CreatedAt = now,
            Description = recording
                ? $"(Ghi âm lại) {root.Description ?? root.Domain}"
                : $"(Đóng góp bổ sung) {root.Description ?? root.Domain}",
            Domain = root.Domain,
            TargetQty = (int)qty,
            Deadline = request.Deadline.ToUniversalTime(),
            EnforceDeadline = true,
            StartDate = VietnamTime.Today(now),
            Status = WorkTaskStatus.InProgress
        };
        int index = 0;
        foreach (var a in recipients)
        {
            child.Assignments.Add(NewAssignment(a.UserId, a.TargetQty, now));
            var seen = new HashSet<string>();
            for (int n = 0; recording && n < a.TargetQty; n++)
            {
                var item = eligible[ids[index++]];
                if (!seen.Add(item.ScriptId) || (kind == "Retake" && item.UserId != a.UserId) ||
                    (kind == "Reserve" && item.UserId == a.UserId))
                    throw Invalid("Kiểm tra Speaker và câu trùng khi giao lại.");
                child.TaskScripts.Add(new TaskScript
                {
                    RootTaskScriptId = item.TaskScriptId,
                    ScriptId = item.ScriptId,
                    AssigneeUserId = a.UserId,
                    Status = TaskScriptStatus.Pending,
                    IncludedAt = now
                });
            }
        }
        return child;
    }

    static TaskAssignment NewAssignment(long user, int? quota, DateTimeOffset now) =>
        new() { UserId = user, TargetQty = quota, AssignedAt = now, AssignmentStatus = AssignmentStatus.Active };

    async Task SaveChildren(WorkTask root, List<WorkTask> children, Dictionary<long, CoordinationItem> eligible,
        long? fromUserId, CancellationToken ct)
    {
        db.WorkTasks.AddRange(children);
        await db.SaveChangesAsync(ct);
        var source = await db.TaskAssignments.Where(a => (a.Task.RecordingTaskId == root.TaskId ||
            a.Task.ContributionTaskId == root.TaskId || a.TaskId == root.TaskId) &&
            a.Task.Status != WorkTaskStatus.Cancelled && a.User.Role.RoleName == RoleName.Reviewer &&
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed))
            .OrderByDescending(a => a.TaskId == root.TaskId).ThenBy(a => a.UserId).ToListAsync(ct);
        var paired = source.Where(a => a.TaskId != root.TaskId).ToArray();
        var majority = root.TaskType == TaskType.Recording
            ? Reviews.ReviewRules.MajorityOf(await config.GetIntAsync(ConfigKeys.ReviewRoundsRequired,
                Reviews.ReviewRules.DefaultRoundsRequired, ct)) : 0;
        var reviewers = (paired.Length > 0 ? paired : source.ToArray()).DistinctBy(a => a.UserId).ToArray();
        foreach (var child in children)
        {
            foreach (var id in child.TaskScripts.Select(x => x.RootTaskScriptId).DefaultIfEmpty(null))
                db.Rework.Add(new TaskRework
                {
                    RootTaskId = root.TaskId,
                    RootTaskScriptId = id,
                    FromUserId = id == null ? fromUserId : eligible[id.Value].UserId,
                    Reason = id == null ? child.ChildKind! : eligible[id.Value].Reason!,
                    Qty = id == null ? child.TargetQty : 1,
                    ChildTaskId = child.TaskId,
                    State = "Assigned",
                    CreatedAt = child.CreatedAt
                });
            InheritReviewers(root, child, reviewers, majority);
        }
        await db.SaveChangesAsync(ct);
    }

    void InheritReviewers(WorkTask root, WorkTask child, TaskAssignment[] reviewers, int majority)
    {
        var recording = root.TaskType == TaskType.Recording;
        var review = new WorkTask
        {
            CreatedBy = root.CreatedBy,
            AssignedManagerId = root.AssignedManagerId,
            Domain = root.Domain,
            WaveId = root.WaveId,
            Description = recording
                ? $"(Duyệt lại ghi âm) {root.Description ?? root.Domain}"
                : $"(Duyệt đóng góp bổ sung) {root.Description ?? root.Domain}",
            TaskType = TaskType.Review,
            RecordingTaskId = recording ? child.TaskId : null,
            ContributionTaskId = recording ? null : child.TaskId,
            TargetQty = child.TargetQty,
            StartDate = child.StartDate,
            Deadline = child.ChildKind == "Retake" ? root.FinalReviewUntil : child.Deadline,
            CreatedAt = child.CreatedAt,
            Status = WorkTaskStatus.InProgress
        };
        var shares = recording ? Implementations.TaskService.ReviewShares(review.TargetQty, reviewers.Length, majority) : [];
        int index = 0;
        var total = reviewers.Sum(a => (long)Math.Max(1, a.TargetQty ?? 1));
        long weight = 0;
        foreach (var a in reviewers)
        {
            var previous = weight;
            weight += Math.Max(1, a.TargetQty ?? 1);
            var quota = recording ? shares[index++] : (int)(weight * review.TargetQty / total - previous * review.TargetQty / total);
            if (recording || quota > 0) review.Assignments.Add(NewAssignment(a.UserId, quota, child.CreatedAt));
        }
        db.WorkTasks.Add(review);
    }
}
