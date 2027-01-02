using CodeSwitchLabel.Repositories.Enums;

namespace CodeSwitchLabel.Repositories.Entities;

/// <summary>
/// Chiến dịch thu thập — đơn vị kế hoạch của Task Manager cho một đợt (thường 1-2 tuần).
/// Task có thể độc lập (wave_id NULL) rồi gắn vào chiến dịch sau, hoặc gỡ ra mà không bị xoá.
/// Wave groups related work under one topic. Targets belong to individual tasks,
/// not to the Wave. Start dates and deadlines belong to each task.
/// </summary>
public class Wave
{
    public long WaveId { get; set; }
    public string WaveName { get; set; } = string.Empty;

    /// <summary>
    /// Chủ đề của cả đợt. Một đợt chỉ đi trên một chủ đề — trigger
    /// trg_task_wave_domain chặn gắn nhiệm vụ khác chủ đề vào đợt này.
    /// </summary>
    public string Domain { get; set; } = string.Empty;

    /// <summary>Legacy API compatibility field. New Waves store 0; task allocation ignores it.</summary>
    public int TargetQty { get; set; }

    public WaveStatus Status { get; set; }

    /// <summary>
    /// Người tạo phải mang vai admin hoặc task_manager, do trigger của database chặn.
    /// Task Manager tự lập kế hoạch cho đợt của mình nên cũng tạo được đợt.
    /// </summary>
    public long CreatedBy { get; set; }

    /// <summary>Task Manager được giao phụ trách chiến dịch (NULL = chưa giao). Chỉ Admin mới được set.</summary>
    public long? AssignedTo { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public AppUser Creator { get; set; } = null!;
    public AppUser? AssignedToUser { get; set; }
    public ICollection<WorkTask> Tasks { get; set; } = [];

    /// <summary>Legacy Wave-level buffer field; import-job buffers are tracked separately.</summary>
    public int BufferQty { get; set; }

    /// <summary>Số câu đã nhập vào đợt này (dùng khi nhập script gắn wave_id).</summary>
    public int ImportedQty { get; set; }
    public long? MergedIntoWaveId { get; set; }
}

public class WorkTask
{
    public long? ReportRootTaskId { get; set; }
    public long TaskId { get; set; }

    /// <summary>NULL = task độc lập, chưa gắn chiến dịch nào; gắn sau hoặc gỡ ra đều được.</summary>
    public long? WaveId { get; set; }
    public bool WarehouseWaveOnly { get; set; }

    public long CreatedBy { get; set; }
    public long? AssignedManagerId { get; set; }
    public long? ImportBatchId { get; set; }
    /// <summary>Recording task whose submitted audio belongs in this paired Review task.</summary>
    public long? RecordingTaskId { get; set; }
    /// <summary>Contribution task whose submitted text belongs in this paired Review task.</summary>
    public long? ContributionTaskId { get; set; }
    public TaskType TaskType { get; set; }

    /// <summary>
    /// Chủ đề của nhiệm vụ. Task độc lập thì tự do; task gắn vào đợt thì phải
    /// trùng <see cref="Wave.Domain"/> — database chặn, không chỉ service.
    /// </summary>
    public string Domain { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>Task thu âm đếm theo CẶP CÂU; task duyệt đếm theo bản ghi.</summary>
    public int TargetQty { get; set; }

    public DateTimeOffset? Deadline { get; set; }

    /// <summary>Ngày bắt đầu hiển thị và theo dõi task trên trang Task Manager.</summary>
    public DateOnly? StartDate { get; set; }

    /// <summary>Quá hạn thì chặn nộp (không chỉ cảnh báo). Gia hạn = sửa Deadline.</summary>
    public bool EnforceDeadline { get; set; }
    public DateTimeOffset? RecordingUntil { get; set; }
    public DateTimeOffset? ReviewUntil { get; set; }
    public DateTimeOffset? RetakeUntil { get; set; }
    public long? ParentTaskId { get; set; }
    public string? ChildKind { get; set; }
    public string? CoordinationStage { get; set; }
    public DateTimeOffset? WriteUntil { get; set; }
    public DateTimeOffset? ReserveUntil { get; set; }
    public long Version { get; set; }
    public int? CoordinatedDone { get; set; }
    public int? CoordinatedSubmitted { get; set; }
    public DateTimeOffset? FinalReviewUntil { get; set; }
    public int ImportedQty { get; set; }
    public WorkTaskStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Wave? Wave { get; set; }
    public AppUser Creator { get; set; } = null!;
    public AppUser? AssignedManager { get; set; }
    public ImportBatch? ImportBatch { get; set; }
    public ICollection<TaskAssignment> Assignments { get; set; } = [];
    public ICollection<TaskScript> TaskScripts { get; set; } = [];
    public ICollection<TaskRecording> TaskRecordings { get; set; } = [];
    public ICollection<TaskVideo> TaskVideos { get; set; } = [];
}

/// <summary>
/// Mỗi lượt giao là một dòng riêng nên giữ được lịch sử ai từng nhận task.
/// Index duy nhất có điều kiện của lược đồ chỉ cho phép một lượt active trên mỗi task.
/// </summary>
public class TaskAssignment
{
    public long AssignmentId { get; set; }
    public long TaskId { get; set; }
    public long UserId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public DateTimeOffset? FirstCompletedAt { get; set; }
    public AssignmentStatus AssignmentStatus { get; set; }

    /// <summary>
    /// Chỉ tiêu riêng của người nhận trong task. NULL = lượt giao cũ chưa có quota;
    /// khi đọc tiến độ thì chia đều <see cref="WorkTask.TargetQty"/> cho số người nhận.
    /// </summary>
    public int? TargetQty { get; set; }

    public WorkTask Task { get; set; } = null!;
    public AppUser User { get; set; } = null!;
}

public class TaskScript
{
    /// <summary>Khoá thay thế: cùng một cặp câu có thể xuất hiện một lần cho mỗi Speaker.</summary>
    public long TaskScriptId { get; set; }
    public long? RootTaskScriptId { get; set; }

    public long TaskId { get; set; }
    public string ScriptId { get; set; } = string.Empty;

    /// <summary>
    /// Speaker được gán cặp câu này để hiển thị/chia quota. Nhiều Speaker có thể nhận
    /// cùng một cặp câu; mỗi người chỉ một dòng. NULL = chưa gán / task duyệt.
    /// </summary>
    public long? AssigneeUserId { get; set; }

    public TaskScriptStatus Status { get; set; }
    public bool PronunciationFlagged { get; set; }
    public DateTimeOffset IncludedAt { get; set; }

    public WorkTask Task { get; set; } = null!;
    public Script Script { get; set; } = null!;
    public AppUser? AssigneeUser { get; set; }
}

public class TaskRecording
{
    public long TaskId { get; set; }
    public string RecordingId { get; set; } = string.Empty;
    public TaskRecordingStatus Status { get; set; }
    public DateTimeOffset IncludedAt { get; set; }

    public WorkTask Task { get; set; } = null!;
    public Recording Recording { get; set; } = null!;
}

public class TaskVideo
{
    public long TaskId { get; set; }
    public long SourceVideoId { get; set; }
    public long? TranscriptReviewerUserId { get; set; }
    public long? LabelsReviewerUserId { get; set; }
    public TaskVideoStatus Status { get; set; }
    public DateTimeOffset IncludedAt { get; set; }

    public WorkTask Task { get; set; } = null!;
    public SourceVideo Video { get; set; } = null!;
    public AppUser? TranscriptReviewer { get; set; }
    public AppUser? LabelsReviewer { get; set; }
}

/// <summary>Speaker đăng ký tham gia một chiến dịch ("Đợt" ở FE) — không giới hạn số người.</summary>
public class WaveRegistration
{
    public long WaveId { get; set; }
    public long SpeakerId { get; set; }
    public DateTimeOffset RegisteredAt { get; set; }

    public Wave Wave { get; set; } = null!;
    public AppUser Speaker { get; set; } = null!;
}

public sealed class ReviewPairSlot
{
    public long TaskId { get; set; }
    public long ReviewerId { get; set; }
    public long SpeakerId { get; set; }
    public string ScriptId { get; set; } = string.Empty;
}
