using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.WorkTasks;

internal record Participation(int Count, DateTimeOffset Start, decimal Minimum)
{
    internal static TaskAssigneeDto Apply(Dictionary<(long, long), Participation> stats,
        long taskId, TaskAssigneeDto item) =>
        stats.TryGetValue((taskId, item.UserId), out var p) ? item with
        {
            CompletedReviews = p.Count, ComparisonStart = p.Start,
            SuggestedMinimum = p.Minimum, BelowMinimum = p.Count < p.Minimum
        } : item;

    internal static async Task<Dictionary<(long, long), Participation>> LoadAsync(
        CodeSwitchLabelDbContext db, long[] ids, CancellationToken ct, bool combine = false)
    {
        if (ids.Length == 0) return [];
        var panel = await db.TaskAssignments.Where(a => ids.Contains(a.TaskId) &&
            a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled &&
            a.User.Email != AiReviewer.Email)
            .Select(a => new { a.TaskId, a.UserId, a.AssignedAt }).ToListAsync(ct);
        var votes = db.Reviews.Where(v => v.TaskId.HasValue && ids.Contains(v.TaskId.Value))
            .Select(v => new { Id = v.TaskId!.Value, User = v.ReviewerId, v.Recording.SpeakerId,
                v.Recording.ScriptId, v.Recording.SentenceVariant, At = v.ReviewedAt,
                Rejected = v.Decision == ReviewDecision.Rejected });
        var removed = db.TaskRecordings.Where(t => ids.Contains(t.TaskId) &&
            t.Status == TaskRecordingStatus.Reviewed && t.Recording.Status == RecordingStatus.Rejected &&
            t.Recording.DiscardedBy != null && t.Recording.DiscardedAt != null)
            .Select(t => new { Id = t.TaskId, User = t.Recording.DiscardedBy!.Value, t.Recording.SpeakerId,
                t.Recording.ScriptId, t.Recording.SentenceVariant, At = t.Recording.DiscardedAt!.Value,
                Rejected = true });

        // Resolve pairs before applying join times. Repeated takes cannot move the first completion.
        var pairs = await votes.Concat(removed)
            .GroupBy(v => new { v.Id, v.User, v.SpeakerId, v.ScriptId })
            .Select(g => new { g.Key.Id, g.Key.User,
                Mixed = g.Min(x => x.Rejected || x.SentenceVariant == SentenceVariant.CodeSwitching
                    ? (DateTimeOffset?)x.At : null),
                Pure = g.Min(x => x.Rejected || x.SentenceVariant == SentenceVariant.PureVietnamese
                    ? (DateTimeOffset?)x.At : null) }).ToListAsync(ct);
        var completed = pairs.Where(p => p.Mixed.HasValue && p.Pure.HasValue)
            .ToLookup(p => (p.Id, p.User), p => p.Mixed > p.Pure ? p.Mixed!.Value : p.Pure!.Value);
        var result = new Dictionary<(long, long), Participation>();
        if (combine && ids.Length > 1)
        {
            var members = panel.GroupBy(p => p.UserId).ToArray();
            var combined = members.ToDictionary(g => g.Key, g => g.SelectMany(p =>
                completed[(p.TaskId, p.UserId)].Where(time => time >= p.AssignedAt)).ToArray());
            foreach (var member in members)
            {
                var stats = Measure(combined, member.Key, member.Min(p => p.AssignedAt));
                foreach (var id in ids) result[(id, member.Key)] = stats;
            }
            return result;
        }
        foreach (var team in panel.GroupBy(p => p.TaskId))
        {
            var times = team.ToDictionary(p => p.UserId, p => completed[(p.TaskId, p.UserId)]
                .Where(time => time >= p.AssignedAt).ToArray());
            foreach (var member in team)
                result[(team.Key, member.UserId)] = Measure(times, member.UserId, member.AssignedAt);
        }
        return result;
    }

    internal static Participation Measure(Dictionary<long, DateTimeOffset[]> times, long user, DateTimeOffset start)
    {
        var total = times.Values.Sum(events => events.Count(time => time >= start));
        return new(times[user].Count(time => time >= start), start, 0.6m * total / times.Count);
    }
}
