using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;

namespace CodeSwitchLabel.Repositories.Repositories;

internal sealed class ReviewProgress
{
    public long TaskId { get; init; }
    public long ReviewerId { get; init; }
    public long SpeakerId { get; init; }
    public string ScriptId { get; init; } = string.Empty;
    public bool Rejected { get; init; }

    // Standalone queues use recordings. Linked tasks assign both variants to each reviewer.
    public static IQueryable<ReviewProgress> Completed(CodeSwitchLabelDbContext db)
    {
        var rounds = db.SystemConfigs.Where(c => c.ConfigKey == "review.rounds_required")
            .Select(c => (int?)Convert.ToInt32(c.ConfigValue));
        var votes = db.Reviews.Where(v => v.TaskId != null &&
            (v.Task!.RecordingTaskId == null || v.ReviewRound <= (rounds.FirstOrDefault() ?? 3) / 2 + 1)).Select(v => new
        {
            TaskId = v.TaskId!.Value, v.ReviewerId, v.Recording.SpeakerId, v.Recording.ScriptId,
            v.Recording.SentenceVariant, Rejected = v.Decision == ReviewDecision.Rejected,
            Single = v.Task!.RecordingTaskId == null ? v.RecordingId : null
        });
        // Direct audio removals do not create a vote.
        var removals = db.TaskRecordings.Where(t => t.Task.RecordingTaskId != null &&
            t.Recording.DiscardedBy != null && t.Recording.Status == RecordingStatus.Rejected &&
            t.Status == TaskRecordingStatus.Reviewed).Select(t => new
        {
            t.TaskId, ReviewerId = t.Recording.DiscardedBy!.Value, t.Recording.SpeakerId, t.Recording.ScriptId,
            t.Recording.SentenceVariant, Rejected = true, Single = (string?)null
        });
        return votes.Concat(removals)
            .GroupBy(v => new { v.TaskId, v.ReviewerId, v.SpeakerId, v.ScriptId, v.Single })
            .Where(g => g.Key.Single != null || g.Any(v => v.Rejected) ||
                g.Select(v => v.SentenceVariant).Distinct().Count() == 2)
            .Select(g => new ReviewProgress
            {
                TaskId = g.Key.TaskId, ReviewerId = g.Key.ReviewerId,
                SpeakerId = g.Key.SpeakerId, ScriptId = g.Key.ScriptId, Rejected = g.Any(v => v.Rejected)
            });
    }
}
