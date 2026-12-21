using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.WorkTasks;

public sealed partial class CoordinationService
{
    // Caller holds the root task lock. A report review must never enter the audio task family.
    internal async Task EnsureReportReview(WorkTask root, CancellationToken ct)
    {
        var pending = await db.ScriptProposals.Where(p => p.Status == ProposalStatus.Pending &&
            p.Kind == ProposalKind.Report && p.ReviewTaskId == null &&
            p.Reports.Any(r => r.RootTaskId == root.TaskId)).OrderBy(p => p.ProposalId).ToListAsync(ct);
        if (pending.Count == 0) return;

        var deadline = root.CoordinationStage switch
        {
            "Retake" => root.FinalReviewUntil,
            "Reserve" => root.ReserveUntil,
            _ => root.ReviewUntil
        };
        var review = await db.WorkTasks.SingleOrDefaultAsync(t => t.ReportRootTaskId == root.TaskId, ct);
        if (review == null)
        {
            review = new WorkTask
            {
                ReportRootTaskId = root.TaskId, TaskType = TaskType.Review, CreatedBy = root.CreatedBy,
                AssignedManagerId = root.AssignedManagerId, Domain = root.Domain, WaveId = root.WaveId,
                Description = $"Câu báo lỗi – {root.Description ?? root.Domain}",
                CreatedAt = clock.GetUtcNow(), StartDate = root.StartDate, Deadline = deadline,
                EnforceDeadline = true, Status = WorkTaskStatus.InProgress, TargetQty = pending.Count
            };
            db.WorkTasks.Add(review);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            review = (await tasks.GetForUpdateAsync(review.TaskId, ct))!;
            if (review.Status == WorkTaskStatus.Cancelled) return;
            review.Deadline = deadline;
            review.TargetQty += pending.Count;
            review.Status = WorkTaskStatus.InProgress;
        }
        foreach (var p in pending) p.ReviewTaskId = review.TaskId;
        await db.SaveChangesAsync(ct);
        var users = await db.TaskAssignments.Where(a => a.TaskId == review.TaskId &&
            a.User.Status == UserStatus.Active && a.User.Role.RoleName == RoleName.Reviewer &&
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed))
            .OrderBy(a => a.UserId).Select(a => a.UserId).ToListAsync(ct);
        if (users.Count == 0)
            users = await db.TaskAssignments.Where(a => (a.Task.RecordingTaskId == root.TaskId || a.TaskId == root.TaskId)
                && a.Task.Status != WorkTaskStatus.Cancelled && a.User.Status == UserStatus.Active
                && a.User.Role.RoleName == RoleName.Reviewer &&
                (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed))
                .OrderByDescending(a => a.Task.RecordingTaskId == root.TaskId).ThenBy(a => a.UserId)
                .Select(a => a.UserId).Take(1).ToListAsync(ct);
        if (users.Count > 0) await AssignReports(review, users, ct);
    }

    // The review task is locked before any proposal changes, including draft and resolve.
    internal async Task AssignReports(WorkTask review, List<long> users, CancellationToken ct)
    {
        var rows = await db.ScriptProposals.Where(p => p.ReviewTaskId == review.TaskId)
            .OrderBy(p => p.ProposalId).ToListAsync(ct);
        int index = 0;
        foreach (var p in rows.Where(p => p.Status == ProposalStatus.Pending))
            p.AssignedReviewerId = users[index++ % users.Count];

        // Historical decisions stay on the proposal, but a removed reviewer must
        // not rejoin the panel when another report arrives during a retake.
        var selected = users.ToHashSet();
        var quotas = rows.Where(p => p.AssignedReviewerId is long id && selected.Contains(id))
            .CountBy(p => p.AssignedReviewerId!.Value).ToDictionary();
        var active = await db.TaskAssignments.Where(a => a.TaskId == review.TaskId &&
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed))
            .ToListAsync(ct);
        foreach (var a in active)
        {
            if (!quotas.Remove(a.UserId, out var qty)) a.AssignmentStatus = AssignmentStatus.Reassigned;
            else
            {
                a.TargetQty = qty;
                a.AssignmentStatus = rows.Any(p => p.AssignedReviewerId == a.UserId && p.Status == ProposalStatus.Pending)
                    ? AssignmentStatus.Active : AssignmentStatus.Completed;
            }
        }
        foreach (var (id, qty) in quotas) review.Assignments.Add(NewAssignment(id, qty, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }

    async Task<ReportProgress?> ReportSummary(long rootId, CancellationToken ct)
    {
        var id = await db.WorkTasks.Where(t => t.ReportRootTaskId == rootId).Select(t => (long?)t.TaskId).SingleOrDefaultAsync(ct);
        var items = await db.ScriptProposals.Where(p => p.Reports.Any(r => r.RootTaskId == rootId))
            .Select(p => new { p.AssignedReviewerId, p.Status }).ToListAsync(ct);
        if (items.Count == 0) return null;
        int waiting = items.Count(p => p.Status == ProposalStatus.Pending);
        return new(id, items.Count, items.Count - waiting, waiting,
            items.GroupBy(p => p.AssignedReviewerId).Select(g => new ReportLoad(g.Key, g.Count(),
                g.Count(p => p.Status == ProposalStatus.Pending))).ToList());
    }
}
