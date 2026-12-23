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
    async Task<int> AddReserve(WorkTask root, List<string> ids, CancellationToken ct)
    {
        if (root.TaskType != TaskType.Recording || ids.Count is 0 or > 100000 || ids.Distinct().Count() != ids.Count)
            throw Invalid("Danh sách dự phòng không hợp lệ.");
        var keys = ids.ToArray();
        await db.Scripts.FromSqlInterpolated($"SELECT * FROM script WHERE script_id = ANY ({keys}) ORDER BY script_id FOR UPDATE")
            .AsNoTracking().ToListAsync(ct);
        var available = TaskRepository.AvailableWarehouseScripts(db).Where(s => keys.Contains(s.ScriptId) &&
            s.Domain == root.Domain && (!root.WarehouseWaveOnly || s.WaveId == root.WaveId) &&
            (root.ImportBatchId == null || s.ImportBatchId == root.ImportBatchId) &&
            (s.WaveId == null || s.WaveId == root.WaveId) && !s.TaskScripts.Any(i => i.TaskId == root.TaskId));
        if (root.WaveId is { } waveId && !root.WarehouseWaveOnly)
            available = TaskRepository.EligibleForWave(db, available, waveId, false);
        if (await available.CountAsync(ct) != ids.Count) throw Invalid("Câu trùng, sai nguồn hoặc không còn khả dụng.");
        foreach (var key in ids)
            db.TaskScripts.Add(new TaskScript
            {
                TaskId = root.TaskId,
                ScriptId = key,
                Status = TaskScriptStatus.Buffer,
                IncludedAt = clock.GetUtcNow()
            });
        await db.SaveChangesAsync(ct);
        var state = await Read(root, ct);
        var missing = state.Items.Where(i => i.Status == "NeedsReplacement").Take(ids.Count).ToList();
        if (missing.Count == 0) return 0;
        var buffers = await AvailableBuffers(root.TaskId).Take(missing.Count).ToListAsync(ct);
        db.TaskScripts.RemoveRange(buffers);
        await db.SaveChangesAsync(ct);
        var now = clock.GetUtcNow();
        db.TaskScripts.AddRange(missing.Zip(buffers, (item, buffer) => new TaskScript
        {
            TaskId = item.TaskId,
            RootTaskScriptId = item.TaskScriptId,
            ScriptId = buffer.ScriptId,
            AssigneeUserId = item.UserId,
            Status = TaskScriptStatus.Pending,
            IncludedAt = now
        }));
        await db.SaveChangesAsync(ct);
        return buffers.Count;
    }

    IQueryable<TaskScript> AvailableBuffers(long rootId) =>
        db.TaskScripts.Where(i => i.TaskId == rootId && i.Status == TaskScriptStatus.Buffer &&
            i.Script.Status == ScriptStatus.Validated && !db.ScriptProposals.Any(p => p.ScriptId == i.ScriptId && p.Status == ProposalStatus.Pending))
            .OrderBy(i => i.TaskScriptId);

    public async Task<long?> Replace(TaskScript old, CancellationToken ct)
    {
        var task = await tasks.GetForUpdateAsync(old.TaskId, ct);
        if (task == null || (task.CoordinationStage == null && task.ParentTaskId == null && old.Status != TaskScriptStatus.Reported)) return null;
        var root = task.ParentTaskId is { } parent ? (await tasks.GetForUpdateAsync(parent, ct))! : task;
        var key = old.RootTaskScriptId ?? old.TaskScriptId;
        if (root.Status != WorkTaskStatus.InProgress || await db.TaskScripts.AnyAsync(i =>
            i.RootTaskScriptId == key && i.TaskScriptId > old.TaskScriptId && i.Task.Status != WorkTaskStatus.Cancelled, ct)) return null;
        var buffer = await AvailableBuffers(root.TaskId).FirstOrDefaultAsync(ct);
        if (buffer == null) return null;
        // Dùng dòng mới để thứ tự lần giao luôn tăng, kể cả khi kho đã được giữ từ đầu.
        db.TaskScripts.Remove(buffer);
        await db.SaveChangesAsync(ct);
        var replacement = new TaskScript
        {
            TaskId = task.TaskId,
            RootTaskScriptId = key,
            ScriptId = buffer.ScriptId,
            AssigneeUserId = old.AssigneeUserId,
            Status = TaskScriptStatus.Pending,
            IncludedAt = clock.GetUtcNow()
        };
        db.TaskScripts.Add(replacement);
        await db.SaveChangesAsync(ct);
        return replacement.TaskScriptId;
    }

    internal async Task GuardContribution(WorkTask task, long speaker, CancellationToken ct)
    {
        if (task.CoordinationStage == null && task.ParentTaskId == null) return;
        var id = task.TaskId;
        var quota = await db.TaskAssignments.Where(a => a.TaskId == id && a.UserId == speaker &&
            (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed))
            .Select(a => a.TargetQty).FirstOrDefaultAsync(ct);
        var submissions = db.Scripts.Where(s => s.ContributionTaskId == id);
        if (await submissions.CountAsync(ct) >= task.TargetQty ||
            await submissions.CountAsync(s => s.CreatedBy == speaker, ct) >= (quota ?? task.TargetQty))
            throw new ConflictException("quota_reached", "Đã đủ chỉ tiêu đóng góp.");
    }

    public async Task Cancel(WorkTask child, CancellationToken ct)
    {
        if (child.ParentTaskId == null)
        {
            if (child.CoordinationStage != null && await db.WorkTasks.AnyAsync(t =>
                t.ParentTaskId == child.TaskId && t.Status == WorkTaskStatus.InProgress, ct))
                throw new ConflictException("active_children", "Còn nhiệm vụ con đang thực hiện.");
            return;
        }
        if (await tasks.HasSubmittedWorkAsync(child.TaskId, ct))
            throw new ConflictException("child_started", "Không thể thu hồi khi đã có bài nộp.");
        var paired = await db.WorkTasks.Where(t => t.RecordingTaskId == child.TaskId || t.ContributionTaskId == child.TaskId).ToListAsync(ct);
        foreach (var review in paired) review.Status = WorkTaskStatus.Cancelled;
        foreach (var r in await db.Rework.Where(r => r.ChildTaskId == child.TaskId && r.State == "Assigned").ToListAsync(ct))
        {
            r.State = "Released";
            r.ResolvedAt = clock.GetUtcNow();
        }
        await db.SaveChangesAsync(ct);
    }
}
