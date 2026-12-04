using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.WorkTasks;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Implementations;

/// <summary>
/// Quản lý chiến dịch thu thập — task có thể độc lập (wave_id NULL) rồi gắn sau.
/// Các ràng buộc chỉ tiêu/ngày với task con (khi đang gắn) phần lớn do trigger của database chặn;
/// ở đây kiểm trước những trường hợp dễ gặp để trả thông báo rõ ràng thay vì lỗi thô từ database.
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
        WaveSearchRequest request, long? userId, RoleName? userRole, CancellationToken ct = default)
    {
        long? assignedTo = null;
        if (userRole == RoleName.TaskManager && userId.HasValue)
        {
            assignedTo = userId.Value;
        }

        var (items, total) = await waves.SearchAsync(
            request.Status, assignedTo, request.Page, request.PageSize,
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
                c.WaveId, c.WaveName, c.Domain, c.TargetQty, c.StartDate, c.EndDate, status, c.CreatedAt,
                p?.AllocatedTaskQty ?? 0, (int)(p?.TaskCount ?? 0), (int)(p?.CompletedTaskCount ?? 0), c.AssignedTo,
                c.BufferQty, c.ImportedQty,
                new WaveScriptCountsDto(counts.Available, counts.InTask, counts.Recorded, counts.Locked));
        }).ToList();

        return new PagedResult<WaveListItemDto>(mapped, request.Page, request.PageSize, total);
    }

    public async Task<WaveDto> GetAsync(
        long waveId, long? callerId = null, bool isAdmin = false, CancellationToken ct = default)
    {
        var wave = await waves.GetAsync(waveId, ct) ?? throw NotFound(waveId);
        EnsureWaveOwner(wave, callerId, isAdmin);

        var progress = (await waves.GetProgressAsync([waveId], ct)).FirstOrDefault();
        var status = WaveStateMachine.Evaluate(
            (int)(progress?.TaskCount ?? 0), (int)(progress?.CompletedTaskCount ?? 0));
        return ToDto(wave) with { Status = status };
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
        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;

        if (start > end)
        {
            throw new UnprocessableException(
                "wave_dates_invalid", "Ngày bắt đầu chiến dịch phải trước hoặc bằng ngày kết thúc.");
        }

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
            TargetQty = request.TargetQty!.Value,
            BufferQty = request.BufferQty ?? 0,
            StartDate = start,
            EndDate = end,
            // đợt mới tạo chưa có nhiệm vụ nào nên là Open. Sau đó trạng thái
            // đợt là hàm của các task, tự tính lại ở WaveRepository.RefreshStatusAsync.
            Status = WaveStatus.Open,
            CreatedBy = createdById,
            AssignedTo = request.AssignedToUserId,
            CreatedAt = clock.GetUtcNow()
        };

        waves.Add(wave);
        await waves.SaveChangesAsync(ct);
        await waves.AssignAvailableScriptsAsync(wave.WaveId, wave.Domain,
            wave.TargetQty + wave.BufferQty, ct);

        return ToDto(wave);
    }

    public async Task<WaveDto> MergeAsync(
        MergeWavesRequest request, long createdById, CancellationToken ct = default)
    {
        var waveIds = request.WaveIds.Distinct().Order().ToArray();
        var batchIds = request.BatchIds.Distinct().Order().ToArray();
        var freeBatchIds = request.FreeBatchIds.Distinct().Order().ToArray();
        if (waveIds.Length + batchIds.Length + freeBatchIds.Length < 2 ||
            waveIds.Length > 100 || batchIds.Length > 100 || freeBatchIds.Length > 100)
            throw new UnprocessableException("wave_merge_sources_invalid", "Chọn ít nhất hai nguồn Wave, batch nhập hoặc Free Batch để gộp.");

        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;
        if (start > end)
            throw new UnprocessableException("wave_dates_invalid", "Ngày bắt đầu chiến dịch phải trước hoặc bằng ngày kết thúc.");
        await RequireTaskManagerAsync(request.AssignedToUserId, ct);
        var domain = await domains.ResolveActiveAsync(request.Domain!, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var id in waveIds)
        {
            if (await db.Waves.FromSqlInterpolated($"SELECT * FROM wave WHERE wave_id = {id} FOR UPDATE")
                    .SingleOrDefaultAsync(ct) is null)
                throw new NotFoundException("wave_not_found", $"Không tìm thấy Wave #{id}.");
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

        var sourceWaves = await db.Waves.AsNoTracking().Where(w => waveIds.Contains(w.WaveId)).ToListAsync(ct);
        if (sourceWaves.Any(w => w.Status != WaveStatus.Completed))
            throw new UnprocessableException("wave_merge_source_not_completed", "Chỉ gộp được Wave đã hoàn thành.");
        if (sourceWaves.Any(w => !w.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase)))
            throw new UnprocessableException("wave_merge_domain_mismatch", "Các nguồn phải cùng chủ đề với Wave mới.");

        var freeBatchScripts = await db.FreeBatchScripts.AsNoTracking()
            .Where(x => freeBatchIds.Contains(x.FreeBatchId))
            .Select(x => new { x.FreeBatchId, x.ScriptId, x.Script.Domain })
            .ToListAsync(ct);
        if (freeBatchScripts.Any(s => !s.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase)))
            throw new UnprocessableException("wave_merge_domain_mismatch", "Các nguồn phải cùng chủ đề với Wave mới.");

        var candidateIds = await db.Database.SqlQuery<string>($"""
            SELECT s.script_id AS "Value" FROM script s
            WHERE s.import_batch_id = ANY({batchIds})
               OR s.wave_id = ANY({waveIds})
               OR EXISTS (
                   SELECT 1 FROM free_batch_script fbs
                   WHERE fbs.script_id = s.script_id AND fbs.free_batch_id = ANY({freeBatchIds})
               )
            FOR UPDATE
            """).ToListAsync(ct);
        var candidates = await db.Scripts
            .Where(s => candidateIds.Contains(s.ScriptId))
            .Include(s => s.Recordings)
            .Include(s => s.Proposals)
            .Include(s => s.TaskScripts).ThenInclude(ts => ts.Task)
            .Include(s => s.FreeBatchMemberships)
            .ToListAsync(ct);
        var selectedFreeBatchScripts = freeBatchScripts.Select(s => s.ScriptId).ToHashSet(StringComparer.Ordinal);
        var available = candidates.Where(s =>
            s.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) &&
            s.Status == ScriptStatus.Validated &&
            s.Recordings.Count == 0 &&
            !s.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
            s.FreeBatchMemberships.All(m => freeBatchIds.Contains(m.FreeBatchId)) &&
            (s.FreeBatchMemberships.Count == 0 || selectedFreeBatchScripts.Contains(s.ScriptId)) &&
            !s.TaskScripts.Any(ts =>
                ts.Status is TaskScriptStatus.Pending or TaskScriptStatus.Buffer or TaskScriptStatus.Reported &&
                ts.Task.Status != WorkTaskStatus.Cancelled))
            .ToList();

        var capacity = request.TargetQty!.Value + (request.BufferQty ?? 0);
        if (available.Count == 0 || available.Count > capacity)
            throw new UnprocessableException("wave_merge_capacity_invalid",
                $"Có {available.Count} câu sẵn sàng từ các nguồn; sức chứa Wave mới là {capacity}.");

        var wave = new Wave
        {
            WaveName = request.WaveName.Trim(),
            Domain = domain,
            TargetQty = request.TargetQty.Value,
            BufferQty = request.BufferQty ?? 0,
            StartDate = start,
            EndDate = end,
            Status = WaveStatus.Open,
            CreatedBy = createdById,
            AssignedTo = request.AssignedToUserId,
            CreatedAt = clock.GetUtcNow(),
            ImportedQty = available.Count(s => s.ImportBatchId.HasValue && batchIds.Contains(s.ImportBatchId.Value))
        };
        waves.Add(wave);
        await waves.SaveChangesAsync(ct);

        var movedScriptIds = available.Select(s => s.ScriptId).ToArray();
        var consumedFreeBatchMemberships = await db.FreeBatchScripts
            .Where(m => movedScriptIds.Contains(m.ScriptId))
            .ToListAsync(ct);
        db.FreeBatchScripts.RemoveRange(consumedFreeBatchMemberships);
        foreach (var script in available)
        {
            script.WaveId = wave.WaveId;
            script.UpdatedAt = wave.CreatedAt;
        }
        await waves.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToDto(wave);
    }

    public Task<WaveScriptFillResultDto> FillAvailableScriptsAsync(long waveId, CancellationToken ct = default) =>
        FillAvailableScriptsCoreAsync(waveId, [], true, ct);

    public Task<WaveScriptFillResultDto> FillAvailableScriptsFromFreeBatchesAsync(
        long waveId, FillWaveScriptsRequest request, CancellationToken ct = default) =>
        FillAvailableScriptsCoreAsync(waveId, request.FreeBatchIds, false, ct);

    private async Task<WaveScriptFillResultDto> FillAvailableScriptsCoreAsync(
        long waveId, IReadOnlyList<long> selectedFreeBatchIds, bool fillFromGeneralPool, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var wave = await waves.GetForUpdateAsync(waveId, ct) ?? throw NotFound(waveId);
        if (wave.Status == WaveStatus.Completed)
            throw new UnprocessableException("wave_completed", "Không thể thêm câu vào Wave đã hoàn thành.");

        var capacity = wave.TargetQty + wave.BufferQty;
        var current = await db.Scripts.CountAsync(s => s.WaveId == waveId, ct);
        var remaining = Math.Max(0, capacity - current);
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

        if (remaining > 0 && freeBatchIds.Length > 0)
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
                            ts.Status is TaskScriptStatus.Pending or TaskScriptStatus.Buffer or TaskScriptStatus.Reported &&
                            ts.Task.Status != WorkTaskStatus.Cancelled))
                    .OrderBy(s => s.CreatedAt).ThenBy(s => s.ScriptId)
                    .Take(remaining)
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
                remaining -= selected.Count;
            }
        }

        if (remaining > 0 && fillFromGeneralPool)
            added += await waves.AssignAvailableScriptsAsync(waveId, wave.Domain, remaining, ct);
        await transaction.CommitAsync(ct);
        return new WaveScriptFillResultDto(waveId, added, current + added, capacity);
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

        // UpdateWaveRequest không còn trường `status`. Trạng thái đợt là hàm
        // của các task bên trong nên không bấm tay được — sửa tên/chủ đề/ngày không được đổi nó,
        // và nó cũng không cần đổi vì những thay đổi đó không đụng tới task.

        if (request.StartDate.HasValue) wave.StartDate = request.StartDate.Value;
        if (request.EndDate.HasValue) wave.EndDate = request.EndDate.Value;

        if (wave.StartDate > wave.EndDate)
        {
            throw new UnprocessableException(
                "wave_dates_invalid", "Ngày bắt đầu chiến dịch phải trước hoặc bằng ngày kết thúc.");
        }

        if (request.TargetQty.HasValue)
        {
            // Không hạ chỉ tiêu xuống dưới phần đã chia cho các task — trigger của database cũng chặn,
            // nhưng kiểm ở đây để trả lỗi rõ ràng.
            var recordingAllocated = await waves.SumAllocatedAsync(waveId, TaskType.Recording, ct);
            var contributionAllocated = await waves.SumAllocatedAsync(waveId, TaskType.Contribution, ct);
            var allocated = Math.Max(recordingAllocated, contributionAllocated);

            if (request.TargetQty.Value < allocated)
            {
                throw new UnprocessableException(
                    "wave_target_below_allocated",
                    $"Chỉ tiêu {request.TargetQty.Value} nhỏ hơn {allocated} đã chia cho các task của chiến dịch.");
            }

            wave.TargetQty = request.TargetQty.Value;
        }

        await waves.SaveChangesAsync(ct);
        return ToDto(wave);
    }

    // Xoá chiến dịch — task con thành độc lập nhờ ON DELETE SET NULL
    public async Task DeleteAsync(
        long waveId, long? callerId, bool isAdmin, CancellationToken ct = default)
    {
        var wave = await waves.GetForUpdateAsync(waveId, ct) ?? throw NotFound(waveId);
        EnsureWaveOwner(wave, callerId, isAdmin);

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
        long waveId, bool autoFill, long callerId, bool isAdmin, CancellationToken ct = default)
        => tasks.GetOrCreateRecordingTaskAsync(waveId, autoFill, callerId, isAdmin, ct);

    private static void EnsureWaveOwner(Wave wave, long? callerId, bool isAdmin)
    {
        if (!callerId.HasValue || isAdmin) return;
        if (wave.AssignedTo == callerId.Value || wave.CreatedBy == callerId.Value) return;

        throw new ForbiddenException(
            "wave_not_owned",
            $"Chiến dịch #{wave.WaveId} không thuộc quyền quản lý của bạn.");
    }

    private static WaveDto ToDto(Wave c) =>
        new(c.WaveId, c.WaveName, c.Domain, c.TargetQty, c.StartDate, c.EndDate, c.Status, c.CreatedBy, c.AssignedTo, c.CreatedAt, c.BufferQty, c.ImportedQty);

    private static NotFoundException NotFound(long waveId) =>
        new("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");
}
