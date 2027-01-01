using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Repositories.Repositories;

public interface IScriptRepository
{
    /// <summary><paramref name="sort"/> rỗng (Field = null) là thứ tự mặc định.</summary>
    Task<(IReadOnlyList<Script> Items, int Total)> SearchAsync(
        ScriptStatus? status, string? domain, string? keyword,
        int page, int pageSize, SortSpec<ScriptSortField> sort, CancellationToken ct = default);

    Task<Script?> GetAsync(string id, CancellationToken ct = default);
    Task<Script?> GetForUpdateAsync(string id, CancellationToken ct = default);
    Task<Script?> GetWithReviewsAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// câu đã có lượt duyệt nội dung nào chưa. Dùng chặn duyệt lần thứ hai —
    /// mỗi câu chỉ một lượt (yêu cầu 2.3).
    /// </summary>
    Task<bool> HasAcceptedReviewAsync(string scriptId, CancellationToken ct = default);

    /// <summary>
    /// Câu đã có lượt duyệt nội dung (Accepted/Edited) trong VÒNG HIỆN TẠI chưa: lượt đóng dấu
    /// từ lần cuối câu bị ghi (<c>script.updated_at</c>) trở đi. Cùng mốc với trigger
    /// fn_script_validated_by_domain_reviewer ("after last reset"), nên câu bị đa số từ chối bản
    /// ghi vì lý do nội dung và quay về chờ duyệt thì lượt duyệt cũ không còn tính — nếu tính thì
    /// câu không bao giờ duyệt lại được (SR-16). Câu đã Validated có <c>updated_at</c> nhảy qua
    /// lượt duyệt vừa chốt nó, nên chặn lượt thứ hai ở trạng thái, không ở phép so này.
    /// </summary>
    Task<bool> HasReviewInCurrentRoundAsync(string scriptId, CancellationToken ct = default);

    /// <summary>
    /// Câu đã có trong kho chưa, so theo khoá chuẩn hoá: bỏ nhãn ngôn ngữ, gộp khoảng
    /// trắng, không phân biệt hoa thường.
    /// </summary>
    Task<bool> ContentExistsAsync(string csContent, CancellationToken ct = default);

    /// <summary>
    /// Lọc các khoá <see cref="CodeSwitchText.ComparisonKey"/> đã có câu tương ứng trong kho.
    /// Trả về chính các khoá đã khớp, không phải nội dung gốc.
    /// </summary>
    Task<HashSet<string>> FindExistingContentsAsync(IEnumerable<string> csContents, CancellationToken ct = default);

    Task<RoleName?> GetImporterRoleAsync(long userId, CancellationToken ct = default);
    Task<ImportBatch?> GetBatchAsync(long batchId, CancellationToken ct = default);

    Task<(IReadOnlyList<ImportBatch> Items, int Total)> ListBatchesAsync(
        int page, int pageSize, SortSpec<ImportBatchSortField> sort, CancellationToken ct = default);

    Task<Dictionary<long, (string? Domain, int Available, int InTask, int Recorded, int Locked)>> GetBatchInventoryAsync(
        IReadOnlyList<long> batchIds, CancellationToken ct = default);

    Task<Dictionary<long, (int Available, int InTask, int Recorded, int Locked)>> GetWaveInventoryAsync(
        IReadOnlyList<long> waveIds, CancellationToken ct = default);

    Task<List<ImportBatch>> GetBatchesForMergeAsync(IReadOnlyList<long> batchIds, CancellationToken ct = default);

    Task<List<Script>> GetAvailableScriptsByBatchIdsAsync(IReadOnlyList<long> batchIds, int? limit = null, CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetScriptIdsByBatchAsync(long batchId, CancellationToken ct = default);

    /// <summary>Script đã có bản ghi âm nào chưa — dùng để chặn sửa nội dung sau khi đã thu.</summary>
    Task<bool> HasRecordingsAsync(string scriptId, CancellationToken ct = default);
    Task<bool> HasFreeBatchMembershipAsync(string scriptId, CancellationToken ct = default);

    Task<List<Script>> GetReportReplacementCandidatesAsync(
        string scriptId, long speakerId, string domain, int count, CancellationToken ct = default);

    /// <summary>các bản ghi của CHÍNH người đọc này.</summary>
    Task<List<Recording>> GetRecordingsOfSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default);

    /// <summary>
    /// câu đã có người KHÁC đọc và bản ghi chưa trượt QC. Chỉ để tham khảo — nhiều
    /// Speaker được thu cùng câu, bản của người khác không chặn.
    /// </summary>
    Task<bool> IsRecordedByOtherAsync(string scriptId, long speakerId, CancellationToken ct = default);

    /// <summary>Gọi hàm fn_generate_script_id của database để lấy mã đúng chuẩn s_ + 9 hoặc 12 chữ số.</summary>
    Task<bool> HasInactiveImportDomainAsync(string[] codes, CancellationToken ct);

    Task<List<string>> GenerateIdsAsync(int[] counts, string[] domains, int[] relations, CancellationToken ct);

    Task<string> GenerateIdAsync(
        int enWordCount, string domain, ScriptRelation relation, CancellationToken ct = default);

    Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginTransactionIfNeededAsync(
        CancellationToken ct = default);

    Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginTransactionAsync(
        CancellationToken ct = default);

    void Add(Script script);
    void AddReview(ScriptReview review);
    void AddBatch(ImportBatch batch);
    void UpdateBatch(ImportBatch batch);
    void RemoveBatch(ImportBatch batch);
    void Remove(Script script);
    void AddWords(IEnumerable<ScriptWord> words);
    void RemoveWords(IEnumerable<ScriptWord> words);

    /// <summary>
    /// Xoá các bảng con của câu không có ON DELETE CASCADE: script_review, script_proposal
    /// và task_script. script_word + script_queue đã cascade ở database.
    /// </summary>
    Task DeleteRelatedAsync(string scriptId, CancellationToken ct = default);

    void ClearTracked();

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public class ScriptRepository(CodeSwitchLabelDbContext db) : IScriptRepository
{
    public async Task<(IReadOnlyList<Script> Items, int Total)> SearchAsync(
        ScriptStatus? status, string? domain, string? keyword,
        int page, int pageSize, SortSpec<ScriptSortField> sort, CancellationToken ct = default)
    {
        var query = db.Scripts.AsNoTracking();

        if (status.HasValue) query = query.Where(s => s.Status == status.Value);
        if (domain is not null) query = query.Where(s => s.Domain == domain);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var needle = keyword.Trim();

            // Tìm trên cả câu chen tiếng Anh lẫn câu thuần Việt. ILike dịch thẳng ra
            // toán tử ILIKE của PostgreSQL nên không phải hạ chữ thường cả cột.
            query = query.Where(s =>
                EF.Functions.ILike(s.CsContent, $"%{needle}%") ||
                EF.Functions.ILike(s.ViContent, $"%{needle}%"));
        }

        var total = await query.CountAsync(ct);

        // nhánh cuối là thứ tự cũ (mới nhất trước). Mọi nhánh đều nối scriptId
        // ở ngoài switch để trang sau không lặp dòng khi cột sắp xếp bằng nhau.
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
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<Script?> GetAsync(string id, CancellationToken ct = default) =>
        db.Scripts.AsNoTracking()
            .Include(s => s.Words.OrderBy(w => w.WordPosition))
            .FirstOrDefaultAsync(s => s.ScriptId == id, ct);

    public async Task<Script?> GetForUpdateAsync(string id, CancellationToken ct = default)
    {
        // SQL thô vì LINQ không diễn đạt được FOR UPDATE (cùng cách ReviewRepository).
        // Câu lệnh chỉ có tác dụng khoá khi caller đang ở trong một transaction.
        var rows = await db.Scripts
            .FromSqlInterpolated($"SELECT * FROM script WHERE script_id = {id} FOR UPDATE")
            .Include(s => s.Words)
            .ToListAsync(ct);

        return rows.FirstOrDefault();
    }

    public Task<Script?> GetWithReviewsAsync(string id, CancellationToken ct = default) =>
        db.Scripts
            .AsNoTracking()
            .Include(s => s.Words.OrderBy(w => w.WordPosition))
            .Include(s => s.Reviews.OrderByDescending(r => r.ReviewedAt))
                .ThenInclude(r => r.ErrorReason)
            .FirstOrDefaultAsync(s => s.ScriptId == id, ct);

    public Task<bool> HasAcceptedReviewAsync(string scriptId, CancellationToken ct = default) =>
        db.ScriptReviews.AsNoTracking().AnyAsync(
            r => r.ScriptId == scriptId &&
                 (r.Action == ScriptReviewAction.Accepted || r.Action == ScriptReviewAction.Edited), ct);

    public Task<bool> HasReviewInCurrentRoundAsync(string scriptId, CancellationToken ct = default) =>
        db.ScriptReviews.AsNoTracking().AnyAsync(
            r => r.ScriptId == scriptId &&
                 (r.Action == ScriptReviewAction.Accepted || r.Action == ScriptReviewAction.Edited) &&
                 r.ReviewedAt >= r.Script.UpdatedAt, ct);

    public async Task<bool> ContentExistsAsync(string csContent, CancellationToken ct = default) =>
        (await FindExistingContentsAsync([csContent], ct)).Count > 0;

    public async Task<HashSet<string>> FindExistingContentsAsync(
        IEnumerable<string> csContents, CancellationToken ct = default)
    {
        var wanted = csContents
            .Select(CodeSwitchText.ComparisonKey)
            .ToHashSet(StringComparer.Ordinal);

        if (wanted.Count == 0) return [];

        // Read hits and invalidated rows from one MVCC snapshot. No caller can miss
        // a legacy or externally edited script while its key is being rebuilt.
        var keys = wanted.ToArray();
        var rows = await db.Database.SqlQuery<LookupRow>($"""
            SELECT NULL::varchar AS "Id", comparison_key AS "Text", NULL::text AS "Version"
            FROM script_lookup WHERE comparison_key = ANY({keys})
            UNION ALL
            SELECT k.script_id, s.cs_content, k.xmin::text
            FROM script_lookup k JOIN script s USING (script_id)
            WHERE k.comparison_key IS NULL
            """).ToListAsync(ct);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<(string Id, string Key, string Version)>();
        foreach (var row in rows)
        {
            var key = row.Id == null ? row.Text : CodeSwitchText.ComparisonKey(row.Text);
            if (wanted.Contains(key)) found.Add(key);
            if (row.Id != null) missing.Add((row.Id, key, row.Version!));
        }

        if (missing.Count != 0 && InteractiveReads.OutsideTransaction(db))
            await StoreKeysAsync(missing, ct);
        return found;
    }

    // V84 leaves existing scripts pending. Process bounded pages before accepting traffic.
    // The lookup query also handles concurrent inserts and rows skipped due to a writer.
    public async Task BackfillLookupAsync(CancellationToken ct)
    {
        var cursor = string.Empty;
        while (true)
        {
            var rows = await db.Database.SqlQuery<LookupRow>($"""
                SELECT k.script_id AS "Id", s.cs_content AS "Text", k.xmin::text AS "Version"
                FROM script_lookup k JOIN script s USING (script_id)
                WHERE k.comparison_key IS NULL AND k.script_id > {cursor}
                ORDER BY k.script_id LIMIT 4096
                """).ToListAsync(ct);
            if (rows.Count == 0) break;
            await StoreKeysAsync(rows.Select(row =>
                (row.Id!, CodeSwitchText.ComparisonKey(row.Text), row.Version!)), ct);
            cursor = rows[^1].Id!;
        }
    }

    private async Task StoreKeysAsync(IEnumerable<(string Id, string Key, string Version)> missing,
        CancellationToken ct)
    {
        // Avoid waiting behind writers and never overwrite a later invalidation.
        foreach (var batch in missing.Chunk(4096))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH pending AS (
                    SELECT k.script_id, v.key FROM script_lookup k
                    JOIN unnest({batch.Select(x => x.Id).ToArray()}::text[],
                                {batch.Select(x => x.Key).ToArray()}::text[],
                                {batch.Select(x => x.Version).ToArray()}::text[])
                         AS v(id,key,version) ON v.id=k.script_id AND v.version=k.xmin::text
                    WHERE k.comparison_key IS NULL FOR UPDATE OF k SKIP LOCKED
                )
                UPDATE script_lookup k SET comparison_key=p.key
                FROM pending p WHERE k.script_id=p.script_id
                """, ct);
        }
    }

    public Task<RoleName?> GetImporterRoleAsync(long userId, CancellationToken ct = default) =>
        db.AppUsers.Where(user => user.UserId == userId)
            .Select(user => (RoleName?)user.Role.RoleName).SingleOrDefaultAsync(ct);

    public Task<ImportBatch?> GetBatchAsync(long batchId, CancellationToken ct = default) =>
        db.ImportBatches.AsNoTracking().Include(b => b.MergedIntoBatch).FirstOrDefaultAsync(b => b.BatchId == batchId, ct);

    public async Task<(IReadOnlyList<ImportBatch> Items, int Total)> ListBatchesAsync(
        int page, int pageSize, SortSpec<ImportBatchSortField> sort, CancellationToken ct = default)
    {
        var query = db.ImportBatches.AsNoTracking().Include(b => b.MergedIntoBatch);
        var total = await query.CountAsync(ct);

        var ordered = sort.Field switch
        {
            ImportBatchSortField.BatchId => sort.Descending
                ? query.OrderByDescending(b => b.BatchId)
                : query.OrderBy(b => b.BatchId),
            ImportBatchSortField.CreatedAt => sort.Descending
                ? query.OrderByDescending(b => b.CreatedAt)
                : query.OrderBy(b => b.CreatedAt),
            ImportBatchSortField.BatchName => sort.Descending
                ? query.OrderByDescending(b => b.BatchName)
                : query.OrderBy(b => b.BatchName),
            ImportBatchSortField.FileName => sort.Descending
                ? query.OrderByDescending(b => b.FileName)
                : query.OrderBy(b => b.FileName),
            ImportBatchSortField.ScriptCount => sort.Descending
                ? query.OrderByDescending(b => b.ScriptCount)
                : query.OrderBy(b => b.ScriptCount),
            _ => query.OrderByDescending(b => b.BatchId)
        };

        var items = await ordered
            .ThenBy(b => b.BatchId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<Dictionary<long, (string? Domain, int Available, int InTask, int Recorded, int Locked)>> GetBatchInventoryAsync(
        IReadOnlyList<long> batchIds, CancellationToken ct = default)
    {
        if (batchIds.Count == 0) return [];

        var rows = await db.Scripts.AsNoTracking()
            .Where(s => s.ImportBatchId != null && batchIds.Contains(s.ImportBatchId.Value))
            .Select(s => new
            {
                BatchId = s.ImportBatchId!.Value,
                s.Domain,
                s.Status,
                HasRecorded = s.Recordings.Any(r => r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview),
                HasReported = s.TaskScripts.Any(ts => ts.Status == TaskScriptStatus.Reported && ts.Task.Status == WorkTaskStatus.InProgress),
                HasActiveTask = s.TaskScripts.Any(ts =>
                    ts.Task.Status == WorkTaskStatus.InProgress &&
                    ts.Task.TaskType == TaskType.Recording &&
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped))
            })
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.BatchId)
            .ToDictionary(g => g.Key, g =>
            {
                var domain = g.Select(x => x.Domain).FirstOrDefault();
                var recorded = g.Count(x => x.HasRecorded);
                var locked = g.Count(x => !x.HasRecorded && (x.Status != ScriptStatus.Validated || x.HasReported));
                var inTask = g.Count(x => !x.HasRecorded && x.Status == ScriptStatus.Validated && !x.HasReported && x.HasActiveTask);
                var available = g.Count(x => !x.HasRecorded && x.Status == ScriptStatus.Validated && !x.HasReported && !x.HasActiveTask);
                return (domain, available, inTask, recorded, locked);
            });
    }

    public async Task<Dictionary<long, (int Available, int InTask, int Recorded, int Locked)>> GetWaveInventoryAsync(
        IReadOnlyList<long> waveIds, CancellationToken ct = default)
    {
        if (waveIds.Count == 0) return [];

        var rows = await db.Scripts.AsNoTracking()
            .Where(s => s.WaveId != null && waveIds.Contains(s.WaveId.Value))
            .Select(s => new
            {
                WaveId = s.WaveId!.Value,
                s.Status,
                HasRecorded = s.Recordings.Any(r => r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview),
                HasReported = s.TaskScripts.Any(ts => ts.Status == TaskScriptStatus.Reported && ts.Task.Status == WorkTaskStatus.InProgress),
                HasActiveTask = s.TaskScripts.Any(ts =>
                    ts.Task.Status == WorkTaskStatus.InProgress && ts.Task.TaskType == TaskType.Recording &&
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Skipped))
            })
            .ToListAsync(ct);

        return rows.GroupBy(r => r.WaveId).ToDictionary(g => g.Key, g =>
        {
            var recorded = g.Count(x => x.HasRecorded);
            var locked = g.Count(x => !x.HasRecorded && (x.Status != ScriptStatus.Validated || x.HasReported));
            var inTask = g.Count(x => !x.HasRecorded && x.Status == ScriptStatus.Validated && !x.HasReported && x.HasActiveTask);
            var available = g.Count(x => !x.HasRecorded && x.Status == ScriptStatus.Validated && !x.HasReported && !x.HasActiveTask);
            return (available, inTask, recorded, locked);
        });
    }

    public Task<List<ImportBatch>> GetBatchesForMergeAsync(IReadOnlyList<long> batchIds, CancellationToken ct = default) =>
        db.ImportBatches.Where(b => batchIds.Contains(b.BatchId)).ToListAsync(ct);

    public async Task<List<Script>> GetAvailableScriptsByBatchIdsAsync(
        IReadOnlyList<long> batchIds, int? limit = null, CancellationToken ct = default)
    {
        var query = db.Scripts
            .Where(s => s.ImportBatchId != null && batchIds.Contains(s.ImportBatchId.Value))
            .Where(s => s.Status == ScriptStatus.Validated)
            .Where(s => !s.Recordings.Any(r => r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview))
            .Where(s => !s.TaskScripts.Any(ts =>
                ts.Task.Status == WorkTaskStatus.InProgress &&
                ts.Task.TaskType == TaskType.Recording &&
                (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Reported || ts.Status == TaskScriptStatus.Skipped)))
            .OrderBy(s => s.ScriptId);

        return limit.HasValue
            ? await query.Take(limit.Value).ToListAsync(ct)
            : await query.ToListAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetScriptIdsByBatchAsync(long batchId, CancellationToken ct = default) =>
        await db.Scripts.AsNoTracking()
            .Where(s => s.ImportBatchId == batchId)
            .OrderBy(s => s.ScriptId)
            .Select(s => s.ScriptId)
            .ToListAsync(ct);

    public Task<bool> HasRecordingsAsync(string scriptId, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking().AnyAsync(r => r.ScriptId == scriptId, ct);

    public Task<bool> HasFreeBatchMembershipAsync(string scriptId, CancellationToken ct = default) =>
        db.FreeBatchScripts.AsNoTracking().AnyAsync(x => x.ScriptId == scriptId, ct);

    public Task<List<Script>> GetReportReplacementCandidatesAsync(
        string scriptId, long speakerId, string domain, int count, CancellationToken ct = default) =>
        db.Scripts.AsNoTracking()
            .Where(s => s.ScriptId != scriptId && s.Status == ScriptStatus.Validated && s.Domain == domain)
            .Where(s => !s.Proposals.Any(p => p.Status == ProposalStatus.Pending))
            .Where(s => !s.Recordings.Any(r => r.SpeakerId == speakerId &&
                (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved)))
            // Câu đang nằm trong một task thu âm còn chạy không phải hàng thay thế tự do.
            .Where(s => !s.TaskScripts.Any(ts =>
                ts.Task.TaskType == TaskType.Recording &&
                ts.Task.Status != WorkTaskStatus.Cancelled &&
                ts.Status != TaskScriptStatus.Rejected))
            .OrderBy(s => s.CreatedAt)
            .ThenBy(s => s.ScriptId)
            .Take(count)
            .ToListAsync(ct);

    public Task<List<Recording>> GetRecordingsOfSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking()
            .Where(r => r.ScriptId == scriptId && r.SpeakerId == speakerId)
            .ToListAsync(ct);

    public Task<bool> IsRecordedByOtherAsync(string scriptId, long speakerId, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking().AnyAsync(
            r => r.ScriptId == scriptId &&
                 r.SpeakerId != speakerId &&
                 r.Status != RecordingStatus.QcFailed &&
                 r.Status != RecordingStatus.Rejected, ct);

    public async Task<bool> HasInactiveImportDomainAsync(string[] codes, CancellationToken ct)
    {
        var active = await db.Database.SqlQuery<string>($"""
            SELECT code AS "Value" FROM domain WHERE is_active AND code = ANY({codes})
            ORDER BY code FOR SHARE
            """).ToListAsync(ct);
        return active.Count != codes.Length;
    }

    public Task<List<string>> GenerateIdsAsync(int[] counts, string[] domains, int[] relations, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""
            SELECT fn_generate_script_id(n, domain_code, relation) AS "Value"
            FROM unnest({counts}, {domains}, {relations}) WITH ORDINALITY AS inputs(n, domain_code, relation, pos)
            ORDER BY pos
            """).ToListAsync(ct);

    private sealed record LookupRow(string? Id, string Text, string? Version);

    public async Task<string> GenerateIdAsync(
        int enWordCount, string domain, ScriptRelation relation, CancellationToken ct = default)
    {
        // Số thứ tự nằm trong một sequence của database, nên phải để database sinh mã.
        return await db.Database
            .SqlQuery<string>(
                $"""SELECT fn_generate_script_id({enWordCount}, {domain}, {(int)relation}) AS "Value" """)
            .SingleAsync(ct);
    }

    public void Add(Script script) => db.Scripts.Add(script);
    public void AddReview(ScriptReview review) => db.ScriptReviews.Add(review);
    public void AddBatch(ImportBatch batch) => db.ImportBatches.Add(batch);
    public void UpdateBatch(ImportBatch batch) => db.ImportBatches.Update(batch);
    public void RemoveBatch(ImportBatch batch) => db.ImportBatches.Remove(batch);
    public void Remove(Script script) => db.Scripts.Remove(script);
    public void AddWords(IEnumerable<ScriptWord> words) => db.ScriptWords.AddRange(words);
    public void RemoveWords(IEnumerable<ScriptWord> words) => db.ScriptWords.RemoveRange(words);
    public void ClearTracked() => db.ChangeTracker.Clear();

    public async Task DeleteRelatedAsync(string scriptId, CancellationToken ct = default)
    {
        await db.ScriptReviews.Where(r => r.ScriptId == scriptId).ExecuteDeleteAsync(ct);
        await db.ScriptProposals.Where(p => p.ScriptId == scriptId).ExecuteDeleteAsync(ct);
        await db.TaskScripts.Where(ts => ts.ScriptId == scriptId).ExecuteDeleteAsync(ct);
    }

    public async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginTransactionIfNeededAsync(
        CancellationToken ct = default) =>
        db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

    public Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginTransactionAsync(
        CancellationToken ct = default) =>
        db.Database.BeginTransactionAsync(ct);

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}
