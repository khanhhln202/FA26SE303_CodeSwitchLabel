using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Implementations;

public class FreeBatchService(CodeSwitchLabelDbContext db, TimeProvider clock) : IFreeBatchService
{
    public async Task<IReadOnlyList<FreeBatchDto>> ListAsync(CancellationToken ct = default)
    {
        var rows = await db.FreeBatches.AsNoTracking()
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                Batch = b,
                Domain = b.Scripts.Select(x => x.Script.Domain).FirstOrDefault() ?? string.Empty,
                Count = b.Scripts.Count,
                Available = b.Scripts.Count(x =>
                    x.Script.Status == ScriptStatus.Validated &&
                    !x.Script.Recordings.Any() &&
                    !x.Script.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
                    !x.Script.TaskScripts.Any(ts =>
                        (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped) &&
                        ts.Task.TaskType == TaskType.Recording &&
                        ts.Task.Status == WorkTaskStatus.InProgress))
            })
            .ToListAsync(ct);

        return rows.Select(x => new FreeBatchDto(
            x.Batch.FreeBatchId, x.Batch.Name, x.Domain, x.Batch.CreatedBy, x.Batch.CreatedAt,
            x.Count, x.Available)).ToList();
    }

    public async Task<PagedResult<FreeBatchDto>> SearchAsync(
        PageRequest request, string? status, CancellationToken ct = default)
    {
        var rows = await db.FreeBatches.AsNoTracking()
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.FreeBatchId,
                b.Name,
                Domain = b.Scripts.Select(x => x.Script.Domain).FirstOrDefault() ?? string.Empty,
                b.CreatedBy,
                b.CreatedAt,
                ScriptCount = b.Scripts.Count,
                AvailableCount = b.Scripts.Count(x =>
                    x.Script.Status == ScriptStatus.Validated &&
                    !x.Script.Recordings.Any() &&
                    !x.Script.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
                    !x.Script.TaskScripts.Any(ts =>
                        (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped) &&
                        ts.Task.TaskType == TaskType.Recording &&
                        ts.Task.Status == WorkTaskStatus.InProgress)),
                InTaskCount = b.Scripts.Count(x =>
                    x.Script.TaskScripts.Any(ts =>
                        ts.Task.Status == WorkTaskStatus.InProgress &&
                        ts.Task.TaskType == TaskType.Recording &&
                        (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped))),
                RecordedCount = b.Scripts.Count(x => x.Script.Recordings.Any())
            })
            .ToListAsync(ct);

        var dtos = rows.Select(x => new FreeBatchDto(
            x.FreeBatchId,
            x.Name,
            x.Domain,
            x.CreatedBy,
            x.CreatedAt,
            x.ScriptCount,
            x.AvailableCount,
            null,
            x.InTaskCount,
            x.RecordedCount,
            Math.Max(0, x.ScriptCount - x.AvailableCount - x.InTaskCount - x.RecordedCount))).ToList();

        if (!string.IsNullOrWhiteSpace(status))
        {
            dtos = dtos.Where(x =>
                status.Equals("available", StringComparison.OrdinalIgnoreCase)
                    ? x.AvailableCount > 0
                    : status.Equals("recorded", StringComparison.OrdinalIgnoreCase)
                        ? x.RecordedCount > 0
                        : status.Equals("inTask", StringComparison.OrdinalIgnoreCase)
                            ? x.InTaskCount > 0
                            : status.Equals("locked", StringComparison.OrdinalIgnoreCase)
                                ? x.LockedCount > 0
                                : true).ToList();
        }

        var total = dtos.Count;
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        return new PagedResult<FreeBatchDto>(
            dtos.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            page,
            pageSize,
            total);
    }

    public async Task<FreeBatchDto> GetAsync(long batchId, CancellationToken ct = default)
    {
        var batch = await db.FreeBatches.AsNoTracking()
            .Include(b => b.Sources)
            .Include(b => b.Scripts).ThenInclude(x => x.Script)
            .ThenInclude(s => s.Recordings)
            .Include(b => b.Scripts).ThenInclude(x => x.Script).ThenInclude(s => s.Proposals)
            .Include(b => b.Scripts).ThenInclude(x => x.Script)
            .ThenInclude(s => s.TaskScripts).ThenInclude(ts => ts.Task)
            .SingleOrDefaultAsync(b => b.FreeBatchId == batchId, ct)
            ?? throw new NotFoundException("free_batch_not_found", $"Không tìm thấy Free Batch #{batchId}.");

        var scripts = batch.Scripts.OrderBy(x => x.Script.ScriptId)
            .Select(x => new FreeBatchScriptDto(
                x.Script.ScriptId, x.Script.CsContent, x.Script.ViContent, x.Script.Domain,
                x.Script.CreatedBy, x.Script.ImportBatchId, x.Script.ContributionTaskId,
                x.Script.WaveId, x.Script.CreatedAt, IsAvailable(x.Script)))
            .ToList();

        var recordedCount = scripts.Count(s =>
            s.ScriptId is not null &&
            batch.Scripts.Any(x => x.ScriptId == s.ScriptId && x.Script.Recordings.Any()));
        var inTaskCount = scripts.Count(s =>
            s.ScriptId is not null &&
            batch.Scripts.Any(x => x.ScriptId == s.ScriptId &&
                x.Script.TaskScripts.Any(ts =>
                    ts.Task.Status == WorkTaskStatus.InProgress &&
                    ts.Task.TaskType == TaskType.Recording &&
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped))));
        var availableCount = scripts.Count(s => s.IsAvailable);
        var lockedCount = scripts.Count - availableCount - recordedCount - inTaskCount;
        return new FreeBatchDto(batch.FreeBatchId, batch.Name,
            scripts.FirstOrDefault()?.Domain ?? string.Empty, batch.CreatedBy,
            batch.CreatedAt, scripts.Count, availableCount, scripts,
            inTaskCount, recordedCount, Math.Max(0, lockedCount),
            [.. batch.Sources.Where(s => s.SourceFreeBatchId.HasValue)
                .Select(s => s.SourceFreeBatchId!.Value).Order()],
            [.. batch.Sources.Where(s => s.SourceWaveId.HasValue)
                .Select(s => s.SourceWaveId!.Value).Order()]);
    }

    public async Task<PagedResult<FreeBatchScriptDto>> GetScriptsAsync(
        long batchId, PageRequest request, CancellationToken ct = default)
    {
        if (!await db.FreeBatches.AnyAsync(b => b.FreeBatchId == batchId, ct))
            throw new NotFoundException("free_batch_not_found", $"Không tìm thấy Free Batch #{batchId}.");

        var query = db.FreeBatchScripts.AsNoTracking()
            .Where(x => x.FreeBatchId == batchId)
            .OrderBy(x => x.ScriptId)
            .Select(x => new FreeBatchScriptDto(
                x.ScriptId,
                x.Script.CsContent,
                x.Script.ViContent,
                x.Script.Domain,
                x.Script.CreatedBy,
                x.Script.ImportBatchId,
                x.Script.ContributionTaskId,
                x.Script.WaveId,
                x.Script.CreatedAt,
                x.Script.Status == ScriptStatus.Validated &&
                !x.Script.Recordings.Any() &&
                !x.Script.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
                !x.Script.TaskScripts.Any(ts =>
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped) &&
                    ts.Task.TaskType == TaskType.Recording &&
                    ts.Task.Status == WorkTaskStatus.InProgress)));

        var total = await query.CountAsync(ct);
        var items = await query
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(ct);
        return new PagedResult<FreeBatchScriptDto>(items, request.Page, request.PageSize, total);
    }

    public async Task<PagedResult<FreeBatchScriptDto>> GetContributionPoolAsync(
        ContributionPoolQuery query, CancellationToken ct = default)
    {
        var domain = query.Domain!.Trim();
        var scripts = FreeDomainPoolQuery(domain)
            .Where(s => !s.Recordings.Any(r =>
                r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview))
            .Where(s => !s.Proposals.Any(p => p.Status == ProposalStatus.Pending))
            .Where(s => !s.TaskScripts.Any(ts =>
                (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Reported || ts.Status == TaskScriptStatus.Skipped) &&
                ts.Task.TaskType == TaskType.Recording &&
                ts.Task.Status != WorkTaskStatus.Cancelled));

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var total = await scripts.CountAsync(ct);
        if (total == 0) return new([], page, pageSize, 0);
        var items = await scripts.OrderBy(s => s.CreatedAt).ThenBy(s => s.ScriptId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new FreeBatchScriptDto(
                s.ScriptId, s.CsContent, s.ViContent, s.Domain, s.CreatedBy,
                s.ImportBatchId, s.ContributionTaskId, s.WaveId, s.CreatedAt, true))
            .ToListAsync(ct);
        return new PagedResult<FreeBatchScriptDto>(
            items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<DomainPoolDto>> GetDomainPoolsAsync(CancellationToken ct = default)
    {
        var domains = await db.Domains.AsNoTracking()
            .Where(d => d.IsActive)
            .OrderBy(d => d.Name)
            .Select(d => new { d.Code, d.Name })
            .ToListAsync(ct);

        // Aggregate once per domain. The priority order matches CountPoolStates.
        var byDomain = await db.Database.SqlQuery<PoolCounts>($"""
            WITH pool AS MATERIALIZED (
                SELECT s.domain, fb.script_id IS NOT NULL AS migrated,
                    CASE WHEN EXISTS (SELECT FROM recording r WHERE r.script_id=s.script_id
                                         AND r.status IN ('approved','pending_review')) THEN 'recorded'
                         WHEN EXISTS (SELECT FROM task_script ts JOIN task t USING(task_id)
                                       WHERE ts.script_id=s.script_id AND ts.status='reported' AND t.status<>'cancelled')
                           OR EXISTS (SELECT FROM script_proposal p WHERE p.script_id=s.script_id AND p.status='pending') THEN 'locked'
                         WHEN EXISTS (SELECT FROM task_script ts JOIN task t USING(task_id)
                                       WHERE ts.script_id=s.script_id AND ts.status IN ('pending','buffer','skipped')
                                         AND t.status<>'cancelled' AND t.task_type='recording') THEN 'assigned'
                         ELSE 'available' END AS state
                FROM script s LEFT JOIN free_batch_script fb USING(script_id)
                WHERE s.status='validated' AND s.contribution_task_id IS NULL AND s.wave_id IS NULL
                  AND (fb.script_id IS NOT NULL OR s.import_batch_id IS NULL)
            )
            SELECT domain AS "Domain", count(*)::int AS "Total",
                count(*) FILTER (WHERE state='recorded')::int AS "Recorded",
                count(*) FILTER (WHERE state='locked')::int AS "Locked",
                count(*) FILTER (WHERE state='assigned')::int AS "Assigned",
                count(*) FILTER (WHERE state='available')::int AS "Available",
                count(*) FILTER (WHERE migrated)::int AS "Migrated"
            FROM pool GROUP BY domain
            """).ToDictionaryAsync(x => x.Domain, ct);

        var pending = await PendingFreeDomainScripts()
            .GroupBy(s => s.Domain).Select(g => new { Domain = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Domain, g => g.Count, ct);
        return domains.Select(d =>
        {
            var group = byDomain.GetValueOrDefault(d.Code);
            var waiting = pending.GetValueOrDefault(d.Code);
            return new DomainPoolDto(d.Code, d.Name, (group?.Total ?? 0) + waiting,
                group?.Available ?? 0, group?.Assigned ?? 0, group?.Recorded ?? 0, group?.Locked ?? 0,
                group?.Migrated ?? 0, waiting);
        }).ToList();
    }

    public async Task<PagedResult<FreeBatchScriptDto>> GetDomainPoolScriptsAsync(
        string domain, PageRequest request, CancellationToken ct = default)
    {
        var code = domain.Trim();
        var query = FreeDomainPoolQuery(code).Concat(PendingFreeDomainScripts().Where(s => s.Domain == code))
            .OrderBy(s => s.ScriptId);
        var total = await query.CountAsync(ct);
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new FreeBatchScriptDto(
                s.ScriptId, s.CsContent, s.ViContent, s.Domain, s.CreatedBy,
                s.ImportBatchId, s.ContributionTaskId, s.WaveId, s.CreatedAt,
                s.Status == ScriptStatus.Validated &&
                !s.Recordings.Any(r => r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview) &&
                !s.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
                !s.TaskScripts.Any(ts =>
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Reported || ts.Status == TaskScriptStatus.Skipped) &&
                    ts.Task.TaskType == TaskType.Recording &&
                    ts.Task.Status != WorkTaskStatus.Cancelled), s.Status == ScriptStatus.PendingValidation))
            .ToListAsync(ct);
        return new PagedResult<FreeBatchScriptDto>(items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<TaskPoolDto>> GetTaskPoolsAsync(
        long? callerId, bool isAdmin, CancellationToken ct = default)
    {
        var taskQuery = db.WorkTasks.AsNoTracking()
            .Where(t => t.TaskType == TaskType.Contribution);
        if (!isAdmin && callerId.HasValue)
            taskQuery = taskQuery.Where(t => t.AssignedManagerId == callerId.Value || t.CreatedBy == callerId.Value);

        var tasks = await taskQuery
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new { t.TaskId, t.Description, t.Domain, t.Status, t.CreatedAt })
            .ToListAsync(ct);

        if (tasks.Count == 0) return [];
        var taskIds = tasks.Select(t => t.TaskId).ToArray();

        var scriptRows = await db.Scripts.AsNoTracking()
            .Where(s => s.ContributionTaskId.HasValue && taskIds.Contains(s.ContributionTaskId.Value))
            .Select(s => new
            {
                TaskId = s.ContributionTaskId!.Value,
                s.Status,
                HasRecorded = s.Recordings.Any(r =>
                    r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview),
                HasReported = s.TaskScripts.Any(ts =>
                    ts.Status == TaskScriptStatus.Reported && ts.Task.Status != WorkTaskStatus.Cancelled)
                    || s.Proposals.Any(p => p.Status == ProposalStatus.Pending),
                HasActiveTask = s.TaskScripts.Any(ts =>
                    ts.Task.Status != WorkTaskStatus.Cancelled &&
                    ts.Task.TaskType == TaskType.Recording &&
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped))
            })
            .ToListAsync(ct);

        var byTask = scriptRows.ToLookup(r => r.TaskId);
        return tasks.Select(t =>
        {
            var group = byTask[t.TaskId].ToList();
            var (available, inTask, recorded, locked) = CountPoolStates(
                group, x => x.Status == ScriptStatus.Validated, x => x.HasRecorded, x => x.HasReported, x => x.HasActiveTask);
            return new TaskPoolDto(
                t.TaskId, t.Description, t.Domain, t.Status.ToString(), t.CreatedAt,
                group.Count, available, inTask, recorded, locked);
        }).ToList();
    }

    public async Task<PagedResult<FreeBatchScriptDto>> GetTaskPoolScriptsAsync(
        long taskId, PageRequest request, long? callerId = null, bool isAdmin = true, CancellationToken ct = default)
    {
        var taskQuery = db.WorkTasks.AsNoTracking()
            .Where(t => t.TaskId == taskId && t.TaskType == TaskType.Contribution);
        if (!isAdmin)
            taskQuery = taskQuery.Where(t => callerId.HasValue && (t.AssignedManagerId == callerId.Value || t.CreatedBy == callerId.Value));

        if (!await taskQuery.AnyAsync(ct))
            throw new NotFoundException("task_not_found", $"Không tìm thấy task đóng góp #{taskId}.");

        var query = db.Scripts.AsNoTracking()
            .Where(s => s.ContributionTaskId == taskId)
            .OrderBy(s => s.ScriptId);
        var total = await query.CountAsync(ct);
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var items = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new FreeBatchScriptDto(
                s.ScriptId, s.CsContent, s.ViContent, s.Domain, s.CreatedBy,
                s.ImportBatchId, s.ContributionTaskId, s.WaveId, s.CreatedAt,
                s.Status == ScriptStatus.Validated &&
                !s.Recordings.Any(r => r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview) &&
                !s.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
                !s.TaskScripts.Any(ts =>
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Reported || ts.Status == TaskScriptStatus.Skipped) &&
                    ts.Task.TaskType == TaskType.Recording &&
                    ts.Task.Status != WorkTaskStatus.Cancelled)))
            .ToListAsync(ct);
        return new PagedResult<FreeBatchScriptDto>(items, page, pageSize, total);
    }

    private static (int Available, int InTask, int Recorded, int Locked) CountPoolStates<T>(
        IReadOnlyList<T> items,
        Func<T, bool> isValidated,
        Func<T, bool> hasRecorded,
        Func<T, bool> hasReported,
        Func<T, bool> hasActiveTask)
    {
        int available = 0, inTask = 0, recorded = 0, locked = 0;
        foreach (var item in items)
        {
            if (hasRecorded(item)) recorded++;
            else if (!isValidated(item) || hasReported(item)) locked++;
            else if (hasActiveTask(item)) inTask++;
            else available++;
        }
        return (available, inTask, recorded, locked);
    }

    private sealed record PoolCounts(string Domain, int Total, int Recorded, int Locked,
        int Assigned, int Available, int Migrated);

    private IQueryable<Script> PendingFreeDomainScripts() => db.Scripts.AsNoTracking().Where(s =>
        s.Status == ScriptStatus.PendingValidation && s.ContributionTaskId == null &&
        s.WaveId == null && s.ImportBatchId == null);

    private IQueryable<Script> FreeDomainPoolQuery(string? domain)
    {
        var q = db.Scripts.AsNoTracking()
            .Where(s => s.Status == ScriptStatus.Validated && s.ContributionTaskId == null && s.WaveId == null)
            .Where(s => s.FreeBatchMemberships.Any() || s.ImportBatchId == null);
        if (!string.IsNullOrWhiteSpace(domain)) q = q.Where(s => s.Domain == domain);
        return q;
    }

    public async Task<FreeBatchDto> CreateAsync(
        CreateFreeBatchRequest request, long createdBy, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        var ids = request.ScriptIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (string.IsNullOrWhiteSpace(name) || ids.Length == 0 || ids.Length > 10_000)
            throw new UnprocessableException("free_batch_input_invalid", "Cần tên và ít nhất một mã câu hợp lệ.");

        await using var transaction = await db.BeginTransactionIfNeededAsync(ct);

        // The script-row locks serialize batch creation with task assignment and recording inserts.
        foreach (var id in ids)
        {
            var script = await db.Scripts.FromSqlInterpolated(
                    $"SELECT * FROM script WHERE script_id = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (script is null)
                throw new UnprocessableException("free_batch_scripts_unavailable", $"Câu {id} không tồn tại.");
        }

        var scripts = await db.Scripts.AsNoTracking()
            .Where(s => ids.Contains(s.ScriptId))
            .Where(s => s.Status == ScriptStatus.Validated)
            .Where(s => !s.Recordings.Any())
            .Where(s => !s.FreeBatchMemberships.Any())
            .Where(s => !s.Proposals.Any(p => p.Status == ProposalStatus.Pending))
            .Where(s => !s.TaskScripts.Any(ts =>
                (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped) &&
                ts.Task.TaskType == TaskType.Recording &&
                ts.Task.Status == WorkTaskStatus.InProgress))
            .ToListAsync(ct);

        if (scripts.Count != ids.Length ||
            scripts.Select(s => s.Domain).Distinct().Count() != 1 ||
            (!string.IsNullOrWhiteSpace(request.Domain) &&
             !scripts.All(s => s.Domain.Equals(request.Domain.Trim(), StringComparison.OrdinalIgnoreCase))))
            throw new UnprocessableException(
                "free_batch_scripts_unavailable",
                "Chỉ tạo Free Batch được từ các câu đã duyệt, chưa từng ghi âm, chưa thuộc Free Batch khác, chưa có đề xuất chờ và chưa thuộc task ghi âm đang chạy; các câu phải cùng chủ đề.");

        var now = clock.GetUtcNow();
        var batch = new FreeBatch { Name = name, CreatedBy = createdBy, CreatedAt = now };
        db.FreeBatches.Add(batch);
        foreach (var script in scripts)
        {
            batch.Scripts.Add(new FreeBatchScript
            {
                ScriptId = script.ScriptId,
                AddedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return await GetAsync(batch.FreeBatchId, ct);
    }

    public async Task<FreeBatchDto> MergeAsync(
        MergeFreeBatchesRequest request, long createdBy, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        var batchIds = request.BatchIds.Distinct().Order().ToArray();
        var waveIds = (request.WaveIds ?? []).Distinct().Order().ToArray();
        if (string.IsNullOrWhiteSpace(name) || batchIds.Length + waveIds.Length < 2 ||
            batchIds.Length > 100 || waveIds.Length > 100)
            throw new UnprocessableException("free_batch_merge_invalid", "Cần ít nhất hai nguồn hợp lệ.");

        await using var transaction = await db.BeginTransactionIfNeededAsync(ct);
        foreach (var id in batchIds)
        {
            if (await db.FreeBatches.FromSqlInterpolated(
                    $"SELECT * FROM free_batch WHERE free_batch_id = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct) is null)
                throw new NotFoundException("free_batch_not_found", $"Không tìm thấy Free Batch #{id}.");
        }

        foreach (var id in waveIds)
        {
            if (await db.Waves.FromSqlInterpolated(
                    $"SELECT * FROM wave WHERE wave_id = {id} FOR UPDATE")
                .SingleOrDefaultAsync(ct) is null)
                throw new NotFoundException("wave_not_found", $"Không tìm thấy Wave #{id}.");
        }

        var batches = await db.FreeBatches.AsNoTracking()
            .Include(b => b.Scripts).ThenInclude(x => x.Script)
            .Where(b => batchIds.Contains(b.FreeBatchId))
            .ToListAsync(ct);
        var waves = await db.Waves.AsNoTracking()
            .Where(w => waveIds.Contains(w.WaveId))
            .ToListAsync(ct);
        if (waves.Any(w => w.Status != WaveStatus.Completed))
            throw new UnprocessableException(
                "free_batch_merge_wave_not_completed", "Chỉ gộp được Wave đã hoàn thành.");

        var sourceDomains = batches.SelectMany(b => b.Scripts)
            .Select(x => x.Script.Domain)
            .Concat(waves.Select(w => w.Domain))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var domain = string.IsNullOrWhiteSpace(request.Domain) ? null : request.Domain.Trim();
        if (domain is null && sourceDomains.Length == 1)
            domain = sourceDomains[0];
        if (domain is null ||
            sourceDomains.Any(d => !d.Equals(domain, StringComparison.OrdinalIgnoreCase)))
            throw new UnprocessableException(
                "free_batch_merge_domain_mismatch", "Các nguồn phải cùng một chủ đề.");

        var waveScriptIds = await db.Scripts.AsNoTracking()
            .Where(s => waveIds.Contains(s.WaveId ?? 0) && s.Domain == domain)
            .Select(s => s.ScriptId)
            .ToListAsync(ct);
        var scriptIds = batches.SelectMany(b => b.Scripts)
            .Select(x => x.ScriptId)
            .Concat(waveScriptIds)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        foreach (var scriptId in scriptIds)
        {
            await db.Scripts.FromSqlInterpolated(
                    $"SELECT * FROM script WHERE script_id = {scriptId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
        }

        batches = await db.FreeBatches.AsNoTracking()
            .Include(b => b.Scripts).ThenInclude(x => x.Script)
            .ThenInclude(s => s.Recordings)
            .Include(b => b.Scripts).ThenInclude(x => x.Script).ThenInclude(s => s.Proposals)
            .Include(b => b.Scripts).ThenInclude(x => x.Script).ThenInclude(s => s.TaskScripts).ThenInclude(ts => ts.Task)
            .Where(b => batchIds.Contains(b.FreeBatchId))
            .ToListAsync(ct);

        var waveScripts = await db.Scripts.AsNoTracking()
            .Where(s => waveIds.Contains(s.WaveId ?? 0) && s.Domain == domain)
            .Include(s => s.Recordings)
            .Include(s => s.Proposals)
            .Include(s => s.TaskScripts).ThenInclude(ts => ts.Task)
            .Include(s => s.FreeBatchMemberships)
            .ToListAsync(ct);
        var available = batches.SelectMany(b => b.Scripts)
            .Select(x => x.Script)
            .Concat(waveScripts.Where(s =>
                s.FreeBatchMemberships.Count == 0 ||
                s.FreeBatchMemberships.Any(m => batchIds.Contains(m.FreeBatchId))))
            .DistinctBy(s => s.ScriptId)
            .Where(s => s.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase))
            .Where(IsAvailable)
            .ToList();
        if (available.Count == 0)
            throw new UnprocessableException(
                "free_batch_merge_empty", "Không có câu sẵn sàng cùng chủ đề để gộp.");

        var now = clock.GetUtcNow();
        var merged = new FreeBatch { Name = name, CreatedBy = createdBy, CreatedAt = now };
        db.FreeBatches.Add(merged);
        await db.SaveChangesAsync(ct);

        var mergedScriptIds = available.Select(s => s.ScriptId).ToArray();
        var memberships = await db.FreeBatchScripts
            .Where(x => mergedScriptIds.Contains(x.ScriptId))
            .ToListAsync(ct);
        db.FreeBatchScripts.RemoveRange(memberships);
        foreach (var script in available)
            db.FreeBatchScripts.Add(new FreeBatchScript
            {
                FreeBatchId = merged.FreeBatchId,
                ScriptId = script.ScriptId,
                AddedAt = now
            });

        db.FreeBatchSources.AddRange(
            batchIds.Select(id => new FreeBatchSource
                { FreeBatchId = merged.FreeBatchId, SourceFreeBatchId = id })
                .Concat(waveIds.Select(id => new FreeBatchSource
                    { FreeBatchId = merged.FreeBatchId, SourceWaveId = id })));

        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return await GetAsync(merged.FreeBatchId, ct);
    }


    private static bool IsAvailable(Script script) =>
        script.Status == ScriptStatus.Validated &&
        script.Recordings.Count == 0 &&
        !script.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
        !script.TaskScripts.Any(ts =>
            (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped) &&
            ts.Task.TaskType == TaskType.Recording &&
            ts.Task.Status == WorkTaskStatus.InProgress);
}
