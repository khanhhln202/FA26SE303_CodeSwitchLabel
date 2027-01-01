using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodeSwitchLabel.Repositories.Repositories;

public interface IRecordingRepository
{
    Task<bool> LockAndCheckDatasetMembershipAsync(string scriptId, CancellationToken ct);
    /// <summary>
    /// chuyển mọi bản ghi của cặp câu sang rejected — dùng cho nút
    /// "Xóa hoàn toàn". Trả về số bản bị đổi.
    /// </summary>
    Task<int> MarkAllRejectedAsync(string scriptId, CancellationToken ct = default);

    /// <summary>Null khi đã có transaction bao ngoài; người gọi chỉ commit transaction tự mở.</summary>
    Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct = default);

    Task<Recording?> GetAsync(string recordingId, CancellationToken ct = default);

    /// <summary>
    /// Lần thu đang hiệu lực của một biến thể cho MỘT Speaker — bản chờ duyệt hoặc đã đạt.
    /// Null nghĩa là biến thể đó đang trống với Speaker này. Speaker khác có bản riêng.
    /// Trả về thực thể CÓ theo dõi thay đổi: người gọi sửa trạng thái rồi lưu.
    /// </summary>
    Task<Recording?> GetActiveTakeAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default);

    /// <summary>
    /// Bản đang hiệu lực, khoá dòng bằng <c>FOR UPDATE</c>. Dùng khi thu lại: bản cũ bị
    /// chuyển sang rejected trong cùng transaction với bản mới nên người duyệt không chen được.
    /// </summary>
    Task<Recording?> LockActiveTakeAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default);

    /// <summary>Bản ghi đã nằm trong dataset released/archived — không được thu lại nữa.</summary>
    Task<bool> IsInLockedDatasetAsync(string recordingId, CancellationToken ct = default);

    /// <summary><paramref name="sort"/> rỗng (Field = null) là thứ tự mặc định.</summary>
    Task<(IReadOnlyList<Recording> Items, int Total)> SearchAsync(
        long? speakerId, string? scriptId, RecordingStatus? status,
        DateTimeOffset? from, DateTimeOffset? to, string? domain,
        int page, int pageSize, SortSpec<RecordingSortField> sort, CancellationToken ct = default,
        long? waveId = null, long? taskId = null);

    /// <summary>Đã có bản đang chờ duyệt hoặc đã đạt của CHÍNH Speaker này cho biến thể chưa.</summary>
    Task<bool> HasActiveRecordingAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default);

    /// <summary>Số lần Speaker này đã thu cho (cặp câu, biến thể) — lần thu mới là số này cộng một.</summary>
    Task<int> CountTakesAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default);

    /// <summary>Gọi hàm fn_generate_recording_id của database.</summary>
    Task<string> GenerateIdAsync(
        string scriptId, SentenceVariant variant, int take, long speakerId,
        CancellationToken ct = default);

    /// <summary>
    /// Task thu âm được yêu cầu, nếu cặp câu đã ghim cho chính Speaker trong task đó.
    /// Task đã hoàn thành vẫn cho phép thu lại.
    /// </summary>
    Task<long?> FindRecordableTaskIdAsync(
        long requestedTaskId, long speakerId, string scriptId, CancellationToken ct = default);

    /// <summary>
    /// Task thu âm đã ghim cặp câu cho Speaker, dùng khi người gọi không gửi taskId.
    /// </summary>
    Task<long?> FindOwnTaskContainingScriptAsync(
        long speakerId, string scriptId, CancellationToken ct = default);

    void Add(Recording recording);

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public class RecordingRepository(CodeSwitchLabelDbContext db, InteractiveReads? reads = null) : IRecordingRepository
{
    public async Task<bool> LockAndCheckDatasetMembershipAsync(string scriptId, CancellationToken ct)
    {
        // Match release lock order. A separate statement sees releases committed while waiting.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT recording_id FROM recording WHERE script_id = {scriptId}
            ORDER BY recording_id FOR UPDATE
            """, ct);
        return await db.DatasetRecordings.AnyAsync(dr => dr.Recording.ScriptId == scriptId &&
            (dr.Dataset.Status == DatasetStatus.Released || dr.Dataset.Status == DatasetStatus.Archived), ct);
    }

    /// <summary>
    /// ExecuteUpdate nên không nạp hàng: không cần đọc file audio hay review của bản
    /// ghi, chỉ cần đổi cột trạng thái.
    /// </summary>
    public Task<int> MarkAllRejectedAsync(string scriptId, CancellationToken ct = default) =>
        db.Recordings
            .Where(r => r.ScriptId == scriptId && r.Status != RecordingStatus.Rejected)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RecordingStatus.Rejected), ct);

    public async Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct = default) =>
        db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

    public Task<Recording?> GetActiveTakeAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default) =>
        db.Recordings.FirstOrDefaultAsync(
            r => r.ScriptId == scriptId &&
                 r.SentenceVariant == variant &&
                 r.SpeakerId == speakerId &&
                 (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved),
            ct);

    public Task<Recording?> LockActiveTakeAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default)
    {
        var variantName = SnakeCaseNaming.ToSnakeCase(variant.ToString());

        // SQL thô vì LINQ không diễn đạt được FOR UPDATE. Bản ghi có thể đã bị Reviewer
        // đổi trạng thái trong lúc chờ khoá, nên điều kiện status nằm ngay trong câu SELECT.
        return db.Recordings.FromSqlInterpolated($"""
            SELECT * FROM recording
            WHERE script_id = {scriptId}
              AND sentence_variant = CAST({variantName} AS sentence_variant)
              AND speaker_id = {speakerId}
              AND status IN ('pending_review','approved')
            FOR UPDATE
            """).SingleOrDefaultAsync(ct);
    }

    public Task<bool> IsInLockedDatasetAsync(
        string recordingId, CancellationToken ct = default) =>
        db.DatasetRecordings.AsNoTracking().AnyAsync(dr =>
            dr.RecordingId == recordingId &&
            (dr.Dataset.Status == DatasetStatus.Released || dr.Dataset.Status == DatasetStatus.Archived), ct);

    public Task<Recording?> GetAsync(string recordingId, CancellationToken ct = default) =>
        reads != null && InteractiveReads.OutsideTransaction(db) ? reads.RecordingAsync(recordingId, ct) :
        db.Recordings.AsNoTracking().FirstOrDefaultAsync(r => r.RecordingId == recordingId, ct);

    public async Task<(IReadOnlyList<Recording> Items, int Total)> SearchAsync(
        long? speakerId, string? scriptId, RecordingStatus? status,
        DateTimeOffset? from, DateTimeOffset? to, string? domain,
        int page, int pageSize, SortSpec<RecordingSortField> sort, CancellationToken ct = default,
        long? waveId = null, long? taskId = null)
    {
        if (waveId == null && taskId == null && reads != null && speakerId is long owner && db.Database.CurrentTransaction == null
            && System.Transactions.Transaction.Current == null && page > 0 && pageSize is > 0 and <= 100
            && string.IsNullOrWhiteSpace(scriptId) && string.IsNullOrWhiteSpace(domain)
            && status == null && from == null && to == null
            && (sort.Field == null || (sort.Field == RecordingSortField.RecordedAt && sort.Descending)))
            return await reads.HistoryAsync(owner, page, pageSize, ct);

        var query = db.Recordings.AsNoTracking();

        if (waveId.HasValue) query = query.Where(r => r.Task != null && r.Task.WaveId == waveId.Value);
        if (taskId.HasValue) query = query.Where(r => r.TaskId == taskId.Value);
        if (speakerId.HasValue) query = query.Where(r => r.SpeakerId == speakerId.Value);
        if (!string.IsNullOrWhiteSpace(scriptId)) query = query.Where(r => r.ScriptId == scriptId);
        if (status.HasValue) query = query.Where(r => r.Status == status.Value);
        if (from.HasValue) query = query.Where(r => r.RecordedAt >= from.Value);
        if (to.HasValue) query = query.Where(r => r.RecordedAt < to.Value);
        if (!string.IsNullOrWhiteSpace(domain)) query = query.Where(r => r.Script.Domain == domain);

        var total = await query.CountAsync(ct);

        // nhánh cuối là thứ tự cũ (bản ghi mới nhất trước).
        var ordered = sort.Field switch
        {
            RecordingSortField.RecordingId => sort.Descending
                ? query.OrderByDescending(r => r.RecordingId)
                : query.OrderBy(r => r.RecordingId),
            RecordingSortField.RecordedAt => sort.Descending
                ? query.OrderByDescending(r => r.RecordedAt)
                : query.OrderBy(r => r.RecordedAt),
            RecordingSortField.Status => sort.Descending
                ? query.OrderByDescending(r => r.Status)
                : query.OrderBy(r => r.Status),
            RecordingSortField.ScriptId => sort.Descending
                ? query.OrderByDescending(r => r.ScriptId)
                : query.OrderBy(r => r.ScriptId),
            RecordingSortField.DurationSec => sort.Descending
                ? query.OrderByDescending(r => r.DurationSec)
                : query.OrderBy(r => r.DurationSec),
            _ => query.OrderByDescending(r => r.RecordedAt)
        };

        var items = await ordered
            .ThenBy(r => r.RecordingId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<bool> HasActiveRecordingAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking().AnyAsync(r =>
            r.ScriptId == scriptId &&
            r.SentenceVariant == variant &&
            r.SpeakerId == speakerId &&
            (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved), ct);

    public Task<int> CountTakesAsync(
        string scriptId, SentenceVariant variant, long speakerId, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking()
            .CountAsync(r => r.ScriptId == scriptId &&
                             r.SentenceVariant == variant &&
                             r.SpeakerId == speakerId, ct);

    public async Task<string> GenerateIdAsync(
        string scriptId, SentenceVariant variant, int take, long speakerId,
        CancellationToken ct = default)
    {
        var variantName = SnakeCaseNaming.ToSnakeCase(variant.ToString());

        return await db.Database
            .SqlQuery<string>(
                $"""SELECT fn_generate_recording_id({scriptId}, CAST({variantName} AS sentence_variant), {take}, {speakerId}) AS "Value" """)
            .SingleAsync(ct);
    }

    public Task<long?> FindRecordableTaskIdAsync(
        long requestedTaskId, long speakerId, string scriptId, CancellationToken ct = default) =>
        FindRecordableTasks(speakerId, scriptId)
            .Where(t => t.TaskId == requestedTaskId)
            .Select(t => (long?)t.TaskId)
            .FirstOrDefaultAsync(ct);

    public Task<long?> FindOwnTaskContainingScriptAsync(
        long speakerId, string scriptId, CancellationToken ct = default) =>
        FindRecordableTasks(speakerId, scriptId)
            .OrderByDescending(t=>t.ParentTaskId!=null)
            .ThenBy(t => t.Deadline ?? DateTimeOffset.MaxValue)
            .ThenBy(t => t.TaskId)
            .Select(t => (long?)t.TaskId)
            .FirstOrDefaultAsync(ct);

    private IQueryable<WorkTask> FindRecordableTasks(long speakerId, string scriptId) =>
        db.WorkTasks
            .AsNoTracking()
            .Where(t => t.TaskType == TaskType.Recording && t.Status != WorkTaskStatus.Cancelled)
            .Where(t => t.Assignments.Any(a =>
                a.UserId == speakerId &&
                (a.AssignmentStatus == AssignmentStatus.Active ||
                 a.AssignmentStatus == AssignmentStatus.Completed)))
            .Where(t => t.TaskScripts.Any(ts =>
                ts.ScriptId == scriptId &&
                ts.AssigneeUserId == speakerId &&
                ts.Status != TaskScriptStatus.Rejected &&
                ts.Status != TaskScriptStatus.Buffer &&
                ts.Status != TaskScriptStatus.Reported));

    public void Add(Recording recording) => db.Recordings.Add(recording);

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}
