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
                        (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer) &&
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
                        (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer) &&
                        ts.Task.TaskType == TaskType.Recording &&
                        ts.Task.Status == WorkTaskStatus.InProgress)),
                InTaskCount = b.Scripts.Count(x =>
                    x.Script.TaskScripts.Any(ts =>
                        ts.Task.Status == WorkTaskStatus.InProgress &&
                        ts.Task.TaskType == TaskType.Recording &&
                        (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer))),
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
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer))));
        var availableCount = scripts.Count(s => s.IsAvailable);
        var lockedCount = scripts.Count - availableCount - recordedCount - inTaskCount;
        return new FreeBatchDto(batch.FreeBatchId, batch.Name,
            scripts.FirstOrDefault()?.Domain ?? string.Empty, batch.CreatedBy,
            batch.CreatedAt, scripts.Count, availableCount, scripts,
            inTaskCount, recordedCount, Math.Max(0, lockedCount));
    }

    public async Task<FreeBatchDto> CreateAsync(
        CreateFreeBatchRequest request, long createdBy, CancellationToken ct = default)
    {
        var name = request.Name.Trim();
        var ids = request.ScriptIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (string.IsNullOrWhiteSpace(name) || ids.Length == 0 || ids.Length > 10_000)
            throw new UnprocessableException("free_batch_input_invalid", "Cần tên và ít nhất một mã câu hợp lệ.");

        await using var transaction = await BeginTransactionIfNeededAsync(ct);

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
                (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer) &&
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
        var ids = request.BatchIds.Distinct().ToList();
        if (string.IsNullOrWhiteSpace(name) || ids.Count < 2)
            throw new UnprocessableException("free_batch_merge_invalid", "Cần ít nhất hai lô hợp lệ.");

        await using var transaction = await BeginTransactionIfNeededAsync(ct);
        var batches = await db.FreeBatches
            .AsNoTracking()
            .Include(b => b.Scripts).ThenInclude(x => x.Script)
            .ThenInclude(s => s.Recordings)
            .Include(b => b.Scripts).ThenInclude(x => x.Script).ThenInclude(s => s.Proposals)
            .Include(b => b.Scripts).ThenInclude(x => x.Script).ThenInclude(s => s.TaskScripts).ThenInclude(ts => ts.Task)
            .Where(b => ids.Contains(b.FreeBatchId))
            .ToListAsync(ct);
        if (batches.Count != ids.Count)
            throw new NotFoundException("free_batch_not_found", "Có lô câu không tồn tại.");

        var scriptIds = batches.SelectMany(b => b.Scripts)
            .Select(x => x.ScriptId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        foreach (var scriptId in scriptIds)
        {
            await db.Scripts.FromSqlInterpolated(
                    $"SELECT * FROM script WHERE script_id = {scriptId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
        }

        batches = await db.FreeBatches
            .AsNoTracking()
            .Include(b => b.Scripts).ThenInclude(x => x.Script)
            .ThenInclude(s => s.Recordings)
            .Include(b => b.Scripts).ThenInclude(x => x.Script).ThenInclude(s => s.Proposals)
            .Include(b => b.Scripts).ThenInclude(x => x.Script).ThenInclude(s => s.TaskScripts).ThenInclude(ts => ts.Task)
            .Where(b => ids.Contains(b.FreeBatchId))
            .ToListAsync(ct);

        var domains = batches.SelectMany(b => b.Scripts).Select(x => x.Script.Domain).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (domains.Count != 1)
            throw new UnprocessableException("free_batch_merge_domain_mismatch", "Chỉ gộp được các lô cùng chủ đề.");
        if (!string.IsNullOrWhiteSpace(request.Domain) &&
            !domains[0].Equals(request.Domain.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new UnprocessableException("free_batch_merge_domain_mismatch", "Chủ đề gộp không khớp các lô nguồn.");

        var available = batches.SelectMany(b => b.Scripts)
            .Select(x => x.Script)
            .DistinctBy(s => s.ScriptId)
            .Where(IsAvailable)
            .ToList();
        if (available.Count == 0)
            throw new UnprocessableException("free_batch_merge_empty", "Không có câu sẵn sàng để gộp.");

        var now = clock.GetUtcNow();
        var merged = new FreeBatch { Name = name, CreatedBy = createdBy, CreatedAt = now };
        db.FreeBatches.Add(merged);
        await db.SaveChangesAsync(ct);

        var memberships = await db.FreeBatchScripts
            .Where(x => available.Select(s => s.ScriptId).Contains(x.ScriptId))
            .ToListAsync(ct);
        db.FreeBatchScripts.RemoveRange(memberships);
        foreach (var script in available)
            db.FreeBatchScripts.Add(new FreeBatchScript
            {
                FreeBatchId = merged.FreeBatchId,
                ScriptId = script.ScriptId,
                AddedAt = now
            });

        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return await GetAsync(merged.FreeBatchId, ct);
    }

    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginTransactionIfNeededAsync(
        CancellationToken ct)
    {
        try
        {
            return await db.Database.BeginTransactionAsync(ct);
        }
        catch (InvalidOperationException ex)
            when (ex.Message.Contains("already in a transaction", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
    }

    private static bool IsAvailable(Script script) =>
        script.Status == ScriptStatus.Validated &&
        script.Recordings.Count == 0 &&
        !script.Proposals.Any(p => p.Status == ProposalStatus.Pending) &&
        !script.TaskScripts.Any(ts =>
            (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer) &&
            ts.Task.TaskType == TaskType.Recording &&
            ts.Task.Status == WorkTaskStatus.InProgress);
}
