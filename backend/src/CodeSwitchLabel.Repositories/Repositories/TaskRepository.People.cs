using CodeSwitchLabel.Repositories.Enums;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Repositories.Repositories;

public record PersonDuty(long UserId, long TaskId, string Name, TaskType Type, int Stage,
    DateTimeOffset? Deadline, int Done, int Target, bool Report, bool Doing, bool Visible);

public partial class TaskRepository
{
    // Read open families in batches. A finished turn still belongs to the workflow until it closes.
    public async Task<List<PersonDuty>> GetDutiesAsync(long? actor, bool admin, CancellationToken ct)
    {
        var open = db.WorkTasks.AsNoTracking().Where(t => t.Status == WorkTaskStatus.InProgress &&
            t.ParentTaskId == null && t.RecordingTaskId == null && t.ContributionTaskId == null &&
            t.ReportRootTaskId == null && t.CoordinationStage != "Finished");
        var blocked = ReviewRepository.BlockedRecordingTasks(db, clock.GetUtcNow());
        var roots = await open.Select(t => new
        {
            t.TaskId, t.TaskType, t.CoordinationStage, t.TargetQty, t.Deadline, t.RecordingUntil,
            t.WriteUntil, t.ReviewUntil, t.RetakeUntil, t.FinalReviewUntil, t.ReserveUntil,
            ReviewOpen = t.TaskType == TaskType.Recording && t.CoordinationStage == null && !blocked.Contains(t.TaskId),
            Name = t.Description ?? t.Wave!.WaveName,
            Visible = admin || (actor != null && (t.WaveId != null
                ? t.Wave!.AssignedTo == actor : t.CreatedBy == actor || t.AssignedManagerId == actor))
        }).ToDictionaryAsync(t => t.TaskId, ct);
        if (roots.Count == 0) return [];
        var ids = roots.Keys.ToArray();
        var family = await db.WorkTasks.AsNoTracking().Where(t => t.Status != WorkTaskStatus.Cancelled &&
            (ids.Contains(t.TaskId) || (t.ParentTaskId != null && ids.Contains(t.ParentTaskId.Value))))
            .Select(t => new { t.TaskId, Root = t.ParentTaskId ?? t.TaskId, t.ChildKind })
            .ToDictionaryAsync(t => t.TaskId, ct);
        var members = family.Keys.ToArray();
        var completed = ReviewProgress.Completed(db);
        var rows = await db.TaskAssignments.AsNoTracking().Where(a =>
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed) &&
            a.Task.Status != WorkTaskStatus.Cancelled &&
            members.Contains(a.Task.ReportRootTaskId ?? a.Task.RecordingTaskId ?? a.Task.ContributionTaskId ?? a.TaskId))
            .Select(a => new
            {
                a.UserId, a.TaskId, a.Task.TaskType, a.Task.Deadline, a.Task.Status, a.AssignmentStatus,
                Source = a.Task.ReportRootTaskId ?? a.Task.RecordingTaskId ?? a.Task.ContributionTaskId ?? a.TaskId,
                Report = a.Task.ReportRootTaskId != null,
                Reviewer = a.User.Role.RoleName == RoleName.Reviewer,
                Target = a.TargetQty ?? a.Task.TargetQty,
                Done = a.Task.ReportRootTaskId != null
                    ? db.ScriptProposals.Count(p => p.ReviewTaskId == a.TaskId && p.AssignedReviewerId == a.UserId &&
                        p.Status != ProposalStatus.Pending)
                    : a.Task.ContributionTaskId != null
                    ? db.ScriptReviews.Count(v => v.Script.ContributionTaskId == a.Task.ContributionTaskId && v.UserId == a.UserId)
                    : a.Task.TaskType == TaskType.Review
                    ? completed.Count(v => v.TaskId == a.TaskId && v.ReviewerId == a.UserId)
                    : a.Task.TaskType == TaskType.Contribution
                    ? db.Scripts.Count(s => s.ContributionTaskId == a.TaskId && s.CreatedBy == a.UserId)
                    : 0
            }).ToListAsync(ct);

        var submissions = await db.Scripts.Where(s => s.ContributionTaskId != null && ids.Contains(s.ContributionTaskId.Value))
            .GroupBy(s => s.ContributionTaskId!.Value).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var pairs = await db.Recordings.AsNoTracking().Where(v => v.TaskId != null && members.Contains(v.TaskId.Value) &&
                v.Status != RecordingStatus.QcFailed)
            .GroupBy(v => new { v.TaskId, v.SpeakerId, v.ScriptId })
            .Where(g => g.Select(v => v.SentenceVariant).Distinct().Count() >= 2)
            .Select(g => new { Id = g.Key.TaskId!.Value, g.Key.SpeakerId }).ToListAsync(ct);
        var submittedPairs = pairs.CountBy(x => x.Id).ToDictionary();
        var recorded = await SubmittedByTaskAsync(db, members, TaskType.Recording, ct);
        var videos = await db.TaskVideos.AsNoTracking().Where(v => ids.Contains(v.TaskId) &&
                v.Status != TaskVideoStatus.Cancelled && v.Status != TaskVideoStatus.Reassigned)
            .Select(v => new { v.TaskId, v.TranscriptReviewerUserId, v.LabelsReviewerUserId, v.Status }).ToListAsync(ct);
        var videoOwners = videos.SelectMany(v => new[] { v.TranscriptReviewerUserId, v.LabelsReviewerUserId }
            .Distinct().Where(id => id.HasValue).Select(id => (User: id!.Value, v.TaskId, v.Status)))
            .ToLookup(v => (v.User, v.TaskId));
        var ownedVideoTasks = videoOwners.Select(g => g.Key.TaskId).ToHashSet();
        var duties = new List<PersonDuty>();
        foreach (var group in rows.GroupBy(a => (a.UserId, Root: family[a.Source].Root)))
        {
            var root = roots[group.Key.Root];
            if (root.TaskType == TaskType.Video && ownedVideoTasks.Contains(group.Key.Root)) continue;
            var stage = root.CoordinationStage switch
            {
                "Review" => 2, "Retake" => 3, "Reserve" => 4,
                _ => root.TaskType == TaskType.Review ? 2 : 1
            };
            var turns = group.Select(a =>
            {
                var child = family[a.Source].ChildKind;
                var current = a.Report || root.TaskType == TaskType.Video || child switch
                {
                    "Retake" => stage == 3,
                    "Reserve" => stage == 4,
                    "Supplement" => true,
                    _ => a.Reviewer ? stage == 2 || root.ReviewOpen : stage == 1
                };
                var done = a.TaskType == TaskType.Recording
                    ? recorded.GetValueOrDefault(a.TaskId)?.GetValueOrDefault(a.UserId) ?? 0 : a.Done;
                var target = a.Target;
                // A planned review quota does not make unsubmitted pairs actionable.
                if (a.Reviewer && !a.Report && root.TaskType == TaskType.Recording && current)
                    target = Math.Min(target, Math.Max(done, submittedPairs.GetValueOrDefault(a.Source)));
                if (stage == 2 && root.TaskType == TaskType.Contribution && a.Reviewer && child == null)
                {
                    var submitted = submissions.GetValueOrDefault(root.TaskId);
                    target = (int)Math.Round((decimal)submitted * target / Math.Max(1, root.TargetQty), MidpointRounding.AwayFromZero);
                }
                var doing = current && a.Status == WorkTaskStatus.InProgress &&
                    a.AssignmentStatus == AssignmentStatus.Active && done < target;
                return new { a.Report, current, doing, done, target, a.Deadline, a.TaskId };
            }).OrderByDescending(x => x.doing).ThenByDescending(x => x.current)
                .ThenByDescending(x => x.Report && x.doing).ThenByDescending(x => x.TaskId).ToList();
            var turn = turns[0];
            var same = turns.Where(x => x.current && x.Report == turn.Report).ToList();
            var deadline = turn.Report ? turn.Deadline ?? root.Deadline : (stage switch
            {
                2 => root.ReviewUntil,
                3 => group.First().Reviewer ? root.FinalReviewUntil : root.RetakeUntil,
                4 => root.ReserveUntil,
                _ => root.WriteUntil ?? root.RecordingUntil
            }) ?? turn.Deadline ?? root.Deadline;
            duties.Add(new(group.Key.UserId, root.TaskId, root.Name ?? $"Nhiệm vụ #{root.TaskId}",
                root.TaskType, stage, deadline, same.Count == 0 ? turn.done : same.Sum(x => x.done),
                same.Count == 0 ? turn.target : same.Sum(x => x.target), turn.Report, turn.doing, root.Visible));
        }
        foreach (var group in videoOwners)
        {
            var root = roots[group.Key.TaskId];
            var done = group.Count(v => v.Status == TaskVideoStatus.Reviewed);
            duties.Add(new(group.Key.User, root.TaskId, root.Name ?? $"Nhiệm vụ #{root.TaskId}",
                TaskType.Video, 1, root.Deadline, done, group.Count(), false, done < group.Count(), root.Visible));
        }
        return duties;
    }
}
