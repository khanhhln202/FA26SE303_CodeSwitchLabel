using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Abstractions;

public interface ITaskService
{
    Task<IReadOnlyList<ReviewerQuotaChange>> RecalculateRecordingQuotasAsync(
        long taskId, bool apply, CancellationToken ct = default);

    Task<RecordingStage> ScheduleAsync(long id, RecordingSchedule? schedule, long callerId, bool isAdmin, CancellationToken ct);
    Task<TaskDetailDto> CreateAsync(CreateTaskRequest request, long createdById, bool isAdmin = false, CancellationToken ct = default, bool includeItems = true);

    Task<PagedResult<TaskListItemDto>> SearchAsync(
        TaskSearchRequest request, long? callerId = null, bool isAdmin = false, CancellationToken ct = default);

    Task<TaskDetailDto> GetAsync(
        long taskId, long? callerId = null, bool isAdmin = false, CancellationToken ct = default);

    /// <summary>
    /// Lấy (hoặc tạo idempotent) task thu âm duy nhất của chiến dịch với chỉ tiêu riêng trong request.
    /// <paramref name="autoFill"/> tự lấp cặp câu đã duyệt nội dung cho tới khi đủ chỉ tiêu task.
    /// </summary>
    Task<TaskDetailDto> GetOrCreateRecordingTaskAsync(
        long waveId, CreateRecordingTaskRequest request, bool autoFill, long callerId, bool isAdmin,
        CancellationToken ct = default);

    Task<TaskDetailDto> UpdateAsync(
        long taskId, UpdateTaskRequest request, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    Task<AddTaskItemsResult> AddItemsAsync(
        long taskId, AddTaskItemsRequest request, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    Task<TaskDetailDto> RemoveItemAsync(
        long taskId, string itemId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    /// <summary>
    /// giao cho NHIỀU người cùng lúc — giao thêm, không đuổi người đang nhận.
    /// Chỉ tiêu là của cả nhóm nên không nhân theo số người.
    /// </summary>
    Task<TaskDetailDto> AssignAsync(
        long taskId, long[] userIds, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    /// <summary>
    /// Thay toàn bộ người nhận đang hoạt động bằng danh sách mới, kèm quota từng người.
    /// Ô quota trống được chia đều phần chỉ tiêu còn lại.
    /// </summary>
    Task<TaskDetailDto> SetAssignmentsAsync(
        long taskId, SetTaskAssignmentsRequest request, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    /// <summary>gỡ một người khỏi task, giữ lịch sử lượt giao.</summary>
    Task<TaskDetailDto> UnassignAsync(
        long taskId, long userId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    Task<TaskDetailDto> CancelAsync(
        long taskId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    /// <summary>Gắn task vào chiến dịch (attach/move), hoặc gỡ ra (detach) khi waveId = null.</summary>
    Task<TaskDetailDto> AttachAsync(
        long taskId, long? waveId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false, bool includeItems = true);

    /// <summary>Xoá vĩnh viễn task khỏi chiến dịch; bản ghi thu âm và lượt duyệt được giữ lại.</summary>
    Task DeleteFromWaveAsync(
        long waveId, long taskId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false);

    // Xoá cứng task rảnh (độc lập + chưa có việc).
    /// <summary>
    /// Xoá cứng một nhiệm vụ. Chỉ xoá được task rảnh (chưa gắn đợt nào và chưa có việc/lượt giao/mục nào).
    /// </summary>
    Task DeleteAsync(
        long taskId, CancellationToken ct = default,
        long? callerId = null, bool isAdmin = false);

    Task<IReadOnlyList<AssigneeSummaryDto>> GetAssigneeSummaryAsync(CancellationToken ct = default);

    Task<SpeakerProgressDto> GetSpeakerProgressAsync(long speakerId, CancellationToken ct = default);

    /// <summary>Người giao được loại task này, kèm khối lượng đang gánh.</summary>
    Task<IReadOnlyList<TaskPersonDto>> GetPeopleAsync(RoleName role, long actor, bool admin, CancellationToken ct);
    Task<IReadOnlyList<AssignableUserDto>> GetAssignableUsersAsync(TaskType taskType, CancellationToken ct = default);

    /// <summary>Minimum human reviewers before any tie-break.</summary>
    Task<int> GetMinimumRecordingReviewersAsync(CancellationToken ct = default);

    /// <summary>Tổng quan trang chủ Task Manager: chiến dịch phụ trách + tải từng người nhận.</summary>
    Task<TaskManagerOverviewDto> GetManagerOverviewAsync(
        long managerId, bool isAdmin, CancellationToken ct = default);
}

public record ReviewerQuotaChange(long TaskId, long AssignmentId, int? Previous, int Target);
