using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Common;

internal static class RetakeFeedbackQuery
{
    internal static async Task<Dictionary<string, List<RetakeFeedback>>> LoadAsync(
        CodeSwitchLabelDbContext db, long root, long speakerId, string[] ids, CancellationToken ct)
    {
        var rejected = await db.Recordings.AsNoTracking()
            .Where(r => r.TaskId == root && r.SpeakerId == speakerId && ids.Contains(r.ScriptId) &&
                r.Status == RecordingStatus.Rejected && r.DiscardedBy != speakerId)
            .OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId)
            .Select(r => new { r.ScriptId, r.SentenceVariant, r.DiscardNote,
                Reviews = r.Reviews.Where(v => v.Decision == ReviewDecision.Rejected)
                    .SelectMany(v => v.RejectionReasons.Select(reason =>
                        new RetakeFeedback(reason.Reason.ReasonCode, v.Comment))).ToList() })
            .ToListAsync(ct);
        return rejected.DistinctBy(r => (r.ScriptId, r.SentenceVariant))
            .GroupBy(r => r.ScriptId).ToDictionary(g => g.Key, g =>
                g.SelectMany(r => r.DiscardNote == null ||
                    r.DiscardNote.StartsWith("Loại theo cặp:", StringComparison.Ordinal)
                        ? r.Reviews : DiscardReasons(r.DiscardNote))
                    .Distinct().ToList());
    }

    // RejectAudio stores "code1, code2 — comment" instead of a review vote.
    private static List<RetakeFeedback> DiscardReasons(string note)
    {
        var parts = note.Split(" — ", 2);
        return parts[0].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(code => new RetakeFeedback(code, parts.ElementAtOrDefault(1))).ToList();
    }
}
