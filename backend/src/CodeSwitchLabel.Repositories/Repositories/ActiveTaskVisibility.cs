using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;

namespace CodeSwitchLabel.Repositories.Repositories;

// List visibility only. A child follows the stage of its original assignment.
internal static class ActiveTaskVisibility
{
    internal static IQueryable<long> Sources(CodeSwitchLabelDbContext db, bool forReviewer) =>
        from source in db.WorkTasks
        join root in db.WorkTasks on (source.ParentTaskId ?? source.TaskId) equals root.TaskId
        where root.CoordinationStage == null ||
            (forReviewer && (root.CoordinationStage == "Retake" || root.CoordinationStage == "Reserve") &&
                db.WorkTasks.Any(panel => panel.RecordingTaskId == source.TaskId &&
                    panel.Status == WorkTaskStatus.InProgress &&
                    panel.TaskRecordings.Any(r => r.Status == TaskRecordingStatus.Queued &&
                        r.Recording.Status == RecordingStatus.PendingReview))) ||
            (source.ParentTaskId == null
                ? root.CoordinationStage == (forReviewer ? "Review" :
                    source.TaskType == TaskType.Recording ? "Recording" : "Contribution")
                : (source.ChildKind == "Retake" && root.CoordinationStage == "Retake") ||
                  (source.ChildKind == "Reserve" && root.CoordinationStage == "Reserve") ||
                  (source.ChildKind == "Supplement" && root.CoordinationStage == "Review"))
        select source.TaskId;
}
