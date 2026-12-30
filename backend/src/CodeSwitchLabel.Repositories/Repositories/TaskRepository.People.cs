using CodeSwitchLabel.Repositories.Enums;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Repositories.Repositories;

public record PersonDuty(long UserId, long TaskId, string Name, TaskType Type, int Stage,
    DateTimeOffset? Deadline, int Done, int Target, bool Report, bool Doing, bool Visible);

public partial class TaskRepository
{
    public static int SplitQuotaAt(int targetQty, int count, int index)
    {
        if (count <= 0) return targetQty;
        if (index < 0 || index >= count) index = 0;
        return Math.Max(1, targetQty / count + (index < targetQty % count ? 1 : 0));
    }

    // Read open families in batches. A finished turn still belongs to the workflow until it closes.
    public async Task<List<PersonDuty>> GetDutiesAsync(long? actor, bool admin, CancellationToken ct,
        int roundsRequired = 3, DateTimeOffset? hideTiesNewerThan = null)
    {
        var open = db.WorkTasks.AsNoTracking().Where(t => t.Status == WorkTaskStatus.InProgress &&
            t.ParentTaskId == null && t.RecordingTaskId == null && t.ContributionTaskId == null &&
            t.ReportRootTaskId == null && t.CoordinationStage != "Finished");
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime);
        var roots = await open.Select(t => new
        {
            t.TaskId, t.TaskType, t.CoordinationStage, t.TargetQty, t.Deadline, t.RecordingUntil,
            t.WriteUntil, t.ReviewUntil, t.RetakeUntil, t.FinalReviewUntil, t.ReserveUntil,
            t.StartDate,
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
        var locked = HardLockedTasks(now);
        var rows = await db.TaskAssignments.AsNoTracking().Where(a =>
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed) &&
            a.Task.Status != WorkTaskStatus.Cancelled &&
            members.Contains(a.Task.ReportRootTaskId ?? a.Task.RecordingTaskId ?? a.Task.ContributionTaskId ?? a.TaskId))
            .OrderBy(a => a.User.FullName).ThenBy(a => a.UserId)
            .Select(a => new
            {
                a.UserId, a.TaskId, a.Task.TaskType, a.Task.Deadline, a.Task.EnforceDeadline, a.Task.Status, a.AssignmentStatus,
                Source = a.Task.ReportRootTaskId ?? a.Task.RecordingTaskId ?? a.Task.ContributionTaskId ?? a.TaskId,
                Report = a.Task.ReportRootTaskId != null,
                Locked = (a.Task.TaskType == TaskType.Recording || a.Task.TaskType == TaskType.Contribution) &&
                    locked.Any(t => t.TaskId == a.TaskId),
                Reviewer = a.Task.TaskType == TaskType.Review,
                TextReady = a.Task.TaskType == TaskType.Review && db.ScriptQueue.Any(q =>
                    q.Stage == QueueStage.TextReview && (q.State == QueueState.Queued || q.State == QueueState.Claimed) &&
                    (q.TaskId == a.TaskId || (q.TaskId == null && a.Task.ContributionTaskId != null)) &&
                    q.Script.ContributionTaskId == a.Task.ContributionTaskId &&
                    q.Script.Status == ScriptStatus.PendingValidation),
                a.TargetQty, TeamTarget = a.Task.TargetQty, a.Task.RecordingTaskId,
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

        var quotas = rows
            .GroupBy(a => a.TaskId)
            .SelectMany(team => team.Select((a, index) => new
            {
                a.TaskId, a.UserId,
                Target = a.TargetQty ?? (a.RecordingTaskId != null ? a.TeamTarget
                    : SplitQuotaAt(a.TeamTarget, team.Count(), index))
            })).ToDictionary(a => (a.TaskId, a.UserId), a => a.Target);
        var submissions = await db.Scripts.Where(s => s.ContributionTaskId != null && ids.Contains(s.ContributionTaskId.Value))
            .GroupBy(s => s.ContributionTaskId!.Value).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var eligible = ReviewRepository.ReviewableRecordings(db, now, roundsRequired, hideTiesNewerThan);
        var remaining = await (from tr in db.TaskRecordings
            join take in eligible on tr.RecordingId equals take.RecordingId
            join a in db.TaskAssignments on tr.TaskId equals a.TaskId
            where members.Contains(tr.Task.RecordingTaskId ?? tr.TaskId)
                && tr.Status == TaskRecordingStatus.Queued && a.AssignmentStatus == AssignmentStatus.Active
                && a.UserId != take.SpeakerId && !take.Reviews.Any(v => v.ReviewerId == a.UserId)
                && (tr.Task.RecordingTaskId == null || !db.Reviews.Any(v => v.TaskId == tr.TaskId && v.ReviewerId == a.UserId &&
                    v.Decision == ReviewDecision.Rejected && v.ReviewedAt >= take.RecordedAt &&
                    v.Recording.ScriptId == take.ScriptId && v.Recording.SpeakerId == take.SpeakerId))
            select new { tr.TaskId, a.UserId, take.SpeakerId, take.ScriptId,
                Single = tr.Task.RecordingTaskId == null ? take.RecordingId : null })
            .Distinct().GroupBy(p => new { p.TaskId, p.UserId })
            .Select(g => new { g.Key.TaskId, g.Key.UserId, Count = g.Count() })
            .ToDictionaryAsync(p => (p.TaskId, p.UserId), p => p.Count, ct);
        var recorded = await SubmittedByTaskAsync(db, members, TaskType.Recording, ct);
        var videos = await db.TaskVideos.AsNoTracking().Where(v => ids.Contains(v.TaskId) &&
                v.Status != TaskVideoStatus.Cancelled && v.Status != TaskVideoStatus.Reassigned)
            .Select(v => new { v.TaskId, v.TranscriptReviewerUserId, v.LabelsReviewerUserId, v.Status, v.Video.ClaimedBy }).ToListAsync(ct);
        var videoOwners = videos.SelectMany(v => new[] { v.TranscriptReviewerUserId, v.LabelsReviewerUserId }
            .Distinct().Where(id => id.HasValue).Select(id => (User: id!.Value, v.TaskId, v.Status, v.ClaimedBy)))
            .ToLookup(v => (v.User, v.TaskId));
        var ownedVideoTasks = videoOwners.Select(g => g.Key.TaskId).ToHashSet();
        var duties = new List<PersonDuty>();
        foreach (var group in rows.GroupBy(a => (a.UserId, Root: family[a.Source].Root)))
        {
            var root = roots[group.Key.Root];
            if (root.TaskType == TaskType.Video && ownedVideoTasks.Contains(group.Key.Root)) continue;
            var phase = root.CoordinationStage;
            if (phase == null && root.RecordingUntil != null)
                phase = now < root.RecordingUntil ? "Recording" : now < root.ReviewUntil ? "Review"
                    : now < root.RetakeUntil ? "Retake" : now < root.FinalReviewUntil ? "FinalReview" : "Closed";
            var stage = phase switch
            {
                "Review" => 2, "Retake" or "FinalReview" or "Closed" => 3, "Reserve" => 4,
                _ => root.TaskType == TaskType.Review ? 2 : 1
            };
            var turns = group.Select(a =>
            {
                var child = family[a.Source].ChildKind;
                var current = a.Report || root.TaskType == TaskType.Video || child switch
                {
                    "Retake" => stage == 3,
                    "Reserve" => stage == 4,
                    "Supplement" => !a.Reviewer || a.TextReady,
                    _ when root.TaskType == TaskType.Review =>
                        a.TextReady || remaining.ContainsKey((a.TaskId, a.UserId)),
                    _ when root.TaskType == TaskType.Contribution && a.Reviewer =>
                        (phase == null || stage == 2) && a.TextReady,
                    _ when root.TaskType == TaskType.Recording && root.CoordinationStage == null =>
                        a.Reviewer ? phase is null or "Review" or "FinalReview" : phase is null or "Recording" or "Retake",
                    _ => a.Reviewer ? stage == 2 : stage == 1
                };
                var done = a.TaskType == TaskType.Recording
                    ? recorded.GetValueOrDefault(a.TaskId)?.GetValueOrDefault(a.UserId) ?? 0 : a.Done;
                var quota = quotas.GetValueOrDefault((a.TaskId, a.UserId), a.TargetQty ?? a.TeamTarget);
                var target = quota;
                // A planned review quota does not make unsubmitted pairs actionable.
                if (a.Reviewer && !a.Report && root.TaskType == TaskType.Recording && current)
                    target = Math.Min(target, done + remaining.GetValueOrDefault((a.TaskId, a.UserId)));
                if (stage == 2 && root.TaskType == TaskType.Contribution && a.Reviewer && child == null)
                {
                    var submitted = submissions.GetValueOrDefault(root.TaskId);
                    target = (int)Math.Round((decimal)submitted * target / Math.Max(1, root.TargetQty), MidpointRounding.AwayFromZero);
                }
                var doing = current && !a.Locked && !(root.StartDate > today) && a.Status == WorkTaskStatus.InProgress &&
                    !(a.TaskType == TaskType.Review && a.EnforceDeadline && a.Deadline < now) &&
                    a.AssignmentStatus == AssignmentStatus.Active &&
                    done < (root.TaskType == TaskType.Contribution ? quota : target);
                return new { a.Report, Child = child != null, current, doing, done, target, a.Deadline, a.TaskId };
            }).OrderByDescending(x => x.doing).ThenByDescending(x => x.current)
                .ThenByDescending(x => x.Report && x.doing).ThenByDescending(x => x.TaskId).ToList();
            var turn = turns[0];
            var same = turns.Where(x => x.current && x.Report == turn.Report).ToList();
            var childDeadline = same.Where(x => x.doing && x.Child).Min(x => x.Deadline);
            var deadline = turn.Report ? turn.Deadline ?? root.Deadline : (stage switch
            {
                2 => root.ReviewUntil,
                3 => group.First().Reviewer || phase is "FinalReview" or "Closed" ? root.FinalReviewUntil : root.RetakeUntil,
                4 => root.ReserveUntil,
                _ => root.WriteUntil ?? root.RecordingUntil
            }) ?? turn.Deadline ?? root.Deadline;
            if (childDeadline.HasValue && (deadline == null || childDeadline < deadline)) deadline = childDeadline;
            duties.Add(new(group.Key.UserId, root.TaskId, root.Name ?? $"Nhiệm vụ #{root.TaskId}",
                root.TaskType, stage, deadline, same.Count == 0 ? turn.done : same.Sum(x => x.done),
                same.Count == 0 ? turn.target : same.Sum(x => x.target), turn.Report, turn.doing, root.Visible));
        }
        foreach (var group in videoOwners)
        {
            var root = roots[group.Key.TaskId];
            var done = group.Count(v => v.Status == TaskVideoStatus.Reviewed);
            var doing = group.Any(v => v.Status != TaskVideoStatus.Reviewed &&
                (root.Deadline == null || root.Deadline > now || v.ClaimedBy == group.Key.User));
            duties.Add(new(group.Key.User, root.TaskId, root.Name ?? $"Nhiệm vụ #{root.TaskId}",
                TaskType.Video, 1, root.Deadline, done, group.Count(), false, doing, root.Visible));
        }
        return duties;
    }
}
