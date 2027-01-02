using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;

namespace CodeSwitchLabel.Services.Dtos;

public record RecordingSchedule(DateTimeOffset RecordingUntil, DateTimeOffset ReviewUntil,
    DateTimeOffset RetakeUntil, DateTimeOffset FinalReviewUntil, DateTimeOffset? ReserveUntil = null, long? Version = null);

public record RecordingStage(long RecordingTaskId, string Stage, RecordingSchedule? Schedule);

public record CreateTaskRequest
{
    public const int MaxVideos = 1000;

    /// <summary>Để trống (null) = tạo task độc lập, gắn vào chiến dịch sau. Có giá trị thì kiểm tra quota/hạn như cũ.</summary>
    [Range(1, long.MaxValue, ErrorMessage = "Chiến dịch không hợp lệ.")]
    public long? WaveId { get; init; }

    /// <summary>Tạo đợt cùng tên trong giao dịch tạo nhiệm vụ đóng góp.</summary>
    public bool CreateWaveFromTaskName { get; init; }

    /// <summary>Chỉ nhận câu từ đợt nguồn, kể cả khi bổ sung sau khi tạo.</summary>
    public bool WarehouseWaveOnly { get; init; }

    /// <summary>Xác thực video đã chọn theo điều kiện giao từ kho video.</summary>
    public bool WarehouseVideoOnly { get; init; }

    /// <summary>Task Review: task Recording tương ứng (tùy chọn; Reviewer cùng duyệt pool này).</summary>
    [Range(1, long.MaxValue)]
    public long? RecordingTaskId { get; init; }

    /// <summary>Task Review: task Contribution tương ứng (tùy chọn).</summary>
    [Range(1, long.MaxValue)]
    public long? ContributionTaskId { get; init; }

    /// <summary>
    /// Loại task bắt buộc. Recording cần Speaker và câu thu âm; Contribution nhận câu đóng góp;
    /// Review cần Reviewer và bản ghi; Video cần video hoặc chỉ tiêu.
    /// </summary>
    [Required(ErrorMessage = "Phải chọn loại task: Recording, Contribution, Review hoặc Video.")]
    public TaskType? TaskType { get; init; }

    /// <summary>
    /// Chủ đề của nhiệm vụ. Khi gắn vào chiến dịch, phải trùng chủ đề của chiến dịch —
    /// nếu không thì 422 task_domain_mismatch_wave.
    /// </summary>
    public string? Domain { get; init; }

    [StringLength(1000)]
    public string? Description { get; init; }

    /// <summary>Task thu âm: số CẶP CÂU. Task duyệt: số bản ghi. Task Video: tự tính theo số video nếu bỏ trống.</summary>
    [Range(1, 100_000)]
    public int? TargetQty { get; init; }

    /// <summary>Task Manager được Admin giao phụ trách task này (tùy chọn).</summary>
    [Range(1, long.MaxValue, ErrorMessage = "Quản lý không hợp lệ.")]
    public long? ManagerId { get; init; }

    /// <summary>Task thu âm: lấy câu sẵn sàng từ đúng một đợt nhập trong kho.</summary>
    [Range(1, long.MaxValue, ErrorMessage = "Đợt nhập không hợp lệ.")]
    public long? BatchId { get; init; }

    /// <summary>Task thu âm: chỉ lấy câu sẵn sàng từ Kho tự do theo Domain.</summary>
    public bool FreePoolOnly { get; init; }

    /// <summary>Task thu âm: lấy câu sẵn sàng từ Kho đóng góp của một Task Đóng góp.</summary>
    [Range(1, long.MaxValue, ErrorMessage = "Task đóng góp nguồn không hợp lệ.")]
    public long? SourceContributionTaskId { get; init; }

    /// <summary>Task Video: danh sách mã video ưu tiên đưa vào task.</summary>
    [MaxLength(MaxVideos)]
    public List<long>? VideoIds { get; init; }

    [MaxLength(MaxVideos)]
    public List<CreateVideoAssignmentRequest>? VideoAssignments { get; init; }

    /// <summary>Task Video: video không được tự động chọn để lấp chỉ tiêu.</summary>
    public List<long>? ExcludedVideoIds { get; init; }

    /// <summary>Gửi kèm múi giờ nào cũng được; backend đổi sang UTC trước khi lưu.</summary>
    [Required(ErrorMessage = "Phải đặt hạn hoàn thành.")]
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>Ngày bắt đầu task.</summary>
    [Required(ErrorMessage = "Phải chọn ngày bắt đầu.")]
    public DateOnly? StartDate { get; init; }

    /// <summary>thành viên nhận task ngay lúc tạo (tùy chọn). Không chọn thì giữ luồng hiện tại.</summary>
    public List<long>? AssigneeUserIds { get; init; }

    /// <summary>
    /// Task thu âm: các cặp câu đã duyệt nội dung lấy từ kho Admin. Có danh sách thì
    /// dùng đúng danh sách này và chia rời nhau cho từng Speaker; bỏ trống thì giữ
    /// cách tự chọn theo chủ đề như trước.
    /// </summary>
    [MaxLength(100_000, ErrorMessage = "Danh sách câu quá dài.")]
    public List<string>? ScriptIds { get; init; }

    /// <summary>true: quá hạn thì chặn nộp. Mặc định false để không đổi hành vi cũ.</summary>
    public bool EnforceDeadline { get; init; }
}

public record CreateVideoAssignmentRequest(
    [Range(1, long.MaxValue)] long SourceVideoId,
    [Range(1, long.MaxValue)] long ReviewerUserId);

public record CreateRecordingTaskRequest
{
    [Range(1, int.MaxValue, ErrorMessage = "Chỉ tiêu task phải lớn hơn 0.")]
    public int? TargetQty { get; init; }

    public DateOnly? StartDate { get; init; }

    public DateTimeOffset? Deadline { get; init; }
}

/// <summary>Tạo hai task cùng chiến dịch để bản ghi thu âm được chuyển sang hàng chờ duyệt.</summary>
public record CreateRecordingReviewTasksRequest
{
    public RecordingDays? Days { get; init; }
    public RecordingSchedule? Schedule { get; init; }
    public List<string>? ReserveScriptIds { get; init; }
    [Required]
    public CreateTaskRequest? Recording { get; init; }

    [Required]
    public CreateTaskRequest? Review { get; init; }
}

public record CreateContributionReviewTasksRequest
{
    public ContributionDays? Days { get; init; }
    public ContributionSchedule? Schedule { get; init; }
    [Required]
    public CreateTaskRequest? Contribution { get; init; }

    [Required]
    public CreateTaskRequest? Review { get; init; }
}

public record RecordingReviewTasksDto(TaskDetailDto Recording, TaskDetailDto Review);
public record ContributionReviewTasksDto(TaskDetailDto Contribution, TaskDetailDto Review);

/// <summary>Trường nào để trống thì giữ nguyên.</summary>
public record UpdateTaskRequest
{
    /// <summary>Đổi chủ đề được khi đổi cả chủ đề chiến dịch, hoặc khi task chưa gắn đợt nào.</summary>
    public string? Domain { get; init; }

    [StringLength(1000)]
    public string? Description { get; init; }

    [Range(1, 100_000)]
    public int? TargetQty { get; init; }

    public DateTimeOffset? Deadline { get; init; }

    public DateOnly? StartDate { get; init; }

    /// <summary>Bật/tắt khóa hạn cứng. Để trống thì giữ nguyên.</summary>
    public bool? EnforceDeadline { get; init; }

    /// <summary>
    /// Task Manager đổi trạng thái nhiệm vụ bằng tay. Gửi `InProgress` để mở
    /// lại một task đã xong, `Completed` để chốt sớm, `Cancelled` để dừng (giống nút Huỷ:
    /// mọi lượt giao đang hoạt động cũng chuyển sang `cancelled`).
    ///
    /// Giá trị này được giữ nguyên cho tới khi có việc thật xảy ra (nộp bản ghi, duyệt,
    /// đổi chỉ tiêu…) — lúc đó `TaskStateMachine` tính lại và có thể ghi đè. Đổi sang
    /// `InProgress` thì task mở lại ngay, không cần nâng chỉ tiêu nữa.
    /// </summary>
    public WorkTaskStatus? Status { get; init; }
}

/// <summary>Chọn đúng MỘT trong hai cách: gửi danh sách ids, hoặc gửi điều kiện autoFill.</summary>
public record AddTaskItemsRequest
{
    /// <summary>script_id với task thu âm, recording_id với task duyệt.</summary>
    public List<string> Ids { get; init; } = [];

    public AutoFillCriteria? AutoFill { get; init; }
}

public record AutoFillCriteria
{
    /// <summary>Số mục hợp lệ cần thêm; có thể ít hơn nếu đã hết ứng viên phù hợp.</summary>
    [Range(1, 1000, ErrorMessage = "Số mục cần lấy phải từ 1 đến 1000.")]
    public int Count { get; init; }

    /// <summary>Chỉ dùng cho task thu âm.</summary>
    public string? Domain { get; init; }

    /// <summary>Chỉ dùng cho task duyệt — duyệt theo từng người đọc.</summary>
    public long? SpeakerId { get; init; }
}

/// <summary>
/// giao cho NHIỀU người cùng lúc. Task ghi âm chia tổng chỉ tiêu giữa Speakers;
/// task Review ghép với recording chia hai lượt mỗi cặp giữa các Reviewer dùng chung hàng chờ.
/// </summary>
public record AssignTaskRequest
{
    /// <summary>Phải có ít nhất một người nhận. Trùng lặp trong danh sách được bỏ qua.</summary>
    [Required(ErrorMessage = "Phải chọn ít nhất một người nhận.")]
    [MinLength(1, ErrorMessage = "Phải chọn ít nhất một người nhận.")]
    public List<long> UserIds { get; init; } = [];
}

/// <summary>
/// Một người nhận trong danh sách giao việc. Để trống <see cref="TargetQty"/> thì backend
/// chia đều phần chỉ tiêu còn lại; gửi số thì đó là quota riêng của người này.
/// </summary>
public record AssignmentQuotaRequest
{
    [Range(1, long.MaxValue, ErrorMessage = "Người nhận không hợp lệ.")]
    public long UserId { get; init; }

    // A recording reviewer can have no untouched pairs left. Other quotas are checked in the service.
    [Range(0, 100_000, ErrorMessage = "Chỉ tiêu mỗi người phải từ 0 đến 100000.")]
    public int? TargetQty { get; init; }
}

/// <summary>
/// Thay toàn bộ danh sách người nhận đang hoạt động của task bằng danh sách mới, kèm quota.
/// Người không còn trong danh sách chuyển sang `reassigned` (giữ lịch sử), người mới được thêm.
/// </summary>
public record SetTaskAssignmentsRequest
{
    [MinLength(1)]
    public List<long>? ProposalIds { get; init; }

    [Required(ErrorMessage = "Phải chọn ít nhất một người nhận.")]
    [MinLength(1, ErrorMessage = "Phải chọn ít nhất một người nhận.")]
    public List<AssignmentQuotaRequest> Assignments { get; init; } = [];

    /// <summary>Gắn Review task hiện có với task Recording; dùng chung pool recording cho Reviewer.</summary>
    [Range(1, long.MaxValue)]
    public long? RecordingTaskId { get; init; }

    /// <summary>Danh sách Reviewer được chia duyệt cho task Ghi âm / Đóng góp (tùy chọn).</summary>
    public List<AssignmentQuotaRequest>? Reviewers { get; init; }

    /// <summary>Giao Reviewer trên nhiệm vụ duyệt ghép cặp trong cùng giao dịch với Speaker.</summary>
    [MinLength(1)]
    public List<AssignmentQuotaRequest>? PairedReviewers { get; init; }
}

/// <param name="Unit">Đơn vị của chỉ tiêu: cặp câu hay bản ghi.</param>
/// <param name="Done">Đóng góp: số câu đã gửi. Task thu âm: số cặp câu đủ hai bản; task duyệt: số bản ghi đã duyệt.</param>
/// <param name="Submitted">Task thu âm: số bản ghi đã nộp, không tính bản trượt QC. Task duyệt: số lượt đã duyệt.</param>
public record TaskProgressDto(
    string Unit,
    int TargetQty,
    int Done,
    int Submitted,
    int UsableItems,
    int TotalItems,
    int Percent,
    double? HoursRemaining,
    bool IsOverdue)
{
    /// <summary>Số cặp đã nộp đủ hai biến thể cho task ghi âm. Dùng cùng Done để tính số cặp chờ duyệt.</summary>
    public int? SubmittedPairs { get; init; }

    /// <summary>
    /// <see cref="Done"/> nhưng không vượt quá chỉ tiêu — dùng để vẽ thanh tiến độ.
    ///
    /// Hệ thống cho làm tiếp sau khi đạt chỉ tiêu (xem WorkAfterTargetTests), nên
    /// <see cref="Done"/> lớn hơn <see cref="TargetQty"/> là chuyện bình thường, không
    /// phải lỗi dữ liệu. Giao diện vẽ "13/2" thì khó hiểu, nên có sẵn bản đã chặn ở đây.
    /// Số thật vẫn nằm nguyên ở <see cref="Done"/> để Task Manager biết nhóm làm dư bao nhiêu.
    /// </summary>
    public int DoneCapped => Math.Min(Done, TargetQty);

    /// <summary><see cref="Submitted"/> nhưng không vượt quá chỉ tiêu. Xem <see cref="DoneCapped"/>.</summary>
    public int SubmittedCapped => Math.Min(Submitted, TargetQty);
}

/// <summary>Gắn task vào chiến dịch (attach/move), hoặc gỡ ra (detach) khi WaveId = null.</summary>
public record AttachTaskRequest
{
    [Range(1, long.MaxValue, ErrorMessage = "Chiến dịch không hợp lệ.")]
    public long? WaveId { get; init; }
}

/// <summary>một người đang nhận task. Trước đây chỉ có một assigneeId/assigneeName.</summary>
/// <param name="TargetQty">Chỉ tiêu riêng của người này; null với lượt giao cũ chưa có quota.</param>
/// <param name="Done">Số mục người này đã hoàn thành.</param>
/// <param name="Failed">Số lượt duyệt người này chấm không đạt.</param>
public record TaskAssigneeDto(long UserId, string FullName, int? TargetQty, int Done = 0, int Failed = 0)
{
    public int? CompletedReviews { get; init; }
    public DateTimeOffset? ComparisonStart { get; init; }
    public decimal? SuggestedMinimum { get; init; }
    public bool? BelowMinimum { get; init; }
}

/// <param name="CanDelete">Task rảnh (chưa gắn đợt, chưa có ai nhận, chưa có mục) thì xoá cứng được.</param>
/// <param name="DeleteBlockedReason">Vì sao không xoá được — tiếng Việt để frontend hiện thẳng cho người dùng.</param>
public record TaskListItemDto(
    long TaskId,
    long? WaveId,
    string? WaveName,
    TaskType TaskType,
    string Domain,
    string? Description,
    WorkTaskStatus Status,
    IReadOnlyList<TaskAssigneeDto> Assignees,
    DateTimeOffset? Deadline,
    DateTimeOffset CreatedAt,
    TaskProgressDto Progress,
    bool CanDelete,
    string? DeleteBlockedReason,
    DateOnly? StartDate = null,
    long? ManagerId = null,
    string? ManagerName = null,
    long? BatchId = null,
    string? BatchName = null,
    IReadOnlyList<TaskAssigneeDto>? Reviewers = null,
    long? RecordingTaskId = null,
    long? ContributionTaskId = null,
    long? ParentTaskId = null,
    string? ChildKind = null,
    string? Stage = null, long? ReviewTaskId=null);

public record TaskAssignmentDto(
    long AssignmentId,
    long UserId,
    string FullName,
    int? TargetQty,
    AssignmentStatus Status,
    DateTimeOffset AssignedAt,
    DateTimeOffset? FirstCompletedAt = null);

/// <param name="Id">script_id với task thu âm/đóng góp, recording_id với task duyệt.</param>
/// <param name="AssigneeUserId">Speaker được gán cặp câu này; null = chưa gán hoặc task duyệt.</param>
/// <param name="TaskScriptId">Khoá của dòng task_script; dùng khi một cặp câu có nhiều Speaker.</param>
public record TaskItemDto(
    string Id,
    string Status,
    string? Preview,
    DateTimeOffset IncludedAt,
    long? AssigneeUserId = null,
    long? TaskScriptId = null,
    long? TranscriptReviewerUserId = null,
    string? TranscriptReviewerName = null,
    long? LabelsReviewerUserId = null,
    string? LabelsReviewerName = null);

/// <param name="Assignments">Toàn bộ lịch sử giao việc, kể cả các lượt đã chuyển cho người khác.</param>
public record TaskDetailDto(
    TaskListItemDto Summary,
    IReadOnlyList<TaskAssignmentDto> Assignments,
    IReadOnlyList<TaskItemDto> Items,
    int ImportedQty,
    long? RecordingTaskId = null,
    long? ContributionTaskId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecordingStage? RecordingStage { get; init; }
    public int? ReserveRemaining { get; init; }
}

public record SkippedItemDto(string Id, string Reason);

public record AddTaskItemsResult(int Added, IReadOnlyList<SkippedItemDto> Skipped, TaskDetailDto Task);

public record TaskSearchRequest : PageRequest
{
    protected override int MaxPageSize => 500;
    public TaskType? TaskType { get; init; }
    public WorkTaskStatus? Status { get; init; }
    public long? AssigneeId { get; init; }

    /// <summary>Lọc theo chủ đề.</summary>
    public string? Domain { get; init; }

    /// <summary>true: chỉ task còn đang làm mà đã quá hạn.</summary>
    public bool? Overdue { get; init; }
    public bool IncludeOverdue { get; init; }

    /// <summary>Lọc theo Task Manager được giao phụ trách.</summary>
    public long? ManagerId { get; init; }
}

public record AssigneeSummaryDto(
    long UserId,
    string FullName,
    string Role,
    int ActiveTasks,
    int TotalTarget,
    int TotalDone,
    int Percent,
    int OverdueTasks);

/// <param name="TaskTitle">Tên nhiệm vụ (task.description) — cùng nghĩa với `taskTitle` ở lịch sử ghi âm.</param>
/// <param name="MyProgress">tiến độ của riêng người đang xem, tính trên quota của người đó.</param>
/// <param name="TeamProgress">tiến độ của cả nhóm người nhận task.</param>
/// <param name="Assignees">ai cùng nhận task này.</param>
public record SpeakerActiveTaskDto(
    long TaskId,
    string Domain,
    string? TaskTitle,
    string? Description,
    string? WaveName,
    TaskType TaskType,
    WorkTaskStatus Status,
    DateTimeOffset? Deadline,
    TaskProgressDto MyProgress,
    TaskProgressDto TeamProgress,
    IReadOnlyList<TaskAssigneeDto> Assignees, long? ParentTaskId=null,string? ChildKind=null,string? Stage=null);

public record SpeakerProgressDto(
    int TotalSubmitted,
    int TotalApproved,
    IReadOnlyList<SpeakerActiveTaskDto> ActiveTasks);

public record TaskVideoDto(
    long SourceVideoId,
    string YoutubeUrl,
    string? Title,
    TaskVideoStatus Status,
    long? ReviewerUserId,
    string? ReviewerName,
    DateTimeOffset IncludedAt,
    long? TranscriptReviewerUserId = null,
    string? TranscriptReviewerName = null,
    long? LabelsReviewerUserId = null,
    string? LabelsReviewerName = null,
    int DurationSec = 0,
    int SentenceCount = 0,
    int TranscriptDoneCount = 0,
    int LabelsDoneCount = 0);

/// <summary>Gán mỗi video cho một Reviewer chịu trách nhiệm cả transcript và nhãn.</summary>
/// <remarks>
/// Có thể gửi <see cref="ReviewerUserId"/> hoặc cặp trường theo bước; nếu gửi cả hai trường
/// theo bước thì chúng phải cùng một người. Tiến độ task chỉ tính video hoàn thành cả hai bước.
/// </remarks>
public record AssignTaskVideoRequest
{
    [Range(1, long.MaxValue)]
    public long SourceVideoId { get; init; }

    [Range(1, long.MaxValue)]
    public long? ReviewerUserId { get; init; }

    [Range(1, long.MaxValue)]
    public long? TranscriptReviewerUserId { get; init; }

    [Range(1, long.MaxValue)]
    public long? LabelsReviewerUserId { get; init; }
}

public record SetTaskVideosRequest
{
    [Required]
    [MaxLength(CreateTaskRequest.MaxVideos)]
    public List<AssignTaskVideoRequest> Videos { get; init; } = [];
}

/// <summary>Tổng quan cho trang chủ Task Manager: chiến dịch của mình + tải của từng người nhận.</summary>
/// <param name="ActiveRecordingTasks">đổi tên từ `OpenRecordingTasks` — trạng thái
/// `Open` của task đã bị bỏ, "đang chạy" giờ chỉ có một giá trị là `InProgress`.</param>
public record TaskManagerOverviewDto(
    IReadOnlyList<WaveProgressDto> MyWaves,
    IReadOnlyList<AssigneeSummaryDto> ByAssignee,
    int ActiveRecordingTasks,
    int ActiveReviewTasks,
    int OverdueTasks);
