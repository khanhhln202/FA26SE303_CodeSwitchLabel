using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Implementations;

internal static class ScriptMapper
{
    public static ScriptListItemDto ToListItem(this Script s) =>
        new(s.ScriptId, s.CsContent, ScriptPairRules.SafeStrip(s.CsContent),
            s.ViContent, ScriptPairRules.SafeStrip(s.ViContent),
            s.Status, s.Domain, s.WordCount, s.EnWordCount, s.CreatedAt,
            s.ImportBatchId, s.ImportBatch?.BatchName, s.WaveId, s.Wave?.WaveName);

    public static ScriptDetailDto ToDetail(this Script s) =>
        new(s.ScriptId,
            s.CsContent,
            ScriptPairRules.SafeStrip(s.CsContent),
            s.ViContent,
            ScriptPairRules.SafeStrip(s.ViContent),
            ScriptPairRules.ToAlignment(s.Words),
            s.Status,
            s.Domain,
            s.WordCount,
            s.EnWordCount,
            s.CreatedBy,
            s.ImportBatchId,
            s.CreatedAt,
            s.UpdatedAt,
            [.. s.Reviews.Select(r => new ScriptReviewDto(
                r.ScriptReviewId, r.UserId, r.Action, r.ErrorReason?.ReasonCode,
                r.EditedCsContent, r.EditedViContent, r.Comment, r.ReviewedAt))],
            s.SemanticWarning);
}

public class ScriptService(
    CodeSwitchLabelDbContext db,
    IScriptRepository repository,
    IScriptQueueService queue,
    IReasonRepository reasonRepository,
    IUserDomainRepository domainRepository,
    IDomainService domains,
    ISystemConfigService config,
    ITaskProgressTracker taskTracker,
    ITaskRepository tasks,
    IWaveRepository waves,
    ILabelingService labeling,
    TimeProvider clock,
    ILogger<ScriptService> logger, CodeSwitchLabel.Services.WorkTasks.CoordinationService? coordination=null) : IScriptService
{
    private readonly CodeSwitchLabelDbContext _db = db;

    public async Task<PagedResult<ScriptListItemDto>> SearchAsync(
        ScriptSearchRequest request, CancellationToken ct = default)
    {
        var query = _db.Scripts.AsNoTracking();

        if (request.Status.HasValue) query = query.Where(s => s.Status == request.Status.Value);
        if (request.ReviewedOnly)
            query = query.Where(s => s.Reviews.Any(r =>
                r.Action == ScriptReviewAction.Accepted || r.Action == ScriptReviewAction.Edited));
        if (request.Domain is not null) query = query.Where(s => s.Domain == request.Domain);
        if (request.ImportBatchId.HasValue)
            query = query.Where(s => s.ImportBatchId == request.ImportBatchId.Value);
        if (request.WaveId.HasValue) query = query.Where(s => s.WaveId == request.WaveId.Value);

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var needle = request.Keyword.Trim();
            query = query.Where(s =>
                EF.Functions.ILike(s.CsContent, $"%{needle}%") ||
                EF.Functions.ILike(s.ViContent, $"%{needle}%"));
        }

        var total = await query.CountAsync(ct);

        var sort = request.ToSort<ScriptSortField>();
        var ordered = sort.Field switch
        {
            ScriptSortField.ScriptId => sort.Descending
                ? query.OrderByDescending(s => s.ScriptId)
                : query.OrderBy(s => s.ScriptId),
            ScriptSortField.CreatedAt => sort.Descending
                ? query.OrderByDescending(s => s.CreatedAt)
                : query.OrderBy(s => s.CreatedAt),
            ScriptSortField.Domain => sort.Descending
                ? query.OrderByDescending(s => s.Domain)
                : query.OrderBy(s => s.Domain),
            ScriptSortField.Status => sort.Descending
                ? query.OrderByDescending(s => s.Status)
                : query.OrderBy(s => s.Status),
            _ => query.OrderByDescending(s => s.CreatedAt)
        };

        var items = await ordered
            .ThenBy(s => s.ScriptId)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Include(s => s.ImportBatch)
            .Include(s => s.Wave)
            .ToListAsync(ct);

        return new PagedResult<ScriptListItemDto>(
            [.. items.Select(s => s.ToListItem())], request.Page, request.PageSize, total);
    }

    public async Task<ScriptDetailDto> GetAsync(string scriptId, CancellationToken ct = default)
    {
        var script = await repository.GetWithReviewsAsync(scriptId, ct)
                     ?? throw NotFoundException.Script(scriptId);

        return script.ToDetail();
    }

    /// <summary>
    /// điều kiện được phép duyệt nội dung một câu — chỉ một lượt, và chỉ
    /// người được Task Manager giao câu đó trong lô.
    ///
    /// Câu nào đã có lượt duyệt rồi thì câu đó không còn trong hàng đợi nữa, nên chặn
    /// ở đây là chốt cuối cho trường hợp hai người cùng bấm duyệt trong khoảng
    /// mili-giây — không có chốt này thì lượt sau âm thầm ghi đè lượt trước.
    ///
    /// "Một lượt" tính theo VÒNG, không theo cả đời câu. Mỗi lần câu quay về chờ duyệt (đa số từ
    /// chối bản ghi vì lý do nội dung, khôi phục câu bị loại/ngừng dùng) là một vòng mới, và trigger
    /// fn_script_validated_by_domain_reviewer đòi một lượt duyệt MỚI sau lần đặt lại đó. Nếu chặn
    /// theo mọi lượt từng có thì câu kẹt ở giữa: không duyệt lại được (409) mà cũng không thể
    /// validated lại (trigger). Vì vậy: câu đang Validated là vòng này đã có lượt; câu đang chờ duyệt
    /// chỉ bị chặn khi đã có lượt đóng dấu từ mốc <c>updated_at</c> trở đi (người kia đang dở tay).
    /// </summary>
    private async Task EnsureTextReviewAllowedAsync(Script script, long userId, CancellationToken ct)
    {
        var scriptId = script.ScriptId;

        var alreadyReviewed = script.Status == ScriptStatus.Validated
            || await repository.HasReviewInCurrentRoundAsync(scriptId, ct);

        if (alreadyReviewed)
        {
            throw new ConflictException(
                "text_review_already_done",
                $"Cặp câu {scriptId} đã có người duyệt nội dung rồi. Mỗi câu chỉ duyệt một lượt.");
        }

        if (script.ContributionTaskId is {} source && coordination!=null &&
            await _db.WorkTasks.AnyAsync(t=>t.TaskId==source && t.CoordinationStage=="Contribution" && t.WriteUntil>clock.GetUtcNow(),ct))
            throw new ConflictException("review_not_started","Chưa đến giai đoạn kiểm duyệt.");
        if (!await queue.CanReviewAsync(scriptId, userId, ct))
        {
            throw new ForbiddenException(
                "text_review_not_assigned",
                $"Cặp câu {scriptId} chưa được giao cho bạn trong hàng đợi duyệt văn bản. " +
                "Chỉ người được Task Manager chia lô mới duyệt được câu này.");
        }
    }

    /// <summary>
    /// Admin thêm tay một cặp câu — vào thẳng trạng thái đã duyệt kèm lượt duyệt
    /// tự động (Accepted) của chính người tạo, để trigger trg_script_validated_domain
    /// thấy hàng duyệt đã nằm sẵn trong database.
    /// </summary>
    public Task<ScriptDetailDto> CreateAsync(
        CreateScriptRequest request, long createdById, CancellationToken ct = default) =>
        CreateInternalAsync(request, createdById, ScriptStatus.Validated, null, ct);

    public Task<ScriptDetailDto> ContributeAsync(
        CreateScriptRequest request, long contributorId, CancellationToken ct = default) =>
        CreateInternalAsync(request, contributorId, ScriptStatus.PendingValidation, null, ct);

    /// <summary>Đóng góp (contribution) hoặc báo lỗi (report) thống nhất cho POST /api/speaker/scripts/submit.</summary>
    public async Task<UnifiedContributionResult> CreateUnifiedAsync(
        ContributeOrReportRequest request, long userId, CancellationToken ct = default)
    {
        var type = (request.Type ?? string.Empty).Trim().ToLowerInvariant();
        if (type == "contribution")
        {
            var detail = await ContributeAsync(new CreateScriptRequest
            {
                CsContent = request.CsContent,
                ViContent = request.ViContent,
                Domain = request.Domain ?? string.Empty,
                Alignment = request.Alignment ?? [],
                TaskId = request.TaskId,
                Comment = request.Comment
            }, userId, ct);
            return new UnifiedContributionResult(detail.ScriptId, "contribution", detail.Status.ToString(), detail.CreatedAt);
        }

        if (type == "report")
            throw new UnprocessableException(
                "report_not_supported_here",
                $"Báo lỗi câu {request.ScriptId} dùng POST /api/speaker/scripts/{request.ScriptId}/proposals với kind = Report.");

        throw new UnprocessableException(
            "invalid_type", "Type phải là 'contribution' hoặc 'report'.");
    }

    public async Task<ImportResultDto> ImportAsync(
        Stream jsonFile, string fileName, long importedById, long? waveId = null, CancellationToken ct = default,
        string? batchName = null, string? domain = null,
        Func<int, int, CancellationToken, Task>? progress = null, long? importJobId = null, int? bufferQty = null, Guid? claimId = null)
    {
        var cap = await config.GetIntAsync(ConfigKeys.ImportMaxScriptsPerBatch, 100_000, ct);
        var items = await ReadItemsAsync(jsonFile, cap, ct);

        if (items.Count == 0)
        {
            throw new UnprocessableException("empty_file", "File không có câu nào để nhập.");
        }

        if (progress is not null) await progress(0, items.Count, ct);

        var domainCode = string.IsNullOrWhiteSpace(domain) ? null : await domains.ResolveActiveAsync(domain, ct);
        return await ImportCoreAsync(domainCode, items, [], fileName, batchName, importedById, waveId, ct, progress, importJobId, bufferQty, claimId);
    }

    public Task<ImportResultDto> ImportAsync(
        Stream jsonFile, string fileName, long importedById, CancellationToken ct) =>
        ImportAsync(jsonFile, fileName, importedById, null, ct);

    public async Task<ImportResultDto> ImportRawAsync(
        Stream textFile, string fileName, long importedById, string domain, long? waveId = null,
        CancellationToken ct = default, string? batchName = null,
        Func<int, int, CancellationToken, Task>? progress = null, long? importJobId = null, int? bufferQty = null, Guid? claimId = null)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            throw new UnprocessableException(
                "domain_required", "File .txt cần chọn chủ đề đang hoạt động.");
        }

        // Kiểm tra chủ đề một lần trước khi gán nhãn; từng câu vẫn đi qua đúng luật import hiện có.
        var domainCode = await domains.ResolveActiveAsync(domain, ct);

        var cap = await config.GetIntAsync(ConfigKeys.ImportMaxScriptsPerBatch, 100_000, ct);
        var pairs = await RawScriptTextParser.ParseAsync(textFile, ct, cap);
        if (progress is not null) await progress(0, pairs.Count, ct);

        var items = new List<ImportScriptItem>(pairs.Count);
        var skipped = new List<ImportSkippedDto>();

        // Tuần tự từng cặp: endpoint local thường chịu tải kém khi bắn song song,
        // và cần biết chính xác cặp nào hỏng để báo lại.
        var learnedWords = await LearnedWordStore.LoadDictionaryAsync(_db, ct);
        using var modelBudget = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        for (var i = 0; i < pairs.Count; i++)
        {
            var id = $"pair-{i + 1}";

            try
            {
                var labeled = await labeling.AutoLabelAsync(pairs[i].Cs, pairs[i].Vi, ct, learnedWords, modelBudget.Token);

                items.Add(new ImportScriptItem
                {
                    Id = id,
                    CsTranscript = labeled.CsTagged,
                    ViEquivalent = CodeSwitchText.ViTag + pairs[i].Vi,
                    Alignment = labeled.Alignment,
                    SemanticWarning = labeled.SemanticWarning
                });
            }
            catch (UnprocessableException ex)
            {
                // Một cặp gán nhãn hỏng không làm hỏng cả file; ghi lý do rồi đi tiếp.
                skipped.Add(new ImportSkippedDto(id, ex.Code, ex.Message));
            }

            if (progress is not null && ((i + 1) % Math.Max(1, pairs.Count / 100) == 0 || i + 1 == pairs.Count))
                await progress(i + 1, pairs.Count, ct);
        }

        return await ImportCoreAsync(domainCode, items, skipped, fileName, batchName, importedById, waveId, ct,
            importJobId: importJobId, bufferQty: bufferQty, claimId: claimId);
    }

    public Task<ImportResultDto> ImportRawAsync(
        Stream textFile, string fileName, long importedById, string domain, CancellationToken ct) =>
        ImportRawAsync(textFile, fileName, importedById, domain, null, ct);

    private async Task<ImportResultDto> ImportCoreAsync(
        string? batchDomain, List<ImportScriptItem> items, List<ImportSkippedDto> skipped,
        string fileName, string? batchName, long importedById, long? waveId, CancellationToken ct,
        Func<int, int, CancellationToken, Task>? progress = null, long? importJobId = null, int? bufferQty = null, Guid? claimId = null)
    {
        // Only JSON without a batch override can have different domains per row.
        var topics = batchDomain is null ? await domains.ListAsync(true, ct) : [];
        var total = items.Count + skipped.Count;
        var maxEnglishWords = await config.GetIntAsync(ConfigKeys.ScriptMaxEnglishWords, 5, ct);
        var safeName = SanitizeFileName(fileName);
        var safeBatchName = SanitizeBatchName(batchName, safeName);

        await using var transaction = await repository.BeginTransactionAsync(ct);
        var role = await repository.GetImporterRoleAsync(importedById, ct);
        var validateOnImport = role is RoleName.Admin or RoleName.TaskManager;

        if (waveId is long id)
        {
            var wave = await waves.GetForUpdateAsync(id, ct)
                ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{id}.");
            if (role != RoleName.Admin && (role != RoleName.TaskManager || wave.AssignedTo != importedById))
                throw new ForbiddenException("wave_not_owned", "Bạn chỉ được nhập câu vào đợt mình phụ trách.");
        }

        var batch = new ImportBatch
        {
            ImportedBy = importedById,
            FileName = safeName,
            BatchName = safeBatchName,
            ScriptCount = 0,
            CreatedAt = clock.GetUtcNow()
        };

        repository.AddBatch(batch);
        await repository.SaveChangesAsync(ct);

        // Dedupe trong file + so với DB theo khoá chuẩn hoá (bỏ nhãn, gộp khoảng trắng,
        // hạ chữ thường). Gom khoá trước nên 10.000 dòng biến thể chỉ tốn một lượt tra.
        var keys = items
            .Select(i => i.CsTranscript)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => CodeSwitchText.ComparisonKey(ScriptPairRules.NormalizePunctuation(text!)))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var existing = await repository.FindExistingContentsAsync(keys, ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var validated = new List<(Script Script, List<ScriptWord> Words, string? FileId)>();
        var pendingScripts = new List<Script>();
        var pendingWords = new List<ScriptWord>();
        var imported = new List<string>();

        for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            var item = items[itemIndex];
            try
            {
                var cs = (item.CsTranscript ?? string.Empty).Trim();
                var ve = (item.ViEquivalent ?? string.Empty).Trim();

                if (cs.Length == 0 || ve.Length == 0)
                {
                    throw new UnprocessableException("empty_content", "Thiếu câu chen tiếng Anh hoặc câu thuần Việt.");
                }

                cs = ScriptPairRules.NormalizePunctuation(cs);
                ve = ScriptPairRules.NormalizePunctuation(ve);

                var (wordCount, enWordCount) = ScriptPairRules.ValidatePair(cs, ve, maxEnglishWords);
                var key = CodeSwitchText.ComparisonKey(cs);

                if (seen.Contains(key) || existing.Contains(key))
                {
                    throw ConflictException.DuplicateContent();
                }

                var domain = batchDomain ?? DomainService.ResolveActive(item.Domain ?? string.Empty, topics);
                var words = ScriptPairRules.BuildWords(item.Alignment ?? [], cs, !validateOnImport);
                var now = clock.GetUtcNow();

                var script = new Script
                {
                    CsContent = cs,
                    ViContent = ve,
                    Status = ScriptStatus.PendingValidation,
                    WordCount = wordCount,
                    EnWordCount = enWordCount,
                    Domain = domain,
                    CreatedBy = importedById,
                    ImportBatchId = batch.BatchId,
                    WaveId = waveId,
                    CreatedAt = now,
                    UpdatedAt = now,
                    SemanticWarning = item.SemanticWarning
                };

                validated.Add((script, words, item.Id));
                seen.Add(key);
            }
            catch (AppException ex)
            {
                // Một câu hỏng không được làm hỏng cả file — ghi lại mã + lý do rồi đi tiếp.
                skipped.Add(new ImportSkippedDto(item.Id, ex.Code, ex.Message));
            }

            if (progress is not null && ((itemIndex + 1) % Math.Max(1, items.Count / 100) == 0 || itemIndex + 1 == items.Count))
                await progress(itemIndex + 1, items.Count, ct);
        }

        // Labeling can take minutes. Lock only the selected topics, after labeling and before IDs.
        var codes = validated.Select(row => row.Script.Domain).Distinct().ToArray();
        if (codes.Length > 0 && await repository.HasInactiveImportDomainAsync(codes, ct))
            throw new UnprocessableException("domain_inactive", "Chủ đề đã bị xóa trong khi nhập. Vui lòng chọn lại chủ đề.");

        foreach (var chunk in validated.Chunk(1000))
        {
            var ids = await repository.GenerateIdsAsync(
                chunk.Select(x => x.Script.EnWordCount).ToArray(),
                chunk.Select(x => x.Script.Domain).ToArray(),
                chunk.Select(x => (int)ScriptPairRules.RelationOf(x.Words)).ToArray(), ct);
            for (var i = 0; i < chunk.Length; i++)
            {
                var (script, words, _) = chunk[i];
                script.ScriptId = ids[i];
                foreach (var word in words) word.ScriptId = ids[i];
                pendingScripts.Add(script);
                pendingWords.AddRange(words);
                imported.Add(ids[i]);
            }
        }

        if (pendingScripts.Count > 0)
        {
            const string savepoint = "import_scripts";
            if (validateOnImport && transaction is not null) await transaction.CreateSavepointAsync(savepoint, ct);
            try
            {
                await SaveScriptsAsync(pendingScripts, pendingWords);
            }
            catch (DbUpdateException)
            {
                // Race (trùng unique) hoặc trigger defer: rớt cả bulk thì thử lại từng câu
                // để giữ partial-success thay vì mất trắng.
                if (validateOnImport && transaction is not null) await transaction.RollbackToSavepointAsync(savepoint, ct);
                repository.ClearTracked();
                imported.Clear();

                foreach (var (script, words, fileId) in validated)
                {
                    if (validateOnImport && transaction is not null) await transaction.CreateSavepointAsync(savepoint, ct);
                    try
                    {
                        await SaveScriptsAsync([script], words);
                        imported.Add(script.ScriptId);
                    }
                    catch (Exception ex) when (ex is DbUpdateException or AppException)
                    {
                        if (validateOnImport && transaction is not null) await transaction.RollbackToSavepointAsync(savepoint, ct);
                        repository.ClearTracked();
                        skipped.Add(ex switch
                        {
                            AppException app => new ImportSkippedDto(fileId, app.Code, app.Message),
                            DbUpdateException dbEx when IsUniqueViolation(dbEx) =>
                                new ImportSkippedDto(fileId, "duplicate_content", "Câu này đã tồn tại trong kho."),
                            _ => new ImportSkippedDto(fileId, "db_error", "Không lưu được câu này.")
                        });
                    }
                    // ROLLBACK TO keeps the savepoint alive, including after a failed row.
                    if (validateOnImport && transaction is not null) await transaction.ReleaseSavepointAsync(savepoint, ct);
                }
            }
            if (validateOnImport && transaction is not null) await transaction.ReleaseSavepointAsync(savepoint, ct);
        }

        async Task SaveScriptsAsync(IReadOnlyList<Script> scripts, IEnumerable<ScriptWord> words)
        {
            foreach (var script in scripts)
            {
                script.Status = ScriptStatus.PendingValidation;
                repository.Add(script);
            }
            repository.AddWords(words);
            await repository.SaveChangesAsync(ct);
            if (!validateOnImport) return;

            foreach (var script in scripts)
                repository.AddReview(new ScriptReview
                {
                    ScriptId = script.ScriptId, UserId = importedById, Action = ScriptReviewAction.Accepted,
                    Comment = "Tự động duyệt khi nhập kho.", ReviewedAt = clock.GetUtcNow()
                });
            await repository.SaveChangesAsync(ct);
            foreach (var script in scripts) script.Status = ScriptStatus.Validated;
            await repository.SaveChangesAsync(ct);
        }

        if (imported.Count == 0)
        {
            // Không nhập được câu nào thì xoá batch rỗng để khỏi để lại hàng ScriptCount=0.
            // Vẫn trả skipped để client biết vì sao từng câu rớt.
            repository.ClearTracked();
            // Xoá bằng stub có cùng key vì entity hiện không được track trong transaction này.
            repository.RemoveBatch(new ImportBatch { BatchId = batch.BatchId });
            await repository.SaveChangesAsync(ct);
            var result = new ImportResultDto(null, safeBatchName, safeName, 0, imported, skipped);
            if (importJobId.HasValue) await CompleteImportJobAsync(importJobId.Value, claimId, result, total, ct);
            if (transaction is not null) await transaction.CommitAsync(ct);

            return result;
        }

        batch.ScriptCount = imported.Count;
        // Fallback ở trên gọi ClearTracked() nên batch có thể đã bị detach; Update để chắc chắn
        // ScriptCount được lưu thay vì lịch sử import hiện 0 câu.
        repository.UpdateBatch(batch);
        await repository.SaveChangesAsync(ct);

        var importResult = new ImportResultDto(batch.BatchId, safeBatchName, safeName, imported.Count, imported, skipped);
        if (waveId.HasValue)
            await waves.UpdateImportCountsAsync(waveId.Value, bufferQty, imported.Count, ct);
        if (importJobId.HasValue)
            await CompleteImportJobAsync(importJobId.Value, claimId, importResult, total, ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return importResult;
    }

    private async Task CompleteImportJobAsync(long jobId, Guid? claimId, ImportResultDto result, int total, CancellationToken ct)
    {
        var error = result.Imported == 0
            ? "Không nhập được câu nào. " + (result.Skipped.FirstOrDefault()?.Reason ?? "Tệp không có câu hợp lệ.")
            : null;
        var updated = await _db.ScriptImportJobs
            .Where(x => x.JobId == jobId && x.Status == "Processing" && x.ClaimId == claimId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.ClaimId, (Guid?)null)
                .SetProperty(x => x.Status, error == null ? "Completed" : "Failed")
                .SetProperty(x => x.Total, total)
                .SetProperty(x => x.Processed, total)
                .SetProperty(x => x.ResultJson, JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
                .SetProperty(x => x.Error, error)
                .SetProperty(x => x.UpdatedAt, clock.GetUtcNow()), ct);
        if (updated != 1) throw new InvalidOperationException($"Import job {jobId} is no longer processing.");
    }

    public async Task<PagedResult<ImportBatchDto>> ListBatchesAsync(PageRequest request, CancellationToken ct = default)
    {
        var (items, total) = await repository.ListBatchesAsync(
            request.Page, request.PageSize, request.ToSort<ImportBatchSortField>(), ct);

        var inventory = await repository.GetBatchInventoryAsync([.. items.Select(b => b.BatchId)], ct);

        return new PagedResult<ImportBatchDto>(
            [.. items.Select(b =>
            {
                var hasStats = inventory.TryGetValue(b.BatchId, out var stats);
                var counts = hasStats
                    ? new ImportBatchCountsDto(stats.Available, stats.InTask, stats.Recorded, stats.Locked)
                    : new ImportBatchCountsDto(0, 0, 0, 0);
                return new ImportBatchDto(
                    b.BatchId,
                    b.BatchName,
                    b.FileName,
                    b.ScriptCount,
                    b.ImportedBy,
                    b.CreatedAt,
                    hasStats ? stats.Domain : null,
                    b.MergedIntoBatch?.BatchName,
                    counts);
            })],
            request.Page, request.PageSize, total);
    }

    public async Task<ImportBatchDto> MergeBatchesAsync(
        MergeImportBatchesRequest request, long mergedById, CancellationToken ct = default)
    {
        var batchIds = request.BatchIds.Distinct().ToList();
        if (batchIds.Count < 2)
            throw new UnprocessableException("merge_requires_two_batches", "Chọn ít nhất 2 đợt khác nhau để gộp.");

        var batchName = request.BatchName.Trim();
        if (string.IsNullOrWhiteSpace(batchName))
            throw new UnprocessableException("batch_name_required", "Đặt tên cho đợt mới.");

        await using var transaction = await repository.BeginTransactionIfNeededAsync(ct);

        var batches = await repository.GetBatchesForMergeAsync(batchIds, ct);
        if (batches.Count != batchIds.Count)
        {
            var missing = batchIds.Except(batches.Select(b => b.BatchId)).First();
            throw new NotFoundException("batch_not_found", $"Không tìm thấy đợt #{missing}.");
        }

        var inventory = await repository.GetBatchInventoryAsync(batchIds, ct);
        string? commonDomain = null;
        foreach (var b in batches)
        {
            if (!inventory.TryGetValue(b.BatchId, out var stats) || stats.Available <= 0)
                throw new UnprocessableException("batch_no_available_scripts", $"Đợt \"{b.BatchName}\" không còn câu sẵn sàng để gộp.");
            if (stats.InTask > 0)
                throw new UnprocessableException("batch_recording_in_progress", $"Đợt \"{b.BatchName}\" đang có câu trong task ghi âm, không gộp được.");
            if (stats.Domain is null)
                throw new UnprocessableException("batch_domain_missing", $"Đợt \"{b.BatchName}\" chưa xác định chủ đề.");
            commonDomain ??= stats.Domain;
            if (!string.Equals(commonDomain, stats.Domain, StringComparison.Ordinal))
                throw new UnprocessableException("batch_domain_mismatch", "Chỉ gộp được các đợt cùng chủ đề.");
        }

        var availableScripts = await repository.GetAvailableScriptsByBatchIdsAsync(batchIds, null, ct);
        if (availableScripts.Count == 0)
            throw new UnprocessableException("batch_no_available_scripts", "Không có câu sẵn sàng nào để gộp.");

        var now = clock.GetUtcNow();
        var merged = new ImportBatch
        {
            ImportedBy = mergedById,
            FileName = $"Gộp từ {batches.Count} đợt",
            BatchName = batchName,
            ScriptCount = availableScripts.Count,
            CreatedAt = now
        };
        repository.AddBatch(merged);
        await repository.SaveChangesAsync(ct);

        foreach (var script in availableScripts)
        {
            script.ImportBatchId = merged.BatchId;
            script.UpdatedAt = now;
        }
        foreach (var source in batches)
        {
            var stats = inventory[source.BatchId];
            source.MergedIntoBatchId = merged.BatchId;
            source.ScriptCount = stats.InTask + stats.Recorded + stats.Locked;
        }

        await repository.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);

        return new ImportBatchDto(
            merged.BatchId,
            merged.BatchName,
            merged.FileName,
            merged.ScriptCount,
            merged.ImportedBy,
            merged.CreatedAt,
            commonDomain,
            null,
            new ImportBatchCountsDto(availableScripts.Count, 0, 0, 0));
    }

    public async Task<ImportBatchDetailDto> GetBatchAsync(long batchId, CancellationToken ct = default)
    {
        var batch = await repository.GetBatchAsync(batchId, ct)
            ?? throw new NotFoundException("batch_not_found", $"Không tìm thấy batch #{batchId}.");

        var scriptIds = await repository.GetScriptIdsByBatchAsync(batchId, ct);

        var inventory = await repository.GetBatchInventoryAsync([batchId], ct);
        inventory.TryGetValue(batchId, out var stats);
        return new ImportBatchDetailDto(batch.BatchId, batch.BatchName, batch.FileName, batch.ScriptCount,
            batch.ImportedBy, batch.CreatedAt, scriptIds, stats.Domain, batch.MergedIntoBatch?.BatchName,
            new ImportBatchCountsDto(stats.Available, stats.InTask, stats.Recorded, stats.Locked));
    }

    public async Task<PagedResult<ImportBatchScriptDto>> GetBatchScriptsAsync(
        long batchId, PageRequest request, CancellationToken ct = default)
    {
        var batch = await repository.GetBatchAsync(batchId, ct)
            ?? throw new NotFoundException("batch_not_found", $"Không tìm thấy batch #{batchId}.");

        var query = _db.Scripts.AsNoTracking().Where(s => s.ImportBatchId == batchId);
        return await BatchPage(query, request, "batch", batch.BatchName, ct);
    }

    public async Task<PagedResult<ImportBatchScriptDto>> GetWaveScriptsAsync(
        long waveId, PageRequest request, CancellationToken ct = default)
    {
        var wave = await _db.Waves.AsNoTracking().FirstOrDefaultAsync(w => w.WaveId == waveId, ct)
            ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");
        var query = _db.Scripts.AsNoTracking().Where(s => s.WaveId == waveId);
        return await BatchPage(query, request, "Wave", wave.WaveName, ct);
    }

    private static async Task<PagedResult<ImportBatchScriptDto>> BatchPage(
        IQueryable<Script> query, PageRequest request, string source, string name, CancellationToken ct)
    {
        var filter = request as BatchScriptQuery;
        if (filter?.Query?.Trim().ToLowerInvariant() is { Length: > 0 } q)
            query = query.Where(s => s.ScriptId.ToLower().Contains(q) ||
                s.CsContent.ToLower().Replace("[vi]", "").Replace("[en]", "").Contains(q) ||
                s.ViContent.ToLower().Replace("[vi]", "").Replace("[en]", "").Contains(q) ||
                s.TaskScripts.Any(t => (t.Task.Description != null && t.Task.Description.ToLower().Contains(q)) ||
                    (t.AssigneeUser != null && t.AssigneeUser.FullName.ToLower().Contains(q))) ||
                s.Recordings.Any(t => t.Speaker.FullName.ToLower().Contains(q)));

        var group = filter?.Group?.ToLowerInvariant();
        if (group is not (null or "all"))
        {
            string[] statuses = group == "intask" ? ["waiting", "pendingreview"] : [group];
            var ids = query.Select(Inventory).Where(row => statuses.Contains(row.Status.ToLower())).Select(row => row.Id);
            query = query.Where(s => ids.Contains(s.ScriptId));
        }
        var total = await query.CountAsync(ct);
        var scripts = await query
            .OrderBy(s => s.ScriptId)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .AsSplitQuery()
            .Include(s => s.Creator)
            .Include(s => s.Reviews).ThenInclude(r => r.User)
            .Include(s => s.Reviews).ThenInclude(r => r.ErrorReason)
            .Include(s => s.TaskScripts).ThenInclude(ts => ts.Task)
            .Include(s => s.TaskScripts).ThenInclude(ts => ts.AssigneeUser)
            .Include(s => s.Recordings).ThenInclude(r => r.Speaker)
            .Include(s => s.Recordings).ThenInclude(r => r.Reviews).ThenInclude(r => r.Reviewer)
            .Include(s => s.Recordings).ThenInclude(r => r.Reviews)
                .ThenInclude(r => r.RejectionReasons).ThenInclude(r => r.Reason)
            .Include(s => s.Proposals).ThenInclude(p => p.Proposer)
            .Include(s => s.Proposals).ThenInclude(p => p.DecidedByUser)
            .Include(s => s.Proposals).ThenInclude(p => p.ErrorReason)
            .ToListAsync(ct);

        return new PagedResult<ImportBatchScriptDto>(
            [.. scripts.Select(script => MapBatchScript(script, source, name))],
            request.Page, request.PageSize, total);
    }

    private sealed record InventoryRow
    {
        public required string Id { get; init; }
        public required string Status { get; init; }
    }

    // Use the same precedence in SQL before pagination and on the loaded entities.
    private static readonly System.Linq.Expressions.Expression<Func<Script, InventoryRow>> Inventory =
        s => new InventoryRow
        {
            Id = s.ScriptId,
            Status = s.Status == ScriptStatus.PendingValidation ? "PendingReview" :
            s.Status == ScriptStatus.Rejected || s.Status == ScriptStatus.Deactivated ||
            s.TaskScripts.Any(t => t.Task.TaskType == TaskType.Recording && t.Task.Status != WorkTaskStatus.Cancelled &&
                t.Status == TaskScriptStatus.Reported) ? "Locked" :
            s.Recordings.Any(t => t.Status == RecordingStatus.PendingReview) ? "PendingReview" :
            s.TaskScripts.Any(t => t.Task.TaskType == TaskType.Recording && t.Task.Status != WorkTaskStatus.Cancelled &&
                t.Status == TaskScriptStatus.Completed) ||
            s.Recordings.Any(t => t.Status == RecordingStatus.Approved) ? "Recorded" :
            s.TaskScripts.Any(t => t.Task.TaskType == TaskType.Recording && t.Task.Status != WorkTaskStatus.Cancelled &&
                (t.Status == TaskScriptStatus.Pending || t.Status == TaskScriptStatus.Buffer || t.Status == TaskScriptStatus.Skipped))
                ? "Waiting" : "Available"
        };

    private static readonly Func<Script, InventoryRow> Classify = Inventory.Compile();

    private static ImportBatchScriptDto MapBatchScript(Script script, string sourceType, string sourceName)
    {
        var activeTaskScripts = script.TaskScripts
            .Where(ts => ts.Task.TaskType == TaskType.Recording && ts.Task.Status != WorkTaskStatus.Cancelled)
            .OrderByDescending(ts => ts.IncludedAt)
            .ToList();
        var latestTaskScript = activeTaskScripts.FirstOrDefault()
            ?? script.TaskScripts.OrderByDescending(ts => ts.IncludedAt).FirstOrDefault();
        var latestRecording = script.Recordings.OrderByDescending(r => r.RecordedAt).FirstOrDefault();
        var latestAudioReview = script.Recordings
            .SelectMany(r => r.Reviews)
            .OrderByDescending(r => r.ReviewedAt)
            .FirstOrDefault();
        var latestScriptReview = script.Reviews.OrderByDescending(r => r.ReviewedAt).FirstOrDefault();
        var latestProposal = script.Proposals.OrderByDescending(p => p.CreatedAt).FirstOrDefault();

        var inventoryStatus = Classify(script).Status;

        var history = new List<ImportBatchScriptEventDto>
        {
            new(script.CreatedAt, "Imported", script.Creator.FullName, $"Nhập vào {sourceType} {sourceName}.")
        };

        history.AddRange(script.Reviews.Select(r => new ImportBatchScriptEventDto(
            r.ReviewedAt, "TextReview", r.User.FullName,
            $"Duyệt nội dung: {r.Action}" +
            (r.ErrorReason is null ? "" : $" · {r.ErrorReason.ReasonCode}") +
            (string.IsNullOrWhiteSpace(r.Comment) ? "" : $" · {r.Comment}"))));

        history.AddRange(script.TaskScripts.Select(ts => new ImportBatchScriptEventDto(
            ts.IncludedAt, "Task", ts.AssigneeUser?.FullName,
            $"Thêm vào T-{ts.TaskId} {ts.Task.Description ?? ""} · {ts.Status}".Trim())));

        foreach (var recording in script.Recordings)
        {
            history.Add(new ImportBatchScriptEventDto(
                recording.RecordedAt, "Recording", recording.Speaker.FullName,
                $"Thu bản {recording.SentenceVariant} · {recording.Status}"));

            history.AddRange(recording.Reviews.Select(review => new ImportBatchScriptEventDto(
                review.ReviewedAt, "RecordingReview", review.Reviewer.FullName,
                $"Duyệt vòng {review.ReviewRound}: {review.Decision}" +
                (review.RejectionReasons.Count == 0
                    ? ""
                    : $" · {string.Join(", ", review.RejectionReasons.Select(reason => reason.Reason.ReasonCode))}"))));
        }

        history.AddRange(script.Proposals.SelectMany(proposal =>
        {
            var events = new List<ImportBatchScriptEventDto>
            {
                new(proposal.CreatedAt, "Proposal", proposal.Proposer.FullName,
                    $"Báo lỗi câu: {proposal.ErrorReason?.ReasonCode ?? proposal.Kind.ToString()}")
            };
            if (proposal.DecidedAt.HasValue)
            {
                events.Add(new ImportBatchScriptEventDto(
                    proposal.DecidedAt.Value, "ProposalResolution", proposal.DecidedByUser?.FullName,
                    $"Xử lý báo lỗi: {proposal.Status}"));
            }
            return events;
        }));

        var latestErrorReason = latestAudioReview?.RejectionReasons
            .Select(reason => reason.Reason.ReasonCode)
            .FirstOrDefault()
            ?? latestScriptReview?.ErrorReason?.ReasonCode
            ?? latestProposal?.ErrorReason?.ReasonCode;

        return new ImportBatchScriptDto(
            script.ScriptId,
            script.CsContent,
            script.ViContent,
            script.Status,
            inventoryStatus,
            script.Domain,
            script.CreatedAt,
            latestTaskScript?.TaskId ?? latestRecording?.TaskId,
            latestTaskScript?.Task.Description,
            latestRecording?.Speaker.FullName ?? latestTaskScript?.AssigneeUser?.FullName,
            latestAudioReview?.Reviewer.FullName ?? latestScriptReview?.User.FullName ?? latestProposal?.DecidedByUser?.FullName,
            latestErrorReason,
            [.. history.OrderBy(item => item.At)],
            [.. script.Recordings.Where(r => r.DiscardedAt == null &&
                    r.Status is RecordingStatus.Approved or RecordingStatus.PendingReview)
                .OrderByDescending(r => r.RecordedAt).ThenBy(r => r.RecordingId)
                .Select(r => new BatchAudioDto(r.RecordingId, r.SentenceVariant, r.Status,
                    r.SpeakerId, r.TaskId, r.DurationSec, r.RecordedAt))]);
    }

    /// <summary>Accept pending scripts in an imported batch.</summary>
    /// <remarks>
    /// The calling Admin is recorded as reviewer for each Accepted review. Reuses ReviewAsync
    /// so domain qualification, queue assignment, review history, and script status rules apply.
    /// Per-script failures are returned while processing continues for the rest of the batch.
    /// </remarks>
    public async Task<BatchValidateResultDto> ValidateBatchAsync(
        long batchId, long reviewerId, CancellationToken ct = default)
    {
        if (await repository.GetBatchAsync(batchId, ct) is null)
        {
            throw new NotFoundException("batch_not_found", $"Batch #{batchId} not found.");
        }

        var scriptIds = await repository.GetScriptIdsByBatchAsync(batchId, ct);
        var accepted = 0;
        var failures = new List<BatchValidateScriptOutcomeDto>();

        foreach (var scriptId in scriptIds)
        {
            try
            {
                await ReviewAsync(scriptId, reviewerId,
                    new ReviewScriptRequest { Action = ScriptReviewAction.Accepted }, ct);
                accepted++;
            }
            catch (AppException ex)
            {
                // ReviewAsync can throw after adding an unsaved review; discard it before continuing.
                repository.ClearTracked();
                failures.Add(new BatchValidateScriptOutcomeDto(scriptId, ex.Code, ex.Message));
            }
        }

        return new BatchValidateResultDto(batchId, accepted, failures);
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(name)) return "input_text.json";
        if (name.Length > 255)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length > 10) ext = string.Empty;
            var stemMax = 255 - ext.Length;
            name = name[..Math.Min(stemMax, name.Length - ext.Length)] + ext;
        }

        return name;
    }

    private static string SanitizeBatchName(string? batchName, string fallback)
    {
        var name = string.IsNullOrWhiteSpace(batchName) ? fallback : batchName.Trim();
        return name.Length <= 200 ? name : name[..200];
    }

    private static bool IsUniqueViolation(DbUpdateException ex)
    {
        return ex.InnerException is Npgsql.PostgresException pg &&
            pg.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation;
    }

    /// <summary>
    /// Sửa nội dung một cặp câu đang chờ duyệt hoặc đã sẵn sàng, KHÔNG ghi lượt duyệt và
    /// KHÔNG đổi trạng thái.
    ///
    /// Vì sao tách khỏi <c>ReviewAsync</c>: ở đó "sửa" nghĩa là "sửa xong và cho qua" — hợp với
    /// Reviewer mở một câu trong hàng đợi, thấy sai chính tả thì chữa rồi duyệt luôn. Admin dọn
    /// kho câu lại cần việc khác: đổi đi đổi lại cho tới khi ưng. Câu đã sẵn sàng vẫn sửa được
    /// vì Admin là người chốt nội dung, không cần duyệt lại.
    ///
    /// Dùng lại đúng bộ kiểm tra của luồng duyệt, nên các ràng buộc giữ nguyên: không sửa câu đã
    /// có bản ghi âm, không đổi số từ tiếng Anh, không đổi quan hệ Anh–Việt — hai thứ sau nằm
    /// trong mã câu mà mã thì không đổi được.
    /// </summary>
    public async Task<ScriptDetailDto> UpdatePendingAsync(
        string scriptId, UpdateScriptContentRequest request, CancellationToken ct = default)
    {
        await using var transaction = await repository.BeginTransactionIfNeededAsync(ct);

        var script = await repository.GetForUpdateAsync(scriptId, ct)
                     ?? throw NotFoundException.Script(scriptId);

        if (script.Status is not (ScriptStatus.PendingValidation or ScriptStatus.Validated))
        {
            throw new ConflictException(
                "script_not_pending",
                $"Cặp câu {scriptId} đang là {script.Status} nên không sửa trực tiếp được. " +
                "Chỉ câu đang chờ duyệt hoặc đã sẵn sàng mới sửa được.");
        }

        var cs = request.CsContent.Trim();
        var vi = request.ViContent.Trim();

        var pending = script.Status == ScriptStatus.PendingValidation;
        var plan = await ScriptPairRules.ValidateEditContentAsync(repository, script, cs, vi, request.Alignment, ct,
            allowEmptyTargets: pending);
        if (!pending)
            ScriptPairRules.RequireTranslations(plan.Cs, ScriptPairRules.ToAlignment(plan.Words ?? script.Words), scriptId);
        ScriptPairRules.ApplyEdit(repository, script, plan);

        await repository.SaveChangesAsync(ct);

        var detail = (await repository.GetWithReviewsAsync(scriptId, ct))!.ToDetail();
        if (transaction is not null) await transaction.CommitAsync(ct);

        return detail;
    }

    public async Task<ScriptDetailDto> ReviewAsync(
        string scriptId, long userId, ReviewScriptRequest request, CancellationToken ct = default)
    {
        try
        {
            return await ReviewCoreAsync(scriptId, userId, request, ct);
        }
        catch (AppException ex)
        {
            // Chẩn đoán ca "tạo comment/duyệt câu không được": ghi đủ ngữ cảnh để tra log
            // thay vì phải hỏi lại đang ở màn hình nào và dùng role nào.
            logger.LogWarning(ex,
                "Từ chối duyệt câu: script {ScriptId}, user {UserId}, action {Action}: {Code}",
                scriptId, userId, request.Action, ex.Code);
            throw;
        }
    }

    private async Task<ScriptDetailDto> ReviewCoreAsync(
        string scriptId, long userId, ReviewScriptRequest request, CancellationToken ct)
    {
        // Khoá dòng câu tới hết quyết định: hai Reviewer mở cùng lúc, người thứ hai
        // phải đọc được trạng thái/lượt duyệt sau khi người đầu commit rồi mới kết luận.
        await using var transaction = await repository.BeginTransactionIfNeededAsync(ct);

        var script = await repository.GetForUpdateAsync(scriptId, ct)
                     ?? throw NotFoundException.Script(scriptId);

        if (script.Status is not (ScriptStatus.PendingValidation or ScriptStatus.Validated))
        {
            throw new ConflictException(
                "script_not_reviewable",
                $"Cặp câu {scriptId} đang là {script.Status} nên không duyệt nội dung được nữa.");
        }

        var action = request.Action!.Value;
        var now = clock.GetUtcNow();

        // TEAM_010 (yêu cầu 2.3): duyệt văn bản chỉ MỘT lượt, và chỉ người Task
        // Manager giao câu này trong lô mới được duyệt.
        //
        // Không có hai chốt này thì nhiều người mở cùng một câu đều thấy nó "chưa ai
        // duyệt" rồi cùng gửi quyết định — lượt sau ghi đè lượt trước, và câu đã
        // sửa xong lại bị sửa ngược.
        await EnsureTextReviewAllowedAsync(script, userId, ct);

        var review = new ScriptReview
        {
            ScriptId = scriptId,
            UserId = userId,
            Action = action,
            // Đồng nhất với nhánh review bản ghi: chuỗi trắng thành NULL, cắt khoảng trắng thừa.
            Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim(),
            ReviewedAt = now
        };

        // Nội dung sửa (nếu có) được KIỂM TRA ngay, nhưng CHƯA ghi vào câu — xem ghi chú ở
        // lần lưu thứ nhất bên dưới.
        string? editedCs = null;
        string? editedVe = null;
        EditPlan? edit = null;

        switch (action)
        {
            case ScriptReviewAction.Accepted:
                break;

            case ScriptReviewAction.Edited:
                (editedCs, editedVe) = RequireEditedPair(request);
                edit = await ScriptPairRules.ValidateEditContentAsync(
                    repository, script, editedCs, editedVe, request.EditedAlignment, ct);
                review.EditedCsContent = edit.Cs;
                review.EditedViContent = edit.Vi;
                break;

            case ScriptReviewAction.Rejected:
                review.ErrorReasonId = await reasonRepository.ResolveActiveReasonIdAsync(
                    request.ErrorReasonCode, "Từ chối cặp câu thì bắt buộc nêu lý do.", ct);
                script.Status = ScriptStatus.Rejected;
                break;
        }

        if (action is ScriptReviewAction.Accepted or ScriptReviewAction.Edited)
            ScriptPairRules.RequireTranslations(edit?.Cs ?? script.CsContent,
                ScriptPairRules.ToAlignment(edit?.Words ?? script.Words), scriptId);

        repository.AddReview(review);

        // Kiểm tra trình độ đúng chủ đề TRƯỚC lần lưu đầu để khỏi để lại lượt duyệt mồ côi
        // khi EnsureDomainQualified ném lỗi.
        if (action is ScriptReviewAction.Accepted or ScriptReviewAction.Edited)
        {
            await domainRepository.EnsureDomainQualifiedAsync(userId, script.Domain, ct);
        }

        // LƯU LẦN 1 — chỉ có lệnh INSERT của script_review, KHÔNG đụng vào bảng script.
        //
        // Lý do phải tách vậy: trigger trg_script_validated_domain chạy ngay (không defer) và chỉ
        // chấp nhận lượt duyệt có reviewed_at >= updated_at của câu. Mà trg_script_touch đặt
        // updated_at = now() ở MỌI lần UPDATE, còn reviewed_at đóng dấu bằng đồng hồ ứng dụng —
        // luôn sớm hơn. Nếu lần lưu này có kèm UPDATE script (sửa nội dung, hoặc chốt
        // validated luôn) thì updated_at bị đẩy lên, và lượt duyệt vừa ghi bị coi là cũ → 422.
        //
        // Gộp làm một lần lưu cũng không cứu được: EF Core không bảo đảm INSERT chạy trước UPDATE
        // trong cùng một SaveChanges — nó có thể gửi UPDATE script trước INSERT script_review.
        await repository.SaveChangesAsync(ct);

        // LƯU LẦN 2 — sửa câu và chốt trạng thái, lúc này lượt duyệt đã nằm trong database.
        if (edit is not null)
        {
            ScriptPairRules.ApplyEdit(repository, script, edit);
        }

        if (action is ScriptReviewAction.Accepted or ScriptReviewAction.Edited)
        {
            if (script.ContributionTaskId is { } contribTaskId)
            {
                await AssignContributionScriptToWaveAsync(script, contribTaskId, now, ct);
            }
            script.Status = ScriptStatus.Validated;
        }

        await repository.SaveChangesAsync(ct);

        // Câu bị loại thì task nào đang chờ thu câu đó cũng mất mục ấy.
        if (action == ScriptReviewAction.Rejected)
        {
            await taskTracker.OnScriptRejectedAsync(scriptId, ct);
        }

        if (script.ContributionTaskId is { } contributionTaskId)
        {
            await taskTracker.RefreshStatusAsync(contributionTaskId, ct);
        }

        var detail = (await repository.GetWithReviewsAsync(scriptId, ct))!.ToDetail();
        if (transaction is not null) await transaction.CommitAsync(ct);

        return detail;
    }

    private async Task AssignContributionScriptToWaveAsync(
        Script script, long contributionTaskId, DateTimeOffset now, CancellationToken ct)
    {
        var existingWaveId = await _db.WorkTasks.AsNoTracking()
            .Where(t => t.TaskId == contributionTaskId)
            .Select(t => t.WaveId)
            .FirstOrDefaultAsync(ct);
        if (existingWaveId.HasValue)
        {
            script.WaveId = existingWaveId.Value;
        }
        // Nếu Task đóng góp chưa gắn Kho Đợt (WaveId == null), giữ script.WaveId = null
        // để câu đã duyệt đi vào Kho tự do theo Domain.
    }

    // ----------------------------------------------------------------- nội bộ


    /// <summary>
    /// Xoá cứng một câu đang chờ duyệt hoặc đã sẵn sàng.
    ///
    /// Câu đã có bản ghi âm bị chặn vì audio/S3 và lịch sử duyệt sẽ mồ côi — trường hợp đó
    /// dùng nút "Xoá hoàn toàn" ở màn bản ghi (xoá mềm, giữ dấu vết). Câu đang nằm trong task
    /// thu âm được gỡ khỏi task và tiến độ task tính lại trước khi xoá.
    /// </summary>
    public async Task DeletePendingAsync(string scriptId, CancellationToken ct = default)
    {
        await using var transaction = await repository.BeginTransactionIfNeededAsync(ct);

        var script = await repository.GetForUpdateAsync(scriptId, ct)
                     ?? throw NotFoundException.Script(scriptId);

        if (script.Status is not (ScriptStatus.PendingValidation or ScriptStatus.Validated))
        {
            throw new ConflictException(
                "script_not_pending",
                $"Cặp câu {scriptId} đang là {script.Status} nên không xoá cứng được. " +
                "Chỉ câu đang chờ duyệt hoặc đã sẵn sàng mới xoá cứng được.");
        }

        if (await repository.HasRecordingsAsync(scriptId, ct))
        {
            throw new ConflictException(
                "script_already_recorded",
                $"Cặp câu {scriptId} đã có bản ghi âm nên không xoá cứng được. " +
                "Dùng 'Xoá hoàn toàn' ở màn bản ghi để loại cả câu lẫn audio.");
        }

        if (await repository.HasFreeBatchMembershipAsync(scriptId, ct))
        {
            throw new ConflictException(
                "script_in_free_batch",
                $"Cặp câu {scriptId} đang thuộc Free Batch nên không xoá cứng được. Có thể ngừng dùng câu thay vì xoá.");
        }

        await taskTracker.OnPairDiscardedAsync(scriptId, ct);
        await repository.DeleteRelatedAsync(scriptId, ct);
        repository.Remove(script);
        await repository.SaveChangesAsync(ct);

        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Ngừng dùng một câu — xoá mềm bằng status Deactivated. Trigger fn_script_queue_sync
    /// tự rút câu khỏi mọi chặng; TaskProgressTracker dọn các mục đang nằm trong task.
    ///
    /// Câu đã có bản ghi âm không đi đường này: phải dùng "Xoá hoàn toàn" ở màn bản ghi
    /// để đánh dấu audio bị loại, nếu không audio vẫn nằm trong kho/dataset.
    /// </summary>
    public async Task<ScriptDetailDto> DeactivateAsync(string scriptId, CancellationToken ct = default)
    {
        await using var transaction = await repository.BeginTransactionIfNeededAsync(ct);

        var script = await repository.GetForUpdateAsync(scriptId, ct)
                     ?? throw NotFoundException.Script(scriptId);

        if (script.Status is not (ScriptStatus.PendingValidation or ScriptStatus.Validated))
        {
            throw new ConflictException(
                "script_not_deactivatable",
                $"Cặp câu {scriptId} đang là {script.Status} nên không ngừng dùng được.");
        }

        if (await repository.HasRecordingsAsync(scriptId, ct))
        {
            throw new ConflictException(
                "script_already_recorded",
                $"Cặp câu {scriptId} đã có bản ghi âm nên không ngừng dùng trực tiếp được. " +
                "Dùng 'Xoá hoàn toàn' ở màn bản ghi để loại cả câu lẫn audio.");
        }

        script.Status = ScriptStatus.Deactivated;
        await repository.SaveChangesAsync(ct);

        await taskTracker.OnPairDiscardedAsync(scriptId, ct);

        if (transaction is not null) await transaction.CommitAsync(ct);

        return (await repository.GetWithReviewsAsync(scriptId, ct))!.ToDetail();
    }

    /// <summary>Khôi phục câu đã bị loại/ngừng dùng về chờ duyệt nội dung.</summary>
    public async Task<ScriptDetailDto> ReactivateAsync(string scriptId, CancellationToken ct = default)
    {
        var script = await repository.GetForUpdateAsync(scriptId, ct)
                     ?? throw NotFoundException.Script(scriptId);

        if (script.Status is ScriptStatus.PendingValidation or ScriptStatus.Validated)
        {
            throw new ConflictException(
                "script_not_restorable",
                $"Cặp câu {scriptId} đang ở trạng thái {script.Status} nên không cần khôi phục.");
        }

        script.Status = ScriptStatus.PendingValidation;
        await repository.SaveChangesAsync(ct);

        return (await repository.GetWithReviewsAsync(scriptId, ct))!.ToDetail();
    }

    private async Task<ScriptDetailDto> CreateInternalAsync(
        CreateScriptRequest request, long userId, ScriptStatus status, long? batchId, CancellationToken ct)
    {
        var csRaw = request.CsRaw?.Trim();
        var viRaw = request.ViRaw?.Trim();
        var hasRaw = csRaw is not null || viRaw is not null;

        string cs;
        string ve;
        List<AlignmentItem> alignment;
        string? semanticWarning = null;

        if (hasRaw)
        {
            if (string.IsNullOrEmpty(csRaw) || string.IsNullOrEmpty(viRaw))
            {
                throw new UnprocessableException(
                    "raw_pair_required",
                    "Gửi câu thô thì phải gửi cả câu trộn Việt–Anh lẫn câu thuần Việt tương đương.");
            }

            // shortcut: raw phải gán nhãn trước khi dedupe vì dedupe dùng câu đã gán nhãn;
            // câu trùng vẫn tốn một lần gọi LLM khi luật không đủ.
            var learnedWords = await LearnedWordStore.LoadDictionaryAsync(_db, ct);
            var labeled = await labeling.AutoLabelAsync(csRaw, viRaw, ct, learnedWords);

            cs = labeled.CsTagged;
            ve = CodeSwitchText.ViTag + viRaw;
            alignment = labeled.Alignment;
            semanticWarning = labeled.SemanticWarning;
        }
        else
        {
            cs = request.CsContent?.Trim() ?? string.Empty;
            ve = request.ViContent?.Trim() ?? string.Empty;
            alignment = request.Alignment;

            if (cs.Length == 0 || ve.Length == 0)
            {
                throw new UnprocessableException(
                    "empty_content", "Thiếu câu chen tiếng Anh hoặc câu thuần Việt.");
            }
        }

        cs = ScriptPairRules.NormalizePunctuation(cs);
        ve = ScriptPairRules.NormalizePunctuation(ve);

        var maxEnglishWords = await config.GetIntAsync(ConfigKeys.ScriptMaxEnglishWords, 5, ct);
        var (wordCount, enWordCount) = ScriptPairRules.ValidatePair(cs, ve, maxEnglishWords);

        if (await repository.ContentExistsAsync(cs, ct))
        {
            throw ConflictException.DuplicateContent();
        }

        var domain = await domains.ResolveActiveAsync(request.Domain ?? string.Empty, ct);

        // Mỗi từ tiếng Anh phải có ĐÚNG một dòng script_word, nếu không trigger defer
        // trg_script_word_consistency sẽ chặn lúc COMMIT — nên alignment phải phủ đủ số từ.
        var words = ScriptPairRules.BuildWords(alignment, cs, status == ScriptStatus.PendingValidation);

        // Chữ số thứ ba của mã lấy từ chính các dòng script_word, không tin giá trị client gửi:
        // mã và bảng script_word phải luôn khớp nhau.
        var relation = ScriptPairRules.RelationOf(words);

        // Mã do database sinh: số thứ tự nằm trong sequence, và ba chữ số đầu phải khớp
        // với en_word_count, chủ đề và quan hệ, nếu không ràng buộc sẽ từ chối.
        var scriptId = await repository.GenerateIdAsync(enWordCount, domain, relation, ct);
        var now = clock.GetUtcNow();

        await using var submission = request.TaskId.HasValue && coordination!=null
            ? await repository.BeginTransactionIfNeededAsync(ct) : null;
        long? contributionTaskId = null;
        if (status == ScriptStatus.PendingValidation && request.TaskId is { } taskId)
        {
            var locked = coordination == null ? null : await tasks.GetForUpdateAsync(taskId, ct);
            now = clock.GetUtcNow();
            if (!await tasks.IsActiveTaskOfAsync(taskId, userId, TaskType.Contribution, ct))
            {
                throw new ForbiddenException(
                    "task_not_contribution",
                    $"Task #{taskId} không phải task đóng góp đang giao cho bạn.");
            }

            if (await tasks.IsHardLockedAsync(taskId, now, ct))
            {
                throw new ConflictException(
                    "task_deadline_passed",
                    $"Task #{taskId} đã quá hạn và bị khóa nộp. Nhờ Task Manager gia hạn.");
            }

            if (locked != null) await coordination!.GuardContribution(locked, userId, ct);
            contributionTaskId = taskId;
        }

        var autoValidate = status == ScriptStatus.Validated;

        // Trigger trg_script_validated_domain (non-defer) chặn INSERT thẳng Validated khi chưa
        // có lượt duyệt — nên luôn chèn Pending trước, rồi chèn review + chốt Validated sau.
        var script = new Script
        {
            ScriptId = scriptId,
            CsContent = cs,
            ViContent = ve,
            Status = ScriptStatus.PendingValidation,
            WordCount = wordCount,
            EnWordCount = enWordCount,
            Domain = domain,
            CreatedBy = userId,
            ImportBatchId = batchId,
            ContributionTaskId = contributionTaskId,
            CreatedAt = now,
            UpdatedAt = now,
            SemanticWarning = semanticWarning,
            ContributorComment = status == ScriptStatus.PendingValidation && !string.IsNullOrWhiteSpace(request.Comment)
                ? request.Comment.Trim()
                : null
        };

        foreach (var word in words) word.ScriptId = scriptId;

        if (autoValidate)
        {
            await domainRepository.EnsureDomainQualifiedAsync(userId, domain, ct);
        }

        repository.Add(script);
        repository.AddWords(words);
        await repository.SaveChangesAsync(ct);

        if (autoValidate)
        {
            repository.AddReview(new ScriptReview
            {
                ScriptId = scriptId,
                UserId = userId,
                Action = ScriptReviewAction.Accepted,
                Comment = "Tự động duyệt khi Admin tạo câu.",
                ReviewedAt = clock.GetUtcNow()
            });
            await repository.SaveChangesAsync(ct);

            script.Status = ScriptStatus.Validated;
            await repository.SaveChangesAsync(ct);
        }

        if(contributionTaskId is {} submittedId && coordination!=null &&
            await _db.WorkTasks.AnyAsync(t=>t.TaskId==submittedId && (t.ParentTaskId!=null || t.CoordinationStage!=null),ct))
            await taskTracker.RefreshStatusAsync(submittedId,ct);
        if(submission!=null) await submission.CommitAsync(ct);
        return (await repository.GetWithReviewsAsync(scriptId, ct))!.ToDetail();
    }

    private static (string Cs, string Ve) RequireEditedPair(ReviewScriptRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.EditedCsContent) ||
            string.IsNullOrWhiteSpace(request.EditedViContent))
        {
            throw new UnprocessableException(
                "edited_pair_required",
                "Chọn Edited thì phải gửi cả câu chen tiếng Anh lẫn câu thuần Việt đã sửa — " +
                "lược đồ chỉ chấp nhận sửa theo cặp.");
        }

        return (request.EditedCsContent.Trim(), request.EditedViContent.Trim());
    }

    private static async Task<List<ImportScriptItem>> ReadItemsAsync(Stream file, int cap, CancellationToken ct)
    {
        try
        {
            // Copy giới hạn bởi RequestSizeLimit (20MB). Đọc từ buffer để phát hiện
            // array/single mà không giữ DOM JsonDocument + GetRawText gấp đôi bộ nhớ.
            await using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            var bytes = buffer.ToArray();

            if (bytes.Length == 0)
            {
                throw new UnprocessableException("empty_file", "File rỗng, không có gì để nhập.");
            }

            var offset = bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble) ? 3 : 0;
            var isArray = IsJsonArray(bytes.AsSpan(offset));
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = false };

            if (!isArray)
            {
                var single = JsonSerializer.Deserialize<ImportScriptItem>(bytes.AsSpan(offset), options)
                    ?? throw new UnprocessableException("invalid_json", "File không chứa câu nào.");
                if (cap < 1)
                    throw new UnprocessableException(
                        "import_too_large", $"File có hơn {cap} câu, vượt giới hạn {cap} câu mỗi lần nhập.");
                return [single];
            }

            // Streaming: đếm dần và chặn ngay khi vượt cap, không tải cả 100k vào DOM.
            var items = new List<ImportScriptItem>();
            await using var stream = new MemoryStream(bytes, offset, bytes.Length - offset, writable: false);
            await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable<ImportScriptItem>(stream, options, ct))
            {
                if (item is null) continue;
                items.Add(item);

                if (items.Count > cap)
                {
                    throw new UnprocessableException(
                        "import_too_large", $"File có hơn {cap} câu, vượt giới hạn {cap} câu mỗi lần nhập.");
                }
            }

            return items;
        }
        catch (UnprocessableException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new UnprocessableException("invalid_json", $"File không phải JSON hợp lệ: {ex.Message}");
        }
    }

    private static bool IsJsonArray(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n' || b == (byte)'\f')
                continue;
            return b == (byte)'[';
        }

        return false;
    }
}
