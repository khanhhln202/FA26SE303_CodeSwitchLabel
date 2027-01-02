using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Repositories.Repositories;

public partial class TaskRepository
{
    // New uploads can arrive after assignment. Reserve once per pair without
    // moving existing work or loading the full task into the change tracker.
    public async Task AllocateIncomingPairAsync(long taskId, long speakerId, string scriptId, CancellationToken ct)
    {
        // The second take normally shares an existing reservation. The INSERT
        // checks again under the task lock in case another upload won the race.
        if (await db.Set<ReviewPairSlot>().AnyAsync(s => s.TaskId == taskId &&
            s.SpeakerId == speakerId && s.ScriptId == scriptId, ct)) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT task_id FROM task WHERE task_id = {taskId} AND recording_task_id IS NOT NULL FOR NO KEY UPDATE
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH settings AS (
                SELECT coalesce((SELECT config_value::int FROM system_config
                    WHERE config_key = 'review.rounds_required'), 3)/2+1 AS majority
            ), claimed AS (
                SELECT reviewer_id, speaker_id, script_id FROM review_pair_slot WHERE task_id = {taskId}
                UNION
                SELECT v.reviewer_id, r.speaker_id, r.script_id FROM review v JOIN recording r USING (recording_id)
                WHERE v.task_id = {taskId} AND v.review_round <= (SELECT majority FROM settings)
                UNION
                SELECT r.discarded_by, r.speaker_id, r.script_id FROM task_recording q JOIN recording r USING (recording_id)
                WHERE q.task_id = {taskId} AND q.status = 'reviewed' AND r.discarded_by IS NOT NULL
            ), owners AS (
                SELECT reviewer_id FROM claimed WHERE speaker_id = {speakerId} AND script_id = {scriptId}
            ), loads AS (
                SELECT reviewer_id, count(*) AS used FROM claimed GROUP BY reviewer_id
            )
            INSERT INTO review_pair_slot(task_id, reviewer_id, speaker_id, script_id)
            SELECT a.task_id, a.user_id, {speakerId}, {scriptId}
            FROM task_assignment a JOIN task t USING (task_id) LEFT JOIN loads l ON l.reviewer_id = a.user_id
            WHERE a.task_id = {taskId} AND t.recording_task_id IS NOT NULL AND a.user_id <> {speakerId}
                AND a.assignment_status IN ('active','completed')
                AND (a.user_id IN (SELECT reviewer_id FROM owners)
                     OR coalesce(a.target_qty,t.target_qty) > coalesce(l.used,0))
                AND NOT EXISTS (SELECT 1 FROM review_pair_slot s WHERE s.task_id = {taskId}
                    AND s.speaker_id = {speakerId} AND s.script_id = {scriptId})
            ORDER BY (a.user_id IN (SELECT reviewer_id FROM owners)) DESC,
                coalesce(a.target_qty,t.target_qty) - coalesce(l.used,0) DESC, a.user_id
            LIMIT (SELECT majority FROM settings)
            ON CONFLICT DO NOTHING
            """, ct);
    }

    // Called under the review task lock. Both audio variants share a slot.
    public async Task<bool> AllocateReviewPairsAsync(long taskId, int majority, CancellationToken ct)
    {
        var slots = db.Set<ReviewPairSlot>().Where(s => s.TaskId == taskId);
        var old = await slots.AsNoTracking().ToListAsync(ct);
        var remaining = await db.TaskAssignments.Where(a => a.TaskId == taskId &&
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed))
            .ToDictionaryAsync(a => a.UserId, a => a.TargetQty ?? a.Task.TargetQty, ct);
        var pending = await db.TaskRecordings.Where(q => q.TaskId == taskId &&
            q.Status == TaskRecordingStatus.Queued && q.Recording.Status == RecordingStatus.PendingReview)
            .Select(q => new { q.Recording.SpeakerId, q.Recording.ScriptId }).Distinct().ToListAsync(ct);
        async Task ClearSlots()
        {
            if (old.Count == 0) return;
            await slots.ExecuteDeleteAsync(ct);
            foreach (var entry in db.ChangeTracker.Entries<ReviewPairSlot>().Where(e => e.Entity.TaskId == taskId).ToArray())
                entry.State = EntityState.Detached;
        }
        if (pending.Count == 0 || remaining.Count == 0)
        {
            await ClearSlots();
            return true;
        }

        var votes = await db.Reviews.Where(v => v.TaskId == taskId && v.ReviewRound <= majority)
            .Select(v => new { v.Recording.SpeakerId, v.Recording.ScriptId, v.ReviewerId })
            .Union(db.TaskRecordings.Where(q => q.TaskId == taskId && q.Status == TaskRecordingStatus.Reviewed &&
                q.Recording.DiscardedBy != null).Select(q => new { q.Recording.SpeakerId, q.Recording.ScriptId,
                    ReviewerId = q.Recording.DiscardedBy!.Value })).ToListAsync(ct);
        var completed = await ReviewProgress.Completed(db).Where(p => p.TaskId == taskId).ToListAsync(ct);
        foreach (var item in completed)
            if (remaining.ContainsKey(item.ReviewerId)) remaining[item.ReviewerId]--;
        var finished = completed.Select(v => (v.SpeakerId, v.ScriptId, v.ReviewerId)).ToHashSet();
        var voters = votes.ToLookup(v => (v.SpeakerId, v.ScriptId), v => v.ReviewerId);
        var active = remaining.Keys.ToHashSet();
        var outgoing = old.Select(s => s.ReviewerId).Distinct().Except(active).ToArray();
        var incoming = active.Except(old.Select(s => s.ReviewerId)).ToArray();
        var prior = old.ToLookup(s => (s.SpeakerId, s.ScriptId), s => s.ReviewerId);
        var work = pending.Select(p =>
        {
            var key = (p.SpeakerId, p.ScriptId);
            var fixedVotes = voters[key].Where(id => active.Contains(id) ||
                finished.Contains((p.SpeakerId, p.ScriptId, id))).ToHashSet();
            foreach (var id in fixedVotes)
                if (active.Contains(id) && !finished.Contains((p.SpeakerId, p.ScriptId, id))) remaining[id]--;
            return (key, Owners: fixedVotes);
        }).OrderByDescending(x => x.Owners.Count).ThenBy(x => x.key.SpeakerId)
            .ThenBy(x => x.key.ScriptId, StringComparer.Ordinal).ToList();

        // Preserve existing slots before allocating new work. A one-for-one change
        // transfers the outgoing reviewer's exact unfinished pairs.
        foreach (var (key, fixedVotes) in work)
        {
            foreach (var owner in prior[key])
            {
                if (fixedVotes.Count >= majority || fixedVotes.Contains(owner)) continue;
                var id = outgoing.Length == 1 && incoming.Length == 1 && owner == outgoing[0]
                    ? incoming[0] : owner;
                if (remaining.GetValueOrDefault(id) > 0 && id != key.SpeakerId && fixedVotes.Add(id))
                    remaining[id]--;
            }
        }
        // If the only reviewer with spare capacity already owns this pair, move
        // an unstarted slot elsewhere. Each reviewer is visited once per search.
        bool Fill((long SpeakerId, string ScriptId) key, HashSet<long> owners, HashSet<long> visited)
        {
            foreach (var id in active.Where(id => id != key.SpeakerId && !owners.Contains(id))
                         .OrderByDescending(id => remaining[id]).ThenBy(id => id))
            {
                if (!visited.Add(id)) continue;
                if (remaining[id] > 0)
                {
                    remaining[id]--;
                    owners.Add(id);
                    return true;
                }
                foreach (var other in work)
                {
                    if (!other.Owners.Contains(id) || voters[other.key].Contains(id)) continue;
                    if (!Fill(other.key, other.Owners, visited)) continue;
                    other.Owners.Remove(id);
                    owners.Add(id);
                    return true;
                }
            }
            return false;
        }

        if (remaining.Values.Any(n => n < 0)) return false;
        foreach (var (key, owners) in work)
            while (owners.Count < Math.Min(majority, active.Count))
                if (!Fill(key, owners, [])) return false;

        await ClearSlots();
        foreach (var (key, owners) in work)
            foreach (var id in owners.Where(active.Contains))
                db.Set<ReviewPairSlot>().Add(new() { TaskId = taskId, ReviewerId = id,
                    SpeakerId = key.SpeakerId, ScriptId = key.ScriptId });
        await db.SaveChangesAsync(ct);
        return true;
    }
}
