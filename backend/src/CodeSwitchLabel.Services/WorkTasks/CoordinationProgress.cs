using CodeSwitchLabel.Services.Implementations;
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
    sealed record Snapshot(CoordinationTotals Progress, List<CoordinationItem> Items, List<WorkTask> Children, Dictionary<long, string> PartialTakes);

    async Task<Snapshot> Read(WorkTask root, CancellationToken ct)
    {
        var children = await db.WorkTasks.Where(t => t.ParentTaskId == root.TaskId &&
            t.Status != WorkTaskStatus.Cancelled).OrderBy(t => t.TaskId).ToListAsync(ct);
        var ids = children.Select(c => c.TaskId).Append(root.TaskId).ToArray();
        var deadlines = children.Append(root).ToDictionary(t => t.TaskId, t => t.Deadline);
        var items = new List<CoordinationItem>();
        var partialTakes = new Dictionary<long, string>();
        int reserve = 0;
        if (root.TaskType == TaskType.Contribution)
        {
            var scripts = await db.Scripts.AsNoTracking().Where(s => s.ContributionTaskId.HasValue && ids.Contains(s.ContributionTaskId.Value))
                .OrderBy(s => s.ScriptId).Select(s => new { s.ScriptId, s.CreatedBy, s.ContributionTaskId, s.Status }).ToListAsync(ct);
            foreach (var s in scripts)
            {
                long id = s.ContributionTaskId!.Value;
                items.Add(new(null, s.ScriptId, id, s.CreatedBy, s.Status switch
                {
                    ScriptStatus.PendingValidation => "PendingReview",
                    ScriptStatus.Validated => "Approved",
                    _ => "Rejected"
                }, null, deadlines[id]));
            }
        }
        else
        {
            var rows = await db.TaskScripts.AsNoTracking().Where(s => ids.Contains(s.TaskId))
                .Select(s => new { s.TaskId, s.TaskScriptId, s.RootTaskScriptId, s.ScriptId, s.AssigneeUserId, s.Status })
                .ToListAsync(ct);
            reserve = rows.Count(s => s.Status == TaskScriptStatus.Buffer);
            var audio = (await db.Recordings.AsNoTracking().Where(r => r.TaskId.HasValue && ids.Contains(r.TaskId.Value))
                .GroupBy(r => new { r.ScriptId, r.SpeakerId, r.SentenceVariant })
                .Select(g => g.OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId)
                    .Select(r => new { r.RecordingId, r.TaskId, r.ScriptId, r.SpeakerId, r.Status }).First())
                .ToListAsync(ct)).ToLookup(r => (r.ScriptId, (long?)r.SpeakerId));
            foreach (var group in rows.Where(r => r.Status != TaskScriptStatus.Buffer)
                .GroupBy(r => r.RootTaskScriptId ?? r.TaskScriptId).OrderBy(g => g.Key))
            {
                var row = group.MaxBy(r => r.TaskScriptId)!;
                var takes = audio[(row.ScriptId, row.AssigneeUserId)].ToList();
                var pendingTake = takes.FirstOrDefault(r => r.Status == RecordingStatus.PendingReview);
                var activeCount = takes.Count(r => r.Status is RecordingStatus.PendingReview or RecordingStatus.Approved);
                var status = row.Status switch
                {
                    TaskScriptStatus.Reported or TaskScriptStatus.Rejected => "NeedsReplacement",
                    TaskScriptStatus.Completed => "Approved",
                    _ when activeCount < 2 && pendingTake != null => "Partial",
                    _ when pendingTake != null => "PendingReview",
                    _ when takes.Any(r => r.Status == RecordingStatus.Rejected && r.TaskId == row.TaskId) => "Rejected",
                    _ => "Missing"
                };
                if (status == "Partial") partialTakes.Add(group.Key, pendingTake!.RecordingId);
                items.Add(new(group.Key, row.ScriptId, row.TaskId, row.AssigneeUserId, status,
                    status switch { "NeedsReplacement" => "Text", "Rejected" => "Audio", "Missing" or "Partial" => "Unrecorded", _ => null },
                    deadlines[row.TaskId]));
            }
        }

        int approved = items.Count(i => i.Status == "Approved");
        int rejected = items.Count(i => i.Status == "Rejected");
        int pending = items.Count(i => i.Status == "PendingReview");
        int submitted = approved + rejected + pending;
        if (root.CoordinationStage != "Reserve") pending += partialTakes.Count;
        int missing = Math.Max(0, root.TargetQty - (root.TaskType == TaskType.Recording ? approved : submitted));
        var now = clock.GetUtcNow();
        var open = children.Where(c => c.Deadline > now && c.Status == WorkTaskStatus.InProgress).ToList();
        var openIds = open.Select(c => c.TaskId).ToHashSet();
        var submittedByTask = items.CountBy(i => i.TaskId).ToDictionary();
        int unassigned = root.TaskType == TaskType.Contribution
            ? Math.Max(0, missing - open.Sum(c => Math.Max(0, c.TargetQty - submittedByTask.GetValueOrDefault(c.TaskId))))
            : items.Count(i => (i.Status is "Missing" or "NeedsReplacement" or "Rejected" ||
                root.CoordinationStage == "Reserve" && i.Status == "Partial") &&
                !openIds.Contains(i.TaskId));
        return new(new(root.TargetQty, submitted, approved + rejected, approved, rejected, pending, missing, unassigned, reserve), items, children, partialTakes);
    }

    public async Task<CoordinationTotals> Refresh(WorkTask root, CancellationToken ct, bool enteringReserve = false)
    {
        if (await ShortClosure(root, ct) is { } closedShort) return closedShort.Progress;
        var state = await Read(root, ct);
        var p = state.Progress;
        root.CoordinatedSubmitted = p.Submitted;
        root.CoordinatedDone = root.TaskType == TaskType.Recording ? p.Approved : p.Submitted;
        var changed = false;
        var approvedIds = state.Items.Where(i => i.Status == "Approved").Select(i => i.TaskScriptId).ToHashSet();
        var activeWork = await db.Rework.Where(r => r.RootTaskId == root.TaskId && r.State == "Assigned").ToListAsync(ct);
        if (root.Status == WorkTaskStatus.Completed && root.CoordinationStage == "Finished" && !Complete(root.TaskType, p))
        {
            root.CoordinationStage = root.TaskType == TaskType.Recording ? "Reserve" : "Review";
            root.Status = WorkTaskStatus.InProgress;
            root.Version++;
            changed = true;
        }
        if (!enteringReserve && root.Status == WorkTaskStatus.InProgress &&
            (root.CoordinationStage is "Reserve" or "Finished" ||
             root.TaskType == TaskType.Contribution && root.CoordinationStage == "Review")
            && Complete(root.TaskType, p))
        {
            if (root.CoordinationStage != "Finished") root.Version++;
            root.CoordinationStage = "Finished";
            root.Status = WorkTaskStatus.Completed;
            if (p.ReserveRemaining > 0)
            {
                var unused = await db.TaskScripts.Where(i => i.TaskId == root.TaskId &&
                    i.Status == TaskScriptStatus.Buffer).ToListAsync(ct);
                db.TaskScripts.RemoveRange(unused);
                p = p with { ReserveRemaining = p.ReserveRemaining - unused.Count };
            }
            changed = true;
        }
        var byTask = state.Items.ToLookup(i => i.TaskId);
        var now = clock.GetUtcNow();
        var closed = new HashSet<long>();
        foreach (var c in state.Children)
        {
            if (root.CoordinationStage is "Reserve" or "Finished" && c.ChildKind == "Retake" && c.Status == WorkTaskStatus.Completed)
                continue;
            var remaining = byTask[c.TaskId];
            var done = remaining.Count(i => i.Status == "Approved" ||
                c.TaskType == TaskType.Contribution && i.Status == "Rejected");
            // Expired work can move to another child. Keep unfinished reviews open.
            var settled = c.Deadline <= now && done == remaining.Count();
            c.Status = done >= c.TargetQty || settled ? WorkTaskStatus.Completed : WorkTaskStatus.InProgress;
            if (settled) closed.Add(c.TaskId);
        }
        if (closed.Count > 0)
        {
            var reviews = await LinkedReviews([.. closed]).Where(t => t.Status == WorkTaskStatus.InProgress).ToListAsync(ct);
            foreach (var review in reviews) review.Status = WorkTaskStatus.Completed;
        }
        foreach (var work in activeWork)
        {
            if (work.RootTaskScriptId != null ? approvedIds.Contains(work.RootTaskScriptId) :
                state.Children.Any(c => c.TaskId == work.ChildTaskId && c.Status == WorkTaskStatus.Completed))
            {
                work.State = "Resolved";
                work.ResolvedAt = clock.GetUtcNow();
            }
        }
        if (changed)
        {
            var review = await LinkedReviews([root.TaskId]).SingleOrDefaultAsync(ct);
            if (review != null && review.Status != WorkTaskStatus.Cancelled) review.Status = root.Status;
        }
        await db.SaveChangesAsync(ct);
        if (changed && root.WaveId.HasValue) await waves.RefreshStatusAsync(root.WaveId.Value, ct);
        return p;
    }

    async Task<Dictionary<long, TaskListItemDto>> Family(long[] ids, CancellationToken ct)
    {
        var rows = await tasks.GetFamilyAsync(ids, ct);
        var reviews = rows.Where(r => r.RecordingTaskId != null || r.ContributionTaskId != null)
            .ToDictionary(r => r.RecordingTaskId ?? r.ContributionTaskId!.Value);
        var stats = await Participation.LoadAsync(db, reviews.Values.Where(r => r.RecordingTaskId != null)
            .Select(r => r.TaskId).ToArray(), ct);
        var result = new Dictionary<long, TaskListItemDto>();
        var now = clock.GetUtcNow();
        foreach (var row in rows.Where(r => r.TaskType != TaskType.Review))
        {
            var detail = row.ToListItem(now);
            if (reviews.TryGetValue(row.TaskId, out var paired))
                detail = detail with { Reviewers = paired.ToListItem(now).Assignees
                    .Select(a => Participation.Apply(stats, paired.TaskId, a)).ToList(), ReviewTaskId = paired.TaskId };
            result.Add(row.TaskId, detail);
        }
        return result;
    }

    public async Task<CoordinationPage> Page(long id, long actor, bool admin, long? userId, string? status,
        string? stage, int page, int pageSize, CancellationToken ct)
    {
        if (page < 1 || pageSize is < 1 or > 200 || page > 1000000) throw Invalid("Trang không hợp lệ.");
        var root = await Load(id, actor, admin, ct, forUpdate: false);
        var state = await Read(root, ct);
        var now = clock.GetUtcNow();
        var family = await Family(state.Children.Select(c => c.TaskId).Append(id).ToArray(), ct);
        var summary = family[id];
        var childDtos = state.Children.Select(c => family[c.TaskId]).ToList();
        var kinds = childDtos.ToDictionary(c => c.TaskId, c => c.ChildKind);
        var moved = state.Children.Where(c => c.ChildKind == "Retake" && c.Status == WorkTaskStatus.Completed)
            .Select(c => c.TaskId).ToHashSet();
        var closure = await ShortClosure(root, ct);
        var items = closure == null ? state.Items : state.Items.Select(i => i.Status == "NeedsReplacement"
            ? i with { Status = "Released", Reason = null } : i);
        var filtered = items.Where(i => (userId == null || i.UserId == userId) &&
            (status == null || i.Status == status) && (stage == null || stage ==
            (i.TaskId == id || i.Status != "Approved" && root.CoordinationStage == "Reserve" &&
                moved.Contains(i.TaskId)
                ? root.CoordinationStage : kinds[i.TaskId]))).ToList();
        var reviewers = root.TaskType == TaskType.Recording
            ? summary.Reviewers?.ToList() ?? []
            : await db.TaskAssignments.Where(a => a.Task.ContributionTaskId == id &&
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed))
            .Select(a => new TaskAssigneeDto(a.UserId, a.User.FullName, a.TargetQty,
                db.ScriptReviews.Count(r => r.Script.ContributionTaskId == id && r.UserId == a.UserId),
                db.ScriptReviews.Count(r => r.Script.ContributionTaskId == id && r.UserId == a.UserId &&
                    r.Action == ScriptReviewAction.Rejected))).ToListAsync(ct);
        if (root.TaskType == TaskType.Contribution && root.CoordinationStage is "Review" or "Finished")
        {
            // Supplement tasks have their own reviewers. Scale only the original panel's workload.
            var submitted = state.Items.Count(i => i.TaskId == id);
            reviewers = reviewers.ConvertAll(r => r with
            {
                TargetQty = (int)Math.Round((decimal)submitted * (r.TargetQty ?? 0) / Math.Max(1, root.TargetQty),
                    MidpointRounding.AwayFromZero)
            });
        }
        var rows = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        var scripts = rows.Select(i => i.ScriptId).Distinct().ToArray();
        var previews = scripts.Length == 0 ? [] : await db.Scripts.Where(s => scripts.Contains(s.ScriptId))
            .ToDictionaryAsync(s => s.ScriptId, s => s.CsContent, ct);
        var rejected = rows.Where(i => i.Status == "Rejected" && i.UserId.HasValue).ToArray();
        var feedback = root.TaskType != TaskType.Recording || rejected.Length == 0 ? [] :
            await RetakeFeedbackQuery.LoadPageAsync(db, rejected.Select(i => i.TaskId).Distinct().ToArray(),
                rejected.Select(i => i.UserId!.Value).Distinct().ToArray(),
                rejected.Select(i => i.ScriptId).Distinct().ToArray(), ct);
        var details = rows.Select(i => i with
        {
            Preview = previews.GetValueOrDefault(i.ScriptId),
            RetakeReasons = feedback.GetValueOrDefault((i.TaskId, i.UserId ?? 0, i.ScriptId))
        }).ToArray();
        return new(id, root.CoordinationStage, root.Version, root.Deadline <= now && root.Status == WorkTaskStatus.InProgress,
            root.RecordingUntil is { } end ? new(end, root.ReviewUntil!.Value, root.RetakeUntil!.Value, root.FinalReviewUntil!.Value, root.ReserveUntil, root.Version) : null,
            root.WriteUntil is { } write ? new(write, root.ReviewUntil!.Value, root.Version) : null,
            closure?.Progress ?? state.Progress, childDtos, summary.Assignees, reviewers.Count > 0 ? reviewers : summary.Reviewers ?? [],
            filtered.Count, details, await ReportSummary(id, ct), closure?.CloseReason,
            root.TaskType == TaskType.Recording && root.CoordinationStage is "Review" or "Retake" or "Reserve"
                ? await CurrentPanels(root).OrderBy(t => t.TaskId).Select(t => t.TaskId).ToArrayAsync(ct) : null);
    }
}
