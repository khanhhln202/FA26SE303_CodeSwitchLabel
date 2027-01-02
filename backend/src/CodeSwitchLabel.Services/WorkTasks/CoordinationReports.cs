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
                Description = $"(Câu báo lỗi) {root.Description ?? root.Domain}",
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
    }

    public async Task<PagedResult<ReportItem>> Reports(long id, long actor, bool admin, string status,
        int page, int pageSize, CancellationToken ct)
    {
        await Load(id, actor, admin, ct, false);
        if (page is < 1 or > 1000000 || pageSize is < 1 or > 200 || status is not ("unassigned" or "pending"))
            throw CoordinationRules.Invalid("Bộ lọc hoặc phân trang không hợp lệ.");
        var query = db.ScriptProposals.Where(p => p.Kind == ProposalKind.Report && p.Status == ProposalStatus.Pending &&
            p.ReviewTask!.ReportRootTaskId == id && p.ReviewTask.Status == WorkTaskStatus.InProgress &&
            (status == "pending" || p.AssignedReviewerId == null));
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(p => p.ProposalId).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new ReportItem(p.ProposalId, p.ScriptId, p.AssignedReviewerId, "Pending")).ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    // The review task is locked before any proposal changes, including draft and resolve.
    internal async Task AssignReports(WorkTask review, List<long> users, List<long>? proposalIds, CancellationToken ct)
    {
        if (proposalIds is not { Count: > 0 })
            throw new UnprocessableException("report_assignment_invalid", "Phải chọn ít nhất một câu báo lỗi.");
        var rows = await db.ScriptProposals.Where(p => p.ReviewTaskId == review.TaskId && p.Kind == ProposalKind.Report)
            .OrderBy(p => p.ProposalId).ToListAsync(ct);
        var ids = proposalIds.ToHashSet();
        var pending = rows.Where(p => p.Status == ProposalStatus.Pending).ToList();
        var targets = pending.Where(p => ids.Contains(p.ProposalId)).ToList();
        if (ids.Count != proposalIds.Count || ids.Count != targets.Count)
            throw new ConflictException("report_unavailable", "Danh sách câu báo lỗi không còn hợp lệ.");
        int index = 0;
        foreach (var p in targets)
            p.AssignedReviewerId = users[index++ % users.Count];

        // Historical decisions stay on the proposal, but a removed reviewer must
        // not rejoin the panel when another report arrives during a retake.
        var selected = pending.Select(p => p.AssignedReviewerId).OfType<long>().ToHashSet();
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
        var items = await db.ScriptProposals.Where(p => p.Reports.Any(r => r.RootTaskId == rootId))
            .Select(p => new { p.AssignedReviewerId, p.Status }).ToListAsync(ct);
        if (items.Count == 0) return null;
        var id = await db.WorkTasks.Where(t => t.ReportRootTaskId == rootId).Select(t => (long?)t.TaskId).SingleOrDefaultAsync(ct);
        int waiting = items.Count(p => p.Status == ProposalStatus.Pending);
        return new(id, items.Count, items.Count - waiting, waiting,
            items.GroupBy(p => p.AssignedReviewerId).Select(g => new ReportLoad(g.Key, g.Count(),
                g.Count(p => p.Status == ProposalStatus.Pending))).ToList());
    }
}
