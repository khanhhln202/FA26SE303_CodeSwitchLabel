using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodeSwitchLabel.Repositories.Repositories;

/// <summary>Tiến độ task Review/Contribution/Video của Reviewer; Video đếm hoàn tất cả hai bước.</summary>
public record ReviewTaskProgress(
    long TaskId, string? Description, int TargetQty, int Done, DateTimeOffset? Deadline,
    TaskType TaskType = TaskType.Review, string? Stage = null,
    long? RecordingTaskId = null, long? ContributionTaskId = null, long? RetakeRootId = null);

/// <summary>
/// Một hàng trong danh sách bản ghi của task duyệt. Chỉ mang con số lượt đã có và cờ
/// "người đang xem đã duyệt chưa" — KHÔNG mang quyết định của ai, vì mọi lượt đều duyệt mù.
/// </summary>
public record TaskReviewPairKey(long SpeakerId, string ScriptId);

public record TaskReviewRow(
    string RecordingId,
    long SpeakerId,
    string ScriptId,
    SentenceVariant SentenceVariant,
    string ScriptTagged,
    decimal DurationSec,
    RecordingStatus Status,
    TaskRecordingStatus QueueStatus,
    int ReviewsDone,
    bool MyReviewDone, bool WithinQuota);

/// <summary>
/// Bản ghi của một cặp câu, rút gọn để dựng nhanh danh sách hai bản cạnh nhau.
///
/// Một biến thể có thể có NHIỀU dòng (bản cũ trượt QC / bị bỏ audio rồi thu lại `_t2`),
/// nên kèm <see cref="RecordedAt"/> để người gọi chọn lần thu MỚI NHẤT thay vì lấy đại một dòng.
/// </summary>
public record RecordingSummaryRow(
    string RecordingId,
    long SpeakerId,
    string ScriptId,
    SentenceVariant SentenceVariant,
    string ScriptTagged,
    RecordingStatus Status,
    DateTimeOffset RecordedAt,
    int ReviewsDone,
    bool MyReviewDone, bool InQueue);

public interface IReviewRepository
{
    Task<bool> IsReviewStageBlockedAsync(long taskId, CancellationToken ct);
    Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct = default);

    /// <summary>
    /// Đọc và KHOÁ hàng bản ghi tới hết transaction. Hai Reviewer bấm duyệt cùng lúc thì
    /// người sau phải đợi, rồi đọc lại và thấy vòng đó đã có người làm.
    /// Phải gọi bên trong một transaction.
    /// </summary>
    Task<Recording?> LockRecordingAsync(string recordingId, CancellationToken ct = default);

    Task<List<Review>> GetReviewsAsync(string recordingId, CancellationToken ct = default);

    /// <summary>Trạng thái mới nhất dưới database, sau khi trigger chốt theo đa số.</summary>
    Task<RecordingStatus> GetRecordingStatusAsync(string recordingId, CancellationToken ct = default);

    Task<List<RejectionReason>> GetReasonsByCodesAsync(string[] codes, CancellationToken ct = default);

    /// <summary>
    /// Task duyệt đang giao cho người này và còn nhận việc (chưa huỷ).     /// task đã đủ chỉ tiêu (Completed) vẫn duyệt thêm được — KPI không chặn.
    /// </summary>
    Task<bool> IsPairAlreadyRejectedAsync(long taskId, long reviewerId, string recordingId, CancellationToken ct);
    Task<bool> IsActiveReviewTaskOfAsync(long taskId, long reviewerId, CancellationToken ct = default);

    /// <summary>Task duyệt từng giao cho người này (kể cả đã đóng) — dùng cho xem lại read-only.</summary>
    Task<bool> IsReviewTaskOfAsync(long taskId, long reviewerId, CancellationToken ct = default);

    /// <summary>Task video còn được giao cho reviewer qua cả hai bước video.</summary>
    Task<bool> IsVideoReviewTaskOfAsync(long taskId, long reviewerId, CancellationToken ct = default);

    /// <summary>Các task duyệt cùng nhóm thu lại (Retake) với task này, kể cả đã quá hạn hoặc khác giai đoạn.</summary>
    Task<List<ReviewTaskProgress>> GetRetakeGroupAsync(
        long taskId, long reviewerId, CancellationToken ct = default);

    Task<TaskRecording?> GetQueuedTaskRecordingAsync(
        long taskId, long reviewerId, string recordingId, CancellationToken ct = default);

    Task<List<TaskRecording>> GetQueuedItemsAsync(string recordingId, CancellationToken ct = default);

    /// <summary>
    /// Trong số người đang nhận task này, còn ai được duyệt bản ghi đó nữa không: không phải
    /// người thu, và chưa duyệt lần nào. Dùng để biết lô đã hết việc với bản ghi này chưa.
    ///
    /// Trigger của lược đồ không cho giao task duyệt cho người có vai Speaker, nên vế "không
    /// phải người thu" là lưới chắn cho trường hợp đổi vai sau khi đã giao, không phải đường
    /// chạy thường.
    /// </summary>
    Task<bool> HasEligibleReviewerLeftAsync(
        long taskId, string recordingId, long speakerId, CancellationToken ct = default);

    /// <summary>
    /// Bản ghi tiếp theo người này được duyệt: còn chờ duyệt, không phải bản của chính mình,
    /// mình chưa duyệt lần nào, và chưa đủ số vòng yêu cầu.
    /// </summary>
    /// <param name="hideTiesNewerThan">
    /// Bỏ qua thế hoà 1–1 có lượt duyệt gần nhất mới hơn mốc này — máy duyệt đang lo chúng.
    /// Null là không bỏ qua bản nào. Xem <c>ReviewRules.HideTiesNewerThan</c>.
    /// PHẢI truyền cùng giá trị với <see cref="GetTaskReviewRowsAsync"/>, nếu không nút
    /// "bản tiếp theo" sẽ phát ra đúng thứ danh sách vừa giấu đi.
    /// </param>
    Task<Recording?> GetNextForReviewerAsync(
        long reviewerId, long? taskId, long? speakerId, bool random,
        int roundsRequired, DateTimeOffset? hideTiesNewerThan, CancellationToken ct = default);

    /// <summary>Một bản ghi kèm câu của nó, để Reviewer mở thẳng bản chọn từ danh sách.</summary>
    Task<Recording?> GetWithScriptAsync(string recordingId, CancellationToken ct = default);

    /// <summary>
    /// Các bản ghi nằm trong một task duyệt, phân trang. Người gọi phải tự kiểm task đó có đang
    /// giao cho người này không — ở đây không kiểm quyền.
    /// </summary>
    /// <param name="sort">rỗng (Field = null) là thứ tự mặc định.</param>
    /// <param name="hideTiesNewerThan">
    /// Chỉ có tác dụng khi <paramref name="onlyReviewable"/> bật. Xem
    /// <see cref="GetNextForReviewerAsync"/>.
    /// </param>
    Task<(List<TaskReviewRow> Rows, int Total)> GetTaskReviewRowsAsync(
        long taskId, long reviewerId, bool onlyReviewable, int roundsRequired,
        DateTimeOffset? hideTiesNewerThan,
        int page, int pageSize, SortSpec<TaskReviewSortField> sort, CancellationToken ct = default);

    /// <summary>
    /// Như <see cref="GetTaskReviewRowsAsync"/> nhưng phân trang THEO CẶP CÂU: gom trước rồi mới
    /// cắt trang, nếu không hai bản của một cặp có thể rơi về hai trang và cặp đó hiện hai lần.
    /// Trả kèm thứ tự cặp của trang, vì các dòng lấy về không giữ thứ tự đó.
    /// </summary>
    Task<(List<TaskReviewRow> Rows, int Total, List<TaskReviewPairKey> PairOrder)> GetTaskReviewPairsAsync(
        long taskId, long reviewerId, bool onlyReviewable, int roundsRequired,
        DateTimeOffset? hideTiesNewerThan,
        int page, int pageSize, SortSpec<TaskReviewSortField> sort, CancellationToken ct = default);

    Task<List<Recording>> GetByScriptAsync(
        string scriptId, long speakerId, CancellationToken ct = default);

    /// <summary>
    /// Rút gọn nhiều cặp câu cùng lúc, để dựng danh sách hai bản mà không gọi N lần.
    /// Trả CẢ mọi lần thu của từng biến thể — chọn lần mới nhất là việc của người gọi.
    /// </summary>
    Task<List<RecordingSummaryRow>> GetSummariesByScriptsAsync(
        string[] scriptIds, long viewerId, long taskId, CancellationToken ct = default);

    Task<List<ReviewTaskProgress>> GetActiveTaskProgressAsync(
        long reviewerId, DateTimeOffset now, CancellationToken ct = default, bool includeOtherStages = false);

    Task<List<ReviewTaskProgress>> GetActiveContributionTaskProgressAsync(
        long reviewerId, DateTimeOffset now, CancellationToken ct = default);

    Task<List<ReviewTaskProgress>> GetActiveVideoTaskProgressAsync(
        long reviewerId, DateTimeOffset now, CancellationToken ct = default);

    Task<int> CountReviewsByAsync(long reviewerId, CancellationToken ct = default);

    void Add(Review review);

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public class ReviewRepository(CodeSwitchLabelDbContext db, TimeProvider? clock = null, InteractiveReads? reads = null) : IReviewRepository
{
    private IQueryable<long?> BlockedRecordingTasks() =>
        BlockedRecordingTasks(db, (clock ?? TimeProvider.System).GetUtcNow());

    public static IQueryable<long?> BlockedRecordingTasks(CodeSwitchLabelDbContext db, DateTimeOffset now)
    {
        return db.WorkTasks.Where(t => t.RecordingUntil != null &&
            (t.Status == WorkTaskStatus.Cancelled || (t.CoordinationStage != null
                ? t.CoordinationStage == "Recording" && now < t.RecordingUntil
                : now < t.RecordingUntil ||
             (now >= t.ReviewUntil && now < t.RetakeUntil) || now >= t.FinalReviewUntil)))
            .Select(t => (long?)t.TaskId);
    }

    public Task<bool> IsReviewStageBlockedAsync(long taskId, CancellationToken ct) =>
        BlockedRecordingTasks().ContainsAsync(taskId, ct);

    /// <summary>
    /// Hình dạng của một thế hoà: đúng hai lượt người, một đạt một trượt.
    ///
    /// <para>
    /// PHẢI TRÙNG với <see cref="ReviewTally.IsTie"/> và với bộ lọc
    /// <c>AiReviewRepository.TiedRecordings</c> — đó là nơi máy duyệt nhặt việc. Giấu một
    /// hình dạng mà máy KHÔNG nhặt là tạo ra bản ghi không ai chạm được: người không thấy nó
    /// nữa, còn máy thì không bao giờ lấy nó.
    /// </para>
    ///
    /// <para>
    /// Hai con số này cố định cho <c>rounds_required = 3</c> chứ không suy ra từ tham số, vì
    /// chính <see cref="ReviewTally.IsTie"/> cũng cố định như vậy. Đổi số vòng thì phải sửa cả
    /// ba chỗ cùng lúc, và chừng nào chưa sửa thì để nguyên vẫn an toàn — cùng lắm là người
    /// duyệt thấy thừa một bản, chứ không mất bản nào.
    /// </para>
    /// </summary>
    private const int TieReviewCount = 2;
    private const int TieApprovedCount = 1;

    public Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct = default) =>
        db.BeginTransactionIfNeededAsync(ct);

    public async Task<Recording?> LockRecordingAsync(string recordingId, CancellationToken ct = default)
    {
        // Both variants affect pair completion and rejection. Acquire their locks in
        // the same order even when reviewers submit opposite variants concurrently.
        var rows = await db.Recordings
            .FromSqlInterpolated($"""
                SELECT r.* FROM recording r
                JOIN recording target ON target.script_id = r.script_id
                    AND target.speaker_id = r.speaker_id
                WHERE target.recording_id = {recordingId}
                  AND (r.recording_id = target.recording_id OR r.status IN ('pending_review','approved'))
                ORDER BY r.recording_id
                FOR UPDATE OF r
                """)
            .ToListAsync(ct);

        return rows.SingleOrDefault(r => r.RecordingId == recordingId);
    }

    public Task<List<Review>> GetReviewsAsync(string recordingId, CancellationToken ct = default) =>
        db.Reviews
            .AsNoTracking()
            .Include(v => v.RejectionReasons).ThenInclude(rr => rr.Reason)
            .Where(v => v.RecordingId == recordingId)
            .OrderBy(v => v.ReviewRound)
            .ToListAsync(ct);

    public Task<RecordingStatus> GetRecordingStatusAsync(
        string recordingId, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking()
            .Where(r => r.RecordingId == recordingId)
            .Select(r => r.Status)
            .FirstAsync(ct);

    public Task<List<RejectionReason>> GetReasonsByCodesAsync(
        string[] codes, CancellationToken ct = default) =>
        db.RejectionReasons.AsNoTracking().Where(r => codes.Contains(r.ReasonCode)).ToListAsync(ct);

    public Task<bool> IsPairAlreadyRejectedAsync(long taskId, long reviewerId, string recordingId, CancellationToken ct)
    {
        var scope = ReviewScope(taskId, reviewerId);
        var rejected = RejectedPairRecordings(reviewerId, taskId);
        return db.TaskRecordings.AnyAsync(tr => scope.Contains(tr.TaskId) && tr.RecordingId == recordingId &&
            tr.Task.Status != WorkTaskStatus.Cancelled && tr.Task.TaskType == TaskType.Review &&
            tr.Task.Assignments.Any(a => a.UserId == reviewerId &&
                (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed)) &&
            rejected.Contains(tr.RecordingId), ct);
    }

    public Task<bool> IsActiveReviewTaskOfAsync(
        long taskId, long reviewerId, CancellationToken ct = default) =>
        db.WorkTasks.AsNoTracking().AnyAsync(t =>
            t.TaskId == taskId &&
            t.TaskType == TaskType.Review && t.ReportRootTaskId == null &&
            // chỉ task đã huỷ mới chặn — task đủ chỉ tiêu vẫn duyệt thêm được.
            t.Status != WorkTaskStatus.Cancelled &&
            t.Assignments.Any(a => a.UserId == reviewerId && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled), ct);

    public Task<bool> IsReviewTaskOfAsync(
        long taskId, long reviewerId, CancellationToken ct = default) =>
        db.WorkTasks.AsNoTracking().AnyAsync(t =>
            t.TaskId == taskId &&
            t.TaskType == TaskType.Review &&
            t.Assignments.Any(a => a.UserId == reviewerId), ct);

    public Task<bool> IsVideoReviewTaskOfAsync(
        long taskId, long reviewerId, CancellationToken ct = default) =>
        db.TaskVideos.AsNoTracking().AnyAsync(tv =>
            tv.TaskId == taskId &&
            tv.Task.TaskType == TaskType.Video &&
            tv.Task.Status != WorkTaskStatus.Cancelled &&
            tv.TranscriptReviewerUserId == reviewerId &&
            tv.LabelsReviewerUserId == reviewerId &&
            tv.Status != TaskVideoStatus.Reassigned &&
            tv.Status != TaskVideoStatus.Cancelled, ct);

    // Retake review tasks share one group by the retake children's parent; deadline and stage do not matter.
    private IQueryable<long> RetakeTaskIds(long taskId, long reviewerId)
    {
        var members = from review in db.WorkTasks
                      join child in db.WorkTasks on review.RecordingTaskId equals (long?)child.TaskId
                      where child.ChildKind == "Retake" && child.ParentTaskId != null &&
                            review.TaskType == TaskType.Review && review.Status != WorkTaskStatus.Cancelled &&
                            review.Assignments.Any(a => a.UserId == reviewerId &&
                                a.AssignmentStatus != AssignmentStatus.Reassigned &&
                                a.AssignmentStatus != AssignmentStatus.Cancelled)
                      select new { review.TaskId, child.ParentTaskId };
        var roots = members.Where(m => m.TaskId == taskId).Select(m => m.ParentTaskId);
        return members.Where(m => roots.Contains(m.ParentTaskId)).Select(m => m.TaskId);
    }

    public Task<List<ReviewTaskProgress>> GetRetakeGroupAsync(
        long taskId, long reviewerId, CancellationToken ct = default)
    {
        var completed = ReviewProgress.Completed(db);
        var ids = RetakeTaskIds(taskId, reviewerId);
        return db.TaskAssignments
            .AsNoTracking()
            .Where(a => a.UserId == reviewerId &&
                        a.AssignmentStatus != AssignmentStatus.Reassigned &&
                        a.AssignmentStatus != AssignmentStatus.Cancelled &&
                        ids.Contains(a.TaskId))
            .OrderBy(a => a.TaskId)
            .Select(a => new ReviewTaskProgress(
                a.TaskId,
                a.Task.Description,
                a.TargetQty ?? a.Task.TargetQty,
                completed.Count(v => v.TaskId == a.TaskId && v.ReviewerId == reviewerId),
                a.Task.Deadline,
                TaskType.Review,
                null,
                a.Task.RecordingTaskId,
                a.Task.ContributionTaskId,
                db.WorkTasks.Where(c => c.TaskId == a.Task.RecordingTaskId && c.ChildKind == "Retake")
                    .Select(c => c.ParentTaskId).FirstOrDefault()))
            .ToListAsync(ct);
    }

    // Only expand an ID when both assignments belong to this reviewer.
    private IQueryable<long> ReviewScope(long taskId, long reviewerId) =>
        db.WorkTasks.Where(t => t.TaskId == taskId).Select(t => t.TaskId)
            .Union(RetakeTaskIds(taskId, reviewerId));

    // A rejection completes the pair only for the reviewer who rejected it.
    private IQueryable<string> RejectedPairRecordings(long reviewerId, long? taskId)
    {
        var scope = ReviewScope(taskId.GetValueOrDefault(), reviewerId);
        return db.TaskRecordings.Where(tr => (taskId == null || scope.Contains(tr.TaskId)) && tr.Task.RecordingTaskId != null &&
            db.Reviews.Any(v => v.TaskId == tr.TaskId && v.ReviewerId == reviewerId &&
                v.Decision == ReviewDecision.Rejected &&
                // A vote covers the pair available at review time, never later retakes.
                v.ReviewedAt >= tr.Recording.RecordedAt &&
                v.Recording.ScriptId == tr.Recording.ScriptId &&
                v.Recording.SpeakerId == tr.Recording.SpeakerId))
            .Select(tr => tr.RecordingId);
    }

    // Count one reservation per speaker/script, including a first vote on just one
    // variant. A tie-break is extra work and never consumes a normal slot.
    private IQueryable<TaskRecording> WithinQuota(long reviewerId) =>
        db.TaskRecordings.FromSqlInterpolated($"""
            WITH settings AS (
                SELECT coalesce((SELECT config_value::int FROM system_config
                    WHERE config_key = 'review.rounds_required'), 3) AS rounds
            ), panel AS (
                SELECT a.task_id, coalesce(a.target_qty, t.target_qty) AS quota
                FROM task_assignment a JOIN task t USING (task_id)
                WHERE a.user_id = {reviewerId} AND a.assignment_status IN ('active','completed')
                    AND t.recording_task_id IS NOT NULL
            ), claimed AS (
                SELECT s.task_id, s.speaker_id, s.script_id
                FROM review_pair_slot s JOIN panel USING (task_id) WHERE s.reviewer_id = {reviewerId}
                UNION
                SELECT v.task_id, r.speaker_id, r.script_id
                FROM review v JOIN panel USING (task_id) JOIN recording r ON r.recording_id = v.recording_id
                WHERE v.reviewer_id = {reviewerId} AND v.review_round <= (SELECT rounds/2+1 FROM settings)
                UNION
                SELECT q.task_id, r.speaker_id, r.script_id
                FROM task_recording q JOIN panel USING (task_id) JOIN recording r ON r.recording_id = q.recording_id
                WHERE q.status = 'reviewed' AND r.discarded_by = {reviewerId}
            ), available AS (
                SELECT p.task_id FROM panel p LEFT JOIN claimed c USING (task_id)
                GROUP BY p.task_id, p.quota HAVING count(c.script_id) < p.quota
            )
            SELECT q.* FROM task_recording q
            JOIN task t ON t.task_id = q.task_id
            JOIN recording r ON r.recording_id = q.recording_id
            WHERE t.recording_task_id IS NULL OR (
                q.task_id IN (SELECT task_id FROM panel) AND (
                    EXISTS (SELECT 1 FROM claimed c WHERE c.task_id = q.task_id
                        AND c.speaker_id = r.speaker_id AND c.script_id = r.script_id)
                    OR (q.task_id IN (SELECT task_id FROM available) AND NOT EXISTS (
                        SELECT 1 FROM review_pair_slot s WHERE s.task_id = q.task_id
                            AND s.speaker_id = r.speaker_id AND s.script_id = r.script_id))
                    OR (r.status = 'pending_review' AND EXISTS (
                        SELECT 1 FROM review v WHERE v.recording_id = r.recording_id
                        GROUP BY v.recording_id HAVING count(*) >= (SELECT rounds/2+1 FROM settings)
                            AND count(DISTINCT v.decision) > 1))
                )
            )
            """);

    public Task<TaskRecording?> GetQueuedTaskRecordingAsync(
        long taskId, long reviewerId, string recordingId, CancellationToken ct = default)
    {
        var rejected = RejectedPairRecordings(reviewerId, taskId);
        var scope = ReviewScope(taskId, reviewerId);
        return WithinQuota(reviewerId).Where(tr => !rejected.Contains(tr.RecordingId))
            .Include(tr => tr.Task)
            .FirstOrDefaultAsync(tr => scope.Contains(tr.TaskId) &&
            tr.RecordingId == recordingId &&
            tr.Status == TaskRecordingStatus.Queued &&
            tr.Task.TaskType == TaskType.Review &&
            tr.Task.Status != WorkTaskStatus.Cancelled &&
            tr.Task.Assignments.Any(a => a.UserId == reviewerId && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled), ct);
    }

    public Task<List<TaskRecording>> GetQueuedItemsAsync(string recordingId, CancellationToken ct = default) =>
        db.TaskRecordings
            .Where(tr => tr.RecordingId == recordingId && tr.Status == TaskRecordingStatus.Queued)
            .Include(tr=>tr.Task).ToListAsync(ct);

    public Task<bool> HasEligibleReviewerLeftAsync(
        long taskId, string recordingId, long speakerId, CancellationToken ct = default) =>
        db.TaskAssignments.AsNoTracking()
            .Where(a => a.TaskId == taskId && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled)
            .Where(a => a.UserId != speakerId)
            .AnyAsync(a => !db.Reviews.Any(v => v.RecordingId == recordingId && v.ReviewerId == a.UserId), ct);

    internal static IQueryable<Recording> ReviewableRecordings(CodeSwitchLabelDbContext db,
        DateTimeOffset now, int roundsRequired, DateTimeOffset? hideTiesNewerThan)
    {
        var blocked = BlockedRecordingTasks(db, now);
        var query = db.Recordings.AsNoTracking()
            .Where(r => !r.TaskId.HasValue || !blocked.Contains(r.TaskId))
            .Where(r => r.Status == RecordingStatus.PendingReview)
            .Where(r =>
                !db.Recordings.Any(sibling =>
                    sibling.ScriptId == r.ScriptId &&
                    sibling.SpeakerId == r.SpeakerId &&
                    sibling.SentenceVariant != r.SentenceVariant)
                || db.Recordings
                    .Where(sibling =>
                        sibling.ScriptId == r.ScriptId &&
                        sibling.SpeakerId == r.SpeakerId &&
                        sibling.SentenceVariant != r.SentenceVariant)
                    .OrderByDescending(sibling => sibling.Status == RecordingStatus.PendingReview ||
                        sibling.Status == RecordingStatus.Approved)
                    .ThenByDescending(sibling => sibling.RecordedAt)
                    .ThenByDescending(sibling => sibling.RecordingId)
                    .Select(sibling => sibling.Status)
                    .FirstOrDefault() != RecordingStatus.QcFailed)
            .Where(r => r.Reviews.Count < roundsRequired);

        // Thế hoà còn tươi thuộc về máy duyệt. Điều kiện phải TRÙNG KHÍT với
        // TaskReviewQueryable, nếu không nút "bản tiếp theo" sẽ phát ra đúng thứ danh sách
        // vừa giấu đi.
        if (hideTiesNewerThan is { } mocNext)
        {
            query = query.Where(r => !(
                r.Reviews.Count == TieReviewCount
                && r.Reviews.Count(v => v.Decision == ReviewDecision.Approved) == TieApprovedCount
                && r.Reviews.Max(v => v.ReviewedAt) > mocNext));
        }

        return query;
    }

    private static IQueryable<TaskRecording> WithinDeadline(IQueryable<TaskRecording> items, DateTimeOffset now) =>
        items.Where(tr => !tr.Task.EnforceDeadline || tr.Task.Deadline == null || tr.Task.Deadline >= now);

    public Task<Recording?> GetNextForReviewerAsync(
        long reviewerId, long? taskId, long? speakerId, bool random,
        int roundsRequired, DateTimeOffset? hideTiesNewerThan, CancellationToken ct = default)
    {
        var rejected = RejectedPairRecordings(reviewerId, taskId);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var query = ReviewableRecordings(db, now, roundsRequired, hideTiesNewerThan)
            .Include(r => r.Script)
            .Where(r => !rejected.Contains(r.RecordingId) && r.SpeakerId != reviewerId &&
                !r.Reviews.Any(v => v.ReviewerId == reviewerId));

        if (speakerId.HasValue) query = query.Where(r => r.SpeakerId == speakerId.Value);

        var queued = db.TaskRecordings.Where(tr => tr.Status == TaskRecordingStatus.Queued);
        var allowed = WithinQuota(reviewerId).Where(tr => tr.Status == TaskRecordingStatus.Queued);
        if (taskId.HasValue)
        {
            var scope = ReviewScope(taskId.Value, reviewerId);
            var available = WithinDeadline(allowed, now).Where(tr => scope.Contains(tr.TaskId));
            query = query.Where(r => available.Any(tr => tr.RecordingId == r.RecordingId));
        }
        else
        {
            // Without a task ID, submission resolves any open assignment before falling back to spot checks.
            var mine = allowed.Where(tr => tr.Task.TaskType == TaskType.Review &&
                tr.Task.Status != WorkTaskStatus.Cancelled && tr.Task.ReportRootTaskId == null &&
                tr.Task.Assignments.Any(a => a.UserId == reviewerId &&
                    a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled));
            var available = WithinDeadline(mine, now);
            query = query.Where(r => available.Any(tr => tr.RecordingId == r.RecordingId) ||
                (!mine.Any(tr => tr.RecordingId == r.RecordingId) &&
                 !queued.Any(tr => tr.RecordingId == r.RecordingId && tr.Task.RecordingTaskId != null)));
        }

        // Không chọn ngẫu nhiên thì ưu tiên bản gần đủ vòng nhất rồi tới bản cũ nhất,
        // để bản ghi sớm được chốt thay vì ai cũng bắt đầu một bản mới.
        query = random
            ? query.OrderBy(_ => EF.Functions.Random())
            : query.OrderByDescending(r => r.Reviews.Count).ThenBy(r => r.RecordedAt);

        return query.FirstOrDefaultAsync(ct);
    }

    public Task<Recording?> GetWithScriptAsync(string recordingId, CancellationToken ct = default) =>
        db.Recordings
            .AsNoTracking()
            .Include(r => r.Script)
            .FirstOrDefaultAsync(r => r.RecordingId == recordingId, ct);

    public async Task<(List<TaskReviewRow> Rows, int Total)> GetTaskReviewRowsAsync(
        long taskId, long reviewerId, bool onlyReviewable, int roundsRequired,
        DateTimeOffset? hideTiesNewerThan,
        int page, int pageSize, SortSpec<TaskReviewSortField> sort, CancellationToken ct = default)
    {
        var query = TaskReviewQueryable(
            taskId, reviewerId, onlyReviewable, roundsRequired, hideTiesNewerThan);

        var total = await query.CountAsync(ct);

        // nhánh cuối giữ nguyên thứ tự của GET next — bản gần đủ lượt lên trước,
        // rồi tới bản cũ nhất, để danh sách và GET next không nói khác nhau.
        var ordered = sort.Field switch
        {
            TaskReviewSortField.RecordedAt => sort.Descending
                ? query.OrderByDescending(tr => tr.Recording.RecordedAt)
                : query.OrderBy(tr => tr.Recording.RecordedAt),
            TaskReviewSortField.Status => sort.Descending
                ? query.OrderByDescending(tr => tr.Recording.Status)
                : query.OrderBy(tr => tr.Recording.Status),
            TaskReviewSortField.ReviewCount => sort.Descending
                ? query.OrderByDescending(tr => tr.Recording.Reviews.Count)
                : query.OrderBy(tr => tr.Recording.Reviews.Count),
            TaskReviewSortField.ScriptId => sort.Descending
                ? query.OrderByDescending(tr => tr.Recording.ScriptId)
                : query.OrderBy(tr => tr.Recording.ScriptId),
            _ => query.OrderByDescending(tr => tr.Recording.Reviews.Count)
        };

        var rows = await TaskReviewRows(
                ordered
                    // ThenBy thời điểm thu giữ nguyên thứ tự cũ, ThenBy mã bản ghi chốt
                    // chặn cuối — hai bản của cùng một cặp có thể trùng thời điểm thu.
                    .ThenBy(tr => tr.Recording.RecordedAt)
                    .ThenBy(tr => tr.RecordingId)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize),
                reviewerId)
            .ToListAsync(ct);

        return (rows, total);
    }

    /// <summary>Bộ lọc dùng chung cho danh sách theo bản ghi và danh sách theo cặp.</summary>
    private IQueryable<TaskRecording> TaskReviewQueryable(
        long taskId, long reviewerId, bool onlyReviewable, int roundsRequired,
        DateTimeOffset? hideTiesNewerThan)
    {
        var scope = ReviewScope(taskId, reviewerId);
        var query = db.TaskRecordings.AsNoTracking().Where(tr => scope.Contains(tr.TaskId));

        if (!onlyReviewable) return query;
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var eligible = ReviewableRecordings(db, now, roundsRequired, hideTiesNewerThan);
        var rejected = RejectedPairRecordings(reviewerId, taskId);
        return WithinDeadline(WithinQuota(reviewerId).AsNoTracking().Where(tr => scope.Contains(tr.TaskId)), now)
            .Where(tr => tr.Status == TaskRecordingStatus.Queued && !rejected.Contains(tr.RecordingId))
            .Where(tr => eligible.Any(r => r.RecordingId == tr.RecordingId &&
                r.SpeakerId != reviewerId && !r.Reviews.Any(v => v.ReviewerId == reviewerId)));
    }

    private IQueryable<TaskReviewRow> TaskReviewRows(
        IQueryable<TaskRecording> query, long reviewerId)
    {
        var rejected = RejectedPairRecordings(reviewerId, null);
        var allowed = WithinQuota(reviewerId);
        return query.Select(tr => new TaskReviewRow(
            tr.RecordingId,
            tr.Recording.SpeakerId,
            tr.Recording.ScriptId,
            tr.Recording.SentenceVariant,
            tr.Recording.SentenceVariant == SentenceVariant.CodeSwitching
                ? tr.Recording.Script.CsContent
                : tr.Recording.Script.ViContent,
            tr.Recording.DurationSec,
            tr.Recording.Status,
            tr.Status,
            tr.Recording.Reviews.Count,
            tr.Recording.Reviews.Any(v => v.ReviewerId == reviewerId) || rejected.Contains(tr.RecordingId),
            allowed.Any(q => q.TaskId == tr.TaskId && q.RecordingId == tr.RecordingId)));
    }

    public async Task<(List<TaskReviewRow> Rows, int Total, List<TaskReviewPairKey> PairOrder)> GetTaskReviewPairsAsync(
        long taskId, long reviewerId, bool onlyReviewable, int roundsRequired,
        DateTimeOffset? hideTiesNewerThan,
        int page, int pageSize, SortSpec<TaskReviewSortField> sort, CancellationToken ct = default)
    {
        var query = TaskReviewQueryable(
            taskId, reviewerId, onlyReviewable, roundsRequired, hideTiesNewerThan);

        // Một cặp là hai biến thể của CÙNG một người đọc. Hai người cùng đọc một câu là hai cặp.
        var total = await query
            .Select(tr => new { tr.Recording.SpeakerId, tr.Recording.ScriptId })
            .Distinct()
            .CountAsync(ct);

        var pairs = query
            .GroupBy(tr => new { tr.Recording.SpeakerId, tr.Recording.ScriptId })
            .Select(g => new
            {
                g.Key.SpeakerId,
                g.Key.ScriptId,
                MaxReviews = g.Max(tr => tr.Recording.Reviews.Count),
                LastRecordedAt = g.Max(tr => tr.Recording.RecordedAt)
            });

        // `status` không sắp theo cặp được — cặp có hai bản ở hai trạng thái khác nhau — nên
        // nó rơi về thứ tự mặc định: cặp gần đủ lượt duyệt lên trước, giống GET next.
        var ordered = sort.Field switch
        {
            TaskReviewSortField.RecordedAt => sort.Descending
                ? pairs.OrderByDescending(x => x.LastRecordedAt)
                : pairs.OrderBy(x => x.LastRecordedAt),
            TaskReviewSortField.ReviewCount => sort.Descending
                ? pairs.OrderByDescending(x => x.MaxReviews)
                : pairs.OrderBy(x => x.MaxReviews),
            TaskReviewSortField.ScriptId => sort.Descending
                ? pairs.OrderByDescending(x => x.ScriptId)
                : pairs.OrderBy(x => x.ScriptId),
            _ => pairs.OrderByDescending(x => x.MaxReviews)
        };

        var pairOrder = await ordered
            .ThenBy(x => x.ScriptId)
            .ThenBy(x => x.SpeakerId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new TaskReviewPairKey(x.SpeakerId, x.ScriptId))
            .ToListAsync(ct);

        var scriptIds = pairOrder.Select(x => x.ScriptId).Distinct().ToList();

        // Mới nhất trước: người gọi lấy lần thu mới nhất của mỗi biến thể bằng cách lấy dòng đầu.
        // Lọc theo script là đủ: người gọi bỏ qua cặp của người đọc không nằm trong PairOrder.
        var rows = await TaskReviewRows(
                query.Where(tr => scriptIds.Contains(tr.Recording.ScriptId))
                    .OrderByDescending(tr => tr.Recording.RecordedAt)
                    .ThenByDescending(tr => tr.RecordingId),
                reviewerId)
            .ToListAsync(ct);

        return (rows, total, pairOrder);
    }

    public async Task<List<Recording>> GetByScriptAsync(
        string scriptId, long speakerId, CancellationToken ct = default) =>
        await db.Recordings
            .AsNoTracking()
            .Include(r => r.Script)
            .Include(r => r.Reviews)
            .Where(r => r.ScriptId == scriptId && r.SpeakerId == speakerId)
            .OrderBy(r => r.SentenceVariant)
            .ToListAsync(ct);

    public Task<List<RecordingSummaryRow>> GetSummariesByScriptsAsync(
        string[] scriptIds, long viewerId, long taskId, CancellationToken ct = default)
    {
        if (scriptIds.Length == 0) return Task.FromResult(new List<RecordingSummaryRow>());

        var allowed = WithinQuota(viewerId);
        var scope = ReviewScope(taskId, viewerId);
        var rejected = RejectedPairRecordings(viewerId, taskId);
        return db.Recordings
            .AsNoTracking()
            .Where(r => scriptIds.Contains(r.ScriptId))
            .OrderBy(r => r.ScriptId).ThenBy(r => r.SentenceVariant)
            .Select(r => new RecordingSummaryRow(
                r.RecordingId,
                r.SpeakerId,
                r.ScriptId,
                r.SentenceVariant,
                r.SentenceVariant == SentenceVariant.CodeSwitching
                    ? r.Script.CsContent
                    : r.Script.ViContent,
                r.Status,
                r.RecordedAt,
                r.Reviews.Count,
                r.Reviews.Any(v => v.ReviewerId == viewerId) || rejected.Contains(r.RecordingId),
                allowed.Any(tr => scope.Contains(tr.TaskId) && tr.RecordingId == r.RecordingId &&
                    tr.Status == TaskRecordingStatus.Queued && tr.Task.Status != WorkTaskStatus.Cancelled &&
                    tr.Task.Assignments.Any(a => a.UserId == viewerId &&
                        (a.AssignmentStatus == AssignmentStatus.Active || a.AssignmentStatus == AssignmentStatus.Completed)))))
            .ToListAsync(ct);
    }

    public Task<List<ReviewTaskProgress>> GetActiveTaskProgressAsync(
        long reviewerId, DateTimeOffset now, CancellationToken ct = default, bool includeOtherStages = false) =>
        ProgressAsync(reviewerId, now, TaskType.Review, includeOtherStages, ct);

    public Task<List<ReviewTaskProgress>> GetActiveContributionTaskProgressAsync(
        long reviewerId, DateTimeOffset now, CancellationToken ct = default) =>
        ProgressAsync(reviewerId, now, TaskType.Contribution, false, ct);

    public Task<List<ReviewTaskProgress>> GetActiveVideoTaskProgressAsync(
        long reviewerId, DateTimeOffset now, CancellationToken ct = default) =>
        ProgressAsync(reviewerId, now, TaskType.Video, false, ct);

    public Task<int> CountReviewsByAsync(long reviewerId, CancellationToken ct = default) =>
        reads != null && InteractiveReads.OutsideTransaction(db)
            ? reads.ReviewCountAsync(reviewerId, ct)
            : db.Reviews.AsNoTracking().CountAsync(v => v.ReviewerId == reviewerId, ct);

    private async Task<List<ReviewTaskProgress>> ProgressAsync(long id, DateTimeOffset now,
        TaskType type, bool allStages, CancellationToken ct)
    {
        if (reads != null && !allStages && InteractiveReads.OutsideTransaction(db))
            return await reads.ReviewerTasksAsync(id, now, type, ct);
        var rows = await LoadProgressAsync(db, [id], now, type, allStages, ct);
        return rows.Select(r => r.Progress).ToList();
    }

    internal sealed record OwnedProgress(long ReviewerId, ReviewTaskProgress Progress);

    internal static async Task<List<OwnedProgress>> LoadProgressAsync(CodeSwitchLabelDbContext db, long[] ids,
        DateTimeOffset now, TaskType type, bool includeOtherStages, CancellationToken ct)
    {
        var visible = ActiveTaskVisibility.Sources(db, forReviewer: true);
        if (type == TaskType.Video)
            return await db.TaskVideos
                .AsNoTracking()
                .Where(tv => tv.TranscriptReviewerUserId.HasValue && ids.Contains(tv.TranscriptReviewerUserId.Value) &&
                             tv.LabelsReviewerUserId == tv.TranscriptReviewerUserId &&
                             tv.Status != TaskVideoStatus.Reassigned &&
                             tv.Status != TaskVideoStatus.Cancelled &&
                             tv.Task.Status != WorkTaskStatus.Cancelled &&
                             (tv.Task.Deadline == null || tv.Task.Deadline > now))
                .GroupBy(tv => new { ReviewerId = tv.TranscriptReviewerUserId!.Value, tv.TaskId, tv.Task.Description, tv.Task.Deadline })
                .Select(g => new OwnedProgress(g.Key.ReviewerId, new ReviewTaskProgress(
                    g.Key.TaskId,
                    g.Key.Description,
                    g.Count(),
                    g.Count(tv => tv.Status == TaskVideoStatus.Reviewed),
                    g.Key.Deadline,
                    TaskType.Video))).ToListAsync(ct);

        if (type == TaskType.Contribution)
            return await db.TaskAssignments
                .AsNoTracking()
                .Where(a => ids.Contains(a.UserId) &&
                            a.AssignmentStatus != AssignmentStatus.Reassigned &&
                            a.AssignmentStatus != AssignmentStatus.Cancelled)
                .Where(a => a.Task.TaskType == TaskType.Review &&
                            a.Task.ContributionTaskId != null && visible.Contains(a.Task.ContributionTaskId.Value) &&
                            a.Task.Status != WorkTaskStatus.Cancelled &&
                            (a.Task.Deadline == null || a.Task.Deadline > now))
                .OrderBy(a => a.Task.Deadline)
                .Select(a => new OwnedProgress(a.UserId, new ReviewTaskProgress(
                    a.Task.TaskId,
                    a.Task.Description,
                    a.TargetQty ?? a.Task.TargetQty,
                    db.ScriptReviews
                        .Where(r => r.UserId == a.UserId && r.Script.ContributionTaskId == a.Task.ContributionTaskId)
                        .Select(r => r.ScriptId)
                        .Distinct()
                        .Count(),
                    a.Task.Deadline,
                    TaskType.Contribution,
                    null,
                    null,
                    a.Task.ContributionTaskId))).ToListAsync(ct);

        var completed = ReviewProgress.Completed(db);
        return await db.TaskAssignments
            .AsNoTracking()
            .Where(a => ids.Contains(a.UserId) && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled)
            .Where(a => a.Task.TaskType == TaskType.Review)
            .Where(a => a.Task.ContributionTaskId == null)
            .Where(a => includeOtherStages || a.Task.ReportRootTaskId != null ||
                        a.Task.RecordingTaskId == null || visible.Contains(a.Task.RecordingTaskId.Value))
            // Keep finished children until the service has combined retake progress.
            .Where(a => a.Task.Status != WorkTaskStatus.Cancelled)
            .Where(a => a.Task.Deadline == null || a.Task.Deadline > now)
            .OrderBy(a => a.Task.Deadline)
            .Select(a => new OwnedProgress(a.UserId, new ReviewTaskProgress(
                a.TaskId,
                a.Task.Description,
                a.TargetQty ?? a.Task.TargetQty,
                a.Task.ReportRootTaskId != null
                    ? db.ScriptProposals.Count(p => p.ReviewTaskId == a.TaskId && p.DecidedBy == a.UserId)
                    : completed.Count(v => v.TaskId == a.TaskId && v.ReviewerId == a.UserId),
                a.Task.Deadline,
                TaskType.Review,
                a.Task.ReportRootTaskId != null ? "Report" : null,
                a.Task.RecordingTaskId,
                a.Task.ContributionTaskId,
                db.WorkTasks.Where(c => c.TaskId == a.Task.RecordingTaskId && c.ChildKind == "Retake")
                    .Select(c => c.ParentTaskId).FirstOrDefault()))).ToListAsync(ct);
    }

    public void Add(Review review) => db.Reviews.Add(review);

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}
