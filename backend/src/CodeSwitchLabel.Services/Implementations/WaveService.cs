using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.WorkTasks;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CodeSwitchLabel.Services.Implementations;

/// <summary>
/// Quản lý chiến dịch thu thập — task có thể độc lập (wave_id NULL) rồi gắn sau.
/// Chỉ tiêu thuộc từng task; Wave chỉ nhóm task theo chủ đề và người phụ trách.
/// </summary>
public class WaveService(
    CodeSwitchLabelDbContext db,
    IWaveRepository waves,
    IScriptRepository scripts,
    ITaskService tasks,
    IDomainService domains,
    TimeProvider clock) : IWaveService
{
    public async Task<AvailableScriptsDto> GetAvailableScriptsAsync(string domain, CancellationToken ct = default)
    {
        var topics = await domains.ListAsync(includeInactive: true, ct);
        var topic = topics.FirstOrDefault(d => d.Code == domain)
            ?? throw new NotFoundException("domain_not_found", $"Không tìm thấy chủ đề {domain}.");
        var (total, recorded) = await waves.GetAvailableScriptsAsync(domain, ct);
        return new AvailableScriptsDto(domain, topic.Name, total, recorded, total - recorded);
    }

    public async Task<AvailableScriptCountDto> GetAvailableScriptCountAsync(
        string domain, CancellationToken ct = default)
    {
        var topics = await domains.ListAsync(includeInactive: true, ct);
        if (!topics.Any(d => d.Code == domain))
            throw new NotFoundException("domain_not_found", $"Không tìm thấy chủ đề {domain}.");

        return new AvailableScriptCountDto(domain, await waves.CountAvailableScriptsAsync(domain, ct));
    }

    public async Task<PagedResult<WaveListItemDto>> SearchAsync(
        WaveSearchRequest request, CancellationToken ct = default)
    {
        var (items, total) = await waves.SearchAsync(
            request.Status, null, request.Page, request.PageSize,
            request.ToSort<WaveSortField>(), ct);

        var ids = items.Select(c => c.WaveId).ToList();
        var progress = (await waves.GetProgressAsync(ids, ct))
            .ToDictionary(p => p.WaveId);
        var inventory = await scripts.GetWaveInventoryAsync(ids, ct);

        var mapped = items.Select(c =>
        {
            progress.TryGetValue(c.WaveId, out var p);
            var status = WaveStateMachine.Evaluate(
                (int)(p?.TaskCount ?? 0), (int)(p?.CompletedTaskCount ?? 0));
            inventory.TryGetValue(c.WaveId, out var counts);

            // Truyền c.Domain sang WaveListItemDto
            return new WaveListItemDto(
                c.WaveId, c.WaveName, c.Domain, c.TargetQty, status, c.CreatedAt,
                p?.AllocatedTaskQty ?? 0, (int)(p?.TaskCount ?? 0), (int)(p?.CompletedTaskCount ?? 0), c.AssignedTo,
                c.BufferQty, c.ImportedQty,
                new WaveScriptCountsDto(counts.Available, counts.InTask, counts.Recorded, counts.Locked),
                c.MergedIntoWaveId, counts.Available + counts.InTask + counts.Recorded + counts.Locked);
        }).ToList();

        return new PagedResult<WaveListItemDto>(mapped, request.Page, request.PageSize, total);
    }

    public async Task EnsureOwnedAsync(long[] waveIds, long callerId, CancellationToken ct)
    {
        var selected = await db.Waves.AsNoTracking().Where(w => waveIds.Contains(w.WaveId))
            .ToDictionaryAsync(w => w.WaveId, ct);
        foreach (var id in waveIds)
            EnsureWaveOwner(selected.GetValueOrDefault(id) ?? throw NotFound(id), callerId, false);
    }

    public async Task<WaveDto> GetAsync(
        long waveId, long? callerId = null, bool isAdmin = false, CancellationToken ct = default)
    {
        var wave = await waves.GetAsync(waveId, ct) ?? throw NotFound(waveId);
        EnsureWaveOwner(wave, callerId, isAdmin);

        var progress = (await waves.GetProgressAsync([waveId], ct)).FirstOrDefault();
        var status = WaveStateMachine.Evaluate(
            (int)(progress?.TaskCount ?? 0), (int)(progress?.CompletedTaskCount ?? 0));
        var inventory = await scripts.GetWaveInventoryAsync([waveId], ct);
        inventory.TryGetValue(waveId, out var counts);
        return ToDto(wave) with
        {
            Status = status,
            Counts = new WaveScriptCountsDto(counts.Available, counts.InTask, counts.Recorded, counts.Locked)
        };
    }

    public async Task<WaveDashboardDto> GetDashboardAsync(
        long waveId, long? callerId = null, bool isAdmin = false, CancellationToken ct = default)
    {
        var wave = await waves.GetAsync(waveId, ct) ?? throw NotFound(waveId);
        EnsureWaveOwner(wave, callerId, isAdmin);

        var row = await waves.GetDashboardAsync(waveId, ct) ?? throw NotFound(waveId);
        var currentYear = clock.GetUtcNow().Year;

        return new WaveDashboardDto(
            row.WaveId, row.WaveName, row.Domain, row.DomainName,
            row.Speakers.Count,
            [.. row.Speakers.Select(s => new WaveSpeakerBriefDto(
                s.UserId, s.FullName, s.Gender, s.Region, s.BirthYear))],
            row.SentencePairs,
            row.ApprovedPairs,
            Math.Round((double)row.AudioSeconds / 3600, 2),
            row.Speakers.GroupBy(s => s.Gender?.ToString() ?? "Chưa cập nhật")
                .ToDictionary(g => g.Key, g => g.Count()),
            row.Speakers.GroupBy(s => s.Region?.ToString() ?? "Chưa cập nhật")
                .ToDictionary(g => g.Key, g => g.Count()),
            row.Speakers.GroupBy(s => AgeGroup(s.BirthYear, currentYear))
                .ToDictionary(g => g.Key, g => g.Count()));
    }

    private static string AgeGroup(short? birthYear, int currentYear)
    {
        if (birthYear is null) return "Chưa cập nhật";

        var age = currentYear - birthYear.Value;
        return age switch
        {
            < 18 => "Dưới 18",
            < 25 => "18-24",
            < 35 => "25-34",
            < 45 => "35-44",
            < 55 => "45-54",
            _ => "55+"
        };
    }
    public async Task<WaveDto> CreateAsync(
        CreateWaveRequest request, long createdById, CancellationToken ct = default)
    {
        // Giao ngay lúc tạo nếu Admin chọn người. Trước đây chỗ này tự gán đợt cho chính người
        // tạo khi người đó không phải Admin — nay chỉ Admin tạo được đợt nên nhánh đó không còn
        // nghĩa, và "tạo nhiệm vụ CHO manager" phải là một hành động chứ không phải hai.
        await RequireTaskManagerAsync(request.AssignedToUserId, ct);

        var wave = new Wave
        {
            WaveName = request.WaveName.Trim(),
            Domain = request.Domain is null
                ? throw new UnprocessableException("domain_required", "Phải chọn chủ đề (domain) cho chiến dịch.")
                : await domains.ResolveActiveAsync(request.Domain, ct),
            TargetQty = 0,
            BufferQty = request.BufferQty ?? 0,
            // đợt mới tạo chưa có nhiệm vụ nào nên là Open. Sau đó trạng thái
            // đợt là hàm của các task, tự tính lại ở WaveRepository.RefreshStatusAsync.
            Status = WaveStatus.Open,
            CreatedBy = createdById,
            AssignedTo = request.AssignedToUserId,
            CreatedAt = clock.GetUtcNow()
        };

        waves.Add(wave);
        await waves.SaveChangesAsync(ct);

        return ToDto(wave);
    }

    public async Task<WaveDto> CreateFromDomainPoolAsync(
        CreateWaveFromDomainPoolRequest request, long createdById, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var wave = await CreateAsync(request, createdById, ct);
        var movedCount = await MoveDomainPoolScriptsAsync(wave.WaveId, wave.Domain, request.Count, ct);
        if (movedCount == 0 || (request.Count.HasValue && movedCount < request.Count.Value))
            throw new UnprocessableException("domain_pool_insufficient_scripts",
                $"Kho tự do hiện chỉ còn {movedCount} câu sẵn sàng. Vui lòng tải lại kho.");

        await transaction.CommitAsync(ct);
        return wave;
    }

    private async Task<int> MoveDomainPoolScriptsAsync(
        long waveId, string domain, int? count, CancellationToken ct, bool requireAll = false)
    {
        var lockMode = requireAll ? "NOWAIT" : "SKIP LOCKED";
        var sql = $"""
            WITH candidates AS (
                SELECT s.script_id FROM script s
                WHERE s.status = 'validated' AND s.domain = @domain
                  AND s.wave_id IS NULL AND s.contribution_task_id IS NULL
                  AND (s.import_batch_id IS NULL OR EXISTS (
                      SELECT 1 FROM free_batch_script f WHERE f.script_id = s.script_id))
                  AND NOT EXISTS (SELECT 1 FROM script_proposal p WHERE p.script_id = s.script_id AND p.status = 'pending')
                  AND NOT EXISTS (SELECT 1 FROM recording r WHERE r.script_id = s.script_id AND r.status IN ('pending_review', 'approved'))
                  AND NOT EXISTS (
                      SELECT 1 FROM task_script ts JOIN task t ON t.task_id = ts.task_id
                      WHERE ts.script_id = s.script_id AND t.task_type = 'recording' AND t.status <> 'cancelled'
                        AND ts.status IN ('pending', 'buffer', 'reported', 'skipped'))
                ORDER BY s.created_at, s.script_id
                LIMIT @count
                FOR UPDATE OF s {lockMode}
            )
            UPDATE script s SET wave_id = @waveId, updated_at = now()
            FROM candidates c WHERE s.script_id = c.script_id
            RETURNING s.script_id AS "Value"
            """;
        var moved = await db.Database.SqlQueryRaw<string>(sql,
            new NpgsqlParameter("domain", domain),
            new NpgsqlParameter("count", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)count ?? DBNull.Value },
            new NpgsqlParameter("waveId", waveId)).ToListAsync(ct);
        await db.FreeBatchScripts.Where(s => moved.Contains(s.ScriptId)).ExecuteDeleteAsync(ct);
        return moved.Count;
    }

    public async Task<WaveDto> MergeAsync(
        MergeWavesRequest request, long createdById, CancellationToken ct = default, bool isAdmin = true)
    {
        var waveIds = request.WaveIds.Distinct().Order().ToArray();
        var batchIds = request.BatchIds.Distinct().Order().ToArray();
        var freeBatchIds = request.FreeBatchIds.Distinct().Order().ToArray();
        if (!isAdmin && (batchIds.Length > 0 || freeBatchIds.Length > 0 || request.AssignedToUserId.HasValue))
            throw new ForbiddenException("wave_merge_forbidden", "Bạn có thể gộp các đợt do mình phụ trách và kho tự do cùng chủ đề.");
        var sourceCount = waveIds.Length + batchIds.Length + freeBatchIds.Length + (request.IncludeDomainPool ? 1 : 0);
        if (sourceCount < 2 ||
            waveIds.Length > 100 || batchIds.Length > 100 || freeBatchIds.Length > 100)
            throw new UnprocessableException("wave_merge_sources_invalid", "Chọn ít nhất hai nguồn để gộp.");

        var domain = await domains.ResolveActiveAsync(request.Domain!, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Lock in the same order for every merge and keep the rows for validation.
        var sourceWaves = await db.Waves.FromSqlInterpolated($"""
            SELECT * FROM wave WHERE wave_id = ANY({waveIds}) ORDER BY wave_id FOR UPDATE
            """).ToListAsync(ct);
        if (sourceWaves.Count != waveIds.Length)
        {
            var missing = waveIds.Except(sourceWaves.Select(w => w.WaveId)).First();
            throw new NotFoundException("wave_not_found", $"Không tìm thấy Wave #{missing}.");
        }
        foreach (var id in batchIds)
        {
            if (await db.ImportBatches.FromSqlInterpolated($"SELECT * FROM import_batch WHERE batch_id = {id} FOR UPDATE")
                    .SingleOrDefaultAsync(ct) is null)
                throw new NotFoundException("batch_not_found", $"Không tìm thấy batch nhập #{id}.");
        }
        foreach (var id in freeBatchIds)
        {
            if (await db.FreeBatches.FromSqlInterpolated($"SELECT * FROM free_batch WHERE free_batch_id = {id} FOR UPDATE")
                    .SingleOrDefaultAsync(ct) is null)
                throw new NotFoundException("free_batch_not_found", $"Không tìm thấy Free Batch #{id}.");
        }

        if (!isAdmin && sourceWaves.Any(w => w.AssignedTo != createdById))
            throw new ForbiddenException("wave_merge_forbidden", "Bạn chỉ được gộp các đợt do mình phụ trách.");
        var mergedSource = sourceWaves.FirstOrDefault(w => w.MergedIntoWaveId.HasValue);
        if (mergedSource is not null)
            throw new ConflictException("wave_already_merged",
                $"Đợt #{mergedSource.WaveId} đã được gộp vào đợt #{mergedSource.MergedIntoWaveId}.");
        if (sourceWaves.Any(w => !w.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase)))
            throw new UnprocessableException("wave_merge_domain_mismatch", "Các nguồn phải cùng chủ đề với Wave mới.");

        List<WorkTask> sourceTasks;
        try
        {
            // Task edits can hold a task lock while waiting to refresh the wave.
            sourceTasks = await db.WorkTasks.FromSqlInterpolated($"""
                SELECT * FROM task WHERE wave_id = ANY({waveIds}) ORDER BY task_id FOR UPDATE NOWAIT
                """).ToListAsync(ct);
        }
        catch (Exception ex) when (ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable })
        {
            throw new ConflictException("wave_merge_tasks_busy",
                "Có nhiệm vụ đang được cập nhật. Vui lòng thử gộp đợt lại sau.");
        }
        var sourceManagerIds = sourceWaves
            .Where(w => w.AssignedTo.HasValue)
            .Select(w => w.AssignedTo!.Value)
            .Distinct()
            .ToArray();
        var assignedTo = isAdmin ? request.AssignedToUserId : createdById;
        if (!assignedTo.HasValue && sourceManagerIds.Length == 1 &&
            sourceWaves.All(w => w.AssignedTo == sourceManagerIds[0]))
            assignedTo = sourceManagerIds[0];
        if (!assignedTo.HasValue &&
            (sourceManagerIds.Length > 1 || (sourceTasks.Count > 0 && sourceWaves.Any(w => !w.AssignedTo.HasValue))))
            throw new UnprocessableException(
                "wave_merge_manager_required",
                "Chọn Task Manager nhận đợt mới khi các đợt nguồn có người quản lý khác nhau.");
        await RequireTaskManagerAsync(assignedTo, ct);

        var batchDomains = batchIds.Length == 0 ? [] : await db.Scripts.AsNoTracking()
            .Where(s => s.ImportBatchId.HasValue && batchIds.Contains(s.ImportBatchId.Value))
            .Select(s => s.Domain)
            .Distinct()
            .ToListAsync(ct);
        if (batchDomains.Any(sourceDomain => !sourceDomain.Equals(domain, StringComparison.OrdinalIgnoreCase)))
            throw new UnprocessableException("wave_merge_domain_mismatch", "Các nguồn phải cùng chủ đề với Wave mới.");

        var freeBatchScripts = freeBatchIds.Length == 0 ? [] : await db.FreeBatchScripts.AsNoTracking()
            .Where(x => freeBatchIds.Contains(x.FreeBatchId))
            .Select(x => new { x.FreeBatchId, x.ScriptId, x.Script.Domain })
            .ToListAsync(ct);
        if (freeBatchScripts.Any(s => !s.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase)))
            throw new UnprocessableException("wave_merge_domain_mismatch", "Các nguồn phải cùng chủ đề với Wave mới.");

        var candidateIds = batchIds.Length == 0 && freeBatchIds.Length == 0
            ? await db.Database.SqlQuery<string>($"""
                SELECT script_id AS "Value" FROM script WHERE wave_id = ANY({waveIds})
                ORDER BY script_id FOR UPDATE
                """).ToListAsync(ct)
            : await db.Database.SqlQuery<string>($"""
            SELECT s.script_id AS "Value" FROM script s
            WHERE s.import_batch_id = ANY({batchIds})
               OR s.wave_id = ANY({waveIds})
               OR EXISTS (
                   SELECT 1 FROM free_batch_script fbs
                   WHERE fbs.script_id = s.script_id AND fbs.free_batch_id = ANY({freeBatchIds})
               )
            ORDER BY s.script_id FOR UPDATE
            """).ToListAsync(ct);
        var candidates = await db.Scripts
            .Where(s => candidateIds.Contains(s.ScriptId) && s.Status == ScriptStatus.Validated &&
                !s.Recordings.Any() && !s.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
                !s.TaskScripts.Any(ts =>
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer ||
                     ts.Status == TaskScriptStatus.Reported || ts.Status == TaskScriptStatus.Skipped) &&
                    ts.Task.Status != WorkTaskStatus.Cancelled))
            .Include(s => s.FreeBatchMemberships)
            .ToListAsync(ct);
        var selectedFreeBatchScripts = freeBatchScripts.Select(s => s.ScriptId).ToHashSet(StringComparer.Ordinal);
        var available = candidates.Where(s =>
            s.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) &&
            s.FreeBatchMemberships.All(m => freeBatchIds.Contains(m.FreeBatchId)) &&
            (s.FreeBatchMemberships.Count == 0 || selectedFreeBatchScripts.Contains(s.ScriptId)))
            .ToList();

        var wave = new Wave
        {
            WaveName = request.WaveName.Trim(),
            Domain = domain,
            TargetQty = 0,
            BufferQty = request.BufferQty ?? 0,
            Status = WaveStatus.Open,
            CreatedBy = createdById,
            AssignedTo = assignedTo,
            CreatedAt = clock.GetUtcNow(),
            ImportedQty = available.Count(s => s.ImportBatchId.HasValue && batchIds.Contains(s.ImportBatchId.Value))
        };
        waves.Add(wave);
        await waves.SaveChangesAsync(ct);

        foreach (var source in sourceWaves)
            source.MergedIntoWaveId = wave.WaveId;
        foreach (var task in sourceTasks)
            task.WaveId = wave.WaveId;

        db.FreeBatchScripts.RemoveRange(available.SelectMany(s => s.FreeBatchMemberships).ToArray());
        foreach (var script in available)
        {
            script.WaveId = wave.WaveId;
            script.UpdatedAt = wave.CreatedAt;
        }
        db.AuditUserId = createdById;
        await waves.SaveChangesAsync(ct);
        if (request.IncludeDomainPool)
        {
            try
            {
                await MoveDomainPoolScriptsAsync(wave.WaveId, wave.Domain, count: null, ct, requireAll: true);
            }
            catch (Exception ex) when (ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable })
            {
                throw new ConflictException("wave_merge_domain_pool_busy",
                    "Có câu trong kho tự do đang được cập nhật. Vui lòng thử gộp đợt lại sau.");
            }
        }
        foreach (var sourceWave in sourceWaves)
            await waves.RefreshStatusAsync(sourceWave.WaveId, ct);
        await waves.RefreshStatusAsync(wave.WaveId, ct);
        await transaction.CommitAsync(ct);
        return ToDto(wave);
    }

    public Task<WaveScriptFillResultDto> FillAvailableScriptsAsync(long waveId, CancellationToken ct = default, int? count = null) =>
        FillAvailableScriptsCoreAsync(waveId, [], true, count, ct);

    public Task<WaveScriptFillResultDto> FillAvailableScriptsFromFreeBatchesAsync(
        long waveId, FillWaveScriptsRequest request, CancellationToken ct = default) =>
        FillAvailableScriptsCoreAsync(waveId, request.FreeBatchIds, false, null, ct);

    private async Task<WaveScriptFillResultDto> FillAvailableScriptsCoreAsync(
        long waveId, IReadOnlyList<long> selectedFreeBatchIds, bool fillFromGeneralPool, int? count, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var wave = await waves.GetForUpdateAsync(waveId, ct) ?? throw NotFound(waveId);
        if (wave.Status == WaveStatus.Completed)
            throw new UnprocessableException("wave_completed", "Không thể thêm câu vào Wave đã hoàn thành.");

        var current = await db.Scripts.CountAsync(s => s.WaveId == waveId, ct);
        var added = 0;
        var freeBatchIds = selectedFreeBatchIds.Distinct().Order().ToArray();
        if (freeBatchIds.Length > 100)
            throw new UnprocessableException("free_batch_selection_invalid", "Chọn tối đa 100 Free Batch.");

        foreach (var id in freeBatchIds)
        {
            if (await db.FreeBatches.FromSqlInterpolated($"SELECT * FROM free_batch WHERE free_batch_id = {id} FOR UPDATE")
                    .SingleOrDefaultAsync(ct) is null)
                throw new NotFoundException("free_batch_not_found", $"Không tìm thấy Free Batch #{id}.");
        }

        if (freeBatchIds.Length > 0)
        {
            var freeScripts = await db.FreeBatchScripts
                .Where(m => freeBatchIds.Contains(m.FreeBatchId) && m.Script.Domain == wave.Domain)
                .Select(m => m.ScriptId)
                .Distinct()
                .ToListAsync(ct);
            if (freeScripts.Count > 0)
            {
                await db.Database.SqlQuery<string>($"""
                    SELECT script_id AS "Value" FROM script
                    WHERE script_id = ANY({freeScripts.ToArray()})
                    FOR UPDATE
                    """).ToListAsync(ct);
                var scriptsFromFreeBatches = await db.Scripts
                    .Where(s => freeScripts.Contains(s.ScriptId))
                    .Include(s => s.Recordings)
                    .Include(s => s.Proposals)
                    .Include(s => s.TaskScripts).ThenInclude(ts => ts.Task)
                    .ToListAsync(ct);
                var selected = scriptsFromFreeBatches
                    .Where(s => s.Status == ScriptStatus.Validated && s.Recordings.Count == 0 &&
                        !s.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
                        !s.TaskScripts.Any(ts =>
                            ts.Status is TaskScriptStatus.Pending or TaskScriptStatus.Buffer or TaskScriptStatus.Reported or TaskScriptStatus.Skipped &&
                            ts.Task.Status != WorkTaskStatus.Cancelled))
                    .OrderBy(s => s.CreatedAt).ThenBy(s => s.ScriptId)
                    .ToList();
                var selectedIds = selected.Select(s => s.ScriptId).ToArray();
                var memberships = await db.FreeBatchScripts.Where(m => selectedIds.Contains(m.ScriptId)).ToListAsync(ct);
                db.FreeBatchScripts.RemoveRange(memberships);
                foreach (var script in selected)
                {
                    script.WaveId = waveId;
                    script.UpdatedAt = clock.GetUtcNow();
                }
                await waves.SaveChangesAsync(ct);
                added += selected.Count;
            }
        }

        if (fillFromGeneralPool)
            added += await waves.AssignAvailableScriptsAsync(
                waveId, wave.Domain,
                count ?? await waves.CountAvailableScriptsAsync(wave.Domain, ct), ct);
        await transaction.CommitAsync(ct);
        return new WaveScriptFillResultDto(waveId, added, current + added, current + added);
    }

    /// <summary>
    /// Đợt chỉ giao được cho người giữ vai Task Manager.
    ///
    /// <para>
    /// Dùng chung cho lúc tạo và lúc giao lại, để hai đường không thể lệch luật: giao được một
    /// Speaker ở đường này mà không giao được ở đường kia là lỗ hổng phân quyền.
    /// </para>
    /// </summary>
    private async Task RequireTaskManagerAsync(long? userId, CancellationToken ct)
    {
        if (userId is not { } id) return;

        if (!await waves.IsTaskManagerAsync(id, ct))
        {
            throw new UnprocessableException(
                "assigned_to_invalid_role",
                "Chỉ giao được chiến dịch cho Task Manager. Người bạn chọn đang giữ vai khác.");
        }
    }

    // Kiểm tra quyền sở hữu khi sửa đợt (TaskManager chỉ sửa đợt của mình)
    public async Task<WaveDto> UpdateAsync(
        long waveId, UpdateWaveRequest request, long? callerId, bool isAdmin, CancellationToken ct = default)
    {
        var wave = await waves.GetForUpdateAsync(waveId, ct) ?? throw NotFound(waveId);
        EnsureWaveOwner(wave, callerId, isAdmin);

        if (request.WaveName is not null) wave.WaveName = request.WaveName.Trim();
        if (request.Domain is not null)
        {
            // Chủ đề hiện tại của đợt có thể đã bị Admin xóa mềm — vẫn cho giữ nguyên nó
            // khi sửa, nhưng không cho đổi sang một chủ đề đã xóa khác.
            wave.Domain = await domains.ResolveActiveAsync(
                request.Domain, ct, allowInactiveCodes: [wave.Domain]);
        }

        // Wave status is derived from its tasks and does not change when its metadata is edited.

        await waves.SaveChangesAsync(ct);
        return ToDto(wave);
    }

    // Xoá chiến dịch — task con thành độc lập nhờ ON DELETE SET NULL
    public async Task DeleteAsync(
        long waveId, long? callerId, bool isAdmin, CancellationToken ct = default)
    {
        var wave = await waves.GetForUpdateAsync(waveId, ct) ?? throw NotFound(waveId);
        EnsureWaveOwner(wave, callerId, isAdmin);
        if (await db.WorkTasks.AnyAsync(t => t.WaveId == waveId && t.WarehouseWaveOnly &&
            t.Status == WorkTaskStatus.InProgress, ct))
            throw new UnprocessableException("wave_has_recording_tasks", "Đợt đang có nhiệm vụ ghi âm sử dụng kho câu này.");

        waves.Remove(wave);
        await waves.SaveChangesAsync(ct);
    }

    public async Task<WaveDto> AssignAsync(
        long waveId, long? assignedToUserId, CancellationToken ct = default)
    {
        var wave = await waves.GetForUpdateAsync(waveId, ct) ?? throw NotFound(waveId);

        await RequireTaskManagerAsync(assignedToUserId, ct);

        wave.AssignedTo = assignedToUserId;

        await waves.SaveChangesAsync(ct);
        return ToDto(wave);
    }

    /// <summary>Xoá vĩnh viễn task khỏi chiến dịch. Giữ lại bản ghi thu âm và lượt duyệt.</summary>
    public Task DeleteTaskAsync(
        long waveId, long taskId, long? callerId, bool isAdmin, CancellationToken ct = default)
        => tasks.DeleteFromWaveAsync(waveId, taskId, ct, callerId, isAdmin);

    /// <summary>Task thu âm duy nhất của chiến dịch, tạo nếu chưa có.</summary>
    public Task<TaskDetailDto> GetOrCreateRecordingTaskAsync(
        long waveId, CreateRecordingTaskRequest request, bool autoFill, long callerId, bool isAdmin,
        CancellationToken ct = default)
        => tasks.GetOrCreateRecordingTaskAsync(waveId, request, autoFill, callerId, isAdmin, ct);

    private static void EnsureWaveOwner(Wave wave, long? callerId, bool isAdmin)
    {
        if (!callerId.HasValue || isAdmin) return;
        if (wave.AssignedTo == callerId.Value || wave.CreatedBy == callerId.Value) return;

        throw new ForbiddenException(
            "wave_not_owned",
            $"Chiến dịch #{wave.WaveId} không thuộc quyền quản lý của bạn.");
    }

    private static WaveDto ToDto(Wave c) =>
        new(c.WaveId, c.WaveName, c.Domain, c.TargetQty, c.Status, c.CreatedBy, c.AssignedTo, c.CreatedAt, c.BufferQty, c.ImportedQty, c.MergedIntoWaveId);

    private static NotFoundException NotFound(long waveId) =>
        new("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");
}
