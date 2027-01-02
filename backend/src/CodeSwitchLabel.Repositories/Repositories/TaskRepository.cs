using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CodeSwitchLabel.Repositories.Repositories;

/// <summary>
/// Một task kèm người đang nhận và các con số tiến độ, tính trong MỘT câu truy vấn.
/// </summary>
/// <param name="Started">Task thu âm: số bản ghi đã nộp, không tính bản trượt QC. Task duyệt: số lượt đã duyệt.</param>
/// <param name="Done">Task thu âm: số CẶP CÂU đã đủ hai bản duyệt đạt. Task duyệt: số bản ghi đã duyệt.</param>
/// <param name="SubmittedPairs">
/// Task thu âm: số CẶP CÂU đã gửi đủ cả hai bản, chưa cần chờ duyệt. Task duyệt: luôn 0.
/// Đây là con số Speaker nhìn thấy — nộp xong là cộng 1, không bị treo ở việc người duyệt.
/// </param>
/// <param name="UsableItems">Số mục còn làm được — không tính mục đã bị loại.</param>
public record TaskRow(
    long TaskId,
    long? WaveId,
    string? WaveName,
    TaskType TaskType,
    string Domain,
    string? Description,
    WorkTaskStatus Status,
    int TargetQty,
    DateTimeOffset? Deadline,
    DateTimeOffset CreatedAt,
    IReadOnlyList<TaskAssigneeRow> Assignees,
    int Started,
    int Done,
    int SubmittedPairs,
    int UsableItems,
    int TotalItems,
    int ImportedQty = 0,
    DateOnly? StartDate = null,
    long? ManagerId = null,
    string? ManagerName = null,
    long? BatchId = null,
    string? BatchName = null,
    IReadOnlyList<TaskAssigneeRow>? Reviewers = null,
    long? RecordingTaskId = null,
    long? ContributionTaskId = null, long? ParentTaskId = null, string? ChildKind = null, string? Stage = null);

/// <summary>một người đang nhận task. Trước đây TaskRow chỉ giữ một người đầu tiên.</summary>
/// <param name="TargetQty">Quota riêng của người này; null = lượt giao cũ chưa có quota.</param>
public record ReviewPairGroup(long[] Voters, int Pairs, bool Pending);

public record TaskAssigneeRow(long UserId, string FullName, int? TargetQty = null, int Done = 0, int Failed = 0);

public record AssigneeSummaryRow(
    long UserId, string FullName, RoleName Role, int ActiveTasks, int TotalTarget, int TotalDone, int OverdueTasks);

/// <summary>Một người giao được việc, kèm khối lượng đang gánh để chia việc cho đều.</summary>
public record AssignableUserRow(
    long UserId,
    string FullName,
    RoleName Role,
    int ActiveTasks,
    int TotalTarget,
    decimal? ApprovalRatePct,
    int OverdueTasks,
    string Email = "",
    string? Phone = null,
    int ActiveVideoCount = 0, long ReviewedCount=0, long ApprovedCount=0);

public interface ITaskRepository
{
    Task<List<PersonDuty>> GetDutiesAsync(long? actor, bool admin, CancellationToken ct,
        int roundsRequired = 3, DateTimeOffset? hideTiesNewerThan = null);
    Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct = default);

    void Add(WorkTask task);
    void AddAssignment(TaskAssignment assignment);
    Task AllocateIncomingPairAsync(long taskId, long speakerId, string scriptId, CancellationToken ct);
    Task<bool> AllocateReviewPairsAsync(long taskId, int majority, CancellationToken ct);
    void AddScriptItems(IEnumerable<TaskScript> items);
    void AddRecordingItems(IEnumerable<TaskRecording> items);
    void Remove(TaskScript item);
    void Remove(TaskRecording item);

    /// <summary>
    /// Xoá cứng một task đã nạp sẵn (tracked): task_assignment / task_script /
    /// task_recording đều ON DELETE CASCADE, còn recording.task_id là SET NULL.
    /// Đừng gọi khi task còn dữ liệu nộp — xem <see cref="HasSubmittedWorkAsync"/>.
    /// </summary>
    void RemoveTask(WorkTask task);

    /// <summary>
    /// Task đã có dữ liệu nộp/duyệt THẬT chưa: bản ghi, lượt duyệt, câu đóng góp
    /// hoặc báo lỗi Speaker gắn với một mục task. Chỉ thứ này mới chặn xoá cứng.
    /// </summary>
    Task<bool> HasSubmittedWorkAsync(long taskId, CancellationToken ct = default);

    Task<WorkTask?> GetForUpdateAsync(long taskId, CancellationToken ct = default);
    Task<WorkTask?> GetSnapshotAsync(long taskId, CancellationToken ct);
    Task<WorkTask?> ScheduledRecordingAsync(long taskId, CancellationToken ct);

    /// <summary>
    /// Lượt giao còn hiệu lực: Active (chưa đạt quota) và Completed (đã đạt quota nhưng
    /// vẫn còn là người nhận task). Reassigned/Cancelled mới là đã rời task.
    /// </summary>
    Task<List<TaskAssignment>> GetOpenAssignmentsAsync(long taskId, CancellationToken ct = default);
    Task<List<TaskAssignment>> GetAssignmentHistoryAsync(long taskId, CancellationToken ct = default);
    Task<List<TaskAssignment>> GetAssignmentHistoryAsync(long[] taskIds, CancellationToken ct = default);

    Task<TaskRow?> GetRowAsync(long taskId, CancellationToken ct = default);
    Task<List<TaskRow>> GetRowsAsync(long[] taskIds, CancellationToken ct = default);
    Task<List<TaskRow>> GetFamilyAsync(long[] ids,CancellationToken ct);

    /// <summary>đợt của một task, để định tuyến công việc sang các task cùng đợt.</summary>
    Task<long?> GetWaveIdAsync(long taskId, CancellationToken ct = default);

    /// <summary>
    /// Người nhận task thu âm còn hoạt động trong cùng đợt, chưa có bản ghi (bất kỳ biến thể nào)
    /// cho cặp câu này, VÀ chưa có sẵn mục trong <c>task_script</c> của task
    /// <paramref name="taskId"/> — dùng để trả bài vào kho khi bài của người đọc bị từ chối.
    /// </summary>
    /// <param name="taskId">
    /// Task sẽ nhận mục mới. BẮT BUỘC có mặt ở đây: chỉ mục duy nhất
    /// <c>uq_task_script_assignee</c> đặt trên <c>(task_id, script_id, assignee_user_id)</c>, nên
    /// lọc mà không biết task là lọc nhầm bảng — đúng lỗi đã làm máy duyệt chết 15 tiếng
    /// ngày 24/11/2026.
    /// </param>
    Task<List<long>> FindUnassignedSpeakersForScriptInWaveAsync(
        long taskId, string scriptId, long waveId, long excludeSpeakerId,
        CancellationToken ct = default);

    /// <summary>
    /// Lấp cặp câu từ kho đợt (buffer) vào task thu âm: lấy FIFO các câu validated trong
    /// đợt chưa có trong bất kỳ task thu âm nào của đợt. Dùng khi bài bị từ chối làm Done
    /// tụt xuống dưới TargetQty.
    /// </summary>
    Task<int> BackfillFromWaveBufferAsync(long taskId, int count, CancellationToken ct = default);

    /// <summary>
    /// các task duyệt còn nhận việc của một đợt (chưa huỷ), theo thứ tự tạo.
    /// Gồm cả task đã đủ chỉ tiêu — người nhận vẫn duyệt thêm được, KPI không chặn.
    /// </summary>
    Task<List<long>> GetReviewTaskIdsForWaveAsync(long waveId, CancellationToken ct = default);

    /// <summary>Paired Review task for one Recording task; legacy tasks fall back to wave routing.</summary>
    Task<List<long>> GetReviewTaskIdsForRecordingTaskAsync(long recordingTaskId, long? waveId, CancellationToken ct = default);

    /// <summary>
    /// Task thu âm duy nhất còn sống của một chiến dịch. Dùng cho luồng
    /// POST /api/waves/{id}/recording-task (idempotent).
    /// </summary>
    Task<WorkTask?> GetRecordingTaskForWaveAsync(long waveId, CancellationToken ct = default);

    /// <summary><paramref name="sort"/> rỗng (Field = null) là thứ tự mặc định.</summary>
    /// <param name="ownerId">chỉ trả task do người này tạo hoặc đợt do người này phụ trách (không phải Admin).</param>
    Task<(IReadOnlyList<TaskRow> Items, int Total)> SearchAsync(
        TaskType? type, WorkTaskStatus? status, long? assigneeId, string? domain, bool? overdue,
        DateTimeOffset now, int page, int pageSize, SortSpec<TaskSortField> sort,
        long? ownerId = null, bool isAdmin = false, CancellationToken ct = default, long? managerId = null);

    Task<(ImportBatch? Batch, string? Domain)> GetImportBatchWithDomainAsync(long batchId, CancellationToken ct = default);
    Task<List<string>> GetAvailableScriptIdsInBatchAsync(long batchId, int count, CancellationToken ct = default);
    Task<List<SourceVideo>> GetAssignableVideosByIdsAsync(IReadOnlyList<long> videoIds, CancellationToken ct = default, bool warehouseOnly = false, long? managerId = null);
    Task<List<SourceVideo>> GetAssignableVideosForAutoFillAsync(
        int count, IReadOnlyList<long> excludedVideoIds, CancellationToken ct = default);
    void AddTaskVideos(IEnumerable<TaskVideo> videos);

    /// <summary>
    /// Các task còn nhận việc (chưa huỷ) đang giao cho người này. gồm cả task
    /// đã đủ chỉ tiêu — người nhận vẫn làm thêm được nên màn hình cá nhân phải còn thấy task.
    /// </summary>
    Task<List<TaskRow>> GetActiveRowsForAssigneeAsync(long userId, TaskType type, CancellationToken ct = default);

    /// <summary>
    /// số mục MỖI NGƯỜI NHẬN đã làm xong, để màn hình cá nhân hiện tiến độ
    /// của chính mình bên cạnh tiến độ chung của cả nhóm.
    ///
    /// Task thu âm đếm cặp câu có bản ghi của đúng người đó; task duyệt đếm lượt
    /// duyệt của đúng người đó. Dùng chung TaskRow.Done cho tất cả sẽ khiến cả ba
    /// người nhận cùng một task thấy một con số giống nhau — sai.
    /// </summary>
    Task<Dictionary<long, int>> GetAssigneeDoneAsync(long taskId, TaskType type, CancellationToken ct = default);

    /// <summary>
    /// số việc đã NỘP của từng người trong task — khác <see cref="GetAssigneeDoneAsync"/>
    /// ở chỗ nộp rồi vẫn có thể chưa được duyệt đạt.
    /// </summary>
    Task<bool> ReachedQuotaAsync(long taskId, Recording submitted, int quota, CancellationToken ct);
    Task<(int Untouched, Dictionary<long, int> Started, List<ReviewPairGroup> Pending)> RecordingReviewPoolAsync(long taskId, CancellationToken ct);
    Task<Dictionary<long, int>> GetAssigneeSubmittedAsync(long taskId, TaskType type, CancellationToken ct = default);
    Task<(int Recording, int Reviews, int Overdue)> OverviewCountsAsync(DateTimeOffset now, CancellationToken ct);
    Task<List<AssigneeSummaryRow>> GetAssigneeSummaryAsync(DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Task còn mở nhưng đã quá hạn và bật khóa hạn cứng.</summary>
    Task<bool> IsHardLockedAsync(long taskId, DateTimeOffset now, CancellationToken ct = default);

    Task<List<TaskScript>> GetScriptItemsAsync(long taskId, CancellationToken ct = default);

    /// <summary>Câu do tình nguyện viên gửi cho task contribution, mới nhất trước.</summary>
    Task<List<Script>> GetContributionItemsAsync(long taskId, CancellationToken ct = default);

    /// <summary>
    /// mục task_script có theo dõi thay đổi, để đổi người nhận câu khi
    /// sửa bảng phân công. Không include Script vì chỉ cần cột assignee/status.
    /// </summary>
    Task<List<TaskScript>> GetScriptItemsTrackedAsync(long taskId, CancellationToken ct = default);

    /// <summary>
    /// Không đổi người nhận mục đã bắt đầu. Dùng task_script_id vì nhiều Speaker có thể cùng nhận một câu.
    /// </summary>
    Task<HashSet<long>> GetStartedTaskScriptIdsAsync(
        long taskId, DateTimeOffset now, CancellationToken ct = default);

    Task<List<TaskRecording>> GetRecordingItemsAsync(long taskId, CancellationToken ct = default);
    Task<List<TaskRecording>> GetRecordingItemsAsync(long[] taskIds, CancellationToken ct = default);
    Task<List<TaskVideo>> GetTaskVideoItemsAsync(long taskId, CancellationToken ct = default);
    Task<bool> TryCancelVideoItemsAsync(long taskId, CancellationToken ct = default);
    Task<TaskScript?> GetScriptItemAsync(long taskId, string scriptId, CancellationToken ct = default);

    /// <summary>Mục câu theo khoá thay thế — dùng khi một cặp câu có nhiều dòng cho nhiều Speaker.</summary>
    Task<TaskScript?> GetScriptItemByIdAsync(long taskId, long taskScriptId, CancellationToken ct = default);

    /// <summary>Gói câu cố định của một Speaker trong task, kèm câu và các bản ghi của câu.</summary>
    Task<List<TaskScript>> GetSpeakerPackageItemsAsync(
        long taskId, long speakerId, CancellationToken ct = default);

    /// <summary>Một dòng trong gói câu; trả bản CÓ theo dõi để đổi trạng thái.</summary>
    Task<TaskScript?> GetSpeakerPackageItemAsync(
        long taskId, string scriptId, long speakerId, CancellationToken ct = default);

    /// <summary>Mục câu của Speaker đang bị bỏ qua trong MỘT task — để mở lại khi họ nộp bản mới.</summary>
    Task<List<TaskScript>> GetSkippedScriptItemsForSpeakerAsync(
        string scriptId, long speakerId, long taskId, CancellationToken ct = default);

    /// <summary>Số mục câu còn chờ thu trong các task recording chưa huỷ (thay số liệu hàng đợi cũ).</summary>
    Task<int> CountPendingRecordingItemsAsync(CancellationToken ct = default);

    Task<TaskRecording?> GetRecordingItemAsync(long taskId, string recordingId, CancellationToken ct = default);
    Task<List<TaskRecording>> GetQueuedRecordingItemsAsync(string recordingId, CancellationToken ct = default);

    /// <summary>
    /// mọi mục đang chờ của MỌI bản ghi thuộc một cặp câu, ở bất kỳ task nào.
    /// Xoá cả cặp thì tất cả bản ghi của câu bị loại, nên mục chờ ở task duyệt anh em cũng chết theo.
    /// </summary>
    Task<List<TaskRecording>> GetQueuedRecordingItemsByScriptAsync(string scriptId, CancellationToken ct = default);

    /// <summary>Mọi mục còn chờ của một cặp câu, ở bất kỳ task nào. Có theo dõi thay đổi.</summary>
    Task<List<TaskScript>> GetPendingScriptItemsAsync(string scriptId, CancellationToken ct = default);
    Task<List<TaskScript>> GetTaskScriptItemsAsync(string scriptId, CancellationToken ct = default);
    Task<long?> PromoteBufferScriptAsync(long taskId, long? assigneeUserId, CancellationToken ct = default);
    Task ReplaceDiscardedAsync(long taskId, long speakerId, CancellationToken ct);

    /// <summary>Mục còn chờ của cặp câu thuộc về Speaker này (hoặc chưa gán ai).</summary>
    Task<List<TaskScript>> GetPendingScriptItemsForSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default);

    /// <summary>
    /// các mục đã tính là xong của một cặp câu. Bản ghi bị từ chối thì phải
    /// lùi chúng về Pending, nếu không chỉ tiêu không bao giờ tụt lại.
    /// </summary>
    Task<List<TaskScript>> GetCompletedScriptItemsAsync(string scriptId, CancellationToken ct = default);

    /// <summary>Mục đã xong của cặp câu thuộc về Speaker này (hoặc chưa gán ai).</summary>
    Task<List<TaskScript>> GetCompletedScriptItemsForSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default);

    /// <summary>các mục trong task duyệt đã tính là xong cho bản ghi này.</summary>
    Task<List<TaskRecording>> GetReviewedRecordingItemsAsync(string recordingId, CancellationToken ct = default);

    Task<AppUser?> GetUserWithRoleAsync(long userId, CancellationToken ct = default);

    /// <summary>
    /// Task đúng loại, còn nhận việc (chưa huỷ), đang giao cho người này.     /// task đã đủ chỉ tiêu (Completed) vẫn nhận thêm — KPI không chặn.
    /// </summary>
    Task<bool> IsActiveTaskOfAsync(long taskId, long userId, TaskType type, CancellationToken ct = default);
    Task<long?> GetContributionTaskIdForReviewTaskAsync(long reviewTaskId, CancellationToken ct = default);
    Task<bool> IsActiveReviewTaskForContributionAsync(long contributionTaskId, long reviewerId, CancellationToken ct = default);

    Task<HashSet<string>> FindRecordingsQueuedInOtherActiveTasksAsync(
        string[] recordingIds, long excludeTaskId, CancellationToken ct = default);

    /// <summary>Người đang hoạt động có đúng vai, kèm số task và tổng chỉ tiêu đang chạy.</summary>
    Task<List<AssignableUserRow>> GetAssignableUsersAsync(RoleName role, DateTimeOffset now, CancellationToken ct = default);

    Task<HashSet<string>> GetAvailableSelectedScriptIdsAsync(
        List<string> ids, string domain, long? waveId, long? batchId, long? contributionTaskId,
        bool freePoolOnly, CancellationToken ct);

    Task<List<Script>> GetScriptsAsync(string[] ids, CancellationToken ct = default);
    Task<List<Recording>> GetRecordingsWithReviewsAsync(string[] ids, CancellationToken ct = default);

    Task<List<string>> GetWarehouseWaveScriptIdsAsync(long waveId, string domain, int count, string[]? ids, CancellationToken ct,
        long? excludeTaskId = null);

    Task<List<string>> FindScriptCandidatesAsync(
        long taskId, long[] assigneeIds, string? domain, int count, string[] excludedIds,
        CancellationToken ct = default);

    Task<List<string>> FindRecordingCandidatesAsync(
        long taskId, long[] assigneeIds, long? speakerId, int count,
        int roundsRequired, string[] excludedIds, CancellationToken ct = default);

    /// <summary>
    /// ID các câu validated theo chủ đề mà Speaker này chưa có bản chờ duyệt/đạt.
    /// Nhiều Speaker có thể nhận cùng câu; mỗi Speaker chỉ nhận câu mình chưa thu.
    /// </summary>
    Task<List<string>> GetRecordableScriptIdsByDomainAsync(
        string domain, long speakerId, int count, CancellationToken ct = default);

    Task<List<string>> GetAvailableScriptIdsInFreeDomainPoolAsync(
        string domain, int count, CancellationToken ct = default);

    Task<List<string>> GetAvailableScriptIdsInContributionTaskAsync(
        long contributionTaskId, string domain, int count, CancellationToken ct = default);

    /// <summary>
    /// Mục còn chờ trong task mà người này KHÔNG làm được nữa. Với task thu âm trả
    /// task_script_id; với task duyệt trả recording_id.
    /// </summary>
    Task<List<string>> GetBlockedItemIdsAsync(
        long taskId, long userId, TaskType type, CancellationToken ct = default);

    /// <summary>Cặp câu đã có bản ghi nộp của Speaker — đang chờ duyệt hoặc đã đạt.</summary>
    Task<bool> HasSubmittedRecordingAsync(
        string scriptId, long? speakerId, CancellationToken ct = default);

    /// <summary>Speaker đã có đủ hai bản cs và vi được duyệt đạt cho cặp câu này.</summary>
    Task<bool> IsScriptFullyApprovedForSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default);

    Task<(int Submitted, int Approved)> GetSpeakerTotalsAsync(long speakerId, CancellationToken ct = default);

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public partial class TaskRepository(CodeSwitchLabelDbContext db, TimeProvider clock, InteractiveReads? reads = null) : ITaskRepository
{
    public Task<IDbContextTransaction?> BeginTransactionAsync(CancellationToken ct = default) =>
        db.BeginTransactionIfNeededAsync(ct);

    public void Add(WorkTask task) => db.WorkTasks.Add(task);
    public void AddAssignment(TaskAssignment assignment) => db.TaskAssignments.Add(assignment);
    public void AddScriptItems(IEnumerable<TaskScript> items) => db.TaskScripts.AddRange(items);
    public void AddRecordingItems(IEnumerable<TaskRecording> items) => db.TaskRecordings.AddRange(items);
    public void Remove(TaskScript item) => db.TaskScripts.Remove(item);
    public void Remove(TaskRecording item) => db.TaskRecordings.Remove(item);

    public void RemoveTask(WorkTask task) => db.WorkTasks.Remove(task);

    public async Task<bool> HasSubmittedWorkAsync(long taskId, CancellationToken ct = default) =>
        await db.Recordings.AnyAsync(r => r.TaskId == taskId, ct)
            || await db.Reviews.AnyAsync(rv => rv.TaskId == taskId, ct)
            || await db.ScriptProposals.AnyAsync(p => p.ReviewTaskId == taskId, ct)
            || await db.Scripts.AnyAsync(s => s.ContributionTaskId == taskId, ct)
            || await db.TaskScripts.AnyAsync(
                ts => ts.TaskId == taskId && ts.Status == TaskScriptStatus.Reported, ct);

    /// <summary>
    /// Khoá dòng task để hai người sửa cùng lúc không ghi đè nhau.
    /// </summary>
    /// <remarks>
    /// Dùng <c>SingleOrDefault</c> chứ không phải <c>FirstOrDefault</c>: câu SQL thô đã lọc theo khoá
    /// chính nên nhiều nhất một dòng. EF không đọc được mệnh đề WHERE nằm trong SQL thô, nên với
    /// <c>First</c> nó tưởng đây là "lấy một dòng bất kỳ trong bảng" và cảnh báo kết quả không đoán được.
    /// </remarks>
    public Task<WorkTask?> GetSnapshotAsync(long taskId, CancellationToken ct) =>
        reads != null && InteractiveReads.OutsideTransaction(db)
            ? reads.TaskSnapshotAsync(taskId, ct)
            : db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.TaskId == taskId, ct);

    public Task<WorkTask?> ScheduledRecordingAsync(long taskId, CancellationToken ct) =>
        db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.TaskId == taskId && t.RecordingUntil != null, ct);

    public async Task<WorkTask?> GetForUpdateAsync(long taskId, CancellationToken ct = default)
    {
        // Lock the root before its child, including when a submission starts at the child.
        var locked = await db.WorkTasks.FromSqlInterpolated($"""
            SELECT * FROM task
            WHERE task_id = {taskId} OR task_id = (SELECT parent_task_id FROM task WHERE task_id = {taskId})
            ORDER BY parent_task_id NULLS FIRST, task_id FOR UPDATE
            """).ToListAsync(ct);
        return locked.SingleOrDefault(t => t.TaskId == taskId);
    }

    public Task<List<TaskAssignment>> GetOpenAssignmentsAsync(long taskId, CancellationToken ct = default) =>
        db.TaskAssignments
            .Include(a => a.User).ThenInclude(u => u.Role)
            .Where(a => a.TaskId == taskId &&
                        (a.AssignmentStatus == AssignmentStatus.Active ||
                         a.AssignmentStatus == AssignmentStatus.Completed))
            .OrderBy(a => a.AssignedAt).ThenBy(a => a.AssignmentId)
            .ToListAsync(ct);

    public Task<List<TaskAssignment>> GetAssignmentHistoryAsync(long taskId, CancellationToken ct = default) =>
        db.TaskAssignments
            .AsNoTracking()
            .Include(a => a.User)
            .Where(a => a.TaskId == taskId)
            .OrderBy(a => a.AssignedAt)
            .ToListAsync(ct);

    public Task<List<TaskAssignment>> GetAssignmentHistoryAsync(long[] taskIds, CancellationToken ct = default) =>
        db.TaskAssignments
            .AsNoTracking()
            .Include(a => a.User)
            .Where(a => taskIds.Contains(a.TaskId))
            .OrderBy(a => a.TaskId).ThenBy(a => a.AssignedAt)
            .ToListAsync(ct);

    public Task<TaskRow?> GetRowAsync(long taskId, CancellationToken ct = default) =>
        reads != null && InteractiveReads.OutsideTransaction(db) ? reads.TaskAsync(taskId, ct) :
        ProjectRows(db.WorkTasks.AsNoTracking().Where(t => t.TaskId == taskId)).FirstOrDefaultAsync(ct);

    public Task<List<TaskRow>> GetRowsAsync(long[] taskIds, CancellationToken ct = default) =>
        ProjectRows(db.WorkTasks.AsNoTracking().Where(t => taskIds.Contains(t.TaskId))).ToListAsync(ct);

    public Task<long?> GetWaveIdAsync(long taskId, CancellationToken ct = default) =>
        db.WorkTasks.AsNoTracking()
            .Where(t => t.TaskId == taskId)
            .Select(t => t.WaveId)
            .FirstOrDefaultAsync(ct);

    public async Task<List<long>> FindUnassignedSpeakersForScriptInWaveAsync(
        long taskId, string scriptId, long waveId, long excludeSpeakerId,
        CancellationToken ct = default)
    {
        // Người nhận đang nhận việc trong các task thu âm còn chạy của đợt này.
        var assigneeIds = await db.TaskAssignments.AsNoTracking()
            .Where(a => a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled)
            .Where(a => db.WorkTasks.Any(t => t.TaskId == a.TaskId && t.WaveId == waveId && t.TaskType == TaskType.Recording && t.Status != WorkTaskStatus.Cancelled))
            .Select(a => a.UserId)
            .Distinct()
            .ToListAsync(ct);

        if (assigneeIds.Count == 0) return [];

        // Người đã có sẵn mục cho câu này trong CHÍNH task sắp nhận mục mới.
        //
        // Thiếu vế này là lỗi đã làm máy duyệt chết 15 tiếng ngày 24/11/2026: hàm chỉ hỏi bảng
        // `recording`, trong khi ràng buộc `uq_task_script_assignee` lại đặt trên `task_script`.
        // Một cặp câu có HAI biến thể dùng chung `script_id`; từ chối bản thứ nhất thì chèn mục,
        // từ chối bản thứ hai thì chèn lại y hệt và vỡ khoá 23505.
        var daCoMuc = await db.TaskScripts.AsNoTracking()
            .Where(ts => ts.TaskId == taskId && ts.ScriptId == scriptId && ts.AssigneeUserId != null)
            .Select(ts => ts.AssigneeUserId!.Value)
            .ToListAsync(ct);

        var daCo = daCoMuc.ToHashSet();

        // Loại người đọc đã bị từ chối bài và người này không có bản ghi nào (bất kỳ biến thể nào) cho câu.
        var result = new List<long>();
        foreach (var userId in assigneeIds)
        {
            if (userId == excludeSpeakerId) continue;
            if (daCo.Contains(userId)) continue;
            var hasRecording = await db.Recordings.AsNoTracking().AnyAsync(r =>
                r.ScriptId == scriptId && r.SpeakerId == userId, ct);
            if (!hasRecording) result.Add(userId);
        }
        return result;
    }

    public async Task<int> BackfillFromWaveBufferAsync(
        long taskId, int count, CancellationToken ct = default)
    {
        if (count <= 0) return 0;
        return await db.Database.SqlQuery<int>(
                $"SELECT fn_backfill_recording_task_from_wave({taskId}, {count}) AS \"Value\"")
            .SingleAsync(ct);
    }

    public Task<List<long>> GetReviewTaskIdsForWaveAsync(
        long waveId, CancellationToken ct = default) =>
        db.WorkTasks.AsNoTracking()
            .Where(t => t.WaveId == waveId && t.ReportRootTaskId == null &&
                        t.TaskType == TaskType.Review &&
                        t.Status != WorkTaskStatus.Cancelled)
            .OrderBy(t => t.TaskId)
            .Select(t => t.TaskId)
            .ToListAsync(ct);

    public async Task<List<long>> GetReviewTaskIdsForRecordingTaskAsync(
        long recordingTaskId, long? waveId, CancellationToken ct = default)
    {
        var paired = await db.WorkTasks.AsNoTracking()
            .Where(t => t.RecordingTaskId == recordingTaskId &&
                        t.TaskType == TaskType.Review)
            .OrderBy(t => t.TaskId)
            .Select(t => new { t.TaskId, t.Status })
            .ToListAsync(ct);
        return paired.Count > 0
            ? paired.Where(t => t.Status != WorkTaskStatus.Cancelled).Select(t => t.TaskId).ToList()
            : waveId.HasValue ? await GetReviewTaskIdsForWaveAsync(waveId.Value, ct) : [];
    }

    public Task<WorkTask?> GetRecordingTaskForWaveAsync(
        long waveId, CancellationToken ct = default) =>
        db.WorkTasks
            .Where(t => t.WaveId == waveId &&
                        t.TaskType == TaskType.Recording &&
                        t.Status != WorkTaskStatus.Cancelled)
            .OrderBy(t => t.TaskId)
            .FirstOrDefaultAsync(ct);

    public async Task<(IReadOnlyList<TaskRow> Items, int Total)> SearchAsync(
        TaskType? type, WorkTaskStatus? status, long? assigneeId, string? domain, bool? overdue,
        DateTimeOffset now, int page, int pageSize, SortSpec<TaskSortField> sort,
        long? ownerId = null, bool isAdmin = false, CancellationToken ct = default, long? managerId = null)
    {
        var query = db.WorkTasks.AsNoTracking();

        if (type.HasValue) query = query.Where(t => t.TaskType == type.Value);
        if (status.HasValue) query = query.Where(t => t.Status == status.Value);
        if (domain is not null) query = query.Where(t => t.Domain == domain);
        if (managerId.HasValue) query = query.Where(t => t.AssignedManagerId == managerId.Value);

        // Task Manager (không phải Admin) chỉ thấy task do mình tạo, được giao phụ trách, hoặc task trong đợt
        // mình phụ trách. Admin thấy hết.
        if (ownerId.HasValue && !isAdmin)
        {
            query = query.Where(t => t.CreatedBy == ownerId.Value ||
                t.AssignedManagerId == ownerId.Value ||
                (t.WaveId.HasValue && db.Waves.Any(c =>
                    c.WaveId == t.WaveId.Value &&
                    (c.AssignedTo == ownerId.Value || c.CreatedBy == ownerId.Value))));
        }

        if (assigneeId.HasValue)
        {
            query = query.Where(t => t.Assignments.Any(a =>
                a.UserId == assigneeId.Value && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled));
        }

        // Quá hạn chỉ có nghĩa với task còn đang làm và có đặt hạn.
        if (overdue == true)
        {
            query = query.Where(t => t.Deadline != null && t.Deadline < now &&
                (t.Status == WorkTaskStatus.InProgress));
        }
        else if (overdue == false)
        {
            query = query.Where(t => !(t.Deadline != null && t.Deadline < now &&
                (t.Status == WorkTaskStatus.InProgress)));
        }

        var total = await query.CountAsync(ct);
        if (total == 0) return ([], 0);

        // nhánh cuối là thứ tự cũ — task có hạn trước, không có hạn ở cuối.
        // Sắp theo deadline cũng giữ nguyên quy tắc đó ở CẢ hai chiều: Postgres mặc định
        // NULLS FIRST khi DESC, nên lật chiều nguyên xi sẽ đẩy task không hạn lên đầu bảng.
        var ordered = sort.Field switch
        {
            TaskSortField.TaskId => sort.Descending
                ? query.OrderByDescending(t => t.TaskId)
                : query.OrderBy(t => t.TaskId),
            TaskSortField.Deadline => sort.Descending
                ? query.OrderBy(t => t.Deadline == null).ThenByDescending(t => t.Deadline)
                : query.OrderBy(t => t.Deadline == null).ThenBy(t => t.Deadline),
            TaskSortField.Status => sort.Descending
                ? query.OrderByDescending(t => t.Status)
                : query.OrderBy(t => t.Status),
            TaskSortField.TaskType => sort.Descending
                ? query.OrderByDescending(t => t.TaskType)
                : query.OrderBy(t => t.TaskType),
            TaskSortField.CreatedAt => sort.Descending
                ? query.OrderByDescending(t => t.CreatedAt)
                : query.OrderBy(t => t.CreatedAt),
            TaskSortField.TargetQty => sort.Descending
                ? query.OrderByDescending(t => t.TargetQty)
                : query.OrderBy(t => t.TargetQty),
            _ => query.OrderBy(t => t.Deadline == null).ThenBy(t => t.Deadline)
        };

        // Lọc, sắp xếp, phân trang TRƯỚC khi chiếu sang TaskRow.
        var items = await ProjectRows(ordered
                .ThenBy(t => t.TaskId)
                .Skip((page - 1) * pageSize)
                .Take(pageSize))
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<List<TaskRow>> GetActiveRowsForAssigneeAsync(
        long userId, TaskType type, CancellationToken ct = default)
    {
        var visible = ActiveTaskVisibility.Sources(db, forReviewer: false);
        var source = db.WorkTasks.AsNoTracking()
            .Where(t => t.TaskType == type && visible.Contains(t.TaskId))
            .Where(t => t.Status != WorkTaskStatus.Cancelled)
            .Where(t => t.Assignments.Any(a => a.UserId == userId &&
                a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled))
            .OrderBy(t => t.Deadline);
        if (type is not (TaskType.Recording or TaskType.Contribution))
            return ProjectRows(source).ToListAsync(ct);

        // Speaker progress replaces Started/Done with personal and team submissions.
        // Avoid evaluating unrelated video, reviewer and settlement subqueries.
        return source.Select(t => new TaskRow(
            t.TaskId, t.WaveId, t.Wave!.WaveName, t.TaskType, t.Domain, t.Description, t.Status,
            t.TargetQty, t.Deadline, t.CreatedAt,
            t.Assignments.Where(a => a.AssignmentStatus != AssignmentStatus.Reassigned &&
                a.AssignmentStatus != AssignmentStatus.Cancelled && a.User.Role.RoleName != RoleName.Reviewer)
                .OrderBy(a => a.User.FullName).ThenBy(a => a.UserId)
                .Select(a => new TaskAssigneeRow(a.UserId, a.User.FullName, a.TargetQty,
                    type == TaskType.Recording
                        ? db.TaskScripts.Count(ts => ts.TaskId == t.TaskId && ts.Status == TaskScriptStatus.Completed &&
                            (ts.AssigneeUserId == a.UserId || (ts.AssigneeUserId == null &&
                                ts.Script.Recordings.Any(r => r.SpeakerId == a.UserId && r.Status == RecordingStatus.Approved))))
                        : db.Scripts.Count(s => s.ContributionTaskId == t.TaskId && s.CreatedBy == a.UserId), 0))
                .ToList(),
            0, 0, 0,
            type == TaskType.Recording
                ? t.TaskScripts.Count(ts => ts.Status != TaskScriptStatus.Rejected &&
                    ts.Status != TaskScriptStatus.Reported && ts.Status != TaskScriptStatus.Buffer)
                : db.Scripts.Count(s => s.ContributionTaskId == t.TaskId && s.Status != ScriptStatus.Rejected),
            type == TaskType.Recording
                ? t.TaskScripts.Where(ts => ts.Status != TaskScriptStatus.Buffer)
                    .Select(ts => ts.RootTaskScriptId ?? ts.TaskScriptId).Distinct().Count()
                : db.Scripts.Count(s => s.ContributionTaskId == t.TaskId),
            t.ImportedQty, t.StartDate, t.AssignedManagerId, null, t.ImportBatchId, null, null,
            t.RecordingTaskId, t.ContributionTaskId, t.ParentTaskId, t.ChildKind, t.CoordinationStage))
            .ToListAsync(ct);
    }

    private static IQueryable<TaskScript> SubmittedScripts(CodeSwitchLabelDbContext db, long[] ids) =>
        db.TaskScripts.Where(ts => ids.Contains(ts.TaskId) && ts.AssigneeUserId != null &&
                    ts.Status != TaskScriptStatus.Buffer && ts.Status != TaskScriptStatus.Rejected)
                .Where(ts => ts.Status != TaskScriptStatus.Reported && ts.Script.Recordings
                    .Where(r => r.SpeakerId == ts.AssigneeUserId &&
                                (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved))
                    .Select(r => r.SentenceVariant).Distinct().Count() == 2);

    public async Task<bool> ReachedQuotaAsync(long taskId, Recording submitted, int quota, CancellationToken ct)
    {
        var scripts = SubmittedScripts(db, [taskId]).Where(ts => ts.AssigneeUserId == submitted.SpeakerId);
        return await scripts.GroupBy(ts => ts.TaskId)
            .AnyAsync(g => g.Count() == quota && g.Any(ts => ts.ScriptId == submitted.ScriptId), ct);
    }

    internal static async Task<Dictionary<long, Dictionary<long, int>>> SubmittedByTaskAsync(
        CodeSwitchLabelDbContext db, long[] ids, TaskType type, CancellationToken ct)
    {
        if (type == TaskType.Recording)
        {
            var rows = await SubmittedScripts(db, ids)
                .GroupBy(ts => new { ts.TaskId, UserId = ts.AssigneeUserId!.Value })
                .Select(g => new { g.Key.TaskId, g.Key.UserId, Submitted = g.Count() })
                .ToListAsync(ct);

            return rows.GroupBy(x => x.TaskId).ToDictionary(g => g.Key,
                g => g.ToDictionary(x => x.UserId, x => x.Submitted));
        }

        if (type == TaskType.Contribution)
        {
            var scripts = await db.Scripts.AsNoTracking()
                .Where(s => s.ContributionTaskId != null && ids.Contains(s.ContributionTaskId.Value))
                .GroupBy(s => new { TaskId = s.ContributionTaskId!.Value, s.CreatedBy })
                .Select(g => new { g.Key.TaskId, UserId = g.Key.CreatedBy, Submitted = g.Count() })
                .ToListAsync(ct);

            return scripts.GroupBy(x => x.TaskId).ToDictionary(g => g.Key,
                g => g.ToDictionary(x => x.UserId, x => x.Submitted));
        }
        throw new ArgumentOutOfRangeException(nameof(type));
    }

    public async Task<(int Untouched, Dictionary<long, int> Started, List<ReviewPairGroup> Pending)> RecordingReviewPoolAsync(
        long taskId, CancellationToken ct)
    {
        // Count each reviewer once per speaker/script, even across variants and repeated takes.
        // Group identical panels in PostgreSQL so the result need not contain one row per pair.
        var groups = await db.Database.SqlQuery<ReviewPairGroup>($"""
            WITH credits AS (
                SELECT r.speaker_id, r.script_id, v.reviewer_id
                FROM review v JOIN recording r USING (recording_id)
                WHERE v.task_id = {taskId}
                UNION
                SELECT r.speaker_id, r.script_id, r.discarded_by
                FROM task_recording q JOIN recording r USING (recording_id)
                WHERE q.task_id = {taskId} AND q.status = 'reviewed' AND r.discarded_by IS NOT NULL
            ), pending AS (
                SELECT r.speaker_id, r.script_id
                FROM task_recording q JOIN recording r USING (recording_id)
                WHERE q.task_id = {taskId}
                GROUP BY r.speaker_id, r.script_id
                HAVING bool_or(q.status = 'queued' AND r.status = 'pending_review')
                   AND NOT bool_or(r.discarded_by IS NOT NULL OR r.status = 'rejected')
            ), pairs AS (
                SELECT coalesce(array_agg(c.reviewer_id ORDER BY c.reviewer_id)
                           FILTER (WHERE c.reviewer_id IS NOT NULL), ARRAY[]::bigint[]) AS voters,
                       p.speaker_id IS NOT NULL AS pending
                FROM credits c FULL JOIN pending p USING (speaker_id, script_id)
                GROUP BY speaker_id, script_id, p.speaker_id
            )
            SELECT voters AS "Voters", count(*)::int AS "Pairs", pending AS "Pending"
            FROM pairs GROUP BY voters, pending ORDER BY voters
            """).ToListAsync(ct);
        var started = new Dictionary<long, int>();
        foreach (var group in groups)
            foreach (var voter in group.Voters)
                started[voter] = started.GetValueOrDefault(voter) + group.Pairs;
        return (groups.Where(g => g.Voters.Length == 0).Sum(g => g.Pairs), started,
            groups.Where(g => g.Pending && g.Voters.Length > 0).ToList());
    }

    public async Task<Dictionary<long, int>> GetAssigneeSubmittedAsync(
        long taskId, TaskType type, CancellationToken ct = default)
    {
        if (type is TaskType.Recording or TaskType.Contribution)
        {
            if (reads != null && InteractiveReads.OutsideTransaction(db))
                return await reads.SubmittedAsync(taskId, type, ct);
            var rows = await SubmittedByTaskAsync(db, [taskId], type, ct);
            return rows.GetValueOrDefault(taskId) ?? [];
        }

        // Task duyệt: "nộp" là lượt duyệt đã ghi hoặc báo lỗi đã chốt.
        var reviews = await ReviewProgress.Completed(db)
            .Where(rv => rv.TaskId == taskId)
            .GroupBy(rv => rv.ReviewerId)
            .Select(g => new { UserId = g.Key, Submitted = g.Count() })
            .ToListAsync(ct);
        var reviewSubmitted = reviews.ToDictionary(x => x.UserId, x => x.Submitted);
        var reports = await db.ScriptProposals.AsNoTracking()
            .Where(p => p.Kind == ProposalKind.Report && p.ReviewTaskId == taskId && p.DecidedBy != null)
            .GroupBy(p => p.DecidedBy!.Value)
            .Select(g => new { UserId = g.Key, Submitted = g.Count() })
            .ToListAsync(ct);
        foreach (var report in reports)
            reviewSubmitted[report.UserId] = reviewSubmitted.GetValueOrDefault(report.UserId) + report.Submitted;
        return reviewSubmitted;
    }

    public async Task<Dictionary<long, int>> GetAssigneeDoneAsync(
        long taskId, TaskType type, CancellationToken ct = default)
    {
        var result = new Dictionary<long, int>();

        if (type == TaskType.Recording)
        {
            // Mỗi dòng task_script là việc của đúng Speaker được gán. Dòng cũ chưa có
            // assignee_user_id thì suy ra từ bản ghi đã đạt — dữ liệu trước khi tách Speaker
            // chỉ có một người đọc nên vẫn đúng.
            var completed = db.TaskScripts.Where(ts =>
                ts.TaskId == taskId && ts.Status == TaskScriptStatus.Completed);
            var assigned = completed.Where(ts => ts.AssigneeUserId != null)
                .Select(ts => ts.AssigneeUserId!.Value);
            // Legacy rows count each speaker once even if both variants were approved.
            var legacy = completed.Where(ts => ts.AssigneeUserId == null)
                .SelectMany(ts => ts.Script.Recordings
                    .Where(r => r.Status == RecordingStatus.Approved)
                    .Select(r => new { ts.TaskScriptId, r.SpeakerId }))
                .Distinct()
                .Select(x => x.SpeakerId);
            return await assigned.Concat(legacy)
                .GroupBy(id => id)
                .Select(g => new { UserId = g.Key, Done = g.Count() })
                .ToDictionaryAsync(x => x.UserId, x => x.Done, ct);
        }
        else if (type == TaskType.Contribution)
        {
            var rows = await db.Scripts.AsNoTracking()
                .Where(s => s.ContributionTaskId == taskId)
                .GroupBy(s => s.CreatedBy)
                .Select(g => new { UserId = g.Key, Done = g.Count() })
                .ToListAsync(ct);

            foreach (var row in rows) result[row.UserId] = row.Done;
        }
        else
        {
            // Task duyệt: mỗi người tự đếm số lượt mình đã duyệt, chỉ tính phiếu của người
            // (reviewer_id NULL là lượt của hệ thống nên không thuộc về ai).
            var rows = await ReviewProgress.Completed(db)
                .Where(rv => rv.TaskId == taskId)
                .GroupBy(rv => rv.ReviewerId)
                .Select(g => new { UserId = g.Key, Done = g.Count() })
                .ToListAsync(ct);

            foreach (var row in rows) result[row.UserId] = row.Done;
            var reports = await db.ScriptProposals.AsNoTracking()
                .Where(p => p.Kind == ProposalKind.Report && p.ReviewTaskId == taskId && p.DecidedBy != null)
                .GroupBy(p => p.DecidedBy!.Value)
                .Select(g => new { UserId = g.Key, Done = g.Count() })
                .ToListAsync(ct);
            foreach (var report in reports)
                result[report.UserId] = result.GetValueOrDefault(report.UserId) + report.Done;
        }

        return result;
    }

    public async Task<(int Recording, int Reviews, int Overdue)> OverviewCountsAsync(
        DateTimeOffset now, CancellationToken ct)
    {
        var counts = await db.WorkTasks.Where(t => t.Status == WorkTaskStatus.InProgress)
            .GroupBy(t => t.Status)
            .Select(g => new
            {
                Recording = g.Count(t => t.TaskType == TaskType.Recording),
                Reviews = g.Count(t => t.TaskType == TaskType.Review || t.TaskType == TaskType.Video),
                Overdue = g.Count(t => t.Deadline < now)
            }).SingleOrDefaultAsync(ct);
        return counts == null ? default : (counts.Recording, counts.Reviews, counts.Overdue);
    }

    public async Task<List<AssigneeSummaryRow>> GetAssigneeSummaryAsync(
        DateTimeOffset now, CancellationToken ct = default)
    {
        // Task completion waits for final outcomes across rounds. A rejected pair is settled.
        var settled = db.TaskRecordings
            .GroupBy(tr => new { tr.TaskId, tr.Recording.SpeakerId, tr.Recording.ScriptId })
            .Where(g => g.Any(tr => tr.Recording.Status == RecordingStatus.Rejected) ||
                g.Where(tr => tr.Status == TaskRecordingStatus.Reviewed)
                    .Select(tr => tr.Recording.SentenceVariant).Distinct().Count() == 2)
            .Select(g => g.Key);
        var rows = await db.WorkTasks.AsNoTracking()
            .Where(t => t.Status == WorkTaskStatus.InProgress)
            .Select(t => new
            {
                t.TaskId, t.TaskType, t.RecordingTaskId, t.Deadline, t.TargetQty,
                Assignees = t.Assignments
                    .Where(a => a.AssignmentStatus != AssignmentStatus.Reassigned &&
                        a.AssignmentStatus != AssignmentStatus.Cancelled &&
                        (t.TaskType == TaskType.Review || t.TaskType == TaskType.Video ||
                         a.User.Role.RoleName != RoleName.Reviewer))
                    .OrderBy(a => a.User.FullName).ThenBy(a => a.UserId)
                    .Select(a => new { a.UserId, a.TargetQty }).ToList(),
                Done = t.CoordinatedDone ?? (t.TaskType == TaskType.Recording
                ? t.TaskScripts.Count(ts =>
                    ts.Status == TaskScriptStatus.Completed)
                : t.TaskType == TaskType.Contribution
                    ? db.Scripts.Count(s => s.ContributionTaskId == t.TaskId)
                    : t.TaskType == TaskType.Video
                        ? t.TaskVideos.Count(tv => tv.Status == TaskVideoStatus.Reviewed)
                        : t.ContributionTaskId.HasValue
                            ? db.Scripts.Count(s => s.ContributionTaskId == t.ContributionTaskId && s.Reviews.Any())
                        : t.RecordingTaskId != null ? settled.Count(pair => pair.TaskId == t.TaskId)
                        : t.TaskRecordings.Count(tr => tr.Status == TaskRecordingStatus.Reviewed) +
                          db.ScriptProposals.Count(p =>
                              p.Kind == ProposalKind.Report && p.ReviewTaskId == t.TaskId && p.DecidedBy != null))
            }).ToListAsync(ct);

        // một task thuộc về NHIỀU người, nên mỗi người trong số đó đều phải
        // được tính. Trước đây code lấy AssigneeId của một task rồi gán cho đúng một
        // người — task 3 người thì 2 người biến mất khỏi bảng tải việc, và số liệu
        // "chia đều việc cho từng người" sai hoàn toàn.
        var assigned = rows.SelectMany(r => r.Assignees.Select(a => (a.UserId, Row: r)))
            .ToLookup(x => x.UserId, x => x.Row);
        var userIds = assigned.Select(g => g.Key).ToArray();

        var users = await db.AppUsers
            .AsNoTracking()
            .Where(u => userIds.Contains(u.UserId))
            .Select(u => new { u.UserId, u.FullName, u.Role.RoleName })
            .ToListAsync(ct);

        return users
            .Select(u =>
            {
                var mine = assigned[u.UserId].Distinct().ToList();

                return new AssigneeSummaryRow(
                    u.UserId, u.FullName, u.RoleName,
                    mine.Count,
                    // Mỗi người chỉ mang quota của mình, không cộng cả chỉ tiêu của nhóm.
                    // Lượt giao cũ chưa có quota thì chia đều để số liệu không nhảy về 0.
                    mine.Sum(r =>
                    {
                        var mineRow = r.Assignees.First(a => a.UserId == u.UserId);
                        if (mineRow.TargetQty.HasValue) return mineRow.TargetQty.Value;

                        // lượt giao cũ chưa có quota — recording review dùng đủ pool cho
                        // từng Reviewer; task khác chia chỉ tiêu theo nhóm.
                        var idx = r.Assignees.ToList().FindIndex(a => a.UserId == u.UserId);
                        var quotas = r.TaskType == TaskType.Review && r.RecordingTaskId.HasValue
                            ? Enumerable.Repeat(r.TargetQty, r.Assignees.Count).ToArray()
                            : SplitQuota(r.TargetQty, r.Assignees.Count);
                        return quotas[idx < 0 ? 0 : idx];
                    }),
                    mine.Sum(r => r.Done),
                    mine.Count(r => r.Deadline != null && r.Deadline < now));
            })
            .OrderBy(r => r.FullName)
            .ToList();
    }

    public Task<List<TaskScript>> GetScriptItemsAsync(long taskId, CancellationToken ct = default) =>        db.TaskScripts
            .AsNoTracking()
            .Include(ts => ts.Script)
            .Where(ts => ts.TaskId == taskId)
            .OrderBy(ts => ts.IncludedAt).ThenBy(ts => ts.ScriptId).ThenBy(ts => ts.TaskScriptId)
            .ToListAsync(ct);

    public Task<List<Script>> GetContributionItemsAsync(long taskId, CancellationToken ct = default) =>
        db.Scripts
            .AsNoTracking()
            .Include(s => s.Reviews)
            .Where(s => s.ContributionTaskId == taskId)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(ct);

    public Task<bool> IsHardLockedAsync(
        long taskId, DateTimeOffset now, CancellationToken ct = default) =>
        HardLockedTasks(now).AnyAsync(t => t.TaskId == taskId, ct);

    private IQueryable<WorkTask> HardLockedTasks(DateTimeOffset now) =>
        db.WorkTasks.Where(t => t.Status != WorkTaskStatus.Cancelled &&
                        (t.CoordinationStage != null
                            ? (t.CoordinationStage != "Recording" && t.CoordinationStage != "Contribution") ||
                              t.StartDate > DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime) ||
                              now >= (t.RecordingUntil ?? t.WriteUntil)
                            : t.ParentTaskId != null ? now >= t.Deadline || t.Status!=WorkTaskStatus.InProgress ||
                              !db.WorkTasks.Any(parent=>parent.TaskId==t.ParentTaskId && parent.Status==WorkTaskStatus.InProgress)
                            : t.RecordingUntil == null
                            ? t.EnforceDeadline && t.Deadline < now
                            : t.StartDate > DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime)
                              || (now >= t.RecordingUntil && now < t.ReviewUntil)
                              || now >= t.RetakeUntil));

    public Task<List<TaskScript>> GetScriptItemsTrackedAsync(long taskId, CancellationToken ct = default) =>        db.TaskScripts
            .Where(ts => ts.TaskId == taskId)
            .OrderBy(ts => ts.IncludedAt).ThenBy(ts => ts.ScriptId).ThenBy(ts => ts.TaskScriptId)
            .ToListAsync(ct);

    public async Task<HashSet<long>> GetStartedTaskScriptIdsAsync(
        long taskId, DateTimeOffset now, CancellationToken ct = default)
    {
        // Mục đã hoàn thành / bị loại / bỏ qua, hoặc cặp đã có bản ghi THẬT của chính người
        // nhận mục (chờ duyệt/đạt; bản trượt QC và bản bị từ chối không tính vì câu phải
        // thu lại) đều tính là đã bắt đầu — gói câu cố định không đổi chủ.
        var rows = await db.TaskScripts
            .AsNoTracking()
            .Where(ts => ts.TaskId == taskId)
            .Where(ts => ts.Status != TaskScriptStatus.Pending && ts.Status != TaskScriptStatus.Buffer
                         || ts.Script.Recordings.Any(r =>
                             (r.Status == RecordingStatus.PendingReview ||
                              r.Status == RecordingStatus.Approved) &&
                             (ts.AssigneeUserId == null || r.SpeakerId == ts.AssigneeUserId)))
            .Select(ts => ts.TaskScriptId)
            .ToListAsync(ct);

        return [.. rows];
    }

    public Task<List<TaskRecording>> GetRecordingItemsAsync(long taskId, CancellationToken ct = default) =>
        db.TaskRecordings
            .AsNoTracking()
            .Include(tr => tr.Recording)
            .Where(tr => tr.TaskId == taskId)
            .OrderBy(tr => tr.IncludedAt).ThenBy(tr => tr.RecordingId)
            .ToListAsync(ct);

    public Task<List<TaskRecording>> GetRecordingItemsAsync(long[] taskIds, CancellationToken ct = default) =>
        db.TaskRecordings
            .AsNoTracking()
            .Include(tr => tr.Recording)
            .Where(tr => taskIds.Contains(tr.TaskId))
            .OrderBy(tr => tr.TaskId).ThenBy(tr => tr.IncludedAt).ThenBy(tr => tr.RecordingId)
            .ToListAsync(ct);

    public Task<List<TaskVideo>> GetTaskVideoItemsAsync(long taskId, CancellationToken ct = default) =>
        db.TaskVideos
            .AsNoTracking()
            .Include(tv => tv.Video)
            .Include(tv => tv.TranscriptReviewer)
            .Include(tv => tv.LabelsReviewer)
            .Where(tv => tv.TaskId == taskId)
            .OrderBy(tv => tv.IncludedAt).ThenBy(tv => tv.SourceVideoId)
            .ToListAsync(ct);

    public async Task<bool> TryCancelVideoItemsAsync(long taskId, CancellationToken ct = default)
    {
        var videos = await db.SourceVideos.FromSqlInterpolated($"""
            SELECT v.* FROM source_video v
            WHERE EXISTS (
                SELECT 1 FROM task_video tv WHERE tv.task_id = {taskId}
                    AND tv.source_video_id = v.source_video_id AND tv.status IN ('queued', 'in_review')
            )
            ORDER BY v.source_video_id FOR UPDATE
            """).ToDictionaryAsync(v => v.SourceVideoId, ct);

        var items = await db.TaskVideos.Where(tv => tv.TaskId == taskId &&
            (tv.Status == TaskVideoStatus.Queued || tv.Status == TaskVideoStatus.InReview)).ToListAsync(ct);
        if (items.Any(item => videos[item.SourceVideoId].ClaimedBy is not null))
            return false;

        foreach (var item in items)
        {
            var video = videos[item.SourceVideoId];
            item.Status = TaskVideoStatus.Cancelled;
            if (video.TranscriptAssignedTo == item.TranscriptReviewerUserId) video.TranscriptAssignedTo = null;
            if (video.LabelsAssignedTo == item.LabelsReviewerUserId) video.LabelsAssignedTo = null;
        }
        return true;
    }

    public Task<TaskScript?> GetScriptItemAsync(long taskId, string scriptId, CancellationToken ct = default) =>
        db.TaskScripts.FirstOrDefaultAsync(ts => ts.TaskId == taskId && ts.ScriptId == scriptId, ct);

    public Task<TaskScript?> GetScriptItemByIdAsync(
        long taskId, long taskScriptId, CancellationToken ct = default) =>
        db.TaskScripts.FirstOrDefaultAsync(
            ts => ts.TaskId == taskId && ts.TaskScriptId == taskScriptId, ct);

    private IQueryable<TaskScript> SpeakerPackageItems(long taskId) =>
        db.TaskScripts
            .Where(ts => ts.TaskId == taskId && ts.AssigneeUserId != null &&
                         ts.Status != TaskScriptStatus.Buffer && ts.Status != TaskScriptStatus.Rejected);

    public Task<List<TaskScript>> GetSpeakerPackageItemsAsync(
        long taskId, long speakerId, CancellationToken ct = default) =>
        SpeakerPackageItems(taskId)
            .AsNoTracking()
            .Include(ts => ts.Script).ThenInclude(s => s.Words)
            .Include(ts => ts.Script).ThenInclude(s => s.Recordings.Where(r =>
                r.SpeakerId == speakerId &&
                (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved)))
            .Where(ts => ts.AssigneeUserId == speakerId)
            .OrderBy(ts => ts.IncludedAt).ThenBy(ts => ts.TaskScriptId)
            .ToListAsync(ct);

    public Task<TaskScript?> GetSpeakerPackageItemAsync(
        long taskId, string scriptId, long speakerId, CancellationToken ct = default) =>
        db.TaskScripts
            .Include(ts => ts.Script).ThenInclude(s => s.Recordings)
            .FirstOrDefaultAsync(
                ts => ts.TaskId == taskId &&
                      ts.ScriptId == scriptId &&
                      ts.AssigneeUserId == speakerId, ct);

    public Task<List<TaskScript>> GetSkippedScriptItemsForSpeakerAsync(
        string scriptId, long speakerId, long taskId, CancellationToken ct = default) =>
        db.TaskScripts
            .Where(ts => ts.ScriptId == scriptId &&
                         ts.TaskId == taskId &&
                         ts.AssigneeUserId == speakerId &&
                         ts.Status == TaskScriptStatus.Skipped)
            .ToListAsync(ct);

    public Task<int> CountPendingRecordingItemsAsync(CancellationToken ct = default) =>
        db.TaskScripts.AsNoTracking().CountAsync(ts =>
            ts.Status == TaskScriptStatus.Pending &&
            ts.Task.TaskType == TaskType.Recording &&
            ts.Task.Status != WorkTaskStatus.Cancelled, ct);

    public Task<TaskRecording?> GetRecordingItemAsync(
        long taskId, string recordingId, CancellationToken ct = default) =>
        db.TaskRecordings.FirstOrDefaultAsync(tr => tr.TaskId == taskId && tr.RecordingId == recordingId, ct);

    public Task<List<TaskRecording>> GetQueuedRecordingItemsAsync(
        string recordingId, CancellationToken ct = default) =>
        db.TaskRecordings
            .Where(tr => tr.RecordingId == recordingId && tr.Status == TaskRecordingStatus.Queued)
            .ToListAsync(ct);

    public Task<List<TaskRecording>> GetQueuedRecordingItemsByScriptAsync(
        string scriptId, CancellationToken ct = default) =>
        db.TaskRecordings
            .Where(tr => tr.Recording.ScriptId == scriptId && tr.Status == TaskRecordingStatus.Queued)
            .ToListAsync(ct);

    public Task<List<TaskScript>> GetPendingScriptItemsAsync(
        string scriptId, CancellationToken ct = default) =>
        db.TaskScripts
            .Where(ts => ts.ScriptId == scriptId && ts.Status == TaskScriptStatus.Pending)
            .ToListAsync(ct);

    public Task<List<TaskScript>> GetTaskScriptItemsAsync(
        string scriptId, CancellationToken ct = default) =>
        db.TaskScripts
            .Where(ts => ts.ScriptId == scriptId && ts.Status != TaskScriptStatus.Rejected)
            .ToListAsync(ct);

    public async Task ReplaceDiscardedAsync(long taskId, long speakerId, CancellationToken ct)
    {
        var task = await GetForUpdateAsync(taskId, ct);
        if (task is null || task.Status == WorkTaskStatus.Cancelled || task.TaskType != TaskType.Recording)
            return;
        if (task.CoordinationStage != null || task.ParentTaskId != null || task.RetakeUntil <= clock.GetUtcNow()) return;
        if (await PromoteBufferScriptAsync(taskId, speakerId, ct) is not null) return;

        // A permanently discarded pair leaves a hole in this speaker's package.
        // Prefer the same wave, then the shared pool if the task allows it.
        var eligible = AvailableWarehouseScripts(db)
            .Where(s => s.Domain == task.Domain && !s.TaskScripts.Any(x => x.TaskId == taskId))
            .Where(s => (task.WaveId != null && s.WaveId == task.WaveId) ||
                (!task.WarehouseWaveOnly && s.WaveId == null && s.ContributionTaskId == null &&
                 (task.ImportBatchId == null || s.ImportBatchId == task.ImportBatchId)));
        var candidates = await eligible.OrderByDescending(s => s.WaveId != null)
            .ThenBy(s => s.CreatedAt).ThenBy(s => s.ScriptId)
            .Select(s => s.ScriptId).Take(16).ToArrayAsync(ct);
        if (candidates.Length == 0) return;
        var locked = await db.Scripts.FromSqlInterpolated($"""
            SELECT * FROM script WHERE script_id = ANY ({candidates})
            ORDER BY wave_id NULLS LAST, created_at, script_id LIMIT 1 FOR UPDATE SKIP LOCKED
            """).AsNoTracking().ToListAsync(ct);
        if (locked.Count == 0) return;
        var id = locked[0].ScriptId;
        if (!await eligible.AnyAsync(s => s.ScriptId == id, ct)) return;
        db.TaskScripts.Add(new TaskScript
        {
            TaskId = taskId, ScriptId = id, AssigneeUserId = speakerId,
            Status = TaskScriptStatus.Pending, IncludedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    public Task<long?> PromoteBufferScriptAsync(
        long taskId, long? assigneeUserId, CancellationToken ct = default) =>
        db.Database.SqlQuery<long?>(
                $"SELECT fn_promote_task_script_buffer({taskId}, {assigneeUserId}) AS \"Value\"")
            .FirstOrDefaultAsync(ct);

    public Task<List<TaskScript>> GetPendingScriptItemsForSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default) =>
        db.TaskScripts
            .Where(ts => ts.ScriptId == scriptId &&
                         ts.Status == TaskScriptStatus.Pending &&
                         (ts.AssigneeUserId == null || ts.AssigneeUserId == speakerId))
            .ToListAsync(ct);

    public Task<List<TaskScript>> GetCompletedScriptItemsAsync(
        string scriptId, CancellationToken ct = default) =>
        db.TaskScripts
            .Where(ts => ts.ScriptId == scriptId && ts.Status == TaskScriptStatus.Completed)
            .ToListAsync(ct);

    public Task<List<TaskScript>> GetCompletedScriptItemsForSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default) =>
        db.TaskScripts
            .Where(ts => ts.ScriptId == scriptId &&
                         ts.Status == TaskScriptStatus.Completed &&
                         (ts.AssigneeUserId == null || ts.AssigneeUserId == speakerId))
            .ToListAsync(ct);

    public Task<List<TaskRecording>> GetReviewedRecordingItemsAsync(
        string recordingId, CancellationToken ct = default) =>
        db.TaskRecordings
            .Where(tr => tr.RecordingId == recordingId && tr.Status == TaskRecordingStatus.Reviewed)
            .ToListAsync(ct);

    public Task<AppUser?> GetUserWithRoleAsync(long userId, CancellationToken ct = default) =>
        db.AppUsers.AsNoTracking().Include(u => u.Role).FirstOrDefaultAsync(u => u.UserId == userId, ct);

    public async Task<List<AssignableUserRow>> GetAssignableUsersAsync(RoleName role, DateTimeOffset now, CancellationToken ct = default)
    {
        // speaker prioritization — reuse v_speaker_performance + assignment load.
        // Sort ranked-first (approval DESC, overdue ASC, load ASC); name last for stability.
        // Speakers with no recordings have NULL rate and sort after rated speakers.
        var users = await db.AppUsers.AsNoTracking()
            .Where(u => u.Status == UserStatus.Active && u.Role.RoleName == role && u.Email != AiReviewer.Email)
            .LeftJoin(db.SpeakerPerformance, u => u.UserId, perf => perf.UserId, (u, perf) => new { u, perf })
            .Select(x => new
            {
                x.u.UserId,
                x.u.FullName,
                x.u.Email,
                x.u.Phone,
                Role = x.u.Role.RoleName,
                ActiveTasks = db.TaskAssignments.Count(a =>
                    a.UserId == x.u.UserId &&
                    a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled &&
                    (a.Task.Status == WorkTaskStatus.InProgress)),
                TotalTarget = db.TaskAssignments
                    .Where(a =>
                        a.UserId == x.u.UserId &&
                        a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled &&
                        (a.Task.Status == WorkTaskStatus.InProgress))
                    // Quota riêng đã có từ V12; task cũ chưa backfill thì tạm tính cả task.
                    .Sum(a => (int?)(a.TargetQty ?? a.Task.TargetQty)) ?? 0,
                OverdueTasks = db.TaskAssignments.Count(a =>
                    a.UserId == x.u.UserId &&
                    a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled &&
                    (a.Task.Status == WorkTaskStatus.InProgress) &&
                    a.Task.Deadline != null && a.Task.Deadline < now),
                ReviewedCount = (long?)(x.perf!.Approved + x.perf.Rejected) ?? 0,
                ApprovedCount = (long?)x.perf!.Approved ?? 0,
                ApprovalRatePct = x.perf!.ApprovalRatePct,
                ActiveVideoCount = db.TaskVideos.Count(tv =>
                    tv.Status != TaskVideoStatus.Reviewed &&
                    tv.Status != TaskVideoStatus.Reassigned &&
                    tv.Status != TaskVideoStatus.Cancelled &&
                    (tv.TranscriptReviewerUserId == x.u.UserId || tv.LabelsReviewerUserId == x.u.UserId))
            })
            .ToListAsync(ct);

        if (role == RoleName.Reviewer)
        {
            var decisions = await db.ReviewerPerformance.AsNoTracking()
                .Select(x => new { x.UserId, x.Approvals, x.Rejections })
                .ToDictionaryAsync(x => x.UserId, ct);
            users = users.Select(u =>
            {
                decisions.TryGetValue(u.UserId, out var stats);
                var approved = stats?.Approvals ?? 0;
                var total = approved + (stats?.Rejections ?? 0);
                return u with
                {
                    ReviewedCount = total, ApprovedCount = approved,
                    ApprovalRatePct = total == 0 ? null : Math.Round(100m * approved / total, 2)
                };
            }).ToList();
        }

        return [.. users
            .OrderByDescending(u => u.ApprovalRatePct.HasValue)
            .ThenByDescending(u => u.ApprovalRatePct)
            .ThenBy(u => u.OverdueTasks)
            .ThenBy(u => u.ActiveTasks)
            .ThenBy(u => u.FullName)
            .Select(u => new AssignableUserRow(
                u.UserId, u.FullName, u.Role, u.ActiveTasks, u.TotalTarget,
                u.ApprovalRatePct, u.OverdueTasks, u.Email, u.Phone, u.ActiveVideoCount, u.ReviewedCount, u.ApprovedCount))];
    }

    public Task<bool> IsActiveTaskOfAsync(
        long taskId, long userId, TaskType type, CancellationToken ct = default) =>
        db.WorkTasks.AsNoTracking().AnyAsync(t =>
            t.TaskId == taskId &&
            t.TaskType == type &&
            // chỉ task đã huỷ mới chặn — task đủ chỉ tiêu vẫn nhận thêm việc.
            t.Status != WorkTaskStatus.Cancelled &&
            t.Assignments.Any(a => a.UserId == userId && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled), ct);

    public Task<long?> GetContributionTaskIdForReviewTaskAsync(long reviewTaskId, CancellationToken ct = default) =>
        db.WorkTasks.AsNoTracking()
            .Where(t => t.TaskId == reviewTaskId && t.TaskType == TaskType.Review)
            .Select(t => t.ContributionTaskId)
            .FirstOrDefaultAsync(ct);

    public Task<bool> IsActiveReviewTaskForContributionAsync(
        long contributionTaskId, long reviewerId, CancellationToken ct = default) =>
        db.WorkTasks.AsNoTracking().AnyAsync(t =>
            t.ContributionTaskId == contributionTaskId &&
            t.TaskType == TaskType.Review &&
            t.Status != WorkTaskStatus.Cancelled &&
            t.Assignments.Any(a => a.UserId == reviewerId &&
                a.AssignmentStatus != AssignmentStatus.Reassigned &&
                a.AssignmentStatus != AssignmentStatus.Cancelled), ct);

    public async Task<HashSet<string>> FindRecordingsQueuedInOtherActiveTasksAsync(
        string[] recordingIds, long excludeTaskId, CancellationToken ct = default)
    {
        if (recordingIds.Length == 0) return [];

        var rows = await db.TaskRecordings.AsNoTracking()
            .Where(tr => recordingIds.Contains(tr.RecordingId) && tr.TaskId != excludeTaskId &&
                         tr.Status == TaskRecordingStatus.Queued &&
                         // task đủ chỉ tiêu vẫn giữ mục chưa duyệt nên vẫn tính là "đang giữ".
                         tr.Task.Status != WorkTaskStatus.Cancelled)
            .Select(tr => tr.RecordingId)
            .Distinct()
            .ToListAsync(ct);

        return [.. rows];
    }

    public async Task<HashSet<string>> GetAvailableSelectedScriptIdsAsync(
        List<string> ids, string domain, long? waveId, long? batchId, long? contributionTaskId,
        bool freePoolOnly, CancellationToken ct)
    {
        await db.Scripts.FromSqlInterpolated($"""
            SELECT * FROM script WHERE script_id = ANY ({ids.ToArray()})
            ORDER BY script_id FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);

        var scripts = AvailableWarehouseScripts(db)
            .Where(s => ids.Contains(s.ScriptId) && s.Domain == domain);
        if (waveId.HasValue)
            scripts = EligibleForWave(db, scripts, waveId.Value, freePoolOnly);
        if (batchId.HasValue) scripts = scripts.Where(s => s.ImportBatchId == batchId);
        if (contributionTaskId.HasValue) scripts = scripts.Where(s => s.ContributionTaskId == contributionTaskId);
        if (freePoolOnly)
            scripts = scripts.Where(s => s.WaveId == null && s.ContributionTaskId == null &&
                (s.ImportBatchId == null || db.FreeBatchScripts.Any(f => f.ScriptId == s.ScriptId)));

        return (await scripts.Select(s => s.ScriptId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<List<string>> GetWarehouseWaveScriptIdsAsync(long waveId, string domain, int count, string[]? ids,
        CancellationToken ct, long? excludeTaskId = null)
    {
        var available = AvailableWarehouseScripts(db).Where(s => s.WaveId == waveId && s.Domain == domain);
        if (excludeTaskId.HasValue)
            available = available.Where(s => !s.TaskScripts.Any(item => item.TaskId == excludeTaskId.Value));
        var candidates = ids ?? await available.OrderBy(s => s.ScriptId).Take(count)
            .Select(s => s.ScriptId).ToArrayAsync(ct);
        await db.Scripts.FromSqlInterpolated($"""
            SELECT * FROM script WHERE script_id = ANY ({candidates}) ORDER BY script_id FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);
        return await available.Where(s => candidates.Contains(s.ScriptId)).OrderBy(s => s.ScriptId)
            .Select(s => s.ScriptId).ToListAsync(ct);
    }

    public static IQueryable<Script> EligibleForWave(CodeSwitchLabelDbContext db, IQueryable<Script> scripts,
        long waveId, bool freePoolOnly) =>
        scripts.Where(s => s.WaveId == waveId ||
            (s.WaveId == null && s.ContributionTaskId == null &&
             (freePoolOnly || db.FreeBatchScripts.Any(f => f.ScriptId == s.ScriptId))));

    public static IQueryable<Script> AvailableWarehouseScripts(CodeSwitchLabelDbContext db) =>
        db.Scripts.AsNoTracking()
            .Where(s => s.Status == ScriptStatus.Validated)
            .Where(s => !s.Recordings.Any(r => r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview))
            .Where(s => !db.ScriptProposals.Any(p => p.ScriptId == s.ScriptId && p.Status == ProposalStatus.Pending))
            .Where(s => !s.TaskScripts.Any(ts => ts.Task.TaskType == TaskType.Recording &&
                ts.Task.Status != WorkTaskStatus.Cancelled &&
                (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer ||
                 ts.Status == TaskScriptStatus.Reported || ts.Status == TaskScriptStatus.Skipped)));

    public Task<List<Script>> GetScriptsAsync(string[] ids, CancellationToken ct = default) =>
        db.Scripts.AsNoTracking()
            .Include(s => s.Recordings)
            .Where(s => ids.Contains(s.ScriptId))
            .ToListAsync(ct);

    public Task<List<Recording>> GetRecordingsWithReviewsAsync(string[] ids, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking()
            .Include(r => r.Reviews)
            .Where(r => ids.Contains(r.RecordingId))
            .ToListAsync(ct);

    public async Task<List<string>> FindScriptCandidatesAsync(
        long taskId, long[] assigneeIds, string? domain, int count, string[] excludedIds,
        CancellationToken ct = default)
    {
        var waveId = await db.WorkTasks.AsNoTracking()
            .Where(t => t.TaskId == taskId)
            .Select(t => t.WaveId)
            .SingleAsync(ct);
        var query = db.Scripts
            .AsNoTracking()
            .Where(s => s.Status == ScriptStatus.Validated && s.ContributionTaskId == null);

        if (waveId.HasValue)
            query = query.Where(s => s.WaveId == waveId || s.WaveId == null);
        else
            query = query.Where(s => s.WaveId == null);
        query = query.Where(s => !s.Proposals.Any(p => p.Status == ProposalStatus.Pending));
        if (domain is not null) query = query.Where(s => s.Domain == domain);
        if (excludedIds.Length > 0) query = query.Where(s => !excludedIds.Contains(s.ScriptId));

        if (assigneeIds.Length > 0)
        {
            var ids = assigneeIds;

            // Mỗi người nhận cần câu CHÍNH HỌ chưa thu đủ và câu chưa nằm trong task
            // này cho chính họ. Hai Speaker khác nhau dùng chung một câu là hợp lệ.
            query = query
                .Where(s => ids.Any(userId =>
                    (!s.Recordings.Any(r => r.SpeakerId == userId &&
                        r.SentenceVariant == SentenceVariant.CodeSwitching &&
                        (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved)) ||
                     !s.Recordings.Any(r => r.SpeakerId == userId &&
                        r.SentenceVariant == SentenceVariant.PureVietnamese &&
                        (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved))) &&
                    !s.TaskScripts.Any(ts =>
                        ts.TaskId == taskId &&
                        (ts.AssigneeUserId == userId || ts.Status == TaskScriptStatus.Buffer))))
                // Chưa nằm trong task thu âm khác đang giao cho CHÍNH những người này.
                .Where(s => !s.TaskScripts.Any(ts =>
                    ts.Status == TaskScriptStatus.Buffer &&
                    ts.Task.Status != WorkTaskStatus.Cancelled))
                .Where(s => !s.TaskScripts.Any(ts =>
                    (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Skipped) &&
                    // task đủ chỉ tiêu vẫn giữ mục chưa xong nên vẫn tính là "đang giữ".
                    ts.Task.Status != WorkTaskStatus.Cancelled &&
                    ts.Task.Assignments.Any(a =>
                        ids.Contains(a.UserId) && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled)));
        }
        else
        {
            // Chưa giao cho ai thì chỉ lấy câu chưa ai thu (bỏ qua bản trượt QC
            // và bản bị từ chối), để giao cho người nào cũng được.
            query = query.Where(s => !s.Recordings.Any(r =>
                r.Status != RecordingStatus.QcFailed && r.Status != RecordingStatus.Rejected));
        }

        return await query
            .OrderBy(s => waveId.HasValue && s.WaveId == waveId ? 0 : 1)
            // FIFO theo ngày nhập câu, không phải theo mã câu.
            .ThenBy(s => s.CreatedAt)
            .ThenBy(s => s.ScriptId)
            .Select(s => s.ScriptId)
            .Take(count)
            .ToListAsync(ct);
    }

    public Task<List<string>> FindRecordingCandidatesAsync(
        long taskId, long[] assigneeIds, long? speakerId, int count,
        int roundsRequired, string[] excludedIds, CancellationToken ct = default)
    {
        var query = db.Recordings
            .AsNoTracking()
            .Where(r => r.Status == RecordingStatus.PendingReview)
            .Where(r => r.Reviews.Count < roundsRequired)
            .Where(r => !r.TaskRecordings.Any(tr => tr.TaskId == taskId))
            // Chưa bị một task duyệt khác còn nhận việc giữ (gồm task đủ chỉ tiêu).
            .Where(r => !r.TaskRecordings.Any(tr =>
                tr.Status == TaskRecordingStatus.Queued &&
                tr.Task.Status != WorkTaskStatus.Cancelled));

        if (excludedIds.Length > 0) query = query.Where(r => !excludedIds.Contains(r.RecordingId));

        if (speakerId.HasValue) query = query.Where(r => r.SpeakerId == speakerId.Value);

        if (assigneeIds.Length > 0)
        {
            var ids = assigneeIds;

            // Bản ghi phải do người NGOÀI nhóm nhận task mà thu, và chưa có ai trong
            // nhóm nào duyệt rồi — nếu không sẽ vi phạm luật duyệt mù 3 phiếu.
            query = query
                .Where(r => !ids.Contains(r.SpeakerId))
                .Where(r => !r.Reviews.Any(v => ids.Contains(v.ReviewerId)));
        }

        return query
            .OrderBy(r => r.RecordedAt)
            .Select(r => r.RecordingId)
            .Take(count)
            .ToListAsync(ct);
    }

    public Task<List<string>> GetRecordableScriptIdsByDomainAsync(
        string domain, long speakerId, int count, CancellationToken ct = default) =>
        db.Scripts
            .AsNoTracking()
            .Where(s => s.Status == ScriptStatus.Validated && s.Domain == domain && s.ContributionTaskId == null)
            // Speaker đã có bản đang chờ duyệt/đạt cho câu này thì không giao lại;
            // bản trượt QC hoặc bị từ chối vẫn thu lại được.
            .Where(s => !s.Recordings.Any(r =>
                r.SpeakerId == speakerId &&
                (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved)))
            // Đã là việc Pending/Skipped của chính Speaker này trong task khác còn chạy.
            .Where(s => !s.TaskScripts.Any(ts =>
                (ts.Status == TaskScriptStatus.Buffer ||
                 (ts.AssigneeUserId == speakerId &&
                  (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Skipped))) &&
                ts.Task.TaskType == TaskType.Recording &&
                ts.Task.Status != WorkTaskStatus.Cancelled))
            .OrderBy(s => s.ScriptId)
            .Select(s => s.ScriptId)
            .Take(count)
            .ToListAsync(ct);

    public async Task<List<string>> GetBlockedItemIdsAsync(
        long taskId, long userId, TaskType type, CancellationToken ct = default)
    {
        if (type != TaskType.Recording)
        {
            return await db.TaskRecordings
                .AsNoTracking()
                .Where(tr => tr.TaskId == taskId && tr.Status == TaskRecordingStatus.Queued)
                // Bản của chính mình, hoặc mình đã duyệt rồi, thì không duyệt (lại) được.
                .Where(tr => tr.Recording.SpeakerId == userId ||
                             tr.Recording.Reviews.Any(v => v.ReviewerId == userId))
                .OrderBy(tr => tr.RecordingId)
                .Select(tr => tr.RecordingId)
                .ToListAsync(ct);
        }

        // Người này đã nộp đủ cả hai biến thể (chờ duyệt/đạt) thì không còn việc để làm.
        // Chỉ xét mục thuộc về người này (hoặc chưa gán ai) — mục của Speaker khác không
        // phải việc của họ. Trả khoá thay thế để gỡ đúng dòng khi một câu có nhiều Speaker.
        var fullyDone = await db.TaskScripts
            .AsNoTracking()
            .Where(ts => ts.TaskId == taskId && ts.Status == TaskScriptStatus.Pending)
            .Where(ts => ts.AssigneeUserId == null || ts.AssigneeUserId == userId)
            .Where(ts => ts.Script.Recordings.Any(r => r.SpeakerId == userId &&
                         r.SentenceVariant == SentenceVariant.CodeSwitching &&
                         (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved)) &&
                         ts.Script.Recordings.Any(r => r.SpeakerId == userId &&
                         r.SentenceVariant == SentenceVariant.PureVietnamese &&
                         (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved)))
            .Select(ts => ts.TaskScriptId)
            .ToListAsync(ct);

        return [.. fullyDone.Select(id => id.ToString()).OrderBy(id => id)];
    }

    public Task<bool> HasSubmittedRecordingAsync(
        string scriptId, long? speakerId, CancellationToken ct = default) =>
        db.Recordings.AsNoTracking().AnyAsync(r =>
            r.ScriptId == scriptId &&
            (speakerId == null || r.SpeakerId == speakerId) &&
            (r.Status == RecordingStatus.PendingReview || r.Status == RecordingStatus.Approved), ct);

    public async Task<bool> IsScriptFullyApprovedForSpeakerAsync(
        string scriptId, long speakerId, CancellationToken ct = default)
    {
        // Đủ hai biến thể của CHÍNH Speaker này. Bản của người khác không tính —
        // hai Speaker có thể cùng thu một cặp câu.
        var approved = await db.Recordings.AsNoTracking()
            .Where(r => r.ScriptId == scriptId &&
                        r.SpeakerId == speakerId &&
                        r.Status == RecordingStatus.Approved)
            .Select(r => r.SentenceVariant)
            .Distinct()
            .CountAsync(ct);

        return approved == 2;
    }

    public async Task<(int Submitted, int Approved)> GetSpeakerTotalsAsync(
        long speakerId, CancellationToken ct = default)
    {
        if (reads != null && InteractiveReads.OutsideTransaction(db))
        {
            var counts = await reads.TotalsAsync(speakerId, ct);
            return (counts.Submitted, counts.Approved);
        }

        var totals = await db.Recordings.AsNoTracking()
            .Where(r => r.SpeakerId == speakerId && r.Status != RecordingStatus.QcFailed)
            .GroupBy(r => r.SpeakerId)
            .Select(g => new { Submitted = g.Count(), Approved = g.Count(r => r.Status == RecordingStatus.Approved) })
            .SingleOrDefaultAsync(ct);
        return totals is null ? (0, 0) : (totals.Submitted, totals.Approved);
    }

    public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);

    /// <summary>
    /// quota hiển thị cho lượt giao cũ chưa có target_qty (dữ liệu trước V12).
    /// Chia "phần nguyên + dư" (cùng công thức backfill V12 và SplitQuota bên service):
    /// tổng các phần đúng bằng chỉ tiêu task. Min 1 cho dữ liệu cũ bất thường.
    /// </summary>
    private static int[] SplitQuota(int targetQty, int assigneeCount)
    {
        if (assigneeCount <= 0) return [];

        var baseQty = targetQty / assigneeCount;
        var remainder = targetQty % assigneeCount;
        var quotas = new int[assigneeCount];

        for (var i = 0; i < assigneeCount; i++)
        {
            quotas[i] = Math.Max(1, baseQty + (i < remainder ? 1 : 0));
        }

        return quotas;
    }

    /// <summary>
    /// Chiếu task sang TaskRow, gồm cả người đang nhận và các con số tiến độ.
    /// Task duyệt ghép với task ghi âm đếm theo cặp câu.
    /// </summary>
    public Task<List<TaskRow>> GetFamilyAsync(long[] ids,CancellationToken ct) =>
        reads != null && InteractiveReads.OutsideTransaction(db) && ids.Length <= 32 ? reads.FamilyAsync(ids, ct) :
        ProjectRows(db.WorkTasks.AsNoTracking().Where(t => ids.Contains(t.TaskId) ||
            (t.TaskType == TaskType.Review && t.RecordingTaskId.HasValue && ids.Contains(t.RecordingTaskId.Value)) ||
            (t.ContributionTaskId.HasValue && ids.Contains(t.ContributionTaskId.Value)))).ToListAsync(ct);

    private IQueryable<TaskRow> ProjectRows(IQueryable<WorkTask> source, bool speakerView = false)
    {
        var completed = ReviewProgress.Completed(db);
        // Task completion waits for final outcomes across rounds. A rejected pair is settled.
        var settled = db.TaskRecordings
            .GroupBy(tr => new { tr.TaskId, tr.Recording.SpeakerId, tr.Recording.ScriptId })
            .Where(g => g.Any(tr => tr.Recording.Status == RecordingStatus.Rejected) ||
                g.Where(tr => tr.Status == TaskRecordingStatus.Reviewed)
                    .Select(tr => tr.Recording.SentenceVariant).Distinct().Count() == 2)
            .Select(g => g.Key);
        return source.Select(t => new TaskRow(
            t.TaskId,
            t.WaveId,
            t.Wave!.WaveName,
            t.TaskType,
            t.Domain,
            t.Description,
            t.Status,
            t.TargetQty,
            t.Deadline,
            t.CreatedAt,
            // lấy HẾT người nhận, không lấy .FirstOrDefault(). Trước đây khi task
            // có nhiều người thì DTO chỉ trả về một người tuỳ ý, còn lại biến mất khỏi
            // danh sách — người quản lý không thấy ai đang làm.
            t.Assignments
                .Where(a => a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled &&
                    (t.TaskType == TaskType.Review || t.TaskType == TaskType.Video || a.User.Role.RoleName != RoleName.Reviewer))
                .OrderBy(a => a.User.FullName)
                .ThenBy(a => a.UserId)
                .Select(a => new TaskAssigneeRow(
                    a.UserId,
                    a.User.FullName,
                    a.TargetQty,
                    t.TaskType == TaskType.Recording
                        ? db.TaskScripts.Count(ts => ts.TaskId == t.TaskId &&
                            ts.Status == TaskScriptStatus.Completed &&
                            (ts.AssigneeUserId == a.UserId ||
                             (ts.AssigneeUserId == null && ts.Script.Recordings.Any(r =>
                                 r.SpeakerId == a.UserId && r.Status == RecordingStatus.Approved))))
                        : t.TaskType == TaskType.Contribution
                            ? db.Scripts.Count(s => s.ContributionTaskId == t.TaskId &&
                                s.CreatedBy == a.UserId)
                            : t.TaskType == TaskType.Video
                                ? t.TaskVideos.Count(tv =>
                                    tv.Status == TaskVideoStatus.Reviewed &&
                                    (tv.TranscriptReviewerUserId == a.UserId || tv.LabelsReviewerUserId == a.UserId))
                                : t.ContributionTaskId.HasValue
                                    ? db.ScriptReviews.Count(sr => sr.UserId == a.UserId &&
                                        sr.Script.ContributionTaskId == t.ContributionTaskId)
                                : completed.Count(rv => rv.TaskId == t.TaskId && rv.ReviewerId == a.UserId) +
                                  db.ScriptProposals.Count(p => p.Kind == ProposalKind.Report &&
                                      p.ReviewTaskId == t.TaskId && p.DecidedBy == a.UserId),
                    t.TaskType == TaskType.Review && t.ContributionTaskId.HasValue
                        ? db.ScriptReviews.Count(sr => sr.UserId == a.UserId &&
                            sr.Script.ContributionTaskId == t.ContributionTaskId && sr.Action == ScriptReviewAction.Rejected)
                        : t.TaskType == TaskType.Review
                        ? completed.Count(rv => rv.TaskId == t.TaskId && rv.ReviewerId == a.UserId && rv.Rejected) +
                          db.ScriptProposals.Count(p => p.Kind == ProposalKind.Report &&
                              p.ReviewTaskId == t.TaskId && p.DecidedBy == a.UserId &&
                              p.Status == ProposalStatus.Rejected)
                        : 0))
                .ToList(),
            t.CoordinatedSubmitted ?? (t.TaskType == TaskType.Recording
                ? db.Recordings.Count(r => r.TaskId == t.TaskId && r.Status != RecordingStatus.QcFailed)
                : t.TaskType == TaskType.Contribution
                    ? db.Scripts.Count(s => s.ContributionTaskId == t.TaskId)
                    : t.TaskType == TaskType.Video
                        ? t.TaskVideos.Count(tv => tv.Status == TaskVideoStatus.InReview || tv.Status == TaskVideoStatus.Reviewed)
                        : t.ContributionTaskId.HasValue
                            ? db.Scripts.Count(s => s.ContributionTaskId == t.ContributionTaskId && s.Reviews.Any())
                        : t.RecordingTaskId != null ? t.TaskRecordings
                            .Where(tr => tr.Recording.Reviews.Any(v => v.TaskId == t.TaskId) ||
                                (tr.Status == TaskRecordingStatus.Reviewed && tr.Recording.DiscardedBy != null))
                            .Select(tr => new { tr.Recording.SpeakerId, tr.Recording.ScriptId }).Distinct().Count()
                        : db.Reviews.Count(v => v.TaskId == t.TaskId) +
                          db.ScriptProposals.Count(p =>
                              p.Kind == ProposalKind.Report && p.ReviewTaskId == t.TaskId && p.DecidedBy != null)),
            t.CoordinatedDone ?? (t.TaskType == TaskType.Recording
                ? t.TaskScripts.Count(ts =>
                    ts.Status == TaskScriptStatus.Completed)
                : t.TaskType == TaskType.Contribution
                    ? db.Scripts.Count(s => s.ContributionTaskId == t.TaskId)
                    : t.TaskType == TaskType.Video
                        ? t.TaskVideos.Count(tv => tv.Status == TaskVideoStatus.Reviewed)
                        : t.ContributionTaskId.HasValue
                            ? db.Scripts.Count(s => s.ContributionTaskId == t.ContributionTaskId && s.Reviews.Any())
                        : t.RecordingTaskId != null ? settled.Count(pair => pair.TaskId == t.TaskId)
                        : t.TaskRecordings.Count(tr => tr.Status == TaskRecordingStatus.Reviewed) +
                          db.ScriptProposals.Count(p =>
                              p.Kind == ProposalKind.Report && p.ReviewTaskId == t.TaskId && p.DecidedBy != null)),
            t.TaskType == TaskType.Recording
                ? t.TaskScripts.Count(ts =>
                    ts.Status != TaskScriptStatus.Rejected && ts.Status != TaskScriptStatus.Reported &&
                    ts.Status != TaskScriptStatus.Buffer &&
                    ts.Script.Recordings.Any(cs => cs.TaskId == t.TaskId &&
                        (ts.AssigneeUserId == null || cs.SpeakerId == ts.AssigneeUserId) &&
                        cs.SentenceVariant == SentenceVariant.CodeSwitching && cs.Status != RecordingStatus.QcFailed &&
                        ts.Script.Recordings.Any(vi => vi.TaskId == t.TaskId && vi.SpeakerId == cs.SpeakerId &&
                            vi.SentenceVariant == SentenceVariant.PureVietnamese && vi.Status != RecordingStatus.QcFailed)))
                : t.TaskType == TaskType.Contribution
                    ? db.Scripts.Count(s => s.ContributionTaskId == t.TaskId && s.Status != ScriptStatus.Rejected)
                    : t.TaskType == TaskType.Video
                        ? t.TaskVideos.Count(tv => tv.Status != TaskVideoStatus.Reassigned && tv.Status != TaskVideoStatus.Cancelled)
                        : 0,
            t.TaskType == TaskType.Recording
                ? t.TaskScripts.Count(ts => ts.Status != TaskScriptStatus.Rejected &&
                    (!speakerView || (ts.Status != TaskScriptStatus.Reported && ts.Status != TaskScriptStatus.Buffer)))
                : t.TaskType == TaskType.Contribution
                    ? db.Scripts.Count(s => s.ContributionTaskId == t.TaskId && s.Status != ScriptStatus.Rejected)
                    : t.TaskType == TaskType.Video
                        ? t.TaskVideos.Count(tv => tv.Status != TaskVideoStatus.Reassigned && tv.Status != TaskVideoStatus.Cancelled)
                        : t.ContributionTaskId.HasValue
                            ? db.Scripts.Count(s => s.ContributionTaskId == t.ContributionTaskId && s.Status != ScriptStatus.Rejected)
                            : t.TaskRecordings.Count(tr => tr.Status != TaskRecordingStatus.Skipped),
            t.TaskType == TaskType.Recording
                ? speakerView
                    ? t.TaskScripts.Where(ts => ts.Status != TaskScriptStatus.Buffer)
                        .Select(ts => ts.RootTaskScriptId ?? ts.TaskScriptId).Distinct().Count()
                    : t.TaskScripts.Count
                : t.TaskType == TaskType.Contribution
                    ? db.Scripts.Count(s => s.ContributionTaskId == t.TaskId)
                    : t.TaskType == TaskType.Video
                        ? t.TaskVideos.Count(tv => tv.Status != TaskVideoStatus.Reassigned && tv.Status != TaskVideoStatus.Cancelled)
                        : t.ContributionTaskId.HasValue
                            ? db.Scripts.Count(s => s.ContributionTaskId == t.ContributionTaskId)
                            : t.TaskRecordings.Count,
            t.ImportedQty,
            t.StartDate,
            t.AssignedManagerId,
            t.AssignedManager != null ? t.AssignedManager.FullName : null,
            t.ImportBatchId,
            t.ImportBatch != null ? t.ImportBatch.BatchName : null,
            (t.TaskType == TaskType.Recording || t.TaskType == TaskType.Contribution)
                ? t.Assignments
                    .Where(a => a.AssignmentStatus != AssignmentStatus.Reassigned &&
                        a.AssignmentStatus != AssignmentStatus.Cancelled &&
                        a.User.Role.RoleName == RoleName.Reviewer)
                    .OrderBy(a => a.User.FullName)
                    .ThenBy(a => a.UserId)
                    .Select(a => new TaskAssigneeRow(
                        a.UserId,
                        a.User.FullName,
                        a.TargetQty,
                        t.TaskType == TaskType.Recording
                            ? db.Reviews.Count(rv => rv.ReviewerId == a.UserId &&
                                db.TaskScripts.Any(ts => ts.TaskId == t.TaskId &&
                                    ts.ScriptId == rv.Recording.ScriptId)) +
                              db.ScriptProposals.Count(p => p.Kind == ProposalKind.Report &&
                                  p.ReportTaskScript != null && p.ReportTaskScript.TaskId == t.TaskId &&
                                  p.DecidedBy == a.UserId)
                            : t.TaskType == TaskType.Contribution
                                ? db.ScriptReviews.Count(sr => sr.UserId == a.UserId &&
                                    sr.Script.ContributionTaskId == t.TaskId)
                                : 0,
                        t.TaskType == TaskType.Recording
                            ? db.Reviews.Count(rv => rv.ReviewerId == a.UserId &&
                                rv.Decision == ReviewDecision.Rejected &&
                                db.TaskScripts.Any(ts => ts.TaskId == t.TaskId &&
                                    ts.ScriptId == rv.Recording.ScriptId)) +
                              db.ScriptProposals.Count(p => p.Kind == ProposalKind.Report &&
                                  p.ReportTaskScript != null && p.ReportTaskScript.TaskId == t.TaskId &&
                                  p.DecidedBy == a.UserId && p.Status == ProposalStatus.Rejected)
                            : t.TaskType == TaskType.Contribution
                                ? db.ScriptReviews.Count(sr => sr.UserId == a.UserId &&
                                    sr.Script.ContributionTaskId == t.TaskId &&
                                    sr.Action == ScriptReviewAction.Rejected)
                : 0))
                    .ToList()
                : null,
            t.RecordingTaskId,
            t.ContributionTaskId, t.ParentTaskId, t.ChildKind, t.CoordinationStage));
    }

    public async Task<(ImportBatch? Batch, string? Domain)> GetImportBatchWithDomainAsync(long batchId, CancellationToken ct = default)
    {
        var batch = await db.ImportBatches
            .FromSqlInterpolated($"SELECT * FROM import_batch WHERE batch_id = {batchId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (batch is null) return (null, null);
        var domain = await db.Scripts.AsNoTracking()
            .Where(s => s.ImportBatchId == batchId)
            .Select(s => s.Domain)
            .FirstOrDefaultAsync(ct);
        return (batch, domain);
    }

    public async Task<List<string>> GetAvailableScriptIdsInBatchAsync(
        long batchId, int count, CancellationToken ct = default)
    {
        var locked = await db.Scripts
            .FromSqlInterpolated($"""
                SELECT * FROM script
                WHERE import_batch_id = {batchId}
                  AND status = 'validated'
                ORDER BY script_id
                FOR UPDATE
                """)
            .ToListAsync(ct);
        var candidateIds = locked.Select(s => s.ScriptId).ToArray();

        return await db.Scripts.AsNoTracking()
            .Where(s => candidateIds.Contains(s.ScriptId))
            .Where(s => !s.Recordings.Any(r =>
                r.Status == RecordingStatus.Approved || r.Status == RecordingStatus.PendingReview))
            .Where(s => !s.TaskScripts.Any(ts =>
                ts.Task.Status == WorkTaskStatus.InProgress &&
                ts.Task.TaskType == TaskType.Recording &&
                (ts.Status == TaskScriptStatus.Pending || ts.Status == TaskScriptStatus.Buffer || ts.Status == TaskScriptStatus.Reported || ts.Status == TaskScriptStatus.Skipped)))
            .OrderBy(s => s.ScriptId)
            .Take(count)
            .Select(s => s.ScriptId)
            .ToListAsync(ct);
    }

    public Task<List<string>> GetAvailableScriptIdsInFreeDomainPoolAsync(
        string domain, int count, CancellationToken ct = default)
    {
        if (count <= 0) return Task.FromResult(new List<string>());
        return db.Scripts.FromSqlInterpolated($"""
            SELECT s.*
            FROM script s
            WHERE s.status = 'validated'
              AND s.domain = {domain}
              AND s.contribution_task_id IS NULL
              AND s.wave_id IS NULL
              AND (
                  EXISTS (SELECT 1 FROM free_batch_script fbs WHERE fbs.script_id = s.script_id)
                  OR s.import_batch_id IS NULL
              )
              AND NOT EXISTS (
                  SELECT 1 FROM recording r
                  WHERE r.script_id = s.script_id
                    AND r.status IN ('approved', 'pending_review')
              )
              AND NOT EXISTS (
                  SELECT 1 FROM script_proposal p
                  WHERE p.script_id = s.script_id
                    AND p.status = 'pending'
              )
              AND NOT EXISTS (
                  SELECT 1 FROM task_script ts
                  JOIN task t ON t.task_id = ts.task_id
                  WHERE ts.script_id = s.script_id
                    AND t.status <> 'cancelled'
                    AND t.task_type = 'recording'
                    AND ts.status IN ('pending', 'buffer', 'reported')
              )
            ORDER BY s.script_id
            LIMIT {count}
            FOR UPDATE OF s SKIP LOCKED
            """)
            .AsNoTracking()
            .Select(s => s.ScriptId)
            .ToListAsync(ct);
    }

    public Task<List<string>> GetAvailableScriptIdsInContributionTaskAsync(
        long contributionTaskId, string domain, int count, CancellationToken ct = default)
    {
        if (count <= 0) return Task.FromResult(new List<string>());
        return db.Scripts.FromSqlInterpolated($"""
            SELECT s.*
            FROM script s
            WHERE s.status = 'validated'
              AND s.domain = {domain}
              AND s.contribution_task_id = {contributionTaskId}
              AND NOT EXISTS (
                  SELECT 1 FROM recording r
                  WHERE r.script_id = s.script_id
                    AND r.status IN ('approved', 'pending_review')
              )
              AND NOT EXISTS (
                  SELECT 1 FROM script_proposal p
                  WHERE p.script_id = s.script_id
                    AND p.status = 'pending'
              )
              AND NOT EXISTS (
                  SELECT 1 FROM task_script ts
                  JOIN task t ON t.task_id = ts.task_id
                  WHERE ts.script_id = s.script_id
                    AND t.status <> 'cancelled'
                    AND t.task_type = 'recording'
                    AND ts.status IN ('pending', 'buffer', 'reported')
              )
            ORDER BY s.script_id
            LIMIT {count}
            FOR UPDATE OF s SKIP LOCKED
            """)
            .AsNoTracking()
            .Select(s => s.ScriptId)
            .ToListAsync(ct);
    }

    public async Task<List<SourceVideo>> GetAssignableVideosByIdsAsync(IReadOnlyList<long> videoIds, CancellationToken ct = default, bool warehouseOnly = false, long? managerId = null)
    {
        await db.SourceVideos.FromSqlInterpolated($"""
            SELECT * FROM source_video WHERE source_video_id = ANY ({videoIds.ToArray()})
            ORDER BY source_video_id FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);
        if (warehouseOnly)
            return await AssignableWarehouseVideos(db, managerId).Where(v => videoIds.Contains(v.SourceVideoId)).ToListAsync(ct);

        return await db.SourceVideos
            .Where(v => videoIds.Contains(v.SourceVideoId) && v.Status == SourceVideoStatus.ReadyForTranscriptReview)
            .Where(v => !db.TaskVideos.Any(tv =>
                tv.SourceVideoId == v.SourceVideoId &&
                tv.Status != TaskVideoStatus.Reviewed &&
                tv.Status != TaskVideoStatus.Reassigned &&
                tv.Status != TaskVideoStatus.Cancelled))
            .ToListAsync(ct);
    }

    public static IQueryable<SourceVideo> VisibleWarehouseVideos(CodeSwitchLabelDbContext db, long? managerId) =>
        db.SourceVideos.Where(v => !managerId.HasValue || v.SubmittedBy == managerId || v.Submitter.Role.RoleName == RoleName.Admin);

    public static IQueryable<SourceVideo> AssignableWarehouseVideos(CodeSwitchLabelDbContext db, long? managerId) =>
        VisibleWarehouseVideos(db, managerId).Where(v =>
            v.Status == SourceVideoStatus.ReadyForTranscriptReview && v.Segments.Any() && v.ClaimedBy == null &&
            v.TranscriptAssignedTo == null && v.LabelsAssignedTo == null && !db.TaskVideos.Any(tv =>
                tv.SourceVideoId == v.SourceVideoId && (tv.Status == TaskVideoStatus.Queued || tv.Status == TaskVideoStatus.InReview)));

    public Task<List<SourceVideo>> GetAssignableVideosForAutoFillAsync(
        int count, IReadOnlyList<long> excludedVideoIds, CancellationToken ct = default) =>
        db.SourceVideos.FromSqlInterpolated($"""
            SELECT * FROM source_video
            WHERE status = 'ready_for_transcript_review'
              AND source_video_id <> ALL ({excludedVideoIds.ToArray()})
              AND NOT EXISTS (
                  SELECT 1 FROM task_video
                  WHERE task_video.source_video_id = source_video.source_video_id
                    AND task_video.status IN ('queued', 'in_review')
              )
            ORDER BY created_at DESC
            LIMIT {count}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);

    public void AddTaskVideos(IEnumerable<TaskVideo> videos) => db.TaskVideos.AddRange(videos);
}
